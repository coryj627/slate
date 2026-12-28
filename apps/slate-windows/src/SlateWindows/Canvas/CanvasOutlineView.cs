// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using uniffi.slate_uniffi;

namespace SlateWindows.Canvas;

/// <summary>
/// One line of the outline: a node row, or a connection row nested under
/// the SELECTED card (contract A8/A11). Every displayed and spoken part
/// is core's — the composition rules are contracts A9/A10 and the
/// connection name is core's own render.
/// </summary>
internal sealed class CanvasOutlineRowViewModel : BindableBase
{
    private bool _isExpanded;
    private bool _isSelected;
    private string _status = string.Empty;

    private CanvasOutlineRowViewModel(
        string id, string name, string status, string hint, bool isGroup)
    {
        Id = id;
        Name = name;
        Status = status;
        Hint = hint;
        IsGroup = isGroup;
    }

    /// <summary>A node row.</summary>
    internal static CanvasOutlineRowViewModel ForNode(
        CanvasOutlineRow row, bool marked, bool filtered) =>
        new(
            row.NodeId,
            CanvasPhrase.CardReference(row.Kind, row.SpeakableName),
            CanvasPhrase.RowStatus(
                row.OrdinalN,
                row.TotalM,
                row.GroupPath.Length > 0 ? row.GroupPath[^1] : null,
                row.ColorName,
                marked,
                filtered),
            CanvasPhrase.ActivationHint(row.Kind),
            string.Equals(row.Kind, "group", StringComparison.Ordinal))
        {
            Row = row,
        };

    /// <summary>A connection row. Its NAME is the same event the
    /// navigator speaks when it traverses this connection (contract
    /// A11, CD-14) — one render, no second composition.</summary>
    internal static CanvasOutlineRowViewModel ForConnection(
        CanvasOutlineRow parent,
        CanvasNeighbor neighbor,
        string otherKind,
        int ordinal,
        int total) =>
        new(
            parent.NodeId + "→" + neighbor.EdgeId,
            CanvasAnnouncer.RenderLabel(
                new CanvasA11yEvent.CanvasConnectionTraversed(
                    Direction: neighbor.Direction,
                    KindLabel: otherKind,
                    Title: neighbor.OtherTitle,
                    Label: neighbor.Label)),
            CanvasPhrase.ConnectionStatus(ordinal, total),
            CanvasPhrase.ConnectionHint,
            isGroup: false)
        {
            Neighbor = neighbor,
            SourceNodeId = parent.NodeId,
        };

    /// <summary>Stable line identity — the node id, or
    /// <c>parent→edge</c> for a connection (the mac <c>Line.id</c>
    /// shape).</summary>
    public string Id { get; }

    public CanvasOutlineRow? Row { get; private init; }

    public CanvasNeighbor? Neighbor { get; private init; }

    /// <summary>§G2 TG2-7: a connection row's SOURCE — the node whose
    /// rows it sits under — so its verbs act on the captured edge
    /// selected-relative to that node (G2-12).</summary>
    public string? SourceNodeId { get; private init; }

    public bool IsConnection => Neighbor is not null;

    public bool IsGroup { get; }

    /// <summary>UIA Name (contract A9).</summary>
    public string Name { get; }

    /// <summary>UIA ItemStatus (contract A10). Recomposed IN PLACE when
    /// the marked set changes (§G G1): a mark is not a republish of the
    /// rows, so the row a reader is standing on keeps its identity and
    /// its focus while its status gains or loses ", marked".</summary>
    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    /// <summary>§G G1: the node row's status re-read from the same core
    /// row with the marked flag of the moment. Connection rows carry
    /// no mark and are left alone.</summary>
    internal void RefreshStatus(bool marked, bool filtered)
    {
        if (Row is not { } row)
        {
            return;
        }
        Status = CanvasPhrase.RowStatus(
            row.OrdinalN,
            row.TotalM,
            row.GroupPath.Length > 0 ? row.GroupPath[^1] : null,
            row.ColorName,
            marked,
            filtered);
    }

    /// <summary>UIA HelpText — the per-kind activation hint.</summary>
    public string Hint { get; }

    /// <summary>The visible text. Deliberately the same string as the
    /// Name: the outline's job is to be read, and a visible label that
    /// differs from the spoken one is a §W-C defect, not a
    /// feature.</summary>
    public string Display => Name;

    /// <summary>#1955: the row's Name wherever WPF reads the item in place
    /// of its container's Name. Rows rebuilt under the keys give the seated
    /// row a new container, which takes the keys while its style is applied
    /// (its TwoWay IsSelected comes before its Name), and UI Automation reads
    /// the row then; a row a republish removed is read with no container at
    /// all. Both read the item's text, which was this type's name.</summary>
    public override string ToString() => Name;

    /// <summary>Indentation follows core's depth; the tree already
    /// nests, so this is presentation only.</summary>
    public ObservableCollection<CanvasOutlineRowViewModel> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    /// <summary>The owning view's activation route — the UIA
    /// <c>Invoke</c>, Enter and double-click all land here, so there is
    /// one activation path per row.</summary>
    internal Action<CanvasOutlineRowViewModel>? Activate { get; set; }

    internal void RaiseActivate() => Activate?.Invoke(this);
}

/// <summary>
/// The tree container. It exists so every item is a
/// <see cref="CanvasOutlineItem"/> and therefore carries the
/// <c>Invoke</c> pattern (contract A8).
/// </summary>
internal sealed class CanvasOutlineTree : LandingTreeView
{
    protected override DependencyObject GetContainerForItemOverride() =>
        new CanvasOutlineItem();

    protected override bool IsItemItsOwnContainerOverride(object item) =>
        item is CanvasOutlineItem;

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new CanvasOutlineTreeAutomationPeer(this);
}

/// <summary>
/// The tree's peer, which exists ONLY to override
/// <see cref="CreateItemAutomationPeer"/>.
/// </summary>
/// <remarks>
/// This is the fix for the round-7 defect. A container peer's patterns
/// are NOT what assistive technology reads: WPF projects each row into
/// the UIA tree as a <see cref="TreeViewDataItemAutomationPeer"/>, and
/// that data peer implements SelectionItem, ExpandCollapse and ScrollItem
/// ITSELF rather than forwarding everything to the container. So the
/// <c>Invoke</c> added to <see cref="CanvasOutlineItemAutomationPeer"/>
/// was real but invisible — a screen reader saw <c>invoke=NULL</c> on
/// every row. Overriding the item-peer factory here and on the item peer
/// puts Invoke on the peer that is actually exposed.
/// </remarks>
internal sealed class CanvasOutlineTreeAutomationPeer : LandingTreeViewAutomationPeer
{
    public CanvasOutlineTreeAutomationPeer(CanvasOutlineTree owner)
        : base(owner)
    {
    }

    protected override ItemAutomationPeer CreateItemAutomationPeer(object item) =>
        new CanvasOutlineRowDataPeer(item, this, null);
}

/// <summary>
/// The peer a screen reader actually reads for a row: WPF's tree data
/// item peer, plus the <c>Invoke</c> the outline's contract A8 requires.
/// </summary>
/// <remarks>
/// Name, ItemStatus and HelpText are deliberately NOT overridden — the
/// base forwards them to the realized container's peer, which is where
/// contracts A9/A10 already put them, and the journey's name/status
/// assertions pass on that path today.
/// </remarks>
internal sealed class CanvasOutlineRowDataPeer
    : TreeViewDataItemAutomationPeer, IInvokeProvider
{
    public CanvasOutlineRowDataPeer(
        object item,
        ItemsControlAutomationPeer itemsControlAutomationPeer,
        TreeViewDataItemAutomationPeer? parentDataItemAutomationPeer)
        : base(item, itemsControlAutomationPeer, parentDataItemAutomationPeer)
    {
    }

    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Invoke
            ? this
            : base.GetPattern(patternInterface);

    /// <summary>The ONE activation route — the same
    /// <see cref="CanvasOutlineRowViewModel.RaiseActivate"/> Enter and
    /// double-click reach, so UIA activation cannot drift from them.</summary>
    public void Invoke() => (Item as CanvasOutlineRowViewModel)?.RaiseActivate();
}

/// <summary>
/// A tree item that also answers <c>Invoke</c>.
/// <see cref="TreeViewItemAutomationPeer"/> implements ExpandCollapse,
/// SelectionItem and ScrollItem but NOT <see cref="IInvokeProvider"/>,
/// and the spec's outline needs Invoke on both the node rows
/// (activation per kind) and the connection rows (follow). Adding an
/// invokable CHILD element instead would put a second peer inside every
/// row, which the journeys' recorded peered-elements-only trap forbids.
/// </summary>
internal sealed class CanvasOutlineItem : LandingTreeViewItem
{
    /// <summary>
    /// R-12 (#1256): the row's context menu EXISTS from the container's
    /// construction — every row's, top level and nested alike, because
    /// every container is made here — and the outline's opening handler
    /// refills it per request.
    /// </summary>
    /// <remarks>
    /// WPF opens the menu that exists when a request arrives: the first
    /// element up the route that carries one. The menu used to be
    /// ASSIGNED inside the opening handler, which is too late for the
    /// request that asked, so the first Shift+F10 or Applications key on
    /// a fresh row climbed past it to the workspace tab's menu (Duplicate
    /// Tab … Close Pane) — the NVDA pass's F13 — and only the next request
    /// found the row's.
    /// </remarks>
    public CanvasOutlineItem()
    {
        ContextMenu = new ContextMenu();
    }

    /// <summary>#1772: the outline's style is built in code and can't be based on
    /// the shell's row, so the row takes the shell's template directly, once it's
    /// where the shell's resources can be found.</summary>
    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);
        ClassicRows.TakeTreeRow(this);
    }

    protected override DependencyObject GetContainerForItemOverride() =>
        new CanvasOutlineItem();

    protected override bool IsItemItsOwnContainerOverride(object item) =>
        item is CanvasOutlineItem;

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new CanvasOutlineItemAutomationPeer(this);

    internal void InvokeRow() =>
        (DataContext as CanvasOutlineRowViewModel)?.RaiseActivate();
}

internal sealed class CanvasOutlineItemAutomationPeer
    : TreeViewItemAutomationPeer, IInvokeProvider
{
    public CanvasOutlineItemAutomationPeer(CanvasOutlineItem owner)
        : base(owner)
    {
    }

    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Invoke
            ? this
            : base.GetPattern(patternInterface);

    /// <summary>
    /// NESTED rows — a group's children, and the selected card's
    /// connection rows — are projected by THIS peer, so it must build the
    /// same Invoke-carrying data peer the tree's peer does. Without this
    /// override only top-level rows would answer Invoke, which is the
    /// same defect one level down.
    /// </summary>
    protected override ItemAutomationPeer CreateItemAutomationPeer(object item) =>
        new CanvasOutlineRowDataPeer(
            item, this, EventsSource as TreeViewDataItemAutomationPeer);

    public void Invoke() => ((CanvasOutlineItem)Owner).InvokeRow();
}

/// <summary>
/// W6-1 PR A (#745): the accessible canvas outline — the primary
/// structured surface. Every card and group in core's reading order,
/// nested by core's <c>depth</c>, with the t0 §3 positional context in
/// each item's ItemStatus and the selected card's connection rows as
/// its children (contracts A8–A14).
///
/// Selection drives the shared <see cref="CanvasSelection"/> through
/// the document (single source of truth; surfaces never hold a
/// selection of their own). Activation opens the card per kind.
/// Returning from an opened card restores focus to its row (WCAG
/// 2.4.3).
/// </summary>
internal sealed class CanvasOutlineView : UserControl
{
    public static readonly DependencyProperty ModelProperty =
        DependencyProperty.Register(
            nameof(Model),
            typeof(CanvasDocumentViewModel),
            typeof(CanvasOutlineView),
            new PropertyMetadata(null, OnModelChanged));

    private readonly CanvasOutlineTree _tree;
    private readonly ObservableCollection<CanvasOutlineRowViewModel> _roots = [];
    private readonly Dictionary<string, CanvasOutlineRowViewModel> _byNode =
        new(StringComparer.Ordinal);

    /// <summary>Row → its parent row. The realization walk needs the
    /// ancestor chain root-first, and nothing else in WPF will give it:
    /// a virtualized container has no visual parent until it exists.</summary>
    private readonly Dictionary<CanvasOutlineRowViewModel, CanvasOutlineRowViewModel> _parentOf =
        [];

    /// <summary>The row this view believes is selected — the one whose
    /// TwoWay flag must be cleared before another is set.</summary>
    private CanvasOutlineRowViewModel? _selectedRow;
    private string? _connectionHost;
    private int _connectionCount;
    private bool _syncingSelection;

    /// <summary>The document's outline the rows were last built from (plan 47
    /// CB-37): during an apply, a seat written before the rows are rebuilt
    /// from the new population is left to the rebuild, and one written after
    /// applies at once.</summary>
    private IReadOnlyList<CanvasOutlineRow>? _builtFrom;

    /// <summary>This VIEW's expansion memory (contract E15, IE-30):
    /// keyed by node id, session-scoped, pruned to the ids the current
    /// population knows (ED-4). Per-VIEW because per-surface — two
    /// panes share one document, and pane A's mutation must not
    /// overwrite pane B's independent expansion intent, which a
    /// document-level set would do.</summary>
    private readonly Dictionary<string, bool> _expansion =
        new(StringComparer.Ordinal);

    /// <summary>WB-13 (#1260): the node whose row last held the keys — a
    /// connection row's source node — kept while something layered over the
    /// tab holds them (a shell overlay such as the palette, a menu), since
    /// those give the keys back; ended when the keys land on another element
    /// outside the outline (<see cref="OnWindowGotKeyboardFocus"/>).</summary>
    private string? _keysRowId;

    /// <summary>Plan 47 CB-46 (#1955, comment 7255708159): the container of
    /// this outline that last took the keys, so a fall to the window from
    /// this outline's rows is told apart from a fall from another
    /// outline's.</summary>
    private CanvasOutlineItem? _keysContainer;

    /// <summary>The previous rebuild's reading order — every node id of
    /// its population — where the successor of a vanished row is
    /// found.</summary>
    private List<string> _lastOrder = [];

    /// <summary>A return kept for an overlay's restore: the row it lands on,
    /// the receipt that landing marks, and whether a row was seated before.
    /// A seated return's row was seated for it; an unselected one never
    /// selects, and with no row it lands on the tree's own landing (Plan 47
    /// CB-46, CD25).</summary>
    private PendingReturn? _pendingReturn;

    private sealed record PendingReturn(string? NodeId, CanvasOperationCompletion? Receipt, bool SeatedBefore);

    /// <summary>The window whose focus changes end a kept lineage, and the
    /// handler watching it.</summary>
    private Window? _keysWindow;
    private readonly KeyboardFocusChangedEventHandler _keysElsewhere;

    public CanvasOutlineView()
    {
        _tree = new CanvasOutlineTree
        {
            ItemsSource = _roots,
            ItemTemplate = RowTemplate(),
            ItemContainerStyle = RowContainerStyle(),
            // §E TE-8: the context menu's rows build per request, per
            // row, from the ONE plan, so the Applications key, Shift+F10
            // and the pointer all take the same derived rows (IE-31; the
            // census asserts equality) — into the row's PERSISTENT menu,
            // which exists from the container's construction (R-12,
            // `CanvasOutlineItem`), because WPF opens the menu that
            // exists when the request arrives.
            BorderThickness = new Thickness(0),
        };
        _tree.AddHandler(
            System.Windows.FrameworkElement.ContextMenuOpeningEvent,
            new System.Windows.Controls.ContextMenuEventHandler(
                OnRowContextMenuOpening),
            handledEventsToo: false);
        ScrollViewer.SetCanContentScroll(_tree, true);
        VirtualizingStackPanel.SetIsVirtualizing(_tree, true);
        // Standard, NOT Recycling (contract A8): a recycled container
        // re-uses one automation peer for different rows, which is the
        // W4-1 UIA-safe setting's whole point.
        VirtualizingStackPanel.SetVirtualizationMode(
            _tree, VirtualizationMode.Standard);
        AutomationProperties.SetAutomationId(_tree, "CanvasOutlineTree");
        // R-4 (#1246; the spec review, round 21): two cards may read
        // alike; each tree level tells its own rows apart.
        SiblingNames.SetNamePath(_tree, nameof(CanvasOutlineRowViewModel.Name));
        SiblingNames.SetNoun(_tree, "item");
        AutomationProperties.SetName(_tree, CanvasPhrase.OutlineName);
        _tree.ItemContainerGenerator.StatusChanged += (_, _) =>
        {
            if (_tree.ItemContainerGenerator.Status
                != System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
            {
                return;
            }
            // POSTED, not called: this fires from inside the generator's
            // own pass, and a delivery attempt lays out and may ask the
            // panel to bring an index into view — re-entering generation
            // and throwing "Cannot call StartAt when content generation
            // is in progress". Background priority runs it after the
            // pass completes.
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                () => ContainersRealized?.Invoke());
        };
        _tree.SelectedItemChanged += OnTreeSelectionChanged;
        _tree.GotKeyboardFocus += OnTreeGotKeyboardFocus;
        _keysElsewhere = OnWindowGotKeyboardFocus;
        Loaded += (_, _) => WatchTheWindow(Window.GetWindow(this));
        Unloaded += (_, _) => WatchTheWindow(null);
        _tree.KeyDown += OnTreeKeyDown;
        _tree.MouseDoubleClick += OnTreeDoubleClick;
        Content = _tree;
        // W7-7 PR 4 (#1247, R-5; codex round 5): a restore whose token is
        // the bare outline lands as the projection does — the seated row,
        // else the first, delivered silently. The generic tree landing would
        // focus a row whose own selection echo narrates a move (t0 §1.5).
        SelectorFocus.SetOwnLanding(_tree, FocusTree);
    }

    public CanvasDocumentViewModel? Model
    {
        get => (CanvasDocumentViewModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    /// <summary>Raised when a text card's read-only detail was
    /// published — the surface moves focus there (contract A13).</summary>

    /// <summary>The tree realized containers — a pending focus request
    /// that could not reach its row may be deliverable now.</summary>
    internal event Action? ContainersRealized;

    internal TreeView TreeForTests => _tree;

    internal IReadOnlyList<CanvasOutlineRowViewModel> RootsForTests => _roots;

    /// <summary>
    /// Deliver focus to a row, REALIZING its container first. Returns
    /// the row on success and null when the container could not be
    /// realized — and null must not be read as "delivered", which is
    /// the whole point (contract A14).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Under virtualization a row's container does not exist until the
    /// panel makes it, and an ancestor group must be expanded before its
    /// children are items at all. The walk is the documented one: from
    /// the root down, expand, lay out, ask the generator, and if the
    /// container is still absent bring its index into view through the
    /// virtualizing panel and lay out again.
    /// </para>
    /// <para>
    /// The previous version fell back to <c>_tree.Focus()</c> and
    /// returned the row anyway, so an unrealized container reported
    /// SUCCESS and consumed the request — focus landed on the tree, the
    /// row was never read, and nothing retried. A failure here leaves
    /// the request pending so the next realization delivers it.
    /// </para>
    /// </remarks>
    internal CanvasOutlineRowViewModel? DeliverFocus(string nodeId) =>
        SeatFocus(nodeId) == LandingSeat.Seated && _byNode.TryGetValue(nodeId, out CanvasOutlineRowViewModel? row)
            ? row
            : null;

    /// <summary>W7-7 PR 8 (R-10): <see cref="DeliverFocus"/> as the tri-state a
    /// terminal landing needs. NOT YET while the row has no realized container
    /// (or the tree has not rebuilt from the rows the surface chose among) —
    /// the next realization re-asks; SEATED when its container took focus;
    /// REFUSED when the realized container will not.</summary>
    internal LandingSeat SeatFocus(string nodeId)
    {
        if (Model is not { } model
            || !_byNode.TryGetValue(nodeId, out CanvasOutlineRowViewModel? target))
        {
            return LandingSeat.NotYet;
        }
        // Contract C12 / CD-40: a delivery is a LANDING, not a move the
        // user made, so it is silent. The whole body runs inside the sync
        // guard — WPF's TreeViewItem selects itself on GotFocus, so the
        // container's own echo would otherwise reach `SelectNode` and
        // narrate a `CanvasMovedTo` on top of the row the screen reader
        // is already reading (t0 §1.5 doubling). The shared selection
        // still follows the reader, because R-B says there is exactly one
        // of it — it just follows silently.
        _syncingSelection = true;
        try
        {
            SetSelectedRow(target);
            model.SeatSelectionSilently(nodeId);
            if (RealizeContainer(target) is not { } container)
            {
                return LandingSeat.NotYet;
            }
            if (!container.Focus())
            {
                return container.IsVisible ? LandingSeat.Refused : LandingSeat.NotYet;
            }
            // WB-13 (#1260): the overlay's restore landed on the successor
            // seated for it — the operation's one focus return.
            if (_pendingReturn is { } pending
                && string.Equals(pending.NodeId, nodeId, StringComparison.Ordinal))
            {
                _pendingReturn = null;
                _ = pending.Receipt?.TryMarkFocusReturned();
            }
            return LandingSeat.Seated;
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    /// <summary>
    /// Whether the tree can move the reader one row in this direction
    /// itself — the navigator's boundary question (contract C3).
    /// </summary>
    /// <remarks>
    /// The tree's own rows, not core's reading order: a connection row
    /// under the selected card is a reading stop the tree visits
    /// (contract A11), and asking core's order instead would report
    /// "End of canvas." while a connection row was still below the
    /// cursor.
    /// </remarks>
    internal bool CanMoveFocus(bool forward)
    {
        List<CanvasOutlineRowViewModel> visible = VisibleRows();
        if (visible.Count == 0)
        {
            return false;
        }
        CanvasOutlineRowViewModel? current = FocusedRow() ?? _selectedRow;
        if (current is null)
        {
            return true;
        }
        int index = visible.IndexOf(current);
        if (index < 0)
        {
            return true;
        }
        return forward ? index < visible.Count - 1 : index > 0;
    }

    /// <summary>The rows a reader can arrow through right now: the tree
    /// in order, descending only into expanded rows.</summary>
    private List<CanvasOutlineRowViewModel> VisibleRows()
    {
        var visible = new List<CanvasOutlineRowViewModel>();
        void Walk(IEnumerable<CanvasOutlineRowViewModel> rows)
        {
            foreach (CanvasOutlineRowViewModel row in rows)
            {
                visible.Add(row);
                if (row.IsExpanded)
                {
                    Walk(row.Children);
                }
            }
        }
        Walk(_roots);
        return visible;
    }

    /// <summary>
    /// The row that owns keyboard focus. WPF focuses the CONTAINER for a
    /// tree row, so the focused element is the item itself.
    /// </summary>
    private static CanvasOutlineRowViewModel? FocusedRow() =>
        Keyboard.FocusedElement is CanvasOutlineItem item
            ? item.DataContext as CanvasOutlineRowViewModel
            : null;

    internal bool HasKeyboardFocus => _tree.IsKeyboardFocusWithin;

    /// <summary>Put the reader on a ROW of the tree — the seated card's,
    /// else the first — reporting whether one took the keys: a collapsed
    /// projection cannot, and a caller with nowhere else to go needs to
    /// know that (contract C6).</summary>
    /// <remarks>
    /// W7-7 PR 4 (#1247, R-5; spec review round 23): this focused the bare
    /// tree. WPF hands a tree's keys to its selected row only when there is
    /// one, so with no card seated the tree kept them and Left and Right
    /// left the outline; with one seated WPF forwarded them, but the tree's
    /// own Focus() answered false and FocusProjection went on past a landing
    /// that had happened (the W7-6 #1240 shape; OutlineLandingTests measures
    /// both). The landing is the delivery's — realized, silent, and
    /// reported truthfully — and a seat that cannot be delivered (filtered
    /// out) gives way to the first row. A tree with NO rows is its own stop
    /// (AR-6) and takes the keys itself — the menu key's answer on an empty
    /// outline (#1283, contract 34 C3) is spoken from there.
    /// </remarks>
    internal bool FocusTree()
    {
        if (_roots.Count == 0)
        {
            return SelectorFocus.FocusSelectedOrFirstRow(_tree);
        }

        // Plan 47 CB-46 (CD25): a return that
        // began with nothing selected never selects. It gives the keys to the
        // row kept for it, unselected, else to the tree's own landing, and
        // never goes on to the seats below.
        if (_selectedRow is null && _pendingReturn is { SeatedBefore: false } unseated)
        {
            _pendingReturn = null;
            bool landed = ReturnUnselected(unseated.NodeId);
            if (landed)
            {
                _ = unseated.Receipt?.TryMarkFocusReturned();
            }
            return landed;
        }

        if (_selectedRow is { IsConnection: false } seated && DeliverFocus(seated.Id) is not null)
        {
            return true;
        }

        return _roots.FirstOrDefault() is { IsConnection: false } first
            && !ReferenceEquals(first, _selectedRow)
            && DeliverFocus(first.Id) is not null;
    }

    /// <summary>The container for a row at any depth, realized if it
    /// can be. Null when the panel would not make it.</summary>
    private CanvasOutlineItem? RealizeContainer(CanvasOutlineRowViewModel target)
    {
        // Root-first path, so every ancestor is expanded before its
        // children are asked for.
        var path = new List<CanvasOutlineRowViewModel>();
        for (CanvasOutlineRowViewModel? step = target;
            step is not null;
            step = _parentOf.GetValueOrDefault(step))
        {
            path.Add(step);
        }
        path.Reverse();

        ItemsControl parent = _tree;
        CanvasOutlineItem? container = null;
        foreach (CanvasOutlineRowViewModel step in path)
        {
            container = RealizeChild(parent, step);
            if (container is null)
            {
                return null;
            }
            if (!ReferenceEquals(step, target))
            {
                // An ancestor: its children are not items until it is
                // expanded, so expanding IS part of realization.
                step.IsExpanded = true;
                container.UpdateLayout();
            }
            parent = container;
        }
        container?.BringIntoView();
        return container;
    }

    private static CanvasOutlineItem? RealizeChild(ItemsControl parent, object item)
    {
        parent.ApplyTemplate();
        parent.UpdateLayout();
        if (parent.ItemContainerGenerator.ContainerFromItem(item) is CanvasOutlineItem ready)
        {
            return ready;
        }
        int index = parent.Items.IndexOf(item);
        if (index < 0)
        {
            return null;
        }
        // Virtualized away: ask the panel for it by index, which is the
        // one supported way to make a container that does not exist.
        if (FindVisualChild<VirtualizingStackPanel>(parent) is { } panel)
        {
            panel.BringIndexIntoViewPublic(index);
            parent.UpdateLayout();
        }
        return parent.ItemContainerGenerator.ContainerFromItem(item) as CanvasOutlineItem;
    }

    /// <summary>Plan 47 CB-46 (#2100): the container a row has now, at any
    /// depth, realizing nothing. Null for a row with none, and for a row no
    /// longer in the tree.</summary>
    private CanvasOutlineItem? ExistingContainer(CanvasOutlineRowViewModel row)
    {
        ItemsControl? parent = _parentOf.TryGetValue(row, out CanvasOutlineRowViewModel? up)
            ? ExistingContainer(up)
            : _tree;
        return parent?.ItemContainerGenerator.ContainerFromItem(row) as CanvasOutlineItem;
    }

    private static TChild? FindVisualChild<TChild>(DependencyObject parent)
        where TChild : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is TChild match)
            {
                return match;
            }
            if (FindVisualChild<TChild>(child) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }

    private static void OnModelChanged(
        DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (CanvasOutlineView)d;
        if (e.OldValue is CanvasDocumentViewModel oldModel)
        {
            oldModel.OutlinePublished -= view.OnOutlinePublished;
            oldModel.Selection.PropertyChanged -= view.OnSelectionChanged;
        }
        if (e.NewValue is CanvasDocumentViewModel model)
        {
            model.OutlinePublished += view.OnOutlinePublished;
            model.Selection.PropertyChanged += view.OnSelectionChanged;
        }
        // Another document's rows: nothing the previous one's keys held is
        // in them.
        view._keysRowId = null;
        view._keysContainer = null;
        view._lastOrder = [];
        view._pendingReturn = null;
        view.Rebuild();
    }

    private void OnOutlinePublished(object? sender, EventArgs e) =>
        Rebuild((e as CanvasOutlinePublishedEventArgs)?.Receipt);

    /// <summary>WB-13 (#1260): the keys' lineage follows the row that takes
    /// them.</summary>
    private void OnTreeGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is CanvasOutlineItem container)
        {
            _keysContainer = container;
        }
        if (KeysNodeOf((e.NewFocus as CanvasOutlineItem)?.DataContext as CanvasOutlineRowViewModel) is { } node)
        {
            _keysRowId = node;
        }
        // Plan 47 CB-46: keys back on this outline's rows end an unselected
        // return.
        if (_pendingReturn is { SeatedBefore: false })
        {
            _pendingReturn = null;
        }
    }

    /// <summary>WB-13 (#1260): the lineage ends when the keys land on another
    /// element outside the outline, classified as the surface classifies a
    /// loss (contract C8) — another pane, or an overlay's restore that put
    /// them elsewhere (red team H1) — so a later publication never seats a
    /// row for keys that are not coming back. An overlay or a menu is
    /// layered over the tab and still holds them; the window itself is no
    /// landing (focus falling while an overlay collapses) unless the keys
    /// fell to it from this outline's own rows, and a window deactivation
    /// lands nowhere.</summary>
    private void OnWindowGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_keysRowId is null
            || _tree.IsKeyboardFocusWithin
            || e.NewFocus is null)
        {
            return;
        }
        // Plan 47 CB-46 (#1955, comment 7255708159): keys that fall to the
        // window from the container of this outline that last held them, or
        // from its tree, are no overlay's to give back, so the lineage ends
        // there, and a later change seats no row while they sit on the
        // window. An overlay that collapses drops them from its own element,
        // and another outline's rows are not this one's.
        bool fellFromTheRows = e.NewFocus is Window
            && e.OldFocus is not null
            && (ReferenceEquals(e.OldFocus, _keysContainer) || ReferenceEquals(e.OldFocus, _tree));
        if (!fellFromTheRows
            && (e.NewFocus is Window
                || CanvasSurfaceView.ClassifyFocusLoss() != CanvasFocusDeparture.PaneFocus))
        {
            // Plan 47 CB-46 (CD25): an overlay or a
            // menu that takes the keys from a row while nothing is selected
            // owes that row an unselected return, whether or not anything
            // changes under it.
            if (e.NewFocus is not Window && _selectedRow is null)
            {
                _pendingReturn ??= new PendingReturn(_keysRowId, null, SeatedBefore: false);
            }
            return;
        }
        _keysRowId = null;
        _keysContainer = null;
        _pendingReturn = null;
    }

    private void WatchTheWindow(Window? window)
    {
        _keysWindow?.RemoveHandler(Keyboard.GotKeyboardFocusEvent, _keysElsewhere);
        _keysWindow = window;
        _keysWindow?.AddHandler(Keyboard.GotKeyboardFocusEvent, _keysElsewhere, handledEventsToo: true);
    }

    private static string? KeysNodeOf(CanvasOutlineRowViewModel? row) =>
        row is null ? null : row.IsConnection ? row.SourceNodeId : row.Id;

    private void OnSelectionChanged(
        object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CanvasSelection.Selected))
        {
            // Plan 47 CB-37 (the diff red team's F1, Codex round 1): a seat
            // an apply writes is always followed by the rows' republish, and
            // the rebuild applies it to the rows it builds. Applied to the old
            // rows first, it deselected the row that held the keys and removed
            // the old seat's connection rows, the one holding the keys among
            // them, before the reader's landing existed. Only until the rows
            // are rebuilt from the apply's population: a seat made after that
            // in the same apply (a delivery during the rebuild, or the
            // surface's landing on the republish) applies at once.
            if (Model is { IsApplying: true } model && !ReferenceEquals(_builtFrom, model.Outline))
            {
                return;
            }
            ApplySelection();
        }
        else if (e.PropertyName == nameof(CanvasSelection.Marked))
        {
            RefreshMarks();
        }
    }

    /// <summary>§G G1: a marks-only publication changes no row and
    /// raises no <see cref="CanvasDocumentViewModel.OutlinePublished"/>,
    /// so the rows' ItemStatus is refreshed here, in place, from the
    /// mirror the apply just seeded — the outline's ", marked" is the
    /// publication's marked intent, never a stale snapshot of it.</summary>
    private void RefreshMarks()
    {
        if (Model is not { } model)
        {
            return;
        }
        bool filtered = model.FilterActive;
        foreach ((string id, CanvasOutlineRowViewModel row) in _byNode)
        {
            row.RefreshStatus(model.Selection.IsMarked(id), filtered);
        }
    }

    /// <summary>Core's flat, depth-annotated reading order becomes a
    /// tree — the host derives no containment (R-D; the depth column is
    /// 0b-8's tree, already). TWO passes, always: containment is read
    /// from the UNFILTERED rows, then the displayed rows are attached to
    /// it (CD-45). With no needle the second pass walks the same rows,
    /// which is the same shape rather than a special case.</summary>
    private void Rebuild(CanvasOperationCompletion? receipt = null)
    {
        // Plan 47 CB-37: from here on a seat applies at once, during an apply
        // included (see OnSelectionChanged).
        _builtFrom = Model?.Outline;
        // WB-13 (#1260): where the keys are, and which row they belong to,
        // BEFORE the rows are torn down — the row may be gone from the next
        // ones, and its container with it.
        bool keysHere = HasKeyboardFocus;
        string? keysRow = keysHere ? KeysNodeOf(FocusedRow()) ?? _keysRowId : _keysRowId;
        // Plan 47 CB-46 (#1955, comment 7258737963, point 2): whether a row was
        // seated before this publication. A mutation's own seat waits for this
        // rebuild (OnSelectionChanged), so for its rows this is the seat
        // before the change.
        bool seatedBefore = _selectedRow is not null;
        List<string> lastOrder = _lastOrder;
        PendingReturn? pending = _pendingReturn;
        _pendingReturn = null;

        // E15: remember what the reader expanded BEFORE the rows are
        // torn down — a funnel republish rebuilds every row, and the
        // default-open rule below would otherwise undo every collapse.
        // Group rows only: connection-host expansion is the selection's,
        // re-derived on every sync. And only groups that HAD members:
        // an empty group offered no choice, so its default-collapsed
        // state is not a collapse the reader asked for — when its first
        // member arrives it opens by default like any other (§G2 TG2-9,
        // CD-33; the journey found the moved card hidden behind it).
        foreach ((string id, CanvasOutlineRowViewModel row) in _byNode)
        {
            if (row.IsGroup && row.Children.Any(child => !child.IsConnection))
            {
                _expansion[id] = row.IsExpanded;
            }
        }
        _roots.Clear();
        _byNode.Clear();
        _parentOf.Clear();
        _selectedRow = null;
        _connectionHost = null;
        _connectionCount = 0;
        if (Model is not { } model)
        {
            _lastOrder = [];
            return;
        }
        // CONTAINMENT COMES FROM THE WHOLE CANVAS, not from the rows
        // that survived a filter (contract C10, CD-45).
        //
        // The depth stack used to run over the FILTERED rows, which reads
        // as the same thing and is not: depth is a position in core's
        // reading order, so a survivor whose own group was filtered out
        // attached to whatever survivor happened to be shallower and
        // earlier — a card from an UNRELATED branch. That is a containment
        // claim the file does not make, and a screen reader reads it as
        // one ("Evidence, inside Quarter"), which is worse than the flat
        // list CD-45 chose over it.
        //
        // So the parent chain is the UNFILTERED outline's, and each
        // survivor attaches to its nearest surviving TRUE ancestor — or
        // becomes a root, which is CD-45's promotion said properly.
        // mac's flat outline has no such case (CD-33). The chain comes
        // from the POPULATION, which owns the one depth-walk
        // derivation — this view carried a line-for-line copy of it,
        // with the depth-gap fix only in the copy that documented it,
        // until the cleanup pass folded the two.
        CanvasPopulation? population = model.AppliedPopulation;
        _lastOrder = population is null ? [] : [.. population.Outline.Select(row => row.NodeId)];

        // ED-4's drop rule, against the POPULATION rather than the
        // displayed rows: a group hidden by a filter keeps its remembered
        // collapse for the filter's clearing, but an id this canvas no
        // longer contains — or never did, after a model swap — is
        // forgotten here, before the memory is consulted.
        if (population is not null)
        {
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (CanvasOutlineRow row in population.Outline)
            {
                known.Add(row.NodeId);
            }
            var stale = new List<string>();
            foreach (string id in _expansion.Keys)
            {
                if (!known.Contains(id))
                {
                    stale.Add(id);
                }
            }
            foreach (string id in stale)
            {
                _ = _expansion.Remove(id);
            }
        }

        bool filtered = model.FilterActive;
        foreach (CanvasOutlineRow row in model.FilteredOutline)
        {
            var line = CanvasOutlineRowViewModel.ForNode(
                row, model.Selection.IsMarked(row.NodeId), filtered);
            line.Activate = ActivateRow;
            // Walk the TRUE chain until a surviving ancestor is found.
            // The rows arrive in reading order, so an ancestor that
            // survived has already been materialized.
            CanvasOutlineRowViewModel? parent = null;
            string? ancestor = population?.Parent(row.NodeId);
            while (ancestor is not null)
            {
                if (_byNode.TryGetValue(ancestor, out CanvasOutlineRowViewModel? found))
                {
                    parent = found;
                    break;
                }
                ancestor = population?.Parent(ancestor);
            }
            if (parent is null)
            {
                _roots.Add(line);
            }
            else
            {
                parent.Children.Add(line);
                _parentOf[line] = parent;
                // A group with members is expandable; it opens by
                // default so a first read is the whole structure —
                // unless THIS view's reader already chose (E15).
                parent.IsExpanded =
                    !_expansion.TryGetValue(parent.Id, out bool kept) || kept;
            }
            _byNode[row.NodeId] = line;
        }
        ApplySelection();
        if (!ReturnTheKeys(keysHere, keysRow, seatedBefore, lastOrder, receipt, pending?.Receipt)
            && pending is { SeatedBefore: true }
            && string.Equals(_selectedRow?.Id, pending.NodeId, StringComparison.Ordinal))
        {
            // A republish before the overlay's restore ran (the posted apply
            // after a synchronous one): the successor is still the seat, and
            // the restore still owes it the keys. An unselected return is
            // kept by ReturnTheKeys itself.
            _pendingReturn = pending;
        }
    }

    /// <summary>
    /// WB-13 (#1260): the row that held the keys is gone from the rebuilt
    /// outline (deleted, ungrouped away) and nothing is
    /// seated — the operation cleared the seat. Find its successor in the
    /// previous reading order — the next surviving row, else the previous,
    /// else none — and land it by where the keys are now. Returns whether
    /// a return was made or set up.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The outline holds the keys (their row was deleted under them): the
    /// successor is delivered at once — seated silently inside the sync
    /// guard, contract C12 / CD-40, so the operation's own confirmation is
    /// the one utterance — and with no successor the tree's own landing
    /// takes them (the tree itself when it has no rows, AR-6). Without the
    /// return WPF dropped the keys on the window: "Slate, window", and the
    /// canvas chords dead until F6.
    /// </para>
    /// <para>
    /// A shell overlay or a menu holds the keys (the palette's Delete, its
    /// publication arriving while the palette is open, or after it closed
    /// and before its posted restore ran): the successor is SEATED without
    /// taking the keys. The overlay gives them back through its own
    /// restore, whose token is the deleted row's dead container; the region
    /// guard lands that token on its rows' own landing, which is the seated
    /// row (contract 40 R-5 (h)). Taking the keys out of an open palette
    /// would be read under a palette still on screen, and the restore would
    /// stand down for it.
    /// </para>
    /// <para>
    /// Plan 47 CB-37 (find 5): when a mutation clears the selection and the
    /// keys' row survives it, that row takes the keys back while the outline
    /// holds them, and is seated silently.
    /// </para>
    /// <para>
    /// Plan 47 CB-46 (CD25): a return that began with nothing selected never
    /// selects, whether the keys' row survived the change, moved or went,
    /// with a receipt or without one. The keys' row, else its successor,
    /// else the tree's own landing takes the keys back unselected
    /// (<see cref="ReturnUnselected"/>); under an overlay or a menu that
    /// return is kept for the restore (<see cref="FocusTree"/>).
    /// </para>
    /// </remarks>
    private bool ReturnTheKeys(
        bool keysHere,
        string? keysRow,
        bool seatedBefore,
        List<string> lastOrder,
        CanvasOperationCompletion? receipt,
        CanvasOperationCompletion? carried)
    {
        if (keysRow is null || _selectedRow is not null)
        {
            return false;
        }
        bool survived = _byNode.ContainsKey(keysRow);
        if (!seatedBefore && !keysHere)
        {
            // Plan 47 CB-46 (CD25): an overlay
            // or a menu holds the keys and nothing was selected. The return is
            // kept for its restore, unselected: the keys' row if the change left
            // it, else its successor, else none (the tree's own landing). Only
            // on the outline the reader is coming back to.
            if (!IsVisible || Model?.Selection.ActiveSurface != CanvasSurfaceKind.Outline)
            {
                return false;
            }
            string? row = survived ? keysRow : SuccessorOf(keysRow, lastOrder);
            if (row is not null)
            {
                _keysRowId = row;
            }
            _pendingReturn = new PendingReturn(row, receipt ?? carried, SeatedBefore: false);
            return true;
        }
        if (survived)
        {
            // Plan 47 CB-37 (find 5): a mutation cleared the selection and left
            // the keys' row in place (Ungroup from a group row's context menu
            // while the keys sat on a member). The rebuilt row takes the keys
            // back, which seats it silently: in the outline the row that holds
            // the keys is the selection. Without this the keys fell to the
            // window. Only for a mutation's rows, with the keys here: a filter
            // or a reload is selection-neutral. And only while nothing is
            // selected (the diff red team's F3): a seat this outline does not
            // show (a create a filter hides) is still the effect's seat.
            if (!keysHere || Model?.Selection.Selected is not null)
            {
                return false;
            }
            // Plan 47 CB-46 (#1955, comment 7258737963, point 2; CD25): a change
            // made while nothing was selected leaves nothing selected, with a
            // receipt or without one (an undo or a redo carries none), and the
            // row takes the keys back unselected. That seats nothing, so a
            // filter stays selection-neutral; a load seats a row before the
            // rows are rebuilt, so it stops at the check above. Only a mutation
            // that cleared a seat seats the row.
            if (!seatedBefore)
            {
                if (ReturnUnselected(keysRow))
                {
                    _ = receipt?.TryMarkFocusReturned();
                }
                return true;
            }
            if (receipt is null)
            {
                return false;
            }
            if (DeliverFocus(keysRow) is not null)
            {
                _ = receipt.TryMarkFocusReturned();
            }
            return true;
        }
        string? successor = SuccessorOf(keysRow, lastOrder);
        if (keysHere)
        {
            // Plan 47 CB-46 (CD25): after a change made while nothing was
            // selected, the successor, else the tree's own landing, takes the
            // keys unselected, and nothing is seated.
            bool landed = !seatedBefore
                ? ReturnUnselected(successor)
                : successor is null
                    ? FocusTree()
                    : DeliverFocus(successor) is not null;
            if (landed)
            {
                _ = receipt?.TryMarkFocusReturned();
            }
            return true;
        }
        // Only a mutation's rows, on the outline the reader is coming back
        // to (red team H1): a filter or a reload is selection-neutral, and a
        // hidden outline seating its successor would pan the visual board or
        // move the table's row to it.
        if (successor is null
            || receipt is null
            || !IsVisible
            || Model?.Selection.ActiveSurface != CanvasSurfaceKind.Outline)
        {
            return false;
        }
        SeatWithoutKeys(successor);
        _pendingReturn = new PendingReturn(successor, receipt, SeatedBefore: true);
        return true;
    }

    /// <summary>The first row after <paramref name="gone"/> in the previous
    /// reading order that the rebuilt outline still shows, else the last one
    /// before it, else none. A group counts; a connection row never, it is
    /// not in the order.</summary>
    private string? SuccessorOf(string gone, List<string> order)
    {
        int at = order.IndexOf(gone);
        if (at < 0)
        {
            return null;
        }
        for (int index = at + 1; index < order.Count; index++)
        {
            if (_byNode.ContainsKey(order[index]))
            {
                return order[index];
            }
        }
        for (int index = at - 1; index >= 0; index--)
        {
            if (_byNode.ContainsKey(order[index]))
            {
                return order[index];
            }
        }
        return null;
    }

    /// <summary>The seat a delivery makes — the row and the shared selection,
    /// silently, inside the sync guard — without taking the keys.</summary>
    private void SeatWithoutKeys(string nodeId)
    {
        if (Model is not { } model || !_byNode.TryGetValue(nodeId, out CanvasOutlineRowViewModel? row))
        {
            return;
        }
        bool outer = _syncingSelection;
        _syncingSelection = true;
        try
        {
            SetSelectedRow(row);
            model.SeatSelectionSilently(nodeId);
        }
        finally
        {
            _syncingSelection = outer;
        }
        // The keys come back here, through the overlay's restore.
        _keysRowId = nodeId;
    }

    /// <summary>Plan 47 CB-46 (#1955, comment 7258737963, point 2; CD25): a
    /// row takes the keys and nothing is seated. The row takes them as a
    /// landing does (<see cref="LandingTreeViewItem.FocusUnselected"/>),
    /// unselected, so no selection changes on the rows and none is raised to
    /// a client. Returns whether the row took them.</summary>
    private bool HoldTheKeysUnseated(string nodeId) =>
        _byNode.TryGetValue(nodeId, out CanvasOutlineRowViewModel? row)
        && RealizeContainer(row) is { } container
        && LandingTreeViewItem.FocusUnselected(container);

    /// <summary>Plan 47 CB-46 (CD25): the one landing
    /// of a return that began with nothing selected. The row takes the keys
    /// unselected (<see cref="HoldTheKeysUnseated"/>); with no row, or one
    /// that cannot take them, the tree's own landing does, which selects
    /// nothing: its first row unselected, or the tree itself when it has no
    /// rows (a landing tree with rows hands its own keys on,
    /// <see cref="LandingTreeView"/>). Returns whether the keys
    /// landed.</summary>
    private bool ReturnUnselected(string? nodeId) =>
        (nodeId is not null && HoldTheKeysUnseated(nodeId))
        || SelectorFocus.FocusSelectedOrFirstRow(_tree);

    /// <summary>
    /// Connection rows materialize under the SELECTED card only
    /// (contract A11): linear reading stays concise at 2,000 nodes, and
    /// PR C's follow-connection commands are the canvas-wide traversal.
    /// They come FIRST among the row's children, which reproduces mac's
    /// flat line order as a depth-first walk (CD-33).
    /// </summary>
    private void ApplySelection()
    {
        if (Model is not { } model)
        {
            return;
        }
        // The WHOLE body is the model → view direction, so none of it
        // may be read back as a user action. Guarding only the
        // `IsSelected` assignment was not enough: removing the
        // connection rows below removes a row that may currently BE the
        // tree's selection (arrow onto a connection row, then follow),
        // and WPF answers by re-selecting the parent container — which
        // came back through OnTreeSelectionChanged as a fresh user
        // selection and dragged the model back to the card the user had
        // just left. Found by `ArrowingOntoAConnectionRowLeavesItReadable`.
        // SAVED and restored, not forced false: `DeliverFocus` seats the
        // shared selection inside its OWN guard, which re-enters here
        // through the selection's property change — and a bare
        // `finally { false }` would drop the outer guard while the
        // delivery still had a container focus to take, letting WPF's
        // own selection echo reach `SelectNode` (contract C12).
        bool outer = _syncingSelection;
        _syncingSelection = true;
        try
        {
            ApplySelectionCore(model);
        }
        finally
        {
            _syncingSelection = outer;
        }
    }

    private void ApplySelectionCore(CanvasDocumentViewModel model)
    {
        if (_connectionHost is { } previous
            && !string.Equals(previous, model.Selection.Selected, StringComparison.Ordinal)
            && _byNode.TryGetValue(previous, out CanvasOutlineRowViewModel? host))
        {
            for (int index = 0; index < _connectionCount; index++)
            {
                _ = _parentOf.Remove(host.Children[0]);
                host.Children.RemoveAt(0);
            }
            _connectionHost = null;
            _connectionCount = 0;
        }
        if (model.Selection.Selected is not { } selected
            || !_byNode.TryGetValue(selected, out CanvasOutlineRowViewModel? line))
        {
            // Plan 47 CB-37 (#1724): nothing selected, or a seat this outline
            // does not show, leaves no row marked. A row left marked was
            // selected again by the container WPF made for it later (the rows
            // an edit rebuilt, an outline shown for the first time), and the
            // TwoWay binding sent that back through OnTreeSelectionChanged as
            // a move the reader never made, over their deselect. Cleared AFTER
            // the connection rows above are removed: removing a connection row
            // the tree had selected makes WPF select its host again (A11), and
            // a clear made before that would leave the host marked. Inside the
            // sync guard ApplySelection holds, so WPF's own deselection echo
            // carries a null and is ignored, and the landing (FocusTree) then
            // has no stale row to deliver. An apply's own seat never reaches
            // here before its rows' republish (OnSelectionChanged leaves it to
            // the rebuild, the diff red team's F1).
            if (_selectedRow is { } stale)
            {
                stale.IsSelected = false;
                _selectedRow = null;
            }
            return;
        }
        if (!string.Equals(_connectionHost, selected, StringComparison.Ordinal))
        {
            IReadOnlyList<CanvasNeighbor> neighbors = model.NeighborsOf(selected);
            for (int index = 0; index < neighbors.Count; index++)
            {
                var connection = CanvasOutlineRowViewModel.ForConnection(
                    line.Row!,
                    neighbors[index],
                    model.RowFor(neighbors[index].OtherNode)?.Kind ?? "text",
                    index + 1,
                    neighbors.Count);
                connection.Activate = ActivateRow;
                line.Children.Insert(index, connection);
                _parentOf[connection] = line;
            }
            _connectionHost = selected;
            _connectionCount = neighbors.Count;
            if (neighbors.Count > 0
                && model.Selection.ActiveSurface == CanvasSurfaceKind.Outline)
            {
                // Never hidden behind a collapse the user did not ask
                // for (CD-33) — while the outline IS the showing
                // surface. A seat synchronized into a hidden outline
                // seats WITHOUT expanding (E15's cause rule): the §C
                // m-5 sibling is discharged here, at the source of the
                // unwanted expansion bit, not papered over in the
                // preservation above.
                line.IsExpanded = true;
            }
        }
        SetSelectedRow(line);
    }

    /// <summary>
    /// Seat selection on exactly one row: the previous row's TwoWay flag
    /// is cleared FIRST, then the new one is set.
    /// </summary>
    /// <remarks>
    /// Leaving the old flag true let WPF's own deselection echo back
    /// through the binding after the new row was already seated — a
    /// stale write of the row the user had just left. Clearing it here,
    /// inside the sync guard, means the echo has nothing to say.
    /// </remarks>
    private void SetSelectedRow(CanvasOutlineRowViewModel row)
    {
        if (_selectedRow is { } previous && !ReferenceEquals(previous, row))
        {
            previous.IsSelected = false;
        }
        _selectedRow = row;
        row.IsSelected = true;
    }

    private void OnTreeSelectionChanged(
        object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_syncingSelection || Model is not { } model)
        {
            return;
        }
        if (e.NewValue is not CanvasOutlineRowViewModel line)
        {
            // Plan 47 CB-46 (#2100, the owner's call): a node row deselected
            // where it stands (UI Automation's RemoveFromSelection on its
            // SelectionItem) deselects its card, through the call the board
            // card's RemoveFromSelection makes, so both doors say the same.
            // Its own container is still in the tree and reads not selected;
            // a row the rows' teardown removed has none, and the deselections
            // WPF makes for this view's own changes come inside the sync guard.
            if (e.NewValue is null
                && e.OldValue is CanvasOutlineRowViewModel { IsConnection: false } left
                && string.Equals(model.Selection.Selected, left.Id, StringComparison.Ordinal)
                && ExistingContainer(left) is { IsSelected: false })
            {
                model.SelectNode(null);
            }
            return;
        }
        // Connection lines are NOT canvas selection state, and arrowing
        // onto one must not act (contract A11; spec behavior 3 gives
        // them `Invoke` = follow, and mac's `returnOpensRow` is the same
        // split). Following here made them unreadable: the arrow key
        // that landed on the row immediately moved the model's
        // selection to the other card, which rebuilt the connection
        // children out from under the cursor — so the direction phrase
        // a screen reader was about to speak was gone before it spoke
        // it. Invoke and Enter both route through ActivateRow, which
        // follows; arrowing is pure reading.
        if (line.IsConnection)
        {
            return;
        }
        // The echo is broken by the flag, not by a value compare: the
        // compare cannot tell "the model already agrees" from "another
        // pane set it to the same node" (contract A12).
        model.SelectNode(line.Id);
    }

    private void OnTreeKeyDown(object sender, KeyEventArgs e)
    {
        // The row that holds the keys, else the seated one (W7-7 PR 4,
        // codex round 7; FocusedRowCensus).
        if (e.Key != Key.Enter
            || SelectorFocus.FocusedOrSelectedItem(_tree) is not CanvasOutlineRowViewModel line)
        {
            return;
        }
        // Plan 47 CB-46 (#2222): the grid's rule, for the outline. An Enter held down is one
        // press, so one held from whatever opened this canvas opens no card's text. One in doubt
        // acts a moment later, on the canvas its row is from or not at all.
        CanvasDocumentViewModel? model = Model;
        HeldKey.Press(e, _tree, () =>
        {
            if (ReferenceEquals(model, Model))
            {
                ActivateRow(line);
            }
        });
    }

    /// <summary>A double-click activates the row it HIT, never the seated
    /// one: a double-click on the tree's empty area lands its first press on
    /// a row (codex PR 4's final check).</summary>
    private void OnTreeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectorFocus.ClickedItem(_tree, e.OriginalSource) is CanvasOutlineRowViewModel line)
        {
            ActivateRow(line);
        }
    }

    private void ActivateRow(CanvasOutlineRowViewModel line)
    {
        if (Model is not { } model)
        {
            return;
        }
        if (line.Neighbor is { } neighbor)
        {
            model.FollowConnection(neighbor);
            return;
        }
        if (line.Row is not { } row)
        {
            return;
        }
        switch (model.Activate(row))
        {
            case CanvasActivation.ExpandGroup:
                line.IsExpanded = !line.IsExpanded;
                break;
            case CanvasActivation.EditorRequested:
                // The workspace opens the sheet; the modal machinery
                // owns focus (TE-11b).
                break;
            default:
                break;
        }
    }

    /// <summary>§E TE-8, widened by §G2 TG2-7 (G2-12): the row's menu
    /// from the plan over the row's TARGET — a node with its kind and
    /// group membership, or a connection captured with its source —
    /// headers, enabled flags and reasons verbatim; every verb runs
    /// through the one dispatch table.</summary>
    internal System.Windows.Controls.ContextMenu? BuildContextMenu(
        CanvasOutlineRowViewModel rowModel)
    {
        ArgumentNullException.ThrowIfNull(rowModel);
        if (Model is not { } model || TargetOf(rowModel) is not { } target)
        {
            return null;
        }
        object? owner = DataContext;
        return BuildMenuFromPlan(target, verb =>
            CanvasContextDispatch.Execute(model, target, verb, owner, rowModel.RaiseActivate));
    }

    /// <summary>The row's plan target: a node row carries its kind and
    /// whether it sits in a group; a connection row carries its source
    /// and the captured neighbor.</summary>
    internal static CanvasContextTarget? TargetOf(CanvasOutlineRowViewModel rowModel)
    {
        ArgumentNullException.ThrowIfNull(rowModel);
        if (rowModel.Neighbor is { } neighbor && rowModel.SourceNodeId is { } source)
        {
            return new CanvasContextTarget.Connection(source, neighbor);
        }
        if (rowModel.Row is { } row)
        {
            return new CanvasContextTarget.Node(row.NodeId, row.Kind, row.GroupPath.Length > 0);
        }
        return null;
    }

    /// <summary>The ONE plan-to-menu mapping, over the OUTLINE's
    /// projection — the opening handler and the census fact share it, so
    /// the built rows cannot drift from the plan (IE-31, G2-12; the
    /// mapping itself is <see cref="CanvasContextMenuBuilder"/>, which
    /// the board shares too).</summary>
    internal static System.Windows.Controls.ContextMenu BuildMenuFromPlan(
        CanvasContextTarget target, Action<CanvasContextVerb> execute) =>
        CanvasContextMenuBuilder.Build(CanvasContextSurface.Outline, target, execute);

    /// <summary>
    /// WPF's request for a row's menu — the Applications key, Shift+F10,
    /// a right-click (R-12, #1256).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The row's menu is PERSISTENT (<see cref="CanvasOutlineItem"/>) and
    /// is refilled here from the plan, never replaced: WPF opens the menu
    /// that exists when the request arrives, so assigning one here — which
    /// is what this handler did — was too late for the request that asked,
    /// and it climbed to the workspace tab's menu instead (F13). The grid's
    /// mutate-never-replace rule (<c>AccessibleDataGrid</c>), one surface
    /// over.
    /// </para>
    /// <para>
    /// The row is read from the request's SOURCE, which is the row the
    /// request is about in both of its forms: a keyboard request (−1, −1)
    /// is raised on the FOCUSED element, the focused row's container; a
    /// pointer request on the element under the pointer, inside the hit
    /// row. Either way it is the row whose menu WPF will open — the
    /// innermost element on the route carrying one, which every row now
    /// is — so the menu refilled here is the menu that opens, never a
    /// neighbour's.
    /// </para>
    /// <para>
    /// A request that resolves to no row — the tree's own chrome, an empty
    /// tree — or to a row the plan gives nothing is answered HERE with no
    /// menu, so it never climbs to the tab's (R-12; the grid's rule for a
    /// pointer request over no row). A KEYBOARD request on a tree with no
    /// rows at all is a keypress that does nothing, so it also says so
    /// (contract 34 C3, #1283) — the sentence the tree's arrows speak for
    /// the same empty tree, through the navigator.
    /// </para>
    /// </remarks>
    private void OnRowContextMenuOpening(
        object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        if (e.OriginalSource is not System.Windows.DependencyObject source
            || ItemFromSource(source) is not
            {
                DataContext: CanvasOutlineRowViewModel rowModel,
                ContextMenu: { } persistent,
            }
            || BuildContextMenu(rowModel) is not { } built
            || !CanvasContextMenuBuilder.Refill(persistent, built))
        {
            bool keyboardRequest = e.CursorLeft < 0 && e.CursorTop < 0;
            if (keyboardRequest && _roots.Count == 0)
            {
                Model?.Navigator.AnswerAMenuRequestWithNoRows();
            }
            e.Handled = true;
        }
    }

    private static CanvasOutlineItem? ItemFromSource(
        System.Windows.DependencyObject source)
    {
        System.Windows.DependencyObject? walk = source;
        while (walk is not null and not CanvasOutlineItem)
        {
            walk = System.Windows.Media.VisualTreeHelper.GetParent(walk);
        }
        return walk as CanvasOutlineItem;
    }

    private static Style RowContainerStyle()
    {
        var style = new Style(typeof(TreeViewItem));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(8, 2, 8, 2)));
        style.Setters.Add(new Setter(FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(
            TreeViewItem.IsExpandedProperty,
            new Binding(nameof(CanvasOutlineRowViewModel.IsExpanded))
            {
                Mode = BindingMode.TwoWay,
            }));
        style.Setters.Add(new Setter(
            TreeViewItem.IsSelectedProperty,
            new Binding(nameof(CanvasOutlineRowViewModel.IsSelected))
            {
                Mode = BindingMode.TwoWay,
            }));
        style.Setters.Add(new Setter(
            AutomationProperties.NameProperty,
            SiblingNames.ContainerNameBinding()));
        style.Setters.Add(new Setter(
            AutomationProperties.ItemStatusProperty,
            new Binding(nameof(CanvasOutlineRowViewModel.Status))));
        style.Setters.Add(new Setter(
            AutomationProperties.HelpTextProperty,
            new Binding(nameof(CanvasOutlineRowViewModel.Hint))));
        return style;
    }

    private static HierarchicalDataTemplate RowTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(
            TextBlock.TextProperty,
            new Binding(nameof(CanvasOutlineRowViewModel.Display)));
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var template = new HierarchicalDataTemplate(typeof(CanvasOutlineRowViewModel))
        {
            ItemsSource = new Binding(nameof(CanvasOutlineRowViewModel.Children)),
            VisualTree = text,
        };
        template.Seal();
        return template;
    }
}
