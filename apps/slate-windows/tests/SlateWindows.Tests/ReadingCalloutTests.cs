// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation.Text;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using SlateWindows.Reading;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-26 (#1775, CD17): a callout is an element with its type and
/// title, a reader moves to it with Ctrl+Alt+Q and folds one marked + or -
/// with Enter or Space, the arrow's click, or its element's Expand,
/// Collapse and Invoke, and hears "Collapsed." or "Expanded.". Fold state
/// lives on the open tab.
/// </summary>
public sealed class ReadingCalloutTests
{
    private const string CalloutNote =
        "# Callouts\n\nLine before C1.\n\n> [!note]\n> C1 body.\n\n"
        + "Line before C2.\n\n> [!tip]+ [[Elsewhere]] starts the title\n> C2 body.\n\n"
        + "Line before C3.\n\n> [!faq]+ C3 expanded by default\n> C3 body, open.\n\n"
        + "Line before C4.\n\n> [!warning]- C4 collapsed by default\n> C4 body, folded.\n>\n> ## Heading inside C4\n\n"
        + "Line before C5.\n\n> [!question]+ C5 outer\n> C5 outer body.\n>\n> > [!note]- C5 inner\n> > C5 inner body.\n>\n> C5 outer body after the inner.\n\n"
        + "Line after C5.\n\n> [!example]+ C6 list\n> - C6 item one\n> - C6 item two\n\n- after one\n- after two\n\n"
        + "## Last heading\n\nThe end.\n";

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "the callout fact's STA body timed out.");

    private static ReadingDiagramTests.StageHarness Open(
        string name,
        string markdown = CalloutNote,
        bool hosted = false,
        IReadOnlyDictionary<string, byte[]>? files = null) =>
        ReadingDiagramTests.StageHarness.Open(name, markdown, hosted: hosted, files: files);

    private static IEnumerable<Paragraph> Paragraphs(IEnumerable<Block> blocks)
    {
        foreach (Block block in blocks)
        {
            switch (block)
            {
                case Paragraph paragraph:
                    yield return paragraph;
                    break;
                case Section section:
                    foreach (Paragraph inner in Paragraphs(section.Blocks))
                    {
                        yield return inner;
                    }
                    break;
                case System.Windows.Documents.List list:
                    foreach (Paragraph inner in Paragraphs(list.ListItems.SelectMany(item => item.Blocks)))
                    {
                        yield return inner;
                    }
                    break;
            }
        }
    }

    private static string TextOf(TextElement element) =>
        new TextRange(element.ContentStart, element.ContentEnd).Text;

    private static string Spoken(string text) =>
        Regex.Replace(text.Replace("￼", " ", StringComparison.Ordinal), @"\s+", " ").Trim();

    /// <summary>The callout title whose element name is <paramref name="title"/>
    /// ("Note callout"), else the one whose text holds it.</summary>
    private static Paragraph Title(ReadingSurface surface, string title)
    {
        Paragraph[] titles = Paragraphs(surface.Document.Blocks)
            .Where(paragraph => ReadingSemantics.CalloutOf(paragraph) is not null)
            .ToArray();
        return titles.SingleOrDefault(paragraph => ReadingSemantics.CalloutOf(paragraph)!.Words.PeerName == title)
            ?? titles.Single(paragraph => TextOf(paragraph).Contains(title, StringComparison.Ordinal));
    }

    private static ReadingCallout CalloutOf(ReadingSurface surface, string title) =>
        ReadingSemantics.CalloutOf(Title(surface, title))!;

    private static string DocumentText(ReadingSurface surface) =>
        new TextRange(surface.Document.ContentStart, surface.Document.ContentEnd).Text;

    private static TextPointer TitleStart(Paragraph title) =>
        title.ContentStart.GetInsertionPosition(LogicalDirection.Forward);

    /// <summary>The caret's line through the surface's Text provider, the
    /// range a screen reader reads on Down.</summary>
    private static string CaretLine(ReadingSurface surface)
    {
        var provider = (ITextProvider)UIElementAutomationPeer.CreatePeerForElement(surface)
            .GetPattern(PatternInterface.Text);
        ITextRangeProvider line = provider.GetSelection()[0].Clone();
        line.ExpandToEnclosingUnit(TextUnit.Line);
        return line.GetText(-1);
    }

    private static string Rendered(A11yEvent spoken) => SlateUniffiMethods.A11yRender(spoken).Text;

    private static List<string> Toggles(ReadingDiagramTests.StageHarness harness) =>
        harness.Announced.OfType<A11yEvent.ReadingCalloutToggled>().Select(Rendered).ToList();

    private static void MoveDown(ReadingSurface surface) =>
        EditingCommands.MoveDownByLine.Execute(null, surface);

    [Fact]
    public void ACalloutsTitleLineReadsTypeStateAndTitle()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-title-line", hosted: true);
            ReadingSurface surface = harness.Surface;
            var expected = new (string Title, string Line)[]
            {
                ("Note callout", "Note callout"),
                ("starts the title", "Tip callout, expanded, Elsewhere starts the title"),
                ("C3 expanded", "Faq callout, expanded, C3 expanded by default"),
                ("C4 collapsed", "Warning callout, collapsed, C4 collapsed by default"),
                ("C5 outer", "Question callout, expanded, C5 outer"),
                ("C5 inner", "Note callout, level 2, collapsed, C5 inner"),
                ("C6 list", "Example callout, expanded, C6 list"),
            };
            var wrong = new List<string>();
            foreach ((string title, string line) in expected)
            {
                surface.CaretPosition = TitleStart(Title(surface, title));
                string read = Spoken(CaretLine(surface));
                if (read != line)
                {
                    wrong.Add($"\"{title}\": the line reads \"{read}\", not \"{line}\"");
                }
            }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
            Assert.DoesNotContain("[!", harness.PatternText(), StringComparison.Ordinal);
        });
    }

    /// <summary>R4: a caret at the end of an untitled callout's line, and one
    /// in an authored title's hidden words, is drawn at the line's height.</summary>
    [Fact]
    public void ACaretAtATitlesEndIsDrawnFullHeight()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-caret-height", hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph body = Paragraphs(surface.Document.Blocks).First(paragraph => TextOf(paragraph) == "Line before C1.");
            double line = body.ContentEnd.GetCharacterRect(LogicalDirection.Backward).Height;
            Assert.True(line > 4, $"premise: a body caret is {line} tall");

            Paragraph untitled = Title(surface, "Note callout");
            surface.CaretPosition = untitled.ContentEnd;
            surface.UpdateLayout();
            double atEnd = surface.CaretPosition.GetCharacterRect(LogicalDirection.Backward).Height;
            Run hidden = Title(surface, "C3 expanded").Inlines.OfType<Run>().First(ReadingSemantics.IsHiddenSpeech);
            surface.CaretPosition = hidden.ContentStart.GetPositionAtOffset(3)!;
            surface.UpdateLayout();
            TextPointer drawn = ReadingDocumentBuilder.VisibleCaretPast(surface.CaretPosition) ?? surface.CaretPosition;
            double inSpeech = drawn.GetCharacterRect(LogicalDirection.Backward).Height;
            Assert.True(atEnd >= line * 0.8, $"the caret at an untitled title's end is {atEnd} tall, a line is {line}");
            Assert.True(inSpeech >= line * 0.8, $"the caret in a title's hidden words is drawn {inSpeech} tall, a line is {line}");
        });
    }

    /// <summary>R18: the title carries no quote style; the body does, and the
    /// callout's box draws the one bar.</summary>
    [Fact]
    public void ACalloutsTitleCarriesNoQuoteStyle()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-quote-style");
            Paragraph title = Title(harness.Surface, "C3 expanded");
            Assert.False(ReadingSemantics.IsQuote(title));
            var section = Assert.IsType<Section>(title.Parent);
            Assert.Equal(3, section.BorderThickness.Left);
            Paragraph body = section.Blocks.OfType<Paragraph>().Single(paragraph => TextOf(paragraph) == "C3 body, open.");
            Assert.True(ReadingSemantics.IsQuote(body));
            Assert.Equal(0, body.BorderThickness.Left);
        });
    }

    [Fact]
    public void AMinusCalloutOpensFolded()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-minus-folded");
            Assert.DoesNotContain("C4 body, folded.", harness.PatternText(), StringComparison.Ordinal);
            Assert.True(CalloutOf(harness.Surface, "C4 collapsed").Folded);
        });
    }

    [Fact]
    public void APlusCalloutOpensExpanded()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-plus-expanded");
            Assert.Contains("C3 body, open.", harness.PatternText(), StringComparison.Ordinal);
            Assert.False(CalloutOf(harness.Surface, "C3 expanded").Folded);
        });
    }

    /// <summary>Design 8 (the owner's answer 6): a folded body is out of the
    /// document, so its text, Select All, copy and the chords pass it.</summary>
    [Fact]
    public void AFoldedBodyIsOutOfTheDocument()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-folded-out", hosted: true);
            ReadingSurface surface = harness.Surface;
            Assert.DoesNotContain("C4 body, folded.", DocumentText(surface), StringComparison.Ordinal);
            surface.SelectAll();
            Assert.DoesNotContain("C4 body", surface.Selection.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(
                surface.LandmarksForTests,
                landmark => landmark.Kind == ReadingLandmarkKind.Heading && landmark.Text == "Heading inside C4");
            Assert.Contains(
                surface.LandmarksForTests,
                landmark => landmark.Kind == ReadingLandmarkKind.Heading && landmark.Text == "Last heading");
        });
    }

    [Fact]
    public void EnterFoldsAndUnfoldsAFoldableCallout()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-enter-folds", hosted: true);
            AssertFoldsAndUnfolds(harness, surface => surface.TryActivateAtCaret());
        });
    }

    /// <summary>R21: Ctrl+Enter on a title does what Enter does.</summary>
    [Fact]
    public void CtrlEnterFoldsAsEnterDoes()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-ctrl-enter-folds", hosted: true);
            AssertFoldsAndUnfolds(harness, surface => surface.TryActivateAtCaret(brailleRequested: true));
        });
    }

    [Fact]
    public void SpaceFoldsAndUnfoldsAFoldableCallout()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-space-folds", hosted: true);
            ReadingSurface surface = harness.Surface;
            Assert.True(surface.Focus(), "premise: the surface takes focus");
            Assert.True(PumpedDispatcher.PumpUntil(() => surface.IsKeyboardFocused), "premise: the surface holds the keys");
            Assert.Equal(ModifierKeys.None, Keyboard.Modifiers);
            AssertFoldsAndUnfolds(harness, PressSpace);
        });
    }

    private static bool PressSpace(ReadingSurface surface)
    {
        var press = new KeyEventArgs(
            Keyboard.PrimaryDevice, PresentationSource.FromVisual(surface)!, 0, Key.Space)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        surface.RaiseEvent(press);
        return press.Handled;
    }

    private static void AssertFoldsAndUnfolds(
        ReadingDiagramTests.StageHarness harness, Func<ReadingSurface, bool> press)
    {
        ReadingSurface surface = harness.Surface;
        surface.CaretPosition = TitleStart(Title(surface, "C3 expanded"));
        harness.Announced.Clear();
        Assert.True(press(surface), "the key did nothing on a foldable title");
        PumpedDispatcher.Drain();
        Assert.Equal(new[] { "Collapsed." }, Toggles(harness));
        Assert.DoesNotContain("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
        Paragraph title = Title(surface, "C3 expanded");
        Assert.Equal(0, TitleStart(title).CompareTo(surface.CaretPosition));
        MoveDown(surface);
        Assert.Equal("Line before C4.", TextOf(surface.CaretPosition.Paragraph!));

        surface.CaretPosition = TitleStart(Title(surface, "C3 expanded"));
        harness.Announced.Clear();
        Assert.True(press(surface), "the key did nothing on a folded title");
        PumpedDispatcher.Drain();
        Assert.Equal(new[] { "Expanded." }, Toggles(harness));
        Assert.Equal(0, TitleStart(Title(surface, "C3 expanded")).CompareTo(surface.CaretPosition));
        MoveDown(surface);
        Assert.Equal("C3 body, open.", TextOf(surface.CaretPosition.Paragraph!));
    }

    /// <summary>R10: the store is the truth. Two presses made with the same
    /// title's callout (its build's state now stale) fold and unfold.</summary>
    [Fact]
    public void TwoQuickPressesFoldAndUnfold()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-two-presses");
            ReadingSurface surface = harness.Surface;
            Paragraph title = Title(surface, "C3 expanded");
            ReadingCallout callout = ReadingSemantics.CalloutOf(title)!;
            harness.Announced.Clear();
            surface.ToggleCallout(callout, title);
            surface.ToggleCallout(callout, title);
            PumpedDispatcher.Drain();
            Assert.Equal(new[] { "Collapsed.", "Expanded." }, Toggles(harness));
            Assert.Contains("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EnterOnALinkInATitleOpensTheLink()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-enter-link");
            ReadingSurface surface = harness.Surface;
            Hyperlink link = Title(surface, "starts the title").Inlines.OfType<Hyperlink>().Single();
            surface.CaretPosition = link.ContentStart.GetPositionAtOffset(2)!;
            harness.Announced.Clear();
            Assert.True(surface.TryActivateAtCaret());
            Assert.Empty(Toggles(harness));
            Assert.Contains("C2 body.", DocumentText(surface), StringComparison.Ordinal);

            // And where the link chord lands on it (one symbol before the
            // link, past the title's visible space).
            var navigator = new ReadingNavigator(surface, _ => { });
            navigator.SetLandmarks(surface.LandmarksForTests);
            surface.CaretPosition = TitleStart(Title(surface, "starts the title"));
            navigator.Move(ReadingLandmarkKind.Link, forward: true);
            harness.Announced.Clear();
            Assert.True(surface.TryActivateAtCaret());
            Assert.Empty(Toggles(harness));
        });
    }

    /// <summary>R19: the title's lead is not "one symbol before a link".</summary>
    [Fact]
    public void EnterAtTheStartOfATitleThatStartsWithALinkFolds()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-enter-lead");
            ReadingSurface surface = harness.Surface;
            // The line's start, and the visible space just before the link
            // (one symbol before it), each read from the current build.
            foreach (bool atSpace in new[] { false, true })
            {
                Paragraph title = Title(surface, "starts the title");
                Run space = title.Inlines.OfType<Run>().Single(run => run.Text == " ");
                surface.CaretPosition = atSpace ? space.ContentStart : TitleStart(title);
                harness.Announced.Clear();
                Assert.True(surface.TryActivateAtCaret(), $"at the space: {atSpace}");
                Assert.Equal(new[] { "Collapsed." }, Toggles(harness));
                title = Title(surface, "starts the title");
                surface.ToggleCallout(ReadingSemantics.CalloutOf(title)!, title);
            }
        });
    }

    [Fact]
    public void EnterOrSpaceOnATitleThatDoesNotFoldDoesNothing()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-no-fold", hosted: true);
            ReadingSurface surface = harness.Surface;
            Assert.True(surface.Focus());
            Assert.True(PumpedDispatcher.PumpUntil(() => surface.IsKeyboardFocused));
            surface.CaretPosition = TitleStart(Title(surface, "Note callout"));
            harness.Announced.Clear();
            Assert.False(surface.TryActivateAtCaret());
            Assert.False(PressSpace(surface));
            Assert.Empty(harness.Announced);
            Assert.Null(UIElementAutomationPeer.CreatePeerForElement(surface).GetChildren()
                .OfType<ReadingCalloutPeer>()
                .FirstOrDefault(peer => peer.GetName() == "Note callout"));
        });
    }

    /// <summary>R13: a click on the arrow folds, as Enter does.</summary>
    [Fact]
    public void AClickOnTheArrowFolds()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-arrow-click", hosted: true);
            ReadingSurface surface = harness.Surface;
            var arrow = (ReadingCalloutArrow)Title(surface, "C3 expanded").Inlines.OfType<InlineUIContainer>()
                .Single(container => container.Child is ReadingCalloutArrow).Child;
            Assert.Equal("▾", arrow.Text);
            harness.Announced.Clear();
            arrow.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent,
            });
            PumpedDispatcher.Drain();
            Assert.Equal(new[] { "Collapsed." }, Toggles(harness));
            Assert.DoesNotContain("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            var folded = (ReadingCalloutArrow)Title(surface, "C3 expanded").Inlines.OfType<InlineUIContainer>()
                .Single(container => container.Child is ReadingCalloutArrow).Child;
            Assert.Equal("▸", folded.Text);
        });
    }

    /// <summary>Spike 2: folding the outer callout hides the inner one, and
    /// the inner keeps its own state through an outer fold and unfold.</summary>
    [Fact]
    public void FoldingTheOuterCalloutHidesTheInner()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-outer-inner");
            ReadingSurface surface = harness.Surface;
            surface.ToggleCallout(CalloutOf(surface, "C5 inner"), Title(surface, "C5 inner"));
            Assert.Contains("C5 inner body.", DocumentText(surface), StringComparison.Ordinal);
            surface.ToggleCallout(CalloutOf(surface, "C5 outer"), Title(surface, "C5 outer"));
            string folded = DocumentText(surface);
            Assert.DoesNotContain("C5 inner", folded, StringComparison.Ordinal);
            Assert.DoesNotContain("C5 outer body", folded, StringComparison.Ordinal);
            Assert.Contains("Line after C5.", folded, StringComparison.Ordinal);
            surface.ToggleCallout(CalloutOf(surface, "C5 outer"), Title(surface, "C5 outer"));
            string open = DocumentText(surface);
            Assert.Contains("C5 inner body.", open, StringComparison.Ordinal);
            Assert.Contains("C5 outer body after the inner.", open, StringComparison.Ordinal);
        });
    }

    /// <summary>The republish rule (AGENTS.md) and the owner's answer 7: a
    /// fold survives a republish, a rescan reload of the tab, and a switch to
    /// the editor and back.</summary>
    [Fact]
    public void FoldStateSurvivesARepublish()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-republish");
            ReadingSurface surface = harness.Surface;
            surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
            surface.ToggleCallout(CalloutOf(surface, "C4 collapsed"), Title(surface, "C4 collapsed"));
            void AssertKept(string after)
            {
                string text = DocumentText(harness.Surface);
                Assert.True(!text.Contains("C3 body, open.", StringComparison.Ordinal), $"{after}: C3 unfolded");
                Assert.True(text.Contains("C4 body, folded.", StringComparison.Ordinal), $"{after}: C4 folded again");
            }

            harness.Model.InvalidateForPrefsChange();
            PumpedDispatcher.Drain();
            AssertKept("a republish");

            harness.Tab.ReplaceItem(harness.Tab.Item);
            surface.Model = harness.Tab.Reading;
            PumpedDispatcher.Drain();
            AssertKept("a rescan reload");

            harness.Tab.ToggleViewMode();
            harness.Tab.ToggleViewMode();
            surface.Model = harness.Tab.Reading;
            PumpedDispatcher.Drain();
            AssertKept("a mode switch");
        });
    }

    [Fact]
    public void FoldStateClearsOnAnInPlaceNavigation()
    {
        RunSta(() =>
        {
            using var harness = Open(
                "cb26-navigation",
                files: new Dictionary<string, byte[]> { ["other.md"] = Encoding.UTF8.GetBytes("# Other\n\nOther note.\n") });
            ReadingSurface surface = harness.Surface;
            WorkspaceItemState item = harness.Tab.Item;
            surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
            Assert.DoesNotContain("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);

            harness.Tab.ReplaceItem(new WorkspaceItemState(WorkspaceItemKind.Markdown, "other.md"));
            harness.Tab.ReplaceItem(item);
            surface.Model = harness.Tab.Reading;
            PumpedDispatcher.Drain();
            Assert.Contains("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void FoldStateResetsWhenTheNoteOpensAgain()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-reopen");
            harness.Surface.ToggleCallout(CalloutOf(harness.Surface, "C3 expanded"), Title(harness.Surface, "C3 expanded"));
            using var reopened = new WorkspaceTabViewModel(
                harness.Session,
                new WorkspaceTabState(Guid.NewGuid(), harness.Tab.Item),
                announce: _ => { },
                startInteractionBackgroundWork: false);
            reopened.ToggleViewMode();
            var surface = new ReadingSurface { Model = reopened.Reading };
            PumpedDispatcher.Drain();
            Assert.Contains("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            Assert.DoesNotContain("C4 body, folded.", DocumentText(surface), StringComparison.Ordinal);
        });
    }

    private static string Filler(int paragraphs, string prefix) =>
        string.Concat(Enumerable.Range(0, paragraphs).Select(index => $"{prefix} {index}.\n\n"));

    /// <summary>R16: a callout straddling block 250 holds its later chunk's
    /// blocks inside its section, and a fold hides the body in both chunks.</summary>
    [Fact]
    public void ACalloutAcrossTheChunkBoundaryKeepsItsBody()
    {
        RunSta(() =>
        {
            string note = Filler(246, "Filler")
                + "> [!faq]+ Straddling\n> Body one.\n>\n> Body two.\n>\n> Body three.\n>\n> Body four.\n>\n> Body five.\n>\n> Body six.\n\nAfter.\n";
            using var harness = Open("cb26-chunk-boundary", note);
            ReadingSurface surface = harness.Surface;
            Paragraph title = Title(surface, "Straddling");
            var section = Assert.IsType<Section>(title.Parent);
            string[] body = section.Blocks.OfType<Paragraph>().Skip(1).Select(TextOf).ToArray();
            Assert.Equal(new[] { "Body one.", "Body two.", "Body three.", "Body four.", "Body five.", "Body six." }, body);
            surface.ToggleCallout(ReadingSemantics.CalloutOf(title)!, title);
            Assert.DoesNotContain("Body", DocumentText(surface), StringComparison.Ordinal);
            Assert.Contains("After.", DocumentText(surface), StringComparison.Ordinal);
        });
    }

    /// <summary>R1 and R12: a fold past block 250, made with the caret in the
    /// body it removes, puts the caret on the title once the title's chunk
    /// arrives (the merge's first chunk does not hold it).</summary>
    [Fact]
    public void AFoldPastBlock250KeepsTheCaretOnTheTitle()
    {
        RunSta(() =>
        {
            string note = Filler(300, "Filler") + "> [!faq]+ Far title\n> Far body, a longer line.\n\nAfter.\n";
            using var harness = Open("cb26-far-fold", note);
            ReadingSurface surface = harness.Surface;
            Paragraph title = Title(surface, "Far title");
            Paragraph body = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph).StartsWith("Far body", StringComparison.Ordinal));
            surface.CaretPosition = PositionIn(body, "longer");
            surface.ToggleCallout(ReadingSemantics.CalloutOf(title)!, title);
            PumpedDispatcher.Drain();
            Assert.DoesNotContain("Far body", DocumentText(surface), StringComparison.Ordinal);
            Assert.Equal(0, TitleStart(Title(surface, "Far title")).CompareTo(surface.CaretPosition));
        });
    }

    /// <summary>F4, found on the way (the red team's R1): a task toggle past
    /// block 250 keeps the caret on the task's line, where main put it at the
    /// first chunk's end.</summary>
    [Fact]
    public void ATaskTogglePastBlock250KeepsTheCaret()
    {
        RunSta(() =>
        {
            string note = Filler(300, "Filler") + "- [ ] the far task\n\nAfter.\n";
            using var harness = Open("cb26-far-task", note);
            ReadingSurface surface = harness.Surface;
            Paragraph task = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph).Contains("the far task", StringComparison.Ordinal));
            surface.CaretPosition = PositionIn(task, "far");
            ReadingContentViewModel model = harness.Model;
            Assert.True(surface.TryToggleTaskAtCaret());
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => harness.Tab.Text.Contains("- [x] the far task", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(30)),
                "the toggle never saved");
            // The edit's re-projection, as the text observer's debounce runs
            // it in the app (this harness starts no observer).
            Assert.Same(model, harness.Tab.Reading);
            model.Refresh();
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => model.ProjectionComplete
                        && Paragraphs(surface.Document.Blocks).Any(paragraph => paragraph.Inlines.OfType<InlineUIContainer>()
                            .Any(container => container.Child is CheckBox { IsChecked: true })),
                    TimeSpan.FromSeconds(30)),
                "the toggle never republished");
            PumpedDispatcher.Drain();
            Assert.Contains("the far task", TextOf(surface.CaretPosition.Paragraph!), StringComparison.Ordinal);
        });
    }

    private static TextPointer PositionIn(Paragraph paragraph, string text)
    {
        foreach (Run run in paragraph.Inlines.OfType<Run>())
        {
            int index = run.Text.IndexOf(text, StringComparison.Ordinal);
            if (index >= 0)
            {
                return run.ContentStart.GetPositionAtOffset(index)!;
            }
        }
        throw new InvalidOperationException($"'{text}' is not in the paragraph");
    }

    /// <summary>R11: two identical callouts in two chunks fold apart.</summary>
    [Fact]
    public void TwoIdenticalCalloutsInTwoChunksFoldApart()
    {
        RunSta(() =>
        {
            const string callout = "> [!faq]+ Same title\n> Same body.\n\n";
            string note = callout + Filler(300, "Filler") + callout + "After.\n";
            using var harness = Open("cb26-identical", note);
            ReadingSurface surface = harness.Surface;
            Paragraph[] titles = Paragraphs(surface.Document.Blocks).Where(paragraph => ReadingSemantics.CalloutOf(paragraph) is not null).ToArray();
            Assert.Equal(2, titles.Length);
            Assert.NotEqual(ReadingSemantics.CalloutOf(titles[0])!.Key, ReadingSemantics.CalloutOf(titles[1])!.Key);
            surface.ToggleCallout(ReadingSemantics.CalloutOf(titles[1])!, titles[1]);
            int bodies = Regex.Matches(DocumentText(surface), "Same body").Count;
            Assert.Equal(1, bodies);
            Paragraph first = Paragraphs(surface.Document.Blocks).First(paragraph => ReadingSemantics.CalloutOf(paragraph) is not null);
            Assert.False(ReadingSemantics.CalloutOf(first)!.Folded);
        });
    }

    /// <summary>R3: a list after a callout that ends in a list is its own list.</summary>
    [Fact]
    public void AListAfterACalloutThatEndsInAListIsItsOwnList()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-list-after");
            ReadingSurface surface = harness.Surface;
            var section = (Section)Title(surface, "C6 list").Parent;
            var inside = section.Blocks.OfType<System.Windows.Documents.List>().Single();
            Assert.Equal(2, inside.ListItems.Count);
            var after = surface.Document.Blocks.OfType<System.Windows.Documents.List>().Single();
            Assert.Equal(
                new[] { "after one", "after two" },
                after.ListItems.Select(item => TextOf(item.Blocks.FirstBlock).Replace("\u2022", string.Empty, StringComparison.Ordinal).Trim()).ToArray());
        });
    }

    /// <summary>R2: a diagram inside a callout lands, open and after an unfold.</summary>
    [Fact]
    public void ADiagramInsideACalloutLands()
    {
        RunSta(() =>
        {
            string note = "> [!example]+ With a diagram\n> Before.\n>\n> ```mermaid\n> flowchart LR\n> A --> B\n> ```\n\nAfter.\n";
            using var harness = Open("cb26-diagram", note);
            ReadingSurface surface = harness.Surface;
            harness.Land();
            Assert.DoesNotContain("Diagram, rendering", DocumentText(surface), StringComparison.Ordinal);
            Paragraph title = Title(surface, "With a diagram");
            surface.ToggleCallout(ReadingSemantics.CalloutOf(title)!, title);
            title = Title(surface, "With a diagram");
            surface.ToggleCallout(ReadingSemantics.CalloutOf(title)!, title);
            PumpedDispatcher.Drain();
            Assert.DoesNotContain("Diagram, rendering", DocumentText(surface), StringComparison.Ordinal);
            var section = (Section)Title(surface, "With a diagram").Parent;
            Assert.Contains(
                section.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines.OfType<InlineUIContainer>()),
                container => container.Child is ReadingDiagramElement { Content: ReadingDiagramImage });
        });
    }

    /// <summary>R12: folding an inner callout through its element, with the
    /// caret after it in the outer body, keeps the caret where it was.</summary>
    [Fact]
    public void FoldingAnInnerCalloutThroughItsPeerWithTheCaretAfterItKeepsTheCaret()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-peer-caret", hosted: true);
            ReadingSurface surface = harness.Surface;
            surface.ToggleCallout(CalloutOf(surface, "C5 inner"), Title(surface, "C5 inner"));
            Paragraph after = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "C5 outer body after the inner.");
            surface.CaretPosition = PositionIn(after, "after");
            ReadingCalloutPeer peer = CalloutPeers(surface).Single(candidate => candidate.GetName().Contains("C5 inner", StringComparison.Ordinal));
            ((IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse)).Collapse();
            PumpedDispatcher.Drain();
            Assert.Equal("C5 outer body after the inner.", TextOf(surface.CaretPosition.Paragraph!));
            Assert.StartsWith("after", surface.CaretPosition.GetTextInRun(LogicalDirection.Forward), StringComparison.Ordinal);
        });
    }

    private static ReadingCalloutPeer[] CalloutPeers(ReadingSurface surface) =>
        UIElementAutomationPeer.CreatePeerForElement(surface).GetChildren().OfType<ReadingCalloutPeer>().ToArray();

    [Fact]
    public void TheCalloutChordLandsTitleFirst()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-chord-lands", hosted: true);
            ReadingSurface surface = harness.Surface;
            var announced = new List<A11yEvent>();
            var navigator = new ReadingNavigator(surface, announced.Add);
            navigator.SetLandmarks(surface.LandmarksForTests);
            surface.CaretPosition = surface.Document.ContentStart;
            navigator.Move(ReadingLandmarkKind.Callout, forward: true);
            navigator.Move(ReadingLandmarkKind.Callout, forward: true);
            navigator.Move(ReadingLandmarkKind.Callout, forward: true);
            navigator.Move(ReadingLandmarkKind.Callout, forward: true);
            Assert.Equal(
                new[]
                {
                    "Note callout.",
                    "Elsewhere starts the title, tip callout, expanded.",
                    "C3 expanded by default, faq callout, expanded.",
                    "C4 collapsed by default, warning callout, collapsed.",
                },
                announced.Select(Rendered).ToArray());
            Assert.Equal(0, TitleStart(Title(surface, "C4 collapsed")).CompareTo(surface.CaretPosition));
        });
    }

    [Fact]
    public void TheCalloutChordSaysNoNextCallout()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-chord-miss", hosted: true);
            ReadingSurface surface = harness.Surface;
            var announced = new List<A11yEvent>();
            var navigator = new ReadingNavigator(surface, announced.Add);
            navigator.SetLandmarks(surface.LandmarksForTests);
            surface.CaretPosition = surface.Document.ContentEnd;
            navigator.Move(ReadingLandmarkKind.Callout, forward: true);
            surface.CaretPosition = surface.Document.ContentStart;
            navigator.Move(ReadingLandmarkKind.Callout, forward: false);
            Assert.Equal(new[] { "No next callout.", "No previous callout." }, announced.Select(Rendered).ToArray());
        });
    }

    [Fact]
    public void TheCalloutChordSkipsACalloutInsideAFoldedOne()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-chord-skips", hosted: true);
            ReadingSurface surface = harness.Surface;
            surface.ToggleCallout(CalloutOf(surface, "C5 outer"), Title(surface, "C5 outer"));
            Assert.DoesNotContain(
                surface.LandmarksForTests,
                landmark => landmark.Kind == ReadingLandmarkKind.Callout && landmark.Text.Contains("C5 inner", StringComparison.Ordinal));
            var announced = new List<A11yEvent>();
            var navigator = new ReadingNavigator(surface, announced.Add);
            navigator.SetLandmarks(surface.LandmarksForTests);
            surface.CaretPosition = TitleStart(Title(surface, "C5 outer"));
            navigator.Move(ReadingLandmarkKind.Callout, forward: true);
            Assert.Equal("C6 list, example callout, expanded.", Rendered(Assert.Single(announced)));
        });
    }

    /// <summary>Design 4: a foldable callout's element answers its state from
    /// the store, its bounds are the title line's, Expand, Collapse and
    /// Invoke fold and post the sentence, the keys stay on the surface, and a
    /// fold with the caret in the body moves it to the title; a callout that
    /// does not fold has no element.</summary>
    [Fact]
    public void TheCalloutPeerFolds()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-peer", hosted: true);
            ReadingSurface surface = harness.Surface;
            Assert.True(surface.Focus());
            Assert.True(PumpedDispatcher.PumpUntil(() => surface.IsKeyboardFocused));
            ReadingCalloutPeer[] peers = CalloutPeers(surface);
            Assert.DoesNotContain(peers, peer => peer.GetName() == "Note callout");
            ReadingCalloutPeer peer = peers.Single(candidate => candidate.GetName() == "Faq callout, C3 expanded by default");
            Assert.Equal(AutomationControlType.Group, peer.GetAutomationControlType());
            Assert.Equal("callout", peer.GetLocalizedControlType());
            var expand = (IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse);
            Assert.Equal(ExpandCollapseState.Expanded, expand.ExpandCollapseState);
            Rect bounds = peer.GetBoundingRectangle();
            Assert.True(bounds.Height > 0 && bounds.Height < 80, $"the element's bounds are {bounds}, not one line");

            Paragraph body = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "C3 body, open.");
            surface.CaretPosition = PositionIn(body, "open");
            harness.Announced.Clear();
            expand.Collapse();
            PumpedDispatcher.Drain();
            Assert.Equal(new[] { "Collapsed." }, Toggles(harness));
            Assert.Equal(0, TitleStart(Title(surface, "C3 expanded")).CompareTo(surface.CaretPosition));
            Assert.Equal(ExpandCollapseState.Collapsed, expand.ExpandCollapseState);
            Assert.True(surface.IsKeyboardFocused, "the fold moved the keys off the surface");

            peer = CalloutPeers(surface).Single(candidate => candidate.GetName() == "Faq callout, C3 expanded by default");
            harness.Announced.Clear();
            ((IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse)).Expand();
            PumpedDispatcher.Drain();
            peer = CalloutPeers(surface).Single(candidate => candidate.GetName() == "Faq callout, C3 expanded by default");
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            PumpedDispatcher.Drain();
            Assert.Equal(new[] { "Expanded.", "Collapsed." }, Toggles(harness));
            Assert.True(surface.IsKeyboardFocused);
        });
    }

    /// <summary>Call 6: copying a title line carries its visible text, with no
    /// arrow and no hidden words.</summary>
    [Fact]
    public void CopyingATitleLineCarriesItsVisibleText()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-copy", "> [!warning]- Careful\n> Body.\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph title = Title(surface, "Careful");
            surface.Selection.Select(title.ContentStart, title.ContentEnd);
            string copied = surface.CopyTextOf(surface.Selection.Start, surface.Selection.End) ?? string.Empty;
            Assert.Equal("Warning Careful", Spoken(copied));
            Assert.DoesNotContain("▾", copied, StringComparison.Ordinal);
            Assert.DoesNotContain("▸", copied, StringComparison.Ordinal);
            Assert.DoesNotContain("callout", copied, StringComparison.Ordinal);
        });
    }
}
