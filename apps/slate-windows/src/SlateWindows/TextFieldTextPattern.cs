// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation.Text;
using System.Windows.Controls;
using System.Windows.Media;

namespace SlateWindows;

/// <summary>
/// #2067: every WPF text field's Text pattern answers an array wherever WPF's own answers null.
/// WPF's text range adaptor answers <c>ITextRangeProvider.GetChildren</c> with null when the range
/// holds no element that is an automation child, and Narrator abandons a selection's announcement
/// on that null: Ctrl+A in the Files filter was silent, and with an empty array in its place
/// Narrator says "body selected" (measured on 2026-11-25). UI Automation's classic client API
/// hands every client an empty array either way, so only the provider can see the difference.
/// <para>
/// WPF serves every Text pattern request through one private static table,
/// <c>AutomationPeer.s_patternInfo</c>, whose Text entry wraps a peer's provider in WPF's own
/// wrapper, the one that runs each call on the element's dispatcher. <see cref="Initialize"/>
/// replaces that entry's wrap function once at startup, so a provider reaches WPF's wrapper
/// behind <see cref="TextFieldTextProvider"/>, which never answers a null array: every
/// <c>TextBox</c>, <c>RichTextBox</c> and <c>PasswordBox</c>, whose peers serve WPF's text
/// adaptor (a <c>TextBlock</c>'s peer serves no Text pattern). Only WPF's own provider is
/// decorated (<see cref="Decorate"/>): the app's providers (the reading view's and the editor's)
/// and AvalonEdit's, which the editor serves without a session, pass as they are.
/// WPF's wrapper stays outermost. Once a range answers an array, Narrator asks for its
/// rectangles, so WPF is asked for them only near what is on screen
/// (<see cref="TextFieldTextProvider.VisibleSpan"/>), never for every line of a long field.
/// </para>
/// <para>
/// The owner accepted the private static for this (CB-46, 2026-12-24) with a fact that fails
/// loudly if WPF's shape changes. As with <see cref="Reading.MathMlUiaProperty"/>, every
/// assumption is checked, any miss turns the hook off and logs, never crashes, and
/// <see cref="IsActive"/> is what that fact asserts.
/// </para>
/// </summary>
internal static class TextFieldTextPattern
{
    private static string? _inactiveReason = "not initialized";

    /// <summary>True once the Text pattern's entry wraps through the decorator; the guard fact
    /// asserts this.</summary>
    public static bool IsActive => _inactiveReason is null;

    /// <summary>Why the hook is off, for the guard fact's failure message.</summary>
    public static string? InactiveReason => _inactiveReason;

    /// <summary>Idempotent; call once before the first window exists. Never throws.</summary>
    public static void Initialize()
    {
        if (_inactiveReason is null)
        {
            return;
        }

        try
        {
            InstallWrap();
            _inactiveReason = null;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or MissingMemberException
                or ArgumentException
                or TypeLoadException
                or MemberAccessException)
        {
            _inactiveReason = $"{exception.GetType().Name}: {FailureDetail.Of(exception)}";
            HostLog.Write(HostDiagnosticEvent.TextFieldTextPatternUnavailable, exception);
        }
    }

    /// <summary>
    /// The table's Text entry is a <c>PatternInfo</c> whose <c>WrapObject</c> field holds WPF's
    /// <c>TextProviderWrapper.Wrap(AutomationPeer, object)</c>. The field is given a delegate of
    /// its own type that decorates the provider and then calls WPF's wrap. Every assumption is
    /// checked; a miss throws into the guarded caller.
    /// </summary>
    private static void InstallWrap()
    {
        FieldInfo table = typeof(AutomationPeer).GetField(
            "s_patternInfo", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMemberException(
                "AutomationPeer.s_patternInfo is gone: dotnet/wpf changed shape.");
        if (table.GetValue(null) is not Hashtable patterns)
        {
            throw new InvalidOperationException(
                "AutomationPeer.s_patternInfo is not a Hashtable: dotnet/wpf changed shape.");
        }

        object entry = patterns[TextPatternIdentifiers.Pattern.Id]
            ?? throw new InvalidOperationException(
                "AutomationPeer.s_patternInfo has no Text pattern entry: dotnet/wpf changed shape.");
        FieldInfo wrapField = entry.GetType().GetField(
            "WrapObject", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            ?? throw new MissingMemberException(
                "The Text pattern entry has no WrapObject field: dotnet/wpf changed shape.");
        if (wrapField.GetValue(entry) is not Delegate wpfs)
        {
            throw new InvalidOperationException(
                "The Text pattern entry's WrapObject is not a delegate: dotnet/wpf changed shape.");
        }

        var wrap = new DecoratingWrap(
            wpfs.Method.CreateDelegate<Func<AutomationPeer, object, object>>(wpfs.Target));
        MethodInfo method = typeof(DecoratingWrap).GetMethod(nameof(DecoratingWrap.Wrap))!;

        // A reference write, once, on the UI thread before any peer exists.
        wrapField.SetValue(entry, Delegate.CreateDelegate(wrapField.FieldType, wrap, method));
    }

    /// <summary>WPF's own text provider, decorated with the field its peer owns; anything else as
    /// it is. WPF's text adaptor (<c>MS.Internal.Automation.TextAdaptor</c>, internal) is the only
    /// Text pattern provider in PresentationFramework (dotnet/wpf, read on 2026-12-27), so the
    /// check is that assembly, named by a public type in it. The app's own providers answer arrays
    /// already and unwrap only their own ranges. AvalonEdit's TextArea peer, the editor's Text
    /// pattern without a session, answers its ranges' children as an array itself and throws on
    /// <c>RangeFromPoint</c>, which the rectangle bound asks.</summary>
    internal static object Decorate(AutomationPeer? peer, object iface) =>
        iface is ITextProvider text && text.GetType().Assembly == typeof(TextBox).Assembly
            ? new TextFieldTextProvider(text, (peer as UIElementAutomationPeer)?.Owner)
            : iface;

    private sealed class DecoratingWrap(Func<AutomationPeer, object, object> wpfs)
    {
        public object Wrap(AutomationPeer peer, object iface) => wpfs(peer, Decorate(peer, iface));
    }
}

/// <summary>A decorator over WPF's own Text pattern provider, its text adaptor. It answers itself
/// only where it must: an empty array where the provider answers null, the ranges it hands out
/// wrapped and the ranges it is handed unwrapped, and a range's rectangles asked of WPF only for
/// the part of the range near what is on screen (<see cref="VisibleSpan"/>). Everything else goes
/// straight to WPF's object.</summary>
internal sealed class TextFieldTextProvider(ITextProvider inner, UIElement? field = null) : ITextProvider
{
    /// <summary>The provider decorated, for the facts that compare answers with it.</summary>
    internal ITextProvider Inner => inner;

    public ITextRangeProvider DocumentRange => TextFieldTextRange.Wrap(inner.DocumentRange, this)!;

    public SupportedTextSelection SupportedTextSelection => inner.SupportedTextSelection;

    public ITextRangeProvider[] GetSelection() => TextFieldTextRange.WrapAll(inner.GetSelection(), this);

    public ITextRangeProvider[] GetVisibleRanges() => TextFieldTextRange.WrapAll(inner.GetVisibleRanges(), this);

    public ITextRangeProvider RangeFromChild(IRawElementProviderSimple childElement) =>
        TextFieldTextRange.Wrap(inner.RangeFromChild(childElement), this)!;

    public ITextRangeProvider RangeFromPoint(Point point) =>
        TextFieldTextRange.Wrap(inner.RangeFromPoint(point), this)!;

    /// <summary>
    /// #2067: the span of the field's text near what is on screen, as WPF's own two ranges at the
    /// corners of the visible area, each moved out by two of WPF's Line units; empty when no part
    /// of the field is on screen; null when the field is unknown or not shown, or when WPF cannot
    /// place a point in it, so the caller serves WPF's own answer. WPF answers a
    /// range's rectangles by walking every line of it on the UI thread (459 ms for a 3,000-line
    /// box in a scroll viewer, measured) and keeps only the visible ones (13 there); an ancestor
    /// scroll viewer does not clip the field's peer rectangle (measured), so the visible area is
    /// the field's rectangle on screen cut by every ancestor that clips: a scroll content
    /// presenter, an element that clips to its bounds, and the root. WPF's <c>RangeFromPoint</c>
    /// snaps to the nearest position, inside the field or outside it (measured), and throws
    /// exactly <c>ArgumentException</c> when it has no valid text view or finds no position there
    /// (dotnet/wpf, read; a collapsed parent alone does not cause it, measured); points and
    /// rectangles are
    /// physical screen pixels, as <c>PointToScreen</c> gives them (measured at 200%). Two lines
    /// out keep a line that only touches an edge, which WPF may answer zero high there.
    /// </summary>
    internal ITextRangeProvider[]? VisibleSpan()
    {
        if (field is null || PresentationSource.FromVisual(field) is not { RootVisual: Visual root })
        {
            return null;
        }

        Rect view = OnScreen(field);
        for (DependencyObject? at = VisualTreeHelper.GetParent(field); at is Visual ancestor; at = VisualTreeHelper.GetParent(at))
        {
            if (ancestor is ScrollContentPresenter || ReferenceEquals(ancestor, root) || ancestor is UIElement { ClipToBounds: true })
            {
                view.Intersect(OnScreen(ancestor));
            }
        }

        if (view.IsEmpty || view.Width < 2 || view.Height < 2)
        {
            return [];
        }

        ITextRangeProvider first;
        ITextRangeProvider last;
        try
        {
            first = inner.RangeFromPoint(new Point(view.Left + 1, view.Top + 1));
            last = inner.RangeFromPoint(new Point(view.Right - 1, view.Bottom - 1));
        }
        catch (ArgumentException exception) when (exception.GetType() == typeof(ArgumentException))
        {
            // Only WPF's throw for a point it cannot place; a wrong range of ours, refused with
            // the same type in CompareEndpoints or MoveEndpointByRange, stays outside this catch.
            return null;
        }

        if (first.CompareEndpoints(TextPatternRangeEndpoint.Start, last, TextPatternRangeEndpoint.Start) > 0)
        {
            (first, last) = (last, first);
        }

        first.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Line, -2);
        last.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 2);
        return [first, last];
    }

    private static Rect OnScreen(Visual element)
    {
        Size size = element is UIElement shown ? shown.RenderSize : default;
        return new Rect(element.PointToScreen(new Point(0, 0)), element.PointToScreen(new Point(size.Width, size.Height)));
    }
}

/// <summary>One decorated range. It answers itself <see cref="GetChildren"/> and
/// <see cref="GetBoundingRectangles"/>, wraps the ranges it returns and unwraps the ranges it is
/// handed (WPF's adaptor refuses any range but its own); every other member goes straight to
/// WPF's range.</summary>
internal sealed class TextFieldTextRange(ITextRangeProvider inner, TextFieldTextProvider? view = null) : ITextRangeProvider
{
    internal ITextRangeProvider Inner => inner;

    internal static ITextRangeProvider? Wrap(ITextRangeProvider? range, TextFieldTextProvider? provider) =>
        range is null ? null : new TextFieldTextRange(range, provider);

    internal static ITextRangeProvider[] WrapAll(ITextRangeProvider[]? ranges, TextFieldTextProvider? provider) =>
        ranges is null ? [] : Array.ConvertAll(ranges, range => Wrap(range, provider)!);

    public ITextRangeProvider Clone() => new TextFieldTextRange(inner.Clone(), view);

    public bool Compare(ITextRangeProvider range) => inner.Compare(Unwrap(range));

    public int CompareEndpoints(
        TextPatternRangeEndpoint endpoint,
        ITextRangeProvider targetRange,
        TextPatternRangeEndpoint targetEndpoint) =>
        inner.CompareEndpoints(endpoint, Unwrap(targetRange), targetEndpoint);

    public void ExpandToEnclosingUnit(TextUnit unit) => inner.ExpandToEnclosingUnit(unit);

    public ITextRangeProvider? FindAttribute(int attribute, object value, bool backward) =>
        Wrap(inner.FindAttribute(attribute, value, backward), view);

    public ITextRangeProvider? FindText(string text, bool backward, bool ignoreCase) =>
        Wrap(inner.FindText(text, backward, ignoreCase), view);

    public object? GetAttributeValue(int attributeId) => inner.GetAttributeValue(attributeId);

    /// <summary>
    /// #2067: the rectangles of the range's visible lines, UI Automation's contract, exactly as
    /// WPF answers them, without WPF walking every line of a long range: Narrator asks for a
    /// selection's rectangles once <see cref="GetChildren"/> answers an array. WPF is asked only
    /// for the part of the range inside <see cref="TextFieldTextProvider.VisibleSpan"/>, and a
    /// range wholly outside it answers none. A caret, and a field that is unknown, not shown, or
    /// whose layout WPF cannot read, keep WPF's own answer; null comes back as an empty array.
    /// </summary>
    public double[] GetBoundingRectangles()
    {
        if (view is null
            || inner.CompareEndpoints(TextPatternRangeEndpoint.Start, inner, TextPatternRangeEndpoint.End) == 0
            || view.VisibleSpan() is not { } span)
        {
            return inner.GetBoundingRectangles() ?? [];
        }

        if (span.Length == 0
            || inner.CompareEndpoints(TextPatternRangeEndpoint.End, span[0], TextPatternRangeEndpoint.Start) <= 0
            || inner.CompareEndpoints(TextPatternRangeEndpoint.Start, span[1], TextPatternRangeEndpoint.End) >= 0)
        {
            return [];
        }

        ITextRangeProvider part = inner.Clone();
        if (part.CompareEndpoints(TextPatternRangeEndpoint.Start, span[0], TextPatternRangeEndpoint.Start) < 0)
        {
            part.MoveEndpointByRange(TextPatternRangeEndpoint.Start, span[0], TextPatternRangeEndpoint.Start);
        }

        if (part.CompareEndpoints(TextPatternRangeEndpoint.End, span[1], TextPatternRangeEndpoint.End) > 0)
        {
            part.MoveEndpointByRange(TextPatternRangeEndpoint.End, span[1], TextPatternRangeEndpoint.End);
        }

        return part.GetBoundingRectangles() ?? [];
    }

    public IRawElementProviderSimple GetEnclosingElement() => inner.GetEnclosingElement();

    public string GetText(int maxLength) => inner.GetText(maxLength);

    public int Move(TextUnit unit, int count) => inner.Move(unit, count);

    public int MoveEndpointByUnit(TextPatternRangeEndpoint endpoint, TextUnit unit, int count) =>
        inner.MoveEndpointByUnit(endpoint, unit, count);

    public void MoveEndpointByRange(
        TextPatternRangeEndpoint endpoint,
        ITextRangeProvider targetRange,
        TextPatternRangeEndpoint targetEndpoint) =>
        inner.MoveEndpointByRange(endpoint, Unwrap(targetRange), targetEndpoint);

    public void Select() => inner.Select();

    public void AddToSelection() => inner.AddToSelection();

    public void RemoveFromSelection() => inner.RemoveFromSelection();

    public void ScrollIntoView(bool alignToTop) => inner.ScrollIntoView(alignToTop);

    /// <summary>An array, never null: WPF's adaptor answers null when the range holds no element
    /// that is an automation child, and Narrator abandons a selection's announcement on it. A
    /// range that holds children keeps the provider's array.</summary>
    public IRawElementProviderSimple[] GetChildren() => inner.GetChildren() ?? [];

    private static ITextRangeProvider Unwrap(ITextRangeProvider range) =>
        range is TextFieldTextRange decorated ? decorated.Inner : range;
}
