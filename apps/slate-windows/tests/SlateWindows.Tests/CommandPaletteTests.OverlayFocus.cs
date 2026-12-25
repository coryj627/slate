// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Xunit;

namespace SlateWindows.Tests;

/// <summary>#1690: an overlay disables the view under it, but only once the keys have left
/// that view. Disabled with the keys still inside, the focused control went unavailable, and
/// NVDA said "unavailable" before the overlay's field. Each overlay is named by the token of
/// its view model (QuickSwitcher, Search, Palette), which the focus manifest's per-trigger
/// rows of the view and the menu read (#1866, CD11).</summary>
public sealed partial class CommandPaletteTests
{
    [Theory]
    [InlineData("QuickSwitcher")]
    [InlineData("Search")]
    [InlineData("Palette")]
    public void TheWorkspaceIsDisabledOnlyAfterTheKeysLeaveIt(string overlay) => RunSta(() =>
    {
        using var host = new PaletteShellHost();
        _ = host.AttachDirtyWorkspace();
        host.Settle();
        FrameworkElement root = host.Shell.WorkspaceRoot;
        UIElement editor = ShownShell.Descendants(root).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        Assert.True(
            editor.Focus() && ReferenceEquals(editor, Keyboard.FocusedElement),
            $"keyboard premise: the editor could not take the keys (they are on {Keyboard.FocusedElement})");
        host.Settle();
        Assert.True(root.IsEnabled, "premise: the workspace is enabled with no overlay open");

        TextBox? field = null;
        IInputElement? atOnce = null;
        bool offAtOnce = true;
        KeysFirstRecorder.AssertTheKeysLeaveFirst("the workspace", root, () =>
        {
            field = OpenTheOverlay(host, overlay);
            atOnce = Keyboard.FocusedElement;
            offAtOnce = !root.IsEnabled;
            host.Settle();
        });

        // In the turn it opens, so no key, text or click already queued reaches the editor.
        Assert.True(ReferenceEquals(field, atOnce), $"in the turn the overlay opened, the keys were on {atOnce}");
        Assert.True(offAtOnce, "in the turn the overlay opened, the workspace was still on");
        host.AssertFocusIsOn(field!);
        Assert.False(root.IsEnabled, "the workspace stayed enabled under the open overlay");
    });

    /// <summary>Text the reader types once the field has the keys, before the dispatcher
    /// drains, stays as typed: no second, queued landing selects it for the next key to
    /// replace.</summary>
    [Theory]
    [InlineData("QuickSwitcher")]
    [InlineData("Search")]
    [InlineData("Palette")]
    public void TextTypedAfterTheLandingIsNotSelectedByASecondOne(string overlay) => RunSta(() =>
    {
        using var host = new PaletteShellHost();
        _ = host.AttachDirtyWorkspace();
        host.Settle();
        UIElement editor = ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        TakeTheKeys(editor);
        host.Settle();

        TextBox field = OpenTheOverlay(host, overlay);
        Assert.Same(field, Keyboard.FocusedElement);
        field.Text = "q";
        field.CaretIndex = 1;
        host.Settle();

        Assert.Equal("q", field.Text);
        Assert.Equal(0, field.SelectionLength);
        Assert.Equal(1, field.CaretIndex);
    });

    /// <summary>The palette's field takes the keys in the turn the palette opens, so what it
    /// is named and helped by then is what a reader hears first. Opened for Switch Theme,
    /// that's the choice's prompt and help, published after IsOpen; not the commands'
    /// "Search commands".</summary>
    [Fact]
    public void ThePaletteFieldSaysItsChoicesAsItTakesTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell();
        host.ShowWelcomeWithoutAWorkspace();
        host.Shell.Activate();
        host.Settle();
        TextBox field = host.Shell.CommandPaletteSearchTextBox;
        var heard = new List<string>();
        KeyboardFocusChangedEventHandler took = (_, _) => heard.Add(
            $"{System.Windows.Automation.AutomationProperties.GetName(field)} | {System.Windows.Automation.AutomationProperties.GetHelpText(field)}");
        field.GotKeyboardFocus += took;
        try
        {
            host.Lifecycle.SwitchThemeCommand.Execute(null);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => host.Lifecycle.Palette.Rows.Count == 3, TimeSpan.FromSeconds(10)),
                "the themes never published");
            host.Settle();
        }
        finally
        {
            field.GotKeyboardFocus -= took;
        }

        Assert.NotEmpty(heard);
        Assert.Equal($"Select a theme | {host.Lifecycle.Palette.SearchFieldHelp}", heard[0]);
    });

    /// <summary>#1690 as the field pass heard it: the keys on a canvas outline row, then
    /// Ctrl+Shift+P. The row's canvas goes off only once the palette's field has the keys,
    /// in the turn the palette opens.</summary>
    [Fact]
    public void ACanvasOutlineRowIsDisabledOnlyAfterThePaletteTakesTheKeys() => RunSta(() =>
    {
        using var delete = new PaletteCanvasDelete();
        IInputElement row = Keyboard.FocusedElement;
        Assert.Equal("beta", RowIdOf(row));
        FrameworkElement root = delete.Host.Shell.WorkspaceRoot;

        IInputElement? atOnce = null;
        KeysFirstRecorder.AssertTheKeysLeaveFirst("the canvas", root, () =>
        {
            delete.Host.Palette.Open();
            atOnce = Keyboard.FocusedElement;
            delete.Host.Settle();
        });

        Assert.Same(delete.Host.Shell.CommandPaletteSearchTextBox, atOnce);
        delete.Host.AssertFocusIsOn(delete.Host.Shell.CommandPaletteSearchTextBox);
        Assert.False(((UIElement)row).IsEnabled, "Beta's row stayed on under the palette");
    });

    /// <summary>The empty pane's action that opens an overlay, activated as a reader's
    /// activate command does, through its peer, goes off only once the overlay's field has
    /// taken the keys. Quick Open's action runs the switcher's own command, which goes off as
    /// Quick Open opens, after its field has the keys.</summary>
    [Theory]
    [InlineData("EmptyPaneQuickOpen")]
    [InlineData("EmptyPaneSearchVault")]
    public void ALauncherActionThatOpensAnOverlayIsDisabledOnlyAfterTheKeysLeaveIt(string id) => RunSta(() =>
    {
        using var host = new PaletteShellHost();
        _ = host.AttachEmptyWorkspace();
        host.Settle();
        Button action = LauncherAction(host, id);
        TakeTheKeys(action);
        host.Settle();
        bool quickOpen = id == "EmptyPaneQuickOpen";

        KeysFirstRecorder.AssertTheKeysLeaveFirst(id, action, () =>
        {
            var invoke = (System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(action)
                .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke);
            invoke.Invoke();
            host.Settle();
        });

        host.AssertTheOneOpenModalIs(quickOpen ? ModalSurface.QuickOpen : ModalSurface.SearchOverlay);
        host.AssertFocusIsOn(quickOpen ? host.Shell.QuickSwitcherSearchTextBox : host.Shell.SearchOverlaySearchTextBox);
        Assert.False(action.IsEnabled, $"{id} stayed on under the open overlay");
    });

    /// <summary>The menu is off under every modal surface. A chord pressed with the keys in
    /// the menu, on its bar or on an item of an open menu, opens an overlay over it: the menu
    /// stays on until the overlay's field takes the keys out of it.</summary>
    [Theory]
    [InlineData("QuickSwitcher", false)]
    [InlineData("Search", false)]
    [InlineData("Palette", false)]
    [InlineData("QuickSwitcher", true)]
    [InlineData("Search", true)]
    [InlineData("Palette", true)]
    public void TheMenuIsDisabledOnlyAfterTheKeysLeaveIt(string overlay, bool inAnOpenMenu) => RunSta(() =>
    {
        using var host = new PaletteShellHost();
        _ = host.AttachDirtyWorkspace();
        host.Settle();
        Menu menu = host.Shell.MainMenu;
        MenuItem top = menu.Items.OfType<MenuItem>().First();
        MenuItem item = top;
        if (inAnOpenMenu)
        {
            top.IsSubmenuOpen = true;
            host.Settle();
            item = top.Items.OfType<MenuItem>().FirstOrDefault(candidate => candidate.IsEnabled && candidate.IsVisible)
                ?? KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu("no item of the open menu is on screen");
        }

        KeysFirstRecorder.TakeTheMenuKeys(item);
        host.Settle();
        Assert.True(menu.IsEnabled, "premise: the menu is on with no overlay open");

        TextBox? field = null;
        // The menu itself is the root: an open menu's item lives in its popup and does not
        // go off with the menu, but the recorder counts the keys on it as inside the menu.
        KeysFirstRecorder.AssertTheKeysLeaveFirst("the menu", menu, () =>
        {
            field = OpenTheOverlay(host, overlay);
            host.Settle();
        });

        host.AssertFocusIsOn(field!);
        Assert.False(menu.IsEnabled, "the menu stayed on under the open overlay");
        Assert.False(top.IsSubmenuOpen, "the menu stayed open under the overlay");
    });

    /// <summary>The palette's field takes the keys in the turn the palette opens, from the
    /// editor and from the menu, so the view under it is off by the time any key, text or
    /// click already queued is delivered. This host is the real window.</summary>
    [Theory]
    [InlineData("editor")]
    [InlineData("menu")]
    public void ThePaletteTakesTheKeysInTheTurnItOpens(string under) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        var editor = ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        MenuItem top = host.Shell.MainMenu.Items.OfType<MenuItem>().First();
        UIElement holder = under == "editor" ? editor : top;
        host.Shell.Activate();
        host.Settle();
        if (under == "menu")
        {
            KeysFirstRecorder.TakeTheMenuKeys(holder);
        }
        else
        {
            TakeTheKeys(holder);
        }

        host.Settle();

        host.Lifecycle.Palette.Open();

        TextBox field = host.Shell.CommandPaletteSearchTextBox;
        Assert.True(
            ReferenceEquals(field, Keyboard.FocusedElement),
            $"in the turn the palette opened, the keys were on {Keyboard.FocusedElement}; the field was "
            + $"visible {field.IsVisible}, enabled {field.IsEnabled}, focusable {field.Focusable}, "
            + $"overlay {host.Shell.CommandPaletteOverlay.Visibility}");
        Assert.False(holder.IsEnabled, $"the {under} was still on in the turn the palette opened");
    });

    /// <summary>When the field can't take the keys in that turn, they're taken out of the
    /// view under the palette rather than left in it until the queued landing runs, so no
    /// key, text or composition reaches the note, or the menu, under the palette meanwhile.
    /// The view goes off with nothing in it holding the keys, so NVDA hears no
    /// "unavailable". The field refuses the keys here until the fact lets it.</summary>
    [Theory]
    [InlineData("editor")]
    [InlineData("menu")]
    public void ALateLandingTakesTheKeysOutOfTheViewUnderThePalette(string under) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        var editor = ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        MenuItem top = host.Shell.MainMenu.Items.OfType<MenuItem>().First();
        UIElement holder = under == "editor" ? editor : top;
        host.Shell.Activate();
        host.Settle();
        if (under == "menu")
        {
            KeysFirstRecorder.TakeTheMenuKeys(holder);
        }
        else
        {
            TakeTheKeys(holder);
        }

        host.Settle();
        TextBox field = host.Shell.CommandPaletteSearchTextBox;

        field.Focusable = false;
        KeysFirstRecorder.AssertTheKeysLeaveFirst($"the {under}", holder, () => host.Lifecycle.Palette.Open());

        Assert.False(KeysFirstRecorder.TheKeysAreIn(holder), $"the keys stayed on the {under} under the palette: {Keyboard.FocusedElement}");
        Assert.False(holder.IsEnabled, $"the {under} stayed on under the palette");

        field.Focusable = true;
        host.Settle();
        Assert.True(host.Lifecycle.Palette.IsOpen);
        Assert.Same(field, Keyboard.FocusedElement);
        Assert.False(host.Shell.CommandPaletteOverlay.Focusable, "the palette stayed a stop once its field took the keys");
    });

    /// <summary>Escape still closes the palette while its landing waits, and if the
    /// fallback fails too: the keys are on the palette itself, so WPF delivers it, through
    /// the input pipeline, to the window's route. With no element holding them it delivers
    /// no key.</summary>
    [Fact]
    public void EscapeBeforeALateLandingStillClosesThePalette() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        var editor = ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        host.Shell.Activate();
        host.Settle();
        TakeTheKeys(editor);
        host.Settle();

        FrameworkElement overlay = host.Shell.CommandPaletteOverlay;
        Assert.False(overlay.Focusable, "premise: the palette is a stop before it opens");
        host.Shell.CommandPaletteSearchTextBox.Focusable = false;
        host.Lifecycle.Palette.Open();
        host.Settle();
        Assert.True(host.Lifecycle.Palette.IsOpen);
        Assert.True(
            ReferenceEquals(overlay, Keyboard.FocusedElement),
            $"while the landing waits, the keys are on {Keyboard.FocusedElement?.ToString() ?? "nothing"}, not the palette");
        Assert.False(KeyboardNavigation.GetIsTabStop(overlay), "the palette holding the keys is a Tab stop");
        PressInTheShell(host, Key.Escape);
        host.Settle();

        Assert.False(host.Lifecycle.Palette.IsOpen, "Escape before the landing left the palette open");
        Assert.False(overlay.Focusable, "the palette stayed a stop once it let the keys go");
    });

    /// <summary>#1955 (7148412636.2): Esc with the keys on a results row closes the palette
    /// with the keys off that row first. The dismissal collapses the overlay in the same call,
    /// and a row still holding the keys goes off screen under them: its peer then reads as
    /// unavailable. The list keeps its rows until the palette opens again
    /// (<see cref="CommandPaletteResultsPresenter.ReplaceTheRowsTheCloseKept"/>). The
    /// keys-first witness of the palette's Escape from a row. The recorder's reading, a root
    /// that goes off with the keys inside, can't see this one: a row that goes off screen stays
    /// enabled, so the row's own IsVisible is read instead. The second row is a list of
    /// choices opened directly, as the menu's Switch Theme opens them (from the View menu or
    /// Settings): there Esc closes the palette, as it does from the commands, and does not go
    /// back. The keys go to the field, then to the editor, and the row is not deselected while
    /// it holds them.</summary>
    [Theory]
    [InlineData("the commands")]
    [InlineData("choices opened directly")]
    public void EscapeWithTheKeysOnARowTakesThemOffItBeforeItGoes(string rows) => RunSta(() =>
    {
        bool choices = rows == "choices opened directly";
        using var host = new ShownShell(("a.md", "# A\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        var editor = ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        host.Shell.Activate();
        host.Settle();
        TakeTheKeys(editor);
        host.Settle();
        CommandPaletteViewModel palette = host.Lifecycle.Palette;
        TextBox field = host.Shell.CommandPaletteSearchTextBox;
        if (choices)
        {
            // The menu's Switch Theme (the View menu or Settings) runs this command, which opens
            // the choices with no commands level behind them, so Esc closes the palette.
            host.Lifecycle.SwitchThemeCommand.Execute(null);
            Assert.True(PumpedDispatcher.PumpUntil(() => palette.IsChoosing && palette.Rows.Count == 3, TimeSpan.FromSeconds(10)), "the themes never published");
        }
        else
        {
            palette.Open();
            Assert.True(PumpedDispatcher.PumpUntil(() => !palette.IsRankPending, TimeSpan.FromSeconds(10)), "the palette's rows never published");
        }

        host.Settle();
        ListBox list = host.Shell.CommandPaletteResultsList;
        object selected = palette.SelectedRow ?? throw new InvalidOperationException("premise: the palette selected no row");
        var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(selected));
        TakeTheKeys(row);
        host.Settle();
        Assert.True(palette.IsOpen, "premise: the palette closed as its row took the keys");
        Assert.Equal(choices, palette.IsChoosing);

        var keysWent = new List<IInputElement?>();
        bool changedWithTheKeys = false;
        KeyboardFocusChangedEventHandler took = (_, e) => keysWent.Add(e.NewFocus);
        SelectionChangedEventHandler selection = (_, e) => changedWithTheKeys |=
            (e.RemovedItems.Contains(selected) || e.AddedItems.Contains(selected)) && KeysFirstRecorder.TheKeysAreIn(row);
        host.Shell.AddHandler(Keyboard.GotKeyboardFocusEvent, took, handledEventsToo: true);
        list.SelectionChanged += selection;
        var withTheKeys = new List<string>();
        bool wentOff = false;
        DependencyPropertyChangedEventHandler off = (_, e) =>
        {
            if (e.NewValue is false)
            {
                wentOff = true;
                if (KeysFirstRecorder.TheKeysAreIn(row))
                {
                    withTheKeys.Add($"went off screen (in the list {list.Items.Contains(row.DataContext)}, in the tree {System.Windows.Media.VisualTreeHelper.GetParent(row) is not null})");
                }
            }
        };
        row.IsVisibleChanged += off;
        IInputElement? afterTheKey;
        try
        {
            PressInTheShell(host, Key.Escape);
            afterTheKey = Keyboard.FocusedElement;
            host.Settle();
        }
        finally
        {
            row.IsVisibleChanged -= off;
            host.Shell.RemoveHandler(Keyboard.GotKeyboardFocusEvent, took);
            list.SelectionChanged -= selection;
        }

        string path = string.Join(" -> ", keysWent.Select(HolderName));
        Assert.False(changedWithTheKeys, $"{rows}: the row's selection changed while it held the keys: {path}");
        Assert.True(keysWent.Count >= 2 && ReferenceEquals(keysWent[0], field), $"{rows}: the keys did not go to the field first: {path}");
        Assert.True(ReferenceEquals(keysWent[^1], editor), $"{rows}: the keys did not end in the editor: {path}");
        Assert.False(palette.IsOpen, "Esc on a row left the palette open");
        Assert.True(wentOff, "premise: the row never went off screen as the palette closed");
        Assert.True(withTheKeys.Count == 0, $"the keys were on the row as it {string.Join("; ", withTheKeys)}");
        Assert.False(
            afterTheKey is ListBoxItem held && System.Windows.Media.VisualTreeHelper.GetParent(held) is null,
            "Esc left the keys on a row the dismissal took out of the list");
        Assert.True(ReferenceEquals(editor, Keyboard.FocusedElement), $"once the palette closed the keys were on {Keyboard.FocusedElement?.ToString() ?? "nothing"}, not back in the editor");
    });

    /// <summary>#1955, as NVDA heard it on 6c2957ef (the lead's run, 2026-12-24): with the
    /// keys on a results row, nothing changes that row's selection before the keys land where
    /// the key sends them. NVDA takes a focus event only for an element that still has the keys
    /// when it reads it, so it ignores the field's instant on the way out and still holds the
    /// row. WPF raises the row's SelectionItem events, ElementRemovedFromSelection among them,
    /// from the list's selection change, and NVDA answers a deselected row it holds by reading
    /// it: a row the dismissal took out of the list reads "unavailable". The destination is the
    /// editor for Esc that closes the palette and for Enter on a choice, and there the closed
    /// palette's list keeps the row, selected, with no selection change at all, so no order of
    /// NVDA's can put one before the landing. For Esc back from the choices it is the field,
    /// and the palette stays open. That case is a guard, not a red: the field keeps the keys
    /// there, so NVDA takes it before the row goes, and the open palette's rows must still
    /// change in the key's own turn, so what a closed palette's list keeps never spreads to an
    /// open one. The record is made in process, where
    /// WPF raises each event: the list's SelectionChanged is where ListBox hands its
    /// SelectionItem events to UI Automation, and a keyboard focus change is where WPF raises
    /// the focus event, the stand-in SearchFieldPublicationTests' KeptRowLanding uses. A UI
    /// Automation client hears focus and the other events on channels of their own, so the
    /// order it receives them in can't be the witness.</summary>
    [Theory]
    [InlineData("Esc closing the palette")]
    [InlineData("Enter on a choice")]
    [InlineData("Esc back from the choices, the guard")]
    public void TheRowWithTheKeysKeepsItsSelectionUntilTheKeysLand(string act) => RunSta(() =>
    {
        bool back = act == "Esc back from the choices, the guard";
        bool enter = act == "Enter on a choice";
        using var host = new ShownShell(("a.md", "# A\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        var editor = ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        host.Shell.Activate();
        host.Settle();
        TakeTheKeys(editor);
        host.Settle();
        CommandPaletteViewModel palette = host.Lifecycle.Palette;
        TextBox field = host.Shell.CommandPaletteSearchTextBox;
        if (enter)
        {
            host.Lifecycle.SwitchThemeCommand.Execute(null);
            Assert.True(PumpedDispatcher.PumpUntil(() => palette.Rows.Count == 3, TimeSpan.FromSeconds(10)), "the themes never published");
        }
        else
        {
            palette.Open();
            Assert.True(PumpedDispatcher.PumpUntil(() => !palette.IsRankPending, TimeSpan.FromSeconds(10)), "the palette's rows never published");
        }

        host.Settle();
        if (back)
        {
            palette.Select(Assert.Single(palette.Rows, candidate => candidate.Id == SwitchThemeId));
            Assert.Same(field, Keyboard.FocusedElement);
            PressInTheShell(host, Key.Enter);
            Assert.True(PumpedDispatcher.PumpUntil(() => palette.IsChoosing && palette.Rows.Count == 3, TimeSpan.FromSeconds(10)), "the themes never published");
            host.Settle();
        }

        ListBox list = host.Shell.CommandPaletteResultsList;
        object held = palette.SelectedRow ?? throw new InvalidOperationException("premise: the palette selected no row");
        var row = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(held));
        TakeTheKeys(row);
        host.Settle();
        Assert.True(palette.IsOpen, "premise: the palette closed as its row took the keys");
        Assert.Same(held, list.SelectedItem);
        UIElement destination = back ? field : editor;
        string where = back ? "the field" : "the editor";

        var heard = new List<(string Line, bool OfTheRow, bool Landed)>();
        SelectionChangedEventHandler selection = (_, e) =>
        {
            if (e.RemovedItems.Contains(held) || e.AddedItems.Contains(held))
            {
                heard.Add((e.RemovedItems.Contains(held) ? "the row deselected" : "the row selected", true, false));
            }
        };
        KeyboardFocusChangedEventHandler keys = (_, e) =>
            heard.Add(($"the keys on {HolderName(e.NewFocus)}", false, ReferenceEquals(e.NewFocus, destination)));
        list.SelectionChanged += selection;
        host.Shell.AddHandler(Keyboard.GotKeyboardFocusEvent, keys, handledEventsToo: true);
        int inTheTurn = 0;
        try
        {
            PressInTheShell(host, enter ? Key.Enter : Key.Escape);
            inTheTurn = heard.Count;
            host.Settle();
        }
        finally
        {
            list.SelectionChanged -= selection;
            host.Shell.RemoveHandler(Keyboard.GotKeyboardFocusEvent, keys);
        }

        string path = string.Join(" -> ", heard.Select(line => line.Line));
        int landed = heard.FindIndex(line => line.Landed);
        Assert.True(landed >= 0, $"{act}: the keys never reached {where}: {path}");
        Assert.True(
            !heard.Take(landed).Any(line => line.OfTheRow),
            $"{act}: the row with the keys lost its selection before the keys reached {where}, so NVDA, still on the row, reads it as it goes: {path}");
        Assert.True(ReferenceEquals(destination, Keyboard.FocusedElement), $"{act}: the keys end on {HolderName(Keyboard.FocusedElement)}, not on {where}");
        Assert.Equal(back, palette.IsOpen);
        if (back)
        {
            Assert.True(
                heard.Take(inTheTurn).Any(line => line.OfTheRow),
                $"{act}: the open palette left the row's deselection to a later operation, not the key's own turn: {path}");
        }
        else
        {
            Assert.True(
                !heard.Any(line => line.OfTheRow) && ReferenceEquals(held, list.SelectedItem),
                $"{act}: the closed palette's list let go of the row it held, and selects {(list.SelectedItem as CommandPaletteRowViewModel)?.Label ?? "nothing"}: {path}");
        }
    });

    /// <summary>#1955, as NVDA heard it on 6bb3a183 (the lead's run, 2026-12-24): Esc with the
    /// keys on a row of the choices a command opened goes back to the commands, and the field
    /// takes the keys from the row. What the field is named and helped by as it takes them is
    /// what a reader hears first, so it is the commands' "Search commands" and their help, not
    /// the prompt of the choices just left. It holds the query typed before Switch Theme, with
    /// the caret at its end, so the next letter goes after it. That the row keeps its selection
    /// until then is the theory's guard (TheRowWithTheKeysKeepsItsSelectionUntilTheKeysLand).</summary>
    [Fact]
    public void EscapeBackFromTheChoicesNamesTheFieldForTheCommandsAsItTakesTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        var editor = ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        host.Shell.Activate();
        host.Settle();
        TakeTheKeys(editor);
        host.Settle();
        CommandPaletteViewModel palette = host.Lifecycle.Palette;
        TextBox field = host.Shell.CommandPaletteSearchTextBox;
        palette.Open();
        Assert.True(PumpedDispatcher.PumpUntil(() => !palette.IsRankPending, TimeSpan.FromSeconds(10)), "the palette's rows never published");
        host.Settle();
        Assert.Same(field, Keyboard.FocusedElement);
        const string typed = "switch th";
        field.Text = typed;
        field.CaretIndex = typed.Length;
        Assert.True(PumpedDispatcher.PumpUntil(() => !palette.IsRankPending, TimeSpan.FromSeconds(10)), "the query's rows never published");
        host.Settle();
        Assert.Equal(typed, palette.Query);
        palette.Select(Assert.Single(palette.Rows, candidate => candidate.Id == SwitchThemeId));
        PressInTheShell(host, Key.Enter);
        Assert.True(PumpedDispatcher.PumpUntil(() => palette.IsChoosing && palette.Rows.Count == 3, TimeSpan.FromSeconds(10)), "the themes never published");
        host.Settle();
        Assert.Equal(string.Empty, field.Text);
        object held = palette.SelectedRow ?? throw new InvalidOperationException("premise: the themes selected no row");
        TakeTheKeys(Assert.IsType<ListBoxItem>(host.Shell.CommandPaletteResultsList.ItemContainerGenerator.ContainerFromItem(held)));
        host.Settle();
        Assert.True(palette.IsChoosing, "premise: the choices went as their row took the keys");

        var heard = new List<string>();
        KeyboardFocusChangedEventHandler took = (_, _) => heard.Add(
            $"{System.Windows.Automation.AutomationProperties.GetName(field)} | {System.Windows.Automation.AutomationProperties.GetHelpText(field)} | {field.Text} | {field.CaretIndex}");
        field.GotKeyboardFocus += took;
        try
        {
            PressInTheShell(host, Key.Escape);
            host.Settle();
        }
        finally
        {
            field.GotKeyboardFocus -= took;
        }

        Assert.True(palette.IsOpen && !palette.IsChoosing, "premise: Esc did not go back to the commands");
        Assert.Same(field, Keyboard.FocusedElement);
        Assert.NotEmpty(heard);
        Assert.Equal($"{CommandPaletteViewModel.CommandsFieldName} | {palette.SearchFieldHelp} | {typed} | {typed.Length}", heard[0]);
    });

    /// <summary>#1955, Codex round 4 on v2: Escape with the keys on a row, the close's
    /// restore, and a reopen queued at Input behind it, as Ctrl+Shift+P typed at once would
    /// be. The kept row lets go of its selection only once the reopened field has the keys,
    /// so whatever NVDA has made of the editor's brief hold, it has taken the field before it
    /// hears the row. The row does go then: the reopened list never keeps it.</summary>
    [Fact]
    public void AReopenQueuedBehindTheRestoreLetsTheKeptRowGoOnlyOnceTheFieldHasTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        var editor = ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        host.Shell.Activate();
        host.Settle();
        TakeTheKeys(editor);
        host.Settle();
        CommandPaletteViewModel palette = host.Lifecycle.Palette;
        TextBox field = host.Shell.CommandPaletteSearchTextBox;
        palette.Open();
        Assert.True(PumpedDispatcher.PumpUntil(() => !palette.IsRankPending, TimeSpan.FromSeconds(10)), "the palette's rows never published");
        host.Settle();
        ListBox list = host.Shell.CommandPaletteResultsList;
        object held = palette.SelectedRow ?? throw new InvalidOperationException("premise: the palette selected no row");
        TakeTheKeys(Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(held)));
        host.Settle();

        var heard = new List<(string Line, bool OfTheRow, IInputElement? Keys)>();
        SelectionChangedEventHandler selection = (_, e) =>
        {
            if (e.RemovedItems.Contains(held) || e.AddedItems.Contains(held))
            {
                heard.Add((e.RemovedItems.Contains(held) ? "the kept row deselected" : "the kept row selected", true, null));
            }
        };
        KeyboardFocusChangedEventHandler keys = (_, e) => heard.Add(($"the keys on {HolderName(e.NewFocus)}", false, e.NewFocus));
        list.SelectionChanged += selection;
        host.Shell.AddHandler(Keyboard.GotKeyboardFocusEvent, keys, handledEventsToo: true);
        try
        {
            PressInTheShell(host, Key.Escape);
            Assert.False(palette.IsOpen, "premise: Escape left the palette open");
            _ = host.Shell.Dispatcher.InvokeAsync(palette.Open, DispatcherPriority.Input);
            host.Settle();
        }
        finally
        {
            list.SelectionChanged -= selection;
            host.Shell.RemoveHandler(Keyboard.GotKeyboardFocusEvent, keys);
        }

        string path = string.Join(" -> ", heard.Select(line => line.Line));
        int restored = heard.FindIndex(line => ReferenceEquals(line.Keys, editor));
        Assert.True(restored >= 0, $"premise: the close's restore never reached the editor before the reopen: {path}");
        int reopened = heard.FindIndex(restored + 1, line => ReferenceEquals(line.Keys, field));
        Assert.True(reopened >= 0, $"the reopened palette's field never took the keys: {path}");
        Assert.True(
            !heard.Take(reopened).Any(line => line.OfTheRow),
            $"the kept row lost its selection before the reopened field had the keys, so NVDA, which may still hold the row, reads it: {path}");
        Assert.True(heard.Skip(reopened).Any(line => line.OfTheRow), $"the reopened list kept the row the close left: {path}");
        Assert.Same(field, Keyboard.FocusedElement);
        Assert.True(palette.IsOpen, "the reopen left the palette closed");
    });

    /// <summary>#1955: a closed palette's list keeps its rows, and the reopening shows none of
    /// them. In the opening's own turn, with the field holding the keys, the list holds the
    /// view model's rows and no row of the close; once the new rows publish, the list holds
    /// those, and Down moves among them. Green at 6c2957ef, where the close empties the list:
    /// it guards the rows this change keeps, and goes red if the reopening never replaces
    /// them.</summary>
    [Fact]
    public void TheReopenedListShowsAndMovesAmongOnlyTheNewRows() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        var editor = ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        host.Shell.Activate();
        host.Settle();
        TakeTheKeys(editor);
        host.Settle();
        CommandPaletteViewModel palette = host.Lifecycle.Palette;
        TextBox field = host.Shell.CommandPaletteSearchTextBox;
        ListBox list = host.Shell.CommandPaletteResultsList;
        palette.Open();
        Assert.True(PumpedDispatcher.PumpUntil(() => !palette.IsRankPending, TimeSpan.FromSeconds(10)), "the palette's rows never published");
        host.Settle();
        object[] before = [.. list.Items.Cast<object>()];
        Assert.True(before.Length > 1, $"premise: the palette shows {before.Length} rows");
        Assert.Same(field, Keyboard.FocusedElement);
        PressInTheShell(host, Key.Escape);
        host.Settle();
        Assert.False(palette.IsOpen, "premise: Escape left the palette open");
        bool OfTheClose(object? item) => item is not null && before.Any(old => ReferenceEquals(old, item));

        palette.Open();

        Assert.Same(field, Keyboard.FocusedElement);
        Assert.True(
            !list.Items.Cast<object>().Any(OfTheClose) && !OfTheClose(list.SelectedItem),
            $"in the opening's own turn the list still holds {list.Items.Cast<object>().Count(OfTheClose)} rows of the close");
        bool OfTheViewModel(object? item) => palette.Rows.Any(row => ReferenceEquals(row, item));
        Assert.True(
            list.Items.Cast<object>().All(OfTheViewModel),
            "in the opening's own turn the list holds rows the view model does not");
        Assert.True(PumpedDispatcher.PumpUntil(() => !palette.IsRankPending && palette.Rows.Count > 1, TimeSpan.FromSeconds(10)), "the reopened palette's rows never published");
        host.Settle();
        Assert.True(
            list.Items.Count == palette.Rows.Count && list.Items.Cast<object>().All(item => OfTheViewModel(item) && !OfTheClose(item)),
            $"the reopened list holds {list.Items.Count} rows, not the view model's {palette.Rows.Count} new ones");

        PressInTheShell(host, Key.Down);
        host.Settle();

        CommandPaletteRowViewModel moved = palette.SelectedRow ?? throw new InvalidOperationException("Down selected no row");
        Assert.True(OfTheViewModel(moved) && !OfTheClose(moved), "Down moved to a row that is not one of the new rows");
        Assert.Same(moved, list.SelectedItem);
    });

    /// <summary>A key pressed with the keys where they are, through the input manager, so the
    /// window's route and the focused element's both see it.</summary>
    private static void PressInTheShell(ShownShell host, Key key) =>
        InputManager.Current.ProcessInput(
            new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(host.Shell)!, Environment.TickCount, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            });

    /// <summary>What holds the keys, for a fact's message.</summary>
    private static string HolderName(IInputElement? element) => element switch
    {
        null => "nothing",
        ListBoxItem => "a results row",
        FrameworkElement { Name.Length: > 0 } named => named.Name,
        _ => element.GetType().Name,
    };

    private static Button LauncherAction(PaletteShellHost host, string id) => Assert.Single(
        ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<Button>(),
        button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == id && button.IsVisible);

    private static void TakeTheKeys(UIElement element) => Assert.True(
        element.Focus() && ReferenceEquals(element, Keyboard.FocusedElement),
        $"keyboard premise: {element} could not take the keys (they are on {Keyboard.FocusedElement})");

    /// <summary>The welcome view does the same under the palette, which opens over it for
    /// Switch Theme.</summary>
    [Fact]
    public void TheWelcomeViewIsDisabledOnlyAfterTheKeysLeaveIt() => RunSta(() =>
    {
        using var host = new ShownShell();
        host.ShowWelcomeWithoutAWorkspace();
        FrameworkElement root = host.Shell.WelcomeRoot;
        host.Shell.Activate();
        host.Settle();
        Assert.True(
            host.Shell.OpenVaultButton.Focus() && ReferenceEquals(host.Shell.OpenVaultButton, Keyboard.FocusedElement),
            $"keyboard premise: Open Vault could not take the keys (they are on {Keyboard.FocusedElement})");
        host.Settle();

        KeysFirstRecorder.AssertTheKeysLeaveFirst("the welcome view", root, () =>
        {
            host.Lifecycle.SwitchThemeCommand.Execute(null);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => host.Lifecycle.Palette.Rows.Count == 3, TimeSpan.FromSeconds(10)),
                "the themes never published");
            host.Settle();
        });

        Assert.Same(host.Shell.CommandPaletteSearchTextBox, Keyboard.FocusedElement);
        Assert.False(root.IsEnabled, "the welcome view stayed enabled under the open palette");
    });

    /// <summary>#1866 (CD11): the welcome view's Quick Open and Search triggers never fire.
    /// The welcome view shows only without a vault, and without one Quick Open has no
    /// switcher to open and Search refuses to open, so neither can turn the welcome view off
    /// under the keys. The focus manifest's never-fires exemption of those two rows cites
    /// this fact.</summary>
    [Fact]
    public void QuickOpenAndSearchStayShutOverTheWelcomeView() => RunSta(() =>
    {
        using var host = new ShownShell();
        host.ShowWelcomeWithoutAWorkspace();
        FrameworkElement root = host.Shell.WelcomeRoot;
        host.Shell.Activate();
        host.Settle();
        Assert.True(root.IsVisible, "premise: the welcome view shows");
        Assert.False(host.Lifecycle.IsVaultOpen, "premise: no vault is open");
        Assert.True(
            host.Shell.OpenVaultButton.Focus() && ReferenceEquals(host.Shell.OpenVaultButton, Keyboard.FocusedElement),
            $"keyboard premise: Open Vault could not take the keys (they are on {Keyboard.FocusedElement})");
        host.Settle();

        // Quick Open's chord is bound to the switcher's own command, and there is no
        // switcher without a vault.
        KeyBinding quickOpen = Assert.Single(
            host.Shell.InputBindings.OfType<KeyBinding>(),
            binding => binding.Key == Key.O && binding.Modifiers == ModifierKeys.Control);
        Assert.Null(host.Lifecycle.QuickSwitcher);
        Assert.Null(quickOpen.Command);
        host.Lifecycle.ToggleSearchCommand.Execute(null);
        host.Lifecycle.Search.Open();
        host.Settle();

        Assert.Null(host.Lifecycle.QuickSwitcher);
        Assert.False(host.Lifecycle.Search.IsOpen, "Search opened over the welcome view without a vault");
        Assert.False(host.Shell.QuickSwitcherOverlay.IsVisible, "Quick Open showed over the welcome view");
        Assert.False(host.Shell.SearchOverlay.IsVisible, "Search showed over the welcome view");
        Assert.True(root.IsEnabled, "the welcome view went off with no overlay open");
        Assert.Same(host.Shell.OpenVaultButton, Keyboard.FocusedElement);
    });

    private static TextBox OpenTheOverlay(PaletteShellHost host, string overlay)
    {
        switch (overlay)
        {
            case "QuickSwitcher":
                host.Lifecycle.QuickSwitcher!.Open();
                return host.Shell.QuickSwitcherSearchTextBox;
            case "Search":
                host.Lifecycle.Search.Open();
                return host.Shell.SearchOverlaySearchTextBox;
            default:
                host.Palette.Open();
                return host.Shell.CommandPaletteSearchTextBox;
        }
    }
}
