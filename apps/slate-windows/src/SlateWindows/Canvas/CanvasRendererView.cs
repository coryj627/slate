// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Media;
using uniffi.slate_uniffi;

namespace SlateWindows.Canvas;

/// <summary>
/// The visual projection (§D TD-6): a FrameworkElement drawing the
/// installed presentation state — DrawingVisual per materialized card,
/// the edge layer, the labelled edges' chips (#1721), and the
/// screen-space selection ring — with the
/// engine as its ONLY data source (D1: peers and pixels read one
/// installed state; no live authority is consulted in a draw pass).
/// DD-1: DrawingContext, no WebView, no SVG.
/// </summary>
internal sealed class CanvasRendererView : FrameworkElement
{
    private readonly CanvasPresentationEngine _engine;
    private TextScaleService? _textScale;
    private bool _themeAttached;
    private int _themeRevision;
    private readonly VisualCollection _visuals;
    private readonly DrawingVisual _cards;
    private readonly DrawingVisual _edges;
    private readonly DrawingVisual _chips;
    private readonly DrawingVisual _ring;
    private CanvasDocumentViewModel? _model;

    public CanvasRendererView()
    {
        // #1778: this draws in OnRender, so nothing else keeps it inside its pane, for
        // painting or for the pointer.
        ClipToBounds = true;
        Focusable = true;
        System.Windows.Automation.AutomationProperties.SetAutomationId(
            this, "CanvasVisualBoard");
        _engine = new CanvasPresentationEngine();
        Loaded += (_, _) =>
        {
            AttachTextScale();
            AttachTheme();
        };
        Unloaded += (_, _) =>
        {
            DetachTextScale();
            DetachTheme();
        };
        _engine.StateInstalled += OnStateInstalled;
        _visuals = new VisualCollection(this);
        _edges = new DrawingVisual();
        _cards = new DrawingVisual();
        _chips = new DrawingVisual();
        _ring = new DrawingVisual();
        // Bottom to top: the connections' lines, the cards, the connections' label chips over
        // the cards they cross (#1721), and the selection ring over everything.
        _ = _visuals.Add(_edges);
        _ = _visuals.Add(_cards);
        _ = _visuals.Add(_chips);
        _ = _visuals.Add(_ring);
        SizeChanged += (_, e) => _engine.CommitViewport(
            v => v.WithViewSize(e.NewSize.Width, e.NewSize.Height));
        IsVisibleChanged += OnIsVisibleChanged;
        _tooltipGate = new ShellPopupGate(this, UpdateTooltip);
        _tooltipText = new System.Windows.Controls.TextBlock
        {
            Padding = new Thickness(6, 4, 6, 4),
            MaxWidth = 360,
            TextWrapping = TextWrapping.Wrap,
        };
        var tooltipBorder = new System.Windows.Controls.Border
        {
            Child = _tooltipText,
            BorderThickness = new Thickness(1),
        };
        tooltipBorder.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Slate.SurfaceBrush");
        tooltipBorder.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "Slate.BorderBrush");
        _tooltipText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Slate.TextBrush");
        _tooltip = new System.Windows.Controls.Primitives.Popup
        {
            Child = tooltipBorder,
            PlacementTarget = this,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
            StaysOpen = true,
        };
        // HOVERABLE (1.4.13): the pointer travelling ONTO the tooltip
        // is itself a trigger, so arriving there never closes it.
        tooltipBorder.MouseEnter += (_, _) => _pointerOnTooltip = true;
        tooltipBorder.MouseLeave += (_, _) =>
        {
            // A leave the pointer never made (the popup moved or laid out again under it) keeps
            // the tooltip (CB-36).
            if (PointerIsOnTheTooltip())
            {
                return;
            }
            _pointerOnTooltip = false;
            UpdateTooltip();
        };
        // R-12 (#1256, OD-3): the board's card menu EXISTS from here and
        // is refilled per request (see OnMenuOpening) — WPF opens the menu
        // that exists when a request arrives.
        ContextMenu = _menu;
        AddHandler(
            ContextMenuOpeningEvent,
            new System.Windows.Controls.ContextMenuEventHandler(OnMenuOpening),
            handledEventsToo: false);
    }

    /// <summary>The bound document's publication intake: records the
    /// publication's document, then hands it to the engine. It runs on
    /// whatever thread applied the publication.</summary>
    private Action<CanvasPublication>? _forwardPublication;

    /// <summary>Which document each publication this board was handed came
    /// from. The engine installs off the dispatcher, so for a moment after
    /// the board moves to another canvas its installed state is still the
    /// previous canvas's; a board peer reads the installed scene only when
    /// it is its own document's (#1277, codex round 2). The document is held
    /// WEAKLY: the engine keeps its installed publication after the board
    /// moves on or tears down, and that must not keep a closed canvas alive
    /// (codex round 8).</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        CanvasPublication, WeakReference<CanvasDocumentViewModel>> _publicationDocuments = new();

    private void ForwardPublication(CanvasDocumentViewModel document, CanvasPublication publication)
    {
        // One entry per publication: a publication forwarded again (the
        // board returning to its document) replaces its own. Both calls run
        // on the UI thread that applies publications.
        _publicationDocuments.Remove(publication);
        _publicationDocuments.Add(publication, new WeakReference<CanvasDocumentViewModel>(document));
        _engine.OnPublicationApplied(publication);
    }

    /// <summary>The document the INSTALLED state was built from — null
    /// before any install, or for a source this board was never handed.</summary>
    internal CanvasDocumentViewModel? InstalledDocument =>
        _engine.Current is { } state
        && _publicationDocuments.TryGetValue(state.Source, out WeakReference<CanvasDocumentViewModel>? owner)
        && owner.TryGetTarget(out CanvasDocumentViewModel? document)
            ? document
            : null;

    /// <summary>The installed scene, only while it is the bound document's —
    /// what every peer-surface read answers from, so nothing is minted,
    /// found or realized against the previous canvas's scene during a
    /// switch.</summary>
    private CanvasPopulation? BoundPopulation =>
        _model is { } document && ReferenceEquals(InstalledDocument, document)
            ? _engine.Current?.Source.Loaded?.Population
            : null;

    /// <summary>The pane's document. Attach subscribes the engine to
    /// the post-apply notification; detach unsubscribes and disposes
    /// nothing shared — the engine and the text-scale service belong
    /// to THIS view and die with it.</summary>
    internal CanvasDocumentViewModel? Model
    {
        get => _model;
        set
        {
            if (ReferenceEquals(_model, value))
            {
                return;
            }
            if (_model is { } old)
            {
                old.PublicationApplied -= _forwardPublication;
                old.ModeVisibleChanged -= OnModeVisibleChanged;
                LeaveDocument(old);
            }
            // A reveal owed to the old document's seat is not this one's
            // (#1271, review round 2); a teardown sets null and lands here too.
            // So is a realization owed to the old document's key.
            _owedReveal = null;
            _owedRealization = null;
            // What the pointer was over, and a tooltip it held open, are the old document's: the
            // tooltip closes now, and the next pointer move or install asks again.
            _hoverKey = null;
            _lastPointer = null;
            _pointerOnTooltip = false;
            _tooltipSubject = null;
            _tooltip.IsOpen = false;
            _model = value;
            _forwardPublication = null;
            if (value is not null)
            {
                _forwardPublication = publication => ForwardPublication(value, publication);
                value.PublicationApplied += _forwardPublication;
                value.ModeVisibleChanged += OnModeVisibleChanged;
                ForwardPublication(value, value.AppliedPublication ?? CanvasPublication.Seed());
                _engine.CommitTransient(value.Transient);
                ReturnToDocument(value);
            }
            // The old document's peers leave the board's cached children now,
            // not at the next install — which a board left with no document
            // never gets — so nothing here keeps a closed canvas alive (codex
            // round 8).
            RefreshAutomationChildren();
        }
    }

    /// <summary>§F TF-5 (F10): the ONE aggregate observable's
    /// consumer — every mode-visible transition lands here once and
    /// becomes one derived install: pixels, edges, ring, hit shapes
    /// and a11y frames move together or not at all.</summary>
    private void OnModeVisibleChanged() => _engine.CommitTransient(_model?.Transient);

    /// <summary>This view's engine — the surface view routes
    /// ViewportCommand here (D7's structural addressing: the peer or
    /// verb acts on the pane it belongs to).</summary>
    internal CanvasPresentationEngine Engine => _engine;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == VisibilityProperty)
        {
            RefreshAutomationChildren();
        }
    }

    protected override int VisualChildrenCount => _visuals.Count;

    protected override Visual GetVisualChild(int index) => _visuals[index];

    /// <summary>D1's consumer side: an install redraws EVERYTHING from
    /// the new state — pixels, hit shapes and the ring agree in one
    /// pass, and DD-7 makes every transform a state-jump, so no
    /// intermediate frame exists to disagree.</summary>
    private void OnStateInstalled(
        CanvasPresentationState? was, CanvasPresentationState state)
    {
        _ = was;
        DrawCards(state);
        DrawEdges(state);
        DrawChips(state);
        DrawRing(state);
        RefreshAutomationChildren();
        RetireReleasedTombstones(state);
        // The tooltip revalidates on EVERY install: the selection
        // trigger, the truncation set and the content's validity all
        // derive from the state that just landed (ID-9's
        // becomes-invalid arm), and so does what lies under a still
        // pointer (CB-36).
        RevalidateHover();
        UpdateTooltip();
        // A reveal owed to a card the previous state lacked is paid by
        // the first install that has it (#1271, review round 2).
        PayOwedReveal();
        // So is a realization asked for while the board still showed the
        // scene the document had already replaced (codex round 4).
        PayOwedRealization();
    }

    /// <summary>WPF caches the board's children. Refresh after the winning
    /// install or its own visibility change, before a selection provider
    /// needs to connect a newly materialized card through that child list.
    /// Keep the existing peer identities and do not create a peer merely
    /// because the renderer changed.</summary>
    /// <remarks>
    /// Not <c>ResetChildrenCache</c>: with a structure-changed listener
    /// present, its per-child diff hands each newly windowed card's provider
    /// to UIA, and a provider holds its peer strongly, so every card the
    /// board ever windowed stayed live and became a retained tombstone at the
    /// next realization. The cache is rebuilt without that diff, and a
    /// changed child list raises the container's one children-invalidated
    /// event instead (contract 34 D3), after which clients re-walk and hold
    /// only what they keep.
    /// </remarks>
    private void RefreshAutomationChildren()
    {
        if (System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(this)
            is not CanvasRendererAutomationPeer board)
        {
            return;
        }
        System.Collections.Generic.List<System.Windows.Automation.Peers.AutomationPeer> before =
            board.GetChildren() ?? [];
        WpfEditorPeerConnection.InvalidateChildren(board);
        if (!before.SequenceEqual(board.GetChildren() ?? []))
        {
            board.RaiseChildrenInvalidated();
        }
    }

    /// <summary>D3's retirement rule, the state half: a retained key whose
    /// peer nothing holds any more loses its tombstone in the next install,
    /// rather than riding every later derive and draw. Runs after the
    /// children refresh, which holds every windowed card's peer.</summary>
    private void RetireReleasedTombstones(CanvasPresentationState state)
    {
        if (state.Retained.All(PeerIsLive))
        {
            return;
        }
        _engine.CommitRetained(
            System.Collections.Immutable.ImmutableHashSet.CreateRange(state.Retained.Where(PeerIsLive)));
    }

    /// <summary>The cards layer's drawing as the last install painted it, one child per card in
    /// paint order (#1838's fact reads the order here, not by the layer's index).</summary>
    internal Drawing? CardsDrawingForTests => _cards.Drawing;

    private void DrawCards(CanvasPresentationState state)
    {
        using DrawingContext context = _cards.RenderOpen();
        _truncated.Clear();
        CanvasPopulation? population = state.Source.Loaded?.Population;
        if (population is null)
        {
            return;
        }
        double zoom = state.Viewport.Zoom;
        double panX = state.Viewport.PanX;
        double panY = state.Viewport.PanY;
        double fontSize = 12.0 * TextScaleService.CurrentFactor * zoom;
        var matched = MatchedIds(state);
        // D9 (#1838): paint in core's scene order, the order hit testing walks, so a group
        // listed before its members is painted under them. The placements are a dictionary,
        // whose order is a string-hash order that changes from process to process; they are
        // only looked up here, never walked.
        foreach (CanvasSceneNode node in population.SceneNodes)
        {
            if (!state.Topology.Placements.TryGetValue(CanvasPeerKey.Card(node.NodeId), out CanvasPeerPlacement? placement)
                || placement.Cell != CanvasPeerCell.Materialized)
            {
                continue;
            }
            var rect = new Rect(
                (placement.X * zoom) + panX,
                (placement.Y * zoom) + panY,
                placement.Width * zoom,
                placement.Height * zoom);
            bool dimmed = matched is not null && !matched.Contains(node.NodeId);
            Brush fill = FillBrush(node);
            context.PushOpacity(dimmed ? 0.35 : 1.0);
            context.DrawRectangle(fill, BorderPen(node), rect);
            DrawTitle(context, node, rect, fontSize);
            context.Pop();
        }
    }

    /// <summary>D4: the filter DIMS and never hides — the applied
    /// unit's matched set drives opacity, and the row inventory never
    /// shrinks. Null when no landed narrowing applies.</summary>
    private static System.Collections.Generic.IReadOnlySet<string>? MatchedIds(
        CanvasPresentationState state) =>
        state.Source.Loaded?.Unit is { Narrowed: true } unit ? unit.Matched : null;

    private void DrawEdges(CanvasPresentationState state)
    {
        using DrawingContext context = _edges.RenderOpen();
        CanvasPopulation? population = state.Source.Loaded?.Population;
        if (population is null)
        {
            return;
        }
        double zoom = state.Viewport.Zoom;
        double panX = state.Viewport.PanX;
        double panY = state.Viewport.PanY;
        var edgePen = new Pen(
            BrushOf("Slate.Canvas.EdgeBrush"), Math.Max(1.0, 1.5 * zoom));
        foreach (CanvasSceneEdge edge in population.SceneEdges)
        {
            if (!population.SceneByNode.TryGetValue(edge.FromNode, out CanvasSceneNode? from)
                || !population.SceneByNode.TryGetValue(edge.ToNode, out CanvasSceneNode? to))
            {
                continue;
            }
            CanvasRect fromRect = state.NodeRect(from);
            CanvasRect toRect = state.NodeRect(to);
            var start = new Point(
                ((fromRect.X + (fromRect.Width / 2)) * zoom) + panX,
                ((fromRect.Y + (fromRect.Height / 2)) * zoom) + panY);
            var end = new Point(
                ((toRect.X + (toRect.Width / 2)) * zoom) + panX,
                ((toRect.Y + (toRect.Height / 2)) * zoom) + panY);
            context.DrawLine(edgePen, start, end);
        }
    }

    // --- The connections' label chips (CB-36, #1721; CD24, the owner's answers) ---

    /// <summary>A chip's text size at zoom 1 and text size factor 1, the floor it never goes
    /// under at the lowest zoom, and the chip's height as a multiple of its text size.</summary>
    private const double ChipFontSize = 10;
    private const double ChipMinimumFontSize = 4;
    private const double ChipHeightRatio = 1.6;

    /// <summary>The space between a chip's outline and its text, on each side, in view
    /// pixels.</summary>
    private const double ChipPadding = 6;

    /// <summary>The widest a chip grows, in canvas units: a longer label is cut off with an
    /// ellipsis, and its full text shows on hover.</summary>
    private const double ChipCap = 200;

    private const double ChipCornerRadius = 3;

    /// <summary>One labelled connection's chip as an install laid it out, in view
    /// coordinates.</summary>
    private sealed record ChipLayout(
        string EdgeId, Rect Box, FormattedText Text, Point TextOrigin, bool CutOff, string FullLabel);

    /// <summary>The chips one install drew, in paint order and by connection id, with the state
    /// they were laid out from. The connection's bounds, the pointer and the tooltip all read
    /// these, so what a reader is told and what is drawn come from one layout.</summary>
    private sealed record ChipSet(
        CanvasPresentationState? State,
        System.Collections.Immutable.ImmutableArray<ChipLayout> InOrder,
        System.Collections.Immutable.ImmutableDictionary<string, ChipLayout> ById)
    {
        internal static readonly ChipSet Empty = new(
            null, [], System.Collections.Immutable.ImmutableDictionary<string, ChipLayout>.Empty);
    }

    private ChipSet _chipSet = ChipSet.Empty;

    /// <summary>The installed state's chips, or none before that state is drawn.</summary>
    private ChipSet CurrentChips =>
        _chipSet.State is { } drawn && ReferenceEquals(drawn, _engine.Current) ? _chipSet : ChipSet.Empty;

    /// <summary>
    /// One chip for each windowed labelled connection, over the cards, in the scene's edge order,
    /// so where two chips meet the later one covers the earlier (the owner's answer 2). A chip is
    /// the cards' surface fill (the board itself sits on the window background) with a 1-pixel
    /// outline in the connection's own brush (the owner's answer 1) and the card text brush,
    /// centred on the midpoint of the line the edges layer draws.
    /// </summary>
    private void DrawChips(CanvasPresentationState state)
    {
        using DrawingContext context = _chips.RenderOpen();
        CanvasPopulation? population = state.Source.Loaded?.Population;
        if (population is null)
        {
            _chipSet = ChipSet.Empty with { State = state };
            return;
        }
        Brush fill = BrushOf("Slate.SurfaceBrush");
        var outline = new Pen(BrushOf("Slate.Canvas.EdgeBrush"), 1.0);
        Brush textBrush = BrushOf("Slate.Canvas.TextBrush");
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        System.Collections.Immutable.ImmutableArray<ChipLayout>.Builder inOrder =
            System.Collections.Immutable.ImmutableArray.CreateBuilder<ChipLayout>();
        System.Collections.Immutable.ImmutableDictionary<string, ChipLayout>.Builder byId =
            System.Collections.Immutable.ImmutableDictionary.CreateBuilder<string, ChipLayout>(StringComparer.Ordinal);
        foreach (CanvasSceneEdge edge in population.SceneEdges)
        {
            // A windowed edge is a labelled one with both cards (the topology's rule, DD-2), so a
            // chip is drawn exactly where the connection is an element on the board.
            if (!state.Topology.Placements.TryGetValue(CanvasPeerKey.Edge(edge.EdgeId), out CanvasPeerPlacement? placement)
                || placement.Cell != CanvasPeerCell.Materialized
                || LayOutChip(state, state.Viewport, population, edge, textBrush, pixelsPerDip) is not { } chip)
            {
                continue;
            }
            // Snap the 1-pixel outline to the device pixels it is centred between.
            context.PushGuidelineSet(new GuidelineSet(
                [chip.Box.Left + 0.5, chip.Box.Right + 0.5], [chip.Box.Top + 0.5, chip.Box.Bottom + 0.5]));
            context.DrawRoundedRectangle(fill, outline, chip.Box, ChipCornerRadius, ChipCornerRadius);
            context.DrawText(chip.Text, chip.TextOrigin);
            context.Pop();
            inOrder.Add(chip);
            byId[chip.EdgeId] = chip;
        }
        _chipSet = new ChipSet(state, inOrder.ToImmutable(), byId.ToImmutable());
    }

    /// <summary>
    /// A labelled connection's chip in <paramref name="state"/>'s scene, in the view coordinates of
    /// <paramref name="viewport"/>: its text on one line at the card typeface, 10 times the text
    /// size factor times the zoom and never under 4 (contract 34 D11); as wide as its text plus
    /// padding, up to 200 canvas units, past which the text is cut off with an ellipsis; 1.6 times
    /// its text size tall; centred on the midpoint of the line between the two cards' centres,
    /// which for a self-loop is its card's centre. Null for an edge with no label text or a
    /// missing card.
    /// </summary>
    private ChipLayout? LayOutChip(
        CanvasPresentationState state,
        CanvasViewportState viewport,
        CanvasPopulation population,
        CanvasSceneEdge edge,
        Brush textBrush,
        double pixelsPerDip)
    {
        if (edge.Label is not { } label
            || ChipText(label) is not { Length: > 0 } line
            || !population.SceneByNode.TryGetValue(edge.FromNode, out CanvasSceneNode? from)
            || !population.SceneByNode.TryGetValue(edge.ToNode, out CanvasSceneNode? to))
        {
            return null;
        }
        double zoom = viewport.Zoom;
        CanvasRect fromRect = state.NodeRect(from);
        CanvasRect toRect = state.NodeRect(to);
        double midX = (fromRect.X + (fromRect.Width / 2) + toRect.X + (toRect.Width / 2)) / 2;
        double midY = (fromRect.Y + (fromRect.Height / 2) + toRect.Y + (toRect.Height / 2)) / 2;
        var centre = new Point((midX * zoom) + viewport.PanX, (midY * zoom) + viewport.PanY);
        double fontSize = Math.Max(ChipMinimumFontSize, ChipFontSize * TextScaleService.CurrentFactor * zoom);
        double maxTextWidth = Math.Max(1, (ChipCap * zoom) - (2 * ChipPadding));
        var typeface = new Typeface(TypeRamp.TextFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        FlowDirection flow = TextFlow(line);
        var text = new FormattedText(
            line,
            System.Globalization.CultureInfo.CurrentUICulture,
            flow,
            typeface,
            fontSize,
            textBrush,
            pixelsPerDip);
        double whole = text.WidthIncludingTrailingWhitespace;
        bool cutOff = whole > maxTextWidth;
        if (cutOff)
        {
            text.MaxTextWidth = maxTextWidth;
            text.MaxLineCount = 1;
            text.Trimming = TextTrimming.CharacterEllipsis;
        }
        double width = cutOff ? maxTextWidth + (2 * ChipPadding) : whole + (2 * ChipPadding);
        double height = fontSize * ChipHeightRatio;
        var box = new Rect(centre.X - (width / 2), centre.Y - (height / 2), width, height);
        // A cut-off label has MaxTextWidth set, inside which WPF right-aligns a right-to-left
        // line, so its origin stays at the left padding. With no MaxTextWidth WPF draws a
        // right-to-left line leftward from its origin, so an uncut one starts at the right padding.
        var origin = new Point(
            flow == FlowDirection.RightToLeft && !cutOff ? box.Right - ChipPadding : box.X + ChipPadding,
            box.Y + ((height - text.Height) / 2));
        return new ChipLayout(edge.EdgeId, box, text, origin, cutOff, label);
    }

    /// <summary>A label as one line: each character WPF breaks a line at (CR, LF, CRLF, NEL,
    /// vertical tab, form feed, the Unicode line and paragraph separators) and each tab reads as
    /// one space, and the ends are trimmed.</summary>
    internal static string ChipText(string label)
    {
        var line = new System.Text.StringBuilder(label.Length);
        for (int index = 0; index < label.Length; index++)
        {
            char c = label[index];
            if (c == '\r' && index + 1 < label.Length && label[index + 1] == '\n')
            {
                continue;
            }
            _ = line.Append(c is '\r' or '\n' or '\u000B' or '\u000C' or '\u0085' or '\u2028' or '\u2029' or '\t' ? ' ' : c);
        }
        return line.ToString().Trim();
    }

    /// <summary>The direction a card's title or a chip's label reads in: right to left when its
    /// first strong character is a letter of a right-to-left script (Hebrew, Arabic and their
    /// neighbours) or the right-to-left or Arabic letter mark, else left to right (#1955). It
    /// approximates Unicode's rule for a paragraph's direction (P2 and P3): isolates are not
    /// skipped, left-to-right characters that are not letters are, and every letter outside
    /// the right-to-left blocks counts as left to right.</summary>
    private static FlowDirection TextFlow(string text)
    {
        foreach (System.Text.Rune rune in text.EnumerateRunes())
        {
            bool letter = System.Text.Rune.IsLetter(rune);
            if (rune.Value is 0x200F or 0x061C || (letter && IsRightToLeftScript(rune.Value)))
            {
                return FlowDirection.RightToLeft;
            }
            if (letter || rune.Value == 0x200E)
            {
                return FlowDirection.LeftToRight;
            }
        }
        return FlowDirection.LeftToRight;
    }

    /// <summary>The blocks of the right-to-left scripts: Hebrew to Arabic Extended-A, the Hebrew
    /// and Arabic presentation forms, and the right-to-left supplementary blocks.</summary>
    private static bool IsRightToLeftScript(int value) =>
        value is (>= 0x0590 and <= 0x08FF)
            or (>= 0xFB1D and <= 0xFDFF)
            or (>= 0xFE70 and <= 0xFEFF)
            or (>= 0x10800 and <= 0x10FFF)
            or (>= 0x1E800 and <= 0x1EFFF);

    /// <summary>A labelled connection's chip as the installed state draws it, in view
    /// coordinates; null when the connection draws no chip there (off the window, unlabelled,
    /// gone, or a state not yet drawn). Its element's bounds (#1721).</summary>
    internal Rect? ChipBoxFor(string edgeId) =>
        CurrentChips.ById.TryGetValue(edgeId, out ChipLayout? chip) ? chip.Box : null;

    /// <summary>The topmost chip at a view point (the last drawn), or null.</summary>
    private ChipLayout? ChipAt(Point view)
    {
        System.Collections.Immutable.ImmutableArray<ChipLayout> chips = CurrentChips.InOrder;
        for (int index = chips.Length - 1; index >= 0; index--)
        {
            if (chips[index].Box.Contains(view))
            {
                return chips[index];
            }
        }
        return null;
    }

    /// <summary>D8: the ring is SCREEN-SPACE — minimum two
    /// device-independent pixels at any zoom, never scaled into
    /// sub-pixelhood — and derives from the same installed state as
    /// the pixels it rings.</summary>
    private void DrawRing(CanvasPresentationState state)
    {
        using DrawingContext context = _ring.RenderOpen();
        string? selection = state.Selection;
        CanvasPopulation? population = state.Source.Loaded?.Population;
        if (selection is null
            || population is null
            || !population.SceneByNode.TryGetValue(selection, out CanvasSceneNode? node))
        {
            return;
        }
        double zoom = state.Viewport.Zoom;
        CanvasRect nodeRect = state.NodeRect(node);
        var rect = new Rect(
            (nodeRect.X * zoom) + state.Viewport.PanX - 2,
            (nodeRect.Y * zoom) + state.Viewport.PanY - 2,
            (nodeRect.Width * zoom) + 4,
            (nodeRect.Height * zoom) + 4);
        var pen = new Pen(
            BrushOf("Slate.Canvas.SelectionRingBrush"),
            Math.Max(2.0, 2.0));
        context.DrawRectangle(null, pen, rect);
    }

    /// <summary>Theme lookup with an honest fallback: an unthemed
    /// host (the windowed test harness) draws transparent rather than
    /// crashing the dispatcher — key integrity is the token-drift
    /// census's job (TD-7), not a draw-time throw's.</summary>
    private Brush BrushOf(string key) =>
        TryFindResource(key) as Brush ?? Brushes.Transparent;

    private Brush FillBrush(CanvasSceneNode node)
    {
        if (node.Kind == "group")
        {
            return BrushOf("Slate.Canvas.GroupFillBrush");
        }
        if (CanvasPalette.PresetTint(node.Color) is { } _ && node.Color is { Length: 1 })
        {
            return BrushOf($"Slate.Canvas.Fill{node.Color}Brush");
        }
        if (node.Color is { } raw && CanvasPalette.Hex(raw) is { } tint)
        {
            // The hostile hex path: the SAME arithmetic the static
            // tokens precompute, at runtime (D13's hex row gates it).
            Color surface = (BrushOf("Slate.SurfaceBrush") as SolidColorBrush)?.Color ?? Colors.Transparent;
            return new SolidColorBrush(
                CanvasPalette.Blend(tint, CanvasPalette.FillTintFraction, surface));
        }
        return BrushOf("Slate.SurfaceBrush");
    }

    private Pen BorderPen(CanvasSceneNode node) =>
        new(
            node.Color is { Length: 1 }
                ? BrushOf($"Slate.Canvas.Border{node.Color}Brush")
                : BrushOf("Slate.BorderBrush"),
            1.0);

    private void DrawTitle(
        DrawingContext context, CanvasSceneNode node, Rect rect, double fontSize)
    {
        // A card too narrow for its insets has no width for text. WPF reads a MaxTextWidth of 0
        // as no limit, so the title would run over the cards beside it: it is not drawn, and the
        // whole title is cut off for the tooltip (ID-9).
        if (rect.Width - 8 <= 0)
        {
            if (node.Title.Length > 0)
            {
                _ = _truncated.Add(node.NodeId);
            }
            return;
        }
        FlowDirection flow = TextFlow(node.Title);
        var text = new FormattedText(
            node.Title,
            System.Globalization.CultureInfo.CurrentUICulture,
            flow,
            new Typeface(TypeRamp.TextFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            fontSize,
            BrushOf("Slate.Canvas.TextBrush"),
            VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(0, rect.Width - 8),
            MaxLineCount = 2,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        // The truncation set feeds the tooltip (ID-9): a card whose
        // full text does not fit its two constrained lines carries
        // the FULL title in the peer Name and in the tooltip.
        var unconstrained = new FormattedText(
            node.Title,
            System.Globalization.CultureInfo.CurrentUICulture,
            flow,
            new Typeface(TypeRamp.TextFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            fontSize,
            Brushes.Transparent,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (unconstrained.WidthIncludingTrailingWhitespace > text.MaxTextWidth
            || unconstrained.Height > text.Height)
        {
            _ = _truncated.Add(node.NodeId);
        }
        // With MaxTextWidth set, WPF lays a right-to-left line out right-aligned inside
        // [origin, origin + MaxTextWidth], so the origin stays at the left inset either way.
        context.DrawText(text, new Point(rect.X + 4, rect.Y + 4));
    }

    /// <summary>D9: hit-testing is core's DOCUMENT order — topmost
    /// wins by walking the scene order backwards; groups sit behind
    /// members because core inserts them so. The renderer never
    /// re-sorts. Cards only: a connection's chip drawn over a card takes
    /// the pointer's hover and a reader's point, but a click or a
    /// right-click on it acts on the card under it (CB-36, the owner's
    /// answer).</summary>
    internal string? HitTest(Point view)
    {
        if (_engine.Current is not { } state
            || state.Source.Loaded?.Population is not { } population)
        {
            return null;
        }
        double zoom = state.Viewport.Zoom;
        double panX = state.Viewport.PanX;
        double panY = state.Viewport.PanY;
        for (int index = population.SceneNodes.Length - 1; index >= 0; index--)
        {
            CanvasSceneNode node = population.SceneNodes[index];
            CanvasRect hitRect = state.NodeRect(node);
            var rect = new Rect(
                (hitRect.X * zoom) + panX,
                (hitRect.Y * zoom) + panY,
                hitRect.Width * zoom,
                hitRect.Height * zoom);
            if (rect.Contains(view))
            {
                return node.NodeId;
            }
        }
        return null;
    }

    /// <summary>The viewport verbs, on THIS pane's engine (§D D14).
    /// Zoom verbs are centre-preserving on the view's centre; fit and
    /// zoom-to-selection compute their bounds from the installed
    /// state. The navigator has already answered the no-selection
    /// case; every arrival here acts.</summary>
    internal CanvasViewportOutcome Viewport(CanvasViewportVerb verb)
    {
        double centreX = ActualWidth / 2;
        double centreY = ActualHeight / 2;
        switch (verb)
        {
            case CanvasViewportVerb.ZoomIn:
                SupersedeOwedPans();
                _engine.CommitViewport(v => v.ZoomedIn(centreX, centreY));
                return Zoomed(null);
            case CanvasViewportVerb.ZoomOut:
                SupersedeOwedPans();
                _engine.CommitViewport(v => v.ZoomedOut(centreX, centreY));
                return Zoomed(null);
            case CanvasViewportVerb.ActualSize:
                SupersedeOwedPans();
                _engine.CommitViewport(v => v.AtActualSize(centreX, centreY));
                return Zoomed(null);
            case CanvasViewportVerb.FitCanvas:
                return FitTo(AllBounds(), CanvasViewportState.FitPadding, CanvasZoomContext.FitCanvas);
            case CanvasViewportVerb.ZoomToSelection:
                return FitTo(
                    SelectionBounds(), CanvasViewportState.FitSelectionPadding, CanvasZoomContext.ZoomedToSelection);
            case CanvasViewportVerb.ToggleFollowSelection:
                _engine.CommitViewport(v => v.WithFollowSelection(!v.FollowSelection));
                return new CanvasViewportOutcome.FollowChanged(_engine.CommittedViewport.FollowSelection);
            default:
                return CanvasViewportOutcome.Refused;
        }
    }

    /// <summary>The newest request for the view wins (codex rounds 5 and 7):
    /// a verb that moves or zooms the view supersedes every pan still owed —
    /// a reveal and a realization alike — so neither is paid over it when
    /// the pending install lands or a hidden board shows. The
    /// follow-selection toggle moves nothing and supersedes nothing.</summary>
    private void SupersedeOwedPans()
    {
        _owedRealization = null;
        _owedReveal = null;
    }

    /// <summary>§H TH-5: the committed zoom as the percent core renders,
    /// with the verb's context — the payload the navigator speaks.</summary>
    private CanvasViewportOutcome Zoomed(CanvasZoomContext? context) =>
        new CanvasViewportOutcome.Zoomed(_engine.CommittedViewport.ZoomPercent, context);

    /// <summary>§H TH-7 (§W-G row H, IH-42): the canvas's extent is CORE's
    /// <c>canvas_bounds</c> through the document, under the lease — the
    /// host union that stood here was the row's Windows half, reopened
    /// and closed. Null is an empty canvas or a retired lease: nothing
    /// to fit.</summary>
    private System.Windows.Rect? AllBounds() =>
        Model?.CurrentBounds() is { } bounds
            ? new System.Windows.Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height)
            : null;

    /// <summary>Zoom to Selection's bounds: the DOCUMENT's selection in its
    /// APPLIED scene — what the reader just selected, even while the board
    /// still installs the scene before it (codex round 8). An empty
    /// selection fits nothing, and so supersedes nothing.</summary>
    private System.Windows.Rect? SelectionBounds() =>
        _model?.Selection.Selected is { } selected
            && AppliedPopulation is { } population
            && population.SceneByNode.TryGetValue(selected, out CanvasSceneNode? node)
            ? new System.Windows.Rect(node.X, node.Y, node.Width, node.Height)
            : null;

    /// <summary>Fit: choose the zoom that contains the bounds plus
    /// padding, clamped as every zoom is, and centre them.</summary>
    private CanvasViewportOutcome FitTo(
        System.Windows.Rect? bounds, double padding, CanvasZoomContext context)
    {
        if (bounds is not { } target
            || ActualWidth <= 0
            || ActualHeight <= 0
            || target.Width <= 0
            || target.Height <= 0)
        {
            return CanvasViewportOutcome.Silent;
        }
        SupersedeOwedPans();
        _engine.CommitViewport(v =>
        {
            double zoom = Math.Clamp(
                Math.Min(
                    (v.ViewWidth - (padding * 2)) / target.Width,
                    (v.ViewHeight - (padding * 2)) / target.Height),
                CanvasViewportState.MinZoom,
                CanvasViewportState.MaxZoom);
            double panX = (v.ViewWidth / 2) - ((target.X + (target.Width / 2)) * zoom);
            double panY = (v.ViewHeight / 2) - ((target.Y + (target.Height / 2)) * zoom);
            return v.WithZoom(zoom, 0, 0).PannedTo(panX, panY);
        });
        return Zoomed(context);
    }

    /// <summary>Whether a text size change reaches this view.</summary>
    internal bool IsAttachedToTextScaleForTests => _textScale is not null;

    internal int TextScaleRevisionForTests => _engine.TextScaleRevisionForTests;

    /// <summary>DS-5: the app's service outlives this view, so its event must not hold
    /// the view past its life. A change while it was out raised nothing for it, so it
    /// catches up from the current revision.</summary>
    internal void AttachTextScale()
    {
        if (_textScale is null && TextScaleService.Current is { } service)
        {
            _textScale = service;
            service.Changed += OnTextScaleChanged;
            _engine.CommitTextScaleRevision(service.Revision);
        }
    }

    private void DetachTextScale()
    {
        if (_textScale is { } service)
        {
            service.Changed -= OnTextScaleChanged;
            _textScale = null;
        }
    }

    /// <summary>DS-10: the visuals are painted from the theme's tokens at each install, so a
    /// theme change installs a new state. The manager's event is static, so the subscription
    /// lasts only while this is in the tree, as <c>GraphDiagramView</c>'s does.</summary>
    private void AttachTheme()
    {
        if (!_themeAttached)
        {
            ThemeManager.ResourcesChanged += OnThemeChanged;
            _themeAttached = true;
        }
    }

    private void DetachTheme()
    {
        if (_themeAttached)
        {
            ThemeManager.ResourcesChanged -= OnThemeChanged;
            _themeAttached = false;
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        // A board on another dispatcher, a test host's finished thread, isn't the audience.
        if (Dispatcher.CheckAccess())
        {
            _engine.CommitThemeRevision(++_themeRevision);
        }
    }

    private void OnTextScaleChanged()
    {
        if (_textScale is { } service)
        {
            _engine.CommitTextScaleRevision(service.Revision);
        }
    }

    /// <summary>The view's teardown half: detach the model and the
    /// shared service — the lifecycle facts pin that handler counts
    /// return to baseline.</summary>
    internal void Shutdown()
    {
        Model = null;
        // The engine's own teardown guard (codoki on this PR): the
        // review round ADDED the guard and its record said the
        // renderer calls it — this call is where that sentence
        // becomes true, so an in-flight or queued install can never
        // draw into a detached view.
        _engine.Shutdown();
        DetachTextScale();
        DetachTheme();
    }

    // --- The peer surface (§D D3): identity-stable, state-read -----------

    /// <summary>
    /// The registry holds weak identity only (D3's retirement rule). A peer
    /// stays the same object for as long as anything holds it — a client's
    /// provider, the board's cached children — and a key nothing holds is
    /// reclaimed and minted afresh on its next use, which no holder can
    /// observe. Every install refreshes the board's children and mints a
    /// peer per windowed card, so a strong registry kept every card the
    /// board ever windowed, and a realization made them all tombstones.
    /// Cards and labelled edges share it under their discriminated keys,
    /// and every entry is scoped to the document it was minted for: D3's
    /// identity is (renderer, document, key), so a peer held on one canvas
    /// never answers for another canvas this board later shows that reuses
    /// its ids (#1277, codex). The documents are held WEAKLY — one registry
    /// per document in a weak table — so a canvas the board has left is not
    /// kept alive by the registry (codex round 8).
    /// </summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        CanvasDocumentViewModel,
        System.Collections.Generic.Dictionary<CanvasPeerKey, WeakReference<CanvasBoardAutomationPeer>>>
        _peerRegistries = new();

    /// <summary>The bound document's registry; null with no document.</summary>
    private System.Collections.Generic.Dictionary<CanvasPeerKey, WeakReference<CanvasBoardAutomationPeer>>? Peers =>
        _model is { } document ? _peerRegistries.GetOrCreateValue(document) : null;

    /// <summary>The registry size that triggers the next sweep of reclaimed
    /// identities: twice the entries the last sweep kept, so sweeping costs
    /// amortized constant time per mint.</summary>
    private int _peerSweepAt = PeerSweepFloor;

    private const int PeerSweepFloor = 64;

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
        new CanvasRendererAutomationPeer(this);

    /// <summary>The container's children: one peer per MATERIALIZED
    /// placement, document order — the cards, then the labelled edges
    /// (#1277) — minted on demand and identity-stable per key within this
    /// renderer while anything holds the peer (D3).</summary>
    internal System.Collections.Generic.List<System.Windows.Automation.Peers.AutomationPeer>
        MaterializedPeers()
    {
        var children = new System.Collections.Generic.List<
            System.Windows.Automation.Peers.AutomationPeer>();
        if (_engine.Current is not { } state
            || BoundPopulation is not { } population)
        {
            return children;
        }
        foreach (CanvasPeerKey key in population.SceneNodes
            .Select(node => CanvasPeerKey.Card(node.NodeId))
            .Concat(population.SceneEdges.Select(edge => CanvasPeerKey.Edge(edge.EdgeId))))
        {
            if (state.Topology.Placements.TryGetValue(key, out CanvasPeerPlacement? placement)
                && placement.Cell == CanvasPeerCell.Materialized
                && PeerFor(key) is { } peer)
            {
                children.Add(peer);
            }
        }
        return children;
    }

    /// <summary>The edge an edge key names when it is a board peer: in the
    /// scene, named by core (labelled, DD-2), both endpoints present.</summary>
    internal static CanvasSceneEdge? NamedEdge(CanvasPopulation population, string edgeId) =>
        population.SceneByEdge.TryGetValue(edgeId, out CanvasSceneEdge? edge)
            && edge.SpeakableName is not null
            && population.SceneByNode.ContainsKey(edge.FromNode)
            && population.SceneByNode.ContainsKey(edge.ToNode)
            ? edge
            : null;

    /// <summary>The card an edge peer's Invoke selects — contract 34 D5's
    /// end-style table, total and selection-independent: the arrow's head
    /// when exactly one end has an arrow, else the to-node (document
    /// order).</summary>
    internal static string DesignatedEndpoint(CanvasSceneEdge edge) =>
        edge.FromArrow && !edge.ToArrow ? edge.FromNode : edge.ToNode;

    /// <summary>The registry read: a live peer, or mint one for a key the
    /// current population knows. Identity commits only with use — a key
    /// nobody asked for holds nothing (the retirement rule's registry
    /// half).</summary>
    internal CanvasBoardAutomationPeer? PeerFor(CanvasPeerKey key)
    {
        // The key must name something the board shows NOW, held peer or
        // not (codex): a held peer whose edge lost its label or was deleted
        // is not handed out again — it answers unavailable on its own
        // (CanvasBoardAutomationPeer.Exists) — and is the same object again
        // if the key comes back while it is held.
        if (_model is not { } document
            || BoundPopulation is not { } population
            || (key.IsEdge ? NamedEdge(population, key.Id) is null : !population.SceneByNode.ContainsKey(key.Id)))
        {
            return null;
        }
        System.Collections.Generic.Dictionary<CanvasPeerKey, WeakReference<CanvasBoardAutomationPeer>> peers =
            _peerRegistries.GetOrCreateValue(document);
        if (peers.TryGetValue(key, out WeakReference<CanvasBoardAutomationPeer>? held)
            && held.TryGetTarget(out CanvasBoardAutomationPeer? existing))
        {
            return existing;
        }
        CanvasBoardAutomationPeer peer = key.IsEdge
            ? new CanvasEdgeAutomationPeer(this, document, key)
            : new CanvasCardAutomationPeer(this, document, key);
        if (held is not null)
        {
            held.SetTarget(peer);
            return peer;
        }
        peers[key] = new WeakReference<CanvasBoardAutomationPeer>(peer);
        if (peers.Count >= _peerSweepAt)
        {
            foreach (CanvasPeerKey reclaimed in peers
                .Where(entry => !entry.Value.TryGetTarget(out _))
                .Select(entry => entry.Key)
                .ToArray())
            {
                _ = peers.Remove(reclaimed);
            }
            _peerSweepAt = Math.Max(PeerSweepFloor, peers.Count * 2);
        }
        return peer;
    }

    /// <summary>Whether a client or the board still holds the key's
    /// peer.</summary>
    private bool PeerIsLive(CanvasPeerKey key) =>
        Peers is { } peers
        && peers.TryGetValue(key, out WeakReference<CanvasBoardAutomationPeer>? held)
        && held.TryGetTarget(out _);

    /// <summary>The item-container search (D3's first-touch cell): by
    /// Name against the descriptor index — the cards' speakable names, then
    /// the labelled edges' (#1277) — or the next peer in that document order
    /// after the given one.</summary>
    internal CanvasPeerKey? FindByName(
        System.Windows.Automation.Peers.AutomationPeer? after, string? name)
    {
        if (BoundPopulation is not { } population)
        {
            return null;
        }
        CanvasPeerKey? afterKey = (after as CanvasBoardAutomationPeer)?.Key;
        var passed = afterKey is null;
        foreach ((CanvasPeerKey key, string spoken) in population.SceneNodes
            .Select(node => (CanvasPeerKey.Card(node.NodeId), node.SpeakableName))
            .Concat(population.SceneEdges
                .Where(edge => NamedEdge(population, edge.EdgeId) is not null)
                .Select(edge => (CanvasPeerKey.Edge(edge.EdgeId), edge.SpeakableName!))))
        {
            if (!passed)
            {
                passed = key == afterKey;
                continue;
            }
            if (name is null || string.Equals(spoken, name, StringComparison.Ordinal))
            {
                return key;
            }
        }
        return null;
    }

    /// <summary>Realization (D3): commit the key to the retained
    /// authority — the engine rebuilds, the pan materializes the
    /// target — and hand back the SAME peer object, promoted by the
    /// next installed state.</summary>
    internal CanvasBoardAutomationPeer? RealizePeer(CanvasPeerKey key)
    {
        // A search answers from the installed scene; a key the document has
        // already dropped is not handed out (codex round 4).
        if (AppliedPopulation is not { } applied
            || !KeyIn(applied, key)
            || PeerFor(key) is not { } peer)
        {
            return null;
        }
        Realize(key);
        return peer;
    }

    /// <summary>The bound document's APPLIED scene — what a delete, an
    /// unlabelling or a reload has already made true, a moment before the
    /// board installs it.</summary>
    private CanvasPopulation? AppliedPopulation => _model?.AppliedPublication?.Loaded?.Population;

    private static bool KeyIn(CanvasPopulation population, CanvasPeerKey key) =>
        key.IsEdge ? NamedEdge(population, key.Id) is not null : population.SceneByNode.ContainsKey(key.Id);

    /// <summary>A realization asked for while the installed scene was not
    /// yet the document's applied one: its pan is computed from the first
    /// installed state that IS, never from the scene being replaced, whose
    /// geometry or label may already be wrong (codex round 4).
    /// Dropped when the board moves to another document, and when the key is
    /// gone by the time that state installs.</summary>
    private (CanvasDocumentViewModel Document, CanvasPeerKey Key)? _owedRealization;

    private void PayOwedRealization()
    {
        if (_owedRealization is not { } owed
            || AppliedPopulation is not { } applied
            || !ReferenceEquals(BoundPopulation, applied))
        {
            return;
        }
        _owedRealization = null;
        if (ReferenceEquals(owed.Document, _model) && KeyIn(applied, owed.Key))
        {
            PanToRealize(owed.Key);
        }
    }

    /// <summary>The realize half: retained-commit plus the pan that
    /// brings the peer into the window (D4 — a realization is a
    /// selection made ON this surface for pan purposes: it always
    /// scrolls into view). Never a zoom: for a labelled edge the pan
    /// contains its endpoints' union together with its chip when that
    /// fits the view at the current zoom, and otherwise its chip alone
    /// (CB-36, #1721), which is the edge's element on screen and windows
    /// the edge too, since the chip's centre lies on the line inside the
    /// union.</summary>
    internal void Realize(CanvasPeerKey key)
    {
        if (_model is not { } document
            || AppliedPopulation is not { } applied
            || !KeyIn(applied, key))
        {
            return;
        }
        var retained = System.Collections.Immutable.ImmutableHashSet.CreateRange(
            (Peers?.Keys ?? Enumerable.Empty<CanvasPeerKey>()).Where(PeerIsLive)).Add(key);
        _engine.CommitRetained(retained);
        // The newest request for the view wins (codex rounds 5 and 6): an
        // older reveal still owed — to an install, or to a hidden board's
        // showing — must not undo this realization when it is paid, whether
        // the realization pans now or is itself owed to the install.
        _owedReveal = null;
        if (!ReferenceEquals(BoundPopulation, applied))
        {
            _owedRealization = (document, key);
            return;
        }
        _owedRealization = null;
        PanToRealize(key);
    }

    /// <summary>The pan half of a realization, from the installed state —
    /// which the callers have checked is the document's applied one. An
    /// edge's chip is laid out at the viewport the pan is made in: its
    /// padding does not scale with the zoom, so a zoom committed and not yet
    /// installed draws it at another size in canvas units (CB-36).</summary>
    private void PanToRealize(CanvasPeerKey key)
    {
        if (BoundPopulation is not { } population
            || _engine.Current is not { } state
            || RealizationTarget(state, state.Viewport, population, key) is null)
        {
            return;
        }
        _engine.CommitViewport(v =>
        {
            RealizeTarget target = RealizationTarget(state, v, population, key)!;
            return target.Fits(v)
                ? PanToContain(v, target.X, target.Y, target.Width, target.Height)
                : PanToContain(v, target.Fallback);
        });
    }

    /// <summary>The rect a realization pans to contain — a card's own, or
    /// an edge's union with its chip, and the chip alone as the fallback
    /// when that is larger than the view. All are the INSTALLED state's
    /// effective rects, so a realization during a move or resize preview
    /// targets what the board draws (codex); the chip's size is the one
    /// <paramref name="viewport"/>'s zoom draws.</summary>
    private sealed record RealizeTarget(
        double X, double Y, double Width, double Height, CanvasRect Fallback)
    {
        internal bool Fits(CanvasViewportState viewport) =>
            Width * viewport.Zoom <= viewport.ViewWidth && Height * viewport.Zoom <= viewport.ViewHeight;
    }

    private RealizeTarget? RealizationTarget(
        CanvasPresentationState state, CanvasViewportState viewport, CanvasPopulation population, CanvasPeerKey key)
    {
        if (!key.IsEdge)
        {
            if (!population.SceneByNode.TryGetValue(key.Id, out CanvasSceneNode? node))
            {
                return null;
            }
            CanvasRect rect = state.NodeRect(node);
            return new RealizeTarget(rect.X, rect.Y, rect.Width, rect.Height, rect);
        }
        if (NamedEdge(population, key.Id) is not { } edge)
        {
            return null;
        }
        (double x, double y, double width, double height) = CanvasPeerTopology.EdgeUnion(
            state.NodeRect(population.SceneByNode[edge.FromNode]),
            state.NodeRect(population.SceneByNode[edge.ToNode]));
        // The chip as this state draws it, wherever the window is: an edge being realized is
        // usually off it, so there is no drawn chip to read. Core names only an edge whose label
        // has text, so a named edge always has one; the designated endpoint stays the answer if not.
        if (LayOutChip(state, viewport, population, edge, Brushes.Transparent, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            is not { } chip)
        {
            return new RealizeTarget(
                x, y, width, height, state.NodeRect(population.SceneByNode[DesignatedEndpoint(edge)]));
        }
        var chipRect = new CanvasRect(
            (chip.Box.X - viewport.PanX) / viewport.Zoom,
            (chip.Box.Y - viewport.PanY) / viewport.Zoom,
            chip.Box.Width / viewport.Zoom,
            chip.Box.Height / viewport.Zoom);
        double left = Math.Min(x, chipRect.X);
        double top = Math.Min(y, chipRect.Y);
        double right = Math.Max(x + width, chipRect.X + chipRect.Width);
        double bottom = Math.Max(y + height, chipRect.Y + chipRect.Height);
        return new RealizeTarget(left, top, right - left, bottom - top, chipRect);
    }

    private static CanvasViewportState PanToContain(
        CanvasViewportState viewport, CanvasRect rect) =>
        PanToContain(viewport, rect.X, rect.Y, rect.Width, rect.Height);

    private static CanvasViewportState PanToContain(
        CanvasViewportState viewport, CanvasSceneNode node) =>
        PanToContain(viewport, node.X, node.Y, node.Width, node.Height);

    /// <summary>The smallest pan, at the current zoom, that brings the rect
    /// into the view — whole when it fits; it never changes
    /// <see cref="CanvasViewportState.Zoom"/>.</summary>
    private static CanvasViewportState PanToContain(
        CanvasViewportState viewport, double x, double y, double width, double height)
    {
        double zoom = viewport.Zoom;
        double viewX = (x * zoom) + viewport.PanX;
        double viewY = (y * zoom) + viewport.PanY;
        double panX = viewport.PanX;
        double panY = viewport.PanY;
        if (viewX < 0)
        {
            panX -= viewX;
        }
        else if (viewX + (width * zoom) > viewport.ViewWidth)
        {
            panX -= viewX + (width * zoom) - viewport.ViewWidth;
        }
        if (viewY < 0)
        {
            panY -= viewY;
        }
        else if (viewY + (height * zoom) > viewport.ViewHeight)
        {
            panY -= viewY + (height * zoom) - viewport.ViewHeight;
        }
        return viewport.PannedTo(panX, panY);
    }

    /// <summary>D6's announced door, from a peer operation: the
    /// document's one narrating selection mutation, then the
    /// origin-sensitive pan (a selection made ON this surface always
    /// scrolls into view).</summary>
    internal void SelectAnnounced(string nodeId, bool announceWhenSeated = false)
    {
        if (_model is not { } model)
        {
            return;
        }
        model.SelectNode(nodeId, announceWhenSeated: announceWhenSeated);
        RevealNode(nodeId, CanvasMoveOrigin.OnSurface);
    }

    /// <summary>
    /// The pan that brings the seat into the window (D4): the peer door's
    /// above, and since R-12 (#1255) the presenter's, which has already
    /// decided by <see cref="RevealsMoveFrom"/> that this move reveals.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A reveal is a DEBT this board owes the reader until the state that has
    /// the card is installed (R-12 follow-up #1271, review round 2). The seat
    /// moves the moment the document publishes — New Card and Duplicate seat
    /// a card that exists only in the successor — while this board's engine
    /// builds and installs that successor later, off the dispatcher; a reveal
    /// computed against the installed predecessor finds no card to contain.
    /// So the pan is paid now when the installed state has the card, and is
    /// otherwise owed and paid by the install that brings it
    /// (<see cref="PayOwedReveal"/>).
    /// </para>
    /// <para>
    /// The same debt carries a reveal across a HIDDEN spell (owner decision,
    /// review round 3): a board behind another tab, or under the outline or
    /// the table, owes the reveal and pays it once it is showing again — on
    /// the first install once visible, or as soon as it is shown if no install
    /// comes (<see cref="OnIsVisibleChanged"/>).
    /// </para>
    /// <para>
    /// The rules, one slot per board: a newer reveal supersedes the owed one,
    /// paid or owed in turn. An owed reveal is paid only while it is still
    /// payable, judged by TOKENS taken when it was owed, never by the state
    /// alone (review round 3: a seat that left and came back, or a toggle
    /// turned off and on, looks unchanged to the state): the selection's
    /// <see cref="CanvasSelection.Revision"/> must not have moved — a later
    /// selection change voids the debt, so it is never replayed — and a move
    /// made elsewhere needs Follow Selection on AND the viewport's
    /// <see cref="CanvasViewportState.FollowLapses"/> unchanged — it lapses the
    /// moment the board stops following, for good — while a move made on the
    /// board stands, toggle or no toggle. It is paid once and cleared. When
    /// the board's document changes it is set aside with that document, never
    /// paid against another, and settled if the board returns to it — a tab
    /// switch rebinds the board rather than hiding it (codex's final check;
    /// <see cref="ReturnToDocument"/>).
    /// </para>
    /// <para>
    /// It is paid only FROM an installed state whose population is the one
    /// the document has applied (review round 4; <see cref="TryPanToContain"/>):
    /// a card the predecessor has under the same id is not yet the seat's
    /// card. That population is read when the debt is paid, not stamped when
    /// it is owed: a later reload the seat survives (same revision) owes the
    /// reveal against the later population, which may be the only one this
    /// board's engine ever installs.
    /// </para>
    /// </remarks>
    internal void RevealNode(string nodeId, CanvasMoveOrigin origin)
    {
        // The newest request for the view wins (codex round 5): a reveal
        // supersedes a realization still owed to a pending install.
        _owedRealization = null;
        _owedReveal = new OwedReveal(
            nodeId,
            origin,
            _model?.Selection.Revision ?? 0,
            _engine.CommittedViewport.FollowLapses);
        PayOwedReveal();
    }

    /// <summary>The reveal this board owes (see <see cref="RevealNode"/>);
    /// null when it owes none.</summary>
    private OwedReveal? _owedReveal;

    /// <summary>A reveal owed, with the tokens its validity is judged by:
    /// the selection revision and the viewport's follow-lapse count at the
    /// moment it was owed.</summary>
    private sealed record OwedReveal(
        string NodeId, CanvasMoveOrigin Origin, long SelectionRevision, long FollowLapses);

    /// <summary>Pay the owed reveal if it is still payable
    /// (<see cref="RevealNode"/>'s rules) and the board is showing; an
    /// unpayable debt is written off, a payable one waits while the board is
    /// hidden or its installed state is not yet the document's population with
    /// the card.</summary>
    private void PayOwedReveal()
    {
        if (_owedReveal is not { } owed)
        {
            return;
        }
        if (!StillPayable(owed))
        {
            _owedReveal = null;
            return;
        }
        if (!IsShowing)
        {
            return;
        }
        if (TryPanToContain(owed.NodeId))
        {
            _owedReveal = null;
        }
    }

    /// <summary>Whether an owed reveal is still owed: the seat has not moved
    /// since (the selection revision), and a move made elsewhere still
    /// reveals — Follow Selection on, and never turned off since (the lapse
    /// count). A move made on the board needs only the first.</summary>
    private bool StillPayable(OwedReveal owed)
    {
        if (_model is not { } model || model.Selection.Revision != owed.SelectionRevision)
        {
            return false;
        }
        if (owed.Origin == CanvasMoveOrigin.OnSurface)
        {
            return true;
        }
        CanvasViewportState view = _engine.CommittedViewport;
        return view.FollowSelection && view.FollowLapses == owed.FollowLapses;
    }

    /// <summary>Whether the board is on screen with a laid-out view — the
    /// only time a pan means anything to the reader.</summary>
    private bool IsShowing =>
        IsVisible && _engine.CommittedViewport is { ViewWidth: > 0, ViewHeight: > 0 };

    /// <summary>
    /// What this board last saw of each document it has shown and left — the
    /// selection revision, whether it followed and its follow-lapse count, and
    /// the reveal it still owed — keyed weakly, so a closed document's entry
    /// goes with it.
    /// </summary>
    /// <remarks>
    /// Shown again across a TAB SWITCH (codex's final check on #1271): the
    /// workspace's pane is one selected-content TabControl, so switching tabs
    /// does not hide this board, it REBINDS it — the pane's canvas surface
    /// takes the other tab's document (none, for a note) and this board stops
    /// hearing the one it left; switching back binds it again. The board's
    /// view outlives the rebinding, so what it owed that view must too.
    /// </remarks>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        CanvasDocumentViewModel, AwaySpell> _awaySpells = new();

    /// <summary>What the board saw of a document when it left it.</summary>
    private sealed record AwaySpell(
        long SelectionRevision, bool Followed, long FollowLapses, OwedReveal? Owed);

    /// <summary>The board is leaving <paramref name="document"/> (a tab
    /// switch, a retarget or a teardown): keep what it saw and owed.</summary>
    private void LeaveDocument(CanvasDocumentViewModel document)
    {
        CanvasViewportState view = _engine.CommittedViewport;
        _awaySpells.AddOrUpdate(
            document,
            new AwaySpell(document.Selection.Revision, view.FollowSelection, view.FollowLapses, _owedReveal));
    }

    /// <summary>
    /// The board is bound to <paramref name="document"/> again: settle the
    /// spell it was away, under the rules a hidden board is held to
    /// (<see cref="RevealNode"/>). If the seat has not moved since, the reveal
    /// it owed is owed again, its own tokens judging it. If the seat moved
    /// while it was away, a board that followed the selection the whole time —
    /// on when it left, on now, and never turned off in between (the lapse
    /// count) — owes the seat as a move made elsewhere; one that did not owes
    /// nothing, since it cannot tell a move made while it followed from one
    /// made while it did not. A document it has never shown owes nothing.
    /// </summary>
    private void ReturnToDocument(CanvasDocumentViewModel document)
    {
        if (!_awaySpells.TryGetValue(document, out AwaySpell? spell))
        {
            return;
        }
        _ = _awaySpells.Remove(document);
        CanvasViewportState view = _engine.CommittedViewport;
        if (document.Selection.Revision == spell.SelectionRevision)
        {
            _owedReveal = spell.Owed;
        }
        else if (document.Selection.Selected is { } seat
            && spell.Followed
            && view.FollowSelection
            && view.FollowLapses == spell.FollowLapses)
        {
            _owedReveal = new OwedReveal(
                seat, CanvasMoveOrigin.Elsewhere, document.Selection.Revision, view.FollowLapses);
        }
        PayOwedReveal();
    }

    /// <summary>Shown again (owner decision, review round 3): a reveal owed
    /// while hidden is paid once the board is visible — after the layout pass
    /// that gives it its size, since showing it may bring no install.</summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateTooltip();
        if (e.NewValue is true && _owedReveal is not null)
        {
            _ = Dispatcher.BeginInvoke(
                new Action(PayOwedReveal), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>Commit the pan that contains the card in the INSTALLED
    /// state, answering whether that state could pay: it must carry the
    /// population the document has APPLIED — the one the seat was resolved
    /// against — and have the card in it (review round 4). The seat moves
    /// during an apply, before this board's engine has the successor, and a
    /// card that survives a reload under the same id stands in the
    /// predecessor at the place it has left, so an id alone never pays.</summary>
    private bool TryPanToContain(string nodeId)
    {
        if (_engine.Current?.Source.Loaded?.Population is not { } population
            || !ReferenceEquals(population, _model?.AppliedPublication?.Population)
            || !population.SceneByNode.TryGetValue(nodeId, out CanvasSceneNode? node))
        {
            return false;
        }
        _engine.CommitViewport(v => PanToContain(v, node));
        return true;
    }

    /// <summary>D4's pan rule against this board's committed viewport
    /// (R-12 follow-up #1271): a move made on the board always reveals,
    /// one made elsewhere only while Follow Selection is on.</summary>
    internal bool RevealsMoveFrom(CanvasMoveOrigin origin) =>
        _engine.CommittedViewport.RevealsMoveFrom(origin);

    /// <summary>The matrix's clear cell: RemoveFromSelection on the
    /// selected card clears it, announced.</summary>
    internal void ClearSelectionAnnounced() => _model?.SelectNode(null);

    /// <summary>View-space to screen for the peer rectangles — the
    /// classic stale-frame failure is prevented by computing at READ
    /// time from the installed state.</summary>
    internal System.Windows.Rect ViewToScreen(System.Windows.Rect view)
    {
        if (PresentationSource.FromVisual(this) is null)
        {
            return view;
        }
        System.Windows.Point topLeft = PointToScreen(view.TopLeft);
        System.Windows.Point bottomRight = PointToScreen(view.BottomRight);
        return new System.Windows.Rect(topLeft, bottomRight);
    }

    // --- The card menu (W7-7 R-12, #1256; owner decision OD-3) -----------

    /// <summary>The board's card menu: PERSISTENT from construction and
    /// refilled per request, never replaced (the grid's rule). G2D-12's
    /// "the renderer carries no context menu" is lifted and contract 34
    /// E17's "renderer card" delivered.</summary>
    private readonly System.Windows.Controls.ContextMenu _menu = new();

    /// <summary>
    /// WPF's request for the board's menu: the Applications key or
    /// Shift+F10 while the board holds the keys, or a right-click on it
    /// (R-12, #1256; OD-3).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The board had no menu at all, so the NVDA pass's Shift+F10 on it
    /// climbed to the workspace tab's (Duplicate Tab … Close Pane — F13).
    /// The menu now exists from construction and is refilled here, because
    /// WPF opens the menu that exists when a request arrives.
    /// </para>
    /// <para>
    /// WPF raises the event on the element under the pointer with the
    /// cursor relative to it (the popup service reads the position against
    /// that element); the board hosts no child elements, so a pointer
    /// request's cursor is in the view space <see cref="HitTest"/> reads,
    /// and a keyboard request carries −1, −1 — the diagram's reading of the
    /// same event (<c>GraphDiagramView</c>).
    /// </para>
    /// <para>
    /// No card to answer for — nothing under the pointer, no seat, a seat
    /// the document no longer knows — is answered HERE with no menu, so
    /// the request never climbs to the tab's. A KEYBOARD request with no
    /// seat is a keypress that does nothing, so it also says so (contract
    /// 34 C3/C4/E8a, #1283): the document's C4 door speaks the existing
    /// <c>Nothing selected.</c> arm — the sentence the board's Right and
    /// Left already speak for the same seatless state — where it used to
    /// swallow the press in silence.
    /// </para>
    /// <para>
    /// A pointer request SEATS the hit card, silently, before its menu
    /// opens — contract 34 G2-12's rule for every context consumer (a row
    /// is seated silently before its verb), so the card the menu acts on
    /// and the selected card are one card while the menu is up, as the
    /// outline and the grid consumers keep them. A keyboard request needs
    /// no seat: it opens on the seat already.
    /// </para>
    /// </remarks>
    private void OnMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        bool pointerRequest = e.CursorLeft >= 0 || e.CursorTop >= 0;
        if (MenuTargetFor(pointerRequest, e.CursorLeft, e.CursorTop) is not { } nodeId)
        {
            if (!pointerRequest)
            {
                _ = _model?.AnsweredMissingSelection();
            }
            e.Handled = true;
            return;
        }
        if (!RebuildMenu(nodeId))
        {
            e.Handled = true;
            return;
        }
        if (pointerRequest)
        {
            _model?.SeatSelectionSilently(nodeId);
        }
    }

    /// <summary>OD-3's target rule, the diagram's: a pointer request
    /// opens on the card HIT at the view point, and on nothing over empty
    /// space; a keyboard request opens on the SEAT — the document's
    /// selection, the card the arrows moved to.</summary>
    internal string? MenuTargetFor(bool pointerRequest, double left, double top) =>
        pointerRequest ? HitTest(new Point(left, top)) : _model?.Selection.Selected;

    /// <summary>
    /// The persistent menu refilled with the plan's card menu for ONE
    /// card, every row acting on that card through the one dispatch.
    /// False, with the menu emptied, for a card the document does not
    /// know.
    /// </summary>
    /// <remarks>
    /// The card is the seat by the time a row runs — a keyboard request
    /// opened on it, a pointer request seated it (G2-12) — and the dispatch
    /// seats it silently again before its verb (TG-0), so a menu action
    /// changes that card and no other (R-12). Open runs the document's one
    /// activation seam, the table's route: a group has nothing to expand
    /// on the board, so its Open does nothing there, as on the table.
    /// </remarks>
    internal bool RebuildMenu(string nodeId)
    {
        if (_model is not { } model || model.RowFor(nodeId) is not { } row)
        {
            _menu.Items.Clear();
            return false;
        }
        var target = new CanvasContextTarget.Node(row.NodeId, row.Kind, row.GroupPath.Length > 0);
        object? owner = DataContext;
        return CanvasContextMenuBuilder.Refill(
            _menu,
            BuildMenuFromPlan(
                target,
                verb => CanvasContextDispatch.Execute(
                    model, target, verb, owner, () => _ = model.Activate(row))));
    }

    /// <summary>The ONE plan-to-menu mapping over the RENDERER's
    /// projection — the opening handler and the census fact share it
    /// (IE-31).</summary>
    internal static System.Windows.Controls.ContextMenu BuildMenuFromPlan(
        CanvasContextTarget target, Action<CanvasContextVerb> execute) =>
        CanvasContextMenuBuilder.Build(CanvasContextSurface.Renderer, target, execute);

    // --- The truncated-label tooltip (§D D11, obligation ID-9) ----------

    private readonly System.Windows.Controls.Primitives.Popup _tooltip;
    private readonly System.Windows.Controls.TextBlock _tooltipText;
    private readonly System.Collections.Generic.HashSet<string> _truncated =
        new(StringComparer.Ordinal);
    /// <summary>What the pointer is over: a card, or a connection's chip (CB-36). A key, since a
    /// card and a connection may share an id.</summary>
    private CanvasPeerKey? _hoverKey;

    /// <summary>The view point the pointer last moved to, while it is on the board: each install
    /// asks it again, so a card or chip that moves out from under a still pointer stops being
    /// hovered (CB-36). Null after the pointer leaves, after Esc, and after a rebind.</summary>
    private Point? _lastPointer;

    private bool _pointerOnTooltip;

    /// <summary>The three 1.4.13 conditions, as ONE rule (round 4's
    /// matrix): the tooltip is OPEN while any trigger is active — the
    /// SELECTION on a truncated card (the keyboard trigger: cards are
    /// peers, and the arrows' selection is the keyboard's presence) or
    /// the POINTER on the card, on a cut-off chip (CB-36, #1721), or on
    /// the tooltip itself (hoverable) — and it closes only when every
    /// trigger has departed, Esc dismisses it through the surface rung
    /// (DD-3), or the content stops being valid (the card or chip gone,
    /// out of the window, or no longer cut off), whichever trigger holds it.</summary>
    private void UpdateTooltip()
    {
        CanvasPeerKey? subject = _tooltipGate.Allows ? TooltipSubject() : null;
        if (subject is not { } key)
        {
            _tooltip.IsOpen = false;
            _tooltipSubject = null;
            return;
        }
        if (key.IsEdge)
        {
            ChipLayout chip = CurrentChips.ById[key.Id];
            _tooltipText.Text = chip.FullLabel;
            _tooltip.HorizontalOffset = chip.Box.Left;
            _tooltip.VerticalOffset = chip.Box.Bottom;
        }
        else
        {
            CanvasPresentationState state = _engine.Current!;
            CanvasSceneNode node = state.Source.Loaded!.Population.SceneByNode[key.Id];
            _tooltipText.Text = node.Title;
            double zoom = state.Viewport.Zoom;
            _tooltip.HorizontalOffset = (node.X * zoom) + state.Viewport.PanX;
            _tooltip.VerticalOffset = ((node.Y + node.Height) * zoom) + state.Viewport.PanY;
        }
        // The full text reads in its script's direction, as the card or the chip draws it.
        _tooltipText.FlowDirection = TextFlow(_tooltipText.Text);
        _tooltipSubject = key;
        _tooltip.IsOpen = true;
    }

    /// <summary>The active trigger's subject, or null: the selection on a
    /// truncated card wins; else what the pointer is over (a cut-off chip,
    /// drawn over the cards, before a truncated card); else — PERSISTENT —
    /// the pointer sitting on the open tooltip keeps its current subject
    /// alive. Every branch passes the same validity check.</summary>
    private CanvasPeerKey? TooltipSubject()
    {
        if (_engine.Current?.Selection is { } selection && IsValidTooltipSubject(CanvasPeerKey.Card(selection)))
        {
            return CanvasPeerKey.Card(selection);
        }
        if (_hoverKey is { } hovered && IsValidTooltipSubject(hovered))
        {
            return hovered;
        }
        if (_pointerOnTooltip && _tooltip.IsOpen && _tooltipSubject is { } held && IsValidTooltipSubject(held))
        {
            return held;
        }
        return null;
    }

    /// <summary>Whether a tooltip subject is still showable in the installed state: a card drawn
    /// and truncated in the last install, or a chip drawn and cut off in it (contract 34 ID-9's
    /// becomes-invalid arm). Nothing is, while the installed state is not the bound document's:
    /// after a rebind the board still holds the canvas it left until the other one installs.</summary>
    private bool IsValidTooltipSubject(CanvasPeerKey key) =>
        BoundPopulation is { } population
        && (key.IsEdge
            ? CurrentChips.ById.TryGetValue(key.Id, out ChipLayout? chip) && chip.CutOff
            : _truncated.Contains(key.Id) && population.SceneByNode.ContainsKey(key.Id));

    private CanvasPeerKey? _tooltipSubject;
    private readonly ShellPopupGate _tooltipGate;

    /// <summary>Esc's answer, called by the surface rung (DD-3: the
    /// tooltip is the most transient — first inside the rung, after
    /// CD-47's panel pre-emption). It forgets the pointer's place too, so
    /// a later install does not bring the dismissed tooltip back; the next
    /// pointer move does.</summary>
    internal bool DismissTooltip()
    {
        if (!_tooltip.IsOpen)
        {
            return false;
        }
        _tooltip.IsOpen = false;
        _hoverKey = null;
        _lastPointer = null;
        _pointerOnTooltip = false;
        return true;
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        HoverAt(e.GetPosition(this));
    }

    /// <summary>HOVERABLE (1.4.13): when the pointer crosses from a card or chip onto the tooltip
    /// below it, the board's leave can arrive before the tooltip's own enter, so the pointer's
    /// place decides: on the open tooltip, it holds the tooltip as that enter will (CB-36, found
    /// with the real pointer). Anywhere else the hover ends.</summary>
    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (PointerIsOnTheTooltip())
        {
            _pointerOnTooltip = true;
        }
        _hoverKey = null;
        _lastPointer = null;
        UpdateTooltip();
    }

    /// <summary>Whether the pointer stands on the open tooltip's chrome now, read from where the
    /// pointer is rather than from the events: the board's leave and the tooltip's enter and
    /// leave arrive in either order across the popup's window, and a popup that moves or lays out
    /// again can raise a leave the pointer never made.</summary>
    private bool PointerIsOnTheTooltip()
    {
        if (!_tooltip.IsOpen
            || _tooltip.Child is not FrameworkElement chrome
            || PresentationSource.FromVisual(chrome) is null
            || RestingPointerHold.PointerForTests() is not { } screen)
        {
            return false;
        }
        Point at = chrome.PointFromScreen(new Point(screen.X, screen.Y));
        return at.X >= 0 && at.Y >= 0 && at.X < chrome.ActualWidth && at.Y < chrome.ActualHeight;
    }

    /// <summary>The pointer at a view point: a chip under it is hovered before the card under
    /// the chip, since chips are drawn over cards (CB-36).</summary>
    private void HoverAt(Point view)
    {
        _lastPointer = view;
        CanvasPeerKey? hovered = HoverTargetAt(view);
        if (hovered != _hoverKey)
        {
            _hoverKey = hovered;
            UpdateTooltip();
        }
    }

    private CanvasPeerKey? HoverTargetAt(Point view) =>
        ChipAt(view) is { } chip
            ? CanvasPeerKey.Edge(chip.EdgeId)
            : HitTest(view) is { } node ? CanvasPeerKey.Card(node) : null;

    /// <summary>An install moved the scene: what is under the still pointer is asked again.</summary>
    private void RevalidateHover()
    {
        if (_lastPointer is { } pointer)
        {
            _hoverKey = HoverTargetAt(pointer);
        }
    }

    /// <summary>The hover trigger's seams — dispositioned instruments:
    /// a windowed fact cannot steer the real pointer reliably, and the
    /// journey owns the physical half.</summary>
    internal void PointerEnteredForTests(string nodeId)
    {
        _hoverKey = CanvasPeerKey.Card(nodeId);
        UpdateTooltip();
    }

    internal void PointerLeftForTests()
    {
        _hoverKey = null;
        _lastPointer = null;
        _pointerOnTooltip = false;
        UpdateTooltip();
    }

    /// <summary>The pointer at a view point, as <see cref="OnMouseMove"/> passes it.</summary>
    internal void PointerMovedForTests(Point view) => HoverAt(view);

    /// <summary>The pointer leaving the board onto the open tooltip: the tooltip's border takes
    /// the pointer, then the board's mouse leave runs.</summary>
    internal void PointerOntoTheTooltipForTests()
    {
        _pointerOnTooltip = true;
        _hoverKey = null;
        _lastPointer = null;
        UpdateTooltip();
    }

    /// <summary>What the pointer is over, as the hover holds it.</summary>
    internal CanvasPeerKey? HoverKeyForTests => _hoverKey;

    /// <summary>Where the tooltip sits, relative to the board.</summary>
    internal Point TooltipOffsetForTests => new(_tooltip.HorizontalOffset, _tooltip.VerticalOffset);

    /// <summary>The chips layer's drawing as the last install painted it, one child per chip in
    /// paint order (#1721).</summary>
    internal Drawing? ChipsDrawingForTests => _chips.Drawing;

    internal bool TooltipIsOpenForTests => _tooltip.IsOpen;

    internal System.Windows.Controls.Border TooltipChromeForTests => (System.Windows.Controls.Border)_tooltip.Child;

    internal string TooltipTextForTests => _tooltipText.Text;
}
