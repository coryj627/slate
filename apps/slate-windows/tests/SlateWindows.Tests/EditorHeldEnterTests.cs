// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2222): an Enter held on the row that opened a note goes on into the note's
/// editor, and it typed new lines the reader did not ask for and did not hear. The editor types
/// a line only for an Enter pressed there, or held down since a press there, in the document it
/// still shows. A keyboard's own repeats carry the previous-key-state bit and come through
/// <see cref="HeldKeys"/>. NVDA sends its own pairs in their place, with the bit clear, and
/// those come through <see cref="TimedKeys"/> with the message times the rule reads.
/// </summary>
public sealed class EditorHeldEnterTests
{
    private const string Note = "one\ntwo\n";

    /// <summary>Repeats whose press the editor never had type nothing, with Shift held as
    /// without.</summary>
    [Theory]
    [InlineData(ModifierKeys.None)]
    [InlineData(ModifierKeys.Shift)]
    public void AnEnterHeldFromElsewhereTypesNothing(ModifierKeys modifiers) => RunSta(() =>
    {
        using var host = new EditorHost();

        CommandPaletteTests.ThreadModifiers.Hold(modifiers, () => host.Repeat(3));
        HeldKeys.Up(host.Window, Key.Enter);

        Assert.True(host.Editor.Text == Note, $"three repeats of an Enter pressed elsewhere typed {host.AddedLines} new lines");
    });

    /// <summary>An Enter pressed in the editor and held repeats new lines, as it did, with
    /// Shift held as without (green on both).</summary>
    [Theory]
    [InlineData(ModifierKeys.None)]
    [InlineData(ModifierKeys.Shift)]
    public void AnEnterPressedInTheEditorAndHeldRepeatsNewLines(ModifierKeys modifiers) => RunSta(() =>
    {
        using var host = new EditorHost();

        CommandPaletteTests.ThreadModifiers.Hold(modifiers, () =>
        {
            HeldKeys.Down(host.Window, Key.Enter, held: false);
            host.Repeat(3);
        });
        HeldKeys.Up(host.Window, Key.Enter);

        Assert.True(host.AddedLines == 4, $"an Enter pressed in the editor and held for three repeats typed {host.AddedLines} new lines, not 4");
    });

    /// <summary>After a hold from elsewhere is let go, a new press types and repeats as usual
    /// (green on both: only the lines after the hold are counted).</summary>
    [Fact]
    public void ANewEnterAfterAHoldFromElsewhereTypesAndRepeats() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        keys.RawRepeats(0, 2);
        keys.Up(50);
        int afterTheHold = host.AddedLines;

        keys.Down(120);
        keys.RawRepeats(620, 1);
        keys.Up(640);

        Assert.Equal(afterTheHold + 2, host.AddedLines);
    });

    /// <summary>The key-up ends the press. The next hold's press went to something else (the
    /// window's own key route takes keys ahead of the editor), so its repeats type
    /// nothing.</summary>
    [Fact]
    public void TheKeyUpEndsTheEditorsPress() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        keys.Down(0);
        keys.Up(80);
        Assert.True(host.AddedLines == 1, $"premise: one Enter typed {host.AddedLines} new lines");

        keys.RawRepeats(900, 2);
        keys.Up(950);

        Assert.True(host.AddedLines == 1, $"repeats after the key-up typed {host.AddedLines - 1} new lines");
    });

    /// <summary>The keys leaving end the press, so a hold that comes back to the editor types
    /// no more until a new press.</summary>
    [Fact]
    public void AHoldThatLeftTheEditorAndCameBackTypesNoMore() => RunSta(() =>
    {
        using var host = new EditorHost();
        HeldKeys.Down(host.Window, Key.Enter, held: false);
        Assert.True(host.AddedLines == 1, $"premise: one Enter typed {host.AddedLines} new lines");
        Assert.True(host.Elsewhere.Focus(), "premise: the other field took no keys");
        PumpedDispatcher.Drain();
        host.TakeTheKeys();

        host.Repeat(2);
        HeldKeys.Up(host.Window, Key.Enter);

        Assert.True(host.AddedLines == 1, $"a hold that left the editor and came back typed {host.AddedLines - 1} more new lines");
    });

    /// <summary>Another document ends the press. A tab opened in place (Ctrl+Enter on a link)
    /// shows its note in the same editor, and the keys never leave it.</summary>
    [Fact]
    public void AHoldTypesNothingIntoTheNextDocument() => RunSta(() =>
    {
        using var host = new EditorHost();
        HeldKeys.Down(host.Window, Key.Enter, held: false);
        Assert.True(host.AddedLines == 1, $"premise: one Enter typed {host.AddedLines} new lines");
        host.Editor.Document = new TextDocument("next\n");
        PumpedDispatcher.Drain();
        Assert.True(ReferenceEquals(host.Editor.TextArea, Keyboard.FocusedElement), "premise: the new document moved the keys");

        host.Repeat(2);
        HeldKeys.Up(host.Window, Key.Enter);

        Assert.True(host.Editor.Text == "next\n", $"an Enter held in the last document left the next one as {host.Editor.Text.ReplaceLineEndings("|")}");
    });

    /// <summary>The Enter that commits an IME's composition is a press made in the editor, and
    /// its repeats after the commit type new lines, as they did (green on both). The press is
    /// marked as the keyboard device marks one, and its KeyDown is taken, as a text service
    /// takes it, so it types no line itself.</summary>
    [Fact]
    public void AnEnterAnImeTookIsStillTheEditorsPress() => RunSta(() =>
    {
        using var host = new EditorHost();
        using (var ime = new ImeTakingEnter())
        {
            HeldKeys.Down(host.Window, Key.Enter, held: false);
            Assert.True(ime.Taken == 1 && host.AddedLines == 0, $"premise: the IME took {ime.Taken} Enters, and they typed {host.AddedLines} new lines");
        }

        host.Repeat(2);
        HeldKeys.Up(host.Window, Key.Enter);

        Assert.True(host.AddedLines == 2, $"two repeats of an Enter an IME took typed {host.AddedLines} new lines, not 2");
    });

    /// <summary>An Enter in doubt that an IME takes goes on to it. Nothing is held back, so no line
    /// comes after the composition it commits.</summary>
    [Fact]
    public void AnEnterInDoubtThatAnImeTakesIsNotHeldBack() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.TakeTheKeys();
        using var ime = new ImeTakingEnter();

        keys.Pair(400);

        Assert.False(keys.HeldOneBack, "an Enter the IME takes was held back to type a line");
        Assert.True(ime.Taken == 1, "the IME did not get its Enter");
        Assert.Equal(Note, host.Editor.Text);
    });

    /// <summary>Each hold NVDA was recorded sending, its press made in another field and the
    /// rest arriving in the editor: no line is typed.</summary>
    [Theory]
    [InlineData(nameof(RecordedHolds.FilesRow), RecordedHolds.FilesRow)]
    [InlineData(nameof(RecordedHolds.QuickOpenRow), RecordedHolds.QuickOpenRow)]
    [InlineData(nameof(RecordedHolds.QuickOpenField), RecordedHolds.QuickOpenField)]
    [InlineData(nameof(RecordedHolds.CanvasCardRow), RecordedHolds.CanvasCardRow)]
    public void ARecordedHoldFromElsewhereTypesNothing(string recording, string hold) => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();

        foreach ((bool down, int at, bool inTheText) in RecordedHolds.Steps(hold))
        {
            if (inTheText && !host.Editor.TextArea.IsKeyboardFocused)
            {
                host.TakeTheKeys();
            }

            if (down)
            {
                keys.Down(at);
            }
            else
            {
                keys.Up(at);
            }
        }

        Assert.True(host.Editor.Text == Note, $"the hold recorded as {recording} typed {host.AddedLines} new lines");
    });

    /// <summary>An Enter pressed in the editor and held types a line per repeat under NVDA too,
    /// where a hold is pairs with nothing before them (green on both).</summary>
    [Fact]
    public void AnEnterPressedInTheEditorAndHeldUnderNvdaRepeatsNewLines() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);

        keys.Pair(0);
        keys.Pairs(516, 5);

        Assert.True(host.AddedLines == 6, $"an Enter pressed in the editor and held for five of NVDA's pairs typed {host.AddedLines} new lines, not 6");
    });

    /// <summary>A real press soon after a hold from elsewhere is let go is typed once no other
    /// Enter follows it, and the next is typed at once.</summary>
    [Fact]
    public void ARealEnterSoonAfterAHoldFromElsewhereTypes() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        keys.PairsAfterARawPress(0, 3);
        Assert.True(host.AddedLines == 0, $"premise: the hold typed {host.AddedLines} new lines");

        keys.Pair(94 + 180);
        keys.NoOtherEnterCame();
        Assert.True(host.AddedLines == 1, $"a real Enter 180 ms after the hold typed {host.AddedLines} new lines");
        keys.Pair(94 + 700);
        Assert.True(host.AddedLines == 2, $"the next one brought them to {host.AddedLines}, not 2");
    });

    /// <summary>A hold crossed from a field into a control NVDA leaves to the keyboard, and NVDA
    /// kept the finger's key-up. The reader's next Enter in the note reaches it as a key-up and a
    /// pair, as a takeover of that hold would. It types its line at once, and held it goes on
    /// typing (red team H2).</summary>
    [Fact]
    public void AnEnterAfterAHoldThatCrossedIntoAnotherControlTypes() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        Assert.True(host.Row.Focus() && host.Row.IsKeyboardFocused, "premise: the other control took no keys");
        keys.Pair(516);
        keys.Down(563);
        keys.RawRepeats(596, 3);
        host.TakeTheKeys();

        keys.PairsAfterARawPress(3000, 1);
        Assert.True(host.AddedLines == 1, $"the Enter after the hold typed {host.AddedLines} new lines, not one");
        keys.Pairs(3516, 3);
        Assert.True(host.AddedLines == 4, $"held for three repeats more it typed {host.AddedLines} new lines, not 4");
    });

    /// <summary>A note that opens slowly: the hold's first repeats land on another control on the
    /// way there, and NVDA takes the hold over in the note 300 ms after the last of them. It
    /// types nothing, from a row or from a field.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHoldThatNvdaTakesOverLateOnASlowOpenTypesNothing(bool fromAField) => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        if (fromAField)
        {
            keys.Pair(0);
        }
        else
        {
            keys.Down(0);
        }

        Assert.True(host.Row.Focus() && host.Row.IsKeyboardFocused, "premise: the other control took no keys");
        keys.Down(516, raw: !fromAField);
        keys.RawRepeats(549, 2);
        host.TakeTheKeys();

        keys.PairsAfterARawPress(882, 4);

        Assert.True(host.AddedLines == 0, $"the hold typed {host.AddedLines} new lines");
    });

    /// <summary>A modifier pressed with Enter still held from elsewhere: the repeats still type
    /// nothing, while it is down and after (Codex round 1). With Alt they come as
    /// <see cref="Key.System"/>.</summary>
    [Theory]
    [InlineData(Key.LeftShift)]
    [InlineData(Key.RightShift)]
    [InlineData(Key.LeftCtrl)]
    [InlineData(Key.RightCtrl)]
    [InlineData(Key.LeftAlt)]
    [InlineData(Key.RightAlt)]
    [InlineData(Key.LWin)]
    [InlineData(Key.RWin)]
    [InlineData(Key.CapsLock)]
    public void AHoldFromElsewhereTypesNothingThroughAModifier(Key modifier) => RunSta(() =>
    {
        bool alt = modifier is Key.LeftAlt or Key.RightAlt;
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Down(0);
        host.TakeTheKeys();
        keys.RawRepeats(500, 2);

        keys.Down(540, modifier, alt: alt);
        keys.Down(566, raw: true, alt: alt);
        keys.Down(599, raw: true, alt: alt);
        keys.RawRepeats(632, 3);

        Assert.True(host.Editor.Text == Note, $"with {modifier} pressed, the hold typed {host.AddedLines} new lines");
    });

    /// <summary>The reader's own Enter, held in the note, types on when Shift goes down (green on
    /// both).</summary>
    [Fact]
    public void TheReadersOwnHoldTypesOnThroughShift() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        keys.Down(0);
        keys.RawRepeats(500, 2);

        keys.Down(540, Key.LeftShift);
        keys.RawRepeats(566, 3);

        Assert.True(host.AddedLines == 6, $"held for five repeats the Enter typed {host.AddedLines} new lines, not 6");
    });

    /// <summary>Shift pressed while a line is held back types nothing yet, since the Enter may
    /// still prove to be a repeat. If another follows, both are dropped. If none does, the line is
    /// typed.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHeldBackLineWaitsThroughShift(bool theHoldGoesOn) => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.PressEnterInAnotherFieldThenHere(keys);

        keys.Down(430, Key.LeftShift);
        Assert.True(host.AddedLines == 0, $"Shift let the Enter in doubt type {host.AddedLines} new lines");
        if (theHoldGoesOn)
        {
            keys.Down(447);
            keys.RawRepeats(480, 3);
        }
        else
        {
            keys.NoOtherEnterCame();
        }

        Assert.True(host.AddedLines == (theHoldGoesOn ? 0 : 1), $"after Shift the Enter in doubt came to {host.AddedLines} new lines");
    });

    /// <summary>With keys that repeat once a second, presses at that pace just after a field
    /// opened the note are typed, each at once (red team M3).</summary>
    [Fact]
    public void WithSlowKeysEveryEnterAfterAFieldTypesAtOnce() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window, delay: 1000, interval: 1000);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.TakeTheKeys();

        keys.Pair(900);
        keys.Pair(1900);

        Assert.False(keys.HeldOneBack, "an Enter was held back");
        Assert.True(host.AddedLines == 2, $"two Enters a second apart typed {host.AddedLines} new lines");
    });

    /// <summary>The line of an Enter in doubt is held back until no other Enter follows. It is
    /// then one edit, which one Undo takes back.</summary>
    [Fact]
    public void AHeldBackLineIsTypedAsOneEdit() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.PressEnterInAnotherFieldThenHere(keys);
        Assert.True(host.AddedLines == 0, "premise: the Enter in doubt was not held back");

        keys.NoOtherEnterCame();

        Assert.True(host.AddedLines == 1, $"the Enter held back typed {host.AddedLines} new lines");
        Assert.True(host.Editor.Undo() && host.Editor.Text == Note, "one Undo did not take the line back");
        Assert.False(host.Editor.CanUndo, "the line held back was more than one edit");
    });

    /// <summary>Another key first lets the line be typed, so the two keep their order: Backspace
    /// takes the new line away, not a letter.</summary>
    [Fact]
    public void AHeldBackLineIsTypedAheadOfTheNextKey() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.Editor.CaretOffset = 3;
        host.PressEnterInAnotherFieldThenHere(keys);
        var edits = new List<string>();
        host.Editor.Document.Changed += (_, e) =>
        {
            if (e.InsertionLength > 0 || e.RemovalLength > 0)
            {
                edits.Add($"+{e.InsertedText.Text.ReplaceLineEndings("|")}-{e.RemovedText.Text.ReplaceLineEndings("|")}");
            }
        };

        keys.Down(430, Key.Back);
        keys.Up(500, Key.Back);

        Assert.Equal(["+|-", "+-|"], edits);
        Assert.Equal(Note, host.Editor.Text);
    });

    /// <summary>Escape in the wait of a line held back: the line is typed first, as for any other
    /// key, and Escape then does what it does in the editor, which moves no keys (green on both: a
    /// line the reader typed is still typed when Escape comes; only a row's or a box's act is
    /// dropped).</summary>
    [Fact]
    public void AHeldBackLineIsTypedAheadOfEscape() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.PressEnterInAnotherFieldThenHere(keys);
        Assert.True(host.AddedLines == 0 && keys.HeldOneBack, "premise: the Enter in doubt was not held back");

        keys.Down(430, Key.Escape);
        keys.Up(500, Key.Escape);

        Assert.True(host.AddedLines == 1, $"Escape in the wait of a line held back left {host.AddedLines} new lines, not one");
        keys.NoOtherEnterCame();
        Assert.True(host.AddedLines == 1, $"the wait's end after Escape left {host.AddedLines} new lines, not one");
        Assert.True(ReferenceEquals(host.Editor.TextArea, Keyboard.FocusedElement), $"Escape moved the keys to {Keyboard.FocusedElement}");
    });

    /// <summary>The keys leaving, or a press of the mouse in the text, lets the line be typed at
    /// once.</summary>
    [Theory]
    [InlineData("the keys leave")]
    [InlineData("the mouse is pressed")]
    public void AHeldBackLineIsTypedWhen(string what) => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.PressEnterInAnotherFieldThenHere(keys);
        Assert.True(host.AddedLines == 0, "premise: the Enter in doubt was not held back");

        if (what == "the keys leave")
        {
            host.TakeTheKeysElsewhere();
        }
        else
        {
            host.Editor.TextArea.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = Mouse.PreviewMouseDownEvent,
            });
        }

        Assert.True(host.AddedLines == 1, $"when {what}, the Enter held back had typed {host.AddedLines} new lines, not one");
    });

    /// <summary>A hold from a field that ends after its first repeat types nothing, and nothing is
    /// held back to be typed later (Codex round 2).</summary>
    [Fact]
    public void AHoldFromAFieldWithOneRepeatTypesNothing() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.TakeTheKeys();

        keys.Pair(516);

        Assert.False(keys.HeldOneBack, "the hold's one repeat was held back, to be typed");
        Assert.True(host.Editor.Text == Note, $"the hold's one repeat typed {host.AddedLines} new lines");
    });

    /// <summary>A real Enter 300, 600 or 1,200 ms after a field's types its line (green on
    /// both).</summary>
    [Theory]
    [InlineData(300)]
    [InlineData(600)]
    [InlineData(1200)]
    public void ARealEnterAfterAFieldsTypesItsLine(int after) => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.TakeTheKeys();

        keys.Pair(after);
        if (keys.HeldOneBack)
        {
            keys.NoOtherEnterCame();
        }

        Assert.True(host.AddedLines == 1, $"an Enter {after} ms after a field's typed {host.AddedLines} new lines");
    });

    /// <summary>With a Windows key down the editor's Enter still types a line, since WPF names that
    /// key no modifier. In doubt, that line is held back like any other.</summary>
    [Theory]
    [InlineData(Key.LWin)]
    [InlineData(Key.RWin)]
    public void AnEnterInDoubtWithAWindowsKeyDownIsHeldBack(Key windows) => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.TakeTheKeysElsewhere();
        keys.Pair(0);
        host.TakeTheKeys();

        keys.Down(300, windows);
        keys.Pair(400);
        Assert.True(host.AddedLines == 0, $"the Enter in doubt typed {host.AddedLines} new lines at once");
        keys.NoOtherEnterCame();

        Assert.True(host.AddedLines == 1, $"the Enter held back typed {host.AddedLines} new lines");
    });

    /// <summary>A line held back, then Shift, then another key: the line comes first (green on
    /// both).</summary>
    [Fact]
    public void AHeldBackLineIsTypedAheadOfAKeyWithShift() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.Editor.CaretOffset = 3;
        host.PressEnterInAnotherFieldThenHere(keys);
        var edits = new List<string>();
        host.Editor.Document.Changed += (_, e) =>
        {
            if (e.InsertionLength > 0 || e.RemovalLength > 0)
            {
                edits.Add($"+{e.InsertedText.Text.ReplaceLineEndings("|")}-{e.RemovedText.Text.ReplaceLineEndings("|")}");
            }
        };

        keys.Down(430, Key.LeftShift);
        keys.Down(440, Key.Back);
        keys.Up(500, Key.Back);

        Assert.Equal(["+|-", "+-|"], edits);
    });

    /// <summary>A screen reader selects a later word while the line waits (Codex round 2). The
    /// word stays, still selected, and the line goes where the Enter was pressed. One Undo takes
    /// it back.</summary>
    [Fact]
    public void AHeldBackLineLeavesAWordSelectedMeanwhileAlone() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.Editor.CaretOffset = 3;
        host.PressEnterInAnotherFieldThenHere(keys);

        ITextProvider text = Assert.IsAssignableFrom<ITextProvider>(
            UIElementAutomationPeer.CreatePeerForElement(host.Editor).GetPattern(PatternInterface.Text));
        text.DocumentRange.FindText("two", backward: false, ignoreCase: false).Select();
        Assert.True(host.Editor.SelectedText == "two", $"premise: UI Automation selected \"{host.Editor.SelectedText.ReplaceLineEndings("|")}\"");
        keys.NoOtherEnterCame();

        Assert.Equal("one\n\ntwo\n", host.Editor.Text);
        Assert.Equal("two", host.Editor.SelectedText);
        Assert.True(host.Editor.Undo() && host.Editor.Text == Note, "one Undo did not take the line back");
    });

    /// <summary>The caret moves with no selection while the line waits. The line goes where the
    /// Enter was pressed, and the caret stays by the text it was moved to.</summary>
    [Fact]
    public void AHeldBackLineLeavesACaretMovedMeanwhileAlone() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.Editor.CaretOffset = 3;
        host.PressEnterInAnotherFieldThenHere(keys);

        host.Editor.CaretOffset = 6;
        keys.NoOtherEnterCame();

        Assert.Equal("one\n\ntwo\n", host.Editor.Text);
        Assert.Equal("o\n", host.Editor.Text[host.Editor.CaretOffset..]);
    });

    /// <summary>What was selected when the Enter was pressed is replaced, as an ordinary Enter
    /// replaces it, and not what is selected later.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldBackLineReplacesWhatWasSelectedAtThePress(bool theSelectionMoves) => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.Editor.Select(0, 3);
        host.PressEnterInAnotherFieldThenHere(keys);
        Assert.True(host.Editor.SelectedText == "one", "premise: the press found no selection");

        if (theSelectionMoves)
        {
            host.Editor.Select(4, 3);
        }

        keys.NoOtherEnterCame();

        Assert.Equal("\n\ntwo\n", host.Editor.Text);
        Assert.Equal(theSelectionMoves ? "two" : string.Empty, host.Editor.SelectedText);
        Assert.True(host.Editor.Undo() && host.Editor.Text == Note, "one Undo did not put the text back");
    });

    /// <summary>A line typed where the Enter was pressed is indented as an ordinary Enter's
    /// is.</summary>
    [Fact]
    public void AHeldBackLineIsIndentedWhereItWasPressed() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.Editor.Document.Text = "  one\ntwo\n";
        host.Editor.CaretOffset = 5;
        host.PressEnterInAnotherFieldThenHere(keys);

        host.Editor.Select(6, 3);
        keys.NoOtherEnterCame();

        Assert.Equal("  one\n  \ntwo\n", host.Editor.Text);
        Assert.Equal("two", host.Editor.SelectedText);
    });

    /// <summary>The text changes while the line waits, with no key, as dictation or another program
    /// changes it: where the Enter was pressed, ahead of it, or in place of what was selected
    /// (Codex round 3). The Enter is dropped and the new text stays as it was put in.</summary>
    [Theory]
    [InlineData(3, 0, 3, 0, "said", "onesaid\ntwo\n")]
    [InlineData(3, 0, 0, 0, "zero\n", "zero\none\ntwo\n")]
    [InlineData(0, 3, 0, 3, "new", "new\ntwo\n")]
    public void AHeldBackLineIsDroppedWhenTheTextChanges(int selected, int length, int at, int removed, string put, string expected) => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.Editor.Select(selected, length);
        host.PressEnterInAnotherFieldThenHere(keys);

        host.Editor.Document.Replace(at, removed, put);
        keys.NoOtherEnterCame();

        Assert.Equal(expected, host.Editor.Text);
    });

    /// <summary>An Enter held back over a rectangular selection does what one that acts at once does
    /// there. If the caret moves in the meantime it does nothing (Codex round 3).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldBackEnterOverARectangleActsAsOneAtOnceOrNotAtAll(bool theCaretMoves) => RunSta(() =>
    {
        const string Rows = "abcd\nefgh\nijkl";
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        SelectTheSecondColumnOfTwoRows();
        keys.Pair(0);
        string atOnce = host.Editor.Text;
        Assert.True(atOnce != Rows, "premise: an Enter over the rectangle changed nothing");
        SelectTheSecondColumnOfTwoRows();
        host.PressEnterInAnotherFieldThenHere(keys, from: 3000);
        Assert.True(host.Editor.Text == Rows, "premise: the Enter in doubt was not held back");
        Assert.True(host.Editor.TextArea.Selection is RectangleSelection, "premise: the rectangle is not selected");

        if (theCaretMoves)
        {
            host.Editor.CaretOffset = Rows.Length;
        }

        keys.NoOtherEnterCame();

        Assert.Equal(theCaretMoves ? Rows : atOnce, host.Editor.Text);

        void SelectTheSecondColumnOfTwoRows()
        {
            host.Editor.Document.Text = Rows;
            host.Editor.CaretOffset = 7;
            host.Editor.TextArea.Selection = new RectangleSelection(
                host.Editor.TextArea,
                new ICSharpCode.AvalonEdit.TextViewPosition(1, 2),
                new ICSharpCode.AvalonEdit.TextViewPosition(2, 3));
            PumpedDispatcher.Drain();
        }
    });

    /// <summary>Ctrl pressed with Enter held from a field: the hold's first repeat in the note is
    /// Ctrl+Enter, in doubt. It acts on the link or task at the caret only if no other follows, as a
    /// line would be typed, and not at once (the red team's L1). If the text changes in the
    /// meantime it acts on nothing.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ACtrlEnterInDoubtActsOnlyOnceItProvesToBeAPress(bool theHoldGoesOn, bool theTextChanges) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n\nPlain prose.\n"));
        using var files = new ShownShellSidebar(host);
        host.Workspace.OpenPath("a.md");
        host.Settle();
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        tab.EditorInteractions!.RefreshMathRangesForTests();
        tab.EditorInteractions.RefreshArtifactCacheForTests();
        host.Shell.Activate();
        host.Settle();
        using var keys = new TimedKeys(host.Shell);
        TextBox filter = host.Shell.SidebarFilterTextBox;
        Assert.True(filter.Focus() && filter.IsKeyboardFocused, $"premise: the Files filter took no keys (they are on {Keyboard.FocusedElement})");
        host.Settle();
        keys.Pair(0);
        Assert.True(host.Land(ShellRegionKind.Editor), "premise: the editor did not take the keys");
        host.Settle();
        tab.EditorCaretOffset = tab.Text.IndexOf("prose", StringComparison.Ordinal);
        host.Settle();
        int before = Answers(host);

        CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () =>
        {
            keys.Down(200, Key.LeftCtrl);
            keys.Down(516);
            Assert.True(Answers(host) == before, "a Ctrl+Enter in doubt acted at once");
            if (theHoldGoesOn)
            {
                keys.RawRepeats(549, 2);
            }
            else
            {
                keys.Up(600);
            }
        });
        if (theTextChanges)
        {
            ShownShell.Descendants(host.Shell).OfType<SlateTextEditor>().Single(view => view.IsKeyboardFocusWithin)
                .Document.Insert(0, "said ");
        }

        if (!theHoldGoesOn)
        {
            keys.NoOtherEnterCame();
        }

        Assert.Equal(theHoldGoesOn || theTextChanges ? 0 : 1, Answers(host) - before);
    });

    /// <summary>A line held back for one document is not typed into the next.</summary>
    [Fact]
    public void AHeldBackLineIsNotTypedIntoTheNextDocument() => RunSta(() =>
    {
        using var host = new EditorHost();
        using var keys = new TimedKeys(host.Window);
        host.PressEnterInAnotherFieldThenHere(keys);

        host.Editor.Document = new TextDocument("next\n");
        PumpedDispatcher.Drain();
        keys.NoOtherEnterCame();

        Assert.Equal("next\n", host.Editor.Text);
    });

    /// <summary>Ctrl+Enter acts on the link or task at the caret, so its repeats from elsewhere
    /// act on nothing and say nothing. Over plain text each act answers with a sentence, which
    /// is what this counts. One pressed in the editor and held acts on every repeat, as it
    /// did.</summary>
    [Fact]
    public void ACtrlEnterHeldFromElsewhereActsOnNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n\nPlain prose.\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        tab.EditorInteractions!.RefreshMathRangesForTests();
        tab.EditorInteractions.RefreshArtifactCacheForTests();
        host.Shell.Activate();
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Editor), "premise: the editor did not take the keys");
        tab.EditorCaretOffset = tab.Text.IndexOf("prose", StringComparison.Ordinal);
        host.Settle();
        int before = Answers(host);
        int fromElsewhere = 0;
        int fromHere = 0;

        using var keys = new TimedKeys(host.Shell);
        CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () =>
        {
            keys.RawRepeats(0, 3);
            keys.Up(80);
            fromElsewhere = Answers(host) - before;
            keys.Down(200);
            keys.RawRepeats(700, 1);
            keys.Up(720);
            fromHere = Answers(host) - before - fromElsewhere;
        });

        Assert.True(fromElsewhere == 0, $"three repeats of a Ctrl+Enter pressed elsewhere acted {fromElsewhere} times in the editor");
        Assert.True(fromHere == 2, $"a Ctrl+Enter pressed in the editor and held for one repeat acted {fromHere} times, not twice");
    });

    /// <summary>The whole route from the Files tree: Enter pressed on a note's row and held, by
    /// the keyboard's own repeats and by the pairs NVDA sends in their place. The press opens
    /// the note and lands the keys in it. The rest leaves its text as it was and its tab with
    /// nothing unsaved.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEnterHeldOnAFilesRowLeavesTheOpenedNoteAsItWas(bool underNvda) => RunSta(() =>
    {
        using var host = new ShownShell(("alpha.md", "# Alpha\n"), ("beta.md", "# Beta\n"));
        using var files = new ShownShellSidebar(host);
        host.Workspace.OpenPath("alpha.md");
        host.Settle();
        files.Sidebar.SelectedNode = Flatten(files.Sidebar.RootNodes).Single(node => node.Path == "beta.md");
        host.Settle();
        host.Shell.Activate();
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Files), "premise: the Files tree took no keys");
        host.Settle();
        Assert.True(
            Keyboard.FocusedElement is TreeViewItem { DataContext: FileTreeNodeViewModel { Path: "beta.md" } },
            $"premise: the keys are not on beta.md's row (they are on {Keyboard.FocusedElement})");
        // The lifecycle's own relay (VaultLifecycleViewModel.FileSidebar_OpenTargetRequested),
        // from here, so that the Enter is what opens the note.
        files.Sidebar.OpenTargetRequested += (_, request) =>
            host.Workspace.OpenPath(request.Path, request.Target, fromSelection: !request.FocusEditor);
        using var keys = new TimedKeys(host.Shell);

        keys.Down(0);
        WorkspaceTabViewModel opened = TheOpenedNote(host, "beta.md");
        if (underNvda)
        {
            keys.PairsAfterARawPress(516, 5);
        }
        else
        {
            keys.RawRepeats(500, 5);
            keys.Up(650);
        }

        AssertAsItWas(host, opened, "# Beta\n", "an Enter held on its Files row");
    });

    /// <summary>The whole route from Quick Open's field, where NVDA sends the press as a pair
    /// too, so nothing marks the first repeat: it is held back, and dropped when the next one
    /// follows.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEnterHeldInQuickOpenLeavesTheOpenedNoteAsItWas(bool underNvda) => RunSta(() =>
    {
        using var host = new ShownShell(("alpha.md", "# Alpha\n"), ("beta.md", "# Beta\n"));
        using var files = new ShownShellSidebar(host);
        using var quickOpen = new AttachedQuickOpen(host);
        using var keys = new TimedKeys(host.Shell);
        TakeTheKeysToQuickOpensFieldOnBeta(host, quickOpen);

        keys.Down(0);
        if (underNvda)
        {
            keys.Up(0);
        }

        WorkspaceTabViewModel opened = TheOpenedNote(host, "beta.md");
        if (underNvda)
        {
            keys.Pairs(516, 5);
        }
        else
        {
            keys.RawRepeats(500, 5);
            keys.Up(650);
        }

        AssertAsItWas(host, opened, "# Beta\n", "an Enter held in Quick Open's field");
    });

    /// <summary>A real double press of Enter 120 ms apart, just after Quick Open's field opened
    /// the note: both lines are typed, the first when the second shows it was no hold. The tab
    /// counts them as any edit.</summary>
    [Fact]
    public void ADoubleEnterJustAfterQuickOpenTypesBothLines() => RunSta(() =>
    {
        using var host = new ShownShell(("alpha.md", "# Alpha\n"), ("beta.md", "# Beta\n"));
        using var files = new ShownShellSidebar(host);
        using var quickOpen = new AttachedQuickOpen(host);
        using var keys = new TimedKeys(host.Shell);
        TakeTheKeysToQuickOpensFieldOnBeta(host, quickOpen);
        keys.Pair(0);
        WorkspaceTabViewModel opened = TheOpenedNote(host, "beta.md");

        keys.Pair(400);
        AssertAsItWas(host, opened, "# Beta\n", "the first Enter, before the second");
        keys.Pair(520);
        host.Settle();

        Assert.True(NewLines(opened.Text) == 3, $"two Enters 120 ms apart left beta.md as {opened.Text.ReplaceLineEndings("|")}");
        Assert.True(opened.IsDirty, "the two lines left beta.md with nothing unsaved");
    });

    /// <summary>One real press just after opening is typed once no other Enter follows. The tab
    /// is unsaved from then on, and one Undo makes it saved again.</summary>
    [Fact]
    public void OneEnterJustAfterQuickOpenTypesItsLineAndMarksTheTab() => RunSta(() =>
    {
        using var host = new ShownShell(("alpha.md", "# Alpha\n"), ("beta.md", "# Beta\n"));
        using var files = new ShownShellSidebar(host);
        using var quickOpen = new AttachedQuickOpen(host);
        using var keys = new TimedKeys(host.Shell);
        TakeTheKeysToQuickOpensFieldOnBeta(host, quickOpen);
        keys.Pair(0);
        WorkspaceTabViewModel opened = TheOpenedNote(host, "beta.md");

        keys.Pair(400);
        AssertAsItWas(host, opened, "# Beta\n", "the Enter, before its wait ended");
        keys.NoOtherEnterCame();
        host.Settle();
        Assert.True(NewLines(opened.Text) == 2 && opened.IsDirty, $"the Enter left beta.md as {opened.Text.ReplaceLineEndings("|")}, unsaved changes: {opened.IsDirty}");

        SlateTextEditor editor = ShownShell.Descendants(host.Shell).OfType<SlateTextEditor>().Single(view => view.IsKeyboardFocusWithin);
        Assert.True(editor.Undo(), "there was nothing to undo");
        host.Settle();
        AssertAsItWas(host, opened, "# Beta\n", "one Undo");
    });

    private static void TakeTheKeysToQuickOpensFieldOnBeta(ShownShell host, AttachedQuickOpen quickOpen)
    {
        host.Workspace.OpenPath("alpha.md");
        host.Settle();
        host.Shell.Activate();
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Editor), "premise: the editor did not take the keys");
        host.Settle();
        quickOpen.Switcher.Open();
        host.Settle();
        quickOpen.Switcher.Query = "beta";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !quickOpen.Switcher.IsRanking && quickOpen.Switcher.SelectedRow?.Path == "beta.md", TimeSpan.FromSeconds(30)),
            $"premise: Quick Open never selected beta.md (it selects {quickOpen.Switcher.SelectedRow?.Path ?? "nothing"})");
        host.Settle();
        Assert.True(
            host.Shell.QuickSwitcherOverlay.IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox,
            $"premise: Quick Open's field does not hold the keys (they are on {Keyboard.FocusedElement})");
    }

    /// <summary>The tab the Enter opens, once its editor holds the keys.</summary>
    private static WorkspaceTabViewModel TheOpenedNote(ShownShell host, string path)
    {
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => host.Workspace.ActiveGroup.ActiveTab?.Path == path && Keyboard.FocusedElement is TextArea { IsVisible: true },
                TimeSpan.FromSeconds(30)),
            $"premise: Enter did not open {path} with the keys in its editor "
            + $"(the tab is {host.Workspace.ActiveGroup.ActiveTab?.Path}, the keys are on {Keyboard.FocusedElement})");
        WorkspaceTabViewModel opened = host.Workspace.ActiveGroup.ActiveTab!;
        Assert.False(opened.IsDirty, $"premise: {path} opened with unsaved changes");
        return opened;
    }

    private static void AssertAsItWas(ShownShell host, WorkspaceTabViewModel opened, string text, string after)
    {
        host.Settle();
        Assert.True(
            opened.Text == text && !opened.IsDirty,
            $"{after} left {opened.Path} as {opened.Text.ReplaceLineEndings("|")}, unsaved changes: {opened.IsDirty}");
        Assert.Same(opened, host.Workspace.ActiveGroup.ActiveTab);
    }

    private static int NewLines(string text) => text.Count(character => character == '\n');

    private static void Repeat(Window window, int count)
    {
        for (int index = 0; index < count; index++)
        {
            HeldKeys.Down(window, Key.Enter, held: true);
        }
    }

    /// <summary>How often Ctrl+Enter answered that it had nothing to act on, or that the
    /// editor's links are still loading.</summary>
    private static int Answers(ShownShell host) =>
        host.Announced.Count(line => line is A11yEvent.NothingToActivateAtCursor or A11yEvent.HostComposed);

    private static IEnumerable<FileTreeNodeViewModel> Flatten(IEnumerable<FileTreeNodeViewModel> nodes) =>
        nodes.SelectMany(node => Flatten(node.Children).Prepend(node));

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(90), "The held-Enter fact timed out.");

    /// <summary>The note's editor in a shown window with one other field, holding the
    /// keys.</summary>
    private sealed class EditorHost : IDisposable
    {
        private readonly int _lines;

        public EditorHost()
        {
            // Registers the pack: scheme the editor's resources use, without constructing an
            // Application (TextBoxAccessibilityTests explains).
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
            Editor = new SlateTextEditor { Document = new TextDocument(Note) };
            Elsewhere = new TextBox();
            DockPanel.SetDock(Elsewhere, Dock.Top);
            Row = new Button();
            DockPanel.SetDock(Row, Dock.Top);
            var panel = new DockPanel();
            panel.Children.Add(Elsewhere);
            panel.Children.Add(Row);
            panel.Children.Add(Editor);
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
            Window.UpdateLayout();
            _ = Window.Activate();
            PumpedDispatcher.Drain();
            _lines = Editor.Document.LineCount;
            TakeTheKeys();
        }

        public Window Window { get; }

        public SlateTextEditor Editor { get; }

        public TextBox Elsewhere { get; }

        /// <summary>A control that is no text, where NVDA leaves Enter to the keyboard.</summary>
        public Button Row { get; }

        public int AddedLines => Editor.Document.LineCount - _lines;

        public void TakeTheKeys()
        {
            Assert.True(
                Editor.FocusInputOwner() && ReferenceEquals(Editor.TextArea, Keyboard.FocusedElement),
                $"keyboard premise: the editor did not take the keys (they are on {Keyboard.FocusedElement})");
            PumpedDispatcher.Drain();
        }

        public void TakeTheKeysElsewhere()
        {
            Assert.True(
                Elsewhere.Focus() && Elsewhere.IsKeyboardFocused,
                $"keyboard premise: the other field did not take the keys (they are on {Keyboard.FocusedElement})");
            PumpedDispatcher.Drain();
        }

        /// <summary>An Enter in the other field, which brings the keys here, and 400 ms later one
        /// here: it may be a press or the first repeat of that Enter.</summary>
        public void PressEnterInAnotherFieldThenHere(TimedKeys keys, int from = 0)
        {
            TakeTheKeysElsewhere();
            keys.Pair(from);
            TakeTheKeys();
            keys.Pair(from + 400);
        }

        public void Repeat(int count) => EditorHeldEnterTests.Repeat(Window, count);

        public void Dispose() => Window.Close();
    }

    /// <summary>A Quick Open the window resolves, over the shell's session, its open and its
    /// dismissal handled by the lifecycle's own handlers, as
    /// <c>VaultLifecycleViewModel</c> subscribes them.</summary>
    private sealed class AttachedQuickOpen : IDisposable
    {
        private readonly ShownShell _host;

        public AttachedQuickOpen(ShownShell host)
        {
            _host = host;
            Switcher = new QuickSwitcherViewModel(host.Session, host.Root, _ => { }, localAppDataRoot: host.Root);
            Switcher.OpenRequested += Handler<EventHandler<(string Path, WorkspaceOpenTarget Target)>>("QuickSwitcher_OpenRequested");
            Switcher.Dismissed += Handler<EventHandler>("QuickSwitcher_Dismissed");
            SetField("_session", host.Session);
            SetField("_vaultPath", host.Root);
            SetSwitcher(Switcher);
            host.Settle();
        }

        public QuickSwitcherViewModel Switcher { get; }

        public void Dispose()
        {
            Switcher.Dismiss();
            SetSwitcher(null);
            SetField("_session", null);
            SetField("_vaultPath", string.Empty);
            PumpedDispatcher.Drain();
            Switcher.Dispose();
        }

        private T Handler<T>(string name)
            where T : Delegate =>
            (T)Delegate.CreateDelegate(
                typeof(T),
                _host.Lifecycle,
                typeof(VaultLifecycleViewModel).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                    ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone"));

        private void SetField(string name, object? value) =>
            (typeof(VaultLifecycleViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone"))
            .SetValue(_host.Lifecycle, value);

        private void SetSwitcher(QuickSwitcherViewModel? switcher) =>
            (typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.QuickSwitcher), BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException("VaultLifecycleViewModel.QuickSwitcher is gone"))
            .SetValue(_host.Lifecycle, switcher);
    }
}
