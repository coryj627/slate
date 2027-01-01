// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Plan 47 CB-46, 46-51b (#2190; the owner's answer of 2026-12-25, "Say
// wait"): every command the palette and the chords can run is named once
// here, by what it does while a rename, a move or an undo runs.
//
// SaysWait: the row stays on, and the bridge refuses its press with the busy
// sentence before the command runs, so the palette says it once and stays
// open. These are the commands that change the file tree or write a file
// from a press: the sidebar's own, New Note from Template and the base
// exports; and New query, whose seed takes the Bases registry's lock.
//
// ChecksAtItsOwnPress: the command opens a surface that writes nothing
// itself; the surface's own write says wait when it is pressed. Each names
// where.
//
// ChangesNoFileTree: everything else. A new command lands in none of the
// three, and the first fact fails until it is placed.

using System.Windows.Input;
using System.Windows.Threading;
using SlateWindows.Commands;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests.Censuses;

[Trait("census", "palette-rows-that-say-wait")]
public sealed class PaletteRowsThatSayWaitCensus
{
    /// <summary>The commands the bridge refuses with the busy sentence while
    /// a change runs.</summary>
    internal static readonly string[] SaysWait =
    [
        ChordTable.Ids.NewNote,
        ChordTable.Ids.NewCanvas,
        ChordTable.Ids.NewFolder,
        ChordTable.Ids.ImportFilesAndFolders,
        ChordTable.Ids.RenameEntry,
        ChordTable.Ids.MoveTo,
        ChordTable.Ids.DeleteEntry,
        ChordTable.Ids.SidebarTrashSelected,
        ChordTable.Ids.DuplicateEntry,
        ChordTable.Ids.AddTag,
        ChordTable.Ids.RemoveTag,
        ChordTable.Ids.CreateFolderNote,
        ChordTable.Ids.DeleteFolderNote,
        ChordTable.Ids.SidebarRefresh,
        ChordTable.Ids.NewFromTemplate,
        ChordTable.Ids.BasesExportCsv,
        ChordTable.Ids.BasesExportMarkdown,
        ChordTable.Ids.BasesNewQuery,
    ];

    /// <summary>The commands whose surface checks at its own write, with
    /// where.</summary>
    internal static readonly (string Id, string Where)[] ChecksAtItsOwnPress =
    [
        (ChordTable.Ids.ShowHistoryPanel, "History's Restore As and Recover As, refused in the row"),
        (ChordTable.Ids.BasesEditViewFilters, "the builder's Save As Base and Save to View, refused in the sheet, and its saved query saves"),
        (ChordTable.Ids.GraphOpenTab, "the graph's Create note, off with the reason and refused at the workspace's create"),
        (ChordTable.Ids.GraphShowConnections, "the Connections leaf's Create note, off with the reason and refused at the workspace's create"),
        (ChordTable.Ids.CanvasConvertToNote, "the prompt's Create, refused in the canvas's convert before its intent"),
    ];

    /// <summary>The commands that create, move, rename or delete no file.
    /// Some write into an open file (Save, a canvas's edits, a view's
    /// sort); while every change runs on the window's thread, none of
    /// them can run inside one.</summary>
    internal static readonly string[] ChangesNoFileTree =
    [
        ChordTable.Ids.VaultOpen,
        ChordTable.Ids.VaultClose,
        ChordTable.Ids.QuickOpen,
        ChordTable.Ids.JumpToBibliography,
        ChordTable.Ids.NewTab,
        ChordTable.Ids.CloseTab,
        ChordTable.Ids.ReopenClosedTab,
        ChordTable.Ids.NextTab,
        ChordTable.Ids.PreviousTab,
        ChordTable.Ids.MoveTabLeft,
        ChordTable.Ids.MoveTabRight,
        ChordTable.Ids.SplitRight,
        ChordTable.Ids.SplitDown,
        ChordTable.Ids.FocusPaneLeft,
        ChordTable.Ids.FocusPaneRight,
        ChordTable.Ids.FocusPaneAbove,
        ChordTable.Ids.FocusPaneBelow,
        ChordTable.Ids.FocusNextPane,
        ChordTable.Ids.FocusPreviousPane,
        ChordTable.Ids.GrowPane,
        ChordTable.Ids.ShrinkPane,
        ChordTable.Ids.WidenFilesSidebar,
        ChordTable.Ids.NarrowFilesSidebar,
        ChordTable.Ids.WidenRightPane,
        ChordTable.Ids.NarrowRightPane,
        ChordTable.Ids.ClosePane,
        ChordTable.Ids.OpenInNewTab,
        ChordTable.Ids.OpenInSplit,
        ChordTable.Ids.ToggleRightPane,
        ChordTable.Ids.ToggleFilesSidebar,
        ChordTable.Ids.ToggleSearch,
        ChordTable.Ids.OpenSettings,
        ChordTable.Ids.SwitchTheme,
        ChordTable.Ids.EditorFindInNote,
        ChordTable.Ids.EditorFindNext,
        ChordTable.Ids.EditorFindPrevious,
        ChordTable.Ids.RefreshSyncDiagnostics,
        ChordTable.Ids.Save,
        ChordTable.Ids.ToggleViewMode,
        ChordTable.Ids.CitationSummary,
        ChordTable.Ids.AddProperty,
        ChordTable.Ids.BulkRenameProperties,
        ChordTable.Ids.EditorZoomIn,
        ChordTable.Ids.EditorZoomOut,
        ChordTable.Ids.EditorActualSize,
        ChordTable.Ids.ToggleSpellCheck,
        ChordTable.Ids.ToggleReadingLinkTarget,
        ChordTable.Ids.ToggleHistoryChangesSinceOpen,
        ChordTable.Ids.ReloadBibliography,
        ChordTable.Ids.ActivateAtCaret,
        ChordTable.Ids.PreviewEmbed,
        ChordTable.Ids.TasksReview,
        ChordTable.Ids.BasesOpenViewSwitcher,
        ChordTable.Ids.BasesNextView,
        ChordTable.Ids.BasesPreviousView,
        ChordTable.Ids.BasesSortByColumn,
        ChordTable.Ids.BasesSaveSortToView,
        ChordTable.Ids.BasesViewAsTable,
        ChordTable.Ids.BasesViewAsList,
        ChordTable.Ids.BasesQuickFilter,
        ChordTable.Ids.BasesWhereAmI,
        ChordTable.Ids.BasesOpenRow,
        ChordTable.Ids.BasesCopyLink,
        ChordTable.Ids.BasesShowBacklinks,
        ChordTable.Ids.BasesEditProperty,
        ChordTable.Ids.BasesCopyMarkdown,
        ChordTable.Ids.BasesResultsPopover,
        ChordTable.Ids.BasesRefresh,
        ChordTable.Ids.CanvasShowOutline,
        ChordTable.Ids.CanvasShowTable,
        ChordTable.Ids.CanvasShowVisual,
        ChordTable.Ids.GraphConnectionsDeeper,
        ChordTable.Ids.GraphConnectionsShallower,
        ChordTable.Ids.GraphConnectionsBack,
        ChordTable.Ids.GraphOrphans,
        ChordTable.Ids.GraphUnresolved,
        ChordTable.Ids.GraphMostLinked,
        ChordTable.Ids.GraphWhereAmI,
        ChordTable.Ids.GraphSetVerbosityTerse,
        ChordTable.Ids.GraphSetVerbosityStandard,
        ChordTable.Ids.GraphSetVerbosityVerbose,
        ChordTable.Ids.CanvasNewCard,
        ChordTable.Ids.CanvasWhereAmI,
        ChordTable.Ids.CanvasConnectTo,
        ChordTable.Ids.CanvasConnectMode,
        ChordTable.Ids.CanvasToggleMark,
        ChordTable.Ids.CanvasClearMarks,
        ChordTable.Ids.CanvasDelete,
        ChordTable.Ids.CanvasEditCard,
        ChordTable.Ids.CanvasRenameGroup,
        ChordTable.Ids.CanvasSetColor,
        ChordTable.Ids.CanvasClearColor,
        ChordTable.Ids.CanvasNewGroup,
        ChordTable.Ids.CanvasAddLink,
        ChordTable.Ids.CanvasMoveIntoGroup,
        ChordTable.Ids.CanvasEditConnection,
        ChordTable.Ids.CanvasDeleteConnection,
        ChordTable.Ids.CanvasAddNote,
        ChordTable.Ids.CanvasAddMedia,
        ChordTable.Ids.CanvasLocateFile,
        ChordTable.Ids.CanvasRemoveFromGroup,
        ChordTable.Ids.CanvasCreateConnectedCard,
        ChordTable.Ids.CanvasCreateConnectedCardDirectional,
        ChordTable.Ids.CanvasDuplicate,
        ChordTable.Ids.CanvasShowMarks,
        ChordTable.Ids.CanvasGroupMarked,
        ChordTable.Ids.CanvasDeleteMarked,
        ChordTable.Ids.CanvasColorMarked,
        ChordTable.Ids.CanvasPlaceBelow,
        ChordTable.Ids.CanvasPlaceRightOf,
        ChordTable.Ids.CanvasPlaceAbove,
        ChordTable.Ids.CanvasPlaceLeftOf,
        ChordTable.Ids.CanvasAlignWith,
        ChordTable.Ids.CanvasMoveMode,
        ChordTable.Ids.CanvasResizeMode,
        ChordTable.Ids.CanvasResizeDefaultSize,
        ChordTable.Ids.CanvasResizeFitContent,
        ChordTable.Ids.CanvasNextCard,
        ChordTable.Ids.CanvasPreviousCard,
        ChordTable.Ids.CanvasEnterGroup,
        ChordTable.Ids.CanvasExitGroup,
        ChordTable.Ids.CanvasFollowConnectionForward,
        ChordTable.Ids.CanvasFollowConnectionBack,
        ChordTable.Ids.CanvasTracePath,
        ChordTable.Ids.CanvasFilterCards,
        ChordTable.Ids.CanvasClearFilter,
        ChordTable.Ids.CanvasCommitMode,
        ChordTable.Ids.CanvasCancelMode,
        ChordTable.Ids.CanvasToggleFollowSelection,
        ChordTable.Ids.SidebarOpen,
        ChordTable.Ids.CancelImport,
        ChordTable.Ids.CopyPath,
        ChordTable.Ids.RevealInFinder,
        ChordTable.Ids.CopyWikilink,
        ChordTable.Ids.PinNote,
        ChordTable.Ids.UnpinNote,
        ChordTable.Ids.UnpinAllInFolder,
        ChordTable.Ids.UseVaultDefaultSort,
        ChordTable.Ids.AddShortcut,
        ChordTable.Ids.RemoveShortcut,
        ChordTable.Ids.ClearRecents,
        ChordTable.Ids.CollapseAll,
        ChordTable.Ids.ExpandLoaded,
        ChordTable.Ids.HistoryBack,
        ChordTable.Ids.HistoryForward,
        ChordTable.Ids.ToggleLayout,
        ChordTable.Ids.SidebarClearFilter,
        ChordTable.Ids.SidebarToggleTags,
        ChordTable.Ids.CanvasZoomIn,
        ChordTable.Ids.CanvasZoomOut,
        ChordTable.Ids.CanvasActualSize,
        ChordTable.Ids.CanvasFitCanvas,
        ChordTable.Ids.CanvasZoomToSelection,
        ChordTable.Ids.GraphZoomIn,
        ChordTable.Ids.GraphZoomOut,
        ChordTable.Ids.GraphActualSize,
        ChordTable.Ids.GraphFitGraph,
        .. Enumerable.Range(1, 9).Select(ChordTable.Ids.OpenShortcut),
    ];

    /// <summary>Each command the bridge can resolve is in exactly one list,
    /// and the bridge refuses, while a change runs, exactly the commands in
    /// <see cref="SaysWait"/>, judged on a real vault's lifecycle host. Inside
    /// a rename the bridge's own action refuses each of them with the busy
    /// sentence, so the command is not reached; a row that is off here is
    /// refused for its own reason first, so the busy refusal is proved for
    /// the rows that are on. Red at the base: the four workspace rows were
    /// not refused.</summary>
    [Fact]
    public void EveryRowSaysWaitExactlyWhereTheCensusSays() => StaThread.RunPumped(
        () =>
        {
            string[] named = [.. SaysWait, .. ChecksAtItsOwnPress.Select(row => row.Id), .. ChangesNoFileTree];
            string[] twice = [.. named.GroupBy(id => id, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key)];
            Assert.True(twice.Length == 0, $"named in more than one place: {string.Join(", ", twice)}");
            string[] unnamed = [.. SlateCommandRegistrar.ResolvableIds.Except(named, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            Assert.True(unnamed.Length == 0, $"commands the census does not place: {string.Join(", ", unnamed)}");
            string[] gone = [.. named.Except(SlateCommandRegistrar.ResolvableIds, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            Assert.True(gone.Length == 0, $"the census names commands the bridge does not resolve: {string.Join(", ", gone)}");

            using var rig = new WorkspaceChangeGateTests.Rig();
            ISlateCommandHost host = rig.Lifecycle;
            string[] unresolved = [.. SaysWait.Where(id => SlateCommandRegistrar.Resolve(host, id) is null)];
            Assert.True(unresolved.Length == 0, $"premise: the rig does not mount {string.Join(", ", unresolved)}");
            string[] refused =
            [
                .. SlateCommandRegistrar.ResolvableIds
                    .Where(id => SlateCommandRegistrar.Resolve(host, id) is ICommand command && host.IsGuardedDuringAChange(command))
                    .Order(StringComparer.Ordinal),
            ];

            Assert.Equal(SaysWait.Order(StringComparer.Ordinal).ToArray(), refused);

            // Spec line 772: inside a held change the bridge's own action refuses
            // each SaysWait row before its execute: with the busy sentence, or
            // with the row's own reason when the row is off. It proves the busy
            // refusal only for the rows that are on here (the premise below asks
            // for one): a row that is off is refused for its own reason first,
            // so for it this shows only that the bridge does not run it. It reads
            // the bridge's message, not what the palette says.
            string[] wrong = [];
            int saidWait = 0;
            rig.DuringARename(() =>
            {
                saidWait = SaysWait.Count(id => SlateCommandRegistrar.DisabledReason(host, id) is null);
                wrong = [.. SaysWait.Select(id => WhatTheBridgeDid(host, id)).OfType<string>()];
            });
            Assert.True(saidWait > 0, "premise: inside the change every SaysWait row is off for its own reason");
            Assert.True(wrong.Length == 0, $"inside a change: {string.Join("; ", wrong)}");
        },
        TimeSpan.FromSeconds(120),
        "the palette rows census timed out.");

    /// <summary>The palette's bridge invoked for <paramref name="id"/>:
    /// null when it refused the row before its execute, with the row's own
    /// reason when the row is off and the busy sentence otherwise; else what
    /// it did instead.</summary>
    private static string? WhatTheBridgeDid(ISlateCommandHost host, string id)
    {
        string expected = SlateCommandRegistrar.DisabledReason(host, id) ?? SlateCommandRegistrar.StructuralMutationBusyReason;
        try
        {
            new DispatcherCommandAction(Dispatcher.CurrentDispatcher, host, id).Invoke();
            return $"{id} ran";
        }
        catch (CommandException.ActionFailed refused)
        {
            return refused.message == expected ? null : $"{id} refused with: {refused.message}";
        }
    }
}
