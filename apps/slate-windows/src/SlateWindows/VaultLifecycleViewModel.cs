// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Threading;
using SlateWindows.Commands;
using SlateWindows.Search;
using uniffi.slate_uniffi;

namespace SlateWindows;

internal enum VaultCloseDecision
{
    SaveAll,
    Discard,
    Cancel,
}

/// <summary>#1280 (codex round 2a): what a workspace teardown decided. What
/// is spoken for it depends on the route that asked for it
/// (<see cref="TeardownRoute"/>).</summary>
internal enum WorkspaceTeardown
{
    /// <summary>The close was refused; the vault stays open.</summary>
    Refused,

    /// <summary>Nothing was left unsaved (a save the teardown settled may
    /// have made it so).</summary>
    Closed,

    /// <summary>The user chose Save All and every note saved.</summary>
    ClosedAllSaved,

    /// <summary>The user chose to discard the unsaved edits.</summary>
    ClosedChangesDiscarded,

    /// <summary>WB-29 §4: closed with the dirty buffers kept, not saved.</summary>
    ClosedKept,

    /// <summary>WB-29 §4 (owner call D-1): the store could not finish, and
    /// the reader chose to close and keep whatever it still holds.</summary>
    ClosedCopiesKept,
}

/// <summary>WB-29 §4 (owner call D-1): the discard-pending prompt's choices.</summary>
internal enum DiscardPendingDecision
{
    TryAgain,
    CloseKeepingCopies,
    Cancel,
}

/// <summary>#1280 (owner decision, codex round 2b): what asked for a
/// workspace teardown. Only the explicit close speaks a close line.</summary>
internal enum TeardownRoute
{
    /// <summary>Close Vault: the user returns to the welcome screen.</summary>
    Close,

    /// <summary>Opening a vault — over an open one, or with none open; the
    /// open speaks VaultOpened.</summary>
    Switch,

    /// <summary>The application window closing.</summary>
    ApplicationClose,
}

/// <summary>
/// Owns the Windows vault lifecycle. The active FFI session remains alive for
/// the complete open-vault state; callbacks only enqueue work for the UI
/// thread and never synchronously re-enter the session.
/// </summary>
/// <remarks>
/// It is also the command bridge's <see cref="ISlateCommandHost"/> (contract
/// P17): registered actions resolve live state through it at invoke time
/// instead of capturing a workspace, so vault open and close never mutate
/// the registry. The interface names members this type already exposed —
/// implementing it added no surface.
/// </remarks>
internal sealed partial class VaultLifecycleViewModel
    : INotifyPropertyChanged, IDisposable, ISlateCommandHost
{
    private readonly Func<Task<string?>> _pickVault;
    private readonly Func<string, Task<VaultSession>> _openSession;
    private readonly Func<RecentVault, Task<bool>> _confirmRemoveMissingRecent;
    private readonly Action<Action> _enqueueUi;
    private readonly Action<A11yEvent> _announce;
    private readonly Action<RenderedAnnouncement> _announceRendered;
    private readonly Action<string> _copyText;
    private readonly Func<VaultCloseDecision> _confirmUnsavedClose;
    private readonly Func<DiscardPendingDecision> _confirmDiscardPending;
    private readonly Func<WorkspaceTabViewModel, WorkspaceItemState, WorkspaceDirtyNavigationDecision>
        _confirmDirtyNavigation;
    private readonly Func<WorkspaceTabViewModel, WorkspaceDirtyNavigationDecision>
        _confirmDirtyClose;
    private readonly Func<string, bool> _confirmDestructive;
    private readonly Func<Task<IReadOnlyList<string>>> _pickImportSources;
    private readonly RecentVaultsStore _recentVaultsStore;
    private readonly ScanAnnouncementGate _scanAnnouncements;
    private readonly SynchronizationContext? _filterUiContext;
    private readonly SynchronizationContext? _treeUiContext;
    private readonly Func<Action, CancellationToken, Task>? _treeWorker;
    private readonly Func<Action, CancellationToken, Task>? _filterWorker;
    private readonly Func<Action, CancellationToken, Task>? _importWorker;
    private readonly Func<Func<ScanReport>, Task<ScanReport>> _runSessionLoad;
    private readonly Func<Action, Task> _runSyncMarkerArm;
    private readonly TimeSpan? _syncMarkerDebounce;
    // W7-7 PR 7 (R-9): the rescan's clock and its core-call seam.
    private readonly Func<DateTimeOffset> _scanClock;
    private readonly IRescanCoreWorker _rescanWorker;
    private readonly int _uiThreadId;

    /// <summary>
    /// W4-8 (SD6/SDR-5): the once-per-vault-PATH announce gate, keyed
    /// by normalized vault root and deliberately never cleared.
    ///
    /// It lives here rather than on the workspace because it has to
    /// OUTLIVE the workspace: <c>CloseSession</c> disposes and nulls
    /// the workspace, and every open builds a fresh one, so a
    /// workspace-scoped gate re-arms on reopen and interrupts the
    /// reader again with a risk story that has not changed just
    /// because the vault was closed and reopened mid-session. The mac
    /// twin (<c>AppState.syncAnnouncedVaultPath</c>, AppState.swift
    /// :11549) makes the same call for the same reason, in the same
    /// words — but it is a single-slot LATCH, so switching away and
    /// back re-announces there and stays silent here (divergence
    /// SDD-6; a SET is the strictly quieter reading of "at most once
    /// per vault"). A different vault path re-arms; the same path
    /// stays silent, for the life of the process.
    ///
    /// Comparison follows the vault-root convention this file already
    /// uses for Recents (<c>RecentVaultsStore.Add/Remove</c> compare
    /// <c>Path.GetFullPath</c> results with
    /// <c>StringComparer.OrdinalIgnoreCase</c>), plus the trailing
    /// separator trim <see cref="SyncMarkerWatcher"/> applies, so
    /// <c>C:\Vault</c> and <c>c:\vault\</c> are one vault. It is a
    /// STRING key, not a filesystem identity: a vault reached through
    /// a substituted drive or a junction reads as a different vault
    /// and re-announces, which is the safe direction to be wrong in.
    ///
    /// Touched only from the announcement path, which runs on the UI
    /// context, so it needs no lock.
    /// </summary>
    private readonly HashSet<string> _announcedSyncVaultPaths =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dispatcher? _lifecycleDispatcher;
    private CommandPaletteViewModel? _palette;
    private PaletteCommandSource? _paletteSource;
    private readonly CommandPaletteRecentsStore? _paletteRecentsStore;
    private readonly ICommandPaletteWorkLane? _paletteLane;
    private SearchOverlayViewModel? _search;
    private readonly AsyncRelayCommand _openVaultCommand;
    private readonly AsyncRelayCommand _openRecentCommand;
    private readonly RelayCommand _closeVaultCommand;
    private readonly RelayCommand _toggleSearchCommand;
    private readonly RelayCommand _findInNoteCommand;
    private readonly RelayCommand _findInNoteChordCommand;

    private VaultSession? _session;
    private CancelToken? _scanCancel;
    private WorkspaceAssembly? _assembling;
    private ulong? _eventListenerToken;
    private UiProgressListener? _progressListener;
    private UiVaultEventListener? _eventListener;
    private int _generation;
    private bool _isVaultOpen;
    private bool _isBusy;
    private bool _isOpening;
    private string _vaultDisplayName = string.Empty;
    private string _vaultPath = string.Empty;
    private string _statusText = "No vault open.";
    private double _progressMaximum = 1;
    private double _progressValue;
    private bool _isProgressIndeterminate;
    private FilesSidebarViewModel? _fileSidebar;
    private WorkspaceViewModel? _workspace;
    private QuickSwitcherViewModel? _quickSwitcher;
    private Task _sessionLoadCompletion = Task.CompletedTask;
    private int _sidebarRefreshTicket;
    private int _debouncedSidebarRefreshes;
    // XB-11 (#1573, #1590; plan 45 XD1): a file change's tree refresh that a
    // close in progress skipped; a close that is refused re-issues it.
    private bool _refreshSkippedDuringClose;
    private int _fileChangesHandled;
    // W4-8 (SD8): the bounded sync-marker watch, owned by the vault
    // lifecycle for exactly the open-vault state.
    private SyncMarkerWatcher? _syncMarkerWatcher;

    public VaultLifecycleViewModel(
        Func<Task<string?>> pickVault,
        Action<Action> enqueueUi,
        Func<RecentVault, Task<bool>>? confirmRemoveMissingRecent = null,
        RecentVaultsStore? recentVaultsStore = null,
        Action<A11yEvent>? announce = null,
        Action<string>? copyText = null,
        Func<VaultCloseDecision>? confirmUnsavedClose = null,
        Func<DiscardPendingDecision>? confirmDiscardPending = null,
        Func<WorkspaceTabViewModel, WorkspaceItemState, WorkspaceDirtyNavigationDecision>?
            confirmDirtyNavigation = null,
        Func<WorkspaceTabViewModel, WorkspaceDirtyNavigationDecision>? confirmDirtyClose = null,
        Func<string, bool>? confirmDestructive = null,
        Func<Task<IReadOnlyList<string>>>? pickImportSources = null,
        Func<DateTimeOffset>? scanClock = null,
        SynchronizationContext? filterUiContext = null,
        SynchronizationContext? treeUiContext = null,
        Func<Action, CancellationToken, Task>? treeWorker = null,
        Func<Action, CancellationToken, Task>? filterWorker = null,
        Func<Action, CancellationToken, Task>? importWorker = null,
        Func<Func<ScanReport>, Task<ScanReport>>? sessionLoadWorker = null,
        Func<Action, Task>? syncArmWorker = null,
        TimeSpan? syncMarkerDebounce = null,
        Action<RenderedAnnouncement>? announceRendered = null,
        IRescanCoreWorker? rescanWorker = null,
        CommandPaletteRecentsStore? paletteRecentsStore = null,
        ICommandPaletteWorkLane? paletteLane = null,
        Func<string, Task<VaultSession>>? openSession = null)
    {
        _pickVault = pickVault;
        // WB-9 (#1319): the open's first phase, for the hosted facts that
        // park it; production opens the folder on the pool.
        _openSession = openSession ?? (root => Task.Run(() => VaultSession.OpenFilesystem(root)));
        // #1275: the palette's recents file and work lane, for the hosted
        // facts that park a recents write in the shipped shell — never the
        // user's %LOCALAPPDATA% file. Null in production.
        _paletteRecentsStore = paletteRecentsStore;
        _paletteLane = paletteLane;
        _enqueueUi = enqueueUi;
        _announce = announce ?? (_ => { });
        // W6-1 PR A (contract A5): the canvas coalescer queues RENDERED
        // lines, so it needs the dispatcher's rendered-pair overload.
        // Absent (headless facts) it is a no-op, the same shape the
        // event seam above already takes.
        _announceRendered = announceRendered ?? (_ => { });
        _copyText = copyText ?? (_ => { });
        _confirmUnsavedClose = confirmUnsavedClose ?? (() => VaultCloseDecision.Cancel);
        _confirmDiscardPending = confirmDiscardPending ?? (() => DiscardPendingDecision.Cancel);
        _confirmDirtyNavigation = confirmDirtyNavigation
            ?? ((_, _) => WorkspaceDirtyNavigationDecision.Cancel);
        _confirmDirtyClose = confirmDirtyClose
            ?? (_ => WorkspaceDirtyNavigationDecision.Cancel);
        _confirmDestructive = confirmDestructive ?? (_ => true);
        _pickImportSources = pickImportSources ?? (() => Task.FromResult<IReadOnlyList<string>>([]));
        _confirmRemoveMissingRecent = confirmRemoveMissingRecent
            ?? (_ => Task.FromResult(false));
        _recentVaultsStore = recentVaultsStore ?? new RecentVaultsStore();
        _scanAnnouncements = new ScanAnnouncementGate(scanClock);
        _scanClock = scanClock ?? (() => DateTimeOffset.UtcNow);
        _rescanWorker = rescanWorker ?? ThreadPoolRescanCoreWorker.Instance;
        // The lifecycle is built on the UI thread; the rescan core seam
        // refuses any call it would run here (locked decision 05 §4.1).
        _uiThreadId = Environment.CurrentManagedThreadId;
        _filterUiContext = filterUiContext;
        SynchronizationContext? currentUiContext = SynchronizationContext.Current;
        _lifecycleDispatcher = currentUiContext is DispatcherSynchronizationContext
            ? Dispatcher.CurrentDispatcher
            : null;
        _treeUiContext = treeUiContext
            ?? (currentUiContext is DispatcherSynchronizationContext ? currentUiContext : null);
        _treeWorker = treeWorker;
        _filterWorker = filterWorker;
        _importWorker = importWorker;
        _runSessionLoad = sessionLoadWorker ?? (work => Task.Run(work));
        // W4-8 (SD4/SDR-2): the marker arm is filesystem I/O, so it
        // rides its own hop off the dispatcher; injectable for the
        // interleave facts, exactly like the session load above.
        _runSyncMarkerArm = syncArmWorker ?? (work => Task.Run(work));
        _syncMarkerDebounce = syncMarkerDebounce;
        // WB-9 (#1319, R-5 (h)): Open and the recent vaults stay enabled
        // under the keys while an open runs; a press during it restates the
        // opening status (AdmitOpenCommand), never a picker or a box.
        _openVaultCommand = new AsyncRelayCommand(PickAndOpenVaultAsync, () => true, admitWhileExecuting: true);
        _openRecentCommand = new AsyncRelayCommand(
            OpenRecentAsync,
            parameter => parameter is RecentVault,
            admitWhileExecuting: true);
        _closeVaultCommand = new RelayCommand(
            _ => CloseVault(),
            _ => IsVaultOpen && !IsBusy);
        // W5-2 close-out (#742): UNGUARDED, matching mac's palette
        // action (toggleSearchOverlay(), SlateCommands.swift:1483-1494).
        // The palette invokes BEFORE dismissing (P9), so a modal gate
        // here would see the palette itself open and refuse every
        // palette invocation; the modal decision stays on the chord
        // path (MainWindow.Window_PreviewKeyDown). The no-vault refusal
        // lives inside Toggle() → Open(), which announces
        // SearchNeedsVault — mac's exact posture.
        _toggleSearchCommand = new RelayCommand(_ => Search.Toggle(), _ => true);
        // WB-22 (#1112): Ctrl+F. Owned here, not by the workspace, because
        // the welcome view has no workspace and Ctrl+F must still reach
        // vault search there (mac's never-inert rule). A Base or canvas
        // claims Ctrl+F before it bubbles to the window's KeyBinding.
        _findInNoteCommand = new RelayCommand(
            _ =>
            {
                if (Workspace?.OpenFindInNote() != true)
                {
                    _toggleSearchCommand.Execute(null);
                }
            },
            _ => true);
        // The CHORD's command (the window's Ctrl+F KeyBinding): inert while a
        // sheet, an overlay or a modal loop owns the shell, so the bar never
        // opens, and vault search never toggles, beneath it. The palette's
        // row keeps the unguarded command (it invokes before it dismisses,
        // P9), as ToggleSearchCommand does.
        _findInNoteChordCommand = new RelayCommand(
            _ =>
            {
                if (ModalSurfaceOpen?.Invoke() != true)
                {
                    _findInNoteCommand.Execute(null);
                }
            },
            _ => true);
        ReloadRecentVaults();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? RecentVaultsChanged;
    public event EventHandler? ReturnedToWelcome;
    public event EventHandler? WorkspaceReady;
    public event EventHandler? QuickSwitcherDismissed;
    public event EventHandler<WorkspaceFocusBoundary>? WorkspaceFocusBoundaryRequested;

    public ObservableCollection<RecentVault> RecentVaults { get; } = [];
    public ICommand OpenVaultCommand => _openVaultCommand;
    public ICommand OpenRecentCommand => _openRecentCommand;
    public ICommand CloseVaultCommand => _closeVaultCommand;

    /// <summary>W5-2 close-out (#742): the registered
    /// <c>slate.view.toggleSearch</c> surface — the palette and the
    /// Workspace ▸ Search Vault… menu item both run it. See the
    /// constructor note for why it is unguarded.</summary>
    public ICommand ToggleSearchCommand => _toggleSearchCommand;

    /// <summary>WB-22 (#1112): Ctrl+F — the active note's find bar, else
    /// vault search.</summary>
    public ICommand FindInNoteCommand => _findInNoteCommand;

    /// <summary>WB-22: Ctrl+F's chord — <see cref="FindInNoteCommand"/>, but
    /// inert while a modal surface owns the shell.</summary>
    public ICommand FindInNoteChordCommand => _findInNoteChordCommand;

    public bool IsVaultOpen
    {
        get => _isVaultOpen;
        private set
        {
            if (SetField(ref _isVaultOpen, value))
            {
                OnPropertyChanged(nameof(IsWelcomeVisible));
                OnPropertyChanged(nameof(IsWorkspaceVisible));
                RaiseCommandStates();
            }
        }
    }

    public bool IsWelcomeVisible => !IsVaultOpen;
    public bool IsWorkspaceVisible => IsVaultOpen;

    /// <summary>Plan 47 CB-46, 46-51b (#2190): the busy sentence while the
    /// sidebar runs a rename, a move or an undo, else null.</summary>
    public string? StructuralChangeBusyReason => FileSidebar?.StructuralChangeBusyReason;

    /// <summary>Plan 47 CB-46, 46-51b (#2190): whether the palette's bridge
    /// refuses this command during a change: the sidebar's structural commands
    /// and the workspace's.</summary>
    public bool IsGuardedDuringAChange(ICommand command) =>
        FileSidebar?.IsGuardedDuringAChange(command) == true
        || Workspace?.IsGuardedDuringAChange(command) == true;

    public bool HasRecentVaults => RecentVaults.Count > 0;

    /// <summary>WB-9 (#1319, WD4): true from an open's admission to its
    /// every exit. The welcome view stays, with its live status, until the
    /// workspace is ready, so the keys move once.</summary>
    public bool IsOpening
    {
        get => _isOpening;
        private set => SetField(ref _isOpening, value);
    }

    /// <summary>WB-9 (#1296, the owner's call of 2026-10-26): true while a
    /// close decides (its saves settling, a tree read awaited, the
    /// unsaved-changes prompt). A handoff that arrives then waits for
    /// <see cref="WorkspaceCloseDecided"/>.</summary>
    internal bool IsDecidingClose => _workspaceTeardownInProgress;

    /// <summary>WB-9 (#1296): a close has decided, whichever way.</summary>
    internal event EventHandler? WorkspaceCloseDecided;

    /// <summary>WB-9 (#1296, red team): an open has ended, whichever way;
    /// <see cref="IsOpening"/> is false again. A handoff that arrived during
    /// it — or that a hold released straight into it — runs now.</summary>
    internal event EventHandler? OpenSettled;

    /// <summary>WB-9 (red team): Open or a recent vault running its own
    /// phases before the open begins — the folder picker, the "Vault Not
    /// Found" box, a switch's close. A second press then does nothing, as
    /// it did while the command disabled itself.</summary>
    private int _openCommandsRunning;

    /// <summary>WB-9 test seam: runs first in every
    /// <see cref="OpenVaultAsync"/>, before its busy guard.</summary>
    internal Action<string>? OpenRequestedForTests { get; set; }

    /// <summary>Plan 44 WB-28 PR 2: how the open reads the session's root
    /// identity, before anything records or announces the vault; a fact
    /// makes it answer null.</summary>
    internal Func<VaultSession, VaultRootIdentity?> RootIdentityReader { get; set; } =
        session => session.RootIdentity();

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public string VaultDisplayName
    {
        get => _vaultDisplayName;
        private set
        {
            if (SetField(ref _vaultDisplayName, value))
            {
                OnPropertyChanged(nameof(WindowTitle));
            }
        }
    }

    public string VaultPath
    {
        get => _vaultPath;
        private set => SetField(ref _vaultPath, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    public double ProgressMaximum
    {
        get => _progressMaximum;
        private set
        {
            SetField(ref _progressMaximum, value);
            OnPropertyChanged(nameof(IsProgressActive));
        }
    }

    public double ProgressValue
    {
        get => _progressValue;
        private set
        {
            SetField(ref _progressValue, value);
            OnPropertyChanged(nameof(IsProgressActive));
        }
    }

    public bool IsProgressIndeterminate
    {
        get => _isProgressIndeterminate;
        private set
        {
            SetField(ref _isProgressIndeterminate, value);
            OnPropertyChanged(nameof(IsProgressActive));
        }
    }

    /// <summary>#1773: whether the status bar's progress is showing work now, rather
    /// than nothing yet or how the last scan ended.</summary>
    public bool IsProgressActive =>
        _isProgressIndeterminate || (_progressValue > 0 && _progressValue < _progressMaximum);

    public FilesSidebarViewModel? FileSidebar
    {
        get => _fileSidebar;
        private set => SetField(ref _fileSidebar, value);
    }

    public WorkspaceViewModel? Workspace
    {
        get => _workspace;
        private set
        {
            WorkspaceViewModel? previous = _workspace;
            if (SetField(ref _workspace, value))
            {
                ObserveWorkspaceTitle(previous, value);
            }
        }
    }

    public QuickSwitcherViewModel? QuickSwitcher
    {
        get => _quickSwitcher;
        private set => SetField(ref _quickSwitcher, value);
    }

    /// <summary>
    /// The command palette (W5-1, #741). Public because WPF binding
    /// reflection only sees public properties — an internal one fails
    /// silently and renders nothing (the W4-4 lesson).
    /// </summary>
    /// <remarks>
    /// Created on first access rather than in the constructor: creating
    /// it registers the whole command catalog and needs a dispatcher,
    /// and the shell is the only caller that wants either. The
    /// null-coalescing assignment is what keeps PINV-3's "exactly one
    /// registry" true — every later access returns the same instance.
    /// It survives vault open and close by contract P17, so it is
    /// deliberately not reset alongside <see cref="Workspace"/>.
    /// </remarks>
    public CommandPaletteViewModel Palette =>
        _palette ??= new CommandPaletteViewModel(
            _paletteSource ??= new PaletteCommandSource(
                this,
                _lifecycleDispatcher ?? Dispatcher.CurrentDispatcher,
                _paletteRecentsStore),
            _announce,
            lane: _paletteLane);

    /// <summary>
    /// The vault-search overlay (W5-2, #742). Public for the same W4-4
    /// reason as <see cref="Palette"/>: WPF binding reflection only sees
    /// public properties.
    /// </summary>
    /// <remarks>
    /// One app-lifetime instance, the palette's shape: the
    /// <see cref="VaultSearchSource"/> reads the session and vault root
    /// through live delegates, so a vault switch invalidates in-flight
    /// results through the view model's session-identity staleness arm
    /// (contract S5) rather than by rebuilding the overlay. Constructed
    /// on first access — the shell touches it at startup, on the UI
    /// thread, which is where the view model captures its
    /// <see cref="SynchronizationContext"/>.
    /// </remarks>
    public SearchOverlayViewModel Search
    {
        get
        {
            if (_search is null)
            {
                _search = new SearchOverlayViewModel(
                    new VaultSearchSource(
                        () => _session,
                        () => _session is null || _vaultPath.Length == 0
                            ? null
                            : _vaultPath),
                    _announce);
                _search.OpenRequested += Search_OpenRequested;
            }

            return _search;
        }
    }

    /// <summary>
    /// W5-2 SD-4: the shell's modal-surface gate over opening the
    /// search overlay from a view-model path. <c>MainWindow</c>
    /// installs <c>TryClearTheWayForSearch</c> — the same
    /// <c>ModalSurfaces.DecideSearchOpen</c> decision the Ctrl+Shift+F
    /// chord applies, including the Quick Open dismissal — so a
    /// reading-view tag activation can never open the overlay beneath
    /// a sheet. Null (headless tests, window-free hosts) admits: with
    /// no window there is no modal surface to open beneath.
    /// </summary>
    internal Func<bool>? SearchOpenAdmission { get; set; }

    public async Task OpenVaultAsync(string path)
    {
        OpenRequestedForTests?.Invoke(path);
        if (IsBusy)
        {
            return;
        }

        string root;
        try
        {
            root = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            ReportTerminalStatus($"Could not open vault: {FailureDetail.Of(exception)}", A11yPriority.High);
            return;
        }

        WorkspaceTeardown teardown = TryCloseWorkspace(TeardownRoute.Switch);
        if (teardown == WorkspaceTeardown.Refused)
        {
            return;
        }
        AnnounceTeardown(teardown, TeardownRoute.Switch);

        // P14: dismissed AFTER the cancellable gate, matching CloseVault.
        // Dismissing before it meant a refused close — a dirty-tab prompt
        // the user cancels, an import in flight — left the vault open with
        // the palette already gone.
        _palette?.Dismiss();
        // DS-10: Settings doesn't hold the keys through a transition either. A theme applies
        // at once, so closing it loses nothing, and the welcome view is about to take focus.
        CloseSettings();
        // The W5-1 vault-transition precedent, extended to search: a
        // direct A→B open bypasses CloseVault, and mac routes exactly
        // this path through closeSearchOverlay too (AppState.swift:9761,
        // the #876 Codex round-2 bug). Closed BEFORE CloseSession so the
        // in-flight cancellation targets vault A's search.
        CloseSearchForVaultTransition();

        CloseSession();
        // Whether this attempt has returned to the welcome view and no vault
        // has shown since: the switch's close below raises the return, which
        // hands the keys to the welcome view. While it is true no failure
        // exit raises it again (#1730): a second return would pull the keys
        // back to the Open button from wherever the reader has moved them
        // (a recent vault's button, the menu bar). It is cleared where the
        // new vault shows.
        bool returnedToWelcome = IsVaultOpen;
        if (IsVaultOpen)
        {
            // WB-9 (codex round 1): a switch's close lands the keys on the
            // welcome view, as CloseVault's does, and the welcome then holds
            // them through the new vault's open — never the stripped shell.
            IsVaultOpen = false;
            VaultDisplayName = string.Empty;
            VaultPath = string.Empty;
            ReturnedToWelcome?.Invoke(this, EventArgs.Empty);
        }

        int generation = ++_generation;
        IsOpening = true;
        IsBusy = true;
        IsProgressIndeterminate = true;
        ProgressValue = 0;
        StatusText = $"Opening {root}…";

        VaultSession? openedSession = null;
        // Recorded with the open, published once the welcome no longer holds
        // the keys (WB-9): regenerating the recent buttons under a held
        // welcome would move the keys off the one the reader pressed.
        IReadOnlyList<RecentVault>? recorded = null;
        try
        {
            openedSession = await _openSession(root);
            if (generation != _generation)
            {
                openedSession.Dispose();
                return;
            }

            // WB-28 (fail-closed behind core): every vault store reaches the
            // vault through the held root, which a root with no identity
            // cannot anchor. Core refuses such a root at the open; a null
            // here refuses it again, before the vault is recorded or
            // announced. A weak identity is not null and opens. The
            // finally disposes the session.
            if (OperatingSystem.IsWindows() && RootIdentityReader(openedSession) is null)
            {
                ReportTerminalStatus(
                    $"Could not open vault: {SlateUniffiMethods.VaultRootIdentityUnavailableDetail()}",
                    A11yPriority.High);
                IsVaultOpen = false;
                if (!returnedToWelcome)
                {
                    ReturnedToWelcome?.Invoke(this, EventArgs.Empty);
                }

                return;
            }

            _session = openedSession;
            openedSession = null;
            // Plan 43 PR 20b (#1267): the fourth arm is core's vault
            // watcher's burst signal, marshalled like the others; the
            // lifecycle answers it with a Watcher rescan
            // (HandleExternalChange).
            _eventListener = new UiVaultEventListener(
                (code, eventPath, message) => _enqueueUi(
                    () => HandleVaultError(generation, code, eventPath, message)),
                @event => _enqueueUi(() => HandleFileChange(generation, @event)),
                // W6-2 PR A (contract A-3): the index-phase arm, marshalled
                // like the other two — an external edit surfaces at the next
                // scan, never as a file change. W7-7 PR 7 (round 29):
                // whether the phase is a RESCAN's is read here, where the
                // scan emits it (the run is active from before its scan
                // starts until after it returns), not when the queue
                // reaches it.
                (phase, filesSeen) =>
                {
                    bool duringRescan = Volatile.Read(ref _rescanActive);
                    _enqueueUi(() => HandleIndexPhase(generation, phase, filesSeen, duringRescan));
                },
                () => _enqueueUi(() => HandleExternalChange(generation)));
            _eventListenerToken = _session.RegisterEventListener(_eventListener);

            VaultPath = root;
            VaultDisplayName = RecentVault.FromPath(root).DisplayName;
            recorded = RecordRecentVault(root);
            _announce(new A11yEvent.VaultOpened(RecentVaultSpokenName(root, recorded ?? RecentVaults), string.Empty));

            _scanCancel = new CancelToken();
            _progressListener = new UiProgressListener(
                _enqueueUi,
                @event => HandleProgress(generation, @event));
            VaultSession activeSession = _session;
            CancelToken activeCancel = _scanCancel;
            UiProgressListener activeProgressListener = _progressListener;
            Action<CancelToken>? scanStarting = OpenScanStartingForTests;
            Func<VaultSession, ulong>? registerChangeFeed = RegisterChangeFeedForTests;
            Action? hotExitRead = HotExitReadForTests;
            Action<int>? layoutHeld = LayoutHeldAttemptForTests;
            Task<ScanReport> loadTask = _runSessionLoad(() =>
            {
                // Plan 43 PR 20b (#1267, design §4.3): the vault watcher arms
                // right before the open scan — #638's arm-then-probe rule: a
                // change made during the scan is either seen by its walk or
                // arrives as a burst.
                StartVaultWatch(activeSession);
                // WB-25 stage 2: Quick Open ranks against the index, so the
                // open lists nothing; its scan is the load's one core call
                // under the open's token.
                scanStarting?.Invoke(activeCancel);
                ScanReport report = activeSession.ScanInitialWithProgress(activeCancel, activeProgressListener);
                // WB-10 (#1293, design §6): this session's change-feed cursor,
                // after the open scan.
                RegisterChangeFeed(activeSession, registerChangeFeed);
                // WB-29 §2: what the store kept, before the workspace is built.
                // #1934: then the layout (read a second time when another
                // writer held it through the first) and core's plan of the
                // kept entries over its tabs: here, never on the dispatcher.
                _hotExitOpenForAssembly = PlanHotExitForOpen(
                    activeSession,
                    root,
                    ReadHotExitForOpen(activeSession, activeCancel),
                    activeCancel,
                    layoutHeld);
                hotExitRead?.Invoke();
                return report;
            });
            _sessionLoadCompletion = loadTask;
            ScanReport loaded = await loadTask;
            if (generation == _generation)
            {
                StatusText = ScanFinishedStatus(loaded);
                // The foreground rescan's cooldown counts from the open
                // scan too: the vault was just read (W7-7 PR 7).
                _lastScanEndedAt = _scanClock();
                ProgressMaximum = Math.Max(1, loaded.FilesSeen);
                ProgressValue = ProgressMaximum;
                IsProgressIndeterminate = false;
                // #1684: the workspace is built here and published only once
                // the Files tree's first refresh has published its rows, or
                // its failure. Until then none of it is live: the welcome
                // view holds the keys and the commands, as it does through the
                // rest of the open, and the launch landing then finds the
                // rows. A tree with no rows yet would hold the keys itself and
                // hand them on when the rows arrive: two moves, not one.
                WorkspaceAssembly assembled = InitializeWorkspace(_session, root);
                _assembling = assembled;
                await AwaitFirstTreePublicationAsync(assembled.Sidebar, FirstTreePublicationBound);
                // A teardown meanwhile took the assembly down with the
                // session (CloseSession).
                if (generation == _generation && ReferenceEquals(_assembling, assembled))
                {
                    // WB-9 (#1319, WD4): the welcome view holds the keys through
                    // every phase of the open, and gives way in the same turn the
                    // workspace is published, so the keys move once.
                    // The new vault shows here: a failure from now on returns
                    // to the welcome view again (#1730). Cleared first, so a
                    // throw out of the show itself returns too.
                    returnedToWelcome = false;
                    IsVaultOpen = true;
                    if (recorded is not null)
                    {
                        ReplaceRecentVaults(recorded);
                    }
                    PublishWorkspace(assembled);
                    // Only now: a throw above leaves the assembly for the
                    // catch arm's CloseSession to take down.
                    _assembling = null;
                    StartSyncMarkerWatch(generation, root);
                }
            }
        }
        catch (VaultException exception)
        {
            if (generation == _generation)
            {
                // Core's words (WB-28): an Io detail such as the identity
                // refusal crosses verbatim; the binding's own message is a
                // field dump.
                ReportTerminalStatus(
                    $"Could not open vault: {SlateUniffiMethods.VaultErrorDetail(exception)}",
                    A11yPriority.High);
                CloseSession();
                IsVaultOpen = false;
                // No vault is open: the one that failed leaves the window's
                // title and the path with it, as a close's does.
                VaultDisplayName = string.Empty;
                VaultPath = string.Empty;
                if (!returnedToWelcome)
                {
                    ReturnedToWelcome?.Invoke(this, EventArgs.Empty);
                }

                if (recorded is not null)
                {
                    ReplaceRecentVaults(recorded);
                }
            }
        }
        catch (Exception exception)
        {
            if (generation == _generation)
            {
                ReportTerminalStatus($"Unexpected vault error: {FailureDetail.Of(exception)}", A11yPriority.High);
                CloseSession();
                IsVaultOpen = false;
                // No vault is open: the one that failed leaves the window's
                // title and the path with it, as a close's does.
                VaultDisplayName = string.Empty;
                VaultPath = string.Empty;
                if (!returnedToWelcome)
                {
                    ReturnedToWelcome?.Invoke(this, EventArgs.Empty);
                }

                if (recorded is not null)
                {
                    ReplaceRecentVaults(recorded);
                }
            }
        }
        finally
        {
            openedSession?.Dispose();
            if (_sessionLoadCompletion.IsCompleted)
            {
                _sessionLoadCompletion = Task.CompletedTask;
            }

            if (generation == _generation)
            {
                _scanCancel?.Dispose();
                _scanCancel = null;
                _progressListener = null;
                IsOpening = false;
                IsBusy = false;
                IsProgressIndeterminate = false;
                // Plan 43 PR 20b: a watcher request recorded while the
                // open ran — before the workspace existed — runs now.
                ServeRecordedRescan();
                OpenSettled?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void CloseVault()
    {
        if (IsBusy)
        {
            return;
        }

        WorkspaceTeardown teardown = TryCloseWorkspace(TeardownRoute.Close);
        if (teardown == WorkspaceTeardown.Refused)
        {
            return;
        }

        // P14: the palette must never be open with no vault, or the
        // next vault open auto-presents it. Dismissed BEFORE the session
        // goes away, so the overlay cannot survive the gap.
        _palette?.Dismiss();
        CloseSettings();
        // Search joins the same teardown (mac closeVault,
        // AppState.swift:11016-11017): overlay closed, retained query
        // cleared, while the session still exists.
        CloseSearchForVaultTransition();

        ++_generation;
        CloseSession();
        IsVaultOpen = false;
        VaultDisplayName = string.Empty;
        VaultPath = string.Empty;
        ProgressValue = 0;
        ProgressMaximum = 1;
        IsProgressIndeterminate = false;
        StatusText = "Vault closed.";
        // #1280: exactly one close line, from what the teardown decided —
        // all saved, discarded, or "vault closed" for a close with nothing
        // left unsaved (a save the teardown settled included).
        AnnounceTeardown(teardown, TeardownRoute.Close);

        ReturnedToWelcome?.Invoke(this, EventArgs.Empty);
    }

    public bool PrepareForApplicationClose()
    {
        if (IsBusy)
        {
            return false;
        }

        WorkspaceTeardown teardown = TryCloseWorkspace(TeardownRoute.ApplicationClose);
        if (teardown == WorkspaceTeardown.Refused)
        {
            return false;
        }
        AnnounceTeardown(teardown, TeardownRoute.ApplicationClose);
        return true;
    }

    public void Dispose()
    {
        if (_lifecycleDispatcher is Dispatcher dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(DisposeCore);
            return;
        }

        DisposeCore();
    }

    private void DisposeCore()
    {
        ++_generation;
        CloseSession();

        // Releases the one CommandRegistry (PINV-3) — after the palette has
        // shut down. Null unless the shell actually reached for the palette.
        ShutDownPalette(_palette, _paletteSource);
        _paletteSource = null;
        _palette = null;

        if (_search is not null)
        {
            _search.OpenRequested -= Search_OpenRequested;
            _search.Dispose();
            _search = null;
        }
    }

    /// <summary>
    /// The palette's teardown order (#1275): shut it down — nothing in
    /// flight may publish or announce afterwards, nothing joins its work
    /// lane, and the lane goes quiet, so a command load or a recents write
    /// still running or queued finishes — and only then dispose the command
    /// source that lane reads.
    /// </summary>
    internal static void ShutDownPalette(CommandPaletteViewModel? palette, IDisposable? source)
    {
        palette?.Shutdown(CommandPaletteViewModel.ShutdownDrainBudget);
        source?.Dispose();
    }

    /// <summary>
    /// The vault-transition teardown mac performs in both closeVault and
    /// the direct-switch path (<c>AppState.swift:9761-9762</c>,
    /// <c>:11016-11017</c>): nothing of vault A's search — query, scope,
    /// rows, announcement memory — may re-arm inside vault B. Through
    /// <see cref="SearchOverlayViewModel.ResetForVaultTransition"/>
    /// rather than <c>Close()</c> (codex round 12): Close early-returns
    /// on a CLOSED overlay, and a superseded overlay is closed with its
    /// scope deliberately preserved — the old body carried vault A's
    /// tag scope across the switch.
    /// </summary>
    private void CloseSearchForVaultTransition()
    {
        if (_search is SearchOverlayViewModel search)
        {
            search.ResetForVaultTransition();
        }
    }

    private async Task PickAndOpenVaultAsync(object? _)
    {
        if (!AdmitOpenCommand())
        {
            return;
        }

        _openCommandsRunning++;
        try
        {
            string? path = await _pickVault();
            if (!string.IsNullOrWhiteSpace(path))
            {
                await OpenVaultAsync(path);
            }
        }
        finally
        {
            _openCommandsRunning--;
        }
    }

    private async Task OpenRecentAsync(object? parameter)
    {
        if (!AdmitOpenCommand())
        {
            return;
        }

        if (parameter is not RecentVault recent)
        {
            return;
        }

        _openCommandsRunning++;
        try
        {
            if (!Directory.Exists(recent.Path))
            {
                bool remove = await _confirmRemoveMissingRecent(recent);
                if (remove)
                {
                    RemoveRecentVault(recent);
                }
                else
                {
                    // Plan 47 CB-46 (PR 46-19c): named as its button reads
                    // it, never by its path.
                    ReportTerminalStatus($"Vault not found: {RecentVault.SpokenName(recent, RecentVaults)}", A11yPriority.High);
                }

                return;
            }

            // WD7 (WB-12): a folder holding only Slate's data is what a
            // renamed or moved vault leaves behind, but it is also a vault
            // opened and left empty. Windows records no identity yet (22W,
            // WB-28), so it asks, as mac's alert does for an entry without
            // one (Open Anyway); No keeps the entry and says what the folder
            // holds, never a guess at why.
            if (HoldsOnlySlateData(recent.Path) && !await ConfirmOpenSlateOnlyRecent(recent))
            {
                // Plan 47 CB-46 (PR 46-19c): named as its button reads it,
                // never by its path.
                ReportTerminalStatus(
                    $"The folder for {RecentVault.SpokenName(recent, RecentVaults)} holds only Slate's data (.slate); "
                    + "the vault's files are not here.",
                    A11yPriority.High);
                return;
            }

            await OpenVaultAsync(recent.Path);
        }
        finally
        {
            _openCommandsRunning--;
        }
    }

    /// <summary>WD7 (WB-12): asked when a recent vault's folder holds only
    /// Slate's data; true opens it anyway. The shell installs its "Vault Not
    /// Found" box (default No); without a shell nothing is opened.</summary>
    internal Func<RecentVault, Task<bool>> ConfirmOpenSlateOnlyRecent { get; set; } =
        _ => Task.FromResult(false);

    /// <summary>WD7 (WB-12): whether <paramref name="folder"/>'s top level
    /// holds a real <c>.slate</c> folder and nothing else, mac's
    /// <c>holdsOnlySlateFolder</c>. The shell's own <c>desktop.ini</c> and
    /// <c>Thumbs.db</c> are ignored, as mac ignores <c>.DS_Store</c>: they
    /// appear when someone looks at the folder. One pass that stops at the
    /// first other entry; a folder that cannot be listed, or a <c>.slate</c>
    /// that is a file or a link, is not judged here, and the open goes ahead.</summary>
    internal static bool HoldsOnlySlateData(string folder)
    {
        try
        {
            string? slate = null;
            foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
            {
                string name = Path.GetFileName(entry);
                if (string.Equals(name, ".slate", StringComparison.OrdinalIgnoreCase))
                {
                    slate = entry;
                }
                else if (!string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(name, "Thumbs.db", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return slate is not null
                && (File.GetAttributes(slate) & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                    == FileAttributes.Directory;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = exception;
            return false;
        }
    }

    private void HandleProgress(int generation, ScanProgress @event)
    {
        if (generation != _generation)
        {
            return;
        }

        switch (@event)
        {
            case ScanProgress.Started started:
                ProgressMaximum = Math.Max(1, started.TotalFiles);
                ProgressValue = 0;
                IsProgressIndeterminate = started.TotalFiles == 0;
                StatusText = $"Scanning {started.TotalFiles} files…";
                _announce(_scanAnnouncements.Started(started.TotalFiles));
                break;
            case ScanProgress.FileIndexed indexed:
                ProgressMaximum = Math.Max(1, indexed.Total);
                ProgressValue = Math.Min(indexed.Indexed, ProgressMaximum);
                IsProgressIndeterminate = false;
                StatusText = $"Indexed {indexed.Indexed} of {indexed.Total}: {indexed.Path}";
                A11yEvent? progressAnnouncement = _scanAnnouncements.FileIndexed(
                    indexed.Indexed,
                    indexed.Total);
                if (progressAnnouncement is not null)
                {
                    _announce(progressAnnouncement);
                }

                break;
            case ScanProgress.Finished finished:
                ProgressMaximum = Math.Max(1, finished.Report.FilesSeen);
                ProgressValue = ProgressMaximum;
                IsProgressIndeterminate = false;
                StatusText = ScanFinishedStatus(finished.Report);
                _announce(_scanAnnouncements.Finished(
                    finished.Report.FilesSeen,
                    finished.Report.FilesChanged));
                break;
            case ScanProgress.Cancelled:
                IsProgressIndeterminate = false;
                ReportTerminalStatus("Scan cancelled.", A11yPriority.Medium);
                _scanAnnouncements.Reset();
                break;
            case ScanProgress.Failed failed:
                IsProgressIndeterminate = false;
                ReportTerminalStatus($"Scan failed: {failed.Message}", A11yPriority.High);
                _scanAnnouncements.Reset();
                break;
        }
    }

    private void HandleVaultError(
        int generation,
        EventErrorCode code,
        string path,
        string message)
    {
        HostLog.Write(HostDiagnosticEvent.VaultEventFailed);
        if (generation != _generation)
        {
            return;
        }
        if (code == EventErrorCode.CompactionFailed)
        {
            // W4-7 (contract H13, divergence HD-4): core's composed
            // message relayed as a MEDIUM announcement, once per path
            // per session — a background maintenance failure is not a
            // High-priority interruption.
            Workspace?.AnnounceHistoryCompactionFailure(path, message);
            return;
        }
        ReportTerminalStatus(message, A11yPriority.High);
    }

    /// <summary>W6-2 PR A (contract A-3): the scan-finished arm — an
    /// external edit is visible only after a scan, so the graph's probe
    /// runs here too, under the same lifecycle check.</summary>
    private void HandleIndexPhase(int generation, IndexPhase phase, ulong filesSeen, bool duringRescan)
    {
        _ = filesSeen;
        // W7-7 PR 7 (round 29): a RESCAN's graph authority is the
        // re-sync's dependents probe (ReSyncDependentsAsync); the scan
        // phase probes only for the initial open scan.
        if (generation == _generation && phase == IndexPhase.ScanFinished && !duringRescan)
        {
            Workspace?.NotifyGraphOfVaultChange();
        }
    }

    private void HandleFileChange(int generation, FileChangeEvent @event)
    {
        if (generation == _generation)
        {
            // W7-7 PR 7 (round 28): the one routine for a Slate-owned
            // change's host effects.
            ApplyFileChangeEffects([(@event, CoreDocumentClassification.IsOpenable(@event.Path))]);
            int ticket = Interlocked.Increment(ref _sidebarRefreshTicket);
            Interlocked.Increment(ref _fileChangesHandled);
            if (_rescanActive && FileSidebar is { IsTreePublicationPending: true } sidebar)
            {
                // W7-7 PR 7 (F2, codex design pass 2): a rescan's tree
                // refresh is pending, and its snapshot may predate this
                // Slate write. Refresh AT ONCE — the stale snapshot then
                // fails its generation check, and the rescan settles on
                // a tree that includes the write, before its sentence.
                // The debounce below would land after the sentence. Ahead
                // of the close gate below: the rescan's sentence must not
                // precede the write even inside a close (the session
                // teardown joins this read if the close goes ahead).
                sidebar.Refresh();
                return;
            }
            if (_workspaceTeardownInProgress)
            {
                // XD1: a close has begun (its saves settle with the window
                // enabled, so their changes land here); a refresh started
                // now would only be a read the close must wait for. A
                // refused close re-issues it.
                _refreshSkippedDuringClose = true;
                return;
            }

            Interlocked.Increment(ref _debouncedSidebarRefreshes);
            _ = Task.Delay(150).ContinueWith(
                _ => _enqueueUi(() =>
                {
                    try
                    {
                        if (generation == _generation && ticket == _sidebarRefreshTicket)
                        {
                            if (_workspaceTeardownInProgress)
                            {
                                // XD1: the debounce ran out inside a close.
                                _refreshSkippedDuringClose = true;
                            }
                            else
                            {
                                FileSidebar?.Refresh();
                            }
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _debouncedSidebarRefreshes);
                    }
                }),
                TaskScheduler.Default);
        }
    }

    /// <summary>WB-9 (#1319): the open's store write, without publishing the
    /// entries (the open publishes them once the welcome gives up the keys);
    /// null when the store could not record it, as reported here.</summary>
    private IReadOnlyList<RecentVault>? RecordRecentVault(string root)
    {
        try
        {
            return _recentVaultsStore.Add(RecentVault.FromPath(root));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            string message = $"Could not save recent vaults: {FailureDetail.Of(exception)}";
            HostLog.Write(HostDiagnosticEvent.RecentVaultsPersistFailed, exception);
            ReportTerminalStatus(message, A11yPriority.High);
            return null;
        }
    }

    private void ReloadRecentVaults()
    {
        ReplaceRecentVaults(_recentVaultsStore.Load());
    }

    /// <summary>W7-7 PR 3 (#1246, R-4; codex PR 3 round 8, OD-9): the recent
    /// vault at <paramref name="root"/> as its welcome-screen button names it
    /// (<see cref="RecentVault.SpokenName"/>, the ONE spoken-name authority
    /// for a recent vault): two "Notes" folders each speak their path. A
    /// vault no recent entry holds (the store could not record it) reads its
    /// bare display name.</summary>
    private string RecentVaultSpokenName(string root, IReadOnlyList<RecentVault> entries) =>
        RecentVault.SpokenName(
            entries.FirstOrDefault(entry => string.Equals(entry.Path, root, StringComparison.OrdinalIgnoreCase))
                ?? RecentVault.FromPath(root),
            entries);

    private void RemoveRecentVault(RecentVault recent)
    {
        try
        {
            // Named as its button reads it, among the entries it leaves —
            // BEFORE it leaves them (codex PR 3 round 8).
            string removedName = RecentVault.SpokenName(recent, RecentVaults);
            ReplaceRecentVaults(_recentVaultsStore.Remove(recent.Path));
            var removed = new A11yEvent.RemovedRecentVault(removedName);
            StatusText = SlateUniffiMethods.A11yRender(removed).Text;
            _announce(removed);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ReportTerminalStatus(
                $"Could not update recent vaults: {FailureDetail.Of(exception)}",
                A11yPriority.High);
        }
    }

    private void ReplaceRecentVaults(IEnumerable<RecentVault> entries)
    {
        RecentVaults.Clear();
        foreach (RecentVault entry in entries)
        {
            RecentVaults.Add(entry);
        }

        OnPropertyChanged(nameof(HasRecentVaults));
        RecentVaultsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CloseSession()
    {
        // W4-8 (SD8/SDINV-8): the marker watch dies FIRST and
        // synchronously. Stop is idempotent and a stopped watcher never
        // invokes its callback, so nothing can enqueue a refresh into the
        // workspace this method is about to dispose. This is the single
        // deepest teardown seam — vault switch (OpenVaultAsync),
        // CloseVault, and DisposeCore all funnel here.
        //
        // The ARM moved off the dispatcher (StartSyncMarkerWatch) but
        // this teardown deliberately did NOT. Two reasons: SDINV-5's
        // "teardown drains" means a background stop would have to be
        // JOINED right here anyway — the same block, one hop later —
        // and the cost is asymmetric, because what stalls on a
        // virtualized or unreachable root is opening the change
        // notification handle, not closing it. Stop also has to happen
        // before the workspace below it is disposed, which is exactly
        // the ordering a synchronous call gives for free.
        _syncMarkerWatcher?.Dispose();
        _syncMarkerWatcher = null;

        // Plan 43 PR 20b (#1267): core's vault watcher stops before the
        // rescan admission closes. Once StopWatching returns no
        // OnExternalChange runs, so the teardown asks for no Watcher run;
        // a signal already queued is dropped by its generation.
        StopVaultWatch();

        // #1684: a workspace the open built and has not yet published goes
        // down with the session like a published one.
        WorkspaceAssembly? assembling = _assembling;
        _assembling = null;
        WorkspaceViewModel? workspace = Workspace ?? assembling?.Workspace;
        FilesSidebarViewModel? fileSidebar = FileSidebar ?? assembling?.Sidebar;
        QuickSwitcherViewModel? quickSwitcher = QuickSwitcher ?? assembling?.Switcher;

        // W7-7 PR 7 (codex AR-18 review round 2, finding 3): the rescan's
        // core-call admission closes FIRST, then the run is cancelled — its
        // managed twin (host-side checks, F5), then its native token through
        // the rescan core seam, off the dispatcher — so nothing new starts
        // and whatever runs ends promptly; every admitted call is drained
        // below before any native state is disposed.
        CloseRescanCoreAdmission();
        CancellationTokenSource? rescanCancellation = _rescanCancellation;
        _rescanCancellation = null;
        rescanCancellation?.Cancel();
        CancelToken? rescanCancel = _rescanCancel;
        _rescanCancel = null;
        if (rescanCancel is not null)
        {
            try
            {
                _ = StartRescanCoreCall(
                    "cancel",
                    () =>
                    {
                        rescanCancel.Cancel();
                        return true;
                    }).GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                HostLog.Write(HostDiagnosticEvent.VaultCommandFailed, exception);
            }
        }

        if (fileSidebar is FilesSidebarViewModel sidebar)
        {
            SidebarSessionShutdown shutdown = sidebar.BeginSessionShutdownAndCaptureWork();
            try
            {
                shutdown.TreeRefresh.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                HostLog.Write(HostDiagnosticEvent.SidebarTreeRefreshShutdownFailed, exception);
            }

            try
            {
                shutdown.Filter.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                // A faulted task is terminal, so the session can now be
                // released without racing live FFI work.
                HostLog.Write(HostDiagnosticEvent.SidebarFilterShutdownFailed, exception);
            }

            try
            {
                shutdown.ChildExpansions.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                HostLog.Write(HostDiagnosticEvent.SidebarChildExpansionShutdownFailed, exception);
            }

            shutdown.SessionWork.GetAwaiter().GetResult();
        }

        _scanAnnouncements.Reset();
        try
        {
            _scanCancel?.Cancel();
        }
        catch (Exception exception)
        {
            HostLog.Write(HostDiagnosticEvent.VaultCommandFailed, exception);
        }

        // W7-7 PR 7 (finding 3): every admitted rescan core call — the scan,
        // the hash reads, the reads, the re-seat's probe — has
        // ended before the tokens, the workspace or the session go.
        DrainRescanCoreCalls();

        try
        {
            _sessionLoadCompletion.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }
        catch (VaultException.Cancelled)
        {
        }
        catch (Exception exception)
        {
            HostLog.Write(HostDiagnosticEvent.VaultCommandFailed, exception);
        }

        _sessionLoadCompletion = Task.CompletedTask;
        _scanCancel?.Dispose();
        _scanCancel = null;
        if (rescanCancel is not null)
        {
            try
            {
                _ = StartRescanCoreCall(
                    "dispose",
                    () =>
                    {
                        rescanCancel.Dispose();
                        return true;
                    }).GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                HostLog.Write(HostDiagnosticEvent.VaultCommandFailed, exception);
            }
        }
        _progressListener = null;
        ResetRescanState();

        if (quickSwitcher is not null)
        {
            quickSwitcher.OpenRequested -= QuickSwitcher_OpenRequested;
            quickSwitcher.Dismissed -= QuickSwitcher_Dismissed;
            quickSwitcher.Dispose();
        }

        if (fileSidebar is not null)
        {
            fileSidebar.OpenTargetRequested -= FileSidebar_OpenTargetRequested;
            fileSidebar.PropertyChanged -= FileSidebar_SheetPresented;
            fileSidebar.PropertyChanged -= FileSidebar_RescanBlockersChanged;
            fileSidebar.PropertyChanged -= FileSidebar_StructuralChangeRunningChanged;
            fileSidebar.RescanRequested = null;
            fileSidebar.RescanUnavailableReason = null;
            fileSidebar.StructuralMutationBlockedReason = null;
        }

        if (workspace is not null)
        {
            workspace.FileOpened -= Workspace_FileOpened;
            workspace.OpenAsked -= Workspace_OpenAsked;
            workspace.OpenAnswered -= Workspace_OpenAnswered;
            workspace.EditorTagActivated -= Workspace_EditorTagActivated;
            workspace.ReadingTagActivated -= Workspace_ReadingTagActivated;
            workspace.FocusBoundaryRequested -= Workspace_FocusBoundaryRequested;
            workspace.TemplateNoteWritten -= Workspace_TemplateNoteWritten;
            workspace.PropertyChanged -= Workspace_SheetPresented;
            workspace.Dispose();
        }

        QuickSwitcher = null;
        FileSidebar = null;
        Workspace = null;

        if (_session is not null && _eventListenerToken is ulong token)
        {
            try
            {
                _session.UnregisterEventListener(token);
            }
            catch (Exception exception)
            {
                HostLog.Write(HostDiagnosticEvent.VaultListenerUnregisterFailed, exception);
            }
        }

        _eventListenerToken = null;
        _eventListener = null;
        _session?.Dispose();
        _session = null;
        // #1955 (46-71): the reading view's kept SVG decodes go with the vault.
        global::SlateWindows.Reading.ReadingSvgDecodeCache.EmptyForVaultClose();
        // WB-29 §1: the hold goes once the vault's obligations resolve.
        if (_hotExitHeldKey is { } heldKey)
        {
            ActiveHotExitHost.ReleaseSession(heldKey);
            _hotExitHeldKey = null;
        }
        _hotExitOpenForAssembly = HotExitOpen.None(null);
        ReopenRescanCoreAdmission();
    }

    /// <summary>
    /// Plan 43 PR 20b (#1267, design §4.6): arm core's vault watcher — ON
    /// THE WORKER, right before the open scan. No watch (an unsupported
    /// volume, a platform limit, a root that no longer names the opened
    /// folder, the test switch) is a diagnostic, never spoken: nothing the
    /// user hears or sees changes, and Refresh and the foreground rescan stay
    /// the baseline either way.
    /// </summary>
    private static void StartVaultWatch(VaultSession session)
    {
        try
        {
            if (!session.StartWatching())
            {
                HostLog.Write(HostDiagnosticEvent.VaultWatchUnavailable);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            HostLog.Write(HostDiagnosticEvent.VaultWatchUnavailable, exception);
        }
    }

    /// <summary>Plan 43 PR 20b (#1267): disarm the vault watcher, first in
    /// the teardown. Idempotent; a session that never armed one stops
    /// nothing.</summary>
    private void StopVaultWatch()
    {
        if (_session is not VaultSession session)
        {
            return;
        }

        try
        {
            session.StopWatching();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            HostLog.Write(HostDiagnosticEvent.VaultCommandFailed, exception);
        }
    }

    /// <summary>Plan 43 PR 20b test seam: the open vault's event listener,
    /// so a fact can make the call core's watcher makes — from its own
    /// thread, through the real marshalling.</summary>
    internal VaultEventListener? EventListenerForTests => _eventListener;

    /// <summary>A Slate write's debounced tree refresh (150 ms, in
    /// <see cref="HandleFileChange"/>) is scheduled and has not run. A close
    /// that lands meanwhile skips it (XD1, #1590); a fact that saves and then
    /// closes settles past this first when it means to (#1555).</summary>
    internal bool DebouncedSidebarRefreshPendingForTests => Volatile.Read(ref _debouncedSidebarRefreshes) > 0;

    /// <summary>XB-11 test seam: the Slate-owned file changes
    /// <see cref="HandleFileChange"/> has handled for the open vault, so a
    /// fact can wait for a save's change to land inside a close.</summary>
    internal int FileChangesHandledForTests => Volatile.Read(ref _fileChangesHandled);

    /// <summary>#1684: a workspace the open has built and not yet
    /// published, while the Files tree reads its first rows.</summary>
    private sealed record WorkspaceAssembly(
        WorkspaceViewModel Workspace,
        FilesSidebarViewModel Sidebar,
        QuickSwitcherViewModel Switcher);

    /// <summary>#1684: wait until the tree's first refresh has published
    /// its rows or its failure. A refresh that supersedes it ends it
    /// unpublished, so the newer one is waited for in turn; a teardown
    /// cancels them. At most <paramref name="bound"/>, the bound a close
    /// gives a tree read (contract 38, XD1): a read that slow is published
    /// around, as before #1684, so a stalled read never holds the open, or
    /// the window's close, longer than it holds a close.</summary>
    private static async Task AwaitFirstTreePublicationAsync(FilesSidebarViewModel sidebar, TimeSpan bound)
    {
        Task deadline = Task.Delay(bound);
        while (sidebar.IsRefreshingTree)
        {
            Task read = sidebar.TreeRefreshCompletion;
            if (await Task.WhenAny(read, deadline) != read)
            {
                return;
            }

            if (read.Exception is { } exception)
            {
                // The refresh reports its own failures; a fault past them
                // still leaves a workspace to land in.
                HostLog.Write(HostDiagnosticEvent.SidebarTreeRefreshFailed, exception);
                return;
            }
        }
    }

    private WorkspaceAssembly InitializeWorkspace(
        VaultSession session,
        string root)
    {
        // #1934: the load worker read the layout (PlanHotExitForOpen); the
        // Files sidebar's expanded folders come from that one read.
        WorkspaceSnapshot? persisted = _hotExitOpenForAssembly.Layout;
        FilesSidebarViewModel? sidebar = null;
        var workspace = new WorkspaceViewModel(
            session,
            root,
            () => sidebar?.ExpandedDirectoryPaths() ?? [],
            _announce,
            _confirmDirtyNavigation,
            _confirmDirtyClose,
            preferencesStore: new AppPreferencesStore(),
            announceRendered: _announceRendered,
            // Rule A / AD-8 (IPA-6, IPB-1): the graph's load token and the
            // create's completion carry THIS lifecycle's generation and
            // compare it at dispatch — the same counter the listener arms
            // are guarded by — handed in at construction because the
            // restore can seat a persisted graph tab and start its first
            // load before the constructor returns.
            lifecycleGeneration: () => _generation,
            hotExitHost: ActiveHotExitHost,
            hotExitOpen: _hotExitOpenForAssembly);
        // The workspace took the plan; the lifecycle keeps none of its texts.
        _hotExitOpenForAssembly = HotExitOpen.None(null);
        // W4-8 (SD6/SDR-5): hand the workspace an admission gate over
        // the LIFECYCLE's per-path set instead of letting it keep its
        // own flag, which would die with it. Installed before the
        // first probe can run — SD4's arm-then-probe is started by
        // StartSyncMarkerWatch, strictly after this returns.
        string announceKey = SyncAnnounceKey(root);
        workspace.SyncAnnounceAdmission = () => _announcedSyncVaultPaths.Add(announceKey);
        sidebar = new FilesSidebarViewModel(
            session,
            _announce,
            _copyText,
            persisted?.ExpandedDirPaths,
            root,
            _confirmDestructive,
            _pickImportSources,
            filterUiContext: _filterUiContext,
            treeUiContext: _treeUiContext,
            treeWorker: _treeWorker,
            filterWorker: _filterWorker,
            importWorker: _importWorker);
        var switcher = new QuickSwitcherViewModel(session, root, _announce);

        workspace.FileOpened += Workspace_FileOpened;
        workspace.OpenAsked += Workspace_OpenAsked;
        workspace.OpenAnswered += Workspace_OpenAnswered;
        workspace.EditorTagActivated += Workspace_EditorTagActivated;
        workspace.ReadingTagActivated += Workspace_ReadingTagActivated;
        workspace.FocusBoundaryRequested += Workspace_FocusBoundaryRequested;
        // W5-3 (T12, T7): the creation parent is the sidebar's rule —
        // frozen by the workspace at picker open — and `{{vault}}` is
        // the root's basename; a written template note refreshes the
        // sidebar the way its own creates do.
        FilesSidebarViewModel capturedSidebar = sidebar;
        workspace.TemplateCreationParentProvider = capturedSidebar.CreationParentPath;
        workspace.TemplateVaultNameProvider =
            () => Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        workspace.TemplateNoteWritten += Workspace_TemplateNoteWritten;
        // Plan 47 CB-46, 46-51b (#2190): the workspace's presses that write ask
        // the sidebar's change gate, and say its busy sentence through it.
        workspace.StructuralChangeBusyReason = () => capturedSidebar.StructuralChangeBusyReason;
        workspace.ReportStructuralChangeBusy = capturedSidebar.TryReportStructuralChangeBusy;
        // Plan 47 CB-46 (#2190; contract 35 0bD-8): the graph's Create note is
        // off during a change with the same sentence as its reason, and the
        // workspace's create refuses a press with it.
        workspace.GraphCreateAdmissionReason = () => capturedSidebar.StructuralChangeBusyReason;
        // W5-4 F9: structural reports retarget open tabs synchronously
        // at the mutation site; the event-stream retarget stays wired
        // and no-ops on already-retargeted tabs.
        WorkspaceViewModel capturedWorkspace = workspace;
        sidebar.RetargetRequested = (oldPath, newPath) =>
            capturedWorkspace.RetargetPath(oldPath, newPath);
        // Plan 47 CB-9b (#1889; CD5(a)): a tag edit waits its turn in the
        // checked notes' save chains, through the workspace.
        sidebar.TagEditRequested = capturedWorkspace.EditTagAdmitted;
        // Plan 47 CB-9b (CD5(b)): a link rewrite stays outside the chain,
        // and clean tabs on the rewritten notes follow it.
        sidebar.LinksRewritten = capturedWorkspace.RebaselineCleanTabsAfterLinkRewrite;
        sidebar.OpenTargetRequested += FileSidebar_OpenTargetRequested;
        // §G2 TG2-6 (IG2-6): the sidebar is the canvas's note creator.
        workspace.CanvasNoteCreator = sidebar;
        // W6-2 PR A (contracts A-8, AD-11): and the graph's — and the
        // target of "Reveal in File Tree".
        workspace.GraphNoteCreator = sidebar;
        workspace.GraphRevealInSidebar = capturedSidebar.SelectPathFromSurface;
        switcher.OpenRequested += QuickSwitcher_OpenRequested;
        switcher.Dismissed += QuickSwitcher_Dismissed;
        return new WorkspaceAssembly(workspace, capturedSidebar, switcher);
    }

    private void PublishWorkspace(WorkspaceAssembly assembled)
    {
        (WorkspaceViewModel workspace, FilesSidebarViewModel sidebar, QuickSwitcherViewModel switcher) = assembled;
        Workspace = workspace;

        // Subscribed AFTER the Workspace assignment on purpose: the
        // shell observes that assignment synchronously and subscribes
        // its own sheet handlers first, so on a sheet presentation the
        // sheet's focus grab is queued BEFORE any restore this
        // handler's dismissals queue — the same converged order the
        // pickers already produce.
        workspace.PropertyChanged += Workspace_SheetPresented;

        // PINV-7: the workspace requeries far more often than the vault
        // lifecycle does — on every tab switch — and that is the frequency
        // the invariant's own example needs.
        workspace.RegisteredCommandStatesChanged = RaiseRegisteredCommandStates;
        FileSidebar = sidebar;
        // The sidebar twin, same post-assignment ordering rationale.
        sidebar.PropertyChanged += FileSidebar_SheetPresented;
        // W7-7 PR 7 (#1252, R-9): Files Sidebar → Refresh is the explicit
        // rescan; a follow-up an import or trash blocked runs when they
        // settle.
        sidebar.RescanRequested = () => RescanAsync(RescanReason.Explicit);
        // Finding 11: Refresh is available exactly when the rescan would
        // run, and says why when it is not.
        sidebar.RescanUnavailableReason = RescanUnavailableReason;
        // W7-7 PR 7 (codex PR 7 round 4, finding 2): the reverse order — no
        // import or trash STARTS while a rescan runs.
        sidebar.StructuralMutationBlockedReason = StructuralMutationBlockedReason;
        sidebar.PropertyChanged += FileSidebar_RescanBlockersChanged;
        // Plan 47 CB-46 (#2190): the graph's shown hints follow a change's
        // start and end in place.
        sidebar.PropertyChanged += FileSidebar_StructuralChangeRunningChanged;
        QuickSwitcher = switcher;
        WorkspaceReady?.Invoke(this, EventArgs.Empty);
        // WB-29 §5: the copy, once, after the landing.
        foreach (A11yEvent restored in assembled.Workspace.HotExitRestoreEvents)
        {
            _announce(restored);
        }
    }

    /// <summary>Plan 47 CB-46 (#2190): the sidebar's change flag moved, so
    /// the workspace has the graph's shown hints read again, in place.</summary>
    private void FileSidebar_StructuralChangeRunningChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (sender is not FilesSidebarViewModel sidebar
            || !ReferenceEquals(sidebar, FileSidebar)
            || eventArgs.PropertyName != nameof(FilesSidebarViewModel.IsStructuralChangeRunning))
        {
            return;
        }

        Workspace?.NotifyGraphCreateAdmissionChanged();
    }

    /// <summary>W4-8 test seam: the marker watch currently owned by
    /// this lifecycle, so a fact can prove the arm/teardown race opens
    /// no directory handles.</summary>
    internal SyncMarkerWatcher? SyncMarkerWatchForTests => _syncMarkerWatcher;

    /// <summary>#1684 test seam: the Files sidebar of a workspace the open
    /// has built and not yet published.</summary>
    internal FilesSidebarViewModel? AssembledSidebarForTests => _assembling?.Sidebar;

    /// <summary>#1684: how long an open waits for the Files tree's first
    /// publication before it publishes the workspace around a slower read —
    /// the bound a close gives a tree read (<see cref="TreeRefreshCloseBound"/>,
    /// contract 38 XD1), per lifecycle so a fact can shorten it.</summary>
    internal TimeSpan FirstTreePublicationBound { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The announce-gate key for a vault root. The root is
    /// already <c>Path.GetFullPath</c>'d by <see cref="OpenVaultAsync"/>
    /// before it reaches here, so only the trailing separator needs
    /// normalizing; the OrdinalIgnoreCase comparison lives on the set
    /// itself (see <see cref="_announcedSyncVaultPaths"/>).</summary>
    private static string SyncAnnounceKey(string root) =>
        Path.TrimEndingDirectorySeparator(root);

    /// <summary>
    /// W4-8 (SD8 + SD4): arm the bounded marker watch, THEN run the
    /// vault-open detection probe. The order is the contract, not a
    /// preference — a marker landing between a probe and a later arm
    /// emits no event and would stay invisible until the next manual
    /// refresh. <see cref="SyncMarkerWatcher.Start"/> returns with the
    /// handles open, and the probe is chained INSIDE the same hop, so
    /// there is no window between them.
    ///
    /// Why the arm is not inline: it is synchronous filesystem I/O —
    /// three <c>Directory.Exists</c> probes plus up to three
    /// <c>CreateFileW</c> calls against the vault root — and on SDR-2's
    /// exact scenario (an unresponsive SMB share, a files-on-demand
    /// OneDrive root) each of those can block for seconds. Run on the
    /// dispatcher it freezes the window at vault open. One background
    /// hop keeps the ordering contract and unblocks the UI.
    ///
    /// The generation is re-checked TWICE: once here, and once on the
    /// arming thread immediately before the handles open. A teardown
    /// can land while <see cref="PublishWorkspace"/> is still
    /// running, in which case <see cref="CloseSession"/> reads a
    /// still-null <c>_syncMarkerWatcher</c> and tears everything down —
    /// and without these checks this method would then arm three
    /// <see cref="FileSystemWatcher"/>s with no owner left to stop
    /// them. They would live for the process lifetime and hold the
    /// vault directory undeletable (SDINV-5/SDINV-8).
    /// </summary>
    private void StartSyncMarkerWatch(int generation, string root)
    {
        _syncMarkerWatcher?.Dispose();
        _syncMarkerWatcher = null;
        if (generation != Volatile.Read(ref _generation))
        {
            return;
        }

        SyncMarkerWatcher watcher = new(
            root,
            () => OnSyncMarkerFire(generation),
            _syncMarkerDebounce);
        // Published BEFORE the hop is queued, so any teardown from here
        // on finds it and stops it; Start is a no-op after Stop.
        _syncMarkerWatcher = watcher;
        _ = _runSyncMarkerArm(() =>
        {
            // Defence in depth for the hop that gets parked: a teardown
            // that already read a null field cannot be relied on to
            // stop this watcher, so prove liveness again before opening
            // a single handle.
            if (generation != Volatile.Read(ref _generation))
            {
                watcher.Dispose();
                return;
            }

            watcher.Start();
            // SD4 trigger (a): the vault-open probe, strictly after the
            // arm and back on the UI context, where the workspace's
            // refresh funnel and the SD6 gate live.
            _enqueueUi(() =>
            {
                if (generation == Volatile.Read(ref _generation))
                {
                    Workspace?.RefreshSyncDiagnostics();
                }
            });
        });
    }

    /// <summary>
    /// A debounced marker fire. <see cref="SyncMarkerWatcher"/> invokes
    /// this INSIDE its own lock — that is what makes "never fires after
    /// Stop returns" structural — so this must enqueue and return.
    ///
    /// It therefore hands the UI hop to the threadpool instead of
    /// calling <c>_enqueueUi</c> directly: the enqueue delegate is
    /// injected, and a blocking one (a dispatcher <c>Invoke</c>, or a
    /// test's inline <c>action =&gt; action()</c>) would otherwise run
    /// the whole refresh funnel under the watcher's lock and deadlock
    /// against <see cref="CloseSession"/>'s watcher stop. Structural,
    /// not a documented promise the next caller has to remember.
    ///
    /// The generation is read with <see cref="Volatile"/> because this
    /// comparison can run on a pool thread (an inline enqueue delegate
    /// never reaches the dispatcher), and the liveness re-check on the
    /// UI context is what SDINV-5 requires.
    /// </summary>
    private void OnSyncMarkerFire(int generation)
    {
        _ = Task.Run(() => _enqueueUi(() =>
        {
            if (generation == Volatile.Read(ref _generation))
            {
                Workspace?.RefreshSyncDiagnostics();
            }
        }));
    }

    /// <summary>#1280: true while a workspace teardown is deciding. Its
    /// saves pump with the window enabled, so a second close, switch or
    /// window close can arrive inside it; that one is refused rather than
    /// run nested.</summary>
    private bool _workspaceTeardownInProgress;

    /// <summary>#1280 test seam: the open vault's session, so a fact can
    /// rename or delete through core and have the change arrive as the
    /// production event does.</summary>
    internal VaultSession? SessionForTests => _session;

    private WorkspaceTeardown TryCloseWorkspace(TeardownRoute route)
    {
        if (_workspaceTeardownInProgress)
        {
            return WorkspaceTeardown.Refused;
        }
        _workspaceTeardownInProgress = true;
        WorkspaceTeardown teardown = WorkspaceTeardown.Refused;
        try
        {
            teardown = TryCloseWorkspaceCore(route);
            return teardown;
        }
        finally
        {
            _workspaceTeardownInProgress = false;
            WorkspaceCloseDecided?.Invoke(this, EventArgs.Empty);
            // XD1: a close that stays open re-issues the tree refresh it
            // skipped, so the tree never stays stale; one that closed drops
            // it with the workspace.
            bool skipped = _refreshSkippedDuringClose;
            _refreshSkippedDuringClose = false;
            if (skipped && teardown == WorkspaceTeardown.Refused)
            {
                FileSidebar?.Refresh();
            }
        }
    }

    /// <summary>WB-29 §4: how long one settle waits, and how long a Discard
    /// All blocks for its fence (under Windows' 5 s hung-window threshold).
    /// Facts shorten them.</summary>
    internal static TimeSpan HotExitSettleBudget { get; set; } = TimeSpan.FromSeconds(4);

    internal static TimeSpan HotExitDiscardBudget { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>WB-29 §4: how long signing out waits for its flush.</summary>
    internal static TimeSpan HotExitSessionEndBudget { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>WB-29 §2: how long a reopen waits for the last session's
    /// obligations before it goes without hot exit.</summary>
    internal static TimeSpan HotExitReopenWait { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>WB-29: a fact runs a route's teardown decision by itself.</summary>
    internal WorkspaceTeardown TryCloseForTests(TeardownRoute route) => TryCloseWorkspace(route);

    /// <summary>A fact's own store host; production uses the shared one.</summary>
    internal HotExitStoreHost? HotExitHostForTests { get; set; }

    private HotExitStoreHost ActiveHotExitHost => HotExitHostForTests ?? HotExitStoreHost.Shared;

    /// <summary>The key whose hold this session took, released with it (§1).</summary>
    private HotExitVaultKey? _hotExitHeldKey;

    private HotExitOpen _hotExitOpenForAssembly = HotExitOpen.None(null);

    private void PostNotKept(string reason)
    {
        var notKept = new A11yEvent.UnsavedNotesNotKept(reason);
        StatusText = SlateUniffiMethods.A11yRender(notKept).Text;
        _announce(notKept);
    }

    /// <summary>WB-29 §4: nothing is dirty, so a settle that cannot finish
    /// means an obligation is unresolved: the discard-pending prompt. Its Try
    /// again is one more settle, never a round. Null: a frame moved something,
    /// back to the loop.</summary>
    private WorkspaceTeardown? SettleCleanClose(
        WorkspaceViewModel workspace,
        HotExitWriter writer,
        bool savedAll)
    {
        while (true)
        {
            HotExitSettleResult settled = writer.Settle(HotExitSettleBudget, HotExitSettleMode.Normal);
            if (!workspace.SavesIdle || workspace.HasDirtyTabs)
            {
                return null;
            }
            if (settled.Kept)
            {
                return savedAll ? WorkspaceTeardown.ClosedAllSaved : WorkspaceTeardown.Closed;
            }
            switch (AskDiscardPending())
            {
                case DiscardPendingDecision.TryAgain:
                    break;
                case DiscardPendingDecision.CloseKeepingCopies:
                    return WorkspaceTeardown.ClosedCopiesKept;
                default:
                    return WorkspaceTeardown.Refused;
            }
        }
    }

    /// <summary>WB-29 §4: every Discard All fences, waits without pumping,
    /// and re-checks after a committed discard's settle. Null: a frame let the
    /// reader type or save, back to the loop.</summary>
    private WorkspaceTeardown? CommitDiscardAll(
        WorkspaceViewModel workspace,
        HotExitWriter writer,
        IReadOnlyList<(WorkspaceTabViewModel Tab, int Identity, long Revision)> asked)
    {
        HotExitWriter.DiscardWait wait = writer.DiscardAll(HotExitDiscardBudget);
        while (true)
        {
            if (wait == HotExitWriter.DiscardWait.Committed)
            {
                HotExitSettleResult settled = writer.Settle(HotExitSettleBudget, HotExitSettleMode.RetireOnly);
                if (!workspace.SavesIdle || !workspace.DirtyTabsStill(asked))
                {
                    return null;
                }
                if (settled.Kept)
                {
                    return WorkspaceTeardown.ClosedChangesDiscarded;
                }
            }
            switch (AskDiscardPending())
            {
                case DiscardPendingDecision.TryAgain:
                    wait = wait == HotExitWriter.DiscardWait.Committed
                        ? wait
                        : writer.RetryDiscard(HotExitDiscardBudget);
                    break;
                case DiscardPendingDecision.CloseKeepingCopies:
                    return WorkspaceTeardown.ClosedCopiesKept;
                default:
                    return WorkspaceTeardown.Refused;
            }
        }
    }

    private DiscardPendingDecision AskDiscardPending()
    {
        StatusText = SlateUniffiMethods.A11yRender(new A11yEvent.UnsavedNotesNotDiscarded()).Text;
        return _confirmDiscardPending();
    }

    /// <summary>WB-29 §2: on the load worker, after the open scan: the hold,
    /// the wait for this process's last session, the read. Core classifies the
    /// entries when <see cref="PlanHotExitForOpen"/> plans their restore
    /// (#1934).</summary>
    private HotExitOpen ReadHotExitForOpen(VaultSession session, CancelToken cancel)
    {
        HotExitStoreHost host = ActiveHotExitHost;
        if (!host.HasStore)
        {
            return HotExitOpen.None(host.UnavailableReason);
        }
        HotExitKeyResult keyResult = session.HotExitKey();
        if (keyResult is not HotExitKeyResult.Key { KeyValue: { } key })
        {
            return keyResult is HotExitKeyResult.Unavailable unavailable
                ? HotExitOpen.None(unavailable.Reason)
                : HotExitOpen.None(SlateUniffiMethods.HotExitReasonStoreUnwritable());
        }
        HotExitHoldResult hold = host.AcquireHold(key);
        if (!hold.Held)
        {
            return HotExitOpen.None(hold.Reason);
        }
        _hotExitHeldKey = key;
        host.RetryParkedRetirements(key);
        // A close that cancels this open stops the wait at once: it joins
        // this load on the dispatcher (red team PR 2).
        Task settled = host.WhenSettled(key);
        DateTime until = DateTime.UtcNow + HotExitReopenWait;
        while (!settled.Wait(TimeSpan.FromMilliseconds(50)))
        {
            // A cancelled open builds nothing, and the close resets what it
            // read, so it answers no reason: only a wait that ran out says
            // earlier work is pending (plan 47 46-43a).
            if (cancel.IsCancelled())
            {
                return HotExitOpen.None(null);
            }
            if (DateTime.UtcNow >= until)
            {
                return HotExitOpen.None(SlateUniffiMethods.HotExitReasonEarlierWorkPending());
            }
        }
        HotExitResult<HotExitSnapshot> read = host.ReadAsync(key).GetAwaiter().GetResult();
        if (read.Damaged)
        {
            return HotExitOpen.DamagedVault(key, read.ErrorReason!);
        }
        if (read.Value is not { } snapshot)
        {
            return HotExitOpen.None(read.ErrorReason);
        }
        return new HotExitOpen(
            key,
            snapshot.Epoch,
            snapshot.Entries,
            snapshot.Claims,
            null,
            Damaged: false);
    }

    /// <summary>#1934: on the load worker, after the hot-exit read: the
    /// layout's read (a second one when the first finds none), and core's
    /// plan of the kept entries over its tabs.
    /// The plan reads and hashes every kept note's file, so it never runs on
    /// the dispatcher. Every open carries the layout, so the workspace and the
    /// Files sidebar restore from one read. An open a close has cancelled
    /// builds nothing, and the close waits for this worker on the dispatcher:
    /// a close that lands before the reads stops it before it reads, and one
    /// that lands during them stops it before the plan. A read or a plan
    /// already started runs to its end.</summary>
    private HotExitOpen PlanHotExitForOpen(
        VaultSession session,
        string root,
        HotExitOpen read,
        CancelToken cancel,
        Action<int>? layoutHeld)
    {
        if (cancel.IsCancelled())
        {
            return read;
        }
        var persistence = new WorkspacePersistence(root, root: VaultRootAnchor.Of(session))
        {
            HeldAttemptForTests = layoutHeld,
        };
        // A layout another writer held past the first read's backoff gets a
        // second read, as the base's two dispatcher reads gave it; the wait
        // is the worker's. Each read opens its own store, with its own budget.
        // The last read's sharing violation, if it gave up on one, goes with
        // the layout.
        WorkspaceSnapshot? layout = persistence.Load(out IOException? heldRead)
            ?? persistence.Load(out heldRead);
        if (cancel.IsCancelled())
        {
            return read;
        }
        return read with
        {
            Layout = layout,
            LayoutHeld = heldRead,
            Plan = HotExitAdoptedPlan.For(ActiveHotExitHost, session, read, layout),
        };
    }

    /// <summary>WB-29 §4: Windows is ending the session.</summary>
    internal void FlushHotExitForSessionEnd() =>
        Workspace?.HotExit?.FlushForSessionEnd(HotExitSessionEndBudget);

    /// <summary>XB-11 (#1573, #1590; plan 45 XD1): how long a close waits for
    /// a tree read already in flight before it refuses with the sentence. A
    /// fact shortens it.</summary>
    internal static TimeSpan TreeRefreshCloseBound { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>XD1: a close that has begun cancels the tree read in flight,
    /// whoever started it (a user who pressed Refresh, then Close, wants the
    /// close), and waits for it, up to <see cref="TreeRefreshCloseBound"/>.
    /// True when the read ended inside the bound. The read's completion runs
    /// off the dispatcher (its awaits are <c>ConfigureAwait(false)</c>, and a
    /// cancelled read stops waiting for its apply), so the wait pumps where
    /// the lifecycle has a dispatcher, keeping the window painted, and
    /// blocks where it has none (a headless host).</summary>
    private bool AwaitTreeRefreshForClose(FilesSidebarViewModel sidebar)
    {
        Task read = sidebar.CancelTreeRefreshAndGetCompletion();
        if (!read.IsCompleted)
        {
            Task bounded = Task.WhenAny(read, Task.Delay(TreeRefreshCloseBound));
            if (_lifecycleDispatcher is Dispatcher dispatcher && dispatcher.CheckAccess())
            {
                PumpedWait.Until(dispatcher, bounded);
            }
            else
            {
                bounded.Wait();
            }
        }
        if (!read.IsCompleted)
        {
            // Past the bound: today's refusal, and nothing re-issued, so a
            // vault whose reads are slow is not handed another one the moment
            // this one ends (the next close then finds the tree idle).
            return false;
        }
        // The cancelled read is a refresh this close skipped: if the close is
        // refused for a later reason, it is issued again.
        _refreshSkippedDuringClose = true;
        return true;
    }

    /// <summary>
    /// The one place a successful teardown is spoken (#1280; owner decision
    /// on codex round 2b; contract 38 D-10 as amended). Mac parity: only the
    /// explicit close speaks, exactly one of VaultClosed, VaultClosedAllSaved
    /// or VaultClosedChangesDiscarded (AppState.swift
    /// <c>closeVaultFromUserAction</c> and its resolvers). Every one of those
    /// sentences ends "Returned to the welcome screen.", which is false for
    /// a switch — the open speaks VaultOpened, and mac's resolvers stay
    /// silent when they complete a switch (<c>completesVaultSwitch</c>) — and
    /// for the application closing (mac's quit posts nothing).
    /// </summary>
    private void AnnounceTeardown(WorkspaceTeardown teardown, TeardownRoute route)
    {
        if (route != TeardownRoute.Close)
        {
            return;
        }
        switch (teardown)
        {
            case WorkspaceTeardown.Closed:
            case WorkspaceTeardown.ClosedCopiesKept:
                _announce(new A11yEvent.VaultClosed());
                break;
            case WorkspaceTeardown.ClosedAllSaved:
                _announce(new A11yEvent.VaultClosedAllSaved());
                break;
            case WorkspaceTeardown.ClosedChangesDiscarded:
                _announce(new A11yEvent.VaultClosedChangesDiscarded());
                break;
        }
    }

    /// <summary>
    /// The teardown admission (#1280; contract 35 A-1). A tree read in flight
    /// is cancelled and awaited first, bounded (XD1, #1590); the sidebar work
    /// a user started (folder expansion, import, filter) still refuses the
    /// close before anything else pumps. A refresh our own saves would start
    /// while the close runs is skipped (<see cref="HandleFileChange"/>), and
    /// re-issued if the close is refused; the session teardown joins any read
    /// left, as it always did. Settling admitted
    /// saves and Save All both pump with the window enabled, so the rest of
    /// the admission runs in rounds and re-checks the admitted saves and the
    /// dirty tabs after any frame before it answers. Every save admitted
    /// before the prompt settles before the dirty state is evaluated, so the
    /// prompt asks about what is really unsaved; Discard is accepted only for
    /// exactly the dirty tabs, documents and edits read before the prompt
    /// opened, with no save pending (codex round 2a) — anything that changed
    /// while it was up is asked about again (a rename keeps a document). The session is disposed only after
    /// <see cref="WorkspaceViewModel.Dispose"/> has joined every save worker.
    /// </summary>
    private WorkspaceTeardown TryCloseWorkspaceCore(TeardownRoute route)
    {
        // XD1: a tree read in flight is cancelled and awaited, bounded; only
        // a read past the bound refuses, with the sentence it always had.
        if (FileSidebar is { IsRefreshingTree: true } sidebar && !AwaitTreeRefreshForClose(sidebar))
        {
            ReportTerminalStatus(
                "File tree refresh cancellation requested. Close the vault again after the current directory read finishes.",
                A11yPriority.Medium);
            return WorkspaceTeardown.Refused;
        }

        if (FileSidebar?.IsExpandingLoaded == true || FileSidebar?.IsLoadingChildren == true)
        {
            FileSidebar.CancelExpandLoaded();
            FileSidebar.CancelChildExpansions();
            ReportTerminalStatus(
                "Folder expansion cancellation requested. Close the vault again after the current directory read finishes.",
                A11yPriority.Medium);
            return WorkspaceTeardown.Refused;
        }

        if (FileSidebar?.IsImporting == true)
        {
            FileSidebar.CancelImport();
            ReportTerminalStatus(
                "Import cancellation requested. Close the vault again after completed copies finish reconciling.",
                A11yPriority.Medium);
            return WorkspaceTeardown.Refused;
        }

        if (FileSidebar?.CancelFilter() == true)
        {
            ReportTerminalStatus(
                "File filter cancellation requested. Close the vault again after the current query finishes.",
                A11yPriority.Medium);
            return WorkspaceTeardown.Refused;
        }

        bool savedAll = false;
        for (int round = 0; round < WorkspaceViewModel.MaxPumpedAdmissionRounds; round++)
        {
            // Admitted saves settle first; the settle pumped, so the saves
            // and the dirty state are checked again.
            if (Workspace is WorkspaceViewModel settling && !settling.SavesIdle)
            {
                if (!settling.SettleSaves())
                {
                    return WorkspaceTeardown.Refused;
                }
                continue;
            }

            // Codex round 4: a clean tab whose settled save faulted is not
            // saved (D-10); the close would pass it without asking, so it
            // stays open instead, with the existing line.
            if (Workspace is WorkspaceViewModel faulted && faulted.HasCleanTabWithAFaultedSave)
            {
                ReportTerminalStatus(
                    "Vault remains open because one or more notes could not be saved.",
                    A11yPriority.High);
                return WorkspaceTeardown.Refused;
            }

            if (Workspace is not WorkspaceViewModel workspace || !workspace.HasDirtyTabs)
            {
                if (Workspace is not WorkspaceViewModel settling2 || settling2.HotExit is not { } clean)
                {
                    return savedAll ? WorkspaceTeardown.ClosedAllSaved : WorkspaceTeardown.Closed;
                }
                // WB-29 §4: every close settles what the vault owes, then
                // re-checks: a frame that let the reader edit or save goes
                // back through the loop.
                WorkspaceTeardown? settled = SettleCleanClose(settling2, clean, savedAll);
                if (settled is { } done)
                {
                    return done;
                }
                continue;
            }

            // WB-29 §4: application close and switch close kept, unasked,
            // when the settle kept everything and nothing moved in its frames.
            if (route != TeardownRoute.Close && workspace.HotExit is { } keeping)
            {
                IReadOnlyList<(WorkspaceTabViewModel Tab, int Identity, long Revision)> settling3 =
                    workspace.DirtyTabsForPrompt();
                HotExitSettleResult kept = keeping.Settle(HotExitSettleBudget, HotExitSettleMode.Normal);
                if (kept.Kept)
                {
                    if (workspace.SavesIdle && workspace.DirtyTabsStill(settling3))
                    {
                        return WorkspaceTeardown.ClosedKept;
                    }
                    continue;
                }
                if (kept.Reason is { } reason)
                {
                    PostNotKept(reason);
                }
                // The settle pumped: what the prompt asks about is read below.
                if (!workspace.SavesIdle)
                {
                    continue;
                }
            }

            // What the prompt asks about, read BEFORE it opens.
            IReadOnlyList<(WorkspaceTabViewModel Tab, int Identity, long Revision)> asked =
                workspace.DirtyTabsForPrompt();
            VaultCloseDecision decision = _confirmUnsavedClose();
            if (decision == VaultCloseDecision.Cancel)
            {
                return WorkspaceTeardown.Refused;
            }

            if (decision == VaultCloseDecision.SaveAll)
            {
                if (Workspace is not WorkspaceViewModel saving || !saving.SaveAll())
                {
                    ReportTerminalStatus(
                        "Vault remains open because one or more notes could not be saved.",
                        A11yPriority.High);
                    return WorkspaceTeardown.Refused;
                }
                // Save All pumped: an edit typed or a tab opened meanwhile is
                // caught by the next round, never dropped.
                savedAll = true;
                continue;
            }

            // Discard: accepted only for exactly what was asked about, with
            // nothing pending. A save admitted, or an edit made, while the
            // prompt was up settles and is asked about again.
            if (Workspace is not WorkspaceViewModel discarding
                || !discarding.SavesIdle
                || !discarding.DirtyTabsStill(asked))
            {
                continue;
            }
            if (discarding.HotExit is not { Key: not null } discardWriter)
            {
                return WorkspaceTeardown.ClosedChangesDiscarded;
            }
            WorkspaceTeardown? discarded = CommitDiscardAll(discarding, discardWriter, asked);
            if (discarded is { } finished)
            {
                return finished;
            }
        }

        ReportTerminalStatus(
            "Vault remains open because one or more notes could not be saved.",
            A11yPriority.High);
        return WorkspaceTeardown.Refused;
    }

    private void FileSidebar_OpenTargetRequested(
        object? sender,
        (string Path, WorkspaceOpenTarget Target, bool FocusEditor) request)
    {
        // W7-7 (R-2): the sidebar withholds the editor's focus only for a
        // selection-driven open, which the workspace then treats as a
        // selection: the note shows, focus stays on the row, no tab focus
        // is spoken and no dirty-note dialog is raised.
        Workspace?.OpenPath(request.Path, request.Target, fromSelection: !request.FocusEditor);
    }

    private void Workspace_FileOpened(object? sender, string path)
    {
        QuickSwitcher?.RecordOpen(path);
        // Plan 47 CB-39: a silent seat's note that opened has had its open. The
        // open's intent comes with its ask and its answer (PR 46-21b, #2094).
        FileSidebar?.NoteOpenedInTheWorkspace(path);
    }

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094): an open was asked, before the
    /// workspace's dirty-tab gate: the Files sidebar takes its place among its
    /// intents now.</summary>
    private void Workspace_OpenAsked(object? sender, string path) =>
        FileSidebar?.OpenAskedInTheWorkspace(path);

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094): the open asked last was answered,
    /// opened or refused.</summary>
    private void Workspace_OpenAnswered(object? sender, (string Path, bool Opened) answer) =>
        FileSidebar?.OpenAnsweredInTheWorkspace(answer.Path, answer.Opened);

    /// <summary>W5-3 (T7): a template note was written outside the
    /// sidebar's own mutation paths, which refresh inline — this one
    /// refreshes the tree the same way so the new note is visible and
    /// selectable immediately.</summary>
    private void Workspace_TemplateNoteWritten(object? sender, string path)
    {
        // W5-4 F10: the template create is a CREATE — a structural
        // history barrier exactly like newNote (mac's table; red team,
        // contracts 1) — a stale inverse must never replay against a
        // name the template note now owns. Plan 47 CB-39: and a gesture that
        // names no row, so a Reveal still waiting never opens over it.
        FileSidebar?.TemplateNoteLanded(path);
    }

    private void Workspace_EditorTagActivated(object? sender, string tag) =>
        FileSidebar?.ActivateTag(tag);

    /// <summary>
    /// W5-2 SD-4: a reading-view tag opens the tag-scoped search
    /// overlay, never the sidebar filter. The shell's modal gate runs
    /// first — an overlay must not open (invisibly) beneath a sheet —
    /// and refusal leaves the overlay untouched: no cleared query, no
    /// armed scope. Past the gate, <see
    /// cref="SearchOverlayViewModel.OpenTagScoped"/> performs mac's
    /// exact ordering (clear query, open, scope last).
    /// </summary>
    private void Workspace_ReadingTagActivated(object? sender, string tag)
    {
        SearchOverlayViewModel search = Search;
        if (!search.IsOpen && SearchOpenAdmission?.Invoke() == false)
        {
            return;
        }

        search.OpenTagScoped(tag);
    }

    private void Workspace_FocusBoundaryRequested(
        object? sender,
        WorkspaceFocusBoundary boundary) =>
        WorkspaceFocusBoundaryRequested?.Invoke(this, boundary);

    /// <summary>
    /// Invariant 6's presentation-time admission (codex round 11,
    /// #742). A sheet may PRESENT from a deferred continuation — the
    /// files-citing load, the bases edit-JSON fetch, a citation
    /// summary parked on <c>RowsPublished</c> — and the modal decision
    /// taken at command dispatch is stale by the time the sheet lands:
    /// a picker opened during that window would sit hidden-but-live
    /// beneath the sheet, the round-1/round-10 class SD-5 retires.
    /// Enforced here, reactively, the moment a sheet property becomes
    /// non-null, so every present and future presentation path is
    /// covered without per-site admission calls. All three dismissals
    /// are idempotent; the palette arm also fires during the
    /// sanctioned P9 transient (a palette-invoked SYNCHRONOUS sheet),
    /// where it runs the dismissal P9 itself would run moments later.
    /// P9's subsequent success steps survive that early dismissal:
    /// <c>RecordInvocation(row.Id)</c> reads only its parameter, never
    /// palette state, and P9's own <c>Dismiss()</c> becomes a no-op.
    /// </summary>
    private void Workspace_SheetPresented(
        object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (sender is not WorkspaceViewModel workspace
            || !ReferenceEquals(workspace, Workspace))
        {
            return;
        }

        // A flat name-by-name read, the CurrentModalSurfaceState
        // idiom: each arm sits next to the property it reads, so a
        // wrong-property error is visible here rather than hidden in
        // shared plumbing. Census-pinned against the sheet members of
        // ModalSurface in ModalSurfaceTests.
        bool presented = eventArgs.PropertyName switch
        {
            nameof(WorkspaceViewModel.AddPropertySheet) =>
                workspace.AddPropertySheet is not null,
            nameof(WorkspaceViewModel.BulkRenameSheet) =>
                workspace.BulkRenameSheet is not null,
            nameof(WorkspaceViewModel.CitationDetails) =>
                workspace.CitationDetails is not null,
            nameof(WorkspaceViewModel.CitationSummary) =>
                workspace.CitationSummary is not null,
            nameof(WorkspaceViewModel.FilesCiting) =>
                workspace.FilesCiting is not null,
            nameof(WorkspaceViewModel.DashboardEditorSheet) =>
                workspace.DashboardEditorSheet is not null,
            nameof(WorkspaceViewModel.BaseQueryBuilderSheet) =>
                workspace.BaseQueryBuilderSheet is not null,
            nameof(WorkspaceViewModel.TemplatePickerSheet) =>
                workspace.TemplatePickerSheet is not null,
            nameof(WorkspaceViewModel.TemplateFlowSheet) =>
                workspace.TemplateFlowSheet is not null,
            nameof(WorkspaceViewModel.CanvasCardEditorSheet) =>
                workspace.CanvasCardEditorSheet is not null,
            nameof(WorkspaceViewModel.CanvasCardPickerSheet) =>
                workspace.CanvasCardPickerSheet is not null,
            nameof(WorkspaceViewModel.CanvasPromptSheet) =>
                workspace.CanvasPromptSheet is not null,
            _ => false,
        };
        if (!presented)
        {
            return;
        }

        // SUPERSEDE, not Close, for search (red team after round 11):
        // the landing sheet is borrowing the screen the way the
        // palette does, so the scope survives and Ctrl+Shift+F after
        // the sheet restores the overlay the user actually had.
        // Backing fields, not the lazy getters: closing a picker that
        // was never constructed should not construct it — in a
        // window-free host the Palette getter registers the whole
        // command catalog as a side effect of this dispatch.
        _search?.Supersede();
        QuickSwitcher?.Dismiss();
        _palette?.Dismiss();
    }

    /// <summary>W5-4 (F4): the workspace observer's SIDEBAR twin —
    /// the Move-To sheet lives on <see cref="FilesSidebarViewModel"/>,
    /// and its presentation must close the pickers reactively exactly
    /// as a workspace sheet's does. Census-pinned in
    /// <c>ModalSurfaceTests</c>.</summary>
    private void FileSidebar_SheetPresented(
        object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (sender is not FilesSidebarViewModel sidebar
            || !ReferenceEquals(sidebar, FileSidebar))
        {
            return;
        }

        bool presented = eventArgs.PropertyName switch
        {
            nameof(FilesSidebarViewModel.MoveToSheet) =>
                sidebar.MoveToSheet is not null,
            _ => false,
        };
        if (!presented)
        {
            return;
        }

        _search?.Supersede();
        QuickSwitcher?.Dismiss();
        _palette?.Dismiss();
    }

    /// <summary>Test seam (WB-25 stage 2): runs on the load's worker right
    /// before the open's scan — the load's one core call now that Quick Open
    /// lists nothing — with the open's token. Production never sets it.</summary>
    internal Action<CancelToken>? OpenScanStartingForTests { get; set; }

    /// <summary>Test seam (#1934): the open's layout read on the load's worker
    /// runs it at each wait that finds workspace.json held, with the wait's
    /// index, as <see cref="WorkspacePersistence.HeldAttemptForTests"/> does.
    /// Production never sets it.</summary>
    internal Action<int>? LayoutHeldAttemptForTests { get; set; }

    /// <summary>Test seam (WB-29): runs on the load's worker right after the
    /// open's hot-exit read, the vault held. Production never sets it.</summary>
    internal Action? HotExitReadForTests { get; set; }

    /// <summary>Test seam (plan 47 46-43a): what the open's hot-exit read
    /// answered. <see cref="HotExitReadForTests"/> reads it on the load's
    /// worker, before a close resets it.</summary>
    internal HotExitOpen HotExitOpenForTests => _hotExitOpenForAssembly;

    private void QuickSwitcher_OpenRequested(
        object? sender,
        (string Path, WorkspaceOpenTarget Target) request)
    {
        Workspace?.OpenPath(request.Path, request.Target);
    }

    private void QuickSwitcher_Dismissed(object? sender, EventArgs e) =>
        QuickSwitcherDismissed?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// A search activation (contract S9): open the hit in the CURRENT
    /// tab (contract S10 — no modifier variants; mac's ⌘Return is
    /// rejected by its own key monitor and only ⌘-click works, so
    /// Windows builds neither), derive the match line host-side, park
    /// the caret at its start, and announce
    /// <c>SearchResultOpened(filename, line, snippet)</c> with the
    /// WHOLE-FILE line number.
    /// </summary>
    /// <remarks>
    /// The overlay has already closed and recorded the recent
    /// (record→close→open, the phase-1 ordering fact); this handler runs
    /// synchronously after it on the UI thread — the Windows tab load is
    /// synchronous, so there is no mac-style await on a pending note
    /// load. An open the dirty-navigation prompt refuses leaves the user
    /// on their current note, so nothing is scrolled or announced.
    /// </remarks>
    private void Search_OpenRequested(object? sender, SearchOpenRequest request)
    {
        if (Workspace is not WorkspaceViewModel workspace)
        {
            return;
        }

        // S10: opening a file that is already the selected file does not
        // re-open it (mac wasAlreadyOpen, AppState.swift:9471-9477).
        WorkspaceTabViewModel? active = workspace.ActiveGroup.ActiveTab;
        bool alreadyActive = active is { IsMarkdown: true }
            && string.Equals(active.Path, request.Path, StringComparison.Ordinal);
        if (!alreadyActive)
        {
            workspace.OpenPath(request.Path, WorkspaceOpenTarget.CurrentTab);
        }

        WorkspaceTabViewModel? tab = workspace.ActiveGroup.ActiveTab;
        if (tab is not { IsMarkdown: true }
            || !string.Equals(tab.Path, request.Path, StringComparison.Ordinal))
        {
            return;
        }

        if (tab.LoadFailureEvent is not null)
        {
            // #1266: the note could not load, so that is the open's outcome:
            // the open spoke it, unless the note was already showing.
            if (alreadyActive && tab.TakeUnspokenLoadFailure() is { } failed)
            {
                _announce(failed);
            }
            return;
        }

        int fileLine = DeriveSearchResultLine(tab, request);
        // The caret park follows the W4-3 dirty posture rather than mac's
        // unverified scroll: a dirty or externally stale buffer no longer
        // matches the indexed bytes the line was derived from, so the
        // caret stays put (the silent non-move is the honest observable).
        // The announcement still fires — the note did open, and the line
        // describes the saved note the search indexed.
        if (!tab.IsDirty && !tab.IsExternallyStale)
        {
            tab.EditorInteractions?.RequestCaret(
                SearchLineLocator.LineStartOffset(tab.Text, fileLine));
        }

        _announce(new A11yEvent.SearchResultOpened(
            Path.GetFileName(request.Path),
            (uint)fileLine,
            request.Snippet));
    }

    /// <summary>
    /// The whole-file line for an activated hit. The scan runs over the
    /// BODY (mac scans its body-space buffer) and the result is rebased
    /// to file space with core's <c>BodyLineOffset</c> — the one
    /// conversion authority (<c>read_note_parts</c>, the U3-5 law:
    /// frontmatter geometry is never re-derived host-side). Windows
    /// buffers are whole-file, so the same number both scrolls the
    /// editor and is announced (mac needs <c>fileLine(fromBodyLine:)</c>
    /// only for the announcement).
    /// </summary>
    private int DeriveSearchResultLine(
        WorkspaceTabViewModel tab, SearchOpenRequest request)
    {
        if (_session is VaultSession session)
        {
            try
            {
                NotePartsBundle parts = session.ReadNoteParts(request.Path);
                return SearchLineLocator.FirstTokenLine(parts.Body, request.Query)
                    + (int)parts.BodyLineOffset;
            }
            catch (VaultException)
            {
                // The note opened but its parts read failed (deleted in
                // the gap, a reparse refusal): degrade to a whole-file
                // scan of the loaded buffer, which is already file-space.
            }
        }

        return SearchLineLocator.FirstTokenLine(tab.Text, request.Query);
    }

    /// <summary>WB-9 (#1319): Open and the recent vaults run while an open
    /// runs; a press then restates the opening status instead of raising a
    /// folder picker or the "Vault Not Found" box over it.</summary>
    private bool AdmitOpenCommand()
    {
        if (IsOpening || IsBusy)
        {
            RestateOpeningStatus();
            return false;
        }

        // Red team: before the open begins, the command's own picker, box
        // or close holds the keys; a press there (a chord the close's pump
        // lets through, an automation Invoke) raises no second one.
        return _openCommandsRunning == 0;
    }

    private void RestateOpeningStatus()
    {
        // W0.5-3 residue: Windows lifecycle opening-status restatement.
        _announce(new A11yEvent.HostComposed(StatusText, A11yPriority.Medium));
    }

    private void ReportTerminalStatus(string message, A11yPriority priority)
    {
        StatusText = message;
        // W0.5-3 residue: Windows lifecycle/error availability copy.
        _announce(new A11yEvent.HostComposed(message, priority));
    }

    private void RaiseCommandStates()
    {
        _openVaultCommand.RaiseCanExecuteChanged();
        _openRecentCommand.RaiseCanExecuteChanged();
        _closeVaultCommand.RaiseCanExecuteChanged();
        // W7-7 PR 7 (finding 11): the initial scan is one of Refresh's
        // blockers.
        FileSidebar?.RaiseRefreshAvailabilityChanged();

        // PINV-7: requery the registered catalog by ENUMERATION, so a
        // newly registered command cannot be silently omitted the way the
        // four hand-maintained lists allow. Only meaningful once the
        // bridge exists, hence the null check — an unopened palette has
        // registered nothing yet.
        RaiseRegisteredCommandStates();
    }

    /// <summary>
    /// PINV-7: requery the registered catalog by ENUMERATION, so a newly
    /// registered command cannot be silently omitted the way the
    /// hand-maintained lists allow. No-op until the bridge exists.
    /// </summary>
    private void RaiseRegisteredCommandStates()
    {
        if (_paletteSource is not null)
        {
            SlateCommandRegistrar.RaiseCommandStates(this);
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

internal sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Predicate<object?> _canExecute;

    public RelayCommand(Action<object?> execute, Predicate<object?> canExecute)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _canExecute(parameter);
    public void Execute(object? parameter) => _execute(parameter);
    public void RaiseCanExecuteChanged() =>
        Commands.CommandKeysFirst.Raise(this, static self => ((RelayCommand)self).CanExecuteChanged?.Invoke(self, EventArgs.Empty));
}

/// <summary>WB-9: what a hosted fact supplies to the shipped window's vault
/// open — the folder pick, the open's two phases, the recents file (never
/// the user's), the missing-recent box and a view of every posted line.
/// Production passes none.</summary>
internal sealed record VaultOpenSeams(
    Func<Task<string?>>? PickVault = null,
    Func<string, Task<VaultSession>>? OpenSession = null,
    Func<Func<ScanReport>, Task<ScanReport>>? SessionLoad = null,
    RecentVaultsStore? RecentVaults = null,
    Func<RecentVault, Task<bool>>? ConfirmRemoveMissingRecent = null,
    Func<RecentVault, Task<bool>>? ConfirmOpenSlateOnlyRecent = null,
    Action<RenderedAnnouncement>? ObservePosted = null,
    Func<Action, CancellationToken, Task>? TreeWorker = null);

internal sealed class AsyncRelayCommand : ICommand, Commands.IUnavailableReason
{
    private readonly Func<object?, Task> _execute;
    private readonly Predicate<object?> _canExecute;
    private readonly Func<string?>? _unavailableReason;
    private readonly bool _admitWhileExecuting;
    private bool _isExecuting;

    public AsyncRelayCommand(
        Func<object?, Task> execute,
        Func<bool> canExecute,
        Func<string?>? unavailableReason = null,
        bool admitWhileExecuting = false)
        : this(execute, _ => canExecute(), unavailableReason, admitWhileExecuting)
    {
    }

    /// <param name="admitWhileExecuting">WB-9 (#1319): true leaves re-entry
    /// to the owner — the command stays enabled while it runs, and its
    /// delegate decides what a second press does.</param>
    public AsyncRelayCommand(
        Func<object?, Task> execute,
        Predicate<object?> canExecute,
        Func<string?>? unavailableReason = null,
        bool admitWhileExecuting = false)
    {
        _execute = execute;
        _canExecute = canExecute;
        _unavailableReason = unavailableReason;
        _admitWhileExecuting = admitWhileExecuting;
    }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => (_admitWhileExecuting || !_isExecuting) && _canExecute(parameter);

    /// <summary>W7-7 PR 7 (codex PR 7 round 4, finding 2): why the command
    /// cannot run, when its owner knows — null leaves the generic reason.</summary>
    public string? UnavailableReason => _unavailableReason?.Invoke();

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        if (_admitWhileExecuting)
        {
            try
            {
                await _execute(parameter);
            }
            catch (Exception exception)
            {
                HostLog.Write(HostDiagnosticEvent.VaultCommandFailed, exception);
            }

            return;
        }

        // Plan 47 CB-17b (red team F3): the press's off and the work's synchronous part are
        // one raise, for the state the press ends in. Work that ends inside the press (a
        // completed or a faulted task) turned the command off and on in one turn; raised
        // apart, the off moved the keys off its button (CommandKeysFirst), where WPF had
        // left them before.
        Task running;
        _isExecuting = true;
        using (Commands.CommandKeysFirst.Hold())
        {
            RaiseCanExecuteChanged();
            try
            {
                running = _execute(parameter);
            }
            catch (Exception exception)
            {
                running = Task.FromException(exception);
            }

            if (running.IsCompleted)
            {
                _isExecuting = false;
                RaiseCanExecuteChanged();
            }
        }

        try
        {
            await running;
        }
        catch (Exception exception)
        {
            HostLog.Write(HostDiagnosticEvent.VaultCommandFailed, exception);
        }
        finally
        {
            if (_isExecuting)
            {
                _isExecuting = false;
                RaiseCanExecuteChanged();
            }
        }
    }

    public void RaiseCanExecuteChanged() =>
        Commands.CommandKeysFirst.Raise(this, static self => ((AsyncRelayCommand)self).CanExecuteChanged?.Invoke(self, EventArgs.Empty));
}

internal sealed class UiProgressListener : ScanProgressListener
{
    private readonly object _gate = new();
    private readonly Action<Action> _enqueueUi;
    private readonly Action<ScanProgress> _emit;
    private ScanProgress.Started? _pendingStarted;
    private ScanProgress.FileIndexed? _pendingFileIndexed;
    private ScanProgress? _pendingTerminal;
    private bool _terminalSeen;
    private bool _dispatchScheduled;

    public UiProgressListener(Action<Action> enqueueUi, Action<ScanProgress> emit)
    {
        _enqueueUi = enqueueUi;
        _emit = emit;
    }

    public void OnProgress(ScanProgress @event)
    {
        lock (_gate)
        {
            if (_terminalSeen)
            {
                return;
            }

            switch (@event)
            {
                case ScanProgress.Started started:
                    _pendingStarted = started;
                    break;
                case ScanProgress.FileIndexed indexed:
                    _pendingFileIndexed = indexed;
                    break;
                case ScanProgress.Finished or ScanProgress.Cancelled or ScanProgress.Failed:
                    _terminalSeen = true;
                    _pendingTerminal = @event;
                    break;
            }

            if (_dispatchScheduled)
            {
                return;
            }

            _dispatchScheduled = true;
        }

        _enqueueUi(Drain);
    }

    private void Drain()
    {
        ScanProgress? started;
        ScanProgress? indexed;
        ScanProgress? terminal;
        lock (_gate)
        {
            started = _pendingStarted;
            indexed = _pendingFileIndexed;
            terminal = _pendingTerminal;
            _pendingStarted = null;
            _pendingFileIndexed = null;
            _pendingTerminal = null;
            _dispatchScheduled = false;
        }

        if (started is not null)
        {
            _emit(started);
        }
        if (indexed is not null)
        {
            _emit(indexed);
        }
        if (terminal is not null)
        {
            _emit(terminal);
        }
    }
}

internal sealed class UiVaultEventListener : VaultEventListener
{
    private readonly Action<EventErrorCode, string, string> _onError;
    private readonly Action<FileChangeEvent> _onFileChange;
    private readonly Action<IndexPhase, ulong> _onIndexPhase;
    private readonly Action _onExternalChange;

    public UiVaultEventListener(
        Action<EventErrorCode, string, string> onError,
        Action<FileChangeEvent> onFileChange,
        Action<IndexPhase, ulong> onIndexPhase,
        Action onExternalChange)
    {
        _onError = onError;
        _onFileChange = onFileChange;
        _onIndexPhase = onIndexPhase;
        _onExternalChange = onExternalChange;
    }

    public void OnError(EventErrorCode code, string path, string message) =>
        _onError(code, path, message);
    public void OnFileChange(FileChangeEvent @event) => _onFileChange(@event);
    public void OnIndexPhase(IndexPhase phase, ulong filesSeen) =>
        _onIndexPhase(phase, filesSeen);

    /// <summary>Plan 43 PR 20b (#1267): core's vault watcher saw files
    /// change outside this session — one call per coalesced burst, from
    /// its own thread ("slate-watch"), no session lock held, no paths. Like
    /// the other arms it only marshals to the UI thread, where the
    /// lifecycle asks for a Watcher rescan.</summary>
    public void OnExternalChange() => _onExternalChange();
}
