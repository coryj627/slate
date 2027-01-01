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
/// title, a reader moves to it with Ctrl+Alt+O and folds one marked + or -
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

    /// <summary>Plan 47 CB-46 PR 46-25 (#1955, the reading fence of
    /// 7080803604.8): Space or Enter held on a callout's title, with Shift let
    /// go during the hold, folds nothing, and a fresh press after the hold
    /// folds once. The reading view's caret keys ask
    /// the keyboard whether the key is held (HeldKey), not WPF's IsRepeat,
    /// which another key's key-up ends while the key is still down. The keys
    /// come as the keyboard sends them (HeldKeys). TemplateFlowHeldEnterTests'
    /// AHeldEnterStaysHeldWhenAnotherKeyIsLetGo, for the reading view.</summary>
    [Theory]
    [InlineData(Key.Space)]
    [InlineData(Key.Enter)]
    public void AKeyHeldOnATitleFoldsNothingWhenAnotherKeyIsLetGo(Key key)
    {
        RunSta(() =>
        {
            using var harness = Open($"cb46-held-{key}", hosted: true);
            ReadingSurface surface = harness.Surface;
            Window window = Window.GetWindow(surface)!;
            // As the shell's window does: every key passes the held-key rule on its way.
            window.PreviewKeyDown += (_, e) => HeldKey.Saw(e);
            window.PreviewKeyUp += (_, e) => HeldKey.Saw(e);
            Assert.True(surface.Focus(), "premise: the surface takes focus");
            Assert.True(PumpedDispatcher.PumpUntil(() => surface.IsKeyboardFocused), "premise: the surface holds the keys");
            surface.CaretPosition = TitleStart(Title(surface, "C3 expanded"));
            harness.Announced.Clear();

            // With Shift down the caret keys fold nothing. Keyboard.Modifiers reads Shift
            // from the thread's key state, which a posted key leaves as it was.
            CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Shift, () =>
            {
                HeldKeys.Down(window, Key.LeftShift, held: false);
                HeldKeys.Down(window, key, held: false);
                HeldKeys.Down(window, key, held: true);
            });
            Assert.True(Toggles(harness).Count == 0, $"premise: Shift+{key} folded or unfolded the callout");
            HeldKeys.Up(window, Key.LeftShift);
            HeldKeys.Down(window, key, held: true);
            HeldKeys.Down(window, key, held: true);
            HeldKeys.Up(window, key);
            PumpedDispatcher.Drain();

            Assert.True(Toggles(harness).Count == 0, $"a held {key}'s repeats after Shift was let go said {string.Join(", ", Toggles(harness))}");
            Assert.False(CalloutOf(surface, "C3 expanded").Folded);

            // The control: a fresh press after the hold folds, once, so the
            // fence holds back the hold's repeats and not every posted key.
            HeldKeys.Down(window, key, held: false);
            HeldKeys.Up(window, key);
            PumpedDispatcher.Drain();
            Assert.Equal(new[] { "Collapsed." }, Toggles(harness));
            Assert.True(CalloutOf(surface, "C3 expanded").Folded, $"a fresh {key} after the hold did not fold the callout");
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
    /// title's callout (its build's state now stale) fold and unfold, the
    /// second made while the first one's rebuild is still streaming its later
    /// chunks (the red team's fact weakness): the document ends unfolded, once.</summary>
    [Fact]
    public void TwoQuickPressesFoldAndUnfold()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-two-presses", "> [!faq]+ Pressed twice\n> Pressed body.\n\n" + Filler(300, "Filler"));
            ReadingSurface surface = harness.Surface;
            Paragraph title = Title(surface, "Pressed twice");
            ReadingCallout callout = ReadingSemantics.CalloutOf(title)!;
            harness.Announced.Clear();
            bool pressed = false;
            void SecondPress(FlowDocument _)
            {
                if (!pressed)
                {
                    pressed = true;
                    surface.ToggleCallout(callout, title);
                }
            }
            harness.Model.BlocksAppended += SecondPress;
            surface.ToggleCallout(callout, title);
            harness.Model.BlocksAppended -= SecondPress;
            PumpedDispatcher.Drain();
            Assert.True(pressed, "premise: the second press came while the first rebuild streamed");
            Assert.Equal(new[] { "Collapsed.", "Expanded." }, Toggles(harness));
            string text = DocumentText(surface);
            Assert.Contains("Pressed body.", text, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(text, "Filler 299\\."));
        });
    }

    /// <summary>The red team's M1: a fold made while a refresh is in flight
    /// that ends in a memo hit (it builds nothing) still folds the document.</summary>
    [Fact]
    public void AFoldDuringARefreshThatEndsInAMemoHitFolds()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-memo-fold");
            ReadingSurface surface = harness.Surface;
            bool folded = false;
            harness.Model.FetchStageHookForTests = _ =>
            {
                if (!folded)
                {
                    folded = true;
                    surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
                }
            };
            harness.Announced.Clear();
            harness.Model.Refresh();
            harness.Model.FetchStageHookForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(folded, "premise: the fold came during the refresh");
            Assert.Equal(new[] { "Collapsed." }, Toggles(harness));
            Assert.DoesNotContain("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
        });
    }

    /// <summary>The red team's M1: a fold of a callout in the first chunk,
    /// made while a refresh streams its later chunks, folds the document.</summary>
    [Fact]
    public void AFoldOfAChunkOneCalloutWhileLaterChunksStreamFolds()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-stream-fold", "> [!faq]+ Early\n> Early body.\n\n" + Filler(300, "Filler"));
            ReadingSurface surface = harness.Surface;
            bool folded = false;
            void Fold(FlowDocument _)
            {
                if (!folded)
                {
                    folded = true;
                    surface.ToggleCallout(CalloutOf(surface, "Early"), Title(surface, "Early"));
                }
            }
            harness.Model.BlocksAppended += Fold;
            harness.Model.InvalidateForPrefsChange();
            harness.Model.BlocksAppended -= Fold;
            PumpedDispatcher.Drain();
            Assert.True(folded, "premise: the fold came while the refresh streamed");
            Assert.DoesNotContain("Early body.", DocumentText(surface), StringComparison.Ordinal);
            Assert.True(CalloutOf(surface, "Early").Folded);
        });
    }

    /// <summary>The red team's m2: a fold in a note past the 2,000-block
    /// ceiling says "Collapsed." alone, not the degraded notice again.</summary>
    [Fact]
    public void AFoldInADegradedNoteSaysOnlyCollapsed()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-degraded-fold", "> [!faq]+ Degraded\n> Degraded body.\n\n" + Filler(2100, "Filler"));
            ReadingSurface surface = harness.Surface;
            harness.Announced.Clear();
            surface.ToggleCallout(CalloutOf(surface, "Degraded"), Title(surface, "Degraded"));
            PumpedDispatcher.Drain();
            Assert.Equal(new[] { "Collapsed." }, harness.Announced.Select(Rendered).ToArray());
        });
    }

    /// <summary>The red team's M1 at the degraded exit: a fold made while a
    /// refresh of a note past the 2,000-block ceiling streams its later
    /// chunks folds the document once the refresh settles.</summary>
    [Fact]
    public void AFoldDuringARefreshOfADegradedNoteFolds()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-degraded-stream-fold", "> [!faq]+ Degraded early\n> Degraded early body.\n\n" + Filler(2100, "Filler"));
            ReadingSurface surface = harness.Surface;
            bool folded = false;
            void Fold(FlowDocument _)
            {
                if (!folded)
                {
                    folded = true;
                    surface.ToggleCallout(CalloutOf(surface, "Degraded early"), Title(surface, "Degraded early"));
                }
            }
            harness.Model.BlocksAppended += Fold;
            harness.Model.InvalidateForPrefsChange();
            harness.Model.BlocksAppended -= Fold;
            PumpedDispatcher.Drain();
            Assert.True(folded, "premise: the fold came while the refresh streamed");
            Assert.DoesNotContain("Degraded early body.", DocumentText(surface), StringComparison.Ordinal);
            Assert.True(CalloutOf(surface, "Degraded early").Folded);
            Assert.Equal(new[] { "Collapsed." }, Toggles(harness));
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

    /// <summary>R13: a click on the arrow folds, as Enter does. The press is
    /// the arrow's on every desktop; the fold needs the mouse capture, which
    /// a hosted desktop may refuse (#1680), so the click is measured only
    /// where this desktop grants an element in the window the capture.</summary>
    [Fact]
    public void AClickOnTheArrowFolds()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-arrow-click", hosted: true);
            ReadingSurface surface = harness.Surface;
            bool captureGranted = ThisDesktopGrantsTheMouseCapture(surface);
            var arrow = (ReadingCalloutArrow)Title(surface, "C3 expanded").Inlines.OfType<InlineUIContainer>()
                .Single(container => container.Child is ReadingCalloutArrow).Child;
            Assert.Equal("▾", arrow.Text);
            harness.Announced.Clear();
            // The red team's B1: the press goes through the routing, as a real
            // one does, bubbling from the arrow to the surface, whose text
            // editor would take it; the arrow takes it, and holds the capture,
            // so the release comes to it.
            var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = Mouse.MouseDownEvent,
            };
            arrow.RaiseEvent(press);
            Assert.True(press.Handled, "the arrow did not take the press, so the surface's text editor would");
            if (!captureGranted)
            {
                Assert.Skip("this desktop refused the mouse capture (#1680), so the arrow's click was not measured on it");
            }
            Assert.Same(arrow, Mouse.Captured);
            arrow.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = Mouse.MouseUpEvent,
            });
            PumpedDispatcher.Drain();
            Assert.Null(Mouse.Captured);
            Assert.Equal(new[] { "Collapsed." }, Toggles(harness));
            Assert.DoesNotContain("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            var folded = (ReadingCalloutArrow)Title(surface, "C3 expanded").Inlines.OfType<InlineUIContainer>()
                .Single(container => container.Child is ReadingCalloutArrow).Child;
            Assert.Equal("▸", folded.Text);
        });
    }

    /// <summary>#1680: whether this desktop gives an element in the harness's
    /// window the mouse capture at all, measured on a throwaway element hosted
    /// in the surface's document as the arrow is, then released and
    /// removed.</summary>
    private static bool ThisDesktopGrantsTheMouseCapture(ReadingSurface surface)
    {
        var probe = new Border { Width = 8, Height = 8 };
        var holder = new BlockUIContainer(probe);
        surface.Document.Blocks.Add(holder);
        try
        {
            surface.UpdateLayout();
            bool granted = probe.CaptureMouse() && ReferenceEquals(Mouse.Captured, probe);
            probe.ReleaseMouseCapture();
            return granted;
        }
        finally
        {
            surface.Document.Blocks.Remove(holder);
            surface.UpdateLayout();
        }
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

    /// <summary>The note with an embed whose target can change, for the
    /// dependency refresh (a republish with no text change).</summary>
    private const string EmbedNote = CalloutNote + "\n![[target]]\n";

    private static readonly IReadOnlyDictionary<string, byte[]> EmbedFiles = new Dictionary<string, byte[]>
    {
        ["target.md"] = Encoding.UTF8.GetBytes("# Target\n\nOriginal target body.\n"),
        ["other.md"] = Encoding.UTF8.GetBytes("# Other\n\nOther note.\n"),
    };

    /// <summary>Changes the note's text elsewhere (the line before C1) and
    /// re-projects, as the text observer's debounce does in the app.</summary>
    private static void EditElsewhere(ReadingDiagramTests.StageHarness harness, string mark)
    {
        string text = harness.Tab.Text;
        int at = text.IndexOf("Line before C1.", StringComparison.Ordinal) + "Line before C1".Length;
        harness.Tab.EditorDocument!.Replace(at, 0, mark);
        harness.Model.Refresh();
        PumpedDispatcher.Drain();
        Assert.Contains(mark, DocumentText(harness.Surface), StringComparison.Ordinal);
    }

    /// <summary>Plan 47 CB-46 46-73: inserts <paramref name="inserted"/> into
    /// the note's text at <paramref name="at"/> and re-projects, as the text
    /// observer's debounce does in the app.</summary>
    private static void EditAt(ReadingDiagramTests.StageHarness harness, int at, string inserted, string shown)
    {
        harness.Tab.EditorDocument!.Replace(at, 0, inserted);
        harness.Model.Refresh();
        PumpedDispatcher.Drain();
        Assert.Contains(shown, DocumentText(harness.Surface), StringComparison.Ordinal);
    }

    /// <summary>Plan 47 CB-46 46-73: replaces the first <paramref name="old"/>
    /// in the note's text with <paramref name="replacement"/> and re-projects;
    /// with <paramref name="refresh"/> false the edit waits for the next
    /// re-projection, so several edits land in one build.</summary>
    private static void Rewrite(ReadingDiagramTests.StageHarness harness, string old, string replacement, bool refresh = true)
    {
        int at = harness.Tab.Text.IndexOf(old, StringComparison.Ordinal);
        Assert.True(at >= 0, $"premise: the note holds \"{old}\"");
        harness.Tab.EditorDocument!.Replace(at, old.Length, replacement);
        if (refresh)
        {
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
        }
    }

    /// <summary>Plan 47 CB-46 46-73: three callouts of one type and fold
    /// marker, as in the owner's walks.</summary>
    private const string WalkCallouts =
        "> [!faq]+ Alpha\n> Alpha body.\n\n"
        + "> [!faq]+ Bravo\n> Bravo body.\n\n"
        + "> [!faq]+ Charlie\n> Charlie body.\n\n";

    private const string WalkNote = "# Walk\n\nLine before.\n\n" + WalkCallouts + "Line after.\n";

    /// <summary>The callout the author adds at the top in the owner's first
    /// walk.</summary>
    private const string NewCallout = "> [!faq]+ New\n> New body.\n\n";

    /// <summary>Folds or unfolds the callout whose title holds
    /// <paramref name="title"/>, as Enter on its title does.</summary>
    private static void Toggle(ReadingSurface surface, string title)
    {
        surface.ToggleCallout(CalloutOf(surface, title), Title(surface, title));
        PumpedDispatcher.Drain();
    }

    /// <summary>Asserts which callouts show folded after
    /// <paramref name="after"/>: a folded callout's title says so and its
    /// body is not built; an open one's title says open and its body is
    /// shown.</summary>
    private static void AssertFolds(ReadingSurface surface, string after, params (string Title, string Body, bool Folded)[] expected)
    {
        string text = DocumentText(surface);
        var wrong = new List<string>();
        foreach ((string title, string body, bool folded) in expected)
        {
            if (CalloutOf(surface, title).Folded != folded
                || text.Contains(body, StringComparison.Ordinal) == folded)
            {
                wrong.Add($"\"{title}\" is not {(folded ? "folded" : "open")}");
            }
        }
        Assert.True(wrong.Count == 0, $"{after}: {string.Join("; ", wrong)}");
    }

    /// <summary>Plan 47 CB-46 46-73 (#1955, 7269240331 point 1), the owner's
    /// first walk: the reader folds Bravo of three faq callouts and the
    /// author adds a faq callout at the top. Bravo stays folded and the rest
    /// stay open; when Bravo's title is then edited, its fold stays with
    /// it.</summary>
    [Fact]
    public void ACalloutAddedAboveLeavesTheFoldOnItsCallout()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-added-above", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            AssertFolds(
                surface,
                "premise: the reader folded Bravo",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            EditAt(harness, harness.Tab.Text.IndexOf("> [!faq]+ Alpha", StringComparison.Ordinal), NewCallout, "New body.");
            AssertFolds(
                surface,
                "a callout added at the top",
                ("New", "New body.", false), ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised");
            AssertFolds(
                surface,
                "then Bravo's title edited",
                ("New", "New body.", false), ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", true), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73, the owner's second walk: the reader folds
    /// Bravo and the author edits its title. The fold stays: the title line
    /// reads "Faq callout, collapsed, Bravo, revised", and the store keeps
    /// the callout's key.</summary>
    [Fact]
    public void ATitleEditKeepsTheCalloutsFold()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-title-edit", WalkNote, hosted: true);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            string key = CalloutOf(surface, "Bravo").Key;
            Assert.True(harness.Tab.CalloutFoldChoice(key) == true, "premise: the store holds the reader's fold");

            Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised");
            AssertFolds(
                surface,
                "Bravo's title edited",
                ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", true), ("Charlie", "Charlie body.", false));
            Assert.Equal(key, CalloutOf(surface, "Bravo, revised").Key);
            surface.CaretPosition = TitleStart(Title(surface, "Bravo, revised"));
            Assert.Equal("Faq callout, collapsed, Bravo, revised", Spoken(CaretLine(surface)));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a callout whose type or fold marker
    /// changes is new, so it starts at its authored marker even when the
    /// reader folded or opened it: the tip callout Alpha, folded, changed
    /// to faq opens, and Charlie, which the reader folded and opened again,
    /// starts folded when its marker becomes <c>-</c>. The other callouts
    /// keep their folds, through a title edit after.</summary>
    [Fact]
    public void ATypeOrMarkerChangeStartsThatCalloutAtItsMarker()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-type-marker", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");

            Rewrite(harness, "> [!faq]+ Alpha", "> [!tip]+ Alpha");
            AssertFolds(
                surface,
                "Alpha's type changed",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            Toggle(surface, "Alpha");
            AssertFolds(
                surface,
                "premise: the reader folded the tip callout Alpha",
                ("Alpha", "Alpha body.", true), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));
            Rewrite(harness, "> [!tip]+ Alpha", "> [!faq]+ Alpha");
            AssertFolds(
                surface,
                "the folded tip callout Alpha changed to faq",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            Toggle(surface, "Charlie");
            Toggle(surface, "Charlie");
            Assert.True(
                harness.Tab.CalloutFoldChoice(CalloutOf(surface, "Charlie").Key) == false,
                "premise: the store holds the reader's choice to keep Charlie open");
            Rewrite(harness, "> [!faq]+ Charlie", "> [!faq]- Charlie");
            AssertFolds(
                surface,
                "Charlie, which the reader opened, changed to the - marker",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", true));

            Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised");
            AssertFolds(
                surface,
                "then Bravo's title edited",
                ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", true), ("Charlie", "Charlie body.", true));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a change that rewrites every rendered
    /// title of one type and marker in one build, as a citation style that
    /// changes how a cited title reads does, keeps each fold on its callout:
    /// the callouts left over with one type and marker pair by their close
    /// titles. Their bodies, which the change leaves alone, would pair them
    /// where no title stayed close, as when a title is only a
    /// citation.</summary>
    [Fact]
    public void EveryTitleOfOneKindRewrittenInOneBuildKeepsTheFolds()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-every-title", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            foreach (string name in new[] { "Alpha", "Bravo", "Charlie" })
            {
                Rewrite(harness, $"> [!faq]+ {name}\n", $"> [!faq]+ {name} (Smith 2024)\n", refresh: false);
            }
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            AssertFolds(
                surface,
                "every title rewritten in one build",
                ("Alpha (Smith 2024)", "Alpha body.", false), ("Bravo (Smith 2024)", "Bravo body.", true), ("Charlie (Smith 2024)", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a callout moved down the note keeps its
    /// fold, through a title edit after.</summary>
    [Fact]
    public void ACalloutMovedDownTheNoteKeepsItsFold()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-moved", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            const string bravo = "> [!faq]+ Bravo\n> Bravo body.\n\n";
            Rewrite(harness, bravo, string.Empty, refresh: false);
            Rewrite(harness, "Line after.", bravo + "Line after.");
            string text = DocumentText(surface);
            Assert.True(
                text.IndexOf("Charlie", StringComparison.Ordinal) < text.IndexOf("Bravo", StringComparison.Ordinal),
                "premise: Bravo now stands below Charlie");
            AssertFolds(
                surface,
                "Bravo moved below Charlie",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised");
            AssertFolds(
                surface,
                "then Bravo's title edited",
                ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", true), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: of two callouts with one type, marker and
    /// title, the folded second stays folded through an edit elsewhere, and
    /// keeps its fold when its own title is then edited; the first stays
    /// open throughout.</summary>
    [Fact]
    public void TheSecondOfTwoIdenticalCalloutsKeepsItsFoldThroughATitleEdit()
    {
        RunSta(() =>
        {
            const string note = "# Same\n\nLine before.\n\n> [!faq]+ Same\n> Same body one.\n\n> [!faq]+ Same\n> Same body two.\n\nLine after.\n";
            using var harness = Open("cb46-73-identical", note);
            ReadingSurface surface = harness.Surface;
            Paragraph[] titles = Paragraphs(surface.Document.Blocks).Where(paragraph => ReadingSemantics.CalloutOf(paragraph) is not null).ToArray();
            Assert.True(titles.Length == 2, "premise: the note shows two callouts");
            surface.ToggleCallout(ReadingSemantics.CalloutOf(titles[1])!, titles[1]);
            PumpedDispatcher.Drain();

            Rewrite(harness, "Line before.", "Line before, edited.");
            string text = DocumentText(surface);
            Assert.True(
                text.Contains("Same body one.", StringComparison.Ordinal) && !text.Contains("Same body two.", StringComparison.Ordinal),
                "an edit elsewhere: the second is not the one folded");

            Rewrite(harness, "> [!faq]+ Same\n> Same body two.", "> [!faq]+ Same, revised\n> Same body two.");
            text = DocumentText(surface);
            Assert.True(text.Contains("Same body one.", StringComparison.Ordinal), "the second's title edited: the first is folded");
            Assert.True(CalloutOf(surface, "Same, revised").Folded, "the second's title edited: the second lost its fold");
            Assert.DoesNotContain("Same body two.", text, StringComparison.Ordinal);
        });
    }

    /// <summary>Plan 47 CB-46 46-73: the tab keeps the callouts its last
    /// build showed across a rescan reload, which replaces its reading model,
    /// so a fold made before an insertion and the reload stays with its
    /// callout through a title edit after them.</summary>
    [Fact]
    public void ARescanReloadBetweenEditsKeepsTheFoldOnItsCallout()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-rescan", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            EditAt(harness, harness.Tab.Text.IndexOf("> [!faq]+ Alpha", StringComparison.Ordinal), NewCallout, "New body.");
            Assert.True(harness.Tab.Save(), "premise: the edit saves");
            ReadingContentViewModel before = harness.Model;
            harness.Tab.ReplaceItem(harness.Tab.Item);
            surface.Model = harness.Tab.Reading;
            PumpedDispatcher.Drain();
            Assert.True(!ReferenceEquals(before, harness.Tab.Reading), "premise: the reload replaced the tab's reading model");
            AssertFolds(
                surface,
                "a rescan reload",
                ("New", "New body.", false), ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised");
            AssertFolds(
                surface,
                "then Bravo's title edited",
                ("New", "New body.", false), ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", true), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: callouts past block 250, which a later
    /// chunk builds, keep their folds when a callout is added in the first
    /// chunk and a title is then edited: the match runs once over the whole
    /// projection.</summary>
    [Fact]
    public void ACalloutInALaterChunkKeepsItsFold()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-later-chunk", "# Long\n\n" + Filler(300, "Filler") + WalkCallouts + "Line after.\n");
            ReadingSurface surface = harness.Surface;
            Paragraph bravo = Title(surface, "Bravo");
            Assert.True(
                Paragraphs(surface.Document.Blocks).TakeWhile(paragraph => !ReferenceEquals(paragraph, bravo)).Count() > 250,
                "premise: Bravo stands past block 250");
            Toggle(surface, "Bravo");

            EditAt(harness, harness.Tab.Text.IndexOf("Filler 0.", StringComparison.Ordinal), NewCallout, "New body.");
            AssertFolds(
                surface,
                "a callout added in the first chunk",
                ("New", "New body.", false), ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised");
            AssertFolds(
                surface,
                "then Bravo's title edited",
                ("New", "New body.", false), ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", true), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a folded callout that paragraphs added
    /// above push past the 2,000-block render limit comes back folded when
    /// they are removed, as it did when the key held the title: the build
    /// past the limit drops it, and a completed build keeps the callouts it
    /// dropped that the reader folded or opened. Its fold then stays through
    /// a title edit.</summary>
    [Fact]
    public void ACalloutPushedPastTheRenderLimitAndBackKeepsItsFold()
    {
        RunSta(() =>
        {
            int under = ReadingContentViewModel.MaximumRenderedBlocks - 50;
            using var harness = Open("cb46-73-render-limit", "# Long\n\n" + Filler(under, "Filler") + WalkCallouts + "Line after.\n");
            ReadingSurface surface = harness.Surface;
            Assert.True(
                DocumentText(surface).Contains("Line after.", StringComparison.Ordinal),
                "premise: the note's last line is shown, so the note is under the render limit");
            Toggle(surface, "Bravo");
            AssertFolds(
                surface,
                "premise: the reader folded Bravo",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            string pushed = Filler(100, "Pushed");
            EditAt(harness, harness.Tab.Text.IndexOf("Filler 0.", StringComparison.Ordinal), pushed, "Pushed 0.");
            Assert.True(
                !DocumentText(surface).Contains("Bravo", StringComparison.Ordinal),
                "premise: past the render limit, the build shows no Bravo");

            Rewrite(harness, pushed, string.Empty);
            AssertFolds(
                surface,
                "the paragraphs above removed",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised");
            AssertFolds(
                surface,
                "then Bravo's title edited",
                ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", true), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a callout element a client holds from a
    /// build before a callout was added above and the callout's title was
    /// edited still folds its own callout, whose key it still holds.</summary>
    [Fact]
    public void AHeldCalloutElementFoldsItsCalloutAfterAnInsertionAndATitleEdit()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-held", WalkNote);
            ReadingSurface surface = harness.Surface;
            ReadingCalloutPeer peer = CalloutPeers(surface).Single(candidate => candidate.GetName() == "Faq callout, Bravo");
            EditAt(harness, harness.Tab.Text.IndexOf("> [!faq]+ Alpha", StringComparison.Ordinal), NewCallout, "New body.");
            Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised");
            AssertFolds(
                surface,
                "premise: nothing is folded before the held element's Collapse",
                ("New", "New body.", false), ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", false), ("Charlie", "Charlie body.", false));

            ((IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse)).Collapse();
            PumpedDispatcher.Drain();
            AssertFolds(
                surface,
                "the held element's Collapse",
                ("New", "New body.", false), ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", true), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: the match counts callouts in the order
    /// the build meets them: a callout inside a folded callout counts while
    /// hidden, and an embedded note's callout builds none. A fold after them
    /// stays on its callout when the outer callout opens, and through its own
    /// title edit.</summary>
    [Fact]
    public void TheMatchCountsCalloutsAsTheBuildMeetsThem()
    {
        RunSta(() =>
        {
            const string note = "# Order\n\n![[inner]]\n\n"
                + "> [!faq]- Outer\n> Outer body.\n>\n> > [!faq]+ Inner\n> > Inner body.\n\n"
                + "> [!faq]+ Later\n> Later body.\n\nLine after.\n";
            using var harness = Open(
                "cb46-73-order",
                note,
                files: new Dictionary<string, byte[]> { ["inner.md"] = Encoding.UTF8.GetBytes("> [!faq]+ Embedded\n> Embedded body.\n") });
            ReadingSurface surface = harness.Surface;
            string[] shown = Paragraphs(surface.Document.Blocks)
                .Where(paragraph => ReadingSemantics.CalloutOf(paragraph) is not null)
                .Select(TextOf)
                .ToArray();
            Assert.True(
                shown.Length == 2 && !shown.Any(title => title.Contains("Embedded", StringComparison.Ordinal)),
                $"premise: the folded outer callout hides the inner one, and the embed builds no callout ({string.Join(" | ", shown)})");
            Toggle(surface, "Later");
            Toggle(surface, "Outer");
            AssertFolds(
                surface,
                "the outer callout opened",
                ("Outer", "Outer body.", false), ("Inner", "Inner body.", false), ("Later", "Later body.", true));

            Rewrite(harness, "> [!faq]+ Later", "> [!faq]+ Later, revised");
            AssertFolds(
                surface,
                "then Later's title edited",
                ("Outer", "Outer body.", false), ("Inner", "Inner body.", false), ("Later, revised", "Later body.", true));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: one visit to the editor as the app makes
    /// it. The switch to the editor detaches the reading view from the buffer
    /// (Deactivate), the author makes <paramref name="edits"/>, and the switch
    /// back to reading mode builds once.</summary>
    private static void VisitTheEditor(ReadingDiagramTests.StageHarness harness, Action edits)
    {
        harness.Tab.ToggleViewMode();
        Assert.True(!harness.Tab.IsReadingMode, "premise: the tab shows the editor");
        edits();
        harness.Tab.ToggleViewMode();
        Assert.True(harness.Tab.IsReadingMode, "premise: the tab is back in reading mode");
        harness.Surface.Model = harness.Tab.Reading;
        PumpedDispatcher.Drain();
    }

    /// <summary>Plan 47 CB-46 46-73: two changes in one visit to the editor
    /// reach the reading view in one build, since it builds once, on the
    /// return. The reader folds Bravo, and in one visit the author retitles
    /// it and adds a faq callout at the top. The retitled Bravo's title is
    /// close to the one it had and the new callout's is not, so Bravo keeps
    /// its fold and the new callout opens at its marker.</summary>
    [Fact]
    public void ARetitleAndACalloutAddedAboveInOneVisitToTheEditor()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-one-visit", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            AssertFolds(
                surface,
                "premise: the reader folded Bravo",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            VisitTheEditor(harness, () =>
            {
                Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised", refresh: false);
                Rewrite(harness, "> [!faq]+ Alpha", NewCallout + "> [!faq]+ Alpha", refresh: false);
            });
            AssertFolds(
                surface,
                "Bravo retitled and a callout added above in one visit",
                ("New", "New body.", false), ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", true), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a callout retitled with its text edited
    /// in the same visit to the editor keeps its fold by its close title, the
    /// owner's choice that leftovers pair by the closest title. Its body is
    /// no longer the one the reader folded, so only the close title can carry
    /// the fold.</summary>
    [Fact]
    public void ACalloutRetitledWithItsTextEditedKeepsItsFoldByItsCloseTitle()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-retitle-and-edit", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            AssertFolds(
                surface,
                "premise: the reader folded Bravo",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            VisitTheEditor(harness, () => Rewrite(
                harness,
                "> [!faq]+ Bravo\n> Bravo body.",
                "> [!faq]+ Bravo, revised\n> Bravo body, edited.",
                refresh: false));
            AssertFolds(
                surface,
                "Bravo retitled and its text edited in one visit",
                ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body, edited.", true), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a body breaks only a tie between titles
    /// equally alike, this change's own rule. The reader folds "Meeting
    /// notes"; in one visit to the editor the author retitles it "Meeting
    /// notes, Monday" and edits its text, and adds "Meeting minutes" with the
    /// old text. Both titles are close and the retitled one is the more
    /// alike, so it keeps the fold and the copy opens at its marker.</summary>
    [Fact]
    public void TheCloserTitleKeepsTheFoldOverACopyWithTheOldText()
    {
        RunSta(() =>
        {
            const string note = "# Meetings\n\nLine before.\n\n> [!faq]+ Meeting notes\n> Notes from Monday.\n\n"
                + "> [!faq]+ Hall\n> Hall body.\n\nLine after.\n";
            using var harness = Open("cb46-73-closer-title", note);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Meeting notes");
            AssertFolds(
                surface,
                "premise: the reader folded Meeting notes",
                ("Meeting notes", "Notes from Monday.", true), ("Hall", "Hall body.", false));

            VisitTheEditor(harness, () =>
            {
                Rewrite(
                    harness,
                    "> [!faq]+ Meeting notes\n> Notes from Monday.",
                    "> [!faq]+ Meeting notes, Monday\n> Notes from Monday, edited.",
                    refresh: false);
                Rewrite(harness, "Line after.", "> [!faq]+ Meeting minutes\n> Notes from Monday.\n\nLine after.", refresh: false);
            });
            AssertFolds(
                surface,
                "Meeting notes retitled with its text edited, and a copy with the old text added, in one visit",
                ("Meeting notes, Monday", "Notes from Monday, edited.", true), ("Hall", "Hall body.", false), ("Meeting minutes", "Notes from Monday.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: of titles equally close to the one the
    /// reader folded, the one whose text is unchanged takes the fold, this
    /// change's own rule. The reader folds Q1; in one visit to the editor the
    /// author replaces it with Q2, with other text, and Q3 below it, with
    /// Q1's text. Both titles share one letter of two with Q1, so the body
    /// breaks the tie: Q3 keeps the fold and Q2 opens at its marker.</summary>
    [Fact]
    public void OfTitlesEquallyCloseTheOneWithTheOldTextTakesTheFold()
    {
        RunSta(() =>
        {
            const string note = "# Quarters\n\nLine before.\n\n> [!faq]+ Q1\n> First quarter.\n\n"
                + "> [!faq]+ Hall\n> Hall body.\n\nLine after.\n";
            using var harness = Open("cb46-73-equal-titles", note);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Q1");
            AssertFolds(
                surface,
                "premise: the reader folded Q1",
                ("Q1", "First quarter.", true), ("Hall", "Hall body.", false));

            VisitTheEditor(harness, () => Rewrite(
                harness,
                "> [!faq]+ Q1\n> First quarter.\n\n",
                "> [!faq]+ Q2\n> Second quarter.\n\n> [!faq]+ Q3\n> First quarter.\n\n",
                refresh: false));
            AssertFolds(
                surface,
                "Q1 replaced by Q2 with other text and Q3 with its text, in one visit",
                ("Q2", "Second quarter.", false), ("Q3", "First quarter.", true), ("Hall", "Hall body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: of two old callouts equally close to a
    /// callout left over, with neither holding its text, it takes the one
    /// whose text no callout left over without a close title has, so that
    /// callout can still take the other by its text. The reader folds
    /// "Meeting notes"; in one visit to the editor the author retitles it
    /// "Standup", keeping its text, and replaces "Meeting minutes" with
    /// "Meeting agenda", as close to either old title. "Meeting agenda" takes
    /// "Meeting minutes", and "Standup" keeps the fold by its text.</summary>
    [Fact]
    public void ACalloutRetitledWithItsTextKeptKeepsItsFoldOverAnEquallyCloseAddedOne()
    {
        RunSta(() =>
        {
            const string note = "# Meetings\n\nLine before.\n\n> [!faq]+ Meeting notes\n> Notes from Monday.\n\n"
                + "> [!faq]+ Meeting minutes\n> Minutes from Tuesday.\n\nLine after.\n";
            using var harness = Open("cb46-73-equally-close", note);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Meeting notes");
            AssertFolds(
                surface,
                "premise: the reader folded Meeting notes",
                ("Meeting notes", "Notes from Monday.", true), ("Meeting minutes", "Minutes from Tuesday.", false));

            VisitTheEditor(harness, () =>
            {
                Rewrite(harness, "> [!faq]+ Meeting notes", "> [!faq]+ Standup", refresh: false);
                Rewrite(
                    harness,
                    "> [!faq]+ Meeting minutes\n> Minutes from Tuesday.",
                    "> [!faq]+ Meeting agenda\n> Agenda for Friday.",
                    refresh: false);
            });
            AssertFolds(
                surface,
                "Meeting notes retitled Standup with its text kept, and Meeting minutes replaced by Meeting agenda, in one visit",
                ("Standup", "Notes from Monday.", true), ("Meeting agenda", "Agenda for Friday.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: an old callout the close title took is
    /// not given again by its text. The reader folds Bravo; in one visit to
    /// the editor the author retitles it "Bravo, revised", keeping its text,
    /// and adds Zulu with the same text. The retitled Bravo keeps the fold by
    /// its close title, and Zulu, whose title is close to none, opens at its
    /// marker: one fold never goes to two callouts.</summary>
    [Fact]
    public void AnOldCalloutTheCloseTitleTookIsNotGivenAgainByItsText()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-taken", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            AssertFolds(
                surface,
                "premise: the reader folded Bravo",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            VisitTheEditor(harness, () =>
            {
                Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised", refresh: false);
                Rewrite(harness, "Line after.", "> [!faq]+ Zulu\n> Bravo body.\n\nLine after.", refresh: false);
            });
            Assert.True(
                CalloutOf(surface, "Bravo, revised").Folded && !CalloutOf(surface, "Zulu").Folded,
                "Bravo retitled and Zulu added with its text, in one visit: the retitled Bravo is folded and Zulu open");
            string text = DocumentText(surface);
            int shown = text.IndexOf("Bravo body.", StringComparison.Ordinal);
            Assert.True(
                shown >= 0 && shown == text.LastIndexOf("Bravo body.", StringComparison.Ordinal),
                "Bravo retitled and Zulu added with its text, in one visit: the text shows once, in Zulu");
            AssertFolds(
                surface,
                "Bravo retitled and Zulu added with its text, in one visit",
                ("Alpha", "Alpha body.", false), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: three faq callouts, the first two with
    /// the same text.</summary>
    private const string SpareCallouts =
        "> [!faq]+ Note Blue\n> Shared body.\n\n"
        + "> [!faq]+ Note Red\n> Shared body.\n\n"
        + "> [!faq]+ Note Green\n> Green body.\n\n";

    private const string SpareNote = "# Notes\n\nLine before.\n\n" + SpareCallouts + "Line after.\n";

    /// <summary>Plan 47 CB-46 46-73: of old callouts equally close to a new
    /// one, it takes one whose text is to spare, so a callout with no close
    /// title can still take the old callout that holds its text. The reader
    /// folds "Note Red" and "Note Green"; "Note Blue" and "Note Red" hold the
    /// same text. In one visit to the editor the author replaces the three
    /// with "Note Yellow", as close to all three old titles; "Green", close
    /// only to "Note Green", with its text edited; and "Attic", close to
    /// none, with the text Blue and Red share. "Note Yellow" takes "Note
    /// Blue", "Green" keeps its fold, and "Attic" takes "Note Red" and its
    /// fold by the text.</summary>
    [Fact]
    public void AnEquallyCloseCalloutTakesAnOldCalloutWhoseTextIsToSpare()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-text-to-spare", SpareNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Note Red");
            Toggle(surface, "Note Green");
            Assert.True(
                !CalloutOf(surface, "Note Blue").Folded
                    && CalloutOf(surface, "Note Red").Folded
                    && CalloutOf(surface, "Note Green").Folded,
                "premise: the reader folded Note Red and Note Green");

            VisitTheEditor(harness, () => Rewrite(
                harness,
                SpareCallouts,
                "> [!faq]+ Note Yellow\n> Yellow body.\n\n"
                    + "> [!faq]+ Green\n> Green body, edited.\n\n"
                    + "> [!faq]+ Attic\n> Shared body.\n\n",
                refresh: false));
            AssertFolds(
                surface,
                "the three replaced by Note Yellow, Green and Attic in one visit",
                ("Note Yellow", "Yellow body.", false), ("Green", "Green body, edited.", true), ("Attic", "Shared body.", true));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: of two callouts as close to every old
    /// title, the second still leaves the old callout with the shared text
    /// that a callout close to none needs. As above, the reader folds "Note
    /// Red" and "Note Green", and "Note Blue" and "Note Red" hold the same
    /// text. In one visit the author replaces the three with "Note Yellow"
    /// and "Note Pink", each as close to all three old titles, and "Attic",
    /// close to none, with the shared text. All three have a pair only when
    /// one of the first two takes "Note Green": "Note Yellow", the first,
    /// takes the earliest, "Note Blue"; "Note Pink" takes "Note Green" and
    /// its fold; and "Attic" takes "Note Red" and its fold. Had "Note Pink"
    /// taken "Note Red", "Attic" would have none.</summary>
    [Fact]
    public void TheTextToSpareIsCountedAgainAsEachOldCalloutIsTaken()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-text-counted-again", SpareNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Note Red");
            Toggle(surface, "Note Green");
            Assert.True(
                !CalloutOf(surface, "Note Blue").Folded
                    && CalloutOf(surface, "Note Red").Folded
                    && CalloutOf(surface, "Note Green").Folded,
                "premise: the reader folded Note Red and Note Green");

            VisitTheEditor(harness, () => Rewrite(
                harness,
                SpareCallouts,
                "> [!faq]+ Note Yellow\n> Yellow body.\n\n"
                    + "> [!faq]+ Note Pink\n> Pink body.\n\n"
                    + "> [!faq]+ Attic\n> Shared body.\n\n",
                refresh: false));
            AssertFolds(
                surface,
                "the three replaced by Note Yellow, Note Pink and Attic in one visit",
                ("Note Yellow", "Yellow body.", false), ("Note Pink", "Pink body.", true), ("Attic", "Shared body.", true));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: an equal text never takes a fold from a
    /// close title. The reader folds Bravo; in one visit to the editor the
    /// author retitles it "Bravo, revised" and edits its text, and adds Zulu
    /// with Bravo's old text. Zulu's title is close to none, so its pair with
    /// Bravo ranks below every close pair: "Bravo, revised" keeps the fold
    /// and Zulu opens at its marker, though Zulu could have taken Bravo by
    /// its text.</summary>
    [Fact]
    public void ACloseTitleKeepsTheFoldOverACalloutThatHoldsTheOldText()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-close-over-text", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            AssertFolds(
                surface,
                "premise: the reader folded Bravo",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            VisitTheEditor(harness, () =>
            {
                Rewrite(
                    harness,
                    "> [!faq]+ Bravo\n> Bravo body.",
                    "> [!faq]+ Bravo, revised\n> Bravo body, edited.",
                    refresh: false);
                Rewrite(harness, "Line after.", "> [!faq]+ Zulu\n> Bravo body.\n\nLine after.", refresh: false);
            });
            AssertFolds(
                surface,
                "Bravo retitled with its text edited and Zulu added with its old text, in one visit",
                ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body, edited.", true), ("Charlie", "Charlie body.", false), ("Zulu", "Bravo body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a callout close only to a folded one
    /// keeps its fold while another is as close to every old title. The
    /// reader folds "Note Blue" and "Note Red", which hold the same text. In
    /// one visit to the editor the author replaces the three with "Note
    /// Yellow", as close to all three old titles; "Blue", close only to
    /// "Note Blue", with its text edited; and "Attic", close to none, with
    /// the text Blue and Red share. All three have a pair only when "Note
    /// Yellow" takes "Note Green", so it does and stays open, as Note Green
    /// was; "Blue" keeps Note Blue's fold; and "Attic" takes "Note Red" and
    /// its fold.</summary>
    [Fact]
    public void ACalloutCloseOnlyToTheFoldedOneKeepsItsFold()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-close-only-to-the-folded", SpareNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Note Blue");
            Toggle(surface, "Note Red");
            Assert.True(
                CalloutOf(surface, "Note Blue").Folded
                    && CalloutOf(surface, "Note Red").Folded
                    && !CalloutOf(surface, "Note Green").Folded,
                "premise: the reader folded Note Blue and Note Red");

            VisitTheEditor(harness, () => Rewrite(
                harness,
                SpareCallouts,
                "> [!faq]+ Note Yellow\n> Yellow body.\n\n"
                    + "> [!faq]+ Blue\n> Shared body, edited.\n\n"
                    + "> [!faq]+ Attic\n> Shared body.\n\n",
                refresh: false));
            AssertFolds(
                surface,
                "the three replaced by Note Yellow, Blue and Attic in one visit",
                ("Note Yellow", "Yellow body.", false), ("Blue", "Shared body, edited.", true), ("Attic", "Shared body.", true));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: of two callouts as close to the folded
    /// one, the one that holds its old text takes the fold, even when that
    /// leaves the other with none. The reader folds Bravo, and Zulu holds the
    /// same text. In one visit to the editor the author replaces the two with
    /// "Bravo, edited", its text edited, and "Bravo, kept", with Bravo's
    /// text; both titles are as close to Bravo and neither is close to Zulu.
    /// "Bravo, kept" could take Zulu by its text and leave Bravo to "Bravo,
    /// edited", two pairs in place of one, but its pair with Bravo ranks
    /// higher: "Bravo, kept" keeps the fold and "Bravo, edited" opens at its
    /// marker.</summary>
    [Fact]
    public void TheEquallyCloseCalloutThatHoldsTheOldTextTakesTheFoldEvenWhenTheOtherGetsNone()
    {
        RunSta(() =>
        {
            const string pair = "> [!faq]+ Bravo\n> Bravo body.\n\n> [!faq]+ Zulu\n> Bravo body.\n\n";
            using var harness = Open(
                "cb46-73-old-text-over-a-second-pair",
                "# Walk\n\nLine before.\n\n> [!faq]+ Alpha\n> Alpha body.\n\n" + pair + "Line after.\n");
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            Assert.True(
                CalloutOf(surface, "Bravo").Folded && !CalloutOf(surface, "Zulu").Folded && !CalloutOf(surface, "Alpha").Folded,
                "premise: the reader folded Bravo, and Zulu, with the same text, is open");

            VisitTheEditor(harness, () => Rewrite(
                harness,
                pair,
                "> [!faq]+ Bravo, edited\n> Bravo body, edited.\n\n> [!faq]+ Bravo, kept\n> Bravo body.\n\n",
                refresh: false));
            Assert.True(
                CalloutOf(surface, "Bravo, kept").Folded && !CalloutOf(surface, "Bravo, edited").Folded,
                "Bravo and Zulu replaced by Bravo, edited and Bravo, kept in one visit: Bravo, kept is folded and Bravo, edited open");
            string text = DocumentText(surface);
            Assert.True(
                text.Contains("Bravo body, edited.", StringComparison.Ordinal) && !text.Contains("Bravo body.", StringComparison.Ordinal),
                "Bravo and Zulu replaced by Bravo, edited and Bravo, kept in one visit: the edited text shows and the old text does not");
            AssertFolds(
                surface,
                "Bravo and Zulu replaced by Bravo, edited and Bravo, kept in one visit",
                ("Alpha", "Alpha body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73, the owner's call on 2026-12-28: when no
    /// title left over is close to one last shown (Alpha and Bravo both
    /// retitled entirely in one visit to the editor), a callout left over
    /// takes a fold only from one whose body is the same. The visit leaves
    /// both bodies as they were, so the callouts pair by their bodies, and
    /// the fold the reader made on Bravo stays on Yankee.</summary>
    [Fact]
    public void TitlesRewrittenEntirelyInOneVisitPairByTheirUnchangedBodies()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-no-close-title", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            AssertFolds(
                surface,
                "premise: the reader folded Bravo",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            VisitTheEditor(harness, () =>
            {
                Rewrite(harness, "> [!faq]+ Alpha", "> [!faq]+ Xenon", refresh: false);
                Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Yankee", refresh: false);
            });
            AssertFolds(
                surface,
                "Alpha and Bravo retitled entirely in one visit",
                ("Xenon", "Alpha body.", false), ("Yankee", "Bravo body.", true), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73, the owner's call on 2026-12-28: the
    /// reader folds Alpha, and in one visit to the editor the author adds
    /// Delta, a faq callout, and deletes Alpha. Delta's title is not close to
    /// Alpha's and its body is not Alpha's, so Delta opens at its marker, and
    /// Alpha keeps its fold among the callouts dropped: with the delete
    /// undone it comes back folded, and its fold then stays through a title
    /// edit.</summary>
    [Fact]
    public void ACalloutAddedAsAFoldedOneIsDeletedOpensAndAnUndoBringsTheFoldBack()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-delete-and-add", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Alpha");
            AssertFolds(
                surface,
                "premise: the reader folded Alpha",
                ("Alpha", "Alpha body.", true), ("Bravo", "Bravo body.", false), ("Charlie", "Charlie body.", false));

            VisitTheEditor(harness, () =>
            {
                Rewrite(harness, "Line after.", "> [!faq]+ Delta\n> Delta body.\n\nLine after.", refresh: false);
                Rewrite(harness, "> [!faq]+ Alpha\n> Alpha body.\n\n", string.Empty, refresh: false);
            });
            Assert.True(
                !DocumentText(surface).Contains("Alpha", StringComparison.Ordinal),
                "premise: the build after the visit shows no Alpha");
            AssertFolds(
                surface,
                "Delta added and Alpha deleted in one visit",
                ("Bravo", "Bravo body.", false), ("Charlie", "Charlie body.", false), ("Delta", "Delta body.", false));

            VisitTheEditor(harness, () =>
            {
                Assert.True(harness.Tab.EditorDocument!.UndoStack.CanUndo, "premise: the delete is on the undo stack");
                harness.Tab.EditorDocument.UndoStack.Undo();
            });
            AssertFolds(
                surface,
                "the delete undone",
                ("Alpha", "Alpha body.", true), ("Bravo", "Bravo body.", false), ("Charlie", "Charlie body.", false), ("Delta", "Delta body.", false));

            Rewrite(harness, "> [!faq]+ Alpha", "> [!faq]+ Alpha, revised");
            AssertFolds(
                surface,
                "then Alpha's title edited",
                ("Alpha, revised", "Alpha body.", true), ("Bravo", "Bravo body.", false), ("Charlie", "Charlie body.", false), ("Delta", "Delta body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73, the owner's call on 2026-12-28: a faq
    /// callout pasted straight above the folded Alpha, with no blank line
    /// between, takes Alpha's lines into its own body, so the build shows it
    /// and no Alpha. Its title is not close to Alpha's and its body is not
    /// Alpha's, so it opens at its marker; once the blank line goes in,
    /// Alpha comes back folded, and its fold then stays through a title
    /// edit.</summary>
    [Fact]
    public void ACalloutPastedAboveAFoldedOneWithNoBlankLineOpens()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-pasted-above", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Alpha");
            AssertFolds(
                surface,
                "premise: the reader folded Alpha",
                ("Alpha", "Alpha body.", true), ("Bravo", "Bravo body.", false), ("Charlie", "Charlie body.", false));

            Rewrite(harness, "> [!faq]+ Alpha", "> [!faq]+ New\n> New body.\n> [!faq]+ Alpha");
            Assert.True(
                !Paragraphs(surface.Document.Blocks).Any(paragraph =>
                    ReadingSemantics.CalloutOf(paragraph) is not null && TextOf(paragraph).Contains("Alpha", StringComparison.Ordinal)),
                "premise: with no blank line, Alpha's lines are the pasted callout's body");
            AssertFolds(
                surface,
                "a callout pasted straight above Alpha",
                ("New", "New body.", false), ("Bravo", "Bravo body.", false), ("Charlie", "Charlie body.", false));

            Rewrite(harness, "> New body.\n> [!faq]+ Alpha", "> New body.\n\n> [!faq]+ Alpha");
            AssertFolds(
                surface,
                "the blank line put in",
                ("New", "New body.", false), ("Alpha", "Alpha body.", true), ("Bravo", "Bravo body.", false), ("Charlie", "Charlie body.", false));

            Rewrite(harness, "> [!faq]+ Alpha", "> [!faq]+ Alpha, revised");
            AssertFolds(
                surface,
                "then Alpha's title edited",
                ("New", "New body.", false), ("Alpha, revised", "Alpha body.", true), ("Bravo", "Bravo body.", false), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a callout's body is compared with its
    /// line endings read as LF, so a change of line endings leaves it the
    /// same. In one visit to the editor the author retitles the folded Alpha
    /// entirely, turns its lines to CRLF and adds a faq callout above it. No
    /// title is close, and the retitled callout's body is still Alpha's, so
    /// it keeps the fold and the added callout opens. In a second visit the
    /// author retitles it entirely again and ends its first body line with a
    /// lone CR, which also ends a line; it keeps the fold.</summary>
    [Fact]
    public void ABodyWhoseLineEndingsChangeKeepsItsPairing()
    {
        RunSta(() =>
        {
            const string note = "# Endings\n\nLine before.\n\n> [!faq]+ Alpha\n> Alpha body.\n> Alpha more.\n\n"
                + "> [!faq]+ Bravo\n> Bravo body.\n\nLine after.\n";
            using var harness = Open("cb46-73-line-endings", note);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Alpha");
            AssertFolds(
                surface,
                "premise: the reader folded Alpha",
                ("Alpha", "Alpha body.", true), ("Bravo", "Bravo body.", false));

            VisitTheEditor(harness, () => Rewrite(
                harness,
                "> [!faq]+ Alpha\n> Alpha body.\n> Alpha more.\n\n",
                NewCallout + "> [!faq]+ Xenon\r\n> Alpha body.\r\n> Alpha more.\r\n\r\n",
                refresh: false));
            Assert.True(
                harness.Tab.Text.Contains("> Alpha body.\r\n> Alpha more.", StringComparison.Ordinal),
                "premise: the retitled callout's lines end in CRLF");
            AssertFolds(
                surface,
                "Alpha retitled Xenon, its lines turned to CRLF and a callout added above, in one visit",
                ("New", "New body.", false), ("Xenon", "Alpha body.", true), ("Bravo", "Bravo body.", false));

            VisitTheEditor(harness, () => Rewrite(
                harness,
                "> [!faq]+ Xenon\r\n> Alpha body.\r\n> Alpha more.\r\n\r\n",
                "> [!faq]+ Yankee\n> Alpha body.\r> Alpha more.\n\n",
                refresh: false));
            Assert.True(
                harness.Tab.Text.Contains("> Alpha body.\r> Alpha more.", StringComparison.Ordinal),
                "premise: the retitled callout's first body line ends in a lone CR");
            AssertFolds(
                surface,
                "Xenon retitled Yankee and its first body line ended with a lone CR, in a second visit",
                ("New", "New body.", false), ("Yankee", "Alpha body.", true), ("Bravo", "Bravo body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: past the bound on title comparisons for
    /// one type and marker (64 leftovers by 64), no title is compared, and
    /// the leftovers still pair by a body that is the same. Sixty-five faq
    /// callouts are all retitled in one build and one more is added at the
    /// top; the fold the reader made on the eleventh stays on it, and the
    /// added callout opens.</summary>
    [Fact]
    public void PastTheComparisonBoundLeftoversStillPairByTheirBodies()
    {
        RunSta(() =>
        {
            System.Reflection.FieldInfo? field = typeof(WorkspaceTabViewModel).GetField(
                "TitleComparisonBound",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            int bound = field?.GetRawConstantValue() is int named ? named : 4096;
            int count = (int)Math.Sqrt(bound) + 1;
            Assert.True((long)(count + 1) * count > bound, "premise: the leftovers on each side multiplied pass the bound");
            static string ItemCallout(string title, int number) => $"> [!faq]+ {title} {number:D3}\n> Item {number:D3} body.\n\n";
            string items = string.Concat(Enumerable.Range(0, count).Select(number => ItemCallout("Item", number)));
            using var harness = Open("cb46-73-comparison-bound", "# Many\n\nLine before.\n\n" + items + "Line after.\n");
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Item 010");
            Assert.True(CalloutOf(surface, "Item 010").Folded, "premise: the reader folded Item 010");

            Rewrite(harness, items, NewCallout + string.Concat(Enumerable.Range(0, count).Select(number => ItemCallout("Entry", number))));
            var expected = new List<(string Title, string Body, bool Folded)> { ("New", "New body.", false) };
            expected.AddRange(Enumerable.Range(0, count).Select(number => ($"Entry {number:D3}", $"Item {number:D3} body.", number == 10)));
            AssertFolds(surface, "every item retitled and a callout added at the top, in one build", expected.ToArray());
        });
    }

    /// <summary>Plan 47 CB-46 46-73, a known limit past the bound on title
    /// comparisons and not the wanted behaviour: past it no title is
    /// compared, so the leftovers pair only by a body that is the same, in
    /// order, and a close title no longer keeps the fold over a callout that
    /// holds the old text. Sixty-five faq callouts; the reader folds the
    /// eleventh. In one build the author retitles it "Item 010, revised" and
    /// edits its text, retitles every other one with its text kept, and adds
    /// Zulu below them with the eleventh's old text. Zulu comes up folded and
    /// "Item 010, revised" opens at its marker; under the bound the close
    /// title would keep the fold, as when Bravo is retitled with its text
    /// edited and Zulu is added with its old text.</summary>
    [Fact]
    public void PastTheComparisonBoundTheOldTextTakesTheFoldFromACloseTitle()
    {
        RunSta(() =>
        {
            System.Reflection.FieldInfo? field = typeof(WorkspaceTabViewModel).GetField(
                "TitleComparisonBound",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            int bound = field?.GetRawConstantValue() is int named ? named : 4096;
            int count = (int)Math.Sqrt(bound) + 1;
            Assert.True((long)(count + 1) * count > bound, "premise: the leftovers on each side multiplied pass the bound");
            static string ItemCallout(string title, int number) => $"> [!faq]+ {title} {number:D3}\n> Item {number:D3} body.\n\n";
            string items = string.Concat(Enumerable.Range(0, count).Select(number => ItemCallout("Item", number)));
            using var harness = Open("cb46-73-old-text-past-the-bound", "# Many\n\nLine before.\n\n" + items + "Line after.\n");
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Item 010");
            Assert.True(CalloutOf(surface, "Item 010").Folded, "premise: the reader folded Item 010");

            string retitled = string.Concat(Enumerable.Range(0, count).Select(number => number == 10
                ? "> [!faq]+ Item 010, revised\n> Item 010 body, edited.\n\n"
                : ItemCallout("Entry", number)));
            Rewrite(harness, items, retitled + "> [!faq]+ Zulu\n> Item 010 body.\n\n");
            var expected = new List<(string Title, string Body, bool Folded)>
            {
                ("Item 010, revised", "Item 010 body, edited.", false),
                ("Zulu", "Item 010 body.", true),
            };
            expected.AddRange(Enumerable.Range(0, count)
                .Where(number => number != 10)
                .Select(number => ($"Entry {number:D3}", $"Item {number:D3} body.", false)));
            AssertFolds(
                surface,
                "Item 010 retitled closely with its text edited, every other item retitled and Zulu added with its old text, in one build",
                expected.ToArray());
        });
    }

    /// <summary>Plan 47 CB-46 46-73: the bound is on the title comparisons,
    /// the leftovers on one side times those on the other, and not on either
    /// side alone. Two faq callouts; the reader folds Bravo. In one build the
    /// author retitles it "Bravo, revised" and edits its text, deletes Delta,
    /// and adds sixty-five callouts below: sixty-four with titles and text of
    /// their own, then Zulu with Bravo's old text. The new side passes the
    /// square root of the bound while the comparisons stay within it, so the
    /// titles are still compared: "Bravo, revised" keeps the fold and Zulu
    /// opens at its marker, as when Bravo is retitled with its text edited
    /// and Zulu is added with its old text.</summary>
    [Fact]
    public void InsideTheComparisonBoundACloseTitleKeepsTheFoldAmongManyNewCallouts()
    {
        RunSta(() =>
        {
            System.Reflection.FieldInfo? field = typeof(WorkspaceTabViewModel).GetField(
                "TitleComparisonBound",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            int bound = field?.GetRawConstantValue() is int named ? named : 4096;
            int others = (int)Math.Sqrt(bound);
            int news = others + 2;
            Assert.True(
                (long)news * news > bound && 2L * news <= bound,
                "premise: the new side passes the square root of the bound and the leftovers multiplied stay within it");
            string callouts = "> [!faq]+ Bravo\n> Bravo body.\n\n> [!faq]+ Delta\n> Delta body.\n\n";
            using var harness = Open("cb46-73-one-side-past-the-root", "# Few\n\nLine before.\n\n" + callouts + "Line after.\n");
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            Assert.True(CalloutOf(surface, "Bravo").Folded, "premise: the reader folded Bravo");

            string added = string.Concat(Enumerable.Range(0, others)
                .Select(number => $"> [!faq]+ Entry {number:D3}\n> Entry {number:D3} body.\n\n"));
            Rewrite(harness, callouts, "> [!faq]+ Bravo, revised\n> Bravo body, edited.\n\n" + added + "> [!faq]+ Zulu\n> Bravo body.\n\n");
            var expected = new List<(string Title, string Body, bool Folded)>
            {
                ("Bravo, revised", "Bravo body, edited.", true),
                ("Zulu", "Bravo body.", false),
            };
            expected.AddRange(Enumerable.Range(0, others).Select(number => ($"Entry {number:D3}", $"Entry {number:D3} body.", false)));
            AssertFolds(
                surface,
                "Bravo retitled closely with its text edited, Delta deleted, and Zulu added with its old text below many new callouts, in one build",
                expected.ToArray());
        });
    }

    /// <summary>Plan 47 CB-46 46-73, a known limit of the owner's call on
    /// 2026-12-28 and not the wanted behaviour: a callout left over with no
    /// close title takes a fold from one whose body is the same, so two
    /// callouts with the same text can trade folds. The reader folds
    /// Kitchen, whose body is a template's "TODO", and in one visit to the
    /// editor the author deletes it and adds Attic from the same template;
    /// Attic takes Kitchen's fold.</summary>
    [Fact]
    public void ACalloutAddedWithTheTextOfOneDeletedTakesItsFoldAsAKnownLimit()
    {
        RunSta(() =>
        {
            const string note = "# Rooms\n\nLine before.\n\n> [!faq]+ Kitchen\n> TODO\n\n> [!faq]+ Hall\n> Hall body.\n\nLine after.\n";
            using var harness = Open("cb46-73-template", note);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Kitchen");
            AssertFolds(
                surface,
                "premise: the reader folded Kitchen",
                ("Kitchen", "TODO", true), ("Hall", "Hall body.", false));

            VisitTheEditor(harness, () =>
            {
                Rewrite(harness, "> [!faq]+ Kitchen\n> TODO\n\n", string.Empty, refresh: false);
                Rewrite(harness, "Line after.", "> [!faq]+ Attic\n> TODO\n\nLine after.", refresh: false);
            });
            AssertFolds(
                surface,
                "Kitchen deleted and Attic added from the same template in one visit",
                ("Hall", "Hall body.", false), ("Attic", "TODO", true));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a folded callout deleted in one visit to
    /// the editor and put back in a later one comes back folded, as it did
    /// when the key held the title. A completed build keeps the callouts it
    /// dropped that the reader folded or opened, and one that comes back with
    /// the same type, marker and title takes its identity again. Its fold then
    /// stays through a title edit.</summary>
    [Fact]
    public void ACalloutDeletedAndPutBackKeepsItsFold()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-put-back", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            const string bravo = "> [!faq]+ Bravo\n> Bravo body.\n\n";

            VisitTheEditor(harness, () => Rewrite(harness, bravo, string.Empty, refresh: false));
            Assert.True(
                !DocumentText(surface).Contains("Bravo", StringComparison.Ordinal),
                "premise: the build after the delete shows no Bravo");
            AssertFolds(
                surface,
                "Bravo deleted",
                ("Alpha", "Alpha body.", false), ("Charlie", "Charlie body.", false));

            VisitTheEditor(harness, () => Rewrite(harness, "> [!faq]+ Charlie", bravo + "> [!faq]+ Charlie", refresh: false));
            AssertFolds(
                surface,
                "Bravo put back",
                ("Alpha", "Alpha body.", false), ("Bravo", "Bravo body.", true), ("Charlie", "Charlie body.", false));

            Rewrite(harness, "> [!faq]+ Bravo", "> [!faq]+ Bravo, revised");
            AssertFolds(
                surface,
                "then Bravo's title edited",
                ("Alpha", "Alpha body.", false), ("Bravo, revised", "Bravo body.", true), ("Charlie", "Charlie body.", false));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: the tab keeps a bounded number of the
    /// folded callouts that builds dropped, and past the bound the oldest
    /// goes first. One folded callout is deleted, then as many more as the
    /// bound; put back, the first comes back at its marker and the last comes
    /// back folded.</summary>
    [Fact]
    public void PastTheBoundTheOldestDroppedCalloutGoesFirst()
    {
        RunSta(() =>
        {
            System.Reflection.FieldInfo? field = typeof(WorkspaceTabViewModel).GetField(
                "RetiredCalloutBound",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.True(field?.GetRawConstantValue() is int, "premise: the tab names how many dropped callouts it keeps");
            int bound = (int)field!.GetRawConstantValue()!;
            static string ItemCallout(int number) => $"> [!faq]+ Item {number:D3}\n> Item {number:D3} body.\n\n";
            string rest = string.Concat(Enumerable.Range(1, bound).Select(ItemCallout));
            using var harness = Open("cb46-73-bound", "# Many\n\nLine before.\n\n" + ItemCallout(0) + rest + "Line after.\n");
            ReadingSurface surface = harness.Surface;
            foreach (int number in Enumerable.Range(0, bound + 1))
            {
                harness.Tab.SetCalloutFold(CalloutOf(surface, $"Item {number:D3}").Key, true);
            }

            Rewrite(harness, ItemCallout(0), string.Empty);
            Rewrite(harness, rest, string.Empty);
            Assert.True(
                !DocumentText(surface).Contains("Item", StringComparison.Ordinal),
                "premise: every item is gone, the first in a build of its own");

            Rewrite(harness, "Line after.", ItemCallout(0) + ItemCallout(bound) + "Line after.");
            AssertFolds(
                surface,
                "the first and the last put back",
                ("Item 000", "Item 000 body.", false), ($"Item {bound:D3}", $"Item {bound:D3} body.", true));
        });
    }

    /// <summary>Plan 47 CB-46 46-73: a missing tab re-seated at its path may
    /// show another note there, so the first build after the re-seat gives a
    /// callout an old fold only for the same type, marker and title. Another
    /// note's faq callouts all open at their marker, though the reader folded
    /// the old note's second one and the new second one, Echo, holds its
    /// text, which would pair them with no title close; a fold made after
    /// the re-seat then stays through a title edit.</summary>
    [Fact]
    public void AMissingTabReseatedAtItsPathMatchesOnlyTheSameCallouts()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-73-reseat", WalkNote);
            ReadingSurface surface = harness.Surface;
            Toggle(surface, "Bravo");
            File.WriteAllText(
                Path.Combine(harness.Root, "note0.md"),
                "# Another\n\nLine before.\n\n> [!faq]+ Delta\n> Delta body.\n\n> [!faq]+ Echo\n> Bravo body.\n\n"
                + "> [!faq]+ Foxtrot\n> Foxtrot body.\n\nLine after.\n");
            harness.Tab.InvalidatePath();
            Assert.True(harness.Tab.IsMissingFromDisk, "premise: the tab is missing from disk");
            ReadingContentViewModel before = harness.Model;
            harness.Tab.ReseatInPlace();
            surface.Model = harness.Tab.Reading;
            PumpedDispatcher.Drain();
            Assert.True(!ReferenceEquals(before, harness.Tab.Reading), "premise: the re-seat replaced the tab's reading model");
            Assert.True(
                harness.Tab.Text.Contains("> [!faq]+ Echo", StringComparison.Ordinal),
                "premise: the re-seat read the note now at the path");
            AssertFolds(
                surface,
                "another note re-seated at the path",
                ("Delta", "Delta body.", false), ("Echo", "Bravo body.", false), ("Foxtrot", "Foxtrot body.", false));

            Toggle(surface, "Echo");
            Rewrite(harness, "> [!faq]+ Echo", "> [!faq]+ Echo, revised");
            AssertFolds(
                surface,
                "then Echo folded and its title edited",
                ("Delta", "Delta body.", false), ("Echo, revised", "Bravo body.", true), ("Foxtrot", "Foxtrot body.", false));
        });
    }

    /// <summary>The republish rule (AGENTS.md: a surface a watcher can
    /// republish) and the owner's answer 7: a fold survives every route that
    /// republishes the reading view: an edit elsewhere, a save, a dependency
    /// refresh (an embed's target changing, no text change), a prefs
    /// republish, and a rescan reload of the tab.</summary>
    [Fact]
    public void FoldStateSurvivesARepublish()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-republish", EmbedNote, files: EmbedFiles);
            ReadingSurface surface = harness.Surface;
            surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
            surface.ToggleCallout(CalloutOf(surface, "C4 collapsed"), Title(surface, "C4 collapsed"));
            void AssertKept(string after)
            {
                string text = DocumentText(harness.Surface);
                Assert.True(!text.Contains("C3 body, open.", StringComparison.Ordinal), $"{after}: C3 unfolded");
                Assert.True(text.Contains("C4 body, folded.", StringComparison.Ordinal), $"{after}: C4 folded again");
            }

            EditElsewhere(harness, ", edited");
            AssertKept("an edit elsewhere");

            Assert.True(harness.Tab.Save(), "premise: the edit saves");
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            AssertKept("a save");

            File.WriteAllText(Path.Combine(harness.Root, "target.md"), "# Target\n\nChanged target body.\n");
            harness.Model.NotifyVaultFileChanged(FileChangeKind.Modified, "target.md");
            PumpedDispatcher.Drain();
            Assert.Contains("Changed target body.", DocumentText(surface), StringComparison.Ordinal);
            AssertKept("a dependency refresh");

            harness.Model.InvalidateForPrefsChange();
            PumpedDispatcher.Drain();
            AssertKept("a prefs republish");

            harness.Tab.ReplaceItem(harness.Tab.Item);
            surface.Model = harness.Tab.Reading;
            PumpedDispatcher.Drain();
            AssertKept("a rescan reload");
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25b: the note for the redraw facts: the
    /// callout note, a paragraph with a link, an embed of a note that exists
    /// and one of a note that does not.</summary>
    private const string KeysNote = CalloutNote + "\nGo to [[Nowhere]] now.\n\n![[target]]\n\n![[missing]]\n";

    /// <summary>Redraws the view as the app does: a heal (the missing embed's
    /// target created through the session, then the Created event the
    /// lifecycle forwards), the link's own heal (its target created, which the
    /// unresolved embed's Created event re-projects), the embedded target
    /// saved outside Slate (the Modified event), or a preference
    /// change.</summary>
    private static void Redraw(ReadingDiagramTests.StageHarness harness, string redraw)
    {
        switch (redraw)
        {
            case "heal":
                _ = harness.Session.CreateExclusive("missing.md", "# Missing\n\nMissing body.\n");
                harness.Model.NotifyVaultFileChanged(FileChangeKind.Created, "missing.md");
                break;
            case "heal-link":
                _ = harness.Session.CreateExclusive("Nowhere.md", "# Nowhere\n");
                harness.Model.NotifyVaultFileChanged(FileChangeKind.Created, "Nowhere.md");
                break;
            case "save":
                File.WriteAllText(Path.Combine(harness.Root, "target.md"), "# Target\n\nChanged target body.\n");
                harness.Model.NotifyVaultFileChanged(FileChangeKind.Modified, "target.md");
                break;
            default:
                harness.Model.InvalidateForPrefsChange();
                break;
        }
        PumpedDispatcher.Drain();
    }

    private static IEnumerable<T> ElementsOf<T>(DependencyObject root)
        where T : DependencyObject
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is T element)
            {
                yield return element;
            }
            if (child is DependencyObject nested)
            {
                foreach (T inner in ElementsOf<T>(nested))
                {
                    yield return inner;
                }
            }
        }
    }

    /// <summary>The link a redraw fact puts the keys on: the paragraph's link
    /// to Nowhere; the Jump to source link of the embed card the redraw
    /// changes (the healed card for a heal, the target's otherwise); or the
    /// link in C2's title, the one part of a callout's title that takes the
    /// keys.</summary>
    private static Hyperlink KeysHolder(ReadingSurface surface, string child, string redraw) => child switch
    {
        "link" => ElementsOf<Hyperlink>(surface.Document).Single(link => link.Tag is ReadingInlineRunKind.Wikilink { Target: "Nowhere" }),
        "embed" => ElementsOf<Hyperlink>(surface.Document).Single(link => link.Tag is ReadingInlineRunKind.Embed embed
            && embed.Key == (redraw == "heal" ? "missing" : "target")),
        _ => Title(surface, "starts the title").Inlines.OfType<Hyperlink>().Single(),
    };

    /// <summary>Enter, as the keyboard routes it, to whatever holds the keys:
    /// the preview first (the view's own keys), then the press itself, which a
    /// link answers with its click.</summary>
    private static void PressEnterOnTheKeys(ReadingSurface surface)
    {
        IInputElement holder = Keyboard.FocusedElement!;
        PresentationSource source = PresentationSource.FromVisual(surface)!;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        holder.RaiseEvent(preview);
        if (!preview.Handled)
        {
            holder.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
            {
                RoutedEvent = Keyboard.KeyDownEvent,
            });
        }
    }

    /// <summary>Plan 47 CB-46 PR 46-25b (AGENTS.md's republish rule): a
    /// reader whose keys are on a link, on an embed
    /// card's Jump to source link, or on the link in a callout's title keeps
    /// them there through a redraw of the view: a heal (an embed's, and the
    /// link's own), an embed's target saved, a preference change. A redraw replaces every block, so the keys
    /// go, in one focus change, to the same child in the new blocks, and Enter
    /// there acts on it. Main put them on the view, where Enter acts at the
    /// caret.</summary>
    [Theory]
    [InlineData("link", "heal")]
    [InlineData("link", "heal-link")]
    [InlineData("link", "save")]
    [InlineData("link", "prefs")]
    [InlineData("embed", "heal")]
    [InlineData("embed", "save")]
    [InlineData("embed", "prefs")]
    [InlineData("title", "heal")]
    [InlineData("title", "save")]
    [InlineData("title", "prefs")]
    public void ARedrawGivesTheKeysBackToTheSameChild(string child, string redraw)
    {
        RunSta(() =>
        {
            using var harness = Open($"cb46-keys-back-{child}-{redraw}", KeysNote, hosted: true, files: EmbedFiles);
            ReadingSurface surface = harness.Surface;
            Hyperlink held = KeysHolder(surface, child, redraw);
            Assert.True(held.Focus(), $"premise: the {child} took the keys");
            Assert.True(PumpedDispatcher.PumpUntil(() => held.IsKeyboardFocused), $"premise: the {child} holds the keys");
            Window window = Window.GetWindow(surface)!;
            var moves = new List<IInputElement>();
            KeyboardFocusChangedEventHandler record = (_, e) => moves.Add(e.NewFocus);
            Keyboard.AddGotKeyboardFocusHandler(window, record);
            int applies = harness.Applies;

            Redraw(harness, redraw);
            Keyboard.RemoveGotKeyboardFocusHandler(window, record);

            Assert.True(harness.Applies > applies, $"premise: the {redraw} redrew the view");
            Hyperlink fresh = KeysHolder(surface, child, redraw);
            Assert.False(ReferenceEquals(held, fresh), "premise: the redraw replaced the child");
            Assert.True(
                ReferenceEquals(fresh, Keyboard.FocusedElement),
                $"the {redraw} left the keys on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, not on the {child}");
            Assert.Equal(new IInputElement[] { fresh }, moves);

            var clicked = new List<object>();
            surface.AddHandler(Hyperlink.ClickEvent, new RoutedEventHandler((_, e) => clicked.Add(e.Source)), handledEventsToo: true);
            PressEnterOnTheKeys(surface);
            Assert.Same(fresh, Assert.Single(clicked));
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25b: a task added
    /// above the reader's in the same list does not take their keys. A check
    /// box is told apart by its task's text, so the keys go back to the
    /// reader's own task, not to the check box now standing where theirs
    /// stood.</summary>
    [Fact]
    public void AnInsertedTaskBesideTheReadersLeavesTheKeysOnTheirTask()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-keys-task", "Tasks.\n\n- [ ] task A\n- [ ] task C\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            CheckBox TaskBox(string task) => ElementsOf<CheckBox>(surface.Document)
                .Single(box => AutomationProperties.GetName(box).Contains(task, StringComparison.Ordinal));
            CheckBox held = TaskBox("task C");
            Assert.True(held.Focus(), "premise: task C's check box took the keys");
            Assert.True(PumpedDispatcher.PumpUntil(() => held.IsKeyboardFocused), "premise: task C's check box holds the keys");
            Window window = Window.GetWindow(surface)!;
            var moves = new List<IInputElement>();
            KeyboardFocusChangedEventHandler record = (_, e) => moves.Add(e.NewFocus);
            Keyboard.AddGotKeyboardFocusHandler(window, record);

            int at = harness.Tab.Text.IndexOf("- [ ] task C", StringComparison.Ordinal);
            harness.Tab.EditorDocument!.Insert(at, "- [ ] task B\n");
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Keyboard.RemoveGotKeyboardFocusHandler(window, record);

            Assert.Equal(3, ElementsOf<CheckBox>(surface.Document).Count());
            CheckBox fresh = TaskBox("task C");
            Assert.False(ReferenceEquals(held, fresh), "premise: the redraw replaced the check box");
            Assert.True(
                ReferenceEquals(fresh, Keyboard.FocusedElement),
                $"the redraw left the keys on {(Keyboard.FocusedElement is CheckBox other ? AutomationProperties.GetName(other) : Keyboard.FocusedElement?.GetType().Name ?? "nothing")}, not on task C");
            Assert.Equal(new IInputElement[] { fresh }, moves);
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25b: an edit above the reader's task
    /// list moves the list to a later
    /// block. A separate list with the same task ("twin") stood at the index
    /// the reader's list stood at, with as many like check boxes, so the keys
    /// went to the inserted task; with the paragraphs below the list taken
    /// away in the same edit ("balanced"), the note kept its number of blocks
    /// and the block at that index kept its text. A block is now matched by
    /// its index only where every block keeps its text, in order; otherwise
    /// the child must be alone of its kind in the old document and in the new
    /// blocks. Two like tasks stand in the new ones, so the keys land on the
    /// view, in one focus change. A line inserted above ("moved") leaves the
    /// task alone of its kind, so the keys follow it to its new
    /// block.</summary>
    [Theory]
    [InlineData("twin")]
    [InlineData("balanced")]
    [InlineData("moved")]
    public void AnInsertionAboveTheReadersListGivesTheKeysOnlyToATaskAloneOfItsKind(string inserted)
    {
        RunSta(() =>
        {
            using var harness = Open($"cb46-keys-above-{inserted}", "Tasks.\n\n- [ ] same task\n\nAfter one.\n\nAfter two.\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            CheckBox held = ElementsOf<CheckBox>(surface.Document).Single();
            int blocks = surface.Document.Blocks.Count;
            Assert.True(held.Focus(), "premise: the task's check box took the keys");
            Assert.True(PumpedDispatcher.PumpUntil(() => held.IsKeyboardFocused), "premise: the task's check box holds the keys");
            Window window = Window.GetWindow(surface)!;
            var moves = new List<IInputElement>();
            KeyboardFocusChangedEventHandler record = (_, e) => moves.Add(e.NewFocus);
            Keyboard.AddGotKeyboardFocusHandler(window, record);

            string text = harness.Tab.Text;
            int at = text.IndexOf("- [ ] same task", StringComparison.Ordinal);
            if (inserted == "balanced")
            {
                int below = text.IndexOf("\nAfter one.", StringComparison.Ordinal);
                harness.Tab.EditorDocument!.Replace(below, text.Length - below, string.Empty);
            }
            harness.Tab.EditorDocument!.Insert(at, inserted == "moved" ? "A line above the list.\n\n" : "- [ ] same task\n\nBetween the lists.\n\n");
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Keyboard.RemoveGotKeyboardFocusHandler(window, record);

            CheckBox[] boxes = [.. ElementsOf<CheckBox>(surface.Document)];
            Assert.Equal(inserted == "moved" ? 1 : 2, boxes.Length);
            Assert.DoesNotContain(held, boxes);
            Assert.True(inserted != "balanced" || surface.Document.Blocks.Count == blocks, "premise: the balanced edit kept the number of blocks");
            IInputElement expected = inserted == "moved" ? boxes[0] : surface;
            string KeysOnTask() => Keyboard.FocusedElement switch
            {
                CheckBox box when inserted != "moved" && ReferenceEquals(box, boxes[0]) => "the inserted list's task",
                CheckBox => "the reader's task",
                { } other => other.GetType().Name,
                null => "nothing",
            };
            Assert.True(
                ReferenceEquals(expected, Keyboard.FocusedElement),
                $"the redraw left the keys on {KeysOnTask()}, not on {(inserted == "moved" ? "the reader's task" : "the view")}");
            Assert.Equal(new IInputElement[] { expected }, moves);
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25b: a callout's title is a line, not an
    /// element that takes the keys (its element folds through Invoke, and its
    /// only focusable part is a link in it). A reader on the title has the
    /// keys on the view and the caret on the title, and a redraw keeps both,
    /// so Space then folds the callout. A guard: main keeps both too, by the
    /// caret's block anchor.</summary>
    [Theory]
    [InlineData("heal")]
    [InlineData("save")]
    [InlineData("prefs")]
    public void ARedrawKeepsTheKeysAndTheCaretOnACalloutsTitle(string redraw)
    {
        RunSta(() =>
        {
            using var harness = Open($"cb46-title-caret-{redraw}", KeysNote, hosted: true, files: EmbedFiles);
            ReadingSurface surface = harness.Surface;
            Assert.True(surface.Focus(), "premise: the surface takes focus");
            Assert.True(PumpedDispatcher.PumpUntil(() => surface.IsKeyboardFocused), "premise: the surface holds the keys");
            surface.CaretPosition = TitleStart(Title(surface, "C3 expanded"));
            int applies = harness.Applies;

            Redraw(harness, redraw);

            Assert.True(harness.Applies > applies, $"premise: the {redraw} redrew the view");
            Assert.True(surface.IsKeyboardFocused, $"the {redraw} moved the keys to {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}");
            Assert.Same(Title(surface, "C3 expanded"), surface.CaretPosition.Paragraph);
            harness.Announced.Clear();
            Assert.True(PressSpace(surface), $"Space on the title after the {redraw} did nothing");
            Assert.Equal(new[] { "Collapsed." }, Toggles(harness));
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25b: a redraw whose new blocks hold no
    /// child like the one that held the keys (an edit took the link out of its
    /// line) lands the keys on the view, in one focus change, as main did for
    /// every redraw.</summary>
    [Fact]
    public void ARedrawWhoseChildIsGoneLandsTheKeysOnTheView()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-keys-gone", KeysNote, hosted: true, files: EmbedFiles);
            ReadingSurface surface = harness.Surface;
            Hyperlink held = KeysHolder(surface, "link", "prefs");
            Assert.True(held.Focus(), "premise: the link took the keys");
            Assert.True(PumpedDispatcher.PumpUntil(() => held.IsKeyboardFocused), "premise: the link holds the keys");
            Window window = Window.GetWindow(surface)!;
            var moves = new List<IInputElement>();
            KeyboardFocusChangedEventHandler record = (_, e) => moves.Add(e.NewFocus);
            Keyboard.AddGotKeyboardFocusHandler(window, record);

            int at = harness.Tab.Text.IndexOf("[[Nowhere]]", StringComparison.Ordinal);
            harness.Tab.EditorDocument!.Replace(at, "[[Nowhere]]".Length, "Nowhere");
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Keyboard.RemoveGotKeyboardFocusHandler(window, record);

            Assert.Contains("Go to Nowhere now.", DocumentText(surface), StringComparison.Ordinal);
            Assert.DoesNotContain(ElementsOf<Hyperlink>(surface.Document), link => link.Tag is ReadingInlineRunKind.Wikilink { Target: "Nowhere" });
            Assert.Same(surface, Keyboard.FocusedElement);
            Assert.Equal(new IInputElement[] { surface }, moves);
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25b: the note for the
    /// Copy code facts. An outer callout holds an inner one with a code block
    /// and then a code block of its own, so both Copy code links stand in one
    /// top-level block, with the one destination every Copy code link
    /// has.</summary>
    private static string CopyCodeNote(string inner, string outer) =>
        "Before.\n\n> [!note]+ Outer\n> Outer body.\n>\n> > [!tip]+ Inner\n> > ```\n> > " + inner
        + "\n> > ```\n>\n> ```\n> " + outer + "\n> ```\n\nAfter.\n";

    private static Hyperlink[] CopyCodeLinks(ReadingSurface surface) =>
        [.. ElementsOf<Hyperlink>(surface.Document).Where(link => ReadingSemantics.IsCodeCopy(link))];

    /// <summary>What holds the keys, for a message: a Copy code link by the
    /// code it copies.</summary>
    private static string KeysOn() => Keyboard.FocusedElement switch
    {
        Hyperlink { Tag: string code } => $"the Copy code link of {code.Trim()}",
        { } other => other.GetType().Name,
        null => "nothing",
    };

    /// <summary>Gives <paramref name="held"/> the keys, then folds the inner
    /// callout through its element, as a screen reader's collapse does (the
    /// fold moves no keys itself), and returns each focus change the fold
    /// made.</summary>
    private static List<IInputElement> FoldTheInnerCalloutUnder(ReadingDiagramTests.StageHarness harness, Hyperlink held)
    {
        ReadingSurface surface = harness.Surface;
        Assert.True(held.Focus(), "premise: the Copy code link took the keys");
        Assert.True(PumpedDispatcher.PumpUntil(() => held.IsKeyboardFocused), "premise: the Copy code link holds the keys");
        Window window = Window.GetWindow(surface)!;
        var moves = new List<IInputElement>();
        KeyboardFocusChangedEventHandler record = (_, e) => moves.Add(e.NewFocus);
        Keyboard.AddGotKeyboardFocusHandler(window, record);
        int applies = harness.Applies;

        ReadingCalloutPeer peer = CalloutPeers(surface).Single(candidate => candidate.GetName().Contains("Inner", StringComparison.Ordinal));
        ((IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse)).Collapse();
        PumpedDispatcher.Drain();
        Keyboard.RemoveGotKeyboardFocusHandler(window, record);

        Assert.True(harness.Applies > applies, "premise: the fold redrew the view");
        Assert.True(CalloutOf(surface, "Inner").Folded, "premise: the inner callout folded");
        Assert.True(CopyCodeLinks(surface).Length == 1, "premise: the fold took the inner block's Copy code link away");
        return moves;
    }

    /// <summary>Plan 47 CB-46 PR 46-25b: the keys on the
    /// inner block's Copy code link, and a fold of the inner callout that
    /// takes that link away. Every Copy code link has the one destination, so
    /// the outer block's link stood first among links to it: the keys went
    /// there, and Enter copied the other block's code. A link is now told
    /// apart by its payload, the code it copies ("unlike"), and where links
    /// like it repeat ("twin": both blocks hold the same code) it is found
    /// only where its block holds as many as before. Neither match is
    /// certain, so the keys land on the view, in one focus change.</summary>
    [Theory]
    [InlineData("unlike")]
    [InlineData("twin")]
    public void AFoldThatTakesAwayTheCopyCodeLinkWithTheKeysLandsThemOnTheView(string blocks)
    {
        RunSta(() =>
        {
            using var harness = Open($"cb46-copy-gone-{blocks}", CopyCodeNote("alpha()", blocks == "twin" ? "alpha()" : "beta()"), hosted: true);
            ReadingSurface surface = harness.Surface;
            Hyperlink[] links = CopyCodeLinks(surface);
            Assert.Equal(2, links.Length);

            List<IInputElement> moves = FoldTheInnerCalloutUnder(harness, links[0]);

            Assert.True(ReferenceEquals(surface, Keyboard.FocusedElement), $"the fold left the keys on {KeysOn()}, not on the view");
            Assert.Equal(new IInputElement[] { surface }, moves);
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25b, the guard: the
    /// keys on the outer block's Copy code link, the one link in its block
    /// that copies its code, come back to it when a fold takes the inner
    /// block's link away, in one focus change, and Enter there copies its own
    /// code. Main found the link by its place among links to the one
    /// destination, which the fold moved, and gave the keys to the
    /// view.</summary>
    [Fact]
    public void AFoldBesideAUniqueCopyCodeLinkGivesItTheKeysBack()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-copy-kept", CopyCodeNote("alpha()", "beta()"), hosted: true);
            ReadingSurface surface = harness.Surface;
            Hyperlink held = CopyCodeLinks(surface).Single(link => link.Tag is string code && code.Contains("beta", StringComparison.Ordinal));

            List<IInputElement> moves = FoldTheInnerCalloutUnder(harness, held);

            Hyperlink fresh = Assert.Single(CopyCodeLinks(surface));
            Assert.False(ReferenceEquals(held, fresh), "premise: the fold replaced the link");
            Assert.True(ReferenceEquals(fresh, Keyboard.FocusedElement), $"the fold left the keys on {KeysOn()}, not on the outer block's Copy code link");
            Assert.Equal(new IInputElement[] { fresh }, moves);

            var copied = new List<string>();
            harness.Model.ClipboardForTests = copied.Add;
            PressEnterOnTheKeys(surface);
            Assert.Contains("beta()", Assert.Single(copied), StringComparison.Ordinal);
        });
    }

    /// <summary>The owner's answer 7: a fold and the tab's store survive a
    /// switch to the editor and back and a switch to another tab and back.</summary>
    [Fact]
    public void FoldStateSurvivesAModeSwitchAndATabSwitch()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-mode-tab", files: EmbedFiles);
            ReadingSurface surface = harness.Surface;
            ReadingCallout c3 = CalloutOf(surface, "C3 expanded");
            surface.ToggleCallout(c3, Title(surface, "C3 expanded"));
            void AssertKept(string after)
            {
                Assert.True(harness.Tab.CalloutFoldChoice(c3.Key) == true, $"{after}: the store lost the fold");
                Assert.True(!DocumentText(surface).Contains("C3 body, open.", StringComparison.Ordinal), $"{after}: C3 unfolded");
            }

            harness.Tab.ToggleViewMode();
            harness.Tab.ToggleViewMode();
            surface.Model = harness.Tab.Reading;
            PumpedDispatcher.Drain();
            AssertKept("a mode switch");

            using var other = new WorkspaceTabViewModel(
                harness.Session,
                new WorkspaceTabState(Guid.NewGuid(), new WorkspaceItemState(WorkspaceItemKind.Markdown, "other.md")),
                announce: _ => { },
                startInteractionBackgroundWork: false);
            other.ToggleViewMode();
            surface.Model = other.Reading;
            PumpedDispatcher.Drain();
            Assert.Contains("Other note.", DocumentText(surface), StringComparison.Ordinal);
            surface.Model = harness.Tab.Reading;
            PumpedDispatcher.Drain();
            AssertKept("a tab switch");
        });
    }

    /// <summary>The republish rule (AGENTS.md): a caret on a callout's title
    /// line stays on that line, on the same character, and on that callout's
    /// element across an edit elsewhere, a save and a rescan reload of the
    /// tab.</summary>
    [Fact]
    public void ACaretOnATitleSurvivesARepublish()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-caret-republish", hosted: true);
            ReadingSurface surface = harness.Surface;
            string key = CalloutOf(surface, "C4 collapsed").Key;
            surface.CaretPosition = PositionIn(Title(surface, "C4 collapsed"), "collapsed by default");
            void AssertKept(string after)
            {
                Paragraph? line = surface.CaretPosition.Paragraph;
                Assert.True(
                    line is not null && ReadingSemantics.CalloutOf(line)?.Key == key,
                    $"{after}: the caret left C4's title line (it is on \"{(line is null ? "-" : TextOf(line))}\")");
                Assert.StartsWith(
                    "collapsed by default", surface.CaretPosition.GetTextInRun(LogicalDirection.Forward), StringComparison.Ordinal);
                Assert.Contains(CalloutPeers(surface), peer => ReferenceEquals(peer.Owner, line));
            }

            EditElsewhere(harness, ", edited");
            AssertKept("an edit elsewhere");

            Assert.True(harness.Tab.Save(), "premise: the edit saves");
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            AssertKept("a save");

            harness.Tab.ReplaceItem(harness.Tab.Item);
            surface.Model = harness.Tab.Reading;
            PumpedDispatcher.Drain();
            AssertKept("a rescan reload");
        });
    }

    private const string LinkedTitleNote =
        "Before.\n\n> [!tip]+ [site](https://example.com/callout) starts the title\n> Body line.\n\nAfter.\n";

    /// <summary>R19 (Principal R's question): on a foldable callout whose
    /// title starts with a link, Enter at each lead position (the line's
    /// start, after the type word, after the hidden words, after the spacer,
    /// the space's start) folds, and Enter just before the link (the space's
    /// end) opens the link, as it does before any link; Space at every
    /// position of the title line, the link included, folds.</summary>
    [Fact]
    public void EnterAtEveryLeadPositionOfALinkedTitleFoldsOrOpensTheLink()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-r19", LinkedTitleNote, hosted: true);
            ReadingSurface surface = harness.Surface;
            var opened = new List<string>();
            harness.Model.SetExternalOpenerForTests(url =>
            {
                opened.Add(url);
                return true;
            });
            Assert.True(surface.Focus());
            Assert.True(PumpedDispatcher.PumpUntil(() => surface.IsKeyboardFocused));

            Paragraph Line() => Title(surface, "starts the title");
            var positions = new (string Name, Func<Paragraph, TextPointer> At)[]
            {
                ("the line's start", title => TitleStart(title)),
                ("after the type word", title => title.Inlines.OfType<Run>().First().ContentEnd),
                ("after the hidden words", title => title.Inlines.OfType<Run>().First(ReadingSemantics.IsHiddenSpeech).ContentEnd),
                ("after the spacer", title => title.Inlines.OfType<InlineUIContainer>().First(container => container.Child is ReadingCalloutSpacer).ElementEnd),
                ("the space's start", title => title.Inlines.OfType<Run>().Single(run => run.Text == " ").ContentStart),
                ("just before the link", title => title.Inlines.OfType<Run>().Single(run => run.Text == " ").ContentEnd),
                ("inside the link", title => title.Inlines.OfType<Hyperlink>().Single().ContentStart.GetPositionAtOffset(2)!),
                ("inside the title text", title => PositionIn(title, "the title")),
                ("the line's end", title => title.ContentEnd),
            };
            var wrong = new List<string>();
            foreach ((string name, Func<Paragraph, TextPointer> at) in positions)
            {
                bool lead = name is not ("just before the link" or "inside the link" or "inside the title text" or "the line's end");
                if (lead || name == "just before the link")
                {
                    surface.CaretPosition = at(Line());
                    harness.Announced.Clear();
                    opened.Clear();
                    surface.TryActivateAtCaret();
                    PumpedDispatcher.Drain();
                    string did = Toggles(harness).Count == 1 ? "folds" : opened.Count == 1 ? "opens the link" : "does nothing";
                    string expected = lead ? "folds" : "opens the link";
                    if (did != expected)
                    {
                        wrong.Add($"Enter at {name} {did}, not {expected}");
                    }
                    Unfold();
                }

                surface.CaretPosition = at(Line());
                harness.Announced.Clear();
                opened.Clear();
                PressSpace(surface);
                PumpedDispatcher.Drain();
                if (Toggles(harness).Count != 1 || opened.Count != 0)
                {
                    wrong.Add($"Space at {name}: {Toggles(harness).Count} folds, {opened.Count} links opened");
                }
                Unfold();
            }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));

            void Unfold()
            {
                Paragraph title = Line();
                if (ReadingSemantics.CalloutOf(title) is { Folded: true } callout)
                {
                    surface.ToggleCallout(callout, title);
                    PumpedDispatcher.Drain();
                }
            }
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

    /// <summary>The owner's answer of 2026-11-29 ("Replace Q with O"): the
    /// reading view's callout chords are Ctrl+Alt+O and Ctrl+Alt+Shift+O, and
    /// Ctrl+Alt+Q (taken as a global hotkey on the owner's machine) is no
    /// chord of the view.</summary>
    [Fact]
    public void TheCalloutChordIsCtrlAltO()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-chord-o");
            var navigator = new ReadingNavigator(harness.Surface, _ => { });
            Assert.True(navigator.HandlesChord(Key.O, ModifierKeys.Control | ModifierKeys.Alt));
            Assert.True(navigator.HandlesChord(Key.O, ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift));
            Assert.False(navigator.HandlesChord(Key.Q, ModifierKeys.Control | ModifierKeys.Alt));
            Assert.False(navigator.HandlesChord(Key.Q, ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift));
        });
    }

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

    /// <summary>The red team's M2: a task toggle on an item of a list that
    /// starts before block 250 keeps the caret on that item; the list is in
    /// the first chunk but partial, and still partial after the second (the
    /// item is block 540, in the third).</summary>
    [Fact]
    public void ATaskToggleOnItem280OfAListThatStartsBeforeBlock250KeepsTheCaret()
    {
        RunSta(() =>
        {
            string items = string.Concat(Enumerable.Range(0, 400).Select(index => index == 300 ? "- [ ] the far task\n" : $"- item {index}\n"));
            using var harness = Open("cb26-list-task", Filler(240, "Filler") + items + "\nAfter.\n");
            ReadingSurface surface = harness.Surface;
            ReadingContentViewModel model = harness.Model;
            Paragraph task = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph).Contains("the far task", StringComparison.Ordinal));
            surface.CaretPosition = PositionIn(task, "far");
            Assert.True(surface.TryToggleTaskAtCaret());
            Assert.True(
                PumpedDispatcher.PumpUntil(() => harness.Tab.Text.Contains("- [x] the far task", StringComparison.Ordinal), TimeSpan.FromSeconds(30)),
                "the toggle never saved");
            model.Refresh();
            PumpedDispatcher.Drain();
            Assert.Contains("the far task", TextOf(surface.CaretPosition.Paragraph!), StringComparison.Ordinal);
            Assert.StartsWith("far", surface.CaretPosition.GetTextInRun(LogicalDirection.Forward), StringComparison.Ordinal);
        });
    }

    /// <summary>The red team's M2: a caret in a callout's long list, the
    /// callout straddling blocks 250 and 500, stays on its item across a
    /// republish.</summary>
    [Fact]
    public void ACaretInACalloutsLongListAcrossBlock250SurvivesARepublish()
    {
        RunSta(() =>
        {
            string items = string.Concat(Enumerable.Range(0, 400).Select(index => $"> - long item {index}\n"));
            using var harness = Open("cb26-callout-list", Filler(240, "Filler") + "> [!note]+ Long list\n" + items + "\nAfter.\n");
            ReadingSurface surface = harness.Surface;
            Paragraph item = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph).EndsWith("long item 300", StringComparison.Ordinal));
            surface.CaretPosition = PositionIn(item, "item 300");
            harness.Model.InvalidateForPrefsChange();
            PumpedDispatcher.Drain();
            Assert.EndsWith("long item 300", TextOf(surface.CaretPosition.Paragraph!), StringComparison.Ordinal);
            Assert.StartsWith("item 300", surface.CaretPosition.GetTextInRun(LogicalDirection.Forward), StringComparison.Ordinal);
        });
    }

    /// <summary>The red team's M3: a fold past block 250, with the view
    /// scrolled to the callout, keeps the title in the Text pattern's visible
    /// ranges (CB-21's) once the rebuild's chunks have landed.</summary>
    [Fact]
    public void AFoldPastBlock250KeepsTheTitleInView()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-far-view", Filler(300, "Filler") + "> [!faq]+ Far in view\n> Far body.\n\nAfter.\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph title = Title(surface, "Far in view");
            surface.CaretPosition = TitleStart(title);
            title.BringIntoView();
            surface.UpdateLayout();
            PumpedDispatcher.Drain();
            Assert.True(InView(surface), "premise: the title is in view");
            surface.ToggleCallout(ReadingSemantics.CalloutOf(title)!, title);
            Assert.True(
                PumpedDispatcher.PumpUntil(() =>
                {
                    surface.UpdateLayout();
                    return InView(surface);
                }),
                "the folded title is out of view");
            Assert.Equal(0, TitleStart(Title(surface, "Far in view")).CompareTo(surface.CaretPosition));
        });
    }

    private static bool InView(ReadingSurface surface)
    {
        var provider = (ITextProvider)UIElementAutomationPeer.CreatePeerForElement(surface).GetPattern(PatternInterface.Text);
        ITextRangeProvider caret = provider.GetSelection()[0];
        return provider.GetVisibleRanges().Any(range =>
            range.CompareEndpoints(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.Start) <= 0
            && range.CompareEndpoints(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.End) >= 0);
    }

    /// <summary>The red team's m1: an anchor whose block never arrives (the
    /// note shrank below it) is dropped at the settle, so a later caret is
    /// not overridden by it.</summary>
    [Fact]
    public void AStaleWaitingAnchorIsDropped()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-stale-anchor", Filler(300, "Filler"));
            ReadingSurface surface = harness.Surface;
            Paragraph far = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Filler 280.");
            surface.CaretPosition = PositionIn(far, "280");
            string text = harness.Tab.Text;
            int cut = text.IndexOf("Filler 100.", StringComparison.Ordinal);
            harness.Tab.EditorDocument!.Replace(cut, text.Length - cut, "Filler end.\n");
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Paragraph near = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Filler 50.");
            surface.CaretPosition = PositionIn(near, "50");
            harness.Model.InvalidateForPrefsChange();
            PumpedDispatcher.Drain();
            Assert.Equal("Filler 50.", TextOf(surface.CaretPosition.Paragraph!));
        });
    }

    /// <summary>The red team's m1, its input half: a reader's own key or mouse
    /// press while a caret anchor still waits for its chunk ends the wait, so
    /// the anchor does not pull the caret back when its chunk lands.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AKeyOrAPressWhileACaretWaitsKeepsTheReadersCaret(bool mouse)
    {
        RunSta(() =>
        {
            using var harness = Open(mouse ? "cb26-press-drops-anchor" : "cb26-key-drops-anchor", Filler(700, "Filler"), hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph far = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Filler 600.");
            surface.CaretPosition = PositionIn(far, "600");
            bool moved = false;
            bool waiting = false;
            void Move(FlowDocument _)
            {
                if (moved)
                {
                    return;
                }
                moved = true;
                // Block 600 is in the third chunk, so the anchor still waits.
                waiting = !DocumentText(surface).Contains("Filler 600.", StringComparison.Ordinal);
                if (mouse)
                {
                    surface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = Mouse.PreviewMouseDownEvent,
                    });
                }
                else
                {
                    surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(surface)!, 0, Key.Down)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                    });
                }
                Paragraph near = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Filler 50.");
                surface.CaretPosition = PositionIn(near, "50");
                if (mouse)
                {
                    surface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = Mouse.PreviewMouseUpEvent,
                    });
                }
            }
            harness.Model.BlocksAppended += Move;
            harness.Model.InvalidateForPrefsChange();
            PumpedDispatcher.Drain();
            harness.Model.BlocksAppended -= Move;
            Assert.True(moved && waiting, "premise: the reader moved while the anchor waited for a later chunk");
            Assert.Contains("Filler 699.", DocumentText(surface), StringComparison.Ordinal);
            Assert.Equal("Filler 50.", TextOf(surface.CaretPosition.Paragraph!));
        });
    }

    /// <summary>The red team's L1: a callout element a client held across a
    /// tab switch refuses, rather than folding through the other tab's store.</summary>
    [Fact]
    public void ACalloutElementHeldAcrossATabSwitchRefuses()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-held-peer", files: EmbedFiles);
            ReadingSurface surface = harness.Surface;
            string key = CalloutOf(surface, "C3 expanded").Key;
            ReadingCalloutPeer peer = CalloutPeers(surface).Single(candidate => candidate.GetName() == "Faq callout, C3 expanded by default");
            using var other = new WorkspaceTabViewModel(
                harness.Session,
                new WorkspaceTabState(Guid.NewGuid(), new WorkspaceItemState(WorkspaceItemKind.Markdown, "other.md")),
                announce: harness.Announced.Add,
                startInteractionBackgroundWork: false);
            other.ToggleViewMode();
            surface.Model = other.Reading;
            PumpedDispatcher.Drain();
            harness.Announced.Clear();
            ((IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse)).Collapse();
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            PumpedDispatcher.Drain();
            Assert.Null(other.CalloutFoldChoice(key));
            Assert.Null(harness.Tab.CalloutFoldChoice(key));
            Assert.Empty(harness.Announced);
        });
    }

    /// <summary>The red team's fact weakness: F3 through the Windows build, a
    /// quote's paragraph break leaves no empty line in the built paragraph.</summary>
    [Fact]
    public void AQuotesParagraphBreakLeavesNoEmptyLine()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-quote-break", "> first quoted\n>\n> second quoted\n");
            Paragraph first = Paragraphs(harness.Surface.Document.Blocks).First(paragraph => TextOf(paragraph).StartsWith("first quoted", StringComparison.Ordinal));
            Assert.Equal("first quoted", TextOf(first));
        });
    }

    /// <summary>The red team's fact weakness: an authored title that does not
    /// fold is the type word, the hidden words, the spacer, the space and the
    /// title, with no arrow, and reads type then title.</summary>
    [Fact]
    public void AnAuthoredTitleThatDoesNotFoldHasNoArrow()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-plain-title", "> [!tip] Plain title\n> Plain body.\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph title = Title(surface, "Plain title");
            string shape = string.Join(",", title.Inlines.Select(inline => inline switch
            {
                Run run when ReadingSemantics.IsHiddenSpeech(run) => $"hidden:{run.Text}",
                Run run => $"run:{run.Text}",
                InlineUIContainer { Child: ReadingCalloutSpacer } => "spacer",
                InlineUIContainer { Child: ReadingCalloutArrow } => "arrow",
                _ => inline.GetType().Name,
            }));
            Assert.Equal("run:Tip,hidden: callout, ,spacer,run: ,run:Plain title", shape);
            surface.CaretPosition = TitleStart(title);
            Assert.Equal("Tip callout, Plain title", Spoken(CaretLine(surface)));
        });
    }

    /// <summary>The red team's fact weakness: a CRLF note through the Windows
    /// build: the title line reads with no carriage return, and it folds.</summary>
    [Fact]
    public void ACrlfCalloutNoteBuildsAndFolds()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-crlf", "> [!faq]+ Crlf title\r\n> Crlf body.\r\n>\r\n> Crlf second.\r\n\r\nAfter.\r\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph title = Title(surface, "Crlf title");
            surface.CaretPosition = TitleStart(title);
            Assert.Equal("Faq callout, expanded, Crlf title", Spoken(CaretLine(surface)));
            Assert.DoesNotContain("\r", TextOf(title), StringComparison.Ordinal);
            Paragraph body = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph).StartsWith("Crlf body", StringComparison.Ordinal));
            Assert.Equal("Crlf body.", TextOf(body));
            surface.ToggleCallout(ReadingSemantics.CalloutOf(title)!, title);
            Assert.DoesNotContain("Crlf body.", DocumentText(surface), StringComparison.Ordinal);
            Assert.Contains("After.", DocumentText(surface), StringComparison.Ordinal);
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
            Assert.Equal("Warning Careful", copied);
            Assert.DoesNotContain("▾", copied, StringComparison.Ordinal);
            Assert.DoesNotContain("▸", copied, StringComparison.Ordinal);
            Assert.DoesNotContain("callout", copied, StringComparison.Ordinal);
        });
    }

    /// <summary>Codex round 1: the rich text of a copied title line, and of a
    /// drag, carries its visible text only, as its plain text does; the
    /// spacer and the arrow add no spaces.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACopiedTitleLinesRichTextCarriesOnlyItsVisibleText(bool drag)
    {
        RunSta(() =>
        {
            using var harness = Open(drag ? "cb26-drag-rtf" : "cb26-copy-rtf", "> [!warning]- Careful\n> Body.\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph title = Title(surface, "Careful");
            surface.Selection.Select(title.ContentStart, title.ContentEnd);
            IDataObject data;
            if (drag)
            {
                using var saved = new System.IO.MemoryStream();
                new TextRange(surface.Selection.Start, surface.Selection.End).Save(saved, DataFormats.Rtf);
                data = new DataObject(DataFormats.Rtf, System.Text.Encoding.ASCII.GetString(saved.ToArray()));
                surface.RaiseEvent(new DataObjectCopyingEventArgs(data, isDragDrop: true));
            }
            else
            {
                IDataObject? copied = null;
                DataObject.AddCopyingHandler(surface, (_, e) =>
                {
                    copied = e.DataObject;
                    e.CancelCommand();
                });
                surface.Copy();
                data = copied ?? throw new InvalidOperationException("the copy raised no Copying event");
            }
            Assert.Equal("Warning Careful", (string)data.GetData(DataFormats.UnicodeText)!);
            Assert.Equal("Warning Careful", RtfText((string)data.GetData(DataFormats.Rtf)!).TrimEnd('\r', '\n'));
        });
    }

    /// <summary>Codex round 2: a copy or a drag across callouts keeps every
    /// paragraph break in its rich text: the rich text reads what the plain
    /// text reads, a title and its body on two lines, a folded title and the
    /// text after it too, and a title whose spacer ends it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACopyOfCalloutsKeepsTheirParagraphBreaksInRichText(bool drag)
    {
        RunSta(() =>
        {
            using var harness = Open(
                drag ? "cb26-drag-breaks" : "cb26-copy-breaks",
                "> [!warning]+ Careful\n> Body.\n\n> [!note]- Folded\n> Hidden.\n\nAfter the fold.\n\n> [!tip]\n> Tip body.\n\n> [!info] Plain title\n> Info body.\n\nEnd.\n",
                hosted: true);
            ReadingSurface surface = harness.Surface;
            surface.SelectAll();
            IDataObject data = CopyData(surface, drag);
            string plain = ((string)data.GetData(DataFormats.UnicodeText)!).ReplaceLineEndings("\n").TrimEnd('\n');
            string rich = RtfText((string)data.GetData(DataFormats.Rtf)!).ReplaceLineEndings("\n").TrimEnd('\n');
            Assert.Contains("Warning Careful\nBody.", plain, StringComparison.Ordinal);
            Assert.Contains("Folded\nAfter the fold.", plain, StringComparison.Ordinal);
            Assert.Equal(plain, rich);
        });
    }

    /// <summary>The data a copy of the selection puts on the clipboard, or
    /// a drag of it carries; the clipboard is never touched.</summary>
    private static IDataObject CopyData(ReadingSurface surface, bool drag)
    {
        if (drag)
        {
            using var saved = new System.IO.MemoryStream();
            new TextRange(surface.Selection.Start, surface.Selection.End).Save(saved, DataFormats.Rtf);
            var data = new DataObject(DataFormats.Rtf, System.Text.Encoding.ASCII.GetString(saved.ToArray()));
            surface.RaiseEvent(new DataObjectCopyingEventArgs(data, isDragDrop: true));
            return data;
        }
        IDataObject? copied = null;
        DataObjectCopyingEventHandler handler = (_, e) =>
        {
            copied = e.DataObject;
            e.CancelCommand();
        };
        DataObject.AddCopyingHandler(surface, handler);
        try
        {
            surface.Copy();
        }
        finally
        {
            DataObject.RemoveCopyingHandler(surface, handler);
        }
        return copied ?? throw new InvalidOperationException("the copy raised no Copying event");
    }

    /// <summary>Codex round 2: a fold made while a refresh is in flight that
    /// then fails (the content stays on screen) still folds that content.</summary>
    [Fact]
    public void AFoldDuringARefreshThatFailsFolds()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-failed-refresh-fold");
            ReadingSurface surface = harness.Surface;
            bool folded = false;
            harness.Model.FetchFaultForTests = () =>
            {
                if (!folded)
                {
                    folded = true;
                    surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
                }
                return new System.IO.IOException("the refresh fails");
            };
            harness.Announced.Clear();
            harness.Model.Refresh();
            harness.Model.FetchFaultForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(folded, "premise: the fold came during the refresh");
            Assert.Equal(new[] { "Collapsed." }, Toggles(harness));
            Assert.DoesNotContain("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            Assert.True(CalloutOf(surface, "C3 expanded").Folded);
        });
    }

    /// <summary>The merge judge's M1: a fold's rebuild runs inside the
    /// projection's terminal boundary, as every other build does. A builder
    /// fault in the fold's first chunk, from Space on the title, ends there:
    /// the key handler returns, the failure is recorded and stands, the
    /// content the reader had stays, and the retry the failure sentence asks
    /// for (a refresh) builds the note as it was shown, since the failed fold
    /// put the reader's choice back (the delta red team's F2).</summary>
    [Fact]
    public void AFoldWhoseBuildThrowsEndsAtTheTerminalBoundary()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-fold-build-throws", hosted: true);
            ReadingSurface surface = harness.Surface;
            Assert.True(surface.Focus(), "premise: the surface takes focus");
            Assert.True(PumpedDispatcher.PumpUntil(() => surface.IsKeyboardFocused), "premise: the surface holds the keys");
            surface.CaretPosition = TitleStart(Title(surface, "C3 expanded"));
            var fault = new InvalidOperationException("the builder fails on the fold's first chunk");
            int faults = 0;
            harness.Model.BuildFaultForTests = start => start == 0 && faults++ == 0 ? fault : null;
            Exception? escaped = Record.Exception(() => PressSpace(surface));
            harness.Model.BuildFaultForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(escaped is null, $"the fold's build fault escaped the key handler: {escaped?.GetType().Name}: {escaped?.Message}");
            Assert.Equal(1, faults);
            Assert.Same(fault, harness.Model.LastTerminalFailureForTests);
            Assert.True(harness.Model.LastRefreshFailed, "the failure does not stand, so a recovery rescan would skip the note");
            Assert.Contains("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);

            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Assert.Contains("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            Assert.False(CalloutOf(surface, "C3 expanded").Folded);
            Assert.False(harness.Model.LastRefreshFailed);
        });
    }

    /// <summary>The merge judge's M1, its memo half: a fold whose first chunk
    /// fails in the surface's merge, after the model published it, shows the
    /// failure notice, and the retry the failure sentence asks for (a
    /// refresh) builds the note again instead of matching the memo of the
    /// projection the notice replaced.</summary>
    [Fact]
    public void AFoldWhoseMergeFailsShowsTheNoticeAndARefreshBuildsAgain()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-fold-merge-throws", hosted: true);
            ReadingSurface surface = harness.Surface;
            Action? probe = ReadingSurface.ApplyProbeForTests;
            bool fail = true;
            ReadingSurface.ApplyProbeForTests = () =>
            {
                probe?.Invoke();
                if (fail)
                {
                    fail = false;
                    throw new InvalidOperationException("the surface's merge fails on the fold's build");
                }
            };
            try
            {
                surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
            }
            finally
            {
                ReadingSurface.ApplyProbeForTests = probe;
            }
            PumpedDispatcher.Drain();
            Assert.False(fail, "premise: the fold's merge failed");
            Assert.True(harness.Model.PublishedFailureNotice, "premise: the failure notice replaced the content");

            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Assert.False(harness.Model.PublishedFailureNotice, "the retry matched the memo of the projection the notice replaced");
            Assert.Contains("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25 (#2114): a refresh whose first chunk
    /// throws in the surface's merge shows the failure notice in place of the
    /// note. When the note then returns to the text the view last showed in
    /// full (an undo, a sync that restores the file), its refresh builds the
    /// note again: the notice dropped the memo of the projection it replaced,
    /// so the return is no memo hit that keeps the notice.</summary>
    [Fact]
    public void AReturnToTheTextShownBeforeARefreshsMergeThrewBuildsAgain()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-refresh-merge-throws", "First paragraph.\n\nSecond paragraph.\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            string shown = harness.Tab.Text;
            int at = shown.IndexOf("Second", StringComparison.Ordinal);
            harness.Tab.EditorDocument!.Replace(at, "Second".Length, "Changed");
            Action? probe = ReadingSurface.ApplyProbeForTests;
            bool fail = true;
            ReadingSurface.ApplyProbeForTests = () =>
            {
                probe?.Invoke();
                if (fail)
                {
                    fail = false;
                    throw new InvalidOperationException("the surface's merge throws on the refresh's build");
                }
            };
            try
            {
                harness.Model.Refresh();
            }
            finally
            {
                ReadingSurface.ApplyProbeForTests = probe;
            }
            PumpedDispatcher.Drain();
            Assert.False(fail, "premise: the refresh's merge threw");
            Assert.True(harness.Model.PublishedFailureNotice, "premise: the failure notice replaced the content");

            harness.Tab.EditorDocument!.Replace(at, "Changed".Length, "Second");
            Assert.True(harness.Tab.Text == shown, "premise: the note is back to the text the view last showed in full");
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Assert.False(harness.Model.PublishedFailureNotice, "the refresh of the earlier text matched the memo of the projection the notice replaced, and the notice stayed");
            Assert.Contains("Second paragraph.", DocumentText(surface), StringComparison.Ordinal);
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25 (#2023): the
    /// republish a Created event now starts for a view that published an
    /// unresolved link leaves the reader where they were: the caret on its
    /// line and character, and the keys on the surface.</summary>
    [Fact]
    public void AHealedLinksRepublishKeepsTheCaretAndTheKeys()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-healed-link-caret", "Go to [[Draft]] now.\n\nAfter the link, a line the caret sits on.\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            Assert.True(surface.Focus(), "premise: the surface takes focus");
            Assert.True(PumpedDispatcher.PumpUntil(() => surface.IsKeyboardFocused), "premise: the surface holds the keys");
            Paragraph line = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "After the link, a line the caret sits on.");
            surface.CaretPosition = PositionIn(line, "the caret");
            int applies = harness.Applies;

            _ = harness.Session.CreateExclusive("Draft.md", "# Draft\n");
            harness.Model.NotifyVaultFileChanged(FileChangeKind.Created, "Draft.md");
            PumpedDispatcher.Drain();

            Assert.True(harness.Applies > applies, "premise: the Created event republished the view");
            Paragraph? now = surface.CaretPosition.Paragraph;
            Assert.Equal("After the link, a line the caret sits on.", now is null ? "-" : TextOf(now));
            Assert.StartsWith("the caret", surface.CaretPosition.GetTextInRun(LogicalDirection.Forward), StringComparison.Ordinal);
            Assert.True(surface.IsKeyboardFocused, $"the keys left the surface for {Keyboard.FocusedElement?.ToString() ?? "nothing"}");
        });
    }

    /// <summary>The merge judge's M6: a fold's rebuild repeats no degraded
    /// notice, but a terminal failure during it is still spoken: a builder
    /// fault in a later chunk of a long note's fold replaces the content with
    /// the failure notice and says so.</summary>
    [Fact]
    public void AFailureDuringAFoldsRebuildIsSpoken()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-fold-rebuild-fails", "> [!faq]+ Long fold\n> Long fold body.\n\n" + Filler(400, "Filler"));
            ReadingSurface surface = harness.Surface;
            int faults = 0;
            harness.Model.BuildFaultForTests = start => start > 0 && faults++ == 0
                ? new InvalidOperationException("the builder fails on a later chunk")
                : null;
            harness.Announced.Clear();
            Exception? escaped = Record.Exception(() => surface.ToggleCallout(CalloutOf(surface, "Long fold"), Title(surface, "Long fold")));
            harness.Model.BuildFaultForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(escaped is null && faults == 1, $"premise: the fault was met in the fold's later chunk inside the boundary ({escaped?.GetType().Name}, {faults} faults)");
            Assert.True(harness.Model.PublishedFailureNotice, "premise: the failure notice replaced the content");
            Assert.Contains(
                harness.Announced.OfType<A11yEvent.HostComposed>().Select(Rendered),
                text => text.StartsWith("Reading view could not load this note.", StringComparison.Ordinal));
        });
    }

    /// <summary>Found during the merge judge's fixes, beside M1: a projection
    /// whose later chunk fails ends its stream with the failure. With the
    /// caret far down the note, in a later top-level block, the fold sets no
    /// caret plan; the merge's deferred caret anchor waits for the chunk that
    /// holds the caret. A reader's key then finishes a live stream, and it
    /// must not resume the failed one after the failure notice (which would
    /// then count as a complete projection, so the next refresh would keep
    /// it). The next refresh builds the whole note again. This harness builds
    /// its reading model synchronously, so the later chunk's fault is met
    /// inside the fold's own boundary, which puts the reader's choice back
    /// (the delta red team's F2), and the refresh shows the callout open. In
    /// the app later chunks stream in dispatcher steps of their own and the
    /// put-back does not run for them (#1955, the CB-26 entry's R1), so the
    /// last two asserts hold in this harness only.</summary>
    [Fact]
    public void AKeyAfterAFoldsRebuildFailedMidStreamLeavesTheNoticeAlone()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-failed-stream-key", "> [!faq]+ Long fold\n> Long fold body.\n\n" + Filler(600, "Filler"), hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph far = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Filler 500.");
            surface.CaretPosition = PositionIn(far, "500");
            int faults = 0;
            harness.Model.BuildFaultForTests = start => start > 0 && faults++ == 0
                ? new InvalidOperationException("the builder fails on a later chunk")
                : null;
            Exception? escaped = Record.Exception(() => surface.ToggleCallout(CalloutOf(surface, "Long fold"), Title(surface, "Long fold")));
            harness.Model.BuildFaultForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(escaped is null && faults == 1 && harness.Model.PublishedFailureNotice, $"premise: the fold's later chunk failed inside the boundary and the notice is shown ({escaped?.GetType().Name}, {faults} faults)");

            surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(surface)!, 0, Key.Down)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            });
            PumpedDispatcher.Drain();
            Assert.DoesNotContain("Filler 550.", DocumentText(surface), StringComparison.Ordinal);
            Assert.False(harness.Model.ProjectionComplete, "the notice and a resumed stream's chunks count as a complete projection");

            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Assert.Contains("Filler 599.", DocumentText(surface), StringComparison.Ordinal);

            // This harness only: its synchronous build met the later chunk's
            // fault inside the fold's own boundary, which put the reader's
            // choice back. In the app the chunk streams in a step of its own,
            // and the fold is kept (#1955, the CB-26 entry's R1).
            Assert.Contains("Long fold body.", DocumentText(surface), StringComparison.Ordinal);
            Assert.False(CalloutOf(surface, "Long fold").Folded);
        });
    }

    /// <summary>The delta red team's F2: a fold whose rebuild fails puts the
    /// reader's choice back, so the tab's store, the element's state and the
    /// shown title agree, and a later build does not fold into the same fault
    /// again: with a fault on every build that folds the callout, the next
    /// refresh reads the note. The reader hears "Collapsed." and then the
    /// failure sentence, in that order.</summary>
    [Fact]
    public void AFoldWhoseRebuildFailsPutsTheReadersChoiceBack()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-fold-fails-put-back", hosted: true);
            ReadingSurface surface = harness.Surface;
            string key = CalloutOf(surface, "C3 expanded").Key;
            harness.Model.BuildFaultForTests = _ => harness.Tab.CalloutFoldChoice(key) == true
                ? new InvalidOperationException("the builder fails on every build that folds C3")
                : null;
            harness.Announced.Clear();
            surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
            PumpedDispatcher.Drain();
            Assert.True(harness.Model.LastRefreshFailed, "premise: the fold's rebuild failed");
            Assert.Equal(
                new[] { "Collapsed.", "Reading view could not load this note. Switch to the editor to keep working, then toggle reading mode to retry." },
                harness.Announced.Select(Rendered).ToArray());
            Assert.Contains("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            Assert.NotEqual<bool?>(true, harness.Tab.CalloutFoldChoice(key));
            Assert.False(CalloutOf(surface, "C3 expanded").Folded);
            ReadingCalloutPeer element = UIElementAutomationPeer.CreatePeerForElement(surface).GetChildren()
                .OfType<ReadingCalloutPeer>()
                .Single(peer => peer.GetName().Contains("C3 expanded", StringComparison.Ordinal));
            Assert.Equal(ExpandCollapseState.Expanded, element.ExpandCollapseState);

            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Assert.False(harness.Model.LastRefreshFailed, "the next refresh folded into the same fault");
            Assert.Contains("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            harness.Model.BuildFaultForTests = null;
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25 (#1955, 7269240331.5): a fold made
    /// while a refresh is in flight waits for the refresh, and when that
    /// waiting rebuild throws, the reader's choice goes back as it does for a
    /// fold that rebuilt at once: the store agrees with the content kept on
    /// screen, and the next refresh reads the note instead of folding into
    /// the same fault.</summary>
    [Fact]
    public void AFoldQueuedBehindARefreshWhoseRebuildThrowsPutsTheReadersChoiceBack()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-queued-fold-throws");
            ReadingSurface surface = harness.Surface;
            string key = CalloutOf(surface, "C3 expanded").Key;
            bool folded = false;
            harness.Model.FetchStageHookForTests = _ =>
            {
                if (!folded)
                {
                    folded = true;
                    surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
                }
            };
            harness.Model.BuildFaultForTests = _ => harness.Tab.CalloutFoldChoice(key) == true
                ? new InvalidOperationException("the builder throws on every build that folds C3")
                : null;
            harness.Model.Refresh();
            harness.Model.FetchStageHookForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(folded, "premise: the fold came during the refresh");
            Assert.True(harness.Model.LastRefreshFailed, "premise: the queued fold's rebuild threw");
            Assert.Contains("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            Assert.NotEqual<bool?>(true, harness.Tab.CalloutFoldChoice(key));
            Assert.False(CalloutOf(surface, "C3 expanded").Folded);

            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Assert.False(harness.Model.LastRefreshFailed, "the next refresh folded into the same fault");
            Assert.Contains("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            harness.Model.BuildFaultForTests = null;
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25 (#1955, 7269240331.7): a fold of a note
    /// that fits one chunk completes inside the fold's own step, and a
    /// handler of the completion that throws after the folded document is
    /// shown ends the step in the failure sentence. The folded document stays
    /// on screen, so the reader's choice stays with it: the store, the
    /// element and the screen all say folded.</summary>
    [Fact]
    public void AFoldShownBeforeACompletionHandlerThrowsKeepsTheReadersChoice()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-fold-completion-throws");
            ReadingSurface surface = harness.Surface;
            string key = CalloutOf(surface, "C3 expanded").Key;
            bool thrown = false;
            void ThrowOnce()
            {
                if (!thrown)
                {
                    thrown = true;
                    throw new InvalidOperationException("a completion handler throws after the folded document is shown");
                }
            }
            harness.Model.ProjectionCompleted += ThrowOnce;
            surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
            harness.Model.ProjectionCompleted -= ThrowOnce;
            PumpedDispatcher.Drain();
            Assert.True(thrown && harness.Model.LastRefreshFailed, $"premise: the completion handler threw inside the fold's step ({thrown}, {harness.Model.LastRefreshFailed})");
            Assert.DoesNotContain("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            Assert.True(CalloutOf(surface, "C3 expanded").Folded, "premise: the folded document is shown");
            Assert.Equal<bool?>(true, harness.Tab.CalloutFoldChoice(key));
        });
    }

    /// <summary>Plan 47 CB-46 PR 46-25: a fold made while a
    /// refresh of a changed note is fetching is in the store the refresh's
    /// build reads, so the refresh shows it folded. When the fold's own
    /// rebuild, queued behind the refresh, then throws, the content kept is
    /// that folded projection, so the reader's choice stays with it: the
    /// store, the element and the screen all say folded.</summary>
    [Fact]
    public void AFoldARefreshAlreadyShowedKeepsTheReadersChoiceWhenItsQueuedRebuildThrows()
    {
        RunSta(() =>
        {
            using var harness = Open("cb46-queued-fold-shown");
            ReadingSurface surface = harness.Surface;
            string key = CalloutOf(surface, "C3 expanded").Key;
            int at = harness.Tab.Text.IndexOf("Line before C1.", StringComparison.Ordinal);
            harness.Tab.EditorDocument!.Replace(at, "Line before C1.".Length, "Line before C1, edited.");
            bool folded = false;
            harness.Model.FetchStageHookForTests = _ =>
            {
                if (!folded)
                {
                    folded = true;
                    surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
                }
            };
            int foldedBuilds = 0;
            harness.Model.BuildFaultForTests = start => start == 0 && harness.Tab.CalloutFoldChoice(key) == true && foldedBuilds++ == 1
                ? new InvalidOperationException("the builder throws on the second build that folds C3")
                : null;
            harness.Model.Refresh();
            harness.Model.FetchStageHookForTests = null;
            harness.Model.BuildFaultForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(folded && foldedBuilds == 2, $"premise: the fold came during the refresh, and its queued rebuild met the fault ({folded}, {foldedBuilds} folded builds)");
            Assert.True(harness.Model.LastRefreshFailed, "premise: the queued rebuild threw");
            Assert.Contains("Line before C1, edited.", DocumentText(surface), StringComparison.Ordinal);
            Assert.DoesNotContain("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            Assert.True(CalloutOf(surface, "C3 expanded").Folded, "premise: the refresh's projection shows C3 folded");
            Assert.Equal<bool?>(true, harness.Tab.CalloutFoldChoice(key));
        });
    }

    /// <summary>The merge judge's M3 (a regression against main): a
    /// republish of a note that shrank below the caret's block puts the caret
    /// at the document's end, as main's merge did, in a short note, in one
    /// that was past block 250 and now fits one chunk, and in one still past
    /// it.</summary>
    [Theory]
    [InlineData(60, 20, 55)]
    [InlineData(300, 100, 280)]
    [InlineData(700, 400, 600)]
    public void ARepublishOfANoteThatShrankBelowTheCaretPutsItAtTheEnd(int paragraphs, int kept, int at)
    {
        RunSta(() =>
        {
            using var harness = Open($"cb26-shrunk-{paragraphs}", Filler(paragraphs, "Filler"));
            ReadingSurface surface = harness.Surface;
            Paragraph far = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == $"Filler {at}.");
            surface.CaretPosition = PositionIn(far, at.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string text = harness.Tab.Text;
            int cut = text.IndexOf($"Filler {kept}.", StringComparison.Ordinal);
            harness.Tab.EditorDocument!.Replace(cut, text.Length - cut, "Filler end.\n");
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            // Where main's merge put it (measured on main's build): on the last
            // line, after its last character.
            Paragraph? now = surface.CaretPosition.Paragraph;
            string where = now is null ? "-" : TextOf(now);
            string after = surface.CaretPosition.GetTextInRun(LogicalDirection.Forward);
            Assert.True(
                where == "Filler end." && after.Length == 0 && ReferenceEquals(now, surface.Document.Blocks.LastBlock),
                $"the caret is on \"{where}\" before \"{after}\", not at the document's end");
        });
    }

    /// <summary>The merge judge's M2, its modifier half: Ctrl or Shift
    /// pressed alone while a fold waits behind a refresh's fetch is no
    /// reader's move, so the fold's caret plan stands, and the caret, which
    /// was in the folded body, lands at the start of the title's line.</summary>
    [Theory]
    [InlineData(Key.LeftCtrl)]
    [InlineData(Key.LeftShift)]
    public void AModifierAloneKeepsAWaitingFoldsCaret(Key modifier)
    {
        RunSta(() =>
        {
            using var harness = Open($"cb26-modifier-{modifier}", "> [!note]+ Alpha\n> Alpha body.\n\nAfter.\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph body = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Alpha body.");
            surface.CaretPosition = PositionIn(body, "body");
            bool pressed = false;
            harness.Model.FetchStageHookForTests = _ =>
            {
                if (!pressed)
                {
                    pressed = true;
                    surface.ToggleCallout(CalloutOf(surface, "Alpha"), Title(surface, "Alpha"));
                    surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(surface)!, 0, modifier)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                    });
                }
            };
            harness.Model.Refresh();
            harness.Model.FetchStageHookForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(pressed, "premise: the fold and the key came during the refresh");
            Assert.True(CalloutOf(surface, "Alpha").Folded);
            Paragraph? now = surface.CaretPosition.Paragraph;
            Assert.True(
                TitleStart(Title(surface, "Alpha")).CompareTo(surface.CaretPosition) == 0,
                $"the caret is on \"{(now is null ? "-" : TextOf(now))}\" at {(now is null ? -1 : now.ContentStart.GetOffsetToPosition(surface.CaretPosition))}, not at the title's start");
        });
    }

    /// <summary>Codex round 2: a fold made while a refresh is in flight, then
    /// the reader leaves the reading view before it lands (the refresh is
    /// retired), shows folded when the reader comes back to the content the
    /// surface kept.</summary>
    [Fact]
    public void AFoldQueuedWhenTheSurfaceDetachesLandsOnTheReturn()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-detach-fold");
            ReadingSurface surface = harness.Surface;
            bool folded = false;
            harness.Model.FetchStageHookForTests = _ =>
            {
                if (!folded)
                {
                    folded = true;
                    surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
                    surface.Model = null;
                }
            };
            harness.Model.Refresh();
            harness.Model.FetchStageHookForTests = null;
            PumpedDispatcher.Drain();
            surface.Model = harness.Model;
            PumpedDispatcher.Drain();
            Assert.True(folded, "premise: the fold came during the refresh");
            Assert.DoesNotContain("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            Assert.True(CalloutOf(surface, "C3 expanded").Folded);
        });
    }

    /// <summary>Codex round 2: a fold made while a refresh streams its later
    /// chunks, with the caret after the callout in the same top-level block,
    /// keeps the caret there; the refresh's own chunks, built before the
    /// fold, do not take the fold's caret plan.</summary>
    [Fact]
    public void AFoldMadeWhileARefreshStreamsKeepsTheCaretAfterTheCallout()
    {
        RunSta(() =>
        {
            using var harness = Open(
                "cb26-refresh-fold-caret",
                "> [!note]+ Outer\n> > [!tip]+ Inner\n> > Long body.\n>\n> Z after inner.\n\n" + Filler(600, "Filler"));
            ReadingSurface surface = harness.Surface;
            bool folded = false;
            void Fold(FlowDocument _)
            {
                if (folded)
                {
                    return;
                }
                folded = true;
                Paragraph z = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Z after inner.");
                surface.CaretPosition = PositionIn(z, "Z after");
                Paragraph inner = Title(surface, "Inner");
                surface.ToggleCallout(ReadingSemantics.CalloutOf(inner)!, inner);
            }
            harness.Model.BlocksAppended += Fold;
            harness.Model.InvalidateForPrefsChange();
            harness.Model.BlocksAppended -= Fold;
            PumpedDispatcher.Drain();
            Assert.True(folded, "premise: the fold came while the refresh streamed");
            Assert.True(CalloutOf(surface, "Inner").Folded);
            Assert.Equal("Z after inner.", TextOf(surface.CaretPosition.Paragraph!));
            Assert.StartsWith("Z after", surface.CaretPosition.GetTextInRun(LogicalDirection.Forward), StringComparison.Ordinal);
        });
    }

    /// <summary>Codex round 2: two Space presses on a title past block 250,
    /// the second while the first press's rebuild streams, fold and unfold.</summary>
    [Fact]
    public void TwoSpacePressesOnATitlePastBlock250FoldAndUnfold()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-far-space-twice", Filler(1500, "Filler") + "> [!faq]+ Far title\n> Far body.\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            Assert.True(surface.Focus(), "premise: the surface takes focus");
            Assert.True(PumpedDispatcher.PumpUntil(() => surface.IsKeyboardFocused), "premise: the surface holds the keys");
            surface.CaretPosition = TitleStart(Title(surface, "Far title"));
            harness.Announced.Clear();
            bool pressed = false;
            void SecondPress(FlowDocument _)
            {
                if (pressed)
                {
                    return;
                }
                pressed = true;
                PressSpace(surface);
            }
            harness.Model.BlocksAppended += SecondPress;
            bool first = PressSpace(surface);
            harness.Model.BlocksAppended -= SecondPress;
            PumpedDispatcher.Drain();
            Assert.True(first, "the first Space did nothing");
            Assert.True(pressed, "premise: the second Space came while the rebuild streamed");
            Assert.Equal(new[] { "Collapsed.", "Expanded." }, Toggles(harness));
            Assert.Contains("Far body.", DocumentText(surface), StringComparison.Ordinal);
        });
    }

    /// <summary>Codex round 2: a key pressed while a fold's rebuild streams,
    /// before the folded title past block 250 is back, acts from the title,
    /// not from wherever the first chunk left the caret.</summary>
    [Fact]
    public void AKeyDuringAFoldsRebuildPastBlock250ActsFromTheTitle()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-far-key", Filler(1500, "Filler") + "> [!faq]+ Far title\n> Far body.\n\nAfter far.\n", hosted: true);
            ReadingSurface surface = harness.Surface;
            surface.CaretPosition = TitleStart(Title(surface, "Far title"));
            bool pressed = false;
            string? lineAtTheKey = null;
            void PressDown(FlowDocument _)
            {
                if (pressed)
                {
                    return;
                }
                pressed = true;
                surface.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(surface)!, 0, Key.Down)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                });
                lineAtTheKey = surface.CaretPosition.Paragraph is { } paragraph ? TextOf(paragraph) : null;
            }
            harness.Model.BlocksAppended += PressDown;
            surface.ToggleCallout(CalloutOf(surface, "Far title"), Title(surface, "Far title"));
            harness.Model.BlocksAppended -= PressDown;
            PumpedDispatcher.Drain();
            Assert.True(pressed, "premise: the key came while the rebuild streamed");
            Assert.NotNull(lineAtTheKey);
            Assert.Contains("Far title", lineAtTheKey!, StringComparison.Ordinal);
        });
    }

    /// <summary>Codex round 3: a caret in a callout's later paragraph stays
    /// on its line and character across a republish after an earlier
    /// paragraph of the same callout grew (an edit elsewhere); a callout is
    /// one top-level section, so an offset across the whole section moved
    /// into the earlier paragraph. Also past block 250.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACaretInACalloutsLaterParagraphSurvivesAnEarlierParagraphGrowing(bool far)
    {
        RunSta(() =>
        {
            string note = (far ? Filler(300, "Filler") : string.Empty) + "> [!note]+ Box\n> First.\n>\n> Target paragraph here.\n\nAfter.\n";
            using var harness = Open(far ? "cb26-grew-far" : "cb26-grew", note);
            ReadingSurface surface = harness.Surface;
            Paragraph target = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Target paragraph here.");
            surface.CaretPosition = PositionIn(target, "paragraph here");
            string text = harness.Tab.Text;
            int at = text.IndexOf("First.", StringComparison.Ordinal);
            harness.Tab.EditorDocument!.Replace(at, "First.".Length, "First, " + new string('x', 200) + ".");
            harness.Model.Refresh();
            PumpedDispatcher.Drain();
            Assert.Contains(new string('x', 200), DocumentText(surface), StringComparison.Ordinal);
            Assert.Equal("Target paragraph here.", TextOf(surface.CaretPosition.Paragraph!));
            Assert.StartsWith("paragraph here", surface.CaretPosition.GetTextInRun(LogicalDirection.Forward), StringComparison.Ordinal);
        });
    }

    /// <summary>Codex round 4 (a): a fold made during a rescan's re-projection
    /// that then fails lets the rescan hear the failure; the fold's rebuild
    /// runs after the failure is settled, not before it.</summary>
    [Fact]
    public void AFoldBehindARescansFailedRefreshLetsTheRescanHearTheFailure()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-rescan-failure-fold", "![[target]]\n\n> [!note]+ Rescan title\n> Rescan body.\n", files: EmbedFiles);
            ReadingSurface surface = harness.Surface;
            Assert.True(harness.Model.HasOtherFileDependencies, "premise: the note depends on the embed's target");
            bool folded = false;
            harness.Model.FetchFaultForTests = () =>
            {
                if (!folded)
                {
                    folded = true;
                    surface.ToggleCallout(CalloutOf(surface, "Rescan title"), Title(surface, "Rescan title"));
                }
                return new System.IO.IOException("the refresh fails");
            };
            Task rescan = harness.Model.NotifyRescanAsync();
            harness.Model.FetchFaultForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(folded, "premise: the fold came during the rescan's refresh");
            Assert.True(rescan.IsFaulted, "the rescan heard its failed refresh as a success");
            Assert.DoesNotContain("Rescan body.", DocumentText(surface), StringComparison.Ordinal);
            Assert.True(harness.Model.LastRefreshFailed, "the fold's rebuild cleared the failure");
        });
    }

    /// <summary>Codex round 4 (a): a fold after a refresh failed (the content
    /// kept) keeps the failure standing, so a recovery rescan still
    /// re-projects the note.</summary>
    [Fact]
    public void AFoldAfterAFailedRefreshKeepsTheFailureStanding()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-fold-after-failure");
            ReadingSurface surface = harness.Surface;
            harness.Model.FetchFaultForTests = () => new System.IO.IOException("the refresh fails");
            harness.Model.Refresh();
            harness.Model.FetchFaultForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(harness.Model.LastRefreshFailed, "premise: the refresh failed and the content stayed");
            surface.ToggleCallout(CalloutOf(surface, "C3 expanded"), Title(surface, "C3 expanded"));
            PumpedDispatcher.Drain();
            Assert.DoesNotContain("C3 body, open.", DocumentText(surface), StringComparison.Ordinal);
            Assert.True(harness.Model.LastRefreshFailed, "the fold cleared the standing failure");
            int fetches = 0;
            harness.Model.FetchStageHookForTests = _ => fetches++;
            _ = harness.Model.NotifyRescanAsync(recheckFailure: true);
            harness.Model.FetchStageHookForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(fetches > 0, "a recovery rescan skipped the note");
        });
    }

    /// <summary>Codex round 4 (b): two folds inside one refresh's fetch, the
    /// first with the caret in its body, leave the caret at the start of the
    /// first title's line; the second toggle, which does not touch the caret,
    /// leaves the first one's plan in place.</summary>
    [Fact]
    public void TwoFoldsBehindOneRefreshLeaveTheCaretAtTheFirstTitlesStart()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-two-folds", "> [!note]+ Alpha\n> Alpha body.\n\n> [!tip]+ Beta\n> Beta body.\n\nAfter.\n");
            ReadingSurface surface = harness.Surface;
            Paragraph body = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Alpha body.");
            surface.CaretPosition = PositionIn(body, "body");
            bool toggled = false;
            harness.Model.FetchStageHookForTests = _ =>
            {
                if (!toggled)
                {
                    toggled = true;
                    surface.ToggleCallout(CalloutOf(surface, "Alpha"), Title(surface, "Alpha"));
                    surface.ToggleCallout(CalloutOf(surface, "Beta"), Title(surface, "Beta"));
                }
            };
            harness.Model.Refresh();
            harness.Model.FetchStageHookForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(toggled, "premise: both folds came during the refresh");
            Assert.True(CalloutOf(surface, "Alpha").Folded);
            Assert.True(CalloutOf(surface, "Beta").Folded);
            Assert.Equal(0, TitleStart(Title(surface, "Alpha")).CompareTo(surface.CaretPosition));
        });
    }

    /// <summary>Codex round 4 (b): an outer fold, then a fold of the inner
    /// callout it holds, inside one refresh's fetch, with the caret in the
    /// inner body, leave the caret at the start of the outer title's line
    /// (the outer fold hides the inner title).</summary>
    [Fact]
    public void AnOuterThenAnInnerFoldBehindOneRefreshLeaveTheCaretAtTheOuterTitle()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-outer-inner-folds", "> [!note]+ Outer\n> Outer body.\n>\n> > [!tip]+ Inner\n> > Inner body.\n\nAfter.\n");
            ReadingSurface surface = harness.Surface;
            Paragraph body = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Inner body.");
            surface.CaretPosition = PositionIn(body, "body");
            bool toggled = false;
            harness.Model.FetchStageHookForTests = _ =>
            {
                if (!toggled)
                {
                    toggled = true;
                    surface.ToggleCallout(CalloutOf(surface, "Outer"), Title(surface, "Outer"));
                    surface.ToggleCallout(CalloutOf(surface, "Inner"), Title(surface, "Inner"));
                }
            };
            harness.Model.Refresh();
            harness.Model.FetchStageHookForTests = null;
            PumpedDispatcher.Drain();
            Assert.True(toggled, "premise: both folds came during the refresh");
            Assert.True(CalloutOf(surface, "Outer").Folded);
            Assert.DoesNotContain("Inner body.", DocumentText(surface), StringComparison.Ordinal);
            Assert.Equal(0, TitleStart(Title(surface, "Outer")).CompareTo(surface.CaretPosition));
        });
    }

    /// <summary>Codex round 4 (c): a rescan reload of the same note while a
    /// far fold's rebuild streams, the caret after the folded callout in the
    /// same top-level block, keeps the caret there: the fold's caret plan
    /// goes with the reload.</summary>
    [Fact]
    public void AReloadDuringAFarFoldsRebuildKeepsTheCaretAfterTheCallout()
    {
        RunSta(() =>
        {
            using var harness = Open(
                "cb26-reload-far-fold",
                Filler(600, "Filler") + "> [!note]+ Outer\n> > [!tip]+ Inner\n> > Inner body one.\n> >\n> > Inner body two.\n>\n> Z after inner.\n\nAfter.\n");
            ReadingSurface surface = harness.Surface;
            Paragraph z = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Z after inner.");
            surface.CaretPosition = PositionIn(z, "Z after");
            ReadingContentViewModel folding = harness.Model;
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
            folding.BlocksAppended += ReloadNow;
            surface.ToggleCallout(CalloutOf(surface, "Inner"), Title(surface, "Inner"));
            folding.BlocksAppended -= ReloadNow;
            PumpedDispatcher.Drain();
            Assert.True(reloaded, "premise: the reload came while the fold's rebuild streamed");
            Assert.NotSame(folding, surface.Model);
            Assert.True(CalloutOf(surface, "Inner").Folded);
            Assert.Equal("Z after inner.", TextOf(surface.CaretPosition.Paragraph!));
            Assert.StartsWith("Z after", surface.CaretPosition.GetTextInRun(LogicalDirection.Forward), StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// Plan 47 CB-46 PR 46-90 (#2248, Codex round 1): the reader collapses
    /// the inner callout around the caret through its element while a
    /// refresh is fetching, then opens find from the tab header (Ctrl+F there
    /// reaches the tab's bar without a key in the view) and chooses no match.
    /// The fold waits behind the fetch and the shown projection is complete,
    /// so the bar's settle had no stream to complete, yet it dropped the
    /// fold's caret plan: once the fetch landed, the caret went by its anchor
    /// to the end of the outer callout, not to the folded title's start.
    /// </summary>
    [Fact]
    public void OpeningFindWhileAFoldWaitsBehindAFetchLeavesTheCaretAtTheFoldedTitle()
    {
        RunSta(() =>
        {
            using var harness = Open(
                "cb46-find-queued-fold",
                "> [!note]+ Outer\n> Outer body.\n>\n> > [!tip]+ Inner\n> > Inner body.\n\nAfter.\n",
                hosted: true);
            ReadingSurface surface = harness.Surface;
            Paragraph body = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Inner body.");
            surface.CaretPosition = PositionIn(body, "body");
            // The tab's own bar, which the workspace's Ctrl+F opens. In the
            // shell the bar attaches the view's surface as it opens, and that
            // attach settles; attached first here, the open settles the same.
            FindInNoteViewModel find = harness.Tab.FindInNote;
            find.AttachSurface(new ReadingFindSurface(surface));
            bool opened = false;
            bool waited = false;
            harness.Model.FetchStageHookForTests = _ =>
            {
                if (!opened)
                {
                    opened = true;
                    ReadingCalloutPeer peer = CalloutPeers(surface).Single(candidate => candidate.GetName().Contains("Inner", StringComparison.Ordinal));
                    ((IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse)).Collapse();
                    waited = harness.Model.ProjectionComplete && harness.Model.RefreshInFlight;
                    find.Open();
                }
            };
            try
            {
                harness.Model.Refresh();
                harness.Model.FetchStageHookForTests = null;
                PumpedDispatcher.Drain();
            }
            finally
            {
                find.AttachSurface(null);
            }
            Assert.True(opened, "premise: the fold and the find came during the refresh");
            Assert.True(waited, "premise: the fold did not wait behind the refresh with the shown projection complete");
            Assert.Equal(0, find.TotalCount);
            Assert.True(CalloutOf(surface, "Inner").Folded);
            Paragraph? now = surface.CaretPosition.Paragraph;
            Assert.True(
                TitleStart(Title(surface, "Inner")).CompareTo(surface.CaretPosition) == 0,
                $"the caret is on \"{(now is null ? "-" : TextOf(now))}\" at {(now is null ? -1 : now.ContentStart.GetOffsetToPosition(surface.CaretPosition))}, not at the folded title's start");
        });
    }

    private static string RtfText(string rtf)
    {
        var recipient = new FlowDocument();
        var range = new TextRange(recipient.ContentStart, recipient.ContentEnd);
        using var bytes = new System.IO.MemoryStream(System.Text.Encoding.ASCII.GetBytes(rtf));
        range.Load(bytes, DataFormats.Rtf);
        return range.Text;
    }

    /// <summary>Codex round 1: Find meets a phrase across a title's visible
    /// type word and its title; the spacer and the arrow add nothing to the
    /// searched text.</summary>
    [Fact]
    public void FindMeetsAPhraseAcrossATitlesTypeWordAndTitle()
    {
        RunSta(() =>
        {
            using var harness = Open("cb26-find-title", "> [!warning]- Careful\n> Body.\n\n> [!note]+\n> Note body.\n");
            string index = ReadingTextIndex.Build(harness.Surface.Document).Text.Text;
            Assert.Contains("Warning Careful", index, StringComparison.Ordinal);
            Assert.DoesNotContain("\uFFFC", index, StringComparison.Ordinal);
            Assert.DoesNotContain("callout", index, StringComparison.Ordinal);
        });
    }

    /// <summary>Codex round 1: an unfold of a third-level callout whose body
    /// streams past block 250, made with the caret after it in the same
    /// top-level block, puts the caret back after it once the body lands; the
    /// target waits while it lies among the closing tags a later chunk adds
    /// blocks before.</summary>
    [Fact]
    public void AnUnfoldOfAThirdLevelCalloutThatStreamsKeepsTheCaretAfterIt()
    {
        RunSta(() =>
        {
            string inner = string.Concat(Enumerable.Range(0, 300).Select(index => $"> > > Inner {index}.\n> > >\n"));
            using var harness = Open(
                "cb26-third-level-fold",
                Filler(246, "Filler") + "> [!note]+ Outer\n> > [!note]+ Middle\n> > > [!note]- Inner\n" + inner + "> >\n> > Z after inner.\n\nAfter.\n");
            ReadingSurface surface = harness.Surface;
            Paragraph z = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Z after inner.");
            surface.CaretPosition = PositionIn(z, "Z after");
            Paragraph title = Title(surface, "Inner");
            surface.ToggleCallout(ReadingSemantics.CalloutOf(title)!, title);
            PumpedDispatcher.Drain();
            Assert.Contains("Inner 299.", DocumentText(surface), StringComparison.Ordinal);
            Assert.Equal("Z after inner.", TextOf(surface.CaretPosition.Paragraph!));
            Assert.StartsWith("Z after", surface.CaretPosition.GetTextInRun(LogicalDirection.Forward), StringComparison.Ordinal);
        });
    }

    /// <summary>Codex round 1's sibling: a caret on the first line that a
    /// later chunk brings into a third-level callout stays there across a
    /// republish; its anchor waits while the offset lies among the closing
    /// tags of the open callouts.</summary>
    [Fact]
    public void ACaretOnALaterChunksFirstLineInsideAThirdLevelCalloutSurvivesARepublish()
    {
        RunSta(() =>
        {
            string inner = string.Concat(Enumerable.Range(0, 30).Select(index => $"> > > Inner {index}.\n> > >\n"));
            using var harness = Open(
                "cb26-third-level-anchor",
                Filler(239, "Filler") + "> [!note]+ Outer\n> > [!note]+ Middle\n> > > [!note]+ Inner\n" + inner + "\nAfter.\n");
            ReadingSurface surface = harness.Surface;
            Paragraph line = Paragraphs(surface.Document.Blocks).Single(paragraph => TextOf(paragraph) == "Inner 8.");
            surface.CaretPosition = PositionIn(line, "Inner 8");
            harness.Model.InvalidateForPrefsChange();
            PumpedDispatcher.Drain();
            Assert.Equal("Inner 8.", TextOf(surface.CaretPosition.Paragraph!));
            Assert.StartsWith("Inner 8", surface.CaretPosition.GetTextInRun(LogicalDirection.Forward), StringComparison.Ordinal);
        });
    }
}
