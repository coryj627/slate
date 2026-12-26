// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation.Text;
using System.Windows.Documents;
using SlateWindows.Reading;

namespace SlateWindows.Tests;

/// <summary>
/// #2276: the reading view projects a note again (a preference changed, or the note changed) by
/// replacing the blocks of its one document. A range a client holds across that, with text in
/// it, whose Start leans forward and whose End leans back, as WPF's Line move leaves a read's End
/// and a caret can leave its Start, comes back with its Start after its End: the new blocks land
/// between them. WPF's Clone builds a range from the two pointers as they stand and ends the
/// process on that pair, and NVDA copies its ranges on nearly every command. These facts hold
/// such a range, project the note again, and make one of NVDA's calls on it: the process goes on,
/// and the range answers from the note's start, where the replaced blocks began.
/// </summary>
public sealed class ReadingRangeRebuildTests
{
    private const string ThreeParagraphs = "Alpha.\n\nBeta.\n\nGamma.\n";

    private static readonly string[] ThreeParagraphLines = ["Alpha.", "Beta.", "Gamma."];

    [Fact]
    public void ARangeARebuildLeftInvertedClonesAtTheNotesStart() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("rebuild-clone", ThreeParagraphs, hosted: true);
        ITextProvider provider = TextPatternOf(harness.Surface);
        ITextRangeProvider range = ARangeTheRebuildLeavesInverted(harness, provider);

        ITextRangeProvider copy = range.Clone();

        Assert.True(
            StandsAtTheNotesStart(provider, copy) && StandsAtTheNotesStart(provider, range),
            "The copy of the range a rebuild left inverted, or the range, does not stand at the note's start");
    });

    [Fact]
    public void ARangeARebuildLeftInvertedExpandsToTheNotesFirstLine() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("rebuild-expand", ThreeParagraphs, hosted: true);
        ITextProvider provider = TextPatternOf(harness.Surface);
        ITextRangeProvider range = ARangeTheRebuildLeavesInverted(harness, provider);

        range.ExpandToEnclosingUnit(TextUnit.Line);

        string line = range.GetText(-1).Trim();
        Assert.True(line == "Alpha.", $"The range a rebuild left inverted, expanded to a Line, holds \"{Shown(line)}\"");
    });

    [Fact]
    public void ARangeARebuildLeftInvertedMovesToTheNotesSecondLine() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("rebuild-move", ThreeParagraphs, hosted: true);
        ITextProvider provider = TextPatternOf(harness.Surface);
        ITextRangeProvider range = ARangeTheRebuildLeavesInverted(harness, provider);

        int moved = range.Move(TextUnit.Line, 1);

        string line = range.GetText(-1).Trim();
        Assert.True(
            moved == 1 && line == "Beta.",
            $"The range a rebuild left inverted, moved by one Line, counted {moved} and holds \"{Shown(line)}\"");
    });

    [Fact]
    public void ARangeARebuildLeftInvertedReadsNoTextAtTheNotesStart() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("rebuild-text", ThreeParagraphs, hosted: true);
        ITextProvider provider = TextPatternOf(harness.Surface);
        ITextRangeProvider range = ARangeTheRebuildLeavesInverted(harness, provider);

        string text = range.GetText(-1);

        Assert.True(
            text.Length == 0 && StandsAtTheNotesStart(provider, range),
            $"The range a rebuild left inverted read \"{Shown(text)}\", or then did not stand at the note's start");
    });

    [Fact]
    public void ARangeARebuildLeftInvertedSelectsTheNotesStart() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("rebuild-select", ThreeParagraphs, hosted: true);
        ITextProvider provider = TextPatternOf(harness.Surface);
        ITextRangeProvider range = ARangeTheRebuildLeavesInverted(harness, provider);

        range.Select();
        PumpedDispatcher.Drain();

        string caretParagraph = harness.Surface.Selection.Start.Paragraph is { } at ? Text(at) : "(no paragraph)";
        Assert.True(
            caretParagraph == "Alpha." && harness.Surface.Selection.IsEmpty && StandsAtTheNotesStart(provider, range),
            $"The range a rebuild left inverted put the caret in \"{Shown(caretParagraph)}\", or then did not stand at the note's start");
    });

    [Fact]
    public void ARangeARebuildLeftInvertedComparesAsTheNotesStart() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("rebuild-compare", ThreeParagraphs, hosted: true);
        ITextProvider provider = TextPatternOf(harness.Surface);
        ITextRangeProvider range = ARangeTheRebuildLeavesInverted(harness, provider);

        bool same = range.Compare(AtTheNotesStart(provider));

        Assert.True(same, "The range a rebuild left inverted compares as other than the note's start");
    });

    [Fact]
    public void ARangeARebuildLeftInvertedComparesItsEndpointsAsTheNotesStart() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("rebuild-endpoints", ThreeParagraphs, hosted: true);
        ITextProvider provider = TextPatternOf(harness.Surface);
        ITextRangeProvider range = ARangeTheRebuildLeavesInverted(harness, provider);
        ITextRangeProvider start = AtTheNotesStart(provider);

        int startToStart = range.CompareEndpoints(TextPatternRangeEndpoint.Start, start, TextPatternRangeEndpoint.Start);
        int endToStart = range.CompareEndpoints(TextPatternRangeEndpoint.End, start, TextPatternRangeEndpoint.Start);

        Assert.True(
            startToStart == 0 && endToStart == 0,
            $"The range a rebuild left inverted compares its Start as {startToStart} and its End as {endToStart} to the note's start");
    });

    [Fact]
    public void ARangeARebuildLeftInvertedAnswersItsStyleAtTheNotesStart() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("rebuild-style", ThreeParagraphs, hosted: true);
        ITextProvider provider = TextPatternOf(harness.Surface);
        ITextRangeProvider range = ARangeTheRebuildLeavesInverted(harness, provider);

        object? style = range.GetAttributeValue(HeadingStyleTextProvider.StyleIdAttribute);

        Assert.True(
            Equals(style, AutomationElementIdentifiers.NotSupported) && StandsAtTheNotesStart(provider, range),
            $"The range a rebuild left inverted answered its style as {style}, or then did not stand at the note's start");
    });

    [Fact]
    public void ARangeARebuildLeftInvertedFindsNoStyleAtTheNotesStart() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("rebuild-find-style", ThreeParagraphs, hosted: true);
        ITextProvider provider = TextPatternOf(harness.Surface);
        ITextRangeProvider range = ARangeTheRebuildLeavesInverted(harness, provider);

        ITextRangeProvider? found = range.FindAttribute(
            HeadingStyleTextProvider.StyleIdAttribute, HeadingStyleTextProvider.StyleIdHeading1, false);

        Assert.True(
            found is null && StandsAtTheNotesStart(provider, range),
            "The range a rebuild left inverted found a heading in no text, or then did not stand at the note's start");
    });

    /// <summary>Say all's first read as NVDA takes it: the caret's range (a copy of the
    /// selection, made empty at its start), its End moved one Line. A caret leaning forward at a
    /// line's first position (where Ctrl+Home leaves it) gives the read a Start leaning forward,
    /// and WPF's Line move leans its End back, so the note projected again leaves it inverted.
    /// The copy NVDA makes when speech reaches the read stands at the note's start.</summary>
    [Fact]
    public void SayAllsFirstReadFromACaretLeaningForwardClonesAtTheNotesStartOnceTheNoteIsProjectedAgain() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("rebuild-first-read", ThreeParagraphs, hosted: true);
        ReadingSurface surface = harness.Surface;
        ITextProvider provider = TextPatternOf(surface);
        Paragraph alpha = Assert.Single(Paragraphs(surface.Document), paragraph => Text(paragraph) == "Alpha.");
        surface.CaretPosition = alpha.ContentStart.GetInsertionPosition(LogicalDirection.Forward).GetPositionAtOffset(0, LogicalDirection.Forward);
        PumpedDispatcher.Drain();
        bool leansForward = surface.Selection.IsEmpty && surface.Selection.Start.LogicalDirection == LogicalDirection.Forward;
        ITextRangeProvider read = provider.GetSelection()[0].Clone();
        read.MoveEndpointByRange(TextPatternRangeEndpoint.End, read, TextPatternRangeEndpoint.Start);
        int moved = read.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        string text = read.GetText(-1);

        ProjectAgain(
            harness,
            leansForward && moved > 0 && text.Trim() == "Alpha.",
            $"the caret leaned forward ({leansForward}), and the read moved {moved} Lines and holds \"{Shown(text)}\"");
        Assert.True(IsInverted(read), "premise: the note projected again left the read in order");

        ITextRangeProvider copy = read.Clone();

        Assert.True(
            StandsAtTheNotesStart(provider, copy),
            "The copy of say all's first read, kept while the note was projected again, does not stand at the note's start");
    });

    /// <summary>A read from "Alpha."'s end with its End moved one Line, as say all reads after its
    /// first read: its Start leans forward (moved onto the found range's End) and its End leans
    /// back (WPF's Line move). Then the note projected again, as a preference change projects it.
    /// The premise: the note's paragraphs are new, with the same text, and the read's Start now
    /// lies after its End.</summary>
    private static ITextRangeProvider ARangeTheRebuildLeavesInverted(
        ReadingDiagramTests.StageHarness harness, ITextProvider provider)
    {
        ITextRangeProvider range = Find(provider, "Alpha.");
        range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        int moved = range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        string read = range.GetText(-1);

        ProjectAgain(
            harness,
            moved > 0 && read.Contains("Beta.", StringComparison.Ordinal),
            $"the read moved {moved} Lines and holds \"{Shown(read)}\"");
        Assert.True(IsInverted(range), "premise: the note projected again left the read in order");
        return range;
    }

    /// <summary>The note projected again, with the premise that what was held before it holds
    /// (<paramref name="held"/>, said by <paramref name="what"/>) and that the note's paragraphs
    /// are new objects with the same text.</summary>
    private static void ProjectAgain(ReadingDiagramTests.StageHarness harness, bool held, string what)
    {
        List<Paragraph> before = Paragraphs(harness.Surface.Document).ToList();

        harness.Model.InvalidateForPrefsChange();
        PumpedDispatcher.Drain();
        harness.Surface.UpdateLayout();

        List<Paragraph> after = Paragraphs(harness.Surface.Document).ToList();
        Assert.True(
            held && after.Select(Text).SequenceEqual(ThreeParagraphLines) && !after.Any(before.Contains),
            $"premise: {what}, or the note was not projected again into new paragraphs ({string.Join(" | ", after.Select(Text).Select(Shown))})");
    }

    /// <summary>Whether the wrapped range's Start lies after its End, read from WPF's adaptor as it
    /// holds them: past the wrapper's Inner, which puts the range in order, and past every WPF
    /// call, which normalizes it.</summary>
    private static bool IsInverted(ITextRangeProvider range)
    {
        object adaptor = Assert.IsAssignableFrom<FieldInfo>(
                typeof(HeadingStyleTextRange).GetField("_inner", BindingFlags.Instance | BindingFlags.NonPublic))
            .GetValue(Assert.IsType<HeadingStyleTextRange>(range))!;
        FieldInfo start = Assert.IsAssignableFrom<FieldInfo>(StartPointerField.ForType(adaptor.GetType()));
        FieldInfo end = Assert.IsAssignableFrom<FieldInfo>(
            start.DeclaringType?.GetField("_end", BindingFlags.Instance | BindingFlags.NonPublic));
        return Assert.IsType<TextPointer>(start.GetValue(adaptor)).CompareTo(Assert.IsType<TextPointer>(end.GetValue(adaptor))) > 0;
    }

    /// <summary>An empty range at the note's start.</summary>
    private static ITextRangeProvider AtTheNotesStart(ITextProvider provider)
    {
        ITextRangeProvider start = provider.DocumentRange;
        start.MoveEndpointByRange(TextPatternRangeEndpoint.End, start, TextPatternRangeEndpoint.Start);
        return start;
    }

    /// <summary>Whether both of <paramref name="range"/>'s endpoints stand at the note's start, as
    /// WPF compares them.</summary>
    private static bool StandsAtTheNotesStart(ITextProvider provider, ITextRangeProvider range)
    {
        ITextRangeProvider start = AtTheNotesStart(provider);
        return range.CompareEndpoints(TextPatternRangeEndpoint.Start, start, TextPatternRangeEndpoint.Start) == 0
            && range.CompareEndpoints(TextPatternRangeEndpoint.End, start, TextPatternRangeEndpoint.Start) == 0;
    }

    private static ITextRangeProvider Find(ITextProvider provider, string text)
    {
        ITextRangeProvider? found = provider.DocumentRange.FindText(text, false, false);
        Assert.True(found is not null, $"premise: \"{text}\" isn't in the reading view's text");
        return found!;
    }

    /// <summary>The surface's Text pattern, the one every reader uses.</summary>
    private static ITextProvider TextPatternOf(ReadingSurface surface) =>
        Assert.IsAssignableFrom<ITextProvider>(
            UIElementAutomationPeer.CreatePeerForElement(surface).GetPattern(PatternInterface.Text));

    private static IEnumerable<Paragraph> Paragraphs(FlowDocument document) =>
        document.Blocks.SelectMany(Paragraphs);

    private static IEnumerable<Paragraph> Paragraphs(Block block) => block switch
    {
        Paragraph paragraph => [paragraph],
        List list => list.ListItems.SelectMany(item => item.Blocks.SelectMany(Paragraphs)),
        Section section => section.Blocks.SelectMany(Paragraphs),
        Table table => table.RowGroups.SelectMany(group => group.Rows).SelectMany(row => row.Cells).SelectMany(cell => cell.Blocks.SelectMany(Paragraphs)),
        _ => [],
    };

    private static string Text(Paragraph paragraph) =>
        new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text.Trim();

    private static string Shown(string text) => text.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(90), "STA test body timed out.");
}
