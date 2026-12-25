// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using SlateWindows.Canvas;

namespace SlateWindows.Tests;

/// <summary>
/// WB-9 (#1296; the owner's call of 2026-10-26): a second launch or a
/// jump-list open — the single-instance handoff — that arrives while a modal
/// loop runs over the shell, the palette's seal holds, or a close decides,
/// waits, and runs once when the hold ends; of several, the last runs. With
/// nothing holding the shell it opens at once, as before. Every open is real,
/// over the fixture's recents file.
/// </summary>
public sealed class MainWindowHandoffTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    [Fact]
    public void AHandoffDuringAModalLoopParksAndRunsOnceWhenItEnds() => RunSta(() =>
    {
        using var other = FixtureVault.Create(1, "handoff-other");
        using var shell = new WelcomeShell();
        shell.ReleaseParks();
        var prompt = new CommandPaletteTests.SyntheticPrompt(shell.Shell, CommandPaletteTests.LoopSignals.DisablesShell);
        int underThePrompt = -1;
        int activationsUnderThePrompt = -1;
        InsideThePrompt(shell, prompt, () =>
        {
            Assert.True(shell.Shell.ModalLoops.IsModalLoopActive, "premise: the prompt is a modal loop over the shell");
            _ = shell.Shell.ActivateFromExternalRequestAsync(other.Root);
        }, () =>
        {
            underThePrompt = shell.OpenRequests.Count;
            activationsUnderThePrompt = shell.Shell.WindowActivationsForTests;
        });

        Assert.Equal(0, underThePrompt);
        // The NVDA pass: activating the window under its own prompt raised the
        // disabled shell over the prompt; the prompt keeps the keys instead.
        Assert.Equal(0, activationsUnderThePrompt);
        List<IInputElement> changes = shell.RecordFocusChanges();
        WaitForOpenRequests(shell, 1);
        Assert.Equal([other.Root], shell.OpenRequests);
        shell.WaitForTheOpenToEnd();
        // The parked run brings the window forward and opens; the keys move
        // to the launch landing, never to the bare window (red team).
        Assert.DoesNotContain(changes, change => ReferenceEquals(change, shell.Shell));
    });

    /// <summary>Red team: a hold that ends straight into an open — the folder
    /// picker's loop, then the open it starts in the same turn — keeps the
    /// request parked until that open has ended, then runs it; the open's
    /// busy refusal never swallows it.</summary>
    [Fact]
    public void AHandoffParkedBehindAPromptThatEndsIntoAnOpenRunsAfterTheOpen() => RunSta(() =>
    {
        using var other = FixtureVault.Create(1, "handoff-into-an-open");
        using var shell = new WelcomeShell();
        var prompt = new CommandPaletteTests.SyntheticPrompt(shell.Shell, CommandPaletteTests.LoopSignals.DisablesShell);
        InsideThePrompt(shell, prompt, () => _ = shell.Shell.ActivateFromExternalRequestAsync(other.Root), () => { });

        // The prompt's end runs into an open in the same turn, as the
        // picker's does.
        shell.Lifecycle.OpenVaultCommand.Execute(null);
        shell.WaitForTheOpenSessionPark();
        PumpedDispatcher.Drain();
        Assert.Equal([shell.VaultRoot], shell.OpenRequests);

        shell.ReleaseParks();
        WaitForOpenRequests(shell, 2);
        shell.WaitForTheOpenToEnd();
        Assert.Equal([shell.VaultRoot, other.Root], shell.OpenRequests);
        Assert.Equal(other.Root, shell.Lifecycle.VaultPath);
    });

    /// <summary>Red team: a handoff that arrives while an open runs waits for
    /// it, then runs — where it used to meet the open's busy refusal and be
    /// dropped without a word.</summary>
    [Fact]
    public void AHandoffDuringAnOpenRunsOnceTheOpenEnds() => RunSta(() =>
    {
        using var other = FixtureVault.Create(1, "handoff-during-an-open");
        using var shell = new WelcomeShell();
        shell.Lifecycle.OpenVaultCommand.Execute(null);
        shell.WaitForTheOpenSessionPark();

        _ = shell.Shell.ActivateFromExternalRequestAsync(other.Root);
        PumpedDispatcher.Drain();
        Assert.Equal([shell.VaultRoot], shell.OpenRequests);

        shell.ReleaseParks();
        WaitForOpenRequests(shell, 2);
        shell.WaitForTheOpenToEnd();
        PumpedDispatcher.Drain();
        Assert.Equal([shell.VaultRoot, other.Root], shell.OpenRequests);
        Assert.Equal(other.Root, shell.Lifecycle.VaultPath);
    });

    /// <summary>Codex round 1: a handoff that arrives after a hold has ended
    /// but before the parked request has run is the newer request: it runs,
    /// and the older one never does.</summary>
    [Fact]
    public void ANewerHandoffBeforeTheParkedOneRunsSupersedesIt() => RunSta(() =>
    {
        using var older = FixtureVault.Create(1, "handoff-older");
        using var newer = FixtureVault.Create(1, "handoff-newer");
        using var shell = new WelcomeShell();
        shell.ReleaseParks();
        var prompt = new CommandPaletteTests.SyntheticPrompt(shell.Shell, CommandPaletteTests.LoopSignals.DisablesShell);
        InsideThePrompt(shell, prompt, () => _ = shell.Shell.ActivateFromExternalRequestAsync(older.Root), () => { });

        // The prompt has ended and its release waits at Input priority; the
        // pipe's next delivery runs first.
        _ = shell.Shell.ActivateFromExternalRequestAsync(newer.Root);
        WaitForOpenRequests(shell, 1);
        shell.WaitForTheOpenToEnd();
        PumpedDispatcher.Drain();
        shell.WaitForTheOpenToEnd();

        Assert.Equal([newer.Root], shell.OpenRequests);
        Assert.Equal(newer.Root, shell.Lifecycle.VaultPath);
    });

    [Fact]
    public void TwoHandoffsDuringOnePromptRunOnlyTheLast() => RunSta(() =>
    {
        using var first = FixtureVault.Create(1, "handoff-first");
        using var second = FixtureVault.Create(1, "handoff-second");
        using var shell = new WelcomeShell();
        shell.ReleaseParks();
        var prompt = new CommandPaletteTests.SyntheticPrompt(shell.Shell, CommandPaletteTests.LoopSignals.DisablesShell);
        InsideThePrompt(shell, prompt, () =>
        {
            _ = shell.Shell.ActivateFromExternalRequestAsync(first.Root);
            _ = shell.Shell.ActivateFromExternalRequestAsync(second.Root);
        }, () => Assert.Empty(shell.OpenRequests));

        WaitForOpenRequests(shell, 1);
        shell.WaitForTheOpenToEnd();
        Assert.Equal([second.Root], shell.OpenRequests);
    });

    /// <summary>The palette's seal holds the handoff — a command running,
    /// held here directly — and lifting it through the palette's own path
    /// runs the parked request: the window listens for the seal's release,
    /// not only for the modal loop's end.</summary>
    [Fact]
    public void AHandoffWhileAPaletteCommandIsSealedWaitsForTheSeal() => RunSta(() =>
    {
        using var other = FixtureVault.Create(1, "handoff-sealed");
        using var shell = new WelcomeShell();
        shell.ReleaseParks();
        CommandPaletteViewModel palette = shell.Lifecycle.Palette;
        int released = 0;
        palette.SealReleased += (_, _) => released++;
        System.Reflection.FieldInfo invoking = typeof(CommandPaletteViewModel).GetField(
                "_isInvoking", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?? throw new InvalidOperationException("the palette no longer seals through _isInvoking");
        invoking.SetValue(palette, true);
        Assert.True(palette.IsSealed, "premise: a command holds the seal");

        _ = shell.Shell.ActivateFromExternalRequestAsync(other.Root);
        PumpedDispatcher.Drain();
        Assert.Empty(shell.OpenRequests);

        // The command returns, and a loop's end lifts the seal on the
        // palette's own path (the window's modal-loop callback never runs).
        invoking.SetValue(palette, false);
        palette.SetModalLoop(true);
        palette.SetModalLoop(false);

        WaitForOpenRequests(shell, 1);
        Assert.Equal(1, released);
        Assert.Equal([other.Root], shell.OpenRequests);
        shell.WaitForTheOpenToEnd();
    });

    /// <summary>The owner's call: a close deciding with the window enabled
    /// (#1622 pumps it) — here inside its unsaved-changes prompt, answered
    /// from a nested frame that disables nothing — holds the handoff, which
    /// moves no keys while it waits and runs once the close has decided.</summary>
    [Fact]
    public void AHandoffWhileACloseDecidesWaitsForTheDecision() => RunSta(() =>
    {
        using var other = FixtureVault.Create(1, "handoff-closing");
        using var shell = new WelcomeShell();
        shell.ReleaseParks();
        shell.Lifecycle.OpenVaultCommand.Execute(null);
        shell.WaitForTheOpenToEnd();
        WorkspaceViewModel workspace = Assert.IsType<WorkspaceViewModel>(shell.Lifecycle.Workspace);
        workspace.OpenPath("note0.md");
        Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab).Text += "\nUnsaved.";
        int openedBefore = shell.OpenRequests.Count;
        int duringTheClose = -1;
        bool decidingWhenItArrived = false;
        IInputElement? keysBefore = null;
        IInputElement? keysWhileParked = null;
        shell.Shell.ShowUnsavedClosePrompt = (_, _, _, _, _, _) =>
        {
            var frame = new DispatcherFrame();
            _ = shell.Shell.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                decidingWhenItArrived = shell.Lifecycle.IsDecidingClose
                    && !shell.Shell.ModalLoops.IsModalLoopActive
                    && !shell.Lifecycle.Palette.IsSealed;
                keysBefore = Keyboard.FocusedElement;
                _ = shell.Shell.ActivateFromExternalRequestAsync(other.Root);
                _ = shell.Shell.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    duringTheClose = shell.OpenRequests.Count;
                    keysWhileParked = Keyboard.FocusedElement;
                    frame.Continue = false;
                });
            });
            Dispatcher.PushFrame(frame);
            return MessageBoxResult.No;
        };

        shell.Lifecycle.CloseVaultCommand.Execute(null);

        Assert.True(decidingWhenItArrived, "premise: the handoff arrived while the close decided, with no modal and no seal");
        Assert.Equal(openedBefore, duringTheClose);
        Assert.NotNull(keysBefore);
        Assert.NotSame(shell.Shell, keysBefore);
        Assert.Same(keysBefore, keysWhileParked);
        WaitForOpenRequests(shell, openedBefore + 1);
        shell.WaitForTheOpenToEnd();
        Assert.Equal(other.Root, shell.OpenRequests[^1]);
        Assert.Equal(other.Root, shell.Lifecycle.VaultPath);
    });

    [Fact]
    public void AHandoffWithNoModalBehavesAsToday() => RunSta(() =>
    {
        using var other = FixtureVault.Create(1, "handoff-plain");
        using var shell = new WelcomeShell();
        shell.ReleaseParks();

        _ = shell.Shell.ActivateFromExternalRequestAsync(other.Root);

        Assert.Equal([other.Root], shell.OpenRequests);
        shell.WaitForTheOpenToEnd();
    });

    /// <summary>#1955 (7001021616.1): an overlay is no hold, so a handoff with a path over
    /// the open palette runs at once, as it did before. With no vault the palette opens
    /// only for its choices (Switch Theme, the welcome view's route).</summary>
    [Fact]
    public void AHandoffWithAPathOverAnOpenOverlayRunsAsToday() => RunSta(() =>
    {
        using var other = FixtureVault.Create(1, "handoff-over-overlay");
        using var preferences = FixtureVault.Create(0, "handoff-over-overlay-preferences");
        using var shell = new WelcomeShell();
        shell.ReleaseParks();
        shell.Lifecycle.ThemePreference = new ThemePreference(new AppPreferencesStore(Path.Combine(preferences.Root, "preferences.json")), _ => { });
        shell.Lifecycle.SwitchThemeCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => shell.Lifecycle.Palette.Rows.Count == 3, Bound), "the themes never published");
        shell.Settle();
        Assert.Equal(ModalSurface.CommandPalette, shell.Shell.OpenModalSurface);

        _ = shell.Shell.ActivateFromExternalRequestAsync(other.Root);

        Assert.Equal([other.Root], shell.OpenRequests);
        shell.WaitForTheOpenToEnd();
    });

    /// <summary>#1955 (7001021616.1): a second launch or a jump-list open while an overlay
    /// holds the keys brings the window forward and leaves them in the overlay. With a surface
    /// open, the handoff answers for the keys by the surface's own landing, which leaves them
    /// where they are when a stop in it holds them, instead of the window's Focus(). Each
    /// overlay is a focus scope of its own, so the element the window remembers is the one the
    /// reader left in the editor, which the overlay has turned off: WPF's hand-on from the
    /// window refuses it and would leave the keys on the bare window. On this plain route the
    /// sheet guard (#2041) is a second line: it declines a request to hand the keys to the
    /// window while a live stop in an overlay holds them. The window is active throughout; the
    /// handoff that arrives while Slate is in the background is the desktop list's.</summary>
    [Theory]
    [InlineData("Palette")]
    [InlineData("QuickSwitcher")]
    [InlineData("Search")]
    public void AHandoffOverAnOpenOverlayLeavesTheKeysInIt(string overlay) => RunSta(() =>
    {
        using var host = new CommandPaletteTests.ShippedShellHost(shown: true);
        QuickSwitcherViewModel switcher = host.AttachQuickOpen();
        WorkspaceViewModel workspace = host.AttachWorkspace(_ => { }, "note0.md");
        (System.Windows.Controls.TextBox field, ModalSurface surface, _) = OpenOverTheEditor(host, switcher, workspace, overlay);
        int activations = host.Shell.WindowActivationsForTests;

        _ = host.Shell.ActivateFromExternalRequestAsync(null);
        IInputElement? inTheTurn = Keyboard.FocusedElement;
        Settle(host);

        Assert.True(
            ReferenceEquals(field, inTheTurn),
            $"in the turn the handoff ran the keys were on {inTheTurn?.ToString() ?? "nothing"}, not in the {overlay} field");
        Assert.Equal(activations + 1, host.Shell.WindowActivationsForTests);
        Assert.Equal(surface, host.Shell.OpenModalSurface);
        Assert.True(
            ReferenceEquals(field, Keyboard.FocusedElement),
            $"once the handoff settled the keys were on {Keyboard.FocusedElement?.ToString() ?? "nothing"}, not in the {overlay} field");
    });

    /// <summary>#1955 (7001021616.1), the route the sheet guard does not cover: the keys are on
    /// a row of the overlay field's context menu (Shift+F10 or a right click opens the field's
    /// editor menu; this fact plants one in its place) when the handoff arrives. The menu is a
    /// focus scope of its own with no guard landing, so the guard does not decline the window's
    /// Focus(). Nor does WPF count the row as within the overlay: the menu opens in a popup of
    /// its own, and WPF's focus-within climb stops at the popup, so the overlay's
    /// IsKeyboardFocusWithin is false while the row holds the keys. Without the overlay's own
    /// landing the window's Focus() takes the keys to the bare window, and the menu closes as
    /// they leave it without giving them back. With it, the overlay finds no stop in it holding
    /// the keys and lands the element its scope held last, the field, in the turn the handoff
    /// runs; the keys leaving the menu close it, and the overlay stays open. On a desktop that
    /// refuses the menu the keys (#1680) the row skips.</summary>
    [Theory]
    [InlineData("Palette")]
    [InlineData("QuickSwitcher")]
    [InlineData("Search")]
    public void AHandoffOverAnOpenOverlaysContextMenuLandsTheKeysOnTheOverlaysField(string overlay) => RunSta(() =>
    {
        using var host = new CommandPaletteTests.ShippedShellHost(shown: true);
        QuickSwitcherViewModel switcher = host.AttachQuickOpen();
        WorkspaceViewModel workspace = host.AttachWorkspace(_ => { }, "note0.md");
        (System.Windows.Controls.TextBox field, ModalSurface surface, FrameworkElement scope) = OpenOverTheEditor(host, switcher, workspace, overlay);
        var item = new System.Windows.Controls.MenuItem { Header = "Copy" };
        var menu = new System.Windows.Controls.ContextMenu();
        _ = menu.Items.Add(item);
        field.ContextMenu = menu;
        menu.PlacementTarget = field;
        menu.IsOpen = true;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => item.IsLoaded, Bound),
            $"premise: the {overlay} field's context menu did not open");
        if (!item.Focus())
        {
            // Where WPF puts the keys a menu was refused is the desktop's: the field, or on a rented
            // runner the bare window. Neither is the route this fact is about.
            string keys = Keyboard.FocusedElement?.ToString() ?? "nothing";
            menu.IsOpen = false;
            Assert.Skip($"this desktop refused the {overlay} field's context menu the keys (#1680) and left them on {keys}, so the menu route was not exercised on it");
        }

        Assert.True(
            ReferenceEquals(item, Keyboard.FocusedElement),
            $"keyboard premise: the menu row does not hold the keys (they are on {Keyboard.FocusedElement?.ToString() ?? "nothing"})");
        DependencyObject menuScope = FocusManager.GetFocusScope(item);
        Assert.True(
            ReferenceEquals(menu, menuScope),
            $"premise: the menu row's focus scope is {menuScope?.ToString() ?? "nothing"}, not the menu, so the sheet guard would answer for it");
        Assert.False(
            scope.IsKeyboardFocusWithin,
            $"premise: WPF counts the field's context menu as within the {overlay}, so the {overlay}'s landing would leave the keys in the menu");
        IInputElement? heldLast = FocusManager.GetFocusedElement(scope);
        Assert.True(
            ReferenceEquals(field, heldLast),
            $"premise: the {overlay} remembers {heldLast?.ToString() ?? "nothing"}, not its field, as the element it held last");
        int activations = host.Shell.WindowActivationsForTests;

        _ = host.Shell.ActivateFromExternalRequestAsync(null);
        IInputElement? inTheTurn = Keyboard.FocusedElement;
        Settle(host);

        Assert.True(
            ReferenceEquals(field, inTheTurn),
            $"in the turn the handoff ran the keys were on {inTheTurn?.ToString() ?? "nothing"}, not on the {overlay} field");
        Assert.Equal(activations + 1, host.Shell.WindowActivationsForTests);
        Assert.Equal(surface, host.Shell.OpenModalSurface);
        Assert.False(menu.IsOpen, $"the {overlay} field's context menu was still open once the handoff settled");
        Assert.True(
            ReferenceEquals(field, Keyboard.FocusedElement),
            $"once the handoff settled the keys were on {Keyboard.FocusedElement?.ToString() ?? "nothing"}, not on the {overlay} field");
    });

    /// <summary>The reader's route to an open overlay: the window active, the keys in the
    /// editor, then the overlay, whose field takes them. Asserts the premises under which the
    /// window's own Focus() would leave the keys on the bare window: the field's focus scope is
    /// the row's overlay, and the element the window remembers is the editor the reader left,
    /// which the overlay has turned off.</summary>
    private static (System.Windows.Controls.TextBox Field, ModalSurface Surface, FrameworkElement Scope) OpenOverTheEditor(
        CommandPaletteTests.ShippedShellHost host, QuickSwitcherViewModel switcher, WorkspaceViewModel workspace, string overlay)
    {
        Settle(host);
        host.Shell.Activate();
        Settle(host);
        workspace.RequestActiveEditorFocus();
        Settle(host);
        IInputElement? behind = Keyboard.FocusedElement;
        Assert.True(
            behind is not null && IsWithin(behind, host.Shell.WorkspaceColumns),
            $"keyboard premise: the workspace does not hold the keys before the {overlay} opens (they are on {behind?.ToString() ?? "nothing"})");
        System.Windows.Controls.TextBox field;
        ModalSurface surface;
        FrameworkElement expected;
        switch (overlay)
        {
            case "QuickSwitcher":
                switcher.Open();
                field = host.Shell.QuickSwitcherSearchTextBox;
                surface = ModalSurface.QuickOpen;
                expected = host.Shell.QuickSwitcherOverlay;
                break;
            case "Search":
                host.Lifecycle.Search.Open();
                field = host.Shell.SearchOverlaySearchTextBox;
                surface = ModalSurface.SearchOverlay;
                expected = host.Shell.SearchOverlay;
                break;
            default:
                host.Palette.Open();
                Assert.True(PumpedDispatcher.PumpUntil(() => !host.Palette.IsRankPending, Bound), "the palette's rows never published");
                field = host.Shell.CommandPaletteSearchTextBox;
                surface = ModalSurface.CommandPalette;
                expected = host.Shell.CommandPaletteOverlay;
                break;
        }

        Settle(host);
        Assert.Equal(surface, host.Shell.OpenModalSurface);
        Assert.True(
            ReferenceEquals(field, Keyboard.FocusedElement),
            $"keyboard premise: the {overlay} field does not hold the keys (they are on {Keyboard.FocusedElement?.ToString() ?? "nothing"})");
        DependencyObject scope = FocusManager.GetFocusScope(field);
        Assert.True(
            ReferenceEquals(expected, scope),
            $"premise: the {overlay} field's focus scope is {scope?.ToString() ?? "nothing"}, not the {overlay}'s overlay");
        IInputElement? remembered = FocusManager.GetFocusedElement(host.Shell);
        Assert.True(
            remembered is not null && IsWithin(remembered, host.Shell.WorkspaceColumns),
            $"premise: the window remembers {remembered?.ToString() ?? "nothing"}, not an element in the workspace");
        Assert.True(
            ReferenceEquals(behind, remembered),
            $"premise: the window remembers {remembered}, not {behind}, the element the reader left");
        Assert.False(
            CanTakeTheKeys(behind!),
            $"premise: the window remembers {remembered}, which WPF's hand-on from the window would give the keys to");
        return (field, surface, expected);
    }

    /// <summary>Whether <paramref name="element"/> is <paramref name="scope"/> or lies inside
    /// it.</summary>
    private static bool IsWithin(IInputElement element, DependencyObject scope)
    {
        DependencyObject? at = element as DependencyObject;
        while (at is not null)
        {
            if (ReferenceEquals(at, scope))
            {
                return true;
            }

            at = (at is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(at) : null) ?? LogicalTreeHelper.GetParent(at);
        }

        return false;
    }

    /// <summary>Whether WPF could give <paramref name="element"/> the keys now: shown,
    /// enabled and focusable.</summary>
    private static bool CanTakeTheKeys(IInputElement element) => element switch
    {
        UIElement visual => visual.IsVisible && visual.IsEnabled && visual.Focusable,
        ContentElement content => content.IsEnabled && content.Focusable,
        _ => false,
    };

    private static void Settle(CommandPaletteTests.ShippedShellHost host)
    {
        for (int turn = 0; turn < 3; turn++)
        {
            host.Shell.UpdateLayout();
            PumpedDispatcher.Drain();
        }
    }

    /// <summary>Run <paramref name="prompt"/>; inside its loop run
    /// <paramref name="inside"/>, then — a pass later — <paramref name="then"/>,
    /// and close it.</summary>
    private static void InsideThePrompt(
        WelcomeShell shell, CommandPaletteTests.SyntheticPrompt prompt, Action inside, Action then)
    {
        _ = shell.Shell.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            inside();
            _ = shell.Shell.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                try
                {
                    then();
                }
                finally
                {
                    prompt.Closer()!();
                }
            });
        });
        prompt.Run();
        Assert.True(prompt.Ran, "the prompt never ran");
    }

    private static void WaitForOpenRequests(WelcomeShell shell, int count) =>
        Assert.True(
            PumpedDispatcher.PumpUntil(() => shell.OpenRequests.Count >= count, Bound),
            $"the parked handoff never ran ({shell.OpenRequests.Count} open request(s))");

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
