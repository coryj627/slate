// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Canvas;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2222): an Enter held on a canvas card's row goes on into the card's text once
/// the card editor opens. The new lines it typed were in the draft, and Escape saved them. The
/// real window over a canvas, its keys sent through <see cref="HeldKeys"/> and
/// <see cref="TimedKeys"/>.
/// </summary>
public sealed class CanvasCardHeldEnterTests
{
    private const string CardText = "Core question";

    private const string Board = """
        {
          "nodes": [
            {"id":"question","type":"text","text":"Core question","x":0,"y":0,"width":240,"height":140},
            {"id":"evidence","type":"text","text":"Evidence so far","x":260,"y":0,"width":220,"height":140}
          ],
          "edges": []
        }
        """;

    /// <summary>Enter pressed on a card's row and held, by the keyboard's own repeats and by the
    /// pairs NVDA sends in their place: the press opens the card's text, the rest leaves the
    /// draft as it was, and Escape writes nothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEnterHeldOnACardsRowLeavesItsTextAsItWas(bool underNvda) => RunSta(() =>
    {
        using var shell = new ShownShell(("board.canvas", Board));
        _ = TakeTheKeysToTheCardsRow(shell);
        string onDisk = shell.Read("board.canvas");
        using var keys = new TimedKeys(shell.Shell);
        keys.Down(0);
        TextBox box = TheOpenedCardsText(shell);
        CanvasCardEditorViewModel sheet = shell.Workspace.CanvasCardEditorSheet!;

        if (underNvda)
        {
            keys.PairsAfterARawPress(516, 5);
        }
        else
        {
            keys.RawRepeats(500, 5);
            keys.Up(650);
        }

        Assert.True(
            box.Text == CardText && sheet.Draft == CardText,
            $"an Enter held on the card's row typed {NewLines(box)} new lines into its text");

        keys.Down(2000, Key.Escape);
        keys.Up(2080, Key.Escape);
        shell.Settle();

        Assert.Null(shell.Workspace.CanvasCardEditorSheet);
        Assert.Equal(onDisk, shell.Read("board.canvas"));
    });

    /// <summary>A held Enter that reaches the outline (the row that opened the canvas was
    /// elsewhere) opens no card. A new press opens the one whose row holds the keys.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldEnterFromElsewhereOpensNoCardFromTheOutline(bool underNvda) => RunSta(() =>
    {
        using var shell = new ShownShell(("board.canvas", Board));
        _ = TakeTheKeysToTheCardsRow(shell);

        using var keys = new TimedKeys(shell.Shell);
        if (underNvda)
        {
            keys.PairsAfterARawPress(0, 2);
        }
        else
        {
            keys.RawRepeats(0, 2);
            keys.Up(50);
        }

        Assert.True(shell.Workspace.CanvasCardEditorSheet is null, "a repeat of an Enter pressed elsewhere opened the card's text");

        keys.Down(2000);
        keys.Up(2080);

        _ = TheOpenedCardsText(shell);
        Assert.Equal("question", shell.Workspace.CanvasCardEditorSheet!.NodeId);
    });

    /// <summary>An Enter pressed in the card's text and held repeats new lines, as it did (green
    /// on both).</summary>
    [Fact]
    public void AnEnterPressedInTheCardsTextAndHeldRepeatsNewLines() => RunSta(() =>
    {
        using var shell = new ShownShell(("board.canvas", Board));
        _ = TakeTheKeysToTheCardsRow(shell);
        shell.Workspace.OpenCanvasCardEditor();
        TextBox box = TheOpenedCardsText(shell);

        HeldKeys.Down(shell.Shell, Key.Enter, held: false);
        Repeat(shell.Shell, 3);
        HeldKeys.Up(shell.Shell, Key.Enter);

        Assert.True(NewLines(box) == 4, $"an Enter pressed in the card's text and held for three repeats typed {NewLines(box)} new lines, not 4");
    });

    /// <summary>Another card's text shown in the same box ends the press, as another document
    /// does in the note's editor: the keys never leave the box.</summary>
    [Fact]
    public void AHoldTypesNothingIntoTheNextCardsText() => RunSta(() =>
    {
        using var shell = new ShownShell(("board.canvas", Board));
        CanvasDocumentViewModel document = TakeTheKeysToTheCardsRow(shell);
        shell.Workspace.OpenCanvasCardEditor();
        TextBox box = TheOpenedCardsText(shell);
        HeldKeys.Down(shell.Shell, Key.Enter, held: false);
        Assert.True(NewLines(box) == 1, $"premise: one Enter typed {NewLines(box)} new lines");
        document.SeatSelectionSilently("evidence");
        shell.Workspace.OpenCanvasCardEditor();
        shell.Settle();
        Assert.Equal("evidence", shell.Workspace.CanvasCardEditorSheet?.NodeId);
        Assert.True(box.IsKeyboardFocused, $"premise: the next card's text does not hold the keys (they are on {Keyboard.FocusedElement})");

        Repeat(shell.Shell, 2);
        HeldKeys.Up(shell.Shell, Key.Enter);

        Assert.True(box.Text == "Evidence so far", $"an Enter held in the last card's text typed {NewLines(box)} new lines into the next one");
    });

    /// <summary>An Enter in the card's text that may be the first repeat of the one that opened
    /// it is held back. With no other Enter after it, it types its line as one edit.</summary>
    [Fact]
    public void AHeldBackLineIsTypedIntoTheCardsTextAsOneEdit() => RunSta(() =>
    {
        using var shell = new ShownShell(("board.canvas", Board));
        _ = TakeTheKeysToTheCardsRow(shell);
        using var keys = new TimedKeys(shell.Shell);
        keys.Pair(0);
        TextBox box = TheOpenedCardsText(shell);

        keys.Pair(400);
        Assert.True(NewLines(box) == 0, "premise: the Enter in doubt was not held back");
        keys.NoOtherEnterCame();

        Assert.True(NewLines(box) == 1, $"the Enter held back typed {NewLines(box)} new lines");
        Assert.Equal(box.Text, shell.Workspace.CanvasCardEditorSheet!.Draft);
        Assert.True(box.Undo() && box.Text == CardText, $"one Undo left the card's text as {box.Text.ReplaceLineEndings("|")}");
    });

    /// <summary>A screen reader selects another word of the card's text while the line waits. The
    /// word stays, still selected, and the line goes where the Enter was pressed, in place of what
    /// was selected then. One Undo takes it back.</summary>
    [Theory]
    [InlineData(4, 0, "Core| question")]
    [InlineData(0, 4, "| question")]
    public void AHeldBackLineLeavesAWordSelectedMeanwhileAlone(int start, int length, string expected) => RunSta(() =>
    {
        using var shell = new ShownShell(("board.canvas", Board));
        _ = TakeTheKeysToTheCardsRow(shell);
        using var keys = new TimedKeys(shell.Shell);
        keys.Pair(0);
        TextBox box = TheOpenedCardsText(shell);
        box.Select(start, length);
        keys.Pair(400);
        Assert.True(NewLines(box) == 0, "premise: the Enter in doubt was not held back");

        box.Select(5, 8);
        Assert.True(box.SelectedText == "question", $"premise: \"{box.SelectedText}\" is selected");
        keys.NoOtherEnterCame();

        Assert.Equal(expected, box.Text.ReplaceLineEndings("|"));
        Assert.Equal("question", box.SelectedText);
        Assert.Equal(box.Text, shell.Workspace.CanvasCardEditorSheet!.Draft);
        Assert.True(box.Undo() && box.Text == CardText, $"one Undo left the card's text as {box.Text.ReplaceLineEndings("|")}");
    });

    /// <summary>The card's text changes while the line waits: a word like the selected one is put in
    /// ahead of it (Codex round 3). The Enter is dropped and the text stays as it is.</summary>
    [Fact]
    public void AHeldBackLineIsDroppedWhenTheCardsTextChanges() => RunSta(() =>
    {
        using var shell = new ShownShell(("board.canvas", Board));
        _ = TakeTheKeysToTheCardsRow(shell);
        using var keys = new TimedKeys(shell.Shell);
        keys.Pair(0);
        TextBox box = TheOpenedCardsText(shell);
        box.Text = "one one";
        box.Select(4, 3);
        keys.Pair(400);
        Assert.True(NewLines(box) == 0, "premise: the Enter in doubt was not held back");

        box.Text = "one one one";
        box.CaretIndex = box.Text.Length;
        keys.NoOtherEnterCame();

        Assert.Equal("one one one", box.Text.ReplaceLineEndings("|"));
        Assert.Equal(box.Text, shell.Workspace.CanvasCardEditorSheet!.Draft);
    });

    /// <summary>An Enter in doubt that an IME takes goes on to it. The composition is in the box's
    /// text already, so committing it leaves the text as it was, and a line held back would be typed
    /// after it (red team on v10).</summary>
    [Fact]
    public void AnEnterInDoubtThatAnImeTakesIsNotHeldBack() => RunSta(() =>
    {
        using var shell = new ShownShell(("board.canvas", Board));
        _ = TakeTheKeysToTheCardsRow(shell);
        using var keys = new TimedKeys(shell.Shell);
        keys.Pair(0);
        TextBox box = TheOpenedCardsText(shell);
        using var ime = new ImeTakingEnter();

        keys.Pair(400);

        Assert.False(keys.HeldOneBack, "an Enter the IME takes was held back to type a line");
        Assert.True(ime.Taken == 1, "the IME did not get its Enter");
        Assert.Equal(CardText, box.Text);
    });

    /// <summary>The board open with the keys on the first card's row in the outline.</summary>
    private static CanvasDocumentViewModel TakeTheKeysToTheCardsRow(ShownShell shell)
    {
        shell.Workspace.OpenPath("board.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            Assert.IsType<WorkspaceTabViewModel>(shell.Workspace.ActiveGroup.ActiveTab).Canvas);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => document.State == CanvasLoadState.Ready, TimeSpan.FromSeconds(30)),
            $"premise: the canvas never loaded ({document.State})");
        document.SeatSelectionSilently("question");
        shell.Shell.Activate();
        shell.Settle();
        _ = shell.Land(ShellRegionKind.Editor);
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => Keyboard.FocusedElement is FrameworkElement { DataContext: CanvasOutlineRowViewModel { Row.NodeId: "question" } },
                TimeSpan.FromSeconds(10)),
            $"premise: the keys are not on the card's row (they are on {Keyboard.FocusedElement})");
        shell.Settle();
        return document;
    }

    /// <summary>The open card editor's box, once it holds the keys, with the card's text in
    /// it.</summary>
    private static TextBox TheOpenedCardsText(ShownShell shell)
    {
        TextBox box = shell.Shell.CanvasCardEditorTextBox;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => shell.Workspace.CanvasCardEditorSheet is not null && box.IsKeyboardFocused, TimeSpan.FromSeconds(10)),
            $"premise: the card's text did not open with the keys (they are on {Keyboard.FocusedElement})");
        shell.Settle();
        Assert.Equal(CardText, box.Text);
        Assert.False(box.IsReadOnly, "premise: the card's text is read-only");
        return box;
    }

    private static int NewLines(TextBox box) => box.Text.Count(character => character == '\n');

    private static void Repeat(Window window, int count)
    {
        for (int index = 0; index < count; index++)
        {
            HeldKeys.Down(window, Key.Enter, held: true);
        }
    }

    private static void RunSta(Action body)
    {
        Func<bool> priorOverlayProbe = CanvasSurfaceView.ShellOverlayIsOpen;
        try
        {
            StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "The held-Enter canvas fact timed out.");
        }
        finally
        {
            CanvasSurfaceView.ShellOverlayIsOpen = priorOverlayProbe;
        }
    }
}
