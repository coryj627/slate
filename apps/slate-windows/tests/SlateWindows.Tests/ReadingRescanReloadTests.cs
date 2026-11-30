// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using SlateWindows.Reading;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-26, found on the way (the lead accepted it as found and fixed
/// there): a rescan reload replaces the tab's reading model with one of the
/// same note, and the surface's model switch parked the caret at the
/// document's start, on any line. The caret now goes with the reload, on the
/// same line and character: on a plain paragraph, a heading, a hidden letter
/// of a formula's speech, a pending diagram's line, a landed diagram's line,
/// and with the view scrolled down to it (the caret's line is in view).
/// </summary>
public sealed class ReadingRescanReloadTests
{
    private const string Note =
        "# Reload heading\n\nA plain paragraph line.\n\n$$\nx^2\n$$\n\n"
        + "```mermaid\nflowchart LR\nA --> B\nB --> C\n```\n\nThe last paragraph here.\n";

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "the reload fact's STA body timed out.");

    private static IEnumerable<Paragraph> Paragraphs(IEnumerable<Block> blocks)
    {
        foreach (Block block in blocks)
        {
            if (block is Paragraph paragraph)
            {
                yield return paragraph;
            }
            else if (block is Section section)
            {
                foreach (Paragraph inner in Paragraphs(section.Blocks))
                {
                    yield return inner;
                }
            }
        }
    }

    private static string TextOf(TextElement element) =>
        new TextRange(element.ContentStart, element.ContentEnd).Text;

    private static TextPointer PositionAt(FlowDocument document, string text)
    {
        TextPointer? navigator = document.ContentStart;
        while (navigator is not null)
        {
            if (navigator.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                int index = navigator.GetTextInRun(LogicalDirection.Forward).IndexOf(text, StringComparison.Ordinal);
                if (index >= 0)
                {
                    return navigator.GetPositionAtOffset(index)!;
                }
            }
            navigator = navigator.GetNextContextPosition(LogicalDirection.Forward);
        }
        throw new InvalidOperationException($"'{text}' is not in the document");
    }

    private static void Reload(ReadingDiagramTests.StageHarness harness)
    {
        harness.Tab.ReplaceItem(harness.Tab.Item);
        harness.Surface.Model = harness.Tab.Reading;
        PumpedDispatcher.Drain();
        harness.Surface.UpdateLayout();
    }

    private static Run Speech(ReadingSurface surface) =>
        Paragraphs(surface.Document.Blocks).Single(ReadingSemantics.IsMathBlock)
            .Inlines.OfType<Run>().Single(ReadingSemantics.IsHiddenSpeech);

    [Theory]
    [InlineData("a plain paragraph line")]
    [InlineData("a heading line")]
    [InlineData("a hidden letter of a formula's speech")]
    [InlineData("a pending diagram's line")]
    [InlineData("a landed diagram's line")]
    public void ACaretSurvivesARescanReloadOfItsNote(string where)
    {
        RunSta(() =>
        {
            using var harness = ReadingDiagramTests.StageHarness.Open($"cb26-reload-{where.Length}", Note, hosted: true);
            ReadingSurface surface = harness.Surface;
            if (where == "a landed diagram's line")
            {
                harness.Land();
            }

            switch (where)
            {
                case "a plain paragraph line":
                    surface.CaretPosition = PositionAt(surface.Document, "paragraph line");
                    break;
                case "a heading line":
                    surface.CaretPosition = PositionAt(surface.Document, "heading");
                    break;
                case "a hidden letter of a formula's speech":
                    // Reached from the formula's own line, as Left and Right
                    // reach it, so the caret stays on the hidden letter.
                    surface.CaretPosition = Speech(surface).ElementEnd;
                    surface.CaretPosition = Speech(surface).ContentStart.GetPositionAtOffset(2)!;
                    break;
                case "a pending diagram's line":
                    surface.CaretPosition = PositionAt(surface.Document, "B --> C");
                    break;
                default:
                    surface.CaretPosition = harness.DiagramParagraph().Inlines.OfType<InlineUIContainer>()
                        .Single(container => container.Child is ReadingDiagramElement).ElementEnd;
                    break;
            }
            Paragraph line = surface.CaretPosition.Paragraph!;
            string lineText = TextOf(line);
            int offset = line.ContentStart.GetOffsetToPosition(surface.CaretPosition);
            string after = surface.CaretPosition.GetTextInRun(LogicalDirection.Forward);

            Reload(harness);
            if (where == "a landed diagram's line")
            {
                // The reloaded projection has landed nothing yet: its stage
                // lands the diagram again, in place.
                harness.Land();
            }

            Paragraph? now = surface.CaretPosition.Paragraph;
            Assert.True(now is not null && TextOf(now) == lineText, $"{where}: the caret is on \"{(now is null ? "-" : TextOf(now))}\", not \"{lineText}\"");
            Assert.Equal(offset, now!.ContentStart.GetOffsetToPosition(surface.CaretPosition));
            Assert.Equal(after, surface.CaretPosition.GetTextInRun(LogicalDirection.Forward));
        });
    }

    /// <summary>CB-21's view: with the view scrolled down to the caret's
    /// line, the caret's line is still in view after the reload (the model
    /// switch's placeholder had scrolled the view back to the top).</summary>
    [Fact]
    public void AScrolledCaretStaysInViewAcrossARescanReload()
    {
        RunSta(() =>
        {
            string note = string.Concat(Enumerable.Range(0, 120).Select(index => $"Filler paragraph {index}.\n\n")) + "The far line.\n";
            using var harness = ReadingDiagramTests.StageHarness.Open("cb26-reload-scrolled", note, hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph far = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Filler paragraph 100.");
            surface.CaretPosition = far.ContentStart.GetPositionAtOffset(3)!;
            far.BringIntoView();
            surface.UpdateLayout();
            PumpedDispatcher.Drain();
            Assert.True(InView(surface), "premise: the caret's line is in view before the reload");

            Reload(harness);

            Assert.Equal("Filler paragraph 100.", TextOf(surface.CaretPosition.Paragraph!));
            Assert.True(
                PumpedDispatcher.PumpUntil(() =>
                {
                    surface.UpdateLayout();
                    return InView(surface);
                }),
                "the caret's line is out of view after the reload");
        });
    }

    /// <summary>The red team's M3: in a note over 250 blocks, the deferred
    /// path (the caret's block arrives with a later chunk) keeps a reader on
    /// a hidden letter of a formula's speech on that letter, and brings the
    /// caret into view.</summary>
    [Fact]
    public void ARescanReloadOfALongNoteKeepsAHiddenLetterPastBlock250InView()
    {
        RunSta(() =>
        {
            string note = string.Concat(Enumerable.Range(0, 300).Select(index => $"Filler paragraph {index}.\n\n")) + "$$\nx^2\n$$\n\nThe end.\n";
            using var harness = ReadingDiagramTests.StageHarness.Open("cb26-reload-long", note, hosted: true);
            ReadingSurface surface = harness.Surface;
            surface.CaretPosition = Speech(surface).ElementEnd;
            surface.CaretPosition = Speech(surface).ContentStart.GetPositionAtOffset(2)!;
            Paragraph line = surface.CaretPosition.Paragraph!;
            line.BringIntoView();
            surface.UpdateLayout();
            PumpedDispatcher.Drain();
            int offset = line.ContentStart.GetOffsetToPosition(surface.CaretPosition);

            Reload(harness);

            Paragraph now = surface.CaretPosition.Paragraph!;
            Assert.True(ReadingSemantics.IsMathBlock(now), "the caret left the formula's line");
            Assert.Equal(offset, now.ContentStart.GetOffsetToPosition(surface.CaretPosition));
            Assert.True(
                PumpedDispatcher.PumpUntil(() =>
                {
                    surface.UpdateLayout();
                    return InView(surface);
                }),
                "the caret is out of view after the reload");
        });
    }

    /// <summary>Codex round 3: a caret after a landed diagram inside a callout
    /// stays on its line and character across a rescan reload, whose new
    /// model builds the diagram pending (its long source shown) and then
    /// lands it; an offset across the whole callout section landed inside
    /// that source. Also past block 250.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACaretAfterALandedDiagramInACalloutSurvivesARescanReload(bool far)
    {
        RunSta(() =>
        {
            string padding = string.Concat(Enumerable.Range(0, 40).Select(index => $"> %% padding comment {index}\n"));
            string note = (far ? string.Concat(Enumerable.Range(0, 300).Select(index => $"Filler paragraph {index}.\n\n")) : string.Empty)
                + "> [!note]+ Box\n> ```mermaid\n> flowchart LR\n" + padding + "> A --> B\n> ```\n>\n> Target paragraph here.\n\nAfter.\n";
            using var harness = ReadingDiagramTests.StageHarness.Open(far ? "cb26-reload-callout-diagram-far" : "cb26-reload-callout-diagram", note, hosted: true);
            ReadingSurface surface = harness.Surface;
            harness.Land();
            surface.CaretPosition = PositionAt(surface.Document, "paragraph here");
            Paragraph line = surface.CaretPosition.Paragraph!;
            int offset = line.ContentStart.GetOffsetToPosition(surface.CaretPosition);

            Reload(harness);
            harness.Land();

            Paragraph? now = surface.CaretPosition.Paragraph;
            Assert.True(now is not null && TextOf(now) == "Target paragraph here.", $"the caret is on \"{(now is null ? "-" : TextOf(now))}\"");
            Assert.Equal(offset, now!.ContentStart.GetOffsetToPosition(surface.CaretPosition));
        });
    }

    /// <summary>Codex round 4 (c): a rescan reload of the same note while a
    /// republish streams, the caret's anchor waiting for a far chunk, keeps
    /// the reader's place: the waiting anchor, and its hidden-letter flag, go
    /// with the reload in place of the live caret on the first chunk.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReloadWhileAFarAnchorWaitsKeepsTheReadersPlace(bool hiddenLetter)
    {
        RunSta(() =>
        {
            string note = string.Concat(Enumerable.Range(0, 600).Select(index => $"Filler paragraph {index}.\n\n")) + "$$\nx^2\n$$\n\nThe end.\n";
            using var harness = ReadingDiagramTests.StageHarness.Open(hiddenLetter ? "cb26-reload-waiting-letter" : "cb26-reload-waiting-line", note, hosted: true);
            ReadingSurface surface = harness.Surface;
            if (hiddenLetter)
            {
                surface.CaretPosition = Speech(surface).ElementEnd;
                surface.CaretPosition = Speech(surface).ContentStart.GetPositionAtOffset(2)!;
            }
            else
            {
                Paragraph far = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Filler paragraph 500.");
                surface.CaretPosition = far.ContentStart.GetPositionAtOffset(3)!;
            }
            Paragraph line = surface.CaretPosition.Paragraph!;
            string lineText = TextOf(line);
            int offset = line.ContentStart.GetOffsetToPosition(surface.CaretPosition);
            ReadingContentViewModel republishing = harness.Model;
            bool reloaded = false;
            void ReloadNow(FlowDocument _)
            {
                if (reloaded)
                {
                    return;
                }
                reloaded = true;
                harness.Tab.ReplaceItem(harness.Tab.Item);
                surface.Model = harness.Tab.Reading;
            }
            republishing.BlocksAppended += ReloadNow;
            republishing.InvalidateForPrefsChange();
            republishing.BlocksAppended -= ReloadNow;
            PumpedDispatcher.Drain();
            Assert.True(reloaded, "premise: the reload came while the republish streamed");
            Paragraph? now = surface.CaretPosition.Paragraph;
            Assert.True(now is not null && TextOf(now) == lineText, $"the caret is on \"{(now is null ? "-" : TextOf(now))}\", not \"{lineText}\"");
            Assert.Equal(offset, now!.ContentStart.GetOffsetToPosition(surface.CaretPosition));
        });
    }

    /// <summary>The merge judge's M2: a key pressed while a rescan reload's
    /// fetch is in flight, the loading placeholder shown, keeps the caret the
    /// reload carries: Ctrl alone (a screen reader's stop-speech key), Shift
    /// alone, a real key, which has only the placeholder to move on, and (the
    /// delta red team's F5) a mouse press on the placeholder. As in the app,
    /// the surface takes the incoming model while its fetch runs.</summary>
    [Theory]
    [InlineData("Ctrl")]
    [InlineData("Shift")]
    [InlineData("Down")]
    [InlineData("Press")]
    public void AKeyDuringARescanReloadsFetchKeepsTheCarriedCaret(string key)
    {
        RunSta(() =>
        {
            using var harness = ReadingDiagramTests.StageHarness.Open($"cb26-reload-key-{key}", Note, hosted: true);
            ReadingSurface surface = harness.Surface;
            surface.CaretPosition = PositionAt(surface.Document, "paragraph line");
            Paragraph line = surface.CaretPosition.Paragraph!;
            string lineText = TextOf(line);
            int offset = line.ContentStart.GetOffsetToPosition(surface.CaretPosition);
            bool pressed = false;
            bool onPlaceholder = false;
            Action<ReadingContentViewModel>? created = harness.Tab.ReadingCreatedForTests;
            harness.Tab.ReadingCreatedForTests = incoming =>
            {
                created?.Invoke(incoming);
                incoming.FetchFaultForTests = () =>
                {
                    if (!pressed)
                    {
                        pressed = true;
                        surface.Model = incoming;
                        onPlaceholder = new TextRange(surface.Document.ContentStart, surface.Document.ContentEnd).Text
                            .Contains("Loading reading view", StringComparison.Ordinal);
                        if (key == "Press")
                        {
                            surface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                            {
                                RoutedEvent = Mouse.PreviewMouseDownEvent,
                            });
                            surface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                            {
                                RoutedEvent = Mouse.PreviewMouseUpEvent,
                            });
                        }
                        else
                        {
                            Key pressedKey = key switch
                            {
                                "Ctrl" => Key.LeftCtrl,
                                "Shift" => Key.LeftShift,
                                _ => Key.Down,
                            };
                            surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(surface)!, 0, pressedKey)
                            {
                                RoutedEvent = Keyboard.PreviewKeyDownEvent,
                            });
                        }
                    }
                    return null;
                };
            };
            harness.Tab.ReplaceItem(harness.Tab.Item);
            harness.Tab.ReadingCreatedForTests = created;
            harness.Model.FetchFaultForTests = null;
            PumpedDispatcher.Drain();
            surface.UpdateLayout();
            Assert.True(pressed && onPlaceholder, "premise: the key came while the reload's fetch ran, the placeholder shown");
            Assert.Same(harness.Tab.Reading, surface.Model);
            Paragraph? now = surface.CaretPosition.Paragraph;
            Assert.True(now is not null && TextOf(now) == lineText, $"{key}: the caret is on \"{(now is null ? "-" : TextOf(now))}\", not \"{lineText}\"");
            Assert.Equal(offset, now!.ContentStart.GetOffsetToPosition(surface.CaretPosition));
        });
    }

    /// <summary>Whether the caret is inside one of the Text pattern's visible
    /// ranges (CB-21's), the view a reader's review and Narrator's scan read.</summary>
    private static bool InView(ReadingSurface surface)
    {
        var provider = (System.Windows.Automation.Provider.ITextProvider)
            System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(surface)
                .GetPattern(System.Windows.Automation.Peers.PatternInterface.Text);
        System.Windows.Automation.Provider.ITextRangeProvider caret = provider.GetSelection()[0];
        return provider.GetVisibleRanges().Any(range =>
            range.CompareEndpoints(System.Windows.Automation.Text.TextPatternRangeEndpoint.Start, caret, System.Windows.Automation.Text.TextPatternRangeEndpoint.Start) <= 0
            && range.CompareEndpoints(System.Windows.Automation.Text.TextPatternRangeEndpoint.End, caret, System.Windows.Automation.Text.TextPatternRangeEndpoint.End) >= 0);
    }
}
