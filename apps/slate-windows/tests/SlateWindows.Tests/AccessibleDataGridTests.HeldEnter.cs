// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Grids;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2222): an Enter held down is one press for a grid, so one that reaches it
/// from elsewhere does nothing there until the key is let go. A held key repeats as WM_KEYDOWN
/// with the previous-key-state bit set (lParam bit 30), and <see cref="HeldKeys"/> posts those.
/// Where NVDA sent the press as a pair (a field), the first repeats reach the grid as pairs
/// with the bit clear, and <see cref="TimedKeys"/> sends those with their message times.
/// </summary>
public sealed partial class AccessibleDataGridTests
{
    /// <summary>The repeats of an Enter held down from elsewhere (the Queries row that opened the
    /// base) open no row, and the current row stays where it was: they are handled, so the
    /// grid's own Enter walks nothing either.</summary>
    [Fact]
    public void AHeldEnterActivatesNoRowAndKeepsTheCurrentRow() => RunSta(() =>
    {
        int activated = 0;
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: _ => activated++, rowKey: RowKey, rowAutomationName: Identity));
        host.FocusCell(0, 0);

        host.Repeat(Key.Enter, 3);
        HeldKeys.Up(host.Window, Key.Enter);

        Assert.True(activated == 0, $"a held Enter's three repeats activated {activated} rows");
        Assert.Same(People[0], host.Grid.Grid.CurrentCell.Item);
    });

    /// <summary>Ctrl held with Enter: the repeats run neither the modified activation nor the
    /// plain one. A new Ctrl+Enter first proves the thread's Ctrl reaches the grid.</summary>
    [Fact]
    public void AHeldCtrlEnterActivatesNoRow() => RunSta(() =>
    {
        int plain = 0;
        int modified = 0;
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: _ => plain++,
            rowActivatedModified: _ => modified++, rowKey: RowKey, rowAutomationName: Identity));
        host.FocusCell(0, 0);

        CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () =>
        {
            HeldKeys.Down(host.Window, Key.Enter, held: false);
            Assert.True(modified == 1 && plain == 0, $"premise: a new Ctrl+Enter ran {modified} modified and {plain} plain activations, not one modified");
            host.Repeat(Key.Enter, 3);
            HeldKeys.Up(host.Window, Key.Enter);
        });

        Assert.True(modified == 1 && plain == 0, $"a held Ctrl+Enter's three repeats ran {modified - 1} modified and {plain} plain activations");
        Assert.Same(People[0], host.Grid.Grid.CurrentCell.Item);
    });

    /// <summary>The repeats of a held Enter on an editable cell begin no edit, so none of them
    /// commits one either.</summary>
    [Fact]
    public void AHeldEnterOnAnEditableCellBeginsNoEdit() => RunSta(() =>
    {
        var edits = new EditRecord();
        using var host = new HeldEnterGrid(grid => BindEditable(grid, edits));
        host.FocusCell(0, 0);

        host.Repeat(Key.Enter, 3);
        HeldKeys.Up(host.Window, Key.Enter);

        Assert.False(host.Grid.IsEditSessionOpen, $"a held Enter's repeats left an edit open ({edits})");
        Assert.True(edits.Commits == 0 && edits.Cancels == 0, $"a held Enter's repeats began and ended edits: {edits}");
        Assert.IsType<DataGridCell>(Keyboard.FocusedElement);
    });

    /// <summary>A new press after the repeats activates the row once, as every press did
    /// before (green on both: only the press is counted).</summary>
    [Fact]
    public void ANewEnterAfterAHeldOneActivatesOnce() => RunSta(() =>
    {
        int activated = 0;
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: _ => activated++, rowKey: RowKey, rowAutomationName: Identity));
        host.FocusCell(1, 0);
        using var keys = new TimedKeys(host.Window);
        keys.RawRepeats(0, 2);
        keys.Up(50);
        int afterTheHold = activated;

        keys.Down(200);
        keys.Up(280);

        Assert.Equal(afterTheHold + 1, activated);
    });

    /// <summary>New presses keep their meaning on an editable grid: Enter or F2 on an editable
    /// cell begins the edit, and F2 on a cell that does not edit speaks the refusal (green on
    /// both).</summary>
    [Theory]
    [InlineData(Key.Enter, 0, "edits")]
    [InlineData(Key.F2, 0, "edits")]
    [InlineData(Key.F2, 1, "refuses")]
    public void ANewEnterOrF2KeepsItsEditMeaning(Key key, int column, string outcome) => RunSta(() =>
    {
        var edits = new EditRecord();
        using var host = new HeldEnterGrid(grid => BindEditable(grid, edits));
        host.FocusCell(0, column);

        HeldKeys.Down(host.Window, key, held: false);
        HeldKeys.Up(host.Window, key);

        if (outcome == "edits")
        {
            Assert.True(host.Grid.IsEditSessionOpen, $"a new {key} on an editable cell began no edit ({edits})");
            Assert.Equal(0, edits.Refusals);
        }
        else
        {
            Assert.False(host.Grid.IsEditSessionOpen, $"a new {key} on a cell that does not edit began an edit");
            Assert.Equal(1, edits.Refusals);
        }
    });

    /// <summary>#2233: F2 held on a cell that does not edit speaks the refusal once, for its
    /// press. Each repeat spoke it again, so a reader holding the key heard the same sentence
    /// over and over. The repeats are still handled, so none goes on to the grid's own
    /// F2.</summary>
    [Fact]
    public void AHeldF2OnACellThatDoesNotEditSpeaksTheRefusalOnce() => RunSta(() =>
    {
        var edits = new EditRecord();
        using var host = new HeldEnterGrid(grid => BindEditable(grid, edits));
        host.FocusCell(0, 1);

        HeldKeys.Hold(host.Window, Key.F2, repeats: 5);

        Assert.True(edits.Refusals == 1, $"F2 held for five repeats spoke the refusal {edits.Refusals} times");
        Assert.False(host.Grid.IsEditSessionOpen, "F2 held on a cell that does not edit began an edit");
        Assert.IsType<DataGridCell>(Keyboard.FocusedElement);
    });

    /// <summary>The repeats of an F2 held from elsewhere speak nothing: the press was not made
    /// on the cell.</summary>
    [Fact]
    public void AHeldF2FromElsewhereSpeaksNoRefusal() => RunSta(() =>
    {
        var edits = new EditRecord();
        using var host = new HeldEnterGrid(grid => BindEditable(grid, edits));
        host.FocusCell(0, 1);

        host.Repeat(Key.F2, 3);
        HeldKeys.Up(host.Window, Key.F2);

        Assert.True(edits.Refusals == 0, $"the three repeats of an F2 held from elsewhere spoke the refusal {edits.Refusals} times");
    });

    /// <summary>A new F2 after a held one speaks the refusal again, once (green on both: only
    /// the press is counted).</summary>
    [Fact]
    public void ANewF2AfterAHeldOneSpeaksTheRefusalAgain() => RunSta(() =>
    {
        var edits = new EditRecord();
        using var host = new HeldEnterGrid(grid => BindEditable(grid, edits));
        host.FocusCell(0, 1);
        HeldKeys.Hold(host.Window, Key.F2, repeats: 2);
        int afterTheHold = edits.Refusals;

        HeldKeys.Down(host.Window, Key.F2, held: false);
        HeldKeys.Up(host.Window, Key.F2);

        Assert.Equal(afterTheHold + 1, edits.Refusals);
    });

    /// <summary>An Enter held from the press that began an edit: the repeats commit nothing and
    /// begin nothing, and the session stays open on the editor. The next new press reaches the
    /// editor's own Enter and commits once, and its repeats, now on the cell, begin no other
    /// edit.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldEnterThatBeganAnEditCommitsNothingUntilANewPress(bool underNvda) => RunSta(() =>
    {
        var edits = new EditRecord();
        using var host = new HeldEnterGrid(grid => BindEditable(grid, edits));
        host.FocusCell(0, 0);
        using var keys = new TimedKeys(host.Window);
        keys.Down(0);
        host.WaitForTheCellEditor();

        if (underNvda)
        {
            keys.PairsAfterARawPress(516, 3);
        }
        else
        {
            keys.RawRepeats(500, 3);
            keys.Up(600);
        }

        Assert.True(edits.Commits == 0 && edits.Cancels == 0, $"a held Enter's repeats ended the edit it began: {edits}");
        Assert.True(host.Grid.IsEditSessionOpen, "a held Enter's repeats left no edit open");
        Assert.True(Keyboard.FocusedElement is TextBox editor && host.Grid.IsAncestorOf(editor), "the keys left the cell editor");

        keys.Down(3000);
        Assert.True(edits.Commits == 1 && !host.Grid.IsEditSessionOpen, $"a new Enter in the editor did not commit the edit once ({edits})");
        keys.RawRepeats(3500, 3);
        keys.Up(3600);

        Assert.True(edits.Commits == 1 && edits.Cancels == 0, $"the repeats of the Enter that committed went on editing: {edits}");
        Assert.False(host.Grid.IsEditSessionOpen, "the repeats of the Enter that committed began another edit");
    });

    /// <summary>An Enter held in a field that opened the grid, under NVDA: pairs until it leaves
    /// the key to the grid, then the keyboard's own repeats. None of them activates a row. NVDA
    /// kept the key-up, so Windows calls the reader's next press a repeat, and it activates
    /// once.</summary>
    [Fact]
    public void AHoldFromAFieldUnderNvdaActivatesNothingAndTheNextPressDoes() => RunSta(() =>
    {
        int activated = 0;
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: _ => activated++, rowKey: RowKey, rowAutomationName: Identity));
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.FocusCell(0, 0);

        keys.Pairs(516, 2);
        keys.Down(600);
        keys.RawRepeats(633, 4);
        Assert.True(activated == 0, $"the hold activated {activated} rows");

        keys.Down(3000, raw: true);
        keys.Up(3080);
        Assert.True(activated == 1, $"the next press activated {activated} rows, not one");
    });

    /// <summary>After such a hold the reader arrows to the row they want and presses Enter.
    /// Windows calls that press a repeat too, and it opens the row, once (red team H1). The arrow
    /// may come at once or later.</summary>
    [Theory]
    [InlineData(760, 900)]
    [InlineData(2000, 3000)]
    public void AfterAHoldFromAFieldUnderNvdaAnArrowThenEnterOpensThatRow(int arrow, int enter) => RunSta(() =>
    {
        var opened = new List<object>();
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: opened.Add, rowKey: RowKey, rowAutomationName: Identity));
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.FocusCell(0, 0);
        keys.Pairs(516, 2);
        keys.Down(600);
        keys.RawRepeats(633, 3);
        Assert.True(opened.Count == 0, $"premise: the hold opened {opened.Count} rows");

        keys.Down(arrow, Key.Down);
        keys.Up(arrow + 80, Key.Down);
        Assert.True(ReferenceEquals(People[1], host.Grid.Grid.CurrentCell.Item), "premise: the arrow did not move to the second row");
        keys.Down(enter, raw: true);
        keys.Up(enter + 80);

        Assert.Same(People[1], Assert.Single(opened));
    });

    /// <summary>An Enter that may be the first repeat of the one that opened the grid is held
    /// back. With no other Enter after it, it does what a press does: activates the row, or
    /// begins an edit, or commits the open one.</summary>
    [Theory]
    [InlineData("activates")]
    [InlineData("begins an edit")]
    [InlineData("commits an edit")]
    public void AnEnterHeldBackActsOnceWhenNoOtherFollows(string what) => RunSta(() =>
    {
        int activated = 0;
        var edits = new EditRecord();
        using var host = new HeldEnterGrid(grid =>
        {
            if (what == "activates")
            {
                grid.Bind(
                    Columns(), People, "3 rows.", "People",
                    rowActivated: _ => activated++, rowKey: RowKey, rowAutomationName: Identity);
            }
            else
            {
                BindEditable(grid, edits);
            }
        });
        using var keys = new TimedKeys(host.Window);
        if (what == "commits an edit")
        {
            host.FocusCell(0, 0);
            keys.Pair(0);
            host.WaitForTheCellEditor();
        }
        else
        {
            host.TakeTheKeysElsewhere();
            keys.Pair(0);
            host.FocusCell(0, 0);
        }

        bool editing = host.Grid.IsEditSessionOpen;
        keys.Pair(400);
        Assert.True(
            activated == 0 && edits.Commits == 0 && host.Grid.IsEditSessionOpen == editing,
            $"premise: the Enter in doubt was not held back ({activated} rows activated, {edits}, editing: {host.Grid.IsEditSessionOpen})");
        keys.NoOtherEnterCame();

        Assert.Equal(what == "activates" ? 1 : 0, activated);
        Assert.Equal(what == "commits an edit" ? 1 : 0, edits.Commits);
        Assert.Equal(what == "begins an edit", host.Grid.IsEditSessionOpen);
    });

    /// <summary>A hold from a field that ends after its first repeat, which the grid gets from the
    /// keyboard as a key-down alone: no row is opened, then or later (Codex round 2, and C-81's
    /// 19c). NVDA kept the finger's key-up, so Windows calls the reader's next press a repeat, and
    /// it opens its row.</summary>
    [Fact]
    public void AHoldFromAFieldWithOneRepeatOpensNoRow() => RunSta(() =>
    {
        int activated = 0;
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: _ => activated++, rowKey: RowKey, rowAutomationName: Identity));
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.FocusCell(0, 0);

        keys.Down(516);

        Assert.False(keys.HeldOneBack, "the hold's one repeat was held back, to open the row");
        Assert.Equal(0, activated);

        keys.Down(3000, raw: true);
        keys.Up(3080);
        Assert.True(activated == 1, $"the next press opened {activated} rows, not one");
    });

    /// <summary>A screen reader or dictation sets the cell's text while an Enter is held back in its
    /// edit: nothing is committed, and the edit stays open on the new text. The next Enter commits
    /// that.</summary>
    [Fact]
    public void AnEnterHeldBackCommitsNothingOnceTheTextChanges() => RunSta(() =>
    {
        var edits = new EditRecord();
        using var host = new HeldEnterGrid(grid => BindEditable(grid, edits));
        using var keys = new TimedKeys(host.Window);
        host.FocusCell(0, 0);
        keys.Pair(0);
        host.WaitForTheCellEditor();
        TextBox editor = Assert.IsAssignableFrom<TextBox>(Keyboard.FocusedElement);
        keys.Pair(400);

        Assert.IsAssignableFrom<IValueProvider>(
            UIElementAutomationPeer.CreatePeerForElement(editor).GetPattern(PatternInterface.Value)).SetValue("set later");
        Assert.True(editor.Text == "set later", "premise: UI Automation did not set the cell's text");
        keys.NoOtherEnterCame();

        Assert.True(edits.Commits == 0 && edits.Cancels == 0 && host.Grid.IsEditSessionOpen, $"the Enter ended the edit ({edits})");
        Assert.Equal("set later", editor.Text);

        keys.Pair(3000);

        Assert.True(edits.Commits == 1, $"the next Enter did not commit once ({edits})");
        Assert.Equal("set later", edits.Text);
        Assert.Same(People[0], edits.Row);
        Assert.Equal(0, edits.Column);
    });

    /// <summary>The keys leave before the wait ends: the row is not opened behind the reader's
    /// back.</summary>
    [Fact]
    public void AnEnterHeldBackActivatesNothingOnceTheKeysLeave() => RunSta(() =>
    {
        int activated = 0;
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: _ => activated++, rowKey: RowKey, rowAutomationName: Identity));
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.FocusCell(0, 0);
        keys.Pair(400);

        host.TakeTheKeysElsewhere();
        keys.NoOtherEnterCame();

        Assert.Equal(0, activated);
    });

    /// <summary>The reader's own Enter held on a row opens it once, when Shift goes down with it
    /// still held too.</summary>
    [Fact]
    public void AnEnterHeldOnARowOpensItOnceThroughShift() => RunSta(() =>
    {
        int activated = 0;
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: _ => activated++, rowKey: RowKey, rowAutomationName: Identity));
        using var keys = new TimedKeys(host.Window);
        host.FocusCell(0, 0);

        keys.Down(0);
        keys.RawRepeats(500, 2);
        keys.Down(540, Key.LeftShift);
        keys.RawRepeats(566, 3);

        Assert.Equal(1, activated);
    });

    /// <summary>After a hold that crossed into the grid, Ctrl+Enter comes with the bit set and runs
    /// the modified activation once (green on both).</summary>
    [Fact]
    public void ACtrlEnterAfterAHoldFromAFieldUnderNvdaActs() => RunSta(() =>
    {
        int plain = 0;
        int modified = 0;
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: _ => plain++,
            rowActivatedModified: _ => modified++, rowKey: RowKey, rowAutomationName: Identity));
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.FocusCell(0, 0);
        keys.Pairs(516, 2);
        keys.Down(600);
        keys.RawRepeats(633, 3);
        Assert.True(plain == 0 && modified == 0, $"premise: the hold ran {plain} plain and {modified} modified activations");

        CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () =>
        {
            keys.Down(2000, Key.LeftCtrl);
            keys.Down(2300, raw: true);
            keys.Up(2380);
        });

        Assert.True(modified == 1 && plain == 0, $"Ctrl+Enter ran {modified} modified and {plain} plain activations, not one modified");
    });

    /// <summary>Alt+Enter commits no edit, in doubt as pressed (green on both).</summary>
    [Fact]
    public void AnAltEnterInDoubtCommitsNoEdit() => RunSta(() =>
    {
        var edits = new EditRecord();
        using var host = new HeldEnterGrid(grid => BindEditable(grid, edits));
        using var keys = new TimedKeys(host.Window);
        host.FocusCell(0, 0);
        keys.Pair(0);
        host.WaitForTheCellEditor();

        keys.Down(300, Key.LeftAlt, alt: true);
        keys.Down(400, alt: true);

        Assert.False(keys.HeldOneBack, "Alt+Enter in the cell's editor was held back to commit");
        Assert.True(host.Grid.IsEditSessionOpen && edits.Commits == 0, $"Alt+Enter ended the edit ({edits})");
    });

    /// <summary>An Enter held back opens the row it was pressed on, not the one that is current by
    /// then: a screen reader can move the current row with no key and no press of the
    /// mouse.</summary>
    [Fact]
    public void AnEnterHeldBackOpensTheRowItWasPressedOn() => RunSta(() =>
    {
        var opened = new List<object>();
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: opened.Add, rowKey: RowKey, rowAutomationName: Identity));
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.FocusCell(0, 0);
        keys.Pair(400);

        host.FocusCell(1, 0);
        keys.NoOtherEnterCame();

        Assert.Same(People[0], Assert.Single(opened));
    });

    /// <summary>Escape in the wait of an Enter held back on a row: no row is opened, then or once
    /// the wait would have ended, and the keys stay on the cell. The held-back Enter acted ahead of
    /// every other key, Escape too, so the row opened.</summary>
    [Fact]
    public void EscapeInTheWaitActivatesNoRow() => RunSta(() =>
    {
        int activated = 0;
        using var host = new HeldEnterGrid(grid => grid.Bind(
            Columns(), People, "3 rows.", "People",
            rowActivated: _ => activated++, rowKey: RowKey, rowAutomationName: Identity));
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.FocusCell(0, 0);
        keys.Pair(400);
        Assert.True(activated == 0 && keys.HeldOneBack, $"premise: the Enter on the row was not held back ({activated} rows activated)");

        keys.Down(450, Key.Escape);
        keys.Up(530, Key.Escape);
        keys.NoOtherEnterCame();

        Assert.True(activated == 0, $"Escape in the wait of the Enter held back on the row activated {activated} rows");
        Assert.IsType<DataGridCell>(Keyboard.FocusedElement);
    });

    /// <summary>What an editable grid's surface was handed.</summary>
    private sealed class EditRecord
    {
        public int Commits { get; set; }

        public int Cancels { get; set; }

        public int Refusals { get; set; }

        /// <summary>What the last commit wrote, and where.</summary>
        public string? Text { get; private set; }

        public object? Row { get; private set; }

        public int Column { get; private set; } = -1;

        public void Commit(object row, int column, string text)
        {
            Commits++;
            (Row, Column, Text) = (row, column, text);
        }

        public override string ToString() => $"{Commits} commits, {Cancels} cancels, {Refusals} refusals";
    }

    /// <summary>The people grid with its first column editable and its second not, as a Base
    /// grid's surface binds editing.</summary>
    private static void BindEditable(AccessibleDataGrid grid, EditRecord edits)
    {
        grid.Bind(Columns(), People, "3 rows.", "People", rowKey: RowKey, rowAutomationName: Identity);
        grid.ConfigureEditing(
            editDraft: (row, column) => column == 0 ? ((Person)row).Name : null,
            editCommit: (row, column, text, _) => edits.Commit(row, column, text),
            editCancel: () => edits.Cancels++,
            editRefused: (_, _) => edits.Refusals++);
    }

    /// <summary>A grid in a shown window, for keys posted to the window. The window is off
    /// screen and activated, and each fact's first step puts the keys on a cell.</summary>
    private sealed class HeldEnterGrid : IDisposable
    {
        public HeldEnterGrid(Action<AccessibleDataGrid> bind)
        {
            Grid = new AccessibleDataGrid { Announce = _ => { } };
            bind(Grid);
            DockPanel.SetDock(Elsewhere, Dock.Top);
            var panel = new DockPanel();
            panel.Children.Add(Elsewhere);
            panel.Children.Add(Grid);
            Window = new Window
            {
                Content = panel,
                Width = 520,
                Height = 360,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                Left = -10_000,
                Top = -10_000,
                WindowStartupLocation = WindowStartupLocation.Manual,
            };
            // As the shell's window does: every key passes the held-key rule on its way.
            Window.PreviewKeyDown += (_, e) => HeldKey.Saw(e);
            Window.PreviewKeyUp += (_, e) => HeldKey.Saw(e);
            Window.Show();
            _ = Window.Activate();
            Settle(Grid);
        }

        public AccessibleDataGrid Grid { get; }

        public Window Window { get; }

        /// <summary>A field outside the grid, where the press that opened it may be
        /// made.</summary>
        public TextBox Elsewhere { get; } = new();

        public void TakeTheKeysElsewhere()
        {
            Assert.True(
                Elsewhere.Focus() && Elsewhere.IsKeyboardFocused,
                $"keyboard premise: the other field did not take the keys (they are on {Keyboard.FocusedElement})");
            Settle(Grid);
        }

        public void WaitForTheCellEditor() => Assert.True(
            PumpedDispatcher.PumpUntil(() => Keyboard.FocusedElement is TextBox box && Grid.IsAncestorOf(box)),
            "premise: the cell editor never took the keyboard");

        /// <summary>Puts the keys and the current cell on one cell.</summary>
        public void FocusCell(int row, int column)
        {
            Grid.Grid.UpdateLayout();
            var container = (DataGridRow)Grid.Grid.ItemContainerGenerator.ContainerFromIndex(row);
            DataGridCell cell = ShownShell.Descendants(container).OfType<DataGridCell>()
                .Single(candidate => ReferenceEquals(candidate.Column, Grid.Grid.Columns[column]));
            Assert.True(
                cell.Focus() && ReferenceEquals(cell, Keyboard.FocusedElement),
                $"keyboard premise: the cell at row {row}, column {column} could not take the keys (they are on {Keyboard.FocusedElement})");
            Settle(Grid);
            Assert.True(
                ReferenceEquals(Grid.Grid.CurrentCell.Item, People[row]) && Grid.CurrentColumnIndexForTests() == column,
                $"premise: the current cell is not row {row}, column {column}");
        }

        /// <summary>The key held down repeating, <paramref name="count"/> times, with no new
        /// press first: the press went to whatever opened the grid.</summary>
        public void Repeat(Key key, int count)
        {
            for (int index = 0; index < count; index++)
            {
                HeldKeys.Down(Window, key, held: true);
            }
        }

        public void Dispose() => Window.Close();
    }
}
