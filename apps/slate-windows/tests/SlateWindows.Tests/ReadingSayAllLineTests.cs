// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation.Text;
using System.Windows.Documents;
using System.Windows.Interop;
using SlateWindows.Reading;

namespace SlateWindows.Tests;

/// <summary>
/// 46-92: NVDA's say all reads the reading view a line at a time. It takes the caret's range,
/// moves its End by one Line, speaks the text, and goes on from that End; as speech reaches each
/// read it puts the caret at the read's start by Select on a copy of the read made empty at its
/// start. WPF's Line move stops the End at a line's own end (before a paragraph's break, a code
/// block's newline or a LineBreak, at a rule's end, or at a soft wrap leaning back), so each read
/// after the first starts at the end of the line before the one it speaks: a reader who stopped
/// say all while "Block 100." was spoken had the caret at the end of "Block 98." (Notepad,
/// stopped at the same place, had it at the start of "Block 99."). These facts make say all's
/// calls through the surface's Text pattern, as the desktop replay made them, and select each
/// read's empty copy: the caret stands on the line that read speaks, across a heading, bulleted
/// and numbered lists, paragraphs, a table, a wrapped paragraph, links at a line's end, a code
/// block's lines and its blank first line, an embed's lines (LineBreaks) and a rule; where a long
/// note's next chunk arrives below a read before speech reaches it; and where a diagram, drawn or
/// failed, finishes in place of its pending source before speech reaches a read of its first line
/// or of the paragraph after it. They guard that say all's reads are WPF's own, a bulleted item's
/// bullet included; that the first read's copy, a range that holds text, any range that is no say
/// all read, a read whose End a client moves before its Start, a read kept while the note is
/// projected again and a read of a diagram's source that the diagram, drawn or failed, replaced
/// in place select as WPF selects them; that a Line move from the last line goes nowhere and
/// leaves the range as it was, where WPF counted it, from a code line's start too, in one Run or
/// in a highlighted block's Runs; and that the caret's neighbours, the caret at the document's
/// end and a range that holds text read as before.
/// </summary>
public sealed class ReadingSayAllLineTests
{
    private const string Note =
        "Opening line.\n\n"
        + "## Heading here\n\n"
        + "- item 1\n- item 2\n- item 3\n\n"
        + "Block 97.\n\nBlock 98.\n\nBlock 99.\n\nBlock 100.\n\nBlock 101.\n\n"
        + "Closing line.\n";

    /// <summary>The note's lines in order, as a caret's Line reads them.</summary>
    private static readonly string[] Lines =
    [
        "Opening line.", "Heading here", "item 1", "item 2", "item 3",
        "Block 97.", "Block 98.", "Block 99.", "Block 100.", "Block 101.", "Closing line.",
    ];

    private const string TableNote =
        "Before table.\n\n| Left | Right |\n| --- | --- |\n| one | two |\n|  | four |\n\nAfter table.\n";

    /// <summary>The table note's text in order: a paragraph, the cells, a paragraph.</summary>
    private static readonly string[] Cells = ["Before table.", "Left", "Right", "one", "two", "four", "After table."];

    private const string ListNote =
        "## Heading here\n\n- item 1\n- item 2\n- item 3\n\n1. First\n2. Second\n\nClosing line.\n";

    /// <summary>The list note's lines, as a caret's Line reads them.</summary>
    private static readonly string[] ListLines =
        ["Heading here", "item 1", "item 2", "item 3", "1. First", "2. Second", "Closing line."];

    private const string LinkNote =
        "Before.\n\n- [[Other]]\n- plain item\n\nA line that ends in a [link](https://example.org)\n\n"
        + "```\nalpha\nbeta\ngamma\n```\n\nClosing line.\n";

    /// <summary>The link note's lines in order, by words each holds: the code block's caption
    /// line ends in its "Copy code" link, and its three lines are one paragraph.</summary>
    private static readonly string[] LinkLines =
        ["Before.", "Other", "plain item", "ends in a link", "Copy code", "alpha", "beta", "gamma", "Closing line."];

    /// <summary>The link note's paragraphs that hold text, by their ends.</summary>
    private static readonly string[] LinkParagraphs =
        ["Before.", "Other", "plain item", "ends in a link", "Copy code", "gamma", "Closing line."];

    /// <summary>A bulleted item that is a link and one with a bold word inside.</summary>
    private const string InlineNote = "Before.\n\n- [[Other]]\n- a **bold** word\n\nAfter.\n";

    /// <summary>The inline note's paragraphs that hold text, by their ends.</summary>
    private static readonly string[] InlineParagraphs = ["Before.", "Other", "a bold word", "After."];

    private const string LinkItem = "link item";
    private const string BoldItem = "bold item";
    private const string ListsCase = "bulleted and numbered lists";

    /// <summary>A code block whose first line is blank. The reading view builds a fence as a
    /// caption paragraph that ends in its "Copy code" link, then a paragraph that holds the
    /// code's lines, "\nalpha\nbeta", as one Run.</summary>
    private const string BlankFirstLineNote = "Before code.\n\n```\n\nalpha\nbeta\n```\n\nClosing line.\n";

    /// <summary>The blank-first-line note's paragraphs that hold text, by their ends.</summary>
    private static readonly string[] BlankFirstLineParagraphs = ["Before code.", "Copy code", "beta", "Closing line."];

    /// <summary>The blank-first-line note's lines that hold text, by words each holds.</summary>
    private static readonly string[] BlankFirstLineLines = ["Before code.", "Copy code", "alpha", "beta", "Closing line."];

    /// <summary>A note that ends in a code block of two lines, "alpha" and "beta".</summary>
    private const string LastCodeLineNote = "Before code.\n\n```\nalpha\nbeta\n```\n";

    /// <summary>A note that ends in a code block of three lines, "alpha", "beta" and "gamma".</summary>
    private const string CodeLineBeforeTheLastNote = "Before code.\n\n```\nalpha\nbeta\ngamma\n```\n";

    private const string LineFeed = "LF";
    private const string CarriageReturnLineFeed = "CRLF";

    /// <summary>A code block's lines split into Runs as a highlighted block's token paragraph
    /// splits them: a Run for each line with its break, or a Run for each token and one for each
    /// break between them.</summary>
    private const string RunPerLine = "a Run per line";
    private const string RunPerToken = "a Run per token";

    /// <summary>The three-line code note's code, as its code block's Run starts.</summary>
    private const string ThreeCodeLines = "alpha\nbeta\ngamma";

    private const string RuleNote = "Before rule.\n\n---\n\nAfter rule.\n";

    /// <summary>The rule note's paragraphs, by their ends.</summary>
    private static readonly string[] RuleParagraphs = ["Before rule.", "After rule."];

    private const string EmbedNote = "Before embed.\n\n![[Other]]\n";

    private const string EmbeddedLines = "Alpha line\nBeta line\nGamma line\nDelta line\n";

    /// <summary>The embed note's paragraphs that hold text, by their ends: the embed card's
    /// header ends in its "Jump to source" link, and the embedded note's four lines are one
    /// paragraph, split by LineBreaks.</summary>
    private static readonly string[] EmbedParagraphs = ["Before embed.", "Jump to source", "Delta line"];

    /// <summary>The embed note's lines, by words each holds.</summary>
    private static readonly string[] EmbedLines =
        ["Before embed.", "Jump to source", "Alpha line", "Beta line", "Gamma line", "Delta line"];

    private const string ParagraphEnd = "First line.\n\nClosing line.\n";

    private const string ListEnd = "First line.\n\n- item one\n- last item\n";

    private const string EmptyEnd = "First line.\n\n- last item\n- \n";

    private const string EmptyLastLine = "empty last line";

    /// <summary>An empty bulleted item's paragraph as <see cref="Text"/> reads it: WPF's plain
    /// text writes a list item's marker, "\u2022\t", at its start, and the trim leaves the bullet.
    /// The caret's Line holds no marker: WPF's line starts inside the item's paragraph.</summary>
    private const string EmptyItem = "\u2022";

    private static readonly string Words = string.Join(' ', Enumerable.Range(1, 40).Select(index => $"w{index:00}a"));

    private static readonly string WrapNote = $"Before wrap.\n\n{Words}\n\nAfter wrap.\n";

    /// <summary>The wrap note's paragraphs that hold text, by their ends.</summary>
    private static readonly string[] WrapParagraphs = ["Before wrap.", "w40a", "After wrap."];

    private const string PlainCase = "paragraphs, a heading and a list";
    private const string TableCase = "a table";
    private const string LinksCase = "links at a line's end and a code block";
    private const string BlankLineCase = "a code block's blank first line";
    private const string RuleCase = "a rule";
    private const string EmbedCase = "an embed's lines";
    private const string WrapCase = "a wrapped paragraph";
    private const string InlineCase = "a link item and a bold item";

    private const string FoundRange = "found range";
    private const string UiaSelect = "UIA Select";
    private const string AtContentStart = "CaretPosition at ContentStart";
    private const string AtInsertionPosition = "CaretPosition at the first insertion position";

    /// <summary>Three paragraphs, for a read whose End a client moves before its Start.</summary>
    private const string ThreeParagraphs = "Alpha.\n\nBeta.\n\nGamma.\n";

    private static readonly string[] ThreeParagraphLines = ["Alpha.", "Beta.", "Gamma."];

    /// <summary>A diagram's fence between two paragraphs. The reading view shows the fence as its
    /// source, below a line that names the diagram as rendering, until the diagram's stage lands
    /// and replaces the source in place: a flowchart, which is drawn, and an unknown dialect,
    /// which fails.</summary>
    private const string DrawnDiagramNote =
        "Before the diagram.\n\n```mermaid\nflowchart LR\nA --> B\nB --> C\n```\n\nAfter the diagram.\n";

    private const string FailedDiagramNote =
        "Before the diagram.\n\n```mermaid\nweirdDiagram\nstuff\n```\n\nAfter the diagram.\n";

    private const string Drawn = "drawn";
    private const string Failed = "failed";

    /// <summary>Three build chunks of paragraphs, "Paragraph 1." on: the reading view shows the
    /// first chunk and appends each later one below it.</summary>
    private const int LongNoteParagraphs = (2 * ReadingContentViewModel.BuildChunkBlocks) + 50;

    private static readonly string LongNote =
        string.Join("\n\n", Enumerable.Range(1, LongNoteParagraphs).Select(index => $"Paragraph {index}."));

    private const string FirstReadsCopy = "say all's first read, made empty at its start";
    private const string EmptyAtALinesEnd = "an empty range at a line's end that is no say all read";
    private const string WholeRead = "a say all read that holds text";

    /// <summary>The replay's third step, from the caret put on "Block 98." by UI Automation: the
    /// caret's range made empty, its End moved by one Line; then collapsed to its End, its End
    /// moved by one Line again; a copy of that second read made empty at its start and selected,
    /// as say all puts the caret on the line it reached. The second read starts at the end of
    /// "Block 98." and speaks "Block 99."; the caret reads "Block 99.", its Line and its
    /// Paragraph.</summary>
    [Fact]
    public void TheCaretSayAllLeavesReadsTheLineItReached() => RunSta(() =>
    {
        using var host = new ShownShell(("SayAll.md", Note));
        ITextProvider provider = OpenReading(host);
        ITextRangeProvider caret = CaretAt(host, provider, "Block 98.");
        ITextRangeProvider reached = Replay(caret).Second;
        reached.MoveEndpointByRange(TextPatternRangeEndpoint.End, reached, TextPatternRangeEndpoint.Start);
        reached.Select();
        host.Settle();
        ITextRangeProvider now = provider.GetSelection()[0];
        string line = Read(now, TextUnit.Line);
        string paragraph = Read(now, TextUnit.Paragraph);

        Assert.True(
            line == "Block 99." && paragraph == "Block 99.",
            $"Say all's caret on the line it reached read Line \"{Shown(line)}\", Paragraph \"{Shown(paragraph)}\"; expected \"Block 99.\" for both");
    });

    /// <summary>Say all from the document's start to its end, by its calls: the caret each read
    /// leaves stands on the line that read speaks, after a paragraph, a heading, each list item,
    /// and on the document's last line.</summary>
    [Fact]
    public void SayAllPutsTheCaretOnEachLineItSpeaks() => RunSta(() =>
    {
        using var host = new ShownShell(("SayAll.md", Note));
        ITextProvider provider = OpenReading(host);
        SayAllPutsTheCaretOnTheLinesItSpeaks(host, provider, Lines);
    });

    /// <summary>Say all through a table, by its calls: from the paragraph before it, over a
    /// header row, a row, and a row with an empty first cell, to the paragraph after it; the
    /// caret each read leaves stands on the first cell that read speaks.</summary>
    [Fact]
    public void SayAllPutsTheCaretOnEachTableCellItSpeaks() => RunSta(() =>
    {
        using var host = new ShownShell(("Table.md", TableNote));
        ITextProvider provider = OpenReading(host, "Table.md", Cells, out _);
        SayAllPutsTheCaretOnTheLinesItSpeaks(host, provider, Cells);
    });

    /// <summary>Say all over a heading, a bulleted list and a numbered list: the caret each read
    /// leaves stands on the item that read speaks, where its Line reads the item without its
    /// marker, as Down arrow reads it.</summary>
    [Fact]
    public void SayAllPutsTheCaretOnEachListItemItSpeaks() => RunSta(() =>
    {
        using var host = new ShownShell(("Lists.md", ListNote));
        ITextProvider provider = OpenReading(host, "Lists.md", ListLines, out _);
        SayAllPutsTheCaretOnTheLinesItSpeaks(host, provider, ListLines);
    });

    /// <summary>Say all over a list item that is a link, a line that ends in a link, a code
    /// block's caption (which ends in its "Copy code" link) and the code block's lines: the caret
    /// each read leaves stands on the line that read speaks.</summary>
    [Fact]
    public void SayAllPutsTheCaretOnTheLineAfterALinkOrANewline() => RunSta(() =>
    {
        using var host = new ShownShell(("Links.md", LinkNote));
        ITextProvider provider = OpenReading(host, "Links.md", LinkParagraphs, out _);
        SayAllPutsTheCaretOnTheLinesItSpeaks(host, provider, LinkLines);
    });

    /// <summary>Say all over a code block whose first line is blank, built as the reading view
    /// builds a fence (its caption, then the code's lines in one Run that starts its paragraph).
    /// WPF's End moved from the blank line runs on to "alpha"'s end, so the read that starts on
    /// the blank line speaks "alpha": the caret it leaves stands on "alpha", not on the blank
    /// line, and the next read's on "beta".</summary>
    [Fact]
    public void SayAllPutsTheCaretOnTheCodeLineAfterABlankFirstLine() => RunSta(() =>
    {
        using var host = new ShownShell(("Code.md", BlankFirstLineNote));
        ITextProvider provider = OpenReading(host, "Code.md", BlankFirstLineParagraphs, out ReadingSurface surface);
        Paragraph code = Assert.Single(Paragraphs(surface.Document), p => Text(p).EndsWith("beta", StringComparison.Ordinal));
        Assert.True(
            code.Inlines.Count == 1 && code.Inlines.FirstInline is Run { Text: ['\n', ..] },
            $"premise: the code block isn't one Run that starts with its blank line ({code.Inlines.Count} inlines)");
        SayAllPutsTheCaretOnTheLinesItSpeaks(host, provider, BlankFirstLineLines);
    });

    /// <summary>Say all over a paragraph, a rule ("---", the reading view's only
    /// BlockUIContainer) and a paragraph: the caret the rule's read leaves stands in the rule,
    /// and the caret each paragraph's read leaves stands on that paragraph. WPF's End from the
    /// paragraph before the rule stops after the rule's element, so the read after the rule
    /// starts in the rule.</summary>
    [Fact]
    public void SayAllPutsTheCaretInTheRuleAndOnTheLineAfterIt() => RunSta(() =>
    {
        using var host = new ShownShell(("Rule.md", RuleNote));
        ITextProvider provider = OpenReading(host, "Rule.md", RuleParagraphs, out ReadingSurface surface);
        Assert.True(
            surface.Document.Blocks.OfType<BlockUIContainer>().Count() == 1,
            "premise: the rule isn't a BlockUIContainer between the two paragraphs");
        List<(string Text, ITextRangeProvider Start)> chunks = SayAll(CaretAt(host, provider, "Before rule."));
        var readings = new List<string>();
        bool wrong = false;
        int ruleReads = 0;
        foreach ((string text, ITextRangeProvider start) in chunks)
        {
            if (text.Length == 0)
            {
                continue;
            }

            string? spoken = LinesIn(text, RuleParagraphs).FirstOrDefault();
            start.Select();
            host.Settle();
            TextPointer caret = surface.Selection.Start;
            string line = Read(provider.GetSelection()[0], TextUnit.Line);
            bool right = spoken is null
                ? caret.Parent is BlockUIContainer
                : caret.Paragraph is { } paragraph && Text(paragraph) == spoken && line == spoken;
            ruleReads += spoken is null ? 1 : 0;
            wrong |= !right;
            readings.Add($"{(right ? "ok" : "WRONG")} \"{Shown(text)}\": the caret at its start reads \"{Shown(line)}\" (in {(caret.Parent is BlockUIContainer ? "the rule" : caret.Paragraph is { } at ? $"\"{Text(at)}\"" : caret.Parent?.GetType().Name)}); expected {(spoken is null ? "the rule" : $"\"{spoken}\"")}");
        }

        Assert.True(ruleReads > 0, "premise: no read held the rule alone:\n" + string.Join('\n', readings));
        Assert.False(wrong, string.Join('\n', readings));
    });

    /// <summary>Say all over an embed whose note's lines are LineBreaks inside one paragraph: the
    /// caret each read leaves stands on the line that read speaks.</summary>
    [Fact]
    public void SayAllPutsTheCaretOnEachOfAnEmbedsLines() => RunSta(() =>
    {
        using var host = new ShownShell(("Embed.md", EmbedNote), ("Other.md", EmbeddedLines));
        ITextProvider provider = OpenReading(host, "Embed.md", EmbedParagraphs, out ReadingSurface surface);
        Assert.True(
            Paragraphs(surface.Document).Any(paragraph => paragraph.Inlines.OfType<LineBreak>().Count() == 3),
            "premise: the embed's four lines aren't one paragraph with three LineBreaks");
        SayAllPutsTheCaretOnTheLinesItSpeaks(host, provider, EmbedLines);
    });

    /// <summary>Say all stopped while a wrapped paragraph's third visual line is spoken: the
    /// caret it put at that read's start reads the third line, not the second. The read starts
    /// at the wrap, leaning back onto the second line.</summary>
    [Fact]
    public void TheCaretSayAllLeavesOnAWrappedParagraphsThirdLineReadsIt() => RunSta(() =>
    {
        using var host = new ShownShell(("Wrap.md", WrapNote));
        host.Shell.ContentPaneBorder.Width = 320;
        ITextProvider provider = OpenReading(host, "Wrap.md", WrapParagraphs, out ReadingSurface surface);
        List<string> lines = VisualLines(surface);
        List<(string Text, ITextRangeProvider Start)> chunks = SayAll(CaretAt(host, provider, "w01a"));
        chunks[2].Start.Select();
        host.Settle();
        string line = Read(provider.GetSelection()[0], TextUnit.Line);

        Assert.True(
            line == lines[2].Trim(),
            $"Stopped on the third line (read \"{Shown(chunks[2].Text)}\"), the caret read \"{Shown(line)}\"; the third line is \"{Shown(lines[2].Trim())}\"");
    });

    /// <summary>Say all's reads through the surface are WPF's own, text for text: the same walk
    /// made on WPF's adaptor under the surface's range gives the same reads, over each note.
    /// Green before and after 46-92.</summary>
    [Theory]
    [InlineData(PlainCase)]
    [InlineData(ListsCase)]
    [InlineData(TableCase)]
    [InlineData(LinksCase)]
    [InlineData(BlankLineCase)]
    [InlineData(RuleCase)]
    [InlineData(EmbedCase)]
    [InlineData(WrapCase)]
    [InlineData(InlineCase)]
    public void SayAllReadsAsWpfDoes(string note) => RunSta(() =>
    {
        (string name, string text, string[] paragraphs, string first) = NoteFor(note);
        using ShownShell host = note == EmbedCase
            ? new ShownShell((name, text), ("Other.md", EmbeddedLines))
            : new ShownShell((name, text));
        if (note == WrapCase)
        {
            host.Shell.ContentPaneBorder.Width = 320;
        }

        ITextProvider provider = OpenReading(host, name, paragraphs, out _);
        ITextRangeProvider caret = CaretAt(host, provider, first);
        List<string> ours = SayAll(caret).Select(chunk => chunk.Text).ToList();
        List<string> wpfs = SayAll(Assert.IsType<HeadingStyleTextRange>(caret).Inner).Select(chunk => chunk.Text).ToList();

        Assert.True(
            ours.SequenceEqual(wpfs),
            $"Over {note}, say all read:\n" + string.Join('\n', ours.Select(read => $"\"{Shown(read)}\""))
            + "\nWPF's adaptor read:\n" + string.Join('\n', wpfs.Select(read => $"\"{Shown(read)}\"")));
    });

    /// <summary>Say all's read of each bulleted item holds its bullet ("•" and a tab) before the
    /// item's text, as WPF's read gives it: over the bulleted and numbered lists, a bulleted item
    /// that is a link ("- [[Other]]") and one with a bold word inside. A numbered item's read
    /// holds its number. Green before and after 46-92.</summary>
    [Theory]
    [InlineData(ListsCase)]
    [InlineData(LinkItem)]
    [InlineData(BoldItem)]
    public void ABulletedItemsSayAllReadHoldsItsBullet(string items) => RunSta(() =>
    {
        bool lists = items == ListsCase;
        using var host = new ShownShell(lists ? ("Lists.md", ListNote) : ("Inline.md", InlineNote));
        ITextProvider provider = lists ? OpenReading(host, "Lists.md", ListLines, out _) : OpenInline(host);
        List<string> reads = SayAll(CaretAt(host, provider, lists ? "Heading here" : "Before."))
            .Select(chunk => chunk.Text)
            .ToList();
        List<string> wrong = WithoutTheirStarts(reads, ItemStarts(items));

        Assert.True(wrong.Count == 0, $"Over the {items}, a read lacked the item's start:\n" + string.Join('\n', wrong));
    });

    /// <summary>Say all's reads gathered by a model of NVDA's walk over a read for speech
    /// (<see cref="AsAModelOfNvdasWalkGathersIt"/>), not by NVDA: over the bulleted and numbered
    /// lists, a bulleted item with a bold word inside, and a bulleted item that is a link. Each
    /// bulleted item's gathered text holds its bullet before its text, and each numbered item's
    /// its number. Each read starts on the line before its item, so the model reads the text
    /// before a link, which holds the link item's bullet. Green before and after 46-92.</summary>
    [Theory]
    [InlineData(ListsCase)]
    [InlineData(BoldItem)]
    [InlineData(LinkItem)]
    public void ABulletedItemsReadGatheredByAModelOfNvdasWalkHoldsItsBullet(string items) => RunSta(() =>
    {
        bool lists = items == ListsCase;
        using var host = new ShownShell(lists ? ("Lists.md", ListNote) : ("Inline.md", InlineNote));
        ITextProvider provider = lists ? OpenReading(host, "Lists.md", ListLines, out _) : OpenInline(host);

        // A read's child has a provider only once the window's automation root is connected: a
        // screen reader's first question connects it, and a machine with none asks here.
        NativeWindow.RequestUiaRoot(new WindowInteropHelper(host.Shell).Handle);
        List<string> gathered = SayAllReads(CaretAt(host, provider, lists ? "Heading here" : "Before."))
            .Select(read => AsAModelOfNvdasWalkGathersIt(provider, read.Read))
            .ToList();
        List<string> wrong = WithoutTheirStarts(gathered, ItemStarts(items));

        Assert.True(wrong.Count == 0, $"Over the {items}, a read gathered by the model lacked the item's start:\n" + string.Join('\n', wrong));
    });

    /// <summary>Say all gives each line once, in order: no line doubled, none left out, and no
    /// two lines in one read. Green before and after 46-92.</summary>
    [Fact]
    public void SayAllSpeaksEachLineOnce() => RunSta(() =>
    {
        using var host = new ShownShell(("SayAll.md", Note));
        ITextProvider provider = OpenReading(host);
        List<(string Text, ITextRangeProvider Start)> chunks = SayAll(CaretAt(host, provider, "Opening line."));
        List<string> spoken = chunks.SelectMany(chunk => LinesIn(chunk.Text)).ToList();
        bool oneEach = chunks.All(chunk => LinesIn(chunk.Text).Count <= 1);

        Assert.True(
            oneEach && spoken.SequenceEqual(Lines),
            "Say all's reads were:\n" + string.Join('\n', chunks.Select(chunk => $"\"{Shown(chunk.Text)}\"")));
    });

    /// <summary>Select puts the caret where WPF's own Select of the same range puts it, for every
    /// range but a later say all read's empty copy: say all's first read made empty at its start
    /// (the caret where say all started, at "Block 98."'s start), an empty range at "Block 98."'s
    /// end that no say all read made, and a say all read that holds text. Green before and after
    /// 46-92.</summary>
    [Theory]
    [InlineData(FirstReadsCopy)]
    [InlineData(EmptyAtALinesEnd)]
    [InlineData(WholeRead)]
    public void EveryOtherSelectIsWpfs(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("SayAll.md", Note));
        ITextProvider provider = OpenReading(host);
        ITextRangeProvider caret = CaretAt(host, provider, "Block 98.");
        ITextRangeProvider range;
        if (route == EmptyAtALinesEnd)
        {
            range = Find(provider, "Block 98.");
            range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        }
        else
        {
            List<(string Text, ITextRangeProvider Start, ITextRangeProvider Read)> reads = SayAllReads(caret);
            range = route == FirstReadsCopy ? reads[0].Start : reads[1].Read;
        }

        Assert.IsType<HeadingStyleTextRange>(range).Inner.Clone().Select();
        host.Settle();
        ITextRangeProvider wpfs = provider.GetSelection()[0];
        range.Select();
        host.Settle();
        ITextRangeProvider ours = provider.GetSelection()[0];

        Assert.True(
            ours.Compare(wpfs) && Read(ours, TextUnit.Line) == Read(wpfs, TextUnit.Line),
            $"Selecting {route} put the caret on \"{Shown(Read(ours, TextUnit.Line))}\" (\"{Shown(ours.GetText(-1))}\"); WPF's Select put it on \"{Shown(Read(wpfs, TextUnit.Line))}\" (\"{Shown(wpfs.GetText(-1))}\")");
    });

    /// <summary>A say all read whose End a client moves before its Start: an empty range at
    /// "Beta."'s end, its End moved forward by one Line (a say all read), made empty at its start
    /// again, then its End moved by range to "Alpha."'s end. WPF moves the Start with it, so both
    /// endpoints stand at "Alpha."'s end and the range holds nothing of the read. Its Select puts
    /// the caret where WPF's own Select of the same range puts it, in "Alpha.". Green before
    /// 46-92, which marks no range.</summary>
    [Fact]
    public void ASayAllReadWhoseEndMovesBeforeItsStartSelectsAsWpfDoes() => RunSta(() =>
    {
        using var host = new ShownShell(("Three.md", ThreeParagraphs));
        ITextProvider provider = OpenReading(host, "Three.md", ThreeParagraphLines, out ReadingSurface surface);
        ITextRangeProvider range = Find(provider, "Beta.");
        range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        int moved = range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        ITextRangeProvider alpha = Find(provider, "Alpha.");
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, alpha, TextPatternRangeEndpoint.End);
        Assert.True(
            moved > 0
                && range.CompareEndpoints(TextPatternRangeEndpoint.Start, alpha, TextPatternRangeEndpoint.End) == 0
                && range.CompareEndpoints(TextPatternRangeEndpoint.End, alpha, TextPatternRangeEndpoint.End) == 0,
            $"premise: the read's End moved {moved} Lines, and its endpoints aren't both at \"Alpha.\"'s end (\"{Shown(range.GetText(-1))}\")");

        Assert.IsType<HeadingStyleTextRange>(range).Inner.Clone().Select();
        host.Settle();
        ITextRangeProvider wpfs = provider.GetSelection()[0];
        string wpfsParagraph = surface.Selection.Start.Paragraph is { } wpfsAt ? Text(wpfsAt) : "(no paragraph)";
        range.Select();
        host.Settle();
        ITextRangeProvider ours = provider.GetSelection()[0];
        string oursParagraph = surface.Selection.Start.Paragraph is { } oursAt ? Text(oursAt) : "(no paragraph)";

        Assert.True(
            ours.Compare(wpfs) && oursParagraph == wpfsParagraph,
            $"The read whose End moved before its Start put the caret in \"{oursParagraph}\"; WPF's Select put it in \"{wpfsParagraph}\"");
    });

    /// <summary>A say all read of a diagram's source, kept while the diagram's stage lands: the
    /// read from the end of the source's first line, its End moved one Line, speaks the second
    /// line. The stage then draws the diagram, or fails it, in place of the source, and the read's
    /// Start goes with the source to the diagram's end. NVDA's copy of the read made empty at its
    /// start puts the caret where WPF's own Select of that copy puts it, in the diagram, not on
    /// the paragraph after it. Green on main's code, which marks no range; red where the mark
    /// outlives the edit (the caret on "After the diagram.").</summary>
    [Theory]
    [InlineData(Drawn)]
    [InlineData(Failed)]
    public void ASayAllReadKeptWhileItsDiagramFinishesSelectsAsWpfDoes(string outcome) => RunStaForDiagrams(() =>
    {
        bool drawn = outcome == Drawn;
        using var harness = ReadingDiagramTests.StageHarness.Open(
            $"say-all-diagram-{outcome}", drawn ? DrawnDiagramNote : FailedDiagramNote, hosted: true);
        ReadingSurface surface = harness.Surface;
        ITextProvider provider = TextPatternOf(surface);
        ITextRangeProvider reader = Find(provider, drawn ? "flowchart LR" : "weirdDiagram");
        reader.MoveEndpointByRange(TextPatternRangeEndpoint.Start, reader, TextPatternRangeEndpoint.End);
        int moved = reader.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        string read = reader.GetText(-1);
        string secondLine = drawn ? "A --> B" : "stuff";
        Assert.True(
            moved > 0 && read.Contains(secondLine, StringComparison.Ordinal) && harness.Model.DiagramsPendingForTests,
            $"premise: the read from the source's first line moved {moved} Lines and holds \"{Shown(read)}\", where \"{secondLine}\" was expected, or the diagram was not pending");
        ITextRangeProvider bookmark = reader.Clone();

        harness.Land();

        Assert.True(
            ReadingSemantics.PendingDiagramKeyOf(harness.DiagramParagraph()) is null
                && (harness.Placeholder().Content is not null) == drawn,
            $"premise: the diagram did not finish {outcome} in place");
        ITextRangeProvider copy = bookmark.Clone();
        copy.MoveEndpointByRange(TextPatternRangeEndpoint.End, copy, TextPatternRangeEndpoint.Start);
        Assert.IsType<HeadingStyleTextRange>(copy).Inner.Clone().Select();
        PumpedDispatcher.Drain();
        ITextRangeProvider wpfs = provider.GetSelection()[0];
        string wpfsParagraph = surface.Selection.Start.Paragraph is { } wpfsAt ? Text(wpfsAt) : "(no paragraph)";
        copy.Select();
        PumpedDispatcher.Drain();
        ITextRangeProvider ours = provider.GetSelection()[0];
        string oursParagraph = surface.Selection.Start.Paragraph is { } oursAt ? Text(oursAt) : "(no paragraph)";

        Assert.True(
            ours.Compare(wpfs) && oursParagraph == wpfsParagraph,
            $"The read kept while its diagram finished {outcome} put the caret in \"{Shown(oursParagraph)}\"; WPF's Select put it in \"{Shown(wpfsParagraph)}\"");
    });

    /// <summary>A say all read kept while a long note's next chunk arrives below it. The reading
    /// view shows a long note's first chunk and appends each later one below it, so say all can
    /// read while the note still builds. The read from "Paragraph 9."'s end, its End moved one
    /// Line, speaks "Paragraph 10."; it is made once the second chunk is in and kept while the
    /// third arrives. NVDA's copy of it made empty at its start puts the caret on "Paragraph
    /// 10.", the line it speaks. Red on main's code (the caret at "Paragraph 9."'s end), and where
    /// any change of the document clears the mark; green where the mark stands while the read's
    /// own block is unchanged.</summary>
    [Fact]
    public void ASayAllReadKeptWhileALaterChunkArrivesPutsTheCaretOnItsLine() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("say-all-later-chunk", LongNote, hosted: true);
        ReadingSurface surface = harness.Surface;
        ITextProvider provider = TextPatternOf(surface);
        ITextRangeProvider? bookmark = null;
        int moved = 0;
        string read = string.Empty;
        int paragraphsThen = 0;

        // The second chunk is in and the third is not: say all's step from "Paragraph 9."'s end.
        void ReadBeforeTheLastChunk(FlowDocument _)
        {
            if (bookmark is not null)
            {
                return;
            }

            surface.UpdateLayout();
            if (provider.DocumentRange.FindText("Paragraph 9.", false, false) is not { } reader)
            {
                return;
            }

            reader.MoveEndpointByRange(TextPatternRangeEndpoint.Start, reader, TextPatternRangeEndpoint.End);
            moved = reader.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
            read = reader.GetText(-1);
            paragraphsThen = Paragraphs(surface.Document).Count();
            bookmark = reader.Clone();
        }

        harness.Model.BlocksAppended += ReadBeforeTheLastChunk;
        harness.Model.InvalidateForPrefsChange();
        PumpedDispatcher.Drain();
        harness.Model.BlocksAppended -= ReadBeforeTheLastChunk;
        int paragraphsNow = Paragraphs(surface.Document).Count();
        Assert.True(
            bookmark is not null && moved > 0 && read.Contains("Paragraph 10.", StringComparison.Ordinal)
                && paragraphsThen == 2 * ReadingContentViewModel.BuildChunkBlocks && paragraphsNow == LongNoteParagraphs,
            $"premise: no read was made between the second chunk and the third, or it moved {moved} Lines and holds \"{Shown(read)}\" (paragraphs then {paragraphsThen}, now {paragraphsNow})");

        ITextRangeProvider copy = bookmark!.Clone();
        copy.MoveEndpointByRange(TextPatternRangeEndpoint.End, copy, TextPatternRangeEndpoint.Start);
        copy.Select();
        PumpedDispatcher.Drain();
        string line = Read(TextPatternOf(surface).GetSelection()[0], TextUnit.Line);

        Assert.True(
            line == "Paragraph 10.",
            $"The read kept while a later chunk arrived put the caret on \"{Shown(line)}\", not on \"Paragraph 10.\", the line it speaks");
    });

    /// <summary>A say all read of the paragraph after a diagram, kept while the diagram's stage
    /// lands: the read from the end of the pending source's last line, its End moved one Line,
    /// speaks "After the diagram.". The stage then draws the diagram, or fails it, in place of the
    /// source, and the read's Start goes with the source to the diagram's end. NVDA's copy of the
    /// read made empty at its start puts the caret in "After the diagram.", the paragraph it
    /// speaks, which the diagram's change leaves as it was. Red on main's code, and where the mark
    /// goes with any change of the read's own block (the caret stays in the diagram).</summary>
    [Theory]
    [InlineData(Drawn)]
    [InlineData(Failed)]
    public void ASayAllReadOfTheParagraphAfterADiagramPutsTheCaretThereOnceTheDiagramFinishes(string outcome) => RunStaForDiagrams(() =>
    {
        bool drawn = outcome == Drawn;
        using var harness = ReadingDiagramTests.StageHarness.Open(
            $"say-all-after-diagram-{outcome}", drawn ? DrawnDiagramNote : FailedDiagramNote, hosted: true);
        ReadingSurface surface = harness.Surface;
        ITextProvider provider = TextPatternOf(surface);
        ITextRangeProvider reader = Find(provider, drawn ? "B --> C" : "stuff");
        reader.MoveEndpointByRange(TextPatternRangeEndpoint.Start, reader, TextPatternRangeEndpoint.End);
        int moved = reader.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        string read = reader.GetText(-1);
        Assert.True(
            moved > 0 && read.Contains("After the diagram.", StringComparison.Ordinal) && harness.Model.DiagramsPendingForTests,
            $"premise: the read from the source's last line moved {moved} Lines and holds \"{Shown(read)}\", not \"After the diagram.\", or the diagram was not pending");
        ITextRangeProvider bookmark = reader.Clone();

        harness.Land();

        Assert.True(
            ReadingSemantics.PendingDiagramKeyOf(harness.DiagramParagraph()) is null
                && (harness.Placeholder().Content is not null) == drawn,
            $"premise: the diagram did not finish {outcome} in place");
        ITextRangeProvider copy = bookmark.Clone();
        copy.MoveEndpointByRange(TextPatternRangeEndpoint.End, copy, TextPatternRangeEndpoint.Start);
        copy.Select();
        PumpedDispatcher.Drain();
        string paragraph = surface.Selection.Start.Paragraph is { } at ? Text(at) : "(no paragraph)";

        Assert.True(
            paragraph == "After the diagram.",
            $"The read of \"After the diagram.\", kept while the diagram finished {outcome}, put the caret in \"{Shown(paragraph)}\"");
    });

    /// <summary>A say all read of a diagram's first line, kept while the diagram's stage lands:
    /// the read from "Before the diagram."'s end, its End moved one Line, speaks the line that
    /// names the diagram as rendering. The stage then draws the diagram, or fails it, in place,
    /// and the diagram's paragraph starts with its description, or with the failure's header,
    /// reason and source. NVDA's copy of the read made empty at its start puts the caret on that
    /// paragraph's first line, not on a later line of the failure, and not at the end of
    /// "Before the diagram.". Red on main's code (the caret at "Before the diagram."'s
    /// end).</summary>
    [Theory]
    [InlineData(Drawn)]
    [InlineData(Failed)]
    public void ASayAllReadOfADiagramsFirstLinePutsTheCaretThereOnceTheDiagramFinishes(string outcome) => RunStaForDiagrams(() =>
    {
        bool drawn = outcome == Drawn;
        using var harness = ReadingDiagramTests.StageHarness.Open(
            $"say-all-diagram-start-{outcome}", drawn ? DrawnDiagramNote : FailedDiagramNote, hosted: true);
        ReadingSurface surface = harness.Surface;
        ITextProvider provider = TextPatternOf(surface);
        ITextRangeProvider reader = Find(provider, "Before the diagram.");
        reader.MoveEndpointByRange(TextPatternRangeEndpoint.Start, reader, TextPatternRangeEndpoint.End);
        int moved = reader.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        string read = reader.GetText(-1);
        string firstLine = drawn ? "flowchart LR" : "weirdDiagram";
        Assert.True(
            moved > 0
                && read.Contains(ReadingDocumentBuilder.PendingDiagramName, StringComparison.Ordinal)
                && !read.Contains(firstLine, StringComparison.Ordinal)
                && harness.Model.DiagramsPendingForTests,
            $"premise: the read from \"Before the diagram.\" moved {moved} Lines and holds \"{Shown(read)}\", not the diagram's name alone, or the diagram was not pending");
        ITextRangeProvider bookmark = reader.Clone();

        harness.Land();

        Paragraph diagram = harness.DiagramParagraph();
        Assert.True(
            ReadingSemantics.PendingDiagramKeyOf(diagram) is null
                && (harness.Placeholder().Content is not null) == drawn,
            $"premise: the diagram did not finish {outcome} in place");
        ITextRangeProvider copy = bookmark.Clone();
        copy.MoveEndpointByRange(TextPatternRangeEndpoint.End, copy, TextPatternRangeEndpoint.Start);
        copy.Select();
        PumpedDispatcher.Drain();
        surface.UpdateLayout();
        TextPointer caret = surface.Selection.Start;
        TextPointer lineBefore = caret.GetLineStartPosition(-1, out int linesBack);
        bool inTheDiagram = ReferenceEquals(caret.Paragraph, diagram);
        bool onItsFirstLine = inTheDiagram && (linesBack == 0 || !ReferenceEquals(lineBefore.Paragraph, diagram));
        string paragraph = caret.Paragraph is { } at ? Text(at) : "(no paragraph)";

        Assert.True(
            onItsFirstLine,
            $"The read of the diagram's first line, kept while it finished {outcome}, put the caret in \"{Shown(paragraph)}\"{(inTheDiagram ? ", below its first line" : string.Empty)}");
    });

    /// <summary>A say all read kept while the note is projected again (a preference changed, or
    /// the note changed on disk): the reading view keeps its document and replaces its blocks, so
    /// the read's Start, and what the read held, lie in none of the new blocks. NVDA's copy of the
    /// read made empty at its start selects where WPF's own Select of that copy puts it.</summary>
    [Fact]
    public void ASayAllReadKeptWhileTheNoteIsProjectedAgainSelectsAsWpfDoes() => RunSta(() =>
    {
        using var harness = ReadingDiagramTests.StageHarness.Open("say-all-projected-again", ThreeParagraphs, hosted: true);
        ReadingSurface surface = harness.Surface;
        ITextProvider provider = TextPatternOf(surface);
        ITextRangeProvider reader = Find(provider, "Alpha.");
        reader.MoveEndpointByRange(TextPatternRangeEndpoint.Start, reader, TextPatternRangeEndpoint.End);
        int moved = reader.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        string read = reader.GetText(-1);
        ITextRangeProvider bookmark = reader.Clone();
        List<Paragraph> before = Paragraphs(surface.Document).ToList();

        harness.Model.InvalidateForPrefsChange();
        PumpedDispatcher.Drain();
        surface.UpdateLayout();

        List<Paragraph> after = Paragraphs(surface.Document).ToList();
        Assert.True(
            moved > 0 && read.Contains("Beta.", StringComparison.Ordinal)
                && after.Select(Text).SequenceEqual(ThreeParagraphLines) && !after.Any(before.Contains),
            $"premise: the read moved {moved} Lines and holds \"{Shown(read)}\", or the note was not projected again into new paragraphs ({string.Join(" | ", after.Select(Text).Select(Shown))})");
        ITextRangeProvider copy = bookmark.Clone();
        copy.MoveEndpointByRange(TextPatternRangeEndpoint.End, copy, TextPatternRangeEndpoint.Start);
        Assert.IsType<HeadingStyleTextRange>(copy).Inner.Clone().Select();
        PumpedDispatcher.Drain();
        ITextRangeProvider wpfs = provider.GetSelection()[0];
        string wpfsParagraph = surface.Selection.Start.Paragraph is { } wpfsAt ? Text(wpfsAt) : "(no paragraph)";
        copy.Select();
        PumpedDispatcher.Drain();
        ITextRangeProvider ours = provider.GetSelection()[0];
        string oursParagraph = surface.Selection.Start.Paragraph is { } oursAt ? Text(oursAt) : "(no paragraph)";

        Assert.True(
            ours.Compare(wpfs) && oursParagraph == wpfsParagraph,
            $"The read kept while the note was projected again put the caret in \"{Shown(oursParagraph)}\"; WPF's Select put it in \"{Shown(wpfsParagraph)}\"");
    });

    /// <summary>The review cursor's next line (its line, collapsed, moved by one Line, expanded
    /// to a Line) from the document's start gives each line once, in order, none blank, and stops
    /// at the last line. Before 46-92 WPF's Move counted a step from the last line, so the walk
    /// read "Closing line." again up to its cap.</summary>
    [Fact]
    public void ReviewNextLineReadsEachLineOnce() => RunSta(() =>
    {
        using var host = new ShownShell(("SayAll.md", Note));
        ITextProvider provider = OpenReading(host);
        ITextRangeProvider review = CaretAt(host, provider, "Opening line.").Clone();
        review.ExpandToEnclosingUnit(TextUnit.Line);
        var reads = new List<string> { review.GetText(-1) };
        for (int step = 0; step < 40; step++)
        {
            review.MoveEndpointByRange(TextPatternRangeEndpoint.End, review, TextPatternRangeEndpoint.Start);
            if (review.Move(TextUnit.Line, 1) <= 0)
            {
                break;
            }

            review.ExpandToEnclosingUnit(TextUnit.Line);
            reads.Add(review.GetText(-1));
        }

        Assert.True(
            reads.All(read => LinesIn(read).Count == 1) && reads.SelectMany(LinesIn).SequenceEqual(Lines),
            "The review cursor's next line read:\n" + string.Join('\n', reads.Select(read => $"\"{Shown(read)}\"")));
    });

    /// <summary>A forward Line move from the document's last line, from the line's start (where
    /// the review cursor's next line moves from) and from the caret at the document's end (where
    /// Ctrl+End leaves it), returns 0 and leaves the range where it was: no line follows. Before
    /// 46-92 WPF's Move returned 1 and the range read the last line again.</summary>
    [Theory]
    [InlineData("paragraph")]
    [InlineData("list item")]
    [InlineData(EmptyLastLine)]
    public void AMoveByLineFromTheLastLineGoesNowhere(string ending) => RunSta(() =>
    {
        using var host = new ShownShell(("End.md", Ending(ending).Note));
        ITextProvider provider = OpenEnding(host, ending, out ReadingSurface surface);
        ITextRangeProvider end = CaretAtTheEnd(host, surface, provider);
        ITextRangeProvider lineStart = end.Clone();
        lineStart.ExpandToEnclosingUnit(TextUnit.Line);
        lineStart.MoveEndpointByRange(TextPatternRangeEndpoint.End, lineStart, TextPatternRangeEndpoint.Start);
        var wrong = new List<string>();
        foreach ((string from, ITextRangeProvider range) in new[] { ("the last line's start", lineStart), ("the document's end", end) })
        {
            ITextRangeProvider moved = range.Clone();
            int count = moved.Move(TextUnit.Line, 1);
            if (count != 0 || !moved.Compare(range))
            {
                wrong.Add($"from {from}: moved {count}, to \"{Shown(moved.GetText(-1))}\"{(moved.Compare(range) ? "" : ", not where it was")}");
            }
        }

        Assert.True(wrong.Count == 0, $"A Line move past the last line ({ending}) counted a step:\n" + string.Join('\n', wrong));
    });

    /// <summary>A Move of five Lines from two lines before the end runs out at the last line: it
    /// counts the two lines it passed and stands on the last line, as WPF's does.</summary>
    [Fact]
    public void AMoveOfFiveLinesTwoLinesFromTheEndCountsTwo() => RunSta(() =>
    {
        using var host = new ShownShell(("SayAll.md", Note));
        ITextProvider provider = OpenReading(host);
        ITextRangeProvider range = CaretAt(host, provider, "Block 100.").Clone();
        int count = range.Move(TextUnit.Line, 5);
        range.ExpandToEnclosingUnit(TextUnit.Line);
        string line = range.GetText(-1).Trim();

        Assert.True(count == 2 && line == "Closing line.", $"Five Lines from \"Block 100.\" moved {count}, to \"{Shown(line)}\"; expected 2, to \"Closing line.\"");
    });

    /// <summary>#1687's guard: the caret at the document's end (Ctrl+End) reads the last line by
    /// Line, for a note that ends in a paragraph, in a list item and in an empty list item. The
    /// empty item is the last line: its Line reads as blank (WPF's line starts inside the item's
    /// paragraph, after its marker), not as the item before it. Green before and after 46-92 (its
    /// Expand is unchanged).</summary>
    [Theory]
    [InlineData("paragraph")]
    [InlineData("list item")]
    [InlineData(EmptyLastLine)]
    public void TheCaretAtTheDocumentsEndReadsTheLastLine(string ending) => RunSta(() =>
    {
        using var host = new ShownShell(("End.md", Ending(ending).Note));
        ITextProvider provider = OpenEnding(host, ending, out ReadingSurface surface);
        string last = Ending(ending).Last;
        string line = Read(CaretAtTheEnd(host, surface, provider), TextUnit.Line);

        Assert.True(line == last, $"The caret at the end of a note ending in a {ending} read \"{Shown(line)}\", not \"{Shown(last)}\"");
    });

    /// <summary>An empty last line is a line of its own: a Line move onto it from the line before
    /// counts 1 and reads it as blank (no marker, as the caret's Line reads it).</summary>
    [Fact]
    public void AMoveOntoAnEmptyLastLineCounts() => RunSta(() =>
    {
        using var host = new ShownShell(("End.md", EmptyEnd));
        ITextProvider provider = OpenEnding(host, EmptyLastLine, out _);
        ITextRangeProvider range = CaretAt(host, provider, "last item").Clone();
        range.ExpandToEnclosingUnit(TextUnit.Line);
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        int count = range.Move(TextUnit.Line, 1);
        range.ExpandToEnclosingUnit(TextUnit.Line);
        string line = range.GetText(-1).Trim();

        Assert.True(count == 1 && line.Length == 0, $"From \"last item\" a Line move counted {count}, to \"{Shown(line)}\"; expected 1, to the empty last line");
    });

    /// <summary>A client's own empty range just after a code block's line break, on the
    /// document's last line, with a line feed and with a carriage return and line feed:
    /// FindText's range for "beta", made empty at its start, which leans back onto the break.
    /// Its Line reads "beta", and a forward Line move from it returns 0 and leaves both endpoints
    /// where they were. WPF's Move takes such a range from the line before ("alpha") and counts
    /// the step onto "beta" as a line moved.</summary>
    [Theory]
    [InlineData(LineFeed)]
    [InlineData(CarriageReturnLineFeed)]
    public void AMoveByLineFromAFoundCaretOnTheLastLineGoesNowhere(string newline) => RunSta(() =>
    {
        using var host = new ShownShell(("Code.md", LastCodeLineNote));
        ITextRangeProvider caret = FoundInCode(host, ["Before code.", "Copy code", "beta"], newline, "beta");
        ITextRangeProvider moved = caret.Clone();
        int count = moved.Move(TextUnit.Line, 1);
        int start = moved.CompareEndpoints(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.Start);
        int end = moved.CompareEndpoints(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.End);

        Assert.True(
            count == 0 && start == 0 && end == 0,
            $"From the found caret on \"beta\" ({newline}), a Line move counted {count}, to \"{Shown(moved.GetText(-1))}\" "
            + $"(its Start {start} and End {end} against the caret's); expected 0 and the range where it was");
    });

    /// <summary>The same found caret on "beta" with a line after it ("gamma"), with a line feed
    /// and with a carriage return and line feed: a forward Line move counts 1 and the line it
    /// reached reads "gamma". WPF's Move counted 1 and stood on "beta".</summary>
    [Theory]
    [InlineData(LineFeed)]
    [InlineData(CarriageReturnLineFeed)]
    public void AMoveByLineFromAFoundCaretAfterABreakReachesTheNextLine(string newline) => RunSta(() =>
    {
        using var host = new ShownShell(("Code.md", CodeLineBeforeTheLastNote));
        ITextRangeProvider moved = FoundInCode(host, ["Before code.", "Copy code", "gamma"], newline, "beta").Clone();
        int count = moved.Move(TextUnit.Line, 1);
        string line = Read(moved, TextUnit.Line);

        Assert.True(
            count == 1 && line == "gamma",
            $"From the found caret on \"beta\" ({newline}), a Line move counted {count}, to \"{Shown(line)}\"; expected 1, to \"gamma\"");
    });

    /// <summary>A highlighted code block's lines lie in several Runs, so a line can start at a
    /// Run's start with the break that ends the line before it at the end of the Run before.
    /// FindText's range for "beta", made empty at its start, stands at that Run's start, leaning
    /// back. Its Line reads "beta", and a forward Line move from it counts 1 and reaches "gamma".
    /// WPF's Move takes such a range back over the Runs' edges onto "alpha"'s line and stands on
    /// "beta", so the move counted 0 and left the caret where it was, as if no line followed.</summary>
    [Theory]
    [InlineData(RunPerLine)]
    [InlineData(RunPerToken)]
    public void AMoveByLineFromAFoundCaretAtARunsStartReachesTheNextLine(string split) => RunSta(() =>
    {
        using var host = new ShownShell(("Code.md", CodeLineBeforeTheLastNote));
        ITextRangeProvider caret = FoundInRuns(host, split, "beta");
        string own = Read(caret, TextUnit.Line);
        ITextRangeProvider moved = caret.Clone();
        int count = moved.Move(TextUnit.Line, 1);
        string line = Read(moved, TextUnit.Line);

        Assert.True(
            own == "beta" && count == 1 && line == "gamma",
            $"From the found caret on \"beta\" at a Run's start ({split}), its Line read \"{Shown(own)}\" and a Line move "
            + $"counted {count}, to \"{Shown(line)}\"; expected \"beta\", then 1, to \"gamma\"");
    });

    /// <summary>A caret inside the document's last line, a code block's "beta" (FindText's range
    /// for "eta", made empty at its start): a forward Line move returns 0 and leaves both
    /// endpoints where they were. WPF's Move expands the range to its line before it moves, so a
    /// move that found no line after it still left the range holding "beta".</summary>
    [Fact]
    public void AMoveByLineFromInsideTheLastLineLeavesTheRangeWhereItWas() => RunSta(() =>
    {
        using var host = new ShownShell(("Code.md", LastCodeLineNote));
        ITextProvider provider = OpenReading(host, "Code.md", ["Before code.", "Copy code", "beta"], out _);
        ITextRangeProvider caret = Find(provider, "eta");
        caret.MoveEndpointByRange(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.Start);
        string own = Read(caret, TextUnit.Line);
        Assert.True(own == "beta", $"premise: the found caret on \"eta\" reads \"{Shown(own)}\" by Line");
        ITextRangeProvider before = caret.Clone();
        int count = caret.Move(TextUnit.Line, 1);
        int start = caret.CompareEndpoints(TextPatternRangeEndpoint.Start, before, TextPatternRangeEndpoint.Start);
        int end = caret.CompareEndpoints(TextPatternRangeEndpoint.End, before, TextPatternRangeEndpoint.End);

        Assert.True(
            count == 0 && start == 0 && end == 0,
            $"From inside \"beta\", the last line, a Line move counted {count}, to \"{Shown(caret.GetText(-1))}\" "
            + $"(its Start {start} and End {end} against the caret's before it); expected 0 and the range where it was");
    });

    /// <summary>From the caret at "Block 100."'s start by each route: its Character and Word, its
    /// End moved by one Line, its Start moved back by one Line, and a Move by one Line either way,
    /// each count checked and each then read by Line.</summary>
    [Theory]
    [InlineData(FoundRange)]
    [InlineData(UiaSelect)]
    [InlineData(AtContentStart)]
    [InlineData(AtInsertionPosition)]
    public void TheCaretsNeighboursReadFromAParagraphsStart(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("SayAll.md", Note));
        ITextProvider provider = OpenReading(host, out ReadingSurface surface);
        ITextRangeProvider caret = CaretBy(route, host, surface, provider, "Block 100.");
        var readings = new List<(string What, string Expected, string Read)>();

        ITextRangeProvider character = caret.Clone();
        character.ExpandToEnclosingUnit(TextUnit.Character);
        readings.Add(("Character", "B", character.GetText(-1)));
        ITextRangeProvider word = caret.Clone();
        word.ExpandToEnclosingUnit(TextUnit.Word);
        readings.Add(("Word", "Block", word.GetText(-1).Trim()));
        ITextRangeProvider down = caret.Clone();
        int downCount = down.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        readings.Add(("End by Line +1", "1: Block 100.", $"{downCount}: {down.GetText(-1).Trim()}"));
        ITextRangeProvider up = caret.Clone();
        int upCount = up.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Line, -1);
        readings.Add(("Start by Line -1", "-1: Block 99.", $"{upCount}: {up.GetText(-1).Trim()}"));
        ITextRangeProvider next = caret.Clone();
        int nextCount = next.Move(TextUnit.Line, 1);
        next.ExpandToEnclosingUnit(TextUnit.Line);
        readings.Add(("Move by Line +1, then Line", "1: Block 101.", $"{nextCount}: {next.GetText(-1).Trim()}"));
        ITextRangeProvider previous = caret.Clone();
        int previousCount = previous.Move(TextUnit.Line, -1);
        previous.ExpandToEnclosingUnit(TextUnit.Line);
        readings.Add(("Move by Line -1, then Line", "-1: Block 99.", $"{previousCount}: {previous.GetText(-1).Trim()}"));

        Assert.True(
            readings.All(reading => reading.Expected == reading.Read),
            $"By {route}, the caret at \"Block 100.\"'s start read wrong:\n"
            + string.Join('\n', readings.Select(reading => $"{(reading.Expected == reading.Read ? "ok" : "WRONG")} {reading.What}: \"{Shown(reading.Read)}\", expected \"{Shown(reading.Expected)}\"")));
    });

    /// <summary>A range that holds text keeps WPF's own Line: only a caret's Line is cut. Pinned
    /// for one paragraph's text and for a span from a list item to a paragraph after the list.</summary>
    [Fact]
    public void ARangeThatHoldsTextExpandsByLineAsWpfDoes() => RunSta(() =>
    {
        using var host = new ShownShell(("SayAll.md", Note));
        ITextProvider provider = OpenReading(host);
        ITextRangeProvider block = Find(provider, "Block 100.");
        ITextRangeProvider span = Find(provider, "item 2");
        span.MoveEndpointByRange(TextPatternRangeEndpoint.End, Find(provider, "Block 98."), TextPatternRangeEndpoint.End);
        var wrong = new List<string>();
        foreach ((string name, ITextRangeProvider range) in new[] { ("\"Block 100.\"", block), ("\"item 2\" to \"Block 98.\"'s end", span) })
        {
            ITextRangeProvider raw = Assert.IsType<HeadingStyleTextRange>(range).Inner.Clone();
            ITextRangeProvider ours = range.Clone();
            raw.ExpandToEnclosingUnit(TextUnit.Line);
            ours.ExpandToEnclosingUnit(TextUnit.Line);
            if (ours.GetText(-1) != raw.GetText(-1))
            {
                wrong.Add($"{name}: \"{Shown(ours.GetText(-1))}\", WPF's \"{Shown(raw.GetText(-1))}\"");
            }
        }

        Assert.True(wrong.Count == 0, "A range that holds text lost WPF's Line:\n" + string.Join('\n', wrong));
    });

    /// <summary>Say all from the first of <paramref name="lines"/>: each read that holds any of
    /// them has its copy made empty at its start selected, as say all puts the caret there, and
    /// the caret's Line must hold the first of them that read holds. Every one of them must be
    /// spoken.</summary>
    private static void SayAllPutsTheCaretOnTheLinesItSpeaks(ShownShell host, ITextProvider provider, string[] lines)
    {
        List<(string Text, ITextRangeProvider Start)> chunks = SayAll(CaretAt(host, provider, lines[0]));
        var readings = new List<string>();
        bool wrong = false;
        foreach ((string text, ITextRangeProvider start) in chunks)
        {
            if (LinesIn(text, lines) is not [string spoken, ..])
            {
                readings.Add($"-- \"{Shown(text)}\"");
                continue;
            }

            start.Select();
            host.Settle();
            string line = Read(provider.GetSelection()[0], TextUnit.Line);
            bool right = LinesIn(line, lines) is [string read] && read == spoken;
            wrong |= !right;
            readings.Add($"{(right ? "ok" : "WRONG")} \"{Shown(text)}\": the caret at its start reads \"{Shown(line)}\", expected \"{spoken}\"");
        }

        List<string> unspoken = lines.Where(line => !chunks.Any(chunk => chunk.Text.Contains(line, StringComparison.Ordinal))).ToList();
        Assert.True(
            unspoken.Count == 0,
            $"premise: say all didn't speak {string.Join(", ", unspoken.Select(line => $"\"{line}\""))}:\n" + string.Join('\n', readings));
        Assert.False(wrong, "A read left the caret on another line than the first it speaks:\n" + string.Join('\n', readings));
    }

    /// <summary>The replay's two reads from the caret's range: its End moved by one Line, then
    /// collapsed to its End and its End moved by one Line again. Returns each count and text, the
    /// second range, and the first.</summary>
    private static (int FirstCount, string First, int SecondCount, string SecondText, ITextRangeProvider Second) Replay(ITextRangeProvider caret)
    {
        ITextRangeProvider range = caret.Clone();
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        int firstCount = range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        string first = range.GetText(-1);
        range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        int secondCount = range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        return (firstCount, first, secondCount, range.GetText(-1), range.Clone());
    }

    /// <summary>Say all's reads from <paramref name="caret"/>: the End moved by one Line, the
    /// text and the read's start kept, then collapsed to the End; until the move gives nothing,
    /// which must come before 80 reads. An empty read is kept and passed, as say all passes it.</summary>
    private static List<(string Text, ITextRangeProvider Start)> SayAll(ITextRangeProvider caret) =>
        SayAllReads(caret).Select(chunk => (chunk.Text, chunk.Start)).ToList();

    /// <summary><see cref="SayAll"/>'s reads, each with a copy of the read itself, taken after
    /// its text, as NVDA holds it while it speaks it.</summary>
    private static List<(string Text, ITextRangeProvider Start, ITextRangeProvider Read)> SayAllReads(ITextRangeProvider caret)
    {
        var chunks = new List<(string Text, ITextRangeProvider Start, ITextRangeProvider Read)>();
        ITextRangeProvider reader = caret.Clone();
        reader.MoveEndpointByRange(TextPatternRangeEndpoint.End, reader, TextPatternRangeEndpoint.Start);
        bool stopped = false;
        while (chunks.Count < 80)
        {
            if (reader.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1) <= 0)
            {
                stopped = true;
                break;
            }

            string text = reader.GetText(-1);
            ITextRangeProvider start = reader.Clone();
            start.MoveEndpointByRange(TextPatternRangeEndpoint.End, start, TextPatternRangeEndpoint.Start);
            chunks.Add((text, start, reader.Clone()));
            reader.MoveEndpointByRange(TextPatternRangeEndpoint.Start, reader, TextPatternRangeEndpoint.End);
        }

        Assert.True(stopped, "Say all didn't come to the document's end within 80 reads:\n" + string.Join('\n', chunks.Take(12).Select(chunk => $"\"{Shown(chunk.Text)}\"")));
        return chunks;
    }

    /// <summary>A model of the walk NVDA 2026.3.1 makes over a read to speak it
    /// (NVDAObjects/UIA/__init__.py, _getTextWithFieldsForUIARange), not NVDA itself: the read's
    /// text, or where the read holds child elements, a copy made empty at its start whose End is
    /// moved by range to each child's start (the text before the child, read only where the
    /// child starts after it), each child's range (RangeFromChild) with its End clipped to the
    /// read and its Start to the text before it, and the text after the last child. Each span is
    /// cut at its format runs (<see cref="AppendByFormat"/>), as NVDA cuts a span whose formatting
    /// is mixed; a span NVDA reads whole is that span before the cut, whose text begins the same
    /// way. Control fields and a child's own children are left out.</summary>
    private static string AsAModelOfNvdasWalkGathersIt(ITextProvider provider, ITextRangeProvider read)
    {
        var pieces = new List<string>();
        IRawElementProviderSimple[] children = read.GetChildren();
        Assert.True(children.All(child => child is not null), "premise: a read's child has no provider: the window's automation root isn't connected.");
        if (children.Length == 0)
        {
            AppendByFormat(pieces, read);
            return string.Concat(pieces);
        }

        ITextRangeProvider span = read.Clone();
        span.MoveEndpointByRange(TextPatternRangeEndpoint.End, span, TextPatternRangeEndpoint.Start);
        foreach (IRawElementProviderSimple child in children)
        {
            ITextRangeProvider childRange = provider.RangeFromChild(child);
            if (childRange.CompareEndpoints(TextPatternRangeEndpoint.End, read, TextPatternRangeEndpoint.Start) <= 0)
            {
                continue;
            }
            if (childRange.CompareEndpoints(TextPatternRangeEndpoint.Start, read, TextPatternRangeEndpoint.End) >= 0)
            {
                break;
            }
            if (childRange.CompareEndpoints(TextPatternRangeEndpoint.End, read, TextPatternRangeEndpoint.End) > 0)
            {
                childRange.MoveEndpointByRange(TextPatternRangeEndpoint.End, read, TextPatternRangeEndpoint.End);
            }

            int childStart = childRange.CompareEndpoints(TextPatternRangeEndpoint.Start, span, TextPatternRangeEndpoint.End);
            if (childStart > 0)
            {
                span.MoveEndpointByRange(TextPatternRangeEndpoint.End, childRange, TextPatternRangeEndpoint.Start);
                AppendByFormat(pieces, span);
            }
            else if (childStart < 0)
            {
                childRange.MoveEndpointByRange(TextPatternRangeEndpoint.Start, span, TextPatternRangeEndpoint.End);
            }

            AppendByFormat(pieces, childRange);
            span.MoveEndpointByRange(TextPatternRangeEndpoint.Start, childRange, TextPatternRangeEndpoint.End);
        }

        if (span.CompareEndpoints(TextPatternRangeEndpoint.Start, read, TextPatternRangeEndpoint.End) < 0)
        {
            span.MoveEndpointByRange(TextPatternRangeEndpoint.End, read, TextPatternRangeEndpoint.End);
            AppendByFormat(pieces, span);
        }

        return string.Concat(pieces);
    }

    /// <summary>A span's text in format runs, as NVDA's iterUIARangeByUnit cuts it
    /// (UIAHandler/utils.py): a copy made empty at the span's start, its End moved by range to
    /// where another copy, moved by one Format unit at a time, starts (no further than the
    /// span's End), read, then made empty at its End; the rest of the span after the last run.
    /// Nothing for a span whose Start does not stand before its End.</summary>
    private static void AppendByFormat(List<string> pieces, ITextRangeProvider span)
    {
        if (span.CompareEndpoints(TextPatternRangeEndpoint.End, span, TextPatternRangeEndpoint.Start) <= 0)
        {
            return;
        }

        ITextRangeProvider piece = span.Clone();
        piece.MoveEndpointByRange(TextPatternRangeEndpoint.End, span, TextPatternRangeEndpoint.Start);
        ITextRangeProvider next = piece.Clone();
        for (int run = 0; run < 40 && next.Move(TextUnit.Format, 1) > 0; run++)
        {
            piece.MoveEndpointByRange(TextPatternRangeEndpoint.End, next, TextPatternRangeEndpoint.Start);
            bool pastTheEnd = piece.CompareEndpoints(TextPatternRangeEndpoint.End, span, TextPatternRangeEndpoint.End) >= 0;
            if (pastTheEnd)
            {
                piece.MoveEndpointByRange(TextPatternRangeEndpoint.End, span, TextPatternRangeEndpoint.End);
            }

            pieces.Add(piece.GetText(-1));
            if (pastTheEnd)
            {
                return;
            }

            piece.MoveEndpointByRange(TextPatternRangeEndpoint.Start, piece, TextPatternRangeEndpoint.End);
        }

        if (piece.CompareEndpoints(TextPatternRangeEndpoint.End, span, TextPatternRangeEndpoint.End) < 0)
        {
            piece.MoveEndpointByRange(TextPatternRangeEndpoint.End, span, TextPatternRangeEndpoint.End);
            pieces.Add(piece.GetText(-1));
        }
    }

    /// <summary>The starts each item's read must hold: a bulleted item's bullet, a tab and its
    /// text; a numbered item's number and its text.</summary>
    private static string[] ItemStarts(string items) => items switch
    {
        ListsCase => ["\u2022\titem 1", "\u2022\titem 2", "\u2022\titem 3", "1. First", "2. Second"],
        BoldItem => ["\u2022\ta bold word"],
        _ => ["\u2022\tOther"],
    };

    /// <summary>For each of <paramref name="starts"/>, the read that holds its text must hold it
    /// whole; the ones that don't, described.</summary>
    private static List<string> WithoutTheirStarts(List<string> reads, string[] starts)
    {
        var wrong = new List<string>();
        foreach (string start in starts)
        {
            string text = start.TrimStart('\u2022', '\t');
            string? read = reads.FirstOrDefault(chunk => chunk.Contains(text, StringComparison.Ordinal));
            if (read is null || !read.Contains(start, StringComparison.Ordinal))
            {
                wrong.Add($"\"{text}\": \"{Shown(read ?? "(no read)")}\" (expected it to hold \"{Shown(start)}\")");
            }
        }

        return wrong;
    }

    /// <summary>A note for <see cref="SayAllReadsAsWpfDoes"/>: its file's name, its text, its
    /// paragraphs that hold text, by their ends, and the text say all starts from.</summary>
    private static (string Name, string Text, string[] Paragraphs, string First) NoteFor(string note) => note switch
    {
        PlainCase => ("SayAll.md", Note, Lines, "Opening line."),
        ListsCase => ("Lists.md", ListNote, ListLines, "Heading here"),
        TableCase => ("Table.md", TableNote, Cells, "Before table."),
        LinksCase => ("Links.md", LinkNote, LinkParagraphs, "Before."),
        BlankLineCase => ("Code.md", BlankFirstLineNote, BlankFirstLineParagraphs, "Before code."),
        RuleCase => ("Rule.md", RuleNote, RuleParagraphs, "Before rule."),
        EmbedCase => ("Embed.md", EmbedNote, EmbedParagraphs, "Before embed."),
        WrapCase => ("Wrap.md", WrapNote, WrapParagraphs, "Before wrap."),
        _ => ("Inline.md", InlineNote, InlineParagraphs, "Before."),
    };

    /// <summary>The wrapped paragraph's visual lines, from WPF's layout, with the premise that it
    /// wraps to four or more.</summary>
    private static List<string> VisualLines(ReadingSurface surface)
    {
        Paragraph wrapped = Assert.Single(Paragraphs(surface.Document), p => Text(p).StartsWith("w01a ", StringComparison.Ordinal));
        var starts = new List<TextPointer> { wrapped.ContentStart.GetInsertionPosition(LogicalDirection.Forward) };
        for (int index = 1; index < 40 && wrapped.ContentStart.GetLineStartPosition(index) is { } start && start.Paragraph == wrapped; index++)
        {
            starts.Add(start);
        }

        Assert.True(starts.Count >= 4, $"premise: the paragraph wraps to {starts.Count} lines, not four or more");
        starts.Add(wrapped.ContentEnd.GetInsertionPosition(LogicalDirection.Backward));
        return starts.Zip(starts.Skip(1)).Select(pair => new TextRange(pair.First, pair.Second).Text.TrimEnd('\r', '\n')).ToList();
    }

    /// <summary>A note that ends in a paragraph, a list item or an empty list item: its text, its
    /// paragraphs by their ends as <see cref="Text"/> reads them (the empty item as its bullet),
    /// and its last line's text as the caret's Line reads it (blank for the empty item).</summary>
    private static (string Note, string[] Lines, string Last) Ending(string ending) => ending switch
    {
        "paragraph" => (ParagraphEnd, new[] { "First line.", "Closing line." }, "Closing line."),
        "list item" => (ListEnd, new[] { "First line.", "item one", "last item" }, "last item"),
        _ => (EmptyEnd, new[] { "First line.", "last item", EmptyItem }, ""),
    };

    /// <summary>The ending's note ("End.md") in the reading view. Premise for the empty item:
    /// the document's last paragraph is a list item's and holds no text of its own (only Runs,
    /// all blank), so <see cref="Text"/> reads it as its bullet alone.</summary>
    private static ITextProvider OpenEnding(ShownShell host, string ending, out ReadingSurface surface)
    {
        ITextProvider provider = OpenReading(host, "End.md", Ending(ending).Lines, out surface);
        Paragraph last = Paragraphs(surface.Document).Last();
        Assert.True(
            ending != EmptyLastLine
                || (last.Parent is ListItem
                    && last.Inlines.All(inline => inline is Run run && run.Text.Trim().Length == 0)
                    && Text(last) == EmptyItem),
            $"premise: the note's last paragraph isn't an empty list item's: \"{Shown(Text(last))}\"");
        return provider;
    }

    /// <summary>The code note ("Code.md") in the reading view, with the premise that its
    /// paragraphs that hold text are <paramref name="lines"/> and that its code block is one
    /// Run. For <see cref="CarriageReturnLineFeed"/> each of the Run's line feeds becomes a
    /// carriage return and line feed (the reading view writes a code block's breaks as line
    /// feeds). Returns FindText's range for <paramref name="text"/> made empty at its start, as
    /// a client that keeps its own range holds it, with the premise that its Line reads
    /// <paramref name="text"/>.</summary>
    private static ITextRangeProvider FoundInCode(ShownShell host, string[] lines, string newline, string text)
    {
        ITextProvider provider = OpenReading(host, "Code.md", lines, out ReadingSurface surface);
        Paragraph code = Assert.Single(Paragraphs(surface.Document), p => Text(p).EndsWith(lines[^1], StringComparison.Ordinal));
        Run run = Assert.IsType<Run>(Assert.Single(code.Inlines));
        string lineBreak = newline == CarriageReturnLineFeed ? "\r\n" : "\n";
        if (lineBreak != "\n")
        {
            run.Text = run.Text.Replace("\n", lineBreak, StringComparison.Ordinal);
            host.Settle();
        }

        Assert.True(
            run.Text.Contains($"alpha{lineBreak}beta", StringComparison.Ordinal),
            $"premise: the code block's text is \"{Shown(run.Text)}\", not lines broken by {newline}");
        ITextRangeProvider found = Find(provider, text);
        found.MoveEndpointByRange(TextPatternRangeEndpoint.End, found, TextPatternRangeEndpoint.Start);
        string line = Read(found, TextUnit.Line);
        Assert.True(line == text, $"premise: the found caret on \"{text}\" ({newline}) reads \"{Shown(line)}\" by Line");
        return found;
    }

    /// <summary>The three-line code note ("Code.md") in the reading view, its code block's one Run
    /// replaced by Runs as the token paragraph of a highlighted block adds them: for
    /// <see cref="RunPerLine"/> "alpha\n", "beta\n" and "gamma"; for <see cref="RunPerToken"/>
    /// "alpha", "\n", "beta", "\n" and "gamma". Returns FindText's range for
    /// <paramref name="text"/> made empty at its start.</summary>
    private static ITextRangeProvider FoundInRuns(ShownShell host, string split, string text)
    {
        ITextProvider provider = OpenReading(host, "Code.md", ["Before code.", "Copy code", "gamma"], out ReadingSurface surface);
        Paragraph code = Assert.Single(Paragraphs(surface.Document), p => Text(p).EndsWith("gamma", StringComparison.Ordinal));
        Run run = Assert.IsType<Run>(Assert.Single(code.Inlines));
        Assert.True(
            run.Text.StartsWith(ThreeCodeLines, StringComparison.Ordinal),
            $"premise: the code block's text is \"{Shown(run.Text)}\", not \"{Shown(ThreeCodeLines)}\"");
        string whole = Text(code);
        string rest = run.Text[ThreeCodeLines.Length..];
        string[] pieces = split == RunPerLine
            ? new[] { "alpha\n", "beta\n", "gamma" + rest }
            : new[] { "alpha", "\n", "beta", "\n", "gamma" + rest };
        code.Inlines.Clear();
        foreach (string piece in pieces)
        {
            code.Inlines.Add(new Run(piece));
        }

        host.Settle();
        Assert.True(
            code.Inlines.Count == pieces.Length && Text(code) == whole,
            $"premise: the code block isn't {pieces.Length} Runs holding its three lines ({code.Inlines.Count} inlines, \"{Shown(Text(code))}\")");
        ITextRangeProvider found = Find(provider, text);
        found.MoveEndpointByRange(TextPatternRangeEndpoint.End, found, TextPatternRangeEndpoint.Start);
        return found;
    }

    /// <summary>The inline note ("Inline.md") in the reading view, with the premise that its
    /// link item's paragraph holds a Hyperlink and its bold item's paragraph a bold Run.</summary>
    private static ITextProvider OpenInline(ShownShell host)
    {
        ITextProvider provider = OpenReading(host, "Inline.md", InlineParagraphs, out ReadingSurface surface);
        Paragraph link = Assert.Single(Paragraphs(surface.Document), p => Text(p).EndsWith("Other", StringComparison.Ordinal));
        Paragraph bold = Assert.Single(Paragraphs(surface.Document), p => Text(p).EndsWith("a bold word", StringComparison.Ordinal));
        Assert.True(
            link.Parent is ListItem && link.Inlines.OfType<Hyperlink>().Any(),
            "premise: the link item isn't a list item's paragraph that holds a Hyperlink");
        Assert.True(
            bold.Parent is ListItem && bold.Inlines.OfType<Run>().Any(run => run.FontWeight == System.Windows.FontWeights.Bold),
            "premise: the bold item isn't a list item's paragraph that holds a bold Run");
        return provider;
    }

    /// <summary>The caret at the document's end, where Ctrl+End puts it.</summary>
    private static ITextRangeProvider CaretAtTheEnd(ShownShell host, ReadingSurface surface, ITextProvider provider)
    {
        EditingCommands.MoveToDocumentEnd.Execute(null, surface);
        host.Settle();
        return provider.GetSelection()[0];
    }

    /// <summary>The note's lines a read holds, in order: each of <paramref name="lines"/> (by
    /// default <see cref="Lines"/>) the text holds, found by its words (a list item's text may
    /// carry its marker).</summary>
    private static List<string> LinesIn(string text) => LinesIn(text, Lines);

    private static List<string> LinesIn(string text, string[] lines) =>
        lines.Select(line => (Line: line, At: text.IndexOf(line, StringComparison.Ordinal)))
            .Where(found => found.At >= 0)
            .OrderBy(found => found.At)
            .Select(found => found.Line)
            .ToList();

    /// <summary>The caret put on <paramref name="text"/>'s first character by UI Automation (FindText,
    /// the range made empty at its start, Select), as the desktop replay put it; the selection.</summary>
    private static ITextRangeProvider CaretAt(ShownShell host, ITextProvider provider, string text)
    {
        ITextRangeProvider found = Find(provider, text);
        found.MoveEndpointByRange(TextPatternRangeEndpoint.End, found, TextPatternRangeEndpoint.Start);
        found.Select();
        found.ScrollIntoView(true);
        host.Settle();
        return provider.GetSelection()[0];
    }

    /// <summary>The caret's range by <paramref name="route"/> at <paramref name="text"/>'s paragraph's start.</summary>
    private static ITextRangeProvider CaretBy(string route, ShownShell host, ReadingSurface surface, ITextProvider provider, string text)
    {
        if (route is AtContentStart or AtInsertionPosition)
        {
            Paragraph paragraph = Assert.Single(Paragraphs(surface.Document), p => Text(p) == text);
            surface.CaretPosition = route == AtContentStart
                ? paragraph.ContentStart
                : paragraph.ContentStart.GetInsertionPosition(LogicalDirection.Forward).GetPositionAtOffset(0, LogicalDirection.Forward);
            host.Settle();
            return provider.GetSelection()[0];
        }

        if (route == UiaSelect)
        {
            return CaretAt(host, provider, text);
        }

        ITextRangeProvider found = Find(provider, text);
        found.MoveEndpointByRange(TextPatternRangeEndpoint.End, found, TextPatternRangeEndpoint.Start);
        return found;
    }

    private static ITextRangeProvider Find(ITextProvider provider, string text)
    {
        ITextRangeProvider? found = provider.DocumentRange.FindText(text, false, false);
        Assert.True(found is not null, $"premise: \"{text}\" isn't in the reading view's text");
        return found!;
    }

    private static string Read(ITextRangeProvider caret, TextUnit unit)
    {
        ITextRangeProvider range = caret.Clone();
        range.ExpandToEnclosingUnit(unit);
        return range.GetText(-1).Trim();
    }

    private static string Shown(string text) => text.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");

    private static ITextProvider OpenReading(ShownShell host) => OpenReading(host, "SayAll.md", Lines, out _);

    private static ITextProvider OpenReading(ShownShell host, out ReadingSurface shown) =>
        OpenReading(host, "SayAll.md", Lines, out shown);

    /// <summary>The note in the reading view, with the premise that its paragraphs that hold
    /// text are <paramref name="lines"/>, in order.</summary>
    private static ITextProvider OpenReading(ShownShell host, string note, string[] lines, out ReadingSurface shown)
    {
        host.Workspace.OpenPath(note);
        host.Settle();
        host.Workspace.ToggleReadingModeCommand.Execute(null);
        ReadingSurface? surface = null;
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () =>
                {
                    host.Settle();
                    surface = ShownShell.Descendants(host.Shell).OfType<ReadingSurface>().FirstOrDefault(s => s.IsVisible);
                    return surface is not null && Paragraphs(surface.Document).Any(p => Text(p).EndsWith(lines[^1], StringComparison.Ordinal));
                },
                TimeSpan.FromSeconds(30)),
            "the reading view never showed the note");
        List<string> texts = Paragraphs(surface!.Document).Select(Text).Where(text => text.Length > 0).ToList();
        Assert.True(
            texts.Count == lines.Length && texts.Zip(lines).All(pair => pair.First.EndsWith(pair.Second, StringComparison.Ordinal)),
            "premise: the reading view's paragraphs aren't the note's lines: " + string.Join(" | ", texts.Select(Shown)));
        Assert.True(surface.Focus(), "premise: the reading view refused the keys");
        host.Settle();
        shown = surface;
        return Assert.IsAssignableFrom<ITextProvider>(
            UIElementAutomationPeer.CreatePeerForElement(surface).GetPattern(PatternInterface.Text));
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

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(90), "STA test body timed out.");

    /// <summary>For a fact whose diagram stage lands: its decode may be slow (#1949).</summary>
    private static void RunStaForDiagrams(Action body) =>
        StaThread.RunPumped(
            body, UnhurriedSvgDecodes.LandingWait(2) + TimeSpan.FromSeconds(60), "STA test body timed out.");
}
