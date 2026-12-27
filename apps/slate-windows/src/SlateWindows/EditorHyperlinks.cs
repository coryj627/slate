// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>E-9: revision-local validation over an edit-tracking interval index.
/// AppliedRange is authoritative coverage, never an edit invalidation delta.</summary>
internal sealed class EditorHyperlinkTree
{
    private readonly SlateTextEditor _editor;
    private readonly EditorSemanticTextProvider _provider;
    private readonly AvalonDocumentBufferSession _session;
    private readonly SlateTextEditorAutomationPeer _root;
    private readonly TextSegmentCollection<EditorLinkSegment> _segments;
    private readonly HashSet<EditorHyperlinkPeer> _members = [];
    // The link peers whose children a client has enumerated: the only ones
    // holding a WPF child cache that an availability change must reset.
    private readonly HashSet<EditorHyperlinkPeer> _exposed = [];
    private long _validatedRevision = -1;
    private int _validatedStart;
    private int _validatedEnd;
    private long _fullRevision = -1;
    private int _nextId;
    private bool _unavailableEnumeration;
    internal bool WasExposed { get; private set; }

    // #2127: a link peer reaches these only through its tree, and its tree only
    // through this one weak handle, which every link of the tree shares.
    private readonly WeakReference<EditorHyperlinkTree> _self;
    internal SlateTextEditor Editor => _editor;
    internal EditorSemanticTextProvider TextProvider => _provider;
    internal TextDocument Document => _session.Document;

    internal EditorHyperlinkTree(SlateTextEditor editor, EditorSemanticTextProvider provider,
        AvalonDocumentBufferSession session, SlateTextEditorAutomationPeer root)
    {
        _editor = editor; _provider = provider; _session = session; _root = root;
        _segments = new(session.Document);
        _self = new(this);
    }

    internal static bool IsLink(EditorSemanticSpan span) => span.Kind is
        EditorSpanKind.Wikilink or EditorSpanKind.Link or EditorSpanKind.Embed
        or EditorSpanKind.Image or EditorSpanKind.Tag or EditorSpanKind.Citation;

    private void Ensure(int start, int end)
    {
        if (!_provider.CanRead) { return; }
        WasExposed = true;
        long revision = _session.Revision;
        if (_fullRevision == revision || _validatedRevision == revision
            && start >= _validatedStart && end <= _validatedEnd) { return; }

        EditorHighlightWindow window = _provider.Inspect(start, end);
        var candidates = _segments.FindOverlappingSegments(window.AppliedStartUtf16,
            window.AppliedLengthUtf16).ToArray();
        var previous = new Dictionary<(int Start, int End, Type Kind), EditorHyperlinkPeer>();
        var uniqueStarts = new Dictionary<(int Start, Type Kind), EditorHyperlinkPeer?>();
        foreach (EditorLinkSegment candidate in candidates)
        {
            if (candidate.Length <= 0) { continue; }
            previous.TryAdd((candidate.StartOffset, candidate.EndOffset, candidate.Peer.Kind), candidate.Peer);
            var startKey = (candidate.StartOffset, candidate.Peer.Kind);
            // Null marks an ambiguous start: no candidate may claim an extended span.
            if (!uniqueStarts.TryAdd(startKey, candidate.Peer)) { uniqueStarts[startKey] = null; }
        }
        var retained = new HashSet<EditorHyperlinkPeer>();
        var ancestors = new Stack<EditorHyperlinkPeer>();
        foreach (EditorSemanticSpan span in window.Spans.Where(IsLink)
            .OrderBy(span => span.StartUtf16).ThenByDescending(span => span.LengthUtf16)
            .ThenBy(span => span.Kind.GetType().Name, StringComparer.Ordinal))
        {
            int right = span.StartUtf16 + span.LengthUtf16;
            while (ancestors.Count > 0 && ancestors.Peek().End <= span.StartUtf16) { ancestors.Pop(); }
            // UIA needs a tree: equal/crossing intervals cannot be siblings and
            // containers simultaneously. Keep the first canonical projection.
            if (ancestors.TryPeek(out EditorHyperlinkPeer? enclosing)
                && (right > enclosing.End || span.StartUtf16 == enclosing.Start && right == enclosing.End)) { continue; }
            var key = (span.StartUtf16, right, span.Kind.GetType());
            if (!previous.TryGetValue(key, out EditorHyperlinkPeer? peer))
            {
                // Insertion at a TextSegment's end stays outside that segment.
                // A canonical tag may nevertheless grow through the insertion.
                // Reuse only an unambiguous surviving prefix, never an adjacent token.
                if (uniqueStarts.TryGetValue((span.StartUtf16, span.Kind.GetType()), out EditorHyperlinkPeer? prefix)
                    && prefix is not null && !retained.Contains(prefix) && prefix.End < right)
                {
                    peer = prefix;
                    peer.Segment.Length = span.LengthUtf16;
                }
            }
            if (peer is null)
            {
                peer = new(_self, span, ++_nextId);
                _segments.Add(peer.Segment);
                _members.Add(peer);
            }
            peer.Validate(span, revision, ancestors.TryPeek(out enclosing) ? enclosing : _root);
            retained.Add(peer);
            ancestors.Push(peer);
        }
        foreach (EditorLinkSegment old in candidates)
        {
            if (!retained.Contains(old.Peer))
            {
                _segments.Remove(old);
                _members.Remove(old.Peer);
                _exposed.Remove(old.Peer);
            }
        }
        _validatedRevision = revision;
        _validatedStart = window.AppliedStartUtf16;
        _validatedEnd = window.AppliedEndUtf16;
        if (_validatedStart == 0 && _validatedEnd == _provider.Length) { _fullRevision = revision; }
    }

    internal bool Contains(EditorHyperlinkPeer peer)
    {
        if (!_provider.CanRead || !_members.Contains(peer) || peer.Start >= peer.End) { return false; }
        if (peer.ValidatedRevision != _session.Revision) { Ensure(peer.Start, peer.End); }
        return _members.Contains(peer) && peer.ValidatedRevision == _session.Revision;
    }

    internal List<AutomationPeer> RootChildren()
    {
        WasExposed = true;
        if (!_provider.CanRead) { _unavailableEnumeration = true; return []; }
        _unavailableEnumeration = false;
        Ensure(0, _provider.Length);
        return _segments.Where(segment => ReferenceEquals(segment.Peer.Parent, _root))
            .Select(segment => (AutomationPeer)segment.Peer).ToList();
    }

    private EditorHyperlinkPeer[] Overlapping(int start, int end)
    {
        if (!_provider.CanRead) { return []; }
        Ensure(start, end);
        return _segments.FindOverlappingSegments(start, end - start)
            .Select(segment => segment.Peer)
            .Where(peer => peer.ValidatedRevision == _session.Revision
                && peer.Start < end && peer.End > start).ToArray();
    }

    internal EditorHyperlinkPeer? Enclosing(int start, int end)
    {
        int probeEnd = start == end ? Math.Min(_provider.Length, start + 1) : end;
        return Overlapping(start, probeEnd).Where(peer => peer.Start <= start && peer.End >= end)
            .MinBy(peer => peer.End - peer.Start);
    }

    internal IRawElementProviderSimple[] Children(int start, int end)
    {
        EditorHyperlinkPeer? enclosing = Enclosing(start, end);
        AutomationPeer parent = enclosing is null ? _root : enclosing;
        return Overlapping(start, end).Where(peer => ReferenceEquals(peer.Parent, parent))
            .Select(peer => peer.Provider).ToArray();
    }

    internal List<AutomationPeer> Children(EditorHyperlinkPeer parent)
    {
        parent.VerifyLive();
        _exposed.Add(parent);
        return Overlapping(parent.Start, parent.End).Where(peer => ReferenceEquals(peer.Parent, parent))
            .Select(peer => (AutomationPeer)peer).ToList();
    }

    internal ITextRangeProvider RangeFromChild(IRawElementProviderSimple child)
    {
        if (child is null || _root.ChildPeerFromProvider(child) is not EditorHyperlinkPeer peer || !Contains(peer))
        { throw new ArgumentException("Not a current child of this editor.", nameof(child)); }
        return _provider.Range(peer.Start, peer.End);
    }

    internal void InvalidateChildren()
    {
        // No semantic parse here: this is the stable publication boundary.
        // This runs on every composition start and finish — every keystroke —
        // so it resets the root and the peers a client has enumerated, never
        // every link in the document.
        WpfEditorPeerConnection.InvalidateChildren(_root);
        foreach (EditorHyperlinkPeer peer in _exposed) { WpfEditorPeerConnection.InvalidateChildren(peer); }
        _exposed.Clear();
    }

    /// <summary>
    /// On the editor dispatcher, discard a root result cached while CanRead was
    /// false, once reads resume. Repeated resumption leaves a readable cache intact.
    /// </summary>
    internal void InvalidateUnavailableChildren()
    {
        if (!_unavailableEnumeration || !_provider.CanRead) { return; }
        _unavailableEnumeration = false;
        // Empty update groups have no text revision to publish. Only discard the
        // unavailable root result; ordinary edits must not walk the whole index.
        WpfEditorPeerConnection.InvalidateChildren(_root);
    }
}

internal sealed class EditorLinkSegment(EditorHyperlinkPeer peer, int start, int length) : TextSegment
{
    internal EditorHyperlinkPeer Peer { get; } = peer;
    internal void Initialize() { StartOffset = start; Length = length; }
}

/// <summary>One native child; text, selection, units and geometry stay with AvalonEdit.</summary>
internal sealed class EditorHyperlinkPeer : AutomationPeer, IInvokeProvider, IValueProvider
{
    // #2127: the peer holds its tree only weakly, and no session or document of
    // its own, so a UI Automation client still holding this element after its
    // note was replaced keeps the replaced session and document alive through
    // nothing the peer holds. The editor's own peer holds the current tree, and
    // the peer still reaches that editor's peer through its Parent.
    private readonly WeakReference<EditorHyperlinkTree> _tree;
    private readonly int _id;
    private EditorSemanticSpan _span;
    internal EditorLinkSegment Segment { get; }
    internal Type Kind { get; }
    internal int Start => Segment.StartOffset;
    internal int End => Segment.EndOffset;
    internal long ValidatedRevision { get; private set; }
    internal AutomationPeer Parent { get; private set; } = null!;

    internal EditorHyperlinkPeer(WeakReference<EditorHyperlinkTree> tree, EditorSemanticSpan span, int id)
    {
        _tree = tree; _span = span; _id = id;
        Kind = span.Kind.GetType();
        Segment = new(this, span.StartUtf16, span.LengthUtf16);
        Segment.Initialize();
    }

    internal void Validate(EditorSemanticSpan span, long revision, AutomationPeer parent)
    {
        _span = span; ValidatedRevision = revision; Parent = parent;
    }

    /// <summary>The tree this link is a current member of. A link whose tree is
    /// gone, or whose note was replaced, is not available.</summary>
    internal EditorHyperlinkTree VerifyLive() =>
        _tree.TryGetTarget(out EditorHyperlinkTree? tree) && tree.Contains(this)
            ? tree
            : throw new ElementNotAvailableException("The editor link is no longer available.");

    internal IRawElementProviderSimple Provider
    {
        get
        {
            EditorHyperlinkTree tree = VerifyLive();
            if (Parent is EditorHyperlinkPeer link) { _ = link.Provider; }
            else { _ = tree.TextProvider.EnclosingElement; }
            WpfEditorPeerConnection.Connect(this, Parent);
            return ProviderFromPeer(this);
        }
    }

    private string? DestinationIn(EditorHyperlinkTree tree) => tree.Editor.InteractionSession?.DestinationFor(_span);
    public override object? GetPattern(PatternInterface patternInterface)
    {
        EditorHyperlinkTree tree = VerifyLive();
        return patternInterface == PatternInterface.Invoke
            || patternInterface == PatternInterface.Value && DestinationIn(tree) is not null ? this : null;
    }
    public bool IsReadOnly { get { VerifyLive(); return true; } }
    public string Value => DestinationIn(VerifyLive()) ?? string.Empty;
    public void SetValue(string value) { VerifyLive(); throw new InvalidOperationException("Link destinations are read-only."); }
    public void Invoke()
    {
        EditorHyperlinkTree tree = VerifyLive();
        SlateTextEditor editor = tree.Editor;
        if (!editor.IsEnabled) { throw new ElementNotEnabledException(); }
        EditorInteractionCoordinator? interactions = editor.InteractionSession;
        long revision = ValidatedRevision;
        editor.Dispatcher.BeginInvoke(() =>
        {
            if (!tree.Contains(this) || ValidatedRevision != revision || !editor.IsEnabled || interactions is null
                || !ReferenceEquals(interactions, editor.InteractionSession) || interactions.IsDisposed) { return; }
            if (interactions.ActivateSpan(_span)) { RaiseAutomationEvent(AutomationEvents.InvokePatternOnInvoked); }
        });
    }

    protected override string GetNameCore()
    {
        TextDocument document = VerifyLive().Document;
        int length = Math.Min(End - Start, 512);
        if (length < End - Start && char.IsHighSurrogate(document.GetCharAt(Start + length - 1))) { length--; }
        string text = document.GetText(Start, length);
        return length < End - Start ? text + "…" : text;
    }
    protected override AutomationControlType GetAutomationControlTypeCore() { VerifyLive(); return AutomationControlType.Hyperlink; }
    protected override string GetClassNameCore() { VerifyLive(); return "EditorHyperlink"; }
    protected override string GetAutomationIdCore() { VerifyLive(); return "EditorLink" + _id; }
    protected override Rect GetBoundingRectangleCore()
    {
        EditorHyperlinkTree tree = VerifyLive();
        // A background tab or a collapsed pane has no layout: offscreen, as
        // GetVisibleRanges reports, never AvalonEdit's layout exception.
        if (!tree.Editor.IsVisible || PresentationSource.FromVisual(tree.Editor) is null) { return Rect.Empty; }
        double[] rectangles;
        try { rectangles = tree.TextProvider.Range(Start, End).GetBoundingRectangles(); }
        catch (VisualLinesInvalidException) { return Rect.Empty; }
        Rect result = Rect.Empty;
        for (int index = 0; index + 3 < rectangles.Length; index += 4)
        { result.Union(new Rect(rectangles[index], rectangles[index + 1], rectangles[index + 2], rectangles[index + 3])); }
        return result;
    }
    protected override bool IsOffscreenCore() => GetBoundingRectangleCore().IsEmpty;
    protected override bool IsEnabledCore() => VerifyLive().Editor.IsEnabled;
    protected override bool IsControlElementCore() { VerifyLive(); return true; }
    protected override bool IsContentElementCore() { VerifyLive(); return true; }
    protected override bool IsKeyboardFocusableCore() { VerifyLive(); return false; }
    protected override bool HasKeyboardFocusCore() { VerifyLive(); return false; }
    protected override string GetAcceleratorKeyCore() { VerifyLive(); return ""; }
    protected override string GetAccessKeyCore() { VerifyLive(); return ""; }
    protected override string GetHelpTextCore() { VerifyLive(); return ""; }
    protected override string GetItemStatusCore() { VerifyLive(); return ""; }
    protected override string GetItemTypeCore() { VerifyLive(); return ""; }
    protected override List<AutomationPeer> GetChildrenCore() => VerifyLive().Children(this);
    protected override Point GetClickablePointCore() { VerifyLive(); return new(double.NaN, double.NaN); }
    protected override AutomationOrientation GetOrientationCore() { VerifyLive(); return AutomationOrientation.None; }
    protected override bool IsPasswordCore() { VerifyLive(); return false; }
    protected override bool IsRequiredForFormCore() { VerifyLive(); return false; }
    protected override AutomationPeer GetLabeledByCore() { VerifyLive(); return null!; }
    protected override void SetFocusCore()
    {
        SlateTextEditor editor = VerifyLive().Editor;
        if (!editor.IsEnabled) { throw new ElementNotEnabledException(); }
        editor.CaretOffset = Start;
        editor.FocusInputOwner();
    }
}

/// <summary>A-7: connect a known canonical descendant without walking the entire document.</summary>
internal static class WpfEditorPeerConnection
{
    // Nullable, never throwing from the type initializer: a WPF servicing
    // change to these internal names must degrade the connection on the UIA
    // path, not raise a TypeInitializationException from the keystroke path
    // that invalidates availability.
    private static readonly MethodInfo? SetParent = typeof(AutomationPeer).GetMethod("TrySetParentInfo",
        BindingFlags.Instance | BindingFlags.NonPublic, [typeof(AutomationPeer)]);
    private static readonly PropertyInfo? ChildrenValid = typeof(AutomationPeer).GetProperty("ChildrenValid",
        BindingFlags.Instance | BindingFlags.NonPublic);

    [ThreadStatic]
    internal static int InvalidationCountForCensus;

    /// <summary>Whether the running WPF still carries the internal members
    /// this connection relies on (the census that pins the reflection contract).</summary>
    internal static bool WpfInternalsResolved => SetParent is not null && ChildrenValid is not null;

    // ResetChildrenCache eagerly rebuilds the entire subtree. Marking WPF's
    // existing validity bit defers that work until an actual navigation
    // request; without the bit, the eager reset is the fallback.
    internal static void InvalidateChildren(AutomationPeer peer)
    {
        InvalidationCountForCensus++;
        if (ChildrenValid is null) { peer.ResetChildrenCache(); return; }
        ChildrenValid.SetValue(peer, false);
    }

    internal static void Connect(AutomationPeer child, AutomationPeer parent) =>
        (SetParent ?? throw new InvalidOperationException("WPF's peer connection contract changed.")).Invoke(child, [parent]);
}
