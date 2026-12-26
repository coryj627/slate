// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Canvas;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46, PR 46-17b (finding 6922075246.1): Open Vault's keys, on the shipped window
/// on its welcome view. Its access key is O, from its label, and nothing else. On main it was
/// also the window's default button, so WPF registered it under Enter ("\r") in the window's
/// scope: its peer could read its access key as "\r", and an Enter that nothing took (on a
/// Settings row, or with the keys on the window itself) pressed Open Vault behind the sheet
/// and raised the folder picker. Under Settings the window's access-key gate finds no target
/// outside the sheet (#2218), so O, Open Vault's own key, typed with Alt or without, no
/// longer reaches it behind the sheet either.
/// </summary>
public sealed class WelcomeOpenVaultKeysTests
{
    /// <summary>Open Vault's peer reads its access key as O however the keys come and go: as
    /// read first, and after a read by an element with no access key, which passes every key
    /// registered and leaves each key's element cached on its target, Open Vault's included.
    /// On main both "\r" and O are registered for Open Vault, the first read gives whichever
    /// key comes first in the registry's hash order and the read after a pass whichever comes
    /// last, so one of them reads "\r"; and Enter is registered in the window's scope.</summary>
    [Fact]
    public void OpenVaultsAccessKeyReadsOAsTheKeysComeAndGo() => RunSta(() =>
    {
        using FixtureVault other = FixtureVault.Create(0, "welcome-other");
        using var shell = new WelcomeShell(other.Root);
        Button open = shell.Shell.OpenVaultButton;
        Button recent = shell.RecentButton(other.Root);
        AutomationPeer openPeer = PeerOf(open);
        AutomationPeer welcomePeer = PeerOf(shell.Shell.WelcomeRoot);
        TakeTheKeys(open);

        var misreads = new List<string>();
        string first = openPeer.GetAccessKey() ?? string.Empty;
        if (!string.Equals(first, "O", StringComparison.OrdinalIgnoreCase))
        {
            misreads.Add($"{Q(first)} at the first read");
        }

        for (int round = 1; round <= 3; round++)
        {
            TakeTheKeys(recent);
            Assert.True(string.IsNullOrEmpty(welcomePeer.GetAccessKey()), "premise: the welcome view itself has an access key, so its read is no pass over the registry");
            TakeTheKeys(open);
            string read = openPeer.GetAccessKey() ?? string.Empty;
            if (!string.Equals(read, "O", StringComparison.OrdinalIgnoreCase))
            {
                misreads.Add($"{Q(read)} after the keys came back, round {round}");
            }
        }

        Assert.True(misreads.Count == 0, $"Open Vault's access key read {string.Join(", ", misreads)}, not O");
        Assert.False(
            AccessKeyManager.IsKeyRegistered(PresentationSource.FromVisual(shell.Shell)!, "\r"),
            "Enter is registered as an access key in the window's scope, so an Enter nothing takes presses Open Vault");
    });

    /// <summary>Settings open over the welcome view, the keys on a row of its categories,
    /// which does not take Enter: an Enter there raises no folder picker and runs no open.
    /// On main nothing took it, so WPF read it as the access key "\r", which Open Vault held
    /// as the window's default button, and pressed Open Vault behind the sheet. Either half
    /// of the fix turns this green alone: with Open Vault no default button nothing holds
    /// "\r", and the window's access-key gate finds Open Vault outside the sheet (#2218).
    /// The default button's removal is pinned by
    /// <see cref="OpenVaultsAccessKeyReadsOAsTheKeysComeAndGo"/> and
    /// <see cref="AnEnterWithTheKeysOnTheWindowOverTheWelcomeViewRaisesNoFolderPicker"/>,
    /// where no sheet is open.</summary>
    [Fact]
    public void AnEnterUnderSettingsOverTheWelcomeViewRaisesNoFolderPicker() => RunSta(() =>
    {
        using var shell = new WelcomeShell();
        GiveItPreferencesOfItsOwn(shell);
        shell.PickAnswer = null;
        TakeTheKeys(shell.Shell.OpenVaultButton);
        shell.Lifecycle.OpenSettingsCommand.Execute(null);
        shell.Settle();
        Assert.NotNull(shell.Lifecycle.SettingsSheet);
        Assert.True(shell.Shell.OpenVaultButton.IsVisible, "premise: Open Vault is not shown behind Settings");
        ListBoxItem row = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Same(shell.Shell.SettingsCategoriesList, ItemsControl.ItemsControlFromItemContainer(row));

        Press(shell, Key.Enter);
        shell.Settle();

        Assert.True(shell.PickCount == 0, $"an Enter on a Settings row raised the folder picker {shell.PickCount} time(s)");
        Assert.Empty(shell.OpenRequests);
        Assert.NotNull(shell.Lifecycle.SettingsSheet);
        Assert.Same(row, Keyboard.FocusedElement);
    });

    /// <summary>The keys on the window itself, the welcome view showing: an Enter raises no
    /// folder picker. This pins what the window does once Open Vault is no default button.
    /// It is no resting place a reader reaches: the window hands keys given to it on to the
    /// element it remembers, Open Vault, and every return to the welcome view with no sheet
    /// open lands them there (WindowTabWrapTests), so the window keeps no Enter binding of
    /// its own for it. Under a sheet a return leaves them in the sheet
    /// (<see cref="AnOpenThatFailsUnderSettingsLeavesTheKeysInSettings"/>).
    /// On main the Enter is read as the access key "\r" in the window's scope and presses
    /// Open Vault.</summary>
    [Fact]
    public void AnEnterWithTheKeysOnTheWindowOverTheWelcomeViewRaisesNoFolderPicker() => RunSta(() =>
    {
        using var shell = new WelcomeShell();
        shell.PickAnswer = null;
        // The window hands keys given to it on to the element it remembers, so it
        // remembers none first.
        FocusManager.SetFocusedElement(shell.Shell, null);
        _ = Keyboard.Focus(shell.Shell);
        shell.Settle();
        Assert.True(shell.Shell.WelcomeRoot.IsVisible, "premise: the welcome view is not shown");
        Assert.True(
            ReferenceEquals(shell.Shell, Keyboard.FocusedElement),
            $"premise: the keys are on {Keyboard.FocusedElement?.ToString() ?? "nothing"}, not on the window");

        Press(shell, Key.Enter);
        shell.Settle();

        Assert.True(shell.PickCount == 0, $"an Enter with the keys on the window raised the folder picker {shell.PickCount} time(s)");
        Assert.Empty(shell.OpenRequests);
    });

    /// <summary>Alt+O with Settings open over the welcome view does not reach Open Vault. The
    /// shell lets the key through (the app menu is off under the sheet, and O is no menu's
    /// letter), so WPF reads its WM_SYSCHAR as the access key O in the window's scope, the
    /// scope of the Settings row that holds the keys, and the window's access-key gate finds
    /// Open Vault outside the sheet (#2218). On main the welcome view stayed on under
    /// Settings, and Open Vault, shown and on, took the key and raised the folder picker
    /// behind the sheet.</summary>
    [Fact]
    public void AltOUnderSettingsOverTheWelcomeViewDoesNotReachOpenVault() => RunSta(() =>
    {
        using var shell = new WelcomeShell();
        GiveItPreferencesOfItsOwn(shell);
        shell.PickAnswer = null;
        TakeTheKeys(shell.Shell.OpenVaultButton);
        PresentationSource source = PresentationSource.FromVisual(shell.Shell)!;
        CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Alt, () => { _ = AccessKeyManager.ProcessKey(source, "O", false); });
        shell.Settle();
        Assert.True(shell.PickCount == 1, $"premise: Alt+O with nothing over the welcome view raised the folder picker {shell.PickCount} time(s), not once");

        shell.Lifecycle.OpenSettingsCommand.Execute(null);
        shell.Settle();
        Assert.NotNull(shell.Lifecycle.SettingsSheet);
        Assert.True(shell.Shell.SettingsOverlay.IsKeyboardFocusWithin, $"premise: the keys are on {Keyboard.FocusedElement?.ToString() ?? "nothing"}, outside Settings");
        bool handled = false;
        CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Alt, () => handled = InputManager.Current.ProcessInput(
            CommandPaletteTests.ShippedShellHost.KeyArgs(source, Key.O, system: true, Keyboard.PreviewKeyDownEvent)));
        Assert.False(handled, "premise: the shell took Alt+O under Settings before WPF's access keys could read it");

        CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Alt, () => { _ = AccessKeyManager.ProcessKey(source, "O", false); });
        shell.Settle();

        Assert.True(shell.PickCount == 1, $"Alt+O under Settings reached Open Vault and raised the folder picker ({shell.PickCount} picks in all, not one)");
        Assert.Empty(shell.OpenRequests);
        Assert.NotNull(shell.Lifecycle.SettingsSheet);
        Assert.True(shell.Shell.SettingsOverlay.IsKeyboardFocusWithin, $"the keys left Settings for {Keyboard.FocusedElement?.ToString() ?? "nothing"}");
    });

    /// <summary>The same for O typed with no Alt, the keys on Settings' Close: WPF reads typed
    /// text that nothing took as an access key in the scope of the element that holds the
    /// keys, the window's, and the gate finds Open Vault outside the sheet (#2218). On main
    /// "o" pressed Open Vault behind the sheet and raised the folder picker.</summary>
    [Fact]
    public void AnOTypedInSettingsOverTheWelcomeViewDoesNotReachOpenVault() => RunSta(() =>
    {
        using var shell = new WelcomeShell();
        GiveItPreferencesOfItsOwn(shell);
        shell.PickAnswer = null;
        Button open = shell.Shell.OpenVaultButton;
        TakeTheKeys(open);
        Type(open, "o");
        shell.Settle();
        Assert.True(shell.PickCount == 1, $"premise: \"o\" typed on Open Vault with nothing over the welcome view raised the folder picker {shell.PickCount} time(s), not once");

        shell.Lifecycle.OpenSettingsCommand.Execute(null);
        shell.Settle();
        Assert.NotNull(shell.Lifecycle.SettingsSheet);
        Button close = shell.Shell.SettingsCloseButton;
        TakeTheKeys(close);

        Type(close, "o");
        shell.Settle();

        Assert.True(shell.PickCount == 1, $"\"o\" typed on Settings' Close reached Open Vault and raised the folder picker ({shell.PickCount} picks in all, not one)");
        Assert.Empty(shell.OpenRequests);
        Assert.NotNull(shell.Lifecycle.SettingsSheet);
        Assert.Same(close, Keyboard.FocusedElement);
    });

    /// <summary>An open that fails while Settings is open over the welcome view leaves the
    /// keys in Settings: an Enter there raises no folder picker, and Escape still closes the
    /// sheet. Settings opens after the open began, while its session is still to come; the
    /// failure returns to the welcome view, which gave Open Vault the keys behind the sheet,
    /// so an Enter pressed it and Escape no longer reached Settings. With no sheet open a
    /// failed open still lands the keys on Open Vault (WelcomeOpenTests).</summary>
    [Fact]
    public void AnOpenThatFailsUnderSettingsLeavesTheKeysInSettings() => RunSta(() =>
    {
        using var shell = new WelcomeShell();
        GiveItPreferencesOfItsOwn(shell);
        shell.PickAnswer = shell.StateFolder("not-a-folder", create: false);
        TakeTheKeys(shell.Shell.OpenVaultButton);
        shell.Lifecycle.OpenVaultCommand.Execute(null);
        shell.WaitForTheOpenSessionPark();
        shell.Settle();
        Assert.True(shell.PickCount == 1, $"premise: the open raised the folder picker {shell.PickCount} time(s), not once");
        shell.Lifecycle.OpenSettingsCommand.Execute(null);
        shell.Settle();
        Assert.NotNull(shell.Lifecycle.SettingsSheet);
        Assert.True(
            shell.Shell.SettingsOverlay.IsKeyboardFocusWithin,
            $"premise: the keys are on {Keyboard.FocusedElement?.ToString() ?? "nothing"}, outside Settings");
        shell.PickAnswer = null;

        shell.ReleaseOpenSession();
        shell.WaitForTheOpenToEnd();

        Assert.StartsWith("Could not open vault", shell.Lifecycle.StatusText, StringComparison.Ordinal);
        Assert.NotNull(shell.Lifecycle.SettingsSheet);
        Assert.True(
            shell.Shell.SettingsOverlay.IsKeyboardFocusWithin,
            $"the failed open moved the keys to {Keyboard.FocusedElement?.ToString() ?? "nothing"}, outside Settings");

        Press(shell, Key.Enter);
        shell.Settle();

        Assert.True(shell.PickCount == 1, $"an Enter after the failed open raised the folder picker behind Settings ({shell.PickCount} picks in all, not one)");
        _ = Assert.Single(shell.OpenRequests);

        Press(shell, Key.Escape);
        shell.Settle();

        Assert.Null(shell.Lifecycle.SettingsSheet);
    });

    /// <summary>#2233: a held Enter on Open Vault raises the folder picker once. A cancelled
    /// picker gives the keys back to Open Vault, which stays on while an open runs, so a repeat
    /// that came after the picker closed pressed it again. Here the picker is the shell's seam,
    /// which answers at once, so each repeat at base reached Open Vault; the fact shows the
    /// fence, and counts the picker's openings. What a repeat does inside the real picker, a
    /// native dialog, is not this fence's to change.</summary>
    [Fact]
    public void AHeldEnterOnOpenVaultRaisesThePickerOnce() => RunSta(() =>
    {
        using var shell = new WelcomeShell();
        shell.PickAnswer = null;
        _ = shell.Shell.Activate();
        Button open = shell.Shell.OpenVaultButton;
        TakeTheKeys(open);

        HeldKeys.Hold(shell.Shell, Key.Enter, repeats: 6);
        shell.WaitForTheOpenToEnd();

        Assert.True(shell.PickCount == 1, $"a held Enter raised the folder picker {shell.PickCount} times");
        Assert.Empty(shell.OpenRequests);
        Assert.Same(open, Keyboard.FocusedElement);
    });

    /// <summary>#2233: the same for a recent vault whose folder is gone: its box asks whether to
    /// remove it, and its default, No, gives the keys back to the recent vault's button. Each
    /// key waits here for the open to end before the next, so at base each repeat pressed the
    /// button again and asked again.</summary>
    [Fact]
    public void AHeldEnterOnAMissingRecentVaultAsksOnce() => RunSta(() =>
    {
        string missing = Path.Combine(Path.GetTempPath(), $"slate-gone-{Guid.NewGuid():N}");
        using var shell = new WelcomeShell(missing);
        shell.ReleaseParks();
        _ = shell.Shell.Activate();
        Button recent = shell.RecentButton(missing);
        TakeTheKeys(recent);

        HeldKeys.Down(shell.Shell, Key.Enter, held: false);
        shell.WaitForTheOpenToEnd();
        Assert.True(shell.ConfirmCount == 1, $"premise: Enter on the missing recent vault asked {shell.ConfirmCount} times");
        Assert.Same(recent, Keyboard.FocusedElement);
        for (int repeat = 0; repeat < 3; repeat++)
        {
            HeldKeys.Down(shell.Shell, Key.Enter, held: true);
            shell.WaitForTheOpenToEnd();
        }

        HeldKeys.Up(shell.Shell, Key.Enter);
        shell.Settle();

        Assert.True(shell.ConfirmCount == 1, $"a held Enter asked to remove the missing recent vault {shell.ConfirmCount} times");
        Assert.Empty(shell.OpenRequests);
        Assert.Same(recent, Keyboard.FocusedElement);
    });

    private static AutomationPeer PeerOf(UIElement element) => UIElementAutomationPeer.CreatePeerForElement(element);

    private static void TakeTheKeys(UIElement element)
    {
        Assert.True(element.Focus(), $"keyboard premise: {element} could not take the keys");
        PumpedDispatcher.Drain();
        Assert.Same(element, Keyboard.FocusedElement);
    }

    /// <summary>A theme and an accent store in the shell's own state folder, so the sheet
    /// reads no preferences of the machine's.</summary>
    private static void GiveItPreferencesOfItsOwn(WelcomeShell shell)
    {
        string file = Path.Combine(shell.StateFolder("preferences"), "preferences.json");
        shell.Lifecycle.ThemePreference = new ThemePreference(new AppPreferencesStore(file), _ => { });
        shell.Lifecycle.AccentPreference = new AccentPreference(new AppPreferencesStore(file), _ => { });
    }

    /// <summary>A key through WPF's input pipeline, down then up, to the element holding the
    /// keys. A key-down nothing handles goes on to WPF's access keys, as a real one
    /// does.</summary>
    private static void Press(WelcomeShell shell, Key key)
    {
        foreach (RoutedEvent direction in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
        {
            InputManager.Current.ProcessInput(
                new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(shell.Shell)!, Environment.TickCount, key)
                {
                    RoutedEvent = direction,
                });
        }
    }

    /// <summary>Text typed on <paramref name="target"/>, as WPF turns a key's WM_CHAR into
    /// text input; the access key manager reads the input nothing took.</summary>
    private static void Type(IInputElement target, string text) =>
        _ = TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, target, text));

    private static string Q(string text) => $"\"{text.Replace("\r", "\\r", StringComparison.Ordinal)}\"";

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
