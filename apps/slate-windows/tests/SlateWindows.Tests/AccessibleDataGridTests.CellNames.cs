// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using SlateWindows.Grids;

namespace SlateWindows.Tests;

/// <summary>
/// #2087, the grid half: a bind of the column set the grid already shows keeps
/// its columns, so a cell peer a client holds across the bind still finds its
/// cell and reads "Header: value" in its place, not the row's record and a
/// display index of -1. A kept column is the column a fresh bind builds, and a
/// bind of another column set still builds its columns afresh.
/// </summary>
public sealed partial class AccessibleDataGridTests
{
    /// <summary>A column model as every host builds one for each bind, new each
    /// time: its cells read "header cells id".</summary>
    private static AccessibleGridColumn KeptSetColumn(
        string header,
        string cells = "of",
        bool rowHeader = false,
        bool sorts = false,
        bool sortsInCore = false,
        string? hint = null) =>
        new()
        {
            Header = header,
            Cell = row => $"{header} {cells} {((Widget)row).Id}",
            IsRowHeader = rowHeader,
            Sort = sorts
                ? Comparer<object>.Create((x, y) => string.CompareOrdinal(((Widget)x).Id, ((Widget)y).Id))
                : null,
            IsExternallySortable = sortsInCore,
            AccessibilityHint = hint is null ? null : _ => hint,
        };

    /// <summary>The cell item peer a client holds for <paramref name="row"/>'s
    /// cell named <paramref name="name"/>, read as UIA reads the grid: the grid's
    /// rows, then the row's cells.</summary>
    private static DataGridCellItemAutomationPeer HeldCellPeer(AccessibleDataGrid grid, object row, string name)
    {
        var table = (DataGridAutomationPeer)UIElementAutomationPeer.CreatePeerForElement(grid.Grid);
        table.ResetChildrenCache();
        DataGridItemAutomationPeer rowPeer = Assert.Single(
            table.GetChildren().OfType<DataGridItemAutomationPeer>(),
            peer => ReferenceEquals(peer.Item, row));
        return Assert.Single(
            (rowPeer.GetChildren() ?? []).OfType<DataGridCellItemAutomationPeer>(),
            peer => peer.GetName() == name);
    }

    /// <summary>The cell peer a client holds (a screen reader's focused cell) is
    /// made for its row and its column. A bind of the same rows under the same
    /// column set, each model built afresh as every host builds them, keeps the
    /// column, so the held peer finds its cell again once the row is shown: it
    /// reads "Note: note for two", in the second row and the second column. On a
    /// bind that built new columns it read the row's type and "Column Display
    /// Index: -1".</summary>
    [Fact]
    public void AHeldCellReadsItsHeaderAndValueAfterABindOfTheSameColumns()
    {
        RunSta(() =>
        {
            var grid = new AccessibleDataGrid();
            IReadOnlyList<object> rows = FreshWidgets();
            grid.Bind(WidgetColumns(), rows, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity);
            GridRowNames.Hosted(grid, () =>
            {
                DataGridColumn note = grid.Grid.Columns[1];
                DataGridCellItemAutomationPeer held = HeldCellPeer(grid, rows[1], "Note: note for two");

                grid.Bind(WidgetColumns(), rows, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity);
                grid.Grid.UpdateLayout();

                Assert.True(
                    grid.Grid.ItemContainerGenerator.ContainerFromItem(rows[1]) is not null,
                    "premise: the second row is not shown after the bind, so no cell of it can be found");
                string name = held.GetName();
                Assert.Equal("Note: note for two", name);
                Assert.Same(note, grid.Grid.Columns[1]);
                Assert.Equal(1, note.DisplayIndex);
                var place = (IGridItemProvider)held.GetPattern(PatternInterface.GridItem);
                Assert.Equal(1, place.Row);
                Assert.Equal(1, place.Column);
            });
        });
    }

    /// <summary>The set both binds of the parity fact give, its cells and its hint
    /// written with <paramref name="cells"/>.</summary>
    private static IReadOnlyList<AccessibleGridColumn> ParitySet(string cells) =>
    [
        KeptSetColumn("Id", cells, rowHeader: true, sorts: true),
        KeptSetColumn("Note", cells, hint: $"{cells} hint"),
    ];

    /// <summary>Which of the properties a bind leaves unset hold a value set on
    /// the column itself.</summary>
    private static IEnumerable<string> SetOnTheColumn(DataGridColumn column) =>
        new (string Name, DependencyProperty Property)[]
        {
            ("sort mark", DataGridColumn.SortDirectionProperty),
            ("width", DataGridColumn.WidthProperty),
            ("read-only", DataGridColumn.IsReadOnlyProperty),
            ("cell style", DataGridColumn.CellStyleProperty),
            ("name", AutomationProperties.NameProperty),
        }
        .Where(entry => column.ReadLocalValue(entry.Property) != DependencyProperty.UnsetValue)
        .Select(entry => entry.Name);

    /// <summary>Every property that holds a value set on the column itself, by
    /// owner and name, its order left out: a property a host, the reader or WPF
    /// sets on a column after a bind shows here.</summary>
    private static string LocalValueNames(DataGridColumn column)
    {
        var names = new List<string>();
        LocalValueEnumerator local = column.GetLocalValueEnumerator();
        while (local.MoveNext())
        {
            DependencyProperty property = local.Current.Property;
            if (property != DataGridColumn.DisplayIndexProperty)
            {
                names.Add($"{property.OwnerType.Name}.{property.Name}");
            }
        }
        names.Sort(StringComparer.Ordinal);
        return string.Join(", ", names);
    }

    /// <summary>What a bind gives a column and what it leaves unset, in one line,
    /// with the cell it generates for <paramref name="row"/>.</summary>
    private static string ColumnFacts(DataGridColumn column, object row)
    {
        var built = Assert.IsType<AccessibleGridTextColumn>(column);
        var cell = new DataGridCell();
        var text = Assert.IsType<TextBlock>(built.TestGenerateElement(cell, row));
        return string.Join(
            "; ",
            $"header {Assert.IsType<GridHeaderText>(built.Header).Text}",
            $"cell index {built.ColumnIndex}",
            $"member {built.SortMemberPath}",
            $"binding {built.Binding?.ToString() ?? "none"}",
            $"sorts {built.CanUserSort}",
            $"sort mark {built.SortDirection?.ToString() ?? "none"}",
            $"order {built.DisplayIndex}",
            $"width {built.Width.UnitType} {built.Width.Value}",
            $"read-only {built.IsReadOnly}",
            $"cell style {built.CellStyle?.ToString() ?? "none"}",
            $"name '{AutomationProperties.GetName(built)}'",
            $"set on the column [{string.Join(", ", SetOnTheColumn(built))}]",
            $"set locally [{LocalValueNames(built)}]",
            $"text {text.Text}",
            $"cell name {AutomationProperties.GetName(cell)}",
            $"hint {AutomationProperties.GetHelpText(cell)}");
    }

    /// <summary>A kept column is the column a fresh bind builds: what the bind
    /// gives a column (its header, its cell index and member path, whether it
    /// sorts), what it leaves unset (a sort mark, a width, an order, a read-only
    /// flag, a cell style, a name), every property set on the column itself, and
    /// the cells it generates from the new models. Between the binds the columns
    /// carry a sort mark no sort restores, a width and an order the reader
    /// dragged, and a flag, a style and a name set on a column. Both grids are
    /// shown and laid out, so WPF measures their columns as it does for a
    /// reader.</summary>
    [Fact]
    public void AKeptColumnIsTheColumnAFreshBindBuilds()
    {
        RunSta(() =>
        {
            IReadOnlyList<object> rows = FreshWidgets();
            var kept = new AccessibleDataGrid();
            kept.Bind(ParitySet("old"), rows, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity);
            GridRowNames.Hosted(kept, () =>
            {
                DataGridColumn[] before = [.. kept.Grid.Columns];
                before[0].SortDirection = ListSortDirection.Descending;
                before[1].Width = new DataGridLength(200);
                before[1].DisplayIndex = 0;
                before[1].IsReadOnly = true;
                before[1].CellStyle = new Style(typeof(DataGridCell));
                AutomationProperties.SetName(before[1], "a name set on the column");
                kept.Grid.UpdateLayout();
                Assert.True(
                    before[0].DisplayIndex == 1 && before[1].DisplayIndex == 0,
                    "premise: the order the reader dragged did not put the second column first");

                kept.Bind(ParitySet("new"), rows, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity);
                kept.Grid.UpdateLayout();
                var fresh = new AccessibleDataGrid();
                fresh.Bind(ParitySet("new"), rows, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity);
                GridRowNames.Hosted(fresh, () =>
                {
                    Assert.True(
                        before.SequenceEqual(kept.Grid.Columns),
                        "the bind of the same column set built new columns, so a cell peer a client held lost its cell");
                    Assert.Equal(
                        fresh.Grid.Columns.Select(column => ColumnFacts(column, rows[1])),
                        kept.Grid.Columns.Select(column => ColumnFacts(column, rows[1])));
                });
            });
        });
    }

    /// <summary>A bind of another column set builds its columns afresh. No column
    /// of the last set stays when a header changes, when the row header, a
    /// comparator or a sort in core moves, when the set grows, or when its columns
    /// change places: the headers alone do not make a set the same.</summary>
    [Fact]
    public void ABindOfAnotherColumnSetBuildsItsColumnsAfresh()
    {
        RunSta(() =>
        {
            IReadOnlyList<object> rows = FreshWidgets();
            var changes = new (string Change, AccessibleGridColumn[] Next)[]
            {
                ("a header", new[] { KeptSetColumn("Id", rowHeader: true), KeptSetColumn("Remark") }),
                ("the row header", new[] { KeptSetColumn("Id"), KeptSetColumn("Note", rowHeader: true) }),
                ("a comparator", new[] { KeptSetColumn("Id", rowHeader: true, sorts: true), KeptSetColumn("Note") }),
                ("a sort in core", new[] { KeptSetColumn("Id", rowHeader: true), KeptSetColumn("Note", sortsInCore: true) }),
                ("the count", new[] { KeptSetColumn("Id", rowHeader: true), KeptSetColumn("Note"), KeptSetColumn("Extra") }),
                ("the order", new[] { KeptSetColumn("Note"), KeptSetColumn("Id", rowHeader: true) }),
            };
            foreach ((string change, AccessibleGridColumn[] next) in changes)
            {
                var grid = new AccessibleDataGrid { ExternalSortHandler = (_, _) => true };
                grid.Bind(
                    [KeptSetColumn("Id", rowHeader: true), KeptSetColumn("Note")],
                    rows,
                    "3 rows.",
                    "Widgets",
                    rowKey: RowKey,
                    rowAutomationName: Identity);
                DataGridColumn[] before = [.. grid.Grid.Columns];
                Assert.True(before.Length == 2, $"premise: the first bind built {before.Length} columns, not 2");

                grid.Bind(next, rows, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity);

                DataGridColumn? stayed = before.FirstOrDefault(column => grid.Grid.Columns.Contains(column));
                Assert.True(stayed is null, $"a bind that changed {change} kept a column of the last set");
                Assert.Equal(
                    next.Select(column => column.Header),
                    grid.Grid.Columns.Select(column => Assert.IsType<GridHeaderText>(column.Header).Text));
            }
        });
    }

    /// <summary>A landing on a cell that has no container yet waits for it. It is
    /// made while the grid shows the bind it was asked in, and not once the grid
    /// is bound again: the reader's place is then the new bind's, and a landing
    /// from before would move it back. Both binds give the same rows and the same
    /// column set, so the columns are kept and only the bind can end the wait.
    /// The grid is in no window, so no cell can take the keys at once.</summary>
    [Theory]
    [InlineData("the grid's", false)]
    [InlineData("the grid's", true)]
    [InlineData("a row's", false)]
    [InlineData("a row's", true)]
    public void ALandingThatWaitsForItsCellEndsWhenTheGridIsBoundAgain(string landing, bool boundAgain)
    {
        RunSta(() =>
        {
            var grid = new AccessibleDataGrid();
            IReadOnlyList<object> rows = FreshWidgets();
            void Bind() =>
                grid.Bind(WidgetColumns(), rows, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity);
            Bind();
            DataGridColumn first = grid.Grid.Columns[0];
            if (landing == "a row's")
            {
                grid.SeatRowCellLater(rows[0]);
            }
            else
            {
                Assert.False(grid.FocusCurrentOrFirstCell(), "premise: a grid in no window took the keys");
            }

            if (boundAgain)
            {
                Bind();
                Assert.True(ReferenceEquals(first, grid.Grid.Columns[0]), "premise: the bind built new columns");
            }
            Assert.True(grid.SelectRow(row => ReferenceEquals(row, rows[2])), "premise: the third row is not bound");
            PumpedDispatcher.Drain();

            Assert.Same(boundAgain ? rows[2] : rows[0], grid.Grid.CurrentCell.Item);
        });
    }
}
