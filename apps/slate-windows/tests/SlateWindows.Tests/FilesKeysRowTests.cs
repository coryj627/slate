// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SlateWindows.Commands;
using SlateWindows.FileManagement;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#1955; the owner's answer of 2026-12-24, "The one the keys are on (WB-6's
/// two selections stay, the actions follow the keys)"): while the keys are in the Files pane,
/// every File action takes the Files row they are on, a tree row, a filter result or a dual
/// pane row, not the selection hidden behind it. A row counts only while a shown list holds
/// it. From anywhere else they take the row the reader chose last, and arriving on a row never
/// chooses it. A row a mutation seats is chosen only while the keys are on no Files row and the
/// chosen row is the tree's, with no filter on; a Duplicate's copy from the tree is chosen
/// while no filter is on, unless a choice or a newer intent comes before its seat. Each fact
/// runs on the shipped window (<see cref="ShownShell"/>) with the Files sidebar attached
/// through the lifecycle's own setter. A trash is stopped after its staging and before core's
/// delete: the second trash worker (the delete's) throws as it starts, so nothing reaches the
/// Recycle Bin, and the staged paths are what the trash would have taken. The Delete key's
/// facts after a trash let it finish, into the test process's scratch bin
/// (<see cref="ScratchTrashBin"/>). A confirm answers no unless the fact says otherwise.
/// </summary>
public sealed class FilesKeysRowTests
{
    /// <summary>Delete on a row the keys are on, the selection another row: the trash takes
    /// the row the keys are on. The keys' landing on it said nothing; the press seats it,
    /// silently. Main left the key alone (focus-without-select, #1247).</summary>
    [Fact]
    public void TheDeleteKeyTakesTheRowTheKeysAreOnNotTheSelection() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"), ("c.md", "# C\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        TreeViewItem a = pane.KeysOnTreeRowUnselected("a.md");
        int said = pane.Said.Count;

        Assert.True(Press(a, Key.Delete), "Delete on the row the keys are on went unhandled");
        pane.SettleTheTrash();

        Assert.Equal(new[] { "a.md" }, pane.Staged);
        Assert.Equal("a.md", pane.Sidebar.SelectedNode?.Path);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
        pane.AssertOnDisk("a.md", "b.md", "c.md");
    });

    /// <summary>F2 on a row the keys are on, the selection another row: the name box names the
    /// row, and Enter in it renames that row's file and no other. Main left the key
    /// alone.</summary>
    [Fact]
    public void F2RenamesTheRowTheKeysAreOnNotTheSelection() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        TreeViewItem a = pane.KeysOnTreeRowUnselected("a.md");

        Assert.True(Press(a, Key.F2), "F2 on the row the keys are on went unhandled");
        host.Settle();
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        Assert.Same(nameBox, Keyboard.FocusedElement);
        Assert.Equal("a.md", nameBox.Text);
        nameBox.Text = "renamed.md";
        Assert.True(Press(nameBox, Key.Enter), "Enter in the name box went unhandled");
        pane.SettleThePublication();

        Assert.False(File.Exists(Path.Combine(host.Root, "a.md")), "a.md is still on disk");
        Assert.True(File.Exists(Path.Combine(host.Root, "renamed.md")), "renamed.md is not on disk");
        pane.AssertOnDisk("b.md");
    });

    /// <summary>The File actions Delete button, the keys Tabbed to it from a row that is not
    /// the selection and that a key was pressed on, which chose it: the trash takes that row, the
    /// row the reader chose last. Main took the selection.</summary>
    [Fact]
    public void TheDeleteButtonTakesTheRowTheKeysCameFrom() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Choose(pane.KeysOnTreeRowUnselected("a.md"));
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);

        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "a.md" }, pane.Staged);
        pane.AssertOnDisk("a.md", "b.md");
    });

    /// <summary>Condition (c): the palette opened by its chord on a row that is not the
    /// selection, whose opening there chooses that row; the palette's Move to Trash row takes
    /// it. Main took the selection.</summary>
    [Fact]
    public void ThePalettesDeleteRowTakesTheRowTheKeysCameFrom() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        _ = pane.KeysOnTreeRowUnselected("a.md");

        pane.RunFromThePalettesChord(ChordTable.Ids.DeleteEntry);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "a.md" }, pane.Staged);
        pane.AssertOnDisk("a.md", "b.md");
    });

    /// <summary>A filter result the keys are on, the selection a tree row the filter hides:
    /// Copy path copies the result's path. Main copied the hidden selection's.</summary>
    [Fact]
    public void AFilterResultTheKeysAreOnTakesTheActions() => RunSta(() =>
    {
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        _ = pane.KeysOnListRow(pane.FilterResultsList, "alphaone.md");

        pane.RunFromThePalette(ChordTable.Ids.CopyPath);

        Assert.Equal(new[] { "alphaone.md" }, pane.Copied);
        Assert.Equal("alphaone.md", pane.Sidebar.MutationName);
    });

    /// <summary>A dual pane row the keys are on, the selection its folder: Copy path from the
    /// palette opened by its chord there copies the row's path. Main copied the
    /// folder's.</summary>
    [Fact]
    public void ADualPaneRowTheKeysAreOnTakesTheActions() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        _ = pane.KeysOnListRow(pane.DualPane, "f/y.md");

        pane.RunFromThePalettesChord(ChordTable.Ids.CopyPath);

        Assert.Equal(new[] { "f/y.md" }, pane.Copied);
    });

    /// <summary>Condition (c) in the dual pane, the case that matters most: the keys moved by
    /// Ctrl+Down from the list's first row to the next row, which WPF's single-selection list
    /// does without selecting it, so the selection stays the folder; Ctrl+Down chooses nothing.
    /// The palette opened by its chord there chooses that row as it opens, and its Move to Trash
    /// runs while the palette holds the keys, before its close gives them back, and stages that
    /// row. Main took the selected folder, whose confirm the fact declines, so nothing was
    /// staged.</summary>
    [Fact]
    public void ThePalettesDeleteTakesTheDualPaneRowTheKeysAreOn() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("f/z.md", "# Z\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        ListBoxItem first = pane.KeysOnListRow(pane.DualPane, "f/x.md");

        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.Control,
            () => Assert.True(Press(first, Key.Down), "Ctrl+Down on the dual pane's first row went unhandled"));
        host.Settle();
        ListBoxItem keys = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("f/y.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(keys.DataContext).Path);
        Assert.False(keys.IsSelected, "premise: Ctrl+Down selected the row it moved the keys to");
        Assert.Equal("f", pane.Sidebar.SelectedNode?.Path);

        pane.RunFromThePalettesChord(ChordTable.Ids.DeleteEntry);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "f/y.md" }, pane.Staged);
        Assert.Empty(pane.Confirms);
        pane.AssertOnDisk("f/x.md", "f/y.md", "f/z.md");
    });

    /// <summary>The reader's usual route in the dual pane: the keys land on the list's first
    /// row, and Down moves them to the next row and selects it. The palette's Move to Trash
    /// stages that row. Green on main too: it guards the arrow's pick.</summary>
    [Fact]
    public void ThePalettesDeleteTakesAnArrowPickedDualPaneRow() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("f/z.md", "# Z\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        ListBoxItem first = pane.KeysOnListRow(pane.DualPane, "f/x.md");

        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.None,
            () => Assert.True(Press(first, Key.Down), "Down on the dual pane's first row went unhandled"));
        host.Settle();
        ListBoxItem keys = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("f/y.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(keys.DataContext).Path);
        Assert.True(keys.IsSelected, "premise: Down did not select the row it moved the keys to");

        pane.RunFromThePalette(ChordTable.Ids.DeleteEntry);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "f/y.md" }, pane.Staged);
        pane.AssertOnDisk("f/x.md", "f/y.md", "f/z.md");
    });

    /// <summary>The palette's close gives the keys back to a dual pane row an arrow picked,
    /// whether it is dismissed or a command ran: the list's own landing is its selected row.
    /// After each close, the keys are on that row again, and the next action takes it. Green
    /// on main too: it guards the restore on the reader's usual route. (From a row that has the
    /// keys without the selection, the close lands on the selected row or else the first, as on
    /// main: #2111.)</summary>
    [Fact]
    public void ThePalettesCloseBringsTheKeysBackToAnArrowPickedDualPaneRow() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("f/z.md", "# Z\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        ListBoxItem first = pane.KeysOnListRow(pane.DualPane, "f/x.md");
        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.None,
            () => Assert.True(Press(first, Key.Down), "Down on the dual pane's first row went unhandled"));
        host.Settle();
        Assert.Equal("f/y.md", pane.Sidebar.SelectedNode?.Path);

        host.Lifecycle.Palette.Open();
        host.Settle();
        Assert.True(((UIElement)host.Shell.FindName("CommandPaletteOverlay")).IsKeyboardFocusWithin, "premise: the palette took no keys");
        host.Lifecycle.Palette.Dismiss();
        host.Settle();
        ListBoxItem afterDismiss = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("f/y.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(afterDismiss.DataContext).Path);

        pane.RunFromThePalette(ChordTable.Ids.CopyPath);

        Assert.Equal(new[] { "f/y.md" }, pane.Copied);
        ListBoxItem afterCommand = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("f/y.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(afterCommand.DataContext).Path);
    });

    /// <summary>The dual pane's own landing after an ordinary pick. tab: the keys on the list's
    /// first row, where Tab lands them, with the folder selected in the tree. arrow: Down moved
    /// them to the next row and selected it. The palette's close gives the keys back through the
    /// pane's own landing, and they come back to the same row. Green before and after the
    /// landing tries the sidebar's selected row: a tree folder is no row of the pane, and an
    /// arrow's row is the list's own selection too.</summary>
    [Theory]
    [InlineData("tab")]
    [InlineData("arrow")]
    public void TheDualPanesLandingAfterATabOrArrowPickStaysOnItsRow(string pick) => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("f/z.md", "# Z\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        ListBoxItem first = pane.KeysOnListRow(pane.DualPane, "f/x.md");
        string expected = "f/x.md";
        if (pick == "arrow")
        {
            CommandPaletteTests.ThreadModifiers.Hold(
                ModifierKeys.None,
                () => Assert.True(Press(first, Key.Down), "Down on the dual pane's first row went unhandled"));
            host.Settle();
            expected = "f/y.md";
        }

        Assert.Equal(pick == "arrow" ? "f/y.md" : "f", pane.Sidebar.SelectedNode?.Path);

        host.Lifecycle.Palette.Open();
        host.Settle();
        Assert.True(((UIElement)host.Shell.FindName("CommandPaletteOverlay")).IsKeyboardFocusWithin, "premise: the palette took no keys");
        host.Lifecycle.Palette.Dismiss();
        host.Settle();

        ListBoxItem keys = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Same(pane.DualPane, ItemsControl.ItemsControlFromItemContainer(keys));
        Assert.Equal(expected, Assert.IsAssignableFrom<FileTreeNodeViewModel>(keys.DataContext).Path);
    });

    /// <summary>The keys leaving the Files pane for the editor give the actions back to the
    /// selection, and the name box back to its name; neither move says a line. Green on main
    /// too: it guards the leaving.</summary>
    [Fact]
    public void TheEditorGivesTheActionsBackToTheSelection() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        _ = pane.KeysOnTreeRowUnselected("a.md");
        int said = pane.Said.Count;

        Assert.True(host.Land(ShellRegionKind.Editor) || host.Land(ShellRegionKind.EmptyEditor), "premise: the editor region took no keys");
        host.Settle();
        Assert.True(((UIElement)host.Shell.FindName("ContentPaneBorder")).IsKeyboardFocusWithin, "premise: the keys are not in the editor region");
        pane.RunCommand(pane.Sidebar.CopyPathCommand);

        Assert.Equal(new[] { "b.md" }, pane.Copied);
        Assert.Equal("b.md", pane.Sidebar.MutationName);
        Assert.Equal("b.md", pane.Sidebar.SelectedNode?.Path);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
    });

    /// <summary>Condition (b): the keys moving from a Files row to the right pane's rail give
    /// the actions back to the selection. Green on main too.</summary>
    [Fact]
    public void TheRailGivesTheActionsBackToTheSelection() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        _ = pane.KeysOnTreeRowUnselected("a.md");

        Assert.True(host.Land(ShellRegionKind.RightPaneRail), "premise: the rail took no keys");
        host.Settle();
        Assert.True(((UIElement)host.Shell.FindName("RightPaneBorder")).IsKeyboardFocusWithin, "premise: the keys are not in the right pane");
        pane.RunCommand(pane.Sidebar.CopyPathCommand);

        Assert.Equal(new[] { "b.md" }, pane.Copied);
        Assert.Equal("b.md", pane.Sidebar.MutationName);
    });

    /// <summary>A publication that rebuilds the row the reader chose by a key pressed on it
    /// (the grouping changed, so every row is a new node), the keys meanwhile in the filter field:
    /// the actions take the rebuilt row of the same file. Main took the selection.</summary>
    [Fact]
    public void ARebuiltRowStillTakesTheActionsTheKeysCameFrom() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Choose(pane.KeysOnTreeRowUnselected("a.md"));
        FileTreeNodeViewModel before = pane.Node("a.md");
        pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));

        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        Assert.NotSame(before, pane.Node("a.md"));
        pane.RunCommand(pane.Sidebar.CopyPathCommand);

        Assert.Equal(new[] { "a.md" }, pane.Copied);
    });

    /// <summary>A refresh that rebuilds the row the keys are on (the grouping changed, so every
    /// row is a new node). The rebuilt tree's landing puts the keys on the selected row, b.md,
    /// as on main (W7-7 PR 4), and the reader hears that row; the landing's focus is the
    /// record's new row, so Delete takes b.md and never a.md, the file the record held before.
    /// Main trashed the selection too.</summary>
    [Fact]
    public void ARefreshThatRebuildsTheRowTheKeysAreOnLeavesDeleteOnTheRowTheyLandOn() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        _ = pane.KeysOnTreeRowUnselected("a.md");
        FileTreeNodeViewModel before = pane.Node("a.md");

        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        Assert.NotSame(before, pane.Node("a.md"));
        TreeViewItem row = Assert.IsAssignableFrom<TreeViewItem>(Keyboard.FocusedElement);
        Assert.Same(pane.Node("b.md"), row.DataContext);

        Assert.True(Press(row, Key.Delete), "Delete on the row the keys landed on went unhandled");
        pane.SettleTheTrash();

        Assert.Equal(new[] { "b.md" }, pane.Staged);
        pane.AssertOnDisk("a.md", "b.md");
    });

    /// <summary>Condition (a) on the File actions: the keys on Delete, the filter result they
    /// came from filtered away. Delete goes off, the keys go first to the File actions group
    /// (CB-17b), never onto nothing, the palette's Delete row has the sentence it says for an
    /// unavailable command, and nothing is staged. Main left Delete on, for the hidden
    /// selection.</summary>
    [Fact]
    public void TheDeleteButtonGoesOffWhenItsRowIsFilteredAndTheKeysLandOnTheGroup() => RunSta(() =>
    {
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        _ = pane.KeysOnListRow(pane.FilterResultsList, "alphaone.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);

        pane.Filter("alphatwo", shown: ["alphatwo.md"]);

        Assert.False(delete.IsEnabled, "Delete stayed on under the keys after its row was filtered away");
        pane.AssertTheKeysAreIn((FrameworkElement)host.Shell.FindName("SidebarFileActionsExpander"), "the File actions group", notOn: delete);
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.DeleteEntry));
        Assert.Empty(pane.Staged);
        pane.AssertOnDisk("alphaone.md", "alphatwo.md", "b.md");
    });

    /// <summary>Condition (a) and D2 on the name box: a new name typed for the
    /// filter result the keys came from, the result then filtered away. Enter renames the file
    /// the box names, the result's, though no list shows it, and never the selection. Main
    /// renamed the hidden selection.</summary>
    [Fact]
    public void AnEnterInTheNameBoxAfterItsRowWentRenamesTheFileTheBoxNames() => RunSta(() =>
    {
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        _ = pane.KeysOnListRow(pane.FilterResultsList, "alphaone.md");
        _ = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.TakeTheKeys(nameBox);
        nameBox.Text = "renamed.md";

        pane.Filter("alphatwo", shown: ["alphatwo.md"]);
        Assert.True(Press(nameBox, Key.Enter), "Enter in the name box went unhandled");
        pane.SettleThePublication();

        Assert.Equal("# One\n", File.ReadAllText(Path.Combine(host.Root, "renamed.md")));
        Assert.False(File.Exists(Path.Combine(host.Root, "alphaone.md")), "the file the box names kept its name");
        Assert.Equal("# B\n", File.ReadAllText(Path.Combine(host.Root, "b.md")));
        pane.AssertOnDisk("alphatwo.md");
    });

    /// <summary>Rule 1: the trash names the row it takes at the press. The keys move
    /// to another row while its question is up, and Yes still takes the folder it named, never
    /// the row the keys moved to. Main left the key alone.</summary>
    [Fact]
    public void TheTrashsQuestionAndItsYesKeepTheRowNamedAtThePress() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"), ("c.md", "# C\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        TreeViewItem folder = pane.KeysOnTreeRowUnselected("f");
        pane.Confirm = request =>
        {
            _ = pane.KeysOnTreeRowUnselected("c.md");
            return true;
        };

        Assert.True(Press(folder, Key.Delete), "Delete on the folder went unhandled");
        pane.SettleTheTrash();

        Assert.Equal(new[] { RecycleBinCopy.SingleFolderTitle("f") }, pane.Confirms);
        Assert.Equal(new[] { "f" }, pane.Staged);
        Assert.Equal(2, pane.TrashWorkers);
        pane.AssertOnDisk("f/x.md", "f/y.md", "b.md", "c.md");
    });

    /// <summary>Rule 2, Move To: checked rows still win over the row the keys are
    /// on. Green on main and with the change.</summary>
    [Fact]
    public void CheckedRowsStillTakeMoveTo() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"), ("c.md", "# C\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        Assert.True(pane.Sidebar.ToggleBatchSelection(pane.Node("c.md")));
        _ = pane.KeysOnTreeRowUnselected("a.md");

        pane.RunCommand(pane.Sidebar.MoveToCommand);
        MoveToPickerViewModel sheet = Assert.IsType<MoveToPickerViewModel>(pane.Sidebar.MoveToSheet);
        string noun = sheet.ItemNoun;
        sheet.CancelCommand.Execute(null);
        host.Settle();

        Assert.Equal("c.md", noun);
    });

    /// <summary>Rule 2, the batch trash: checked rows still win. Green on main and
    /// with the change.</summary>
    [Fact]
    public void CheckedRowsStillTakeTheBatchTrash() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"), ("c.md", "# C\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        Assert.True(pane.Sidebar.ToggleBatchSelection(pane.Node("c.md")));
        _ = pane.KeysOnTreeRowUnselected("a.md");

        pane.RunFromThePalette(ChordTable.Ids.SidebarTrashSelected);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "c.md" }, pane.Staged);
        pane.AssertOnDisk("a.md", "b.md", "c.md");
    });

    /// <summary>Rule 2, the tag verbs: checked rows still win. Green on main and
    /// with the change.</summary>
    [Fact]
    public void CheckedRowsStillTakeTheTagVerbs() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"), ("c.md", "# C\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        Assert.True(pane.Sidebar.ToggleBatchSelection(pane.Node("c.md")));
        _ = pane.KeysOnTreeRowUnselected("a.md");
        pane.Sidebar.TagInput = "t";

        pane.RunFromThePalette(ChordTable.Ids.AddTag);
        pane.RunFromThePalette(ChordTable.Ids.RemoveTag);

        Assert.Equal(2, pane.TagEdits.Count);
        Assert.All(pane.TagEdits, edit => Assert.Equal(new[] { "c.md" }, edit.Paths));
    });

    /// <summary>A key pressed on a.md, which chooses it, then Duplicate by
    /// its button, then Delete by its button. The copy is the selection, its seat chooses it, and
    /// the name box names it, so the trash takes the copy. The change
    /// before this fix trashed the original, the row the keys had come from; main duplicated the
    /// selection behind that row.</summary>
    [Fact]
    public void DeleteAfterDuplicateTakesTheCopy() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Choose(pane.KeysOnTreeRowUnselected("a.md"));
        pane.DuplicateByItsButton(copy: "a copy.md");
        Assert.Equal("a copy.md", pane.Sidebar.MutationName);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);

        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "a copy.md" }, pane.Staged);
        pane.AssertOnDisk("a.md", "a copy.md", "b.md");
    });

    /// <summary>The name box: a key pressed on a.md, which chooses it,
    /// then Duplicate by its button, then a new name
    /// typed over the copy's name in the name box, and Enter. The copy is renamed and the
    /// original keeps its name. The change before this fix renamed the original.</summary>
    [Fact]
    public void TheNameBoxAfterDuplicateRenamesTheCopy() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Choose(pane.KeysOnTreeRowUnselected("a.md"));
        pane.DuplicateByItsButton(copy: "a copy.md");
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.TakeTheKeys(nameBox);
        Assert.Equal("a copy.md", nameBox.Text);
        nameBox.Text = "draft.md";

        Assert.True(Press(nameBox, Key.Enter), "Enter in the name box went unhandled");
        pane.SettleThePublication();

        Assert.False(File.Exists(Path.Combine(host.Root, "a copy.md")), "the copy kept its name");
        Assert.Equal("# A\n", File.ReadAllText(Path.Combine(host.Root, "draft.md")));
        pane.AssertOnDisk("a.md", "b.md");
    });

    /// <summary>Move To of a checked row, then Rename by its button. The
    /// moved row is the selection and the name box names it, so Rename takes it. The change
    /// before this fix renamed the row the keys had come from. Green on main, a guard.</summary>
    [Fact]
    public void RenameAfterACheckedMoveToTakesTheMovedRow() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"), ("c.md", "# C\n"), ("x/keep.md", "# Keep\n"));
        using var pane = new KeysPane(host);
        pane.Expand("x");
        pane.Select("b.md");
        Assert.True(pane.Sidebar.ToggleBatchSelection(pane.Node("c.md")));
        _ = pane.KeysOnTreeRowUnselected("a.md");
        Button moveTo = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.MoveToCommand);
        pane.TakeTheKeys(moveTo);
        Invoke(moveTo);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.MoveToSheet is not null, TimeSpan.FromSeconds(30)),
            "Move To never opened its sheet");
        MoveToPickerViewModel sheet = Assert.IsType<MoveToPickerViewModel>(pane.Sidebar.MoveToSheet);
        Assert.True(PumpedDispatcher.PumpUntil(() => sheet.IsReady, TimeSpan.FromSeconds(30)), "premise: the sheet did not load its folders");
        sheet.ActivateCommand.Execute(sheet.Rows.Single(row => row.Destination == "x"));
        pane.SettleThePublication();
        Assert.True(File.Exists(Path.Combine(host.Root, "x", "c.md")), "premise: Move To did not move c.md");
        Assert.Equal("c.md", pane.Sidebar.MutationName);
        pane.Sidebar.MutationName = "d.md";
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        pane.TakeTheKeys(rename);

        Invoke(rename);
        pane.SettleThePublication();

        Assert.True(File.Exists(Path.Combine(host.Root, "x", "d.md")), "the moved row was not renamed");
        pane.AssertOnDisk("a.md", "b.md");
    });

    /// <summary>The keys Tabbed from a dual pane row a key chose to Delete,
    /// then the dual pane turned off. No shown list holds the chosen row, so Delete goes off under
    /// them and the palette's Delete row has the sentence it says for an unavailable command.
    /// The change before this fix trashed the hidden row; main took the folder selected behind
    /// it.</summary>
    [Fact]
    public void TurningTheDualPaneOffTurnsItsRowsActionsOff() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        pane.Choose(pane.KeysOnListRow(pane.DualPane, "f/y.md"));
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);

        pane.Sidebar.IsDualPaneEnabled = false;
        host.Settle();

        Assert.False(delete.IsEnabled, "Delete stayed on for a dual pane row no list shows");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.DeleteEntry));
    });

    /// <summary>The filter: the keys moved from a tree row a key chose to the
    /// filter field,
    /// and a filter typed that leaves the row out. The filter hides the tree, so no shown list
    /// holds the row: Delete and Copy path go off, and the palette's Delete row has the sentence.
    /// The filter cleared shows the tree again, and Copy path takes the row once more. The change
    /// before this fix took the hidden row; main took the hidden selection.</summary>
    [Fact]
    public void AFilterThatHidesTheTreeTurnsItsRowsActionsOffUntilItClears() => RunSta(() =>
    {
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("alphatwo.md");
        pane.Choose(pane.KeysOnTreeRowUnselected("b.md"));
        pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));

        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);

        Assert.False(pane.Sidebar.DeleteCommand.CanExecute(null), "Delete stayed on for a tree row the filter hides");
        Assert.False(pane.Sidebar.CopyPathCommand.CanExecute(null), "Copy path stayed on for a tree row the filter hides");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.DeleteEntry));

        pane.Sidebar.FilterText = string.Empty;
        host.Settle();
        pane.RunCommand(pane.Sidebar.CopyPathCommand);

        Assert.Equal(new[] { "b.md" }, pane.Copied);
    });

    /// <summary>Collapse All: the keys Tabbed from a row inside a folder to
    /// Delete, then Collapse All. The closed folder hides the row, so Delete goes off under the
    /// keys and the palette's Delete row has the sentence. The change before this fix took the
    /// hidden row; main took the selection.</summary>
    [Fact]
    public void CollapseAllOverTheRowTurnsItsActionsOff() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Expand("f");
        pane.Select("f/y.md");
        _ = pane.KeysOnNestedTreeRowUnselected("f", "f/x.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);

        pane.RunCommand(pane.Sidebar.CollapseAllCommand);

        Assert.False(delete.IsEnabled, "Delete stayed on for a row Collapse All hid");
        Assert.False(pane.Sidebar.DeleteCommand.CanExecute(null), "Delete can still run for a row Collapse All hid");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.DeleteEntry));
    });

    /// <summary>The keys on a date group's header, a pin set in the vault. A
    /// header holds no folder of its own, so Unpin All in Folder is off there and the palette has
    /// the sentence for it; the pin stays. Main and the change before this fix unpinned in the
    /// selection's folder.</summary>
    [Fact]
    public void UnpinAllIsOffOnADateGroupsHeader() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        _ = pane.KeysOnTreeRowUnselected("a.md");
        pane.Select("a.md");
        pane.RunCommand(pane.Sidebar.PinCommand);
        Assert.Contains("a.md", pane.Sidebar.PinnedForTests);
        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();

        _ = pane.KeysOnGroupHeader();

        Assert.False(pane.Sidebar.UnpinAllCommand.CanExecute(null), "Unpin All in Folder stayed on for a date group's header");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.UnpinAllInFolder));
        Assert.Contains("a.md", pane.Sidebar.PinnedForTests);
    });

    /// <summary>The row the keys came from rebuilt by a grouping change, the
    /// keys meanwhile in the filter field, and its date group then closed, with the selection
    /// b.md inside it, so WPF's tree selects the group's header. The rebuilt row is hidden and
    /// never takes the selection; the header, chosen as main selects it, needs no file, so Copy
    /// path is off with the palette's sentence and nothing is copied. Copy path is run through
    /// its state, as its button, its palette row and its menu row run it. Main is the same; the
    /// change before this fix seated the hidden row.</summary>
    [Fact]
    public void ARebuiltRowInAClosedGroupIsNeverSeated() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        _ = pane.KeysOnTreeRowUnselected("a.md");
        pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));
        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        FileTreeNodeViewModel rebuilt = pane.Node("a.md");
        FileTreeNodeViewModel group = Assert.Single(pane.Sidebar.RootNodes, node => node.IsGroupHeader && node.Children.Contains(rebuilt));
        group.IsExpanded = false;
        host.Settle();

        Assert.False(pane.Sidebar.CopyPathCommand.CanExecute(null), "Copy path is on with the rebuilt row hidden");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.CopyPath));
        Assert.Empty(pane.Copied);
        Assert.False(rebuilt.IsSelected, "the hidden rebuilt row took the selection");
        Assert.NotEqual("a.md", pane.Sidebar.SelectedNode?.Path);
    });

    /// <summary>Escape in the name box during an import, the box naming the
    /// filter result the keys came from, no row selected. The box gives back the result's name
    /// and the import keeps running. The change before this fix cancelled the import, whose
    /// Escape gate read only the selection; main never named the result in the box.</summary>
    [Fact]
    public void EscapeInTheNameBoxForAListRowDuringAnImportKeepsTheImport() => RunSta(() =>
    {
        using var import = new PendingImport();
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host, import);
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        pane.Sidebar.SelectedNode = null;
        host.Settle();
        _ = pane.KeysOnListRow(pane.FilterResultsList, "alphaone.md");
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.TakeTheKeys(nameBox);
        Assert.Equal("alphaone.md", nameBox.Text);
        nameBox.Text = "renamed.md";
        pane.Sidebar.ImportCommand.Execute(null);
        Assert.True(pane.Sidebar.IsImporting, "premise: the import is not running");

        Assert.True(Press(nameBox, Key.Escape), "Escape in the name box went unhandled");
        import.HandOverTheSource();
        PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
        host.Settle();

        Assert.Equal("alphaone.md", pane.Sidebar.MutationName);
        Assert.Equal(1, import.WorkerRuns);
    });

    /// <summary>The dual pane edge: Duplicate by its button from
    /// a dual pane row a key chose, then Delete by its button. The chosen row's list is the dual
    /// pane, so the chosen row stays the original, the row the keys go back to there: the trash takes the
    /// original and the name box keeps its name. Main duplicated the folder selected behind the
    /// row.</summary>
    [Fact]
    public void DeleteAfterADualPaneDuplicateTakesTheOriginal() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        pane.Choose(pane.KeysOnListRow(pane.DualPane, "f/y.md"));
        pane.DuplicateByItsButton(copy: "f/y copy.md");
        Assert.Equal("y.md", pane.Sidebar.MutationName);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);

        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "f/y.md" }, pane.Staged);
        pane.AssertOnDisk("f/x.md", "f/y.md", "f/y copy.md", "b.md");
    });

    /// <summary>The filter edge:
    /// Duplicate by its button from a filter result, then Delete by its button. Duplicate stays
    /// on under the keys, and the record stays on the original result, so the trash takes the
    /// original. Main duplicated the selection hidden behind the result.</summary>
    [Fact]
    public void DeleteAfterAFilterResultDuplicateTakesTheOriginal() => RunSta(() =>
    {
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        _ = pane.KeysOnListRow(pane.FilterResultsList, "alphaone.md");
        pane.DuplicateByItsButton(copy: "alphaone copy.md");
        Button duplicate = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DuplicateCommand);
        Assert.True(
            duplicate.IsEnabled && ReferenceEquals(duplicate, Keyboard.FocusedElement),
            $"Duplicate went off under the keys after its run (on: {duplicate.IsEnabled}; the keys are on {Keyboard.FocusedElement})");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);

        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "alphaone.md" }, pane.Staged);
        pane.AssertOnDisk("alphaone.md", "alphaone copy.md", "alphatwo.md", "b.md");
    });

    /// <summary>Duplicate from the palette opened by its chord with the keys
    /// on a dual pane row, which chooses it, then Copy path from the palette. The copy is not the
    /// row the keys go back to, so Copy path copies the original's path. The keys are on the
    /// list's first row, unselected, where Tab lands them: the palette gives the keys back through
    /// the list's own landing, its selected row or else its first row (S4), so from another
    /// unselected row they come back on the first row, and the actions with them. Main duplicated
    /// the folder selected behind the row.</summary>
    [Fact]
    public void ADualPaneDuplicateFromThePaletteLeavesTheActionsOnTheOriginal() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        _ = pane.KeysOnListRow(pane.DualPane, "f/x.md");

        pane.RunFromThePalettesChord(ChordTable.Ids.DuplicateEntry);
        pane.SettleThePublication();
        Assert.True(File.Exists(Path.Combine(host.Root, "f", "x copy.md")), "premise: Duplicate did not write f/x copy.md");
        pane.RunFromThePalette(ChordTable.Ids.CopyPath);

        Assert.Equal(new[] { "f/x.md" }, pane.Copied);
    });

    /// <summary>Duplicate from the palette with the keys on a filter
    /// result, then Enter on the row the keys came from. Enter opens that row's note, the
    /// original. Red on main at its premise: main's Duplicate copies the selection hidden
    /// behind the result, so no alphaone copy is written. The change before this fix moved the
    /// record to the copy.</summary>
    [Fact]
    public void EnterAfterAFilterResultDuplicateOpensTheOriginal() => RunSta(() =>
    {
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        _ = pane.KeysOnListRow(pane.FilterResultsList, "alphaone.md");

        pane.RunFromThePalette(ChordTable.Ids.DuplicateEntry);
        pane.SettleThePublication();
        Assert.True(File.Exists(Path.Combine(host.Root, "alphaone copy.md")), "premise: Duplicate did not write alphaone copy.md");
        ListBoxItem keys = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("alphaone.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(keys.DataContext).Path);
        pane.Opened.Clear();

        Assert.True(Press(keys, Key.Enter), "Enter on the result went unhandled");
        host.Settle();

        Assert.Equal(new[] { "alphaone.md" }, pane.Opened);
    });

    /// <summary>New note with the keys on a filter result. The create
    /// arms the name box for the new note, and Enter renames the new note, the file the box
    /// names. Green on main, a guard: the change before this fix renamed the result.</summary>
    [Fact]
    public void TheNameBoxAfterANewNoteFromTheResultsRenamesTheNewNote() => RunSta(() =>
    {
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        _ = pane.KeysOnListRow(pane.FilterResultsList, "alphaone.md");

        pane.RunCommand(pane.Sidebar.CreateNoteCommand);
        pane.SettleThePublication();
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => nameBox.IsKeyboardFocusWithin, TimeSpan.FromSeconds(30)),
            $"premise: the create did not arm the name box (the keys are on {Keyboard.FocusedElement})");
        Assert.Equal("Untitled.md", nameBox.Text);
        nameBox.Text = "notes.md";

        Assert.True(Press(nameBox, Key.Enter), "Enter in the name box went unhandled");
        pane.SettleThePublication();

        Assert.True(File.Exists(Path.Combine(host.Root, "notes.md")), "the new note was not renamed");
        Assert.False(File.Exists(Path.Combine(host.Root, "Untitled.md")), "the new note kept its name");
        pane.AssertOnDisk("alphaone.md", "alphatwo.md", "b.md");
    });

    /// <summary>Rename by its button with the keys from a dual pane row a key
    /// chose. The chosen row follows the rename to its new path, and the rename's publication
    /// relists f, so the pane lists f/z.md and Copy path copies it. The undo brings the file back
    /// to its path, its publication relists f again, and Copy path copies f/y.md, from the row of
    /// that listing. Main renamed the folder selected behind the row; before the pane relisted at
    /// each publication, Copy path was off after both, the pane still listing the rows the rename
    /// left.</summary>
    [Fact]
    public void ARenameAndItsUndoCarryTheDualPaneRecord() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        pane.Choose(pane.KeysOnListRow(pane.DualPane, "f/y.md"));
        pane.Sidebar.MutationName = "z.md";
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        pane.TakeTheKeys(rename);

        Invoke(rename);
        pane.SettleThePublication();

        Assert.True(File.Exists(Path.Combine(host.Root, "f", "z.md")), "premise: the rename did not land on f/z.md");
        Assert.Equal(new[] { "f/x.md", "f/z.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path).Order(StringComparer.Ordinal));
        pane.RunCommand(pane.Sidebar.CopyPathCommand);
        Assert.Equal(new[] { "f/z.md" }, pane.Copied);

        pane.Sidebar.UndoStructural();
        pane.SettleThePublication();

        Assert.True(File.Exists(Path.Combine(host.Root, "f", "y.md")), "premise: the undo did not bring f/y.md back");
        Assert.Equal(new[] { "f/x.md", "f/y.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path).Order(StringComparer.Ordinal));
        pane.RunCommand(pane.Sidebar.CopyPathCommand);
        Assert.Equal(new[] { "f/z.md", "f/y.md" }, pane.Copied);
    });

    /// <summary>Expand loaded folders: as Collapse All's fact, the row chosen
    /// by a key, then Expand
    /// loaded folders. The row is shown again, so Delete comes back on with no key moving, and
    /// it takes that row. Main took the selection; the change before this fix left Delete
    /// off.</summary>
    [Fact]
    public void ExpandLoadedAfterCollapseAllTurnsTheRowsActionsBackOn() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Expand("f");
        pane.Select("f/y.md");
        pane.Choose(pane.KeysOnNestedTreeRowUnselected("f", "f/x.md"));
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);
        pane.RunCommand(pane.Sidebar.CollapseAllCommand);
        Assert.False(delete.IsEnabled, "premise: Delete stayed on for a row Collapse All hid");

        pane.RunCommand(pane.Sidebar.ExpandLoadedCommand);

        Assert.True(
            PumpedDispatcher.PumpUntil(() => delete.IsEnabled, TimeSpan.FromSeconds(30)),
            "Delete stayed off once Expand loaded folders showed its row again");
        Invoke(delete);
        pane.SettleTheTrash();
        Assert.Equal(new[] { "f/x.md" }, pane.Staged);
    });

    /// <summary>The dual pane: as the fact that turns the dual pane off, the
    /// row chosen by a key, then
    /// on again. The dual pane lists the row once more, so Delete comes back on with no key
    /// moving, and it takes that row. Main took the folder selected behind it; the change
    /// before this fix left Delete off.</summary>
    [Fact]
    public void TurningTheDualPaneBackOnTurnsItsRowsActionsBackOn() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        pane.Choose(pane.KeysOnListRow(pane.DualPane, "f/y.md"));
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);
        pane.Sidebar.IsDualPaneEnabled = false;
        host.Settle();
        Assert.False(delete.IsEnabled, "premise: Delete stayed on for a dual pane row no list shows");

        pane.Sidebar.IsDualPaneEnabled = true;

        Assert.True(
            PumpedDispatcher.PumpUntil(() => delete.IsEnabled, TimeSpan.FromSeconds(30)),
            "Delete stayed off once the dual pane listed its row again");
        Invoke(delete);
        pane.SettleTheTrash();
        Assert.Equal(new[] { "f/y.md" }, pane.Staged);
    });

    /// <summary>A folder closed under the date groups: the keys Tabbed from a
    /// row a key chose inside an open folder to Delete, Group by date turned on, the folder open and Delete on
    /// (the premise), then the folder closed. The closed folder hides the row, so the folder's
    /// own raise turns the Delete button off, and the palette's Delete row has the sentence. Main
    /// took the selection.</summary>
    [Fact]
    public void ClosingTheRowsFolderUnderDateGroupsTurnsItsActionsOff() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Expand("f");
        pane.Select("b.md");
        pane.Choose(pane.KeysOnNestedTreeRowUnselected("f", "f/x.md"));
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);
        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        pane.Expand("f");
        Assert.True(
            delete.IsEnabled && pane.Sidebar.DeleteCommand.CanExecute(null),
            "premise: Delete is off with f/x.md shown under the date groups");

        pane.Node("f").IsExpanded = false;
        host.Settle();

        Assert.False(delete.IsEnabled, "the Delete button stayed on for a row its closed folder hides");
        Assert.False(pane.Sidebar.DeleteCommand.CanExecute(null), "Delete can still run for a row its closed folder hides");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.DeleteEntry));
    });

    /// <summary>As
    /// <see cref="EscapeInTheNameBoxForAListRowDuringAnImportKeepsTheImport"/>, with a filter
    /// then typed that leaves the result out, so the row the keys came from is gone. The box still names a file
    /// Slate has, so its Escape is the box's: it gives back that file's name and the import
    /// keeps running. Main and the change before this fix cancelled the import.</summary>
    [Fact]
    public void EscapeInTheNameBoxAfterItsRowWentKeepsTheImport() => RunSta(() =>
    {
        using var import = new PendingImport();
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host, import);
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        pane.Sidebar.SelectedNode = null;
        host.Settle();
        _ = pane.KeysOnListRow(pane.FilterResultsList, "alphaone.md");
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.TakeTheKeys(nameBox);
        nameBox.Text = "renamed.md";
        pane.Filter("alphatwo", shown: ["alphatwo.md"]);
        pane.Sidebar.ImportCommand.Execute(null);
        Assert.True(pane.Sidebar.IsImporting, "premise: the import is not running");

        Assert.True(Press(nameBox, Key.Escape), "Escape in the name box went unhandled");
        import.HandOverTheSource();
        PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
        host.Settle();

        Assert.Equal("alphaone.md", pane.Sidebar.MutationName);
        Assert.Equal(1, import.WorkerRuns);
    });

    /// <summary>Rule (c): Group by date on, Today closed, the keys on
    /// a.md in its own group, an arrival that chooses nothing, then the Duplicate button. With
    /// nothing chosen before it, the copy's seat chooses the copy, as a choice in the tree would
    /// let it. The copy is seated in the closed Today group and the actions take it, so while the
    /// reader cannot reach its row Copy path is off, the palette's row has the sentence, and a
    /// press that still reaches it says that sentence and copies nothing. The Delete button is
    /// off too, and Delete run anyway stages nothing: a.md and the copy stay on disk. Today
    /// opened, with no key moving, the copy is the row again and Copy path copies its path. Copy
    /// path, as in <see cref="ARebuiltRowInAClosedGroupIsNeverSeated"/>: its Execute does not ask
    /// CanExecute, so the press reaches the refusal. Main copied the hidden
    /// copy's path at once; the change before this fix left the actions on a.md, the row the
    /// keys had arrived on.</summary>
    [Fact]
    public void AHiddenCopyIsRefusedUntilItsGroupOpens() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        File.SetLastWriteTime(Path.Combine(host.Root, "a.md"), new DateTime(2020, 1, 6, 12, 0, 0));
        using (var scan = new CancelToken())
        {
            _ = host.Session.Rescan(scan);
        }

        using var pane = new KeysPane(host);
        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        FileTreeNodeViewModel today = pane.GroupHolding("b.md");
        Assert.NotSame(today, pane.GroupHolding("a.md"));
        today.IsExpanded = false;
        host.Settle();
        _ = pane.KeysOnRowUnder(pane.GroupHolding("a.md"), "a.md");
        pane.DuplicateByItsButton(copy: "a copy.md");
        FileTreeNodeViewModel copyGroup = pane.GroupHolding("a copy.md");
        Assert.False(copyGroup.IsExpanded, "premise: the copy's group is open");
        Assert.False(((UIElement)host.Shell.FindName("FilesTree")).IsKeyboardFocusWithin, "premise: the keys went to the tree");
        int said = pane.Said.Count;
        Assert.False(pane.Sidebar.CopyPathCommand.CanExecute(null), "Copy path is on for a copy the reader cannot reach");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.CopyPath));

        pane.Sidebar.CopyPathCommand.Execute(null);
        host.Settle();

        Assert.Empty(pane.Copied);
        Assert.Single(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable { Reason: SlateCommandRegistrar.UnavailableReason });
        pane.AssertOnDisk("a.md", "a copy.md", "b.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        Assert.False(delete.IsEnabled, "the Delete button is on for a copy the reader cannot reach");
        pane.Sidebar.DeleteCommand.Execute(null);
        pane.SettleTheTrash();
        Assert.Empty(pane.Staged);
        pane.AssertOnDisk("a.md", "a copy.md", "b.md");

        copyGroup.IsExpanded = true;
        host.Settle();

        pane.RunCommand(pane.Sidebar.CopyPathCommand);
        Assert.Equal(new[] { "a copy.md" }, pane.Copied);
    });

    /// <summary>New note with the keys on a filter
    /// result, a name typed for it, then Rename by its button or the palette. While the box names
    /// the new note, Rename takes it, as the box's Enter does: the new note takes the name, the
    /// result keeps its own, and the sentence names the new note. Predicted green on main, whose
    /// Rename took the selection, the new note; the change before this fix renamed the
    /// result.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RenameAfterANewNoteFromTheResultsRenamesTheNewNote(bool fromThePalette) => RunSta(() =>
    {
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        _ = pane.KeysOnListRow(pane.FilterResultsList, "alphaone.md");
        string created = NewNoteNamed(host, pane, "notes.md");
        int said = pane.Said.Count;

        RenameByItsButtonOrThePalette(pane, fromThePalette);

        AssertTheNewNoteTookTheName(host, pane, created, said, "alphaone.md", "alphatwo.md", "b.md");
    });

    /// <summary>As
    /// <see cref="RenameAfterANewNoteFromTheResultsRenamesTheNewNote"/>, from a dual pane row. The
    /// new note goes in the selected folder, open in the tree so the create can arm the box for
    /// it; Rename takes it, and the dual pane row keeps its name. Predicted green on main; the
    /// change before this fix renamed the dual pane row.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RenameAfterANewNoteFromADualPaneRowRenamesTheNewNote(bool fromThePalette) => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Expand("f");
        pane.Select("f");
        _ = pane.KeysOnListRow(pane.DualPane, "f/y.md");
        string created = NewNoteNamed(host, pane, "notes.md");
        int said = pane.Said.Count;

        RenameByItsButtonOrThePalette(pane, fromThePalette);

        AssertTheNewNoteTookTheName(host, pane, created, said, "f/x.md", "f/y.md", "b.md");
    });

    /// <summary>Group by date on, Today closed, the keys on a.md in its
    /// own group, then New note. The new note lands in the closed Today group with no row the
    /// keys can reach, so the keys stay on a.md; the box names the new note, and Rename takes
    /// it, not a.md. Predicted green on main; the change before this fix renamed a.md.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RenameAfterANewNoteInAClosedGroupRenamesTheNewNote(bool fromThePalette) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        File.SetLastWriteTime(Path.Combine(host.Root, "a.md"), new DateTime(2020, 1, 6, 12, 0, 0));
        using (var scan = new CancelToken())
        {
            _ = host.Session.Rescan(scan);
        }

        using var pane = new KeysPane(host);
        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        FileTreeNodeViewModel today = pane.GroupHolding("b.md");
        Assert.NotSame(today, pane.GroupHolding("a.md"));
        today.IsExpanded = false;
        host.Settle();
        _ = pane.KeysOnRowUnder(pane.GroupHolding("a.md"), "a.md");
        string created = NewNoteNamed(host, pane, "notes.md");
        int said = pane.Said.Count;

        RenameByItsButtonOrThePalette(pane, fromThePalette);

        AssertTheNewNoteTookTheName(host, pane, created, said, "a.md", "b.md");
    });

    /// <summary>The keys on a.md's row, a new name typed, then Rename by its
    /// button. Slate's own rename carries the record without asking the File actions' states, so
    /// the keys stay on Rename through its sentence, and the publication that lists aa.md asks
    /// again and finds Rename on. Predicted green on main; the change before this fix turned
    /// Rename off at the carry, and the keys went to the File actions group before the
    /// sentence.</summary>
    [Fact]
    public void RenameByItsButtonKeepsTheKeysOnRename() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("a.md");
        var tree = (TreeView)host.Shell.FindName("FilesTree");
        pane.TakeTheKeys((TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(pane.Node("a.md"))
            ?? throw new InvalidOperationException("a.md has no shown row")));
        pane.Sidebar.MutationName = "aa.md";
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        pane.TakeTheKeys(rename);
        int said = pane.Said.Count;

        Invoke(rename);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Said.Skip(said).Any(e => IsARenameTo(e, "aa.md")), TimeSpan.FromSeconds(30)),
            "the rename's sentence was never said");
        Assert.True(ReferenceEquals(rename, Keyboard.FocusedElement), $"the keys left Rename by its sentence (they are on {Keyboard.FocusedElement})");
        pane.SettleThePublication();

        Assert.True(File.Exists(Path.Combine(host.Root, "aa.md")), "premise: the rename did not land on aa.md");
        Assert.True(ReferenceEquals(rename, Keyboard.FocusedElement), $"the keys left Rename after the publication (they are on {Keyboard.FocusedElement})");
        Assert.True(rename.IsEnabled, "Rename stayed off after the publication listed aa.md");
    });

    /// <summary>The keys from a row a key chose in one of three open folders,
    /// then into the
    /// filter field, then Collapse All. Each folder closed asks the File actions' states again;
    /// Collapse All holds them, so Delete's state changes once, at its end, for the state it ends
    /// in (off: the row is hidden). A count, not a time. Red on main, which never asks (Delete
    /// stays on for the hidden row), and on the change before this fix, which asked once a
    /// folder.</summary>
    [Fact]
    public void CollapseAllAsksTheActionsOnce() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("g/y.md", "# Y\n"), ("h/z.md", "# Z\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Expand("f");
        pane.Expand("g");
        pane.Expand("h");
        pane.Select("b.md");
        pane.Choose(pane.KeysOnNestedTreeRowUnselected("f", "f/x.md"));
        pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));
        int raises = 0;
        void Counted(object? sender, EventArgs e) => raises++;
        pane.Sidebar.DeleteCommand.CanExecuteChanged += Counted;
        try
        {
            pane.RunCommand(pane.Sidebar.CollapseAllCommand);
        }
        finally
        {
            pane.Sidebar.DeleteCommand.CanExecuteChanged -= Counted;
        }

        Assert.Equal(1, raises);
        Assert.False(pane.Sidebar.DeleteCommand.CanExecute(null), "Delete can still run for a row Collapse All hid");
    });

    /// <summary>A pin set, the keys on a date group's header and a key pressed
    /// there, which chooses it, then into the filter field, and Group by date turned off. The
    /// chosen header is gone, so no
    /// shown list holds their row: Unpin All in Folder is off with the palette's sentence, and a
    /// press that still reaches it says that sentence and leaves the pin. Main and the change
    /// before this fix unpinned in the selection's folder.</summary>
    [Fact]
    public void UnpinAllIsOffOnceTheHeaderTheKeysCameFromIsGone() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        _ = pane.KeysOnTreeRowUnselected("a.md");
        pane.Select("a.md");
        pane.RunCommand(pane.Sidebar.PinCommand);
        Assert.Contains("a.md", pane.Sidebar.PinnedForTests);
        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        pane.Choose(pane.KeysOnGroupHeader());
        pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));

        pane.Sidebar.GroupByDate = false;
        pane.SettleThePublication();
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.IsGroupHeader);
        int said = pane.Said.Count;

        Assert.False(pane.Sidebar.UnpinAllCommand.CanExecute(null), "Unpin All in Folder came on for the selection's folder once the header went");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.UnpinAllInFolder));
        pane.Sidebar.UnpinAllCommand.Execute(null);
        host.Settle();
        Assert.Contains("a.md", pane.Sidebar.PinnedForTests);
        Assert.Single(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable { Reason: SlateCommandRegistrar.UnavailableReason });
    });

    /// <summary>The name box filled from the selected a.md, then a.md deleted
    /// outside Slate and the rescan published. No list holds its row, so the box names no file:
    /// Escape in it during an import is the import's, as on main, and the import is cancelled.
    /// The change before this fix kept Escape for the box, which gave back the dead name, and the
    /// import ran.</summary>
    [Fact]
    public void EscapeInTheNameBoxAfterAnOutsideDeleteCancelsTheImport() => RunSta(() =>
    {
        using var import = new PendingImport();
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host, import);
        pane.Select("a.md");
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.TakeTheKeys(nameBox);
        Assert.Equal("a.md", nameBox.Text);
        File.Delete(Path.Combine(host.Root, "a.md"));
        using (var scan = new CancelToken())
        {
            _ = host.Session.Rescan(scan);
        }

        Task<ulong> refresh = pane.Sidebar.RefreshForRescanAsync(reportCount: false, CancellationToken.None);
        Assert.True(PumpedDispatcher.PumpUntil(() => refresh.IsCompleted, TimeSpan.FromSeconds(30)), "the rescan's tree refresh never published");
        host.Settle();
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == "a.md");
        pane.TakeTheKeys(nameBox);
        pane.Sidebar.ImportCommand.Execute(null);
        Assert.True(pane.Sidebar.IsImporting, "premise: the import is not running");

        Assert.True(Press(nameBox, Key.Escape), "Escape in the name box went unhandled");
        import.HandOverTheSource();
        PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
        host.Settle();

        Assert.Equal(0, import.WorkerRuns);
    });

    /// <summary>Rename by its button renames a.md to b.md, and the
    /// reader types c.md in the name box before the tree's publication lands. The rename carried
    /// the box to b.md, so the publication's seat of b.md keeps the name the reader typed, and
    /// Enter in the box then renames b.md to c.md. The second row moves the keys to the editor
    /// before the publication lands: the row the keys were on ends there, and the choice the
    /// rename carried to b.md stays, since the selection is still a.md's row; the box, which
    /// names b.md already, still keeps c.md. Main and the change before this fix gave the box
    /// b.md over c.md; with the keys in the editor, so did the change before this one. The
    /// button's Invoke only queues its click, so the fact settles the window before it looks for
    /// b.md on disk;
    /// the held tree work keeps the publication, not the rename, waiting.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANameTypedBeforeTheRenamesPublicationStaysInTheBox(bool keysToTheEditor) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("x.md", "# X\n"));
        using var pane = new KeysPane(host);
        pane.Select("a.md");
        var tree = (TreeView)host.Shell.FindName("FilesTree");
        pane.TakeTheKeys((TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(pane.Node("a.md"))
            ?? throw new InvalidOperationException("a.md has no shown row")));
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.Sidebar.MutationName = "b.md";
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        pane.TakeTheKeys(rename);
        pane.HoldTreeWork();

        Invoke(rename);
        host.Settle();
        Assert.True(File.Exists(Path.Combine(host.Root, "b.md")), "premise: the rename did not land on b.md");
        Assert.False(File.Exists(Path.Combine(host.Root, "a.md")), "premise: a.md is still on disk");
        Assert.Contains(pane.Sidebar.RootNodes, node => node.Path == "a.md");
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == "b.md");
        pane.TakeTheKeys(nameBox);
        Assert.Contains(pane.Sidebar.RootNodes, node => node.Path == "a.md");
        nameBox.Text = "c.md";
        Assert.Equal("c.md", pane.Sidebar.MutationName);
        if (keysToTheEditor)
        {
            Assert.True(host.Land(ShellRegionKind.Editor) || host.Land(ShellRegionKind.EmptyEditor), "premise: the editor region took no keys");
            host.Settle();
            Assert.True(((UIElement)host.Shell.FindName("ContentPaneBorder")).IsKeyboardFocusWithin, "premise: the keys are not in the editor region");
            Assert.Contains(pane.Sidebar.RootNodes, node => node.Path == "a.md");
            Assert.Equal("c.md", pane.Sidebar.MutationName);
        }

        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.Equal("b.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal("c.md", nameBox.Text);
        Assert.Equal("c.md", pane.Sidebar.MutationName);
        pane.AssertOnDisk("b.md", "x.md");

        pane.TakeTheKeys(nameBox);
        Assert.True(Press(nameBox, Key.Enter), "Enter in the name box went unhandled");
        pane.SettleThePublication();

        Assert.False(File.Exists(Path.Combine(host.Root, "b.md")), "Enter did not rename b.md");
        pane.AssertOnDisk("c.md", "x.md");
    });

    /// <summary>A pick made before the publication follows its file: with the dual pane on and docs selected,
    /// docs is renamed to papers while the tree's work is held, and the reader picks the pane's
    /// docs/b.md row with Down before the publication lands. That row's file moved, so the
    /// publication's listing of papers seats papers/b.md in its place, silently, and the keys'
    /// record and the name box follow it as Slate's own rename carries them. pick: the
    /// selection is papers/b.md, a row of the new listing, and the keys land on that row, not
    /// on the list's first: the relist took the list's own selection, so the pane's own landing
    /// takes the sidebar's. Copy path then copies papers/b.md, and nothing is said or opened.
    /// typed-name: the keys go to the name box and c.md is typed
    /// there before the publication; Enter then renames papers/b.md to c.md. reused-path: box
    /// is renamed to docs in the same held window, so a file is at docs/b.md again, and the
    /// keys go to the editor before the publication; Delete then stages papers/b.md, never
    /// docs/b.md, which stays on disk. Before, the selection stayed on the gone docs/b.md row:
    /// the actions took a path that was gone or, once another file held it, that
    /// file.</summary>
    [Theory]
    [InlineData("pick")]
    [InlineData("typed-name")]
    [InlineData("reused-path")]
    public void AGoneDualPaneRowPickedBeforeThePublicationFollowsItsFile(string step) => RunSta(() =>
    {
        using var host = new ShownShell(("docs/a.md", "# A\n"), ("docs/b.md", "# B\n"), ("box/b.md", "# Box B\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("docs");
        Assert.Equal(new[] { "docs/a.md", "docs/b.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        pane.HoldTreeWork();
        pane.Sidebar.MutationName = "papers";
        Assert.True(pane.Sidebar.TryRenameSelected(), "premise: docs was not renamed");
        if (step == "reused-path")
        {
            pane.Sidebar.MutationName = "docs";
            Assert.True(pane.Sidebar.TryRenameRow(pane.Node("box")), "premise: box was not renamed to docs");
            Assert.True(File.Exists(Path.Combine(host.Root, "docs", "b.md")), "premise: no file is at docs/b.md again");
        }

        ListBoxItem first = pane.KeysOnListRow(pane.DualPane, "docs/a.md");
        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.None,
            () => Assert.True(Press(first, Key.Down), "Down on the dual pane's first row went unhandled"));
        host.Settle();
        Assert.Equal("docs/b.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Contains(pane.Sidebar.DualPaneFiles, row => ReferenceEquals(row, pane.Sidebar.SelectedNode));
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        if (step == "typed-name")
        {
            pane.TakeTheKeys(nameBox);
            nameBox.Text = "c.md";
            Assert.Equal("c.md", pane.Sidebar.MutationName);
        }
        else if (step == "reused-path")
        {
            Assert.True(host.Land(ShellRegionKind.Editor) || host.Land(ShellRegionKind.EmptyEditor), "premise: the editor region took no keys");
            host.Settle();
            Assert.True(((UIElement)host.Shell.FindName("ContentPaneBorder")).IsKeyboardFocusWithin, "premise: the keys are not in the editor region");
        }

        int said = pane.Said.Count;
        int opened = pane.Opened.Count;

        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
        Assert.Empty(pane.Opened.Skip(opened));
        switch (step)
        {
            case "typed-name":
                pane.TakeTheKeys(nameBox);
                Assert.True(Press(nameBox, Key.Enter), "Enter in the name box went unhandled");
                pane.SettleThePublication();
                Assert.True(File.Exists(Path.Combine(host.Root, "papers", "c.md")), "Enter did not rename papers/b.md to c.md");
                Assert.False(File.Exists(Path.Combine(host.Root, "papers", "b.md")), "papers/b.md is still on disk");
                pane.AssertOnDisk("papers/a.md", "box/b.md");
                break;
            case "reused-path":
                pane.RunCommand(pane.Sidebar.DeleteCommand);
                pane.SettleTheTrash();
                Assert.Equal(new[] { "papers/b.md" }, pane.Staged);
                pane.AssertOnDisk("docs/b.md", "papers/a.md", "papers/b.md");
                break;
            default:
                Assert.Equal("papers/b.md", pane.Sidebar.SelectedNode?.Path);
                Assert.Contains(pane.Sidebar.DualPaneFiles, row => ReferenceEquals(row, pane.Sidebar.SelectedNode));
                Assert.Equal(new[] { "papers/a.md", "papers/b.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
                pane.AssertTheKeysAreIn(pane.DualPane, "in the dual pane", nameBox);
                ListBoxItem keys = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
                Assert.Equal("papers/b.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(keys.DataContext).Path);
                pane.RunFromThePalette(ChordTable.Ids.CopyPath);
                Assert.Equal(new[] { "papers/b.md" }, pane.Copied);
                break;
        }
    });

    /// <summary>A pick of a folder note follows it to its new name:
    /// with the dual pane on and docs selected, docs is renamed to papers while the tree's work
    /// is held, and core renames its folder note docs/docs.md to papers/papers.md with it. The
    /// reader picks the pane's docs/docs.md row with Down before the publication lands. The
    /// publication's listing of papers seats papers/papers.md in its place, silently, the keys
    /// land on that row, and the name box, which showed docs.md, shows papers.md. Copy path then
    /// copies papers/papers.md. The follow looked for papers/docs.md, a path no file has, and
    /// the selection let go.</summary>
    [Fact]
    public void APickedFolderNoteFollowsItsFileToItsNewName() => RunSta(() =>
    {
        using var host = new ShownShell(("docs/a.md", "# A\n"), ("docs/docs.md", "# Docs\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("docs");
        Assert.Equal(new[] { "docs/a.md", "docs/docs.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        pane.HoldTreeWork();
        pane.Sidebar.MutationName = "papers";
        Assert.True(pane.Sidebar.TryRenameSelected(), "premise: docs was not renamed");
        Assert.True(File.Exists(Path.Combine(host.Root, "papers", "papers.md")), "premise: the rename left the folder note at its old name");

        ListBoxItem first = pane.KeysOnListRow(pane.DualPane, "docs/a.md");
        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.None,
            () => Assert.True(Press(first, Key.Down), "Down on the dual pane's first row went unhandled"));
        host.Settle();
        Assert.Equal("docs/docs.md", pane.Sidebar.SelectedNode?.Path);
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        Assert.Equal("docs.md", nameBox.Text);
        int said = pane.Said.Count;
        int opened = pane.Opened.Count;

        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.Equal("papers/papers.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Contains(pane.Sidebar.DualPaneFiles, row => ReferenceEquals(row, pane.Sidebar.SelectedNode));
        Assert.Equal(new[] { "papers/a.md", "papers/papers.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        pane.AssertTheKeysAreIn(pane.DualPane, "in the dual pane", nameBox);
        ListBoxItem keys = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("papers/papers.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(keys.DataContext).Path);
        Assert.Equal("papers.md", nameBox.Text);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
        Assert.Empty(pane.Opened.Skip(opened));
        pane.RunFromThePalette(ChordTable.Ids.CopyPath);
        Assert.Equal(new[] { "papers/papers.md" }, pane.Copied);
    });

    /// <summary>The follow leaves the tree's own row alone: with the dual pane on, docs is
    /// picked, which lists its files, then z.md, whose row takes the keys and the tree's own
    /// selection. With the tree's work held, the checked docs is moved into box, which is
    /// collapsed, and the reader picks the pane's docs/b.md with Down before the publication
    /// lands. The publication seats box/docs/b.md, the new listing's row, silently, and z.md
    /// keeps the tree's own selection, as the pick of a list's row leaves it. The keys go to the
    /// name box and the pane is turned off: the tree shows no row at box/docs/b.md, so the pane
    /// hands the selection to z.md, the tree's own row, and the name box names z.md. Nothing is
    /// said or opened. A follow whose seat took the tree's selection as well left nothing
    /// selected once the pane was turned off.</summary>
    [Fact]
    public void TheDualPanesFollowLeavesTheTreesOwnRowSelected() => RunSta(() =>
    {
        using var host = new ShownShell(("docs/a.md", "# A\n"), ("docs/b.md", "# B\n"), ("box/c.md", "# C\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("docs");
        Assert.Equal(new[] { "docs/a.md", "docs/b.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        pane.Select("z.md");
        var tree = (TreeView)host.Shell.FindName("FilesTree");
        pane.TakeTheKeys((TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(pane.Node("z.md"))
            ?? throw new InvalidOperationException("z.md has no shown row")));
        Assert.True(pane.Node("z.md").IsSelected, "premise: z.md's row does not hold the tree's own selection");
        Assert.Equal(new[] { "docs/a.md", "docs/b.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        Assert.False(pane.Node("box").IsExpanded, "premise: the destination is open");
        pane.HoldTreeWork();
        pane.Node("docs").IsBatchSelected = true;
        pane.Sidebar.MoveDestination = "box";
        pane.Sidebar.BatchMoveCommand.Execute(null);
        Assert.True(Directory.Exists(Path.Combine(host.Root, "box", "docs")), "premise: docs was not moved into box");

        ListBoxItem first = pane.KeysOnListRow(pane.DualPane, "docs/a.md");
        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.None,
            () => Assert.True(Press(first, Key.Down), "Down on the dual pane's first row went unhandled"));
        host.Settle();
        Assert.Equal("docs/b.md", pane.Sidebar.SelectedNode?.Path);
        Assert.True(pane.Node("z.md").IsSelected, "premise: the pick of the pane's row took the tree's own selection from z.md");
        int said = pane.Said.Count;
        int opened = pane.Opened.Count;

        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.Equal("box/docs/b.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Contains(pane.Sidebar.DualPaneFiles, row => ReferenceEquals(row, pane.Sidebar.SelectedNode));
        Assert.True(pane.Node("z.md").IsSelected, "the follow's seat took the tree's own selection from z.md");
        Assert.Same(pane.Node("z.md"), tree.SelectedItem);
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.TakeTheKeys(nameBox);

        pane.Sidebar.IsDualPaneEnabled = false;
        host.Settle();

        Assert.Same(pane.Node("z.md"), pane.Sidebar.SelectedNode);
        Assert.True(pane.Node("z.md").IsSelected, "the hand-off left z.md's row unselected");
        Assert.Equal("z.md", nameBox.Text);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
        Assert.Empty(pane.Opened.Skip(opened));
    });

    /// <summary>The follow belongs to the listing it was noted for:
    /// with the dual pane on and docs selected, docs is renamed to papers and box to docs while
    /// the tree's work is held, so the old docs path names the former box. The reader picks z.md,
    /// then the tree's docs row, which lists afresh the files now at docs, and that listing's
    /// docs/b.md with Down; the keys go to the editor. The fresh listing drops the record of where
    /// the first docs moved, so the publication seats nothing in the pick's place: Delete stages
    /// docs/b.md, the former box's file, and Enter in the name box renames it to c.md, while
    /// papers/b.md stays as it was. A record kept past the fresh listing took it for the first
    /// docs and moved the selection to papers/b.md, and both actions took that other
    /// file.</summary>
    [Fact]
    public void ARowOfAListingTakenAfterTheMoveKeepsItsFile() => RunSta(() =>
    {
        using var host = new ShownShell(("docs/a.md", "# A\n"), ("docs/b.md", "# B\n"), ("box/a.md", "# Box A\n"), ("box/b.md", "# Box B\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("docs");
        FileTreeNodeViewModel[] listedFirst = [.. pane.Sidebar.DualPaneFiles];
        Assert.Equal(new[] { "docs/a.md", "docs/b.md" }, listedFirst.Select(row => row.Path));
        pane.HoldTreeWork();
        pane.Sidebar.MutationName = "papers";
        Assert.True(pane.Sidebar.TryRenameSelected(), "premise: docs was not renamed");
        pane.Sidebar.MutationName = "docs";
        Assert.True(pane.Sidebar.TryRenameRow(pane.Node("box")), "premise: box was not renamed to docs");
        pane.Select("z.md");
        pane.Select("docs");
        Assert.Equal(new[] { "docs/a.md", "docs/b.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        Assert.DoesNotContain(pane.Sidebar.DualPaneFiles, row => listedFirst.Any(old => ReferenceEquals(old, row)));
        ListBoxItem top = pane.KeysOnListRow(pane.DualPane, "docs/a.md");
        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.None,
            () => Assert.True(Press(top, Key.Down), "Down on the dual pane's first row went unhandled"));
        host.Settle();
        Assert.Equal("docs/b.md", pane.Sidebar.SelectedNode?.Path);
        Assert.True(host.Land(ShellRegionKind.Editor) || host.Land(ShellRegionKind.EmptyEditor), "premise: the editor region took no keys");
        host.Settle();

        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        pane.RunCommand(pane.Sidebar.DeleteCommand);
        pane.SettleTheTrash();
        Assert.Equal(new[] { "docs/b.md" }, pane.Staged);
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.TakeTheKeys(nameBox);
        nameBox.Text = "c.md";
        Assert.True(Press(nameBox, Key.Enter), "Enter in the name box went unhandled");
        pane.SettleThePublication();
        Assert.True(File.Exists(Path.Combine(host.Root, "docs", "c.md")), "Enter did not rename docs/b.md to c.md");
        Assert.Contains("Box B", File.ReadAllText(Path.Combine(host.Root, "docs", "c.md")));
        Assert.False(File.Exists(Path.Combine(host.Root, "docs", "b.md")), "docs/b.md is still on disk");
        Assert.Equal("# B", File.ReadAllText(Path.Combine(host.Root, "papers", "b.md")).Trim());
        pane.AssertOnDisk("docs/a.md", "papers/a.md");
    });

    /// <summary>A dual pane turned off holds nothing: with the pane on
    /// and docs selected, docs is renamed to papers and box to docs while the tree's work is
    /// held, so the old docs path names the former box. The pane is turned off, z.md is picked
    /// and the publication lands. Turned on again, the pane cannot read its folder: it shows no
    /// row and says "Could not load folder files". Delete then stages z.md, the chosen row, and
    /// docs/b.md and papers/b.md keep their bytes. The pane kept its old rows while off, and the
    /// failed read showed them again, docs/b.md among them, a row whose path names the former
    /// box's file.</summary>
    [Fact]
    public void ADualPaneTurnedOnWhoseReadFailsShowsNoOldRows() => RunSta(() =>
    {
        using var host = new ShownShell(("docs/a.md", "# A\n"), ("docs/b.md", "# B\n"), ("box/a.md", "# Box A\n"), ("box/b.md", "# Box B\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("docs");
        Assert.Equal(new[] { "docs/a.md", "docs/b.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        pane.HoldTreeWork();
        pane.Sidebar.MutationName = "papers";
        Assert.True(pane.Sidebar.TryRenameSelected(), "premise: docs was not renamed");
        pane.Sidebar.MutationName = "docs";
        Assert.True(pane.Sidebar.TryRenameRow(pane.Node("box")), "premise: box was not renamed to docs");
        pane.Sidebar.IsDualPaneEnabled = false;
        host.Settle();
        pane.Select("z.md");
        pane.ReleaseTreeWork();
        pane.SettleThePublication();
        pane.Sidebar.DualPaneFilesPageForTests = (_, _, _) => throw new VaultException.Io("listing refused");
        int said = pane.Said.Count;

        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();

        Assert.Empty(pane.Sidebar.DualPaneFiles);
        Assert.StartsWith("Could not load folder files", pane.Sidebar.Status, StringComparison.Ordinal);
        Assert.Contains(
            pane.Said.Skip(said),
            e => e is A11yEvent.HostComposed composed && composed.Text.StartsWith("Could not load folder files", StringComparison.Ordinal));
        Assert.True(host.Land(ShellRegionKind.Editor) || host.Land(ShellRegionKind.EmptyEditor), "premise: the editor region took no keys");
        host.Settle();
        pane.RunCommand(pane.Sidebar.DeleteCommand);
        pane.SettleTheTrash();
        Assert.Equal(new[] { "z.md" }, pane.Staged);
        Assert.Equal("# Box B", File.ReadAllText(Path.Combine(host.Root, "docs", "b.md")).Trim());
        Assert.Equal("# B", File.ReadAllText(Path.Combine(host.Root, "papers", "b.md")).Trim());
        pane.AssertOnDisk("docs/a.md", "papers/a.md", "z.md");
    });

    /// <summary>The name box after the dual pane is turned off: the pane lists docs, the reader
    /// picks its docs/b.md with Down, the keys go to the name box and c.md is typed there, and
    /// the pane is turned off, which hands the selection to the tree, and a pane turned off
    /// holds no rows. same-file: docs is open in the tree, so the hand-off selects docs/b.md's
    /// own tree row, the box keeps c.md, and Enter renames docs/b.md to c.md (a guard).
    /// other-row: docs is closed, and z.md is picked in the tree with the keys on its row, so it
    /// holds the tree's own selection, and the hand-off selects z.md. folder: docs is closed and
    /// holds the tree's own selection, the keys on its row, and the hand-off selects docs. In
    /// those two the box names the row the hand-off selects, as main's seat names it,
    /// so Enter asks core to rename that row to its own name, core refuses, and the
    /// one thing said is main's "Rename failed: destination equals source"; no file's name
    /// changes. The hand-off takes only a row the tree shows selected, and a pick by the setter
    /// alone selects no row in the tree, as the reader's own pick does. Before, the box kept
    /// c.md for docs/b.md, a file no shown list holds a row for, and Enter said the palette's
    /// sentence for an unavailable command.</summary>
    [Theory]
    [InlineData("same-file")]
    [InlineData("other-row")]
    [InlineData("folder")]
    public void TheDualPaneTurnedOffNamesTheBoxAfterTheRowItHandsTheSelectionTo(string handOff) => RunSta(() =>
    {
        using var host = new ShownShell(("docs/a.md", "# A\n"), ("docs/b.md", "# B\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("docs");
        Assert.Equal(new[] { "docs/a.md", "docs/b.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        if (handOff == "same-file")
        {
            pane.Expand("docs");
        }
        else
        {
            if (handOff == "other-row")
            {
                pane.Select("z.md");
            }

            string treeRow = handOff == "other-row" ? "z.md" : "docs";
            var tree = (TreeView)host.Shell.FindName("FilesTree");
            pane.TakeTheKeys((TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(pane.Node(treeRow))
                ?? throw new InvalidOperationException($"{treeRow} has no shown row")));
            Assert.True(pane.Node(treeRow).IsSelected, $"premise: {treeRow}'s row does not hold the tree's own selection");
            Assert.Equal(treeRow, pane.Sidebar.SelectedNode?.Path);
            Assert.Equal(new[] { "docs/a.md", "docs/b.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        }

        ListBoxItem top = pane.KeysOnListRow(pane.DualPane, "docs/a.md");
        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.None,
            () => Assert.True(Press(top, Key.Down), "Down on the dual pane's first row went unhandled"));
        host.Settle();
        Assert.Equal("docs/b.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Contains(pane.Sidebar.DualPaneFiles, row => ReferenceEquals(row, pane.Sidebar.SelectedNode));
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.TakeTheKeys(nameBox);
        nameBox.Text = "c.md";
        Assert.Equal("c.md", pane.Sidebar.MutationName);

        pane.Sidebar.IsDualPaneEnabled = false;
        host.Settle();

        string handed = handOff switch { "same-file" => "docs/b.md", "other-row" => "z.md", _ => "docs" };
        Assert.Same(pane.Node(handed), pane.Sidebar.SelectedNode);
        string boxed = handOff == "same-file" ? "c.md" : pane.Node(handed).Name;
        Assert.Equal(boxed, nameBox.Text);
        Assert.Equal(boxed, pane.Sidebar.MutationName);
        pane.TakeTheKeys(nameBox);
        int said = pane.Said.Count;
        Assert.True(Press(nameBox, Key.Enter), "Enter in the name box went unhandled");
        pane.SettleThePublication();

        if (handOff == "same-file")
        {
            Assert.Equal("# B", File.ReadAllText(Path.Combine(host.Root, "docs", "c.md")).Trim());
            Assert.False(File.Exists(Path.Combine(host.Root, "docs", "b.md")), "docs/b.md is still on disk");
        }
        else
        {
            A11yEvent spoken = Assert.Single(pane.Said.Skip(said));
            Assert.Equal("Rename failed: destination equals source", Assert.IsType<A11yEvent.HostComposed>(spoken).Text);
            Assert.Equal("# B", File.ReadAllText(Path.Combine(host.Root, "docs", "b.md")).Trim());
            Assert.False(File.Exists(Path.Combine(host.Root, "docs", "c.md")), "Enter renamed docs/b.md to c.md");
            Assert.False(File.Exists(Path.Combine(host.Root, "c.md")), "Enter wrote c.md");
        }

        Assert.Equal("# A", File.ReadAllText(Path.Combine(host.Root, "docs", "a.md")).Trim());
        Assert.Equal("# Z", File.ReadAllText(Path.Combine(host.Root, "z.md")).Trim());
    });

    /// <summary>The box's Escape: f/sierra.md picked, a filter on, the
    /// keys on the result kilo.md, so the box names kilo.md. Deleted outside Slate and the rescan
    /// published, no list holds its row. Escape in the box gives it the selection's name and
    /// names the selection, so its text and its file agree; the keys go to the filter field,
    /// since the filter hides the tree. Enter then asks to rename the selection to its own name,
    /// which core refuses, so the reader hears "Rename failed: destination equals source" and no
    /// file's name changes. In the second row kilo.md comes back at its path before Enter, and
    /// Enter still leaves it alone. The change
    /// before this fix gave the box sierra.md for kilo.md, and Enter renamed kilo.md to
    /// sierra.md. Main never named a row that is not the selection in the box.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EscapeInTheNameBoxAfterItsFileWentNamesTheSelection(bool theFileComesBack) => RunSta(() =>
    {
        using var host = new ShownShell(("kilo.md", "# Kilo\n"), ("f/sierra.md", "# Sierra\n"));
        using var pane = new KeysPane(host);
        pane.Expand("f");
        pane.Select("f/sierra.md");
        pane.Filter("kilo", shown: ["kilo.md"]);
        _ = pane.KeysOnListRow(pane.FilterResultsList, "kilo.md");
        Assert.Equal("kilo.md", pane.Sidebar.MutationName);
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.TakeTheKeys(nameBox);
        File.Delete(Path.Combine(host.Root, "kilo.md"));
        RescanAndPublish();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.FilterResults.All(row => row.Path != "kilo.md"), TimeSpan.FromSeconds(30)),
            "premise: the filter still lists kilo.md");
        host.Settle();
        Assert.Equal("kilo.md", nameBox.Text);
        pane.TakeTheKeys(nameBox);

        Assert.True(Press(nameBox, Key.Escape), "Escape in the name box went unhandled");
        host.Settle();

        Assert.Equal("f/sierra.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal("sierra.md", nameBox.Text);
        if (theFileComesBack)
        {
            File.WriteAllText(Path.Combine(host.Root, "kilo.md"), "# Kilo\n");
            RescanAndPublish();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => pane.Sidebar.FilterResults.Any(row => row.Path == "kilo.md"), TimeSpan.FromSeconds(30)),
                "premise: the filter never listed kilo.md again");
            host.Settle();
            Assert.Equal("sierra.md", nameBox.Text);
        }

        pane.TakeTheKeys(nameBox);
        int said = pane.Said.Count;
        _ = Press(nameBox, Key.Enter);
        pane.SettleThePublication();

        Assert.False(File.Exists(Path.Combine(host.Root, "sierra.md")), "Enter gave a file the selection's name");
        pane.AssertOnDisk("f/sierra.md");
        Assert.Equal(theFileComesBack, File.Exists(Path.Combine(host.Root, "kilo.md")));
        // The box names the selection: Enter asks core to rename f/sierra.md to its own name.
        Assert.Contains(pane.Said.Skip(said), e => e is A11yEvent.HostComposed { Text: "Rename failed: destination equals source" });

        void RescanAndPublish()
        {
            using (var scan = new CancelToken())
            {
                _ = host.Session.Rescan(scan);
            }

            Task<ulong> refresh = pane.Sidebar.RefreshForRescanAsync(reportCount: false, CancellationToken.None);
            Assert.True(PumpedDispatcher.PumpUntil(() => refresh.IsCompleted, TimeSpan.FromSeconds(30)), "the rescan's tree refresh never published");
            host.Settle();
        }
    });

    /// <summary>The undo: Rename by its button renames a.md to b.md, its
    /// publication settles, then Undo renames it back. A box that shows the file's own name
    /// follows it back to a.md, as on main; a name the reader typed before the undo stays, where
    /// main gave the box a.md over it. The first row guards the carry of the box's text: without
    /// it, the box kept b.md for the file a.md.</summary>
    [Theory]
    [InlineData(null, "a.md")]
    [InlineData("q.md", "q.md")]
    public void TheUndoOfARenameGivesTheBoxItsOldNameUnlessANameWasTyped(string? typed, string shown) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("x.md", "# X\n"));
        using var pane = new KeysPane(host);
        pane.Select("a.md");
        var tree = (TreeView)host.Shell.FindName("FilesTree");
        pane.TakeTheKeys((TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(pane.Node("a.md"))
            ?? throw new InvalidOperationException("a.md has no shown row")));
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.Sidebar.MutationName = "b.md";
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        pane.TakeTheKeys(rename);
        Invoke(rename);
        pane.SettleThePublication();
        Assert.True(File.Exists(Path.Combine(host.Root, "b.md")), "premise: the rename did not land on b.md");
        Assert.Equal("b.md", nameBox.Text);
        if (typed is not null)
        {
            pane.TakeTheKeys(nameBox);
            nameBox.Text = typed;
        }

        pane.Sidebar.UndoStructural();
        pane.SettleThePublication();

        Assert.True(File.Exists(Path.Combine(host.Root, "a.md")), "premise: the undo did not bring a.md back");
        Assert.Equal("a.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal(shown, nameBox.Text);
    });

    /// <summary>A file whose name starts with a space (made
    /// outside Slate) shows in the name box without that space, since the box trims what it is
    /// given. Rename it to b.md, undo, pick another file and the space-led file again, then redo:
    /// the box shows its file's own name, so it follows the file to b.md, as main's re-seat
    /// gives it. Comparing the box's trimmed text with the file's untrimmed name kept "a.md" for
    /// b.md, and Enter then renamed b.md back.</summary>
    [Fact]
    public void TheRedoOfARenameGivesTheBoxTheNewNameOfAFileWhoseNameStartsWithASpace() => RunSta(() =>
    {
        using var host = new ShownShell((" a.md", "# A\n"), ("x.md", "# X\n"));
        using var pane = new KeysPane(host);
        pane.Select(" a.md");
        var tree = (TreeView)host.Shell.FindName("FilesTree");
        pane.TakeTheKeys((TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(pane.Node(" a.md"))
            ?? throw new InvalidOperationException("the space-led file has no shown row")));
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        Assert.Equal("a.md", nameBox.Text);
        pane.Sidebar.MutationName = "b.md";
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        pane.TakeTheKeys(rename);
        Invoke(rename);
        pane.SettleThePublication();
        Assert.True(File.Exists(Path.Combine(host.Root, "b.md")), "premise: the rename did not land on b.md");
        pane.Sidebar.UndoStructural();
        pane.SettleThePublication();
        Assert.True(File.Exists(Path.Combine(host.Root, " a.md")), "premise: the undo did not bring the space-led file back");
        pane.Select("x.md");
        pane.Select(" a.md");
        Assert.Equal("a.md", nameBox.Text);

        pane.Sidebar.RedoStructural();
        pane.SettleThePublication();

        Assert.True(File.Exists(Path.Combine(host.Root, "b.md")), "premise: the redo did not land on b.md");
        Assert.Equal("b.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal("b.md", nameBox.Text);
    });

    /// <summary>The guard on the editor's rule, and the carry's twin in the keys' leaving:
    /// a selection a filter hides still takes the actions from the
    /// editor, as on main. b.md picked, then a filter that lists only the file whose name starts
    /// with a space, and the keys on that result, an arrival, so the name box names it without
    /// that space. The keys leaving for the editor end the row they were on, and the choice,
    /// which is the selection: the box gives back b.md's name, and Copy path copies b.md.
    /// Keeping that choice left the actions on nothing; comparing the box's trimmed text with the
    /// file's untrimmed name kept "a.md" in the box, for Enter to rename that file from the
    /// editor's side. Main's box never names a row that is not the selection.</summary>
    [Fact]
    public void TheEditorGivesTheActionsAndTheNameBackToASelectionAFilterHides() => RunSta(() =>
    {
        using var host = new ShownShell((" a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Filter("a", shown: [" a.md"]);
        _ = pane.KeysOnListRow(pane.FilterResultsList, " a.md");
        Assert.Equal("a.md", pane.Sidebar.MutationName);

        LandOutsideTheFilesPane(host, "editor");

        Assert.Equal("b.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal("b.md", pane.Sidebar.MutationName);
        pane.RunCommand(pane.Sidebar.CopyPathCommand);
        Assert.Equal(new[] { "b.md" }, pane.Copied);
    });

    /// <summary>With the dual pane on and folder f
    /// picked, a File action on the unselected folder g, the keys on it, by the palette opened by
    /// its chord there, by its button pressed by UI Automation's Invoke, which leaves the keys on
    /// g, or by its command from the row, chooses and seats g and lists g's files in the pane, as
    /// a pick of g does. It says no selection line and opens nothing. On main no File action
    /// seats a row first; the change before this fix seated g and left the pane on f's files,
    /// under "Files in selected folder".</summary>
    [Theory]
    [InlineData("palette")]
    [InlineData("button")]
    [InlineData("command")]
    public void AFolderAnActionSeatsListsItsFilesInTheDualPane(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("g/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        Assert.Equal(new[] { "f/x.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        _ = pane.KeysOnTreeRowUnselected("g");
        int said = pane.Said.Count;

        switch (route)
        {
            case "palette":
                pane.RunFromThePalettesChord(ChordTable.Ids.CopyPath);
                Assert.Equal(new[] { "g" }, pane.Copied);
                break;
            case "button":
                Button copyPath = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CopyPathCommand);
                Invoke(copyPath);
                host.Settle();
                Assert.Equal(new[] { "g" }, pane.Copied);
                break;
            default:
                pane.RunCommand(pane.Sidebar.AddShortcutCommand);
                break;
        }

        Assert.Equal("g", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal(new[] { "g/y.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
        Assert.Empty(pane.Opened);
    });

    /// <summary>The guard on a dual pane row's seat: the keys on a dual pane row, the selection
    /// its folder, and Copy path by its button pressed by UI Automation's Invoke, which leaves the
    /// keys on the row, so each press chooses it. The seat makes the row, a file, the selection,
    /// and the pane keeps the same rows, the row the keys came from among them, so a second Copy
    /// path takes it again, and nothing says the command is not available. The button's Invoke
    /// only queues its click, so each click is settled before the fact reads what it did. Main
    /// copies f, the selection.</summary>
    [Fact]
    public void ADualPaneRowsSeatLeavesThePaneAsItIs() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        FileTreeNodeViewModel[] listed = [.. pane.Sidebar.DualPaneFiles];
        ListBoxItem keys = pane.KeysOnListRow(pane.DualPane, "f/y.md");
        Button copyPath = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CopyPathCommand);

        Invoke(copyPath);
        host.Settle();

        Assert.Equal("f/y.md", pane.Sidebar.SelectedNode?.Path);
        Assert.True(listed.SequenceEqual(pane.Sidebar.DualPaneFiles, ReferenceEqualityComparer.Instance), "the seat listed the pane afresh");
        Assert.Same(listed.Single(row => row.Path == "f/y.md"), keys.DataContext);
        int said = pane.Said.Count;
        Invoke(copyPath);
        host.Settle();
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable);
        Assert.Equal(new[] { "f/y.md", "f/y.md" }, pane.Copied);
    });

    /// <summary>Folder f picked with
    /// the dual pane on, then a File action seats the unselected file b.md, which lists nothing,
    /// so the pane still lists f. A File action on f's unselected tree row then seats f, and the
    /// pane keeps its rows: they are f's files already, and a fresh listing would have dropped
    /// them for new ones. Green before the fix, which never lists; it guards the fix's "already
    /// lists" term.</summary>
    [Fact]
    public void SeatingTheFolderThePaneListsKeepsItsRows() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        FileTreeNodeViewModel[] listed = [.. pane.Sidebar.DualPaneFiles];
        Assert.Equal(new[] { "f/x.md", "f/y.md" }, listed.Select(row => row.Path));
        _ = pane.KeysOnTreeRowUnselected("b.md");
        pane.RunCommand(pane.Sidebar.CopyPathCommand);
        Assert.Equal("b.md", pane.Sidebar.SelectedNode?.Path);
        Assert.True(listed.SequenceEqual(pane.Sidebar.DualPaneFiles, ReferenceEqualityComparer.Instance), "premise: a file's seat changed the pane");
        _ = pane.KeysOnTreeRowUnselected("f");

        pane.RunCommand(pane.Sidebar.CopyPathCommand);

        Assert.Equal("f", pane.Sidebar.SelectedNode?.Path);
        Assert.True(listed.SequenceEqual(pane.Sidebar.DualPaneFiles, ReferenceEqualityComparer.Instance), "the seat listed f's files afresh");
        Assert.Equal(new[] { "b.md", "f" }, pane.Copied);
    });

    /// <summary>The rule (#1955): with the keys on a Files row the actions take
    /// that row; from anywhere else, the row the reader chose last; when that row is no longer
    /// shown, the row the keys were on since the last choice, if shown. Arriving on a row never
    /// chooses it. x.md picked in the dual pane by Down, the tree's own selection
    /// <paramref name="treeRow"/> (a folder with files, or a file); Shift+Tab, as the keyboard
    /// sends it, walks the keys back over the tree's row to the Delete button, which stages x.md
    /// with no question and leaves the tree's row on disk. Main stages x.md too; the change
    /// before this fix gave the tree's row the actions, so it asked about the folder or staged
    /// the file.</summary>
    [Theory]
    [InlineData("docs")]
    [InlineData("g.md")]
    public void AShiftTabWalkToDeleteTakesThePickedRowNotTheTreesRow(string treeRow) => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, treeRow);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);

        string[] stops = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Contains(treeRow, stops);
        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        Assert.Empty(pane.Confirms);
        pane.AssertOnDisk("docs/a.md", "docs/x.md", "g.md");
    });

    /// <summary>The same walk, the tree's own selection g.md, to the name box and to Move to: the
    /// box still names x.md; a new name typed in it, then Rename by its button reached by Tab, or
    /// Enter in the box, renames x.md and leaves g.md alone; and Move to's sheet and line name
    /// x.md. Main takes x.md too; the change before this fix named g.md in the box and took
    /// it.</summary>
    [Theory]
    [InlineData("rename-button")]
    [InlineData("name-box-enter")]
    [InlineData("move-to")]
    public void AShiftTabWalkToRenameOrMoveToTakesThePickedRow(string route) => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        Button moveTo = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.MoveToCommand);

        if (route == "move-to")
        {
            Assert.Contains("g.md", pane.ShiftTabTo(moveTo));
            int said = pane.Said.Count;
            Invoke(moveTo);
            host.Settle();
            MoveToPickerViewModel sheet = Assert.IsType<MoveToPickerViewModel>(pane.Sidebar.MoveToSheet);
            string noun = sheet.ItemNoun;
            sheet.CancelCommand.Execute(null);
            host.Settle();

            Assert.Equal("x.md", noun);
            Assert.Contains(
                pane.Said.Skip(said),
                e => e is A11yEvent.HostComposed { Text: "Move x.md: loading destination folders. Escape to cancel." });
            return;
        }

        Assert.Contains("g.md", pane.ShiftTabTo(nameBox));
        Assert.Equal("x.md", nameBox.Text);
        nameBox.Text = "y.md";
        if (route == "rename-button")
        {
            _ = pane.TabTo(rename);
            Invoke(rename);
        }
        else
        {
            Assert.True(Press(nameBox, Key.Enter), "Enter in the name box went unhandled");
        }

        pane.SettleThePublication();

        Assert.True(File.Exists(Path.Combine(host.Root, "docs", "y.md")), "x.md was not renamed to y.md");
        Assert.Equal("# X\n", File.ReadAllText(Path.Combine(host.Root, "docs", "y.md")));
        Assert.False(File.Exists(Path.Combine(host.Root, "y.md")), "g.md took the name");
        pane.AssertOnDisk("g.md");
    });

    /// <summary>A key that acts on the row a Tab brought the keys to chooses that row: one
    /// Shift+Tab from x.md to the tree's own row g.md, then F2, whose rename chooses g.md, names
    /// it in the name box and moves the keys there, or the palette's chord, whose palette chooses
    /// g.md as it opens and whose Move to Trash stages g.md. Green on the change before this fix,
    /// which gave every row a Tab reached the actions; it guards the key's settle (the palette's
    /// row needs it; F2 also seats through the action's settle). Main leaves F2 alone on a row
    /// that is not the selection, and its palette takes x.md.</summary>
    [Theory]
    [InlineData("f2")]
    [InlineData("palette")]
    public void AKeyPressedOnARowTheKeysTabbedToTakesThatRow(string route) => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        pane.PressTab(shift: true);
        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);

        if (route == "f2")
        {
            pane.Send(Key.F2, ModifierKeys.None);
            var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");

            Assert.Same(nameBox, Keyboard.FocusedElement);
            Assert.Equal("g.md", nameBox.Text);
            Assert.Equal("g.md", pane.Sidebar.SelectedNode?.Path);
            return;
        }

        pane.Send(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.True(((UIElement)host.Shell.FindName("CommandPaletteOverlay")).IsKeyboardFocusWithin, "premise: the palette's chord opened no palette");
        ICommand delete = SlateCommandRegistrar.Resolve(host.Lifecycle, ChordTable.Ids.DeleteEntry)
            ?? throw new InvalidOperationException("no command for Move to Trash");
        Assert.True(delete.CanExecute(null), "premise: Move to Trash is not available");
        delete.Execute(null);
        host.Lifecycle.Palette.Dismiss();
        pane.SettleTheTrash();

        Assert.Equal(new[] { "g.md" }, pane.Staged);
    });

    /// <summary>An action run while the keys are still on the row a Tab brought them to takes
    /// that row: one Shift+Tab from x.md to the tree's own row g.md, then the Delete button
    /// pressed by UI Automation's Invoke, which leaves the keys on g.md. Delete stages g.md.
    /// Green on the change before this fix; it guards the action's settle. Main stages
    /// x.md.</summary>
    [Fact]
    public void AnActionInvokedWhileTheKeysAreOnATabbedToRowTakesThatRow() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);

        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "g.md" }, pane.Staged);
        Assert.Empty(pane.Confirms);
    });

    /// <summary>The row a Tab brought the keys to takes the actions once the picked row is
    /// gone: one Shift+Tab from x.md to the tree's own row g.md, then the dual pane turned off
    /// with the keys still on g.md, so no shown list holds x.md. After a Shift+Tab walk to the
    /// name box, Move to Trash is on and stages g.md, with no refusal said. Green on main and on
    /// the change before this fix; it guards the settle when the picked row is gone.</summary>
    [Fact]
    public void ARowTheKeysTabbedToTakesTheActionsOnceThePickedRowIsGone() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        _ = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);

        pane.Sidebar.IsDualPaneEnabled = false;
        host.Settle();
        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);
        _ = pane.ShiftTabTo(nameBox);
        int said = pane.Said.Count;

        Assert.True(pane.Sidebar.DeleteCommand.CanExecute(null), "Move to Trash went off once the picked row was gone");
        pane.Sidebar.DeleteCommand.Execute(null);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "g.md" }, pane.Staged);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable);
    });

    /// <summary>The name box keeps x.md's name at every stop of a Shift+Tab walk from x.md over
    /// the tree's own row, a folder, to the box. Main keeps it too; the change before this fix
    /// named the folder from the tree's stop on.</summary>
    [Fact]
    public void TheNameBoxKeepsThePickedRowsNameThroughAShiftTabWalk() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "docs");
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        _ = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        var names = new List<string>();

        string[] stops = pane.ShiftTabTo(nameBox, atEachStop: stop => names.Add($"{stop}: {pane.Sidebar.MutationName}"));

        Assert.Contains("docs", stops);
        Assert.All(names, name => Assert.EndsWith(": x.md", name, StringComparison.Ordinal));
        Assert.Equal("x.md", nameBox.Text);
    });

    /// <summary>Keys that settle nothing leave the actions on the picked row: on the tree's own
    /// row g.md, reached by Shift+Tab from x.md, Shift pressed alone, Shift held down repeating,
    /// or a Tab back to the dual pane and a Shift+Tab to the tree again; then the walk on to the
    /// Delete button, which stages x.md. Main stages x.md too; the change before this fix staged
    /// g.md.</summary>
    [Theory]
    [InlineData("shift-alone")]
    [InlineData("shift-held")]
    [InlineData("back-and-forth")]
    public void ModifiersAndRepeatedTabsOnATabbedToRowLeaveThePickedRow(string route) => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);

        _ = pane.ShiftTabTo(delete, onATreeRow: () =>
        {
            if (route == "shift-alone")
            {
                pane.Send(Key.LeftShift, ModifierKeys.Shift);
            }
            else if (route == "shift-held")
            {
                CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Shift, () => HeldKeys.Hold(host.Shell, Key.LeftShift, repeats: 4));
                host.Settle();
            }
            else
            {
                pane.PressTab(shift: false);
                Assert.True(pane.DualPane.IsKeyboardFocusWithin, $"premise: Tab from the tree's row took the keys to {Keyboard.FocusedElement}");
                pane.PressTab(shift: true);
            }

            Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);
        });
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        pane.AssertOnDisk("g.md");
    });

    /// <summary>A click on a tree row is a pick: after x.md is picked, a press of the mouse's
    /// left button on the tree's row h.md, then the Shift+Tab walk to the Delete button, which
    /// stages h.md. Green on main and on the change before this fix; it guards the
    /// click.</summary>
    [Fact]
    public void AClickOnATreeRowAfterAPickTakesTheActions() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        TreeViewItem h = pane.TreeRow("h.md");
        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent,
        };
        // One click, as the mouse counts it: a count of none reads as a double click, which
        // would open or close the row.
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(click, 1);

        h.RaiseEvent(click);
        host.Settle();
        Assert.Same(h, Keyboard.FocusedElement);
        Assert.Equal("h.md", pane.Sidebar.SelectedNode?.Path);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "h.md" }, pane.Staged);
    });

    /// <summary>A region landing chooses nothing: after x.md is picked, the Files region's
    /// landing, as the shell's region ring makes it for F6, puts the keys on the tree's own row
    /// g.md, and the Shift+Tab walk to the Delete button then stages x.md, the row the reader
    /// chose last. Main stages x.md too; the change before this fix staged g.md.</summary>
    [Fact]
    public void ARegionLandingOnTheTreeAfterAPickLeavesThePickedRow() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);

        Assert.True(host.Land(ShellRegionKind.Files), "premise: the Files region refused its landing");
        host.Settle();
        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        pane.AssertOnDisk("g.md");
    });

    /// <summary>The palette opening with the keys on a row chooses that row, however it opens:
    /// the folder f picked, so the dual pane lists its files, then the keys on the tree's row b.md
    /// without selecting it, and Tab into the dual pane; neither arrival chooses. The palette,
    /// opened as a menu or UI Automation opens it, with no key pressed, chooses the dual pane row
    /// the keys are on as it opens and takes the keys from it, and Copy path copies that row.
    /// Main copies f, the selection; the change before this fix copied the row the Tab reached
    /// too.</summary>
    [Fact]
    public void APaletteOpenedOnARowATabReachedChoosesThatRow() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.DualPaneFiles.Count == 2, TimeSpan.FromSeconds(30)),
            "premise: the dual pane never listed f");
        host.Settle();
        _ = pane.KeysOnTreeRowUnselected("b.md");

        pane.PressTab(shift: false);
        ListBoxItem landed = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.True(pane.DualPane.IsKeyboardFocusWithin, "premise: Tab from b.md did not reach the dual pane");
        Assert.False(landed.IsSelected, "premise: the Tab selected the row it reached");
        pane.RunFromThePalette(ChordTable.Ids.CopyPath);

        Assert.Equal(new[] { Assert.IsAssignableFrom<FileTreeNodeViewModel>(landed.DataContext).Path }, pane.Copied);
        Assert.StartsWith("f/", pane.Copied[0]);
    });

    /// <summary>The window leaving and coming back is no pick. x.md picked in
    /// the dual pane by Down; one Shift+Tab passes the tree's own row g.md; then the keys leave
    /// every element, as WPF leaves them when the window is deactivated (NVDA's menu, Alt+Tab),
    /// and come back to g.md, as WPF puts them back when the window is activated again. The name
    /// box still names x.md, and the Shift+Tab walk on to the Delete button stages x.md with no
    /// question and leaves g.md on disk. Main stages x.md; the change before this fix wrote g.md
    /// at the return, named it in the box and staged it.</summary>
    [Fact]
    public void TheWindowLeavingAndComingBackLeavesARowTheKeysOnlyTabbedPastPassed() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        TreeViewItem g = pane.TreeRow("g.md");
        Assert.Same(g, Keyboard.FocusedElement);

        Keyboard.ClearFocus();
        host.Settle();
        Assert.Same(g, Keyboard.Focus(g));
        host.Settle();

        Assert.Same(g, Keyboard.FocusedElement);
        Assert.Equal("x.md", nameBox.Text);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        Assert.Empty(pane.Confirms);
        pane.AssertOnDisk("g.md");
    });

    /// <summary>The guard: a click is still a pick after the window came
    /// back. The same walk to the tree's own row g.md, the keys leaving every element, then a
    /// click on g.md brings them back; the Shift+Tab walk to the Delete button stages g.md. A
    /// press on the Files rows ends a row the keys left for nothing, so the click's arrival is
    /// written as a pick, not resumed as the pass.</summary>
    [Fact]
    public void AClickOnATabbedPastRowAfterTheWindowCameBackTakesIt() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        TreeViewItem g = pane.TreeRow("g.md");
        Assert.Same(g, Keyboard.FocusedElement);

        Keyboard.ClearFocus();
        host.Settle();
        ClickAsTheMouseDoes(g);
        host.Settle();

        Assert.Same(g, Keyboard.FocusedElement);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "g.md" }, pane.Staged);
    });

    /// <summary>Through the window's own activation: the same walk to the
    /// tree's own row g.md, then the window deactivated and activated again as Windows tells it
    /// (WM_ACTIVATE and WM_KILLFOCUS, then WM_ACTIVATE and WM_SETFOCUS,
    /// <see cref="WindowActivation"/>), so WPF's own restore and the window's own handlers put the
    /// keys back on g.md. The name box still names x.md, and the Shift+Tab walk to the Delete
    /// button stages x.md and leaves g.md on disk. No other program takes the foreground: a test
    /// runner can't count on it. Main stages x.md; the change before this fix wrote g.md at the
    /// return and staged it.</summary>
    [Fact]
    public void TheWindowDeactivatedAndActivatedAgainLeavesARowTheKeysOnlyTabbedPastPassed() => RunSta(() =>
    {
        using var host = PickedVault();
        host.Shell.Activate();
        host.Settle();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        TreeViewItem g = pane.TreeRow("g.md");
        Assert.Same(g, Keyboard.FocusedElement);

        WindowActivation.GoAway(host.Shell);
        Assert.True(Keyboard.FocusedElement is null, $"premise: away, the keys are still on {Keyboard.FocusedElement}");
        host.Settle();
        WindowActivation.ComeBack(host.Shell);
        host.Settle();

        Assert.Same(g, Keyboard.FocusedElement);
        Assert.Equal("x.md", pane.Sidebar.MutationName);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        pane.AssertOnDisk("g.md");
    });

    /// <summary>A click handled after a Tab's move and before the Tab's mark
    /// is cleared is a click, not a Tab. x.md picked in the dual pane by Down; one Shift+Tab
    /// passes the tree's own row g.md; then a Tab back to the dual pane, and, queued while that
    /// Tab is still being handled, a click on a.md, which takes the keys and selects a.md. The
    /// click is queued at Normal priority, which runs before the mark's Input-priority clear, as
    /// any queued input does while the clear waits for the input queue to empty. The Shift+Tab
    /// walk to the Delete button stages a.md and leaves g.md on disk. Main stages a.md, the
    /// selection; the change before this fix passed a.md as a Tab's arrival and staged
    /// g.md.</summary>
    [Fact]
    public void AClickHandledRightAfterATabIsAPickNotATab() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);
        ListBox dualPane = pane.DualPane;
        var a = (ListBoxItem)dualPane.ItemContainerGenerator.ContainerFromItem(
            pane.Sidebar.DualPaneFiles.Single(row => row.Path == "docs/a.md"));
        bool clicked = false;

        void QueueTheClick(object sender, KeyboardFocusChangedEventArgs e)
        {
            dualPane.GotKeyboardFocus -= QueueTheClick;
            _ = host.Shell.Dispatcher.InvokeAsync(
                () =>
                {
                    ClickAsTheMouseDoes(a);
                    clicked = true;
                },
                System.Windows.Threading.DispatcherPriority.Normal);
        }

        dualPane.GotKeyboardFocus += QueueTheClick;
        pane.PressTab(shift: false);

        Assert.True(clicked, "premise: the click queued in the Tab's handling never ran");
        Assert.Same(a, Keyboard.FocusedElement);
        Assert.Equal("docs/a.md", pane.Sidebar.SelectedNode?.Path);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/a.md" }, pane.Staged);
        pane.AssertOnDisk("g.md");
    });

    /// <summary>A key: a Ctrl+arrow moves the
    /// keys and chooses nothing, whenever it is handled. x.md picked in the dual pane by Down; one
    /// Shift+Tab to the tree's own row g.md; then a Tab back to the dual pane, which lands on
    /// x.md, and, queued at Normal priority while that Tab is still being handled, Ctrl+Up, which
    /// moves the keys to a.md without selecting it. x.md stays the row the reader chose last: the
    /// name box names it. Main names x.md too; the change before this fix named a.md.</summary>
    [Fact]
    public void ACtrlArrowHandledRightAfterATabChoosesNothing() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        pane.PressTab(shift: true);
        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);
        ListBox dualPane = pane.DualPane;
        string? pressedOn = null;
        bool handled = false;

        void QueueTheKey(object sender, KeyboardFocusChangedEventArgs e)
        {
            dualPane.GotKeyboardFocus -= QueueTheKey;
            _ = host.Shell.Dispatcher.InvokeAsync(
                () =>
                {
                    var keys = (UIElement)Keyboard.FocusedElement;
                    pressedOn = (keys as FrameworkElement)?.DataContext is FileTreeNodeViewModel row ? row.Path : keys?.GetType().Name;
                    CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () => handled = Press(keys!, Key.Up));
                },
                System.Windows.Threading.DispatcherPriority.Normal);
        }

        dualPane.GotKeyboardFocus += QueueTheKey;
        pane.PressTab(shift: false);

        Assert.Equal("docs/x.md", pressedOn);
        Assert.True(handled, "Ctrl+Up on the dual pane's x.md went unhandled");
        var a = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("docs/a.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(a.DataContext).Path);
        Assert.False(a.IsSelected, "premise: Ctrl+Up selected a.md");
        Assert.Equal("docs/x.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal("x.md", pane.Sidebar.MutationName);
    });

    /// <summary>A click on the row a Tab reached is a
    /// pick. The folder docs picked in the tree, so the dual pane lists a.md and x.md, then g.md
    /// picked in the tree, the selection and the keys' row; a Tab takes the keys to the dual
    /// pane's first row a.md, which is passed; then a click on a.md, which selects it without
    /// moving the keys. The Shift+Tab walk to the Delete button stages a.md and leaves g.md on
    /// disk. Main stages a.md, the selection; the change before this fix kept a.md passed through
    /// the click and staged g.md once the keys left a.md.</summary>
    [Fact]
    public void AClickOnTheRowATabReachedTakesIt() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        _ = pane.PickTreeRow("docs");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.DualPaneFiles.Count == 2, TimeSpan.FromSeconds(30)),
            "premise: the dual pane never listed docs");
        host.Settle();
        _ = pane.PickTreeRow("g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);

        pane.PressTab(shift: false);
        var a = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("docs/a.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(a.DataContext).Path);
        Assert.False(a.IsSelected, "premise: the Tab selected a.md");
        Assert.Equal("g.md", pane.Sidebar.SelectedNode?.Path);

        ClickAsTheMouseDoes(a);
        host.Settle();

        Assert.Same(a, Keyboard.FocusedElement);
        Assert.Equal("docs/a.md", pane.Sidebar.SelectedNode?.Path);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/a.md" }, pane.Staged);
        pane.AssertOnDisk("g.md");
    });

    /// <summary>The same pick made by UI Automation: the walk of
    /// <see cref="AClickOnTheRowATabReachedTakesIt"/> to the dual pane's a.md, which a Tab
    /// reached and passed, then SelectionItem.Select on a.md's peer, which selects it and moves
    /// no keys and presses nothing. The Shift+Tab walk to the Delete button stages a.md and leaves
    /// g.md on disk. Only the pick's settle at the selection covers this pick. Main stages a.md,
    /// the selection; the change before this fix staged g.md.</summary>
    [Fact]
    public void UIAutomationsSelectOfTheRowATabReachedTakesIt() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        _ = pane.PickTreeRow("docs");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.DualPaneFiles.Count == 2, TimeSpan.FromSeconds(30)),
            "premise: the dual pane never listed docs");
        host.Settle();
        _ = pane.PickTreeRow("g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: false);
        var a = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("docs/a.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(a.DataContext).Path);
        Assert.False(a.IsSelected, "premise: the Tab selected a.md");

        var listPeer = (ItemsControlAutomationPeer)UIElementAutomationPeer.CreatePeerForElement(pane.DualPane);
        ItemAutomationPeer aPeer = (listPeer.GetChildren() ?? []).OfType<ItemAutomationPeer>()
            .Single(peer => ReferenceEquals(peer.Item, a.DataContext));
        ((ISelectionItemProvider)aPeer.GetPattern(PatternInterface.SelectionItem)).Select();
        host.Settle();

        Assert.Same(a, Keyboard.FocusedElement);
        Assert.Equal("docs/a.md", pane.Sidebar.SelectedNode?.Path);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/a.md" }, pane.Staged);
        pane.AssertOnDisk("g.md");
    });

    /// <summary>The Ctrl+Up walk: x.md picked in the dual pane by Down, then Ctrl+Up,
    /// which moves the keys to a.md without selecting it and chooses nothing; the Shift+Tab walk over the tree's own row g.md to the Delete button stages x.md, the
    /// row the reader chose last, and leaves a.md and g.md on disk. Main stages x.md too; the
    /// change before this fix staged a.md.</summary>
    [Fact]
    public void AShiftTabWalkFromARowTheKeysMovedToWithoutSelectingTakesThePickedRow() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);

        pane.Send(Key.Up, ModifierKeys.Control);
        var a = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("docs/a.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(a.DataContext).Path);
        Assert.False(a.IsSelected, "premise: Ctrl+Up selected a.md");
        Assert.Equal("docs/x.md", pane.Sidebar.SelectedNode?.Path);

        string[] stops = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Contains("g.md", stops);
        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        pane.AssertOnDisk("docs/a.md", "g.md");
    });

    /// <summary>Arrivals choose nothing, and the box names the row the reader chose last: the
    /// folder docs picked in the tree, so the dual pane lists a.md and x.md, then g.md picked in
    /// the tree, the selection; a Tab to the dual pane's first row a.md, then Ctrl+Down, which
    /// moves the keys to x.md without selecting it, and the name box still names g.md; then
    /// Shift+Tab, which lands on the tree's own row g.md. The name box names g.md, and the
    /// Shift+Tab walk on to the Delete button stages g.md. Main names and stages g.md too; the
    /// change before this fix named x.md after Ctrl+Down.</summary>
    [Fact]
    public void ATabThatReachesTheSelectedRowTakesTheActions() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        _ = pane.PickTreeRow("docs");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.DualPaneFiles.Count == 2, TimeSpan.FromSeconds(30)),
            "premise: the dual pane never listed docs");
        host.Settle();
        _ = pane.PickTreeRow("g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: false);
        var a = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("docs/a.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(a.DataContext).Path);

        pane.Send(Key.Down, ModifierKeys.Control);
        var x = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("docs/x.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(x.DataContext).Path);
        Assert.False(x.IsSelected, "premise: Ctrl+Down selected x.md");
        Assert.Equal("g.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal("g.md", pane.Sidebar.MutationName);

        pane.PressTab(shift: true);
        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);
        Assert.Equal("g.md", pane.Sidebar.MutationName);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "g.md" }, pane.Staged);
        pane.AssertOnDisk("docs/a.md", "docs/x.md");
    });

    /// <summary>The walk, the menu
    /// bar: x.md picked in the dual pane by Down, one Shift+Tab to the tree's own row g.md, then
    /// plain Alt or F10 (<paramref name="open"/>), which takes the keys into the app menu (the
    /// window's own menu route, which F10 runs, opens it where the key as sent leaves them out),
    /// and Escape or Alt again (<paramref name="close"/>), which takes them out; Escape follows
    /// where Alt leaves them in the menu. They are put back on g.md by focus where the menu
    /// leaves them elsewhere. Neither Alt nor F10 is one of the six keys that choose a row
    /// (Enter, Space, F2, Delete, the Menu key, Shift+F10), so the walk on to the Delete button
    /// stages x.md, the row the reader chose last, with g.md left on disk. Where the desktop refuses the menu (#1680) the fact
    /// skips, as the Editor menu's facts do. Main stages x.md on every row; the change before
    /// this fix staged g.md on every row.</summary>
    [Theory]
    [InlineData("alt", "escape", "docs/x.md", "g.md")]
    [InlineData("alt", "alt", "docs/x.md", "g.md")]
    [InlineData("f10", "escape", "docs/x.md", "g.md")]
    public void TheMenuOpenedAndClosedOverATabbedToRowLeavesTheChosenRow(string open, string close, string staged, string kept) => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        TreeViewItem g = pane.TreeRow("g.md");
        Assert.Same(g, Keyboard.FocusedElement);

        if (!pane.OpenTheMenu(open == "f10" ? Key.F10 : Key.LeftAlt))
        {
            Assert.Skip($"this desktop refused the menu (#1680): the keys never reached a menu row (they are on {Keyboard.FocusedElement})");
        }

        pane.CloseTheMenu(byAlt: close == "alt");
        if (!ReferenceEquals(g, Keyboard.FocusedElement))
        {
            Assert.Same(g, Keyboard.Focus(g));
            host.Settle();
        }

        Assert.Equal(staged[(staged.LastIndexOf('/') + 1)..], pane.Sidebar.MutationName);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { staged }, pane.Staged);
        pane.AssertOnDisk(kept);
    });

    /// <summary>The walk, an overlay: x.md picked in the dual pane by Down, one Shift+Tab
    /// to the tree's own row g.md, then an overlay opened over the window and closed
    /// (<paramref name="overlay"/>). Quick Open takes the keys and chooses nothing; they are put
    /// back on g.md by focus where its close leaves them elsewhere, and the walk on to the Delete
    /// button stages x.md, the row the reader chose last, with g.md left on disk. The command
    /// palette opening with the keys on g.md chooses g.md, however it opens (here in code, as a
    /// menu or UI Automation opens it); its dismiss gives the keys back to g.md, and the walk
    /// stages g.md. Main stages x.md on both rows; the change before this fix staged g.md on
    /// both.</summary>
    [Theory]
    [InlineData("quick-open", "docs/x.md", "g.md")]
    [InlineData("palette", "g.md", "docs/x.md")]
    public void AnOverlayOverATabbedToRowChoosesItOnlyWhenItIsThePalette(string overlay, string staged, string kept) => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        TreeViewItem g = pane.TreeRow("g.md");
        Assert.Same(g, Keyboard.FocusedElement);

        if (overlay == "palette")
        {
            host.Lifecycle.Palette.Open();
            host.Settle();
            Assert.True(((UIElement)host.Shell.FindName("CommandPaletteOverlay")).IsKeyboardFocusWithin, "premise: the palette took no keys");
            host.Lifecycle.Palette.Dismiss();
            host.Settle();
            Assert.Same(g, Keyboard.FocusedElement);
        }
        else
        {
            OpenAndCloseQuickOpen(host);
            if (!ReferenceEquals(g, Keyboard.FocusedElement))
            {
                Assert.Same(g, Keyboard.Focus(g));
                host.Settle();
            }
        }

        Assert.Equal(staged[(staged.LastIndexOf('/') + 1)..], pane.Sidebar.MutationName);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { staged }, pane.Staged);
        pane.AssertOnDisk(kept);
    });

    /// <summary>Keys outside the six that choose a row (Enter, Space, F2, Delete, the Menu key,
    /// Shift+F10), in the walk: x.md picked in the dual pane by Down, one Shift+Tab to the tree's
    /// own row g.md, then keys that act on no row (<paramref name="keys"/>): F10, then Escape;
    /// F10, a menu opened by Down, then three Escapes; Escape alone; or Ctrl+Alt+I, the chord
    /// that hides or shows the right pane (ChordTable's Toggle Right Pane), a command that is
    /// not a File action. The keys are put back on g.md by focus where those keys leave them
    /// elsewhere. None chooses g.md: the name box names x.md, and the walk on to the Delete
    /// button stages x.md and leaves g.md on disk. Where the desktop refuses the menu (#1680) the
    /// menu's row skips. Main stages x.md on every row; the change before this fix staged g.md on
    /// every row.</summary>
    [Theory]
    [InlineData("f10-escape")]
    [InlineData("f10-menu-three-escapes")]
    [InlineData("escape")]
    [InlineData("chord")]
    public void KeysThatActOnNoRowLeaveTheChosenRow(string keys) => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        TreeViewItem g = pane.TreeRow("g.md");
        Assert.Same(g, Keyboard.FocusedElement);

        switch (keys)
        {
            case "f10-escape":
                pane.Send(Key.F10, ModifierKeys.None);
                pane.Send(Key.Escape, ModifierKeys.None);
                if (Keyboard.FocusedElement is MenuItem)
                {
                    pane.CloseTheMenu(byAlt: false);
                }

                break;
            case "f10-menu-three-escapes":
                if (!pane.OpenTheMenu(Key.F10))
                {
                    Assert.Skip($"this desktop refused the menu (#1680): the keys never reached a menu row (they are on {Keyboard.FocusedElement})");
                }

                if (!(Keyboard.FocusedElement is MenuItem first && ItemsControl.ItemsControlFromItemContainer(first) is MenuItem))
                {
                    pane.Send(Key.Down, ModifierKeys.None);
                }

                if (!PumpedDispatcher.PumpUntil(
                        () => Keyboard.FocusedElement is MenuItem item && ItemsControl.ItemsControlFromItemContainer(item) is MenuItem,
                        TimeSpan.FromSeconds(2)))
                {
                    Assert.Skip($"this desktop refused the menu (#1680): Down opened no menu (the keys are on {Keyboard.FocusedElement})");
                }

                for (int press = 0; press < 3; press++)
                {
                    pane.Send(Key.Escape, ModifierKeys.None);
                }

                Assert.False(Keyboard.FocusedElement is MenuItem, "three Escapes left the keys in the menu");
                break;
            case "escape":
                pane.Send(Key.Escape, ModifierKeys.None);
                break;
            default:
                bool shown = host.Workspace.IsRightPaneVisible;
                pane.Send(Key.I, ModifierKeys.Control | ModifierKeys.Alt);
                Assert.True(shown != host.Workspace.IsRightPaneVisible, "premise: Ctrl+Alt+I did not hide or show the right pane");
                break;
        }

        if (!ReferenceEquals(g, Keyboard.FocusedElement))
        {
            Assert.Same(g, Keyboard.Focus(g));
            host.Settle();
        }

        Assert.Equal("x.md", pane.Sidebar.MutationName);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        pane.AssertOnDisk("g.md");
    });

    /// <summary>Quick Open attached to the window as ClosingSurfaceKeysTests attaches it, opened
    /// over the window, its taking of the keys asserted, then closed; the lifecycle's own state
    /// is put back as it was.</summary>
    private static void OpenAndCloseQuickOpen(ShownShell host)
    {
        var switcher = new QuickSwitcherViewModel(host.Session, host.Root, _ => { }, localAppDataRoot: host.Root);
        object? session = SwapLifecycleMember(host, "_session", host.Session);
        object? vaultPath = SwapLifecycleMember(host, "_vaultPath", host.Root);
        object? quickOpen = SwapLifecycleMember(host, nameof(VaultLifecycleViewModel.QuickSwitcher), switcher);
        host.Settle();
        try
        {
            switcher.Open();
            host.Settle();
            Assert.True(host.Shell.QuickSwitcherOverlay.IsKeyboardFocusWithin, $"premise: Quick Open took no keys (they are on {Keyboard.FocusedElement})");
            switcher.Dismiss();
            host.Settle();
            Assert.False(host.Shell.QuickSwitcherOverlay.IsKeyboardFocusWithin, "premise: Quick Open kept the keys after its close");
        }
        finally
        {
            switcher.Dismiss();
            _ = SwapLifecycleMember(host, nameof(VaultLifecycleViewModel.QuickSwitcher), quickOpen);
            _ = SwapLifecycleMember(host, "_session", session);
            _ = SwapLifecycleMember(host, "_vaultPath", vaultPath);
            host.Settle();
            switcher.Dispose();
        }
    }

    /// <summary>Sets the lifecycle's field or public property <paramref name="name"/> to
    /// <paramref name="value"/>; what it held before.</summary>
    private static object? SwapLifecycleMember(ShownShell host, string name, object? value)
    {
        if (typeof(VaultLifecycleViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance) is { } field)
        {
            object? before = field.GetValue(host.Lifecycle);
            field.SetValue(host.Lifecycle, value);
            return before;
        }

        PropertyInfo property = typeof(VaultLifecycleViewModel).GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone; the overlay fact attaches Quick Open through it");
        object? held = property.GetValue(host.Lifecycle);
        property.SetValue(host.Lifecycle, value);
        return held;
    }

    /// <summary>The walk: a press of the left
    /// button on a row chooses it, selected already or not. x.md picked in the dual pane by Down, so g.md
    /// stays the tree's own selected row while x.md is the sidebar's selection (WB-6); then a
    /// click on g.md, which changes no selection: with the keys still on x.md
    /// (<paramref name="route"/> "keys-on-x"), after one Shift+Tab to g.md ("tabbed"), or after
    /// that Shift+Tab and the window deactivated and activated again as Windows tells it
    /// ("window-back"). The walk to the Delete button stages g.md and leaves x.md on disk. Main
    /// stages x.md: the click changed no selection.</summary>
    [Theory]
    [InlineData("keys-on-x")]
    [InlineData("tabbed")]
    [InlineData("window-back")]
    public void AClickOnTheTreesAlreadySelectedRowChoosesIt(string route) => RunSta(() =>
    {
        using var host = PickedVault();
        host.Shell.Activate();
        host.Settle();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        TreeViewItem g = pane.TreeRow("g.md");
        Assert.True(g.IsSelected, "premise: g.md is not the tree's selected row");
        if (route != "keys-on-x")
        {
            pane.PressTab(shift: true);
            Assert.Same(g, Keyboard.FocusedElement);
        }

        if (route == "window-back")
        {
            WindowActivation.GoAway(host.Shell);
            host.Settle();
            WindowActivation.ComeBack(host.Shell);
            host.Settle();
            Assert.Same(g, Keyboard.FocusedElement);
        }

        ClickAsTheMouseDoes(g);
        host.Settle();
        Assert.Same(g, Keyboard.FocusedElement);
        Assert.Equal("docs/x.md", pane.Sidebar.SelectedNode?.Path);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "g.md" }, pane.Staged);
        pane.AssertOnDisk("docs/x.md");
    });

    /// <summary>The gap walk: x.md picked in the dual
    /// pane by Down, one Shift+Tab to the tree's own row g.md, then a Tab back to the dual pane,
    /// and, queued at Normal priority while that Tab is still being handled, a click on g.md,
    /// which changes no selection and takes the keys back to g.md. The press chooses g.md
    /// whenever it is handled: the walk to the Delete button stages g.md and leaves x.md on disk.
    /// Main stages x.md: the click changed no selection.</summary>
    [Fact]
    public void AClickOnTheTreesSelectedRowQueuedBehindATabChoosesIt() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        TreeViewItem g = pane.TreeRow("g.md");
        Assert.Same(g, Keyboard.FocusedElement);
        ListBox dualPane = pane.DualPane;
        bool clicked = false;

        void QueueTheClick(object sender, KeyboardFocusChangedEventArgs e)
        {
            dualPane.GotKeyboardFocus -= QueueTheClick;
            _ = host.Shell.Dispatcher.InvokeAsync(
                () =>
                {
                    ClickAsTheMouseDoes(g);
                    clicked = true;
                },
                System.Windows.Threading.DispatcherPriority.Normal);
        }

        dualPane.GotKeyboardFocus += QueueTheClick;
        pane.PressTab(shift: false);

        Assert.True(clicked, "premise: the click queued in the Tab's handling never ran");
        Assert.Same(g, Keyboard.FocusedElement);
        Assert.Equal("docs/x.md", pane.Sidebar.SelectedNode?.Path);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "g.md" }, pane.Staged);
        pane.AssertOnDisk("docs/x.md");
    });

    /// <summary>The walk: x.md picked in the dual pane by Down, then Ctrl+Up, which moves the
    /// keys to a.md without selecting it and chooses nothing, so the name box still names x.md;
    /// then the Delete key or F2 (<paramref name="key"/>), pressed as the keyboard sends it on
    /// a.md. Each has a route only in the tree (its chord row's context is the Files tree), so in
    /// the dual pane it stages and renames nothing, as on main. Both are among the six keys that
    /// choose the row they are pressed on, in any Files list, whether or not they act there, so
    /// either chooses a.md: the name box names it, and the Shift+Tab walk over the tree's own row
    /// g.md to the Delete button stages a.md and leaves x.md and g.md on disk. Main keeps x.md in
    /// the box and stages x.md, the selection; the change before this fix named a.md at the
    /// Ctrl+Up.</summary>
    [Theory]
    [InlineData("delete")]
    [InlineData("f2")]
    public void TheDeleteKeyAfterACtrlArrowChoosesTheRowTheKeysAreOn(string key) => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.Send(Key.Up, ModifierKeys.Control);
        var a = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("docs/a.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(a.DataContext).Path);
        Assert.False(a.IsSelected, "premise: Ctrl+Up selected a.md");
        Assert.Equal("x.md", pane.Sidebar.MutationName);

        pane.Send(key == "f2" ? Key.F2 : Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();

        Assert.Empty(pane.Staged);
        pane.AssertOnDisk("docs/a.md", "docs/x.md", "g.md");
        Assert.Same(a, Keyboard.FocusedElement);
        Assert.Equal("a.md", pane.Sidebar.MutationName);
        string[] stops = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Contains("g.md", stops);
        Assert.Equal(new[] { "docs/a.md" }, pane.Staged);
        pane.AssertOnDisk("docs/x.md", "g.md");
    });

    /// <summary>The walk, the rule's third part: b.md picked, then a filter that hides the tree, so the
    /// chosen row is no longer shown; the keys go to the filter field, and Tab takes them on to
    /// the first filter result they reach. The walk back to the Delete button stages that
    /// result, the row the keys were on since the last choice, and b.md stays on disk. A Tab
    /// into the results selects nothing, so b.md stays the selection. Main stages b.md, the
    /// selection the filter hides.</summary>
    [Fact]
    public void AFilterResultATabReachedTakesTheActionsWhileTheChosenRowIsHidden() => RunSta(() =>
    {
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));
        for (int press = 0; press < 60 && !pane.FilterResultsList.IsKeyboardFocusWithin; press++)
        {
            pane.PressTab(shift: false);
        }

        Assert.True(pane.FilterResultsList.IsKeyboardFocusWithin, $"premise: Tab never reached a filter result (the keys are on {Keyboard.FocusedElement})");
        ListBoxItem result = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        string path = Assert.IsAssignableFrom<FileTreeNodeViewModel>(result.DataContext).Path;
        Assert.False(result.IsSelected, "premise: the Tab selected the result it reached");
        Assert.Equal("b.md", pane.Sidebar.SelectedNode?.Path);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { path }, pane.Staged);
        pane.AssertOnDisk("alphaone.md", "alphatwo.md", "b.md");
    });

    /// <summary>The walk through the filter field: x.md picked in the dual pane by Down, one
    /// Shift+Tab to the tree's own row g.md, then the keys taken off every element
    /// (<paramref name="away"/> "nothing") or taken by the window itself ("window", the state
    /// WPF leaves when the focused row's container goes: the window's own record of its focused
    /// element is cleared first, or the window, a focus scope, hands the keys straight back to
    /// g.md), then through the app menu, the command palette's overlay or the filter field
    /// (<paramref name="through"/>), and back to g.md by focus, with no key or press on it. The
    /// name box names x.md, and the walk on to the Delete button stages x.md and leaves g.md on
    /// disk. Where the desktop refuses the menu (#1680) the menu's rows skip. Main stages x.md
    /// too.</summary>
    [Theory]
    [InlineData("nothing", "menu")]
    [InlineData("window", "menu")]
    [InlineData("nothing", "overlay")]
    [InlineData("window", "overlay")]
    [InlineData("nothing", "filter-field")]
    [InlineData("window", "filter-field")]
    public void TheKeysGoneThenElsewhereThenBackOnATabbedToRowLeaveTheChosenRow(string away, string through) => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        TreeViewItem g = pane.TreeRow("g.md");
        Assert.Same(g, Keyboard.FocusedElement);

        Keyboard.ClearFocus();
        host.Settle();
        Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are still on {Keyboard.FocusedElement}");
        if (away == "window")
        {
            FocusManager.SetFocusedElement(host.Shell, null);
            _ = Keyboard.Focus(host.Shell);
            host.Settle();
            Assert.True(ReferenceEquals(host.Shell, Keyboard.FocusedElement), $"premise: the window did not keep the keys (they are on {Keyboard.FocusedElement})");
        }

        if (through == "menu")
        {
            if (!pane.OpenTheMenu(Key.LeftAlt))
            {
                Assert.Skip($"this desktop refused the menu (#1680): the keys never reached a menu row (they are on {Keyboard.FocusedElement})");
            }

            pane.CloseTheMenu(byAlt: false);
        }
        else if (through == "overlay")
        {
            host.Lifecycle.Palette.Open();
            host.Settle();
            Assert.True(((UIElement)host.Shell.FindName("CommandPaletteOverlay")).IsKeyboardFocusWithin, "premise: the palette took no keys");
            host.Lifecycle.Palette.Dismiss();
            host.Settle();
        }
        else
        {
            pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));
        }

        Assert.Same(g, Keyboard.Focus(g));
        host.Settle();

        Assert.Same(g, Keyboard.FocusedElement);
        Assert.Equal("x.md", pane.Sidebar.MutationName);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        pane.AssertOnDisk("g.md");
    });

    /// <summary>#1955's sequence in the walk facts' vault, WB-6's two selections (the issue's
    /// comment has R and Z under a filter; here the tree and the dual pane hold them): g.md
    /// picked in the tree (R), then
    /// x.md picked in the dual pane by Down (Z), then one Shift+Tab back to g.md, where the owner
    /// was asked which of the two marked rows the File actions follow, and answered the one the
    /// keys are on. The Delete key pressed on g.md stages g.md, and so does the palette opened by
    /// its chord there, whose opening chooses g.md, by its Move to Trash. From a button the keys
    /// are on no row, so the walk on to the Delete button stages x.md, the row chosen last, as on
    /// main. Main stages nothing for the Delete
    /// key (W7-7 PR 4) and x.md for the chord.</summary>
    [Theory]
    [InlineData("delete-key")]
    [InlineData("chord")]
    [InlineData("button")]
    public void TheIssuesSequenceTakesTheRowTheKeysAreOnOrFromAButtonTheChosenRow(string route) => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);

        if (route == "button")
        {
            _ = pane.ShiftTabTo(delete);
            Invoke(delete);
            pane.SettleTheTrash();

            Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
            pane.AssertOnDisk("g.md");
            return;
        }

        if (route == "delete-key")
        {
            pane.Send(Key.Delete, ModifierKeys.None);
        }
        else
        {
            pane.RunFromThePalettesChord(ChordTable.Ids.DeleteEntry);
        }

        pane.SettleTheTrash();

        Assert.Equal(new[] { "g.md" }, pane.Staged);
        pane.AssertOnDisk("docs/x.md");
    });

    /// <summary>The corner: nothing chosen, no row the keys were on, and the
    /// selection hidden. Group by date on and Today closed; the keys in the editor, with nothing
    /// chosen; then New note, which seats the new note in the closed Today group and arms the name
    /// box. Copy path from the box takes the hidden selection, the new note, as on main. Green on
    /// main and before this fix; it guards the fall back to the selection.</summary>
    [Fact]
    public void WithNothingChosenTheActionsTakeAHiddenSelection() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        File.SetLastWriteTime(Path.Combine(host.Root, "a.md"), new DateTime(2020, 1, 6, 12, 0, 0));
        using (var scan = new CancelToken())
        {
            _ = host.Session.Rescan(scan);
        }

        using var pane = new KeysPane(host);
        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        FileTreeNodeViewModel today = pane.GroupHolding("b.md");
        Assert.NotSame(today, pane.GroupHolding("a.md"));
        today.IsExpanded = false;
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Editor) || host.Land(ShellRegionKind.EmptyEditor), "premise: the editor region took no keys");
        host.Settle();
        string created = NewNoteNamed(host, pane, "notes.md");
        Assert.False(pane.GroupHolding(created).IsExpanded, "premise: the new note's group is open");

        pane.RunCommand(pane.Sidebar.CopyPathCommand);

        Assert.Equal(new[] { created }, pane.Copied);
    });

    /// <summary>The keys leaving a Files row ask the File actions' states
    /// again. a.md picked and pinned, Group by date on, then the keys on the first date group's
    /// header, where Unpin All in Folder and Unpin are off. The keys then go to the New note
    /// button: the File actions take the chosen a.md again, so Unpin All in Folder turns on for
    /// a.md's folder, and the Unpin button, whose state only that ask refreshes, comes on with
    /// nothing else changed. Unpin All in Folder has no button (it is a menu row and a palette
    /// row), so its state is read from its command and the palette's reason. Main left both on
    /// at the header, for the selection; the change before this fix left the header the row the
    /// actions take from the button too.</summary>
    [Fact]
    public void TheKeysLeavingAHeaderForAButtonTurnUnpinAllBackOn() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("a.md");
        pane.RunCommand(pane.Sidebar.PinCommand);
        Assert.Contains("a.md", pane.Sidebar.PinnedForTests);
        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        Button unpin = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.UnpinCommand);
        Button newNote = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CreateNoteCommand);
        _ = pane.KeysOnGroupHeader();
        Assert.False(pane.Sidebar.UnpinAllCommand.CanExecute(null), "premise: Unpin All in Folder is on with the keys on a date group's header");
        Assert.False(unpin.IsEnabled, "premise: Unpin is on with the keys on a date group's header");

        pane.TakeTheKeys(newNote);

        Assert.True(pane.Sidebar.UnpinAllCommand.CanExecute(null), "Unpin All in Folder stayed off once the keys left the header for a button");
        Assert.Null(SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.UnpinAllInFolder));
        Assert.True(unpin.IsEnabled, "Unpin's button kept the header's state once the keys left the header for a button");
        Assert.Equal("a.md", pane.Sidebar.SelectedNode?.Path);
    });

    /// <summary>A Duplicate from the tree with no filter on
    /// chooses its copy, whatever was chosen and wherever the keys are. Group by date on, b.md
    /// picked in Today, and Today closed or left open (<paramref name="group"/>); the keys on
    /// a.md in its own group. Duplicate has no chord: it runs by its button after a key pressed
    /// on a.md chose it (<paramref name="route"/> "button" and "delete-key"), or by its command
    /// with the keys still on a.md ("command"), which chooses a.md first. In the closed group the
    /// copy is hidden: Delete is off with the palette's sentence, nothing is staged, and both
    /// files stay on disk. In the open group the Delete button stages the copy and a.md stays.
    /// With the keys put back on a.md after the Duplicate ("delete-key"), the Delete key stages
    /// a.md, the row they are on. By its command the keys are on a.md when the copy is seated,
    /// and the copy is still chosen; the successor's landing that follows chooses nothing, and
    /// the Delete button stages the copy. Main duplicates b.md, the selection, so it writes no
    /// a copy.md.</summary>
    [Theory]
    [InlineData("closed", "button")]
    [InlineData("open", "button")]
    [InlineData("closed", "delete-key")]
    [InlineData("open", "command")]
    public void ADuplicateFromTheTreeChoosesItsCopy(string group, string route) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        File.SetLastWriteTime(Path.Combine(host.Root, "a.md"), new DateTime(2020, 1, 6, 12, 0, 0));
        using (var scan = new CancelToken())
        {
            _ = host.Session.Rescan(scan);
        }

        using var pane = new KeysPane(host);
        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        FileTreeNodeViewModel today = pane.GroupHolding("b.md");
        Assert.NotSame(today, pane.GroupHolding("a.md"));
        pane.Select("b.md");
        if (group == "closed")
        {
            today.IsExpanded = false;
            host.Settle();
        }

        TreeViewItem a = pane.KeysOnRowUnder(pane.GroupHolding("a.md"), "a.md");
        if (route == "command")
        {
            pane.RunCommand(pane.Sidebar.DuplicateCommand);
            pane.SettleThePublication();
            Assert.True(File.Exists(Path.Combine(host.Root, "a copy.md")), "premise: Duplicate did not write a copy.md");
        }
        else
        {
            pane.Choose(a);
            pane.DuplicateByItsButton(copy: "a copy.md");
        }

        Assert.Equal(group == "open", pane.GroupHolding("a copy.md").IsExpanded);
        if (route == "delete-key")
        {
            a = pane.KeysOnRowUnder(pane.GroupHolding("a.md"), "a.md");
            Assert.True(Press(a, Key.Delete), "Delete on a.md went unhandled");
            pane.SettleTheTrash();

            Assert.Equal(new[] { "a.md" }, pane.Staged);
            pane.AssertOnDisk("a.md", "a copy.md", "b.md");
            return;
        }

        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        if (group == "closed")
        {
            Assert.False(((UIElement)host.Shell.FindName("FilesTree")).IsKeyboardFocusWithin, "premise: the keys went to the tree");
            Assert.False(pane.Sidebar.DeleteCommand.CanExecute(null), "Delete is on for a copy the reader cannot reach");
            Assert.False(delete.IsEnabled, "the Delete button is on for a copy the reader cannot reach");
            Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.DeleteEntry));
            Assert.Empty(pane.Staged);
            pane.AssertOnDisk("a.md", "a copy.md", "b.md");
            return;
        }

        pane.TakeTheKeys(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "a copy.md" }, pane.Staged);
        pane.AssertOnDisk("a.md", "b.md");
    });

    /// <summary>A choice goes with the selection the app hands to a row of the same file in
    /// another list. docs open in the tree, then docs/alphaone.md picked in the filter results by
    /// a click, which puts the keys on it, and the keys taken on to the filter field; then the
    /// filter cleared by emptying the field (<paramref name="route"/> "field-emptied") or by the
    /// Clear filter command ("clear-command"). The tree's row of docs/alphaone.md takes the
    /// selection, and the choice with it: Delete is on, and the Delete button stages
    /// docs/alphaone.md. Main stages docs/alphaone.md too, its selection.</summary>
    [Theory]
    [InlineData("field-emptied")]
    [InlineData("clear-command")]
    public void AChoiceGoesWithTheSelectionToTheSameFilesRowWhenTheFilterClears(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("docs/alphaone.md", "# One\n"), ("docs/alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Expand("docs");
        pane.Filter("alpha", shown: ["docs/alphaone.md", "docs/alphatwo.md"]);
        ListBoxItem one = ShownListRow(pane.FilterResultsList, "docs/alphaone.md");
        ClickAsTheMouseDoes(one);
        host.Settle();
        Assert.Same(one, Keyboard.FocusedElement);
        Assert.Equal("docs/alphaone.md", pane.Sidebar.SelectedNode?.Path);
        pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));
        Assert.Equal("alphaone.md", pane.Sidebar.MutationName);

        if (route == "field-emptied")
        {
            pane.Sidebar.FilterText = string.Empty;
            host.Settle();
        }
        else
        {
            pane.RunCommand(pane.Sidebar.ClearFilterCommand);
        }

        FileTreeNodeViewModel selected = Assert.IsType<FileTreeNodeViewModel>(pane.Sidebar.SelectedNode);
        Assert.Equal("docs/alphaone.md", selected.Path);
        Assert.Contains(selected, pane.Node("docs").Children);
        Assert.True(pane.Sidebar.DeleteCommand.CanExecute(null), "Delete is off for the picked file the cleared filter hands to the tree");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/alphaone.md" }, pane.Staged);
        pane.AssertOnDisk("docs/alphatwo.md", "b.md");
    });

    /// <summary>Space chooses a row its list
    /// already shows selected. x.md picked in the dual pane by Down, then a click on the tree's
    /// row h.md, which selects and chooses h.md while the dual pane still shows x.md selected;
    /// then the keys back on x.md and Space, one of the six keys that choose the row they are
    /// pressed on, in any Files list, whether or not they act there. The Delete button stages
    /// x.md and leaves h.md on disk. Main and the change before this fix stage h.md: Space
    /// changed no selection.</summary>
    [Fact]
    public void SpaceOnADualPaneRowItsListShowsSelectedChoosesIt() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        ClickAsTheMouseDoes(pane.TreeRow("h.md"));
        host.Settle();
        Assert.Equal("h.md", pane.Sidebar.SelectedNode?.Path);
        ListBoxItem x = ShownListRow(pane.DualPane, "docs/x.md");
        Assert.True(x.IsSelected, "premise: the dual pane does not show x.md selected");
        pane.TakeTheKeys(x);

        pane.Send(Key.Space, ModifierKeys.None);

        Assert.Equal("x.md", pane.Sidebar.MutationName);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        pane.AssertOnDisk("h.md", "g.md");
    });

    /// <summary>The filter results: alphaone.md picked by a click on its
    /// result, then the keys on alphatwo.md and the Menu key, which chooses it while the results
    /// still show alphaone.md selected; then the keys back on alphaone.md and Space, which
    /// chooses it. The Delete button stages alphaone.md and leaves alphatwo.md on disk. Main
    /// stages alphaone.md, the selection; the change before this fix staged alphatwo.md.</summary>
    [Fact]
    public void SpaceOnAFilterResultItsListShowsSelectedChoosesIt() => RunSta(() =>
    {
        using var host = new ShownShell(("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Filter("alpha", shown: ["alphaone.md", "alphatwo.md"]);
        ListBoxItem one = ShownListRow(pane.FilterResultsList, "alphaone.md");
        ClickAsTheMouseDoes(one);
        host.Settle();
        Assert.Equal("alphaone.md", pane.Sidebar.SelectedNode?.Path);
        pane.Choose(pane.KeysOnListRow(pane.FilterResultsList, "alphatwo.md"));
        Assert.True(one.IsSelected, "premise: the results do not show alphaone.md selected");
        pane.TakeTheKeys(one);

        pane.Send(Key.Space, ModifierKeys.None);

        Assert.Equal("alphaone.md", pane.Sidebar.MutationName);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "alphaone.md" }, pane.Staged);
        pane.AssertOnDisk("alphatwo.md", "b.md");
    });

    /// <summary>A choice that comes before a
    /// Duplicate's late seat ends the copy's claim. x.md picked in the dual pane by Down, the
    /// tree's row g.md chosen by the Menu key, then Duplicate by its button with the tree's work
    /// held, so the copy is written and its publication waits; then the keys on the dual pane's
    /// x.md and the Menu key, which chooses it, before the publication lands. The copy is seated
    /// and not chosen: the Delete button stages x.md, and g.md and g copy.md stay on disk. Main
    /// duplicates x.md, the selection, so it writes no g copy.md; the change before this fix
    /// staged g copy.md.</summary>
    [Fact]
    public void AChoiceBeforeADuplicatesSeatKeepsTheChosenRow() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        TreeViewItem g = pane.TreeRow("g.md");
        pane.TakeTheKeys(g);
        pane.Choose(g);
        Button duplicate = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DuplicateCommand);
        pane.TakeTheKeys(duplicate);
        pane.HoldTreeWork();

        Invoke(duplicate);
        host.Settle();
        Assert.True(File.Exists(Path.Combine(host.Root, "g copy.md")), "premise: Duplicate did not write g copy.md");
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == "g copy.md");
        pane.Choose(pane.KeysOnListRow(pane.DualPane, "docs/x.md"));

        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.Contains(pane.Sidebar.RootNodes, node => node.Path == "g copy.md");
        Assert.Equal("x.md", pane.Sidebar.MutationName);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        pane.AssertOnDisk("g.md", "g copy.md");
    });

    /// <summary>Only the left button, the right button and a touch choose a row: x.md picked in
    /// the dual pane by Down, then a press of the middle button on the tree's row h.md. It moves
    /// no selection; WPF's tree, whose rows hand every button's press to it, gives the keys to
    /// its own selected row g.md, an arrival, which chooses nothing. The name box still names
    /// x.md, and the Delete button stages x.md and leaves h.md and g.md on disk. Main stages x.md
    /// too, its selection; the change before this fix chose h.md on any button and staged
    /// it.</summary>
    [Fact]
    public void AMiddleButtonPressOnARowChoosesNothing() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");

        ClickAsTheMouseDoes(pane.TreeRow("h.md"), MouseButton.Middle);
        host.Settle();

        Assert.Same(pane.TreeRow("g.md"), Keyboard.FocusedElement);
        Assert.Equal("docs/x.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal("x.md", pane.Sidebar.MutationName);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        pane.AssertOnDisk("h.md", "g.md");
    });

    /// <summary>Slate's own trash, then the Delete key again on the row the keys land on. x.md
    /// picked in the tree, then the Delete key, and the trash let finish: x.md goes to the scratch
    /// bin, and the publication lands the keys on y.md, the nearest row, unselected. Then the
    /// Delete key pressed again as a fresh press (<paramref name="presses"/> "twice"), or the
    /// first press held down through the trash and its publication, its repeats arriving on y.md
    /// ("held"). Each does nothing on y.md and says nothing, until the reader acts: one file
    /// goes, y.md and z.md stay on disk, and the keys stay on y.md. Main does the same: y.md is
    /// not its selection. The change before this fix trashed y.md, and held, one file after
    /// another.</summary>
    [Theory]
    [InlineData("twice")]
    [InlineData("held")]
    public void ADeleteHeldOrPressedAgainAfterATrashTakesOneFileAndLeavesTheLandingRow(string presses) => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.TrashWorkerStartingForTesting = null;
        _ = pane.PickTreeRow("x.md");

        if (presses == "twice")
        {
            pane.Send(Key.Delete, ModifierKeys.None);
        }
        else
        {
            CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.None, () => HeldKeys.Down(host.Shell, Key.Delete, held: false));
        }

        pane.SettleTheTrash();
        pane.SettleThePublication();
        Assert.False(File.Exists(Path.Combine(host.Root, "x.md")), "premise: the trash left x.md on disk");
        TreeViewItem y = AssertTheKeysAreOnTheTreeRow("y.md");
        int said = pane.Said.Count;

        if (presses == "twice")
        {
            pane.Send(Key.Delete, ModifierKeys.None);
        }
        else
        {
            CommandPaletteTests.ThreadModifiers.Hold(
                ModifierKeys.None,
                () =>
                {
                    for (int repeat = 0; repeat < 3; repeat++)
                    {
                        HeldKeys.Down(host.Shell, Key.Delete, held: true);
                    }

                    HeldKeys.Up(host.Shell, Key.Delete);
                });
            host.Settle();
        }

        pane.SettleTheTrash();
        pane.SettleThePublication();

        Assert.Equal(new[] { "x.md" }, pane.Staged);
        pane.AssertOnDisk("y.md", "z.md");
        Assert.Same(y, Keyboard.FocusedElement);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable);
    });

    /// <summary>A held F2 on a gone row (#2178): a.md picked in the tree, then renamed to b.md
    /// by Slate while the tree's work is held, so the keys stay on a.md's old row, which takes
    /// no action. F2 pressed there and held, two repeats arriving on the row as the keyboard
    /// sends them: the first press says the palette's sentence for an unavailable command once,
    /// and the repeats say nothing and arm nothing, so the keys stay on the row. After the
    /// publication, b.md holds a.md's text and x.md keeps its own. A guard: with the
    /// repeat check after the refusal, each repeat said the sentence again.</summary>
    [Fact]
    public void AHeldF2OnAGoneRowSaysTheRefusalOnce() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("x.md", "# X\n"));
        using var pane = new KeysPane(host);
        TreeViewItem a = pane.PickTreeRow("a.md");
        pane.HoldTreeWork();
        pane.Sidebar.MutationName = "b.md";
        Assert.True(pane.Sidebar.TryRenameSelected(), "premise: a.md was not renamed");
        Assert.Same(a, Keyboard.FocusedElement);
        Assert.True(pane.Sidebar.TheKeysRowIsGone, "premise: the row the keys are on still takes the actions");
        int said = pane.Said.Count;

        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.None,
            () =>
            {
                HeldKeys.Down(host.Shell, Key.F2, held: false);
                HeldKeys.Down(host.Shell, Key.F2, held: true);
                HeldKeys.Down(host.Shell, Key.F2, held: true);
                HeldKeys.Up(host.Shell, Key.F2);
            });
        host.Settle();

        Assert.Single(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable { Reason: SlateCommandRegistrar.UnavailableReason });
        Assert.Same(a, Keyboard.FocusedElement);
        pane.ReleaseTreeWork();
        pane.SettleThePublication();
        Assert.False(File.Exists(Path.Combine(host.Root, "a.md")), "a.md is on disk again");
        Assert.Equal("# A", File.ReadAllText(Path.Combine(host.Root, "b.md")).Trim());
        Assert.Equal("# X", File.ReadAllText(Path.Combine(host.Root, "x.md")).Trim());
    });

    /// <summary>The reader moves the keys after Slate's own trash: x.md picked and trashed by
    /// the Delete key, the trash let finish, the keys landed on y.md; then Down and Up, which
    /// pick z.md and y.md, and the Delete key, which trashes y.md. z.md stays on disk. Main and
    /// the change before this fix do the same.</summary>
    [Fact]
    public void AnArrowAwayAndBackAfterATrashsLandingLetsDeleteTakeTheLandingRow() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.TrashWorkerStartingForTesting = null;
        _ = pane.PickTreeRow("x.md");
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();
        _ = AssertTheKeysAreOnTheTreeRow("y.md");

        pane.Send(Key.Down, ModifierKeys.None);
        Assert.Equal("z.md", pane.Sidebar.SelectedNode?.Path);
        pane.Send(Key.Up, ModifierKeys.None);
        Assert.Equal("y.md", pane.Sidebar.SelectedNode?.Path);
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();

        Assert.Equal(new[] { "x.md", "y.md" }, pane.Staged);
        Assert.False(File.Exists(Path.Combine(host.Root, "y.md")), "the Delete key left y.md on disk once the reader came back to it");
        pane.AssertOnDisk("z.md");
    });

    /// <summary>A choice made before a Duplicate's seat beats the copy, in the tree too, with the
    /// keys on no Files row at the seat. a.md picked, Duplicate by its button with the tree's
    /// work held, so a copy.md is written and its publication waits; then m.md chosen by a press
    /// of the right button on it (<paramref name="route"/> "right-click"), which moves neither
    /// the keys nor the selection there (the tree hands the keys to its selected row a.md), or by
    /// the Menu key with the keys put on it ("menu-key"); then the keys on the Delete button and
    /// the publication let land. The copy is seated and not chosen: the name box names m.md, and
    /// the Delete button stages m.md and leaves a.md and a copy.md on disk. Main stages a copy.md,
    /// its selection; the change before this fix let the seat choose the copy, since the keys
    /// were on no Files row.</summary>
    [Theory]
    [InlineData("right-click")]
    [InlineData("menu-key")]
    public void AChoiceInTheTreeBeforeADuplicatesSeatBeatsTheCopy(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("m.md", "# M\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        _ = pane.PickTreeRow("a.md");
        Button duplicate = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DuplicateCommand);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(duplicate);
        pane.HoldTreeWork();

        Invoke(duplicate);
        host.Settle();
        Assert.True(File.Exists(Path.Combine(host.Root, "a copy.md")), "premise: Duplicate did not write a copy.md");
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == "a copy.md");
        if (route == "right-click")
        {
            ClickAsTheMouseDoes(pane.TreeRow("m.md"), MouseButton.Right);
            host.Settle();
            Assert.Equal("a.md", pane.Sidebar.SelectedNode?.Path);
        }
        else
        {
            pane.Choose(pane.KeysOnTreeRowUnselected("m.md"));
        }

        Assert.Equal("m.md", pane.Sidebar.MutationName);
        pane.TakeTheKeys(delete);
        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.Contains(pane.Sidebar.RootNodes, node => node.Path == "a copy.md");
        Assert.Equal("m.md", pane.Sidebar.MutationName);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "m.md" }, pane.Staged);
        pane.AssertOnDisk("a.md", "a copy.md", "z.md");
    });

    /// <summary>A pick of a closed folder that holds a hidden selection chooses it. f opened
    /// and closed, then f/x.md made the selection while f is closed, as Slate's own move or
    /// rename into a closed folder seats it; then w.md, below f, chosen by the Menu key or by
    /// Space (<paramref name="route"/> "menu-key", "space"), and Up, which picks f, or UI
    /// Automation's Select on f ("uia-select"). The walk to the Delete button takes f: its
    /// question opens and is answered no, so f is staged and nothing goes. Main takes f too, its
    /// selection. The change before this fix took the pick for the tree's own move out of a
    /// closing row and trashed w.md with no question.</summary>
    [Theory]
    [InlineData("menu-key")]
    [InlineData("space")]
    [InlineData("uia-select")]
    public void APickOfAClosedFolderHoldingAHiddenSelectionChoosesIt(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("w.md", "# W\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Expand("f");
        pane.Node("f").IsExpanded = false;
        host.Settle();
        pane.Sidebar.SelectedNode = pane.Node("f/x.md");
        host.Settle();
        Assert.Equal("f/x.md", pane.Sidebar.SelectedNode?.Path);
        Assert.False(pane.Node("f").IsExpanded, "premise: f is open");
        TreeViewItem w = pane.KeysOnTreeRowUnselected("w.md");
        if (route == "space")
        {
            pane.Send(Key.Space, ModifierKeys.None);
        }
        else
        {
            pane.Choose(w);
        }

        TreeViewItem f = pane.TreeRow("f");
        if (route == "uia-select")
        {
            var treePeer = (ItemsControlAutomationPeer)UIElementAutomationPeer.CreatePeerForElement((TreeView)host.Shell.FindName("FilesTree"));
            ItemAutomationPeer fPeer = (treePeer.GetChildren() ?? []).OfType<ItemAutomationPeer>()
                .Single(peer => ReferenceEquals(peer.Item, f.DataContext));
            ((ISelectionItemProvider)fPeer.GetPattern(PatternInterface.SelectionItem)).Select();
            host.Settle();
        }
        else
        {
            pane.Send(Key.Up, ModifierKeys.None);
            Assert.Same(f, Keyboard.FocusedElement);
        }

        Assert.Equal("f", pane.Sidebar.SelectedNode?.Path);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "f" }, pane.Staged);
        Assert.Single(pane.Confirms);
        pane.AssertOnDisk("f/x.md", "w.md", "z.md");
    });

    /// <summary>The tree's own move of the selection out of a closing folder chooses nothing.
    /// f open, f/x.md picked by the keys, then the keys on f, unselected, and Left, which closes
    /// f: WPF's tree moves the selection to f. Then Right, which opens f again, and the keys on
    /// the Delete button: it stages f/x.md, the row the reader chose last, with no question, and
    /// f/y.md stays on disk. Main stages f, its selection; the change before this fix chose f
    /// where WPF handles the Left key before the tree's binding writes the close.</summary>
    [Fact]
    public void TheLeftKeyClosingTheFolderAroundThePickedRowChoosesNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("w.md", "# W\n"));
        using var pane = new KeysPane(host);
        pane.Expand("f");
        TreeViewItem fRow = pane.TreeRow("f");
        fRow.UpdateLayout();
        var x = (TreeViewItem)(fRow.ItemContainerGenerator.ContainerFromItem(pane.Node("f/x.md"))
            ?? throw new InvalidOperationException("f/x.md has no shown row"));
        pane.TakeTheKeys(x);
        Assert.True(x.IsSelected, "premise: f/x.md's row did not take the tree's selection with the keys");
        Assert.Equal("f/x.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Same(fRow, pane.KeysOnTreeRowUnselected("f"));

        pane.Send(Key.Left, ModifierKeys.None);
        Assert.False(pane.Node("f").IsExpanded, "premise: Left did not close f");
        Assert.Equal("f", pane.Sidebar.SelectedNode?.Path);
        pane.Send(Key.Right, ModifierKeys.None);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Node("f").IsExpanded && pane.Node("f").HasLoadedChildren, TimeSpan.FromSeconds(30)),
            "premise: Right did not open f again");
        host.Settle();
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "f/x.md" }, pane.Staged);
        Assert.Empty(pane.Confirms);
        pane.AssertOnDisk("f/x.md", "f/y.md", "w.md");
    });

    /// <summary>The walk a reader takes through the filter, with the picked file in a folder the
    /// tree never opened. c.md picked in the tree, then the filter alpha, the keys on the first
    /// result and Down, which picks docs/alphatwo.md; then the keys on the filter field and
    /// Escape, which clears the filter. The tree has not opened docs, so it neither shows nor
    /// reveals docs/alphatwo.md, and the clear hands the selection to the tree's own selected row
    /// c.md, another file, which the reader did not choose. The choice stays on
    /// docs/alphatwo.md: the name box names it, Move to Trash is off with the palette's sentence,
    /// and nothing is staged. Main moves c.md to the Recycle Bin from the Delete button, its
    /// selection.</summary>
    [Fact]
    public void AFilterClearThatHandsTheSelectionToAnotherFileTurnsTheActionsOff() => RunSta(() =>
    {
        using var host = new ShownShell(("docs/alphaone.md", "# One\n"), ("docs/alphatwo.md", "# Two\n"), ("c.md", "# C\n"));
        using var pane = new KeysPane(host);
        _ = pane.PickTreeRow("c.md");
        pane.Filter("alpha", shown: ["docs/alphaone.md", "docs/alphatwo.md"]);
        ListBoxItem first = pane.KeysOnListRow(pane.FilterResultsList, "docs/alphaone.md");
        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.None,
            () => Assert.True(Press(first, Key.Down), "Down on the first result went unhandled"));
        host.Settle();
        Assert.Equal("docs/alphatwo.md", pane.Sidebar.SelectedNode?.Path);
        pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));

        pane.Send(Key.Escape, ModifierKeys.None);
        pane.SettleThePublication();

        Assert.False(pane.Sidebar.IsFilterActive, "premise: Escape left the filter on");
        Assert.False(pane.Node("docs").IsExpanded, "premise: the clear opened docs");
        Assert.Equal("c.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal("alphatwo.md", pane.Sidebar.MutationName);
        Assert.False(pane.Sidebar.DeleteCommand.CanExecute(null), "Move to Trash is on for a file the reader did not choose");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.DeleteEntry));
        Assert.Empty(pane.Staged);
        pane.AssertOnDisk("docs/alphaone.md", "docs/alphatwo.md", "c.md");
    });

    /// <summary>A pick during Slate's own trash is the reader's own move. x.md picked and the
    /// Delete key pressed, its trash held at its first worker; Down, which picks y.md while the
    /// trash runs; then the trash let finish. The keys were on y.md when the update landed, so
    /// no landing moved them and nothing holds the Delete key back: it trashes y.md, and z.md
    /// stays on disk. Main does the same: y.md is its selection. The change before this fix held
    /// the Delete key back from the moment core's delete returned, wherever the keys were.</summary>
    [Fact]
    public void ADeleteOnARowPickedDuringATrashTakesThatRow() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        using var trashGate = new ManualResetEventSlim(initialState: false);
        pane.Sidebar.TrashWorkerStartingForTesting = token =>
        {
            _ = trashGate.Wait(Parks.Bound);
        };
        try
        {
            _ = pane.PickTreeRow("x.md");
            pane.Send(Key.Delete, ModifierKeys.None);
            Assert.True(pane.Sidebar.IsTrashing, "premise: the Delete key started no trash");
            pane.Send(Key.Down, ModifierKeys.None);
            Assert.Equal("y.md", pane.Sidebar.SelectedNode?.Path);

            trashGate.Set();
            pane.SettleTheTrash();
            pane.SettleThePublication();
            Assert.False(File.Exists(Path.Combine(host.Root, "x.md")), "premise: the trash left x.md on disk");
            _ = AssertTheKeysAreOnTheTreeRow("y.md");
            pane.Send(Key.Delete, ModifierKeys.None);
            pane.SettleTheTrash();
            pane.SettleThePublication();

            Assert.Equal(new[] { "x.md", "y.md" }, pane.Staged);
            Assert.False(File.Exists(Path.Combine(host.Root, "y.md")), "the Delete key left y.md, picked during the trash, on disk");
            pane.AssertOnDisk("z.md");
        }
        finally
        {
            trashGate.Set();
        }
    });

    /// <summary>The landing after a trash of checked rows holds the Delete key back too, with
    /// the palette closed before the trash finishes. x.md picked and checked by Space, then the
    /// palette opened by its chord there and its Move Checked Items to the Recycle Bin run, with
    /// the trash's workers held; the palette's close gives the keys back to x.md while the trash
    /// still runs, and only then is the trash let finish. Its update lands with no surface open,
    /// and R-9's landing puts the keys on y.md, unselected. The Delete key then does nothing and
    /// says nothing: y.md and z.md stay on disk and the keys stay on y.md. Main does the same:
    /// y.md is not its selection. The change before this fix held the key back only after the
    /// trash of one row. The other order, the update landed under the open palette, is
    /// <see cref="ADeleteOnTheRowThePalettesCloseLandsOnAfterATrashUnderItDoesNothing"/>.</summary>
    [Fact]
    public void ADeleteOnTheRowACheckedTrashFromThePaletteLandedOnDoesNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        using var trashGate = new ManualResetEventSlim(initialState: false);
        pane.Sidebar.TrashWorkerStartingForTesting = token =>
        {
            _ = trashGate.Wait(Parks.Bound);
        };
        try
        {
            _ = pane.PickTreeRow("x.md");
            pane.Send(Key.Space, ModifierKeys.None);
            Assert.Equal(1, pane.Sidebar.BatchSelectionCount);

            pane.RunFromThePalettesChord(ChordTable.Ids.SidebarTrashSelected);
            Assert.True(pane.Sidebar.IsTrashing, "premise: the trash finished before the palette closed");
            _ = AssertTheKeysAreOnTheTreeRow("x.md");

            trashGate.Set();
            pane.SettleTheTrash();
            pane.SettleThePublication();
            Assert.False(File.Exists(Path.Combine(host.Root, "x.md")), "premise: the trash left x.md on disk");
            TreeViewItem y = AssertTheKeysAreOnTheTreeRow("y.md");
            int said = pane.Said.Count;
            pane.Send(Key.Delete, ModifierKeys.None);
            pane.SettleTheTrash();
            pane.SettleThePublication();

            Assert.Equal(new[] { "x.md" }, pane.Staged);
            pane.AssertOnDisk("y.md", "z.md");
            Assert.Same(y, Keyboard.FocusedElement);
            Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable);
        }
        finally
        {
            trashGate.Set();
        }
    });

    /// <summary>Slate's own trash finishes, and its update lands, while the palette is still
    /// open; then the palette's close, then the Delete key. x.md picked, and checked by Space
    /// (<paramref name="route"/> "checked"); the palette opened by its chord, which chooses
    /// x.md, and its Move Checked Items to the Recycle Bin run, or its Move to Trash ("row");
    /// the trash let finish and its update land with the palette open, so R-9's landing gives
    /// way to the palette. The close's return then lands the keys on y.md, unselected. The
    /// Delete key there does nothing and says nothing: y.md and z.md stay on disk and the keys
    /// stay on y.md. Main does the same: y.md is not its selection. The change before this fix
    /// held the key back only on R-9's landing, so the press trashed y.md.</summary>
    [Theory]
    [InlineData("checked")]
    [InlineData("row")]
    public void ADeleteOnTheRowThePalettesCloseLandsOnAfterATrashUnderItDoesNothing(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.TrashWorkerStartingForTesting = null;
        _ = pane.PickTreeRow("x.md");
        if (route == "checked")
        {
            pane.Send(Key.Space, ModifierKeys.None);
            Assert.Equal(1, pane.Sidebar.BatchSelectionCount);
        }

        pane.RunFromThePalettesChordAndKeepItOpen(route == "checked" ? ChordTable.Ids.SidebarTrashSelected : ChordTable.Ids.DeleteEntry);
        pane.SettleTheTrash();
        pane.SettleThePublication();
        AssertTheRemovalLandedUnder(host, pane, host.Shell.CommandPaletteOverlay, ModalSurface.CommandPalette, "x.md");
        host.Lifecycle.Palette.Dismiss();
        host.Settle();

        AssertADeleteDoesNothingOnTheLandedRow(pane, "y.md", staged: ["x.md"], kept: ["y.md", "z.md"]);
    });

    /// <summary>The same under a sheet. x.md picked; then the Delete key, with the trash's
    /// workers held, and Settings opened while the trash runs, then the trash let finish
    /// (<paramref name="removal"/> "trash"); or Settings opened, then x.md deleted on disk by
    /// another program and the rescan's update published ("outside"). The update lands while
    /// Settings holds the keys, so R-9's landing gives way to it. Settings' close then lands the
    /// keys on y.md, unselected. The Delete key there does nothing and says nothing: y.md and
    /// z.md stay on disk. Main does the same: y.md is not its selection. The change before this
    /// fix held the key back only on R-9's landing, so the press trashed y.md.</summary>
    [Theory]
    [InlineData("trash")]
    [InlineData("outside")]
    public void ADeleteOnTheRowASheetsCloseLandsOnAfterARemovalUnderItDoesNothing(string removal) => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        // The device state sits outside the vault, so the rescan lists no folder of the
        // sidebar's own above y.md.
        using var pane = new KeysPane(host, deviceStateOutsideTheVault: true);
        using var trashGate = new ManualResetEventSlim(initialState: false);
        if (removal == "trash")
        {
            pane.Sidebar.TrashWorkerStartingForTesting = token =>
            {
                _ = trashGate.Wait(Parks.Bound);
            };
        }

        try
        {
            _ = pane.PickTreeRow("x.md");
            if (removal == "trash")
            {
                pane.Send(Key.Delete, ModifierKeys.None);
                Assert.True(pane.Sidebar.IsTrashing, "premise: the Delete key started no trash");
            }

            OpenSettings(host);
            if (removal == "trash")
            {
                trashGate.Set();
                pane.SettleTheTrash();
                pane.SettleThePublication();
            }
            else
            {
                File.Delete(Path.Combine(host.Root, "x.md"));
                PublishARescan(host, pane);
            }

            AssertTheRemovalLandedUnder(host, pane, host.Shell.SettingsOverlay, ModalSurface.Settings, "x.md");
            host.Lifecycle.CloseSettings();
            host.Settle();

            if (removal == "trash")
            {
                AssertADeleteDoesNothingOnTheLandedRow(pane, "y.md", staged: ["x.md"], kept: ["y.md", "z.md"]);
            }
            else
            {
                AssertADeleteDoesNothingOnTheLandedRow(pane, "y.md", staged: [], kept: ["y.md", "z.md"]);
            }
        }
        finally
        {
            trashGate.Set();
        }
    });

    /// <summary>The same with a delete outside Slate under the palette. x.md picked, then the
    /// palette opened by its chord; x.md deleted on disk by another program and the rescan's
    /// update published while the palette holds the keys, so R-9's landing gives way to it. The
    /// palette's close then lands the keys on y.md, unselected. The Delete key there does nothing
    /// and says nothing: nothing is staged, and y.md and z.md stay on disk. Main does the same:
    /// y.md is not its selection. The change before this fix held the key back only on R-9's
    /// landing, so the press staged y.md.</summary>
    [Fact]
    public void ADeleteOnTheRowThePalettesCloseLandsOnAfterAnOutsideDeleteUnderItDoesNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        // The device state sits outside the vault, so the rescan lists no folder of the
        // sidebar's own above y.md.
        using var pane = new KeysPane(host, deviceStateOutsideTheVault: true);
        _ = pane.PickTreeRow("x.md");
        pane.OpenThePaletteByItsChord();

        File.Delete(Path.Combine(host.Root, "x.md"));
        PublishARescan(host, pane);
        AssertTheRemovalLandedUnder(host, pane, host.Shell.CommandPaletteOverlay, ModalSurface.CommandPalette, "x.md");
        host.Lifecycle.Palette.Dismiss();
        host.Settle();

        AssertADeleteDoesNothingOnTheLandedRow(pane, "y.md", staged: [], kept: ["y.md", "z.md"]);
    });

    /// <summary>The reader's own move after the palette's close lets the Delete key act. Slate's
    /// own trash of x.md from the palette's Move to Trash, finished with its update landed under
    /// the open palette; the close's return lands the keys on y.md, where the Delete key does
    /// nothing. Then Down and Up, which pick z.md and y.md, and the Delete key, which trashes
    /// y.md; z.md stays on disk. Main does the same. The change before this fix trashed y.md at
    /// the first press.</summary>
    [Fact]
    public void AnArrowAwayAndBackAfterThePalettesCloseLetsDeleteTakeTheLandedRow() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.TrashWorkerStartingForTesting = null;
        _ = pane.PickTreeRow("x.md");
        pane.RunFromThePalettesChordAndKeepItOpen(ChordTable.Ids.DeleteEntry);
        pane.SettleTheTrash();
        pane.SettleThePublication();
        AssertTheRemovalLandedUnder(host, pane, host.Shell.CommandPaletteOverlay, ModalSurface.CommandPalette, "x.md");
        host.Lifecycle.Palette.Dismiss();
        host.Settle();
        AssertADeleteDoesNothingOnTheLandedRow(pane, "y.md", staged: ["x.md"], kept: ["y.md", "z.md"]);

        pane.Send(Key.Down, ModifierKeys.None);
        Assert.Equal("z.md", pane.Sidebar.SelectedNode?.Path);
        pane.Send(Key.Up, ModifierKeys.None);
        Assert.Equal("y.md", pane.Sidebar.SelectedNode?.Path);
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();

        Assert.Equal(new[] { "x.md", "y.md" }, pane.Staged);
        Assert.False(File.Exists(Path.Combine(host.Root, "y.md")), "the Delete key left y.md on disk once the reader came back to it");
        pane.AssertOnDisk("z.md");
    });

    /// <summary>A delete outside Slate under the palette, with the dual pane on or off. The
    /// dual pane turned on and f picked in the tree, so the pane lists f/x.md and
    /// f/y.md; then f opened and Down, which picks f/x.md in the tree; then the dual pane turned
    /// off again when <paramref name="dualPane"/> is "off". The palette opened by its chord;
    /// f/x.md deleted on disk by another program and the rescan's update published while the
    /// palette holds the keys. The rescan's publication relists the pane, so with the pane on
    /// it lists f/y.md alone; turned off, it lists nothing. The palette's close then lands the
    /// keys on a.md, the tree's first row, unselected.
    /// The Delete key there does nothing and says nothing: nothing is staged, and a.md and f/y.md
    /// stay on disk. Main does the same: a.md is not its selection.</summary>
    [Theory]
    [InlineData("on")]
    [InlineData("off")]
    public void ADeleteOnTheRowThePalettesCloseLandsOnDoesNothingWithTheDualPaneOnOrOff(string dualPane) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("f/x.md", "# X\n"), ("f/y.md", "# Y\n"));
        using var pane = new KeysPane(host, deviceStateOutsideTheVault: true);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        _ = pane.PickTreeRow("f");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.DualPaneFiles.Count == 2, TimeSpan.FromSeconds(30)),
            "premise: the dual pane never listed f");
        pane.Expand("f");
        pane.Send(Key.Down, ModifierKeys.None);
        Assert.Equal("f/x.md", pane.Sidebar.SelectedNode?.Path);
        if (dualPane == "off")
        {
            pane.Sidebar.IsDualPaneEnabled = false;
            host.Settle();
        }

        pane.OpenThePaletteByItsChord();
        File.Delete(Path.Combine(host.Root, "f", "x.md"));
        PublishARescan(host, pane);
        AssertTheRemovalLandedUnder(host, pane, host.Shell.CommandPaletteOverlay, ModalSurface.CommandPalette, "f/x.md");
        Assert.Equal(dualPane == "on" ? ["f/y.md"] : [], pane.Sidebar.DualPaneFiles.Select(row => row.Path).ToArray());
        host.Lifecycle.Palette.Dismiss();
        host.Settle();

        AssertADeleteDoesNothingOnTheLandedRow(pane, "a.md", staged: [], kept: ["a.md", "f/y.md"]);
    });

    /// <summary>The dual pane's landing after its relist is a landing of Slate's own. The dual
    /// pane on and f picked in the tree, so the pane lists f/x.md, f/y.md and f/z.md; the keys on
    /// the pane's f/y.md, unselected; f/y.md deleted on disk by another program and the rescan's
    /// update published. The publication relists f, takes the f/y.md row out of the pane and
    /// lands the keys on the row after it, unselected. The Delete key there does nothing, says
    /// nothing and chooses nothing: the name box names what it named before, nothing is staged,
    /// and f/x.md and f/z.md stay on disk. Main keeps the f/y.md row with the keys on it, and its
    /// Delete key in the dual pane trashes nothing.</summary>
    [Fact]
    public void TheDeleteKeyChoosesNothingOnTheDualPaneRowARelistLandsOn() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("f/z.md", "# Z\n"));
        using var pane = new KeysPane(host, deviceStateOutsideTheVault: true);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        _ = pane.PickTreeRow("f");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.DualPaneFiles.Count == 3, TimeSpan.FromSeconds(30)),
            "premise: the dual pane never listed f");
        string[] listed = [.. pane.Sidebar.DualPaneFiles.Select(row => row.Path)];
        int gone = Array.IndexOf(listed, "f/y.md");
        string survivor = gone + 1 < listed.Length ? listed[gone + 1] : listed[gone - 1];
        _ = pane.KeysOnListRow(pane.DualPane, "f/y.md");
        string named = pane.Sidebar.MutationName;

        File.Delete(Path.Combine(host.Root, "f", "y.md"));
        PublishARescan(host, pane);

        Assert.Equal(new[] { "f/x.md", "f/z.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path).Order(StringComparer.Ordinal));
        ListBoxItem landed = ShownListRow(pane.DualPane, survivor);
        Assert.Same(landed, Keyboard.FocusedElement);
        Assert.False(landed.IsSelected, $"the relist's landing selected {survivor}'s pane row");
        int said = pane.Said.Count;

        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();

        Assert.Equal(named, pane.Sidebar.MutationName);
        Assert.Empty(pane.Staged);
        pane.AssertOnDisk("f/x.md", "f/z.md");
        Assert.Same(landed, Keyboard.FocusedElement);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable);
    });

    /// <summary>Escape in the name box after a delete outside Slate. x.md picked and the keys
    /// handed to the name box; x.md deleted on disk by another program and the rescan's update
    /// published while the box holds the keys, so no landing comes. Then Escape, whose landing
    /// puts the keys on y.md, the tree's first row, unselected. The Delete key there does nothing
    /// and says nothing: nothing is staged, and y.md and z.md stay on disk. Main does the same:
    /// y.md is not its selection.</summary>
    [Fact]
    public void ADeleteOnTheRowEscapeFromTheNameBoxLandsOnAfterAnOutsideDeleteDoesNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host, deviceStateOutsideTheVault: true);
        _ = pane.PickTreeRow("x.md");
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        pane.TakeTheKeys(nameBox);

        File.Delete(Path.Combine(host.Root, "x.md"));
        PublishARescan(host, pane);
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == "x.md");
        Assert.Same(nameBox, Keyboard.FocusedElement);
        Assert.True(Press(nameBox, Key.Escape), "Escape in the name box went unhandled");
        host.Settle();

        AssertADeleteDoesNothingOnTheLandedRow(pane, "y.md", staged: [], kept: ["y.md", "z.md"]);
    });

    /// <summary>The reader's own landing on the held row lets the Delete key take it. x.md
    /// picked, then the palette opened by its chord; x.md deleted on disk by another program and
    /// the rescan's update published under it; the palette's close lands the keys on y.md,
    /// unselected, and holds the Delete key back there. Then the ring's landing of the status bar
    /// and of the Files pane, as F6 lands them, which puts the keys on y.md again by the reader's
    /// own move. The Delete key there stages y.md, and z.md stays on disk. Main stages nothing:
    /// y.md is not its selection.</summary>
    [Fact]
    public void AnF6LandingOnTheHeldRowLetsDeleteTakeIt() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host, deviceStateOutsideTheVault: true);
        _ = pane.PickTreeRow("x.md");
        pane.OpenThePaletteByItsChord();
        File.Delete(Path.Combine(host.Root, "x.md"));
        PublishARescan(host, pane);
        AssertTheRemovalLandedUnder(host, pane, host.Shell.CommandPaletteOverlay, ModalSurface.CommandPalette, "x.md");
        host.Lifecycle.Palette.Dismiss();
        host.Settle();
        _ = AssertTheKeysAreOnTheTreeRow("y.md");
        Assert.True(pane.Sidebar.TheDeleteKeyIsHeldBack, "premise: the palette's close left the Delete key free on y.md");

        Assert.True(host.Land(ShellRegionKind.StatusBar), "premise: the ring could not land the status bar");
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Files), "premise: the ring could not land the Files pane");
        host.Settle();
        _ = AssertTheKeysAreOnTheTreeRow("y.md");
        Assert.NotEqual("y.md", pane.Sidebar.SelectedNode?.Path);
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();

        Assert.Equal(new[] { "y.md" }, pane.Staged);
        pane.AssertOnDisk("z.md");
    });

    /// <summary>The reader's own landing frees the Delete key on the row the keys are already on.
    /// x.md picked, then the palette opened by its chord; x.md deleted on disk by another program
    /// and the rescan's update published under it; the palette's close lands the keys on y.md,
    /// unselected, and holds the Delete key back there. Then, with the keys still on y.md, the
    /// reader's landing of the Files tree by UI Automation's SetFocus on the tree. The keys stay
    /// on y.md, so no row takes them anew. The Delete key there stages y.md, and z.md stays on
    /// disk. (Ctrl+Alt+Left inside the Files pane is no landing: the pane is the leftmost, so
    /// the window says no pane is there and moves nothing.)</summary>
    [Fact]
    public void AReadersLandingOnTheHeldRowTheKeysAreOnLetsDeleteTakeIt() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host, deviceStateOutsideTheVault: true);
        _ = pane.PickTreeRow("x.md");
        pane.OpenThePaletteByItsChord();
        File.Delete(Path.Combine(host.Root, "x.md"));
        PublishARescan(host, pane);
        AssertTheRemovalLandedUnder(host, pane, host.Shell.CommandPaletteOverlay, ModalSurface.CommandPalette, "x.md");
        host.Lifecycle.Palette.Dismiss();
        host.Settle();
        TreeViewItem y = AssertTheKeysAreOnTheTreeRow("y.md");
        Assert.True(pane.Sidebar.TheDeleteKeyIsHeldBack, "premise: the palette's close left the Delete key free on y.md");

        UIElementAutomationPeer.CreatePeerForElement(host.Shell.FilesTree).SetFocus();
        host.Settle();
        Assert.Same(y, AssertTheKeysAreOnTheTreeRow("y.md"));
        Assert.NotEqual("y.md", pane.Sidebar.SelectedNode?.Path);
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();

        Assert.Equal(new[] { "y.md" }, pane.Staged);
        pane.AssertOnDisk("z.md");
    });

    /// <summary>A key that moves nothing ends nothing. x.md picked and trashed by the Delete key,
    /// the trash let finish, the keys landed on y.md; then Escape and the Delete key. Nothing
    /// more goes, nothing is said, and the keys stay on y.md. Main does the same. The change
    /// before this fix let any key but Delete end the hold.</summary>
    [Fact]
    public void EscapeThenDeleteOnTheRowATrashLandedOnDoesNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.TrashWorkerStartingForTesting = null;
        _ = pane.PickTreeRow("x.md");
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();
        TreeViewItem y = AssertTheKeysAreOnTheTreeRow("y.md");
        int said = pane.Said.Count;

        pane.Send(Key.Escape, ModifierKeys.None);
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();

        Assert.Equal(new[] { "x.md" }, pane.Staged);
        pane.AssertOnDisk("y.md", "z.md");
        Assert.Same(y, Keyboard.FocusedElement);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable);
    });

    /// <summary>A close that moves the tree's own selected row is no pick while a list's row
    /// holds the sidebar's selection. The dual pane on, folder F open and F/sub picked in the
    /// tree, so the pane lists F/sub's files; then d.md picked in the pane by a click, which
    /// leaves the tree's own row F/sub selected (WB-6), and the keys on the filter field; then
    /// Collapse All. WPF's tree moves its selection to F, and the sidebar's selection follows, but
    /// F is not chosen: the chosen row is still d.md, which the pane, now listing F, no longer
    /// shows, so the actions are off: Move to Trash says the palette's sentence and nothing is
    /// staged. Main takes F, its selection. The change before this fix chose F, since it judged
    /// the close by the sidebar's selection.</summary>
    [Fact]
    public void CollapseAllMovingTheTreesOwnRowChoosesNothingWhileAListRowIsTheSelection() => RunSta(() =>
    {
        using var host = new ShownShell(("F/sub/d.md", "# D\n"), ("F/sub/e.md", "# E\n"), ("w.md", "# W\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Expand("F");
        TreeViewItem fRow = pane.TreeRow("F");
        fRow.UpdateLayout();
        var sub = (TreeViewItem)(fRow.ItemContainerGenerator.ContainerFromItem(pane.Node("F/sub"))
            ?? throw new InvalidOperationException("F/sub has no shown row"));
        pane.TakeTheKeys(sub);
        Assert.Equal("F/sub", pane.Sidebar.SelectedNode?.Path);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.DualPaneFiles.Count == 2, TimeSpan.FromSeconds(30)),
            "premise: the dual pane never listed F/sub");
        host.Settle();
        ClickAsTheMouseDoes(ShownListRow(pane.DualPane, "F/sub/d.md"));
        host.Settle();
        Assert.Equal("F/sub/d.md", pane.Sidebar.SelectedNode?.Path);
        Assert.True(sub.IsSelected, "premise: the tree's own row F/sub let go of its selection");
        pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));

        pane.RunCommand(pane.Sidebar.CollapseAllCommand);
        host.Settle();

        Assert.False(pane.Node("F").IsExpanded, "premise: Collapse All left F open");
        Assert.Equal("F", pane.Sidebar.SelectedNode?.Path);
        Assert.False(pane.Sidebar.DeleteCommand.CanExecute(null), "Move to Trash is on for F, which the reader did not choose");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.DeleteEntry));
        Assert.Empty(pane.Staged);
    });

    /// <summary>The window holding the keys keeps a chosen row that is not the selection. x.md
    /// picked in the dual pane by Down, then Ctrl+Up to a.md and the Menu key, which chooses a.md
    /// and leaves x.md the selection; one Shift+Tab to the tree's own row g.md; the keys taken
    /// off every element, the window's own record of its focused element cleared, and the window
    /// given the keys; then the keys back on g.md by focus. The name box names a.md, and the walk
    /// to the Delete button stages a.md and leaves x.md and g.md on disk. A choice dropped on the
    /// way would give the actions to the selection, x.md. Main stages x.md, its
    /// selection.</summary>
    [Fact]
    public void TheWindowHoldingTheKeysKeepsAChosenRowThatIsNotTheSelection() => RunSta(() =>
    {
        using var host = PickedVault();
        using var pane = new KeysPane(host);
        PickXInTheDualPane(host, pane, "g.md");
        pane.Send(Key.Up, ModifierKeys.Control);
        pane.Choose((UIElement)Keyboard.FocusedElement);
        Assert.Equal("a.md", pane.Sidebar.MutationName);
        Assert.Equal("docs/x.md", pane.Sidebar.SelectedNode?.Path);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.PressTab(shift: true);
        TreeViewItem g = pane.TreeRow("g.md");
        Assert.Same(g, Keyboard.FocusedElement);

        Keyboard.ClearFocus();
        FocusManager.SetFocusedElement(host.Shell, null);
        _ = Keyboard.Focus(host.Shell);
        host.Settle();
        Assert.True(ReferenceEquals(host.Shell, Keyboard.FocusedElement), $"premise: the window did not keep the keys (they are on {Keyboard.FocusedElement})");
        Assert.Same(g, Keyboard.Focus(g));
        host.Settle();

        Assert.Equal("a.md", pane.Sidebar.MutationName);
        _ = pane.ShiftTabTo(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/a.md" }, pane.Staged);
        pane.AssertOnDisk("docs/x.md", "g.md");
    });

    /// <summary>Another program deletes the file the keys are on. x.md picked, then deleted on
    /// disk and the rescan's update published: R-9's landing puts the keys on y.md, unselected.
    /// The Delete key does nothing and says nothing there; then Down and Up, which pick z.md and
    /// y.md, and the Delete key stages y.md. Main does the same: y.md is not its selection until
    /// the reader picks it. The change before this fix held the key back only after Slate's own
    /// trash, so the first press staged y.md.</summary>
    [Fact]
    public void ADeleteOnTheRowAnOutsideDeleteLandedOnWaitsForTheReadersMove() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        _ = pane.PickTreeRow("x.md");
        File.Delete(Path.Combine(host.Root, "x.md"));
        PublishARescan(host, pane);
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == "x.md");
        TreeViewItem y = AssertTheKeysAreOnTheTreeRow("y.md");
        int said = pane.Said.Count;

        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        Assert.Empty(pane.Staged);
        Assert.Same(y, Keyboard.FocusedElement);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable);

        pane.Send(Key.Down, ModifierKeys.None);
        Assert.Equal("z.md", pane.Sidebar.SelectedNode?.Path);
        pane.Send(Key.Up, ModifierKeys.None);
        Assert.Equal("y.md", pane.Sidebar.SelectedNode?.Path);
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "y.md" }, pane.Staged);
    });

    /// <summary>An update that lands before the trash's own records reach the deleted file. x.md
    /// picked and the Delete key pressed, the trash held at its delete worker; then x.md gone from
    /// disk and the rescan's update published, so R-9's landing puts the keys on y.md while the
    /// trash still runs and Slate has not yet taken x.md's key; then the trash let finish. The
    /// Delete key on y.md does nothing: only x.md was staged, and y.md and z.md stay on disk.
    /// Main does the same. The change before this fix held the key back only when Slate's delete
    /// had reached its records before the landing.</summary>
    [Fact]
    public void ALandingBeforeTheTrashsOwnRecordsStillHoldsTheDeleteKey() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        int[] workers = [0];
        using var deleteGate = new ManualResetEventSlim(initialState: false);
        pane.Sidebar.TrashWorkerStartingForTesting = token =>
        {
            int worker = Interlocked.Increment(ref workers[0]);
            if (worker == 2)
            {
                _ = deleteGate.Wait(Parks.Bound);
            }
            else if (worker > 3)
            {
                throw new OperationCanceledException();
            }
        };
        try
        {
            _ = pane.PickTreeRow("x.md");
            pane.Send(Key.Delete, ModifierKeys.None);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Volatile.Read(ref workers[0]) >= 2, TimeSpan.FromSeconds(30)),
                "premise: the trash never reached its delete worker");

            File.Delete(Path.Combine(host.Root, "x.md"));
            PublishARescan(host, pane);
            TreeViewItem y = AssertTheKeysAreOnTheTreeRow("y.md");
            deleteGate.Set();
            pane.SettleTheTrash();
            pane.SettleThePublication();
            int said = pane.Said.Count;

            pane.Send(Key.Delete, ModifierKeys.None);
            pane.SettleTheTrash();

            Assert.Equal(new[] { "x.md" }, pane.Staged);
            pane.AssertOnDisk("y.md", "z.md");
            Assert.Same(y, Keyboard.FocusedElement);
            Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable);
        }
        finally
        {
            deleteGate.Set();
        }
    });

    /// <summary>An arrival on the trashed row before the landing. x.md picked and trashed by the
    /// Delete key with the tree's work held, so the update waits and x.md's row is still listed;
    /// the keys taken off every element and given back to x.md's row, as the window's return
    /// gives them back; then the update let land, and R-9's landing puts the keys on y.md. The
    /// Delete key there does nothing: only x.md was staged. Main does the same. The change before
    /// this fix read the arrival as the end of Slate's delete and held nothing.</summary>
    [Fact]
    public void AnArrivalOnTheTrashedRowBeforeTheLandingStillHoldsTheDeleteKey() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.TrashWorkerStartingForTesting = null;
        TreeViewItem x = pane.PickTreeRow("x.md");
        pane.HoldTreeWork();
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        Assert.False(File.Exists(Path.Combine(host.Root, "x.md")), "premise: the trash left x.md on disk");
        Assert.Contains(pane.Sidebar.RootNodes, node => node.Path == "x.md");

        Keyboard.ClearFocus();
        host.Settle();
        Assert.Same(x, Keyboard.Focus(x));
        host.Settle();
        pane.ReleaseTreeWork();
        pane.SettleThePublication();
        TreeViewItem y = AssertTheKeysAreOnTheTreeRow("y.md");

        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();

        Assert.Equal(new[] { "x.md" }, pane.Staged);
        pane.AssertOnDisk("y.md", "z.md");
        Assert.Same(y, Keyboard.FocusedElement);
    });

    /// <summary>An update that rebuilds the landed row keeps the Delete key held. x.md picked and
    /// trashed by the Delete key, the keys landed on y.md; then Group by date turned on, which
    /// rebuilds every row, and R-9's landing puts the keys on y.md's rebuilt row. The Delete key
    /// there does nothing: only x.md was staged. Main does the same. The change before this fix
    /// ended the hold on any arrival, the update's own among them.</summary>
    [Fact]
    public void ARebuildOfTheLandedRowKeepsTheDeleteKeyHeld() => RunSta(() =>
    {
        using var host = new ShownShell(("x.md", "# X\n"), ("y.md", "# Y\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.TrashWorkerStartingForTesting = null;
        _ = pane.PickTreeRow("x.md");
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();
        TreeViewItem y = AssertTheKeysAreOnTheTreeRow("y.md");

        pane.Sidebar.GroupByDate = true;
        pane.SettleThePublication();
        TreeViewItem rebuilt = AssertTheKeysAreOnTheTreeRow("y.md");
        Assert.NotSame(y, rebuilt);
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();

        Assert.Equal(new[] { "x.md" }, pane.Staged);
        pane.AssertOnDisk("y.md", "z.md");
    });

    /// <summary>A delete outside Slate takes the filter result the keys are on while a dual pane
    /// file is the chosen row. The dual pane on and docs picked, the keys on the pane's docs/x.md
    /// and the Menu key there, which chooses it; then the filter alpha, and the keys on its first
    /// result, unselected. That result's file deleted on disk by another program and the
    /// rescan's update published: the filter runs again, and the results list lands the keys on
    /// the result in its place, unselected. The Delete key there chooses nothing, stages nothing
    /// and says nothing: the name box still names x.md. The Delete button then stages docs/x.md,
    /// and the two other results stay on disk. Main's Delete key trashes nothing in the results
    /// either.</summary>
    [Fact]
    public void ADeleteOnTheResultAnOutsideDeleteLandsOnLeavesTheChosenDualPaneFile() => RunSta(() =>
    {
        using var host = ResultsVault();
        using var pane = new KeysPane(host, deviceStateOutsideTheVault: true);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        ListBoxItem landed = LandOnAResultAfterAnOutsideDelete(host, pane);
        string[] results = [.. pane.Sidebar.FilterResults.Select(row => row.Path)];
        int said = pane.Said.Count;

        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();

        Assert.Empty(pane.Staged);
        Assert.Equal("x.md", pane.Sidebar.MutationName);
        Assert.Same(landed, Keyboard.FocusedElement);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable);

        pane.TakeTheKeys(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "docs/x.md" }, pane.Staged);
        pane.AssertOnDisk(results);
        pane.AssertOnDisk("docs/a.md");
    });

    /// <summary>The reader's arrow after that landing lets the Delete key choose. The same
    /// landing on a result after a delete outside Slate, with docs/x.md chosen in the dual pane;
    /// then Down, which picks the other result. The Delete key there chooses it and stages
    /// nothing; the name box names it, and the Delete button stages it. docs/x.md and docs/a.md
    /// stay on disk.</summary>
    [Fact]
    public void AnArrowToAnotherResultAfterAnOutsideDeleteLetsDeleteChooseIt() => RunSta(() =>
    {
        using var host = ResultsVault();
        using var pane = new KeysPane(host, deviceStateOutsideTheVault: true);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        ListBoxItem landed = LandOnAResultAfterAnOutsideDelete(host, pane);

        pane.Send(Key.Down, ModifierKeys.None);
        ListBoxItem picked = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.NotSame(landed, picked);
        FileTreeNodeViewModel row = Assert.IsAssignableFrom<FileTreeNodeViewModel>(picked.DataContext);
        Assert.Contains(row, pane.Sidebar.FilterResults);
        Assert.Equal(row.Path, pane.Sidebar.SelectedNode?.Path);
        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();

        Assert.Empty(pane.Staged);
        Assert.Equal(row.Name, pane.Sidebar.MutationName);
        pane.TakeTheKeys(delete);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { row.Path }, pane.Staged);
        pane.AssertOnDisk("docs/x.md", "docs/a.md");
    });

    /// <summary>The vault rescanned and its tree update published, as the lifecycle does after
    /// an outside change.</summary>
    private static void PublishARescan(ShownShell host, KeysPane pane)
    {
        using (var scan = new CancelToken())
        {
            _ = host.Session.Rescan(scan);
        }

        Task<ulong> refresh = pane.Sidebar.RefreshForRescanAsync(reportCount: false, CancellationToken.None);
        Assert.True(PumpedDispatcher.PumpUntil(() => refresh.IsCompleted, TimeSpan.FromSeconds(30)), "the rescan's tree update never published");
        host.Settle();
    }

    /// <summary>Settings opened over the keys, as its command opens it, and holding
    /// them.</summary>
    private static void OpenSettings(ShownShell host)
    {
        host.Lifecycle.OpenSettingsCommand.Execute(null);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Shell.OpenModalSurface == ModalSurface.Settings, TimeSpan.FromSeconds(30)),
            "premise: Settings never opened");
        host.Settle();
        Assert.True(host.Shell.SettingsOverlay.IsKeyboardFocusWithin, $"premise: Settings took no keys; they are on {Keyboard.FocusedElement}");
    }

    /// <summary>The file at <paramref name="path"/> is gone from disk and from the tree while
    /// <paramref name="surface"/> is open and its <paramref name="overlay"/> still holds the
    /// keys: the update landed under it.</summary>
    private static void AssertTheRemovalLandedUnder(ShownShell host, KeysPane pane, UIElement overlay, ModalSurface surface, string path)
    {
        Assert.False(File.Exists(Path.Combine(host.Root, path)), $"premise: {path} is still on disk");
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == path);
        Assert.Equal<ModalSurface?>(surface, host.Shell.OpenModalSurface);
        Assert.True(overlay.IsKeyboardFocusWithin, $"premise: the update took the keys out of the {surface} to {Keyboard.FocusedElement}");
    }

    /// <summary>The keys on the tree's row of <paramref name="landed"/>, which is not the
    /// selection; then the Delete key. Only <paramref name="staged"/> was staged, every file in
    /// <paramref name="kept"/> stays on disk, the keys stay on the row, and the palette's
    /// sentence for an unavailable command is not said.</summary>
    private static void AssertADeleteDoesNothingOnTheLandedRow(KeysPane pane, string landed, string[] staged, string[] kept)
    {
        TreeViewItem row = AssertTheKeysAreOnTheTreeRow(landed);
        Assert.NotEqual(landed, pane.Sidebar.SelectedNode?.Path);
        int said = pane.Said.Count;

        pane.Send(Key.Delete, ModifierKeys.None);
        pane.SettleTheTrash();
        pane.SettleThePublication();

        Assert.Equal(staged, pane.Staged);
        pane.AssertOnDisk(kept);
        Assert.Same(row, Keyboard.FocusedElement);
        Assert.DoesNotContain(pane.Said.Skip(said), e => e is A11yEvent.PaletteCommandUnavailable);
    }

    /// <summary>A row chosen without being selected
    /// stays chosen when the keys go to the right pane or the status bar
    /// (<paramref name="region"/>). b.md picked, then the keys on a.md unselected and the Menu
    /// key there, which chooses a.md; then the keys to the region and the palette's Move to
    /// Trash. a.md is staged and b.md is not, and the name box still names a.md. Main stages
    /// b.md, its selection; the change before this fix ended the choice in those regions and
    /// staged b.md. The editor gives the choice back to the selection
    /// (<see cref="TheEditorGivesAChoiceMadeInPassingBackToTheSelection"/>).</summary>
    [Theory]
    [InlineData("right-pane")]
    [InlineData("status-bar")]
    public void AChoiceThatIsNotTheSelectionStaysChosenOutsideTheFilesPane(string region) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        pane.Choose(pane.KeysOnTreeRowUnselected("a.md"));
        Assert.Equal("a.md", pane.Sidebar.MutationName);

        LandOutsideTheFilesPane(host, region);
        Assert.Equal("a.md", pane.Sidebar.MutationName);
        pane.RunFromThePalette(ChordTable.Ids.DeleteEntry);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "a.md" }, pane.Staged);
        pane.AssertOnDisk("a.md", "b.md");
    });

    /// <summary>A choice made before a rename's late
    /// seat beats it. a.md picked, aa.md typed in the name box, and Rename by its button with the
    /// tree's work held, so the rename is on disk and its update waits. Then, before the update
    /// lands, nothing (<paramref name="route"/> "none"); m.md chosen by a press of the right
    /// button on it, which moves neither the keys nor the selection there ("right-click"); or
    /// that press, then a filter typed in its field and cleared ("right-click, filter"). Then the
    /// keys on the
    /// Delete button and the update let land. With nothing chosen, the choice the rename carried
    /// to aa.md stays there, and the Delete button stages aa.md. With m.md chosen, the seat of
    /// aa.md chooses nothing: the name box names m.md, and the Delete button stages m.md. Main
    /// stages aa.md, its selection, in all three; the change before this fix let the seat choose
    /// aa.md over m.md.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("right-click")]
    [InlineData("right-click, filter")]
    public void AChoiceBeforeARenamesSeatBeatsIt(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("m.md", "# M\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        _ = pane.PickTreeRow("a.md");
        pane.Sidebar.MutationName = "aa.md";
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(rename);
        pane.HoldTreeWork();

        Invoke(rename);
        host.Settle();
        Assert.True(File.Exists(Path.Combine(host.Root, "aa.md")), "premise: the rename did not land on aa.md");
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == "aa.md");
        string chosen = ChooseBeforeTheSeat(host, pane, route, seated: "aa.md");
        pane.TakeTheKeys(delete);
        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.Equal("aa.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal(chosen, pane.Sidebar.MutationName);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { chosen }, pane.Staged);
        pane.AssertOnDisk("aa.md", "m.md", "z.md");
    });

    /// <summary>The second high for a create: a choice made before a New note's late seat beats
    /// it. a.md picked, then New note by its button with the tree's work held, so the note is
    /// written and its update waits; then nothing (<paramref name="route"/> "none") or m.md
    /// chosen by a press of the right button on it ("right-click"); then the keys on the Delete
    /// button and the update let land, which seats the new note and arms the name box for it.
    /// With nothing chosen, the new note's seat chooses it, and the Delete button stages it. With
    /// m.md chosen, the seat chooses nothing, and the Delete button stages m.md. Main stages the
    /// new note, its selection, in both; the change before this fix let the seat choose the new
    /// note over m.md.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("right-click")]
    public void AChoiceBeforeANewNotesSeatBeatsIt(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("m.md", "# M\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        _ = pane.PickTreeRow("a.md");
        Button newNote = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CreateNoteCommand);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(newNote);
        pane.HoldTreeWork();

        Invoke(newNote);
        host.Settle();
        Assert.True(File.Exists(Path.Combine(host.Root, "Untitled.md")), "premise: New note did not write Untitled.md");
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == "Untitled.md");
        string chosen = ChooseBeforeTheSeat(host, pane, route, seated: "Untitled.md");
        pane.TakeTheKeys(delete);
        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.Equal("Untitled.md", pane.Sidebar.SelectedNode?.Path);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { chosen }, pane.Staged);
        pane.AssertOnDisk("a.md", "m.md", "z.md", "Untitled.md");
    });

    /// <summary>The second high for an undo: a choice made before an undo's late seat beats it.
    /// a.md picked and renamed to aa.md by the Rename button, its update let land; then Undo with
    /// the tree's work held, so a.md is back on disk and the update waits; then nothing
    /// (<paramref name="route"/> "none") or m.md chosen by the Menu key with the keys put on it
    /// ("menu-key"); then the keys on the Delete button and the update let land. With nothing
    /// chosen, the undo's seat chooses a.md, and the Delete button stages it. With m.md chosen,
    /// the seat chooses nothing: the name box names m.md, and the Delete button stages m.md. Main
    /// stages a.md, its selection, in both; the change before this fix let the seat choose a.md
    /// over m.md.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("menu-key")]
    public void AChoiceBeforeAnUndosSeatBeatsIt(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("m.md", "# M\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        _ = pane.PickTreeRow("a.md");
        pane.Sidebar.MutationName = "aa.md";
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(rename);
        Invoke(rename);
        pane.SettleThePublication();
        Assert.True(File.Exists(Path.Combine(host.Root, "aa.md")), "premise: the rename did not land on aa.md");
        pane.HoldTreeWork();

        pane.Sidebar.UndoStructural();
        host.Settle();
        Assert.True(File.Exists(Path.Combine(host.Root, "a.md")), "premise: the undo did not bring a.md back");
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == "a.md");
        string chosen = ChooseBeforeTheSeat(host, pane, route, seated: "a.md");
        pane.TakeTheKeys(delete);
        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.Equal("a.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal(chosen, pane.Sidebar.MutationName);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { chosen }, pane.Staged);
        pane.AssertOnDisk("a.md", "m.md", "z.md");
    });

    /// <summary>The keys landed in the editor, the right pane's rail or the status bar
    /// (<paramref name="region"/> "editor", "right-pane" or "status-bar"), as the region keys
    /// land them, and asserted there.</summary>
    private static void LandOutsideTheFilesPane(ShownShell host, string region)
    {
        (bool landed, string holder) = region switch
        {
            "editor" => (host.Land(ShellRegionKind.Editor) || host.Land(ShellRegionKind.EmptyEditor), "ContentPaneBorder"),
            "right-pane" => (host.Land(ShellRegionKind.RightPaneRail), "RightPaneBorder"),
            _ => (host.Land(ShellRegionKind.StatusBar), "ShellStatusBar"),
        };
        Assert.True(landed, $"premise: the {region} took no keys");
        host.Settle();
        Assert.True(((UIElement)host.Shell.FindName(holder)).IsKeyboardFocusWithin, $"premise: the keys are not in the {region}");
    }

    /// <summary>While a held update waits: nothing (<paramref name="route"/> "none"); m.md chosen
    /// by a press of the right button on its tree row ("right-click"), then the keys in the
    /// filter field and a filter typed there and cleared ("right-click, filter"); or m.md chosen
    /// by the Menu key with the keys put on it
    /// ("menu-key"). The file the File actions should take once the update lands: m.md once it
    /// is chosen, else <paramref name="seated"/>.</summary>
    private static string ChooseBeforeTheSeat(ShownShell host, KeysPane pane, string route, string seated)
    {
        if (route == "none")
        {
            return seated;
        }

        if (route == "menu-key")
        {
            pane.Choose(pane.KeysOnTreeRowUnselected("m.md"));
        }
        else
        {
            ClickAsTheMouseDoes(pane.TreeRow("m.md"), MouseButton.Right);
            host.Settle();
        }

        Assert.Equal("m.md", pane.Sidebar.MutationName);
        if (route == "right-click, filter")
        {
            pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarFilterTextBox"));
            pane.Filter("z", shown: ["z.md"]);
            pane.Sidebar.FilterText = string.Empty;
            host.Settle();
            Assert.Equal("m.md", pane.Sidebar.MutationName);
        }

        return "m.md";
    }

    /// <summary>The editor: a row chosen in passing gives way
    /// to the selection when the keys go into the editor, as on main, since someone who goes on
    /// to edit a note has left the file they checked or chose in passing. b.md picked, then the
    /// keys on a.md unselected and a.md chosen by Space, which also checks it
    /// (<paramref name="route"/> "space"), by the palette opened there by its chord and dismissed
    /// ("palette"), or by the Menu key ("menu-key"); then the keys in the editor and the palette's
    /// Move to Trash. The name box names b.md, b.md is staged, and a.md is not. Main does the
    /// same; the change before this fix kept the choice there and staged a.md.</summary>
    [Theory]
    [InlineData("space")]
    [InlineData("palette")]
    [InlineData("menu-key")]
    public void TheEditorGivesAChoiceMadeInPassingBackToTheSelection(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Select("b.md");
        TreeViewItem a = pane.KeysOnTreeRowUnselected("a.md");
        if (route == "space")
        {
            pane.Send(Key.Space, ModifierKeys.None);
        }
        else if (route == "palette")
        {
            pane.Send(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
            Assert.True(((UIElement)host.Shell.FindName("CommandPaletteOverlay")).IsKeyboardFocusWithin, "premise: the palette's chord opened no palette");
            host.Lifecycle.Palette.Dismiss();
            host.Settle();
        }
        else
        {
            pane.Choose(a);
        }

        LandOutsideTheFilesPane(host, "editor");
        Assert.Equal("b.md", pane.Sidebar.MutationName);
        pane.RunFromThePalette(ChordTable.Ids.DeleteEntry);
        pane.SettleTheTrash();

        Assert.Equal(new[] { "b.md" }, pane.Staged);
        pane.AssertOnDisk("a.md", "b.md");
    });

    /// <summary>The second high for a move: a choice made before a move's late seat beats it. x
    /// open, a.md picked, then Move to by its button and its sheet's x row with the tree's work
    /// held, so a.md moves into x and the update waits; then nothing (<paramref name="route"/>
    /// "none") or m.md chosen by a press of the right button on it ("right-click"); then the keys
    /// on the Delete button and the update let land. With nothing chosen, the seat of x/a.md
    /// chooses it, and the Delete button stages it. With m.md chosen, the seat chooses nothing:
    /// the name box names m.md, and the Delete button stages m.md. Main stages x/a.md, its
    /// selection, in both.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("right-click")]
    public void AChoiceBeforeAMovesSeatBeatsIt(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("m.md", "# M\n"), ("z.md", "# Z\n"), ("x/keep.md", "# Keep\n"));
        using var pane = new KeysPane(host);
        pane.Expand("x");
        _ = pane.PickTreeRow("a.md");
        Button moveTo = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.MoveToCommand);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(moveTo);
        Invoke(moveTo);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.MoveToSheet is not null, TimeSpan.FromSeconds(30)),
            "Move To never opened its sheet");
        MoveToPickerViewModel sheet = Assert.IsType<MoveToPickerViewModel>(pane.Sidebar.MoveToSheet);
        Assert.True(PumpedDispatcher.PumpUntil(() => sheet.IsReady, TimeSpan.FromSeconds(30)), "premise: the sheet did not load its folders");
        pane.HoldTreeWork();

        sheet.ActivateCommand.Execute(sheet.Rows.Single(row => row.Destination == "x"));
        Assert.True(
            PumpedDispatcher.PumpUntil(() => File.Exists(Path.Combine(host.Root, "x", "a.md")), TimeSpan.FromSeconds(30)),
            "premise: Move To did not move a.md into x");
        host.Settle();
        Assert.DoesNotContain(KeysPane.Flatten(pane.Sidebar.RootNodes), node => node.Path == "x/a.md");
        string chosen = ChooseBeforeTheSeat(host, pane, route, seated: "x/a.md");
        pane.TakeTheKeys(delete);
        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.Equal("x/a.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal(chosen[(chosen.LastIndexOf('/') + 1)..], pane.Sidebar.MutationName);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { chosen }, pane.Staged);
        pane.AssertOnDisk("x/a.md", "x/keep.md", "m.md", "z.md");
    });

    /// <summary>The second high for a redo: a choice made before a redo's late seat beats it.
    /// a.md picked and renamed to aa.md by the Rename button, then Undo, each update let land;
    /// then Redo with the tree's work held, so aa.md is back on disk and the update waits; then
    /// nothing (<paramref name="route"/> "none") or m.md chosen by the Menu key with the keys put
    /// on it ("menu-key"); then the keys on the Delete button and the update let land. With
    /// nothing chosen, the redo's seat chooses aa.md, and the Delete button stages it. With m.md
    /// chosen, the seat chooses nothing: the name box names m.md, and the Delete button stages
    /// m.md. Main stages aa.md, its selection, in both.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("menu-key")]
    public void AChoiceBeforeARedosSeatBeatsIt(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("m.md", "# M\n"), ("z.md", "# Z\n"));
        using var pane = new KeysPane(host);
        _ = pane.PickTreeRow("a.md");
        pane.Sidebar.MutationName = "aa.md";
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(rename);
        Invoke(rename);
        pane.SettleThePublication();
        Assert.True(File.Exists(Path.Combine(host.Root, "aa.md")), "premise: the rename did not land on aa.md");
        pane.Sidebar.UndoStructural();
        pane.SettleThePublication();
        Assert.True(File.Exists(Path.Combine(host.Root, "a.md")), "premise: the undo did not bring a.md back");
        pane.HoldTreeWork();

        pane.Sidebar.RedoStructural();
        host.Settle();
        Assert.True(File.Exists(Path.Combine(host.Root, "aa.md")), "premise: the redo did not bring aa.md back");
        Assert.DoesNotContain(pane.Sidebar.RootNodes, node => node.Path == "aa.md");
        string chosen = ChooseBeforeTheSeat(host, pane, route, seated: "aa.md");
        pane.TakeTheKeys(delete);
        pane.ReleaseTreeWork();
        pane.SettleThePublication();

        Assert.Equal("aa.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal(chosen, pane.Sidebar.MutationName);
        Invoke(delete);
        pane.SettleTheTrash();

        Assert.Equal(new[] { chosen }, pane.Staged);
        pane.AssertOnDisk("aa.md", "m.md", "z.md");
    });

    /// <summary>A dual pane row whose file Slate renamed (<paramref name="route"/> "rename") or
    /// trashed ("trash") leaves the pane at the change's publication, with no other pick of the
    /// folder. f open and picked with the dual pane on, the keys on f/y.md and the Menu key there;
    /// then Rename by its button to z.md, or the palette's Move to Trash, let finish. The pane
    /// lists f/x.md and f/z.md, or f/x.md alone, and its row f/z.md, or f/x.md after the trash,
    /// takes Copy path. Before the pane relisted at each publication, the f/y.md row stayed at
    /// its old path and took no action until another folder was picked and then f.</summary>
    [Theory]
    [InlineData("rename")]
    [InlineData("trash")]
    public void ARowSlateRenamedOrTrashedLeavesTheDualPaneAtThePublication(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"), ("g/w.md", "# W\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.TrashWorkerStartingForTesting = null;
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Expand("f");
        pane.Select("f");
        pane.Choose(pane.KeysOnListRow(pane.DualPane, "f/y.md"));
        string kept = "f/x.md";
        if (route == "rename")
        {
            pane.Sidebar.MutationName = "z.md";
            Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
            pane.TakeTheKeys(rename);
            Invoke(rename);
            pane.SettleThePublication();
            Assert.True(File.Exists(Path.Combine(host.Root, "f", "z.md")), "premise: the rename did not land on f/z.md");
            kept = "f/z.md";
        }
        else
        {
            pane.RunFromThePalettesChord(ChordTable.Ids.DeleteEntry);
            pane.SettleTheTrash();
            pane.SettleThePublication();
            Assert.False(File.Exists(Path.Combine(host.Root, "f", "y.md")), "premise: the trash left f/y.md on disk");
        }

        Assert.DoesNotContain(pane.Sidebar.DualPaneFiles, row => row.Path == "f/y.md");
        Assert.Equal(
            route == "rename" ? new[] { "f/x.md", "f/z.md" } : new[] { "f/x.md" },
            pane.Sidebar.DualPaneFiles.Select(row => row.Path).Order(StringComparer.Ordinal));
        pane.TakeTheKeys(ShownListRow(pane.DualPane, kept));
        pane.RunCommand(pane.Sidebar.CopyPathCommand);
        Assert.Equal(new[] { kept }, pane.Copied);
    });

    /// <summary>#2223: with the dual pane on and f picked, folder g, holding v.md and w.md, goes
    /// to the trash: picked first and trashed from the palette opened by its chord
    /// (<paramref name="route"/> "picked"), or with the keys on its tree row, unselected, by the
    /// palette ("keys-palette"), by the File actions' Delete button pressed by UI Automation's
    /// Invoke, which leaves the keys on g ("keys-button"), or by the Delete key ("keys-key"),
    /// confirmed each time. Either way the action makes g the selection and lists its files
    /// first. The trash's publication relists g, which holds nothing now, so no row of g's files
    /// stays in the pane. Before the pane relisted at each publication, it kept listing g/v.md and
    /// g/w.md, files that are gone.</summary>
    [Theory]
    [InlineData("picked")]
    [InlineData("keys-palette")]
    [InlineData("keys-button")]
    [InlineData("keys-key")]
    public void AFolderMovedToTheTrashTakesItsFilesOutOfTheDualPane(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("g/v.md", "# V\n"), ("g/w.md", "# W\n"), ("b.md", "# B\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.TrashWorkerStartingForTesting = null;
        pane.Confirm = _ => true;
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Select("f");
        Assert.Equal(new[] { "f/x.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path));
        switch (route)
        {
            case "picked":
                pane.Select("g");
                pane.TakeTheKeys(pane.TreeRow("g"));
                pane.RunFromThePalettesChord(ChordTable.Ids.DeleteEntry);
                break;
            case "keys-palette":
                _ = pane.KeysOnTreeRowUnselected("g");
                pane.RunFromThePalettesChord(ChordTable.Ids.DeleteEntry);
                break;
            case "keys-button":
                _ = pane.KeysOnTreeRowUnselected("g");
                Invoke(pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand));
                break;
            default:
                _ = pane.KeysOnTreeRowUnselected("g");
                pane.Send(Key.Delete, ModifierKeys.None);
                break;
        }

        pane.SettleTheTrash();
        pane.SettleThePublication();

        Assert.False(Directory.Exists(Path.Combine(host.Root, "g")), "premise: the trash left g on disk");
        Assert.Equal(new[] { "g" }, pane.Staged);
        Assert.DoesNotContain(pane.Sidebar.DualPaneFiles, row => row.Path.StartsWith("g/", StringComparison.Ordinal));
    });

    /// <summary>A row Slate's own rename left at its old path, chosen,
    /// leaves the actions off; it never sends them to the file chosen before it. f open and picked
    /// with the dual pane on, f/y.md renamed to z.md from the pane while the tree's work is held,
    /// so the pane still lists f/y.md until the rename's publication; then f/x.md picked by a
    /// click, and the stale f/y.md chosen by Down, which selects it (<paramref name="route"/>
    /// "arrow"), or by the palette opened on it with the keys moved there without selecting
    /// ("palette"). The palette's Move to Trash is off with its sentence, and run anyway it stages
    /// nothing; the Delete button is off too, and Delete run anyway stages nothing. f/x.md and
    /// f/z.md stay on disk, and the publication takes the f/y.md row out of the pane. Main
    /// trashes the selection.</summary>
    [Theory]
    [InlineData("arrow")]
    [InlineData("palette")]
    public void AGoneDualPaneRowChosenLeavesTheActionsOff(string route) => RunSta(() =>
    {
        using var host = new ShownShell(("f/x.md", "# X\n"), ("f/y.md", "# Y\n"));
        using var pane = new KeysPane(host);
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        pane.Expand("f");
        pane.Select("f");
        pane.Choose(pane.KeysOnListRow(pane.DualPane, "f/y.md"));
        pane.Sidebar.MutationName = "z.md";
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(rename);
        pane.HoldTreeWork();
        Invoke(rename);
        host.Settle();
        Assert.True(File.Exists(Path.Combine(host.Root, "f", "z.md")), "premise: the rename did not land on f/z.md");
        Assert.Contains(pane.Sidebar.DualPaneFiles, row => row.Path == "f/y.md");
        ClickAsTheMouseDoes(ShownListRow(pane.DualPane, "f/x.md"));
        host.Settle();
        Assert.Equal("f/x.md", pane.Sidebar.SelectedNode?.Path);

        if (route == "arrow")
        {
            pane.Send(Key.Down, ModifierKeys.None);
            Assert.Equal("f/y.md", pane.Sidebar.SelectedNode?.Path);
        }
        else
        {
            pane.TakeTheKeys(ShownListRow(pane.DualPane, "f/y.md"));
            Assert.Equal("f/x.md", pane.Sidebar.SelectedNode?.Path);
        }

        pane.Send(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.True(((UIElement)host.Shell.FindName("CommandPaletteOverlay")).IsKeyboardFocusWithin, "premise: the palette's chord opened no palette");
        Assert.Equal(SlateCommandRegistrar.UnavailableReason, SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.DeleteEntry));
        (SlateCommandRegistrar.Resolve(host.Lifecycle, ChordTable.Ids.DeleteEntry) ?? throw new InvalidOperationException("no Move to Trash")).Execute(null);
        host.Lifecycle.Palette.Dismiss();
        pane.SettleTheTrash();
        Assert.Empty(pane.Staged);

        // Then toward the Delete button from that row: the keys back on it (the palette's close
        // lands them on the list's selected row), then off the rows; a button that is off takes no
        // keys, so they go to the name box.
        pane.TakeTheKeys(ShownListRow(pane.DualPane, "f/y.md"));
        pane.TakeTheKeys((UIElement)host.Shell.FindName("SidebarMutationNameTextBox"));
        Assert.False(delete.IsEnabled, "the Delete button is on after a gone row was chosen");
        pane.Sidebar.DeleteCommand.Execute(null);
        pane.SettleTheTrash();
        Assert.Empty(pane.Staged);
        pane.AssertOnDisk("f/x.md", "f/z.md");

        pane.ReleaseTreeWork();
        pane.SettleThePublication();
        Assert.DoesNotContain(pane.Sidebar.DualPaneFiles, row => row.Path == "f/y.md");
    });

    /// <summary>The vault the results facts filter: docs holds a.md and x.md, and three files
    /// beside it match alpha.</summary>
    private static ShownShell ResultsVault() =>
        new ShownShell(("docs/a.md", "# A\n"), ("docs/x.md", "# X\n"), ("alphaone.md", "# One\n"), ("alphatwo.md", "# Two\n"), ("alphathree.md", "# Three\n"));

    /// <summary>The dual pane on and docs picked, so the pane lists docs/a.md and docs/x.md;
    /// the keys on the pane's docs/x.md and the Menu key there, which chooses it; then the filter
    /// alpha, and the keys on its first result, unselected. That result's file deleted on disk by
    /// another program, the rescan's update published, and the filter's run after it published
    /// without the file. The keys are on another result, unselected, where the results list
    /// landed them, and the name box names x.md. That result's row.</summary>
    private static ListBoxItem LandOnAResultAfterAnOutsideDelete(ShownShell host, KeysPane pane)
    {
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        _ = pane.PickTreeRow("docs");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.DualPaneFiles.Count == 2, TimeSpan.FromSeconds(30)),
            "premise: the dual pane never listed docs");
        host.Settle();
        pane.Choose(pane.KeysOnListRow(pane.DualPane, "docs/x.md"));
        Assert.Equal("x.md", pane.Sidebar.MutationName);
        pane.Filter("alpha", shown: ["alphaone.md", "alphathree.md", "alphatwo.md"]);
        string gone = Assert.IsAssignableFrom<FileTreeNodeViewModel>(pane.FilterResultsList.Items[0]).Path;
        Assert.False(pane.KeysOnListRow(pane.FilterResultsList, gone).IsSelected, $"premise: {gone}'s result took the selection with the keys");

        File.Delete(Path.Combine(host.Root, gone));
        PublishARescan(host, pane);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.FilterResults.All(row => row.Path != gone), TimeSpan.FromSeconds(30)),
            $"premise: the filter's run after the update still lists {gone}");
        host.Settle();

        ListBoxItem landed = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Same(pane.FilterResultsList, ItemsControl.ItemsControlFromItemContainer(landed));
        Assert.NotEqual(gone, Assert.IsAssignableFrom<FileTreeNodeViewModel>(landed.DataContext).Path);
        Assert.False(landed.IsSelected, "premise: the results list's landing selected the result");
        Assert.Equal("x.md", pane.Sidebar.MutationName);
        return landed;
    }

    /// <summary>The keys are on the tree's row of <paramref name="path"/>, a top-level row;
    /// that row.</summary>
    private static TreeViewItem AssertTheKeysAreOnTheTreeRow(string path)
    {
        var row = Assert.IsAssignableFrom<TreeViewItem>(Keyboard.FocusedElement);
        Assert.Equal(path, Assert.IsAssignableFrom<FileTreeNodeViewModel>(row.DataContext).Path);
        return row;
    }

    /// <summary>The shown row of <paramref name="list"/> for <paramref name="path"/>, with
    /// nothing done to the keys or the selection.</summary>
    private static ListBoxItem ShownListRow(ListBox list, string path)
    {
        object item = list.Items.Cast<FileTreeNodeViewModel>().Single(row => row.Path == path);
        list.ScrollIntoView(item);
        _ = PumpedDispatcher.PumpUntil(() => list.ItemContainerGenerator.ContainerFromItem(item) is not null, TimeSpan.FromSeconds(5));
        return (ListBoxItem)(list.ItemContainerGenerator.ContainerFromItem(item)
            ?? throw new InvalidOperationException($"{path} has no shown row"));
    }

    /// <summary>The vault the walk facts pick x.md in: docs holds a.md and x.md, and g.md and
    /// h.md sit beside it.</summary>
    private static ShownShell PickedVault() =>
        new ShownShell(("docs/a.md", "# A\n"), ("docs/x.md", "# X\n"), ("g.md", "# G\n"), ("h.md", "# H\n"));

    /// <summary>The dual pane on and docs picked in the tree, so the pane lists its files; then
    /// <paramref name="treeRow"/> picked in the tree when it is not docs, so the tree's own
    /// selection is that row (a file's pick lists nothing); then the keys on the pane's a.md
    /// and Down, which moves them to x.md and selects it. x.md is the selection and the row the
    /// actions take, the name box names it, and the tree's row stays selected in the tree
    /// (WB-6's two selections).</summary>
    private static void PickXInTheDualPane(ShownShell host, KeysPane pane, string treeRow)
    {
        pane.Sidebar.IsDualPaneEnabled = true;
        host.Settle();
        _ = pane.PickTreeRow("docs");
        if (treeRow != "docs")
        {
            _ = pane.PickTreeRow(treeRow);
        }

        Assert.True(
            PumpedDispatcher.PumpUntil(() => pane.Sidebar.DualPaneFiles.Count == 2, TimeSpan.FromSeconds(30)),
            "premise: the dual pane never listed docs");
        host.Settle();
        Assert.Equal(new[] { "docs/a.md", "docs/x.md" }, pane.Sidebar.DualPaneFiles.Select(row => row.Path).Order(StringComparer.Ordinal));
        ListBoxItem first = pane.KeysOnListRow(pane.DualPane, "docs/a.md");
        CommandPaletteTests.ThreadModifiers.Hold(
            ModifierKeys.None,
            () => Assert.True(Press(first, Key.Down), "Down on the dual pane's first row went unhandled"));
        host.Settle();
        ListBoxItem keys = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
        Assert.Equal("docs/x.md", Assert.IsAssignableFrom<FileTreeNodeViewModel>(keys.DataContext).Path);
        Assert.True(keys.IsSelected, "premise: Down did not select x.md");
        Assert.Equal("docs/x.md", pane.Sidebar.SelectedNode?.Path);
        Assert.Equal("x.md", pane.Sidebar.MutationName);
        Assert.True(pane.TreeRow(treeRow).IsSelected, $"premise: the tree's own row {treeRow} lost its selection");
    }

    /// <summary>New note with the keys where the fact put them, its publication settled, the
    /// name box armed for the new note, and <paramref name="name"/> typed in it. The new note's
    /// path.</summary>
    private static string NewNoteNamed(ShownShell host, KeysPane pane, string name)
    {
        pane.RunCommand(pane.Sidebar.CreateNoteCommand);
        pane.SettleThePublication();
        var nameBox = (TextBox)host.Shell.FindName("SidebarMutationNameTextBox");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => nameBox.IsKeyboardFocusWithin, TimeSpan.FromSeconds(30)),
            $"premise: the create did not arm the name box (the keys are on {Keyboard.FocusedElement})");
        Assert.Equal("Untitled.md", nameBox.Text);
        string created = Assert.IsType<FileTreeNodeViewModel>(pane.Sidebar.SelectedNode).Path;
        Assert.True(File.Exists(Path.Combine(host.Root, created)), $"premise: the create did not write {created}");
        nameBox.Text = name;
        return created;
    }

    /// <summary>Rename by its File actions button, the keys Tabbed to it, or from the palette;
    /// then its publication settled.</summary>
    private static void RenameByItsButtonOrThePalette(KeysPane pane, bool fromThePalette)
    {
        if (fromThePalette)
        {
            pane.RunFromThePalette(ChordTable.Ids.RenameEntry);
        }
        else
        {
            Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
            pane.TakeTheKeys(rename);
            Invoke(rename);
        }

        pane.SettleThePublication();
    }

    /// <summary>The new note at <paramref name="created"/> took the name notes.md, every file
    /// in <paramref name="untouched"/> kept its own, and the rename's sentence since
    /// <paramref name="said"/> names the new note.</summary>
    private static void AssertTheNewNoteTookTheName(ShownShell host, KeysPane pane, string created, int said, params string[] untouched)
    {
        string renamed = created[..(created.LastIndexOf('/') + 1)] + "notes.md";
        Assert.True(File.Exists(Path.Combine(host.Root, renamed)), $"the new note {created} was not renamed to {renamed}");
        Assert.False(File.Exists(Path.Combine(host.Root, created)), $"the new note kept its name {created}");
        pane.AssertOnDisk(untouched);
        Assert.Contains(
            pane.Said.Skip(said),
            e => IsARenameTo(e, "notes.md") && e is A11yEvent.HostComposed { Text: var text } && text.Contains("Untitled", StringComparison.Ordinal));
    }

    /// <summary>Whether <paramref name="said"/> is the rename's result sentence, "Renamed x to
    /// <paramref name="name"/>." with or without its links suffix.</summary>
    private static bool IsARenameTo(A11yEvent said, string name) =>
        said is A11yEvent.HostComposed { Text: var text }
        && text.StartsWith("Renamed ", StringComparison.Ordinal)
        && (text.EndsWith($" to {name}.", StringComparison.Ordinal) || text.Contains($" to {name}, updated links", StringComparison.Ordinal));

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "The Files keys-row fact timed out.");

    /// <summary>A key pressed where the keys are, through the window's routes: the preview
    /// first, then the bubbling event if nothing took it.</summary>
    private static bool Press(UIElement target, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual((Visual)target)
            ?? throw new InvalidOperationException("the target is not shown");
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(preview);
        if (preview.Handled)
        {
            return true;
        }

        var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
        target.RaiseEvent(down);
        return down.Handled;
    }

    private static void Invoke(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

    /// <summary>One press and release of the mouse's <paramref name="button"/>, the left one
    /// unless named, on <paramref name="target"/>, raised as the mouse raises them (the preview,
    /// then the press, then the release's two), with the mouse as the newest input device, so a
    /// list's own focus handler does not take the press for a keyboard move, and a handler on
    /// the preview sees it. One click, as the mouse counts it: a count of none reads as a double
    /// click.</summary>
    private static void ClickAsTheMouseDoes(UIElement target, MouseButton button = MouseButton.Left)
    {
        typeof(InputManager).GetProperty(nameof(InputManager.MostRecentInputDevice))!
            .SetValue(InputManager.Current, Mouse.PrimaryDevice);
        foreach (RoutedEvent routed in new[]
        {
            UIElement.PreviewMouseDownEvent, UIElement.MouseDownEvent,
            UIElement.PreviewMouseUpEvent, UIElement.MouseUpEvent,
        })
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button)
            {
                RoutedEvent = routed,
            };
            typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(args, 1);
            target.RaiseEvent(args);
        }

        Mouse.Capture(null);
    }

    /// <summary>The Files sidebar attached to a shown shell through the lifecycle's own setter
    /// (FilesPaneKeysFirstTests' shape), with its copy, its confirms, its tag edits and its
    /// trash held for the fact, and an import whose source picker waits for the fact when one
    /// is given (<see cref="PendingImport"/>).</summary>
    private sealed class KeysPane : IDisposable
    {
        private static readonly MethodInfo OpenAppMenu = typeof(MainWindow).GetMethod(
                "OpenAppMenu", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("MainWindow.OpenAppMenu is gone; the facts open the menu by the window's Alt route");

        private readonly ShownShell _host;
        private readonly string? _outsideDeviceState;
        private int _trashWorkers;
        private TaskCompletionSource? _treeGate;

        // deviceStateOutsideTheVault: the sidebar's device state in a folder of its own outside
        // the vault, deleted at the end, so a rescan lists no folder of the sidebar's own.
        public KeysPane(ShownShell host, PendingImport? import = null, bool deviceStateOutsideTheVault = false)
        {
            _host = host;
            string root = host.Root;
            _outsideDeviceState = deviceStateOutsideTheVault
                ? Path.Combine(Path.GetTempPath(), $"slate-keys-row-{Guid.NewGuid():N}")
                : null;
            string deviceState = _outsideDeviceState ?? Path.Combine(root, "device-state");
            Sidebar = import is null
                ? new FilesSidebarViewModel(
                    host.Session,
                    Said.Add,
                    copyText: Copied.Add,
                    vaultRoot: root,
                    confirmDestructive: _ => false,
                    localAppDataRoot: deviceState,
                    treeWorker: RunTreeWork)
                : new FilesSidebarViewModel(
                    host.Session,
                    Said.Add,
                    copyText: Copied.Add,
                    vaultRoot: root,
                    confirmDestructive: _ => false,
                    pickImportSources: import.PickSources,
                    localAppDataRoot: deviceState,
                    importWorker: import.Run,
                    treeWorker: RunTreeWork);
            PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion, TimeSpan.FromSeconds(30));
            SetLifecycleState(host, nameof(VaultLifecycleViewModel.FileSidebar), Sidebar);
            Sidebar.ConfirmRecycle = request =>
            {
                Confirms.Add(request.Title);
                return Confirm(request);
            };
            Sidebar.TagEditRequested = TagEdits.Add;
            Sidebar.OpenTargetRequested += (_, request) => Opened.Add(request.Path);
            Sidebar.TrashStagedForTesting = staged => Staged.AddRange(staged.Items.Select(item => item.Item.Path));
            Sidebar.TrashWorkerStartingForTesting = _ =>
            {
                if (Interlocked.Increment(ref _trashWorkers) > 1)
                {
                    throw new OperationCanceledException();
                }
            };
            host.Shell.Activate();
            host.Settle();
        }

        public FilesSidebarViewModel Sidebar { get; }

        public List<A11yEvent> Said { get; } = [];

        public List<string> Copied { get; } = [];

        public List<string> Confirms { get; } = [];

        public List<string> Staged { get; } = [];

        public List<string> Opened { get; } = [];

        public List<FilesSidebarViewModel.TagEditRequest> TagEdits { get; } = [];

        public Func<(string Title, string Message), bool> Confirm { get; set; } = _ => false;

        public int TrashWorkers => Volatile.Read(ref _trashWorkers);

        public ListBox FilterResultsList => (ListBox)_host.Shell.FindName("FilterResultsList");

        public ListBox DualPane => (ListBox)ShownShell.Descendants((DependencyObject)_host.Shell.FindName("FilesPaneBorder"))
            .Single(element => element is ListBox list && System.Windows.Automation.AutomationProperties.GetAutomationId(list) == "SidebarDualPane");

        public FileTreeNodeViewModel Node(string path) =>
            Assert.Single(Flatten(Sidebar.RootNodes), node => node.Path == path && !node.IsPlaceholder && !node.IsGroupHeader);

        /// <summary>The reader's pick: the setter, as an arrow or a click sets it.</summary>
        public void Select(string path)
        {
            Sidebar.SelectedNode = Node(path);
            _host.Settle();
        }

        /// <summary>The keys on a top-level tree row, which stays unselected (a landing's
        /// focus, <see cref="LandingTreeViewItem.FocusUnselected"/>).</summary>
        public TreeViewItem KeysOnTreeRowUnselected(string path)
        {
            _host.Settle();
            var tree = (TreeView)_host.Shell.FindName("FilesTree");
            var row = (TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(Node(path))
                ?? throw new InvalidOperationException($"{path} has no shown row"));
            Assert.True(LandingTreeViewItem.FocusUnselected(row), $"keyboard premise: {path}'s row could not take the keys");
            _host.Settle();
            Assert.False(row.IsSelected, $"premise: {path}'s row took the selection with the keys");
            return row;
        }

        /// <summary>A top-level folder opened as the reader opens it, and its rows
        /// listed.</summary>
        public void Expand(string folder)
        {
            Node(folder).IsExpanded = true;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Node(folder).HasLoadedChildren, TimeSpan.FromSeconds(30)),
                $"{folder} never listed its rows");
            _host.Settle();
        }

        /// <summary>The keys on a row inside an open top-level folder, which stays
        /// unselected.</summary>
        public TreeViewItem KeysOnNestedTreeRowUnselected(string folder, string path)
        {
            _host.Settle();
            var tree = (TreeView)_host.Shell.FindName("FilesTree");
            var holder = (TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(Node(folder))
                ?? throw new InvalidOperationException($"{folder} has no shown row"));
            holder.UpdateLayout();
            var row = (TreeViewItem)(holder.ItemContainerGenerator.ContainerFromItem(Node(path))
                ?? throw new InvalidOperationException($"{path} has no shown row"));
            Assert.True(LandingTreeViewItem.FocusUnselected(row), $"keyboard premise: {path}'s row could not take the keys");
            _host.Settle();
            Assert.False(row.IsSelected, $"premise: {path}'s row took the selection with the keys");
            return row;
        }

        /// <summary>The keys on a row inside an open folder or date group, which stays
        /// unselected.</summary>
        public TreeViewItem KeysOnRowUnder(FileTreeNodeViewModel holder, string path)
        {
            _host.Settle();
            var tree = (TreeView)_host.Shell.FindName("FilesTree");
            var holderRow = (TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(holder)
                ?? throw new InvalidOperationException($"{holder.Name} has no shown row"));
            holderRow.UpdateLayout();
            var row = (TreeViewItem)(holderRow.ItemContainerGenerator.ContainerFromItem(Node(path))
                ?? throw new InvalidOperationException($"{path} has no shown row"));
            Assert.True(LandingTreeViewItem.FocusUnselected(row), $"keyboard premise: {path}'s row could not take the keys");
            _host.Settle();
            Assert.False(row.IsSelected, $"premise: {path}'s row took the selection with the keys");
            return row;
        }

        /// <summary>The date group whose rows hold <paramref name="path"/>.</summary>
        public FileTreeNodeViewModel GroupHolding(string path) =>
            Assert.Single(Sidebar.RootNodes, node => node.IsGroupHeader && node.Children.Any(child => child.Path == path && !child.IsPlaceholder));

        /// <summary>The keys on the first date group's header.</summary>
        public TreeViewItem KeysOnGroupHeader()
        {
            _host.Settle();
            var tree = (TreeView)_host.Shell.FindName("FilesTree");
            FileTreeNodeViewModel group = Sidebar.RootNodes.First(node => node.IsGroupHeader);
            var row = (TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(group)
                ?? throw new InvalidOperationException("the date group has no shown row"));
            Assert.True(LandingTreeViewItem.FocusUnselected(row), "keyboard premise: the date group's header could not take the keys");
            _host.Settle();
            return row;
        }

        /// <summary>Duplicate by its File actions button, the keys Tabbed to it, and its
        /// publication settled.</summary>
        public void DuplicateByItsButton(string copy)
        {
            Button duplicate = CommandButton("SidebarFileActionsExpander", Sidebar.DuplicateCommand);
            TakeTheKeys(duplicate);
            Invoke(duplicate);
            SettleThePublication();
            Assert.True(File.Exists(Path.Combine(_host.Root, copy)), $"premise: Duplicate did not write {copy}");
        }

        /// <summary>The keys on a list's row (a filter result, a dual pane row); a list row
        /// does not take the selection with the keys.</summary>
        public ListBoxItem KeysOnListRow(ListBox list, string path)
        {
            _host.Settle();
            object item = list.Items.Cast<FileTreeNodeViewModel>().Single(row => row.Path == path);
            list.ScrollIntoView(item);
            _host.Settle();
            var row = (ListBoxItem)(list.ItemContainerGenerator.ContainerFromItem(item)
                ?? throw new InvalidOperationException($"{path} has no shown row"));
            TakeTheKeys(row);
            Assert.NotEqual(path, Sidebar.SelectedNode?.Path);
            return row;
        }

        /// <summary>The filter set as the reader types it, and its run published.</summary>
        public void Filter(string text, string[] shown)
        {
            Sidebar.FilterText = text;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Sidebar.FilterResults.Select(row => row.Path).Order().SequenceEqual(shown.Order()), TimeSpan.FromSeconds(30)),
                $"the filter {text} never listed {string.Join(", ", shown)}");
            _host.Settle();
        }

        /// <summary>The button inside <paramref name="holder"/> bound to
        /// <paramref name="command"/>; a group is opened first.</summary>
        public Button CommandButton(string holder, ICommand command)
        {
            FrameworkElement around = _host.Body(holder);
            if (around is Expander { IsExpanded: false } group)
            {
                group.IsExpanded = true;
                _host.Settle();
            }

            return Assert.Single(ShownShell.Descendants(around).OfType<Button>(), button => ReferenceEquals(button.Command, command));
        }

        /// <summary>The keys handed to <paramref name="element"/>, as a click or a Tab hands
        /// them. A collapsed group around it is opened first, as the reader opens it: WPF hands
        /// the keys only to a shown element, and File actions, which holds the name box, starts
        /// collapsed.</summary>
        public void TakeTheKeys(UIElement element)
        {
            for (DependencyObject? holder = element; holder is not null; holder = LogicalTreeHelper.GetParent(holder))
            {
                if (holder is Expander { IsExpanded: false } group)
                {
                    group.IsExpanded = true;
                }
            }

            _host.Settle();
            Assert.True(
                element.Focus() && ReferenceEquals(element, Keyboard.FocusedElement),
                $"keyboard premise: {element} could not take the keys (they are on {Keyboard.FocusedElement})");
            _host.Settle();
        }

        /// <summary>A palette row run while the palette is open over the pane, the keys in
        /// it (condition (c)); then the palette is dismissed.</summary>
        public void RunFromThePalette(string id)
        {
            _host.Lifecycle.Palette.Open();
            _host.Settle();
            Assert.True(((UIElement)_host.Shell.FindName("CommandPaletteOverlay")).IsKeyboardFocusWithin, "premise: the palette took no keys");
            ICommand command = SlateCommandRegistrar.Resolve(_host.Lifecycle, id)
                ?? throw new InvalidOperationException($"no command for {id}");
            Assert.True(command.CanExecute(null), $"premise: {id} is not available");
            command.Execute(null);
            _host.Lifecycle.Palette.Dismiss();
            _host.Settle();
        }

        /// <summary>The palette opened by its chord, Ctrl+Shift+P, as the keyboard sends it where
        /// the keys are: its opening chooses the row they are on. Then
        /// <paramref name="id"/> run while the palette holds the keys, and the palette
        /// dismissed.</summary>
        public void RunFromThePalettesChord(string id)
        {
            RunFromThePalettesChordAndKeepItOpen(id);
            _host.Lifecycle.Palette.Dismiss();
            _host.Settle();
        }

        /// <summary>The palette opened by its chord, as <see cref="RunFromThePalettesChord"/>
        /// opens it, and <paramref name="id"/> run while it holds the keys; the palette stays
        /// open.</summary>
        public void RunFromThePalettesChordAndKeepItOpen(string id)
        {
            OpenThePaletteByItsChord();
            ICommand command = SlateCommandRegistrar.Resolve(_host.Lifecycle, id)
                ?? throw new InvalidOperationException($"no command for {id}");
            Assert.True(command.CanExecute(null), $"premise: {id} is not available");
            command.Execute(null);
        }

        /// <summary>The palette opened by its chord, Ctrl+Shift+P, as the keyboard sends it where
        /// the keys are, and holding them: its opening chooses the row they are on.</summary>
        public void OpenThePaletteByItsChord()
        {
            Send(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
            Assert.True(((UIElement)_host.Shell.FindName("CommandPaletteOverlay")).IsKeyboardFocusWithin, "premise: the palette's chord opened no palette");
        }

        /// <summary>The reader's choice of <paramref name="row"/>, the row the keys are on, by
        /// one of the six keys that choose a row: the Menu key. Files rows have no menu, so the
        /// row is chosen and nothing else changes.</summary>
        public void Choose(UIElement row)
        {
            Assert.True(ReferenceEquals(row, Keyboard.FocusedElement), $"premise: the keys are not on {row} (they are on {Keyboard.FocusedElement})");
            CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.None, () => _ = Press(row, Key.Apps));
            _host.Settle();
            Assert.True(ReferenceEquals(row, Keyboard.FocusedElement), $"premise: the Menu key moved the keys off {row} (they are on {Keyboard.FocusedElement})");
        }

        /// <summary><paramref name="key"/>, plain Alt or F10, pressed and let go as the keyboard
        /// sends it, which opens the app menu (WPF's menu mode for Alt, the window's menu route
        /// for F10); where that leaves the keys outside the menu, the window's own menu route
        /// opens it (<c>MainWindow.OpenAppMenu</c>, which F10 runs). True once the keys are on a
        /// menu row; false where the desktop refuses the menu (#1680).</summary>
        public bool OpenTheMenu(Key key)
        {
            Send(key, key == Key.LeftAlt ? ModifierKeys.Alt : ModifierKeys.None);
            if (!PumpedDispatcher.PumpUntil(() => Keyboard.FocusedElement is MenuItem, TimeSpan.FromSeconds(2)))
            {
                _ = OpenAppMenu.Invoke(_host.Shell, [null]);
                _ = PumpedDispatcher.PumpUntil(() => Keyboard.FocusedElement is MenuItem, TimeSpan.FromSeconds(5));
            }

            _host.Settle();
            return Keyboard.FocusedElement is MenuItem;
        }

        /// <summary>Plain Alt pressed once when <paramref name="byAlt"/>; then Escape pressed as
        /// the keyboard sends it until the keys leave the menu, at most four presses.</summary>
        public void CloseTheMenu(bool byAlt)
        {
            if (byAlt)
            {
                Send(Key.LeftAlt, ModifierKeys.Alt);
            }

            for (int press = 0; press < 4 && Keyboard.FocusedElement is MenuItem; press++)
            {
                Send(Key.Escape, ModifierKeys.None);
            }

            Assert.False(Keyboard.FocusedElement is MenuItem, "Escape never took the keys out of the menu");
        }

        public void RunCommand(ICommand command)
        {
            Assert.True(command.CanExecute(null), "premise: the command is not available");
            command.Execute(null);
            _host.Settle();
        }

        /// <summary>The shown row of a top-level tree node.</summary>
        public TreeViewItem TreeRow(string path)
        {
            var tree = (TreeView)_host.Shell.FindName("FilesTree");
            return (TreeViewItem)(tree.ItemContainerGenerator.ContainerFromItem(Node(path))
                ?? throw new InvalidOperationException($"{path} has no shown row"));
        }

        /// <summary>The reader's pick of a top-level tree row by the keys, as a click or an arrow
        /// makes it: the row takes the keys and, through WPF's own focus, the tree's selection
        /// and the sidebar's.</summary>
        public TreeViewItem PickTreeRow(string path)
        {
            _host.Settle();
            TreeViewItem row = TreeRow(path);
            TakeTheKeys(row);
            Assert.True(row.IsSelected, $"premise: {path}'s row did not take the tree's selection with the keys");
            Assert.Equal(path, Sidebar.SelectedNode?.Path);
            return row;
        }

        /// <summary>One Tab, or Shift+Tab, as the keyboard sends it: posted to the window and
        /// dispatched through its message loop (<see cref="HeldKeys"/>), so the window's preview
        /// route and WPF's own Tab move both run. Then settled.</summary>
        public void PressTab(bool shift) => Send(Key.Tab, shift ? ModifierKeys.Shift : ModifierKeys.None);

        /// <summary>One press of <paramref name="key"/> as the keyboard sends it, with
        /// <paramref name="modifiers"/> held. Then settled.</summary>
        public void Send(Key key, ModifierKeys modifiers)
        {
            CommandPaletteTests.ThreadModifiers.Hold(
                modifiers,
                () =>
                {
                    HeldKeys.Down(_host.Shell, key, held: false);
                    HeldKeys.Up(_host.Shell, key);
                });
            _host.Settle();
        }

        /// <summary>Shift+Tab pressed until <paramref name="target"/> holds the keys, at most
        /// sixty presses; each stop's name, a Files row's by its path.
        /// <paramref name="atEachStop"/> runs at every stop, and <paramref name="onATreeRow"/>
        /// once, the first time the keys stop on a tree row.</summary>
        public string[] ShiftTabTo(UIElement target, Action? onATreeRow = null, Action<string>? atEachStop = null) =>
            WalkTo(target, shift: true, onATreeRow, atEachStop);

        /// <summary>Tab pressed until <paramref name="target"/> holds the keys, as
        /// <see cref="ShiftTabTo"/> walks.</summary>
        public string[] TabTo(UIElement target) => WalkTo(target, shift: false, onATreeRow: null, atEachStop: null);

        private string[] WalkTo(UIElement target, bool shift, Action? onATreeRow, Action<string>? atEachStop)
        {
            var stops = new List<string>();
            for (int press = 0; press < 60 && !ReferenceEquals(Keyboard.FocusedElement, target); press++)
            {
                PressTab(shift);
                string stop = StopName(Keyboard.FocusedElement);
                stops.Add(stop);
                atEachStop?.Invoke(stop);
                if (onATreeRow is { } once && Keyboard.FocusedElement is TreeViewItem)
                {
                    onATreeRow = null;
                    once();
                }
            }

            Assert.True(
                ReferenceEquals(Keyboard.FocusedElement, target),
                $"{(shift ? "Shift+Tab" : "Tab")} never reached {target}; the stops were {string.Join(", ", stops)}");
            return [.. stops];
        }

        private static string StopName(IInputElement? element) => element switch
        {
            TreeViewItem { DataContext: FileTreeNodeViewModel row } => row.Path,
            ListBoxItem { DataContext: FileTreeNodeViewModel row } => row.Path,
            null => "nothing",
            _ => element.GetType().Name,
        };

        public void SettleTheTrash()
        {
            _host.Settle();
            PumpedDispatcher.PumpUntilDrained(Sidebar.TrashCompletion, TimeSpan.FromSeconds(30));
            _host.Settle();
        }

        public void SettleThePublication()
        {
            PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion, TimeSpan.FromSeconds(30));
            _host.Settle();
            PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion, TimeSpan.FromSeconds(30));
            _host.Settle();
        }

        /// <summary>The sidebar's tree work (a publication's listing, a folder's
        /// rows) waits from here until <see cref="ReleaseTreeWork"/>.</summary>
        public void HoldTreeWork() =>
            Volatile.Write(ref _treeGate, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public void ReleaseTreeWork() => Interlocked.Exchange(ref _treeGate, null)?.TrySetResult();

        public void AssertOnDisk(params string[] paths)
        {
            foreach (string path in paths)
            {
                Assert.True(File.Exists(Path.Combine(_host.Root, path)), $"{path} is no longer on disk");
            }
        }

        public void AssertTheKeysAreIn(FrameworkElement where, string what, UIElement notOn)
        {
            IInputElement? keys = Keyboard.FocusedElement;
            Assert.True(
                keys is UIElement { IsVisible: true, IsEnabled: true } element
                    && !ReferenceEquals(element, notOn)
                    && (ReferenceEquals(element, where) || where.IsAncestorOf(element)),
                $"the keys are on {keys}, not {what}");
        }

        public void Dispose()
        {
            ReleaseTreeWork();
            try
            {
                SetLifecycleState(_host, nameof(VaultLifecycleViewModel.FileSidebar), null);
            }
            finally
            {
                try
                {
                    PumpedDispatcher.PumpUntilDrained(Sidebar.BeginSessionShutdownAndCaptureWork().SessionWork, TimeSpan.FromSeconds(30));
                }
                finally
                {
                    DeleteTheOutsideDeviceState();
                }
            }
        }

        private void DeleteTheOutsideDeviceState()
        {
            if (_outsideDeviceState is null)
            {
                return;
            }

            try
            {
                Directory.Delete(_outsideDeviceState, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        private Task RunTreeWork(Action work, CancellationToken token)
        {
            return Volatile.Read(ref _treeGate) is { } gate ? RunAfter(gate.Task, work, token) : Task.Run(work, token);

            static async Task RunAfter(Task gate, Action work, CancellationToken token)
            {
                await gate.WaitAsync(Parks.Bound, token).ConfigureAwait(false);
                await Task.Run(work, token).ConfigureAwait(false);
            }
        }

        internal static IEnumerable<FileTreeNodeViewModel> Flatten(IEnumerable<FileTreeNodeViewModel> nodes)
        {
            foreach (FileTreeNodeViewModel node in nodes)
            {
                yield return node;
                foreach (FileTreeNodeViewModel child in Flatten(node.Children))
                {
                    yield return child;
                }
            }
        }

        /// <summary>The lifecycle's own setter, private with no internal twin, so the
        /// observation the shell wires on it runs (SheetOpenListKeyTests' shape).</summary>
        private static void SetLifecycleState(ShownShell host, string name, object? value) =>
            (typeof(VaultLifecycleViewModel).GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone; the keys-row facts attach their sidebar through that property's setter."))
            .SetValue(host.Lifecycle, value);
    }
}
