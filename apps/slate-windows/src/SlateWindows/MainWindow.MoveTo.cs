// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SlateWindows.FileManagement;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// W5-4 (#744) F4 shell wiring for the Move-To picker: the modal
/// admission, focus on present, the sheet keyboard routes, and the
/// end-of-flow focus restore — the template sheets' split, mirrored.
/// The sidebar view model owns the flow; this part owns only what
/// needs a live visual tree.
/// </summary>
public partial class MainWindow
{
    private IInputElement? _focusBeforeMoveTo;
    private MoveToPickerViewModel? _observedMoveToPicker;

    /// <summary>Spoken when the verb asks for the picker beneath an
    /// unrelated sheet — the template dialog-busy copy's shape.</summary>
    internal const string MoveToDialogBusyReason =
        "Finish or cancel the current dialog before moving files.";

    /// <summary>
    /// Applies <see cref="ModalSurfaces.DecideMoveToOpen"/>, performing
    /// the dismissal it calls for — the template twin. Runs inside the
    /// sidebar's open (the admission seam), so chord, button, and
    /// palette row pass one gate.
    /// </summary>
    private bool TryClearTheWayForMoveTo()
    {
        switch (ModalSurfaces.DecideMoveToOpen(OpenModalSurface))
        {
            case PaletteOpenDecision.Open:
                return true;
            case PaletteOpenDecision.DismissQuickOpenThenOpen:
                _focusBeforeMoveTo ??= ConsumePreSwitcherFocus();
                _viewModel.QuickSwitcher!.Dismiss();
                return true;
            case PaletteOpenDecision.DismissSearchThenOpen:
                IInputElement? preSearch = ConsumePreSearchFocus();
                _viewModel.Search.Supersede();
                _focusBeforeMoveTo ??= preSearch;
                return true;
            case PaletteOpenDecision.DismissPaletteThenOpen:
                IInputElement? prePalette = ConsumePrePaletteFocus();
                _viewModel.Palette.Dismiss();
                _focusBeforeMoveTo ??= prePalette;
                return true;
            default:
                // W0.5-3 residue: dialog-busy guidance copy.
                _announcer.Post(new A11yEvent.HostComposed(
                    MoveToDialogBusyReason, A11yPriority.Medium));
                return false;
        }
    }

    private void FileSidebar_MoveToSheetChanged(
        object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName != nameof(FilesSidebarViewModel.MoveToSheet)
            || sender is not FilesSidebarViewModel sidebar)
        {
            return;
        }

        ObserveMoveToPicker(sidebar.MoveToSheet);
        if (sidebar.MoveToSheet is { } picker)
        {
            _focusBeforeMoveTo ??= CapturePreSheetFocus();
            LandInOpeningSurface(
                ModalSurface.MoveTo,
                MoveToOverlay,
                MoveToFilterTextBox,
                MoveToFilterTextBox.Focus,
                () => ReferenceEquals(_observedFileSidebar, sidebar) && ReferenceEquals(sidebar.MoveToSheet, picker));
        }
        else
        {
            RestoreFocusAfterMoveTo();
        }
    }

    /// <summary>#2053 (the lead's call (i)): a listing that lands while another sheet sits over
    /// Move To holds its line until Move To is the topmost surface again. The surfaces that rank
    /// above Move To in <see cref="ModalSurface"/>'s order are the canvas sheets, which the
    /// workspace holds, and Settings, which refuses to open over Move To as Move To refuses to
    /// open over it. So only a change from the workspace can be that sheet closing
    /// (ModalSurfaceTests.OnlyTheCanvasSheetsAndSettingsRankAboveMoveTo). The sidebar hears of
    /// it at Background, after the change's own
    /// notification and the landing it runs or queues there
    /// (<see cref="LandAnOpeningThatWaited"/>), so the line follows the keys into Move To. The
    /// sidebar says the line only if Move To is the topmost surface by then.</summary>
    private void MoveToMayBeOnTopAgain()
    {
        if (_observedFileSidebar is not { HoldsAMoveToLine: true } sidebar)
        {
            return;
        }

        _ = Dispatcher.InvokeAsync(
            () =>
            {
                if (ReferenceEquals(_observedFileSidebar, sidebar))
                {
                    sidebar.SayTheHeldMoveToLine();
                }
            },
            DispatcherPriority.Background);
    }

    private void Workspace_MoveToMayBeOnTopAgain(object? sender, PropertyChangedEventArgs eventArgs) =>
        MoveToMayBeOnTopAgain();

    /// <summary>Plan 47 CB-35 (#1837): the sheet's rows are laid out in the operation that
    /// publishes them (<see cref="PublishedList"/>), from the sheet that shows; one that goes
    /// is let go.</summary>
    private void ObserveMoveToPicker(MoveToPickerViewModel? picker)
    {
        if (ReferenceEquals(_observedMoveToPicker, picker))
        {
            return;
        }

        if (_observedMoveToPicker is not null)
        {
            _observedMoveToPicker.RowsPublished -= MoveToPicker_RowsPublished;
        }

        _observedMoveToPicker = picker;
        if (picker is not null)
        {
            picker.RowsPublished += MoveToPicker_RowsPublished;
            // Kept past the close, which lets the picker go before its cancel ends; the
            // handler lets it go itself.
            picker.CancelEnded -= MoveToPicker_CancelEnded;
            picker.CancelEnded += MoveToPicker_CancelEnded;
        }
    }

    private void MoveToPicker_RowsPublished(object? sender, RowsPublishedEventArgs e) =>
        PublishedList.Published(MoveToList, e, (sender as MoveToPickerViewModel)?.SelectedRow);

    /// <summary>Plan 47 CB-35 (#1837): the reader's cancel of Move To, Escape or Cancel, laid
    /// out at its end: the sheet's collapse, the scrims and the retired picker.</summary>
    private void MoveToPicker_CancelEnded(object? sender, EventArgs e)
    {
        if (sender is MoveToPickerViewModel picker)
        {
            picker.CancelEnded -= MoveToPicker_CancelEnded;
        }

        SettleAReadersCancel(MoveToList);
    }

    /// <summary>Plan 47 CB-35 (#1837): a reader's cancel of a sheet laid out as its last step.
    /// Not while a surface is still open: the close can land that surface in its own
    /// notification (<see cref="LandAnOpeningThatWaited"/>), and nothing settles after a
    /// landing. The focus restore that follows a cancel is queued for a later
    /// operation.</summary>
    private void SettleAReadersCancel(FrameworkElement anchor)
    {
        if (OpenModalSurface is null)
        {
            PublishedList.Settle(anchor);
        }
    }

    private void RestoreFocusAfterMoveTo()
    {
        IInputElement? focusBefore = _focusBeforeMoveTo;
        FilesSidebarViewModel? sidebar = _observedFileSidebar;
        // Plan 47 CB-39: the sidebar's newest intent at the close. A confirm
        // takes the move's own number before the sheet closes, so this holds
        // it, and the move's request leaves the return running.
        long closeIntent = sidebar?.NewestIntent ?? 0;
        _focusBeforeMoveTo = null;
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                if (!ReferenceEquals(_observedFileSidebar, sidebar)) { return; }
                // Invariant 4's backstop, then the supersession
                // stand-down — the template restore's shape.
                if (TryFocusSearchIfTopmost())
                {
                    return;
                }

                if (OpenModalSurface is not null)
                {
                    return;
                }

                // Plan 47 CB-39: a newer intent taken since the close that holds the
                // keys outside Move To (a Reveal that landed on its row, the reader's
                // own selection) is where the reader is now, and the return gives way
                // to it. One that moved no keys does not (CB-46, 46-49a): a Reveal
                // still waiting for its folder leaves them on the closed sheet.
                if (ANewerIntentHoldsTheKeys(sidebar, closeIntent, MoveToOverlay))
                {
                    return;
                }

                // Plan 47 CB-38b (Codex round 2): the saved element lands as every
                // surface's return lands it (LandToken), itself, else the scopes it
                // was in. A Files row a publication replaced comes back through the
                // Files tree's own landing; the loading body of an editor popover
                // whose card replaced it lands on the card. Files is the last resort.
                if (!LandToken(focusBefore))
                {
                    _ = LandOnFilesTree();
                }
            },
            DispatcherPriority.Input);
    }

    /// <summary>Plan 47 CB-46 (#2092; Codex round 1 on 46-49a): whether a surface's queued
    /// return gives way to a newer Files intent. Move To's return, the first to read the
    /// sidebar's intents (CB-39), asks it here, and so do the Settings, property sheet and
    /// Bases overlay returns. It does when the sidebar took an intent
    /// after the close (<paramref name="closeIntent"/> is its number at the close) and the
    /// keys are live outside the closing surface: on a shown element connected to this
    /// window's visual tree, not the window itself, and not inside
    /// <paramref name="closingRoot"/>. A Reveal that landed on its row is there, and so is
    /// the reader's own pick of a row. A newer intent whose gesture moved no keys leaves
    /// them on the closed surface, on the window or on nothing: a late Reveal's seat that
    /// selects its row silently, a Reveal still waiting for its folder's load, a template
    /// note's or a surface's create. The return then lands them as before.</summary>
    private bool ANewerIntentHoldsTheKeys(FilesSidebarViewModel? sidebar, long closeIntent, UIElement closingRoot) =>
        sidebar is not null
        && sidebar.NewestIntent != closeIntent
        && Keyboard.FocusedElement is UIElement { IsVisible: true } keys
        && !ReferenceEquals(keys, this)
        && PresentationSource.FromVisual(keys) is not null
        && IsAncestorOf(keys)
        && !closingRoot.IsAncestorOf(keys);

    private void MoveToOverlay_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        MoveToPickerViewModel? picker = _viewModel.FileSidebar?.MoveToSheet;
        if (picker is null)
        {
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Escape)
        {
            picker.CancelCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Down/Up from the filter box drive the list without leaving
        // the box (the quick-open pattern — filter-as-you-type stays
        // keyboard-first).
        if (Keyboard.Modifiers == ModifierKeys.None
            && e.Key is Key.Down or Key.Up
            && ReferenceEquals(Keyboard.FocusedElement, MoveToFilterTextBox)
            && picker.Rows.Count > 0)
        {
            int index = -1;
            for (int i = 0; i < picker.Rows.Count; i++)
            {
                if (ReferenceEquals(picker.Rows[i], picker.SelectedRow))
                {
                    index = i;
                    break;
                }
            }

            int next = e.Key == Key.Down
                ? System.Math.Min(index + 1, picker.Rows.Count - 1)
                : System.Math.Max(index - 1, 0);
            picker.SelectedRow = picker.Rows[next];
            // CB-35: the row the arrow selected, shown and laid out as the key ends.
            PublishedList.Show(MoveToList, picker.SelectedRow);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Enter)
        {
            // One physical press, one move (the template picker's
            // held-Enter fence). Held by the keyboard's own account
            // (plan 47 CB-46, PR 46-17b): WPF's IsRepeat calls a new
            // press after a missed key-up a repeat.
            if (HeldKey.IsRepeating(e))
            {
                e.Handled = true;
                return;
            }

            // A focused button — Cancel — keeps its own Enter.
            if (Keyboard.FocusedElement is Button)
            {
                return;
            }

            // The row that holds the keys, when one does (W7-7 PR 4, codex
            // round 7: a landing focuses a row without selecting it); from
            // the filter box, the row the arrows chose.
            if ((SelectorFocus.FocusedItem(MoveToList) ?? picker.SelectedRow) is MoveToRowViewModel row)
            {
                picker.ActivateCommand.Execute(row);
                e.Handled = true;
            }
        }
    }

    private void MoveToList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only a double-click on an actual row activates (the
        // clicked-row contract shared by every list surface).
        if (_viewModel.FileSidebar?.MoveToSheet is MoveToPickerViewModel picker
            && e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(MoveToList, source) is not null
            && MoveToList.SelectedItem is MoveToRowViewModel row)
        {
            picker.ActivateCommand.Execute(row);
            e.Handled = true;
        }
    }
}
