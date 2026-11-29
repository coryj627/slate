// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-38b (#1665, the owner's CD27): what the editor popover does for
/// the modal surface. Its host says when it appears, when it goes and when its
/// session changes (Design 4), so the window can follow a popover the keys are
/// in, including one whose session a reload replaced while the old session
/// still says it is open. A hovered citation's popover a reader has moved into
/// is not closed under them by the hover's timer (Design 8, Call 6). And when a
/// preview resolves while the keys are on its loading body, they land on the
/// card that replaced it, not on the host (Design 9, Call 8).
/// </summary>
public sealed class EditorPopoverPresenceAndSwapTests
{
    private const string SourceText =
        "# Source\n\nPlain prose here.\n\n![[target#Destination]]\n\nA citation [@doe] here.\n";

    private const string TargetText = "# Lead\n\n## Destination\n\nSection body.\n";

    // ---- The presence event (Design 4) ------------------------------------------

    /// <summary>In the shipped shell: the host is heard when the popover opens,
    /// when it closes, and when a reload replaces the tab's session while it is
    /// open. Each time, what the host reads at the event is already the new
    /// state.</summary>
    [Fact]
    public void TheHostIsHeardWhenThePopoverOpensClosesAndItsSessionIsReplaced() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        host.Workspace.OpenPath("source.md");
        host.Settle();
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        EditorInteractionPopoverHost popover = PopoverHost(host);
        Assert.False(popover.IsVisible, "premise: the popover was drawn before it opened");
        var heard = new List<(bool Visible, EditorInteractionCoordinator? Session)>();
        void Heard(object? sender, EventArgs e)
        {
            if (ReferenceEquals(sender, popover))
            {
                heard.Add((popover.IsVisible, popover.InteractionSession));
            }
        }

        EditorInteractionPopoverHost.PresenceChanged += Heard;
        try
        {
            OpenWithoutTheKeys(interactions);
            host.Settle();
            Assert.True(popover.IsVisible, "premise: the open popover is not drawn");
            Assert.True(heard.Count > 0, "the host said nothing when the popover opened");
            Assert.Equal((true, interactions), heard[^1]);

            heard.Clear();
            interactions.ClosePopoverCommand.Execute(null);
            host.Settle();
            Assert.False(popover.IsVisible, "premise: the closed popover is still drawn");
            Assert.True(heard.Count > 0, "the host said nothing when the popover closed");
            Assert.Equal((false, interactions), heard[^1]);

            OpenWithoutTheKeys(interactions);
            host.Settle();
            heard.Clear();
            tab.ReplaceItem(tab.Item);
            host.Settle();
            EditorInteractionCoordinator after = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
            Assert.NotSame(interactions, after);
            Assert.True(interactions.IsPopoverOpen, "premise: the replaced session no longer says it is open");
            Assert.Same(after, popover.InteractionSession);
            Assert.False(popover.IsVisible, "the replaced session's popover is still drawn");
            Assert.True(heard.Count > 0, "the host said nothing when a reload replaced its session");
            Assert.Equal((false, after), heard[^1]);
        }
        finally
        {
            EditorInteractionPopoverHost.PresenceChanged -= Heard;
        }
    });

    /// <summary>With no window, so nothing about the host is drawn and its
    /// visibility never changes: a reload replaces the session of a tab whose
    /// popover is open, the old session still says it is open, and the host is
    /// heard with the new session. Only the session's own change says so.</summary>
    [Fact]
    public void TheHostIsHeardWhenAReloadReplacesTheSessionOfAnOpenPopover() => RunSta(() =>
    {
        using var vault = new BareVault();
        using WorkspaceTabViewModel tab = vault.Tab();
        EditorInteractionCoordinator before = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        var popover = new EditorInteractionPopoverHost { DataContext = tab };
        _ = popover.SetBinding(
            EditorInteractionPopoverHost.InteractionSessionProperty,
            new Binding(nameof(WorkspaceTabViewModel.EditorInteractions)));
        Assert.Same(before, popover.InteractionSession);
        OpenWithoutTheKeys(before);
        var heard = new List<EditorInteractionCoordinator?>();
        void Heard(object? sender, EventArgs e)
        {
            if (ReferenceEquals(sender, popover))
            {
                heard.Add(popover.InteractionSession);
            }
        }

        EditorInteractionPopoverHost.PresenceChanged += Heard;
        try
        {
            tab.ReplaceItem(tab.Item);
        }
        finally
        {
            EditorInteractionPopoverHost.PresenceChanged -= Heard;
        }

        EditorInteractionCoordinator after = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        Assert.NotSame(before, after);
        Assert.True(before.IsPopoverOpen, "premise: the replaced session no longer says it is open");
        Assert.False(popover.IsVisible, "premise: a host with no window is drawn");
        Assert.Same(after, popover.InteractionSession);
        Assert.True(heard.Count > 0, "the host said nothing when a reload replaced its session");
        Assert.Same(after, heard[^1]);
    });

    /// <summary>Red team F11: a host is heard on its own thread only, as a
    /// window and its hosts share one. A handler on this thread does not hear a
    /// host on another thread, which a handler on that thread does hear.</summary>
    [Fact]
    public void TheHostIsHeardOnItsOwnThreadOnly() => RunSta(() =>
    {
        var heardHere = new List<object?>();
        void HeardHere(object? sender, EventArgs e) => heardHere.Add(sender);
        EditorInteractionPopoverHost.PresenceChanged += HeardHere;
        object? hostThere = null;
        int heardThere = 0;
        try
        {
            StaThread.Run(
                () =>
                {
                    void HeardThere(object? sender, EventArgs e)
                    {
                        if (ReferenceEquals(sender, hostThere))
                        {
                            heardThere++;
                        }
                    }

                    EditorInteractionPopoverHost.PresenceChanged += HeardThere;
                    try
                    {
                        using var vault = new BareVault();
                        using WorkspaceTabViewModel tab = vault.Tab();
                        var popover = new EditorInteractionPopoverHost();
                        hostThere = popover;
                        popover.InteractionSession = tab.EditorInteractions;
                    }
                    finally
                    {
                        EditorInteractionPopoverHost.PresenceChanged -= HeardThere;
                    }
                },
                TimeSpan.FromSeconds(60),
                "the other thread's host timed out.");
        }
        finally
        {
            EditorInteractionPopoverHost.PresenceChanged -= HeardHere;
        }

        Assert.NotNull(hostThere);
        Assert.True(heardThere == 1, $"premise: the host's own thread heard it {heardThere} times");
        Assert.DoesNotContain(hostThere, heardHere);
    });

    // ---- A hovered popover the keys are in (Design 8, Call 6) ---------------------

    /// <summary>A hovered citation's popover that a screen reader's focus has
    /// moved into: the pointer leaves, the hover's close timer fires, and it
    /// stands down. The popover stays and the keys stay on its Close
    /// button.</summary>
    [Fact]
    public void AHoveredPopoverTheKeysAreInOutlastsTheHoverTimer() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;

        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);

        Assert.True(hovered.Interactions.IsPopoverOpen, "the hover timer closed a popover the keys are in");
        Assert.True(
            ReferenceEquals(hovered.Close, Keyboard.FocusedElement),
            $"the keys left Close for {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>The same popover with the keys left in the editor closes on the
    /// hover's timer, as it always has.</summary>
    [Fact]
    public void AHoveredPopoverTheKeysAreNotInClosesOnTheHoverTimer() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;

        hovered.LeaveWithThePointer();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
            "the hover timer left open a popover the keys are not in");

        Assert.Equal(ticks + 1, hovered.Interactions.CitationCloseTicksForTests);
        Assert.True(
            KeysFirstRecorder.TheKeysAreIn(hovered.Editor),
            $"the keys left the editor for {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>Once the keys leave a hovered popover the timer stood down for,
    /// it closes on the hover's timer, which their leaving starts again: not at
    /// once, so a reader who left by mistake has the hover's second to come
    /// back, and the close is the one a pointer's leaving gets.</summary>
    [Fact]
    public void AHoveredPopoverClosesOnTheHoverTimerOnceTheKeysLeaveIt() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;
        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);
        Assert.True(hovered.Interactions.IsPopoverOpen, "premise: the hover timer closed a popover the keys are in");

        Assert.True(hovered.Editor.FocusInputOwner(), "premise: the keys did not move to the editor");
        Assert.True(hovered.Interactions.IsPopoverOpen, "the popover closed the moment the keys left it");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
            "the popover stayed open after the keys left it");

        Assert.Equal(ticks + 2, hovered.Interactions.CitationCloseTicksForTests);
        Assert.True(
            KeysFirstRecorder.TheKeysAreIn(hovered.Editor),
            $"the keys left the editor for {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>The keys are on nothing while the window is away, and the
    /// window still remembers them on Close: the timer stands down, and they
    /// come back to Close on return.</summary>
    [Fact]
    public void AHoveredPopoverTheKeysAreInOutlastsTheHoverTimerWhileTheWindowIsAway() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;

        WindowActivation.GoAway(hovered.Host.Shell);
        hovered.Host.Settle();
        Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are on {Describe(Keyboard.FocusedElement)} with the window away");
        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);
        Assert.True(hovered.Interactions.IsPopoverOpen, "the hover timer closed the popover the keys were in while the window was away");

        WindowActivation.ComeBack(hovered.Host.Shell);
        hovered.Host.Settle();
        Assert.True(hovered.Interactions.IsPopoverOpen, "the popover closed when the window came back");
        Assert.True(
            ReferenceEquals(hovered.Close, Keyboard.FocusedElement),
            $"the keys came back to {Describe(Keyboard.FocusedElement)}, not to Close");
    });

    /// <summary>Red team F2: the keys in a Ctrl+E popover, the window away, and a
    /// reload replaces the session under them. The new session's popover is
    /// closed, so it does not take the keys the window remembers, and a hovered
    /// citation it opens later still closes on the hover's timer.</summary>
    [Fact]
    public void ASessionAReloadGivesWhileTheWindowIsAwayDoesNotHoldTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        host.Workspace.OpenPath("source.md");
        host.Settle();
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        EditorInteractionCoordinator before = LoadedInteractions(tab);
        host.Shell.Activate();
        host.Settle();
        Assert.True(before.PreviewEmbedAt(EmbedOffset));
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => before.IsPopoverOpen
                    && !before.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal)
                    && Keyboard.FocusedElement is Button button
                    && AutomationProperties.GetAutomationId(button) == "EditorPopoverClose",
                TimeSpan.FromSeconds(20)),
            $"premise: the Ctrl+E popover never opened with the keys on Close (they are on {Describe(Keyboard.FocusedElement)})");

        WindowActivation.GoAway(host.Shell);
        host.Settle();
        tab.ReplaceItem(tab.Item);
        host.Settle();
        WindowActivation.ComeBack(host.Shell);
        host.Settle();

        EditorInteractionCoordinator after = LoadedInteractions(tab);
        Assert.NotSame(before, after);
        after.HoverAt(CitationOffset);
        host.Settle();
        Assert.True(after.IsPopoverOpen, "premise: resting on the citation opened no popover");
        Assert.Equal("Citation", after.PopoverTitle);
        Assert.False(PopoverHost(host).IsKeyboardFocusWithin, $"premise: the keys are in the hovered popover, on {Describe(Keyboard.FocusedElement)}");
        int ticks = after.CitationCloseTicksForTests;

        after.ClearCitationHover();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !after.IsPopoverOpen, TimeSpan.FromSeconds(10)),
            "the hover timer stood down for a session whose popover never held the keys");
        Assert.Equal(ticks + 1, after.CitationCloseTicksForTests);
    });

    /// <summary>Red team F3: the keys go from the popover into a context menu
    /// opened on one of its fields, then leave the menu for the editor, outside
    /// the popover. The popover hears that they left, and closes on the hover's
    /// timer.</summary>
    [Fact]
    public void AHoveredPopoverClosesOnTheHoverTimerOnceTheKeysLeaveItFromAFieldsMenu() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        TextBox body = ShownShell.Descendants(PopoverHost(hovered.Host)).OfType<TextBox>()
            .Single(box => AutomationProperties.GetName(box) == "Preview content");
        var copy = new MenuItem { Header = "Copy" };
        var menu = new ContextMenu();
        _ = menu.Items.Add(copy);
        body.ContextMenu = menu;
        try
        {
            Assert.True(body.Focus(), "premise: the popover's field refused the keys");
            menu.PlacementTarget = body;
            menu.IsOpen = true;
            hovered.Host.Settle();
            _ = copy.Focus();
            hovered.Host.Settle();
            if (!ReferenceEquals(copy, Keyboard.FocusedElement))
            {
                _ = KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu(
                    $"the field's menu left the keys on {Describe(Keyboard.FocusedElement)}");
            }

            Assert.True(hovered.Editor.FocusInputOwner(), "premise: the keys did not leave the menu for the editor");
            hovered.Host.Settle();
            Assert.True(
                KeysFirstRecorder.TheKeysAreIn(hovered.Editor),
                $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not in the editor");
            int ticks = hovered.Interactions.CitationCloseTicksForTests;

            hovered.LeaveWithThePointer();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
                "the hover timer stood down after the keys left the popover from its field's menu");
            Assert.True(hovered.Interactions.CitationCloseTicksForTests > ticks, "something other than the hover timer closed it");
        }
        finally
        {
            menu.IsOpen = false;
        }
    });

    /// <summary>Codex round 1: a hovered popover the keys are in, the pointer
    /// gone, and the palette opened over it. The keys are in the palette, whose
    /// dismissal gives them back to the popover, so the hover's timer goes on
    /// standing down beneath it; when the palette is dismissed, as Escape
    /// dismisses it, the popover is still there and the keys are back in
    /// it.</summary>
    [Fact]
    public void AHoveredPopoverTheKeysAreInOutlastsTheHoverTimerUnderASurfaceOpenedOverIt() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;
        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);
        Assert.True(hovered.Interactions.IsPopoverOpen, "premise: the hover timer closed a popover the keys are in");
        EditorInteractionPopoverHost popover = PopoverHost(hovered.Host);
        CommandPaletteViewModel palette = hovered.Host.Lifecycle.Palette;

        palette.Open();
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => palette.IsOpen && Keyboard.FocusedElement is DependencyObject keys && !popover.IsAncestorOf(keys),
                TimeSpan.FromSeconds(10)),
            $"premise: the palette did not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
        hovered.Host.Settle();
        Assert.Equal(ModalSurface.CommandPalette, hovered.Host.Shell.OpenModalSurface);
        ticks = hovered.Interactions.CitationCloseTicksForTests;
        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);
        Assert.True(hovered.Interactions.IsPopoverOpen, "the hovered popover closed beneath the palette");

        palette.Dismiss();
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => !palette.IsOpen && Keyboard.FocusedElement is DependencyObject keys && popover.IsAncestorOf(keys),
                TimeSpan.FromSeconds(10)),
            $"the palette's dismissal left the keys on {Describe(Keyboard.FocusedElement)}, not in the popover");
        hovered.Host.Settle();
        Assert.True(hovered.Interactions.IsPopoverOpen, "the hovered popover closed as the palette went");
    });

    /// <summary>Codex round 2: the palette over a hovered popover the keys were
    /// in, and the window goes away and comes back. Away is no leave, so when
    /// the palette is cancelled the keys are back in the popover and its hover
    /// timer still stands down.</summary>
    [Fact]
    public void AHoveredPopoverUnderThePaletteStillStandsDownWhenThePaletteIsCancelledAfterTheWindowComesBack() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        CommandPaletteViewModel palette = hovered.OpenThePaletteOverThePopoverAndGoAwayAndBack();

        palette.Dismiss();
        EditorInteractionPopoverHost popover = PopoverHost(hovered.Host);
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => !palette.IsOpen && Keyboard.FocusedElement is DependencyObject keys && popover.IsAncestorOf(keys),
                TimeSpan.FromSeconds(10)),
            $"premise: the palette's cancellation left the keys on {Describe(Keyboard.FocusedElement)}, not in the popover");
        int ticks = hovered.Interactions.CitationCloseTicksForTests;
        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);

        Assert.True(hovered.Interactions.IsPopoverOpen, "the hover timer closed the popover the keys came back into");
        Assert.True(
            Keyboard.FocusedElement is DependencyObject now && popover.IsAncestorOf(now),
            $"the keys left the popover for {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>Codex round 2: the palette over a hovered popover the keys were
    /// in, the window away and back, and then the keys move out of the palette
    /// to somewhere outside the popover, as a command run from it moves them:
    /// the palette closes and the editor takes the keys in the same turn. The
    /// popover hears that they left: its hover timer resumes and it
    /// closes.</summary>
    [Fact]
    public void AHoveredPopoverUnderThePaletteClosesOnTheHoverTimerWhenTheKeysMoveOutAfterTheWindowComesBack() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        CommandPaletteViewModel palette = hovered.OpenThePaletteOverThePopoverAndGoAwayAndBack();
        try
        {
            int ticks = hovered.Interactions.CitationCloseTicksForTests;
            palette.Dismiss();
            Assert.True(hovered.Editor.FocusInputOwner(), "premise: the keys did not move from the palette to the editor");
            hovered.Host.Settle();
            Assert.True(
                KeysFirstRecorder.TheKeysAreIn(hovered.Editor),
                $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not in the editor");

            Assert.True(
                PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
                "the hover timer stood down after the keys moved out of the palette, outside the popover");
            Assert.True(hovered.Interactions.CitationCloseTicksForTests > ticks, "something other than the hover timer closed it");
        }
        finally
        {
            palette.Dismiss();
        }
    });

    /// <summary>The second delta red team's E2: a hovered popover the keys are
    /// in, and another window of the app, as the reading table's is, takes
    /// them. They are away from the shell, not gone from the popover: the hover
    /// timer still stands down, and back in the shell they are in the popover
    /// again.</summary>
    [Fact]
    public void AHoveredPopoverTheKeysAreInOutlastsTheHoverTimerWhileAnotherWindowHoldsThem() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;
        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);
        var field = new TextBox();
        var table = new Window
        {
            Owner = hovered.Host.Shell,
            Content = field,
            Width = 320,
            Height = 200,
            Left = -20_000,
            Top = -20_000,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false,
        };
        try
        {
            table.Show();
            _ = table.Activate();
            _ = field.Focus();
            hovered.Host.Settle();
            if (!table.IsActive || !ReferenceEquals(field, Keyboard.FocusedElement))
            {
                SkipWhereTheDesktopRefuses(
                    $"the second window the keys (they are on {Describe(Keyboard.FocusedElement)})",
                    "whether a hovered popover outlasts its timer while another window holds the keys");
            }

            ticks = hovered.Interactions.CitationCloseTicksForTests;
            hovered.LeaveWithThePointer();
            hovered.WaitForTheHoverTimer(ticks + 1);
            Assert.True(hovered.Interactions.IsPopoverOpen, "the hover timer closed the popover while another window held the keys");

            ComeBackToTheShellOrSkip(hovered.Host.Shell, "whether the keys come back to a hovered popover from another window");
            EditorInteractionPopoverHost popover = PopoverHost(hovered.Host);
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Keyboard.FocusedElement is DependencyObject keys && popover.IsAncestorOf(keys),
                    TimeSpan.FromSeconds(10)),
                $"back in the shell the keys are on {Describe(Keyboard.FocusedElement)}, not in the popover");
            Assert.True(hovered.Interactions.IsPopoverOpen, "the popover closed as the keys came back");
        }
        finally
        {
            table.Close();
        }
    });

    /// <summary>The merge judge's minor 1: the keys go from the popover's Close to
    /// another window of the app on the shell's thread, as the reading view's
    /// Table window takes them, and a real activation brings the shell back more
    /// than two seconds later. At the shell's Activated the keys are still on the
    /// other window's element, with the shell already active; they are away, not
    /// gone, so the popover counts and the foreground route declines: no rescan,
    /// the popover stays open, and the keys come back to its Close. Skips where
    /// the desktop refuses the shell, the other window or the return the
    /// foreground (#1680).</summary>
    [Fact]
    public void AReturnFromAnotherWindowOfTheAppDoesNotRescanWhileTheKeysAreInThePopover() => RunSta(() =>
    {
        const string measured = "whether a return from another window of the app rescans under the popover";
        using CommandPaletteTests.ShippedShellHost host = NewShippedShell();
        WorkspaceViewModel workspace = host.AttachWorkspace(_ => { }, "source.md");
        workspace.ShellRegionHost = host.Shell;
        SettleShipped(host);
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(workspace.ActiveGroup.ActiveTab!.EditorInteractions);
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();
        SettleShipped(host);
        // The window's first activation, which never rescans.
        _ = host.Shell.Activate();
        if (!PumpedDispatcher.PumpUntil(() => host.Shell.IsActive, TimeSpan.FromSeconds(10)))
        {
            SkipWhereTheDesktopRefuses("the shell the foreground", measured);
        }

        Assert.True(interactions.PreviewEmbedAt(EmbedOffset));
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => interactions.IsPopoverOpen
                    && !interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal)
                    && Keyboard.FocusedElement is Button button
                    && AutomationProperties.GetAutomationId(button) == "EditorPopoverClose",
                TimeSpan.FromSeconds(20)),
            $"premise: the preview never opened with the keys on its Close (they are on {Describe(Keyboard.FocusedElement)})");
        SettleShipped(host);
        IInputElement close = Keyboard.FocusedElement!;
        var atActivated = new List<string>();
        Window? keysWindowAtActivated = null;
        string keysAtActivated = "nothing";
        void Activated(object? sender, EventArgs e)
        {
            keysWindowAtActivated = Keyboard.FocusedElement is DependencyObject keys ? Window.GetWindow(keys) : null;
            keysAtActivated = Describe(Keyboard.FocusedElement);
            atActivated.Add($"{host.Shell.OpenModalSurface?.ToString() ?? "nothing"} (the keys on {keysAtActivated}, "
                + $"the route's modal answer {host.Lifecycle.ModalSurfaceOpen?.Invoke()})");
        }
        Task before = host.Lifecycle.RescanCompletion;
        var field = new TextBox();
        var table = new Window
        {
            Owner = host.Shell,
            Title = "Table",
            Content = field,
            Width = 320,
            Height = 200,
            Left = -20_000,
            Top = -20_000,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false,
        };
        host.Shell.Activated += Activated;
        try
        {
            table.Show();
            _ = table.Activate();
            _ = field.Focus();
            SettleShipped(host);
            if (!table.IsActive || !ReferenceEquals(field, Keyboard.FocusedElement))
            {
                SkipWhereTheDesktopRefuses(
                    $"the second window the keys (they are on {Describe(Keyboard.FocusedElement)})", measured);
            }

            // The scenario: the route forwards a rescan only after two seconds away.
            _ = PumpedDispatcher.PumpUntil(() => false, ForegroundRescanRoute.MinimumAway + TimeSpan.FromMilliseconds(300));
            ComeBackToTheShellOrSkip(host.Shell, measured);
            SettleShipped(host);

            string at = Assert.Single(atActivated);

            // The premise, measured (the last delta red team's G6): at the shell's
            // Activated the keys are still in the other window. Where a desktop has
            // already moved them, the return proves nothing about another window.
            if (!ReferenceEquals(keysWindowAtActivated, table))
            {
                SkipWhereTheDesktopRefuses(
                    $"the keys staying in the other window until the shell's Activated (they were on {keysAtActivated})", measured);
            }

            Assert.StartsWith("EditorPopover ", at, StringComparison.Ordinal);
            Assert.EndsWith("the route's modal answer True)", at, StringComparison.Ordinal);
            Assert.True(ReferenceEquals(before, host.Lifecycle.RescanCompletion), $"the return rescanned under the popover ({at})");
            Assert.True(interactions.IsPopoverOpen, "the return closed the popover");
            Assert.True(
                ReferenceEquals(close, Keyboard.FocusedElement),
                $"the keys came back to {Describe(Keyboard.FocusedElement)}, not to the popover's Close");
        }
        finally
        {
            host.Shell.Activated -= Activated;
            table.Close();
        }
    });

    /// <summary>The second delta red team's E3: a hovered popover the keys are
    /// in, and the keys left on the active window itself. Stranded there, they
    /// are not away: that is a leave, and the popover closes on the hover
    /// timer.</summary>
    [Fact]
    public void AHoveredPopoverClosesOnTheHoverTimerWhenTheKeysAreLeftOnTheActiveWindow() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;
        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);

        // The window hands keys given to it on to the element it remembers, so
        // it remembers none first, as when that element has gone.
        FocusManager.SetFocusedElement(hovered.Host.Shell, null);
        _ = Keyboard.Focus(hovered.Host.Shell);
        hovered.Host.Settle();
        Assert.True(
            ReferenceEquals(hovered.Host.Shell, Keyboard.FocusedElement) && hovered.Host.Shell.IsActive,
            $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not on the active window");

        Assert.True(
            PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
            "the hover timer stood down with the keys stranded on the active window");
    });

    /// <summary>Codex round 4: a hovered popover the keys are in, another window
    /// of the app takes them, and the reader comes back by UI Automation
    /// straight to the editor's text, not into the popover. The popover hears
    /// the keys come back outside it: the hover timer runs again and closes
    /// it.</summary>
    [Fact]
    public void AHoveredPopoverClosesOnTheHoverTimerWhenTheKeysComeBackFromAnotherWindowStraightToTheEditor() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysInAndLeaveWithThePointer();
        Window table = hovered.AnotherWindowTakesTheKeys();
        try
        {
            int ticks = hovered.Interactions.CitationCloseTicksForTests;
            hovered.ComeBackStraightToTheEditor();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
                "the hover timer stood down after the keys came back from another window to the editor");
            Assert.True(hovered.Interactions.CitationCloseTicksForTests > ticks, "something other than the hover timer closed it");
        }
        finally
        {
            table.Close();
        }
    });

    /// <summary>Codex round 4: the same with the window away and the keys on
    /// nothing, then straight back to the editor.</summary>
    [Fact]
    public void AHoveredPopoverClosesOnTheHoverTimerWhenTheKeysComeBackFromNothingStraightToTheEditor() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysInAndLeaveWithThePointer();
        WindowActivation.GoAway(hovered.Host.Shell);
        hovered.Host.Settle();
        Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are on {Describe(Keyboard.FocusedElement)} with the window away");
        int ticks = hovered.Interactions.CitationCloseTicksForTests;

        hovered.ComeBackStraightToTheEditor();

        Assert.True(
            PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
            "the hover timer stood down after the keys came back from nothing to the editor");
        Assert.True(hovered.Interactions.CitationCloseTicksForTests > ticks, "something other than the hover timer closed it");
    });

    /// <summary>Codex round 4: the keys from the popover into a context menu on
    /// one of its fields, the window away, and then straight back to the
    /// editor.</summary>
    [Fact]
    public void AHoveredPopoverClosesOnTheHoverTimerWhenTheKeysComeBackFromAFieldsMenuStraightToTheEditor() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysInAndLeaveWithThePointer();
        TextBox body = ShownShell.Descendants(PopoverHost(hovered.Host)).OfType<TextBox>()
            .Single(box => AutomationProperties.GetName(box) == "Preview content");
        var copy = new MenuItem { Header = "Copy" };
        var menu = new ContextMenu();
        _ = menu.Items.Add(copy);
        body.ContextMenu = menu;
        try
        {
            Assert.True(body.Focus(), "premise: the popover's field refused the keys");
            menu.PlacementTarget = body;
            menu.IsOpen = true;
            hovered.Host.Settle();
            _ = copy.Focus();
            hovered.Host.Settle();
            if (!ReferenceEquals(copy, Keyboard.FocusedElement))
            {
                _ = KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu(
                    $"the field's menu left the keys on {Describe(Keyboard.FocusedElement)}");
            }

            WindowActivation.GoAway(hovered.Host.Shell);
            hovered.Host.Settle();
            Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are on {Describe(Keyboard.FocusedElement)} with the window away");
            int ticks = hovered.Interactions.CitationCloseTicksForTests;

            hovered.ComeBackStraightToTheEditor();

            Assert.True(
                PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
                "the hover timer stood down after the keys came back from a field's menu to the editor");
            Assert.True(hovered.Interactions.CitationCloseTicksForTests > ticks, "something other than the hover timer closed it");
        }
        finally
        {
            menu.IsOpen = false;
        }
    });

    // ---- The shared walk (red team F13, Codex round 2) ---------------------------

    /// <summary>A popover host collapsed while its session still says the
    /// popover is open does not count: the keys are in no open popover.</summary>
    [Fact]
    public void ACollapsedHostDoesNotCountAsAnOpenPopover() => RunSta(() =>
    {
        using var plain = new PlainPopover();

        plain.Host.Visibility = Visibility.Collapsed;
        plain.Window.UpdateLayout();

        Assert.False(plain.Host.IsVisible, "premise: the host is still drawn");
        Assert.True(plain.Interactions.IsPopoverOpen, "premise: the session no longer says the popover is open");
        Assert.False(
            EditorInteractionPopoverHost.KeysAreInAnOpenPopover(plain.Inside, plain.Window),
            "the keys counted as in an open popover whose host is collapsed");
    });

    /// <summary>A popover host whose session a reload disposed does not count,
    /// though the disposed session still says the popover is open.</summary>
    [Fact]
    public void ADisposedSessionDoesNotCountAsAnOpenPopover() => RunSta(() =>
    {
        using var plain = new PlainPopover();

        plain.Tab.ReplaceItem(plain.Tab.Item);

        Assert.True(plain.Interactions.IsDisposed, "premise: the reload did not dispose the session");
        Assert.True(plain.Interactions.IsPopoverOpen, "premise: the disposed session no longer says the popover is open");
        Assert.Same(plain.Interactions, plain.Host.InteractionSession);
        Assert.False(
            EditorInteractionPopoverHost.KeysAreInAnOpenPopover(plain.Inside, plain.Window),
            "the keys counted as in an open popover whose session is disposed");
    });

    /// <summary>The guard is the host's, not the remembered element's: with the
    /// window away and the preview resolved, the element the window remembers is
    /// the collapsed loading body, and its host is shown and open. The popover
    /// still counts, so the window's return is still no rescan.</summary>
    [Fact]
    public void ThePopoverStillCountsWithTheWindowAwayAndTheLoadingBodyItRemembersGone() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);
        TextBox body = loading.TabToTheLoadingBody();
        WindowActivation.GoAway(host.Shell);
        host.Settle();
        loading.Resolve();

        Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are on {Describe(Keyboard.FocusedElement)} with the window away");
        Assert.True(ReferenceEquals(body, FocusManager.GetFocusedElement(host.Shell)), "premise: the window does not remember the loading body");
        Assert.False(body.IsVisible, "premise: the loading body is still drawn");
        Assert.True(PopoverHost(host).IsVisible && loading.Interactions.IsPopoverOpen, "premise: the popover is not shown and open");
        Assert.True(
            EditorInteractionPopoverHost.KeysAreInAnOpenPopover(null, host.Shell),
            "the popover stopped counting when the loading body the window remembers went");
        Assert.Equal(ModalSurface.EditorPopover, host.Shell.OpenModalSurface);
    });

    // ---- The loading swap (Design 9, Call 8) --------------------------------------

    /// <summary>Red team F4 and delta D1, as WPF hears the window go: the keys on
    /// the loading body, the window away, and the preview resolves while it is
    /// away. Nothing moves the keys then; on return the window's restore finds
    /// the body gone and lands them in the popover, on the card's first stop,
    /// not on nothing.</summary>
    [Fact]
    public void TheKeysOnTheLoadingBodyLandOnTheCardWhenItResolvesWhileTheWindowIsAway() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);
        TextBox body = loading.TabToTheLoadingBody();
        WindowActivation.GoAway(host.Shell);
        host.Settle();
        Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are on {Describe(Keyboard.FocusedElement)} with the window away");
        Assert.True(
            ReferenceEquals(body, FocusManager.GetFocusedElement(host.Shell)),
            "premise: the window does not remember the keys on the loading body");

        loading.Resolve();
        Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
        Assert.True(
            Keyboard.FocusedElement is null,
            $"the resolve moved the keys to {Describe(Keyboard.FocusedElement)} while the window was away");
        WindowActivation.ComeBack(host.Shell);
        host.Settle();

        UIElement first = Assert.IsAssignableFrom<UIElement>(FirstStopIn(loading.Preview));
        Assert.True(
            ReferenceEquals(first, Keyboard.FocusedElement),
            $"the keys came back to {Describe(Keyboard.FocusedElement)}, not to the card's first stop, {Describe(first)}");
    });

    /// <summary>Red team F4 and delta D1, with another program in front: a window
    /// of its own on a thread of its own takes the foreground, so Win32 focus
    /// leaves the shell and its keys are on nothing, and then the preview
    /// resolves. The shell is not activated, brought forward or flashed: no
    /// Activated is raised, the foreground stays the other window's, the
    /// shell's thread gets no Win32 focus window, and the shell hook, where
    /// Windows names each window it activates or flashes, names the shell for
    /// neither. Back in the shell, the keys land on the card's first
    /// stop.</summary>
    [Fact]
    public void APreviewThatResolvesBehindAnotherAppLeavesTheWindowAloneAndTheKeysLandOnTheCardOnReturn() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);
        TextBox body = loading.TabToTheLoadingBody();
        IntPtr shell = new WindowInteropHelper(host.Shell).Handle;
        const string measured = "whether a resolve behind another program activates, raises or flashes the shell";
        TakeTheForegroundOrSkip(shell, () => host.Shell.Activate(), measured);
        host.Settle();
        Assert.True(ReferenceEquals(body, Keyboard.FocusedElement), $"premise: the keys are on {Describe(Keyboard.FocusedElement)} with the shell in front");

        using var other = new AnotherApp();
        TakeTheForegroundOrSkip(other.Handle, () => { }, measured);
        if (!PumpedDispatcher.PumpUntil(() => !host.Shell.IsActive && Keyboard.FocusedElement is null, TimeSpan.FromSeconds(10))
            || AwayNative.GetFocus() != IntPtr.Zero)
        {
            SkipWhereTheDesktopRefuses(
                $"the other program the shell's keys (the shell is active={host.Shell.IsActive}, its keys on {Describe(Keyboard.FocusedElement)})",
                measured);
        }

        Assert.True(
            ReferenceEquals(body, FocusManager.GetFocusedElement(host.Shell)),
            "premise: the shell does not remember the keys on the loading body");
        int activated = 0;
        host.Shell.Activated += (_, _) => activated++;
        other.Sync();
        // The hook is a measure only where it heard the other window take the
        // foreground: a desktop with no shell to post its messages hears nothing.
        bool theHookHears = other.ListensToTheShell && other.ShellHookNamed(other.Handle).Count > 0;
        other.ForgetTheShellHook();

        loading.Resolve();
        other.Sync();

        Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
        Assert.True(activated == 0, $"the resolve raised Activated {activated} times behind another program");
        Assert.True(AwayNative.GetForegroundWindow() == other.Handle, "the resolve took the foreground from another program");
        Assert.False(host.Shell.IsActive, "the resolve activated the shell behind another program");
        Assert.True(AwayNative.GetFocus() == IntPtr.Zero, "the resolve gave the shell's thread a Win32 focus window behind another program");
        Assert.True(Keyboard.FocusedElement is null, $"the resolve moved the keys to {Describe(Keyboard.FocusedElement)} behind another program");
        if (theHookHears)
        {
            Assert.True(
                other.ShellHookNamed(shell).Count == 0,
                "the shell hook named the shell after the resolve: " + string.Join(", ", other.ShellHookNamed(shell)));
        }

        TakeTheForegroundOrSkip(shell, () => host.Shell.Activate(), measured);
        ComeBackToTheShellOrSkip(host.Shell, measured);
        host.Settle();

        UIElement first = Assert.IsAssignableFrom<UIElement>(FirstStopIn(loading.Preview));
        Assert.True(
            ReferenceEquals(first, Keyboard.FocusedElement),
            $"the keys came back to {Describe(Keyboard.FocusedElement)}, not to the card's first stop, {Describe(first)}");
    });

    /// <summary>Codex round 1: another window of the app, as the reading table's
    /// is, holds the keys while the preview resolves. Its keys stay there, and
    /// back in the shell they land on the card's first stop, where the restore
    /// finds the loading body it remembered gone.</summary>
    [Fact]
    public void TheKeysLandOnTheCardWhenItResolvesWhileAnotherWindowHoldsThem() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);
        TextBox body = loading.TabToTheLoadingBody();
        var field = new TextBox();
        var table = new Window
        {
            Owner = host.Shell,
            Content = field,
            Width = 320,
            Height = 200,
            Left = -20_000,
            Top = -20_000,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false,
        };
        try
        {
            table.Show();
            _ = table.Activate();
            _ = field.Focus();
            host.Settle();
            if (!table.IsActive || !ReferenceEquals(field, Keyboard.FocusedElement))
            {
                SkipWhereTheDesktopRefuses(
                    $"the second window the keys (they are on {Describe(Keyboard.FocusedElement)})",
                    "where the keys land after a resolve while another window holds them");
            }

            Assert.True(
                ReferenceEquals(body, FocusManager.GetFocusedElement(host.Shell)),
                "premise: the shell does not remember the keys on the loading body");

            loading.Resolve();
            Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
            Assert.True(
                ReferenceEquals(field, Keyboard.FocusedElement),
                $"the resolve took the keys from the other window to {Describe(Keyboard.FocusedElement)}");

            ComeBackToTheShellOrSkip(host.Shell, "where the keys land after a resolve while another window holds them");
            host.Settle();

            UIElement first = Assert.IsAssignableFrom<UIElement>(FirstStopIn(loading.Preview));
            Assert.True(
                ReferenceEquals(first, Keyboard.FocusedElement),
                $"the keys came back to {Describe(Keyboard.FocusedElement)}, not to the card's first stop, {Describe(first)}");
        }
        finally
        {
            table.Close();
        }
    });

    /// <summary>Delta red team D3: the palette opened over the loading popover,
    /// the preview resolves beneath it, and the palette is dismissed, as Escape
    /// dismisses it. Its restore finds the loading body gone and lands the keys
    /// on the card's first stop, inside the popover.</summary>
    [Fact]
    public void TheKeysLandOnTheCardWhenItResolvesUnderThePaletteAndThePaletteIsDismissed() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);
        _ = loading.TabToTheLoadingBody();
        EditorInteractionPopoverHost popover = PopoverHost(host);
        CommandPaletteViewModel palette = host.Lifecycle.Palette;
        palette.Open();
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => palette.IsOpen && Keyboard.FocusedElement is DependencyObject keys && !popover.IsAncestorOf(keys),
                TimeSpan.FromSeconds(10)),
            $"premise: the palette did not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
        host.Settle();

        loading.Resolve();
        Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
        Assert.True(palette.IsOpen, "premise: the palette closed as the preview resolved");
        palette.Dismiss();
        Assert.True(PumpedDispatcher.PumpUntil(() => !palette.IsOpen, TimeSpan.FromSeconds(10)), "premise: the palette did not close");
        host.Settle();

        UIElement first = Assert.IsAssignableFrom<UIElement>(FirstStopIn(loading.Preview));
        Assert.True(
            ReferenceEquals(first, Keyboard.FocusedElement),
            $"the palette's dismissal left the keys on {Describe(Keyboard.FocusedElement)}, not on the card's first stop, {Describe(first)}");
    });

    /// <summary>The second delta red team's E1: the keys on the loading body,
    /// Quick Open or Search opened over the popover by its chord, the preview
    /// resolves beneath it, and Escape. The overlay goes before its restore
    /// runs, and WPF leaves the keys on the active window, where they are
    /// stranded, not away: no popover counts, so the restore runs and lands
    /// them on the card's first stop. With the keys in the popover it counts
    /// again, and no sheet or overlay is left open.</summary>
    [Theory]
    [InlineData("Quick Open")]
    [InlineData("Search")]
    public void TheKeysLandOnTheCardWhenItResolvesUnderAnOverlayAndEscapeClosesIt(string overlay) => RunSta(() =>
    {
        using CommandPaletteTests.ShippedShellHost host = NewShippedShell();
        QuickSwitcherViewModel switcher = host.AttachQuickOpen();
        // Quick Open's dismissal reaches the window through the lifecycle, which
        // relays it as its workspace assembly wires it; a switcher attached
        // through the setter has no relay otherwise (ShownShell.RelayFocusBoundaries'
        // shape).
        switcher.Dismissed += (EventHandler)Delegate.CreateDelegate(
            typeof(EventHandler),
            host.Lifecycle,
            typeof(VaultLifecycleViewModel).GetMethod(
                "QuickSwitcher_Dismissed", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? throw new InvalidOperationException("The lifecycle's Quick Open dismissal relay is gone"));
        WorkspaceViewModel workspace = host.AttachWorkspace(_ => { }, "target.md");
        workspace.ShellRegionHost = host.Shell;
        void Settle()
        {
            for (int turn = 0; turn < 3; turn++)
            {
                host.Shell.UpdateLayout();
                PumpedDispatcher.Drain();
            }
        }

        bool Press(Key key, ModifierKeys modifiers = ModifierKeys.None)
        {
            IInputElement target = Keyboard.FocusedElement ?? host.Shell;
            bool handled = target is UIElement element ? host.Press(element, key, modifiers) : host.Press(target, key, modifiers);
            Settle();
            return handled;
        }

        using var park = new ParkedResolve(workspace);
        var loading = new LoadingPreview(
            host.Shell, workspace, Settle, park, () => workspace.OpenPath("source.md", WorkspaceOpenTarget.NewTab));
        _ = loading.TabToTheLoadingBody();
        bool IsOpen() => overlay == "Quick Open" ? switcher.IsOpen : host.Lifecycle.Search.IsOpen;

        _ = overlay == "Quick Open" ? Press(Key.O, ModifierKeys.Control) : Press(Key.F, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => IsOpen() && Keyboard.FocusedElement is DependencyObject keys && !loading.Popover.IsAncestorOf(keys),
                TimeSpan.FromSeconds(10)),
            $"premise: {overlay} did not open over the popover with the keys (they are on {Describe(Keyboard.FocusedElement)})");
        loading.Resolve();
        Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
        Assert.True(IsOpen(), $"premise: {overlay} closed as the preview resolved");

        _ = Press(Key.Escape);
        Assert.True(PumpedDispatcher.PumpUntil(() => !IsOpen(), TimeSpan.FromSeconds(10)), $"premise: Escape did not close {overlay}");
        Settle();

        UIElement first = Assert.IsAssignableFrom<UIElement>(FirstStopIn(loading.Preview));
        Assert.True(
            ReferenceEquals(first, Keyboard.FocusedElement),
            $"{overlay}'s Escape left the keys on {Describe(Keyboard.FocusedElement)}, not on the card's first stop, {Describe(first)}");
        Assert.Equal(ModalSurface.EditorPopover, host.Shell.OpenModalSurface);
        Assert.False(host.Shell.IsModalSurfaceOpen, $"a sheet or overlay is still open after {overlay}'s Escape");
    });

    /// <summary>The keys on the loading body when the preview resolves: the body
    /// collapses and the card replaces it, and the keys land on the card's first
    /// stop, the element that took the place of the one the reader was on, not
    /// on the popover's host.</summary>
    [Fact]
    public void TheKeysOnTheLoadingBodyLandOnTheResolvedPreviewsFirstStop() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);
        TextBox body = loading.TabToTheLoadingBody();

        loading.Resolve();

        Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
        Assert.False(body.IsVisible, "premise: the loading body is still drawn");
        UIElement first = Assert.IsAssignableFrom<UIElement>(FirstStopIn(loading.Preview));
        Assert.True(
            ReferenceEquals(first, Keyboard.FocusedElement),
            $"the keys are on {Describe(Keyboard.FocusedElement)}, not on the card's first stop, {Describe(first)}");
    });

    /// <summary>The keys on Close when the preview resolves stay on Close.</summary>
    [Fact]
    public void TheKeysOnCloseStayThereWhenThePreviewResolves() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);

        loading.Resolve();

        Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
        Assert.True(
            ReferenceEquals(loading.Close, Keyboard.FocusedElement),
            $"the keys left Close for {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>A resolved card always has its header to stop on, so this one's
    /// content is turned off as it arrives and offers none: the keys on the
    /// loading body land on the preview itself, never on the host and never
    /// outside the popover.</summary>
    [Fact]
    public void TheKeysOnTheLoadingBodyLandOnThePreviewWhenItOffersNoStop() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);
        _ = loading.TabToTheLoadingBody();
        EditorEmbedPreviewView preview = loading.Preview;
        void TurnTheCardOff(object? sender, PropertyChangedEventArgs change)
        {
            if (change.PropertyName == nameof(EditorInteractionCoordinator.HasPopoverEmbed)
                && loading.Interactions.HasPopoverEmbed
                && preview.Content is UIElement card)
            {
                card.IsEnabled = false;
            }
        }

        loading.Interactions.PropertyChanged += TurnTheCardOff;
        try
        {
            loading.Resolve();
        }
        finally
        {
            loading.Interactions.PropertyChanged -= TurnTheCardOff;
        }

        Assert.True(preview.Content is UIElement { IsEnabled: false }, "premise: the card's content was not turned off");
        Assert.True(FirstStopIn(preview) is null, $"premise: the card still offers a stop, {Describe(FirstStopIn(preview))}");
        Assert.True(
            ReferenceEquals(preview, Keyboard.FocusedElement),
            $"the keys are on {Describe(Keyboard.FocusedElement)}, not on the preview");
    });

    /// <summary>A preview that resolves to an unavailable card keeps the loading
    /// body, with the card's sentence in it: the keys on it stay.</summary>
    [Fact]
    public void TheKeysOnTheLoadingBodyStayWhenThePreviewResolvesToAnUnavailableCard() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace, resolveFails: true);
        var loading = new LoadingPreview(host, park);
        TextBox body = loading.TabToTheLoadingBody();

        loading.Resolve();

        Assert.False(loading.Interactions.HasPopoverEmbed, "premise: the failed resolve showed a card");
        Assert.StartsWith("Embed preview unavailable", loading.Interactions.PopoverTitle, StringComparison.Ordinal);
        Assert.True(body.IsVisible, "premise: the unavailable card hid the body");
        Assert.True(
            ReferenceEquals(body, Keyboard.FocusedElement),
            $"the keys left the body for {Describe(Keyboard.FocusedElement)}");
    });

    // ---- Support ----------------------------------------------------------------

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "the editor popover presence and swap fact timed out.");

    /// <summary>The popover opened as a pointer's preview opens it, with no focus
    /// request: an unavailable embed's card, through the presenter the resolve
    /// uses.</summary>
    private static void OpenWithoutTheKeys(EditorInteractionCoordinator interactions)
    {
        interactions.PresentUnavailableEmbedForTests("target", 5, new EmbedUnresolvedReason.TargetNotFound("target"));
        Assert.True(interactions.IsPopoverOpen, "premise: the popover did not open");
    }

    /// <summary>The shell's one popover host: one group, one tab shown.</summary>
    private static EditorInteractionPopoverHost PopoverHost(ShownShell host)
    {
        EditorInteractionPopoverHost[] hosts = [.. ShownShell.Descendants(host.Shell).OfType<EditorInteractionPopoverHost>()];
        return Assert.Single(hosts);
    }

    /// <summary>The host showing <paramref name="interactions"/>' popover.</summary>
    private static EditorInteractionPopoverHost PopoverHost(MainWindow shell, EditorInteractionCoordinator interactions) =>
        Assert.Single(ShownShell.Descendants(shell).OfType<EditorInteractionPopoverHost>(), host => ReferenceEquals(host.InteractionSession, interactions));

    private static int CitationOffset => SourceText.IndexOf("[@doe]", StringComparison.Ordinal) + 2;

    private static int EmbedOffset => SourceText.IndexOf("![[target", StringComparison.Ordinal) + 4;

    /// <summary>The tab's coordinator once its math, link, task and citation
    /// caches have loaded.</summary>
    private static EditorInteractionCoordinator LoadedInteractions(WorkspaceTabViewModel tab)
    {
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => interactions.MathRangesCurrentForTests
                    && interactions.ArtifactCacheSourceCurrentForTests
                    && interactions.CitationCacheLoadCountForTests > 0
                    && interactions.IsBackgroundIdle,
                TimeSpan.FromSeconds(30)),
            "premise: the note's interaction caches never loaded");
        return interactions;
    }

    private static string Describe(IInputElement? element) => element switch
    {
        null => "nothing",
        FrameworkElement framework =>
            $"{framework.GetType().Name} '{AutomationProperties.GetAutomationId(framework)}' '{AutomationProperties.GetName(framework)}'",
        _ => element.GetType().Name,
    };

    private static Button PopoverButton(ShownShell host, string automationId) =>
        ShownShell.Descendants(PopoverHost(host)).OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == automationId);

    /// <summary>The shipped shell, active, over the note, its interaction
    /// caches loaded, the keys in its editor and the pointer resting on its
    /// citation: the citation's popover is open with no focus request, and the
    /// keys stay in the editor.</summary>
    private sealed class HoveredCitation : IDisposable
    {
        public HoveredCitation()
        {
            Host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
            Host.Workspace.OpenPath("source.md");
            Host.Settle();
            Interactions = LoadedInteractions(Host.Workspace.ActiveGroup.ActiveTab!);
            Host.Shell.Activate();
            Host.Settle();
            Editor = ShownShell.Descendants(Host.Shell).OfType<SlateTextEditor>().Single();
            Assert.True(Editor.FocusInputOwner(), "premise: the editor did not take the keys");
            Host.Settle();

            Interactions.HoverAt(CitationOffset);
            Host.Settle();
            Assert.True(Interactions.IsPopoverOpen, "premise: resting on the citation opened no popover");
            Assert.Equal("Citation", Interactions.PopoverTitle);
            Close = PopoverButton(Host, "EditorPopoverClose");
            Assert.True(
                KeysFirstRecorder.TheKeysAreIn(Editor),
                $"premise: the hovered popover took the keys to {Describe(Keyboard.FocusedElement)}");
        }

        public ShownShell Host { get; }

        public EditorInteractionCoordinator Interactions { get; }

        public SlateTextEditor Editor { get; }

        public Button Close { get; }

        /// <summary>A screen reader's focus on the popover's Close button, the
        /// way step 0c's row 4 measured a reader moving in.</summary>
        public void MoveTheKeysIn()
        {
            Assert.True(Close.Focus(), "premise: Close refused a programmatic focus");
            Host.Settle();
            Assert.True(
                ReferenceEquals(Close, Keyboard.FocusedElement),
                $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not on Close");
        }

        /// <summary>What the editor's MouseLeave calls: the hover's close timer
        /// starts.</summary>
        public void LeaveWithThePointer() => Interactions.ClearCitationHover();

        public void WaitForTheHoverTimer(int ticks)
        {
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Interactions.CitationCloseTicksForTests >= ticks, TimeSpan.FromSeconds(10)),
                "the hover's close timer never fired");
            Host.Settle();
        }

        /// <summary>The keys into the popover and the pointer away: the hover's
        /// timer fires and stands down.</summary>
        public void MoveTheKeysInAndLeaveWithThePointer()
        {
            MoveTheKeysIn();
            int ticks = Interactions.CitationCloseTicksForTests;
            LeaveWithThePointer();
            WaitForTheHoverTimer(ticks + 1);
            Assert.True(Interactions.IsPopoverOpen, "premise: the hover timer closed a popover the keys are in");
        }

        /// <summary>Another window of the app, as the reading table's is, takes
        /// the keys; the fact skips where the desktop refuses it them (#1680).
        /// The caller closes it.</summary>
        public Window AnotherWindowTakesTheKeys()
        {
            var field = new TextBox();
            var table = new Window
            {
                Owner = Host.Shell,
                Content = field,
                Width = 320,
                Height = 200,
                Left = -20_000,
                Top = -20_000,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false,
            };
            table.Show();
            _ = table.Activate();
            _ = field.Focus();
            Host.Settle();
            if (!table.IsActive || !ReferenceEquals(field, Keyboard.FocusedElement))
            {
                table.Close();
                SkipWhereTheDesktopRefuses(
                    $"the second window the keys (they are on {Describe(Keyboard.FocusedElement)})",
                    "where a hovered popover's keys go and come back from another window");
            }

            return table;
        }

        /// <summary>The reader back by UI Automation straight to the editor's
        /// text (its peer's SetFocus focuses the text area directly), past the
        /// popover.</summary>
        public void ComeBackStraightToTheEditor()
        {
            System.Windows.Automation.Peers.AutomationPeer peer =
                System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(Editor);
            peer.SetFocus();
            Host.Settle();
            if (Keyboard.FocusedElement is null || TheKeysAreInAnotherWindowThan(Host.Shell))
            {
                SkipWhereTheDesktopRefuses(
                    $"the shell the keys back (they are on {Describe(Keyboard.FocusedElement)})",
                    "where a hovered popover's keys come back to straight from away");
            }

            Assert.True(
                KeysFirstRecorder.TheKeysAreIn(Editor),
                $"premise: back by UI Automation the keys are on {Describe(Keyboard.FocusedElement)}, not in the editor");
        }

        /// <summary>The keys into the popover, the pointer away (the timer stands
        /// down), the palette opened over it, and the window away and back: the
        /// keys are back in the palette. Answers the palette.</summary>
        public CommandPaletteViewModel OpenThePaletteOverThePopoverAndGoAwayAndBack()
        {
            MoveTheKeysIn();
            int ticks = Interactions.CitationCloseTicksForTests;
            LeaveWithThePointer();
            WaitForTheHoverTimer(ticks + 1);
            Assert.True(Interactions.IsPopoverOpen, "premise: the hover timer closed a popover the keys are in");
            EditorInteractionPopoverHost popover = PopoverHost(Host);
            CommandPaletteViewModel palette = Host.Lifecycle.Palette;
            palette.Open();
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => palette.IsOpen && Keyboard.FocusedElement is DependencyObject keys && !popover.IsAncestorOf(keys),
                    TimeSpan.FromSeconds(10)),
                $"premise: the palette did not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
            Host.Settle();
            IInputElement inThePalette = Keyboard.FocusedElement!;

            WindowActivation.GoAway(Host.Shell);
            Host.Settle();
            Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are on {Describe(Keyboard.FocusedElement)} with the window away");
            WindowActivation.ComeBack(Host.Shell);
            Host.Settle();
            Assert.True(
                palette.IsOpen && ReferenceEquals(inThePalette, Keyboard.FocusedElement),
                $"premise: back from away, the keys are on {Describe(Keyboard.FocusedElement)}, not back in the palette");
            Assert.True(Interactions.IsPopoverOpen, "premise: the popover closed while the window was away");
            return palette;
        }

        public void Dispose() => Host.Dispose();
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (DependencyObject child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (DependencyObject nested in LogicalDescendants(child))
            {
                yield return nested;
            }
        }
    }

    /// <summary>The first element under <paramref name="root"/>, in the order
    /// Tab visits them, that can take the keys.</summary>
    private static UIElement? FirstStopIn(DependencyObject root) =>
        ShownShell.Descendants(root).OfType<UIElement>().FirstOrDefault(element =>
            element.Focusable && element.IsVisible && element.IsEnabled && KeyboardNavigation.GetIsTabStop(element));

    /// <summary>The embed preview's resolve, parked in the workers' fault seam
    /// for every tab the workspace builds from now on, until
    /// <see cref="Release"/>; with <c>resolveFails</c> it then fails, and the
    /// popover shows an unavailable card. The events are left to the collector
    /// (#1673): a resolve still waking on the release must not meet a disposed
    /// event.</summary>
    private sealed class ParkedResolve : IDisposable
    {
        private readonly WorkspaceViewModel _workspace;

        public ParkedResolve(WorkspaceViewModel workspace, bool resolveFails = false)
        {
            _workspace = workspace;
            workspace.InteractionBackgroundFaultForTests = kind =>
            {
                if (kind != EditorInteractionWorkerKind.EmbedPreview)
                {
                    return null;
                }

                Parked.Set();
                _ = Release.Wait(TimeSpan.FromSeconds(30));
                return resolveFails ? new IOException("Injected embed preview fault.") : null;
            };
        }

        internal ManualResetEventSlim Parked { get; } = new(false);

        internal ManualResetEventSlim Release { get; } = new(false);

        public void Dispose()
        {
            Release.Set();
            _workspace.InteractionBackgroundFaultForTests = null;
        }
    }

    /// <summary>CB-22's M6b shape in the shipped shell, active: Preview Embed
    /// asked for in a note whose links have not loaded, so the popover opens
    /// saying "Loading" when they publish, with the keys on its Close button,
    /// and its resolve stays parked until <see cref="Resolve"/>.</summary>
    private sealed class LoadingPreview
    {
        private readonly Action _settle;
        private readonly ParkedResolve _park;

        public LoadingPreview(ShownShell host, ParkedResolve park)
            : this(host.Shell, host.Workspace, host.Settle, park, () => host.Workspace.OpenPath("source.md"))
        {
        }

        /// <summary>Over any shipped shell: <paramref name="open"/> opens the
        /// note in a tab the workspace builds after the park stands.</summary>
        public LoadingPreview(MainWindow shell, WorkspaceViewModel workspace, Action settle, ParkedResolve park, Action open)
        {
            _settle = settle;
            _park = park;
            shell.Activate();
            settle();
            open();
            Interactions = Assert.IsType<EditorInteractionCoordinator>(workspace.ActiveGroup.ActiveTab!.EditorInteractions);
            // Asked before the dispatcher runs again, so before the note's links publish.
            Assert.True(Interactions.PreviewEmbedAt(EmbedOffset));
            Assert.False(Interactions.IsPopoverOpen, "premise: the preview did not wait for the note's links");
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => park.Parked.IsSet
                        && Interactions.IsPopoverOpen
                        && Keyboard.FocusedElement is Button button
                        && AutomationProperties.GetAutomationId(button) == "EditorPopoverClose",
                    TimeSpan.FromSeconds(30)),
                $"premise: the loading popover never opened with the keys on Close (they are on {Describe(Keyboard.FocusedElement)})");
            settle();
            Assert.StartsWith("Loading", Interactions.PopoverTitle, StringComparison.Ordinal);
            Popover = PopoverHost(shell, Interactions);
            Close = ShownShell.Descendants(Popover).OfType<Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == "EditorPopoverClose");
            Assert.True(ReferenceEquals(Close, Keyboard.FocusedElement), $"premise: the keys are on {Describe(Keyboard.FocusedElement)}");
            // Collapsed while the card loads, so not yet in the visual tree.
            Preview = LogicalDescendants(Popover).OfType<EditorEmbedPreviewView>().Single();
        }

        public EditorInteractionPopoverHost Popover { get; }

        public EditorInteractionCoordinator Interactions { get; }

        public Button Close { get; }

        /// <summary>The popover's card view, collapsed while it loads.</summary>
        public EditorEmbedPreviewView Preview { get; }

        /// <summary>Tab from Close: the keys go to the loading body, "Preview
        /// content", the stop after Close while the card loads.</summary>
        public TextBox TabToTheLoadingBody()
        {
            Assert.True(Close.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)), "premise: Tab from Close went nowhere");
            _settle();
            TextBox body = Assert.IsType<TextBox>(Keyboard.FocusedElement);
            Assert.Equal("Preview content", AutomationProperties.GetName(body));
            Assert.StartsWith("Loading", Interactions.PopoverTitle, StringComparison.Ordinal);
            return body;
        }

        /// <summary>The parked resolve let go, its outcome published, and what
        /// it queued run.</summary>
        public void Resolve()
        {
            _park.Release.Set();
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Interactions.LiveWorkersForTests == 0
                        && !Interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(20)),
                "the preview never resolved");
            _settle();
        }
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void SkipWhereTheDesktopRefuses(string refused, string unmeasured)
    {
        Assert.Skip($"this desktop refused {refused} (#1680), so {unmeasured} was not measured on it");
        throw new System.Diagnostics.UnreachableException("Assert.Skip returned instead of ending the fact");
    }

    /// <summary>The shipped shell over the vault, with its lifecycle's own
    /// routes (the foreground rescan's included) and the theme's application
    /// layers beneath its dictionaries.</summary>
    private static CommandPaletteTests.ShippedShellHost NewShippedShell()
    {
        var host = new CommandPaletteTests.ShippedShellHost(shown: true, seed: root =>
        {
            File.WriteAllText(Path.Combine(root, "source.md"), SourceText);
            File.WriteAllText(Path.Combine(root, "target.md"), TargetText);
        });
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
        ResourceDictionary[] layers = ThemeManager.DictionariesFor(SlateTheme.Light, highContrast: false);
        for (int index = 0; index < layers.Length; index++)
        {
            host.Shell.Resources.MergedDictionaries.Insert(index, layers[index]);
        }

        return host;
    }

    private static void SettleShipped(CommandPaletteTests.ShippedShellHost host)
    {
        for (int turn = 0; turn < 3; turn++)
        {
            host.Shell.UpdateLayout();
            PumpedDispatcher.Drain();
        }
    }

    /// <summary>The shell activated again after another window had the keys, or
    /// the fact skips where the desktop refuses it the activation (#1680): it is
    /// active again, and the keys, wherever its restore puts them, are no longer
    /// in the other window.</summary>
    private static void ComeBackToTheShellOrSkip(MainWindow shell, string measured)
    {
        _ = shell.Activate();
        if (!PumpedDispatcher.PumpUntil(() => shell.IsActive && !TheKeysAreInAnotherWindowThan(shell), TimeSpan.FromSeconds(10)))
        {
            SkipWhereTheDesktopRefuses(
                $"the shell the keys back (it is active={shell.IsActive}, the keys on {Describe(Keyboard.FocusedElement)})",
                measured);
        }
    }

    private static bool TheKeysAreInAnotherWindowThan(Window shell) =>
        Keyboard.FocusedElement is DependencyObject keys && Window.GetWindow(keys) is { } window && !ReferenceEquals(window, shell);

    /// <summary>Gives <paramref name="window"/> the desktop's foreground, as the
    /// real-input facts take it (a tap of Control makes this process the last to
    /// take input, which lets it set the foreground), or skips the fact where
    /// the desktop refuses (#1680).</summary>
    private static void TakeTheForegroundOrSkip(IntPtr window, Action activate, string measured)
    {
        for (int attempt = 0; attempt < 5 && AwayNative.GetForegroundWindow() != window; attempt++)
        {
            if (attempt > 0)
            {
                AwayNative.TapControl();
            }

            activate();
            _ = AwayNative.SetForegroundWindow(window);
            _ = PumpedDispatcher.PumpUntil(() => AwayNative.GetForegroundWindow() == window, TimeSpan.FromMilliseconds(300));
        }

        if (AwayNative.GetForegroundWindow() != window)
        {
            SkipWhereTheDesktopRefuses("the foreground", measured);
        }
    }

    /// <summary>Another program's window: a top-level window on a thread of its
    /// own, so that with it in front Win32 focus and the foreground are off the
    /// shell's thread. It listens to the shell hook, where Windows names each
    /// window it activates or flashes. The events are left to the collector
    /// (#1673).</summary>
    private sealed class AnotherApp : IDisposable
    {
        private readonly ManualResetEventSlim _shown = new(false);
        private readonly System.Collections.Concurrent.ConcurrentQueue<(long Event, IntPtr Window)> _shellHook = new();
        private readonly Task _thread;
        private System.Windows.Threading.Dispatcher? _dispatcher;
        private System.Windows.Threading.DispatcherFrame? _frame;
        private int _marks;

        public AnotherApp()
        {
            _thread = Task.Run(() => StaThread.Run(
                () =>
                {
                    var window = new Window
                    {
                        Title = "Another program",
                        Content = new TextBox(),
                        Width = 320,
                        Height = 200,
                        Left = -20_000,
                        Top = -20_000,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        ShowActivated = false,
                    };
                    window.Show();
                    Handle = new WindowInteropHelper(window).Handle;
                    uint shellHook = AwayNative.RegisterWindowMessage("SHELLHOOK");
                    ListensToTheShell = AwayNative.RegisterShellHookWindow(Handle);
                    HwndSource.FromHwnd(Handle)!.AddHook(
                        (IntPtr _, int message, IntPtr wParam, IntPtr lParam, ref bool _) =>
                        {
                            if (message == (int)shellHook)
                            {
                                _shellHook.Enqueue((wParam.ToInt64(), lParam));
                            }
                            else if (message == AwayNative.WmMark)
                            {
                                _ = Interlocked.Increment(ref _marks);
                            }

                            return IntPtr.Zero;
                        });
                    _frame = new System.Windows.Threading.DispatcherFrame();
                    _dispatcher = window.Dispatcher;
                    _shown.Set();
                    try
                    {
                        System.Windows.Threading.Dispatcher.PushFrame(_frame);
                    }
                    finally
                    {
                        if (ListensToTheShell)
                        {
                            _ = AwayNative.DeregisterShellHookWindow(Handle);
                        }

                        window.Close();
                    }
                },
                TimeSpan.FromSeconds(170),
                "another program's window timed out."));
            Assert.True(_shown.Wait(TimeSpan.FromSeconds(30)), "premise: another program's window never showed");
        }

        public IntPtr Handle { get; private set; }

        public bool ListensToTheShell { get; private set; }

        /// <summary>Waits until the window's thread has handled everything posted to
        /// it before now: a mark posted behind the shell hook's messages.</summary>
        public void Sync()
        {
            int marks = Volatile.Read(ref _marks);
            Assert.True(AwayNative.PostMessage(Handle, AwayNative.WmMark, IntPtr.Zero, IntPtr.Zero), "premise: the mark could not be posted");
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Volatile.Read(ref _marks) > marks, TimeSpan.FromSeconds(10)),
                "premise: another program's window never handled its mark");
        }

        public void ForgetTheShellHook() => _shellHook.Clear();

        /// <summary>What the shell hook said of <paramref name="window"/>: activated
        /// (HSHELL_WINDOWACTIVATED, HSHELL_RUDEAPPACTIVATED) or flashed
        /// (HSHELL_FLASH).</summary>
        public IReadOnlyList<string> ShellHookNamed(IntPtr window) =>
            [.. _shellHook.Where(entry => entry.Window == window
                    && entry.Event is AwayNative.HshellWindowActivated or AwayNative.HshellRudeAppActivated or AwayNative.HshellFlash)
                .Select(entry => entry.Event == AwayNative.HshellFlash ? "flashed" : $"activated (0x{entry.Event:X})")];

        public void Dispose()
        {
            if (_dispatcher is { } dispatcher && _frame is { } frame)
            {
                _ = dispatcher.BeginInvoke(() => frame.Continue = false);
            }

            _ = _thread.Wait(TimeSpan.FromSeconds(60));
        }
    }

    /// <summary>The Win32 the away facts read and drive.</summary>
    private static class AwayNative
    {
        internal const int WmMark = 0x8000 + 0x38;
        internal const long HshellWindowActivated = 4;
        internal const long HshellRudeAppActivated = 0x8004;
        internal const long HshellFlash = 0x8006;
        private const byte VkControl = 0x11;
        private const uint KeyEventKeyUp = 0x2;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool SetForegroundWindow(IntPtr window);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern IntPtr GetFocus();

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
        internal static extern uint RegisterWindowMessage(string name);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool RegisterShellHookWindow(IntPtr window);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool DeregisterShellHookWindow(IntPtr window);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessageW")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        internal static void TapControl()
        {
            KeyboardEvent(VkControl, 0, 0, UIntPtr.Zero);
            KeyboardEvent(VkControl, 0, KeyEventKeyUp, UIntPtr.Zero);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "keybd_event")]
        private static extern void KeyboardEvent(byte key, byte scan, uint flags, UIntPtr extra);
    }

    /// <summary>A popover host in a plain window, shown and never activated, over
    /// a bare tab's session, with a button inside it; the popover opened with
    /// no focus request.</summary>
    private sealed class PlainPopover : IDisposable
    {
        private readonly BareVault _vault = new();

        public PlainPopover()
        {
            Tab = _vault.Tab();
            Interactions = Assert.IsType<EditorInteractionCoordinator>(Tab.EditorInteractions);
            Inside = new Button { Content = "Inside the popover" };
            Host = new EditorInteractionPopoverHost { InteractionSession = Interactions, Content = Inside };
            Window = new Window
            {
                Content = Host,
                Width = 320,
                Height = 200,
                Left = -20_000,
                Top = -20_000,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            Window.Show();
            Window.UpdateLayout();
            PumpedDispatcher.Drain();
            OpenWithoutTheKeys(Interactions);
            Assert.True(
                EditorInteractionPopoverHost.KeysAreInAnOpenPopover(Inside, Window),
                "premise: the keys inside a shown, open popover do not count");
        }

        public WorkspaceTabViewModel Tab { get; }

        public EditorInteractionCoordinator Interactions { get; }

        public Button Inside { get; }

        public EditorInteractionPopoverHost Host { get; }

        public Window Window { get; }

        public void Dispose()
        {
            Window.Close();
            Tab.Dispose();
            _vault.Dispose();
        }
    }

    /// <summary>A vault on disk, a bare session over it and a Markdown tab on
    /// its note that starts no background work of its own.</summary>
    private sealed class BareVault : IDisposable
    {
        private readonly FixtureVault _fixture = FixtureVault.Create(0, "editor-popover-presence");

        public BareVault()
        {
            File.WriteAllText(Path.Combine(_fixture.Root, "source.md"), SourceText);
            File.WriteAllText(Path.Combine(_fixture.Root, "target.md"), TargetText);
            Session = VaultSession.OpenFilesystem(_fixture.Root);
            using var cancel = new CancelToken();
            Session.ScanInitial(cancel);
        }

        public VaultSession Session { get; }

        public WorkspaceTabViewModel Tab() =>
            new(
                Session,
                new WorkspaceTabState(Guid.NewGuid(), new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
                navigate: _ => { },
                activateTag: _ => { },
                announce: _ => { },
                startInteractionBackgroundWork: false);

        public void Dispose()
        {
            Session.Dispose();
            _fixture.Dispose();
        }
    }
}
