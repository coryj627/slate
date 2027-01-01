// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Bases;
using SlateWindows.Commands;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// W4-6 (#738) phase C: the Bases cell-write coordinator — the mac
/// basesApplyProperty funnel's twin, with the Windows route split
/// (contract C8, divergence D-14):
///
/// - target file open in a CLEAN markdown tab → the W4-4 tab write
///   seam (mutation lease bracket, CAS on the tab's saved hash,
///   rebaseline) — the tab's promise that its buffer is never
///   clobbered extends to Bases writes;
/// - open in a DIRTY tab → refuse with the W4-4 sentence (mac writes
///   regardless; recorded divergence D-14);
/// - no open tab → direct session write with NO expected hash (the
///   W4-3 NoOpenTab precedent, matching mac's nil hash).
///
/// One post-write funnel (contract C9): every registered Bases
/// document re-executes; membership changes announce deduped
/// BasesRefreshUpdated; the WRITING document's publish carries the
/// terminal cell outcome (Saved/Cleared/RowNoLongerMatches), exactly
/// one sentence per write.
/// </summary>
internal sealed partial class WorkspaceViewModel
{
    /// <summary>The active tab's Bases document, or null — every
    /// slate.bases.* command gates on this (contract C15); menu items
    /// disable through the shared CanExecute. Keyed on the ATTACHED
    /// document, not the tab kind: saved-query tabs carry a Bases
    /// document too (the mac activeBaseDocument serves both sources;
    /// red team round 1 found the IsBase-only gate left every command
    /// dead on saved-query tabs).</summary>
    internal BaseDocumentViewModel? ActiveBaseDocument =>
        ActiveGroup.ActiveTab?.Base;

    private RelayCommand? _basesNewQueryCommand;
    private ReasonedCommand? _basesEditViewFiltersCommand;
    private RelayCommand? _basesRefreshCommand;
    private RelayCommand? _basesWhereAmICommand;
    private RelayCommand? _basesResultsCommand;
    private RelayCommand? _basesNextViewCommand;
    private RelayCommand? _basesPreviousViewCommand;
    private RelayCommand? _basesViewSwitcherCommand;
    private RelayCommand? _basesViewAsTableCommand;
    private RelayCommand? _basesViewAsListCommand;
    private RelayCommand? _basesQuickFilterCommand;
    private RelayCommand? _basesSaveSortToViewCommand;
    private RelayCommand? _basesSortByColumnCommand;
    private RelayCommand? _basesOpenRowCommand;
    private RelayCommand? _basesCopyLinkCommand;
    private RelayCommand? _basesShowBacklinksCommand;
    private RelayCommand? _basesEditPropertyCommand;
    private RelayCommand? _basesExportCsvCommand;
    private RelayCommand? _basesExportMarkdownCommand;
    private RelayCommand? _basesCopyMarkdownCommand;

    private BaseQueryBuilderViewModel? _queryBuilder;

    /// <summary>The builder overlay's model (contract C11); null =
    /// closed. Opened by newQuery / editViewFilters / the queries
    /// leaf's Edit in Builder.</summary>
    public BaseQueryBuilderViewModel? BaseQueryBuilderSheet
    {
        get => _queryBuilder;
        private set
        {
            if (_queryBuilder is { } retired)
            {
                retired.Shutdown();
                TrackRetiredBasesWork(retired.WhenWorkDrained());
            }
            if (value is not null)
            {
                // The builder names a saved query as the list does (#1301,
                // AR-56); it does not hold the list.
                value.SavedQueryNamer = SavedQuerySpokenName;
                // Plan 47 CB-46, 46-51b (#2190): the builder's saves ask the
                // change gate at their press.
                value.StructuralChangeBusyReason = () => StructuralChangeBusyReason?.Invoke();
                value.ReportStructuralChangeBusy = SaidWaitForAStructuralChange;
            }
            SetField(ref _queryBuilder, value);
        }
    }

    /// <summary>Drains of RETIRED Bases schedulers — a replaced
    /// builder, a released dashboard, a cleared dock, a swept
    /// document — awaited (bounded) at workspace Dispose so no
    /// in-flight ephemeral handle outlives the session (INV-2; codex
    /// round 3: only the still-referenced instances were drained).
    /// Completed entries prune on every add.</summary>
    private readonly List<Task> _retiredBasesDrains = [];

    private void TrackRetiredBasesWork(Task drain)
    {
        _ = _retiredBasesDrains.RemoveAll(task => task.IsCompleted);
        if (!drain.IsCompleted)
        {
            _retiredBasesDrains.Add(drain);
        }
    }

    internal IReadOnlyList<Task> RetiredBasesDrains => _retiredBasesDrains;

    /// <summary>Set at the top of Dispose: refuses new Bases writes
    /// and gates every write completion — a tabless write finishing
    /// after teardown must not refresh or announce into a dead
    /// workspace, possibly under a NEWER vault (codex round 5).</summary>
    private bool _workspaceDisposed;

    public System.Windows.Input.ICommand BasesNewQueryCommand =>
        _basesNewQueryCommand ??= new RelayCommand(
            _ =>
            {
                // Plan 47 CB-46, 46-51b (#2190): said and refused during a change,
                // as the Queries registry's presses are.
                if (SaidWaitForAStructuralChange())
                {
                    return;
                }

                try
                {
                    BaseQueryBuilderSheet = BaseQueryBuilderViewModel.NewQuery(
                        _session, _announce,
                        synchronousForTests: !_startInteractionBackgroundWork);
                }
                catch (VaultException failure)
                {
                    // The core seed (OpenDql) refused — an unhandled
                    // dispatcher exception otherwise (red team round 1).
                    _announce(new A11yEvent.BasesFiltersOpenFailed(BasePhrase.ErrorDetail(failure)));
                    return;
                }
                _announce(new A11yEvent.BasesNewQueryBuilder());
            },
            _ => true);

    /// <summary>WB-14 (#1397): reasoned, so the palette and the failed state's
    /// group say why it cannot run — the definition's own sentence, not the
    /// generic one. A file-backed base is editable exactly when its definition
    /// is (a Failed base whose definition was read included); a saved query
    /// keeps the data commands' admission, having no definition to
    /// repair.</summary>
    public System.Windows.Input.ICommand BasesEditViewFiltersCommand =>
        _basesEditViewFiltersCommand ??= new ReasonedCommand(
            () =>
            {
                if (ActiveBaseDocument is { } document)
                {
                    EditViewFilters(document);
                }
            },
            EditViewFiltersUnavailableReason);

    private string? EditViewFiltersUnavailableReason() => ActiveBaseDocument switch
    {
        null => SlateCommandRegistrar.UnavailableReason,
        { IsSavedQuery: true } document => BasesDocumentInteractive(document)
            ? null
            : SlateCommandRegistrar.UnavailableReason,
        { } document => document.DefinitionEditingDisabledReason,
    };

    private void EditViewFilters(BaseDocumentViewModel document)
    {
        // ONE dispatch-time view capture feeds both the fetch and
        // the builder's save context (codex round 5: re-reading
        // the active index in the continuation could seed from
        // one view and save to another).
        int viewIndex = document.ActiveViewIndex;
        // The view as the picker names it (codex PR 3 round 8, OD-9): a
        // base may repeat a view, and "Editing filters for Open tasks"
        // spoke the bare name for either.
        string viewName = document.ActiveViewSpokenName ?? document.DisplayName;
        // The edit-JSON fetch shares the FFI lock with executes,
        // so it runs off the dispatcher and the overlay opens in
        // the continuation (INV-6; red team round 1).
        document.ViewEditQueryJson(viewIndex, (json, failure) =>
        {
            if (json is null)
            {
                _announce(new A11yEvent.BasesFiltersOpenFailed(
                    failure ?? "The base is not open."));
                return;
            }
            try
            {
                BaseQueryBuilderSheet = BaseQueryBuilderViewModel.ForView(
                    _session, json, document.Path, viewIndex,
                    _announce,
                    synchronousForTests: !_startInteractionBackgroundWork);
            }
            catch (Exception openFailure) when (openFailure
                is VaultException or InvalidOperationException
                    or InvalidCastException or System.Text.Json.JsonException)
            {
                _announce(new A11yEvent.BasesFiltersOpenFailed(
                    BasePhrase.ErrorDetail(openFailure)));
                return;
            }
            _announce(new A11yEvent.BasesEditingFilters(viewName));
        });
    }

    internal void EditSavedQueryInBuilder(string id)
    {
        // Plan 47 CB-46, 46-51b (#2190): said and refused during a change.
        if (SaidWaitForAStructuralChange())
        {
            return;
        }

        SavedQuery savedQuery;
        try
        {
            savedQuery = _session.GetSavedQuery(id);
            BaseQueryBuilderSheet = BaseQueryBuilderViewModel.ForSavedQuery(
                _session, savedQuery, _announce,
                synchronousForTests: !_startInteractionBackgroundWork);
        }
        catch (Exception failure) when (failure
            is VaultException or InvalidCastException or System.Text.Json.JsonException)
        {
            // The cast/parse arms: a corrupt stored QueryJson must
            // refuse, not crash the dispatcher (red team round 1).
            _announce(new A11yEvent.BasesSavedQueryEditFailed(BasePhrase.ErrorDetail(failure)));
            return;
        }
        _announce(new A11yEvent.BasesSavedQueryEditing(SavedQuerySpokenName(id, savedQuery.Name)));
    }

    /// <summary>W7-7 PR 3 (#1246, R-4; codex PR 3 round 8, OD-9): the saved
    /// query <paramref name="id"/> as the Saved queries list names it — its
    /// name among the listed queries, which the store lets differ only in case
    /// or punctuation ("draft", "DRAFT."), told apart by place — the ONE
    /// spoken-name authority for a saved query. Composed over the registry as
    /// the next refresh publishes it (WB-16, #1301 AR-56): <paramref name="id"/>
    /// named <paramref name="name"/> in the list's own order, so a query just
    /// created, renamed or updated is named as the list will read it, though
    /// the refresh lands after the announcement — and whether or not the list
    /// was ever loaded.</summary>
    internal string SavedQuerySpokenName(string id, string name)
    {
        // The registry, not the shown list (WB-16 red team): the list fills
        // only when the Queries leaf is shown or after a write, and the
        // new-query chord runs from anywhere.
        (string Id, string Name)[] registry;
        try
        {
            registry = [.. _session.ListSavedQueries().Select(query => (query.Id, query.Name))];
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            registry = [.. SavedQueries.Select(query => (query.Id, query.Name))];
        }

        (string Id, string Name)[] listed =
        [
            .. SavedQueriesInListOrder(registry
                .Where(query => !string.Equals(query.Id, id, StringComparison.Ordinal))
                .Append((id, name))),
        ];
        int index = Array.FindIndex(listed, entry => string.Equals(entry.Id, id, StringComparison.Ordinal));
        return SiblingNames.Compose([.. listed.Select(entry => (string?)entry.Name)], [], "query")[index];
    }

    /// <summary>The Saved queries list's order: pinned first in pin order,
    /// then case-insensitive name with id tiebreak (the mac ordering).</summary>
    private IEnumerable<(string Id, string Name)> SavedQueriesInListOrder(IEnumerable<(string Id, string Name)> queries) =>
        queries
            .OrderBy(query => _pinnedSavedQueryIds.Contains(query.Id) ? 0 : 1)
            .ThenBy(query => query.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(query => query.Id, StringComparer.Ordinal);

    /// <summary>WB-16 (#1301, AR-57): the dashboard <paramref name="id"/> as the
    /// Dashboards list names it — its name among the listed dashboards, told
    /// apart by place — composed over the list as the next refresh publishes
    /// it, as <see cref="SavedQuerySpokenName"/> is.</summary>
    internal string DashboardSpokenName(string id, string name)
    {
        (string Id, string Name)[] registry;
        try
        {
            registry = [.. _session.ListDashboards().Select(dashboard => (dashboard.Id, dashboard.Name))];
        }
        catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
        {
            registry = [.. Dashboards.Select(dashboard => (dashboard.Id, dashboard.Name))];
        }

        (string Id, string Name)[] listed =
        [
            .. DashboardsInListOrder(registry
                .Where(dashboard => !string.Equals(dashboard.Id, id, StringComparison.Ordinal))
                .Append((id, name))),
        ];
        int index = Array.FindIndex(listed, entry => string.Equals(entry.Id, id, StringComparison.Ordinal));
        return SiblingNames.Compose([.. listed.Select(entry => (string?)entry.Name)], [], "dashboard")[index];
    }

    /// <summary>The Dashboards list's order: case-insensitive name with id
    /// tiebreak.</summary>
    private static IEnumerable<(string Id, string Name)> DashboardsInListOrder(IEnumerable<(string Id, string Name)> dashboards) =>
        dashboards
            .OrderBy(dashboard => dashboard.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(dashboard => dashboard.Id, StringComparer.Ordinal);

    internal void CloseQueryBuilder() => BaseQueryBuilderSheet = null;

    internal void BuilderSaveToView()
    {
        if (BaseQueryBuilderSheet is not { } builder
            || builder.Context.ViewPath is not { } viewPath)
        {
            return;
        }
        // Plan 47 CB-46, 46-51b (#2190): refused inline with the busy sentence,
        // as Save As Base is, before a document is opened or held for the
        // write; the window puts the keys on the refusal.
        if (StructuralChangeBusyReason?.Invoke() is { } busy)
        {
            builder.SaveError = busy;
            return;
        }
        BaseDocumentViewModel target = BaseDocumentFor(viewPath);
        builder.SaveToView(target, saved =>
        {
            if (saved)
            {
                RefreshBaseQueries();
            }
            // A save with NO tab on the source must not leave an
            // invisible registry document riding every refresh and
            // announcing membership changes (red team round 2).
            ReleaseUnreferencedBaseDocuments();
        });
    }

    internal void BuilderUpdateSavedQuery()
    {
        if (BaseQueryBuilderSheet is { } builder
            && builder.Context.SavedQueryId is { } savedQueryId
            && builder.UpdateSavedQuery())
        {
            RefreshBaseQueries();
            RefreshSavedQueryDependents(
                savedQueryId, deleted: false, reloadQueryDocuments: true);
        }
    }

    /// <summary>ONE propagation funnel for saved-query registry
    /// mutations (codex round 1: update/rename/delete each reached a
    /// different subset — dashboards, which execute saved queries BY
    /// ID in their sections, were reached by none, and a deleted
    /// query stayed docked and executable). Direct query documents
    /// reload when the QUERY BODY changed; dashboards and the docked
    /// dashboard always reload; a deleted query's direct dock
    /// clears.</summary>
    private void RefreshSavedQueryDependents(
        string id, bool deleted, bool reloadQueryDocuments)
    {
        if (deleted
            && BasesDockTarget is { Kind: BasesDockTargetKind.SavedQuery } dockTarget
            && string.Equals(dockTarget.Key, id, StringComparison.Ordinal))
        {
            ClearBasesDock();
        }
        else if (reloadQueryDocuments
            && BasesDockDocument is { } dockDocument
            && string.Equals(dockDocument.SavedQueryId, id, StringComparison.Ordinal))
        {
            dockDocument.Load();
        }
        if (reloadQueryDocuments)
        {
            foreach (BaseDocumentViewModel document in _baseDocuments.Values
                .Where(candidate => string.Equals(
                    candidate.SavedQueryId, id, StringComparison.Ordinal))
                .ToList())
            {
                document.Load();
            }
        }
        foreach (DashboardViewModel dashboard in _dashboardDocuments.Values)
        {
            dashboard.Load();
        }
        BasesDockDashboard?.Load();
    }

    public System.Windows.Input.ICommand BasesRefreshCommand =>
        _basesRefreshCommand ??= BasesCommand(
            // #1692: "Base refreshed." once the reload has published a result.
            document => _ = document.RefreshByUserAsync(),
            requireInteractive: false);

    public System.Windows.Input.ICommand BasesWhereAmICommand =>
        _basesWhereAmICommand ??= BasesCommand(document =>
            document.AnnounceEvent(document.WhereAmIEvent()));

    public System.Windows.Input.ICommand BasesResultsCommand =>
        _basesResultsCommand ??= BasesCommand(document =>
        {
            if (document.ResultsPopoverEvent() is { } popover)
            {
                document.AnnounceEvent(popover);
            }
        });

    public System.Windows.Input.ICommand BasesNextViewCommand =>
        _basesNextViewCommand ??= BasesCommand(document =>
            BasesStepView(document, +1));

    public System.Windows.Input.ICommand BasesPreviousViewCommand =>
        _basesPreviousViewCommand ??= BasesCommand(document =>
            BasesStepView(document, -1));

    public System.Windows.Input.ICommand BasesViewSwitcherCommand =>
        _basesViewSwitcherCommand ??= BasesCommand(document =>
            document.AnnounceEvent(
                new A11yEvent.BaseViewSwitcher((uint)document.Views.Count)));

    public System.Windows.Input.ICommand BasesViewAsTableCommand =>
        _basesViewAsTableCommand ??= BasesCommand(document =>
        {
            document.RequestRendererOverride(BaseRendererOverride.Table);
            document.AnnounceEvent(new A11yEvent.BaseViewMode("table"));
        });

    public System.Windows.Input.ICommand BasesViewAsListCommand =>
        _basesViewAsListCommand ??= BasesCommand(document =>
        {
            document.RequestRendererOverride(BaseRendererOverride.List);
            document.AnnounceEvent(new A11yEvent.BaseViewMode("list"));
        });

    public System.Windows.Input.ICommand BasesQuickFilterCommand =>
        _basesQuickFilterCommand ??= BasesCommand(document =>
            document.RequestQuickFilterFocus());

    public System.Windows.Input.ICommand BasesSaveSortToViewCommand =>
        _basesSaveSortToViewCommand ??= BasesCommand(document =>
            document.SaveSortToView());

    public System.Windows.Input.ICommand BasesSortByColumnCommand =>
        _basesSortByColumnCommand ??= BasesCommand(document =>
            document.RequestSortCurrentColumn());

    public System.Windows.Input.ICommand BasesOpenRowCommand =>
        _basesOpenRowCommand ??= BasesRowCommand(BasesOpenRow);

    public System.Windows.Input.ICommand BasesCopyLinkCommand =>
        _basesCopyLinkCommand ??= BasesRowCommand((document, row) =>
        {
            string link = BaseWikilink(row.FilePath);
            try
            {
                System.Windows.Clipboard.SetText(link);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                // The clipboard is a shared OS resource another
                // process can hold; a failed copy speaks nothing
                // rather than lying that it copied.
                return;
            }
            document.AnnounceEvent(new A11yEvent.BasesLinkCopied(
                DisplayNameWithoutExtension(row.FilePath)));
        });

    public System.Windows.Input.ICommand BasesShowBacklinksCommand =>
        _basesShowBacklinksCommand ??= BasesRowCommand((document, row) =>
            ShowBacklinksFor(row.FilePath, () => document.AnnounceEvent(new A11yEvent.BasesBacklinksFor(
                DisplayNameWithoutExtension(row.FilePath)))));

    private RelayCommand? _basesShowConnectionsCommand;

    /// <summary>W6-2 PR B2 (B2-5): Bases' Show connections — the mac's
    /// reserved row action realised (Bases gap O15), the row command and the
    /// surface seam sharing ONE route.</summary>
    public System.Windows.Input.ICommand BasesShowConnectionsCommand =>
        _basesShowConnectionsCommand ??= BasesRowCommand((document, row) =>
        {
            // The palette's source is the tab in view, which the row command
            // has already found to host the active document.
            if (ActiveGroup.ActiveTab is { } source)
            {
                _ = BasesShowConnectionsFor(source, document, row);
            }
        });

    /// <summary>The Bases entrance to the re-root funnel, ADDRESSED (B2-5,
    /// IGJ-9): the SOURCE is the invoking surface's tab — one surface per
    /// tab, the document shared by every tab that hosts it — which must
    /// still be hosted and still own the document; then its group and the
    /// tab are made active (the table's <c>FocusGraphAddress</c> shape,
    /// the mac's <c>focusOwningGroup()</c>) and the funnel runs on the row's
    /// note. A source that is gone, or that no longer hosts the document,
    /// invokes nothing. The Bases post no line of their own: the leaf's
    /// re-root line is the route's. (Codex post-implementation pass 2,
    /// IPC-9: the seam carried the row alone and the check admitted the
    /// document, so a cached action from the inactive group's surface
    /// re-rooted from the active one — TGB2-3's "one docked view" was wrong.)</summary>
    internal bool BasesShowConnectionsFor(WorkspaceTabViewModel source, BaseDocumentViewModel document, BasesRow row)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(row);
        WorkspaceGroupViewModel? owner = Groups.FirstOrDefault(group => group.Tabs.Contains(source));
        if (owner is null || !ReferenceEquals(source.Base, document) || !BasesDocumentInteractive(document))
        {
            return false;
        }
        if (!ReferenceEquals(ActiveGroup, owner) || !ReferenceEquals(owner.ActiveTab, source))
        {
            ActiveGroup = owner;
            owner.ActiveTab = source;
        }
        return ReRootConnectionsOn(row.FilePath);
    }

    /// <summary>WB-14 (#1397): the failed state's Edit, from the surface of
    /// <paramref name="source"/> — <see cref="BasesShowConnectionsFor"/>'s
    /// addressed shape. One document can be hosted by base tabs in two split
    /// groups, and the workspace's Edit View Filters acts on the ACTIVE tab's
    /// base, so the source's group and tab are made active first; then the
    /// command runs if it can, now resolving this document and re-checking
    /// its reason. A source that is gone, no longer hosts the document, or
    /// hosts a saved query runs nothing.</summary>
    internal bool BasesEditDefinitionFor(WorkspaceTabViewModel source, BaseDocumentViewModel document)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(document);
        WorkspaceGroupViewModel? owner = Groups.FirstOrDefault(group => group.Tabs.Contains(source));
        if (owner is null || !ReferenceEquals(source.Base, document) || document.IsSavedQuery)
        {
            return false;
        }
        if (!ReferenceEquals(ActiveGroup, owner) || !ReferenceEquals(owner.ActiveTab, source))
        {
            ActiveGroup = owner;
            owner.ActiveTab = source;
        }
        if (!BasesEditViewFiltersCommand.CanExecute(null))
        {
            return false;
        }
        BasesEditViewFiltersCommand.Execute(null);
        return true;
    }

    /// <summary>Bases' Show backlinks — the ONE route for both of its sites
    /// (the row command and the surface seam): the open, the leaf switch,
    /// the reveal and the mount's consume inside ONE outer workspace
    /// mutation, so the boundary reconciles the Connections root against
    /// the route's FINAL leaf, Backlinks, and issues no Connections load
    /// (rule C, Term 3; codex post-implementation pass 1, IPB-2: the open's
    /// own mutation used to complete first, with the leaf still active and
    /// mounted, and load audibly). The Bases line follows the mutation.</summary>
    internal void ShowBacklinksFor(string path, Action? announce)
    {
        RunWorkspaceMutation(() =>
        {
            OpenPath(path);
            ActiveLeaf = Leaves.Single(leaf =>
                string.Equals(leaf.Id, "backlinks", StringComparison.Ordinal));
            IsRightPaneVisible = true;
            // W6-2 PR B (rule C, Term 3(a)): consumed with backlinks active.
            ConsumePendingMount();
        });
        announce?.Invoke();
    }

    public System.Windows.Input.ICommand BasesEditPropertyCommand =>
        _basesEditPropertyCommand ??= BasesCommand(document =>
            document.RequestEditSelectedProperty());

    public System.Windows.Input.ICommand BasesExportCsvCommand =>
        _basesExportCsvCommand ??= BasesCommand(document =>
            BasesDeliverExport(document, ExportFormat.Csv));

    public System.Windows.Input.ICommand BasesExportMarkdownCommand =>
        _basesExportMarkdownCommand ??= BasesCommand(document =>
            BasesDeliverExport(document, ExportFormat.Markdown));

    public System.Windows.Input.ICommand BasesCopyMarkdownCommand =>
        _basesCopyMarkdownCommand ??= BasesCommand(document =>
        {
            if (document.State is BaseLoadState.Failed or BaseLoadState.Loading)
            {
                // C13's dispatch backstop (red team round 2: the whole
                // prompt flow ran and then silently did nothing).
                document.AnnounceEvent(new A11yEvent.BasesViewCopyFailed(
                    BaseDocumentViewModel.NotReadyDetail));
                return;
            }
            if (!BasesResolveExportScope(document, "Copy", out bool includeFilter))
            {
                return;
            }
            document.ExportText(
                ExportFormat.Markdown,
                includeFilter,
                text =>
                {
                    try
                    {
                        System.Windows.Clipboard.SetText(text);
                    }
                    catch (System.Runtime.InteropServices.ExternalException failure)
                    {
                        document.AnnounceEvent(
                            new A11yEvent.BasesViewCopyFailed(BasePhrase.ErrorDetail(failure)));
                        return;
                    }
                    document.AnnounceEvent(new A11yEvent.BasesViewCopiedAsMarkdown());
                },
                // Plan 47 CB-46 (#2056): the scope question can be up while
                // the base reloads. Its refusal, and a compose that threw,
                // are the copy's own failure.
                refusal => document.AnnounceEvent(new A11yEvent.BasesViewCopyFailed(refusal)));
        });

    /// <summary>C13 admission, shared: content-scoped commands require
    /// a READY-OR-DEGRADED document — while loading/failed they gray
    /// out (labels carry the reason) and the Execute body re-checks at
    /// dispatch (the backstop; codex round 2: presence-only gating
    /// left every action enabled on an unavailable surface). Refresh
    /// alone passes requireInteractive: false — it IS the failed
    /// state's recovery action (Retry).</summary>
    private RelayCommand BasesCommand(
        Action<BaseDocumentViewModel> body, bool requireInteractive = true) =>
        new(
            _ =>
            {
                if (ActiveBaseDocument is { } document
                    && (!requireInteractive || BasesDocumentInteractive(document)))
                {
                    body(document);
                }
            },
            _ => ActiveBaseDocument is { } document
                && (!requireInteractive || BasesDocumentInteractive(document)));

    private static bool BasesDocumentInteractive(BaseDocumentViewModel document) =>
        document.State is BaseLoadState.Ready or BaseLoadState.Degraded;

    private RelayCommand BasesRowCommand(
        Action<BaseDocumentViewModel, BasesRow> body) =>
        new(
            _ =>
            {
                if (ActiveBaseDocument is not { } document
                    || !BasesDocumentInteractive(document))
                {
                    return;
                }
                if (document.SelectedRow is not { } row)
                {
                    document.AnnounceEvent(new A11yEvent.BasesRowSelectionNeeded());
                    return;
                }
                body(document, row);
            },
            _ => ActiveBaseDocument is { } document
                && BasesDocumentInteractive(document));

    private void BasesStepView(BaseDocumentViewModel document, int delta)
    {
        int target = Math.Clamp(
            document.ActiveViewIndex + delta,
            0,
            Math.Max(0, document.Views.Count - 1));
        if (target == document.ActiveViewIndex)
        {
            return;
        }
        int before = document.ActiveViewIndex;
        document.SelectView(target);
        // Announce only a switch that actually happened — SelectView
        // refuses silently while loading/failed (red team round 1:
        // the command spoke the unchanged view name).
        if (document.ActiveViewIndex != before
            && document.ActiveViewSpokenName is { } name)
        {
            document.AnnounceViewSelected(name);
        }
    }

    internal void BasesOpenRow(BaseDocumentViewModel document, BasesRow row)
    {
        OpenPath(row.FilePath);
        if (LandedOnAFailedLoad)
        {
            // #1266: the note could not load, and the open said so.
            return;
        }
        // Task rows open their FILE here; mac lands on the task's line
        // via its task artifact. The announcement stays honest about
        // what happened (OpenedFile, not OpenedAtLine).
        document.AnnounceEvent(new A11yEvent.OpenedFile(
            System.IO.Path.GetFileName(row.FilePath)));
    }

    /// <summary>Mac's baseWikilink verbatim: the path without its
    /// extension, wrapped.</summary>
    internal static string BaseWikilink(string path)
    {
        int dot = path.LastIndexOf('.');
        int slash = path.LastIndexOf('/');
        string target = dot > slash ? path[..dot] : path;
        return "[[" + target + "]]";
    }

    private static string DisplayNameWithoutExtension(string path) =>
        System.IO.Path.GetFileNameWithoutExtension(path);

    /// <summary>The C14 scope choice for export/copy while a quick
    /// filter is active: filtered rows, all rows, or cancel.</summary>
    internal enum BasesExportScope
    {
        Filtered,
        All,
        Cancel,
    }

    /// <summary>Injectable scope prompt (the W4-4 dialog-seam
    /// pattern): production shows a modal choice; facts inject. The
    /// argument is the verb ("Export"/"Copy") for the dialog copy and
    /// the cancel announcement. The shell installs the owned question
    /// (<see cref="AskBasesExportScope"/>); outside a shell there is no
    /// window to own a box, so none is shown and the export is cancelled
    /// (#1275, contract 28 I11: an ownerless box would not disable the
    /// shell, and the palette's seal would not see it).</summary>
    internal Func<string, BasesExportScope> BasesExportScopePrompt { get; set; } =
        _ => BasesExportScope.Cancel;

    /// <summary>The scope question as a message box owned by
    /// <paramref name="owner"/> — the shell, which installs it (#1275), so
    /// the box disables it.</summary>
    internal static BasesExportScope AskBasesExportScope(System.Windows.Window owner, string verb)
    {
        string text = "A quick filter is active. "
            + verb + " only the filtered rows?\n\n"
            + "Yes: the filtered rows shown now.\n"
            + "No: every row in the view.";
        System.Windows.MessageBoxResult choice = System.Windows.MessageBox.Show(
            owner,
            text,
            "Slate",
            System.Windows.MessageBoxButton.YesNoCancel,
            System.Windows.MessageBoxImage.Question);
        return choice switch
        {
            System.Windows.MessageBoxResult.Yes => BasesExportScope.Filtered,
            System.Windows.MessageBoxResult.No => BasesExportScope.All,
            _ => BasesExportScope.Cancel,
        };
    }

    /// <summary>C14: with an active quick filter, export/copy must ASK
    /// filtered-vs-all — never silently emit the filtered subset (red
    /// team round 1: the prompt was absent and a filtered export
    /// shipped 3 of 500 rows unasked). Cancel announces the canonical
    /// event. No active filter → no prompt, full view.</summary>
    private bool BasesResolveExportScope(
        BaseDocumentViewModel document, string verb, out bool includeFilter)
    {
        includeFilter = true;
        if (!document.QuickFilterActive)
        {
            return true;
        }
        switch (BasesExportScopePrompt(verb))
        {
            case BasesExportScope.Filtered:
                return true;
            case BasesExportScope.All:
                includeFilter = false;
                return true;
            default:
                document.AnnounceEvent(
                    new A11yEvent.BasesQuickFilterChoiceCanceled(verb));
                return false;
        }
    }

    /// <summary>WB-12: where an export goes — (suggested file name,
    /// extension) → the chosen absolute path, or null when the reader
    /// cancelled. The default is the save dialog with its own overwrite
    /// prompt OFF: the app asks after it has observed the destination
    /// (<see cref="ConfirmBasesExportOverwrite"/>), so the reader agrees to
    /// replace the file, which the publication reads again after the yes
    /// (plan 47 CB-46).</summary>
    internal Func<string, string, string?> PickBasesExportDestination { get; set; } =
        (suggested, extension) =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = suggested,
                DefaultExt = extension,
                OverwritePrompt = false,
            };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        };

    /// <summary>WB-12: the app's own overwrite question for an existing
    /// destination (its absolute path); true replaces it. Outside a shell
    /// there is no window to own a box, so nothing is replaced; the shell
    /// installs its Yes/No box, default No.</summary>
    internal Func<string, bool> ConfirmBasesExportOverwrite { get; set; } = _ => false;

    /// <summary>WB-12 test seam: runs on the publication's worker with the
    /// vault-relative destination, after a present destination is read
    /// again and before anything is written.</summary>
    internal Action<string>? BasesExportPublishingForTests { get; set; }

    /// <summary>Plan 47 CB-46 test seam: runs on the worker while the export
    /// observes the destination, with its vault-relative path.</summary>
    internal Action<string>? BasesExportObservingForTests { get; set; }

    /// <summary>What the destination held when the export observed it:
    /// nothing (<see cref="Hash"/> null), or the whole file's hash on disk
    /// under its stored spelling, with the identity of the file read where
    /// the platform gives one. It is observed before the reader is asked,
    /// and a present file again after the reader's yes (plan 47
    /// CB-46).</summary>
    private sealed record ExportDestination(string Path, string? Hash, string? Identity = null);

    /// <summary>The export's words for a destination that is no longer the
    /// file the reader agreed to replace (plan 47 CB-46).</summary>
    private const string ExportDestinationChanged =
        "the file changed after you confirmed replacing it; nothing was replaced";

    /// <summary>Export delivery (contract C14): the scope choice, a save
    /// panel, then core's bytes composed OFF the dispatcher; success/failure
    /// announce the canonical events. WB-12 (#1508): a destination inside
    /// the open vault is written through core, as this session's own write —
    /// the watcher sees an echo, so "Exported." is the one sentence. It is
    /// observed on disk before the reader is asked to replace it: created
    /// exclusively when it was absent, never replaced when it could not be
    /// observed, and, when it was present and the reader said yes, read
    /// again and saved under the hash that read found (plan 47 CB-46; core
    /// re-reads the disk bytes in its writer lock). A present file gone or
    /// unreadable at that read keeps the first hash, and core refuses it;
    /// a read that resolves to another path is refused.</summary>
    private void BasesDeliverExport(
        BaseDocumentViewModel document, ExportFormat format)
    {
        if (document.State is BaseLoadState.Failed or BaseLoadState.Loading)
        {
            // C13's dispatch backstop (red team round 2: the prompt
            // and the save dialog both ran before the silent no-op).
            document.AnnounceEvent(new A11yEvent.BasesViewExportFailed(
                BaseDocumentViewModel.NotReadyDetail));
            return;
        }
        // Plan 47 CB-46, 46-51b (#2190): before the scope question and the save dialog.
        if (SaidWaitForAStructuralChange())
        {
            return;
        }
        if (!BasesResolveExportScope(document, "Export", out bool includeFilter))
        {
            return;
        }
        string extension = format == ExportFormat.Csv ? "csv" : "md";
        string viewName = document.ActiveViewName ?? "View";
        string? targetPath = PickBasesExportDestination(
            document.DisplayName + " - " + viewName + "." + extension, extension);
        if (targetPath is null)
        {
            return;
        }
        // A path the scanner hides (a dot-prefixed folder or file) is never
        // indexed, so its write is no watcher noise, and core refuses it as a
        // save path: it keeps the direct write, as before.
        if (VaultPaths.IsInside(_vaultRoot, targetPath)
            && !VaultPaths.IsHiddenFromTheScanner(VaultPaths.Relative(_vaultRoot, targetPath)))
        {
            DeliverBasesExportIntoTheVault(
                document, format, includeFilter, targetPath, VaultPaths.Relative(_vaultRoot, targetPath));
            return;
        }

        // Outside the vault, or hidden inside it: not the vault's own write,
        // so the file system directly, as before; the app's question
        // replaces the dialog's.
        if (System.IO.File.Exists(targetPath) && !ConfirmBasesExportOverwrite(targetPath))
        {
            return;
        }
        document.ExportText(
            format,
            includeFilter,
            text =>
            {
                try
                {
                    System.IO.File.WriteAllText(targetPath, text);
                }
                catch (Exception failure) when (failure is System.IO.IOException
                    or UnauthorizedAccessException)
                {
                    document.AnnounceEvent(
                        new A11yEvent.BasesViewExportFailed(BasePhrase.ErrorDetail(failure)));
                    return;
                }
                document.AnnounceEvent(new A11yEvent.BasesViewExported());
            },
            // Plan 47 CB-46 (#2056): the scope question, the save dialog and
            // the overwrite question can each be up while the base reloads.
            // The refusal is said, as a compose that threw always was.
            refusal => document.AnnounceEvent(new A11yEvent.BasesViewExportFailed(refusal)));
    }

    private void DeliverBasesExportIntoTheVault(
        BaseDocumentViewModel document,
        ExportFormat format,
        bool includeFilter,
        string targetPath,
        string relative)
    {
        RunBasesExportWork(
            () => ObserveExportDestination(relative),
            observed =>
            {
                if (observed.Failure is { } unobservable)
                {
                    // Slate never replaces bytes it could not observe.
                    document.AnnounceEvent(new A11yEvent.BasesViewExportFailed(unobservable));
                    return;
                }
                ExportDestination destination = observed.Destination!;
                if (destination.Hash is not null && !ConfirmBasesExportOverwrite(targetPath))
                {
                    return;
                }
                document.ExportText(
                    format,
                    includeFilter,
                    text => RunBasesExportWork(
                        () => PublishBasesExport(destination, text),
                        published =>
                        {
                            if (published.Failure is { } failure)
                            {
                                document.AnnounceEvent(new A11yEvent.BasesViewExportFailed(failure));
                                return;
                            }
                            // Plan 47 CB-46 (#1955): an export that landed and
                            // was not indexed is an export; core's caveat
                            // follows its line.
                            AdmittedPublication.RunEvery(
                                () => document.AnnounceEvent(new A11yEvent.BasesViewExported()),
                                () =>
                                {
                                    if (published.Unindexed is { } caveat)
                                    {
                                        document.AnnounceEvent(caveat);
                                    }
                                });
                        }),
                    // Plan 47 CB-46 (#2056): as in BasesDeliverExport; the
                    // overwrite question just asked is one of the dialogs.
                    refusal => document.AnnounceEvent(new A11yEvent.BasesViewExportFailed(refusal)));
            });
    }

    /// <summary>The destination on disk, on a worker: absent, or present
    /// with the whole file's hash under its stored spelling. The content is
    /// read before the stored spelling (plan 47 CB-46), so a folder swapped
    /// before or during the read shows as the path it now resolves to. Any
    /// refusal is the failure: not UTF-8, too large, a hidden path, an I/O
    /// error, the file gone before its read. A file gone after its read is
    /// absent.</summary>
    private (ExportDestination? Destination, string? Failure) ObserveExportDestination(string relative)
    {
        try
        {
            // Plan 47 CB-46: the content first, then the
            // path, so a swap before or during the read names the path it
            // resolves to, which the publication's exact-path check refuses.
            if (_session.CanonicalPath(relative) is null)
            {
                return (new ExportDestination(relative, null), null);
            }
            NotePartsBundle read = _session.ReadNoteParts(relative);
            BasesExportObservingForTests?.Invoke(relative);
            return _session.CanonicalPath(relative) is not { } stored
                ? (new ExportDestination(relative, null), null)
                : (new ExportDestination(stored, read.ContentHash, read.FileIdentity), null);
        }
        catch (VaultException failure)
        {
            return (null, BasePhrase.ErrorDetail(failure));
        }
        catch (ObjectDisposedException)
        {
            // The vault closed under the observation; its continuation is
            // gated on the workspace and says nothing.
            return (null, "the vault was closed");
        }
    }

    /// <summary>The publication, on a worker: the failure's words, null on
    /// success, and, for an export that landed and was not indexed, core's
    /// caveat. An absent destination is created exclusively. A present one,
    /// which the reader agreed to replace, is read again here, after the
    /// yes, and saved under the hash that read found while it names the
    /// confirmed path; a read that resolves to another path is refused
    /// (plan 47 CB-46, census PublishBasesExport: the owner's answer
    /// supersedes WB-12's "never re-read after the prompt").</summary>
    /// <remarks>Plan 47 CB-46 (#1955): a new file goes through
    /// CreateExclusiveReporting, which tells a create that landed unindexed
    /// from one refused. CreateExclusiveBytes threw the same error for both,
    /// so a landed export was said as failed. The bytes are the same: the
    /// text's UTF-8 with no byte order mark.</remarks>
    private (string? Failure, A11yEvent? Unindexed) PublishBasesExport(ExportDestination destination, string text)
    {
        // Plan 47 CB-46 (census PublishBasesExport; owner, 2026-12-24): the
        // replace the reader confirmed reads the file again now, after the
        // yes, so bytes rewritten while the question was up are replaced, as
        // the reader agreed. A file gone or unreadable at this read keeps the
        // hash read before the question, and core refuses it as changed.
        // The read's hash is taken only for the confirmed
        // path. A read that resolves to another path (a folder swapped for a
        // junction) is refused, and nothing is written. A read that differs
        // only in letter case keeps the first hash, as main does, so core
        // decides as it did. Both spellings come from CanonicalPath; any
        // other difference, a separator among them, is refused.
        if (destination.Hash is not null
            && ObserveExportDestination(destination.Path).Destination is { Hash: not null } current)
        {
            if (string.Equals(current.Path, destination.Path, StringComparison.Ordinal))
            {
                destination = current;
            }
            else if (!string.Equals(current.Path, destination.Path, StringComparison.OrdinalIgnoreCase))
            {
                return (ExportDestinationChanged, null);
            }
        }
        BasesExportPublishingForTests?.Invoke(destination.Path);
        try
        {
            if (destination.Hash is not { } observed)
            {
                if (_session.CreateExclusiveReporting(destination.Path, text)
                    is CreateExclusiveOutcome.PublishedUnindexed published)
                {
                    return (null, new A11yEvent.CreatePublishedUnindexed(
                        Name: System.IO.Path.GetFileName(destination.Path), Reason: published.ErrorMessage));
                }
                return (null, null);
            }
            // Plan 47 CB-46: the save also checks the identity
            // of the file the read found, so a folder swapped for a junction
            // after that read, onto a file with the same bytes, is refused.
            // Where the platform gives no identity, the hash alone guards it.
            LandedWrite landed = WriteLanded(
                destination.Path,
                () => _session.SaveTextChecked(destination.Path, text, observed, destination.Identity).NewContentHash);
            return (null, landed.Unindexed);
        }
        catch (VaultException.DestinationExists)
        {
            return ("the file appeared after you chose it; nothing was replaced", null);
        }
        catch (VaultException.WriteConflict)
        {
            return (ExportDestinationChanged, null);
        }
        catch (VaultException failure)
        {
            return (BasePhrase.ErrorDetail(failure), null);
        }
        catch (ObjectDisposedException)
        {
            return ("the vault was closed", null);
        }
    }

    /// <summary>Runs an export step off the dispatcher and its continuation
    /// back on it; headless (no UI dispatcher, the facts' synchronous mode)
    /// both run inline, as the Bases documents' own work does. The worker is
    /// TRACKED into the bounded teardown drain (red team, WB-12): the session
    /// is never disposed under the export's core call, and a continuation
    /// that lands after Dispose neither asks nor announces.</summary>
    private void RunBasesExportWork<T>(Func<T> work, Action<T> then)
    {
        if (_workspaceDisposed)
        {
            return;
        }
        if (!_startInteractionBackgroundWork)
        {
            then(work());
            return;
        }
        System.Windows.Threading.Dispatcher dispatcher =
            System.Windows.Threading.Dispatcher.CurrentDispatcher;
        TrackRetiredBasesWork(Task.Run(() =>
        {
            T result = work();
            if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                _ = dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() =>
                    {
                        if (!_workspaceDisposed)
                        {
                            then(result);
                        }
                    }));
            }
        }));
    }

    internal void RaiseBasesCommandStates()
    {
        foreach (RelayCommand? command in new[]
        {
            _basesNewQueryCommand,
            _basesRefreshCommand, _basesWhereAmICommand, _basesResultsCommand,
            _basesNextViewCommand, _basesPreviousViewCommand,
            _basesViewSwitcherCommand, _basesViewAsTableCommand,
            _basesViewAsListCommand, _basesQuickFilterCommand,
            _basesSaveSortToViewCommand, _basesSortByColumnCommand,
            _basesOpenRowCommand, _basesCopyLinkCommand,
            _basesShowBacklinksCommand, _basesShowConnectionsCommand, _basesEditPropertyCommand,
            _basesExportCsvCommand, _basesExportMarkdownCommand,
            _basesCopyMarkdownCommand,
        })
        {
            command?.RaiseCanExecuteChanged();
        }
        _basesEditViewFiltersCommand?.RaiseCanExecuteChanged();
    }

    private int _basesWriteFunnelId;
    private readonly HashSet<string> _basesFunnelAnnouncedSummaries = new(StringComparer.Ordinal);

    private readonly Dictionary<string, DashboardViewModel> _dashboardDocuments =
        new(StringComparer.Ordinal);

    internal DashboardViewModel DashboardFor(string id, string name)
    {
        if (!_dashboardDocuments.TryGetValue(id, out DashboardViewModel? document))
        {
            document = new DashboardViewModel(
                _session, id, name, _announce,
                synchronousForTests: !_startInteractionBackgroundWork);
            _dashboardDocuments[id] = document;
            document.Load();
        }
        return document;
    }

    private void ReleaseUnreferencedDashboards()
    {
        if (_dashboardDocuments.Count == 0)
        {
            return;
        }
        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            if (tab.IsDashboardTab && tab.Item.Id is { Length: > 0 } id)
            {
                live.Add(id);
            }
        }
        if (BasesDockTarget is { Kind: BasesDockTargetKind.Dashboard } dockTarget)
        {
            live.Add(dockTarget.Key);
        }
        foreach (string id in _dashboardDocuments.Keys.Where(k => !live.Contains(k)).ToList())
        {
            DashboardViewModel retired = _dashboardDocuments[id];
            retired.Shutdown();
            TrackRetiredBasesWork(retired.WhenWorkDrained());
            _dashboardDocuments.Remove(id);
        }
    }

    internal void OpenDashboard(string id, string name) =>
        OpenItem(
            new WorkspaceItemState(WorkspaceItemKind.Dashboard, string.Empty, id, name),
            WorkspaceOpenTarget.NewTab);

    internal void DeleteDashboard(string id)
    {
        // Plan 47 CB-46, 46-51b (#2190): said and refused during a change.
        if (SaidWaitForAStructuralChange())
        {
            return;
        }

        try
        {
            _session.DeleteDashboard(id);
        }
        catch (VaultException failure)
        {
            _announce(new A11yEvent.BasesDashboardDeleteFailed(BasePhrase.ErrorDetail(failure)));
            return;
        }
        foreach (WorkspaceGroupViewModel group in Groups)
        {
            foreach (WorkspaceTabViewModel tab in group.Tabs.Where(t =>
                t.IsDashboardTab
                && string.Equals(t.Item.Id, id, StringComparison.Ordinal)).ToList())
            {
                CloseTab(tab);
            }
        }
        if (BasesDockTarget is { Kind: BasesDockTargetKind.Dashboard } target
            && string.Equals(target.Key, id, StringComparison.Ordinal))
        {
            ClearBasesDock();
        }
        _announce(new A11yEvent.BasesDashboardDeleted());
        RefreshBaseQueries();
    }

    // --- The dashboard editor overlay (contract C12; W4-5 D-1:
    // in-window overlay, never a Popup). Missing sections repair
    // through THIS editor (divergence D-19: mac also has inline
    // per-section repair actions). ---

    private DashboardEditorViewModel? _dashboardEditor;

    public DashboardEditorViewModel? DashboardEditorSheet
    {
        get => _dashboardEditor;
        private set => SetField(ref _dashboardEditor, value);
    }

    internal void OpenDashboardEditor(string? dashboardId)
    {
        // Plan 47 CB-46, 46-51b (#2190): said and refused during a change.
        if (SaidWaitForAStructuralChange())
        {
            return;
        }

        var editor = new DashboardEditorViewModel(
            dashboardId,
            dashboardId is null
                ? string.Empty
                : Dashboards.FirstOrDefault(d =>
                    string.Equals(d.Id, dashboardId, StringComparison.Ordinal))?.Name
                    ?? string.Empty);
        if (dashboardId is not null)
        {
            try
            {
                Dashboard dashboard = _session.GetDashboard(dashboardId);
                editor.OpenedModifiedAtMs = dashboard.ModifiedAtMs;
                // The FRESH registry name, not the cached summary list
                // (the list may predate a rename).
                editor.Name = dashboard.Name;
                foreach (DashboardSectionStatus status in dashboard.Sections)
                {
                    editor.Sections.Add(new DashboardEditorSection(
                        status.SavedQueryId,
                        status.SavedQueryName
                            ?? (status.Missing
                                ? $"Missing: {status.SavedQueryId}"
                                : status.SavedQueryId))
                    {
                        HeadingOverride = status.HeadingOverride ?? string.Empty,
                        ViewOverride = status.ViewOverride ?? string.Empty,
                    });
                }
            }
            catch (VaultException failure)
            {
                _announce(new A11yEvent.BasesDashboardEditFailed(BasePhrase.ErrorDetail(failure)));
                return;
            }
        }
        DashboardEditorSheet = editor;
    }

    internal void CloseDashboardEditor() => DashboardEditorSheet = null;

    internal void SaveDashboardEditor()
    {
        // Plan 47 CB-46, 46-51b (#2190): said and refused during a change.
        if (SaidWaitForAStructuralChange())
        {
            return;
        }

        if (DashboardEditorSheet is not { } editor)
        {
            return;
        }
        string name = editor.Name.Trim();
        if (name.Length == 0)
        {
            _announce(new A11yEvent.BasesDashboardNameNeeded());
            return;
        }
        DashboardSection[] sections = editor.DraftSections();
        try
        {
            if (editor.DashboardId is { } id)
            {
                // The C12 stale guard: the dashboard changed under the
                // open editor (another surface saved) — refuse with the
                // canonical sentence and reload the editor's sections
                // so the user edits what is actually there.
                Dashboard current = _session.GetDashboard(id);
                if (current.ModifiedAtMs != editor.OpenedModifiedAtMs)
                {
                    _announce(new A11yEvent.BasesDashboardSectionStale());
                    OpenDashboardEditor(id);
                    return;
                }
                _session.UpdateDashboard(id, name, sections);
                // As the Dashboards list will name it (#1301, AR-57).
                _announce(new A11yEvent.BasesDashboardUpdated(DashboardSpokenName(id, name)));
                RefreshDashboardDependents(id, name);
            }
            else
            {
                string created = _session.SaveDashboard(name, sections);
                _announce(new A11yEvent.BasesDashboardSaved(DashboardSpokenName(created, name)));
            }
        }
        catch (VaultException failure)
        {
            _announce(editor.DashboardId is null
                ? new A11yEvent.BasesDashboardSaveFailed(BasePhrase.ErrorDetail(failure))
                : new A11yEvent.BasesDashboardUpdateFailed(BasePhrase.ErrorDetail(failure)));
            return;
        }
        DashboardEditorSheet = null;
        RefreshBaseQueries();
    }

    /// <summary>ONE propagation for a dashboard update (codex round
    /// 7: only the registry-owned document reloaded — a DOCKED copy
    /// kept stale sections and tab/dock titles kept the old name
    /// until an unrelated event): reload the registry document AND
    /// the docked instance, retitle matching dashboard tabs and the
    /// dock target.</summary>
    private void RefreshDashboardDependents(string id, string name)
    {
        if (_dashboardDocuments.TryGetValue(id, out DashboardViewModel? open))
        {
            open.Load();
        }
        if (BasesDockDashboard is { } dockDashboard
            && string.Equals(dockDashboard.Id, id, StringComparison.Ordinal))
        {
            dockDashboard.Load();
        }
        if (BasesDockTarget is { Kind: BasesDockTargetKind.Dashboard } dockTarget
            && string.Equals(dockTarget.Key, id, StringComparison.Ordinal))
        {
            BasesDockTarget = dockTarget with { Name = name };
        }
        foreach (WorkspaceTabViewModel tab in Groups
            .SelectMany(group => group.Tabs)
            .Where(candidate => candidate.IsDashboardTab
                && string.Equals(candidate.Item.Id, id, StringComparison.Ordinal)))
        {
            tab.RetargetName(name);
        }
    }

    // --- The dock (contract C12): one target following the active
    // note, read-only, 500 ms debounce, identity-guarded. ---

    internal BasesDockTargetState? BasesDockTarget
    {
        get => _basesDockTarget;
        private set => SetField(ref _basesDockTarget, value);
    }

    private BasesDockTargetState? _basesDockTarget;
    private BaseDocumentViewModel? _basesDockDocument;
    private DashboardViewModel? _basesDockDashboard;
    private System.Windows.Threading.DispatcherTimer? _dockFollowTimer;

    public BaseDocumentViewModel? BasesDockDocument
    {
        get => _basesDockDocument;
        private set => SetField(ref _basesDockDocument, value);
    }

    public DashboardViewModel? BasesDockDashboard
    {
        get => _basesDockDashboard;
        private set => SetField(ref _basesDockDashboard, value);
    }

    internal void DockBaseFileToSidebar(string path, string name) =>
        SetBasesDockTarget(new BasesDockTargetState(
            BasesDockTargetKind.File, path, name));

    internal void DockSavedQueryToSidebar(string id, string name) =>
        SetBasesDockTarget(new BasesDockTargetState(
            BasesDockTargetKind.SavedQuery, id, name));

    internal void DockDashboardToSidebar(string id, string name) =>
        SetBasesDockTarget(new BasesDockTargetState(
            BasesDockTargetKind.Dashboard, id, name));

    private void SetBasesDockTarget(BasesDockTargetState target)
    {
        ClearBasesDockDocuments();
        BasesDockTarget = target;
        switch (target.Kind)
        {
            case BasesDockTargetKind.File:
                var fileDocument = new BaseDocumentViewModel(
                    _session, target.Key, _announce,
                    synchronousForTests: !_startInteractionBackgroundWork)
                {
                    ThisPath = BasesDockActiveNotePath(),
                };
                // The dock rides the C9 funnel's membership dedup like
                // every other surface (red team round 1: unregistered
                // dock documents never spoke a membership change).
                fileDocument.MembershipChanged += OnBaseMembershipChanged;
                BasesDockDocument = fileDocument;
                fileDocument.Load();
                break;
            case BasesDockTargetKind.SavedQuery:
                BaseDocumentViewModel queryDocument =
                    BaseDocumentViewModel.ForSavedQuery(
                        _session, target.Key, target.Name, _announce,
                        synchronousForTests: !_startInteractionBackgroundWork);
                queryDocument.ThisPath = BasesDockActiveNotePath();
                queryDocument.MembershipChanged += OnBaseMembershipChanged;
                BasesDockDocument = queryDocument;
                queryDocument.Load();
                break;
            case BasesDockTargetKind.Dashboard:
                var dashboard = new DashboardViewModel(
                    _session, target.Key, target.Name, _announce,
                    synchronousForTests: !_startInteractionBackgroundWork)
                {
                    ThisPath = BasesDockActiveNotePath(),
                };
                BasesDockDashboard = dashboard;
                dashboard.Load();
                break;
        }
        ActiveLeaf = Leaves.Single(leaf =>
            string.Equals(leaf.Id, "basesDock", StringComparison.Ordinal));
        IsRightPaneVisible = true;
        // W6-2 PR B (rule C, Term 3(a)): consumed with the dock active.
        ConsumePendingMount();
        _announce(new A11yEvent.BasesDockUpdatedForNote());
    }

    internal void ClearBasesDock()
    {
        ClearBasesDockDocuments();
        BasesDockTarget = null;
    }

    /// <summary>Rebuild the dock's FILE document at a renamed path —
    /// silent (INV-4: the user did nothing; the target moved). Plan 47
    /// CB-35b (#2070), the lead's R2: the new document starts from the
    /// retired one's reader row, as a tab's does
    /// (<see cref="BaseDocumentFor"/>'s seedRow), and the lead's ruling (i):
    /// with the row comes the reader's column, set before the dock shows the
    /// new document. Codex round 1: the rename from <paramref name="source"/> to
    /// <paramref name="destination"/> moves the row's path too when it covers the row's note
    /// (<see cref="MovedReaderRow"/>). The merge judge's reviews of #2174: another session's
    /// rename (<see cref="BaseRetargetOrigin.ChangeFeed"/>) carries the retired document's own
    /// moves and its kept row caught up through them (<see cref="CarriedReaderRow"/>), with the
    /// reader's column, and never records the feed's own pair.</summary>
    internal void RedockBaseFileSilently(string path, string source, string destination, BaseRetargetOrigin origin)
    {
        if (BasesDockTarget is not { Kind: BasesDockTargetKind.File } target)
        {
            return;
        }
        // Codex round 1 on NVDA route 7D: the rows the retired document shows, which the dock keeps
        // showing until the new document's rows arrive, bound the moves it keeps.
        // The merge judge's reviews of #2174: another session's rename through the change feed
        // carries the retired document's own moves and its kept row caught up through them
        // (CarriedReaderRow), never the feed's own pair.
        bool seeded = origin == BaseRetargetOrigin.OwnRename;
        IReadOnlyList<string> shownBefore = BasesDockDocument is { } retired ? RowPathsShown(retired) : [];
        MovedRow seed = seeded && BasesDockDocument is { } dockDocument
            ? MovedReaderRow(
                dockDocument.SelectedRow,
                dockDocument.SelectedRowSeq,
                dockDocument.Moves,
                dockDocument.LastMoveSeq,
                dockDocument.QueryGeneration,
                shownBefore,
                source,
                destination,
                seed: true)
            : BasesDockDocument is { } feedRetired
                ? CarriedReaderRow(feedRetired)
                : new MovedRow(null, 0, [], 0);
        (string Header, int Index)? readersColumn = BasesDockDocument?.ReadersColumn;
        ClearBasesDockDocuments();
        BasesDockTarget = target with
        {
            Key = path,
            Name = System.IO.Path.GetFileNameWithoutExtension(path),
        };
        var fileDocument = new BaseDocumentViewModel(
            _session, path, _announce,
            synchronousForTests: !_startInteractionBackgroundWork)
        {
            ThisPath = BasesDockActiveNotePath(),
        };
        // The red team's round 6 m-1: the seeded moves are numbered again for this document, and
        // the seeded row is current through all of them.
        fileDocument.SeedFromRename(seed.Row, [.. seed.Moves.Select(move => (move.Source, move.Destination))]);
        fileDocument.ReadersColumn = readersColumn;
        fileDocument.RowPathsBeforeTheMoves = shownBefore;
        fileDocument.MembershipChanged += OnBaseMembershipChanged;
        BasesDockDocument = fileDocument;
        fileDocument.Load();
    }

    private void ClearBasesDockDocuments()
    {
        _dockFollowTimer?.Stop();
        if (BasesDockDocument is { } retiredDocument)
        {
            retiredDocument.Shutdown();
            TrackRetiredBasesWork(retiredDocument.WhenHandleClosed());
            BasesDockDocument = null;
        }
        if (BasesDockDashboard is { } retiredDashboard)
        {
            retiredDashboard.Shutdown();
            TrackRetiredBasesWork(retiredDashboard.WhenWorkDrained());
            BasesDockDashboard = null;
        }
    }

    private string? BasesDockActiveNotePath() =>
        ActiveGroup.ActiveTab is { IsMarkdown: true } tab ? tab.Path : null;

    /// <summary>Active-note change → 500 ms debounce → re-execute the
    /// dock with the new this_path (the mac cadence). Synchronous test
    /// mode follows inline so the facts are deterministic.</summary>
    internal void BasesDockFollowActiveNote()
    {
        if (BasesDockDocument is null && BasesDockDashboard is null)
        {
            return;
        }
        if (!_startInteractionBackgroundWork)
        {
            BasesDockFollowBody();
            return;
        }
        _dockFollowTimer?.Stop();
        _dockFollowTimer ??= new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        // Idempotent re-subscribe: detach BEFORE attach (four red-team
        // reports flagged the previous +=/-=/+= ordering, which netted
        // one extra handler per call).
        _dockFollowTimer.Tick -= DockFollowTick;
        _dockFollowTimer.Tick += DockFollowTick;
        _dockFollowTimer.Start();
    }

    private void DockFollowTick(object? sender, EventArgs e)
    {
        _dockFollowTimer?.Stop();
        BasesDockFollowBody();
    }

    private void BasesDockFollowBody()
    {
        string? thisPath = BasesDockActiveNotePath();
        bool followed = false;
        if (BasesDockDocument is { } document
            && !string.Equals(document.ThisPath, thisPath, StringComparison.Ordinal))
        {
            document.ThisPath = thisPath;
            document.Refresh();
            followed = true;
        }
        // The docked DASHBOARD follows too (contract C12; codex round
        // 5): its sections execute `this`-relative saved queries.
        if (BasesDockDashboard is { } dashboard
            && !string.Equals(dashboard.ThisPath, thisPath, StringComparison.Ordinal))
        {
            dashboard.ThisPath = thisPath;
            dashboard.Load();
            followed = true;
        }
        // Spoken only when the dock actually followed to a NOTE and
        // the pane holding it is visible (red team round 2: switching
        // note ↔ base tabs announced every time, even with the pane
        // collapsed — §2.6 unsolicited content on tab switching).
        if (followed && thisPath is not null && IsRightPaneVisible)
        {
            _announce(new A11yEvent.BasesDockUpdatedForNote());
        }
    }

    /// <summary>
    /// ONE attach funnel for every site that gives a tab its item.
    /// The SEVEN call sites, by their enclosing methods:
    /// <c>ReplaceTabItem</c> (the in-place replace of the current or transient tab),
    /// <c>AddTab</c>, <c>DuplicateActiveTab</c>, <c>RestoreNode</c>,
    /// <c>ReloadOpenTabFromDisk</c> (the unadmitted history reload) and
    /// <c>ReloadOpenTabFromDiskAdmitted</c> (the admitted restore's, WB-2) and
    /// <c>ReseatMissingTabs</c> (a missing tab's base or board found again under its stored
    /// spelling: a base seeded with the retired document's row and column, plan 47 CB-35b, and a
    /// board with the retired board's selection, marks and projection, plan 47 CB-46 46-21b).
    /// </summary>
    /// <remarks>
    /// The W4-6 lesson was that two sweeps missed sites — the duplicate
    /// site's target-typed <c>new</c> hid from the first, the replace
    /// arm from the second — and this comment then listed FOUR of the
    /// five for the whole of W4-6/W4-7 (W6-1 controller ruling). A
    /// comment one site behind is the same failure in slower motion, so
    /// the list is no longer trusted: <c>CanvasAnnouncerCensus</c>'s
    /// <c>TheAttachFunnelDocCommentNamesEveryCallSite</c> derives the
    /// call sites from the source and asserts this enumeration equals
    /// them in both directions.
    /// </remarks>
    /// <param name="load">False (W7-7 PR 7, codex PR 7 round 5 fix 3; the
    /// rescan's re-seat through <c>ReplaceTabItem</c> alone): a board or
    /// file-backed base the registry does not hold is constructed without
    /// its load — its caller loads it.</param>
    /// <param name="canvasSeed">The re-seat's too: a board constructed here
    /// starts from the retired board's selection, marks and projection (the
    /// CD-32 retarget's seed).</param>
    /// <param name="baseSeed">The re-seat's too: a file-backed base
    /// constructed here starts from the retired document's reader row.</param>
    /// <param name="baseColumnSeed">Plan 47 CB-35b (#2070), the lead's ruling
    /// on R4-1: and from its record of the reader's column, set with the row
    /// (<see cref="BaseDocumentFor"/>'s seedColumn).</param>
    private void AttachTabDocumentsIfNeeded(
        WorkspaceTabViewModel tab,
        bool load = true,
        SlateWindows.Canvas.CanvasSelection? canvasSeed = null,
        BasesRow? baseSeed = null,
        (string Header, int Index)? baseColumnSeed = null)
    {
        if (tab.IsBase)
        {
            tab.AttachBaseDocument(BaseDocumentFor(tab.Path, load, baseSeed, baseColumnSeed));
        }
        else if (tab.IsSavedQueryTab && tab.Item.Id is { Length: > 0 } id)
        {
            tab.AttachBaseDocument(
                BaseDocumentForSavedQuery(id, tab.Item.Name ?? "Saved query"));
        }
        else if (tab.IsDashboardTab && tab.Item.Id is { Length: > 0 } dashboardId)
        {
            tab.AttachDashboard(
                DashboardFor(dashboardId, tab.Item.Name ?? "Dashboard"));
        }
        else if (tab.IsCanvas)
        {
            tab.AttachCanvasDocument(CanvasDocumentFor(tab.Path, seedSelection: canvasSeed, load: load));
        }
        else if (tab.IsGraph)
        {
            // W6-2 PR A (contract A-1): seat only; rule L starts the load.
            AttachGraphDocumentTo(tab);
        }
    }

    /// <summary>The queries-leaf state (the mac BaseQueriesState twin):
    /// saved queries, base files, dashboards, and the pinned ids
    /// (app-level, persisted). Refreshed on leaf reveal and after every
    /// mutating action; failure announces BasesQueriesRefreshFailed and
    /// keeps the previous lists.</summary>
    public System.Collections.ObjectModel.ObservableCollection<SavedQuerySummary>
        SavedQueries
    { get; } = [];

    public System.Collections.ObjectModel.ObservableCollection<BaseFileSummary>
        BaseFiles
    { get; } = [];

    public System.Collections.ObjectModel.ObservableCollection<DashboardSummary>
        Dashboards
    { get; } = [];

    private readonly HashSet<string> _pinnedSavedQueryIds = new(StringComparer.Ordinal);
    private int _queriesRefreshGeneration;

    internal IReadOnlyCollection<string> PinnedSavedQueryIdsForTests => _pinnedSavedQueryIds;

    internal void RefreshBaseQueries() => StartBaseQueriesRefresh(speakFailure: true);

    /// <summary>Plan 47 CB-46 (#1955, round 3's speech finding): the
    /// refresh of the vault-event arm, which is silent (INV-4): a failed
    /// read is dropped with nothing said, and the lists stay as they
    /// were.</summary>
    private void RefreshBaseQueriesSilently() => StartBaseQueriesRefresh(speakFailure: false);

    private void StartBaseQueriesRefresh(bool speakFailure)
    {
        BaseQueriesRefreshCountForTests++;
        if (_workspaceDisposed)
        {
            return;
        }
        int generation = Interlocked.Increment(ref _queriesRefreshGeneration);
        if (!_startInteractionBackgroundWork)
        {
            RefreshBaseQueriesBody(generation, speakFailure);
            return;
        }
        // TRACKED into the bounded teardown drain (codex round 6): the
        // three registry reads must not race the session disposal.
        TrackRetiredBasesWork(Task.Run(() => RefreshBaseQueriesBody(generation, speakFailure)));
    }

    /// <summary>Runs ahead of the registry reads; a fact makes it throw, as
    /// an unreadable registry does.</summary>
    internal Action? QueriesRefreshReadForTests { get; set; }

    /// <summary>The Queries leaf's three registry lists as one read gave
    /// them.</summary>
    private readonly record struct QueriesRegistry(
        SavedQuerySummary[] SavedQueries,
        BaseFileSummary[] BaseFiles,
        DashboardSummary[] Dashboards);

    /// <summary>Reads the Queries leaf's three registry lists.</summary>
    private QueriesRegistry ReadQueriesRegistry()
    {
        QueriesRefreshReadForTests?.Invoke();
        return new QueriesRegistry(_session.ListSavedQueries(), _session.BasesList(), _session.ListDashboards());
    }

    /// <summary>Plan 47 CB-46 (#1955, red team F3): the rescan's refresh of
    /// the Queries leaf's lists, one of its Bases step's counted operations.
    /// It reads on a worker (inline with background work off), then
    /// publishes on the dispatcher as every refresh does, and the returned
    /// task ends after the publication. A read that fails faults the task,
    /// so the run counts it as an error in its one sentence and retries the
    /// step; the lists stay as they were and nothing else is said: the
    /// leaf's own failure line belongs to a refresh the reader asked
    /// for.</summary>
    /// <remarks>Opus pass D6: a read that fails while the Queries leaf is
    /// hidden ends the task without a fault, so the run neither counts nor
    /// retries it, and the leaf reads its lists again when it is shown. The
    /// lists are still read while the leaf is hidden: the spoken names of a
    /// saved query or a dashboard fall back to them when the registry is
    /// unreadable (SavedQuerySpokenName, DashboardSpokenName). The refresh
    /// is no reload kind of its own (it bypasses RunKindReload): a new kind
    /// would change the recovery set's kinds a no-change Refresh records,
    /// and the step's own "bases" reload already carries the publication
    /// seam around it.</remarks>
    internal async Task RefreshBaseQueriesForRescanAsync(CancellationToken cancellation)
    {
        BaseQueriesRefreshCountForTests++;
        if (_workspaceDisposed)
        {
            return;
        }

        int generation = Interlocked.Increment(ref _queriesRefreshGeneration);
        QueriesRegistry registry = default;
        Exception? unread = null;
        if (_startInteractionBackgroundWork)
        {
            // Tracked, as the leaf's own read is: the three reads must not
            // race the session's disposal. The drain tracks the read's end,
            // which never faults, as every tracked body is; the fault is
            // this task's, for the run to count.
            Task<QueriesRegistry> read = Task.Run(() => ReadQueriesRegistry(), cancellation);
            TrackRetiredBasesWork(read.ContinueWith(
                static _ => { },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default));
            try
            {
                registry = await read;
            }
            catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
            {
                unread = failure;
            }
        }
        else
        {
            try
            {
                registry = ReadQueriesRegistry();
            }
            catch (Exception failure) when (failure is VaultException or ObjectDisposedException)
            {
                unread = failure;
            }
        }

        if (unread is not null)
        {
            bool shown = false;
            await RunOnDispatcherAsync(() => shown = string.Equals(ActiveLeaf.Id, "queries", StringComparison.Ordinal));
            if (shown)
            {
                throw unread;
            }

            return;
        }

        cancellation.ThrowIfCancellationRequested();
        await RunOnDispatcherAsync(() => PublishQueriesRegistry(
            generation, registry.SavedQueries, registry.BaseFiles, registry.Dashboards));
    }

    private void RefreshBaseQueriesBody(int generation, bool speakFailure)
    {
        SavedQuerySummary[] savedQueries;
        BaseFileSummary[] baseFiles;
        DashboardSummary[] dashboards;
        try
        {
            (savedQueries, baseFiles, dashboards) = ReadQueriesRegistry();
        }
        catch (Exception failure) when (failure
            is VaultException or ObjectDisposedException)
        {
            if (!speakFailure)
            {
                return;
            }

            RunOnDispatcher(() =>
            {
                // Same generation gate as success: a stale failure
                // must not speak after a newer refresh landed — nor
                // into a disposed workspace (codex round 6) — nor after
                // the reader has moved on from the Queries leaf (W7-7 PR
                // 4b, AR-59: the rail's arrows reveal each leaf they pass,
                // and a refresh failing behind them spoke over the next).
                if (!_workspaceDisposed
                    && failure is VaultException vaultFailure
                    && Volatile.Read(ref _queriesRefreshGeneration) == generation
                    && string.Equals(ActiveLeaf.Id, "queries", StringComparison.Ordinal))
                {
                    _announce(new A11yEvent.BasesQueriesRefreshFailed(
                        BasePhrase.ErrorDetail(vaultFailure)));
                }
            });
            return;
        }
        RunOnDispatcher(() => PublishQueriesRegistry(generation, savedQueries, baseFiles, dashboards));
    }

    /// <summary>Publishes one registry read into the Queries leaf's three
    /// lists, on the dispatcher, unless a newer refresh was started or the
    /// workspace is gone.</summary>
    /// <remarks>Plan 47 CB-46 (#1955, red team F2): a list is rebuilt
    /// (Clear and Add) only when its listing changed. The rebuild replaces
    /// every row, the one under the keys too, which the screen reader hears
    /// as a focus change, so a list the read leaves unchanged keeps every
    /// row the same element. A base file's listing is its path and its
    /// name, the two fields the window reads (the row shows the path; open,
    /// dock and the re-seat read the path and name), so a change to its
    /// views, warnings, state or index time rebuilds nothing. The
    /// republish events are raised around every publication, so the window's
    /// re-seat runs whichever lists were rebuilt.</remarks>
    private void PublishQueriesRegistry(
        int generation,
        SavedQuerySummary[] savedQueries,
        BaseFileSummary[] baseFiles,
        DashboardSummary[] dashboards)
    {
        if (_workspaceDisposed
            || Volatile.Read(ref _queriesRefreshGeneration) != generation)
        {
            return;
        }

        // The list's order, which the spoken-name authority composes
        // over too (SavedQueriesInListOrder).
        Dictionary<string, SavedQuerySummary> savedById = savedQueries.ToDictionary(s => s.Id, StringComparer.Ordinal);
        SavedQuerySummary[] savedListed =
        [
            .. SavedQueriesInListOrder(savedQueries.Select(s => (s.Id, s.Name)))
                .Select(entry => savedById[entry.Id]),
        ];
        BaseFileSummary[] filesListed = [.. baseFiles.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];
        Dictionary<string, DashboardSummary> dashboardById = dashboards.ToDictionary(d => d.Id, StringComparer.Ordinal);
        DashboardSummary[] dashboardsListed =
        [
            .. DashboardsInListOrder(dashboards.Select(d => (d.Id, d.Name)))
                .Select(entry => dashboardById[entry.Id]),
        ];
        // W7-7 PR 4 (#1247, R-5; the completeness sweep's G5): the view
        // re-seats its selection by identity in THIS dispatcher
        // operation, before WPF re-evaluates a focused element the
        // rebuild disabled (every action button follows the selection)
        // or removed (a row).
        BaseQueriesRepublishing?.Invoke();
        // Plan 47 CB-17b (red team F4): the end is said whatever happens between, so
        // the window's flag, which holds the three action groups on through the
        // rebuild, always falls.
        // Each list is rebuilt here, by its own name, so the focus
        // integrity census keys each rebuild to its list.
        try
        {
            if (!SavedQueries.SequenceEqual(savedListed))
            {
                SavedQueries.Clear();
                foreach (SavedQuerySummary summary in savedListed)
                {
                    SavedQueries.Add(summary);
                }
            }

            if (!BaseFiles.SequenceEqual(filesListed, BaseFileListing.Comparer))
            {
                BaseFiles.Clear();
                foreach (BaseFileSummary file in filesListed)
                {
                    BaseFiles.Add(file);
                }
            }

            if (!Dashboards.SequenceEqual(dashboardsListed))
            {
                Dashboards.Clear();
                foreach (DashboardSummary dashboard in dashboardsListed)
                {
                    Dashboards.Add(dashboard);
                }
            }
        }
        finally
        {
            // Pins prune to live ids (the mac rule), before the end is
            // said and whether or not a rebuild threw.
            _pinnedSavedQueryIds.RemoveWhere(id => !savedById.ContainsKey(id));
            BaseQueriesRepublished?.Invoke();
        }
    }

    /// <summary>A base file's listing in the Queries leaf: the two fields of
    /// its summary the window reads, its path and its name.</summary>
    private sealed class BaseFileListing : IEqualityComparer<BaseFileSummary>
    {
        internal static BaseFileListing Comparer { get; } = new();

        public bool Equals(BaseFileSummary? x, BaseFileSummary? y) =>
            x is null || y is null
                ? ReferenceEquals(x, y)
                : string.Equals(x.Path, y.Path, StringComparison.Ordinal)
                    && string.Equals(x.Name, y.Name, StringComparison.Ordinal);

        public int GetHashCode(BaseFileSummary obj) => StringComparer.Ordinal.GetHashCode(obj.Path);
    }

    /// <summary>W7-7 PR 4 (#1247; G5): raised on the dispatcher just before
    /// a registry read is published into the Queries leaf's three lists,
    /// each rebuilt (Clear + Add) when its listing changed, in the same
    /// dispatcher operation as <see cref="BaseQueriesRepublished"/>.</summary>
    internal event Action? BaseQueriesRepublishing;

    /// <summary>Raised on the dispatcher just after a registry read is
    /// published, in the publication's own dispatcher operation.</summary>
    internal event Action? BaseQueriesRepublished;

    internal void ToggleSavedQueryPin(string id)
    {
        if (!_pinnedSavedQueryIds.Remove(id))
        {
            _pinnedSavedQueryIds.Add(id);
        }
        RefreshBaseQueries();
    }

    internal void RunSavedQuery(string id)
    {
        SavedQuerySummary? summary = SavedQueries.FirstOrDefault(s =>
            string.Equals(s.Id, id, StringComparison.Ordinal));
        if (summary is null)
        {
            _announce(new A11yEvent.BasesSavedQueryMissing());
            return;
        }
        OpenItem(
            new WorkspaceItemState(
                WorkspaceItemKind.SavedQuery, string.Empty, summary.Id, summary.Name),
            WorkspaceOpenTarget.NewTab);
    }

    /// <summary>Renames the saved query <paramref name="id"/> to <paramref name="name"/>, and
    /// says what came of it.</summary>
    /// <returns>True when a change running refused it: the busy sentence was said and nothing
    /// changed, so the window keeps the rename as the reader left it. False otherwise: the
    /// rename was made, or an empty name or a failed rename was said.</returns>
    internal bool RenameSavedQuery(string id, string name)
    {
        // Plan 47 CB-46, 46-51b (#2190): said and refused during a change.
        if (SaidWaitForAStructuralChange())
        {
            return true;
        }

        string trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            _announce(new A11yEvent.BasesSavedQueryRenameNameNeeded());
            return false;
        }
        try
        {
            _session.RenameSavedQuery(id, trimmed);
        }
        catch (VaultException failure)
        {
            _announce(new A11yEvent.BasesSavedQueryRenameFailed(BasePhrase.ErrorDetail(failure)));
            return false;
        }
        // As the Saved queries list will name it (#1301, AR-56).
        _announce(new A11yEvent.BasesSavedQueryRenamed(SavedQuerySpokenName(id, trimmed)));
        // Live surfaces retitle with the registry (red team round 1):
        // open saved-query tabs, their shared document, and the dock.
        foreach (WorkspaceTabViewModel tab in Groups
            .SelectMany(group => group.Tabs)
            .Where(candidate => candidate.IsSavedQueryTab
                && string.Equals(candidate.Item.Id, id, StringComparison.Ordinal)))
        {
            tab.RetargetName(trimmed);
        }
        if (_baseDocuments.TryGetValue(
            "query:" + id, out BaseDocumentViewModel? renamedDocument))
        {
            renamedDocument.UpdateSavedQueryName(trimmed);
        }
        if (BasesDockDocument is { } dockDocument
            && string.Equals(dockDocument.SavedQueryId, id, StringComparison.Ordinal))
        {
            dockDocument.UpdateSavedQueryName(trimmed);
        }
        if (BasesDockTarget is { Kind: BasesDockTargetKind.SavedQuery } dockTarget
            && string.Equals(dockTarget.Key, id, StringComparison.Ordinal))
        {
            BasesDockTarget = dockTarget with { Name = trimmed };
        }
        // Dashboard sections carry the query's NAME (codex round 1) —
        // only the reload shows the new one. The query body did not
        // change, so direct documents keep their handles.
        RefreshSavedQueryDependents(id, deleted: false, reloadQueryDocuments: false);
        RefreshBaseQueries();
        return false;
    }

    internal void DeleteSavedQuery(string id)
    {
        // Plan 47 CB-46, 46-51b (#2190): said and refused during a change.
        if (SaidWaitForAStructuralChange())
        {
            return;
        }

        try
        {
            _session.DeleteSavedQuery(id);
        }
        catch (VaultException failure)
        {
            _announce(new A11yEvent.BasesSavedQueryDeleteFailed(BasePhrase.ErrorDetail(failure)));
            return;
        }
        _pinnedSavedQueryIds.Remove(id);
        // Close open tabs on the deleted query (the mac rule).
        foreach (WorkspaceGroupViewModel group in Groups)
        {
            foreach (WorkspaceTabViewModel tab in group.Tabs.Where(t =>
                t.Item.Kind == WorkspaceItemKind.SavedQuery
                && string.Equals(t.Item.Id, id, StringComparison.Ordinal)).ToList())
            {
                CloseTab(tab);
            }
        }
        // A deleted query must not stay docked-and-executing, and its
        // dashboard sections must show the Missing posture now, not
        // at the next unrelated event (codex round 1).
        RefreshSavedQueryDependents(id, deleted: true, reloadQueryDocuments: false);
        _announce(new A11yEvent.BasesSavedQueryDeleted());
        RefreshBaseQueries();
    }

    internal void ExportSavedQueryAsBase(string id, string path)
    {
        // Plan 47 CB-46, 46-51b (#2190): said and refused during a change.
        if (SaidWaitForAStructuralChange())
        {
            return;
        }

        string trimmed = path.Trim();
        if (trimmed.Length == 0)
        {
            _announce(new A11yEvent.BasesSavedQueryExportPathNeeded());
            return;
        }
        if (System.IO.Path.IsPathRooted(trimmed)
            || trimmed.Split('/', '\\').Any(segment =>
                string.Equals(segment, "..", StringComparison.Ordinal)))
        {
            // C12's canonical out-of-vault refusal (red team round 1:
            // the raw absolute path fell through to core's InvalidPath
            // and announced the generic export failure instead). The
            // SEGMENT test catches mid-path traversal without falsely
            // refusing names that merely start with dots (round 2).
            _announce(new A11yEvent.BasesPathOutsideVault());
            return;
        }
        LandedWrite landed;
        try
        {
            // Plan 47 CB-46 (#1955): an export that landed and was not
            // indexed is an export, and its caveat follows its line.
            landed = WriteLanded(trimmed, () =>
            {
                _session.ExportSavedQueryAsBase(id, trimmed);
                return null;
            });
        }
        catch (VaultException failure)
        {
            _announce(new A11yEvent.BasesSavedQueryExportFailed(BasePhrase.ErrorDetail(failure)));
            return;
        }
        AdmittedPublication.RunEvery(
            () => _announce(new A11yEvent.BasesSavedQueryExported(trimmed)),
            () =>
            {
                if (landed.Unindexed is { } caveat)
                {
                    _announce(caveat);
                }
            },
            RefreshBaseQueries);
    }

    private void InstallBaseDocumentSeams(BaseDocumentViewModel document)
    {
        document.ApplyPropertyEdit = (row, column, value) =>
            BasesApplyPropertyEdit(document, row, column, value);
        document.DefinitionSelfSaved = ExpectSelfBaseWriteEcho;
        // Command admission follows document STATE (C13): a load
        // finishing or failing must re-enable/disable the Base menu
        // without waiting for a tab switch (codex round 2).
        document.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName is nameof(BaseDocumentViewModel.State)
                or nameof(BaseDocumentViewModel.DefinitionEditingDisabledReason))
            {
                RaiseBasesCommandStates();
            }
        };
        document.MembershipChanged += OnBaseMembershipChanged;
        document.OpenRowFromSurface = row => BasesOpenRow(document, row);
        document.CopyLinkFromSurface = row =>
            ((RelayCommand)BasesCopyLinkCommand).Execute(RowOverride(document, row));
        document.ShowBacklinksFromSurface = row =>
            ShowBacklinksFor(row.FilePath, () => document.AnnounceEvent(new A11yEvent.BasesBacklinksFor(
                DisplayNameWithoutExtension(row.FilePath))));
        // W6-2 PR B2 (B2-5): the seam and the action's core title.
        document.ShowConnectionsFromSurface = (source, row) => _ = BasesShowConnectionsFor(source, document, row);
        // WB-14 (#1397): the failed state's Edit, addressed to its tab.
        document.EditDefinitionFromSurface = source => _ = BasesEditDefinitionFor(source, document);
        document.ShowConnectionsTitle = Connections.ActionTitle(GraphRowAction.ShowConnections);
    }

    private static object RowOverride(BaseDocumentViewModel document, BasesRow row)
    {
        document.SelectedRow = row;
        return row;
    }

    private void OnBaseMembershipChanged(int funnelId, string audioSummary)
    {
        // Deduped on the SUMMARY text within one funnel pass (the mac
        // rendered-text dedup): two surfaces over the same source must
        // not speak the same update twice.
        if (funnelId != _basesWriteFunnelId
            || !_basesFunnelAnnouncedSummaries.Add(audioSummary))
        {
            return;
        }
        _announce(new A11yEvent.BasesRefreshUpdated(audioSummary));
    }

    private void BasesApplyPropertyEdit(
        BaseDocumentViewModel document,
        BasesRow row,
        BasesColumn column,
        PropertyValue? value)
    {
        // Defence in depth (the mac funnel re-checks too): the surface
        // already refused read-only cells, but every route into a
        // write re-verifies at dispatch (contract C13's backstop).
        if (_workspaceDisposed)
        {
            return;
        }
        if (BaseCellEditPolicy.PropertyKey(column) is not { } key)
        {
            _announce(BaseCellEditPolicy.ReadOnlyEvent(column));
            return;
        }
        WorkspaceTabViewModel? tab = Groups
            .SelectMany(group => group.Tabs)
            .FirstOrDefault(candidate =>
                candidate.IsMarkdown
                && string.Equals(candidate.Path, row.FilePath, StringComparison.Ordinal));
        if (tab is { IsDirty: true })
        {
            // D-14: the Windows tab model promises the unsaved buffer
            // is never clobbered — one sentence, the W4-4 site.
            AnnounceDirtyTabPropertyRefusal(tab);
            return;
        }
        if (tab is not null)
        {
            if (tab.IsExternallyStale)
            {
                // The W4-4 stale gate (red team round 1: without it a
                // Bases write raced straight into the CAS and surfaced
                // a raw conflict message instead of the family's
                // refusal). The Bases surface has no per-row draft to
                // retry with — the user refreshes and re-edits.
                _announce(new A11yEvent.PropertyEditConflict(
                    System.IO.Path.GetFileName(tab.Path)));
                return;
            }
            if (!TryAcquirePropertyWriteLease(row.FilePath))
            {
                AnnounceWriteInFlightRefusal();
                return;
            }
            // #1657: the cell write joins the note's save chain, as the
            // properties header's writes do (WB-2, #1325): it never writes
            // beside a save admitted before it, and a save requested after
            // it waits for its publication. The note-scoped lease brackets
            // the whole operation (one write per path at a time, any
            // origin).
            string path = row.FilePath;
            (WorkspaceTabViewModel Tab, int Identity)[] requestTabs = TabsShowing(path);
            AdmitPropertyWrite(
                path,
                () => BasesCellWriteAdmitted(document, row, column, key, value, requestTabs),
                () => ReleasePropertyWriteLease(path));
            return;
        }
        // Tabless: direct write, no expected hash (mac parity), but
        // under the same note-scoped lease — two rapid cell edits on
        // one note must serialize, not race last-writer-wins (red
        // team round 1). Plan 47 CB-9a (#1889): the write joins the
        // note's save chain too, as the open-note route does: it never
        // writes beside a save or an operation admitted before it, and
        // a save asked for after it waits for its publication. The
        // lease is held from here to the operation's end.
        if (!TryAcquirePropertyWriteLease(row.FilePath))
        {
            AnnounceWriteInFlightRefusal();
            return;
        }
        string tabless = row.FilePath;
        AdmitPropertyWrite(
            tabless,
            () => BasesTablessWriteAdmitted(document, row, column, key, value),
            () => ReleasePropertyWriteLease(tabless));
    }

    /// <summary>The tabs on <paramref name="path"/>, each with the document
    /// it shows now.</summary>
    private (WorkspaceTabViewModel Tab, int Identity)[] TabsShowing(string path) => [.. Groups
        .SelectMany(group => group.Tabs)
        .Where(candidate => string.Equals(candidate.Path, path, StringComparison.Ordinal))
        .Select(candidate => (candidate, candidate.ItemIdentity))];

    /// <summary>Plan 47 CB-9a (#1889): the admitted cell write on a note that
    /// had no tab when the edit was asked, run once every save and operation
    /// admitted for the note before it has ended. The route is decided again
    /// here. A Markdown tab on the note by now takes the open-note route's
    /// gates on that tab (<see cref="BasesCellWriteAdmitted"/>): a tabless
    /// request named a path and never a document, so the tab's own identity
    /// at this turn is the one it is handed. Still no tab: the write runs on
    /// its worker, tracked by the save coordinator, so teardown joins it
    /// before the session goes. The operation ends with the write's
    /// publication; every exit releases the lease.</summary>
    private Task BasesTablessWriteAdmitted(
        BaseDocumentViewModel document,
        BasesRow row,
        BasesColumn column,
        string key,
        PropertyValue? value)
    {
        string path = row.FilePath;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (_workspaceDisposed || _saves.IsClosed)
            {
                ReleasePropertyWriteLease(path);
                done.TrySetResult();
                return done.Task;
            }
            if (Groups.SelectMany(group => group.Tabs).Any(candidate =>
                candidate.IsMarkdown && string.Equals(candidate.Path, path, StringComparison.Ordinal)))
            {
                return BasesCellWriteAdmitted(document, row, column, key, value, TabsShowing(path));
            }
            Action? hook = BasesTablessWriteHookForTests;
            if (!_startInteractionBackgroundWork)
            {
                BasesTablessWriteBody(document, row, column, key, value, hook, done);
                return done.Task;
            }
            Task worker = Task.Run(() => BasesTablessWriteBody(document, row, column, key, value, hook, done));
            _saves.TrackWorker(worker);
            // The bounded drain as well: a base document's own teardown
            // waits this write's session touch out (codex round 5).
            TrackRetiredBasesWork(worker);
            // The worker faulted outside the body's catch, so no publication
            // was posted: the write still fails aloud, the lease goes, and
            // the operation ends carrying the fault.
            EndCellWriteIfTheWorkerFaults(worker, path, done);
        }
        catch (Exception exception)
        {
            ReleasePropertyWriteLease(path);
            _ = done.TrySetException(exception);
        }
        return done.Task;
    }

    /// <summary>The backstop of a cell write's worker, for either route. When
    /// the worker's task faults, its body posted no completion. On the save
    /// dispatcher, and only while the operation has not ended, the lease is
    /// released once, the write fails aloud with the existing sentence (in a
    /// try, so an announcer that throws changes nothing), and the operation
    /// ends carrying the fault.</summary>
    private void EndCellWriteIfTheWorkerFaults(Task worker, string path, TaskCompletionSource done) =>
        _ = worker.ContinueWith(
            faulted =>
            {
                Exception fault = faulted.Exception!.GetBaseException();
                RunOnSaveDispatcher(() =>
                {
                    if (done.Task.IsCompleted)
                    {
                        return;
                    }
                    EndTablessWrite(
                        path,
                        done,
                        () =>
                        {
                            if (!_workspaceDisposed)
                            {
                                _announce(new A11yEvent.BasesCellEditFailed(BasePhrase.ErrorDetail(fault)));
                            }
                        },
                        fault);
                });
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);

    /// <summary>The end of a tabless cell write, on the dispatcher: the
    /// lease is released where it was acquired, before anything is spoken,
    /// and the operation ends whether or not <paramref name="publish"/>
    /// throws.</summary>
    private void EndTablessWrite(string path, TaskCompletionSource done, Action publish, Exception? fault = null)
    {
        ReleasePropertyWriteLease(path);
        try
        {
            publish();
        }
        catch (Exception exception)
        {
            _ = done.TrySetException(exception);
            return;
        }
        if (fault is null)
        {
            _ = done.TrySetResult();
        }
        else
        {
            _ = done.TrySetException(fault);
        }
    }

    /// <summary>#1657: the admitted cell write on an open note, run once
    /// every save admitted before it has published. It re-checks the dirty
    /// and stale gates then, and takes its CAS token from the tab's saved
    /// hash, which the save it waited for has published (the W4-4 seam:
    /// CAS and rebaseline live in the tab; the completion routes into the
    /// one funnel). It writes only through a tab that was on the note when
    /// the edit was asked and still shows the document it showed then
    /// (<paramref name="requestTabs"/>: the tab and its
    /// <see cref="WorkspaceTabViewModel.ItemIdentity"/>). Without one, the
    /// note the edit was made on can't be told from another at its path (a
    /// note renamed away and replaced there, even byte for byte; a
    /// replacement reopened in a tab: codex rounds 2 to 5), so the write
    /// refuses and writes nothing. The operation ends with the write's
    /// completion, or with the refusal.</summary>
    private Task BasesCellWriteAdmitted(
        BaseDocumentViewModel document,
        BasesRow row,
        BasesColumn column,
        string key,
        PropertyValue? value,
        IReadOnlyCollection<(WorkspaceTabViewModel Tab, int Identity)> requestTabs)
    {
        string path = row.FilePath;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void EndUnwritten(A11yEvent? spoken)
        {
            ReleasePropertyWriteLease(path);
            if (spoken is not null)
            {
                _announce(spoken);
            }
            done.TrySetResult();
        }
        try
        {
            if (_workspaceDisposed || _saves.IsClosed)
            {
                EndUnwritten(null);
                return done.Task;
            }
            string fileName = System.IO.Path.GetFileName(path);
            if (FindTabForPath(path) is not { IsMarkdown: true } tab)
            {
                EndUnwritten(new A11yEvent.BasesCellEditFailed(
                    $"{fileName} closed before the edit was written. Edit the cell again."));
                return done.Task;
            }
            if (!requestTabs.Contains((tab, tab.ItemIdentity)))
            {
                EndUnwritten(new A11yEvent.PropertyEditConflict(fileName));
                return done.Task;
            }
            if (tab.IsDirty)
            {
                ReleasePropertyWriteLease(path);
                AnnounceDirtyTabPropertyRefusal(tab);
                done.TrySetResult();
                return done.Task;
            }
            if (tab.IsExternallyStale)
            {
                EndUnwritten(new A11yEvent.PropertyEditConflict(fileName));
                return done.Task;
            }
            // Plan 47 CB-46 (#1955): a write that landed and was not indexed
            // still fails the tab's write, which then ends its task-index
            // repair lease as a pending repair; the hash core wrote and its
            // caveat are noted here first, on the worker, and the cell is
            // published as written.
            LandedWrite? landed = null;
            Task worker = tab.WriteProperty(
                tab.SavedContentHash,
                NotingLandedWrite(
                    path,
                    expectedHash => value is null
                        ? _session.DeleteProperty(path, key, expectedHash)
                        : _session.SetProperty(path, key, value, expectedHash),
                    noted => landed = noted),
                WithLeaseRelease(path, EndingWith(
                    (report, failure, _postFailureDiskHash) =>
                    {
                        if (failure is not null && landed is null)
                        {
                            _announce(new A11yEvent.BasesCellEditFailed(BasePhrase.ErrorDetail(failure)));
                            return;
                        }
                        string? written = report?.NewContentHash ?? landed?.NewContentHash;
                        // Both steps are attempted (plan 47 CB-9a; codex
                        // round 1): the sentence a tab dirty by now is
                        // told may throw, and the base's refresh, which
                        // carries the cell's own sentence, still runs.
                        AdmittedPublication.RunEvery(
                            () =>
                            {
                                if (written is not null)
                                {
                                    _ = tab.RebaselineAfterPropertyWrite(written, _announce);
                                }
                            },
                            () => CompleteBasesWrite(document, row, column, value, landed?.Unindexed));
                    },
                    done)));
            _saves.TrackWorker(worker);
            // The backstop. The tab's property-write worker catches every
            // fault but out of memory, stack overflow and access violation.
            // One of those posts no completion, so nothing above would end
            // the operation or release the lease.
            EndCellWriteIfTheWorkerFaults(worker, path, done);
        }
        catch (Exception exception)
        {
            ReleasePropertyWriteLease(path);
            _ = done.TrySetException(exception);
        }
        return done.Task;
    }

    /// <summary>Plan 47 CB-9a test seam: runs on the tabless cell write's
    /// worker before its core call. A fact holds the write there, counts it,
    /// or throws.</summary>
    internal Action? BasesTablessWriteHookForTests { get; set; }

    /// <summary>The tabless cell write's worker half and its publication.
    /// The write keeps a null expected hash: a Bases row carries no content
    /// hash, and core applies the change as a read, an edit and a write
    /// under one lock, so admitted behind a save it lands on the bytes that
    /// save published. Both publications run on the save chain's dispatcher
    /// and end the operation (<paramref name="done"/>) on every path.</summary>
    private void BasesTablessWriteBody(
        BaseDocumentViewModel document,
        BasesRow row,
        BasesColumn column,
        string key,
        PropertyValue? value,
        Action? hook,
        TaskCompletionSource done)
    {
        string path = row.FilePath;
        LandedWrite landed;
        // The task-index repair lease brackets the session write, as it does
        // for a tab's property write (WorkspaceTabViewModel.WriteProperty): a
        // property write rewrites the file and re-indexes it, tasks included,
        // so no task query may take a clean ticket across it, and a failure
        // that is not a certain no-write leaves the note waiting for a
        // repair. The finally fails closed for a fault the catch leaves
        // alone: a leaked lease bars every task query for good.
        _taskIndexRepairs.BeginMutation(path);
        bool leaseSettled = false;
        try
        {
            hook?.Invoke();
            // Plan 47 CB-46 (#1955): a write that landed and was not indexed
            // is a write. Its lease ends as a pending repair, and the cell is
            // published as written with core's caveat after its line.
            landed = WriteLanded(path, () => (value is null
                ? _session.DeleteProperty(path, key, expectedContentHash: null)
                : _session.SetProperty(path, key, value, expectedContentHash: null)).NewContentHash);
            _taskIndexRepairs.EndMutation(path, indexConsistent: landed.Unindexed is null);
            leaseSettled = true;
        }
        catch (Exception failure) when (failure
            is not OutOfMemoryException
                and not StackOverflowException
                and not AccessViolationException)
        {
            if (!leaseSettled)
            {
                _taskIndexRepairs.EndMutation(path, indexConsistent: failure is VaultException.WriteConflict);
                leaseSettled = true;
            }
            // Catch-ALL (the W4-4 completion-totality precedent, red
            // team round 2): any worker failure must still release the
            // note-scoped lease — a stranded entry refuses every later
            // property write to this note, panel rows included,
            // forever — and end the admitted operation.
            RunOnSaveDispatcher(() => EndTablessWrite(path, done, () =>
            {
                if (!_workspaceDisposed)
                {
                    _announce(new A11yEvent.BasesCellEditFailed(BasePhrase.ErrorDetail(failure)));
                }
            }));
            return;
        }
        finally
        {
            if (!leaseSettled)
            {
                _taskIndexRepairs.EndMutation(path, indexConsistent: false);
            }
        }
        RunOnSaveDispatcher(() => EndTablessWrite(path, done, () =>
        {
            // A completion landing after teardown must not refresh or
            // announce into a dead workspace (codex round 5).
            if (_workspaceDisposed)
            {
                return;
            }
            // Contract 8, for the one property write that skipped it: a
            // tab that opened on the note while the write ran loaded the
            // bytes from before it. A clean one is rebaselined to the
            // written bytes; a dirty one is marked stale and told so.
            //
            // Each tab and the base's refresh are steps of their own
            // (codex round 1): the sentence a dirty tab is told may
            // throw, and it then skips neither another tab on the note
            // nor the refresh, which carries the cell's own sentence.
            string? written = landed.NewContentHash;
            Action[] tabs = written is null
                ? []
                : [.. TabsShowing(path).Select<(WorkspaceTabViewModel Tab, int Identity), Action>(
                    showing => () => _ = showing.Tab.RebaselineAfterPropertyWrite(written, _announce))];
            AdmittedPublication.RunEvery(
                [.. tabs, () => CompleteBasesWrite(document, row, column, value, landed.Unindexed)]);
        }));
    }

    /// <summary>The one post-write funnel (contract C9): bump the
    /// funnel generation, refresh every visible Bases surface —
    /// registered tab documents, the dock, dashboards (red team round
    /// 1: the first cut reached only the tab registry, so the dock
    /// kept stale rows forever) — and let the WRITING document's
    /// publish announce the terminal outcome from its refreshed
    /// rows, then <paramref name="unindexed"/>, core's caveat for a write
    /// that landed and was not indexed (plan 47 CB-46, #1955).</summary>
    private void CompleteBasesWrite(
        BaseDocumentViewModel document,
        BasesRow row,
        BasesColumn column,
        PropertyValue? value,
        A11yEvent? unindexed = null)
    {
        int funnelId = ++_basesWriteFunnelId;
        _basesFunnelAnnouncedSummaries.Clear();
        foreach (BaseDocumentViewModel other in _baseDocuments.Values)
        {
            if (!ReferenceEquals(other, document))
            {
                other.RefreshForFunnel(funnelId);
            }
        }
        if (BasesDockDocument is { } dockDocument
            && !ReferenceEquals(dockDocument, document))
        {
            dockDocument.RefreshForFunnel(funnelId);
        }
        foreach (DashboardViewModel dashboard in _dashboardDocuments.Values)
        {
            dashboard.Load();
        }
        BasesDockDashboard?.Load();
        document.RefreshForFunnel(
            funnelId,
            onPublished: () => AnnounceBasesCellOutcome(document, row, column, value, unindexed));
    }

    private void AnnounceBasesCellOutcome(
        BaseDocumentViewModel document,
        BasesRow row,
        BasesColumn column,
        PropertyValue? value,
        A11yEvent? unindexed)
    {
        bool stillPresent = document.Result is { } result
            && result.Rows.Any(candidate =>
                string.Equals(candidate.FilePath, row.FilePath, StringComparison.Ordinal)
                && candidate.TaskOrdinal == row.TaskOrdinal);
        A11yEvent outcome;
        if (!stillPresent)
        {
            outcome = new A11yEvent.BasesCellRowNoLongerMatches();
        }
        else if (value is null)
        {
            outcome = new A11yEvent.BasesCellCleared(column.Label);
        }
        else
        {
            outcome = new A11yEvent.BasesCellSaved(column.Label, BaseCellEditPolicy.DisplayValue(value));
        }
        // Plan 47 CB-46 (#1955): core's caveat follows the cell's own line,
        // and is attempted though that line throws.
        AdmittedPublication.RunEvery(
            () => _announce(outcome),
            () =>
            {
                if (unindexed is not null)
                {
                    _announce(unindexed);
                }
            });
    }

    /// <summary>Runs <paramref name="action"/> on the application's
    /// dispatcher, or, with no WPF application (a test host, a workspace
    /// made off the app), on the workspace's own dispatcher, the thread its
    /// lists and rows belong to: inline when already there, posted
    /// otherwise. Plan 47 CB-46 (#1955, 7080803604.2): main ran it inline on
    /// the worker without an application. A dispatcher that has shut down
    /// has nothing left to show the action's result, and running it on the
    /// worker would touch that thread's objects off it, so it is
    /// dropped.</summary>
    private void RunOnDispatcher(Action action)
    {
        System.Windows.Threading.Dispatcher dispatcher =
            System.Windows.Application.Current?.Dispatcher ?? _saves.Dispatcher;
        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }
        // A shut-down that races this check aborts the operation; it does
        // not throw.
        _ = dispatcher.InvokeAsync(action);
    }

    /// <summary><see cref="RunOnDispatcher"/>, with a task that ends when the
    /// action has run, or at once when it runs inline or is dropped.</summary>
    private Task RunOnDispatcherAsync(Action action)
    {
        System.Windows.Threading.Dispatcher dispatcher =
            System.Windows.Application.Current?.Dispatcher ?? _saves.Dispatcher;
        if (dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return Task.CompletedTask;
        }
        return dispatcher.InvokeAsync(action).Task;
    }

    private int _basesVaultRefreshTicket;

    /// <summary>Changed .base paths ACCUMULATE across a debounce
    /// burst (red team round 2: the last-ticket-wins pattern dropped
    /// earlier events' payloads, so a mixed git-pull burst refreshed
    /// a changed base against its superseded parse). UI-thread only.</summary>
    private readonly HashSet<string> _pendingChangedBasePaths = new(StringComparer.Ordinal);

    /// <summary>Paths whose next .base change is OUR OWN just-landed
    /// save (builder save-to-view, save-sort-to-view): the document
    /// already reloaded its views and re-executed, so the watcher echo
    /// must not force a second destructive Load — that wiped the
    /// transient quick filter and flickered Loading (red team round
    /// 2). Entries expire so a lost event cannot suppress a real
    /// external change forever.</summary>
    private readonly Dictionary<string, DateTime> _selfBaseWriteEchoes =
        new(StringComparer.Ordinal);

    internal void ExpectSelfBaseWriteEcho(string path) =>
        _selfBaseWriteEchoes[path] = DateTime.UtcNow.AddSeconds(5);

    private bool ConsumeSelfBaseWriteEcho(string path)
    {
        if (!_selfBaseWriteEchoes.TryGetValue(path, out DateTime expiry))
        {
            return false;
        }
        _ = _selfBaseWriteEchoes.Remove(path);
        return expiry > DateTime.UtcNow;
    }

    /// <summary>C9's vault-event arm (red team round 1: absent — a
    /// property-panel write, task toggle, editor save, or external
    /// edit never reached any Bases surface): any .md/.base change
    /// re-executes every visible surface after a 500 ms quiet period,
    /// SILENTLY (INV-4/§2.6 — nothing here was user-initiated on a
    /// Bases surface; the in-app cell-write funnel owns
    /// announcements). A changed .base definition reloads its own
    /// document (the open handle holds the superseded parse); .md
    /// membership changes re-execute on the current handle.</summary>
    internal void NotifyBasesOfVaultChange(string path)
    {
        bool isBaseFile = path.EndsWith(".base", StringComparison.OrdinalIgnoreCase);
        // W7-7 PR 7 (round 27): Markdown is core's classification — all
        // four extensions its index marks is_markdown, not `.md` alone.
        if (!isBaseFile && !CoreDocumentClassification.IsMarkdown(path))
        {
            return;
        }
        if (isBaseFile)
        {
            // Plan 47 CB-46 (#1955, Opus pass D3): Slate's own create,
            // rename, move and delete of a base file reach the workspace
            // only here, never through a rescan, and the Queries leaf's
            // base files list follows them. The refresh rebuilds only a
            // list whose listing changed, and is silent as this arm is: a
            // failed read leaves the lists as they were.
            RefreshBaseQueriesSilently();
        }
        if (_baseDocuments.Count == 0
            && _dashboardDocuments.Count == 0
            && BasesDockDocument is null
            && BasesDockDashboard is null)
        {
            return;
        }
        if (isBaseFile && !ConsumeSelfBaseWriteEcho(path))
        {
            _ = _pendingChangedBasePaths.Add(path);
        }
        int ticket = Interlocked.Increment(ref _basesVaultRefreshTicket);
        if (!_startInteractionBackgroundWork)
        {
            RefreshBasesSurfacesForVaultChange();
            return;
        }
        _ = Task.Delay(500).ContinueWith(
            _ => RunOnDispatcher(() =>
            {
                if (ticket == _basesVaultRefreshTicket)
                {
                    RefreshBasesSurfacesForVaultChange();
                }
            }),
            TaskScheduler.Default);
    }

    private void RefreshBasesSurfacesForVaultChange()
    {
        var changedBasePaths = new HashSet<string>(
            _pendingChangedBasePaths, StringComparer.Ordinal);
        _pendingChangedBasePaths.Clear();
        foreach (BaseDocumentViewModel document in _baseDocuments.Values)
        {
            if (changedBasePaths.Contains(document.Path))
            {
                document.Load();
            }
            else
            {
                document.Refresh();
            }
        }
        if (BasesDockDocument is { } dockDocument)
        {
            if (changedBasePaths.Contains(dockDocument.Path))
            {
                dockDocument.Load();
            }
            else
            {
                dockDocument.Refresh();
            }
        }
        foreach (DashboardViewModel dashboard in _dashboardDocuments.Values)
        {
            dashboard.Load();
        }
        BasesDockDashboard?.Load();
    }
}
