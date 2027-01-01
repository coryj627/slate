// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>Plan 47 CB-46, 46-51b (#2190): Export as base on the Queries leaf during a change.
/// The workspace says the wait line and exports nothing during a change, but the window asked
/// for the file first: the save dialog came up, the reader chose a file, and only then was the
/// wait said, so the file chosen was lost. The wait now comes before the dialog, and the export
/// still says it when a change starts while the dialog is open. The real window, with its
/// dialog replaced (<c>MainWindow.ShowSavedQueryExportDialog</c>), so no press opens the system's
/// dialog.</summary>
public sealed partial class RightPaneLeafRegionTests
{
    /// <summary>Three presses of Export as base…, each an Enter on the button through the window's
    /// own input. Inside a rename in the Files tree the wait line is said once, no file is asked
    /// for and nothing is written. Once the rename ends, a change that starts while the dialog is
    /// open (the sidebar's change flag, raised from inside the dialog and lowered after the press)
    /// is refused by the export itself: the file was asked for once, the wait line is said once
    /// and nothing is written, so the file has to be chosen again. Then the press asks again and
    /// exports. Where the window has no seam for its dialog the fact stops on that premise before
    /// any press, since a press there opens the system's dialog.</summary>
    [Fact]
    public void ExportAsBaseDuringAChangeSaysWaitBeforeItAsksForAFile() => RunSta(() =>
    {
        using var host = new ShownShell(
            startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"), ("r.md", "# R\n"));
        PropertyInfo? show = typeof(MainWindow).GetProperty("ShowSavedQueryExportDialog", GateMembers);
        Assert.True(
            show is not null,
            "premise: the window has no seam for Export as base's save dialog, so a press would open the system's dialog");
        var sidebarSaid = new List<A11yEvent>();
        using var files = new ShownShellSidebar(host, announce: sidebarSaid.Add);
        FilesSidebarViewModel sidebar = files.Sidebar;
        // As the vault lifecycle wires the gate (VaultLifecycleViewModel.InitializeWorkspace), by
        // name, as the gate's other window facts wire it, so this builds before the gate exists.
        PropertyInfo? reason = typeof(WorkspaceViewModel).GetProperty("StructuralChangeBusyReason", GateMembers);
        PropertyInfo? report = typeof(WorkspaceViewModel).GetProperty("ReportStructuralChangeBusy", GateMembers);
        Assert.True(reason is not null && report is not null, "premise: the workspace has no change gate to wire");
        reason.SetValue(host.Workspace, (Func<string?>)(() => sidebar.StructuralChangeBusyReason));
        report.SetValue(host.Workspace, (Func<bool>)sidebar.TryReportStructuralChangeBusy);
        MethodInfo? setTheFlag = typeof(FilesSidebarViewModel).GetProperty("IsStructuralChangeRunning", GateMembers)
            ?.GetSetMethod(nonPublic: true);
        Assert.True(setTheFlag is not null, "premise: the sidebar's change flag has no setter");
        // The click makes the chosen path vault-relative from the vault's folder, which the shown
        // shell leaves empty.
        PropertyInfo? vaultPath = typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.VaultPath), GateMembers);
        Assert.True(vaultPath is not null, "premise: the lifecycle has no VaultPath to set");
        vaultPath.SetValue(host.Lifecycle, host.Root);
        string exported = Path.Combine(host.Root, "Exported.base");
        var asked = new List<string>();
        Action? whileAsking = null;
        show.SetValue(host.Shell, (Func<Microsoft.Win32.SaveFileDialog, bool?>)(dialog =>
        {
            asked.Add(dialog.FileName);
            whileAsking?.Invoke();
            dialog.FileName = exported;
            return true;
        }));
        sidebar.SelectedNode = Assert.Single(sidebar.RootNodes, node => node.Path == "r.md");
        host.Settle();
        Button export = TheKeysOnExport(host, "All notes");

        // A: the press comes inside a rename.
        int waitsBefore = WaitLines(sidebarSaid);
        bool reached = false;
        bool enabledDuring = false;
        bool keysOnExportDuring = false;
        string keysDuring = "unread";
        sidebar.BeforeStructuralCommitForTesting = () =>
        {
            sidebar.BeforeStructuralCommitForTesting = null;
            reached = true;
            enabledDuring = export.IsEnabled;
            keysOnExportDuring = ReferenceEquals(Keyboard.FocusedElement, export);
            keysDuring = Describe(Keyboard.FocusedElement);
            if (enabledDuring && keysOnExportDuring)
            {
                PressIn(host, Key.Enter);
            }
        };

        try
        {
            sidebar.MutationName = "r2.md";
            Assert.True(sidebar.TryRenameSelected(), $"premise: the rename of r.md did not run: {sidebar.Status}");
            host.Settle();
        }
        finally
        {
            sidebar.BeforeStructuralCommitForTesting = null;
        }

        Assert.True(reached, "premise: the rename's seam was not reached");
        Assert.True(enabledDuring, "premise: Export as base… was off during the change, so the press never reached it");
        Assert.True(keysOnExportDuring, $"premise: the keys were on {keysDuring} during the change, not on Export as base…");
        int waits = WaitLines(sidebarSaid) - waitsBefore;
        Assert.True(asked.Count == 0, $"Export as base… during the change asked for a file {asked.Count} times before it said wait");
        Assert.True(waits == 1, $"Export as base… during the change said the wait line {waits} times, not once");
        Assert.True(Exports(host) == 0, $"Export as base… during the change said {Exports(host)} export results");
        Assert.False(File.Exists(exported), "Export as base… during the change wrote the file");

        // B: a change starts while the dialog is open.
        waitsBefore = WaitLines(sidebarSaid);
        whileAsking = () => setTheFlag.Invoke(sidebar, [true]);
        try
        {
            Assert.True(
                export.IsEnabled && export.Focus() && ReferenceEquals(Keyboard.FocusedElement, export),
                $"premise: Export as base… could not take the keys after the change (they are on {Describe(Keyboard.FocusedElement)})");
            PressIn(host, Key.Enter);
            host.Settle();
        }
        finally
        {
            whileAsking = null;
            setTheFlag.Invoke(sidebar, [false]);
        }

        waits = WaitLines(sidebarSaid) - waitsBefore;
        Assert.Equal("All notes.base", Assert.Single(asked));
        Assert.True(waits == 1, $"a change that started while the dialog was open was said {waits} times, not once");
        Assert.True(Exports(host) == 0, $"a change that started while the dialog was open let {Exports(host)} export results through");
        Assert.False(File.Exists(exported), "the export wrote the file while a change that started during its dialog ran");

        // C: no change runs: the press asks again and exports.
        Assert.True(
            export.Focus() && ReferenceEquals(Keyboard.FocusedElement, export),
            $"premise: Export as base… could not take the keys again (they are on {Describe(Keyboard.FocusedElement)})");
        PressIn(host, Key.Enter);
        host.Settle();

        Assert.True(asked.Count == 2, $"with no change running Export as base… asked for a file {asked.Count - 1} times, not once");
        Assert.True(File.Exists(exported), "with no change running Export as base… wrote no file");
        Assert.True(
            host.Announced.Count(said => said is A11yEvent.BasesSavedQueryExported) == 1 && Exports(host) == 1,
            $"with no change running Export as base… said {Exports(host)} export results, not the one export");
    });

    /// <summary>The saved query <paramref name="name"/> listed and selected on the Queries leaf,
    /// and the keys on Export as base….</summary>
    private static Button TheKeysOnExport(ShownShell host, string name)
    {
        string id = SaveQueryIn(host.Session, name);
        ListBox list = ShowTheQueries(host, "QueriesSavedList");
        list.SelectedIndex = 0;
        list.UpdateLayout();
        Assert.True(
            list.SelectedItem is SavedQuerySummary selected && selected.Id == id,
            $"premise: the saved query {name} is not the one selected");
        Button export = QueriesElement<Button>(host, "QueriesExport");
        _ = host.Shell.Activate();
        host.Settle();
        Assert.True(
            export.IsEnabled && export.Focus() && ReferenceEquals(export, Keyboard.FocusedElement),
            $"keyboard premise: Export as base… could not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
        host.Settle();
        return export;
    }

    /// <summary>What the workspace said of saved query exports: one made, one that failed, one
    /// refused for an empty path, or one refused for a path outside the vault.</summary>
    private static int Exports(ShownShell host) => host.Announced.Count(said =>
        said is A11yEvent.BasesSavedQueryExported or A11yEvent.BasesSavedQueryExportFailed
            or A11yEvent.BasesSavedQueryExportPathNeeded or A11yEvent.BasesPathOutsideVault);
}
