// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SlateWindows.Commands;
using SlateWindows.FileManagement;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-38b (#1665; the owner's CD27, answered rule A on 2026-11-28): while the keys
/// are inside an open editor popover (Ctrl+E's embed preview, Ctrl+Enter's citation
/// popover), the shell treats it as a modal surface. <c>OpenModalSurface</c> names it, the
/// menu is off, the chords every sheet refuses do not act behind it, and coming back to the
/// window does not rescan. Every surface still opens over it and gives the keys back to it
/// when it is cancelled. A popover the keys are not in changes nothing. On the shown shell,
/// the keys raised on the element that holds them, the window's activation through its own
/// messages (<see cref="WindowActivation"/>), and no private field read or written.
/// </summary>
public sealed class ModalPopoverTests
{
    private const string SourceText =
        "# Source\n\nPlain prose here.\n\n![[target#Destination]]\n\nA citation [@doe] here.\n\n- [ ] a task\n";

    private const string TargetText = "# Lead\n\n## Destination\n\nSection body.\n";

    private readonly ITestOutputHelper _output;

    public ModalPopoverTests(ITestOutputHelper output) => _output = output;

    /// <summary>With the keys in the popover the menu is off, F10 opens nothing, and the
    /// sheets' own presentation (the row scrims, the title bar's and status bar's buttons)
    /// stays as it was. A press on a Files row takes the keys out with the popover still
    /// open: the menu is on again and F6 moves on to the tab bar.</summary>
    [Fact]
    public void WithTheKeysInThePopoverTheMenuIsDisabled() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.FocusTheEditor();
        Assert.True(bench.Shell.MainMenu.IsEnabled, "premise: the menu is off with the keys in the editor");

        bench.OpenTheEmbedPreview();

        Assert.False(bench.Shell.MainMenu.IsEnabled, $"the menu is on with the keys in the popover ({bench.Where})");
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
        Assert.False(bench.Shell.IsModalSurfaceOpen, "the popover turned on the sheets' presentation: the row scrims and the title bar's buttons");
        Assert.False(bench.PressSystem(Key.F10, ModifierKeys.None), "F10 inside the popover was taken");
        Assert.False(bench.Shell.AppMenuItem.IsSubmenuOpen, "F10 inside the popover opened the menu");
        Assert.Same(bench.Close, Keyboard.FocusedElement);

        TreeViewItem row = ShownShell.Descendants(bench.Shell.FilesTree).OfType<TreeViewItem>().First(item => item.IsVisible);
        _ = bench.Host.PressPointer(row);
        bench.Wait(300);

        Assert.True(bench.Interactions.IsPopoverOpen, "premise: the press on a Files row closed the popover");
        Assert.True(row.IsKeyboardFocusWithin, $"premise: the press left the keys on {bench.Where}");
        Assert.Null(bench.Shell.OpenModalSurface);
        Assert.True(bench.Shell.MainMenu.IsEnabled, "the menu stayed off with the keys out of the popover");
        _ = bench.Press(Key.F6);
        Assert.Equal(ShellRegionKind.TabBar, ((IShellRegionHost)bench.Shell).FocusedRegion());
    });

    /// <summary>A citation's popover a resting pointer opened changes nothing while the keys
    /// stay in the editor: no surface is open, the menu is on and F6 moves on. A programmatic
    /// focus into it, as a screen reader moves the keys, makes it the modal surface, and the
    /// menu goes off.</summary>
    [Fact]
    public void AHoveredPopoverChangesNothingUntilTheKeysEnterIt() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.FocusTheEditor();
        bench.Interactions.HoverAt(SourceText.IndexOf("[@doe]", StringComparison.Ordinal) + 2);
        bench.Settle();
        Assert.True(bench.Interactions.IsPopoverOpen, "premise: resting on the citation opened no popover");
        Assert.False(bench.KeysInPopover, $"premise: the hovered popover took the keys ({bench.Where})");

        Assert.Null(bench.Shell.OpenModalSurface);
        Assert.True(bench.Shell.MainMenu.IsEnabled, "a hovered popover the keys are not in turned the menu off");
        Assert.Equal(ShellRegionKind.Editor, ((IShellRegionHost)bench.Shell).FocusedRegion());
        _ = bench.Press(Key.F6);
        ShellRegionKind? region = ((IShellRegionHost)bench.Shell).FocusedRegion();
        Assert.True(region is not null and not ShellRegionKind.Editor, $"F6 with a hovered popover did not move on from the editor (the keys are on {bench.Where})");
        Assert.True(bench.Interactions.IsPopoverOpen, "premise: F6 closed the hovered popover");

        Button close = bench.Close;
        Assert.True(close.Focus(), "premise: the popover's Close refused a programmatic focus");
        bench.Settle();
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
        Assert.False(bench.Shell.MainMenu.IsEnabled, "the menu stayed on with the keys in the hovered popover");
    });

    /// <summary>The control for the refusals above: with no popover, F10 is the menu's.
    /// A desktop with no foreground window refuses a menu the keys (#1680), and there the
    /// fact says it measured nothing.</summary>
    [Fact]
    public void F10OpensTheMenuWithNoPopover() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.FocusTheEditor();

        Assert.True(bench.PressSystem(Key.F10, ModifierKeys.None), "F10 with no popover was not taken, so its refusal in the popover proves nothing");
        bench.Settle();
        if (!KeysFirstRecorder.TheKeysAreIn(bench.Shell.MainMenu))
        {
            _ = KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu($"F10 left the keys on {bench.Where}");
        }

        Assert.True(bench.Shell.AppMenuItem.IsSubmenuOpen, "F10 with no popover did not open the menu");
        _ = bench.Press(Key.Escape);
        _ = bench.Press(Key.Escape);
    });

    /// <summary>Each of the eight surfaces the shell admits opens over the popover, and its
    /// Escape gives the keys back to the popover's Close, where the menu is off again.</summary>
    [Theory]
    [InlineData("QuickOpen")]
    [InlineData("CommandPalette")]
    [InlineData("SearchOverlay")]
    [InlineData("TemplatePicker")]
    [InlineData("BulkRename")]
    [InlineData("Settings")]
    [InlineData("CitationSummary")]
    [InlineData("MoveTo")]
    public void EverySurfaceOpensOverThePopoverAndGivesTheKeysBack(string surfaceName) => RunSta(() =>
    {
        ModalSurface surface = Enum.Parse<ModalSurface>(surfaceName);
        using var bench = new Bench(extras: true);
        bench.OpenTheEmbedPreview();
        Assert.False(bench.Shell.MainMenu.IsEnabled, "premise: the menu is on with the keys in the popover");

        bench.Open(surface);
        Assert.True(PumpedDispatcher.PumpUntil(() => bench.IsOpen(surface), TimeSpan.FromSeconds(10)), $"{surface} did not open over the popover");
        bench.Wait(300);
        Assert.Equal(surface, bench.Shell.OpenModalSurface);
        Assert.True(bench.Interactions.IsPopoverOpen, $"{surface} closed the popover under it");

        _ = bench.Press(Key.Escape);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !bench.IsOpen(surface) && ReferenceEquals(Keyboard.FocusedElement, bench.Close), TimeSpan.FromSeconds(10)),
            $"after {surface}'s Escape the keys are on {bench.Where}, not on the popover's Close");
        bench.Wait(300);
        Assert.Same(bench.Close, Keyboard.FocusedElement);
        Assert.True(bench.Interactions.IsPopoverOpen, $"{surface}'s Escape closed the popover");
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
        Assert.False(bench.Shell.MainMenu.IsEnabled, $"the menu stayed on with the keys back in the popover after {surface}");
    });

    /// <summary>The chords every sheet refuses do nothing from inside the popover: the keys
    /// stay on its Close, it stays open, the tab stays, no find bar and no menu opens. On
    /// main they acted behind it, and Ctrl+W left the keys on an unnamed element. Alt+E is
    /// not taken at all (the window's menu key route refuses a disabled menu), and Alt alone
    /// goes through the input manager, as step 0 drove it, where WPF's menu mode starts on
    /// its release.</summary>
    [Theory]
    [InlineData("Alt+E")]
    [InlineData("Alt")]
    [InlineData("Ctrl+Alt+F")]
    [InlineData("Ctrl+F")]
    [InlineData("Ctrl+W")]
    [InlineData("Ctrl+F4")]
    public void TheChordsEverySheetRefusesAreRefusedInThePopover(string chord) => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheEmbedPreview();
        int tabs = bench.Workspace.ActiveGroup.Tabs.Count;
        Button close = bench.Close;

        bool handled = chord switch
        {
            "Alt+E" => bench.PressSystem(Key.E, ModifierKeys.Alt),
            "Alt" => bench.AltAlone(),
            "Ctrl+Alt+F" => bench.Press(Key.F, ModifierKeys.Control | ModifierKeys.Alt),
            "Ctrl+F" => bench.Press(Key.F, ModifierKeys.Control),
            "Ctrl+W" => bench.Press(Key.W, ModifierKeys.Control),
            _ => bench.Press(Key.F4, ModifierKeys.Control),
        };
        bench.Wait(300);

        if (chord == "Alt+E")
        {
            Assert.False(handled, "Alt+E inside the popover was taken");
        }

        if (chord == "Alt")
        {
            // The merge judge's nit 4: where the desktop refuses the menu the keys
            // (#1680), that they did not reach it proves nothing, main passing too.
            // The menu is off behind the popover, and a disabled menu takes the keys
            // on no desktop.
            Assert.False(bench.Shell.MainMenu.IsEnabled, "the menu Alt alone enters is still on behind the popover");
        }

        Assert.False(KeysFirstRecorder.TheKeysAreIn(bench.Shell.MainMenu), $"{chord} put the keys in the menu behind the popover");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, close), $"{chord} (handled {handled}) took the keys out of the popover to {bench.Where}");
        Assert.True(bench.Interactions.IsPopoverOpen, $"{chord} closed the popover");
        Assert.Equal(tabs, bench.Workspace.ActiveGroup.Tabs.Count);
        Assert.False(bench.Tab.FindInNote.IsOpen, $"{chord} opened the find bar behind the popover");
        Assert.False(bench.Shell.AppMenuItem.IsSubmenuOpen, $"{chord} opened the menu behind the popover");
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
    });

    /// <summary>The window coming back while the keys are in the popover does not rescan, as
    /// under every surface: at its Activated, with the keys on nothing yet, the popover still
    /// counts by the window's own memory of where they were. The control: with the popover
    /// closed, the same absence rescans.</summary>
    [Fact]
    public void ARealActivationDoesNotRescanWhileTheKeysAreInThePopover() => RunSta(() =>
    {
        using var bench = new Bench(activate: false);
        // The window's first activation, which never rescans.
        WindowActivation.ComeBack(bench.Shell);
        bench.Settle();
        bench.OpenTheEmbedPreview();
        var atActivated = new List<string>();
        void Activated(object? sender, EventArgs e) =>
            atActivated.Add($"{bench.Shell.OpenModalSurface?.ToString() ?? "nothing"} (the keys on {Bench.Describe(Keyboard.FocusedElement)}, "
                + $"the rescan's modal answer {bench.Host.Lifecycle.ModalSurfaceOpen?.Invoke()})");
        bench.Shell.Activated += Activated;
        try
        {
            Task before = bench.Host.Lifecycle.RescanCompletion;
            WindowActivation.GoAway(bench.Shell);
            bench.Settle();
            Assert.Null(Keyboard.FocusedElement);
            bench.Wait(2300);
            WindowActivation.ComeBack(bench.Shell);

            Assert.Same(before, bench.Host.Lifecycle.RescanCompletion);
            string at = Assert.Single(atActivated);
            Assert.StartsWith("EditorPopover ", at, StringComparison.Ordinal);
            Assert.EndsWith("the rescan's modal answer True)", at, StringComparison.Ordinal);
            bench.Settle();
            Assert.Same(bench.Close, Keyboard.FocusedElement);
            Assert.True(bench.Interactions.IsPopoverOpen, "the activation closed the popover");

            // The control: the popover closed, the same absence rescans.
            _ = bench.Press(Key.Escape);
            bench.Wait(300);
            Assert.False(bench.Interactions.IsPopoverOpen, "premise: Escape did not close the popover");
            WindowActivation.GoAway(bench.Shell);
            bench.Settle();
            bench.Wait(2300);
            WindowActivation.ComeBack(bench.Shell);
            Assert.NotSame(before, bench.Host.Lifecycle.RescanCompletion);
            PumpedDispatcher.PumpUntilDrained(bench.Host.Lifecycle.RescanCompletion);
            bench.Settle();
        }
        finally
        {
            bench.Shell.Activated -= Activated;
        }
    });

    /// <summary>The lead's ruling on call 3, by cause: a surface over the popover closing
    /// can turn the menu on until the keys come back to the popover, and the palette gives
    /// them back in the restore it queues at Input priority as it closes. A probe queued at
    /// Input priority at the edge where the menu turns on runs after that restore, first in
    /// first out, and by then the menu is off again and the keys are on the popover's Close;
    /// a restore delayed past it leaves the probe reading the menu on. The menu turns on at
    /// most once, and a close that never turns it on, the best outcome, passes too. Nothing
    /// latches the menu off meanwhile.</summary>
    [Fact]
    public void TheMenuIsOffAgainByTheInputItemAfterASurfaceOverThePopoverCloses() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheEmbedPreview();
        Assert.False(bench.Shell.MainMenu.IsEnabled, "premise: the menu is on with the keys in the popover");
        Button close = bench.Close;
        _ = bench.Press(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.True(PumpedDispatcher.PumpUntil(() => bench.Host.Palette.IsOpen, TimeSpan.FromSeconds(5)), "premise: the palette did not open over the popover");
        bench.Wait(300);

        int edges = 0;
        string? probed = null;
        void Changed(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is true && edges++ == 0)
            {
                _ = bench.Shell.Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    () => probed = $"menu {(bench.Shell.MainMenu.IsEnabled ? "on" : "off")}, the keys on {Bench.Describe(Keyboard.FocusedElement)}");
            }
        }

        bench.Shell.MainMenu.IsEnabledChanged += Changed;
        try
        {
            _ = bench.Press(Key.Escape);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => ReferenceEquals(Keyboard.FocusedElement, close), TimeSpan.FromSeconds(5)),
                $"after the palette's Escape the keys are on {bench.Where}, not on the popover's Close");
            bench.Wait(300);
            _ = PumpedDispatcher.PumpUntil(() => edges == 0 || probed is not null, TimeSpan.FromSeconds(5));
        }
        finally
        {
            bench.Shell.MainMenu.IsEnabledChanged -= Changed;
        }

        Assert.Same(close, Keyboard.FocusedElement);
        if (edges == 0)
        {
            // The best outcome: the menu never read on while the palette closed.
            _output.WriteLine("the menu stayed off throughout the close, so no Input item was queued");
            Assert.Null(probed);
        }
        else
        {
            _output.WriteLine($"the menu turned on {edges} time(s); the Input item queued at the edge read: {probed}");
            Assert.True(edges <= 1, $"the menu turned on {edges} times while the palette over the popover closed");
            Assert.Equal($"menu off, the keys on {Bench.Describe(close)}", probed);
        }

        Assert.False(bench.Shell.MainMenu.IsEnabled, "the menu stayed on with the keys back in the popover");
    });

    /// <summary>#1955 (CB-38b's merge judge, nit 2): a canvas or graph popup in another
    /// group is asked again each time the canvas overlay probe says a surface opened or
    /// closed, and it stays closed while the probe reads one open (ShellPopupGate). The
    /// stand-in below is asked as such a popup is and records each time it would reopen.
    /// With the keys in the popover the probe reads a surface open, and so it does under
    /// the palette opened over it. As the palette closes, the keys stay on its field until
    /// its restore gives them back to the popover, and the probe was told every surface had
    /// gone in between: the popup reopened for a render and closed again. A close is told
    /// once the keys have settled, so the restore leaves nothing to tell.</summary>
    [Fact]
    public void APopupInAnotherGroupStaysClosedWhileASurfaceOverThePopoverCloses() => RunSta(() =>
    {
        static bool OverlayOpen() => SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayIsOpen();

        using var bench = new Bench();
        bench.OpenTheEmbedPreview();
        Button close = bench.Close;
        Assert.True(OverlayOpen(), $"premise: the overlay probe reads nothing open with the keys in the popover ({bench.Where})");
        _ = bench.Press(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.True(PumpedDispatcher.PumpUntil(() => bench.Host.Palette.IsOpen, TimeSpan.FromSeconds(5)), "premise: the palette did not open over the popover");
        bench.Settle();
        Assert.True(OverlayOpen(), "premise: the overlay probe reads nothing open under the palette");

        var reopened = new List<string>();
        void Asked()
        {
            if (!OverlayOpen())
            {
                reopened.Add($"the keys on {Bench.Describe(Keyboard.FocusedElement)}");
            }
        }

        SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayChanged += Asked;
        try
        {
            _ = bench.Press(Key.Escape);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => ReferenceEquals(Keyboard.FocusedElement, close), TimeSpan.FromSeconds(5)),
                $"premise: after the palette's Escape the keys are on {bench.Where}, not on the popover's Close");
            bench.Settle();
        }
        finally
        {
            SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayChanged -= Asked;
        }

        Assert.False(bench.Host.Palette.IsOpen, "premise: the palette is still open");
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
        Assert.True(OverlayOpen(), "premise: the overlay probe reads nothing open with the keys back in the popover");
        Assert.True(
            reopened.Count == 0,
            $"a popup in another group reopened while the palette over the popover closed: {string.Join("; ", reopened)}");
    });

    /// <summary>#1955 (the red team's L3 on 46-18a): the twin of the fact above with no
    /// surface under the palette. Closing it leaves nothing open, and the popups are told
    /// so once, when the keys have settled, with the probe reading nothing open: a close
    /// that waits is still told.</summary>
    [Fact]
    public void ThePopupsAreToldOnceThatTheLastSurfaceClosed() => RunSta(() =>
    {
        static bool OverlayOpen() => SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayIsOpen();

        using var bench = new Bench();
        bench.FocusTheEditor();
        _ = bench.Press(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.True(PumpedDispatcher.PumpUntil(() => bench.Host.Palette.IsOpen, TimeSpan.FromSeconds(5)), "premise: the palette did not open");
        bench.Settle();
        Assert.True(OverlayOpen(), "premise: the overlay probe reads nothing open under the palette");

        var told = new List<bool>();
        void Asked() => told.Add(OverlayOpen());

        SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayChanged += Asked;
        try
        {
            _ = bench.Press(Key.Escape);
            bench.Settle();
        }
        finally
        {
            SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayChanged -= Asked;
        }

        Assert.False(bench.Host.Palette.IsOpen, "premise: the palette is still open");
        Assert.Null(bench.Shell.OpenModalSurface);
        Assert.True(bench.Editor.TextArea.IsKeyboardFocusWithin, $"premise: the palette's Escape left the keys on {bench.Where}, not in the editor");
        Assert.Equal([false], told);
    });

    /// <summary>#1955 (the red team's L3 on 46-18a): a stacked twin. The palette's Quick
    /// Open row opens Quick Open while the palette is still up, and the palette goes once the
    /// command returns (P9 step 4), so as the palette closes Quick Open is open under it. Some surface is open throughout, and the popups
    /// are told nothing.</summary>
    [Fact]
    public void ThePopupsAreToldNothingWhenThePaletteClosesOverAnotherSurface() => RunSta(() =>
    {
        static bool OverlayOpen() => SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayIsOpen();

        using var bench = new Bench();
        bench.FocusTheEditor();
        CommandPaletteViewModel palette = bench.Host.Palette;
        _ = bench.Press(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.True(PumpedDispatcher.PumpUntil(() => palette.IsOpen, TimeSpan.FromSeconds(5)), "premise: the palette did not open");
        palette.Query = "quick open";
        PumpedDispatcher.PumpUntilDrained(palette.RankCompletion);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => palette.Rows.Any(row => row.Id == ChordTable.Ids.QuickOpen), TimeSpan.FromSeconds(10)),
            "premise: the palette lists no Quick Open row");
        bench.Settle();

        int told = 0;
        void Asked() => told++;

        SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayChanged += Asked;
        try
        {
            palette.Invoke(palette.Rows.First(row => row.Id == ChordTable.Ids.QuickOpen));
            Assert.True(PumpedDispatcher.PumpUntil(() => bench.Switcher.IsOpen, TimeSpan.FromSeconds(5)), "premise: the palette's row did not open Quick Open");
            bench.Settle();
        }
        finally
        {
            SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayChanged -= Asked;
        }

        Assert.False(bench.Host.Palette.IsOpen, "premise: the palette is still open");
        Assert.Equal(ModalSurface.QuickOpen, bench.Shell.OpenModalSurface);
        Assert.True(OverlayOpen(), "premise: the overlay probe reads nothing open under Quick Open");
        Assert.True(told == 0, $"the popups were told {told} time(s) while the palette closed over Quick Open");
    });

    /// <summary>#1955 (the red team's L2 on 46-18a; #1790): a close waits for the keys to
    /// settle, and the probe reads the surfaces as they are, so a popup asked in that wait
    /// finds nothing open and opens. A surface that opens before the wait ends is told at
    /// once, so the popup closes under it. The palette closes over the editor; before the
    /// close is told, a popup is asked and Quick Open opens. A rise read against what was
    /// last told was dropped, and the close, told at Background, found Quick Open open and
    /// said nothing: the popup stayed over Quick Open.</summary>
    [Fact]
    public void ASurfaceThatOpensWhileACloseWaitsIsToldAtOnce() => RunSta(() =>
    {
        static bool OverlayOpen() => SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayIsOpen();

        using var bench = new Bench();
        bench.FocusTheEditor();
        _ = bench.Press(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.True(PumpedDispatcher.PumpUntil(() => bench.Host.Palette.IsOpen, TimeSpan.FromSeconds(5)), "premise: the palette did not open");
        bench.Settle();

        bool openedInTheWait = false;
        bool quickOpenPressed = false;
        var toldSince = new List<bool>();
        void Asked()
        {
            if (quickOpenPressed)
            {
                toldSince.Add(OverlayOpen());
            }
        }

        SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayChanged += Asked;
        try
        {
            // The palette's Escape, with nothing pumped after it: its restore is queued at
            // Normal priority, and the close it makes waits for Background.
            _ = bench.Host.Press(Keyboard.FocusedElement ?? bench.Shell, Key.Escape, ModifierKeys.None);
            Assert.False(bench.Host.Palette.IsOpen, "premise: Escape did not close the palette");
            _ = Dispatcher.CurrentDispatcher.InvokeAsync(
                () =>
                {
                    // Behind the restore, ahead of the close: a popup asked now opens.
                    openedInTheWait = !OverlayOpen();
                    quickOpenPressed = true;
                    _ = bench.Host.Press(Keyboard.FocusedElement ?? bench.Shell, Key.O, ModifierKeys.Control);
                },
                DispatcherPriority.Normal);
            Assert.True(PumpedDispatcher.PumpUntil(() => bench.Switcher.IsOpen, TimeSpan.FromSeconds(5)), "premise: Ctrl+O did not open Quick Open");
            bench.Settle();
        }
        finally
        {
            SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayChanged -= Asked;
        }

        Assert.True(openedInTheWait, "premise: the probe read a surface open in the close's wait, so no popup opened there");
        Assert.Equal(ModalSurface.QuickOpen, bench.Shell.OpenModalSurface);
        Assert.True(OverlayOpen(), "premise: the overlay probe reads nothing open under Quick Open");
        Assert.True(
            toldSince.Contains(true),
            $"a popup that opened as the palette closed was never told Quick Open opened over it (told since: {string.Join(", ", toldSince)})");
    });

    /// <summary>A same-item reload (a rescan's reload of a note changed outside Slate)
    /// replaces the tab's editor session while the keys are in its popover, with no change
    /// of the old session's open state. The presentation follows in the same turn: the
    /// popover the keys were in is gone, so the menu is on again.</summary>
    [Fact]
    public void ThePresentationFollowsAPopoverThatGoesUnderTheKeys() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheEmbedPreview();
        Assert.False(bench.Shell.MainMenu.IsEnabled, "premise: the menu is on with the keys in the popover");
        EditorInteractionCoordinator before = bench.Interactions;

        bench.Tab.ReplaceItem(bench.Tab.Item);

        Assert.NotSame(before, bench.Tab.EditorInteractions);
        Assert.True(bench.Shell.MainMenu.IsEnabled, "the menu stayed off with the popover gone from under the keys");
        bench.Wait(300);
        Assert.Null(bench.Shell.OpenModalSurface);
        Assert.True(bench.Shell.MainMenu.IsEnabled, "the menu went off again after the popover went");
    });

    /// <summary>A context menu on a popover field (the Applications key, the raise Shift+F10
    /// makes from its key-down arm) keeps the popover modal while it holds the keys, and its
    /// Escape gives them back to the field. A desktop that refuses a popup the keys
    /// (#1680) says it measured nothing.</summary>
    [Fact]
    public void AContextMenuOnAPopoverFieldKeepsItModal() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheCitationPopover();
        TextBox field = bench.InPopover<TextBox>(box => AutomationProperties.GetName(box) == "Preview content" && box.IsVisible)
            ?? throw new Xunit.Sdk.XunitException("premise: the citation popover has no Preview content field");
        Assert.True(field.Focus(), "premise: the popover's field refused the keys");
        bench.Settle();
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);

        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(field)!, 0, Key.Apps)
        {
            RoutedEvent = Keyboard.KeyUpEvent,
        });
        bench.Wait(500);
        if (Keyboard.FocusedElement is not (MenuItem or ContextMenu))
        {
            _ = KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu($"the context menu left the keys on {bench.Where}");
        }

        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
        Assert.False(bench.Shell.MainMenu.IsEnabled, "the menu came on with the keys in a popover field's context menu");
        Assert.True(((IShellRegionHost)bench.Shell).ModalSurfaceOpen, "F6 would move on from a popover field's context menu");

        _ = bench.Press(Key.Escape);
        bench.Wait(500);
        Assert.Same(field, Keyboard.FocusedElement);
        Assert.True(bench.Interactions.IsPopoverOpen, "the context menu's Escape closed the popover");
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
        Assert.False(bench.Shell.MainMenu.IsEnabled, "the menu came on with the keys back in the popover field");
    });

    /// <summary>CB-39's late seat under the popover (Design 7): a Reveal asked from the
    /// editor waits on a folder that has not listed; the keys then go into the note's
    /// popover. When the folder lists, the wait ends, as it does under every surface: no row
    /// is selected behind the popover (where main selected it silently, retargeting the
    /// palette and Move To, which open over the popover, to a row the reader never saw
    /// selected), nothing opens, and the keys stay on the popover's Close.</summary>
    [Fact]
    public void ALateRevealEndsWhileTheKeysAreInThePopover() => RunSta(() =>
    {
        using var shell = new RevealBench();
        shell.FocusTheEditor();
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.OpenTheEmbedPreview();
        string? selected = shell.Sidebar.SelectedNode?.Path;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.NotEqual("docs/n.md", shell.Sidebar.SelectedNode?.Path);
        Assert.Equal(selected, shell.Sidebar.SelectedNode?.Path);
        Assert.Empty(shell.Opens);
        Assert.Same(shell.Close, Keyboard.FocusedElement);
        Assert.True(shell.Interactions.IsPopoverOpen, "the late seat closed the popover");
    });

    /// <summary>Codex round 2 on CB-38b: the keys on the loading body of Ctrl+E's preview, the
    /// palette opened over it and Move To invoked from it, the preview resolves beneath the
    /// sheet, and Escape cancels Move To. The element Move To saved is the loading body the card
    /// replaced, and its return lands it where every other surface's return lands a token that
    /// can no longer take the keys, in the scopes it was in: on the card's first stop, or on the
    /// card when it offers none, inside the popover. On main the return went to the Files
    /// tree.</summary>
    [Theory]
    [InlineData("a stop")]
    [InlineData("no stop")]
    public void MoveTosCancelLandsOnTheCardThatReplacedTheLoadingBody(string card) => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var files = new ShownShellSidebar(host);
        using var park = new ParkedPreview(host.Workspace);
        var loading = new LoadingPopover(host, files.Sidebar, park);
        loading.CheckANoteToMove();
        _ = loading.TabToTheLoadingBody();
        MoveToPickerViewModel picker = loading.InvokeMoveToFromThePalette();
        if (card == "no stop")
        {
            loading.TurnTheCardOffAsItArrives();
        }

        loading.Resolve();
        Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
        Assert.Same(picker, files.Sidebar.MoveToSheet);
        if (card == "no stop")
        {
            Assert.True(FirstStopIn(loading.Preview) is null, $"premise: the card still offers a stop, {Bench.Describe(FirstStopIn(loading.Preview))}");
        }

        loading.PressEscape();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => files.Sidebar.MoveToSheet is null, TimeSpan.FromSeconds(10)),
            "premise: Escape did not cancel Move To");
        loading.Wait(300);

        UIElement expected = card == "a stop"
            ? FirstStopIn(loading.Preview) ?? throw new Xunit.Sdk.XunitException("premise: the card offers no stop")
            : loading.Preview;
        Assert.True(
            ReferenceEquals(expected, Keyboard.FocusedElement),
            $"Move To's cancel left the keys on {Bench.Describe(Keyboard.FocusedElement)}, not on {Bench.Describe(expected)}");
        Assert.Equal(ModalSurface.EditorPopover, host.Shell.OpenModalSurface);
        Assert.True(loading.Interactions.IsPopoverOpen, "Move To's cancel closed the popover");
    });

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(180), "the CB-38b popover fact timed out.");

    /// <summary>The shipped shell over a vault whose note embeds a section and cites a key,
    /// with Quick Open, the Files sidebar and the workspace attached through the lifecycle's
    /// own setters, the ring wired as the window's WorkspaceReady wires it, and the note's
    /// link caches loaded so Ctrl+E resolves.</summary>
    private sealed class Bench : IDisposable
    {
        public Bench(bool activate = true, bool extras = false)
        {
            Host = new CommandPaletteTests.ShippedShellHost(shown: true, seed: root =>
            {
                File.WriteAllText(Path.Combine(root, "source.md"), SourceText);
                File.WriteAllText(Path.Combine(root, "target.md"), TargetText);
                if (extras)
                {
                    Directory.CreateDirectory(Path.Combine(root, "Templates"));
                    File.WriteAllText(Path.Combine(root, "Templates", "Meeting.md"), "# Meeting\n\nAgenda.\n");
                    Directory.CreateDirectory(Path.Combine(root, "Archive"));
                    File.WriteAllText(Path.Combine(root, "Archive", "old.md"), "# Old\n");
                }
            });
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
            ResourceDictionary[] layers = ThemeManager.DictionariesFor(SlateTheme.Light, highContrast: false);
            for (int index = 0; index < layers.Length; index++)
            {
                Host.Shell.Resources.MergedDictionaries.Insert(index, layers[index]);
            }

            Switcher = Host.AttachQuickOpen();
            Sidebar = Host.AttachFilesSidebar();
            Workspace = Host.AttachWorkspace(_ => { }, "source.md");
            Workspace.ShellRegionHost = Host.Shell;
            Settle();
            Tab = Workspace.ActiveGroup.ActiveTab!;
            Tab.EditorInteractions!.RefreshMathRangesForTests();
            Tab.EditorInteractions.RefreshArtifactCacheForTests();
            Settle();
            if (activate)
            {
                Host.Shell.Activate();
                Settle();
            }
        }

        public CommandPaletteTests.ShippedShellHost Host { get; }

        public MainWindow Shell => Host.Shell;

        public WorkspaceViewModel Workspace { get; }

        public FilesSidebarViewModel Sidebar { get; }

        public QuickSwitcherViewModel Switcher { get; }

        public WorkspaceTabViewModel Tab { get; }

        public EditorInteractionCoordinator Interactions => Tab.EditorInteractions!;

        public SlateTextEditor Editor =>
            ShownShell.Descendants(Shell).OfType<SlateTextEditor>().First(editor => ReferenceEquals(editor.DataContext, Tab));

        /// <summary>The popover's Close, its first stop.</summary>
        public Button Close => InPopover<Button>(button => AutomationProperties.GetAutomationId(button) == "EditorPopoverClose")
            ?? throw new Xunit.Sdk.XunitException("the popover has no Close");

        public string Where => Describe(Keyboard.FocusedElement);

        public void FocusTheEditor()
        {
            Assert.True(Editor.FocusInputOwner(), "premise: the editor refused the keys");
            Settle();
        }

        /// <summary>Ctrl+E on the embed, waited until the preview has resolved with the keys
        /// on the popover's Close.</summary>
        public void OpenTheEmbedPreview()
        {
            SlateTextEditor editor = Editor;
            _ = editor.FocusInputOwner();
            editor.Select(SourceText.IndexOf("![[target", StringComparison.Ordinal) + 4, 0);
            Settle();
            _ = Host.Press(editor.TextArea, Key.E, ModifierKeys.Control);
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Interactions.IsPopoverOpen
                        && !Interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal)
                        && ReferenceEquals(Keyboard.FocusedElement, Close),
                    TimeSpan.FromSeconds(20)),
                $"premise: Ctrl+E did not open the preview with the keys on its Close (they are on {Where})");
            Settle();
        }

        /// <summary>Ctrl+Enter on the citation, waited until the keys are in its popover.</summary>
        public void OpenTheCitationPopover()
        {
            SlateTextEditor editor = Editor;
            _ = editor.FocusInputOwner();
            editor.Select(SourceText.IndexOf("[@doe]", StringComparison.Ordinal) + 2, 0);
            Settle();
            _ = Host.Press(editor.TextArea, Key.Enter, ModifierKeys.Control);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Interactions.IsPopoverOpen && KeysInPopover, TimeSpan.FromSeconds(10)),
                $"premise: Ctrl+Enter did not open the citation popover with the keys in it (they are on {Where})");
            Settle();
        }

        public bool KeysInPopover =>
            Layer is { } layer && Keyboard.FocusedElement is DependencyObject keys && IsWithin(keys, layer);

        public FrameworkElement? Layer =>
            ShownShell.Descendants(Shell).OfType<FrameworkElement>().FirstOrDefault(element =>
                AutomationProperties.GetAutomationId(element) == "EditorInteractionPopover" && ReferenceEquals(element.DataContext, Tab));

        public T? InPopover<T>(Func<T, bool> predicate)
            where T : DependencyObject =>
            Layer is { } layer ? ShownShell.Descendants(layer).OfType<T>().FirstOrDefault(predicate) : null;

        /// <summary>One of the eight surfaces opened by the route its chord or button takes.</summary>
        public void Open(ModalSurface surface)
        {
            switch (surface)
            {
                case ModalSurface.QuickOpen:
                    _ = Press(Key.O, ModifierKeys.Control);
                    break;
                case ModalSurface.CommandPalette:
                    _ = Press(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
                    break;
                case ModalSurface.SearchOverlay:
                    _ = Press(Key.F, ModifierKeys.Control | ModifierKeys.Shift);
                    break;
                case ModalSurface.TemplatePicker:
                    _ = Press(Key.N, ModifierKeys.Control | ModifierKeys.Shift);
                    break;
                case ModalSurface.BulkRename:
                    _ = Press(Key.R, ModifierKeys.Control | ModifierKeys.Shift);
                    break;
                case ModalSurface.Settings:
                    _ = Press(Key.OemComma, ModifierKeys.Control);
                    break;
                case ModalSurface.CitationSummary:
                    _ = Press(Key.J, ModifierKeys.Control | ModifierKeys.Shift);
                    break;
                case ModalSurface.MoveTo:
                    // The Files toolbar's Move to… (Move To has no chord on Windows), with a
                    // note checked for it.
                    FileTreeNodeViewModel note = Sidebar.RootNodes.Single(row => row.Path == "target.md");
                    Assert.True(Sidebar.ToggleBatchSelection(note), "premise: target.md could not be checked");
                    Settle();
                    Assert.Same(Close, Keyboard.FocusedElement);
                    Sidebar.MoveToCommand.Execute(null);
                    Settle();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(surface), surface, null);
            }
        }

        public bool IsOpen(ModalSurface surface) => surface switch
        {
            ModalSurface.QuickOpen => Switcher.IsOpen,
            ModalSurface.CommandPalette => Host.Palette.IsOpen,
            ModalSurface.SearchOverlay => Host.Lifecycle.Search.IsOpen,
            ModalSurface.TemplatePicker => Workspace.TemplatePickerSheet is not null,
            ModalSurface.BulkRename => Workspace.BulkRenameSheet is not null,
            ModalSurface.Settings => Host.Lifecycle.SettingsSheet is not null,
            ModalSurface.CitationSummary => Workspace.CitationSummary is not null,
            ModalSurface.MoveTo => Sidebar.MoveToSheet is not null,
            _ => throw new ArgumentOutOfRangeException(nameof(surface), surface, null),
        };

        /// <summary>A key pressed on the element that holds the keys, through the window's
        /// routes; settled after.</summary>
        public bool Press(Key key, ModifierKeys modifiers = ModifierKeys.None)
        {
            IInputElement target = Keyboard.FocusedElement ?? Shell;
            bool handled = target is UIElement element ? Host.Press(element, key, modifiers) : Host.Press(target, key, modifiers);
            Settle();
            return handled;
        }

        /// <summary>A system key (F10, Alt and a letter) on the element that holds the keys.</summary>
        public bool PressSystem(Key key, ModifierKeys modifiers)
        {
            bool handled = Host.PressSystem(Keyboard.FocusedElement as UIElement ?? Shell, key, modifiers);
            Settle();
            return handled;
        }

        /// <summary>Alt pressed and released alone through the input manager, as step 0 drove
        /// it, so WPF's menu mode, which starts on the release, runs as for a real key. The
        /// key's arguments are the shipped shell host's own, a system key marked as the input
        /// manager marks Alt, raised from the element that holds the keys.</summary>
        public bool AltAlone()
        {
            PresentationSource source = PresentationSource.FromVisual(Shell)!;
            bool down = false;
            CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Alt, () => down = InputManager.Current.ProcessInput(SystemAlt(source, Keyboard.PreviewKeyDownEvent)));
            Settle();
            bool up = InputManager.Current.ProcessInput(SystemAlt(source, Keyboard.PreviewKeyUpEvent));
            Settle();
            return down || up;
        }

        private static KeyEventArgs SystemAlt(PresentationSource source, RoutedEvent routed)
        {
            KeyEventArgs args = CommandPaletteTests.ShippedShellHost.KeyArgs(source, Key.LeftAlt, system: true, routed);
            args.Source = (object?)Keyboard.FocusedElement ?? source.RootVisual;
            return args;
        }

        public void Settle()
        {
            for (int turn = 0; turn < 3; turn++)
            {
                Shell.UpdateLayout();
                PumpedDispatcher.Drain();
            }
        }

        public void Wait(int milliseconds)
        {
            _ = PumpedDispatcher.PumpUntil(() => false, TimeSpan.FromMilliseconds(milliseconds));
            Settle();
        }

        public static bool IsWithin(DependencyObject node, DependencyObject zone)
        {
            for (DependencyObject? at = node; at is not null;
                at = at is ContextMenu { PlacementTarget: { } target } ? target : at is Visual ? VisualTreeHelper.GetParent(at) ?? LogicalTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            {
                if (ReferenceEquals(at, zone))
                {
                    return true;
                }
            }

            return false;
        }

        public static string Describe(object? element) => element switch
        {
            null => "nothing",
            FrameworkElement framework => framework.GetType().Name
                + (AutomationProperties.GetAutomationId(framework) is { Length: > 0 } id ? $" ({id})" : string.Empty)
                + (AutomationProperties.GetName(framework) is { Length: > 0 } name ? $" '{name}'" : string.Empty),
            _ => element.GetType().Name,
        };

        public void Dispose() => Host.Dispose();
    }

    /// <summary>CB-39's late-seat shape (RevealInFilesTests' RevealShell) over the popover's
    /// note: the shipped shell with the Files sidebar attached as every shown shell's facts
    /// attach it (<see cref="ShownShellSidebar"/>), its folder loads run through a gate a
    /// fact can hold, and the workspace's Reveal handed to the sidebar as the lifecycle
    /// hands it.</summary>
    private sealed class RevealBench : IDisposable
    {
        private readonly ShownShellSidebar _attached;
        private TaskCompletionSource? _treeGate;

        public RevealBench()
        {
            Host = new ShownShell(
                ("source.md", SourceText),
                ("target.md", TargetText),
                ("a.md", "# A\n"),
                ("docs/n.md", "# N\n"),
                ("docs/other.md", "# Other\n"));
            Host.Workspace.IsRightPaneVisible = false;
            _attached = new ShownShellSidebar(Host, RunTreeWork);
            Sidebar = _attached.Sidebar;
            Host.Workspace.GraphRevealInSidebar = Sidebar.SelectPathFromSurface;
            Sidebar.OpenTargetRequested += (_, request) =>
            {
                Opens.Add(request.Path);
                Host.Workspace.OpenPath(request.Path, request.Target, fromSelection: !request.FocusEditor);
            };
            Host.Workspace.OpenPath("source.md");
            Host.Settle();
            Tab = Host.Workspace.ActiveGroup.ActiveTab!;
            Tab.EditorInteractions!.RefreshMathRangesForTests();
            Tab.EditorInteractions.RefreshArtifactCacheForTests();
            Host.Shell.Activate();
            Host.Settle();
        }

        public ShownShell Host { get; }

        public FilesSidebarViewModel Sidebar { get; }

        public WorkspaceTabViewModel Tab { get; }

        public EditorInteractionCoordinator Interactions => Tab.EditorInteractions!;

        public List<string> Opens { get; } = [];

        public Button Close =>
            ShownShell.Descendants(Host.Shell).OfType<FrameworkElement>()
                .Where(element => AutomationProperties.GetAutomationId(element) == "EditorInteractionPopover" && ReferenceEquals(element.DataContext, Tab))
                .SelectMany(layer => ShownShell.Descendants(layer).OfType<Button>())
                .First(button => AutomationProperties.GetAutomationId(button) == "EditorPopoverClose");

        private SlateTextEditor Editor =>
            ShownShell.Descendants(Host.Shell).OfType<SlateTextEditor>().First(editor => ReferenceEquals(editor.DataContext, Tab));

        public void FocusTheEditor()
        {
            Assert.True(Editor.FocusInputOwner(), "premise: the editor refused the keys");
            Host.Settle();
        }

        public void OpenTheEmbedPreview()
        {
            SlateTextEditor editor = Editor;
            editor.Select(SourceText.IndexOf("![[target", StringComparison.Ordinal) + 4, 0);
            Host.Settle();
            bool handled = false;
            CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () =>
            {
                PresentationSource source = PresentationSource.FromVisual(editor.TextArea)!;
                var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.E) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                editor.TextArea.RaiseEvent(preview);
                handled = preview.Handled;
                if (!handled)
                {
                    var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.E) { RoutedEvent = Keyboard.KeyDownEvent };
                    editor.TextArea.RaiseEvent(down);
                    handled = down.Handled;
                }
            });
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Interactions.IsPopoverOpen
                        && !Interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal)
                        && ReferenceEquals(Keyboard.FocusedElement, Close),
                    TimeSpan.FromSeconds(20)),
                $"premise: Ctrl+E (handled {handled}) did not open the preview with the keys on its Close (they are on {Bench.Describe(Keyboard.FocusedElement)})");
            Host.Settle();
        }

        public void HoldTreeWork() =>
            Volatile.Write(ref _treeGate, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public void ReleaseTreeWork() => Interlocked.Exchange(ref _treeGate, null)?.TrySetResult();

        public void SettleLoads()
        {
            for (int round = 0; round < 4; round++)
            {
                PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion);
                PumpedDispatcher.PumpUntilDrained(Sidebar.ChildExpansionCompletion);
                Host.Shell.UpdateLayout();
                PumpedDispatcher.Drain();
            }
        }

        private Task RunTreeWork(Action work, CancellationToken token) =>
            Volatile.Read(ref _treeGate) is { } gate ? RunAfter(gate.Task, work, token) : Task.Run(work, token);

        private static async Task RunAfter(Task gate, Action work, CancellationToken token)
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            await Task.Run(work, token).ConfigureAwait(false);
        }

        public void Dispose()
        {
            ReleaseTreeWork();
            try
            {
                // The folder loads and refreshes the gate held run now, and end before
                // the sidebar's session work and the shell's session go (TestWaitCensus
                // rule 3b).
                PumpedDispatcher.PumpUntilDrained(Sidebar.ChildExpansionCompletion);
                PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion);
                _attached.Dispose();
            }
            finally
            {
                Host.Dispose();
            }
        }
    }

    /// <summary>The first element under <paramref name="root"/>, in the order Tab visits
    /// them, that can take the keys.</summary>
    private static UIElement? FirstStopIn(DependencyObject root) =>
        ShownShell.Descendants(root).OfType<UIElement>().FirstOrDefault(element =>
            element.Focusable && element.IsVisible && element.IsEnabled && KeyboardNavigation.GetIsTabStop(element));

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

    /// <summary>The embed preview's resolve, parked in the workers' fault seam for every tab
    /// the workspace builds from now on, until <see cref="Release"/>
    /// (EditorPopoverPresenceAndSwapTests' park). The park outlasts every fact's budget
    /// (<see cref="Parks.Bound"/>), so inside the fact only Release ends it; Dispose always
    /// releases it. The events are left to the collector (#1673): a resolve still waking on
    /// the release must not meet a disposed event.</summary>
    private sealed class ParkedPreview : IDisposable
    {
        private readonly WorkspaceViewModel _workspace;

        public ParkedPreview(WorkspaceViewModel workspace)
        {
            _workspace = workspace;
            workspace.InteractionBackgroundFaultForTests = kind =>
            {
                if (kind != EditorInteractionWorkerKind.EmbedPreview)
                {
                    return null;
                }

                Parked.Set();
                _ = Release.Wait(Parks.Bound);
                return null;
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

    /// <summary>CB-22's M6b shape in the shown shell with the Files sidebar attached, active:
    /// Preview Embed asked for before the note's links publish, so the popover opens saying
    /// "Loading" when they do, with the keys on its Close, and its resolve stays parked until
    /// <see cref="Resolve"/> (EditorPopoverPresenceAndSwapTests' loading preview).</summary>
    private sealed class LoadingPopover
    {
        private readonly ShownShell _host;
        private readonly FilesSidebarViewModel _sidebar;
        private readonly ParkedPreview _park;

        public LoadingPopover(ShownShell host, FilesSidebarViewModel sidebar, ParkedPreview park)
        {
            _host = host;
            _sidebar = sidebar;
            _park = park;
            host.Shell.Activate();
            host.Settle();
            host.Workspace.OpenPath("source.md");
            Interactions = Assert.IsType<EditorInteractionCoordinator>(host.Workspace.ActiveGroup.ActiveTab!.EditorInteractions);
            // Asked before the dispatcher runs again, so before the note's links publish.
            Assert.True(Interactions.PreviewEmbedAt(SourceText.IndexOf("![[target", StringComparison.Ordinal) + 4));
            Assert.False(Interactions.IsPopoverOpen, "premise: the preview did not wait for the note's links");
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => park.Parked.IsSet
                        && Interactions.IsPopoverOpen
                        && Keyboard.FocusedElement is Button button
                        && AutomationProperties.GetAutomationId(button) == "EditorPopoverClose",
                    TimeSpan.FromSeconds(30)),
                $"premise: the loading popover never opened with the keys on Close (they are on {Bench.Describe(Keyboard.FocusedElement)})");
            host.Settle();
            Assert.StartsWith("Loading", Interactions.PopoverTitle, StringComparison.Ordinal);
            Close = (Button)Keyboard.FocusedElement;
            // Collapsed while the card loads, so not yet in the visual tree.
            Preview = LogicalDescendants(PopoverHost).OfType<EditorEmbedPreviewView>().Single();
        }

        public EditorInteractionCoordinator Interactions { get; }

        public Button Close { get; }

        /// <summary>The popover's card view, collapsed while it loads.</summary>
        public EditorEmbedPreviewView Preview { get; }

        private EditorInteractionPopoverHost PopoverHost =>
            Assert.Single(ShownShell.Descendants(_host.Shell).OfType<EditorInteractionPopoverHost>());

        /// <summary>target.md checked in the Files tree, the file Move To moves. The keys stay
        /// where they are.</summary>
        public void CheckANoteToMove()
        {
            FileTreeNodeViewModel note = _sidebar.RootNodes.Single(row => row.Path == "target.md");
            Assert.True(_sidebar.ToggleBatchSelection(note), "premise: target.md could not be checked");
            _host.Settle();
            Assert.Same(Close, Keyboard.FocusedElement);
        }

        /// <summary>Tab from Close: the keys go to the loading body, "Preview content", the
        /// stop after Close while the card loads.</summary>
        public TextBox TabToTheLoadingBody()
        {
            Assert.True(Close.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)), "premise: Tab from Close went nowhere");
            _host.Settle();
            TextBox body = Assert.IsType<TextBox>(Keyboard.FocusedElement);
            Assert.Equal("Preview content", AutomationProperties.GetName(body));
            Assert.StartsWith("Loading", Interactions.PopoverTitle, StringComparison.Ordinal);
            return body;
        }

        /// <summary>The palette opened over the popover and its Move To… row invoked, as a
        /// click on the row invokes it; waited until the sheet has its folders and the
        /// keys.</summary>
        public MoveToPickerViewModel InvokeMoveToFromThePalette()
        {
            CommandPaletteViewModel palette = _host.Lifecycle.Palette;
            palette.Open();
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => palette.IsOpen && Keyboard.FocusedElement is DependencyObject keys && !PopoverHost.IsAncestorOf(keys),
                    TimeSpan.FromSeconds(10)),
                $"premise: the palette did not take the keys (they are on {Bench.Describe(Keyboard.FocusedElement)})");
            palette.Query = "move to";
            PumpedDispatcher.PumpUntilDrained(palette.RankCompletion);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => palette.Rows.Any(row => row.Id == ChordTable.Ids.MoveTo), TimeSpan.FromSeconds(10)),
                "premise: the palette lists no Move To… row");
            palette.Invoke(palette.Rows.First(row => row.Id == ChordTable.Ids.MoveTo));
            PumpedDispatcher.PumpUntilDrained(_sidebar.MoveToCompletion);
            _host.Settle();
            MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(_sidebar.MoveToSheet);
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => picker.IsReady && !palette.IsOpen && ReferenceEquals(Keyboard.FocusedElement, _host.Shell.MoveToFilterTextBox),
                    TimeSpan.FromSeconds(30)),
                $"premise: Move To did not open with its folders and the keys (they are on {Bench.Describe(Keyboard.FocusedElement)})");
            _host.Settle();
            Assert.StartsWith("Loading", Interactions.PopoverTitle, StringComparison.Ordinal);
            return picker;
        }

        /// <summary>A resolved card always has its header to stop on, so this one's content is
        /// turned off as it arrives and offers none.</summary>
        public void TurnTheCardOffAsItArrives()
        {
            EditorEmbedPreviewView preview = Preview;
            void TurnTheCardOff(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
            {
                if (change.PropertyName == nameof(EditorInteractionCoordinator.HasPopoverEmbed)
                    && Interactions.HasPopoverEmbed
                    && preview.Content is UIElement content)
                {
                    content.IsEnabled = false;
                    Interactions.PropertyChanged -= TurnTheCardOff;
                }
            }

            Interactions.PropertyChanged += TurnTheCardOff;
        }

        /// <summary>The parked resolve let go, its outcome published, and what it queued
        /// run.</summary>
        public void Resolve()
        {
            _park.Release.Set();
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Interactions.LiveWorkersForTests == 0
                        && !Interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(20)),
                "the preview never resolved");
            _host.Settle();
        }

        /// <summary>Escape on the element that holds the keys, Preview then, unhandled,
        /// KeyDown; settled after.</summary>
        public void PressEscape()
        {
            UIElement target = Assert.IsAssignableFrom<UIElement>(Keyboard.FocusedElement);
            PresentationSource source = PresentationSource.FromVisual(target)!;
            var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(preview);
            if (!preview.Handled)
            {
                target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
            }

            _host.Settle();
        }

        public void Wait(int milliseconds)
        {
            _ = PumpedDispatcher.PumpUntil(() => false, TimeSpan.FromMilliseconds(milliseconds));
            _host.Settle();
        }
    }
}
