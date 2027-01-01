// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Input;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using SlateWindows.Graph;
using SlateWindows.Reading;
using uniffi.slate_uniffi;

namespace SlateWindows;

internal enum WorkspaceOpenTarget
{
    CurrentTab,
    NewTab,
    SplitRight,
    SplitDown,
}

/// <summary>Where a request puts the keys at the workspace's edge.</summary>
internal enum WorkspaceFocusBoundary
{
    /// <summary>Ctrl+Alt+Left at the window's edge: the Files tree.</summary>
    Files,

    /// <summary>A command that shows a right-pane leaf and moves to it
    /// (Ctrl+R's review, Show History, the Connections and inspector
    /// routes): the keys go INTO the shown leaf — its own landing, else its
    /// first stop (W7-7 PR 4, #1247, R-5).</summary>
    RightPane,

    /// <summary>Ctrl+Alt+Right at the window's edge: arrival at the right
    /// pane by direction. Its stop is the rail's row unless the shown leaf
    /// owns a landing (the Connections anchor, the inspector's first stop)
    /// — Ctrl+Alt+Arrow's semantics are not a leaf reveal's (W7-6 §6,
    /// W7-7 §14).</summary>
    RightPaneEdge,
}

internal enum WorkspaceDirtyNavigationDecision
{
    Cancel,
    Save,
    Discard,
}

/// <summary>A right-pane leaf. DS-16: its icon is <paramref name="Glyph"/>, a Segoe
/// Fluent Icons character turned by <paramref name="GlyphTurn"/> degrees, or, for one
/// the font lacks, <paramref name="Drawing"/>, path markup on a 20 grid (DSD19).</summary>
internal sealed record WorkspaceLeafOption(
    string Id, string Title, string Glyph = "", double GlyphTurn = 0, string? Drawing = null);

internal abstract class BindableBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>What the tab did with a toggle request (adversarial
/// round 2): the legacy bool conflated "busy — refused, announced"
/// with "started", so review routing armed refresh state for
/// operations that never ran. Refused stays SILENT — the caller
/// owns that announcement (the reading-view precedent).</summary>
internal enum TabTaskToggle
{
    /// <summary>Not a saved markdown tab; nothing announced.</summary>
    Refused,

    /// <summary>An earlier toggle is still in flight; the refusal
    /// was announced here.</summary>
    RefusedBusy,

    /// <summary>The guarded toggle started; completion arrives as a
    /// whole-document refresh.</summary>
    Started,
}

/// <summary>
/// WB-9 (#1312, contract 40 R-9/R-10): one rescan reload of a tab in place
/// (<see cref="WorkspaceTabViewModel.ReplaceItemWithReadText"/>), begun just
/// before the reload and ended first in its <c>finally</c> — once, in the
/// reload's own dispatcher turn, whether the reload returned or threw. A
/// reading surface holding a landing for the tab carries it on the reload and
/// takes it back at the end. The end reaches it through this object, never
/// through a subscription the reload's rebind (or any unbind) could drop.
/// </summary>
internal sealed class ReadingReloadTransaction
{
    private List<Action>? _whenEnded = [];

    internal ReadingReloadTransaction(WorkspaceTabViewModel tab) => Tab = tab;

    /// <summary>The tab being reloaded.</summary>
    internal WorkspaceTabViewModel Tab { get; }

    /// <summary>Run <paramref name="continuation"/> when the reload ends — at
    /// once when it already has.</summary>
    internal void WhenEnded(Action continuation)
    {
        if (_whenEnded is not { } pending)
        {
            continuation();
            return;
        }

        pending.Add(continuation);
    }

    /// <summary>End the reload: each registration runs once, in order; a
    /// second end does nothing.</summary>
    internal void End()
    {
        if (_whenEnded is not { } pending)
        {
            return;
        }

        _whenEnded = null;
        foreach (Action continuation in pending)
        {
            continuation();
        }
    }
}

internal sealed partial class WorkspaceTabViewModel : BindableBase, IDisposable
{
    private readonly VaultSession _session;
    private readonly Action<WorkspaceTabViewModel, EditorDocumentSyncEvent?>? _documentChanged;
    private readonly Action<EditorNavigationRequest>? _navigate;
    private readonly Action<string>? _activateTag;
    private readonly Action<string>? _activateTagFromReading;
    private readonly Action<A11yEvent> _announce;
    private readonly bool _ownsEditorPreferences;
    private readonly bool _startInteractionBackgroundWork;
    private readonly Func<string, string, string, uint?> _anchorResolver;
    private readonly Func<EditorInteractionWorkerKind, Exception?>?
        _interactionBackgroundFaultForTests;
    private AvalonDocumentBufferSession? _editorSession;
    private EditorInteractionCoordinator? _editorInteractions;
    private string _text = string.Empty;
    private string? _contentHash;
    private bool _isDirty;
    private bool _isMissingFromDisk;
    private string _status = string.Empty;
    private int _editorCaretOffset;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private bool _disposed;
    // #1280: the epochs that retire an in-flight save's publication.
    // _itemEpoch moves when the tab is disposed or re-pointed at another
    // item; _saveEpoch moves then AND when the tab's file is renamed
    // (retarget) or deleted (invalidated) under the write.
    private int _saveEpoch;
    private int _itemEpoch;
    // #1280 (codex round 2a): the tab's queued save — admitted, not yet
    // started, joined by later requests — and its latest admitted save,
    // which a dirty-tab admission settles before it asks.
    private SaveBatch? _queuedSave;
    private Task<bool> _latestSave = Task.FromResult(true);
    // #1280 (codex round 4): the item epoch of the latest save that faulted
    // — past the D-10 outcomes, a step after adoption included — or -1. It
    // belongs to that item: a later successful save of it clears it, and an
    // item change leaves it behind.
    private int _faultedSaveItemEpoch = -1;
    private bool _taskToggleInFlight;
    private int _taskToggleGeneration;
    private int _anchorNavigationGeneration;
    private int _anchorNavigationPublishCountForTests;

    public WorkspaceTabViewModel(
        VaultSession session,
        WorkspaceTabState state,
        Action<WorkspaceTabViewModel, EditorDocumentSyncEvent?>? documentChanged = null,
        Action<EditorNavigationRequest>? navigate = null,
        Action<string>? activateTag = null,
        Action<string>? activateTagFromReading = null,
        Action<A11yEvent>? announce = null,
        EditorPreferencesViewModel? editorPreferences = null,
        bool? startInteractionBackgroundWork = null,
        Func<string, string, string, uint?>? anchorResolver = null,
        Func<EditorInteractionWorkerKind, Exception?>?
            interactionBackgroundFaultForTests = null,
        string? preloadedTextForRestore = null)
    {
        _preloadedText = preloadedTextForRestore;
        _session = session;
        _documentChanged = documentChanged;
        _navigate = navigate;
        _activateTag = activateTag;
        _activateTagFromReading = activateTagFromReading;
        _announce = announce ?? (_ => { });
        _ownsEditorPreferences = editorPreferences is null;
        // Unspecified = the host decides (#1129): background work
        // needs a UI thread to come back to, and only the dispatcher
        // context serializes publishes with this thread, so a headless
        // host runs the work inline. The workspace resolves the same
        // way and hands its answer down; a tab built directly (the
        // tab-level facts) resolves here. An EXPLICIT value is honored.
        _startInteractionBackgroundWork = startInteractionBackgroundWork
            ?? SlateWindows.Panels.PanelWorkScheduler.CurrentContextIsUiDispatcher();
        _anchorResolver = anchorResolver ?? SlateUniffiMethods.LinkAnchorByteOffset;
        _interactionBackgroundFaultForTests = interactionBackgroundFaultForTests;
        // W7-7 PR 3 (#1246, R-4; codex PR 3 round 5): the spoken state follows
        // every path that announces the dirty or missing state.
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(IsDirty) or nameof(IsMissingFromDisk))
            {
                OnPropertyChanged(nameof(SpokenState));
            }
        };
        EditorPreferences = editorPreferences ?? new EditorPreferencesViewModel(_announce);
        FindInNote = new FindInNoteViewModel(_announce);
        Id = state.Id;
        Item = state.Item;
        Mode = state.Mode;
        SyncFindInNoteMode();
        PropsCollapsed = state.PropsCollapsed;
        ActiveCanvasSurface = state.ActiveCanvasSurface;
        Load();
        _preloadedText = null;
        InitializeEditorSession();

        // A tab RESTORED with the persisted "reading" token must project
        // immediately: the projection previously started only from the
        // toggle path, so a session that ended in reading mode restored
        // as an empty surface ("Reading view document blank" — the
        // 2026-07-27 manual pass) with no keyboard route out but closing
        // the tab.
        if (IsReadingMode && IsMarkdown)
        {
            Reading = CreateReading();
            if (_startInteractionBackgroundWork)
            {
                Reading.Activate();
            }
            else
            {
                Reading.Refresh();
            }
        }
    }

    /// <summary>Test seam (W7-7 PR 7, codex PR 7 round 4 finding 3): the
    /// Reading model the mode toggle (WB-20) or an in-place replace
    /// creates, before it projects. (The restore's is created in the
    /// constructor, before a fact can set this.)</summary>
    internal Action<ReadingContentViewModel>? ReadingCreatedForTests { get; set; }

    internal int AnchorNavigationPublishCountForTests =>
        Volatile.Read(ref _anchorNavigationPublishCountForTests);

    public Guid Id { get; }
    public WorkspaceItemState Item { get; private set; }
    public string? Mode { get; private set; }
    public bool? PropsCollapsed { get; private set; }
    /// <summary>W6-1 PR A (contract A15): the persisted surface token,
    /// `"table" | "visual"` with outline written as ABSENT. The surface
    /// switcher drives it through
    /// <see cref="SetActiveCanvasSurface"/>.</summary>
    public string? ActiveCanvasSurface { get; private set; }
    public string Title => Item.Title;
    public TextDocument? EditorDocument => _editorSession?.Document;
    public AvalonDocumentBufferSession? EditorSession => _editorSession;
    public EditorInteractionCoordinator? EditorInteractions => _editorInteractions;
    internal string? SavedContentHash => _contentHash;

    /// <summary>WB-29 §3: the identity of the file version
    /// <see cref="SavedContentHash"/> describes, from the one core read or
    /// save that gave the hash (never a separate lookup, so a file replaced
    /// between the two cannot lend the baseline its identity). Null where
    /// core has none. Every hot-exit entry carries it.</summary>
    internal string? FileIdentity { get; private set; }

    /// <summary>WB-29 §5: this baseline came from a hot-exit entry, so its
    /// identity is enforced on the next save, through every copy of the
    /// buffer, until a save lands.</summary>
    internal bool EnforcesFileIdentity { get; private set; }

    private long _contentGeneration;

    /// <summary>W7-7 PR 7 (#1252, R-9): a monotonic generation of what this
    /// tab shows — bumped by every item replacement (a transient tab reused
    /// in place included), every text change, every baseline or dirty-state
    /// change and every missing or staleness mark. A rescan's worker read
    /// captures it with the tab; the reload applies only if it is
    /// unchanged in the dispatcher turn of the apply.</summary>
    internal long ContentGeneration => _contentGeneration;

    private void BumpContentGeneration()
    {
        _contentGeneration++;
        HotExitChanged?.Invoke(this);
    }

    /// <summary>WB-29 §3 (O7): the writer hears every change that can move
    /// this tab's snapshot, and re-evaluates after the mutation returned.</summary>
    internal Action<WorkspaceTabViewModel>? HotExitChanged { get; set; }

    private string? _recoveryEntryId;

    /// <summary>WB-29 §2: the id every claim, write and retirement of this
    /// tab uses, exactly as stored: its own id, or a restored entry's that
    /// this host never wrote.</summary>
    internal string RecoveryEntryId
    {
        get => _recoveryEntryId ?? Id.ToString("D");
        set => _recoveryEntryId = value;
    }

    /// <summary>WB-29 §5: this tab takes a hot-exit entry's text, dirty, with
    /// the entry's baseline when the entry's note is still the file at the
    /// path. Nothing is read from disk for it.</summary>
    internal void AdoptHotExitEntry(
        string text,
        string? baselineHash,
        string? baselineFileIdentity,
        bool externallyStale)
    {
        // The editor's own baseline stays what it loaded, so undoing back to
        // it is clean; the entry's hash is what the first save checks.
        Text = text;
        _contentHash = baselineHash;
        FileIdentity = baselineFileIdentity;
        EnforcesFileIdentity = baselineHash is not null && baselineFileIdentity is not null;
        IsExternallyStale = externallyStale;
        // A kept entry is unsaved even when its text is what the tab loaded
        // (codex PR 2 rounds 1 and 2): an emptied note now gone, a stale
        // entry the file has caught up with. The session says so itself;
        // nothing enters the document or its undo history.
        if (_editorSession is { } session)
        {
            if (session.IsAtSavedBaseline)
            {
                session.MarkRestoredUnsaved();
            }
            IsDirty = !session.IsAtSavedBaseline;
        }
        else
        {
            IsDirty = true;
        }
        BumpContentGeneration();
    }
    internal string? LoadFailure { get; private set; }

    /// <summary>#1266: the event a failed load renders in the tab's status
    /// line — core's <c>FileReopenFailed</c>, its detail core's — for the
    /// command that opened the tab to speak, once. The load never speaks
    /// it: it also runs on the reopen (which speaks its own), the startup
    /// restore, the same-item reloads and the rescan's re-seat.</summary>
    internal A11yEvent? LoadFailureEvent { get; private set; }

    /// <summary>Whether an open has spoken this load's failure.</summary>
    private bool _loadFailureSpoken;

    /// <summary>#1266: the failed load's event, for the first explicit open
    /// that lands on this tab; null after. A later open of the same tab,
    /// not reloaded, repeats nothing — and speaks nothing stale when the
    /// note has since been created (a ghost's tab, then its create).</summary>
    internal A11yEvent? TakeUnspokenLoadFailure()
    {
        if (LoadFailureEvent is not { } failed || _loadFailureSpoken)
        {
            return null;
        }

        _loadFailureSpoken = true;
        return failed;
    }
    public EditorPreferencesViewModel EditorPreferences { get; }

    /// <summary>WB-22 (#1112): this tab's find bar.</summary>
    public FindInNoteViewModel FindInNote { get; }

    /// <summary>WB-21b (#1526): the one place a Reading model is made — the
    /// restored-reading branch, the toggle and the in-place replacement all
    /// call it — so every route's first projection speaks the reader's code
    /// preamble verbosity, read live from this tab's preferences.</summary>
    private ReadingContentViewModel CreateReading() =>
        new(
            _session,
            this,
            _announce,
            synchronousForTests: !_startInteractionBackgroundWork,
            codePreambleVerbosity: () => EditorPreferences.CurrentCodePreambleVerbosity);

    public string EditorAutomationName =>
        $"{System.IO.Path.GetFileName(Path)} editor";
    public string Path => Item.Path;

    public bool IsMarkdown => Item.Kind == WorkspaceItemKind.Markdown;

    /// <summary>DS-8: the tab strip's icon for what the tab holds. The design has no canvas
    /// icon, so that one's ours; it names nothing, because the title does.</summary>
    public string KindGlyph => Item.Kind switch
    {
        WorkspaceItemKind.Canvas => "\uECA5",
        WorkspaceItemKind.Base => "\uE8A9",
        WorkspaceItemKind.SavedQuery => "\uE71C",
        WorkspaceItemKind.Dashboard => "\uE9D2",
        WorkspaceItemKind.Graph => "\uE9E9",
        _ => "\uE8A5",
    };

    /// <summary>The persisted `"reading"` token (schema v1, G17).</summary>
    public bool IsReadingMode => string.Equals(Mode, "reading", StringComparison.Ordinal);
    public bool IsEditorVisible => IsMarkdown && !IsReadingMode;
    public bool IsReadingVisible => IsMarkdown && IsReadingMode;

    /// <summary>Created on first entry into reading mode; null before.</summary>
    public ReadingContentViewModel? Reading { get; private set; }

    /// <summary>Reading-surface navigation routes through the SAME seam
    /// the editor uses — one navigation path.</summary>
    internal void NavigateFromReading(EditorNavigationRequest request) =>
        _navigate?.Invoke(request);

    /// <summary>There are TWO tag paths since W5-2 (divergence SD-4,
    /// <c>29_search_overlay_contracts.md</c>): a reading-view tag opens
    /// the tag-scoped search overlay — mac parity,
    /// <c>ReadingLinkRouter.swift:243-258</c> — while an editor tag
    /// keeps the sidebar filter, because mac's editor renders tags as
    /// unclickable plain text and the editor path is a Windows-only
    /// affordance with no mac twin to converge on.</summary>
    internal void ActivateTagFromReading(string tag) =>
        _activateTagFromReading?.Invoke(tag);

    /// <summary>
    /// `slate.editor.toggleViewMode` (Ctrl+Shift+E, mac ⇧⌘E — W3-1
    /// #728): flip the persisted per-tab mode and (de)activate the
    /// reading projection. The reading VM is created lazily and kept
    /// across toggles so flipping back is a cache hit, not a re-parse
    /// (§10.1 memoization).
    /// </summary>
    public void ToggleViewMode()
    {
        if (!IsMarkdown)
        {
            return;
        }
        if (IsReadingMode)
        {
            Mode = null;
            // Plan 47 CB-46 (#1999, Codex round 2): the reader left reading
            // mode, so a switch's ask for the 2,000-block notice goes; a
            // projection still in flight lands in the editor without a word.
            Reading?.WithdrawNoticeRequest();
            Reading?.Deactivate();
        }
        else
        {
            Mode = "reading";
            if (Reading is null)
            {
                Reading = CreateReading();
                ReadingCreatedForTests?.Invoke(Reading);
                OnPropertyChanged(nameof(Reading));
            }
            if (_startInteractionBackgroundWork)
            {
                Reading.Activate();
            }
            else
            {
                Reading.Refresh();
            }
        }
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(IsReadingMode));
        OnPropertyChanged(nameof(IsEditorVisible));
        OnPropertyChanged(nameof(IsReadingVisible));
        _editorInteractions?.EditorSurfaceChanged();
        // WB-22 (#1112): an open find bar stays open across the switch and
        // moves to the other surface, keeping its query and options.
        SyncFindInNoteMode();
    }

    /// <summary>The find bar searches the surface the tab shows.</summary>
    private void SyncFindInNoteMode() =>
        FindInNote.Mode = IsReadingMode ? FindInNoteMode.Reading : FindInNoteMode.Editor;
    public bool IsBase => Item.Kind == WorkspaceItemKind.Base;

    public bool IsSavedQueryTab => Item.Kind == WorkspaceItemKind.SavedQuery;

    public bool IsDashboardTab => Item.Kind == WorkspaceItemKind.Dashboard;

    /// <summary>W4-6 (#738): the shared per-source Bases document —
    /// attached by the workspace registry at tab creation (contract
    /// C3). Null on every other tab kind, and on Base tabs only
    /// between construction and attach.</summary>
    public Bases.BaseDocumentViewModel? Base { get; private set; }

    internal void AttachBaseDocument(Bases.BaseDocumentViewModel document)
    {
        Base = document;
        OnPropertyChanged(nameof(Base));
    }

    /// <summary>The dashboard tab's document (contract C12), attached
    /// by the same registry funnel as Base.</summary>
    public Bases.DashboardViewModel? Dashboard { get; private set; }

    internal void AttachDashboard(Bases.DashboardViewModel document)
    {
        Dashboard = document;
        OnPropertyChanged(nameof(Dashboard));
    }

    public bool IsDashboardVisible => IsDashboardTab;

    public bool IsBaseVisible => IsBase || IsSavedQueryTab;

    public bool IsCanvas => Item.Kind == WorkspaceItemKind.Canvas;

    /// <summary>W6-1 PR A (#745, contract A1): the shared per-path
    /// canvas document — attached by the workspace registry at tab
    /// creation through the ONE attach funnel. Null on every other tab
    /// kind, and on canvas tabs only between construction and
    /// attach.</summary>
    public Canvas.CanvasDocumentViewModel? Canvas { get; private set; }

    internal void AttachCanvasDocument(Canvas.CanvasDocumentViewModel document)
    {
        Canvas = document;
        if (ActiveCanvasSurface is "table" or "visual")
        {
            // The restored token seats the shared selection's surface
            // so a reopened tab lands where it left (contract A15).
            document.Selection.ActiveSurface = ActiveCanvasSurface == "table"
                ? uniffi.slate_uniffi.CanvasSurfaceKind.Table
                : uniffi.slate_uniffi.CanvasSurfaceKind.Visual;
        }
        OnPropertyChanged(nameof(Canvas));
    }

    /// <summary>Contract A15: outline persists as ABSENT (null), the
    /// mac sparse-map shape — the writer only ever emits the two
    /// non-outline tokens.</summary>
    internal void SetActiveCanvasSurface(string? surface)
    {
        ActiveCanvasSurface = surface is "table" or "visual" ? surface : null;
        OnPropertyChanged(nameof(ActiveCanvasSurface));
    }

    public bool IsCanvasVisible => IsCanvas;

    public bool IsGraph => Item.Kind == WorkspaceItemKind.Graph;

    /// <summary>W6-2 PR A (#746, contract A-1): the ONE graph document,
    /// seated by the attach funnel on every graph tab; null on every
    /// other tab kind.</summary>
    public Graph.GraphDocumentViewModel? Graph { get; private set; }

    internal void AttachGraphDocument(Graph.GraphDocumentViewModel document)
    {
        Graph = document;
        OnPropertyChanged(nameof(Graph));
    }

    public bool IsGraphVisible => IsGraph;

    /// <summary>W6-2 PR A: the placeholder retired for Graph — every kind
    /// with a surface is off this list.</summary>
    public bool IsPlaceholder =>
        !IsMarkdown && !IsBase && !IsSavedQueryTab && !IsDashboardTab && !IsCanvas && !IsGraph;
    public string KindLabel => Item.Kind switch
    {
        WorkspaceItemKind.Canvas => "Canvas",
        WorkspaceItemKind.Base => "Base",
        WorkspaceItemKind.SavedQuery => "Saved query",
        WorkspaceItemKind.Dashboard => "Dashboard",
        WorkspaceItemKind.Graph => "Graph",
        _ => "Note",
    };
    public string PlaceholderText =>
        $"{KindLabel} is docked in this workspace. Its full surface ships in its owning milestone.";

    public int EditorCaretOffset
    {
        get => _editorCaretOffset;
        set => SetField(
            ref _editorCaretOffset,
            Math.Clamp(value, 0, EditorDocument?.TextLength ?? 0));
    }

    public string Text
    {
        get => _editorSession?.Document.Text ?? _text;
        set
        {
            if (_editorSession is null)
            {
                ApplyEditorText(value);
                return;
            }

            _editorSession.ReplaceAll(value);
        }
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (SetField(ref _isDirty, value))
            {
                BumpContentGeneration();
                OnPropertyChanged(nameof(DirtyMarker));
                if (value)
                {
                    // The first dirty transition ends a transient tab for
                    // good: saved or undone back to clean later, it is kept.
                    IsTransient = false;
                }
            }
        }
    }

    public string DirtyMarker => IsDirty ? " •" : string.Empty;

    /// <summary>W7-7 (R-2, codex PR 2 round 4; spec review round 21): the
    /// group's transient tab — VS Code's preview tab — which a Files
    /// selection shows its note in and the next selection replaces. The flag
    /// clears permanently on the tab's first dirty transition (its own edit,
    /// or a peer's unsaved state it takes on), on an explicit open into the
    /// tab and on "open in a new tab"; nothing sets it again, and a restored
    /// tab is never transient. The selection never reads IsDirty.</summary>
    public bool IsTransient
    {
        get => _isTransient;
        internal set => SetField(ref _isTransient, value);
    }

    private bool _isTransient;

    public bool IsMissingFromDisk
    {
        get => _isMissingFromDisk;
        private set
        {
            if (SetField(ref _isMissingFromDisk, value))
            {
                BumpContentGeneration();
            }
        }
    }

    /// <summary>W7-7 PR 3 (#1246, R-4; codex PR 3 round 5): what the reader
    /// hears after the tab's name — its unsaved and missing states, "" for
    /// none. It is an INPUT to the tab strip's sibling rule (SiblingNames'
    /// StatePath: the rule joins it with ", " and checks the joined name),
    /// never appended after it: a dirty "draft" and a clean "draft, unsaved
    /// changes" would otherwise both read "draft, unsaved changes".</summary>
    public string SpokenState => (IsDirty, IsMissingFromDisk) switch
    {
        (false, false) => string.Empty,
        (true, false) => "unsaved changes",
        (false, true) => "missing from disk",
        (true, true) => "missing from disk, unsaved changes",
    };

    public string Status
    {
        get => _status;
        private set => SetField(ref _status, value);
    }

    public WorkspaceTabState Snapshot() =>
        // Sparse per-tab expansion (W4-4): collapsed persists as true,
        // expanded as absent; a header never materialized this session
        // keeps the restored value.
        new(
            Id,
            Item,
            Mode,
            Properties is { } properties
                ? (properties.IsExpanded ? null : true)
                : PropsCollapsed,
            ActiveCanvasSurface);

    /// <summary>CB-38c test seam (E14): runs where a reload hands an open
    /// popover to the tab's new coordinator; throwing here is a carry that
    /// fails.</summary>
    internal Action? PopoverCarryFaultForTests { get; set; }

    public void ReplaceItem(WorkspaceItemState item)
    {
        // W7-7 PR 7 (#1252, R-9; codex's final merge-delta check, note 2;
        // contract 38 D-10): a faulted save belongs to its item — only a
        // later successful save of the item, or an actual item change,
        // leaves it behind. A same-item replace (a rescan's reload of a note
        // changed outside Slate, a re-seat, a restore's reload) is neither:
        // the fault moves to the new document with the item, and every gate
        // still refuses.
        bool carriesFault = LastSaveFaulted && item == Item;
        // Plan 47 CB-38c (Design 3): the rescan's same-item reload and a
        // missing tab's re-seat carry an open popover the keys are in to the
        // new coordinator, which has it before the host sees that coordinator.
        EditorInteractionCoordinator.PopoverCarry? popoverCarry =
            (_reloadingForRescan || _reseatingInPlace) && item == Item ? _editorInteractions?.CarryForReload() : null;
        // WB-22 (#1112): the find bar belongs to the note it searched; an
        // in-place change of item (navigation, a Base or canvas opened here)
        // closes it without moving focus. A same-item reload keeps it open
        // and re-attaches to the reloaded document.
        if (item != Item)
        {
            FindInNote.CloseForModeSwitch();
            // Plan 47 CB-26 (the owner's answer 7, R24): a callout's fold
            // belongs to the note it was made in; a same-item reload keeps it.
            ClearCalloutFolds();
        }
        else if (_isMissingFromDisk || _retargetedWhileMissing)
        {
            // Plan 47 CB-46 46-73 (#1955): a re-seat of a missing tab keeps
            // the folds and the callouts last shown, as a same-item reload
            // does, but the note at the path may be another one now (46-90,
            // below), so the first match after it pairs only callouts of the
            // same type, marker and title.
            MatchCalloutsExactlyNext();
        }
        // Plan 47 CB-46 PR 46-90 (#2248): a same-item reload keeps the
        // reader's place in the note for the tab's next reading model, as it
        // keeps the note's folds. An in-place change of item keeps none, and
        // nor does a re-seat of a missing tab (ReseatInPlace, or a rescan's,
        // which may respell the path first): the note at the path now may be
        // another one.
        ReadingContentViewModel? replacedReading =
            item == Item && !_isMissingFromDisk && !_retargetedWhileMissing ? Reading : null;
        BumpContentGeneration();
        _saveEpoch++;
        _itemEpoch++;
        if (carriesFault)
        {
            _faultedSaveItemEpoch = _itemEpoch;
        }
        _taskToggleGeneration++;
        _taskToggleInFlight = false;
        _editorInteractions?.Dispose();
        Reading?.Dispose();
        _editorInteractions = null;
        _editorSession?.Dispose();
        _editorSession = null;
        Item = item;
        if (!IsMarkdown)
        {
            RetireProperties();
        }

        _text = string.Empty;
        _contentHash = null;
        FileIdentity = null;
        EnforcesFileIdentity = false;
        // Navigation reuses the tab IN PLACE, so the previous item's
        // Bases/dashboard documents must not survive the replacement
        // (red team round 1: base B's title over base A's rows). The
        // caller re-attaches through AttachTabDocumentsIfNeeded and
        // releases the orphaned documents.
        Base = null;
        Dashboard = null;
        Canvas = null;
        // W6-2 PR A (contract A-9; the post-implementation pass's IPA-1):
        // a note opened INTO the graph's tab replaces the graph — the
        // document leaves the tab here and the release sweep retires it.
        Graph = null;
        OnPropertyChanged(nameof(Base));
        OnPropertyChanged(nameof(Dashboard));
        OnPropertyChanged(nameof(Canvas));
        OnPropertyChanged(nameof(Graph));
        // The staleness verdict belongs to the PREVIOUS note
        // (adversarial round 10): a reused current tab must not make
        // the replacement note inherit it — every identity guard
        // would falsely refuse the fresh rows.
        IsExternallyStale = false;
        _isDirty = false;
        _status = string.Empty;
        _isMissingFromDisk = false;
        _retargetedWhileMissing = false;
        _editorCaretOffset = 0;
        NotifyItemChanged();
        Load();
        InitializeEditorSession();
        if (popoverCarry is not null)
        {
            try
            {
                PopoverCarryFaultForTests?.Invoke();
                _editorInteractions?.AdoptCarriedPopover(popoverCarry);
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                // CB-38c (D22, E14): a carry that fails is dropped and the
                // popover closed, as a reload without a carry leaves it, so no
                // half-adopted popover stays open and the tab's notifications
                // below still run. The failure is logged by its type alone.
                HostLog.Write(HostDiagnosticEvent.EditorPopoverCarryFailed, exception);
                _editorInteractions?.CloseTransientUi();
            }
        }

        // Navigation replaces the tab's item IN PLACE; a reading-mode tab
        // must re-project or the surface keeps showing the previous
        // note under the new title (measured 2026-07-27: activating
        // [[Target Note]] retitled the tab but kept reading the old
        // document — the disposed VM's last projection).
        Reading = null;
        if (IsReadingMode && IsMarkdown)
        {
            Reading = CreateReading();
            Reading.KeepPlaceOf(replacedReading);
            ReadingCreatedForTests?.Invoke(Reading);
            if (_reloadingForRescan)
            {
                RescanReadingPublication = Reading.ActivateForRescanAsync(
                    _rescanReload,
                    attachObserver: _startInteractionBackgroundWork);
            }
            else if (_startInteractionBackgroundWork)
            {
                Reading.Activate();
            }
            else
            {
                Reading.Refresh();
            }
        }
        OnPropertyChanged(nameof(Reading));
        OnPropertyChanged(nameof(IsReadingMode));
        OnPropertyChanged(nameof(IsEditorVisible));
        OnPropertyChanged(nameof(IsReadingVisible));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(EditorDocument));
        OnPropertyChanged(nameof(EditorSession));
        OnPropertyChanged(nameof(EditorInteractions));
        OnPropertyChanged(nameof(EditorCaretOffset));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(DirtyMarker));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsMissingFromDisk));
    }

    /// <summary>WB-2 (#1322; contract 38 D-10): a same-item reload that an
    /// admitted operation makes — a History restore's, a template's — while
    /// the file's chain is reserved for it. A save of this tab requested
    /// meanwhile can only be queued behind the operation, never writing, so
    /// the queued save is the whole of what the reload must not retire: it is
    /// re-stamped to the new item epoch, and then starts against the reloaded
    /// document (clean, it publishes NoteSaved with no write; edited after the
    /// reload, it writes on the reloaded hash). A bare
    /// <see cref="ReplaceItem"/> would retire it silently in
    /// <c>StartSave</c>'s epoch check.</summary>
    internal void ReloadKeepingQueuedSave()
    {
        SaveBatch? queued = _queuedSave is { } batch && batch.ItemEpoch == _itemEpoch
            ? batch
            : null;
        ReplaceItem(Item);
        queued?.Rebase(_itemEpoch);
    }

    public void RetargetPath(string path)
    {
        // #1280: an in-flight save wrote the OLD path; it must not speak or
        // set status for the renamed tab (codex round 1).
        _saveEpoch++;
        Item = Item with { Path = path };
        _editorInteractions?.InvalidateExternalState();
        // Plan 47 CB-46 PR 46-90 (#2248): a missing tab's respelled path
        // keeps no reading place at the tab's next replace. A re-seat that
        // reloads the tab respells it first, and that reload follows at once.
        // A re-seat that keeps the tab's buffer (KeepsBufferOnReseat) respells
        // it and reloads nothing, so the flag waits for whatever same-item
        // reload comes later: nothing vouches that the file at the new
        // spelling is the note the place was taken in.
        _retargetedWhileMissing = _isMissingFromDisk;
        IsMissingFromDisk = false;
        Status = string.Empty;
        // #1266: the failure named the old file; the status line is cleared too.
        LoadFailure = null;
        LoadFailureEvent = null;
        NotifyItemChanged();
        HotExitChanged?.Invoke(this);
    }

    /// <summary>W7-7 PR 7 (#1252, R-9; codex's final merge-delta check,
    /// finding 1): the tab's file is back under the spelling the tab names
    /// while a save is admitted for it — the save's own create, say. The tab
    /// stops reporting the file missing and keeps its buffer, its document
    /// and its epochs, so the save still publishes to it (contract 38 D-10):
    /// no replace, and no epoch change that would retire the publication.</summary>
    internal void MarkBackOnDisk()
    {
        IsMissingFromDisk = false;
        Status = string.Empty;
    }

    /// <summary>Registry-item rename (saved queries, dashboards): the
    /// tab keeps its identity (Id) and retitles.</summary>
    public void RetargetName(string name)
    {
        Item = Item with { Name = name };
        NotifyItemChanged();
    }

    public void InvalidatePath()
    {
        // #1280: the file is gone under an in-flight save — its outcome
        // must not overwrite the missing-file status (codex round 1).
        _saveEpoch++;
        IsMissingFromDisk = true;
        Status = $"{Path} no longer exists on disk. Unsaved editor content is preserved.";
        _documentChanged?.Invoke(this, null);
        HotExitChanged?.Invoke(this);
    }

    public void InvalidateExternalState() =>
        _editorInteractions?.InvalidateExternalState();
    public void MirrorDocumentStateFrom(
        WorkspaceTabViewModel source,
        bool reconstructUndoHistory = true)
    {
        if (!IsMarkdown || !source.IsMarkdown || ReferenceEquals(this, source))
        {
            return;
        }

        BumpContentGeneration();
        _text = source._text;
        _contentHash = source._contentHash;
        FileIdentity = source.FileIdentity;
        EnforcesFileIdentity = source.EnforcesFileIdentity;
        IsExternallyStale = source.IsExternallyStale;
        // WB-10 (codex round 3): with the hash it was marked against, so a
        // duplicate follows another session's rename as its source does.
        _staleAgainstHash = source._staleAgainstHash;
        _isDirty = source._isDirty;
        if (_isDirty)
        {
            IsTransient = false;
        }

        _isMissingFromDisk = source._isMissingFromDisk;
        _status = source._status;
        // #1266: the peer's load state comes with its text and status.
        LoadFailure = source.LoadFailure;
        LoadFailureEvent = source.LoadFailureEvent;
        _loadFailureSpoken = false;
        AvalonDocumentBufferSession? sourceSession = source._editorSession;
        if (_editorSession is not null && sourceSession is not null)
        {
            if (source._tookAnotherWritersBytes)
            {
                // Plan 47 CB-9b (Design 0): the source took another
                // writer's bytes with no undo step back across them, and so
                // does this peer, keeping its own caret's line.
                TakeAnotherWritersBytes(source.Text);
            }
            else
            {
                _editorSession.SynchronizeFromPeer(
                    source.Text,
                    sourceSession.SavedBaseline,
                    reconstructUndoHistory);
            }
        }
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(DirtyMarker));
        OnPropertyChanged(nameof(IsMissingFromDisk));
        OnPropertyChanged(nameof(Status));
    }

    public void ApplyPeerDocumentEvent(
        WorkspaceTabViewModel source,
        EditorDocumentSyncEvent syncEvent)
    {
        if (!IsMarkdown || !source.IsMarkdown || ReferenceEquals(this, source))
        {
            return;
        }

        AvalonDocumentBufferSession session = _editorSession
            ?? throw new InvalidOperationException("A Markdown tab has no editor session.");
        BumpContentGeneration();
        switch (syncEvent)
        {
            case EditorDocumentUpdateStarted:
                session.BeginPeerUpdate();
                break;
            case EditorDocumentChange change:
                session.ApplyPeerEdit(change);
                OnPropertyChanged(nameof(Text));
                break;
            case EditorDocumentUpdateFinished:
                session.EndPeerUpdate();
                _contentHash = source._contentHash;
                FileIdentity = source.FileIdentity;
                EnforcesFileIdentity = source.EnforcesFileIdentity;
                _isDirty = source._isDirty;
                if (_isDirty)
                {
                    IsTransient = false;
                }

                _isMissingFromDisk = source._isMissingFromDisk;
                _status = source._status;
                if (!_isDirty)
                {
                    AvalonDocumentBufferSession sourceSession = source._editorSession
                        ?? throw new InvalidOperationException("A Markdown source tab has no editor session.");
                    session.MarkSaved(sourceSession.SavedBaseline);
                }

                OnPropertyChanged(nameof(IsDirty));
                OnPropertyChanged(nameof(DirtyMarker));
                OnPropertyChanged(nameof(IsMissingFromDisk));
                OnPropertyChanged(nameof(Status));
                HotExitChanged?.Invoke(this);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(syncEvent));
        }
    }

    /// <summary>Save the note and report whether it is saved (#1280). The
    /// core write runs on a worker; this caller — Save All, save-before-close
    /// and the dirty-navigation gate, each of which decides on the answer —
    /// waits in a nested dispatcher frame, so the dispatcher keeps pumping
    /// input, focus, the inline status and every notification while the file
    /// and index work runs. Anything may run inside that frame: every caller
    /// re-reads what it acts on after this returns (the pumped-wait
    /// invariant, contract 38 D-10). The explicit Save command never waits
    /// here: it requests the save and returns (<see cref="SaveAsync"/>).</summary>
    public bool Save() => PumpedWait.Result(_dispatcher, SaveAsync());

    /// <summary>
    /// Request a save (#1280). Saves are serialized through the workspace's
    /// coordinator — per tab and per file, across peer tabs — and COALESCED
    /// per tab (codex round 2a): at most one save is writing and one is
    /// queued, and a request made while one is queued joins it. The queued
    /// save captures the editor's state when it STARTS, so a joined request
    /// is served by a write that includes everything typed before it began;
    /// every joined request's <paramref name="onSaved"/> runs on that one
    /// publication, which confirms it with one NoteSaved when any joined
    /// request asked it to <paramref name="announce"/>. A request is for the
    /// item the tab shows when it is made: a queued save whose tab was
    /// re-pointed at another item before it started (a Files selection
    /// replacing a transient tab) is retired silently, and a later request
    /// queues its own save instead of joining it.
    /// </summary>
    internal Task<bool> SaveAsync(Action? onSaved = null, bool announce = false)
    {
        _dispatcher.VerifyAccess();
        if (_queuedSave is { } queued && queued.ItemEpoch == _itemEpoch)
        {
            queued.Join(onSaved, announce);
            return queued.Completion;
        }

        var batch = new SaveBatch(onSaved, announce, _itemEpoch);
        _queuedSave = batch;
        Task<bool> completion = Saves.Enqueue(
            WorkspaceSaveCoordinator.KeysFor(Id, IsMarkdown ? Path : null),
            ticket =>
            {
                if (ReferenceEquals(_queuedSave, batch))
                {
                    _queuedSave = null;
                }
                try
                {
                    StartSave(batch, ticket);
                }
                catch (Exception)
                {
                    // The coordinator fails the ticket (and logs it once).
                    RecordSaveFault(batch.ItemEpoch);
                    throw;
                }
            });
        if (completion.IsCompleted && ReferenceEquals(_queuedSave, batch))
        {
            // Refused before it could start (a closed coordinator).
            _queuedSave = null;
        }
        batch.Completion = completion;
        _latestSave = completion;
        return completion;
    }

    /// <summary>True while a save this tab admitted has not published.</summary>
    internal bool HasPendingSaves => !_latestSave.IsCompleted;

    /// <summary>True when the latest save of the item the tab shows faulted
    /// (#1280, codex round 4) — a fault after its write was adopted
    /// included, which leaves the tab clean. A gate that would pass a clean
    /// tab without asking fails closed on it: the note is not saved in the
    /// D-10 sense. A later successful save of the item clears it.</summary>
    internal bool LastSaveFaulted => !_disposed && _faultedSaveItemEpoch == _itemEpoch;

    private void RecordSaveFault(int itemEpoch) => _faultedSaveItemEpoch = itemEpoch;

    private void ClearSaveFault(int itemEpoch)
    {
        if (_faultedSaveItemEpoch == itemEpoch)
        {
            _faultedSaveItemEpoch = -1;
        }
    }

    /// <summary>Pump until every save this tab admitted — one admitted
    /// meanwhile included — has published (#1280, codex round 2a): a dirty
    /// tab's admission settles the tab's own saves before it asks, and again
    /// before it accepts Discard, so no admitted write lands after the user
    /// chose to discard. False only when the dispatcher shut down.</summary>
    internal bool SettleSaves()
    {
        _dispatcher.VerifyAccess();
        while (!_latestSave.IsCompleted)
        {
            if (!PumpedWait.Until(_dispatcher, _latestSave))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>One queued save and every request that joined it, for the
    /// item the tab showed when the first of them was made.</summary>
    private sealed class SaveBatch(Action? onSaved, bool announce, int itemEpoch)
    {
        private readonly List<Action> _onSaved = onSaved is null ? [] : [onSaved];

        internal int ItemEpoch { get; private set; } = itemEpoch;

        /// <summary>WB-2: the tab reloaded the same item under an admitted
        /// operation (<see cref="ReloadKeepingQueuedSave"/>); this queued
        /// save is for the reloaded document.</summary>
        internal void Rebase(int itemEpoch) => ItemEpoch = itemEpoch;

        internal bool Announce { get; private set; } = announce;

        internal Task<bool> Completion { get; set; } = Task.FromResult(false);

        internal IReadOnlyList<Action> OnSaved => _onSaved;

        internal void Join(Action? onSaved, bool announce)
        {
            if (onSaved is not null)
            {
                _onSaved.Add(onSaved);
            }
            Announce |= announce;
        }
    }

    /// <summary>The workspace's save coordinator; a tab built on its own
    /// (a tab-level fact) gets a private one.</summary>
    internal WorkspaceSaveCoordinator? SaveCoordinator { get; set; }

    private WorkspaceSaveCoordinator Saves =>
        SaveCoordinator ??= new WorkspaceSaveCoordinator(_dispatcher);

    /// <summary>#1280 test seam: runs on the save worker, before the core
    /// write — a test parks it there.</summary>
    internal Action? SaveWriteHookForTests { get; set; }

    /// <summary>#1280 test seam: runs on the save worker AFTER the core write
    /// landed, before its publication is queued — a test parks a landed
    /// write there.</summary>
    internal Action? SaveWrittenHookForTests { get; set; }

    /// <summary>Plan 47 CB-46 (#1955, red team F4) test seam: runs on the save
    /// worker after a write that landed and was not indexed, before the read
    /// of the written file's identity; a fact changes the file there.</summary>
    internal Action? SaveIdentityReadHookForTests { get; set; }

    /// <summary>#1280 test seam: runs on the dispatcher right after a landed
    /// write became the tab's baseline, before the rest of its publication —
    /// a fact throws here to fault a save whose tab is already clean.</summary>
    internal Action? SaveAdoptedHookForTests { get; set; }

    /// <summary>True once the tab is disposed — a pumped caller re-reads
    /// it after its frame.</summary>
    internal bool IsDisposed => _disposed;

    /// <summary>The editor's edit revision: a discard approval is pinned
    /// to it, so an edit typed after the approval is asked about again
    /// (#1280). -1 for a tab without an editor session.</summary>
    internal long EditRevision => _editorSession?.Revision ?? -1;

    /// <summary>The document the tab shows (#1280): it moves when the tab is
    /// re-pointed at another item or disposed, never when its file is
    /// renamed — a rename keeps the document and its edits. A prompt's
    /// answer is pinned to it and the edit revision.</summary>
    internal int ItemIdentity => _itemEpoch;

    /// <summary>The dispatcher half before the write: the snapshot, the
    /// integrity refusal and the repair lease; then the worker.</summary>
    private void StartSave(SaveBatch batch, WorkspaceSaveCoordinator.SaveTicket ticket)
    {
        // Disposed, or re-pointed at another item while the save waited its
        // turn: nothing of what was requested is here to save, and the
        // publication speaks only to the item it was requested for.
        if (_disposed || batch.ItemEpoch != _itemEpoch)
        {
            ticket.Complete(false);
            return;
        }
        if (!IsMarkdown || !IsDirty)
        {
            PublishSaved(batch.Announce, batch.OnSaved, Path);
            ClearSaveFault(batch.ItemEpoch);
            ticket.Complete(true);
            return;
        }

        EditorSaveSnapshot snapshot;
        try
        {
            snapshot = _editorSession?.PrepareSaveSnapshot()
                ?? new EditorSaveSnapshot(Text, Revision: -1);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // W7-7 R-7 (#1249; contract 38 D-10): the editor produced no
            // verified snapshot. ONE NoteSaveBlocked carries core's
            // integrity sentence, and the status shows the sentence that is
            // spoken. The exception's own text is host copy (or a runtime
            // message) and reaches neither; its type goes to the durable
            // log for diagnosis.
            HostLog.Write(HostDiagnosticEvent.EditorSaveIntegrityBlocked, exception);
            var blocked = new A11yEvent.NoteSaveBlocked(
                System.IO.Path.GetFileName(Path),
                SlateUniffiMethods.EditorIntegrityDetail());
            Status = SlateUniffiMethods.A11yRender(blocked).Text;
            _documentChanged?.Invoke(this, null);
            _announce(blocked);
            ticket.Complete(false);
            return;
        }

        // Ordinary saves route through the same file-before-index
        // core pipeline as task toggles (adversarial round 20): a
        // post-write failure leaves disk newer than the rolled-back
        // task index with no revision counter moved — the mutation
        // lease covers the interval, and a non-conflict failure
        // converts into the pending repair atomically, so a manual
        // checkbox edit can never resurrect ghost task rows either.
        // The lease now spans the off-dispatcher write (#1280).
        var request = new SaveRequest(
            Path,
            snapshot.Text,
            snapshot.Revision,
            _contentHash,
            // WB-29 §5: checked only beside a hash, and only for a baseline
            // that came from a hot-exit entry.
            EnforcesFileIdentity && _contentHash is not null ? FileIdentity : null,
            _saveEpoch,
            _itemEpoch,
            TaskRepairs,
            [.. batch.OnSaved],
            batch.Announce);
        request.Repairs?.BeginMutation(request.Path);
        Action? hook = SaveWriteHookForTests;
        Action? written = SaveWrittenHookForTests;
        Action? identityRead = SaveIdentityReadHookForTests;
        Task<SaveWrite> write = Task.Run(() =>
        {
            SaveWrite landed = WriteForSave(request, hook, identityRead);
            written?.Invoke();
            return landed;
        });
        // The worker phase is tracked on its own (contract 35 A-1): teardown
        // joins it before the session is disposed, with no dependence on the
        // dispatcher callback below.
        Saves.TrackWorker(write);
        write.ContinueWith(
            finished => _dispatcher.BeginInvoke(
                DispatcherPriority.Normal,
                new Action(() =>
                {
                    try
                    {
                        bool saved = PublishSave(finished, request);
                        if (saved)
                        {
                            ClearSaveFault(request.ItemEpoch);
                        }
                        ticket.Complete(saved);
                    }
                    catch (Exception exception)
                    {
                        RecordSaveFault(request.ItemEpoch);
                        ticket.Fail(exception);
                    }
                })),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
    }

    private sealed record SaveRequest(
        string Path,
        string Text,
        long Revision,
        string? ExpectedContentHash,
        string? ExpectedFileIdentity,
        int Epoch,
        int ItemEpoch,
        Panels.TaskIndexRepairCoordinator? Repairs,
        IReadOnlyList<Action> OnSaved,
        bool Announce);

    /// <summary>What a save's write left on disk: the hash and identity the
    /// tab takes, and, for a write that landed and was not indexed, core's
    /// caveat (CreatePublishedUnindexed), spoken after "Saved".</summary>
    private sealed record SaveWrite(string NewContentHash, string? FileIdentity, A11yEvent? Unindexed);

    /// <summary>The worker half: the synchronous core write, off the
    /// dispatcher (locked decision 05 §4.1).</summary>
    private SaveWrite WriteForSave(SaveRequest request, Action? hook, Action? beforeIdentityRead)
    {
        hook?.Invoke();
        if (request.ExpectedContentHash is null)
        {
            // #1077 (contract I8): a tab with no content hash has never
            // loaded bytes from the path it names — it has no basis to
            // overwrite whatever sits there now (the parked tab of a
            // deleted note whose name came back under another spelling
            // is the case that loses data). Its save is a CREATE:
            // success when the path is free, DestinationExists — the
            // conflict arm below — when it is not; never a silent
            // overwrite. Core's documented "null hash = unconditional"
            // save is unchanged; this is the host's rule. A post-publish
            // index failure is a LANDED write (#1123): the bytes are on
            // disk, so the tab is saved and says so with the caveat.
            return _session.CreateExclusiveReporting(request.Path, request.Text) switch
            {
                CreateExclusiveOutcome.Committed committed =>
                    new SaveWrite(committed.Report.NewContentHash, committed.Report.FileIdentity, null),
                CreateExclusiveOutcome.PublishedUnindexed published => new SaveWrite(
                    published.ContentHash,
                    published.FileIdentity,
                    new A11yEvent.CreatePublishedUnindexed(
                        Name: System.IO.Path.GetFileName(request.Path), Reason: published.ErrorMessage)),
                _ => throw new InvalidOperationException("unknown create outcome"),
            };
        }
        // WB-29 §5: a baseline restored from a hot-exit entry also checks the
        // identity it was kept with, so a file replaced while Slate was away
        // refuses even with the same bytes. Any other save is as ever.
        try
        {
            SaveReport report = request.ExpectedFileIdentity is { } identity
                ? _session.SaveTextChecked(request.Path, request.Text, request.ExpectedContentHash, identity)
                : _session.SaveText(request.Path, request.Text, request.ExpectedContentHash);
            return new SaveWrite(report.NewContentHash, report.FileIdentity, null);
        }
        catch (VaultException.SavedButUnindexed unindexed)
        {
            // Plan 47 CB-46 (#1955; the lead's ruling): the bytes landed and
            // only the index commit failed, which core documents as a commit,
            // so it is the same landed write as the create's arm above. The
            // tab takes the hash core wrote. Core reports no identity on this
            // arm, so the worker reads it back (red team F4).
            return new SaveWrite(
                unindexed.newContentHash,
                LandedFileIdentity(request.Path, unindexed.newContentHash, beforeIdentityRead),
                new A11yEvent.CreatePublishedUnindexed(
                    Name: System.IO.Path.GetFileName(request.Path), Reason: unindexed.detail));
        }
    }

    /// <summary>Plan 47 CB-46 (#1955, red team F4): the identity of the file a
    /// landed, unindexed save wrote, read back on the save's worker. It is the
    /// file's only when the read finds the bytes the save wrote, so it is kept
    /// only when the read's hash is <paramref name="landedHash"/>. A read that
    /// fails, or finds other bytes (the file changed again since the write),
    /// gives null, as for any tab whose identity is unknown: the save is still
    /// the landed write it was, and nothing is said about the read.</summary>
    private string? LandedFileIdentity(string path, string landedHash, Action? beforeRead)
    {
        try
        {
            beforeRead?.Invoke();
            IdentifiedText read = _session.ReadTextIdentified(path);
            return string.Equals(read.ContentHash, landedHash, StringComparison.Ordinal)
                ? read.FileIdentity
                : null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>The dispatcher half after the write: settle the lease,
    /// then publish state and exactly one D-10 outcome — only to the tab and
    /// item the write was captured for (#1280, codex round 1). A tab
    /// disposed or re-pointed at another item during the write takes no
    /// state and says nothing; the bytes it wrote are on disk. A tab whose
    /// file was renamed or deleted under the write says nothing and keeps
    /// the status the rename or deletion set — a write that landed before a
    /// rename moved the file, a CAS save or a create alike (codex round 3),
    /// is adopted silently as the renamed tab's baseline, so its next save
    /// starts from the bytes on disk instead of reporting a false conflict
    /// or creating over its own file.</summary>
    private bool PublishSave(Task<SaveWrite> write, SaveRequest request)
    {
        Panels.TaskIndexRepairCoordinator? repairs = request.Repairs;
        bool leaseSettled = false;
        try
        {
            SaveWrite saved = write.GetAwaiter().GetResult();
            // A landed write the index does not hold leaves a pending repair.
            repairs?.EndMutation(request.Path, indexConsistent: saved.Unindexed is null);
            leaseSettled = true;
            if (_disposed || request.ItemEpoch != _itemEpoch)
            {
                return true;
            }
            if (request.Epoch != _saveEpoch
                || !string.Equals(request.Path, Path, StringComparison.Ordinal))
            {
                if (!IsMissingFromDisk)
                {
                    AdoptLandedWrite(request, saved);
                    _documentChanged?.Invoke(this, null);
                }
                return true;
            }

            AdoptLandedWrite(request, saved);
            SaveAdoptedHookForTests?.Invoke();
            // Plan 47 CB-46 (#1955): the status shows what is spoken, core's
            // sentences: "Saved", then the caveat of a write the index does
            // not hold. A save that asked to say nothing still shows both.
            string savedLine = SlateUniffiMethods.A11yRender(
                new A11yEvent.NoteSaved(System.IO.Path.GetFileName(request.Path))).Text;
            Status = saved.Unindexed is { } caveat
                ? savedLine + " " + SlateUniffiMethods.A11yRender(caveat).Text
                : savedLine;
            _documentChanged?.Invoke(this, null);
            PublishSaved(request.Announce, request.OnSaved, request.Path, saved.Unindexed);
            return true;
        }
        catch (VaultException exception)
        {
            // A refused create wrote nothing: the index is as consistent as
            // it was, the same as a WriteConflict refusal.
            repairs?.EndMutation(
                request.Path,
                indexConsistent: exception
                    is VaultException.WriteConflict
                    or VaultException.DestinationExists);
            leaseSettled = true;
            if (_disposed
                || request.Epoch != _saveEpoch
                || !string.Equals(request.Path, Path, StringComparison.Ordinal))
            {
                return false;
            }
            String filename = System.IO.Path.GetFileName(request.Path);
            if (exception is VaultException.WriteConflict)
            {
                // W7-7 R-7 (#1249; contract 38 D-10 as amended, OD-5): a
                // conflict speaks core's sentence and shows the same one.
                // The binding's message for it is two content hashes and a
                // modification time, which nobody should hear or read.
                var conflict = new A11yEvent.NoteSaveConflict(filename);
                Status = SlateUniffiMethods.A11yRender(conflict).Text;
                _documentChanged?.Invoke(this, null);
                _announce(conflict);
                return false;
            }
            // R-7: any other failure keeps its detail — core's rendering of
            // the error (vault_error_detail), never the binding's
            // field-labelled message ("@message=…") — and the status shows
            // the sentence that is spoken.
            var blocked = new A11yEvent.NoteSaveBlocked(
                filename,
                SlateUniffiMethods.VaultErrorDetail(exception));
            Status = SlateUniffiMethods.A11yRender(blocked).Text;
            _documentChanged?.Invoke(this, null);
            _announce(blocked);
            return false;
        }
        finally
        {
            // Fail-closed on exception types the arms above miss -
            // a leaked lease bars every task query forever.
            if (!leaseSettled)
            {
                repairs?.EndMutation(request.Path, indexConsistent: false);
            }
        }
    }

    /// <summary>The one confirmation of a save (#1280): NoteSaved once, when
    /// any request the save served asked for it (the explicit Save command),
    /// then every served request's callback — however many joined. Plan 47
    /// CB-46 (#1955): a write that landed and was not indexed says core's
    /// caveat right after "Saved", at the same priority, and only when
    /// "Saved" is said. Both lines are attempted though the first throws.</summary>
    private void PublishSaved(bool announce, IReadOnlyList<Action> onSaved, string path, A11yEvent? unindexed = null)
    {
        if (announce)
        {
            var saved = new A11yEvent.NoteSaved(System.IO.Path.GetFileName(path));
            AdmittedPublication.RunEvery(
                () => _announce(saved),
                () =>
                {
                    if (unindexed is not null)
                    {
                        _announce(unindexed);
                    }
                });
        }
        foreach (Action callback in onSaved)
        {
            callback();
        }
    }

    /// <summary>The landed write's bytes become the tab's saved state: the
    /// content hash, and the editor's baseline — behind any edit typed while
    /// the write ran, which keeps the tab dirty.</summary>
    private void AdoptLandedWrite(SaveRequest request, SaveWrite saved)
    {
        // #1266: the file now holds the tab's bytes; a failed load is over.
        LoadFailure = null;
        LoadFailureEvent = null;
        _contentHash = saved.NewContentHash;
        FileIdentity = saved.FileIdentity;
        EnforcesFileIdentity = false;
        HotExitChanged?.Invoke(this);
        IsExternallyStale = false;
        if (_editorSession is { } session)
        {
            _text = request.Text;
            if (session.Revision == request.Revision)
            {
                session.MarkSaved(request.Text);
            }
            else
            {
                // Typed while the write ran: disk holds the snapshot,
                // the editor keeps the newer text and stays dirty.
                session.MarkSavedBehindEdits(request.Text);
            }
            IsDirty = !session.IsAtSavedBaseline;
        }
        else
        {
            IsDirty = !string.Equals(_text, request.Text, StringComparison.Ordinal);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _saveEpoch++;
        _itemEpoch++;
        _taskToggleGeneration++;
        // W4-4: refuse new property-header work before the session
        // this tab's header reads from goes away.
        ShutdownProperties();
        // The reading projection goes first: it observes the editor
        // document and schedules background FFI work against this
        // tab's session — both torn down below.
        Reading?.Dispose();
        Reading = null;
        _editorInteractions?.Dispose();
        _editorInteractions = null;
        _editorSession?.Dispose();
        _editorSession = null;
        FindInNote.Dispose();
        if (_ownsEditorPreferences)
        {
            EditorPreferences.Dispose();
        }
    }

    // Reading observation is deliberately NOT paused here: Deactivate
    // also fires when focus merely moves to another split pane while
    // this tab stays mounted and visible — pausing there would freeze
    // a visible projection against peer-pane edits. The projection
    // pauses on the true "left the surface" signal instead
    // (ReadingContentViewModel.OnSurfaceDetached, raised by the
    // surface rebind that hides it), and Dispose still tears it down.
    /// <summary>Tab switch-away housekeeping. clearBaseQuickFilter is
    /// FALSE when only the active GROUP changed (focus moved to
    /// another pane): the tab is still mounted and visible, and C5's
    /// fourth leg names "activating a different tab", not a pane
    /// focus move — clearing there silently expanded a grid the user
    /// was reading (red team round 2; the Reading comment above
    /// documents the same hazard).</summary>
    public void Deactivate(bool clearBaseQuickFilter = true)
    {
        _editorInteractions?.CloseTransientUi();
        // C5's fourth transiency leg (red team round 1: unimplemented):
        // activating a different tab clears the quick filter. The
        // shared document re-executes unfiltered SILENTLY (INV-4) —
        // Refresh, never ApplyQuickFilter, which would announce a
        // count nobody asked for.
        if (clearBaseQuickFilter && Base is { } baseDocument)
        {
            bool executedFilter = baseDocument.QuickFilterActive;
            if (executedFilter || baseDocument.QuickFilterText.Length > 0)
            {
                baseDocument.ClearQuickFilterState();
                if (executedFilter)
                {
                    baseDocument.Refresh();
                }
            }
        }
    }

    /// <summary>Toggle a task through this tab's guarded splice path.
    /// <paramref name="completion"/> (adversarial round 3) fires on
    /// the dispatcher at the toggle's TERMINAL state — with the save
    /// report when disk changed, the error when it didn't, and
    /// whether this tab was still alive to publish — EVEN when the
    /// tab was disposed mid-flight: a review-originated toggle must
    /// neither complete silently nor leave its refresh armed just
    /// because the user closed the originating tab.</summary>
    public TabTaskToggle ToggleTask(
        TaskItem task,
        Action<A11yEvent> announce,
        Action<SaveReport?, VaultException?, string?, bool>? completion = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(announce);
        TabTaskToggle? refusal = TaskToggleRefusal();
        if (refusal == TabTaskToggle.RefusedBusy)
        {
            announce(new A11yEvent.HostComposed(
                "A task update is already in progress.",
                A11yPriority.Medium));
        }
        if (refusal is { } refused)
        {
            return refused;
        }

        _taskToggleInFlight = true;
        int generation = ++_taskToggleGeneration;
        string path = Path;
        string? requestedHash = _contentHash;
        string nextStatus = task.Completed ? " " : "x";
        // #1658: the toggle rewrites the note, so it joins the note's save
        // chain (WB-2's rule): it never writes beside a save admitted before
        // it, and a save requested after it waits for its publication.
        bool started = false;
        Task<bool> admitted = Saves.Admit(path, _ =>
        {
            started = true;
            return StartAdmittedTaskToggle(
                generation, path, requestedHash, task, nextStatus, announce, completion);
        });
        void Abandoned()
        {
            // The coordinator closed before the toggle's turn: it never ran.
            if (!started)
            {
                EndUnstartedTaskToggle(generation, completion, publishedThroughTab: false);
            }
        }
        if (admitted.IsCompleted)
        {
            Abandoned();
        }
        else
        {
            _ = admitted.ContinueWith(
                _ => _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Abandoned)),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
        return TabTaskToggle.Started;
    }

    /// <summary>Plan 47 CB-46 (#1955, 6934738955.5): <see cref="ToggleTask"/>
    /// for the Tasks Review's toggle at its turn, which already holds the
    /// note's ticket. The toggle runs inside that ticket and takes none of its
    /// own, so a write asked for the note while the review's toggle waited
    /// still runs after it. The Task ends with the toggle's publication, or
    /// at once for a refusal, and the caller's ticket holds until it
    /// does.</summary>
    internal (TabTaskToggle Outcome, Task Published) ToggleTaskInsideTheTicket(
        TaskItem task,
        Action<A11yEvent> announce,
        Action<SaveReport?, VaultException?, string?, bool>? completion)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(announce);
        if (TaskToggleRefusal() is not null)
        {
            // ToggleTask reads the same refusal and returns it before it
            // admits anything, with its sentence for a busy tab, so nothing
            // is queued.
            return (ToggleTask(task, announce, completion), Task.CompletedTask);
        }

        _taskToggleInFlight = true;
        int generation = ++_taskToggleGeneration;
        string nextStatus = task.Completed ? " " : "x";
        return (
            TabTaskToggle.Started,
            StartAdmittedTaskToggle(generation, Path, _contentHash, task, nextStatus, announce, completion));
    }

    /// <summary>The refusal a tab gives a toggle before it admits anything,
    /// or null when it takes it: <see cref="TabTaskToggle.Refused"/> for a
    /// tab that is no Markdown note or holds unsaved changes, and
    /// <see cref="TabTaskToggle.RefusedBusy"/> for one with a toggle in
    /// flight. <see cref="ToggleTask"/> and
    /// <see cref="ToggleTaskInsideTheTicket"/> both read it, so the two
    /// refuse alike and neither queues a refused toggle.</summary>
    private TabTaskToggle? TaskToggleRefusal()
    {
        if (!IsMarkdown || IsDirty)
        {
            return TabTaskToggle.Refused;
        }
        if (_taskToggleInFlight)
        {
            return TabTaskToggle.RefusedBusy;
        }
        return null;
    }

    /// <summary>#1658: the admitted toggle, on the dispatcher, once every save
    /// admitted before it has published. It reads the tab's saved state now.
    /// A note that turned dirty refuses as at request; one whose saved bytes
    /// moved since the request (a save it waited for, an outside write, a
    /// rename) refuses as stale, because the task is an ordinal and offsets
    /// in the text it was asked on, which a moved note may no longer hold.
    /// The ticket ends with the toggle's publication, or with the
    /// refusal.</summary>
    private Task StartAdmittedTaskToggle(
        int generation,
        string path,
        string? requestedHash,
        TaskItem task,
        string nextStatus,
        Action<A11yEvent> announce,
        Action<SaveReport?, VaultException?, string?, bool>? completion)
    {
        if (_disposed || generation != _taskToggleGeneration || _editorSession is null)
        {
            EndUnstartedTaskToggle(generation, completion, publishedThroughTab: false);
            return Task.CompletedTask;
        }
        string fileName = System.IO.Path.GetFileName(path);
        // A refusal ends the toggle even when its sentence throws on the way
        // out (codex round 2): no worker follows to end it.
        if (IsDirty)
        {
            try
            {
                announce(new A11yEvent.TaskToggleUnsaved(fileName));
            }
            finally
            {
                EndUnstartedTaskToggle(generation, completion, publishedThroughTab: true);
            }
            return Task.CompletedTask;
        }
        if (!string.Equals(Path, path, StringComparison.Ordinal)
            || !string.Equals(_contentHash, requestedHash, StringComparison.Ordinal)
            || IsExternallyStale)
        {
            try
            {
                announce(new A11yEvent.TaskToggleConflict(fileName));
            }
            finally
            {
                EndUnstartedTaskToggle(generation, completion, publishedThroughTab: true);
            }
            return Task.CompletedTask;
        }

        string? expectedHash = _contentHash;
        long revision = _editorSession.Revision;
        EditorSavedBaseline baseline = _editorSession.SavedBaseline;
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task worker = Task.Run(() => PerformTaskToggle(
            generation,
            path,
            expectedHash,
            revision,
            baseline,
            task,
            nextStatus,
            announce,
            completion,
            published));
        Saves.TrackWorker(worker);
        // The backstop: a worker that faults anyway (outside the worker's own
        // catches) still ends the toggle and frees the note's chain. A
        // completion speaks for itself. With none behind the tab (the editor's
        // activate-at-cursor, the reading view), the tab says the toggle
        // failed, as it does for a failed outcome, while the toggle is still
        // its own (plan 47 CB-15c).
        _ = worker.ContinueWith(
            faulted => _dispatcher.BeginInvoke(
                DispatcherPriority.Normal,
                new Action(() =>
                {
                    if (published.Task.IsCompleted)
                    {
                        return;
                    }
                    if (generation == _taskToggleGeneration)
                    {
                        _taskToggleInFlight = false;
                    }
                    try
                    {
                        var failure = new VaultException.InvalidArgument(
                            FailureDetail.Of(faulted.Exception!.GetBaseException()));
                        if (completion is not null)
                        {
                            completion(null, failure, null, false);
                        }
                        else if (!_disposed && generation == _taskToggleGeneration)
                        {
                            var failed = new A11yEvent.TaskToggleFailed(SlateUniffiMethods.VaultErrorDetail(failure));
                            Status = SlateUniffiMethods.A11yRender(failed).Text;
                            announce(failed);
                        }
                    }
                    finally
                    {
                        _ = published.TrySetResult();
                    }
                })),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
        return published.Task;
    }

    /// <summary>A toggle that never wrote ends: the in-flight flag goes (when
    /// it is still this toggle's), and the caller's completion hears a
    /// refusal before any write, the one no-write outcome that is certain, so
    /// a review route disarms its refresh.</summary>
    private void EndUnstartedTaskToggle(
        int generation,
        Action<SaveReport?, VaultException?, string?, bool>? completion,
        bool publishedThroughTab)
    {
        if (generation == _taskToggleGeneration)
        {
            _taskToggleInFlight = false;
        }
        completion?.Invoke(
            null,
            new VaultException.WriteConflict(_contentHash ?? "", _contentHash ?? "", 0),
            null,
            publishedThroughTab);
    }

    private sealed record TaskToggleOutcome(
        SaveReport? Report,
        VaultException? Error,
        string? UpdatedText,
        string? PostFailureDiskHash = null);

    /// <summary>Test seam (adversarial round 11): runs INSIDE the
    /// toggle worker after the core write succeeded — throwing here
    /// simulates the core's real partial-failure window (file
    /// written, index commit failed) with an actual landed write.</summary>
    internal Action? TaskToggleFaultForTests { get; set; }

    /// <summary>Test seam (W7-7 PR 7, round 24): runs INSIDE the toggle
    /// worker BEFORE the core write, so a fact can hold a toggle in flight,
    /// its write not yet committed, while a rescan applies the note's
    /// delta.</summary>
    internal Action? TaskToggleBeforeWriteForTests { get; set; }

    /// <summary>Test seam (plan 47 CB-14): runs inside the read-back
    /// after a failed toggle, within its guard, so a fact can make that
    /// read-back unreadable (the disk's hash unknown).</summary>
    internal Action? TaskToggleReadBackFaultForTests { get; set; }

    /// <summary>Test seam (plan 47 CB-14): runs inside the toggle worker
    /// after its outcome and read-back are settled and before its
    /// publication is queued, so a fact can rename the note between the
    /// read-back and the publication.</summary>
    internal Action? TaskToggleBeforePublishForTests { get; set; }

    /// <summary>True from a task toggle's start until its dispatcher-side
    /// publish re-baselines the tab (W7-7 PR 7, round 24): a rescan's
    /// clean-tab reload waits for it, because a reload in between would
    /// move the revision the splice verifies and discard the undo
    /// history.</summary>
    internal bool IsTaskToggleInFlight => _taskToggleInFlight;

    /// <summary>The workspace's shared repair quarantine (adversarial
    /// round 19): set at tab creation so EVERY toggle route through
    /// this tab — panel, review, editor, reading view — leases the
    /// path around the session write. Null only in tab-level unit
    /// tests that construct tabs directly.</summary>
    internal Panels.TaskIndexRepairCoordinator? TaskRepairs { get; set; }

    /// <summary>Disk hash read back after a failed toggle
    /// (adversarial round 11): the core writes the FILE before
    /// committing the index, so an error without a SaveReport does
    /// NOT mean disk is unchanged. WriteConflict refuses BEFORE any
    /// write, so it skips the read; unreadable disk reports null
    /// (unknown).</summary>
    private string? ReadBackDiskHashAfterFailure(
        string path, VaultException? error)
    {
        if (error is VaultException.WriteConflict)
        {
            return null;
        }
        try
        {
            TaskToggleReadBackFaultForTests?.Invoke();
            return _session.ReadNoteParts(path).ContentHash;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    private void PerformTaskToggle(
        int generation,
        string path,
        string? expectedHash,
        long revision,
        EditorSavedBaseline baseline,
        TaskItem task,
        string nextStatus,
        Action<A11yEvent> announce,
        Action<SaveReport?, VaultException?, string?, bool>? completion = null,
        TaskCompletionSource? published = null)
    {
        TaskToggleOutcome outcome;
        Panels.TaskIndexRepairCoordinator? repairs = TaskRepairs;
        try
        {
            string updatedText = ApplyTaskStatusToBaseline(
                baseline.Text,
                task,
                nextStatus);
            // The mutation LEASE brackets the session write
            // (adversarial round 19): the stale-index interval
            // starts at the file write, not at the dispatcher-side
            // completion — a clean ticket taken in between must
            // refuse or invalidate. A non-conflict failure converts
            // the lease into the pending repair atomically.
            repairs?.BeginMutation(path);
            bool leaseSettled = false;
            try
            {
                try
                {
                    TaskToggleBeforeWriteForTests?.Invoke();
                    SaveReport report = _session.ToggleTaskStatus(
                        path,
                        task.Ordinal,
                        nextStatus,
                        expectedHash);
                    TaskToggleFaultForTests?.Invoke();
                    repairs?.EndMutation(path, indexConsistent: true);
                    leaseSettled = true;
                    outcome = new TaskToggleOutcome(report, null, updatedText);
                }
                catch (Exception inner) when (
                    inner is not OutOfMemoryException
                        and not StackOverflowException
                        and not AccessViolationException)
                {
                    // #1658 (codex round 1): any failure here, a panic
                    // surfacing through the binding included, is the
                    // toggle's failed outcome, never a faulted worker: the
                    // admitted ticket waits for this toggle's publication.
                    repairs?.EndMutation(
                        path, indexConsistent: inner is VaultException.WriteConflict);
                    leaseSettled = true;
                    VaultException error = inner as VaultException
                        ?? new VaultException.InvalidArgument(FailureDetail.Of(inner));
                    outcome = new TaskToggleOutcome(
                        null,
                        error,
                        null,
                        ReadBackDiskHashAfterFailure(path, error));
                }
            }
            finally
            {
                // A leaked lease bars every task query FOREVER - an
                // exception type outside the arms above (a runtime
                // panic surfacing through the FFI, say) must still
                // settle it, fail-closed.
                if (!leaseSettled)
                {
                    repairs?.EndMutation(path, indexConsistent: false);
                }
            }
        }
        catch (InvalidOperationException exception)
        {
            // The splice failed BEFORE any session write: a certain
            // no-write, no lease was taken.
            outcome = new TaskToggleOutcome(
                null,
                new VaultException.InvalidArgument(FailureDetail.Of(exception)),
                null);
        }

        TaskToggleBeforePublishForTests?.Invoke();
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            _ = published?.TrySetResult();
            return;
        }

        _dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => PublishTaskToggle(
                generation,
                path,
                expectedHash,
                revision,
                task,
                nextStatus,
                announce,
                outcome,
                completion,
                published)));
    }

    private void PublishTaskToggle(
        int generation,
        string path,
        string? expectedHash,
        long revision,
        TaskItem task,
        string nextStatus,
        Action<A11yEvent> announce,
        TaskToggleOutcome outcome,
        Action<SaveReport?, VaultException?, string?, bool>? completion = null,
        TaskCompletionSource? published = null)
    {
        try
        {
            PublishTaskToggleOutcome(
                generation, path, expectedHash, revision, task, nextStatus, announce, outcome, completion);
        }
        finally
        {
            // #1658: the admitted toggle's ticket ends with its publication.
            _ = published?.TrySetResult();
        }
    }

    private void PublishTaskToggleOutcome(
        int generation,
        string path,
        string? expectedHash,
        long revision,
        TaskItem task,
        string nextStatus,
        Action<A11yEvent> announce,
        TaskToggleOutcome outcome,
        Action<SaveReport?, VaultException?, string?, bool>? completion)
    {
        // The completion outlives THIS TAB deliberately (adversarial
        // round 3): the dispatcher belongs to the app, so a caller
        // that needs the terminal state — the review's pending
        // refresh, the disposed-tab announcement — hears it even
        // when disposal suppresses the tab-state publish. It fires
        // AFTER the tab publish so the source tab and its mirrored
        // peers are already re-baselined when the caller reconciles.
        // Both are attempted though the tab's publication throws (plan 47
        // CB-14, codex round 2; CB-9a's rule): a sentence the tab speaks may
        // throw on its way to UIA, and the completion still repairs,
        // reconciles and speaks its own sentence.
        bool tabPublished = !_disposed && generation == _taskToggleGeneration;
        AdmittedPublication.RunEvery(
            () =>
            {
                if (tabPublished)
                {
                    PublishTaskToggleThroughTab(
                        path, expectedHash, revision, task, nextStatus, announce, outcome,
                        completionFollows: completion is not null);
                }
            },
            () => completion?.Invoke(
                outcome.Report, outcome.Error, outcome.PostFailureDiskHash, tabPublished));
    }

    private void PublishTaskToggleThroughTab(
        string path,
        string? expectedHash,
        long revision,
        TaskItem task,
        string nextStatus,
        Action<A11yEvent> announce,
        TaskToggleOutcome outcome,
        bool completionFollows)
    {
        _taskToggleInFlight = false;
        if (outcome.Error is VaultException.WriteConflict)
        {
            announce(new A11yEvent.TaskToggleConflict(System.IO.Path.GetFileName(path)));
            return;
        }
        // Plan 47 CB-14: the completion reconciles the tabs at the path the
        // toggle wrote. A tab renamed or moved while the write ran is no longer
        // there, so it reconciles itself, as a tab with no completion does.
        bool completionReconcilesThisTab = completionFollows
            && string.Equals(Path, path, StringComparison.Ordinal);
        if (outcome.Error is VaultException.SavedButUnindexed unindexed)
        {
            // Plan 47 CB-14 (#1660; CD8 as the lead ruled): the write LANDED
            // and only the index commit failed, so the toggle says it landed,
            // in core's words (task.Completed is the state before the toggle).
            // The buffer and the baseline stay as they are: no splice, no undo
            // step, no rebaseline. The reconcile sentence is spoken FIRST (High,
            // unchanged) and this one after it (Medium): under NVDA a High line
            // cancels the speech raised just before it, so this is the order in
            // which a reader hears both. With a completion behind this tab (the
            // panel, the review through a tab) the completion reconciles every
            // tab of the note and then speaks it. Without one (the editor's
            // activate-at-cursor, the reading view) this tab reconciles itself,
            // its peers mirror the stale state silently, and it speaks here;
            // each step is attempted though a sentence before it throws (the
            // CB-9a rule). A tab renamed or moved while the write ran (codex
            // round 1) is no longer under the path the completion reconciles,
            // so it reconciles itself and its peers here too, and the
            // completion still speaks after it.
            var landed = new A11yEvent.TaskToggledUnindexed(!task.Completed, unindexed.detail);
            Status = SlateUniffiMethods.A11yRender(landed).Text;
            if (!completionReconcilesThisTab)
            {
                AdmittedPublication.RunEvery(
                    () => ReconcileAfterExternalTaskWrite(
                        outcome.PostFailureDiskHash ?? unindexed.newContentHash, announce),
                    () => _documentChanged?.Invoke(this, null),
                    () =>
                    {
                        if (!completionFollows)
                        {
                            announce(landed);
                        }
                    });
            }
            return;
        }
        if (outcome.Error is VaultException error)
        {
            // Core's words (#1467): the status shows the sentence that is
            // spoken, with core's detail of the error, never the binding's
            // field-labelled message ("@message=…").
            var failed = new A11yEvent.TaskToggleFailed(SlateUniffiMethods.VaultErrorDetail(error));
            Status = SlateUniffiMethods.A11yRender(failed).Text;
            // Plan 47 CB-14 (the judge's review): a failure whose read-back
            // shows the write landed anyway leaves this tab over changed
            // disk. With no completion behind it (the editor's activate-at-
            // cursor, the reading view), or with one that reconciles another
            // path (this tab was renamed or moved while the write ran), the
            // tab reconciles itself and its peers by the completion's own
            // rule (a moved read-back), after the failure sentence as on the
            // panel route; otherwise the completion does.
            bool landedAnyway = outcome.PostFailureDiskHash is { } readBack
                && !string.Equals(readBack, _contentHash, StringComparison.Ordinal);
            if (!completionReconcilesThisTab && landedAnyway)
            {
                AdmittedPublication.RunEvery(
                    () => announce(failed),
                    () => ReconcileAfterExternalTaskWrite(outcome.PostFailureDiskHash!, announce),
                    () => _documentChanged?.Invoke(this, null));
            }
            else
            {
                announce(failed);
            }
            return;
        }

        SaveReport report = outcome.Report!;
        string updatedText = outcome.UpdatedText!;
        if (!string.Equals(Path, path, StringComparison.Ordinal))
        {
            // Plan 47 CB-14 (the judge's third review): the note was renamed
            // or moved while the write ran. The completion reconciles the
            // tabs at the path the toggle wrote, which no longer holds this
            // tab, so this tab reconciles itself over the hash the toggle
            // wrote (the stale mark and its sentence) and its peers mirror
            // the stale state, as the failure arms do. Nothing touches the
            // text, the saved hash or the undo stack.
            AdmittedPublication.RunEvery(
                () => ReconcileAfterExternalTaskWrite(report.NewContentHash, announce),
                () => _documentChanged?.Invoke(this, null));
            return;
        }
        if (!string.Equals(_contentHash, expectedHash, StringComparison.Ordinal)
            || _editorSession is null
            || _editorSession.Revision != revision
            || IsDirty)
        {
            Status = "Task toggled on disk, but the editor changed. Reopen the note before editing.";
            _documentChanged?.Invoke(this, null);
            announce(new A11yEvent.HostComposed(Status, A11yPriority.High));
            return;
        }

        int statusStartUtf16 = _editorSession.ByteToUtf16(task.CheckboxStartByte + 1);
        int statusEndUtf16 = _editorSession.ByteToUtf16(task.CheckboxEndByte - 1);
        int statusLengthUtf16 = statusEndUtf16 - statusStartUtf16;
        if (statusLengthUtf16 <= 0
            || !string.Equals(
                _editorSession.Document.GetText(statusStartUtf16, statusLengthUtf16),
                task.StatusChar,
                StringComparison.Ordinal))
        {
            Status = "Task toggled on disk, but the editor no longer matches it. Reopen the note before editing.";
            _documentChanged?.Invoke(this, null);
            announce(new A11yEvent.HostComposed(Status, A11yPriority.High));
            return;
        }

        _editorSession.Document.Replace(statusStartUtf16, statusLengthUtf16, nextStatus);
        _text = updatedText;
        _contentHash = report.NewContentHash;
        FileIdentity = report.FileIdentity;
        EnforcesFileIdentity = false;
        IsExternallyStale = false;
        _editorSession.MarkSavedAfterVerifiedDelta(
            new EditorSavedBaseline(
                updatedText,
                checked((uint)updatedText.Length),
                report.NewContentHash),
            revision + 1);
        IsDirty = false;
        // task.Completed is the state before the toggle.
        var toggled = new A11yEvent.TaskToggled(!task.Completed);
        Status = SlateUniffiMethods.A11yRender(toggled).Text;
        _documentChanged?.Invoke(this, null);
        announce(toggled);
    }

    /// <summary>True when the vault change stream reported this
    /// file modified and the INDEX now carries a different content
    /// hash than this tab's saved baseline (adversarial round 9):
    /// the buffer is clean but obsolete, so row hashes born from the
    /// same baseline match it vacuously — every snapshot-identity
    /// guard must refuse until the tab re-baselines. Cleared by the
    /// re-baselining writes (save, verified toggle splice, peer
    /// mirror) and re-derived on every Modified event.</summary>
    internal bool IsExternallyStale
    {
        get => _isExternallyStale;
        private set
        {
            _isExternallyStale = value;
            BumpContentGeneration();
        }
    }

    private bool _isExternallyStale;

    /// <summary>Re-derive <see cref="IsExternallyStale"/> against
    /// the index. Own saves also flow through the change stream
    /// (the #802 single emission seat), so this must COMPARE, never
    /// assume: a just-saved tab's baseline equals the index and
    /// derives false. An unreadable index leaves the flag alone.</summary>
    internal void RefreshExternalStaleness()
    {
        if (!IsMarkdown || _disposed)
        {
            return;
        }
        string indexedHash;
        try
        {
            indexedHash = _session.NoteTasks(Path, 1).ContentHash;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return;
        }
        IsExternallyStale = indexedHash.Length > 0
            && !string.Equals(_contentHash, indexedHash, StringComparison.Ordinal);
        _staleAgainstHash = indexedHash;
    }

    /// <summary>A task toggle wrote this tab's file WITHOUT
    /// splicing it into this tab (adversarial round 3: the review's
    /// tabless route decided before this tab raced open, or the
    /// originating same-path tab was disposed mid-flight; plan 47
    /// CB-14: or the write landed but its index commit failed, on
    /// any route, this tab the toggle's own included). A buffer
    /// still holding pre-write content is a stale editor over
    /// changed disk — reuse the splice path's divergence honesty,
    /// verbatim, and drop the interaction caches. Nothing here
    /// touches the text, the saved hash or the undo stack.</summary>
    internal void ReconcileAfterExternalTaskWrite(
        string newContentHash, Action<A11yEvent> announce)
    {
        ArgumentNullException.ThrowIfNull(announce);
        if (!IsMarkdown || _disposed)
        {
            return;
        }
        if (string.Equals(_contentHash, newContentHash, StringComparison.Ordinal))
        {
            // The write landed exactly where this tab already is.
            IsExternallyStale = false;
            return;
        }
        // Definitionally stale against the just-written hash: the
        // identity guards refuse until the tab re-baselines (round 9).
        IsExternallyStale = true;
        _staleAgainstHash = newContentHash;
        _editorInteractions?.InvalidateExternalState();
        Status = "Task toggled on disk, but the editor no longer matches it. Reopen the note before editing.";
        announce(new A11yEvent.HostComposed(Status, A11yPriority.High));
    }

    private static string ApplyTaskStatusToBaseline(
        string baseline,
        TaskItem task,
        string nextStatus)
    {
        byte[] source = Encoding.UTF8.GetBytes(baseline);
        int start = checked((int)task.CheckboxStartByte + 1);
        int end = checked((int)task.CheckboxEndByte - 1);
        if (start < 0 || end < start || end > source.Length)
        {
            throw new InvalidOperationException("The task checkbox range is invalid.");
        }

        string prefix = Encoding.UTF8.GetString(source, 0, start);
        string suffix = Encoding.UTF8.GetString(source, end, source.Length - end);
        return string.Concat(prefix, nextStatus, suffix);
    }
    public bool NavigateToAnchor(
        LinkAnchor anchor,
        string? resolvedAnchorText,
        Action<A11yEvent> announce,
        Func<bool>? isStillActive = null)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(announce);
        if (_editorInteractions is null || _editorSession is null)
        {
            return false;
        }

        int generation = ++_anchorNavigationGeneration;
        string path = Path;
        string source = Text;
        long revision = _editorSession.Revision;
        int caretOffset = EditorCaretOffset;
        _ = Task.Run(() =>
        {
            int? targetUtf16 = null;
            try
            {
                uint? targetByte = _anchorResolver(source, anchor.Kind, anchor.Text);
                if (targetByte is uint byteOffset)
                {
                    targetUtf16 = checked((int)SlateUniffiMethods.TextByteToUtf16(
                        source,
                        byteOffset));
                }
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
            }

            if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            {
                _dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => PublishAnchorNavigation(
                        generation,
                        path,
                        revision,
                        caretOffset,
                        anchor,
                        resolvedAnchorText,
                        targetUtf16,
                        announce,
                        isStillActive)));
            }
        });
        return true;
    }

    private void PublishAnchorNavigation(
        int generation,
        string path,
        long revision,
        int caretOffset,
        LinkAnchor anchor,
        string? resolvedAnchorText,
        int? targetUtf16,
        Action<A11yEvent> announce,
        Func<bool>? isStillActive)
    {
        Interlocked.Increment(ref _anchorNavigationPublishCountForTests);
        if (_disposed
            || generation != _anchorNavigationGeneration
            || !string.Equals(Path, path, StringComparison.Ordinal)
            || _editorSession is null
            || _editorSession.Revision != revision
            || EditorCaretOffset != caretOffset
            || isStillActive?.Invoke() == false)
        {
            return;
        }

        if (targetUtf16 is not int target)
        {
            announce(string.Equals(anchor.Kind, "block", StringComparison.Ordinal)
                ? new A11yEvent.HostComposed(
                    $"Block {anchor.Text} was not found.",
                    A11yPriority.Medium)
                : new A11yEvent.HeadingNotFound());
            return;
        }

        if (string.Equals(anchor.Kind, "block", StringComparison.Ordinal))
        {
            announce(new A11yEvent.HostComposed(
                $"Scrolled to block {anchor.Text}.",
                A11yPriority.Medium));
        }
        else
        {
            // Speak the heading's display text when the caller resolved
            // one — anchors sent by slug (outline rows, wikilinks with
            // slug anchors) would otherwise announce the slug itself.
            announce(new A11yEvent.ScrolledToHeading(
                resolvedAnchorText ?? anchor.Text));
        }
        _editorInteractions!.RequestCaret(target);
    }
    private void InitializeEditorSession()
    {
        if (IsMarkdown)
        {
            _editorSession = new AvalonDocumentBufferSession(_text, ApplyEditorSyncEvent);
            _editorInteractions = new EditorInteractionCoordinator(
                _session,
                this,
                _navigate,
                _activateTag,
                _announce,
                _startInteractionBackgroundWork,
                _interactionBackgroundFaultForTests);
        }
    }

    private void ApplyEditorSyncEvent(EditorDocumentSyncEvent syncEvent)
    {
        BumpContentGeneration();
        if (syncEvent is EditorDocumentChange)
        {
            OnPropertyChanged(nameof(Text));
        }
        else if (syncEvent is EditorDocumentUpdateFinished)
        {
            AvalonDocumentBufferSession session = _editorSession
                ?? throw new InvalidOperationException("A Markdown tab has no editor session.");
            IsDirty = !session.IsAtSavedBaseline;
        }

        _documentChanged?.Invoke(this, syncEvent);
    }

    private void ApplyEditorText(string text)
    {
        if (SetField(ref _text, text, nameof(Text)))
        {
            BumpContentGeneration();
            IsDirty = true;
            _documentChanged?.Invoke(this, null);
        }
    }

    // W7-7 PR 7 (round 28): text a worker read for an in-place reload.
    private string? _preloadedText;

    /// <summary>WB-29 §3: the identity the worker's read of
    /// <see cref="_preloadedText"/> reported.</summary>
    private string? _preloadedFileIdentity;

    /// <summary>W7-7 PR 7 (round 28): the in-place replace, from text a
    /// worker already read — the rescan's clean-tab reload. Its
    /// <paramref name="rescan"/> token (codex PR 7 round 4, finding 3) makes
    /// a reading-mode tab's new projection the rescan's: silent, under that
    /// token, and exposed as <see cref="RescanReadingPublication"/>.</summary>
    internal void ReplaceItemWithReadText(
        WorkspaceItemState item,
        string text,
        CancellationToken rescan = default,
        string? fileIdentity = null)
    {
        _preloadedText = text;
        _preloadedFileIdentity = fileIdentity;
        _rescanReload = rescan;
        _reloadingForRescan = true;
        RescanReadingPublication = Task.CompletedTask;
        // WB-9 (#1312): begun before the old projection's teardown, ended
        // before anything else in the finally — so a landing carried across
        // the reload is settled exactly once, in this turn, even when
        // ReplaceItem throws before the reading rebind.
        var reload = new ReadingReloadTransaction(this);
        try
        {
            ReadingRescanReloadBegan?.Invoke(reload);
            ReplaceItem(item);
        }
        finally
        {
            reload.End();
            _preloadedText = null;
            _preloadedFileIdentity = null;
            _reloadingForRescan = false;
            _rescanReload = default;
        }
    }

    /// <summary>WB-9 (#1312, R-9/R-10): a rescan's in-place reload of this tab
    /// is beginning; the transaction ends when the reload does.</summary>
    internal event Action<ReadingReloadTransaction>? ReadingRescanReloadBegan;

    // W7-7 PR 7 (codex PR 7 round 4, finding 3): set while a rescan replaces
    // this tab in place.
    private bool _reloadingForRescan;

    // Plan 47 CB-38c (Design 3): set while a Slate-owned Created or Renamed
    // re-seats this missing tab in place (ReseatMissingTabs).
    private bool _reseatingInPlace;

    // Plan 47 CB-46 PR 46-90 (#2248): set when a missing tab's path is
    // respelled (both re-seats retarget before they reload); the next
    // replace reads it and clears it.
    private bool _retargetedWhileMissing;

    /// <summary>Plan 47 CB-38c: the funnel's re-seat of this missing tab, a
    /// same-item replace that carries an open popover the keys are in.</summary>
    internal void ReseatInPlace()
    {
        _reseatingInPlace = true;
        try
        {
            ReplaceItem(Item);
        }
        finally
        {
            _reseatingInPlace = false;
        }
    }

    private CancellationToken _rescanReload;

    /// <summary>The last rescan reload's reading projection — completing at
    /// its terminal publication, faulted by its failure; completed when the
    /// tab is not in reading mode.</summary>
    internal Task RescanReadingPublication { get; private set; } = Task.CompletedTask;

    private void Load()
    {
        LoadFailure = null;
        LoadFailureEvent = null;
        _loadFailureSpoken = false;
        if (!IsMarkdown)
        {
            return;
        }

        try
        {
            // W7-7 PR 7 (round 28): a rescan's reload hands in text its
            // worker already read, so no core read runs on the dispatcher.
            if (_preloadedText is { } preloaded)
            {
                _text = preloaded;
                FileIdentity = _preloadedFileIdentity;
            }
            else
            {
                IdentifiedText read = _session.ReadTextIdentified(Path);
                _text = read.Text;
                FileIdentity = read.FileIdentity;
            }
            _contentHash = SlateUniffiMethods.EditorTextContentHash(_text);
            _isDirty = false;
        }
        catch (VaultException exception)
        {
            string detail = SlateUniffiMethods.VaultErrorDetail(exception);
            var failed = new A11yEvent.FileReopenFailed(System.IO.Path.GetFileName(Path), detail);
            LoadFailure = detail;
            LoadFailureEvent = failed;
            Status = SlateUniffiMethods.A11yRender(failed).Text;
        }
    }

    private void NotifyItemChanged()
    {
        BumpContentGeneration();
        OnPropertyChanged(nameof(Item));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(EditorAutomationName));
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(IsMarkdown));
        OnPropertyChanged(nameof(IsPlaceholder));
        OnPropertyChanged(nameof(KindLabel));
        OnPropertyChanged(nameof(KindGlyph));
        OnPropertyChanged(nameof(PlaceholderText));
        // The item's KIND can change on an in-place replacement
        // (note → base, base → dashboard, …); the surface-visibility
        // bindings must re-evaluate or the wrong surface stays up
        // (red team round 1 blocker).
        OnPropertyChanged(nameof(IsBase));
        OnPropertyChanged(nameof(IsSavedQueryTab));
        OnPropertyChanged(nameof(IsDashboardTab));
        OnPropertyChanged(nameof(IsCanvas));
        OnPropertyChanged(nameof(IsBaseVisible));
        OnPropertyChanged(nameof(IsDashboardVisible));
        OnPropertyChanged(nameof(IsCanvasVisible));
        // W6-2 PR A (IPA-1): graph → note is the same in-place kind change;
        // without these the graph surface stayed Visible over the opened
        // note (the journey's Enter step, deterministic on CI and locally).
        OnPropertyChanged(nameof(IsGraph));
        OnPropertyChanged(nameof(IsGraphVisible));
    }
}

internal sealed class WorkspaceGroupViewModel : BindableBase
{
    private readonly WorkspaceViewModel _owner;
    private WorkspaceTabViewModel? _activeTab;

    public WorkspaceGroupViewModel(WorkspaceViewModel owner, Guid id)
    {
        _owner = owner;
        Id = id;
    }

    public Guid Id { get; }
    public WorkspaceViewModel Owner => _owner;
    public ObservableCollection<WorkspaceTabViewModel> Tabs { get; } = [];

    public WorkspaceTabViewModel? ActiveTab
    {
        get => _activeTab;
        set
        {
            if (ReferenceEquals(_activeTab, value))
            {
                return;
            }

            // Plan 47 CB-46 (#1999, Codex round 2): the outgoing tab stops being
            // this group's shown tab, so a reading-mode switch's ask for the
            // 2,000-block notice goes. A split or a collapse mounts the group's
            // view again without coming here, and the ask stays.
            _activeTab?.Reading?.WithdrawNoticeRequest();
            _activeTab?.Deactivate();
            if (SetField(ref _activeTab, value))
            {
                _owner.Activate(this, value);
            }
        }
    }

    internal void RestoreActive(WorkspaceTabViewModel? tab)
    {
        _activeTab = tab;
        OnPropertyChanged(nameof(ActiveTab));
    }

    /// <summary>W7-7 PR 3 (#1246, R-4; codex PR 3 round 8, OD-9): the tab's
    /// name as this group's tab strip reads it — its title among the group's
    /// tabs, told apart by path and then place, with its unsaved and missing
    /// states — the ONE spoken-name authority for a tab. The strip declares
    /// the same rule (NamePath Title, DistinguisherPath Path, Noun tab,
    /// StatePath SpokenState); every announcement that names a tab (focus,
    /// close, reopen, the tab bar, the editor pane) speaks this, so two tabs
    /// the strip reads apart are never announced alike. A tab the group does
    /// not hold reads its bare title.</summary>
    public string SpokenNameOf(WorkspaceTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        int index = -1;
        for (int position = 0; position < Tabs.Count && index < 0; position++)
        {
            if (ReferenceEquals(Tabs[position], tab))
            {
                index = position;
            }
        }
        return index < 0
            ? tab.Title
            : SiblingNames.Compose(
                [.. Tabs.Select(item => (string?)item.Title)],
                [.. Tabs.Select(item => (string?)item.Path)],
                "tab",
                [.. Tabs.Select(item => (string?)item.SpokenState)])[index];
    }
}

internal sealed class WorkspacePaneNodeViewModel : BindableBase
{
    private double _weight = 1;

    public WorkspacePaneNodeViewModel(WorkspaceGroupViewModel group)
    {
        Group = group;
    }

    public WorkspacePaneNodeViewModel(string axis)
    {
        Axis = axis;
    }

    public WorkspaceGroupViewModel? Group { get; }
    public string? Axis { get; }
    public bool IsGroup => Group is not null;
    public bool IsSplit => Group is null;
    public bool IsHorizontal => Axis == "horizontal";
    public ObservableCollection<WorkspacePaneNodeViewModel> Children { get; } = [];

    public double Weight
    {
        get => _weight;
        set => SetField(ref _weight, Math.Clamp(
            value,
            WorkspacePersistence.MinGroupWeight,
            1));
    }
}

/// <summary>
/// W1 workspace host: state transitions stay in this model; WPF renders native
/// TabControl peers and recursively arranged split groups.
/// </summary>
internal sealed partial class WorkspaceViewModel : BindableBase, IDisposable
{
    private readonly VaultSession _session;
    /// <summary>The vault's absolute root — the one place that composes
    /// an absolute path from a vault-relative one (W6-1 PR A: the canvas
    /// media hand-off to the shell).</summary>
    private readonly string _vaultRoot;
    private readonly Action<A11yEvent> _announce;
    /// <summary>W6-1 PR A (contract A5): the canvas coalescer's post
    /// seam. It queues RENDERED lines — the window's winner is decided
    /// after the render — so it cannot use the event seam above.</summary>
    private readonly Action<RenderedAnnouncement> _announceRendered;
    private readonly Panels.TaskIndexRepairCoordinator _taskIndexRepairs;
    /// <summary>#1280: every tab's saves, serialized per canonical path,
    /// with the workers tracked for teardown's join.</summary>
    private readonly WorkspaceSaveCoordinator _saves =
        new(System.Windows.Threading.Dispatcher.CurrentDispatcher);
    private readonly Func<WorkspaceTabViewModel, WorkspaceItemState, WorkspaceDirtyNavigationDecision>
        _dirtyNavigationDecision;
    private readonly Func<WorkspaceTabViewModel, WorkspaceDirtyNavigationDecision>
        _dirtyCloseDecision;
    private WorkspaceLeafOption _activeLeaf;
    private bool _isRightPaneVisible = true;
    private readonly bool _startInteractionBackgroundWork;

    /// <summary>The window's answers for F6 (W7-6); null until the window
    /// attaches, in which case a press does nothing. Collaborator state,
    /// not a verb — it sat in the command block by accident (final
    /// review, #1240).</summary>
    internal IShellRegionHost? ShellRegionHost { get; set; }

    /// <summary>W4-6 (#738): the per-source Bases document registry —
    /// one document per byte-exact path, shared by every tab on that
    /// source (contract C3). Documents whose last tab closed are shut
    /// down by <see cref="ReleaseUnreferencedBaseDocuments"/> at every
    /// tab-close funnel, and the whole registry at Dispose (INV-2).</summary>
    private readonly Dictionary<string, Bases.BaseDocumentViewModel> _baseDocuments =
        new(StringComparer.Ordinal);

    /// <param name="seedRow">W7-7 PR 7 (#1252, R-9 over R-5), codex's
    /// merge-delta check (finding 2): the rescan's re-seat seeds a document
    /// constructed here with the retired document's reader row — its
    /// identity, PR 3's row key (the note's path, and a task's place in it)
    /// — so the surfaces' first publication reconciles its selection onto
    /// that row, as a rename's retarget carries a board's (CD-32). Plan 47
    /// CB-35b (#2070), the lead's R2: a base's rename seeds it the same way
    /// (<see cref="RetargetBaseDocuments"/>).</param>
    /// <param name="seedColumn">Plan 47 CB-35b (#2070), the lead's ruling on
    /// the red team's R4-1: the retired document's record of the reader's
    /// column, which rides with <paramref name="seedRow"/>. Both are set on a
    /// document constructed here before anything can read them: before the
    /// load, and before the caller attaches the document, whose surface lands
    /// the keys on the reader's row in the reader's column. A document the
    /// registry already holds keeps its own row and column alike.</param>
    internal Bases.BaseDocumentViewModel BaseDocumentFor(
        string path,
        bool load = true,
        BasesRow? seedRow = null,
        (string Header, int Index)? seedColumn = null,
        IReadOnlyList<(string Source, string Destination)>? seedMoves = null,
        IReadOnlyList<string>? seedRowPaths = null)
    {
        string key = "file:" + path;
        if (!_baseDocuments.TryGetValue(key, out Bases.BaseDocumentViewModel? document))
        {
            document = new Bases.BaseDocumentViewModel(
                _session,
                path,
                _announce,
                synchronousForTests: !_startInteractionBackgroundWork);
            _baseDocuments[key] = document;
            InstallBaseDocumentSeams(document);
            // The red team's round 6 m-1: the seeded moves are numbered again for this document,
            // and the seeded row is current through all of them.
            document.SeedFromRename(seedRow, seedMoves ?? []);
            document.ReadersColumn = seedColumn;
            document.RowPathsBeforeTheMoves = seedRowPaths ?? [];

            // W7-7 PR 7 (codex PR 7 round 5, fix 3): a caller that loads the
            // document itself (the rescan's re-seat) constructs it unloaded.
            if (load)
            {
                document.Load();
            }
        }
        return document;
    }

    internal Bases.BaseDocumentViewModel BaseDocumentForSavedQuery(string id, string name)
    {
        string key = "query:" + id;
        if (!_baseDocuments.TryGetValue(key, out Bases.BaseDocumentViewModel? document))
        {
            document = Bases.BaseDocumentViewModel.ForSavedQuery(
                _session,
                id,
                name,
                _announce,
                synchronousForTests: !_startInteractionBackgroundWork);
            _baseDocuments[key] = document;
            InstallBaseDocumentSeams(document);
            document.Load();
        }
        return document;
    }

    private void ReleaseUnreferencedBaseDocuments()
    {
        if (_baseDocuments.Count == 0)
        {
            return;
        }
        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            if (tab.IsBase)
            {
                live.Add("file:" + tab.Path);
            }
            else if (tab.Item.Kind == WorkspaceItemKind.SavedQuery
                && tab.Item.Id is { Length: > 0 } id)
            {
                live.Add("query:" + id);
            }
        }
        foreach (string key in _baseDocuments.Keys.Where(k => !live.Contains(k)).ToList())
        {
            Bases.BaseDocumentViewModel retired = _baseDocuments[key];
            retired.Shutdown();
            TrackRetiredBasesWork(retired.WhenHandleClosed());
            _baseDocuments.Remove(key);
        }
    }

    public WorkspaceViewModel(
        VaultSession session,
        string vaultRoot,
        Func<IReadOnlyList<string>> expandedDirectoryPaths,
        Action<A11yEvent> announce,
        Func<WorkspaceTabViewModel, WorkspaceItemState, WorkspaceDirtyNavigationDecision>?
            dirtyNavigationDecision = null,
        Func<WorkspaceTabViewModel, WorkspaceDirtyNavigationDecision>?
            dirtyCloseDecision = null,
        bool? startInteractionBackgroundWork = null,
        AppPreferencesStore? preferencesStore = null,
        Func<string, bool>? externalOpener = null,
        Action<RenderedAnnouncement>? announceRendered = null,
        Func<int>? lifecycleGeneration = null,
        HotExitStoreHost? hotExitHost = null,
        HotExitOpen? hotExitOpen = null)
    {
        _hotExitOpen = hotExitOpen ?? HotExitOpen.None(null);
        _hotExitHost = hotExitHost ?? HotExitStoreHost.Shared;
        _session = session;
        _persistence = new WorkspacePersistence(vaultRoot, root: VaultRootAnchor.Of(session));
        _vaultRoot = vaultRoot;
        _expandedDirectoryPaths = expandedDirectoryPaths;
        _announce = announce;
        _announceRendered = announceRendered ?? (_ => { });
        // Rule A / AD-8 (IPB-1): the lifecycle's generation is a
        // CONSTRUCTION input — the restore below can seat a persisted graph
        // tab and start its first load before this constructor returns, and
        // that load's token must carry the generation the lifecycle will
        // compare it against. A host without a lifecycle reads a constant.
        LifecycleGeneration = lifecycleGeneration ?? (static () => 0);
        // Unspecified = the host decides (#1129). Background
        // interaction work needs a UI thread to come back to: every
        // panel's publish posts to the SynchronizationContext captured
        // at construction, and only WPF's dispatcher context serializes
        // those posts with this thread. Headless — a null context, or a
        // test host's pool-dispatching one — runs the work INLINE
        // instead; otherwise publishes race the constructing thread
        // (HistoryViewModel's reload publish enumerated _loaded while a
        // tab switch on the test thread cleared it — intermittent on
        // CI, in a fact that never touched the panel). An EXPLICIT
        // value is honored either way: a fact that wants production
        // scheduling headlessly says so (the citation interleaving
        // suite) and owns the drain/seam discipline that makes it safe.
        _startInteractionBackgroundWork = startInteractionBackgroundWork
            ?? SlateWindows.Panels.PanelWorkScheduler.CurrentContextIsUiDispatcher();
        _dirtyNavigationDecision = dirtyNavigationDecision
            ?? ((_, _) => WorkspaceDirtyNavigationDecision.Cancel);
        _dirtyCloseDecision = dirtyCloseDecision
            ?? (_ => WorkspaceDirtyNavigationDecision.Cancel);
        // WB-16 (#1305): the seams are read through lambdas, so a fact can
        // set them after construction.
        RailSettle = new RailSettle(
            System.Windows.Threading.Dispatcher.CurrentDispatcher,
            () => RailSettleInterval(),
            key => RailKeyIsDown(key),
            OnLeafSettled);
        EditorPreferences = new EditorPreferencesViewModel(
            _announce, preferencesStore: preferencesStore);
        // W6-1 PR C (#745), contract C13: app-level canvas verbosity,
        // read live by every open canvas document.
        CanvasPreferences = new Canvas.CanvasPreferencesViewModel(preferencesStore);
        // Math prefs are session-honored (get_math_blocks reads them on
        // every call): apply the persisted values once at construction,
        // then on every change re-render any open reading projections
        // (nothing else re-fetches the math artifact — no text changed).
        _session.SetMathPrefs(EditorPreferences.CurrentMathPrefs);
        EditorPreferences.MathPrefsChanged += prefs =>
        {
            _session.SetMathPrefs(prefs);
            foreach (WorkspaceTabViewModel tab in
                Groups.SelectMany(group => group.Tabs))
            {
                tab.Reading?.InvalidateForPrefsChange();
            }
        };
        // WB-21b (#1526): every Reading model reads the code preamble
        // verbosity per build; a change re-projects the open ones.
        EditorPreferences.CodePreambleVerbosityChanged += () =>
        {
            foreach (WorkspaceTabViewModel tab in
                Groups.SelectMany(group => group.Tabs))
            {
                tab.Reading?.InvalidateForPrefsChange();
            }
        };
        _activeLeaf = Leaves[0];
        // ONE repair quarantine shared by every task surface
        // (adversarial round 15): a path whose post-write index
        // repair failed is known stale, and no surface may query it
        // past another surface's quarantine.
        _taskIndexRepairs = new Panels.TaskIndexRepairCoordinator(session);
        // The right-pane link/structure leaves (W4-2). Constructed
        // BEFORE Restore so the activation funnels can sync into it.
        Panels = new Panels.RightPanePanelsViewModel(
            session,
            announce,
            (path, target) =>
            {
                bool navigated = false;
                RunWorkspaceMutation(() => navigated = OpenPathCore(path, target));
                // A note that could not load already said so: the leaf
                // speaks no "Opened" over it.
                return navigated && !LandedOnAFailedLoad;
            },
            _externalOpener = externalOpener ?? DefaultExternalOpener,
            (anchor, resolvedText) =>
            {
                WorkspaceGroupViewModel group = ActiveGroup;
                WorkspaceTabViewModel? tab = group.ActiveTab;
                _ = tab?.NavigateToAnchor(
                    anchor,
                    resolvedText,
                    _announce,
                    () => ReferenceEquals(ActiveGroup, group)
                        && ReferenceEquals(group.ActiveTab, tab));
            },
            TogglePanelTask,
            ScrollToPanelTaskIfCurrent,
            repairs: _taskIndexRepairs,
            synchronousForTests: !_startInteractionBackgroundWork);
        // The vault-wide Tasks Review leaf (W4-3): vault-lifetime
        // state, deliberately NOT keyed on the active note. Its direct
        // toggle joins the note's save chain (plan 47 CB-9a, #1889), so
        // it is handed the workspace's coordinator.
        TasksReview = new Panels.TasksReviewViewModel(
            session,
            announce,
            TryActivateTaskRow,
            (togglePath, toggleTask, toggleHash) =>
                TryToggleTaskInOpenTab(togglePath, toggleTask, toggleHash, atItsTurn: false).Route,
            _saves,
            repairs: _taskIndexRepairs,
            synchronousForTests: !_startInteractionBackgroundWork,
            // Plan 47 CB-46 (#1955, 6934738955.5): the route at the direct
            // toggle's turn, whose tab toggles inside the review's ticket.
            toggleViaOpenTabAtItsTurn: (togglePath, toggleTask, toggleHash) =>
                TryToggleTaskInOpenTab(togglePath, toggleTask, toggleHash, atItsTurn: true));
        // Round 3: a tab can open for a file BETWEEN the review's
        // NoOpenTab route decision and its direct write landing —
        // the workspace re-checks at write completion. Round 17:
        // that raced-open tab's NOTE PANEL can also have finished a
        // pre-write read — NoteSaved re-snapshots it (and ignores
        // non-active paths).
        // Both steps are attempted (plan 47 CB-9a; codex round 1): the
        // sentence a stale tab is told may throw, and the note panel is
        // still re-snapshotted.
        TasksReview.DiskWriteLanded = (path, newContentHash) =>
            AdmittedPublication.RunEvery(
                () => ReconcileTabsAfterDirectTaskWrite(path, newContentHash),
                () => NotePersisted(path));
        // Round 15: a repair landing inside a review load worker
        // refreshes the note panel too — both surfaces converge.
        TasksReview.RepairLanded = path => NotePersisted(path);
        // W4-5: the citations suite. Citations is note-scoped (fed by
        // SyncPanels); Bibliography is vault-scoped and loads lazily
        // on rail reveal. Both must exist before Restore/SyncPanels so
        // the first note selection can publish into them.
        Citations = new Panels.CitationsPanelViewModel(
            session, announce, synchronousForTests: !_startInteractionBackgroundWork);
        Bibliography = new Panels.BibliographyViewModel(
            session, synchronousForTests: !_startInteractionBackgroundWork);
        // W6-2 PR B (B-1; A-10 as amended, BD-12): the workspace's one
        // graph relay FIRST, then the Connections leaf's document — BEFORE
        // Restore and the first SyncPanels so the root follow reaches it —
        // and the seeded initial mount (rule C, Term 3(a)).
        _graphRelay = NewGraphRelay();
        // W6-2 PR B2 (B2-1; A-1 and spec R-B as amended by the owner on
        // 2026-09-06): the workspace's ONE view state, beside the relay,
        // handed to the graph document and the leaf, dropped with the
        // workspace — the instance census counts this one construction.
        _graphViewState = NewGraphViewState();
        // W6-2 PR C (C-9, C-10): the ONE preferences object, read at
        // construction (the mac's eager load), seeding the view state through
        // the one mapper; a level change drops the relay's pending row line.
        _graphPreferences = NewGraphPreferences();
        _graphPreferences.VerbosityChanged += () => _graphRelay.DropPendingNavigation();
        _graphViewState.ApplyQuery(GraphPreferencesViewModel.VisibilityQueryOf(_graphPreferences.CurrentConfig.Filters));
        _graphViewState.Groups = _graphPreferences.CurrentConfig.Groups;
        // W6-2 PR D (rule M, Term M1; C-D6 closed): the persisted mode seeds
        // the view state — a persisted `diagram` is restored; the writers
        // census names this line and the document's SetMode alone.
        _graphViewState.Mode = _graphPreferences.CurrentConfig.Mode;
        // W6-2 PR E (Term I6; E-12 i): the ONE inspector view model, after
        // the preferences and the view state and before the navigator and
        // the graph document — the instance census counts this one
        // construction; it holds no copy of either source.
        _graphInspector = NewGraphInspector();
        // W6-2 PR C (C-1): the ONE navigator, after the view state and the
        // preferences and before the first document and the leaf — the
        // instance census counts this one construction.
        _graphNavigator = NewGraphNavigator();
        Connections = NewConnectionsLeaf();
        SeedInitialConnectionsMount();
        // W4-7: the history document — note-scoped (fed by SyncPanels),
        // silent on its own (HINV-4); flows live in the History
        // coordinator partial. The compare-vs-current hash: a markdown
        // tab supplies its loaded buffer hash (the mac
        // currentNoteContentHash); every OTHER path-backed kind rides
        // the loaded list's head hash — H12 forbids extension
        // special-casing, so per-row Compare works on .canvas/.base
        // histories too.
        History = new Panels.HistoryViewModel(
            session, synchronousForTests: !_startInteractionBackgroundWork);
        History.CurrentContentHashProvider = () =>
            ActiveGroup.ActiveTab is { } historyTab
            && IsPathBacked(historyTab.Item)
            && string.Equals(historyTab.Path, History.Path, StringComparison.Ordinal)
                ? (historyTab.IsMarkdown
                    ? historyTab.SavedContentHash
                    : History.HeadContentHash)
                : null;
        History.ShowChangesSinceOpen =
            EditorPreferences.HistoryShowChangesSinceOpen;
        EditorPreferences.HistoryShowChangesSinceOpenChanged +=
            enabled => History.ShowChangesSinceOpen = enabled;
        InstallHistorySeams();
        // W4-8: the sync-diagnostics document — VAULT-scoped, so it is
        // fed by neither SyncPanels nor any note funnel (SDINV-7: the
        // trigger set is {vault open, explicit refresh, watcher fire}).
        // The initial probe is deliberately NOT started here: SD4
        // requires arm-then-probe, so the vault lifecycle fires the
        // first Reload after the marker watcher is live.
        SyncDiagnostics = new Panels.SyncDiagnosticsViewModel(
            session, synchronousForTests: !_startInteractionBackgroundWork);
        InstallSyncDiagnosticsSeams();
        // Both leaves read through the session's bibliography sources,
        // so neither may query before seeding SETTLES — and the
        // bibliography also branches on how it settled.
        // BOTH leaves branch on the outcome, not just wait for it: a
        // failed seed must stop either of them presenting core's
        // surviving previous-session data as authoritative.
        Citations.AttachSeed(_bibliographySeed);
        Bibliography.AttachSeed(_bibliographySeed);
        // Seed the vault's bibliography ONCE per open, BEFORE the first
        // note selection can start a citation render. Silent on both
        // success and failure — the leaf's notice region is the
        // surface (W4-5 contract 5).
        SeedBibliographySources(synchronousForTests: !_startInteractionBackgroundWork);
        // #1934: core plans the restore (plan 43 PR 29 §7) on the vault's load
        // worker, over the layout read there, and the host maps the plan onto
        // its tab ids. Only a workspace no load built plans here, over its own
        // read.
        IOException? layoutHeld = _hotExitOpen.LayoutHeld;
        HotExitAdoptedPlan hotExitPlan = _hotExitOpen.Plan
            ?? HotExitAdoptedPlan.For(_hotExitHost, session, _hotExitOpen, _persistence.Load(out layoutHeld));
        // A layout read that gave up on a sharing violation left the layout
        // unknown: this session writes none over it (PersistCore).
        _layoutHeld = layoutHeld;
        // The writer keeps the open's key and epoch, not the plan's texts.
        _hotExitOpen = _hotExitOpen with { Layout = null, LayoutHeld = null, Plan = null };
        _hotExitPlan = hotExitPlan;
        (_root, _activeGroup) = Restore(hotExitPlan.Layout);
        _hotExitPlan = null;
        InstallHotExit(hotExitPlan);
        SyncPanels();
        // W6-2 PR B (rule C, Term 3(a), B-1): the first sync was the initial
        // value, not a change; launch with the pane visible and the leaf
        // active is the seeded mount's ONE load, consumed here.
        FinishConnectionsConstruction();

        // Plan 47 CB-46 (#2249): the reader's close commands (Ctrl+W, Ctrl+F4, a tab's close
        // button, Close Tab in the palette and the menus) land the keys in the next tab.
        CloseTabCommand = new RelayCommand(
            parameter => RunWorkspaceMutation(() => CloseTab(parameter, landTheKeys: true)),
            parameter => parameter is WorkspaceTabViewModel);
        CloseActiveTabCommand = new RelayCommand(
            _ => RunWorkspaceMutation(() => CloseTab(ActiveGroup.ActiveTab, landTheKeys: true)),
            _ => ActiveGroup.ActiveTab is not null);
        DuplicateTabCommand = new RelayCommand(
            _ => RunWorkspaceMutation(DuplicateActiveTab),
            _ => ActiveGroup.ActiveTab is { Item.Kind: not WorkspaceItemKind.Graph });
        ReopenClosedTabCommand = new RelayCommand(
            _ => RunWorkspaceMutation(ReopenClosedTab),
            _ => _closedTabs.Count > 0);
        ToggleReadingModeCommand = new RelayCommand(
            _ => RunWorkspaceMutation(ToggleActiveViewMode),
            _ => ActiveGroup.ActiveTab?.IsMarkdown == true);
        // WB-22 (#1112): the palette's steps. The palette holds focus while
        // it runs, so they act on the active tab's open bar; the keys go
        // through FindInNoteKeyRoute, which reads the focused note instead.
        FindNextInNoteCommand = new RelayCommand(
            _ => ActiveGroup.ActiveTab?.FindInNote.Next(),
            _ => ActiveGroup.ActiveTab?.FindInNote is { IsOpen: true });
        FindPreviousInNoteCommand = new RelayCommand(
            _ => ActiveGroup.ActiveTab?.FindInNote.Previous(),
            _ => ActiveGroup.ActiveTab?.FindInNote is { IsOpen: true });
        MoveTabLeftCommand = new RelayCommand(
            _ => RunWorkspaceMutation(() => MoveActiveTab(-1)),
            _ => CanMoveActiveTab(-1));
        MoveTabRightCommand = new RelayCommand(
            _ => RunWorkspaceMutation(() => MoveActiveTab(1)),
            _ => CanMoveActiveTab(1));
        NextTabCommand = new RelayCommand(
            _ => RunWorkspaceMutation(() => CycleTab(1)),
            _ => ActiveGroup.Tabs.Count > 1);
        PreviousTabCommand = new RelayCommand(
            _ => RunWorkspaceMutation(() => CycleTab(-1)),
            _ => ActiveGroup.Tabs.Count > 1);
        SplitRightCommand = new RelayCommand(
            _ => RunWorkspaceMutation(() => SplitActive("horizontal")),
            _ => CanSplitActive());
        SplitDownCommand = new RelayCommand(
            _ => RunWorkspaceMutation(() => SplitActive("vertical")),
            _ => CanSplitActive());
        ClosePaneCommand = new RelayCommand(
            _ => RunWorkspaceMutation(CloseActivePane),
            _ => Groups.Count > 1);
        FocusPaneLeftCommand = new RelayCommand(_ => FocusDirectionalPane("horizontal", -1), _ => true);
        FocusPaneRightCommand = new RelayCommand(_ => FocusDirectionalPane("horizontal", 1), _ => true);
        FocusPaneAboveCommand = new RelayCommand(_ => FocusDirectionalPane("vertical", -1), _ => true);
        FocusPaneBelowCommand = new RelayCommand(_ => FocusDirectionalPane("vertical", 1), _ => true);
        // W7-6 (#1240): F6 / Shift+F6 cycle SHELL REGIONS, not editor
        // splits (Ctrl+Alt+Arrows keep the splits). Always executable: the
        // ring exists whenever the workspace does; the modal no-op is
        // decided per press, not by CanExecute.
        FocusNextPaneCommand = new RelayCommand(_ => CycleShellRegion(1), _ => true);
        FocusPreviousPaneCommand = new RelayCommand(_ => CycleShellRegion(-1), _ => true);
        GrowPaneCommand = new RelayCommand(_ => ResizeActivePane(0.05), _ => Groups.Count > 1);
        ShrinkPaneCommand = new RelayCommand(_ => ResizeActivePane(-0.05), _ => Groups.Count > 1);
        SaveActiveCommand = new RelayCommand(_ => SaveActive(), _ => ActiveGroup.ActiveTab?.IsMarkdown == true);
        ToggleRightPaneCommand = new RelayCommand(_ => ToggleRightPane(), _ => true);
        OpenTasksReviewCommand = new RelayCommand(_ => OpenTasksReview(), _ => true);
    }

    public event EventHandler<string>? FileOpened;

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094): an open of a path was asked. Raised
    /// before the dirty-tab gate, whose dialog runs a modal loop, so the Files
    /// sidebar takes the open's place among its intents at the gesture, and work
    /// published inside the loop finds it there. Every ask is answered once, by
    /// <see cref="OpenAnswered"/>.</summary>
    public event EventHandler<string>? OpenAsked;

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094): the open <see cref="OpenAsked"/>
    /// announced has ended: opened (after <see cref="FileOpened"/>), refused (the
    /// gate's Cancel, a failed save, a failed load) or thrown. An open asked inside
    /// the gate's loop is answered before the open whose gate it is.</summary>
    public event EventHandler<(string Path, bool Opened)>? OpenAnswered;
    public event EventHandler<string>? EditorTagActivated;

    /// <summary>W5-2 SD-4: a reading-view tag activation, bound for the
    /// tag-scoped search overlay (the lifecycle subscribes). Split from
    /// <see cref="EditorTagActivated"/> — see
    /// <see cref="WorkspaceTabViewModel.ActivateTagFromReading"/> for
    /// why the two gestures no longer share a seam.</summary>
    public event EventHandler<string>? ReadingTagActivated;

    public static IReadOnlyList<WorkspaceLeafOption> Leaves { get; } =
    [
        // DS-16: the icons are Kit.jsx:54-56's, with the owner's four changes (DSD19).
        new("outline", "Outline", "\uE8FD"),
        new("backlinks", "Backlinks", Drawing: LeafDrawings.Backlinks),
        new("outgoingLinks", "Outgoing links", "\uE71B", GlyphTurn: -45),
        new("connections", "Connections", "\uF003"),
        // W6-2 PR E (Term I1): the graph inspector's leaf, its title T37.
        new("inspector", GraphPhrase.InspectorName, "\uF22C"),
        new("embeds", "Embeds", "\uE8A1"),
        new("math", "Math", "\uE8EF"),
        new("code", "Code", "\uE943"),
        new("diagrams", "Diagrams", Drawing: LeafDrawings.Diagrams),
        new("tasks", "Tasks", "\uE9D5"),
        new("tasksReview", "Tasks Review", "\uE73A"),
        new("history", "History", "\uE81C"),
        new("citations", "Citations", "\uE82D"),
        new("bibliography", "Bibliography", "\uE8F1"),
        new("queries", "Queries", "\uE71C"),
        new("basesDock", "Base dock", "\uE8A9"),
        new("syncDiagnostics", "Sync", "\uE895"),
    ];
    public IReadOnlyList<WorkspaceLeafOption> LeafOptions => Leaves;

    /// <summary>DS-16 (DSD8): how many leaves the strip holds, the design's six slots
    /// less More panels. Fixed, so a reader hears the same count at any size.</summary>
    internal const int StripCount = 5;

    /// <summary>DS-16: the strip's leaves, the first five.</summary>
    public static IReadOnlyList<WorkspaceLeafOption> StripLeaves { get; } = [.. Leaves.Take(StripCount)];

    /// <summary>The strip's rows, through the workspace as <see cref="LeafOptions"/> is,
    /// so a window with no workspace has none.</summary>
    public IReadOnlyList<WorkspaceLeafOption> StripLeafOptions => StripLeaves;

    /// <summary>DS-16: the More panels menu's leaves, the other twelve.</summary>
    public static IReadOnlyList<WorkspaceLeafOption> MoreLeaves { get; } = [.. Leaves.Skip(StripCount)];

    /// <summary>DS-16: the strip's selection. The open leaf when the strip holds it,
    /// else null, so the list is never handed an item it doesn't hold; and null never
    /// writes back over the open leaf. <see cref="ActiveLeaf"/> stays the one truth.</summary>
    public WorkspaceLeafOption? StripLeaf
    {
        get => StripLeaves.Contains(_activeLeaf) ? _activeLeaf : null;
        set
        {
            if (value is not null)
            {
                ActiveLeaf = value;
            }
        }
    }

    /// <summary>DS-16: the open leaf's title when it lives in More panels, else null.
    /// The button's item status, so a reader can tell from it what's open.</summary>
    public string? MoreLeafTitle => StripLeaves.Contains(_activeLeaf) ? null : _activeLeaf.Title;

    /// <summary>DS-16: More panels' name, from core: "More panels", or "More panels,
    /// Tasks open" while the menu's Tasks is open. NVDA doesn't read a button's item
    /// status, so the open panel is in the name (the DS-16 pass).</summary>
    public string MorePanelsName => SlateUniffiMethods.MorePanelsName(MoreLeafTitle);
    public EditorPreferencesViewModel EditorPreferences { get; }

    /// <summary>W6-1 PR C (#745): the canvas announcement verbosity
    /// (t0 §1.2), read live at every canvas announce.</summary>
    public Canvas.CanvasPreferencesViewModel CanvasPreferences { get; }

    /// <summary>The W4-2 link/structure leaf data (backlinks, outgoing
    /// links, outline, embeds).</summary>
    /// <summary>Whether interaction work runs in the background (the
    /// dispatcher-hosted app) or inline (every headless host) — the
    /// #1129 rule, pinned by PanelThreadingDisciplineTests.</summary>
    internal bool StartsInteractionBackgroundWorkForTests =>
        _startInteractionBackgroundWork;

    public Panels.RightPanePanelsViewModel Panels { get; }

    public Panels.TasksReviewViewModel TasksReview { get; }

    /// <summary>W4-5: the note-scoped citations leaf.</summary>
    public Panels.CitationsPanelViewModel Citations { get; }

    /// <summary>W4-5: the vault-scoped bibliography leaf.</summary>
    public Panels.BibliographyViewModel Bibliography { get; }

    /// <summary>Re-derive the panels' active note from the workspace —
    /// called from every activation funnel (tab activation, pane focus,
    /// workspace mutations). Same-path calls are no-ops in the panels
    /// VM, so over-calling is safe and refetch-free.</summary>
    internal void SyncPanels()
    {
        // Plan 47 CB-46 (#1989): a follow owed to a tab goes with the tab's
        // close and with a move of its path. The close of a tab behind the
        // shown one does not sync, so its entry goes at the next sync.
        foreach ((WorkspaceTabViewModel owedTab, string stored) in _leafFollowsOwed.ToArray())
        {
            if (GroupOf(owedTab) is null || !string.Equals(owedTab.Path, stored, StringComparison.Ordinal))
            {
                _ = _leafFollowsOwed.Remove(owedTab);
            }
        }
        FollowActiveTitle();
        // W4-6: the dock follows the active note (contract C12).
        BasesDockFollowActiveNote();
        Panels.NoteChanged(
            ActiveGroup.ActiveTab is { IsMarkdown: true } tab ? tab.Path : null);
        // W4-5: the citations leaf follows the same active-note funnel;
        // same-path calls are no-ops, so over-calling is refetch-free.
        Citations.NoteChanged(
            ActiveGroup.ActiveTab is { IsMarkdown: true } citedTab ? citedTab.Path : null);
        // WB-23 (#1314): a parked Ctrl+Shift+J belongs to the note it asked
        // about; the first change away from that note drops it.
        DropParkedSummaryIfNoteChanged();
        // W6-2 PR B (rule C, Terms 3(d)/(g); B-19 iv): the Connections
        // leaf's root follows the same funnel — recorded inside a mutation,
        // reconciled once at its boundary; immediate outside one.
        SyncConnectionsRoot();
        // W4-7: history follows ANY path-backed tab (contract H12 — no
        // extension filtering; .canvas/.base histories are first-class).
        History.NoteChanged(
            ActiveGroup.ActiveTab is { } historyTab
            && IsPathBacked(historyTab.Item)
                ? historyTab.Path
                : null);
        // W4-4: the properties header attaches at activation, in the
        // Reading posture — background work in the app, inline in
        // tests (the flag decides the VM's mode at first creation,
        // so a test's later EnsureActiveTabProperties call gets the
        // same synchronous instance).
        EnsureActiveTabProperties(
            synchronousForTests: !_startInteractionBackgroundWork);
        // W6-2 PR A (rule L, Term 1): the graph follows the effective tab
        // through THIS funnel and nothing else.
        GraphFollowActiveTab();
    }

    /// <summary>External links launch through the shell (the default
    /// browser / mail client); the panels VM allowlists schemes before
    /// this runs.</summary>
    private static bool DefaultExternalOpener(string target)
    {
        try
        {
            _ = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(target)
                {
                    UseShellExecute = true,
                });
            return true;
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception
                or InvalidOperationException
                or System.IO.FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>W7-7 PR 4b (#1247; the sweep's G21, AR-59): whether the leaf
    /// is being chosen by an arrow on the rail — the rail's row, taking the
    /// keys, names the leaf, and the authored line would repeat it. The
    /// window answers; null (no window) answers no.</summary>
    internal Func<bool>? IsChoosingLeafByArrow { get; set; }

    private bool _choosingFromMorePanels;

    /// <summary>DS-16: a pick from More panels. The same switch as any route but
    /// silent: the menu gives the keys back to the button, whose name says the
    /// panel is open, so the "… panel." line would repeat it (Codex round 4).</summary>
    internal void ChooseFromMorePanels(WorkspaceLeafOption leaf)
    {
        _choosingFromMorePanels = true;
        try
        {
            ActiveLeaf = leaf;
        }
        finally
        {
            _choosingFromMorePanels = false;
        }
    }

    /// <summary>WB-16 (#1305): the rail arrows' settle. An arrow commits the
    /// leaf at once and defers its reload, the queries refresh and the
    /// workspace write to the settle (<see cref="OnLeafSettled"/>); the window
    /// forwards the rail's presses, releases and focus loss.</summary>
    internal RailSettle RailSettle { get; }

    /// <summary>The settle's poll interval, a backstop for a release the
    /// rail never saw.</summary>
    internal Func<TimeSpan> RailSettleInterval { get; set; } = static () => TimeSpan.FromMilliseconds(250);

    /// <summary>Whether a key is down in the thread's key state, which a
    /// release the seal took still updates.</summary>
    internal Func<Key, bool> RailKeyIsDown { get; set; } = Keyboard.IsKeyDown;

    /// <summary>Each workspace write, after it lands (test-only).</summary>
    internal Action<WorkspaceSnapshot>? PersistedForTests { get; set; }

    /// <summary>The Queries leaf's refreshes (test-only).</summary>
    internal int BaseQueriesRefreshCountForTests { get; private set; }

    /// <summary>The arrows settled on <paramref name="leaf"/>: its deferred
    /// work runs once — only if it is still the shown leaf (a non-arrow route
    /// that chose another meanwhile did its own work) and the workspace is
    /// live.</summary>
    private void OnLeafSettled(WorkspaceLeafOption leaf)
    {
        if (_workspaceDisposed || !ReferenceEquals(ActiveLeaf, leaf))
        {
            return;
        }

        if (string.Equals(leaf.Id, "queries", StringComparison.Ordinal))
        {
            RefreshBaseQueries();
        }

        if (string.Equals(leaf.Id, "history", StringComparison.Ordinal))
        {
            RefreshRevealedHistory();
        }

        Persist();
    }

    public WorkspaceLeafOption ActiveLeaf
    {
        get => _activeLeaf;
        set
        {
            if (value is not null && SetField(ref _activeLeaf, value))
            {
                OnPropertyChanged(nameof(StripLeaf));
                OnPropertyChanged(nameof(MoreLeafTitle));
                OnPropertyChanged(nameof(MorePanelsName));
                NotifyEmptyPanelLine();
                bool byArrow = IsChoosingLeafByArrow?.Invoke() == true;
                // Silent on the rail's arrow route (G21, AR-59), on a pick from
                // More panels (DS-16), whose button takes the keys back and names
                // the panel, and under Show History Panel, which says its own
                // "History panel." (46-22): each way, the line would say it twice.
                if (!byArrow && !_choosingFromMorePanels && !_showingHistoryPanel)
                {
                    _announce(new A11yEvent.LeafPanelShown(value.Title));
                }
                // W6-2 PR E (Term I2): the inspector toggle's checked state follows.
                NotifyGraphInspectorShownChanged();
                // Rail reveal of the review is an idempotent snapshot
                // load (mac ensureVaultTasksLoaded); only the review
                // COMMAND forces a fresh page.
                if (string.Equals(value.Id, "tasksReview", StringComparison.Ordinal))
                {
                    TasksReview.EnsureLoaded();
                }
                // W4-5: same idempotent-reveal posture — revealing the
                // bibliography must never re-query the whole vault.
                if (string.Equals(value.Id, "bibliography", StringComparison.Ordinal))
                {
                    Bibliography.EnsureLoaded();
                }
                // W4-6: revealing the queries leaf refreshes its lists
                // (the mac onAppear refresh) - idempotent reads only.
                if (!byArrow && string.Equals(value.Id, "queries", StringComparison.Ordinal))
                {
                    RefreshBaseQueries();
                }
                // W4-7: the reveal refresh (contract H11) — page-one
                // reload of the active note's list, idempotent; the
                // ShowHistoryPanel command covers the already-active
                // re-invoke.
                if (!byArrow && string.Equals(value.Id, "history", StringComparison.Ordinal))
                {
                    RefreshRevealedHistory();
                }
                // W6-2 PR B (rule C, Term 3(b)): the leaf-shown transition,
                // after the shell's line — a switch loads only when stale.
                OnLeafShown(value);
                // WB-16 (#1305): an arrow's reload, refresh and write wait for
                // the arrows to settle; every other route does them now.
                if (byArrow)
                {
                    RailSettle.Arm(value);
                }
                else
                {
                    Persist();
                }
            }
        }
    }

    /// <summary>W4-3 (mac openTasksReview, ⌘R → Ctrl+R): reveal the
    /// review leaf, load a FRESH first page, announce, and move
    /// focus to the pane.</summary>
    public void OpenTasksReview()
    {
        WorkspaceLeafOption leaf = Leaves.First(
            option => string.Equals(option.Id, "tasksReview", StringComparison.Ordinal));
        if (!IsRightPaneVisible)
        {
            IsRightPaneVisible = true;
        }
        ActiveLeaf = leaf;
        TasksReview.ForceReload();
        _announce(new A11yEvent.TasksReviewShown(
            SlateWindows.Panels.TasksReviewViewModel.DisplayName(
                TasksReview.ActiveFilter)));
        FocusBoundaryRequested?.Invoke(this, WorkspaceFocusBoundary.RightPane);
        // W6-2 PR B (rule C, Term 3(a)): the reveal route's end — the leaf
        // active NOW is the review, so no Connections load.
        ConsumePendingMount();
    }

    /// <summary>Whether the right pane shows. DS-14 (#1815): every write here is the reader's
    /// ask; a narrow window suspends the pane through <see cref="StepRightPane"/> instead.</summary>
    public bool IsRightPaneVisible
    {
        get => _isRightPaneVisible;
        set
        {
            AskForPane(ShellSidebar.RightPane, value);
            if (SetField(ref _isRightPaneVisible, value))
            {
                _announce(value ? new A11yEvent.RightPaneShown() : new A11yEvent.RightPaneHidden());
                // W6-2 PR B (rule C, Terms 2 and 3(a)): a reveal arms the
                // pending mount its route consumes; a collapse clears the
                // leaf's view-local state.
                OnRightPaneVisibilityChanged(value);
                // W6-2 PR E (Term I2): the inspector toggle's checked state follows.
                NotifyGraphInspectorShownChanged();
                // W7-7 PR 4b (AR-38): the right pane's two steps follow.
                RaiseRightPaneResizeStates();
                RaiseRightPaneColumnStates();
                OnPropertyChanged(nameof(RightPaneToggle));
            }

            MakeRoomForPanes();
        }
    }

    /// <summary>DS-14 (#1815): the one write of the field outside the setter, for a pane
    /// that steps aside or comes back for the room alone (<c>ConnectionsLeafCensus</c> holds
    /// it to one). A narrow spell suspends the pane and doesn't hide it, so it skips
    /// <see cref="OnRightPaneVisibilityChanged"/>: the reader's Connections selection,
    /// expansion and pending focus survive, and no mount is armed. While suspended the leaf
    /// counts as unmounted. Coming back ends in the leaf's silent probe when it's active, so
    /// it's current and nothing is spoken. Going with the keys inside says so.</summary>
    private void StepRightPane(bool shown)
    {
        bool keysInside = !shown && KeysAreInPane?.Invoke(ShellSidebar.RightPane) == true;
        _isRightPaneVisible = shown;
        OnPropertyChanged(nameof(IsRightPaneVisible));
        NotifyGraphInspectorShownChanged();
        RaiseRightPaneResizeStates();
        RaiseRightPaneColumnStates();
        OnPropertyChanged(nameof(RightPaneToggle));
        if (keysInside)
        {
            _announce(new A11yEvent.RightPaneHidden());
        }

        if (shown && ConnectionsLeafIsActive())
        {
            ProbeConnections();
        }
    }

    /// <summary>DS-7: the status bar's button, bound both ways, because UIA's Toggle
    /// doesn't run a button's command. The setter is the route, so a reveal finishes on
    /// either input path.</summary>
    public bool RightPaneToggle
    {
        get => IsRightPaneVisible;
        set
        {
            if (value != IsRightPaneVisible)
            {
                ToggleRightPane();
            }
        }
    }

    private void ToggleRightPane()
    {
        IsRightPaneVisible = !IsRightPaneVisible;
        // W6-2 PR B (rule C, Term 3(a)): the reveal route's end.
        ConsumePendingMount();
    }

    public ICommand CloseTabCommand { get; }
    public ICommand CloseActiveTabCommand { get; }
    public ICommand DuplicateTabCommand { get; }
    public ICommand ReopenClosedTabCommand { get; }
    public ICommand ToggleReadingModeCommand { get; }

    /// <summary>WB-22 (#1112): Find Next / Find Previous from the palette.</summary>
    public ICommand FindNextInNoteCommand { get; }

    public ICommand FindPreviousInNoteCommand { get; }

    /// <summary>
    /// WB-22 (#1112): Ctrl+F on a note, in the editor or in the reading
    /// view, opens the active tab's find bar, or, open already, focuses its
    /// query with the text selected. False when the active tab is not a
    /// note, so the caller falls through to vault search.
    /// </summary>
    public bool OpenFindInNote()
    {
        if (ActiveGroup.ActiveTab is not { IsMarkdown: true } tab)
        {
            return false;
        }
        tab.FindInNote.Open();
        return true;
    }
    public ICommand MoveTabLeftCommand { get; }
    public ICommand MoveTabRightCommand { get; }
    public ICommand NextTabCommand { get; }
    public ICommand PreviousTabCommand { get; }
    public ICommand SplitRightCommand { get; }
    public ICommand SplitDownCommand { get; }
    public ICommand ClosePaneCommand { get; }
    public ICommand FocusPaneLeftCommand { get; }
    public ICommand FocusPaneRightCommand { get; }
    public ICommand FocusPaneAboveCommand { get; }
    public ICommand FocusPaneBelowCommand { get; }
    public ICommand FocusNextPaneCommand { get; }
    public ICommand FocusPreviousPaneCommand { get; }
    public ICommand GrowPaneCommand { get; }
    public ICommand ShrinkPaneCommand { get; }
    public ICommand SaveActiveCommand { get; }
    public ICommand ToggleRightPaneCommand { get; }
    public ICommand OpenTasksReviewCommand { get; }

    /// <summary>
    /// `slate.editor.toggleViewMode` on the active tab: Ctrl+Shift+E, the
    /// Editor menu item and the palette row. W7-7 PR 8 (#1253, contract
    /// R-10): focus moves with the view in BOTH directions, through the one
    /// focus funnel. The tab's own <see cref="WorkspaceTabViewModel.ToggleViewMode"/>
    /// has no route to the funnel, and its other caller, the
    /// create-from-template normalization, owns its landing already.
    /// </summary>
    private void ToggleActiveViewMode()
    {
        if (ActiveGroup.ActiveTab is not { IsMarkdown: true } tab)
        {
            return;
        }

        SetViewMode(tab, !tab.IsReadingMode, landFocus: true);
    }

    /// <summary>DS-15 (#1816): the one path that sets a tab's view mode, persisted at the
    /// mutation's boundary: before it, nothing saved a flip until some later change did.
    /// Ctrl+Shift+E's route lands focus in the note (R-10);
    /// the note header's switch names its own tab, and lands focus only when the keys were
    /// in the surface going away, so they're never left inside a hidden one. It speaks no
    /// sentence of its own: the landing, or the radio's focus, says what happened.</summary>
    internal void SetViewMode(WorkspaceTabViewModel tab, bool reading, bool landFocus)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (!tab.IsMarkdown || tab.IsReadingMode == reading)
        {
            return;
        }

        RunWorkspaceMutation(() =>
        {
            tab.ToggleViewMode();
            Persist();
            if (landFocus)
            {
                RequestActiveEditorFocus();
            }
        });
    }

    /// <summary>Opens a path. W7-7 (R-2): <paramref name="fromSelection"/>
    /// marks a Files selection — tree arrows, a filter result, a dual-pane
    /// row — which shows the note while keyboard focus stays on the row.
    /// Such an open asks for no editor focus, speaks no tab focus (the
    /// row's own selection line is what the reader hears), and never
    /// raises the modal dirty-navigation gate: a dirty current tab keeps
    /// its edits and the note shows in another tab of the group (codex PR 2
    /// round 2). Every other open is explicit and does all three.</summary>
    public void OpenPath(
        string path,
        WorkspaceOpenTarget target = WorkspaceOpenTarget.CurrentTab,
        bool fromSelection = false) =>
        RunWorkspaceMutation(() => OpenPathCore(path, target, requestEditorFocus: !fromSelection, fromSelection));

    private void OpenEditorNavigation(EditorNavigationRequest request) =>
        RunWorkspaceMutation(() =>
        {
            // New-tab is only ever requested by reading-view activations
            // (G22 preference); editor navigation stays current-tab.
            // TryOpenItem already reuses an existing same-target tab, so
            // the new-tab path never duplicates.
            if (!OpenPathCore(
                request.Path,
                request.OpenInNewTab
                    ? WorkspaceOpenTarget.NewTab
                    : WorkspaceOpenTarget.CurrentTab))
            {
                return;
            }

            WorkspaceTabViewModel? target = ActiveGroup.ActiveTab;
            if (target is null || LandedOnAFailedLoad)
            {
                return;
            }

            _announce(new A11yEvent.InternalNavigated(
                "wikilink",
                System.IO.Path.GetFileName(request.Path)));
            WorkspaceGroupViewModel targetGroup = ActiveGroup;
            if (request.Anchor is not null)
            {
                target.NavigateToAnchor(
                    request.Anchor,
                    request.ResolvedAnchorText,
                    _announce,
                    () => ReferenceEquals(ActiveGroup, targetGroup)
                        && ReferenceEquals(targetGroup.ActiveTab, target));
            }
        });

    /// <summary>The editor half of the split tag seam (SD-4): the sidebar
    /// filters by the tag, and the filter's own core-rendered result — the
    /// <c>FileListCount</c> naming a tag scope when there is one — is the
    /// one thing said. W7-7 (R-3, codex PR 2 round 2): the host-composed
    /// "Filtered files by tag …" residue that also spoke here is gone; with
    /// the filter now finding the tag's files it was a second result
    /// line.</summary>
    private void ActivateEditorTag(string tag) =>
        EditorTagActivated?.Invoke(this, tag);

    /// <summary>The reading half of the split tag seam (SD-4): raise
    /// the event and nothing else. Deliberately NO announcement here —
    /// the search overlay's own tag-scope listing summary (contract S2)
    /// is the only voice on the reading path.</summary>
    private void ActivateReadingTag(string tag) =>
        ReadingTagActivated?.Invoke(this, tag);

    private bool OpenPathCore(
        string path,
        WorkspaceOpenTarget target,
        bool requestEditorFocus = true,
        bool fromSelection = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        WorkspaceItemState item = ItemForPath(path);
        // Plan 47 CB-46 PR 46-21b (#2094): the open is asked before the dirty-tab
        // gate and answered after it, opened or not.
        OpenAsked?.Invoke(this, path);
        bool opened = false;
        try
        {
            opened = TryOpenItem(item, target, requestEditorFocus, fromSelection);
            if (opened)
            {
                FileOpened?.Invoke(this, path);
                Persist();
            }
        }
        finally
        {
            OpenAnswered?.Invoke(this, (path, opened));
        }

        return opened;
    }

    public void OpenGraph()
    {
        // Rule P, Term P3: the SAME admission the preset funnel asks, read
        // BEFORE anything is written — "which OpenGraph() reads too". A
        // refusal writes no cause, opens no tab and starts no load. Windows
        // leaves the seam null today (C-D1), so this admits in production
        // and the facts inject a refusal through it (IPG-14).
        if (GraphOpenAdmissionReason?.Invoke() is not null)
        {
            return;
        }
        // W6-2 PR A (rule L, Term 5): the explicit Open sets its cause
        // before the mutation; the follow method consumes it at the
        // graph's transition, the boundary clears what was not consumed.
        SetGraphCause(GraphActivationCause.Open);
        RunWorkspaceMutation(() => OpenItem(
            new WorkspaceItemState(WorkspaceItemKind.Graph, "graph:singleton"),
            WorkspaceOpenTarget.NewTab));
    }

    /// <summary>Save every dirty tab (#1280). Each save pumps, and anything
    /// may run inside its frame — a tab opened, closed, moved, renamed or
    /// typed into — so the pass works over a snapshot and starts a new round
    /// whenever the tab set's stamp moved: a tab opened mid-way is saved, a
    /// closed one is skipped, and nothing is enumerated live across a frame.
    /// A clean tab is never rewritten, and a tab whose save failed (and said
    /// why) is not retried while it still shows the same item — a rename
    /// that retired its save gives it a new identity, which is retried.
    /// Saved means a round ended with the stamp unchanged, no live tab dirty
    /// and no live tab's save failed at the item it shows — within a bounded
    /// number of rounds.</summary>
    public bool SaveAll()
    {
        var failed = new Dictionary<WorkspaceTabViewModel, WorkspaceItemState>(
            ReferenceEqualityComparer.Instance);
        bool FailedAtItsItem(WorkspaceTabViewModel tab) =>
            failed.TryGetValue(tab, out WorkspaceItemState? at) && at == tab.Item;

        for (int round = 0; round < MaxPumpedAdmissionRounds; round++)
        {
            if (_workspaceDisposed)
            {
                return false;
            }
            TabSetStamp stamp = CaptureTabSet();
            bool moved = false;
            foreach (WorkspaceTabViewModel tab in stamp.Tabs)
            {
                if (_workspaceDisposed)
                {
                    return false;
                }
                if (tab.IsDisposed || !tab.IsDirty || FailedAtItsItem(tab))
                {
                    continue;
                }
                WorkspaceItemState item = tab.Item;
                if (!tab.Save())
                {
                    failed[tab] = item;
                }
                if (!stamp.StillHolds(this))
                {
                    moved = true;
                    break;
                }
            }
            if (moved)
            {
                continue;
            }
            WorkspaceTabViewModel[] live = [.. Groups
                .SelectMany(group => group.Tabs)
                .Where(tab => !tab.IsDisposed)];
            WorkspaceTabViewModel[] dirty = [.. live.Where(tab => tab.IsDirty)];
            if (dirty.All(FailedAtItsItem))
            {
                // Codex round 3: a save that failed at the item its tab still
                // shows is a "not saved" even when the tab is clean — a fault
                // after the landed write was adopted leaves no dirty tab
                // behind to say so.
                return dirty.Length == 0 && !live.Any(FailedAtItsItem);
            }
        }
        return false;
    }

    /// <summary>#1280: teardown's first step — its one caller is the vault
    /// lifecycle's close — pump until every admitted save has published, so
    /// the dirty state it then evaluates is settled and no write admitted
    /// before the prompt lands after it. False only when the dispatcher is
    /// shutting down.
    /// <para>Plan 47 CB-9b (Design 3; Call 3): it first cancels every admitted
    /// bulk rename apply, and while it pumps, an apply admitted inside its
    /// frame is cancelled at admission. Core stops a cancelled apply at the
    /// next file, so the settle waits for at most one file's write of each
    /// and its publication, which speaks the apply's summary before the
    /// close's own sentence, and never for a whole apply.</para></summary>
    internal bool SettleSaves()
    {
        _teardownSettles++;
        try
        {
            CancelAdmittedApplies();
            return _saves.SettlePumping();
        }
        finally
        {
            _teardownSettles--;
        }
    }

    /// <summary>#1280: true when no admitted save is waiting or writing.</summary>
    internal bool SavesIdle => _saves.IsIdle;

    /// <summary>#1280 (codex round 4): a clean tab whose latest save
    /// faulted — teardown, which would close it without asking, stays open
    /// instead.</summary>
    internal bool HasCleanTabWithAFaultedSave =>
        Groups.SelectMany(group => group.Tabs)
            .Any(tab => !tab.IsDirty && tab.LastSaveFaulted);

    /// <summary>#1280 (codex round 2a): every dirty tab and exactly what a
    /// teardown prompt asks about it — its document and edit revision — read
    /// before the prompt opens.</summary>
    internal IReadOnlyList<(WorkspaceTabViewModel Tab, int Identity, long Revision)>
        DirtyTabsForPrompt() =>
        [.. Groups
            .SelectMany(group => group.Tabs)
            .Where(tab => !tab.IsDisposed && tab.IsDirty)
            .Select(tab => (tab, tab.ItemIdentity, tab.EditRevision))];

    /// <summary>True when the dirty tabs are still exactly
    /// <paramref name="asked"/>: the same tabs, documents and edits.</summary>
    internal bool DirtyTabsStill(
        IReadOnlyList<(WorkspaceTabViewModel Tab, int Identity, long Revision)> asked) =>
        DirtyTabsForPrompt().SequenceEqual(asked);

    /// <summary>#1280 test seam: the workspace's save coordinator.</summary>
    internal WorkspaceSaveCoordinator SavesForTests => _saves;

    /// <summary>Plan 47 CB-9a test seam: the workspace's one task-index
    /// repair coordinator, which every write that re-indexes a note takes a
    /// lease from.</summary>
    internal Panels.TaskIndexRepairCoordinator TaskIndexRepairsForTests => _taskIndexRepairs;

    /// <summary>Plan 47 CB-46 (#1955): what a core write left. A write core
    /// reports as SavedButUnindexed landed its bytes, and only the index
    /// commit failed, which core documents as a commit: the hash is the one
    /// it wrote, and <c>Unindexed</c> is core's caveat
    /// (CreatePublishedUnindexed, core's detail as the reason), spoken after
    /// the site's own success line. Null for a write the index holds.</summary>
    private readonly record struct LandedWrite(string? NewContentHash, A11yEvent? Unindexed);

    /// <summary>Plan 47 CB-46 (#1955): runs <paramref name="write"/>, which
    /// gives the hash it wrote or null, and returns a landed, unindexed write
    /// as a write with its caveat instead of a failure. Every other failure
    /// throws as before. The exception's fields are read here, so the Bases
    /// sites never hold it (BasesErrorDetailCensus).</summary>
    private static LandedWrite WriteLanded(string path, Func<string?> write)
    {
        try
        {
            return new LandedWrite(write(), null);
        }
        catch (VaultException.SavedButUnindexed unindexed)
        {
            return new LandedWrite(unindexed.newContentHash, LandedCaveat(path, unindexed));
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): <paramref name="write"/> as a tab's
    /// property write runs it. A landed, unindexed write still throws, so the
    /// tab's write ends its task-index repair lease as a pending repair; its
    /// hash and caveat go to <paramref name="landed"/> first, on the
    /// worker.</summary>
    private static Func<string?, SaveReport> NotingLandedWrite(
        string path, Func<string?, SaveReport> write, Action<LandedWrite> landed) =>
        expectedHash =>
        {
            try
            {
                return write(expectedHash);
            }
            catch (VaultException.SavedButUnindexed unindexed)
            {
                landed(new LandedWrite(unindexed.newContentHash, LandedCaveat(path, unindexed)));
                throw;
            }
        };

    /// <summary>Core's caveat for a write that landed unindexed
    /// (<c>CreatePublishedUnindexed</c>: core's sentence, core's medium
    /// priority, core's own <c>detail</c> as its reason), said after the
    /// write's own line. A note save's and a Bases definition save's
    /// (plan 47 CB-46, #1955): the one place a Bases file's caveat reads
    /// the error, and the one method BasesErrorDetailCensus trusts with
    /// it besides FailureDetail.Of.</summary>
    internal static A11yEvent LandedCaveat(string path, VaultException.SavedButUnindexed unindexed) =>
        new A11yEvent.CreatePublishedUnindexed(Name: System.IO.Path.GetFileName(path), Reason: unindexed.detail);

    public void RetargetPath(string oldPath, string newPath)
    {
        string source = NormalizeWorkspacePath(oldPath);
        string destination = NormalizeWorkspacePath(newPath);
        if (source.Length == 0 || destination.Length == 0)
        {
            return;
        }

        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            if (IsPathBacked(tab.Item)
                && TryRetargetPath(tab.Path, source, destination, out string retargeted))
            {
                // #1280 (codex round 2a): the renamed file's save chain
                // continues from the old path's, so a peer's save after the
                // rename starts from the hash a pre-rename write published.
                _saves.ContinueChain(tab.Path, retargeted);
                FollowParkedSummaryThroughOwnRename(tab, retargeted);
                tab.RetargetPath(retargeted);
            }
        }

        for (int index = 0; index < _closedTabs.Count; index++)
        {
            (WorkspaceItemState item, Guid group) = _closedTabs[index];
            if (IsPathBacked(item)
                && TryRetargetPath(item.Path, source, destination, out string retargeted))
            {
                _closedTabs[index] = (item with { Path = retargeted }, group);
            }
        }

        // Plan 47 CB-9b (Codex round 2): a tag edit waiting its turn follows
        // the notes it was asked for, as the tabs do.
        RetargetQueuedTagEdits(source, destination);

        // The Bases registry keys documents by byte-exact path, and a
        // document's Path is immutable — a rename must re-key or the
        // renamed tab keeps a document whose Retry reopens the OLD
        // path forever, and whose stale key the next release sweep
        // shuts down UNDER the live tab (red team round 2 blocker).
        RetargetBaseDocuments(source, destination, BaseRetargetOrigin.OwnRename);
        // Same reason, same shape, for the canvas registry (CD-32).
        RetargetCanvasDocuments(source, destination);
        // W6-2 PR B2 (rule D, the rename hook; B2D-9): the Connections
        // leaf's pin, note in view and every stack entry move by the same
        // predicate — a retarget of the PIN is Term 3(d)'s root move with
        // the classification the funnel uses.
        Connections.Retarget(source, destination, ConnectionsActiveAndMounted());

        Persist();
        // A rename that touched the ACTIVE tab changed its Path in
        // place — without a re-derive the panels stay bound to the
        // old path and ignore every save on the new one (adversarial
        // round 2).
        SyncPanels();
    }

    /// <summary>Plan 47 CB-35b (#2070), the merge judge's reviews of #2174: whose rename a
    /// retarget of the Bases documents carries out. Every caller names it; there is no
    /// default.</summary>
    internal enum BaseRetargetOrigin
    {
        /// <summary>A rename of this session's own: the moved base's document is seeded with the
        /// retired one's moves and its kept row caught up through them, and the kept rows of the
        /// bases that stay record the move.</summary>
        OwnRename,

        /// <summary>Another Slate session's rename, heard through the change feed
        /// (<see cref="RetargetPathsForFeedRenames"/>). It records no move and moves no kept row: a
        /// publication read from the shared index after the other session's commit and before this
        /// retarget would otherwise have the rename replayed onto it twice (core's index revision is
        /// the remedy, #2175). A moved base's document starts from the retired one's own moves,
        /// which are this session's renames, recorded at their commit, with the kept row caught up
        /// through those it has not gone through, and the reader's column; the feed's own pair is
        /// never a move. Its surface finds the row by its key, as on <c>main</c>; a row the feed's
        /// rename covered stays at its old path and matches nothing.</summary>
        ChangeFeed,
    }

    /// <param name="origin">Whose rename this is (<see cref="BaseRetargetOrigin"/>).</param>
    private void RetargetBaseDocuments(string source, string destination, BaseRetargetOrigin origin)
    {
        bool ownRename = origin == BaseRetargetOrigin.OwnRename;
        foreach (string oldKey in _baseDocuments.Keys
            .Where(key => key.StartsWith("file:", StringComparison.Ordinal)
                && TryRetargetPath(key["file:".Length..], source, destination, out _))
            .ToList())
        {
            Bases.BaseDocumentViewModel oldDocument = _baseDocuments[oldKey];
            _baseDocuments.Remove(oldKey);
            // Codex round 1 on NVDA route 7D: the rows the retired document shows, which a
            // surface keeps showing until the new document's rows arrive, read before its
            // shutdown.
            IReadOnlyList<string> shownBefore = RowPathsShown(oldDocument);
            oldDocument.Shutdown();
            TrackRetiredBasesWork(oldDocument.WhenHandleClosed());
            _ = TryRetargetPath(
                oldKey["file:".Length..], source, destination, out string newPath);
            foreach (WorkspaceTabViewModel tab in Groups
                .SelectMany(group => group.Tabs)
                .Where(candidate => candidate.IsBase
                    && string.Equals(candidate.Path, newPath, StringComparison.Ordinal)))
            {
                if (!ownRename)
                {
                    // The merge judge's second blocker on #2174: a fresh document with no kept row
                    // gave its surface's first bind nothing to match, and the keeper seated the
                    // first row. The judge's review of 84a9d7f4 (M15B): the retired document's own
                    // moves come too, with the kept row caught up through them, so a row chosen on
                    // the old rows of this session's folder rename is found when the rows arrive.
                    // The feed's own pair is never a move.
                    MovedRow carried = CarriedReaderRow(oldDocument);
                    tab.AttachBaseDocument(BaseDocumentFor(
                        newPath,
                        seedRow: carried.Row,
                        seedColumn: oldDocument.ReadersColumn,
                        seedMoves: [.. carried.Moves.Select(move => (move.Source, move.Destination))],
                        seedRowPaths: shownBefore));
                    continue;
                }

                // Plan 47 CB-35b (#2070), the lead's R2: the document at the new path
                // starts from the retired one's reader row, as the rescan's re-seat does,
                // and the surface finds that row among the new rows by its key. The
                // lead's ruling (i): its reader's column comes with the row, seeded
                // with it (the lead's ruling on R4-1).
                // Codex round 1: a folder renamed under the reader moves the row's note
                // too, so the row's path moves with it, as the base's own does.
                MovedRow seed = MovedReaderRow(
                    oldDocument.SelectedRow,
                    oldDocument.SelectedRowSeq,
                    oldDocument.Moves,
                    oldDocument.LastMoveSeq,
                    oldDocument.QueryGeneration,
                    shownBefore,
                    source,
                    destination,
                    seed: true);
                tab.AttachBaseDocument(BaseDocumentFor(
                    newPath,
                    seedRow: seed.Row,
                    seedColumn: oldDocument.ReadersColumn,
                    seedMoves: [.. seed.Moves.Select(move => (move.Source, move.Destination))],
                    seedRowPaths: shownBefore));
            }
        }
        if (BasesDockDocument is { } dockDocument
            && !dockDocument.IsSavedQuery
            && TryRetargetPath(dockDocument.Path, source, destination, out string dockPath))
        {
            // Silent re-dock at the new path: the target moved, the
            // user did nothing — no announcement (INV-4).
            RedockBaseFileSilently(dockPath, source, destination, origin);
        }

        if (ownRename)
        {
            MoveTheKeptReaderRows(source, destination);
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), NVDA route 7D: a rename from <paramref name="source"/> to
    /// <paramref name="destination"/> moves the reader's row of every live base document whose
    /// kept row it covers, whether or not it moved the base, and keeps the move for every live
    /// base document showing a row it covers. The Files tree hands a folder's rename over one pair
    /// per file, in path order: the base's own pair makes the document at the new path from the
    /// row's old path, and only the row's own pair, later, covers the row; a base outside the
    /// folder is never moved at all. The row is first caught up by the moves it still carries,
    /// then moved as <see cref="MovedReaderRow"/> moves a new document's seed. Codex round 1 on
    /// route 7D: the moves of the rows beside it are kept too, so a surface still showing the old
    /// rows finds the kept row, or a row the reader chooses there, among the new ones, and its
    /// first rows at the new paths end the moves. A rename that covers no row a document shows and
    /// not its kept row changes nothing of it.</summary>
    private void MoveTheKeptReaderRows(string source, string destination)
    {
        var seen = new HashSet<Bases.BaseDocumentViewModel>(ReferenceEqualityComparer.Instance);
        IEnumerable<Bases.BaseDocumentViewModel> documents = BasesDockDocument is { } dock
            ? _baseDocuments.Values.Append(dock)
            : _baseDocuments.Values;
        foreach (Bases.BaseDocumentViewModel document in documents.ToList())
        {
            if (!seen.Add(document))
            {
                continue;
            }

            MovedRow moved = MovedReaderRow(
                document.SelectedRow,
                document.SelectedRowSeq,
                document.Moves,
                document.LastMoveSeq,
                document.QueryGeneration,
                RowPathsShown(document),
                source,
                destination);
            if (!ReferenceEquals(moved.Moves, document.Moves))
            {
                document.KeepMoves(moved.Moves, moved.LastSeq);
            }

            if (moved.RowSeq != document.SelectedRowSeq || !Equals(moved.Row, document.SelectedRow))
            {
                document.KeepRow(moved.Row, moved.RowSeq);
            }
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), Codex round 1 on NVDA route 7D: the row paths a base
    /// document shows: its rows, else, for a document made for a rename that has none yet, the
    /// rows its retired document showed.</summary>
    internal static IReadOnlyList<string> RowPathsShown(Bases.BaseDocumentViewModel document) =>
        document.Result is { } result
            ? [.. result.Rows.Select(row => row.FilePath).Distinct(StringComparer.Ordinal)]
            : document.RowPathsBeforeTheMoves;

    /// <summary>Plan 47 CB-35b (#2070), the merge judge's review of 84a9d7f4 (M15B): what
    /// another Slate session's rename of a base's own file carries from the retired
    /// <paramref name="document"/> to the new one: the retired document's own moves, which are this
    /// session's renames, recorded at their commit, and its kept row caught up through those it has
    /// not gone through, each by the first that covers it. The feed's own pair is not among them
    /// (<see cref="BaseRetargetOrigin.ChangeFeed"/>).</summary>
    internal static MovedRow CarriedReaderRow(Bases.BaseDocumentViewModel document)
    {
        BasesRow? row = document.SelectedRow is { } kept
            && TryMovePath(kept.FilePath, document.Moves, document.SelectedRowSeq, out string caughtUp)
                ? kept with { FilePath = caughtUp }
                : document.SelectedRow;
        return new MovedRow(row, document.LastMoveSeq, document.Moves, document.LastMoveSeq);
    }

    /// <summary>Plan 47 CB-35b (#2070), Codex round 1 on NVDA route 7D and the lead's R5:
    /// <paramref name="path"/> at its moved path, by the first of <paramref name="moves"/> after
    /// <paramref name="afterSeq"/> that covers it, if any does.</summary>
    internal static bool TryMovePath(
        string path, IReadOnlyList<Bases.BaseDocumentViewModel.RowMove> moves, long afterSeq, out string moved)
    {
        foreach (Bases.BaseDocumentViewModel.RowMove move in moves)
        {
            if (move.Seq > afterSeq && TryRetargetPath(path, move.Source, move.Destination, out moved))
            {
                return true;
            }
        }

        moved = path;
        return false;
    }

    /// <summary>Plan 47 CB-35b (#2070), the lead's R5: what a rename leaves of a base document's
    /// kept row and moves: the row, the move <c>Seq</c> it is current through, the moves, and the
    /// last <c>Seq</c> handed out.</summary>
    internal readonly record struct MovedRow(
        BasesRow? Row, long RowSeq, IReadOnlyList<Bases.BaseDocumentViewModel.RowMove> Moves, long LastSeq);

    /// <summary>Plan 47 CB-35b (#2070), Codex round 1: the reader's row for a document made at a
    /// renamed path, or moved under a document that stays, and the moves the document keeps. A
    /// rename from <paramref name="source"/> to <paramref name="destination"/> that covers the
    /// row's note (a folder that holds the base and its notes) moves the row's path as it moves
    /// the base's, keeping its task ordinal; the moves are returned so the surface can still find
    /// the row under its old path until it binds rows at the new paths. Codex round 2: a landing
    /// on the rows the surface still shows may have written the row back at an old path, so the
    /// row is first caught up through the moves it has not gone through (<paramref name="rowSeq"/>,
    /// the lead's R5), each by the first that covers it, then moved by this rename; the row and
    /// its sequence are written together, only when this rename covers the caught-up row (the
    /// red team's round 6 m-2), or always for a <paramref name="seed"/>, whose document starts
    /// from them. A pending move whose destination this rename covers is joined with it, from
    /// the old rows' paths, and takes this rename's <paramref name="generation"/>. Codex round 1
    /// on route 7D: this rename's move is added, with the next sequence and
    /// <paramref name="generation"/>, when it covers a row path the document shows
    /// (<paramref name="shown"/>) that no pending move carries, or a kept row that no pending
    /// move brought to its path, so a row the reader chooses beside the kept one on the old rows
    /// is found among the new ones too. The list is bounded by what the document shows: a shown
    /// path adds a move at most once, since a later rename that covers it joins that move, the
    /// kept row adds at most one more, and no move is kept twice, so it holds at most one move
    /// per row path shown, plus one.</summary>
    internal static MovedRow MovedReaderRow(
        BasesRow? row,
        long rowSeq,
        IReadOnlyList<Bases.BaseDocumentViewModel.RowMove> pending,
        long lastSeq,
        int generation,
        IReadOnlyList<string> shown,
        string source,
        string destination,
        bool seed = false)
    {
        BasesRow? caughtUp = row is not null && TryMovePath(row.FilePath, pending, rowSeq, out string caughtUpPath)
            ? row with { FilePath = caughtUpPath }
            : row;
        string? keptBefore = caughtUp?.FilePath;
        string movedPath = string.Empty;
        bool coversTheKeptRow = keptBefore is not null && TryRetargetPath(keptBefore, source, destination, out movedPath);

        // This rename's move is kept when it covers a row path shown that no pending move carries
        // (a pending move covering it is joined below), or the kept row when no pending move
        // brought the row to where it is. Each shown path is tested against this rename alone
        // first, and against the pending moves only when this rename covers it, so a folder's
        // report of one pair per file costs one pass over the rows a pair.
        bool coversAnUncarriedRow = shown.Any(path =>
            TryRetargetPath(path, source, destination, out _)
            && !pending.Any(carried => TryRetargetPath(path, carried.Source, carried.Destination, out _)));
        bool coversAnUncarriedKeptRow = coversTheKeptRow
            && !pending.Any(carried => TryRetargetPath(keptBefore!, carried.Destination, carried.Destination, out _));
        bool adds = coversAnUncarriedRow || coversAnUncarriedKeptRow;
        bool joins = pending.Any(carried => TryRetargetPath(carried.Destination, source, destination, out _));

        // Codex round 2 on route 7D: a pair that joins no move and adds none leaves the list as it
        // is, which every pair whose row a move already carries does, and every pair of the
        // listener's second pass; rebuilding it each time made a folder's report cost the cube of
        // its size. A rebuild checks each move once, through a hash set.
        IReadOnlyList<Bases.BaseDocumentViewModel.RowMove> moves = pending;
        if (joins || adds)
        {
            var rebuilt = new List<Bases.BaseDocumentViewModel.RowMove>(pending.Count + 1);
            var kept = new HashSet<(string Source, string Destination)>(pending.Count + 1);
            foreach (Bases.BaseDocumentViewModel.RowMove move in pending)
            {
                bool joined = TryRetargetPath(move.Destination, source, destination, out string further);
                string now = joined ? further : move.Destination;
                if (!string.Equals(move.Source, now, StringComparison.Ordinal) && kept.Add((move.Source, now)))
                {
                    rebuilt.Add(joined ? move with { Destination = now, Gen = generation } : move);
                }
            }

            if (adds && kept.Add((source, destination)))
            {
                rebuilt.Add(new Bases.BaseDocumentViewModel.RowMove(source, destination, ++lastSeq, generation));
            }

            moves = rebuilt;
        }

        if (coversTheKeptRow)
        {
            return new MovedRow(caughtUp! with { FilePath = movedPath }, lastSeq, moves, lastSeq);
        }

        return seed
            ? new MovedRow(caughtUp, lastSeq, moves, lastSeq)
            : new MovedRow(row, rowSeq, moves, lastSeq);
    }

    /// <summary>#1077 (contract I6): after a Created or Renamed
    /// publication, a tab whose file vanished may find it back under
    /// ANOTHER spelling — <c>Ghost.md</c> deleted, <c>ghost.md</c>
    /// created, one physical file on NTFS/APFS — which every ordinal
    /// comparison in this class rightly cannot see. Identity is
    /// corrected ONCE, here, by asking core for the filesystem's stored
    /// spelling: the tab is retargeted to it and, when clean, reloaded
    /// through the same-path reload (the templates precedent) so its
    /// missing-status and content hash stop being stale bookkeeping. A
    /// DIRTY tab keeps its buffer — it is retargeted so its save names
    /// the right identity, and that save is hashless, which contract I8
    /// routes through create-exclusive: a conflict, never an overwrite.
    /// Comparators stay ordinal everywhere; nothing here re-litigates
    /// identity per comparison.</summary>
    public void ReseatMissingTabs()
    {
        // Plan 47 CB-46 PR 46-21b, part 2 (#2164): the paths of the boards this
        // pass has attached, so a board two re-seated tabs share reads its file
        // once.
        var seatedBoards = new HashSet<string>(StringComparer.Ordinal);
        foreach (WorkspaceTabViewModel tab in Groups
            .SelectMany(group => group.Tabs)
            .Where(candidate => candidate.IsMissingFromDisk
                && !string.IsNullOrEmpty(candidate.Path))
            .ToList())
        {
            string? stored;
            try
            {
                stored = _session.CanonicalPath(tab.Path);
            }
            catch (VaultException)
            {
                // An identity we cannot read is left as it is (fail
                // closed, contract I7): the tab stays missing.
                continue;
            }
            if (stored is null)
            {
                continue;
            }
            if (KeepsBufferOnReseat(tab, stored))
            {
                continue;
            }
            // Plan 47 CB-35b (#2070): a base tab gets its base again after the
            // in-place re-seat, at the stored spelling and seeded with the
            // reader's row, through the attach funnel the rescan's replace
            // uses (ReplaceTabItem), and the base sweep retires a document
            // left at the old spelling. Plan 47 CB-46 PR 46-21b, part 2
            // (#2164): a canvas tab gets its board again the same way, seeded
            // with the reader's selection, marks and projection (the CD-32
            // retarget's seed), and the canvas sweep retires a board left at
            // the old spelling. The board's load and the retired board's mode
            // restoration can speak here, so this route takes the
            // screen-reader pass.
            BasesRow? baseSeat = tab.IsBase ? tab.Base?.SelectedRow : null;
            // The reader's column rides with the row (fix (C), as the lead's ruling
            // (i) carries it at the other seeds), seeded with it (the lead's ruling
            // on R4-1).
            (string Header, int Index)? baseColumn = tab.IsBase ? tab.Base?.ReadersColumn : null;
            SlateWindows.Canvas.CanvasSelection? canvasSeat = tab.IsCanvas ? tab.Canvas?.Selection : null;
            bool respelled = !string.Equals(stored, tab.Path, StringComparison.Ordinal);
            if (respelled)
            {
                RetargetForReseat(tab, stored);
            }
            tab.ReseatInPlace();
            // Plan 47 CB-46 (#1989): under the note's own spelling the side
            // leaves follow once the tab took the file's bytes, and only bytes
            // the index holds, since the outline, the tasks, the links and the
            // citations read the index (IndexHoldsTheTabsVersion: the index's
            // hash of the spelling is the hash of those bytes, the comparison
            // a rescan's re-seat makes before it takes its worker's read). A
            // note written outside Slate and found by a Slate-owned event
            // before a rescan indexes it is not held, and a follow then would
            // publish every list empty: the leaves keep their rows, and the
            // tab, shown or not, is owed the follow (_leafFollowsOwed). Under
            // a new spelling the leaves have moved already and read an index
            // without the note, so the tab is owed the follow too. A board's or a
            // base's tab follows at once: of the leaves, only the history
            // list, which reads the file's ledger, shows it.
            if (tab.IsMarkdown && !IndexHoldsTheTabsVersion(tab, stored))
            {
                _leafFollowsOwed[tab] = stored;
            }
            else if (!respelled)
            {
                FollowReseatInTheLeaves(tab, stored, stored);
            }
            if (tab.IsBase)
            {
                AttachTabDocumentsIfNeeded(tab, baseSeed: baseSeat, baseColumnSeed: baseColumn);
                ReleaseUnreferencedBaseDocuments();
            }
            else if (tab.IsCanvas)
            {
                // A board the registry still holds at the stored spelling was
                // read before the file went missing, so it reads the file again
                // (contract I6's reload; the rescan's re-seat reloads it too),
                // once a pass. It starts before the attach, so the tab takes it
                // loading, as it takes a board the attach constructs, which
                // reads the file in its own load.
                if (seatedBoards.Add(tab.Path) && _canvasDocuments.ContainsKey(CanvasKey(tab.Path)))
                {
                    ReloadCanvasDocumentAt(tab.Path);
                }

                AttachTabDocumentsIfNeeded(tab, canvasSeed: canvasSeat);
                ReleaseUnreferencedCanvasDocuments();
            }
        }
    }

    /// <summary>
    /// W7-7 PR 7 (#1252, R-9; codex's final merge-delta check, finding 1):
    /// the ONE rule both re-seats apply — a Slate-owned Created or Renamed
    /// event's (<see cref="ReseatMissingTabs"/>) and a rescan's
    /// (<c>ReseatMissingTabsAsync</c>) — before they re-seat a missing tab
    /// whose file is back at <paramref name="stored"/>. True when the tab
    /// keeps its buffer and its document:
    /// <list type="bullet">
    /// <item>while a save is admitted for the file — its case-folded path, the
    /// chain every tab on the file shares (<see cref="WorkspaceSaveCoordinator.HasAdmittedSaveFor"/>)
    /// — EVERY Markdown tab on it keeps them (contract 38 D-10). The save's
    /// own create publishes its Created event before the save publishes, and
    /// an edit made while the create ran — an undo back to the baseline
    /// included, which leaves the tab clean — must stay an unsaved change
    /// behind the created bytes. The file is back: a tab under another
    /// spelling takes the stored one (#1077, a rename's retarget), and any
    /// other clears its missing state in place
    /// (<see cref="WorkspaceTabViewModel.MarkBackOnDisk"/>) — no replace, and
    /// no epoch change, so the save still publishes to it;</item>
    /// <item>a dirty tab keeps them as before (#1077, contract I8): under
    /// another spelling it takes the stored one; under its own it stays
    /// missing — its hashless save is a create onto an occupied path.</item>
    /// </list>
    /// False: the caller re-seats the tab.
    /// </summary>
    private bool KeepsBufferOnReseat(WorkspaceTabViewModel tab, string stored)
    {
        bool respelled = !string.Equals(stored, tab.Path, StringComparison.Ordinal);
        if (tab.IsMarkdown
            && (tab.HasPendingSaves
                || _saves.HasAdmittedSaveFor(tab.Path)
                || _saves.HasAdmittedSaveFor(stored)))
        {
            if (respelled)
            {
                RetargetForReseat(tab, stored);
            }
            else
            {
                tab.MarkBackOnDisk();
            }

            return true;
        }

        if (tab.IsDirty)
        {
            if (respelled)
            {
                RetargetForReseat(tab, stored);
            }

            return true;
        }

        return false;
    }

    /// <summary>Plan 47 CB-46 46-63c (#1989): every re-seat respells a tab
    /// through here, onto <paramref name="stored"/>, the spelling the
    /// filesystem stores for its file. It is the same note under a new
    /// spelling. A Ctrl+Shift+J the citations leaf parked on this tab goes
    /// with it first, while the leaf still names the spelling the press was
    /// parked under; then the tab moves; then the side leaves that show the
    /// note follow it, silently, before any sync of the panels can reach
    /// them as a note change (<see cref="FollowReseatInTheLeaves"/>).</summary>
    private void RetargetForReseat(WorkspaceTabViewModel tab, string stored)
    {
        string from = tab.Path;
        FollowParkedSummaryThroughReseat(tab, stored);
        tab.RetargetPath(stored);
        FollowReseatInTheLeaves(tab, from, stored);
    }

    /// <summary>Plan 47 CB-46 46-63c (#1989): the side leaves follow a
    /// re-seat of the note they show, in place and with nothing said, under a
    /// new spelling (<see cref="RetargetForReseat"/>) or under its own. A note
    /// deleted and created again under its own spelling can come back with
    /// other content, and the re-seat takes it as the tab's baseline, so
    /// neither a sync nor a rescan's hash comparison reads the note again: the
    /// follow does. A re-seat that keeps the tab's buffer
    /// (<see cref="KeepsBufferOnReseat"/>) follows a new spelling only: an
    /// admitted save runs its own refresh when it lands, and a dirty tab under
    /// its own spelling stays missing. The Connections leaf's follow moves
    /// names, so it does nothing under the same spelling; the leaf reloads on
    /// the graph probe the Created event and a rescan run. The other leaves
    /// show the active tab's note, so only its re-seat moves them: a
    /// background tab on the same spelling can be re-seated while the active
    /// one stays missing (the rescan's twins, one edited since its probe),
    /// and a leaf moved by it would be moved back, aloud, by the next sync.
    /// A Connections leaf pinned to the note follows any tab's re-seat of
    /// it. Each follow keys on the spelling the leaf holds, so a leaf on
    /// another note moves nothing. A follow of a tab drops a follow it was
    /// owed (<see cref="_leafFollowsOwed"/>): the leaves read its note here,
    /// or, for a tab not shown, when it is shown.</summary>
    private void FollowReseatInTheLeaves(WorkspaceTabViewModel tab, string from, string to)
    {
        _ = _leafFollowsOwed.Remove(tab);
        bool shown = ReferenceEquals(tab, ActiveGroup.ActiveTab);
        if (shown)
        {
            Panels.FollowReseat(from, to);
            Citations.FollowReseat(from, to);
            History.FollowReseat(from, to);
        }

        if (shown || string.Equals(Connections.Pin, from, StringComparison.Ordinal))
        {
            Connections.FollowReseat(from, to, ConnectionsActiveAndMounted());
        }
    }

    /// <summary>Plan 47 CB-46 (#1989): each tab a Created or Renamed event
    /// re-seated before the index held the bytes the tab took
    /// (<see cref="ReseatMissingTabs"/>), with its spelling. The side leaves
    /// kept their rows, or, under a new spelling and for a tab shown since,
    /// read the note from an index without those bytes. The rescan that
    /// indexes them finds the tab current: it runs the follow when the tab is
    /// shown, and a tab shown after it reads the note from the index
    /// (<see cref="ReSyncOpenDocumentsAsync"/>). A save of the note runs the
    /// follow in place of its own reload (<see cref="NotePersisted"/>). A
    /// follow of the tab, its close and a move of its path drop its
    /// entry.</summary>
    private readonly Dictionary<WorkspaceTabViewModel, string> _leafFollowsOwed = new(ReferenceEqualityComparer.Instance);

    public void InvalidatePath(string path)
    {
        string invalidated = NormalizeWorkspacePath(path);
        if (invalidated.Length == 0)
        {
            return;
        }

        InvalidatePath(invalidated, persist: true);
    }

    /// <summary>The per-path invalidation <see cref="InvalidatePath(string)"/>
    /// and a rescan's page batch (<see cref="InvalidatePaths"/>) share: open
    /// tabs on the path marked missing (their buffers kept), closed-tab
    /// history and the Connections stack pruned. <paramref name="persist"/>
    /// false leaves the command-state refresh and the workspace persist to
    /// the batch, once per page.</summary>
    private void InvalidatePath(string invalidated, bool persist)
    {
        var gone = new List<string>();
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            if (IsPathBacked(tab.Item) && IsSameOrDescendantPath(tab.Path, invalidated))
            {
                tab.InvalidatePath();
                gone.Add(tab.Path);
            }
        }

        _closedTabs.RemoveAll(entry =>
            IsPathBacked(entry.Item) && IsSameOrDescendantPath(entry.Item.Path, invalidated));
        // Plan 47 CB-9b (Codex round 2): a tag edit waiting its turn drops
        // the note that left, so a note created at its path is never tagged.
        DropQueuedTagEditPaths(invalidated);
        // W6-2 PR B2 (rule D, the delete hook; B2D-9): the leaf's stack
        // entries under the deleted path are pruned, so Back never opens a
        // note that is gone; the pin and the note in view are kept (the
        // Error presentation, B1's delete route).
        Connections.Prune(invalidated);
        if (persist)
        {
            RaiseCommandStates();
            Persist();
        }

        // W7-7 PR 7 (R-9): silent under a rescan's reconciliation, which
        // speaks only its one core-rendered completion sentence.
        if (gone.Count > 0 && !IsReconcilingSilently)
        {
            // W0.5-3 residue: Windows missing-editor availability copy.
            _announce(new A11yEvent.HostComposed(
                $"{System.IO.Path.GetFileName(invalidated)} is missing from disk. Open editor content was preserved.",
                A11yPriority.High));
        }

        // Plan 47 CB-46 (#1989): the side lists keep what they show for a
        // note that left, so the reads they already have out for it are
        // retired. After the missing line: a summary press parked on a
        // retired read is answered there.
        foreach (string path in gone.Distinct(StringComparer.Ordinal))
        {
            NoteLeftDisk(path);
        }
    }

    public void Dispose()
    {
        // WB-29 §4: disposal abandons. Timers stop and nothing is retired,
        // as a crash leaves it; it waits for nothing.
        _hotExit?.Detach();
        if (_titledTab is not null)
        {
            _titledTab.PropertyChanged -= ActiveTab_PropertyChanged;
            _titledTab = null;
        }

        // WB-16 (#1305): a pending rail settle is cancelled, never run — the
        // one write below carries the leaf an arrow chose.
        RailSettle.Dispose();
        // Plan 47 CB-9b (Design 3): every admitted bulk rename apply, and the
        // sheet's run, is cancelled before the join below, so the join waits
        // for at most one file's write of an apply, never a whole apply.
        CancelAdmittedApplies();
        _bulkRenameSheet?.CancelInFlight();
        // #1280 (contract 35 A-1, close-before-session): no save starts
        // from here on, and every save worker already writing is JOINED
        // before this returns — the vault lifecycle disposes the session
        // right after. The join needs no dispatcher callback (the workers
        // call only core); a publication that lands later finds its tab
        // disposed and says nothing.
        _saves.CloseAndJoinWorkers();
        // W4-4 (adversarial round 2): the bulk-rename worker holds
        // the shared session too — its in-flight run was cancelled
        // through its CancelToken above; shut the scheduler down so a
        // terminal publish can't land in this dying workspace. The
        // rename's per-file CAS writes are individually safe;
        // cancellation reports the unprocessed remainder at the core
        // layer.
        // Plan 47 CB-9b (Design 3): the sheet's other work (a preview, which
        // reads only) joins the bounded pre-session drain below.
        _bulkRenameSheet?.Shutdown();
        Task? bulkRenameDrain = _bulkRenameSheet?.WhenWorkDrained();
        _bulkRenameSheet = null;
        _addPropertySheet = null;
        // W4-5: the citation workers hold the shared session too —
        // shut them down before it dies, and drop the sheets so a
        // late publish cannot touch a dying UI.
        _filesCiting?.Shutdown();
        _filesCiting = null;
        _citationDetails = null;
        _citationSummary = null;
        Citations.Shutdown();
        Bibliography.Shutdown();
        // Settle the seed AFTER marking both leaves shut down. A body
        // parked on the gate would otherwise wait for a seed that is
        // never coming; releasing it here lets it wake, observe
        // IsShutDown, and return without publishing. Cancelled is a
        // STATUS, not a cancelled Task — a cancelled Task would throw
        // into the scheduler's catch, be swallowed, and run the body
        // anyway.
        _bibliographySeed.Cancel();
        // Panels first: their workers hold the shared session, which
        // the vault lifecycle disposes right after this workspace —
        // invalidate every in-flight load before that happens.
        Panels.Shutdown();
        TasksReview.Shutdown();
        // W4-6: every Bases document holds the shared session and a
        // native handle — closed SYNCHRONOUSLY here (codex round 1:
        // the non-blocking close could lose the race against the
        // session disposal that follows this Dispose, silently
        // skipping CloseBase — C3/INV-2 requires close-before-session,
        // exactly once).
        _workspaceDisposed = true;
        // Every handle-owning Bases worker shuts down NON-BLOCKINGLY
        // (codex round 4: a synchronous close waits on the FFI lock,
        // and a non-cancellable export/apply-edit holding it would
        // freeze the dispatcher indefinitely — INV-6/R2). The closes
        // are then awaited as ONE bounded drain before the session
        // disposes (INV-2's close-before-session, bounded rather than
        // absolute: a >5 s uncancellable FFI call at the exact moment
        // of app close forfeits the ordering rather than the UI).
        var basesDrains = new List<Task>();
        if (bulkRenameDrain is not null)
        {
            basesDrains.Add(bulkRenameDrain);
        }
        foreach (Bases.BaseDocumentViewModel document in _baseDocuments.Values)
        {
            document.Shutdown();
            basesDrains.Add(document.WhenHandleClosed());
        }
        _baseDocuments.Clear();
        foreach (Bases.DashboardViewModel dashboard in _dashboardDocuments.Values)
        {
            dashboard.Shutdown();
            basesDrains.Add(dashboard.WhenWorkDrained());
        }
        _dashboardDocuments.Clear();
        // W6-1 PR A (contract A1/A17): canvas documents hold the shared
        // session and a native handle on exactly the same terms.
        ShutdownCanvasDocuments(basesDrains);
        // W6-2 PR A (contract A-1): the graph document and its create
        // worker into the same bounded pre-session drain.
        ShutdownGraphDocument(basesDrains);
        // Retires the dock document/dashboard into the tracked set.
        ClearBasesDock();
        if (BaseQueryBuilderSheet is { } openBuilder)
        {
            openBuilder.Shutdown();
            basesDrains.Add(openBuilder.WhenWorkDrained());
        }
        // W4-7: the history document's workers hold the session too.
        History.Shutdown();
        basesDrains.Add(History.WhenWorkDrained());
        // W4-8: so do the sync probes (SDINV-8 — after Dispose no
        // publish or announcement lands).
        SyncDiagnostics.Shutdown();
        basesDrains.Add(SyncDiagnostics.WhenWorkDrained());
        // RETIRED-earlier schedulers too (a replaced builder, a
        // released dashboard, a swept document) — their in-flight
        // bodies hold ephemeral handles just the same (codex round 3).
        basesDrains.AddRange(RetiredBasesDrains);
        // W7-7 PR 7 (codex AR-18 review round 2, finding 4): every worker a
        // rescan started — cancelled mid-re-sync by the close that brought
        // us here — is drained to EMPTY, not bounded: no rescan-originated
        // core call is ever in flight when the session is disposed. Every
        // scheduler above has shut down, so none of these waits on this
        // thread.
        DrainRescanWork();
        basesDrains.RemoveAll(task => task.IsCompleted);
        if (basesDrains.Count > 0)
        {
            try
            {
                _ = Task.WaitAll([.. basesDrains], TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // Tracked bodies never fault by contract; a straggler
                // past the bound must not wedge app close.
            }
        }
        Persist();
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            tab.Dispose();
        }

        EditorPreferences.Dispose();
    }

    private void SaveActive()
    {
        if (ActiveGroup.ActiveTab is not WorkspaceTabViewModel tab)
        {
            return;
        }

        // #1280 (codex round 2a): the explicit Save requests the write and
        // returns — it never waits in a frame, so holding Ctrl+S nests
        // nothing, and requests made while a save is queued join it (one
        // write, one confirmation). The tab's publication speaks NoteSaved;
        // what follows a landed save runs from there.
        ObserveSave(tab.SaveAsync(
            onSaved: () =>
            {
                // Headings move under edits — the outline leaf re-reads
                // after a save (link rows deliberately do not; mac parity).
                NotePersisted(tab.Path);
                // W4-4: frontmatter can be hand-edited in the whole-file
                // buffer on Windows — the header re-derives from the
                // just-saved bytes so its rows and CAS tokens are never
                // a stale generation behind the tab (contract 4).
                RefreshPropertiesFor(tab.Path);
            },
            announce: true));
    }

    /// <summary>#1280: the Save command's fault seam for facts. The D-10
    /// outcome of a refused write is spoken by the publication; a fault past
    /// it (a bug) is observed and logged once by its save ticket
    /// (<see cref="WorkspaceSaveCoordinator.SaveTicket.Fail"/>), whoever
    /// waits on it — this only counts the ones the Save command saw.</summary>
    private void ObserveSave(Task<bool> save) =>
        _lastSaveObservation = save.ContinueWith(
            _ => Interlocked.Increment(ref _saveFailuresObservedForTests),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private int _saveFailuresObservedForTests;
    private Task _lastSaveObservation = Task.CompletedTask;

    /// <summary>#1280 test seam: faulted saves the Save command observed.</summary>
    internal int SaveFailuresObservedForTests => Volatile.Read(ref _saveFailuresObservedForTests);

    /// <summary>#1280 test seam: the Save command's latest observation — a
    /// fact waits for it to finish before it counts what was logged.</summary>
    internal Task LastSaveObservationForTests => _lastSaveObservation;

    internal static WorkspaceItemState ItemForPath(string path)
    {
        string extension = System.IO.Path.GetExtension(path);
        return extension.ToLowerInvariant() switch
        {
            ".canvas" => new WorkspaceItemState(WorkspaceItemKind.Canvas, path),
            ".base" => new WorkspaceItemState(WorkspaceItemKind.Base, path),
            _ => new WorkspaceItemState(WorkspaceItemKind.Markdown, path),
        };
    }

    internal static bool ItemsReferToSameTarget(WorkspaceItemState left, WorkspaceItemState right) =>
        left.Kind == right.Kind
        && (left.Kind is WorkspaceItemKind.SavedQuery or WorkspaceItemKind.Dashboard
            // Registry-backed kinds have EMPTY paths — identity is the
            // registry ID (codex round 5: path-only comparison
            // collapsed every saved query/dashboard to the first open
            // tab of its kind, so the second one never opened).
            ? string.Equals(left.Id, right.Id, StringComparison.Ordinal)
            : string.Equals(left.Path, right.Path, StringComparison.Ordinal));

    // Any tab showing the note will do, transient or not (W7-7 R-2): the
    // peer only seeds a tab's state from the ONE shared document, and
    // never decides which tab an open shows — FindOpenTab does that.
    private WorkspaceTabViewModel? FindSamePathTab(
        WorkspaceItemState item,
        WorkspaceTabViewModel? excluding = null) =>
        item.Kind == WorkspaceItemKind.Markdown
            ? Groups.SelectMany(group => group.Tabs).FirstOrDefault(tab =>
                !ReferenceEquals(tab, excluding)
                && tab.IsMarkdown
                && string.Equals(tab.Path, item.Path, StringComparison.Ordinal))
            : null;

    /// <summary>The review's tab-route seam (W4-3): a file with an
    /// open tab must toggle through THAT tab's guarded path so the
    /// buffer re-baselines — a direct session write would leave the
    /// open editor stale. The result distinguishes refusals from
    /// started toggles (adversarial round 1: a lossy bool armed
    /// refresh state for refusals), and the row's snapshot hash is
    /// verified against the tab's SAVED content first — a stale
    /// ordinal against newer content could toggle a different task.
    /// Plan 47 CB-46 (#1955, 6934738955.5): at the review toggle's turn
    /// (<paramref name="atItsTurn"/>) a tab that passes the gates is handed
    /// back with the completion, and the review runs its toggle inside the
    /// review's own ticket.</summary>
    private SlateWindows.Panels.ReviewToggleTurn TryToggleTaskInOpenTab(
        string path, TaskItem task, string expectedContentHash, bool atItsTurn)
    {
        WorkspaceTabViewModel? tab = Groups
            .SelectMany(group => group.Tabs)
            .FirstOrDefault(candidate => candidate.IsMarkdown
                && string.Equals(candidate.Path, path, StringComparison.Ordinal));
        if (tab is null)
        {
            return new(SlateWindows.Panels.ReviewToggleRoute.NoOpenTab, null, null);
        }
        if (tab.IsDirty)
        {
            _announce(new A11yEvent.TaskToggleUnsaved(
                System.IO.Path.GetFileName(tab.Path)));
            return new(SlateWindows.Panels.ReviewToggleRoute.RefusedDirty, null, null);
        }
        // Round 9: an externally rewritten file leaves this clean
        // tab AND rows born from its baseline sharing the obsolete
        // hash — matching vacuously. Refusing here (instead of
        // letting the core CAS conflict) breaks the retry loop the
        // doomed write would otherwise announce forever.
        if (tab.IsExternallyStale
            || !string.Equals(
                tab.SavedContentHash, expectedContentHash, StringComparison.Ordinal))
        {
            _announce(new A11yEvent.TaskToggleConflict(
                System.IO.Path.GetFileName(tab.Path)));
            return new(SlateWindows.Panels.ReviewToggleRoute.RefusedStale, null, null);
        }
        Action<SaveReport?, VaultException?, string?, bool> completion =
            TaskToggleCompletion(path, task, tab.SavedContentHash);
        if (atItsTurn)
        {
            return new(SlateWindows.Panels.ReviewToggleRoute.Started, tab, completion);
        }
        return new(
            tab.ToggleTask(task, _announce, completion) switch
            {
                TabTaskToggle.Started => SlateWindows.Panels.ReviewToggleRoute.Started,
                // Busy: the tab announced; the review must NOT arm a
                // refresh for an operation that never ran.
                TabTaskToggle.RefusedBusy => SlateWindows.Panels.ReviewToggleRoute.RefusedBusy,
                // A dirty race between the check above and the call.
                _ => SlateWindows.Panels.ReviewToggleRoute.RefusedDirty,
            },
            tab,
            null);
    }

    /// <summary>Terminal-state handling for tab-routed toggles that
    /// OUTLIVES the originating tab (adversarial rounds 3-4, both
    /// the review route and the note panel's): closing the tab
    /// mid-flight must not eat the outcome. Failures disarm the
    /// review's pending refresh; successes announce when the tab
    /// could not, re-snapshot the panels and the review, and give
    /// orphaned same-path tabs the divergence honesty. A write that
    /// landed but was not indexed (plan 47 CB-14) is announced here
    /// after the note's tabs are reconciled, whether or not the tab
    /// published.</summary>
    private Action<SaveReport?, VaultException?, string?, bool> TaskToggleCompletion(
        string path, TaskItem task, string? preToggleHash)
    {
        string fileName = System.IO.Path.GetFileName(path);
        return (report, error, postFailureDiskHash, publishedThroughTab) =>
        {
            if (report is null)
            {
                // No SaveReport does NOT mean disk is unchanged
                // (adversarial round 11): the core writes the FILE
                // before committing the index, so a post-write
                // failure leaves the checkbox flipped on disk with
                // no report. The worker read the disk back — a moved
                // hash reconciles tabs and re-snapshots both task
                // surfaces instead of retaining an obsolete clean
                // editor over changed disk.
                if (postFailureDiskHash is null
                    && error is VaultException.SavedButUnindexed landedWrite)
                {
                    // Plan 47 CB-14: a landed write names the hash it
                    // wrote, so an unreadable read-back still reconciles
                    // the note's tabs over it (the tab route's own rule).
                    postFailureDiskHash = landedWrite.newContentHash;
                }
                bool diskMoved = postFailureDiskHash is not null
                    && preToggleHash is not null
                    && !string.Equals(
                        postFailureDiskHash, preToggleHash, StringComparison.Ordinal);
                // A WriteConflict refused BEFORE any write — the one
                // failure whose no-write outcome is CERTAIN. Every
                // other failure with an unreadable read-back is
                // UNKNOWN, and unknown fails closed (round 16):
                // treating it as "no write" would let both surfaces
                // query a possibly-stale index with nothing barring
                // them.
                bool outcomeUnknown = postFailureDiskHash is null
                    && error is not VaultException.WriteConflict;
                // Repair the INDEX first (adversarial round 12): the
                // real failure window is file-written / index-
                // uncommitted, so reloading before the repair would
                // re-query the stale index and resurrect the pre-write
                // state as ghost rows. Tab reconciliation is hash-truth
                // and runs when the hash is known; the surface reloads
                // are GATED on the repair succeeding (rounds 14-15) — a
                // failed repair enters the SHARED quarantine, which
                // bars both surfaces' queries until a retry lands. Each
                // step is attempted though a sentence before it throws
                // (plan 47 CB-9a's rule; CB-14 put the landed sentence
                // after the reconcile, so a throwing reconcile sentence
                // must not take it down).
                bool repaired = false;
                AdmittedPublication.RunEvery(
                    () => repaired = (diskMoved || outcomeUnknown)
                        && _taskIndexRepairs.TryRepairNow(path, out _),
                    () =>
                    {
                        if (diskMoved)
                        {
                            ReconcileTabsAfterDirectTaskWrite(path, postFailureDiskHash!);
                        }
                    },
                    () =>
                    {
                        if (repaired)
                        {
                            // Plan 47 CB-46 (#1989): a note gone from disk keeps
                            // its side lists, as its tab keeps its text. Core
                            // found no file and wrote nothing, and a reload
                            // would empty the lists.
                            if (diskMoved || !IsMissingFromDiskAt(path))
                            {
                                NotePersisted(path);
                            }
                            TasksReview.NoteRefreshed(path);
                        }
                    },
                    // Idempotent after NoteRefreshed consumed the marker;
                    // disarms it when disk truly never changed.
                    () => TasksReview.ToggleAbandoned(path),
                    () =>
                    {
                        if (error is VaultException.SavedButUnindexed unindexed)
                        {
                            // Plan 47 CB-14 (#1660; CD8 as the lead ruled):
                            // the write landed, so the toggle says so, AFTER
                            // the reconcile above (a High line raised after it
                            // would cut it), whether or not the tab published:
                            // a tab that published left the sentence to this
                            // completion.
                            _announce(new A11yEvent.TaskToggledUnindexed(!task.Completed, unindexed.detail));
                        }
                        else if (!publishedThroughTab)
                        {
                            if (error is VaultException.WriteConflict)
                            {
                                _announce(new A11yEvent.TaskToggleConflict(fileName));
                            }
                            else
                            {
                                _announce(new A11yEvent.TaskToggleFailed(
                                    SlateUniffiMethods.VaultErrorDetail(error!)));
                            }
                        }
                    });
                return;
            }
            if (!publishedThroughTab)
            {
                _announce(new A11yEvent.TaskToggled(!task.Completed));
            }
            // Refreshes are completion-driven, independent of the
            // tab's lifetime: the panel save funnel and the review
            // NoteRefreshed can't fire from a disposed tab, and
            // same-path tabs that lost their mirror source (or raced
            // open) re-baseline honesty here.
            NotePersisted(path);
            TasksReview.NoteRefreshed(path);
            ReconcileTabsAfterDirectTaskWrite(path, report.NewContentHash);
        };
    }

    /// <summary>Plan 47 CB-46 (#1989): whether an open Markdown tab holds
    /// <paramref name="path"/> as a note gone from disk.</summary>
    private bool IsMissingFromDiskAt(string path) =>
        Groups.SelectMany(group => group.Tabs).Any(tab =>
            tab.IsMarkdown
            && tab.IsMissingFromDisk
            && string.Equals(tab.Path, path, StringComparison.Ordinal));

    /// <summary>A task toggle changed <paramref name="path"/> on disk
    /// WITHOUT publishing through an open tab (adversarial round 3):
    /// either the review's tabless route decided before a tab raced
    /// open, or the originating tab was disposed mid-flight and its
    /// same-path peers lost their mirror source. Any tab still
    /// holding pre-write content is a stale editor over changed disk
    /// — it gets the tab's own divergence honesty.</summary>
    private void ReconcileTabsAfterDirectTaskWrite(string path, string newContentHash)
    {
        // Each tab is a step of its own (plan 47 CB-9a; codex round 1):
        // the sentence one stale tab is told may throw, and the next tab
        // on the note is still reconciled.
        Action[] tabs = [.. Groups
            .SelectMany(group => group.Tabs)
            .Where(tab => tab.IsMarkdown && string.Equals(tab.Path, path, StringComparison.Ordinal))
            .Select<WorkspaceTabViewModel, Action>(tab => () => tab.ReconcileAfterExternalTaskWrite(newContentHash, _announce))];
        AdmittedPublication.RunEvery(tabs);
    }

    /// <summary>The panels' task-toggle seam (W4-3): the guarded tab
    /// path owns conflict detection, generation gating, and the
    /// canonical announcements. The tab's raw ToggleTask refuses
    /// dirty WITHOUT announcing, so the refusal is spoken here (the
    /// reading-view precedent). The row's snapshot hash is verified
    /// against the tab's SAVED content first (adversarial round 2):
    /// panel rows survive a save until the async refresh publishes,
    /// and the tab's own CAS uses the CURRENT hash — it would happily
    /// toggle whichever task inherited a stale row's ordinal.</summary>
    private bool TogglePanelTask(TaskItem task, string expectedContentHash)
    {
        if (ActiveGroup.ActiveTab is not { IsMarkdown: true } tab)
        {
            return false;
        }
        if (tab.IsDirty)
        {
            _announce(new A11yEvent.TaskToggleUnsaved(
                System.IO.Path.GetFileName(tab.Path)));
            return true;
        }
        if (tab.IsExternallyStale
            || !string.Equals(
                tab.SavedContentHash, expectedContentHash, StringComparison.Ordinal))
        {
            _announce(new A11yEvent.TaskToggleConflict(
                System.IO.Path.GetFileName(tab.Path)));
            Panels.ReloadTasks();
            return true;
        }
        // The same terminal completion as the review route
        // (adversarial round 4): a panel toggle whose tab is closed
        // mid-flight must still announce and re-snapshot.
        return tab.ToggleTask(
                task,
                _announce,
                TaskToggleCompletion(tab.Path, task, tab.SavedContentHash))
            != TabTaskToggle.Refused;
    }

    /// <summary>The review's row-activation seam (adversarial rounds
    /// 6 and 8): open the file if it isn't the active note, then
    /// verify the row's snapshot hash against the tab's SAVED
    /// content and refuse DIRTY buffers before scrolling — the
    /// snapshot's byte offset only means anything against the exact
    /// text the caret would move through, and the toggle paths
    /// already guard both conditions.</summary>
    private SlateWindows.Panels.ReviewOpenRoute TryActivateTaskRow(
        string path, TaskItem task, string expectedContentHash)
    {
        bool wasActive = ActiveGroup.ActiveTab is WorkspaceTabViewModel
        {
            IsMarkdown: true
        } active
            && string.Equals(active.Path, path, StringComparison.Ordinal);
        if (!wasActive)
        {
            bool navigated = false;
            RunWorkspaceMutation(
                () => navigated = OpenPathCore(path, WorkspaceOpenTarget.CurrentTab));
            if (!navigated)
            {
                return SlateWindows.Panels.ReviewOpenRoute.OpenFailed;
            }
        }
        if (ActiveGroup.ActiveTab is not WorkspaceTabViewModel { IsMarkdown: true } tab
            || !string.Equals(tab.Path, path, StringComparison.Ordinal))
        {
            return SlateWindows.Panels.ReviewOpenRoute.OpenFailed;
        }
        // Dirty buffers refuse (adversarial round 8): the saved hash
        // still matches the row, but the LIVE text the caret moves
        // through has shifted under unsaved edits — a saved-content
        // offset can land on unrelated words while announcing
        // success. The platform's dirty posture (editor, panel, and
        // review toggles) extends to activation; a divergence from
        // the mac review's unverified line scroll, recorded.
        if (tab.IsDirty)
        {
            return SlateWindows.Panels.ReviewOpenRoute.RefusedDirty;
        }
        // Round 9: after an EXTERNAL write, a clean-but-obsolete tab
        // and rows born from the same baseline match each other
        // vacuously — the index-derived staleness refuses too.
        if (tab.IsExternallyStale
            || !string.Equals(
                tab.SavedContentHash, expectedContentHash, StringComparison.Ordinal))
        {
            return SlateWindows.Panels.ReviewOpenRoute.RefusedStale;
        }
        ScrollToPanelTask(task);
        return wasActive
            ? SlateWindows.Panels.ReviewOpenRoute.ScrolledInPlace
            : SlateWindows.Panels.ReviewOpenRoute.Opened;
    }

    /// <summary>The note panel's activation seam (adversarial round
    /// 7, the review guard's note-panel twin): after a save, the old
    /// rows stay actionable until the async refresh publishes, and a
    /// stale byte offset against the new text moves the caret to
    /// unrelated content. A hash mismatch refuses SILENTLY — the
    /// panel's activation posture is a silent scroll, so the caret
    /// NOT moving is the honest observable — and re-snapshots.</summary>
    private void ScrollToPanelTaskIfCurrent(TaskItem task, string expectedContentHash)
    {
        if (ActiveGroup.ActiveTab is not { IsMarkdown: true } tab)
        {
            return;
        }
        // Dirty buffers refuse LOUDLY (adversarial round 8): the
        // saved hash still matches these rows, but unsaved edits
        // have shifted the live text — a saved-content offset can
        // park the caret on unrelated words. The panel's toggle
        // already announces its dirty refusal; activation joins it
        // (W0.5-3 residue: the TaskToggleUnsaved family's wording
        // with the activation verb).
        if (tab.IsDirty)
        {
            _announce(new A11yEvent.HostComposed(
                $"Cannot open this task. The editor has unsaved changes in {System.IO.Path.GetFileName(tab.Path)}. Save the note first.",
                A11yPriority.High));
            return;
        }
        if (tab.IsExternallyStale
            || !string.Equals(
                tab.SavedContentHash, expectedContentHash, StringComparison.Ordinal))
        {
            Panels.ReloadTasks();
            return;
        }
        ScrollToPanelTask(task);
    }

    /// <summary>The panels' task-activation seam (W4-3): park the
    /// caret at the task's line start — a silent scroll, the mac
    /// note-panel behavior (the caret move is the observable).</summary>
    private void ScrollToPanelTask(TaskItem task)
    {
        if (ActiveGroup.ActiveTab is not { IsMarkdown: true } tab
            || tab.EditorInteractions is null)
        {
            return;
        }
        string source = tab.Text;
        uint byteOffset = Math.Min(
            task.ByteOffset, checked((uint)Encoding.UTF8.GetByteCount(source)));
        int target = checked((int)SlateUniffiMethods.TextByteToUtf16(
            source, byteOffset));
        tab.EditorInteractions.RequestCaret(target);
    }

    private void MirrorSamePathDocumentState(
        WorkspaceTabViewModel source,
        EditorDocumentSyncEvent? syncEvent)
    {
        if (!source.IsMarkdown)
        {
            return;
        }

        foreach (WorkspaceTabViewModel peer in Groups.SelectMany(group => group.Tabs))
        {
            if (!ReferenceEquals(peer, source)
                && peer.IsMarkdown
                && string.Equals(peer.Path, source.Path, StringComparison.Ordinal))
            {
                if (syncEvent is null)
                {
                    peer.MirrorDocumentStateFrom(source, reconstructUndoHistory: false);
                }
                else
                {
                    peer.ApplyPeerDocumentEvent(source, syncEvent);
                }
            }
        }

        // A null sync event on a CLEAN buffer is a whole-document
        // refresh — the task-toggle publish re-baselines saved
        // (W4-3), or a landed-but-unindexed toggle marked the note
        // stale (plan 47 CB-14): the panels re-read what just changed
        // on disk (the save command's own funnel covers ordinary
        // saves).
        if (syncEvent is null && !source.IsDirty)
        {
            // Plan 47 CB-46 (#1989): a note that left the disk has no new
            // bytes to read. Its invalidation raises this event for its
            // peers, and the re-read at the spelling that had just gone
            // published the outline, the tasks, the citations and the
            // history list empty, so a re-seat that brought the note back
            // under another spelling found no rows to keep. The lists keep
            // their rows until a follow, a note change or a save reloads
            // them; a read fault keeps the outline the same way. The reads
            // already out are retired where the note is marked missing
            // (NoteLeftDisk).
            if (!source.IsMissingFromDisk)
            {
                NotePersisted(source.Path);
            }
            TasksReview.NoteRefreshed(source.Path);
        }
    }

    public void InvalidateModifiedPath(string path)
    {
        string modified = NormalizeWorkspacePath(path);
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            if (tab.IsMarkdown
                && string.Equals(tab.Path, modified, StringComparison.Ordinal))
            {
                tab.InvalidateExternalState();
                // Round 9: an external write leaves this CLEAN tab
                // and any task rows born from its baseline sharing
                // the same obsolete hash — they match each other
                // vacuously, so the snapshot-identity guards need an
                // index-derived staleness signal to refuse on.
                tab.RefreshExternalStaleness();
            }
        }
    }

    /// <summary>
    /// W3-5: embed cards resolve content from OTHER files, so every
    /// open reading model gets the vault change stream and applies
    /// its own reverse-dependency filter (a target-note save after
    /// publication previously refreshed nothing — stale cards until
    /// a mode cycle).
    /// </summary>
    public void NotifyReadingOfVaultChange(FileChangeKind kind, string path)
    {
        string changed = NormalizeWorkspacePath(path);
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            tab.Reading?.NotifyVaultFileChanged(kind, changed);
        }
    }
    public void InvalidateAllInteractionStates()
    {
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            tab.InvalidateExternalState();
        }
    }
    private static bool IsPathBacked(WorkspaceItemState item) =>
        item.Kind is WorkspaceItemKind.Markdown or WorkspaceItemKind.Canvas or WorkspaceItemKind.Base;

    private static string NormalizeWorkspacePath(string path) =>
        string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : path.Replace('\\', '/').TrimEnd('/');

    private static bool IsSameOrDescendantPath(string path, string ancestor)
    {
        string normalized = NormalizeWorkspacePath(path);
        return string.Equals(normalized, ancestor, StringComparison.Ordinal)
            || normalized.StartsWith(ancestor + "/", StringComparison.Ordinal);
    }

    /// <summary>Plan 47 CB-35b (#2070), the lead's ruling on the wall-clock census: the calls of
    /// <see cref="TryRetargetPath"/> made on this thread, each one path compared with a rename.
    /// The cost facts read it before and after the work they measure, so a cost that grows
    /// faster than they allow fails on a count, not a clock; it is per thread, so facts on other
    /// threads cannot move it, and nothing else reads it.</summary>
    [ThreadStatic]
    private static long t_pathComparisons;

    internal static long PathComparisonsForTests => t_pathComparisons;

    internal static bool TryRetargetPath(
        string path,
        string source,
        string destination,
        out string retargeted)
    {
        t_pathComparisons++;
        string normalized = NormalizeWorkspacePath(path);
        if (string.Equals(normalized, source, StringComparison.Ordinal))
        {
            retargeted = destination;
            return true;
        }

        if (normalized.StartsWith(source + "/", StringComparison.Ordinal))
        {
            retargeted = destination + normalized[source.Length..];
            return true;
        }

        retargeted = normalized;
        return false;
    }

}
