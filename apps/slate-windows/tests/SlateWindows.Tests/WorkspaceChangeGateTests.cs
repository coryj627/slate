// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using System.Windows.Threading;
using SlateWindows.Bases;
using SlateWindows.Commands;
using SlateWindows.Templates;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46, 46-51b part 2 (#2190; the owner's answer of 2026-12-25,
/// "Say wait"): the workspace's structural presses join part 1's gate. While
/// a rename runs, a template's create and its picker, History's Restore As
/// and Recover As, a base's export, Save As Base, the Queries registry's
/// presses and New query each say "Wait for the current file operation to
/// finish." and change nothing; once the rename ends the same press runs. Each fact acts from inside the rename, in the sidebar's
/// <c>BeforeStructuralCommitForTesting</c>, as part 1's facts do. The seam
/// acts and records; nothing in it waits.
/// </summary>
/// <remarks>
/// The workspace's gate members are new, so the facts reach the gate only
/// through what the app already has: the commands, the history's commits,
/// the builder's saves and the palette. They build on the code before the
/// gate and fail there on what the presses do.
/// </remarks>
public sealed class WorkspaceChangeGateTests
{
    private const string Busy = "Wait for the current file operation to finish.";

    /// <summary>The template flow's Create, pressed twice inside a rename:
    /// two wait lines, no note, and the flow stays up with the name as typed
    /// and no error; after the rename the same press creates the note. Red at
    /// the base, where the note is made inside the change and the flow
    /// closes.</summary>
    [Fact]
    public void ATemplateCreateDuringAChangeWritesNothingAndSaysWait() => RunSta(() =>
    {
        using var rig = new Rig();
        WorkspaceViewModel workspace = rig.Workspace;
        workspace.OpenTemplatePicker();
        TemplatePickerViewModel picker = Assert.IsType<TemplatePickerViewModel>(workspace.TemplatePickerSheet);
        picker.ActivateCommand.Execute(Assert.Single(picker.Rows, row => row.Name == "Plain"));
        TemplateFlowViewModel flow = Assert.IsType<TemplateFlowViewModel>(workspace.TemplateFlowSheet);
        Assert.True(flow.Step == TemplateFlowStep.Name, $"premise: Plain's flow opened at {flow.Step}, not at its name");
        int said = -1;
        bool madeDuring = true;
        TemplateFlowViewModel? sheetDuring = null;
        string nameDuring = string.Empty;
        string? errorDuring = "unread";

        rig.DuringARename(() =>
        {
            int before = rig.BusyCount();
            flow.NoteName = "Fresh";
            flow.CreateCommand.Execute(null);
            flow.CreateCommand.Execute(null);
            said = rig.BusyCount() - before;
            madeDuring = rig.Has("Fresh.md");
            sheetDuring = workspace.TemplateFlowSheet;
            nameDuring = flow.NoteName;
            errorDuring = flow.ValidationError;
        });

        Assert.False(madeDuring, "the template's Create wrote Fresh.md inside the change");
        Assert.Equal(2, said);
        Assert.Same(flow, sheetDuring);
        Assert.Equal("Fresh", nameDuring);
        Assert.Null(errorDuring);

        flow.CreateCommand.Execute(null);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => workspace.SavesIdle, TimeSpan.FromSeconds(30)),
            "the create's open never settled");
        Assert.True(rig.Has("Fresh.md"), "after the change the same Create wrote nothing");
        Assert.Null(workspace.TemplateFlowSheet);
    });

    /// <summary>New from template (the command Ctrl+Shift+N runs, and the
    /// picker's open it calls) inside a rename: two wait lines, no picker and
    /// no flow, and the window's admission is never asked; after the rename
    /// the command opens the picker. Red at the base, where the picker opens
    /// inside the change.</summary>
    [Fact]
    public void NewFromTemplateDuringAChangeSaysWaitAndOpensNothing() => RunSta(() =>
    {
        using var rig = new Rig();
        WorkspaceViewModel workspace = rig.Workspace;
        int admissions = 0;
        workspace.TemplateOpenAdmission = () =>
        {
            admissions++;
            return true;
        };
        int said = -1;
        int admissionsDuring = -1;
        TemplatePickerViewModel? pickerDuring = null;
        TemplateFlowViewModel? flowDuring = null;

        rig.DuringARename(() =>
        {
            int before = rig.BusyCount();
            workspace.OpenTemplatePicker();
            workspace.NewFromTemplateCommand.Execute(null);
            said = rig.BusyCount() - before;
            admissionsDuring = admissions;
            pickerDuring = workspace.TemplatePickerSheet;
            flowDuring = workspace.TemplateFlowSheet;
        });

        Assert.Null(pickerDuring);
        Assert.Null(flowDuring);
        Assert.Equal(0, admissionsDuring);
        Assert.Equal(2, said);

        workspace.NewFromTemplateCommand.Execute(null);
        Assert.NotNull(workspace.TemplatePickerSheet);
        Assert.Equal(1, admissions);
        workspace.CancelTemplateFlow();
    });

    /// <summary>History's Restore As (a saved state of h.md) and Recover As
    /// (the deleted gone.md) inside a rename: each answers at once with the
    /// wait line, which the row shows and focuses as it does a taken path, and
    /// nothing is said or written. After the rename the same Restore As writes
    /// its copy. The in-place Restore and Recover run as today; they say wait
    /// under a moving folder from 46-51c. Red at the base, where both run
    /// inside the change and answer later.</summary>
    [Fact]
    public void RestoreAsAndRecoverAsDuringAChangeSayWhyAndWriteNothing() => RunSta(() =>
    {
        using var rig = new Rig();
        WorkspaceViewModel workspace = rig.Workspace;
        workspace.OpenPath("h.md");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => workspace.History.Path == "h.md", TimeSpan.FromSeconds(20)),
            $"premise: the history shows {workspace.History.Path ?? "nothing"}, not h.md");
        var answers = new ConcurrentQueue<string>();
        string[] during = [];
        int said = -1;
        string? historyDuring = "unread";

        rig.DuringARename(() =>
        {
            historyDuring = workspace.History.Path;
            int before = rig.BusyCount();
            workspace.CommitRestoreAsVersion(
                rig.OldestVersion, "a date", "h-copy.md", (ok, refusal) => answers.Enqueue($"restore as: {ok}, {refusal}"));
            workspace.CommitRestoreAsDeleted(
                "gone.md", "gone-copy.md", (ok, refusal) => answers.Enqueue($"recover as: {ok}, {refusal}"));
            during = [.. answers];
            said = rig.BusyCount() - before;
        });
        Assert.True(
            historyDuring == "h.md",
            $"premise: inside the change the history showed {historyDuring ?? "nothing"}, not h.md");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => answers.Count == 2 && workspace.SavesIdle, TimeSpan.FromSeconds(30)),
            $"premise: the two answers never came ({string.Join("; ", answers)})");

        Assert.Equal([$"restore as: False, {Busy}", $"recover as: False, {Busy}"], during);
        Assert.Equal(0, said);
        Assert.False(rig.Has("h-copy.md"), "Restore As wrote h-copy.md during the change");
        Assert.False(rig.Has("gone-copy.md"), "Recover As wrote gone-copy.md during the change");

        var after = new ConcurrentQueue<(bool Ok, string? Refusal)>();
        workspace.CommitRestoreAsVersion(rig.OldestVersion, "a date", "h-copy.md", (ok, refusal) => after.Enqueue((ok, refusal)));
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !after.IsEmpty && workspace.SavesIdle, TimeSpan.FromSeconds(30)),
            "after the change Restore As never answered");
        Assert.Equal((true, (string?)null), Assert.Single(after));
        Assert.True(rig.Has("h-copy.md"), "after the change Restore As wrote no copy");
    });

    /// <summary>A base's CSV and Markdown exports inside a rename: two wait
    /// lines, said before the scope question or the save dialog; after the
    /// rename the same export asks for its path. Red at the base, where the
    /// exports ask inside the change.</summary>
    [Fact]
    public void ABaseExportDuringAChangeSaysWaitBeforeItAsksAnything() => RunSta(() =>
    {
        using var rig = new Rig();
        WorkspaceViewModel workspace = rig.Workspace;
        rig.OpenTheBase();
        int scopes = 0;
        int picks = 0;
        workspace.BasesExportScopePrompt = _ =>
        {
            scopes++;
            return WorkspaceViewModel.BasesExportScope.All;
        };
        workspace.PickBasesExportDestination = (_, _) =>
        {
            picks++;
            return null;
        };
        int said = -1;
        string asked = "unread";
        bool baseShownDuring = false;

        rig.DuringARename(() =>
        {
            baseShownDuring = workspace.ActiveBaseDocument is { State: BaseLoadState.Ready };
            int before = rig.BusyCount();
            workspace.BasesExportCsvCommand.Execute(null);
            workspace.BasesExportMarkdownCommand.Execute(null);
            said = rig.BusyCount() - before;
            asked = $"scope asked {scopes}, path asked {picks}";
        });

        Assert.True(baseShownDuring, "premise: inside the change the active tab showed no ready base");
        Assert.Equal("scope asked 0, path asked 0", asked);
        Assert.Equal(2, said);

        workspace.BasesExportCsvCommand.Execute(null);
        Assert.Equal(1, picks);
    });

    /// <summary>Save As Base inside a rename: refused inline with the wait
    /// line, as an empty or a wrong path is, and not said; the builder stays
    /// and no file is written. After the rename the same save writes the base.
    /// Red at the base, where the base is written inside the change.</summary>
    [Fact]
    public void SaveAsBaseDuringAChangeKeepsTheBuilderAndShowsWhy() => RunSta(() =>
    {
        using var rig = new Rig();
        WorkspaceViewModel workspace = rig.Workspace;
        workspace.BasesNewQueryCommand.Execute(null);
        BaseQueryBuilderViewModel builder = Assert.IsType<BaseQueryBuilderViewModel>(workspace.BaseQueryBuilderSheet);
        bool saved = true;
        string errorDuring = "unread";
        BaseQueryBuilderViewModel? sheetDuring = null;
        bool writtenDuring = true;
        int said = -1;

        rig.DuringARename(() =>
        {
            int before = rig.BusyCount();
            saved = builder.SaveAsBase("Saved.base");
            errorDuring = builder.SaveError;
            sheetDuring = workspace.BaseQueryBuilderSheet;
            writtenDuring = rig.Has("Saved.base");
            said = rig.BusyCount() - before;
        });

        Assert.False(saved, "Save As Base saved inside the change");
        Assert.False(writtenDuring, "Save As Base wrote Saved.base inside the change");
        Assert.Equal(Busy, errorDuring);
        Assert.Same(builder, sheetDuring);
        Assert.Equal(0, said);

        Assert.True(builder.SaveAsBase("Saved.base"), $"after the change Save As Base did not save: {builder.SaveError}");
        Assert.True(rig.Has("Saved.base"), "after the change Save As Base wrote nothing");
        Assert.Equal(string.Empty, builder.SaveError);
    });

    /// <summary>Save to View inside a rename: refused inline with the wait
    /// line, as Save As Base is, and not said; the builder stays and the view
    /// is not written. After the rename the same save writes the view's
    /// filter. The refused save's file is read once the base's own work has
    /// ended: a save the gate let through writes on the base's worker, so a
    /// read with no wait came first and found the file unchanged whatever the
    /// gate did. The second save's file is read once that save has said it
    /// saved: the line comes in the write's own completion, after the write
    /// and after the refusal is cleared. A read while the file changed met
    /// the write's own handle on it, and one just after the write came before
    /// the refusal was cleared.
    /// Red at the base, and with the gate taken out, on the file: the view's
    /// filter is written inside the change, and no refusal shows.</summary>
    [Fact]
    public void SaveToViewDuringAChangeKeepsTheBuilderAndShowsWhy() => RunSta(() =>
    {
        using var rig = new Rig();
        WorkspaceViewModel workspace = rig.Workspace;
        rig.OpenTheBase();
        workspace.BasesEditViewFiltersCommand.Execute(null);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => workspace.BaseQueryBuilderSheet is not null),
            "premise: Edit View Filters opened no builder");
        BaseQueryBuilderViewModel builder = workspace.BaseQueryBuilderSheet!;
        Assert.True(builder.Context.ViewPath == "Notes.base", $"premise: the builder edits {builder.Context.ViewPath ?? "no view"}");
        Assert.True(builder.ConditionRows.All(row => !row.IsPreserved), "premise: the view's draft holds a preserved filter");
        BaseDocumentViewModel? document = workspace.ActiveBaseDocument;
        Assert.True(document is not null, "premise: Notes.base's tab has no base document");
        builder.AddCondition().Expression = "file.hasTag(\"held\")";
        string notes = Path.Combine(rig.Root, "Notes.base");
        string before = File.ReadAllText(notes);
        string errorDuring = "unread";
        BaseQueryBuilderViewModel? sheetDuring = null;
        int said = -1;
        bool baseShownDuring = false;

        rig.DuringARename(() =>
        {
            baseShownDuring = ReferenceEquals(workspace.ActiveBaseDocument, document);
            int heard = rig.BusyCount();
            workspace.BuilderSaveToView();
            errorDuring = builder.SaveError;
            sheetDuring = workspace.BaseQueryBuilderSheet;
            said = rig.BusyCount() - heard;
        });
        Assert.True(baseShownDuring, "premise: inside the change the active tab showed another base or none");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => document.PendingWorkForTests == 0),
            "the base's work never ended, so its file cannot be read for the save yet");

        Assert.Equal(before, File.ReadAllText(notes));
        Assert.Equal(Busy, errorDuring);
        Assert.Same(builder, sheetDuring);
        Assert.Equal(0, said);

        int from = rig.Announced.Count;
        workspace.BuilderSaveToView();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => rig.Announced.Skip(from).OfType<A11yEvent.BasesBuilderSaved>().Any()),
            $"after the change Save to View never said it saved: {builder.SaveError}");
        Assert.Equal(string.Empty, builder.SaveError);
        Assert.Contains("held", File.ReadAllText(notes), StringComparison.Ordinal);
    });

    /// <summary>The Queries registry and the builder inside a rename: each
    /// press says the wait line once and changes nothing, neither a saved
    /// query nor a dashboard nor a file, nor the builder or the dashboard
    /// editor that is open. Red at the base, where each press runs inside the
    /// change and says nothing of it.</summary>
    [Fact]
    public void TheQueriesRegistryAndTheBuilderSayWaitDuringAChange() => RunSta(() =>
    {
        using var rig = new Rig();
        WorkspaceViewModel workspace = rig.Workspace;
        VaultSession session = rig.Session;
        workspace.OpenDashboardEditor(null);
        DashboardEditorViewModel draft = Assert.IsType<DashboardEditorViewModel>(workspace.DashboardEditorSheet);
        draft.Sections.Add(new DashboardEditorSection(rig.SavedQueryId, "All notes"));
        draft.Name = "Board";
        workspace.SaveDashboardEditor();
        Assert.True(workspace.DashboardEditorSheet is null, "premise: the dashboard Board was not saved");
        string dashboardId = Assert.Single(session.ListDashboards(), dashboard => dashboard.Name == "Board").Id;
        workspace.EditSavedQueryInBuilder(rig.SavedQueryId);
        BaseQueryBuilderViewModel builder = Assert.IsType<BaseQueryBuilderViewModel>(workspace.BaseQueryBuilderSheet);
        workspace.OpenDashboardEditor(dashboardId);
        DashboardEditorViewModel editor = Assert.IsType<DashboardEditorViewModel>(workspace.DashboardEditorSheet);

        string Witness() => string.Join(
            " | ",
            string.Join(",", session.ListSavedQueries().Select(query => $"{query.Id}:{query.Name}").Order(StringComparer.Ordinal)),
            string.Join(",", session.ListDashboards().Select(dashboard => $"{dashboard.Id}:{dashboard.Name}").Order(StringComparer.Ordinal)),
            string.Join(",", Entries(rig.Root)),
            ReferenceEquals(workspace.BaseQueryBuilderSheet, builder) ? "the same builder" : "another builder",
            ReferenceEquals(workspace.DashboardEditorSheet, editor) ? "the same editor" : "another editor");

        (string Row, Action Press)[] rows =
        [
            ("save as saved query", () => builder.SaveAsSavedQuery("Second", description: null)),
            ("update saved query", () => workspace.BuilderUpdateSavedQuery()),
            ("rename saved query", () => workspace.RenameSavedQuery(rig.SavedQueryId, "Renamed")),
            ("export saved query as base", () => workspace.ExportSavedQueryAsBase(rig.SavedQueryId, "Exported.base")),
            ("edit saved query in builder", () => workspace.EditSavedQueryInBuilder(rig.SavedQueryId)),
            ("new query", () => workspace.BasesNewQueryCommand.Execute(null)),
            ("open dashboard editor", () => workspace.OpenDashboardEditor(dashboardId)),
            ("save dashboard", () => workspace.SaveDashboardEditor()),
            ("delete dashboard", () => workspace.DeleteDashboard(dashboardId)),
            ("delete saved query", () => workspace.DeleteSavedQuery(rig.SavedQueryId)),
        ];
        var heard = new List<string>();

        rig.DuringARename(() =>
        {
            foreach ((string name, Action press) in rows)
            {
                int before = rig.BusyCount();
                string witness = Witness();
                try
                {
                    press();
                }
                catch (Exception thrown)
                {
                    heard.Add($"{name}: threw {thrown.GetType().Name}");
                    continue;
                }
                heard.Add($"{name}: said wait {rig.BusyCount() - before}, changed {Witness() != witness}");
            }
        });

        Assert.Equal(rows.Select(row => $"{row.Row}: said wait 1, changed False").ToArray(), heard);
    });

    /// <summary>The palette's rows for New from template, the base exports
    /// and New query, invoked inside a rename: each stays on, is heard once
    /// as the wait line, and the palette stays open with nothing opened or
    /// asked. Red at the base, where the row runs inside the change and the
    /// palette closes.</summary>
    [Theory]
    [InlineData(ChordTable.Ids.NewFromTemplate)]
    [InlineData(ChordTable.Ids.BasesExportCsv)]
    [InlineData(ChordTable.Ids.BasesExportMarkdown)]
    [InlineData(ChordTable.Ids.BasesNewQuery)]
    public void AWorkspacePaletteRowDuringAChangeStaysOnAndItsPressSaysWait(string id) => RunSta(() =>
    {
        using var rig = new Rig();
        WorkspaceViewModel workspace = rig.Workspace;
        bool export = id is ChordTable.Ids.BasesExportCsv or ChordTable.Ids.BasesExportMarkdown;
        if (export)
        {
            rig.OpenTheBase();
        }
        int asked = 0;
        workspace.BasesExportScopePrompt = _ =>
        {
            asked++;
            return WorkspaceViewModel.BasesExportScope.All;
        };
        workspace.PickBasesExportDestination = (_, _) =>
        {
            asked++;
            return null;
        };
        CommandPaletteViewModel palette = rig.Lifecycle.Palette;
        palette.Open();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !palette.IsRankPending && palette.Rows.Count > 0, TimeSpan.FromSeconds(20)),
            "premise: the palette's rows never published");
        CommandPaletteRowViewModel row = Assert.Single(palette.Rows, candidate => candidate.Id == id);
        PumpedDispatcher.Drain();
        int from = rig.Announced.Count;
        bool openDuring = false;
        string openedDuring = "unread";
        bool baseShownDuring = false;

        rig.DuringARename(() =>
        {
            baseShownDuring = workspace.ActiveBaseDocument is { State: BaseLoadState.Ready };
            palette.Invoke(row);
            openDuring = palette.IsOpen;
            openedDuring = $"picker {workspace.TemplatePickerSheet is not null}, builder {workspace.BaseQueryBuilderSheet is not null}, asked {asked}";
        });

        Assert.True(baseShownDuring || !export, "premise: inside the change the active tab showed no ready base for the export row");
        A11yEvent[] heard = [.. rig.Announced.Skip(from)];
        A11yEvent.PaletteCommandUnavailable refused = Assert.Single(heard.OfType<A11yEvent.PaletteCommandUnavailable>());
        Assert.Equal(Busy, SlateUniffiMethods.A11yRender(refused).Text);
        Assert.Equal(1, heard.Count(item => SlateUniffiMethods.A11yRender(item).Text == Busy));
        Assert.True(openDuring, "the palette closed on the refused row");
        Assert.True(palette.IsOpen, "the palette closed after the refused row");
        Assert.Equal("picker False, builder False, asked 0", openedDuring);
    });

    private static string[] Entries(string root) =>
        [.. Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(part => part.StartsWith('.'))
                && path != "device-state"
                && !path.StartsWith("device-state/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)];

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "the workspace's change gate fact timed out.");

    /// <summary>A real vault lifecycle under the dispatcher's context over a
    /// vault that holds a.md (the note each fact renames), h.md saved
    /// twice, gone.md saved and then deleted, the template Plain, the base
    /// Notes.base and the saved query "All notes", so its palette, its command
    /// table, its sidebar and its workspace are the app's. a.md is selected in
    /// the Files sidebar once the vault opens: a selection opens its note in
    /// the current tab, so a rename that selected a.md then would show it in
    /// place of the note or the base a fact opened. Selected first, the
    /// rename's own selection opens nothing. Two optional inputs default to
    /// none (plan 47 CB-46 part 3): <c>announceRendered</c> takes the lines
    /// the graph and the canvas post, and <c>seedsGhostLinks</c> adds
    /// Ideas.md, whose links to "Missing idea" and "Second idea" name no
    /// note, so the graph and Connections show two ghosts.</summary>
    internal sealed class Rig : IDisposable
    {
        private readonly SynchronizationContext? _previous;
        private readonly string _state;

        public Rig(Action<RenderedAnnouncement>? announceRendered = null, bool seedsGhostLinks = false)
        {
            _previous = SynchronizationContext.Current;
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            Root = Path.Combine(Path.GetTempPath(), $"slate-workspace-gate-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(Root, "Templates"));
            File.WriteAllText(Path.Combine(Root, "a.md"), "# a\n");
            File.WriteAllText(Path.Combine(Root, "h.md"), "# H\n");
            File.WriteAllText(Path.Combine(Root, "Templates", "Plain.md"), "Plain body.\n");
            File.WriteAllText(
                Path.Combine(Root, "Notes.base"),
                "filters: 'file.ext == \"md\"'\nviews:\n  - type: table\n    name: Main\n    order:\n      - file.name\n");
            if (seedsGhostLinks)
            {
                File.WriteAllText(Path.Combine(Root, "Ideas.md"), "# Ideas\n\nSee [[Missing idea]] and [[Second idea]].\n");
            }

            using (VaultSession first = VaultSession.OpenFilesystem(Root))
            {
                using (var scan = new CancelToken())
                {
                    _ = first.ScanInitial(scan);
                }

                OldestVersion = first.SaveText("h.md", "# H\n\nFirst body.\n", expectedContentHash: null).NewContentHash;
                _ = first.SaveText("h.md", "# H\n\nSecond body.\n", expectedContentHash: null);
                _ = first.SaveText("gone.md", "# Gone\n\nSaved before deletion.\n", expectedContentHash: null);
                StaThread.Run(() => first.DeleteFile("gone.md"));
                ulong scratch = first.OpenBase("Notes.base");
                string queryJson;
                try
                {
                    queryJson = first.BaseViewQueryJson(scratch, 0);
                }
                finally
                {
                    first.CloseBase(scratch);
                }

                SavedQueryId = first.SaveQuery("All notes", description: null, queryJson, SavedQuerySourceSyntax.Builder);
            }

            _state = Path.Combine(Path.GetTempPath(), $"slate-workspace-gate-state-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_state);
            Lifecycle = new VaultLifecycleViewModel(
                pickVault: () => Task.FromResult<string?>(Root),
                enqueueUi: action => dispatcher.BeginInvoke(action),
                recentVaultsStore: new RecentVaultsStore(Path.Combine(_state, "recent-vaults.json")),
                announce: Announced.Add,
                announceRendered: announceRendered,
                paletteRecentsStore: new CommandPaletteRecentsStore(Path.Combine(_state, "command-palette-recents.json")));
            Task open = Lifecycle.OpenVaultAsync(Root);
            Assert.True(PumpedDispatcher.PumpUntil(() => open.IsCompleted, TimeSpan.FromSeconds(60)), "the vault never opened");
            open.GetAwaiter().GetResult();
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Lifecycle.FileSidebar is { } sidebar
                        && sidebar.TreeRefreshCompletion.IsCompleted
                        && !sidebar.IsLoadingChildren
                        && !sidebar.IsExpandingLoaded
                        && !Lifecycle.IsBusy
                        && Lifecycle.Workspace is not null,
                    TimeSpan.FromSeconds(30)),
                "the sidebar never settled");
            Sidebar.SelectedNode = Assert.Single(Sidebar.RootNodes, node => node.Path == "a.md");
            PumpedDispatcher.Drain();
            Announced.Clear();
        }

        public string Root { get; }

        public VaultLifecycleViewModel Lifecycle { get; }

        public WorkspaceViewModel Workspace => Lifecycle.Workspace ?? throw new InvalidOperationException("the vault has no workspace");

        public FilesSidebarViewModel Sidebar => Lifecycle.FileSidebar ?? throw new InvalidOperationException("the vault has no sidebar");

        public VaultSession Session => Lifecycle.SessionForTests ?? throw new InvalidOperationException("the vault has no session");

        public List<A11yEvent> Announced { get; } = [];

        /// <summary>The hash of h.md's first saved body.</summary>
        public string OldestVersion { get; }

        public string SavedQueryId { get; }

        /// <summary>How many lines said so far are the wait line.</summary>
        public int BusyCount() => Announced.Count(item => SlateUniffiMethods.A11yRender(item).Text == Busy);

        /// <summary>Whether the vault holds a file of this name anywhere.</summary>
        public bool Has(string name) =>
            Entries(Root).Any(path => path == name || path.EndsWith("/" + name, StringComparison.Ordinal));

        /// <summary>Opens Notes.base in the current tab and waits for it to be
        /// ready.</summary>
        public void OpenTheBase()
        {
            Workspace.OpenPath("Notes.base");
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Workspace.ActiveBaseDocument is { State: BaseLoadState.Ready },
                    TimeSpan.FromSeconds(30)),
                $"premise: Notes.base is {Workspace.ActiveBaseDocument?.State.ToString() ?? "not open"}, not ready");
            PumpedDispatcher.Drain();
        }

        /// <summary>Renames a.md to a2.md and runs <paramref name="act"/>
        /// inside the rename, before it commits. a.md is selected again only
        /// when the selection has left it, since that selection opens it in
        /// the current tab.</summary>
        public void DuringARename(Action act)
        {
            FilesSidebarViewModel sidebar = Sidebar;
            bool reached = false;
            sidebar.BeforeStructuralCommitForTesting = () =>
            {
                sidebar.BeforeStructuralCommitForTesting = null;
                reached = true;
                act();
            };

            if (sidebar.SelectedNode is not { Path: "a.md" })
            {
                sidebar.SelectedNode = Assert.Single(sidebar.RootNodes, node => node.Path == "a.md");
            }

            sidebar.MutationName = "a2.md";
            Assert.True(sidebar.TryRenameSelected(), $"premise: the rename of a.md did not run: {sidebar.Status}");
            PumpedDispatcher.Drain();
            Assert.True(reached, "premise: the rename's seam was not reached");
        }

        public void Dispose()
        {
            try
            {
                _ = PumpedDispatcher.PumpUntil(() => Lifecycle.Workspace is not { } workspace || workspace.SavesIdle, TimeSpan.FromSeconds(30));
                Lifecycle.Dispose();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(_previous);
                foreach (string folder in new[] { Root, _state })
                {
                    try
                    {
                        Directory.Delete(folder, recursive: true);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
    }
}
