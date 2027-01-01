// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// W4-6 (#738): the Queries leaf, the Base dock leaf, and the
/// dashboard editor overlay — button routes into the workspace's one
/// implementation per action (contract C12/C15). Deletes confirm
/// through an injectable seam so facts run headless.
/// </summary>
public partial class MainWindow
{
    private Func<string, bool>? _basesDeleteConfirmation;

    /// <summary>Injectable confirmation (the W4-4 dialog-seam
    /// pattern): production shows a message box owned by the shell (#1275:
    /// an owned box disables the shell, which seals the palette); facts
    /// inject.</summary>
    internal Func<string, bool> BasesDeleteConfirmation
    {
        get => _basesDeleteConfirmation ??= ConfirmBasesDelete;
        set => _basesDeleteConfirmation = value;
    }

    /// <summary>
    /// #2233: the delete box's display boundary, the native message box and
    /// nothing else, as <see cref="ShowUnsavedClosePrompt"/> is the close
    /// prompt's. A fact replaces only this call, so it reads the owner,
    /// caption, buttons, image and default result the box is given, and
    /// <see cref="BasesDeleteConfirmation"/>'s answer mapping still runs.
    /// Production never sets it.
    /// </summary>
    internal Func<Window, string, string, MessageBoxButton, MessageBoxImage, MessageBoxResult, MessageBoxResult> ShowBasesDeletePrompt { get; set; } =
        MessageBox.Show;

    /// <summary>
    /// Plan 47 CB-46, 46-51b (#2190): shows Export as base's save dialog, whose
    /// own overwrite question stands. A fact replaces it, so a press never opens
    /// the system's dialog in a test. Production never sets it.
    /// </summary>
    internal Func<Microsoft.Win32.SaveFileDialog, bool?> ShowSavedQueryExportDialog { get; set; } =
        dialog => dialog.ShowDialog();

    private string? _pendingRenameSavedQueryId;

    private WorkspaceViewModel? BasesWorkspace =>
        (DataContext as VaultLifecycleViewModel)?.Workspace;

    // --- Overlay focus lifecycle (the W4-5 citation-sheet pattern:
    // capture at open, initial focus when ready, Escape closes,
    // restore on close — red team round 1: both Bases overlays
    // appeared without moving focus and closed into limbo). ---

    private IInputElement? _focusBeforeBuilder;
    private IInputElement? _focusBeforeDashboardEditor;

    private void WireWorkspaceBases(WorkspaceViewModel workspace)
    {
        workspace.PropertyChanged += Workspace_BasesSheetChanged;
        workspace.BaseQueriesRepublishing += Queries_Republishing;
        workspace.BaseQueriesRepublished += Queries_Republished;
        // #1275: the scope question is owned by the shell, like every
        // other prompt it raises.
        workspace.BasesExportScopePrompt = verb => WorkspaceViewModel.AskBasesExportScope(this, verb);
        // WB-12 (#1508): the export's overwrite question, asked by the app
        // after it observed the destination (the dialog's own prompt is off).
        workspace.ConfirmBasesExportOverwrite = path =>
            ConfirmDestructive($"Replace {System.IO.Path.GetFileName(path)}? It already exists.");
    }

    /// <summary>#2233: No is the default, as in the shell's other destructive
    /// boxes, so an Enter that reaches the box keeps the query or the
    /// dashboard.</summary>
    private bool ConfirmBasesDelete(string message) => ShowBasesDeletePrompt(
        this,
        message,
        "Slate",
        MessageBoxButton.YesNo,
        MessageBoxImage.Warning,
        MessageBoxResult.No) == MessageBoxResult.Yes;

    private void UnwireWorkspaceBases(WorkspaceViewModel workspace)
    {
        workspace.PropertyChanged -= Workspace_BasesSheetChanged;
        workspace.BaseQueriesRepublishing -= Queries_Republishing;
        workspace.BaseQueriesRepublished -= Queries_Republished;
    }

    /// <summary>The Queries leaf's selections, by identity, as the registry
    /// rebuild found them.</summary>
    private (string? SavedQuery, string? BaseFile, string? Dashboard) _queriesSelection;

    public static readonly DependencyProperty IsQueriesRepublishingProperty = DependencyProperty.Register(
        nameof(IsQueriesRepublishing), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    /// <summary>Plan 47 CB-17b (#1866, CD11): up while the registry rebuilds the Queries
    /// leaf's three lists, whose Clear drops every selection. Each list's action group goes
    /// off only when its list has no selection and this is down (MainWindow.xaml), so no group
    /// goes off for the rebuild's moment, and one whose selection is gone for good goes off
    /// only after <see cref="Queries_Republished"/> has moved the keys off it.</summary>
    public bool IsQueriesRepublishing
    {
        get => (bool)GetValue(IsQueriesRepublishingProperty);
        private set => SetValue(IsQueriesRepublishingProperty, value);
    }

    private void Queries_Republishing()
    {
        _queriesSelection = (
            (QueriesSavedList.SelectedItem as SavedQuerySummary)?.Id,
            (QueriesBaseFilesList.SelectedItem as BaseFileSummary)?.Path,
            (QueriesDashboardsList.SelectedItem as DashboardSummary)?.Id);
        IsQueriesRepublishing = true;
    }

    /// <summary>
    /// W7-7 PR 4 (#1247, R-5; codex PR 4 round 6 high 3 and the completeness
    /// sweep's G5): the registry refresh rebuilds the three lists (Clear +
    /// Add), which drops every selection, and every action button follows
    /// its list's selection: Pin from its own button disabled the button
    /// under the keys, and WPF's re-evaluation stranded them at the window;
    /// a rename's refresh removed the row the keys were on. Each list's
    /// selection is re-seated by identity here, in the rebuild's own
    /// dispatcher operation, so the buttons are enabled again before that
    /// re-evaluation runs and the list keeper lands a removed row's keys on
    /// the fresh row of the same query. A button whose selection is gone
    /// for good (Delete) hands the keys to its list's row, else to the
    /// leaf's own landing. Plan 47 CB-17b (#1866, CD11): it does so while
    /// <see cref="IsQueriesRepublishing"/> still holds its group on, and the
    /// flag falls only then, so no group goes off with the keys on it.
    /// </summary>
    private void Queries_Republished()
    {
        try
        {
            (string? query, string? file, string? dashboard) = _queriesSelection;
            bool lost = !Reselect(QueriesSavedList, query, (SavedQuerySummary summary) => summary.Id)
                | !Reselect(QueriesBaseFilesList, file, (BaseFileSummary summary) => summary.Path)
                | !Reselect(QueriesDashboardsList, dashboard, (DashboardSummary summary) => summary.Id);
            // #1955 (comment 7753102934): a list left with no selection has lost its open menu's
            // row, and the menu shuts rather than offer items that act on nothing, as the row's
            // buttons go off. Its Closed lands the keys (QueriesListMenu_Closed).
            foreach (ListBox list in new[] { QueriesSavedList, QueriesBaseFilesList, QueriesDashboardsList })
            {
                if (list.SelectedItem is null && list.ContextMenu is { IsOpen: true } menu)
                {
                    menu.IsOpen = false;
                }
            }
            if (!lost
                || Keyboard.FocusedElement is not UIElement holder
                || LeafBodyOf(QueriesSavedList) is not { } body
                || !IsWithin(holder, body))
            {
                return;
            }

            // The keys are on a control about to go off: one already off (a host whose
            // group does not read the flag), or a button of a group whose list's selection
            // is gone, which goes off as the flag falls.
            ListBox? above = ListAbove(holder);
            bool goingOff = !holder.IsEnabled
                || (holder is Button && LogicalTreeHelper.GetParent(holder) is WrapPanel && above is { SelectedItem: null });
            if (!goingOff)
            {
                return;
            }

            ListBox home = above ?? QueriesSavedList;
            if (!(home.HasItems && SelectorFocus.FocusFirstOrSelectedItem(home)) && !LandInLeaf(body))
            {
                // Not even the rail's row took them — the pane's last stable
                // stop: WPF's own re-evaluation keeps them in the window.
            }
        }
        finally
        {
            IsQueriesRepublishing = false;
        }
    }

    /// <summary>The list an action row acts on: in the leaf's column each
    /// row of buttons sits just after its list.</summary>
    private static ListBox? ListAbove(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = LogicalTreeHelper.GetParent(current))
        {
            if (LogicalTreeHelper.GetParent(current) is Panel column && current is UIElement child)
            {
                for (int index = column.Children.IndexOf(child) - 1; index >= 0; index--)
                {
                    if (column.Children[index] is ListBox list)
                    {
                        return list;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Selects the item with <paramref name="id"/>; true when there
    /// was none to re-seat or it was re-seated.</summary>
    private static bool Reselect<T>(ListBox list, string? id, Func<T, string> identity)
        where T : class
    {
        if (id is null)
        {
            return true;
        }

        T? fresh = list.Items.OfType<T>().FirstOrDefault(item => string.Equals(identity(item), id, StringComparison.Ordinal));
        list.SelectedItem = fresh;
        return fresh is not null;
    }

    private void Workspace_BasesSheetChanged(
        object? sender, System.ComponentModel.PropertyChangedEventArgs eventArgs)
    {
        if (sender is not WorkspaceViewModel workspace)
        {
            return;
        }
        switch (eventArgs.PropertyName)
        {
            case nameof(WorkspaceViewModel.BaseQueryBuilderSheet):
                if (workspace.BaseQueryBuilderSheet is { } builder)
                {
                    // Through the shared helper: this sheet presents
                    // from the edit-JSON continuation, so a picker may
                    // still be open and focused here (red team after
                    // round 11) — its pre-open token is the lineage.
                    _focusBeforeBuilder = CapturePreSheetFocus();
                    FocusWhenReady(
                        ModalSurface.BaseQueryBuilder,
                        BaseQueryBuilderOverlay,
                        BuilderCombinatorBox,
                        () => ReferenceEquals(_viewModel.Workspace?.BaseQueryBuilderSheet, builder));
                }
                else
                {
                    RestoreBasesOverlayFocus(_focusBeforeBuilder, BaseQueryBuilderOverlay);
                    _focusBeforeBuilder = null;
                }
                break;
            case nameof(WorkspaceViewModel.DashboardEditorSheet):
                if (workspace.DashboardEditorSheet is { } editor)
                {
                    _focusBeforeDashboardEditor = CapturePreSheetFocus();
                    FocusWhenReady(
                        ModalSurface.DashboardEditor,
                        DashboardEditorOverlay,
                        DashboardEditorNameBox,
                        () => ReferenceEquals(_viewModel.Workspace?.DashboardEditorSheet, editor));
                }
                else
                {
                    RestoreBasesOverlayFocus(_focusBeforeDashboardEditor, DashboardEditorOverlay);
                    _focusBeforeDashboardEditor = null;
                }
                break;
            default:
                break;
        }
    }

    /// <summary>The Bases-overlay restore: the captured element is
    /// often a DataGridCell that the save-triggered republish
    /// DESTROYED, and the citations helper's miss-fallback focuses
    /// the citations list — the wrong panel entirely for Bases (red
    /// team round 2). Miss here falls back to the active tab's pane.</summary>
    private void RestoreBasesOverlayFocus(IInputElement? token, UIElement closingRoot)
    {
        // Plan 47 CB-46 (#2092): the Files sidebar's newest intent at the close, as
        // Move To's return reads it (CB-39).
        FilesSidebarViewModel? sidebar = _observedFileSidebar;
        long closeIntent = sidebar?.NewestIntent ?? 0;
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                // Codex round 3 (#742): search topmost takes priority —
                // see TryFocusSearchIfTopmost.
                if (TryFocusSearchIfTopmost())
                {
                    return;
                }

                // Plan 47 CB-17b PR 2: never beneath the topmost surface still open
                // (a sheet presented over another and closed).
                if (RestoreGivesWayToTheTopmost(token))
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

                // R-5 (#1247; codex round 4): a list, tree or grid token
                // restores onto its row or cell, never the bare container —
                // and a DEAD token (a Queries row the save's refresh rebuilt,
                // codex PR 4b r1 F3) onto the rows it was in, else the
                // scopes it was in (LandToken), before the editor.
                if (LandToken(token))
                {
                    return;
                }
                BasesWorkspace?.RequestActiveEditorFocus();
            },
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private void BaseQueryBuilderOverlay_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // CB-19: an open list keeps its keys (Escape closes only the list).
        if (OpenComboListOwnsKey(e))
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            BasesWorkspace?.CloseQueryBuilder();
            e.Handled = true;
        }
    }

    private void DashboardEditorOverlay_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // CB-19: an open list keeps its keys (Escape closes only the list).
        if (OpenComboListOwnsKey(e))
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            BasesWorkspace?.CloseDashboardEditor();
            e.Handled = true;
        }
    }

    private SavedQuerySummary? SelectedSavedQuery =>
        QueriesSavedList.SelectedItem as SavedQuerySummary;

    private BaseFileSummary? SelectedBaseFile =>
        QueriesBaseFilesList.SelectedItem as BaseFileSummary;

    private DashboardSummary? SelectedDashboard =>
        QueriesDashboardsList.SelectedItem as DashboardSummary;

    private void QueriesRefresh_Click(object sender, RoutedEventArgs e) =>
        BasesWorkspace?.RefreshBaseQueries();

    private void QueriesNewDashboard_Click(object sender, RoutedEventArgs e) =>
        BasesWorkspace?.OpenDashboardEditor(dashboardId: null);

    private void QueriesRun_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSavedQuery is { } summary)
        {
            BasesWorkspace?.RunSavedQuery(summary.Id);
        }
    }

    // W7-7 PR 4 (#1247; codex PR 4's final check): a double-click acts only
    // on a row it HIT — a double-click on a list's empty area ran whatever
    // query was selected. A pressed row is the selection by then (a list
    // selects on the press).
    private void QueriesSavedList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectorFocus.ClickedItem(QueriesSavedList, e.OriginalSource) is not null)
        {
            QueriesRun_Click(sender, e);
        }
    }

    // #1955 (comment 7753102934): Enter on a row of the three Queries lists opens it, as its
    // double-click does. A keyboard action acts on the row that holds the keys, and on the
    // selection only when the keys are on no row (FocusedRowCensus). Enter held down opens
    // nothing: one press, one open (OpenQueriesRowOnEnter). The open moves the keys to the new
    // tab, and the repeats that follow are that tab's (#2222).
    private void QueriesSavedList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenQueriesRowOnEnter(
                QueriesSavedList,
                e,
                (SavedQuerySummary summary) => summary.Id,
                summary => BasesWorkspace?.RunSavedQuery(summary.Id));
        }
    }

    /// <summary>Plan 47 CB-46 (#2222): the rule of the shell's other rows, for the three lists.
    /// An Enter held down is one press, so its repeats open nothing. An Enter in doubt opens a
    /// moment later, once it proves to be a press (HeldKey), and then only the row it was pressed
    /// on, while the leaf still shows that row. With no row under the keys a repeat still stops
    /// here, and a press goes on.</summary>
    private static void OpenQueriesRowOnEnter<T>(ListBox list, KeyEventArgs e, Func<T, string> identity, Action<T> open)
        where T : class
    {
        if (SelectorFocus.FocusedOrSelectedItem(list) is not T row)
        {
            if (HeldKey.IsRepeating(e))
            {
                e.Handled = true;
            }

            return;
        }

        string pressed = identity(row);
        HeldKey.Press(e, list, () =>
        {
            T? still = list.Items.OfType<T>()
                .FirstOrDefault(shown => string.Equals(identity(shown), pressed, StringComparison.Ordinal));
            if (list.IsVisible && still is not null)
            {
                open(still);
            }
        });
    }

    // #1955 (comment 7753102934): each list's menu holds the buttons under it, which act on the
    // selection. The request selects the row it is for, as on the Backlinks list: a right-click's
    // row, or the row that holds the keys for Shift+F10 and the Applications key. With no such row
    // no menu opens (PanelRowTargeting).
    private void QueriesSavedList_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
        PanelList_ContextMenuOpening(QueriesSavedList, e);

    private void QueriesBaseFilesList_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
        PanelList_ContextMenuOpening(QueriesBaseFilesList, e);

    private void QueriesDashboardsList_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
        PanelList_ContextMenuOpening(QueriesDashboardsList, e);

    /// <summary>#1955 (comment 7753102934): once a list's menu has shut, WPF has given the keys
    /// back to the element they were on when it opened. A republish under the open menu rebuilds
    /// the list, as another row's rename or delete does, so that element can be a row no longer
    /// in the window, and the keys are stranded: on nothing, on the window, or on an element that
    /// is hidden or out of every window, the menu's own items included. Only then does the close
    /// land them: on the row of the menu's item, which the republish re-seated as the selection,
    /// else on the list's first row, else in the leaf. Keys live anywhere else are where the
    /// reader has gone since, and a sheet or a modal loop over the shell holds them, so the close
    /// takes nothing. A window that is not active lands nothing either: the reader has gone to
    /// another program, a landing would call SetFocus, which can bring the window back to the
    /// front, and the window's return lands the keys (RestoreFocusAfterActivation).</summary>
    private void QueriesListMenu_Closed(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu { PlacementTarget: ListBox list }
            && IsActive
            && OpenModalSurface is null
            && !_modalLoops.IsModalLoopActive
            && (Keyboard.FocusedElement is null or Window or UIElement { IsVisible: false }
                || (Keyboard.FocusedElement is UIElement keys && PresentationSource.FromVisual(keys) is null))
            && !(list.HasItems && SelectorFocus.FocusFirstOrSelectedItem(list))
            && !LandInLeaf(LeafBodyOf(list)))
        {
            // Not even the leaf took them: WPF's own re-evaluation keeps them in the window.
        }
    }

    private void QueriesPin_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSavedQuery is { } summary)
        {
            BasesWorkspace?.ToggleSavedQueryPin(summary.Id);
        }
    }

    private void QueriesRename_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSavedQuery is not { } summary)
        {
            return;
        }
        _pendingRenameSavedQueryId = summary.Id;
        QueriesRenameRow.Visibility = Visibility.Visible;
        QueriesRenameBox.Text = summary.Name;
        _ = QueriesRenameBox.Focus();
        QueriesRenameBox.SelectAll();
    }

    // #2233: Enter in the box renames once per press. Rename…'s press puts the keys here, and a
    // held Enter's repeats came to the box: the first renamed the query to the name it already
    // had and closed the box before the reader had it. A repeat now renames nothing, and an Enter
    // in doubt renames a moment later, once it proves to be a press (HeldKey), and only while the
    // box still renames the query and the name it was pressed on. The row holds the press: it is
    // never rebuilt, and a republish of the Queries lists leaves the keys in its box
    // (Queries_Republished moves them only off a control that goes off), so a republish keeps
    // the press, and the keys leaving the box drop it. With no rename open the box's Enter
    // still does nothing.
    private void QueriesRenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            QueriesRenameRow.Visibility = Visibility.Collapsed;
            _pendingRenameSavedQueryId = null;
            // Focus returns to the list the rename came from — the
            // collapsed row must not strand focus (red team round 1) — on
            // the renamed query's row, never the bare list (R-5, #1247).
            LandOnSavedQueries();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter || _pendingRenameSavedQueryId is not { } id)
        {
            return;
        }

        string draft = QueriesRenameBox.Text;
        HeldKey.Press(e, QueriesRenameRow, () =>
        {
            if (string.Equals(_pendingRenameSavedQueryId, id, StringComparison.Ordinal)
                && string.Equals(QueriesRenameBox.Text, draft, StringComparison.Ordinal))
            {
                CommitTheRename(id, draft);
            }
        });
    }

    /// <summary>The rename made, its row closed, and the keys on the query's row. A rename a
    /// change refused leaves the row as it is.</summary>
    private void CommitTheRename(string id, string name)
    {
        // Plan 47 CB-46, 46-51b (#2190): during a change the workspace says the wait line and
        // renames nothing. The row stays open with the name typed, its selection and the keys,
        // so the same Enter renames once the change ends; closed, it lost the name, and Rename…
        // filled in the old one again.
        bool saidWait = BasesWorkspace?.RenameSavedQuery(id, name) == true;
        if (saidWait)
        {
            return;
        }
        QueriesRenameRow.Visibility = Visibility.Collapsed;
        _pendingRenameSavedQueryId = null;
        LandOnSavedQueries();
    }

    /// <summary>The saved query's row; a row that cannot be landed yet
    /// leaves the keys to the pane's stable stop, the rail's row (R-5,
    /// #1247).</summary>
    private void LandOnSavedQueries()
    {
        if (!SelectorFocus.FocusFirstOrSelectedItem(QueriesSavedList))
        {
            _ = LandOnRail();
        }
    }

    private void QueriesExport_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSavedQuery is not { } summary || BasesWorkspace is not { } workspace)
        {
            return;
        }
        // Plan 47 CB-46, 46-51b (#2190): during a change the wait is said before
        // the dialog asks for a file, not after the reader chose one. The export
        // says it again if a change starts while the dialog is open.
        if (workspace.SaidWaitForAStructuralChange())
        {
            return;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = summary.Name + ".base",
            DefaultExt = "base",
        };
        if (ShowSavedQueryExportDialog(dialog) != true)
        {
            return;
        }
        // The FFI expects a VAULT-RELATIVE path; the prefix test needs
        // the trailing separator or a SIBLING directory sharing the
        // prefix (C:\vaults\work vs C:\vaults\work2) mangles into an
        // in-vault path (red team round 2). Out-of-vault falls through
        // absolute and refuses with BasesPathOutsideVault.
        string vaultRoot = (DataContext as VaultLifecycleViewModel)?.VaultPath ?? string.Empty;
        string rootPrefix = vaultRoot.TrimEnd('\\', '/') + "\\";
        string chosen = dialog.FileName;
        string relative =
            chosen.Replace('/', '\\').StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
                ? chosen[rootPrefix.Length..].Replace('\\', '/')
                : chosen;
        workspace.ExportSavedQueryAsBase(summary.Id, relative);
    }

    private void QueriesDockQuery_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSavedQuery is { } summary)
        {
            BasesWorkspace?.DockSavedQueryToSidebar(summary.Id, summary.Name);
        }
    }

    private void QueriesDelete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSavedQuery is not { } summary)
        {
            return;
        }
        if (BasesDeleteConfirmation($"Delete saved query “{summary.Name}”?"))
        {
            BasesWorkspace?.DeleteSavedQuery(summary.Id);
        }
    }

    private void QueriesOpenBaseFile_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedBaseFile is { } file)
        {
            BasesWorkspace?.OpenPath(file.Path);
        }
    }

    private void QueriesBaseFilesList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectorFocus.ClickedItem(QueriesBaseFilesList, e.OriginalSource) is not null)
        {
            QueriesOpenBaseFile_Click(sender, e);
        }
    }

    // Ctrl+Enter opens the file in a new tab, as on a Backlinks row (PanelModifierTarget). The
    // modifiers are read at the press, so an Enter in doubt opens as it was pressed.
    private void QueriesBaseFilesList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            WorkspaceOpenTarget target = PanelModifierTarget();
            OpenQueriesRowOnEnter(
                QueriesBaseFilesList,
                e,
                (BaseFileSummary file) => file.Path,
                file => BasesWorkspace?.OpenPath(file.Path, target));
        }
    }

    private void QueriesDockBaseFile_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedBaseFile is { } file)
        {
            BasesWorkspace?.DockBaseFileToSidebar(file.Path, file.Name);
        }
    }

    private void QueriesOpenDashboard_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDashboard is { } dashboard)
        {
            BasesWorkspace?.OpenDashboard(dashboard.Id, dashboard.Name);
        }
    }

    private void QueriesDashboardsList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectorFocus.ClickedItem(QueriesDashboardsList, e.OriginalSource) is not null)
        {
            QueriesOpenDashboard_Click(sender, e);
        }
    }

    private void QueriesDashboardsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenQueriesRowOnEnter(
                QueriesDashboardsList,
                e,
                (DashboardSummary dashboard) => dashboard.Id,
                dashboard => BasesWorkspace?.OpenDashboard(dashboard.Id, dashboard.Name));
        }
    }

    private void QueriesEditDashboard_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDashboard is { } dashboard)
        {
            BasesWorkspace?.OpenDashboardEditor(dashboard.Id);
        }
    }

    private void QueriesDockDashboard_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDashboard is { } dashboard)
        {
            BasesWorkspace?.DockDashboardToSidebar(dashboard.Id, dashboard.Name);
        }
    }

    private void QueriesDeleteDashboard_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDashboard is not { } dashboard)
        {
            return;
        }
        if (BasesDeleteConfirmation($"Delete dashboard “{dashboard.Name}”?"))
        {
            BasesWorkspace?.DeleteDashboard(dashboard.Id);
        }
    }

    // --- Query builder overlay ---

    private System.Windows.Threading.DispatcherTimer? _builderPreviewDebounce;

    private void QueriesEditInBuilder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSavedQuery is { } summary)
        {
            BasesWorkspace?.EditSavedQueryInBuilder(summary.Id);
        }
    }

    private void BuilderExpression_TextChanged(object sender, TextChangedEventArgs e)
    {
        // The mac preview cadence: 300 ms after the last keystroke.
        _builderPreviewDebounce ??= new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(300),
        };
        _builderPreviewDebounce.Stop();
        _builderPreviewDebounce.Tick -= BuilderPreviewTick;
        _builderPreviewDebounce.Tick += BuilderPreviewTick;
        _builderPreviewDebounce.Start();
    }

    private void BuilderPreviewTick(object? sender, EventArgs e)
    {
        _builderPreviewDebounce?.Stop();
        if (BasesWorkspace?.BaseQueryBuilderSheet is { } builder)
        {
            builder.PreviewPublished -= BuilderPreviewPublished;
            builder.PreviewPublished += BuilderPreviewPublished;
            builder.RunPreview();
        }
    }

    private void BuilderPreviewPublished(object? sender, EventArgs e)
    {
        if (BasesWorkspace?.BaseQueryBuilderSheet is not { } builder)
        {
            return;
        }
        BuilderPreviewLine.Text = builder.PreviewState switch
        {
            Bases.BuilderPreviewState.Idle => "Preview not loaded.",
            Bases.BuilderPreviewState.Loading => "Preview loading.",
            Bases.BuilderPreviewState.Failed =>
                $"Preview failed: {builder.PreviewMessage}",
            _ => builder.PreviewResult?.AudioSummary ?? string.Empty,
        };
    }

    // #2027: Add condition puts the keys on the new condition's expression field, where the
    // reader types it, in the press's own turn. Add group keeps the keys on its button.
    private void BuilderAddCondition_Click(object sender, RoutedEventArgs e)
    {
        if (BasesWorkspace?.BaseQueryBuilderSheet?.AddCondition() is { } row)
        {
            LandOnTheNewCondition(row);
        }
    }

    /// <summary>#2027: the keys on <paramref name="row"/>'s expression field, once the
    /// conditions have laid out its container. Nothing moves when the row shows no enabled
    /// field.</summary>
    private void LandOnTheNewCondition(Bases.BuilderConditionRow row)
    {
        if (FindWithAutomationId<ItemsControl>(BaseQueryBuilderOverlay, "BuilderConditions") is not { } conditions)
        {
            return;
        }

        conditions.UpdateLayout();
        if (conditions.ItemContainerGenerator.ContainerFromItem(row) is DependencyObject container
            && FindVisualDescendants<TextBox>(container).FirstOrDefault() is { IsEnabled: true } field)
        {
            _ = field.Focus();
        }
    }

    private void BuilderAddGroup_Click(object sender, RoutedEventArgs e) =>
        BasesWorkspace?.BaseQueryBuilderSheet?.AddGroup();

    private void BuilderRemoveCondition_Click(object sender, RoutedEventArgs e)
    {
        if (BasesWorkspace?.BaseQueryBuilderSheet is { } builder
            && (sender as FrameworkElement)?.DataContext
                is Bases.BuilderConditionRow row)
        {
            builder.RemoveCondition(row);
        }
    }

    private void BuilderSaveToView_Click(object sender, RoutedEventArgs e)
    {
        BasesWorkspace?.BuilderSaveToView();

        // Plan 47 CB-46, 46-51b (#2190): Save to View refused during a change
        // shows the wait line where Save As Base shows it, a focusable block
        // that is not said, so every refused press puts the keys on it. Its
        // other refusals are said, and the keys stay on the button.
        if (BasesWorkspace is { } workspace
            && workspace.StructuralChangeBusyReason?.Invoke() is { } busy
            && workspace.BaseQueryBuilderSheet?.SaveError == busy)
        {
            LandOnTheBuilderSaveError();
        }
    }

    private void BuilderUpdateSavedQuery_Click(object sender, RoutedEventArgs e) =>
        BasesWorkspace?.BuilderUpdateSavedQuery();

    private void BuilderSaveAsSavedQuery_Click(object sender, RoutedEventArgs e)
    {
        if (BasesWorkspace?.BaseQueryBuilderSheet is { } builder
            && builder.SaveAsSavedQuery(BuilderSaveNameBox.Text, description: null))
        {
            BasesWorkspace?.RefreshBaseQueries();
        }
    }

    private void BuilderSaveAsBase_Click(object sender, RoutedEventArgs e)
    {
        if (BasesWorkspace?.BaseQueryBuilderSheet is not { } builder)
        {
            return;
        }
        if (builder.SaveAsBase(BuilderSavePathBox.Text))
        {
            BasesWorkspace?.RefreshBaseQueries();
            return;
        }

        // Plan 47 CB-46, 46-51b (#2190): a refusal here is a focusable block,
        // not a spoken line, so every refused press puts the keys on it: the
        // busy sentence during a change, an empty path, a path without .base.
        // The same refusal twice keeps its text, so the landing does not wait
        // for the text to change.
        LandOnTheBuilderSaveError();
    }

    /// <summary>Plan 47 CB-46, 46-51b (#2190): the keys on the builder's
    /// refusal in the press's own turn, once it shows. Nothing moves when no
    /// refusal shows.</summary>
    private void LandOnTheBuilderSaveError()
    {
        if (FindWithAutomationId<TextBlock>(BaseQueryBuilderOverlay, "BuilderSaveError") is not { } error)
        {
            return;
        }

        error.UpdateLayout();
        if (error.IsVisible)
        {
            _ = SelectorFocus.LandOnStop(error);
        }
    }

    private void BuilderDone_Click(object sender, RoutedEventArgs e) =>
        BasesWorkspace?.CloseQueryBuilder();

    // --- Dashboard editor overlay ---

    private void DashboardEditorSave_Click(object sender, RoutedEventArgs e) =>
        BasesWorkspace?.SaveDashboardEditor();

    private void DashboardEditorCancel_Click(object sender, RoutedEventArgs e) =>
        BasesWorkspace?.CloseDashboardEditor();

    private void DashboardEditorAddSection_Click(object sender, RoutedEventArgs e)
    {
        if (BasesWorkspace?.DashboardEditorSheet is not { } editor
            || DashboardEditorQueryPicker.SelectedItem is not SavedQuerySummary summary)
        {
            return;
        }
        editor.Sections.Add(new Bases.DashboardEditorSection(summary.Id, summary.Name));
    }

    private void DashboardEditorRemoveSection_Click(object sender, RoutedEventArgs e)
    {
        if (BasesWorkspace?.DashboardEditorSheet is { } editor
            && (sender as FrameworkElement)?.DataContext
                is Bases.DashboardEditorSection section)
        {
            _ = editor.Sections.Remove(section);
        }
    }

    private void DashboardEditorMoveSection(int delta, object sender)
    {
        if (BasesWorkspace?.DashboardEditorSheet is not { } editor
            || (sender as FrameworkElement)?.DataContext
                is not Bases.DashboardEditorSection section)
        {
            return;
        }
        int index = editor.Sections.IndexOf(section);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= editor.Sections.Count)
        {
            return;
        }
        editor.Sections.Move(index, target);
    }

    private void DashboardEditorMoveUp_Click(object sender, RoutedEventArgs e) =>
        DashboardEditorMoveSection(-1, sender);

    private void DashboardEditorMoveDown_Click(object sender, RoutedEventArgs e) =>
        DashboardEditorMoveSection(+1, sender);
}
