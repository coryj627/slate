// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows.Threading;
using System.Windows.Input;
using SlateWindows.Commands;
using SlateWindows.FileManagement;
using uniffi.slate_uniffi;

namespace SlateWindows;

internal enum SidebarSortMode
{
    NameAscending,
    NameDescending,
    ModifiedNewest,
    ModifiedOldest,
    CreatedNewest,
    CreatedOldest,
}

internal enum FileTreeChildLoadState
{
    Unloaded,
    Loading,
    Loaded,
    Failed,
}

internal sealed class FileTreeNodeViewModel : BindableBase
{
    private readonly FilesSidebarViewModel? _owner;
    private bool _isExpanded;
    private bool _isBatchSelected;
    private bool _isSelected;
    private ObservableCollection<FileTreeNodeViewModel> _children = [];
    private FileTreeChildLoadState _childLoadState;
    private object? _treeIdentity;

    private FileTreeNodeViewModel(string loadingLabel)
    {
        Name = loadingLabel;
        Path = string.Empty;
        IsPlaceholder = true;
        _childLoadState = FileTreeChildLoadState.Loaded;
    }

    private FileTreeNodeViewModel(string groupLabel, IEnumerable<FileTreeNodeViewModel> children)
    {
        Name = groupLabel;
        Path = string.Empty;
        IsGroupHeader = true;
        _isExpanded = true;
        _childLoadState = FileTreeChildLoadState.Loaded;
        foreach (FileTreeNodeViewModel child in children)
        {
            Children.Add(child);
        }
    }

    public FileTreeNodeViewModel(
        FilesSidebarViewModel owner,
        string path,
        string name,
        bool isDirectory,
        int level,
        bool hasChildren,
        bool hasFolderNote = false,
        FileSummary? summary = null)
    {
        _owner = owner;
        Path = path;
        Name = name;
        IsDirectory = isDirectory;
        Level = level;
        HasFolderNote = hasFolderNote;
        Summary = summary;
        if (isDirectory && hasChildren)
        {
            Children.Add(new FileTreeNodeViewModel("Loading…"));
            _childLoadState = FileTreeChildLoadState.Unloaded;
        }
        else
        {
            _childLoadState = FileTreeChildLoadState.Loaded;
        }
    }

    public static FileTreeNodeViewModel Loading() => new("Loading…");
    public static FileTreeNodeViewModel Error(string label) => new(label);
    public static FileTreeNodeViewModel Overflow(string label) => new(label);
    public static FileTreeNodeViewModel Group(
        string label,
        IEnumerable<FileTreeNodeViewModel> children) => new(label, children);

    public string Path { get; }
    public string Name { get; private set; }
    public bool IsDirectory { get; }
    public bool IsPlaceholder { get; }
    public bool IsGroupHeader { get; }
    public bool IsBatchSelectable => !IsPlaceholder && !IsGroupHeader;
    public int Level { get; }
    public bool HasFolderNote { get; private set; }
    public FileSummary? Summary { get; private set; }
    public ObservableCollection<FileTreeNodeViewModel> Children => _children;
    internal FileTreeChildLoadState ChildLoadState => _childLoadState;
    internal bool IsAttachedToTree(object treeIdentity) =>
        ReferenceEquals(_treeIdentity, treeIdentity);

    public string DisplayName => Summary?.DisplayName ?? Name;
    public string KindLabel => IsGroupHeader ? "group" : IsDirectory ? "folder" : "file";
    public string AutomationName => IsPlaceholder
        ? Name
        : $"{DisplayName}, {KindLabel}{(HasFolderNote ? ", has folder note" : string.Empty)}";

    /// <summary>Plan 43 PR 20b (#1267): what a name that falls back to the
    /// item reads — the row's own name, never this type's (the shortcut
    /// slot's rule, below). UI Automation names a row the tree has let go of
    /// through its item: the shell gate's scan, holding a row a watcher run's
    /// publication removed, read "SlateWindows.FileTreeNodeViewModel".</summary>
    public override string ToString() => AutomationName;

    public string MetadataText
    {
        get
        {
            if (Summary is null)
            {
                return HasFolderNote ? "Folder note" : string.Empty;
            }

            var parts = new List<string>();
            if (Summary.WordCount is uint words)
            {
                parts.Add($"{words:N0} words");
            }

            if (Summary.TaskTotal > 0)
            {
                parts.Add($"{Summary.TaskOpen:N0} of {Summary.TaskTotal:N0} tasks open");
            }

            if (!string.IsNullOrWhiteSpace(Summary.CreatedDate))
            {
                parts.Add($"created {Summary.CreatedDate}");
            }

            return string.Join(" · ", parts);
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            // Plan 47 CB-46 (#1955): a selection WPF's tree makes of this row
            // while it closes is no pick. Marked ahead of the change, which a
            // close the view model starts carries to the tree, and its
            // selection, before it returns.
            if (_isExpanded && !value)
            {
                _owner?.RowClosing(this);
            }

            if (!SetField(ref _isExpanded, value))
            {
                return;
            }

            if (value)
            {
                _owner?.LoadChildren(this);
            }
            else
            {
                ResetChildLoadAfterCollapse();
                _owner?.CancelChildExpansion(this);
                // Plan 47 CB-39: a Reveal waiting through this folder ends.
                _owner?.FolderCollapsed(this);
            }

            // Plan 47 CB-46 (#1955): a row the keys
            // came from inside it is hidden or shown again.
            _owner?.KeysRowsChanged();
        }
    }

    public bool IsBatchSelected
    {
        get => _isBatchSelected;
        set
        {
            if (IsBatchSelectable && SetField(ref _isBatchSelected, value))
            {
                OnPropertyChanged(nameof(BatchItemStatus));
                _owner?.BatchCheckChanged(this);
            }
        }
    }

    /// <summary>W7-7 (R-2, OD-2): the row's UIA ItemStatus. The batch
    /// check box left the arrow order (Space on the row toggles it), so
    /// the row the reader is on reports the state itself; the "N items
    /// selected" announcement stays the audible feedback.</summary>
    public string BatchItemStatus => _isBatchSelected ? "Checked for batch actions" : string.Empty;

    /// <summary>Whether this folder's children are COMPLETELY loaded
    /// real rows — the signal the batch-check reconciliation uses to
    /// distinguish "provably gone" from "merely unmaterialized"
    /// (codex rounds 5-6): the load state must be Loaded AND no
    /// placeholder of any shape may remain (Loading…, error, or
    /// overflow rows all make the listing non-authoritative).</summary>
    internal bool HasLoadedChildren =>
        _childLoadState == FileTreeChildLoadState.Loaded
        && Children.All(child => !child.IsPlaceholder);

    /// <summary>W5-4 (verification 1): the VM→view selection channel.
    /// The container style binds TreeViewItem.IsSelected TwoWay, so a
    /// publication-time restore materializes as the REAL tree
    /// selection (and the view's own selection moves keep the node
    /// state honest). The container's resulting SelectedItemChanged
    /// re-enters the sidebar's SelectedNode setter with the SAME node
    /// and no-ops there.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    internal void RenameTo(string name)
    {
        Name = name;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(AutomationName));
    }

    internal bool MarkExpandedWithoutLoading()
    {
        return SetField(ref _isExpanded, true, nameof(IsExpanded));
    }

    /// <summary>Publication-time batch-check rebind (codex round 4):
    /// no per-node announcement — the owner recomputes the count once
    /// after the whole rebind.</summary>
    internal bool MarkBatchSelectedSilently()
    {
        if (!IsBatchSelectable || !SetField(ref _isBatchSelected, true, nameof(IsBatchSelected)))
        {
            return false;
        }

        OnPropertyChanged(nameof(BatchItemStatus));
        return true;
    }

    internal bool PrepareChildLoad()
    {
        if (!IsDirectory || _childLoadState is FileTreeChildLoadState.Loading or FileTreeChildLoadState.Loaded)
        {
            return false;
        }

        _childLoadState = FileTreeChildLoadState.Loading;
        if (Children.Count != 1 || !Children[0].IsPlaceholder || Children[0].Name != "Loading…")
        {
            ReplaceChildrenCore(new ObservableCollection<FileTreeNodeViewModel> { Loading() });
        }

        return true;
    }

    internal void ResetChildLoadAfterCollapse()
    {
        if (_childLoadState == FileTreeChildLoadState.Loading)
        {
            _childLoadState = FileTreeChildLoadState.Unloaded;
        }
        else if (_childLoadState == FileTreeChildLoadState.Failed)
        {
            _childLoadState = FileTreeChildLoadState.Unloaded;
        }
    }

    /// <summary>WB-10 (#1293): this folder level could not be listed.</summary>
    internal bool ChildLoadFailed => _childLoadState == FileTreeChildLoadState.Failed;

    internal void FailChildLoad(string label)
    {
        _childLoadState = FileTreeChildLoadState.Failed;
        ReplaceChildrenCore(new ObservableCollection<FileTreeNodeViewModel> { Error(label) });
    }

    internal void CancelChildLoad(string label)
    {
        if (IsExpanded && _childLoadState == FileTreeChildLoadState.Loading)
        {
            FailChildLoad(label);
        }
    }

    internal void AttachToTree(object treeIdentity)
    {
        _treeIdentity = treeIdentity;
        foreach (FileTreeNodeViewModel child in Children)
        {
            child.AttachToTree(treeIdentity);
        }
    }

    /// <summary>#1515: a rescan's reconcile keeps this row for
    /// <paramref name="fresh"/>, its row in the fresh listing — the same
    /// path, name, kind and level — and gives it what that listing says of
    /// the file now: its summary and its folder-note state. Each property
    /// that reads them and now reads otherwise says so, so the row, its
    /// container and its UI Automation element stay, and show and name the
    /// file as it is: a note edited outside Slate keeps its row.</summary>
    internal void TakeRowStateOf(FileTreeNodeViewModel fresh)
    {
        bool summaryChanged = !Equals(Summary, fresh.Summary);
        bool folderNoteChanged = HasFolderNote != fresh.HasFolderNote;
        if (!summaryChanged && !folderNoteChanged)
        {
            return;
        }

        string displayName = DisplayName;
        string metadataText = MetadataText;
        string automationName = AutomationName;
        Summary = fresh.Summary;
        HasFolderNote = fresh.HasFolderNote;
        if (summaryChanged)
        {
            OnPropertyChanged(nameof(Summary));
        }

        if (folderNoteChanged)
        {
            OnPropertyChanged(nameof(HasFolderNote));
        }

        if (DisplayName != displayName)
        {
            OnPropertyChanged(nameof(DisplayName));
        }

        if (MetadataText != metadataText)
        {
            OnPropertyChanged(nameof(MetadataText));
        }

        if (AutomationName != automationName)
        {
            OnPropertyChanged(nameof(AutomationName));
        }
    }

    /// <summary>#1515: a kept OPEN folder whose rows the reconcile listed
    /// again in place takes <paramref name="fresh"/>'s load state with
    /// them — loaded, so a failed or cancelled load's error row, which the
    /// fresh rows replaced, is not what it reports.</summary>
    internal void TakeChildLoadStateOf(FileTreeNodeViewModel fresh) =>
        _childLoadState = fresh._childLoadState;

    /// <summary>Plan 43 PR 20b (#1267): a rescan's reconcile keeps this
    /// COLLAPSED folder's row and gives it <paramref name="fresh"/>'s
    /// listing state — what the replaced row would have had: its next
    /// expansion lists the folder as it is now, not as it was when it was
    /// last open. Nothing is shown below a collapsed row, so nothing the
    /// reader is on goes; the rows it held join
    /// <paramref name="releasedIdentity"/>, so none of them loads again.</summary>
    internal void AdoptChildStateOf(FileTreeNodeViewModel fresh, object releasedIdentity)
    {
        foreach (FileTreeNodeViewModel child in _children)
        {
            child.AttachToTree(releasedIdentity);
        }

        _childLoadState = fresh._childLoadState;
        if (_treeIdentity is object treeIdentity)
        {
            foreach (FileTreeNodeViewModel child in fresh._children)
            {
                child.AttachToTree(treeIdentity);
            }
        }

        ReplaceChildrenCore(fresh._children);
    }

    internal void ReplaceChildren(IEnumerable<FileTreeNodeViewModel> children)
    {
        var replacement = new ObservableCollection<FileTreeNodeViewModel>();
        foreach (FileTreeNodeViewModel child in children)
        {
            if (_treeIdentity is object treeIdentity)
            {
                child.AttachToTree(treeIdentity);
            }

            replacement.Add(child);
        }

        ReplaceChildren(replacement);
    }

    internal void ReplaceChildren(ObservableCollection<FileTreeNodeViewModel> children)
    {
        // No check projection HERE (codex round 7): the refresh-
        // restore path calls this on the TREE WORKER, and the
        // authoritative check set is UI-thread-confined — projection
        // happens at each dispatcher publication boundary instead
        // (ApplyTreeRefresh and the child-expansion applies).
        _childLoadState = FileTreeChildLoadState.Loaded;
        ReplaceChildrenCore(children);
    }

    private void ReplaceChildrenCore(ObservableCollection<FileTreeNodeViewModel> children)
    {
        // #2220: a level that holds the tree's selected row (its "Loading…",
        // error or cancel row, or a listed row) hands the swap to the sidebar,
        // which lets go of the row first and seats the folder silently. Only a
        // published level can hold one: a level a worker built for a fresh node
        // holds no selected row, so the worker never reaches the sidebar.
        if (_owner is { } owner && _children.FirstOrDefault(child => child.IsSelected) is { } selected)
        {
            owner.ReplaceLevelUnderItsSelectedRow(this, selected, () => SwapChildren(children));
            return;
        }

        SwapChildren(children);
    }

    private void SwapChildren(ObservableCollection<FileTreeNodeViewModel> children)
    {
        _children = children;
        OnPropertyChanged(nameof(Children));
    }
}

internal sealed class SidebarTagViewModel : BindableBase
{
    private bool _isSelected;

    public SidebarTagViewModel(
        string segment,
        string full,
        uint fileCount,
        uint directCount,
        uint depth)
    {
        Segment = segment;
        Full = full;
        FileCount = fileCount;
        DirectCount = directCount;
        Depth = depth;
    }

    public string Segment { get; }
    public string Full { get; }
    public uint FileCount { get; }
    public uint DirectCount { get; }
    public uint Depth { get; }
    public string DisplayLabel => $"{Segment} ({FileCount:N0})";
    public string AutomationName => $"{Segment}, {FileCount:N0} {(FileCount == 1 ? "file" : "files")}";
    public ObservableCollection<SidebarTagViewModel> Children { get; } = [];

    /// <summary>The Tags tree's selection, bound two-way (W7-7 R-3, codex
    /// PR 2 round 2). The tree applies a tag on a selection CHANGE, so
    /// every filter clear releases it — or the tag just cleared, still
    /// selected, could never be applied again.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    /// <summary>The row's expansion, bound two-way (W7-7 PR 4b, codex r1
    /// F4): a refresh rebuilds the tags, and the rebuild keeps what the
    /// reader had open, so a nested applied tag's row is there for the keys
    /// to land on.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    private bool _isExpanded;
}

/// <summary>One shortcut slot. W7-7 PR 3 (#1246, R-4; codex PR 3 round 6,
/// OD-9): an OCCURRENCE — reference identity, no value equality — because
/// Assign Shortcut can put one note in two slots, and two equal records
/// were ONE item to UIA (WPF keys item peers by equality), and Remove took
/// the first of the two, not the selected one.</summary>
internal sealed class SidebarShortcutViewModel(string kind, string path)
{
    public string Kind { get; } = kind;
    public string Path { get; } = path;
    public string DisplayName => System.IO.Path.GetFileName(Path.TrimEnd('/'));
    public string KindLabel => Kind == "folder" ? "folder" : "file";
    public string AutomationName => $"{DisplayName}, {KindLabel} shortcut";

    /// <summary>What a name that fell back to the item would read — its
    /// own name, never a type name.</summary>
    public override string ToString() => AutomationName;
}

/// <summary>
/// W1 files-sidebar adapter. Core owns filtering, tag mutation, exclusive
/// creation, and structural rewrites; this class owns WPF presentation state.
/// </summary>
internal sealed partial class FilesSidebarViewModel : BindableBase
{
    private const uint PageLimit = 500;
    internal const int MaxMaterializedDirectoryItems = 5_000;
    private readonly VaultSession _session;
    private readonly Action<A11yEvent> _announce;
    private readonly Action<string> _copyText;
    private readonly Func<uint> _clipboardSequence;
    private readonly Func<string, bool> _confirmDestructive;
    private readonly SidebarSettingsStore? _settingsStore;
    private readonly FileRecentsStore? _recentsStore;
    private string? _settingsNotice;

    /// <summary>#1230's divergence memory, Windows' twin of mac's
    /// journal-overflow arm: a stored-path rewrite that no journal entry
    /// carries — a delete's, or a rename's or move's the journal could not
    /// record — did not reach <c>.slate/sidebar.json</c>. The retry cannot
    /// replay it, so its adoption of the file speaks the stale-references
    /// outcome (#1514). Cleared when a later transform lands both sections
    /// or a retry adopts the file.</summary>
    private bool _storedPathsDivergedFromFile;
    private readonly HashSet<string> _pinned = new(StringComparer.Ordinal);
    private readonly List<string> _recents = [];
    private readonly List<string> _history = [];
    private int _historyIndex = -1;
    private int _tagGeneration;
    private FileTreeNodeViewModel? _selectedNode;
    private SidebarShortcutViewModel? _selectedShortcut;
    private string _status = string.Empty;
    private string _mutationName = string.Empty;
    private string _tagInput = string.Empty;
    private SidebarSortMode _sortMode;
    private bool _groupByDate;
    private bool _isDualPaneEnabled;
    private bool _showTags;
    private string _moveDestination = string.Empty;
    private int _batchSelectionCount;

    public FilesSidebarViewModel(
        VaultSession session,
        Action<A11yEvent> announce,
        Action<string>? copyText = null,
        IEnumerable<string>? restoredExpandedPaths = null,
        string? vaultRoot = null,
        Func<string, bool>? confirmDestructive = null,
        Func<Task<IReadOnlyList<string>>>? pickImportSources = null,
        string? localAppDataRoot = null,
        SynchronizationContext? filterUiContext = null,
        SynchronizationContext? treeUiContext = null,
        Func<Action, CancellationToken, Task>? treeWorker = null,
        Func<Action, CancellationToken, Task>? filterWorker = null,
        Func<Action, CancellationToken, Task>? importWorker = null,
        Func<Action, CancellationToken, Task>? moveToWorker = null,
        Func<CancellationToken, Task>? filterDelay = null,
        SidebarWriteJournal? writeJournal = null,
        Func<Action, CancellationToken, Task>? pinPruneWorker = null,
        Func<uint>? clipboardSequence = null)
    {
        // DS-17: the Sort and group button's name says the order; every write
        // of either raises its own change.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SortMode) or nameof(GroupByDate))
            {
                OnPropertyChanged(nameof(SortButtonName));
            }
            else if (e.PropertyName is nameof(FilterText) or nameof(ScopeTag))
            {
                // Plan 47 CB-46 (#1955): a choice made since the newest gesture
                // stays newer than it (KeysGoBackToTheSeatedRow).
                _choiceIntent += _choiceIntent == _intentsTaken ? 1 : 0;
                // Plan 47 CB-39: the reader's newer gesture (FilterChanged).
                FilterChanged();
            }
        };

        _session = session;
        _announce = announce;
        _copyText = copyText ?? (_ => { });
        _clipboardSequence = clipboardSequence ?? GetClipboardSequenceNumber;
        _confirmDestructive = confirmDestructive ?? (_ => true);
        _pickImportSources = pickImportSources ?? (() => Task.FromResult<IReadOnlyList<string>>([]));
        SynchronizationContext? currentUiContext = SynchronizationContext.Current;
        _filterUiContext = filterUiContext ?? currentUiContext;
        _treeUiContext = treeUiContext
            ?? (currentUiContext is DispatcherSynchronizationContext ? currentUiContext : null);
        _runTreeWorker = treeWorker ?? ((work, token) => Task.Run(work, token));
        _runFilterWorker = filterWorker ?? ((work, token) => Task.Run(work, token));
        _filterDelay = filterDelay ?? (token => Task.Delay(FilterDebounceMilliseconds, token));
        _runImportWorker = importWorker ?? ((work, token) => Task.Run(work, token));
        _runMoveToWorker = moveToWorker ?? ((work, token) => Task.Run(work, token));
        _runPinPruneWorker = pinPruneWorker ?? ((work, token) => Task.Run(work, token));
        _vaultRoot = vaultRoot;
        JournalReplay? journalReplay = null;
        if (vaultRoot is not null)
        {
            _settingsStore = new SidebarSettingsStore(vaultRoot, root: VaultRootAnchor.Of(session));
            _recentsStore = new FileRecentsStore(
            vaultRoot,
            session.RootIdentity(),
            localAppDataRoot,
            VaultRootAnchor.Of(session));
            SidebarSettingsSnapshot settings = _settingsStore.Load();
            // #1435: a rename or move the last session journaled but never
            // carried into the file — a crash after core committed, or a
            // pins or shortcuts write that failed — replays before the
            // file's pins and shortcuts are adopted. Its writes land once
            // the commands exist (LandWriteJournalReplay below).
            _writeJournal = writeJournal ?? SidebarWriteJournal.Shared;
            _journalIdentity = SidebarJournalIdentity.Observe(vaultRoot);
            journalReplay = ReplayWriteJournal(settings, _recentsStore.Load());
            _sortMode = settings.SortMode;
            _groupByDate = settings.GroupByDate;
            _pinned.UnionWith(journalReplay.Pins);
            _pinGeneration++;
            foreach (SidebarShortcutState shortcut in journalReplay.Shortcuts)
            {
                Shortcuts.Add(new SidebarShortcutViewModel(shortcut.Kind, shortcut.Path));
            }

            _recents.AddRange(journalReplay.Recents);
            if (settings.ReadOnlyReason is not null)
            {
                _settingsNotice = settings.ReadOnlyReason;
            }
        }
        _expandedPaths = new HashSet<string>(
            restoredExpandedPaths ?? [],
            StringComparer.Ordinal);

        RefreshCommand = new ReasonedCommand(RequestRefresh, () => RefreshUnavailableReason);
        RetrySettingsCommand = new RelayCommand(SaysWaitDuringAChange(_ => RetrySettings()), _ => _settingsNotice is not null);
        // W7-7 (R-3): Clear covers the tag scope too — text and scope in
        // one change — and is available exactly while a filter or tag scope
        // is active: the Clear filter button's enabled state and Escape's
        // route both read it (codex PR 2 round 4). Plan 47 CB-40 (#1669,
        // D7): the reader's clear hands a selection no list shows any more to
        // the tree, before the clear's publication; a Reveal's own clear does
        // not.
        ClearFilterCommand = new RelayCommand(
            _ => InThePane(() => ClearFilter(handOff: true)),
            _ => IsFilterActive);
        ToggleTagsCommand = new RelayCommand(_ => InThePane(() => ShowTags = !ShowTags), _ => true);
        ToggleDualPaneCommand = new RelayCommand(_ => InThePane(() => IsDualPaneEnabled = !IsDualPaneEnabled), _ => true);
        AddTagCommand = new RelayCommand(SaysWaitDuringAChange(_ => EditTag(add: true)), _ => !IsImportRunning && !IsTrashing && BatchSelectionCount > 0 && TagInput.Length > 0);
        RemoveTagCommand = new RelayCommand(SaysWaitDuringAChange(_ => EditTag(add: false)), _ => !IsImportRunning && !IsTrashing && BatchSelectionCount > 0 && TagInput.Length > 0);
        // W5-4 F1/F2: the creates are auto-named and selection-
        // independent — the MutationName text-box flow retired for
        // these verbs.
        CreateFolderCommand = new RelayCommand(SaysWaitDuringAChange(_ => CreateFolder()), _ => !IsImportRunning && !IsTrashing);
        CreateNoteCommand = new RelayCommand(SaysWaitDuringAChange(_ => CreateNote()), _ => !IsImportRunning && !IsTrashing);
        CreateCanvasCommand = new RelayCommand(SaysWaitDuringAChange(_ => CreateCanvas()), _ => !IsImportRunning && !IsTrashing);
        // Plan 47 CB-46 (#1955; the owner's answer of 2026-12-24, "The one
        // the keys are on (WB-6's two selections stay, the actions follow the
        // keys)"): each verb of one row reads the row the keys are on
        // (ActionRow) and seats it before it runs (OnTheKeysRow). Rename is on
        // only while the actions are on a row that is not a date group's
        // header or a placeholder (a file's or a folder's); then it takes the
        // file the name box names, as the box's Enter does, or nothing while
        // a list holds no row for that file.
        // With no row taking the actions, Rename takes the file the name box
        // names while a list holds its row.
        RenameCommand = new RelayCommand(
            SaysWaitDuringAChange(_ => RenameTheNamedFileOrTheKeysRow()),
            _ => !IsImportRunning && !IsTrashing && MutationName.Length > 0
                && (ActionRow is { IsPlaceholder: false, IsGroupHeader: false }
                    ? _nameBoxPath is null || NamedFileRow() is not null
                    : TheKeysRowIsGone && NamedFileRow() is not null));
        // Red team: placeholders and group headers are selectable rows
        // with Path "" — Delete on one reached DeleteFile("") and spoke
        // a spurious failure; the guard matches every sibling verb.
        DeleteCommand = new AsyncRelayCommand(
            SaysWaitDuringAChangeAsync(_ => SeatTheKeysRow() ? (_trashCompletion = DeleteSelectedAsync()) : Task.CompletedTask),
            _ => !IsImportRunning && !IsTrashing && StructuralMutationBlocked is null
                && ActionRow is { IsPlaceholder: false, IsGroupHeader: false },
            () => StructuralMutationBlocked);
        CreateFolderNoteCommand = new RelayCommand(SaysWaitDuringAChange(OnTheKeysRow(CreateFolderNote)), _ => !IsImportRunning && !IsTrashing && ActionRow is { IsDirectory: true, HasFolderNote: false });
        DeleteFolderNoteCommand = new RelayCommand(SaysWaitDuringAChange(OnTheKeysRow(DeleteFolderNote)), _ => !IsImportRunning && !IsTrashing && ActionRow is { IsDirectory: true, HasFolderNote: true });
        // Plan 47 CB-15a: Copy link, Pin and Unpin take the sibling verbs'
        // guard too. On a date-group header Copy link spoke core's refusal of
        // the empty path, and Pin wrote the empty path into the pins. Copy
        // link is also for a Markdown file only, as on the Mac.
        CopyWikilinkCommand = new RelayCommand(
            OnTheKeysRow(CopyWikilink),
            _ => IsOneMarkdownFile(ActionRow));
        // W5-4 Phase B (F5/F7/F8). Duplicate stays executable on a
        // folder so the canonical DuplicateFilesOnly refusal can speak.
        DuplicateCommand = new RelayCommand(
            SaysWaitDuringAChange(OnTheKeysRow(DuplicateSelected)),
            _ => !IsImportRunning && !IsTrashing && ActionRow is { IsPlaceholder: false, IsGroupHeader: false });
        CopyPathCommand = new RelayCommand(
            OnTheKeysRow(CopyPathSelected),
            _ => ActionRow is { IsPlaceholder: false, IsGroupHeader: false });
        RevealCommand = new RelayCommand(
            OnTheKeysRow(RevealSelected),
            _ => ActionRow is { IsPlaceholder: false, IsGroupHeader: false });
        // W5-4 Phase C (F4): batch checks win; otherwise the tree
        // selection — the verb is live with either.
        // Checked rows still win: Move To seats nothing while any is checked.
        MoveToCommand = new RelayCommand(
            SaysWaitDuringAChange(_ =>
            {
                if (BatchSelectionCount > 0 || SeatTheKeysRow())
                {
                    OpenMoveTo();
                }
            }),
            _ => !IsImportRunning && !IsTrashing
                && (BatchSelectionCount > 0
                    || ActionRow is { IsPlaceholder: false, IsGroupHeader: false }));
        PinCommand = new RelayCommand(
            OnTheKeysRow(() => InThePane(PinSelected)),
            _ => ActionRow is { IsDirectory: false, IsPlaceholder: false, IsGroupHeader: false });
        UnpinCommand = new RelayCommand(
            OnTheKeysRow(() => InThePane(UnpinSelected)),
            _ => ActionRow is { IsDirectory: false, IsPlaceholder: false, IsGroupHeader: false });
        // Unpin all reads the folder of the row it seats. A date group's
        // header or a placeholder holds no folder of its own (help: Unpin All
        // in Folder is "on the folder"), so it is off there.
        UnpinAllCommand = new RelayCommand(
            OnTheKeysRow(() => InThePane(UnpinAllInFolder)),
            _ => _pinned.Count > 0 && !TheKeysRowIsGone
                && ActionRow is null or { IsPlaceholder: false, IsGroupHeader: false });
        AddShortcutCommand = new RelayCommand(OnTheKeysRow(() => InThePane(AddShortcut)), _ => ActionRow is { IsPlaceholder: false, IsGroupHeader: false });
        RemoveShortcutCommand = new RelayCommand(_ => InThePane(RemoveShortcut), _ => SelectedShortcut is not null);
        UseVaultDefaultSortCommand = new RelayCommand(_ => InThePane(UseVaultDefaultSort), _ => SortMode != SidebarSortMode.NameAscending || GroupByDate);
        OpenCurrentCommand = new RelayCommand(OnTheKeysRow(() => OpenSelected(WorkspaceOpenTarget.CurrentTab)), _ => CanOpenSelected());
        OpenNewTabCommand = new RelayCommand(OnTheKeysRow(() => OpenSelected(WorkspaceOpenTarget.NewTab)), _ => CanOpenSelected());
        OpenSplitCommand = new RelayCommand(OnTheKeysRow(() => OpenSelected(WorkspaceOpenTarget.SplitRight)), _ => CanOpenSelected());
        BatchMoveCommand = new RelayCommand(SaysWaitDuringAChange(_ => BatchMove()), _ => !IsImportRunning && !IsTrashing && BatchSelectionCount > 0 && MoveDestination.Length > 0);
        BatchTrashCommand = new AsyncRelayCommand(
            SaysWaitDuringAChangeAsync(_ => _trashCompletion = BatchTrashAsync()),
            _ => !IsImportRunning && !IsTrashing && StructuralMutationBlocked is null && BatchSelectionCount > 0,
            () => StructuralMutationBlocked);
        // Plan 47 CB-17b (#1866, D3): Import… admits while it executes, so it is on while
        // its box is up and the box's close hands the keys back to it; the running import
        // turns it off, and a press while one is admitted starts nothing (StartImport).
        ImportCommand = new AsyncRelayCommand(
            SaysWaitDuringAChangeAsync(_ => StartImport()),
            () => !IsImportRunning && !IsTrashing && StructuralMutationBlocked is null,
            () => StructuralMutationBlocked,
            admitWhileExecuting: true);
        // Plan 47 CB-16 (#1830; the owner's answer of 2026-11-24, "Off, keys go back"): the
        // press asks the import to stop and says so at once, and Cancel import goes off with
        // it, as the trash's Cancel does; the keys move first (CommandKeysFirst).
        CancelImportCommand = new RelayCommand(
            _ => RequestImportCancellation(),
            _ => IsImportRunning && !IsImportCancelling);
        CancelTrashCommand = new RelayCommand(_ => CancelTrash(), _ => CanCancelTrash);
        ClearRecentsCommand = new RelayCommand(_ => InThePane(ClearRecents), _ => _recents.Count > 0);
        CollapseAllCommand = new RelayCommand(_ => InThePane(CollapseAll), _ => true);
        // Plan 47 CB-17b (#1866; the owner's answer to Call 4, "Stay, and speak on a
        // press"): Expand loaded folders stays on while it runs, the keys on it. A press
        // while it runs starts no second run and only says so, in core's words; the palette
        // row and the menu row run this command, so they say the same.
        ExpandLoadedCommand = new AsyncRelayCommand(
            _ =>
            {
                if (IsExpandingLoaded)
                {
                    _announce(new A11yEvent.WorkStillRunning(RunningWork.ExpandLoadedFolders));
                    return Task.CompletedTask;
                }

                FilesPaneNeeded?.Invoke();
                return _expandLoadedCompletion = ExpandLoadedAsync();
            },
            () => true,
            admitWhileExecuting: true);
        HistoryBackCommand = new RelayCommand(_ => History(-1), _ => _historyIndex > 0);
        HistoryForwardCommand = new RelayCommand(_ => History(1), _ => _historyIndex >= 0 && _historyIndex < _history.Count - 1);
        if (journalReplay is not null)
        {
            LandWriteJournalReplay(journalReplay);
        }

        Refresh(reportCount: true);
        AnnounceWriteJournalOutcome();
    }

    /// <summary>An open for the workspace. W7-7 (R-2): <c>FocusEditor</c>
    /// is false for a selection-driven open — tree arrows, a filter
    /// result, a dual-pane row — which shows the note while keyboard focus
    /// stays on the row; every explicit open (Enter, Ctrl+Enter, the Open
    /// buttons and palette rows, shortcuts, history, creates) moves focus
    /// into the note.</summary>
    public event EventHandler<(string Path, WorkspaceOpenTarget Target, bool FocusEditor)>? OpenTargetRequested;

    public ObservableCollection<FileTreeNodeViewModel> DualPaneFiles { get; } = [];
    public ObservableCollection<SidebarTagViewModel> Tags { get; } = [];
    public ObservableCollection<SidebarShortcutViewModel> Shortcuts { get; } = [];
    public IReadOnlyList<SidebarSortMode> SortModes { get; } = Enum.GetValues<SidebarSortMode>();

    /// <summary>DS-17 (DSD12): the Sort and group button's name, from core, with the
    /// value the combo box said on focus: "Sort and group, Name (A to Z)".</summary>
    public string SortButtonName => SlateUniffiMethods.SidebarSortButtonName(ToCore(SortMode), GroupByDate);

    /// <summary>The order as core knows it.</summary>
    internal static SidebarSortOrder ToCore(SidebarSortMode mode) => mode switch
    {
        SidebarSortMode.NameDescending => SidebarSortOrder.NameDescending,
        SidebarSortMode.ModifiedNewest => SidebarSortOrder.ModifiedNewest,
        SidebarSortMode.ModifiedOldest => SidebarSortOrder.ModifiedOldest,
        SidebarSortMode.CreatedNewest => SidebarSortOrder.CreatedNewest,
        SidebarSortMode.CreatedOldest => SidebarSortOrder.CreatedOldest,
        _ => SidebarSortOrder.NameAscending,
    };

    public SidebarSortMode SortMode
    {
        get => _sortMode;
        set
        {
            if (SetField(ref _sortMode, value))
            {
                if (GroupByDate && value is SidebarSortMode.NameAscending or SidebarSortMode.NameDescending)
                {
                    _sortMode = SidebarSortMode.ModifiedNewest;
                    OnPropertyChanged();
                }

                bool saved = PersistOrganization();
                Refresh();
                if (saved)
                {
                    AnnounceSort();
                }
                RaiseCommandStates();
            }
        }
    }

    public bool GroupByDate
    {
        get => _groupByDate;
        set
        {
            if (SetField(ref _groupByDate, value))
            {
                if (value && SortMode is SidebarSortMode.NameAscending or SidebarSortMode.NameDescending)
                {
                    _sortMode = SidebarSortMode.ModifiedNewest;
                    OnPropertyChanged(nameof(SortMode));
                }

                bool saved = PersistOrganization();
                Refresh();
                if (saved)
                {
                    AnnounceSort();
                }
                RaiseCommandStates();
            }
        }
    }

    public FileTreeNodeViewModel? SelectedNode
    {
        get => _selectedNode;
        set
        {
            FileTreeNodeViewModel? previous = _selectedNode;
            if (!SetField(ref _selectedNode, value))
            {
                return;
            }

            // Plan 47 CB-39: a new selection ends a silent seat's claim on its row.
            _silentSeat = null;
            // Plan 47 CB-46 (#1955, 7287169201.2): and a hand-off's claim on its
            // seat, so a later run never takes the reader's own pick back.
            _handedOffSeat = null;

            // Plan 47 CB-39: the reader's own selection (an arrow, a click, a
            // row taking the keys, a list's row) is the newest intent: a
            // waiting Reveal and a mutation's pending row give way. The
            // sidebar's own seats and a delete's letting go are not it.
            if (value is not null && !_seatingOwnSelection)
            {
                InstallIntent(IntentKind.NoRow, null, TakeIntent());
                // Plan 47 CB-46 (#1955): the reader's pick of a row chooses it;
                // its own effects below name the box. Only with a window, which
                // tells where the keys are: without one the actions take the
                // selection, as before. A selection the app hands on is no
                // pick (IsAPick), so it leaves the choice where it is.
                if (KeysRowProbe is not null && IsAPick(value))
                {
                    WriteChosen(value, ListOf(value));
                }
            }

            // Plan 47 CB-46 (#1955): a selection ends a close's mark.
            _closing = null;

            // WB-6 (S1): a tree row taking the selection clears every other
            // selected tree node; a list's row (the filter results, the dual
            // pane) taking it leaves the tree's own row alone.
            if (value is not null && !IsListRow(value))
            {
                ClearOtherTreeSelections(value);
            }

            if (value is null || value.IsPlaceholder || value.IsGroupHeader)
            {
                // Plan 47 CB-15a: the selection's verbs re-query here too, or
                // the File actions buttons keep the last row's state on a
                // date-group header, a placeholder or nothing.
                RaiseCommandStates();
                return;
            }

            SaySelectionAndOpen(value);
        }
    }

    /// <summary>A selection's own effects: the name field, the line said, a
    /// folder's dual pane, and the open that keeps the keys on the row. The
    /// setter runs them for each new selection; a seat that lands on a row a
    /// silent seat selected runs them once (Plan 47 CB-39, Codex round
    /// 11).</summary>
    private void SaySelectionAndOpen(FileTreeNodeViewModel value)
    {
        NameTheBox(value);
        // W7-7 (R-2, OD-2): selection keeps opening the note (mac
        // parity: selectedFilePath drives the editor) but never takes
        // focus off the row — every arrow onto a file used to land the
        // reader in the editor. Enter and Ctrl+Enter (OpenNode) are the
        // opens that move focus.
        if (value.IsDirectory)
        {
            _announce(new A11yEvent.TreeFolderSelected(SpokenSelection(value)));
            LoadDualPane(value.Path);
            if (value.HasFolderNote)
            {
                RequestOpen(FolderNotePath(value), focusEditor: false);
            }
        }
        else
        {
            _announce(new A11yEvent.RowSelected(SpokenSelection(value)));
            RequestOpen(value.Path, focusEditor: false);
        }

        RaiseCommandStates();
    }

    /// <summary>A row of a list's own listing — the filter results or the
    /// dual pane — rather than of the tree.</summary>
    private bool IsListRow(FileTreeNodeViewModel row) =>
        FilterResults.Contains(row) || DualPaneFiles.Contains(row);

    /// <summary>Plan 47 CB-40 (#1669, D7): when the reader hides a list (the
    /// filter cleared, the dual pane turned off) and the selection is a row no
    /// list shows any more, the tree takes it, silently, on both halves: its
    /// row of the same path when it shows one (the owner's C, 2026-11-29: "The
    /// row you picked"), else its own selected row when it shows that, so the
    /// tree and the File actions agree. When a filter run publishes without
    /// the selected result (<paramref name="pickedRowOnly"/>; the lead's
    /// ruling on the delta red team's Minor 1), the tree is hidden under the
    /// filter, so only the picked note's own shown row takes it, and the File
    /// actions keep acting on the note the reader picked and heard. Else
    /// nothing is selected, on either half: a hand-off never makes a hidden
    /// selection, and a hidden row left selected would come back selected,
    /// open and say itself when its group opened (the delta red team's Minor
    /// 3). No note opens and nothing is said. No keys move while the tree
    /// does not hold them, which is so on every route that runs this: the
    /// field, the Clear filter button, the palette and the files toolbar's
    /// menu hold the keys, and the tree is hidden while the filter is on;
    /// with the keys in the tree, WPF would take them to the row the hand-off
    /// selects. It never runs in a tree publication (which keeps a list's
    /// selection, D2): the filter run that drops a result is posted after the
    /// publication that started it. Only a sidebar built with no
    /// synchronization context, as some view-model tests build it, applies
    /// an automatic run inline inside that publication. It never runs in a
    /// Reveal's own filter clear either, whose seat selects, opens and says
    /// the row itself (CB-39's S1e).</summary>
    /// <param name="pickedRowOnly">A filter run's route: take only the picked
    /// note's own shown row, never the tree's own row.</param>
    private void HandAnUnshownSelectionToTheTree(bool pickedRowOnly)
    {
        if (SelectedNode is not { } selected
            || (IsDualPaneEnabled && DualPaneFiles.Contains(selected))
            || (IsFilterActive && FilterResults.Contains(selected))
            || InTree(selected))
        {
            // Plan 47 CB-46 (#1955): a selection a shown list holds already
            // takes the choice of its file from the list just hidden.
            if (TheChoiceGoesWithTheSelection())
            {
                RaiseCommandStates();
            }

            return;
        }

        if ((ShownTreeRowAt(selected.Path) ?? (pickedRowOnly ? null : FirstShownTreeRow(row => row.IsSelected))) is { } seat)
        {
            SelectSilently(seat);
            return;
        }

        foreach (FileTreeNodeViewModel row in Flatten(RootNodes).Where(row => row.IsSelected).ToList())
        {
            row.IsSelected = false;
        }

        if (SetField(ref _selectedNode, null, nameof(SelectedNode)))
        {
            RaiseCommandStates();
        }
    }

    /// <summary>The tree's row at <paramref name="path"/> when the tree shows
    /// it.</summary>
    private FileTreeNodeViewModel? ShownTreeRowAt(string path) =>
        FirstShownTreeRow(row => row is { IsPlaceholder: false, IsGroupHeader: false }
            && string.Equals(row.Path, path, StringComparison.Ordinal));

    /// <summary>The first tree row matching <paramref name="match"/> that the
    /// tree shows: every folder and group above it open. A row under a
    /// collapsed one does not count.</summary>
    private FileTreeNodeViewModel? FirstShownTreeRow(Func<FileTreeNodeViewModel, bool> match)
    {
        return Find(RootNodes);

        FileTreeNodeViewModel? Find(IEnumerable<FileTreeNodeViewModel> level)
        {
            foreach (FileTreeNodeViewModel row in level)
            {
                if (match(row))
                {
                    return row;
                }

                if (row.IsExpanded && Find(row.Children) is { } found)
                {
                    return found;
                }
            }

            return null;
        }
    }

    /// <summary>Plan 47 CB-40 (#1669, D4 (a)): the window's answer to which
    /// Files row holds the keys, keyboard focus only: a Files tree row, or a
    /// filter result. Null without a window, which leaves a publication's
    /// landings as they were.</summary>
    internal Func<FileTreeNodeViewModel?>? KeysRowProbe { get; set; }

    /// <summary>Plan 47 CB-40 (#1669, D9; Codex round 1): the window's answer
    /// to which result the results list marks selected. The list keeps its
    /// mark while the dual pane's row holds the sidebar's selection, so a
    /// re-run anchors it beside the selection. Null without a window.</summary>
    internal Func<FileTreeNodeViewModel?>? ResultsMarkProbe { get; set; }

    /// <summary>Plan 47 CB-40 (#1669; the delta judge's Minor 1): the
    /// window's mark of a result in the results list, for a note a run lists
    /// again after a failed run took it out: its new row is the selection,
    /// and the list shows it selected. Null without a window.</summary>
    internal Action<FileTreeNodeViewModel>? ResultsMarkSetter { get; set; }

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the window's answer to which row
    /// the dual pane marks selected. The pane keeps its mark while another
    /// list's row or a tree row holds the selection, so a publication's relist
    /// anchors it beside the selection. Null without a window.</summary>
    internal Func<FileTreeNodeViewModel?>? PaneMarkProbe { get; set; }

    // Plan 47 CB-46 (#1955): the row the reader chose last (ChooseRow, the
    // setter's pick, KeysGoBackToTheSeatedRow), by its list and its key
    // (RowKey), never the row object; the row the keys were last on since
    // that choice (KeysTookRow), which KeysLeftTheRows ends, with the chosen
    // row in the editor or when it is the selection. The row the keys took last, which no
    // choice clears, so a row the keys stay on after Slate renamed, moved or
    // deleted its file is not the row they took (RowTheKeysAreOn). The
    // intent the last choice came under, so a seat whose gesture came before
    // that choice chooses nothing (KeysGoBackToTheSeatedRow). The dual
    // pane's and the filter results' rows that Slate's own change left at an
    // old path, gone until their list is listed again (KeysRowFollows). And
    // the file the name box names, for its Enter and its Escape.
    private KeysRowList _keysRowList;
    private string? _keysRowKey;
    private bool _keysRowRecorded;
    private bool _keysRowNamesAnEntry;
    private KeysRowList _lastOnList;
    private string? _lastOnKey;
    private bool _lastOnNamesAnEntry;
    private KeysRowList _keysOnList;
    private string? _keysOnKey;
    private bool _keysOnNamesAnEntry;
    private long _choiceIntent;
    private readonly HashSet<FileTreeNodeViewModel> _goneRows = new(ReferenceEqualityComparer.Instance);
    private string? _landedAfterARemoval;
    private KeysRowList _landedList;
    private FileTreeNodeViewModel? _closing;
    private string? _nameBoxPath;
    private string? _nameBoxName;

    /// <summary>Plan 47 CB-46 (#1955): the list a Files row that took the keys
    /// belongs to, as the window that saw the focus move knows it. A row
    /// counts only while its list is shown: the tree while no filter is on,
    /// with every folder and group above the row open; the filter results
    /// while a filter is on; the dual pane while it is turned on.</summary>
    internal enum KeysRowList
    {
        Tree,
        FilterResults,
        DualPane,
    }

    /// <summary>Plan 47 CB-46 (#1955; the owner's answer of 2026-12-24, "The
    /// one the keys are on (WB-6's two selections stay, the actions follow the
    /// keys)"): the row the File actions take.
    /// With the keys on a shown Files row, that row, read at the press
    /// (<see cref="RowTheKeysAreOn"/>). Otherwise the row the reader chose last,
    /// while its list shows it; then the row the keys were last on since that
    /// choice, while shown (<see cref="ChosenRow"/>); else none. Read afresh at
    /// every query, from memory only. The selection stays the reader's pick:
    /// an action seats its row first, silently
    /// (<see cref="SeatTheKeysRow"/>). With the keys on a row Slate's own change
    /// left at an old path, none (<see cref="KeysRowFollows"/>).</summary>
    internal FileTreeNodeViewModel? ActionRow =>
        KeysRowProbe?.Invoke() is { } on && _goneRows.Contains(on) ? null : RowTheKeysAreOn() ?? ChosenRow();

    /// <summary>Plan 47 CB-46 (#1955): whether a row was chosen, or the keys
    /// were on a row, and no row takes the actions now: the chosen row, or
    /// before any choice the selection, is gone from its list (a publication
    /// took it away, a filter hid the tree, a folder above it closed, its list
    /// was hidden, Slate deleted its file), and no row the keys were on since
    /// is shown. The File actions refuse until the keys land on a row again. A
    /// gone header counts too, so Unpin All in Folder never falls back to the
    /// selection's folder.</summary>
    internal bool TheKeysRowIsGone => (_keysRowRecorded || _lastOnKey is not null) && ActionRow is null;

    /// <summary>Plan 47 CB-46 (#1955): whether the name box names a file a list
    /// still holds a row for, so its Escape is the box's (#1272). A file deleted,
    /// by Slate or outside it, ends it once the publication takes its row.</summary>
    internal bool NameBoxNamesAFile => NamedFileRow() is not null;

    /// <summary>Plan 47 CB-46 (#1955): the window's record that a row of
    /// <paramref name="list"/> took the keys. An arrival chooses nothing: it
    /// is the row the keys are on, and the row they were last on, which takes
    /// the actions from elsewhere only while no chosen row is shown. The name
    /// box names the row the actions take from elsewhere when that row
    /// changes, never the row the keys are on; the same file's rebuilt row
    /// keeps what the box holds, as a selection's re-seat does
    /// (<see cref="SelectSilently"/>). Nothing is said, opened or
    /// selected.</summary>
    internal void KeysTookRow(FileTreeNodeViewModel row, KeysRowList list, bool readersOwn)
    {
        _closing = null;
        FileTreeNodeViewModel? before = ChosenRow();
        _lastOnList = list;
        _lastOnKey = KeyOf(row, list);
        // Plan 47 CB-46 (#1955): an arrival on the row the Delete key is held
        // back on keeps it held; any other arrival ends that.
        // The reader's own landing (readersOwn) ends it on that row too.
        _landedAfterARemoval = !readersOwn && list == _landedList && _lastOnKey == _landedAfterARemoval ? _lastOnKey : null;
        _lastOnNamesAnEntry = row is { IsPlaceholder: false, IsGroupHeader: false };
        _keysOnList = list;
        _keysOnKey = _lastOnKey;
        _keysOnNamesAnEntry = _lastOnNamesAnEntry;
        if (ChosenRow() is { IsPlaceholder: false, IsGroupHeader: false } after && !ReferenceEquals(before, after))
        {
            NameTheBoxFor(after);
        }

        // The row the keys are on takes the actions, so every arrival asks.
        RaiseCommandStates();
    }

    /// <summary>Plan 47 CB-46 (#1955): the reader chose
    /// <paramref name="row"/>, by a press on it, one of the six keys pressed
    /// on it, the palette opened on it, or an action run while the keys are on
    /// it. It is the row the File actions take from elsewhere until the next
    /// choice, and the name box names it. Nothing is said, opened or
    /// selected.</summary>
    internal void ChooseRow(FileTreeNodeViewModel row)
    {
        FileTreeNodeViewModel? before = ActionRow;
        WriteChosen(row, ListOf(row));
        if (_keysRowNamesAnEntry)
        {
            NameTheBoxFor(row);
        }

        if (!ReferenceEquals(before, ActionRow))
        {
            RaiseCommandStates();
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): chooses the shown Files row the keys
    /// are on, if any (<see cref="ChooseRow"/>): Enter, Space, F2, Delete, the
    /// Menu key and Shift+F10, the palette's opening, and each File action's
    /// first step.</summary>
    internal void ChooseTheRowTheKeysAreOn()
    {
        if (RowTheKeysAreOn() is { } row)
        {
            ChooseRow(row);
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): the keys left a Files row. Only the File
    /// actions' states are asked again: they took the row the keys were on,
    /// and now take the chosen row.</summary>
    internal void KeysLeftAFilesRow() => RaiseCommandStates();

    /// <summary>Plan 47 CB-46 (#1955): the Delete key does nothing, says
    /// nothing and chooses nothing on a row a landing of Slate's own put the
    /// keys on, in the tree, the filter results or the dual pane, when that
    /// row is neither the selection nor the row they were on
    /// (<see cref="SlateLandedTheKeysOn"/>): R-9's landing, a palette's or a
    /// sheet's return, the Files pane's guard, the tree's restore, Escape in
    /// the name box. Slate put the keys there; the reader did not. That holds
    /// until a choice or the reader's own landing on a row, that one included
    /// (<see cref="KeysTookRow"/>). After Slate's own trash it holds on the
    /// trashed row too, while the tree still shows it
    /// (<see cref="SlateDeletedTheKeysFile"/>). Main does the same: neither row
    /// is its selection, and in the results and the dual pane its Delete key
    /// trashes nothing. So a Delete held down, or pressed again at once,
    /// trashes one file, and a row the reader moved to before the update took
    /// it.</summary>
    internal bool TheDeleteKeyIsHeldBack => SlateDeletedTheKeysFile
        || (_landedAfterARemoval is { } landed
            && KeysRowProbe?.Invoke() is { } row
            && ListOf(row) == _landedList
            && KeyOf(row, _landedList) == landed);

    /// <summary>Whether Slate's own delete took the file of the row the keys
    /// took last (<see cref="KeysRowFollows"/>).</summary>
    internal bool SlateDeletedTheKeysFile => _keysOnNamesAnEntry && _keysOnKey is null;

    /// <summary>The key of the row the keys took last, carried by Slate's own
    /// rename or move and taken by its delete (<see cref="KeysRowFollows"/>).</summary>
    internal string? KeysTookKey => _keysOnKey;

    /// <summary>Plan 47 CB-46 (#1955): a landing of Slate's own put the keys
    /// on <paramref name="row"/>, a row of the tree, the filter results or the
    /// dual pane, from the row they took last, at
    /// <paramref name="keysWereOn"/>. Recorded with its list when the row is
    /// neither the selection, which main's Delete key takes, nor the row the
    /// keys were on. The same file's row, moved or rebuilt by an update, is
    /// the row the keys were on: the record stays as it was, held when that
    /// row was the landed row.</summary>
    internal void SlateLandedTheKeysOn(FileTreeNodeViewModel row, string? keysWereOn)
    {
        KeysRowList list = ListOf(row);
        string key = KeyOf(row, list);
        if (!ReferenceEquals(row, SelectedNode) && key != keysWereOn)
        {
            _landedList = list;
            _landedAfterARemoval = key;
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): the reader's own landing ended on a
    /// Files row, which ends the hold on the row Slate landed the keys on
    /// (<see cref="TheDeleteKeyIsHeldBack"/>). A row that takes the keys ends
    /// it in <see cref="KeysTookRow"/>; this is for the row they were already
    /// on. A row whose file Slate's own delete took stays held.</summary>
    internal void TheReaderLandedOnAFilesRow() => _landedAfterARemoval = null;

    /// <summary>Plan 47 CB-46 (#1955): the window's tree, when it has one:
    /// whether it shows <paramref name="row"/> closed. Read only while the
    /// view model still has the row open, which happens while WPF closes it and
    /// before the close reaches the row (<see cref="ClosingNow"/>).</summary>
    internal Func<FileTreeNodeViewModel, bool>? TreeShowsRowClosed { get; set; }

    /// <summary>Plan 47 CB-46 (#1955): <paramref name="row"/> is closing
    /// (<see cref="FileTreeNodeViewModel.IsExpanded"/>). WPF's tree moves its
    /// own selected row, when it is inside a closing row, to the row, so while
    /// it is inside, the selection the tree makes of the row next is the
    /// close's (<see cref="ClosingNow"/>). That is the tree's row, not the
    /// sidebar's selection, which a list's row may hold. Once the tree has
    /// moved it, as it does when it closes the row before its binding writes
    /// the close here, its selected row is the row itself and nothing is
    /// marked.</summary>
    internal void RowClosing(FileTreeNodeViewModel row) =>
        _closing = Flatten(row.Children).Any(inside => inside.IsSelected) ? row : _closing;

    /// <summary>Plan 47 CB-46 (#1955): the window saw <paramref name="row"/>'s
    /// close end (WPF's Collapsed event), so it marks no later
    /// selection.</summary>
    internal void RowClosed(FileTreeNodeViewModel row) =>
        _closing = ReferenceEquals(_closing, row) ? null : _closing;

    /// <summary>The row <see cref="ActionRow"/> takes with the keys on no
    /// shown Files row: the row the reader chose last while its list shows
    /// it, else the row the keys were last on since, while shown. Before any
    /// choice the selection stands for the chosen row: shown, it is the row;
    /// hidden or null, the row the keys were last on, while shown, else none.
    /// With no row the keys were last on, it is the selection, hidden or not,
    /// as before.</summary>
    private FileTreeNodeViewModel? ChosenRow()
    {
        if (_keysRowRecorded)
        {
            return KeysRowShown() ?? LastOnRowShown();
        }

        if (_lastOnKey is null)
        {
            return SelectedNode;
        }

        return SelectedNode is { } selected && IsShown(selected) && !_goneRows.Contains(selected) ? selected : LastOnRowShown();
    }

    private FileTreeNodeViewModel? LastOnRowShown() =>
        _lastOnKey is { } key ? RowShown(_lastOnList, key) : null;

    /// <summary>The Files row the keys are on (<see cref="KeysRowProbe"/>)
    /// while a shown list holds it and it is the row they took, by its list
    /// and its key; else null. A row the keys stay on after Slate renamed,
    /// moved or deleted its file keeps its old path while its list is not
    /// listed again (the dual pane), and the key they took went with the
    /// file (<see cref="KeysRowFollows"/>), so the old row takes no
    /// action.</summary>
    private FileTreeNodeViewModel? RowTheKeysAreOn() =>
        KeysRowProbe?.Invoke() is { } row
        && IsShown(row)
        && _keysOnKey is { } key
        && ListOf(row) == _keysOnList
        && KeyOf(row, _keysOnList) == key
            ? row
            : null;

    /// <summary>Whether the selection of <paramref name="value"/> is the
    /// reader's pick: a row a shown list holds, and not the folder WPF's tree
    /// selects because it is closing with the tree's own selected row inside
    /// it (<see cref="ClosingNow"/>). A date group's header has no owner to
    /// mark its close, so the tree's selection of it is chosen, as main
    /// selects it, and every action that needs a file is off on a header. A
    /// folder or group already closed that an arrow or UI Automation's Select
    /// reaches is a pick. The reader picks only
    /// rows they can reach; any other selection is the app's, and it never
    /// moves the choice to another row.</summary>
    private bool IsAPick(FileTreeNodeViewModel value) =>
        IsShown(value) && !ClosingNow(value);

    /// <summary>Whether <paramref name="row"/> is closing now, so a selection
    /// of it is WPF's move of the selection out of it. Either order of WPF's
    /// close is read: the view model closed it first (a close it starts, or
    /// the tree's binding writing it ahead of WPF's own handling), and its mark
    /// (<see cref="RowClosing"/>) stands until the next selection, a seat, the
    /// keys' next arrival or WPF's Collapsed event; or the tree shows it closed
    /// while the view model has it open, which lasts only until the tree's
    /// binding writes the close.</summary>
    private bool ClosingNow(FileTreeNodeViewModel row) =>
        ReferenceEquals(row, _closing)
        || (row.IsExpanded && TreeShowsRowClosed?.Invoke(row) == true);

    /// <summary>Plan 47 CB-46 (#1955): the app handed the selection to a row
    /// of the chosen file in another list (a filter cleared, the dual pane
    /// turned off, a publication's seat), so the choice goes with it, while
    /// the chosen list shows no row of the file. A choice never moves to
    /// another file. True when it moved.</summary>
    private bool TheChoiceGoesWithTheSelection()
    {
        if (!_keysRowRecorded
            || !_keysRowNamesAnEntry
            || KeysRowShown() is not null
            || SelectedNode is not { IsPlaceholder: false, IsGroupHeader: false } selected
            || !string.Equals(selected.Path, _keysRowKey, StringComparison.Ordinal)
            || !IsShown(selected))
        {
            return false;
        }

        _keysRowList = ListOf(selected);
        return true;
    }

    /// <summary>Whether a shown list holds <paramref name="row"/>: the filter
    /// results while a filter is on, the dual pane while it is on, the tree
    /// while no filter is on, with every folder and group above the row
    /// open. A row Slate's own change left at an old path counts here, so it
    /// can be chosen; it never resolves (<see cref="RowShown"/>).</summary>
    private bool IsShown(FileTreeNodeViewModel row) =>
        (IsFilterActive && FilterResults.Contains(row))
        || (IsDualPaneEnabled && DualPaneFiles.Contains(row))
        || (!IsFilterActive && FirstShownTreeRow(shown => ReferenceEquals(shown, row)) is not null);

    /// <summary>The list that holds <paramref name="row"/>.</summary>
    private KeysRowList ListOf(FileTreeNodeViewModel row) =>
        FilterResults.Contains(row) ? KeysRowList.FilterResults
        : DualPaneFiles.Contains(row) ? KeysRowList.DualPane
        : KeysRowList.Tree;

    private string KeyOf(FileTreeNodeViewModel row, KeysRowList list) =>
        list == KeysRowList.Tree ? TreeKeyOf(row) : RowKey(row, string.Empty);

    /// <summary>The chosen record of <paramref name="row"/> in
    /// <paramref name="list"/>. A choice ends the row the keys were last on,
    /// so only rows the keys reach after it stand in for it, and it beats
    /// every seat a gesture before it left to come: that seat then chooses
    /// nothing, so a late seat never takes the choice back
    /// (<see cref="KeysGoBackToTheSeatedRow"/>).</summary>
    private void WriteChosen(FileTreeNodeViewModel row, KeysRowList list)
    {
        _keysRowList = list;
        _keysRowKey = KeyOf(row, list);
        _keysRowNamesAnEntry = row is { IsPlaceholder: false, IsGroupHeader: false };
        _keysRowRecorded = true;
        _lastOnKey = null;
        _choiceIntent = _intentsTaken;
        _landedAfterARemoval = null;
    }

    /// <summary>Plan 47 CB-46 (#1955): the window's record that the keys
    /// entered the editor (<paramref name="intoTheEditor"/>), the right pane or
    /// the status bar. The row the keys were last on ends. The chosen row ends
    /// in the editor, since someone who goes on to edit a note has left the
    /// file they chose in passing, and elsewhere when it is the selection's
    /// file; so the selection, shown or hidden, takes the actions as on main,
    /// and in the right pane and the status bar a row chosen without being
    /// selected stays chosen. The name box names the row the actions then take
    /// if it still holds the name of the file it named. Nothing is said,
    /// opened or selected.</summary>
    internal void KeysLeftTheRows(bool intoTheEditor)
    {
        bool choiceEnds = _keysRowRecorded
            && (intoTheEditor || (SelectedNode is { } selected && KeyOf(selected, _keysRowList) == _keysRowKey));
        if (!choiceEnds && _lastOnKey is null)
        {
            return;
        }

        FileTreeNodeViewModel? before = ActionRow;
        _keysRowRecorded &= !choiceEnds;
        _lastOnKey = null;
        // The box shows a name without leading spaces, as its setter leaves
        // it, so the file's name is compared that way (the carry's twin).
        if (ActionRow is { IsPlaceholder: false, IsGroupHeader: false } taken
            && !string.Equals(taken.Path, _nameBoxPath, StringComparison.Ordinal)
            && string.Equals(MutationName, _nameBoxName?.TrimStart(), StringComparison.Ordinal))
        {
            NameTheBoxFor(taken);
        }

        if (!ReferenceEquals(before, ActionRow))
        {
            RaiseCommandStates();
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): the one exception to the choosers. A
    /// row a publication seats as the selection after a gesture (a moved or
    /// renamed row, an undo's or a redo's row, a create's new row, a
    /// Duplicate's copy) is the row the keys go back to in the tree, so it is
    /// chosen, wherever the keys are, while no filter is on and the chosen
    /// row, read at the seat, is a tree row, or nothing was chosen and the
    /// keys were on a row since: nothing chosen counts as a choice in the
    /// tree. With nothing chosen and no row the keys were on, the seated
    /// selection stands for the chosen row already, hidden or not, as before.
    /// A choice after the gesture (a
    /// press, one of the six keys, the palette's opening, an action or a pick,
    /// in any list, <see cref="WriteChosen"/>) beats the seat, and so does a
    /// filter change after that choice: the seat then chooses nothing, so a
    /// late seat never takes a newer choice back. A gesture takes its intent
    /// after any choice it makes itself, so only a later choice shares its
    /// number. Chosen shown or not: a seated row the tree hides (a date group
    /// the reader closed) resolves to nothing, and the actions refuse until
    /// the keys land on a row or the group opens. A choice in the dual pane
    /// or the results stays the row it was.</summary>
    private void KeysGoBackToTheSeatedRow(FileTreeNodeViewModel seated)
    {
        if (IsFilterActive
            || KeysRowProbe is null
            || (_keysRowRecorded ? _keysRowList != KeysRowList.Tree : _lastOnKey is null)
            || _choiceIntent == _intentsTaken)
        {
            return;
        }

        FileTreeNodeViewModel? before = ActionRow;
        WriteChosen(seated, KeysRowList.Tree);
        if (_keysRowNamesAnEntry)
        {
            NameTheBoxFor(seated);
        }

        if (!ReferenceEquals(before, ActionRow))
        {
            RaiseCommandStates();
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): Slate's own rename or move carries the
    /// recorded row's key and the file the name box names (and the box's text
    /// while it shows that file's own name), and a delete takes
    /// the key away, as it does every other stored path
    /// (<see cref="TransformStoredPaths"/>). A carried key resolves once its
    /// list shows a row there; a deleted one never does. A delete leaves the
    /// box naming its file, as a delete outside Slate does: once no list holds
    /// the file's row, the box names no file a list holds, so Rename renames
    /// nothing and never gives the box's text to another row. Only a delete
    /// asks the File actions' states now: a carry waits for
    /// the publication that lists the row at its new path and asks then, so a
    /// Rename pressed by its button keeps the keys on it.</summary>
    private void KeysRowFollows(Func<string, string?> transform)
    {
        bool deleted = false;
        // A dual pane row or filter result the change leaves at its old path
        // can be chosen but never resolves, and with the keys on it the
        // actions are off, until its list is listed again; rows no longer
        // listed leave the record.
        _goneRows.IntersectWith(DualPaneFiles.Concat(FilterResults));
        _goneRows.UnionWith(DualPaneFiles.Concat(FilterResults).Where(row => transform(row.Path) != row.Path));
        if (_keysRowRecorded && _keysRowNamesAnEntry && _keysRowKey is { } key)
        {
            _keysRowKey = transform(key);
            deleted = _keysRowKey is null;
        }

        if (_lastOnNamesAnEntry && _lastOnKey is { } lastOn)
        {
            _lastOnKey = transform(lastOn);
            deleted |= _lastOnKey is null;
        }

        // The row the keys took goes with its file, so a row left at the old
        // path is not the row they are on (RowTheKeysAreOn).
        if (_keysOnNamesAnEntry && _keysOnKey is { } keysOn)
        {
            _keysOnKey = transform(keysOn);
            deleted |= _keysOnKey is null;
        }

        if (_nameBoxPath is { } named
            && transform(named) is { } carried
            && !string.Equals(carried, named, StringComparison.Ordinal))
        {
            string carriedName = carried[(carried.LastIndexOf('/') + 1)..];
            // A box that shows its file's own name
            // follows the file to its new name, as an undo's rename back gave
            // it on main; a name the reader typed stays, and the publication's
            // seat keeps it (SelectSilently). Only the text changes, never to or
            // from nothing, so no File action's state is asked again. The box
            // shows a name as its setter leaves it, without leading spaces, so
            // the names are compared and written that way.
            if (string.Equals(_mutationName, _nameBoxName?.TrimStart(), StringComparison.Ordinal))
            {
                _ = SetField(ref _mutationName, carriedName.TrimStart(), nameof(MutationName));
            }

            _nameBoxPath = carried;
            _nameBoxName = carriedName;
        }

        if (deleted)
        {
            KeysRowsChanged();
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): something that can
    /// change what <see cref="ActionRow"/> resolves to changed (a publication,
    /// a filter run, a dual pane listing or toggle, a row opened or closed,
    /// Slate's delete of the row). The File actions' states are asked again while a chosen
    /// row or a row the keys were last on is recorded; without one they read the selection,
    /// as before.</summary>
    internal void KeysRowsChanged()
    {
        // A choice goes with the selection the app handed to a row of the
        // chosen file in another list (TheChoiceGoesWithTheSelection).
        _ = TheChoiceGoesWithTheSelection();
        if (_keysRowRecorded || _lastOnKey is not null)
        {
            RaiseCommandStates();
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): each File action's first step. The row
    /// the keys are on becomes the selection silently, as a publication's
    /// re-seat does: no line said, no note opened, and the name box keeps what
    /// it holds. A folder it seats lists its files in the dual pane, as a pick
    /// of the folder does; the listing says
    /// nothing unless its read fails. Only a shown row is seated, so a seat
    /// never makes a hidden selection. False, having said why, when the row
    /// the keys came from is gone
    /// (<see cref="RefuseWhileTheKeysRowIsGone"/>).</summary>
    internal bool SeatTheKeysRow()
    {
        // An action run while the keys are on a row chooses that row first,
        // whatever ran it.
        ChooseTheRowTheKeysAreOn();
        if (RefuseWhileTheKeysRowIsGone())
        {
            return false;
        }

        if (ActionRow is not { IsPlaceholder: false, IsGroupHeader: false } row
            || ReferenceEquals(row, SelectedNode))
        {
            return true;
        }

        // The reader's gesture, as the setter's own selection is (CB-39): a
        // silent seat's and a hand-off's claims end, and a waiting Reveal gives
        // way.
        _silentSeat = null;
        _handedOffSeat = null;
        InstallIntent(IntentKind.NoRow, null, TakeIntent());
        _ = SetField(ref _selectedNode, row, nameof(SelectedNode));
        KeysRowList list = ListOf(row);
        if (list == KeysRowList.Tree)
        {
            // WB-6 (S1): a tree row takes the tree's selection from every other.
            ClearOtherTreeSelections(row);
            row.IsSelected = true;
        }
        else if (list == KeysRowList.FilterResults)
        {
            ResultsMarkSetter?.Invoke(row);
        }

        // No File action on main
        // seats a row first, so no File action leaves the dual pane ("Files in
        // selected folder") on another folder. A folder the seat makes the
        // selection lists its files, as a pick of it does (SaySelectionAndOpen),
        // unless the pane lists them already, which keeps its rows and the row
        // it marks. Pane rows and filter results are files, so only a tree
        // folder's seat lists. The listing opens nothing and says nothing,
        // except a failed read, which says "Could not load folder files", as a
        // pick's does.
        if (row.IsDirectory && IsDualPaneEnabled && !DualPaneListsTheFilesOf(row.Path))
        {
            LoadDualPane(row.Path);
        }

        RaiseCommandStates();
        return true;
    }

    /// <summary>Plan 47 CB-46 (#1955): a press that reaches
    /// a File action while the row the keys came from is gone says the
    /// palette's sentence for an unavailable command and acts on nothing. False
    /// when the row is there.</summary>
    internal bool RefuseWhileTheKeysRowIsGone()
    {
        if (!TheKeysRowIsGone)
        {
            return false;
        }

        _announce(new A11yEvent.PaletteCommandUnavailable(SlateCommandRegistrar.UnavailableReason));
        return true;
    }

    /// <summary>Plan 47 CB-46 (#1955): Enter and Ctrl+Enter on a Files row seat
    /// it, then open it (<see cref="OpenNode"/>).</summary>
    internal bool OpenTheRowTheKeysAreOn(FileTreeNodeViewModel row, WorkspaceOpenTarget target) =>
        (!ReferenceEquals(ActionRow, row) || SeatTheKeysRow()) && OpenNode(row, target);

    /// <summary>Plan 47 CB-46 (#1955): Enter in the name box
    /// renames the file the box names, the row it was filled from, wherever
    /// that row is now and whether a list shows it or not, while a list holds
    /// its row. With that file gone it renames nothing and, when the keys'
    /// row went with it, says the palette's sentence for an unavailable
    /// command.</summary>
    internal bool TryRenameTheNamedFile()
    {
        // Plan 47 CB-46, 46-51b (#2190): during a change the busy sentence comes
        // first, so a press with the keys' row gone says wait, not that row's
        // sentence.
        if (TryReportStructuralChangeBusy())
        {
            return false;
        }

        if (IsImportRunning || IsTrashing || MutationName.Length == 0)
        {
            return false;
        }

        if (NamedFileRow() is not { } named)
        {
            _ = RefuseWhileTheKeysRowIsGone();
            return false;
        }

        return TryRenameRow(named);
    }

    /// <summary>Plan 47 CB-46 (#1955): Rename by its button or the palette.
    /// With the keys on a Files row it chooses that row first, and the box
    /// names it, so a name typed for another file is dropped. While a row was
    /// chosen and no row takes the actions, Rename takes the file the name box
    /// names while a list holds its row, as the box's Enter does. While the
    /// actions are on no row before any choice, or on a date group's header or
    /// a placeholder, Rename renames
    /// nothing and, when the keys' row is gone, says the palette's sentence
    /// for an unavailable command, as the palette does (such as a
    /// press between Slate's own rename or move and the publication that lists
    /// the row). Otherwise, while the name box names a file a list holds a row
    /// for, Rename takes that file, as the box's Enter does
    /// (<see cref="TryRenameTheNamedFile"/>): after a create from a filter
    /// result, a dual pane row or a closed date group, the box names the new
    /// note, and so does Rename, as on main. While the box names a file no
    /// list holds a row for (before the publication lists a renamed file, or
    /// after its file went, by Slate's delete or another), Rename renames
    /// nothing and, when the keys' row went with it, says the palette's
    /// sentence for an unavailable command, as Enter does; it never gives the
    /// box's text to the keys' row. Only while nothing
    /// has filled the box yet does it take the row the keys are on, seated
    /// first.</summary>
    private void RenameTheNamedFileOrTheKeysRow()
    {
        // With the keys on a row, Rename chooses it first; with no row taking
        // the actions, it takes the file the name box names, as the box's
        // Enter does.
        ChooseTheRowTheKeysAreOn();
        if (TheKeysRowIsGone && NamedFileRow() is { } boxed)
        {
            _ = TryRenameRow(boxed);
            return;
        }

        if (ActionRow is not { IsPlaceholder: false, IsGroupHeader: false })
        {
            _ = RefuseWhileTheKeysRowIsGone();
            return;
        }

        if (NamedFileRow() is { } named)
        {
            _ = TryRenameRow(named);
        }
        else if (_nameBoxPath is not null)
        {
            _ = RefuseWhileTheKeysRowIsGone();
        }
        else if (SeatTheKeysRow())
        {
            _ = TryRenameSelected();
        }
    }

    /// <summary>The row of the file the name box names, shown or not, while a
    /// list holds one (<see cref="NamedRow"/>); else null.</summary>
    private FileTreeNodeViewModel? NamedFileRow() =>
        _nameBoxPath is { } path ? NamedRow(path) : null;

    /// <summary>Plan 47 CB-46 (#1955): Escape in the
    /// name box gives back the name of the file it names while a list holds
    /// its row; with none, the selection's, and the box names the selection
    /// then, so its text and its file agree: a box that shows the
    /// selection's name never keeps another file, so a file that comes back
    /// at its path never takes the selection's name from Enter.</summary>
    internal void GiveTheNameBoxItsNameBack()
    {
        if (NamedFileRow() is not null && _nameBoxName is { } name)
        {
            MutationName = name;
        }
        else if (SelectedNode is { } selected)
        {
            NameTheBox(selected);
        }
    }

    /// <summary>The name box takes <paramref name="row"/>'s name and names its
    /// file, as a selection fills it.</summary>
    private void NameTheBox(FileTreeNodeViewModel row)
    {
        MutationName = row.Name;
        _nameBoxPath = row.Path;
        _nameBoxName = row.Name;
    }

    /// <summary>The name box names <paramref name="row"/>'s file, keeping what
    /// it holds when it names that file already (a rebuilt row, or a rename
    /// being typed).</summary>
    private void NameTheBoxFor(FileTreeNodeViewModel row)
    {
        if (string.Equals(_nameBoxPath, row.Path, StringComparison.Ordinal))
        {
            _nameBoxName = row.Name;
            return;
        }

        NameTheBox(row);
    }

    /// <summary>A row of the file at <paramref name="path"/>, shown or not:
    /// the row the actions take or the selection when either is that file,
    /// else the tree's, the filter results' or the dual pane's.</summary>
    private FileTreeNodeViewModel? NamedRow(string path)
    {
        bool IsTheFile(FileTreeNodeViewModel? row) =>
            row is { IsPlaceholder: false, IsGroupHeader: false }
            && string.Equals(row.Path, path, StringComparison.Ordinal);

        FileTreeNodeViewModel? action = ActionRow;
        return IsTheFile(action) ? action
            : IsTheFile(SelectedNode) ? SelectedNode
            : Flatten(RootNodes).FirstOrDefault(IsTheFile)
                ?? FilterResults.FirstOrDefault(IsTheFile)
                ?? DualPaneFiles.FirstOrDefault(IsTheFile);
    }

    /// <summary>The row the recorded list shows at the recorded key; null when
    /// the list is hidden or shows none there. A date group's header and a
    /// placeholder are keyed by their folder too.</summary>
    private FileTreeNodeViewModel? KeysRowShown() =>
        _keysRowKey is { } key ? RowShown(_keysRowList, key) : null;

    /// <summary>The row <paramref name="list"/> shows at <paramref name="key"/>;
    /// null when the list is hidden or shows none there.</summary>
    private FileTreeNodeViewModel? RowShown(KeysRowList list, string key) =>
        list switch
        {
            KeysRowList.FilterResults => IsFilterActive ? FilterResults.FirstOrDefault(row => RowKey(row, string.Empty) == key && !_goneRows.Contains(row)) : null,
            KeysRowList.DualPane => IsDualPaneEnabled ? DualPaneFiles.FirstOrDefault(row => RowKey(row, string.Empty) == key && !_goneRows.Contains(row)) : null,
            _ => IsFilterActive ? null : ShownTreeRowWithKey(key),
        };

    /// <summary>The tree's row whose <see cref="RowKey"/> is
    /// <paramref name="key"/> when the tree shows it: every folder and group
    /// above it open.</summary>
    private FileTreeNodeViewModel? ShownTreeRowWithKey(string key)
    {
        return Find(RootNodes, string.Empty);

        FileTreeNodeViewModel? Find(IEnumerable<FileTreeNodeViewModel> level, string folderPath)
        {
            foreach (FileTreeNodeViewModel row in level)
            {
                if (RowKey(row, folderPath) == key)
                {
                    return row;
                }

                if (row.IsExpanded && Find(row.Children, row.IsDirectory ? row.Path : folderPath) is { } found)
                {
                    return found;
                }
            }

            return null;
        }
    }

    /// <summary>The <see cref="RowKey"/> of <paramref name="row"/> in the
    /// tree, shown or not; a row the tree does not hold is keyed at the
    /// root.</summary>
    private string TreeKeyOf(FileTreeNodeViewModel row)
    {
        return Find(RootNodes, string.Empty) ?? RowKey(row, string.Empty);

        string? Find(IEnumerable<FileTreeNodeViewModel> level, string folderPath)
        {
            foreach (FileTreeNodeViewModel candidate in level)
            {
                if (ReferenceEquals(candidate, row))
                {
                    return RowKey(candidate, folderPath);
                }

                if (Find(candidate.Children, candidate.IsDirectory ? candidate.Path : folderPath) is { } key)
                {
                    return key;
                }
            }

            return null;
        }
    }

    /// <summary>A verb of one row, run on the row the keys are on once it is
    /// seated.</summary>
    private Action<object?> OnTheKeysRow(Action verb) => _ =>
    {
        if (SeatTheKeysRow())
        {
            verb();
        }
    };

    /// <summary>WB-6 (S1): at most one tree node holds the tree's selection.
    /// A tree row taking it — through the setter (which
    /// <c>SelectOnBothHalves</c> goes through) or <c>SelectSilently</c> —
    /// clears every other selected tree node first, shown or hidden. WPF lets go of a realized container itself; a
    /// row the tree hides (a note a publication moved into a collapsed date
    /// group) has none, and expanded later would come back selected and
    /// reopen its note (Codex rounds 2 and 3).</summary>
    private void ClearOtherTreeSelections(FileTreeNodeViewModel keep)
    {
        foreach (FileTreeNodeViewModel row in Flatten(RootNodes).Where(row => row.IsSelected && !ReferenceEquals(row, keep)).ToList())
        {
            row.IsSelected = false;
        }
    }

    /// <summary>W5-4 (red team, a11y 2): selection RESTORATION after a
    /// mutation's tree publication — the setter's open-on-select and
    /// selection announcements must not fire for a re-seat (the
    /// mutation already spoke, and re-opening the just-renamed note
    /// would churn recents/history for a gesture the user never
    /// made).</summary>
    /// <param name="reseatOf">WB-6: the path of the row a publication let go
    /// of, when <paramref name="node"/> is its rebuilt row — the selection was
    /// let go of first, so no previous node names it.</param>
    private void SelectSilently(FileTreeNodeViewModel node, string? reseatOf = null)
    {
        FileTreeNodeViewModel? previous = _selectedNode;
        if (SetField(ref _selectedNode, node, nameof(SelectedNode)))
        {
            // WB-6 (S1): the publication keeps rows now, so the row that held
            // the selection may still be shown, or hidden in a collapsed
            // group; every other selected tree node lets go of it. A list's
            // row (the filter results, the dual pane) leaves the tree's own
            // selected row as it is, as the setter and SeatTheKeysRow leave
            // it, so the list's hand-off when it is hidden still finds that
            // row (HandAnUnshownSelectionToTheTree).
            if (!IsListRow(node))
            {
                ClearOtherTreeSelections(node);

                // The view half: the container's IsSelected shows the
                // restore, so the next arrow key moves on from this row, not
                // from the tree's top, where it would open the first file.
                node.IsSelected = true;
            }

            // Plan 47 CB-46 (#1955): a seat of a row of the chosen file in
            // another list takes the choice with it, and ends a close's mark.
            _ = TheChoiceGoesWithTheSelection();
            _closing = null;
            // A SAME-PATH re-seat — a publication replaced the node
            // object beneath the selection (every refresh does) — keeps
            // whatever the name field holds: the user may be mid-way
            // through an inline rename, and the lifecycle's
            // watcher-driven refresh lands ~150 ms after a create, inside
            // the typing window (#1136 — the shell gate's FileManagement
            // journey flaked on exactly this). Only a DIFFERENT logical
            // node — a mutation's pending selection landing on its new
            // path — carries its name into the field.
            // Plan 47 CB-46 (#1955): while a row is chosen the box names the
            // chosen row, or the seated row when its seat chooses it
            // (KeysGoBackToTheSeatedRow). A seat of that row itself, as a
            // filter clear hands the selection back to the chosen row, names it
            // as before.
            // A seat keeps a name the reader typed in the box for its file
            // before the publication landed, with a keys record or without
            // one: Slate's rename carried the box to the new path
            // (KeysRowFollows), so the box names this file already, and the
            // keys may have left the Files pane since, which ends the record
            // but keeps the box.
            if ((!_keysRowRecorded || ReferenceEquals(node, ChosenRow()))
                && !string.Equals(reseatOf ?? previous?.Path, node.Path, StringComparison.Ordinal))
            {
                NameTheBoxFor(node);
            }

            RaiseCommandStates();
        }
    }

    /// <summary>#2220 (the owner's answer of 2026-12-24: silently): a folder's
    /// level that holds the tree's selected row is replaced (the folder's load
    /// lists it, the load fails or is cancelled, a retry starts it again). WPF
    /// would select the folder in the row's place, and the window would take
    /// that for the reader's pick: the folder's line said, its note opened, the
    /// dual pane listed again, a waiting Reveal dropped. The row lets go first,
    /// node half then container, so no selected container leaves (WB-6's
    /// <c>DeselectBeforeRemoval</c>, for a level replaced in one swap).
    /// Then, when the sidebar's selection was that row, the folder takes it
    /// silently on both halves: nothing is said, nothing opens, the dual pane
    /// keeps its listing, and no intent is taken, so a waiting Reveal and a
    /// mutation's pending row keep their place. When a list's row holds the
    /// sidebar's selection, the tree is left with nothing selected (CB-40 D2).
    /// Keys on the row that left land on the folder.</summary>
    /// <param name="folder">The folder whose level is replaced.</param>
    /// <param name="selected">The row of that level the tree holds
    /// selected.</param>
    /// <param name="swap">The replacement itself.</param>
    internal void ReplaceLevelUnderItsSelectedRow(
        FileTreeNodeViewModel folder,
        FileTreeNodeViewModel selected,
        Action swap)
    {
        if (!folder.IsAttachedToTree(RootNodes))
        {
            swap();
            return;
        }

        bool sidebarHeldIt = ReferenceEquals(SelectedNode, selected);
        selected.IsSelected = false;
        swap();
        if (sidebarHeldIt)
        {
            SelectSilently(folder);
        }

        RecordSelectionLanding(folder);
    }

    public string Status
    {
        get => _status;
        private set => WriteStatus(value, writtenByTree: false);
    }

    /// <summary>Plan 47 CB-16 (#1791, W9): every write of the line goes
    /// through here and says whether the tree wrote it. The tree's own writes
    /// are <see cref="WriteTreeStatus"/>; every other write, the setter's,
    /// clears the mark, so no writer can leave it standing by forgetting it.
    /// The mark is set before the change is raised, so a write a listener
    /// makes in answer is the one that counts. Plan 47 CB-46 (#1955,
    /// 7167250354.3): the filter's mark is kept the same way
    /// (<see cref="WriteFilterStatus"/>).</summary>
    private void WriteStatus(string value, bool writtenByTree, bool writtenByFilter = false)
    {
        _statusWrittenByTree = writtenByTree;
        _statusWrittenByFilter = writtenByFilter;
        SetField(ref _status, value, nameof(Status));
    }

    /// <summary>#1230: the standing reason <c>.slate/sidebar.json</c> is
    /// read-only, or null while it is writable. It is the notice the
    /// Retry action sits beside; the refresh count keeps carrying it as
    /// a suffix too.</summary>
    public string? SettingsNotice
    {
        get => _settingsNotice;
        private set
        {
            if (SetField(ref _settingsNotice, value))
            {
                OnPropertyChanged(nameof(HasSettingsNotice));
                ((RelayCommand)RetrySettingsCommand).RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasSettingsNotice => _settingsNotice is not null;

    public string MutationName
    {
        get => _mutationName;
        set
        {
            if (SetField(ref _mutationName, value.TrimStart()))
            {
                RaiseCommandStates();
            }
        }
    }

    public string TagInput
    {
        get => _tagInput;
        set
        {
            if (SetField(ref _tagInput, value.Trim()))
            {
                RaiseCommandStates();
            }
        }
    }

    public string MoveDestination
    {
        get => _moveDestination;
        set
        {
            if (SetField(ref _moveDestination, value.Trim()))
            {
                RaiseCommandStates();
            }
        }
    }

    public SidebarShortcutViewModel? SelectedShortcut
    {
        get => _selectedShortcut;
        set
        {
            if (SetField(ref _selectedShortcut, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public bool ShowTags
    {
        get => _showTags;
        set
        {
            if (SetField(ref _showTags, value) && value)
            {
                LoadTags();
            }
        }
    }

    public bool IsDualPaneEnabled
    {
        get => _isDualPaneEnabled;
        set
        {
            if (!SetField(ref _isDualPaneEnabled, value))
            {
                return;
            }

            if (value)
            {
                LoadDualPane(SelectedNode?.IsDirectory == true ? SelectedNode.Path : string.Empty);
            }
            else
            {
                // Plan 47 CB-40 (#1669, D7): the dual pane's row no list
                // shows any more goes back to the tree.
                FileTreeNodeViewModel? before = SelectedNode;
                HandAnUnshownSelectionToTheTree(pickedRowOnly: false);
                // Plan 47 CB-46 (46-18c): the row the hand-off
                // selects names the name box, as main's silent seat names it,
                // so its Enter renames that row, with main's sentence. The box
                // kept a file no shown list holds a row for, and Enter said
                // the palette's sentence for an unavailable command where main
                // asks core to rename the seated row. Only this hand-off names
                // the box; every other silent seat keeps 46-65's rule.
                if (SelectedNode is { IsPlaceholder: false, IsGroupHeader: false } handed
                    && !string.Equals(handed.Path, before?.Path, StringComparison.Ordinal))
                {
                    NameTheBox(handed);
                }

                EmptyTheDualPane();
                // Plan 47 CB-46 (#1955): a dual pane row the
                // keys came from is in no shown list now, and the File actions go
                // off under the keys.
                KeysRowsChanged();
            }
        }
    }

    public int BatchSelectionCount
    {
        get => _batchSelectionCount;
        private set
        {
            if (SetField(ref _batchSelectionCount, value))
            {
                OnPropertyChanged(nameof(BatchSelectionSummary));
                RaiseCommandStates();
            }
        }
    }

    public string BatchSelectionSummary => BatchSelectionCount == 0
        ? "No files selected"
        : $"{BatchSelectionCount:N0} {(BatchSelectionCount == 1 ? "file" : "files")} selected";

    /// <summary>
    /// Files Sidebar → Refresh — the "Refresh files" button, the Files
    /// Sidebar menu item and the registered command all run it. W7-7 PR 7
    /// (#1252, R-9): it is the lifecycle's EXPLICIT rescan, which reconciles
    /// what changed outside Slate and always speaks its outcome; a sidebar
    /// with no lifecycle behind it (headless facts) keeps the tree refresh.
    /// It is available exactly when the rescan would run (codex PR 7 round
    /// 1, finding 11): never listed as available while the lifecycle would
    /// silently refuse it.
    /// </summary>
    public ICommand RefreshCommand { get; }

    /// <summary>W7-7 PR 7: installed by the vault lifecycle — the explicit
    /// rescan <see cref="RefreshCommand"/> runs.</summary>
    internal Func<Task>? RescanRequested { get; set; }

    /// <summary>W7-7 PR 7 (finding 11): installed by the vault lifecycle —
    /// why its rescan would be refused right now, or null.</summary>
    internal Func<string?>? RescanUnavailableReason { get; set; }

    /// <summary>W7-7 PR 7 (codex PR 7 round 4, finding 2): installed by the
    /// vault lifecycle — why an import or a trash operation cannot START now
    /// (a running rescan), or null. Import, Delete and Batch Trash read it in
    /// their availability AND at their own entry.</summary>
    internal Func<string?>? StructuralMutationBlockedReason { get; set; }

    private string? StructuralMutationBlocked => StructuralMutationBlockedReason?.Invoke();

    /// <summary>Requery Import, Delete and Batch Trash — the lifecycle
    /// raises it when a rescan starts and when it ends.</summary>
    internal void RaiseStructuralMutationAvailabilityChanged()
    {
        ((AsyncRelayCommand)ImportCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)DeleteCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)BatchTrashCommand).RaiseCanExecuteChanged();
    }

    /// <summary>Why <see cref="RefreshCommand"/> cannot run right now, or
    /// null: the lifecycle's refusal when one is installed, otherwise an
    /// import or trash operation in flight.</summary>
    internal string? RefreshUnavailableReason =>
        RescanUnavailableReason is Func<string?> lifecycle
            ? lifecycle()
            : IsImporting || IsTrashing
                ? SlateCommandRegistrar.StructuralMutationBusyReason
                : null;

    /// <summary>Requery <see cref="RefreshCommand"/> — raised with every
    /// sidebar command-state change and by the lifecycle when one of its
    /// own blockers changes.</summary>
    internal void RaiseRefreshAvailabilityChanged() =>
        ((ReasonedCommand)RefreshCommand).RaiseCanExecuteChanged();

    /// <summary>Plan 47 CB-46, 46-51b (#2190; the owner's answer of 2026-12-25,
    /// "Say wait"): true from a change's gesture until its result is said. A
    /// change is a rename, a single Move To, a batch move, or the undo or redo of
    /// one. While it is set every other structural command stays on and says the
    /// busy sentence at the press (CB-17b's "Stay, and speak on a press"). No
    /// command's availability reads it, so its setter raises no command state.
    /// Every change still runs on the window's thread here (plan 47 CB-46,
    /// 46-51b), so only the window's own handlers inside the change see it
    /// set.</summary>
    internal bool IsStructuralChangeRunning
    {
        get => _isStructuralChangeRunning;
        private set
        {
            if (_isStructuralChangeRunning == value)
            {
                return;
            }

            _isStructuralChangeRunning = value;
            OnPropertyChanged();
        }
    }

    private bool _isStructuralChangeRunning;

    /// <summary>The busy sentence while a change runs, else null.</summary>
    internal string? StructuralChangeBusyReason =>
        IsStructuralChangeRunning ? SlateCommandRegistrar.StructuralMutationBusyReason : null;

    /// <summary>The gate's one sidebar route: while a change runs it says the
    /// busy sentence through the sidebar's failure report and answers true;
    /// otherwise it says nothing and answers false.</summary>
    internal bool TryReportStructuralChangeBusy()
    {
        if (!IsStructuralChangeRunning)
        {
            return false;
        }

        ReportFailure(SlateCommandRegistrar.StructuralMutationBusyReason);
        return true;
    }

    /// <summary>A command's execute that says wait during a change and runs
    /// otherwise.</summary>
    private Action<object?> SaysWaitDuringAChange(Action<object?> execute) => parameter =>
    {
        if (!TryReportStructuralChangeBusy())
        {
            execute(parameter);
        }
    };

    /// <summary>The asynchronous twin: a refusal is a completed task, so an
    /// <see cref="AsyncRelayCommand"/> ends its press at once and stays on.</summary>
    private Func<object?, Task> SaysWaitDuringAChangeAsync(Func<object?, Task> execute) => parameter =>
        TryReportStructuralChangeBusy() ? Task.CompletedTask : execute(parameter);

    /// <summary>Sets the flag for a change; the scope's end clears it, however
    /// the change ends.</summary>
    private IDisposable BeginStructuralChange()
    {
        IsStructuralChangeRunning = true;
        return new StructuralChangeScope(this);
    }

    private sealed class StructuralChangeScope(FilesSidebarViewModel sidebar) : IDisposable
    {
        public void Dispose() => sidebar.IsStructuralChangeRunning = false;
    }

    /// <summary>Whether the palette's bridge refuses this command while a
    /// change runs: every command whose execute says wait.</summary>
    internal bool IsGuardedDuringAChange(ICommand command) =>
        Array.IndexOf(CommandsGuardedDuringAChange, command) >= 0;

    private ICommand[] CommandsGuardedDuringAChange =>
    [
        AddTagCommand,
        RemoveTagCommand,
        CreateFolderCommand,
        CreateNoteCommand,
        CreateCanvasCommand,
        RenameCommand,
        DeleteCommand,
        CreateFolderNoteCommand,
        DeleteFolderNoteCommand,
        DuplicateCommand,
        MoveToCommand,
        BatchMoveCommand,
        BatchTrashCommand,
        ImportCommand,
        RetrySettingsCommand,
        RefreshCommand,
    ];

    private void RequestRefresh()
    {
        if (TryReportStructuralChangeBusy())
        {
            return;
        }

        if (RescanRequested is Func<Task> rescan)
        {
            _ = rescan();
            return;
        }

        Refresh(reportCount: true);
    }

    /// <summary>DS-7: shows a hidden Files pane, for a command whose result is only
    /// there: from the palette or a menu it would otherwise do something nobody can see.
    /// The window installs it.</summary>
    internal Action? FilesPaneNeeded { get; set; }

    private void InThePane(Action run)
    {
        FilesPaneNeeded?.Invoke();
        run();
    }

    public ICommand RetrySettingsCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand ToggleTagsCommand { get; }
    public ICommand ToggleDualPaneCommand { get; }
    public ICommand AddTagCommand { get; }
    public ICommand RemoveTagCommand { get; }
    public ICommand CreateFolderCommand { get; }
    public ICommand CreateNoteCommand { get; }
    public ICommand CreateCanvasCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand CreateFolderNoteCommand { get; }
    public ICommand DeleteFolderNoteCommand { get; }
    public ICommand CopyWikilinkCommand { get; }
    public ICommand PinCommand { get; }
    public ICommand UnpinCommand { get; }
    public ICommand UnpinAllCommand { get; }
    public ICommand AddShortcutCommand { get; }
    public ICommand RemoveShortcutCommand { get; }
    public ICommand UseVaultDefaultSortCommand { get; }
    public ICommand OpenCurrentCommand { get; }
    public ICommand OpenNewTabCommand { get; }
    public ICommand OpenSplitCommand { get; }
    public ICommand BatchMoveCommand { get; }
    public ICommand BatchTrashCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand CancelImportCommand { get; }
    public ICommand ClearRecentsCommand { get; }
    public ICommand CollapseAllCommand { get; }
    public ICommand ExpandLoadedCommand { get; }
    public ICommand HistoryBackCommand { get; }
    public ICommand HistoryForwardCommand { get; }

    /// <summary>The AUTHORITATIVE batch-check set (codex round 5):
    /// path → isDirectory. Node checkboxes are its projection — a
    /// checked descendant inside a collapsed folder survives every
    /// publication because the truth never lived on the discarded
    /// node.</summary>
    private readonly Dictionary<string, bool> _batchChecked =
        new(StringComparer.Ordinal);

    /// <summary>Project the authoritative checks onto a freshly
    /// published subtree, RECURSIVELY (codex rounds 6-7) — silent
    /// (the count did not change, only its visual projection), and
    /// UI-thread-only: the check set is dispatcher-confined, so
    /// callers are the publication boundaries, never the tree
    /// worker.</summary>
    private void ProjectBatchChecksOnto(
        IEnumerable<FileTreeNodeViewModel> nodes)
    {
        if (_batchChecked.Count == 0)
        {
            return;
        }

        foreach (FileTreeNodeViewModel node in Flatten(nodes))
        {
            if (_batchChecked.ContainsKey(node.Path))
            {
                _ = node.MarkBatchSelectedSilently();
            }
        }
    }

    internal void BatchCheckChanged(FileTreeNodeViewModel node)
    {
        if (node.IsBatchSelected)
        {
            _batchChecked[node.Path] = node.IsDirectory;
        }
        else
        {
            _batchChecked.Remove(node.Path);
        }

        BatchSelectionChanged();
    }

    public void BatchSelectionChanged()
    {
        BatchSelectionCount = _batchChecked.Count;
        _announce(BatchSelectionCount == 0
            ? new A11yEvent.NoItemsSelected()
            : new A11yEvent.ItemsSelected((uint)BatchSelectionCount));
    }

    /// <summary>W7-7 (R-2, OD-2): Space on a tree row toggles its batch
    /// check box, which left the arrow order. The check's own path
    /// announces the count ("1 item selected"). A placeholder or a group
    /// header has no box: it answers false and changes nothing, and the
    /// tree's key route consumes Space regardless (codex PR 2 round
    /// 3).</summary>
    internal bool ToggleBatchSelection(FileTreeNodeViewModel node)
    {
        if (!node.IsBatchSelectable)
        {
            return false;
        }

        node.IsBatchSelected = !node.IsBatchSelected;
        return true;
    }

    /// <summary>The Tags tree's selection: its row stays selected while its
    /// tag is the filter.</summary>
    public void ActivateTag(SidebarTagViewModel? tag)
    {
        if (tag is not null && !string.IsNullOrWhiteSpace(tag.Full))
        {
            ApplyTagFilter(tag.Full);
        }
    }

    /// <summary>A tag activation from outside the Tags tree — the editor's
    /// Ctrl+Enter on a tag. Whatever the tree has selected no longer
    /// describes the filter, so its selection is released (W7-7 R-3, codex
    /// PR 2 round 2).</summary>
    public void ActivateTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return;
        }

        ReleaseTagSelection();
        ApplyTagFilter(tag);
    }

    /// <summary>W7-7 (R-3, #1250): a tag activation writes what core's
    /// <c>sidebar_tag_filter_activation</c> answers (mac's
    /// <c>activateSidebarTagScope</c>, as a pure core query): the query
    /// <c>#tag</c> the grammar understands, or, for a tag containing
    /// whitespace, an empty field and the out-of-band tag scope. The split
    /// is core's tokenizer rule, never decided here. The old
    /// <c>tag:"x"</c> parsed as a name word and matched nothing.</summary>
    private void ApplyTagFilter(string tag)
    {
        SidebarTagFilterActivation written = SlateUniffiMethods.SidebarTagFilterActivation(tag);
        ApplyTagActivation(written.FilterText, written.ScopeTag);
    }

    public void AssignShortcut(int index)
    {
        if (index is < 1 or > 9 || SelectedNode is not { IsGroupHeader: false, IsPlaceholder: false } node)
        {
            return;
        }

        var shortcut = new SidebarShortcutViewModel(node.IsDirectory ? "folder" : "file", node.Path);
        if (Shortcuts.Count < index)
        {
            Shortcuts.Add(shortcut);
            index = Shortcuts.Count;
        }
        else
        {
            Shortcuts[index - 1] = shortcut;
        }

        if (PersistShortcuts())
        {
            Status = $"Assigned {node.DisplayName} to shortcut {index}.";
        }
    }

    public void OpenShortcut(int index)
    {
        if (index >= 1 && index <= Math.Min(9, Shortcuts.Count))
        {
            // Plan 47 CB-39: an explicit open, a gesture that names no row.
            _ = StateIntentNamingNoRow();
            RequestOpen(Shortcuts[index - 1].Path);
        }
    }

    /// <summary>Test seam (Plan 47 CB-46, 46-18c): answers the dual pane's
    /// files-only listing in the session's place: the files-only branch of
    /// <see cref="LoadDirectoryLevel"/>, which only <see cref="LoadDualPane"/>
    /// takes. The load's failure report and the pane's own handling of it stay
    /// the product's. Unset, the session answers.</summary>
    internal Func<string, Paging, CancelToken, DirListingPage>? DualPaneFilesPageForTests { get; set; }

    /// <summary>Plan 47 CB-46 (46-50b, #2110): the day a listing puts notes in
    /// their date groups on, in place of today, so a fact can turn midnight.
    /// Null in the app.</summary>
    internal DateTime? TodayForTests { get; set; }

    private DirectoryLevel LoadDirectoryLevel(
        string parentPath,
        int level,
        bool includeDirectories = true,
        DirectoryOrdering? ordering = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ordering ??= CaptureDirectoryOrdering();
        int lookaheadLimit = MaxMaterializedDirectoryItems + 1;
        var directoryRows = new List<DirNodeSummary>();
        var fileRows = new List<FileSummary>();
        using var nativeCancellation = new CancelToken();
        using CancellationTokenRegistration registration =
            cancellationToken.Register(nativeCancellation.Cancel);
        bool providerTruncated;
        try
        {
            DirListingPage page = includeDirectories
                ? _session.ListDirChildrenPage(
                    parentPath,
                    new Paging(null, checked((uint)lookaheadLimit)),
                    nativeCancellation)
                : (DualPaneFilesPageForTests ?? _session.ListDirFilesPage)(
                    parentPath,
                    new Paging(null, checked((uint)lookaheadLimit)),
                    nativeCancellation);
            cancellationToken.ThrowIfCancellationRequested();
            if (includeDirectories)
            {
                directoryRows.AddRange(page.Dirs);
            }

            fileRows.AddRange(page.Files);
            providerTruncated = page.Truncated;
        }
        catch (VaultException.Cancelled) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        FileTreeNodeViewModel[] directories = includeDirectories
            ? directoryRows
                .Take(MaxMaterializedDirectoryItems)
                .Select(directory =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return new FileTreeNodeViewModel(
                        this,
                        directory.Path,
                        directory.Name,
                        isDirectory: true,
                        level,
                        directory.ChildDirCount + directory.ChildFileCount > 0,
                        directory.HasFolderNote);
                }).ToArray()
            : [];
        var files = new List<FileTreeNodeViewModel>();
        bool truncated = providerTruncated
            || (includeDirectories && directoryRows.Count > directories.Length);
        int remaining = MaxMaterializedDirectoryItems - directories.Length;
        int filesTaken = Math.Min(fileRows.Count, Math.Max(0, remaining));
        foreach (FileSummary summary in fileRows.Take(filesTaken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            files.Add(new FileTreeNodeViewModel(
                this,
                summary.Path,
                summary.Name,
                isDirectory: false,
                level,
                hasChildren: false,
                summary: summary));
        }

        truncated |= filesTaken < fileRows.Count;
        if (includeDirectories && !truncated)
        {
            // WB-12 (#1505): only a complete level can show a pin is unlisted.
            ReportStalePins(
                parentPath,
                ordering.Pinned,
                directoryRows.Select(directory => directory.Path).Concat(fileRows.Select(file => file.Path)));
        }

        IEnumerable<FileTreeNodeViewModel> sortedDirectories = SortNodes(directories, ordering);
        IEnumerable<FileTreeNodeViewModel> nodes;
        DateTime today = TodayForTests ?? DateTime.Today;
        if (!ordering.GroupByDate)
        {
            nodes = SortNodes(directories.Concat(files), ordering);
        }
        else
        {
            nodes = sortedDirectories.Concat(GroupFilesByDate(files, ordering, today));
        }

        var output = nodes.ToList();
        if (truncated)
        {
            output.Add(FileTreeNodeViewModel.Overflow(
                $"More than {MaxMaterializedDirectoryItems:N0} items; refine the folder or filter."));
        }

        return new DirectoryLevel(output, files, directories.Length + files.Count, truncated, today);
    }

    private static string DirectoryOverflowStatus(string parentPath) => string.IsNullOrEmpty(parentPath)
        ? $"Showing the first {MaxMaterializedDirectoryItems:N0} items at the vault root. Use the filter to narrow the list."
        : $"Showing the first {MaxMaterializedDirectoryItems:N0} items in {Path.GetFileName(parentPath)}. Use the filter to narrow the list.";

    /// <summary>A folder's rows as one read built them. ListedOn is the day
    /// its notes were put in their date groups, so the dual pane groups a
    /// listing's rows on the day the tree grouped them (plan 47 CB-46,
    /// 46-50b, #2110).</summary>
    private sealed record DirectoryLevel(
        IReadOnlyList<FileTreeNodeViewModel> Nodes,
        IReadOnlyList<FileTreeNodeViewModel> FileNodes,
        int MaterializedCount,
        bool Truncated,
        DateTime ListedOn);

    private IEnumerable<FileTreeNodeViewModel> GroupFilesByDate(
        IEnumerable<FileTreeNodeViewModel> files,
        DirectoryOrdering ordering,
        DateTime today) =>
        DateGroupsOf(files, ordering, today)
            .Select(group => FileTreeNodeViewModel.Group(group.Label, group.Files));

    /// <summary>Plan 47 CB-46 (46-50b, #2110): the date groups of
    /// <paramref name="files"/> on <paramref name="today"/>, in the order the
    /// tree shows them (Today first), each group's notes sorted with its pins
    /// first (<see cref="SortNodes"/>). The tree's levels and the dual pane
    /// both group through it.</summary>
    private IEnumerable<(string Label, IEnumerable<FileTreeNodeViewModel> Files)> DateGroupsOf(
        IEnumerable<FileTreeNodeViewModel> files,
        DirectoryOrdering ordering,
        DateTime today)
    {
        string[] order = ["Today", "Yesterday", "Previous 7 days", "Previous 30 days", "Older", "Unknown date"];
        return files
            .GroupBy(node => DateBucket(node, today, ordering.SortMode))
            .OrderBy(group => Array.IndexOf(order, group.Key))
            .Select(group => (Label: group.Key, Files: SortNodes(group, ordering)));
    }

    /// <summary>Plan 47 CB-46 (46-50b, #2110): <paramref name="files"/>, a
    /// folder's notes, in the order the tree lists them with
    /// <paramref name="ordering"/>: sorted with the pins first
    /// (<see cref="SortNodes"/>), or, with Group by date on, in their date
    /// groups on <paramref name="today"/> (<see cref="DateGroupsOf"/>), with no
    /// group rows.</summary>
    private IEnumerable<FileTreeNodeViewModel> FilesInTheTreesOrder(
        IEnumerable<FileTreeNodeViewModel> files,
        DirectoryOrdering ordering,
        DateTime today) =>
        ordering.GroupByDate
            ? DateGroupsOf(files, ordering, today).SelectMany(group => group.Files)
            : SortNodes(files, ordering);

    private static string DateBucket(
        FileTreeNodeViewModel node,
        DateTime today,
        SidebarSortMode sortMode)
    {
        long? milliseconds = sortMode is SidebarSortMode.CreatedNewest or SidebarSortMode.CreatedOldest
            ? node.Summary?.CreatedMs
            : node.Summary?.MtimeMs;
        if (milliseconds is null)
        {
            return "Unknown date";
        }

        DateTime date;
        try
        {
            date = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds.Value).LocalDateTime.Date;
        }
        catch (ArgumentOutOfRangeException)
        {
            return "Unknown date";
        }

        double days = (today - date).TotalDays;
        return days switch
        {
            < 1 => "Today",
            < 2 => "Yesterday",
            < 7 => "Previous 7 days",
            < 30 => "Previous 30 days",
            _ => "Older",
        };
    }

    private IEnumerable<FileTreeNodeViewModel> SortNodes(
        IEnumerable<FileTreeNodeViewModel> nodes,
        DirectoryOrdering? ordering = null)
    {
        ordering ??= CaptureDirectoryOrdering();
        IOrderedEnumerable<FileTreeNodeViewModel> ordered = nodes.OrderByDescending(
            node => ordering.Pinned.Contains(node.Path));
        IOrderedEnumerable<FileTreeNodeViewModel> sorted = ordering.SortMode switch
        {
            SidebarSortMode.NameDescending => ordered.ThenByDescending(node => node.DisplayName, StringComparer.OrdinalIgnoreCase),
            SidebarSortMode.ModifiedNewest => ordered.ThenByDescending(node => node.Summary?.MtimeMs ?? long.MinValue),
            SidebarSortMode.ModifiedOldest => ordered.ThenBy(node => node.Summary?.MtimeMs ?? long.MaxValue),
            SidebarSortMode.CreatedNewest => ordered.ThenByDescending(node => node.Summary?.CreatedMs ?? long.MinValue),
            SidebarSortMode.CreatedOldest => ordered.ThenBy(node => node.Summary?.CreatedMs ?? long.MaxValue),
            _ => ordered.ThenBy(node => node.DisplayName, StringComparer.OrdinalIgnoreCase),
        };
        // Plan 47 CB-41 (#1668, Call 13 as the lead amended it on
        // 2026-12-09): rows of equal time or of one display name list by
        // their names case-folded, then by path. A pin reorders a level in
        // memory from the order it shows, and a listing from core's order;
        // with ties left to either order, the next listing moved the rows
        // the pin had put otherwise. Core lists a level by the folded name,
        // then the path, so for ASCII names every level keeps core's order,
        // its folders included (they tie under every date sort). The fold is
        // .NET's invariant lowercase, which differs from core's fold_case
        // (NFC, the final sigma, two-character lowercases such as U+0130's)
        // for some non-ASCII names; there a tie lists otherwise than core
        // lists it.
        return sorted
            .ThenBy(node => node.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(node => node.Path, StringComparer.Ordinal);
    }

    private DirectoryOrdering CaptureDirectoryOrdering() => new(
        SortMode,
        GroupByDate,
        _pinned.ToHashSet(StringComparer.Ordinal));

    private void LoadTags()
    {
        if (!TryRunSessionWork(
            () =>
            {
                ++_tagGeneration;
                return BuildTags(CancellationToken.None);
            },
            out TagLoadOutcome outcome))
        {
            return;
        }

        ApplyTags(outcome);
    }

    /// <summary>Test seam (W7-7 PR 7, F5): runs on the tree worker right
    /// after each native <c>TagTreePage</c> call returns.</summary>
    internal Action? AfterTagTreeForTests { get; set; }

    /// <summary>Test seam (WB-25): answers the tag tree's pages in the
    /// session's place.</summary>
    internal Func<Paging, CancelToken, TagTreePage>? TagTreePageForTests { get; set; }

    /// <summary>WB-25 (codex round 1): how many times one refresh starts the
    /// tag tree again from page one after core refuses a page because the
    /// index changed under the walk, before the refresh reports the
    /// failure.</summary>
    internal const int MaxTagTreeRestarts = 3;

    private TagLoadOutcome BuildTags(CancellationToken cancellationToken)
    {
        try
        {
            // WB-25 (#1290; locked decision 05 §9.3.1): the tag tree arrives
            // in pages under a token the caller's cancels, so a cancelled
            // refresh stops inside core or between pages and publishes
            // nothing.
            cancellationToken.ThrowIfCancellationRequested();
            const uint pageLimit = 500;
            Func<Paging, CancelToken, TagTreePage> loadPage = TagTreePageForTests ?? _session.TagTreePage;
            using var cancel = new CancelToken();
            using CancellationTokenRegistration linked = cancellationToken.Register(cancel.Cancel);
            var roots = new List<SidebarTagViewModel>();
            var ancestors = new List<SidebarTagViewModel>();
            string? cursor = null;
            int restarts = 0;
            while (true)
            {
                TagTreePage page;
                try
                {
                    page = loadPage(new Paging(cursor, pageLimit), cancel);
                }
                catch (VaultException.Cancelled) when (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                catch (VaultException.InvalidArgument) when (restarts < MaxTagTreeRestarts)
                {
                    // Core binds every page to the index it read; a refused
                    // page means the index changed under the walk, so the
                    // rows so far describe an older vault and the tree
                    // starts again from page one.
                    restarts++;
                    roots.Clear();
                    ancestors.Clear();
                    cursor = null;
                    cancellationToken.ThrowIfCancellationRequested();
                    continue;
                }
                AfterTagTreeForTests?.Invoke();
                cancellationToken.ThrowIfCancellationRequested();
                AppendTagPage(page.Entries, roots, ancestors);
                cursor = page.NextCursor;
                if (cursor is null)
                {
                    break;
                }
            }

            return new TagLoadOutcome(roots, null);
        }
        catch (VaultException exception)
        {
            return new TagLoadOutcome([], $"Could not load tags: {FailureDetail.Of(exception)}");
        }
    }

    /// <summary>One page's rows onto the tree, the ancestor stack carried
    /// across pages: a row's parent is the nearest earlier row one level
    /// up, wherever the page boundary fell. A page is at most 500 rows: the
    /// refresh's token is checked once per page, before its rows.</summary>
    private static void AppendTagPage(
        IEnumerable<TagTreeEntry> entries,
        List<SidebarTagViewModel> roots,
        List<SidebarTagViewModel> ancestors)
    {
        foreach (TagTreeEntry entry in entries)
        {
            var tag = new SidebarTagViewModel(
                entry.Segment,
                entry.Full,
                entry.FileCount,
                entry.DirectCount,
                entry.Depth);
            while (ancestors.Count > entry.Depth)
            {
                ancestors.RemoveAt(ancestors.Count - 1);
            }

            if (entry.Depth == 0 || ancestors.Count == 0)
            {
                roots.Add(tag);
            }
            else
            {
                ancestors[^1].Children.Add(tag);
            }

            ancestors.Add(tag);
        }
    }

    /// <summary>Publish the tag list. <paramref name="announce"/> false —
    /// a rescan's own tree refresh (W7-7 PR 7, v2 §6) — shows a tag-tree
    /// failure on the status line without speaking it; the rescan counts
    /// it in its one sentence.</summary>
    private void ApplyTags(TagLoadOutcome outcome, bool announce = true)
    {
        // W7-7 PR 4b (#1247, R-5; the sweep's G7): the tag whose row is
        // selected — the row stays selected while its tag is the filter — is
        // selected again in the rebuilt tree, by name, so a refresh (every
        // save reaches one) keeps the reader's row and the Tags landing
        // finds it. Re-selecting an applied tag applies nothing new
        // (ApplyTagActivation answers an unchanged filter with nothing). The
        // rebuilt tree keeps the reader's expansion (codex PR 4b r1 F4): it
        // came back collapsed, so a NESTED applied tag had no row and the
        // landing fell to the first root. The applied tag's ancestors are
        // among those kept — the tree selects only a row it shows, and
        // collapsing an ancestor moves the selection to it.
        string? selected = SelectedTagFull(Tags);
        HashSet<string> expanded = ExpandedTagFulls(Tags);
        Tags.Clear();
        foreach (SidebarTagViewModel tag in outcome.Tags)
        {
            Tags.Add(tag);
        }

        ReExpand(Tags, expanded);
        if (selected is not null && FindTag(Tags, selected) is { } again)
        {
            again.IsSelected = true;
        }

        if (outcome.Error is not null)
        {
            // Plan 47 CB-16 (#1791, W9; the diff red team's finding 1): a tag tree's
            // failure is a line the tree wrote, stale once a later load succeeds, so no
            // refresh puts it back.
            if (announce)
            {
                ReportTreeReadFailure(outcome.Error);
            }
            else
            {
                WriteTreeStatus(outcome.Error);
                HoldStatusForPendingPublication();
            }
        }
    }

    private sealed record TagLoadOutcome(
        IReadOnlyList<SidebarTagViewModel> Tags,
        string? Error);

    private static string? SelectedTagFull(IEnumerable<SidebarTagViewModel> level)
    {
        foreach (SidebarTagViewModel tag in level)
        {
            if (tag.IsSelected)
            {
                return tag.Full;
            }

            if (SelectedTagFull(tag.Children) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static SidebarTagViewModel? FindTag(IEnumerable<SidebarTagViewModel> level, string full)
    {
        foreach (SidebarTagViewModel tag in level)
        {
            if (string.Equals(tag.Full, full, StringComparison.Ordinal))
            {
                return tag;
            }

            if (FindTag(tag.Children, full) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static HashSet<string> ExpandedTagFulls(IEnumerable<SidebarTagViewModel> level)
    {
        var expanded = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<SidebarTagViewModel>(level);
        while (pending.TryPop(out SidebarTagViewModel? tag))
        {
            if (tag.IsExpanded)
            {
                _ = expanded.Add(tag.Full);
            }

            foreach (SidebarTagViewModel child in tag.Children)
            {
                pending.Push(child);
            }
        }

        return expanded;
    }

    private static void ReExpand(IEnumerable<SidebarTagViewModel> level, HashSet<string> expanded)
    {
        foreach (SidebarTagViewModel tag in level)
        {
            tag.IsExpanded = expanded.Contains(tag.Full);
            ReExpand(tag.Children, expanded);
        }
    }

    /// <summary>Plan 47 CB-9b (#1889; CD5(a)): a tag edit of the checked
    /// notes, as the sidebar asks the workspace to admit it into their save
    /// chains: the checked paths in order, the tag, whether it adds or
    /// removes, the sidebar's publication of core's summary or of the
    /// failure's message, and the test seam that runs before the core
    /// call.</summary>
    internal sealed record TagEditRequest(
        IReadOnlyList<string> Paths,
        string Tag,
        bool Add,
        Action<TagEditReport?, string?> Publish,
        Action HookForTests);

    /// <summary>Plan 47 CB-9b (#1889; CD5(a)): the lifecycle wires this to
    /// the workspace, which admits the tag edit into the checked notes' save
    /// chains and runs it at its turn (WorkspaceViewModel.EditTagAdmitted). A
    /// sidebar with nothing wired edits no tag.</summary>
    internal Action<TagEditRequest>? TagEditRequested { get; set; }

    /// <summary>Plan 47 CB-9b test seam: runs before a tag edit's core call,
    /// at its turn in the notes' chains. A fact makes it throw.</summary>
    internal Action? TagEditHookForTests { get; set; }

    private void EditTag(bool add)
    {
        string[] paths = [.. _batchChecked
            .Where(pair => !pair.Value)
            .Select(pair => pair.Key)
            .OrderBy(path => path, StringComparer.Ordinal)];
        if (paths.Length == 0 || TagInput.Length == 0 || SessionShutdownStarted)
        {
            return;
        }

        TagEditRequested?.Invoke(new TagEditRequest(
            paths, TagInput, add, PublishTagEdit, () => TagEditHookForTests?.Invoke()));
    }

    /// <summary>Plan 47 CB-9b: a tag edit's publication, which the workspace
    /// runs at the edit's turn once the notes' tabs are reconciled: core's
    /// summary, or the failure's sentence with its message.</summary>
    private void PublishTagEdit(TagEditReport? report, string? failure)
    {
        if (report is null)
        {
            ReportFailure($"Tag edit failed: {failure}");
            return;
        }

        Status = report.AudioSummary;
        // W0.5-3 residue: core tag report carries engine-composed audio copy.
        _announce(new A11yEvent.HostComposed(report.AudioSummary, A11yPriority.Medium));
        LoadTags();
    }

    private void CreateFolder()
    {
        // W5-4 F2: auto-named untitled create — the MutationName
        // text-box flow retired for this verb (F1's shape). The
        // report-returning CreateFolder is the structural verb; its
        // report is consumed per F9.
        string parent = CreationParentPath();
        string attempted = "Untitled Folder";
        try
        {
            string? created = null;
            foreach (string candidate in UntitledCandidates(
                parent, "Untitled Folder", string.Empty))
            {
                attempted = System.IO.Path.GetFileName(candidate);
                try
                {
                    StructuralReport? report = null;
                    if (!TryRunSessionWork(() => report = _session.CreateFolder(candidate)))
                    {
                        return;
                    }

                    if (report is not null)
                    {
                        _ = ConsumeStructuralReport(report);
                    }

                    created = candidate;
                    break;
                }
                catch (VaultException.DestinationExists)
                {
                    // The unique-untitled advance — typed, never a
                    // pre-check (F1's CreateExclusive rule).
                }
            }

            if (created is null)
            {
                ReportFailure($"Could not create folder {attempted}: no free name.");
                return;
            }

            // W5-4 F10: creates are structural history barriers. The
            // sentence reports AFTER Refresh (codex round 1).
            StructuralHistoryBarrier();
            RequestInlineRenameAt(created);
            Refresh();
            ReportResult($"Created folder {System.IO.Path.GetFileName(created)}.");
        }
        catch (VaultException exception)
        {
            ReportFailure($"Could not create folder {attempted}: {FailureDetail.Of(exception)}");
        }
    }

    /// <summary>The creation-parent rule, shared with the template flow
    /// (W5-3 T12): the selected directory, else the selection's parent,
    /// else the vault root — mac's canonicalSidebarCreationParent
    /// semantics.</summary>
    internal string CreationParentPath() =>
        SelectedNode?.IsDirectory == true ? SelectedNode.Path : ParentPath(SelectedNode?.Path);

    private void CreateNote()
    {
        // W5-4 F1: mac's auto-named untitled flow — the unique-untitled
        // sequence via CreateExclusive ONLY (typed DestinationExists,
        // never a pre-check), open in the current tab, then hand off to
        // inline rename with the stem selected.
        string parent = CreationParentPath();
        string attempted = "Untitled.md";
        try
        {
            string? created = null;
            string? caveat = null;
            foreach (string candidate in UntitledCandidates(parent, "Untitled", ".md"))
            {
                attempted = System.IO.Path.GetFileName(candidate);
                try
                {
                    // #1123: the typed outcome — a post-publish failure
                    // is a LANDED create (bytes on disk, unindexed until
                    // the next scan), never a reason to advance the
                    // sequence and create a duplicate.
                    if (!TryRunSessionWork(
                        () => CreateOutcomes.CreateReporting(
                            _session, candidate, string.Empty, attempted),
                        out caveat))
                    {
                        return;
                    }

                    created = candidate;
                    break;
                }
                catch (VaultException.DestinationExists)
                {
                    // The unique-untitled advance signal.
                }
            }

            if (created is null)
            {
                ReportFailure($"Could not create note {attempted}: no free name.");
                return;
            }

            // W5-4 F10: a create is a structural history barrier (mac's
            // table) — a stale inverse must never target this path.
            // The sentence reports AFTER Refresh so it survives the
            // "Loading files…" write (codex round 1).
            StructuralHistoryBarrier();
            if (caveat is null)
            {
                RequestInlineRenameAt(created);
            }
            else
            {
                // Plan 47 CB-39: a create that names no row is still a gesture,
                // newer than a waiting Reveal.
                _ = StateIntentNamingNoRow();
            }

            Refresh();
            ReportResult($"Created note {System.IO.Path.GetFileName(created)}.");
            if (caveat is not null)
            {
                // The landed-but-unindexed arm: the note is real and
                // opens (core reads from disk), but the tree cannot show
                // it until the next scan, so the rename hand-off has no
                // node to land on — say so, then open it.
                // Plan 47 CB-46 (#2005): a result at Medium, core's tier for the
                // caveat, so it queues after the created sentence; as a High
                // failure line it cancelled that sentence under NVDA.
                ReportResult(caveat);
            }

            RequestOpen(created);
        }
        catch (VaultException exception)
        {
            ReportFailure($"Could not create note {attempted}: {FailureDetail.Of(exception)}");
        }
    }

    /// <summary>§E TE-10 (IE-21): New Canvas, the vault-scoped create
    /// operation — deliberately OUTSIDE the handle-mutation funnel,
    /// because before creation there is no document, lease, basis or
    /// gate to run it through. mac's canvasNewCanvasFile verb for verb:
    /// the unique-untitled sequence ("Untitled Canvas.canvas", then
    /// "Untitled Canvas 2.canvas" …) advanced ONLY by the typed
    /// DestinationExists; the bytes are core's canonical empty document
    /// (IE-22), never a host literal; the new document gets its OWN tab.
    /// </summary>
    /// <remarks>
    /// The terminal outcome table (IE-23, #1123): a refusal stops with
    /// the failure spoken; DestinationExists advances the name; a
    /// LANDED write — committed or published-but-unindexed — finalizes
    /// the creation exactly once. On the unindexed arm the file is real
    /// and opens by path (core reads from disk), so the flow still
    /// opens it and never retries under another name; the caveat is
    /// spoken after the created sentence, not instead of it. The
    /// sentence is core's own CanvasFileCreated render — announced as
    /// the canvas EVENT (mac's announcement, the corpus's row), with
    /// ReportResult's status discipline inlined so the one sentence is
    /// spoken once rather than composed twice.
    /// </remarks>
    private void CreateCanvas()
    {
        string parent = CreationParentPath();
        string attempted = "Untitled Canvas.canvas";
        try
        {
            string content = SlateUniffiMethods.CanvasCanonicalEmptyText();
            string? created = null;
            string? caveat = null;
            foreach (string candidate in UntitledCandidates(
                parent, "Untitled Canvas", ".canvas"))
            {
                attempted = System.IO.Path.GetFileName(candidate);
                try
                {
                    if (!TryRunSessionWork(
                        () => CreateOutcomes.CreateReporting(
                            _session, candidate, content, attempted),
                        out caveat))
                    {
                        return;
                    }

                    created = candidate;
                    break;
                }
                catch (VaultException.DestinationExists)
                {
                    // The unique-untitled advance signal.
                }
            }

            if (created is null)
            {
                ReportFailure(CanvasCreateFailure($"{attempted}: no free name"));
                return;
            }

            // A create is a structural history barrier (mac's table) —
            // a stale inverse must never target this path.
            StructuralHistoryBarrier();
            // Plan 47 CB-39: New Canvas names no row; a Reveal still waiting
            // must not open its note over the new canvas.
            _ = StateIntentNamingNoRow();
            Refresh();
            var sentence = new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasFileCreated(
                    System.IO.Path.GetFileNameWithoutExtension(created)));
            Status = SlateUniffiMethods.A11yRender(sentence).Text;
            HoldStatusForPendingPublication();
            _announce(sentence);
            if (caveat is not null)
            {
                // The landed-but-unindexed arm: the canvas is real and
                // opens (core reads from disk); the tree shows it after
                // the next scan. Say so, then open it — never recreate.
                // Queued after the created sentence, never over it (#2005).
                ReportResult(caveat);
            }

            RequestOpen(created, WorkspaceOpenTarget.NewTab, trackHistory: true);
        }
        catch (VaultException exception)
        {
            ReportFailure(CanvasCreateFailure($"{attempted}: {FailureDetail.Of(exception)}"));
        }
    }

    /// <summary>§H TH-4 (H4), review round 1 (IH-54): a failed canvas
    /// creation is core's <c>CanvasActionFailed</c> with mac's NewCanvas
    /// arm — the EVENT, announced as itself through the typed overload
    /// below, never re-wrapped as host text: an observer receives
    /// <c>A11yEvent.Canvas</c> carrying the arm, at core's priority.</summary>
    internal static A11yEvent CanvasCreateFailure(string detail) =>
        new A11yEvent.Canvas(
            new CanvasA11yEvent.CanvasActionFailed(CanvasFailedAction.NewCanvas, detail));

    /// <summary>The typed twin of the host-text failure report: the status
    /// shows core's render, the announcer receives the event unchanged.</summary>
    internal void ReportFailure(A11yEvent failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        Status = SlateUniffiMethods.A11yRender(failure).Text;
        HoldStatusForPendingPublication();
        _announce(failure);
    }

    // RenameSelected moved to FilesSidebarViewModel.FileManagement.cs
    // as TryRenameSelected (W5-4 F3: report consumption, the
    // unconditional RenameFolderWithNote, error-keeps-field).

    private async Task DeleteSelectedAsync()
    {
        if (IsTrashing || SessionShutdownStarted || StructuralMutationBlocked is not null || SelectedNode is not
            { IsPlaceholder: false, IsGroupHeader: false } node)
        {
            return;
        }

        // Plan 47 CB-39: the trash's intent is installed at its gesture, so a
        // Reveal asked before it is dropped now, and one asked during its work
        // is newer and stays.
        long trashIntent = StateIntentNamingNoRow();
        TrashWorkOwner owner = BeginTrash();
        StagedTrash? staged = null;
        try
        {
            staged = await PrepareTrashAsync(
                new BatchTrashRequest([new StructuralBatchItem(node.Path, node.IsDirectory)]), owner);
            if (SessionShutdownStarted) { return; }
            TrashStagedForTesting?.Invoke(staged);
            if (owner.CancellationRequested) { throw new OperationCanceledException(); }
            StagedTrashItem entry = staged.Items[0];
            if (node.IsDirectory && entry.ItemCount > 0 && !ConfirmTrash(ref owner, (
                RecycleBinCopy.SingleFolderTitle(node.DisplayName),
                RecycleBinCopy.SingleFolderMessage(node.DisplayName, checked((int)entry.ItemCount)))))
            {
                return;
            }
            if (SessionShutdownStarted) { return; }
            SetTrashPhase(TrashPhase.Executing);
            await RunTrashWorkAsync(() =>
            {
                if (node.IsDirectory) { _session.DeleteFolderStagedCancellable(entry.Item.Path, staged.Token, owner.Token); }
                else { _session.DeleteFileStagedCancellable(entry.Item.Path, staged.Token, owner.Token); }
                return true;
            }, owner);
            if (SessionShutdownStarted) { return; }

            TransformStoredPaths(node.Path, node.Path, node.IsDirectory, deleted: true);
            // A trash is not journaled (#1505): a rewrite its write could
            // not land is the divergence memory.
            StoredPathsFollowed(journalEntry: null);
            // W5-4 F10: trash is not undoable AND a history barrier
            // (mac's rule — the bytes are in the Recycle Bin).
            StructuralHistoryBarrier();
            // F6: "focus returns to the tree" — the publication's
            // container discard would otherwise eject keyboard focus
            // to the window (red team, a11y 2a). The sentence reports
            // AFTER Refresh (codex round 1).
            if (ReferenceEquals(SelectedNode, node))
            {
                SelectedNode = null;
                RequestSelectionAt(null, trashIntent);
            }
            Refresh();
            ReportMutationResult($"Moved {node.DisplayName} to the Recycle Bin.");
        }
        catch (OperationCanceledException)
        {
            if (!SessionShutdownStarted) { ReportMutationResult("Cancelled. No items were moved to the Recycle Bin."); }
        }
        catch (VaultException.Cancelled)
        {
            if (!SessionShutdownStarted) { ReportMutationResult("Cancelled. No items were moved to the Recycle Bin."); }
        }
        catch (VaultException exception)
        {
            if (!SessionShutdownStarted) { ReportFailure($"Delete failed: {FailureDetail.Of(exception)}", priority: A11yPriority.High); }
        }
        finally { EndTrash(owner, staged); }
    }

    private void CreateFolderNote()
    {
        if (SelectedNode is not { IsDirectory: true } node)
        {
            return;
        }

        try
        {
            string path = FolderNotePath(node);
            if (!TryRunSessionWork(
                () => CreateOutcomes.CreateReporting(
                    _session, path, $"# {node.Name}\n",
                    System.IO.Path.GetFileName(path)),
                out string? caveat))
            {
                return;
            }

            // W5-4 F10 (verification 4): a folder-note create is a
            // CREATE — a structural history barrier like its siblings.
            StructuralHistoryBarrier();
            RequestSelectionAt(null);
            Refresh();
            ReportResult($"Created folder note {path}.");
            if (caveat is not null)
            {
                // #1123: landed but unindexed — real, readable, not yet
                // in the tree.
                // Queued after the created sentence, never over it (#2005).
                ReportResult(caveat);
            }

            RequestOpen(path);
        }
        catch (VaultException exception)
        {
            ReportFailure($"Could not create folder note: {FailureDetail.Of(exception)}");
        }
    }

    private void DeleteFolderNote()
    {
        if (SelectedNode is not { IsDirectory: true } node)
        {
            return;
        }

        if (!_confirmDestructive($"Delete the folder note for {node.DisplayName}?"))
        {
            return;
        }

        try
        {
            if (!TryRunSessionWork(() => _session.DeleteFile(FolderNotePath(node))))
            {
                return;
            }

            // W5-4 F10 (verification 4): trash is not undoable AND a
            // barrier — the folder-note delete is a trash.
            StructuralHistoryBarrier();
            RequestSelectionAt(null);
            Refresh();
            ReportResult($"Deleted the {node.DisplayName} folder note.");
        }
        catch (VaultException exception)
        {
            ReportFailure($"Could not delete folder note: {FailureDetail.Of(exception)}");
        }
    }

    /// <summary>Plan 47 CB-15a: Copy link is for exactly one Markdown file, as
    /// on the Mac (SidebarActionCatalog's exactlyOneMarkdownFile). A row is
    /// Markdown when core's summary of it says so (files.is_markdown); a row
    /// with no summary is judged by core's Markdown extensions
    /// (CoreDocumentClassification).</summary>
    private static bool IsOneMarkdownFile([NotNullWhen(true)] FileTreeNodeViewModel? node) =>
        node is { IsDirectory: false, IsPlaceholder: false, IsGroupHeader: false }
        && (node.Summary?.IsMarkdown ?? CoreDocumentClassification.IsMarkdown(node.Path));

    /// <summary>#2039: the latest Copy link's read and its publication.</summary>
    private Task _copyWikilinkCompletion = Task.CompletedTask;

    /// <summary>#2039: moves on every Copy link press; a read publishes only
    /// while it is still the latest press's.</summary>
    private int _copyWikilinkGeneration;

    internal Task CopyWikilinkCompletion => _copyWikilinkCompletion;

    /// <summary>Copy link. #2039: core's <c>wikilink_for_path</c> takes the
    /// session's connection, which a scan holds to its end (CB-45c keeps it
    /// there, so the link resolves against the index the scan leaves). The
    /// read runs on the tree worker under a session lease, and its outcome
    /// is published on the UI thread, so a press during a scan no longer
    /// freezes the window.</summary>
    private void CopyWikilink()
    {
        if (SelectedNode is not { } node || !IsOneMarkdownFile(node))
        {
            return;
        }

        string path = node.Path;
        string name = node.DisplayName;
        int generation = ++_copyWikilinkGeneration;
        // #2039: the reader's later copy wins. A copy made anywhere while the
        // link waits for a scan moves the clipboard's sequence number, and
        // then the link is neither written nor said.
        uint askedAt = _clipboardSequence();

        // On the UI thread. A later press, or a later copy anywhere, makes
        // this one stale, and shutdown ends what it would say.
        void Publish(string? link, Exception? failure)
        {
            if (SessionShutdownStarted)
            {
                // Nothing is said after shutdown, but an unexpected failure
                // still reaches the app log rather than vanishing.
                if (failure is not null and not VaultException)
                {
                    HostLog.Write(HostDiagnosticEvent.ClipboardCopyFailed, failure);
                }

                return;
            }

            if (failure is not null and not VaultException)
            {
                // Surfaces on the dispatcher, as it did when the read ran there.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            }

            if (generation != _copyWikilinkGeneration || _clipboardSequence() != askedAt)
            {
                return;
            }

            if (failure is VaultException exception)
            {
                ReportFailure($"Could not copy wikilink: {FailureDetail.Of(exception)}");
            }
            else if (link is not null)
            {
                _copyText(link);
                ReportResult($"Copied wikilink for {name}.");
                _announce(new A11yEvent.SelectionCopied());
            }
            else
            {
                // Plan 47 CB-15a: core makes no wikilink for a Markdown file
                // still in the index that is gone from disk, is now a folder
                // or a link, or cannot be checked there (stale index rows
                // fail closed); for one that has left the index; for one
                // with a case twin in the index; and for a name a link cannot
                // hold. The Mac's sentence says why nothing was copied
                // (AppState.swift's copy wikilink).
                ReportFailure("Could not create a wikilink for this file.");
            }
        }

        if (_treeUiContext is not { } context)
        {
            // Headless: no dispatcher to come back to, so the read and its
            // outcome run here, in order.
            string? link;
            try
            {
                if (!TryRunSessionWork(() => _session.WikilinkForPath(path), out link))
                {
                    return;
                }
            }
            catch (VaultException exception)
            {
                Publish(null, exception);
                return;
            }

            Publish(link, null);
            return;
        }

        // Shutdown has closed admission: no worker is started for a read the
        // worker would only be refused.
        if (SessionShutdownStarted)
        {
            return;
        }

        _copyWikilinkCompletion = ReadWikilinkOffTheDispatcherAsync(path, context, Publish);
    }

    /// <summary>#2039: the clipboard's sequence number, which moves on every
    /// change of its contents, by any process.</summary>
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    /// <summary>#2039: Copy link's read, on the tree worker. The worker takes
    /// session admission under its gate, as the tree's admitted work does,
    /// and the admission's lease covers the native call and ends with it.
    /// A read the worker was refused (shutdown closed admission after the
    /// press) posts nothing. Otherwise its outcome is posted to the UI thread,
    /// and the task ends after the post has run.</summary>
    private async Task ReadWikilinkOffTheDispatcherAsync(
        string path,
        SynchronizationContext context,
        Action<string?, Exception?> publish)
    {
        bool admitted = false;
        string? link = null;
        Exception? failure = null;
        try
        {
            await _runTreeWorker(
                () => admitted = TryRunSessionWork(() => _session.WikilinkForPath(path), out link),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        if (!admitted && failure is null)
        {
            return;
        }

        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Post(
            _ =>
            {
                try
                {
                    publish(link, failure);
                }
                finally
                {
                    published.TrySetResult();
                }
            },
            null);
        await published.Task.ConfigureAwait(false);
    }

    private void PinSelected()
    {
        if (SelectedNode is { IsDirectory: false, IsPlaceholder: false, IsGroupHeader: false } node)
        {
            _pinned.Add(node.Path);
            _pinGeneration++;
            bool saved = PersistPins();
            ReorderForPin(node.Path);
            if (saved)
            {
                ReportResult($"Pinned {node.DisplayName}.");
            }
        }
    }

    private void UnpinSelected()
    {
        if (SelectedNode is { IsDirectory: false, IsPlaceholder: false, IsGroupHeader: false } node)
        {
            _pinned.Remove(node.Path);
            _pinGeneration++;
            bool saved = PersistPins();
            ReorderForPin(node.Path);
            if (saved)
            {
                ReportResult($"Unpinned {node.DisplayName}.");
            }
        }
    }

    private void UnpinAllInFolder()
    {
        // Plan 47 CB-41 (F10): Unpin all reads the pins, and the refresh
        // raises nothing where it keeps the selection, so the step raises the
        // commands itself, once, for the state it ends in (ReorderForPin).
        using IDisposable held = Commands.CommandKeysFirst.Hold();
        string folder = SelectedNode?.IsDirectory == true
            ? SelectedNode.Path
            : ParentPath(SelectedNode?.Path);
        _pinned.RemoveWhere(path => string.Equals(ParentPath(path), folder, StringComparison.Ordinal));
        _pinGeneration++;
        RaiseCommandStates();
        bool saved = PersistPins();
        Refresh();
        if (saved)
        {
            Status = string.IsNullOrEmpty(folder)
                ? "Unpinned all files at the vault root."
                : $"Unpinned all files in {folder}.";
        }
    }

    private void AddShortcut()
    {
        if (SelectedNode is not { IsPlaceholder: false, IsGroupHeader: false } node)
        {
            return;
        }

        string kind = node.IsDirectory ? "folder" : "file";
        if (!Shortcuts.Any(item => item.Kind == kind && item.Path == node.Path))
        {
            Shortcuts.Add(new SidebarShortcutViewModel(kind, node.Path));
            if (!PersistShortcuts())
            {
                return;
            }
        }

        // As the Shortcuts list names the slot (OD-9; WB-16 red team): two
        // notes called index.md read apart there by their paths.
        SidebarShortcutViewModel added = Shortcuts.First(item => item.Kind == kind && item.Path == node.Path);
        ReportResult($"Added {ShortcutSpokenName(added)} to shortcuts.");
        RaiseCommandStates();
    }

    private void RemoveShortcut()
    {
        if (SelectedShortcut is not SidebarShortcutViewModel shortcut)
        {
            return;
        }

        // Named as the list named it, captured before it leaves (#1301,
        // AR-58): one note in two slots is "…, shortcut 2" there.
        string spoken = ShortcutSpokenName(shortcut);
        Shortcuts.Remove(shortcut);
        SelectedShortcut = null;
        if (PersistShortcuts())
        {
            ReportResult($"Removed {spoken} from shortcuts.");
        }
    }

    /// <summary>WB-16 (#1301, AR-58): a shortcut as the Shortcuts list names
    /// it — the same inputs the list's XAML composes from (its automation
    /// name, told apart by its path) — the one spoken-name authority for a
    /// shortcut.</summary>
    internal string ShortcutSpokenName(SidebarShortcutViewModel shortcut) =>
        SiblingNames.SpokenAmong(Shortcuts, shortcut, other => other.AutomationName, other => other.Path, "shortcut");

    private void UseVaultDefaultSort()
    {
        _sortMode = SidebarSortMode.NameAscending;
        _groupByDate = false;
        OnPropertyChanged(nameof(SortMode));
        OnPropertyChanged(nameof(GroupByDate));
        bool saved = PersistOrganization();
        Refresh();
        if (saved)
        {
            AnnounceSort();
        }

        RaiseCommandStates();
    }

    private bool CanOpenSelected() => CanOpen(ActionRow);

    internal static bool CanOpen([NotNullWhen(true)] FileTreeNodeViewModel? node) => node is
    {
        IsPlaceholder: false,
        IsGroupHeader: false,
    } && (!node.IsDirectory || node.HasFolderNote);

    private void OpenSelected(WorkspaceOpenTarget target) => _ = OpenNode(SelectedNode, target);

    /// <summary>W7-7 (R-2): the explicit open of one row — Enter and
    /// Ctrl+Enter on the row the reader is on, and every Open button and
    /// palette row through <see cref="OpenSelected"/>. It moves focus into
    /// the note, the step a selection-driven open withholds. False when
    /// the row has nothing to open (a placeholder, a group header, a
    /// folder without a note), so its key falls through.</summary>
    internal bool OpenNode(FileTreeNodeViewModel? node, WorkspaceOpenTarget target)
    {
        if (!CanOpen(node))
        {
            return false;
        }

        // Plan 47 CB-39: an explicit open is a gesture that names no row; a
        // waiting Reveal must not open its note over this one.
        _ = StateIntentNamingNoRow();
        RequestOpen(node.IsDirectory ? FolderNotePath(node) : node.Path, target, trackHistory: true);
        return true;
    }

    private StructuralBatchItem[] SelectedBatchItems() => [.. _batchChecked
        .OrderBy(pair => pair.Key, StringComparer.Ordinal)
        .Select(pair => new StructuralBatchItem(pair.Key, pair.Value))];

    private void BatchMove() => BatchMove(SelectedBatchItems(), MoveDestination);

    private void BatchMove(StructuralBatchItem[] items, string destination, long? moveIntent = null)
    {
        if (items.Length == 0)
        {
            return;
        }

        // Plan 47 CB-46, 46-51b (#2190): one change at a time.
        if (TryReportStructuralChangeBusy())
        {
            return;
        }

        using IDisposable structuralChange = BeginStructuralChange();
        BeginStructuralResult();
        // #1435: every item's rename is journaled durably before core can
        // commit the batch; the report's standing changes are what the
        // entry then records.
        Guid? journalEntry = null;
        try
        {
            Dictionary<string, string>? identities = null;
            if (!TryRunSessionWork(
                () =>
                {
                    try { identities = _session.CaptureBatchMoveIdentities(items); }
                    catch (VaultException) { /* The move may proceed without undo support. */ }
                    journalEntry = JournalBeforeStructuralCommit(PlannedBatchMove(items, destination));
                    return _session.BatchMove(new BatchMoveRequest(items, destination));
                },
                out BatchMoveReport report))
            {
                return;
            }

            JournalStructuralCommitted(journalEntry, BatchStanding(report.Standing));
            foreach (BatchPathChange change in report.Standing)
            {
                RetargetRequested?.Invoke(change.OldPath, change.NewPath);
                TransformStoredPaths(change.OldPath, change.NewPath, change.IsDirectory, deleted: false);
                // Plan 47 CB-46 (46-18c): each item carries the dual pane's
                // folder, as a single Move To does.
                NoteWhereThePaneFolderMoved(change.OldPath, change.NewPath, change.IsDirectory);
            }

            // Plan 47 CB-9b (CD5(b); F9): clean tabs follow the rewritten
            // links, once the standing changes are retargeted.
            if (report.Rewritten.Length > 0)
            {
                LinksRewritten?.Invoke(report.Rewritten);
            }

            StoredPathsFollowed(journalEntry);

            // W5-4 F10: a SUCCEEDED batch move is undoable through the
            // dedicated endpoint; anything less than Succeeded is not a
            // clean inverse and records nothing.
            if (report.State == BatchMoveState.Succeeded && report.OpId is long opId
                && identities is not null && report.Standing.All(change => identities.ContainsKey(change.OldPath)))
            {
                PushIdentityCheckedStep(new StructuralUndoStep(
                    StructuralUndoKind.BatchMove,
                    Path: string.Empty,
                    Argument: string.Empty,
                    IsDirectory: false,
                    Noun: $"{report.Standing.Length:N0} "
                        + (report.Standing.Length == 1 ? "item" : "items"),
                    BatchOpId: opId,
                    BatchIdentities: report.Standing.ToDictionary(
                        change => change.NewPath, change => identities[change.OldPath], StringComparer.Ordinal),
                    BatchChanges: report.Standing));
            }
            else if (report.State == BatchMoveState.Succeeded)
            {
                StructuralHistoryBarrier();
            }

            // Plan 47 CB-39: the Move-To sheet's confirm passes the number it
            // took before the sheet closed; the batch verb takes one here.
            RequestSelectionAt(null, moveIntent);
            Refresh();
            ReportMutationResult(BatchMoveSummary(report, destination));
        }
        catch (VaultException exception)
        {
            // No report: what committed is unknown, so the entry stays as
            // anticipated for the next open to verify.
            JournalStructuralOutcomeUnknown(journalEntry);
            ReportFailure($"Move failed: {FailureDetail.Of(exception)}");
        }
    }

    private async Task BatchTrashAsync()
    {
        StructuralBatchItem[] items = SelectedBatchItems();
        if (IsTrashing || SessionShutdownStarted || StructuralMutationBlocked is not null || items.Length == 0) { return; }
        // Plan 47 CB-39: the trash's intent is installed at its gesture, so a
        // Reveal asked before it is dropped now, and one asked during its work
        // is newer and stays.
        long trashIntent = StateIntentNamingNoRow();
        TrashWorkOwner owner = BeginTrash();
        StagedTrash? staged = null;
        try
        {
            staged = await PrepareTrashAsync(new BatchTrashRequest(items), owner);
            if (SessionShutdownStarted) { return; }
            TrashStagedForTesting?.Invoke(staged);
            if (owner.CancellationRequested) { throw new OperationCanceledException(); }
            int nonEmptyFolders = staged.Items.Count(entry => entry.Item.IsDirectory && entry.ItemCount > 0);
            if (nonEmptyFolders > 0 && !ConfirmTrash(ref owner, (
                RecycleBinCopy.BatchTitle(staged.Items.Length),
                RecycleBinCopy.BatchMessage(staged.Items.Length, nonEmptyFolders))))
            {
                return;
            }
            if (SessionShutdownStarted) { return; }
            SetTrashPhase(TrashPhase.Executing);
            BatchTrashReport report = await RunTrashWorkAsync(() => _session.BatchTrashStagedCancellable(
                new BatchTrashRequest(staged.Items.Select(entry => entry.Item).ToArray()), staged.Token, owner.Token), owner);
            if (SessionShutdownStarted) { return; }

            foreach (StructuralBatchItem item in report.Trashed)
            {
                TransformStoredPaths(item.Path, item.Path, item.IsDirectory, deleted: true);
            }

            if (report.Trashed.Length > 0)
            {
                // A trash is not journaled (#1505): a rewrite its write
                // could not land is the divergence memory.
                StoredPathsFollowed(journalEntry: null);
            }

            // A clean pre-attempt cancellation leaves structural history intact.
            if (report.Trashed.Length > 0 || report.Unknown.Length > 0
                || report.RequiresRescan || report.BookkeepingFailures.Length > 0)
            {
                StructuralHistoryBarrier();
            }
            FileTreeNodeViewModel? selected = SelectedNode;
            if (selected is null || report.Trashed.Any(item =>
                selected.Path == item.Path || (item.IsDirectory &&
                    selected.Path.StartsWith(item.Path + "/", StringComparison.Ordinal))))
            {
                RequestSelectionAt(null, trashIntent);
            }
            Refresh();
            ReportMutationResult(BatchTrashSummary(report));
        }
        catch (OperationCanceledException)
        {
            if (!SessionShutdownStarted) { ReportMutationResult("Cancelled. No items were moved to the Recycle Bin."); }
        }
        catch (VaultException.Cancelled)
        {
            if (!SessionShutdownStarted) { ReportMutationResult("Cancelled. No items were moved to the Recycle Bin."); }
        }
        catch (VaultException exception)
        {
            if (!SessionShutdownStarted) { ReportFailure($"Trash failed: {FailureDetail.Of(exception)}", priority: A11yPriority.High); }
        }
        finally { EndTrash(owner, staged); }
    }

    private static string BatchMoveSummary(BatchMoveReport report, string destination)
    {
        string Count(int count) => $"{count:N0} {(count == 1 ? "item" : "items")}";
        return report.State switch
        {
            BatchMoveState.Rejected => "Move could not start. No items were moved.",
            BatchMoveState.NoOp => "Nothing moved.",
            BatchMoveState.Succeeded =>
                $"Moved {Count(report.Standing.Length)} to "
                + (string.IsNullOrEmpty(destination)
                    ? "vault root."
                    : $"{Path.GetFileName(destination.TrimEnd('/'))}."),
            BatchMoveState.RolledBack =>
                "Move stopped. Slate restored every item to its original location.",
            _ => $"Move stopped. Slate restored {Count(report.RolledBack.Length)}. "
                + $"{Count(report.Standing.Length)} "
                + (report.Standing.Length == 1 ? "remains in its" : "remain in their")
                + " new location.",
        };
    }

    internal static string BatchTrashSummary(BatchTrashReport report)
    {
        string Count(int count) => $"{count:N0} {(count == 1 ? "item" : "items")}";
        int total = Math.Max(
            report.Envelope.Planned.Length,
            report.Trashed.Length + report.Untrashed.Length + report.Unknown.Length);
        string UnknownSentence() =>
            $"Couldn’t verify whether {Count(report.Unknown.Length)} moved to the Recycle Bin."
            + (report.RequiresRescan ? " Rescan required." : string.Empty);
        string bookkeepingWarning = report.BookkeepingFailures.Length > 0
            ? " Some changes could not be recorded safely." : string.Empty;
        if (report.Untrashed.Any(item => item.Failure.Stage == BatchFailureStage.Cancelled))
        {
            return $"Stopped. Moved {report.Trashed.Length:N0} of {Count(total)} to the Recycle Bin."
                + $" {Count(report.Untrashed.Length)} "
                + (report.Untrashed.Length == 1 ? "was" : "were") + " not moved."
                + (report.Unknown.Length > 0 ? " " + UnknownSentence() : string.Empty)
                + (report.RequiresRescan && report.Unknown.Length == 0 ? " Rescan required." : string.Empty)
                + bookkeepingWarning;
        }
        return (report.State switch
        {
            BatchTrashState.Rejected when report.Unknown.Length > 0 =>
                "Couldn’t start moving the selected items to the Recycle Bin. " + UnknownSentence(),
            BatchTrashState.Rejected =>
                "Couldn’t start moving the selected items to the Recycle Bin.",
            BatchTrashState.NoOp when report.Unknown.Length > 0 => UnknownSentence(),
            BatchTrashState.NoOp => "Nothing was moved to the Recycle Bin.",
            BatchTrashState.Succeeded when report.Trashed.Length == 0 && report.Unknown.Length > 0 =>
                UnknownSentence(),
            BatchTrashState.Succeeded when report.Trashed.Length == 0 =>
                "Recycle Bin result could not be reconciled safely.",
            BatchTrashState.Succeeded => $"Moved {Count(report.Trashed.Length)} to the Recycle Bin."
                + (report.Unknown.Length > 0 ? " " + UnknownSentence() : string.Empty),
            BatchTrashState.Partial =>
                $"Moved {report.Trashed.Length:N0} of {Count(total)} to the Recycle Bin."
                + (report.Untrashed.Length > 0
                    ? $" {Count(report.Untrashed.Length)} "
                        + (report.Untrashed.Length == 1 ? "was" : "were") + " not moved."
                    : string.Empty)
                + (report.Unknown.Length > 0 ? " " + UnknownSentence() : string.Empty),
            _ when report.Unknown.Length > 0 =>
                (report.Trashed.Length > 0
                    ? $"Moved {report.Trashed.Length:N0} of {Count(total)} to the Recycle Bin. "
                    : string.Empty)
                + (report.Untrashed.Length > 0
                    ? $"{Count(report.Untrashed.Length)} "
                        + (report.Untrashed.Length == 1 ? "was" : "were") + " not moved. "
                    : string.Empty)
                + UnknownSentence(),
            _ when report.Trashed.Length == 0 =>
                $"Couldn’t move {Count(total)} to the Recycle Bin.",
            _ => $"Moved {report.Trashed.Length:N0} of {Count(total)} to the Recycle Bin, "
                + "but the operation did not finish safely.",
        }) + bookkeepingWarning;
    }

    private void RequestOpen(string path, bool focusEditor = true)
    {
        RequestOpen(path, WorkspaceOpenTarget.CurrentTab, trackHistory: true, focusEditor);
    }

    private void RequestOpen(
        string path,
        WorkspaceOpenTarget target,
        bool trackHistory,
        bool focusEditor = true)
    {
        _recents.Remove(path);
        _recents.Insert(0, path);
        if (_recents.Count > FileRecentsStore.MaxEntries)
        {
            _recents.RemoveRange(FileRecentsStore.MaxEntries, _recents.Count - FileRecentsStore.MaxEntries);
        }

        _recentsStore?.Add(path);
        if (trackHistory)
        {
            if (_historyIndex >= 0 && _historyIndex < _history.Count - 1)
            {
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            }

            if (_history.Count == 0 || !string.Equals(_history[^1], path, StringComparison.Ordinal))
            {
                _history.Add(path);
            }

            _historyIndex = _history.Count - 1;
        }

        // Plan 47 CB-39: the sidebar's own open took its intent at its gesture;
        // the workspace's open it asks for takes none. Plan 47 CB-46 PR 46-21b
        // (#2094): that open's ask reads the mark and clears it
        // (OpenAskedInTheWorkspace); the finally puts back the outer value.
        bool outer = _sidebarOpening;
        _sidebarOpening = true;
        try
        {
            OpenTargetRequested?.Invoke(this, (path, target, focusEditor));
        }
        finally
        {
            _sidebarOpening = outer;
        }
        RaiseCommandStates();
    }

    private void ClearRecents()
    {
        _recents.Clear();
        _recentsStore?.Clear();
        Status = "Cleared sidebar recents.";
        RaiseCommandStates();
    }

    private void History(int direction)
    {
        int candidate = _historyIndex + direction;
        if (candidate >= 0 && candidate < _history.Count)
        {
            _historyIndex = candidate;
            // Plan 47 CB-39: an explicit open, a gesture that names no row.
            _ = StateIntentNamingNoRow();
            RequestOpen(_history[_historyIndex], WorkspaceOpenTarget.CurrentTab, trackHistory: false);
        }
    }

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the folder whose files the dual
    /// pane lists, an empty folder too: the folder its last listing read, or
    /// the folder a publication's listing that failed emptied it for; null
    /// while the pane is off or has listed nothing since it was turned
    /// on.</summary>
    private string? _paneFolder;

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the row the pane's own landing
    /// puts the keys on after a publication's relist took away the row they
    /// were on (<see cref="ReconcileThePane"/>); null when none waits.</summary>
    private FileTreeNodeViewModel? _paneLanding;

    /// <summary>Plan 47 CB-46 (46-65; 46-50a, #2110): whether the dual pane
    /// lists the files of the folder at <paramref name="folderPath"/>: the
    /// folder it recorded at its last listing, not a row of a file there,
    /// so an empty folder counts.</summary>
    private bool DualPaneListsTheFilesOf(string folderPath) =>
        string.Equals(_paneFolder, folderPath, StringComparison.Ordinal);

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the row the pane's own landing
    /// puts the keys on, once, after a publication's relist took away the row
    /// they were on, while the pane still lists it; else null.</summary>
    internal FileTreeNodeViewModel? TakePaneLanding()
    {
        FileTreeNodeViewModel? landing = _paneLanding;
        _paneLanding = null;
        return landing is not null && DualPaneFiles.Contains(landing) ? landing : null;
    }

    /// <summary>Plan 47 CB-46 (46-18c): a dual pane turned off
    /// holds nothing. Its rows go, and the record of where its folder moved
    /// (NoteWhereThePaneFolderMoved) with them, so no mutation while it is
    /// off is noted, and the pane turned on shows only what it lists then. A
    /// read that fails shows it empty and says "Could not load folder files"
    /// (LoadDualPane). It showed the old rows again, which can name paths a
    /// rename gave to other files, for Delete and Rename to act on.</summary>
    private void EmptyTheDualPane()
    {
        DualPaneFiles.Clear();
        _paneFolderListed = null;
        _paneFolderMovedTo = null;
        _paneRowsNowAt = null;
        _paneFolder = null;
        _paneLanding = null;
    }

    private void LoadDualPane(string parentPath)
    {
        if (!IsDualPaneEnabled)
        {
            return;
        }

        try
        {
            if (!TryRunSessionWork(
                () => LoadDirectoryLevel(
                    parentPath,
                    1,
                    includeDirectories: false),
                out DirectoryLevel level))
            {
                return;
            }

            ShowThePaneListing(parentPath, level);
        }
        catch (VaultException exception)
        {
            ReportTreeReadFailure($"Could not load folder files: {FailureDetail.Of(exception)}");
        }
    }

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the dual pane shows
    /// <paramref name="level"/>, the files of the folder at
    /// <paramref name="parentPath"/>, as new rows, and records that folder,
    /// whether the listing was read on the window's thread or by a
    /// publication's worker.</summary>
    private void ShowThePaneListing(string parentPath, DirectoryLevel level)
    {
        DualPaneFiles.Clear();
        // Plan 47 CB-46 (46-50b, #2110): in the tree's order, the pins first.
        _paneListedOn = level.ListedOn;
        foreach (FileTreeNodeViewModel item in InThePanesOrder(parentPath, level.FileNodes))
        {
            DualPaneFiles.Add(item);
        }

        // Plan 47 CB-46 (46-18c): a listing is read from the
        // index as it is now, so the record of where the pane's folder moved
        // (NoteWhereThePaneFolderMoved) belonged to the rows it replaced, and
        // goes with them. A picked folder or a seat's own listing then never
        // follows an earlier folder, and no row of it is seated as that
        // folder's file. A publication takes the record
        // before it lists (ConsumePendingSelection). A read that fails lists
        // nothing and keeps it. Where its files went (_paneRowsNowAt) goes
        // with it too.
        _paneFolderListed = null;
        _paneFolderMovedTo = null;
        _paneRowsNowAt = null;
        _paneFolder = parentPath;
        _paneLanding = null;
        _paneListings++;

        if (level.Truncated)
        {
            DualPaneFiles.Add(FileTreeNodeViewModel.Overflow(
                $"More than {MaxMaterializedDirectoryItems:N0} items; refine the folder."));
            // Plan 47 CB-16 (#1791, W9): the tree's own line.
            WriteTreeStatus(DirectoryOverflowStatus(parentPath));
        }

        // Plan 47 CB-46 (#1955): a listing with or without the row the keys
        // came from asks the File actions' states again.
        KeysRowsChanged();
    }

    private sealed record DirectoryOrdering(
        SidebarSortMode SortMode,
        bool GroupByDate,
        IReadOnlySet<string> Pinned);

    private void RestoreExpansions(IEnumerable<FileTreeNodeViewModel> nodes)
    {
        foreach (FileTreeNodeViewModel node in nodes.Where(node => node.IsDirectory))
        {
            if (RestoredExpandedPaths.Contains(node.Path))
            {
                node.IsExpanded = true;
            }
        }
    }

    /// <summary>W7-7 PR 3 (#1246, R-4; codex PR 3 round 5): the name a
    /// selection announces — the node's display name under the sibling rule
    /// among the rows it sits with (the filter results, the dual pane, or
    /// its folder's level), so two notes that read alike are announced apart
    /// as their rows are named, never both by the bare name.</summary>
    private string SpokenSelection(FileTreeNodeViewModel node)
    {
        static bool Holds(IReadOnlyList<FileTreeNodeViewModel> rows, FileTreeNodeViewModel node) =>
            rows.Any(row => ReferenceEquals(row, node));
        (IReadOnlyList<FileTreeNodeViewModel>? rows, string noun) =
            Holds(FilterResults, node) ? (FilterResults, "result")
            : Holds(DualPaneFiles, node) ? (DualPaneFiles, "file")
            : (LevelOf(RootNodes, node), "item");
        return rows is null
            ? node.DisplayName
            : SiblingNames.SpokenAmong(rows, node, row => row.DisplayName, row => row.Path, noun);
    }

    /// <summary>The loaded tree level that holds <paramref name="node"/>, by
    /// reference, or null.</summary>
    private static IReadOnlyList<FileTreeNodeViewModel>? LevelOf(
        IReadOnlyList<FileTreeNodeViewModel> level, FileTreeNodeViewModel node)
    {
        if (level.Any(row => ReferenceEquals(row, node)))
        {
            return level;
        }
        foreach (FileTreeNodeViewModel row in level)
        {
            if (LevelOf(row.Children, node) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    private static IEnumerable<FileTreeNodeViewModel> Flatten(IEnumerable<FileTreeNodeViewModel> roots)
    {
        foreach (FileTreeNodeViewModel node in roots)
        {
            yield return node;
            foreach (FileTreeNodeViewModel child in Flatten(node.Children))
            {
                yield return child;
            }
        }
    }

    private static string FolderNotePath(FileTreeNodeViewModel node) =>
        CombineVaultPath(node.Path, $"{node.Name}.md");

    private static string ParentPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.Contains('/'))
        {
            return string.Empty;
        }

        return path[..path.LastIndexOf('/')];
    }

    private static string CombineVaultPath(string parent, string name) =>
        string.IsNullOrEmpty(parent) ? name : $"{parent}/{name}";

    /// <summary>#1230: reread <c>.slate/sidebar.json</c> after the user
    /// repairs it. Synchronous on the UI thread and bounded by the
    /// store's 2 MiB read cap — the same call the constructor made — so
    /// there is no pending state for a vault close or replacement to
    /// race. A still-blocked read keeps every in-memory default and the
    /// notice; a readable file is adopted (its sort, grouping, pins and
    /// shortcuts replace whatever the outage accumulated in memory — those
    /// edits were reported as failed saves when made) with the outage's
    /// renames and moves replayed onto it first (#1514), and the tree
    /// republishes under the adopted ordering. The outcome speaks core's
    /// vocabulary: StillDefaults carrying the reason, ReloadedStaleRefs
    /// when a stored-path rewrite could not be carried over, Reloaded
    /// otherwise.</summary>
    internal void RetrySettings()
    {
        if (_settingsStore is null || _settingsNotice is null)
        {
            return;
        }

        SidebarSettingsSnapshot settings = _settingsStore.Load();
        A11yEvent outcome;
        if (settings.ReadOnlyReason is string reason)
        {
            SettingsNotice = reason;
            outcome = new A11yEvent.SidebarSettingsStillDefaults(reason);
        }
        else
        {
            // #1514: the renames and moves made during the outage — the
            // entries #1435's journal holds for this session — replay onto
            // the repaired file's pins, shortcuts and Recents in recorded
            // order, with what earlier launches left waiting for a readable
            // file, before the file is adopted (mac's Retry, FL-06). Pin,
            // unpin and shortcut edits made during the outage are discarded:
            // the file is the authority for those (mac's round-8 rule
            // against partial salvage). A rewrite no entry carries — a
            // delete's, or one the journal could not record — is lost with
            // the memory the adoption replaces, and a replay write that
            // fails leaves the file naming the old paths: either is the
            // stale-references outcome.
            JournalReplay replay = ReplayWriteJournal(settings, [.. _recents]);
            bool lost = _storedPathsDivergedFromFile;
            _storedPathsDivergedFromFile = false;
            ForgetWritesTheFileReplaces();
            AdoptSettings(settings with { Pins = replay.Pins, Shortcuts = replay.Shortcuts });
            if (replay.RecentsChanged)
            {
                _recents.Clear();
                _recents.AddRange(replay.Recents);
            }

            SettingsNotice = null;
            bool landed = LandWriteJournalReplay(replay);
            outcome = lost || !landed
                ? new A11yEvent.SidebarSettingsReloadedStaleRefs()
                : new A11yEvent.SidebarSettingsReloaded();
            Refresh();
        }

        Status = SlateUniffiMethods.A11yRender(outcome).Text;
        // The outcome wins the turn over the republication's own
        // status arms (the ReportResult discipline).
        HoldStatusForPendingPublication();

        _announce(outcome);
        RaiseCommandStates();
        AnnounceWriteJournalOutcome();
    }

    private void AdoptSettings(SidebarSettingsSnapshot settings)
    {
        // The fields, not the setters: adoption neither persists (the
        // file is the source) nor speaks the sort.
        _sortMode = settings.SortMode;
        _groupByDate = settings.GroupByDate;
        OnPropertyChanged(nameof(SortMode));
        OnPropertyChanged(nameof(GroupByDate));
        _pinned.Clear();
        _pinned.UnionWith(settings.Pins);
        _pinGeneration++;
        // The selection stays on its own occurrence (codex PR 3 round 7,
        // OD-9): the slot at its place when that slot still targets the same
        // note, else the first slot that does.
        SidebarShortcutViewModel? selected = SelectedShortcut;
        int selectedIndex = selected is null ? -1 : Shortcuts.IndexOf(selected);
        Shortcuts.Clear();
        foreach (SidebarShortcutState shortcut in settings.Shortcuts)
        {
            Shortcuts.Add(new SidebarShortcutViewModel(shortcut.Kind, shortcut.Path));
        }

        bool Same(SidebarShortcutViewModel item) =>
            selected is not null && item.Kind == selected.Kind && item.Path == selected.Path;
        SelectedShortcut = selected is null
            ? null
            : selectedIndex >= 0 && selectedIndex < Shortcuts.Count && Same(Shortcuts[selectedIndex])
                ? Shortcuts[selectedIndex]
                : Shortcuts.FirstOrDefault(Same);
    }

    /// <summary>A write that found the file blocked under its lock
    /// leaves the store's reason standing; raise the notice (and its
    /// Retry) from it. A bounds refusal or an I/O failure leaves no
    /// reason and no notice.</summary>
    private void NoteSettingsBlocked()
    {
        if (_settingsStore?.ReadOnlyReason is string reason)
        {
            SettingsNotice = reason;
        }
    }

    private bool PersistOrganization()
    {
        try
        {
            _settingsStore?.SetOrganization(SortMode, GroupByDate);
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ReportFailure($"Could not save sidebar organization: {FailureDetail.Of(exception)}");
            HostLog.Write(HostDiagnosticEvent.SidebarOrganizationPersistFailed, exception);
            NoteSettingsBlocked();
            return false;
        }
    }

    private void AnnounceSort()
    {
        Status = SortAnnouncement();
        // W0.5-3 residue: mac SidebarOrganization.sortAnnouncement builder.
        _announce(new A11yEvent.HostComposed(Status, A11yPriority.Medium));
    }

    private string SortAnnouncement()
    {
        string field = SortMode switch
        {
            SidebarSortMode.CreatedNewest or SidebarSortMode.CreatedOldest => "created",
            SidebarSortMode.ModifiedNewest or SidebarSortMode.ModifiedOldest => "modified",
            _ => "name",
        };
        string direction = SortMode switch
        {
            SidebarSortMode.NameDescending => "Z to A",
            SidebarSortMode.NameAscending => "A to Z",
            SidebarSortMode.CreatedOldest or SidebarSortMode.ModifiedOldest => "oldest first",
            _ => "newest first",
        };
        return $"Sorted by {field}, {direction}{(GroupByDate ? ", grouped by date" : string.Empty)}.";
    }

    /// <summary>A failure, shown and said. Plan 47 CB-16 (#1791, Codex round 2):
    /// <paramref name="writtenByTree"/> marks a read's failure as the tree's own line before
    /// it is held for a pending publication, so its reassertion keeps the mark. Plan 47
    /// CB-46 (#1955, the round-2 red team's N2): <paramref name="writtenByFilter"/> marks a
    /// filter run's failure as the filter's line the same way.
    /// <paramref name="priority"/> is Medium, so a failure waits its turn, unless
    /// the work that failed is about to take a Cancel away with the keys on it:
    /// Narrator lets that landing cut a Medium line said just before it, so a
    /// trash's and an import's end are said at High until #2063 is
    /// settled.</summary>
    private void ReportFailure(
        string message,
        bool writtenByTree = false,
        bool writtenByFilter = false,
        A11yPriority priority = A11yPriority.Medium)
    {
        WriteStatus(message, writtenByTree, writtenByFilter);
        // Codex round 2: same reassert discipline as results.
        HoldStatusForPendingPublication();

        // W0.5-3 residue: Windows sidebar availability/error copy.
        _announce(new A11yEvent.HostComposed(message, priority));
    }

    /// <summary>A result, shown and said. <paramref name="priority"/> is
    /// Medium unless the press that asked for the result also moved the keys,
    /// so the result would queue behind the focus line of their landing; the
    /// trash's Stopping line is High for that reason (#2062).</summary>
    private void ReportResult(string message, A11yPriority priority = A11yPriority.Medium)
    {
        Status = message;
        // Codex round 2: the in-flight refresh's publication arms
        // must not erase the result the user just heard.
        HoldStatusForPendingPublication();

        // W0.5-3 residue: Windows sidebar action-result copy.
        _announce(new A11yEvent.HostComposed(message, priority));
    }

    /// <summary>Write every pin in memory. #1435: a write that lands carries
    /// every rename memory holds, so the journal entries waiting on it
    /// settle; <paramref name="reportFailure"/> lets the constructor's replay
    /// hold its failure until the first publication.</summary>
    private bool PersistPins(Action<string>? reportFailure = null)
    {
        try
        {
            _settingsStore?.ReplacePins(_pinned);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _pinsBehindFile = true;
            string message = $"Could not save pins: {FailureDetail.Of(exception)}";
            if (reportFailure is null)
            {
                ReportFailure(message);
            }
            else
            {
                reportFailure(message);
            }

            HostLog.Write(HostDiagnosticEvent.SidebarPinsPersistFailed, exception);
            NoteSettingsBlocked();
            return false;
        }

        PinsLandedInFile();
        return true;
    }

    private bool PersistShortcuts(Action<string>? reportFailure = null)
    {
        try
        {
            _settingsStore?.SetShortcuts(
                Shortcuts.Select(item => new SidebarShortcutState(item.Kind, item.Path)));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _shortcutsBehindFile = true;
            string message = $"Could not save shortcuts: {FailureDetail.Of(exception)}";
            if (reportFailure is null)
            {
                ReportFailure(message);
            }
            else
            {
                reportFailure(message);
            }

            HostLog.Write(HostDiagnosticEvent.SidebarShortcutsPersistFailed, exception);
            NoteSettingsBlocked();
            return false;
        }

        ShortcutsLandedInFile();
        return true;
    }

    /// <summary>Where a rename or move of <paramref name="oldPath"/> to
    /// <paramref name="newPath"/> (or its deletion) leaves a stored
    /// <paramref name="path"/>: the entry itself and, for a folder,
    /// everything beneath it; null when deleted. One rule for the live
    /// transform and the journal's replay (#1435).</summary>
    internal static string? TransformedStoredPath(
        string path,
        string oldPath,
        string newPath,
        bool isDirectory,
        bool deleted)
    {
        if (string.Equals(path, oldPath, StringComparison.Ordinal))
        {
            return deleted ? null : newPath;
        }

        string prefix = oldPath + "/";
        if (isDirectory && path.StartsWith(prefix, StringComparison.Ordinal))
        {
            return deleted ? null : newPath + "/" + path[prefix.Length..];
        }

        return path;
    }

    private void TransformStoredPaths(
        string oldPath,
        string newPath,
        bool isDirectory,
        bool deleted)
    {
        string? Transform(string path) =>
            TransformedStoredPath(path, oldPath, newPath, isDirectory, deleted);

        string[] transformedPins = _pinned
            .Select(Transform)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        _pinned.Clear();
        _pinned.UnionWith(transformedPins);
        _pinGeneration++;

        // W7-7 PR 3 (#1246, R-4; codex PR 3 round 7, OD-9): every slot keeps
        // its place and follows its note — two slots that target one note
        // stay two (a shortcut is an occurrence, never merged by value), so
        // no later Ctrl+number binding shifts; the selection stays on its
        // own occurrence.
        SidebarShortcutViewModel? selected = SelectedShortcut;
        var transformedShortcuts = new List<SidebarShortcutViewModel>(Shortcuts.Count);
        SidebarShortcutViewModel? reselected = null;
        foreach (SidebarShortcutViewModel item in Shortcuts)
        {
            if (Transform(item.Path) is not string transformedPath)
            {
                continue;
            }
            var transformed = new SidebarShortcutViewModel(item.Kind, transformedPath);
            transformedShortcuts.Add(transformed);
            if (ReferenceEquals(item, selected))
            {
                reselected = transformed;
            }
        }
        Shortcuts.Clear();
        foreach (SidebarShortcutViewModel shortcut in transformedShortcuts)
        {
            Shortcuts.Add(shortcut);
        }

        SelectedShortcut = reselected;

        string[] transformedRecents = _recents
            .Select(Transform)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        _recents.Clear();
        _recents.AddRange(transformedRecents);
        _recentsStore?.Replace(_recents);

        for (int index = _history.Count - 1; index >= 0; index--)
        {
            string? transformed = Transform(_history[index]);
            if (transformed is null)
            {
                _history.RemoveAt(index);
                if (_historyIndex >= index)
                {
                    _historyIndex--;
                }
            }
            else
            {
                _history[index] = transformed;
            }
        }

        // The authoritative batch checks follow renames/moves and drop
        // with deletions exactly like the other stored paths (codex
        // round 5). Silent — a rename must not speak selection.
        var transformedChecked = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach ((string path, bool isDir) in _batchChecked)
        {
            if (Transform(path) is string transformedPath)
            {
                transformedChecked[transformedPath] = isDir;
            }
        }

        _batchChecked.Clear();
        foreach ((string path, bool isDir) in transformedChecked)
        {
            _batchChecked[path] = isDir;
        }

        BatchSelectionCount = _batchChecked.Count;

        // Plan 47 CB-46 (#1955): the row the keys came from
        // and the file the name box names follow too.
        KeysRowFollows(Transform);
        // Plan 47 CB-46 (46-18c): so do the dual pane's files,
        // for the publication's follow of a row picked before it lands.
        CarryThePaneRows(Transform);

        _historyIndex = Math.Clamp(_historyIndex, -1, _history.Count - 1);
        // Codex round 2: a failed settings write must not vanish under
        // the mutation's success sentence — the detail composes into
        // the FINAL status, so a restart-level pins/shortcuts
        // divergence is announced when it is created, not discovered
        // later.
        bool pinsPersisted = PersistPins();
        bool shortcutsPersisted = PersistShortcuts();
        if (!pinsPersisted || !shortcutsPersisted)
        {
            RecordStoredPathPersistFailure();
        }

        // Whether the file carries the rewrite is the operation's to weigh
        // once every transform it implies is in memory
        // (StoredPathsFollowed): a journaled rename waits in the journal
        // for the next write that lands or the retry's replay, and only a
        // rewrite no entry carries is #1230's divergence memory.
    }

    private void RaiseCommandStates()
    {
        foreach (ICommand command in new[]
        {
            ClearFilterCommand,
            AddTagCommand,
            RemoveTagCommand,
            CreateFolderCommand,
            CreateNoteCommand,
            CreateCanvasCommand,
            RenameCommand,
            DeleteCommand,
            CreateFolderNoteCommand,
            DeleteFolderNoteCommand,
            CopyWikilinkCommand,
            DuplicateCommand,
            CopyPathCommand,
            RevealCommand,
            MoveToCommand,
            PinCommand,
            UnpinCommand,
            UnpinAllCommand,
            AddShortcutCommand,
            RemoveShortcutCommand,
            UseVaultDefaultSortCommand,
            OpenCurrentCommand,
            OpenNewTabCommand,
            OpenSplitCommand,
            BatchMoveCommand,
            BatchTrashCommand,
            ClearRecentsCommand,
            HistoryBackCommand,
            HistoryForwardCommand,
        })
        {
            if (command is AsyncRelayCommand asynchronous) { asynchronous.RaiseCanExecuteChanged(); }
            else { ((RelayCommand)command).RaiseCanExecuteChanged(); }
        }


        ((AsyncRelayCommand)ImportCommand).RaiseCanExecuteChanged();
        ((RelayCommand)CancelImportCommand).RaiseCanExecuteChanged();
        ((RelayCommand)CancelTrashCommand).RaiseCanExecuteChanged();
        RaiseRefreshAvailabilityChanged();
    }
}
