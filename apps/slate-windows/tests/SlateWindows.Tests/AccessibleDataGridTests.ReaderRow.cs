// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Controls;
using SlateWindows.Grids;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-35b (#2070), the lead's D1: the reader's row a caller names for one bind.
/// </summary>
public sealed partial class AccessibleDataGridTests
{
    /// <summary>
    /// Plan 47 CB-35b (#2070), the lead's D1: a bind that names the reader's row with
    /// <c>readerRow</c> restores the reader's cell on that row, in the column at the index the
    /// current cell's column had before the bind; a <c>readerRow</c> that matches none of the rows
    /// restores no row; and with no <c>readerRow</c> the restore goes by the key the grid held, as
    /// before. None of the three says anything. The limit: each case seats a current cell in the
    /// second column before the bind, so the fact reads only a grid that had a current column.
    /// With none (WPF's grid drops it whenever the keys leave the grid, #2158) the restore
    /// returns before it reads <c>readerRow</c> and restores no row
    /// (<c>AccessibleDataGrid.RestoreReaderPosition</c>); this fact does not read that case. A
    /// surface that binds a different document names that
    /// document's own row, so the row the grid held for the last document is never carried into
    /// the next.
    /// </summary>
    [Theory]
    [InlineData("a named row")]
    [InlineData("a name that matches no row")]
    [InlineData("no name")]
    public void ABindRestoresTheRowItsCallerNamesInTheReadersColumn(string readerRow)
    {
        RunSta(() =>
        {
            var announced = new List<A11yEvent>();
            var grid = new AccessibleDataGrid { Announce = announced.Add };
            IReadOnlyList<object> first = FreshWidgets();
            grid.Bind(WidgetColumns(), first, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity);
            grid.Grid.CurrentCell = new DataGridCellInfo(first[1], grid.Grid.Columns[1]);
            announced.Clear();

            IReadOnlyList<object> next = FreshWidgets();
            Func<object, bool>? named = readerRow switch
            {
                "a named row" => row => ((Widget)row).Id == "three",
                "a name that matches no row" => _ => false,
                _ => null,
            };
            grid.Bind(
                WidgetColumns(), next, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity, readerRow: named);

            switch (readerRow)
            {
                case "a named row":
                    Assert.Same(next[2], grid.Grid.CurrentCell.Item);
                    Assert.Same(grid.Grid.Columns[1], grid.Grid.CurrentCell.Column);
                    break;
                case "a name that matches no row":
                    Assert.False(grid.Grid.CurrentCell.IsValid);
                    Assert.Empty(grid.Grid.SelectedCells);
                    break;
                default:
                    Assert.Same(next[1], grid.Grid.CurrentCell.Item);
                    Assert.Same(grid.Grid.Columns[1], grid.Grid.CurrentCell.Column);
                    break;
            }

            Assert.Empty(announced);
        });
    }

    /// <summary>
    /// Plan 47 CB-35b (#2070), the lead's fix (C) for R3-1 with D1: where the host keeps the
    /// reader's column per document (<c>KeepTheReadersColumn</c>), each move of the current cell
    /// to a column records that column as the shown document's, and the current cell's drop
    /// records nothing. A bind that names the reader's row of a new document restores it in the
    /// column that document's own record names, else in the first, never at the index the last
    /// document's current column had, so the restore records nothing of the last document's
    /// column as the new document's. The last document keeps its own record, and nothing is
    /// said.
    /// </summary>
    [Theory]
    [InlineData("a document with no record")]
    [InlineData("a document whose record names the second column")]
    public void ABindOfANewDocumentRestoresInThatDocumentsOwnColumn(string next)
    {
        RunSta(() =>
        {
            var announced = new List<A11yEvent>();
            var grid = new AccessibleDataGrid { Announce = announced.Add };
            var records = new Dictionary<string, (string Header, int Index)?>(StringComparer.Ordinal)
            {
                ["last"] = null,
                ["new"] = next == "a document with no record" ? null : ("Note", 1),
            };
            string shown = "last";
            grid.KeepTheReadersColumn(() => records[shown], column => records[shown] = column);
            IReadOnlyList<object> first = FreshWidgets();
            grid.Bind(WidgetColumns(), first, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity);
            grid.Grid.CurrentCell = new DataGridCellInfo(first[1], grid.Grid.Columns[1]);
            Assert.Equal<(string Header, int Index)?>(("Note", 1), records["last"]);
            grid.Grid.CurrentCell = new DataGridCellInfo();
            Assert.Equal<(string Header, int Index)?>(("Note", 1), records["last"]);
            grid.Grid.CurrentCell = new DataGridCellInfo(first[1], grid.Grid.Columns[1]);
            announced.Clear();

            shown = "new";
            IReadOnlyList<object> rows = FreshWidgets();
            grid.Bind(
                WidgetColumns(), rows, "3 rows.", "Widgets", rowKey: RowKey, rowAutomationName: Identity,
                readerRow: row => ((Widget)row).Id == "three");

            int expected = next == "a document with no record" ? 0 : 1;
            Assert.Same(rows[2], grid.Grid.CurrentCell.Item);
            Assert.Same(grid.Grid.Columns[expected], grid.Grid.CurrentCell.Column);
            Assert.Equal<(string Header, int Index)?>((expected == 0 ? "Id" : "Note", expected), records["new"]);
            Assert.Equal<(string Header, int Index)?>(("Note", 1), records["last"]);
            Assert.Empty(announced);
        });
    }
}
