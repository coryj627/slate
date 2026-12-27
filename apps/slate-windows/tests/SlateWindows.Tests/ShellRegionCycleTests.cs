// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>W7-6 (#1240) spec §2–§4: a press asks the host where focus is,
/// lands the ring's next region through the host, and announces it —
/// the modal no-op and the fall-through are the view model's, not the
/// window's.</summary>
public sealed class ShellRegionCycleTests
{
    private readonly ITestOutputHelper _output;

    public ShellRegionCycleTests(ITestOutputHelper output) => _output = output;

    private sealed class FakeHost : IShellRegionHost
    {
        public bool ModalSurfaceOpen { get; set; }
        public bool RightPaneHasContentStop { get; set; } = true;
        public string StatusText { get; set; } = "Scan finished: 2 files indexed.";
        public ShellRegionKind? Focused { get; set; }
        public HashSet<ShellRegionKind> Refuses { get; } = [];
        public HashSet<ShellRegionKind> Holds { get; } = [];
        public List<ShellRegionKind> Landed { get; } = [];
        public List<(Action Announce, Action FallThrough)> Held { get; } = [];
        public int Withdrawals { get; private set; }

        /// <summary>Whether the host still holds the landing it answered
        /// Pending for — false models a host that already let go of it (it
        /// completed, the view changed, the reader moved).</summary>
        public bool StillHeld { get; set; } = true;

        /// <summary>The landing this host holds, as the window's one slot does
        /// (R-10, OD-12): the last Pending answer, until it completes or is
        /// withdrawn.</summary>
        private object? _held;
        private ShellRegionKind _heldRegion;

        public bool HoldsLanding => _held is not null && StillHeld;

        public ShellRegionKind? HeldRingRegion => HoldsLanding ? _heldRegion : null;

        public bool WithdrawHeldLanding()
        {
            Withdrawals++;
            bool held = HoldsLanding;
            _held = null;
            return held;
        }

        public ShellRegionKind? FocusedRegion() => Focused;

        public ShellRegionLanding TryLand(ShellRegionKind region, Action announceWhenLanded, Action fallThroughWhenRefused)
        {
            Landed.Add(region);
            if (Refuses.Contains(region))
            {
                return ShellRegionLanding.Refused;
            }

            if (Holds.Contains(region))
            {
                // The host lets go of its landing when that landing ends; a
                // completion handed to the ring after a withdrawal is passed
                // through all the same, so the ring's own staleness guard is
                // what these facts witness.
                object landing = new();
                _held = landing;
                _heldRegion = region;
                void Ended()
                {
                    if (ReferenceEquals(_held, landing))
                    {
                        _held = null;
                    }
                }

                Held.Add((() => { Ended(); announceWhenLanded(); }, () => { Ended(); fallThroughWhenRefused(); }));
                return ShellRegionLanding.Pending;
            }

            Focused = region;
            return ShellRegionLanding.Landed;
        }
    }

    private static (WorkspaceViewModel Workspace, FakeHost Host, List<A11yEvent> Announced, FixtureVault Fixture, VaultSession Session) Open()
    {
        FixtureVault fixture = FixtureVault.Create(2, "shell-region-cycle");
        VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var announced = new List<A11yEvent>();
        var workspace = new WorkspaceViewModel(session, fixture.Root, () => [], announced.Add);
        var host = new FakeHost();
        workspace.ShellRegionHost = host;
        return (workspace, host, announced, fixture, session);
    }

    [Fact]
    public void ForwardFromFilesWithATabLandsOnTheTabBarAndAnnouncesIt()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            announced.Clear();
            host.Focused = ShellRegionKind.Files;

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.TabBar], host.Landed);
            A11yEvent.TabFocused tab = Assert.IsType<A11yEvent.TabFocused>(Assert.Single(announced));
            Assert.Equal("Tab bar. ", tab.Prefix);
            // The tab bar reads like a tab activation: Activate() (Layout.cs)
            // announces TabFocused with tab.Title, which strips the extension.
            Assert.Equal("note0", tab.Filename);
        }
    }

    [Fact]
    public void BackwardFromTheMenuBarWrapsToTheStatusBarWithItsText()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            host.Focused = ShellRegionKind.MenuBar;

            workspace.FocusPreviousPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.StatusBar], host.Landed);
            A11yEvent.ShellRegionFocused region = Assert.IsType<A11yEvent.ShellRegionFocused>(Assert.Single(announced));
            ShellRegion.StatusBar status = Assert.IsType<ShellRegion.StatusBar>(region.Region);
            Assert.Equal("Scan finished: 2 files indexed.", status.Text);
        }
    }

    [Fact]
    public void NoTabsLandsOnTheEmptyEditorPane()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            host.Focused = ShellRegionKind.Files;

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.EmptyEditor], host.Landed);
            A11yEvent.ShellRegionFocused region = Assert.IsType<A11yEvent.ShellRegionFocused>(Assert.Single(announced));
            Assert.IsType<ShellRegion.EmptyEditor>(region.Region);
        }
    }

    [Fact]
    public void AHiddenRightPaneIsSkippedNotRevealed()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            workspace.IsRightPaneVisible = false;
            announced.Clear();
            host.Focused = ShellRegionKind.Editor;

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.StatusBar], host.Landed);
            Assert.False(workspace.IsRightPaneVisible);
        }
    }

    /// <summary>DS-14 (#1815): a pane a narrow window suspended is skipped as a hidden one
    /// is, and the ring doesn't bring it back.</summary>
    [Fact]
    public void ASuspendedRightPaneIsSkippedNotRevealed()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            workspace.WorkspaceRowWidth = 1200;
            workspace.WorkspaceRowWidth = 500;
            announced.Clear();
            host.Focused = ShellRegionKind.Editor;

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.StatusBar], host.Landed);
            Assert.False(workspace.IsRightPaneVisible);
        }
    }

    [Fact]
    public void ASuspendedFilesSidebarIsSkippedNotRevealed()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            workspace.WorkspaceRowWidth = 1200;
            workspace.WorkspaceRowWidth = 500;
            workspace.RightPaneToggle = true;
            Assert.False(workspace.IsFilesSidebarVisible);
            announced.Clear();
            host.Focused = ShellRegionKind.MenuBar;

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.NotEqual(ShellRegionKind.Files, host.Landed[0]);
            Assert.False(workspace.IsFilesSidebarVisible);
        }
    }

    [Fact]
    public void ARefusedLandingFallsThroughToTheNextRegion()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            announced.Clear();
            host.Focused = ShellRegionKind.Editor;
            host.Refuses.Add(ShellRegionKind.RightPaneContent);

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.RightPaneContent, ShellRegionKind.RightPaneRail], host.Landed);
            A11yEvent.ShellRegionFocused region = Assert.IsType<A11yEvent.ShellRegionFocused>(Assert.Single(announced));
            Assert.IsType<ShellRegion.RightPaneRail>(region.Region);

            // W7-7 R-10: a press whose landings were answered at once holds
            // nothing, so the next press has nothing to withdraw.
            workspace.FocusNextPaneCommand.Execute(null);
            Assert.Equal(0, host.Withdrawals);
        }
    }

    [Fact]
    public void EveryLandingRefusedLeavesFocusAndSaysNothing()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            host.Focused = ShellRegionKind.Files;
            foreach (ShellRegionKind region in Enum.GetValues<ShellRegionKind>())
            {
                host.Refuses.Add(region);
            }

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal(ShellRegionRing.Ring(new ShellRegionLayout(false, true, true)).Count, host.Landed.Count);
            Assert.Empty(announced);
        }
    }

    [Fact]
    public void AModalSurfaceMakesThePressANoOp()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            host.ModalSurfaceOpen = true;
            host.Focused = ShellRegionKind.Files;

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Empty(host.Landed);
            Assert.Empty(announced);
        }
    }

    /// <summary>WB-5 (#1281; W7-6 §4): F6 and Shift+F6 from inside the
    /// editor's Ctrl+E popover are a no-op — the ring is modal while keyboard
    /// focus is in an open popover — and only then. With focus elsewhere and
    /// the popover still open (a hovered citation's popover never takes
    /// focus, and focus can leave an open one) the ring keeps working, and a
    /// closed popover never counts. A context menu opened on a field in the
    /// popover (Shift+F10) is inside it too, though its popup's tree ends at
    /// the popup. A real coordinator's popover, its host in the shipped
    /// shell's own window, asked through that shell's own answer
    /// (<see cref="IShellRegionHost.ModalSurfaceOpen"/>, which reads the
    /// keyboard focus); the ring's response to a modal answer is
    /// <see cref="AModalSurfaceMakesThePressANoOp"/>. Plan 47 CB-38b (red team
    /// F13): only a popover in the window the ring asks about counts, so the
    /// same open popover hosted in another window locks nothing here. Keys on
    /// that other popover's host are away from this window, so this window's
    /// remembered element decides, and it is outside every popover (the step
    /// before put the keys there). The walk's own window check is pinned by a
    /// context menu opened on a field of the other window's popover: a menu's
    /// popup is no window, so those keys are not away, and the walk reaches the
    /// other window's host, which does not answer for this window.</summary>
    [Fact]
    public void ThePopoverIsAModalSurfaceForTheRing()
    {
        Func<bool> priorOverlayProbe = Canvas.CanvasSurfaceView.ShellOverlayIsOpen;
        try
        {
            StaThread.RunPumped(
                () =>
                {
                    using var host = new ShownShell(
                        ("target.md", "# Target\n\nBody.\n"),
                        ("source.md", "# Source\n\n![[target]]\n"));
                    using var tab = new WorkspaceTabViewModel(
                        host.Session,
                        new WorkspaceTabState(Guid.NewGuid(), new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
                        navigate: _ => { },
                        activateTag: _ => { },
                        announce: _ => { },
                        startInteractionBackgroundWork: false);
                    EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
                    interactions.RefreshMathRangesForTests();
                    interactions.RefreshArtifactCacheForTests();

                    // The popover's host inside the shell's own window, over its overlays.
                    var inside = new Button { Content = "Inside the popover" };
                    var menuItem = new MenuItem { Header = "Copy" };
                    var field = new TextBox { Text = "Preview text", IsReadOnly = true, ContextMenu = new ContextMenu() };
                    _ = field.ContextMenu.Items.Add(menuItem);
                    var content = new StackPanel();
                    _ = content.Children.Add(inside);
                    _ = content.Children.Add(field);
                    var popover = new EditorInteractionPopoverHost { InteractionSession = interactions, Content = content };
                    var elsewhere = new Button { Content = "Elsewhere" };
                    var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
                    _ = panel.Children.Add(popover);
                    _ = panel.Children.Add(elsewhere);
                    MainWindow shell = host.Shell;
                    _ = ((Panel)shell.WorkspaceRoot.Parent).Children.Add(panel);
                    host.Settle();

                    // The same open popover hosted in another window, with a field
                    // whose context menu the window check's leg opens.
                    var otherInside = new Button { Content = "Inside another window's popover" };
                    var otherMenuItem = new MenuItem { Header = "Copy" };
                    var otherField = new TextBox { Text = "Other preview text", IsReadOnly = true, ContextMenu = new ContextMenu() };
                    _ = otherField.ContextMenu.Items.Add(otherMenuItem);
                    var otherContent = new StackPanel();
                    _ = otherContent.Children.Add(otherInside);
                    _ = otherContent.Children.Add(otherField);
                    var otherWindow = new Window
                    {
                        Content = new EditorInteractionPopoverHost { InteractionSession = interactions, Content = otherContent },
                        Width = 400,
                        Height = 300,
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        WindowStyle = WindowStyle.None,
                        Left = -10_000,
                        Top = -10_000,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                    };
                    otherWindow.Show();
                    bool RingIsModalWithFocusOn(UIElement element)
                    {
                        Assert.True(element.Focus(), "premise: the element did not take keyboard focus");
                        Assert.Same(element, Keyboard.FocusedElement);
                        return ((IShellRegionHost)shell).ModalSurfaceOpen;
                    }

                    try
                    {
                        Assert.False(RingIsModalWithFocusOn(inside), "premise: a closed popover made the ring modal");

                        Assert.True(interactions.PreviewEmbedAt(tab.Text.IndexOf("![[target]]", StringComparison.Ordinal) + 2));
                        Assert.True(
                            PumpedDispatcher.PumpUntil(() => interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
                            "premise: Ctrl+E on the embed did not open the popover");

                        Assert.True(RingIsModalWithFocusOn(inside), "focus inside the open popover did not make F6 a no-op");
                        Assert.False(RingIsModalWithFocusOn(elsewhere), "the open popover silenced F6 with focus outside it");
                        // Away from this window: the element it remembers, elsewhere, decides.
                        Assert.False(RingIsModalWithFocusOn(otherInside), "an open popover in another window silenced this window's F6");

                        // The field's context menu, open on it the way Shift+F10 opens it.
                        field.ContextMenu.PlacementTarget = field;
                        field.ContextMenu.IsOpen = true;
                        Assert.True(
                            PumpedDispatcher.PumpUntil(() => menuItem.IsLoaded, TimeSpan.FromSeconds(10)),
                            "premise: the field's context menu did not open");
                        Assert.False(popover.IsAncestorOf(menuItem), "premise: the context menu sits in the popover's own visual tree");
                        // #1680: a desktop whose session has no foreground window (the
                        // Namespace runners) does not let the menu's popup keep the keys:
                        // WPF hands them straight back to the element that held them, as
                        // CanvasNavigatorTests' TryPutTheKeysInTheMenu records. There the
                        // leg asserts the refusal: the keys stayed outside the popover, and
                        // the ring is not modal for them.
                        if (menuItem.Focus())
                        {
                            Assert.Same(menuItem, Keyboard.FocusedElement);
                            Assert.True(((IShellRegionHost)shell).ModalSurfaceOpen, "a context menu on a popover field let F6 leave the popover");
                        }
                        else
                        {
                            _output.WriteLine(
                                "DESKTOP REFUSED THE MENU: the popover field's context menu: Focus() returned false and the keys "
                                + $"stayed on {Keyboard.FocusedElement?.GetType().Name ?? "null"}. The menu arm cannot be exercised "
                                + "on this desktop (#1680).");
                            Assert.Same(otherInside, Keyboard.FocusedElement);
                            Assert.False(((IShellRegionHost)shell).ModalSurfaceOpen, "the refused menu made the ring modal with the keys outside the popover");
                        }

                        field.ContextMenu.IsOpen = false;

                        // The walk's window check (the merge judge's delta nit on CB-38b):
                        // this window's remembered element outside every popover, then the
                        // keys in a context menu on a field of the other window's popover.
                        // The menu's popup is no window, so the keys are not away and the
                        // remembered element is not read; the walk steps from the menu to
                        // the field it was opened on and up to the other window's host,
                        // which does not answer for this window.
                        Assert.False(RingIsModalWithFocusOn(elsewhere), "premise: the keys outside the popover made the ring modal");
                        otherField.ContextMenu.PlacementTarget = otherField;
                        otherField.ContextMenu.IsOpen = true;
                        try
                        {
                            Assert.True(
                                PumpedDispatcher.PumpUntil(() => otherMenuItem.IsLoaded, TimeSpan.FromSeconds(10)),
                                "premise: the other window's field's context menu did not open");
                            if (otherMenuItem.Focus())
                            {
                                Assert.Same(otherMenuItem, Keyboard.FocusedElement);
                                Assert.True(
                                    ReferenceEquals(elsewhere, FocusManager.GetFocusedElement(shell)),
                                    $"premise: this window remembers {FocusManager.GetFocusedElement(shell)?.GetType().Name ?? "nothing"}, not the element outside the popover");
                                Assert.False(
                                    ((IShellRegionHost)shell).ModalSurfaceOpen,
                                    "a context menu on a field of another window's popover silenced this window's F6");
                            }
                            else
                            {
                                _output.WriteLine(
                                    "DESKTOP REFUSED THE MENU: the other window's field's context menu: Focus() returned false and the keys "
                                    + $"stayed on {Keyboard.FocusedElement?.GetType().Name ?? "null"}. The window check's leg cannot be exercised "
                                    + "on this desktop (#1680).");
                                Assert.Same(elsewhere, Keyboard.FocusedElement);
                                Assert.False(((IShellRegionHost)shell).ModalSurfaceOpen, "the refused menu made the ring modal with the keys outside the popover");
                            }
                        }
                        finally
                        {
                            otherField.ContextMenu.IsOpen = false;
                        }

                        interactions.ClosePopoverCommand.Execute(null);
                        Assert.False(interactions.IsPopoverOpen);
                        Assert.False(RingIsModalWithFocusOn(inside), "a closed popover still made the ring modal");
                    }
                    finally
                    {
                        otherWindow.Close();
                    }
                },
                TimeSpan.FromSeconds(60),
                "STA test body timed out.");
        }
        finally
        {
            Canvas.CanvasSurfaceView.ShellOverlayIsOpen = priorOverlayProbe;
        }
    }

    [Fact]
    public void LandingOnFilesAnnouncesFilesRegionFocused()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            host.Focused = ShellRegionKind.EmptyEditor;

            workspace.FocusPreviousPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.Files], host.Landed);
            Assert.IsType<A11yEvent.FilesRegionFocused>(Assert.Single(announced));
        }
    }

    [Fact]
    public void LandingOnTheEditorAnnouncesTheActivePane()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            announced.Clear();
            host.Focused = ShellRegionKind.TabBar;

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.Editor], host.Landed);
            // AnnounceActivePane (Layout.cs) speaks the pane, not the region:
            // ordinal of total, then the active tab's title (extension stripped).
            A11yEvent.EditorPaneFocused pane =
                Assert.IsType<A11yEvent.EditorPaneFocused>(Assert.Single(announced));
            Assert.Equal("note0", pane.Title);
        }
    }

    [Fact]
    public void LandingOnRightPaneContentAnnouncesTheLeaf()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            announced.Clear();
            host.Focused = ShellRegionKind.Editor;

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.RightPaneContent], host.Landed);
            A11yEvent.LeafPanelShown leaf =
                Assert.IsType<A11yEvent.LeafPanelShown>(Assert.Single(announced));
            Assert.Equal(workspace.ActiveLeaf.Title, leaf.Title);
        }
    }

    [Fact]
    public void LandingOnTheMenuBarAnnouncesIt()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            host.Focused = ShellRegionKind.StatusBar;

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.MenuBar], host.Landed);
            A11yEvent.ShellRegionFocused region =
                Assert.IsType<A11yEvent.ShellRegionFocused>(Assert.Single(announced));
            Assert.IsType<ShellRegion.MenuBar>(region.Region);
        }
    }

    /// <summary>DS-13 (#1814): the menu bar's landing is the logo, the bar's one item, and it
    /// lands at once, so the ring announces the menu bar as before. #1680: a desktop whose
    /// session has no foreground window (the hosted runners) doesn't let a menu item keep the
    /// keys. There the fact proves the refusal is the desktop's, since the logo refuses a
    /// direct Focus() too and no popup opened, and has nothing further to claim.</summary>
    [Fact]
    public void F6LandsOnTheLogoAndAnnouncesTheMenuBar() => StaThread.RunPumped(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        ShellRegionLanding landing = ((IShellRegionHost)host.Shell).TryLand(ShellRegionKind.MenuBar, () => { }, () => { });
        host.Settle();

        if (landing == ShellRegionLanding.Refused)
        {
            host.Shell.AppMenuItem.Focus();
            host.Settle();
            Assert.NotSame(host.Shell.AppMenuItem, Keyboard.FocusedElement);
            Assert.False(host.Shell.AppMenuItem.IsSubmenuOpen);
            _output.WriteLine(
                "DESKTOP REFUSED THE MENU: the logo refused the keys, by the ring and by Focus(), and they "
                + $"stayed on {Keyboard.FocusedElement?.GetType().Name ?? "null"}. The landing cannot be exercised "
                + "on this desktop (#1680).");
            return;
        }

        Assert.Equal(ShellRegionLanding.Landed, landing);
        Assert.Same(host.Shell.AppMenuItem, Keyboard.FocusedElement);
        Assert.False(host.Shell.AppMenuItem.IsSubmenuOpen);
    });

    /// <summary>W7-7 PR 8 (R-10): a region that holds the landing for
    /// content still arriving (a reading surface) is neither announced nor
    /// passed over — the W7-6 contract speaks a region only once focus is in
    /// it. The host speaks the same line when focus arrives, through the
    /// callback the ring handed it.</summary>
    [Fact]
    public void AHeldLandingIsSpokenOnlyWhenFocusArrives()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            announced.Clear();
            host.Focused = ShellRegionKind.TabBar;
            host.Holds.Add(ShellRegionKind.Editor);

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal([ShellRegionKind.Editor], host.Landed);
            Assert.Empty(announced);

            Assert.Single(host.Held).Announce();

            A11yEvent.EditorPaneFocused pane = Assert.IsType<A11yEvent.EditorPaneFocused>(Assert.Single(announced));
            Assert.Equal("note0", pane.Title);

            // Spoken, the landing is done: the next press withdraws nothing
            // and goes on from where focus arrived.
            host.Focused = ShellRegionKind.Editor;
            workspace.FocusNextPaneCommand.Execute(null);
            Assert.Equal(0, host.Withdrawals);
            Assert.Equal([ShellRegionKind.Editor, ShellRegionKind.RightPaneContent], host.Landed);
        }
    }

    /// <summary>A held landing that turns out untakeable (its focus refused,
    /// or only the load-failure notice arrived) resumes the SAME press past
    /// it: the next region receives focus once and speaks its own line, the
    /// held region never. A modal surface that opened meanwhile owns the keys,
    /// so nothing resumes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedHeldLandingResumesThePressPastIt(bool modalOpenedMeanwhile)
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            announced.Clear();
            host.Focused = ShellRegionKind.TabBar;
            host.Holds.Add(ShellRegionKind.Editor);
            workspace.FocusNextPaneCommand.Execute(null);
            Assert.Equal([ShellRegionKind.Editor], host.Landed);
            host.ModalSurfaceOpen = modalOpenedMeanwhile;

            Assert.Single(host.Held).FallThrough();

            if (modalOpenedMeanwhile)
            {
                Assert.Equal([ShellRegionKind.Editor], host.Landed);
                Assert.Empty(announced);
                return;
            }

            Assert.Equal([ShellRegionKind.Editor, ShellRegionKind.RightPaneContent], host.Landed);
            Assert.IsType<A11yEvent.LeafPanelShown>(Assert.Single(announced));
        }
    }

    /// <summary>R-10: a second press while a landing is held CANCELS it — the
    /// host lets go of it, once — and starts a fresh traversal FROM THE HELD
    /// REGION'S RING POSITION in the new press's direction. Focus on the tab
    /// bar, the editor held: F6 goes on to the right pane's content (itself
    /// held here, so the replacement is a token of its own); Shift+F6 goes
    /// back to the tab bar. The cancelled token, completed after its
    /// replacement was issued, does nothing — no line, no second traversal,
    /// no focus move — and the replacement still completes: one landing, one
    /// line.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASecondPressCancelsAHeldLanding(bool backward)
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            announced.Clear();
            host.Focused = ShellRegionKind.TabBar;
            host.Holds.Add(ShellRegionKind.Editor);
            host.Holds.Add(ShellRegionKind.RightPaneContent);
            workspace.FocusNextPaneCommand.Execute(null);
            (Action announceFirst, Action fallThroughFirst) = Assert.Single(host.Held);

            (backward ? workspace.FocusPreviousPaneCommand : workspace.FocusNextPaneCommand).Execute(null);

            A11yEvent tabBar = new A11yEvent.TabFocused("Tab bar. ", "note0", 1, 1);
            Assert.Equal(1, host.Withdrawals);
            if (backward)
            {
                Assert.Equal([ShellRegionKind.Editor, ShellRegionKind.TabBar], host.Landed);
                Assert.Equal(ShellRegionKind.TabBar, host.Focused);
                Assert.Equal([tabBar], announced);
                Assert.Single(host.Held);
            }
            else
            {
                Assert.Equal([ShellRegionKind.Editor, ShellRegionKind.RightPaneContent], host.Landed);
                Assert.Equal(ShellRegionKind.TabBar, host.Focused);
                Assert.Equal(2, host.Held.Count);
                Assert.NotSame(announceFirst, host.Held[1].Announce);
                Assert.NotSame(fallThroughFirst, host.Held[1].FallThrough);
                Assert.Empty(announced);
            }

            // The cancelled token completes after its replacement was issued.
            announceFirst();
            fallThroughFirst();

            Assert.Equal(1, host.Withdrawals);
            if (backward)
            {
                Assert.Equal([ShellRegionKind.Editor, ShellRegionKind.TabBar], host.Landed);
                Assert.Equal(ShellRegionKind.TabBar, host.Focused);
                Assert.Equal([tabBar], announced);
                return;
            }

            Assert.Equal([ShellRegionKind.Editor, ShellRegionKind.RightPaneContent], host.Landed);
            Assert.Equal(ShellRegionKind.TabBar, host.Focused);
            Assert.Empty(announced);
            host.Held[1].Announce();
            Assert.Equal([new A11yEvent.LeafPanelShown(workspace.ActiveLeaf.Title)], announced);
        }
    }

    /// <summary>R-10: the held region is the ring's position only while the
    /// host still held its landing with the reader exactly where the held
    /// press left them — the host answers (OD-12: its slot is the one answer).
    /// A landing the host already let go of (it completed, the view changed,
    /// the reader moved — even within one region) holds no position, and there
    /// is nothing to withdraw: the next press starts from where focus is —
    /// from the tab bar the editor, asked again; from the Files tree the tab
    /// bar.</summary>
    [Theory]
    [InlineData("the tab bar")]
    [InlineData("the Files tree")]
    public void APressAfterTheHostLetGoOfTheHeldLandingStartsFromFocus(string from)
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            announced.Clear();
            host.Focused = ShellRegionKind.TabBar;
            host.Holds.Add(ShellRegionKind.Editor);
            workspace.FocusNextPaneCommand.Execute(null);
            Assert.Single(host.Held);
            host.StillHeld = false;
            if (from == "the Files tree")
            {
                host.Focused = ShellRegionKind.Files;
            }

            workspace.FocusNextPaneCommand.Execute(null);

            Assert.Equal(0, host.Withdrawals);
            if (from == "the tab bar")
            {
                Assert.Equal([ShellRegionKind.Editor, ShellRegionKind.Editor], host.Landed);
                Assert.Equal(2, host.Held.Count);
                Assert.Empty(announced);
                return;
            }

            Assert.Equal([ShellRegionKind.Editor, ShellRegionKind.TabBar], host.Landed);
            Assert.Equal(ShellRegionKind.TabBar, host.Focused);
            Assert.Equal([new A11yEvent.TabFocused("Tab bar. ", "note0", 1, 1)], announced);
        }
    }

    /// <summary>R-10 (W7-6 §4's modal rule): a held landing whose success
    /// arrives while a modal surface is open is not spoken — the modal owns
    /// the keys — and the press is over: the next press has nothing to
    /// withdraw.</summary>
    [Fact]
    public void AHeldLandingCompletingUnderAModalIsNotSpoken()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            announced.Clear();
            host.Focused = ShellRegionKind.TabBar;
            host.Holds.Add(ShellRegionKind.Editor);
            workspace.FocusNextPaneCommand.Execute(null);
            (Action announce, _) = Assert.Single(host.Held);
            host.ModalSurfaceOpen = true;

            announce();

            Assert.Empty(announced);
            Assert.False(workspace.HoldsShellRegionLanding);
            host.ModalSurfaceOpen = false;
            host.Holds.Clear();
            workspace.FocusNextPaneCommand.Execute(null);
            Assert.Equal(0, host.Withdrawals);
        }
    }

    /// <summary>R-10: another route asking for the editor — the funnel behind
    /// every open, tab switch and pane move — withdraws the landing the ring
    /// holds, synchronously and once; its late completions then do nothing,
    /// and the next press starts from where focus is.</summary>
    [Fact]
    public void AnotherRouteRequestingTheEditorWithdrawsTheHeldLanding()
    {
        (WorkspaceViewModel workspace, FakeHost host, List<A11yEvent> announced, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            workspace.OpenPath("note0.md");
            announced.Clear();
            host.Focused = ShellRegionKind.TabBar;
            host.Holds.Add(ShellRegionKind.Editor);
            workspace.FocusNextPaneCommand.Execute(null);
            (Action announce, Action fallThrough) = Assert.Single(host.Held);

            workspace.RequestActiveEditorFocus();

            Assert.Equal(1, host.Withdrawals);
            Assert.False(workspace.HoldsShellRegionLanding);
            announce();
            fallThrough();
            Assert.Empty(announced);
            Assert.Equal([ShellRegionKind.Editor], host.Landed);

            workspace.FocusNextPaneCommand.Execute(null);
            Assert.Equal(1, host.Withdrawals);
            Assert.Equal([ShellRegionKind.Editor, ShellRegionKind.Editor], host.Landed);
        }
    }

    [Fact]
    public void TheVerbsAreAlwaysExecutable()
    {
        (WorkspaceViewModel workspace, FakeHost _, List<A11yEvent> _, FixtureVault fixture, VaultSession session) = Open();
        using (fixture)
        using (session)
        using (workspace)
        {
            Assert.True(workspace.FocusNextPaneCommand.CanExecute(null));
            Assert.True(workspace.FocusPreviousPaneCommand.CanExecute(null));
        }
    }
}
