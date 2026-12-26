// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using SlateWindows.Bases;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W4-6 (#738) red-team round 1 regressions — each fact bites a
/// defect the adversarial pass found in the first cut:
/// - the tab REPLACE arm never attached Bases documents (the app's
///   default current-tab open route shipped a dead pane);
/// - ExecuteBody read the stale <c>_views</c> field before the posted
///   assignment landed (every first asynchronous load banner-lied);
/// - funnel outcomes lived in a single overwritable slot (a second
///   write before the first publish silenced the first outcome);
/// - Load cleared the quick filter but not the sort indicator;
/// - saved-query tabs were excluded from ActiveBaseDocument;
/// - the builder silently dropped typed-but-invalid rows (a typo
///   could REMOVE a view's filters while announcing success);
/// - C14's filtered-vs-all choice was absent;
/// - assorted canonical refusals (out-of-vault export, stale
///   dashboard editor) fell through to generic failures.
/// </summary>
public sealed class BasesRedTeamRegressionTests : IDisposable
{
    private readonly string _root;
    private readonly VaultSession _session;
    private readonly List<A11yEvent> _announced = [];

    public BasesRedTeamRegressionTests()
    {
        _root = Path.Combine(
            Path.GetTempPath(), $"slate-windows-test-bases-redteam-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        WriteNote("note0.md", "todo");
        WriteNote("note1.md", "todo");
        WriteNote("note2.md", "done");
        File.WriteAllText(
            Path.Combine(_root, "Status.base"),
            "filters: 'status == \"todo\"'\n" +
            "views:\n" +
            "  - type: table\n" +
            "    name: Main\n" +
            "    order:\n" +
            "      - file.name\n" +
            "      - note.status\n");
        File.WriteAllText(
            Path.Combine(_root, "Others.base"),
            "filters: 'file.ext == \"md\"'\n" +
            "views:\n" +
            "  - type: table\n" +
            "    name: Main\n" +
            "    order:\n" +
            "      - file.name\n");
        // VIEW-level filters: BaseViewEditQueryJson is view-scoped, so
        // only these enter the builder as a preserved row.
        File.WriteAllText(
            Path.Combine(_root, "ViewFiltered.base"),
            "views:\n" +
            "  - type: table\n" +
            "    name: Main\n" +
            "    filters: 'status == \"todo\"'\n" +
            "    order:\n" +
            "      - file.name\n");
        _session = VaultSession.OpenFilesystem(_root);
        using var cancel = new CancelToken();
        _session.ScanInitial(cancel);
    }

    public void Dispose()
    {
        _session.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void WriteNote(string name, string status) =>
        File.WriteAllText(
            Path.Combine(_root, name),
            $"---\nstatus: {status}\n---\n\n# {name}\n\nBody.\n");

    private WorkspaceViewModel NewWorkspace() =>
        new(_session, _root, () => [], _announced.Add,
            startInteractionBackgroundWork: false);

    // --- Tab lifecycle (the replace arm) ---

    [Fact]
    public void CurrentTabOpenOverANoteAttachesTheBasesDocument()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("note0.md");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.False(tab.IsBase);

        // The DEFAULT open target reuses the current tab in place —
        // the route the files sidebar and queries leaf take.
        workspace.OpenPath("Status.base");

        Assert.Same(tab, workspace.ActiveGroup.ActiveTab);
        Assert.True(tab.IsBase);
        BaseDocumentViewModel document =
            Assert.IsType<BaseDocumentViewModel>(tab.Base);
        Assert.Same(document, workspace.BaseDocumentFor("Status.base"));
        Assert.Same(document, workspace.ActiveBaseDocument);
        Assert.Equal(BaseLoadState.Ready, document.State);
    }

    [Fact]
    public void CurrentTabOpenSwapsBaseDocumentsAndReleasesTheOrphan()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("Status.base");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        BaseDocumentViewModel first =
            Assert.IsType<BaseDocumentViewModel>(tab.Base);

        workspace.OpenPath("Others.base");

        BaseDocumentViewModel second =
            Assert.IsType<BaseDocumentViewModel>(tab.Base);
        Assert.NotSame(first, second);
        Assert.Equal("Others.base", second.Path);
        // The orphaned document was RELEASED at the replace (INV-2) —
        // a later Load must refuse to mutate its shut-down state.
        first.Load();
        Assert.NotEqual(BaseLoadState.Loading, first.State);

        // Base → markdown clears the attach entirely.
        workspace.OpenPath("note0.md");
        Assert.Null(tab.Base);
        Assert.False(tab.IsBase);
        Assert.Null(workspace.ActiveBaseDocument);
    }

    [Fact]
    public void SavedQueryTabsCarryTheActiveBaseDocument()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        string id = _session.SaveQuery(
            "Todo query", null,
            /* core-produced seed */ SeedQueryJson(),
            SavedQuerySourceSyntax.Builder);
        workspace.RefreshBaseQueries();

        workspace.RunSavedQuery(id);

        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.True(tab.IsSavedQueryTab);
        // The IsBase-only gate left every slate.bases.* command dead
        // on saved-query tabs (red team round 1).
        Assert.NotNull(workspace.ActiveBaseDocument);
        Assert.Same(tab.Base, workspace.ActiveBaseDocument);
    }

    private string SeedQueryJson()
    {
        ulong handle = _session.OpenDql("TABLE file.name", thisPath: null);
        try
        {
            return _session.BaseViewQueryJson(handle, 0);
        }
        finally
        {
            _session.CloseBase(handle);
        }
    }

    // --- Async publish ordering (masked by synchronous test mode) ---

    [Fact]
    public async Task AsyncFirstLoadPublishesTheRealViewNotAStaleFieldRead()
    {
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, "Status.base");

        document.Load();
        await document.DrainForTests();

        // The worker finished; every publish is still QUEUED on the UI
        // context — exactly the window where the first cut's ExecuteBody
        // read the empty _views field and queued the wrong
        // "No executable base views were found." banner.
        Assert.Equal(BaseLoadState.Loading, document.State);
        pump.Drain();
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.Null(document.StateMessage);
        Assert.Single(document.Views);
        Assert.Equal(2, document.Result!.Rows.Length);
        document.Shutdown();
    }

    [Fact]
    public async Task FunnelOutcomesSurviveASupersedingExecute()
    {
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, "Status.base");
        document.Load();
        await document.DrainForTests();
        pump.Drain();
        Assert.Equal(BaseLoadState.Ready, document.State);

        var outcomes = new List<string>();
        document.RefreshForFunnel(1, () => outcomes.Add("first"));
        await document.DrainForTests();
        // The second write lands BEFORE the first publish is pumped —
        // its generation bump invalidates publish #1.
        document.RefreshForFunnel(2, () => outcomes.Add("second"));
        await document.DrainForTests();

        pump.Drain();

        // The single-slot first cut overwrote the first continuation:
        // "first" was never spoken. The queue drains BOTH at the
        // surviving publish, in write order.
        Assert.Equal(["first", "second"], outcomes);
        document.Shutdown();
    }

    private BaseDocumentViewModel NewAsyncDocument(
        SynchronizationContext context, string path)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            return new BaseDocumentViewModel(
                _session, path, _announced.Add, synchronousForTests: false);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    // --- Sort indicator vs reload ---

    [Fact]
    public void LoadClearsThePublishedSortIndicator()
    {
        var document = new BaseDocumentViewModel(
            _session, "Status.base", _announced.Add, synchronousForTests: true);
        document.Load();
        Assert.True(document.ApplySortFromGrid(0, ascending: false));
        Assert.Equal((0, false), document.SortState);

        // The reload reopens the handle — the engine sort dies with it,
        // and the indicator must fall too or SaveSortToView persists a
        // sort the rows don't have (red team round 1).
        document.Load();

        Assert.Null(document.SortState);
        document.Shutdown();
    }

    // --- C5 leg 4: tab switch-away clears the quick filter ---

    [Fact]
    public void SwitchingAwayFromABaseTabClearsTheQuickFilterSilently()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("Status.base");
        WorkspaceTabViewModel baseTab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        BaseDocumentViewModel document =
            Assert.IsType<BaseDocumentViewModel>(baseTab.Base);
        document.QuickFilterText = "note0";
        document.ApplyQuickFilter();
        Assert.True(document.QuickFilterActive);
        Assert.Single(document.Result!.Rows);
        // Cleared BEFORE the switch so the silence assertion below
        // covers the deactivation itself (round 2: a post-switch
        // clear made it vacuous).
        _announced.Clear();
        workspace.OpenPath("note2.md", WorkspaceOpenTarget.NewTab);

        // Activating the base tab's sibling deactivated the base tab.
        Assert.False(document.QuickFilterActive);
        Assert.Equal(string.Empty, document.QuickFilterText);
        Assert.Equal(2, document.Result!.Rows.Length);
        // Silent (INV-4): the unfiltered re-execute speaks NOTHING of
        // the Bases family — the tab open's own announcements
        // (TabFocused etc.) are the switch's, not the clear's.
        Assert.DoesNotContain(
            _announced,
            e => e is A11yEvent.BaseQuickFilterResult
                or A11yEvent.BaseRefreshed
                or A11yEvent.BasesRefreshUpdated);
    }

    // --- Builder: typed-but-invalid rows refuse, never drop ---

    [Fact]
    public void BuilderSaveToViewRefusesOnATypoInsteadOfStrippingFilters()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        BaseDocumentViewModel document = workspace.BaseDocumentFor("ViewFiltered.base");
        string? json = null;
        document.ViewEditQueryJson(
            document.ActiveViewIndex, (fetched, _) => json = fetched);
        var builder = BaseQueryBuilderViewModel.ForView(
            _session, json!, document.Path, document.ActiveViewIndex,
            _announced.Add, synchronousForTests: true);
        // The D-18 authoring flow: delete the preserved row, then typo
        // the replacement.
        builder.RemoveCondition(builder.ConditionRows.Single());
        BuilderConditionRow typo = builder.AddCondition();
        typo.Expression = "file.ext ==";
        _announced.Clear();

        bool? saved = null;
        builder.SaveToView(document, result => saved = result);

        Assert.False(saved);
        Assert.Contains(_announced, e => e is A11yEvent.BasesViewSaveFailed);
        Assert.NotEqual(string.Empty, builder.SaveError);
        // The view's filters SURVIVED — the first cut dropped the
        // invalid row, emitted RemoveViewKey("filters"), and announced
        // success.
        Assert.Contains(
            "status == \"todo\"",
            File.ReadAllText(Path.Combine(_root, "ViewFiltered.base")),
            StringComparison.Ordinal);
        builder.Shutdown();
    }

    // --- C14: the filtered-vs-all choice ---

    [Fact]
    public void FilteredCopyHonorsTheScopeChoiceAndCancelAnnounces()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("Status.base");
        BaseDocumentViewModel document =
            Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument);
        document.QuickFilterText = "note0";
        document.ApplyQuickFilter();
        Assert.True(document.QuickFilterActive);

        // Cancel: the canonical sentence, nothing composed.
        workspace.BasesExportScopePrompt = _ => WorkspaceViewModel.BasesExportScope.Cancel;
        _announced.Clear();
        workspace.BasesCopyMarkdownCommand.Execute(null);
        var canceled = Assert.IsType<A11yEvent.BasesQuickFilterChoiceCanceled>(
            Assert.Single(_announced));
        Assert.Equal("Copy", canceled.Verb);

        // All-rows: the compose runs WITHOUT the filter.
        string? allRows = null;
        document.ExportText(
            ExportFormat.Markdown,
            includeQuickFilter: false,
            text => allRows = text,
            refusal => Assert.Fail("the compose was refused: " + refusal));
        Assert.Contains("note1", allRows, StringComparison.Ordinal);
        // Filtered: the compose keeps it.
        string? filtered = null;
        document.ExportText(
            ExportFormat.Markdown,
            includeQuickFilter: true,
            text => filtered = text,
            refusal => Assert.Fail("the compose was refused: " + refusal));
        Assert.DoesNotContain("note1", filtered, StringComparison.Ordinal);
    }

    // --- Canonical refusals ---

    [Fact]
    public void OutOfVaultSavedQueryExportSpeaksTheCanonicalRefusal()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        string id = _session.SaveQuery(
            "Exportable", null, SeedQueryJson(), SavedQuerySourceSyntax.Builder);
        _announced.Clear();

        workspace.ExportSavedQueryAsBase(id, "C:\\outside\\query.base");

        Assert.Contains(_announced, e => e is A11yEvent.BasesPathOutsideVault);
        Assert.DoesNotContain(
            _announced, e => e is A11yEvent.BasesSavedQueryExported);
    }

    /// <summary>Plan 47 CB-9b (#1889; CD5(d)): the saved-query export cannot
    /// name a note. Core refuses a path that does not end in .base, so the
    /// reader hears the export's failure with core's reason, once, nothing
    /// is exported, and the note keeps its text. The Windows twin of core's
    /// export_saved_query_as_base_refuses_a_path_that_does_not_end_in_base:
    /// the save chain census reads the export as a base writer on the
    /// strength of the two.</summary>
    [Fact]
    public void TheSavedQueryExportCannotNameANote()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        string id = _session.SaveQuery(
            "Exportable", null, SeedQueryJson(), SavedQuerySourceSyntax.Builder);
        string note = Path.Combine(_root, "note0.md");
        string before = File.ReadAllText(note);
        _announced.Clear();

        workspace.ExportSavedQueryAsBase(id, "note0.md");

        A11yEvent failed = Assert.Single(
            _announced, e => e is A11yEvent.BasesSavedQueryExportFailed);
        Assert.Equal(
            "Saved query could not be exported: Base paths must end in .base",
            SlateUniffiMethods.A11yRender(failed).Text);
        Assert.DoesNotContain(
            _announced, e => e is A11yEvent.BasesSavedQueryExported);
        Assert.Equal(before, File.ReadAllText(note));
    }

    /// <summary>Plan 47 CB-31 (#1704): a saved query exported to a new
    /// path is that path's first index, and it heals the dangling links
    /// that name it, as a create does. Before, the export indexed the base
    /// and left a note's link to it unresolved until a rescan: the note's
    /// Connections leaf showed a ghost, the base had no backlinks, and the
    /// reading view would not follow the link. The Windows twin of core's
    /// a_saved_query_export_heals_the_links_that_name_it.</summary>
    [Fact]
    public void TheSavedQueryExportHealsTheLinksThatNameIt()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        _ = _session.CreateExclusive("Linker.md", "[[Exported.base]]\n");
        Assert.True(
            Assert.Single(_session.OutgoingLinks("Linker.md")).IsUnresolved,
            "premise: the link dangles before the export");
        string id = _session.SaveQuery(
            "Exportable", null, SeedQueryJson(), SavedQuerySourceSyntax.Builder);
        _announced.Clear();

        workspace.ExportSavedQueryAsBase(id, "Exported.base");

        Assert.Contains(_announced, e => e is A11yEvent.BasesSavedQueryExported);
        OutgoingLink link = Assert.Single(_session.OutgoingLinks("Linker.md"));
        Assert.False(link.IsUnresolved);
        Assert.Equal("Exported.base", link.TargetPath);
        Backlink backlink = Assert.Single(
            _session.Backlinks("Exported.base", new Paging(null, 50)).Items);
        Assert.Equal("Linker.md", backlink.SourcePath);
    }

    [Fact]
    public void DashboardEditorRefusesAStaleSaveWithTheCanonicalSentence()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        string queryId = _session.SaveQuery(
            "Section query", null, SeedQueryJson(), SavedQuerySourceSyntax.Builder);
        string dashboardId = _session.SaveDashboard(
            "Board", [new DashboardSection(queryId, null, null)]);
        workspace.RefreshBaseQueries();
        workspace.OpenDashboardEditor(dashboardId);
        DashboardEditorViewModel editor =
            Assert.IsType<DashboardEditorViewModel>(workspace.DashboardEditorSheet);

        // The dashboard changes UNDER the open editor. (The sleep
        // guarantees a distinct modified_at_ms tick.)
        Thread.Sleep(25);
        _session.UpdateDashboard(
            dashboardId, "Board renamed", [new DashboardSection(queryId, null, null)]);
        _announced.Clear();

        workspace.SaveDashboardEditor();

        Assert.Contains(_announced, e => e is A11yEvent.BasesDashboardSectionStale);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesDashboardUpdated);
        // The editor reloaded onto what is actually there.
        DashboardEditorViewModel reloaded =
            Assert.IsType<DashboardEditorViewModel>(workspace.DashboardEditorSheet);
        Assert.NotSame(editor, reloaded);
        Assert.Equal("Board renamed", reloaded.Name);
    }

    [Fact]
    public void RenameSavedQueryRetitlesOpenSurfaces()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        string id = _session.SaveQuery(
            "Old name", null, SeedQueryJson(), SavedQuerySourceSyntax.Builder);
        workspace.RefreshBaseQueries();
        workspace.RunSavedQuery(id);
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        BaseDocumentViewModel document =
            Assert.IsType<BaseDocumentViewModel>(tab.Base);
        Assert.Equal("Old name", document.DisplayName);

        workspace.RenameSavedQuery(id, "New name");

        Assert.Equal("New name", document.DisplayName);
        Assert.Equal("New name", tab.Item.Name);
    }

    // --- C8: the clean-tab route (lease + CAS + rebaseline + funnel) ---

    [Fact]
    public void CleanTabCellWriteLandsRebaselinesAndAnnouncesOnce()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        BaseDocumentViewModel document = workspace.BaseDocumentFor("Status.base");
        workspace.OpenPath("note0.md");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.False(tab.IsDirty);
        BasesRow row = document.Result!.Rows.Single(candidate =>
            candidate.FilePath.EndsWith("note0.md", StringComparison.Ordinal));
        BasesColumn column = document.Result!.Columns.Single(candidate =>
            string.Equals(candidate.Id, "note.status", StringComparison.Ordinal));
        _announced.Clear();

        document.ApplyPropertyEdit!(row, column, new PropertyValue.Text("todo"));
        // The tab write seam completes through the dispatcher even in
        // synchronous test mode — pump until the outcome arrives.
        WaitForUi(() => _announced.Count > 0);

        // The write landed through the tab seam: file updated, tab
        // clean and NOT stale (rebaselined), exactly one outcome.
        Assert.Contains(
            "status: todo",
            File.ReadAllText(Path.Combine(_root, "note0.md")),
            StringComparison.Ordinal);
        Assert.False(tab.IsDirty);
        Assert.False(tab.IsExternallyStale);
        Assert.Equal(
            1,
            _announced.Count(e =>
                e is A11yEvent.BasesCellSaved
                    or A11yEvent.BasesCellCleared
                    or A11yEvent.BasesCellRowNoLongerMatches));
        // The lease was RELEASED by the completion: a second write is
        // not refused as in-flight.
        _announced.Clear();
        document.ApplyPropertyEdit!(row, column, new PropertyValue.Text("todo"));
        WaitForUi(() => _announced.Count > 0);
        Assert.DoesNotContain(
            _announced,
            e => e is A11yEvent.HostComposed composed
                && composed.Text.StartsWith(
                    "Wait for the current save", StringComparison.Ordinal));
    }

    // --- Round 2 regressions ---

    [Fact]
    public void RenamingAnOpenBaseRekeysTheDocumentRegistry()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("Status.base");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        BaseDocumentViewModel before =
            Assert.IsType<BaseDocumentViewModel>(tab.Base);
        File.Move(
            Path.Combine(_root, "Status.base"),
            Path.Combine(_root, "Renamed.base"));

        workspace.RetargetPath("Status.base", "Renamed.base");

        // The registry re-keyed and the tab re-attached (round 2
        // blocker: the old-path document survived, its Retry reopened
        // the old path forever, and the next release sweep shut it
        // down under the live tab).
        BaseDocumentViewModel after =
            Assert.IsType<BaseDocumentViewModel>(tab.Base);
        Assert.NotSame(before, after);
        Assert.Equal("Renamed.base", after.Path);
        Assert.Equal(BaseLoadState.Ready, after.State);
        Assert.Same(after, workspace.BaseDocumentFor("Renamed.base"));
        // The superseded document is shut down: it refuses new work.
        before.Load();
        Assert.NotEqual(BaseLoadState.Loading, before.State);
    }

    [Fact]
    public async Task SortPublishSettlesAPendingFunnelOutcome()
    {
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, "Status.base");
        document.Load();
        await document.DrainForTests();
        pump.Drain();
        Assert.Equal(BaseLoadState.Ready, document.State);
        var outcomes = new List<string>();
        document.RefreshForFunnel(7, () => outcomes.Add("write"));
        await document.DrainForTests();
        // The sort supersedes the funnel execute BEFORE its publish
        // pumps — round 2: SortBody's publish bypassed the settlement
        // and the write outcome was never spoken.
        Assert.True(document.ApplySortFromGrid(0, ascending: false));
        await document.DrainForTests();

        pump.Drain();

        Assert.Equal(["write"], outcomes);
        document.Shutdown();
    }

    [Fact]
    public void PaneFocusMoveDoesNotClearTheQuickFilter()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("Status.base");
        BaseDocumentViewModel document =
            Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument);
        document.QuickFilterText = "note0";
        document.ApplyQuickFilter();
        Assert.True(document.QuickFilterActive);

        // A SPLIT activates the new group; the base tab stays mounted
        // and visible — C5's fourth leg is "a different TAB", not a
        // pane focus move (round 2: the grid silently expanded while
        // the user read it from the other pane).
        workspace.OpenPath("note2.md", WorkspaceOpenTarget.SplitRight);

        Assert.True(document.QuickFilterActive);
        Assert.Single(document.Result!.Rows);
    }

    [Fact]
    public void BuilderUpdatePreservesTheSavedQueryDescription()
    {
        string id = _session.SaveQuery(
            "Described", "the description", SeedQueryJson(),
            SavedQuerySourceSyntax.Builder);
        SavedQuery saved = _session.GetSavedQuery(id);
        var editor = BaseQueryBuilderViewModel.ForSavedQuery(
            _session, saved, _announced.Add, synchronousForTests: true);

        Assert.True(editor.UpdateSavedQuery());

        // Codex round 7: the update passed description: null and core
        // persisted it — editing filters silently erased the
        // description while announcing success.
        Assert.Equal("the description", _session.GetSavedQuery(id).Description);
        editor.Shutdown();
    }

    [Fact]
    public void DashboardUpdateReachesTheDockedInstanceAndTitles()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        string queryId = _session.SaveQuery(
            "Section query", null, SeedQueryJson(), SavedQuerySourceSyntax.Builder);
        string dashboardId = _session.SaveDashboard(
            "Board", [new DashboardSection(queryId, null, null)]);
        workspace.RefreshBaseQueries();
        workspace.DockDashboardToSidebar(dashboardId, "Board");
        workspace.OpenDashboard(dashboardId, "Board");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);

        workspace.OpenDashboardEditor(dashboardId);
        DashboardEditorViewModel editor =
            Assert.IsType<DashboardEditorViewModel>(workspace.DashboardEditorSheet);
        editor.Name = "Board renamed";
        workspace.SaveDashboardEditor();

        // Codex round 7: only the registry document reloaded — the
        // docked copy kept stale sections/name and the tab title kept
        // the old name until an unrelated event.
        Assert.Equal("Board renamed", workspace.BasesDockDashboard!.Name);
        Assert.Equal("Board renamed", tab.Item.Name);
    }

    private static void WaitForUi(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Asynchronous action timed out.");
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Thread.Yield();
        }
    }

    // --- Plan 47 CB-46 (#1955), Codex round 1: a Refresh over a first view's save ---

    private const string FaultAfterWrite = "SLATE_TEST_FAULT_AFTER_WRITE";

    /// <summary>Plan 47 CB-46 (#1955), Codex round 1: a base with no view gains its first
    /// view from the builder's save, which sends AddView. A Refresh, as a vault event makes,
    /// starts while the save's body holds the FFI lock: it supersedes the save's publication,
    /// so the published view list stays empty, and its own run, which takes the lock after the
    /// save's body, must execute the views of the handle it holds, not that stale list.
    /// Otherwise it publishes "no executable views" over a definition that has one, and the
    /// next builder save adds the first view a second time. Whether the write was indexed or
    /// landed unindexed (core's <c>SavedButUnindexed</c>, the handle reopened from the file),
    /// the file holds one view and the base is Ready with it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefreshThatSupersedesAFirstViewSaveRunsTheSavedView(bool landed)
    {
        string trigger = landed ? "First View Landed" : "First View Indexed";
        string name = trigger + ".base";
        File.WriteAllText(Path.Combine(_root, name), string.Empty);
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Failed, document.State);
        Assert.Empty(document.Views);
        BaseQueryBuilderViewModel first = BuilderOver(document, pump);
        using var bodyHoldsTheLock = new ManualResetEventSlim();
        using var refreshStarted = new ManualResetEventSlim();
        int hooked = 0;
        bool refreshedInTime = false;
        document.ApplyEditsHookForTests = _ =>
        {
            hooked++;
            bodyHoldsTheLock.Set();
            refreshedInTime = refreshStarted.Wait(TimeSpan.FromSeconds(10));
        };
        bool? saved = null;

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(FaultAfterWrite, landed ? trigger : null);
            try
            {
                first.SaveToView(document, result => saved = result);
                Assert.True(
                    bodyHoldsTheLock.Wait(TimeSpan.FromSeconds(10)),
                    "premise: the save's body never reached its edit hook");
                document.Refresh();
                refreshStarted.Set();
                Settle(document, pump, () => saved is not null);
                // One more pass: a superseded save that changed the published view list starts a
                // Refresh from its publication, and that run and its publication come after it.
                Settle(document, pump, () => true);
            }
            finally
            {
                Environment.SetEnvironmentVariable(FaultAfterWrite, null);
            }
        }
        document.ApplyEditsHookForTests = null;
        Assert.Equal(1, hooked);
        Assert.True(refreshedInTime, "premise: the Refresh did not start while the save's body held the lock");
        Assert.True(saved == true, $"the first view's save completed {saved?.ToString() ?? "never"}, not true");
        BaseLoadState afterTheRefresh = document.State;
        string? messageAfterTheRefresh = document.StateMessage;

        BaseQueryBuilderViewModel second = BuilderOver(document, pump);
        second.AddCondition().Expression = "file.ext == \"md\"";
        bool? savedAgain = null;
        second.SaveToView(document, result => savedAgain = result);
        Settle(document, pump, () => savedAgain is not null);

        Assert.True(savedAgain == true, $"the next builder save completed {savedAgain?.ToString() ?? "never"}, not true");
        Assert.Equal(1, ViewsInTheFile(name));
        Assert.Equal(BaseLoadState.Ready, afterTheRefresh);
        Assert.Null(messageAfterTheRefresh);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.Single(document.Views);
        first.Shutdown();
        second.Shutdown();
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), the delta pass's route (b): a load reads its views and
    /// releases the FFI lock before its run takes the lock again, and a save started before
    /// the load can write in that gap (here a base's first view, through the builder). The
    /// load's run must execute the views of the handle it holds by then, not the empty list
    /// the load read before the write: otherwise it publishes no executable view over the
    /// saved one, and the run the save's publication starts is refused while the load is
    /// under way.</summary>
    [Fact]
    public void ALoadWhoseRunFollowsASavesWriteRunsTheSavedView()
    {
        const string name = "Load Gap.base";
        File.WriteAllText(Path.Combine(_root, name), string.Empty);
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Failed, document.State);
        BaseQueryBuilderViewModel builder = BuilderOver(document, pump);
        var openedForTheSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var saveRunStarted = new ManualResetEventSlim();
        int runs = 0;
        bool saveRanInTheGap = false;
        // The save's body waits for the load's open; the load's run, the first run to start,
        // waits for the save's own run, which starts after the save's write and its posts.
        document.AfterOpenForTests = () => openedForTheSave.TrySetResult();
        document.BeforeExecuteForTests = () =>
        {
            if (Interlocked.Increment(ref runs) == 1)
            {
                saveRanInTheGap = saveRunStarted.Wait(TimeSpan.FromSeconds(10));
            }
            else
            {
                saveRunStarted.Set();
            }
        };
        bool? saved = null;

        document.GateWorkOn(openedForTheSave.Task);
        builder.SaveToView(document, result => saved = result);
        document.GateWorkOn(Task.CompletedTask);
        document.Load();
        Settle(document, pump, () => saved is not null && document.State != BaseLoadState.Loading);
        Settle(document, pump, () => true);

        document.AfterOpenForTests = null;
        document.BeforeExecuteForTests = null;
        Assert.True(saveRanInTheGap, "premise: the save did not write between the load's open and its run");
        Assert.True(saved == true, $"the first view's save completed {saved?.ToString() ?? "never"}, not true");
        Assert.Equal(1, ViewsInTheFile(name));
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.Null(document.StateMessage);
        Assert.Single(document.Views);
        builder.Shutdown();
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), the round-5 delta pass's finding 1: a sort saved to the
    /// view rewrites the view's Slate state, so a superseded Save Sort to View publishes a
    /// changed view list. The operation that superseded it (here a sort on another column,
    /// applied while the save is in flight) must still publish its rows, its indicator and
    /// "Sorted by ...": a run started from the save's publication would bump the generation
    /// and discard all three. That run is only for a base a run ahead of the write left
    /// Failed.</summary>
    [Fact]
    public void ASortAppliedWhileASortSaveIsInFlightIsStillSaidAndShown()
    {
        const string name = "Sort In Flight.base";
        File.Copy(Path.Combine(_root, "Status.base"), Path.Combine(_root, name));
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the first sort");
        Settle(document, pump, () => document.SortState is not null);
        using var saveHeld = new ManualResetEventSlim();
        using var releaseTheSave = new ManualResetEventSlim();
        using var saveRunStarted = new ManualResetEventSlim();
        bool released = false;
        bool sortWaitedForTheSave = false;
        document.SaveSortHookForTests = () =>
        {
            saveHeld.Set();
            released = releaseTheSave.Wait(TimeSpan.FromSeconds(10));
        };
        // The new sort executes only once the save's own run has started, which follows the
        // save's posts, so the pump drains the save's publication before the sort's.
        document.BeforeExecuteForTests = saveRunStarted.Set;
        document.ExecuteFaultForTests = () =>
        {
            sortWaitedForTheSave = saveRunStarted.Wait(TimeSpan.FromSeconds(10));
            return null!;
        };
        _announced.Clear();

        document.SaveSortToView();
        Assert.True(saveHeld.Wait(TimeSpan.FromSeconds(10)), "premise: the save's body never reached its hook");
        Assert.True(document.ApplySortFromGrid(1, ascending: true), "premise: the base refused the sort applied during the save");
        releaseTheSave.Set();
        Settle(document, pump, () => true);
        Settle(document, pump, () => true);

        document.SaveSortHookForTests = null;
        document.BeforeExecuteForTests = null;
        document.ExecuteFaultForTests = null;
        Assert.True(released, "premise: the save's hook was not released within 10 s");
        Assert.True(sortWaitedForTheSave, "premise: the sort executed before the save's run started");
        Assert.Contains(_announced, e => e is A11yEvent.BaseSortedByColumn { Ascending: true });
        Assert.Equal((1, true), document.SortState);
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 3 and the owner's call: a sort save whose
    /// write was made or refused says so even when a newer command (here a sort on another
    /// column, applied while the save is in flight) superseded its publication, as a builder
    /// save does. An indexed write says the save's line; one that landed unindexed adds core's
    /// caveat, which nothing else would say, since that write raises no vault event; a refused
    /// one says it failed, or the sort would be lost unsaid. Each is said once, and the newer
    /// sort is still said and shown.</summary>
    [Theory]
    [InlineData("indexed")]
    [InlineData("landed")]
    [InlineData("failed")]
    public void ASortSaveANewerSortSupersededStillSaysItsOutcomeOnce(string outcome)
    {
        string name = $"Superseded Save {outcome}.base";
        File.Copy(Path.Combine(_root, "Status.base"), Path.Combine(_root, name));
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the first sort");
        Settle(document, pump, () => document.SortState is not null);
        using var saveHeld = new ManualResetEventSlim();
        using var releaseTheSave = new ManualResetEventSlim();
        using var saveRunStarted = new ManualResetEventSlim();
        bool released = false;
        bool sortWaitedForTheSave = outcome == "failed";
        document.SaveSortHookForTests = () =>
        {
            saveHeld.Set();
            released = releaseTheSave.Wait(TimeSpan.FromSeconds(10));
            if (outcome == "failed")
            {
                throw new VaultException.Io("the save was refused (test seam)");
            }
        };
        // A save that wrote posts its publication before its own run starts, so holding the new
        // sort's execute until then orders the two publications. A refused save runs nothing.
        document.BeforeExecuteForTests = saveRunStarted.Set;
        document.ExecuteFaultForTests = () =>
        {
            if (outcome != "failed")
            {
                sortWaitedForTheSave = saveRunStarted.Wait(TimeSpan.FromSeconds(10));
            }
            return null!;
        };
        _announced.Clear();

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(FaultAfterWrite, outcome == "landed" ? "Superseded Save landed" : null);
            try
            {
                document.SaveSortToView();
                Assert.True(saveHeld.Wait(TimeSpan.FromSeconds(10)), "premise: the save's body never reached its hook");
                Assert.True(document.ApplySortFromGrid(1, ascending: true), "premise: the base refused the sort applied during the save");
                releaseTheSave.Set();
                Settle(document, pump, () => true);
                Settle(document, pump, () => true);
            }
            finally
            {
                Environment.SetEnvironmentVariable(FaultAfterWrite, null);
            }
        }

        document.SaveSortHookForTests = null;
        document.BeforeExecuteForTests = null;
        document.ExecuteFaultForTests = null;
        Assert.True(released, "premise: the save's hook was not released within 10 s");
        Assert.True(sortWaitedForTheSave, "premise: the sort executed before the save's run started");
        Assert.Equal(
            outcome != "failed",
            File.ReadAllText(Path.Combine(_root, name)).Contains("direction: DESC", StringComparison.Ordinal));
        Type[] expected = outcome switch
        {
            "indexed" => [typeof(A11yEvent.BaseSortSavedToView)],
            "landed" => [typeof(A11yEvent.BaseSortSavedToView), typeof(A11yEvent.CreatePublishedUnindexed)],
            _ => [typeof(A11yEvent.BasesSortSaveFailed)],
        };
        Assert.Equal(expected, _announced.Where(e => e is not A11yEvent.BaseSortedByColumn).Select(e => e.GetType()));
        Assert.True(Assert.IsType<A11yEvent.BaseSortedByColumn>(
            Assert.Single(_announced, e => e is A11yEvent.BaseSortedByColumn)).Ascending);
        if (outcome != "failed")
        {
            Assert.IsType<A11yEvent.BaseSortedByColumn>(_announced[^1]);
        }
        Assert.Equal((1, true), document.SortState);
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 5 and the owner's call: a builder save of a
    /// view's filter is queued, and a newer command (a background refresh, or the reader's sort)
    /// runs before the save writes. That command ran the old definition and superseded the
    /// save's own run, so the base must run again: the rows must match the filter the reader was
    /// told is saved. The newer command keeps its own outcome: the sort is said once, and with
    /// the write indexed its indicator and order stand over the filtered rows. A landed write
    /// reopens the handle, which drops the sort and its indicator together. The reader's own
    /// Refresh still says "Base refreshed.", once, after the save's lines (Codex round 6). The
    /// re-run says nothing. Whether the write was indexed or landed unindexed.</summary>
    [Theory]
    [InlineData("refresh", false)]
    [InlineData("refresh", true)]
    [InlineData("sort", false)]
    [InlineData("sort", true)]
    [InlineData("user refresh", false)]
    [InlineData("user refresh", true)]
    public void ABuilderSaveANewerCommandRanAheadOfShowsTheSavedFiltersRows(string newer, bool landed)
    {
        string trigger = $"Overtaken Save {newer} {(landed ? "landed" : "indexed")}";
        string name = trigger + ".base";
        File.WriteAllText(
            Path.Combine(_root, name),
            "views:\n  - type: table\n    name: Main\n    order:\n      - file.name\n      - note.status\n");
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        int unfiltered = document.Result!.Rows.Length;
        BaseQueryBuilderViewModel builder = BuilderOver(document, pump);
        builder.AddCondition().Expression = "status == \"todo\"";
        bool? saved = null;
        Task refreshedByTheReader = Task.CompletedTask;
        // The save's body waits until the newer command executes, which it does under the FFI
        // lock, so the save writes only once that command has run.
        var newerRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        document.ExecuteFaultForTests = () =>
        {
            newerRan.TrySetResult();
            return null!;
        };
        _announced.Clear();

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(FaultAfterWrite, landed ? trigger : null);
            try
            {
                document.GateWorkOn(newerRan.Task);
                builder.SaveToView(document, result => saved = result);
                document.GateWorkOn(Task.CompletedTask);
                if (newer == "sort")
                {
                    Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the sort");
                }
                else if (newer == "user refresh")
                {
                    refreshedByTheReader = document.RefreshByUserAsync();
                }
                else
                {
                    document.Refresh();
                }
                Settle(document, pump, () => saved is not null && refreshedByTheReader.IsCompleted);
                // The re-run, and its publication.
                Settle(document, pump, () => true);
            }
            finally
            {
                Environment.SetEnvironmentVariable(FaultAfterWrite, null);
            }
        }

        document.ExecuteFaultForTests = null;
        Assert.True(saved == true, $"the builder save completed {saved?.ToString() ?? "never"}, not true");
        string[] shown = [.. document.Result!.Rows.Select(row => row.FilePath)];
        Assert.True(unfiltered > 2, "premise: the filter removes no row");
        string[] kept = ["note0.md", "note1.md"];
        Assert.Equal(kept, shown.Order(StringComparer.Ordinal));
        Assert.Equal(BaseLoadState.Ready, document.State);
        Type[] expected =
        [
            .. newer == "sort" ? new[] { typeof(A11yEvent.BaseSortedByColumn) } : [],
            typeof(A11yEvent.BasesBuilderSaved),
            .. landed ? new[] { typeof(A11yEvent.CreatePublishedUnindexed) } : [],
            .. newer == "user refresh" ? new[] { typeof(A11yEvent.BaseRefreshed) } : [],
        ];
        Assert.Equal(expected, _announced.Select(e => e.GetType()));
        bool sorted = newer == "sort" && !landed;
        (int, bool)? indicator = sorted ? (0, false) : null;
        Assert.Equal(indicator, document.SortState);
        if (sorted)
        {
            Assert.Equal(kept.Reverse(), shown);
        }
        builder.Shutdown();
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 7: a refresh ran ahead of a builder save's
    /// write and failed, and the run after the save succeeded. Both runs are the refresh's, so
    /// the failure must publish first, or the recovered rows keep a stale error until the next
    /// refresh. The failed run's post is held here until the later run has posted. A run posts
    /// under the FFI lock, so the save cannot write meanwhile, and the hold ends on its
    /// bound. When the refresh is the reader's own, "Base refreshed." is said once, after the
    /// save's line: the later run is part of the save's work, which that sentence waits for, so
    /// it is said of the recovered rows and not dropped for the first run's failure.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedRunAheadOfABuilderSaveNeverOutlastsTheRunAfterIt(bool byTheReader)
    {
        string name = $"Overtaken Failure {(byTheReader ? "reader" : "background")}.base";
        File.WriteAllText(
            Path.Combine(_root, name),
            "views:\n  - type: table\n    name: Main\n    order:\n      - file.name\n");
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        BaseQueryBuilderViewModel builder = BuilderOver(document, pump);
        builder.AddCondition().Expression = "status == \"todo\"";
        bool? saved = null;
        var failedRunStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var laterRunPosted = new ManualResetEventSlim();
        using var releaseTheFailure = new ManualResetEventSlim();
        int runs = 0;
        int failingThread = 0;
        bool released = false;
        Task refreshedByTheReader = Task.CompletedTask;
        document.ExecuteFaultForTests = () =>
        {
            if (Interlocked.Increment(ref runs) > 1)
            {
                return null!;
            }
            failedRunStarted.TrySetResult();
            Volatile.Write(ref failingThread, Environment.CurrentManagedThreadId);
            return new VaultException.Io("the run failed (test seam)");
        };
        pump.BeforePost = () =>
        {
            // The failing run's own next post, whatever another worker posts first.
            int here = Environment.CurrentManagedThreadId;
            if (Interlocked.CompareExchange(ref failingThread, 0, here) == here)
            {
                released = releaseTheFailure.Wait(TimeSpan.FromSeconds(10));
            }
            else if (Volatile.Read(ref runs) > 1)
            {
                laterRunPosted.Set();
            }
        };

        document.GateWorkOn(failedRunStarted.Task);
        builder.SaveToView(document, result => saved = result);
        document.GateWorkOn(Task.CompletedTask);
        _announced.Clear();
        if (byTheReader)
        {
            refreshedByTheReader = document.RefreshByUserAsync();
        }
        else
        {
            document.Refresh();
        }
        var bound = System.Diagnostics.Stopwatch.StartNew();
        while (!laterRunPosted.IsSet && bound.Elapsed < TimeSpan.FromSeconds(2))
        {
            pump.Drain();
            Thread.Sleep(5);
        }
        releaseTheFailure.Set();
        Settle(document, pump, () => saved is not null && refreshedByTheReader.IsCompleted);
        Settle(document, pump, () => true);

        pump.BeforePost = null;
        document.ExecuteFaultForTests = null;
        Assert.True(released, "premise: the failed run's post was not released within 10 s");
        Assert.True(saved == true, $"the builder save completed {saved?.ToString() ?? "never"}, not true");
        Assert.Equal(2, runs);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.Null(document.StateMessage);
        Assert.Equal(2, document.Result!.Rows.Length);
        Type[] expected = byTheReader
            ? [typeof(A11yEvent.BasesBuilderSaved), typeof(A11yEvent.BaseRefreshed)]
            : [typeof(A11yEvent.BasesBuilderSaved)];
        Assert.Equal(expected, _announced.Select(e => e.GetType()));
        builder.Shutdown();
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), the owner's call on the delta red team's M2: Save Sort to
    /// View is queued, and a newer command runs before the save writes: a refresh, as any change
    /// in the vault makes, the reader's own sort, or a switch to another view. The save was
    /// dropped unsaid. It writes the sort it was asked for into the view it was asked on, and
    /// says so. The newer command keeps what it did: a newer sort is still said, shown and
    /// indicated, and a view switch stands. Indexed or landed unindexed.</summary>
    [Theory]
    [InlineData("refresh", false)]
    [InlineData("refresh", true)]
    [InlineData("sort", false)]
    [InlineData("sort", true)]
    [InlineData("view", false)]
    [InlineData("view", true)]
    public void ASortSaveANewerCommandRanAheadOfIsStillSavedAndSaid(string newer, bool landed)
    {
        string trigger = $"Overtaken Sort Save {newer} {(landed ? "landed" : "indexed")}";
        string name = trigger + ".base";
        const string columns = "    order:\n      - file.name\n      - note.status\n";
        File.WriteAllText(
            Path.Combine(_root, name),
            "filters: 'status == \"todo\"'\nviews:\n  - type: table\n    name: Main\n" + columns
            + "  - type: table\n    name: Other\n" + columns);
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.True(document.ApplySortFromGrid(1, ascending: true), "premise: the base refused the first sort");
        Settle(document, pump, () => document.SortState is not null);
        // The save's body waits until the newer command executes, which it does under the FFI
        // lock, so the save writes only once that command has run.
        var newerRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        document.ExecuteFaultForTests = () =>
        {
            newerRan.TrySetResult();
            return null!;
        };
        _announced.Clear();

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(FaultAfterWrite, landed ? trigger : null);
            try
            {
                document.GateWorkOn(newerRan.Task);
                document.SaveSortToView();
                document.GateWorkOn(Task.CompletedTask);
                switch (newer)
                {
                    case "sort":
                        Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the newer sort");
                        break;
                    case "view":
                        document.SelectView(1);
                        break;
                    default:
                        document.Refresh();
                        break;
                }
                Settle(document, pump, () => true);
                Settle(document, pump, () => true);
            }
            finally
            {
                Environment.SetEnvironmentVariable(FaultAfterWrite, null);
            }
        }

        document.ExecuteFaultForTests = null;
        Assert.True(newerRan.Task.IsCompleted, "premise: the newer command never ran");
        Type[] expected =
        [
            .. newer == "sort" ? new[] { typeof(A11yEvent.BaseSortedByColumn) } : [],
            typeof(A11yEvent.BaseSortSavedToView),
            .. landed ? new[] { typeof(A11yEvent.CreatePublishedUnindexed) } : [],
        ];
        Assert.Equal(expected, _announced.Select(e => e.GetType()));
        Assert.True(_announced.OfType<A11yEvent.BaseSortSavedToView>().Single().Ascending);
        string content = File.ReadAllText(Path.Combine(_root, name));
        int sortAt = content.IndexOf("direction: ASC", StringComparison.Ordinal);
        Assert.True(
            sortAt > 0 && sortAt < content.IndexOf("name: Other", StringComparison.Ordinal),
            $"the sort was not written into the view it was saved on:\n{content}");
        Assert.DoesNotContain("direction: DESC", content, StringComparison.Ordinal);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.Equal(newer == "view" ? 1 : 0, document.ActiveViewIndex);
        (int, bool)? indicator = newer == "sort" ? (0, false) : null;
        Assert.Equal(indicator, document.SortState);
        string[] shown = [.. document.Result!.Rows.Select(row => row.FilePath)];
        string[] sorted = ["note1.md", "note0.md"];
        if (newer == "sort")
        {
            Assert.Equal(sorted, shown);
        }
        else
        {
            Assert.Equal(sorted.Order(StringComparer.Ordinal), shown.Order(StringComparer.Ordinal));
        }
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 15: a sort save lands unindexed and opens the
    /// base again on a definition another program has just changed. What the reader did since the
    /// save was asked for no longer fits it: the view they switched to is gone, or the columns
    /// behind the sort they applied moved. So the base loads again, and its view, rows and
    /// indicator are all the new definition's.</summary>
    [Theory]
    [InlineData("the active view is gone")]
    [InlineData("the sorted column moved")]
    public void ALandedSortSaveThatReopensAChangedBaseLoadsItAgain(string change)
    {
        string name = $"Changed Reopen {change}.base";
        string file = Path.Combine(_root, name);
        const string main = "  - type: table\n    name: Main\n    order:\n      - file.name\n      - note.status\n";
        const string moved = "  - type: table\n    name: Main\n    order:\n      - note.status\n      - file.name\n";
        const string other = "  - type: table\n    name: Other\n    order:\n      - file.name\n";
        bool viewGone = change == "the active view is gone";
        File.WriteAllText(file, "views:\n" + main + other);
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.True(document.ApplySortFromGrid(1, ascending: true), "premise: the base refused the first sort");
        Settle(document, pump, () => document.SortState is not null);
        document.ReopenFaultForTests = () =>
        {
            File.WriteAllText(file, "views:\n" + (viewGone ? main : moved + other));
            return null!;
        };
        var theSaveWorker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _announced.Clear();

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(FaultAfterWrite, "Changed Reopen");
            try
            {
                document.GateWorkOn(theSaveWorker.Task);
                document.SaveSortToView();
                document.GateWorkOn(Task.CompletedTask);
                if (viewGone)
                {
                    document.SelectView(1);
                    PumpUntil(pump, () => document.Result!.Columns.Length == 1, "the other view never showed");
                }
                else
                {
                    Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the newer sort");
                    PumpUntil(pump, () => document.SortState == (0, false), "the newer sort never showed");
                }
                theSaveWorker.SetResult();
                Settle(document, pump, () => _announced.Any(e => e is A11yEvent.CreatePublishedUnindexed));
                Settle(document, pump, () => document.State != BaseLoadState.Loading);
            }
            finally
            {
                theSaveWorker.TrySetResult();
                Environment.SetEnvironmentVariable(FaultAfterWrite, null);
            }
        }

        document.ReopenFaultForTests = null;
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.Equal(viewGone ? 1 : 2, document.Views.Count);
        Assert.Equal(0, document.ActiveViewIndex);
        Assert.Null(document.SortState);
        Assert.Equal(2, document.Result!.Columns.Length);
        Assert.True(document.ApplySortFromGrid(0, ascending: true), "the base refused a sort after it loaded again");
        Settle(document, pump, () => document.SortState == (0, true));
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 16: a builder save lands unindexed and opens
    /// the base again on a definition another program has just put there, while the reader asks
    /// for a second builder save. The second was made over the first definition, so nothing of
    /// it is written into the replacement: it is refused aloud, the builder keeps its draft, and
    /// the base loads the replacement.</summary>
    [Fact]
    public void ABuilderSaveIsNeverWrittenIntoADefinitionALandedReopenFound()
    {
        const string name = "Replaced Under Builder.base";
        const string replacement = "views:\n  - type: table\n    name: Theirs\n    order:\n      - file.name\n";
        string file = Path.Combine(_root, name);
        File.WriteAllText(file, "views:\n  - type: table\n    name: Main\n    order:\n      - file.name\n");
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        BaseQueryBuilderViewModel first = BuilderOver(document, pump);
        first.AddCondition().Expression = "status == \"todo\"";
        BaseQueryBuilderViewModel second = BuilderOver(document, pump);
        second.AddCondition().Expression = "status == \"done\"";
        using var theFirstReopens = new ManualResetEventSlim();
        using var releaseTheFirst = new ManualResetEventSlim();
        bool released = false;
        document.ReopenFaultForTests = () =>
        {
            File.WriteAllText(file, replacement);
            theFirstReopens.Set();
            released = releaseTheFirst.Wait(TimeSpan.FromSeconds(10));
            return null!;
        };
        bool? firstSaved = null;
        bool? secondSaved = null;
        _announced.Clear();

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(FaultAfterWrite, "Replaced Under Builder");
            try
            {
                first.SaveToView(document, result => firstSaved = result);
                Assert.True(theFirstReopens.Wait(TimeSpan.FromSeconds(10)), "premise: the first save never reopened the base");
                second.SaveToView(document, result => secondSaved = result);
                releaseTheFirst.Set();
                Settle(document, pump, () => firstSaved is not null && secondSaved is not null);
                Settle(document, pump, () => document.State != BaseLoadState.Loading);
            }
            finally
            {
                Environment.SetEnvironmentVariable(FaultAfterWrite, null);
            }
        }

        document.ReopenFaultForTests = null;
        Assert.True(released, "premise: the first save's reopen was not released within 10 s");
        Assert.True(firstSaved == true, $"the landed save completed {firstSaved}, not true");
        Assert.True(secondSaved == false, $"the save over the replaced definition completed {secondSaved}, not false");
        Assert.Equal(replacement, File.ReadAllText(file));
        Assert.Single(_announced, e => e is A11yEvent.BasesViewSaveFailed);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.Equal("Theirs", document.ActiveViewName);
        first.Shutdown();
        second.Shutdown();
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 15: two builder saves each add a view, and the
    /// first one's worker is held as it posts what it published. The second published both
    /// views, and the first then put its one view back over them, so the second view could not
    /// be picked. A save posts under the FFI lock, so the second cannot write meanwhile, and
    /// the hold ends on its bound.</summary>
    [Fact]
    public void AnOlderBuilderSavesViewsNeverReplaceANewerOnes()
    {
        const string name = "Two First Views.base";
        File.WriteAllText(Path.Combine(_root, name), string.Empty);
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        BaseQueryBuilderViewModel first = BuilderOver(document, pump);
        BaseQueryBuilderViewModel second = BuilderOver(document, pump);
        using var theFirstWrites = new ManualResetEventSlim();
        using var releaseTheFirst = new ManualResetEventSlim();
        int writes = 0;
        int firstWorker = 0;
        bool released = false;
        document.ApplyEditsHookForTests = _ =>
        {
            if (Interlocked.Increment(ref writes) == 1)
            {
                Volatile.Write(ref firstWorker, Environment.CurrentManagedThreadId);
                theFirstWrites.Set();
            }
        };
        pump.BeforePost = () =>
        {
            int here = Environment.CurrentManagedThreadId;
            if (Interlocked.CompareExchange(ref firstWorker, 0, here) == here)
            {
                released = releaseTheFirst.Wait(TimeSpan.FromSeconds(10));
            }
        };
        bool? firstSaved = null;
        bool? secondSaved = null;
        int results = 0;
        document.ResultPublished += (_, _) => results++;

        first.SaveToView(document, result => firstSaved = result);
        Assert.True(theFirstWrites.Wait(TimeSpan.FromSeconds(10)), "premise: the first save's body never reached its edit hook");
        second.SaveToView(document, result => secondSaved = result);
        var bound = System.Diagnostics.Stopwatch.StartNew();
        // Until the second save has published its views and its rows, which hold the same list.
        while ((secondSaved is null || results == 0) && bound.Elapsed < TimeSpan.FromSeconds(2))
        {
            pump.Drain();
            Thread.Sleep(5);
        }
        releaseTheFirst.Set();
        Settle(document, pump, () => firstSaved is not null && secondSaved is not null);
        Settle(document, pump, () => true);

        pump.BeforePost = null;
        document.ApplyEditsHookForTests = null;
        Assert.True(released, "premise: the first save's post was not released within 10 s");
        Assert.True(firstSaved == true && secondSaved == true, $"the saves completed {firstSaved} and {secondSaved}, not true and true");
        Assert.Equal(2, ViewsInTheFile(name));
        Assert.Equal(2, document.Views.Count);
        Assert.Equal(BaseLoadState.Ready, document.State);
        first.Shutdown();
        second.Shutdown();
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 14: a sort save finds a newer sort on the
    /// engine that is still to publish, and keeps it; a refresh asked for while the save writes
    /// then supersedes that sort before it publishes. The refresh's rows stood in the order of a
    /// sort never said or shown, under the older sort's indicator. The refresh's run goes back
    /// to the sort the indicator shows.</summary>
    [Fact]
    public void ASortSupersededWhileASaveKeepsItOrdersNoRows()
    {
        const string name = "Expired Sort.base";
        File.Copy(Path.Combine(_root, "Status.base"), Path.Combine(_root, name));
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.True(document.ApplySortFromGrid(1, ascending: true), "premise: the base refused the first sort");
        Settle(document, pump, () => document.SortState is not null);
        var theNewerSortRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        document.ExecuteFaultForTests = () =>
        {
            theNewerSortRan.TrySetResult();
            return null!;
        };
        // The save's reopen comes after it has read the engine's sort.
        using var saveReopens = new ManualResetEventSlim();
        using var releaseTheSave = new ManualResetEventSlim();
        bool released = false;
        document.ReopenFaultForTests = () =>
        {
            saveReopens.Set();
            released = releaseTheSave.Wait(TimeSpan.FromSeconds(10));
            return null!;
        };
        _announced.Clear();

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(FaultAfterWrite, "Expired Sort");
            try
            {
                document.GateWorkOn(theNewerSortRan.Task);
                document.SaveSortToView();
                document.GateWorkOn(Task.CompletedTask);
                Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the newer sort");
                // Nothing pumps, so the newer sort has run and not published.
                Assert.True(saveReopens.Wait(TimeSpan.FromSeconds(10)), "premise: the save never reopened the base");
                document.Refresh();
                releaseTheSave.Set();
                Settle(document, pump, () => true);
                Settle(document, pump, () => true);
            }
            finally
            {
                Environment.SetEnvironmentVariable(FaultAfterWrite, null);
            }
        }

        document.ExecuteFaultForTests = null;
        document.ReopenFaultForTests = null;
        Assert.True(released, "premise: the save's reopen was not released within 10 s");
        Type[] expected = [typeof(A11yEvent.BaseSortSavedToView), typeof(A11yEvent.CreatePublishedUnindexed)];
        Assert.Equal(expected, _announced.Select(e => e.GetType()));
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.NotEqual((0, false), document.SortState);
        string[] shown = [.. document.Result!.Rows.Select(row => row.FilePath)];
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(document.Result!.Rows.Select(row => row.FilePath), shown);
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 13: the base shows a sort, a builder save is
    /// writing, and the reader asks for another sort, which fails. The save landed unindexed and
    /// opened the base again, which dropped the shown sort and its indicator, so the failed sort
    /// has nothing to roll back to. It put the first sort back on the engine with no indicator,
    /// and every later refresh showed that hidden order.</summary>
    [Fact]
    public void ASortThatFailsAfterALandedReopenRestoresNoHiddenSort()
    {
        const string name = "Hidden Rollback.base";
        File.WriteAllText(
            Path.Combine(_root, name),
            "views:\n  - type: table\n    name: Main\n    order:\n      - file.name\n      - note.status\n");
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the first sort");
        Settle(document, pump, () => document.SortState is not null);
        BaseQueryBuilderViewModel builder = BuilderOver(document, pump);
        builder.AddCondition().Expression = "status == \"todo\"";
        using var saveHeld = new ManualResetEventSlim();
        using var releaseTheSave = new ManualResetEventSlim();
        bool released = false;
        document.ApplyEditsHookForTests = _ =>
        {
            saveHeld.Set();
            released = releaseTheSave.Wait(TimeSpan.FromSeconds(10));
        };
        int runs = 0;
        document.ExecuteFaultForTests = () => Interlocked.Increment(ref runs) == 1
            ? new VaultException.Io("the sort failed (test seam)")
            : null!;
        bool? saved = null;

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(FaultAfterWrite, "Hidden Rollback");
            try
            {
                builder.SaveToView(document, result => saved = result);
                Assert.True(saveHeld.Wait(TimeSpan.FromSeconds(10)), "premise: the save's body never reached its edit hook");
                Assert.True(document.ApplySortFromGrid(1, ascending: true), "premise: the base refused the second sort");
                releaseTheSave.Set();
                Settle(document, pump, () => saved is not null && Volatile.Read(ref runs) > 0);
                Settle(document, pump, () => true);
            }
            finally
            {
                Environment.SetEnvironmentVariable(FaultAfterWrite, null);
            }
        }

        document.ApplyEditsHookForTests = null;
        document.ExecuteFaultForTests = null;
        Assert.True(released, "premise: the save's hook was not released within 10 s");
        Assert.True(saved == true, $"the builder save completed {saved?.ToString() ?? "never"}, not true");
        Assert.Null(document.SortState);
        document.Refresh();
        Settle(document, pump, () => true);
        string[] shown = [.. document.Result!.Rows.Select(row => row.FilePath)];
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(document.Result!.Rows.Select(row => row.FilePath), shown);
        builder.Shutdown();
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 12: a sort save lands unindexed and opens the
    /// base again, where another program has just deleted the first of two views that share a
    /// name. Before the first save publishes, the reader saves the sort still shown once more.
    /// That sort was shown over the first handle, so the second save is refused aloud, never
    /// written into the namesake that now holds the view's index.</summary>
    [Fact]
    public void ASortSaveAskedBeforeALandedReopenPublishesIsNotWrittenIntoANamesake()
    {
        const string name = "Reopened Namesake.base";
        const string namesake = "  - type: table\n    name: Main\n    order:\n      - file.name\n";
        string file = Path.Combine(_root, name);
        File.WriteAllText(
            file,
            "views:\n  - type: table\n    name: Main\n    filters: 'status == \"todo\"'\n"
            + "    order:\n      - file.name\n" + namesake);
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the sort");
        Settle(document, pump, () => document.SortState is not null);
        int opens = document.OpensForTests;
        document.ReopenFaultForTests = () =>
        {
            File.WriteAllText(file, "views:\n" + namesake);
            return null!;
        };
        _announced.Clear();

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(FaultAfterWrite, "Reopened Namesake");
            try
            {
                document.SaveSortToView();
                // Nothing pumps, so the first save's publication waits.
                var bound = System.Diagnostics.Stopwatch.StartNew();
                while (document.OpensForTests == opens)
                {
                    Assert.True(bound.Elapsed < TimeSpan.FromSeconds(30), "premise: the first save never opened the base again within 30 s");
                    Thread.Sleep(5);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(FaultAfterWrite, null);
            }
        }
        Assert.NotNull(document.SortState);
        document.SaveSortToView();
        Settle(document, pump, () => true);
        Settle(document, pump, () => true);

        document.ReopenFaultForTests = null;
        Type[] expected =
        [
            typeof(A11yEvent.BaseSortSavedToView),
            typeof(A11yEvent.CreatePublishedUnindexed),
            typeof(A11yEvent.BasesSortSaveFailed),
        ];
        Assert.Equal(expected, _announced.Select(e => e.GetType()));
        Assert.Equal("views:\n" + namesake, File.ReadAllText(file));
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), the M2 red team: only a sort the reader was shown outlasts
    /// a sort save it ran ahead of. In the first case a refresh supersedes the newer sort before
    /// it publishes. In the second a further sort does, and fails, so the engine is rolled back
    /// to the sort on the indicator. Either way the newer sort was never said or shown, and the
    /// save put it back: the rows stood in its order under the older sort's indicator. After the
    /// save no sort is indicated, and the rows are those a fresh load shows.</summary>
    [Theory]
    [InlineData("a refresh")]
    [InlineData("a failed sort")]
    public void ASortNeverShownIsNotKeptByASortSaveItRanAheadOf(string replacedBy)
    {
        string name = $"Unshown Sort {replacedBy}.base";
        File.Copy(Path.Combine(_root, "Status.base"), Path.Combine(_root, name));
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.True(document.ApplySortFromGrid(1, ascending: true), "premise: the base refused the first sort");
        Settle(document, pump, () => document.SortState is not null);
        var theReplacementRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var theSortRuns = new ManualResetEventSlim();
        using var theReplacementAsked = new ManualResetEventSlim();
        bool released = false;
        int runs = 0;
        document.ExecuteFaultForTests = () =>
        {
            switch (Interlocked.Increment(ref runs))
            {
                case 1:
                    // The newer sort executes until the command that replaces it is asked for;
                    // nothing pumps meanwhile, so its publication finds itself superseded.
                    theSortRuns.Set();
                    released = theReplacementAsked.Wait(TimeSpan.FromSeconds(10));
                    return null!;
                case 2:
                    theReplacementRan.TrySetResult();
                    return replacedBy == "a failed sort"
                        ? new VaultException.Io("the sort failed (test seam)")
                        : null!;
                default:
                    return null!;
            }
        };
        _announced.Clear();

        document.GateWorkOn(theReplacementRan.Task);
        document.SaveSortToView();
        document.GateWorkOn(Task.CompletedTask);
        Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the newer sort");
        Assert.True(theSortRuns.Wait(TimeSpan.FromSeconds(10)), "premise: the newer sort never ran");
        if (replacedBy == "a refresh")
        {
            document.Refresh();
        }
        else
        {
            Assert.True(document.ApplySortFromGrid(0, ascending: true), "premise: the base refused the sort that fails");
        }
        theReplacementAsked.Set();
        Settle(document, pump, () => true);
        Settle(document, pump, () => true);

        document.ExecuteFaultForTests = null;
        Assert.True(released, "premise: the newer sort was not released within 10 s");
        Assert.True(theReplacementRan.Task.IsCompleted, "premise: the replacing command never ran");
        Assert.IsType<A11yEvent.BaseSortSavedToView>(Assert.Single(_announced));
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.Null(document.SortState);
        string[] shown = [.. document.Result!.Rows.Select(row => row.FilePath)];
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(document.Result!.Rows.Select(row => row.FilePath), shown);
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 10: the reader saves one sort, then applies
    /// and saves another, and the first save's worker is late. The saves are written in the
    /// order they were asked for, whichever worker comes first, so the file and the rows hold
    /// the second sort, and the reader hears each save once, in that order. The late worker
    /// wrote the first sort over the second.</summary>
    [Fact]
    public void TwoSortSavesAreWrittenInTheOrderTheyWereAskedFor()
    {
        const string name = "Two Sort Saves.base";
        string file = Path.Combine(_root, name);
        File.Copy(Path.Combine(_root, "Status.base"), file);
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.True(document.ApplySortFromGrid(1, ascending: true), "premise: the base refused the first sort");
        Settle(document, pump, () => document.SortState is not null);
        var theFirstWorker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _announced.Clear();

        try
        {
            document.GateWorkOn(theFirstWorker.Task);
            document.SaveSortToView();
            document.GateWorkOn(Task.CompletedTask);
            Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the second sort");
            PumpUntil(pump, () => document.SortState == (0, false), "the second sort never published");
            document.SaveSortToView();
            PumpUntil(pump, () => _announced.Any(e => e is A11yEvent.BaseSortSavedToView), "the second save's worker saved nothing");
        }
        finally
        {
            theFirstWorker.TrySetResult();
        }
        Settle(document, pump, () => true);
        Settle(document, pump, () => true);

        Assert.Collection(
            _announced,
            e => Assert.IsType<A11yEvent.BaseSortedByColumn>(e),
            e => Assert.True(Assert.IsType<A11yEvent.BaseSortSavedToView>(e).Ascending),
            e => Assert.False(Assert.IsType<A11yEvent.BaseSortSavedToView>(e).Ascending));
        string content = File.ReadAllText(file);
        Assert.Contains("direction: DESC", content, StringComparison.Ordinal);
        Assert.DoesNotContain("direction: ASC", content, StringComparison.Ordinal);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.Null(document.SortState);
        string[] sorted = ["note1.md", "note0.md"];
        Assert.Equal(sorted, document.Result!.Rows.Select(row => row.FilePath));
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955), the same call: Save Sort to View is queued, and a load, as
    /// Refresh and a rescan start, opens the base again before the save writes. The save writes
    /// through the new handle when its view is still there. When another program replaced the
    /// view, or the file no longer opens, nothing is written and the reader hears that the sort
    /// could not be saved, once, where the save was dropped unsaid. Two views may share a name:
    /// when the one saved was deleted and its namesake took its place, the save is refused too,
    /// never written into the namesake (Codex round 11). Nor is it written into a view of the
    /// same name, the only one of it, that another program put in its place (round 14).</summary>
    [Theory]
    [InlineData("the same view")]
    [InlineData("a replacement")]
    [InlineData("another view")]
    [InlineData("a namesake")]
    [InlineData("no open")]
    public void ASortSaveABaseReloadRanAheadOfIsSavedOrSaidToHaveFailed(string reopened)
    {
        string name = $"Reloaded Sort Save {reopened}.base";
        string file = Path.Combine(_root, name);
        const string namesake = "  - type: table\n    name: Main\n    order:\n      - file.name\n";
        if (reopened == "a namesake")
        {
            File.WriteAllText(
                file,
                "views:\n  - type: table\n    name: Main\n    filters: 'status == \"todo\"'\n"
                + "    order:\n      - file.name\n" + namesake);
        }
        else
        {
            File.Copy(Path.Combine(_root, "Status.base"), file);
        }
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.Equal(BaseLoadState.Ready, document.State);
        Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the sort");
        Settle(document, pump, () => document.SortState is not null);
        if (reopened is "a namesake" or "a replacement")
        {
            File.WriteAllText(file, "views:\n" + namesake);
        }
        else if (reopened == "another view")
        {
            File.WriteAllText(file, File.ReadAllText(file).Replace("name: Main", "name: Replaced", StringComparison.Ordinal));
        }
        string before = File.ReadAllText(file);
        var reloadAtTheOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        document.BeforeOpenForTests = () =>
        {
            // Under the FFI lock, so the save's body runs only after this load's open.
            reloadAtTheOpen.TrySetResult();
            if (reopened == "no open")
            {
                throw new VaultException.Io("the open was refused (test seam)");
            }
        };
        _announced.Clear();

        document.GateWorkOn(reloadAtTheOpen.Task);
        document.SaveSortToView();
        document.GateWorkOn(Task.CompletedTask);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Settle(document, pump, () => true);

        document.BeforeOpenForTests = null;
        bool saved = reopened == "the same view";
        Type[] expected = [saved ? typeof(A11yEvent.BaseSortSavedToView) : typeof(A11yEvent.BasesSortSaveFailed)];
        Assert.Equal(expected, _announced.Select(e => e.GetType()));
        string content = File.ReadAllText(file);
        if (saved)
        {
            Assert.Contains("direction: DESC", content, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(before, content);
        }
        Assert.Equal(reopened == "no open" ? BaseLoadState.Failed : BaseLoadState.Ready, document.State);
        Assert.Null(document.SortState);
        document.Shutdown();
    }

    /// <summary>Plan 47 CB-46 (#1955): a sort save still writing when its document shuts down
    /// (its tab closed, or the vault) says nothing, whatever its write did. A guard: the
    /// shutdown moves the generation as a newer command does, and only the shutdown silences
    /// the save.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASortSaveStillWritingAtItsShutdownSaysNothing(bool refused)
    {
        string name = $"Shutdown Save {(refused ? "refused" : "written")}.base";
        File.Copy(Path.Combine(_root, "Status.base"), Path.Combine(_root, name));
        var pump = new PumpSynchronizationContext();
        BaseDocumentViewModel document = NewAsyncDocument(pump, name);
        document.Load();
        Settle(document, pump, () => document.State != BaseLoadState.Loading);
        Assert.True(document.ApplySortFromGrid(0, ascending: false), "premise: the base refused the first sort");
        Settle(document, pump, () => document.SortState is not null);
        using var saveHeld = new ManualResetEventSlim();
        using var releaseTheSave = new ManualResetEventSlim();
        bool released = false;
        document.SaveSortHookForTests = () =>
        {
            saveHeld.Set();
            released = releaseTheSave.Wait(TimeSpan.FromSeconds(10));
            if (refused)
            {
                throw new VaultException.Io("the save was refused (test seam)");
            }
        };
        _announced.Clear();

        document.SaveSortToView();
        Assert.True(saveHeld.Wait(TimeSpan.FromSeconds(10)), "premise: the save's body never reached its hook");
        document.Shutdown();
        releaseTheSave.Set();
        Settle(document, pump, () => document.WhenHandleClosed().IsCompleted);

        Assert.True(released, "premise: the save's hook was not released within 10 s");
        Assert.Equal(
            !refused,
            File.ReadAllText(Path.Combine(_root, name)).Contains("direction: DESC", StringComparison.Ordinal));
        Assert.Empty(_announced);
    }

    /// <summary>Drains the pump alone until <paramref name="done"/> holds, within a bound: for
    /// a fact that holds one of the document's workers back.</summary>
    private static void PumpUntil(PumpSynchronizationContext pump, Func<bool> done, string failure)
    {
        var bound = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            pump.Drain();
            if (done())
            {
                return;
            }
            Assert.True(bound.Elapsed < TimeSpan.FromSeconds(30), $"premise: {failure} within 30 s");
            Thread.Sleep(10);
        }
    }

    /// <summary>Drains the document's worker and the pump until <paramref name="done"/>
    /// holds, within a bound, on the calling thread.</summary>
    private static void Settle(BaseDocumentViewModel document, PumpSynchronizationContext pump, Func<bool> done)
    {
        var bound = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            Assert.True(document.DrainForTests().Wait(TimeSpan.FromSeconds(30)), "the document's work did not drain within 30 s");
            pump.Drain();
            if (done())
            {
                return;
            }
            Assert.True(bound.Elapsed < TimeSpan.FromSeconds(30), "the document did not settle within 30 s");
            Thread.Sleep(10);
        }
    }

    /// <summary>The builder's command route over an asynchronous <paramref name="document"/>:
    /// its view's edit JSON through the document, then the edit-context builder.</summary>
    private BaseQueryBuilderViewModel BuilderOver(BaseDocumentViewModel document, PumpSynchronizationContext pump)
    {
        string? json = null;
        string? failure = null;
        bool answered = false;
        document.ViewEditQueryJson(
            document.ActiveViewIndex,
            (fetched, error) =>
            {
                (json, failure) = (fetched, error);
                answered = true;
            });
        Settle(document, pump, () => answered);
        Assert.True(json is not null, $"premise: ViewEditQueryJson failed: {failure}");
        return BaseQueryBuilderViewModel.ForView(
            _session, json!, document.Path, document.ActiveViewIndex,
            _announced.Add, synchronousForTests: true);
    }

    /// <summary>The views the definition on disk holds, read through a handle of its own.</summary>
    private int ViewsInTheFile(string name)
    {
        ulong handle = _session.OpenBase(name);
        try
        {
            return _session.BaseViews(handle).Length;
        }
        finally
        {
            _session.CloseBase(handle);
        }
    }

    // --- The shared YAML quoter ---

    [Fact]
    public void QuoteYamlStringEscapesControlCharactersForReal()
    {
        string yaml = BaseDocumentViewModel.SlateSortYaml("weird\nid\twith\rchars", true);

        // Exactly the two structural lines — the first cut's no-op
        // Replaces let the raw control characters break the fragment.
        Assert.Equal(2, yaml.Split('\n').Length);
        Assert.Contains("\\n", yaml, StringComparison.Ordinal);
        Assert.Contains("\\t", yaml, StringComparison.Ordinal);
        Assert.Contains("\\r", yaml, StringComparison.Ordinal);
    }

    private sealed class PumpSynchronizationContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = [];

        /// <summary>Runs on the posting thread before a post is queued.</summary>
        internal Action? BeforePost { get; set; }

        public override void Post(SendOrPostCallback callback, object? state)
        {
            BeforePost?.Invoke();
            _queue.Enqueue((callback, state));
        }

        public void Drain()
        {
            while (_queue.TryDequeue(out var work))
            {
                work.Callback(work.State);
            }
        }
    }
}
