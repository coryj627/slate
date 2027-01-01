// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.FileManagement;
using SlateWindows.Graph;
using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>Rule L's cause (contract A-1, Term 5): what an explicit path
/// owes when the graph becomes effective. Only Open and Reopen are
/// causes; every other path — a header click, a chord, a close, a pane
/// focus, the restore — reads Activation.</summary>
internal enum GraphActivationCause
{
    Activation,
    Open,
    Reopen,
}

/// <summary>
/// W6-2 PR A (#746): the workspace half of the graph — the ONE document
/// (contract A-1), rule L's follow method (Terms 1–7), the cause, the
/// retirement and the teardown drain, the vault-change probe's
/// notification (A-3) and the addressed actions (A-8, A-9). Under
/// <c>Graph/</c> so the directory censuses cover it, as the canvas keeps
/// its own workspace partial under <c>Canvas/</c>. The create funnel's
/// workspace completion — the ONE graph-family posting site outside the
/// walled directory (AD-8) — lives in the root partial
/// <c>WorkspaceViewModel.GraphCreate.cs</c> (IPA-7).
/// </summary>
internal sealed partial class WorkspaceViewModel
{
    private GraphDocumentViewModel? _graphDocument;

    /// <summary>The workspace's ONE graph relay (A-10 as amended, W6-2 PR B
    /// BD-12): assigned once in the constructor by <see cref="NewGraphRelay"/>.</summary>
    private readonly GraphAnnouncer _graphRelay;

    /// <summary>The workspace's one view state (B2-1).</summary>
    private readonly GraphViewState _graphViewState;

    /// <summary>The workspace's one preferences object (W6-2 PR C, C-9,
    /// C-10; rule W): assigned once in the constructor by
    /// <see cref="NewGraphPreferences"/>, after the view state and before
    /// the navigator and the leaf.</summary>
    private readonly GraphPreferencesViewModel _graphPreferences;

    internal GraphPreferencesViewModel GraphPreferences => _graphPreferences;

    /// <summary>The workspace's one navigator (W6-2 PR C, C-1): assigned
    /// once in the constructor by <see cref="NewGraphNavigator"/>, after
    /// the view state and before the first document.</summary>
    private readonly GraphNavigator _graphNavigator;

    internal GraphNavigator GraphNavigator => _graphNavigator;

    /// <summary>The open's admission (rule P, Term P3): null admits.
    /// Windows has no navigation gate today (C-D1); the facts inject a
    /// refusal through it.</summary>
    public Func<string?>? GraphOpenAdmissionReason { get; set; }

    /// <summary>The preset ARM (Term P2): a cause-shaped field, set by the
    /// funnel before the open's mutation, consumed by the follow method at
    /// the one transition it loads for, cleared by the outermost boundary
    /// when unconsumed. Not a cause: AD-12's two causes stand.</summary>
    private GraphPreset? _graphPresetArm;
    private bool _graphArmConsumed;

    internal GraphPreset? GraphPresetArmForTests => _graphPresetArm;

    internal GraphViewState GraphViewStateForTests => _graphViewState;

    /// <summary>The workspace's one relay, for the facts that queue a
    /// pending class on it and prove a High flush drops it (IPB-1).</summary>
    internal GraphAnnouncer GraphRelayForTests => _graphRelay;

    private readonly GraphInspectorViewModel _graphInspector;

    /// <summary>W6-2 PR E (Term I6; E-1): the ONE inspector view model —
    /// PUBLIC for the leaf body's <c>Model</c> binding; constructed in the
    /// workspace constructor after the preferences and the view state and
    /// before the navigator and the graph document.</summary>
    public GraphInspectorViewModel Inspector => _graphInspector;

    private const string GraphInspectorLeafId = "inspector";

    /// <summary>W6-2 PR E (Term I2): true iff the right pane is visible AND
    /// the active leaf is the inspector — the header toggle's checked state,
    /// raised by the shell's pane and leaf setters.</summary>
    public bool IsGraphInspectorShown =>
        IsRightPaneVisible && string.Equals(ActiveLeaf.Id, GraphInspectorLeafId, StringComparison.Ordinal);

    /// <summary>W6-2 PR E (Term I2; E-3; IGV-1): the header toggle's route.
    /// Not shown → the pane made visible if it is not (the shell's setter
    /// posts RightPaneShown), the active leaf set to the inspector (the
    /// shell's setter posts LeafPanelShown ONLY on a change), then the pane
    /// boundary requested as ShowConnections requests it; shown → the pane
    /// hidden (the shell's setter posts RightPaneHidden), the active leaf
    /// left as it is — the surface returns the keys to its projection
    /// (rule F's request; E-D5). The toggle adds no line and no suppression
    /// of its own; the four timelines are the setters'.</summary>
    public void ToggleGraphInspector()
    {
        if (IsGraphInspectorShown)
        {
            IsRightPaneVisible = false;
            return;
        }
        if (!IsRightPaneVisible)
        {
            IsRightPaneVisible = true;
        }
        if (!string.Equals(ActiveLeaf.Id, GraphInspectorLeafId, StringComparison.Ordinal))
        {
            ActiveLeaf = Leaves.First(option => string.Equals(option.Id, GraphInspectorLeafId, StringComparison.Ordinal));
        }
        // Rule C, Term 3(a) (B-19 iii): a pane reveal arms the Connections
        // leaf's pending mount and its route consumes it — this route too,
        // as ShowConnections does, so the reveal census's post-dominance holds.
        ConsumePendingMount();
        FocusBoundaryRequested?.Invoke(this, WorkspaceFocusBoundary.RightPane);
    }

    /// <summary>The shell's pane and leaf setters raise the toggle's checked
    /// state here and forward it to the seated document, through which the
    /// surface's header binds (a bare document reads false).</summary>
    private void NotifyGraphInspectorShownChanged()
    {
        OnPropertyChanged(nameof(IsGraphInspectorShown));
        _graphDocument?.NotifyInspectorShownChanged();
    }

    /// <summary>Plan 47 CB-46 (#2190): a structural change started or
    /// ended. The lifecycle calls this on the sidebar's flag change, and the
    /// seated document and the Connections leaf raise their admission, so a
    /// Table cell or a Connections row already shown takes the reason of
    /// the moment in place, with no rebind.</summary>
    internal void NotifyGraphCreateAdmissionChanged()
    {
        _graphDocument?.NotifyCreateAdmissionChanged();
        Connections.NotifyCreateAdmissionChanged();
    }

    private GraphActivationCause _graphCause = GraphActivationCause.Activation;
    private bool _graphWasEffective;
    private WorkspaceTabViewModel? _graphEffectiveTab;
    private readonly GraphNoteCreationWorker _graphNoteCreation = new();

    /// <summary>The one document, or null while no graph tab exists.</summary>
    internal GraphDocumentViewModel? GraphDocument => _graphDocument;

    /// <summary>The sidebar as the graph's note creator (contract A-8;
    /// the lifecycle installs it, the canvas's precedent).</summary>
    public ISurfaceNoteCreator? GraphNoteCreator { get; set; }

    /// <summary>The sidebar's select-path seam (AD-11); the lifecycle installs it.</summary>
    public Action<string>? GraphRevealInSidebar { get; set; }

    /// <summary>The Create-note admission (0bD-8): null admits. The
    /// lifecycle wires it to the sidebar's structural-change reason (plan 47
    /// CB-46, #2190), so during a change the row is off with that reason and
    /// the workspace's create refuses a press with it.</summary>
    public Func<string?>? GraphCreateAdmissionReason { get; set; }

    /// <summary>Rule A / AD-8 (IPA-6, IPB-1): the vault lifecycle's
    /// generation — carried by every load token and every create
    /// completion, compared at dispatch. A CONSTRUCTION input (the restore
    /// can start the first load inside the constructor); a bare workspace
    /// reads a constant.</summary>
    public Func<int> LifecycleGeneration { get; }

    /// <summary>Test seam: how many funnel calls started a graph load.</summary>
    internal int GraphLoadsForTests { get; private set; }

    /// <summary>Test seam (W6-2 PR D, D-4): the motion policy the next seated
    /// document reads — null seats the system's (the animation-effects
    /// preference, which a test host cannot assume).</summary>
    internal GraphMotionPolicy? GraphMotionPolicyForTests { get; set; }

    private RelayCommand? _openGraphCommand;

    /// <summary>`slate.graph.openTab` (contract A-12): the palette's and the
    /// registrar's route to <see cref="OpenGraph"/>.</summary>
    public System.Windows.Input.ICommand OpenGraphCommand =>
        _openGraphCommand ??= new RelayCommand(_ => OpenGraph(), _ => true);

    // --- The document (contract A-1) --------------------------------------

    /// <summary>The attach funnel's graph arm: seat the document on the
    /// tab — construct it on the first attach — and start NOTHING; rule
    /// L's follow method starts the load when the tab is effective.</summary>
    private void AttachGraphDocumentTo(WorkspaceTabViewModel tab)
    {
        if (_graphDocument is null)
        {
            _graphDocument = NewGraphDocument();
            // C-10: a FRESH open re-applies the latest saved filter BEFORE
            // the transition's load (the mac's applyPersistedGraphFilter
            // under its guards) — unless the preset ARM is set, when the
            // preset's write stands; an activation preserves the view.
            if (_graphPresetArm is null)
            {
                _graphViewState.ApplyQuery(GraphPreferencesViewModel.VisibilityQueryOf(_graphPreferences.CurrentConfig.Filters));
            }
            // W6-2 PR D (Term M1, DD-18): a persisted Diagram mode builds at
            // the seat, under the re-applied query, and speaks no mode line.
            _graphDocument.EnsureDiagram();
        }
        // W6-2 PR E (Term I7): the inspector's gate is NOT recomputed here —
        // a restored tab is seated inside Restore, before the groups stand
        // (ActiveGroup is null and rule L's predicate would throw); the
        // funnel's effectiveness edge follows every seat and moves it.
        tab.AttachGraphDocument(_graphDocument);
    }

    /// <summary>The workspace's ONE graph relay (A-10 as amended, W6-2 PR B
    /// BD-12): the one seed the announcer census counts, constructed in
    /// the constructor before either document over the rendered seam,
    /// shared by the graph document and the Connections leaf, shut down
    /// in the drain after both. The filter class's fire-time gate is the
    /// graph tab's EFFECTIVE predicate — the mac's `graphTabActive`
    /// re-checked at fire (0a-9).</summary>
    private GraphAnnouncer NewGraphRelay() => new GraphAnnouncer(_announceRendered);

    /// <summary>The workspace's ONE view state (W6-2 PR B2, B2-1; A-1 and
    /// spec R-B as amended by the owner on 2026-09-06): constructed in the
    /// constructor beside the relay, shared by the graph document and the
    /// Connections leaf, surviving the document's retirement, dropped with
    /// the workspace. The instance census counts the factory's one call.</summary>
    private GraphViewState NewGraphViewState() => new GraphViewState();

    /// <summary>The workspace's ONE preferences object (C-9, C-10): the
    /// config read at construction (the writer's newest outstanding
    /// aggregate, else the file) over the application writer; the instance
    /// census counts this factory's one call.</summary>
    private GraphPreferencesViewModel NewGraphPreferences() =>
        new GraphPreferencesViewModel(_vaultRoot, root: VaultRootAnchor.Of(_session));

    /// <summary>The workspace's ONE navigator (C-1): the view state, the
    /// seated document, the admission seam and the preset funnel; the
    /// instance census counts this factory's one call.</summary>
    private GraphNavigator NewGraphNavigator() =>
        new GraphNavigator(
            _graphViewState,
            _graphPreferences,
            () => _graphDocument,
            () => GraphOpenAdmissionReason?.Invoke(),
            OpenGraphForPreset);

    /// <summary>W6-2 PR E (Term I6): the inspector over the two sources,
    /// the navigator's needle writer and the seated document read lazily —
    /// both are constructed after it.</summary>
    private GraphInspectorViewModel NewGraphInspector() =>
        new GraphInspectorViewModel(_graphViewState, _graphPreferences, () => _graphNavigator, () => _graphDocument);

    /// <summary>The preset funnel (C-3 (iii)–(v); rule P): the arm set, the
    /// open run as <see cref="OpenGraph"/> runs it — WITHOUT the Open
    /// cause (CD-5; Term P2) — and the boundary's verdict returned: whether
    /// the follow method consumed the arm, and whether the graph is
    /// effective now.</summary>
    private GraphPresetOpenReport OpenGraphForPreset(GraphPreset preset)
    {
        _graphPresetArm = preset;
        _graphArmConsumed = false;
        RunWorkspaceMutation(() => OpenItem(
            new WorkspaceItemState(WorkspaceItemKind.Graph, "graph:singleton"),
            WorkspaceOpenTarget.NewTab));
        return new GraphPresetOpenReport(_graphArmConsumed, GraphTabIsEffective());
    }

    private RelayCommand? _graphOrphansCommand;
    private RelayCommand? _graphUnresolvedCommand;
    private RelayCommand? _graphMostLinkedCommand;

    /// <summary>`slate.graph.orphans` (C-3): the navigator's preset verb;
    /// always enabled — the admission is the verb's own (Term P3).</summary>
    public System.Windows.Input.ICommand GraphOrphansCommand =>
        _graphOrphansCommand ??= new RelayCommand(_ => _graphNavigator.RunPreset(GraphPreset.Orphans), _ => true);

    /// <summary>`slate.graph.unresolved` (C-3).</summary>
    public System.Windows.Input.ICommand GraphUnresolvedCommand =>
        _graphUnresolvedCommand ??= new RelayCommand(_ => _graphNavigator.RunPreset(GraphPreset.Unresolved), _ => true);

    /// <summary>`slate.graph.mostLinked` (C-3).</summary>
    public System.Windows.Input.ICommand GraphMostLinkedCommand =>
        _graphMostLinkedCommand ??= new RelayCommand(_ => _graphNavigator.RunPreset(GraphPreset.MostLinked), _ => true);

    private RelayCommand? _graphWhereAmICommand;

    /// <summary>`slate.graph.whereAmI` (C-8): the navigator's verb, enabled
    /// exactly while the effective graph's active projection answers; the
    /// navigator's WhereAmIAvailabilityChanged re-evaluates it (IGN-13) —
    /// the row and the menu item listed-and-disabled otherwise (AD-3).</summary>
    public System.Windows.Input.ICommand GraphWhereAmICommand =>
        _graphWhereAmICommand ??= NewGraphWhereAmICommand();

    private RelayCommand NewGraphWhereAmICommand()
    {
        var command = new RelayCommand(_ => _graphNavigator.WhereAmI(), _ => _graphNavigator.CanWhereAmI);
        _graphNavigator.WhereAmIAvailabilityChanged += command.RaiseCanExecuteChanged;
        return command;
    }

    private RelayCommand? _graphZoomInCommand;
    private RelayCommand? _graphZoomOutCommand;
    private RelayCommand? _graphActualSizeCommand;
    private RelayCommand? _graphFitGraphCommand;

    /// <summary>W6-2 PR D (Term V3, DD-7): `slate.graph.zoomIn` — the
    /// navigator's verb; enabled exactly while Diagram is effective (Term
    /// M3), re-evaluated on the navigator's DiagramAvailabilityChanged.</summary>
    public System.Windows.Input.ICommand GraphZoomInCommand =>
        _graphZoomInCommand ??= NewGraphViewportCommand(_ => _graphNavigator.ZoomIn());

    /// <summary>`slate.graph.zoomOut` (Term V3).</summary>
    public System.Windows.Input.ICommand GraphZoomOutCommand =>
        _graphZoomOutCommand ??= NewGraphViewportCommand(_ => _graphNavigator.ZoomOut());

    /// <summary>`slate.graph.actualSize` (Term V3).</summary>
    public System.Windows.Input.ICommand GraphActualSizeCommand =>
        _graphActualSizeCommand ??= NewGraphViewportCommand(_ => _graphNavigator.ActualSize());

    /// <summary>`slate.graph.fitGraph` (Term V3).</summary>
    public System.Windows.Input.ICommand GraphFitGraphCommand =>
        _graphFitGraphCommand ??= NewGraphViewportCommand(_ => _graphNavigator.FitGraph());

    private RelayCommand NewGraphViewportCommand(Action<object?> verb)
    {
        var command = new RelayCommand(verb, _ => _graphNavigator.CanZoom);
        _graphNavigator.DiagramAvailabilityChanged += command.RaiseCanExecuteChanged;
        return command;
    }

    private GraphDocumentViewModel NewGraphDocument()
    {
        GraphDocumentViewModel? created = null;
        var document = new GraphDocumentViewModel(
            _session,
            _graphRelay,
            _graphViewState,
            isEffectiveActive: () => GraphTabIsEffective(),
            verbosity: () => _graphPreferences.Verbosity,
            lifecycleGeneration: () => LifecycleGeneration(),
            // SEATED (Term 15): the document the funnel holds now — a
            // retired or superseded document's selection is refused.
            isSeated: () => created is not null && ReferenceEquals(_graphDocument, created),
            // C-1: the route — the surface reaches the navigator through
            // the document, as the canvas surface does.
            navigator: _graphNavigator,
            // C-9: the live level and its change.
            preferences: _graphPreferences,
            // W6-2 PR D (Term G4, DD-9): the system's motion policy unless a
            // fact injected one before the seat.
            motionPolicy: GraphMotionPolicyForTests);
        created = document;
        document.OpenRowFromSurface = (row, target) => OpenGraphRowFromSurface(row.Path!, target);
        document.ShowConnectionsFromSurface = row => ReRootGraphRowFromSurface(row);
        document.RevealRowFromSurface = path => RevealGraphRowFromSurface(path);
        document.CreateNoteFromSurface = path => CreateGraphNoteFromSurface(path);
        document.CreateAdmissionReason = () => GraphCreateAdmissionReason?.Invoke();
        // W6-2 PR E (Term I2): the header toggle's route and the state it binds.
        document.ToggleInspectorFromSurface = ToggleGraphInspector;
        document.InspectorShownFromSurface = () => IsGraphInspectorShown;
        return document;
    }

    /// <summary>The graph tab, wherever it lives (the singleton).</summary>
    private WorkspaceTabViewModel? GraphTab() =>
        Groups.SelectMany(group => group.Tabs).FirstOrDefault(tab => tab.IsGraph);

    /// <summary>The graph's ADDRESS (contracts A-8, A-9; deviation (viii),
    /// IPC-4, IPD-2): the singleton tab, the group that owns it now, and
    /// the document seated on it — captured together so a completion
    /// compares all three identities; the document pins the address to
    /// the graph that was open at invocation, not merely to objects that
    /// could be re-seated.</summary>
    private (WorkspaceGroupViewModel Group, WorkspaceTabViewModel Tab, GraphDocumentViewModel Document)? GraphAddress()
    {
        foreach (WorkspaceGroupViewModel group in Groups)
        {
            foreach (WorkspaceTabViewModel tab in group.Tabs)
            {
                if (tab.IsGraph && tab.Graph is { } document)
                {
                    return (group, tab, document);
                }
            }
        }
        return null;
    }

    /// <summary>Rule L, Term 2 — VISIBLE: the graph tab is its group's
    /// active tab, in any group (the mac's <c>anyGraphTabVisible</c>).</summary>
    internal bool GraphTabIsVisible() =>
        Groups.Any(group => group.ActiveTab is { IsGraph: true });

    /// <summary>Rule L, Term 2 — EFFECTIVE: visible and its group active
    /// (the mac's <c>graphTabActive</c>).</summary>
    internal bool GraphTabIsEffective() =>
        ActiveGroup.ActiveTab is { IsGraph: true };

    /// <summary>The explicit paths set the cause before their mutation
    /// (Term 5); the outermost-mutation hook clears what was not consumed.</summary>
    private void SetGraphCause(GraphActivationCause cause) => _graphCause = cause;

    internal GraphActivationCause GraphCauseForTests => _graphCause;

    /// <summary>
    /// Rule L, Terms 3–6: called from <see cref="SyncPanels"/> — the one
    /// funnel every path that changes the effective tab reaches — it
    /// classifies the graph's level, detects the transition INTO effective
    /// (by tab or by group), and applies the mac's guard with the cause's
    /// announcement policy. Nothing else in the shell starts a graph load.
    /// </summary>
    private void GraphFollowActiveTab()
    {
        WorkspaceTabViewModel? effective = ActiveGroup.ActiveTab is { IsGraph: true } tab ? tab : null;
        bool wasEffective = _graphWasEffective;
        WorkspaceTabViewModel? wasTab = _graphEffectiveTab;
        bool wasVisible = _graphWasVisible;
        bool isVisible = GraphTabIsVisible();
        _graphWasEffective = effective is not null;
        _graphEffectiveTab = effective;
        _graphWasVisible = isVisible;
        if (wasEffective != _graphWasEffective)
        {
            // Pane activation can change admission without a load: a ready
            // graph remains visible while another pane receives the keys.
            _graphNavigator.NotifyWhereAmIAvailabilityChanged();
            // W6-2 PR D (Term M3): the diagram's verbs follow the same edge.
            _graphDocument?.NotifyDiagramAvailabilityChanged();
            // W6-2 PR E (Term I7): the inspector's gate follows the same edge.
            _graphInspector.RefreshGraphEffectiveness();
        }
        if (effective is null || _graphDocument is null || _graphDocument.IsRetired)
        {
            return;
        }
        GraphActivationCause cause = _graphCause;
        bool became = !wasEffective || !ReferenceEquals(wasTab, effective);
        if (!became && cause == GraphActivationCause.Activation)
        {
            return;
        }
        _graphCause = GraphActivationCause.Activation;
        bool ready = _graphDocument.Publication.HoldsSnapshot;
        bool load;
        if (cause != GraphActivationCause.Activation)
        {
            // An explicit Open or Reopen: the mac's guard runs before the
            // group changes, so it loads whenever the level before the
            // mutation was not EFFECTIVE, and otherwise only without a
            // held snapshot (Term 4).
            load = !wasEffective || !ready;
            _graphDocument.AnnounceStatus(new GraphStatusNote.Opened());
        }
        else if (wasVisible)
        {
            // BY GROUP: the graph was already shown in its pane — no load
            // when READY (the mac's pane focus).
            load = !ready;
        }
        else
        {
            // BY TAB: always loads.
            load = true;
        }
        if (load)
        {
            GraphLoadsForTests++;
            // Rule P, Term P1 (a): the arm COLOURS the query-change load at
            // the one transition Term 4 loads for — policy Preset, the
            // preset on the token, the default sort — and is consumed; a
            // transition that does not load consumes nothing.
            GraphPreset? arm = _graphPresetArm;
            if (arm is not null)
            {
                _graphPresetArm = null;
                _graphArmConsumed = true;
            }
            _ = _graphDocument.Load(
                GraphLoadKind.Pair,
                arm is null ? GraphAnnouncePolicy.Summary : GraphAnnouncePolicy.Preset,
                preset: arm);
        }
    }

    private bool _graphWasVisible;

    /// <summary>The outermost-mutation boundary (Term 5): a cause the
    /// graph's transition did not consume is cleared here — and the preset
    /// ARM with it (Term P2), its consumption already reported to the
    /// funnel that set it.</summary>
    private void ClearGraphCauseAtMutationBoundary()
    {
        _graphCause = GraphActivationCause.Activation;
        _graphPresetArm = null;
    }

    /// <summary>The tab-set boundary (contract A-1): the last graph tab
    /// closed retires the document — seq advanced, shutdown, the announcer
    /// drained, the view state reset — and tracks its drain.</summary>
    private void ReleaseGraphDocumentIfUnreferenced()
    {
        if (_graphDocument is null || GraphTab() is not null)
        {
            return;
        }
        GraphDocumentViewModel retired = _graphDocument;
        _graphDocument = null;
        _graphWasEffective = false;
        _graphEffectiveTab = null;
        _graphWasVisible = false;
        retired.Retire();
        TrackRetiredBasesWork(retired.WhenAllWorkDrained());
        // W6-2 PR E (Term I7): the inspector's gate at the retirement.
        _graphInspector.RefreshGraphEffectiveness();
    }

    /// <summary>Teardown (contract A-1): the live document into the
    /// bounded pre-session drain, beside the canvas documents.</summary>
    private void ShutdownGraphDocument(List<Task> drains)
    {
        // Rule W, Term W5: the preferences flush FIRST — a pending pair
        // enqueued at once, its task in the drains (Term W4's bound).
        _graphPreferences.Shutdown();
        drains.Add(_graphPreferences.WhenWritesDrained());
        if (_graphDocument is { } document)
        {
            _graphDocument = null;
            document.Retire();
            drains.Add(document.WhenAllWorkDrained());
        }
        // W6-2 PR E (Terms I6, I7): the inspector's gate at the teardown's
        // retirement, then its subscriptions released with the workspace.
        _graphInspector.RefreshGraphEffectiveness();
        _graphInspector.Dispose();
        _graphNoteCreation.Shutdown();
        drains.Add(_graphNoteCreation.WhenAllWorkDrained());
        // W6-2 PR B (B-1): the leaf beside the graph document; then the
        // workspace's relay, after both (A-10 as amended).
        ShutdownConnectionsLeaf(drains);
        _graphRelay.Shutdown();
    }

    // --- The probe (contract A-3) -----------------------------------------

    /// <summary>The lifecycle's file-change and scan-finished arms land
    /// here: probe only while the graph tab is VISIBLE.</summary>
    /// <remarks><paramref name="cancellation"/> (W7-7 PR 7, codex PR 7
    /// round 4 finding 5): a rescan's token, carried into the loads the
    /// probes issue; a Slate-owned event's probes pass none.</remarks>
    internal void NotifyGraphOfVaultChange(CancellationToken cancellation = default)
    {
        if (_graphDocument is { IsRetired: false } document && GraphTabIsVisible())
        {
            document.Probe(cancellation);
        }
        // W6-2 PR B (rule C, Term 3(f)): the leaf's probe at EVERY level.
        ProbeConnections(cancellation);
    }

    // --- The addressed open (contract A-9) -------------------------------

    /// <summary>Open a row's note from the graph's own pane: the graph tab
    /// and its group are made active first (the mac's
    /// <c>focusOwningGroup</c>), the open runs, and on success the shell's
    /// <c>OpenedFile</c> posts through the workspace's announcer.</summary>
    internal bool OpenGraphRowFromSurface(string path, WorkspaceOpenTarget target)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!FocusGraphAddress())
        {
            return false;
        }
        bool opened = false;
        RunWorkspaceMutation(() => opened = OpenPathCore(path, target));
        if (opened && !LandedOnAFailedLoad)
        {
            _announce(new A11yEvent.OpenedFile(System.IO.Path.GetFileName(path)));
        }
        return opened;
    }

    /// <summary>W6-2 PR B2 (B2-3, IGI-4): the table's Show connections,
    /// ADDRESSED — the graph tab and its group made active first, as every
    /// table action is (A-8; the mac's <c>focusOwningGroup()</c> before
    /// <c>perform</c>), then the workspace's re-root funnel on the row's
    /// path. False when no graph tab exists (a stale address).</summary>
    internal bool ReRootGraphRowFromSurface(GraphTableRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Path is not { } path || !FocusGraphAddress())
        {
            return false;
        }
        return ReRootConnectionsOn(path);
    }

    /// <summary>Make the graph's group and tab active, synchronously —
    /// false when no graph tab exists (a stale address).</summary>
    private bool FocusGraphAddress()
    {
        WorkspaceTabViewModel? graph = GraphTab();
        if (graph is null)
        {
            return false;
        }
        WorkspaceGroupViewModel owner = Groups.First(group => group.Tabs.Contains(graph));
        if (!ReferenceEquals(ActiveGroup, owner) || !ReferenceEquals(owner.ActiveTab, graph))
        {
            ActiveGroup = owner;
            owner.ActiveTab = graph;
        }
        return true;
    }

    // --- The addressed reveal (contract A-9; IPA-4) ------------------------

    /// <summary>Reveal a row's note in the files sidebar: like every row
    /// action, addressed at invocation — the graph's group and tab are
    /// made active first (the round-4 ledger's IGA-41: EVERY action
    /// captures its tab and group and activates them), then the sidebar's
    /// select-path seam runs.</summary>
    internal bool RevealGraphRowFromSurface(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!FocusGraphAddress())
        {
            return false;
        }
        IsFilesSidebarVisible = true;
        GraphRevealInSidebar?.Invoke(path);
        return true;
    }

    /// <summary>Test seam: the create worker's drain.</summary>
    internal Task DrainGraphNoteCreationForTests() => _graphNoteCreation.WhenAllWorkDrained();
}

/// <summary>The workspace-owned worker the create funnel runs on
/// (contract A-8, AD-8): its life is the workspace's, not the graph
/// document's, so a create that lands after the graph retired still
/// completes.</summary>
internal sealed class GraphNoteCreationWorker : PanelWorkScheduler
{
    public GraphNoteCreationWorker()
        : this(
            SynchronizationContext.Current as System.Windows.Threading.DispatcherSynchronizationContext,
            System.Windows.Threading.Dispatcher.CurrentDispatcher)
    {
    }

    /// <summary>The owner DISPATCHER is named beside its context (codex
    /// post-implementation pass 4, IPB-20): only the named-dispatcher post
    /// observes an aborted operation and withdraws its promise, so a
    /// completion posted after the dispatcher's shutdown began cannot leave
    /// the create's drain pending.</summary>
    private GraphNoteCreationWorker(
        System.Windows.Threading.DispatcherSynchronizationContext? current,
        System.Windows.Threading.Dispatcher dispatcher)
        : base(
            synchronousForTests: false,
            current ?? new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher),
            dispatcher)
    {
    }

    public void Run(Func<NoteCreateResult> create, Action<NoteCreateResult> completed) =>
        StartWorkAlwaysAsync(create, completed);
}
