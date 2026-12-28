// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SlateWindows.Canvas;
using SlateWindows.FileManagement;
using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-39 (#1670) on the shipped window: a Reveal in File Tree from an
/// editor, the graph tab or a note header's folder segment lands the keys on
/// its row before it selects, so the open's tab switch moves nothing and the
/// keys move once, never through the new tab's header. The window switches
/// tabs here as in the app: the sidebar's opens go to the workspace as the
/// lifecycle sends them.
/// </summary>
public sealed class RevealInFilesTests
{
    /// <summary>The keys in a note's editor; a Reveal of a listed note. Main
    /// left them on the new tab's header; landing after the selection moved
    /// them twice.</summary>
    [Fact]
    public void ARevealOfAListedNoteFromAnEditorLandsOnItsRowOnce() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        shell.OpenAndParkKeysInTheEditor();

        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("b.md"));
        shell.SettleLoads();

        shell.AssertLandedOnceOn("b.md", opens: "b.md", said: "Selected: b.md");
    });

    /// <summary>The graph tab's own Reveal, the keys in its table.</summary>
    [Fact]
    public void AGraphTabsRevealLandsOnItsRowOnce() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        shell.Host.Workspace.OpenGraph();
        PumpedDispatcher.PumpUntilDrained(shell.Host.Workspace.GraphDocument!.WhenAllWorkDrained());
        shell.Host.Settle();
        DataGrid table = ShownShell.Descendants(shell.Host.Shell).OfType<DataGrid>().First(grid => grid.IsVisible);
        Assert.True(table.Focus() || table.IsKeyboardFocusWithin, "premise: the graph table did not take the keys");
        shell.Mark();

        Assert.True(shell.Host.Workspace.RevealGraphRowFromSurface("b.md"));
        shell.SettleLoads();

        shell.AssertLandedOnceOn("b.md", opens: "b.md", said: "Selected: b.md");
    });

    /// <summary>A note in a folder that has not listed its rows, from an
    /// editor: it seats when the folder lists, the keys on its row once.</summary>
    [Fact]
    public void ARevealIntoAnUnlistedFolderFromAnEditorLandsOnItsRowOnce() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        shell.OpenAndParkKeysInTheEditor();

        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.SettleLoads();

        shell.AssertLandedOnceOn("docs/n.md", opens: "docs/n.md", said: "Selected: n.md");
    });

    /// <summary>A note header's folder segment into a folder whose parent has
    /// not listed its rows: the folder seats when its parent lists, the keys
    /// on its row once. Main waited for a later whole-tree publication and
    /// left the keys on the segment.</summary>
    [Fact]
    public void AFolderSegmentRevealsAnUnlistedFolderOnItsRow() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        Button mid = shell.OpenAndParkKeysOnASegment("deep/mid/n2.md", "mid");

        Invoke(mid);
        shell.SettleLoads();

        shell.AssertLandedOnceOn("deep/mid", opens: null, said: "Selected: mid, folder");
    });

    /// <summary>A folder segment of a listed folder that has a folder note: the
    /// folder note opens in a new tab, and the keys go to the row once, never
    /// through that tab's header.</summary>
    [Fact]
    public void AFolderSegmentOfAFolderWithAFolderNoteLandsOnItsRowOnce() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        FileTreeNodeViewModel fn = shell.Row("fn");
        fn.IsExpanded = true;
        shell.SettleLoads();
        Button sub = shell.OpenAndParkKeysOnASegment("fn/sub/x.md", "sub");

        Invoke(sub);
        shell.SettleLoads();

        shell.AssertLandedOnceOn("fn/sub", opens: "fn/sub/sub.md", said: "Selected: sub, folder");
    });

    /// <summary>Group by date on and the reader's "Today" group collapsed: a
    /// Reveal of a note in it opens the group and lands the keys on the row
    /// once (Call 14). Main left them on the new tab's header; a landing
    /// without the expansion fell to the tree's first row.</summary>
    [Fact]
    public void ARevealOfANoteInACollapsedDateGroupLandsOnItsRow() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        shell.Sidebar.GroupByDate = true;
        shell.SettleLoads();
        FileTreeNodeViewModel today = shell.Sidebar.RootNodes.Single(node => node.IsGroupHeader && node.Name == "Today");
        today.IsExpanded = false;
        shell.SettleLoads();
        shell.OpenAndParkKeysInTheEditor();

        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("a.md"));
        shell.SettleLoads();

        Assert.True(today.IsExpanded, "the Reveal left the date group collapsed");
        shell.AssertLandedOnceOn("a.md", opens: "a.md", said: "Selected: a.md");
    });

    /// <summary>A template create, through the lifecycle's own handler, is a
    /// gesture that names no row: a Reveal waiting before it never seats.
    /// Main seated it at the handler's refresh.</summary>
    [Fact]
    public void TheTemplateCreateDropsAnOlderWaitingReveal() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.OpenAndParkKeysInTheEditor();
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));

        Assert.IsType<NoteCreateResult.Landed>(((ISurfaceNoteCreator)shell.Sidebar).TryCreateNote("t.md", "# T\n"));
        shell.RaiseTemplateNoteWritten("t.md");
        shell.ReleaseTreeWork();
        shell.SettleLoads();
        shell.Sidebar.Refresh();
        shell.SettleLoads();

        shell.AssertNeverSeated("docs/n.md");
    });

    /// <summary>A Reveal while a filter or a tag scope is active clears it
    /// through Clear filter, then lands (Call 13). The keys never reach the
    /// filter field; the clear's own line, then the selection's, are what is
    /// said. Main left the filter in place and the keys out of the tree.</summary>
    [Theory]
    [InlineData("text")]
    [InlineData("tag")]
    public void ARevealNeverLandsTheKeysInTheFilterField(string filter) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        if (filter == "text")
        {
            shell.Sidebar.FilterText = "b";
        }
        else
        {
            shell.Sidebar.ActivateTag("alpha");
        }

        PumpedDispatcher.PumpUntilDrained(shell.Sidebar.FilterCompletion);
        shell.Host.Settle();
        Assert.True(shell.Sidebar.IsFilterActive, "premise: no filter is active");
        shell.OpenAndParkKeysInTheEditor();

        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("b.md"));
        shell.SettleLoads();

        Assert.DoesNotContain(shell.FocusChanges, focus => ReferenceEquals(focus, shell.Host.Shell.SidebarFilterTextBox));
        Assert.False(shell.Sidebar.IsFilterActive, "the filter is still active");
        Assert.Equal(string.Empty, shell.Sidebar.FilterText);
        Assert.Null(shell.Sidebar.ScopeTag);
        // Every line the sidebar said, exactly: the clear's own, then the
        // selection's. An extra line fails this.
        Assert.Equal(
            ["SidebarFilterCleared: Filter cleared.", "RowSelected: Selected: b.md"],
            shell.SaidSinceMark.Select(said => $"{said.GetType().Name}: {SlateUniffiMethods.A11yRender(said).Text}"));
        shell.AssertLandedOnceOn("b.md", opens: "b.md", said: "Selected: b.md");
    });

    /// <summary>A create's publication arms its rename, and the window queues
    /// the name field's focus at Input priority. A newer Reveal of a listed
    /// note runs before that, at Normal priority, and lands (Codex round 3).
    /// The older rename's queued focus then takes nothing: the keys stay on the
    /// revealed row after one move, and the name field never takes
    /// them.</summary>
    [Fact]
    public void ACreatesQueuedRenameFocusGivesWayToANewerReveal() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.OpenAndParkKeysInTheEditor();
        TextBox nameField = shell.Host.Shell.SidebarMutationNameTextBox;
        bool nameFieldTookTheKeys = false;
        nameField.GotKeyboardFocus += (_, _) => nameFieldTookTheKeys = true;
        shell.HoldTreeWork();
        shell.Sidebar.CreateNoteCommand.Execute(null);
        shell.Mark();
        int armed = 0;
        int? movesBeforeTheReveal = null;
        bool revealed = false;
        shell.Sidebar.InlineRenameRequested += () =>
        {
            armed++;
            _ = shell.Host.Shell.Dispatcher.InvokeAsync(
                () =>
                {
                    movesBeforeTheReveal = shell.FocusChanges.Count;
                    revealed = shell.Host.Workspace.RevealConnectionsRowFromSurface("b.md");
                },
                DispatcherPriority.Normal);
        };

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Equal(1, armed);
        Assert.True(revealed && movesBeforeTheReveal is not null, "premise: the newer Reveal never ran");
        Assert.False(nameFieldTookTheKeys, "the older rename took the keys into the name field");
        shell.AssertKeysMovedOnceTo("b.md", movesBeforeTheReveal!.Value);
    });

    /// <summary>The keys on a Connections leaf row; the leaf's Reveal in File
    /// Tree of a note in a folder that has not listed its rows, whose open
    /// re-roots the leaf on the note (the NVDA head session, row 2). The keys
    /// move once, to the Files row, and never to a Connections row after the
    /// Reveal starts.</summary>
    [Fact]
    public void AConnectionsLeafsRevealLandsOnItsRowOnceThroughTheReRoot() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        ConnectionsLeafView surface = shell.KeysOnTheConnectionsRowOf("start.md", "docs/n.md", out TreeViewItem row);
        GraphConnectionRow target = ((ConnectionsRowViewModel)row.DataContext).Row!;

        shell.Host.Workspace.Connections.Execute(GraphRowAction.Reveal, target);
        shell.SettleLoads();
        shell.SettleLeaf();

        Assert.Equal("docs/n.md", shell.Host.Workspace.Connections.Root);
        Assert.DoesNotContain(shell.FocusChanges, focus => focus is DependencyObject element && surface.IsAncestorOf(element));
        shell.AssertLandedOnceOn("docs/n.md", opens: "docs/n.md", said: "Selected: n.md");
    });

    /// <summary>A Reveal into a folder whose load is held, asked with the keys
    /// on a note header's segment; the reader then moves the keys into the
    /// editor, opening nothing (the merge judge's major 1, the lead's ruling
    /// (a)). When the folder lists, the row is selected silently on both
    /// halves: nothing lands, nothing opens, nothing is said, and the tabs
    /// stay. The reader's return to Files lands the keys on that row, and a
    /// later whole-tree publication neither opens it nor moves the keys.</summary>
    [Fact]
    public void ALateRevealAfterTheKeysMovedSelectsItsRowSilently() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        _ = shell.OpenAndParkKeysOnASegment("park/here.md", "park");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        UIElement editor = shell.Editor;
        Assert.True(editor.Focus(), "premise: the editor did not take the keys");
        shell.Mark();
        string tabs = shell.Tabs;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(editor.IsKeyboardFocused, "the keys left the editor");
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
        Assert.Equal(tabs, shell.Tabs);
        shell.AssertSelectedOnBothHalves("docs/n.md");

        shell.Sidebar.Refresh();
        shell.SettleLoads();

        Assert.True(editor.IsKeyboardFocused, "a later publication moved the keys");
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
        Assert.Equal(tabs, shell.Tabs);

        Assert.True(shell.Host.Shell.LandOnFilesTree(), "the window's Files landing took nothing");
        shell.SettleLoads();
        shell.AssertKeysMovedOnceTo("docs/n.md", 0);

        shell.Sidebar.Refresh();
        shell.SettleLoads();

        shell.AssertKeysMovedOnceTo("docs/n.md", 0);
        shell.AssertSelectedOnBothHalves("docs/n.md");
        Assert.Empty(shell.OpensSinceMark);
        Assert.DoesNotContain(shell.SaidSinceMark, said => said is A11yEvent.RowSelected);
        Assert.Equal(tabs, shell.Tabs);
    });

    /// <summary>A Reveal from the graph tab into a folder whose load is held,
    /// the keys left on the graph table where the gesture had them: when the
    /// folder lists, the keys land on the row once, as before.</summary>
    [Fact]
    public void ALateRevealWithTheKeysStillOnTheGraphLandsThemOnce() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Host.Workspace.OpenGraph();
        PumpedDispatcher.PumpUntilDrained(shell.Host.Workspace.GraphDocument!.WhenAllWorkDrained());
        shell.Host.Settle();
        DataGrid table = ShownShell.Descendants(shell.Host.Shell).OfType<DataGrid>().First(grid => grid.IsVisible);
        Assert.True(table.Focus() || table.IsKeyboardFocusWithin, "premise: the graph table did not take the keys");
        shell.Mark();
        shell.HoldTreeWork();

        Assert.True(shell.Host.Workspace.RevealGraphRowFromSurface("docs/n.md"));
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        shell.AssertLandedOnceOn("docs/n.md", opens: "docs/n.md", said: "Selected: n.md");
    });

    /// <summary>A Reveal into a folder whose load is held; the reader opens
    /// another note through the workspace (the merge judge's major 1). The
    /// open ends the wait: when the folder lists, the revealed note is never
    /// seated or opened, the reader's note and the keys stay, and nothing is
    /// said.</summary>
    [Fact]
    public void AnOpenWhileARevealWaitsEndsIt() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.OpenAndParkKeysInTheEditor();
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));

        shell.Host.Workspace.OpenPath("a.md");
        shell.Host.Settle();
        Assert.True(shell.Host.Workspace.ActiveGroup.ActiveTab?.Path == "a.md", "premise: the reader's open failed");
        shell.Mark();
        string tabs = shell.Tabs;
        IInputElement keys = Keyboard.FocusedElement;
        shell.ReleaseTreeWork();
        shell.SettleLoads();
        shell.Sidebar.Refresh();
        shell.SettleLoads();

        shell.AssertNeverSeated("docs/n.md");
        Assert.Equal("a.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Equal(tabs, shell.Tabs);
        Assert.Same(keys, Keyboard.FocusedElement);
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
    });

    /// <summary>The merge judge's minor 1, with the red team's M3: the reader's
    /// row selected with the keys on it, a Reveal waiting on a held folder, and
    /// F2 pressed in the same pass as the folder's publication, which runs
    /// first. F2 is the newer intent and ends the wait, so the publication seats
    /// nothing: the name field takes the keys holding the reader's row's name,
    /// never the revealed note's, and Enter renames the reader's note.</summary>
    [Fact]
    public void F2InTheRevealsPublicationPassEndsTheReveal() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        TextBox nameField = shell.Host.Shell.SidebarMutationNameTextBox;
        var nameFieldHeld = new List<string>();
        nameField.GotKeyboardFocus += (_, _) => nameFieldHeld.Add(nameField.Text);
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Mark();

        Dispatcher dispatcher = shell.Host.Shell.Dispatcher;
        using var posted = new ManualResetEventSlim();
        DispatcherHookEventHandler onPosted = (_, e) =>
        {
            if (e.Operation.Priority == DispatcherPriority.Normal && !dispatcher.CheckAccess())
            {
                posted.Set();
            }
        };
        dispatcher.Hooks.OperationPosted += onPosted;
        shell.ReleaseTreeWork();
        Assert.True(posted.Wait(TimeSpan.FromSeconds(10)), "premise: the folder's publication was never posted");
        dispatcher.Hooks.OperationPosted -= onPosted;
        Assert.True(shell.PressWithoutPumping(Key.F2), "premise: F2 on the selected row went unhandled");
        shell.SettleLoads();

        Assert.DoesNotContain("n.md", nameFieldHeld);
        Assert.Equal(["a.md"], nameFieldHeld);
        Assert.True(nameField.IsKeyboardFocused, "the name field does not hold the keys");
        shell.AssertNeverSeated("docs/n.md");
        nameField.Text = "renamed.md";
        _ = shell.PressWithoutPumping(Key.Enter);
        shell.SettleLoads();

        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "docs", "n.md")), "Enter renamed the revealed note");
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "renamed.md")), "Enter did not rename the reader's note");
        Assert.False(File.Exists(Path.Combine(shell.Host.Root, "a.md")), "the reader's note kept its name");
    });

    /// <summary>The red team's M1: two tabs in one group share one editor, so a
    /// tab switch leaves the keys on the same element. A Reveal asked from one
    /// tab's editor, then Previous Tab: the keys are in another note's editor,
    /// so the late seat selects its row silently and opens nothing over that
    /// note.</summary>
    [Fact]
    public void ALateRevealAfterATabSwitchSelectsItsRowSilently() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Host.Workspace.OpenPath("a.md");
        shell.Host.Settle();
        shell.Host.Workspace.OpenPath("park/here.md", WorkspaceOpenTarget.NewTab);
        shell.Host.Settle();
        UIElement editor = shell.Editor;
        Assert.True(editor.Focus(), "premise: the editor did not take the keys");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        IInputElement keys = Keyboard.FocusedElement;

        shell.Host.Workspace.PreviousTabCommand.Execute(null);
        shell.Host.Settle();
        Assert.Equal("a.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Same(keys, Keyboard.FocusedElement);
        shell.Mark();
        string tabs = shell.Tabs;
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        shell.AssertSilentlySelected("docs/n.md", tabs);
        Assert.Same(keys, Keyboard.FocusedElement);
    });

    /// <summary>The red team's M2: the keys moved into the editor after a
    /// header segment's Reveal, then the window's keyboard focus is cleared
    /// (as when another app is active), its logical focus still on the editor.
    /// Null keys are not stranded while the window keeps a focused element: the
    /// late seat selects its row silently.</summary>
    [Fact]
    public void ALateRevealWithTheKeysClearedSelectsItsRowSilently() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        _ = shell.OpenAndParkKeysOnASegment("park/here.md", "park");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        UIElement editor = shell.Editor;
        Assert.True(editor.Focus(), "premise: the editor did not take the keys");
        Keyboard.ClearFocus();
        PumpedDispatcher.Drain();
        Assert.Null(Keyboard.FocusedElement);
        Assert.True(
            FocusManager.GetFocusedElement(shell.Host.Shell) is Visual logical
                && (ReferenceEquals(logical, editor) || editor.IsAncestorOf(logical) || logical.IsAncestorOf(editor)),
            $"premise: the window's logical focus is on {FocusManager.GetFocusedElement(shell.Host.Shell)}, not the editor");
        shell.Mark();
        string tabs = shell.Tabs;
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        shell.AssertSilentlySelected("docs/n.md", tabs);
    });

    /// <summary>The red team's M3: F2 on the reader's a.md and a new name
    /// typed while a Reveal waits on a held folder. F2 ends the wait: the
    /// folder's listing seats nothing, the field keeps the keys and the text,
    /// nothing opens or is said, and Enter renames a.md.</summary>
    [Fact]
    public void AnInlineRenameKeepsItsFieldThroughALateReveal() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        TextBox nameField = shell.Host.Shell.SidebarMutationNameTextBox;
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        Assert.True(shell.PressWithoutPumping(Key.F2), "premise: F2 on the selected row went unhandled");
        PumpedDispatcher.Drain();
        Assert.True(nameField.IsKeyboardFocused, "premise: F2 did not put the keys in the name field");
        nameField.Text = "renamed.md";
        shell.Mark();
        string tabs = shell.Tabs;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(nameField.IsKeyboardFocused, "the late seat took the keys out of the name field");
        Assert.Equal("renamed.md", nameField.Text);
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
        Assert.Equal(tabs, shell.Tabs);
        shell.AssertNeverSeated("docs/n.md");
        _ = shell.PressWithoutPumping(Key.Enter);
        shell.SettleLoads();
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "renamed.md")), "Enter did not rename a.md");
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "docs", "n.md")), "Enter renamed the revealed note");
    });

    /// <summary>Codex round 6: a duplicate of the reader's a.md with its
    /// publication held, then F2 on a.md and a new name typed. F2 fixes the
    /// rename's target and is the newer intent: the duplicate's named row
    /// drops, so its publication neither selects the copy nor overwrites the
    /// name field, and Enter renames a.md.</summary>
    [Fact]
    public void F2AfterAHeldDuplicateRenamesTheReadersRow() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        TextBox nameField = shell.Host.Shell.SidebarMutationNameTextBox;
        shell.HoldTreeWork();
        shell.Sidebar.DuplicateSelected();
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "a copy.md")), "premise: the duplicate wrote no copy");
        PumpedDispatcher.Drain();
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        Assert.True(shell.PressWithoutPumping(Key.F2), "premise: F2 on the selected row went unhandled");
        PumpedDispatcher.Drain();
        Assert.True(nameField.IsKeyboardFocused, "premise: F2 did not put the keys in the name field");
        nameField.Text = "renamed.md";
        shell.Mark();

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        Assert.False(shell.Row("a copy.md").IsSelected, "the copy holds the selection");
        Assert.True(nameField.IsKeyboardFocused, "the publication took the keys out of the name field");
        Assert.Equal("renamed.md", nameField.Text);
        Assert.Empty(shell.FocusChanges);
        _ = shell.PressWithoutPumping(Key.Enter);
        shell.SettleLoads();
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "renamed.md")), "Enter did not rename a.md");
        Assert.False(File.Exists(Path.Combine(shell.Host.Root, "a.md")), "a.md kept its name");
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "a copy.md")), "Enter renamed the copy");
    });

    /// <summary>Codex round 6: a create with its publication held, then F2 on
    /// the reader's a.md and a new name typed. F2 is the newer intent: the
    /// create's rename arm drops, so its publication neither selects the new
    /// note nor re-arms the rename into it, and Enter renames a.md.</summary>
    [Fact]
    public void F2AfterAHeldCreateRenamesTheReadersRow() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        TextBox nameField = shell.Host.Shell.SidebarMutationNameTextBox;
        shell.HoldTreeWork();
        shell.Sidebar.CreateNoteCommand.Execute(null);
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "Untitled.md")), "premise: the create wrote no note");
        PumpedDispatcher.Drain();
        shell.SelectAndFocusRow("a.md");
        Assert.True(shell.PressWithoutPumping(Key.F2), "premise: F2 on the selected row went unhandled");
        PumpedDispatcher.Drain();
        Assert.True(nameField.IsKeyboardFocused, "premise: F2 did not put the keys in the name field");
        nameField.Text = "renamed.md";
        int rearmed = 0;
        shell.Sidebar.InlineRenameRequested += () => rearmed++;
        shell.Mark();

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Equal(0, rearmed);
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        Assert.False(shell.Row("Untitled.md").IsSelected, "the created note holds the selection");
        Assert.True(nameField.IsKeyboardFocused, "the publication took the keys out of the name field");
        Assert.Equal("renamed.md", nameField.Text);
        Assert.Empty(shell.FocusChanges);
        _ = shell.PressWithoutPumping(Key.Enter);
        shell.SettleLoads();
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "renamed.md")), "Enter did not rename a.md");
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "Untitled.md")), "Enter renamed the created note");
    });

    /// <summary>Codex round 7: a duplicate of the reader's a.md with its
    /// publication held, then a newer Reveal, then the keys moved into the
    /// editor and the keyboard focus cleared, the window's logical focus still
    /// there. The newer intent retires the duplicate's focus restore, so its
    /// publication queues no fallback landing; the late seat selects its row
    /// silently, and nothing takes the keys, opens or is said.</summary>
    [Fact]
    public void ALateRevealAfterAHeldDuplicateAndClearedKeysStaysSilent() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        shell.HoldTreeWork();
        shell.Sidebar.DuplicateSelected();
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "a copy.md")), "premise: the duplicate wrote no copy");
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        UIElement editor = shell.Editor;
        Assert.True(editor.Focus(), "premise: the editor did not take the keys");
        Keyboard.ClearFocus();
        PumpedDispatcher.Drain();
        Assert.Null(Keyboard.FocusedElement);
        Assert.True(
            FocusManager.GetFocusedElement(shell.Host.Shell) is Visual logical
                && (ReferenceEquals(logical, editor) || editor.IsAncestorOf(logical) || logical.IsAncestorOf(editor)),
            $"premise: the window's logical focus is on {FocusManager.GetFocusedElement(shell.Host.Shell)}, not the editor");
        shell.Mark();
        string tabs = shell.Tabs;

        shell.ReleaseTreeWork();
        shell.SettleLoads();
        shell.Sidebar.Refresh();
        shell.SettleLoads();

        Assert.Null(Keyboard.FocusedElement);
        shell.AssertSilentlySelected("docs/n.md", tabs);
    });

    /// <summary>Codex round 7: a batch trash of the reader's selected b.md,
    /// then a newer Reveal asked while its work runs (the keys on a note
    /// header's segment), then the trash's own request at the end of its work
    /// (the selected row was trashed), which is stale. The keys then move into
    /// the editor and the keyboard focus is cleared. The stale request arms no
    /// focus restore, so its publication queues no fallback landing: the
    /// Reveal's outcome is all that happens, its row selected silently, nothing
    /// taking the keys, opening or being said.</summary>
    [Fact]
    public void AStaleTrashRequestLeavesOnlyTheNewerRevealsOutcome() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("b.md");
        shell.Row("b.md").IsBatchSelected = true;
        _ = shell.OpenAndParkKeysOnASegment("park/here.md", "park");
        bool revealed = false;
        shell.Sidebar.TrashStagedForTesting = _ => revealed = shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md");
        shell.HoldTreeWork();

        shell.Sidebar.BatchTrashCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => shell.Sidebar.TrashCompletion.IsCompleted), "the trash never finished");
        Assert.True(revealed, "premise: the Reveal was not asked during the trash");
        Assert.False(File.Exists(Path.Combine(shell.Host.Root, "b.md")), "premise: the trash left b.md");
        UIElement editor = shell.Editor;
        Assert.True(editor.Focus(), "premise: the editor did not take the keys");
        Keyboard.ClearFocus();
        PumpedDispatcher.Drain();
        Assert.Null(Keyboard.FocusedElement);
        Assert.NotNull(FocusManager.GetFocusedElement(shell.Host.Shell));
        shell.Mark();
        string tabs = shell.Tabs;

        shell.ReleaseTreeWork();
        shell.SettleLoads();
        shell.Sidebar.Refresh();
        shell.SettleLoads();

        Assert.Null(Keyboard.FocusedElement);
        shell.AssertSilentlySelected("docs/n.md", tabs);
    });

    /// <summary>Codex round 8: a rename's publication restores the selection
    /// with the keys outside the tree, so the window queues its fallback
    /// landing at Input priority. Before it runs, a newer Reveal of a listed
    /// note runs at Normal priority and lands, and then the keys move into the
    /// editor and the keyboard focus is cleared, the window's logical focus
    /// still there. The older fallback stands down: nothing lands in Files
    /// after the Reveal's own landing.</summary>
    [Fact]
    public void ARestoresQueuedFallbackGivesWayToANewerReveal() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("b.md");
        shell.HoldTreeWork();
        shell.Sidebar.MutationName = "bb.md";
        Assert.True(shell.Sidebar.TryRenameSelected(), "premise: the rename failed");
        Assert.True(shell.Editor.Focus(), "premise: the editor did not take the keys");
        shell.Mark();
        int? movesAfterTheReveal = null;
        bool armed = true;
        shell.Sidebar.TreeSelectionRestored += () =>
        {
            if (!armed)
            {
                return;
            }

            armed = false;
            _ = shell.Host.Shell.Dispatcher.InvokeAsync(
                () =>
                {
                    _ = shell.Host.Workspace.RevealConnectionsRowFromSurface("a.md");
                    _ = shell.Editor.Focus();
                    Keyboard.ClearFocus();
                    movesAfterTheReveal = shell.FocusChanges.Count;
                },
                DispatcherPriority.Normal);
        };

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(movesAfterTheReveal is not null, "premise: the newer Reveal never ran");
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        Assert.Contains("a.md", shell.OpensSinceMark);
        Assert.Null(Keyboard.FocusedElement);
        Assert.True(
            shell.FocusChanges.Count == movesAfterTheReveal,
            $"the keys moved after the Reveal: {string.Join(" -> ", shell.FocusChanges.Skip(movesAfterTheReveal!.Value).Select(focus => focus.ToString()))}");
    });

    /// <summary>The deferred-work table, the restore's retirement: a filter
    /// active, a duplicate of the reader's a.md with its publication held,
    /// then a newer Reveal asked from a note header's segment, then the keys
    /// moved into the editor and the keyboard focus cleared. The Reveal ends
    /// at its seat (silent under a filter is an end) and takes no intent, so
    /// only the retirement keeps the duplicate's restore from queueing a
    /// fallback that would land the cleared keys in Files.</summary>
    [Fact]
    public void AnEndedRevealLeavesAHeldDuplicatesRestoreRetired() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        shell.Sidebar.FilterText = "b";
        PumpedDispatcher.PumpUntilDrained(shell.Sidebar.FilterCompletion);
        shell.Host.Settle();
        _ = shell.OpenAndParkKeysOnASegment("park/here.md", "park");
        shell.HoldTreeWork();
        shell.Sidebar.DuplicateSelected();
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "a copy.md")), "premise: the duplicate wrote no copy");
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        Assert.True(shell.Editor.Focus(), "premise: the editor did not take the keys");
        Keyboard.ClearFocus();
        PumpedDispatcher.Drain();
        Assert.Null(Keyboard.FocusedElement);
        Assert.NotNull(FocusManager.GetFocusedElement(shell.Host.Shell));
        shell.Mark();

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Null(Keyboard.FocusedElement);
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Equal("b", shell.Sidebar.FilterText);
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        shell.AssertNeverSeated("docs/n.md");
    });

    /// <summary>The deferred-work table, the stale request: nothing selected,
    /// a filter active, b.md checked and batch-trashed, a newer Reveal asked
    /// during the trash's work from a note header's segment, so the trash's
    /// request at its end is stale; then the keys moved into the editor and
    /// the keyboard focus cleared. The Reveal ends at its seat and takes no
    /// intent, so only the stale request's rejection keeps a restore from
    /// queueing a fallback that would land the cleared keys in Files.</summary>
    [Fact]
    public void AStaleTrashRequestUnderAnEndedRevealLandsNothing() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        Assert.Null(shell.Sidebar.SelectedNode);
        shell.Sidebar.FilterText = "b";
        PumpedDispatcher.PumpUntilDrained(shell.Sidebar.FilterCompletion);
        shell.Host.Settle();
        shell.Row("b.md").IsBatchSelected = true;
        _ = shell.OpenAndParkKeysOnASegment("park/here.md", "park");
        bool revealed = false;
        shell.Sidebar.TrashStagedForTesting = _ => revealed = shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md");
        shell.HoldTreeWork();

        shell.Sidebar.BatchTrashCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => shell.Sidebar.TrashCompletion.IsCompleted), "the trash never finished");
        Assert.True(revealed, "premise: the Reveal was not asked during the trash");
        Assert.False(File.Exists(Path.Combine(shell.Host.Root, "b.md")), "premise: the trash left b.md");
        Assert.True(shell.Editor.Focus(), "premise: the editor did not take the keys");
        Keyboard.ClearFocus();
        PumpedDispatcher.Drain();
        Assert.Null(Keyboard.FocusedElement);
        Assert.NotNull(FocusManager.GetFocusedElement(shell.Host.Shell));
        shell.Mark();

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Null(Keyboard.FocusedElement);
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Equal("b", shell.Sidebar.FilterText);
        shell.AssertNeverSeated("docs/n.md");
    });

    /// <summary>The deferred-work table's Move To finding: a Reveal waiting on
    /// a held folder, then Move To opened on the reader's a.md, the reader's
    /// gesture on the selected row and a newer intent; the folder lists while
    /// the sheet is open. The open ended the Reveal, so it never seats. A
    /// cancel returns the keys to a.md's row with a.md still selected; a
    /// confirm moves a.md, and its moved row seats as before.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("confirm")]
    public void MoveToOpenedWhileARevealWaitsEndsIt(string close) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));

        shell.Sidebar.MoveToCommand.Execute(null);
        PumpedDispatcher.PumpUntilDrained(shell.Sidebar.MoveToCompletion);
        shell.Host.Settle();
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(shell.Sidebar.MoveToSheet);
        Assert.True(PumpedDispatcher.PumpUntil(() => picker.IsReady, TimeSpan.FromSeconds(30)), "premise: the picker did not load its folders");
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Same(picker, shell.Sidebar.MoveToSheet);
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        if (close == "cancel")
        {
            picker.CancelCommand.Execute(null);
            shell.SettleLoads();

            Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
            Assert.Equal("tree row a.md", shell.KeysAt);
        }
        else
        {
            picker.ActivateCommand.Execute(picker.Rows.Single(row => row.Destination == "docs"));
            shell.SettleLoads();

            Assert.True(File.Exists(Path.Combine(shell.Host.Root, "docs", "a.md")), "premise: the move left a.md");
            Assert.Equal("docs/a.md", shell.Sidebar.SelectedNode?.Path);
            Assert.True(shell.Row("docs/a.md").IsSelected, "the moved row's node does not hold the selection");
        }

        shell.AssertNeverSeated("docs/n.md");
    });

    /// <summary>Codex round 9, an open's queued editor landing: the reader
    /// opens a.md from its row, the explicit open that queues the editor's
    /// landing, and a Reveal of the listed b.md is asked before the dispatcher
    /// drains. The Reveal lands on b.md's row and opens b.md as a selection,
    /// which asks for no editor landing of its own. The older landing gives way
    /// to the newer intent, so the keys stay on b.md's row. With nothing after
    /// the open, the landing puts the keys in the editor.</summary>
    [Theory]
    [InlineData("reveal")]
    [InlineData("nothing")]
    public void AnOpensQueuedEditorLandingGivesWayToANewerReveal(string after) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        shell.SelectAndFocusRow("a.md");
        shell.Mark();

        shell.Sidebar.OpenCurrentCommand.Execute(null);
        if (after == "reveal")
        {
            Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("b.md"));
        }

        shell.Host.Settle();

        if (after == "reveal")
        {
            Assert.Equal("tree row b.md", shell.KeysAt);
            shell.AssertSelectedOnBothHalves("b.md");
            Assert.Equal(["a.md", "b.md"], shell.OpensSinceMark);
            Assert.DoesNotContain(shell.FocusChanges, focus => focus is ICSharpCode.AvalonEdit.Editing.TextArea);
        }
        else
        {
            Assert.Equal(["a.md"], shell.OpensSinceMark);
            Assert.True(shell.Editor.IsKeyboardFocusWithin, $"premise: the open's landing did not put the keys in the editor; they are on {shell.KeysAt}");
        }
    });

    /// <summary>Codex round 9, Move To's queued focus return: Move To opened
    /// from the File actions pane's Move to button with the reader's a.md
    /// selected and docs listed. A cancel queues the return to the button; a Reveal of the
    /// listed b.md asked before it runs lands on b.md's row, a newer intent,
    /// and the return gives way: the keys stay on b.md's row. A confirm takes
    /// the move's own number before the sheet closes, so its return still runs
    /// and puts the keys back on the button, for one moved row and for checked
    /// rows; the moved row is selected.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("confirm")]
    [InlineData("confirm checked")]
    public void MoveTosQueuedFocusReturnGivesWayToANewerReveal(string close) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        shell.Row("docs").IsExpanded = true;
        shell.SettleLoads();
        Assert.Contains(shell.Row("docs").Children, child => child.Path == "docs/n.md");
        if (close == "confirm checked")
        {
            shell.Row("a.md").IsBatchSelected = true;
            shell.Row("b.md").IsBatchSelected = true;
        }

        Button moveTo = shell.FileActionsButton("Move to…");
        Assert.True(moveTo.Focus(), "premise: the Move to button refused the keys");
        Invoke(moveTo);
        PumpedDispatcher.PumpUntilDrained(shell.Sidebar.MoveToCompletion);
        shell.Host.Settle();
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(shell.Sidebar.MoveToSheet);
        Assert.True(PumpedDispatcher.PumpUntil(() => picker.IsReady, TimeSpan.FromSeconds(30)), "premise: the picker did not load its folders");
        Assert.False(moveTo.IsKeyboardFocused, "premise: the sheet did not take the keys");
        shell.Mark();

        if (close == "cancel")
        {
            picker.CancelCommand.Execute(null);
            Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("b.md"));
            shell.SettleLoads();

            Assert.Equal("tree row b.md", shell.KeysAt);
            shell.AssertSelectedOnBothHalves("b.md");
            Assert.DoesNotContain(moveTo, shell.FocusChanges);
            return;
        }

        shell.HoldTreeWork();
        picker.ActivateCommand.Execute(picker.Rows.Single(row => row.Destination == "docs"));
        PumpedDispatcher.Drain();
        Assert.True(moveTo.IsKeyboardFocused, $"the move's focus return did not run; the keys are on {shell.KeysAt}");
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "docs", "a.md")), "premise: the move left a.md");
        if (close == "confirm")
        {
            Assert.Equal("docs/a.md", shell.Sidebar.SelectedNode?.Path);
        }
        else
        {
            Assert.True(File.Exists(Path.Combine(shell.Host.Root, "docs", "b.md")), "premise: the move left b.md");
        }

        Assert.True(moveTo.IsKeyboardFocused, $"the keys left the button after the move's return; they are on {shell.KeysAt}");
    });

    /// <summary>Plan 47 CB-46 (#2092), found on the way in 46-49a: Move To opened from the
    /// editor (FilesSidebarViewModel.OpenMoveTo, which the chord, the File actions button
    /// and the palette row all run) with the keys then on its filter box.
    /// The reader's cancel (Escape runs the same command) queues the return to the editor.
    /// A Reveal of docs/n.md asked before that return runs waits for docs' held load: it
    /// takes an intent at the gesture but moves no keys, so the return puts the keys back
    /// in the editor, not on the collapsed sheet or the window. The load's late seat then
    /// selects docs/n.md and leaves the keys in the editor. A Reveal that lands on its row
    /// still wins over the return: MoveTosQueuedFocusReturnGivesWayToANewerReveal's
    /// cancel row. The window's own focus is cleared before the cancel, as an opener that
    /// went away under the sheet leaves it, so WPF's re-evaluation of the closed filter box
    /// hands the keys to the window and no further, and only the return can land
    /// them.</summary>
    [Fact]
    public void MoveTosQueuedFocusReturnLandsPastARevealStillWaitingForItsFolder() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Sidebar.SelectedNode = shell.Row("a.md");
        shell.OpenAndParkKeysInTheEditor();
        UIElement editor = shell.Editor;
        Assert.True(editor.IsKeyboardFocusWithin, $"premise: the keys are on {shell.KeysAt}, not in the editor");
        Assert.True(shell.Sidebar.SelectedNode is not null, "premise: no row is selected for Move To to move");

        shell.Sidebar.OpenMoveTo();
        PumpedDispatcher.PumpUntilDrained(shell.Sidebar.MoveToCompletion);
        shell.Host.Settle();
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(shell.Sidebar.MoveToSheet);
        Assert.True(PumpedDispatcher.PumpUntil(() => picker.IsReady, TimeSpan.FromSeconds(30)), "premise: the picker did not load its folders");
        TextBox filter = shell.Host.Shell.MoveToFilterTextBox;
        _ = filter.Focus();
        Assert.True(filter.IsKeyboardFocused, $"premise: Move To's filter box did not take the keys; they are on {shell.KeysAt}");
        Assert.DoesNotContain(shell.Row("docs").Children, child => child.Path == "docs/n.md");

        shell.HoldTreeWork();
        shell.Mark();
        FocusManager.SetFocusedElement(shell.Host.Shell, null);
        Assert.True(filter.IsKeyboardFocused, $"premise: clearing the window's focus moved the keys to {shell.KeysAt}");
        Assert.Null(FocusManager.GetFocusedElement(shell.Host.Shell));
        picker.CancelCommand.Execute(null);
        Assert.Null(shell.Sidebar.MoveToSheet);
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        Assert.False(shell.Host.Shell.FilesTree.IsKeyboardFocusWithin, $"premise: the waiting Reveal landed the keys on {shell.KeysAt}");

        PumpedDispatcher.Drain();
        Assert.True(editor.IsKeyboardFocusWithin, $"Move To's return gave way to a Reveal still waiting for its folder; the keys are on {shell.KeysAt}");

        shell.ReleaseTreeWork();
        shell.SettleLoads();
        shell.AssertSelectedOnBothHalves("docs/n.md");
        Assert.True(editor.IsKeyboardFocusWithin, $"the Reveal's late seat took the keys from the editor to {shell.KeysAt}");
    });

    /// <summary>Plan 47 CB-46 (#2092), Settings' queued focus return: the keys in
    /// park/here.md's editor, Settings opened and closed. The close queues the return
    /// to the editor. A click on the note header's folder segment that waited behind
    /// the close runs first: its Reveal of park lands on park's row, a newer intent,
    /// and the return gives way, so the keys stay on park's row. With nothing after
    /// the close, the return puts the keys back in the editor. A newer intent that moves
    /// no keys does not count (Codex round 1 on 46-49a): a late Reveal's silent seat
    /// between the close and the return ("late seat"), and a Reveal asked there that
    /// waits for its folder ("waiting reveal"), leave the return to put the keys back in
    /// the editor, not on the closed sheet.</summary>
    [Theory]
    [InlineData("reveal")]
    [InlineData("nothing")]
    [InlineData("late seat")]
    [InlineData("waiting reveal")]
    public void SettingsCloseRestoreGivesWayToANewerReveal(string after) => StaThread.RunPumped(() =>
        AssertACloseRestoreGivesWayToANewerReveal(
            ModalSurface.Settings,
            open: static shell => shell.Host.Lifecycle.OpenSettingsCommand.Execute(null),
            close: static shell => shell.Host.Lifecycle.CloseSettings(),
            control: static window => window.SettingsCloseButton,
            after));

    /// <summary>Plan 47 CB-46 (#2092), the property sheets' queued focus return (Add
    /// Property, Bulk Rename), as Settings'.</summary>
    [Theory]
    [InlineData("add property", "reveal")]
    [InlineData("add property", "nothing")]
    [InlineData("add property", "late seat")]
    [InlineData("add property", "waiting reveal")]
    [InlineData("bulk rename", "reveal")]
    [InlineData("bulk rename", "nothing")]
    [InlineData("bulk rename", "late seat")]
    [InlineData("bulk rename", "waiting reveal")]
    public void APropertySheetsCloseRestoreGivesWayToANewerReveal(string sheet, string after) => StaThread.RunPumped(() =>
    {
        bool add = sheet == "add property";
        AssertACloseRestoreGivesWayToANewerReveal(
            add ? ModalSurface.AddProperty : ModalSurface.BulkRename,
            open: shell => (add ? shell.Host.Workspace.OpenAddPropertySheetCommand : shell.Host.Workspace.OpenBulkRenameSheetCommand).Execute(null),
            close: shell => (add ? shell.Host.Workspace.CloseAddPropertySheetCommand : shell.Host.Workspace.CloseBulkRenameSheetCommand).Execute(null),
            control: window => add ? window.AddPropertyKeyTextBox : window.BulkRenameOldKeyTextBox,
            after);
    });

    /// <summary>Plan 47 CB-46 (#2092), the Bases overlays' queued focus return (the
    /// query builder, the dashboard editor), as Settings'.</summary>
    [Theory]
    [InlineData("query builder", "reveal")]
    [InlineData("query builder", "nothing")]
    [InlineData("query builder", "late seat")]
    [InlineData("query builder", "waiting reveal")]
    [InlineData("dashboard editor", "reveal")]
    [InlineData("dashboard editor", "nothing")]
    [InlineData("dashboard editor", "late seat")]
    [InlineData("dashboard editor", "waiting reveal")]
    public void ABasesOverlaysCloseRestoreGivesWayToANewerReveal(string sheet, string after) => StaThread.RunPumped(() =>
    {
        bool builder = sheet == "query builder";
        AssertACloseRestoreGivesWayToANewerReveal(
            builder ? ModalSurface.BaseQueryBuilder : ModalSurface.DashboardEditor,
            open: shell =>
            {
                if (builder)
                {
                    shell.Host.Workspace.BasesNewQueryCommand.Execute(null);
                }
                else
                {
                    shell.Host.Workspace.OpenDashboardEditor(null);
                }
            },
            close: shell =>
            {
                if (builder)
                {
                    shell.Host.Workspace.CloseQueryBuilder();
                }
                else
                {
                    shell.Host.Workspace.CloseDashboardEditor();
                }
            },
            control: window => builder ? window.BuilderCombinatorBox : (UIElement)window.DashboardEditorNameBox,
            after);
    });

    /// <summary>Plan 47 CB-46 (#2092), the citation sheets' queued focus return (the details
    /// of a bibliography entry, the citation summary, Files citing), as Settings'. The details
    /// and Files citing take the element that holds the keys as their return, as the
    /// Bibliography leaf's Enter and its Files Citing action take it, and the summary saves it
    /// as it opens: here, the editor.</summary>
    [Theory]
    [InlineData("details", "reveal")]
    [InlineData("details", "nothing")]
    [InlineData("details", "late seat")]
    [InlineData("details", "waiting reveal")]
    [InlineData("summary", "reveal")]
    [InlineData("summary", "nothing")]
    [InlineData("summary", "late seat")]
    [InlineData("summary", "waiting reveal")]
    [InlineData("files citing", "reveal")]
    [InlineData("files citing", "nothing")]
    [InlineData("files citing", "late seat")]
    [InlineData("files citing", "waiting reveal")]
    public void ACitationSheetsCloseRestoreGivesWayToANewerReveal(string sheet, string after) => StaThread.RunPumped(() =>
    {
        ModalSurface surface = sheet switch
        {
            "details" => ModalSurface.CitationDetails,
            "summary" => ModalSurface.CitationSummary,
            _ => ModalSurface.FilesCiting,
        };
        AssertACloseRestoreGivesWayToANewerReveal(
            surface,
            open: shell =>
            {
                shell.LoadTheCitationSources();
                Assert.True(shell.Editor.IsKeyboardFocusWithin, $"premise: loading the citation sources moved the keys to {shell.KeysAt}");
                WorkspaceViewModel workspace = shell.Host.Workspace;
                switch (surface)
                {
                    case ModalSurface.CitationDetails:
                        workspace.OpenEntryDetails(workspace.Bibliography.Entries[0].Entry, Keyboard.FocusedElement);
                        break;
                    case ModalSurface.CitationSummary:
                        workspace.OpenCitationSummaryCommand.Execute(null);
                        break;
                    default:
                        workspace.OpenFilesCiting("knuth1984", Keyboard.FocusedElement);
                        break;
                }
            },
            close: shell =>
            {
                WorkspaceViewModel workspace = shell.Host.Workspace;
                (surface switch
                {
                    ModalSurface.CitationDetails => workspace.CloseCitationDetailsCommand,
                    ModalSurface.CitationSummary => workspace.CloseCitationSummaryCommand,
                    _ => workspace.CloseFilesCitingCommand,
                }).Execute(null);
            },
            control: window => surface switch
            {
                ModalSurface.CitationDetails => window.CitationDetailsCloseButton,
                ModalSurface.CitationSummary => window.CitationSummaryDismissButton,
                _ => window.FilesCitingCloseButton,
            },
            after,
            RevealShell.CitationSources);
    });

    /// <summary>Plan 47 CB-46 (#2092), Quick Open's queued focus return, as Settings'.
    /// "dismiss" closes it as Escape and its Close button do; the return puts the keys back
    /// in the editor. "open" commits park/here.md, the note already in the editor, as Enter
    /// does. The open is asked and answered in the commit's own turn, before the close reads
    /// the number, so an intent it takes never makes the committed return give way. An open
    /// from elsewhere ends a Reveal still waiting, so "open" has no "late seat" row.</summary>
    [Theory]
    [InlineData("dismiss", "reveal")]
    [InlineData("dismiss", "nothing")]
    [InlineData("dismiss", "late seat")]
    [InlineData("dismiss", "waiting reveal")]
    [InlineData("open", "reveal")]
    [InlineData("open", "nothing")]
    [InlineData("open", "waiting reveal")]
    public void QuickOpensCloseRestoreGivesWayToANewerReveal(string close, string after) => StaThread.RunPumped(() =>
        AssertACloseRestoreGivesWayToANewerReveal(
            ModalSurface.QuickOpen,
            open: static shell =>
            {
                QuickSwitcherViewModel switcher = shell.QuickOpen;
                switcher.Open();
                Assert.True(
                    PumpedDispatcher.PumpUntil(
                        () => !switcher.IsRanking && switcher.Results.Any(row => row.Path == "park/here.md"),
                        TimeSpan.FromSeconds(15)),
                    "premise: Quick Open never listed park/here.md");
            },
            close: shell =>
            {
                QuickSwitcherViewModel switcher = shell.QuickOpen;
                if (close == "open")
                {
                    switcher.SelectedRow = switcher.Results.First(row => row.Path == "park/here.md");
                    switcher.OpenSelected(WorkspaceOpenTarget.CurrentTab);
                }
                else
                {
                    switcher.DismissByTheReader();
                }
            },
            control: static window => window.QuickSwitcherSearchTextBox,
            after));

    /// <summary>Plan 47 CB-46 (#2092): Quick Open's committed return after an open whose
    /// unsaved prompt saves. park/here.md has unsaved changes and Quick Open commits b.md
    /// into its tab. The prompt's answer is Save, and the save's write is held on the tab's
    /// save worker (<c>WorkspaceTabViewModel.SaveWriteHookForTests</c>, with
    /// <see cref="Parks.Bound"/>) while its pumped wait runs with the window enabled. By
    /// <paramref name="during"/>, the note header's folder segment's Reveal of park runs
    /// inside that wait and lands on park's row in its own turn, or nothing does. Then the
    /// write goes on, or the hook throws and the save fails (<paramref name="save"/>).
    /// <list type="bullet">
    /// <item>A failed save refuses the open, which takes no intent of its own. The Reveal is
    /// the reader's newer gesture, and the return leaves the keys on park's row. With nothing
    /// during the save, the return puts the keys back in park/here.md's editor.</item>
    /// <item>A save that goes on opens b.md, whose own editor landing is queued after the
    /// Reveal, and the keys end in b.md's editor, after a Reveal or not (CB-39).</item>
    /// </list></summary>
    [Theory]
    [InlineData("fails", "reveal")]
    [InlineData("fails", "nothing")]
    [InlineData("succeeds", "reveal")]
    [InlineData("succeeds", "nothing")]
    public void QuickOpensCommittedReturnGivesWayToAGestureMadeDuringItsOpensSave(string save, string during) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        shell.OpenAndParkKeysInTheEditor();
        WorkspaceTabViewModel park = Assert.IsType<WorkspaceTabViewModel>(shell.Host.Workspace.ActiveGroup.ActiveTab);
        MoveInTheEditor((ICSharpCode.AvalonEdit.Editing.TextArea)shell.EditorOf("park/here.md"), "typing");
        Assert.True(park.IsDirty, "premise: typing left park/here.md without unsaved changes");
        QuickSwitcherViewModel switcher = shell.QuickOpen;
        switcher.Open();
        switcher.Query = "b.md";
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => !switcher.IsRanking && switcher.Results.Any(row => row.Path == "b.md"),
                TimeSpan.FromSeconds(15)),
            "premise: Quick Open never listed b.md");
        shell.Host.Settle();
        Assert.Equal(ModalSurface.QuickOpen, shell.Host.Shell.OpenModalSurface);
        Assert.False(shell.EditorOf("park/here.md").IsKeyboardFocusWithin, "premise: Quick Open left the keys in the editor");
        using var parked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        park.SaveWriteHookForTests = () =>
        {
            parked.Set();
            _ = release.Wait(Parks.Bound);
            if (save == "fails")
            {
                throw new InvalidOperationException("the held save's write is refused");
            }
        };
        int asked = 0;
        bool heldInTheSave = false;
        bool revealed = false;
        string keysAfterTheReveal = "";
        shell.NavigationDecision = (_, _) =>
        {
            if (++asked > 1)
            {
                return WorkspaceDirtyNavigationDecision.Cancel;
            }

            // Runs inside the save's pumped wait, while the write is held.
            _ = shell.Host.Shell.Dispatcher.InvokeAsync(() =>
            {
                heldInTheSave = PumpedDispatcher.PumpUntil(() => parked.IsSet, TimeSpan.FromSeconds(15));
                if (heldInTheSave && during == "reveal")
                {
                    revealed = shell.Host.Workspace.RevealFolderFromHeader("park");
                    keysAfterTheReveal = shell.KeysAt;
                }

                release.Set();
            });
            return WorkspaceDirtyNavigationDecision.Save;
        };
        try
        {
            switcher.SelectedRow = switcher.Results.First(row => row.Path == "b.md");
            switcher.OpenSelected(WorkspaceOpenTarget.CurrentTab);
            shell.SettleLoads();
        }
        finally
        {
            release.Set();
            park.SaveWriteHookForTests = null;
        }

        Assert.Equal(1, asked);
        Assert.True(heldInTheSave, "premise: the save's write never reached its hold");
        if (during == "reveal")
        {
            Assert.True(revealed, "premise: the Reveal was refused");
            Assert.True(keysAfterTheReveal == "tree row park", $"premise: the Reveal did not land on park's row in its own turn; the keys were on {keysAfterTheReveal}");
        }

        if (save == "succeeds")
        {
            Assert.Equal("b.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
            Assert.True(shell.EditorOf("b.md").IsKeyboardFocusWithin, $"the open did not put the keys in b.md's editor; they are on {shell.KeysAt}");
            return;
        }

        Assert.Equal("park/here.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        if (during == "reveal")
        {
            Assert.Equal("tree row park", shell.KeysAt);
            shell.AssertSelectedOnBothHalves("park");
            return;
        }

        Assert.True(shell.EditorOf("park/here.md").IsKeyboardFocusWithin, $"Quick Open's return did not put the keys back in park/here.md's editor; they are on {shell.KeysAt}");
    });

    /// <summary>Plan 47 CB-46 (#2092): Quick Open's committed return keeps its own close when
    /// Quick Open opens and closes during the open's save. park/here.md has unsaved changes and
    /// Quick Open commits b.md into its tab. The prompt's answer is Save, and the save's write
    /// is held on the tab's save worker (<c>WorkspaceTabViewModel.SaveWriteHookForTests</c>,
    /// with <see cref="Parks.Bound"/>) while its pumped wait runs with the window enabled.
    /// Inside that wait the reader opens Quick Open again and dismisses it, and that session's
    /// return runs. By <paramref name="after"/>, the note header's folder segment's Reveal of
    /// park then lands on park's row, or nothing does. Then the hook throws, the save fails,
    /// and the open is refused.
    /// <list type="bullet">
    /// <item>"reveal": the commit's return gives way to the newer session and to the Reveal,
    /// and the keys stay on park's row.</item>
    /// <item>"nothing": the keys end in park/here.md's editor.</item>
    /// </list></summary>
    [Theory]
    [InlineData("reveal")]
    [InlineData("nothing")]
    public void QuickOpensCommittedReturnKeepsItsOwnCloseWhenQuickOpenOpensAndClosesDuringTheOpensSave(string after) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        shell.OpenAndParkKeysInTheEditor();
        WorkspaceTabViewModel park = Assert.IsType<WorkspaceTabViewModel>(shell.Host.Workspace.ActiveGroup.ActiveTab);
        MoveInTheEditor((ICSharpCode.AvalonEdit.Editing.TextArea)shell.EditorOf("park/here.md"), "typing");
        Assert.True(park.IsDirty, "premise: typing left park/here.md without unsaved changes");
        QuickSwitcherViewModel switcher = shell.QuickOpen;
        switcher.Open();
        switcher.Query = "b.md";
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => !switcher.IsRanking && switcher.Results.Any(row => row.Path == "b.md"),
                TimeSpan.FromSeconds(15)),
            "premise: Quick Open never listed b.md");
        shell.Host.Settle();
        Assert.Equal(ModalSurface.QuickOpen, shell.Host.Shell.OpenModalSurface);
        using var parked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        park.SaveWriteHookForTests = () =>
        {
            parked.Set();
            _ = release.Wait(Parks.Bound);
            throw new InvalidOperationException("the held save's write is refused");
        };
        int asked = 0;
        bool heldInTheSave = false;
        bool reopened = false;
        bool revealed = false;
        string keysAfterTheSecondReturn = "";
        string keysAfterTheReveal = "";
        shell.NavigationDecision = (_, _) =>
        {
            if (++asked > 1)
            {
                return WorkspaceDirtyNavigationDecision.Cancel;
            }

            // Runs inside the save's pumped wait, while the write is held.
            _ = shell.Host.Shell.Dispatcher.InvokeAsync(() =>
            {
                heldInTheSave = PumpedDispatcher.PumpUntil(() => parked.IsSet, TimeSpan.FromSeconds(15));
                if (heldInTheSave)
                {
                    switcher.Open();
                    reopened = shell.Host.Shell.OpenModalSurface == ModalSurface.QuickOpen;
                    switcher.DismissByTheReader();
                    shell.Host.Settle();
                    keysAfterTheSecondReturn = shell.KeysAt;
                    if (after == "reveal")
                    {
                        revealed = shell.Host.Workspace.RevealFolderFromHeader("park");
                        keysAfterTheReveal = shell.KeysAt;
                    }
                }

                release.Set();
            });
            return WorkspaceDirtyNavigationDecision.Save;
        };
        try
        {
            switcher.SelectedRow = switcher.Results.First(row => row.Path == "b.md");
            switcher.OpenSelected(WorkspaceOpenTarget.CurrentTab);
            shell.SettleLoads();
        }
        finally
        {
            release.Set();
            park.SaveWriteHookForTests = null;
        }

        Assert.Equal(1, asked);
        Assert.True(heldInTheSave, "premise: the save's write never reached its hold");
        Assert.True(reopened, "premise: Quick Open did not open again inside the save");
        Assert.Equal("park/here.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        if (after == "reveal")
        {
            Assert.True(revealed, "premise: the Reveal was refused");
            Assert.True(keysAfterTheReveal == "tree row park", $"premise: the Reveal did not land on park's row in its own turn; the keys were on {keysAfterTheReveal}");
            Assert.Equal("tree row park", shell.KeysAt);
            shell.AssertSelectedOnBothHalves("park");
            return;
        }

        Assert.True(
            shell.EditorOf("park/here.md").IsKeyboardFocusWithin,
            $"the keys did not end in park/here.md's editor; they are on {shell.KeysAt}, and the second session's return left them on {keysAfterTheSecondReturn}");
    });

    /// <summary>Plan 47 CB-46 (#2092): the keys in park/here.md's editor, then
    /// <paramref name="surface"/> opened by <paramref name="open"/> and closed by
    /// <paramref name="close"/>, which queues the return to the editor. Then, by
    /// <paramref name="after"/>:
    /// <list type="bullet">
    /// <item>"reveal": the note header's folder segment's Reveal of park (its click's
    /// whole body) runs after the close and before the queued return, as a click already
    /// waiting when the close ran does. It lands on park's row in its own turn, and the
    /// keys stay there.</item>
    /// <item>"nothing": the return puts the keys back in the editor.</item>
    /// <item>"late seat" (Codex round 1 on 46-49a): a Reveal of docs/n.md asked before the
    /// surface opened waits for docs' held load. The surface closes with the keys on
    /// <paramref name="control"/>, one of its own controls, and the load publishes at
    /// Normal priority between the close and the return. Its seat finds the keys on the
    /// closed surface, selects docs/n.md silently and takes an intent, but moves no keys:
    /// the return puts them back in the editor.</item>
    /// <item>"waiting reveal": the surface closes with the keys on
    /// <paramref name="control"/>, and a Reveal of docs/n.md asked before the return
    /// waits for docs' held load. It takes an intent but moves no keys: the return puts
    /// them back in the editor, and the load's late seat then selects docs/n.md without
    /// taking them.</item>
    /// </list>
    /// In every row but "reveal" the window's own focus is cleared once
    /// <paramref name="control"/> holds the keys, as an opener that went away under the
    /// surface (a Queries row its builder's save rebuilt) leaves it. WPF's re-evaluation of
    /// the closed control then hands the keys to the window and no further, so only the
    /// return can put them back in the editor. <paramref name="vault"/> adds files to the
    /// shell's vault.</summary>
    private static void AssertACloseRestoreGivesWayToANewerReveal(
        ModalSurface surface,
        Action<RevealShell> open,
        Action<RevealShell> close,
        Func<MainWindow, UIElement> control,
        string after,
        (string Path, string Text)[]? vault = null)
    {
        bool heldLoad = after is "late seat" or "waiting reveal";
        using var shell = new RevealShell(heldLoad, vault ?? []);
        shell.OpenAndParkKeysInTheEditor();
        UIElement editor = shell.Editor;
        Assert.True(editor.IsKeyboardFocusWithin, $"premise: the keys are on {shell.KeysAt}, not in the editor");
        if (after == "late seat")
        {
            shell.HoldTreeWork();
            Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
            Assert.True(editor.IsKeyboardFocusWithin, $"premise: the waiting Reveal moved the keys to {shell.KeysAt}");
        }

        open(shell);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => shell.Host.Shell.OpenModalSurface == surface, TimeSpan.FromSeconds(15)),
            $"premise: {surface} never opened (the open surface is {shell.Host.Shell.OpenModalSurface?.ToString() ?? "none"})");
        shell.Host.Settle();
        Assert.Equal(surface, shell.Host.Shell.OpenModalSurface);
        Assert.False(editor.IsKeyboardFocusWithin, $"premise: {surface} left the keys in the editor");
        if (after != "reveal")
        {
            UIElement inside = control(shell.Host.Shell);
            _ = inside.Focus();
            Assert.True(inside.IsKeyboardFocusWithin, $"premise: {surface}'s control did not take the keys; they are on {shell.KeysAt}");
        }

        if (after == "waiting reveal")
        {
            shell.HoldTreeWork();
        }

        shell.Mark();
        if (after != "reveal")
        {
            FocusManager.SetFocusedElement(shell.Host.Shell, null);
            Assert.True(control(shell.Host.Shell).IsKeyboardFocusWithin, $"premise: clearing the window's focus moved the keys to {shell.KeysAt}");
            Assert.Null(FocusManager.GetFocusedElement(shell.Host.Shell));
        }

        close(shell);
        Assert.Null(shell.Host.Shell.OpenModalSurface);
        if (after == "reveal")
        {
            Assert.True(shell.Host.Workspace.RevealFolderFromHeader("park"));
            Assert.True(shell.KeysAt == "tree row park", $"premise: the Reveal did not land on park's row in its own turn; the keys are on {shell.KeysAt}");
        }
        else if (after == "late seat")
        {
            shell.ReleaseTreeWorkUntilItsPublicationIsQueued();
        }
        else if (after == "waiting reveal")
        {
            Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
            Assert.False(shell.Host.Shell.FilesTree.IsKeyboardFocusWithin, $"premise: the waiting Reveal landed the keys on {shell.KeysAt}");
            PumpedDispatcher.Drain();
            Assert.True(editor.IsKeyboardFocusWithin, $"{surface}'s return gave way to a Reveal still waiting for its folder; the keys are on {shell.KeysAt}");
            shell.ReleaseTreeWork();
            shell.SettleLoads();
            shell.AssertSelectedOnBothHalves("docs/n.md");
            Assert.True(editor.IsKeyboardFocusWithin, $"the Reveal's late seat took the keys from the editor to {shell.KeysAt}");
            return;
        }

        shell.SettleLoads();

        if (after == "reveal")
        {
            Assert.Equal("tree row park", shell.KeysAt);
            shell.AssertSelectedOnBothHalves("park");
            Assert.DoesNotContain(shell.FocusChanges, focus => focus is ICSharpCode.AvalonEdit.Editing.TextArea);
            return;
        }

        if (after == "late seat")
        {
            shell.AssertSelectedOnBothHalves("docs/n.md");
            Assert.DoesNotContain(shell.FocusChanges, focus => focus is TreeViewItem);
        }

        Assert.True(editor.IsKeyboardFocusWithin, $"{surface}'s return did not put the keys back in the editor; they are on {shell.KeysAt}");
    }

    /// <summary>The red team's item 1: New note arms the rename of the note it
    /// creates and opens it, its publication held. The keys go to the Files
    /// filter field; then the reader opens park/here.md as Quick Open opens a
    /// note (the workspace's open). That open is the reader's newer gesture and
    /// drops the arm: the publication selects no created row and opens no tab
    /// over the reader's note, the name field does not take the keys, and the
    /// open's own landing moves them from the filter field into its
    /// editor.</summary>
    [Fact]
    public void AnOpenFromElsewhereDropsACreatesRenameArm() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        shell.HoldTreeWork();
        shell.Sidebar.CreateNoteCommand.Execute(null);
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "Untitled.md")), "premise: New note wrote no note");
        PumpedDispatcher.Drain();
        Assert.True(shell.Host.Shell.SidebarFilterTextBox.Focus(), "premise: the filter field refused the keys");

        shell.Host.Workspace.OpenPath("park/here.md");
        PumpedDispatcher.Drain();
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Equal("park/here.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.NotEqual("Untitled.md", shell.Sidebar.SelectedNode?.Path);
        Assert.False(shell.Host.Shell.SidebarMutationNameTextBox.IsKeyboardFocused, "the create's publication put the keys in the name field");
        Assert.True(shell.EditorOf("park/here.md").IsKeyboardFocusWithin, $"the open's own landing did not put the keys in its editor; they are on {shell.KeysAt}");
    });

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094): as in the fact above, New note arms
    /// the rename of the note it creates and opens it, its publication held, and the
    /// reader types in it. The reader opens park/here.md as Quick Open opens a note,
    /// and the open meets the unsaved prompt, under whose modal loop the create's
    /// publication lands. The reader saves, or leaves the changes. The open is the
    /// reader's newer gesture, asked before the prompt: the publication selects no
    /// created row, says no "Selected:" and opens nothing under the prompt, the name
    /// field does not take the keys, and the open lands them in park/here.md's
    /// editor.</summary>
    [Theory]
    [InlineData("save")]
    [InlineData("discard")]
    public void AnOpenThatMeetsTheUnsavedPromptDropsACreatesRenameArm(string answer) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.CreateANoteAndTypeInItWhileItsPublicationIsHeld();
        int asked = 0;
        shell.NavigationDecision = (_, _) =>
        {
            if (++asked == 1)
            {
                shell.PublishTheHeldTreeWorkUnderAModalLoop();
            }

            return answer == "save" ? WorkspaceDirtyNavigationDecision.Save : WorkspaceDirtyNavigationDecision.Discard;
        };
        shell.Mark();

        shell.Host.Workspace.OpenPath("park/here.md");
        shell.SettleLoads();

        Assert.True(asked > 0, "premise: the open did not meet the unsaved prompt");
        Assert.Equal("park/here.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        shell.AssertNeverSeated("Untitled.md");
        Assert.NotEqual("Untitled.md", shell.Sidebar.MutationName);
        Assert.False(shell.Host.Shell.SidebarMutationNameTextBox.IsKeyboardFocused, "the create's publication put the keys in the name field");
        Assert.True(shell.EditorOf("park/here.md").IsKeyboardFocusWithin, $"the open did not land the keys in its editor; they are on {shell.KeysAt}");
    });

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094), the lead's ruling (b): as in the
    /// fact above, but the reader cancels the prompt and stays on Untitled.md. The
    /// publication that lands under the prompt selects nothing there. Once the prompt
    /// is answered, the create's rename hand-off runs as it would with no open asked:
    /// Untitled.md is selected, "Selected: Untitled.md" is said once, and the name
    /// field takes the keys.</summary>
    [Fact]
    public void AnOpenCancelledAtTheUnsavedPromptKeepsACreatesRenameHandOff() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.CreateANoteAndTypeInItWhileItsPublicationIsHeld();
        int asked = 0;
        string? selectedUnderThePrompt = null;
        int linesUnderThePrompt = 0;
        shell.NavigationDecision = (_, _) =>
        {
            if (++asked == 1)
            {
                shell.PublishTheHeldTreeWorkUnderAModalLoop();
                selectedUnderThePrompt = shell.Sidebar.SelectedNode?.Path;
                linesUnderThePrompt = shell.SelectedLinesSinceMark("Untitled.md");
            }

            return WorkspaceDirtyNavigationDecision.Cancel;
        };
        shell.Mark();

        shell.Host.Workspace.OpenPath("park/here.md");
        shell.SettleLoads();

        Assert.True(asked > 0, "premise: the open did not meet the unsaved prompt");
        Assert.Equal("Untitled.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.NotEqual("Untitled.md", selectedUnderThePrompt);
        Assert.Equal(0, linesUnderThePrompt);
        shell.AssertSelectedOnBothHalves("Untitled.md");
        Assert.Equal(1, shell.SelectedLinesSinceMark("Untitled.md"));
        Assert.True(shell.Host.Shell.SidebarMutationNameTextBox.IsKeyboardFocused, $"the rename hand-off did not put the keys in the name field; they are on {shell.KeysAt}");
    });

    /// <summary>Plan 47 CB-46 PR 46-21a (#1988), red team finding 1: as in the fact
    /// above, and the reader has also pressed Ctrl+Shift+J on Untitled.md while its
    /// citations load. Under the prompt's modal loop the load publishes and the
    /// create's publication lands. The reader cancels. The create's rename hand-off
    /// runs at the answer and queues the name field's focus; the parked press is
    /// answered at the open's end, and the summary sheet opens and takes the keys.
    /// The queued focus finds the sheet open and leaves the keys in it.</summary>
    [Fact]
    public void ACreatesRenameHandOffLeavesTheKeysInACitationSummaryAnsweredAtTheSamePrompt() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.CreateANoteAndTypeInItWhileItsPublicationIsHeld();
        WorkspaceViewModel workspace = shell.Host.Workspace;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => workspace.Citations.Path == "Untitled.md" && !workspace.Citations.IsLoading),
            "premise: Untitled.md's citations never loaded");
        using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);
        workspace.Citations.Refresh();
        held.WaitUntilEntered();
        workspace.OpenCitationSummary();
        Assert.Null(workspace.CitationSummary);
        int asked = 0;
        bool sheetUnderThePrompt = false;
        shell.NavigationDecision = (_, _) =>
        {
            if (++asked == 1)
            {
                ComponentDispatcher.PushModal();
                try
                {
                    held.Release();
                    Assert.True(
                        PumpedDispatcher.PumpUntil(() => !workspace.Citations.IsLoading),
                        "premise: the held citations load never published");
                    shell.PublishTheHeldTreeWorkUnderAModalLoop();
                    sheetUnderThePrompt = workspace.CitationSummary is not null;
                }
                finally
                {
                    ComponentDispatcher.PopModal();
                }
            }

            return WorkspaceDirtyNavigationDecision.Cancel;
        };
        shell.Mark();

        workspace.OpenPath("park/here.md");
        shell.SettleLoads();
        held.AssertHeldUntilReleased();

        Assert.True(asked > 0, "premise: the open did not meet the unsaved prompt");
        Assert.Equal("Untitled.md", workspace.ActiveGroup.ActiveTab?.Path);
        Assert.False(sheetUnderThePrompt, "premise: the citation summary opened under the prompt");
        Assert.Equal("Untitled.md", shell.Sidebar.SelectedNode?.Path);
        Assert.NotNull(workspace.CitationSummary);
        Assert.False(shell.Host.Shell.SidebarMutationNameTextBox.IsKeyboardFocused, "the rename hand-off took the keys out of the citation summary");
        Assert.True(shell.Host.Shell.CitationSummaryOverlay.IsKeyboardFocusWithin, $"the keys are not in the citation summary; they are on {shell.KeysAt}");
    });

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094): a mutation's named row waits for the
    /// answer of an open from elsewhere, as a create's rename arm does. park/here.md
    /// has unsaved changes and a.md is selected in Files; Duplicate copies a.md, its
    /// publication held, and asks for the copy's row. The reader opens b.md as Quick
    /// Open opens a note, the open meets the unsaved prompt, and the duplicate's
    /// publication lands under the prompt's modal loop. Leaving the changes opens
    /// b.md, and the copy's row is never selected. Cancelling keeps the reader on
    /// park/here.md, and the copy's row is selected once the prompt is answered, not
    /// under it.</summary>
    [Theory]
    [InlineData("discard")]
    [InlineData("cancel")]
    public void AnOpenThatMeetsTheUnsavedPromptHoldsAMutationsNamedRowForItsAnswer(string answer) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.OpenAndParkKeysInTheEditor();
        WorkspaceTabViewModel park = Assert.IsType<WorkspaceTabViewModel>(shell.Host.Workspace.ActiveGroup.ActiveTab);
        MoveInTheEditor((ICSharpCode.AvalonEdit.Editing.TextArea)shell.EditorOf("park/here.md"), "typing");
        Assert.True(park.IsDirty, "premise: typing left park/here.md without unsaved changes");
        shell.SelectAndFocusRow("a.md");
        shell.Host.Workspace.ActiveGroup.ActiveTab = park;
        shell.Host.Settle();
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        shell.HoldTreeWork();
        shell.Sidebar.DuplicateCommand.Execute(null);
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "a copy.md")), "premise: Duplicate did not copy a.md");
        int asked = 0;
        bool copySelectedUnderThePrompt = false;
        shell.NavigationDecision = (_, _) =>
        {
            if (++asked == 1)
            {
                shell.PublishTheHeldTreeWorkUnderAModalLoop();
                copySelectedUnderThePrompt = shell.Sidebar.SelectedNode?.Path == "a copy.md";
            }

            return answer == "cancel" ? WorkspaceDirtyNavigationDecision.Cancel : WorkspaceDirtyNavigationDecision.Discard;
        };
        shell.Mark();

        shell.Host.Workspace.OpenPath("b.md");
        shell.SettleLoads();

        Assert.True(asked > 0, "premise: the open did not meet the unsaved prompt");
        Assert.False(copySelectedUnderThePrompt, "the duplicate's publication selected the copy's row under the prompt");
        if (answer == "cancel")
        {
            Assert.Equal("park/here.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
            Assert.Equal("a copy.md", shell.Sidebar.SelectedNode?.Path);
            return;
        }

        Assert.Equal("b.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        shell.AssertNeverSeated("a copy.md");
    });

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094), Codex round 1: a row held for an
    /// open's answer belongs to the intent that held it. As in the facts above, New
    /// note arms the rename of the note it creates and opens it, its publication
    /// held, and the reader types in it. The reader opens park/here.md as Quick Open
    /// opens a note, the open meets the unsaved prompt, and the create's publication
    /// lands under the prompt's modal loop, which leaves the rename arm for the
    /// answer. In the prompt's turn (the Save's pumped wait lets such gestures in) the
    /// reader makes a new folder, or duplicates a.md: that newer intent replaces the
    /// held one, and its own publication is held past the answer. The reader saves.
    /// Once the newer publication lands, New folder's rename hand-off runs, its row
    /// selected and the keys in the name field, or the copy's row is
    /// selected.</summary>
    [Theory]
    [InlineData("new folder")]
    [InlineData("duplicate")]
    public void AnIntentTakenUnderTheUnsavedPromptKeepsItsRowWhenItsPublicationLandsAfterTheAnswer(string newer) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.CreateANoteAndTypeInItWhileItsPublicationIsHeld();
        FieldInfo armField = typeof(FilesSidebarViewModel).GetField("_pendingRenameArmPath", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("The sidebar's pending rename arm is gone");
        FieldInfo rowField = typeof(FilesSidebarViewModel).GetField("_pendingSelectPath", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("The sidebar's pending named row is gone");
        string newerRow = newer == "new folder" ? "Untitled Folder" : "a copy.md";
        int asked = 0;
        string? armHeldUnderThePrompt = null;
        string? selectedAtTheGesture = null;
        string? pendingBeforeTheAnswer = null;
        shell.NavigationDecision = (_, _) =>
        {
            if (++asked == 1)
            {
                shell.PublishTheHeldTreeWorkUnderAModalLoop();
                armHeldUnderThePrompt = (string?)armField.GetValue(shell.Sidebar);
                selectedAtTheGesture = shell.Sidebar.SelectedNode?.Path;
                shell.HoldTreeWork();
                if (newer == "new folder")
                {
                    shell.Sidebar.CreateFolderCommand.Execute(null);
                    pendingBeforeTheAnswer = (string?)armField.GetValue(shell.Sidebar);
                }
                else
                {
                    shell.Sidebar.DuplicateCommand.Execute(null);
                    pendingBeforeTheAnswer = (string?)rowField.GetValue(shell.Sidebar);
                }
            }

            return WorkspaceDirtyNavigationDecision.Save;
        };
        int armed = 0;
        shell.Sidebar.InlineRenameRequested += () => armed++;
        shell.Mark();

        shell.Host.Workspace.OpenPath("park/here.md");
        PumpedDispatcher.Drain();

        Assert.True(asked > 0, "premise: the open did not meet the unsaved prompt");
        Assert.Equal("Untitled.md", armHeldUnderThePrompt);
        Assert.Equal("a.md", selectedAtTheGesture);
        string written = Path.Combine(shell.Host.Root, newerRow);
        Assert.True(File.Exists(written) || Directory.Exists(written), $"premise: {newer} wrote no {newerRow}");
        // Premise: the newer intent replaced the held one before the answer.
        Assert.Equal(newerRow, pendingBeforeTheAnswer);
        Assert.Equal("park/here.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Equal(0, armed);

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        if (newer == "duplicate")
        {
            Assert.Equal(0, armed);
            Assert.Equal("a copy.md", shell.Sidebar.SelectedNode?.Path);
            return;
        }

        Assert.Equal(1, armed);
        shell.AssertSelectedOnBothHalves("Untitled Folder");
        Assert.True(shell.Host.Shell.SidebarMutationNameTextBox.IsKeyboardFocused, $"the rename hand-off left the keys out of the name field; they are on {shell.KeysAt}");
    });

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094), found on the way: the sidebar's own
    /// open marked itself while it ran, and the mark stood through its unsaved prompt.
    /// park/here.md has unsaved changes, and b.md's row is opened in the tab, as
    /// Enter opens it: the prompt rises. Under it a Reveal of docs/n.md is asked, its
    /// folder's load held, and then start.md is opened in a new tab as Quick Open
    /// opens a note (the Save's pumped wait lets such gestures in). That open is the
    /// reader's newer gesture and ends the waiting Reveal: once the prompt is
    /// cancelled and the folder lists, docs/n.md is never seated.</summary>
    [Fact]
    public void AnOpenFromElsewhereUnderAFilesRowsUnsavedPromptEndsAWaitingReveal() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.OpenAndParkKeysInTheEditor();
        MoveInTheEditor((ICSharpCode.AvalonEdit.Editing.TextArea)shell.EditorOf("park/here.md"), "typing");
        Assert.True(shell.Host.Workspace.ActiveGroup.ActiveTab?.IsDirty == true, "premise: typing left park/here.md without unsaved changes");
        int asked = 0;
        shell.NavigationDecision = (_, _) =>
        {
            if (++asked == 1)
            {
                shell.HoldTreeWork();
                Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"), "premise: the Reveal was refused");
                shell.Host.Workspace.OpenPath("start.md", WorkspaceOpenTarget.NewTab);
            }

            return WorkspaceDirtyNavigationDecision.Cancel;
        };
        shell.Mark();

        Assert.True(shell.Sidebar.OpenNode(shell.Row("b.md"), WorkspaceOpenTarget.CurrentTab), "premise: b.md's row has nothing to open");
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(asked > 0, "premise: the row's open did not meet the unsaved prompt");
        Assert.Equal("start.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        shell.AssertNeverSeated("docs/n.md");
    });

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094), the guard PR 46-21a depends on: an
    /// open's unsaved prompt is asked inside the workspace's mutation, whose depth
    /// holds the boundary work (the panels' note, a parked citation's open) until
    /// the mutation ends. park/here.md has unsaved changes, and b.md is opened in
    /// the tab as Quick Open opens it, or from its Files row as Enter opens it. When
    /// the prompt is asked, the mutation depth is above zero. The depth is read from
    /// the workspace's own field; production has no other seam for it.</summary>
    [Theory]
    [InlineData("quick open")]
    [InlineData("files row")]
    public void AnOpensUnsavedPromptIsAskedInsideTheWorkspacesMutation(string route) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        shell.OpenAndParkKeysInTheEditor();
        MoveInTheEditor((ICSharpCode.AvalonEdit.Editing.TextArea)shell.EditorOf("park/here.md"), "typing");
        Assert.True(shell.Host.Workspace.ActiveGroup.ActiveTab?.IsDirty == true, "premise: typing left park/here.md without unsaved changes");
        FieldInfo depth = typeof(WorkspaceViewModel).GetField("_persistenceBatchDepth", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("The workspace's mutation depth is gone");
        var depths = new List<int>();
        shell.NavigationDecision = (_, _) =>
        {
            depths.Add((int)depth.GetValue(shell.Host.Workspace)!);
            return WorkspaceDirtyNavigationDecision.Cancel;
        };

        if (route == "quick open")
        {
            shell.Host.Workspace.OpenPath("b.md");
        }
        else
        {
            Assert.True(shell.Sidebar.OpenNode(shell.Row("b.md"), WorkspaceOpenTarget.CurrentTab), "premise: b.md's row has nothing to open");
        }

        shell.Host.Settle();

        Assert.True(depths.Count > 0, "premise: the open did not meet the unsaved prompt");
        Assert.All(depths, asked => Assert.True(asked > 0, $"the unsaved prompt was asked at mutation depth {asked}"));
    });

    /// <summary>The red team's item 2: a window narrow enough for one side pane.
    /// The keys on a Connections row for docs/n.md, docs not listed. The Reveal
    /// shows Files, which steps the right pane aside, and WPF hands the keys to
    /// the editor. The Reveal's own place is gone from view on the same tab, so
    /// the late seat takes the keys, as it takes stranded ones, and lands them
    /// on the revealed row.</summary>
    [Fact]
    public void ALateRevealWhoseConnectionsPaneSteppedAsideLandsOnItsRow() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Host.Workspace.IsFilesSidebarVisible = false;
        shell.Host.Workspace.WorkspaceRowWidth = 700;
        shell.Host.Settle();
        ConnectionsLeafView surface = shell.KeysOnTheConnectionsRowOf("start.md", "docs/n.md", out _);
        Assert.True(shell.Host.Workspace.IsRightPaneVisible, "premise: the narrow window does not show the right pane alone");
        shell.HoldTreeWork();

        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Host.Settle();
        Assert.True(shell.Host.Workspace.IsFilesSidebarVisible, "premise: the Reveal did not show Files");
        Assert.False(shell.Host.Workspace.IsRightPaneVisible, "premise: the narrow window kept the right pane beside Files");
        Assert.False(surface.IsVisible, "premise: the Connections leaf is still shown");
        Assert.True(shell.Editor.IsKeyboardFocusWithin, $"premise: the keys are on {shell.KeysAt}, not in the editor");
        shell.Mark();

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Equal("tree row docs/n.md", shell.KeysAt);
        shell.AssertSelectedOnBothHalves("docs/n.md");
    });

    /// <summary>Codex round 10, the handoff's limit: as in the stepped-aside
    /// fact, the Reveal shows Files, the right pane steps aside and WPF hands
    /// the keys to the editor. Then the reader opens Find in note and puts the
    /// keys in its query. They left the place the handoff gave them for one the
    /// reader chose, so the late seat selects its row silently: the query keeps
    /// the keys, nothing opens and nothing is said.</summary>
    [Fact]
    public void ALateRevealAfterTheReaderLeavesTheHandoffSelectsSilently() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Host.Workspace.IsFilesSidebarVisible = false;
        shell.Host.Workspace.WorkspaceRowWidth = 700;
        shell.Host.Settle();
        ConnectionsLeafView surface = shell.KeysOnTheConnectionsRowOf("start.md", "docs/n.md", out _);
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Host.Settle();
        Assert.False(surface.IsVisible, "premise: the Connections leaf is still shown");
        Assert.True(shell.Editor.IsKeyboardFocusWithin, $"premise: the keys are on {shell.KeysAt}, not in the editor");
        Assert.True(shell.Host.Workspace.OpenFindInNote(), "premise: Find in note did not open");
        shell.Host.Settle();
        TextBox query = ShownShell.Descendants(shell.Host.Shell).OfType<TextBox>()
            .Single(box => box.IsVisible && AutomationProperties.GetAutomationId(box) == "FindInNoteQuery");
        _ = query.Focus();
        Assert.True(query.IsKeyboardFocused, $"premise: the keys are on {shell.KeysAt}, not in the find query");
        shell.Mark();
        string tabs = shell.Tabs;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(query.IsKeyboardFocused, $"the late seat took the keys out of the find query; they are on {shell.KeysAt}");
        shell.AssertSilentlySelected("docs/n.md", tabs);
    });

    /// <summary>#1955 (CB-39's loop, which the owner's call of 2026-11-28 stopped and
    /// recorded): as in the stepped-aside fact, the Reveal shows Files and the right pane
    /// steps aside. The reader's Ctrl+F comes in the same pass; the fact runs the command
    /// the window's Ctrl+F binding runs, not a key press. With the bar shut, the press is
    /// queued behind WPF's re-evaluation, and the bar's query takes the keys behind WPF's
    /// hand-on to the editor. With the bar still open from an earlier Ctrl+F, the press
    /// runs ahead of the re-evaluation, and the open bar's query takes the keys off the
    /// hidden row at once. Either way the query is the reader's own choice and no hand-on,
    /// so the late seat selects its row silently: the query keeps the keys, nothing opens
    /// and nothing is said. A capture made after the pass read the query as the hand-on,
    /// and the late seat landed over Find.</summary>
    [Theory]
    [InlineData("behind the hand-on")]
    [InlineData("ahead of the hand-on")]
    public void AFindAskedInTheStepAsidePassKeepsTheKeysFromTheLateReveal(string order) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Host.Workspace.IsFilesSidebarVisible = false;
        shell.Host.Workspace.WorkspaceRowWidth = 700;
        shell.Host.Settle();
        ConnectionsLeafView surface = shell.KeysOnTheConnectionsRowOf("start.md", "docs/n.md", out TreeViewItem row);
        Assert.True(shell.Host.Workspace.IsRightPaneVisible, "premise: the narrow window does not show the right pane alone");
        UIElement editor = shell.Editor;
        ICommand ctrlF = shell.Host.Lifecycle.FindInNoteChordCommand;

        TextBox Query() => ShownShell.Descendants(shell.Host.Shell).OfType<TextBox>()
            .Single(box => box.IsVisible && AutomationProperties.GetAutomationId(box) == "FindInNoteQuery");

        if (order == "ahead of the hand-on")
        {
            // An earlier Ctrl+F left the bar open, and the reader went back to the row.
            ctrlF.Execute(null);
            shell.Host.Settle();
            Assert.True(Query().IsKeyboardFocused, $"premise: the earlier Ctrl+F left the keys on {shell.KeysAt}, not in the find query");
            Assert.True(row.Focus(), "premise: the Connections row did not take the keys back");
            shell.Mark();
        }

        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        Assert.False(shell.Host.Workspace.IsRightPaneVisible, "premise: the narrow window kept the right pane beside Files");
        Assert.False(surface.IsVisible, "premise: the Connections leaf is still shown");
        if (order == "behind the hand-on")
        {
            // The step-aside queued WPF's re-evaluation at Input priority; the press,
            // queued after it in the same pass, runs once the keys are in the editor.
            _ = Dispatcher.CurrentDispatcher.InvokeAsync(() => ctrlF.Execute(null), DispatcherPriority.Input);
        }
        else
        {
            // The press runs ahead of the re-evaluation: the open bar's query takes the
            // keys off the hidden row at once.
            ctrlF.Execute(null);
        }

        shell.Host.Settle();
        TextBox query = Query();
        Assert.True(query.IsKeyboardFocused, $"premise: the keys are on {shell.KeysAt}, not in the find query");
        IReadOnlyList<IInputElement> moves = shell.FocusChanges;
        string seen = string.Join(" -> ", moves.Select(move => move.GetType().Name));
        Assert.True(moves.Count > 0 && ReferenceEquals(moves[^1], query), $"premise: the find query was not the last to take the keys ({seen})");
        int handedOn = moves.ToList().IndexOf(editor);
        Assert.True(
            order == "behind the hand-on" ? handedOn >= 0 && handedOn < moves.Count - 1 : handedOn < 0,
            $"premise: the editor's part in the keys' moves ({seen}) is not {order}'s");
        shell.Mark();
        string tabs = shell.Tabs;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(query.IsKeyboardFocused, $"the late seat took the keys out of the find query; they are on {shell.KeysAt}");
        shell.AssertSilentlySelected("docs/n.md", tabs);
    });

    /// <summary>#1955 (CB-39's loop; the red team's L1 on 46-18a): as in the stepped-aside
    /// fact, the Reveal shows Files and the right pane steps aside, but the note is in
    /// reading mode with its projection still to come. The guard's landing parks the keys
    /// on the tab's item and holds the reading view's seat for the projection. When the
    /// seat lands, WPF's hand-on is complete there, so the late seat takes the keys from
    /// the reading view, as it takes them from the editor. When the reader moves on first
    /// (to a folder in the note's header), their move withdraws the seat, and the late seat
    /// selects its row silently: the keys stay where the reader put them, and nothing opens
    /// or is said. A record made where the guard parked the keys read the seat's own
    /// arrival as a move of the reader's, and the late seat selected silently over
    /// it. When the reader enters the waiting reading view first (Codex round 1 on 46-18a),
    /// the seat stays held, as a first move into its own target does, and when the
    /// projection comes it finds the keys already there. The keys are where the reader put
    /// them, not a hand-on, so the late seat selects its row silently: the keys stay in the
    /// reading view, and nothing opens or is said. A record the seat made over the reader's
    /// own entry took the reader's place for the hand-on, and the late seat took the keys
    /// to Files.</summary>
    [Theory]
    [InlineData("the seat lands")]
    [InlineData("the reader moves on first")]
    [InlineData("the reader enters the waiting view")]
    public void ALateRevealWhoseHandOnWaitsForAReadingSeat(string then) => StaThread.RunPumped(() =>
    {
        const string Note = "hub/reading.md";
        using var shell = new RevealShell(true, (Note, "# Reading\n\nLinks to [[n]].\n"));
        shell.Host.Workspace.IsFilesSidebarVisible = false;
        shell.Host.Workspace.WorkspaceRowWidth = 700;
        shell.Host.Settle();
        shell.Host.Workspace.OpenPath(Note);
        shell.Host.Settle();
        WorkspaceTabViewModel tab = Assert.IsType<WorkspaceTabViewModel>(shell.Host.Workspace.ActiveGroup.ActiveTab);
        using var projection = new ManualResetEventSlim(false);
        try
        {
            // The reading view's first projection waits in its fetch until the fact lets
            // it go.
            tab.ReadingCreatedForTests = created => created.FetchFaultForTests = () =>
            {
                _ = projection.Wait(Parks.Bound);
                return null;
            };
            shell.Host.Workspace.SetViewMode(tab, reading: true, landFocus: false);
            tab.ReadingCreatedForTests = null;
            shell.Host.Settle();
            SlateWindows.Reading.ReadingContentViewModel model = Assert.IsType<SlateWindows.Reading.ReadingContentViewModel>(tab.Reading);
            Assert.True(model.RefreshInFlight, "premise: the reading projection is not in flight");
            ConnectionsLeafView surface = shell.KeysOnTheConnectionsRowOf(Note, "docs/n.md", out _);
            Assert.True(shell.Host.Workspace.IsRightPaneVisible, "premise: the narrow window does not show the right pane alone");
            SlateWindows.Reading.ReadingSurface reading = ShownShell.Descendants(shell.Host.Shell)
                .OfType<SlateWindows.Reading.ReadingSurface>().Single(candidate => candidate.IsVisible);
            shell.HoldTreeWork();

            Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
            shell.Host.Settle();
            Assert.False(shell.Host.Workspace.IsRightPaneVisible, "premise: the narrow window kept the right pane beside Files");
            Assert.False(surface.IsVisible, "premise: the Connections leaf is still shown");
            Assert.True(reading.IsFocusLandingPending, "premise: the guard's landing holds no seat in the reading view");
            Assert.True(Keyboard.FocusedElement is TabItem, $"premise: the guard parked the keys on {shell.KeysAt}, not on the tab's item");
            Button? segment = null;
            if (then == "the reader moves on first")
            {
                segment = shell.KeysOnTheSegment(Note, "hub");
                Assert.False(reading.IsFocusLandingPending, "premise: the reader's move left the reading view's seat held");
            }
            else if (then == "the reader enters the waiting view")
            {
                Assert.True(reading.Focus(), $"premise: the waiting reading view did not take the keys; they are on {shell.KeysAt}");
                Assert.True(reading.IsKeyboardFocusWithin, $"premise: the reader's entry left the keys on {shell.KeysAt}");
                Assert.True(reading.IsFocusLandingPending, "premise: the reader's entry withdrew the reading view's seat");
                Assert.True(model.RefreshInFlight, "premise: the projection came before the reader's entry");
            }

            projection.Set();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !model.RefreshInFlight && !reading.IsFocusLandingPending, TimeSpan.FromSeconds(30)),
                "premise: the reading projection never settled");
            model.FetchFaultForTests = null;
            shell.Host.Settle();
            if (segment is null)
            {
                Assert.True(reading.IsKeyboardFocusWithin, $"premise: the reading view's seat put the keys on {shell.KeysAt}");
            }
            else
            {
                Assert.True(segment.IsKeyboardFocused, $"premise: the keys left the reader's folder for {shell.KeysAt}");
            }

            shell.Mark();
            string tabs = shell.Tabs;

            shell.ReleaseTreeWork();
            shell.SettleLoads();

            if (segment is not null)
            {
                Assert.True(segment.IsKeyboardFocused, $"the late seat pulled the keys off the reader's folder; they are on {shell.KeysAt}");
                shell.AssertSilentlySelected("docs/n.md", tabs);
            }
            else if (then == "the reader enters the waiting view")
            {
                Assert.True(
                    reading.IsKeyboardFocusWithin,
                    $"the late seat took the keys out of the reading view the reader entered; they are on {shell.KeysAt}");
                shell.AssertSilentlySelected("docs/n.md", tabs);
            }
            else
            {
                Assert.Equal("tree row docs/n.md", shell.KeysAt);
                shell.AssertSelectedOnBothHalves("docs/n.md");
            }
        }
        finally
        {
            projection.Set();
        }
    });

    /// <summary>Codex round 2 on 46-18a: as in the stepped-aside fact, the Reveal shows
    /// Files, the right pane steps aside and WPF hands the keys to start.md's editor, where
    /// the guard's landing records them with the note's document. Then the Reveal ends: its
    /// late seat lands on its row, or an open from elsewhere ends it before its row is
    /// listed. The reader opens park/here.md in a new tab and closes the others. The window
    /// then holds no recording of the hand-on, and start.md's document is collected. Before,
    /// the window kept its last recording until the next hand-on, and the recording kept the
    /// closed note's text and undo history.</summary>
    [Theory]
    [InlineData("the Reveal seats")]
    [InlineData("an open from elsewhere ends it")]
    public void ARevealsHandOnRecordingEndsWithTheReveal(string end) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Host.Workspace.IsFilesSidebarVisible = false;
        shell.Host.Workspace.WorkspaceRowWidth = 700;
        shell.Host.Settle();
        ConnectionsLeafView surface = shell.KeysOnTheConnectionsRowOf("start.md", "docs/n.md", out _);
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Host.Settle();
        Assert.False(surface.IsVisible, "premise: the Connections leaf is still shown");
        Assert.True(shell.Editor.IsKeyboardFocusWithin, $"premise: the keys are on {shell.KeysAt}, not in the editor");
        WeakReference document = DocumentIn(shell.Editor);

        if (end == "the Reveal seats")
        {
            shell.ReleaseTreeWork();
            shell.SettleLoads();
            Assert.True(shell.KeysAt == "tree row docs/n.md", $"premise: the late Reveal did not seat; the keys are on {shell.KeysAt}");
            shell.Host.Workspace.OpenPath("park/here.md", WorkspaceOpenTarget.NewTab);
            shell.Host.Settle();
        }
        else
        {
            shell.Host.Workspace.OpenPath("park/here.md", WorkspaceOpenTarget.NewTab);
            shell.Host.Settle();
            shell.ReleaseTreeWork();
            shell.SettleLoads();
            Assert.True(shell.Sidebar.SelectedNode?.Path != "docs/n.md", "premise: the open from elsewhere left the Reveal to seat");
        }

        foreach (WorkspaceTabViewModel other in shell.Host.Workspace.ActiveGroup.Tabs.Where(tab => tab.Path != "park/here.md").ToList())
        {
            shell.Host.Workspace.CloseTabCommand.Execute(other);
        }

        shell.Host.Settle();
        Assert.True(shell.Tabs == "*park/here.md", $"premise: the tabs left are {shell.Tabs}");

        FieldInfo recording = typeof(MainWindow).GetField("_revealHandOnRecording", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("The window's recording of a Reveal's hand-on is gone");
        Assert.True(
            recording.GetValue(shell.Host.Shell) is null,
            "the window still holds the Reveal's hand-on recording after the Reveal ended and its tab closed");
        for (int round = 0; round < 6 && document.IsAlive; round++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            shell.Host.Settle();
        }

        Assert.False(document.IsAlive, "start.md's document outlived its tab and the Reveal that recorded its hand-on");
    });

    /// <summary>A weak reference to the document <paramref name="editor"/> shows, made where
    /// no local of the fact keeps the document.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference DocumentIn(UIElement editor)
    {
        ICSharpCode.AvalonEdit.Document.TextDocument? document = ((ICSharpCode.AvalonEdit.Editing.TextArea)editor).Document;
        Assert.True(document is not null, "premise: the editor shows no document");
        return new WeakReference(document);
    }

    /// <summary>The red team's minor 1 on round 19: as in the stepped-aside
    /// fact, the Reveal shows Files, the right pane steps aside and WPF hands
    /// the keys to the editor. The reader then works in that editor: types a
    /// letter, or moves the caret with an arrow and changes no text. The keys
    /// are still on the element the handoff gave them, but the reader moved on
    /// in it, so the late seat selects its row silently: the keys stay in the
    /// editor, nothing opens and nothing is said.</summary>
    [Theory]
    [InlineData("typing")]
    [InlineData("an arrow")]
    public void ALateRevealAfterTheReaderWorksInTheHandedOffEditorSelectsSilently(string move) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Host.Workspace.IsFilesSidebarVisible = false;
        shell.Host.Workspace.WorkspaceRowWidth = 700;
        shell.Host.Settle();
        ConnectionsLeafView surface = shell.KeysOnTheConnectionsRowOf("start.md", "docs/n.md", out _);
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Host.Settle();
        Assert.False(surface.IsVisible, "premise: the Connections leaf is still shown");
        var area = (ICSharpCode.AvalonEdit.Editing.TextArea)shell.Editor;
        Assert.True(area.IsKeyboardFocusWithin, $"premise: the keys are on {shell.KeysAt}, not in the editor");
        MoveInTheEditor(area, move);
        PumpedDispatcher.Drain();
        Assert.True(area.IsKeyboardFocusWithin, $"premise: the move took the keys to {shell.KeysAt}");
        shell.Mark();
        string tabs = shell.Tabs;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(area.IsKeyboardFocusWithin, $"the late seat took the keys out of the editor; they are on {shell.KeysAt}");
        shell.AssertSilentlySelected("docs/n.md", tabs);
    });

    /// <summary>The red team's nit 1 on round 19: the keys on the note header's
    /// "…" when a Reveal of docs/n.md is asked, docs not listed and Files
    /// hidden. The Reveal shows Files. Then the header narrows (as
    /// NoteHeaderTests narrow it, by its width) until "…" gives way, and the
    /// header hands the keys to its checked switch option. The reader did not
    /// move them: "…" is hidden though it stays in the window, so the item it
    /// held no longer decides, and the keys are still in the gesture's header
    /// on the same tab. The late seat lands them on the revealed row
    /// once.</summary>
    [Fact]
    public void ALateRevealWhoseHeaderStopGaveWayLandsOnItsRow() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Host.Workspace.IsFilesSidebarVisible = false;
        shell.OpenAndParkKeysInTheEditor();
        NoteHeaderView header = ShownShell.Descendants(shell.Host.Shell).OfType<NoteHeaderView>().Single(view => view.IsVisible);
        header.Width = 500;
        shell.Host.Settle();
        shell.Host.Settle();
        Button more = ShownShell.Descendants(header).OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == "NoteHeaderMore");
        RadioButton choice = ShownShell.Descendants(header).OfType<RadioButton>().Single(option => option.IsChecked == true);
        double switcher = ((FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(choice))).DesiredSize.Width;
        Assert.True(more.IsVisible && more.Focus(), "premise: ⋯ is not shown or refused the keys");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Host.Settle();
        Assert.True(shell.Host.Workspace.IsFilesSidebarVisible, "premise: the Reveal did not show Files");
        Assert.True(more.IsKeyboardFocused, $"premise: showing Files took the keys to {shell.KeysAt}");

        header.Width = switcher + 4;
        shell.Host.Settle();
        shell.Host.Settle();
        Assert.False(more.IsVisible, "premise: ⋯ did not give way");
        Assert.NotNull(PresentationSource.FromVisual(more));
        Assert.True(choice.IsKeyboardFocused, $"premise: the header did not hand the keys to its switch; they are on {shell.KeysAt}");
        shell.Mark();

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        shell.AssertLandedOnceOn("docs/n.md", opens: "docs/n.md", said: "Selected: n.md");
    });

    /// <summary>Codex round 11: a late seat selected docs/n.md silently (the
    /// keys had moved into the editor), so its note never opened and nothing
    /// was said. Then the reader reveals the same note again from a header
    /// segment. The seat lands the keys on the row in one move, opens the note
    /// once and says it once, as a seat does.</summary>
    [Fact]
    public void ARevealOfASilentlySeatedRowOpensItAndSaysItOnce() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        SilentlySeat(shell, "docs/n.md");
        _ = shell.KeysOnTheSegment("park/here.md", "park");

        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Host.Settle();

        shell.AssertLandedOnceOn("docs/n.md", opens: "docs/n.md", said: "Selected: n.md");
    });

    /// <summary>Codex round 11's guards: a Reveal of a row whose selection has
    /// had its say makes one move and says nothing again. The reader selected
    /// and opened docs/n.md (row 4b's case); a silent seat's docs/n.md whose
    /// note opened since; a silent seat's deep/mid that the reader moved away
    /// from and back to.</summary>
    [Theory]
    [InlineData("the reader selected it")]
    [InlineData("its note opened since")]
    [InlineData("the selection came back to it")]
    public void ARevealOfARowWhoseSelectionHadItsSaySaysNothingAgain(string how) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        string path = "docs/n.md";
        switch (how)
        {
            case "the reader selected it":
                shell.Row("docs").IsExpanded = true;
                shell.SettleLoads();
                shell.SelectAndFocusRow(path);
                shell.Host.Settle();
                _ = shell.KeysOnTheSegment(path, "docs");
                break;
            case "its note opened since":
                SilentlySeat(shell, path);
                shell.Host.Workspace.OpenPath(path);
                shell.Host.Settle();
                _ = shell.KeysOnTheSegment(path, "docs");
                break;
            default:
                path = "deep/mid";
                SilentlySeat(shell, path);
                shell.SelectAndFocusRow("deep");
                shell.SelectAndFocusRow(path);
                _ = shell.KeysOnTheSegment("park/here.md", "park");
                break;
        }

        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface(path));
        shell.Host.Settle();

        shell.AssertSelectedOnBothHalves(path);
        shell.AssertKeysMovedOnceTo(path, since: 0);
        Assert.Empty(shell.OpensSinceMark);
        Assert.DoesNotContain(shell.SaidSinceMark, line => line is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
    });

    /// <summary>A Reveal of <paramref name="path"/> asked with the keys on park's
    /// header segment waits on its held folder; the keys move into the editor,
    /// and the folder lists: the late seat selects the row silently.</summary>
    private static void SilentlySeat(RevealShell shell, string path)
    {
        _ = shell.OpenAndParkKeysOnASegment("park/here.md", "park");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface(path));
        Assert.True(shell.Editor.Focus(), "premise: the editor refused the keys");
        PumpedDispatcher.Drain();
        shell.ReleaseTreeWork();
        shell.SettleLoads();
        Assert.Equal(path, shell.Sidebar.SelectedNode?.Path);
        Assert.DoesNotContain(path, shell.OpensSinceMark);
        Assert.DoesNotContain(
            shell.SaidSinceMark,
            line => line is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
    }

    /// <summary>The red team's item 3: a late seat under a modal surface or a
    /// thread-modal loop ends unseated. The reader's a.md selected with the keys
    /// on its row, a Reveal of docs/n.md waiting on its held folder; the palette
    /// opens, or a modal loop starts, and the folder lists. The seat ends, so
    /// the Files commands act on what they acted on before the Reveal: once the
    /// palette or the loop is gone, Copy path copies a.md's path and Duplicate
    /// copies a.md.</summary>
    [Theory]
    [InlineData("palette")]
    [InlineData("modal loop")]
    public void ALateRevealUnderAModalEndsUnseated(string modal) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        if (modal == "palette")
        {
            shell.Host.Lifecycle.Palette.Open();
            shell.Host.Settle();
            Assert.True(shell.Host.Shell.CommandPaletteOverlay.IsKeyboardFocusWithin, $"premise: the palette did not take the keys; they are on {shell.KeysAt}");
            shell.ReleaseTreeWork();
            shell.SettleLoads();
            Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
            shell.Host.Lifecycle.Palette.Dismiss();
            shell.Host.Settle();
        }
        else
        {
            ComponentDispatcher.PushModal();
            try
            {
                Assert.True(shell.Host.Shell.ModalLoops.IsModalLoopActive, "premise: the shell sees no modal loop");
                shell.ReleaseTreeWork();
                shell.SettleLoads();
                Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
            }
            finally
            {
                ComponentDispatcher.PopModal();
            }

            shell.Host.Settle();
        }

        shell.AssertNeverSeated("docs/n.md");
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        shell.Sidebar.CopyPathCommand.Execute(null);
        Assert.Equal(["a.md"], shell.Copied);
        shell.Sidebar.DuplicateCommand.Execute(null);
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "a copy.md")), "Duplicate did not copy a.md");
        Assert.False(File.Exists(Path.Combine(shell.Host.Root, "docs", "n copy.md")), "Duplicate copied the revealed row");
    });

    /// <summary>The red team's item 4: F2 arms the inline rename, whose name
    /// field takes the keys at Input priority. A thread-modal loop starts
    /// first: the queued focus gives way, and the name field stays out of the
    /// keys under the loop. The palette opened first keeps the keys too; the
    /// name field cannot take them from an open surface, which held before this
    /// fix as well.</summary>
    [Theory]
    [InlineData("palette")]
    [InlineData("modal loop")]
    public void ARenamesQueuedFocusGivesWayToALaterModal(string modal) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell();
        shell.SelectAndFocusRow("a.md");
        Assert.True(shell.PressWithoutPumping(Key.F2), "premise: F2 was not handled");
        TextBox nameField = shell.Host.Shell.SidebarMutationNameTextBox;
        Assert.False(nameField.IsKeyboardFocused, "premise: the name field took the keys at once");
        int movesBefore = shell.FocusChanges.Count;
        if (modal == "palette")
        {
            shell.Host.Lifecycle.Palette.Open();
            shell.Host.Settle();

            Assert.DoesNotContain(nameField, shell.FocusChanges.Skip(movesBefore));
            Assert.False(nameField.IsKeyboardFocused, "the rename's queued focus took the keys from the palette");
            Assert.True(shell.Host.Shell.CommandPaletteOverlay.IsKeyboardFocusWithin, $"the keys left the palette; they are on {shell.KeysAt}");
            return;
        }

        ComponentDispatcher.PushModal();
        try
        {
            Assert.True(shell.Host.Shell.ModalLoops.IsModalLoopActive, "premise: the shell sees no modal loop");
            PumpedDispatcher.Drain();

            Assert.False(nameField.IsKeyboardFocused, "the rename's queued focus took the keys under a modal loop");
        }
        finally
        {
            ComponentDispatcher.PopModal();
        }
    });

    /// <summary>The red team's item 7: a silent seat moves no keys, so it leaves
    /// a newer workspace landing to run. Two panes, park/here.md on the left
    /// and b.md on the right, the keys in the left editor. A Reveal of
    /// docs/n.md waits on its held folder, and the reader moves to the right
    /// pane, whose editor landing is queued. The folder lists before that
    /// landing runs: the seat, its tab no longer the active one, selects its
    /// row silently, and the landing still puts the keys in the right
    /// editor.</summary>
    [Fact]
    public void ASilentSeatLeavesANewerPaneLandingToRun() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Host.Workspace.OpenPath("park/here.md");
        shell.Host.Settle();
        shell.Host.Workspace.SplitRightCommand.Execute(null);
        shell.Host.Settle();
        shell.Host.Workspace.OpenPath("b.md");
        shell.Host.Settle();
        WorkspaceGroupViewModel right = shell.Host.Workspace.ActiveGroup;
        Assert.Equal("b.md", right.ActiveTab?.Path);
        Assert.True(shell.Host.Workspace.FocusDirectionalPane("horizontal", -1), "premise: no pane on the left");
        shell.Host.Settle();
        Assert.Equal("park/here.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.True(shell.EditorOf("park/here.md").IsKeyboardFocusWithin, $"premise: the keys are on {shell.KeysAt}, not in the left editor");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        PumpedDispatcher.Drain();
        Assert.True(shell.EditorOf("park/here.md").IsKeyboardFocusWithin, $"premise: the Reveal moved the keys to {shell.KeysAt}");
        shell.Mark();

        Assert.True(shell.Host.Workspace.FocusDirectionalPane("horizontal", 1), "premise: no pane on the right");
        shell.ReleaseTreeWorkUntilItsPublicationIsQueued();
        shell.SettleLoads();

        Assert.Same(right, shell.Host.Workspace.ActiveGroup);
        Assert.Equal("docs/n.md", shell.Sidebar.SelectedNode?.Path);
        Assert.True(shell.EditorOf("b.md").IsKeyboardFocusWithin, $"the right pane's landing did not run; the keys are on {shell.KeysAt}");
    });

    /// <summary>The red team's M3, the pane's other fields: the reader puts
    /// the keys in the filter field while a Reveal waits. The Files pane's
    /// fields, lists and buttons outside the tree are the reader's own work
    /// there: the wait ends, nothing is selected, opened or said, and the keys
    /// stay in the field.</summary>
    [Fact]
    public void ALateRevealWithTheKeysInTheFilterFieldEndsUnseated() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.OpenAndParkKeysInTheEditor();
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        TextBox filterField = shell.Host.Shell.SidebarFilterTextBox;
        Assert.True(filterField.Focus(), "premise: the filter field refused the keys");
        shell.Mark();
        string tabs = shell.Tabs;
        FileTreeNodeViewModel? selected = shell.Sidebar.SelectedNode;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(filterField.IsKeyboardFocused, "the late seat took the keys out of the filter field");
        Assert.Same(selected, shell.Sidebar.SelectedNode);
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
        Assert.Equal(tabs, shell.Tabs);
        shell.AssertNeverSeated("docs/n.md");
    });

    /// <summary>The red team's minor 1: the Connections leaf republishes while
    /// the Reveal waits (a depth change), rebuilding its rows, and keeps the
    /// keys in its tree on a new element. The keys are still in the place the
    /// gesture left them, so the late seat lands them once, and the selection
    /// is said.</summary>
    [Fact]
    public void ALateRevealAfterTheLeafRepublishesLandsOnce() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        ConnectionsLeafView surface = shell.KeysOnTheConnectionsRowOf("start.md", "docs/n.md", out TreeViewItem row);
        GraphConnectionRow target = ((ConnectionsRowViewModel)row.DataContext).Row!;
        shell.HoldTreeWork();
        shell.Host.Workspace.Connections.Execute(GraphRowAction.Reveal, target);

        shell.Host.Workspace.Connections.Deeper();
        shell.SettleLeaf();
        // The republish rebuilds the rows and keeps the keys in the leaf's
        // tree, on a new element (its own landing: the selected row, else the
        // first).
        Assert.True(
            Keyboard.FocusedElement is TreeViewItem now && surface.TreeForTests.IsAncestorOf(now) && !ReferenceEquals(now, row),
            $"premise: the republish did not keep the keys in the leaf's tree on a new element; they are on {Keyboard.FocusedElement}");
        shell.Mark();
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        shell.AssertLandedOnceOn("docs/n.md", opens: "docs/n.md", said: "Selected: n.md");
    });

    /// <summary>The red team's minor 2: the Files pane hidden while the Reveal
    /// waits, the keys still on the graph table. Nothing can land, so the seat
    /// selects its row silently: no open, nothing said, and the graph tab stays
    /// active.</summary>
    [Fact]
    public void ALateRevealWhileFilesIsHiddenSelectsItsRowSilently() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.Host.Workspace.OpenGraph();
        PumpedDispatcher.PumpUntilDrained(shell.Host.Workspace.GraphDocument!.WhenAllWorkDrained());
        shell.Host.Settle();
        DataGrid table = ShownShell.Descendants(shell.Host.Shell).OfType<DataGrid>().First(grid => grid.IsVisible);
        Assert.True(table.Focus() || table.IsKeyboardFocusWithin, "premise: the graph table did not take the keys");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealGraphRowFromSurface("docs/n.md"));
        shell.Host.Workspace.IsFilesSidebarVisible = false;
        shell.Host.Settle();
        Assert.True(table.IsKeyboardFocusWithin, "premise: hiding Files moved the keys off the graph table");
        shell.Mark();
        string tabs = shell.Tabs;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(table.IsKeyboardFocusWithin, "the keys left the graph table");
        Assert.Equal(tabs, shell.Tabs);
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
        FileTreeNodeViewModel revealed = shell.Row("docs/n.md");
        Assert.Same(revealed, shell.Sidebar.SelectedNode);
        Assert.True(revealed.IsSelected, "the revealed row's node is not selected");
    });

    /// <summary>Codex round 5: the Files pane hidden while the Reveal waits,
    /// and then no element holds the keys or the window's logical focus.
    /// Stranded keys do not outrank the hidden pane: nothing can land, so the
    /// row is selected silently, with no open, no announcement and no focus
    /// change. With a filter or a tag scope active the wait ends instead, the
    /// filter kept and nothing said.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("text")]
    [InlineData("tag")]
    public void ALateRevealWhileFilesIsHiddenAndTheKeysStrandedStaysSilent(string filter) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        if (filter == "text")
        {
            shell.Sidebar.FilterText = "b";
        }
        else if (filter == "tag")
        {
            shell.Sidebar.ActivateTag("alpha");
        }

        PumpedDispatcher.PumpUntilDrained(shell.Sidebar.FilterCompletion);
        shell.Host.Settle();
        string filterText = shell.Sidebar.FilterText;
        string? scopeTag = shell.Sidebar.ScopeTag;
        shell.OpenAndParkKeysInTheEditor();
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Host.Workspace.IsFilesSidebarVisible = false;
        shell.Host.Settle();
        FocusManager.SetFocusedElement(shell.Host.Shell, null);
        Keyboard.ClearFocus();
        PumpedDispatcher.Drain();
        Assert.Null(Keyboard.FocusedElement);
        Assert.Null(FocusManager.GetFocusedElement(shell.Host.Shell));
        shell.Mark();
        string tabs = shell.Tabs;
        FileTreeNodeViewModel? selected = shell.Sidebar.SelectedNode;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
        Assert.Equal(tabs, shell.Tabs);
        Assert.Equal(filterText, shell.Sidebar.FilterText);
        Assert.Equal(scopeTag, shell.Sidebar.ScopeTag);
        if (filter == "none")
        {
            FileTreeNodeViewModel revealed = shell.Row("docs/n.md");
            Assert.Same(revealed, shell.Sidebar.SelectedNode);
            Assert.True(revealed.IsSelected, "the revealed row's node is not selected");
        }
        else
        {
            Assert.True(shell.Sidebar.IsFilterActive, "the filter was cleared");
            Assert.Same(selected, shell.Sidebar.SelectedNode);
            shell.AssertNeverSeated("docs/n.md");
        }
    });

    /// <summary>The red team's minor 3: a filter or a tag scope active, and
    /// the keys moved off the gesture's place. A silent seat would select a
    /// row the filter hides while the results show the reader's, so the wait
    /// ends instead: nothing changes, the filter stays, nothing is
    /// said.</summary>
    [Theory]
    [InlineData("text")]
    [InlineData("tag")]
    public void ALateRevealUnderAFilterEndsUnseated(string filter) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        if (filter == "text")
        {
            shell.Sidebar.FilterText = "b";
        }
        else
        {
            shell.Sidebar.ActivateTag("alpha");
        }

        PumpedDispatcher.PumpUntilDrained(shell.Sidebar.FilterCompletion);
        shell.Host.Settle();
        string filterText = shell.Sidebar.FilterText;
        string? scopeTag = shell.Sidebar.ScopeTag;
        _ = shell.OpenAndParkKeysOnASegment("park/here.md", "park");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        UIElement editor = shell.Editor;
        Assert.True(editor.Focus(), "premise: the editor did not take the keys");
        shell.Mark();
        string tabs = shell.Tabs;
        FileTreeNodeViewModel? selected = shell.Sidebar.SelectedNode;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(shell.Sidebar.IsFilterActive, "the filter was cleared");
        Assert.Equal(filterText, shell.Sidebar.FilterText);
        Assert.Equal(scopeTag, shell.Sidebar.ScopeTag);
        Assert.Same(selected, shell.Sidebar.SelectedNode);
        Assert.True(editor.IsKeyboardFocused, "the keys left the editor");
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
        Assert.Equal(tabs, shell.Tabs);
        shell.AssertNeverSeated("docs/n.md");
    });

    /// <summary>The red team's minor 5, the stranded clause: the keys moved
    /// off the header segment and then cleared, with no focused element left
    /// in the window. Stranded keys are taken: the late seat lands them once,
    /// opens and says the note.</summary>
    [Fact]
    public void ALateRevealWithTheKeysStrandedLandsThemOnce() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        _ = shell.OpenAndParkKeysOnASegment("park/here.md", "park");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        Assert.True(shell.Editor.Focus(), "premise: the editor did not take the keys");
        FocusManager.SetFocusedElement(shell.Host.Shell, null);
        Keyboard.ClearFocus();
        PumpedDispatcher.Drain();
        Assert.Null(Keyboard.FocusedElement);
        Assert.Null(FocusManager.GetFocusedElement(shell.Host.Shell));
        shell.Mark();

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        shell.AssertLandedOnceOn("docs/n.md", opens: "docs/n.md", said: "Selected: n.md");
    });

    /// <summary>The red team's minor 5, the in-Files clause, as the second
    /// merge judge's minor 2 reverses it: the keys moved off the header segment
    /// onto another row of the Files tree, unselected. Keys that came into the
    /// tree after the gesture are the reader's, and a silent select there would
    /// move WPF's focus to the selected row: the wait ends. The keys stay on
    /// a.md, nothing is selected, opened or said.</summary>
    [Fact]
    public void ALateRevealWithTheKeysOnAnotherFilesRowEndsUnseated() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        _ = shell.OpenAndParkKeysOnASegment("park/here.md", "park");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.FocusRowUnselected("a.md");
        FileTreeNodeViewModel? selected = shell.Sidebar.SelectedNode;
        Assert.NotEqual("a.md", selected?.Path);
        shell.Mark();

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Equal("tree row a.md", shell.KeysAt);
        Assert.Same(selected, shell.Sidebar.SelectedNode);
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
        shell.AssertNeverSeated("docs/n.md");
    });

    /// <summary>The second merge judge's minor 2: a Reveal waits, asked from
    /// the editor with the reader's a.md selected; the reader takes the keys to
    /// Files with the region landing, which puts them on a.md and selects
    /// nothing new. Keys that came into the tree after the gesture are the
    /// reader's: when the folder lists, the wait ends, the selection and the
    /// keys stay on a.md, nothing opens or is said, and F2 or Delete then acts
    /// on a.md.</summary>
    [Theory]
    [InlineData("F2")]
    [InlineData("Delete")]
    public void ALateRevealAfterTheKeysCameIntoFilesEndsUnseated(string key) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        shell.OpenAndParkKeysInTheEditor();
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        Assert.True(shell.Host.Shell.LandOnFilesTree(), "premise: the Files landing took nothing");
        PumpedDispatcher.Drain();
        Assert.Equal("tree row a.md", shell.KeysAt);
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        shell.Mark();

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Equal("tree row a.md", shell.KeysAt);
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
        shell.AssertNeverSeated("docs/n.md");

        if (key == "F2")
        {
            Assert.True(shell.PressWithoutPumping(Key.F2), "F2 was not handled");
            shell.Host.Settle();
            Assert.Equal(shell.Row("a.md").Name, shell.Sidebar.MutationName);
            Assert.True(shell.Host.Shell.SidebarMutationNameTextBox.IsKeyboardFocused, $"F2 did not arm a.md's rename; the keys are on {shell.KeysAt}");
            return;
        }

        Assert.True(shell.PressWithoutPumping(Key.Delete), "Delete was not handled");
        Assert.True(PumpedDispatcher.PumpUntil(() => shell.Sidebar.TrashCompletion.IsCompleted), "the trash never finished");
        shell.SettleLoads();
        Assert.False(File.Exists(Path.Combine(shell.Host.Root, "a.md")), "Delete left a.md");
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "docs", "n.md")), "Delete trashed the revealed note");
    });

    /// <summary>The second merge judge's minor 2, on the Files row itself (the
    /// lead's item 4): a.md is selected and holds the keys when a Reveal of
    /// docs/n.md is asked, docs held unlisted. The reader then puts the keys
    /// on b.md's row. An arrow would select b.md, a gesture of its own that
    /// ends the Reveal at once, so the keys move as a landing moves them,
    /// unselected. When docs lists, the keys are on another item of the tree
    /// than the one the gesture left them on: the wait ends, the keys stay on
    /// b.md, the selection stays on a.md, and nothing opens or is
    /// said.</summary>
    [Fact]
    public void ALateRevealAfterTheKeysMovedToAnotherFilesRowEndsUnseated() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.FocusRowUnselected("b.md");
        Assert.Equal("tree row b.md", shell.KeysAt);
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        shell.Mark();

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Equal("tree row b.md", shell.KeysAt);
        Assert.Equal("a.md", shell.Sidebar.SelectedNode?.Path);
        Assert.Empty(shell.FocusChanges);
        Assert.Empty(shell.OpensSinceMark);
        Assert.Empty(shell.SaidSinceMark);
        shell.AssertNeverSeated("docs/n.md");
    });

    /// <summary>The second merge judge's minor 1: the gesture's place is the
    /// item the keys were on, not the whole list, table, header or editor. A
    /// Reveal of docs/n.md waits; the reader then moves on inside the same
    /// region: to another Connections row, to another graph row, to another
    /// header control, or keeps typing in the editor after a Reveal invoked
    /// through UI Automation, which leaves the keys there, or moves its caret
    /// with an arrow and changes no text (the red team's nit 3 on round 19).
    /// When the folder lists, the row is selected silently, and the keys stay
    /// where the reader took them.</summary>
    [Theory]
    [InlineData("another Connections row")]
    [InlineData("another graph row")]
    [InlineData("another header control")]
    [InlineData("typing in the editor")]
    [InlineData("an arrow in the editor")]
    public void ALateRevealAfterTheReaderMovesOnInsideItsPlaceSelectsSilently(string move) => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        UIElement holder;
        switch (move)
        {
            case "another Connections row":
                ConnectionsLeafView surface = shell.KeysOnTheConnectionsRowOf("start.md", "docs/n.md", out TreeViewItem row);
                shell.HoldTreeWork();
                Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
                holder = ShownShell.Descendants(surface.TreeForTests).OfType<TreeViewItem>()
                    .First(item => item.IsVisible && item.Focusable && !ReferenceEquals(item, row));
                Assert.True(holder.Focus(), "premise: another Connections row refused the keys");
                break;

            case "another graph row":
                shell.Host.Workspace.OpenGraph();
                PumpedDispatcher.PumpUntilDrained(shell.Host.Workspace.GraphDocument!.WhenAllWorkDrained());
                shell.Host.Settle();
                DataGrid table = ShownShell.Descendants(shell.Host.Shell).OfType<DataGrid>().First(grid => grid.IsVisible);
                DataGridCell[] cells = [.. ShownShell.Descendants(table).OfType<DataGridRow>()
                    .Where(gridRow => gridRow.IsVisible)
                    .Take(2)
                    .Select(gridRow => ShownShell.Descendants(gridRow).OfType<DataGridCell>().First(cell => cell.IsVisible))];
                Assert.True(cells.Length == 2 && cells[0].Focus(), "premise: the graph table's first row refused the keys");
                shell.HoldTreeWork();
                Assert.True(shell.Host.Workspace.RevealGraphRowFromSurface("docs/n.md"));
                holder = cells[1];
                Assert.True(holder.Focus(), "premise: the graph table's second row refused the keys");
                break;

            case "another header control":
                Button segment = shell.OpenAndParkKeysOnASegment("park/here.md", "park");
                shell.HoldTreeWork();
                Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
                NoteHeaderView header = ShownShell.Descendants(shell.Host.Shell).OfType<NoteHeaderView>().Single(view => view.IsAncestorOf(segment));
                holder = ShownShell.Descendants(header).OfType<Control>()
                    .First(control => control.IsVisible && control.Focusable && control.IsEnabled && !ReferenceEquals(control, segment));
                Assert.True(holder.Focus(), "premise: another header control refused the keys");
                break;

            default:
                shell.OpenAndParkKeysInTheEditor();
                shell.HoldTreeWork();
                Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
                var area = (ICSharpCode.AvalonEdit.Editing.TextArea)shell.Editor;
                MoveInTheEditor(area, move == "typing in the editor" ? "typing" : "an arrow");
                holder = area;
                break;
        }

        PumpedDispatcher.Drain();
        Assert.True(holder.IsKeyboardFocused, $"premise: the keys are on {shell.KeysAt}");
        shell.Mark();
        string tabs = shell.Tabs;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(holder.IsKeyboardFocused, $"the late seat took the keys; they are on {shell.KeysAt}");
        shell.AssertSilentlySelected("docs/n.md", tabs);
    });

    /// <summary>The second merge judge's nit 1, and the red team's nit 2 on
    /// round 19: a step of a waiting Reveal throws inside a folder's own load
    /// publication. In "the seat", a restore handler the test installs throws
    /// inside the seat's question. In "the next folder", the walk opens the
    /// next folder on the path, deep/mid, and a handler on that row throws as
    /// it opens, before its load starts. The folder's load listed its rows, so
    /// they stay listed, and the folder's failure line is not said. The Reveal
    /// ends there: a later whole-tree refresh that lists its row neither seats
    /// it nor moves the keys.</summary>
    [Theory]
    [InlineData("the seat")]
    [InlineData("the next folder")]
    public void ASeatThatThrowsLeavesItsFolderListed(string step) => StaThread.RunPumped(() =>
    {
        bool inTheSeat = step == "the seat";
        string revealed = inTheSeat ? "docs/n.md" : "deep/mid/n2.md";
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        FileTreeNodeViewModel folder = shell.Row(inTheSeat ? "docs" : "deep");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface(revealed));
        shell.Mark();
        FileTreeNodeViewModel? next = null;
        bool threw = false;
        void Throw() => throw new InvalidOperationException("a restore handler throws inside the seat");
        void ThrowAsItOpens(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(FileTreeNodeViewModel.IsExpanded))
            {
                threw = true;
                throw new InvalidOperationException("a handler throws as deep/mid opens");
            }
        }

        void WatchTheNextFolder(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (next is null
                && e.PropertyName == nameof(FileTreeNodeViewModel.Children)
                && folder.Children.FirstOrDefault(child => child.Path == "deep/mid") is { } mid)
            {
                next = mid;
                next.PropertyChanged += ThrowAsItOpens;
            }
        }

        if (inTheSeat)
        {
            shell.Sidebar.TreeSelectionRestored += Throw;
        }
        else
        {
            folder.PropertyChanged += WatchTheNextFolder;
        }

        try
        {
            shell.ReleaseTreeWork();
            shell.SettleLoads();
        }
        finally
        {
            shell.Sidebar.TreeSelectionRestored -= Throw;
            folder.PropertyChanged -= WatchTheNextFolder;
            if (next is not null)
            {
                next.PropertyChanged -= ThrowAsItOpens;
            }
        }

        Assert.True(inTheSeat || threw, "premise: deep/mid never opened, so nothing threw");
        Assert.Equal(FileTreeChildLoadState.Loaded, folder.ChildLoadState);
        Assert.Contains(folder.Children, child => child.Path == (inTheSeat ? "docs/n.md" : "deep/mid"));
        Assert.DoesNotContain(
            shell.SaidSinceMark.Select(line => SlateUniffiMethods.A11yRender(line).Text),
            text => text.Contains("Could not load", StringComparison.Ordinal));

        shell.Sidebar.Refresh();
        shell.SettleLoads();

        _ = shell.Row(revealed);
        Assert.Equal("tree row a.md", shell.KeysAt);
        shell.AssertNeverSeated(revealed);
    });

    /// <summary>Plan 47 CB-46 (#1955 comment 7247345922, item 2): a restore
    /// handler asks a second Reveal from inside the seat's question, while
    /// that Reveal's folder is held, and then throws. The second Reveal took a
    /// newer intent, so the caught throw ends only the seat that threw. The
    /// second Reveal's deferred pass runs and starts its folder's load, and it
    /// seats once its folder lists. Main ended it with the first: its folder
    /// never loaded and nothing seated.</summary>
    [Fact]
    public void ARevealAskedFromAThrowingSeatSeatsWhenItsFolderLists() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        FileTreeNodeViewModel deep = shell.Row("deep");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Mark();
        bool asked = false;
        void AskAndThrow()
        {
            if (asked)
            {
                return;
            }

            asked = true;
            shell.HoldTreeWork();
            Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("deep/sibling.md"));
            throw new InvalidOperationException("a restore handler asks a Reveal, then throws inside the seat");
        }

        shell.Sidebar.TreeSelectionRestored += AskAndThrow;
        try
        {
            shell.ReleaseTreeWork();
            Assert.True(PumpedDispatcher.PumpUntil(() => asked), "premise: docs never listed, so its seat never asked");
            Assert.True(
                PumpedDispatcher.PumpUntil(() => deep.ChildLoadState == FileTreeChildLoadState.Loading),
                $"the second Reveal's folder never started its load; it is {deep.ChildLoadState}");
            shell.ReleaseTreeWork();
            shell.SettleLoads();
        }
        finally
        {
            shell.Sidebar.TreeSelectionRestored -= AskAndThrow;
        }

        Assert.Equal(FileTreeChildLoadState.Loaded, shell.Row("docs").ChildLoadState);
        shell.AssertNeverSeated("docs/n.md");
        shell.AssertLandedOnceOn("deep/sibling.md", opens: "deep/sibling.md", said: "Selected: sibling.md");
    });

    /// <summary>Plan 47 CB-46 (the red team's L1 on 27ae92b3..88f5d31a): docs/n.md
    /// seats when docs lists, and its open asks a second Reveal, of
    /// deep/mid/n2.md. That Reveal's deferred pass runs in the same step, and
    /// its own walk throws as it opens deep, before deep's load starts. The
    /// Reveal whose own walk threw ends there: deep's load never starts and
    /// deep/mid/n2.md never seats. Before the fix the helper saw a newer intent
    /// and ran the pass again, so the second Reveal survived its own throw,
    /// loaded deep and went on down its path.</summary>
    [Fact]
    public void ARevealWhoseOwnDeferredPassThrowsEndsThere() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        FileTreeNodeViewModel deep = shell.Row("deep");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Mark();
        bool asked = false;
        bool threw = false;
        void AskFromTheOpen(object? sender, (string Path, WorkspaceOpenTarget Target, bool FocusEditor) request)
        {
            if (!asked && request.Path == "docs/n.md")
            {
                asked = true;
                Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("deep/mid/n2.md"));
            }
        }

        void ThrowAsDeepOpens(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!threw && e.PropertyName == nameof(FileTreeNodeViewModel.IsExpanded))
            {
                threw = true;
                throw new InvalidOperationException("a handler throws as deep opens");
            }
        }

        shell.Sidebar.OpenTargetRequested += AskFromTheOpen;
        deep.PropertyChanged += ThrowAsDeepOpens;
        try
        {
            shell.ReleaseTreeWork();
            shell.SettleLoads();
        }
        finally
        {
            shell.Sidebar.OpenTargetRequested -= AskFromTheOpen;
            deep.PropertyChanged -= ThrowAsDeepOpens;
        }

        Assert.True(asked, "premise: docs/n.md never seated, so its open never asked the second Reveal");
        Assert.True(threw, "premise: the second Reveal's walk never opened deep, so nothing threw");
        Assert.Equal("docs/n.md", shell.Sidebar.SelectedNode?.Path);
        Assert.True(
            deep.ChildLoadState == FileTreeChildLoadState.Unloaded,
            $"the Reveal whose own walk threw went on and loaded deep; deep is {deep.ChildLoadState}");
        shell.AssertNeverSeated("deep/mid/n2.md");
    });

    /// <summary>Plan 47 CB-46 (#1955 comment 7247345922, item 3): a step of a
    /// waiting Reveal throws inside the whole-tree publication or inside
    /// Expand loaded folders, which had no catch of their own for it. In "the
    /// whole-tree refresh", a refresh that cancelled the Reveal's folder load
    /// lists the folder and its seat throws. In "Expand loaded folders' step",
    /// the run lists the folder and its seat throws. In "Expand loaded
    /// folders' last step", the run lists deep, and the step after the run
    /// opens deep/mid, whose handler throws as it opens. Each throw is logged
    /// and the Reveal ends: no failure line is said or shown, the refresh's
    /// waiter and the run complete, and a later publication that lists the
    /// row neither seats it nor moves the keys. Main said "Could not load
    /// files." and faulted the refresh's waiter, said "Could not expand loaded
    /// folders.", or let the last step's throw fault the run.</summary>
    [Theory]
    [InlineData("the whole-tree refresh")]
    [InlineData("Expand loaded folders' step")]
    [InlineData("Expand loaded folders' last step")]
    public void AStepThatThrowsInTheWholeTreeOrExpandLoadedKeepsWhatItPublishedAndEndsTheReveal(string step) => StaThread.RunPumped(() =>
    {
        bool lastStep = step == "Expand loaded folders' last step";
        string revealed = lastStep ? "deep/mid/n2.md" : "docs/n.md";
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        FileTreeNodeViewModel deep = shell.Row("deep");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface(revealed));
        shell.Mark();
        FileTreeNodeViewModel? mid = null;
        bool threw = false;
        void ThrowInTheSeat()
        {
            if (!threw)
            {
                threw = true;
                throw new InvalidOperationException("a restore handler throws inside the seat");
            }
        }

        void ThrowAsItOpens(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!threw && e.PropertyName == nameof(FileTreeNodeViewModel.IsExpanded))
            {
                threw = true;
                throw new InvalidOperationException("a handler throws as deep/mid opens");
            }
        }

        void WatchTheNextFolder(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (mid is null
                && e.PropertyName == nameof(FileTreeNodeViewModel.Children)
                && deep.Children.FirstOrDefault(child => child.Path == "deep/mid") is { } next)
            {
                mid = next;
                mid.PropertyChanged += ThrowAsItOpens;
            }
        }

        Task work;
        if (step == "the whole-tree refresh")
        {
            work = shell.Sidebar.RefreshAsync();
        }
        else
        {
            shell.Sidebar.ExpandLoadedCommand.Execute(null);
            work = shell.Sidebar.ExpandLoadedCompletion;
        }

        if (lastStep)
        {
            deep.PropertyChanged += WatchTheNextFolder;
        }
        else
        {
            shell.Sidebar.TreeSelectionRestored += ThrowInTheSeat;
        }

        try
        {
            Assert.False(work.IsCompleted, $"premise: {step} finished before its tree work was released");
            shell.ReleaseTreeWork();
            Assert.True(PumpedDispatcher.PumpUntil(() => work.IsCompleted), $"{step} never finished");
        }
        finally
        {
            shell.Sidebar.TreeSelectionRestored -= ThrowInTheSeat;
            deep.PropertyChanged -= WatchTheNextFolder;
            if (mid is not null)
            {
                mid.PropertyChanged -= ThrowAsItOpens;
            }
        }

        Assert.True(threw, $"premise: nothing threw in {step}");
        Assert.True(
            work.IsCompletedSuccessfully,
            $"{step} ended {work.Status}: {work.Exception?.GetBaseException().Message}");
        Assert.DoesNotContain(
            shell.SaidSinceMark.Select(line => SlateUniffiMethods.A11yRender(line).Text),
            text => text.Contains("Could not", StringComparison.Ordinal));
        Assert.DoesNotContain("Could not", shell.Sidebar.Status, StringComparison.Ordinal);
        Assert.False(shell.Sidebar.IsExpandingLoaded, "Expand loaded folders still reads as running");

        shell.SettleLoads();
        shell.Sidebar.Refresh();
        shell.SettleLoads();

        _ = shell.Row(revealed);
        shell.AssertNeverSeated(revealed);
    });

    /// <summary>Plan 47 CB-46 (#1955 comment 7247345922, found on the way): a
    /// seat that throws inside the whole-tree publication leaves the rest of
    /// that publication to run. b.md is checked and then deleted; the refresh
    /// that lists the Reveal's folder no longer lists b.md, so its check
    /// projection drops the check, and the count says no file is checked.
    /// Main's throw skipped the projection (and the selection's reconcile
    /// before it), so the count still said one file was checked for a row
    /// the tree no longer showed.</summary>
    [Fact]
    public void AThrowingSeatInTheWholeTreePublicationLetsItsCheckProjectionRun() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.SelectAndFocusRow("a.md");
        Assert.True(shell.Sidebar.ToggleBatchSelection(shell.Row("b.md")));
        Assert.Equal(1, shell.Sidebar.BatchSelectionCount);
        shell.Host.Session.DeleteFile("b.md");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Mark();
        bool threw = false;
        void ThrowInTheSeat()
        {
            if (!threw)
            {
                threw = true;
                throw new InvalidOperationException("a restore handler throws inside the seat");
            }
        }

        Task refresh = shell.Sidebar.RefreshAsync();
        shell.Sidebar.TreeSelectionRestored += ThrowInTheSeat;
        try
        {
            shell.ReleaseTreeWork();
            Assert.True(PumpedDispatcher.PumpUntil(() => refresh.IsCompleted), "the refresh never finished");
        }
        finally
        {
            shell.Sidebar.TreeSelectionRestored -= ThrowInTheSeat;
        }

        Assert.True(threw, "premise: the refresh never listed docs/n.md, so its seat never threw");
        Assert.DoesNotContain(shell.Sidebar.RootNodes, node => node.Path == "b.md");
        Assert.Equal(0, shell.Sidebar.BatchSelectionCount);
    });

    /// <summary>A canvas of one text card, for the convert facts.</summary>
    private const string CardsCanvas =
        """{"nodes":[{"id":"card","type":"text","text":"A card.","x":0,"y":0,"width":240,"height":140}],"edges":[]}""";

    /// <summary>The second merge judge's minor 3, the graph arm: a create from a
    /// Connections ghost row runs on the workspace's create worker, and its
    /// landing waits behind the dispatcher while a Reveal of docs/n.md is asked
    /// and waits on its held folder. The create took its number at its
    /// gesture, so the Reveal is newer: the landing lists the note, ends
    /// nothing and opens nothing, and the Reveal seats when the folder
    /// lists.</summary>
    [Fact]
    public void AGraphCreateLandingAfterANewerRevealLeavesTheRevealToSeat() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true, ("ghosting.md", "# Ghosting\n\nLinks to [[made]].\n"));
        shell.Host.Workspace.GraphNoteCreator = shell.Sidebar;
        shell.Host.Workspace.OpenPath("ghosting.md");
        shell.Host.Settle();
        shell.Host.Workspace.ShowConnections();
        shell.SettleLeaf();
        GraphConnectionRow ghost = shell.Host.Workspace.Connections.Publication.Tree!.Outgoing.First(row => row.Kind == GraphNodeKind.Ghost);
        shell.FocusRowUnselected("a.md");
        shell.Mark();
        shell.HoldTreeWork();

        shell.Host.Workspace.Connections.Activate(ghost, newTab: false);
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        PumpedDispatcher.PumpUntilDrained(shell.Host.Workspace.DrainGraphNoteCreationForTests());
        PumpedDispatcher.Drain();
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "made.md")), "premise: the create wrote no note");
        _ = shell.Row("made.md");
        Assert.DoesNotContain(shell.Host.Workspace.ActiveGroup.Tabs, tab => tab.Path == "made.md");
        AssertTheRevealSeated(shell);
    });

    /// <summary>The second merge judge's minor 3, the canvas arm: Convert Card to
    /// Note writes its note through the canvas funnel, and its landing is
    /// posted to the dispatcher; a Reveal of docs/n.md is asked before it runs
    /// and waits on its held folder. The convert took its number at its
    /// gesture, so the Reveal is newer: the landing lists the note and ends
    /// nothing, and the Reveal seats when the folder lists.</summary>
    [Fact]
    public void ACanvasConvertLandingAfterANewerRevealLeavesTheRevealToSeat() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true, ("cards.canvas", CardsCanvas));
        CanvasDocumentViewModel document = shell.OpenCanvas("cards.canvas");
        shell.FocusRowUnselected("a.md");
        shell.Mark();
        shell.HoldTreeWork();

        bool completed = false;
        Assert.NotNull(document.CanvasConvertToNote("card", "carded.md", shell.Sidebar, completion: _ => completed = true));
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        Assert.True(PumpedDispatcher.PumpUntil(() => completed), "the convert never completed");
        PumpedDispatcher.Drain();
        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "carded.md")), "premise: the convert wrote no note");
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        _ = shell.Row("carded.md");
        AssertTheRevealSeated(shell);
    });

    /// <summary>The lead's addition to minor 3: a convert that passes the verb's
    /// own checks but that the canvas funnel refuses (a mode holds the canvas)
    /// still took its number at its gesture, as a trash that fails does. A
    /// Reveal of docs/n.md waiting on its held folder is older, so it ends
    /// unseated; the funnel's refusal is said as before, and no note is
    /// written.</summary>
    [Fact]
    public void ACanvasConvertTheFunnelRefusesStillEndsAnOlderWaitingReveal() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true, ("cards.canvas", CardsCanvas));
        CanvasDocumentViewModel document = shell.OpenCanvas("cards.canvas");
        shell.FocusRowUnselected("a.md");
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.Mark();
        int rendered = shell.Host.RenderedAnnounced.Count;
        document.Funnel.SetModeToken(new object());

        Assert.Null(document.CanvasConvertToNote("card", "carded.md", shell.Sidebar));
        document.AnnouncerForTests.FlushForTests();
        string refusal = SlateUniffiMethods.A11yRender(
            new A11yEvent.Canvas(new CanvasA11yEvent.CanvasBlocked(new CanvasBlockedReason.ModeBusy()))).Text;
        Assert.Contains(shell.Host.RenderedAnnounced.Skip(rendered), line => line.Text == refusal);
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.Equal("tree row a.md", shell.KeysAt);
        shell.AssertNeverSeated("docs/n.md");
        Assert.DoesNotContain(shell.SaidSinceMark, line => line is A11yEvent.RowSelected);
        Assert.False(File.Exists(Path.Combine(shell.Host.Root, "carded.md")), "a refused convert wrote its note");
    });

    /// <summary>The red team's nit 3 on round 19: a graph create from a
    /// Connections ghost row that nothing supersedes, on the production
    /// sidebar (the facts elsewhere use creators whose landing always answers
    /// that it is the newest). Its landing answers so, and the workspace opens
    /// the note it made.</summary>
    [Fact]
    public void AGraphCreateNothingSupersedesOpensItsNote() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true, ("ghosting.md", "# Ghosting\n\nLinks to [[made]].\n"));
        shell.Host.Workspace.GraphNoteCreator = shell.Sidebar;
        shell.Host.Workspace.OpenPath("ghosting.md");
        shell.Host.Settle();
        shell.Host.Workspace.ShowConnections();
        shell.SettleLeaf();
        GraphConnectionRow ghost = shell.Host.Workspace.Connections.Publication.Tree!.Outgoing.First(row => row.Kind == GraphNodeKind.Ghost);
        shell.FocusRowUnselected("a.md");
        shell.Mark();

        shell.Host.Workspace.Connections.Activate(ghost, newTab: false);
        PumpedDispatcher.PumpUntilDrained(shell.Host.Workspace.DrainGraphNoteCreationForTests());
        PumpedDispatcher.Drain();
        shell.SettleLoads();

        Assert.True(File.Exists(Path.Combine(shell.Host.Root, "made.md")), "premise: the create wrote no note");
        _ = shell.Row("made.md");
        Assert.Equal("made.md", shell.Host.Workspace.ActiveGroup.ActiveTab?.Path);
    });

    /// <summary>A canvas of a text card and a file card, for the convert that
    /// its own checks refuse.</summary>
    private const string MixedCardsCanvas =
        """{"nodes":[{"id":"card","type":"text","text":"A card.","x":0,"y":0,"width":240,"height":140},{"id":"filecard","type":"file","file":"a.md","x":300,"y":0,"width":240,"height":140}],"edges":[]}""";

    /// <summary>The red team's nit 3 on round 19: a convert that its own checks
    /// refuse before the funnel (a path that does not end in .md, or a card
    /// that is not text) is no gesture that takes an intent. A Reveal of
    /// docs/n.md waiting on its held folder survives it and seats when the
    /// folder lists; the refusal is said as before, and no note is
    /// written.</summary>
    [Theory]
    [InlineData("a path not ending in .md")]
    [InlineData("a card that is not text")]
    public void ACanvasConvertItsOwnChecksRefuseLeavesAWaitingRevealToSeat(string refusal) => StaThread.RunPumped(() =>
    {
        bool path = refusal == "a path not ending in .md";
        using var shell = new RevealShell(heldTreeWork: true, ("cards.canvas", MixedCardsCanvas));
        CanvasDocumentViewModel document = shell.OpenCanvas("cards.canvas");
        shell.FocusRowUnselected("a.md");
        shell.Mark();
        int rendered = shell.Host.RenderedAnnounced.Count;
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));

        Assert.Null(document.CanvasConvertToNote(path ? "card" : "filecard", path ? "carded.txt" : "filed.md", shell.Sidebar));
        document.AnnouncerForTests.FlushForTests();
        string said = SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(path
            ? new CanvasA11yEvent.CanvasBlocked(new CanvasBlockedReason.NotePathMustEndInMd())
            : new CanvasA11yEvent.CanvasStatus(new CanvasStatusNote.OnlyTextCardsConvert()))).Text;
        Assert.Contains(shell.Host.RenderedAnnounced.Skip(rendered), line => line.Text == said);
        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.False(File.Exists(Path.Combine(shell.Host.Root, path ? "carded.txt" : "filed.md")), "a refused convert wrote its note");
        AssertTheRevealSeated(shell);
    });

    /// <summary>The Reveal of docs/n.md seated once: the keys and the selection
    /// on its row, its note opened, and its selection line said once.</summary>
    private static void AssertTheRevealSeated(RevealShell shell)
    {
        Assert.Equal("tree row docs/n.md", shell.KeysAt);
        shell.AssertSelectedOnBothHalves("docs/n.md");
        Assert.Equal(["docs/n.md"], shell.OpensSinceMark);
        Assert.Equal(
            ["Selected: n.md"],
            shell.SaidSinceMark.Where(line => line is A11yEvent.RowSelected).Select(line => SlateUniffiMethods.A11yRender(line).Text));
    }

    /// <summary>The red team's minor 7: a Reveal asked from inside the seat's
    /// own landing (as the window's restore runs). The seat's own open is not
    /// the reader's open, so it does not end that newer Reveal, which seats
    /// after it.</summary>
    [Fact]
    public void ARevealAskedFromTheSeatsOwnLandingSeatsAfterIt() => StaThread.RunPumped(() =>
    {
        using var shell = new RevealShell(heldTreeWork: true);
        shell.OpenAndParkKeysInTheEditor();
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        bool asked = false;
        shell.Host.Shell.FilesTree.GotKeyboardFocus += (_, _) =>
        {
            if (!asked)
            {
                asked = true;
                _ = shell.Host.Workspace.RevealConnectionsRowFromSurface("b.md");
            }
        };

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.True(asked, "premise: the seat's landing never reached the Files tree");
        Assert.Equal(["docs/n.md", "b.md"], shell.OpensSinceMark);
        Assert.Equal("b.md", shell.Sidebar.SelectedNode?.Path);
        Assert.True(shell.Row("b.md").IsSelected, "b.md's node does not hold the selection");
        Assert.Equal("tree row b.md", shell.KeysAt);
    });

    /// <summary>The reader works in the editor that holds the keys: types a
    /// letter, or moves the caret one character with the command an arrow key
    /// runs, changing no text.</summary>
    private static void MoveInTheEditor(ICSharpCode.AvalonEdit.Editing.TextArea area, string move)
    {
        if (move == "typing")
        {
            area.PerformTextInput("x");
            return;
        }

        object? version = area.Document.Version;
        int offset = area.Caret.Offset;
        RoutedUICommand arrow = offset < area.Document.TextLength
            ? System.Windows.Documents.EditingCommands.MoveRightByCharacter
            : System.Windows.Documents.EditingCommands.MoveLeftByCharacter;
        arrow.Execute(null, area);
        Assert.NotEqual(offset, area.Caret.Offset);
        Assert.Equal(version, area.Document.Version);
    }

    private static void Invoke(UIElement element) =>
        ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(element).GetPattern(PatternInterface.Invoke)).Invoke();

    /// <summary>The shown shell over a vault with folders, a folder note and a
    /// tagged note, with a real Files sidebar attached through the lifecycle's
    /// own setter, its opens sent to the workspace as the lifecycle sends them,
    /// and every Reveal routed to it as the lifecycle binds it.</summary>
    private sealed class RevealShell : IDisposable
    {
        /// <summary>A bibliography with one entry and the vault setting that names it, for
        /// the citation sheets.</summary>
        public static readonly (string Path, string Text)[] CitationSources =
        [
            ("library.bib", "@article{knuth1984,\n title={Literate Programming},\n author={Knuth, Donald E.},\n year={1984}\n}\n"),
            ("slate.json", "{\"citations\":{\"bibliography\":\"library.bib\"}}"),
        ];

        private static readonly (string Path, string Text)[] Notes =
        [
            ("a.md", "# A\n"),
            ("b.md", "# B\n"),
            ("docs/n.md", "# N\n"),
            ("docs/other.md", "# Other\n"),
            ("deep/mid/n2.md", "# N2\n"),
            ("deep/sibling.md", "# Sibling\n"),
            ("park/here.md", "# Here\n\nThe reader's note.\n"),
            ("fn/sub/sub.md", "# Sub\n\nThe folder note.\n"),
            ("fn/sub/x.md", "# X\n"),
            ("tagged.md", "# Tagged\n\n#alpha\n"),
            ("start.md", "# Start\n\nLinks to [[n]].\n"),
        ];

        private readonly List<IInputElement> _focus;
        private int _focusMark;
        private int _opensMark;
        private int _saidMark;
        private TaskCompletionSource? _treeGate;
        private QuickSwitcherViewModel? _quickOpen;

        public RevealShell(bool heldTreeWork = false, params (string Path, string Text)[] extraNotes)
        {
            Host = ShownShell.WithNavigationDecision(
                (tab, item) => NavigationDecision?.Invoke(tab, item) ?? WorkspaceDirtyNavigationDecision.Cancel,
                [.. Notes, .. extraNotes]);
            Host.Workspace.IsRightPaneVisible = false;
            Sidebar = new FilesSidebarViewModel(
                Host.Session,
                Said.Add,
                vaultRoot: Host.Root,
                localAppDataRoot: Path.Combine(Host.Root, "device-state"),
                copyText: Copied.Add,
                treeWorker: heldTreeWork ? new Func<Action, CancellationToken, Task>(RunTreeWork) : null);
            PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion);
            SetFileSidebar(Sidebar);
            Host.Workspace.GraphRevealInSidebar = Sidebar.SelectPathFromSurface;
            Sidebar.OpenTargetRequested += (_, request) =>
            {
                Opens.Add(request.Path);
                Host.Workspace.OpenPath(request.Path, request.Target, fromSelection: !request.FocusEditor);
            };
            // Every open reaches the lifecycle's own handler, subscribed as
            // InitializeWorkspace subscribes it (a workspace attached through
            // the setter has none).
            Host.Workspace.FileOpened += (EventHandler<string>)Delegate.CreateDelegate(
                typeof(EventHandler<string>),
                Host.Lifecycle,
                typeof(VaultLifecycleViewModel).GetMethod("Workspace_FileOpened", BindingFlags.NonPublic | BindingFlags.Instance)
                    ?? throw new InvalidOperationException("The lifecycle's open handler is gone"));
            // Plan 47 CB-46 PR 46-21b (#2094): so do the open's ask and its answer.
            RelayToTheLifecycle("OpenAsked", "Workspace_OpenAsked");
            RelayToTheLifecycle("OpenAnswered", "Workspace_OpenAnswered");
            Host.Settle();
            _focus = Host.RecordFocusChanges();
        }

        public IReadOnlyList<string> OpensSinceMark => [.. Opens.Skip(_opensMark)];

        /// <summary>The workspace's tabs by path, the active one marked.</summary>
        public string Tabs => string.Join(
            " | ",
            Host.Workspace.ActiveGroup.Tabs.Select(tab => ReferenceEquals(tab, Host.Workspace.ActiveGroup.ActiveTab) ? $"*{tab.Path}" : tab.Path));

        /// <summary>The visible editor's text area.</summary>
        public UIElement Editor =>
            ShownShell.Descendants(Host.Shell).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(candidate => candidate.IsVisible);

        /// <summary>The reader selects the row at <paramref name="path"/> and
        /// puts the keys on it, as an arrow onto it does.</summary>
        public void SelectAndFocusRow(string path)
        {
            FileTreeNodeViewModel row = Row(path);
            Sidebar.SelectedNode = row;
            Host.Shell.UpdateLayout();
            TreeViewItem? container = ContainerOf(row);
            Assert.True(container is not null && container.Focus(), $"premise: {path}'s row did not take the keys");
            PumpedDispatcher.Drain();
        }

        /// <summary>A key pressed where the keys are, through the window's
        /// routes, with nothing pumped after it.</summary>
        public bool PressWithoutPumping(Key key)
        {
            var target = (UIElement)Keyboard.FocusedElement;
            PresentationSource source = PresentationSource.FromVisual(target)!;
            var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(preview);
            if (preview.Handled)
            {
                return true;
            }

            var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent };
            target.RaiseEvent(down);
            return down.Handled;
        }

        /// <summary>Where the keys are, described.</summary>
        public string KeysAt => Describe(Keyboard.FocusedElement);

        /// <summary>The File actions pane's button that says
        /// <paramref name="content"/>, the pane expanded.</summary>
        public Button FileActionsButton(string content)
        {
            Host.Shell.SidebarFileActionsExpander.IsExpanded = true;
            Host.Shell.UpdateLayout();
            return ShownShell.Descendants(Host.Shell.SidebarFileActionsExpander).OfType<Button>()
                .Single(candidate => candidate.IsVisible && Equals(candidate.Content, content));
        }

        /// <summary>The reader puts the keys on the row at
        /// <paramref name="path"/> without selecting it, as a landing
        /// does.</summary>
        public void FocusRowUnselected(string path)
        {
            Host.Shell.UpdateLayout();
            TreeViewItem? container = ContainerOf(Row(path));
            Assert.True(container is not null && LandingTreeViewItem.FocusUnselected(container), $"premise: {path}'s row did not take the keys");
            PumpedDispatcher.Drain();
        }

        /// <summary>A late seat's silent arm: since the mark nothing moved the
        /// keys, opened or was said, the tabs are <paramref name="tabs"/>, and
        /// the row at <paramref name="path"/> holds the selection on both
        /// halves.</summary>
        public void AssertSilentlySelected(string path, string tabs)
        {
            Assert.Empty(FocusChanges);
            Assert.Empty(OpensSinceMark);
            Assert.Empty(SaidSinceMark);
            Assert.Equal(tabs, Tabs);
            AssertSelectedOnBothHalves(path);
        }

        /// <summary>The row at <paramref name="path"/> holds the selection on
        /// both halves.</summary>
        public void AssertSelectedOnBothHalves(string path)
        {
            FileTreeNodeViewModel row = Row(path);
            Assert.Same(row, Sidebar.SelectedNode);
            Assert.True(row.IsSelected, $"{path}'s node does not hold the selection");
            Host.Shell.UpdateLayout();
            TreeViewItem? container = ContainerOf(row);
            Assert.True(container is not null && container.IsSelected, $"{path}'s container is not selected");
            Assert.Same(row, Tree.SelectedItem);
        }

        public ShownShell Host { get; }

        public FilesSidebarViewModel Sidebar { get; }

        public List<A11yEvent> Said { get; } = [];

        public List<string> Opens { get; } = [];

        /// <summary>Plan 47 CB-46 PR 46-21b (#2094): the answer an open's unsaved
        /// prompt gets; none answers Cancel, the workspace's own default.</summary>
        public Func<WorkspaceTabViewModel, WorkspaceItemState, WorkspaceDirtyNavigationDecision>? NavigationDecision { get; set; }

        /// <summary>What the sidebar copied (Copy path, Copy link), in order.</summary>
        public List<string> Copied { get; } = [];

        public IReadOnlyList<IInputElement> FocusChanges => [.. _focus.Skip(_focusMark)];

        public IReadOnlyList<A11yEvent> SaidSinceMark => [.. Said.Skip(_saidMark)];

        private TreeView Tree => Host.Shell.FilesTree;

        public void Mark()
        {
            PumpedDispatcher.Drain();
            _focusMark = _focus.Count;
            _opensMark = Opens.Count;
            _saidMark = Said.Count;
        }

        public void HoldTreeWork() =>
            Volatile.Write(ref _treeGate, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public void ReleaseTreeWork() => Interlocked.Exchange(ref _treeGate, null)?.TrySetResult();

        /// <summary>Plan 47 CB-46 PR 46-21b (#2094): the reader on a.md's row; New note
        /// writes Untitled.md, arms its rename and opens it, its tree publication held;
        /// the reader types in it, so its tab has unsaved changes.</summary>
        public void CreateANoteAndTypeInItWhileItsPublicationIsHeld()
        {
            SelectAndFocusRow("a.md");
            HoldTreeWork();
            Sidebar.CreateNoteCommand.Execute(null);
            Assert.True(File.Exists(Path.Combine(Host.Root, "Untitled.md")), "premise: New note wrote no note");
            PumpedDispatcher.Drain();
            WorkspaceTabViewModel? tab = Host.Workspace.ActiveGroup.ActiveTab;
            Assert.NotNull(tab);
            Assert.Equal("Untitled.md", tab.Path);
            var area = (ICSharpCode.AvalonEdit.Editing.TextArea)EditorOf("Untitled.md");
            Assert.True(area.Focus(), "premise: Untitled.md's editor did not take the keys");
            area.PerformTextInput("x");
            PumpedDispatcher.Drain();
            Assert.True(tab.IsDirty, "premise: typing left Untitled.md's tab without unsaved changes");
        }

        /// <summary>Plan 47 CB-46 PR 46-21b (#2094): the held tree work released and its
        /// publication run under a thread-modal loop, as it runs under the unsaved
        /// prompt's message box.</summary>
        public void PublishTheHeldTreeWorkUnderAModalLoop()
        {
            ComponentDispatcher.PushModal();
            try
            {
                Assert.True(Host.Shell.ModalLoops.IsModalLoopActive, "premise: the shell sees no modal loop");
                ReleaseTreeWork();
                SettleLoads();
            }
            finally
            {
                ComponentDispatcher.PopModal();
            }
        }

        /// <summary>How many times "Selected: ..." was said for the row at
        /// <paramref name="path"/> since the mark.</summary>
        public int SelectedLinesSinceMark(string path) =>
            SaidSinceMark.Count(line => line is A11yEvent.RowSelected
                && SlateUniffiMethods.A11yRender(line).Text == $"Selected: {Path.GetFileName(path)}");

        /// <summary>Releases the held tree work and waits, without pumping, until
        /// the worker has posted its publication to the window's dispatcher at
        /// Normal priority, so the publication runs ahead of anything queued at
        /// Input priority.</summary>
        public void ReleaseTreeWorkUntilItsPublicationIsQueued()
        {
            int posted = 0;
            int window = Environment.CurrentManagedThreadId;
            void OnPosted(object? sender, DispatcherHookEventArgs e)
            {
                if (Environment.CurrentManagedThreadId != window && e.Operation.Priority == DispatcherPriority.Normal)
                {
                    _ = Interlocked.Increment(ref posted);
                }
            }

            DispatcherHooks hooks = Host.Shell.Dispatcher.Hooks;
            hooks.OperationPosted += OnPosted;
            try
            {
                ReleaseTreeWork();
                Assert.True(
                    SpinWait.SpinUntil(() => Volatile.Read(ref posted) > 0, TimeSpan.FromSeconds(10)),
                    "the held tree work never posted its publication");
            }
            finally
            {
                hooks.OperationPosted -= OnPosted;
            }
        }

        /// <summary>The visible editor of the tab showing <paramref name="path"/>.</summary>
        public UIElement EditorOf(string path) =>
            ShownShell.Descendants(Host.Shell).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>()
                .Single(area => area.IsVisible && TabOf(area)?.Path == path);

        private static WorkspaceTabViewModel? TabOf(DependencyObject element)
        {
            for (DependencyObject? up = element; up is not null; up = VisualTreeHelper.GetParent(up))
            {
                if (up is FrameworkElement { DataContext: WorkspaceTabViewModel tab })
                {
                    return tab;
                }
            }

            return null;
        }

        private Task RunTreeWork(Action work, CancellationToken token) =>
            Volatile.Read(ref _treeGate) is { } gate ? RunAfter(gate.Task, work, token) : Task.Run(work, token);

        private static async Task RunAfter(Task gate, Action work, CancellationToken token)
        {
            // Bounded and off the fact's thread; the host's Dispose completes
            // the gate, and the fact asserts on its own thread.
            await gate.WaitAsync(Parks.Bound, token).ConfigureAwait(false);
            await Task.Run(work, token).ConfigureAwait(false);
        }

        /// <summary>The canvas at <paramref name="path"/> opened, and loaded
        /// ready to edit.</summary>
        public CanvasDocumentViewModel OpenCanvas(string path)
        {
            Host.Workspace.OpenPath(path);
            Host.Settle();
            CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(Host.Workspace.ActiveGroup.ActiveTab?.Canvas);
            Assert.True(PumpedDispatcher.PumpUntil(() => document.CurrentLoadedForModeEntry is not null), "the canvas never loaded ready to edit");
            Host.Settle();
            return document;
        }

        /// <summary>A note of its own, opened in a tab of its own, with the keys
        /// in its editor; the logs marked from there.</summary>
        public void OpenAndParkKeysInTheEditor(string note = "park/here.md")
        {
            Host.Workspace.OpenPath(note);
            Host.Settle();
            var area = ShownShell.Descendants(Host.Shell).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(candidate => candidate.IsVisible);
            Assert.True(area.Focus(), "premise: the editor did not take the keys");
            Mark();
        }

        /// <summary>Quick Open over the shell's session, attached on first use. Its open and
        /// its dismissal run the lifecycle's own handlers, subscribed before the window's, as
        /// <c>VaultLifecycleViewModel</c> subscribes them.</summary>
        public QuickSwitcherViewModel QuickOpen => _quickOpen ??= AttachQuickOpen();

        /// <summary>The vault's citation seed, its bibliography and the open note's citations,
        /// loaded.</summary>
        public void LoadTheCitationSources()
        {
            WorkspaceViewModel workspace = Host.Workspace;
            PumpedDispatcher.PumpUntilDrained(workspace.SeedWorkForTests);
            workspace.Bibliography.EnsureLoaded();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => workspace.Bibliography.Entries.Count > 0, TimeSpan.FromSeconds(15)),
                "premise: the bibliography never published its entry");
            PumpedDispatcher.PumpUntilDrained(workspace.Citations.WhenAllWorkDrained());
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => workspace.Citations.Path == workspace.ActiveGroup.ActiveTab?.Path && !workspace.Citations.IsLoading,
                    TimeSpan.FromSeconds(15)),
                "premise: the open note's citations never loaded");
            Host.Settle();
        }

        /// <summary><paramref name="note"/> opened, the keys on its header's
        /// folder segment <paramref name="segment"/>; the logs marked from
        /// there.</summary>
        public Button OpenAndParkKeysOnASegment(string note, string segment)
        {
            Host.Workspace.OpenPath(note);
            Host.Settle();
            return KeysOnTheSegment(note, segment);
        }

        /// <summary>The keys on the header's folder segment
        /// <paramref name="segment"/> of the open <paramref name="note"/>; the
        /// logs marked from there.</summary>
        public Button KeysOnTheSegment(string note, string segment)
        {
            NoteHeaderView header = ShownShell.Descendants(Host.Shell).OfType<NoteHeaderView>()
                .Single(view => view.IsVisible && view.DataContext is WorkspaceTabViewModel tab && tab.Path == note);
            Button button = ShownShell.Descendants(header).OfType<Button>()
                .Single(candidate => candidate.IsVisible
                    && AutomationProperties.GetAutomationId(candidate) == "NoteHeaderFolder"
                    && ((candidate.Content as TextBlock)?.Text ?? AutomationProperties.GetName(candidate)) == segment);
            Assert.True(button.Focus(), "premise: the segment did not take the keys");
            Mark();
            return button;
        }

        /// <summary><paramref name="note"/> opened, the Connections leaf shown
        /// over it as the palette's Show connections shows it (following the
        /// open note), and the keys on its row for <paramref name="path"/>; the
        /// logs marked from there.</summary>
        public ConnectionsLeafView KeysOnTheConnectionsRowOf(string note, string path, out TreeViewItem row)
        {
            Host.RelayFocusBoundaries();
            Host.Workspace.OpenPath(note);
            Host.Settle();
            Host.Workspace.ShowConnections();
            SettleLeaf();
            ConnectionsLeafView surface = Host.Shell.ConnectionsLeafSurface;
            row = ShownShell.Descendants(surface.TreeForTests).OfType<TreeViewItem>()
                .First(item => item.IsVisible && item.DataContext is ConnectionsRowViewModel { Row: { } shown } && shown.Path == path);
            Assert.True(row.Focus(), $"premise: the Connections row for {path} did not take the keys");
            Mark();
            return surface;
        }

        public void SettleLoads()
        {
            for (int round = 0; round < 4; round++)
            {
                PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion);
                PumpedDispatcher.PumpUntilDrained(Sidebar.ChildExpansionCompletion);
                Host.Shell.UpdateLayout();
                PumpedDispatcher.Drain();
            }
        }

        public void SettleLeaf()
        {
            for (int pass = 0; pass < 3; pass++)
            {
                PumpedDispatcher.PumpUntilDrained(Host.Workspace.Connections.WhenAllWorkDrained());
                Host.Settle();
            }
        }

        /// <summary>After the first <paramref name="since"/> focus changes from
        /// the mark, the keys moved exactly once more, to the row at
        /// <paramref name="path"/>, and are there.</summary>
        public void AssertKeysMovedOnceTo(string path, int since)
        {
            TreeViewItem? container = ContainerOf(Row(path));
            Assert.True(container is not null, $"{path}'s row has no container");
            IInputElement[] moves = [.. FocusChanges.Skip(since)];
            string trail = string.Join(" -> ", moves.Select(Describe));
            Assert.True(container.IsKeyboardFocused, $"the keys are on {Describe(Keyboard.FocusedElement)}, not on {path}'s row; they went {trail}");
            Assert.True(moves.Length == 1 && ReferenceEquals(moves[0], container), $"the keys moved {moves.Length} times: {trail}");
        }

        public FileTreeNodeViewModel Row(string path) =>
            Every(Sidebar.RootNodes).Single(node => node.Path == path && !node.IsPlaceholder);

        /// <summary>The template flow's write reaches the lifecycle's own
        /// handler, subscribed as <c>InitializeWorkspace</c> subscribes it (a
        /// workspace attached through the setter has none).</summary>
        public void RaiseTemplateNoteWritten(string path)
        {
            var handler = (EventHandler<string>)Delegate.CreateDelegate(
                typeof(EventHandler<string>),
                Host.Lifecycle,
                typeof(VaultLifecycleViewModel).GetMethod("Workspace_TemplateNoteWritten", BindingFlags.NonPublic | BindingFlags.Instance)
                    ?? throw new InvalidOperationException("The lifecycle's template handler is gone"));
            Host.Workspace.TemplateNoteWritten += handler;
            var raise = (EventHandler<string>?)typeof(WorkspaceViewModel)
                .GetField(nameof(WorkspaceViewModel.TemplateNoteWritten), BindingFlags.NonPublic | BindingFlags.Instance)?
                .GetValue(Host.Workspace);
            Assert.NotNull(raise);
            raise(Host.Workspace, path);
        }

        /// <summary>The row at <paramref name="path"/> is selected on both
        /// halves and holds the keys after exactly one focus change, to it, with
        /// no note header element on the way; what it opened and said since the
        /// mark is <paramref name="opens"/> and <paramref name="said"/>.</summary>
        public void AssertLandedOnceOn(string path, string? opens, string said)
        {
            FileTreeNodeViewModel row = Row(path);
            Assert.Same(row, Sidebar.SelectedNode);
            Assert.True(row.IsSelected, $"{path}'s node does not hold the selection");
            Assert.Same(row, Tree.SelectedItem);
            TreeViewItem? container = ContainerOf(row);
            Assert.True(container is not null, $"{path}'s row has no container");
            Assert.True(container.IsSelected, $"{path}'s container is not selected");
            IReadOnlyList<IInputElement> moves = FocusChanges;
            string trail = string.Join(" -> ", moves.Select(Describe));
            Assert.True(container.IsKeyboardFocused, $"the keys are on {Describe(Keyboard.FocusedElement)}, not on {path}'s row; they went {trail}");
            Assert.DoesNotContain(moves, InHeader);
            Assert.True(moves.Count == 1 && ReferenceEquals(moves[0], container), $"the keys moved {moves.Count} times: {trail}");
            string[] expectedOpens = opens is null ? [] : [opens];
            Assert.Equal(expectedOpens, Opens.Skip(_opensMark));
            Assert.Equal(
                [said],
                SaidSinceMark.Where(line => line is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected)
                    .Select(line => SlateUniffiMethods.A11yRender(line).Text));
        }

        public void AssertNeverSeated(string path)
        {
            FileTreeNodeViewModel? row = Every(Sidebar.RootNodes).FirstOrDefault(node => node.Path == path && !node.IsPlaceholder);
            Assert.False(row?.IsSelected == true, $"{path}'s node holds the selection");
            Assert.NotEqual(path, Sidebar.SelectedNode?.Path);
            Assert.NotEqual(path, (Tree.SelectedItem as FileTreeNodeViewModel)?.Path);
            Assert.DoesNotContain(path, Opens.Skip(_opensMark));
            Assert.DoesNotContain(
                SaidSinceMark.Where(line => line is A11yEvent.RowSelected).Select(line => SlateUniffiMethods.A11yRender(line).Text),
                line => line == $"Selected: {Path.GetFileName(path)}");
            Assert.DoesNotContain(FocusChanges, focus => focus is TreeViewItem { DataContext: FileTreeNodeViewModel node } && node.Path == path);
        }

        private TreeViewItem? ContainerOf(FileTreeNodeViewModel node)
        {
            var path = new List<FileTreeNodeViewModel>();
            if (!PathTo(Sidebar.RootNodes, node, path))
            {
                return null;
            }

            ItemsControl owner = Tree;
            TreeViewItem? container = null;
            foreach (FileTreeNodeViewModel step in path)
            {
                container = owner.ItemContainerGenerator.ContainerFromItem(step) as TreeViewItem;
                if (container is null)
                {
                    return null;
                }

                owner = container;
            }

            return container;

            static bool PathTo(IEnumerable<FileTreeNodeViewModel> level, FileTreeNodeViewModel target, List<FileTreeNodeViewModel> path)
            {
                foreach (FileTreeNodeViewModel row in level)
                {
                    path.Add(row);
                    if (ReferenceEquals(row, target) || PathTo(row.Children, target, path))
                    {
                        return true;
                    }

                    path.RemoveAt(path.Count - 1);
                }

                return false;
            }
        }

        private static IEnumerable<FileTreeNodeViewModel> Every(IEnumerable<FileTreeNodeViewModel> level) =>
            level.SelectMany(node => Every(node.Children).Prepend(node));

        private static bool InHeader(IInputElement element)
        {
            DependencyObject? node = element as DependencyObject;
            while (node is not null)
            {
                if (node is NoteHeaderView)
                {
                    return true;
                }

                node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            }

            return false;
        }

        private static string Describe(IInputElement? element) => element switch
        {
            null => "nothing",
            TreeViewItem { DataContext: FileTreeNodeViewModel node } => $"tree row {node.Path}",
            TreeViewItem { DataContext: ConnectionsRowViewModel row } => $"Connections row {row.Row?.Path ?? row.Id}",
            FrameworkElement framework => $"{framework.GetType().Name} '{AutomationProperties.GetName(framework)}' ({AutomationProperties.GetAutomationId(framework)})",
            _ => element.GetType().Name,
        };

        /// <summary>The workspace's event <paramref name="workspaceEvent"/> reaches the
        /// lifecycle's own handler <paramref name="handler"/>, subscribed as
        /// <c>InitializeWorkspace</c> subscribes it (a workspace attached through the
        /// setter has none).</summary>
        private void RelayToTheLifecycle(string workspaceEvent, string handler)
        {
            EventInfo? raised = typeof(WorkspaceViewModel).GetEvent(workspaceEvent);
            MethodInfo? method = typeof(VaultLifecycleViewModel).GetMethod(handler, BindingFlags.NonPublic | BindingFlags.Instance);
            if (raised?.EventHandlerType is not { } type || method is null)
            {
                throw new InvalidOperationException($"The workspace's {workspaceEvent} or the lifecycle's {handler} is gone");
            }

            raised.AddEventHandler(Host.Workspace, Delegate.CreateDelegate(type, Host.Lifecycle, method));
        }

        private QuickSwitcherViewModel AttachQuickOpen()
        {
            var switcher = new QuickSwitcherViewModel(Host.Session, Host.Root, _ => { }, localAppDataRoot: Path.Combine(Host.Root, "device-state"));
            switcher.OpenRequested += LifecycleHandler<EventHandler<(string Path, WorkspaceOpenTarget Target)>>("QuickSwitcher_OpenRequested");
            switcher.Dismissed += LifecycleHandler<EventHandler>("QuickSwitcher_Dismissed");
            SetLifecycleField("_session", Host.Session);
            SetLifecycleField("_vaultPath", Host.Root);
            SetLifecycleQuickOpen(switcher);
            Host.Settle();
            return switcher;
        }

        private void DetachQuickOpen(QuickSwitcherViewModel switcher)
        {
            switcher.Dismiss();
            SetLifecycleQuickOpen(null);
            SetLifecycleField("_session", null);
            SetLifecycleField("_vaultPath", string.Empty);
            PumpedDispatcher.Drain();
            switcher.Dispose();
        }

        private T LifecycleHandler<T>(string name)
            where T : Delegate =>
            (T)Delegate.CreateDelegate(
                typeof(T),
                Host.Lifecycle,
                typeof(VaultLifecycleViewModel).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                    ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone"));

        private void SetLifecycleField(string name, object? value) =>
            (typeof(VaultLifecycleViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone"))
            .SetValue(Host.Lifecycle, value);

        private void SetLifecycleQuickOpen(QuickSwitcherViewModel? switcher) =>
            (typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.QuickSwitcher), BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException("VaultLifecycleViewModel.QuickSwitcher is gone"))
            .SetValue(Host.Lifecycle, switcher);

        private void SetFileSidebar(FilesSidebarViewModel? sidebar) =>
            (typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.FileSidebar), BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException("FileSidebar is gone"))
            .SetValue(Host.Lifecycle, sidebar);

        public void Dispose()
        {
            ReleaseTreeWork();
            try
            {
                if (_quickOpen is { } quickOpen)
                {
                    DetachQuickOpen(quickOpen);
                }

                SetFileSidebar(null);
                PumpedDispatcher.PumpUntilDrained(Sidebar.BeginSessionShutdownAndCaptureWork().SessionWork);
            }
            finally
            {
                Host.Dispose();
            }
        }
    }
}
