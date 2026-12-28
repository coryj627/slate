// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows.Automation.Provider;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Documents;

namespace SlateWindows.Reading;

/// <summary>
/// A decorator over WPF's own text provider that answers the UIA
/// <c>StyleId</c> text attribute for heading paragraphs, and shapes two
/// range answers (CB-21, #1330): <c>GetChildren</c> is an array where WPF
/// answers null, and <c>GetBoundingRectangles</c> asks WPF only about the
/// part of a range near the view, a table cell by cell
/// (<see cref="HeadingStyleTextRange"/>).
///
/// Why it exists: NVDA speaks heading level during LINEAR reading from
/// the `StyleId` text attribute — `AutomationProperties.HeadingLevel`
/// feeds Narrator but not NVDA's line reading, and WPF's
/// `TextRangeAdaptor` registers ~30 text attributes with no `StyleId`
/// among them. Measured across three manual passes: down-arrow onto a
/// heading reads only its text. This decorator forwards everything to
/// the base provider and answers two extra questions (StyleId,
/// StyleName) with range-aware Mixed semantics and synthetic
/// FindAttribute (adversarial round 1: the UIA range contract, not
/// just the caret).
///
/// The two known hazards, both handled:
/// - Base methods taking another range (`CompareEndpoints`,
///   `MoveEndpointByRange`) cast their argument to WPF's internal
///   adaptor type, so wrapped arguments must be UNWRAPPED first.
/// - Mapping a range to its paragraph requires the range's start
///   `TextPointer`, which the adaptor holds in an internal field. That
///   read is by reflection, resolved once and cached; if the field is
///   ever renamed the decorator degrades to exact base behavior —
///   headings lose their level announcement again, and the pinned test
///   fails loudly so the regression is a build break, not a silent
///   accessibility loss.
/// </summary>
internal sealed class HeadingStyleTextProvider : ITextProvider
{
    /// <summary>UIA_StyleIdAttributeId.</summary>
    internal const int StyleIdAttribute = 40034;

    /// <summary>StyleId_Heading1; levels 1–9 are contiguous.</summary>
    internal const int StyleIdHeading1 = 70001;

    /// <summary>StyleId_Quote. NVDA-source-verified UNCONSUMED (field
    /// pass 3, 2026-07-31, nvaccess/nvda@5ba9521: StyleId maps only
    /// Heading1—9); kept for non-NVDA ATs that do read it. NVDA users
    /// get quotes through <see cref="StyleNameAttribute"/>.</summary>
    internal const int StyleIdQuote = 70014;

    /// <summary>UIA_StyleNameAttributeId — NVDA's "report style"
    /// channel (speaks "style Quote"; the setting is OFF by default and
    /// the owner accepted that: no visible in-range prefix, zero visual
    /// change, quotes silent until Report Style is enabled. Owner call,
    /// field pass 3 2026-07-31).</summary>
    internal const int StyleNameAttribute = 40033;

    /// <summary>The style name answered for quote paragraphs.</summary>
    internal const string QuoteStyleName = "Quote";

    /// <summary>UIA_FontNameAttributeId: WPF answers with the family's source,
    /// which for a font shipped with the app is a pack URI.</summary>
    internal const int FontNameAttribute = 40005;

    private readonly ITextProvider _inner;

    // The view's rectangle on screen, for ordering WPF's corner hits when its own visible
    // ranges throw; null when the surface isn't shown.
    private readonly Func<System.Windows.Rect?>? _viewOnScreen;

    public HeadingStyleTextProvider(ITextProvider inner, Func<System.Windows.Rect?>? viewOnScreen = null)
    {
        _inner = inner;
        _viewOnScreen = viewOnScreen;
    }

    /// <summary>WPF's own provider, for tests that compare the decorator's answers with
    /// WPF's.</summary>
    internal ITextProvider Inner => _inner;

    /// <summary>WPF's visible ranges, or, where WPF's own throw because its two corner hits
    /// come out of order (a view about one line tall over right-to-left text), the span between
    /// the view's corners put in order here. Null when neither can be had.</summary>
    internal ITextRangeProvider[]? VisibleSpans()
    {
        try
        {
            return _inner.GetVisibleRanges();
        }
        catch (ArgumentException)
        {
        }

        if (_viewOnScreen?.Invoke() is not { Width: >= 2, Height: >= 2 } view)
        {
            return null;
        }

        try
        {
            ITextRangeProvider start = _inner.RangeFromPoint(new System.Windows.Point(view.Left + 1, view.Top + 1));
            ITextRangeProvider end = _inner.RangeFromPoint(new System.Windows.Point(view.Right - 1, view.Bottom - 1));
            if (start.CompareEndpoints(TextPatternRangeEndpoint.Start, end, TextPatternRangeEndpoint.Start) > 0)
            {
                (start, end) = (end, start);
            }
            start.MoveEndpointByRange(TextPatternRangeEndpoint.End, end, TextPatternRangeEndpoint.End);

            // A view that shows no line (it sits between two paragraphs, where these throws come
            // from) answers a collapsed range at its top hit: the hits snap to a neighbouring
            // paragraph, which is not on screen.
            ITextRangeProvider lines = start.Clone();
            lines.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Line, -1);
            lines.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
            if (!ShowsALine(lines.GetBoundingRectangles()))
            {
                start.MoveEndpointByRange(TextPatternRangeEndpoint.End, start, TextPatternRangeEndpoint.Start);
            }

            return [start];
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Whether WPF's (x, y, width, height) quads, already clipped to the view, hold a
    /// line with area: WPF keeps a line that only touches the view's edge as zero high.</summary>
    private static bool ShowsALine(double[] rectangles)
    {
        for (int index = 0; index + 3 < rectangles.Length; index += 4)
        {
            if (rectangles[index + 2] > 0 && rectangles[index + 3] > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>#2071: the view's rectangle on screen, in the device pixels UI Automation's points
    /// use. Null when the surface isn't shown.</summary>
    internal System.Windows.Rect? ViewOnScreen() =>
        _viewOnScreen?.Invoke() is { Width: >= 2, Height: >= 2 } view ? view : null;

    /// <summary>#2071: WPF's positions nearest two points at <paramref name="x"/> on screen, one
    /// pixel inside <paramref name="view"/>'s top edge and one inside its bottom edge, for finding
    /// a table column's lines on screen.</summary>
    internal (ITextRangeProvider Top, ITextRangeProvider Bottom) HitsAt(double x, System.Windows.Rect view) =>
        (_inner.RangeFromPoint(new System.Windows.Point(x, view.Top + 1)), _inner.RangeFromPoint(new System.Windows.Point(x, view.Bottom - 1)));

    public ITextRangeProvider DocumentRange => Wrap(_inner.DocumentRange);

    public SupportedTextSelection SupportedTextSelection => _inner.SupportedTextSelection;

    public ITextRangeProvider[] GetSelection() => WrapAll(_inner.GetSelection());

    /// <summary>WPF's visible ranges, or where they throw (a view about one line tall over
    /// right-to-left text), the span <see cref="VisibleSpans"/> orders from the view's corners;
    /// no range when neither can be had. A screen reader asking what is on screen gets an
    /// answer, never E_INVALIDARG (the merge judge's M1 on #2072).</summary>
    public ITextRangeProvider[] GetVisibleRanges() => WrapAll(VisibleSpans());

    public ITextRangeProvider RangeFromChild(IRawElementProviderSimple childElement) =>
        Wrap(_inner.RangeFromChild(childElement));

    public ITextRangeProvider RangeFromPoint(System.Windows.Point point) =>
        Wrap(_inner.RangeFromPoint(point));

    private ITextRangeProvider[] WrapAll(ITextRangeProvider[]? ranges)
    {
        if (ranges is null)
        {
            return Array.Empty<ITextRangeProvider>();
        }
        var wrapped = new ITextRangeProvider[ranges.Length];
        for (int i = 0; i < ranges.Length; i++)
        {
            wrapped[i] = Wrap(ranges[i]);
        }
        return wrapped;
    }

    private ITextRangeProvider Wrap(ITextRangeProvider? range) =>
        range is null ? null! : new HeadingStyleTextRange(range, this);
}

/// <summary>One wrapped range. Forwards everything but three answers: StyleId (and
/// StyleName), <see cref="GetChildren"/> and <see cref="GetBoundingRectangles"/>.</summary>
internal sealed class HeadingStyleTextRange : ITextRangeProvider
{
    private readonly ITextRangeProvider _inner;

    // The provider that made the range, for the view's visible spans. Every range the provider
    // hands out carries it (Wrap, Clone, FindAttribute, FindText); null only where a test builds
    // a bare range, which then answers its rectangles as WPF does.
    private readonly HeadingStyleTextProvider? _view;

    // A say all read: set only by say all's step, an End moved forward by Line (MoveEndpointByUnit),
    // to where the line its read speaks starts, held leaning back (WhereTheLineItSpeaksStarts):
    // null when its Start ends no line. Carried by Clone, and kept when MoveEndpointByRange moves
    // the End and leaves the Start where it was, lean included, as NVDA does when it makes a copy
    // of the read empty at its start. Any other move, a Start moved by range, an End moved by range
    // that moves the Start or its lean, and an expansion make the range a range of its own again:
    // null. Only Select reads it, and only while it lies in a paragraph or a rule of the range's
    // document (WhereTheReadLands).
    private TextPointer? _sayAllRead;

    public HeadingStyleTextRange(ITextRangeProvider inner, HeadingStyleTextProvider? view)
        : this(inner, view, sayAllRead: null)
    {
    }

    private HeadingStyleTextRange(ITextRangeProvider inner, HeadingStyleTextProvider? view, TextPointer? sayAllRead)
    {
        _inner = inner;
        _view = view;
        _sayAllRead = sayAllRead;
    }

    /// <summary>WPF's range, put in order first (<see cref="CollapseIfInverted"/>).</summary>
    internal ITextRangeProvider Inner
    {
        get
        {
            CollapseIfInverted();
            return _inner;
        }
    }

    /// <summary>
    /// #2276: the reading view projects a note again by replacing the blocks of its one document
    /// (a preference changed, or the note changed), and a diagram that finishes replaces its
    /// source's inlines the same way. A pointer in content that goes keeps its lean and lands at
    /// the edge of what replaced it: leaning forward, after it; leaning back, before it. WPF's
    /// unit moves lean a moved Start forward and a moved End back, so a range that held text
    /// across the replacement, such as a say all read from a caret leaning forward, comes back
    /// with its Start after its End. WPF puts such a range in order only inside the calls that
    /// normalize it. Its Clone builds a range from the two pointers as they stand, and the
    /// constructor ends the process on that pair ("Invalid range, end &lt; start"), while NVDA
    /// copies a range on nearly every command. So every member collapses an inverted range
    /// before it touches WPF's, onto its End: the start of what was replaced, the note's start
    /// when the whole note was. (WPF's normalization keeps the Start, the replacement's end.)
    /// The collapse is WPF's MoveEndpointByRange, which builds no range and only copies the
    /// pointer it is given. A range whose pointers can't be read stays as WPF holds it.
    /// </summary>
    private void CollapseIfInverted()
    {
        bool inverted;
        try
        {
            inverted = StartPointerField.ForType(_inner.GetType()) is { } startField
                && startField.GetValue(_inner) is TextPointer start
                && startField.DeclaringType?.GetField("_end", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetValue(_inner) is TextPointer end
                && start.CompareTo(end) > 0;
        }
        catch
        {
            // The private adaptor shape is an optional compatibility seam, as StartPointerOf reads
            // it: the range stays as WPF holds it.
            inverted = false;
        }

        if (inverted)
        {
            _inner.MoveEndpointByRange(TextPatternRangeEndpoint.Start, _inner, TextPatternRangeEndpoint.End);
        }
    }

    public object? GetAttributeValue(int attributeId)
    {
        CollapseIfInverted();
        if (attributeId is HeadingStyleTextProvider.StyleIdAttribute
            or HeadingStyleTextProvider.StyleNameAttribute)
        {
            return SyntheticAttributeValue(attributeId);
        }
        object? value = _inner.GetAttributeValue(attributeId);
        return attributeId == HeadingStyleTextProvider.FontNameAttribute && value is string family
            ? ShippedFontNames.Named(family)
            : value;
    }

    /// <summary>
    /// Range-aware synthetic evaluation (adversarial round 1): UIA
    /// requires MixedAttributeValue when a range spans differing
    /// values — paragraph-at-start alone made the answer depend on
    /// which end of a selection came first. When NO paragraph in the
    /// range carries a synthetic value the base provider keeps its
    /// answer, preserving pre-decorator behavior for plain text.
    /// </summary>
    private object? SyntheticAttributeValue(int attributeId)
    {
        // Mixed detection runs on style IDENTITY (the StyleId-level
        // value: heading level, quote, or none), not on the emitted
        // attribute (adversarial round 4): headings emit no synthetic
        // StyleName, so an H1+body or H1+H2 range compared by emitted
        // StyleName looked uniformly empty and delegated to WPF's
        // NotSupported — UIA requires Mixed for BOTH style attributes
        // whenever the style changes across the range.
        object? firstIdentity = null;
        bool haveFirst = false;
        foreach (Paragraph paragraph in ParagraphQuery.Of(_inner)?.Paragraphs() ?? [])
        {
            object? identity = SyntheticValueOf(
                paragraph, HeadingStyleTextProvider.StyleIdAttribute);
            if (!haveFirst)
            {
                firstIdentity = identity;
                haveFirst = true;
                continue;
            }
            if (!Equals(firstIdentity, identity))
            {
                return System.Windows.Automation.TextPattern.MixedAttributeValue;
            }
        }
        if (firstIdentity is null)
        {
            return _inner.GetAttributeValue(attributeId);
        }
        if (attributeId == HeadingStyleTextProvider.StyleIdAttribute)
        {
            return firstIdentity;
        }
        // Uniform identity, StyleName requested: only quotes carry a
        // synthetic name (headings deliberately don't — NVDA would
        // double-speak "style Heading 1" + "heading level 1" under
        // report-style); uniform heading ranges delegate.
        return Equals(firstIdentity, HeadingStyleTextProvider.StyleIdQuote)
            ? HeadingStyleTextProvider.QuoteStyleName
            : _inner.GetAttributeValue(attributeId);
    }

    /// <summary>The synthetic value a single paragraph contributes to
    /// <paramref name="attributeId"/>, or null when it has none.</summary>
    private static object? SyntheticValueOf(Paragraph paragraph, int attributeId)
    {
        if (attributeId == HeadingStyleTextProvider.StyleIdAttribute)
        {
            if (ReadingSemantics.HeadingLevelOf(paragraph) is byte level and > 0)
            {
                return HeadingStyleTextProvider.StyleIdHeading1 + (level - 1);
            }
            return ReadingSemantics.IsQuote(paragraph)
                ? HeadingStyleTextProvider.StyleIdQuote
                : null;
        }
        return ReadingSemantics.IsQuote(paragraph)
            ? HeadingStyleTextProvider.QuoteStyleName
            : null;
    }

    /// <summary>
    /// One query's paragraph view, resolved once on PRIVATE clones of the
    /// caller's range.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ENDPOINTS: WPF normalizes a range only inside some calls — never on
    /// construction, Clone, MoveEndpointByRange or DocumentRange — so the
    /// raw endpoints a client holds depend on what it called before. Every
    /// decision here reads WPF's own normalization of a clone instead, so a
    /// client that never normalized gets the answer of one that did, and the
    /// caller's range keeps its endpoints. NVDA normalizes first; Narrator,
    /// JAWS and automation clients need not.
    /// </para>
    /// <para>
    /// COST: WPF resolves the first paragraph and the endpoints once; the
    /// walk then moves forward from that paragraph in document order, so a
    /// query pays for the element edges between the paragraphs it touches,
    /// never for the blocks before them. #1320's block walk began at the
    /// outermost block, so a line deep inside one large list, table or
    /// section walked every entry before it, and say-all, which queries
    /// every line, was quadratic. There is no count ceiling: the finite
    /// block tree is the bound.
    /// </para>
    /// </remarks>
    private sealed class ParagraphQuery
    {
        private readonly TextPointer _start;
        private readonly TextPointer _end;
        private readonly ITextRangeProvider _firstRange;
        private readonly Paragraph? _first;

        private ParagraphQuery(
            ITextRangeProvider range,
            TextPointer start,
            TextPointer end,
            ITextRangeProvider firstRange)
        {
            Range = range;
            _start = start;
            _end = end;
            _firstRange = firstRange;
            _first = StartPointerOf(firstRange)?.Paragraph;
        }

        /// <summary>The caller's range, normalized: what found ranges are
        /// clamped to.</summary>
        internal ITextRangeProvider Range { get; }

        /// <summary>Empty by UIA definition, after normalization.</summary>
        internal bool IsDegenerate => _start.CompareTo(_end) == 0;

        /// <summary>Null when the adaptor's start pointer is unreadable; the
        /// decorator then keeps WPF's own answers.</summary>
        internal static ParagraphQuery? Of(ITextRangeProvider range)
        {
            ITextRangeProvider query = range.Clone();
            // WPF's CompareEndpoints normalizes both operands in place: here
            // only the private clone, never the caller's range.
            _ = query.CompareEndpoints(
                TextPatternRangeEndpoint.Start, query, TextPatternRangeEndpoint.Start);
            ITextRangeProvider endProbe = query.Clone();
            endProbe.MoveEndpointByRange(
                TextPatternRangeEndpoint.Start, endProbe, TextPatternRangeEndpoint.End);
            if (StartPointerOf(query) is not { } start
                || StartPointerOf(endProbe) is not { } end)
            {
                return null;
            }
            // Later WPF calls move an adaptor's pointers in place. Keep
            // immutable public copies of the boundaries for the walk.
            return new(
                query,
                start.GetPositionAtOffset(0, start.LogicalDirection)!,
                end.GetPositionAtOffset(0, end.LogicalDirection)!,
                ParagraphAt(query));
        }

        /// <summary>
        /// Paragraphs overlapping the range, in document order. A caret
        /// contributes its enclosing paragraph, and the end is exclusive for
        /// later ones.
        /// </summary>
        internal IEnumerable<Paragraph> Paragraphs()
        {
            if (IsDegenerate)
            {
                if (_first is not null)
                {
                    yield return _first;
                }
                yield break;
            }
            Paragraph? endParagraph = _end.Paragraph;
            for (Paragraph? paragraph = _first ?? _start.Paragraph ?? ParagraphFrom(_start);
                paragraph is not null;
                paragraph = ParagraphFrom(paragraph.ElementEnd))
            {
                // Endpoints are insertion positions. A Paragraph.ContentStart
                // can precede its first Run's opening tag, even when the query
                // ends at that first character; such a paragraph contributes
                // no content.
                if (paragraph.ContentStart.CompareTo(_end) >= 0
                    || ReferenceEquals(paragraph, endParagraph)
                        && paragraph.ContentStart.GetInsertionPosition(
                            LogicalDirection.Forward).CompareTo(_end) >= 0)
                {
                    yield break;
                }
                yield return paragraph;
            }
        }

        /// <summary>Build just the selected result using WPF's own paragraph
        /// expansion and clamping. Reposition a private clone through the same
        /// cached start field already used for reading; clone again before any
        /// public operation so WPF owns mutable copies of both pointers. Never
        /// write an endpoint of the query range or a document-owned pointer.</summary>
        internal ITextRangeProvider? RangeOf(Paragraph paragraph)
        {
            // WPF's first expansion is sensitive to the query's position and
            // logical direction, including a paragraph-end newline. Reuse that
            // exact expansion when the first paragraph is the match.
            if (ReferenceEquals(_first, paragraph))
            {
                return ClampToQuery(_firstRange);
            }
            ITextRangeProvider repositioned = Range.Clone();
            try
            {
                if (StartPointerField.ForType(repositioned.GetType()) is not { } field)
                {
                    return null;
                }
                field.SetValue(repositioned, paragraph.ContentStart);
            }
            catch
            {
                // The private adaptor shape is an optional compatibility seam.
                // Pinned real-WPF facts detect a change; UIA callers never receive
                // a reflection exception.
                return null;
            }
            return ClampToQuery(ParagraphAt(repositioned));
        }

        /// <summary>FindAttribute results must stay inside the searched
        /// range; a paragraph can begin before it or end after it.</summary>
        private ITextRangeProvider ClampToQuery(ITextRangeProvider candidate)
        {
            if (candidate.CompareEndpoints(
                TextPatternRangeEndpoint.Start, Range, TextPatternRangeEndpoint.Start) < 0)
            {
                candidate.MoveEndpointByRange(
                    TextPatternRangeEndpoint.Start, Range, TextPatternRangeEndpoint.Start);
            }
            if (candidate.CompareEndpoints(
                TextPatternRangeEndpoint.End, Range, TextPatternRangeEndpoint.End) > 0)
            {
                candidate.MoveEndpointByRange(
                    TextPatternRangeEndpoint.End, Range, TextPatternRangeEndpoint.End);
            }
            return candidate;
        }

        /// <summary>WPF's paragraph expansion of a range's start, on a clone:
        /// the expansion normalizes and moves the adaptor's pointers.</summary>
        private static ITextRangeProvider ParagraphAt(ITextRangeProvider range)
        {
            ITextRangeProvider paragraph = range.Clone();
            paragraph.MoveEndpointByRange(
                TextPatternRangeEndpoint.End, paragraph, TextPatternRangeEndpoint.Start);
            paragraph.ExpandToEnclosingUnit(TextUnit.Paragraph);
            return paragraph;
        }

        /// <summary>
        /// The first paragraph whose element starts at or after
        /// <paramref name="position"/>, in document order. Steps into the
        /// containers the reading view builds — sections, lists and their
        /// items, tables and their row groups, rows and cells — and over every
        /// other element whole, so a paragraph's inline content is never
        /// walked. Every step moves strictly forward.
        /// </summary>
        private static Paragraph? ParagraphFrom(TextPointer position)
        {
            for (TextPointer? cursor = position; cursor is not null;)
            {
                TextPointerContext context = cursor.GetPointerContext(LogicalDirection.Forward);
                if (context == TextPointerContext.None)
                {
                    return null;
                }
                if (context != TextPointerContext.ElementStart)
                {
                    cursor = cursor.GetNextContextPosition(LogicalDirection.Forward);
                    continue;
                }
                switch (cursor.GetAdjacentElement(LogicalDirection.Forward))
                {
                    case Paragraph paragraph:
                        return paragraph;
                    case TextElement container when container is Section
                        or System.Windows.Documents.List or ListItem
                        or Table or TableRowGroup or TableRow or TableCell:
                        cursor = container.ContentStart;
                        break;
                    case TextElement other:
                        cursor = other.ElementEnd;
                        break;
                    default:
                        cursor = cursor.GetNextContextPosition(LogicalDirection.Forward);
                        break;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// The adaptor's internal start pointer, read by reflection as the
    /// provider summary records. Any failure — field missing, unexpected
    /// type — degrades to "no style" rather than throwing into UIA
    /// marshalling.
    /// </summary>
    private static TextPointer? StartPointerOf(ITextRangeProvider range)
    {
        try
        {
            if (StartPointerField.ForType(range.GetType()) is not { } field
                || field.GetValue(range) is not TextPointer start)
            {
                return null;
            }
            return start;
        }
        catch
        {
            return null;
        }
    }

    // --- pure forwarding, with unwrap where the base casts ------------

    public ITextRangeProvider Clone() => new HeadingStyleTextRange(Inner.Clone(), _view, _sayAllRead);

    public bool Compare(ITextRangeProvider range) => Inner.Compare(Unwrap(range));

    public int CompareEndpoints(
        TextPatternRangeEndpoint endpoint,
        ITextRangeProvider targetRange,
        TextPatternRangeEndpoint targetEndpoint) =>
        Inner.CompareEndpoints(endpoint, Unwrap(targetRange), targetEndpoint);

    public void ExpandToEnclosingUnit(TextUnit unit)
    {
        CollapseIfInverted();
        _sayAllRead = null;
        TextPointer? caret = unit == TextUnit.Line
            && _inner.CompareEndpoints(TextPatternRangeEndpoint.Start, _inner, TextPatternRangeEndpoint.End) == 0
            ? StartPointerOf(_inner)
            : null;
        _inner.ExpandToEnclosingUnit(unit);
        if (caret is not null)
        {
            KeepTheCaretsLine(caret);
        }
    }

    /// <summary>
    /// #1687: NVDA reads the caret's line as the caret range expanded to a Line. In this
    /// read-only surface, with the caret at the end of a line (where Up and Down leave it,
    /// keeping its column), WPF's Line expansion reaches into the next line: over a paragraph
    /// break, a LineBreak, a newline, a soft wrap or a neighbouring table cell (whose text WPF
    /// lays out on the same rows). So every arrow spoke two lines. Expanded from the start of
    /// the caret's line instead, WPF's line is the one visual line: it ends before a newline,
    /// a LineBreak or the paragraph's end, and at a wrap with its end leaning back onto the
    /// line, so later moves behave as on any WPF line (measured at every caret of a note of
    /// headings, lists, breaks, a wrap, a table and an embed, either lean). A caret's Line is
    /// that line (<see cref="LineHolding"/>); a selection's is WPF's, unchanged. If the
    /// adaptor's pointer can't be read or placed, WPF's stands.
    /// </summary>
    private void KeepTheCaretsLine(TextPointer caret)
    {
        try
        {
            if (LineHolding(caret) is { } line)
            {
                _inner.MoveEndpointByRange(TextPatternRangeEndpoint.End, line, TextPatternRangeEndpoint.End);
                _inner.MoveEndpointByRange(TextPatternRangeEndpoint.Start, line, TextPatternRangeEndpoint.Start);
            }

            // An empty table cell: WPF's line from its start takes in the next cell on the
            // row. A visual line lies inside one paragraph, so it ends by the caret's.
            if (caret.Paragraph?.ContentEnd.GetInsertionPosition(LogicalDirection.Backward) is { } paragraphEnd
                && At(paragraphEnd) is { } end
                && _inner.CompareEndpoints(TextPatternRangeEndpoint.End, end, TextPatternRangeEndpoint.Start) > 0)
            {
                _inner.MoveEndpointByRange(TextPatternRangeEndpoint.End, end, TextPatternRangeEndpoint.Start);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // Layout not valid for the pointer, or a pointer from another container: the
            // expansion stays WPF's rather than throwing into UIA.
        }
    }

    /// <summary>WPF's line expanded from the start of the line the caret is on
    /// (<see cref="OnItsLine"/>). Null when a line can't be placed.</summary>
    private ITextRangeProvider? LineHolding(TextPointer caret) =>
        LineFrom(OnItsLine(caret).GetLineStartPosition(0));

    /// <summary><paramref name="position"/> leaning onto the line it is on. At a wrap its
    /// lean picks that line: leaning back, it is on the line the wrap closes, so it is kept.
    /// Just after a mandatory break (Unicode's: a line feed, or in a code block a lone carriage
    /// return, a line or paragraph separator, a next line, a vertical tab or a form feed) it
    /// starts the next line, whichever way it leans; leaning back there, WPF puts it on the line
    /// before (or a blank line before), so it leans forward. After a LineBreak, WPF starts the
    /// next line either way. The break may end the Run before a Run's start, as in a highlighted
    /// code block, whose lines lie in a Run for each token (<see cref="TextBefore"/>).</summary>
    private static TextPointer OnItsLine(TextPointer position) =>
        TextBefore(position) is [.., '\n' or '\r' or '\u2028' or '\u2029' or '\u0085' or '\v' or '\f']
            ? position.GetPositionAtOffset(0, LogicalDirection.Forward)
            : position;

    /// <summary>The text of the Run that ends where <paramref name="position"/> stands, reached
    /// back over the starts and ends of Runs and spans (a link, a bold word): a position after a
    /// mandatory break starts the next line whatever such edges lie between, and WPF's Move
    /// normalizes a pointer that leans back over a Run's edges onto the line before. Never past
    /// another element's edge: a LineBreak, an inline container or the paragraph's start. Empty
    /// when no text lies before those edges.</summary>
    private static string TextBefore(TextPointer position)
    {
        TextPointer edge = position;
        for (int step = 0; step < 16; step++)
        {
            TextPointerContext context = edge.GetPointerContext(LogicalDirection.Backward);
            if (context == TextPointerContext.Text)
            {
                return edge.GetTextInRun(LogicalDirection.Backward);
            }

            if (context is not (TextPointerContext.ElementStart or TextPointerContext.ElementEnd)
                || edge.GetAdjacentElement(LogicalDirection.Backward) is not (Run or Span)
                || edge.GetNextContextPosition(LogicalDirection.Backward) is not { } before)
            {
                return string.Empty;
            }

            edge = before;
        }

        return string.Empty;
    }

    private ITextRangeProvider? LineFrom(TextPointer? start)
    {
        if (start is null || At(start) is not { } line)
        {
            return null;
        }

        line.ExpandToEnclosingUnit(TextUnit.Line);

        // A blank line (two newlines in a row, as a code block keeps them): WPF's expansion
        // from its start runs on over the next line, so it ends where the next line starts.
        if (start.GetLineStartPosition(1) is { } next
            && At(next) is { } nextStart
            && line.CompareEndpoints(TextPatternRangeEndpoint.End, nextStart, TextPatternRangeEndpoint.Start) > 0)
        {
            line.MoveEndpointByRange(TextPatternRangeEndpoint.End, nextStart, TextPatternRangeEndpoint.Start);
        }

        return line;
    }

    /// <summary>A degenerate range at <paramref name="position"/>, for moving an endpoint
    /// to it: a clone whose start and end pointers are set by reflection (as the paragraph
    /// query sets its start), then cloned again so WPF owns unfrozen copies before any
    /// public call normalizes them. Null when the adaptor's shape isn't the one expected.</summary>
    private ITextRangeProvider? At(TextPointer position)
    {
        ITextRangeProvider probe = _inner.Clone();
        try
        {
            if (StartPointerField.ForType(probe.GetType()) is not { } start
                || start.DeclaringType?.GetField("_end", BindingFlags.Instance | BindingFlags.NonPublic) is not { } end
                || end.FieldType != start.FieldType)
            {
                return null;
            }

            start.SetValue(probe, position);
            end.SetValue(probe, position);
            return probe.Clone();
        }
        catch
        {
            return null;
        }
    }

    public ITextRangeProvider? FindAttribute(int attribute, object value, bool backward)
    {
        CollapseIfInverted();
        if (attribute is HeadingStyleTextProvider.StyleIdAttribute
            or HeadingStyleTextProvider.StyleNameAttribute)
        {
            // Synthetic values are invisible to WPF's own search
            // (adversarial round 1): without this branch, "find
            // StyleName Quote" answered nothing while GetAttributeValue
            // advertised the value.
            //
            // A DEGENERATE range is empty by UIA definition and must
            // answer null (adversarial round 3): the paragraph walk
            // deliberately yields the caret's paragraph so
            // GetAttributeValue works at a caret, but a search over
            // empty content has nothing to find — clamping would
            // otherwise return the caret itself as a zero-length
            // "match" an AT can rediscover forever.
            if (ParagraphQuery.Of(_inner) is not { IsDegenerate: false } query)
            {
                return null;
            }
            Paragraph? match = null;
            foreach (Paragraph paragraph in query.Paragraphs())
            {
                if (!Equals(SyntheticValueOf(paragraph, attribute), value))
                {
                    continue;
                }
                match = paragraph;
                if (!backward)
                {
                    break;
                }
            }
            ITextRangeProvider? found = match is null ? null : query.RangeOf(match);
            return found is null ? null : new HeadingStyleTextRange(found, _view);
        }
        if (attribute == HeadingStyleTextProvider.FontNameAttribute && value is string name)
        {
            value = ShippedFontNames.SourceOf(name);
        }
        ITextRangeProvider? foundInner = _inner.FindAttribute(attribute, value, backward);
        return foundInner is null ? null : new HeadingStyleTextRange(foundInner, _view);
    }

    public ITextRangeProvider? FindText(string text, bool backward, bool ignoreCase)
    {
        ITextRangeProvider? found = Inner.FindText(text, backward, ignoreCase);
        return found is null ? null : new HeadingStyleTextRange(found, _view);
    }

    /// <summary>
    /// CB-21 (#1330): the rectangles of the range's visible lines, UI Automation's contract,
    /// exactly as WPF answers them, without WPF's cost. WPF walks every line of the range before
    /// it clips each to the view: 1.7 to 2.6 s for a select-all on a 2,000-item note, which
    /// Narrator asks for once <see cref="GetChildren"/> answers an array. So WPF is asked only
    /// for the part of the range that its visible ranges cover, each end moved out by one of
    /// WPF's Line units, and nothing when the range lies wholly outside that span. WPF's Line
    /// move takes an end inside a line to that line's own start (or end), and an end already on
    /// a line boundary one line further, so each end of the span lands on a whole line. The move
    /// is needed because WPF's visible ranges are two hit tests at the view's corners, and
    /// right-to-left text puts a corner's hit at the far end of its line (a Hebrew top line came
    /// back as its last character's sliver without it). A line the move adds outside the view is
    /// clipped by WPF as before. Where the corners come out of order and WPF's visible ranges throw (a view
    /// about one line tall over right-to-left text), the provider orders them itself
    /// (<see cref="HeadingStyleTextProvider.VisibleSpans"/>). A caret, a range made without a
    /// provider, and a view with no span at all keep WPF's own answer. Across a table the part
    /// is asked a cell at a time (<see cref="ByCell"/>, #2071).
    /// </summary>
    public double[] GetBoundingRectangles()
    {
        CollapseIfInverted();
        if (_view is null
            || _inner.CompareEndpoints(TextPatternRangeEndpoint.Start, _inner, TextPatternRangeEndpoint.End) == 0)
        {
            return _inner.GetBoundingRectangles();
        }

        ITextRangeProvider[]? visible = _view.VisibleSpans();
        if (visible is not { Length: > 0 })
        {
            return _inner.GetBoundingRectangles();
        }

        ITextRangeProvider first = visible[0].Clone();
        first.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Line, -1);
        ITextRangeProvider last = visible[^1].Clone();
        last.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1);
        if (_inner.CompareEndpoints(TextPatternRangeEndpoint.End, first, TextPatternRangeEndpoint.Start) <= 0
            || _inner.CompareEndpoints(TextPatternRangeEndpoint.Start, last, TextPatternRangeEndpoint.End) >= 0)
        {
            return [];
        }

        ITextRangeProvider part = _inner.Clone();
        if (part.CompareEndpoints(TextPatternRangeEndpoint.Start, first, TextPatternRangeEndpoint.Start) < 0)
        {
            part.MoveEndpointByRange(TextPatternRangeEndpoint.Start, first, TextPatternRangeEndpoint.Start);
        }
        if (part.CompareEndpoints(TextPatternRangeEndpoint.End, last, TextPatternRangeEndpoint.End) > 0)
        {
            part.MoveEndpointByRange(TextPatternRangeEndpoint.End, last, TextPatternRangeEndpoint.End);
        }

        return ByCell(part);
    }

    /// <summary>
    /// #2071, #2143: WPF's walk goes from each line to the next line, which it finds with no x
    /// of its own (<c>MoveToLineBoundary</c>), so across a table it follows one column, and the
    /// cells beside it get no rectangle. So <paramref name="part"/> is asked a cell at a time, in
    /// document order: each table cell's share of it by itself, and the text between cells
    /// (before the table, after it) as it lies. A part that holds no cell is asked whole, as
    /// before, and so is one whose pointers can't be read or placed.
    /// <para>
    /// The cost (CB-21: a row whose first cell wraps to thousands of lines,
    /// with the view in its middle, had WPF walk the rest of that cell below the view). A cell
    /// whose text lies wholly above or below the view is not asked, and each other cell's share
    /// is cut to its lines that can lie on screen (<see cref="OnScreenShare"/>). That costs two
    /// character rectangles for each cell met, two WPF hits for each column of a table, taken
    /// once for the whole call, and a line move or two for a cell that holds a hit. WPF's walk
    /// over a share then covers the cell's lines on screen and a line or two beyond each edge,
    /// however long the cell is. The cells reached are those of the rows on screen and of the
    /// rows that hold the part's line beyond each edge.
    /// </para>
    /// <para>
    /// The one cost left (#2071): WPF's walk finds a line's next
    /// line with no x of its own, and from a short cell's last line that is the next line of a
    /// longer cell to its left (<see cref="EndedOnTheLineItLeft"/>'s note). Those lines lie before
    /// the share's end in document order, so the walk goes on down the longer cell to the row's
    /// end, answering nothing more. A short cell on screen beside a long first cell costs about
    /// that cell's lines below it, as WPF's own walk of a range inside the short cell does; with
    /// two such cells, up to about twice WPF's own walk over the long cell.
    /// </para>
    /// </summary>
    private double[] ByCell(ITextRangeProvider part)
    {
        if (StartPointerOf(part) is not { } partStart || EndPointerOf(part) is not { } partEnd)
        {
            return part.GetBoundingRectangles();
        }

        // Copies: WPF's later calls move an adaptor's pointers in place.
        TextPointer start = partStart.GetPositionAtOffset(0, partStart.LogicalDirection)!;
        TextPointer end = partEnd.GetPositionAtOffset(0, partEnd.LogicalDirection)!;
        System.Windows.Rect? view = _view?.ViewOnScreen();
        var columns = new Dictionary<(Table, int), (TextPointer Top, TextPointer Bottom)?>();
        var rectangles = new List<double>();
        for (TextPointer from = start; from.CompareTo(end) < 0;)
        {
            TableCell? cell = CellHolding(from) ?? NextCell(from, end);
            if (cell is null && from.CompareTo(start) == 0)
            {
                return part.GetBoundingRectangles();
            }

            // The text before the cell, or after the last one; between two cells, nothing. Both
            // ends are insertion positions, so WPF's normalization in a pointer's own direction
            // can't carry them into a cell or out of one.
            TextPointer textFrom = from.CompareTo(start) == 0 ? from : from.GetInsertionPosition(LogicalDirection.Forward);
            TextPointer textTo = cell is null ? end : Earlier(cell.ContentStart.GetInsertionPosition(LogicalDirection.Backward), end);
            if (textFrom.CompareTo(textTo) < 0 && !OnlyEdgesBetween(textFrom, textTo)
                && !AddSlice(rectangles, part, textFrom, textTo, start, end))
            {
                return part.GetBoundingRectangles();
            }

            if (cell is null)
            {
                break;
            }

            TextPointer cellFrom = Later(from, cell.ContentStart.GetInsertionPosition(LogicalDirection.Forward));
            TextPointer cellTo = Earlier(end, cell.ContentEnd.GetInsertionPosition(LogicalDirection.Backward));
            if (cellFrom.CompareTo(cellTo) < 0
                && OnScreenShare(cell, cellFrom, cellTo, view, columns) is ({ } shareFrom, { } shareTo)
                && shareFrom.CompareTo(shareTo) < 0
                && !AddSlice(rectangles, part, shareFrom, shareTo, start, end))
            {
                return part.GetBoundingRectangles();
            }

            from = cell.ElementEnd;
        }

        return rectangles.ToArray();
    }

    /// <summary>Adds WPF's rectangles for <paramref name="from"/> to <paramref name="to"/>: those of
    /// a clone of <paramref name="part"/> with an end moved only where it is not the part's own
    /// (<paramref name="start"/>, <paramref name="end"/>). False when a position can't be
    /// placed.</summary>
    private bool AddSlice(List<double> rectangles, ITextRangeProvider part, TextPointer from, TextPointer to, TextPointer start, TextPointer end)
    {
        ITextRangeProvider slice = part.Clone();
        if (from.CompareTo(start) != 0)
        {
            if (At(from) is not { } at)
            {
                return false;
            }
            slice.MoveEndpointByRange(TextPatternRangeEndpoint.Start, at, TextPatternRangeEndpoint.Start);
        }
        if (to.CompareTo(end) != 0)
        {
            if (At(to) is not { } at)
            {
                return false;
            }
            slice.MoveEndpointByRange(TextPatternRangeEndpoint.End, at, TextPatternRangeEndpoint.Start);
        }

        rectangles.AddRange(slice.GetBoundingRectangles());
        return true;
    }

    /// <summary>
    /// <paramref name="from"/> to <paramref name="to"/>, <paramref name="cell"/>'s share, cut to
    /// the lines that can lie on screen; null when none can, and the cell is not asked. A cell
    /// whose last character lies wholly above the view, or whose first lies wholly below it, is
    /// not asked (<see cref="EndsAbove"/>, <see cref="StartsBelow"/>). Otherwise the column's two
    /// hits (<see cref="ColumnHits"/>) say where the view's edges cross it:
    /// <list type="bullet">
    /// <item>A top hit in the cell: the share starts at the line above the hit's line (its own
    /// line where none is above), if that line is in the cell. A top hit past the row: the share
    /// starts at the line above the hit, if that line is the cell's; otherwise the cell lies above
    /// the view. A top hit in another cell of the row is no bound.</item>
    /// <item>A bottom hit in the cell, or before the row: the share ends at the start of the
    /// second line below the hit's line, if that line is in the cell or past the row; a line
    /// before the row means the cell lies below the view. A line in another cell of the row is no
    /// bound: WPF's line move from a cell's last lines can go to the next line of a longer cell to
    /// its left (#2071).</item>
    /// </list>
    /// So a line cut by an edge, and one that only touches the bottom edge (which WPF keeps zero
    /// high, #2139), stay in. Without a view or hits, the share is kept whole.
    /// </summary>
    private (TextPointer From, TextPointer To)? OnScreenShare(TableCell cell, TextPointer from, TextPointer to, System.Windows.Rect? view, Dictionary<(Table, int), (TextPointer Top, TextPointer Bottom)?> columns)
    {
        try
        {
            if (view is not { } shown || cell.Parent is not TableRow row)
            {
                return (from, to);
            }
            if (SurfaceOf(cell) is { } surface && (EndsAbove(cell, surface, shown) || StartsBelow(cell, surface, shown)))
            {
                return null;
            }
            if (ColumnHits(cell, row, shown, columns) is not ({ } top, { } bottom))
            {
                return (from, to);
            }

            if (ReferenceEquals(CellHolding(top), cell))
            {
                if ((top.GetLineStartPosition(-1) ?? top.GetLineStartPosition(0)) is { } above && ReferenceEquals(CellHolding(above), cell))
                {
                    from = Later(from, above);
                }
            }
            else if (top.CompareTo(row.ElementEnd) >= 0)
            {
                if (top.GetLineStartPosition(-1) is not { } above || !ReferenceEquals(CellHolding(above), cell))
                {
                    return null;
                }
                from = Later(from, above);
            }

            if (ReferenceEquals(CellHolding(bottom), cell) || bottom.CompareTo(row.ElementStart) <= 0)
            {
                TextPointer? below = bottom.GetLineStartPosition(2);
                if (below is not null && below.CompareTo(row.ElementStart) <= 0)
                {
                    return null;
                }
                if (below is not null && (ReferenceEquals(CellHolding(below), cell) || below.CompareTo(row.ElementEnd) >= 0))
                {
                    to = Earlier(to, below);
                }
            }

            return (from, to);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // Layout not valid, or the surface not on screen: the share is kept whole.
            return (from, to);
        }
    }

    /// <summary>The two hits (<see cref="HeadingStyleTextProvider.HitsAt"/>) for
    /// <paramref name="cell"/>'s column, taken once for each column of a table in one call, at
    /// the middle of the first character of the first cell met in that column. Null where they
    /// can't be had.</summary>
    private (TextPointer Top, TextPointer Bottom)? ColumnHits(TableCell cell, TableRow row, System.Windows.Rect view, Dictionary<(Table, int), (TextPointer Top, TextPointer Bottom)?> columns)
    {
        if (_view is null || row.Parent is not TableRowGroup { Parent: Table table })
        {
            return null;
        }

        (Table, int) column = (table, row.Cells.IndexOf(cell));
        if (!columns.TryGetValue(column, out (TextPointer Top, TextPointer Bottom)? hits))
        {
            // Held as none first, so a hit that throws is not taken again for the column.
            columns[column] = hits = null;
            TextPointer first = cell.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
            if (SurfaceOf(cell) is { } surface
                && first.GetCharacterRect(LogicalDirection.Forward) is { IsEmpty: false } leading)
            {
                // The middle of the first character, where its trailing edge lies on its line.
                double left = first.GetNextInsertionPosition(LogicalDirection.Forward)?.GetCharacterRect(LogicalDirection.Backward) is { IsEmpty: false } trailing
                    && Math.Abs(trailing.Top - leading.Top) < leading.Height / 2
                        ? (leading.Left + trailing.Left) / 2
                        : leading.Left;
                double x = surface.PointToScreen(new System.Windows.Point(left, leading.Top)).X;
                (ITextRangeProvider topHit, ITextRangeProvider bottomHit) = _view.HitsAt(x, view);
                if (StartPointerOf(topHit) is { } top && StartPointerOf(bottomHit) is { } bottom)
                {
                    hits = (top.GetPositionAtOffset(0, top.LogicalDirection)!, bottom.GetPositionAtOffset(0, bottom.LogicalDirection)!);
                }
            }

            columns[column] = hits;
        }

        return hits;
    }

    /// <summary>Whether <paramref name="cell"/>'s last line lies wholly above
    /// <paramref name="view"/>'s top edge, or only touches it, where WPF answers it no rectangle
    /// (measured on #2139). A character's rectangle spans its whole line, so it reaches at least
    /// as low as the text WPF bounds.</summary>
    private static bool EndsAbove(TableCell cell, System.Windows.Controls.RichTextBox surface, System.Windows.Rect view) =>
        cell.ContentEnd.GetInsertionPosition(LogicalDirection.Backward).GetCharacterRect(LogicalDirection.Backward) is { IsEmpty: false } last
        && surface.PointToScreen(last.BottomLeft).Y <= view.Top;

    /// <summary>Whether <paramref name="cell"/>'s first line lies wholly below
    /// <paramref name="view"/>'s bottom edge, not touching it: WPF keeps a line that only touches
    /// the bottom edge, zero high (#2139). A character's rectangle spans its whole line, so it
    /// reaches at least as high as the text WPF bounds.</summary>
    private static bool StartsBelow(TableCell cell, System.Windows.Controls.RichTextBox surface, System.Windows.Rect view) =>
        cell.ContentStart.GetInsertionPosition(LogicalDirection.Forward).GetCharacterRect(LogicalDirection.Forward) is { IsEmpty: false } first
        && surface.PointToScreen(first.TopLeft).Y > view.Bottom;

    /// <summary>The innermost table cell that holds <paramref name="position"/>, or null.</summary>
    private static TableCell? CellHolding(TextPointer position)
    {
        System.Windows.DependencyObject? at = position.Parent;
        while (at is TextElement element and not TableCell)
        {
            at = element.Parent;
        }
        return at as TableCell;
    }

    /// <summary>The first table cell whose ElementStart lies at or after <paramref name="from"/>
    /// and before <paramref name="end"/>. Steps into the containers a table can lie in (sections,
    /// lists and their items) and a table's own, and over every other element whole, as
    /// <see cref="ParagraphQuery"/>'s walk does.</summary>
    private static TableCell? NextCell(TextPointer from, TextPointer end)
    {
        for (TextPointer? cursor = from; cursor is not null && cursor.CompareTo(end) < 0;)
        {
            TextPointerContext context = cursor.GetPointerContext(LogicalDirection.Forward);
            if (context == TextPointerContext.None)
            {
                return null;
            }
            if (context != TextPointerContext.ElementStart)
            {
                cursor = cursor.GetNextContextPosition(LogicalDirection.Forward);
                continue;
            }
            switch (cursor.GetAdjacentElement(LogicalDirection.Forward))
            {
                case TableCell cell:
                    return cell;
                case TextElement container when container is Section
                    or System.Windows.Documents.List or ListItem
                    or Table or TableRowGroup or TableRow:
                    cursor = container.ContentStart;
                    break;
                case TextElement other:
                    cursor = other.ElementEnd;
                    break;
                default:
                    cursor = cursor.GetNextContextPosition(LogicalDirection.Forward);
                    break;
            }
        }
        return null;
    }

    /// <summary>The rich text box that shows <paramref name="cell"/>'s document, whose space
    /// a TextPointer's character rectangle is in.</summary>
    private static System.Windows.Controls.RichTextBox? SurfaceOf(TableCell cell)
    {
        System.Windows.DependencyObject? at = cell;
        while (at is not null and not System.Windows.Controls.RichTextBox)
        {
            at = System.Windows.LogicalTreeHelper.GetParent(at);
        }
        return at as System.Windows.Controls.RichTextBox;
    }

    private static TextPointer Later(TextPointer one, TextPointer other) => one.CompareTo(other) >= 0 ? one : other;

    private static TextPointer Earlier(TextPointer one, TextPointer other) => one.CompareTo(other) <= 0 ? one : other;

    /// <summary>The adaptor's end pointer, read as its start on a clone collapsed to its end.</summary>
    private static TextPointer? EndPointerOf(ITextRangeProvider range)
    {
        ITextRangeProvider end = range.Clone();
        end.MoveEndpointByRange(TextPatternRangeEndpoint.Start, end, TextPatternRangeEndpoint.End);
        return StartPointerOf(end);
    }

    public IRawElementProviderSimple GetEnclosingElement() => Inner.GetEnclosingElement();

    public string GetText(int maxLength) => Inner.GetText(maxLength);

    /// <summary>
    /// 46-92: WPF counts a forward Line move from the document's last line as a step, though no
    /// line follows it. Its line move finds no next line and moves 0 lines (TextDocumentView's
    /// lines moved are those asked less those left), yet its Move counts any change of the
    /// range's start, in place or lean, as a step of 1, leaving the range on the last line or at
    /// the document's end. That breaks the Text pattern's contract (a move counts only the units
    /// it moved), so a client without its own guard reads the last line again at every step:
    /// NVDA's braille, scrolled forward at the end of the last line, went back to its start.
    /// A forward Line move that ends on the line it started from now returns 0 and leaves the
    /// range where it was. A move of several lines counts the lines it passed, as WPF's does,
    /// and stands on the last line WPF's move reaches. An empty last line is a line of its own,
    /// so a move onto it counts. The range's start is on the line its caret's Line reads
    /// (<see cref="OnItsLine"/>): just after a mandatory break, leaning back, WPF took it from
    /// the line before and counted the start's own line as the step, so the move starts there
    /// leaning forward. WPF's move expands the range to its line before it moves, so one that
    /// finds no line after it has changed the range though it counts nothing: any forward Line
    /// move that returns 0 leaves the range as it was passed.
    /// Backward moves and other units are WPF's, and
    /// so is every endpoint move (say all's End moves by <see cref="MoveEndpointByUnit"/>).
    /// </summary>
    public int Move(TextUnit unit, int count)
    {
        CollapseIfInverted();
        _sayAllRead = null;
        if (unit != TextUnit.Line || count <= 0)
        {
            return _inner.Move(unit, count);
        }

        // The caller's range as it was passed, before any lean: what a move that goes nowhere
        // leaves.
        ITextRangeProvider before = _inner.Clone();
        TextPointer? from = StartPointerOf(before);
        LeanOntoItsLine(from);
        int moved = _inner.Move(unit, count);
        if (moved > 0 && !EndedOnTheLineItLeft(from))
        {
            return moved;
        }

        // No line follows the one the move started from. WPF's move has expanded the range to
        // its line, or the lean has moved its start, even where it counts nothing.
        _inner.MoveEndpointByRange(TextPatternRangeEndpoint.Start, before, TextPatternRangeEndpoint.Start);
        _inner.MoveEndpointByRange(TextPatternRangeEndpoint.End, before, TextPatternRangeEndpoint.End);
        return 0;
    }

    /// <summary>Leans the range's start onto the line it is on (<see cref="OnItsLine"/>) where
    /// that changes its lean, so WPF's move goes from that line. The start stays where the lean
    /// is already that line's or the adaptor's pointer can't be read or placed.</summary>
    private void LeanOntoItsLine(TextPointer? start)
    {
        try
        {
            if (start is not null
                && OnItsLine(start) is { } onItsLine
                && onItsLine.LogicalDirection != start.LogicalDirection
                && At(onItsLine) is { } leaned)
            {
                _inner.MoveEndpointByRange(TextPatternRangeEndpoint.Start, leaned, TextPatternRangeEndpoint.Start);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // Layout not valid for the pointer: the move goes from WPF's lean.
        }
    }

    /// <summary>Whether the range stands on the line that <paramref name="from"/> is on, by
    /// the two lines' starts, not by order: in a table a next line can start before the range's
    /// own (a wrapped cell's second line, from the cell beside it). The line reached is read
    /// from the range's start leaning forward: at a soft wrap that is the line after the wrap,
    /// the one a move there lands on. False when a pointer can't be read, so the count stays
    /// WPF's.</summary>
    private bool EndedOnTheLineItLeft(TextPointer? from)
    {
        try
        {
            return from is not null
                && StartPointerOf(_inner) is { } reached
                && reached.GetPositionAtOffset(0, LogicalDirection.Forward).GetLineStartPosition(0) is { } line
                && OnItsLine(from).GetLineStartPosition(0) is { } fromLine
                && line.CompareTo(fromLine) == 0;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // Layout not valid for the pointer: the move stays WPF's.
            return false;
        }
    }

    /// <summary>WPF's move. An End moved forward by Line, when it moves, makes the range a say
    /// all read (<see cref="Select"/>) that holds where the line its read speaks starts
    /// (<see cref="WhereTheLineItSpeaksStarts"/>), when its Start ends a line; any other endpoint
    /// move makes it a range of its own again.</summary>
    public int MoveEndpointByUnit(TextPatternRangeEndpoint endpoint, TextUnit unit, int count)
    {
        int moved = Inner.MoveEndpointByUnit(endpoint, unit, count);
        _sayAllRead = endpoint == TextPatternRangeEndpoint.End && unit == TextUnit.Line && count > 0 && moved > 0
            ? WhereTheLineItSpeaksStarts()
            : null;
        return moved;
    }

    /// <summary>WPF's move. A say all read whose End this moves stays a say all read while its
    /// Start stays where it was, lean included, as when NVDA makes a copy of it empty at its
    /// start. One whose Start this moves is a range of its own (<see cref="Select"/>), and so is
    /// one whose End this moves before its Start: WPF then moves the Start to the End, and the
    /// range no longer stands where the read did.</summary>
    public void MoveEndpointByRange(
        TextPatternRangeEndpoint endpoint,
        ITextRangeProvider targetRange,
        TextPatternRangeEndpoint targetEndpoint)
    {
        CollapseIfInverted();
        TextPointer? read = _sayAllRead;
        TextPointer? startBefore = read is not null && endpoint == TextPatternRangeEndpoint.End ? StartAsItStands() : null;
        _inner.MoveEndpointByRange(endpoint, Unwrap(targetRange), targetEndpoint);
        _sayAllRead = startBefore is not null && StartStandsAt(startBefore) ? read : null;
    }

    /// <summary>A copy of the adaptor's start pointer with its lean. Null when it can't be
    /// read.</summary>
    private TextPointer? StartAsItStands()
    {
        try
        {
            return StartPointerOf(_inner) is { } start ? start.GetPositionAtOffset(0, start.LogicalDirection) : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // The pointer can't be copied: the range is no say all read.
            return null;
        }
    }

    /// <summary>Whether the adaptor's start stands at <paramref name="before"/> with the same
    /// lean. False when the two can't be read or compared.</summary>
    private bool StartStandsAt(TextPointer before)
    {
        try
        {
            return StartPointerOf(_inner) is { } start
                && start.CompareTo(before) == 0
                && start.LogicalDirection == before.LogicalDirection;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // A pointer from another container: the range is no say all read.
            return false;
        }
    }

    /// <summary>
    /// 46-92: NVDA's say all reads the reading view a line at a time: the caret's range with its
    /// End moved by one Line, spoken, then the next read from that End. As speech reaches each
    /// read, it puts the caret at the read's start by Select on a copy of the read made empty at
    /// its start. WPF's Line move stops the End at the line's own end: before a paragraph's
    /// break, a code block's newline or a LineBreak, at a rule's end, and at a soft wrap leaning
    /// back onto the line. So each read after the first starts at the end of the line before the
    /// one it speaks, and a reader who stopped say all found the caret on the line above the one
    /// spoken. A say all read's empty copy that stands at a line's end now selects where the
    /// next line starts, leaning forward onto it: the line that read speaks
    /// (<see cref="NextLineStartFrom"/>). At a soft wrap that is the same place, and only the
    /// lean changes. An empty line's start is its end, and WPF's End moved from an empty line
    /// runs on into the next line, so a read that starts on one speaks the next line, and its
    /// caret goes there. A copy that stands where a line with text starts (say all's first read,
    /// from the caret), a range that holds text and any other range select as WPF selects them.
    /// Where the line starts is found when say all's step moves the End, and held there
    /// (<see cref="WhereTheLineItSpeaksStarts"/>), so it moves with the text: a diagram drawn or
    /// failed in place of the source a read spoke leaves it on the line that read spoke, and a
    /// later chunk of a long note, appended below the read, leaves it where it was. A held place
    /// that no longer lies in a paragraph or a rule of the range's document, as when the note is
    /// projected again, selects as WPF selects (<see cref="WhereTheReadLands"/>).
    /// The read and its copies stay where they are.
    /// </summary>
    public void Select()
    {
        CollapseIfInverted();
        if (_sayAllRead is { } landing && WhereTheReadLands(landing) is { } lineStart)
        {
            lineStart.Select();
            return;
        }

        _inner.Select();
    }

    /// <summary>Where the line starts that follows the one this range's start ends, held leaning
    /// back, so content put in where it stands goes after it: a diagram that finishes in place
    /// at a paragraph's start leaves it at that paragraph's start. Null when the start ends no
    /// line, and when the adaptor's pointer can't be read.</summary>
    private TextPointer? WhereTheLineItSpeaksStarts()
    {
        try
        {
            return StartPointerOf(_inner) is { } start
                && NextLineStartFrom(start) is { } next
                && next.CompareTo(start) >= 0
                    ? next.GetPositionAtOffset(0, LogicalDirection.Backward)
                    : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // Layout not valid for the pointer: the range is no say all read.
            return null;
        }
    }

    /// <summary>An empty range at <paramref name="landing"/>, leaning forward onto the line it
    /// starts, when this range is empty and the landing still lies in a text element (a
    /// paragraph, an inline in one, or a rule's container) of the range's document. A note
    /// projected again keeps its document and replaces its blocks, which leaves a held landing
    /// outside them. Null otherwise, and when the adaptor's pointer can't be read or
    /// placed.</summary>
    private ITextRangeProvider? WhereTheReadLands(TextPointer landing)
    {
        try
        {
            return _inner.CompareEndpoints(TextPatternRangeEndpoint.Start, _inner, TextPatternRangeEndpoint.End) == 0
                && StartPointerOf(_inner) is { } start
                && landing.IsInSameDocument(start)
                && landing.Parent is TextElement
                    ? At(landing.GetPositionAtOffset(0, LogicalDirection.Forward))
                    : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // Layout not valid for the pointer, or a pointer from another container: the caret
            // goes where WPF puts it.
            return null;
        }
    }

    /// <summary>Where the line starts that follows the one <paramref name="end"/> ends, when
    /// it ends one. In a rule: before its element, the rule's own start; after it, the first
    /// position of the block after the rule (<see cref="NextBlockStart"/>). In a paragraph:
    /// from its end, the next paragraph's or rule's first position
    /// (<see cref="NextParagraphStart"/>); from a line's end inside it, past the break that
    /// ends the line (<see cref="NextLineStart"/>; at a soft wrap the same position). An empty
    /// line ends where it starts. Null where text or an embedded element lies before the next
    /// line's start, and at the document's end.</summary>
    private static TextPointer? NextLineStartFrom(TextPointer end) =>
        end.Parent is BlockUIContainer rule
            ? end.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.EmbeddedElement
                ? rule.ContentStart
                : NextBlockStart(rule.ContentEnd, own: null)
            : NextParagraphStart(end) ?? NextLineStart(end);

    /// <summary>The first position of the next paragraph or rule, when nothing of
    /// <paramref name="end"/>'s paragraph follows it but element edges (a link's end, say).
    /// Null inside a paragraph's text and at the document's end.</summary>
    private static TextPointer? NextParagraphStart(TextPointer end) =>
        end.Paragraph is { } own && OnlyEdgesBetween(end, own.ContentEnd) ? NextBlockStart(end, own) : null;

    /// <summary>The first insertion position after <paramref name="from"/> that starts a line
    /// in another block: another paragraph's, or a rule's (the inside of a BlockUIContainer is
    /// an insertion position, before and after its element), passing a table's row ends and a
    /// cell that holds no paragraph. Null if anything but element edges lies before it.</summary>
    private static TextPointer? NextBlockStart(TextPointer from, Paragraph? own)
    {
        TextPointer? next = from.GetNextInsertionPosition(LogicalDirection.Forward);
        for (int step = 0; step < 6 && next is not null && !StartsALine(next, own); step++)
        {
            next = next.GetNextInsertionPosition(LogicalDirection.Forward);
        }

        return next is not null && StartsALine(next, own) && OnlyEdgesBetween(from, next) ? next : null;
    }

    private static bool StartsALine(TextPointer position, Paragraph? own) =>
        position.Parent is BlockUIContainer
        || position.Paragraph is { } paragraph && !ReferenceEquals(paragraph, own);

    /// <summary>Whether only element starts and ends lie between <paramref name="from"/> and
    /// <paramref name="to"/>: no text, no embedded element, no LineBreak.</summary>
    private static bool OnlyEdgesBetween(TextPointer from, TextPointer to)
    {
        TextPointer position = from;
        for (int step = 0; step < 64 && position.CompareTo(to) < 0; step++)
        {
            TextPointerContext context = position.GetPointerContext(LogicalDirection.Forward);
            if (context is TextPointerContext.Text or TextPointerContext.EmbeddedElement or TextPointerContext.None
                || context == TextPointerContext.ElementStart && position.GetAdjacentElement(LogicalDirection.Forward) is LineBreak
                || position.GetNextContextPosition(LogicalDirection.Forward) is not { } next)
            {
                return false;
            }
            position = next;
        }

        return position.CompareTo(to) >= 0;
    }

    /// <summary>The start of the line after the one <paramref name="end"/> ends, in the same
    /// paragraph, when only one break lies between them (<see cref="OnlyABreakBetween"/>).
    /// Null otherwise.</summary>
    private static TextPointer? NextLineStart(TextPointer end)
    {
        if (end.Paragraph is not { } own
            || end.GetLineStartPosition(1) is not { } next
            || !ReferenceEquals(next.Paragraph, own)
            || next.CompareTo(end) < 0
            || !OnlyABreakBetween(end, next))
        {
            return null;
        }

        return next;
    }

    /// <summary>Whether nothing lies between <paramref name="from"/> and <paramref name="to"/>
    /// but element edges and one break: a LineBreak element, or a newline of one or two
    /// characters in the text (or nothing, at a soft wrap). It holds wherever WPF puts the two
    /// positions about the runs beside a LineBreak, inside them or between their edges.</summary>
    private static bool OnlyABreakBetween(TextPointer from, TextPointer to)
    {
        int breaks = 0;
        TextPointer position = from;
        for (int step = 0; step < 16 && position.CompareTo(to) < 0; step++)
        {
            TextPointer? next;
            switch (position.GetPointerContext(LogicalDirection.Forward))
            {
                case TextPointerContext.Text:
                    int length = Math.Min(position.GetTextRunLength(LogicalDirection.Forward), position.GetOffsetToPosition(to));
                    if (!IsOneBreak(position.GetTextInRun(LogicalDirection.Forward)[..length]))
                    {
                        return false;
                    }
                    breaks++;
                    next = position.GetPositionAtOffset(length);
                    break;
                case TextPointerContext.ElementStart when position.GetAdjacentElement(LogicalDirection.Forward) is LineBreak:
                    breaks++;
                    next = position.GetNextContextPosition(LogicalDirection.Forward);
                    break;
                case TextPointerContext.ElementStart or TextPointerContext.ElementEnd:
                    next = position.GetNextContextPosition(LogicalDirection.Forward);
                    break;
                default:
                    return false;
            }
            if (breaks > 1 || next is null)
            {
                return false;
            }
            position = next;
        }

        return position.CompareTo(to) >= 0;
    }

    private static bool IsOneBreak(string text) =>
        text is "\n" or "\r" or "\r\n" or "\u2028" or "\u2029" or "\u0085" or "\v" or "\f";

    public void AddToSelection() => Inner.AddToSelection();

    public void RemoveFromSelection() => Inner.RemoveFromSelection();

    public void ScrollIntoView(bool alignToTop) => Inner.ScrollIntoView(alignToTop);

    /// <summary>
    /// CB-21 (#1330): an array, never null. WPF's adaptor answers null when the range holds no
    /// element that is an automation child, and Narrator abandons a selection's announcement on
    /// that null (measured: Ctrl+A was silent, and with an empty array it says "body selected").
    /// UI Automation's classic client API hands every client an empty array either way, so only
    /// the provider can see the difference. A range that holds children keeps WPF's array.
    /// </summary>
    public IRawElementProviderSimple[] GetChildren() => Inner.GetChildren() ?? [];

    private static ITextRangeProvider Unwrap(ITextRangeProvider range) =>
        range is HeadingStyleTextRange wrapped ? wrapped.Inner : range;
}

/// <summary>
/// The internal start-pointer field of WPF's text-range adaptor,
/// resolved once per concrete type. Null when the shape is not what we
/// expect — the caller then reports "not a heading".
/// </summary>
internal static class StartPointerField
{
    private static Type? _cachedType;
    private static FieldInfo? _cachedField;

    public static FieldInfo? ForType(Type type)
    {
        if (!ReferenceEquals(type, _cachedType))
        {
            _cachedField = Resolve(type);
            _cachedType = type;
        }
        return _cachedField;
    }

    private static FieldInfo? Resolve(Type type)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            FieldInfo? field = current.GetField(
                "_start", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field is not null && typeof(TextPointer).IsAssignableFrom(field.FieldType)
                || field is not null && field.FieldType.Name == "ITextPointer")
            {
                return field;
            }
        }
        return null;
    }
}
