// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Bases;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>#2233: a held Enter on a Bases button that writes or opens a box presses it once.
/// WPF's button clicks on every Enter key-down, the keyboard's repeats included, so each repeat
/// pressed it again: Pin/Unpin toggled the query's pin a repeat, Add group added a row a
/// repeat, Add section added a section a repeat, and Delete… opened its box again once a
/// repeat had answered it. Add condition added a row a repeat too, until #2027 put its press's
/// keys on the new condition's field. The real window, the keys posted through
/// <see cref="HeldKeys"/>.</summary>
public sealed partial class RightPaneLeafRegionTests
{
    /// <summary>Six presses toggle the pin back off, so the query is unpinned when the repeats
    /// press Pin/Unpin; one press pins it.</summary>
    [Fact]
    public void AHeldEnterOnQueriesPinTogglesThePinOnce() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        using var sidebar = new ShownShellSidebar(host);
        string id = SaveQueryIn(host.Session, "All notes");
        ListBox list = ShowTheQueries(host, "QueriesSavedList");
        list.SelectedIndex = 0;
        list.UpdateLayout();
        Button pin = QueriesElement<Button>(host, "QueriesPin");
        TakeTheKeysTo(host, pin, "Pin/Unpin");
        int clicks = 0;
        pin.Click += (_, _) => clicks++;

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 5);
        host.Settle();

        Assert.True(clicks == 1, $"a held Enter pressed Pin/Unpin {clicks} times");
        Assert.Contains(id, host.Workspace.PinnedSavedQueryIdsForTests);
    });

    /// <summary>A guard since #2027: Add condition's press puts the keys on the new condition's
    /// expression field, whose Enter does nothing, so the repeats reach the field and this is
    /// green without the fence. The fence holds a repeat only when no field took the
    /// keys.</summary>
    [Fact]
    public void AHeldEnterOnAddConditionAddsOneCondition() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        host.Workspace.BasesNewQueryCommand.Execute(null);
        host.Settle();
        BaseQueryBuilderViewModel builder = host.Workspace.BaseQueryBuilderSheet
            ?? throw new Xunit.Sdk.XunitException("premise: New query opened no builder");
        Button add = QueriesElement<Button>(host, "BuilderAddCondition");
        TakeTheKeysTo(host, add, "Add condition");
        int rows = builder.ConditionRows.Count;
        int clicks = 0;
        add.Click += (_, _) => clicks++;

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        host.Settle();

        Assert.True(clicks == 1, $"a held Enter pressed Add condition {clicks} times");
        Assert.True(builder.ConditionRows.Count == rows + 1, $"a held Enter added {builder.ConditionRows.Count - rows} conditions");
    });

    /// <summary>Add group adds a group's row to the conditions a press, as Add condition adds a
    /// condition's.</summary>
    [Fact]
    public void AHeldEnterOnAddGroupAddsOneGroup() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        host.Workspace.BasesNewQueryCommand.Execute(null);
        host.Settle();
        BaseQueryBuilderViewModel builder = host.Workspace.BaseQueryBuilderSheet
            ?? throw new Xunit.Sdk.XunitException("premise: New query opened no builder");
        Button add = QueriesElement<Button>(host, "BuilderAddGroup");
        TakeTheKeysTo(host, add, "Add group");
        int rows = builder.ConditionRows.Count;
        int clicks = 0;
        add.Click += (_, _) => clicks++;

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        host.Settle();

        Assert.True(clicks == 1, $"a held Enter pressed Add group {clicks} times");
        Assert.True(builder.ConditionRows.Count == rows + 1, $"a held Enter added {builder.ConditionRows.Count - rows} groups");
    });

    /// <summary>A Delete… button's box opens once for a held Enter. Its default, No, gives the
    /// keys back to Delete…, so a repeat answered the box and the next pressed Delete… again:
    /// the box opened once a repeat. Here the box is its display seam, which answers No at once,
    /// so each repeat at base reached Delete…; the fact shows the fence, and counts the box's
    /// openings.</summary>
    [Theory]
    [InlineData("saved query")]
    [InlineData("dashboard")]
    public void AHeldEnterOnDeleteOpensItsBoxOnce(string what) => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        using var sidebar = new ShownShellSidebar(host);
        DeleteTarget target = ShowTheDeleteTarget(host, what);
        int asked = 0;
        host.Shell.ShowBasesDeletePrompt = (_, _, _, _, _, _) =>
        {
            asked++;
            return System.Windows.MessageBoxResult.No;
        };
        TakeTheKeysTo(host, target.Delete, $"the {what}'s Delete…");

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        host.Settle();

        Assert.True(asked == 1, $"a held Enter opened the {what}'s delete box {asked} times");
        Assert.True(target.Listed(), $"the {what} went with the box answered No");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, target.Delete), $"the keys are on {Describe(Keyboard.FocusedElement)}, not Delete…");
    });

    [Fact]
    public void AHeldEnterOnAddSectionAddsOneSection() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        OpenLists.SeedASavedQuery(host);
        host.Workspace.OpenDashboardEditor(null);
        host.Settle();
        DashboardEditorViewModel editor = host.Workspace.DashboardEditorSheet
            ?? throw new Xunit.Sdk.XunitException("premise: the dashboard editor did not open");
        ComboBox picker = host.Shell.DashboardEditorQueryPicker;
        picker.SelectedItem = picker.Items.OfType<SavedQuerySummary>().First();
        host.Settle();
        Button add = QueriesElement<Button>(host, "DashboardEditorAddSection");
        TakeTheKeysTo(host, add, "Add section");
        int sections = editor.Sections.Count;
        int clicks = 0;
        add.Click += (_, _) => clicks++;

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        host.Settle();

        Assert.True(clicks == 1, $"a held Enter pressed Add section {clicks} times");
        Assert.True(editor.Sections.Count == sections + 1, $"a held Enter added {editor.Sections.Count - sections} sections");
    });

    /// <summary>Plan 47 CB-46, 46-51b (#2190): Save as Saved Query saves a query a press, and
    /// during a change says the wait line a press, so a held Enter presses it once. Red at the
    /// base, where each repeat pressed it again.</summary>
    [Fact]
    public void AHeldEnterOnSaveAsSavedQueryPressesItOnce() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        host.Workspace.BasesNewQueryCommand.Execute(null);
        host.Settle();
        Assert.True(host.Workspace.BaseQueryBuilderSheet is not null, "premise: New query opened no builder");
        host.Shell.BuilderSaveNameBox.Text = "Held";
        Button save = QueriesElement<Button>(host, "BuilderSaveAsSavedQuery");
        TakeTheKeysTo(host, save, "Save as Saved Query");
        int clicks = 0;
        save.Click += (_, _) => clicks++;

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        host.Settle();

        Assert.True(clicks == 1, $"a held Enter pressed Save as Saved Query {clicks} times");
    });

    /// <summary>Update Saved Query, the same: a held Enter presses it once. Red at the base,
    /// where each repeat pressed it again.</summary>
    [Fact]
    public void AHeldEnterOnUpdateSavedQueryPressesItOnce() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        string id = SaveQueryIn(host.Session, "All notes");
        host.Workspace.EditSavedQueryInBuilder(id);
        host.Settle();
        Assert.True(
            host.Workspace.BaseQueryBuilderSheet is { } builder && builder.Context.SavedQueryId == id,
            "premise: the builder does not edit the saved query");
        Button update = QueriesElement<Button>(host, "BuilderUpdateSavedQuery");
        TakeTheKeysTo(host, update, "Update Saved Query");
        int clicks = 0;
        update.Click += (_, _) => clicks++;

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        host.Settle();

        Assert.True(clicks == 1, $"a held Enter pressed Update Saved Query {clicks} times");
    });

    /// <summary>Save to View, the same: a held Enter presses it once. Red at the base, where
    /// each repeat pressed it again.</summary>
    [Fact]
    public void AHeldEnterOnSaveToViewPressesItOnce() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        host.Workspace.OpenPath("Notes.base");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Workspace.ActiveBaseDocument is { State: BaseLoadState.Ready }),
            "premise: Notes.base never loaded");
        host.Workspace.BasesEditViewFiltersCommand.Execute(null);
        host.Settle();
        Assert.True(
            host.Workspace.BaseQueryBuilderSheet is { } builder && builder.Context.ViewPath == "Notes.base",
            "premise: the builder does not edit Notes.base's view");
        Button save = QueriesElement<Button>(host, "BuilderSaveToView");
        TakeTheKeysTo(host, save, "Save to View");
        int clicks = 0;
        save.Click += (_, _) => clicks++;

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        host.Settle();

        Assert.True(clicks == 1, $"a held Enter pressed Save to View {clicks} times");
    });

    /// <summary>The window active and the keys on <paramref name="button"/>, so the posted keys
    /// reach it.</summary>
    private static void TakeTheKeysTo(ShownShell host, Button button, string what)
    {
        _ = host.Shell.Activate();
        host.Settle();
        Assert.True(
            button.IsEnabled && button.Focus() && ReferenceEquals(button, Keyboard.FocusedElement),
            $"keyboard premise: {what} could not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
        host.Settle();
    }
}
