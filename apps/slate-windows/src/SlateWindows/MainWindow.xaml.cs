// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using Microsoft.Win32;
using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows;

public partial class MainWindow : Window
{
    private readonly VaultLifecycleViewModel _viewModel;
    private readonly WindowPlacementManager _windowPlacement;
    private readonly AccessibilityNotificationDispatcher _announcer;
    private readonly ForegroundRescanRoute _foregroundRescan;
    private readonly ShellModalLoopMonitor _modalLoops;
    private IInputElement? _focusBeforeSwitcher;
    private QuickSwitcherViewModel? _observedQuickSwitcher;
    private WorkspaceViewModel? _observedWorkspace;
    private FilesSidebarViewModel? _observedFileSidebar;
    private Canvas.ICanvasPickerSheet? _observedCanvasPicker;

    /// <summary>Plan 47 CB-46 (#2092): each Quick Open session from its close to its own
    /// Dismissed, the newest on top, and how many sessions have closed. A commit asks for
    /// its open between the two, and the open's unsaved prompt can save with the window
    /// enabled, where Quick Open can open, close and be dismissed again above the commit's
    /// own session.</summary>
    private readonly Stack<QuickOpenClose> _quickOpenCloses = new();
    private int _quickOpenClosesCounted;

    /// <summary>XB-11: true while the window's own close decides. That close
    /// can pump (saves settling, a tree read awaited, #1590) with the window
    /// enabled, and File > Exit from inside that frame would call
    /// <see cref="Window.Close"/> on a window that is closing, which throws
    /// before the unsaved-changes prompt.</summary>
    private bool _windowClosing;

    /// <summary>Plan 47 CB-40 (#1669, D9): set once a list box holding its
    /// realized containers declines its panel's cleanup
    /// (<see cref="RealizedRowHold"/>); only the filter's results list ever
    /// holds.</summary>
    private static int _listBoxHoldRegistered;

    public MainWindow()
        : this(paletteRecentsStore: null, paletteLane: null)
    {
    }

    /// <summary>
    /// The shipped shell over a palette whose recents file and work lane a
    /// fact supplies (#1275) — so a hosted fact can park a recents write
    /// without touching the user's %LOCALAPPDATA% file — and, for the open
    /// facts (WB-9), the open's phases, its recents file and its posted
    /// lines. Production passes none.
    /// </summary>
    internal MainWindow(
        SlateWindows.Commands.CommandPaletteRecentsStore? paletteRecentsStore,
        ICommandPaletteWorkLane? paletteLane,
        VaultOpenSeams? openSeams = null)
    {
        InitializeComponent();
        InitializeTitleBar();
        // R-5 (#1247, as the owner amended it): a landing in the Files tree —
        // a restore's, Tab's, a click's — lands as the region does: its
        // selected row, else its first row unselected, whose focus opens
        // nothing — never the bare tree.
        // Plan 47 CB-46 (#2111, the owner's answer for Files rows): a restore
        // onto a row the keys left unselected lands back on that row,
        // unselected, in the tree, the
        // filter's results and the dual pane. The Tags tree, the rail, the
        // Connections tree and the canvas outline keep their own landing.
        SelectorFocus.SetOwnLanding(FilesTree, LandOnFilesTree, landsBackOnAnUnselectedRow: true);
        // R-5 (#1247, OD-11c): a click on a populated list's empty area lands
        // on a row.
        SelectorFocus.RegisterClickRule();
        // Plan 47 CB-40 (#1669, D9): a filter run keeps its results' rows, so
        // the list holds its realized containers through the layout after a
        // change, as the Files tree does: a result inserted above kept ones
        // would otherwise have its recycling panel give them new containers.
        if (Interlocked.Exchange(ref _listBoxHoldRegistered, 1) == 0)
        {
            RealizedRowHold.Register(typeof(ListBox));
        }

        ((System.Collections.Specialized.INotifyCollectionChanged)FilterResultsList.Items).CollectionChanged +=
            (_, e) => RealizedRowHold.HoldThroughTheNextLayout(FilterResultsList, e);
        // #1783, #1836: every combo box's rows say their place in both places UI
        // Automation publishes them, the open list's own window included.
        ComboBoxRowPlaces.Register();
        // The Tags tree's selection ACTIVATES a tag filter (R-3): its
        // landing is its selected tag, else its first tag UNSELECTED —
        // never one it would apply.
        TreeView tags = FindWithAutomationId<TreeView>(FilesPaneBorder, "SidebarTagTree")
            ?? throw new InvalidOperationException("SidebarTagTree is not in the shell's XAML.");
        SelectorFocus.SetOwnLanding(tags, () => LandOnSidebarTree(tags, selectedPath: null));
        // S4 (#1247): every selection-committing list owns its landing, so a
        // restore whose token is one of its rows lands as the region does —
        // the filter's results and the dual pane OPEN on selection (R-2),
        // the rail SWITCHES the leaf — and never re-selects a row by focus.
        SelectorFocus.SetOwnLanding(
            FilterResultsList,
            () => SelectorFocus.FocusFirstOrSelectedItem(FilterResultsList) || LandOnFilesTree(),
            landsBackOnAnUnselectedRow: true);
        ListBox dualPane = FindWithAutomationId<ListBox>(FilesPaneBorder, "SidebarDualPane")
            ?? throw new InvalidOperationException("SidebarDualPane is not in the shell's XAML.");
        // Plan 47 CB-46 (#1955; the owner's answer of 2026-12-24, "The one the
        // keys are on (WB-6's two selections stay, the actions follow the
        // keys)"): a Files row taking the keys is the row the File actions
        // take, until the keys enter the editor, the right pane (its rail too)
        // or the status bar.
        _filesDualPane = dualPane;
        // Plan 47 CB-46 (46-50a, #2110): a publication's relist keeps the
        // pane's rows, so the pane holds its realized containers through the
        // layout after a change, as the filter's results do.
        ((System.Collections.Specialized.INotifyCollectionChanged)dualPane.Items).CollectionChanged +=
            (_, e) => RealizedRowHold.HoldThroughTheNextLayout(dualPane, e);
        // Plan 47 CB-46 (#1955): a press of the left or the right button, or
        // a touch, on a Files row chooses it, selected already or not; the
        // keys leaving a Files row ask the File actions' states again, so
        // they are right when a button takes them.
        FilesTree.PreviewMouseDown += APressOnAFilesRow;
        FilterResultsList.PreviewMouseDown += APressOnAFilesRow;
        dualPane.PreviewMouseDown += APressOnAFilesRow;
        FilesTree.LostKeyboardFocus += FilesRows_LostKeyboardFocus;
        // A tree row's close has ended once WPF raises its Collapsed event.
        FilesTree.AddHandler(TreeViewItem.CollapsedEvent, new RoutedEventHandler(FilesTree_RowCollapsed));
        FilterResultsList.LostKeyboardFocus += FilesRows_LostKeyboardFocus;
        dualPane.LostKeyboardFocus += FilesRows_LostKeyboardFocus;
        FilesTree.GotKeyboardFocus += FilesTree_GotKeyboardFocus;
        FilterResultsList.GotKeyboardFocus += FilterResultsList_GotKeyboardFocus;
        dualPane.GotKeyboardFocus += FilesDualPane_GotKeyboardFocus;
        ContentPaneBorder.GotKeyboardFocus += KeysLeftTheFilesPane;
        RightPaneBorder.GotKeyboardFocus += KeysLeftTheFilesPane;
        ShellStatusBar.GotKeyboardFocus += KeysLeftTheFilesPane;
        // Plan 47 CB-46 (46-18c): a relist takes the list's own selection, so
        // a row of the new listing that is the sidebar's selection (a picked
        // row the follow seated at its file's new path) takes the keys before
        // the first row. It is focused, never selected, so nothing commits.
        // Plan 47 CB-46 (46-50a, #2110): before both, the row a publication's
        // relist names when it took away the row the keys were on. That
        // landing is Slate's own, as R-9's is in the tree, so the row holds
        // the Delete key back (LandHoldingTheDeleteKey).
        SelectorFocus.SetOwnLanding(
            dualPane,
            () =>
            (_viewModel.FileSidebar?.TakePaneLanding() is { } survivor
                && LandHoldingTheDeleteKey(() => SelectorFocus.FocusItem(dualPane, survivor)))
            || (_viewModel.FileSidebar is { SelectedNode: { } picked } sidebar
                && sidebar.DualPaneFiles.Contains(picked)
                && SelectorFocus.FocusItem(dualPane, picked))
            || SelectorFocus.FocusFirstOrSelectedItem(dualPane)
            || LandOnFilesTree(),
            landsBackOnAnUnselectedRow: true);
        // DS-16: a restore onto the strip or More panels lands where the rail does now:
        // the open panel's row, or More panels when the menu holds it (Codex round 1).
        SelectorFocus.SetOwnLanding(RightPaneLeavesList, LandOnRail);
        SelectorFocus.SetOwnLanding(RightPaneMorePanelsButton, LandOnRail);
        KeepLeafKeysThroughPublications();
        GuardRegions();
        WatchRailArrows();
        KeepTheLoneStopsArrows();
        // W7-7 PR 8 (R-10, OD-12): the one editor landing this window holds,
        // and its window-level cancellations — the window losing activation,
        // and WPF's restore when it comes back (no one's move).
        _editorLandings = new EditorLandingSlot(Dispatcher);
        // #1866 (CD11): keys that came back to nothing are landed. Hooked ahead of the
        // slot's own, so its step runs while the slot still counts moves as the
        // activation's restore and not as the reader leaving.
        Activated += (_, _) => RestoreFocusAfterActivation();
        Activated += (_, _) => _editorLandings.WindowActivated();
        Deactivated += (_, _) => _editorLandings.WindowDeactivated();
        _windowPlacement = new WindowPlacementManager(this);
        _announcer = new AccessibilityNotificationDispatcher(StatusTextBlock);
        _announcer.PostedForTests = openSeams?.ObservePosted;
        // OD-7: the window's one dispatcher, inherited by every surface in
        // it (and found by the windows it owns), so the launch phase, its
        // queue and its provider exist once per window.
        AccessibilityNotificationDispatcher.SetAnnouncer(this, _announcer);
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Close, (_, _) =>
        {
            // The close already deciding answers this one (XB-11).
            if (!_windowClosing)
            {
                Close();
            }
        }));
        // WB-22 (#1112): Ctrl+G / Ctrl+Shift+G from the find bar and the note's text.
        FindInNoteKeyRoute.Bind(this, () => OpenModalSurface is not null || ComponentDispatcher.IsThreadModal);
        _viewModel = new VaultLifecycleViewModel(
            openSeams?.PickVault ?? PickVaultAsync,
            action => _ = Dispatcher.InvokeAsync(action),
            openSeams?.ConfirmRemoveMissingRecent ?? ConfirmRemoveMissingRecentAsync,
            recentVaultsStore: openSeams?.RecentVaults,
            announce: _announcer.Post,
            copyText: CopyText,
            confirmUnsavedClose: ConfirmUnsavedClose,
            confirmDiscardPending: ConfirmDiscardPending,
            confirmDirtyNavigation: ConfirmDirtyNavigation,
            confirmDirtyClose: ConfirmDirtyClose,
            confirmDestructive: ConfirmDestructive,
            pickImportSources: PickImportSourcesAsync,
            // W6-1 PR A (contract A5): the canvas coalescer queues
            // RENDERED lines, so it cannot use the event seam above.
            // BOTH seams must be threaded here or every canvas
            // announcement falls into the lifecycle's no-op default and
            // dies silently in production while every fact that injects
            // its own sink stays green. AnnouncementSeamCensus reads
            // this call and fails if either argument goes missing.
            announceRendered: _announcer.Post,
            sessionLoadWorker: openSeams?.SessionLoad,
            paletteRecentsStore: paletteRecentsStore,
            paletteLane: paletteLane,
            openSession: openSeams?.OpenSession,
            treeWorker: openSeams?.TreeWorker);
        _viewModel.ConfirmOpenSlateOnlyRecent =
            openSeams?.ConfirmOpenSlateOnlyRecent ?? ConfirmOpenSlateOnlyRecentAsync;
        _viewModel.RecentVaultsChanged += ViewModel_RecentVaultsChanged;
        _viewModel.ReturnedToWelcome += ViewModel_ReturnedToWelcome;
        _viewModel.WorkspaceReady += ViewModel_WorkspaceReady;
        _viewModel.QuickSwitcherDismissed += ViewModel_QuickSwitcherDismissed;
        _viewModel.WorkspaceFocusBoundaryRequested += ViewModel_WorkspaceFocusBoundaryRequested;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _viewModel.SettingsOpenAdmission = TryClearTheWayForSettings;
        // WB-9 (#1296, the owner's call): a handoff parked behind a close
        // runs once the close has decided.
        _viewModel.WorkspaceCloseDecided += ExternalActivationHold_Ended;
        _viewModel.OpenSettled += ExternalActivationHold_Ended;
        DataContext = _viewModel;
        // W6-1 PR C (contract C8): the canvas mode stack's M4 rule needs
        // to tell "focus moved to another pane" (cancel) from "focus
        // moved into an overlay layered over this tab" (keep the mode
        // alive — Commit Mode, Cancel Mode and the resize presets are
        // palette commands). Only the shell knows which; the surface is
        // built by a XAML template with no injection point, so the answer
        // is installed here and CanvasAnnouncerCensus pins that it is.
        Canvas.CanvasSurfaceView.ShellOverlayIsOpen = () => OpenModalSurface is not null;
        // Plan 47 CB-46 (#1955): the palette
        // opening with the keys on a Files row chooses it. Ahead of
        // ObservePalette, whose handler moves the keys into the palette.
        _viewModel.Palette.PropertyChanged += Palette_ChoosesTheFilesRow;
        ObservePalette();
        // #1275 (codex round 4, the owner's option (a)): every modal loop
        // over the shell — the unsaved-changes prompt on close, a folder or
        // file dialog, a WPF ShowDialog — seals the palette for as long as
        // it runs, so nothing it owns publishes or speaks behind the prompt.
        // W7-7 PR 8 (R-10, OD-12): the loop opening is also a modal opening
        // for the window's editor landing (ModalLoopChanged).
        _modalLoops = new ShellModalLoopMonitor((UIElement)Content, ModalLoopChanged);
        // #1275 (codex round 6): while sealed, a mnemonic finds no target in
        // the shell (MainWindow.Seal.cs) — past handled, so a menu item's
        // own answer cannot hide a candidate from the seal.
        AddHandler(
            AccessKeyManager.AccessKeyPressedEvent,
            new AccessKeyPressedEventHandler(Window_AccessKeyPressed),
            handledEventsToo: true);
        ObserveSearch();
        RecentVaultJumpList.Apply(_viewModel.RecentVaults);
        // W7-7 PR 7 (#1252, OD-1, R-9): coming back to the window rescans —
        // no modal in the way, not on the first activation — and the
        // lifecycle coalescer decides the rest. Plan 43 PR 20b (#1267): the
        // route also serves a watcher request the window's absence deferred,
        // and the lifecycle reads the same activation and modal state for the
        // watcher's runs and its sentence.
        Func<bool> modalSurfaceOpen = () => OpenModalSurface is not null || ComponentDispatcher.IsThreadModal;
        _foregroundRescan = new ForegroundRescanRoute(
            _viewModel.RescanAsync,
            modalSurfaceOpen,
            serveDeferredWatcher: _viewModel.ServeWatcherRequestOnActivation);
        _viewModel.WindowIsActive = () => IsActive;
        _viewModel.ModalSurfaceOpen = modalSurfaceOpen;
        Activated += (_, _) => _ = _foregroundRescan.OnActivated();
        Deactivated += (_, _) => _foregroundRescan.OnDeactivated();
        // Plan 47 CB-46, 46-51b (#2190): a key let go while the window is away sends it no
        // release, so a hold's mark ends when the window deactivates.
        Deactivated += (_, _) => _waitSaidThisHold.Forget();
        // Plan 47 CB-46, 46-51b (#2190): a key let go after the keys went to another source,
        // a context menu's popup or another of the shell's windows, sends this window no
        // release either, so a hold's mark ends when the keys leave. Past handled, so a focus
        // move an element marked handled still ends it.
        AddHandler(
            Keyboard.LostKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(Window_KeysWentToAnotherSource),
            handledEventsToo: true);
        // #2103: an Alt+numpad entry, counted where WPF counts it: on the composition WPF
        // begins for the entry's first digit and updates for each one after it.
        AddHandler(TextCompositionManager.PreviewTextInputStartEvent, new TextCompositionEventHandler(Window_AltNumpadEntryCounted));
        AddHandler(TextCompositionManager.PreviewTextInputUpdateEvent, new TextCompositionEventHandler(Window_AltNumpadEntryCounted));
    }

    /// <summary>The shell's modal-loop monitor, for the facts that drive a
    /// real dialog over the shell.</summary>
    internal ShellModalLoopMonitor ModalLoops => _modalLoops;

    internal async Task ActivateFromExternalRequestAsync(string? vaultPath)
    {
        if (_modalLoops.IsModalLoopActive)
        {
            // WB-9 (NVDA pass): a prompt or a picker runs over the shell and
            // has disabled it. Activating the window would raise it over its
            // own prompt and hand the reader the dead shell beneath (NVDA
            // read "Slate window" and the editor), so the prompt itself
            // comes forward, keeps the keys, and the request waits.
            ParkExternalActivation(vaultPath);
            BringTheModalPromptForward();
            return;
        }

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        WindowActivationsForTests++;
        Activate();
        Topmost = true;
        Topmost = false;
        if (ExternalActivationMustWait)
        {
            // WB-9 (#1296): the window comes forward; the palette's command,
            // the close or the open keeps the keys, and the request waits.
            ParkExternalActivation(vaultPath);
            return;
        }

        // Codex round 1: a request that runs at once is the newest; one a
        // released hold has not yet run is older, and never runs after it.
        _parkedExternalActivation = null;
        _externalActivationParked = false;
        if (OpenModalSurface is not null)
        {
            // #1955: an open surface answers for the keys by its own landing, which leaves
            // them where they are when a stop in it holds them. The window's Focus() would
            // take them out of it to the bare window.
            _ = LandTheTopmostOpeningAgain();
        }
        else
        {
            Focus();
        }

        if (!string.IsNullOrWhiteSpace(vaultPath))
        {
            await _viewModel.OpenVaultAsync(vaultPath);
        }
    }

    /// <summary>WB-9 (#1296; the owner's call of 2026-10-26): the request a
    /// second launch or a jump-list open made while a modal loop ran over the
    /// shell, the palette's seal held, a close decided or an open ran (red
    /// team: a hold that ends straight into an open — the folder picker, a
    /// switch's close — would otherwise hand the request to the open's busy
    /// refusal, and lose it).</summary>
    private string? _parkedExternalActivation;
    private bool _externalActivationParked;
    private bool _windowClosed;

    /// <summary>WB-9 (#1296): a hold a parked handoff waits on has ended —
    /// a close decided, an open settled, the palette's seal lifted.</summary>
    private void ExternalActivationHold_Ended(object? sender, EventArgs e) => RunParkedExternalActivation();

    /// <summary>WB-9 test seam: how often a handoff activated the window.</summary>
    internal int WindowActivationsForTests { get; private set; }

    /// <summary>WB-9 (#1296): the hold keeps the keys and the request waits
    /// for it to end — the last one received wins. Focus() waits for that
    /// run too.</summary>
    private void ParkExternalActivation(string? vaultPath)
    {
        _parkedExternalActivation = vaultPath;
        _externalActivationParked = true;
    }

    /// <summary>The window's last active popup — the prompt or picker the
    /// modal loop runs — to the foreground; nothing when there is none.</summary>
    private void BringTheModalPromptForward()
    {
        IntPtr window = new WindowInteropHelper(this).Handle;
        IntPtr prompt = window == IntPtr.Zero ? IntPtr.Zero : ModalPromptNative.GetLastActivePopup(window);
        if (prompt != IntPtr.Zero && prompt != window)
        {
            _ = ModalPromptNative.SetForegroundWindow(prompt);
        }
    }

    private static class ModalPromptNative
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern IntPtr GetLastActivePopup(IntPtr window);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static extern bool SetForegroundWindow(IntPtr window);
    }

    private bool ExternalActivationMustWait =>
        _modalLoops.IsModalLoopActive
        || _viewModel.Palette.IsSealed
        || _viewModel.IsDecidingClose
        || _viewModel.IsOpening;

    /// <summary>Run the parked request once nothing holds it: after the
    /// loop's, the seal's or the close's own teardown (Input priority), and
    /// parked again if another hold began in the meantime.</summary>
    private void RunParkedExternalActivation()
    {
        if (!_externalActivationParked)
        {
            return;
        }

        _ = Dispatcher.InvokeAsync(
            () =>
            {
                if (_windowClosed || !_externalActivationParked || ExternalActivationMustWait)
                {
                    return;
                }

                string? path = _parkedExternalActivation;
                _parkedExternalActivation = null;
                _externalActivationParked = false;
                _ = ActivateFromExternalRequestAsync(path);
            },
            DispatcherPriority.Input);
    }

    private Task<string?> PickVaultAsync()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Open vault folder",
            Multiselect = false,
        };
        return Task.FromResult(dialog.ShowDialog(this) == true ? dialog.FolderName : null);
    }

    /// <summary>WD7 (WB-12): mac's "Vault Not Found" alert with Open
    /// Anyway, for a recent vault whose folder holds only Slate's data.</summary>
    private Task<bool> ConfirmOpenSlateOnlyRecentAsync(RecentVault recent)
    {
        MessageBoxResult result = MessageBox.Show(
            this,
            SlateOnlyRecentQuestion(recent, _viewModel.RecentVaults),
            "Vault Not Found",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        return Task.FromResult(result == MessageBoxResult.Yes);
    }

    /// <summary>The slate-only "Vault Not Found" box's question for a recent
    /// vault whose folder holds only Slate's data, among <paramref name="all"/>
    /// the recent vaults: the vault as its welcome button names it
    /// (<see cref="RecentVault.SpokenName"/>), never its path (plan 47 CB-46,
    /// PR 46-19c).</summary>
    internal static string SlateOnlyRecentQuestion(RecentVault recent, IReadOnlyList<RecentVault> all) =>
        $"The folder for {RecentVault.SpokenName(recent, all)} holds only Slate's data (.slate); "
        + "the vault's files are not here.\n\nOpen it anyway?";

    private Task<bool> ConfirmRemoveMissingRecentAsync(RecentVault recent)
    {
        MessageBoxResult result = MessageBox.Show(
            this,
            MissingRecentQuestion(recent, _viewModel.RecentVaults),
            "Vault Not Found",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        return Task.FromResult(result == MessageBoxResult.Yes);
    }

    /// <summary>The "Vault Not Found" box's question for a recent vault whose
    /// folder is missing, among <paramref name="all"/> the recent vaults: the
    /// vault as its welcome button names it (<see cref="RecentVault.SpokenName"/>),
    /// never its path (plan 47 CB-46, PR 46-19c).</summary>
    internal static string MissingRecentQuestion(RecentVault recent, IReadOnlyList<RecentVault> all) =>
        $"Slate can't find the folder for {RecentVault.SpokenName(recent, all)}.\n\nRemove it from Recent Vaults?";

    /// <summary>
    /// The unsaved-changes prompt's display boundary: the native message
    /// box, and nothing else (#1298). CI's Windows session is
    /// non-interactive, where a native box never becomes a window a fact
    /// could find and close, so a hosted fact replaces only this call — the
    /// prompt's wiring into the lifecycle and its answer mapping still run.
    /// Production never sets it.
    /// </summary>
    internal Func<Window, string, string, MessageBoxButton, MessageBoxImage, MessageBoxResult, MessageBoxResult> ShowUnsavedClosePrompt { get; set; } =
        MessageBox.Show;

    /// <summary>WB-29 §4 (owner call D-1): core's message and core's sentence
    /// for what each button does, on the close prompt's own seam.</summary>
    private DiscardPendingDecision ConfirmDiscardPending()
    {
        string message = SlateUniffiMethods.A11yRender(new A11yEvent.UnsavedNotesNotDiscarded()).Text;
        string choices = SlateUniffiMethods.HotExitDiscardPendingChoices().YesNoCancelInstruction;
        MessageBoxResult result = ShowUnsavedClosePrompt(
            this,
            $"{message}\n\n{choices}",
            "Close Vault",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel);
        return result switch
        {
            MessageBoxResult.Yes => DiscardPendingDecision.TryAgain,
            MessageBoxResult.No => DiscardPendingDecision.CloseKeepingCopies,
            _ => DiscardPendingDecision.Cancel,
        };
    }

    /// <summary>WB-29 §4: Windows is ending the session.</summary>
    internal void FlushHotExitForSessionEnd() => _viewModel.FlushHotExitForSessionEnd();

    private VaultCloseDecision ConfirmUnsavedClose()
    {
        MessageBoxResult result = ShowUnsavedClosePrompt(
            this,
            "One or more notes have unsaved changes.\n\n" +
            "Choose Yes to save all changes, No to discard them, or Cancel to keep the vault open.",
            "Close Vault",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel);
        return result switch
        {
            MessageBoxResult.Yes => VaultCloseDecision.SaveAll,
            MessageBoxResult.No => VaultCloseDecision.Discard,
            _ => VaultCloseDecision.Cancel,
        };
    }

    private WorkspaceDirtyNavigationDecision ConfirmDirtyNavigation(
        WorkspaceTabViewModel current,
        WorkspaceItemState destination)
    {
        MessageBoxResult result = MessageBox.Show(
            this,
            $"Save changes to {current.Title} before opening {destination.Title}?\n\n" +
            "Choose Yes to save, No to discard these changes, or Cancel to stay on the current tab.",
            "Unsaved Changes",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel);
        return result switch
        {
            MessageBoxResult.Yes => WorkspaceDirtyNavigationDecision.Save,
            MessageBoxResult.No => WorkspaceDirtyNavigationDecision.Discard,
            _ => WorkspaceDirtyNavigationDecision.Cancel,
        };
    }

    private WorkspaceDirtyNavigationDecision ConfirmDirtyClose(WorkspaceTabViewModel tab)
    {
        MessageBoxResult result = MessageBox.Show(
            this,
            $"Save changes to {tab.Title} before closing it?\n\n" +
            "Choose Yes to save, No to discard these changes, or Cancel to keep it open.",
            "Unsaved Changes",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel);
        return result switch
        {
            MessageBoxResult.Yes => WorkspaceDirtyNavigationDecision.Save,
            MessageBoxResult.No => WorkspaceDirtyNavigationDecision.Discard,
            _ => WorkspaceDirtyNavigationDecision.Cancel,
        };
    }

    private bool ConfirmDestructive(string message) => MessageBox.Show(
        this,
        message,
        "Confirm File Operation",
        MessageBoxButton.YesNo,
        MessageBoxImage.Warning,
        MessageBoxResult.No) == MessageBoxResult.Yes;

    private Task<IReadOnlyList<string>> PickImportSourcesAsync()
    {
        MessageBoxResult kind = MessageBox.Show(
            this,
            "Choose Yes to import files, No to import folders, or Cancel to stop.",
            "Import Files and Folders",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Cancel);
        if (kind == MessageBoxResult.Yes)
        {
            var files = new OpenFileDialog
            {
                Title = "Import files",
                Multiselect = true,
                CheckFileExists = true,
            };
            return Task.FromResult<IReadOnlyList<string>>(
                files.ShowDialog(this) == true ? files.FileNames : []);
        }

        if (kind == MessageBoxResult.No)
        {
            var folders = new OpenFolderDialog
            {
                Title = "Import folders",
                Multiselect = true,
            };
            return Task.FromResult<IReadOnlyList<string>>(
                folders.ShowDialog(this) == true ? folders.FolderNames : []);
        }

        return Task.FromResult<IReadOnlyList<string>>([]);
    }

    private static void CopyText(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException)
        {
            HostLog.Write(HostDiagnosticEvent.ClipboardCopyFailed, exception);
        }
    }

    private void ViewModel_RecentVaultsChanged(object? sender, EventArgs e)
    {
        RecentVaultJumpList.Apply(_viewModel.RecentVaults);
    }

    /// <summary>A return to the welcome view gives Open Vault the keys once the return's
    /// own notifications have run. While a sheet or an overlay is open over the view,
    /// Settings over an open that failed for one, the topmost surface keeps them instead:
    /// Open Vault lies behind it, where an Enter would press it and Escape would not reach
    /// the sheet.</summary>
    private void ViewModel_ReturnedToWelcome(object? sender, EventArgs e)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (IsASheetOrAnOverlay(OpenModalSurface))
            {
                _ = LandTheTopmostOpeningAgain();
            }
            else
            {
                _ = OpenVaultButton.Focus();
            }
        });
    }

    private void ViewModel_WorkspaceReady(object? sender, EventArgs e)
    {
        // W7-6 (#1240): the window answers F6 for THIS workspace.
        if (_viewModel.Workspace is WorkspaceViewModel workspace)
        {
            workspace.ShellRegionHost = this;
        }

        _ = Dispatcher.InvokeAsync(FocusActiveEditorPane, DispatcherPriority.Loaded);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(VaultLifecycleViewModel.QuickSwitcher))
        {
            ObserveQuickSwitcher(_viewModel.QuickSwitcher);
        }
        else if (eventArgs.PropertyName == nameof(VaultLifecycleViewModel.Workspace))
        {
            ObserveWorkspace(_viewModel.Workspace);
        }
        else if (eventArgs.PropertyName == nameof(VaultLifecycleViewModel.FileSidebar))
        {
            ObserveFileSidebar(_viewModel.FileSidebar);
        }
        else if (eventArgs.PropertyName == nameof(VaultLifecycleViewModel.SettingsSheet))
        {
            SettingsSheet_Changed();
        }
        else
        {
            return;
        }

        // DS-6: what held a surface's flag can go without a word from it, when a vault
        // closes with a surface open, so a replaced source is a change to what's open too.
        ModalSource_PropertyChanged(sender, eventArgs);
        // #2053: no word to Move To's held line here. Settings, the one surface this source
        // holds that ranks above Move To, refuses to open over it, and Move To over Settings
        // (ModalSurfaceTests.OnlyTheCanvasSheetsAndSettingsRankAboveMoveTo).
    }

    private void ObserveFileSidebar(FilesSidebarViewModel? sidebar)
    {
        if (ReferenceEquals(_observedFileSidebar, sidebar))
        {
            return;
        }

        if (_observedFileSidebar is not null)
        {
            _observedFileSidebar.FilesPaneNeeded = null;
            _observedFileSidebar.InlineRenameRequested -= ArmSidebarRename;
            _observedFileSidebar.TreeSelectionRestored -=
                FileSidebar_TreeSelectionRestored;
            _observedFileSidebar.PropertyChanged -= FileSidebar_MoveToSheetChanged;
            _observedFileSidebar.PropertyChanged -= ModalSource_PropertyChanged;
            _observedFileSidebar.FilterRowsPublished -= FileSidebar_FilterRowsPublished;
            _observedFileSidebar.MoveToOpenAdmission = null;
            _observedFileSidebar.MoveToOwnsModal = null;
            _observedFileSidebar.KeysRowProbe = null;
            _observedFileSidebar.TreeShowsRowClosed = null;
            _observedFileSidebar.ResultsMarkProbe = null;
            _observedFileSidebar.ResultsMarkSetter = null;
            _observedFileSidebar.PaneMarkProbe = null;
        }

        _observedFileSidebar = sidebar;
        if (sidebar is not null)
        {
            // W5-4 F1/F2: a create's hand-off re-arms the F2 rename
            // flow programmatically once the new node is selected.
            sidebar.InlineRenameRequested += ArmSidebarRename;
            sidebar.FilesPaneNeeded = RevealFilesSidebar;
            // W5-4 (red team, a11y 2): a mutation's publication
            // re-seats selection and asks the window to restore
            // keyboard focus to the tree.
            sidebar.TreeSelectionRestored += FileSidebar_TreeSelectionRestored;
            // W5-4 F4: the Move-To sheet's admission and present/
            // dismiss observation (the template sheets' shape).
            sidebar.MoveToOpenAdmission = TryClearTheWayForMoveTo;
            sidebar.MoveToOwnsModal = () => ReferenceEquals(_observedFileSidebar, sidebar)
                && OpenModalSurface == ModalSurface.MoveTo;
            sidebar.PropertyChanged += FileSidebar_MoveToSheetChanged;
            sidebar.PropertyChanged += ModalSource_PropertyChanged;
            sidebar.FilterRowsPublished += FileSidebar_FilterRowsPublished;
            // Plan 47 CB-40 (#1669, D4 (a)): a publication follows the row the
            // keys are on.
            sidebar.KeysRowProbe = FilesRowHoldingTheKeys;
            // Plan 47 CB-46 (#1955): whether the tree shows a row closed, which
            // tells a close WPF started from the reader's pick of a closed row.
            sidebar.TreeShowsRowClosed = row => TreeRowOf(FilesTree, row) is { IsExpanded: false };
            // A re-run of the filter keeps the result the results list marks.
            sidebar.ResultsMarkProbe = () => FilterResultsList.SelectedItem as FileTreeNodeViewModel;
            // A note listed again after a failed run is the selection: the list marks it.
            sidebar.ResultsMarkSetter = row => FilterResultsList.SelectedItem = row;
            // Plan 47 CB-46 (46-50a, #2110): a publication's relist keeps the
            // row the dual pane marks.
            sidebar.PaneMarkProbe = () => _filesDualPane?.SelectedItem as FileTreeNodeViewModel;
        }

        // CB-35: the Move-To sheet observed is the shown sidebar's, or none.
        ObserveMoveToPicker(sidebar?.MoveToSheet);

        // A vault transition mid-pick never runs the restore (the sheet
        // dies with the discarded sidebar), so the captured token must
        // not leak into the next vault's first pick.
        if (sidebar is null)
        {
            _focusBeforeMoveTo = null;
        }
    }

    /// <summary>Plan 47 CB-40 (#1669, D4 (a)): the Files row that holds the
    /// keys, by keyboard focus alone: the row of the Files tree's
    /// <see cref="TreeViewItem"/>, or of the filter results' or (plan 47
    /// CB-46, #1955) the dual pane's <see cref="ListBoxItem"/>, that is focused
    /// or holds the focused element; else null. A dual pane row is never a tree
    /// row or a filter result, so a publication and a filter run, which look
    /// for one of those, find none there, as before.</summary>
    private FileTreeNodeViewModel? FilesRowHoldingTheKeys()
    {
        ItemsControl? owner = FilesTree.IsKeyboardFocusWithin ? FilesTree
            : FilterResultsList.IsKeyboardFocusWithin ? FilterResultsList
            : _filesDualPane is { IsKeyboardFocusWithin: true } dualPane ? dualPane
            : null;
        return owner is null ? null : FilesRowAt(Keyboard.FocusedElement as DependencyObject, owner);
    }

    /// <summary>Plan 47 CB-46 (#1955): the Files dual pane, found by its
    /// automation id when the window is built.</summary>
    private ListBox? _filesDualPane;

    /// <summary>The Files row of the <see cref="TreeViewItem"/> or
    /// <see cref="ListBoxItem"/> that is <paramref name="focused"/> or holds it,
    /// inside <paramref name="owner"/>; else null.</summary>
    private static FileTreeNodeViewModel? FilesRowAt(DependencyObject? focused, DependencyObject owner)
    {
        for (DependencyObject? element = focused;
            element is not null && !ReferenceEquals(element, owner);
            element = (element is Visual ? VisualTreeHelper.GetParent(element) : null) ?? LogicalTreeHelper.GetParent(element))
        {
            if (element is TreeViewItem or ListBoxItem
                && element is FrameworkElement { DataContext: FileTreeNodeViewModel row })
            {
                return row;
            }
        }

        return null;
    }

    private void FilesTree_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        KeysTookFilesRow(sender, e, FilesSidebarViewModel.KeysRowList.Tree);

    private void FilterResultsList_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        KeysTookFilesRow(sender, e, FilesSidebarViewModel.KeysRowList.FilterResults);

    private void FilesDualPane_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        KeysTookFilesRow(sender, e, FilesSidebarViewModel.KeysRowList.DualPane);

    /// <summary>Plan 47 CB-46 (#1955; the owner's answer of 2026-12-24, "The
    /// one the keys are on (WB-6's two selections stay, the actions follow the
    /// keys)"): a row of the Files tree, the filter results or the dual pane
    /// taking the keys is the row they are on and were last on
    /// (<see cref="FilesSidebarViewModel.KeysTookRow"/>), recorded with its
    /// <paramref name="list"/>. The File actions take it while the keys are on
    /// it; an arrival chooses nothing. The tree itself taking the keys records
    /// nothing. Nothing is said, opened or selected.</summary>
    private void KeysTookFilesRow(object sender, KeyboardFocusChangedEventArgs e, FilesSidebarViewModel.KeysRowList list)
    {
        if (_viewModel.FileSidebar is { } sidebar
            && FilesRowAt(e.NewFocus as DependencyObject, (DependencyObject)sender) is { } row)
        {
            // Plan 47 CB-46 (#1955): the reader's own landing frees the Delete
            // key on the row it lands on.
            sidebar.KeysTookRow(row, list, readersOwn: SelectorFocus.IsForTheReader);
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): a press of the left or the right
    /// button on a row of the Files tree, the filter results or the dual pane,
    /// its expander among it, chooses that row, selected already or not
    /// (<see cref="FilesSidebarViewModel.ChooseRow"/>). A touch and a pen
    /// arrive as the left button. The middle button and the side buttons
    /// choose nothing. It marks nothing handled and moves no keys.</summary>
    private void APressOnAFilesRow(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is MouseButton.Left or MouseButton.Right
            && _viewModel.FileSidebar is { } sidebar
            && FilesRowAt(e.OriginalSource as DependencyObject, (DependencyObject)sender) is { } row)
        {
            sidebar.ChooseRow(row);
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): there so
    /// the File actions' states are right when a button takes the keys. With
    /// the keys on a row the actions took that row; on the button they take
    /// the chosen row, and no other route asks again (a date group's header
    /// would leave Unpin All off for the chosen file). It records nothing and
    /// only asks the states again.</summary>
    private void FilesRows_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        _viewModel.FileSidebar?.KeysLeftAFilesRow();

    /// <summary>Plan 47 CB-46 (#1955): a Files tree row closed. WPF raises
    /// Collapsed after it moved a selection inside the row to the row, so the
    /// close no longer marks the next selection
    /// (<see cref="FilesSidebarViewModel.RowClosed"/>).</summary>
    private void FilesTree_RowCollapsed(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TreeViewItem { DataContext: FileTreeNodeViewModel row })
        {
            _viewModel.FileSidebar?.RowClosed(row);
        }
    }

    /// <summary>The container of <paramref name="row"/> among the rows of
    /// <paramref name="holder"/> and of its open rows; null when it has
    /// none.</summary>
    private static TreeViewItem? TreeRowOf(ItemsControl holder, FileTreeNodeViewModel row)
    {
        if (holder.ItemContainerGenerator.ContainerFromItem(row) is TreeViewItem found)
        {
            return found;
        }

        foreach (object item in holder.Items)
        {
            if (holder.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem { IsExpanded: true } open
                && TreeRowOf(open, row) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }

    /// <summary>Plan 47 CB-46 (#1955): the keys entering the editor end the
    /// chosen row and the row they were last on; the keys entering the right
    /// pane (its rail too) or the status bar end the row they were last on,
    /// and a chosen row that is the selection
    /// (<see cref="FilesSidebarViewModel.KeysLeftTheRows"/>). The menu bar, a
    /// sheet, the palette and the rest of the Files pane keep the row.</summary>
    private void KeysLeftTheFilesPane(object sender, KeyboardFocusChangedEventArgs e) =>
        _viewModel.FileSidebar?.KeysLeftTheRows(intoTheEditor: ReferenceEquals(sender, ContentPaneBorder));

    /// <summary>Plan 47 CB-35 (#1837): the Files filter's list, and the tree it swaps with,
    /// laid out in the operation that published them (<see cref="PublishedList"/>). The
    /// filter pushes no selection, so nothing scrolls.</summary>
    private void FileSidebar_FilterRowsPublished(object? sender, RowsPublishedEventArgs e) =>
        PublishedList.Settle(FilterResultsList);

    /// <summary>Restore keyboard focus to the files tree after a
    /// mutation's publication discarded the focused container (red
    /// team, a11y 2): WPF ejects focus to the WINDOW when the focused
    /// TreeViewItem unloads, leaving every tree-scoped chord dead. A
    /// modal surface or a real claim elsewhere (the editor, a sheet's
    /// own restore target) wins — window-root/null focus is the
    /// stranded state this repairs.</summary>
    /// <remarks>W7-7 PR 7 (#1252, R-9 over R-5), codex's merge-delta check
    /// (finding 1): a publication that REMOVED the selected row — a file
    /// deleted or moved outside Slate, published by a rescan — lands its keys
    /// at once, while WPF still counts them within the tree on the removed
    /// row: the new rows are laid out and the nearest surviving row takes
    /// them, unselected, in ONE focus change, before WPF's own re-evaluation
    /// can strand them on the window. The guarded restore below never takes
    /// keys already on a live row — the row a publication's selection took
    /// them to — so it cannot move them on to the first row.</remarks>
    private void FileSidebar_TreeSelectionRestored()
    {
        FilesSidebarViewModel.VanishedSelection? vanished = _observedFileSidebar?.TakeVanishedSelection();
        if (vanished is { RevealAsked: true })
        {
            // A newer Reveal's gesture ends the recording of an older one's hand-on
            // (Codex round 2 on 46-18a).
            EndRevealHandOnRecording();

            // Plan 47 CB-39: a Reveal's gesture records where the keys are;
            // nothing lands here. When the gesture's place is hidden (a narrow
            // window steps its pane aside to show Files), WPF hands its keys on
            // at Input priority and the guard lands them in the workspace
            // columns. That landing records where they went, on which tab, and
            // what they hold there (Codex round 10; the red team's minor 1 on
            // round 19), so a press the reader made in the same pass, ahead of
            // the hand-on or behind it, is never read as the hand-on (#1955,
            // CB-39's loop). The record waits for this pass only. It listens to
            // no input: the seal's admission is the window's only input route.
            IInputElement? gestureKeys = RevealKeys();
            object place = RevealPlaceOf(gestureKeys);
            var handoff = new System.Runtime.CompilerServices.StrongBox<object?>();
            if (gestureKeys is not null && place is (UIElement region, _, _))
            {
                var handOn = new RevealHandOn(
                    gestureKeys,
                    handedTo =>
                    {
                        if (!region.IsVisible)
                        {
                            handoff.Value = (handedTo, _viewModel.Workspace?.ActiveGroup.ActiveTab, HeldIn(handedTo).Held);
                        }
                    });
                _revealHandOn = handOn;
                _ = Dispatcher.InvokeAsync(
                    () =>
                    {
                        if (ReferenceEquals(_revealHandOn, handOn))
                        {
                            _revealHandOn = null;
                        }
                    },
                    DispatcherPriority.Background);
            }

            // What held the keys (a row's container, else the element itself):
            // while it stays in the window, shown and holding the same item,
            // another item in the place is the reader's move (the second merge
            // judge's minor 1; the red team's nit 1 on round 19).
            DependencyObject? holder = HeldIn(gestureKeys).Holder;
            vanished.Place = (place, handoff, holder is null ? null : new WeakReference<DependencyObject>(holder));
            return;
        }

        if (vanished is { LateReveal: true })
        {
            // Plan 47 CB-39: a Reveal seating after its gesture's own turn asks
            // where the keys may go; nothing lands here.
            vanished.Answer = AnswerLateReveal(vanished.GesturePlace);
            // Answered, the Reveal reads its hand-on no more (Codex round 2 on 46-18a).
            EndRevealHandOnRecording();
            return;
        }

        if (vanished is not null
            && OpenModalSurface is null
            && (vanished.Reveal || (vanished.Successor ? FilesTree.IsKeyboardFocusWithin : KeysOnARemovedFilesRow())))
        {
            FilesTree.UpdateLayout();
            // Plan 47 CB-46 (#1955): when the file the keys were on went, whatever
            // removed it, the row this landing puts them on holds the Delete key
            // back (FilesSidebarViewModel.TheDeleteKeyIsHeldBack).
            FileTreeNodeViewModel? survivor = vanished.Survivor;
            _ = LandHoldingTheDeleteKey(() => LandNearVanishedSelection(survivor));
            return;
        }

        // Plan 47 CB-39: the fallback waits for Input priority. A newer intent
        // the sidebar takes before then (a Reveal that seats first) owns the
        // keys, and this older restore takes nothing (Codex round 8).
        FilesSidebarViewModel? restoring = _observedFileSidebar;
        long restoringIntent = restoring?.NewestIntent ?? 0;
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                if (!ReferenceEquals(_observedFileSidebar, restoring)
                    || (restoring is not null && restoring.NewestIntent != restoringIntent))
                {
                    return;
                }

                if (OpenModalSurface is not null || !KeysStrandedFromFilesTree())
                {
                    return;
                }

                _ = LandOnFilesTree();
            },
            DispatcherPriority.Input);

        // The keys, or, when the window holds no keyboard focus (another app
        // active, a Win32 message box, the focus cleared), the element the
        // window gives them back to.
        IInputElement? RevealKeys() =>
            Keyboard.FocusedElement is { } keys and not Window ? keys : FocusManager.GetFocusedElement(this);

        // A place, not an element: the editor, note header, table, tree or list
        // holding the keys (else the element itself), what in it holds them, and
        // the active tab. A row or a button rebuilt in place is the same place;
        // another tab's note in the editor the tabs share is not.
        object RevealPlaceOf(IInputElement? keys)
        {
            (DependencyObject? region, _, object? held) = HeldIn(keys);
            return (region, held, _viewModel.Workspace?.ActiveGroup.ActiveTab);
        }

        // The region holding the keys, the element that holds them in it (a
        // row's container, else the keys' own element), and what that holds, as
        // a value a rebuild keeps: a row by its path or id, a header control by
        // its automation id, name and text, the editor by its document's version
        // and the caret's offset (the second merge judge's minor 1).
        (DependencyObject? Region, DependencyObject? Holder, object? Held) HeldIn(IInputElement? keys)
        {
            DependencyObject? region = keys as DependencyObject;
            DependencyObject? row = null;
            for (DependencyObject? up = region;
                up is not null;
                up = up is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(up) : LogicalTreeHelper.GetParent(up))
            {
                if (row is null && up is TreeViewItem or ListBoxItem or DataGridRow)
                {
                    row = up;
                }

                if (up is NoteHeaderView or ICSharpCode.AvalonEdit.Editing.TextArea or DataGrid or TreeView or ListBox)
                {
                    region = up;
                    break;
                }
            }

            object? held = region switch
            {
                ICSharpCode.AvalonEdit.Editing.TextArea area => (area.Document, area.Document?.Version, area.Caret.Offset),
                NoteHeaderView when keys is FrameworkElement control => (
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control),
                    System.Windows.Automation.AutomationProperties.GetName(control),
                    (control as ContentControl)?.Content switch { TextBlock block => block.Text, var content => content as string }),
                _ => row switch
                {
                    DataGridRow { Item: GraphTableRow graphRow } => graphRow.StableKey,
                    DataGridRow gridRow => gridRow.Item,
                    FrameworkElement { DataContext: FileTreeNodeViewModel node } => node.Path,
                    FrameworkElement { DataContext: SlateWindows.Graph.ConnectionsRowViewModel connection } => connection.Id,
                    FrameworkElement other => other.DataContext,
                    _ => null,
                },
            };
            return (region, row ?? keys as DependencyObject, held);
        }

        // Whether the keys are in the gesture's place: its region, its tab when
        // asked, and the item in it while the gesture's holder still holds that
        // item. A holder rebuilt away, hidden or bound to another item (a
        // republish, a header stop that gave way, a rename's publication)
        // moved the keys itself, and the region decides.
        static bool SamePlace(object now, object? recorded, bool withTab, bool withHeld) =>
            now is (var region, var held, var tab) && recorded is (var gestureRegion, var gestureHeld, var gestureTab)
                ? Equals(region, gestureRegion) && (!withHeld || Equals(held, gestureHeld)) && (!withTab || Equals(tab, gestureTab))
                : Equals(now, recorded);

        // Where a late Reveal may put the keys. Under a modal surface or loop,
        // the wait ends: the surface owns the keys, and the Files commands keep
        // acting on the reader's own row (the red team's item 3). With Files
        // hidden, nothing can land: the row is selected silently, whatever
        // holds the keys. In the Files tree, they are taken only on the item
        // the gesture left them on; keys that came into the tree since are the
        // reader's, and the wait ends (the second merge judge's minor 2). In
        // the pane's fields, lists or buttons (a
        // rename, a filter), they are the reader's own work there: the wait
        // ends. Stranded (on nothing, the window, or an element gone from it),
        // they are taken. With the gesture's own place gone from view on the
        // same tab (a narrow window stepped its pane aside to show Files) and
        // the keys still on the item WPF's handoff put them on, they are taken
        // as stranded keys are (the red team's item 2); keys the reader moved
        // on from there, or worked with there, are the reader's (Codex round
        // 10; the red team's minor 1 on round 19). Still in the gesture's
        // place, on the item it left them on, they are taken;
        // anywhere else, the row is selected silently.
        FilesSidebarViewModel.LateRevealAnswer AnswerLateReveal(object? gesturePlace)
        {
            if (OpenModalSurface is not null || _modalLoops.IsModalLoopActive)
            {
                return FilesSidebarViewModel.LateRevealAnswer.End;
            }

            if (!FilesPaneBorder.IsVisible)
            {
                return FilesSidebarViewModel.LateRevealAnswer.SelectSilently;
            }

            IInputElement? keys = RevealKeys();
            object? recorded = gesturePlace is (var inner, System.Runtime.CompilerServices.IStrongBox, _) ? inner : gesturePlace;
            bool heldKept = gesturePlace is (_, System.Runtime.CompilerServices.IStrongBox, WeakReference<DependencyObject> holderAt)
                && holderAt.TryGetTarget(out DependencyObject? holder)
                && holder is Visual live
                && PresentationSource.FromVisual(live) is not null
                && live is UIElement { IsVisible: true }
                && (holder is not (TreeViewItem or ListBoxItem or DataGridRow)
                    || (recorded is (_, var gestureHeld, _) && Equals(HeldIn(holder as IInputElement).Held, gestureHeld)));
            if (keys is Visual inTree && (ReferenceEquals(inTree, FilesTree) || FilesTree.IsAncestorOf(inTree)))
            {
                // The tree is one for every tab. A silent select here would move
                // WPF's focus to the selected row, so keys that came into the tree
                // since the gesture end it (the second merge judge's minor 2).
                return SamePlace(RevealPlaceOf(keys), recorded, withTab: false, withHeld: heldKept)
                    ? FilesSidebarViewModel.LateRevealAnswer.Land
                    : FilesSidebarViewModel.LateRevealAnswer.End;
            }

            if (keys is Visual inPane && FilesPaneBorder.IsAncestorOf(inPane))
            {
                return FilesSidebarViewModel.LateRevealAnswer.End;
            }

            if (keys is null or Window || (keys is Visual gone && PresentationSource.FromVisual(gone) is null))
            {
                return FilesSidebarViewModel.LateRevealAnswer.Land;
            }

            if (gesturePlace is ((UIElement placeShown, _, var placeTab), System.Runtime.CompilerServices.IStrongBox { Value: (IInputElement handedKeys, var handedTab, var handedHeld) }, _)
                && !placeShown.IsVisible
                && ReferenceEquals(placeTab, _viewModel.Workspace?.ActiveGroup.ActiveTab)
                && ReferenceEquals(handedTab, placeTab)
                && ReferenceEquals(keys, handedKeys)
                && Equals(HeldIn(keys).Held, handedHeld))
            {
                return FilesSidebarViewModel.LateRevealAnswer.Land;
            }

            return SamePlace(RevealPlaceOf(keys), recorded, withTab: true, withHeld: heldKept)
                ? FilesSidebarViewModel.LateRevealAnswer.Land
                : FilesSidebarViewModel.LateRevealAnswer.SelectSilently;
        }
    }

    /// <summary>Plan 47 CB-39 (#1955, CB-39's loop): the keys a Reveal's gesture left on its
    /// place, and what records where they are handed on while that place is hidden. Set for
    /// the gesture's own pass; null otherwise.</summary>
    private RevealHandOn? _revealHandOn;

    /// <summary>The gesture's keys, and the record of their hand-on.</summary>
    private sealed record RevealHandOn(IInputElement From, Action<IInputElement> Record);

    /// <summary>Plan 47 CB-39 (#1955, CB-39's loop): the workspace columns' landing asks
    /// this before it places keys whose region went from view. When those keys are the
    /// ones a Reveal's gesture left on its place, the landing is their hand-on, where WPF's
    /// focus machinery completes it, and the answer is the recording of where the keys go:
    /// where the landing places them, and where a seat the landing holds for the tab (a
    /// reading view waiting for its projection, a canvas or a graph for its content) lands
    /// them later. Null for any other keys. A press the reader made in the same pass moves
    /// the keys after the landing, or took them off the hidden place before WPF's hand-on
    /// came; a move the reader makes out of a held seat's surface withdraws that seat; and
    /// the reader's own entry into that surface ends the recording (Codex round 1 on
    /// 46-18a). None of them is the hand-on.</summary>
    private RevealHandOnRecording? RevealHandOnRecorder()
    {
        if (_revealHandOn is not { } handOn || !ReferenceEquals(RegionFocusGuard.Holder, handOn.From))
        {
            return null;
        }

        _revealHandOn = null;
        EndRevealHandOnRecording();
        _revealHandOnRecording = new RevealHandOnRecording(
            handOn.Record,
            Dispatcher,
            () => _editorLandings.Held,
            ended =>
            {
                if (ReferenceEquals(_revealHandOnRecording, ended))
                {
                    _revealHandOnRecording = null;
                }
            });
        return _revealHandOnRecording;
    }

    /// <summary>The window's recording of a Reveal's hand-on while it records; null once it
    /// has ended, and before the first.</summary>
    private RevealHandOnRecording? _revealHandOnRecording;

    /// <summary>Plan 47 CB-39 (#1955; Codex round 2 on 46-18a): ends the recording of a
    /// Reveal's hand-on, if one still records: the Reveal it records was answered, a newer
    /// Reveal's gesture came, or the workspace it records on went.</summary>
    private void EndRevealHandOnRecording() => _revealHandOnRecording?.End();

    /// <summary>Plan 47 CB-39 (#1955; Codex rounds 1 and 2 on 46-18a): one Reveal's record
    /// of its hand-on, from the guard's landing to the seat that landing holds for the tab.
    /// Only a move the landing or the seat makes is recorded. While the seat waits, the
    /// reader can enter its surface: the window's slot keeps the seat for that first entry,
    /// and the seat then lands on keys already there, so the reader's own entry ends the
    /// recording and the seat records nothing over it. The recording ends with the landing
    /// when the landing holds no seat for the tab. Otherwise it ends when its seat lands, is
    /// refused, or is no longer held where it was asked, or when the window ends it. Ended,
    /// it keeps nothing it recorded with, watches nothing and leaves the window's
    /// slot.</summary>
    private sealed class RevealHandOnRecording
    {
        private readonly Dispatcher _dispatcher;
        private readonly Func<HeldEditorLanding?> _heldNow;
        private Action<IInputElement>? _record;
        private Action<RevealHandOnRecording>? _onEnded;
        private HeldEditorLanding? _seat;
        private IReadOnlyList<System.ComponentModel.INotifyPropertyChanged> _scope = [];
        private UIElement? _watched;
        private bool _seated;
        private bool _ended;

        internal RevealHandOnRecording(
            Action<IInputElement> record,
            Dispatcher dispatcher,
            Func<HeldEditorLanding?> heldNow,
            Action<RevealHandOnRecording> onEnded)
        {
            _record = record;
            _dispatcher = dispatcher;
            _heldNow = heldNow;
            _onEnded = onEnded;
            Seated = () =>
            {
                if (_ended)
                {
                    return;
                }

                _seated = true;
                Record();
                End();
            };
        }

        /// <summary>What the held seat runs once it has landed the keys.</summary>
        internal Action Seated { get; }

        /// <summary>Records where the keys are now, unless the recording ended.</summary>
        internal void Record()
        {
            if (_record is { } record && Keyboard.FocusedElement is { } handedTo and not Window)
            {
                record(handedTo);
            }
        }

        /// <summary>Watches <paramref name="seat"/>, which the landing holds for the tab,
        /// and <paramref name="scope"/>, which announces a change of its group or tab. The
        /// seat's surface is watched for the reader's own entry, unless there is no surface
        /// yet or the keys are already in it.</summary>
        internal void Watch(HeldEditorLanding seat, IReadOnlyList<System.ComponentModel.INotifyPropertyChanged> scope)
        {
            if (_ended)
            {
                return;
            }

            _seat = seat;
            _scope = scope;
            foreach (System.ComponentModel.INotifyPropertyChanged source in scope)
            {
                source.PropertyChanged += ScopeChanged;
            }

            if (seat.Target() is UIElement surface && !surface.IsKeyboardFocusWithin)
            {
                _watched = surface;
                surface.IsKeyboardFocusWithinChanged += KeysEntered;
            }
        }

        /// <summary>Ends the recording and its watch, lets go of what it recorded with, and
        /// leaves the window's slot.</summary>
        internal void End()
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            _record = null;
            _seat = null;
            foreach (System.ComponentModel.INotifyPropertyChanged source in _scope)
            {
                source.PropertyChanged -= ScopeChanged;
            }

            _scope = [];
            if (_watched is { } watched)
            {
                watched.IsKeyboardFocusWithinChanged -= KeysEntered;
                _watched = null;
            }

            Action<RevealHandOnRecording>? onEnded = _onEnded;
            _onEnded = null;
            onEnded?.Invoke(this);
        }

        // The window's slot withdraws a seat whose group or tab is no longer the active one
        // (a tab switched or closed). A seat the slot no longer holds, by any route, or no
        // longer where it was asked, lands nothing for this recording.
        private void ScopeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_seat is { } seat && (!ReferenceEquals(_heldNow(), seat) || !seat.StillWhereAsked()))
            {
                End();
            }
        }

        private void KeysEntered(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is not true)
            {
                return;
            }

            // A reading view lets go of its seat before it moves the keys in, so keys that
            // enter it while it still holds the seat are the reader's.
            if (sender is Reading.ReadingSurface { IsFocusLandingPending: true })
            {
                End();
                return;
            }

            // A canvas or graph seat moves the keys and then completes its landing, which
            // runs Seated in the same turn. An entry that no seat follows in its turn is the
            // reader's.
            _ = _dispatcher.InvokeAsync(
                () =>
                {
                    if (!_seated)
                    {
                        End();
                    }
                },
                DispatcherPriority.Send);
        }
    }

    /// <summary>The F2 arm, shared by the chord and the create
    /// hand-off: expander open, focus in the name field, stem
    /// selected; focus refusal falls back to the tree.</summary>
    private void ArmSidebarRename()
    {
        // The hand-off arrives at ASYNC tree publication (red team,
        // a11y 3): if a modal surface opened between the create and
        // its publication, grabbing the name field would pull focus
        // out from behind the scrim and kill the sheet's Esc. The
        // surface that owns the moment owns the focus story.
        if (OpenModalSurface is not null)
        {
            return;
        }

        RevealFilesSidebar();
        SidebarFileActionsExpander.IsExpanded = true;
        // Plan 47 CB-39: the name field's focus waits for Input priority. A
        // newer intent the sidebar takes before then (a Reveal that lands
        // first) owns the keys, and this older rename takes nothing.
        FilesSidebarViewModel? sidebar = _observedFileSidebar;
        // Arming the rename is itself the reader's newer gesture: a Reveal
        // still waiting ends (the red team's M3).
        sidebar?.RenameArmed();
        long intent = sidebar?.NewestIntent ?? 0;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (sidebar is not null && sidebar.NewestIntent != intent)
            {
                return;
            }

            // A modal loop that started after the arm owns the keys (the red
            // team's item 4).
            if (_modalLoops.IsModalLoopActive)
            {
                return;
            }

            // So does a modal surface opened after the arm (plan 47 CB-46,
            // #1988, red team finding 1: a citation summary answered at the
            // end of the open whose unsaved prompt the arm waited out). Its
            // landing put the keys in it and queued nothing, and nothing
            // else refuses this focus: the shell under a sheet is not
            // disabled, so the name field would take the keys out of the
            // surface and leave its Esc dead.
            if (OpenModalSurface is not null)
            {
                return;
            }

            if (SidebarMutationNameTextBox.Focus())
            {
                SelectSidebarRenameText();
            }
            else
            {
                _ = LandOnFilesTree();
            }
        }, DispatcherPriority.Input);
    }

    private void ObserveWorkspace(WorkspaceViewModel? workspace)
    {
        if (ReferenceEquals(_observedWorkspace, workspace))
        {
            return;
        }

        // Plan 47 CB-39 (#1955; Codex round 2 on 46-18a): a Reveal's hand-on is recorded on
        // the workspace shown, and ends when that workspace goes, to another or with the
        // window.
        EndRevealHandOnRecording();

        if (_observedWorkspace is not null)
        {
            _observedWorkspace.EditorPaneFocusRequested -= Workspace_EditorPaneFocusRequested;
            _observedWorkspace.OpenAnswered -= Workspace_OpenAnswered;
            _observedWorkspace.KeysAreInTabGroup = null;
            _observedWorkspace.CanvasNodeLandingRequested -= Workspace_CanvasNodeLandingRequested;
            _observedWorkspace.PropertyChanged -= Workspace_CanvasSheetChanged;
            _observedWorkspace.PropertyChanged -= ModalSource_PropertyChanged;
            _observedWorkspace.PropertyChanged -= Workspace_MoveToMayBeOnTopAgain;
            _observedWorkspace.PropertyChanged -= Workspace_CanvasPickerOpened;
            UnwireWorkspaceProperties(_observedWorkspace);
            UnwireWorkspaceCitations(_observedWorkspace);
            UnwireWorkspaceBases(_observedWorkspace);
            UnwireWorkspaceTemplates(_observedWorkspace);
            UnwireWorkspaceGraph(_observedWorkspace);
        }

        _observedWorkspace = workspace;
        // CB-35: the picker sheet observed is the shown workspace's, or none.
        ObserveCanvasPicker(workspace?.CanvasCardPickerSheet);
        if (workspace is not null)
        {
            // DS-14: a pane that steps aside with the keys in it says so.
            workspace.KeysAreInPane = pane =>
                (pane == ShellSidebar.Files ? (UIElement)FilesPaneBorder : RightPaneBorder).IsKeyboardFocusWithin;
            // Plan 47 CB-46 (#2249): a reader's tab close lands the keys only from their pane.
            workspace.KeysAreInTabGroup = KeysAreInTabGroup;
            workspace.WorkspaceRowWidth = ((FrameworkElement)WorkspaceColumns.Parent).ActualWidth;
            workspace.IsChoosingLeafByArrow = () => _railArrow;
            workspace.EditorPaneFocusRequested += Workspace_EditorPaneFocusRequested;
            workspace.OpenAnswered += Workspace_OpenAnswered;
            workspace.CanvasNodeLandingRequested += Workspace_CanvasNodeLandingRequested;
            workspace.PropertyChanged += Workspace_CanvasSheetChanged;
            workspace.PropertyChanged += ModalSource_PropertyChanged;
            // #2053: after ModalSource_PropertyChanged, so a canvas sheet closing over Move To
            // has landed Move To before the sidebar hears it is on top again.
            workspace.PropertyChanged += Workspace_MoveToMayBeOnTopAgain;
            // #1275: the workspace's message boxes are owned by the shell,
            // so they disable it — the signal the modal-loop monitor reads —
            // even when the shell is not the active window.
            workspace.HistoryAlert = (title, message) =>
                WorkspaceViewModel.ShowHistoryAlert(this, title, message);
            WireWorkspaceProperties(workspace);
            WireWorkspaceCitations(workspace);
            WireWorkspaceBases(workspace);
            WireWorkspaceTemplates(workspace);
            WireWorkspaceGraph(workspace);
            // CB-35: subscribed once the notification that showed this workspace has ended, so
            // it runs after ModalSource_PropertyChanged, every other observer and WPF's own
            // binding listener on the workspace, whose triggers turn the main menu off for a
            // sheet in it: a canvas picker's opening is laid out as its true last step.
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(_observedWorkspace, workspace))
                {
                    workspace.PropertyChanged -= Workspace_CanvasPickerOpened;
                    workspace.PropertyChanged += Workspace_CanvasPickerOpened;
                }
            });
        }
    }

    /// <summary>Plan 47 CB-35 (#1837): the picker sheet's rows laid out in the keystroke that
    /// filters them, and the row a filter chose shown there (<see cref="PublishedList"/>),
    /// from the sheet that shows; one that goes is let go.</summary>
    private void ObserveCanvasPicker(Canvas.ICanvasPickerSheet? picker)
    {
        if (ReferenceEquals(_observedCanvasPicker, picker))
        {
            return;
        }

        if (_observedCanvasPicker is not null)
        {
            _observedCanvasPicker.RowsPublished -= CanvasPicker_RowsPublished;
        }

        _observedCanvasPicker = picker;
        if (picker is not null)
        {
            picker.RowsPublished += CanvasPicker_RowsPublished;
        }
    }

    /// <summary>#2233: what a pick from <paramref name="picker"/> takes: the highlighted card's
    /// id, or the highlighted file's value.</summary>
    private static string? HighlightedPick(Canvas.ICanvasPickerSheet? picker) => picker switch
    {
        Canvas.CanvasCardPickerViewModel card => card.SelectedRow?.NodeId,
        Canvas.CanvasVaultFilePickerViewModel file => file.SelectedRow?.Value,
        _ => null,
    };

    /// <summary>#2233: what a submit of <paramref name="prompt"/> reads: its text, and its
    /// chosen row's value. The row's name counts only for a row with no value, such as
    /// Cancel: a republish rebuilds the marks list's rows, and a card's name with its text,
    /// under a reader who has not moved.</summary>
    private static (string? Draft, string? Value, string? Name) PromptAnswer(Canvas.CanvasPromptViewModel? prompt) =>
        (prompt?.Draft, prompt?.SelectedChoice?.Value, prompt?.SelectedChoice is { Value: null } choice ? choice.Name : null);

    private void CanvasPicker_RowsPublished(object? sender, RowsPublishedEventArgs e) =>
        PublishedList.Published(CanvasCardPickerRows, e, sender switch
        {
            Canvas.CanvasCardPickerViewModel card => card.SelectedRow,
            Canvas.CanvasVaultFilePickerViewModel file => file.SelectedRow,
            _ => null,
        });

    /// <summary>Plan 47 CB-35 (#1837): a canvas picker's opening laid out as its last step. Its
    /// landing lays the sheet out as it lands (<see cref="Workspace_CanvasSheetChanged"/>), but
    /// <see cref="ModalSource_PropertyChanged"/> runs after it and shows the menu and status
    /// scrims, and the opening's call ends with this notification. Its rows publish later,
    /// through <see cref="CanvasPicker_RowsPublished"/>.</summary>
    private void Workspace_CanvasPickerOpened(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceViewModel.CanvasCardPickerSheet)
            && sender is WorkspaceViewModel { CanvasCardPickerSheet: not null })
        {
            PublishedList.Settle(CanvasCardPickerRows);
        }
    }

    /// <summary>§G2 TG2-1 (G2-4, IG2-45): the ONE focus-delivery seam for
    /// the canvas sheets — a prompt or picker that just became current
    /// (opened, or swapped in by a staged prompt's Advanced) takes
    /// keyboard focus on its first focusable, after layout, on the
    /// dispatcher: the text field when the sheet has one, else its rows,
    /// else its one button. A sheet that stops being current delivers
    /// nothing; the modal machinery's own focus return stands.</summary>
    private void Workspace_CanvasSheetChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not WorkspaceViewModel workspace)
        {
            return;
        }
        if (e.PropertyName == nameof(WorkspaceViewModel.CanvasCardPickerSheet))
        {
            ObserveCanvasPicker(workspace.CanvasCardPickerSheet);
        }

        if (e.PropertyName == nameof(WorkspaceViewModel.CanvasPromptSheet)
            && workspace.CanvasPromptSheet is { } prompt)
        {
            LandInOpeningSurface(
                ModalSurface.CanvasPrompt,
                CanvasPromptOverlay,
                null,
                LandCanvasPromptSheet,
                () => ReferenceEquals(_viewModel.Workspace?.CanvasPromptSheet, prompt));
        }
        else if (e.PropertyName == nameof(WorkspaceViewModel.CanvasCardPickerSheet)
            && workspace.CanvasCardPickerSheet is { } picker)
        {
            LandInOpeningSurface(
                ModalSurface.CanvasCardPicker,
                CanvasCardPickerOverlay,
                CanvasCardPickerFilterBox,
                () => TryFocus(CanvasCardPickerFilterBox),
                () => ReferenceEquals(_viewModel.Workspace?.CanvasCardPickerSheet, picker));
        }
        else if (e.PropertyName == nameof(WorkspaceViewModel.CanvasCardEditorSheet)
            && workspace.CanvasCardEditorSheet is { } cardEditor)
        {
            // #1666: the card editor's text, editing or inspecting. One that opens
            // beneath another surface (a new card's editor arriving after Settings
            // opened) waits, and lands once it is the topmost.
            LandInOpeningSurface(
                ModalSurface.CanvasCardEditor,
                CanvasCardEditorOverlay,
                CanvasCardEditorTextBox,
                () => TryFocus(CanvasCardEditorTextBox),
                () => ReferenceEquals(_viewModel.Workspace?.CanvasCardEditorSheet, cardEditor));
        }
    }

    /// <summary>#1666: whether a card editor that opened beneath another surface still
    /// waits to take the keys (<see cref="LandInOpeningSurface"/>).</summary>
    internal bool CardEditorAwaitingKeysForTests =>
        _openingLandings.TryGetValue(ModalSurface.CanvasCardEditor, out OpeningLanding? opening)
        && opening.Awaiting
        && opening.StillOpen();

    /// <summary>The canvas prompt's landing: its draft with what it holds selected, else the
    /// selected choice's row, never the bare list (R-5, #1247). Never Clear All Marks, which
    /// is no landing (its press clears every mark; plan 47 CB-17b): with no row to take the
    /// keys, the sheet holds them while it is open (<see cref="LandInOpeningSurface"/>).</summary>
    private bool LandCanvasPromptSheet()
    {
        if (_viewModel.Workspace?.CanvasPromptSheet is null)
        {
            return false;
        }

        if (CanvasPromptDraftBox.IsVisible)
        {
            if (TryFocus(CanvasPromptDraftBox))
            {
                CanvasPromptDraftBox.SelectAll();
                return true;
            }

            return false;
        }

        return CanvasPromptChoicesList.IsVisible
            && CanvasPromptChoicesList.Focusable
            && SelectorFocus.FocusFirstOrSelectedItem(CanvasPromptChoicesList);
    }

    /// <summary>The editor's and the boundaries' deferred focus requests,
    /// arbitrated so the LAST one raised lands whatever their priorities
    /// (W6-2 PR B2, IPC-2).</summary>
    private readonly FocusRequestArbiter _focusRequests = new();

    private void Workspace_EditorPaneFocusRequested(
        object? sender,
        WorkspaceGroupViewModel group)
    {
        // W7-7 PR 8 (R-10): a newer editor landing is coming, so the one the
        // window holds (the ring's, or an earlier route's) is withdrawn NOW,
        // before its content can arrive ahead of the queued landing and seat
        // focus where the reader no longer is.
        _ = _editorLandings.Withdraw();
        // OD-12's one entry: the funnel asks, and the queued landing creates
        // the request (canvas and graph included, contract A14's instruction)
        // under the window's slot. A later focus request that supersedes it in
        // the arbiter leaves no request behind to seat the tab later.
        // Plan 47 CB-39: the sidebar's newest landing when this landing is
        // queued. A seat that lands the keys before it runs is where the reader
        // is now (a Reveal that landed on its row and opened its note as a
        // selection, which queues no landing of its own), and this landing gives
        // way to it. A silent seat, an open or a filter change moves no keys and
        // leaves it to run (the red team's item 7). When the window observes
        // another sidebar by then, the landing runs as before.
        FilesSidebarViewModel? sidebar = _observedFileSidebar;
        long landing = sidebar?.NewestLanding ?? 0;
        // Plan 47 CB-46 (#2249; the red team's sweep on 46-89): a tab close's landing. WPF runs
        // the keys and clicks the reader makes meanwhile before it, so it re-reads where the keys
        // are at its turn, as the strip's landing does: keys taken out of the pane (an F6, a
        // click in another pane) stay there.
        bool afterAClose = sender is WorkspaceViewModel { LandingFollowsAClose: true };
        _ = _focusRequests.Post(
            Dispatcher,
            DispatcherPriority.Input,
            () =>
            {
                if (sidebar is not null
                    && ReferenceEquals(_observedFileSidebar, sidebar)
                    && sidebar.NewestLanding != landing)
                {
                    return;
                }

                if (afterAClose && KeysAreInTabGroup(group) == false)
                {
                    return;
                }

                LandEditorForRoute(group, onLanded: null);
            });
    }

    /// <summary>R-10 (OD-12's one entry): a canvas jump asks to land the editor
    /// on the card the reader chose (the marks list's Enter, IG-39) — in the
    /// turn that closed the sheet, so no input the reader queued behind the
    /// Enter runs first (codex PR 8 round 9). The ask is still checked: it
    /// lands only while its tab is the active tab of the active group, on the
    /// same document — otherwise it is stale and lands nothing, and withdraws
    /// nothing. A live ask supersedes the landing the window holds and goes
    /// through the one entry (which creates nothing under a modal surface),
    /// silently: its outcomes are the landing's own (IG-41).</summary>
    private void Workspace_CanvasNodeLandingRequested(object? sender, CanvasNodeLandingIntent intent)
    {
        if (_viewModel.Workspace is not WorkspaceViewModel workspace
            || !ReferenceEquals(workspace.ActiveGroup.ActiveTab, intent.Tab)
            || !ReferenceEquals(intent.Tab.Canvas, intent.Document))
        {
            return;
        }

        _ = _editorLandings.Withdraw();
        _ = FocusEditorPane(
            workspace.ActiveGroup, onLanded: null, onRefused: static () => { }, forTheRing: false, canvasNode: intent.NodeId);
    }

    private void ObserveQuickSwitcher(QuickSwitcherViewModel? switcher)
    {
        if (ReferenceEquals(_observedQuickSwitcher, switcher))
        {
            return;
        }

        if (_observedQuickSwitcher is not null)
        {
            _observedQuickSwitcher.PropertyChanged -= QuickSwitcher_PropertyChanged;
            _observedQuickSwitcher.PropertyChanged -= ModalSource_PropertyChanged;
            _observedQuickSwitcher.OpenRequested -= QuickSwitcher_OpenRequested;
            _observedQuickSwitcher.RowsPublished -= QuickSwitcher_RowsPublished;
        }

        _observedQuickSwitcher = switcher;
        // Plan 47 CB-46 (#2092): a close whose Dismissed cannot reach the window once its
        // switcher is unobserved leaves no record.
        _quickOpenCloses.Clear();
        if (switcher is not null)
        {
            switcher.PropertyChanged += QuickSwitcher_PropertyChanged;
            switcher.PropertyChanged += ModalSource_PropertyChanged;
            switcher.OpenRequested += QuickSwitcher_OpenRequested;
            switcher.RowsPublished += QuickSwitcher_RowsPublished;
        }
    }

    /// <summary>Plan 47 CB-35 (#1837): Quick Open's results laid out in the operation that
    /// published them, and the row a rank chose shown there: a silent re-rank re-seats the
    /// reader's path on a fresh row, which the list would otherwise leave unrealized
    /// (<see cref="PublishedList"/>).</summary>
    private void QuickSwitcher_RowsPublished(object? sender, RowsPublishedEventArgs e) =>
        PublishedList.Published(QuickSwitcherResultsList, e, (sender as QuickSwitcherViewModel)?.SelectedRow);

    private void QuickSwitcher_PropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(QuickSwitcherViewModel.IsOpen)
            && _observedQuickSwitcher?.IsOpen == true)
        {
            // Codex round 4 (#742): the pickers are mutually exclusive.
            // Quick Open paints BELOW the search overlay, so a
            // palette-invoked Quick Open under an open search left focus
            // in a hidden text box — typing edited an invisible query
            // while arrows and Escape operated search. Search opening
            // already dismisses Quick Open (DecideSearchOpen); this is
            // the symmetric half. The pre-SEARCH focus is adopted as the
            // switcher's return target so its eventual restore lands on
            // the element from before either picker, not on the
            // now-collapsed search box.
            if (_viewModel.Search.IsOpen)
            {
                IInputElement? preSearch = ConsumePreSearchFocus();
                // Supersede, not Close (red team after round 11): the
                // scope survives alongside the query, so Ctrl+Shift+F
                // after the switcher restores a tag-scoped overlay as
                // that tag's listing, not as an idle vault-wide field.
                _viewModel.Search.Supersede();
                _focusBeforeSwitcher = preSearch;
            }

            _focusBeforeSwitcher ??= Keyboard.FocusedElement;
            // #1690: in the same turn, with a queued fallback only for a
            // field not yet able to take the keys (LandInOpeningSurface).
            LandInOpeningSurface(
                ModalSurface.QuickOpen,
                QuickSwitcherOverlay,
                QuickSwitcherSearchTextBox,
                () => LandOnField(QuickSwitcherSearchTextBox),
                () => _observedQuickSwitcher?.IsOpen == true);
        }
        else if (eventArgs.PropertyName == nameof(QuickSwitcherViewModel.IsOpen))
        {
            // Plan 47 CB-46 (#2092): the session's close, its own until its Dismissed: the
            // element that held the keys before it opened, the Files sidebar's newest intent,
            // read before a commit asks for its open, so it holds no intent taken while that
            // open's unsaved prompt saves, and the close's number among the closes.
            _quickOpenCloses.Push(new QuickOpenClose(ConsumePreSwitcherFocus(), _observedFileSidebar, _observedFileSidebar?.NewestIntent ?? 0, ++_quickOpenClosesCounted));
        }
    }

    private void QuickSwitcher_OpenRequested(
        object? sender,
        (string Path, WorkspaceOpenTarget Target) request)
    {
        if (_quickOpenCloses.TryPeek(out QuickOpenClose? close))
        {
            close.Committed = true;
        }
    }

    /// <summary>Plan 47 CB-46 (#2092): how an open the workspace was asked for ended, kept on
    /// the newest Quick Open close. An open asked inside another's unsaved prompt is answered
    /// before it, and a session closed inside that prompt is dismissed before it, so a
    /// commit's own answer is the last its close keeps.</summary>
    private void Workspace_OpenAnswered(object? sender, (string Path, bool Opened) answer)
    {
        if (_quickOpenCloses.TryPeek(out QuickOpenClose? close))
        {
            close.Opened = answer.Opened;
        }
    }

    private void ViewModel_QuickSwitcherDismissed(object? sender, EventArgs e) =>
        RestoreFocusAfterQuickOpen();

    /// <summary>
    /// Hands Quick Open's captured pre-open focus to a caller that is
    /// closing the switcher on its own initiative (the supersession
    /// paths), clearing it here so the ordinary dismissal restore runs
    /// inert instead of racing the caller — the
    /// <c>ConsumePreSearchFocus</c> twin.
    /// </summary>
    internal IInputElement? ConsumePreSwitcherFocus()
    {
        IInputElement? previous = _focusBeforeSwitcher;
        _focusBeforeSwitcher = null;
        return previous;
    }

    /// <summary>
    /// The Quick Open twin of <c>AdoptPaletteFocusIntoSearch</c>
    /// (codex round 6): a palette-invoked Quick Open captures the
    /// PALETTE's box as its return target — P9 focuses that box at
    /// invoke time — and it is collapsed by the time the switcher
    /// closes. The palette's own pre-open token is the true lineage.
    /// </summary>
    internal void AdoptPaletteFocusIntoQuickOpen(
        IInputElement? paletteFocusBefore,
        Func<DependencyObject, bool> isInsidePaletteOverlay)
    {
        if (_viewModel.QuickSwitcher?.IsOpen == true
            && _focusBeforeSwitcher is DependencyObject captured
            && isInsidePaletteOverlay(captured))
        {
            _focusBeforeSwitcher = paletteFocusBefore;
        }
    }

    /// <summary>
    /// The return token for a PRESENTING sheet (red team after codex
    /// round 11). Captured at presentation time, a picker may still be
    /// open and focused — the deferred continuations land before the
    /// lifecycle's observer closes it — so a raw
    /// <c>Keyboard.FocusedElement</c> is the about-to-collapse overlay
    /// box and the sheet's eventual restore misses into a fallback.
    /// The picker's own captured pre-open token IS the true lineage;
    /// consuming it also leaves the picker's dismissal restore inert.
    /// At most one picker can be open (invariant 6), so at most one
    /// consume returns a token.
    /// </summary>
    internal IInputElement? CapturePreSheetFocus() =>
        ConsumePreSearchFocus()
            ?? ConsumePreSwitcherFocus()
            ?? ConsumePrePaletteFocus()
            ?? Keyboard.FocusedElement;

    /// <summary>Plan 47 CB-46 (#2092): a Quick Open session's close, kept until its own
    /// Dismissed. <c>Token</c> held the keys before the session opened, <c>Intent</c> is
    /// <c>Sidebar</c>'s newest intent at the close, and <c>Number</c> counts the close among
    /// the closes. <c>Committed</c> and <c>Opened</c> say whether it committed and how its
    /// open was answered.</summary>
    private sealed record QuickOpenClose(IInputElement? Token, FilesSidebarViewModel? Sidebar, long Intent, int Number)
    {
        public bool Committed { get; set; }

        public bool? Opened { get; set; }
    }

    /// <summary>
    /// The Quick Open dismissal restore. Red team after codex round
    /// 11: this restore previously lived anonymous inside the
    /// Dismissed handler, where the invariant-4 census could not
    /// discover it, and it carried neither the topmost-search rule nor
    /// any stand-down — a sheet landing over an open Quick Open (the
    /// deferred-presentation window) had focus stolen straight back
    /// out from behind its scrim, leaving the sheet's Escape dead
    /// until a click.
    /// </summary>
    private void RestoreFocusAfterQuickOpen()
    {
        // Plan 47 CB-46 (#2092): this Dismissed's own close, the newest: a session that
        // opened and closed while this one's commit pumped is dismissed before it.
        _ = _quickOpenCloses.TryPop(out QuickOpenClose? close);
        bool committed = close?.Committed == true;
        // The Files sidebar's newest intent, as Move To's return reads it (CB-39). A
        // committed open is asked and answered before this. One that opened took its own
        // intent at its answer, unless a gesture came during its unsaved prompt, and its
        // own editor landing is queued after any such gesture: the number is read here,
        // with that intent in it. Otherwise it is the one read at the close: a refused open
        // took none, so every intent taken since is the reader's.
        FilesSidebarViewModel? sidebar = _observedFileSidebar;
        long closeIntent = close is not null
            && ReferenceEquals(close.Sidebar, sidebar)
            && (!committed || close.Opened == false)
                ? close.Intent
                : sidebar?.NewestIntent ?? 0;
        _ = Dispatcher.InvokeAsync(() =>
        {
            // The shared topmost-search rule first (invariant 4) —
            // when Ctrl+Shift+F superseded the switcher, this hands
            // focus straight to the search box instead of flashing the
            // editor. Then the supersession stand-down: any OTHER open
            // surface owns the moment (its own grab is queued or has
            // landed), so restoring here would either steal focus from
            // behind a scrim or flash-and-announce the editor
            // mid-handoff.
            if (TryFocusSearchIfTopmost())
            {
                return;
            }

            if (OpenModalSurface is not null)
            {
                return;
            }

            // Plan 47 CB-46 (#2092): a newer intent taken since the close that holds the
            // keys outside Quick Open (a Reveal in File Tree that landed on its row, the
            // reader's own selection) is where the reader is now, and the return gives
            // way, the committed open's editor landing as well as the token's. One that
            // moved no keys does not. A Quick Open session closed after this one has its own
            // return, and this one gives way to it as well.
            if (close?.Number < _quickOpenClosesCounted || ANewerIntentHoldsTheKeys(sidebar, closeIntent, QuickSwitcherOverlay))
            {
                return;
            }

            if (committed)
            {
                if (_viewModel.Workspace is WorkspaceViewModel workspace)
                {
                    LandEditorForRoute(workspace.ActiveGroup, onLanded: null);
                }
            }
            else if (LandToken(close?.Token))
            {
            }
            else
            {
                FocusActiveEditorPane();
            }
        }, DispatcherPriority.Input);
    }

    private void ViewModel_WorkspaceFocusBoundaryRequested(
        object? sender,
        WorkspaceFocusBoundary boundary)
    {
        _ = _focusRequests.Post(Dispatcher, DispatcherPriority.Normal, () =>
        {
            // #2093: a sheet, an overlay or a box that opened while this waited owns the keys.
            if (BoundaryLandingStandsDown())
            {
                return;
            }

            if (boundary == WorkspaceFocusBoundary.Files)
            {
                WorkspaceColumns.UpdateLayout();
                // Plan 47 CB-46 (#1955): Ctrl+Alt+Left into the Files pane is the
                // reader's own landing, so a row it lands on takes the Delete key.
                _ = SelectorFocus.ForTheReader(LandOnFilesTree);
            }
            else if (_viewModel.Workspace is WorkspaceViewModel workspace
                && workspace.ConnectionsLeafIsActive()
                && ConnectionsLeafSurface.FocusAnchor())
            {
                // W6-2 PR B (rule C, Term 9): with the Connections leaf
                // active the boundary lands on the leaf's anchor — the tree
                // when it has rows, the state element otherwise — so the
                // entry line speaks and the reader is IN the leaf, not on
                // the rail.
            }
            else if (_viewModel.Workspace is WorkspaceViewModel inspected
                && inspected.IsGraphInspectorShown)
            {
                // W6-2 PR E (Term I5; E-D1): with the inspector the shown
                // leaf the boundary lands on the pane's first stop — the
                // name field — so a reader who toggled is IN the pane. The
                // leaf's host becomes visible through a data trigger whose
                // EFFECTIVE visibility lands after the layout pass, so the
                // first stop is asked for after it — through the arbiter, so
                // a later request supersedes it, and re-reading the shown
                // state, since a hide raises no request (IPI-1-1: a stale
                // callback must not move the keys); a pane whose controls are
                // disabled (Term I7) falls through to the rail.
                _ = _focusRequests.Post(Dispatcher, DispatcherPriority.Background, () =>
                {
                    if (BoundaryLandingStandsDown())
                    {
                        return;
                    }

                    Graph.GraphInspectorView.LandBoundary(
                        _viewModel.Workspace is WorkspaceViewModel current && current.IsGraphInspectorShown,
                        GraphInspectorSurface.FocusFirstStop,
                        () => _ = LandOnRail());
                });
            }
            else if (boundary == WorkspaceFocusBoundary.RightPaneEdge)
            {
                // Ctrl+Alt+Right at the edge keeps its landing, the rail
                // (W7-6 §6: Ctrl+Alt+Arrow's semantics unchanged) — on the
                // shown leaf's row, never the bare rail, from which Down
                // walked into the menu bar (W7-7 PR 4, #1247, R-5).
                _ = LandOnRail();
            }
            else
            {
                // A leaf reveal (Ctrl+R, Show History) puts the reader IN
                // the leaf — Ctrl+R on the review's filter — or on the
                // rail's row when the leaf has no stop (R-5).
                LandInRightPane();
            }
        });
    }

    /// <summary>#2103: F10 pressed with nothing held. Its press left unhandled reaches
    /// DefWindowProc, which enters the system menu's mode.</summary>
    private static bool IsF10PressedAlone(KeyEventArgs e, ModifierKeys modifiers) =>
        e.Key == Key.System && e.SystemKey == Key.F10 && modifiers == ModifierKeys.None;

    /// <summary>#2103: F10 or either Alt released with nothing held. A release left unhandled
    /// reaches WPF's menu mode, which enters the logo's menu after a bare Alt or F10, and
    /// DefWindowProc, which enters the system menu's mode. AltGr's right Alt can be one too:
    /// Windows lets go of the left Ctrl it sends with AltGr ahead of the right Alt, so
    /// nothing is held at that release, and it may be taken. That costs nothing, since
    /// AltGr's character came with its press.</summary>
    private static bool IsAMenuModeKeyReleasedAlone(KeyEventArgs e, ModifierKeys modifiers) =>
        e.Key == Key.System
        && (e.SystemKey is Key.F10 or Key.LeftAlt or Key.RightAlt)
        && modifiers == ModifierKeys.None;

    /// <summary>#2103: either Alt, as a system key, or as a plain one, which is how AltGr's
    /// right Alt comes under the Ctrl it sends.</summary>
    private static bool IsEitherAlt(KeyEventArgs e) =>
        (e.Key == Key.System ? e.SystemKey : e.Key) is Key.LeftAlt or Key.RightAlt;

    /// <summary>Plan 47 CB-46 (#1955): six keys choose the Files row the keys
    /// are on (<see cref="FilesSidebarViewModel.ChooseTheRowTheKeysAreOn"/>)
    /// whenever they are pressed on it, in the tree, the filter results and
    /// the dual pane, whether or not they act there: Enter, Space, F2, Delete
    /// and the Menu key with no modifier, and Shift+F10. Off a Files row (the
    /// name box, a button, the filter field) they choose nothing. A File
    /// action run with the keys on a row chooses it too, whatever ran it
    /// (<see cref="FilesSidebarViewModel.SeatTheKeysRow"/>), so Ctrl+Enter,
    /// Shift+F2 and Ctrl+F2 choose where they act; a plain arrow chooses
    /// through the selection it makes, and the palette's chord through the
    /// palette's opening. Every other key chooses nothing: Tab, F6, Escape,
    /// Alt, F10, Alt with a letter, letters and other chords. A Delete the
    /// tree holds back after the keys' file went chooses nothing either
    /// (<see cref="FilesSidebarViewModel.TheDeleteKeyIsHeldBack"/>).</summary>
    private void ChooseTheFilesRowForAKey(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (((key is Key.Enter or Key.Space or Key.F2 or Key.Apps) && modifiers == ModifierKeys.None)
            || (key == Key.Delete && modifiers == ModifierKeys.None && _viewModel.FileSidebar?.TheDeleteKeyIsHeldBack == false)
            || (key == Key.F10 && modifiers == ModifierKeys.Shift))
        {
            _viewModel.FileSidebar?.ChooseTheRowTheKeysAreOn();
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): the
    /// command palette opening with the keys on a Files row chooses that row,
    /// however it opens (its chord, the menu, UI Automation). Subscribed ahead
    /// of the window's own palette handler, so it runs while the keys are still
    /// on the row.</summary>
    private void Palette_ChoosesTheFilesRow(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(CommandPaletteViewModel.IsOpen) && _viewModel.Palette.IsOpen)
        {
            _viewModel.FileSidebar?.ChooseTheRowTheKeysAreOn();
        }
    }

    /// <summary>#2093: a pane boundary's queued landing gives way to a sheet or an overlay,
    /// or a modal loop, that opened before it ran: the surface holds the keys. Not to the
    /// editor popover: a pane chord acts behind it, as behind every sheet (contract 30 TR-7,
    /// CB-38b's Call 9), and the keys it sends out leave the popover open and no longer
    /// modal, where the chord said they would go.</summary>
    private bool BoundaryLandingStandsDown() =>
        IsASheetOrAnOverlay(OpenModalSurface) || _modalLoops.IsModalLoopActive;

    /// <summary>Plan 47 CB-46, 46-51b (#2190): what a held key has said while the chords
    /// say wait, so a hold says the busy sentence once. Its mark ends at the key's release
    /// (<see cref="Window_KeyUp"/>), at a release the seal takes (<see cref="SealTakes"/>),
    /// when the window deactivates, after which no release may come, and when the keys go to
    /// another source (<see cref="Window_KeysWentToAnotherSource"/>). A context menu's
    /// release never reaches the window; a menu bar submenu and a combo box's list do route
    /// theirs to it, so there the mark ends early.</summary>
    private readonly WaitSaidThisHold _waitSaidThisHold = new();

    private static Key TheKeyOfThePress(KeyEventArgs e) => e.Key switch
    {
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.System => e.SystemKey,
        _ => e.Key,
    };

    /// <summary>Plan 47 CB-46, 46-51b (#2190): the keys left the window for another source,
    /// a context menu's popup or another of the shell's windows. A context menu's key events
    /// stop at its popup (ContextMenu.IgnoreModelParentBuildRoute), so a key let go there
    /// never reaches <see cref="Window_KeyUp"/>, and the hold's mark ends as the keys leave.
    /// A move to no element is no move to another source; the window's deactivation forgets
    /// the mark on its own. That holds while the window hosts no Win32 child, and it hosts
    /// none: keys going into one move to no element while the window stays active, so the
    /// mark would stay. The window's source is read off <paramref name="sender"/>, the
    /// window that heard the move. Registered past handled, a record only: it marks nothing
    /// handled, moves no focus and says nothing.</summary>
    private void Window_KeysWentToAnotherSource(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is DependencyObject window
            && e.NewFocus is DependencyObject keys
            && PresentationSource.FromDependencyObject(keys) != PresentationSource.FromDependencyObject(window))
        {
            _waitSaidThisHold.Forget();
        }
    }

    /// <summary>The window's bubbling key-up route, after every element's own handlers.
    /// #2103: under a modal surface it takes the release of F10 alone and of a bare Alt,
    /// read by the surface open at the release. A release taken here reaches neither WPF's
    /// menu mode, which skips a handled release and stops tracking the key, nor
    /// DefWindowProc, whose system menu mode would give the next arrow or letter to a menu
    /// no one sees, out of the surface. The release is taken on the way up, not in the
    /// preview: a release taken in the preview raises no key-up, so WPF would still track
    /// the Alt as pressed and read the next press as a second key. The preview route does
    /// not take a bare Alt's press, so WPF shows the access-key cues and the focus
    /// rectangle as on main; under the palette and the search overlay their own arms take
    /// it, as on main. The Alt let go to end an Alt+numpad entry WPF counted passes, for WPF
    /// to make its character: a release taken cancels the entry, and Windows translates no
    /// release the window reports handled (<see cref="_altNumpadEntry"/>). While the palette
    /// is sealed the preview route takes every release first (#1275,
    /// <see cref="SealTakes"/>).</summary>
    private void Window_KeyUp(object sender, KeyEventArgs e)
    {
        if (SealTakes(e))
        {
            return;
        }

        // Plan 47 CB-46, 46-51b (#2190): a released key ends its hold. A release the seal
        // takes ends it in SealTakes, and the window's deactivation forgets it.
        _waitSaidThisHold.Released(TheKeyOfThePress(e));

        ModifierKeys modifiers = Keyboard.Modifiers;
        if (_altNumpadEntry && IsEitherAlt(e) && (modifiers & ModifierKeys.Alt) == 0)
        {
            _altNumpadEntry = false;
            return;
        }

        if (OpenModalSurface is not null && IsAMenuModeKeyReleasedAlone(e, modifiers))
        {
            e.Handled = true;
        }
    }

    /// <summary>#2103: whether WPF has counted a key of an Alt+numpad entry since the last
    /// Alt went down. Set by <see cref="Window_AltNumpadEntryCounted"/>; cleared by the
    /// release that leaves no Alt held, which <see cref="Window_KeyUp"/> then leaves
    /// unhandled, and by the next Alt pressed, so an entry whose Alt was let go where the
    /// window never saw it (Alt+Tab mid-entry) lets no later bare Alt's release through.</summary>
    private bool _altNumpadEntry;

    /// <summary>#2103: records that WPF counted a key of an Alt+numpad entry. WPF counts one
    /// itself, after every route has left the key's press unhandled, by beginning or
    /// updating a composition of its own: a plain TextComposition that does not complete by
    /// itself, raised while an Alt is held (TextCompositionManager). A key WPF does not
    /// count, one a route took, an extended key or a key off the numpad, raises none. An
    /// input method's composition, a dead key's and a typed character's do not match: each
    /// is of a type of its own or completes by itself. Marks nothing handled; the census
    /// pins it to this body (ShellSealAdmissionCensus). Under the seal the admission takes
    /// every key, so WPF counts none.</summary>
    private void Window_AltNumpadEntryCounted(object sender, TextCompositionEventArgs e)
    {
        if (e.TextComposition.GetType() == typeof(TextComposition)
            && e.TextComposition.AutoComplete == TextCompositionAutoComplete.Off
            && (Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            _altNumpadEntry = true;
        }
    }

    /// <summary>The window's tunnelling key route, ahead of every focused
    /// control's own handlers. An unmodified Escape during an import
    /// cancels it unless an owner of the key is in play — an open modal
    /// overlay or sheet, WPF menu mode, the Files filter field with a
    /// filter or tag scope active, or the inline rename box while a row is
    /// being renamed there — and that owner takes the key through its own
    /// route instead (#1272). While the palette is sealed the seal's
    /// admission takes every key first (#1275, <see cref="SealTakes"/>).</summary>
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // #1275 (codex round 6, owner decision): the seal's one admission,
        // ahead of every route below — the palette's own keys, its
        // carve-outs, the sheets, the shell chords — so none of them needs
        // a seal check of its own, and none can act while a command the
        // palette ran is still running or a prompt is up.
        if (SealTakes(e))
        {
            return;
        }

        // Plan 47 CB-46 (#2222): an Enter held on one surface goes on into the next, so the
        // window sees every key before either, those its own routes take below included.
        HeldKey.Saw(e);

        // Plan 47 CB-46 (#1955): Enter, Space, F2, Delete, the Menu key and
        // Shift+F10 pressed on a Files row choose it, ahead of the routes
        // below.
        ChooseTheFilesRowForAKey(e);

        ModifierKeys modifiers = Keyboard.Modifiers;

        // #2103: an Alt pressed begins afresh. WPF counts an entry's digits from here, so an
        // entry whose Alt was let go where the window never saw it ends here.
        if (!e.IsRepeat && IsEitherAlt(e))
        {
            _altNumpadEntry = false;
        }

        // DS-8 (#1809): a tab's close chords are bare KeyBindings, which no surface stops by
        // itself, so a clean tab would close, or a dirty tab prompt, behind it. Ahead of the
        // surfaces' own routes, some of which return without looking at a modified key, and
        // closing the tab would retire the document a canvas card editor holds a draft for.
        if (OpenModalSurface is not null && modifiers == ModifierKeys.Control && e.Key is Key.W or Key.F4)
        {
            e.Handled = true;
            return;
        }

        // #2103: F10 alone left unhandled under a modal surface reaches DefWindowProc, which
        // enters the system menu's mode: the next arrow or letter goes to a menu no one sees,
        // out of the surface. The surface keeps it, and Window_KeyUp takes its release. A
        // bare Alt's press passes this arm, so WPF shows the access-key cues as on main, and
        // Window_KeyUp takes its release. Shift+F10 (the context menu) and Alt+Space (the
        // window menu) pass.
        if (OpenModalSurface is not null && IsF10PressedAlone(e, modifiers))
        {
            e.Handled = true;
            return;
        }

        // DS-13 (#1814): Alt and a menu's letter, or F10, opens the logo's menu, whose rows'
        // letters aren't live while it's closed (MainWindow.AppMenu.cs).
        if (e.Key == Key.System && TryOpenAppMenu(e.SystemKey, modifiers))
        {
            e.Handled = true;
            return;
        }

        // The palette is modal: while it is open it owns the keyboard, so
        // no shell chord fires underneath it. Placed ahead of Quick Open
        // because the two overlays are mutually exclusive and the palette
        // is the outer surface.
        if (_viewModel.Palette.IsOpen)
        {
            HandleCommandPaletteKey(e, modifiers);
            if (e.Handled)
            {
                return;
            }

            // PD-2: the chord does not toggle, so pressing it while open
            // re-opens. Handled here because the blanket swallow below
            // would otherwise eat it and make PD-2 unreachable.
            if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.P)
            {
                _viewModel.Palette.Open();
                e.Handled = true;
                return;
            }

            // W5-3 (red team, three-way convergence): without this
            // carve-out the blanket swallow below ate Ctrl+Shift+N
            // silently — neither mac's retire-and-open (its registry
            // dispatch retires the palette, AppState.swift:1980-1989)
            // nor a refusal announcement. The admission inside the
            // workspace open takes the DismissPaletteThenOpen arm,
            // which retires the palette with its focus lineage. A sealed
            // palette never gets here (#1275): the seal's admission at the
            // top of this route took the chord.
            if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.N)
            {
                // Plan 47 CB-46, 46-51b (#2190): during a change the picker's open
                // says the wait line once a hold; the rest of the hold is handled
                // and says nothing.
                if (_viewModel.FileSidebar?.IsStructuralChangeRunning == true
                    && !_waitSaidThisHold.SayOnPress(TheKeyOfThePress(e)))
                {
                    e.Handled = true;
                    return;
                }

                _viewModel.Workspace?.OpenTemplatePicker();
                e.Handled = true;
                return;
            }

            // Swallow anything that would otherwise fire a shell command
            // underneath the open overlay — but NOT plain typing, and NOT
            // the chords that edit the search text. Marking every modified
            // key handled here kills Ctrl+V, Ctrl+A, Ctrl+C and
            // Shift-selection inside the palette's own box, because
            // TextBox reaches those through InputBindings, which WPF runs
            // only for UNHANDLED key events.
            e.Handled = IsUnderlyingShellShortcut(e.Key, modifiers)
                || (modifiers is not ModifierKeys.None
                    && !TextEditingChords.Allows(e.Key, modifiers));
            return;
        }

        // DS-10 (#1811): nothing with Control held acts beneath Settings, which holds no
        // text a chord could edit yet, and the sheet's own Esc comes on the way back up.
        // Alt stays out of it: Alt+Down opens a combo box's list.
        if (_viewModel.SettingsSheet is not null)
        {
            e.Handled = IsUnderlyingShellShortcut(e.Key, modifiers)
                || (modifiers.HasFlag(ModifierKeys.Control)
                    && e.Key != Key.Tab
                    && !TextEditingChords.Allows(e.Key, modifiers));
            return;
        }

        // §E TE-11e: the card editor sheet's ONE key. M8 carves the
        // editor OUT of the mode stack - Escape COMMITS here (the
        // sheet's own seam decides commit, no-change, or in-sheet
        // conflict), and the ladder never sees it. Everything else
        // passes through to the draft TextBox untouched. The authoring
        // journey was the first real keyboard on this path: the seam
        // existed since TE-7, but nothing wired the key.
        // §F TF-8: the prompt sheet's two keys. Escape dismisses
        // committing nothing; Enter submits through the shipped verb
        // (an empty connect label SKIPS — the verb normalizes).
        if (_viewModel.Workspace?.CanvasPromptSheet is not null)
        {
            if (e.Key == Key.Escape && modifiers == ModifierKeys.None)
            {
                _viewModel.Workspace.CloseCanvasPrompt();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && ReferenceEquals(e.OriginalSource, CanvasPromptClearMarksButton))
            {
                // The owner's call (2026-12-24): Enter on a button presses the
                // button. Enter on Clear All Marks is the button's: WPF's own
                // Enter clicks it, as Space and a click do, so it clears every
                // mark and submits nothing. A button clicks on every Enter
                // key-down, so a held Enter's repeats stop here, as they stop on
                // the Files pane's buttons (EnterRepeatPressesNothing_PreviewKeyDown),
                // and an Enter in doubt presses at once, as there.
                if (HeldKey.IsRepeating(e))
                {
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Enter && modifiers == ModifierKeys.None)
            {
                // #2233: an Enter held down is one press. Its repeats submit
                // nothing: the one that picked Connect To's card would connect it
                // with no label, and one held from elsewhere would ungroup or
                // write a note. One in doubt submits once it proves to be a
                // press, and only what it was pressed on: the same prompt, with
                // the same text and the same choice, while the keys are still in
                // the field or the list it was pressed in (HeldKey.KeysLeftTheControl).
                // A screen reader's or dictation's change in the wait sends no
                // key, so the act checks for it.
                var prompt = _viewModel.Workspace.CanvasPromptSheet;
                var pressedOn = PromptAnswer(prompt);
                FrameworkElement? pressedIn = HeldKey.ControlWithTheKeys(CanvasPromptDraftBox, CanvasPromptChoicesList);
                HeldKey.Press(e, CanvasPromptOverlay, () =>
                {
                    if (_viewModel.Workspace is { } workspace
                        && ReferenceEquals(workspace.CanvasPromptSheet, prompt)
                        && PromptAnswer(prompt) == pressedOn
                        && !HeldKey.KeysLeftTheControl(CanvasPromptOverlay, pressedIn))
                    {
                        workspace.SubmitCanvasPrompt();
                    }
                });
            }
            else if (e.Key == Key.Delete && modifiers == ModifierKeys.None)
            {
                // §G TG-2: Delete unmarks the marks list's active row.
                _viewModel.Workspace.DeleteOnCanvasPrompt();
                e.Handled = true;
            }

            return;
        }

        // §F TF-8: the picker sheet — Enter routes the pick (a
        // refusal keeps the sheet, filter and highlight intact),
        // Escape closes choosing nothing.
        if (_viewModel.Workspace?.CanvasCardPickerSheet is not null)
        {
            if (e.Key == Key.Escape && modifiers == ModifierKeys.None)
            {
                _viewModel.Workspace.CloseCanvasCardPicker();
                // CB-35: the reader's cancel laid out at its end: the sheet's collapse and the
                // scrims. No result lands after it.
                SettleAReadersCancel(CanvasCardPickerRows);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && modifiers == ModifierKeys.None)
            {
                // #2233: the same for a pick. A repeat picks nothing, and one in
                // doubt picks once it proves to be a press, from the picker it was
                // pressed in, with the same row highlighted, while the keys are
                // still in the filter box or the list of rows it was pressed in.
                var picker = _viewModel.Workspace.CanvasCardPickerSheet;
                string? highlighted = HighlightedPick(picker);
                FrameworkElement? pressedIn = HeldKey.ControlWithTheKeys(CanvasCardPickerFilterBox, CanvasCardPickerRows);
                HeldKey.Press(e, CanvasCardPickerOverlay, () =>
                {
                    if (_viewModel.Workspace is { } workspace
                        && ReferenceEquals(workspace.CanvasCardPickerSheet, picker)
                        && string.Equals(HighlightedPick(picker), highlighted, StringComparison.Ordinal)
                        && !HeldKey.KeysLeftTheControl(CanvasCardPickerOverlay, pressedIn))
                    {
                        workspace.ConfirmCanvasCardPick();
                    }
                });
            }

            return;
        }

        if (_viewModel.Workspace?.CanvasCardEditorSheet is { } cardEditor)
        {
            if (e.Key == Key.Escape && modifiers == ModifierKeys.None)
            {
                if (cardEditor.CommitOnEscape())
                {
                    _viewModel.Workspace.CloseCanvasCardEditor();
                }

                e.Handled = true;
            }

            return;
        }

        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.P)
        {
            // PD-2: Ctrl+Shift+P, the direct map of mac's Shift-Command-P
            // and the Windows convention. Handled here rather than as a
            // KeyBinding because the palette exposes methods, not
            // ICommands (PR-4).
            //
            // Quick Open is dismissed first. The two overlays are siblings
            // in one Grid and the palette is declared later, so it renders
            // ON TOP of an open Quick Open — leaving two IsDialog surfaces
            // and two hit-test scrims live while Quick Open's key handler
            // sits unreachable behind this branch.
            //
            // A sealed palette does not open (contract 28 T1″), and clearing
            // the way first would dismiss Quick Open or Search for an open
            // that is then refused — so the seal's admission at the top of
            // this route takes the chord before this branch (#1275).
            if (TryClearTheWayForThePalette())
            {
                _viewModel.Palette.Open();
            }

            // Handled either way: a refusal must not fall through and let
            // the chord reach the surface underneath.
            e.Handled = true;
            return;
        }

        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.F)
        {
            // W5-2: Ctrl+Shift+F, the direct map of mac's ⇧⌘F
            // (slate.view.toggleSearch). Delivered here rather than as a
            // KeyBinding because the overlay exposes methods, not
            // ICommands — the palette-chord precedent above. TOGGLING,
            // unlike Ctrl+Shift+P: DecideSearchOpen answers Open for an
            // already-open overlay and Toggle closes it. Placed BEFORE
            // the search-open branch below so its selective swallow
            // cannot eat the overlay's own chord, and after the palette
            // branches so an open palette (which paints ABOVE search)
            // keeps the keyboard.
            if (TryClearTheWayForSearch())
            {
                _viewModel.Search.Toggle();
            }

            // Handled either way: a refusal must not fall through and let
            // the chord reach the surface underneath.
            e.Handled = true;
            return;
        }

        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.N)
        {
            // W5-3 (#743): Ctrl+Shift+N, the direct map of mac's ⇧⌘N
            // (slate.file.newFromTemplate). The modal admission runs
            // INSIDE the workspace's open (contract T9 — one gate for
            // chord, menu, and palette row alike), so unlike #1118's
            // sheet chords this can never present beneath a higher
            // surface. Placed before the search-ownership swallow so
            // the chord supersedes an open search overlay the way the
            // palette chord does.
            // Plan 47 CB-46, 46-51b (#2190): during a change the open says the
            // wait line once a hold; the rest of the hold is handled and says
            // nothing.
            if (_viewModel.FileSidebar?.IsStructuralChangeRunning == true
                && !_waitSaidThisHold.SayOnPress(TheKeyOfThePress(e)))
            {
                e.Handled = true;
                return;
            }

            _viewModel.Workspace?.OpenTemplatePicker();

            // Handled either way: a refusal must not fall through and let
            // the chord reach the surface underneath.
            e.Handled = true;
            return;
        }

        // Codex round 8 (#742): this branch must run BEFORE the
        // search-ownership branch, or the selective swallow marks
        // Ctrl+O handled and the picker handoff is unreachable
        // while search is open.
        if (e.Key == Key.O && modifiers == ModifierKeys.Control && _viewModel.QuickSwitcher is not null)
        {
            // Codex round 5 (#742): this branch was unconditional, so
            // Ctrl+O opened Quick Open BENEATH any sheet — and the
            // picker exclusion then closed a search overlay under the
            // sheet too, leaving only the hidden picker taking keys.
            if (ModalSurfaces.DecideQuickOpenOpen(OpenModalSurface)
                == PaletteOpenDecision.Open)
            {
                _focusBeforeSwitcher ??= Keyboard.FocusedElement;
                _viewModel.QuickSwitcher.Open();
            }

            e.Handled = true;
            return;
        }

        // Ownership, not openness (codex round 1): under the original
        // stacking design a palette-invoked sheet sat above a still-open
        // search overlay, and routing on IsOpen alone let the hidden
        // overlay steal the sheet's Enter and Escape. SD-5 removed
        // persistent stacking — open now implies topmost — so ownership
        // routing is invariant 3's backstop, kept so a future stacking
        // violation degrades to the visible surface.
        if (ModalSurfaces.SearchOwnsKeys(CurrentModalSurfaceState))
        {
            HandleSearchOverlayKey(e, modifiers);
            if (e.Handled)
            {
                return;
            }

            // The palette's selective swallow, verbatim (contract S12):
            // the overlay owns a TextBox, and marking every modified key
            // handled here kills Ctrl+V, Ctrl+A, Ctrl+C and
            // Shift-selection inside it, because TextBox reaches those
            // through InputBindings, which WPF runs only for UNHANDLED
            // key events. Ctrl+Shift+P never reaches this line — the
            // palette-chord branch above runs first, which is how the
            // palette SUPERSEDES an open search overlay (SD-5).
            e.Handled = IsUnderlyingShellShortcut(e.Key, modifiers)
                || (modifiers is not ModifierKeys.None
                    && !TextEditingChords.Allows(e.Key, modifiers));
            return;
        }

        if (_viewModel.QuickSwitcher?.IsOpen == true)
        {
            HandleQuickSwitcherKey(e, modifiers);
            if (e.Handled)
            {
                return;
            }
        }

        if (IsPaneNavigationGesture(e.Key, modifiers))
        {
            if (FilesPaneBorder.IsKeyboardFocusWithin)
            {
                if (e.Key == Key.Right)
                {
                    FocusActiveEditorPane();
                }
                else
                {
                    AnnounceNoPaneInDirection();
                }

                e.Handled = true;
                return;
            }

            // W6-2 PR B (rule C, Term 9): the whole right-pane region — the
            // rail AND every leaf body — is one focus boundary: Left returns
            // to the active editor (the mac's return route), Right posts the
            // shell's terminal line; focus inside a leaf's tree never falls
            // through to the editor-geometry route below.
            if (RightPaneBorder.IsKeyboardFocusWithin)
            {
                if (e.Key == Key.Left)
                {
                    FocusActiveEditorPane();
                }
                else
                {
                    AnnounceNoPaneInDirection();
                }

                e.Handled = true;
                return;
            }

            // TextBox editing owns several arrow-key gestures before a
            // Window-level InputBinding can execute. Route pane navigation
            // from the preview phase so the shortcut remains reliable while
            // an editor has keyboard focus.
            if (WorkspaceRoot.IsKeyboardFocusWithin
                && _viewModel.Workspace is WorkspaceViewModel workspace)
            {
                string axis = e.Key is Key.Left or Key.Right
                    ? "horizontal"
                    : "vertical";
                int direction = e.Key is Key.Left or Key.Up ? -1 : 1;
                workspace.FocusDirectionalPane(axis, direction);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape
            && modifiers == ModifierKeys.None
            && _viewModel.FileSidebar?.IsImporting == true
            && !ModalSurfaceOwnsEscape()
            && !MenuModeOwnsEscape(e)
            && !OpenComboListOwnsKey(e)
            && !FilterFieldOwnsEscape()
            && !RenameBoxOwnsEscape())
        {
            _viewModel.FileSidebar.CancelImportCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Red team (a11y 4): while a SHEET owns the keyboard, the
        // underlying shell shortcuts must not act behind its scrim —
        // Ctrl+Alt+F moved focus out of the modal (killing its Esc)
        // and Ctrl+1..9 opened files beneath it. The pickers swallow
        // these through their own routes; sheets get the same fence.
        bool sheetOwnsKeys = OpenModalSurface
            is not (null
                or ModalSurface.QuickOpen
                or ModalSurface.SearchOverlay
                or ModalSurface.CommandPalette);

        if (e.Key == Key.F && modifiers == (ModifierKeys.Control | ModifierKeys.Alt))
        {
            if (sheetOwnsKeys)
            {
                e.Handled = true;
                return;
            }

            RevealFilesSidebar();
            SidebarFilterTextBox.Focus();
            SidebarFilterTextBox.SelectAll();
            e.Handled = true;
            return;
        }

        // W5-4 F10 (FD-1): structural undo/redo are TREE-SCOPED — the
        // editor owns Ctrl+Z/Ctrl+Y everywhere else (mac's
        // undoTargetsStructural focus gate translated). The inline
        // rename field is inside the sidebar expander, not the tree,
        // so IsKeyboardFocusWithin on the TREE already excludes it.
        if (modifiers == ModifierKeys.Control
            && e.Key is Key.Z or Key.Y
            && FilesTree.IsKeyboardFocusWithin
            && _viewModel.FileSidebar is FilesSidebarViewModel undoSidebar)
        {
            // Plan 47 CB-46, 46-51b (#2190): while the chords say wait (a change
            // runs or an import copies), a held chord says it once a hold; the
            // rest of the hold is handled and says nothing.
            if (undoSidebar.TheChordsSayWait && !_waitSaidThisHold.SayOnPress(TheKeyOfThePress(e)))
            {
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Z)
            {
                undoSidebar.UndoStructural();
            }
            else
            {
                undoSidebar.RedoStructural();
            }

            e.Handled = true;
            return;
        }

        TabStrip_PreviewKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        // W5-4 (F6, FD-4): tree-scoped Delete — the selection verb with
        // Finder-parity confirmation staging. Imperative like F2-rename:
        // a KeyBinding would eat Delete inside the editor and every
        // text field.
        // Plan 47 CB-46 (#1955): Delete and F2 take the row the keys are on.
        // With the row they came from gone, a press says the palette's sentence
        // for an unavailable command and acts on nothing.
        if (e.Key == Key.Delete
            && modifiers == ModifierKeys.None
            && FilesTree.IsKeyboardFocusWithin
            && _viewModel.FileSidebar is { } filesForDelete)
        {
            // After the file the keys were on goes, the key does nothing and says
            // nothing on the row R-9's landing then puts the keys on, and after
            // Slate's own trash on the trashed row before the update lands, as on
            // main, where neither is the selection; a held Delete trashes one file.
            if (filesForDelete.TheDeleteKeyIsHeldBack)
            {
                return;
            }

            if (filesForDelete.RefuseWhileTheKeysRowIsGone())
            {
                e.Handled = true;
                return;
            }

            if (FilesKeysAreOnTheActionRow() && filesForDelete.DeleteCommand.CanExecute(null))
            {
                // Plan 47 CB-46, 46-51b (#2190): a held Delete during a change
                // says the busy sentence once a hold.
                if (filesForDelete.IsStructuralChangeRunning
                    && !_waitSaidThisHold.SayOnPress(TheKeyOfThePress(e)))
                {
                    e.Handled = true;
                    return;
                }

                filesForDelete.DeleteCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.F2
            && FilesTree.IsKeyboardFocusWithin
            && _viewModel.FileSidebar is { } filesForF2)
        {
            // Plan 47 CB-46 (#2178): a held F2 arms once. Its repeats, by the
            // keyboard's own account, arm nothing and say nothing, on any row,
            // a gone one included; each still chooses the row it is pressed on,
            // ahead of this route (ChooseTheFilesRowForAKey).
            if (HeldKey.IsRepeating(e))
            {
                e.Handled = true;
                return;
            }

            if (filesForF2.RefuseWhileTheKeysRowIsGone())
            {
                e.Handled = true;
                return;
            }

            // Plan 47 CB-46, 46-51b (#2190): F2 reads no command; during a change
            // it says wait and arms nothing.
            if (filesForF2.TryReportStructuralChangeBusy())
            {
                e.Handled = true;
                return;
            }

            // Plan 47 CB-46 (#2178; the owner's call of 2026-12-15): F2 renames
            // the row the keys are on. A row that is not the selection takes it
            // only for a plain F2 with no sheet or overlay open. A modified F2
            // does what it does on main: nothing on a row that is not the
            // selection, and the arm on the selected row.
            // The seat lists a folder's files in the dual pane, as every File
            // action's seat does (SeatTheKeysRow).
            if (FilesKeysAreOnTheActionRow()
                && filesForF2.ActionRow is { IsPlaceholder: false, IsGroupHeader: false } f2Row
                && (ReferenceEquals(f2Row, filesForF2.SelectedNode)
                    || (modifiers == ModifierKeys.None && OpenModalSurface is null))
                && filesForF2.SeatTheKeysRow())
            {
                ArmSidebarRename();
                e.Handled = true;
                return;
            }
        }

        if (modifiers == ModifierKeys.Control && ShortcutNumber(e.Key) is int shortcut)
        {
            if (sheetOwnsKeys)
            {
                e.Handled = true;
                return;
            }

            _viewModel.FileSidebar?.OpenShortcut(shortcut);
            e.Handled = true;
        }
    }

    internal static bool IsPaneNavigationGesture(Key key, ModifierKeys modifiers) =>
        modifiers == (ModifierKeys.Control | ModifierKeys.Alt)
        && key is Key.Left or Key.Right or Key.Up or Key.Down;

    private void SidebarMutationNameTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            // Plan 47 CB-46, 46-51b (#2190): a held Enter during a change says
            // the busy sentence once a hold.
            if (_viewModel.FileSidebar?.IsStructuralChangeRunning == true
                && !_waitSaidThisHold.SayOnPress(TheKeyOfThePress(e)))
            {
                e.Handled = true;
                return;
            }

            SidebarMutationNameTextBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            // W5-4 F3: focus leaves the field only on SUCCESS — a
            // failed rename keeps the field open with the reason in
            // Status, so the user corrects in place instead of
            // re-arming the whole flow.
            // Plan 47 CB-46 (#1955): the name renames the file
            // the box names, the row it was filled from, shown or not, and
            // never the selection. With that file gone it renames nothing, and
            // with the keys' row gone too it says the palette's sentence for an
            // unavailable command.
            if (_viewModel.FileSidebar?.TryRenameTheNamedFile() == true)
            {
                _ = LandOnFilesTree();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            // Plan 47 CB-46 (#1955): the box gives back the
            // name of the file it names.
            _viewModel.FileSidebar?.GiveTheNameBoxItsNameBack();

            _ = LandOnFilesTree();
            e.Handled = true;
        }
    }

    private void SelectSidebarRenameText()
    {
        string text = SidebarMutationNameTextBox.Text;
        bool isFile = _viewModel.FileSidebar?.SelectedNode is { IsDirectory: false };
        int extension = isFile ? text.LastIndexOf('.') : -1;
        SidebarMutationNameTextBox.Select(0, extension > 0 ? extension : text.Length);
    }

    /// <summary>Plan 47 CB-46 (#1955; the owner's answer of 2026-12-24):
    /// Delete and F2 act on the row the reader is on, the row the File actions
    /// take (<see cref="FilesSidebarViewModel.ActionRow"/>). W7-7 PR 4 (#1247)
    /// left the key alone on a landing's row that was not the selection, a
    /// file the reader could not hear; that row is now the one they take. The
    /// populated tree holding the keys itself (a landing that took nothing,
    /// <see cref="LandingTreeView"/>) is on no row, so they take nothing there;
    /// an empty tree leaves them to the selection, as
    /// before.</summary>
    private bool FilesKeysAreOnTheActionRow() =>
        Keyboard.FocusedElement is TreeViewItem { DataContext: var node }
            ? ReferenceEquals(node, _viewModel.FileSidebar?.ActionRow)
            : !ReferenceEquals(Keyboard.FocusedElement, FilesTree) || !FilesTree.HasItems;

    internal bool TryFocus(IInputElement target)
    {
        // Red team after codex round 11: the window root is a visible,
        // enabled UIElement, so a token captured while focus sat
        // "nowhere" restored to the ROOT and bypassed the editor
        // fallback. Both claim probes already treat the root as
        // focus-nowhere; the restore side now agrees.
        if (ReferenceEquals(target, this))
        {
            return false;
        }

        return target switch
        {
            // R-5 (#1247; codex round 4): a token captured while a list was
            // empty restores onto its ROW once it has filled, never the bare
            // list — the one landing for element-typed targets.
            UIElement element when element.IsVisible && element.IsEnabled => SelectorFocus.LandOnStop(element),
            ContentElement element when element.IsEnabled => element.Focus(),
            _ => false,
        };
    }

    /// <summary>W7-7 PR 4b (#1247, R-5; the sweep's G20): a dismissal's
    /// restore — the token itself, else the scopes the token was in
    /// (<see cref="RegionFocusGuard.LandInScopesOf"/>), so a dead token
    /// lands in its own region, not in the editor. False when neither took
    /// the keys: the caller's last resort then runs.</summary>
    /// <remarks>Plan 47 CB-46 (#1955): a return of Slate's own, so the Files
    /// row it lands on holds the Delete key back unless it is the selection or
    /// the row the keys were on (<see cref="LandHoldingTheDeleteKey"/>).</remarks>
    internal bool LandToken(IInputElement? token) =>
        token is not null
        && !ReferenceEquals(token, this)
        && LandHoldingTheDeleteKey(() => TryFocus(token) || RegionFocusGuard.LandInScopesOf(token));

    /// <summary>Plan 47 CB-46 (#1955): runs <paramref name="land"/>, a landing
    /// of Slate's own: R-9's landing, a palette's or a sheet's return
    /// (<see cref="LandToken"/>), the Files pane's guard, the filter results'
    /// keeper, and every landing through <see cref="LandOnFilesTree"/> (the
    /// tree's restore, Escape in the name box, Move To's last resort). The
    /// Files row it puts the keys on holds the Delete key back unless it is
    /// the selection or the row the keys were on
    /// (<see cref="FilesSidebarViewModel.SlateLandedTheKeysOn"/>): Slate put
    /// the keys there, the reader did not. Inside a landing marked for the
    /// reader (<see cref="SelectorFocus.ForTheReader{T}"/>) or for Slate, it
    /// only lands: the outermost landing decides. The reader's own landing on
    /// the row the keys are already on moves no keys, so it frees the Delete
    /// key here. Nothing is said.</summary>
    private bool LandHoldingTheDeleteKey(Func<bool> land)
    {
        if (SelectorFocus.InAnOwnedLanding)
        {
            bool inside = land();
            if (inside && SelectorFocus.IsForTheReader && FilesRowHoldingTheKeys() is not null)
            {
                _observedFileSidebar?.TheReaderLandedOnAFilesRow();
            }

            return inside;
        }

        FilesSidebarViewModel? sidebar = _observedFileSidebar;
        string? keysWereOn = sidebar?.KeysTookKey;
        bool landed = SelectorFocus.ForSlate(land);
        if (landed
            && sidebar is not null
            && ReferenceEquals(_observedFileSidebar, sidebar)
            && FilesRowHoldingTheKeys() is { } row)
        {
            sidebar.SlateLandedTheKeysOn(row, keysWereOn);
        }

        return landed;
    }

    /// <summary>The element that held the keys before they came to rest on nothing, by
    /// where WPF keeps it: the focused element of the topmost sheet or overlay on screen,
    /// else the window's own. Each sheet and overlay is a focus scope of its own, so while
    /// one is open its element is not the window's focused element; the surfaces are
    /// declared in paint order, so the last one on screen is the one that held the
    /// keys.</summary>
    private IInputElement? LastFocusedElement() =>
        FocusManager.GetFocusedElement(FocusScopeOverlays(this).LastOrDefault(surface => surface.IsVisible) ?? this);

    /// <summary>
    /// #1866 (CD11), keys that came back to nothing are landed. A control that goes off
    /// while the window is not active holds no keys then, so nothing moves them first
    /// (<see cref="Commands.CommandKeysFirst"/> sees only a holder). When the reader comes
    /// back, or a box over the window closes, WPF offers the keys to the element that had
    /// them; one that is off refuses, and the keys rest on nothing or on the window, where
    /// no chord has a target. One step at Input, after WPF's own restore: if the window is
    /// active, no modal loop runs and the keys are on nothing or the window, they go to
    /// the element that held them last (<see cref="LastFocusedElement"/>), else to the
    /// scopes it was in, else, with no modal surface open, to the editor. An element that
    /// never held the keys is no one's to land by: the launch landing is not this step's.
    /// While a modal loop runs nothing is done, and the loop's end asks again
    /// (<see cref="ModalLoopChanged"/>): a picker's own loop can deliver the activation
    /// before it counts as over.
    /// </summary>
    private void RestoreFocusAfterActivation() =>
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                if (_windowClosed || !IsActive || _modalLoops.IsModalLoopActive)
                {
                    return;
                }

                // Plan 47 CB-17b (red team F4): the topmost surface that does not hold the
                // keys takes them by its opening landing, one presented while the window
                // was away or one that held the keys itself as the window went.
                if (LandTheTopmostOpeningAgain())
                {
                    return;
                }

                IInputElement? keys = Keyboard.FocusedElement;
                if ((keys is not null && !ReferenceEquals(keys, this))
                    || LastFocusedElement() is not { } last
                    || ReferenceEquals(last, this)
                    || !RegionFocusGuard.HeldTheKeys(last))
                {
                    return;
                }

                // Search topmost owns the keys, as for every other restore.
                if (TryFocusSearchIfTopmost())
                {
                    return;
                }

                if (!LandToken(last) && OpenModalSurface is null)
                {
                    FocusActiveEditorPane();
                }
            },
            DispatcherPriority.Input);

    private void HandleQuickSwitcherKey(KeyEventArgs e, ModifierKeys modifiers)
    {
        QuickSwitcherViewModel switcher = _viewModel.QuickSwitcher!;
        if (e.Key == Key.Escape && modifiers == ModifierKeys.None)
        {
            // CB-35: the reader's dismissal, laid out at its end.
            switcher.DismissByTheReader();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down && modifiers == ModifierKeys.None)
        {
            switcher.MoveSelection(1);
            // CB-35: the row the arrow selected, shown and laid out as the key ends. Nothing
            // else scrolls Quick Open's list, so a reader's highlight left the screen.
            PublishedList.Show(QuickSwitcherResultsList, switcher.SelectedRow);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up && modifiers == ModifierKeys.None)
        {
            switcher.MoveSelection(-1);
            PublishedList.Show(QuickSwitcherResultsList, switcher.SelectedRow);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && Keyboard.FocusedElement is not Button)
        {
            WorkspaceOpenTarget target = modifiers switch
            {
                ModifierKeys.Control => WorkspaceOpenTarget.NewTab,
                ModifierKeys.Control | ModifierKeys.Alt => WorkspaceOpenTarget.SplitRight,
                ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift => WorkspaceOpenTarget.SplitDown,
                _ => WorkspaceOpenTarget.CurrentTab,
            };
            switcher.OpenSelected(target);
            e.Handled = true;
            return;
        }

        if (IsUnderlyingShellShortcut(e.Key, modifiers))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Test seam for the shell-chord deny-list.
    /// </summary>
    /// <remarks>
    /// Exposed because the AltGr arm's safety depends on this list
    /// answering every Ctrl+Alt chord the shell delivers, and that
    /// dependency was previously only a comment.
    /// </remarks>
    internal static bool IsUnderlyingShellShortcutForTests(Key key, ModifierKeys modifiers) =>
        IsUnderlyingShellShortcut(key, modifiers);

    private static bool IsUnderlyingShellShortcut(Key key, ModifierKeys modifiers)
    {
        if (key == Key.F2 || (modifiers == ModifierKeys.Control && ShortcutNumber(key) is not null))
        {
            return true;
        }

        return (key, modifiers) switch
        {
            (Key.O, ModifierKeys.Control or ModifierKeys.Control | ModifierKeys.Shift) => true,
            (Key.S or Key.W or Key.T or Key.F4, ModifierKeys.Control) => true,
            (Key.T, ModifierKeys.Control | ModifierKeys.Shift) => true,
            (Key.Oem5, ModifierKeys.Control or ModifierKeys.Control | ModifierKeys.Alt) => true,
            (Key.OemOpenBrackets or Key.OemCloseBrackets,
                ModifierKeys.Control | ModifierKeys.Shift or ModifierKeys.Control | ModifierKeys.Alt) => true,
            (Key.Left or Key.Right or Key.Up or Key.Down,
                ModifierKeys.Control | ModifierKeys.Alt or ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift) => true,
            (Key.OemPlus or Key.OemMinus or Key.I or Key.F,
                ModifierKeys.Control | ModifierKeys.Alt) => true,
            // #1118: the W4 chords the list never tracked — under Quick
            // Open they fell through to the Window KeyBindings and fired
            // beneath the picker (the palette and search swallow them by
            // the text-editing allow-list; Quick Open relies on this
            // list alone). Ctrl+J/Ctrl+R jump and open leaves,
            // Ctrl+Shift+J/R open sheets, Ctrl+Shift+E toggles reading.
            (Key.J or Key.R, ModifierKeys.Control or ModifierKeys.Control | ModifierKeys.Shift) => true,
            (Key.E, ModifierKeys.Control | ModifierKeys.Shift) => true,
            // WB-22 (#1112): Ctrl+F opens the find bar (or vault search) and
            // Ctrl+G / Ctrl+Shift+G step it; none may fire beneath a sheet.
            (Key.F, ModifierKeys.Control) => true,
            (Key.G, ModifierKeys.Control or ModifierKeys.Control | ModifierKeys.Shift) => true,
            // W7-6 (#1240): F6 / Shift+F6 cycle the shell regions, and
            // spec §4 makes them a no-op under any modal surface — so the
            // sheet layer suppresses them on the way down.
            (Key.F6, ModifierKeys.None or ModifierKeys.Shift) => true,
            // DS-10 (#1811): Settings is a KeyBinding, and opens over nothing but the shell.
            (Key.OemComma, ModifierKeys.Control) => true,
            _ => false,
        };
    }

    private void AnnounceNoPaneInDirection()
    {
        // W0.5-3 residue: Windows shell terminal focus-boundary copy.
        _announcer.Post(new A11yEvent.HostComposed(
            "No pane in that direction.",
            A11yPriority.Medium));
    }

    private static int? ShortcutNumber(Key key) => key switch
    {
        Key.D1 or Key.NumPad1 => 1,
        Key.D2 or Key.NumPad2 => 2,
        Key.D3 or Key.NumPad3 => 3,
        Key.D4 or Key.NumPad4 => 4,
        Key.D5 or Key.NumPad5 => 5,
        Key.D6 or Key.NumPad6 => 6,
        Key.D7 or Key.NumPad7 => 7,
        Key.D8 or Key.NumPad8 => 8,
        Key.D9 or Key.NumPad9 => 9,
        _ => null,
    };

    private void FilesTree_SelectedItemChanged(
        object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        // Non-null transitions only (red team, a11y 2d): a mutation's
        // tree refresh discards the selected container and this event
        // fires with null — propagating it wiped the view model's
        // selection and left every selection-gated verb (F2, Delete,
        // Ctrl+Z) dead until the user re-selected by hand. A TreeView
        // offers no user gesture that deselects, so null here is only
        // ever the refresh artifact.
        if (_viewModel.FileSidebar is not null
            && e.NewValue is FileTreeNodeViewModel node)
        {
            _viewModel.FileSidebar.SelectedNode = node;
        }
    }

    private void FilterResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: FileTreeNodeViewModel node }
            && _viewModel.FileSidebar is not null)
        {
            _viewModel.FileSidebar.SelectedNode = node;
        }
    }

    private void DualPaneFiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: FileTreeNodeViewModel node }
            && _viewModel.FileSidebar is not null)
        {
            _viewModel.FileSidebar.SelectedNode = node;
        }
    }

    /// <summary>W7-7 (R-2, OD-2): the Files region's explicit gestures,
    /// delivered by the rows' own lists — the Files tree, the filter
    /// results and the dual pane — while one of their rows has focus
    /// (a rename field, outside the lists, never sees them). Arrow
    /// selection only shows the note and keeps focus on the row; Enter
    /// opens the row and moves focus into the note, Ctrl+Enter opens it in
    /// a new tab, and Space on a tree row toggles its batch check box,
    /// which left the arrow order. These are the
    /// <c>windows.filesTree.*</c> chord rows (<c>ChordScope.FilesTree</c>),
    /// and the tree's HelpText speaks them (contract 39 N-1). A row with
    /// nothing to open leaves Enter unhandled. Space is consumed on every
    /// tree row: a row without a check box — a placeholder, a group
    /// header — changes nothing, and the key goes no further (spec 3.2
    /// item 2, codex PR 2 round 3).</summary>
    private void FilesRows_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel.FileSidebar is not FilesSidebarViewModel sidebar
            || e.OriginalSource is not FrameworkElement { DataContext: FileTreeNodeViewModel row } source
            || source is not (TreeViewItem or ListBoxItem))
        {
            return;
        }

        ModifierKeys modifiers = Keyboard.Modifiers;
        if (e.Key == Key.Enter && modifiers == ModifierKeys.None)
        {
            OpenFilesRowOnEnter((UIElement)sender, e, sidebar, row, WorkspaceOpenTarget.CurrentTab);
        }
        else if (e.Key == Key.Enter && modifiers == ModifierKeys.Control)
        {
            OpenFilesRowOnEnter((UIElement)sender, e, sidebar, row, WorkspaceOpenTarget.NewTab);
        }
        else if (e.Key == Key.Space && modifiers == ModifierKeys.None && source is TreeViewItem)
        {
            _ = sidebar.ToggleBatchSelection(row);
            e.Handled = true;
        }
    }

    /// <summary>Plan 47 CB-46 (#2222): an Enter held down is one press. The one that commits a
    /// name in the name box puts the keys on the renamed row, and held it opened that row. A row
    /// with nothing to open leaves the key alone, held as pressed.</summary>
    private static void OpenFilesRowOnEnter(
        UIElement rows, KeyEventArgs e, FilesSidebarViewModel sidebar, FileTreeNodeViewModel row, WorkspaceOpenTarget target)
    {
        // Plan 47 CB-46 (#1955): the row is seated, then opened. With the row
        // the keys came from gone, a press says the palette's sentence for an
        // unavailable command and opens nothing.
        if (sidebar.TheKeysRowIsGone || FilesSidebarViewModel.CanOpen(row))
        {
            HeldKey.Press(e, rows, () =>
            {
                if (!sidebar.RefuseWhileTheKeysRowIsGone())
                {
                    _ = sidebar.OpenTheRowTheKeysAreOn(row, target);
                }
            });
        }
    }

    private void TabStrip_PreviewKeyDown(KeyEventArgs e)
    {
        // DS-8 (#1809): Delete on a focused tab closes it, through the close button's
        // close, so an unsaved tab's prompt runs the same way. Imperative for the same
        // reason as the Files tree's: a KeyBinding would eat Delete in the editor. Plan 47
        // CB-46 (#2249): Delete is the one strip key that keeps the keys on the strip, on the
        // tab that takes the closed one's place, so a reader can close several in a row, one
        // press each. Ctrl+F4 and Ctrl+W from the strip are close commands and land in the
        // next note.
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (e.Key == Key.Delete && modifiers == ModifierKeys.None
            && OpenModalSurface is null
            && Keyboard.FocusedElement is TabItem { DataContext: WorkspaceTabViewModel focused }
            && _viewModel.Workspace is WorkspaceViewModel workspace)
        {
            // The keys are back on the next tab before the key's next repeat, so a held Delete
            // would close tab after tab: a repeat, as the keyboard marks it, closes nothing.
            if (HeldKey.IsRepeating(e))
            {
                e.Handled = true;
                return;
            }

            // The pane is the one the close answers once its admission is over (Codex round 1
            // on 46-89): while an unsaved tab's save runs, the reader can go on to another tab.
            if (workspace.CloseTabFromTheStrip(focused) is { ActiveTab: WorkspaceTabViewModel next } group)
            {
                // After the tab control's own move, which takes the keys into the next tab's
                // header when the closed tab held them. A newer landing supersedes this one,
                // keys the reader took out of the pane during a prompt stay there, and so do
                // keys in a note's text.
                _ = _editorLandings.Withdraw();
                _ = _focusRequests.Post(Dispatcher, DispatcherPriority.Input, () =>
                {
                    if (IsStillTheLandingTab(group, next) && KeysAreInTabGroup(group) != false && !KeysAreInANotesText())
                    {
                        _ = FocusActiveTabItem(group);
                    }
                });
            }

            e.Handled = true;
        }
    }

    /// <summary>W7-7 (R-3): Escape in the Files filter
    /// field is a user clear — the Clear filter button's and the palette's
    /// Clear Sidebar Filter — while a filter or tag scope is active; with
    /// nothing filtering the key is left unhandled for the window's own
    /// Escape. The <c>windows.sidebarFilter.clear</c> chord row
    /// (<c>ChordScope.SidebarFilter</c>); the field's HelpText speaks it
    /// (contract 39 N-1).</summary>
    private void SidebarFilterTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (e.Key == Key.Escape && modifiers == ModifierKeys.None
            && _viewModel.FileSidebar is FilesSidebarViewModel { IsFilterActive: true } sidebar)
        {
            sidebar.ClearFilterCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>#1272: the focused Files filter field owns an unmodified
    /// Escape while a filter or tag scope is active — its clear route
    /// (<see cref="SidebarFilterTextBox_PreviewKeyDown"/>) runs ahead of the
    /// window's import cancellation.</summary>
    private bool FilterFieldOwnsEscape() =>
        SidebarFilterTextBox.IsKeyboardFocusWithin
        && _viewModel.FileSidebar is FilesSidebarViewModel { IsFilterActive: true };

    /// <summary>#1272: the inline rename box owns an unmodified Escape while
    /// a row is being renamed in it — keyboard focus in the box, with a row
    /// F2 can rename selected (F2's own gate) — so its rename cancel
    /// (<see cref="SidebarMutationNameTextBox_PreviewKeyDown"/>) runs ahead
    /// of the window's import cancellation. With no such row the box only
    /// names a new item, and once the rename has ended focus is back in the
    /// tree: either way the import keeps the key.</summary>
    /// <remarks>Plan 47 CB-46 (#1955): the row is
    /// the file the box names (<see cref="FilesSidebarViewModel.NameBoxNamesAFile"/>),
    /// the row F2, a selection or the keys filled it from, while a list holds
    /// its row, shown or not.</remarks>
    private bool RenameBoxOwnsEscape() =>
        SidebarMutationNameTextBox.IsKeyboardFocusWithin
        && _viewModel.FileSidebar?.NameBoxNamesAFile == true;

    /// <summary>#1272 (codex round 2 on the follow-up): an open modal
    /// surface owns an unmodified Escape — the overlays (palette, search,
    /// Quick Open, the canvas sheets) take it earlier in
    /// <see cref="Window_PreviewKeyDown"/>, and every other sheet (the
    /// template picker and flow, Move To, the property and citation
    /// sheets…) dismisses through its own route (contract 30 T3/TR-7), so
    /// the import never cancels from behind a scrim.</summary>
    private bool ModalSurfaceOwnsEscape() => OpenModalSurface is not null;

    /// <summary>#1272 (codex round 2 on the follow-up): WPF menu mode owns an
    /// unmodified Escape — the key comes from an item of the menu bar or one
    /// of its open submenus, the menu routes that traverse this window
    /// handler, and the menu's own handling closes the open menu or leaves
    /// menu mode (W7-6 §4) instead of the import being cancelled underneath
    /// it. A context menu needs no yield here: its keys stay inside its
    /// Popup's route and never reach this handler, and WPF dismisses it
    /// natively.</summary>
    private static bool MenuModeOwnsEscape(KeyEventArgs e)
    {
        for (DependencyObject? node = e.OriginalSource as DependencyObject; node is not null; node = ParentOf(node))
        {
            if (node is System.Windows.Controls.Primitives.MenuBase or MenuItem)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>CB-19: a combo box whose list is open owns Escape and Enter
    /// (Escape closes the list, Enter chooses the highlighted row), so a
    /// tunnelling handler above it stands down: the four sheets' handlers and
    /// the window's import cancel see the key before the list does. A list's
    /// keys come from its popup, and the walk climbs out of it through the
    /// popup's logical parent; it climbs ancestors only, so a sibling's open
    /// list is never met.</summary>
    private static bool OpenComboListOwnsKey(KeyEventArgs e)
    {
        for (DependencyObject? node = e.OriginalSource as DependencyObject; node is not null; node = ParentOf(node))
        {
            if (node is ComboBox { IsDropDownOpen: true })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>W7-7 (R-3, spec review round 21): the Clear filter button
    /// disables itself once the filter is cleared, so its own invocation
    /// hands the keys to the filter field — focus never stays on a disabled
    /// control. Click is raised before the button's command runs, so the
    /// field already has focus when the button turns disabled.</summary>
    private void SidebarFilterClear_Click(object sender, RoutedEventArgs e) =>
        _ = SidebarFilterTextBox.Focus();

    private void Tags_SelectedItemChanged(
        object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is SidebarTagViewModel tag)
        {
            _viewModel.FileSidebar?.ActivateTag(tag);
        }
    }

    private void QuickSwitcherSearch_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        QuickSwitcherViewModel? switcher = _viewModel.QuickSwitcher;
        if (switcher is null)
        {
            return;
        }

        // CB-35: no arrow branch here. The window's tunnelling route takes Down and Up first
        // while Quick Open is open (HandleQuickSwitcherKey) and marks them handled, so the
        // field's own handler never saw them.
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            // The window's route takes Escape first as well; if this ever ran, it would close
            // as the reader's Escape does, settling (CB-35).
            switcher.DismissByTheReader();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            WorkspaceOpenTarget target = Keyboard.Modifiers switch
            {
                ModifierKeys.Control => WorkspaceOpenTarget.NewTab,
                ModifierKeys.Control | ModifierKeys.Alt => WorkspaceOpenTarget.SplitRight,
                ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift => WorkspaceOpenTarget.SplitDown,
                ModifierKeys.None => WorkspaceOpenTarget.CurrentTab,
                _ => WorkspaceOpenTarget.CurrentTab,
            };
            switcher.OpenSelected(target);
            e.Handled = true;
        }
    }

    private void QuickSwitcherResults_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only a double-click on a RESULT opens (codex PR 4's final check,
        // the audit of every double-click over a list): one on the empty
        // area below the results opened the current result, never clicked.
        // A pressed result is the current one by then.
        if (sender is ItemsControl results && SelectorFocus.ClickedItem(results, e.OriginalSource) is null)
        {
            return;
        }

        _viewModel.QuickSwitcher?.OpenSelected(WorkspaceOpenTarget.CurrentTab);
        e.Handled = true;
    }

    // ---- W4-2 link/structure leaf activation (#734). Double-click or
    // Enter opens; the Ctrl variant opens a new tab (mac's Cmd-click,
    // spelled as the Quick Open convention); the context menu adds the
    // split target (mac #457). Outline activation scrolls the current
    // note, so it has no open-target variants.

    private RightPanePanelsViewModel? PanelsViewModel => _viewModel.Workspace?.Panels;

    private static WorkspaceOpenTarget PanelModifierTarget() =>
        (Keyboard.Modifiers & ModifierKeys.Control) != 0
            ? WorkspaceOpenTarget.NewTab
            : WorkspaceOpenTarget.CurrentTab;

    private void PanelBacklinks_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Activate the CLICKED row only — a double-click on empty
        // chrome must not open whatever happened to be selected
        // (adversarial round 8; same contract as the context menus).
        if (PanelRowTargeting.TargetRowAt(
                PanelBacklinksList, e.OriginalSource, pointerRequest: true)
            && PanelBacklinksList.SelectedItem is BacklinkRowViewModel row)
        {
            PanelsViewModel?.OpenBacklink(row, PanelModifierTarget());
            e.Handled = true;
        }
    }

    // W7-7 PR 4 (#1247; codex round 7 finding 2): every key below acts on
    // the row that holds the keys — a landing focuses a row without
    // selecting it — and on the selection only when no row does
    // (SelectorFocus.FocusedOrSelectedItem, FocusedRowCensus).
    private void PanelBacklinks_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter
            && SelectorFocus.FocusedOrSelectedItem(PanelBacklinksList) is BacklinkRowViewModel row)
        {
            PanelsViewModel?.OpenBacklink(row, PanelModifierTarget());
            e.Handled = true;
        }
    }

    private void PanelBacklinks_ContextMenuOpening(
        object sender, ContextMenuEventArgs e) =>
        PanelList_ContextMenuOpening(PanelBacklinksList, e);

    private void PanelOutgoingLinks_ContextMenuOpening(
        object sender, ContextMenuEventArgs e)
    {
        PanelList_ContextMenuOpening(PanelOutgoingLinksList, e);
        if (e.Handled)
        {
            return;
        }
        // Row targeted — now gate the items to what this row can
        // actually honor (round 3: external rows advertised tab and
        // split actions that launch the browser regardless).
        if (SelectorFocus.FocusedOrSelectedItem(PanelOutgoingLinksList)
                is not OutgoingLinkRowViewModel row
            || !PanelRowTargeting.ComposeOutgoingMenu(
                PanelOutgoingLinksList.ContextMenu, row))
        {
            e.Handled = true;
        }
    }

    private static void PanelList_ContextMenuOpening(
        ListBox list, ContextMenuEventArgs e)
    {
        // Pointer-invoked menus act on the CLICKED row; keyboard
        // requests (cursor coordinates -1) keep the selection but
        // refuse to open over nothing (adversarial round 2).
        bool pointerRequest = e.CursorLeft >= 0 || e.CursorTop >= 0;
        if (!PanelRowTargeting.TargetRowAt(
            list, e.OriginalSource, pointerRequest))
        {
            e.Handled = true;
        }
    }

    private void PanelBacklinksOpen_Click(object sender, RoutedEventArgs e) =>
        OpenSelectedBacklink(WorkspaceOpenTarget.CurrentTab);

    private void PanelBacklinksOpenNewTab_Click(object sender, RoutedEventArgs e) =>
        OpenSelectedBacklink(WorkspaceOpenTarget.NewTab);

    private void PanelBacklinksOpenSplit_Click(object sender, RoutedEventArgs e) =>
        OpenSelectedBacklink(WorkspaceOpenTarget.SplitRight);

    private void OpenSelectedBacklink(WorkspaceOpenTarget target)
    {
        if (PanelBacklinksList.SelectedItem is BacklinkRowViewModel row)
        {
            PanelsViewModel?.OpenBacklink(row, target);
        }
    }

    private void PanelOutgoingLinks_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PanelRowTargeting.TargetRowAt(
                PanelOutgoingLinksList, e.OriginalSource, pointerRequest: true)
            && PanelOutgoingLinksList.SelectedItem is OutgoingLinkRowViewModel row)
        {
            PanelsViewModel?.OpenOutgoingLink(row, PanelModifierTarget());
            e.Handled = true;
        }
    }

    private void PanelOutgoingLinks_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter
            && SelectorFocus.FocusedOrSelectedItem(PanelOutgoingLinksList) is OutgoingLinkRowViewModel row)
        {
            PanelsViewModel?.OpenOutgoingLink(row, PanelModifierTarget());
            e.Handled = true;
        }
    }

    private void PanelOutgoingLinksOpen_Click(object sender, RoutedEventArgs e) =>
        OpenSelectedOutgoingLink(WorkspaceOpenTarget.CurrentTab);

    private void PanelOutgoingLinksOpenNewTab_Click(object sender, RoutedEventArgs e) =>
        OpenSelectedOutgoingLink(WorkspaceOpenTarget.NewTab);

    private void PanelOutgoingLinksOpenSplit_Click(object sender, RoutedEventArgs e) =>
        OpenSelectedOutgoingLink(WorkspaceOpenTarget.SplitRight);

    private void PanelOutgoingLinksOpenBrowser_Click(object sender, RoutedEventArgs e) =>
        OpenSelectedOutgoingLink(WorkspaceOpenTarget.CurrentTab);

    private void OpenSelectedOutgoingLink(WorkspaceOpenTarget target)
    {
        if (PanelOutgoingLinksList.SelectedItem is OutgoingLinkRowViewModel row)
        {
            PanelsViewModel?.OpenOutgoingLink(row, target);
        }
    }

    private void PanelOutline_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PanelRowTargeting.TargetRowAt(
                PanelOutlineList, e.OriginalSource, pointerRequest: true)
            && PanelOutlineList.SelectedItem is OutlineRowViewModel row)
        {
            PanelsViewModel?.OpenHeading(row);
            e.Handled = true;
        }
    }

    private void PanelOutline_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter
            && SelectorFocus.FocusedOrSelectedItem(PanelOutlineList) is OutlineRowViewModel row)
        {
            PanelsViewModel?.OpenHeading(row);
            e.Handled = true;
        }
    }

    // ---- W4-3: tasks + tasks-review leaf handlers ----

    private TasksReviewViewModel? TasksReviewViewModel =>
        _viewModel.Workspace?.TasksReview;

    /// <summary>The clicked-row contract (W4-2 rounds 5-8) plus the
    /// task keyboard model: Enter activates (scroll/open), Space
    /// toggles the selected row — the reading-surface convention.</summary>
    private void PanelTasks_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox list
            && PanelRowTargeting.TargetRowAt(list, e.OriginalSource, pointerRequest: true)
            && list.SelectedItem is NoteTaskRowViewModel row)
        {
            PanelsViewModel?.OpenTask(row);
            e.Handled = true;
        }
    }

    private void PanelTasks_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ListBox list
            || SelectorFocus.FocusedOrSelectedItem(list) is not NoteTaskRowViewModel row)
        {
            return;
        }
        if (e.Key == Key.Enter)
        {
            PanelsViewModel?.OpenTask(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Space)
        {
            PanelsViewModel?.ToggleTask(row);
            e.Handled = true;
        }
    }

    private void PanelTaskCheckbox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box)
        {
            return;
        }
        // Revert WPF's optimistic flip: the row re-renders from the
        // refreshed task data once the toggle lands (the
        // reading-surface checkbox convention).
        box.IsChecked = box.IsChecked != true;
        if (box.DataContext is NoteTaskRowViewModel row)
        {
            PanelsViewModel?.ToggleTask(row);
        }
        e.Handled = true;
    }

    private void PanelReview_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PanelRowTargeting.TargetRowAt(
                PanelReviewList, e.OriginalSource, pointerRequest: true)
            && PanelReviewList.SelectedItem is ReviewTaskRowViewModel row)
        {
            TasksReviewViewModel?.OpenRow(row);
            e.Handled = true;
        }
    }

    private void PanelReview_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (SelectorFocus.FocusedOrSelectedItem(PanelReviewList) is not ReviewTaskRowViewModel row)
        {
            return;
        }
        if (e.Key == Key.Enter)
        {
            TasksReviewViewModel?.OpenRow(row);
            e.Handled = true;
        }
        else if (e.Key == Key.Space)
        {
            TasksReviewViewModel?.ToggleTask(row);
            e.Handled = true;
        }
    }

    private void PanelReviewCheckbox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box)
        {
            return;
        }
        box.IsChecked = box.IsChecked != true;
        if (box.DataContext is ReviewTaskRowViewModel row)
        {
            TasksReviewViewModel?.ToggleTask(row);
        }
        e.Handled = true;
    }

    private void PanelReviewLoadMore_Click(object sender, RoutedEventArgs e) =>
        TasksReviewViewModel?.LoadMore();

    private void PanelEmbedView_Loaded(object sender, RoutedEventArgs e)
    {
        // The shared card renderer's Jump seam for hosts without an
        // editor coordinator: route to the panel navigation (which
        // announces "Opened embed source" — the mac verb).
        ((EditorEmbedPreviewView)sender).JumpToSource =
            path => PanelsViewModel?.OpenEmbedSource(path);
    }

    private void WorkspaceContent_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_viewModel.Workspace is not WorkspaceViewModel workspace
            || e.OriginalSource is not DependencyObject focused)
        {
            return;
        }

        WorkspaceGroupViewModel? group = FindAncestorDataContext<WorkspaceGroupViewModel>(focused);
        if (group is not null)
        {
            workspace.SelectGroupFromKeyboardFocus(group);
        }
    }

    private void FocusFilter_Click(object sender, RoutedEventArgs e)
    {
        RevealFilesSidebar();
        SidebarFilterTextBox.Focus();
        SidebarFilterTextBox.SelectAll();
    }

    /// <summary>DS-7: a route that needs the Files pane shows it first, laid out so that
    /// it can take the keys. A fallback doesn't: it isn't what the reader asked for.</summary>
    private void RevealFilesSidebar()
    {
        if (_viewModel.Workspace is { IsFilesSidebarVisible: false } workspace)
        {
            workspace.IsFilesSidebarVisible = true;
            WorkspaceColumns.UpdateLayout();
        }
    }

    private void QuickOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.QuickSwitcher is not { IsOpen: false } switcher)
        {
            return;
        }

        _focusBeforeSwitcher ??= Keyboard.FocusedElement;
        switcher.Open();
        e.Handled = true;
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        _windowPlacement.Restore();
    }

    /// <summary>Every <c>Closing</c> handler, <see cref="Window_Closing"/>
    /// included, runs inside this, with <see cref="_windowClosing"/> set.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        _windowClosing = true;
        try
        {
            base.OnClosing(e);
        }
        finally
        {
            _windowClosing = false;
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_viewModel.PrepareForApplicationClose())
        {
            e.Cancel = true;
            return;
        }

        _windowPlacement.Save();
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        // WB-9 (red team): a request parked when the window closes is
        // dropped; a release posted before the close finds the flag.
        _windowClosed = true;
        _parkedExternalActivation = null;
        _externalActivationParked = false;
        _viewModel.RecentVaultsChanged -= ViewModel_RecentVaultsChanged;
        _viewModel.ReturnedToWelcome -= ViewModel_ReturnedToWelcome;
        _viewModel.WorkspaceReady -= ViewModel_WorkspaceReady;
        _viewModel.QuickSwitcherDismissed -= ViewModel_QuickSwitcherDismissed;
        _viewModel.WorkspaceFocusBoundaryRequested -= ViewModel_WorkspaceFocusBoundaryRequested;
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _viewModel.WorkspaceCloseDecided -= ExternalActivationHold_Ended;
        _viewModel.OpenSettled -= ExternalActivationHold_Ended;
        if (_sealReleaseSource is { } palette)
        {
            palette.SealReleased -= ExternalActivationHold_Ended;
        }

        ObserveQuickSwitcher(null);
        ObserveWorkspace(null);
        ObserveFileSidebar(null);
        _editorLandings.Dispose();
        _modalLoops.Dispose();
        _viewModel.Dispose();
    }

    private void FocusActiveEditorPane()
    {
        if (_viewModel.Workspace is not WorkspaceViewModel workspace)
        {
            return;
        }

        // W7-7 PR 8 (R-10): the pane is announced ONCE, when focus is really
        // in the stop — at once, when a held landing seats, or after the
        // fallback a refused one takes — never while its content is arriving.
        LandEditorForRoute(workspace.ActiveGroup, workspace.AnnounceActivePaneFocus);
    }

    /// <summary>
    /// W7-7 PR 8 (#1253, contract R-10): an editor landing a ROUTE asks for —
    /// every caller but the F6 ring: the focus funnel behind every open (Quick
    /// Open's commit and a reading link's navigation among them), the reading
    /// toggle, tab cycling and pane moves; the switcher's committed dismissal;
    /// and the close fallbacks (<see cref="FocusActiveEditorPane"/>). It
    /// supersedes whatever landing the window holds. OD-12: the one entry
    /// creates nothing while a modal surface is open — the modal owns the
    /// keys, and nothing may seat beneath it. Its refusal — now, or later when
    /// a held landing's content fails, is torn down while current or will not
    /// take focus — falls back to the tab strip, else the Files region: its
    /// tree, or its filter field when a filter is active
    /// (<see cref="FallBackFromEditor"/>), guarded to the same tab with no
    /// modal open (<see cref="RouteFallback"/>): focus is never left on the
    /// window root or a closed overlay, and never moved beneath a modal.
    /// <paramref name="onLanded"/> is spoken once focus is in the stop or on
    /// the tab's own item, or — for an EMPTY pane, which has neither — in the
    /// Files region, its tree or its filter field (owner decisions 2026-09-28:
    /// the line tells the reader nothing is open, R-1's fourth launch line; and
    /// 2026-09-29: the filter field is the same Files fallback, and the line is
    /// just as true there). Never from the Files region when the pane has a
    /// tab whose stop was refused, and never when nothing took focus.
    /// </summary>
    private void LandEditorForRoute(WorkspaceGroupViewModel group, Action? onLanded)
    {
        _ = _editorLandings.Withdraw();
        WorkspaceTabViewModel? tab = group.ActiveTab;
        Action refused = RouteFallback(group, tab, onLanded);
        ShellRegionLanding landing = FocusEditorPane(group, onLanded, refused, forTheRing: false);
        if (landing == ShellRegionLanding.Refused)
        {
            refused();
            return;
        }

        if (landing == ShellRegionLanding.Landed)
        {
            onLanded?.Invoke();
        }
    }

    /// <summary>A route's refusal (R-10): only while the reader is still where
    /// the route put them — the same group and tab, no modal over it — the
    /// fallback runs, and <paramref name="onLanded"/> is spoken only when it
    /// took the tab's own item, or when the pane is EMPTY and it landed in the
    /// Files region — its tree, or its filter field when a filter is active
    /// (owner decisions 2026-09-28 and 2026-09-29). A pane with a tab whose
    /// stop was refused says nothing from the Files region (codex PR 8 round
    /// 6): its line would name a tab the reader is not on.</summary>
    private Action RouteFallback(WorkspaceGroupViewModel group, WorkspaceTabViewModel? tab, Action? onLanded) =>
        () =>
        {
            if (IsStillTheLandingTab(group, tab)
                && FallBackFromEditor(group, tab) switch
                {
                    EditorFallback.TabItem => true,
                    EditorFallback.Files => tab is null,
                    _ => false,
                })
            {
                onLanded?.Invoke();
            }
        };

    /// <summary>Whether a refused route landing still owns where the reader
    /// is: <paramref name="group"/> is the active group, <paramref name="tab"/>
    /// its active tab, and no modal holds the keys — neither a modal surface
    /// nor a modal loop over the shell (#1275's monitor).</summary>
    private bool IsStillTheLandingTab(WorkspaceGroupViewModel group, WorkspaceTabViewModel? tab) =>
        IsStillWhereAsked(group, tab) && OpenModalSurface is null && !_modalLoops.IsModalLoopActive;

    /// <summary>
    /// W7-7 PR 8 (#1253, contract R-10; OD-12's one entry): THE editor landing
    /// — the one place an editor landing request is created, for the F6 ring,
    /// every route and a canvas jump (<paramref name="canvasNode"/>). Nothing
    /// is created while a modal holds the keys: a modal surface open, or a
    /// modal loop over the shell — a message box it owns, a common dialog, a
    /// WPF <c>ShowDialog</c> (#1275's monitor). Its callers first let go of
    /// the editor landing the window holds (one at most, whoever asked); it
    /// lands the active tab's stop by kind and answers LANDED (focus is in the
    /// stop now), PENDING (held by the window's slot — a canvas or graph
    /// request owned before it is raised: its content, surface or row
    /// container is still to come; it then ends seated —
    /// <paramref name="onLanded"/> — refused — <paramref name="onRefused"/> —
    /// or cancelled, silently) or REFUSED (the stop cannot be taken; nothing
    /// is held and nothing moved, so the caller goes on: the ring to the next
    /// region, a route to its fallback).
    /// </summary>
    private ShellRegionLanding FocusEditorPane(
        WorkspaceGroupViewModel group, Action? onLanded, Action onRefused, bool forTheRing, string? canvasNode = null)
    {
        if (OpenModalSurface is not null || _modalLoops.IsModalLoopActive)
        {
            return ShellRegionLanding.Refused;
        }
        // W6-1 PR A (contract A14) and W6-2 PR C (rule F, Term F6): a canvas
        // or graph tab's focus belongs to its surface, which seats the row,
        // the board, the banner or the state host through the document's
        // addressed landing — asked FIRST, so no fallback below takes focus
        // back off what the surface seats (<see cref="LandDocument"/> raises
        // the request, under the window's slot).
        if (group.ActiveTab is { } documentTab && (documentTab.IsCanvas || documentTab.IsGraph))
        {
            return LandDocument(group, documentTab, onLanded, onRefused, forTheRing, canvasNode);
        }
        WorkspaceTabViewModel? activeTab = group.ActiveTab;
        if (activeTab is null)
        {
            return ShellRegionLanding.Refused;
        }
        // A reading-mode tab's editor is COLLAPSED (the template swaps the two
        // by visibility), so its stop is the reading surface (record F10). It
        // lands at once on an applied, current projection, and otherwise holds
        // the landing for the content — never focusing the loading
        // placeholder; a reader already inside a surface that is not ready (an
        // in-place navigation swapped the note under them) waits on this tab's
        // item, so the landing is an arrival NVDA speaks.
        if (activeTab.IsReadingMode)
        {
            if (ReadingSurfaceOf(activeTab) is not { IsVisible: true, IsEnabled: true } surface
                || !surface.RequestFocusLanding(
                    onLanded, onRefused, parkWhileUnready: () => FocusActiveTabItem(group)))
            {
                return ShellRegionLanding.Refused;
            }
            if (surface.HeldFocusLanding is { } held)
            {
                // Held by the window's slot (OD-12), after the park: the park is
                // this landing's own move, made before it is held.
                _editorLandings.Hold(new HeldEditorLanding(
                    target: () => surface,
                    isLive: () => ReferenceEquals(surface.HeldFocusLanding, held),
                    withdraw: () => surface.CancelFocusLanding(held),
                    stillWhereAsked: () => IsStillWhereAsked(group, activeTab),
                    scope: LandingScope(group),
                    ringRegion: forTheRing ? ShellRegionKind.Editor : null));
                return ShellRegionLanding.Pending;
            }
            return ShellRegionLanding.Landed;
        }
        // W7-7 PR 4b (#1247, R-5; the sweep's G20): a Base, saved-query or
        // dashboard tab lands IN its surface — its current or first row or
        // cell, else its quick filter — not on its tab header, which F6
        // then read as a refusal of the editor region.
        if (activeTab is { IsBaseVisible: true }
            && FindVisualDescendants<Bases.BaseSurfaceView>(ContentPaneBorder)
                .FirstOrDefault(surface => ReferenceEquals(surface.Tab, activeTab) && surface.IsVisible) is { } baseSurface
            && baseSurface.LandInSurface())
        {
            return ShellRegionLanding.Landed;
        }
        if (activeTab is { IsDashboardVisible: true }
            && FindVisualDescendants<Bases.DashboardSurfaceView>(ContentPaneBorder)
                .FirstOrDefault(surface => ReferenceEquals(surface.DataContext, activeTab) && surface.IsVisible) is { } dashboard
            && dashboard.LandInSurface())
        {
            return ShellRegionLanding.Landed;
        }
        SlateTextEditor? editor = FindVisualDescendants<SlateTextEditor>(ContentPaneBorder)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, activeTab));
        return editor is { IsVisible: true, IsEnabled: true } && editor.FocusInputOwner()
            ? ShellRegionLanding.Landed
            : ShellRegionLanding.Refused;
    }

    /// <summary>
    /// A refused editor landing's fallback for a route: the tab strip's stop
    /// for the tab, else the tab control's selected or first tab, else the
    /// Files region's landing — its tree's row, or its filter field when a
    /// filter is active (W7-7 PR 4, R-5: never a bare container) — answering
    /// which took focus. W7-5 (#1239): an EMPTY tab control refuses focus (its
    /// Focusable follows HasItems, WorkspaceTemplates.xaml), so the last resort
    /// is the Files tree: the owner's launch landing when nothing is open, and
    /// the one region that always has something to say. Landing on the bare
    /// TabControl gave NVDA "Workspace tabs tab control" and let Down arrow
    /// wander into the menu bar. OD-12 (codex round 6's note): a group whose
    /// tab control is not realized still tries the Files tree, and the answer
    /// is what decides whether the route's line is spoken.
    /// </summary>
    private EditorFallback FallBackFromEditor(WorkspaceGroupViewModel group, WorkspaceTabViewModel? activeTab)
    {
        TabControl? tabs = FindVisualDescendants<TabControl>(ContentPaneBorder)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, group));
        if (tabs is not null)
        {
            tabs.UpdateLayout();
            if (activeTab is not null
                && tabs.ItemContainerGenerator.ContainerFromItem(activeTab) is TabItem selectedTab
                && selectedTab.Focus())
            {
                return EditorFallback.TabItem;
            }

            // W7-7 PR 4 (#1247, R-5): a tab control that HAS tabs lands on
            // one, never the bare control — its selected tab, else its first.
            if (SelectorFocus.FocusFirstOrSelectedItem(tabs))
            {
                return EditorFallback.TabControl;
            }
        }

        // The Files region's landing (W7-7 PR 4, R-5 as the owner amended it):
        // the selected file's row, else the first row UNSELECTED — never the
        // bare tree.
        return LandOnFilesTree() ? EditorFallback.Files : EditorFallback.None;
    }

    /// <summary>Where a refused route landing's fallback put the reader.</summary>
    private enum EditorFallback
    {
        None,
        TabItem,
        TabControl,

        /// <summary>The Files region: its tree, or its filter field when a
        /// filter is active.</summary>
        Files,
    }

    /// <summary>The tab bar's stop for <paramref name="group"/>'s active tab
    /// (R-10: where a reader inside a reading surface waits while the content
    /// replacing what they were reading arrives).</summary>
    private bool FocusActiveTabItem(WorkspaceGroupViewModel group)
    {
        TabControl? tabs = FindVisualDescendants<TabControl>(ContentPaneBorder)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, group));
        if (tabs is null || group.ActiveTab is not { } activeTab)
        {
            return false;
        }

        tabs.UpdateLayout();
        return tabs.ItemContainerGenerator.ContainerFromItem(activeTab) is TabItem item && item.Focus();
    }

    /// <summary>Plan 47 CB-46 (#2249): where the keys are for <paramref name="group"/>'s pane:
    /// true on its strip or in its open tab, false on a live element anywhere else, null on
    /// nothing, on the bare window or on an element no longer shown (a prompt's keys not given
    /// back yet, or a closed tab's). Plan 47 CB-46 (#2249; Codex round 1 on 46-89): with the
    /// palette open they are in the palette, outside every pane, so a close the palette runs asks
    /// for no landing, and the palette's own restore gives the keys back once it closes. Read
    /// live: while a close waits on a save, UI Automation can move the keys past the palette's
    /// seal, and they stay where it put them.</summary>
    private bool? KeysAreInTabGroup(WorkspaceGroupViewModel group)
    {
        IInputElement? keys = Keyboard.FocusedElement;
        // Null is "not elsewhere": after a message box the keys are on nothing until WPF gives them back.
        if (keys is not (UIElement { IsVisible: true } or ContentElement) || ReferenceEquals(keys, this))
        {
            return null;
        }

        return ReferenceEquals(FindAncestorDataContext<WorkspaceGroupViewModel>((DependencyObject)keys), group);
    }

    /// <summary>Plan 47 CB-46 (#2249; Codex round 1 on 46-89): whether the keys are in a
    /// note's text or its reading view, where a strip landing gives way.</summary>
    private static bool KeysAreInANotesText()
    {
        for (DependencyObject? node = Keyboard.FocusedElement as DependencyObject; node is not null; node = ParentOf(node))
        {
            if (node is SlateTextEditor or Reading.ReadingSurface)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The reading surface showing <paramref name="tab"/> (R-10):
    /// one per tab control, shared by its tabs, so the DataContext names the
    /// tab it shows now.</summary>
    private Reading.ReadingSurface? ReadingSurfaceOf(WorkspaceTabViewModel tab) =>
        FindVisualDescendants<Reading.ReadingSurface>(ContentPaneBorder)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, tab));

    internal static T? FindAncestorDataContext<T>(DependencyObject current)
        where T : class
    {
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: T elementMatch })
            {
                return elementMatch;
            }
            if (current is FrameworkContentElement { DataContext: T contentMatch })
            {
                return contentMatch;
            }

            // Keyboard focus can land on a CONTENT element — a Hyperlink
            // inside the reading view's document was the first (found as
            // an unhandled-exception crash on link focus, 2026-07-26:
            // VisualTreeHelper.GetParent throws for non-Visuals). Walk
            // content elements logically until the tree re-enters a
            // Visual, then continue visually.
            current = current switch
            {
                FrameworkElement element =>
                    element.Parent ?? element.TemplatedParent
                        ?? VisualTreeHelper.GetParent(current),
                FrameworkContentElement content =>
                    content.Parent ?? LogicalTreeHelper.GetParent(content),
                System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D =>
                    VisualTreeHelper.GetParent(current),
                _ => LogicalTreeHelper.GetParent(current),
            };
        }

        return null;
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T descendant in FindVisualDescendants<T>(child))
            {
                yield return descendant;
            }
        }
    }
}
