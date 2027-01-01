// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using uniffi.slate_uniffi;
using WpfList = System.Windows.Documents.List;
using WpfTable = System.Windows.Documents.Table;

namespace SlateWindows.Reading;

/// <summary>
/// Open-list state carried ACROSS chunked builds (§W3-1 item 9). After
/// the surface's merge the list objects live on in the persistent
/// document, so a later chunk appends items into them directly — list
/// structure never depends on where a chunk boundary fell, and the
/// render ceiling can stay absolute.
/// </summary>
internal sealed class ReadingListBuildContext
{
    /// <summary>Stack[d] holds the open list accepting items at depth
    /// d, whether it is ordered, and the last item added to it (the
    /// parent of depth d+1).</summary>
    internal List<(WpfList List, bool Ordered, ListItem? LastItem)> Stack { get; } = new();

    /// <summary>
    /// The PROJECTION-WIDE highlight budget (W3-4 adversarial round
    /// 5): the per-fence token cap alone lets 250 sub-threshold dense
    /// fences allocate a million Runs in one dispatcher chunk. Each
    /// highlighted fence draws down this shared pool — carried across
    /// chunks exactly like list state — and fences after exhaustion
    /// degrade to plain paragraphs.
    /// </summary>
    internal int RemainingHighlightTokens { get; set; } =
        ReadingDocumentBuilder.ProjectionHighlightTokenBudget;

    /// <summary>
    /// The math analog (W3-2 round 7): the CORE budgets bound MathCAT
    /// work, not WPFMath geometry — 250 sub-threshold formulas in one
    /// chunk would still parse into giant Geometry on the dispatcher.
    /// Each visually rendered formula draws its LaTeX byte length
    /// from this shared pool, carried across chunks exactly like the
    /// highlight pool; formulas after exhaustion keep their FULL
    /// accessibility artifacts (speech, braille, MathML) and degrade
    /// only the visual, to the source shown as the element's content.
    /// </summary>
    internal int RemainingMathRenderBytes { get; set; } =
        ReadingDocumentBuilder.ProjectionMathRenderByteBudgetOverrideForTests
            ?? ReadingDocumentBuilder.ProjectionMathRenderByteBudget;

    /// <summary>
    /// The diagram analog (W3-3): each decoded SVG draws its byte
    /// length from this shared pool, carried across chunks exactly
    /// like the highlight and math pools; diagrams after exhaustion
    /// keep description and source and degrade only the visual.
    /// </summary>
    internal int RemainingDiagramRenderBytes { get; set; } =
        ReadingDocumentBuilder.ProjectionDiagramRenderByteBudgetOverrideForTests
            ?? ReadingDocumentBuilder.ProjectionDiagramRenderByteBudget;

    /// <summary>
    /// The diagrams the last completed diagram stage landed for this path
    /// (WB-20, #1317): a fence one of them matches builds complete, in the
    /// outcome's shape and with no decode on the dispatcher.
    /// </summary>
    internal IReadOnlyList<LandedDiagram> LandedDiagrams { get; set; } =
        Array.Empty<LandedDiagram>();

    /// <summary>
    /// True only for a stage-1 reading projection: a fence nothing has
    /// landed for is left pending (its source and a "Diagram, rendering"
    /// placeholder) for the diagram stage to complete, instead of main's
    /// unmatched source shape.
    /// </summary>
    internal bool DiagramsPending { get; set; }

    /// <summary>
    /// WB-21b (#1526): the verbosity a code block's accessible name speaks
    /// at, read once per build so one build speaks one verbosity.
    /// </summary>
    internal CodePreambleVerbosity CodePreambleVerbosity { get; init; } =
        CodePreambleVerbosity.PreambleOnly;

    /// <summary>The fences this build left pending, chunks included.</summary>
    internal List<PendingFence> PendingDiagrams { get; } = new();

    /// <summary>Plan 47 CB-26 (#1775): the reader's fold choice for a callout
    /// key, or null when the reader has made none and the authored marker
    /// holds. The tab's store answers it; a build with no tab (a builder fact)
    /// leaves it null.</summary>
    internal Func<string, bool?>? CalloutFoldChoice { get; init; }

    /// <summary>Plan 47 CB-26: the callouts whose body is still open,
    /// outermost first, carried across chunks as open lists are: a later
    /// chunk's body blocks go into a section an earlier chunk built.</summary>
    internal List<OpenCallout> OpenCallouts { get; } = new();

    /// <summary>Plan 47 CB-46 46-73 (#1955): the fold identities the tab
    /// matched for this projection's callouts, in the order the build meets
    /// them, chunks included; null for a build with no tab (a builder
    /// fact).</summary>
    internal CalloutMatch? Callouts { get; init; }

    /// <summary>How many callouts this projection has met, chunks included:
    /// the place of the next one's identity in <see cref="Callouts"/>, so two
    /// identical callouts in two chunks keep their own fold keys.</summary>
    internal int CalloutsMet { get; set; }

    /// <summary>Plan 47 CB-26 (R3): the section the last block went into, or
    /// null for the document. The list stack is cleared whenever it changes,
    /// so a list after a callout that ends in a list is its own list.</summary>
    internal Section? CurrentContainer { get; set; }

    /// <summary>The landed diagrams a fence of this build matched: what the
    /// next landing keeps, so diagrams of fences gone from the note drop.</summary>
    internal List<LandedDiagram> MatchedLandedDiagrams { get; } = new();

    /// <summary>
    /// The embed-image analog (W3-5 round 5): the encoded-byte pools
    /// bound FFI transfer, not PIXELS — a small compressed image
    /// repeated across the 2,000-block ceiling decoded once per
    /// OCCURRENCE (~9 GiB of surfaces from one 16 MiB charge). One
    /// frozen ImageSource per resolved key, shared by every
    /// occurrence, drawing decoded pixels from this pool; images
    /// after exhaustion keep header and destination and degrade only
    /// the visual with the honest budget notice.
    /// </summary>
    /// <summary>Per-key TERMINAL outcomes (round 6): a refused or
    /// undecodable key memoizes too, so no key is ever decoded more
    /// than once per projection — an admitted-only cache let an
    /// over-budget key re-decode at every occurrence.</summary>
    internal Dictionary<
        string,
        (System.Windows.Media.ImageSource? Source, bool BudgetRefused, string? FailureReason)>
        DecodedEmbedImages
    { get; } = new(StringComparer.Ordinal);

    /// <summary>See <see cref="DecodedEmbedImages"/>.</summary>
    internal long RemainingEmbedDecodedPixels { get; set; } =
        ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests
            ?? ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudget;
}

/// <summary>Plan 47 CB-26 (#1775): a callout whose body is still open during a
/// build: its section (null when it is hidden inside a folded callout), its
/// byte end in core's whole-source coordinates, its quote depth, and whether
/// its body is out of the document (folded, or inside a folded one).</summary>
internal sealed record OpenCallout(Section? Section, ulong End, byte Depth, bool Folded);

/// <summary>The built reading document plus its navigation index.</summary>
internal sealed class ReadingDocumentModel
{
    public ReadingDocumentModel(FlowDocument document, IReadOnlyList<ReadingLandmark> landmarks)
    {
        Document = document;
        Landmarks = landmarks;
    }

    public FlowDocument Document { get; }

    /// <summary>Document-ordered; the navigator's whole input.</summary>
    public IReadOnlyList<ReadingLandmark> Landmarks { get; }
}

/// <summary>
/// Core reading model → <see cref="FlowDocument"/> (W3-1, #728).
///
/// Consumes the zipped output of <c>ReadingBlocksSource</c> +
/// <c>ReadingInlineSegmentsSource</c> exactly as
/// `w3_inline_runs_spec.md` §10 binds it: every semantic decision —
/// what is a link, what it activates with, whether it resolves, what a
/// run's accessible text is — arrived precomputed from core. This file
/// applies attributes and builds WPF structure; it never parses,
/// splits, re-derives, or re-classifies (§10.8 census-enforced).
///
/// Threading: pure WPF object construction — the caller runs the FFI
/// calls off the dispatcher (§10.1) and this on it.
/// </summary>
internal static class ReadingDocumentBuilder
{
    public static ReadingDocumentModel Build(
        IReadOnlyList<(ReadingBlock Block, ReadingBlockInlines Inlines)> model) =>
        Build(
            model,
            new ReadingListBuildContext(),
            Array.Empty<CodeBlock>(),
            Array.Empty<MathBlock>());

    public static ReadingDocumentModel Build(
        IReadOnlyList<(ReadingBlock Block, ReadingBlockInlines Inlines)> model,
        ReadingListBuildContext context) =>
        Build(model, context, Array.Empty<CodeBlock>(), Array.Empty<MathBlock>());

    public static ReadingDocumentModel Build(
        IReadOnlyList<(ReadingBlock Block, ReadingBlockInlines Inlines)> model,
        ReadingListBuildContext context,
        IReadOnlyList<CodeBlock> codeBlocks) =>
        Build(model, context, codeBlocks, Array.Empty<MathBlock>());

    public static ReadingDocumentModel Build(
        IReadOnlyList<(ReadingBlock Block, ReadingBlockInlines Inlines)> model,
        ReadingListBuildContext context,
        IReadOnlyList<CodeBlock> codeBlocks,
        IReadOnlyList<MathBlock> mathBlocks) =>
        Build(model, context, codeBlocks, mathBlocks, Array.Empty<DiagramBlock>());

    public static ReadingDocumentModel Build(
        IReadOnlyList<(ReadingBlock Block, ReadingBlockInlines Inlines)> model,
        ReadingListBuildContext context,
        IReadOnlyList<CodeBlock> codeBlocks,
        IReadOnlyList<MathBlock> mathBlocks,
        IReadOnlyList<DiagramBlock> diagramBlocks) =>
        Build(
            model, context, codeBlocks, mathBlocks, diagramBlocks,
            Array.Empty<ReadingEmbedArtifact>());

    public static ReadingDocumentModel Build(
        IReadOnlyList<(ReadingBlock Block, ReadingBlockInlines Inlines)> model,
        ReadingListBuildContext context,
        IReadOnlyList<CodeBlock> codeBlocks,
        IReadOnlyList<MathBlock> mathBlocks,
        IReadOnlyList<DiagramBlock> diagramBlocks,
        IReadOnlyList<ReadingEmbedArtifact> embeds) =>
        Build(
            model, context, codeBlocks, mathBlocks, diagramBlocks, embeds,
            Array.Empty<OutgoingLink>());

    public static ReadingDocumentModel Build(
        IReadOnlyList<(ReadingBlock Block, ReadingBlockInlines Inlines)> model,
        ReadingListBuildContext context,
        IReadOnlyList<CodeBlock> codeBlocks,
        IReadOnlyList<MathBlock> mathBlocks,
        IReadOnlyList<DiagramBlock> diagramBlocks,
        IReadOnlyList<ReadingEmbedArtifact> embeds,
        IReadOnlyList<OutgoingLink> records)
    {
        var document = new FlowDocument
        {
            PagePadding = new Thickness(16),
            // Column layout off: the reading view is a single flow, and
            // multi-column reading order is a §W-C hazard.
            ColumnWidth = double.PositiveInfinity,
        };
        document.SetResourceReference(FlowDocument.FontFamilyProperty, "Slate.ReadingFontFamily");
        ApplyBodyType(document);

        List<(WpfList List, bool Ordered, ListItem? LastItem)> stack = context.Stack;

        foreach ((ReadingBlock block, ReadingBlockInlines inlines) in model)
        {
            // Plan 47 CB-26 (#1775): a block below an open callout's end is
            // its body and goes into its section, or nowhere while a callout
            // around it is folded (Design 8: a folded body is not built).
            List<OpenCallout> open = context.OpenCallouts;
            while (open.Count > 0 && block.ByteStart >= open[^1].End)
            {
                open.RemoveAt(open.Count - 1);
            }
            bool hidden = open.Exists(callout => callout.Folded);
            Section? container = hidden || open.Count == 0 ? null : open[^1].Section;
            BlockCollection target = container?.Blocks ?? document.Blocks;
            if (block.Kind is ReadingBlockKind.Callout calloutKind)
            {
                // Its identity is read even when hidden, as the tab's match
                // counts every callout, so folding an outer callout never
                // moves the identities of the ones inside it or after it.
                ReadingCallout callout = DescribeCallout(calloutKind, inlines, context);
                stack.Clear();
                if (hidden)
                {
                    open.Add(new OpenCallout(null, calloutKind.End, calloutKind.Depth, Folded: true));
                    continue;
                }
                Section section = CalloutSection(callout, inlines);
                target.Add(section);
                open.Add(new OpenCallout(section, calloutKind.End, calloutKind.Depth, callout.Folded));
                context.CurrentContainer = callout.Folded ? container : section;
                continue;
            }
            if (hidden)
            {
                stack.Clear();
                continue;
            }
            if (!ReferenceEquals(container, context.CurrentContainer))
            {
                stack.Clear();
                context.CurrentContainer = container;
            }

            // §10.5: a paragraph that IS one wikilink embed expands as a
            // card. Detection is core's — BlockEmbedKey, never a string
            // test here.
            if (inlines.BlockEmbedKey is { Length: > 0 } embedKey)
            {
                stack.Clear();
                target.Add(EmbedCard(
                    embedKey,
                    embeds.FirstOrDefault(candidate =>
                        string.Equals(candidate.Key, embedKey, StringComparison.Ordinal)),
                    block,
                    records,
                    context));
                continue;
            }

            if (block.Kind is ReadingBlockKind.ListItem listKind)
            {
                AppendListItem(target, stack, listKind, block, inlines);
                continue;
            }

            stack.Clear();
            Block built = NonListBlock(block, inlines, codeBlocks, mathBlocks, diagramBlocks, context);
            // R18: a callout's own body lines keep their quote mark but draw
            // no bar of their own; the callout's section draws the one bar.
            if (container is not null
                && block.Kind is ReadingBlockKind.BlockQuote { Depth: var depth }
                && depth <= open[^1].Depth
                && built is Paragraph body)
            {
                body.Padding = new Thickness(0, 2, 0, 2);
                body.BorderThickness = new Thickness(0);
            }
            target.Add(built);
        }

        return new ReadingDocumentModel(document, CollectLandmarks(document));
    }

    /// <summary>Plan 47 CB-46 46-73 (#1955): what the tab matches each callout
    /// by, for the first <paramref name="count"/> blocks, in the order a
    /// build meets them: every callout block, one hidden inside a folded
    /// callout included (an embedded note builds none). The title is the one
    /// <see cref="DescribeCallout"/> reads.</summary>
    internal static List<CalloutShape> CalloutShapes(
        IReadOnlyList<(ReadingBlock Block, ReadingBlockInlines Inlines)> model, int count)
    {
        var shapes = new List<CalloutShape>();
        for (int at = 0; at < count; at++)
        {
            if (model[at].Block.Kind is ReadingBlockKind.Callout callout)
            {
                shapes.Add(new CalloutShape($"{callout.TypeName}\u001F{callout.Fold}", TitlePlain(model[at].Inlines)));
            }
        }
        return shapes;
    }

    private static string TitlePlain(ReadingBlockInlines inlines) =>
        inlines.Segments.FirstOrDefault()?.Content ?? string.Empty;

    /// <summary>Plan 47 CB-26: one callout's fold key, fold state and core's
    /// words. Plan 47 CB-46 46-73 (#1955, the owner's answer to 7269240331
    /// point 1): the key is the identity the tab matched for the callout this
    /// build meets in this place (<see cref="CalloutShapes"/>), so an edit
    /// elsewhere, a save, a callout added, removed or moved, a title edit, or
    /// a change to every title of one type and marker keeps each callout's
    /// state, and a callout the match finds new starts at its authored
    /// default. A key absent from the store means the authored default:
    /// <c>-</c> folded, <c>+</c> open. A build with no tab numbers its
    /// callouts in order.</summary>
    private static ReadingCallout DescribeCallout(
        ReadingBlockKind.Callout callout, ReadingBlockInlines inlines, ReadingListBuildContext context)
    {
        string titlePlain = TitlePlain(inlines);
        int met = context.CalloutsMet++;
        string key = context.Callouts is { } callouts && met < callouts.Identities.Length
            ? CalloutMatch.KeyOf(callouts.Identities[met])
            : $"unmatched\u001F{met}";
        bool foldable = callout.Fold != CalloutFold.None;
        bool authoredFolded = callout.Fold == CalloutFold.Collapsed;
        bool folded = foldable && (context.CalloutFoldChoice?.Invoke(key) ?? authoredFolded);
        CalloutWords words = SlateUniffiMethods.CalloutWords(
            callout.TypeName, titlePlain, callout.TitleIsDefault, callout.Level, foldable ? folded : null);
        // The landing's title is bounded as every landmark's text is.
        string landing = titlePlain.Length <= LandmarkTextLimit
            ? words.Landing
            : SlateUniffiMethods.CalloutWords(
                callout.TypeName, titlePlain[..LandmarkTextLimit], callout.TitleIsDefault, callout.Level,
                foldable ? folded : null).Landing;
        return new ReadingCallout(key, foldable, authoredFolded, folded, words, landing);
    }

    /// <summary>Plan 47 CB-26 (Design 4): a callout's box, today's quote bar
    /// and padding, holding its title paragraph; its body blocks follow into
    /// it unless it is folded. The title line is core's parts in core's
    /// order: the visible type word, the hidden words, a spacer that carries
    /// the line's caret height right after them (so a caret never rests
    /// beside a hidden run with nothing after it), a visible space, the
    /// title's runs, and the fold arrow last. The title carries no quote
    /// mark (Narrator then says core's words, not "Quote").</summary>
    private static Section CalloutSection(ReadingCallout callout, ReadingBlockInlines inlines)
    {
        var section = new Section
        {
            Padding = new Thickness(12, 2, 0, 2),
            BorderThickness = new Thickness(3, 0, 0, 0),
        };
        section.SetResourceReference(Block.BorderBrushProperty, "Slate.AccentBrush");
        section.Blocks.Add(CalloutTitle(callout, inlines));
        return section;
    }

    private static Paragraph CalloutTitle(ReadingCallout callout, ReadingBlockInlines inlines)
    {
        var title = new Paragraph { FontWeight = FontWeights.SemiBold };
        List<Inline> titleInlines = inlines.Segments.FirstOrDefault() is { } segment
            ? SegmentInlines(segment)
            : [];
        foreach (CalloutLinePart part in callout.Words.Line)
        {
            switch (part)
            {
                case CalloutLinePart.VisibleType shown:
                    title.Inlines.Add(new Run(shown.Text));
                    break;
                case CalloutLinePart.Hidden hidden:
                    title.Inlines.Add(SpeechRun(hidden.Text));
                    break;
                case CalloutLinePart.Spacer:
                    {
                        var spacer = new ReadingCalloutSpacer { Width = 1 };
                        title.Inlines.Add(new InlineUIContainer(spacer) { BaselineAlignment = BaselineAlignment.Bottom });
                        spacer.SetBinding(FrameworkElement.HeightProperty, CaretHeightOf(title));
                        break;
                    }
                case CalloutLinePart.Space:
                    title.Inlines.Add(new Run(" "));
                    break;
                case CalloutLinePart.Title:
                    title.Inlines.AddRange(titleInlines);
                    break;
                case CalloutLinePart.Arrow:
                    {
                        var arrow = new ReadingCalloutArrow
                        {
                            Text = callout.Folded ? "▸" : "▾",
                            Margin = new Thickness(6, 0, 0, 0),
                            Cursor = System.Windows.Input.Cursors.Hand,
                        };
                        arrow.SetResourceReference(TextBlock.ForegroundProperty, "Slate.TextBrush");
                        arrow.SetBinding(
                            TextBlock.FontSizeProperty,
                            new System.Windows.Data.Binding(nameof(TextElement.FontSize)) { Source = title });
                        title.Inlines.Add(new InlineUIContainer(arrow) { BaselineAlignment = BaselineAlignment.Center });
                        break;
                    }
            }
        }
        ReadingSemantics.MarkCalloutTitle(title, callout);
        return title;
    }

    /// <summary>
    /// Depth-stack list construction: every level nests inside the last
    /// item of the level above it — structure, not indentation, is what
    /// the ListItem peers expose. Ordered-ness is compared AT THE
    /// ITEM'S OWN LEVEL, so an ordered sublist inside a bullet list
    /// closes nothing above it; a marker change at one level replaces
    /// only that level's list (two lists, two quick-nav stops — the AT
    /// convention). A list opened in an earlier chunk continues through
    /// <see cref="ReadingListBuildContext"/>: its object already lives
    /// in the surface's persistent document, and items append into it
    /// directly.
    /// </summary>
    private static void AppendListItem(
        BlockCollection document,
        List<(WpfList List, bool Ordered, ListItem? LastItem)> stack,
        ReadingBlockKind.ListItem kind,
        ReadingBlock block,
        ReadingBlockInlines inlines)
    {
        // A level can only open one deeper than the deepest open level;
        // core emits authored depths, so the clamp fires only on input
        // this builder never sees from it (defensive).
        int depth = Math.Min(kind.Depth, stack.Count);

        // Levels deeper than this item close.
        if (stack.Count > depth + 1)
        {
            stack.RemoveRange(depth + 1, stack.Count - depth - 1);
        }

        // Marker change at this level: close and replace this level only.
        if (stack.Count == depth + 1 && stack[depth].Ordered != kind.Ordered)
        {
            stack.RemoveAt(depth);
        }

        if (stack.Count == depth)
        {
            // WB-11 (#1422): an ordered list draws no marker of its own —
            // WPF's Decimal renumbered `3. 4. 5.` from 1 — and each item leads
            // with the marker its author wrote, as mac renders it.
            var list = new WpfList
            {
                MarkerStyle = kind.Ordered ? TextMarkerStyle.None : TextMarkerStyle.Disc,
            };
            ReadingSemantics.MarkList(list);
            if (depth > 0 && stack[depth - 1].LastItem is { } parent)
            {
                parent.Blocks.Add(list);
            }
            else
            {
                document.Add(list);
            }
            stack.Add((list, kind.Ordered, null));
        }

        Paragraph content = InlineParagraph(
            inlines,
            taskRange: kind.Task is not null ? (block.ByteStart, block.ByteEnd) : null);
        if (kind.Ordered)
        {
            // Core carries the authored marker so neither host re-derives or
            // renumbers it; "1." only if it ever carries none, mac's fallback.
            // The item's name reads it first: "4. Fourth".
            var marker = new Run((inlines.ListMarker ?? "1.") + " ");
            ReadingSemantics.MarkListMarker(marker);
            if (content.Inlines.FirstInline is { } first)
            {
                content.Inlines.InsertBefore(first, marker);
            }
            else
            {
                content.Inlines.Add(marker);
            }
        }
        var item = new ListItem(content);
        ReadingSemantics.MarkListItem(item);
        stack[depth].List.ListItems.Add(item);
        stack[depth] = (stack[depth].List, stack[depth].Ordered, item);
    }

    private static Block NonListBlock(
        ReadingBlock block,
        ReadingBlockInlines inlines,
        IReadOnlyList<CodeBlock> codeBlocks,
        IReadOnlyList<MathBlock> mathBlocks,
        IReadOnlyList<DiagramBlock> diagramBlocks,
        ReadingListBuildContext context)
    {
        switch (block.Kind)
        {
            case ReadingBlockKind.Heading heading:
                {
                    Paragraph paragraph = InlineParagraph(inlines, taskRange: null);
                    ApplyHeadingType(paragraph, heading.Level);
                    // Narrator (and any future UIA consumer of the property)
                    // reads this; NVDA does not during linear reading — the
                    // measured limitation G21 records. The chorded commands
                    // are the cross-AT navigation path.
                    AutomationProperties.SetHeadingLevel(paragraph, ToHeadingLevel(heading.Level));
                    ReadingSemantics.MarkHeading(paragraph, heading.Level);
                    return paragraph;
                }

            case ReadingBlockKind.BlockQuote:
                {
                    Paragraph quote = InlineParagraph(inlines, taskRange: null);
                    quote.Padding = new Thickness(12, 2, 0, 2);
                    quote.BorderThickness = new Thickness(3, 0, 0, 0);
                    quote.SetResourceReference(Block.BorderBrushProperty, "Slate.AccentBrush");
                    // StyleId_Quote through the heading decorator's
                    // channel (field, 2026-07-30: linear reading gave
                    // no structure cue).
                    ReadingSemantics.MarkQuote(quote);
                    return quote;
                }

            case ReadingBlockKind.CodeFence fence:
                return CodeFenceBlock(fence, block, codeBlocks, context);

            case ReadingBlockKind.Table:
                return TableBlock(block);

            case ReadingBlockKind.ThematicBreak:
                // #1708 (CB-20, the lead's ruling on Call 3): WPF's Separator is
                // disabled by its metadata, and NVDA said "separator, unavailable"
                // for a rule. Enabled in its initializer, it still takes no keys.
                return new BlockUIContainer(new Separator { IsEnabled = true, Margin = new Thickness(0, 8, 0, 8) });

            case ReadingBlockKind.MathBlock:
                return MathBlockElement(block, mathBlocks, context);

            case ReadingBlockKind.Diagram diagram:
                return DiagramBlockElement(diagram, block, diagramBlocks, context);

            case ReadingBlockKind.Html:
            default:
                {
                    // HTML renders as source per the mac contract: the
                    // block's source stays IN the text range, monospace
                    // — never silently absent.
                    if (inlines.Segments.Length == 0)
                    {
                        return MonospaceParagraph(block.Source.TrimEnd('\n', '\r'));
                    }
                    return InlineParagraph(inlines, taskRange: null);
                }
        }
    }

    /// <summary>
    /// W3-4 code fence: canonical token rendering INSIDE the text range
    /// (the W3-1 spike measured `BlockUIContainer` content as silently
    /// absent from say-all — "landmarks missing: fn main" — and a
    /// reading view that skips code is a correctness failure). The
    /// fence matches its pipeline <see cref="CodeBlock"/> by byte
    /// containment — mac's `codeModel` rule — and renders that block's
    /// source as token-colored runs; a live-buffer drift miss degrades
    /// to the authoritative interior, un-highlighted, with the preamble
    /// still correct. The preamble is CORE's
    /// (<c>CodeBlockPreamble</c> — hoisted for W3-4 so both hosts speak
    /// identical strings) and rides the paragraph's AutomationName for
    /// the peer. The visible Copy button precedes the code (mac #854:
    /// always visible, in layout); its Tag carries the exact source to
    /// copy — a plain string, per the undo-serialization lesson.
    /// </summary>
    private static Block CodeFenceBlock(
        ReadingBlockKind.CodeFence fence,
        ReadingBlock block,
        IReadOnlyList<CodeBlock> codeBlocks,
        ReadingListBuildContext context)
    {
        CodeBlock? matched = codeBlocks.FirstOrDefault(candidate =>
            candidate.ByteOffset >= block.ByteStart
            && candidate.ByteOffset < block.ByteEnd);

        // The LIVE fence interior is authoritative for display, the
        // preamble, and Copy — the saved artifact only contributes
        // TOKENS, and only when it is coherent with the live content
        // (an unsaved edit inside a fence keeps byte containment, and
        // rendering or copying the stale saved source would lie to the
        // reader and the clipboard). Coherence is compared over
        // LF-NORMALIZED saved source (the saved artifact preserves raw
        // CRLF; the reading interior is LF — measured: every CRLF
        // fence silently lost highlighting under an exact compare),
        // modulo the one trailing newline the reading interior strips,
        // plus identical language.
        string normalizedSaved = matched?.Source.Replace("\r\n", "\n") ?? string.Empty;
        bool coherent = matched is not null
            && (string.Equals(normalizedSaved, fence.Interior, StringComparison.Ordinal)
                || string.Equals(
                    normalizedSaved,
                    fence.Interior + "\n",
                    StringComparison.Ordinal))
            && string.Equals(
                matched.Language ?? string.Empty,
                fence.Language,
                StringComparison.Ordinal);

        string source = fence.Interior;
        string? language = fence.Language.Length == 0 ? null : fence.Language;
        string preamble = SlateUniffiMethods.CodeBlockPreamble(language, source);
        // WB-21b (#1526): the peer's Name speaks at the reader's verbosity;
        // the in-range caption below keeps the short preamble (the code
        // follows in range, and speaking it twice would double every line).
        // Only "all tokens" reads the token stream, so only it is handed
        // the saved tokens, and only for a coherent fence (an unsaved edit
        // has none). Core walks them over the source and emits every byte
        // they leave uncovered, so the body is the interior either way —
        // including a CRLF fence, whose saved offsets core clamps.
        string name = SlateUniffiMethods.CodeBlockPreambleWithVerbosity(
            language,
            source,
            coherent && context.CodePreambleVerbosity == CodePreambleVerbosity.AllTokens
                ? matched!.Tokens
                : [],
            context.CodePreambleVerbosity);

        // The interior renders VERBATIM — TrimEnd ate authored trailing
        // blank lines, so display disagreed with the preamble's count
        // and with what Copy delivered. Highlighting draws down the
        // projection-wide budget: fences after exhaustion render plain
        // (round 5 — the per-fence cap alone lets many sub-threshold
        // dense fences aggregate into dispatcher-scale Run fan-out).
        // Charge order matters: the per-fence cap and colorability run
        // BEFORE the pool deduction, so a fence that renders plain for
        // its own reasons never drains the budget other fences need
        // (round 6 — two over-cap fences silently un-highlighted the
        // rest of the note).
        bool highlightable = coherent
            && matched!.Tokens.Length <= MaximumHighlightTokens
            && HasColorableToken(matched)
            && matched.Tokens.Length <= context.RemainingHighlightTokens;
        Paragraph paragraph;
        if (highlightable)
        {
            context.RemainingHighlightTokens -= matched!.Tokens.Length;
            paragraph = TokenParagraph(matched, fence.Interior);
        }
        else
        {
            paragraph = MonospaceParagraph(fence.Interior);
        }
        ReadingSemantics.MarkCodeBlock(paragraph);
        AutomationProperties.SetName(paragraph, name);

        // The preamble is IN-RANGE text (field, 2026-07-30): the
        // paragraph Name feeds object navigation but linear caret
        // reading gave no structure cue at all — a reader arrowed
        // straight into raw code. Styled as a CAPTION (owner call,
        // field pass 3 2026-07-31): mac hides its preamble entirely
        // (AX-only label), Windows must keep it in-range, so
        // visible-but-subtle is the recorded divergence. The same line
        // carries the Copy affordance as a HYPERLINK announcing as a
        // BUTTON (CodeCopyHyperlink: the G23-proof idiom the embed
        // Jump link established, with the control type an in-place
        // action deserves).
        var preambleParagraph = new Paragraph
        {
            Margin = new Thickness(0, 2, 0, 0),
        };
        preambleParagraph.SetResourceReference(TextElement.FontSizeProperty, TypeRamp.ReaderSmall.SizeKey);
        preambleParagraph.SetResourceReference(Block.LineHeightProperty, TypeRamp.ReaderSmall.LineHeightKey);
        var preambleRun = new Run(preamble)
        {
            FontStyle = FontStyles.Italic,
        };
        preambleRun.SetResourceReference(
            TextElement.ForegroundProperty, "Slate.TertiaryTextBrush");
        preambleParagraph.Inlines.Add(preambleRun);
        preambleParagraph.Inlines.Add(new Run("  "));
        var copy = new CodeCopyHyperlink(new Run("Copy code"))
        {
            TextDecorations = TextDecorations.Underline,
            Tag = source,
        };
        copy.SetResourceReference(
            TextElement.ForegroundProperty, "Slate.AccentTextBrush");
        ReadingSemantics.MarkCodeCopy(copy);
        AutomationProperties.SetName(copy, "Copy code");
        AutomationProperties.SetHelpText(
            copy, "Copies the code block source as plain text.");
        // Destination-less links announce "no apparent destination"
        // (W3-1, measured) — the copy action rides its own scheme.
        if (Uri.TryCreate(
            "slate-copy:///code", UriKind.Absolute, out Uri? copyDestination))
        {
            copy.NavigateUri = copyDestination;
        }
        preambleParagraph.Inlines.Add(copy);
        var section = new Section();
        section.Blocks.Add(preambleParagraph);
        section.Blocks.Add(paragraph);
        return section;
    }

    /// <summary>
    /// The LIVE interior as token-colored runs — plain attribute
    /// application over core-computed byte ranges (§10.8: nothing is
    /// re-derived; gaps keep the default text brush, exactly as mac's
    /// attributed-string base layer does). Token offsets are UTF-8
    /// into the RAW saved source, which may carry CRLF the interior
    /// normalizes away — each offset shifts left by the count of
    /// CR-in-CRLF bytes before it (coherence guarantees the normalized
    /// forms are identical), then clamps to the rendered length.
    /// </summary>
    /// <summary>
    /// W3-2 math block (gap G23's guaranteed layer): the canonical
    /// artifact matches by byte containment, BLOCK display style only
    /// (the mac codeModel rule), and renders through WPFMath into a
    /// focusable <see cref="ReadingMathElement"/> whose Name is the
    /// MathCAT speech — spoken on focus/Tab/object navigation in stock
    /// NVDA and JAWS, with the MathML convention property riding the
    /// peer. #1595 (plan 45 XB-9, the spike's shape a1h): line reading
    /// speaks the speech too. A matched block's paragraph is a visually
    /// suppressed run of the speech, which its text range reads (WPF
    /// text ranges blank embedded objects), followed by the element,
    /// whose content is the drawing or, for a WPFMath coverage gap (the
    /// documented subset) or core's fallback, the source in monospace:
    /// the source stays visible and is spoken on request by the source
    /// chord, never by line reading or on focus (#1591). An unmatched
    /// block has no speech to speak, so its source stays IN the text
    /// range — never silently absent — and a zero-size element still
    /// gives Tab and the source chord a stop. The landing announcement
    /// carries the speech when the artifact matched, or the raw source
    /// otherwise (content either way, composition never).
    /// </summary>
    private static Block MathBlockElement(
        ReadingBlock block,
        IReadOnlyList<MathBlock> mathBlocks,
        ReadingListBuildContext context)
    {
        MathBlock? matched = mathBlocks.FirstOrDefault(candidate =>
            candidate.DisplayStyle == MathDisplayStyle.Block
            && candidate.ByteOffset >= block.ByteStart
            && candidate.ByteOffset < block.ByteEnd);

        // LIVE-source coherence (the W3-4 lesson, round-1 finding
        // here): the reading block is parsed from the live buffer, the
        // artifact from the SAVED file, and a same-position unsaved
        // edit ($$x$$ -> $$y$$) keeps byte containment. Speaking the
        // old equation would be an outright lie to an AT user, so the
        // artifact only applies when its source equals the live fence
        // interior (delimiters stripped host-side — the mac
        // strippedMathDelimiters precedent; a core interior field for
        // the reading MathBlock variant is the recorded follow-up).
        if (matched is not null
            && !string.Equals(
                matched.Source.Trim(),
                StripMathDelimiters(block.Source),
                StringComparison.Ordinal))
        {
            matched = null;
        }

        string speech = matched is { Speech.Length: > 0 } speechful
            ? speechful.Speech.Trim()
            : "Math expression.";
        string fallbackSource = block.Source.TrimEnd('\n', '\r');

        if (matched is null)
        {
            Paragraph unmatchedParagraph = MonospaceParagraph(fallbackSource);
            // Zero-size, so the source in range reads as it did: WPF text
            // ranges blank embedded objects. Named with its content, as its
            // landing is: the source is all there is to speak.
            unmatchedParagraph.Inlines.Add(new InlineUIContainer(
                new ReadingMathElement(
                    fallbackSource,
                    string.Empty,
                    StripMathDelimiters(block.Source),
                    string.Empty)));
            ReadingSemantics.MarkMathBlock(unmatchedParagraph, fallbackSource);
            return unmatchedParagraph;
        }

        // Core's degradation verdict gates the HOST renderer too
        // (round 6): budget-rejected and unconvertible formulas carry
        // empty MathML, and feeding their raw source to WPFMath would
        // re-do on the dispatcher exactly the unbounded work the core
        // budget refused — supported oversized TeX parses into a giant
        // Geometry. The conservative cost: a formula pulldown-latex
        // cannot convert loses its visual even if WPFMath could have
        // drawn it; it keeps the artifact element, with the source as its
        // content.
        //
        // Round 7 completes the W3-4 shape: within core's budgets a
        // formula is still WPFMath work proportional to its LaTeX, so
        // the HOST charges a per-formula cap plus the projection-wide
        // pool before entering the renderer. Charged on entry — a
        // failed parse burned the dispatcher too.
        System.Windows.UIElement? visual = null;
        int renderCost = System.Text.Encoding.UTF8.GetByteCount(matched.Source);
        if (matched.Mathml.Length > 0
            && renderCost <= MaximumRenderedFormulaSourceBytes
            && renderCost <= context.RemainingMathRenderBytes)
        {
            context.RemainingMathRenderBytes -= renderCost;
            visual = TryRenderFormula(matched.Source);
        }
        // A coverage gap (documented WPFMath subset, matrix-rowed) or
        // core's fallback shows its source as the element's content: visible,
        // and out of the text range. The CORE artifacts stay retrievable
        // either way (round 4: a host-only rendering failure must not hide
        // valid braille or MathML).
        var element = new ReadingMathElement(
            speech, matched.Mathml, matched.Source, DecodeBraille(matched.Braille))
        {
            Content = visual ?? SourceContent(fallbackSource),
            Margin = new Thickness(0, 4, 0, 4),
            LineReserve = SpeechRunReserve(speech),
        };
        var paragraph = new Paragraph
        {
            TextAlignment = visual is null ? TextAlignment.Left : TextAlignment.Center,
        };
        paragraph.Inlines.Add(SpeechRun(speech));
        paragraph.Inlines.Add(new InlineUIContainer(element));
        element.SetBinding(FrameworkElement.MinHeightProperty, CaretHeightOf(paragraph));
        if (visual is null)
        {
            paragraph.Padding = new Thickness(8);
            paragraph.SetResourceReference(Block.BackgroundProperty, "Slate.RaisedSurfaceBrush");
        }
        ReadingSemantics.MarkMathBlock(paragraph, speech);
        ReadingSemantics.MarkCopyText(paragraph, fallbackSource);
        return paragraph;
    }

    /// <summary>#1595: the speech a math paragraph's text range reads,
    /// visually suppressed (the plan 45 XB-9 spike's shape a1h: a
    /// transparent run at a 0.1 font size, since a normal-size one wraps
    /// and a long formula then took several Down presses, some a bare
    /// role). A long speech gets a smaller size, down to 0.01 (WPF's
    /// floor is between 0.001 and 0.01), so the run stays a sliver of its
    /// line.</summary>
    private static Run SpeechRun(string speech)
    {
        var run = new Run(OneLine(speech))
        {
            Foreground = Brushes.Transparent,
            FontSize = SpeechRunFontSize(speech),
        };
        // #1708: one mark for every run in range for line reading only, so
        // find skips it and a copy leaves it out.
        ReadingSemantics.MarkHiddenSpeech(run);
        return run;
    }

    /// <summary>#1708: hidden speech is one line, or its run would break
    /// its line in two and the element would read alone on the second. A
    /// tab or another control character is a space too (Codex round 2): a
    /// tab advances to the paragraph's tab stop whatever the run's size, past
    /// the room the element leaves the run (<see cref="SpeechRunReserve"/>).</summary>
    private static string OneLine(string speech)
    {
        string line = speech.ReplaceLineEndings(" ");
        return line.Any(char.IsControl)
            ? string.Concat(line.Select(character => char.IsControl(character) ? ' ' : character))
            : line;
    }

    /// <summary>#1708: where a caret at or inside hidden speech is drawn at its
    /// line's height: just after the element the speech stands for, on the
    /// same line. WPF draws a caret beside a run as tall as that run's font,
    /// and hidden speech is a sliver of a point (0.13 px where a body line's
    /// caret is 15.96, measured); just after the element it is the line's.
    /// Null when the caret is not there.</summary>
    internal static TextPointer? VisibleCaretPast(TextPointer caret)
    {
        if (caret.Paragraph is not { } paragraph)
        {
            return null;
        }
        Run? speech = null;
        foreach (Inline inline in paragraph.Inlines)
        {
            if (inline is Run run && ReadingSemantics.IsHiddenSpeech(run))
            {
                speech ??= run;
                continue;
            }
            if (speech is not null && inline is InlineUIContainer container)
            {
                if (caret.CompareTo(speech.ElementStart) >= 0 && caret.CompareTo(container.ElementStart) <= 0)
                {
                    return container.ElementEnd;
                }
            }
            speech = null;
        }
        return null;
    }

    /// <summary>#1708: where a chord lands on a block: its start, or, where
    /// that is hidden speech, just after the block's element.</summary>
    private static TextPointer Landing(Paragraph paragraph)
    {
        TextPointer start = Insertion(paragraph.ContentStart);
        return VisibleCaretPast(start) ?? start;
    }

    /// <summary>#1708 (B1, Codex round 1): a binding to how tall a caret is
    /// drawn in <paramref name="text"/>'s own text. WPF draws a caret just
    /// after an embedded element no taller than the element, so an element
    /// after hidden speech is at least this tall (a 1x1 image, a flat one, a
    /// wide diagram scaled down to a narrow window, a short formula) and a
    /// pending placeholder is exactly this tall. A control in flow content
    /// does not inherit the text's size, so it is bound to it.</summary>
    private static System.Windows.Data.MultiBinding CaretHeightOf(TextElement text)
    {
        var height = new System.Windows.Data.MultiBinding { Converter = ReadingLineReserve.TextCaretHeight };
        height.Bindings.Add(new System.Windows.Data.Binding(nameof(TextElement.FontSize)) { Source = text });
        height.Bindings.Add(new System.Windows.Data.Binding(nameof(TextElement.FontFamily)) { Source = text });
        return height;
    }

    /// <summary>The width a speech run's whole line may give it.</summary>
    /// <summary>The body's size and line height (DS-3). The line height is a paragraph
    /// style, not a document value, because <c>Block.LineHeight</c> inherits, and would
    /// follow into the text blocks of cards and tables. Paragraphs keep the default
    /// stacking, under which it's a floor, so a math or diagram object grows its line
    /// instead of overlapping what follows. It would also inherit through an inline's
    /// child, a formula's fallback source among them, so the container stops it.</summary>
    internal static void ApplyBodyType(FlowDocument document)
    {
        document.SetResourceReference(FlowDocument.FontSizeProperty, TypeRamp.ReaderBody.SizeKey);
        var body = new Style(typeof(Paragraph));
        body.Setters.Add(new Setter(Block.LineHeightProperty, new DynamicResourceExtension(TypeRamp.ReaderBody.LineHeightKey)));
        document.Resources[typeof(Paragraph)] = body;
        var inlineObject = new Style(typeof(InlineUIContainer));
        inlineObject.Setters.Add(new Setter(Block.LineHeightProperty, double.NaN));
        document.Resources[typeof(InlineUIContainer)] = inlineObject;
    }

    /// <summary>A heading's size, line height and weight (DS-3): Reader H1 is the one
    /// 700 the design has. Open Sans's natural height passes the token at 32 and 24,
    /// so a heading's line height is exact, unless it holds an object, whose line has
    /// to grow or it would overlap what follows.</summary>
    internal static void ApplyHeadingType(Paragraph heading, byte level)
    {
        ReaderStep step = TypeRamp.ReaderHeading(level);
        heading.SetResourceReference(TextElement.FontSizeProperty, step.SizeKey);
        heading.SetResourceReference(Block.LineHeightProperty, step.LineHeightKey);
        heading.LineStackingStrategy = HoldsAnObject(heading.Inlines)
            ? LineStackingStrategy.MaxHeight
            : LineStackingStrategy.BlockLineHeight;
        heading.FontWeight = level == 1 ? FontWeights.Bold : FontWeights.SemiBold;
    }

    private static bool HoldsAnObject(InlineCollection inlines) => inlines.Any(inline => inline switch
    {
        InlineUIContainer => true,
        Span span => HoldsAnObject(span.Inlines),
        _ => false,
    });

    /// <summary>The face for code and for source shown in place of a render,
    /// from the type layer, so it's the one the app ships (DS-1).</summary>
    internal const string CodeFontKey = "Slate.CodeFontFamily";

    private const double SpeechRunWidthBudget = 24;

    private static double SpeechRunFontSize(string speech) =>
        Math.Clamp(SpeechRunWidthBudget / Math.Max(1, speech.Length), 0.01, 0.1);

    /// <summary>The builder's estimate of the speech run's width, which the
    /// element leaves free on their line: an em for each character, plus a
    /// margin. A glyph wider than its em gets the room it takes when the
    /// element is measured (<see cref="ReadingLineReserve.For"/>).</summary>
    private static double SpeechRunReserve(string speech) =>
        (speech.Length * SpeechRunFontSize(speech)) + 4;

    /// <summary>The source a coverage gap or core's fallback shows, in the
    /// monospace face the in-range source used.</summary>
    private static TextBlock SourceContent(string source)
    {
        var content = new TextBlock
        {
            Text = source,
            TextWrapping = TextWrapping.Wrap,
        };
        content.SetResourceReference(TextBlock.FontFamilyProperty, CodeFontKey);
        return content;
    }

    /// <summary>The braille artifact decodes as UTF-8 (Nemeth is
    /// ASCII, UEB is Unicode cells — MathCAT emits per the session
    /// pref); undecodable or absent bytes become empty, which the
    /// element treats as "no braille".</summary>
    private static string DecodeBraille(byte[] braille)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(braille).Trim();
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
    }

    /// <summary>The live fence interior for coherence comparison:
    /// trims, then strips the $$/$ delimiter pair the reading block's
    /// raw slice carries (mac ReadingPrintComposer precedent).</summary>
    private static string StripMathDelimiters(string source)
    {
        string trimmed = source.Trim();
        if (trimmed.StartsWith("$$", StringComparison.Ordinal)
            && trimmed.EndsWith("$$", StringComparison.Ordinal)
            && trimmed.Length >= 4)
        {
            return trimmed[2..^2].Trim();
        }
        if (trimmed.StartsWith('$') && trimmed.EndsWith('$') && trimmed.Length >= 2)
        {
            return trimmed[1..^1].Trim();
        }
        return trimmed;
    }

    /// <summary>
    /// LaTeX to a themed vector Path via WPFMath; null on the parser's
    /// documented coverage boundary (TexException family) or renderer
    /// failure — callers show the source as the element's content.
    /// </summary>
    /// <summary>Fires with the LaTeX whenever the WPFMath renderer is
    /// entered — the round-6 pin that core-degraded artifacts never
    /// reach it asserts this stays silent.</summary>
    internal static Action<string>? FormulaRenderProbeForTests;

    private static System.Windows.UIElement? TryRenderFormula(string latex)
    {
        FormulaRenderProbeForTests?.Invoke(latex);
        try
        {
            XamlMath.TexFormula formula =
                WpfMath.Parsers.WpfTeXFormulaParser.Instance.Parse(latex);
            XamlMath.TexEnvironment environment =
                WpfMath.Rendering.WpfTeXEnvironment.Create(
                    XamlMath.TexStyle.Display, 20.0, "Arial");
            System.Windows.Media.Geometry geometry =
                WpfMath.Rendering.WpfTeXFormulaExtensions.RenderToGeometry(
                    formula, environment);
            var path = new System.Windows.Shapes.Path
            {
                Data = geometry,
                Stretch = System.Windows.Media.Stretch.None,
            };
            path.SetResourceReference(
                System.Windows.Shapes.Path.FillProperty, "Slate.TextBrush");
            return path;
        }
        catch (XamlMath.Exceptions.TexException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The run-budget preflight: the loop below creates a WPF Run per
    /// token plus one per gap, and core's 256 KiB BYTE cap does not
    /// bound token DENSITY — a valid dense JSON fence under the cap
    /// can carry six-figure token counts, and dispatcher-scale Run
    /// fan-out freezes the reading view. Over budget degrades to the
    /// plain paragraph, exactly like oversized. (A core-side token
    /// ceiling as defense in depth would change the §W-A artifact and
    /// both hosts — recorded option, not this PR.)
    /// </summary>
    internal const int MaximumHighlightTokens = 4_000;


    /// <summary>The projection-wide pool the per-fence cap draws from
    /// (see <see cref="ReadingListBuildContext.RemainingHighlightTokens"/>):
    /// three maximal fences, or dozens of ordinary ones — bounded Run
    /// fan-out no matter how many fences a note holds.</summary>
    internal const int ProjectionHighlightTokenBudget = 12_000;

    /// <summary>Host visual cap per formula (W3-2 round 7): core's
    /// 16 KiB budget bounds MathCAT, but WPFMath geometry complexity
    /// scales with the LaTeX too, and no legitimate DISPLAYED formula
    /// approaches 4 KiB of source. Over-cap formulas keep speech,
    /// braille, and MathML — only the visual degrades.</summary>
    internal const int MaximumRenderedFormulaSourceBytes = 4 * 1024;

    /// <summary>The projection-wide pool the per-formula cap draws
    /// from (see
    /// <see cref="ReadingListBuildContext.RemainingMathRenderBytes"/>)
    /// — the exact shape of <see cref="ProjectionHighlightTokenBudget"/>:
    /// sixteen maximal formulas, or hundreds of ordinary ones.</summary>
    internal const int ProjectionMathRenderByteBudget = 64 * 1024;

    /// <summary>Budget override so the projection-pool exhaustion test
    /// doesn't need hundreds of MathCAT-heavy fixtures. Null in
    /// production.</summary>
    internal static int? ProjectionMathRenderByteBudgetOverrideForTests;

    /// <summary>Core degrades oversized (>256 KiB) and
    /// unknown-language blocks to tokens that carry no color — those
    /// build the plain paragraph with zero offset machinery and must
    /// never charge the highlight pool.</summary>
    private static bool HasColorableToken(CodeBlock matched)
    {
        foreach (SyntaxToken probe in matched.Tokens)
        {
            if (TokenBrushKey(probe.Kind) is not null)
            {
                return true;
            }
        }
        return false;
    }

    private static Paragraph TokenParagraph(CodeBlock matched, string interior)
    {
        // Defense in depth: callers gate on the per-fence cap and
        // colorability before charging the pool, but this stays safe
        // standalone.
        if (matched.Tokens.Length > MaximumHighlightTokens
            || !HasColorableToken(matched))
        {
            return MonospaceParagraph(interior);
        }

        string display = interior;
        byte[] utf8 = Encoding.UTF8.GetBytes(display);
        byte[] raw = Encoding.UTF8.GetBytes(matched.Source);
        // Sparse CRLF remap: byte positions of each CR-in-CRLF in the
        // raw saved source; an offset shifts left by the count of
        // positions before it (binary search) — never an int per byte.
        var carriageReturns = new List<int>();
        for (int i = 0; i + 1 < raw.Length; i++)
        {
            if (raw[i] == (byte)'\r' && raw[i + 1] == (byte)'\n')
            {
                carriageReturns.Add(i);
            }
        }
        int Normalized(int rawOffset)
        {
            int index = carriageReturns.BinarySearch(rawOffset);
            return rawOffset - (index >= 0 ? index : ~index);
        }
        var paragraph = new Paragraph
        {
            Padding = new Thickness(8),
        };
        paragraph.SetResourceReference(TextElement.FontFamilyProperty, CodeFontKey);
        paragraph.SetResourceReference(Block.BackgroundProperty, "Slate.RaisedSurfaceBrush");

        int cursor = 0;
        foreach (SyntaxToken token in matched.Tokens)
        {
            int rawStart = Math.Min((int)token.StartByte, raw.Length);
            int rawEnd = Math.Min((int)token.EndByte, raw.Length);
            int start = Math.Clamp(Normalized(rawStart), cursor, utf8.Length);
            int end = Math.Clamp(Normalized(rawEnd), start, utf8.Length);
            if (start > cursor)
            {
                paragraph.Inlines.Add(
                    new Run(Encoding.UTF8.GetString(utf8, cursor, start - cursor)));
            }
            if (end > start)
            {
                var run = new Run(Encoding.UTF8.GetString(utf8, start, end - start));
                if (TokenBrushKey(token.Kind) is { } key)
                {
                    run.SetResourceReference(TextElement.ForegroundProperty, key);
                }
                paragraph.Inlines.Add(run);
            }
            cursor = end;
        }
        if (cursor < utf8.Length)
        {
            paragraph.Inlines.Add(
                new Run(Encoding.UTF8.GetString(utf8, cursor, utf8.Length - cursor)));
        }
        return paragraph;
    }

    /// <summary>
    /// Token kind → theme brush key (mac `CodeTokenTheme` parity, APCA
    /// gated in `ThemeTokenContrastTests`). Null keeps the default text
    /// brush: identifier/operator/other match mac's label-color rule,
    /// and `function` gets its OWN gated color rather than mac's
    /// accent — accent/raised is the recorded #1051 near-miss.
    /// </summary>
    private static string? TokenBrushKey(TokenKind kind) => kind switch
    {
        TokenKind.Keyword => "Slate.CodeKeywordBrush",
        TokenKind.String => "Slate.CodeStringBrush",
        TokenKind.Number => "Slate.CodeNumberBrush",
        TokenKind.Comment => "Slate.CodeCommentBrush",
        TokenKind.Type => "Slate.CodeTypeBrush",
        TokenKind.Function => "Slate.CodeFunctionBrush",
        TokenKind.Punctuation => "Slate.SecondaryTextBrush",
        _ => null,
    };

    /// <summary>
    /// W3-3 diagram block: the canonical SVG artifact rendered through
    /// the W2-3 hardened Svg.Skia path, with the CORE structured
    /// description as the entire AT surface (mac contract). The fence
    /// matches its pipeline <see cref="DiagramBlock"/> by byte
    /// containment; a live-buffer drift miss degrades to
    /// source-in-range (mac's unmatched fallback — never a fabricated
    /// failure status). Every failure branch keeps the source IN the
    /// text range and appends a zero-size focusable element carrying
    /// the description, so Tab and object navigation always speak the
    /// canonical content (the W3-2 round-4 lesson applied at design
    /// time).
    /// </summary>
    private static Block DiagramBlockElement(
        ReadingBlockKind.Diagram diagram,
        ReadingBlock block,
        IReadOnlyList<DiagramBlock> diagramBlocks,
        ReadingListBuildContext context)
    {
        string fallbackSource = diagram.Interior.TrimEnd('\n', '\r');
        // #1708: the fenced source a rendered diagram's copy carries, kept on
        // every diagram paragraph so a completion in place has it.
        string fence = block.Source.TrimEnd('\n', '\r');

        // WB-20 (#1317): a fence the last diagram stage landed builds
        // complete, in that outcome's shape, with no decode here; a fence
        // an artifact matches (the test overloads) resolves now.
        DiagramBlock? artifact = null;
        DiagramOutcome? outcome = null;
        if (context.LandedDiagrams.FirstOrDefault(candidate =>
                ArtifactMatches(candidate.Artifact, diagram, block)) is { } landed)
        {
            artifact = landed.Artifact;
            outcome = landed.Outcome;
            context.MatchedLandedDiagrams.Add(landed);
            // A landed visual still draws from the projection-wide pool, as
            // its decode did: the fences the stage resolves get what is left.
            if (outcome is DiagramOutcome.Rendered && artifact.Svg is { Length: > 0 } landedSvg)
            {
                context.RemainingDiagramRenderBytes =
                    Math.Max(0, context.RemainingDiagramRenderBytes - landedSvg.Length);
            }
        }
        else if (diagramBlocks.FirstOrDefault(candidate =>
                     ArtifactMatches(candidate, diagram, block)) is { } matched)
        {
            artifact = matched;
            int remaining = context.RemainingDiagramRenderBytes;
            outcome = ResolveDiagramOutcome(matched, ref remaining);
            context.RemainingDiagramRenderBytes = remaining;
        }

        switch (outcome)
        {
            case DiagramOutcome.Rendered rendered:
                {
                    var paragraph = new Paragraph();
                    ReadingSemantics.MarkDiagramFence(paragraph, fence);
                    ReadingSemantics.MarkDiagramSource(paragraph, fallbackSource);
                    ApplyRenderedShape(
                        paragraph,
                        new ReadingDiagramElement(rendered.Description, artifact!.Source),
                        rendered);
                    return paragraph;
                }
            case DiagramOutcome.Failed failed:
                {
                    var paragraph = new Paragraph();
                    ReadingSemantics.MarkDiagramFence(paragraph, fence);
                    ReadingSemantics.MarkDiagramSource(paragraph, fallbackSource);
                    ApplyFailureShape(
                        paragraph,
                        new ReadingDiagramElement(failed.Description, artifact!.Source),
                        failed,
                        fallbackSource);
                    return paragraph;
                }
        }

        // Mac's unmatched fallback: raw source, no fabricated status. The
        // landing announcement carries the source — the math unmatched
        // precedent.
        Paragraph sourceParagraph = MonospaceParagraph(fallbackSource);
        ReadingSemantics.MarkDiagramBlock(sourceParagraph, fallbackSource);
        ReadingSemantics.MarkDiagramFence(sourceParagraph, fence);
        // Plan 47 CB-20b: what the source chord speaks, on every diagram
        // paragraph, the unmatched one with no element included.
        ReadingSemantics.MarkDiagramSource(sourceParagraph, fallbackSource);
        if (context.DiagramsPending)
        {
            // Pending (WB-20): the source stays IN the text range, where caret
            // reading and the TextPattern reach it, and a zero-size focusable
            // placeholder is named "Diagram, rendering" (WD11) until the stage
            // completes it in place — the math coverage-gap shape. #1708
            // (CB-20; the owner's answer to Call 1, "Before the source"): the
            // name, as a hidden run, and the placeholder stand on a line of
            // their own above the source, so line reading speaks the name.
            Inline source = sourceParagraph.Inlines.FirstInline;
            sourceParagraph.Inlines.InsertBefore(source, SpeechRun(PendingDiagramName));
            var placeholder = new ReadingDiagramElement(PendingDiagramName, fallbackSource);
            // As tall as a caret in the source's text, with no width, so a
            // caret just after it is drawn as tall as on the lines below,
            // where an empty one draws a sliver of a point (#1708, the diff
            // red team's B1).
            placeholder.SetBinding(FrameworkElement.HeightProperty, CaretHeightOf(source));
            sourceParagraph.Inlines.InsertBefore(source, new InlineUIContainer(placeholder));
            sourceParagraph.Inlines.InsertBefore(source, new LineBreak());
            string key = block.ByteStart.ToString(System.Globalization.CultureInfo.InvariantCulture);
            ReadingSemantics.MarkDiagramPending(sourceParagraph, key);
            context.PendingDiagrams.Add(new PendingFence(key, block, fallbackSource));
        }
        return sourceParagraph;
    }

    /// <summary>The placeholder's name while its diagram renders (WD11).</summary>
    internal const string PendingDiagramName = "Diagram, rendering";

    /// <summary>A diagram's name when core gives none: the mac's defensive
    /// fallback. Core builds a diagram block for a <c>mermaid</c> fence only
    /// (<c>reading.rs</c>, the fence's language), so it names every diagram
    /// the reading view holds.</summary>
    internal const string FallbackDiagramName = "Mermaid diagram.";

    /// <summary>Whether <paramref name="artifact"/> is the canonical
    /// content of this fence: byte containment, then LIVE-source coherence
    /// (the W3-4/W3-2 lesson) — the reading block is parsed from the live
    /// buffer, the artifact from the SAVED file, and a same-position unsaved
    /// edit keeps byte containment. Diagram fences are code-shaped, so the
    /// code precedent applies: LF-normalized interior equality.</summary>
    internal static bool ArtifactMatches(
        DiagramBlock artifact, ReadingBlockKind.Diagram diagram, ReadingBlock block)
    {
        if (artifact.ByteOffset < block.ByteStart || artifact.ByteOffset >= block.ByteEnd)
        {
            return false;
        }
        string normalized = artifact.Source.Replace("\r\n", "\n");
        return string.Equals(normalized, diagram.Interior, StringComparison.Ordinal)
            || string.Equals(normalized, diagram.Interior + "\n", StringComparison.Ordinal)
            || string.Equals(normalized + "\n", diagram.Interior, StringComparison.Ordinal);
    }

    /// <summary>
    /// What a fence becomes (WB-20, #1317): <paramref name="matched"/>'s
    /// status resolved, its SVG decoded under the per-diagram cap and the
    /// projection-wide pool (<paramref name="remainingDiagramRenderBytes"/>,
    /// charged on entry — a failed decode spent the work too), the visual
    /// frozen so it can cross from the diagram stage's worker to the
    /// dispatcher. Core's "busy" and "starting" refusals, its time-outs
    /// ("diagram" and "note", #2152), and the host's "image-busy" decode are
    /// transient: shown, never remembered, retried by the next refresh.
    /// </summary>
    internal static DiagramOutcome ResolveDiagramOutcome(
        DiagramBlock? matched, ref int remainingDiagramRenderBytes)
    {
        if (matched is null)
        {
            return new DiagramOutcome.Unmatched();
        }

        // The description is the entire primary AT surface — verbatim core
        // content, never composed; "Mermaid diagram." is the mac defensive
        // fallback for an empty artifact.
        string description = matched.StructuredDescription.Trim();
        if (description.Length == 0)
        {
            description = FallbackDiagramName;
        }
        // Landing text: trailing period stripped so the canonical
        // vocabulary's own punctuation composes ("…3 steps, diagram.").
        string landing = description.TrimEnd('.');

        switch (matched.RenderStatus)
        {
            case DiagramRenderStatus.UnsupportedDialect unsupported:
                return new DiagramOutcome.Failed(
                    description, landing, "Diagram dialect not supported", unsupported.Reason,
                    Transient: false);
            case DiagramRenderStatus.RenderFailed failed:
                return new DiagramOutcome.Failed(
                    description, landing, "Diagram could not be rendered", failed.Message,
                    Transient: string.Equals(
                            failed.Message, CoreDiagramBusyMessage, StringComparison.Ordinal)
                        || string.Equals(
                            failed.Message, CoreDiagramStartingMessage, StringComparison.Ordinal)
                        || string.Equals(
                            failed.Message, CoreDiagramTimedOutMessage, StringComparison.Ordinal)
                        || string.Equals(
                            failed.Message, CoreNoteTimedOutMessage, StringComparison.Ordinal));
        }
        if (matched.Svg is not { Length: > 0 } svg)
        {
            // Mac audit #254 L1: Ok status with nil OR EMPTY bytes routes to
            // the decode-failure fallback.
            return new DiagramOutcome.Failed(
                description, landing, "Diagram could not be rendered",
                "diagram rendered but image could not be decoded", Transient: false);
        }
        // Host visual budgets (the W3-2 round-7 shape): core bounds the
        // RENDERER's work, not the host decoder's — per-diagram SVG cap plus
        // the projection-wide pool, charged on entry. Over-budget keeps the
        // description and source; only the visual degrades.
        if (svg.Length > MaximumRenderedDiagramSvgBytes || svg.Length > remainingDiagramRenderBytes)
        {
            // Pool-dependent, so never remembered: the next projection's pool
            // may hold room for it.
            return new DiagramOutcome.Failed(
                description, landing, "Diagram could not be rendered",
                "diagram image exceeds the display budget", Transient: true);
        }
        remainingDiagramRenderBytes -= svg.Length;
        DiagramRenderProbeForTests?.Invoke(svg.Length);
        System.Windows.Media.ImageSource? visual = EditorInteractionCoordinator.DecodeImage(
            svg, "image/svg+xml", out string? decodeFailure);
        if (visual is null)
        {
            // A decode past its budget, refused at the cap, or refused for
            // its cost, says so in core's sentence (#1581, #1610).
            return new DiagramOutcome.Failed(
                description, landing, "Diagram could not be rendered",
                decodeFailure ?? "diagram rendered but image could not be decoded",
                Transient: string.Equals(
                    decodeFailure,
                    EditorInteractionCoordinator.SvgDecodeBusyMessage,
                    StringComparison.Ordinal));
        }
        if (visual.CanFreeze)
        {
            visual.Freeze();
        }
        return new DiagramOutcome.Rendered(description, landing, visual);
    }

    /// <summary>Core's per-diagram render budget in seconds
    /// (<c>MAX_RENDER_TIME_PER_DIAGRAM</c>, diagram.rs), which names it in
    /// the "busy" and "diagram" sentences.</summary>
    internal const ulong CoreDiagramRenderBudgetSeconds = 5;

    private static string? s_coreDiagramBusyMessage;

    /// <summary>Core's sentence for a render refused while earlier renders
    /// still run past their budget (#1632): a refusal, not a failure of
    /// this diagram, so it is never remembered. Read once.</summary>
    internal static string CoreDiagramBusyMessage =>
        s_coreDiagramBusyMessage ??= SlateUniffiMethods.RenderTimeExceededMessage(
            "busy", CoreDiagramRenderBudgetSeconds);

    /// <summary>Core's renderer warm-up budget in seconds
    /// (<c>MAX_RENDERER_WARM_UP_TIME</c>, diagram.rs), which names it in
    /// the "starting" sentence.</summary>
    internal const ulong CoreRendererWarmUpBudgetSeconds = 30;

    private static string? s_coreDiagramStartingMessage;

    /// <summary>Core's sentence for a render refused while its renderer's
    /// one-time warm-up still runs past its budget (#2131): a refusal, not a
    /// failure of this diagram, so it is never remembered. Read once.</summary>
    internal static string CoreDiagramStartingMessage =>
        s_coreDiagramStartingMessage ??= SlateUniffiMethods.RenderTimeExceededMessage(
            "starting", CoreRendererWarmUpBudgetSeconds);

    private static string? s_coreDiagramTimedOutMessage;

    /// <summary>Core's sentence for a render its per-diagram budget stopped
    /// (#2152): a slow machine can stop a trivial diagram, so it is never
    /// remembered, and the next refresh renders it again. Read once.</summary>
    internal static string CoreDiagramTimedOutMessage =>
        s_coreDiagramTimedOutMessage ??= SlateUniffiMethods.RenderTimeExceededMessage(
            "diagram", CoreDiagramRenderBudgetSeconds);

    /// <summary>Core's per-note render budget in seconds
    /// (<c>MAX_RENDER_TIME_PER_NOTE</c>, diagram.rs), which names it in the
    /// "note" sentence.</summary>
    internal const ulong CoreNoteRenderBudgetSeconds = 20;

    private static string? s_coreNoteTimedOutMessage;

    /// <summary>Core's sentence for a render the note's budget stopped or left
    /// no time to start (#2152): transient as the per-diagram time-out is.
    /// Read once.</summary>
    internal static string CoreNoteTimedOutMessage =>
        s_coreNoteTimedOutMessage ??= SlateUniffiMethods.RenderTimeExceededMessage(
            "note", CoreNoteRenderBudgetSeconds);

    /// <summary>Main's rendered shape around <paramref name="element"/>
    /// (WB-20, #1317), for a fresh build and for the in-place completion:
    /// the paragraph holds only the element's container, centred, with the
    /// pending source's padding, background and font cleared.</summary>
    internal static void ApplyRenderedShape(
        Paragraph paragraph, ReadingDiagramElement element, DiagramOutcome.Rendered rendered)
    {
        element.Complete(rendered.Description, rendered.Visual);
        element.Margin = new Thickness(0, 4, 0, 4);
        InlineUIContainer container = ContainerOf(paragraph, element);
        foreach (Inline inline in paragraph.Inlines.ToList())
        {
            if (!ReferenceEquals(inline, container))
            {
                paragraph.Inlines.Remove(inline);
            }
        }
        paragraph.TextAlignment = TextAlignment.Center;
        paragraph.ClearValue(Block.PaddingProperty);
        paragraph.ClearValue(Block.BackgroundProperty);
        paragraph.ClearValue(TextElement.FontFamilyProperty);
        // #1708 (CB-20): the description in range before the element, on its
        // line, so line reading speaks it (#1595's shape for math); the
        // element leaves the run room there. A copy carries the fence.
        string speech = OneLine(rendered.Description);
        paragraph.Inlines.InsertBefore(container, SpeechRun(speech));
        element.LineReserve = SpeechRunReserve(speech);
        element.SetBinding(FrameworkElement.MinHeightProperty, CaretHeightOf(paragraph));
        if (ReadingSemantics.DiagramFenceOf(paragraph) is { } fence)
        {
            ReadingSemantics.MarkCopyText(paragraph, fence);
        }
        ReadingSemantics.MarkDiagramBlock(paragraph, rendered.Landing);
    }

    /// <summary>Main's failure shape around <paramref name="element"/>
    /// (WB-20, #1317): header, reason, then the full source — all IN the
    /// text range — before the zero-size focusable element, so the
    /// description stays Tab-reachable. The element's container is kept
    /// (the same object a reader may be on). Returns the source run, or
    /// null for an empty source.</summary>
    internal static Run? ApplyFailureShape(
        Paragraph paragraph,
        ReadingDiagramElement element,
        DiagramOutcome.Failed failed,
        string source)
    {
        element.Complete(failed.Description, null);
        // #1708: a failed diagram shows its text, so a copy carries it as
        // shown, and the zero-size element needs no room on its line.
        element.LineReserve = 0;
        element.ClearValue(FrameworkElement.MinHeightProperty);
        ReadingSemantics.ClearCopyText(paragraph);
        InlineUIContainer container = ContainerOf(paragraph, element);
        foreach (Inline inline in paragraph.Inlines.ToList())
        {
            if (!ReferenceEquals(inline, container))
            {
                paragraph.Inlines.Remove(inline);
            }
        }
        paragraph.ClearValue(Block.TextAlignmentProperty);
        paragraph.ClearValue(TextElement.FontFamilyProperty);
        paragraph.Padding = new Thickness(8);
        paragraph.SetResourceReference(Block.BackgroundProperty, "Slate.RaisedSurfaceBrush");
        paragraph.Inlines.InsertBefore(container, new Run(failed.Header)
        {
            FontWeight = FontWeights.SemiBold,
        });
        if (failed.Reason.Length > 0)
        {
            paragraph.Inlines.InsertBefore(container, new LineBreak());
            paragraph.Inlines.InsertBefore(container, new Run(failed.Reason));
        }
        Run? sourceRun = null;
        if (source.Length > 0)
        {
            paragraph.Inlines.InsertBefore(container, new LineBreak());
            sourceRun = new Run(source);
            sourceRun.SetResourceReference(TextElement.FontFamilyProperty, CodeFontKey);
            paragraph.Inlines.InsertBefore(container, sourceRun);
        }
        ReadingSemantics.MarkDiagramBlock(paragraph, failed.Landing);
        return sourceRun;
    }

    /// <summary>The container holding <paramref name="element"/> in
    /// <paramref name="paragraph"/>, appended when the element is fresh.</summary>
    private static InlineUIContainer ContainerOf(Paragraph paragraph, ReadingDiagramElement element)
    {
        if (element.Parent is InlineUIContainer existing
            && ReferenceEquals(existing.Parent, paragraph))
        {
            return existing;
        }
        var container = new InlineUIContainer(element);
        paragraph.Inlines.Add(container);
        return container;
    }

    /// <summary>Host visual cap per diagram (W3-3): core's budgets
    /// bound the mermaid renderer, but Svg.Skia decode + raster work
    /// scales with the SVG too. Real diagram SVGs are tens of
    /// kilobytes; over-cap diagrams keep description and source —
    /// only the visual degrades.</summary>
    internal const int MaximumRenderedDiagramSvgBytes = 512 * 1024;

    /// <summary>The projection-wide pool the per-diagram cap draws
    /// from (see
    /// <see cref="ReadingListBuildContext.RemainingDiagramRenderBytes"/>)
    /// — the exact shape of <see cref="ProjectionMathRenderByteBudget"/>:
    /// four maximal diagrams, or dozens of ordinary ones.</summary>
    internal const int ProjectionDiagramRenderByteBudget = 2 * 1024 * 1024;

    /// <summary>Budget override so the pool-exhaustion test doesn't
    /// need megabytes of fixtures. Null in production.</summary>
    internal static int? ProjectionDiagramRenderByteBudgetOverrideForTests;

    /// <summary>Projection-wide DECODED-pixel pool for embed images
    /// (W3-5 round 5): ~16 MP ≈ 64 MB of BGRA surfaces — a dozen
    /// maximum-dimension images or hundreds of ordinary ones. The
    /// per-image dimension cap (1120 px, DecodeImage) bounds the
    /// transient overshoot of the one decode that discovers
    /// exhaustion.</summary>
    internal const long ProjectionEmbedDecodedPixelBudget = 16_000_000;

    /// <summary>Budget override for the pixel-pool tests. Null in
    /// production.</summary>
    internal static long? ProjectionEmbedDecodedPixelBudgetOverrideForTests;

    /// <summary>Fires with the embed key whenever the image decoder
    /// is entered — the pin that duplicate occurrences share one
    /// decode and over-budget images never allocate.</summary>
    internal static Action<string>? EmbedImageDecodeProbeForTests;

    /// <summary>Fires with the SVG byte length whenever the Svg.Skia
    /// decode path is entered — the pin that degraded or over-budget
    /// artifacts never reach it.</summary>
    internal static Action<int>? DiagramRenderProbeForTests;

    private static Paragraph MonospaceParagraph(string text)
    {
        var run = new Run(text);
        var paragraph = new Paragraph(run)
        {
            Padding = new Thickness(8),
        };
        paragraph.SetResourceReference(TextElement.FontFamilyProperty, CodeFontKey);
        paragraph.SetResourceReference(Block.BackgroundProperty, "Slate.RaisedSurfaceBrush");
        return paragraph;
    }

    private static Block TableBlock(ReadingBlock block)
    {
        // The table stays IN-RANGE for linear reading (G23: embedded
        // objects blank say-all); Enter at the caret opens the SAME
        // source on the W4-1 grid substrate, which is where the §8.7
        // powers (headers on entry, cell nav, sort, type-ahead) live.
        ReadingTableCells? cells = SlateUniffiMethods.ReadingTableCells(block.Source);
        var table = new WpfTable();
        var group = new TableRowGroup();
        table.RowGroups.Add(group);

        if (cells is null || (cells.Header.Length == 0 && cells.Rows.Length == 0))
        {
            // Degenerate: no grid destination — Enter must fall
            // through, not open an empty window.
            ReadingSemantics.MarkTable(table);
            group.Rows.Add(Row(new[] { block.Source }, header: false));
            return table;
        }
        ReadingSemantics.MarkTable(table, block.Source);

        int columns = Math.Max(
            cells.Header.Length,
            cells.Rows.Length == 0 ? 1 : cells.Rows.Max(r => r.Length));
        for (int i = 0; i < columns; i++)
        {
            table.Columns.Add(new TableColumn());
        }
        if (cells.Header.Length > 0)
        {
            group.Rows.Add(Row(cells.Header, header: true));
        }
        foreach (string[] row in cells.Rows)
        {
            group.Rows.Add(Row(row, header: false));
        }
        return table;
    }

    private static TableRow Row(IEnumerable<string> cells, bool header)
    {
        var row = new TableRow();
        foreach (string cell in cells)
        {
            var paragraph = new Paragraph(new Run(cell));
            if (header)
            {
                paragraph.FontWeight = FontWeights.SemiBold;
            }
            row.Cells.Add(new TableCell(paragraph) { Padding = new Thickness(6, 2, 6, 2) });
        }
        return row;
    }

    /// <summary>
    /// The embed card (W3-5, #598/#511 parity): a <see cref="Section"/>
    /// whose content lives IN the document text range — the W3-1 spike
    /// measured <c>BlockUIContainer</c> content as silently absent from
    /// say-all, and an embed a reader cannot hear is a correctness
    /// failure. The header carries the mac EmbedView name shape, the
    /// "Jump to source" button keeps the W3-1 activation contract
    /// (string Tag through the surface's click router), and the body
    /// renders the CORE-resolved content: text with nested embeds
    /// spliced as header-only child cards (mac renders nested cards
    /// collapsed by default; Windows renders exactly that initial
    /// state, with activation opening the source — recorded
    /// divergence: no in-place nested expansion), images through the
    /// hardened decode path, and unresolved shapes with mac's exact
    /// strings. A null artifact (per-key degraded fetch) is a
    /// header-only card that still activates — never a dead block.
    /// </summary>
    /// <summary>The `.base` embed card body (contract C10): summary,
    /// counts, warnings, and the read-only hint — mac's embed hint
    /// wording verbatim. An execute failure says so; it never renders
    /// as an empty base.</summary>
    private static void AppendBaseEmbedBody(
        Section section, BaseEmbedProjection projection)
    {
        if (projection.ExecuteError is { Length: > 0 } error)
        {
            section.Blocks.Add(EmbedBodyParagraph(
                $"This base could not be executed: {error}"));
            return;
        }
        if (projection.AudioSummary.Length > 0)
        {
            section.Blocks.Add(EmbedBodyParagraph(projection.AudioSummary));
        }
        section.Blocks.Add(EmbedBodyParagraph(
            $"{projection.ShownCount} of {projection.TotalCount} results."));
        foreach (string warning in projection.Warnings)
        {
            section.Blocks.Add(EmbedBodyParagraph(warning));
        }
        if (projection.ViewError is { Length: > 0 } viewError)
        {
            section.Blocks.Add(EmbedBodyParagraph(viewError));
        }
        section.Blocks.Add(EmbedBodyParagraph(
            "read-only in embeds — open the base file in a tab to edit"));
    }

    private static Block EmbedCard(
        string key,
        ReadingEmbedArtifact? artifact,
        ReadingBlock block,
        IReadOnlyList<OutgoingLink> records,
        ReadingListBuildContext context)
    {
        // PER-OCCURRENCE alt (field, 2026-07-30): the artifact's alt
        // follows mac's last-record-wins rule, so an aliased and an
        // alias-less occurrence of the SAME image key shared one alt
        // and both titled with the filename. The card's own block
        // knows its own record — its authored alias wins here, fixing
        // the deferral mac documented rather than porting it. Found, the
        // record's alias wins even when there is none (#1278 round 4, the
        // realized-surface witness): an alias-less occurrence BEFORE an
        // aliased one fell back to the shared last-record alt and was
        // titled with the other occurrence's alias. The shared alt is only
        // the fallback for a card whose record is not in the snapshot.
        string? occurrenceAlt = null;
        bool ownRecord = false;
        foreach (OutgoingLink record in records)
        {
            if (record.IsEmbed
                && record.SpanStart >= block.ByteStart
                && record.SpanEnd <= block.ByteEnd)
            {
                occurrenceAlt = record.DisplayText;
                ownRecord = true;
            }
        }
        var section = new Section
        {
            Padding = new Thickness(10, 6, 10, 6),
        };
        section.SetResourceReference(Block.BackgroundProperty, "Slate.RaisedSurfaceBrush");

        EmbedResolution? resolution = artifact?.Resolution?.Resolution;
        // The mac EmbedView name shapes, in core's words (#1278): a resolved
        // card's header IS core's title for what it resolved to — the same
        // title the Ctrl+E preview speaks — so a reading landing on it
        // (ReadingNavLanded carries the header as its text) speaks no host
        // sentence. Only the two states that are not a card keep host copy:
        // a null resolution never claims a kind it cannot know (round 1
        // [medium]), and an unresolved embed says why in mac's words.
        string headerName = resolution switch
        {
            null => $"Embed: {key}",
            EmbedResolution.Unresolved unresolved => UnresolvedEmbedText(unresolved.Reason),
            // The base card names its real kind (contract C10) — the
            // FullNote resolution would otherwise title it as a note.
            EmbedResolution.FullNote when artifact is { BaseProjection: { } baseCard } =>
                SlateUniffiMethods.ResolvedEmbedTitle(new ResolvedEmbed.Base(baseCard.TargetPath)),
            // An image named by this occurrence's own alt keeps it (mac
            // audits #196/#198/#419).
            EmbedResolution.Image image => SlateUniffiMethods.ResolvedEmbedTitle(
                new ResolvedEmbed.Image(image.TargetPath, ownRecord ? occurrenceAlt : artifact?.Alt ?? image.Alt)),
            _ => SlateUniffiMethods.ResolvedEmbedTitle(ResolvedEmbeds.Of(resolution)!),
        };
        string headerSuffix = resolution is null
            ? string.Empty
            : EmbedHeaderAccessibilitySuffix(resolution);
        (string Path, string? AnchorKind, string? AnchorText)? jump =
            ResolvedJump(resolution);

        var header = new Paragraph
        {
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0),
        };
        header.Inlines.Add(new Run(headerName));
        header.Inlines.Add(new Run("  "));
        header.Inlines.Add(JumpToSourceLink(key, headerSuffix, jump));
        ReadingSemantics.MarkEmbedHeader(header, key);
        if (jump is { } headerJump)
        {
            ReadingSemantics.MarkEmbedJump(
                header, headerJump.Path, headerJump.AnchorKind, headerJump.AnchorText);
        }
        section.Blocks.Add(header);

        switch (resolution)
        {
            case EmbedResolution.FullNote when artifact is { BaseProjection: { } basePreview }:
                // W4-6 (#738, contract C10 / G28): a `.base` embed is a
                // LAYERED summary card, never a live grid inside the
                // FlowDocument (an embedded grid is blank in say-all).
                // Core's audio summary and counts stay in the text
                // range; the header's jump opens the real tab surface,
                // where the full grid lives. Recorded divergence D-15.
                AppendBaseEmbedBody(section, basePreview);
                break;
            case EmbedResolution.FullNote fullNote:
                AppendEmbedText(section, fullNote.Text, fullNote.Nested);
                break;
            case EmbedResolution.Section sectionResolution:
                AppendEmbedText(
                    section, sectionResolution.Text, sectionResolution.Nested);
                break;
            case EmbedResolution.Block blockResolution:
                AppendEmbedText(
                    section, blockResolution.Text, Array.Empty<NestedEmbed>());
                break;
            case EmbedResolution.Image image when artifact is { ImageBudgetRefused: true }:
                // The artifact resolved — the header keeps its true
                // image identity and destination; only the PAYLOAD was
                // refused by the note-wide budget, and the notice says
                // exactly that (never the decode-failure lie).
                section.Blocks.Add(EmbedBodyParagraph(
                    "Image not displayed: over this note's embedded-image "
                    + "budget. Open the source note to view it."));
                break;
            case EmbedResolution.Image image:
                AppendEmbedImage(section, image, key, headerName, context, artifact?.ImageDecode);
                break;
            case EmbedResolution.Unresolved:
                // The header name IS the mac unresolved string; the
                // AX suffix rides the button's HelpText. No body.
                break;
            case null:
                section.Blocks.Add(EmbedBodyParagraph(
                    "Embed preview unavailable. Activate to open the source."));
                break;
        }
        if (artifact?.Resolution is { Truncated: true })
        {
            section.Blocks.Add(EmbedBodyParagraph(
                "Preview truncated. Open the source note for the full content."));
        }

        ReadingSemantics.MarkEmbed(section, headerName);
        return section;
    }

    /// <summary>The mac visible unresolved strings, verbatim.</summary>
    private static string UnresolvedEmbedText(EmbedUnresolvedReason reason) =>
        reason switch
        {
            EmbedUnresolvedReason.TargetNotFound notFound =>
                $"Unresolved embed: {notFound.Target}",
            EmbedUnresolvedReason.HeadingNotFound heading =>
                $"Unresolved embed: {heading.TargetPath}#{heading.Heading}",
            EmbedUnresolvedReason.BlockNotFound block =>
                $"Unresolved embed: {block.TargetPath}^{block.BlockId}",
            EmbedUnresolvedReason.DepthLimitReached =>
                "Unresolved embed: depth limit reached.",
            EmbedUnresolvedReason.ReadError readError =>
                $"Unresolved embed: read error — {readError.Message}",
            _ => "Unresolved embed",
        };

    /// <summary>The mac AX-only explanatory suffixes, delivered as the
    /// Jump button's HelpText (on request, never in the reading
    /// flow).</summary>
    private static string EmbedHeaderAccessibilitySuffix(EmbedResolution resolution) =>
        resolution switch
        {
            EmbedResolution.Unresolved { Reason: EmbedUnresolvedReason.TargetNotFound } =>
                "The target note or attachment doesn't exist in this vault.",
            EmbedResolution.Unresolved { Reason: EmbedUnresolvedReason.HeadingNotFound } =>
                "The heading was not found in the target note.",
            EmbedResolution.Unresolved { Reason: EmbedUnresolvedReason.BlockNotFound } =>
                "The block anchor was not found in the target note.",
            EmbedResolution.Unresolved { Reason: EmbedUnresolvedReason.DepthLimitReached } =>
                "Further nested embeds inside this one are not rendered.",
            EmbedResolution.Unresolved { Reason: EmbedUnresolvedReason.ReadError } =>
                "Reading the target failed.",
            _ => string.Empty,
        };

    /// <summary>The destination core already resolved, when it did —
    /// the mac <c>openEmbedTarget(path)</c> route, and the only
    /// correct one for nested targets absent from the host's record
    /// snapshot (round 1 [high]).</summary>
    private static (string Path, string? AnchorKind, string? AnchorText)? ResolvedJump(
        EmbedResolution? resolution) =>
        resolution switch
        {
            EmbedResolution.FullNote fullNote => (fullNote.TargetPath, null, null),
            EmbedResolution.Section section =>
                (section.TargetPath, "heading", section.Heading),
            EmbedResolution.Block block => (block.TargetPath, "block", block.BlockId),
            EmbedResolution.Image image => (image.TargetPath, null, null),
            // Missing-ANCHOR reasons still name an existing file
            // (round 2 [high]): Jump opens it — top of file, no
            // anchor — instead of dead-ending a nested card on the
            // host's record snapshot. Record matching remains only
            // where core resolved NO path at all.
            EmbedResolution.Unresolved
            {
                Reason: EmbedUnresolvedReason.HeadingNotFound heading,
            } => (heading.TargetPath, null, null),
            EmbedResolution.Unresolved
            {
                Reason: EmbedUnresolvedReason.BlockNotFound block,
            } => (block.TargetPath, null, null),
            _ => null,
        };

    /// <summary>
    /// The card's Jump affordance is a <see cref="Hyperlink"/>, not a
    /// Button (field, 2026-07-30): a Button in an InlineUIContainer
    /// is an EMBEDDED OBJECT — blank in the text range, its Name
    /// suppressed during caret reading (the G23 mechanism) — so the
    /// caret heard a bare "button". A FlowDocument hyperlink is real
    /// in-range TEXT: the caret reads "Jump to source, link", Tab
    /// focuses it with the full Name, and Enter/click route exactly
    /// as reading links do.
    /// </summary>
    private static Hyperlink JumpToSourceLink(
        string key,
        string helpText,
        (string Path, string? AnchorKind, string? AnchorText)? jump)
    {
        var link = new Hyperlink(new Run("Jump to source"))
        {
            TextDecorations = TextDecorations.Underline,
            Tag = new ReadingInlineRunKind.Embed(key),
        };
        link.SetResourceReference(
            TextElement.ForegroundProperty, "Slate.AccentTextBrush");
        // A destination is REQUIRED: without NavigateUri NVDA
        // announces "Link has no apparent destination" (W3-1,
        // measured).
        Uri? destination = ReadingRouting.RoutingUri(
            new ReadingInlineRunKind.Embed(key));
        if (destination is not null)
        {
            link.NavigateUri = destination;
        }
        AutomationProperties.SetName(link, $"Jump to source: {key}");
        AutomationProperties.SetAutomationId(link, "ReadingBlockEmbed");
        if (helpText.Length > 0)
        {
            AutomationProperties.SetHelpText(link, helpText);
        }
        if (jump is { } resolved)
        {
            ReadingSemantics.MarkEmbedJump(
                link, resolved.Path, resolved.AnchorKind, resolved.AnchorText);
        }
        return link;
    }

    /// <summary>
    /// Body text with nested embeds spliced at their core-supplied
    /// byte offsets (the host never reconstructs embed grammar):
    /// plain-text paragraphs split on blank lines, and each nested
    /// embed as an indented header-only child card.
    /// </summary>
    private static void AppendEmbedText(
        Section section, string text, IReadOnlyList<NestedEmbed> nested)
    {
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(text);
        int cursor = 0;
        foreach (NestedEmbed child in nested.OrderBy(child => child.ByteOffsetInParent))
        {
            int start = (int)Math.Min(child.ByteOffsetInParent, (uint)utf8.Length);
            int end = (int)Math.Min(child.ByteEndInParent, (uint)utf8.Length);
            if (start > cursor)
            {
                AppendEmbedPlainText(
                    section,
                    System.Text.Encoding.UTF8.GetString(utf8, cursor, start - cursor));
            }
            section.Blocks.Add(NestedEmbedHeader(child));
            cursor = Math.Max(cursor, end);
        }
        if (cursor < utf8.Length)
        {
            AppendEmbedPlainText(
                section,
                System.Text.Encoding.UTF8.GetString(utf8, cursor, utf8.Length - cursor));
        }
    }

    private static void AppendEmbedPlainText(Section section, string text)
    {
        foreach (string group in text.Replace("\r\n", "\n").Split(
            "\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = group.Trim('\n');
            if (trimmed.Trim().Length == 0)
            {
                continue;
            }
            section.Blocks.Add(EmbedBodyParagraph(trimmed));
        }
    }

    private static Paragraph EmbedBodyParagraph(string text)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0, 2, 0, 2) };
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                paragraph.Inlines.Add(new LineBreak());
            }
            paragraph.Inlines.Add(new Run(lines[i]));
        }
        return paragraph;
    }

    /// <summary>A nested embed rendered in mac's initial (collapsed)
    /// state: the header line with its own Jump button — activation
    /// opens the nested source. Deeper resolutions (including the
    /// core depth-limit marker) surface through the header name.</summary>
    private static Paragraph NestedEmbedHeader(NestedEmbed child)
    {
        // The nested card's header is core's title too (#1278); only an
        // unresolved child says why in mac's words.
        string name = child.Resolution switch
        {
            EmbedResolution.Unresolved unresolved => UnresolvedEmbedText(unresolved.Reason),
            _ => SlateUniffiMethods.ResolvedEmbedTitle(ResolvedEmbeds.Of(child.Resolution)!),
        };
        (string Path, string? AnchorKind, string? AnchorText)? jump =
            ResolvedJump(child.Resolution);
        var paragraph = new Paragraph
        {
            Margin = new Thickness(24, 2, 0, 2),
            FontWeight = FontWeights.SemiBold,
        };
        paragraph.Inlines.Add(new Run(name));
        paragraph.Inlines.Add(new Run("  "));
        paragraph.Inlines.Add(JumpToSourceLink(
            child.RawTarget,
            EmbedHeaderAccessibilitySuffix(child.Resolution),
            jump));
        ReadingSemantics.MarkEmbedHeader(paragraph, child.RawTarget);
        if (jump is { } resolvedJump)
        {
            ReadingSemantics.MarkEmbedJump(
                paragraph, resolvedJump.Path, resolvedJump.AnchorKind,
                resolvedJump.AnchorText);
        }
        return paragraph;
    }

    /// <summary>Image embed body: the hardened decode path (8 MiB /
    /// 1120 px caps; the note-wide byte pool was charged at fetch),
    /// peer-suppressed like the diagram image — the header name IS
    /// the announcement (mac hides the image from AT). Decode failure
    /// shows mac's exact string. DECODED surfaces are bounded (round
    /// 5): one frozen ImageSource per key shared by every occurrence,
    /// drawing pixels from the projection pool — encoded-byte
    /// accounting alone let one small compressed image repeated
    /// across the block ceiling allocate gigabytes of surfaces.</summary>
    /// <param name="decodedOffTheDispatcher">#1634: an SVG's decode, done
    /// with its resolution on the refresh's worker; the build only places
    /// it. Null where the build decodes itself: a raster, or a build with
    /// no fetch behind it.</param>
    private static void AppendEmbedImage(
        Section section,
        EmbedResolution.Image image,
        string key,
        string name,
        ReadingListBuildContext context,
        ReadingEmbedImageDecode? decodedOffTheDispatcher)
    {
        if (!context.DecodedEmbedImages.TryGetValue(key, out var outcome))
        {
            if (decodedOffTheDispatcher is { } done)
            {
                // The worker admitted or refused it against the shared pool,
                // whose spent pixels the build started with: never charged
                // twice, never refused for its own reservation.
                outcome = done.BudgetRefused
                    ? (null, true, null)
                    : (done.Source, false, done.Source is null ? done.FailureReason : null);
            }
            else if (context.RemainingEmbedDecodedPixels <= 0)
            {
                outcome = (null, true, null);
            }
            else
            {
                EmbedImageDecodeProbeForTests?.Invoke(key);
                System.Windows.Media.ImageSource? decoded = EditorInteractionCoordinator.DecodeImage(
                    image.Bytes, image.Mime, out string? decodeFailure);
                if (decoded is null)
                {
                    outcome = (null, false, decodeFailure);
                }
                else
                {
                    long pixels =
                        decoded is System.Windows.Media.Imaging.BitmapSource bitmap
                            ? (long)bitmap.PixelWidth * bitmap.PixelHeight
                            // Non-bitmap sources cannot report
                            // dimensions; charge the decode cap
                            // conservatively.
                            : 1120L * 1120L;
                    if (pixels > context.RemainingEmbedDecodedPixels)
                    {
                        // Exhaustion discovered (round 6): DRAIN the
                        // pool — every later image refuses pre-decode
                        // — and memoize the refusal, so this is the
                        // projection's LAST decode. The discovering
                        // surface is discarded unreferenced, bounded
                        // by the per-image dimension cap.
                        context.RemainingEmbedDecodedPixels = 0;
                        outcome = (null, true, null);
                    }
                    else
                    {
                        context.RemainingEmbedDecodedPixels -= pixels;
                        outcome = (decoded, false, null);
                    }
                }
            }
            context.DecodedEmbedImages[key] = outcome;
        }
        if (outcome.Source is null)
        {
            section.Blocks.Add(EmbedBodyParagraph(
                outcome.BudgetRefused
                    ? "Image not displayed: over this note's embedded-image "
                        + "budget. Open the source note to view it."
                    : outcome.FailureReason
                        ?? $"Could not decode image. MIME: {image.Mime}. "
                            + "The file may be corrupt or an unsupported codec."));
            return;
        }
        var visual = new ReadingDiagramImage
        {
            Source = outcome.Source,
            Stretch = System.Windows.Media.Stretch.Uniform,
            // Never upscale (owner call, field pass 3 2026-07-31):
            // natural size, downscale-only to fit — Obsidian's
            // behavior, a recorded divergence (G26) from mac's
            // scaledToFit, which stretches small images up to the full
            // column width (EmbedView.swift .resizable().scaledToFit()
            // .frame(maxWidth: .infinity)). The 2026-07-30 Both call
            // was made against a 2x2 test fixture whose NATURAL size
            // was invisible; a real image at natural size is the
            // wanted rendering.
            StretchDirection = StretchDirection.DownOnly,
            MaxHeight = 600,
        };
        // #1708 (CB-20; the owner's answer to Call 4, "Fix it in CB-20"): an
        // image alone in a block read "blank" in line reading. Its line holds
        // its name, core's title for it (the card header's), as a hidden run
        // before the image, which leaves the run room on their line. Centred
        // with no margin, where the block put it (measured against main).
        string speech = OneLine(name);
        visual.LineReserve = SpeechRunReserve(speech);
        var paragraph = new Paragraph { Margin = new Thickness(0), TextAlignment = TextAlignment.Center };
        paragraph.Inlines.Add(SpeechRun(speech));
        paragraph.Inlines.Add(new InlineUIContainer(visual));
        visual.SetBinding(FrameworkElement.MinHeightProperty, CaretHeightOf(paragraph));
        section.Blocks.Add(paragraph);
    }

    private static Paragraph InlineParagraph(
        ReadingBlockInlines inlines,
        (ulong Start, ulong End)? taskRange)
    {
        var paragraph = new Paragraph();
        ReadingInlineSegment? segment = inlines.Segments.FirstOrDefault();
        if (segment is null)
        {
            return paragraph;
        }

        if (taskRange is { } range)
        {
            var box = new CheckBox
            {
                IsChecked = segment.TaskCompleted ?? false,
                // The stamped source range is how activation finds the
                // core TaskItem (checkbox byte within the block — the
                // same positional rule mac's taskRow applies by line).
                // The checkbox itself never holds state: the surface
                // reverts WPF's optimistic flip and routes the toggle
                // through the SAME core task command the editor and
                // Tasks panel use; the re-projection renders the
                // outcome. STRING-encoded because WPF text machinery
                // may XamlWriter-serialize document content, and
                // generic payloads (ValueTuple) make it throw — the
                // 2026-07-26 field root cause.
                Tag = ReadingSemantics.EncodeTaskRange(range.Start, range.End),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            };
            AutomationProperties.SetName(box, ReadingRunText(segment, 0, segment.Content.Length));
            paragraph.Inlines.Add(new InlineUIContainer(box));
        }

        paragraph.Inlines.AddRange(SegmentInlines(segment));
        return paragraph;
    }

    /// <summary>A segment's runs as inlines, core's runs in core's order (a
    /// callout's title takes them into its own line, plan 47 CB-26).</summary>
    private static List<Inline> SegmentInlines(ReadingInlineSegment segment)
    {
        var inlines = new List<Inline>();
        byte[] utf8 = Encoding.UTF8.GetBytes(segment.Content);
        foreach (ReadingInlineRun run in segment.Runs)
        {
            int start = (int)run.Start;
            int length = (int)(run.End - run.Start);
            if (start < 0 || length <= 0 || start + length > utf8.Length)
            {
                continue;
            }
            inlines.Add(BuildInline(Encoding.UTF8.GetString(utf8, start, length), run));
        }
        return inlines;
    }

    private static string ReadingRunText(ReadingInlineSegment segment, int start, int end)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(segment.Content);
        int clampedEnd = Math.Min(end, utf8.Length);
        return start >= clampedEnd
            ? string.Empty
            : Encoding.UTF8.GetString(utf8, start, clampedEnd - start);
    }

    private static Inline BuildInline(string text, ReadingInlineRun run)
    {
        var body = new Run(text);
        ApplyStyles(body, run.Styles);

        Inline inline = run.Kind is ReadingInlineRunKind.Text
            ? body
            : Activatable(body, run.Kind);

        // §10.3: per-run accessible text is core's string, stamped via
        // the host AX mechanism — never composed here.
        if (run.AxText is { Length: > 0 } axText)
        {
            AutomationProperties.SetHelpText(inline, axText);
        }
        return inline;
    }

    private static void ApplyStyles(Run body, ReadingInlineStyle[] styles)
    {
        foreach (ReadingInlineStyle style in styles)
        {
            switch (style)
            {
                case ReadingInlineStyle.Emphasis:
                    body.FontStyle = FontStyles.Italic;
                    break;
                case ReadingInlineStyle.Strong:
                    body.FontWeight = FontWeights.Bold;
                    break;
                case ReadingInlineStyle.Strikethrough:
                    body.TextDecorations = TextDecorations.Strikethrough;
                    break;
                case ReadingInlineStyle.InlineCode:
                    body.SetResourceReference(TextElement.FontFamilyProperty, CodeFontKey);
                    body.SetResourceReference(TextElement.ForegroundProperty, "Slate.EditorCodeBrush");
                    break;
            }
        }
    }

    /// <summary>
    /// Every activatable run: accent (or warning) token PLUS underline —
    /// the affordance is never colour-only (WCAG 1.4.1). Unresolved
    /// wikilinks take <c>Slate.WarningBrush</c> — the #849 distinction,
    /// a state, not an error.
    /// </summary>
    private static Inline Activatable(Run body, ReadingInlineRunKind kind)
    {
        var link = new Hyperlink(body)
        {
            TextDecorations = TextDecorations.Underline,
            Tag = kind,
        };
        link.SetResourceReference(
            TextElement.ForegroundProperty,
            kind is ReadingInlineRunKind.Wikilink { Resolved: false }
                ? "Slate.WarningBrush"
                : "Slate.AccentTextBrush");

        // A destination is REQUIRED: without NavigateUri NVDA announces
        // "Link has no apparent destination" on every link (measured).
        Uri? destination = ReadingRouting.RoutingUri(kind);
        if (destination is not null)
        {
            link.NavigateUri = destination;
        }
        return link;
    }

    private static AutomationHeadingLevel ToHeadingLevel(byte level) => level switch
    {
        1 => AutomationHeadingLevel.Level1,
        2 => AutomationHeadingLevel.Level2,
        3 => AutomationHeadingLevel.Level3,
        4 => AutomationHeadingLevel.Level4,
        5 => AutomationHeadingLevel.Level5,
        _ => AutomationHeadingLevel.Level6,
    };

    /// <summary>
    /// Landmarks are collected AFTER assembly, by walking the finished
    /// document: a <see cref="TextPointer"/> taken before an element
    /// joins the document belongs to the wrong text container, and a
    /// walk guarantees document order without bookkeeping during build.
    /// </summary>
    /// <summary>
    /// Landmarks store INSERTION positions, matching how RichTextBox
    /// normalizes its caret. Raw ContentStart compares strictly before a
    /// caret sitting on that very line, so backward navigation would
    /// "find" the line the user is already on instead of announcing the
    /// miss — measured as a wrap-like phantom hit in the never-wraps
    /// test.
    /// </summary>
    private static TextPointer Insertion(TextPointer position) =>
        position.GetInsertionPosition(LogicalDirection.Forward) ?? position;

    internal static IReadOnlyList<ReadingLandmark> CollectLandmarks(FlowDocument document)
    {
        var landmarks = new List<ReadingLandmark>();
        foreach (Block block in document.Blocks)
        {
            WalkBlock(block, landmarks);
        }
        return landmarks;
    }

    private static void WalkBlock(Block block, List<ReadingLandmark> landmarks)
    {
        switch (block)
        {
            case Paragraph paragraph:
                if (ReadingSemantics.HeadingLevelOf(paragraph) is byte level and > 0)
                {
                    landmarks.Add(new ReadingLandmark(
                        ReadingLandmarkKind.Heading,
                        Insertion(paragraph.ContentStart),
                        level,
                        ElementText(paragraph)));
                }
                else if (ReadingSemantics.IsCodeBlock(paragraph))
                {
                    landmarks.Add(new ReadingLandmark(
                        ReadingLandmarkKind.CodeBlock,
                        Insertion(paragraph.ContentStart),
                        text: ElementText(paragraph)));
                }
                else if (ReadingSemantics.IsMathBlock(paragraph))
                {
                    landmarks.Add(new ReadingLandmark(
                        ReadingLandmarkKind.Math,
                        Landing(paragraph),
                        text: ReadingSemantics.MathSpeechOf(paragraph)));
                }
                else if (ReadingSemantics.IsDiagramBlock(paragraph))
                {
                    landmarks.Add(new ReadingLandmark(
                        ReadingLandmarkKind.Diagram,
                        Landing(paragraph),
                        text: ReadingSemantics.DiagramDescriptionOf(paragraph)));
                }
                else if (ReadingSemantics.CalloutOf(paragraph) is { } callout)
                {
                    // Plan 47 CB-26 (Design 6): a callout's title line; its
                    // landing is core's words, title first. A folded body is
                    // not built, so the chords pass over what it holds.
                    landmarks.Add(new ReadingLandmark(
                        ReadingLandmarkKind.Callout,
                        Insertion(paragraph.ContentStart),
                        text: callout.Landing));
                }
                WalkInlines(paragraph.Inlines, landmarks);
                break;

            case WpfList list:
                landmarks.Add(new ReadingLandmark(
                    ReadingLandmarkKind.List,
                    Insertion(list.ContentStart),
                    text: FirstItemText(list)));
                foreach (ListItem item in list.ListItems)
                {
                    foreach (Block inner in item.Blocks)
                    {
                        WalkBlock(inner, landmarks);
                    }
                }
                break;

            case WpfTable table:
                landmarks.Add(new ReadingLandmark(
                    ReadingLandmarkKind.Table,
                    Insertion(table.ContentStart),
                    text: FirstCellText(table)));
                break;

            case Section section when ReadingSemantics.IsEmbedSection(section):
                // ONE landmark per card, carrying the mac-shaped
                // header name; the body is plain in-range text and is
                // deliberately not walked (nested headers are not
                // separate chord stops — one card, one stop).
                landmarks.Add(new ReadingLandmark(
                    ReadingLandmarkKind.Embed,
                    Insertion(section.ContentStart),
                    text: ReadingSemantics.EmbedNameOf(section)));
                break;

            case Section section:
                foreach (Block inner in section.Blocks)
                {
                    WalkBlock(inner, landmarks);
                }
                break;
        }
    }

    private static void WalkInlines(InlineCollection inlines, List<ReadingLandmark> landmarks)
    {
        foreach (Inline inline in inlines)
        {
            switch (inline)
            {
                // Chrome links — the code Copy affordance — are not
                // K-chord stops: the LINK landmark population is the
                // note's authored links (field, 2026-07-30: the Copy
                // hyperlink conversion must not add copy stops).
                case Hyperlink link when !ReadingSemantics.IsCodeCopy(link):
                    landmarks.Add(new ReadingLandmark(
                        ReadingLandmarkKind.Link,
                        Insertion(link.ContentStart),
                        text: ElementText(link),
                        element: link));
                    break;
                case Span span:
                    WalkInlines(span.Inlines, landmarks);
                    break;
            }
        }
    }

    /// <summary>Announcement payloads are bounded: a landing must never
    /// read a whole pasted page.</summary>
    private const int LandmarkTextLimit = 120;

    private static string ElementText(TextElement element)
    {
        string text = new TextRange(element.ContentStart, element.ContentEnd).Text;
        int newline = text.IndexOfAny(new[] { '\r', '\n' });
        if (newline >= 0)
        {
            text = text[..newline];
        }
        text = text.Trim();
        return text.Length <= LandmarkTextLimit ? text : text[..LandmarkTextLimit];
    }

    /// <summary>
    /// The first ITEM PARAGRAPH's text, not the item's: a rendered list
    /// item's own range includes the marker glyph, and the landing
    /// announcement said "•	first bullet, list." (caught by the
    /// live-document test).
    /// </summary>
    private static string FirstItemText(WpfList list)
    {
        if (list.ListItems.FirstListItem?.Blocks.OfType<Paragraph>().FirstOrDefault()
            is not { } paragraph)
        {
            return string.Empty;
        }
        string text = ElementText(paragraph);
        // The rendered marker ("•	", "12.	") is materialized INSIDE
        // the paragraph's text range in a hosted document — the spike's
        // "list arrives as document text" finding, now in announcement
        // form: the landing said "•	first bullet, list.". The marker is
        // presentation, not content; a short prefix ending in a tab is
        // exactly it.
        int tab = text.IndexOf('	');
        text = tab >= 0 && tab <= 4 ? text[(tab + 1)..].TrimStart() : text;
        // WB-11 (#1422): an ordered item's authored marker is a run of its
        // first paragraph; the landing names the list by its first item's
        // content, as it does a bullet list's.
        return paragraph.Inlines.FirstInline is Run marker
            && ReadingSemantics.IsListMarker(marker)
            && text.StartsWith(marker.Text.TrimEnd(), StringComparison.Ordinal)
                ? text[marker.Text.TrimEnd().Length..].TrimStart()
                : text;
    }

    private static string FirstCellText(WpfTable table)
    {
        TableRowGroup? group = table.RowGroups.FirstOrDefault();
        TableRow? row = group?.Rows.FirstOrDefault();
        TableCell? cell = row?.Cells.FirstOrDefault();
        return cell is null ? string.Empty : ElementText(cell);
    }
}

/// <summary>Plan 47 CB-26 (the lead's ruling on Call 2): what stands right
/// after a callout title's hidden words. It shows nothing, has no peer, and
/// is as tall as the line's caret, so CB-20's rule holds: a caret never rests
/// beside a hidden run with nothing after it, where WPF draws it a sliver
/// tall.</summary>
internal sealed class ReadingCalloutSpacer : FrameworkElement
{
    protected override AutomationPeer? OnCreateAutomationPeer() => null;
}

/// <summary>Plan 47 CB-26 (the lead's ruling on Call 3): a foldable callout's
/// arrow at the end of its title row, "▸" folded and "▾" open, drawn in the
/// reading text's brush and size. It has no peer (silent under both readers,
/// step 0's S1); a click on it folds, as Enter does.</summary>
internal sealed class ReadingCalloutArrow : TextBlock
{
    protected override AutomationPeer? OnCreateAutomationPeer() => null;

    /// <summary>The red team's B1: the press is the arrow's, or WPF's text
    /// editor takes it for the surface and captures the mouse, and the release
    /// never reaches the arrow. The arrow captures it and folds on the release
    /// it holds.</summary>
    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Target() is not null)
        {
            e.Handled = true;
            _ = CaptureMouse();
        }
    }

    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured)
        {
            return;
        }
        ReleaseMouseCapture();
        if (Target() is { } target)
        {
            target.Surface.ToggleCallout(target.Callout, target.Title);
            e.Handled = true;
        }
    }

    private (ReadingSurface Surface, Paragraph Title, ReadingCallout Callout)? Target()
    {
        DependencyObject? at = this;
        Paragraph? title = null;
        while (at is not null and not ReadingSurface)
        {
            title ??= at as Paragraph;
            at = LogicalTreeHelper.GetParent(at);
        }
        return at is ReadingSurface surface
            && title is not null
            && ReadingSemantics.CalloutOf(title) is { Foldable: true } callout
                ? (surface, title, callout)
                : null;
    }
}
