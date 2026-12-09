// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using static SlateWindows.Tests.EditorPopoverPresenceAndSwapTests;

namespace SlateWindows.Tests;

/// <summary>
/// #2113: the editor popover's facts that take the desktop itself, moved from
/// <see cref="EditorPopoverPresenceAndSwapTests"/>. One puts another program in
/// front, tapping a key so this process may set the foreground; four hand the
/// keys to another window of the app and bring the shell back with a real
/// activation. They run after every other fact (<see cref="DesktopInputCollection"/>),
/// so no other fact runs in a process that may set the foreground.
/// </summary>
[Collection(DesktopInputCollection.Name)]
public sealed class EditorPopoverAnotherAppTests
{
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
        using var host = new ShownShell(("source.md", EditorPopoverPresenceAndSwapTests.SourceText), ("target.md", TargetText));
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
        using var host = new ShownShell(("source.md", EditorPopoverPresenceAndSwapTests.SourceText), ("target.md", TargetText));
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

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "the editor popover presence and swap fact timed out.");
}
