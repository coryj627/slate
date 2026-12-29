// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SlateWindows;

/// <summary>
/// W5-1 (#741) command-palette shell wiring: focus and the keyboard
/// route, with the results list delegated to
/// <see cref="CommandPaletteResultsPresenter"/>. The view model owns
/// navigation and gating; this part owns only what needs a live visual
/// tree.
/// </summary>
public partial class MainWindow
{
    private IInputElement? _focusBeforePalette;
    private CommandPaletteResultsPresenter? _paletteResults;

    /// <summary>Plan 47 CB-46, 46-51b (#2190): the row the last Enter left selected in an open
    /// palette: its own row when that row refused (off, or the wait line during a change) or
    /// failed, or the current choice when it opened choices; null once an Enter closes the
    /// palette. An Enter at a hold's pace on that row is that Enter held.</summary>
    private string? _paletteRowLeftOpen;

    /// <summary>The results list's presenter — the R-11 facts detach it to
    /// host the shipped list against a fake command source.</summary>
    internal CommandPaletteResultsPresenter? PaletteResults => _paletteResults;

    /// <summary>
    /// Subscribes to the palette. Touching <c>Palette</c> constructs it,
    /// which registers the whole command catalog — deliberately at
    /// startup, so a duplicate id fails fast here rather than reaching a
    /// user (contract P2).
    /// </summary>
    private void ObservePalette()
    {
        CommandPaletteViewModel palette = _viewModel.Palette;
        palette.PropertyChanged += Palette_PropertyChanged;
        palette.PropertyChanged += ModalSource_PropertyChanged;
        palette.SearchFocusRequested += Palette_SearchFocusRequested;
        // WB-9 (#1296): a handoff parked behind the seal runs once it lifts;
        // the window detaches from this palette when it closes.
        palette.SealReleased += ExternalActivationHold_Ended;
        _sealReleaseSource = palette;
        _paletteResults = new CommandPaletteResultsPresenter(CommandPaletteResultsList, palette);
        // Plan 47 CB-38b: the modal presentation's two sources that are no view model,
        // wired with its first one (the editor landing slot exists by now).
        ObserveEditorPopoverModality();
    }

    /// <summary>An overlay's landing: its field takes the keys with what it holds selected,
    /// so the first key typed replaces it.</summary>
    private static bool LandOnField(TextBox field)
    {
        if (field.IsVisible && field.Focus())
        {
            field.SelectAll();
            return true;
        }

        return false;
    }

    /// <summary>The palette whose seal release the window listens to.</summary>
    private CommandPaletteViewModel? _sealReleaseSource;

    private void Palette_PropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        CommandPaletteViewModel palette = _viewModel.Palette;
        switch (eventArgs.PropertyName)
        {
            case nameof(CommandPaletteViewModel.IsOpen):
                if (palette.IsOpen)
                {
                    // ??= so a re-open while open (PD-2 — the chord does not
                    // toggle) cannot overwrite the pre-palette focus with an
                    // element inside the palette itself.
                    _focusBeforePalette ??= Keyboard.FocusedElement;
                    LandInOpeningSurface(
                        ModalSurface.CommandPalette,
                        CommandPaletteOverlay,
                        CommandPaletteSearchTextBox,
                        () => LandOnField(CommandPaletteSearchTextBox),
                        () => _viewModel.Palette.IsOpen);
                    // #1955: the rows the closed palette kept give way only now, with the keys
                    // landed, in the turn that shows the list.
                    _paletteResults?.ReplaceTheRowsTheCloseKept();
                }
                else
                {
                    RestoreFocusAfterPalette();
                }

                break;
            case nameof(CommandPaletteViewModel.IsChoosing):
                // #1955: Esc from choices puts the reader's query back through the Text
                // binding, which leaves the caret at 0. Query is raised before the level, so
                // the field holds the query by now: the caret goes back to its end, where
                // their typing left it.
                if (palette.IsOpen && !palette.IsChoosing)
                {
                    CommandPaletteSearchTextBox.CaretIndex = CommandPaletteSearchTextBox.Text.Length;

                    // #1955: Esc back to the commands with the keys on a row. The field takes
                    // them here, after the level changes and before the view model deselects
                    // the row or empties the list. The field's name and help hear the level
                    // after this handler, so they are brought up to date first: the field says
                    // "Search commands", not the prompt of the choices it leaves. The field's
                    // text, name, help and prompt have just changed, so it is laid out before it
                    // takes the keys, as an opening's landing lays out its surface. The list
                    // still holds its rows and its selection then: the view model raises them
                    // after this handler.
                    if (Keyboard.FocusedElement is DependencyObject keys && IsInThePaletteResults(keys))
                    {
                        BindingOperations.GetBindingExpressionBase(CommandPaletteSearchTextBox, System.Windows.Automation.AutomationProperties.NameProperty)?.UpdateTarget();
                        BindingOperations.GetBindingExpressionBase(CommandPaletteSearchTextBox, System.Windows.Automation.AutomationProperties.HelpTextProperty)?.UpdateTarget();
                        CommandPaletteSearchTextBox.UpdateLayout();
                        _ = CommandPaletteSearchTextBox.Focus();
                    }
                }

                break;
        }
    }

    /// <summary>
    /// The topmost modal surface currently open, or <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// Derived from the view-model flags that already exist — no new
    /// state. The precedence walk itself lives in
    /// <see cref="ModalSurfaces.TopmostOpen"/> so it can be gated; this
    /// property only answers "is THIS one open".
    /// </remarks>
    internal ModalSurface? OpenModalSurface =>
        ModalSurfaces.TopmostOpen(CurrentModalSurfaceState);

    /// <summary>
    /// Reads the live view-model flags into the pure state record.
    /// </summary>
    /// <remarks>
    /// Deliberately a flat list of named assignments: each field sits
    /// next to the property it reads, so a wrong-property error is
    /// visible here rather than hidden in a switch. The ranking and the
    /// enum mapping are both pure and gated in <c>ModalSurfaceTests</c>.
    /// Plan 47 CB-38b (#1665, the owner's CD27: rule A): the editor
    /// popover's field is the one no view model holds. It reads where the
    /// keys are (<see cref="KeysAreInAnOpenEditorPopover"/>), so this
    /// changes as they move with no view model's notice: the window
    /// recomputes its presentation then
    /// (<see cref="ObserveEditorPopoverModality"/>).
    /// </remarks>
    private ModalSurfaceState CurrentModalSurfaceState
    {
        get
        {
            WorkspaceViewModel? workspace = _viewModel.Workspace;
            return new ModalSurfaceState(
                QuickOpen: _viewModel.QuickSwitcher?.IsOpen == true,
                SearchOverlay: _viewModel.Search.IsOpen,
                CommandPalette: _viewModel.Palette.IsOpen,
                AddProperty: workspace?.AddPropertySheet is not null,
                BulkRename: workspace?.BulkRenameSheet is not null,
                CitationDetails: workspace?.CitationDetails is not null,
                CitationSummary: workspace?.CitationSummary is not null,
                FilesCiting: workspace?.FilesCiting is not null,
                DashboardEditor: workspace?.DashboardEditorSheet is not null,
                BaseQueryBuilder: workspace?.BaseQueryBuilderSheet is not null,
                TemplatePicker: workspace?.TemplatePickerSheet is not null,
                TemplateFlow: workspace?.TemplateFlowSheet is not null,
                MoveTo: _viewModel.FileSidebar?.MoveToSheet is not null,
                CanvasCardEditor: workspace?.CanvasCardEditorSheet is not null,
                CanvasCardPicker: workspace?.CanvasCardPickerSheet is not null,
                CanvasPrompt: workspace?.CanvasPromptSheet is not null,
                Settings: _viewModel.SettingsSheet is not null,
                EditorPopover: KeysAreInAnOpenEditorPopover());
        }
    }

    /// <summary>
    /// Applies <see cref="ModalSurfaces.DecidePaletteOpen"/>, performing
    /// the dismissal it calls for.
    /// </summary>
    /// <summary>
    /// Hands the palette's captured pre-open focus to a caller that is
    /// closing it on its own initiative (a presenting sheet consuming
    /// lineage), clearing it here so the palette's own dismissal
    /// restore runs inert — the <c>ConsumePreSearchFocus</c> twin.
    /// </summary>
    internal IInputElement? ConsumePrePaletteFocus()
    {
        IInputElement? previous = _focusBeforePalette;
        _focusBeforePalette = null;
        return previous;
    }

    private bool TryClearTheWayForThePalette()
    {
        switch (ModalSurfaces.DecidePaletteOpen(OpenModalSurface))
        {
            case PaletteOpenDecision.Open:
                return true;
            case PaletteOpenDecision.DismissQuickOpenThenOpen:
                // Red team after codex round 11: this arm dismissed
                // WITHOUT adopting, so the palette's ??= capture then
                // grabbed the collapsing Quick Open box and Escape fell
                // back to the editor instead of the element the user
                // started from — the lineage every other supersession
                // already hands down (invariant 5).
                _focusBeforePalette = ConsumePreSwitcherFocus();
                _viewModel.QuickSwitcher!.Dismiss();
                return true;
            case PaletteOpenDecision.DismissSearchThenOpen:
                // SD-5: the palette supersedes an open search overlay the
                // way it supersedes Quick Open, with the same focus
                // lineage — the palette's return target becomes the
                // element from before SEARCH opened, so Escape lands the
                // user where they started, not on the collapsed search
                // box. Consuming first leaves search's own queued restore
                // inert (it stands down while the palette is open), and
                // Supersede rather than Close keeps the SCOPE alongside
                // the query, so Ctrl+Shift+F restores a tag-scoped
                // overlay as that tag's listing.
                IInputElement? preSearch = ConsumePreSearchFocus();
                _viewModel.Search.Supersede();
                _focusBeforePalette = preSearch;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Moves focus into the search box, synchronously.
    /// </summary>
    /// <remarks>
    /// P9 orders the focus step before the availability gate, and codex
    /// found that only the REQUEST was ordered: this queued the actual
    /// <c>Focus()</c> at <c>Input</c> priority, so on a double-click the
    /// <c>ListBoxItem</c> still owned focus while the disabled reason was
    /// computed and announced, and while the command itself ran. Doing it
    /// now makes the contract true rather than nearly true.
    ///
    /// The OPEN path above still queues, and must: the overlay is not
    /// realized at the moment <c>IsOpen</c> flips, so a synchronous
    /// <c>Focus()</c> there finds nothing to focus. This one runs while
    /// the palette is on screen.
    /// </remarks>
    private void Palette_SearchFocusRequested(object? sender, EventArgs e) =>
        CommandPaletteSearchTextBox.Focus();

    private void CommandPaletteResults_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only a double-click on an actual ROW invokes. Without this, a
        // double-click on a section header or on the empty space below the
        // last row ran whatever happened to be selected.
        if (_viewModel.Palette.IsOpen
            && e.OriginalSource is DependencyObject source
            && ItemContainerOf(source) is not null)
        {
            _viewModel.Palette.InvokeSelected();
        }
    }

    private static ListBoxItem? ItemContainerOf(DependencyObject? node)
    {
        for (; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ListBoxItem item)
            {
                return item;
            }
        }

        return null;
    }

    private void CommandPaletteSearch_PreviewKeyDown(object sender, KeyEventArgs e) =>
        HandleCommandPaletteKey(e, Keyboard.Modifiers);

    /// <summary>
    /// The palette's keyboard route. Modified arrows pass through
    /// untouched so screen-reader navigation keys reach the AT
    /// (contract P7).
    /// </summary>
    private void HandleCommandPaletteKey(KeyEventArgs e, ModifierKeys modifiers)
    {
        CommandPaletteViewModel palette = _viewModel.Palette;
        if (!palette.IsOpen)
        {
            return;
        }

        if (modifiers == ModifierKeys.None)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    // #1955: from a results row, the keys go to the field first, as Enter's
                    // do (P9 step 1). The dismissal collapses the overlay in this call: a row
                    // holding the keys would go off screen under them. Back to the commands
                    // moves them as the level changes instead (Palette_PropertyChanged), so
                    // the field has the commands' name as it takes them.
                    if (!palette.EscapeGoesBack
                        && Keyboard.FocusedElement is DependencyObject keys
                        && IsInThePaletteResults(keys))
                    {
                        _ = CommandPaletteSearchTextBox.Focus();
                    }

                    palette.BackOrDismiss();
                    e.Handled = true;
                    return;
                case Key.Enter:
                    // Plan 47 CB-46, 46-51b (#2190): a held Enter invokes the row
                    // once. Each repeat invoked it again, so a row that refuses (the
                    // wait line during a change, or why the row is off) said it again
                    // at every repeat. NVDA sends each repeat in the search box as
                    // a key-down and a key-up of its own, which HeldKey reads as a
                    // new press, as a text needs. So once an Enter has left a row
                    // selected in the open palette (its own, refused or failed, or
                    // the current choice of the choices it opened), one at a hold's
                    // pace on that row does nothing either (HeldKey.CameAtAHoldsPace,
                    // as PropertyRowGrid has).
                    if (!HeldKey.IsRepeating(e)
                        && !(_paletteRowLeftOpen is not null
                            && palette.SelectedId == _paletteRowLeftOpen
                            && HeldKey.CameAtAHoldsPace(e)))
                    {
                        palette.InvokeSelected();
                        _paletteRowLeftOpen = palette.IsOpen ? palette.SelectedId : null;
                    }

                    e.Handled = true;
                    return;
                case Key.Down:
                    palette.MoveSelection(1);
                    e.Handled = true;
                    return;
                case Key.Up:
                    palette.MoveSelection(-1);
                    e.Handled = true;
                    return;

                // Home / End / Page keys navigate (PD-1, retired by #1105:
                // both hosts handle these keys).
                case Key.Home:
                    palette.SelectFirst();
                    e.Handled = true;
                    return;
                case Key.End:
                    palette.SelectLast();
                    e.Handled = true;
                    return;
                case Key.PageDown:
                    palette.MovePage(1);
                    e.Handled = true;
                    return;
                case Key.PageUp:
                    palette.MovePage(-1);
                    e.Handled = true;
                    return;
            }
        }
    }

    private void RestoreFocusAfterPalette()
    {
        IInputElement? focusBefore = _focusBeforePalette;
        _focusBeforePalette = null;
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                // Codex round 6 (#742): a palette-invoked "Search Vault"
                // captured the PALETTE box as search's return target
                // (P9 had focus there at invoke time); the palette's own
                // pre-open token is the true lineage and replaces it.
                // Same rule for a palette-invoked Quick Open (red team
                // after round 11 — the missing twin).
                AdoptPaletteFocusIntoSearch(
                    focusBefore, IsDescendantOfPaletteOverlay);
                AdoptPaletteFocusIntoQuickOpen(
                    focusBefore, IsDescendantOfPaletteOverlay);

                // Codex round 4 (#742): search topmost takes priority
                // here too. Since SD-5 the one reachable case is the
                // palette-invoked "Search Vault": the unguarded toggle
                // opens search beneath the still-open palette, P9
                // dismisses it in the same flow, and this hands focus
                // to the search box the user just asked for — not to
                // whatever sat beneath before the palette opened. Runs
                // FIRST: with a sheet or picker above, SearchOwnsKeys
                // is false and the ordinary logic runs.
                if (TryFocusSearchIfTopmost())
                {
                    return;
                }

                // The supersession stand-down (red team after round
                // 11): any other surface open at restore time owns the
                // moment — a palette-invoked Quick Open or sheet has
                // its own grab queued or landed, and restoring here
                // would flash-and-announce the editor mid-handoff.
                if (OpenModalSurface is not null)
                {
                    return;
                }

                // An invoked command often opens its own surface and
                // focuses it deliberately — the Add Property sheet's Key
                // field, Quick Open's search box. Those focus operations
                // are queued at the same priority and run BEFORE this one,
                // so restoring unconditionally steals focus straight back
                // out of the surface the user just asked for. Quick Open
                // solves the same problem with a commit flag; the live
                // focus is the more direct signal, and it also covers a
                // command that moved focus without opening anything.
                if (FocusClaimedOutsideThePalette())
                {
                    return;
                }

                // Otherwise the element that had focus before may no
                // longer be alive, so a failed restore falls back to the
                // editor rather than stranding focus on the window root.
                if (!LandToken(focusBefore))
                {
                    FocusActiveEditorPane();
                }
            },
            DispatcherPriority.Input);
    }

    /// <summary>
    /// Whether something outside the palette has taken keyboard focus by
    /// the time the restore runs — the signal that an invoked command
    /// placed focus on purpose.
    /// </summary>
    private bool FocusClaimedOutsideThePalette()
    {
        if (Keyboard.FocusedElement is not DependencyObject focused)
        {
            return false;
        }

        // The window root is "focus nowhere", not a deliberate claim.
        if (ReferenceEquals(focused, this))
        {
            return false;
        }

        // Focus still inside the (now collapsed) overlay means nothing
        // claimed it — this is the ordinary Escape and success path.
        return !IsDescendantOfPaletteOverlay(focused);
    }

    /// <summary>Whether <paramref name="node"/> is the palette's results list or inside
    /// it: a row, or an element of a row.</summary>
    private bool IsInThePaletteResults(DependencyObject? node)
    {
        for (; node is not null; node = FocusAncestry.Parent(node))
        {
            if (ReferenceEquals(node, CommandPaletteResultsList))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsDescendantOfPaletteOverlay(DependencyObject? node)
    {
        // Codex round 7 (#742): VisualTreeHelper.GetParent THROWS for a
        // FrameworkContentElement — a focused reading-view Hyperlink is
        // one — so the walk must go through the logical parent until it
        // reaches a Visual. This walker predates W5-2 and the crash was
        // latent in the claimed-focus probe too.
        for (; node is not null; node = FocusAncestry.Parent(node))
        {
            if (ReferenceEquals(node, CommandPaletteOverlay))
            {
                return true;
            }
        }

        return false;
    }
}
