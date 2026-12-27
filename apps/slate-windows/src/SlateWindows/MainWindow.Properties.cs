// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using SlateWindows.Grids;
using SlateWindows.Panels;

using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// W4-4 (#736): the window layer of the property surfaces — the
/// dialogs the workspace seam delegates out (delete confirmation
/// with CANCEL as the default action, the three-way conflict
/// resolution, the vault-rooted wikilink picker), sheet focus
/// choreography, and the bulk-rename preview grid binding.
/// </summary>
public partial class MainWindow
{
    private BulkRenameViewModel? _observedBulkRenameSheet;
    private IInputElement? _focusBeforeSheet;

    private static readonly IReadOnlyList<AccessibleGridColumn> BulkRenameColumns =
    [
        new AccessibleGridColumn
        {
            Header = "Path",
            Cell = row => ((BulkRenameViewModel.PreviewRow)row).Path,
            IsRowHeader = true,
        },
        new AccessibleGridColumn
        {
            Header = "Status",
            Cell = row => ((BulkRenameViewModel.PreviewRow)row).Status,
        },
        new AccessibleGridColumn
        {
            Header = "Before",
            Cell = row => ((BulkRenameViewModel.PreviewRow)row).Before,
        },
        new AccessibleGridColumn
        {
            Header = "After",
            Cell = row => ((BulkRenameViewModel.PreviewRow)row).After,
        },
    ];

    /// <summary>W0.5-3 residue: dialog guidance for Ctrl+Shift+R refused
    /// beneath a higher sheet (#1118) — the template flow's
    /// dialog-busy partition, with this verb.</summary>
    internal const string BulkRenameDialogBusyReason =
        "Finish or cancel the current dialog before renaming properties.";

    private void WireWorkspaceProperties(WorkspaceViewModel workspace)
    {
        workspace.PropertyDeleteConfirmation = ConfirmPropertyDelete;
        workspace.PropertyConflictDialog = ShowPropertyConflictDialog;
        workspace.WikilinkPicker = PickWikilinkTarget;
        // #1118: the bulk-rename openers — chord, menu, palette row —
        // pass one admission inside the workspace's open.
        workspace.BulkRenameOpenAdmission = TryClearTheWayForBulkRename;
        workspace.PropertyChanged += Workspace_PropertySheetChanged;
        workspace.PropertyRowWriteStarting += Workspace_PropertyRowWriteStarting;
    }

    private void UnwireWorkspaceProperties(WorkspaceViewModel workspace)
    {
        workspace.PropertyChanged -= Workspace_PropertySheetChanged;
        workspace.PropertyRowWriteStarting -= Workspace_PropertyRowWriteStarting;
        workspace.BulkRenameOpenAdmission = null;
        ObserveBulkRenameSheet(null);
    }

    /// <summary>
    /// Applies <see cref="ModalSurfaces.DecideBulkRenameOpen"/>,
    /// performing the dismissal it calls for — the bulk-rename twin of
    /// <see cref="TryClearTheWayForTemplates"/> (#1118). Runs INSIDE the
    /// workspace's open, so every opener passes one gate; the sheet's
    /// own focus capture (<c>_focusBeforeSheet ??=</c> at presentation)
    /// keeps the lineage adopted here.
    /// </summary>
    private bool TryClearTheWayForBulkRename()
    {
        switch (ModalSurfaces.DecideBulkRenameOpen(OpenModalSurface))
        {
            case PaletteOpenDecision.Open:
                return true;
            case PaletteOpenDecision.DismissQuickOpenThenOpen:
                _focusBeforeSheet ??= ConsumePreSwitcherFocus();
                _viewModel.QuickSwitcher!.Dismiss();
                return true;
            case PaletteOpenDecision.DismissSearchThenOpen:
                IInputElement? preSearch = ConsumePreSearchFocus();
                _viewModel.Search.Supersede();
                _focusBeforeSheet ??= preSearch;
                return true;
            case PaletteOpenDecision.DismissPaletteThenOpen:
                IInputElement? prePalette = ConsumePrePaletteFocus();
                _viewModel.Palette.Dismiss();
                _focusBeforeSheet ??= prePalette;
                return true;
            default:
                // A refusal must speak, never be a dead key (the
                // template flow's three-way red-team finding).
                _announcer.Post(new A11yEvent.HostComposed(
                    BulkRenameDialogBusyReason, A11yPriority.Medium));
                return false;
        }
    }

    /// <summary>Cancel is the DEFAULT action and never deletes
    /// (feature contract 5); the modal restores focus to the row.</summary>
    private bool ConfirmPropertyDelete(string title, string message)
    {
        MessageBoxResult result = MessageBox.Show(
            this,
            message,
            title,
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel);
        return result == MessageBoxResult.OK;
    }

    /// <summary>The conflict resolution (§2.6) on the MessageBox
    /// precedent (the vault-close YesNoCancel shape): Yes = Keep
    /// Mine, No = Reload from Disk, Cancel (default) leaves the
    /// panel as it was.</summary>
    private void ShowPropertyConflictDialog(
        string filename, string key, Action keepMine, Action reloadFromDisk)
    {
        string message =
            PropertyPhrase.ConflictMessage(filename, key)
            + $"\n\nYes — Keep Mine: {PropertyPhrase.ConflictKeepMineHint}"
            + $"\nNo — Reload from Disk: {PropertyPhrase.ConflictReloadHint}"
            + $"\nCancel: {PropertyPhrase.ConflictCancelHint}";
        MessageBoxResult result = MessageBox.Show(
            this,
            message,
            PropertyPhrase.ConflictTitle,
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel);
        if (result == MessageBoxResult.Yes)
        {
            keepMine();
        }
        else if (result == MessageBoxResult.No)
        {
            reloadFromDisk();
        }
    }

    /// <summary>Vault-rooted .md picker: stores the vault-relative
    /// path minus ".md"; an outside-vault selection degrades to the
    /// filename (§2.2). The result lands in the row DRAFT only.</summary>
    private string? PickWikilinkTarget()
    {
        string vaultRoot = _viewModel.VaultPath;
        if (string.IsNullOrEmpty(vaultRoot))
        {
            return null;
        }
        var dialog = new OpenFileDialog
        {
            Title = "Pick vault file",
            InitialDirectory = vaultRoot,
            Filter = "Markdown notes (*.md)|*.md",
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return null;
        }
        string root = System.IO.Path.TrimEndingDirectorySeparator(vaultRoot);
        string target = dialog.FileName.StartsWith(
                root + System.IO.Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)
            ? System.IO.Path.GetRelativePath(root, dialog.FileName).Replace('\\', '/')
            : System.IO.Path.GetFileName(dialog.FileName);
        return target.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            ? target[..^3]
            : target;
    }

    private void Workspace_PropertySheetChanged(
        object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (sender is not WorkspaceViewModel workspace)
        {
            return;
        }
        if (eventArgs.PropertyName == nameof(WorkspaceViewModel.AddPropertySheet))
        {
            if (workspace.AddPropertySheet is { } addProperty)
            {
                _focusBeforeSheet ??= CapturePreSheetFocus();
                LandInOpeningSurface(
                    ModalSurface.AddProperty,
                    AddPropertyOverlay,
                    AddPropertyKeyTextBox,
                    AddPropertyKeyTextBox.Focus,
                    () => ReferenceEquals(_observedWorkspace?.AddPropertySheet, addProperty));
            }
            else
            {
                RestoreFocusAfterSheet(AddPropertyOverlay);
            }
        }
        else if (eventArgs.PropertyName == nameof(WorkspaceViewModel.BulkRenameSheet))
        {
            ObserveBulkRenameSheet(workspace.BulkRenameSheet);
            if (workspace.BulkRenameSheet is { } bulkRename)
            {
                _focusBeforeSheet ??= CapturePreSheetFocus();
                BindBulkRenameGrid(bulkRename);
                LandInOpeningSurface(
                    ModalSurface.BulkRename,
                    BulkRenameOverlay,
                    BulkRenameOldKeyTextBox,
                    BulkRenameOldKeyTextBox.Focus,
                    () => ReferenceEquals(_observedWorkspace?.BulkRenameSheet, bulkRename));
            }
            else
            {
                RestoreFocusAfterSheet(BulkRenameOverlay);
            }
        }
    }

    private void RestoreFocusAfterSheet(UIElement closingRoot)
    {
        IInputElement? previous = _focusBeforeSheet;
        _focusBeforeSheet = null;
        // Plan 47 CB-46 (#2092): the Files sidebar's newest intent at the close, as
        // Move To's return reads it (CB-39).
        FilesSidebarViewModel? sidebar = _observedFileSidebar;
        long closeIntent = sidebar?.NewestIntent ?? 0;
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                // Codex rounds 2-3 (#742): under the original stacking
                // design a palette-invoked sheet's captured target was
                // the collapsed palette box, and search stayed open
                // beneath — so the topmost-search rule runs FIRST
                // (invariant 4's backstop now that SD-5 made that
                // state unreachable; see TryFocusSearchIfTopmost).
                if (TryFocusSearchIfTopmost())
                {
                    return;
                }

                // Plan 47 CB-17b PR 2: never beneath the topmost surface still open
                // (a sheet presented over another and closed).
                if (RestoreGivesWayToTheTopmost(previous))
                {
                    return;
                }

                // Plan 47 CB-46 (#2092): a newer intent taken since the close that holds
                // the keys outside the closed surface (a Reveal in File Tree that landed
                // on its row, the reader's own selection) is where the reader is now, and
                // the return gives way. One that moved no keys does not (Codex round 1 on
                // 46-49a).
                if (ANewerIntentHoldsTheKeys(sidebar, closeIntent, closingRoot))
                {
                    return;
                }

                // Red team after round 11: a failed restore was a bare
                // ignored Focus() — the one census member with no miss
                // fallback, stranding focus on the window root when
                // the captured element had been destroyed (a panel
                // republish) or collapsed (a dismissed picker box).
                if (!LandToken(previous))
                {
                    FocusActiveEditorPane();
                }
            },
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ObserveBulkRenameSheet(BulkRenameViewModel? sheet)
    {
        if (ReferenceEquals(_observedBulkRenameSheet, sheet))
        {
            return;
        }
        if (_observedBulkRenameSheet is not null)
        {
            _observedBulkRenameSheet.RunPublished -= BulkRenameSheet_RunPublished;
            _observedBulkRenameSheet.WorkStarting -= BulkRenameSheet_WorkStarting;
        }
        _observedBulkRenameSheet = sheet;
        if (sheet is not null)
        {
            sheet.RunPublished += BulkRenameSheet_RunPublished;
            sheet.WorkStarting += BulkRenameSheet_WorkStarting;
        }
    }

    /// <summary>Plan 47 CB-17b (#1866, CD11): an admitted apply turns Apply off with the
    /// sheet in flight. The keys leave Apply first, through the sheet's landing, for Old
    /// property key, where the guard put them after the off: never Close, whose press during
    /// an apply cancels it.</summary>
    private void BulkRenameSheet_WorkStarting()
    {
        if (Keyboard.FocusedElement is System.Windows.Controls.Button apply
            && BulkRenameOverlay.IsAncestorOf(apply)
            && System.Windows.Automation.AutomationProperties.GetAutomationId(apply) == "BulkRenameApplyButton")
        {
            _ = RegionFocusGuard.LandBeforeLeaving(apply);
        }
    }

    /// <summary>Plan 47 CB-17b (#1866, CD11): a property row's write goes in flight. When the
    /// keys are on that row's Save (its own press, or Keep Mine after a conflict), they go,
    /// through the rows' landing, to the property's field. Save no longer goes off for its write
    /// (CB-46, #2040 (a)), and the keys still move at the press, the lead's ruling. Enter in the
    /// field, the boolean switch (a CheckBox that runs the same command and keeps the keys), and
    /// a delete, move nothing.</summary>
    private void Workspace_PropertyRowWriteStarting(PropertyRowViewModel row)
    {
        if (Keyboard.FocusedElement is System.Windows.Controls.Button { DataContext: var context, Command: var command } save
            && ReferenceEquals(context, row)
            && ReferenceEquals(command, row.CommitCommand))
        {
            _ = RegionFocusGuard.LandBeforeLeaving(save);
        }
    }

    /// <summary>Plan 47 CB-35b (#2070): a run's publication (a preview, the apply, a failure, an
    /// apply that never ran) ends here, laid out.</summary>
    private void BulkRenameSheet_RunPublished()
    {
        if (_observedBulkRenameSheet is { } sheet)
        {
            BindBulkRenameGrid(sheet);
            PublishedList.Settle(BulkRenamePreviewGrid);
        }
    }

    private void BindBulkRenameGrid(BulkRenameViewModel sheet)
    {
        BindBulkRenamePreview(
            BulkRenamePreviewGrid,
            sheet.Rows.Cast<object>().ToArray(),
            sheet.FooterText);
    }

    /// <summary>The preview grid's one bind — static, so a fact drives the
    /// production call. W7-7 PR 3 (#1246, R-4): a row is named by the
    /// note it renames; unnamed it read the PreviewRow record's dump.</summary>
    internal static void BindBulkRenamePreview(
        AccessibleDataGrid grid, IReadOnlyList<object> rows, string footerText) =>
        grid.Bind(
            BulkRenameColumns,
            rows,
            summary: footerText.Length > 0
                ? footerText
                : PropertyPhrase.BulkRenameEmptyState,
            accessibilityLabel: "Rename preview",
            rowAutomationName: row => ((BulkRenameViewModel.PreviewRow)row).Path,
            rowKey: static row => ((BulkRenameViewModel.PreviewRow)row).Path);

    private void AddPropertyAdd_Click(object sender, RoutedEventArgs e) =>
        _ = _observedWorkspace?.AddPropertySheet?.Add();

    private void AddPropertyOverlay_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // CB-19: an open list keeps its keys (Escape closes only the list,
        // Enter chooses the highlighted row and adds nothing).
        if (OpenComboListOwnsKey(e))
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            _observedWorkspace?.CloseAddPropertySheetCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter
            && AddPropertyAdds(e.OriginalSource)
            && _observedWorkspace?.AddPropertyMustWait == true
            && (HeldKey.IsRepeating(e) || HeldKey.CameAtAHoldsPace(e)))
        {
            // Plan 47 CB-46 (#2040 (a), PR 46-64): while a write of the note is on its way an add
            // can only say the wait, as a property's commit does, so a held Enter says it once
            // (PropertyRowGrid has the same). The hold of the Enter that added says nothing.
            e.Handled = true;
        }
        else if (e.Key == Key.Enter
            && e.OriginalSource is not System.Windows.Controls.Button)
        {
            _ = _observedWorkspace?.AddPropertySheet?.Add();
            e.Handled = true;
        }
    }

    /// <summary>Whether an Enter on <paramref name="source"/> in the sheet adds: on Add, or
    /// anywhere but a button.</summary>
    private static bool AddPropertyAdds(object source) =>
        source is not System.Windows.Controls.Button button
        || System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "AddPropertyConfirm";

    private void BulkRenamePreview_Click(object sender, RoutedEventArgs e) =>
        _observedWorkspace?.BulkRenameSheet?.Preview();

    private void BulkRenameApply_Click(object sender, RoutedEventArgs e) =>
        _ = _observedWorkspace?.BulkRenameSheet?.Apply();

    private void BulkRenameOverlay_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // CB-19: an open list keeps its keys (Escape closes only the list,
        // Enter chooses the highlighted row and runs no preview). The handler
        // stays on the tunnelling route: WPF's DataGrid takes Enter whenever a
        // cell is current, so a bubbling handler would never see Enter from
        // the preview grid.
        if (OpenComboListOwnsKey(e))
        {
            return;
        }

        // Plan 47 CB-17b (red team F2): one physical press, one step, as the template
        // picker's and Move To's held-Enter fences have it. Preview stays on while a run
        // goes, and each press made meanwhile says so; a held Enter's repeats are no
        // presses, and would say it on every repeat. The fence is the sheet's buttons' and
        // fields' (the merge judge's nit 2): in the preview grid a repeat runs no preview
        // and goes on to the grid, whose Enter walks its rows. A repeat is the keyboard's
        // (HeldKey, Codex round 2): WPF's own guess ends when another key is let go, Shift
        // during a held Shift+Enter, while Enter is still held.
        if (e.Key == Key.Enter && HeldKey.IsRepeating(e))
        {
            if (!(e.OriginalSource is System.Windows.Media.Visual source
                && (ReferenceEquals(source, BulkRenamePreviewGrid) || BulkRenamePreviewGrid.IsAncestorOf(source))))
            {
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.Escape)
        {
            // Cancels in-flight core work through the CancelToken
            // and closes (CloseBulkRenameSheet owns both).
            _observedWorkspace?.CloseBulkRenameSheetCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter
            && e.OriginalSource is not System.Windows.Controls.Button
            && _observedWorkspace?.BulkRenameSheet is { CanPreview: true } sheet)
        {
            // The default action is PREVIEW, never Apply (§2.5).
            sheet.Preview();
            e.Handled = true;
        }
    }
}
