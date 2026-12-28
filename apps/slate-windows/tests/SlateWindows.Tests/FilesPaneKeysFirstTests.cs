// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SlateWindows.FileManagement;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-17b (#1866, CD11): nothing in the Files pane, Import… or Move To that holds
/// the keys goes off before they have left it. Each fact runs on the shipped window
/// (<see cref="ShownShell"/>, the dispatcher's context installed, so a tree publication is
/// posted as in the app) with the Files sidebar attached through the lifecycle's own
/// setter, holds the keys on the real button, presses it by its peer's Invoke, and pumps
/// to whatever turns it off: its own press, a later posted publication, or the work it
/// started settling. The keys go where WPF or the guard puts them today, only earlier: the
/// group (Expander) around the button for the File actions, Batch actions and Shortcuts
/// buttons, the Files tree for the settings notice's Retry, the sheet's first stop for
/// Move To's Retry, and the element the keys came from for the trash's Cancel. Fourteen of
/// these buttons have no x:Name; a fact finds one by its command inside its named holder
/// and names both.
/// </summary>
public sealed class FilesPaneKeysFirstTests
{
    private const string Malformed = "{\"version\":1,\"sort\":\"bogus\"}";

    /// <summary>Delete's own press starts a trash and turns it off (its busy flag, then
    /// IsTrashing): the keys go to the File actions group first.</summary>
    [Fact]
    public void DeleteMovesTheKeysToItsGroupFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new FilesPane(host);
        pane.Select("a.md");
        Button delete = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteCommand);
        pane.TakeTheKeys(delete);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("Delete", delete, () =>
        {
            Press(delete);
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.TrashCompletion, TimeSpan.FromSeconds(30));
            pane.SettleThePublication();
        });

        Assert.False(File.Exists(Path.Combine(host.Root, "a.md")), "the delete did not move a.md to the bin");
        pane.AssertTheKeysAreOn(pane.Group("SidebarFileActionsExpander"), "the File actions group");
    });

    /// <summary>Move checked to Recycle Bin's own press starts a trash: the keys go to the
    /// Batch actions group first.</summary>
    [Fact]
    public void MoveCheckedToTheRecycleBinMovesTheKeysToItsGroupFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new FilesPane(host);
        Assert.True(pane.Sidebar.ToggleBatchSelection(pane.Node("a.md")));
        host.Settle();
        Button trash = pane.CommandButton("SidebarBatchActions", pane.Sidebar.BatchTrashCommand);
        pane.TakeTheKeys(trash);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("Move checked to Recycle Bin", trash, () =>
        {
            Press(trash);
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.TrashCompletion, TimeSpan.FromSeconds(30));
            pane.SettleThePublication();
        });

        Assert.False(File.Exists(Path.Combine(host.Root, "a.md")), "the batch trash did not move a.md to the bin");
        pane.AssertTheKeysAreOn(pane.Group("SidebarBatchActions"), "the Batch actions group");
    });

    /// <summary>Cancel import goes off in its own press (plan 47 CB-16; the owner's answer of
    /// 2026-11-24, "Off, keys go back"), while the import it stops is still running: the keys
    /// go to the File actions group first.</summary>
    [Fact]
    public void CancelImportMovesTheKeysToItsGroupFirstWhenPressed() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport { HandOverAtOnce = true, HoldTheWorker = true, HoldThroughTheCancel = true };
        using var pane = new FilesPane(host, import: import);
        pane.Sidebar.ImportCommand.Execute(null);
        host.Settle();
        Assert.True(PumpedDispatcher.PumpUntil(() => import.WorkersStarted == 1, TimeSpan.FromSeconds(10)), "premise: the import's worker never started");
        // Plan 47 CB-46, PR 46-17b (finding 7167250354.4): Cancel import carries an
        // AutomationId of its own, FilesSidebarCancelImport, so UI Automation and the focus
        // census name it apart from its group; it is the button bound to the import's cancel.
        Button cancel = LogicalById<Button>(host.Shell, "FilesSidebarCancelImport");
        Assert.Same(pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CancelImportCommand), cancel);
        Assert.True(cancel.IsEnabled, "premise: Cancel import is off while the import runs");
        pane.TakeTheKeys(cancel);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("Cancel import", cancel, () =>
        {
            Press(cancel);
            host.Settle();
            Assert.True(pane.Sidebar.IsImportRunning, "premise: the import ended at the press");
            Assert.False(cancel.IsEnabled, "Cancel import was still on after its press, with the import still running");
            pane.AssertTheKeysAreOn(pane.Group("SidebarFileActionsExpander"), "the File actions group");
            import.ReleaseTheWorker();
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
            host.Settle();
        });

        Assert.Equal(0, import.WorkRuns);
        pane.AssertTheKeysAreOn(pane.Group("SidebarFileActionsExpander"), "the File actions group");
    });

    /// <summary>Import… stays on, with the keys on it, while its pick is up (a box of the
    /// window's own in the app, which hands the keys back to it as it closes); once the
    /// pick returns sources the import starts and Import… goes off, and the keys go to the
    /// File actions group first.</summary>
    [Fact]
    public void AfterAPickTheKeysLeaveImportFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport();
        using var pane = new FilesPane(host, import: import);
        Button importButton = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.ImportCommand);
        pane.TakeTheKeys(importButton);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("Import…", importButton, () =>
        {
            Press(importButton);
            Assert.True(PumpedDispatcher.PumpUntil(() => import.Picks == 1, TimeSpan.FromSeconds(10)), "the press never asked for the import's sources");
            host.Settle();
            Assert.True(
                importButton.IsEnabled && ReferenceEquals(Keyboard.FocusedElement, importButton),
                $"while its box was up Import… was {(importButton.IsEnabled ? "on" : "off")} and the keys were on {Describe(Keyboard.FocusedElement)}");
            import.HandOverTheSource();
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
            pane.SettleThePublication();
        });

        Assert.Equal(1, import.WorkRuns);
        Assert.True(File.Exists(Path.Combine(host.Root, import.SourceName)), "the picked source was not imported");
        pane.AssertTheKeysAreOn(pane.Group("SidebarFileActionsExpander"), "the File actions group");
    });

    /// <summary>D3: Import… is on, with the keys on it, while its pick is up, and a pick
    /// that returns nothing leaves the keys on it, on. Nothing is importing while the pick
    /// is up: Cancel import is off and the other verbs are on.</summary>
    [Fact]
    public void ImportStaysOnWhileItsBoxIsUp() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport();
        using var pane = new FilesPane(host, import: import);
        Button importButton = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.ImportCommand);
        Button cancelImport = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CancelImportCommand);
        Button newNote = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CreateNoteCommand);
        pane.TakeTheKeys(importButton);

        KeysFirstRecorder.AssertItStaysOn("Import…", importButton, () =>
        {
            Press(importButton);
            Assert.True(PumpedDispatcher.PumpUntil(() => import.Picks == 1, TimeSpan.FromSeconds(10)), "the press never asked for the import's sources");
            host.Settle();
            Assert.True(importButton.IsEnabled, "Import… went off while its box was up");
            Assert.False(cancelImport.IsEnabled, "Cancel import came on while Import…'s box was up, with nothing importing");
            Assert.True(newNote.IsEnabled, "New note went off while Import…'s box was up, with nothing importing");
            import.HandOverNothing();
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(10));
            host.Settle();
        }, () => import.Picks == 1 && pane.Sidebar.ImportCompletion.IsCompleted && !pane.Sidebar.IsImporting);

        Assert.True(importButton.IsEnabled, "Import… is off after an empty pick");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, importButton), $"after an empty pick the keys are on {Describe(Keyboard.FocusedElement)}, not Import…");
        Assert.Equal(0, import.WorkRuns);
    });

    /// <summary>D3: a second press of Import… while the first is picking starts nothing:
    /// no second pick, and the first import's completion is still the one the sidebar
    /// reports.</summary>
    [Fact]
    public void ASecondImportWhileOneIsPickedDoesNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport();
        using var pane = new FilesPane(host, import: import);
        Button importButton = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.ImportCommand);
        pane.TakeTheKeys(importButton);
        Press(importButton);
        Assert.True(PumpedDispatcher.PumpUntil(() => import.Picks == 1, TimeSpan.FromSeconds(10)), "the press never asked for the import's sources");
        host.Settle();
        Task first = pane.Sidebar.ImportCompletion;

        if (importButton.IsEnabled)
        {
            Press(importButton);
        }

        pane.Sidebar.ImportCommand.Execute(null);
        host.Settle();

        Assert.Equal(1, import.Picks);
        Assert.Same(first, pane.Sidebar.ImportCompletion);
        Assert.False(first.IsCompleted, "the second press ended the first import's pick");
        import.HandOverTheSource();
        PumpedDispatcher.PumpUntilDrained(first, TimeSpan.FromSeconds(30));
        pane.SettleThePublication();
        Assert.Equal(1, import.Picks);
        Assert.Equal(1, import.WorkRuns);
    });

    /// <summary>D2b: Cancel import held the keys when the reader left the window; the
    /// import settled meanwhile and turned it off. When the reader comes back the keys are
    /// on a live element of the Files pane, not on nothing.</summary>
    [Fact]
    public void KeysThatCameBackToNothingAreLanded() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport { HandOverAtOnce = true, HoldTheWorker = true };
        using var pane = new FilesPane(host, import: import);
        pane.Sidebar.ImportCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => import.WorkersStarted == 1, TimeSpan.FromSeconds(10)), "premise: the import's worker never started");
        host.Settle();
        Button cancel = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CancelImportCommand);
        pane.TakeTheKeys(cancel);

        WindowActivation.GoAway(host.Shell);
        Assert.True(Keyboard.FocusedElement is null, $"premise: away, the keys are still on {Describe(Keyboard.FocusedElement)}");
        import.ReleaseTheWorker();
        PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
        pane.SettleThePublication();
        Assert.False(cancel.IsEnabled, "premise: Cancel import is still on after the import settled");
        WindowActivation.ComeBack(host.Shell);
        host.Settle();

        IInputElement? keys = Keyboard.FocusedElement;
        Assert.True(
            keys is UIElement { IsVisible: true, IsEnabled: true, Focusable: true } and not Window,
            $"the window came back with the keys on {Describe(keys)}, which holds no keys");
        Assert.True(KeysFirstRecorder.TheKeysAreIn(host.Body("FilesPaneBorder")), $"the window came back with the keys on {Describe(keys)}, outside the Files pane");
    });

    /// <summary>Folder note makes the note; the posted publication then shows the folder
    /// with one and turns the button off: the keys go to the File actions group first.</summary>
    [Fact]
    public void FolderNoteMovesTheKeysToItsGroupFirstWhenThePublicationLands() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        using var pane = new FilesPane(host);
        pane.Select("docs");
        Button folderNote = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CreateFolderNoteCommand);
        pane.TakeTheKeys(folderNote);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("Folder note", folderNote, () =>
        {
            Press(folderNote);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => pane.Node("docs").HasFolderNote, TimeSpan.FromSeconds(30)),
                "the publication never showed the folder with its note");
            pane.SettleThePublication();
        });

        Assert.True(File.Exists(Path.Combine(host.Root, "docs", "docs.md")), "the folder note was not made");
        pane.AssertTheKeysAreOn(pane.Group("SidebarFileActionsExpander"), "the File actions group");
    });

    /// <summary>Delete folder note asks through its box (confirmDestructive); it is on, with
    /// the keys on it, while the box is up, so the box's close can hand them back to it.
    /// The posted publication then shows the folder without its note and turns it off: the
    /// keys go to the File actions group first.</summary>
    [Fact]
    public void DeleteFolderNoteIsOnInItsBoxAndTheKeysLeaveItFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"), ("docs/docs.md", "# Docs\n"));
        Button? deleteFolderNote = null;
        var inTheBox = new List<string>();
        using var pane = new FilesPane(host, confirm: _ =>
        {
            inTheBox.Add($"{(deleteFolderNote!.IsEnabled ? "on" : "off")}, the keys on {Describe(Keyboard.FocusedElement)}");
            return true;
        });
        pane.Select("docs");
        Assert.True(pane.Node("docs").HasFolderNote, "premise: the folder has no note");
        deleteFolderNote = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteFolderNoteCommand);
        pane.TakeTheKeys(deleteFolderNote);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("Delete folder note", deleteFolderNote, () =>
        {
            Press(deleteFolderNote);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !pane.Node("docs").HasFolderNote, TimeSpan.FromSeconds(30)),
                "the publication never showed the folder without its note");
            pane.SettleThePublication();
        });

        Assert.Equal([$"on, the keys on {Describe(deleteFolderNote)}"], inTheBox);
        Assert.False(File.Exists(Path.Combine(host.Root, "docs", "docs.md")), "the folder note was not deleted");
        pane.AssertTheKeysAreOn(pane.Group("SidebarFileActionsExpander"), "the File actions group");
    });

    /// <summary>Remove shortcut's own press removes the shortcut and the selection goes
    /// with it: the keys go to the Shortcuts group first.</summary>
    [Fact]
    public void RemoveShortcutMovesTheKeysToItsGroupFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new FilesPane(host);
        pane.Select("a.md");
        pane.Sidebar.AddShortcutCommand.Execute(null);
        host.Settle();
        pane.Sidebar.SelectedShortcut = Assert.Single(pane.Sidebar.Shortcuts);
        host.Settle();
        Button remove = pane.CommandButton("SidebarShortcutsActions", pane.Sidebar.RemoveShortcutCommand);
        pane.TakeTheKeys(remove);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("Remove shortcut", remove, () =>
        {
            Press(remove);
            host.Settle();
        });

        Assert.Empty(pane.Sidebar.Shortcuts);
        pane.AssertTheKeysAreOn(pane.Group("SidebarShortcutsActions"), "the Shortcuts group");
    });

    /// <summary>The settings notice's Retry clears the notice once the file reads, and its
    /// panel collapses and it goes off: the keys go to the Files tree first.</summary>
    [Fact]
    public void RetrySidebarSettingsMovesTheKeysToTheTreeFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"), (".slate/sidebar.json", Malformed));
        using var pane = new FilesPane(host);
        Assert.True(pane.Sidebar.HasSettingsNotice, "premise: the malformed settings raised no notice");
        host.Settle();
        Button retry = Assert.IsAssignableFrom<Button>(host.Body("SidebarSettingsRetry"));
        Assert.Same(pane.Sidebar.RetrySettingsCommand, retry.Command);
        File.WriteAllText(Path.Combine(host.Root, ".slate", "sidebar.json"), "{\"version\":1}");
        pane.TakeTheKeys(retry);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("Retry sidebar settings", retry, () =>
        {
            Press(retry);
            host.Settle();
        });

        Assert.False(pane.Sidebar.HasSettingsNotice, "the retry left the notice");
        Assert.True(Keyboard.FocusedElement is TreeViewItem, $"the keys are on {Describe(Keyboard.FocusedElement)}, not a row of the Files tree");
        pane.AssertTheKeysAreOn(host.Body("FilesTree"), "the Files tree");
    });

    /// <summary>File actions Move to… moves the selected file into a folder the tree does
    /// not show (collapsed). Its own press never turns it off: the sheet's close hands the
    /// keys back to it, and the committed move's posted publication then lets go of the
    /// selection and turns it off. The keys go to the File actions group first. The tree's
    /// read is held until the sheet's restore has run, the order in which the keys are on
    /// the button when it goes off (the record's B13, run 2; in the other order the
    /// restore finds it off and lands on the tree, run 1).</summary>
    [Fact]
    public void MoveToFromFileActionsMovesTheKeysFirstWhenTheMovedFileIsNotShown() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        var tree = new HeldTreeWorker();
        using var pane = new FilesPane(host, treeWorker: tree.Run);
        pane.Select("a.md");
        Button moveTo = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.MoveToCommand);
        pane.TakeTheKeys(moveTo);

        try
        {
            KeysFirstRecorder.AssertTheKeysLeaveFirst("File actions Move to…", moveTo, () =>
            {
                Press(moveTo);
                MoveToPickerViewModel picker = pane.AwaitTheLoadedPicker();
                tree.Hold = true;
                picker.ActivateCommand.Execute(picker.Rows.Single(row => row.Destination == "docs"));
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => ReferenceEquals(Keyboard.FocusedElement, moveTo) && tree.Held >= 1, TimeSpan.FromSeconds(30)),
                    $"the sheet's close left the keys on {Describe(Keyboard.FocusedElement)}, not Move to…");
                tree.Release();
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => File.Exists(Path.Combine(host.Root, "docs", "a.md")) && pane.Sidebar.SelectedNode is null, TimeSpan.FromSeconds(30)),
                    "the move's publication never let go of the selection");
                pane.SettleThePublication();
            });
        }
        finally
        {
            tree.Release();
        }

        Assert.Null(pane.Sidebar.MoveToSheet);
        Assert.False(moveTo.IsEnabled, "Move to… came back on with nothing selected");
        pane.AssertTheKeysAreOn(pane.Group("SidebarFileActionsExpander"), "the File actions group");
    });

    /// <summary>The batch Move to… goes off when an import starts (from the menu or the
    /// palette, whose close hands the keys back to it, as the import's box does), with the
    /// keys on it: they go to the Batch actions group first. A move does not turn it off:
    /// the check follows the moved file, and a folder that is not shown proves nothing
    /// absent, so the check is kept.</summary>
    [Fact]
    public void TheBatchMoveToMovesTheKeysToItsGroupFirstWhenAnImportStarts() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        using var import = new HeldImport { HandOverAtOnce = true, HoldTheWorker = true };
        using var pane = new FilesPane(host, import: import);
        Assert.True(pane.Sidebar.ToggleBatchSelection(pane.Node("a.md")));
        host.Settle();
        Button moveTo = pane.CommandButton("SidebarBatchActions", pane.Sidebar.MoveToCommand);
        pane.TakeTheKeys(moveTo);

        try
        {
            KeysFirstRecorder.AssertTheKeysLeaveFirst("Batch actions Move to…", moveTo, () =>
            {
                pane.Sidebar.ImportCommand.Execute(null);
                Assert.True(PumpedDispatcher.PumpUntil(() => import.WorkersStarted == 1, TimeSpan.FromSeconds(10)), "the import's worker never started");
                host.Settle();
            });
        }
        finally
        {
            import.ReleaseTheWorker();
        }

        PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
        pane.SettleThePublication();
        pane.AssertTheKeysAreOn(pane.Group("SidebarBatchActions"), "the Batch actions group");
    });

    /// <summary>Move To's Retry restarts the destination read: its row collapses and it
    /// goes off, and the keys go to the sheet's first stop, inside the open sheet.</summary>
    [Fact]
    public void MoveToRetryMovesTheKeysInsideTheSheetFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        using var pane = new FilesPane(host);
        int pages = 0;
        pane.Sidebar.BeforeMoveToPageForTesting = (_, _) =>
        {
            if (Interlocked.Increment(ref pages) == 1)
            {
                throw new IOException("the first destination read fails");
            }
        };
        pane.Select("a.md");
        pane.Sidebar.MoveToCommand.Execute(null);
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(pane.Sidebar.MoveToSheet);
        Assert.True(PumpedDispatcher.PumpUntil(() => picker.CanRetry, TimeSpan.FromSeconds(30)), "premise: the first read never failed");
        host.Settle();
        Button retry = Assert.IsAssignableFrom<Button>(host.Body("MoveToRetry"));
        Assert.Same(picker.RetryCommand, retry.Command);
        pane.TakeTheKeys(retry);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("Move To's Retry", retry, () =>
        {
            Press(retry);
            Assert.True(PumpedDispatcher.PumpUntil(() => picker.IsReady, TimeSpan.FromSeconds(30)), "the retried read never finished");
            host.Settle();
        });

        Assert.Same(picker, pane.Sidebar.MoveToSheet);
        pane.AssertTheKeysAreOn(host.Body("MoveToFilterTextBox"), "the sheet's filter field");
    });

    /// <summary>The trash's Cancel: its press sets Stopping and turns it off. The keys go
    /// first to the element they came to it from, which is where its own restore put them
    /// after the off on main.</summary>
    [Fact]
    public void TheTrashsCancelLandsTheKeysWhereTheyCameFromFirst() => RunSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new FilesPane(host);
        using var held = new ManualResetEventSlim();
        int workers = 0;
        pane.Sidebar.TrashWorkerStartingForTesting = token =>
        {
            if (Interlocked.Increment(ref workers) == 1)
            {
                _ = Parks.Hold(held, fact);
            }
        };
        pane.Select("a.md");
        pane.Sidebar.DeleteCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => Volatile.Read(ref workers) == 1 && pane.Sidebar.ShowTrashProgress, TimeSpan.FromSeconds(10)), "premise: the trash never started");
        host.Settle();
        Button cancel = Assert.IsAssignableFrom<Button>(host.Body("CancelTrash"));
        Assert.Same(pane.Sidebar.CancelTrashCommand, cancel.Command);
        var filter = (TextBox)host.Shell.FindName("SidebarFilterTextBox");
        pane.TakeTheKeys(filter);
        pane.TakeTheKeys(cancel);

        try
        {
            KeysFirstRecorder.AssertTheKeysLeaveFirst("the trash's Cancel", cancel, () =>
            {
                Press(cancel);
                host.Settle();
            });
        }
        finally
        {
            held.Set();
        }

        PumpedDispatcher.PumpUntilDrained(pane.Sidebar.TrashCompletion, TimeSpan.FromSeconds(30));
        host.Settle();
        Assert.True(File.Exists(Path.Combine(host.Root, "a.md")), "the cancelled trash moved a.md");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, filter), $"the keys are on {Describe(Keyboard.FocusedElement)}, not the filter field they came to Cancel from");
        // The merge judge's nit 6: once the keys have left Cancel, the window keeps no hold on
        // the element they came from (a tree row can be removed with its whole subtree).
        Assert.Null(host.Shell.TrashCancelCameFromForTests);
    });

    /// <summary>The trash's Cancel, when the keys came to it from nothing: they go first to
    /// the editor, as its restore's fallback put them after the off on main.</summary>
    [Fact]
    public void TheTrashsCancelLandsTheKeysInTheEditorWhenTheyCameFromNothing() => RunSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new FilesPane(host);
        host.Workspace.OpenPath("b.md");
        host.Settle();
        using var held = new ManualResetEventSlim();
        int workers = 0;
        pane.Sidebar.TrashWorkerStartingForTesting = token =>
        {
            if (Interlocked.Increment(ref workers) == 1)
            {
                _ = Parks.Hold(held, fact);
            }
        };
        pane.Select("a.md");
        pane.Sidebar.DeleteCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => Volatile.Read(ref workers) == 1 && pane.Sidebar.ShowTrashProgress, TimeSpan.FromSeconds(10)), "premise: the trash never started");
        host.Settle();
        Button cancel = Assert.IsAssignableFrom<Button>(host.Body("CancelTrash"));
        Keyboard.ClearFocus();
        Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are still on {Describe(Keyboard.FocusedElement)}");
        pane.TakeTheKeys(cancel);

        try
        {
            KeysFirstRecorder.AssertTheKeysLeaveFirst("the trash's Cancel", cancel, () =>
            {
                Press(cancel);
                host.Settle();
            });
        }
        finally
        {
            held.Set();
        }

        PumpedDispatcher.PumpUntilDrained(pane.Sidebar.TrashCompletion, TimeSpan.FromSeconds(30));
        host.Settle();
        pane.AssertTheKeysAreOn(host.Body("ContentPaneBorder"), "the editor");
    });

    /// <summary>Plan 47 CB-46 (46-22, #1955): the trash's Cancel, when the keys came to it
    /// from nothing and the editor's landing is held (the note in the reading view, its
    /// projection in flight). The press leaves that landing held with the keys waiting on the
    /// note's tab, the keys never land in the status bar, and they end in the note once the
    /// projection lands.</summary>
    [Fact]
    public void TheTrashsCancelLeavesAHeldNoteLandingToSeatTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n\nBody.\n"));
        using var pane = new FilesPane(host);
        host.Workspace.OpenPath("b.md");
        host.Settle();
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        host.Workspace.ToggleReadingModeCommand.Execute(null);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => tab.IsReadingMode && tab.Reading is { RefreshInFlight: false }, TimeSpan.FromSeconds(20)),
            "premise: the reading view never projected b.md");
        host.Settle();
        using var parked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        try
        {
            tab.Reading!.FetchFaultForTests = () =>
            {
                parked.Set();
                _ = release.Wait(Parks.Bound);
                return null;
            };
            tab.Reading.Refresh();
            Assert.True(PumpedDispatcher.PumpUntil(() => parked.IsSet, TimeSpan.FromSeconds(20)), "premise: the reading view's refresh never parked");
            host.Settle();
            int workers = 0;
            pane.Sidebar.TrashWorkerStartingForTesting = token =>
            {
                if (Interlocked.Increment(ref workers) == 1)
                {
                    _ = held.Wait(Parks.Bound);
                }
            };
            pane.Select("a.md");
            pane.Sidebar.DeleteCommand.Execute(null);
            Assert.True(PumpedDispatcher.PumpUntil(() => Volatile.Read(ref workers) == 1 && pane.Sidebar.ShowTrashProgress, TimeSpan.FromSeconds(10)), "premise: the trash never started");
            host.Settle();
            Button cancel = Assert.IsAssignableFrom<Button>(host.Body("CancelTrash"));
            Keyboard.ClearFocus();
            Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are still on {Describe(Keyboard.FocusedElement)}");
            pane.TakeTheKeys(cancel);
            List<IInputElement> landings = host.RecordFocusChanges();

            Press(cancel);
            host.Settle();
            Assert.True(
                host.Shell.EditorLandings.Held is not null,
                $"Cancel's press withdrew the note's held landing; the keys are on {Describe(Keyboard.FocusedElement)}");
            Assert.True(
                Keyboard.FocusedElement is TabItem { DataContext: WorkspaceTabViewModel waitingOn } && ReferenceEquals(waitingOn, tab),
                $"while the landing holds, the keys are on {Describe(Keyboard.FocusedElement)}, not b.md's tab");

            held.Set();
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.TrashCompletion, TimeSpan.FromSeconds(30));
            host.Settle();
            release.Set();
            Assert.True(PumpedDispatcher.PumpUntil(() => tab.Reading is { RefreshInFlight: false }, TimeSpan.FromSeconds(20)), "the parked projection never landed");
            host.Settle();

            Assert.True(File.Exists(Path.Combine(host.Root, "a.md")), "the cancelled trash moved a.md");
            pane.AssertTheKeysAreOn(host.Body("ContentPaneBorder"), "the note");
            Assert.DoesNotContain(
                landings,
                landing => landing is DependencyObject element && EditorLandingSlot.IsWithin(element, host.Shell.ShellStatusBar));
        }
        finally
        {
            held.Set();
            release.Set();
            if (tab.Reading is { } reading)
            {
                reading.FetchFaultForTests = null;
            }
        }
    });

    /// <summary>Plan 47 CB-16 (#1830): an import shows on the status bar while it copies, not
    /// while its pick is up, with the Files pane hidden too: core's line, and a Cancel named
    /// for what it cancels whose description is that line. It goes when the import ends.
    /// </summary>
    [Fact]
    public void AnImportShowsOnTheStatusBarWithItsCancel() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport { HoldTheWorker = true };
        using var pane = new FilesPane(host, import: import);
        host.Workspace.IsFilesSidebarVisible = false;
        host.Settle();
        // Found in the logical tree: a collapsed status bar item has no visual tree yet.
        var line = LogicalById<TextBlock>(host.Shell.ShellStatusBar, "ImportProgressStatus");
        var cancel = LogicalById<Button>(host.Shell.ShellStatusBar, "CancelImport");

        pane.Sidebar.ImportCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => import.Picks == 1, TimeSpan.FromSeconds(10)), "the press never asked for the import's sources");
        host.Settle();
        Assert.False(cancel.IsVisible, "the status bar showed the import while its pick was up");

        import.HandOverTheSource();
        Assert.True(PumpedDispatcher.PumpUntil(() => import.WorkersStarted == 1, TimeSpan.FromSeconds(10)), "premise: the import's worker never started");
        host.Settle();
        string importing = SlateUniffiMethods.ImportStatusLine(ImportPhase.Importing);
        Assert.True(line.IsVisible && cancel.IsVisible && cancel.IsEnabled, "the status bar did not show the running import with its Cancel on");
        Assert.Equal(importing, line.Text);
        Assert.Equal("Cancel import", AutomationProperties.GetName(cancel));
        Assert.Equal(importing, AutomationProperties.GetHelpText(cancel));
        Assert.Same(pane.Sidebar.CancelImportCommand, cancel.Command);

        import.ReleaseTheWorker();
        PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
        host.Settle();
        Assert.False(cancel.IsVisible, "the status bar still showed the import after it ended");
    });

    /// <summary>Plan 47 CB-16 (#1830; the owner's answer of 2026-11-24, "Off, keys go back"):
    /// the status bar's Cancel import goes off in its own press, and the keys go first to the
    /// element they came to it from, as the trash's Cancel does.</summary>
    [Fact]
    public void TheStatusBarsImportCancelLandsTheKeysWhereTheyCameFromFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport { HandOverAtOnce = true, HoldTheWorker = true, HoldThroughTheCancel = true };
        using var pane = new FilesPane(host, import: import);
        pane.Sidebar.ImportCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => import.WorkersStarted == 1, TimeSpan.FromSeconds(10)), "premise: the import's worker never started");
        host.Settle();
        var cancel = LogicalById<Button>(host.Shell.ShellStatusBar, "CancelImport");
        var filter = (TextBox)host.Shell.FindName("SidebarFilterTextBox");
        pane.TakeTheKeys(filter);
        pane.TakeTheKeys(cancel);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("the status bar's Cancel import", cancel, () =>
        {
            Press(cancel);
            host.Settle();
            // The diff red team's low 5: off at the press, the import still running.
            Assert.True(pane.Sidebar.IsImportRunning, "premise: the import ended at the press");
            Assert.False(cancel.IsEnabled, "the status bar's Cancel import was still on after its press");
            Assert.True(ReferenceEquals(Keyboard.FocusedElement, filter), $"at the press the keys went to {Describe(Keyboard.FocusedElement)}, not the filter field they came to Cancel from");
            import.ReleaseTheWorker();
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
            host.Settle();
        });

        Assert.Equal(0, import.WorkRuns);
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, filter), $"the keys are on {Describe(Keyboard.FocusedElement)}, not the filter field they came to Cancel from");
        Assert.Null(host.Shell.ImportCancelCameFromForTests);
    });

    /// <summary>Codex round 2: the keys came to the status bar's Cancel import from the Files
    /// pane's Cancel import (a pointer moved them), and both go off in one raise, at the
    /// status bar's press or as the import ends. The keys never land on the pane's Cancel on
    /// the way, which would put them on a control about to go off.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheStatusBarsImportCancelNeverLandsTheKeysOnThePanesCancelAsBothGoOff(bool pressed) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport { HandOverAtOnce = true, HoldTheWorker = true, HoldThroughTheCancel = true };
        using var pane = new FilesPane(host, import: import);
        pane.Sidebar.ImportCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => import.WorkersStarted == 1, TimeSpan.FromSeconds(10)), "premise: the import's worker never started");
        host.Settle();
        Button paneCancel = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CancelImportCommand);
        var statusCancel = LogicalById<Button>(host.Shell.ShellStatusBar, "CancelImport");
        pane.TakeTheKeys(paneCancel);
        pane.TakeTheKeys(statusCancel);
        List<string> paneCancelOffUnder = [];

        KeysFirstRecorder.AssertTheKeysLeaveFirst("the status bar's Cancel import", statusCancel, () =>
        {
            paneCancelOffUnder = KeysFirstRecorder.DisabledWithTheKeysInside(paneCancel, () =>
            {
                if (pressed)
                {
                    Press(statusCancel);
                    host.Settle();
                }

                import.ReleaseTheWorker();
                PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
                pane.SettleThePublication();
            });
        });

        Assert.True(paneCancelOffUnder.Count == 0, $"the Files pane's Cancel import went off with the keys on {string.Join(", ", paneCancelOffUnder)}");
        Assert.False(ReferenceEquals(Keyboard.FocusedElement, paneCancel), "the keys rest on the Files pane's Cancel import, which is off");
        Assert.True(Keyboard.FocusedElement is UIElement { IsVisible: true, IsEnabled: true }, $"the keys rest on {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>AGENTS.md's republish rule (the diff red team's low 7): a tree publication
    /// during an import (the change feed refreshes after every copied file) leaves the keys on
    /// the status bar's Cancel import, and leaves it on.</summary>
    [Fact]
    public void TheStatusBarsImportCancelKeepsTheKeysThroughATreePublication() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport { HandOverAtOnce = true, HoldTheWorker = true };
        using var pane = new FilesPane(host, import: import);
        pane.Sidebar.ImportCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => import.WorkersStarted == 1, TimeSpan.FromSeconds(10)), "premise: the import's worker never started");
        host.Settle();
        var cancel = LogicalById<Button>(host.Shell.ShellStatusBar, "CancelImport");
        pane.TakeTheKeys(cancel);

        pane.Sidebar.Refresh();
        pane.SettleThePublication();

        Assert.True(cancel.IsEnabled && cancel.IsVisible, "the status bar's Cancel import went off or away in a tree publication");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, cancel), $"the keys went to {Describe(Keyboard.FocusedElement)} in a tree publication");
    });

    /// <summary>The same, when the keys came to the status bar's Cancel import from nothing:
    /// they go first to the editor, as the trash's do.</summary>
    [Fact]
    public void TheStatusBarsImportCancelLandsTheKeysInTheEditorWhenTheyCameFromNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var import = new HeldImport { HandOverAtOnce = true, HoldTheWorker = true };
        using var pane = new FilesPane(host, import: import);
        host.Workspace.OpenPath("b.md");
        host.Settle();
        pane.Sidebar.ImportCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => import.WorkersStarted == 1, TimeSpan.FromSeconds(10)), "premise: the import's worker never started");
        host.Settle();
        var cancel = LogicalById<Button>(host.Shell.ShellStatusBar, "CancelImport");
        Keyboard.ClearFocus();
        Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are still on {Describe(Keyboard.FocusedElement)}");
        pane.TakeTheKeys(cancel);

        KeysFirstRecorder.AssertTheKeysLeaveFirst("the status bar's Cancel import", cancel, () =>
        {
            Press(cancel);
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
            host.Settle();
        });

        pane.AssertTheKeysAreOn(host.Body("ContentPaneBorder"), "the editor");
    });

    /// <summary>An import that ends, with no press, while the keys are on the status bar's
    /// Cancel import: the summary is said first, then the item goes and the button goes off,
    /// and the keys go first to the element they came to it from.</summary>
    [Fact]
    public void AnImportThatEndsUnderTheKeysLandsThemFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport { HandOverAtOnce = true, HoldTheWorker = true };
        using var pane = new FilesPane(host, import: import);
        pane.Sidebar.ImportCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => import.WorkersStarted == 1, TimeSpan.FromSeconds(10)), "premise: the import's worker never started");
        host.Settle();
        var cancel = LogicalById<Button>(host.Shell.ShellStatusBar, "CancelImport");
        var filter = (TextBox)host.Shell.FindName("SidebarFilterTextBox");
        pane.TakeTheKeys(filter);
        pane.TakeTheKeys(cancel);
        // NVDA spot 2 (2026-11-25): the summary is said before the keys leave, as the
        // trash's is. A focus change inside the window drops only NVDA's stale focus speech,
        // never a notification, so a summary said after the keys moved waited 11.4 s behind
        // the status bar's own focus line.
        int saidWhenTheKeysLeft = -1;
        cancel.LostKeyboardFocus += (_, _) => saidWhenTheKeysLeft = saidWhenTheKeysLeft < 0 ? pane.Said.Count : saidWhenTheKeysLeft;
        // Codex round 1: the item hides only after the keys have left its Cancel.
        bool hidWithTheKeys = false;
        cancel.IsVisibleChanged += (_, e) => hidWithTheKeys |= e.NewValue is false
            && (cancel.IsKeyboardFocusWithin || ReferenceEquals(Keyboard.FocusedElement, cancel));

        KeysFirstRecorder.AssertTheKeysLeaveFirst("the status bar's Cancel import", cancel, () =>
        {
            import.ReleaseTheWorker();
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ImportCompletion, TimeSpan.FromSeconds(30));
            pane.SettleThePublication();
        });

        Assert.False(hidWithTheKeys, "the status bar's import item hid with the keys still on its Cancel");
        int summary = pane.Said.FindIndex(said => said is A11yEvent.ImportFinished);
        Assert.True(summary >= 0, "the import's summary was not said");
        Assert.True(
            saidWhenTheKeysLeft >= 0 && summary < saidWhenTheKeysLeft,
            $"the summary was said (at {summary}) after the keys left Cancel (at {saidWhenTheKeysLeft}), where it waits behind the focus line");
        Assert.Equal(1, import.WorkRuns);
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, filter), $"the keys are on {Describe(Keyboard.FocusedElement)}, not the filter field they came to Cancel from");
    });

    /// <summary>Plan 47 CB-16 (the Narrator spot on #2061): a trash or an import that ends,
    /// with no press, while the keys are on its status bar Cancel. The keys go back to the
    /// status bar they came from, and its Cancel goes off as its item hides. WPF raises the
    /// off for the Cancel's peer afterwards, at Background priority, with the button hidden;
    /// UI Automation hands a hidden element's event to its nearest shown ancestor, the status
    /// bar the keys are on, and Narrator said "Status bar disabled." (an in-process client saw
    /// the status bar go off, and the status bar itself never did). WPF raises that event
    /// only when the peer's answer changes, so the hidden Cancel's peer keeps the answer it
    /// last gave shown.</summary>
    [Theory]
    [InlineData("import")]
    [InlineData("trash")]
    public void AWorkThatEndsUnderTheKeysNeverSaysTheStatusBarWentOff(string work) => RunSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var import = new HeldImport { HandOverAtOnce = true, HoldTheWorker = true };
        using var pane = new FilesPane(host, import: import);
        using var held = new ManualResetEventSlim();
        StatusBar bar = host.Shell.ShellStatusBar;
        Button cancel;
        AutomationPeer peer;
        Task ended;
        try
        {
            if (work == "import")
            {
                pane.Sidebar.ImportCommand.Execute(null);
                Assert.True(PumpedDispatcher.PumpUntil(() => import.WorkersStarted == 1, TimeSpan.FromSeconds(10)), "premise: the import's worker never started");
                cancel = LogicalById<Button>(bar, "CancelImport");
            }
            else
            {
                int workers = 0;
                pane.Sidebar.TrashWorkerStartingForTesting = ignoredToken =>
                {
                    if (Interlocked.Increment(ref workers) == 1)
                    {
                        _ = Parks.Hold(held, fact);
                    }
                };
                pane.Select("a.md");
                pane.Sidebar.DeleteCommand.Execute(null);
                Assert.True(PumpedDispatcher.PumpUntil(() => Volatile.Read(ref workers) == 1 && pane.Sidebar.ShowTrashProgress, TimeSpan.FromSeconds(10)), "premise: the trash never started");
                cancel = LogicalById<Button>(bar, "CancelTrash");
            }

            host.Settle();
            peer = UIElementAutomationPeer.CreatePeerForElement(cancel);
            Assert.True(peer.IsEnabled(), "premise: the Cancel's peer says it is off while its work runs");
            pane.TakeTheKeys(bar);
            pane.TakeTheKeys(cancel);

            if (work == "import")
            {
                import.ReleaseTheWorker();
                ended = pane.Sidebar.ImportCompletion;
            }
            else
            {
                held.Set();
                ended = pane.Sidebar.TrashCompletion;
            }
        }
        finally
        {
            held.Set();
        }

        PumpedDispatcher.PumpUntilDrained(ended, TimeSpan.FromSeconds(30));
        pane.SettleThePublication();
        Assert.False(cancel.IsVisible, "premise: the Cancel still shows after its work ended");
        Assert.False(cancel.IsEnabled, "premise: the Cancel is still on after its work ended");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, bar), $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not the status bar they came from");
        Assert.Same(peer, UIElementAutomationPeer.FromElement(cancel));

        Assert.True(peer.IsEnabled(), "the hidden Cancel's peer says it went off, an event UI Automation hands to the status bar the keys are on");
    });

    /// <summary>The trash's Cancel when its staging ends on a folder that holds items: the
    /// trash asks to confirm, which hides Cancel and then turns it off. The keys still go
    /// first to the element they came to Cancel from (red team F1: the hide had already
    /// let go of it, and they went to the editor).</summary>
    [Fact]
    public void TheTrashsCancelHiddenForItsConfirmationLandsTheKeysWhereTheyCameFromFirst() => RunSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        using var pane = new FilesPane(host);
        using var held = new ManualResetEventSlim();
        int workers = 0;
        pane.Sidebar.TrashWorkerStartingForTesting = token =>
        {
            if (Interlocked.Increment(ref workers) == 1)
            {
                _ = Parks.Hold(held, fact);
            }
        };
        IInputElement? atTheQuestion = null;
        int asked = 0;
        pane.Sidebar.ConfirmRecycle = _ =>
        {
            asked++;
            atTheQuestion = Keyboard.FocusedElement;
            return false;
        };
        pane.Select("docs");
        pane.Sidebar.DeleteCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => Volatile.Read(ref workers) == 1 && pane.Sidebar.ShowTrashProgress, TimeSpan.FromSeconds(10)), "premise: the trash never started");
        host.Settle();
        Button cancel = Assert.IsAssignableFrom<Button>(host.Body("CancelTrash"));
        var filter = (TextBox)host.Shell.FindName("SidebarFilterTextBox");
        pane.TakeTheKeys(filter);
        pane.TakeTheKeys(cancel);

        try
        {
            KeysFirstRecorder.AssertTheKeysLeaveFirst("the trash's Cancel", cancel, () =>
            {
                held.Set();
                Assert.True(PumpedDispatcher.PumpUntil(() => asked > 0, TimeSpan.FromSeconds(30)), "premise: the trash never asked to confirm");
                host.Settle();
            });
        }
        finally
        {
            held.Set();
        }

        PumpedDispatcher.PumpUntilDrained(pane.Sidebar.TrashCompletion, TimeSpan.FromSeconds(30));
        host.Settle();
        Assert.True(Directory.Exists(Path.Combine(host.Root, "docs")), "the unconfirmed trash moved docs");
        Assert.True(ReferenceEquals(atTheQuestion, filter), $"at the question the keys were on {Describe(atTheQuestion)}, not the filter field they came to Cancel from");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, filter), $"the keys are on {Describe(Keyboard.FocusedElement)}, not the filter field they came to Cancel from");
    });

    /// <summary>Rename's posted publication lets go of the renamed row and seats the new
    /// one in the same turn: Rename stays on throughout, the keys on it.</summary>
    [Fact]
    public void RenameStaysOnThroughItsPublication() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var pane = new FilesPane(host);
        pane.Select("a.md");
        pane.Sidebar.MutationName = "renamed.md";
        host.Settle();
        Button rename = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.RenameCommand);
        pane.TakeTheKeys(rename);

        KeysFirstRecorder.AssertItStaysOn("Rename", rename, () =>
        {
            Press(rename);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => pane.Sidebar.SelectedNode?.Path == "renamed.md", TimeSpan.FromSeconds(30)),
                "the publication never seated the renamed row");
            pane.SettleThePublication();
        }, () => File.Exists(Path.Combine(host.Root, "renamed.md"))
            && pane.Sidebar.TreeRefreshCompletion.IsCompleted
            && pane.Sidebar.SelectedNode?.Path == "renamed.md");

        Assert.True(ReferenceEquals(Keyboard.FocusedElement, rename), $"the keys are on {Describe(Keyboard.FocusedElement)}, not Rename");
    });

    /// <summary>Move To's Cancel closes its sheet: the button leaves the screen with it, and
    /// is never off while it is on screen with the keys on it.</summary>
    [Fact]
    public void MoveToCancelStaysOnAsItsSheetCloses() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        using var pane = new FilesPane(host);
        pane.Select("a.md");
        pane.Sidebar.MoveToCommand.Execute(null);
        MoveToPickerViewModel picker = pane.AwaitTheLoadedPicker();
        var cancel = (Button)host.Shell.FindName("MoveToCancelButton");
        Assert.Same(picker.CancelCommand, cancel.Command);
        pane.TakeTheKeys(cancel);

        KeysFirstRecorder.AssertItStaysOn("Move To's Cancel", cancel, () =>
        {
            Press(cancel);
            host.Settle();
        }, () => pane.Sidebar.MoveToSheet is null && !cancel.IsVisible);

        Assert.True(File.Exists(Path.Combine(host.Root, "a.md")), "Cancel moved a.md");
    });

    /// <summary>Expand loaded folders stays on through its run, the keys on it (the owner's
    /// answer: stay, and speak on a press). A second press while it runs starts no second
    /// run and posts core's WorkStillRunning once, and nothing else.</summary>
    [Fact]
    public void ExpandLoadedStaysOnThroughItsRunAndASecondPressSaysItIsStillRunning() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        var tree = new HeldTreeWorker();
        using var pane = new FilesPane(host, treeWorker: tree.Run);
        Button expand = Assert.IsAssignableFrom<Button>(host.Body("SidebarExpandLoaded"));
        Assert.Same(pane.Sidebar.ExpandLoadedCommand, expand.Command);
        pane.TakeTheKeys(expand);
        var secondPress = new List<A11yEvent>();
        tree.Hold = true;

        try
        {
            KeysFirstRecorder.AssertItStaysOn("Expand loaded folders", expand, () =>
            {
                Press(expand);
                Assert.True(PumpedDispatcher.PumpUntil(() => tree.Held == 1, TimeSpan.FromSeconds(10)), "the run never reached its folder read");
                host.Settle();
                Assert.True(pane.Sidebar.IsExpandingLoaded, "premise: the run is not going");
                Assert.True(expand.IsEnabled, "Expand loaded folders went off while its run went on");
                int before = pane.Said.Count;
                Press(expand);
                host.Settle();
                secondPress.AddRange(pane.Said.Skip(before));
                tree.Release();
                PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ExpandLoadedCompletion, TimeSpan.FromSeconds(30));
                host.Settle();
            }, () => tree.Held >= 1 && pane.Sidebar.ExpandLoadedCompletion.IsCompleted && !pane.Sidebar.IsExpandingLoaded);
        }
        finally
        {
            tree.Release();
        }

        Assert.Equal<A11yEvent>([new A11yEvent.WorkStillRunning(RunningWork.ExpandLoadedFolders)], secondPress);
        Assert.Equal(1, tree.Held);
        Assert.True(pane.Node("docs").IsExpanded, "the run did not expand the folder");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, expand), $"the keys are on {Describe(Keyboard.FocusedElement)}, not Expand loaded folders");
    });

    /// <summary>Plan 47 CB-46 (#1955 comment 7080803604, item 5): Collapse all cancels a
    /// live Expand loaded folders run whose folder read has not returned, and Expand loaded
    /// folders is free again at once. A press after it starts a second run, and says nothing
    /// is still running. When the old run's read returns, its last step neither turns the
    /// second run off nor starts a folder load, which would cancel the second run: a Reveal
    /// of other/x.md asked between the two presses waits on other, which the second run
    /// cancelled the load of. The second run then lists both folders. Main kept the old run
    /// "running" until its read returned, so the press only said "still running".</summary>
    [Fact]
    public void ExpandLoadedCancelledByCollapseAllIsFreeAtOnceAndItsOldRunStartsNoLoad() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"), ("other/x.md", "# X\n"));
        var tree = new HeldTreeWorker { HoldPastCancellation = true };
        using var pane = new FilesPane(host, treeWorker: tree.Run);
        Button expand = Assert.IsAssignableFrom<Button>(host.Body("SidebarExpandLoaded"));
        Button collapse = Assert.IsAssignableFrom<Button>(host.Body("SidebarCollapseAll"));
        Assert.Same(pane.Sidebar.ExpandLoadedCommand, expand.Command);
        Assert.Same(pane.Sidebar.CollapseAllCommand, collapse.Command);
        pane.TakeTheKeys(expand);
        tree.Hold = true;

        try
        {
            Press(expand);
            Assert.True(PumpedDispatcher.PumpUntil(() => tree.Held == 1, TimeSpan.FromSeconds(10)), "the first run never reached its folder read");
            host.Settle();
            Task first = pane.Sidebar.ExpandLoadedCompletion;
            Assert.True(pane.Sidebar.IsExpandingLoaded, "premise: the first run is not going");

            Press(collapse);
            host.Settle();
            Assert.False(first.IsCompleted, "premise: the first run ended before its held read returned");
            pane.Sidebar.SelectPathFromSurface("other/x.md");
            host.Settle();
            int before = pane.Said.Count;
            Press(expand);
            host.Settle();

            Assert.DoesNotContain<A11yEvent>(new A11yEvent.WorkStillRunning(RunningWork.ExpandLoadedFolders), pane.Said.Skip(before));
            Assert.True(pane.Sidebar.IsExpandingLoaded, "the press after Collapse all started no second run");
            Task second = pane.Sidebar.ExpandLoadedCompletion;
            Assert.NotSame(first, second);
            Assert.False(second.IsCompleted, "premise: the second run ended before its folder read");

            // The first run's read returns; the second run's read reaches the worker and is held.
            tree.ReleaseNext();
            Assert.True(PumpedDispatcher.PumpUntil(() => first.IsCompleted, TimeSpan.FromSeconds(10)), "the first run never ended after its read returned");
            Assert.True(PumpedDispatcher.PumpUntil(() => tree.Held == 2, TimeSpan.FromSeconds(10)), "the second run never reached its folder read");
            host.Settle();
            Assert.True(first.IsCompletedSuccessfully, $"the first run ended {first.Status}");
            Assert.True(pane.Sidebar.IsExpandingLoaded, "the first run's last step turned the second run off");
            Assert.NotEqual(FileTreeChildLoadState.Loading, pane.Node("other").ChildLoadState);

            tree.Release();
            PumpedDispatcher.PumpUntilDrained(second, TimeSpan.FromSeconds(30));
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ChildExpansionCompletion, TimeSpan.FromSeconds(30));
            host.Settle();

            // The held read cannot show a cancellation while it is held; what the second run
            // listed can (the red team's N2). A second run the first run's last step cancelled
            // drops its held read of docs when it returns, and lists nothing.
            Assert.True(
                pane.Node("docs").Children.Any(child => child.Path == "docs/inner.md"),
                "the first run's last step cancelled the second run: docs is not listed");
        }
        finally
        {
            tree.Release();
        }

        Assert.False(pane.Sidebar.IsExpandingLoaded, "Expand loaded folders still reads as running");
        _ = pane.Node("docs/inner.md");
        _ = pane.Node("other/x.md");
    });

    /// <summary>Plan 47 CB-46 (the red team's N-2 on ec891975, older than this PR): a
    /// handler that throws as Expand loaded folders turns on makes that run fail as any
    /// other failure of the run does, and the run still lets go: Expand loaded folders
    /// reads as free, nothing counts as a folder load, and the next press starts a run
    /// that lists the folders. Before the fix the flag was set before the run's try, so
    /// its finally never ran: the flag stayed on, every later press said work is still
    /// running, and every later close was refused.</summary>
    [Fact]
    public void AThrowAsExpandLoadedTurnsOnStillLetsTheRunGo() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        using var pane = new FilesPane(host);
        Button expand = Assert.IsAssignableFrom<Button>(host.Body("SidebarExpandLoaded"));
        pane.TakeTheKeys(expand);
        bool threw = false;
        void ThrowAsTheRunTurnsOn(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!threw && e.PropertyName == nameof(FilesSidebarViewModel.IsExpandingLoaded) && pane.Sidebar.IsExpandingLoaded)
            {
                threw = true;
                throw new InvalidOperationException("a handler throws as Expand loaded folders turns on");
            }
        }

        pane.Sidebar.PropertyChanged += ThrowAsTheRunTurnsOn;
        try
        {
            Press(expand);
            Task first = pane.Sidebar.ExpandLoadedCompletion;
            Assert.True(PumpedDispatcher.PumpUntil(() => first.IsCompleted, TimeSpan.FromSeconds(10)), "the first run never ended");
            host.Settle();
        }
        finally
        {
            pane.Sidebar.PropertyChanged -= ThrowAsTheRunTurnsOn;
        }

        Assert.True(threw, "premise: the handler never threw");
        Assert.False(pane.Sidebar.IsExpandingLoaded, "Expand loaded folders still reads as running after its run failed");
        Assert.False(pane.Sidebar.IsLoadingChildren, "the failed run still counts as a folder load, so every close would be refused");

        int before = pane.Said.Count;
        Press(expand);
        Task second = pane.Sidebar.ExpandLoadedCompletion;
        PumpedDispatcher.PumpUntilDrained(second, TimeSpan.FromSeconds(30));
        host.Settle();

        Assert.DoesNotContain<A11yEvent>(new A11yEvent.WorkStillRunning(RunningWork.ExpandLoadedFolders), pane.Said.Skip(before));
        Assert.False(pane.Sidebar.IsExpandingLoaded, "the second run still reads as running");
        _ = pane.Node("docs/inner.md");
    });

    /// <summary>Plan 47 CB-46 (Codoki on #2225): a handler that throws as Collapse all
    /// turns Expand loaded folders off does not keep the run from being cancelled. The
    /// run's held read ends by the cancellation alone, nothing leaves the command, and
    /// nothing counts as a folder load after it. Before the fix the throw came ahead of
    /// the cancel, which was then never made: the read ran on with no way left to
    /// cancel it, and every close was refused until it returned.</summary>
    [Fact]
    public void AThrowAsCollapseAllTurnsExpandLoadedOffStillCancelsTheRun() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        var tree = new HeldTreeWorker();
        using var pane = new FilesPane(host, treeWorker: tree.Run);
        Button expand = Assert.IsAssignableFrom<Button>(host.Body("SidebarExpandLoaded"));
        Button collapse = Assert.IsAssignableFrom<Button>(host.Body("SidebarCollapseAll"));
        pane.TakeTheKeys(expand);
        tree.Hold = true;
        bool threw = false;
        void ThrowAsTheRunTurnsOff(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (!threw && e.PropertyName == nameof(FilesSidebarViewModel.IsExpandingLoaded) && !pane.Sidebar.IsExpandingLoaded)
            {
                threw = true;
                throw new InvalidOperationException("a handler throws as Expand loaded folders turns off");
            }
        }

        try
        {
            Press(expand);
            Assert.True(PumpedDispatcher.PumpUntil(() => tree.Held == 1, TimeSpan.FromSeconds(10)), "the run never reached its folder read");
            host.Settle();
            Task run = pane.Sidebar.ExpandLoadedCompletion;
            pane.Sidebar.PropertyChanged += ThrowAsTheRunTurnsOff;
            Exception? escaped = Record.Exception(() => Press(collapse));

            Assert.True(threw, "premise: the handler never threw");
            Assert.True(
                PumpedDispatcher.PumpUntil(() => run.IsCompleted, TimeSpan.FromSeconds(10)),
                "the run was never cancelled: its read is still held");
            host.Settle();
            Assert.Null(escaped);
            Assert.False(pane.Sidebar.IsExpandingLoaded, "Expand loaded folders still reads as running");
            Assert.False(pane.Sidebar.IsLoadingChildren, "the cancelled run still counts as a folder load, so every close would be refused");
        }
        finally
        {
            pane.Sidebar.PropertyChanged -= ThrowAsTheRunTurnsOff;
            tree.Release();
        }
    });

    /// <summary>Plan 47 CB-46 (#1955 comment 7080803604, item 5; the lead's option (i)):
    /// Collapse all cancels a live Expand loaded folders run whose folder read has not
    /// returned, and a close then is refused as it always was, with the same sentence, while
    /// that read is still out. Expand loaded folders reads as free, but the cancelled run's
    /// read still counts as a folder load, so the session is not torn down under it. A guard:
    /// green on main, where the run kept reading as running; it holds the item 5 fix to the
    /// close's refusal.</summary>
    [Fact]
    public void ACloseAfterCollapseAllCancelledAHeldExpandLoadedReadIsRefusedAsBefore() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        var tree = new HeldTreeWorker { HoldPastCancellation = true };
        using var pane = new FilesPane(host, treeWorker: tree.Run);
        Button expand = Assert.IsAssignableFrom<Button>(host.Body("SidebarExpandLoaded"));
        Button collapse = Assert.IsAssignableFrom<Button>(host.Body("SidebarCollapseAll"));
        pane.TakeTheKeys(expand);
        tree.Hold = true;

        try
        {
            Press(expand);
            Assert.True(PumpedDispatcher.PumpUntil(() => tree.Held == 1, TimeSpan.FromSeconds(10)), "the run never reached its folder read");
            host.Settle();
            Task run = pane.Sidebar.ExpandLoadedCompletion;
            Press(collapse);
            host.Settle();
            Assert.False(run.IsCompleted, "premise: the run ended before its held read returned");

            host.Lifecycle.CloseVault();

            Assert.True(host.Lifecycle.IsVaultOpen, "the close went ahead while the cancelled run's read was still out");
            Assert.Contains(
                "Folder expansion cancellation requested. Close the vault again after the current directory read finishes.",
                host.Lifecycle.StatusText,
                StringComparison.Ordinal);
            Assert.False(run.IsCompleted, "premise: the held read returned before the close was asked");

            tree.Release();
            PumpedDispatcher.PumpUntilDrained(run, TimeSpan.FromSeconds(30));
            host.Settle();
            Assert.False(pane.Sidebar.IsLoadingChildren, "the cancelled run's read still counts as a folder load after it returned");
        }
        finally
        {
            tree.Release();
        }
    });

    /// <summary>One physical press, one step (red team F2): Enter held on Expand loaded
    /// folders starts one run, and its repeats press nothing, so they say nothing; a second
    /// press while the run goes on says "Folders are still expanding." once.</summary>
    [Fact]
    public void AHeldEnterOnExpandLoadedStartsOneRunAndItsRepeatsSayNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"));
        var tree = new HeldTreeWorker();
        using var pane = new FilesPane(host, treeWorker: tree.Run);
        Button expand = Assert.IsAssignableFrom<Button>(host.Body("SidebarExpandLoaded"));
        pane.TakeTheKeys(expand);
        tree.Hold = true;
        int heard = pane.Said.Count;
        int afterTheHold;

        try
        {
            HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
            Assert.True(PumpedDispatcher.PumpUntil(() => tree.Held == 1, TimeSpan.FromSeconds(10)), "the held Enter never started a run");
            host.Settle();
            afterTheHold = pane.Said.Count;
            Press(expand);
            host.Settle();
            tree.Release();
            PumpedDispatcher.PumpUntilDrained(pane.Sidebar.ExpandLoadedCompletion, TimeSpan.FromSeconds(30));
            host.Settle();
        }
        finally
        {
            tree.Release();
        }

        Assert.DoesNotContain(pane.Said.Skip(heard).Take(afterTheHold - heard), line => line is A11yEvent.WorkStillRunning);
        Assert.Equal<A11yEvent>([new A11yEvent.WorkStillRunning(RunningWork.ExpandLoadedFolders)], [.. pane.Said.Skip(heard).OfType<A11yEvent.WorkStillRunning>()]);
        Assert.Equal(1, tree.Held);
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, expand), $"the keys are on {Describe(Keyboard.FocusedElement)}, not Expand loaded folders");
    });

    /// <summary>The merge judge's minor 1: Import… stays on while its box is up, and the
    /// box's default button is Cancel, so a held Enter's repeats closed the box and pressed
    /// Import… again, opening its box once a repeat. One physical press, one step: the
    /// repeats press nothing, and the box opens once.</summary>
    [Fact]
    public void AHeldEnterOnImportOpensItsBoxOnce() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport { CancelAtOnce = true };
        using var pane = new FilesPane(host, import: import);
        Button importButton = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.ImportCommand);
        pane.TakeTheKeys(importButton);

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        host.Settle();

        Assert.True(import.Picks == 1, $"a held Enter opened Import…'s box {import.Picks} times");
        Assert.Equal(0, import.WorkRuns);
        Assert.True(importButton.IsEnabled, "Import… is off after a cancelled box");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, importButton), $"the keys are on {Describe(Keyboard.FocusedElement)}, not Import…");
    });

    /// <summary>#2233: a held Enter on a Files button that writes or speaks presses it once.
    /// Each repeat that reached the button pressed it again: New folder made one more Untitled
    /// folder, Duplicate one more copy, Pin and Unpin wrote the pins and spoke again, and Add
    /// shortcut spoke again. The tree's reads are held while the key is down, so neither the new
    /// name's rename field nor the new selection takes the keys from the button, the worst case,
    /// where the tree publishes later than the keyboard repeats. The New note rows show the
    /// fence on the button, not what the app does: this harness has no OpenTargetRequested
    /// subscriber, so the new note never opens. In the app it opens and its editor takes the
    /// keys before the first repeat, and the editor drops a hold that began elsewhere.</summary>
    [Theory]
    [InlineData("New note in the toolbar")]
    [InlineData("New note")]
    [InlineData("New folder")]
    [InlineData("Duplicate")]
    [InlineData("Pin")]
    [InlineData("Unpin")]
    [InlineData("Add shortcut")]
    public void AHeldEnterOnAFilesButtonPressesItOnce(string which) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        var tree = new HeldTreeWorker();
        using var pane = new FilesPane(host, treeWorker: tree.Run);
        pane.Select("a.md");
        if (which == "Unpin")
        {
            pane.Sidebar.PinCommand.Execute(null);
            pane.SettleThePublication();
            pane.Select("a.md");
        }

        Button button = FilesButton(host, pane, which);
        pane.TakeTheKeys(button);
        string[] before = WrittenEntries(host);
        int heard = pane.Said.Count;
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        tree.Hold = true;
        try
        {
            HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
            host.Settle();
        }
        finally
        {
            tree.Release();
        }

        pane.SettleThePublication();
        Assert.True(clicks == 1, $"a held Enter pressed {which} {clicks} times");
        string? spoken = which switch
        {
            "Pin" => "Pinned ",
            "Unpin" => "Unpinned ",
            "Add shortcut" => "Added ",
            _ => null,
        };
        int done = spoken is not null
            ? pane.Said.Skip(heard).Count(line => line is A11yEvent.HostComposed { Text: var text }
                && text.StartsWith(spoken, StringComparison.Ordinal))
            : WrittenEntries(host).Except(before).Count();
        Assert.True(done == 1, $"a held Enter on {which} did its work {done} times");
    });

    /// <summary>A new press after a held Enter on New note presses it again, once (green on
    /// both: only the press is counted).</summary>
    [Fact]
    public void ANewEnterAfterAHeldOneOnNewNotePressesItAgain() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        var tree = new HeldTreeWorker();
        using var pane = new FilesPane(host, treeWorker: tree.Run);
        Button button = FilesButton(host, pane, "New note in the toolbar");
        pane.TakeTheKeys(button);
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        tree.Hold = true;
        int afterTheHold;
        try
        {
            HeldKeys.Hold(host.Shell, Key.Enter, repeats: 2);
            afterTheHold = clicks;
            HeldKeys.Down(host.Shell, Key.Enter, held: false);
            HeldKeys.Up(host.Shell, Key.Enter);
            host.Settle();
        }
        finally
        {
            tree.Release();
        }

        pane.SettleThePublication();
        Assert.Equal(afterTheHold + 1, clicks);
    });

    /// <summary>The Files button a held-Enter fact presses, by what it says.</summary>
    private static Button FilesButton(ShownShell host, FilesPane pane, string which) => which switch
    {
        "New note in the toolbar" => Assert.IsAssignableFrom<Button>(host.Body("SidebarNewNote")),
        "New note" => pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CreateNoteCommand),
        "New folder" => pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.CreateFolderCommand),
        "Duplicate" => pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DuplicateCommand),
        "Pin" => pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.PinCommand),
        "Unpin" => pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.UnpinCommand),
        "Add shortcut" => pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.AddShortcutCommand),
        _ => throw new ArgumentOutOfRangeException(nameof(which), which, "no Files button by that name"),
    };

    /// <summary>The notes at the vault's root and its Untitled folders: what New note, New
    /// folder and Duplicate write.</summary>
    private static string[] WrittenEntries(ShownShell host) =>
    [
        .. Directory.EnumerateFiles(host.Root, "*.md").Select(Path.GetFileName).OfType<string>(),
        .. Directory.EnumerateDirectories(host.Root, "Untitled*").Select(Path.GetFileName).OfType<string>(),
    ];

    /// <summary>#2233: a held Enter on Delete folder note opens its box once. The box's default,
    /// No, gives the keys back to the button, so a repeat answered the box and the next pressed
    /// the button again: the box opened once a repeat. Here the box is the pane's confirmation
    /// seam, which answers No at once, so each repeat at base reached the button; the fact
    /// shows the fence, and counts the box's openings.</summary>
    [Fact]
    public void AHeldEnterOnDeleteFolderNoteOpensItsBoxOnce() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("docs/inner.md", "# Inner\n"), ("docs/docs.md", "# Docs\n"));
        int asked = 0;
        using var pane = new FilesPane(host, confirm: _ =>
        {
            asked++;
            return false;
        });
        pane.Select("docs");
        Assert.True(pane.Node("docs").HasFolderNote, "premise: the folder has no note");
        Button deleteFolderNote = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.DeleteFolderNoteCommand);
        pane.TakeTheKeys(deleteFolderNote);

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        host.Settle();

        Assert.True(asked == 1, $"a held Enter opened Delete folder note's box {asked} times");
        Assert.True(File.Exists(Path.Combine(host.Root, "docs", "docs.md")), "the folder note went with the box answered No");
        pane.AssertTheKeysAreOn(deleteFolderNote, "Delete folder note");
    });

    /// <summary>Codex round 2: the box takes Enter's key-up, so the window never sees it.
    /// The reader cancels the box and presses Enter again, a new press by the keyboard's own
    /// account: Import… opens its box again. WPF, which saw no key-up, took the new press for
    /// the key held down repeating, and the fence swallowed it.</summary>
    [Fact]
    public void ANewEnterOnImportAfterItsBoxTookTheKeyUpOpensItAgain() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"));
        using var import = new HeldImport { CancelAtOnce = true };
        using var pane = new FilesPane(host, import: import);
        Button importButton = pane.CommandButton("SidebarFileActionsExpander", pane.Sidebar.ImportCommand);
        pane.TakeTheKeys(importButton);

        HeldKeys.Down(host.Shell, Key.Enter, held: false);
        host.Settle();
        Assert.True(import.Picks == 1, $"premise: Enter opened Import…'s box {import.Picks} times");
        // No key-up reaches the window: the box took it.
        HeldKeys.Down(host.Shell, Key.Enter, held: false);
        HeldKeys.Up(host.Shell, Key.Enter);
        host.Settle();

        Assert.True(import.Picks == 2, $"a new Enter after the box opened Import…'s box {import.Picks} times in all, not twice");
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, importButton), $"the keys are on {Describe(Keyboard.FocusedElement)}, not Import…");
    });

    /// <summary>Plan 47 CB-46, PR 46-17b (finding 7080803604.8): the same for Move To. Enter on
    /// the sheet's filter box moves a.md to the folder the arrows chose and closes the sheet,
    /// and the key-up never reaches the window. The reader opens Move To for b.md and presses
    /// Enter, a new press by the keyboard's own account: b.md moves too. On main WPF, which saw
    /// no key-up, took the new press for the key held down repeating, and the sheet's fence
    /// swallowed it.</summary>
    [Fact]
    public void ANewEnterOnMoveToAfterAMissedKeyUpMovesAgain() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"), ("docs/inner.md", "# Inner\n"));
        using var pane = new FilesPane(host);
        OpenMoveToOnDocs(host, pane, "a.md");

        HeldKeys.Down(host.Shell, Key.Enter, held: false);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => File.Exists(Path.Combine(host.Root, "docs", "a.md")) && pane.Sidebar.MoveToSheet is null, TimeSpan.FromSeconds(30)),
            "premise: Enter on Move To did not move a.md to docs");
        pane.SettleThePublication();
        // No key-up reaches the window: something else took it.
        OpenMoveToOnDocs(host, pane, "b.md");
        HeldKeys.Down(host.Shell, Key.Enter, held: false);
        HeldKeys.Up(host.Shell, Key.Enter);
        host.Settle();

        Assert.True(
            PumpedDispatcher.PumpUntil(() => File.Exists(Path.Combine(host.Root, "docs", "b.md")), TimeSpan.FromSeconds(10)),
            "a new Enter on Move To after a missed key-up did not move b.md");
        Assert.Null(pane.Sidebar.MoveToSheet);
    });

    /// <summary>Move To for <paramref name="path"/>, from the sidebar's command, loaded, the
    /// docs folder chosen, and the keys on its filter box, where Enter moves to the chosen
    /// row.</summary>
    private static void OpenMoveToOnDocs(ShownShell host, FilesPane pane, string path)
    {
        pane.Select(path);
        pane.Sidebar.MoveToCommand.Execute(null);
        MoveToPickerViewModel picker = pane.AwaitTheLoadedPicker();
        picker.SelectedRow = picker.Rows.Single(row => row.Kind == MoveToRowKind.Folder && row.Destination == "docs");
        host.Settle();
        FrameworkElement filter = host.Body("MoveToFilterTextBox");
        Assert.True(ReferenceEquals(filter, Keyboard.FocusedElement), $"premise: Move To for {path} left the keys on {Describe(Keyboard.FocusedElement)}, not its filter box");
    }

    /// <summary>A press as UI Automation makes it, which needs no mouse capture.</summary>
    private static void Press(Button button)
    {
        Assert.True(button.IsEnabled, $"{Describe(button)} was off when pressed");
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        PumpedDispatcher.Drain();
    }

    private static string Describe(object? element) => element switch
    {
        null => "nothing",
        Button { Content: string content } button => $"Button \"{content}\" ({AutomationProperties.GetAutomationId(button)})",
        FrameworkElement shown => $"{shown.GetType().Name} {(shown.Name.Length > 0 ? shown.Name : AutomationProperties.GetAutomationId(shown))} \"{AutomationProperties.GetName(shown)}\"",
        _ => element.GetType().Name,
    };

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "The Files pane keys-first fact timed out.");


    /// <summary>The element under <paramref name="root"/>'s logical tree whose AutomationId is
    /// <paramref name="id"/>: a collapsed item's content is there before it has a visual tree.
    /// </summary>
    private static T LogicalById<T>(DependencyObject root, string id)
        where T : FrameworkElement
    {
        var pending = new Stack<DependencyObject>([root]);
        while (pending.TryPop(out DependencyObject? next))
        {
            if (next is T match && AutomationProperties.GetAutomationId(match) == id)
            {
                return match;
            }

            foreach (object child in LogicalTreeHelper.GetChildren(next))
            {
                if (child is DependencyObject element)
                {
                    pending.Push(element);
                }
            }
        }

        throw new InvalidOperationException($"no {typeof(T).Name} with AutomationId {id} under {root}");
    }

    /// <summary>The Files sidebar attached to a shown shell through the lifecycle's own
    /// setter, so the window observes it as in the app (its Move To sheet, its status bar
    /// Cancel), built on the fact's thread after the shell installed the dispatcher's
    /// context, so its tree publications are posted.</summary>
    private sealed class FilesPane : IDisposable
    {
        private readonly ShownShell _host;

        public FilesPane(
            ShownShell host,
            Func<string, bool>? confirm = null,
            HeldImport? import = null,
            Func<Action, CancellationToken, Task>? treeWorker = null)
        {
            _host = host;
            string root = host.Root;
            Sidebar = new FilesSidebarViewModel(
                host.Session,
                Said.Add,
                vaultRoot: root,
                confirmDestructive: confirm,
                pickImportSources: import is null ? null : import.Pick,
                localAppDataRoot: Path.Combine(root, "device-state"),
                treeWorker: treeWorker,
                importWorker: import is null ? null : import.Run);
            PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion, TimeSpan.FromSeconds(30));
            SetLifecycleState(host, nameof(VaultLifecycleViewModel.FileSidebar), Sidebar);
            host.Shell.Activate();
            host.Settle();
        }

        public FilesSidebarViewModel Sidebar { get; }

        public List<A11yEvent> Said { get; } = [];

        public FileTreeNodeViewModel Node(string path) =>
            Assert.Single(Flatten(Sidebar.RootNodes), node => node.Path == path);

        public void Select(string path)
        {
            Sidebar.SelectedNode = Node(path);
            _host.Settle();
        }

        /// <summary>The group (Expander) <paramref name="name"/>, opened.</summary>
        public Expander Group(string name)
        {
            Expander group = Assert.IsType<Expander>(_host.Body(name));
            if (!group.IsExpanded)
            {
                group.IsExpanded = true;
                _host.Settle();
            }

            return group;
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

        public void TakeTheKeys(UIElement element)
        {
            _host.Settle();
            Assert.True(
                element.Focus() && ReferenceEquals(element, Keyboard.FocusedElement),
                $"keyboard premise: {Describe(element)} could not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
        }

        /// <summary>The posted tree publication applied, and what it queued run.</summary>
        public void SettleThePublication()
        {
            PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion, TimeSpan.FromSeconds(30));
            _host.Settle();
            PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion, TimeSpan.FromSeconds(30));
            _host.Settle();
        }

        public MoveToPickerViewModel AwaitTheLoadedPicker()
        {
            Assert.True(PumpedDispatcher.PumpUntil(() => Sidebar.MoveToSheet is { IsReady: true }, TimeSpan.FromSeconds(30)), "the Move To sheet never loaded its folders");
            _host.Settle();
            return Sidebar.MoveToSheet!;
        }

        public void AssertTheKeysAreOn(FrameworkElement where, string what)
        {
            IInputElement? keys = Keyboard.FocusedElement;
            Assert.True(
                keys is UIElement { IsVisible: true, IsEnabled: true } && KeysFirstRecorder.TheKeysAreIn(where),
                $"the keys are on {Describe(keys)}, not {what}");
        }

        public void Dispose()
        {
            try
            {
                SetLifecycleState(_host, nameof(VaultLifecycleViewModel.FileSidebar), null);
            }
            finally
            {
                PumpedDispatcher.PumpUntilDrained(Sidebar.BeginSessionShutdownAndCaptureWork().SessionWork, TimeSpan.FromSeconds(30));
            }
        }

        private static IEnumerable<FileTreeNodeViewModel> Flatten(IEnumerable<FileTreeNodeViewModel> nodes)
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
                ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone; the Files pane facts attach their sidebar through that property's setter."))
            .SetValue(host.Lifecycle, value);
    }

    /// <summary>An import whose pick waits for the fact (each pick its own), unless it
    /// hands over its source at once, and whose worker can be held until the fact releases
    /// it or the import is cancelled. A cancelled held worker never runs its work.</summary>
    private sealed class HeldImport : IDisposable
    {
        private readonly CancellationToken _fact = StaThread.Current;
        private readonly string _source = Path.Combine(Path.GetTempPath(), $"slate-import-source-{Guid.NewGuid():N}.md");
        private readonly List<TaskCompletionSource<IReadOnlyList<string>>> _picks = [];
        private readonly TaskCompletionSource _worker = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _workersStarted;
        private int _workRuns;

        public HeldImport() => File.WriteAllText(_source, "# Imported\n");

        public bool HandOverAtOnce { get; init; }

        /// <summary>Each pick returns nothing at once, as the box does when its default
        /// button, Cancel, is pressed.</summary>
        public bool CancelAtOnce { get; init; }

        public bool HoldTheWorker { get; init; }

        /// <summary>Plan 47 CB-16: a held worker that stays held through a cancel, until the
        /// fact releases it, so the import is still running after Cancel import's press.
        /// Released, it still runs no work: its token is cancelled.</summary>
        public bool HoldThroughTheCancel { get; init; }

        public string SourceName => Path.GetFileName(_source);

        public int Picks => _picks.Count;

        public int WorkersStarted => Volatile.Read(ref _workersStarted);

        public int WorkRuns => Volatile.Read(ref _workRuns);

        public Task<IReadOnlyList<string>> Pick()
        {
            var pick = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _picks.Add(pick);
            if (HandOverAtOnce)
            {
                pick.SetResult([_source]);
            }
            else if (CancelAtOnce)
            {
                pick.SetResult([]);
            }

            return pick.Task;
        }

        public async Task Run(Action work, CancellationToken cancellation)
        {
            Interlocked.Increment(ref _workersStarted);
            if (HoldTheWorker)
            {
                await (HoldThroughTheCancel ? _worker.Task.WaitAsync(Parks.Bound, _fact) : _worker.Task.WaitAsync(Parks.Bound, cancellation)).ConfigureAwait(false);
            }

            cancellation.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _workRuns);
            await Task.Run(work, cancellation).ConfigureAwait(false);
        }

        public void HandOverTheSource() => _picks[^1].SetResult([_source]);

        public void HandOverNothing() => _picks[^1].SetResult([]);

        public void ReleaseTheWorker() => _worker.TrySetResult();

        public void Dispose()
        {
            foreach (TaskCompletionSource<IReadOnlyList<string>> pick in _picks)
            {
                _ = pick.TrySetResult([]);
            }

            _ = _worker.TrySetCanceled();
            try
            {
                File.Delete(_source);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>The sidebar's tree worker, held from the moment the fact says so: every
    /// read asked after that waits for <see cref="Release"/>, for <see cref="ReleaseNext"/>
    /// to reach it, or for its cancellation. With <see cref="HoldPastCancellation"/> a held
    /// read does not return on its cancellation, as a directory read in the middle of a slow
    /// listing does not.</summary>
    private sealed class HeldTreeWorker
    {
        private readonly CancellationToken _fact = StaThread.Current;
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Queue<TaskCompletionSource> _reads = new();
        private int _held;

        public bool Hold { get; set; }

        public bool HoldPastCancellation { get; set; }

        public int Held => Volatile.Read(ref _held);

        public async Task Run(Action work, CancellationToken cancellation)
        {
            if (Hold)
            {
                var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_reads)
                {
                    _reads.Enqueue(read);
                }

                Interlocked.Increment(ref _held);
                Task released = Task.WhenAny(_gate.Task, read.Task);
                await (HoldPastCancellation ? released.WaitAsync(Parks.Bound, _fact) : released.WaitAsync(Parks.Bound, cancellation)).ConfigureAwait(false);
            }

            await Task.Run(work, cancellation).ConfigureAwait(false);
        }

        /// <summary>Lets every held read and every later one run.</summary>
        public void Release() => _gate.TrySetResult();

        /// <summary>Lets the oldest held read that has not been let go run.</summary>
        public void ReleaseNext()
        {
            TaskCompletionSource? read;
            lock (_reads)
            {
                _ = _reads.TryDequeue(out read);
            }

            read?.TrySetResult();
        }
    }
}
