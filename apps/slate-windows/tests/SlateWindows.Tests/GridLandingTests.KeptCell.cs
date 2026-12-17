// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Grids;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-35b (#2070), the lead's (c''): the NotYet arm's seat, at the grid's own level. The
/// one shell route known to reach it forces it with the same bare template
/// (<c>SearchFieldPublicationTests.TabLanding_AClickOnTheBaseTabSeatsTheKeptRowOnceItsCellCanBeRealized</c>,
/// the red team's R2-6); every other shell landing seen lays the grid out before it asks for a
/// cell.
/// </summary>
public sealed partial class GridLandingTests
{
    /// <summary>A landing on a row whose cell cannot take the keys yet is NOT YET
    /// (<c>SeatRowCell</c>): the keys stay where they were, and the grid's current cell goes to
    /// that row, silently. A seat armed while the keys are there (<c>SeatRowCellLater</c>) puts
    /// them on that row's cell once it can be realized, silently, and that cell is the only cell
    /// to take them. The limit: the cell cannot be realized here only because the grid's template
    /// is a bare Border with no rows presenter, as in
    /// <see cref="AnUnrealizableCellIsNeverLandedOnTheBareGrid"/>, and the theme's template then
    /// comes back. The fact does not read the surface's records, which arm the seat once the
    /// landing WPF chose holds the keys; the shell facts' records read the surface's NotYet
    /// count.</summary>
    [Fact]
    public void ARowCellNotYetRealizedIsSeatedOnceItIs() => RunSta(() =>
    {
        var announced = new List<A11yEvent>();
        List<object> rows = [.. Enumerable.Range(0, 60).Select(index => (object)new Row($"topic-{index:D2}"))];
        AccessibleDataGrid grid = BoundGrid(rows, announced);
        object kept = rows[45];
        grid.Grid.Template = new ControlTemplate(typeof(DataGrid)) { VisualTree = new FrameworkElementFactory(typeof(Border)) };
        using Hosted host = Host(grid);
        Assert.True(host.Above.Focus(), "premise: the button above the grid refused the keys");
        Assert.True(grid.Grid.ItemContainerGenerator.ContainerFromItem(kept) is null, "premise: the kept row has a container");
        host.RecordFocus();
        announced.Clear();

        LandingSeat seat = grid.SeatRowCell(kept);

        Assert.True(seat == LandingSeat.NotYet, $"premise: the seat was {seat}, not NotYet, while the kept row's cell could not be realized");
        Assert.True(
            ReferenceEquals(Keyboard.FocusedElement, host.Above),
            $"the NotYet seat moved the keys to {Keyboard.FocusedElement}");
        Assert.Same(kept, grid.Grid.CurrentCell.Item);
        grid.SeatRowCellLater(kept);
        grid.Grid.ClearValue(Control.TemplateProperty);
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => Keyboard.FocusedElement is DataGridCell { DataContext: var row } && ReferenceEquals(row, kept),
                TimeSpan.FromSeconds(5)),
            $"the deferred seat never reached the kept row's cell; the keys are on {Keyboard.FocusedElement}");
        DataGridCell[] cells = [.. host.FocusChanges.OfType<DataGridCell>()];
        Assert.True(
            cells.Length == 1 && ReferenceEquals(cells[0].DataContext, kept),
            $"the keys went to {cells.Length} cells: {string.Join(", ", cells.Select(cell => cell.DataContext))}");
        Assert.DoesNotContain(announced, line => line is A11yEvent.GridRowMoved or A11yEvent.GridCellMoved);
    });
}
