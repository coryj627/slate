// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// #2087: no row peer or cell peer under the graph table names the row's record
/// ("GraphTableRow { ... }", "Column Display Index"). A cell the reader holds
/// keeps its name while a re-bind of the publication it shows runs under the
/// keys; a republish under the keys leaves every row and cell the table shows
/// named; and the Reveal hands the keys on from a table cell whose row and cell
/// still read their names. Every row is shown in these facts: a cell of a row
/// that is not shown reads its record, and stays outside them.
/// </summary>
public sealed partial class GraphTableTests
{
    /// <summary>Whether a peer's name is the record's: WPF's text for a cell it
    /// cannot find, or the record's own text.</summary>
    private static bool ReadsTheRecord(string name) =>
        name.Contains("GraphTableRow {", StringComparison.Ordinal)
        || name.Contains("Column Display Index", StringComparison.Ordinal);

    /// <summary>The keys on <paramref name="row"/>'s cell, put there as a
    /// landing puts them, and that cell.</summary>
    private static DataGridCell KeysOnRowCell(GraphTableView view, GraphTableRow row)
    {
        Assert.True(view.GridForTests.FocusRowCell(row), "premise: the row's cell refused the keys");
        PumpedDispatcher.Drain();
        Assert.True(
            Keyboard.FocusedElement is DataGridCell { DataContext: var item } && ReferenceEquals(item, row),
            "premise: the keys are not on the row's cell");
        return (DataGridCell)Keyboard.FocusedElement;
    }

    /// <summary>The row peer and the cell peer a client holds for the focused
    /// <paramref name="cell"/>, read as UIA reads the table.</summary>
    private static (DataGridItemAutomationPeer Row, DataGridCellItemAutomationPeer Cell) HeldTablePeers(
        GraphTableView view, DataGridCell cell)
    {
        var table = (DataGridAutomationPeer)UIElementAutomationPeer.CreatePeerForElement(view.GridForTests.Grid);
        table.ResetChildrenCache();
        DataGridItemAutomationPeer row = Assert.Single(
            table.GetChildren().OfType<DataGridItemAutomationPeer>(),
            peer => ReferenceEquals(peer.Item, cell.DataContext));
        string name = AutomationProperties.GetName(cell);
        DataGridCellItemAutomationPeer held = Assert.Single(
            (row.GetChildren() ?? []).OfType<DataGridCellItemAutomationPeer>(),
            peer => peer.GetName() == name);
        return (row, held);
    }

    /// <summary>The names of every row peer and cell peer the table has now,
    /// read afresh as UIA reads it, and whether every row is shown.</summary>
    private static (List<string> Names, bool AllShown) TablePeerNames(GraphTableView view)
    {
        DataGrid grid = view.GridForTests.Grid;
        var table = (DataGridAutomationPeer)UIElementAutomationPeer.CreatePeerForElement(grid);
        table.ResetChildrenCache();
        var names = new List<string>();
        bool allShown = true;
        foreach (DataGridItemAutomationPeer row in (table.GetChildren() ?? []).OfType<DataGridItemAutomationPeer>())
        {
            allShown &= grid.ItemContainerGenerator.ContainerFromItem(row.Item) is not null;
            names.Add(row.GetName());
            names.AddRange((row.GetChildren() ?? []).OfType<DataGridCellItemAutomationPeer>().Select(cell => cell.GetName()));
        }
        return (names, allShown);
    }

    /// <summary>No name in <paramref name="read"/> is the record's. Every row is
    /// shown: a cell of a row that is not shown reads its record, as WPF finds
    /// no cell for it.</summary>
    private static void AssertNoTablePeerReadsTheRecord((List<string> Names, bool AllShown) read, string when)
    {
        Assert.True(read.Names.Count > 0, $"premise: {when}, the table has no rows");
        Assert.True(read.AllShown, $"premise: {when}, a row is not shown, and its cells would read its record");
        string? record = read.Names.FirstOrDefault(ReadsTheRecord);
        Assert.True(record is null, $"{when}, a row or a cell reads {record}");
    }

    /// <summary>A verbosity change re-binds the publication the table shows
    /// (C-9's re-label) while the keys are on a cell. The cell peer the reader
    /// holds is made for that row and that column; the bind keeps the columns,
    /// so it finds its cell again and reads its header and value. On a bind that
    /// built new columns it read "Item: GraphTableRow { ... }, Column Display
    /// Index: -1". The rows' reset under the kept columns, with the keys on a
    /// cell, posts no line.</summary>
    [Fact]
    public void AHeldCellKeepsItsNameWhenARelabelRebindsTheTableUnderTheKeys()
    {
        RunSta(() =>
        {
            using var host = new Host(3, "graph-held-cell-relabel");
            GraphDocumentViewModel document = host.Open();
            var view = new GraphTableView { Model = document };
            using HostedWindow window = HostInWindow(view);
            view.GridForTests.Grid.UpdateLayout();
            DataGridCell focused = KeysOnRowCell(view, document.Publication.Rows[1]);
            (DataGridItemAutomationPeer heldRow, DataGridCellItemAutomationPeer heldCell) = HeldTablePeers(view, focused);
            string before = heldCell.GetName();
            Assert.False(ReadsTheRecord(before), $"premise: the held cell reads {before} before the bind");
            GraphPublication publication = document.Publication;
            document.AnnouncerForTests.FlushForTests();
            int lines = host.GraphLines.Count;

            host.Workspace.GraphPreferences.SetVerbosityCommand.Execute("terse");
            view.GridForTests.Grid.UpdateLayout();
            PumpedDispatcher.Drain();

            Assert.True(
                ReferenceEquals(publication, document.Publication),
                "premise: the re-label installed a new publication, so the rows are new records");
            Assert.True(
                host.GraphLines.Count == lines,
                $"the re-label under the keys posted {string.Join(" | ", host.GraphLines.Skip(lines))}");
            string after = heldCell.GetName();
            Assert.False(ReadsTheRecord(after), $"the held cell reads {after} after the re-label");
            Assert.Equal(before, after);
            string row = heldRow.GetName();
            Assert.False(ReadsTheRecord(row), $"the held row reads {row} after the re-label");
            AssertNoTablePeerReadsTheRecord(TablePeerNames(view), "after the re-label");
        });
    }

    /// <summary>A republish under the keys: a sort the table hands to core
    /// installs a new publication, new records in a new order, while the keys are
    /// on a cell. Every row and cell the table shows then reads its name, and the
    /// table's columns are the ones it had, the column set being the same. A cell
    /// peer held from before stays outside this fact: it is made for a record the
    /// new publication replaced, which no column can find.</summary>
    [Fact]
    public void ARepublishUnderTheKeysLeavesNoRowOrCellReadingTheRecord()
    {
        RunSta(() =>
        {
            using var host = new Host(3, "graph-names-republish");
            GraphDocumentViewModel document = host.Open();
            var view = new GraphTableView { Model = document };
            using HostedWindow window = HostInWindow(view);
            DataGrid grid = view.GridForTests.Grid;
            grid.UpdateLayout();
            _ = KeysOnRowCell(view, document.Publication.Rows[1]);
            GraphPublication publication = document.Publication;
            DataGridColumn[] columns = [.. grid.Columns];
            bool ascending = !(publication.AcceptedSort.Column == GraphTableColumn.Note && publication.AcceptedSort.Ascending);

            Assert.True(
                document.Request(new GraphRequest.Sort(new GraphTableSort(GraphTableColumn.Note, ascending))),
                "premise: the table's sort was refused");
            host.Settle(document);
            grid.UpdateLayout();
            PumpedDispatcher.Drain();

            Assert.False(
                ReferenceEquals(publication, document.Publication),
                "premise: the sort installed no new publication");
            AssertNoTablePeerReadsTheRecord(TablePeerNames(view), "after the republish");
            Assert.True(columns.SequenceEqual(grid.Columns), "the republish of the same column set built new columns");
        });
    }

    /// <summary>The Reveal from the table, read at its hand-off. The row action
    /// runs as the row menu's Click runs it, once the menu has given the keys back
    /// to the cell it opened from. At the hand-off to the files sidebar the keys
    /// are still on that cell, and the held row and cell, and every row and cell
    /// the table has, read their names. After the hand-off the sidebar's open
    /// switches the pane's tab and the table is cleared; that is outside this
    /// fact.</summary>
    [Fact]
    public void TheRevealHandsTheKeysOnFromACellThatReadsItsName()
    {
        RunSta(() =>
        {
            using var host = new Host(3, "graph-names-reveal");
            GraphDocumentViewModel document = host.Open();
            var view = new GraphTableView { Model = document };
            using HostedWindow window = HostInWindow(view);
            view.GridForTests.Grid.UpdateLayout();
            GraphTableRow row = document.Publication.Rows.First(candidate => candidate.Path is not null);
            DataGridCell focused = KeysOnRowCell(view, row);
            (DataGridItemAutomationPeer heldRow, DataGridCellItemAutomationPeer heldCell) = HeldTablePeers(view, focused);
            var handOffs = new List<(string Path, bool KeysOnTheCell, string Row, string Cell, (List<string> Names, bool AllShown) Table)>();
            host.Workspace.GraphRevealInSidebar = path => handOffs.Add((
                path,
                ReferenceEquals(Keyboard.FocusedElement, focused),
                heldRow.GetName(),
                heldCell.GetName(),
                TablePeerNames(view)));

            document.Execute(GraphRowAction.Reveal, row);
            PumpedDispatcher.Drain();

            (string Path, bool KeysOnTheCell, string Row, string Cell, (List<string> Names, bool AllShown) Table) handOff =
                Assert.Single(handOffs);
            Assert.Equal(row.Path, handOff.Path);
            Assert.True(handOff.KeysOnTheCell, "premise: the keys were not on the table's cell at the hand-off");
            Assert.False(ReadsTheRecord(handOff.Row), $"the held row read {handOff.Row} at the hand-off");
            Assert.False(ReadsTheRecord(handOff.Cell), $"the held cell read {handOff.Cell} at the hand-off");
            AssertNoTablePeerReadsTheRecord(handOff.Table, "at the hand-off");
        });
    }
}
