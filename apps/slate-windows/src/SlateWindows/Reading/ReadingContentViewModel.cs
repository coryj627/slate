// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO;
using System.Windows.Documents;
using System.Windows.Threading;
using uniffi.slate_uniffi;

namespace SlateWindows.Reading;

/// <summary>
/// The reading view's projection pipeline — `w3_inline_runs_spec.md`
/// §10.1 as shipped code.
///
/// One parse per refresh, never per render: the FFI pair
/// (<c>ReadingBlocksSource</c> + <c>ReadingInlineSegmentsSource</c>) and
/// the citation/record fetches run off the dispatcher on
/// <see cref="Task.Run(Action)"/>; only the WPF tree construction
/// happens on the dispatcher. The result is memoized on
/// <b>(text, citations, records)</b> — §10.1 names keying on text alone
/// as the mac-learned defect (`testParseCacheInvalidatesWhenRecordsChange`):
/// it freezes a note's link styling at whatever the first render saw.
///
/// Publication is gated on the standard tuple — disposed, refresh
/// generation, tab path (ordinal), editor revision, and the session's
/// interaction generation — the same shape
/// <see cref="EditorInteractionCoordinator"/> uses, so a stale
/// background result can never publish over a newer state.
/// </summary>
internal sealed class ReadingContentViewModel : BindableBase, IDisposable
{
    private const int MaximumBackgroundRefreshAttempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan EditDebounce = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// §W3-1 item 9 (spike-measured): build cost is linear at ~0.2 ms
    /// per block, so the ceiling render is kept stall-free by CHUNKED
    /// construction — one dispatcher pass per chunk at Background
    /// priority — never by a faster inner loop.
    /// </summary>
    internal const int BuildChunkBlocks = 250;

    /// <summary>
    /// The documented ceiling (≈0.5 MB / 2–3k blocks without
    /// virtualization). Mac logs its perf note at the same 2,000
    /// (`perfNoteBlockThreshold`); Windows additionally enters the
    /// deliberate degraded mode the spike obligated: the first 2,000
    /// blocks render, a terminal notice says so, and the announcement
    /// narrates it.
    /// </summary>
    internal const int MaximumRenderedBlocks = 2_000;

    private readonly VaultSession _session;
    private readonly WorkspaceTabViewModel _tab;
    private readonly Action<A11yEvent> _announce;
    private readonly bool _synchronousForTests;
    private readonly Dispatcher? _dispatcher;

    private bool _disposed;
    private int _generation;

    /// <summary>#1279 (locked decision 05 §4): the live refresh's embed
    /// walks share one cancellation, retired with the generation — a
    /// superseded, detached, re-preferenced or disposed refresh stops its
    /// core walk at the next boundary instead of finishing the note.</summary>
    private CoreRequestCancellation? _fetchCancel;
    private int _fetchesCancelledForTests;

    /// <summary>The generation whose refresh is still live (its
    /// publish or terminal-failure state can still land). -1 when the
    /// current generation has no refresh — the state a surface detach
    /// leaves behind, which a rebind must repair by refreshing even
    /// before the first publication.</summary>
    private int _liveRefreshGeneration = -1;

    // W7-7 PR 7 (codex AR-18 review round 2, finding 5): the generation a
    // rescan requested — its publication is the rescan's, so its failure or
    // degraded notice is counted by the rescan's one sentence and never
    // spoken here. -1 when the current refresh is not a rescan's.
    private int _silentGeneration = -1;

    /// <summary>Plan 47 CB-26 (the merge judge's M6): a fold's rebuild, which
    /// shows the degraded notice without saying it again; unlike
    /// <see cref="_silentGeneration"/> it leaves a terminal failure
    /// spoken.</summary>
    private int _quietDegradedGeneration = -1;

    /// <summary>Plan 47 CB-46 (#1999, the owner's call of 2026-12-24: once a
    /// tab, since the reader has heard it): this model has given the reader
    /// the 2,000-block notice, spoken, or shown under a rescan's silence. A
    /// later projection shows the notice without saying it again: another
    /// writer's bytes, a watcher's refresh, a preference change, a tab
    /// switch's rebuild. The reader's own switch into reading mode
    /// (<see cref="Activate()"/>) gives it again, and a note opened in the
    /// tab is a new model that has not given it.</summary>
    private bool _degradedNoticeHeard;

    /// <summary>Plan 47 CB-46 (Codex round 1): the reader's own switch into
    /// reading mode asked for the notice, and nothing has answered yet. The
    /// next projection this model completes answers it, saying the notice
    /// when it ends in one; a memo hit or a terminal failure of the current
    /// refresh answers it without a word. A refresh superseded or retried
    /// after a drift leaves it to the refresh after, and so does a surface's
    /// detach (Codex round 2): a split or a collapse mounts the tab's view
    /// again with the tab still shown. The reader leaving the tab or reading
    /// mode drops it (<see cref="WithdrawNoticeRequest"/>). The switch never
    /// clears <see cref="_degradedNoticeHeard"/>, so no failure or cancel
    /// path has a heard state to put back.</summary>
    private bool _noticeRequested;

    /// <summary>Plan 47 CB-46 (#1999, Codex round 2): the reader left this
    /// tab, or left reading mode, before the switch's projection answered
    /// the ask, so the ask goes. A return to the tab is no switch into
    /// reading mode: its fast path shows the complete projection again, and
    /// a rebuild on the return is the tab's, which says nothing once the
    /// notice was heard. A projection that lands while the tab is in the
    /// editor says nothing either.</summary>
    internal void WithdrawNoticeRequest() => _noticeRequested = false;

    // Finding 4: every background fetch in flight, drained by a close
    // before the session is disposed.
    private readonly object _refreshWorkGate = new();
    private readonly HashSet<Task> _refreshWork = [];

    /// <summary>W7-7 PR 8 (R-10): the generation whose refresh failed
    /// terminally; a newer refresh is a newer generation, so the failure is
    /// never mistaken for its outcome.</summary>
    private int _failedGeneration = -1;

    /// <summary>Every write of the live generation goes through here, so a
    /// surface hears when a refresh starts and when it settles — a rescan's
    /// silent re-projection included (W7-7 PR 7).</summary>
    private int LiveRefreshGeneration
    {
        get => _liveRefreshGeneration;
        set
        {
            bool wasInFlight = _liveRefreshGeneration != -1;
            _liveRefreshGeneration = value;
            if (wasInFlight != (value != -1))
            {
                OnPropertyChanged(nameof(RefreshInFlight));
            }
        }
    }

    /// <summary>W7-7 PR 8 (R-10): a refresh of the current generation is
    /// still live — its publish or its terminal failure can still land. A
    /// reading surface holds a focus landing until it settles, so the reader
    /// is never seated on a projection this refresh is about to replace (the
    /// return to reading mode after an edit made elsewhere).</summary>
    internal bool RefreshInFlight => _liveRefreshGeneration != -1;

    /// <summary>W7-7 PR 8 (R-10): the current generation's refresh failed
    /// terminally — whether its notice replaced the shown content or the
    /// content was kept. A landing held for that refresh is refused.</summary>
    internal bool LastRefreshFailed => _failedGeneration == _generation;
    private FlowDocument? _document;
    private bool _isLoading;
    private DispatcherTimer? _editDebounce;
    private ICSharpCode.AvalonEdit.Document.TextDocument? _observedDocument;

    /// <summary>Last published memo key; see <see cref="MemoKey"/>.</summary>
    private MemoKey? _memo;

    /// <summary>
    /// True only when <see cref="Document"/> references a projection
    /// that was FULLY built and delivered (single-shot, or a stream
    /// that completed into a subscriber). False for torsos: canceled
    /// streams, streams nobody heard, detached surfaces. The rebind
    /// skip and the terminal-failure preserve decision both consult
    /// it — Document being non-null proves nothing on its own, since
    /// the surface merge drains published documents.
    /// </summary>
    private bool _projectionComplete;

    /// <summary>
    /// Set while a rebind-triggered re-projection is in flight: the
    /// surface that just bound cannot trust what it shows, so a
    /// terminal failure during recovery must publish the visible
    /// notice instead of "preserving" content that may not exist.
    /// </summary>
    private bool _rebindRecovery;

    /// <summary>The records the published document was built against —
    /// activation must match against exactly these (§10.1 coherence:
    /// styling and activation share one snapshot).</summary>
    private OutgoingLink[] _publishedRecords = Array.Empty<OutgoingLink>();

    /// <summary>The task records fetched with the published snapshot —
    /// checkbox activation matches against exactly these (same §10.1
    /// coherence rule as <see cref="_publishedRecords"/>).</summary>
    private TaskItem[] _publishedTasks = Array.Empty<TaskItem>();

    private ReadingActivation? _activation;

    /// <summary>Vault-relative paths the PUBLISHED embed cards were
    /// resolved from (root + nested targets) — the reverse-dependency
    /// filter for target-note saves (W3-5 round 1: a target saved
    /// after publication scheduled nothing, leaving cards stale
    /// indefinitely).</summary>
    private readonly HashSet<string> _publishedEmbedDependencies =
        new(StringComparer.Ordinal);

    /// <summary>True when any published card is unresolved or
    /// degraded — a CREATED/renamed file might resolve it, so those
    /// events refresh even off the dependency set.</summary>
    private bool _publishedHasUnresolvedEmbeds;

    /// <summary>Plan 47 CB-46 PR 46-25 (#2023): true when a published link
    /// record is unresolved. Core heals a link's row in the transaction that
    /// creates or renames its target into place, so those events re-project
    /// the note, as for an unresolved card: the link draws resolved, and
    /// activation follows it.</summary>
    private bool _publishedHasUnresolvedLinks;

    private DispatcherTimer? _dependencyDebounce;

    /// <summary>Set when a dependency changed while this model was
    /// HIDDEN — the surface's same-projection rebind fast path
    /// consults it (field, 2026-07-30: the fast path reused a stale
    /// projection after a target-note save in another tab).</summary>
    internal bool HasPendingDependencyRefresh { get; private set; }

    /// <summary>The reader's caret offset when the surface detached —
    /// restored by the same-projection rebind fast path (field,
    /// 2026-07-30: the unconditional park lost the reading
    /// position on every tab switch).</summary>
    internal int SavedCaretOffsetForRebind { get; set; }

    /// <summary>Plan 47 CB-46 PR 46-90 (#2248): the reader's place in this
    /// model's note, kept when a reading view lets go of it, so the rebuild
    /// in the next view puts the caret back (a split or a collapse mounted
    /// the group's view again, or the reader came back through another
    /// reading tab). A same-item reload of a note still on disk hands it to
    /// the tab's next model (<see cref="KeepPlaceOf"/>). A model lives for
    /// one note: a change of item replaces it, and a rename keeps it.</summary>
    internal ReadingSurface.ReadingPlace? Place { get; set; }

    /// <summary>Plan 47 CB-46 PR 46-90: whether this model replaced one of
    /// the same note in a same-item reload (<see cref="KeepPlaceOf"/>), so a
    /// view that showed the replaced model leaves its newer place to this
    /// one.</summary>
    internal bool ReplacedSameNote { get; private set; }

    /// <summary>Plan 47 CB-46 PR 46-90: takes over the place
    /// <paramref name="replaced"/> kept for the same note, as a same-item
    /// reload keeps the note's folds; null hands over nothing.</summary>
    internal void KeepPlaceOf(ReadingContentViewModel? replaced)
    {
        ReplacedSameNote = replaced is not null;
        Place = replaced?.Place;
    }

    /// <summary>The fast-path companion: re-fetch NOW that a surface
    /// is attached again. The artifact digest turns a false alarm
    /// into a memo hit; real changes republish through the normal
    /// pipeline (the current document stays visible meanwhile).</summary>
    public void RefreshForDependencies()
    {
        HasPendingDependencyRefresh = false;
        if (!_disposed)
        {
            Refresh();
        }
    }

    /// <summary>Plan 47 CB-46 (#1999): the buffer revision of the projection
    /// on screen; -1 before the first. Codex round 2: it is recorded when a
    /// projection completes or a memo hit finds it already shown, never by
    /// a build that failed or was superseded, so a failure that keeps older
    /// content leaves the rebind fast path a refresh to make.</summary>
    private long _publishedRevision = -1;

    /// <summary>Plan 47 CB-46 (#1999): the surface's rebind fast path shows
    /// this model's complete projection again. In reading mode, buffer
    /// observation resumes where <see cref="OnSurfaceDetached"/> paused it,
    /// as <see cref="EnsureProjected"/> resumes it on a rebuild, so a later
    /// edit from a peer pane or another writer re-projects. A buffer that
    /// moved while the tab was hidden, or an edit still waiting for its
    /// debounce when the reader left, marks the projection stale the way a
    /// moved dependency does, and the fast path re-fetches it. A tab in the
    /// editor gains no observer and no refresh: its reading view is not
    /// shown.</summary>
    internal void ResumeBufferObservation()
    {
        if (_disposed || _synchronousForTests || !_tab.IsReadingMode)
        {
            return;
        }
        AttachObserver();
        if ((_tab.EditorSession?.Revision ?? -1) != _publishedRevision)
        {
            HasPendingDependencyRefresh = true;
        }
    }

    /// <summary>WB-21b (#1526): the reader's code preamble verbosity, read
    /// once per build; null reads Preamble only. Supplied at construction by
    /// the tab's one factory, never set afterwards.</summary>
    private readonly Func<CodePreambleVerbosity>? _codePreambleVerbosity;

    public ReadingContentViewModel(
        VaultSession session,
        WorkspaceTabViewModel tab,
        Action<A11yEvent> announce,
        bool synchronousForTests = false,
        Func<CodePreambleVerbosity>? codePreambleVerbosity = null)
    {
        _codePreambleVerbosity = codePreambleVerbosity;
        _session = session;
        _tab = tab;
        _announce = announce;
        _synchronousForTests = synchronousForTests;
        _dispatcher = synchronousForTests ? null : Dispatcher.CurrentDispatcher;
    }

    /// <summary>WB-9 (#1312): the tab this projection belongs to — what a
    /// surface's held landing follows across the tab's rescan reload.</summary>
    internal WorkspaceTabViewModel Tab => _tab;

    public FlowDocument? Document
    {
        get => _document;
        private set => SetField(ref _document, value);
    }

    /// <summary>
    /// Raised once per streamed chunk after the first publish: the
    /// surface moves the fragment's blocks into its persistent document
    /// and re-collects landmarks. Fragments are dispatcher-built, so
    /// the handler runs on the same thread that owns the document.
    /// </summary>
    public event Action<FlowDocument>? BlocksAppended;


    public bool IsLoading
    {
        get => _isLoading;
        private set => SetField(ref _isLoading, value);
    }

    public Action<A11yEvent> Announce => _announce;

    /// <summary>
    /// Re-project for a (re)binding surface. The surface's merge
    /// CONSUMES the published document's blocks, and one surface
    /// instance is shared across a group's tabs — so a model that
    /// rebinds after another reading tab was displayed holds an
    /// emptied projection nothing can re-apply (measured as a blank
    /// surface on switching back between two reading-mode tabs).
    /// Dropping the memo forces the next publish to rebuild; streamed
    /// chunks that fired before any surface was attached are recovered
    /// the same way. No-op before the first publish — the in-flight
    /// refresh will reach the new binding through PropertyChanged.
    /// </summary>
    public void EnsureProjected()
    {
        if (_disposed)
        {
            return;
        }
        // Rebinding also resumes buffer observation a tab deactivation
        // paused (Deactivate detaches; the surface's bind is the
        // "shown again" signal).
        AttachObserver();
        if (_document is null)
        {
            // Nothing published yet. If a refresh is still live its
            // publication reaches this binding through PropertyChanged
            // — but a detach-canceled first refresh left NOTHING
            // pending, and returning here stranded the surface on its
            // loading placeholder forever (A→B→A before A published).
            if (_liveRefreshGeneration != _generation)
            {
                Refresh();
            }
            return;
        }
        _memo = null;
        _rebindRecovery = true;
        HasPendingDependencyRefresh = false;
        Refresh();
    }

    /// <summary>True when the published document is a complete,
    /// delivered projection — the only state a rebinding surface may
    /// display without re-projecting.</summary>
    internal bool ProjectionComplete => _projectionComplete;

    /// <summary>
    /// Preference-change invalidation (W3-2 round 1): drop the memo so
    /// the NEXT projection re-renders with the new prefs, and refresh
    /// NOW only when a surface is actually attached (the
    /// BlocksAppended subscription is the attachment signal). Unlike
    /// <see cref="EnsureProjected"/> this attaches no observers and
    /// sets no rebind-recovery state — hidden models must not start
    /// discarded background builds, and a later terminal failure must
    /// not replace valid displayed content with the failure notice.
    /// </summary>
    public void InvalidateForPrefsChange()
    {
        if (_disposed)
        {
            return;
        }
        _memo = null;
        if (BlocksAppended is not null)
        {
            Refresh();
            return;
        }
        // Unbound, but a refresh may be IN FLIGHT (round 2: a restored
        // tab's constructor projection races the prefs change, and
        // set_math_prefs does not advance the session generation, so a
        // stale-prefs publish would pass every gate and memoize).
        // Poison the generation so nothing rendered with the old prefs
        // can land; retiring the live marker makes the next bind's
        // EnsureProjected restart — the pre-publication rebind
        // machinery already handles exactly this shape.
        ReadingSurface.CensusDiag($"reading prefs invalidated unbound at {_generation}");
        _generation++;
        LiveRefreshGeneration = -1;
        RetireFetch();
        // WB-21b red team: a hidden reading tab's complete projection is
        // reused by the surface's rebind fast path, which never calls
        // EnsureProjected — so mark it stale the way a moved dependency
        // does: the old content stays visible while the re-fetch (no memo
        // to hit) rebuilds it under the new preferences.
        HasPendingDependencyRefresh = true;
    }

    /// <summary>
    /// The surface unbound this model (tab switch, template rebind).
    /// The stream MUST die here: chunk continuations append into list
    /// objects that now belong to whatever the surface shows next —
    /// without this, note A's stream grows a list mounted under note
    /// B. The generation bump aborts every pending continuation and
    /// in-flight publish at its gate (dispatcher-serial, so no chunk
    /// can slip between detach and the check); the memo drops so the
    /// next binding re-projects instead of trusting a torso.
    /// </summary>
    internal void OnSurfaceDetached()
    {
        if (_disposed)
        {
            return;
        }
        // This is the true "no longer visible" signal — the shared
        // surface just rebound away — so buffer observation pauses
        // HERE, not on tab Deactivate (which also fires on split-pane
        // focus moves while the tab stays visible). EnsureProjected, or
        // the fast path's ResumeBufferObservation, re-attaches on the next
        // bind.
        ReadingSurface.CensusDiag($"reading detached at {_generation}");
        Deactivate();
        _generation++;
        LiveRefreshGeneration = -1;
        RetireFetch();
        // Plan 47 CB-46 (#1999, Codex round 2): a switch's ask for the notice
        // stays. A split or a collapse unbinds this surface with the tab still
        // shown, and the rebuild in the view mounted again answers it; the
        // reader leaving the tab or reading mode drops it there
        // (WithdrawNoticeRequest). The refresh retired above owed the reader
        // that answer, so a rebind through the fast path re-fetches it, as
        // for a moved dependency.
        if (_noticeRequested)
        {
            HasPendingDependencyRefresh = true;
        }
        // WB-20: the stage stops with the surface; the rebind fast path
        // resumes it (_pendingDiagrams is kept).
        RetireDiagramStage();
        _memo = null;
        // Plan 47 CB-46 (#2152): a landed stage left a fence to retry, and the
        // rebind fast path would show it again as it stands (a switch to
        // another tab and back is the reader's next show), so that path
        // re-fetches, as for a moved dependency, and the retry asks core again.
        if (_diagramRetryOwed)
        {
            HasPendingDependencyRefresh = true;
        }
        // Plan 47 CB-26 (Codex round 2): a fold queued behind the refresh
        // this detach retired never rebuilt the content the rebind fast path
        // shows again, so that path re-fetches it, as for a moved dependency.
        if (_foldRebuildPending)
        {
            _foldRebuildPending = false;
            HasPendingDependencyRefresh = true;
        }
        // _projectionComplete is deliberately untouched: it is already
        // false for any in-flight stream (the case detach must poison),
        // and a COMPLETED projection stays valid — its blocks remain
        // mounted untouched across a reading→editor→back switch, which
        // is exactly the rebind the completeness-gated skip keeps free.
        IsLoading = false;
    }

    /// <summary>Activate one run kind (surface click/Enter path).</summary>
    public void Activate(ReadingInlineRunKind kind)
    {
        _activation ??= new ReadingActivation(
            _tab, _announce, () => _publishedRecords, _openExternalForTests);
        _activation.Activate(kind);
    }

    /// <summary>Open an embed card's ALREADY-RESOLVED source (W3-5) —
    /// see <see cref="ReadingActivation.ActivateResolvedEmbedSource"/>.</summary>
    public void ActivateResolvedEmbedSource(string path, LinkAnchor? anchor)
    {
        _activation ??= new ReadingActivation(
            _tab, _announce, () => _publishedRecords, _openExternalForTests);
        _activation.ActivateResolvedEmbedSource(path, anchor);
    }

    /// <summary>
    /// Copy a code block's source - the Copy button route (W3-4). The
    /// source travels on the button itself (a plain string Tag); the
    /// announcement is core's canonical "Code copied.".
    /// </summary>
    public void CopyCode(string source)
    {
        try
        {
            (ClipboardForTests ?? System.Windows.Clipboard.SetText)(source);
        }
        catch (System.Runtime.InteropServices.ExternalException exception)
        {
            // WPF surfaces clipboard contention as ExternalException
            // (COMException is only its subtype) — the MainWindow
            // CopyText precedent. Log + say so instead of letting a
            // busy clipboard crash the UI thread out of a click.
            HostLog.Write(HostDiagnosticEvent.ClipboardCopyFailed, exception);
            _announce(new A11yEvent.HostComposed(
                "Could not copy code. Try again.",
                A11yPriority.High));
            return;
        }
        _announce(new A11yEvent.CodeCopied());
    }

    /// <summary>Clipboard injection seam for tests.</summary>
    internal Action<string>? ClipboardForTests { get; set; }

    /// <summary>
    /// Toggle the task whose checkbox lives inside the given source
    /// block range (the range the builder stamped on the checkbox) —
    /// the byte-containment analog of mac's line-matched `taskRow`.
    /// Routes through the tab's core task command, so in-flight
    /// gating, write-conflict detection, and the canonical
    /// announcements are all the Tasks panel's.
    /// </summary>
    public void ToggleTaskAt(ulong blockByteStart, ulong blockByteEnd)
    {
        TaskItem? task = _publishedTasks.FirstOrDefault(t =>
            t.CheckboxStartByte >= blockByteStart && t.CheckboxStartByte < blockByteEnd);
        if (task is null)
        {
            // The snapshot predates the checkbox the user clicked —
            // mid-transition, same interim wording as the citation
            // cache's not-ready path.
            _announce(new A11yEvent.HostComposed(
                "Tasks are still loading; try again.",
                A11yPriority.Medium));
            return;
        }
        if (_tab.IsDirty)
        {
            // The editor's exact refusal (#158): the toggle's
            // post-save reload would overwrite unsaved edits.
            _announce(new A11yEvent.TaskToggleUnsaved(
                Path.GetFileName(_tab.Path)));
            return;
        }
        _ = _tab.ToggleTask(task, _announce);
    }

    /// <summary>Plan 47 CB-26 (#1775): the published blocks and artifacts the
    /// last publication built from, which a fold rebuilds from. Plan 47 CB-46
    /// (#1999, Codex round 2): with the buffer revision they were fetched
    /// from, which a completed build of them records as shown.</summary>
    private PublishedProjection? _published;

    private sealed record PublishedProjection(
        List<(ReadingBlock, ReadingBlockInlines)> Model,
        MemoKey Key,
        CodeBlock[] CodeBlocks,
        MathBlock[] MathBlocks,
        ReadingEmbedArtifact[] Embeds,
        OutgoingLink[] Records,
        string[] CalloutBodies,
        long Revision);

    /// <summary>Plan 47 CB-26 (R10): whether a callout is folded now, from the
    /// tab's store, the one source of truth; the authored marker when the
    /// reader has made no choice.</summary>
    internal bool CalloutFolded(ReadingCallout callout) =>
        callout.Foldable && (_tab.CalloutFoldChoice(callout.Key) ?? callout.AuthoredFolded);

    /// <summary>Plan 47 CB-26 (Design 4 and 5): folds or unfolds a callout.
    /// The store is read and written at once, so two presses before the
    /// rebuild lands fold and unfold; core's sentence is posted once; the
    /// document is rebuilt from the published blocks through the republish
    /// path.</summary>
    internal bool ToggleCallout(ReadingCallout callout)
    {
        if (!callout.Foldable)
        {
            return false;
        }
        bool folded = !CalloutFolded(callout);
        _ = _foldsToPutBack.TryAdd(callout.Key, _tab.CalloutFoldChoice(callout.Key));
        _tab.SetCalloutFold(callout.Key, folded);
        _announce(new A11yEvent.ReadingCalloutToggled(folded));
        if (RebuildForCallouts())
        {
            return true;
        }
        // The delta red team's F2: a rebuild that did not build (its failure
        // shown and spoken) leaves the content as it was, so the reader's
        // choice goes back with it: the store, the element's state and the
        // shown title agree, and a later build does not fold into the same
        // fault again. Plan 47 CB-46 PR 46-25: a build that threw put it back
        // in FailRefresh, and a projection that completed before a later step
        // threw keeps it (7269240331.7); with nothing to rebuild it goes back
        // here. False drops the surface's caret plan.
        if (_foldsToPutBack.Remove(callout.Key, out bool? choice))
        {
            _tab.PutCalloutFoldBack(callout.Key, choice);
        }
        return false;
    }

    /// <summary>Plan 47 CB-26 (R10): rebuilds the projection from the
    /// published blocks with the store's current folds; false when there is
    /// nothing to rebuild or its build failed (the delta red team's F2). A
    /// refresh in flight gets the rebuild once it
    /// settles (the red team's M1: it may end in a memo hit, which builds
    /// nothing, and titles of chunks already built would keep their old
    /// state); a fold's own rebuild still streaming is superseded by the new
    /// generation. The rebuild repeats no degraded notice (m2: a degraded
    /// note's notice is not said again after "Collapsed."), and its terminal
    /// failure is spoken (the merge judge's M6).</summary>
    internal bool RebuildForCallouts()
    {
        if (_disposed || _published is not { } published || Document is null)
        {
            return false;
        }
        if (LiveRefreshGeneration != -1)
        {
            _foldRebuildPending = true;
            return true;
        }
        // Codex round 4: the rebuild shows content a failed refresh kept, so
        // the failure stands for the new generation: a recovery rescan still
        // re-projects the note, and a held landing is still refused.
        bool failed = LastRefreshFailed;
        int generation = ++_generation;
        _foldsGeneration = generation;
        if (failed)
        {
            _failedGeneration = generation;
        }
        // The merge judge's M6: the rebuild repeats no degraded notice, and a
        // terminal failure during it is still spoken.
        _quietDegradedGeneration = generation;
        // The merge judge's M1: the build runs inside the terminal boundary
        // every other build has, so a builder fault from a key, the arrow's
        // click or the element's Invoke ends in the failure sentence, not in
        // an exception out of an input handler. The memo goes first: the
        // shown projection no longer matches a build with the store's folds,
        // so the retry the failure sentence asks for builds again.
        _memo = null;
        return RunPublishStep(generation, () => BuildProjection(generation, published));
    }

    /// <summary>Plan 47 CB-26 (M1): a fold made while a refresh was in
    /// flight.</summary>
    private bool _foldRebuildPending;

    /// <summary>Plan 47 CB-46 PR 46-25 (#1955, 7269240331.5 and .7): each
    /// callout toggled since the last projection built with every choice in
    /// the store, with the reader's choice before its first toggle. A terminal
    /// failure of the rebuild of <see cref="_foldsGeneration"/> puts them back
    /// (<see cref="FailRefresh"/>), wherever it threw: its own first chunk, a
    /// fold queued behind a refresh, or a later chunk streamed in its own
    /// dispatcher step. A projection that completes clears them first, so a
    /// step that throws after it, with the folded document shown, keeps the
    /// choice.</summary>
    private readonly Dictionary<string, bool?> _foldsToPutBack = new(StringComparer.Ordinal);

    /// <summary>The generation of the last fold rebuild; -1 before the
    /// first.</summary>
    private int _foldsGeneration = -1;

    /// <summary>The keys of <see cref="_foldsToPutBack"/> when the last build
    /// started: that build reads the store with those toggles in it, so its
    /// completion shows them.</summary>
    private string[] _foldsInBuild = [];

    /// <summary>Plan 47 CB-26: raised once a projection is complete, its last
    /// chunk appended, so the surface resolves or drops a caret anchor still
    /// waiting for its block (the red team's M2 and m1).</summary>
    internal event Action? ProjectionCompleted;

    private void RunPendingFoldRebuild()
    {
        if (_foldRebuildPending && LiveRefreshGeneration == -1)
        {
            _foldRebuildPending = false;
            RebuildForCallouts();
        }
    }

    private Func<string, bool>? _openExternalForTests;

    internal void SetExternalOpenerForTests(Func<string, bool> opener)
    {
        _openExternalForTests = opener;
        _activation = null;
    }

    /// <summary>
    /// Begin observing the live buffer while reading mode is active:
    /// undo, external sync, and any other text mutation re-projects
    /// after a short debounce. Idempotent; detached on
    /// <see cref="Deactivate"/> so a hidden reading view costs nothing.
    /// </summary>
    public void Activate()
    {
        if (_disposed || _synchronousForTests)
        {
            return;
        }
        AttachObserver();
        // Plan 47 CB-46 (#1999, Codex round 1): the reader asked for reading
        // mode, so the next projection this model completes says the
        // 2,000-block notice again. The heard state stays as it was, so a
        // refresh that fails before it builds leaves the notice heard.
        _noticeRequested = true;
        Refresh();
    }

    private void AttachObserver()
    {
        if (_synchronousForTests)
        {
            return;
        }
        if (_tab.EditorDocument is { } document
            && !ReferenceEquals(_observedDocument, document))
        {
            Detach();
            _observedDocument = document;
            document.TextChanged += Document_TextChanged;
        }
    }

    public void Deactivate()
    {
        Detach();
        _editDebounce?.Stop();
    }

    private void Detach()
    {
        if (_observedDocument is { } observed)
        {
            observed.TextChanged -= Document_TextChanged;
            _observedDocument = null;
        }
    }

    private void Document_TextChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }
        _editDebounce ??= new DispatcherTimer { Interval = EditDebounce };
        _editDebounce.Stop();
        _editDebounce.Tick -= EditDebounce_Tick;
        _editDebounce.Tick += EditDebounce_Tick;
        _editDebounce.Start();
    }

    private void EditDebounce_Tick(object? sender, EventArgs e)
    {
        _editDebounce?.Stop();
        Refresh();
    }

    /// <summary>Project the live buffer. Dispatcher thread only.</summary>
    public void Refresh() => Refresh(silent: false, CancellationToken.None);

    /// <summary>The refresh; <paramref name="silent"/> — a rescan's
    /// re-projection (W7-7 PR 7, round 2 finding 5) — publishes its failure
    /// or degraded notice without speaking it, and the rescan's
    /// <paramref name="cancellation"/> (finding 4) is checked at the worker
    /// boundary between the fetch's core calls: a cancelled fetch stops
    /// there and publishes nothing.</summary>
    private void Refresh(bool silent, CancellationToken cancellation)
    {
        if (_disposed || !_tab.IsMarkdown)
        {
            return;
        }

        int generation = ++_generation;
        ReadingSurface.CensusDiag($"reading refresh {generation}");
        LiveRefreshGeneration = generation;
        _silentGeneration = silent ? generation : -1;
        string text = _tab.Text;
        string path = _tab.Path;
        long revision = _tab.EditorSession?.Revision ?? -1;
        ulong sessionGeneration = _session.InteractionGeneration();
        // #1955 (46-71): the SVG decode cache and its
        // generation are read once, as the refresh starts, and every fetch
        // attempt hands them to the cache's Add. A vault close after this
        // advances the generation, so nothing this refresh decodes is kept.
        ReadingSvgDecodeCache? decodeCache = ReadingSvgDecodeCache.Current;
        long decodeGeneration = decodeCache?.Generation ?? 0;
        RetireFetch();
        var cancel = new CoreRequestCancellation();
        _fetchCancel = cancel;
        // The merge with follow-up B (#1279): a rescan's re-projection runs
        // under the refresh's core token like any other — and the run's
        // cancellation (W7-7 PR 7, finding 4) trips that token, so every
        // stage check and core walk stops for a cancelled rescan as for a
        // superseded refresh.
        CancellationTokenRegistration rescanLink = cancellation.Register(cancel.Cancel);

        if (_synchronousForTests)
        {
            try
            {
                FetchResult fetched = FetchGuarded(
                    _session, path, text, cancel.Token, decodeCache, decodeGeneration);
                // Its terminal publication settles the waiters (round 3,
                // finding 3).
                Publish(generation, path, revision, sessionGeneration, fetched, cancellation);
            }
            catch (Exception exception) when (
                exception is OperationCanceledException or VaultException.Cancelled
                && cancellation.IsCancellationRequested)
            {
                // The rescan that asked for this re-projection was cancelled:
                // nothing publishes and nothing is said.
                if (generation == _generation)
                {
                    LiveRefreshGeneration = -1;
                }

                SettlePublicationWaiters(generation, new OperationCanceledException(cancellation));
            }
            catch (VaultException.Cancelled)
            {
                // #1279: retired mid-walk; a newer generation owns the view.
                // The merge with follow-up B: an awaiting rescan settles with
                // the refresh that superseded this one, or now when none is
                // live — never left waiting on a publication that is not
                // coming.
                Interlocked.Increment(ref _fetchesCancelledForTests);
                SettleSupersededWaiters(generation);
            }
            catch (Exception exception)
            {
                RecordTerminalFailure(exception);
                FailRefresh(generation, exception);
            }
            finally
            {
                rescanLink.Dispose();
                cancel.Finish();
            }
            return;
        }

        IsLoading = true;
        TrackRefreshWork(Task.Run(async () =>
        {
            // The outer boundary exists because this task is
            // fire-and-forget: any exception the retry policy does not
            // recognize would otherwise fault a discarded task —
            // no diagnostic, no announcement, and (combined with a
            // pending model switch) the PREVIOUS note left on screen.
            try
            {
                FetchResult? fetched = null;
                for (int attempt = 1; attempt <= MaximumBackgroundRefreshAttempts; attempt++)
                {
                    try
                    {
                        fetched = FetchGuarded(
                            _session, path, text, cancel.Token, decodeCache, decodeGeneration);
                        break;
                    }
                    catch (Exception exception) when (
                        exception is (VaultException or IOException)
                            and not VaultException.Cancelled
                        && attempt < MaximumBackgroundRefreshAttempts
                        && !cancellation.IsCancellationRequested)
                    {
                        // Known-transient only; the last attempt and
                        // every other exception fall through to the
                        // terminal boundary. A refresh retired during the
                        // delay stops instead of retrying (codex round 4).
                        ThrowIfCancelled(cancel.Token);
                        await Task.Delay(RetryDelay, cancellation).ConfigureAwait(false);
                        ThrowIfCancelled(cancel.Token);
                    }
                }
                if (fetched is { } result)
                {
                    ReadingSurface.CensusDiag($"reading fetch {generation} done");
                    _ = _dispatcher!.InvokeAsync(() => RunPublishStep(
                        generation,
                        () => Publish(generation, path, revision, sessionGeneration, result, cancellation)));
                    PublicationQueuedHookForTests?.Invoke();
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // The rescan that asked for this re-projection was
                // cancelled (a close, a vault switch): nothing publishes
                // and nothing is said.
                _ = _dispatcher!.InvokeAsync(() =>
                {
                    if (generation == _generation)
                    {
                        LiveRefreshGeneration = -1;
                        IsLoading = false;
                    }

                    SettlePublicationWaiters(generation, new OperationCanceledException(cancellation));
                });
            }
            catch (VaultException.Cancelled) when (cancellation.IsCancellationRequested)
            {
                _ = _dispatcher!.InvokeAsync(() =>
                {
                    if (generation == _generation)
                    {
                        LiveRefreshGeneration = -1;
                        IsLoading = false;
                    }

                    SettlePublicationWaiters(generation, new OperationCanceledException(cancellation));
                });
            }
            catch (VaultException.Cancelled)
            {
                // #1279: the refresh was retired mid-walk — superseded,
                // detached or disposed. Not a failure: a newer generation
                // (or nothing) owns the view, so nothing publishes. The
                // merge with follow-up B: an awaiting rescan settles with
                // the refresh that superseded this one, or now when none is
                // live — a detach, a preference change, a disposal — never
                // left waiting on a publication that is not coming.
                ReadingSurface.CensusDiag($"reading fetch {generation} retired");
                Interlocked.Increment(ref _fetchesCancelledForTests);
                _ = _dispatcher!.InvokeAsync(() => SettleSupersededWaiters(generation));
            }
            catch (Exception exception)
            {
                // Terminal: an unconditional host diagnostic (event +
                // exception TYPE only, never payload text — W1-RT-01),
                // then a generation-gated user-visible failure state —
                // and the awaiting rescan settled WITH the failure it
                // shows (W7-7 PR 7, round 2 finding 5).
                ReadingSurface.CensusDiag($"reading fetch {generation} failed: {exception.GetType().Name}");
                RecordTerminalFailure(exception);
                _ = _dispatcher!.InvokeAsync(
                    () =>
                    {
                        FailRefresh(generation, exception);
                    });
            }
            finally
            {
                rescanLink.Dispose();
                cancel.Finish();
            }
        }));
    }

    /// <summary>W7-7 PR 7 (codex AR-18 review round 2, finding 4): every
    /// background fetch in flight has ended — a close drains this before
    /// the session is disposed, so no fetch a rescan started is still
    /// inside a core call when it goes.</summary>
    internal Task WhenRefreshWorkDrained()
    {
        Task[] snapshot;
        lock (_refreshWorkGate)
        {
            snapshot = [.. _refreshWork];
        }

        return Task.WhenAll(snapshot);
    }

    private void TrackRefreshWork(Task work)
    {
        lock (_refreshWorkGate)
        {
            _ = _refreshWork.Add(work);
        }

        _ = work.ContinueWith(
            completed =>
            {
                lock (_refreshWorkGate)
                {
                    _ = _refreshWork.Remove(completed);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Cancel the live refresh's core walk (#1279).</summary>
    private void RetireFetch()
    {
        CoreRequestCancellation? retired = _fetchCancel;
        _fetchCancel = null;
        retired?.Cancel();
    }

    /// <summary>#1279 test seam: refreshes that ended because their core
    /// walk was cancelled.</summary>
    internal int FetchesCancelledForTests => Volatile.Read(ref _fetchesCancelledForTests);

    /// <summary>Terminal-failure injection seam for tests.</summary>
    internal Func<Exception?>? FetchFaultForTests { get; set; }

    /// <summary>W7-7 PR 8 (R-10): the published document is the terminal
    /// failure notice, not a projection of the note, so the reading surface
    /// is no editor stop while it shows it (the failure was announced when
    /// it happened).</summary>
    internal bool PublishedFailureNotice { get; private set; }

    /// <summary>Dispatcher-side (publish/chunk-build) fault injection
    /// seam for tests.</summary>
    internal Func<Exception?>? PublishFaultForTests { get; set; }

    /// <summary>Plan 47 CB-26 (the merge judge's M1 and M6): a fault in the
    /// document builder, for tests, asked with the first block of the chunk
    /// about to build (0 for a projection's first chunk); null builds. It
    /// stands where the builder runs, in sync mode too.</summary>
    internal Func<int, Exception?>? BuildFaultForTests { get; set; }

    /// <summary>The exception behind the most recent terminal failure —
    /// the log stores only the type (W1-RT-01), tests need the stack.</summary>
    internal Exception? LastTerminalFailureForTests { get; private set; }

    internal bool IsDisposedForTests => _disposed;

    internal bool ObservesEditorForTests => _observedDocument is not null;

    private FetchResult FetchGuarded(
        VaultSession session,
        string path,
        string text,
        CancelToken cancel,
        ReadingSvgDecodeCache? decodeCache,
        long decodeGeneration)
    {
        // The refresh's first stage boundary (Fetch's own) checks the token,
        // a rescan's cancellation included: the fault seam runs for every
        // fetch attempt first, as follow-up B's facts count it.
        if (FetchFaultForTests?.Invoke() is { } fault)
        {
            throw fault;
        }
        return Fetch(session, path, text, cancel, decodeCache, decodeGeneration);
    }

    /// <summary>
    /// The user-visible half of a terminal refresh failure: loading
    /// state clears, the failure is announced with a recovery route,
    /// and — only when there is nothing already on screen — a notice
    /// document is published so the surface is never silently blank.
    /// Existing content is preserved (stale beats empty) with its memo, so
    /// the next refresh retries the projection in full. A notice that
    /// replaces the content drops the memo (plan 47 CB-46 PR 46-25, #2114),
    /// so a refresh of the replaced projection's text builds it again.
    /// </summary>
    /// <returns>Whether this generation's failure is what the model now
    /// shows — false when a newer refresh superseded it, or the model is
    /// disposed.</returns>
    private bool PublishTerminalFailure(int generation)
    {
        if (_disposed || generation != _generation)
        {
            return false;
        }
        // Plan 47 CB-46 (Codex round 1): the failure answers the reader's
        // request for the 2,000-block notice. The heard state stays as it
        // was, so content kept here says nothing on another writer's bytes.
        _noticeRequested = false;
        // Plan 47 CB-26 (found during the merge judge's fixes, beside M1): the
        // failed projection's stream ends with it, so a reader's key that
        // finishes a live stream (CompleteProjectionNow) never resumes it
        // after the failure notice.
        if (_stream is { } failedStream)
        {
            EndStream(failedStream);
        }
        ReadingSurface.CensusDiag($"reading refresh {generation} failed terminally");
        _failedGeneration = generation;
        LiveRefreshGeneration = -1;
        IsLoading = false;
        // W7-7 PR 7 (round 2, finding 5): a rescan's re-projection fails
        // silently — the rescan counts it in its one sentence.
        if (generation != _silentGeneration)
        {
            _announce(new A11yEvent.HostComposed(
                "Reading view could not load this note. Switch to the editor to "
                + "keep working, then toggle reading mode to retry.",
                A11yPriority.High));
        }
        // Preserve only what is PROVABLY on screen: a complete,
        // delivered projection outside a rebind. A non-null Document
        // proves nothing by itself — the surface merge drains it, a
        // heard-by-nobody stream leaves a torso, and a rebinding
        // surface may have had this model's blocks cleared by another
        // tab entirely.
        bool preserve = Document is not null && _projectionComplete && !_rebindRecovery;
        _rebindRecovery = false;
        if (preserve)
        {
            // Plan 47 CB-26 (Codex rounds 2 and 4): a fold made while this
            // refresh was in flight rebuilds the content kept on screen, once
            // the caller has settled this failure (FailRefresh).
            return true;
        }
        // The notice replaces the content, so a queued fold has nothing to
        // rebuild; the store keeps the reader's choice for the next build.
        _foldRebuildPending = false;
        // Plan 47 CB-46 PR 46-25 (#2114): the memo named the projection the
        // notice replaces. A later refresh of that projection's text (an
        // undo, a sync that restores the file) builds it again, where a memo
        // hit kept the notice on screen.
        _memo = null;
        var document = new FlowDocument();
        var paragraph = new Paragraph(new Run(
            "Reading view could not load this note. Switch to the editor to "
            + "keep working, then toggle reading mode to retry."))
        {
            FontStyle = System.Windows.FontStyles.Italic,
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(
            paragraph, "ReadingRefreshFailedNotice");
        document.Blocks.Add(paragraph);
        PublishedFailureNotice = true;
        // WB-20: the failure notice replaces the projection the running
        // diagram stage belongs to.
        RetireDiagramStage();
        _pendingDiagrams = null;
        Document = document;
        return true;
    }

    /// <summary>Plan 47 CB-26 (Codex round 4): a terminal refresh failure
    /// shown (or the content kept), its waiters settled with it, and only
    /// then a fold queued behind the refresh rebuilds the kept content; run
    /// first, the rebuild's own publication settled the failed refresh's
    /// waiters as a success.</summary>
    private void FailRefresh(int generation, Exception exception)
    {
        bool shown = PublishTerminalFailure(generation);
        // Plan 47 CB-46 PR 46-25 (7269240331.5): a fold rebuild's failure puts
        // back every choice it would have shown, wherever its build threw, so
        // the store agrees with the content and the retry the failure
        // sentence asks for builds the note as it was shown.
        if (shown && generation == _foldsGeneration)
        {
            foreach ((string key, bool? choice) in _foldsToPutBack)
            {
                _tab.PutCalloutFoldBack(key, choice);
            }
            _foldsToPutBack.Clear();
        }
        SettlePublicationWaiters(generation, failure: shown ? exception : null);
        RunPendingFoldRebuild();
    }

    /// <summary>Tokens-only fault seam: exercises the degraded code
    /// fetch (empty artifact, digest "degraded") without failing the
    /// projection itself.</summary>
    internal Func<Exception?>? CodeTokenFaultForTests { get; set; }

    /// <summary>Math-only fault seam (W3-2), same contract.</summary>
    internal Func<Exception?>? MathFaultForTests { get; set; }

    /// <summary>Diagram-fetch fault seam (W3-3), mirroring
    /// <see cref="MathFaultForTests"/>.</summary>
    internal Func<Exception?>? DiagramFaultForTests { get; set; }

    /// <summary>Embed-resolution fault seam (W3-5), mirroring the
    /// other artifact seams. Fired once per resolved key.</summary>
    internal Func<Exception?>? EmbedFaultForTests { get; set; }

    /// <summary>Test seam (#1634): fires with the embed key on the refresh's
    /// worker as an SVG embed is decoded with its resolution, before the
    /// document is built.</summary>
    internal static Action<string>? EmbedSvgDecodeProbeForTests;

    /// <summary>Per-note embed-resolution budgets (W3-5): each
    /// preview call is already core-bounded (64 KiB text / 128 nodes
    /// / 8 MiB image, cumulative per key), but a note can hold
    /// thousands of embed paragraphs — the count cap bounds FFI round
    /// trips and the image pool bounds bytes held by the fetch
    /// result. Over-budget keys degrade to header-only cards that
    /// still activate; nothing is silently absent.</summary>
    internal const int MaximumResolvedEmbedsPerNote = 128;

    /// <summary>See <see cref="MaximumResolvedEmbedsPerNote"/> —
    /// cumulative image-byte pool across the note's resolved
    /// embeds.</summary>
    internal const int FetchedEmbedImageByteBudget = 16 * 1024 * 1024;

    /// <summary>Background-safe: FFI only, no WPF objects.</summary>
    /// <remarks>W7-7 PR 7 (codex AR-18 review round 2, finding 4), merged
    /// with follow-up B (#1279): the refresh's core token — which a
    /// superseding refresh, a detach, a disposal and a rescan's own
    /// cancellation all trip — is checked at each stage boundary between the
    /// core calls, which take no token (AR-60), and between citations, and it
    /// reaches the embed walks and an embedded base's open and execute; the
    /// close drains the fetch (<see cref="WhenRefreshWorkDrained"/>) before
    /// the session goes.</remarks>
    private FetchResult Fetch(
        VaultSession session,
        string path,
        string text,
        CancelToken cancel,
        ReadingSvgDecodeCache? decodeCache,
        long decodeGeneration)
    {
        // Records ownership is inherent here — they are fetched for the
        // captured path inside the gated refresh, and publication
        // re-verifies the tab still shows that exact path (ordinal).
        FetchStage(cancel, "links");
        OutgoingLink[] records = session.OutgoingLinks(path);
        FetchStage(cancel, "citations");
        RenderedCitation[] citations = RenderCitations(session, path, cancel);
        FetchStage(cancel, "tasks");
        TaskItem[] tasks = session.TasksForFile(path).ToArray();
        FetchStage(cancel, "code");
        // Code blocks degrade per-fetch, mac-style: a failure here
        // renders plain un-highlighted fences with correct preambles
        // rather than failing the whole projection.
        CodeBlock[] codeBlocks;
        bool codeFetchDegraded = false;
        try
        {
            if (CodeTokenFaultForTests?.Invoke() is { } fault)
            {
                throw fault;
            }
            codeBlocks = session.GetSyntaxTokens(path);
        }
        catch (VaultException)
        {
            codeBlocks = Array.Empty<CodeBlock>();
            codeFetchDegraded = true;
        }
        FetchStage(cancel, "math");
        // Math degrades identically (W3-2): a MathCAT failure renders
        // source-in-range fallbacks with nav still working, never a
        // failed projection.
        MathBlock[] mathBlocks;
        bool mathFetchDegraded = false;
        try
        {
            if (MathFaultForTests?.Invoke() is { } mathFault)
            {
                throw mathFault;
            }
            mathBlocks = session.GetMathBlocks(path);
        }
        catch (VaultException)
        {
            mathBlocks = Array.Empty<MathBlock>();
            mathFetchDegraded = true;
        }
        // WB-20 (#1317): diagrams are not fetched here. Stage 1 publishes
        // without them, each fence pending; the diagram stage renders and
        // decodes them off the dispatcher and completes them in place.
        FetchStage(cancel, "blocks");
        ReadingBlock[] blocks = SlateUniffiMethods.ReadingBlocksSource(text);
        FetchStage(cancel, "inlines");
        ReadingBlockInlines[] inlines = SlateUniffiMethods.ReadingInlineSegmentsSource(
            text, citations, records);
        FetchStage(cancel, "embeds");
        ReadingEmbedArtifact[] embeds = FetchEmbedResolutions(
            session, path, records, inlines, cancel, decodeCache, decodeGeneration);
        ThrowIfCancelled(cancel);
        // The artifact digest hashes the COMPLETE artifact sets, so
        // it belongs here on the fetch task, not on the dispatcher at
        // publication (round 5: a dense note made the memo key itself
        // a large dispatcher allocation).
        string artifactDigest =
            CodeArtifactDigest(codeBlocks, codeFetchDegraded)
            + "|" + MathArtifactDigest(mathBlocks, mathFetchDegraded)
            + "|" + EmbedArtifactDigest(embeds);
        // Plan 47 CB-46 46-73 (#1955): each callout's body digest, made here
        // with the artifact digest, so the tab's match hashes nothing on the
        // dispatcher.
        string[] calloutBodies = CalloutBodyDigests(blocks);
        return new FetchResult(
            text,
            citations,
            records,
            tasks,
            codeBlocks,
            codeFetchDegraded,
            mathBlocks,
            mathFetchDegraded,
            embeds,
            blocks,
            inlines,
            artifactDigest,
            calloutBodies);
    }

    /// <summary>
    /// W3-5: block-embed cards resolve their content HERE, on the
    /// fetch task — the projection pipeline IS the async layer, so
    /// the card never needs mac's loading state machine. Resolution
    /// is BOUNDED (core preview budgets per key + the per-note count
    /// and image pools) and degrades PER KEY: an FFI failure or an
    /// over-budget key yields a header-only card that still
    /// activates, never a failed projection. Alt text threads from
    /// the embed's own link record (the mac batch precedent — its
    /// per-key fallback loses the alt; this path never does), last
    /// same-key record winning as on mac.
    /// </summary>
    private ReadingEmbedArtifact[] FetchEmbedResolutions(
        VaultSession session,
        string path,
        OutgoingLink[] records,
        ReadingBlockInlines[] inlines,
        CancelToken cancel,
        ReadingSvgDecodeCache? refreshDecodeCache,
        long refreshDecodeGeneration)
    {
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // #1634: the keys the publish will render, the first
        // MaximumRenderedBlocks blocks'. Only those decode their SVG here, so
        // an embed past the ceiling neither decodes nor spends the pixel pool
        // a shown image needs (Codex round 3).
        var rendered = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < inlines.Length; index++)
        {
            if (inlines[index].BlockEmbedKey is { Length: > 0 } key)
            {
                if (seen.Add(key))
                {
                    keys.Add(key);
                }
                if (index < MaximumRenderedBlocks)
                {
                    rendered.Add(key);
                }
            }
        }
        if (keys.Count == 0)
        {
            return Array.Empty<ReadingEmbedArtifact>();
        }
        var altByKey = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (OutgoingLink record in records)
        {
            ThrowIfCancelled(cancel);
            if (record.IsEmbed)
            {
                altByKey[SlateUniffiMethods.ReadingEmbedKey(
                    record.TargetRaw, record.TargetAnchor)] = record.DisplayText;
            }
        }
        var artifacts = new List<ReadingEmbedArtifact>(keys.Count);
        int attempts = 0;
        long imagePool = FetchedEmbedImageByteBudget;
        long svgPixels = ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests
            ?? ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudget;
        // #1635 (CD19): the projection's SVG decodes, and the guard's checks
        // before them (#1610), share one deadline, so a note of slow images
        // costs a refresh at most its 20 seconds and the one check that
        // crosses it; past it the rest say so without entering the guard or
        // the decoder. An image refused for its cost or timed out at its
        // whole budget is remembered by its bytes, so a later refresh says
        // so at once.
        EditorInteractionCoordinator.SvgDecodeDeadline svgDeadline =
            EditorInteractionCoordinator.SvgDecodeDeadline.ForProjection();
        foreach (string key in keys)
        {
            ThrowIfCancelled(cancel);
            altByKey.TryGetValue(key, out string? alt);
            // Attempts are counted BEFORE the FFI call (round 1
            // [high]: counting successes let persistent failures make
            // one call per distinct key, unbounded).
            if (attempts >= MaximumResolvedEmbedsPerNote)
            {
                artifacts.Add(new ReadingEmbedArtifact(key, alt, null));
                continue;
            }
            attempts++;
            EmbedPreviewResolution? resolution;
            bool imageRefused = false;
            try
            {
                if (EmbedFaultForTests?.Invoke() is { } fault)
                {
                    throw fault;
                }
                // The reading-card resolver (round 4 [high]): nested
                // image payloads never cross the FFI (collapsed child
                // cards render header-only), and the root payload is
                // included only when it fits the note-wide pool —
                // core enforces both BEFORE marshalling; the true
                // size comes back for honest pool accounting.
                EmbedReadingCard card = session.ResolveEmbedReadingCard(
                    path, key, alt, (ulong)Math.Max(0, imagePool), cancel);
                imageRefused = card.ImageElided;
                if (card.Resolution is EmbedResolution.Image && !card.ImageElided)
                {
                    imagePool -= (long)card.ImageLen;
                }
                resolution = new EmbedPreviewResolution(
                    card.Resolution, card.Truncated);
            }
            catch (VaultException.Cancelled)
            {
                // #1279: the refresh was retired — the whole fetch ends
                // here; no degraded card is built for a view nobody shows.
                throw;
            }
            catch (VaultException)
            {
                resolution = null;
            }
            // W4-6 (#738, contract C10): a resolved `.base` target gets
            // ONE ephemeral execute for its summary projection — the
            // rendering branch is on the RESOLVED path (core's link
            // resolver already classified the target; this is a
            // presentation choice, not re-classification). Core says what
            // a base is (#1288), as it does for the preview's title.
            BaseEmbedProjection? baseProjection = null;
            if (resolution?.Resolution is EmbedResolution.FullNote fullNote
                && SlateUniffiMethods.EmbedTargetKind(fullNote.TargetPath) == EmbedTargetKind.Base)
            {
                baseProjection = ProjectBaseEmbed(
                    session, fullNote.TargetPath, path, cancel, BaseProjectionHookForTests);
            }
            // #1634: an SVG image decodes here, on the refresh's worker,
            // where its budget-long wait (#1581) blocks nothing the reader
            // is using; the builder places the result on the dispatcher.
            // The projection's decoded-pixel pool bounds these decodes as it
            // bounds the builder's: each reserves its raster's pixels before
            // allocating it, and once the pool is spent a later SVG never
            // enters the decoder (Codex on #1634).
            ReadingEmbedImageDecode? imageDecode = null;
            if (!imageRefused
                && rendered.Contains(key)
                && resolution?.Resolution is EmbedResolution.Image image
                && EditorInteractionCoordinator.IsSvgImage(image.Bytes, image.Mime))
            {
                // #1955 (46-71): an SVG this vault's reading views decoded
                // before from the same bytes is placed again without a decode,
                // so it costs no decoding time and shows past a spent deadline.
                // It takes the pixels it took the first time, so the
                // projection's identity is unchanged; one the pool can no
                // longer hold goes the way it went before. The hash is charged
                // to the deadline, as the decoder's is (#1610), so no path
                // hashes for free.
                // The cache and its generation are the ones the refresh read
                // as it started.
                ReadingSvgDecodeCache? decodeCache = svgPixels > 0 ? refreshDecodeCache : null;
                string? decodeKey = null;
                long decodeGeneration = refreshDecodeGeneration;
                if (decodeCache is not null)
                {
                    long hashing = System.Diagnostics.Stopwatch.GetTimestamp();
                    decodeKey = ReadingSvgDecodeCache.KeyOf(image.Bytes);
                    svgDeadline.Charge(System.Diagnostics.Stopwatch.GetElapsedTime(hashing));
                }
                if (decodeKey is not null
                    && decodeCache!.TryGet(
                        decodeKey, svgPixels, out System.Windows.Media.ImageSource? kept, out long keptPixels))
                {
                    svgPixels -= keptPixels;
                    imageDecode = new ReadingEmbedImageDecode(kept, null, ReservedPixels: keptPixels);
                }
                else if (svgPixels <= 0)
                {
                    // The pool is spent, so the SVG never enters the decoder;
                    // but one the decoder remembers as timed out, or one past
                    // the projection's deadline, still says its own sentence
                    // (#1635, Codex round 2).
                    string? refusal = EditorInteractionCoordinator.SvgDecodeRefusalBeforeDecoding(
                        image.Bytes, svgDeadline);
                    imageDecode = refusal is null
                        ? new ReadingEmbedImageDecode(null, null, BudgetRefused: true)
                        : new ReadingEmbedImageDecode(null, refusal);
                }
                else
                {
                    EmbedSvgDecodeProbeForTests?.Invoke(key);
                    // The reservation runs on the decode thread while this
                    // worker waits, never after it stops waiting.
                    long reserved = 0;
                    System.Windows.Media.ImageSource? decoded = EditorInteractionCoordinator.DecodeImage(
                        image.Bytes,
                        image.Mime,
                        cost =>
                        {
                            long pixels = cost / 4;
                            if (pixels > svgPixels)
                            {
                                svgPixels = 0;
                                return false;
                            }
                            svgPixels -= pixels;
                            reserved += pixels;
                            return true;
                        },
                        svgDeadline,
                        out bool budgetSpent,
                        out string? decodeFailure);
                    imageDecode = new ReadingEmbedImageDecode(decoded, decodeFailure, budgetSpent, reserved);
                    if (decodeKey is not null && decoded is not null)
                    {
                        decodeCache!.Add(decodeKey, decoded, reserved, decodeGeneration);
                    }
                }
                ThrowIfCancelled(cancel);
            }
            artifacts.Add(new ReadingEmbedArtifact(
                key, alt, resolution, imageRefused, baseProjection, imageDecode));
        }
        return artifacts.ToArray();
    }

    /// <summary>One ephemeral execute for a `.base` embed card
    /// (contract C10): open, execute view 0 unfiltered with the
    /// EMBEDDING note as this_path (the mac BaseEmbedDocument passes
    /// the reservation's thisPath; codex round 5 — a `this`-relative
    /// base embedded in two notes must summarize per note), ALWAYS
    /// close (INV-2 — the finally owns it). Failures project as an
    /// error sentence, never a silent empty card. The query runs under
    /// the REFRESH's cancellation (#1279, codex round 2a): a superseded,
    /// detached or disposed refresh stops it, and <c>Cancelled</c> ends
    /// the whole fetch — it is never an error card.</summary>
    private static BaseEmbedProjection ProjectBaseEmbed(
        VaultSession session,
        string targetPath,
        string embeddingNotePath,
        CancelToken cancel,
        Action? beforeQuery)
    {
        ulong? handle = null;
        try
        {
            ThrowIfCancelled(cancel);
            // W7-7 PR 7 (round 2, finding 4): the open takes the token too —
            // the refresh's, which a rescan's cancellation trips (the merge
            // with follow-up B, #1279).
            handle = session.OpenBaseCancellable(targetPath, cancel).Handle;
            ThrowIfCancelled(cancel);
            beforeQuery?.Invoke();
            BasesResultSet result = session.BaseExecute(
                handle.Value,
                view: 0,
                thisPath: embeddingNotePath,
                quickFilter: null,
                cancel);
            return new BaseEmbedProjection(
                targetPath,
                result.AudioSummary,
                result.ShownCount,
                result.TotalCount,
                result.Warnings,
                result.ViewError,
                ExecuteError: null);
        }
        catch (VaultException.Cancelled)
        {
            throw;
        }
        catch (VaultException failure)
        {
            return new BaseEmbedProjection(
                targetPath,
                string.Empty,
                0,
                0,
                [],
                ViewError: null,
                ExecuteError: FailureDetail.Of(failure));
        }
        finally
        {
            if (handle is { } opened)
            {
                session.CloseBase(opened);
            }
        }
    }

    /// <summary>The boundary before each stage of a refresh's fetch
    /// (#1279, codex round 4): a retired refresh — superseded, detached or
    /// disposed — stops here with <c>Cancelled</c> and starts no further
    /// query or parse, whether or not the note has embeds. A query already
    /// running finishes (the queries take no token: AR-60).</summary>
    private void FetchStage(CancelToken cancel, string stage)
    {
        ReadingSurface.CensusDiag($"reading stage {stage} (worker {Environment.CurrentManagedThreadId})");
        ThrowIfCancelled(cancel);
        FetchStageHookForTests?.Invoke(stage);
    }

    /// <summary>#1279 test seam: runs on the fetch worker as each stage of
    /// the fetch begins — a fact counts the stages a retired fetch ran.</summary>
    internal Action<string>? FetchStageHookForTests { get; set; }

    private static void ThrowIfCancelled(CancelToken cancel)
    {
        if (cancel.IsCancelled())
        {
            throw new VaultException.Cancelled();
        }
    }

    /// <summary>#1279 test seam: runs on the fetch worker once a finished
    /// fetch has queued its publication on the dispatcher — a fact
    /// supersedes the refresh between the two.</summary>
    internal Action? PublicationQueuedHookForTests { get; set; }

    /// <summary>#1279 test seam: runs on the fetch worker after a `.base`
    /// card's base is opened and before its query runs — a fact parks the
    /// query there.</summary>
    internal Action? BaseProjectionHookForTests { get; set; }

    /// <summary>
    /// W7-7 PR 7 (#1252, round 29): <see cref="NotifyVaultFileChanged"/> for
    /// a rescan, awaitable. A change that touches this model's published
    /// dependencies re-projects NOW (no debounce) and completes when the
    /// projection — or its terminal failure state — publishes; a hidden
    /// model records the pending re-render its surface runs on rebind and
    /// completes; an unrelated change completes at once.
    /// </summary>
    internal Task NotifyVaultFileChangedAsync(FileChangeKind kind, string path)
    {
        if (_disposed || !IsRelevantChange(kind, path))
        {
            return Task.CompletedTask;
        }

        return ReprojectForDependencyChangeAsync();
    }

    /// <summary>Whether this model's published projection depends on OTHER
    /// files at all: resolved embeds, unresolved embeds a creation could
    /// resolve, or base cards over the vault's membership.</summary>
    internal bool HasOtherFileDependencies =>
        _publishedEmbedDependencies.Count > 0
        || _publishedHasUnresolvedEmbeds
        || _publishedHasUnresolvedLinks
        || _publishedHasBaseEmbeds;

    /// <summary>WB-10 (#1293, design §4.3): whether a change-feed window
    /// reaches this model's published projection — a record names a resolved
    /// embed's path (<paramref name="touches"/>), or the window has a record
    /// (<paramref name="anyRecord"/>) and an unresolved embed may now resolve
    /// (a file created, renamed or made readable; an unreadable embed names
    /// no path) or a base card's membership may have moved.</summary>
    /// <remarks>Plan 47 CB-46 PR 46-25 (#2023): a target
    /// created or renamed outside Slate reaches the host only through a
    /// rescan, which heals the link's row, so an unresolved link counts here
    /// and in <see cref="HasOtherFileDependencies"/> as an unresolved card
    /// does.</remarks>
    internal bool DependsOnRescanTouch(Func<string, bool> touches, bool anyRecord) =>
        _publishedEmbedDependencies.Any(touches)
        || ((_publishedHasUnresolvedEmbeds || _publishedHasUnresolvedLinks || _publishedHasBaseEmbeds) && anyRecord);

    /// <summary>
    /// W7-7 PR 7 (#1252, R-9; AR-18's fallback): the rescan's reading
    /// dependent. The re-sync carries no per-path delta, so a model whose
    /// projection depends on other files re-projects on every rescan — the
    /// artifact digest makes an unchanged one a memo hit — and a hidden one
    /// records the pending re-render its surface runs on rebind; a model
    /// with no such dependency owes nothing (its own note's change reaches
    /// it through its tab's reload).
    /// </summary>
    /// <remarks>W7-7 PR 7 (codex AR-18 review round 2, findings 4 and 5):
    /// the re-projection is the rescan's — silent (a failure settles the
    /// returned Task WITH that failure, for the rescan to count, and is not
    /// spoken here) and cancelled by the run's
    /// <paramref name="cancellation"/> at the fetch's worker boundary.</remarks>
    /// <remarks>WB-10 (#1293, the owner's decision Q8):
    /// <paramref name="recheckFailure"/> — an explicit Refresh's recovery
    /// set, or the reading surface's retry — also re-projects a model whose
    /// last refresh failed, whatever it depends on.</remarks>
    internal Task NotifyRescanAsync(CancellationToken cancellation = default, bool recheckFailure = false)
    {
        if (_disposed || !(HasOtherFileDependencies || (recheckFailure && LastRefreshFailed)))
        {
            return Task.CompletedTask;
        }

        return ReprojectForDependencyChangeAsync(silent: true, cancellation);
    }

    /// <summary>
    /// W7-7 PR 7 (codex PR 7 round 4, finding 3): <see cref="Activate"/> for
    /// the reading model a rescan's in-place reload created — the projection
    /// is the rescan's: silent, under its <paramref name="cancellation"/>,
    /// and the returned Task completes at its terminal publication (faulted
    /// by its failure) for the rescan to await and count.
    /// </summary>
    internal Task ActivateForRescanAsync(CancellationToken cancellation, bool attachObserver)
    {
        if (_disposed || !_tab.IsMarkdown)
        {
            return Task.CompletedTask;
        }

        if (attachObserver)
        {
            AttachObserver();
        }

        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int requested = _generation + 1;
        _publicationWaiters.Add((requested, published));
        Refresh(silent: true, cancellation);
        if (_generation < requested)
        {
            _ = _publicationWaiters.Remove((requested, published));
            published.TrySetResult();
        }

        return published.Task;
    }

    private Task ReprojectForDependencyChangeAsync(
        bool silent = false,
        CancellationToken cancellation = default)
    {
        if (BlocksAppended is null)
        {
            HasPendingDependencyRefresh = true;
            return Task.CompletedTask;
        }

        _dependencyDebounce?.Stop();
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int requested = _generation + 1;
        _publicationWaiters.Add((requested, published));
        Refresh(silent, cancellation);
        if (_generation < requested)
        {
            // Refused (disposed, or no longer Markdown): nothing to await.
            _ = _publicationWaiters.Remove((requested, published));
            published.TrySetResult();
        }

        return published.Task;
    }

    // Round 29: the awaited re-projections, settled by the publication of
    // their generation or any later one.
    private readonly List<(int Generation, TaskCompletionSource Published)> _publicationWaiters = [];

    private void SettlePublicationWaiters(int generation, Exception? failure)
    {
        foreach ((int Generation, TaskCompletionSource Published) waiter in
            _publicationWaiters.Where(waiter => waiter.Generation <= generation).ToList())
        {
            _ = _publicationWaiters.Remove(waiter);
            if (failure is null)
            {
                waiter.Published.TrySetResult();
            }
            else
            {
                waiter.Published.TrySetException(failure);
            }
        }
    }

    private bool IsRelevantChange(FileChangeKind kind, string path) =>
        _publishedEmbedDependencies.Contains(path)
        || ((_publishedHasUnresolvedEmbeds || _publishedHasUnresolvedLinks)
            && kind is FileChangeKind.Created or FileChangeKind.Renamed)
        // A published BASE card depends on the query's whole membership,
        // which no dependency list can enumerate — any Markdown change may
        // add/remove rows. Markdown is core's classification (round 27).
        || (_publishedHasBaseEmbeds && CoreDocumentClassification.IsMarkdown(path));

    /// <summary>
    /// W3-5 round 1 [high]: a TARGET-note save after publication must
    /// re-project the cards built from it. The vault event stream
    /// (session write paths; external edits surface at the next scan)
    /// reaches every open reading model through the workspace, and
    /// this filter keeps it cheap: refresh only when the changed path
    /// is one the published cards were resolved from, or when a
    /// create/rename might resolve a card that is currently
    /// unresolved or degraded. Debounced (saves arrive in bursts);
    /// the artifact digest makes a no-op refresh a memo hit. Hidden
    /// models do nothing — a rebind always re-projects (W3-2 rule).
    /// </summary>
    public void NotifyVaultFileChanged(FileChangeKind kind, string path)
    {
        // No same-path exclusion (round 2 [medium]): a self-embed or
        // resolved cycle legitimately depends on THIS note's saved
        // file — the resolver reads the disk, not the buffer — and
        // the dependency set already filters ordinary notes out.
        if (_disposed)
        {
            return;
        }
        bool relevant = _publishedEmbedDependencies.Contains(path)
            || ((_publishedHasUnresolvedEmbeds || _publishedHasUnresolvedLinks)
                && kind is FileChangeKind.Created or FileChangeKind.Renamed)
            // A published BASE card depends on the query's whole
            // membership, which no dependency list can enumerate — any
            // markdown change may add/remove rows (red team round 1:
            // a cell write left the card's counts stale). The digest
            // memo makes a no-op re-project cheap, and the debounce
            // coalesces bursts.
            || (_publishedHasBaseEmbeds
                // W7-7 PR 7 (round 27): Markdown is core's classification.
                && CoreDocumentClassification.IsMarkdown(path));
        if (!relevant)
        {
            return;
        }
        if (BlocksAppended is null)
        {
            // Hidden model (field, 2026-07-30): starting work here is
            // still wrong (the W3-2 rule), but the surface's
            // same-projection rebind FAST PATH reuses the published
            // document verbatim — it must know a dependency moved
            // underneath it, or a target saved in another tab stays
            // stale until a mode cycle.
            HasPendingDependencyRefresh = true;
            return;
        }
        if (_synchronousForTests)
        {
            Refresh();
            return;
        }
        _dependencyDebounce ??= new DispatcherTimer
        {
            Interval = EditDebounce,
        };
        _dependencyDebounce.Stop();
        _dependencyDebounce.Tick -= DependencyDebounceElapsed;
        _dependencyDebounce.Tick += DependencyDebounceElapsed;
        _dependencyDebounce.Start();
    }

    private void DependencyDebounceElapsed(object? sender, EventArgs e)
    {
        _dependencyDebounce?.Stop();
        if (!_disposed)
        {
            Refresh();
        }
    }

    private bool _publishedHasBaseEmbeds;

    private void CollectEmbedDependencies(ReadingEmbedArtifact[] embeds)
    {
        _publishedEmbedDependencies.Clear();
        _publishedHasUnresolvedEmbeds = false;
        _publishedHasBaseEmbeds = false;
        foreach (ReadingEmbedArtifact embed in embeds)
        {
            if (embed.BaseProjection is not null)
            {
                _publishedHasBaseEmbeds = true;
            }
            if (embed.Resolution is null)
            {
                _publishedHasUnresolvedEmbeds = true;
                continue;
            }
            AddDependencyPaths(embed.Resolution.Resolution);
        }
    }

    private void AddDependencyPaths(EmbedResolution resolution)
    {
        switch (resolution)
        {
            case EmbedResolution.FullNote fullNote:
                _publishedEmbedDependencies.Add(fullNote.TargetPath);
                foreach (NestedEmbed nested in fullNote.Nested)
                {
                    AddDependencyPaths(nested.Resolution);
                }
                break;
            case EmbedResolution.Section section:
                _publishedEmbedDependencies.Add(section.TargetPath);
                foreach (NestedEmbed nested in section.Nested)
                {
                    AddDependencyPaths(nested.Resolution);
                }
                break;
            case EmbedResolution.Block block:
                _publishedEmbedDependencies.Add(block.TargetPath);
                break;
            case EmbedResolution.Image image:
                _publishedEmbedDependencies.Add(image.TargetPath);
                break;
            case EmbedResolution.Unresolved unresolved:
                _publishedHasUnresolvedEmbeds = true;
                // Missing-ANCHOR reasons name an existing target file
                // (round 2 [high]): saving that file to add the
                // heading/block must refresh, and only the dependency
                // set sees Modified events.
                switch (unresolved.Reason)
                {
                    case EmbedUnresolvedReason.HeadingNotFound heading:
                        _publishedEmbedDependencies.Add(heading.TargetPath);
                        break;
                    case EmbedUnresolvedReason.BlockNotFound block:
                        _publishedEmbedDependencies.Add(block.TargetPath);
                        break;
                }
                break;
        }
    }


    /// <summary>
    /// The active-style render, following the editor popover's
    /// precedent: no configured style, or a per-reference render
    /// failure, degrades that citation to its authored raw text — which
    /// core renders verbatim for an unmatched raw (the documented
    /// mid-transition behavior), so degradation is per-citation, never
    /// note-wide.
    /// </summary>
    private static RenderedCitation[] RenderCitations(
        VaultSession session,
        string path,
        CancelToken cancel)
    {
        string? styleId = null;
        try
        {
            string? defaultStyle = session.CitationsPrefs().DefaultStyle;
            if (!string.IsNullOrWhiteSpace(defaultStyle))
            {
                styleId = Path.GetFileNameWithoutExtension(defaultStyle);
            }
        }
        catch (VaultException)
        {
        }
        if (styleId is null)
        {
            return Array.Empty<RenderedCitation>();
        }

        IReadOnlyList<CitationReference> references;
        try
        {
            references = session.ListCitationsInFile(path);
        }
        catch (VaultException)
        {
            return Array.Empty<RenderedCitation>();
        }

        var rendered = new List<RenderedCitation>(references.Count);
        foreach (CitationReference reference in references)
        {
            ThrowIfCancelled(cancel);
            try
            {
                rendered.Add(session.RenderCitation(reference, styleId));
            }
            catch (VaultException)
            {
                // Per-citation degradation to authored raw.
            }
        }
        return rendered.ToArray();
    }

    private void Publish(
        int generation,
        string path,
        long revision,
        ulong sessionGeneration,
        FetchResult fetched,
        CancellationToken cancellation)
    {
        // Superseded or dead: a newer refresh owns the pipeline (and
        // re-marked itself live); nothing to repair here. Checked before ANY
        // state moves (#1279, codex round 3): a retired publication that
        // cleared IsLoading first would take the loading state from the
        // newer refresh still in flight — and one that settled the live
        // generation would hand a held landing (PR 8, R-10) to a projection
        // about to be replaced.
        if (_disposed || generation != _generation)
        {
            ReadingSurface.CensusDiag($"reading publish {generation} dropped (current {_generation}, disposed {_disposed})");
            // W7-7 PR 7 (round 3, finding 3): its waiters settle with the
            // refresh that superseded it, or now when none is live.
            SettleSupersededWaiters(generation);
            return;
        }
        if (PublishFaultForTests?.Invoke() is { } fault)
        {
            throw fault;
        }
        IsLoading = false;
        // THIS generation's refresh stays live until its projection is
        // complete — the memo hit below, the last streamed chunk
        // (FinishPublish), or a terminal failure (a later chunk can still
        // fault): a landing held for it must not be seated on chunk one.
        if (!string.Equals(_tab.Path, path, StringComparison.Ordinal)
            || (_tab.EditorSession?.Revision ?? -1) != revision
            || _session.InteractionGeneration() != sessionGeneration)
        {
            // The captured tuple drifted while the fetch ran — and the
            // session generation is VAULT-WIDE, so an unrelated save
            // lands here with nothing else scheduled to re-project
            // this tab. Silently returning stranded the surface on
            // its placeholder (or on stale content) until a mode
            // cycle; retry immediately with the latest tuple instead.
            // Converges when vault activity settles; a same-text
            // retry is one parse ending in a memo hit. W7-7 PR 7 (round
            // 2, finding 5): the retry keeps a rescan's silence and
            // cancellation, and its publication settles this
            // generation's waiters.
            ReadingSurface.CensusDiag($"reading publish {generation} drifted");
            Refresh(generation == _silentGeneration, cancellation);
            return;
        }
        var key = new MemoKey(
            fetched.Text,
            fetched.Citations,
            fetched.Records,
            fetched.ArtifactDigest,
            _landedDigest);
        if (Document is not null && _memo is { } memo && memo.Matches(key))
        {
            // Already showing exactly this projection: terminal — the
            // refresh settles (R-10) and so do its waiters (PR 7).
            ReadingSurface.CensusDiag($"reading publish {generation} memo hit");
            LiveRefreshGeneration = -1;
            // Plan 47 CB-46 (#1999, Codex round 2): the projection on screen is
            // this buffer's.
            _publishedRevision = revision;
            // Plan 47 CB-46 (#1999): nothing is built, so nothing is said,
            // as before. The memo hit answers the reader's request for the
            // notice, so a switch back to reading mode over an unchanged note
            // leaves another writer's later bytes quiet.
            _noticeRequested = false;
            SettlePublicationWaiters(generation, failure: null);
            RunPendingFoldRebuild();
            return;
        }

        var model = new List<(ReadingBlock, ReadingBlockInlines)>(fetched.Blocks.Length);
        for (int i = 0; i < fetched.Blocks.Length && i < fetched.Inlines.Length; i++)
        {
            model.Add((fetched.Blocks[i], fetched.Inlines[i]));
        }

        _publishedRecords = fetched.Records;
        _publishedHasUnresolvedLinks = fetched.Records.Any(link => link.IsUnresolved);
        _publishedTasks = fetched.Tasks;
        CollectEmbedDependencies(fetched.Embeds);
        // Plan 47 CB-26 (R10): a callout's fold rebuilds from these published
        // blocks, not by fetching them again.
        _published = new PublishedProjection(
            model, key, fetched.CodeBlocks, fetched.MathBlocks, fetched.Embeds, fetched.Records,
            fetched.CalloutBodies, revision);
        BuildProjection(generation, _published);
    }

    /// <summary>Builds and publishes one projection of the published blocks:
    /// the first chunk now, the rest streamed (the fetch's publish, and plan
    /// 47 CB-26's fold rebuild).</summary>
    private void BuildProjection(int generation, PublishedProjection published)
    {
        List<(ReadingBlock, ReadingBlockInlines)> model = published.Model;
        MemoKey key = published.Key;
        _foldsInBuild = [.. _foldsToPutBack.Keys];

        // §W3-1 item 9: the ceiling is ABSOLUTE — an all-list note must
        // not bypass it (adversarial input would otherwise render in
        // one synchronous pass). Chunk boundaries may fall anywhere:
        // the shared build context carries open-list state across
        // chunks, so a list is never split by where a cut landed.
        int renderLimit = Math.Min(model.Count, MaximumRenderedBlocks);
        bool degraded = model.Count > renderLimit;

        // Plan 47 CB-46 46-73 (#1955): the tab matches this projection's
        // callouts, up to the render limit, with those of the last build that
        // completed, once and before the first chunk, so every chunk reads
        // the same identities. Each callout's body digest, made on the fetch
        // task, goes with its shape.
        CalloutMatch callouts = _tab.MatchCallouts(
            ReadingDocumentBuilder.CalloutShapes(model, renderLimit), published.CalloutBodies);
        var context = new ReadingListBuildContext
        {
            CodePreambleVerbosity = _codePreambleVerbosity?.Invoke() ?? CodePreambleVerbosity.PreambleOnly,
            CalloutFoldChoice = _tab.CalloutFoldChoice,
            Callouts = callouts,
        };
        int firstEnd = Math.Min(BuildChunkBlocks, renderLimit);
        // Excluded from the memo on purpose: CodeBlock carries arrays
        // (reference equality would defeat every memo hit), and its
        // content derives from the SAVED file - saved-state changes
        // arrive through the session-generation drift retry.
        CodeBlock[] codeBlocks = published.CodeBlocks;
        MathBlock[] mathBlocks = published.MathBlocks;
        // WB-20: a fence the last stage landed builds complete; any other
        // is left pending for this projection's own diagram stage.
        DiagramBlock[] diagramBlocks = Array.Empty<DiagramBlock>();
        context.LandedDiagrams = _landedDiagrams;
        context.DiagramsPending = true;
        ReadingEmbedArtifact[] embeds = published.Embeds;
        // One decoded-pixel budget for every image (Codex on #1634): what the
        // worker's SVG decodes took is spent before the build places a raster.
        context.RemainingEmbedDecodedPixels -= embeds.Sum(embed => embed.ImageDecode?.ReservedPixels ?? 0);
        OutgoingLink[] records = published.Records;
        if (BuildFaultForTests?.Invoke(0) is { } buildFault)
        {
            throw buildFault;
        }
        ReadingDocumentModel built = ReadingDocumentBuilder.Build(
            model.GetRange(0, firstEnd), context, codeBlocks, mathBlocks, diagramBlocks,
            embeds, records);

        _projectionComplete = false;
        _stream = null;
        PublishedFailureNotice = false;
        // Only the DOCUMENT is published. The built model's landmarks
        // point into a container the surface's merge empties — the
        // surface re-collects over the live container, and a second
        // landmark source here would be a dangling-pointer trap.
        // WB-20: this publication replaces the projection the running
        // diagram stage belongs to.
        RetireDiagramStage();
        _pendingDiagrams = null;
        Document = built.Document;

        if (firstEnd >= renderLimit)
        {
            FinishPublish(key, degraded, renderLimit, streamed: false, generation, context, published.Revision);
            return;
        }

        // The memo is set only when the stream COMPLETES — a memo hit
        // on a half-built document would freeze the truncation forever.
        _memo = null;
        var stream = new ProjectionStream(
            generation, model, renderLimit, key, degraded, context, codeBlocks, mathBlocks,
            diagramBlocks, embeds, records, published.Revision)
        {
            Index = firstEnd,
        };
        _stream = stream;
        if (_synchronousForTests)
        {
            while (StreamStep(stream))
            {
            }
            return;
        }
        QueueStreamStep(stream);
    }

    /// <summary>Plan 47 CB-26 (Codex round 2): a projection streaming its
    /// later chunks, kept so a reader's key can finish it at once
    /// (<see cref="CompleteProjectionNow"/>).</summary>
    private sealed class ProjectionStream(
        int generation,
        List<(ReadingBlock, ReadingBlockInlines)> model,
        int renderLimit,
        MemoKey key,
        bool degraded,
        ReadingListBuildContext context,
        CodeBlock[] codeBlocks,
        MathBlock[] mathBlocks,
        DiagramBlock[] diagramBlocks,
        ReadingEmbedArtifact[] embeds,
        OutgoingLink[] records,
        long revision)
    {
        public int Generation { get; } = generation;
        public List<(ReadingBlock, ReadingBlockInlines)> Model { get; } = model;
        public int RenderLimit { get; } = renderLimit;
        public MemoKey Key { get; } = key;
        public bool Degraded { get; } = degraded;
        public ReadingListBuildContext Context { get; } = context;
        public CodeBlock[] CodeBlocks { get; } = codeBlocks;
        public MathBlock[] MathBlocks { get; } = mathBlocks;
        public DiagramBlock[] DiagramBlocks { get; } = diagramBlocks;
        public ReadingEmbedArtifact[] Embeds { get; } = embeds;
        public OutgoingLink[] Records { get; } = records;
        public long Revision { get; } = revision;
        public int Index { get; set; }
        public bool Done { get; set; }
    }

    private ProjectionStream? _stream;

    /// <summary>Plan 47 CB-26 (Codex round 2): builds the rest of the
    /// streaming projection now, for a reader's key while a caret waits for
    /// its chunk; true when a stream was running.</summary>
    internal bool CompleteProjectionNow()
    {
        if (_stream is not { Done: false } stream)
        {
            return false;
        }
        _ = RunPublishStep(stream.Generation, () =>
        {
            while (StreamStep(stream))
            {
            }
        });
        return true;
    }

    /// <summary>Plan 47 CB-46 PR 46-90 (#2248, Codex round 2): a stream of
    /// the current generation is running, so <see cref="CompleteProjectionNow"/>
    /// can deliver what waits for a later chunk. False while a refresh's
    /// fetch has not published: a stream the refresh replaced is of an older
    /// generation and ends at its next step.</summary>
    internal bool StreamsCurrentGeneration => _stream is { Done: false } stream && stream.Generation == _generation;

    private void QueueStreamStep(ProjectionStream stream) =>
        _ = _dispatcher!.InvokeAsync(
            () => RunPublishStep(
                stream.Generation,
                () =>
                {
                    if (StreamStep(stream))
                    {
                        QueueStreamStep(stream);
                    }
                }),
            DispatcherPriority.Background);

    /// <summary>
    /// Terminal boundary for DISPATCHER-side projection work. The
    /// fetch task's boundary cannot see these: InvokeAsync delegates
    /// fault their discarded DispatcherOperation, not the task that
    /// queued them — a WPF build/merge exception would strand the
    /// surface on the loading placeholder with no notice, no
    /// announcement, and no diagnostic.
    /// </summary>
    /// <remarks>W7-7 PR 7 (codex PR 7 round 3, finding 3): a step that
    /// succeeds settles nothing — a streamed publication's first chunk is
    /// not its publication. Success settles only at a TERMINAL point (the
    /// last chunk's <see cref="FinishPublish"/>, a memo hit, a superseded
    /// generation nothing else will settle); a failure settles at the step
    /// that failed.</remarks>
    /// <returns>Whether the step ran without a terminal failure (plan 47
    /// CB-26, the delta red team's F2: a fold puts the reader's choice back
    /// when its rebuild failed).</returns>
    private bool RunPublishStep(int generation, Action step)
    {
        try
        {
            step();
            return true;
        }
        catch (Exception exception)
        {
            RecordTerminalFailure(exception);
            FailRefresh(generation, exception);
            return false;
        }
    }

    /// <summary>
    /// One recorder for every terminal boundary: the unconditional log
    /// carries the exception TYPE only (W1-RT-01); under
    /// SLATE_UIA_DIAGNOSTICS the STACK (never the message — messages
    /// can carry payload text, frames cannot) is written too, so a
    /// field recurrence pinpoints its origin.
    /// </summary>
    private void RecordTerminalFailure(Exception exception)
    {
        LastTerminalFailureForTests = exception;
        HostLog.Write(
            HostDiagnosticEvent.ReadingRefreshTerminalFailure, exception);
        HostLog.WriteUiAutomationDiagnostic(
            HostDiagnosticEvent.ReadingRefreshTerminalFailure,
            $"{exception.GetType().Name}: {exception.StackTrace}");
    }

    /// <summary>
    /// One streamed chunk per dispatcher pass; a newer refresh bumps
    /// the generation and the orphaned stream stops silently. True when
    /// the stream has more chunks. The index moves before the chunk is
    /// appended, so a reader's key heard during the append
    /// (<see cref="CompleteProjectionNow"/>) carries on from the next one.
    /// </summary>
    private bool StreamStep(ProjectionStream stream)
    {
        if (stream.Done)
        {
            return false;
        }
        if (_disposed || stream.Generation != _generation)
        {
            EndStream(stream);
            SettleSupersededWaiters(stream.Generation);
            return false;
        }
        // The fault seam stands for a dispatcher step, as before: the
        // synchronous loop for tests never consulted it.
        if (!_synchronousForTests && PublishFaultForTests?.Invoke() is { } fault)
        {
            EndStream(stream);
            throw fault;
        }
        int index = stream.Index;
        int end = Math.Min(index + BuildChunkBlocks, stream.RenderLimit);
        stream.Index = end;
        AppendFragment(
            stream.Model, index, end, stream.Context, stream.CodeBlocks, stream.MathBlocks,
            stream.DiagramBlocks, stream.Embeds, stream.Records);
        if (stream.Done)
        {
            return false;
        }
        if (end < stream.RenderLimit)
        {
            return true;
        }
        EndStream(stream);
        FinishPublish(stream.Key, stream.Degraded, stream.RenderLimit, streamed: true, stream.Generation, stream.Context, stream.Revision);
        return false;
    }

    private void EndStream(ProjectionStream stream)
    {
        stream.Done = true;
        if (ReferenceEquals(_stream, stream))
        {
            _stream = null;
        }
    }

    private void AppendFragment(
        List<(ReadingBlock, ReadingBlockInlines)> model,
        int index,
        int end,
        ReadingListBuildContext context,
        CodeBlock[] codeBlocks,
        MathBlock[] mathBlocks,
        DiagramBlock[] diagramBlocks,
        ReadingEmbedArtifact[] embeds,
        OutgoingLink[] records)
    {
        if (BuildFaultForTests?.Invoke(index) is { } fault)
        {
            throw fault;
        }
        BlocksAppended?.Invoke(
            ReadingDocumentBuilder.Build(
                model.GetRange(index, end - index), context, codeBlocks, mathBlocks,
                diagramBlocks, embeds, records)
                .Document);
    }

    private void FinishPublish(
        MemoKey key,
        bool degraded,
        int renderedBlocks,
        bool streamed,
        int generation,
        ReadingListBuildContext context,
        long revision)
    {
        // The projection is complete: the refresh has landed (R-10).
        ReadingSurface.CensusDiag($"reading projection complete ({renderedBlocks} blocks)");
        LiveRefreshGeneration = -1;
        // Plan 47 CB-46 PR 46-25 (7269240331.7): this
        // projection was built from a store that held every toggle recorded
        // before it started, so none of those goes back if a step after this
        // line throws (a ProjectionCompleted handler, the diagram stage, a
        // degraded note's BlocksAppended), nor if a fold rebuild queued behind
        // it throws. A key first toggled while it built keeps its record; a
        // key it already counted is settled by it (see the limit in the PR).
        foreach (string toggled in _foldsInBuild)
        {
            _ = _foldsToPutBack.Remove(toggled);
        }
        // Plan 47 CB-46 46-73 (#1955): every callout of this projection is
        // built, so the tab matches the next one with these. A build replaced
        // halfway, or one that failed, never comes here and leaves the tab's
        // list as it was.
        if (context.Callouts is { } built)
        {
            _tab.CommitCallouts(built);
        }
        // A stream nobody heard delivered nothing past chunk 1: leave
        // the memo empty so the next binding's EnsureProjected (or any
        // refresh) rebuilds instead of memo-matching a torso, and say
        // nothing — the announcement narrates a surface that isn't
        // showing this projection.
        if (streamed && BlocksAppended is null)
        {
            _memo = null;
            _projectionComplete = false;
            SettlePublicationWaiters(generation, failure: null);
            return;
        }
        _memo = key;
        _projectionComplete = true;
        // Plan 47 CB-46 (#1999, Codex round 2): the projection on screen is
        // now this buffer's, which the rebind fast path compares with the
        // buffer it comes back to.
        _publishedRevision = revision;
        // Plan 47 CB-46 (Codex round 1): this projection answers the reader's
        // request for the notice, whether or not it ends in one.
        bool asked = _noticeRequested;
        _noticeRequested = false;
        _rebindRecovery = false;
        // WB-20 (#1317): the projection is complete for its reader (WD11:
        // a held landing seats on it); its pending diagrams are the
        // stage's, which is not a refresh.
        if (context.PendingDiagrams.Count > 0 && Document is { } shown)
        {
            _pendingDiagrams = new PendingDiagrams(
                shown,
                _tab.Path,
                context.PendingDiagrams.ToList(),
                context.MatchedLandedDiagrams.ToList(),
                context.RemainingDiagramRenderBytes,
                key);
            StartDiagramStage(_pendingDiagrams);
        }
        if (!degraded)
        {
            SettlePublicationWaiters(generation, failure: null);
            ProjectionCompleted?.Invoke();
            RunPendingFoldRebuild();
            return;
        }
        string rendered = renderedBlocks.ToString(
            "N0", System.Globalization.CultureInfo.InvariantCulture);
        string notice =
            $"Reading view shows the first {rendered} blocks of this note. "
            + "Switch to the editor for the full text.";
        var document = new FlowDocument();
        var paragraph = new Paragraph(new Run(notice))
        {
            FontStyle = System.Windows.FontStyles.Italic,
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(
            paragraph, "ReadingDegradedNotice");
        document.Blocks.Add(paragraph);
        BlocksAppended?.Invoke(document);
        // W7-7 PR 7 (round 2, finding 5): a rescan's re-projection shows
        // the notice without speaking it, and so does a fold's rebuild (plan
        // 47 CB-26, m2). Plan 47 CB-46 (#1999): so does every projection
        // after this model has given the notice, except the one that
        // answers the reader's switch into reading mode; a notice shown here
        // counts as given.
        bool heard = _degradedNoticeHeard;
        _degradedNoticeHeard = true;
        if ((asked || !heard)
            && generation != _silentGeneration
            && generation != _quietDegradedGeneration)
        {
            _announce(new A11yEvent.HostComposed(notice, A11yPriority.High));
        }

        SettlePublicationWaiters(generation, failure: null);
        ProjectionCompleted?.Invoke();
        RunPendingFoldRebuild();
    }

    /// <summary>A superseded or dead generation publishes nothing (round 3,
    /// finding 3): its waiters belong to the refresh that superseded it,
    /// which settles every generation up to its own — unless none is live
    /// (a surface detach, a preference change, a disposal), when they
    /// settle now, never left waiting.</summary>
    private void SettleSupersededWaiters(int generation)
    {
        if (_disposed || _liveRefreshGeneration == -1)
        {
            SettlePublicationWaiters(generation, failure: null);
        }
    }


    /// <summary>W7-7 PR 8 (R-10): raised once, when this projection is torn
    /// down (its tab navigated in place or closed). A surface holding a
    /// landing for its apply refuses it: none is coming.</summary>
    internal event Action? TornDown;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        ReadingSurface.CensusDiag($"reading disposed at {_generation}");
        _disposed = true;
        RetireFetch();
        RetireDiagramStage();
        Deactivate();
        _editDebounce = null;
        _dependencyDebounce?.Stop();
        _dependencyDebounce = null;
        TornDown?.Invoke();
    }

    // --- WB-20 (#1317): the diagram stage. ---

    /// <summary>The diagrams the last completed stage landed for this path:
    /// a fence one matches builds complete in the next projection, with no
    /// decode on the dispatcher. Only rendered and non-transient failed
    /// outcomes are kept.</summary>
    private IReadOnlyList<LandedDiagram> _landedDiagrams = Array.Empty<LandedDiagram>();

    /// <summary>The digest of <see cref="_landedDiagrams"/>' artifacts, folded
    /// into the memo key; computed on the stage's worker when it lands, so
    /// publication hashes nothing on the dispatcher.</summary>
    private string _landedDigest = DiagramArtifactDigest(Array.Empty<DiagramBlock>(), degraded: false);

    /// <summary>Plan 47 CB-46 (#2152): the last stage that landed left a fence
    /// to retry (no artifact matched, or a transient refusal or time-out). The
    /// rebind fast path shows that projection again without asking anything, so
    /// a detach with a retry owed marks the projection stale, as a moved
    /// dependency does, and the rebind re-fetches it.</summary>
    private bool _diagramRetryOwed;

    /// <summary>The fences the shown projection left pending, and what the
    /// stage needs to complete them. The work belongs to that projection,
    /// not to the refresh that published it.</summary>
    private PendingDiagrams? _pendingDiagrams;

    /// <summary>The running stage's own token. Stage 1's cannot serve: the
    /// fetch task finishes (disposes) it before the dispatcher publishes.</summary>
    private CoreRequestCancellation? _diagramCancel;

    /// <summary>Raised on the dispatcher when a stage lands: the stage-1
    /// document its outcomes complete, and the outcomes by fence key. A
    /// surface showing that document completes it in place.</summary>
    internal event Action<FlowDocument, IReadOnlyList<(string Key, DiagramOutcome Outcome)>>?
        DiagramsCompleted;

    /// <summary>Test seam: the stage waits on it (10 s) before fetching its
    /// artifacts.</summary>
    internal ManualResetEventSlim? DiagramStageGateForTests { get; set; }

    /// <summary>Set when the stage's gate wait timed out.</summary>
    internal bool DiagramStageGateTimedOutForTests { get; private set; }

    /// <summary>Stages started.</summary>
    internal int DiagramStageRunsForTests { get; private set; }

    /// <summary>Landings refused because their stage no longer owns the
    /// shown projection (AR-60).</summary>
    internal int DiagramStageLandingsDroppedForTests { get; private set; }

    /// <summary>Test seam: rewrites the artifacts the stage fetched, the
    /// way a fact makes core answer "busy".</summary>
    internal Func<DiagramBlock[], DiagramBlock[]>? DiagramBlocksOverrideForTests { get; set; }

    /// <summary>Set by the stage's worker right after it posts a landing.</summary>
    internal ManualResetEventSlim? DiagramStagePostedForTests { get; set; }

    /// <summary>True while the shown projection has a fence its stage has
    /// not landed yet.</summary>
    internal bool DiagramsPendingForTests => _pendingDiagrams is not null;

    private sealed record PendingDiagrams(
        FlowDocument Document,
        string Path,
        IReadOnlyList<PendingFence> Fences,
        IReadOnlyList<LandedDiagram> Kept,
        int RemainingDiagramRenderBytes,
        MemoKey PublishedMemo);

    /// <summary>Starts (or restarts) the stage for <paramref name="pending"/>
    /// on its own worker, tracked so a close waits for it. Runs on the
    /// dispatcher.</summary>
    private void StartDiagramStage(PendingDiagrams pending)
    {
        RetireDiagramStage();
        var stage = new CoreRequestCancellation();
        _diagramCancel = stage;
        DiagramStageRunsForTests++;
        Dispatcher dispatcher = _dispatcher ?? Dispatcher.CurrentDispatcher;
        TrackRefreshWork(Task.Run(() => RunDiagramStage(pending, stage, dispatcher)));
    }

    /// <summary>The stage's worker: the artifacts, then each pending fence's
    /// outcome, decoded here and frozen, posted to the dispatcher. A
    /// cancelled stage stops silently at its next boundary.</summary>
    private void RunDiagramStage(
        PendingDiagrams pending, CoreRequestCancellation stage, Dispatcher dispatcher)
    {
        try
        {
            if (DiagramStageGateForTests is { } gate && !gate.Wait(TimeSpan.FromSeconds(10)))
            {
                DiagramStageGateTimedOutForTests = true;
            }
            // Census runs only (the shell journey's seam): hold the stage so
            // the journey sees the placeholder before the diagram lands.
            if (ReadingSurface.CensusDiagEnabled
                && int.TryParse(
                    Environment.GetEnvironmentVariable("SLATE_TEST_DIAGRAM_STAGE_DELAY_MS"),
                    out int delay)
                && delay > 0)
            {
                Thread.Sleep(Math.Min(delay, 30_000));
            }
            if (stage.Token.IsCancelled())
            {
                return;
            }
            // Diagrams degrade as they always have (W3-3): a renderer failure
            // leaves each fence its source, never a failed projection.
            DiagramBlock[] artifacts;
            try
            {
                if (DiagramFaultForTests?.Invoke() is { } diagramFault)
                {
                    throw diagramFault;
                }
                artifacts = _session.GetDiagramBlocks(pending.Path);
                if (DiagramBlocksOverrideForTests is { } rewrite)
                {
                    artifacts = rewrite(artifacts);
                }
            }
            catch (VaultException)
            {
                artifacts = Array.Empty<DiagramBlock>();
            }
            int remaining = pending.RemainingDiagramRenderBytes;
            var outcomes = new List<(string Key, DiagramOutcome Outcome)>(pending.Fences.Count);
            var landed = new List<LandedDiagram>(pending.Kept);
            foreach (PendingFence fence in pending.Fences)
            {
                if (stage.Token.IsCancelled())
                {
                    return;
                }
                DiagramBlock? matched = fence.Block.Kind is ReadingBlockKind.Diagram diagram
                    ? artifacts.FirstOrDefault(candidate =>
                        ReadingDocumentBuilder.ArtifactMatches(candidate, diagram, fence.Block))
                    : null;
                DiagramOutcome outcome =
                    ReadingDocumentBuilder.ResolveDiagramOutcome(matched, ref remaining);
                outcomes.Add((fence.Key, outcome));
                if (matched is not null
                    && outcome is DiagramOutcome.Rendered or DiagramOutcome.Failed { Transient: false })
                {
                    landed.Add(new LandedDiagram(matched, outcome));
                }
            }
            string landedDigest = DiagramArtifactDigest(
                landed.Select(diagram => diagram.Artifact).ToArray(), degraded: false);
            if (stage.Token.IsCancelled())
            {
                return;
            }
            _ = dispatcher.InvokeAsync(
                () => LandDiagramStage(pending, stage, outcomes, landed, landedDigest));
            DiagramStagePostedForTests?.Set();
        }
        catch (Exception exception) when (!stage.Token.IsCancelled())
        {
            // A fault outside the degrade path above (a core panic, a
            // decoder failure) never strands a placeholder: every fence
            // keeps its source, the memo stays empty so the next refresh
            // retries, and the fault is recorded.
            var outcomes = pending.Fences
                .Select(fence => (fence.Key, (DiagramOutcome)new DiagramOutcome.Unmatched()))
                .ToList();
            string landedDigest = DiagramArtifactDigest(
                pending.Kept.Select(diagram => diagram.Artifact).ToArray(), degraded: false);
            _ = dispatcher.InvokeAsync(() =>
            {
                RecordTerminalFailure(exception);
                LandDiagramStage(pending, stage, outcomes, pending.Kept, landedDigest);
            });
            DiagramStagePostedForTests?.Set();
        }
        finally
        {
            stage.Finish();
        }
    }

    /// <summary>Lands a stage's outcomes on the projection it belongs to, or
    /// refuses them when that stage was retired or the projection is no
    /// longer the one shown (AR-60). A landing never restores a memo dropped
    /// while it ran, and leaves the memo empty when any fence is to be
    /// retried (no artifact matched, or a transient refusal), and records the
    /// retry for the rebind fast path (<see cref="_diagramRetryOwed"/>).</summary>
    private void LandDiagramStage(
        PendingDiagrams pending,
        CoreRequestCancellation stage,
        IReadOnlyList<(string Key, DiagramOutcome Outcome)> outcomes,
        IReadOnlyList<LandedDiagram> landed,
        string landedDigest)
    {
        if (_disposed
            || !ReferenceEquals(_diagramCancel, stage)
            || !ReferenceEquals(Document, pending.Document))
        {
            DiagramStageLandingsDroppedForTests++;
            return;
        }
        ReadingSurface.CensusDiag($"reading diagram stage landed ({outcomes.Count} diagrams)");
        _landedDiagrams = landed;
        _landedDigest = landedDigest;
        bool retries = outcomes.Any(outcome =>
            outcome.Outcome is DiagramOutcome.Unmatched or DiagramOutcome.Failed { Transient: true });
        _diagramRetryOwed = retries;
        if (ReferenceEquals(_memo, pending.PublishedMemo))
        {
            _memo = retries ? null : pending.PublishedMemo.WithLanded(landedDigest);
        }
        _pendingDiagrams = null;
        _diagramCancel = null;
        DiagramsCompleted?.Invoke(pending.Document, outcomes);
    }

    /// <summary>Cancels the running stage, whose result is then dropped.
    /// Only when its projection stops being the one shown: replaced,
    /// detached or disposed — never by a newer refresh or a preference
    /// change that keeps it.</summary>
    private void RetireDiagramStage()
    {
        _diagramCancel?.Cancel();
        _diagramCancel = null;
    }

    /// <summary>The surface's rebind fast path: a detach retired the stage of
    /// the projection it still shows, so it starts again.</summary>
    internal void ResumePendingDiagrams()
    {
        if (_disposed
            || _diagramCancel is not null
            || _pendingDiagrams is not { } pending
            || !ReferenceEquals(pending.Document, Document))
        {
            return;
        }
        StartDiagramStage(pending);
    }

    private sealed record FetchResult(
        string Text,
        RenderedCitation[] Citations,
        OutgoingLink[] Records,
        TaskItem[] Tasks,
        CodeBlock[] CodeBlocks,
        bool CodeFetchDegraded,
        MathBlock[] MathBlocks,
        bool MathFetchDegraded,
        ReadingEmbedArtifact[] Embeds,
        ReadingBlock[] Blocks,
        ReadingBlockInlines[] Inlines,
        string ArtifactDigest,
        string[] CalloutBodies);

    /// <summary>
    /// The §10.1 memo triple. Citations and records are uniffi records
    /// with value equality, so sequence comparison is exact — not a
    /// fingerprint that could collide.
    /// </summary>
    private sealed class MemoKey
    {
        private readonly string _text;
        private readonly RenderedCitation[] _citations;
        private readonly OutgoingLink[] _records;
        private readonly string _codeDigest;
        private readonly string _landedDigest;

        public MemoKey(
            string text,
            RenderedCitation[] citations,
            OutgoingLink[] records,
            string codeDigest,
            string landedDigest)
        {
            _text = text;
            _citations = citations;
            _records = records;
            _codeDigest = codeDigest;
            _landedDigest = landedDigest;
        }

        /// <summary>WB-20: this key with the diagrams a stage landed —
        /// the document completed in place is what a stage-1 build over
        /// them makes, so the next unchanged refresh memo-hits it.</summary>
        public MemoKey WithLanded(string landedDigest) =>
            new(_text, _citations, _records, _codeDigest, landedDigest);

        public bool Matches(MemoKey other) =>
            string.Equals(_text, other._text, StringComparison.Ordinal)
            && _citations.SequenceEqual(other._citations)
            && _records.SequenceEqual(other._records)
            && string.Equals(_codeDigest, other._codeDigest, StringComparison.Ordinal)
            && string.Equals(_landedDigest, other._landedDigest, StringComparison.Ordinal);
    }

    /// <summary>Plan 47 CB-46 46-73 (#1955), the owner's call on 2026-12-28:
    /// a digest of each callout's body, one per callout block in the order
    /// the blocks come, which is the order the tab's match meets the first
    /// of them in (ReadingDocumentBuilder.CalloutShapes). A callout's body is
    /// every block after its title line that starts before the callout's
    /// end, as the builder builds it, an inner callout's title line
    /// included. Each such block's source, as the reading model gives it, is
    /// hashed once, its CRLF and lone CR line endings read as LF so a change
    /// of line endings leaves it the same, and each callout's digest
    /// combines its blocks' hashes in order. A
    /// callout with no body has the digest of nothing, like every other
    /// one with none. The match gives a fold to a callout left over with no
    /// close title only from one whose digest is the same. Made on the fetch
    /// task, as the artifact digest is.</summary>
    internal static string[] CalloutBodyDigests(ReadingBlock[] blocks)
    {
        var digests = new List<string>();
        var hashes = new byte[]?[blocks.Length];
        using var body = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        for (int at = 0; at < blocks.Length; at++)
        {
            if (blocks[at].Kind is not ReadingBlockKind.Callout callout)
            {
                continue;
            }
            for (int inside = at + 1; inside < blocks.Length && blocks[inside].ByteStart < callout.End; inside++)
            {
                byte[] hash = hashes[inside] ??= System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(blocks[inside].Source
                        .Replace("\r\n", "\n", StringComparison.Ordinal)
                        .Replace('\r', '\n')));
                body.AppendData(hash);
            }
            digests.Add(Convert.ToHexString(body.GetHashAndReset()));
        }
        return [.. digests];
    }

    /// <summary>
    /// A CONTENT-COMPLETE identity for the saved code artifact, folded
    /// into the memo: CodeBlock carries arrays (reference equality
    /// would defeat every hit), but the memo must see a save that
    /// changed source or token CONTENT with the live text unchanged —
    /// offsets/lengths/counts alone collide on same-length edits
    /// (41 -> 42 froze un-highlighted rendering across its save). A
    /// degraded fetch is its own identity so recovery always rebuilds.
    /// </summary>
    private static string CodeArtifactDigest(CodeBlock[] blocks, bool degraded)
    {
        if (degraded)
        {
            return "degraded";
        }
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (CodeBlock block in blocks)
        {
            DigestField(hash, block.ByteOffset.ToString());
            DigestField(hash, block.Language ?? string.Empty);
            DigestField(hash, block.Source);
            foreach (SyntaxToken token in block.Tokens)
            {
                DigestField(hash, $"{token.StartByte}:{token.EndByte}:{token.Kind}");
            }
            hash.AppendData(BlockSeparator);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>The math analog of <see cref="CodeArtifactDigest"/>:
    /// content-complete (source, MathML, speech, braille all shift the
    /// digest — a MathPrefs change re-renders speech with identical
    /// live text), degraded is its own identity. Incremental (round
    /// 5): the artifact set streams into the hash field by field,
    /// never materialized into one canonical buffer.</summary>
    private static string MathArtifactDigest(MathBlock[] blocks, bool degraded)
    {
        if (degraded)
        {
            return "math-degraded";
        }
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (MathBlock block in blocks)
        {
            DigestField(hash, block.ByteOffset.ToString());
            DigestField(hash, block.DisplayStyle.ToString());
            DigestField(hash, block.Source);
            DigestField(hash, block.Mathml);
            DigestField(hash, block.Speech);
            hash.AppendData(block.Braille);
            hash.AppendData(BlockSeparator);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>The diagram analog (W3-3): content-complete —
    /// source, description, status, and SVG bytes all shift the
    /// digest — with degraded as its own identity, streamed
    /// incrementally like the others.</summary>
    private static string DiagramArtifactDigest(DiagramBlock[] blocks, bool degraded)
    {
        if (degraded)
        {
            return "diagram-degraded";
        }
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (DiagramBlock block in blocks)
        {
            DigestField(hash, block.ByteOffset.ToString());
            DigestField(hash, block.Source);
            DigestField(hash, block.StructuredDescription);
            DigestField(hash, block.RenderStatus switch
            {
                DiagramRenderStatus.UnsupportedDialect u => "unsupported:" + u.Reason,
                DiagramRenderStatus.RenderFailed f => "failed:" + f.Message,
                _ => "ok",
            });
            hash.AppendData(block.Svg ?? Array.Empty<byte>());
            hash.AppendData(BlockSeparator);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>The embed analog (W3-5): content-complete over each
    /// key's resolution tree (kind, targets, text, truncation, nested
    /// raw targets, image bytes); a per-key degraded resolution is
    /// its own identity so recovery always rebuilds.</summary>
    private static string EmbedArtifactDigest(ReadingEmbedArtifact[] embeds)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (ReadingEmbedArtifact embed in embeds)
        {
            DigestField(hash, embed.Key);
            DigestField(hash, embed.Alt ?? string.Empty);
            DigestField(hash, embed.ImageBudgetRefused ? "image-refused" : "image-ok");
            if (embed.Resolution is null)
            {
                DigestField(hash, "embed-degraded");
            }
            else
            {
                DigestField(hash, embed.Resolution.Truncated ? "truncated" : "complete");
                DigestResolution(hash, embed.Resolution.Resolution);
            }
            // #1634: the SVG decode's outcome is identity too. A decode refused
            // at the cap, or one the projection's deadline stopped, may succeed
            // on the next refresh, and that refresh must rebuild to show the
            // image. One past its whole budget is remembered (#1635) and says
            // the same sentence at every refresh.
            DigestField(hash, embed.ImageDecode switch
            {
                null => "svg-none",
                { Source: not null } => "svg-decoded",
                { BudgetRefused: true } => "svg-budget-refused",
                { FailureReason: { } reason } => "svg-failed:" + reason,
                _ => "svg-failed",
            });
            // What it reserved is identity too: the same outcome before or
            // after its reservation leaves the rasters a different pool
            // (Codex round 3).
            DigestField(
                hash,
                (embed.ImageDecode?.ReservedPixels ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture));
            // The base card's projection is identity too (red team
            // round 1: omitting it meant a membership change with an
            // otherwise-identical note skipped the rebuild and the
            // card kept stale counts).
            if (embed.BaseProjection is { } baseProjection)
            {
                DigestField(hash, baseProjection.TargetPath);
                DigestField(hash, baseProjection.AudioSummary);
                DigestField(hash, baseProjection.ShownCount.ToString(
                    System.Globalization.CultureInfo.InvariantCulture));
                DigestField(hash, baseProjection.TotalCount.ToString(
                    System.Globalization.CultureInfo.InvariantCulture));
                foreach (string warning in baseProjection.Warnings)
                {
                    DigestField(hash, warning);
                }
                DigestField(hash, baseProjection.ViewError ?? string.Empty);
                DigestField(hash, baseProjection.ExecuteError ?? string.Empty);
            }
            hash.AppendData(BlockSeparator);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void DigestResolution(
        System.Security.Cryptography.IncrementalHash hash, EmbedResolution resolution)
    {
        switch (resolution)
        {
            case EmbedResolution.FullNote fullNote:
                DigestField(hash, "note:" + fullNote.TargetPath);
                DigestField(hash, fullNote.Text);
                foreach (NestedEmbed nested in fullNote.Nested)
                {
                    DigestField(hash, nested.RawTarget);
                    DigestResolution(hash, nested.Resolution);
                }
                break;
            case EmbedResolution.Section section:
                DigestField(hash, "section:" + section.TargetPath + "#" + section.Heading);
                DigestField(hash, section.Text);
                foreach (NestedEmbed nested in section.Nested)
                {
                    DigestField(hash, nested.RawTarget);
                    DigestResolution(hash, nested.Resolution);
                }
                break;
            case EmbedResolution.Block block:
                DigestField(hash, "block:" + block.TargetPath + "^" + block.BlockId);
                DigestField(hash, block.Text);
                break;
            case EmbedResolution.Image image:
                DigestField(hash, "image:" + image.TargetPath + ":" + image.Mime);
                hash.AppendData(image.Bytes);
                hash.AppendData(FieldSeparator);
                break;
            case EmbedResolution.Unresolved unresolved:
                // Content-complete (round 3 [high]): the reason's
                // PAYLOAD carries the jump destination and dependency
                // path — hashing the type alone let a nested target
                // re-resolve to a different path under an unchanged
                // parent and memo-hit into stale metadata.
                DigestField(hash, "unresolved:" + unresolved.Reason switch
                {
                    EmbedUnresolvedReason.TargetNotFound notFound =>
                        "target_not_found:" + notFound.Target,
                    EmbedUnresolvedReason.HeadingNotFound heading =>
                        "heading_not_found:" + heading.TargetPath + "#" + heading.Heading,
                    EmbedUnresolvedReason.BlockNotFound block =>
                        "block_not_found:" + block.TargetPath + "^" + block.BlockId,
                    EmbedUnresolvedReason.DepthLimitReached => "depth_limit",
                    EmbedUnresolvedReason.ReadError readError =>
                        "read_error:" + readError.Message,
                    var other => other.GetType().Name,
                });
                break;
        }
    }

    private static readonly byte[] FieldSeparator = { 0x01 };
    private static readonly byte[] BlockSeparator = { 0x02 };

    private static void DigestField(
        System.Security.Cryptography.IncrementalHash hash, string value)
    {
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(value));
        hash.AppendData(FieldSeparator);
    }
}
