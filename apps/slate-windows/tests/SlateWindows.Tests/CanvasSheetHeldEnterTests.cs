// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Canvas;

namespace SlateWindows.Tests;

/// <summary>
/// #2233: an Enter held down is one press for the canvas's picker and prompt sheets too. The
/// window's Enter on either sheet picked or submitted on every key-down, so a repeat that reached
/// a sheet from elsewhere picked its highlighted card, or ungrouped a group, or wrote a note, and
/// the repeats of the Enter that picked Connect To's card submitted the label prompt it opened,
/// connecting with no label. The real window over a canvas, with the Files sidebar as the note
/// creator, as the lifecycle installs it, and the keys sent through <see cref="HeldKeys"/> and
/// <see cref="TimedKeys"/>. The same hold, when its press closes the marks list over a move or a
/// resize the reader has not committed, gives the keys back to the canvas, and its repeats
/// committed the change there.
/// </summary>
public sealed class CanvasSheetHeldEnterTests
{
    private const string ConnectTo = "Connect To";
    private const string PlaceBelow = "Place Below";
    private const string DeleteGroup = "Delete Group";
    private const string ConvertToNote = "Convert to Note";

    /// <summary>Add Note to Canvas, whose picker is the vault file picker in the card picker's
    /// sheet.</summary>
    private const string AddNote = "Add Note to Canvas";

    /// <summary>The note Convert to Note suggests for the first card.</summary>
    private const string ConvertedNote = "Core question.md";

    private const string TwoCards = """
        {
          "nodes": [
            {"id":"question","type":"text","text":"Core question","x":0,"y":0,"width":240,"height":140},
            {"id":"evidence","type":"text","text":"Evidence so far","x":260,"y":0,"width":220,"height":140}
          ],
          "edges": []
        }
        """;

    /// <summary>Two cards besides the first, so its picker has two rows, nearest first.</summary>
    private const string ThreeCards = """
        {
          "nodes": [
            {"id":"question","type":"text","text":"Core question","x":0,"y":0,"width":240,"height":140},
            {"id":"evidence","type":"text","text":"Evidence so far","x":260,"y":0,"width":220,"height":140},
            {"id":"aside","type":"text","text":"An aside","x":600,"y":0,"width":220,"height":140}
          ],
          "edges": []
        }
        """;

    private const string GroupBoard = """
        {
          "nodes": [
            {"id":"grp","type":"group","x":-40,"y":-40,"width":560,"height":220,"label":"Research"},
            {"id":"question","type":"text","text":"Core question","x":0,"y":0,"width":240,"height":140},
            {"id":"evidence","type":"text","text":"Evidence so far","x":260,"y":0,"width":220,"height":140}
          ],
          "edges": []
        }
        """;

    /// <summary>A repeat of an Enter pressed elsewhere picks nothing from a card picker: the sheet
    /// stays with its highlighted card, no prompt opens and the canvas is not written.</summary>
    [Theory]
    [InlineData(ConnectTo, false)]
    [InlineData(ConnectTo, true)]
    [InlineData(PlaceBelow, false)]
    [InlineData(PlaceBelow, true)]
    public void AHeldEnterFromElsewherePicksNothing(string purpose, bool underNvda) => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        object picker = bench.OpenThePicker(purpose);
        string onDisk = bench.OnDisk;

        using var keys = new TimedKeys(bench.Window);
        HoldFromElsewhere(keys, underNvda);
        bench.SettleTheCanvas();

        Assert.True(
            ReferenceEquals(picker, bench.Workspace.CanvasCardPickerSheet),
            $"a repeat of an Enter pressed elsewhere picked from the {purpose} picker");
        Assert.True(bench.Workspace.CanvasPromptSheet is null, $"a repeat of an Enter pressed elsewhere opened a prompt from the {purpose} picker");
        Assert.Equal(onDisk, bench.OnDisk);
    });

    /// <summary>A hold's repeats commit no canvas mode. The reader moves or resizes the first card,
    /// which writes nothing until the mode commits, opens the marks list over the mode, which keeps
    /// it, and holds Enter on a marked card. The press jumps to the card and closes the list, and
    /// the keys come back to the canvas. Its repeats, the keyboard's own or the pairs NVDA sends,
    /// reached the canvas's Enter and committed the change: the file was written. The mode stays
    /// up and the file as it was, and a new Enter then commits it.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AnEnterHeldOnTheMarksListCommitsNoModeOnTheCanvas(bool resize, bool underNvda) => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        bench.ChangeTheFirstCardInAMode(resize);
        string onDisk = bench.OnDisk;
        _ = bench.OpenTheMarksList("evidence");
        Assert.True(bench.Document.Modes.IsActive, "premise: the marks list ended the mode");
        using var keys = new TimedKeys(bench.Window);

        keys.Down(0);
        bench.TheKeysBackOnTheCanvas("the marks list");
        Assert.True(
            bench.Document.Selection.Selected == "evidence",
            $"premise: the press on the marks list did not jump to the marked card (the selection is on {bench.Document.Selection.Selected})");
        Assert.True(bench.ModeUncommitted, "premise: the jump to the marked card ended the mode");
        TheRestOfTheHold(keys, underNvda);
        bench.SettleTheCanvas();

        Assert.True(bench.ModeUncommitted, "a repeat of the Enter held on the marks list committed the mode on the canvas");
        Assert.Equal(onDisk, bench.OnDisk);

        keys.Down(2600);
        keys.Up(2680);
        bench.TheModeEnds("a new Enter on the canvas after the hold left the mode up");
        bench.TheFileChangesFrom(onDisk, "a new Enter on the canvas after the hold wrote nothing");
    });

    /// <summary>A new Enter in a mode commits it at once, as it did (green on both).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANewEnterInAModeCommitsIt(bool resize) => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        bench.ChangeTheFirstCardInAMode(resize);
        string onDisk = bench.OnDisk;
        using var keys = new TimedKeys(bench.Window);

        keys.Down(0);
        keys.Up(80);
        Assert.False(keys.HeldOneBack, "a new Enter on the canvas was held back");
        bench.TheModeEnds("a new Enter on the canvas left the mode up");
        bench.TheFileChangesFrom(onDisk, "a new Enter on the canvas wrote nothing");
    });

    /// <summary>Escape in a mode cancels it, as it did, and nothing is written (green on
    /// both).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EscapeInAModeStillCancelsIt(bool resize) => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        bench.ChangeTheFirstCardInAMode(resize);
        string onDisk = bench.OnDisk;
        using var keys = new TimedKeys(bench.Window);

        keys.Down(0, Key.Escape);
        keys.Up(80, Key.Escape);
        bench.TheModeEnds("Escape on the canvas left the mode up");
        Assert.Equal(onDisk, bench.OnDisk);
    });

    /// <summary>An Enter in a mode that may be the first repeat of one pressed in a field is held
    /// back, as on the canvas's sheets. With no other Enter after it, it commits the mode, once.
    /// The canvas's Enter committed at once, whatever the Enter was.</summary>
    [Fact]
    public void AnEnterInDoubtInAModeCommitsItOnceItProvesToBeAPress() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        bench.ChangeTheFirstCardInAMode(resize: false);
        string onDisk = bench.OnDisk;

        keys.Pair(400);
        Assert.True(keys.HeldOneBack, "the Enter in doubt on the canvas was not held back");
        Assert.True(bench.ModeUncommitted, "the Enter in doubt on the canvas committed the mode before it proved to be a press");
        keys.NoOtherEnterCame();

        bench.TheModeEnds("the Enter in doubt on the canvas left the mode up once it proved to be a press");
        bench.TheFileChangesFrom(onDisk, "the Enter in doubt on the canvas wrote nothing once it proved to be a press");
    });

    /// <summary>Escape in the wait of that Enter: the mode is cancelled, and nothing is committed,
    /// then or once the wait would have ended.</summary>
    [Fact]
    public void EscapeInTheWaitCancelsTheModeAndCommitsNothing() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        bench.ChangeTheFirstCardInAMode(resize: false);
        string onDisk = bench.OnDisk;
        keys.Pair(400);
        Assert.True(keys.HeldOneBack, "the Enter in doubt on the canvas was not held back");

        keys.Down(450, Key.Escape);
        keys.Up(530, Key.Escape);
        keys.NoOtherEnterCame();
        bench.SettleTheCanvas();

        Assert.False(bench.Document.Modes.IsActive, "Escape in the wait left the mode up");
        Assert.False(bench.Document.Modes.HasPendingCommitForTests, "the Enter held back before Escape committed the mode");
        Assert.Equal(onDisk, bench.OnDisk);
    });

    /// <summary>The press that picks Connect To's card opens its label prompt, with the keys in
    /// the label's field. The rest of the hold leaves that prompt up and connects nothing, so the
    /// reader can still type a label.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEnterHeldOnConnectToConnectsNothingWithoutALabel(bool underNvda) => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        _ = bench.OpenThePicker(ConnectTo);
        string onDisk = bench.OnDisk;
        using var keys = new TimedKeys(bench.Window);
        keys.Down(0);
        object label = bench.ThePromptWithTheKeys(inTheDraft: true);

        if (underNvda)
        {
            keys.PairsAfterARawPress(516, 3);
        }
        else
        {
            keys.RawRepeats(500, 3);
            keys.Up(600);
        }

        bench.SettleTheCanvas();
        Assert.True(
            ReferenceEquals(label, bench.Workspace.CanvasPromptSheet),
            "the Enter held on Connect To's pick submitted the label prompt it opened");
        Assert.Equal(onDisk, bench.OnDisk);
    });

    /// <summary>A repeat of an Enter pressed elsewhere submits no prompt: Delete Group's
    /// question, whose first choice is Ungroup, stays and the group with it; Convert to Note's
    /// stays and writes no note.</summary>
    [Theory]
    [InlineData(DeleteGroup, false)]
    [InlineData(DeleteGroup, true)]
    [InlineData(ConvertToNote, false)]
    [InlineData(ConvertToNote, true)]
    public void AHeldEnterFromElsewhereSubmitsNoPrompt(string prompt, bool underNvda) => RunSta(() =>
    {
        using var bench = new Bench(prompt == DeleteGroup ? GroupBoard : TwoCards);
        object sheet = bench.OpenThePrompt(prompt);
        string onDisk = bench.OnDisk;

        using var keys = new TimedKeys(bench.Window);
        HoldFromElsewhere(keys, underNvda);
        bench.SettleTheCanvas();

        Assert.True(
            ReferenceEquals(sheet, bench.Workspace.CanvasPromptSheet),
            $"a repeat of an Enter pressed elsewhere submitted {prompt}");
        Assert.Equal(onDisk, bench.OnDisk);
        Assert.False(bench.Exists(ConvertedNote), $"a repeat of an Enter pressed elsewhere wrote {ConvertedNote}");
    });

    /// <summary>A new press in a picker picks its highlighted card, as it did (green on
    /// both).</summary>
    [Fact]
    public void ANewEnterInAPickerPicks() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        _ = bench.OpenThePicker(PlaceBelow);
        string onDisk = bench.OnDisk;

        HeldKeys.Down(bench.Window, Key.Enter, held: false);
        HeldKeys.Up(bench.Window, Key.Enter);
        bench.SettleTheCanvas();

        Assert.Null(bench.Workspace.CanvasCardPickerSheet);
        Assert.NotEqual(onDisk, bench.OnDisk);
    });

    /// <summary>A new press in a prompt submits it, as it did: Delete Group's first choice
    /// ungroups (green on both).</summary>
    [Fact]
    public void ANewEnterInAPromptSubmitsIt() => RunSta(() =>
    {
        using var bench = new Bench(GroupBoard);
        _ = bench.OpenThePrompt(DeleteGroup);

        HeldKeys.Down(bench.Window, Key.Enter, held: false);
        HeldKeys.Up(bench.Window, Key.Enter);
        bench.SettleTheCanvas();

        Assert.Null(bench.Workspace.CanvasPromptSheet);
        Assert.DoesNotContain("\"grp\"", bench.OnDisk, StringComparison.Ordinal);
    });

    /// <summary>An Enter in a picker that may be the first repeat of one pressed in a field is held
    /// back. With no other Enter after it, it picks, once (green on both: unfenced, it picked at
    /// once).</summary>
    [Fact]
    public void AnEnterInDoubtInAPickerPicksOnceItProvesToBeAPress() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        _ = bench.OpenThePicker(PlaceBelow);
        string onDisk = bench.OnDisk;

        keys.Pair(400);
        if (keys.HeldOneBack)
        {
            keys.NoOtherEnterCame();
        }

        bench.SettleTheCanvas();
        Assert.Null(bench.Workspace.CanvasCardPickerSheet);
        Assert.NotEqual(onDisk, bench.OnDisk);
    });

    /// <summary>The picker closes while such an Enter is held back: it picks nothing, from it or
    /// from anything else.</summary>
    [Fact]
    public void AnEnterHeldBackPicksNothingOnceThePickerCloses() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        _ = bench.OpenThePicker(PlaceBelow);
        string onDisk = bench.OnDisk;
        keys.Pair(400);

        bench.Workspace.CloseCanvasCardPicker();
        bench.SettleTheCanvas();
        if (keys.HeldOneBack)
        {
            keys.NoOtherEnterCame();
        }

        bench.SettleTheCanvas();
        Assert.Equal(onDisk, bench.OnDisk);
    });

    /// <summary>A screen reader moves the picker's highlight to another card while such an Enter
    /// is held back. It sends no key, so the held-back act runs after it: it picks nothing, and
    /// the sheet stays with the card the reader moved to.</summary>
    [Fact]
    public void AnEnterHeldBackPicksNothingOnceTheHighlightMoves() => RunSta(() =>
    {
        using var bench = new Bench(ThreeCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        object picker = bench.OpenThePicker(PlaceBelow);
        string onDisk = bench.OnDisk;
        keys.Pair(400);

        bench.SelectByUiAutomation(bench.Shell.CanvasCardPickerRows, 1);
        if (keys.HeldOneBack)
        {
            keys.NoOtherEnterCame();
        }

        bench.SettleTheCanvas();
        Assert.True(
            ReferenceEquals(picker, bench.Workspace.CanvasCardPickerSheet),
            "the Enter held back picked after the highlight moved to another card");
        Assert.Equal(onDisk, bench.OnDisk);
    });

    /// <summary>The same for a prompt's choice: the reader's Enter held back on Delete Group's
    /// Cancel, and a screen reader then chooses Ungroup. Nothing is submitted, and the group
    /// stays.</summary>
    [Fact]
    public void AnEnterHeldBackSubmitsNothingOnceTheChoiceMoves() => RunSta(() =>
    {
        using var bench = new Bench(GroupBoard);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        object sheet = bench.OpenThePrompt(DeleteGroup);
        ListBox choices = bench.Shell.CanvasPromptChoicesList;
        bench.SelectByUiAutomation(choices, 1);
        Assert.True(choices.IsKeyboardFocusWithin, $"premise: the choices lost the keys to {Keyboard.FocusedElement}");
        string onDisk = bench.OnDisk;
        keys.Pair(400);

        bench.SelectByUiAutomation(choices, 0);
        if (keys.HeldOneBack)
        {
            keys.NoOtherEnterCame();
        }

        bench.SettleTheCanvas();
        Assert.True(
            ReferenceEquals(sheet, bench.Workspace.CanvasPromptSheet),
            "the Enter held back on Cancel submitted the prompt after the choice moved to Ungroup");
        Assert.Equal(onDisk, bench.OnDisk);
    });

    /// <summary>The reader's Enter held back on a marked card in the marks list, and an outside
    /// edit then changes that card's text and publishes. The list keeps the card chosen, under a
    /// name rebuilt from its new text. The reader has not moved, so the press still jumps to it,
    /// once.</summary>
    [Fact]
    public void AnEnterHeldBackStillJumpsOnceARepublishRenamesTheMark() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        CanvasMarksListPrompt marks = bench.OpenTheMarksList("evidence");
        string? named = marks.SelectedChoice?.Name;
        keys.Pair(400);
        Assert.True(keys.HeldOneBack, "premise: the Enter on the marks list was not held back");

        bench.ReloadFromDisk(TwoCards.Replace("Evidence so far", "Evidence gathered", StringComparison.Ordinal));
        Assert.True(ReferenceEquals(marks, bench.Workspace.CanvasPromptSheet), "premise: the republish closed the marks list");
        Assert.True(
            marks.SelectedChoice is { Value: "evidence" } chosen && chosen.Name != named,
            $"premise: the republish did not rename the chosen mark (it is {marks.SelectedChoice?.Value}, named {marks.SelectedChoice?.Name})");
        keys.NoOtherEnterCame();

        bench.SettleTheCanvas();
        Assert.True(bench.Workspace.CanvasPromptSheet is null, "the Enter held back jumped nowhere after a republish renamed the mark");
        Assert.Equal("evidence", bench.Document.Selection.Selected);
    });

    /// <summary>Escape in the wait of an Enter held back in Convert to Note's field: the prompt
    /// closes, and no note is written, then or once the wait would have ended. The held-back Enter
    /// acted ahead of every other key, Escape too, so it submitted the prompt that Escape was
    /// cancelling.</summary>
    [Fact]
    public void EscapeInTheWaitWritesNoNoteAndClosesThePrompt() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        _ = bench.OpenThePrompt(ConvertToNote);
        string onDisk = bench.OnDisk;
        keys.Pair(400);
        Assert.True(keys.HeldOneBack, "premise: the Enter in Convert to Note's field was not held back");

        keys.Down(450, Key.Escape);
        keys.Up(530, Key.Escape);
        keys.NoOtherEnterCame();
        bench.SettleTheCanvas();

        Assert.False(bench.Exists(ConvertedNote), $"Escape in the wait of the Enter held back in Convert to Note wrote {ConvertedNote}");
        Assert.Equal(onDisk, bench.OnDisk);
        Assert.True(bench.Workspace.CanvasPromptSheet is null, "Escape in the wait left Convert to Note open");
    });

    /// <summary>The same in a card picker: Escape in the wait closes Place Below's picker, and
    /// nothing is picked or placed.</summary>
    [Fact]
    public void EscapeInTheWaitPicksNothingAndClosesThePicker() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        _ = bench.OpenThePicker(PlaceBelow);
        string onDisk = bench.OnDisk;
        keys.Pair(400);
        Assert.True(keys.HeldOneBack, "premise: the Enter in the picker was not held back");

        keys.Down(450, Key.Escape);
        keys.Up(530, Key.Escape);
        keys.NoOtherEnterCame();
        bench.SettleTheCanvas();

        Assert.Equal(onDisk, bench.OnDisk);
        Assert.True(bench.Workspace.CanvasCardPickerSheet is null, "Escape in the wait left the Place Below picker open");
        Assert.True(bench.Workspace.CanvasPromptSheet is null, "Escape in the wait of the Enter held back in the picker opened a prompt");
    });

    /// <summary>The reader's Enter held back on a marked card in the marks list, and a screen
    /// reader then moves the keys by UI Automation, with no key, to Clear All Marks. The keys stay
    /// in the sheet, which holds the press, so the press was not dropped, and it jumped to the card
    /// after the reader had moved on. Nothing jumps, the list stays open, and the keys stay on
    /// Clear All Marks.</summary>
    [Fact]
    public void AnEnterHeldBackJumpsNowhereOnceTheKeysMoveToClearAllMarks() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        CanvasMarksListPrompt marks = bench.OpenTheMarksList("evidence");
        keys.Pair(400);
        Assert.True(keys.HeldOneBack, "premise: the Enter on the marks list was not held back");

        Button clear = bench.Shell.CanvasPromptClearMarksButton;
        UIElementAutomationPeer.CreatePeerForElement(clear).SetFocus();
        Assert.True(ReferenceEquals(clear, Keyboard.FocusedElement), $"premise: UI Automation did not move the keys to Clear All Marks (they are on {Keyboard.FocusedElement})");
        keys.NoOtherEnterCame();

        bench.SettleTheCanvas();
        Assert.True(
            ReferenceEquals(marks, bench.Workspace.CanvasPromptSheet),
            "the Enter held back on the marks list jumped after the keys moved to Clear All Marks");
        Assert.Equal("question", bench.Document.Selection.Selected);
        Assert.True(ReferenceEquals(clear, Keyboard.FocusedElement), $"the keys are on {Keyboard.FocusedElement}, not Clear All Marks");
    });

    /// <summary>The reader's Enter held back on a picker's highlighted row, and a screen reader then
    /// moves the keys by UI Automation, with no key, to the filter box. The keys stay in the sheet,
    /// which holds the press, so the press was not dropped, and with the same row highlighted it
    /// picked after the reader had gone back to the filter. Nothing is picked, the picker stays
    /// open, and the keys stay in the filter box: in Place Below's card picker and in Add Note to
    /// Canvas's vault file picker.</summary>
    [Theory]
    [InlineData(PlaceBelow)]
    [InlineData(AddNote)]
    public void AnEnterHeldBackOnARowPicksNothingOnceTheKeysMoveToTheFilterBox(string purpose) => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        object picker = bench.OpenThePicker(purpose);
        bench.MoveTheKeysByUiAutomation(bench.TheHighlightedRow());
        string onDisk = bench.OnDisk;
        keys.Pair(400);
        Assert.True(keys.HeldOneBack, $"premise: the Enter on the {purpose} picker's row was not held back");

        TextBox filter = bench.Shell.CanvasCardPickerFilterBox;
        bench.MoveTheKeysByUiAutomation(filter);
        keys.NoOtherEnterCame();

        bench.SettleTheCanvas();
        Assert.True(
            ReferenceEquals(picker, bench.Workspace.CanvasCardPickerSheet),
            $"the Enter held back on the {purpose} picker's row picked after the keys moved to the filter box");
        Assert.Equal(onDisk, bench.OnDisk);
        Assert.True(filter.IsKeyboardFocused, $"the keys are on {Keyboard.FocusedElement}, not the filter box");
    });

    /// <summary>The same the other way: the reader's Enter held back in a picker's filter box, and a
    /// screen reader then moves the keys by UI Automation to the highlighted row. Nothing is
    /// picked, the picker stays open, and the keys stay on the row.</summary>
    [Theory]
    [InlineData(PlaceBelow)]
    [InlineData(AddNote)]
    public void AnEnterHeldBackInTheFilterBoxPicksNothingOnceTheKeysMoveToARow(string purpose) => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilesFilter(keys);
        object picker = bench.OpenThePicker(purpose);
        string onDisk = bench.OnDisk;
        keys.Pair(400);
        Assert.True(keys.HeldOneBack, $"premise: the Enter in the {purpose} picker's filter box was not held back");

        ListBoxItem row = bench.TheHighlightedRow();
        bench.MoveTheKeysByUiAutomation(row);
        keys.NoOtherEnterCame();

        bench.SettleTheCanvas();
        Assert.True(
            ReferenceEquals(picker, bench.Workspace.CanvasCardPickerSheet),
            $"the Enter held back in the {purpose} picker's filter box picked after the keys moved to its row");
        Assert.Equal(onDisk, bench.OnDisk);
        Assert.True(row.IsKeyboardFocused, $"the keys are on {Keyboard.FocusedElement}, not the highlighted row");
    });

    /// <summary>The owner's call (2026-12-24): Enter on a button presses the button. A new Enter
    /// on Clear All Marks presses it once, as a click does: the marks are gone and the list
    /// closes. It jumps nowhere, so the selection stays on the first card. The window took every
    /// Enter in the sheet: it jumped to the marked card, and once its act asked whether the keys
    /// had left the control it was pressed in (HeldKey.KeysLeftTheControl), it did nothing at
    /// all, for a press made on the button was made in neither the field nor the list.</summary>
    [Fact]
    public void ANewEnterOnClearAllMarksClearsEveryMarkAndJumpsNowhere() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        _ = bench.OpenTheMarksList("evidence");
        Button clear = bench.TheKeysOnClearAllMarks();
        int presses = 0;
        clear.Click += (sender, args) => presses++;

        HeldKeys.Down(bench.Window, Key.Enter, held: false);
        HeldKeys.Up(bench.Window, Key.Enter);
        bench.SettleTheCanvas();

        Assert.True(presses == 1, $"the Enter on Clear All Marks pressed it {presses} times");
        Assert.Empty(bench.Document.AppliedPublication!.MarkedIntent);
        Assert.True(bench.Workspace.CanvasPromptSheet is null, "the marks list stayed open after the Enter on Clear All Marks");
        Assert.Equal("question", bench.Document.Selection.Selected);
    });

    /// <summary>The same Enter held down: its press clears the marks and closes the list, and its
    /// repeats press nothing more. They go to whatever has the keys once the list is
    /// closed.</summary>
    [Fact]
    public void AnEnterHeldOnClearAllMarksClearsTheMarksOnce() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        _ = bench.OpenTheMarksList("evidence");
        Button clear = bench.TheKeysOnClearAllMarks();
        int presses = 0;
        clear.Click += (sender, args) => presses++;
        using var keys = new TimedKeys(bench.Window);

        keys.Down(0);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => bench.Workspace.CanvasPromptSheet is null, TimeSpan.FromSeconds(10)),
            $"the press of the Enter held on Clear All Marks left the marks list open (Clear All Marks was pressed {presses} times)");
        keys.RawRepeats(500, 3);
        keys.Up(600);
        bench.SettleTheCanvas();

        Assert.True(presses == 1, $"the Enter held on Clear All Marks pressed it {presses} times");
        Assert.Empty(bench.Document.AppliedPublication!.MarkedIntent);
        Assert.True(bench.Workspace.CanvasCardEditorSheet is null, "a repeat of the Enter held on Clear All Marks opened a card editor");
        Assert.Equal("question", bench.Document.Selection.Selected);
    });

    /// <summary>A repeat of an Enter pressed elsewhere presses nothing on Clear All Marks: the
    /// marks and the list stay (green on both: the window took the Enter, and now the button's
    /// repeats are stopped as the window's were).</summary>
    [Fact]
    public void AHeldEnterFromElsewherePressesNothingOnClearAllMarks() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        CanvasMarksListPrompt marks = bench.OpenTheMarksList("evidence");
        Button clear = bench.TheKeysOnClearAllMarks();
        int presses = 0;
        clear.Click += (sender, args) => presses++;

        using var keys = new TimedKeys(bench.Window);
        HoldFromElsewhere(keys, underNvda: false);
        bench.SettleTheCanvas();

        Assert.True(presses == 0, $"a repeat of an Enter pressed elsewhere pressed Clear All Marks {presses} times");
        Assert.Contains("evidence", bench.Document.AppliedPublication!.MarkedIntent);
        Assert.True(ReferenceEquals(marks, bench.Workspace.CanvasPromptSheet), "a repeat of an Enter pressed elsewhere closed the marks list");
    });

    /// <summary>A new Enter on the marks list still jumps to the chosen card, and clears no mark
    /// (green on both).</summary>
    [Fact]
    public void ANewEnterOnTheMarksListStillJumps() => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        _ = bench.OpenTheMarksList("evidence");

        HeldKeys.Down(bench.Window, Key.Enter, held: false);
        HeldKeys.Up(bench.Window, Key.Enter);
        bench.SettleTheCanvas();

        Assert.True(bench.Workspace.CanvasPromptSheet is null, "the Enter on the marks list jumped nowhere");
        Assert.Equal("evidence", bench.Document.Selection.Selected);
        Assert.Contains("evidence", bench.Document.AppliedPublication!.MarkedIntent);
    });

    /// <summary>#2233: the same hold over a canvas mode. The reader moves or resizes the first card,
    /// opens the marks list over the mode, which keeps it, and holds Enter on Clear All Marks. The
    /// press clears the marks and closes the list, and the keys come back to the canvas with the
    /// change not committed. Its repeats commit nothing there: the mode stays up and the file as it
    /// was, and a new Enter then commits it. Red on the base: the window took the Enter on the
    /// button and did nothing, so the list stayed open.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AnEnterHeldOnClearAllMarksCommitsNoModeOnTheCanvas(bool resize, bool underNvda) => RunSta(() =>
    {
        using var bench = new Bench(TwoCards);
        bench.ChangeTheFirstCardInAMode(resize);
        string onDisk = bench.OnDisk;
        _ = bench.OpenTheMarksList("evidence");
        Assert.True(bench.Document.Modes.IsActive, "premise: the marks list ended the mode");
        _ = bench.TheKeysOnClearAllMarks();
        using var keys = new TimedKeys(bench.Window);

        keys.Down(0);
        bench.TheKeysBackOnTheCanvas("Clear All Marks");
        Assert.Empty(bench.Document.AppliedPublication!.MarkedIntent);
        Assert.True(bench.ModeUncommitted, "premise: clearing the marks ended the mode");
        TheRestOfTheHold(keys, underNvda);
        bench.SettleTheCanvas();

        Assert.True(bench.ModeUncommitted, "a repeat of the Enter held on Clear All Marks committed the mode on the canvas");
        Assert.Equal(onDisk, bench.OnDisk);

        keys.Down(2600);
        keys.Up(2680);
        bench.TheModeEnds("a new Enter on the canvas after the hold left the mode up");
        bench.TheFileChangesFrom(onDisk, "a new Enter on the canvas after the hold wrote nothing");
    });

    /// <summary>Two repeats of an Enter pressed elsewhere: the keyboard's own, or the pairs NVDA
    /// sends in their place while it still takes the keys to be in a text. Two, so that unfenced
    /// the second reaches the sheet the first opened.</summary>
    private static void HoldFromElsewhere(TimedKeys keys, bool underNvda)
    {
        if (underNvda)
        {
            keys.PairsAfterARawPress(0, 2);
        }
        else
        {
            keys.RawRepeats(0, 2);
            keys.Up(50);
        }
    }

    /// <summary>The rest of a hold whose press came at 0: the keyboard's own repeats from where the
    /// first falls, or the pairs NVDA sends in their place where it takes the keys to be in a text,
    /// after the key-up it sends as it takes the hold over.</summary>
    private static void TheRestOfTheHold(TimedKeys keys, bool underNvda)
    {
        if (underNvda)
        {
            keys.PairsAfterARawPress(516, 3);
        }
        else
        {
            keys.RawRepeats(500, 3);
            keys.Up(600);
        }
    }

    private static void RunSta(Action body)
    {
        Func<bool> priorOverlayProbe = CanvasSurfaceView.ShellOverlayIsOpen;
        try
        {
            StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "The held-Enter canvas sheet fact timed out.");
        }
        finally
        {
            CanvasSurfaceView.ShellOverlayIsOpen = priorOverlayProbe;
        }
    }

    /// <summary>The shipped window over a board, active, with the Files sidebar attached as the
    /// canvas's note creator and the board open and loaded.</summary>
    private sealed class Bench : IDisposable
    {
        private readonly ShownShell _host;
        private readonly ShownShellSidebar _files;

        public Bench(string board)
        {
            _host = new ShownShell(("board.canvas", board), ("a.md", "# A\n"));
            _files = new ShownShellSidebar(_host);
            Workspace.CanvasNoteCreator = _files.Sidebar;
            _ = _host.Shell.Activate();
            _host.Settle();
            Workspace.OpenPath("board.canvas");
            Document = Assert.IsType<CanvasDocumentViewModel>(
                Assert.IsType<WorkspaceTabViewModel>(Workspace.ActiveGroup.ActiveTab).Canvas);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Document.State == CanvasLoadState.Ready, TimeSpan.FromSeconds(30)),
                $"premise: the canvas never loaded ({Document.State})");
            _host.Settle();
        }

        public Window Window => _host.Shell;

        public MainWindow Shell => _host.Shell;

        public WorkspaceViewModel Workspace => _host.Workspace;

        public CanvasDocumentViewModel Document { get; }

        public string OnDisk => _host.Read("board.canvas");

        public bool Exists(string path) => File.Exists(Path.Combine(_host.Root, path));

        /// <summary>An Enter in the Files filter, which does nothing there, so that the next one may
        /// be its first repeat.</summary>
        public void PressEnterInTheFilesFilter(TimedKeys keys)
        {
            TextBox filter = _host.Shell.SidebarFilterTextBox;
            Assert.True(filter.Focus() && filter.IsKeyboardFocused, $"premise: the Files filter took no keys (they are on {Keyboard.FocusedElement})");
            _host.Settle();
            keys.Pair(0);
        }

        /// <summary>The first card's <paramref name="purpose"/> picker, open with the keys in its
        /// filter and the other card highlighted; for <see cref="AddNote"/>, the vault file picker,
        /// with the vault's first note highlighted.</summary>
        public object OpenThePicker(string purpose)
        {
            Document.SeatSelectionSilently("question");
            ICommand command = purpose switch
            {
                ConnectTo => Workspace.CanvasConnectToCommand,
                AddNote => Workspace.CanvasAddNoteCommand,
                _ => Workspace.CanvasPlaceBelowCommand,
            };
            command.Execute(null);
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Workspace.CanvasCardPickerSheet is not null && _host.Shell.CanvasCardPickerFilterBox.IsKeyboardFocused,
                    TimeSpan.FromSeconds(10)),
                $"premise: the {purpose} picker did not open with the keys in its filter (they are on {Keyboard.FocusedElement})");
            _host.Settle();
            return Workspace.CanvasCardPickerSheet!;
        }

        /// <summary>Delete Group's question on the group, with the keys on its first choice, or
        /// Convert to Note's on the first card, with the keys in its field.</summary>
        public object OpenThePrompt(string prompt)
        {
            Document.SeatSelectionSilently(prompt == DeleteGroup ? "grp" : "question");
            ICommand command = prompt == DeleteGroup ? Workspace.CanvasDeleteCommand : Workspace.CanvasConvertToNoteCommand;
            command.Execute(null);
            return ThePromptWithTheKeys(inTheDraft: prompt != DeleteGroup);
        }

        /// <summary>The open prompt, once its field or its choices hold the keys.</summary>
        public object ThePromptWithTheKeys(bool inTheDraft)
        {
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Workspace.CanvasPromptSheet is not null
                        && (inTheDraft ? _host.Shell.CanvasPromptDraftBox.IsKeyboardFocused : _host.Shell.CanvasPromptChoicesList.IsKeyboardFocusWithin),
                    TimeSpan.FromSeconds(10)),
                $"premise: the prompt did not open with the keys in its {(inTheDraft ? "field" : "choices")} (they are on {Keyboard.FocusedElement})");
            _host.Settle();
            return Workspace.CanvasPromptSheet!;
        }

        /// <summary>The marks list with <paramref name="marked"/> marked and chosen, the
        /// selection on the first card, and the keys on the list.</summary>
        public CanvasMarksListPrompt OpenTheMarksList(string marked)
        {
            Document.SeatSelectionSilently(marked);
            Document.ToggleMark();
            Document.SeatSelectionSilently("question");
            Document.OpenMarksList(Workspace.ActiveGroup.ActiveTab!);
            return Assert.IsType<CanvasMarksListPrompt>(ThePromptWithTheKeys(inTheDraft: false));
        }

        /// <summary>Clear All Marks on the open marks list, with the keys on it.</summary>
        public Button TheKeysOnClearAllMarks()
        {
            Button clear = _host.Shell.CanvasPromptClearMarksButton;
            Assert.True(
                clear.Focus() && ReferenceEquals(clear, Keyboard.FocusedElement),
                $"premise: Clear All Marks took no keys (they are on {Keyboard.FocusedElement})");
            _host.Settle();
            return clear;
        }

        /// <summary>The board rewritten on disk and reloaded, as an outside edit
        /// publishes.</summary>
        public void ReloadFromDisk(string board)
        {
            File.WriteAllText(Path.Combine(_host.Root, "board.canvas"), board);
            PumpedDispatcher.PumpUntilDrained(Document.ReloadAsync(), TimeSpan.FromSeconds(30));
            _host.Settle();
        }

        /// <summary>Row <paramref name="index"/> of <paramref name="list"/> selected through UI
        /// Automation, as a screen reader selects it: no key, and the keys stay where they
        /// are.</summary>
        public void SelectByUiAutomation(ListBox list, int index)
        {
            list.UpdateLayout();
            AutomationPeer row = UIElementAutomationPeer.CreatePeerForElement(list).GetChildren()[index];
            Assert.IsAssignableFrom<ISelectionItemProvider>(row.GetPattern(PatternInterface.SelectionItem)).Select();
            _host.Settle();
            Assert.True(list.SelectedIndex == index, $"premise: UI Automation did not select row {index} (row {list.SelectedIndex} is selected)");
        }

        /// <summary>The open picker's highlighted row.</summary>
        public ListBoxItem TheHighlightedRow()
        {
            ListBox rows = Shell.CanvasCardPickerRows;
            rows.UpdateLayout();
            return Assert.IsType<ListBoxItem>(rows.ItemContainerGenerator.ContainerFromItem(rows.SelectedItem));
        }

        /// <summary>The keys moved in the open picker to <paramref name="element"/> through UI
        /// Automation, as a screen reader moves them: no key, and the highlight stays where it
        /// is.</summary>
        public void MoveTheKeysByUiAutomation(UIElement element)
        {
            object? highlighted = Shell.CanvasCardPickerRows.SelectedItem;
            UIElementAutomationPeer.CreatePeerForElement(element).SetFocus();
            _host.Settle();
            Assert.True(element.IsKeyboardFocused, $"premise: UI Automation did not move the keys to {element} (they are on {Keyboard.FocusedElement})");
            Assert.True(
                ReferenceEquals(highlighted, Shell.CanvasCardPickerRows.SelectedItem),
                $"premise: moving the keys moved the highlight to {Shell.CanvasCardPickerRows.SelectedItem}");
        }

        /// <summary>The canvas's writes published, and what they posted run.</summary>
        public void SettleTheCanvas()
        {
            _host.Settle();
            PumpedDispatcher.PumpUntilDrained(Document.WhenPublishedAsync(), TimeSpan.FromSeconds(30));
            _host.Settle();
        }

        /// <summary>The visible canvas surface.</summary>
        public CanvasSurfaceView TheCanvas =>
            ShownShell.Descendants(_host.Shell).OfType<CanvasSurfaceView>().Single(view => view.IsVisible);

        /// <summary>The first card one grid step to the right in move mode, or one step wider in
        /// resize mode, with the keys on the canvas's projection. A mode writes nothing until it
        /// commits, so the file is as it was.</summary>
        public void ChangeTheFirstCardInAMode(bool resize)
        {
            string onDisk = OnDisk;
            Document.SeatSelectionSilently("question");
            CanvasSurfaceView canvas = TheCanvas;
            Assert.True(
                canvas.FocusProjection() && canvas.ProjectionHasFocus,
                $"premise: the canvas's projection took no keys (they are on {Keyboard.FocusedElement})");
            _host.Settle();
            Assert.True(
                resize ? Document.Navigator.EnterResizeMode() : Document.Navigator.EnterMoveMode(),
                $"premise: the {(resize ? "resize" : "move")} mode did not start");
            _ = Document.Navigator.ModeStep(1, 0, large: false);
            _host.Settle();
            Assert.True(
                Document.Modes.IsActive
                    && Document.Transient is { } held
                    && !held.Rects[held.Ids[0]].Equals(held.Originals[held.Ids[0]]),
                "premise: the first card did not change in the mode");
            Assert.Equal(onDisk, OnDisk);
        }

        /// <summary>The mode is up and no commit of it is under way. A commit that the funnel
        /// admitted keeps the mode up until its write lands, so the mode alone would not show
        /// it.</summary>
        public bool ModeUncommitted => Document.Modes.IsActive && !Document.Modes.HasPendingCommitForTests;

        /// <summary>The sheet closed by a press, and the keys back on the canvas's
        /// projection.</summary>
        public void TheKeysBackOnTheCanvas(string sheet)
        {
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Workspace.CanvasPromptSheet is null && TheCanvas.ProjectionHasFocus,
                    TimeSpan.FromSeconds(10)),
                $"the press on {sheet} did not close it with the keys back on the canvas's projection (the sheet is {(Workspace.CanvasPromptSheet is null ? "closed" : "open")}; the keys are on {Keyboard.FocusedElement})");
            _host.Settle();
        }

        /// <summary>The mode ended, and what it wrote published.</summary>
        public void TheModeEnds(string otherwise)
        {
            Assert.True(PumpedDispatcher.PumpUntil(() => !Document.Modes.IsActive, TimeSpan.FromSeconds(10)), otherwise);
            SettleTheCanvas();
        }

        /// <summary>The board on disk differs from <paramref name="before"/>.</summary>
        public void TheFileChangesFrom(string before, string otherwise) =>
            Assert.True(PumpedDispatcher.PumpUntil(() => OnDisk != before, TimeSpan.FromSeconds(10)), otherwise);

        public void Dispose()
        {
            _files.Dispose();
            _host.Dispose();
        }
    }
}
