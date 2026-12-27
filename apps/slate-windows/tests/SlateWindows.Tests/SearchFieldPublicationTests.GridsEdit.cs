// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Bases;
using SlateWindows.Grids;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2177): a tab switch commits a base's open cell edit first, as Enter does, into
/// the document it was opened in (the owner, 2026-12-24). On the base, a switch made with the
/// keys in the cell's editor ended the edit as "Edit canceled" as the keys left it, and nothing
/// was written. A close still cancels, as before.
/// </summary>
public sealed partial class SearchFieldPublicationTests
{
    /// <summary>The note whose status the switch facts edit: <see cref="BaseFixture"/> gives it
    /// <c>status: todo</c>.</summary>
    private const string EditedNote = "topic-41.md";

    /// <summary>The note whose count the refusal facts edit (<see cref="CountFixture"/>).</summary>
    private const string CountedNote = "count-2.md";

    private const string ByShowNextTab = "by Show Next Tab";
    private const string ByTheChord = "by the chord from the cell's editor";
    private const string ByUiAutomation = "by UI Automation's select of Other.base's tab";
    private const string ToTheSameBase = "by Show Next Tab to a second tab of the same base";
    private const string ToAnotherGroup = "by a click on another group's tab";

    /// <summary>Notes.base and Other.base open in two tabs of one group, Notes.base active
    /// again, both shown by the one surface.</summary>
    private sealed record BasesTabs(
        WorkspaceGroupViewModel Group,
        BaseSurfaceView Surface,
        BaseDocumentViewModel Notes,
        WorkspaceTabViewModel NotesTab,
        BaseDocumentViewModel Other,
        WorkspaceTabViewModel OtherTab);

    /// <summary>A switch a fact makes: the grid the edit opens in, its document, the switch,
    /// and the premise after it (null when the switch reached its tab, else what went
    /// wrong).</summary>
    private sealed record EditSwitch(
        AccessibleDataGrid Grid,
        BaseDocumentViewModel Edited,
        Action Switch,
        Func<string?> Missed);

    /// <summary>The reader opens a cell edit on topic-41's status in Notes.base, types "doing",
    /// and switches tabs by each route without pressing Enter: to Other.base in the same group
    /// (three routes), to a second tab of Notes.base made by Duplicate Tab, and to another group's
    /// tab. The edit ends, topic-41's status is written as doing, the base says the cell's outcome
    /// once, and nothing says the edit was canceled. On the base the keys leaving the editor ended
    /// the edit as a cancel: "Edit canceled", nothing written.</summary>
    [Theory]
    [InlineData(ByShowNextTab)]
    [InlineData(ByTheChord)]
    [InlineData(ByUiAutomation)]
    [InlineData(ToTheSameBase)]
    [InlineData(ToAnotherGroup)]
    public void TabSwitch_CommitsTheBasesOpenCellEditFirst(string route) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(withStatus: true, withOther: true));
        WindowActivation.Activate(host.Shell);
        EditSwitch arranged = ArrangeTheSwitch(host, route, rows: 60);
        TextBox editor = OpenTheCellEdit(host, arranged.Grid, arranged.Edited, EditedNote, "note.status");
        editor.Text = "doing";
        host.Announced.Clear();

        arranged.Switch();
        host.Settle();
        host.Settle();

        string? missed = arranged.Missed();
        Assert.True(missed is null, missed);
        Assert.False(arranged.Grid.IsEditSessionOpen, $"after the switch ({route}) Notes.base's cell edit is still open");
        SettleUntil(
            host,
            () => host.Read(EditedNote).Contains("status: doing", StringComparison.Ordinal),
            $"after the switch ({route}) {EditedNote}'s status was never written as doing");
        DrainTheBase(host, arranged.Edited);
        SettleUntil(
            host,
            () => host.Announced.Any(IsACellOutcome),
            $"after the switch ({route}) the base never said the cell's outcome");
        var saved = Assert.IsType<A11yEvent.BasesCellSaved>(Assert.Single(host.Announced, IsACellOutcome));
        Assert.Equal("doing", saved.Value);
        Assert.DoesNotContain(host.Announced, e => e is A11yEvent.BasesCellEditCanceled);
    });

    /// <summary>A commit the draft refuses, on each switch: the reader types "many" in count-2's
    /// count, a number column, and switches. The base says core's refusal once, through the
    /// refusal path an Enter takes, so the reader hears why the draft was not kept. The edit is
    /// not opened again, as it is on Enter, since the reader left it; nothing says canceled or
    /// saved, and count-2 is unchanged. On the base the switch said "Edit canceled" and no
    /// refusal.</summary>
    [Theory]
    [InlineData(ByShowNextTab)]
    [InlineData(ByTheChord)]
    [InlineData(ByUiAutomation)]
    [InlineData(ToTheSameBase)]
    [InlineData(ToAnotherGroup)]
    public void TabSwitch_ACommitTheCellRefusesSaysWhyAndLeavesNoEditOpen(string route) => Sta(() =>
    {
        using var host = new ShownShell(CountFixture());
        WindowActivation.Activate(host.Shell);
        EditSwitch arranged = ArrangeTheSwitch(host, route, rows: 3);
        BasesColumn count = arranged.Edited.Result!.Columns.Single(column => column.Id == "note.count");
        Assert.True(
            count.ValueKind is "number" or "integer",
            $"premise: Notes.base's count column is of kind {count.ValueKind}, which refuses no draft");
        string before = host.Read(CountedNote);
        TextBox editor = OpenTheCellEdit(host, arranged.Grid, arranged.Edited, CountedNote, "note.count");
        editor.Text = "many";
        host.Announced.Clear();

        arranged.Switch();
        host.Settle();
        host.Settle();

        string? missed = arranged.Missed();
        Assert.True(missed is null, missed);
        Assert.False(arranged.Grid.IsEditSessionOpen, $"after the switch ({route}) Notes.base's refused cell edit is open");
        DrainTheBase(host, arranged.Edited);
        _ = Assert.Single(host.Announced, e => e is A11yEvent.BasesCellMustBeFiniteNumber or A11yEvent.BasesCellMustBeWholeNumber);
        Assert.DoesNotContain(host.Announced, e => e is A11yEvent.BasesCellEditCanceled || IsACellOutcome(e));
        Assert.Equal(before, host.Read(CountedNote));
    });

    /// <summary>A guard: closing the active base tab with a cell edit open is no switch, so it
    /// commits nothing. The edit ends as on the base, as the keys leave it: "Edit canceled" once,
    /// no outcome, and topic-41 unchanged.</summary>
    [Fact]
    public void TabClose_CancelsTheBasesOpenCellEditAsBefore() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(withStatus: true, withOther: true));
        WindowActivation.Activate(host.Shell);
        BasesTabs tabs = OpenNotesThenOther(host, rows: 60);
        AccessibleDataGrid grid = tabs.Surface.GridForTests;
        string before = host.Read(EditedNote);
        TextBox editor = OpenTheCellEdit(host, grid, tabs.Notes, EditedNote, "note.status");
        editor.Text = "doing";
        host.Announced.Clear();

        host.Workspace.CloseActiveTabCommand.Execute(null);
        host.Settle();
        host.Settle();

        Assert.True(
            !tabs.Group.Tabs.Contains(tabs.NotesTab) && ReferenceEquals(tabs.Group.ActiveTab, tabs.OtherTab),
            $"premise: the close left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not Other.base, with Notes.base's tab gone");
        Assert.False(grid.IsEditSessionOpen, "after the close Notes.base's cell edit is still open");
        DrainTheBase(host, tabs.Other);
        _ = Assert.Single(host.Announced, e => e is A11yEvent.BasesCellEditCanceled);
        Assert.DoesNotContain(host.Announced, IsACellOutcome);
        Assert.Equal(before, host.Read(EditedNote));
    });

    private static bool IsACellOutcome(A11yEvent e) =>
        e is A11yEvent.BasesCellSaved or A11yEvent.BasesCellCleared or A11yEvent.BasesCellRowNoLongerMatches;

    /// <summary>Three notes with a whole-number <c>count</c>, Notes.base showing each note's
    /// name and count, and Other.base showing only the name.</summary>
    private static (string Path, string Text)[] CountFixture()
    {
        const string table = "filters: 'file.ext == \"md\"'\nviews:\n  - type: table\n    name: Main\n    order:\n      - file.name\n";
        return
        [
            .. Enumerable.Range(1, 3).Select(index => ($"count-{index}.md", $"---\ncount: {index}\n---\n\n# Count {index}\n")),
            ("Notes.base", table + "      - note.count\n"),
            ("Other.base", table),
        ];
    }

    /// <summary>The tabs and the switch for <paramref name="route"/>, each base showing
    /// <paramref name="rows"/> rows, the edit's base active in its group.</summary>
    private static EditSwitch ArrangeTheSwitch(ShownShell host, string route, int rows)
    {
        switch (route)
        {
            case ToTheSameBase:
                {
                    (BaseSurfaceView surface, BaseDocumentViewModel notes) = OpenTheBase(host, rows);
                    WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
                    WorkspaceTabViewModel first = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");
                    host.Workspace.DuplicateTabCommand.Execute(null);
                    host.Settle();
                    host.Settle();
                    WorkspaceTabViewModel second = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active after Duplicate Tab");
                    Assert.True(
                        !ReferenceEquals(second, first) && ReferenceEquals(second.Base, notes),
                        "premise: Duplicate Tab made no second tab on Notes.base's document");
                    host.Workspace.PreviousTabCommand.Execute(null);
                    host.Settle();
                    host.Settle();
                    Assert.True(
                        ReferenceEquals(group.ActiveTab, first) && ReferenceEquals(surface.Tab, first) && ReferenceEquals(surface.Model, notes),
                        "premise: Show Previous Tab did not bring the first tab of Notes.base back in the same surface");
                    DrainTheBase(host, notes);
                    return new EditSwitch(
                        surface.GridForTests,
                        notes,
                        () => host.Workspace.NextTabCommand.Execute(null),
                        () => ReferenceEquals(group.ActiveTab, second) && ReferenceEquals(surface.Tab, second) && ReferenceEquals(surface.Model, notes)
                            ? null
                            : "premise: Show Next Tab did not show the second tab of Notes.base in the same surface");
                }

            case ToAnotherGroup:
                {
                    (BaseSurfaceView surface, BaseDocumentViewModel notes) = OpenTheBase(host, rows);
                    WorkspaceGroupViewModel first = host.Workspace.ActiveGroup;
                    host.Workspace.SplitRightCommand.Execute(null);
                    host.Settle();
                    host.Settle();
                    WorkspaceGroupViewModel other = host.Workspace.ActiveGroup;
                    Assert.False(ReferenceEquals(other, first), "premise: Split Right made no second group");
                    WorkspaceTabViewModel otherTab = Assert.Single(other.Tabs);
                    Assert.True(otherTab.IsBase, $"premise: the second group shows {otherTab.Path}, not the base");
                    DrainTheBase(host, notes);
                    return new EditSwitch(
                        surface.GridForTests,
                        notes,
                        () => Click(HeaderOf(host, otherTab)),
                        () => Keyboard.FocusedElement is DependencyObject focused
                            && Above<TabControl>(focused) is { } control
                            && control.Items.Contains(otherTab)
                                ? null
                                : $"premise: the click left the keys on {Describe(Keyboard.FocusedElement)}, not in the second group");
                }

            default:
                {
                    BasesTabs tabs = OpenNotesThenOther(host, rows);
                    Action change = route switch
                    {
                        ByShowNextTab => () => host.Workspace.NextTabCommand.Execute(null),
                        ByTheChord => () => PressThroughTheWindow(host, Key.OemCloseBrackets, ModifierKeys.Control | ModifierKeys.Shift),
                        ByUiAutomation => () => SelectByUiAutomation(host, tabs.OtherTab),
                        _ => throw new ArgumentOutOfRangeException(nameof(route), route, "no such route"),
                    };
                    return new EditSwitch(
                        tabs.Surface.GridForTests,
                        tabs.Notes,
                        change,
                        () => ReferenceEquals(tabs.Group.ActiveTab, tabs.OtherTab) && ReferenceEquals(tabs.Surface.Model, tabs.Other)
                            ? null
                            : $"premise: the switch ({route}) left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not Other.base in the same surface");
                }
        }
    }

    /// <summary>UI Automation's Select of <paramref name="tab"/>'s item, through its tab
    /// control's peer, in process.</summary>
    private static void SelectByUiAutomation(ShownShell host, WorkspaceTabViewModel tab)
    {
        TabControl control = Assert.Single(Descendants<TabControl>(host.Shell), candidate => candidate.Items.Contains(tab));
        ItemAutomationPeer item = Assert.Single(
            UIElementAutomationPeer.CreatePeerForElement(control).GetChildren()?.OfType<ItemAutomationPeer>() ?? [],
            child => ReferenceEquals(child.Item, tab));
        Assert.IsAssignableFrom<ISelectionItemProvider>(item.GetPattern(PatternInterface.SelectionItem)).Select();
    }

    /// <summary>Notes.base opened, Other.base opened in a new tab of the same group, both
    /// showing <paramref name="rows"/> rows in the one surface, then Notes.base active again by
    /// Show Previous Tab.</summary>
    private static BasesTabs OpenNotesThenOther(ShownShell host, int rows)
    {
        (BaseSurfaceView surface, BaseDocumentViewModel notes) = OpenTheBase(host, rows);
        AccessibleDataGrid grid = surface.GridForTests;
        WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
        WorkspaceTabViewModel notesTab = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");
        host.Workspace.OpenPath("Other.base", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel otherTab = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active after Other.base opened");
        BaseDocumentViewModel other = Assert.IsType<BaseDocumentViewModel>(otherTab.Base);
        Assert.False(ReferenceEquals(other, notes), "premise: Other.base opened on Notes.base's document");
        SettleUntil(
            host,
            () => ReferenceEquals(surface.Model, other) && other.State == BaseLoadState.Ready && grid.Grid.Items.Count == rows,
            $"premise: Other.base never showed its {rows} rows in the same surface");
        DrainTheBase(host, other);
        host.Workspace.PreviousTabCommand.Execute(null);
        host.Settle();
        host.Settle();
        Assert.True(
            ReferenceEquals(group.ActiveTab, notesTab) && ReferenceEquals(surface.Model, notes),
            "premise: Show Previous Tab did not bring Notes.base back in the same surface");
        DrainTheBase(host, notes);
        return new BasesTabs(group, surface, notes, notesTab, other, otherTab);
    }

    /// <summary>The reader on <paramref name="path"/>'s row opens the cell edit in the column
    /// <paramref name="columnId"/>, and the keys are in its editor.</summary>
    private static TextBox OpenTheCellEdit(ShownShell host, AccessibleDataGrid grid, BaseDocumentViewModel model, string path, string columnId)
    {
        SeatTheReaderOn(host, grid, model, path);
        object row = grid.CurrentRowForTests() ?? throw new InvalidOperationException($"premise: the grid has no current row on {path}");
        int column = Array.FindIndex(model.Result!.Columns, candidate => candidate.Id == columnId);
        Assert.True(column >= 0 && grid.BeginEditAt(row, column), $"premise: the grid refused to edit {path}'s {columnId}");
        host.Settle();
        host.Settle();
        TextBox editor = Assert.IsAssignableFrom<TextBox>(Keyboard.FocusedElement);
        Assert.True(grid.Grid.IsAncestorOf(editor), "premise: the keys are in a text box outside the grid, not in the cell's editor");
        Assert.True(grid.IsEditSessionOpen, $"premise: no edit is open on {path}'s {columnId}");
        return editor;
    }
}
