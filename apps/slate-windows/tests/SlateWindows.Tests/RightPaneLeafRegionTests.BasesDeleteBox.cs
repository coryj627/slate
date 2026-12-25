// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace SlateWindows.Tests;

/// <summary>#2233: the Queries leaf's two Delete… boxes on the real window, read through the
/// box's own display seam (MainWindow.ShowBasesDeletePrompt): the owner, caption, buttons, image
/// and default result a fact records are the ones the native box is given, and the shell's own
/// confirmation still maps the answer. No is the default, as in the shell's other destructive
/// boxes, so an Enter that reaches the box keeps the query or the dashboard.</summary>
public sealed partial class RightPaneLeafRegionTests
{
    /// <summary>The box is shown once, owned by the shell, YesNo with a warning, and given No as
    /// its default. A box given no default makes its first button, Yes, the default.</summary>
    [Theory]
    [InlineData("saved query")]
    [InlineData("dashboard")]
    public void TheDeleteBoxIsTheShellsWithNoAsItsDefault(string what) => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        using var sidebar = new ShownShellSidebar(host);
        DeleteTarget target = ShowTheDeleteTarget(host, what);
        var shown = new List<(Window Owner, string Text, string Caption, MessageBoxButton Buttons, MessageBoxImage Image, MessageBoxResult Default)>();
        host.Shell.ShowBasesDeletePrompt = (owner, text, caption, buttons, image, defaultResult) =>
        {
            shown.Add((owner, text, caption, buttons, image, defaultResult));
            return MessageBoxResult.No;
        };

        PressDelete(host, target);

        var box = Assert.Single(shown);
        Assert.Same(host.Shell, box.Owner);
        Assert.Equal(target.Question, box.Text);
        Assert.Equal("Slate", box.Caption);
        Assert.Equal(MessageBoxButton.YesNo, box.Buttons);
        Assert.Equal(MessageBoxImage.Warning, box.Image);
        Assert.True(
            box.Default == MessageBoxResult.No,
            $"the {what} delete box is given {box.Default} as its default, so Yes is the default and an Enter in the box deletes");
        Assert.True(target.Listed(), $"premise: the {what} went with the box answered No");
    });

    /// <summary>The box's answer still decides the delete: Yes deletes the query or the
    /// dashboard, and No keeps it. Through the seam's return value, so the shell's own mapping
    /// of the answer runs.</summary>
    [Theory]
    [InlineData("saved query", true)]
    [InlineData("saved query", false)]
    [InlineData("dashboard", true)]
    [InlineData("dashboard", false)]
    public void TheDeleteBoxsAnswerDecidesTheDelete(string what, bool yes) => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        using var sidebar = new ShownShellSidebar(host);
        DeleteTarget target = ShowTheDeleteTarget(host, what);
        int asked = 0;
        host.Shell.ShowBasesDeletePrompt = (_, _, _, _, _, _) =>
        {
            asked++;
            return yes ? MessageBoxResult.Yes : MessageBoxResult.No;
        };
        int republished = 0;
        host.Workspace.BaseQueriesRepublished += () => republished++;

        PressDelete(host, target);

        Assert.Equal(1, asked);
        Assert.Equal(yes ? 1 : 0, republished);
        Assert.True(
            target.Listed() != yes,
            $"the {what} is {(target.Listed() ? "still listed" : "gone")} after the box was answered {(yes ? "Yes" : "No")}");
    });

    /// <summary>What one Delete… deletes: the question its box asks, its button, and whether
    /// the item is still listed.</summary>
    private sealed record DeleteTarget(string Question, Button Delete, Func<bool> Listed);

    /// <summary>A saved query named "All notes" or a dashboard named "Board", shown selected in
    /// the Queries leaf of the real window, with its Delete… button.</summary>
    private static DeleteTarget ShowTheDeleteTarget(ShownShell host, string what)
    {
        if (what is not ("saved query" or "dashboard"))
        {
            throw new ArgumentOutOfRangeException(nameof(what), what, "a saved query or a dashboard");
        }

        if (what == "saved query")
        {
            string query = SaveQueryIn(host.Session, "All notes");
            ListBox queries = ShowTheQueries(host, "QueriesSavedList");
            queries.SelectedItem = host.Workspace.SavedQueries.Single(summary => summary.Id == query);
            queries.UpdateLayout();
            return new(
                "Delete saved query “All notes”?",
                ShownDeleteButton(host, "QueriesDelete"),
                () => host.Workspace.SavedQueries.Any(summary => summary.Id == query));
        }

        string board = host.Session.SaveDashboard("Board", []);
        ListBox boards = ShowTheQueries(host, "QueriesDashboardsList");
        boards.SelectedItem = host.Workspace.Dashboards.Single(summary => summary.Id == board);
        boards.UpdateLayout();
        return new(
            "Delete dashboard “Board”?",
            ShownDeleteButton(host, "QueriesDeleteDashboard"),
            () => host.Workspace.Dashboards.Any(summary => summary.Id == board));
    }

    private static Button ShownDeleteButton(ShownShell host, string automationId) =>
        ShownShell.Descendants(host.Shell).OfType<Button>().First(button =>
            AutomationProperties.GetAutomationId(button) == automationId && button.IsVisible);

    /// <summary>Enter on the Delete… button, which holds the keys, through the real window.</summary>
    private static void PressDelete(ShownShell host, DeleteTarget target)
    {
        Assert.True(target.Delete.IsEnabled && target.Delete.Focus(), "premise: Delete… refused the keys.");
        PressIn(host, Key.Enter);
        host.Settle();
    }
}
