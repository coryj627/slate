// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace SlateWindows;

/// <summary>
/// DS-10 (#1811): the Settings sheet's shell wiring: the admission, focus on present, its
/// keys, and focus back. The Move To picker's split.
/// </summary>
public partial class MainWindow
{
    private IInputElement? _focusBeforeSettings;

    private bool TryClearTheWayForSettings()
    {
        switch (ModalSurfaces.DecideSettingsOpen(OpenModalSurface))
        {
            case PaletteOpenDecision.Open:
                return true;
            case PaletteOpenDecision.DismissQuickOpenThenOpen:
                _focusBeforeSettings ??= ConsumePreSwitcherFocus();
                _viewModel.QuickSwitcher!.Dismiss();
                return true;
            case PaletteOpenDecision.DismissSearchThenOpen:
                IInputElement? preSearch = ConsumePreSearchFocus();
                _viewModel.Search.Supersede();
                _focusBeforeSettings ??= preSearch;
                return true;
            case PaletteOpenDecision.DismissPaletteThenOpen:
                IInputElement? prePalette = ConsumePrePaletteFocus();
                _viewModel.Palette.Dismiss();
                _focusBeforeSettings ??= prePalette;
                return true;
            default:
                return false;
        }
    }

    private void SettingsSheet_Changed()
    {
        if (_viewModel.SettingsSheet is { } sheet)
        {
            _focusBeforeSettings ??= CapturePreSheetFocus();
            // The categories' selected row in the turn it opens; the fallback may take
            // Close when the row cannot be landed (red team F14: Close in the opening turn
            // would end the fallback with the row still to come).
            LandInOpeningSurface(
                ModalSurface.Settings,
                SettingsOverlay,
                null,
                () => SelectorFocus.FocusFirstOrSelectedItem(SettingsCategoriesList),
                () => ReferenceEquals(_viewModel.SettingsSheet, sheet),
                () => SelectorFocus.FocusFirstOrSelectedItem(SettingsCategoriesList) || SettingsCloseButton.Focus());
        }
        else
        {
            RestoreFocusAfterSettings();
        }
    }

    private void RestoreFocusAfterSettings()
    {
        IInputElement? focusBefore = _focusBeforeSettings;
        _focusBeforeSettings = null;
        // Plan 47 CB-46 (#2092): the Files sidebar's newest intent at the close, as
        // Move To's return reads it (CB-39).
        FilesSidebarViewModel? sidebar = _observedFileSidebar;
        long closeIntent = sidebar?.NewestIntent ?? 0;
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                // Invariant 4's backstop, then the supersession stand-down.
                if (TryFocusSearchIfTopmost() || OpenModalSurface is not null)
                {
                    return;
                }

                // Plan 47 CB-46 (#2092): a newer intent taken since the close that holds
                // the keys outside the closed surface (a Reveal in File Tree that landed
                // on its row, the reader's own selection) is where the reader is now, and
                // the return gives way. One that moved no keys does not (Codex round 1 on
                // 46-49a).
                if (ANewerIntentHoldsTheKeys(sidebar, closeIntent, SettingsOverlay))
                {
                    return;
                }

                if (!LandToken(focusBefore))
                {
                    FocusActiveEditorPane();
                }
            },
            DispatcherPriority.Input);
    }

    /// <summary>Bubbling, not preview: a combo box with its list open takes Esc first, to
    /// close the list.</summary>
    private void SettingsOverlay_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            _viewModel.CloseSettings();
            e.Handled = true;
        }
    }

    private void SettingsClose_Click(object sender, RoutedEventArgs e) => _viewModel.CloseSettings();
}
