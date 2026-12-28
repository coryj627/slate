// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation.Text;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using SlateWindows.Reading;

namespace SlateWindows.Tests;

/// <summary>
/// CB-21 (#1330): Narrator said nothing on Ctrl+A in the reading view. WPF's text range answers
/// <c>GetChildren</c> with null when the range holds no element that is an automation child, the
/// reading view's decorator passed the null on, and Narrator abandons its selection announcement
/// on it (measured: with an empty array in its place Narrator says "body selected"). UI
/// Automation's classic client API turns the null into an empty array for every client, so no
/// out-of-process journey can see it: these facts read the provider itself.
/// <para>
/// With an array, Narrator goes on to ask for the whole selection's bounding rectangles, which WPF
/// answers by walking every line of the range before it clips each to the view (1.7 to 2.6 s on
/// a 2,000-item note, measured in process). The decorator asks WPF only for the part of the range on screen,
/// and the rectangles stay WPF's own.
/// </para>
/// <para>
/// Every WPF text field in the app (text boxes, the palette's field, the search fields) serves
/// WPF's own adaptor behind <see cref="TextFieldTextProvider"/>, which answers the same arrays
/// (#2067, <c>TextFieldTextPatternTests</c>).
/// </para>
/// </summary>
public sealed class ReadingTextRangeArrayTests
{
    private const string Trailing = "body\n\n#\n";

    [Fact]
    public void ASelectAllWithNoEmbeddedElementAnswersAnEmptyChildrenArray() => RunSta(() =>
    {
        using var host = new ShownShell(("trailing.md", Trailing));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "trailing.md", "body");

        ApplicationCommands.SelectAll.Execute(null, surface);
        host.Settle();
        ITextRangeProvider selection = Assert.Single(provider.GetSelection());
        Assert.True(
            selection.GetText(-1) == provider.DocumentRange.GetText(-1) && selection.GetText(-1).StartsWith("body", StringComparison.Ordinal),
            $"premise: Ctrl+A did not select the note; the selection reads '{selection.GetText(-1)}'");

        IRawElementProviderSimple[]? children = selection.GetChildren();
        Assert.NotNull(children);
        Assert.Empty(children);
    });

    [Fact]
    public void ACaretAndTheDocumentRangeAnswerAnEmptyChildrenArray() => RunSta(() =>
    {
        using var host = new ShownShell(("trailing.md", Trailing));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "trailing.md", "body");

        EditingCommands.MoveToDocumentStart.Execute(null, surface);
        host.Settle();
        ITextRangeProvider caret = Assert.Single(provider.GetSelection());
        Assert.True(caret.CompareEndpoints(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End) == 0, "premise: the selection is not a caret");

        Assert.Empty(Assert.IsAssignableFrom<IRawElementProviderSimple[]>(caret.GetChildren()));
        Assert.Empty(Assert.IsAssignableFrom<IRawElementProviderSimple[]>(provider.DocumentRange.GetChildren()));
    });

    /// <summary>A range that holds a link keeps WPF's own children: the fix answers an empty array
    /// only where WPF answers null.</summary>
    [Fact]
    public void ARangeHoldingALinkKeepsWpfsChildren() => RunSta(() =>
    {
        using var host = new ShownShell(("linked.md", "See [[other]] here.\n\nAfter.\n"), ("other.md", "# Other\n"));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "linked.md", "After.");
        Hyperlink link = Hyperlinks(surface.Document).First();

        surface.Selection.Select(link.ElementStart, link.ElementEnd);
        host.Settle();
        var wrapped = Assert.IsType<HeadingStyleTextRange>(Assert.Single(provider.GetSelection()));
        IRawElementProviderSimple[] wpfs = wrapped.Inner.GetChildren();
        Assert.True(wpfs is { Length: > 0 }, "premise: WPF answers no child for a selection over the link");

        IRawElementProviderSimple[] served = wrapped.GetChildren();
        Assert.Equal(wpfs.Length, served.Length);
        for (int index = 0; index < wpfs.Length; index++)
        {
            // In process, with no client connected, WPF answers its child slots without names
            // (measured), so a slot is matched by what it holds and, where it has one, its name.
            Assert.True(
                ReferenceEquals(wpfs[index], served[index])
                    || (wpfs[index] is not null && served[index] is not null && Name(wpfs[index]) == Name(served[index])),
                $"child {index}: WPF answers '{Name(wpfs[index])}', the decorator '{Name(served[index])}'");
        }
    });

    /// <summary>Every array-returning member of the Text pattern's two interfaces, called through
    /// the decorator on a caret, a selection without children, a range wholly off screen and the
    /// document range, answers an array. A member added to either interface is called by the same
    /// loop.</summary>
    [Fact]
    public void NoInterfaceMemberOfTheReadingTextPatternAnswersANullArray() => RunSta(() =>
    {
        using var host = new ShownShell(("long.md", LongNote(160)));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "long.md", "Paragraph 160.");
        var wrong = new List<string>();

        foreach (MethodInfo member in ArrayMembers(typeof(ITextProvider)))
        {
            if (member.Invoke(provider, null) is null)
            {
                wrong.Add($"ITextProvider.{member.Name}");
            }
        }

        EditingCommands.MoveToDocumentStart.Execute(null, surface);
        host.Settle();
        Assert.True(
            surface.VerticalOffset == 0 && surface.ExtentHeight > surface.ViewportHeight * 2,
            $"premise: the note does not scroll, or the view is not at its top (offset {surface.VerticalOffset}, extent {surface.ExtentHeight}, viewport {surface.ViewportHeight})");
        CallEach(provider.GetSelection()[0], "the caret", wrong);
        CallEach(provider.DocumentRange, "the document range", wrong);
        CallEach(LastParagraph(provider, "Paragraph 160."), "a range wholly below the view", wrong);

        surface.Selection.Select(surface.Document.ContentStart, surface.Document.ContentEnd);
        host.Settle();
        CallEach(provider.GetSelection()[0], "the select-all selection", wrong);

        Assert.True(wrong.Count == 0, "These answered null: " + string.Join("; ", wrong));
    });

    private static void CallEach(ITextRangeProvider range, string name, List<string> wrong)
    {
        foreach (MethodInfo member in ArrayMembers(typeof(ITextRangeProvider)))
        {
            if (member.Invoke(range, null) is null)
            {
                wrong.Add($"ITextRangeProvider.{member.Name} on {name}");
            }
        }
    }

    /// <summary>UI Automation's contract, which WPF keeps: a range's rectangles are those of its
    /// lines that are visible, fully or in part. The decorator asks WPF only for the visible part
    /// of a range, and its answer stays WPF's: for a select-all on a note scrolled to its middle,
    /// exactly WPF's own rectangles, the partly visible lines at both edges included; for a
    /// paragraph wholly above or below the view, none, as WPF answers. WPF clips each line to the
    /// view and keeps a line whose top only touches its bottom edge, zero high on that edge.
    /// Whether a line does depends on the view's height (#2139: a GitHub-hosted runner's
    /// 409-pixel view put the top of a line on its bottom edge), so the premise takes a line
    /// zero high on that edge, and
    /// <see cref="TheSelectAllRectanglesAreWpfsOwnWithALineOnTheViewsBottomEdge"/> puts one there
    /// on any desktop.</summary>
    [Fact]
    public void TheSelectAllRectanglesAreWpfsOwnThatMeetTheView() => RunSta(() =>
    {
        using var host = new ShownShell(("long.md", LongNote(300)));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "long.md", "Paragraph 300.");
        ShowTheMiddle(host, surface, provider);
        Rect view = ViewOnScreen(surface);
        foreach ((string where, ITextRangeProvider range) in new[] { ("above", FirstParagraph(provider)), ("below", LastParagraph(provider, "Paragraph 300.")) })
        {
            double[] rectangles = range.GetBoundingRectangles();
            double[] wpfsOwn = ((HeadingStyleTextRange)range).Inner.GetBoundingRectangles();
            Assert.True(
                rectangles.Length == 0 && wpfsOwn.Length == 0,
                $"the paragraph {where} the view ('{Shown(range.GetText(40))}') answered {string.Join(", ", rectangles)}, WPF's own {string.Join(", ", wpfsOwn)}; the view is {view}");
        }

        // Selecting everything scrolls the caret to the note's end; the middle is shown again.
        surface.Selection.Select(surface.Document.ContentStart, surface.Document.ContentEnd);
        host.Settle();
        ShowTheMiddle(host, surface, provider);
        var all = Assert.IsType<HeadingStyleTextRange>(provider.GetSelection()[0]);
        Assert.Contains("Paragraph 300.", all.GetText(-1), StringComparison.Ordinal);
        double[] wpfs = all.Inner.GetBoundingRectangles();
        double[] served = all.GetBoundingRectangles();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"scale {Scale(surface)}; the view {view} at offset {surface.VerticalOffset}; WPF answers {string.Join("; ", Quads(wpfs))}; the decorator {string.Join("; ", Quads(served))}");
        AssertWpfsClipOfTheView(wpfs, view);
        AssertSameRectangles(wpfs, served, "the select-all range");
    });

    /// <summary>#2139: the select-all of <see cref="TheSelectAllRectanglesAreWpfsOwnThatMeetTheView"/>
    /// with the view scrolled so that the top of its lowest line with height lies on the view's
    /// bottom edge, the geometry a GitHub-hosted runner's 409-pixel view met by chance. WPF
    /// answers that line zero high on the edge, and the decorator's rectangles are WPF's own
    /// there too, the touching line included. The scroll is worked out from WPF's own
    /// rectangles, so the edge is met at any view size. The top edge has no such fact: a line
    /// whose bottom only touches it gets no rectangle from WPF (measured on #2139), and
    /// <see cref="ShowTheMiddle"/>'s 7-pixel cut keeps the line there partly visible.</summary>
    [Fact]
    public void TheSelectAllRectanglesAreWpfsOwnWithALineOnTheViewsBottomEdge() => RunSta(() =>
    {
        using var host = new ShownShell(("long.md", LongNote(300)));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "long.md", "Paragraph 300.");
        surface.Selection.Select(surface.Document.ContentStart, surface.Document.ContentEnd);
        host.Settle();
        ShowTheMiddle(host, surface, provider);
        var all = Assert.IsType<HeadingStyleTextRange>(provider.GetSelection()[0]);
        Assert.Contains("Paragraph 300.", all.GetText(-1), StringComparison.Ordinal);

        (Rect view, _) = PutALineOnTheBottomEdge(host, surface, all.Inner.GetBoundingRectangles);
        double[] wpfs = all.Inner.GetBoundingRectangles();
        double[] served = all.GetBoundingRectangles();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"WPF answers {wpfs.Length / 4} rectangles, the decorator {served.Length / 4}: {string.Join("; ", Quads(served))}");
        AssertWpfsClipOfTheView(wpfs, view);
        AssertSameRectangles(wpfs, served, "the select-all range with a line on the view's bottom edge");
    });

    /// <summary>The view scrolled so that a line only touches its bottom edge: the content moved
    /// down until the top of the lowest line with height lies on that edge. The lines are read
    /// from <paramref name="wpfsOwn"/>, WPF's own answer for a range and never the decorator's,
    /// so a decorator that drops the touching line fails its fact rather than making it skip
    /// (#2139's Codex review, round 1). WPF has clipped those lines to the view, so the line chosen has its top
    /// inside the view, where the clip has not moved it. The distance is read in screen pixels
    /// and scrolled in device-independent pixels; at a whole-number scale both are exact, the
    /// line lands on the edge, and WPF answers it zero high there. At any other scale it may land
    /// beside the edge, and the fact skips if WPF answers no line touching it, saying so. Answers
    /// the view on screen and WPF's rectangle for the touching line.</summary>
    private static (Rect View, Rect Edge) PutALineOnTheBottomEdge(ShownShell host, ReadingSurface surface, Func<double[]> wpfsOwn)
    {
        Rect view = ViewOnScreen(surface);
        double scale = Scale(surface);
        List<Rect> tall = Quads(wpfsOwn()).Where(line => line.Height > 0).ToList();
        List<Rect> candidates = tall.Where(line => line.Top > view.Top).ToList();
        Assert.True(
            tall.Count >= 3 && candidates.Count > 0,
            $"premise: {tall.Count} lines with height in the view {view}, {candidates.Count} with their top inside it: {string.Join("; ", tall)}");
        Rect chosen = candidates.MaxBy(line => line.Top);
        double pixels = chosen.Top - view.Bottom;
        double before = surface.VerticalOffset;
        surface.ScrollToVerticalOffset(before + (pixels / scale));
        host.Settle();
        view = ViewOnScreen(surface);
        List<Rect> after = Quads(wpfsOwn());
        string what = $"for the line {chosen}, a scroll of {pixels} px, the offset {before} to {surface.VerticalOffset}; the view {view}; WPF's rectangles {string.Join("; ", after)}";
        TestContext.Current.TestOutputHelper?.WriteLine($"the bottom edge at scale {scale}: {what}");
        Rect[] touching = after.Where(line => line.Height == 0 && Math.Abs(line.Top - view.Bottom) <= Tolerance).ToArray();
        if (touching.Length == 0)
        {
            if (Math.Abs(scale - Math.Round(scale)) > 1e-9)
            {
                Assert.Skip($"this desktop's scale ({scale}) put no line exactly on the view's bottom edge, so WPF answers none only touching it ({what})");
            }

            Assert.Fail($"premise: WPF answers no line only touching the view's bottom edge: {what}");
        }

        return (view, touching[0]);
    }

    /// <summary>The select-all facts' premise: WPF clips each visible line to the view, so every
    /// rectangle it answers lies inside the view, its edges included, and either has height or
    /// lies zero high on the view's bottom edge, as a line that only touches that edge does
    /// where WPF keeps it (#2139). At least <see cref="TheFewestLinesMeasured"/> of them, and
    /// all of those but one with height, so a degenerate view fails the premise rather than
    /// passing on two lines (#2144's merge judge).</summary>
    private static void AssertWpfsClipOfTheView(double[] wpfs, Rect view)
    {
        List<Rect> lines = Quads(wpfs);
        int tall = lines.Count(line => line.Height > 0);
        string[] stray = Stray(lines, view);
        Assert.True(
            lines.Count >= TheFewestLinesMeasured && tall >= TheFewestLinesMeasured - 1 && stray.Length == 0,
            $"premise: WPF answers {lines.Count} rectangles, {tall} of them with height, for the view {view}; outside it or zero high off its bottom edge: {(stray.Length == 0 ? "none" : string.Join("; ", stray))}");
    }

    /// <summary>The fewest rectangles WPF answers for the select-all over the note's middle in
    /// any geometry measured on #2139 and #2144, which answered 8 or 9.</summary>
    private const int TheFewestLinesMeasured = 8;

    /// <summary>How far apart two positions or sizes may lie and still count as one: half a
    /// screen pixel, or half a DIP for a scroll offset (Codoki on #2144).</summary>
    private const double Tolerance = 0.5;

    /// <summary>The rectangles that are not a line clipped to <paramref name="view"/>: outside
    /// it, or zero high anywhere but on its bottom edge. WPF gives a line that only touches the
    /// top edge no rectangle (measured on #2139 and #2144), so one zero high there is
    /// stray.</summary>
    private static string[] Stray(List<Rect> lines, Rect view) =>
        lines
            .Where(line => !(Within(line, view) && (line.Height > 0 || OnTheBottomEdge(line, view))))
            .Select(line => line.ToString())
            .ToArray();

    private static bool Within(Rect line, Rect view) =>
        line.Left >= view.Left - Tolerance && line.Right <= view.Right + Tolerance
            && line.Top >= view.Top - Tolerance && line.Bottom <= view.Bottom + Tolerance;

    private static bool OnTheBottomEdge(Rect line, Rect view) =>
        line.Height == 0 && Math.Abs(line.Top - view.Bottom) <= Tolerance;

    /// <summary>WPF's (x, y, width, height) quads as rectangles.</summary>
    private static List<Rect> Quads(double[] rectangles)
    {
        var quads = new List<Rect>();
        for (int index = 0; index + 3 < rectangles.Length; index += 4)
        {
            quads.Add(new Rect(rectangles[index], rectangles[index + 1], rectangles[index + 2], rectangles[index + 3]));
        }

        return quads;
    }

    /// <summary>Screen pixels to a device-independent pixel on the surface's desktop.</summary>
    private static double Scale(ReadingSurface surface) =>
        PresentationSource.FromVisual(surface)!.CompositionTarget!.TransformToDevice.M22;

    /// <summary>Paragraph 150 brought into view, then 7 px more, so the view's top edge cuts a
    /// line.</summary>
    private static void ShowTheMiddle(ShownShell host, ReadingSurface surface, ITextProvider provider)
    {
        Paragraph middle = Paragraphs(surface.Document).Single(paragraph => TextOf(paragraph) == "Paragraph 150.");
        middle.BringIntoView();
        host.Settle();
        surface.ScrollToVerticalOffset(surface.VerticalOffset + 7);
        host.Settle();
        string seen = string.Join(" ", provider.GetVisibleRanges().Select(span => span.GetText(-1)));
        Assert.True(
            seen.Contains("Paragraph 150.", StringComparison.Ordinal) && !seen.Contains("Long", StringComparison.Ordinal) && !seen.Contains("Paragraph 300.", StringComparison.Ordinal),
            $"premise: the view does not show the note's middle; it shows '{Shown(seen)}'");
    }
    private static string Shown(string text) => text.Replace("\r", "\\r").Replace("\n", "\\n");

    private static IEnumerable<Paragraph> Paragraphs(FlowDocument document) =>
        document.Blocks.SelectMany(block => block switch
        {
            Paragraph paragraph => [paragraph],
            Section section => Paragraphs(section),
            _ => Enumerable.Empty<Paragraph>(),
        });

    private static IEnumerable<Paragraph> Paragraphs(Section section) =>
        section.Blocks.SelectMany(block => block switch
        {
            Paragraph paragraph => [paragraph],
            Section inner => Paragraphs(inner),
            _ => Enumerable.Empty<Paragraph>(),
        });

    private static string TextOf(Paragraph paragraph) =>
        new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text.Trim();

    public static TheoryData<string> Fixtures => new() { "ltr", "rtl", "mixed", "wrap", "table" };

    private static string Fixture(string kind) => kind switch
    {
        "ltr" => "# Long\n\n" + Repeat(120, index => $"Paragraph {index}.\n\n") + "End mark.\n",
        "rtl" => "# Long\n\n" + Repeat(120, index => $"פסקה מספר {index} כאן בעברית.\n\n") + "End mark.\n",
        "mixed" => "# Long\n\n" + Repeat(120, index => $"Paragraph {index} ends in שלום עולם\n\n") + "End mark.\n",
        "wrap" => "# Long\n\n" + Repeat(40, index => $"Paragraph {index}: " + string.Concat(Enumerable.Repeat("lorem ipsum dolor sit amet ", 12 + (index % 9))) + "\n\n") + "End mark.\n",
        "table" => "# Table\n\nIntro.\n\n| A | B | C |\n|---|---|---|\n" + Repeat(60, index => (index % 3) switch
        {
            0 => $"| r{index} " + string.Concat(Enumerable.Repeat("long first column words ", 6)) + $"| s{index} | t{index} |\n",
            1 => $"| r{index} | s{index} | " + string.Concat(Enumerable.Repeat("long last column words ", 6)) + "|\n",
            _ => $"| r{index} | " + string.Concat(Enumerable.Repeat("middle words ", 10)) + $"| t{index} |\n",
        }) + "\nEnd mark.\n",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string Repeat(int count, Func<int, string> line) =>
        string.Concat(Enumerable.Range(1, count).Select(line));

    /// <summary>The decorator's rectangles are WPF's own at every scroll offset over two
    /// paragraph pitches, in 4-DIP steps, so each edge of the view cuts a line at some offset:
    /// for the select-all and for every line from three above the view to three below it, over
    /// left-to-right, right-to-left, mixed, wrapped and table text. WPF's visible ranges are two
    /// hit tests at the view's corners, and right-to-left text puts those at the far end of a
    /// line, so the decorator gives them a line's slack at each edge (the diff red team's
    /// finding: without it a Hebrew top line came back as a 9 px sliver). Across a table WPF's
    /// own answer for the select-all is one column (#2071), so there the select-all is compared
    /// with WPF's own answer for each paragraph and each cell by itself, in document order
    /// (<see cref="SameAsWpfsShares"/>).</summary>
    [Theory]
    [MemberData(nameof(Fixtures))]
    public void TheRectanglesAreWpfsOwnAtEveryScrollOffset(string kind) => RunSta(() =>
    {
        using var host = new ShownShell(("note.md", Fixture(kind)));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "note.md", "End mark.");
        NativeWindow.RequestUiaRoot(new WindowInteropHelper(host.Shell).Handle);
        surface.Selection.Select(surface.Document.ContentStart, surface.Document.ContentEnd);
        host.Settle();
        var all = Assert.IsType<HeadingStyleTextRange>(provider.GetSelection()[0]);
        ITextProvider wpfsProvider = Assert.IsType<HeadingStyleTextProvider>(provider).Inner;
        var wrong = new List<string>();
        int compared = 0;
        for (double offset = 0; offset <= 160; offset += 4)
        {
            surface.ScrollToVerticalOffset(offset);
            host.Settle();
            string? why;
            if (!(kind == "table" ? SameAsWpfsShares(all, wpfsProvider, surface.Document, out why) : SameAsWpf(all, out why)))
            {
                wrong.Add($"offset {offset}, the select-all: {why}");
            }

            ITextRangeProvider[] visible = provider.GetVisibleRanges();
            ITextRangeProvider cursor = visible[0].Clone();
            cursor.MoveEndpointByRange(TextPatternRangeEndpoint.End, cursor, TextPatternRangeEndpoint.Start);
            cursor.Move(TextUnit.Line, -3);
            int past = 0;
            for (int step = 0; step < 120; step++)
            {
                var line = Assert.IsType<HeadingStyleTextRange>(cursor.Clone());
                line.ExpandToEnclosingUnit(TextUnit.Line);
                compared++;
                if (!SameAsWpf(line, out string? lineWhy))
                {
                    wrong.Add($"offset {offset}, the line '{Shown(line.GetText(30))}': {lineWhy}");
                }

                if ((line.CompareEndpoints(TextPatternRangeEndpoint.Start, visible[^1], TextPatternRangeEndpoint.End) > 0 && ++past > 3)
                    || cursor.Move(TextUnit.Line, 1) == 0)
                {
                    break;
                }
            }
        }

        Assert.True(compared > 100, $"premise: only {compared} lines were compared");
        Assert.True(wrong.Count == 0, $"{wrong.Count} answers differ from WPF's ({kind}): " + string.Join("; ", wrong.Take(8)));
    });

    /// <summary>A reading view about one line tall over right-to-left text: WPF's visible
    /// ranges throw there (their top-left hit lies after their bottom-right one), and the
    /// decorator answers WPF's own rectangles rather than the throw.</summary>
    [Fact]
    public void AViewOneLineTallOverRightToLeftTextAnswersWpfsRectangles() => RunSta(() =>
    {
        using var host = new ShownShell(("note.md", "# Long\n\n" + Repeat(60, index => $"פסקה מספר {index} כאן בעברית\n\n") + "End mark.\n"));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "note.md", "End mark.");
        surface.Selection.Select(surface.Document.ContentStart, surface.Document.ContentEnd);
        host.Settle();
        var all = Assert.IsType<HeadingStyleTextRange>(provider.GetSelection()[0]);
        ITextProvider wpfs = Assert.IsType<HeadingStyleTextProvider>(provider).Inner;
        surface.Height = 36;
        host.Settle();
        var wrong = new List<string>();
        int threw = 0;
        for (double offset = 60; offset <= 400; offset += 2)
        {
            surface.ScrollToVerticalOffset(offset);
            host.Settle();
            try
            {
                _ = wpfs.GetVisibleRanges();
            }
            catch (ArgumentException)
            {
                threw++;
            }

            try
            {
                if (!SameAsWpf(all, out string? why))
                {
                    wrong.Add($"offset {offset}: {why}");
                }
            }
            catch (ArgumentException exception)
            {
                wrong.Add($"offset {offset}: threw {exception.Message}");
            }
        }

        Assert.True(threw > 0, "premise: WPF's visible ranges never threw over this view");
        Assert.True(wrong.Count == 0, $"{wrong.Count} offsets went wrong: " + string.Join("; ", wrong.Take(6)));
    });

    /// <summary>The same one-line view: where WPF's own visible ranges throw, the decorator's
    /// answer instead (the merge judge's M1 on #2072). A screen reader asking what is on
    /// screen (NVDA's screen review and mouse tracking do) gets the span between the view's
    /// corners, put in order, never E_INVALIDARG. The span shows exactly the lines WPF shows
    /// in the view (here none: WPF's throws come where the view sits between two paragraphs),
    /// and holds no text that lies outside the view.</summary>
    [Fact]
    public void AViewOneLineTallOverRightToLeftTextAnswersItsVisibleRanges() => RunSta(() =>
    {
        using var host = new ShownShell(("note.md", "# Long\n\n" + Repeat(60, index => $"פסקה מספר {index} כאן בעברית\n\n") + "End mark.\n"));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "note.md", "End mark.");
        ITextProvider wpfs = Assert.IsType<HeadingStyleTextProvider>(provider).Inner;
        surface.Height = 36;
        host.Settle();
        var wrong = new List<string>();
        int threw = 0;
        for (double offset = 60; offset <= 400; offset += 2)
        {
            surface.ScrollToVerticalOffset(offset);
            host.Settle();
            try
            {
                _ = wpfs.GetVisibleRanges();
                continue;
            }
            catch (ArgumentException)
            {
                threw++;
            }

            try
            {
                ITextRangeProvider[] visible = provider.GetVisibleRanges();
                if (visible.Length == 0 || visible.Any(range => range is not HeadingStyleTextRange))
                {
                    wrong.Add($"offset {offset}: {visible.Length} ranges, not all the decorator's");
                    continue;
                }

                // What shows: WPF's own rectangles for the whole note that meet the view (none
                // where the view sits between two paragraphs).
                Rect view = ViewOnScreen(surface);
                double[] shown = Meeting(wpfs.DocumentRange.GetBoundingRectangles(), view);
                double[] rectangles = visible.SelectMany(range => range.GetBoundingRectangles()).ToArray();
                double[] answered = Meeting(rectangles, view);
                if (answered.Length != shown.Length
                    || answered.Zip(shown).Any(pair => Math.Abs(pair.First - pair.Second) > Tolerance))
                {
                    wrong.Add($"offset {offset}: the visible ranges show {answered.Length / 4} lines, the view {shown.Length / 4}");
                }

                string text = string.Concat(visible.Select(range => range.GetText(-1)));
                if (!string.IsNullOrWhiteSpace(text) && answered.Length == 0)
                {
                    wrong.Add($"offset {offset}: the visible ranges hold \"{text.Trim()}\", none of it in the view");
                }
            }
            catch (ArgumentException exception)
            {
                wrong.Add($"offset {offset}: threw {exception.Message}");
            }
        }

        Assert.True(threw > 0, "premise: WPF's own visible ranges never threw over this view");
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {threw} offsets went wrong: " + string.Join("; ", wrong.Take(6)));
    });

    /// <summary>The corners the provider orders itself are the scroll viewport's, the area WPF's
    /// own hits use, not the whole surface's: a hit in the surface's padding, outside the text
    /// view, snaps to the document's start (measured: a view between two paragraphs answered
    /// the heading scrolled away above it).</summary>
    [Fact]
    public void TheViewTheProviderHitsIsTheScrollViewport() => RunSta(() =>
    {
        using var host = new ShownShell(("note.md", "# Long\n\n" + Repeat(60, index => $"Paragraph {index}.\n\n") + "End mark.\n"));
        (ReadingSurface surface, _) = OpenReading(host, "note.md", "End mark.");
        surface.Height = 36;
        host.Settle();
        Rect viewport = ViewOnScreen(surface);
        Rect served = Assert.IsType<Rect>(surface.ViewOnScreen());
        Assert.True(
            Math.Abs(served.Top - viewport.Top) < Tolerance && Math.Abs(served.Bottom - viewport.Bottom) < Tolerance
                && Math.Abs(served.Left - viewport.Left) < Tolerance && Math.Abs(served.Right - viewport.Right) < Tolerance,
            $"the provider hits {served}, the viewport is {viewport}");
    });

    /// <summary>The same one-line view over a long right-to-left note: where WPF's visible
    /// ranges throw, the select-all's rectangles still come back without WPF walking every line
    /// of the note, and they are WPF's own (Codex, round 1: the first answer to the throw was
    /// WPF's whole-range walk).</summary>
    [Fact]
    public void AOneLineViewOverALongRightToLeftNoteAnswersQuickly() => RunSta(() =>
    {
        using var host = new ShownShell(("note.md", "# Long\n\n" + Repeat(1200, index => $"פסקה מספר {index} כאן בעברית\n\n") + "End mark.\n"));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "note.md", "End mark.");
        surface.Selection.Select(surface.Document.ContentStart, surface.Document.ContentEnd);
        host.Settle();
        var all = Assert.IsType<HeadingStyleTextRange>(provider.GetSelection()[0]);
        ITextProvider wpfsProvider = Assert.IsType<HeadingStyleTextProvider>(provider).Inner;
        surface.Height = 36;
        host.Settle();
        var timed = new List<string>();
        for (double offset = 60; offset <= 400 && timed.Count < 4; offset += 2)
        {
            surface.ScrollToVerticalOffset(offset);
            host.Settle();
            try
            {
                _ = wpfsProvider.GetVisibleRanges();
                continue;
            }
            catch (ArgumentException)
            {
                // WPF's corners come out of order here: the case under test.
            }

            // Timed against WPF's own walk over the same range at the same offset, so the
            // comparison holds on a faster or slower machine.
            var clock = Stopwatch.StartNew();
            double[] served = all.GetBoundingRectangles();
            long servedMs = clock.ElapsedMilliseconds;
            clock.Restart();
            double[] wpfs = all.Inner.GetBoundingRectangles();
            long wpfMs = clock.ElapsedMilliseconds;
            timed.Add($"offset {offset}: {served.Length / 4} rectangles in {servedMs} ms, WPF's own {wpfs.Length / 4} in {wpfMs} ms");
            Assert.True(wpfMs >= 100, "premise: WPF's own walk is too quick to compare with: " + string.Join("; ", timed));
            Assert.True(servedMs * 4 < wpfMs, "the select-all's rectangles cost what WPF's walk does: " + string.Join("; ", timed));
            Assert.True(
                SameAsWpf(all, out string? why),
                $"offset {offset}: the decorator's rectangles are not WPF's own: {why}");
        }

        Assert.True(timed.Count > 0, "premise: WPF's visible ranges never threw over this view");
    });

    /// <summary>A note that begins with a table: WPF answers the document range no rectangle
    /// at all (Codex, round 1, measured), where UI Automation's contract is the visible lines.
    /// The decorator answers the visible lines: rectangles, each a line clipped to the view as
    /// WPF clips it, so each has height or lies zero high on the view's bottom edge, which the
    /// line only touches (#2139; WPF gives a line that only touches the top edge no rectangle,
    /// measured on #2144), no rectangle twice, and among them each line WPF answers for the
    /// long cell's text, which WPF does answer (#2139), at WPF's height. The one exception is
    /// the line that holds the cell's first character: WPF answers it 44 pixels high at scale 2
    /// for a range that starts on that character and 52 for one that starts before it (measured
    /// on #2139), so that line may be answered taller, never shorter, and never taller than the
    /// distance from its top to the next line's top (#2144). Each of the cells that show beside
    /// the long cell and its header, header B, header C, cell b and cell c, is answered too,
    /// each at WPF's own rectangle for its text (#2143).</summary>
    [Fact]
    public void ATableFirstNotesDocumentRangeAnswersItsVisibleLines() => TableFirstDocumentRange(onTheBottomEdge: false);

    /// <summary>#2139: the same note scrolled until the view's top lies three lines below the
    /// top of the long cell's first line, so the row's other cells, one line tall, lie above the
    /// view and every visible line is the long cell's; then scrolled so that the top of a line
    /// lies on the view's bottom edge, the edge a view's height alone can put on a line, as a
    /// GitHub-hosted runner's did for the select-all. WPF answers that line zero high on the
    /// edge, and the document range answers exactly WPF's own rectangles for the long cell's
    /// text, the touching line included. WPF's own answer for the document range is empty, so
    /// the scrolls and the touching line are read from WPF's own answer for the cell's text. A
    /// view taller than the cell below its first line skips, saying so, and so does a scroll
    /// that stops short of its target at the end of the scroll range; one that stops short
    /// anywhere else fails (#2144's merge judge). At offset 0 the page padding keeps any line
    /// off the top edge.</summary>
    [Fact]
    public void ATableFirstNotesDocumentRangeAnswersItsVisibleLinesWithALineOnTheViewsBottomEdge() => TableFirstDocumentRange(onTheBottomEdge: true);

    private static void TableFirstDocumentRange(bool onTheBottomEdge) => RunSta(() =>
    {
        string cell = string.Concat(Enumerable.Repeat("long first column words ", 60));
        using var host = new ShownShell(("note.md", $"| A | B | C |\n|---|---|---|\n| {cell}| b | c |\n\nEnd mark.\n"));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "note.md", "End mark.");
        NativeWindow.RequestUiaRoot(new WindowInteropHelper(host.Shell).Handle);
        Rect view = ViewOnScreen(surface);
        var document = Assert.IsType<HeadingStyleTextRange>(provider.DocumentRange);

        // WPF's own range over the long cell's text, from its first word to its last.
        ITextRangeProvider theCell = document.Inner.FindText("long first column words", false, false)
            ?? throw new InvalidOperationException("premise: WPF found no cell text");
        ITextRangeProvider firstWords = theCell.Clone();
        ITextRangeProvider lastWords = document.Inner.FindText("long first column words", true, false)
            ?? throw new InvalidOperationException("premise: WPF found no cell text backward");
        theCell.MoveEndpointByRange(TextPatternRangeEndpoint.End, lastWords, TextPatternRangeEndpoint.End);
        List<Rect> cellLines = Quads(theCell.GetBoundingRectangles());
        Assert.True(
            cellLines.Count >= 3 && cellLines[0].Height > 0,
            $"premise: WPF answers the long cell's text {cellLines.Count} rectangles in the view {view}: {string.Join("; ", cellLines)}");

        Rect? edge = null;
        if (onTheBottomEdge)
        {
            double scale = Scale(surface);
            Rect firstLine = cellLines[0];
            double pitch = cellLines[1].Top - firstLine.Top;
            double start = surface.VerticalOffset;
            double target = start + (((firstLine.Top - view.Top) + (3 * pitch)) / scale);
            surface.ScrollToVerticalOffset(target);
            host.Settle();
            if (Math.Abs(surface.VerticalOffset - target) > Tolerance)
            {
                // Only the note's extent may stop the scroll: anything else that held
                // it (a coerced offset, a scroll not applied) fails rather than skips.
                Assert.True(
                    surface.VerticalOffset >= surface.ExtentHeight - surface.ViewportHeight - Tolerance,
                    $"premise: the scroll to {target} DIP stopped at {surface.VerticalOffset}, short of the end of the scroll range (extent {surface.ExtentHeight}, viewport {surface.ViewportHeight})");
                Assert.Skip($"this view cannot scroll the note to {target} DIP (offset {surface.VerticalOffset}, extent {surface.ExtentHeight}, viewport {surface.ViewportHeight}), so the long cell cannot fill it");
            }

            (view, Rect touching) = PutALineOnTheBottomEdge(host, surface, theCell.GetBoundingRectangles);
            edge = touching;
            double firstLineBottom = firstLine.Top + pitch - ((surface.VerticalOffset - start) * scale);
            if (firstLineBottom > view.Top + Tolerance)
            {
                Assert.Skip($"this view ({view.Height / scale} DIP tall) is taller than the long cell below its first line, whose bottom now lies at {firstLineBottom}, inside the view {view}, so the row's other cells show");
            }
        }

        Assert.True(
            document.Inner.GetBoundingRectangles().Length == 0,
            "premise: WPF's own answer for a table-first note's document range is no longer empty");

        double[] wpfs = theCell.GetBoundingRectangles();
        double[] served = document.GetBoundingRectangles();
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"the view {view} at offset {surface.VerticalOffset} at scale {Scale(surface)}, the viewport {surface.ViewportWidth} by {surface.ViewportHeight} DIP, the extent {surface.ExtentHeight} DIP, the long cell {CellHeight(surface)} DIP high; WPF answers the long cell's text {string.Join("; ", Quads(wpfs))}; the document range {string.Join("; ", Quads(served))}");
        Assert.True(served.Length > 0, "the document range answered no rectangle, as WPF's own does");
        string[] stray = Stray(Quads(served), view);
        Assert.True(
            stray.Length == 0,
            $"{stray.Length} of {served.Length / 4} rectangles are not a line clipped to the view {view}: {string.Join("; ", stray)}");
        double? firstCharactersLine = Quads(firstWords.GetBoundingRectangles()).Select(words => (double?)words.Top).FirstOrDefault();
        AssertEachLineOnce(wpfs, served, "the document range", firstCharactersLine);
        if (!onTheBottomEdge)
        {
            // #2143: at offset 0 the header's other cells and the row's short cells show beside
            // the long cell, and each is answered.
            string[] unanswered = OtherCells(document.Inner)
                .Where(other => !Quads(served).Any(rect => SameLine(rect, other.Line) && rect.Height >= other.Line.Height - 0.5))
                .Select(other => $"{other.Name} {other.Line}")
                .ToArray();
            Assert.True(
                unanswered.Length == 0,
                $"the document range answers no rectangle for {string.Join(", ", unanswered)}; it answers {string.Join("; ", Quads(served))}");
        }

        if (edge is Rect line)
        {
            Assert.True(
                Quads(served).Any(rect => rect.Height == 0 && Near(rect, line)),
                $"the document range does not answer the line WPF keeps zero high on the view's bottom edge, {line}: {string.Join("; ", Quads(served))}");
            AssertSameRectangles(wpfs, served, "the document range with a line on the view's bottom edge, every visible line the long cell's");
        }
    });

    /// <summary>#2143's cells of the table-first note: WPF's own rectangle for each of header B,
    /// header C, cell b and cell c, read through WPF's range over its text. The capitals lie only
    /// in the header; the small letters are found from the note's end, since the long cell's
    /// "column" holds a c.</summary>
    private static List<(string Name, Rect Line)> OtherCells(ITextRangeProvider wpfsDocument)
    {
        var cells = new List<(string Name, Rect Line)>();
        foreach ((string name, string text, bool backward) in new[] { ("header B", "B", false), ("header C", "C", false), ("cell b", "b", true), ("cell c", "c", true) })
        {
            ITextRangeProvider found = wpfsDocument.FindText(text, backward, false)
                ?? throw new InvalidOperationException($"premise: WPF found no {name}");
            List<Rect> lines = Quads(found.GetBoundingRectangles());
            Assert.True(lines.Count == 1 && lines[0].Height > 0, $"premise: WPF answers {name} {lines.Count} rectangles: {string.Join("; ", lines)}");
            cells.Add((name, lines[0]));
        }

        return cells;
    }

    private const string TableInView = "Intro line.\n\n| Alpha | Beta | Gamma |\n|---|---|---|\n| Delta | Epsilon | Zeta |\n| אלף | בית | גימל |\n\nAfter line.\n";

    /// <summary>#2071: a table in view after a paragraph, with a right-to-left row. A range across
    /// it answers, in document order, one rectangle for each line of each cell and paragraph: the
    /// document range, the select-all, a clone of it, and a found paragraph grown to the found
    /// paragraph after the table. Each line is WPF's own rectangle for that text alone, at its
    /// left, top and width, and never shorter: WPF answers a line shorter for a range that starts
    /// on its first character than for one that starts before it (measured on #2139). Nothing
    /// twice, nothing out of order at a cell's edge.</summary>
    [Fact]
    public void ARangeAcrossATableInViewAnswersEveryCell() => RunSta(() =>
    {
        using var host = new ShownShell(("table.md", TableInView));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "table.md", "After line.");
        NativeWindow.RequestUiaRoot(new WindowInteropHelper(host.Shell).Handle);
        ITextProvider wpfs = Assert.IsType<HeadingStyleTextProvider>(provider).Inner;
        var expected = new List<(string Text, Rect Line)>();
        foreach (string text in new[] { "Intro line.", "Alpha", "Beta", "Gamma", "Delta", "Epsilon", "Zeta", "אלף", "בית", "גימל", "After line." })
        {
            ITextRangeProvider found = wpfs.DocumentRange.FindText(text, false, false)
                ?? throw new InvalidOperationException($"premise: WPF found no '{text}'");
            List<Rect> lines = Quads(found.GetBoundingRectangles());
            Assert.True(lines.Count == 1 && lines[0].Height > 0, $"premise: WPF answers '{text}' {lines.Count} rectangles: {string.Join("; ", lines)}");
            expected.Add((text, lines[0]));
        }

        surface.Selection.Select(surface.Document.ContentStart, surface.Document.ContentEnd);
        host.Settle();
        Assert.True(surface.VerticalOffset == 0, $"premise: the short note scrolled to {surface.VerticalOffset}");
        ITextRangeProvider all = provider.GetSelection()[0];
        ITextRangeProvider grown = provider.DocumentRange.FindText("Intro line.", false, false)
            ?? throw new InvalidOperationException("premise: no 'Intro line.'");
        grown.MoveEndpointByRange(
            TextPatternRangeEndpoint.End,
            provider.DocumentRange.FindText("After line.", false, false) ?? throw new InvalidOperationException("premise: no 'After line.'"),
            TextPatternRangeEndpoint.End);
        var wrong = new List<string>();
        foreach ((string name, ITextRangeProvider range) in new[]
        {
            ("the document range", provider.DocumentRange),
            ("the select-all", all),
            ("a clone of the select-all", all.Clone()),
            ("a found paragraph grown past the table", grown),
        })
        {
            List<Rect> answered = Quads(range.GetBoundingRectangles());
            string[] missing = expected.Where(line => !answered.Any(rect => SameLine(rect, line.Line))).Select(line => line.Text).ToArray();
            if (missing.Length > 0)
            {
                wrong.Add($"{name} answers no rectangle for {string.Join(", ", missing)}");
            }
            else if (answered.Count != expected.Count
                || expected.Where((line, index) => !SameLine(answered[index], line.Line) || answered[index].Height < line.Line.Height - 0.5).Any())
            {
                wrong.Add($"{name} answers {string.Join("; ", answered)} for {string.Join("; ", expected.Select(line => $"{line.Text} {line.Line}"))}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join(" | ", wrong));
    });

    /// <summary>CB-21 and #2071: a row of three cells, each wrapping to
    /// well over a thousand lines, with the view in the row's middle. The document range answers each
    /// cell's lines on screen, first cell first, each exactly WPF's own rectangles for that
    /// cell's text, and it answers them without WPF walking the cells' lines below the view (or
    /// above it): each cell is asked only for its lines near the view. Timed against WPF's own
    /// walk over the document range at the same offset, which goes down the first column, so the
    /// comparison holds on a faster or slower machine. WPF's walk costs about the square of a
    /// cell's lines, and the fact asks for four, so a cell has 1,500 phrases and no more. A
    /// machine whose walk takes under 100 ms is too quick to compare with, and the fact skips
    /// there, saying so.</summary>
    [Fact]
    public void ARowOfCellsOverAThousandLinesLongAnswersItsMiddleQuickly() => RunSta(() =>
    {
        string[] columns = ["first column words", "second column words", "third column words"];
        string Cell(string words) => string.Concat(Enumerable.Repeat(words + " ", 1500));
        using var host = new ShownShell(("note.md", $"Intro line.\n\n| A | B | C |\n|---|---|---|\n| {Cell(columns[0])}| {Cell(columns[1])}| {Cell(columns[2])}|\n\nEnd mark.\n"));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "note.md", "End mark.");
        NativeWindow.RequestUiaRoot(new WindowInteropHelper(host.Shell).Handle);
        surface.ScrollToVerticalOffset(surface.ExtentHeight / 2);
        host.Settle();
        Rect view = ViewOnScreen(surface);
        var document = Assert.IsType<HeadingStyleTextRange>(provider.DocumentRange);

        // WPF's own answer for each cell's text, from its first words to its last: the lines of
        // that cell on screen.
        var cells = new List<double>();
        foreach (string words in columns)
        {
            ITextRangeProvider cell = document.Inner.FindText(words, false, false)
                ?? throw new InvalidOperationException($"premise: WPF found no '{words}'");
            ITextRangeProvider firstWords = cell.Clone();
            ITextRangeProvider lastWords = document.Inner.FindText(words, true, false)
                ?? throw new InvalidOperationException($"premise: WPF found no '{words}' backward");
            cell.MoveEndpointByRange(TextPatternRangeEndpoint.End, lastWords, TextPatternRangeEndpoint.End);
            double[] lines = cell.GetBoundingRectangles();
            Assert.True(
                words != columns[0] || (firstWords.GetBoundingRectangles().Length == 0 && lastWords.GetBoundingRectangles().Length == 0),
                $"premise: the view {view} at offset {surface.VerticalOffset} of {surface.ExtentHeight} shows the start or the end of the first cell");
            cells.AddRange(lines);
        }

        Assert.True(
            Quads(cells.ToArray()).Count(line => line.Height > 0) >= 3,
            $"premise: WPF answers the cells' text {string.Join("; ", Quads(cells.ToArray()))} in the view {view}");
        var clock = Stopwatch.StartNew();
        double[] served = document.GetBoundingRectangles();
        long servedMs = clock.ElapsedMilliseconds;
        clock.Restart();
        double[] wpfs = document.Inner.GetBoundingRectangles();
        long wpfMs = clock.ElapsedMilliseconds;
        string timed = $"the document range: {served.Length / 4} rectangles in {servedMs} ms, WPF's own {wpfs.Length / 4} in {wpfMs} ms";
        TestContext.Current.TestOutputHelper?.WriteLine($"{timed}; the view {view} at offset {surface.VerticalOffset} of {surface.ExtentHeight}");
        AssertSameRectangles(cells.ToArray(), served, "the document range in the row's middle");
        AssertQuickerThanWpfsWalk(servedMs, wpfMs, timed);
    });

    /// <summary>The timing facts' comparison: the decorator's answer in under a quarter of WPF's
    /// own walk. A walk under 100 ms is too quick to compare with, and the fact skips.</summary>
    private static void AssertQuickerThanWpfsWalk(long servedMs, long wpfMs, string timed)
    {
        if (wpfMs < 100)
        {
            Assert.Skip("WPF's own walk is too quick on this machine to compare with: " + timed);
        }

        Assert.True(servedMs * 4 < wpfMs, "the rectangles cost what WPF's walk does: " + timed);
    }

    /// <summary>#2071: a first cell of more than a thousand lines beside two
    /// one-word cells, with the view in the row's middle. The document range answers exactly
    /// WPF's own rectangles for the long cell's text, and its time is recorded against WPF's own
    /// walk over the document range. By reading, the short cells lie above the view and are not
    /// asked, so the time is small; the assert holds a bound of two and a half
    /// times WPF's walk, because a short cell that is asked, as when its character rectangles
    /// can't be read, walks on through the long cell.</summary>
    [Fact]
    public void ARowWhoseFirstCellWrapsToOverAThousandLinesAnswersItsMiddleQuickly() => RunSta(() =>
    {
        string cell = string.Concat(Enumerable.Repeat("long first column words ", 1500));
        using var host = new ShownShell(("note.md", $"Intro line.\n\n| A | B | C |\n|---|---|---|\n| {cell}| b | c |\n\nEnd mark.\n"));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "note.md", "End mark.");
        NativeWindow.RequestUiaRoot(new WindowInteropHelper(host.Shell).Handle);
        surface.ScrollToVerticalOffset(surface.ExtentHeight / 2);
        host.Settle();
        Rect view = ViewOnScreen(surface);
        var document = Assert.IsType<HeadingStyleTextRange>(provider.DocumentRange);
        ITextRangeProvider theCell = document.Inner.FindText("long first column words", false, false)
            ?? throw new InvalidOperationException("premise: WPF found no cell text");
        theCell.MoveEndpointByRange(
            TextPatternRangeEndpoint.End,
            document.Inner.FindText("long first column words", true, false) ?? throw new InvalidOperationException("premise: no cell text backward"),
            TextPatternRangeEndpoint.End);
        double[] cellLines = theCell.GetBoundingRectangles();
        Assert.True(
            Quads(cellLines).Count(line => line.Height > 0) >= 3,
            $"premise: WPF answers the long cell's text {string.Join("; ", Quads(cellLines))} in the view {view} at offset {surface.VerticalOffset} of {surface.ExtentHeight}");

        var clock = Stopwatch.StartNew();
        double[] served = document.GetBoundingRectangles();
        long servedMs = clock.ElapsedMilliseconds;
        clock.Restart();
        double[] wpfs = document.Inner.GetBoundingRectangles();
        long wpfMs = clock.ElapsedMilliseconds;
        string timed = $"the document range: {served.Length / 4} rectangles in {servedMs} ms, WPF's own {wpfs.Length / 4} in {wpfMs} ms";
        TestContext.Current.TestOutputHelper?.WriteLine($"{timed}; the view {view} at offset {surface.VerticalOffset} of {surface.ExtentHeight}");
        AssertSameRectangles(cellLines, served, "the document range in the middle of a long first cell beside two short ones");
        if (wpfMs < 100)
        {
            Assert.Skip("WPF's own walk is too quick on this machine to compare with: " + timed);
        }

        // The bound (#2071): a short cell asked walks on through
        // the long cell beside it, so two of them cost up to about twice WPF's own walk.
        Assert.True(servedMs * 2 < wpfMs * 5, "the rectangles cost more than two and a half times WPF's walk: " + timed);
    });

    /// <summary>#2071: a range wholly inside a short cell to the right of a longer
    /// cell answers WPF's own rectangles, with the view's bottom edge cutting the short cell's last
    /// line (where a line move from it goes to the longer cell's next line, to its left) and with
    /// the row wholly in view: the cell's text, a line range on its last line, and the next cell's
    /// text. The select-all answers each of the short cell's lines too.</summary>
    [Fact]
    public void ARangeInsideAShortCellBesideALongerOneAnswersWpfsOwn() => RunSta(() =>
    {
        string longCell = string.Concat(Enumerable.Repeat("long first column words ", 60));
        string shortCell = string.Concat(Enumerable.Repeat("bee ", 20));
        using var host = new ShownShell(("note.md", Repeat(40, index => $"Paragraph {index}.\n\n") + $"| A | B | C |\n|---|---|---|\n| {longCell}| {shortCell}| sea |\n\nEnd mark.\n"));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "note.md", "End mark.");
        NativeWindow.RequestUiaRoot(new WindowInteropHelper(host.Shell).Handle);
        System.Windows.Documents.TableCell bee = surface.Document.Blocks.OfType<System.Windows.Documents.Table>().Single()
            .RowGroups.SelectMany(group => group.Rows).SelectMany(row => row.Cells)
            .Single(cell => new TextRange(cell.ContentStart, cell.ContentEnd).Text.Contains("bee", StringComparison.Ordinal));

        // The short cell's paragraph, not the cell: the cell is as tall as the long cell's row.
        bee.Blocks.FirstBlock.BringIntoView();
        host.Settle();

        // The decorator's ranges, each over a short cell's text, and its caret line on the cell's
        // last line: a caret at the end of its last word.
        ITextRangeProvider Bees() =>
            Grown(provider.DocumentRange.FindText("bee", false, false), provider.DocumentRange.FindText("bee", true, false));
        ITextRangeProvider Sea() => provider.DocumentRange.FindText("sea", false, false)
            ?? throw new InvalidOperationException("premise: no 'sea'");
        ITextRangeProvider LastBeeLine()
        {
            ITextRangeProvider caret = provider.DocumentRange.FindText("bee", true, false)
                ?? throw new InvalidOperationException("premise: no 'bee' backward");
            caret.MoveEndpointByRange(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End);
            caret.ExpandToEnclosingUnit(TextUnit.Line);
            return caret;
        }

        List<Rect> bees = Quads(((HeadingStyleTextRange)Bees()).Inner.GetBoundingRectangles());
        Assert.True(
            bees.Count >= 2 && bees.All(line => line.Height > 0),
            $"premise: the short cell does not show two whole lines with the row in view: {string.Join("; ", bees)}");
        var wrong = new List<string>();
        void Compare(string where)
        {
            foreach ((string name, ITextRangeProvider range) in new[] { ("the short cell's text", Bees()), ("its last line", LastBeeLine()), ("the next cell's text", Sea()) })
            {
                var wrapped = Assert.IsType<HeadingStyleTextRange>(range);
                if (!SameAsWpf(wrapped, out string? why))
                {
                    wrong.Add($"{where}, {name}: {why}");
                }
            }
        }

        Compare("the row in view");
        surface.Selection.Select(surface.Document.ContentStart, surface.Document.ContentEnd);
        host.Settle();
        bee.Blocks.FirstBlock.BringIntoView();
        host.Settle();
        List<Rect> all = Quads(provider.GetSelection()[0].GetBoundingRectangles());
        string[] missing = Quads(((HeadingStyleTextRange)Bees()).Inner.GetBoundingRectangles())
            .Where(line => !all.Any(rect => SameLine(rect, line))).Select(line => line.ToString()).ToArray();
        if (missing.Length > 0)
        {
            wrong.Add($"the select-all with the row in view answers none of the short cell's lines {string.Join("; ", missing)}");
        }

        // The view's bottom edge through the middle of the short cell's last line, from WPF's own
        // rectangle for it.
        Rect view = ViewOnScreen(surface);
        Rect last = Quads(((HeadingStyleTextRange)Bees()).Inner.GetBoundingRectangles()).MaxBy(line => line.Top);
        surface.ScrollToVerticalOffset(surface.VerticalOffset + ((last.Top + (last.Height / 2) - view.Bottom) / Scale(surface)));
        host.Settle();
        view = ViewOnScreen(surface);
        List<Rect> cut = Quads(((HeadingStyleTextRange)Bees()).Inner.GetBoundingRectangles());
        Assert.True(
            cut.Count > 0 && Math.Abs(cut.MaxBy(line => line.Top).Bottom - view.Bottom) <= 1,
            $"premise: the view {view} at offset {surface.VerticalOffset} does not cut the short cell's last line: WPF answers {string.Join("; ", cut)}");
        Compare("the bottom edge through the short cell's last line");
        Assert.True(wrong.Count == 0, string.Join(" | ", wrong));
    });

    private static ITextRangeProvider Grown(ITextRangeProvider? first, ITextRangeProvider? last)
    {
        Assert.NotNull(first);
        Assert.NotNull(last);
        first.MoveEndpointByRange(TextPatternRangeEndpoint.End, last, TextPatternRangeEndpoint.End);
        return first;
    }

    /// <summary>#2071: a table of 250 rows with the view far down. The select-all
    /// and the document range each answer a rectangle in each of the table's three columns,
    /// nothing twice and nothing outside the view. Each one's time is printed, not held: by
    /// reading, the decorator walks every line the base's walk covers here, and the cells beside
    /// them, so no bound it meets would catch the base, which goes red at the column count;
    /// <see cref="ARowOfCellsOverAThousandLinesLongAnswersItsMiddleQuickly"/> holds the time claim.
    /// 250 rows, not 2,000: a note's open time grows with the square of its rows (#2290).</summary>
    [Fact]
    public void ALongTableAnswersItsRectanglesFarDownInEveryColumn() => RunSta(() =>
    {
        using var host = new ShownShell(("table.md", "Intro line.\n\n| A | B | C |\n|---|---|---|\n" + Repeat(250, index => $"| r{index} | s{index} | t{index} |\n") + "\nEnd mark.\n"));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "table.md", "End mark.");
        NativeWindow.RequestUiaRoot(new WindowInteropHelper(host.Shell).Handle);
        surface.Selection.Select(surface.Document.ContentStart, surface.Document.ContentEnd);
        host.Settle();
        surface.ScrollToVerticalOffset(surface.ExtentHeight * 3 / 4);
        host.Settle();
        Rect view = ViewOnScreen(surface);
        var wrong = new List<string>();
        foreach ((string name, ITextRangeProvider range) in new[] { ("the select-all", provider.GetSelection()[0]), ("the document range", provider.DocumentRange) })
        {
            var clock = Stopwatch.StartNew();
            List<Rect> rectangles = Quads(range.GetBoundingRectangles());
            clock.Stop();
            int columns = rectangles.Where(rect => rect.Height > 0).Select(rect => Math.Round(rect.Left)).Distinct().Count();
            string[] twice = rectangles.Where((rect, index) => rectangles.Skip(index + 1).Any(other => SameLine(rect, other))).Select(rect => rect.ToString()).ToArray();
            string[] stray = Stray(rectangles, view);
            TestContext.Current.TestOutputHelper?.WriteLine($"{name}: {rectangles.Count} rectangles in {clock.ElapsedMilliseconds} ms, in {columns} columns, at offset {surface.VerticalOffset} of {surface.ExtentHeight}");
            if (columns < 3 || twice.Length > 0 || stray.Length > 0)
            {
                wrong.Add($"{name}: {rectangles.Count} rectangles in {clock.ElapsedMilliseconds} ms, in {columns} columns; twice {string.Join("; ", twice)}; outside the view {view} {string.Join("; ", stray)}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join(" | ", wrong));
    });

    /// <summary><paramref name="served"/> answers no line twice, answers each of the lines in
    /// <paramref name="wpfs"/>, WPF's own answer for part of the range, at WPF's height, and
    /// answers nothing else over those lines: no rectangle that meets the box they fill
    /// matches none of them (#2139's Codex review, round 4). Lines are matched by
    /// <see cref="SameLine"/>. The line whose top is <paramref name="startsWpfsRange"/>, where
    /// WPF's range starts on the line's first character, may be answered taller than WPF
    /// answers it there, never shorter: WPF answers such a line shorter for a range that starts
    /// on that character than for one that starts before it. It is never answered taller than
    /// its pitch, the distance from its top to the next line's top in <paramref name="wpfs"/>
    /// (#2144's merge judge: without that bound, the line answered down to the view's bottom
    /// passed).</summary>
    private static void AssertEachLineOnce(double[] wpfs, double[] served, string what, double? startsWpfsRange)
    {
        List<Rect> answered = Quads(served);
        string[] twice = answered.Where((rect, index) => answered.Skip(index + 1).Any(other => SameLine(rect, other))).Select(rect => rect.ToString()).ToArray();
        Assert.True(twice.Length == 0, $"{what} answers {twice.Length} lines twice: {string.Join("; ", twice)}");
        List<Rect> lines = Quads(wpfs);
        var wrong = new List<string>();
        if (lines.Count > 0)
        {
            double boxLeft = lines.Min(line => line.Left);
            double boxRight = lines.Max(line => line.Right);
            double boxTop = lines.Min(line => line.Top);
            double boxBottom = lines.Max(line => line.Bottom);
            wrong.AddRange(answered
                .Where(rect => rect.Left < boxRight && rect.Right > boxLeft && rect.Top <= boxBottom && rect.Bottom >= boxTop
                    && !lines.Any(line => SameLine(rect, line)))
                .Select(rect => $"{rect} answered over WPF's lines, matching none of them"));
        }

        foreach (Rect line in lines)
        {
            Rect[] same = answered.Where(rect => SameLine(rect, line)).ToArray();
            bool startsTheRange = startsWpfsRange is double top && Math.Abs(line.Top - top) <= Tolerance;
            double pitch = lines.Where(next => next.Top > line.Top + Tolerance).Select(next => next.Top - line.Top).DefaultIfEmpty(double.PositiveInfinity).Min();
            if (same.Length == 0)
            {
                wrong.Add($"{line} not answered");
            }
            else if (startsTheRange
                ? same[0].Height < line.Height - Tolerance || same[0].Height > pitch + Tolerance
                : Math.Abs(same[0].Height - line.Height) > Tolerance)
            {
                wrong.Add(startsTheRange ? $"{line} answered {same[0].Height} high, its pitch {pitch}" : $"{line} answered {same[0].Height} high");
            }
        }

        Assert.True(
            wrong.Count == 0,
            $"{what} differs from WPF's {wpfs.Length / 4} lines in {wrong.Count} places: {string.Join("; ", wrong)}; it answers {string.Join("; ", answered)}");
    }

    /// <summary>Two rectangles of one line: the same left, top and width, and both with height
    /// or both zero high. <see cref="AssertEachLineOnce"/> compares the heights.</summary>
    private static bool SameLine(Rect one, Rect other) =>
        Math.Abs(one.X - other.X) <= Tolerance && Math.Abs(one.Y - other.Y) <= Tolerance
        && Math.Abs(one.Width - other.Width) <= Tolerance && (one.Height > 0) == (other.Height > 0);

    private static bool Near(Rect one, Rect other) =>
        SameLine(one, other) && Math.Abs(one.Height - other.Height) <= Tolerance;

    /// <summary>The height in DIP of the table cell that holds <c>long first column words</c>,
    /// from the top of its first character to the bottom of its last, for a fact's output;
    /// NaN where the note holds no such cell.</summary>
    private static double CellHeight(ReadingSurface surface)
    {
        System.Windows.Documents.TableCell? cell = surface.Document.Blocks.OfType<System.Windows.Documents.Table>()
            .SelectMany(table => table.RowGroups).SelectMany(group => group.Rows).SelectMany(row => row.Cells)
            .FirstOrDefault(each => new TextRange(each.ContentStart, each.ContentEnd).Text.Contains("long first column words", StringComparison.Ordinal));
        return cell is null
            ? double.NaN
            : cell.ContentEnd.GetCharacterRect(LogicalDirection.Backward).Bottom - cell.ContentStart.GetCharacterRect(LogicalDirection.Forward).Top;
    }

    private static bool SameAsWpf(HeadingStyleTextRange range, out string? why)
    {
        double[] wpfs = range.Inner.GetBoundingRectangles();
        double[] served = range.GetBoundingRectangles();
        why = null;
        if (wpfs.Length != served.Length)
        {
            why = $"WPF answers {wpfs.Length / 4} rectangles, the decorator {served.Length / 4}";
            return false;
        }

        for (int index = 0; index < wpfs.Length; index++)
        {
            if (Math.Abs(wpfs[index] - served[index]) > Tolerance)
            {
                why = $"value {index} is {served[index]:F1}, WPF's is {wpfs[index]:F1}";
                return false;
            }
        }

        return true;
    }

    /// <summary>#2071: a range over a whole note that holds a table, where WPF's own walk follows
    /// one column. The decorator's answer is, in document order and nothing else, WPF's own
    /// answer for each paragraph outside a table and each table cell, each asked by itself
    /// through WPF's public API (<see cref="Shares"/>, each found by its text from the end of the
    /// share before it): the same count, and each rectangle at
    /// WPF's left, top, width and height. The one allowance is the first rectangle of each
    /// share, which may be taller, never shorter: WPF answers a line shorter for a range that
    /// starts on its first character than for one that starts before it (measured on #2139), and
    /// the decorator asks the text before a table in one walk.</summary>
    private static bool SameAsWpfsShares(HeadingStyleTextRange range, ITextProvider wpfs, FlowDocument document, out string? why)
    {
        var expected = new List<(Rect Line, bool First)>();
        ITextRangeProvider after = wpfs.DocumentRange;
        foreach ((TextPointer from, TextPointer to) in Shares(document.Blocks))
        {
            // WPF's own range over the share, through its public API only: its text found from
            // the end of the share before it, so the next occurrence is the share itself.
            string text = new TextRange(from, to).Text;
            ITextRangeProvider found = after.FindText(text, false, false)
                ?? throw new InvalidOperationException($"premise: WPF found no '{Shown(text)}' after the share before it");
            expected.AddRange(Quads(found.GetBoundingRectangles()).Select((line, index) => (line, index == 0)));
            after = wpfs.DocumentRange;
            after.MoveEndpointByRange(TextPatternRangeEndpoint.Start, found, TextPatternRangeEndpoint.End);
        }

        List<Rect> served = Quads(range.GetBoundingRectangles());
        string[] wrong = expected
            .Select((line, index) => index >= served.Count ? $"{line.Line} not answered"
                : !SameLine(served[index], line.Line) || (line.First ? served[index].Height < line.Line.Height - 0.5 : Math.Abs(served[index].Height - line.Line.Height) > 0.5)
                    ? $"{line.Line} answered as {served[index]}"
                    : null)
            .OfType<string>()
            .ToArray();
        why = wrong.Length == 0 && served.Count == expected.Count
            ? null
            : $"{served.Count} rectangles for WPF's {expected.Count} by share: {string.Join("; ", wrong.Take(6))}; it answers {string.Join("; ", served.Take(12))}";
        return why is null;
    }

    /// <summary>What the decorator asks WPF about, share by share, for a range over the whole
    /// note: each paragraph outside a table and each table cell, in document order, from its first
    /// insertion position to its last. Empty ones are left out.</summary>
    private static IEnumerable<(TextPointer From, TextPointer To)> Shares(IEnumerable<Block> blocks)
    {
        foreach (Block block in blocks)
        {
            IEnumerable<(TextPointer From, TextPointer To)> inner = block switch
            {
                System.Windows.Documents.Table table => table.RowGroups.SelectMany(group => group.Rows).SelectMany(row => row.Cells)
                    .Select(cell => (cell.ContentStart.GetInsertionPosition(LogicalDirection.Forward), cell.ContentEnd.GetInsertionPosition(LogicalDirection.Backward))),
                Section section => Shares(section.Blocks),
                System.Windows.Documents.List list => Shares(list.ListItems.SelectMany(item => item.Blocks)),
                _ => [(block.ContentStart.GetInsertionPosition(LogicalDirection.Forward), block.ContentEnd.GetInsertionPosition(LogicalDirection.Backward))],
            };
            foreach ((TextPointer from, TextPointer to) in inner)
            {
                if (from.CompareTo(to) < 0)
                {
                    yield return (from, to);
                }
            }
        }
    }

    /// <summary>The reading surface's scroll viewport in screen pixels, the space WPF's rectangles
    /// are in.</summary>
    private static Rect ViewOnScreen(ReadingSurface surface)
    {
        var viewport = ShownShell.Descendants(surface).OfType<System.Windows.Controls.ScrollContentPresenter>().First();
        Point topLeft = viewport.PointToScreen(new Point(0, 0));
        Point bottomRight = viewport.PointToScreen(new Point(viewport.ActualWidth, viewport.ActualHeight));
        return new Rect(topLeft, bottomRight);
    }

    /// <summary>The (x, y, width, height) quads of <paramref name="rectangles"/> that meet
    /// <paramref name="view"/>: that reach strictly between its top and bottom edges. A line that
    /// only touches its top or bottom edge, which WPF answers zero high on that edge, does not
    /// meet it (#2139).</summary>
    private static double[] Meeting(double[] rectangles, Rect view)
    {
        var kept = new List<double>();
        for (int index = 0; index + 3 < rectangles.Length; index += 4)
        {
            var line = new Rect(rectangles[index], rectangles[index + 1], rectangles[index + 2], rectangles[index + 3]);
            if (line.IntersectsWith(view) && line.Bottom > view.Top && line.Top < view.Bottom)
            {
                kept.AddRange(rectangles.AsSpan(index, 4).ToArray());
            }
        }

        return kept.ToArray();
    }

    /// <summary>WB-11's 2,000-item note: a range over the whole note answers its rectangles
    /// without WPF walking every line of it (1.7 to 2.6 s in process on <c>main</c>, 5 s with
    /// this fact's first measurement), however the range was made: the selection, a clone of it
    /// (clients clone constantly), the document range, and ranges grown from a found text, a
    /// found attribute and a point.</summary>
    [Fact]
    public void ARangeOverALongNoteAnswersItsRectanglesQuickly() => RunSta(() =>
    {
        using var host = new ShownShell(("big-list.md", ListNote(1996)));
        (ReadingSurface surface, ITextProvider provider) = OpenReading(host, "big-list.md", "Closing paragraph.");
        surface.Selection.Select(surface.Document.ContentStart, surface.Document.ContentEnd);
        host.Settle();
        ITextRangeProvider all = provider.GetSelection()[0];
        Assert.Contains("item 1996", all.GetText(-1), StringComparison.Ordinal);
        ITextRangeProvider document = provider.DocumentRange;
        Rect view = ViewOnScreen(surface);

        var ranges = new List<(string Name, ITextRangeProvider Range)>
        {
            ("the select-all selection", all),
            ("a clone of the selection", all.Clone()),
            ("the document range", document),
            ("a found text grown to the note's end", ToTheEnd(document.FindText("Intro line.", false, false), document)),
            ("a found heading grown to the note's end", ToTheEnd(document.FindAttribute(HeadingStyleTextProvider.StyleIdAttribute, HeadingStyleTextProvider.StyleIdHeading1, false), document)),
            ("a found upright run grown to the note's end", ToTheEnd(document.FindAttribute(TextPattern.IsItalicAttribute.Id, false, false), document)),
            ("a point's range grown to the note's end", ToTheEnd(provider.RangeFromPoint(new Point(view.Left + 40, view.Top + 40)), document)),
        };
        var slow = new List<string>();
        foreach ((string name, ITextRangeProvider range) in ranges)
        {
            var clock = Stopwatch.StartNew();
            double[] rectangles = range.GetBoundingRectangles();
            clock.Stop();
            if (rectangles.Length == 0 || clock.ElapsedMilliseconds >= 500)
            {
                slow.Add($"{name}: {rectangles.Length / 4} rectangles in {clock.ElapsedMilliseconds} ms");
            }
        }

        Assert.True(slow.Count == 0, "On a 2,000-item note: " + string.Join("; ", slow));
    });

    private static ITextRangeProvider ToTheEnd(ITextRangeProvider? range, ITextRangeProvider document)
    {
        Assert.NotNull(range);
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, document, TextPatternRangeEndpoint.End);
        return range;
    }

    /// <summary>The text range types the app itself defines are the three that a fact holds to
    /// array answers: this one's; the editor's, whose children arrays
    /// <c>EditorSemanticTextRangeTests</c> pins (its rectangles are AvalonEdit's and have no fact:
    /// that test's windowless host has no layout, and AvalonEdit throws there); and the text
    /// fields' decorator over WPF's own adaptor (#2067), which
    /// <c>TextFieldTextPatternTests</c> pins. A fourth fails here until it joins a fact.</summary>
    [Fact]
    public void TheAppsOwnTextRangeTypesAreCoveredByAnArrayFact()
    {
        string[] types = typeof(ReadingSurface).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ITextRangeProvider).IsAssignableFrom(type))
            .Select(type => type.FullName!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[] { typeof(EditorSemanticTextRange).FullName!, typeof(HeadingStyleTextRange).FullName!, typeof(TextFieldTextRange).FullName! }.OrderBy(name => name, StringComparer.Ordinal),
            types);
    }

    private static IEnumerable<MethodInfo> ArrayMembers(Type contract) =>
        contract.GetMethods().Where(member => member.ReturnType.IsArray && member.GetParameters().Length == 0);

    private static void AssertSameRectangles(double[] expected, double[] actual, string what)
    {
        Assert.True(expected.Length == actual.Length, $"{what}: WPF answers {expected.Length / 4} rectangles, the decorator {actual.Length / 4}");
        for (int index = 0; index < expected.Length; index++)
        {
            Assert.True(
                Math.Abs(expected[index] - actual[index]) <= Tolerance,
                $"{what}: value {index} is {actual[index]}, WPF's is {expected[index]}");
        }
    }

    private static ITextRangeProvider FirstParagraph(ITextProvider provider)
    {
        ITextRangeProvider range = provider.DocumentRange;
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        range.ExpandToEnclosingUnit(TextUnit.Paragraph);
        return range;
    }

    private static ITextRangeProvider LastParagraph(ITextProvider provider, string text)
    {
        ITextRangeProvider range = provider.DocumentRange;
        range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Paragraph, -1);
        Assert.True(
            range.GetText(-1).StartsWith(text, StringComparison.Ordinal),
            $"premise: the last paragraph reads '{Shown(range.GetText(40))}'");
        return range;
    }

    private static string? Name(IRawElementProviderSimple? child) =>
        child?.GetPropertyValue(AutomationElementIdentifiers.NameProperty.Id) as string;

    private static string LongNote(int paragraphs)
    {
        var note = new System.Text.StringBuilder("# Long\n\n");
        for (int index = 1; index <= paragraphs; index++)
        {
            note.Append("Paragraph ").Append(index).Append(".\n\n");
        }

        return note.ToString();
    }

    /// <summary>WB-11's <c>big-list.md</c> shape.</summary>
    private static string ListNote(int items)
    {
        var note = new System.Text.StringBuilder("# Big list\n\nIntro line.\n\n");
        for (int index = 1; index <= items; index++)
        {
            note.Append("- item ").Append(index).Append('\n');
        }

        note.Append("\n## After the list\n\nClosing paragraph.\n");
        return note.ToString();
    }

    private static IEnumerable<Hyperlink> Hyperlinks(FlowDocument document)
    {
        for (TextPointer? at = document.ContentStart; at is not null; at = at.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (at.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart
                && at.GetAdjacentElement(LogicalDirection.Forward) is Hyperlink link)
            {
                yield return link;
            }
        }
    }

    /// <summary>The note opened in the shown shell and switched to reading mode, with the keys on
    /// the reading surface (as <c>ReadingLineUnitTests</c> opens it).</summary>
    private static (ReadingSurface Surface, ITextProvider Provider) OpenReading(ShownShell host, string path, string lastText)
    {
        host.Workspace.OpenPath(path);
        host.Settle();
        host.Workspace.ToggleReadingModeCommand.Execute(null);
        ReadingSurface? surface = null;
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () =>
                {
                    host.Settle();
                    surface = ShownShell.Descendants(host.Shell).OfType<ReadingSurface>().FirstOrDefault(s => s.IsVisible);
                    return surface is not null
                        && new TextRange(surface.Document.ContentStart, surface.Document.ContentEnd).Text.Contains(lastText, StringComparison.Ordinal);
                },
                TimeSpan.FromSeconds(60)),
            "the reading view never showed the note");
        Assert.True(surface!.Focus(), "premise: the reading view refused the keys");
        host.Settle();
        var provider = Assert.IsAssignableFrom<ITextProvider>(
            UIElementAutomationPeer.CreatePeerForElement(surface).GetPattern(PatternInterface.Text));
        return (surface, provider);
    }

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "STA test body timed out.");
}
