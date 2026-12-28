// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using SlateWindows.Bases;
using SlateWindows.Grids;
using SlateWindows.Reading;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2177): a tab switch commits a base's open cell edit first, as Enter does, into
/// the document it was opened in (the owner, 2026-12-24). On the base, a switch made with the
/// keys in the cell's editor ended the edit as "Edit canceled" as the keys left it, and nothing
/// was written. A close still cancels, as before, and so does every other way the view that
/// holds the edit leaves the window's tree; on the base each of those threw.
/// </summary>
public sealed partial class SearchFieldPublicationTests
{
    /// <summary>The note whose status the switch facts edit: <see cref="BaseFixture"/> gives it
    /// <c>status: todo</c>.</summary>
    private const string EditedNote = "topic-41.md";

    /// <summary>The note whose count the refusal facts edit (<see cref="CountFixture"/>).</summary>
    private const string CountedNote = "count-2.md";

    /// <summary>The note the link fact shows in reading mode in a second group, one link added to
    /// its text.</summary>
    private const string LinkedNote = "topic-00.md";

    private const string ByShowNextTab = "by Show Next Tab";
    private const string ByTheChord = "by the chord from the cell's editor";
    private const string ByUiAutomation = "by UI Automation's select of Other.base's tab";
    private const string ToTheSameBase = "by Show Next Tab to a second tab of the same base";
    private const string ToAnotherGroup = "by a click on another group's tab";

    private const string ByTheStripsClose = "by the close of its tab from the strip";
    private const string ByClosePane = "by Close Pane";
    private const string BySplitRight = "by Split Right";
    private const string ByTheSplitCollapsing = "by the other group's last tab closed from the strip";
    private const string ByTheWelcomeSwap = "by the swap to the welcome view that a vault's close ends with";

    private const string ItsOwnTabsClose = "its own tab's close button";
    private const string ACloseInItsPane = "the close button of another tab in its pane";
    private const string ACloseInAnotherPane = "the close button of another pane's only tab";

    /// <summary>Notes.base and Other.base open in two tabs of one group, Notes.base active
    /// again, both shown by the one surface.</summary>
    private sealed record BasesTabs(
        WorkspaceGroupViewModel Group,
        BaseSurfaceView Surface,
        BaseDocumentViewModel Notes,
        WorkspaceTabViewModel NotesTab,
        BaseDocumentViewModel Other,
        WorkspaceTabViewModel OtherTab);

    /// <summary>A switch, or a way out of the window's tree, that a fact makes: the grid the
    /// edit opens in, its document, the action, and the premise after it (null when the action
    /// did what it is named for, else what went wrong).</summary>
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
        TheDraftIsWritten(host, $"after the switch ({route})");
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

    /// <summary>A publication that lands while the edit is open is held until the edit ends, and
    /// the click on another group's tab lets it go as WPF ends the edit itself. The draft is still
    /// written once, to topic-41 and no other note, and the base says the outcome once. The row
    /// the commit writes is read before the held render replaces the rows; read after it, the row
    /// is an item that is no row, and the commit throws.</summary>
    [Fact]
    public void TabSwitch_ToAnotherGroupWithAPublicationHeldWritesTheDraftOnceToItsNote() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(withStatus: true, withOther: true));
        WindowActivation.Activate(host.Shell);
        EditSwitch arranged = ArrangeTheSwitch(host, ToAnotherGroup, rows: 60);
        TextBox editor = OpenTheCellEdit(host, arranged.Grid, arranged.Edited, EditedNote, "note.status");
        editor.Text = "doing";
        HoldAPublication(host, arranged.Grid, arranged.Edited, editor);
        host.Announced.Clear();

        arranged.Switch();
        host.Settle();
        host.Settle();

        string? missed = arranged.Missed();
        Assert.True(missed is null, missed);
        Assert.False(arranged.Grid.IsEditSessionOpen, "after the click Notes.base's cell edit is still open");
        TheDraftIsWritten(host, "after the click");
        DrainTheBase(host, arranged.Edited);
        SettleUntil(host, () => host.Announced.Any(IsACellOutcome), "after the click the base never said the cell's outcome");
        var saved = Assert.IsType<A11yEvent.BasesCellSaved>(Assert.Single(host.Announced, IsACellOutcome));
        Assert.Equal("doing", saved.Value);
        Assert.DoesNotContain(host.Announced, e => e is A11yEvent.BasesCellEditCanceled);
        string[] doing =
        [
            .. Directory.EnumerateFiles(host.Root, "*.md", SearchOption.TopDirectoryOnly)
                .Select(file => Path.GetFileName(file))
                .Where(note => host.Read(note).Contains("status: doing", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal),
        ];
        Assert.Equal(new[] { EditedNote }, doing);
    });

    /// <summary>A switch to a link in another group's reading view: the reader opens a cell edit on
    /// topic-41's status in Notes.base, types "doing", and gives the keys to the link in topic-00's
    /// reading view in the second group. A link is a content element, not a visual, and it sits in
    /// that group's content, so the keys there are a switch, as a click on that group's tab is:
    /// topic-41's status is written as doing once, the base says the saved value once, and nothing
    /// says the edit was canceled. On the base the walk from the keys took visuals only, the link
    /// counted as no switch, and the edit was canceled.</summary>
    [Fact]
    public void TabSwitch_ToALinkInAnotherGroupsReadingViewWritesTheDraftOnce() => Sta(() =>
    {
        using var host = new ShownShell(
        [
            .. BaseFixture(withStatus: true).Select(file => file.Path == LinkedNote
                ? (file.Path, file.Text + "\nA line with [a link](https://example.com/) in it.\n")
                : file),
        ]);
        WindowActivation.Activate(host.Shell);
        (_, BaseDocumentViewModel notes) = OpenTheBase(host, 60);
        WorkspaceGroupViewModel first = host.Workspace.ActiveGroup;
        WorkspaceTabViewModel notesTab = first.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");
        _ = SplitTheBaseRight(host, first);
        WorkspaceGroupViewModel second = host.Workspace.ActiveGroup;
        host.Workspace.OpenPath(LinkedNote);
        host.Settle();
        host.Workspace.ToggleReadingModeCommand.Execute(null);
        host.Settle();
        host.Settle();
        WorkspaceTabViewModel noteTab = second.ActiveTab ?? throw new InvalidOperationException("premise: the second group has no active tab");
        Assert.True(
            noteTab.Path == LinkedNote && noteTab.IsReadingMode,
            $"premise: the second group shows {noteTab.Path}, not {LinkedNote} in reading mode");
        SettleUntil(host, () => TheLinkShown(host) is not null, $"premise: {LinkedNote}'s reading view never showed its link");
        BaseSurfaceView surface = TheSurfaceShowing(host, notesTab, notes, 60);
        HandTheKeysTo(host, surface);
        AccessibleDataGrid grid = surface.GridForTests;
        TextBox editor = OpenTheCellEdit(host, grid, notes, EditedNote, "note.status");
        editor.Text = "doing";
        Hyperlink link = TheLinkShown(host) ?? throw new InvalidOperationException($"premise: {LinkedNote}'s reading view shows no link");
        host.Announced.Clear();

        bool took = link.Focus();
        host.Settle();
        host.Settle();

        Assert.True(
            took && Keyboard.FocusedElement is DependencyObject focused && Above<TabControl>(focused) is { } control && control.Items.Contains(noteTab),
            $"premise: the link refused the keys, or they went on to {Describe(Keyboard.FocusedElement)}, not into the second group");
        Assert.False(grid.IsEditSessionOpen, "after the link took the keys Notes.base's cell edit is still open");
        TheDraftIsWritten(host, "after the link took the keys");
        DrainTheBase(host, notes);
        SettleUntil(host, () => host.Announced.Any(IsACellOutcome), "after the link took the keys the base never said the cell's outcome");
        var saved = Assert.IsType<A11yEvent.BasesCellSaved>(Assert.Single(host.Announced, IsACellOutcome));
        Assert.Equal("doing", saved.Value);
        Assert.DoesNotContain(host.Announced, e => e is A11yEvent.BasesCellEditCanceled);
    });

    /// <summary>A publication held for the open edit, then Escape in the cell's editor: the edit
    /// ends as a cancel, "Edit canceled" once, topic-41 unchanged, and the held render runs once
    /// WPF has finished its own ending, so the grid shows the publication's rows. The render ran
    /// inside WPF's ending before, cleared the grid's columns under the cell WPF was canceling,
    /// and WPF went on with a cell that had no row.</summary>
    [Fact]
    public void CellEdit_EscapeWithAPublicationHeldCancelsAndRendersAfter() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(withStatus: true));
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel notes) = OpenTheBase(host, 60);
        AccessibleDataGrid grid = surface.GridForTests;
        string before = host.Read(EditedNote);
        TextBox editor = OpenTheCellEdit(host, grid, notes, EditedNote, "note.status");
        editor.Text = "doing";
        object held = HoldAPublication(host, grid, notes, editor);
        host.Announced.Clear();

        PressThroughTheWindow(host, Key.Escape, ModifierKeys.None);
        host.Settle();
        host.Settle();

        Assert.False(grid.IsEditSessionOpen, "after Escape Notes.base's cell edit is still open");
        Assert.True(
            grid.Grid.Items.Count == 60 && !grid.Grid.Items.Cast<object>().Any(row => ReferenceEquals(row, held)),
            "after Escape the grid still shows the rows from before the held publication");
        DrainTheBase(host, notes);
        _ = Assert.Single(host.Announced, e => e is A11yEvent.BasesCellEditCanceled);
        Assert.DoesNotContain(host.Announced, IsACellOutcome);
        Assert.Equal(before, host.Read(EditedNote));
    });

    /// <summary>A guard: closing the active base tab with a cell edit open is no switch, so it
    /// commits nothing. The edit ends as on the base, as the keys leave it: "Edit canceled" once,
    /// no outcome, and topic-41 unchanged. On the base the close threw as WPF rebuilt the cell
    /// that was still editing.</summary>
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

    /// <summary>Every other way the view that holds the edit leaves the window's tree. On the base
    /// each threw as WPF rebuilt the cell that was still editing for an item that is no row, and
    /// nothing in the app catches that. Each ends the edit as the close does: "Edit canceled"
    /// once, no outcome, and topic-41 unchanged.</summary>
    [Theory]
    [InlineData(ByTheStripsClose)]
    [InlineData(ByClosePane)]
    [InlineData(BySplitRight)]
    [InlineData(ByTheSplitCollapsing)]
    [InlineData(ByTheWelcomeSwap)]
    public void LeavingTheTree_CancelsTheBasesOpenCellEditWithNothingThrown(string way) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(withStatus: true, withOther: true));
        WindowActivation.Activate(host.Shell);
        EditSwitch arranged = ArrangeTheWayOut(host, way);
        string before = host.Read(EditedNote);
        TextBox editor = OpenTheCellEdit(host, arranged.Grid, arranged.Edited, EditedNote, "note.status");
        editor.Text = "doing";
        host.Announced.Clear();

        arranged.Switch();
        host.Settle();
        host.Settle();

        _ = PumpedDispatcher.PumpUntil(() => arranged.Missed() is null, TimeSpan.FromSeconds(5));
        string? missed = arranged.Missed();
        Assert.True(missed is null, missed);
        SettleUntil(host, () => !arranged.Grid.IsEditSessionOpen, $"after the way out ({way}) Notes.base's cell edit is still open");
        DrainTheBase(host, arranged.Edited);
        _ = Assert.Single(host.Announced, e => e is A11yEvent.BasesCellEditCanceled);
        Assert.DoesNotContain(host.Announced, IsACellOutcome);
        Assert.Equal(before, host.Read(EditedNote));
    });

    /// <summary>The same with the surface's tab gone first, while the TabControl still lists it:
    /// WPF lets the two go one after the other as the view leaves, and a run on another machine
    /// had them in this order. A surface left with no tab is no tab switch: "Edit canceled" once,
    /// no outcome, and topic-41 unchanged. Before the surface looked at the tab that follows, it
    /// took this for a switch and saved the draft.</summary>
    [Theory]
    [InlineData(ByClosePane)]
    [InlineData(BySplitRight)]
    [InlineData(ByTheSplitCollapsing)]
    [InlineData(ByTheWelcomeSwap)]
    public void LeavingTheTree_CancelsTheOpenCellEditThoughTheTabGoesFirst(string way) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(withStatus: true, withOther: true));
        WindowActivation.Activate(host.Shell);
        EditSwitch arranged = ArrangeTheWayOut(host, way);
        BaseSurfaceView surface = TheSurfaceOf(arranged.Grid);
        string before = host.Read(EditedNote);
        TextBox editor = OpenTheCellEdit(host, arranged.Grid, arranged.Edited, EditedNote, "note.status");
        editor.Text = "doing";
        host.Announced.Clear();
        WorkspaceTabViewModel tab = surface.Tab ?? throw new InvalidOperationException("premise: the surface shows no tab");

        surface.DataContext = null;
        Assert.True(
            surface.Tab is null && host.Workspace.Groups.Any(group => group.Tabs.Contains(tab)),
            "premise: the surface kept its tab, or the group let it go too");
        arranged.Switch();
        host.Settle();
        host.Settle();

        _ = PumpedDispatcher.PumpUntil(() => arranged.Missed() is null, TimeSpan.FromSeconds(5));
        string? missed = arranged.Missed();
        Assert.True(missed is null, missed);
        SettleUntil(host, () => !arranged.Grid.IsEditSessionOpen, $"after the way out ({way}) Notes.base's cell edit is still open");
        DrainTheBase(host, arranged.Edited);
        _ = Assert.Single(host.Announced, e => e is A11yEvent.BasesCellEditCanceled);
        Assert.DoesNotContain(host.Announced, IsACellOutcome);
        Assert.Equal(before, host.Read(EditedNote));
    });

    /// <summary>The surface that shows <paramref name="grid"/>.</summary>
    private static BaseSurfaceView TheSurfaceOf(AccessibleDataGrid grid)
    {
        DependencyObject? node = grid;
        while (node is not null and not BaseSurfaceView)
        {
            node = System.Windows.Media.VisualTreeHelper.GetParent(node);
        }

        return Assert.IsType<BaseSurfaceView>(node);
    }

    /// <summary>A tab's close button sits inside the tab, takes the keys on the press, and its
    /// click closes after that. The keys leave the cell's editor for the button, WPF ends the edit
    /// itself, and that ending is no tab switch: the edit is canceled as on main, "Edit canceled"
    /// once, and topic-41 unchanged, whichever tab the button closes. The base's tab stays open
    /// and active when the closed tab is another one.</summary>
    [Theory]
    [InlineData(ItsOwnTabsClose)]
    [InlineData(ACloseInItsPane)]
    [InlineData(ACloseInAnotherPane)]
    public void CloseButton_CancelsTheBasesOpenCellEditAsOnMain(string button) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(withStatus: true, withOther: true));
        WindowActivation.Activate(host.Shell);
        (EditSwitch arranged, WorkspaceTabViewModel closed, BaseDocumentViewModel left) = ArrangeTheCloseButton(host, button);
        string before = host.Read(EditedNote);
        TextBox editor = OpenTheCellEdit(host, arranged.Grid, arranged.Edited, EditedNote, "note.status");
        editor.Text = "doing";
        Button close = Assert.Single(Descendants<Button>(HeaderOf(host, closed)));
        host.Announced.Clear();

        PressTheButton(host, close);
        host.Settle();
        host.Settle();

        string? missed = arranged.Missed();
        Assert.True(missed is null, missed);
        Assert.False(arranged.Grid.IsEditSessionOpen, $"after a press on {button} Notes.base's cell edit is still open");
        DrainTheBase(host, left);
        _ = Assert.Single(host.Announced, e => e is A11yEvent.BasesCellEditCanceled);
        Assert.DoesNotContain(host.Announced, IsACellOutcome);
        Assert.Equal(before, host.Read(EditedNote));
    });

    /// <summary>The base's own column reader, asked for a cell WPF makes for an item that is
    /// no row (what it hands a cell it rebuilds as the view leaves the window's tree), answers
    /// nothing and throws nothing. It cast every item to a row before.</summary>
    [Fact]
    public void ACellMadeForAnItemThatIsNoRowShowsNothing() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(withStatus: true));
        (BaseSurfaceView surface, _) = OpenTheBase(host, 60);
        AccessibleGridTextColumn[] columns = [.. surface.GridForTests.Grid.Columns.OfType<AccessibleGridTextColumn>()];
        Assert.True(columns.Length > 0, "premise: Notes.base shows no text columns");
        foreach (AccessibleGridTextColumn column in columns)
        {
            var text = Assert.IsType<TextBlock>(column.TestGenerateElement(new DataGridCell(), BindingOperations.DisconnectedSource));
            Assert.Equal(string.Empty, text.Text);
        }
    });

    private static bool IsACellOutcome(A11yEvent e) =>
        e is A11yEvent.BasesCellSaved or A11yEvent.BasesCellCleared or A11yEvent.BasesCellRowNoLongerMatches;

    /// <summary>A Refresh of <paramref name="model"/> published while the edit in
    /// <paramref name="grid"/> is open: the surface holds its render until the edit ends, so the
    /// grid keeps its rows and the keys stay in <paramref name="editor"/>. Answers a row the grid
    /// showed before the publication.</summary>
    private static object HoldAPublication(ShownShell host, AccessibleDataGrid grid, BaseDocumentViewModel model, TextBox editor)
    {
        object held = grid.Grid.Items[0];
        int published = 0;
        model.ResultPublished += (_, _) => published++;
        model.Refresh();
        SettleUntil(host, () => published > 0, "premise: the Refresh never published while the edit was open");
        Assert.True(
            grid.IsEditSessionOpen && ReferenceEquals(Keyboard.FocusedElement, editor),
            $"premise: the publication ended the edit, or left the keys on {Describe(Keyboard.FocusedElement)}");
        Assert.True(
            grid.Grid.Items.Cast<object>().Any(row => ReferenceEquals(row, held)),
            "premise: the publication rendered under the open edit");
        return held;
    }

    /// <summary>The first link in the shown reading view, once it shows one.</summary>
    private static Hyperlink? TheLinkShown(ShownShell host) =>
        Descendants<ReadingSurface>(host.Shell).FirstOrDefault(surface => surface.IsVisible) is { } reading
            ? LinksIn(reading.Document).FirstOrDefault()
            : null;

    /// <summary>The links under <paramref name="root"/> in the logical tree, in document
    /// order.</summary>
    private static IEnumerable<Hyperlink> LinksIn(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is Hyperlink link)
            {
                yield return link;
            }

            if (child is DependencyObject nested)
            {
                foreach (Hyperlink inner in LinksIn(nested))
                {
                    yield return inner;
                }
            }
        }
    }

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
                    (_, BaseDocumentViewModel notes) = OpenTheBase(host, rows);
                    WorkspaceGroupViewModel first = host.Workspace.ActiveGroup;
                    WorkspaceTabViewModel notesTab = first.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");
                    WorkspaceTabViewModel otherTab = SplitTheBaseRight(host, first);
                    // The split lays the panes out again: the surface that showed Notes.base
                    // before it left the window, and a new one shows the first group's tab. The
                    // keys are in the second group's, so they are brought back first.
                    BaseSurfaceView surface = TheSurfaceShowing(host, notesTab, notes, rows);
                    HandTheKeysTo(host, surface);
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

    /// <summary>The grid the edit opens in for <paramref name="way"/>, its document, the way
    /// out, and the premise after it: the view that held the edit is out of the window.</summary>
    private static EditSwitch ArrangeTheWayOut(ShownShell host, string way)
    {
        const int rows = 60;
        switch (way)
        {
            case ByTheStripsClose:
                {
                    BasesTabs tabs = OpenNotesThenOther(host, rows);
                    return new EditSwitch(
                        tabs.Surface.GridForTests,
                        tabs.Notes,
                        () => _ = host.Workspace.CloseTabFromTheStrip(tabs.NotesTab),
                        () => !tabs.Group.Tabs.Contains(tabs.NotesTab) && ReferenceEquals(tabs.Group.ActiveTab, tabs.OtherTab)
                            ? null
                            : $"premise: the strip's close left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not Other.base, with Notes.base's tab gone");
                }

            case ByClosePane:
                {
                    (_, BaseDocumentViewModel notes) = OpenTheBase(host, rows);
                    WorkspaceGroupViewModel first = host.Workspace.ActiveGroup;
                    WorkspaceTabViewModel otherTab = SplitTheBaseRight(host, first);
                    WorkspaceGroupViewModel other = host.Workspace.ActiveGroup;
                    BaseSurfaceView surface = TheSurfaceShowing(host, otherTab, notes, rows);
                    HandTheKeysTo(host, surface);
                    return new EditSwitch(
                        surface.GridForTests,
                        notes,
                        () => host.Workspace.ClosePaneCommand.Execute(null),
                        () => host.Workspace.Groups.Count == 1 && !host.Workspace.Groups.Contains(other) && !surface.IsLoaded
                            ? null
                            : $"premise: Close Pane left {host.Workspace.Groups.Count} groups, or the second group's surface in the window");
                }

            case BySplitRight:
                {
                    (BaseSurfaceView surface, BaseDocumentViewModel notes) = OpenTheBase(host, rows);
                    return new EditSwitch(
                        surface.GridForTests,
                        notes,
                        () => host.Workspace.SplitRightCommand.Execute(null),
                        () => host.Workspace.Groups.Count == 2 && !surface.IsLoaded
                            ? null
                            : $"premise: Split Right left {host.Workspace.Groups.Count} groups, or the surface that held the edit in the window");
                }

            case ByTheSplitCollapsing:
                {
                    (_, BaseDocumentViewModel notes) = OpenTheBase(host, rows);
                    WorkspaceGroupViewModel first = host.Workspace.ActiveGroup;
                    WorkspaceTabViewModel notesTab = first.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");
                    WorkspaceTabViewModel otherTab = SplitTheBaseRight(host, first);
                    BaseSurfaceView surface = TheSurfaceShowing(host, notesTab, notes, rows);
                    HandTheKeysTo(host, surface);
                    return new EditSwitch(
                        surface.GridForTests,
                        notes,
                        () => _ = host.Workspace.CloseTabFromTheStrip(otherTab),
                        () => host.Workspace.Groups.Count == 1 && !surface.IsLoaded
                            ? null
                            : $"premise: closing the second group's last tab left {host.Workspace.Groups.Count} groups, or the first group's surface in the window");
                }

            case ByTheWelcomeSwap:
                {
                    (BaseSurfaceView surface, BaseDocumentViewModel notes) = OpenTheBase(host, rows);
                    return new EditSwitch(
                        surface.GridForTests,
                        notes,
                        host.ShowWelcomeWithoutAWorkspace,
                        () => host.Lifecycle.Workspace is null && !surface.IsLoaded
                            ? null
                            : "premise: the swap left the workspace, or the surface that held the edit, in the window");
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(way), way, "no such way out");
        }
    }

    /// <summary>The grid the edit opens in for <paramref name="button"/>, its document, the premise
    /// after the press (the fact presses the close button itself, so the action is empty), the
    /// tab whose close button is pressed, and the base still open after the close.</summary>
    private static (EditSwitch Arranged, WorkspaceTabViewModel Closed, BaseDocumentViewModel Left) ArrangeTheCloseButton(ShownShell host, string button)
    {
        const int rows = 60;
        switch (button)
        {
            case ItsOwnTabsClose:
                {
                    BasesTabs tabs = OpenNotesThenOther(host, rows);
                    return (new EditSwitch(
                        tabs.Surface.GridForTests,
                        tabs.Notes,
                        () => { },
                        () => !tabs.Group.Tabs.Contains(tabs.NotesTab) && ReferenceEquals(tabs.Group.ActiveTab, tabs.OtherTab)
                            ? null
                            : $"premise: the press left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not Other.base, with Notes.base's tab gone"),
                        tabs.NotesTab,
                        tabs.Other);
                }

            case ACloseInItsPane:
                {
                    BasesTabs tabs = OpenNotesThenOther(host, rows);
                    return (new EditSwitch(
                        tabs.Surface.GridForTests,
                        tabs.Notes,
                        () => { },
                        () => !tabs.Group.Tabs.Contains(tabs.OtherTab)
                            && ReferenceEquals(tabs.Group.ActiveTab, tabs.NotesTab)
                            && ReferenceEquals(tabs.Surface.Model, tabs.Notes)
                                ? null
                                : $"premise: the press left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not Notes.base, or Other.base's tab open"),
                        tabs.OtherTab,
                        tabs.Notes);
                }

            case ACloseInAnotherPane:
                {
                    (_, BaseDocumentViewModel notes) = OpenTheBase(host, rows);
                    WorkspaceGroupViewModel first = host.Workspace.ActiveGroup;
                    WorkspaceTabViewModel notesTab = first.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");
                    WorkspaceTabViewModel otherTab = SplitTheBaseRight(host, first);
                    BaseSurfaceView surface = TheSurfaceShowing(host, notesTab, notes, rows);
                    HandTheKeysTo(host, surface);
                    return (new EditSwitch(
                        surface.GridForTests,
                        notes,
                        () => { },
                        () => host.Workspace.Groups.Count == 1 && host.Workspace.Groups.Single().Tabs.Contains(notesTab)
                            ? null
                            : $"premise: the press left {host.Workspace.Groups.Count} groups, or Notes.base's tab closed"),
                        otherTab,
                        notes);
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(button), button, "no such close button");
        }
    }

    /// <summary>A press on <paramref name="button"/> as a pointer makes it: the keys go to the
    /// button first, as a button's press takes them, then UI Automation's Invoke clicks it. The
    /// premise: the keys were sent to the button.</summary>
    private static void PressTheButton(ShownShell host, Button button)
    {
        int sent = 0;
        var saw = new KeyboardFocusChangedEventHandler((_, _) => sent++);
        button.PreviewGotKeyboardFocus += saw;
        try
        {
            _ = button.Focus();
            host.Settle();
        }
        finally
        {
            button.PreviewGotKeyboardFocus -= saw;
        }

        Assert.True(sent > 0, $"premise: the keys were never sent to {System.Windows.Automation.AutomationProperties.GetName(button)}");
        Assert.IsAssignableFrom<IInvokeProvider>(UIElementAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Invoke)).Invoke();
    }

    /// <summary>Split Right from <paramref name="first"/>, with its base active: the second
    /// group's one tab, on the same base.</summary>
    private static WorkspaceTabViewModel SplitTheBaseRight(ShownShell host, WorkspaceGroupViewModel first)
    {
        host.Workspace.SplitRightCommand.Execute(null);
        host.Settle();
        host.Settle();
        WorkspaceGroupViewModel other = host.Workspace.ActiveGroup;
        Assert.False(ReferenceEquals(other, first), "premise: Split Right made no second group");
        WorkspaceTabViewModel otherTab = Assert.Single(other.Tabs);
        Assert.True(otherTab.IsBase, $"premise: the second group shows {otherTab.Path}, not the base");
        return otherTab;
    }

    /// <summary>The surface in the window that shows <paramref name="tab"/>, once it shows
    /// <paramref name="model"/>'s <paramref name="rows"/> rows.</summary>
    private static BaseSurfaceView TheSurfaceShowing(ShownShell host, WorkspaceTabViewModel tab, BaseDocumentViewModel model, int rows)
    {
        BaseSurfaceView surface = Assert.Single(Descendants<BaseSurfaceView>(host.Shell), view => ReferenceEquals(view.Tab, tab));
        SettleUntil(
            host,
            () => ReferenceEquals(surface.Model, model) && model.State == BaseLoadState.Ready && surface.GridForTests.Grid.Items.Count == rows,
            $"premise: the surface of {tab.Path} never showed its {rows} rows");
        DrainTheBase(host, model);
        return surface;
    }

    /// <summary>The keys put in <paramref name="surface"/>'s quick filter, where Tab or the
    /// filter's chord puts them, so the grid's seat that follows is this surface's reader's: a
    /// surface the keys are not in writes no selected row (a second group's on the same
    /// base).</summary>
    private static void HandTheKeysTo(ShownShell host, BaseSurfaceView surface)
    {
        Assert.True(surface.QuickFilterForTests.Focus(), "premise: the surface's quick filter refused the keys");
        host.Settle();
        host.Settle();
        Assert.True(surface.IsKeyboardFocusWithin, $"premise: the keys went on to {Describe(Keyboard.FocusedElement)}, not into the surface");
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

    /// <summary>The edited note holds the draft once the base has said how the edit ended. The
    /// note is not read before that: a save replaces it, and Windows refuses the replacement
    /// while anything has the note open, so a wait that reads it again and again can refuse the
    /// save it waits for (#1974). A miss names every event the shell announced since the switch:
    /// an edit that ended as a cancel, a write that failed and a write that never ran each say
    /// something else.</summary>
    private static void TheDraftIsWritten(ShownShell host, string after)
    {
        PumpedDispatcher.PumpUntil(
            () => host.Announced.Any(e => IsACellOutcome(e) || e is A11yEvent.BasesCellEditFailed or A11yEvent.BasesCellEditCanceled),
            TimeSpan.FromSeconds(20));
        Assert.True(
            host.Read(EditedNote).Contains("status: doing", StringComparison.Ordinal),
            $"{after} {EditedNote}'s status was never written as doing; the shell announced [{string.Join("; ", host.Announced)}] and the keys are on {Describe(Keyboard.FocusedElement)}");
        host.Settle();
        host.Settle();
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
