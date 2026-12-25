// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;

namespace SlateWindows.Tests;

/// <summary>Plan 47 CB-46, PR 46-85: a command that shows a right-pane leaf puts the reader in
/// the leaf, not on the rail, run from the command palette as by its own route. The leaf shows
/// through a trigger, and it has no stop to land on until a layout pass has settled that.
/// Nothing else lays the window out first: the palette's list did as it emptied, until a closed
/// palette kept its rows (#2239). So these facts lay nothing out themselves once the command
/// runs.</summary>
public sealed class PaletteLeafRevealTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData("Show History Panel", "history", true, true)]
    [InlineData("Show History Panel", "history", true, false)]
    [InlineData("Show History Panel", "history", false, true)]
    [InlineData("Tasks Review", "tasksReview", true, true)]
    [InlineData("Tasks Review", "tasksReview", true, false)]
    [InlineData("Tasks Review", "tasksReview", false, true)]
    [InlineData("Show Connections", "connections", true, true)]
    [InlineData("Show Connections", "connections", true, false)]
    [InlineData("Show Connections", "connections", false, true)]
    public void ACommandThatShowsALeafPutsTheKeysInIt(string command, string leaf, bool fromThePalette, bool paneShown) => StaThread.RunPumped(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n\n- [ ] a task\n\n[[b]]\n"), ("b.md", "# B\n"));
        host.RelayFocusBoundaries();
        host.Workspace.OpenPath("a.md");
        host.Workspace.IsRightPaneVisible = paneShown;
        host.Settle();
        Assert.True(host.Workspace.ActiveLeaf?.Id != leaf, $"premise: {leaf} was already the shown leaf");

        if (fromThePalette)
        {
            CommandPaletteViewModel palette = host.Lifecycle.Palette;
            palette.Open();
            host.Settle();
            palette.Query = command;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => palette.SelectedRow?.Label == command, Bound),
                $"premise: the palette selected {palette.SelectedRow?.Label ?? "nothing"}, not {command}");
            Assert.True(
                ReferenceEquals(host.Shell.CommandPaletteSearchTextBox, Keyboard.FocusedElement),
                $"premise: the keys are on {Keyboard.FocusedElement}, not in the palette's field");
            palette.InvokeSelected();
        }
        else
        {
            Run(host.Workspace, leaf);
        }

        PumpedDispatcher.Drain();

        Assert.Equal(leaf, host.Workspace.ActiveLeaf?.Id);
        var keys = Keyboard.FocusedElement as DependencyObject;
        Assert.True(
            host.Shell.RightPaneLeafHost.IsKeyboardFocusWithin && !host.Shell.RightPaneRailStrip.IsKeyboardFocusWithin,
            $"{command} left the keys on {(keys is null ? "nothing" : $"{AutomationProperties.GetAutomationId(keys)} ({keys})")}, not in the {leaf} leaf");
    });

    private static void Run(WorkspaceViewModel workspace, string leaf)
    {
        switch (leaf)
        {
            case "history":
                workspace.ShowHistoryPanel();
                break;
            case "tasksReview":
                workspace.OpenTasksReview();
                break;
            default:
                workspace.ShowConnections();
                break;
        }
    }
}
