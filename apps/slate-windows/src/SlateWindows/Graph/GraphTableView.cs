// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Grids;
using uniffi.slate_uniffi;

namespace SlateWindows.Graph;

/// <summary>
/// W6-2 PR A (#746), contracts A-5..A-9: the graph table — a CONFIGURATION
/// of the W4-1 <see cref="AccessibleDataGrid"/> substrate, the mac
/// <c>GraphTableView</c> twin. Core's columns in core's order from the
/// fetched vector (nothing typed here), the rows as core's records, the
/// external sort as a rows-only token, <c>GridSorted</c> relayed once on
/// adoption, the row's UIA Name as P1's copy, the kind on ItemStatus, the
/// shared selection revalidated by the document and re-seated here under
/// a syncing guard, and the row actions as core's vectors.
/// </summary>
internal sealed class GraphTableView : UserControl
{
    public static readonly DependencyProperty ModelProperty =
        DependencyProperty.Register(
            nameof(Model),
            typeof(GraphDocumentViewModel),
            typeof(GraphTableView),
            new PropertyMetadata(null, OnModelChanged));

    /// <summary>The mac's grid label, verbatim (contract A-7).</summary>
    internal const string GridLabel = "Graph, data grid";

    private readonly AccessibleDataGrid _grid;
    private bool _syncingSelection;
    private GraphDocumentViewModel? _observed;
    private bool _detached;

    public GraphTableView()
    {
        _grid = new AccessibleDataGrid
        {
            GridAutomationId = "GraphTableGrid",
            // Silent until the document attaches (the canvas table's rule):
            // the graph's grid speaks only through the graph relay.
            Announce = _ => { },
            ExternalSortHandler = OnExternalSort,
        };
        _grid.CurrentRowChanged += OnCurrentRowChanged;
        // W7-7 PR 4 (#1247, R-5; codex round 5): a landing on the bare grid
        // — a restore token, a publication under the keys — is the
        // projection's own (rule F): Term F4's row, the one rule every
        // landing on the table resolves (LandingRow: the shared key's row;
        // with no key the reader's current row, which a republish restores
        // by its stable key; else the first), under the syncing guard, so it
        // never writes the key (A-7).
        SelectorFocus.SetOwnLanding(_grid.Grid, FocusProjection);
        // C-5: the grid's Ctrl+F reaches the field with no new row (C-D2)
        // — the canvas table's line, routed through the navigator to the
        // presenter that has the keys.
        _grid.FilterRequested += () => Model?.Navigator?.FocusFilterField();
        Content = _grid;
        // IPG-12: out of the tree, out of the document's subscriber list;
        // back in the tree, re-observed and re-bound from the record as it
        // is now (a reparented template keeps the same Model, so the
        // property-changed route never fires for it).
        Unloaded += (_, _) =>
        {
            _detached = true;
            StopObservingModel();
        };
        Loaded += (_, _) =>
        {
            _detached = false;
            ObserveModel(Model);
        };
        // C-5's Tab order: the surface scopes its header's indices LOCALLY
        // and the wrapper numbers its own two stops 0 (the grid) and 1 (the
        // summary) — so this view is a local scope of its own, ONE unit at
        // the surface's index 5. Without it the wrapper's 0 and 1 flatten
        // into the surface's order, and Shift+Tab from the switcher reached
        // the grid's summary, never the field (the journey's finding, TGC-9).
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
        // And the grid is ONE unit inside that scope, at the wrapper's index
        // 0 ahead of its summary's 1: WPF's DataGrid is a Continue container,
        // so without a mode of its own its cells flatten into the scope at
        // the default index — behind the summary — and Shift+Tab from the
        // first cell reached the summary, not the switcher. Local keeps Tab
        // moving cell to cell inside the grid and leaves it at the edges.
        KeyboardNavigation.SetTabNavigation(_grid.Grid, KeyboardNavigationMode.Local);
    }

    public GraphDocumentViewModel? Model
    {
        get => (GraphDocumentViewModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    internal AccessibleDataGrid GridForTests => _grid;

    /// <summary>Term F2's container realisation: the grid's own event,
    /// forwarded so the surface can re-ask a landing once rows exist.</summary>
    /// <summary>The publication whose rows the grid is BOUND to (IPG-28).
    /// The landing reads it instead of trusting that this view's install
    /// handler ran before the surface's: after an unload, WPF raises the
    /// PARENT's Loaded first, so the surface re-subscribes before this view
    /// does and the order the initial bind guarantees is reversed.</summary>
    internal GraphPublication? BoundPublication { get; private set; }

    /// <summary>A silent landing owns native currency without a shared key.
    /// Only an item and column still displayed by this exact publication
    /// can describe that seat; retained cells from an old bind cannot.</summary>
    internal GraphTableRow? ReadSeat(GraphDocumentViewModel document, GraphPublication publication)
    {
        if (_detached || !IsLoaded || !IsVisible
            || !ReferenceEquals(Model, document) || !ReferenceEquals(_observed, document)
            || !ReferenceEquals(BoundPublication, publication) || !ReferenceEquals(document.Publication, publication)
            || !_grid.Grid.CurrentCell.IsValid
            || !_grid.Grid.Columns.Contains(_grid.Grid.CurrentCell.Column)
            || _grid.Grid.CurrentCell.Item is not GraphTableRow row
            || !_grid.Grid.Items.Cast<object>().Any(candidate => ReferenceEquals(candidate, row))
            || !publication.Rows.Any(candidate => ReferenceEquals(candidate, row)))
        {
            return null;
        }
        return row;
    }

    internal event Action? ContainersRealized
    {
        add => _grid.ContainersRealized += value;
        remove => _grid.ContainersRealized -= value;
    }

    private static void OnModelChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var view = (GraphTableView)sender;
        if (e.OldValue is GraphDocumentViewModel old)
        {
            view.StopObservingModel(old);
        }
        if (e.NewValue is GraphDocumentViewModel model)
        {
            view.ObserveModel(model);
            if (view._observed is null)
            {
                // The model was REPLACED while this view is out of the tree,
                // so ObserveModel took nothing (IPG-16) — and the grid would
                // keep the OLD document's rows, its bound record and every
                // closure that captured it: cells, names, actions, activation
                // (IPG-34). Drop them; Loaded binds whatever the model is then.
                view.ClearBinding();
            }
        }
        else
        {
            // No model (the tab replaced in place, the surface detached):
            // the grid drops the rows and every delegate that captured the
            // old document beside going silent — a retired document must
            // not stay reachable through a bound grid (codoki on
            // 1de19b4; the null arm IPA-1 made reachable).
            view.ClearBinding();
        }
    }

    private void OnPublicationInstalled(GraphPublicationInstall install)
    {
        if (Model is not { } model)
        {
            return;
        }
        Rebind(model, install.Current);
        // Contract A-5: the sort speaks ONCE, on adoption — when the
        // publication answered a sort request and the accepted sort
        // changed; a rejected, failed or superseded request says nothing.
        if (install.AnsweredSortRequest && install.Current.AcceptedSort != install.Previous.AcceptedSort)
        {
            int index = model.CellIndexOf(install.Current.AcceptedSort.Column);
            model.RelayGridEvent(new A11yEvent.GridSorted(
                model.ColumnSpecs[index].Header, install.Current.AcceptedSort.Ascending));
        }
    }

    /// <summary>C-9's RE-LABEL: a verbosity change re-binds the current
    /// publication under the syncing guard — the rows' Names at the new
    /// level, no load, no post. Plan 47 CB-46 (#2190): an admission change
    /// (a structural change started or ended) re-reads the realized cells'
    /// hints in place, with no rebind, so the reader's cell and keys stay.</summary>
    private void OnModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GraphDocumentViewModel.Verbosity) && Model is { } model)
        {
            Rebind(model, model.Publication);
        }
        else if (e.PropertyName == nameof(GraphDocumentViewModel.CreateAdmissionReason))
        {
            _grid.RefreshCellHints();
        }
    }

    private void OnViewStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GraphViewState.SelectedKey) && !_syncingSelection && Model is { } model)
        {
            Reseat(model);
        }
    }

    /// <summary>Bind the publication: columns from the fetched vector,
    /// the records as rows, the summary verbatim, the seams; then re-seat
    /// the shared selection and re-assert the accepted sort's indicator.</summary>
    private void Rebind(GraphDocumentViewModel model, GraphPublication publication)
    {
        var columns = new List<AccessibleGridColumn>(model.ColumnSpecs.Count);
        for (int index = 0; index < model.ColumnSpecs.Count; index++)
        {
            GraphTableColumnSpec spec = model.ColumnSpecs[index];
            int vectorIndex = index;
            columns.Add(new AccessibleGridColumn
            {
                Header = spec.Header,
                Cell = row => model.CellAt((GraphTableRow)row, vectorIndex),
                IsRowHeader = spec.Column == GraphTableColumn.Note,
                IsExternallySortable = true,
                AccessibilityHint = row =>
                    ((GraphTableRow)row).Kind == GraphNodeKind.Ghost
                        ? model.ActionDisabledReason(GraphRowAction.CreateNote)
                        : null,
            });
        }
        IReadOnlyList<object> rows = publication.State == GraphLoadState.Error
            ? []
            : publication.Rows.Cast<object>().ToArray();
        _syncingSelection = true;
        try
        {
            // The row move speaks the row's UIA Name (contract A-6): the
            // grid's final composed name, which tells two rows whose copy
            // reads alike apart (codex PR 3 round 8), never the copy itself.
            _grid.Bind(
                columns,
                rows,
                summary: publication.Summary,
                accessibilityLabel: GridLabel,
                rowAudioDescription: _grid.ComposedRowName,
                rowActions: RowActions(model),
                exportProducer: null,
                rowActivated: row => model.Activate((GraphTableRow)row, modified: false),
                rowAutomationName: row => model.RowName((GraphTableRow)row),
                rowKey: static row => ((GraphTableRow)row).StableKey,
                rowDistinguisher: static row => GraphDocumentViewModel.RowDistinguisher((GraphTableRow)row),
                rowItemStatus: row => model.CellOf((GraphTableRow)row, GraphTableColumn.Kind),
                rowActivatedModified: row => model.Activate((GraphTableRow)row, modified: true));
            _grid.SetSortIndicator((model.CellIndexOf(publication.AcceptedSort.Column), publication.AcceptedSort.Ascending));
            Reseat(model);
        }
        finally
        {
            _syncingSelection = false;
        }
        BoundPublication = publication;
    }

    /// <summary>
    /// Contract 35 Term F4's row, as OD-12 reads it — the ONE rule every
    /// landing on the table resolves (codex on #1302's merge with PR 4), so
    /// the surface's terminal and provisional seats
    /// (<see cref="SeatProjection"/>) and rule F's seat, which is the grid's
    /// own landing (<see cref="FocusProjection"/>), cannot part again: the
    /// shared key's row; with NO key, the grid's current row — the reader's
    /// own silent seat, which a republish restores by its stable key (W7-7
    /// PR 3, R-4, OD-9: a ghost's relabel or a sort moves it) — else the
    /// first; a key that names no row, the first. Null when there is no row.
    /// </summary>
    /// <param name="key">The shared selection's key, or null.</param>
    /// <param name="rows">The bound rows, in display order.</param>
    /// <param name="current">The grid's current row; honoured only while it is
    /// one of <paramref name="rows"/> — the same instance, not a stale
    /// row a republish replaced.</param>
    internal static GraphTableRow? LandingRow(string? key, IEnumerable<GraphTableRow> rows, GraphTableRow? current)
    {
        ArgumentNullException.ThrowIfNull(rows);
        GraphTableRow? first = null;
        foreach (GraphTableRow row in rows)
        {
            first ??= row;
            if (key is not null
                ? string.Equals(row.StableKey, key, StringComparison.Ordinal)
                : ReferenceEquals(row, current))
            {
                return row;
            }
        }
        return first;
    }

    private GraphTableRow? LandingRowOf(GraphDocumentViewModel model) =>
        LandingRow(
            model.ViewState.SelectedKey,
            _grid.Grid.Items.OfType<GraphTableRow>(),
            _grid.Grid.CurrentCell.Item as GraphTableRow);

    /// <summary>W7-7 PR 8 (R-10): Term F4's row (<see cref="LandingRow"/>)
    /// as the tri-state a terminal landing needs
    /// (<see cref="AccessibleDataGrid.SeatRow"/>) — the surface's terminal
    /// delivery and its provisional seat both take it. A row that cannot take
    /// the keys yet is NOT YET: a keyed row still being realized is never
    /// passed over for the first row — scrolled to, made current or seated
    /// (OD-12) — and the grid's realization edge re-asks. Silent, under the
    /// syncing guard: nothing writes the key (Term F5).</summary>
    internal LandingSeat SeatProjection()
    {
        if (Model is not { } model)
        {
            return LandingSeat.NotYet;
        }
        bool wasSyncing = _syncingSelection;
        _syncingSelection = true;
        try
        {
            return LandingRowOf(model) is { } row
                ? _grid.SeatRow(candidate => ReferenceEquals(candidate, row)) ?? LandingSeat.NotYet
                : LandingSeat.NotYet;
        }
        finally
        {
            _syncingSelection = wasSyncing;
        }
    }

    /// <summary>Rule F, Terms F4 and F5 — and the grid's own landing (W7-7
    /// PR 4, R-5: a restore token, a publication under the keys): Term F4's
    /// row (<see cref="LandingRow"/>), seated now or once its cell is
    /// realized, SILENTLY — the syncing guard writes no key and the grid posts
    /// no row move, the deferred seat included. An empty grid is its own
    /// stop. False when no realised cell, nor the empty grid, took the keys
    /// now.</summary>
    internal bool FocusProjection()
    {
        if (Model is not { } model)
        {
            return false;
        }
        bool wasSyncing = _syncingSelection;
        _syncingSelection = true;
        try
        {
            return LandingRowOf(model) is { } row
                ? _grid.FocusRowCell(row)
                : _grid.FocusCurrentOrFirstCell();
        }
        finally
        {
            _syncingSelection = wasSyncing;
        }
    }

    /// <summary>Contract A-7: seat the grid on the row whose key equals
    /// the shared selection; with no visible row for it, clear the grid's
    /// currency WITHOUT writing the key.</summary>
    private void Reseat(GraphDocumentViewModel model)
    {
        bool wasSyncing = _syncingSelection;
        _syncingSelection = true;
        try
        {
            string? key = model.ViewState.SelectedKey;
            if (key is null)
            {
                // No shared key: rule F's silent seat wrote none (Term F5) and
                // the wrapper's rebind restored the reader's row by identity.
                // Clearing the currency here stranded the reader on a cell
                // that was no longer current — Enter refused, the readback
                // empty — every time the table re-published under no key
                // (the table journey's finding, TGC-9). A row the republish
                // dropped is the one currency to clear: the wrapper leaves a
                // gone row's stale cell in place, and its old column object
                // would index at -1 on the next seat.
                if (_grid.Grid.CurrentCell.Item is { } item && !_grid.Grid.Items.Contains(item))
                {
                    _grid.Grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo();
                }
                return;
            }
            if (!_grid.SelectRow(row => string.Equals(((GraphTableRow)row).StableKey, key, StringComparison.Ordinal)))
            {
                // No visible row carries the key: clear the grid's currency
                // WITHOUT writing the key (contract A-7).
                _grid.Grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo();
            }
        }
        finally
        {
            _syncingSelection = wasSyncing;
        }
    }

    /// <summary>The three subscriptions this view holds on the document and
    /// the workspace's view state, in ONE place (IPG-12): taken with a model
    /// and on load, dropped on a replacement and on UNLOAD — the document
    /// and the view state outlive the element, so a table left subscribed
    /// after it leaves the tree renders every later publication into a grid
    /// nobody can see, one more of them per split collapse.</summary>
    private void ObserveModel(GraphDocumentViewModel? model)
    {
        // Out of the tree, nothing subscribes — a replacement off-tree used
        // to re-install what Unloaded had dropped (IPG-16).
        if (model is null || _detached || ReferenceEquals(_observed, model))
        {
            return;
        }
        StopObservingModel();
        _observed = model;
        model.PublicationInstalled += OnPublicationInstalled;
        model.PropertyChanged += OnModelPropertyChanged;
        model.ViewState.PropertyChanged += OnViewStateChanged;
        _grid.Announce = model.GridRelaySeam;
        Rebind(model, model.Publication);
    }

    /// <summary>Drop everything the grid holds on a document: the rows, the
    /// bound record and the delegates that captured it (IPG-34). The null
    /// arm's teardown, reachable from the detached replacement too.</summary>
    private void ClearBinding()
    {
        _grid.Announce = _ => { };
        // The rows' names go with them (codex PR 3 round 2).
        _grid.Clear(summary: string.Empty, accessibilityLabel: GridLabel);
        BoundPublication = null;
    }

    private void StopObservingModel(GraphDocumentViewModel? model = null)
    {
        GraphDocumentViewModel? observed = model ?? _observed;
        if (observed is null || !ReferenceEquals(observed, _observed))
        {
            return;
        }
        _observed = null;
        observed.PublicationInstalled -= OnPublicationInstalled;
        observed.PropertyChanged -= OnModelPropertyChanged;
        observed.ViewState.PropertyChanged -= OnViewStateChanged;
    }

    internal bool ObservingForTests => _observed is not null;

    private void OnCurrentRowChanged(object? row)
    {
        if (_syncingSelection || Model is not { } model)
        {
            return;
        }
        if (row is GraphTableRow current)
        {
            // The view holds no write of its own (W6-2 PR B2, Term 15,
            // IGJ-6): the DOCUMENT's guarded selection refuses a retired or
            // unseated document and a key its current snapshot lacks, so a
            // retained view over a closed tab cannot move the workspace's
            // state. The write is the grid's OWN move, so it does not re-seat
            // the grid (codex PR 3 round 8): the re-seat's silent select
            // marked the row announced before the move spoke, and every
            // arrow onto a row posted a cell move — "Note: same" — in place
            // of the row move that names the row (contract A-6).
            _syncingSelection = true;
            try
            {
                _ = model.SelectRow(current.StableKey);
            }
            finally
            {
                _syncingSelection = false;
            }
        }
    }

    private bool OnExternalSort(int columnIndex, bool ascending)
    {
        if (Model is not { } model || columnIndex < 0 || columnIndex >= model.ColumnSpecs.Count)
        {
            return false;
        }
        // A-5's rows-only token through rule Q's one entry (Term Q1): the
        // table view's external sort handler is Request's named caller.
        _ = model.Request(new GraphRequest.Sort(new GraphTableSort(model.ColumnSpecs[columnIndex].Column, ascending)));
        return true;
    }

    /// <summary>The ONE list the grid takes (contract A-8): the union of
    /// the three per-kind vectors in core's order, each action visible
    /// for a row whose kind's vector carries it.</summary>
    private static IReadOnlyList<AccessibleGridRowAction> RowActions(GraphDocumentViewModel model) =>
        model.ActionUnion()
            .Select(spec => new AccessibleGridRowAction
            {
                Name = spec.Title,
                Execute = row => model.Execute(spec.Action, (GraphTableRow)row),
                IsVisible = row => model.ActionAppliesTo(spec.Action, ((GraphTableRow)row).Kind),
                IsEnabled = row => model.IsActionEnabled(spec.Action, (GraphTableRow)row),
                // Plan 47 CB-46: read when the menu is built, so a menu built
                // during a structural change shows the busy reason.
                DisabledReasonFor = _ => model.ActionDisabledReason(spec.Action),
            })
            .ToArray();
}
