// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Grids;

/// <summary>
/// The W4-1 accessible grid substrate: one wrapped WPF DataGrid playing
/// the mac <c>AccessibleDataGrid</c> v2 role (05 §8.7 verbatim) that
/// every W4+ feature grid consumes — Bases, tasks, citations,
/// properties, graph and canvas tables.
///
/// Contract highlights, each pinned by tests:
/// - Announcements are CANONICAL events (#969 grid family): sort posts
///   <c>GridSorted</c>, vertical row moves post <c>GridRowMoved</c>
///   (core renders the audio-description/focused-cell dedup), all other
///   cell moves post <c>GridCellMoved</c>. The substrate never composes
///   announcement strings — text and priority come from core, exactly
///   as the mac twin now does.
/// - The summary line is a SEPARATELY-FOCUSABLE region below the grid
///   (the mac `isSummaryElement` contract).
/// - Sort is keyboard-first: Ctrl+Alt+S toggles the current column's
///   sort (header click parity comes free from DataGrid, but the
///   §8.7 matrix forbids header-click-only sorting).
/// - Export commands surface core-composed text (`base_export`
///   precedent): the substrate raises the command with the injected
///   producer's text; DELIVERY wording belongs to the consuming
///   surface's own announcement family, never to the substrate.
/// - Virtualization stays AT-safe: row virtualization ON in STANDARD
///   mode (the default Recycling mode is a documented UIA crash class,
///   dotnet/wpf #8528/#5428/#11519), column virtualization OFF,
///   deferred scrolling ON. Pinned in code so a template swap cannot
///   silently regress it.
/// </summary>
internal sealed class AccessibleDataGrid : UserControl
{
    private readonly DataGrid _grid;
    private readonly TextBlock _summary;
    private readonly ContextMenu _persistentMenu = new();
    private readonly ObservableCollection<object> _items = new();
    private IReadOnlyList<AccessibleGridColumn> _columns = Array.Empty<AccessibleGridColumn>();
    // The binds this grid has had: a landing that waits for its cell is made
    // only in the bind it was asked in (SeatCellLater).
    private int _binds;
    private IReadOnlyList<AccessibleGridRowAction> _rowActions =
        Array.Empty<AccessibleGridRowAction>();
    private Func<object, string?>? _rowAudioDescription;
    private Func<ExportFormat, string>? _exportProducer;
    private Action<object>? _rowActivated;
    private AccessibleGridColumn? _rowHeaderColumn;
    private object? _lastAnnouncedRow;
    private (int ColumnIndex, bool Ascending)? _activeSort;
    // W6-2 PR A (contracts A-6, A-9; AD-2): the row-name, item-status and
    // modified-activation seams — generic, the graph their first user.
    private Func<object, string?>? _rowAutomationName;
    // W7-7 PR 3 (R-4; codex PR 3 round 6, OD-9): each row's stable key, the
    // caller's — what tells it apart where its identity collides, and what a
    // nameless row reads; never its position, which a sort changes.
    private Func<object, string>? _rowKey;
    // …and what the reader hears of that key where identities collide, when
    // the key itself is no speech (a graph node's stable key); by default
    // the key (codex PR 3 round 7).
    private Func<object, string?>? _rowDistinguisher;
    // …and each bound row's name, fixed at Bind (codex PR 3 round 2).
    private Dictionary<object, string> _rowNames = new(ReferenceEqualityComparer.Instance);
    private Func<object, string?>? _rowItemStatus;
    private Action<object>? _rowActivatedModified;
    private string _typeAheadBuffer = string.Empty;
    private DateTime _typeAheadLast = DateTime.MinValue;

    /// <summary>Injectable announce seam (the mac hook's twin). The
    /// default posts through the canonical dispatcher — the window's one,
    /// found when the grid announces (OD-7: one launch phase and one
    /// provider per window, never a dispatcher of the grid's own); tests
    /// and specialized surfaces (graph/canvas funnels) swap it.</summary>
    public Action<A11yEvent> Announce { get; set; }

    /// <summary>Raised when an export command produced text — the
    /// consuming surface owns delivery (clipboard, save dialog) and its
    /// own announcement family.</summary>
    public event Action<ExportFormat, string>? ExportProduced;

    public static readonly RoutedCommand ExportCsvCommand = new(
        nameof(ExportCsvCommand), typeof(AccessibleDataGrid));

    public static readonly RoutedCommand ExportMarkdownCommand = new(
        nameof(ExportMarkdownCommand), typeof(AccessibleDataGrid));

    public static readonly RoutedCommand ToggleSortCommand = new(
        nameof(ToggleSortCommand),
        typeof(AccessibleDataGrid),
        new InputGestureCollection
        {
            new KeyGesture(Key.S, ModifierKeys.Control | ModifierKeys.Alt),
        });

    public static readonly RoutedCommand FilterCommand = new(
        nameof(FilterCommand),
        typeof(AccessibleDataGrid),
        new InputGestureCollection
        {
            new KeyGesture(Key.F, ModifierKeys.Control),
        });

    /// <summary>The §8.7 keyboard filter hook: Ctrl+F, grid-scoped.
    /// The substrate owns no filter UI or predicate — the consuming
    /// surface does (W4-6's transient quick filter is the intended
    /// consumer). With no subscriber the gesture continues routing,
    /// so the app-level find is never shadowed by a grid that cannot
    /// filter.</summary>
    public event Action? FilterRequested;

    public AccessibleDataGrid()
    {
        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.Cell,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            // AT-safe virtualization (see class doc): Standard, rows
            // only, deferred scrolling.
            EnableRowVirtualization = true,
            EnableColumnVirtualization = false,
            ItemsSource = _items,
        };
        VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Standard);
        ScrollViewer.SetIsDeferredScrollingEnabled(_grid, true);
        _grid.SetResourceReference(ForegroundProperty, "Slate.TextBrush");
        _grid.SetResourceReference(BackgroundProperty, "Slate.SurfaceBrush");
        // #1767: the selected cell draws the theme's selected state.
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "Slate.GridCellStyle");
        // #1769: the row header is the row's identity for a screen reader, and
        // the first column already shows it, so it draws nothing. The width
        // keeps its rectangle: an on-screen element needs one.
        _grid.SetResourceReference(DataGrid.RowHeaderStyleProperty, "Slate.GridRowHeaderStyle");
        _grid.RowHeaderWidth = 2;
        _grid.CurrentCellChanged += OnCurrentCellChanged;
        _grid.CellEditEnding += OnCellEditEnding;
        _grid.Sorting += OnHeaderSorting;
        _grid.PreviewTextInput += OnTypeAhead;
        _grid.PreviewKeyDown += OnActivationKey;
        _grid.PreviewKeyUp += (_, e) => HeldKey.Saw(e);
        _grid.KeyDown += OnBareGridArrow;
        _grid.MouseDoubleClick += OnActivationDoubleClick;
        _grid.ContextMenuOpening += OnContextMenuOpening;
        _grid.LoadingRow += OnLoadingRow;
        _grid.UnloadingRow += OnUnloadingRow;
        // Plan 47 CB-46 (#2177): a view that leaves the window's tree with a cell edit open (a
        // split, a split collapsing, a vault's close) ends the edit as a cancel, and a grid that
        // comes back is read-only again.
        Unloaded += (_, _) => EndTheEditTheTreeTookAway();
        Loaded += (_, _) => RestoreAfterTheTreeTookTheEdit();
        // W7-7 PR 4 (#1247, R-5; codex round 5): a publication under the
        // keys — rows filling the empty grid that is its own stop, or a Bind
        // that destroyed the reader's cell and left the keys on the bare grid
        // or nowhere — re-seats them like a restore: through the consuming
        // projection's own landing where it has one (the graph's table keeps
        // a hidden shared key, A-7), else on the current cell, else the
        // first, silently (FocusCurrentOrFirstCell).
        SelectorFocus.KeepKeysThroughPublications(this, [_grid], [], () => SelectorFocus.LandOnStop(_grid));
        _grid.ItemContainerGenerator.StatusChanged += (_, _) =>
        {
            // The subscriber check comes BEFORE the post, not inside the
            // posted callback. Every grid in the shell runs this handler,
            // and most have no subscriber (Bases, the reading table) —
            // checking inside meant each of them enqueued a
            // Background-priority no-op per completed generation cycle,
            // on the dispatcher every surface shares. The `?.` inside
            // stays for the unsubscribe-after-post window.
            if (ContainersRealized is null
                || _grid.ItemContainerGenerator.Status
                    != System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
            {
                return;
            }
            _ = Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                () => ContainersRealized?.Invoke());
        };
        // The menu EXISTS from construction (see OnContextMenuOpening:
        // first-request opening requires it); its items are rebuilt
        // per opening from the current row.
        _grid.ContextMenu = _persistentMenu;
        AutomationProperties.SetAutomationId(_grid, "AccessibleDataGrid");
        // TabIndex 0 puts the grid before the summary (TabIndex 1) only where
        // the grid is a group of its own: DataGrid's ControlTabNavigation is
        // Once, so Control+Tab navigation, and a MoveFocus(First) made while
        // Control is held, land on a cell (adversarial round 1). The grid is
        // no stop for plain Tab (DataGrid's IsTabStop is false and its
        // TabNavigation is Continue), so its cells take their places among the
        // stops of the group around it, and the summary's TabIndex 1 puts it
        // before every stop of that group that keeps the default index, the
        // cells included: plain Tab, and a MoveFocus(First) made without
        // Control, reach the summary first (plan 47 CB-35b, #2070).
        _grid.TabIndex = 0;

        _summary = new TextBlock
        {
            Focusable = true,
            Margin = new Thickness(8, 4, 8, 4),
            TextWrapping = TextWrapping.Wrap,
        };
        KeyboardNavigation.SetTabIndex(_summary, 1);
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "Slate.SecondaryTextBrush");
        AutomationProperties.SetAutomationId(_summary, "AccessibleDataGridSummary");

        var layout = new DockPanel();
        DockPanel.SetDock(_summary, Dock.Bottom);
        layout.Children.Add(_summary);
        layout.Children.Add(_grid);
        Content = layout;

        Announce = @event => AccessibilityNotificationDispatcher.For(this)?.Post(@event);

        CommandBindings.Add(new CommandBinding(
            ToggleSortCommand, (_, _) => ToggleSortOnCurrentColumn()));
        CommandBindings.Add(new CommandBinding(
            ExportCsvCommand,
            (_, _) => ProduceExport(ExportFormat.Csv),
            (_, e) => e.CanExecute = _exportProducer is not null));
        CommandBindings.Add(new CommandBinding(
            ExportMarkdownCommand,
            (_, _) => ProduceExport(ExportFormat.Markdown),
            (_, e) => e.CanExecute = _exportProducer is not null));
        CommandBindings.Add(new CommandBinding(
            FilterCommand,
            (_, _) => FilterRequested?.Invoke(),
            (_, e) =>
            {
                e.CanExecute = FilterRequested is not null;
                e.ContinueRouting = FilterRequested is null;
            }));
    }

    /// <summary>The wrapped grid, for tests and conformance probes.</summary>
    internal DataGrid Grid => _grid;

    /// <summary>Realized rows carry the row-header column's value as
    /// their native DataGrid row header — the UIA Table pattern's row
    /// identity. LoadingRow covers virtualization: it fires per
    /// realization, so headers exist exactly where rows do.</summary>
    private void OnLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (_rowHeaderColumn is { } primary)
        {
            // #2050: a header object, so the row header's peer keeps the
            // value's underscores in its name (GridHeaderText).
            e.Row.Header = new GridHeaderText(primary.Cell(e.Row.Item));
        }
        // W6-2 PR A (contract A-6): the UIA row Name and ItemStatus are
        // the consuming surface's delegates, applied per REALIZED row —
        // Standard virtualization creates and discards containers, never
        // reuses them, so every container carries its own row's values.
        if (_rowAutomationName is not null)
        {
            AutomationProperties.SetName(e.Row, RowName(e.Row.Item));
        }
        if (_rowItemStatus is { } status)
        {
            AutomationProperties.SetItemStatus(e.Row, status(e.Row.Item) ?? string.Empty);
        }
    }

    /// <summary>A realized row's name, fixed for it at Bind. Every row the
    /// grid holds came through Bind — ApplySort only reorders them — so its
    /// name exists; the view position is never consulted.</summary>
    private string RowName(object item) =>
        _rowNames.TryGetValue(item, out string? name) ? name : BaseRowName(item);

    /// <summary>A bound row's FINAL name, as its UIA Name reads it — for a
    /// surface whose row move must speak the same text (the graph, contract
    /// 35 A-6; codex PR 3 round 8): the composed name, never the row copy
    /// the sibling rule has not yet told apart.</summary>
    internal string ComposedRowName(object row) => RowName(row);

    /// <summary>
    /// W7-7 PR 3 (#1246, contract R-4 as amended after codex PR 0 rounds 5
    /// and 6, codex PR 3 rounds 2 and 6, and owner decision OD-9): every
    /// bound row's name, never empty and never another row's, and never
    /// taken from the row's POSITION. Each caller hands Bind a stable,
    /// speakable key per row — a Base or dashboard row's file path (with its
    /// task's ordinal), a graph row's node, a citation's key, a reading
    /// table's source row. A blank identity is no name —
    /// DataGridItemAutomationPeer then falls back to the item's
    /// <c>ToString()</c>, and a reading-table row whose first cell is blank
    /// read "System.String[]" — so it takes the first non-empty cell, else
    /// the key ("Row 3"). Rows whose identities read alike (one file name in
    /// two folders, two entries with one title and year, two table rows with
    /// one first cell) add their keys under the one sibling rule: "same.md,
    /// A/same.md", "note.md, row 3" — and the names are checked again after
    /// the keys. The rule runs over the rows in KEY order, so even its last
    /// resort, a place, is the row's place among the keys: an external sort,
    /// which republishes the rows in a new order as new objects (Base,
    /// Graph), a sort in the grid, re-realization and a re-bind all leave
    /// every row its name (codex PR 3 round 6: display order swapped
    /// A/same.md's and B/same.md's "row 1" and "row 2"). The key is the
    /// row's IDENTITY, never a label that can change: a graph row's key is
    /// its node's stable key, and it READS as its path or label (codex PR 3
    /// round 7: ordered by a ghost's label, which core recomputes, two ghosts
    /// swapped their places when one was relabelled).
    /// </summary>
    private Dictionary<object, string> NameRows(IReadOnlyList<object> rows)
    {
        object[] byKey =
        [
            .. rows.Distinct(ReferenceEqualityComparer.Instance)
                .OrderBy(KeyOf, StringComparer.Ordinal),
        ];
        string[] names = SiblingNames.Compose(
            [.. byKey.Select(row => (string?)BaseRowName(row))],
            [.. byKey.Select(DistinguisherOf)],
            "row");
        var named = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        for (int index = 0; index < byKey.Length; index++)
        {
            named[byKey[index]] = names[index];
        }
        return named;
    }

    /// <summary>A row's key, as its caller gave it.</summary>
    private string KeyOf(object row) => _rowKey?.Invoke(row) ?? string.Empty;

    /// <summary>What a row reads where its identity collides: its caller's
    /// distinguisher, else its key.</summary>
    private string? DistinguisherOf(object row) => _rowDistinguisher is { } distinguisher
        ? distinguisher(row)
        : KeyOf(row);

    private string BaseRowName(object item)
    {
        if (_rowAutomationName?.Invoke(item) is { } identity
            && !SpeechKey.IsSilent(identity))
        {
            return identity;
        }
        foreach (AccessibleGridColumn column in _columns)
        {
            string text = column.Cell(item);
            if (!SpeechKey.IsSilent(text))
            {
                return text;
            }
        }
        // Nothing to say but the key's speech: "row 3" reads "Row 3".
        string key = DistinguisherOf(item) ?? string.Empty;
        return key.Length == 0 ? "Row" : char.ToUpperInvariant(key[0]) + key[1..];
    }

    /// <summary>The unloading half of the row seams: a container that
    /// leaves the viewport drops the name and status it carried, so a
    /// stale value cannot outlive its row.</summary>
    private void OnUnloadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (_rowAutomationName is not null)
        {
            e.Row.ClearValue(AutomationProperties.NameProperty);
        }
        if (_rowItemStatus is not null)
        {
            e.Row.ClearValue(AutomationProperties.ItemStatusProperty);
        }
    }

    /// <summary>Codex PR 3 round 2: every realized row drops the name and
    /// status the bound delegates gave it — run while those delegates are
    /// still bound, before anything replaces them, so no row a client's
    /// peer still holds keeps a name its grid no longer gives.</summary>
    private void ClearRealizedRowSeams()
    {
        foreach (object item in _items)
        {
            if (_grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row)
            {
                row.ClearValue(AutomationProperties.NameProperty);
                row.ClearValue(AutomationProperties.ItemStatusProperty);
            }
        }
    }

    /// <summary>Plan 47 CB-46 (#2190): every realized cell of this grid
    /// takes its column's hint again, in place: no rebind, no new element,
    /// so the current cell, the selection and the keys stay. A cell realized
    /// later takes the hint of its moment when it is made.</summary>
    internal void RefreshCellHints()
    {
        foreach (object item in _items)
        {
            if (_grid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row)
            {
                continue;
            }
            foreach (AccessibleGridTextColumn column in _grid.Columns.OfType<AccessibleGridTextColumn>())
            {
                if (column.GetCellContent(row)?.Parent is DataGridCell cell)
                {
                    column.ApplyHint(cell, item);
                }
            }
        }
    }

    /// <summary>
    /// The group-heading grammar, rendered CORE-side (#969 GridGroup)
    /// — the mac twin labels its group rows with the same render, so
    /// the two hosts can never drift. Grouped PRESENTATION arrives
    /// with its owning surface (W4-6's Bases grid consumes
    /// `BasesResultSet.groups`); the substrate owns the canonical
    /// heading text every grouped consumer must use.
    /// </summary>
    public static string ComposeGroupHeading(
        string label, uint rowCount, string? summary) =>
        SlateUniffiMethods.A11yRender(
            new A11yEvent.GridGroup(label, rowCount, summary)).Text;

    /// <summary>
    /// Put keyboard focus on the FIRST CELL — the §8.7 entry point.
    /// Window openers call this on load so entry announces headers +
    /// cell, never the summary that precedes the grid in the tree
    /// (adversarial round 1).
    /// </summary>
    public bool FocusFirstCell()
    {
        if (_items.Count == 0 || _grid.Columns.Count == 0)
        {
            return _grid.Focus();
        }
        return FocusCellElement(_items[0], _grid.Columns[0]) == LandingSeat.Seated;
    }

    /// <summary>
    /// W7-7 PR 4 (#1247, R-5; codex rounds 4-5): a landing on the GRID — a
    /// restore token captured while it held the keys itself, which is an
    /// empty grid's own stop, or a publication under the keys — puts them
    /// on a cell: the current one, else the first. An empty grid is still
    /// its own stop (<see cref="FocusFirstCell"/>). Reached through
    /// <see cref="SelectorFocus.LandOnStop"/>, the shell's one landing for
    /// element-typed targets, and the substrate's publication keeper.
    /// </summary>
    /// <remarks>
    /// SILENT, the immediate seat and the deferred one alike: seating
    /// currency posts <c>GridRowMoved</c>/<c>GridCellMoved</c>, and on a
    /// re-seat — a dismissal's restore, the Canvas and Graph Where-am-I
    /// close, a publication's re-land — the focus change supplies the
    /// speech, so a line on top of it is the t0 §1.5 doubling (contract 34
    /// C6's seat rule; codex round 5). A reader's own arrow keeps
    /// announcing.
    /// </remarks>
    /// <returns>Whether the grid (empty) or a realized cell took the keys
    /// now; an unrealized cell is seated later, as
    /// <see cref="FocusCellElement"/> does.</returns>
    internal bool FocusCurrentOrFirstCell()
    {
        if (_items.Count == 0 || _grid.Columns.Count == 0)
        {
            return FocusFirstCell();
        }
        (object item, DataGridColumn column) = CurrentOrFirstCell();
        return FocusCellElement(item, column, silent: true) == LandingSeat.Seated;
    }

    /// <summary>
    /// W7-7 PR 3 x PR 4 (codex on #1302's merge with PR 4): the same landing
    /// on <paramref name="row"/>'s cell, for a surface whose landing row is
    /// its own rule (the graph table's Term F4): the current column while it
    /// is still bound, else the first — SILENT, seated now or once realized,
    /// exactly as <see cref="FocusCurrentOrFirstCell"/>, which a row the grid
    /// does not hold falls back to. Plan 47 CB-35b (#2070), F-1: with
    /// <paramref name="inTheReadersColumn"/> the cell is in the reader's column
    /// (<see cref="ReadersColumn"/>), which outlives WPF's drop of the current
    /// cell as the keys leave the grid (#2158); the fallback is unchanged.
    /// </summary>
    /// <returns>Whether a realized cell, or the empty grid, took the keys
    /// now.</returns>
    internal bool FocusRowCell(object row, bool inTheReadersColumn = false)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_grid.Columns.Count == 0 || !_items.Contains(row))
        {
            return FocusCurrentOrFirstCell();
        }
        DataGridColumn column = inTheReadersColumn ? ReadersColumn() : CurrentOrFirstCell().Column;
        return FocusCellElement(row, column, silent: true) == LandingSeat.Seated;
    }

    /// <summary>
    /// Plan 47 CB-35b (#2070), the lead's (c''): whether <paramref name="cell"/>
    /// is the cell a landing on <paramref name="row"/> goes to
    /// (<see cref="SeatRowCell"/>): that row's cell in the reader's column
    /// (<see cref="ReadersColumn"/>).
    /// </summary>
    internal bool IsRowLandingCell(DataGridCell cell, object row)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return _grid.Columns.Count > 0
            && ReferenceEquals(cell.DataContext, row)
            && ReferenceEquals(cell.Column, ReadersColumn());
    }

    /// <summary>
    /// Plan 47 CB-35b (#2070), the lead's (c''): <see cref="FocusRowCell"/>'s
    /// seat on <paramref name="row"/>'s cell, in the reader's column
    /// (<see cref="ReadersColumn"/>), as the tri-state, silent, with no
    /// deferred seat. It is for a caller that runs while WPF is moving the keys
    /// somewhere else: a deferred seat keyed on where the keys are now would be
    /// retired by that move, so the caller arms its own once they have landed
    /// (<see cref="SeatRowCellLater"/>). A row the grid does not hold, or a
    /// grid with no columns, is refused, and nothing moves.
    /// </summary>
    internal LandingSeat SeatRowCell(object row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _grid.Columns.Count == 0 || !_items.Contains(row)
            ? LandingSeat.Refused
            : FocusCellElement(row, ReadersColumn(), silent: true, seatLater: false);
    }

    /// <summary>
    /// Plan 47 CB-35b (#2070), the lead's (c''), the NotYet arm: seat
    /// <paramref name="row"/>'s cell once that cell can take the keys, silently,
    /// and only while the keys stay where they are now
    /// (<see cref="SelectorFocus.SeatLater"/>), so any later landing retires it.
    /// The cell is in <paramref name="column"/>, the reader's column as the
    /// caller heard the landing, or with none in the reader's column as it is
    /// now (<see cref="ReadersColumn"/>).
    /// </summary>
    internal void SeatRowCellLater(object row, DataGridColumn? column = null)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_grid.Columns.Count == 0)
        {
            return;
        }

        SeatCellLater(row, column ?? ReadersColumn(), silent: true);
    }

    /// <summary>Plan 47 CB-35b (#2070), the lead's fix (C) for R3-1: the host's
    /// record of the reader's column in the document this grid shows, by its
    /// header and its index, read when it is needed. The host keeps one record per
    /// document (<c>BaseDocumentViewModel.ReadersColumn</c>) and hands the grid the
    /// read and the write (<see cref="KeepTheReadersColumn"/>). A grid whose host
    /// keeps none has neither.</summary>
    private Func<(string Header, int Index)?>? _readersColumnRecord;

    /// <summary>The host's write of that record
    /// (<see cref="RecordTheReadersColumn"/>).</summary>
    private Action<(string Header, int Index)>? _recordTheReadersColumn;

    /// <summary>Plan 47 CB-35b (#2070), the lead's fix (C) for R3-1: the host's
    /// record of the reader's column, which <paramref name="read"/> reads and
    /// <paramref name="write"/> writes, each for the document the grid shows when
    /// it runs. The grid writes it each time its current cell moves to one of its
    /// columns (<see cref="RecordTheReadersColumn"/>) and reads it for a landing on
    /// a row (<see cref="ReadersColumn"/>) and for a new document's first bind
    /// (<see cref="Bind"/>'s <c>readerRow</c>).</summary>
    internal void KeepTheReadersColumn(Func<(string Header, int Index)?> read, Action<(string Header, int Index)> write)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        _readersColumnRecord = read;
        _recordTheReadersColumn = write;
    }

    /// <summary>Plan 47 CB-35b (#2070), fix (C) and the red team's R3-4: each move
    /// of the current cell to one of the grid's columns puts the reader in that
    /// column, so it goes to the host's record. WPF's drop of the current cell
    /// (#2158), whatever takes the keys away (a focus change, the window's
    /// deactivation, the focused cell's removal), moves it to no column and
    /// records nothing, so the record keeps the column the reader was in.</summary>
    private void RecordTheReadersColumn()
    {
        if (_recordTheReadersColumn is { } write
            && _grid.CurrentCell.Column is { Header: GridHeaderText { Text: var header } } column
            && _grid.Columns.IndexOf(column) is int index and >= 0)
        {
            write((header, index));
        }
    }

    /// <summary>The grid's column the host's record names, if any: the column at
    /// its index when that column has its header, else the first column with its
    /// header, as the sort's re-apply finds a column (<see cref="Bind"/>). None
    /// when no column has it, as when a view change removed it.</summary>
    private DataGridColumn? RecordedColumn()
    {
        if (_readersColumnRecord?.Invoke() is not { } recorded)
        {
            return null;
        }

        if (recorded.Index < _grid.Columns.Count && HasHeader(_grid.Columns[recorded.Index], recorded.Header))
        {
            return _grid.Columns[recorded.Index];
        }

        return _grid.Columns.FirstOrDefault(column => HasHeader(column, recorded.Header));
    }

    private static bool HasHeader(DataGridColumn column, string header) =>
        column.Header is GridHeaderText { Text: var text } && string.Equals(text, header, StringComparison.Ordinal);

    /// <summary>Plan 47 CB-35b (#2070): the reader's column. It is the column the
    /// host's record names, when one of the grid's columns has its header (fix (C)
    /// for R3-1); otherwise the current column while it is bound, else the first,
    /// as <see cref="CurrentOrFirstCell"/> takes it. Only for a grid with
    /// columns.</summary>
    internal DataGridColumn ReadersColumn() =>
        RecordedColumn()
        ?? (_grid.CurrentCell.Column is { } currentColumn && _grid.Columns.Contains(currentColumn)
            ? currentColumn
            : _grid.Columns[0]);

    /// <summary>The grid substrate that owns <paramref name="grid"/>, if
    /// any — every grid in the shell is one's.</summary>
    internal static AccessibleDataGrid? Owning(DataGrid grid)
    {
        for (DependencyObject? node = grid; node is not null; node = LogicalTreeHelper.GetParent(node))
        {
            if (node is AccessibleDataGrid owner && ReferenceEquals(owner._grid, grid))
            {
                return owner;
            }
        }
        return null;
    }

    /// <summary>The cell a landing on the grid goes to: the current one
    /// while its row and column are still bound, else the first.</summary>
    private (object Item, DataGridColumn Column) CurrentOrFirstCell() =>
        (
            _grid.CurrentCell.Item is { } current && _items.Contains(current) ? current : _items[0],
            _grid.CurrentCell.Column is { } currentColumn && _grid.Columns.Contains(currentColumn)
                ? currentColumn
                : _grid.Columns[0]);

    /// <summary>
    /// Put keyboard focus on the first cell of the row matching
    /// <paramref name="predicate"/>, if the bound set contains one.
    /// Returns false and moves nothing when it does not — the caller
    /// decides what to say about a miss.
    ///
    /// The bool reports whether the row was IN THE BOUND SET, not
    /// whether the OS granted keyboard focus. Those differ whenever
    /// the grid is not in a loaded window, and currency plus selection
    /// — which is what AT reports — is set either way; conflating them
    /// would make a successful jump indistinguishable from a missing
    /// key.
    ///
    /// W4-5 (#737) needed this for the Ctrl+J bibliography jump. It
    /// lives here rather than in the citations code because reaching
    /// into <see cref="Grid"/> to set currency by hand would be a
    /// second implementation of cell focus, which the grid-conformance
    /// contract forbids (W4-5 contract 8 / D-12).
    /// </summary>
    public bool FocusRow(Func<object, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (_grid.Columns.Count == 0)
        {
            return false;
        }
        foreach (object item in _items)
        {
            if (predicate(item))
            {
                _ = FocusCellElement(item, _grid.Columns[0]);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Seat the reader on the row matching <paramref name="predicate"/>
    /// WITHOUT announcing a move, and — unless
    /// <paramref name="moveFocus"/> says otherwise — without moving
    /// keyboard focus.
    ///
    /// This is the model→view direction for a surface whose selection
    /// lives OUTSIDE the grid. <see cref="FocusRow"/> is the other
    /// shape: a jump the USER asked for, which should speak. W6-1 PR B
    /// (#745) is the first consumer — the canvas's <c>CanvasSelection</c>
    /// is shared by every pane on the path, so a move made in another
    /// pane (or, from PR C, by the navigator) has to re-seat this grid,
    /// and re-seating it must not announce a move the reader did not
    /// make and must not take keyboard focus off whatever they were
    /// using. The mac substrate draws the same line: its
    /// <c>syncSelectionFromBinding</c> is silent while its own key
    /// handling announces.
    ///
    /// The RETURN depends on which job was asked for, and the split is
    /// deliberate. Without <paramref name="moveFocus"/> it reports
    /// whether the row was IN THE BOUND SET, like <see cref="FocusRow"/>
    /// — currency and selection, which is what AT reports, are set
    /// either way. WITH it, the caller is asking to put the reader on
    /// that row, so the answer is whether the REALIZED CELL took focus:
    /// a bound row whose container does not exist returns FALSE. A14's
    /// rule is that only a realized row counts as delivered, and a seam
    /// that answered "in the set" would let a grid-level fallback
    /// consume a focus request nothing ever satisfied (codex B round 1,
    /// B1 — the same defect A14 was rewritten over on the outline).
    ///
    /// Plan 47 CB-35b (#2070), R2-1 (b): with
    /// <paramref name="inTheReadersColumn"/> the column is
    /// <see cref="ReadersColumn"/>'s, which outlives WPF's drop of the current
    /// cell as the keys leave the grid (#2158); without it, the current column
    /// while it is bound, else the first, as before.
    /// </summary>
    internal bool SelectRow(Func<object, bool> predicate, bool moveFocus = false, bool inTheReadersColumn = false)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (_grid.Columns.Count == 0)
        {
            return false;
        }
        object? match = _items.FirstOrDefault(predicate);
        if (match is null)
        {
            return false;
        }
        // The reader's COLUMN survives: someone reading down the Color
        // column must not be dropped back to column 0 because another
        // pane moved the shared selection.
        DataGridColumn column = inTheReadersColumn
            ? ReadersColumn()
            : _grid.CurrentCell.Column is { } currentColumn && _grid.Columns.Contains(currentColumn)
                ? currentColumn
                : _grid.Columns[0];
        bool focusedTheRow = false;
        WithoutAnnouncing(() =>
        {
            // This row is where the reader now is, so a later move
            // WITHIN it is a cell move rather than a row move (the
            // ApplySort precedent, and the reason that field exists).
            _lastAnnouncedRow = match;
            if (moveFocus)
            {
                focusedTheRow = FocusCellElement(match, column) == LandingSeat.Seated;
                return;
            }
            _grid.CurrentCell = new DataGridCellInfo(match, column);
            _grid.SelectedCells.Clear();
            _grid.SelectedCells.Add(_grid.CurrentCell);
        });
        return !moveFocus || focusedTheRow;
    }

    /// <summary>
    /// W7-7 PR 8 (R-10): <see cref="SelectRow"/>'s focus-moving seat as the
    /// tri-state a terminal landing needs. NOT YET while the row cannot take
    /// focus yet — no columns, its container not generated or its cell not
    /// shown (<see cref="ContainersRealized"/> brings the caller back); SEATED
    /// when the row's cell took focus; REFUSED when the cell is shown and will
    /// not. OD-12 (codex round 6): NO ROW — null, and nothing touched — when no
    /// row matches, which is not "not yet": a caller with a fallback row (Term
    /// F4's first row) falls to it only then, never over a keyed row that is
    /// merely still being realized.
    /// </summary>
    internal LandingSeat? SeatRow(Func<object, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (_grid.Columns.Count == 0)
        {
            return LandingSeat.NotYet;
        }
        if (_items.FirstOrDefault(predicate) is not { } match)
        {
            return null;
        }
        DataGridColumn column = _grid.CurrentCell.Column is { } currentColumn
            && _grid.Columns.Contains(currentColumn)
                ? currentColumn
                : _grid.Columns[0];
        LandingSeat seat = LandingSeat.NotYet;
        WithoutAnnouncing(() =>
        {
            _lastAnnouncedRow = match;
            seat = FocusCellElement(match, column, seatLater: false);
        });
        return seat;
    }

    /// <summary>
    /// The row containers were (re)generated. W6-1 PR B (#745): a focus
    /// request for a row the panel had virtualized away cannot be
    /// delivered when it arrives, so the consuming surface retries here
    /// — the same shape the canvas outline already has on its tree's
    /// generator (contract A14.3, "realization is part of delivery").
    /// </summary>
    /// <remarks>
    /// Raised POSTED, not inline: this fires from inside the generator's
    /// own pass, and a delivery attempt lays out and may ask the panel to
    /// bring an index into view — re-entering generation and throwing
    /// "Cannot call StartAt when content generation is in progress". The
    /// outline's own subscriber records the same trap.
    /// </remarks>
    internal event Action? ContainersRealized;

    /// <summary>
    /// Put keyboard focus on the CELL ELEMENT for (item, column):
    /// scroll, realize the container synchronously (under a starved
    /// session the deferred generation leaves Focus() on the grid, and
    /// AT announces the grid instead of the cell), set currency, focus
    /// the realized DataGridCell. A cell whose container cannot exist yet
    /// is seated once it does, while the keys have not moved.
    /// </summary>
    /// <remarks>
    /// W7-7 PR 4 (#1247, R-5; spec review round 23): the unrealized case
    /// fell back to focusing the grid itself, and a populated grid is not
    /// a landing — DataGrid moves between cells only from a cell, so from
    /// the grid every arrow went to directional navigation and out of the
    /// region, a current cell or not (GridLandingTests measures it). The
    /// keys now stay where they were, the caller is told the truth, and
    /// the seat is the list landing's own: the newest request only, and
    /// only while the keys are exactly where they were.
    /// </remarks>
    /// <returns>
    /// The seat now (W7-7 PR 8's tri-state, R-10): SEATED when the realized
    /// cell took the keys; NOT YET while its container or cell cannot take
    /// them yet; REFUSED when the shown cell will not. Currency and selection
    /// are set either way, so the callers that only want the reader's
    /// position keep ignoring this; W6-1 PR B's focus delivery reads it,
    /// because A14's rule is that only a realized row counts as delivered
    /// and a fallback that says "seated" consumes a request nothing ever
    /// satisfied.
    /// </returns>
    /// <param name="silent">A re-seat's (<see cref="FocusCurrentOrFirstCell"/>):
    /// the seat, now or deferred, posts no movement line.</param>
    /// <param name="seatLater">Whether a cell that cannot take the keys yet is
    /// seated once it can, while the keys have not moved: false for a caller
    /// the realization edge brings back itself (<see cref="SeatRow"/>, whose
    /// terminal landings re-ask on <see cref="ContainersRealized"/>).</param>
    private LandingSeat FocusCellElement(object item, DataGridColumn column, bool silent = false, bool seatLater = true)
    {
        LandingSeat seat = SeatCell(item, column, silent);
        if (seat == LandingSeat.NotYet && seatLater)
        {
            SeatCellLater(item, column, silent);
        }

        return seat;
    }

    /// <summary>Seats a cell that cannot take the keys yet once it can, while
    /// the keys have not moved (<see cref="SelectorFocus.SeatLater"/>) and the
    /// grid has not been bound again. A bind sets the reader's place itself, and
    /// a landing from before it would move them back. The bind ends the wait,
    /// not the cell's absence: a bind of the same column set keeps the columns
    /// (<see cref="KeepColumns"/>), and rows that are records compare equal
    /// across binds.</summary>
    private void SeatCellLater(object item, DataGridColumn column, bool silent)
    {
        int bind = _binds;
        SelectorFocus.SeatLater(
            _grid,
            () => bind == _binds
                && _items.Contains(item)
                && _grid.Columns.Contains(column)
                && SeatCell(item, column, silent) == LandingSeat.Seated);
    }

    private LandingSeat SeatCell(object item, DataGridColumn column, bool silent)
    {
        if (!silent)
        {
            return TryFocusCell(item, column);
        }

        LandingSeat seat = LandingSeat.NotYet;
        WithoutAnnouncing(() => seat = TryFocusCell(item, column));
        return seat;
    }

    private LandingSeat TryFocusCell(object item, DataGridColumn column)
    {
        _grid.ScrollIntoView(item, column);
        if (_grid.IsLoaded)
        {
            _grid.UpdateLayout();
        }
        _grid.CurrentCell = new DataGridCellInfo(item, column);
        _grid.SelectedCells.Clear();
        _grid.SelectedCells.Add(_grid.CurrentCell);
        if (_grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row
            && column.GetCellContent(row)?.Parent is DataGridCell cell)
        {
            // A cell that is not shown yet (its grid only just realized) is
            // not a refusal: the layout that shows it brings the caller back.
            return cell.Focus() ? LandingSeat.Seated
                : cell.IsVisible ? LandingSeat.Refused
                : LandingSeat.NotYet;
        }

        // The row's container is not realized yet. The keys stay where they
        // were — a populated grid is no landing (R-5) — and the caller is told
        // the truth.
        return LandingSeat.NotYet;
    }

    /// <summary>
    /// W7-7 PR 4 (#1247, R-5; spec review round 23): an arrow pressed while
    /// the GRID itself holds the keys — an empty grid's own stop, or a grid
    /// WPF handed them to when their row went away — lands on a cell, the
    /// current one else the first, and an empty grid keeps it. DataGrid
    /// moves between cells only from a cell: from the grid, every arrow
    /// went to directional navigation and out of the region.
    /// </summary>
    private void OnBareGridArrow(object sender, KeyEventArgs e)
    {
        if (e.Handled
            || !ReferenceEquals(e.OriginalSource, _grid)
            || Keyboard.Modifiers != ModifierKeys.None
            || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down))
        {
            return;
        }

        e.Handled = true;
        if (_items.Count > 0 && _grid.Columns.Count > 0)
        {
            (object item, DataGridColumn column) = CurrentOrFirstCell();
            _ = FocusCellElement(item, column);
        }
    }

    /// <summary>
    /// The automation id of the inner grid; the summary region takes
    /// the same id with a "Summary" suffix. Defaults to
    /// <c>AccessibleDataGrid</c> / <c>AccessibleDataGridSummary</c>.
    ///
    /// Hosts must set this when a window shows MORE THAN ONE grid.
    /// W4-5 (#737) is the first — two bibliography segments plus the
    /// bulk-rename preview — and with a hardcoded id an AT user, or a
    /// FlaUI lookup, cannot tell the three apart. Fixing it in the
    /// substrate rather than working around it in the citations code
    /// is what D-12 requires.
    /// </summary>
    public string GridAutomationId
    {
        get => AutomationProperties.GetAutomationId(_grid);
        set
        {
            AutomationProperties.SetAutomationId(_grid, value);
            AutomationProperties.SetAutomationId(_summary, $"{value}Summary");
        }
    }

    /// <summary>The separately-focusable summary region.</summary>
    internal TextBlock SummaryRegion => _summary;

    internal (int ColumnIndex, bool Ascending)? ActiveSort => _activeSort;

    /// <summary>
    /// Bind a surface onto the substrate. Columns become read-only
    /// text columns whose cells carry the mac "Header: value" label
    /// contract; <paramref name="rowAudioDescription"/> is the core
    /// `audio_description` the row-move announcement consumes.
    /// <paramref name="rowAutomationName"/> is the row's IDENTITY (a file
    /// name, a title, a first cell — not the whole description), REQUIRED
    /// (W7-7 PR 3, #1246, R-4; each caller's identity pinned by
    /// ItemContainerNameCensus), because an unnamed DataGridRow reads its
    /// item's <c>ToString()</c>. <paramref name="rowKey"/> is the row's
    /// STABLE key, REQUIRED too (codex PR 3 round 6, OD-9): speakable, unique
    /// among the rows, and the same for the same row however the rows are
    /// ordered or republished — a file path, a node's stable key, a
    /// citation key, a source row. The rows are named in key order.
    /// <paramref name="rowDistinguisher"/> is what the reader hears of the
    /// key where identities collide, when the key is no speech (a graph
    /// node's stable key reads as its path or label); by default the key
    /// itself. Where an identity comes back blank the row takes its first
    /// non-empty cell, else its distinguisher; where rows share one, their
    /// distinguishers tell them apart (<see cref="NameRows"/>). A row's position never
    /// names it. A surface's teardown is <see cref="Clear"/>, never a bind of
    /// nothing. <paramref name="readerRow"/> (plan 47 CB-35b, #2070, the lead's
    /// D1) names the reader's row among <paramref name="rows"/> for this bind:
    /// the reader-position restore puts the reader's cell on the row it matches,
    /// in place of the row whose key the grid held, and on no row when it
    /// matches none. The restore's column is the index the current cell's
    /// column had among the columns before this bind, applied to the new
    /// columns; where the host keeps the reader's column
    /// (<see cref="KeepTheReadersColumn"/>) it is instead the column the new
    /// document's own record names, else the first. With no current column
    /// before the bind (the grid drops its current cell whenever the keys leave
    /// it, for any element outside it, #2158) the restore returns before it
    /// reads <paramref name="readerRow"/> and restores no row; a surface that
    /// keeps a row seats the grid's current cell on it itself afterwards
    /// (BaseSurfaceView's ReconcileGridSelection, in the reader's column,
    /// <see cref="ReadersColumn"/>). A surface that binds a different document
    /// passes it, so neither the row nor the column the grid held for the last
    /// document is carried into the next. Null restores by that key, as before.
    /// </summary>
    public void Bind(
        IReadOnlyList<AccessibleGridColumn> columns,
        IReadOnlyList<object> rows,
        string summary,
        string accessibilityLabel,
        Func<object, string?> rowAutomationName,
        Func<object, string> rowKey,
        Func<object, string?>? rowDistinguisher = null,
        Func<object, string?>? rowAudioDescription = null,
        IReadOnlyList<AccessibleGridRowAction>? rowActions = null,
        Func<ExportFormat, string>? exportProducer = null,
        Action<object>? rowActivated = null,
        Func<object, string?>? rowItemStatus = null,
        Action<object>? rowActivatedModified = null,
        Func<object, bool>? readerRow = null)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(rowAutomationName);
        ArgumentNullException.ThrowIfNull(rowKey);
        // The outgoing rows drop what the outgoing delegates gave them
        // before anything replaces those delegates.
        ClearRealizedRowSeams();
        // The reader's row, captured by the OUTGOING key before that
        // delegate is replaced (codex PR 3 round 8, OD-9; contract 35
        // A-7): the row's identity is its caller's stable key, never its
        // row-header text — a header is a label, and a label changes (a
        // graph ghost's, which core recomputes) or repeats (two same.md
        // notes an external sort swaps).
        string? previousRowKey = CurrentRowKey();
        _rowAutomationName = rowAutomationName;
        _rowKey = rowKey;
        _rowDistinguisher = rowDistinguisher;
        _rowItemStatus = rowItemStatus;
        _rowActivatedModified = rowActivatedModified;
        // The user's sort is a user decision, and a re-publish is not
        // the user changing their mind. Dropping it here meant that
        // typing one character into a consuming surface's filter box
        // silently reverted the ordering, cleared the header indicator,
        // and reordered rows under the reader with no announcement.
        //
        // Carried as the column's HEADER, resolved back to an index
        // below, and captured HERE because _columns is about to be
        // replaced. A bare index re-applies the sort to whatever column
        // now occupies that slot, which is the same column only as long
        // as every re-bind passes the same list — true of every
        // consumer today, false the moment one grid instance serves
        // more than one column set.
        // Externally-sorted grids (W4-6): the rows ALREADY arrive in
        // core's order, so capturing and re-applying a host sort here
        // would re-dispatch a core execute per publish. The surface
        // owns its sort state and re-asserts the indicator after Bind.
        (string Header, bool Ascending)? previousSort =
            ExternalSortHandler is null
            && _activeSort is { } active
            && active.ColumnIndex < _columns.Count
                ? (_columns[active.ColumnIndex].Header, active.Ascending)
                : null;
        _activeSort = null;
        _columns = columns;
        _rowAudioDescription = rowAudioDescription;
        _rowActions = rowActions ?? Array.Empty<AccessibleGridRowAction>();
        _exportProducer = exportProducer;
        _rowActivated = rowActivated;
        _lastAnnouncedRow = null;
        // The reader's position, captured BEFORE the repopulate
        // destroys every container. ApplySort already does this and
        // says why: "re-populating destroys the focused cell's
        // container, and without a restore keyboard focus falls to the
        // window". Bind destroys the same containers, and consuming
        // surfaces re-Bind on every publish — so a background save
        // while someone is arrowing through the grid moved them.
        //
        // Keyed on the row's stable KEY (captured above), not object
        // identity: every publish builds fresh row view models, so
        // identity is gone by definition. A key a caller repeats keeps
        // the previous ordinal as its tie-break, so the reader keeps the
        // OCCURRENCE they were on.
        int previousRowOrdinal = _items.IndexOf(_grid.CurrentCell.Item);
        int previousColumnIndex = _grid.CurrentCell.Column is { } previousColumn
            ? _grid.Columns.IndexOf(previousColumn)
            : -1;
        // #2087: a bind of the column set the grid shows keeps its columns
        // (KeepColumns), so a cell peer a client holds still finds its cell;
        // any other set is built afresh. Either way a landing that waited for a
        // cell of the last bind ends here (SeatCellLater).
        _binds++;
        if (!KeepColumns(columns))
        {
            _grid.Columns.Clear();
            for (int index = 0; index < columns.Count; index++)
            {
                AccessibleGridColumn column = columns[index];
                var gridColumn = new AccessibleGridTextColumn(column, index, this)
                {
                    // #2050: a header object, so the column header's peer keeps
                    // the header's underscores in its name (GridHeaderText).
                    Header = new GridHeaderText(column.Header),
                    CanUserSort = CanSort(column),
                    // The comparator sorts; a KVC-style member path never
                    // does (the mac prototype-key precedent).
                    SortMemberPath = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                };
                _grid.Columns.Add(gridColumn);
            }
        }

        // Plan 47 CB-35b (#2070), fix (C) and the lead's D1: a new document's
        // first bind carries nothing of the last document's reader position, its
        // column included. Where the host keeps the reader's column, the restore
        // is in the column the new document's own record names, else the first;
        // the index the last document's current column had is not used.
        int restoreColumnIndex = readerRow is not null
            && _readersColumnRecord is not null
            && previousColumnIndex >= 0
            && _grid.Columns.Count > 0
                ? _grid.Columns.IndexOf(RecordedColumn() ?? _grid.Columns[0])
                : previousColumnIndex;

        // Native row identity (§8.7 "headers on entry", adversarial
        // round 1): the row-header column — the core ColumnRole
        // Primary twin — feeds real DataGrid row headers, so the UIA
        // Table pattern associates every row with its identity and AT
        // entering any cell hears which row it is on.
        _rowHeaderColumn = columns.FirstOrDefault(column => column.IsRowHeader);
        _grid.HeadersVisibility = _rowHeaderColumn is null
            ? DataGridHeadersVisibility.Column
            : DataGridHeadersVisibility.All;

        // The names first: clearing and adding realizes rows, and each
        // realized row takes its name from the map.
        _rowNames = NameRows(rows);
        _items.Clear();
        foreach (object row in rows)
        {
            _items.Add(row);
        }

        _summary.Text = summary;
        AutomationProperties.SetName(_summary, $"Summary: {summary}");
        AutomationProperties.SetName(_grid, accessibilityLabel);

        WithoutAnnouncing(() => RestoreReaderPosition(
            previousRowKey, restoreColumnIndex, previousRowOrdinal, readerRow));

        // Re-apply silently: ApplySort posts a GridSorted announcement,
        // which is right when the USER sorts and wrong when a
        // background re-publish restores what they already chose. A
        // column that is gone, renamed, or no longer sortable drops the
        // sort rather than moving it somewhere the user did not choose.
        // Nor does it lay out (plan 47 CB-35b, ruling 5), unless the grid
        // holds the keys and the reader's cell is focused again: Bind cannot
        // know where its caller's operation ends (see ApplySort's layOut).
        if (previousSort is { } sort)
        {
            for (int index = 0; index < _columns.Count; index++)
            {
                if (_columns[index].Sort is not null
                    && string.Equals(
                        _columns[index].Header, sort.Header, StringComparison.Ordinal))
                {
                    WithoutAnnouncing(() => ApplySort(index, sort.Ascending, layOut: false));
                    break;
                }
            }
        }
    }

    /// <summary>#2087: whether a column built for <paramref name="column"/> sorts:
    /// by its comparator, or in core where the grid hands its sorts to the
    /// host.</summary>
    private bool CanSort(AccessibleGridColumn column) =>
        column.Sort is not null
        || (column.IsExternallySortable && ExternalSortHandler is not null);

    /// <summary>
    /// #2087: a bind of the column set the grid already shows keeps the grid's
    /// columns. A cell item peer a client holds (a screen reader's focused cell
    /// among them) is made for its row and its column, so with its column kept
    /// it finds its cell again once its row is shown, and reads "Header: value"
    /// and its place, not the row's record and a display index of -1. Every
    /// host builds its column models afresh for each bind, so the set is the
    /// same when each place has the same header, the same kind (the row header
    /// or not; a comparator, a sort in core, or neither) and sorts as this bind
    /// would have it sort. A kept column takes this bind's model, so the cells
    /// it generates are this bind's, and drops what a column this bind built
    /// would not have (<see cref="AccessibleGridTextColumn.Retake"/>); the
    /// columns go back to their own order, as a built set stands. A bind while
    /// an edit is open builds afresh, as every bind did before, so an open edit
    /// meets the bind it always met. So does a bind after the window's tree took
    /// an edit away and before the grid comes back
    /// (<see cref="EndTheEditTheTreeTookAway"/>): WPF's editing cell, rebuilt for
    /// no row, still stands on its column until then.
    /// </summary>
    /// <returns>Whether the columns were kept; false leaves them untouched for
    /// the build.</returns>
    private bool KeepColumns(IReadOnlyList<AccessibleGridColumn> columns)
    {
        if (_editing || _editTakenByTheTree || columns.Count == 0 || _grid.Columns.Count != columns.Count)
        {
            return false;
        }

        for (int index = 0; index < columns.Count; index++)
        {
            if (_grid.Columns[index] is not AccessibleGridTextColumn kept
                || !kept.Stands(columns[index], index, CanSort(columns[index])))
            {
                return false;
            }
        }

        for (int index = 0; index < columns.Count; index++)
        {
            ((AccessibleGridTextColumn)_grid.Columns[index]).Retake(columns[index]);
        }

        // A reader's drag changed the order; a built set stands in its own.
        // Setting each column to its place, in order, leaves the ones before it
        // where they are.
        for (int index = 0; index < columns.Count; index++)
        {
            if (_grid.Columns[index].DisplayIndex != index)
            {
                _grid.Columns[index].DisplayIndex = index;
            }
        }

        return true;
    }

    /// <summary>
    /// Codex PR 3 round 2: a surface's teardown — every row, column and
    /// delegate the grid holds goes, and the summary and grid name become
    /// <paramref name="summary"/> and <paramref name="accessibilityLabel"/>.
    /// The realized rows drop the names and statuses the delegates gave
    /// them FIRST, while those delegates are still bound; a bind of no rows
    /// swapped the delegates out before its rows unloaded, so each
    /// torn-down row kept its name for any peer a client still held.
    /// </summary>
    public void Clear(string summary = "", string accessibilityLabel = "")
    {
        ClearRealizedRowSeams();
        _items.Clear();
        _rowAutomationName = null;
        _rowItemStatus = null;
        _rowActivatedModified = null;
        _rowAudioDescription = null;
        _rowActions = Array.Empty<AccessibleGridRowAction>();
        _exportProducer = null;
        _rowActivated = null;
        _lastAnnouncedRow = null;
        _activeSort = null;
        _rowKey = null;
        _rowDistinguisher = null;
        _rowNames = new(ReferenceEqualityComparer.Instance);
        _columns = Array.Empty<AccessibleGridColumn>();
        _grid.Columns.Clear();
        _rowHeaderColumn = null;
        _grid.HeadersVisibility = DataGridHeadersVisibility.Column;
        _summary.Text = summary;
        AutomationProperties.SetName(_summary, $"Summary: {summary}");
        AutomationProperties.SetName(_grid, accessibilityLabel);
    }

    /// <summary>
    /// The current row's stable key, by the key delegate bound NOW — at
    /// Bind, before it is replaced — or null when no bound row is current.
    ///
    /// The `_items.Contains` guard runs exactly once, here: the key
    /// delegates cast to the surface's row type, so handing one anything
    /// else — most reachably `CollectionView.NewItemPlaceholder`, which is
    /// what `CurrentCell.Item` holds on an empty grid — throws out of Bind
    /// and the surface never renders at all. Guarding inside the restore
    /// loop, which already walks `_items`, made every re-publish O(n²):
    /// 8,000 rows took 708 ms on the UI thread against 33 ms before, and
    /// the bulk-rename preview has no row cap.
    /// </summary>
    private string? CurrentRowKey() =>
        _rowKey is { } rowKey
        && _grid.CurrentCell.Item is { } item
        && item != CollectionView.NewItemPlaceholder
        && _items.Contains(item)
            ? rowKey(item)
            : null;

    /// <summary>
    /// Put the reader back where they were — on the row whose incoming key
    /// is the key their row had — or clear obsolete currency.
    ///
    /// A row that is GONE after the republish is NOT substituted with a
    /// neighbour. Neither its old item nor its detached column may remain
    /// current: later selection and activation must use the new binding.
    ///
    /// Plan 47 CB-35b (#2070), the lead's D1: where the caller named the
    /// reader's row (<paramref name="readerRow"/>), that row is the match in
    /// place of the key's, and a name that matches no row restores none. Like
    /// the key, the name is read only when the grid had a current column
    /// before the bind and its index is one of the new columns'
    /// (<paramref name="columnIndex"/>); otherwise nothing is restored.
    /// </summary>
    private void RestoreReaderPosition(
        string? rowKey, int columnIndex, int previousOrdinal, Func<object, bool>? readerRow)
    {
        _grid.CurrentCell = new DataGridCellInfo();
        _grid.SelectedCells.Clear();
        if ((rowKey is null && readerRow is null)
            || columnIndex < 0
            || columnIndex >= _grid.Columns.Count)
        {
            return;
        }
        // Nearest match to where the reader WAS, not the first match:
        // with unique keys these are the same row, and with a key a
        // caller repeats this is the difference between staying put and
        // being moved to a namesake without an announcement. A
        // previousOrdinal of -1 (no prior currency) degrades to the
        // first match, which is the only sensible answer there.
        int best = -1;
        for (int index = 0; index < _items.Count; index++)
        {
            bool matches = readerRow is { } named
                ? named(_items[index])
                : string.Equals(KeyOf(_items[index]), rowKey, StringComparison.Ordinal);
            if (!matches)
            {
                continue;
            }
            if (best < 0
                || Math.Abs(index - previousOrdinal) < Math.Abs(best - previousOrdinal))
            {
                best = index;
            }
        }
        if (best < 0)
        {
            return;
        }
        _grid.CurrentCell = new DataGridCellInfo(_items[best], _grid.Columns[columnIndex]);
        _grid.SelectedCells.Clear();
        _grid.SelectedCells.Add(_grid.CurrentCell);
    }

    /// <summary>
    /// Run something that moves currency WITHOUT speaking.
    ///
    /// Currency changes announce, which is right when the user moved
    /// and wrong when a background re-publish restored what they had.
    /// Both non-user movers — the sort re-apply and the reader-position
    /// restore — go through here, so neither can be silenced without
    /// the other.
    /// </summary>
    private void WithoutAnnouncing(Action action)
    {
        Action<A11yEvent> announce = Announce;
        Announce = _ => { };
        try
        {
            action();
        }
        finally
        {
            Announce = announce;
        }
    }

    /// <summary>
    /// W4-6 (#738, contract C1/C6): core-executed sorting. When set,
    /// a sort request on an <see cref="AccessibleGridColumn.IsExternallySortable"/>
    /// column is DELEGATED — the handler dispatches the sort in core
    /// and the reordered rows arrive through a later <see cref="Bind"/>;
    /// the grid neither reorders nor announces (the surface announces
    /// its own canonical event when the rows actually land, so the
    /// spoken order can never diverge from the rendered rows). The
    /// surface re-asserts the header indicator after each publish via
    /// <see cref="SetSortIndicator"/>.
    /// </summary>
    internal Func<int, bool, bool>? ExternalSortHandler { get; set; }

    /// <summary>Header arrows + toggle state for an externally-sorted
    /// grid, with NO reorder and NO announcement — the rows already
    /// arrived in core's order. Pass null to clear.</summary>
    internal void SetSortIndicator((int ColumnIndex, bool Ascending)? sort)
    {
        _activeSort = sort;
        for (int index = 0; index < _grid.Columns.Count; index++)
        {
            _grid.Columns[index].SortDirection =
                sort is { } active && index == active.ColumnIndex
                    ? (active.Ascending
                        ? System.ComponentModel.ListSortDirection.Ascending
                        : System.ComponentModel.ListSortDirection.Descending)
                    : null;
        }
    }

    /// <summary>
    /// Apply a sort — the unit-testable seam, the mac twin's shape.
    /// Returns the rendered announcement text it posted, or null for
    /// an unsortable column.
    /// </summary>
    /// <param name="layOut">Whether the sort lays the reordered rows out
    /// before it returns. Plan 47 CB-35b (#2070, the lead's ruling 5):
    /// <see cref="Bind"/>'s silent re-apply of a held sort passes false. A
    /// layout there ran inside its caller's operation, a canvas model swap
    /// among them, and moved the board of a pane behind another tab
    /// (measured); the member's own settle or the render pass lays the rows
    /// out. The reader's own sorts keep it. False skips only this flush:
    /// when the grid holds the keys, the sort still focuses the reader's
    /// cell again (<see cref="FocusCellElement"/>), and that lays its row
    /// out.</param>
    internal string? ApplySort(int columnIndex, bool ascending, bool layOut = true)
    {
        if (columnIndex < 0 || columnIndex >= _columns.Count)
        {
            return null;
        }
        if (ExternalSortHandler is { } externalSort
            && _columns[columnIndex].IsExternallySortable)
        {
            _ = externalSort(columnIndex, ascending);
            return null;
        }
        if (_columns[columnIndex].Sort is not { } comparer)
        {
            return null;
        }
        _activeSort = (columnIndex, ascending);
        // The reader's position survives the sort: re-populating
        // destroys the focused cell's container, and without a restore
        // keyboard focus falls to the window — the NEXT sort chord
        // then routes past this control entirely (measured 2026-08-01:
        // chord one announced ascending, chord two vanished).
        object? currentItem = _grid.CurrentCell.Item;
        DataGridColumn? currentColumn = _grid.CurrentCell.Column;
        bool hadFocus = _grid.IsKeyboardFocusWithin;
        var sorted = _items
            .OrderBy(row => row, new DirectionalComparer(comparer, ascending))
            .ToList();
        _items.Clear();
        foreach (object row in sorted)
        {
            _items.Add(row);
        }
        foreach (DataGridColumn gridColumn in _grid.Columns)
        {
            gridColumn.SortDirection =
                ReferenceEquals(gridColumn, _grid.Columns[columnIndex])
                    ? (ascending
                        ? System.ComponentModel.ListSortDirection.Ascending
                        : System.ComponentModel.ListSortDirection.Descending)
                    : null;
        }
        // Publish the reordered tree NOW: the UIA bridge pushes
        // structure updates at the end of a layout pass, and a starved
        // session defers layout indefinitely — an AT (and the gate)
        // would keep reading the pre-sort rows (measured 2026-08-01:
        // GridSorted announced, row 0 stale for the full wait).
        if (layOut && _grid.IsLoaded)
        {
            _grid.UpdateLayout();
        }
        if (currentItem is not null
            && currentItem != DependencyProperty.UnsetValue
            && _items.Contains(currentItem))
        {
            _lastAnnouncedRow = currentItem;
            DataGridColumn column = currentColumn ?? _grid.Columns[columnIndex];
            if (hadFocus)
            {
                // The CELL element, not the grid (round 4): currency
                // is metadata, and a grid-level Focus() after the
                // container was destroyed announces the grid — the
                // reader's cell position is what must survive a sort.
                _ = FocusCellElement(currentItem, column);
            }
            else
            {
                _grid.CurrentCell = new DataGridCellInfo(currentItem, column);
                _grid.SelectedCells.Clear();
                _grid.SelectedCells.Add(_grid.CurrentCell);
            }
        }
        var @event = new A11yEvent.GridSorted(_columns[columnIndex].Header, ascending);
        Announce(@event);
        return SlateUniffiMethods.A11yRender(@event).Text;
    }

    private void ToggleSortOnCurrentColumn()
    {
        int columnIndex = CurrentColumnIndex();
        if (columnIndex < 0)
        {
            return;
        }
        bool ascending = _activeSort is not { } sort
            || sort.ColumnIndex != columnIndex
            || !sort.Ascending;
        ApplySort(columnIndex, ascending);
    }

    private void OnHeaderSorting(object sender, DataGridSortingEventArgs e)
    {
        // Route header clicks through the SAME seam as the keyboard
        // command so both paths sort and announce identically.
        e.Handled = true;
        if (e.Column is AccessibleGridTextColumn column)
        {
            bool ascending = _activeSort is not { } sort
                || sort.ColumnIndex != column.ColumnIndex
                || !sort.Ascending;
            ApplySort(column.ColumnIndex, ascending);
        }
    }

    /// <summary>The current ROW for consuming surfaces (W4-6 row
    /// commands target it); null when currency leaves the bound set.</summary>
    internal event Action<object?>? CurrentRowChanged;

    /// <summary>
    /// Whether the grid can move currency one ROW in this direction
    /// itself (W6-1 PR C, contract C3).
    /// </summary>
    /// <remarks>
    /// The canvas navigator asks before it claims Down/Up: the grid's own
    /// arrow already moves the reader AND raises
    /// <see cref="CurrentRowChanged"/>, so a second movement would double
    /// it. What the grid cannot do is say "End of canvas." when it has
    /// nowhere to go, and a keypress that does nothing must say so (t0
    /// never-silent). With no currency at all the answer is yes: an arrow
    /// from nowhere lands on the first row.
    /// </remarks>
    internal bool CanMoveRow(bool forward)
    {
        if (_items.Count == 0)
        {
            return false;
        }
        int index = _grid.CurrentCell.Item is { } current ? _items.IndexOf(current) : -1;
        if (index < 0)
        {
            return true;
        }
        return forward ? index < _items.Count - 1 : index > 0;
    }

    private void OnCurrentCellChanged(object? sender, EventArgs e)
    {
        object? onARow = (CurrentRowChanged is not null || _recordTheReadersColumn is not null)
            && _grid.CurrentCell.Item is { } current
            && current != CollectionView.NewItemPlaceholder
            && _items.Contains(current)
                ? current
                : null;
        CurrentRowChanged?.Invoke(onARow);
        // Plan 47 CB-35b (#2070): the rows are scanned only for a listener or fix (C)'s record.
        if (onARow is not null && ReferenceEquals(_grid.CurrentCell.Item, onARow))
        {
            RecordTheReadersColumn();
        }

        // #2087: a reset of the rows under a kept column can leave the current
        // cell on no row (DependencyProperty.UnsetValue, the column kept), and a
        // host's cell delegate is never handed that.
        if (_grid.CurrentCell.Item is not object row
            || row == CollectionView.NewItemPlaceholder
            || row == DependencyProperty.UnsetValue
            || _grid.CurrentCell.Column is not AccessibleGridTextColumn column)
        {
            return;
        }
        string focusedCell =
            $"{_columns[column.ColumnIndex].Header}: {_columns[column.ColumnIndex].Cell(row)}";
        bool movedToDifferentRow = !ReferenceEquals(row, _lastAnnouncedRow);
        _lastAnnouncedRow = row;
        if (movedToDifferentRow)
        {
            // Mac parity: a row move ALWAYS posts GridRowMoved — core
            // renders an empty description as the focused cell alone.
            Announce(new A11yEvent.GridRowMoved(
                _rowAudioDescription?.Invoke(row) ?? string.Empty, focusedCell));
        }
        else
        {
            Announce(new A11yEvent.GridCellMoved(
                _columns[column.ColumnIndex].Header,
                _columns[column.ColumnIndex].Cell(row)));
        }
    }

    /// <summary>
    /// Plan 47 CB-35b (#2070), the kept-cell arms: makes <paramref name="cell"/>, the
    /// cell WPF is about to give the keys, the grid's current cell now, silently. The value
    /// is the one WPF's own landing sets (DataGridCellInfo(DataGridCell), which names this
    /// grid as its owner), so the landing sets an equal value, raises no CurrentCellChanged
    /// and says no cell move. A value made from the row and the column, as
    /// <see cref="SelectRow"/> makes, names no owner, and DataGridCellInfo's equality reads
    /// the owner, so the landing would change the current cell again and say a cell move.
    /// When the grid already holds the keys, it seats nothing. A seat then would change the
    /// current cell's owner and make WPF focus the cell again inside this focus change. The
    /// route that can reach it, a move between two bases in one surface, has the cell seated
    /// already, silently, by the bind's restore.
    /// </summary>
    internal void SeatTheCurrentCellOn(DataGridCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        if (_grid.IsKeyboardFocusWithin)
        {
            return;
        }

        WithoutAnnouncing(() =>
        {
            _lastAnnouncedRow = cell.DataContext;
            _grid.CurrentCell = new DataGridCellInfo(cell);
            _grid.SelectedCells.Clear();
            _grid.SelectedCells.Add(_grid.CurrentCell);
        });
    }

    /// <summary>
    /// Enter or double-click on the focused row.
    ///
    /// The substrate had no activation mechanism at all, which is why
    /// W4-5's bibliography entries could not be expanded: mac makes
    /// every entry row a Button that opens the citation popover, and on
    /// Windows there was simply no way in — the row even advertised
    /// "Activate to expand citation fields." Row ACTIONS (the context
    /// menu) are not a substitute; Enter is the primary affordance a
    /// keyboard user reaches for. Lives here rather than in the
    /// citations code because a second implementation of row activation
    /// is exactly what the grid-conformance contract forbids (D-12).
    /// </summary>
    private void OnActivationKey(object sender, KeyEventArgs e)
    {
        // Plan 47 CB-46 (#2222): an Enter held down is one press. Its repeats
        // open no row and begin, commit or end no edit, whether the press was
        // made here or on whatever opened this grid. An Enter in doubt (HeldKey)
        // acts a moment later, once it proves to be a press. Both are handled
        // only where a press would act: in an open edit, on an editable cell, or
        // on a row with an activation handler. Elsewhere they go on to the
        // DataGrid's own Enter, which walks the rows, as a press does. The
        // bulk-rename preview binds neither seam and keeps that walk (CB-17b).
        EnterPress press = HeldKey.Read(e);
        // An OPEN edit session owns the keyboard entirely: this
        // handler rides the grid's PreviewKeyDown, which tunnels
        // BEFORE the editor's — without this bail, Enter-to-commit
        // fell through to the row-activation arm below, opened the
        // row's note, and the resulting native ending discarded the
        // draft (caught by the journey's first CI run of the F2 leg).
        // A new press goes on to the editor. A repeat stops here, so neither
        // the editor's Enter (a commit) nor the grid's (a native ending) sees
        // it, and one in doubt commits when it proves to be a press. The
        // editor's Enter is the plain key: one with Alt down, or an IME's,
        // commits nothing, in doubt or not.
        if (_editing)
        {
            if (press is EnterPress.Repeat or EnterPress.FromElsewhere
                || (press == EnterPress.InDoubt && e.Key == Key.Enter))
            {
                HeldKey.Press(e, this, CommitTheOpenEdit(_activeEditor));
            }

            return;
        }
        // W4-6 (#738, contract C7): editing outranks activation on an
        // EDITABLE cell — Enter or F2 begins the edit; Enter on a
        // non-editable cell keeps its activation meaning, while F2
        // (the edit-only key) surfaces the refusal so the reason is
        // spoken, not swallowed.
        if (e.Key is Key.Enter or Key.F2 && _editDraft is not null && !_editing)
        {
            int editColumn = CurrentColumnIndex();
            if (_grid.CurrentCell.Item is { } editItem
                && _items.Contains(editItem)
                && editColumn >= 0)
            {
                if (_editDraft(editItem, editColumn) is not null)
                {
                    Func<object?> editRow = TheRowPressedOn(editItem);
                    HeldKey.Press(e, this, () => _ = editRow() is { } row && BeginEditAt(row, editColumn));
                    return;
                }
                if (e.Key == Key.F2)
                {
                    // #2233: F2 held down is one press, so its repeats speak
                    // the refusal no more. They stay handled, as the press is.
                    if (!HeldKey.IsRepeating(e))
                    {
                        _editRefused?.Invoke(editItem, editColumn);
                    }

                    e.Handled = true;
                    return;
                }
            }
        }
        if (e.Key != Key.Enter)
        {
            return;
        }
        // W6-2 PR A (contract A-9): Ctrl+Enter is the MODIFIED activation
        // (the mac's ⌘Return) when the surface bound one; a surface that
        // bound none keeps the plain arm for both, as before.
        bool modified = e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Control);
        if (CurrentRowActivation(modified) is { } activation)
        {
            Func<object?> pressedOn = TheRowPressedOn(activation.Row);
            HeldKey.Press(e, this, () =>
            {
                if (pressedOn() is { } row)
                {
                    ActivationHandler(modified)?.Invoke(row);
                }
            });
        }
    }

    /// <summary>Plan 47 CB-46 (#2222): the row an Enter was pressed on, for
    /// one that acts a moment after it came. The current row may have moved
    /// since (a screen reader can move it), and a refresh may have replaced
    /// the row's object. It is then the row with the same key, or none when
    /// that row has gone.</summary>
    private Func<object?> TheRowPressedOn(object row)
    {
        string key = KeyOf(row);
        return () => _items.Contains(row) ? row
            : key.Length > 0 ? _items.FirstOrDefault(item => string.Equals(KeyOf(item), key, StringComparison.Ordinal))
            : null;
    }

    /// <summary>The one activation seam both input arms reach (Enter /
    /// double-click, with or without Ctrl): the plain handler, or the
    /// modified one when the surface bound it and the gesture carried
    /// the modifier. Returns whether a row was activated.</summary>
    internal bool ActivateCurrentRow(bool modified)
    {
        if (CurrentRowActivation(modified) is not { } activation)
        {
            return false;
        }
        activation.Handler(activation.Row);
        return true;
    }

    /// <summary>The handler and row <see cref="ActivateCurrentRow"/> would
    /// run, or null when it would activate nothing (no handler bound, or no
    /// current row among the grid's rows).</summary>
    private (Action<object> Handler, object Row)? CurrentRowActivation(bool modified)
    {
        Action<object>? handler = ActivationHandler(modified);
        return handler is not null && _grid.CurrentCell.Item is { } item && _items.Contains(item)
            ? (handler, item)
            : null;
    }

    private Action<object>? ActivationHandler(bool modified) =>
        modified ? _rowActivatedModified ?? _rowActivated : _rowActivated;

    // --- W4-6 in-grid editing (contract C7/C8): the substrate owns
    // the EDITOR LIFECYCLE only — begin, keystroke routing, commit
    // text handoff, cancel. The surface owns the policy (which cells
    // edit, what the draft is) and the write. The DataGrid never
    // writes data itself: commit hands the editor TEXT to the surface
    // and cancels the native edit, so a binding can never race the
    // FFI write path. ---

    private Func<object, int, string?>? _editDraft;
    private Action<object, int, string, GridEditCommitNavigation>? _editCommit;
    private Action? _editCancel;
    private Action<object, int>? _editRefused;
    private bool _editing;
    private bool _committing;
    private TextBox? _activeEditor;

    /// <summary>Configure the edit seam. A null return from
    /// <paramref name="editDraft"/> marks that cell read-only — F2
    /// routes the refusal to <paramref name="editRefused"/> so the
    /// surface can announce WHY (contract C7).</summary>
    internal void ConfigureEditing(
        Func<object, int, string?> editDraft,
        Action<object, int, string, GridEditCommitNavigation> editCommit,
        Action editCancel,
        Action<object, int> editRefused)
    {
        _editDraft = editDraft;
        _editCommit = editCommit;
        _editCancel = editCancel;
        _editRefused = editRefused;
    }

    internal bool IsEditingForTests => _editing;

    /// <summary>True while a cell edit session is open — surfaces
    /// DEFER destructive rebinds behind this (red team round 2: a
    /// background funnel/vault publish mid-edit tore the columns out
    /// from under the editor, discarded the draft, and let a refresh
    /// the user never touched announce "Edit canceled").</summary>
    internal bool IsEditSessionOpen => _editing;

    /// <summary>Raised when the edit session ends by ANY path —
    /// commit handoff, user cancel, or a native ending — so a
    /// deferred rebind can run.</summary>
    internal event Action? EditSessionEnded;

    internal int CurrentColumnIndexForTests() => CurrentColumnIndex();

    internal object? CurrentRowForTests() =>
        _grid.CurrentCell.Item is { } item
        && item != CollectionView.NewItemPlaceholder
        && _items.Contains(item)
            ? item
            : null;

    internal object? FirstItemForTests() => _items.Count > 0 ? _items[0] : null;

    /// <summary>Resolve a bound item by predicate — the surface's
    /// identity re-arm after a rebind replaced the row objects.</summary>
    internal object? FindItem(Func<object, bool> predicate) =>
        _items.FirstOrDefault(predicate);

    /// <summary>Begin editing a cell (keyboard, row action, or the
    /// editProperty command). Returns false when the cell is
    /// read-only (after routing the refusal) or unreachable.</summary>
    internal bool BeginEditAt(object row, int columnIndex, string? draftOverride = null)
    {
        if (_editDraft is null
            || _editing
            || columnIndex < 0
            || columnIndex >= _grid.Columns.Count
            || !_items.Contains(row))
        {
            return false;
        }
        if (_editDraft(row, columnIndex) is not { } draft)
        {
            _editRefused?.Invoke(row, columnIndex);
            return false;
        }
        // A validation failure re-arms with the USER'S text, not the
        // stored value — the draft is never lost (contract C7).
        _pendingDraft = draftOverride ?? draft;
        _editing = true;
        _grid.IsReadOnly = false;
        _grid.CurrentCell = new DataGridCellInfo(row, _grid.Columns[columnIndex]);
        _grid.SelectedCells.Clear();
        _grid.SelectedCells.Add(_grid.CurrentCell);
        if (!_grid.BeginEdit())
        {
            _editing = false;
            _grid.IsReadOnly = true;
            _pendingDraft = null;
            return false;
        }
        return true;
    }

    private string? _pendingDraft;

    /// <summary>Called by the editing column: the editor arrives
    /// seeded with the surface's draft, wired for the mac keys —
    /// Return commit-stay, Tab commit-next, Shift+Tab commit-previous,
    /// Escape cancel.</summary>
    internal void AttachCellEditor(TextBox editor, string header)
    {
        _activeEditor = editor;
        editor.Text = _pendingDraft ?? string.Empty;
        _pendingDraft = null;
        AutomationProperties.SetName(editor, $"{header} edit");
        editor.Loaded += (_, _) =>
        {
            _ = editor.Focus();
            editor.SelectAll();
        };
        editor.PreviewKeyDown += OnEditorKeyDown;
    }

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox editor)
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Enter:
                CommitEdit(editor.Text, GridEditCommitNavigation.Stay);
                e.Handled = true;
                break;
            case Key.Tab:
                CommitEdit(
                    editor.Text,
                    (Keyboard.Modifiers & ModifierKeys.Shift) != 0
                        ? GridEditCommitNavigation.Previous
                        : GridEditCommitNavigation.Next);
                e.Handled = true;
                break;
            case Key.Escape:
                // Native cancel; CellEditEnding routes to _editCancel.
                break;
        }
    }

    /// <summary>What an Enter in <paramref name="editor"/> does, for one that acts a moment
    /// after it came: commits its text into the cell it was pressed in, unless the edit has ended or
    /// the text has changed since. Then the edit stays open on the new text.</summary>
    private Action CommitTheOpenEdit(TextBox? editor)
    {
        string? pressedOn = editor?.Text;
        object? row = _grid.CurrentCell.Item;
        int column = CurrentColumnIndex();
        return () =>
        {
            if (editor is not null && ReferenceEquals(editor, _activeEditor) && editor.Text == pressedOn
                && ReferenceEquals(row, _grid.CurrentCell.Item) && column == CurrentColumnIndex())
            {
                CommitEdit(editor.Text, GridEditCommitNavigation.Stay);
            }
        };
    }

    /// <summary>Plan 47 CB-46 (#2177): ends an open edit by committing its text, as Enter
    /// does, for a surface whose tab is switched away from. The keys go back to the edited cell
    /// while the grid holds them: in WPF's default order a switch shows the next tab's content
    /// before its header takes the keys, so they are still in the editor here. When they have
    /// left the grid already, nothing takes them back.</summary>
    internal void CommitTheEditBeforeAnotherDocument()
    {
        if (_editing && _activeEditor is { } editor)
        {
            CommitEdit(editor.Text, GridEditCommitNavigation.Leave, refocus: _grid.IsKeyboardFocusWithin);
        }
    }

    /// <summary>Plan 47 CB-46 (#2177): ends an open edit as a cancel, for a surface whose tab is
    /// closed, before WPF takes the grid out of the window's tree with the cell still editing.
    /// The draft is dropped and the host says the edit was canceled.</summary>
    internal void CancelTheEditBeforeItLeaves()
    {
        if (!_editing)
        {
            return;
        }
        Action? cancel = _editCancel;
        _committing = true;
        try
        {
            _grid.CancelEdit();
        }
        finally
        {
            _committing = false;
        }
        EndEditCore(refocus: false);
        cancel?.Invoke();
    }

    /// <summary>Whether an edit ended as the grid left the window's tree, so the grid is made
    /// read-only again, and a render held for the edit runs, if it comes back.</summary>
    private bool _editTakenByTheTree;

    /// <summary>Plan 47 CB-46 (#2177): an edit still open when the grid has left the window's
    /// tree (its view replaced by a split, a split collapsing or a vault's close) ends as a
    /// cancel. WPF has rebuilt the editing cell for no row by then, so the grid itself is left
    /// alone until it comes back.</summary>
    private void EndTheEditTheTreeTookAway()
    {
        if (!_editing)
        {
            return;
        }
        Action? cancel = _editCancel;
        _editing = false;
        _pendingDraft = null;
        _editTakenByTheTree = true;
        if (_activeEditor is { } editor)
        {
            editor.PreviewKeyDown -= OnEditorKeyDown;
            _activeEditor = null;
        }
        cancel?.Invoke();
    }

    private void RestoreAfterTheTreeTookTheEdit()
    {
        if (!_editTakenByTheTree)
        {
            return;
        }
        _editTakenByTheTree = false;
        if (!_editing)
        {
            _grid.IsReadOnly = true;
            EditSessionEnded?.Invoke();
        }
    }

    /// <summary>Plan 47 CB-46 (#2177): whether an ending WPF makes itself, as the keys leave the
    /// editor, commits the draft. The host answers; with no answer, or false, it cancels, as
    /// before.</summary>
    internal Func<bool>? NativeEndingCommits { get; set; }

    private void CommitEdit(string text, GridEditCommitNavigation navigation, bool refocus = true)
    {
        if (!_editing)
        {
            return;
        }
        object? item = _grid.CurrentCell.Item;
        int columnIndex = CurrentColumnIndex();
        // Captured BEFORE EndEditCore: its EditSessionEnded can flush
        // a deferred rebind that re-runs ConfigureEditing against a
        // NEW result — invoking the new closure with the old row and
        // index could write the draft to whichever property now
        // occupies that index (red team round 3). Old closure + old
        // row + old result are mutually consistent.
        Action<object, int, string, GridEditCommitNavigation>? commit = _editCommit;
        _committing = true;
        try
        {
            _grid.CancelEdit();
        }
        finally
        {
            _committing = false;
        }
        EndEditCore(refocus);
        if (item is not null && columnIndex >= 0)
        {
            commit?.Invoke(item, columnIndex, text, navigation);
        }
    }

    /// <summary>Post-commit selection movement (the mac
    /// moveAfterEditCommit twin): the grid is a linear
    /// row*columnCount+column sequence, clamped at both ends.</summary>
    internal void MoveCurrentCell(GridEditCommitNavigation navigation)
    {
        if (navigation is GridEditCommitNavigation.Stay or GridEditCommitNavigation.Leave
            || _grid.CurrentCell.Item is not { } item
            || !_items.Contains(item)
            || _grid.Columns.Count == 0)
        {
            return;
        }
        int columnCount = _grid.Columns.Count;
        int rowIndex = _items.IndexOf(item);
        int columnIndex = Math.Max(0, CurrentColumnIndex());
        int linear = (rowIndex * columnCount) + columnIndex
            + (navigation == GridEditCommitNavigation.Next ? 1 : -1);
        linear = Math.Clamp(linear, 0, (_items.Count * columnCount) - 1);
        object targetRow = _items[linear / columnCount];
        DataGridColumn targetColumn = _grid.Columns[linear % columnCount];
        _grid.CurrentCell = new DataGridCellInfo(targetRow, targetColumn);
        _grid.SelectedCells.Clear();
        _grid.SelectedCells.Add(_grid.CurrentCell);
        // Keyboard focus FOLLOWS the moved currency (red team round 1:
        // EndEditCore had refocused the committed cell, so a Tab
        // commit left the reader speaking one cell while currency —
        // and the next edit — sat on another).
        if (_grid.IsKeyboardFocusWithin)
        {
            _ = FocusCellElement(targetRow, targetColumn);
        }
    }

    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        // EVERY native ending that is not our programmatic
        // commit-cancel handoff ends the session as a cancel. The
        // draft-based columns bind nothing, so a native COMMIT (click
        // away) discards the draft exactly like Escape — and the first
        // cut's Cancel-only guard leaked `_editing=true` +
        // `IsReadOnly=false` forever after one click-away (red team
        // round 1: every later F2 refused, and native sessions opened
        // on ANY cell bypassing the edit policy).
        if (_editing && !_committing)
        {
            // Plan 47 CB-46 (#2177): WPF's own commit as the keys leave for another tab is a
            // tab switch, which commits the draft when the host says so. WPF has dropped the
            // current cell by now, so the row and column come from the ending itself. The row is
            // read before the edit ends, and is one the grid still shows.
            if (e.EditAction == DataGridEditAction.Commit
                && _activeEditor is { } editor
                && _editCommit is { } commit
                && NativeEndingCommits?.Invoke() == true
                && e.Row.Item is { } item
                && _items.Contains(item)
                && _grid.Columns.IndexOf(e.Column) is int columnIndex and >= 0)
            {
                string text = editor.Text;
                EndEditCore(refocus: false, insideTheGridsEnding: true);
                commit(item, columnIndex, text, GridEditCommitNavigation.Leave);
                return;
            }

            EndEditCore(insideTheGridsEnding: true);
            _editCancel?.Invoke();
        }
    }

    private void EndEditCore(bool refocus = true, bool insideTheGridsEnding = false)
    {
        _editing = false;
        _grid.IsReadOnly = true;
        if (_activeEditor is { } editor)
        {
            editor.PreviewKeyDown -= OnEditorKeyDown;
            _activeEditor = null;
        }
        // Focus returns to the CELL, not the grid (the reader's
        // position is what must survive an edit — the sort-restore
        // precedent).
        if (refocus
            && _grid.CurrentCell.Item is { } item
            && _grid.CurrentCell.Column is { } column)
        {
            _ = FocusCellElement(item, column);
        }
        if (insideTheGridsEnding)
        {
            // Plan 47 CB-46 (#2177): inside WPF's own ending a render held for the edit would
            // clear the columns under the cell WPF is still ending, and WPF would go on with a
            // cell that has no row. The render waits until WPF has finished.
            _ = Dispatcher.InvokeAsync(
                () =>
                {
                    if (!_editing)
                    {
                        EditSessionEnded?.Invoke();
                    }
                },
                System.Windows.Threading.DispatcherPriority.Send);
            return;
        }
        EditSessionEnded?.Invoke();
    }

    private void OnActivationDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_rowActivated is null)
        {
            return;
        }
        // HIT-TEST what was actually double-clicked. MouseDoubleClick
        // fires for the whole control, so acting on CurrentCell.Item
        // meant a double-click on a column HEADER — the ordinary way to
        // sort, which OnHeaderSorting also handles — additionally
        // activated whichever row happened to be current, opening a
        // focus-trapping dialog the user never asked for. Same for the
        // empty chrome below the last row and the scrollbar gutter.
        //
        // TargetRowActionsAt is the guard the context menu already uses
        // for exactly this ("a pointer request that resolves to NO row
        // gets no menu at all"); reusing it rather than writing a
        // second hit-test is the point.
        if (e.OriginalSource is not DependencyObject origin
            || !TargetRowActionsAt(origin))
        {
            return;
        }
        e.Handled = ActivateCurrentRow(
            modified: Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    private void OnTypeAhead(object sender, TextCompositionEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
        {
            return;
        }
        e.Handled = TypeAhead(e.Text);
    }

    /// <summary>Type-ahead seam: appends to the 1s rolling buffer and
    /// selects the first row whose FIRST-column text matches.</summary>
    internal bool TypeAhead(string text)
    {
        if (_columns.Count == 0)
        {
            return false;
        }
        DateTime now = DateTime.UtcNow;
        _typeAheadBuffer = now - _typeAheadLast > TimeSpan.FromSeconds(1)
            ? text
            : _typeAheadBuffer + text;
        _typeAheadLast = now;
        Func<object, string> firstColumn = _columns[0].Cell;
        object? match = _items.FirstOrDefault(row =>
            firstColumn(row).StartsWith(
                _typeAheadBuffer, StringComparison.CurrentCultureIgnoreCase));
        if (match is null)
        {
            return false;
        }
        // The realized CELL, not just currency + scroll (round 9):
        // currency is metadata, and after a distant virtualized jump
        // the reader would stay on the old cell — or fall back to the
        // grid — while SelectionPattern reported success.
        _ = FocusCellElement(match, _grid.Columns[0]);
        return true;
    }

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // A POINTER-invoked menu targets the CLICKED row (rounds 5-6):
        // WPF moves currency only on the left-button path, so a
        // right-click over row B — its cells OR its row header —
        // would otherwise build a menu that executes, destructively
        // for real actions, against row A. A pointer request that
        // resolves to NO row (column headers, scrollbars, empty
        // chrome) gets no menu at all. The keyboard path (Menu /
        // Shift+F10, cursor coordinates -1) keeps the current cell.
        bool pointerRequest = e.CursorLeft >= 0 || e.CursorTop >= 0;
        if (pointerRequest
            && (e.OriginalSource is not DependencyObject origin
                || !TargetRowActionsAt(origin)))
        {
            e.Handled = true;
            return;
        }
        // The persistent menu is MUTATED, never replaced: WPF decides
        // whether to open based on the menu that exists when the
        // request arrives, and a menu first assigned inside this event
        // is documented as too late for the initiating request — the
        // first Menu-key press on a fresh grid showed nothing
        // (adversarial round 4; the CI runner reproduced it every
        // time, local timing masked it).
        ContextMenu? built = BuildRowActionsMenu();
        if (built is null)
        {
            e.Handled = true;
            return;
        }
        _persistentMenu.Items.Clear();
        while (built.Items.Count > 0)
        {
            object item = built.Items[0];
            built.Items.RemoveAt(0);
            _ = _persistentMenu.Items.Add(item);
        }
    }

    /// <summary>Make the row the context-menu request ORIGINATED from
    /// current and focused — the row a pointer-invoked action must
    /// execute against. Recognizes a cell OR the row itself (a row-
    /// header click walks up through DataGridRow, never a cell —
    /// round 6). False when the origin is inside neither: column
    /// headers, scrollbars, empty chrome have no row to act on.</summary>
    internal bool TargetRowActionsAt(DependencyObject origin)
    {
        DependencyObject? current = origin;
        while (current is not null and not DataGridCell and not DataGridRow)
        {
            current = current is System.Windows.Media.Visual
                or System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
        }
        switch (current)
        {
            case DataGridCell cell
                when cell.DataContext is { } clickedRow
                    && clickedRow != CollectionView.NewItemPlaceholder
                    && cell.Column is { } column:
                _grid.CurrentCell = new DataGridCellInfo(clickedRow, column);
                _grid.SelectedCells.Clear();
                _grid.SelectedCells.Add(_grid.CurrentCell);
                _ = cell.Focus();
                return true;
            case DataGridRow rowElement
                when rowElement.Item is { } clickedRow
                    && clickedRow != CollectionView.NewItemPlaceholder
                    && (_grid.CurrentCell.Column
                        ?? _grid.Columns.FirstOrDefault()) is { } column:
                _ = FocusCellElement(clickedRow, column);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Row-actions menu seam (Menu key / Shift+F10): visible
    /// actions only; disabled-but-relevant actions retain their reason
    /// as HelpText (the mac RowAction contract).</summary>
    internal ContextMenu? BuildRowActionsMenu()
    {
        object? row = _grid.CurrentCell.Item;
        if (row is null || row == CollectionView.NewItemPlaceholder || _rowActions.Count == 0)
        {
            return null;
        }
        var menu = new ContextMenu();
        foreach (AccessibleGridRowAction action in _rowActions)
        {
            if (!action.IsVisible(row))
            {
                continue;
            }
            var item = new MenuItem { Header = action.Name };
            if (action.IsEnabled(row))
            {
                object target = row;
                item.Click += (_, _) => action.Execute(target);
            }
            else
            {
                item.IsEnabled = false;
                // Context menus retain a temporarily unavailable
                // relevant action WITH its reason (the mac RowAction
                // contract; AX custom actions have no disabled state,
                // menus do).
                if ((action.DisabledReasonFor?.Invoke(row) ?? action.DisabledReason) is { Length: > 0 } reason)
                {
                    item.ToolTip = reason;
                    // WPF suppresses tooltips on disabled elements by
                    // default, so the reason reached AT (HelpText) and
                    // nobody else — on exactly the items that HAVE a
                    // reason. W6-1 PR B is the first consumer to ship
                    // disabled-with-reason actions, and a sighted mouse
                    // user is entitled to the same sentence.
                    ToolTipService.SetShowOnDisabled(item, true);
                    AutomationProperties.SetHelpText(item, reason);
                }
            }
            menu.Items.Add(item);
        }
        return menu;
    }

    private void ProduceExport(ExportFormat format)
    {
        if (_exportProducer is null)
        {
            return;
        }
        ExportProduced?.Invoke(format, _exportProducer(format));
    }

    private int CurrentColumnIndex() =>
        _grid.CurrentCell.Column is AccessibleGridTextColumn column ? column.ColumnIndex : -1;

    private sealed class DirectionalComparer : IComparer<object>
    {
        private readonly IComparer<object> _inner;
        private readonly bool _ascending;

        public DirectionalComparer(IComparer<object> inner, bool ascending)
        {
            _inner = inner;
            _ascending = ascending;
        }

        public int Compare(object? x, object? y)
        {
            int result = _inner.Compare(x!, y!);
            return _ascending ? result : -result;
        }
    }
}

/// <summary>The commit navigation the mac field editor promises:
/// Return stays, Tab moves right/down, Shift+Tab left/up — the
/// SURFACE moves selection after a successful write.</summary>
internal enum GridEditCommitNavigation
{
    Stay,
    Next,
    Previous,

    /// <summary>Plan 47 CB-46 (#2177): the reader left the edit by a tab switch. Nothing
    /// moves, and a refused draft does not open the edit again.</summary>
    Leave,
}

/// <summary>A substrate column: text cells generated from the column's
/// accessor, carrying the mac "Header: value" cell-label contract and
/// the optional accessibility hint as HelpText.</summary>
internal sealed class AccessibleGridTextColumn : DataGridTextColumn
{
    private AccessibleGridColumn _column;
    private readonly AccessibleDataGrid? _owner;

    public AccessibleGridTextColumn(
        AccessibleGridColumn column, int columnIndex, AccessibleDataGrid? owner = null)
    {
        _column = column;
        ColumnIndex = columnIndex;
        _owner = owner;
    }

    public int ColumnIndex { get; }

    /// <summary>#2087: whether this column stands where a bind would build a
    /// column for <paramref name="column"/> at <paramref name="index"/>, sorting
    /// as <paramref name="canUserSort"/> says: the same place, header, kind and
    /// sorting. The cells are not compared; a kept column takes the new model's
    /// (<see cref="Retake"/>).</summary>
    internal bool Stands(AccessibleGridColumn column, int index, bool canUserSort) =>
        ColumnIndex == index
        && CanUserSort == canUserSort
        && Header is GridHeaderText { Text: var header }
        && string.Equals(header, column.Header, StringComparison.Ordinal)
        && _column.IsRowHeader == column.IsRowHeader
        && (_column.Sort is null) == (column.Sort is null)
        && _column.IsExternallySortable == column.IsExternallySortable;

    /// <summary>#2087: a bind of the same column set keeps this column and hands
    /// it the new model, so the cells it generates from now on are that bind's.
    /// What a column the bind built would not have goes: the sort mark (the
    /// sort's re-apply, or the host's indicator, sets it again), a width the
    /// reader dragged or the grid measured, a read-only flag, a cell style and a
    /// name set on the column. The grid puts the order back
    /// (<c>KeepColumns</c>).</summary>
    internal void Retake(AccessibleGridColumn column)
    {
        _column = column;
        ClearValue(SortDirectionProperty);
        ClearValue(WidthProperty);
        ClearValue(IsReadOnlyProperty);
        ClearValue(CellStyleProperty);
        ClearValue(AutomationProperties.NameProperty);
    }

    /// <summary>W4-6 in-grid editing: the editor is a plain TextBox
    /// seeded and wired by the owning grid — the DataGrid's own
    /// binding pipeline is never engaged (commit is a text handoff,
    /// not a binding write).</summary>
    protected override FrameworkElement GenerateEditingElement(
        DataGridCell cell, object dataItem)
    {
        var editor = new TextBox
        {
            Margin = new Thickness(4, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _owner?.AttachCellEditor(editor, _column.Header);
        return editor;
    }

    /// <summary>Test seam over the protected generator.</summary>
    internal FrameworkElement TestGenerateElement(DataGridCell cell, object dataItem) =>
        GenerateElement(cell, dataItem);

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var text = new TextBlock
        {
            Text = _column.Cell(dataItem),
            Margin = new Thickness(8, 2, 8, 2),
        };
        AutomationProperties.SetName(cell, $"{_column.Header}: {_column.Cell(dataItem)}");
        if (_column.AccessibilityHint?.Invoke(dataItem) is { Length: > 0 } hint)
        {
            AutomationProperties.SetHelpText(cell, hint);
        }
        return text;
    }

    /// <summary>Plan 47 CB-46 (#2190): the column's hint read again for a
    /// realized cell, in place: set when there is one, cleared when there is
    /// none. The cell, its text and its name are kept.</summary>
    internal void ApplyHint(DataGridCell cell, object dataItem)
    {
        if (_column.AccessibilityHint?.Invoke(dataItem) is { Length: > 0 } hint)
        {
            AutomationProperties.SetHelpText(cell, hint);
        }
        else
        {
            cell.ClearValue(AutomationProperties.HelpTextProperty);
        }
    }
}

/// <summary>A substrate column model (the mac Column twin).</summary>
internal sealed class AccessibleGridColumn
{
    public required string Header { get; init; }

    public required Func<object, string> Cell { get; init; }

    /// <summary>Typed comparator — null means unsortable. Sorting
    /// always runs through the comparator, never a member path.</summary>
    public IComparer<object>? Sort { get; init; }

    public Func<object, string?>? AccessibilityHint { get; init; }

    /// <summary>The core <c>ColumnRole::Primary</c> twin: this column's
    /// value becomes each row's native DataGrid row header — the UIA
    /// Table pattern's row identity (§8.7 "headers on entry"). At most
    /// one column should carry it; the first marked one wins.</summary>
    public bool IsRowHeader { get; init; }

    /// <summary>W4-6 (#738, contract C1/C6): the column sorts, but the
    /// ORDERING lives in core, not in a host comparator. Honored only
    /// when the grid has an <see cref="AccessibleDataGrid.ExternalSortHandler"/>;
    /// meaningless (and ignored) alongside <see cref="Sort"/>.</summary>
    public bool IsExternallySortable { get; init; }
}

/// <summary>A named row-level action (the mac RowAction twin): context
/// menus retain disabled-but-relevant actions with their reason.</summary>
internal sealed class AccessibleGridRowAction
{
    public required string Name { get; init; }

    public required Action<object> Execute { get; init; }

    public Func<object, bool> IsVisible { get; init; } = _ => true;

    public Func<object, bool> IsEnabled { get; init; } = _ => true;

    public string? DisabledReason { get; init; }

    /// <summary>Plan 47 CB-46 (#2190): the disabled reason for a row, read
    /// when the menu is built and before the fixed <see cref="DisabledReason"/>,
    /// for an action whose reason changes while the grid stays bound.</summary>
    public Func<object, string?>? DisabledReasonFor { get; init; }
}

/// <summary>#2050: a grid header's text as a header object, not a string. WPF's header
/// peers (DataGridColumnHeader's and DataGridRowHeader's, both ButtonBaseAutomationPeer)
/// read a string Content as text with an access-key marker: they drop its first single
/// underscore from the name a screen reader is given ("my_notes.md" was named
/// "mynotes.md") and make a doubled one single, whatever the template draws and even over
/// an explicit name. A Content that is not a string keeps the name whole: the peer takes
/// it from <see cref="ToString"/>. A header's ContentPresenter draws it with its default
/// template: a TextBlock whose text is set once from <see cref="ToString"/>, and no
/// presenter reads an underscore in it as an access key. That TextBlock inherits the
/// header's colour, weight and size as a string's text does, but it has no templated
/// parent, so an unkeyed TextBlock style in a scope above a grid reaches it, where it never
/// reached a string's text. No such style exists.</summary>
internal sealed class GridHeaderText(string text)
{
    public string Text { get; } = text ?? string.Empty;

    public override string ToString() => Text;
}
