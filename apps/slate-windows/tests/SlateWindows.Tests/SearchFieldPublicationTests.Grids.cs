// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Bases;
using SlateWindows.Canvas;
using SlateWindows.Graph;
using SlateWindows.Grids;
using SlateWindows.Panels;
using SlateWindows.Reading;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-35b (#2070): the search and filter fields whose rows live in a grid or the canvas
/// outline tree. Each member's publication is laid out at the end of the member's own handler
/// of it, and never inside <c>AccessibleDataGrid.Bind</c>, whose layout was measured moving a
/// hidden pane's canvas board. The Bases quick filter also keeps the reader's row: Escape lands
/// on the row the base keeps selected, and each publication re-seats the grid's current cell on
/// it, silently (the lead's ruling 4).
/// </summary>
public sealed partial class SearchFieldPublicationTests
{
    private const string KeptNote = "topic-45.md";

    // ------------------------------------------------------------------ nothing pending: the grids and the tree

    /// <summary>The bibliography's every publication under its search box: each keystroke
    /// publishes in its own operation (typed, cleared, and one letter composed as the keyboard
    /// delivers it), read as a text change is; and the production Reload, with its background
    /// work on, read strictly at the end of its posted clear and at the end of the load.</summary>
    [Fact]
    public void BibliographyLeavesNothingPendingWhenItPublishes() => Sta(() =>
    {
        using var host = new ShownShell(BibliographyFixture());
        WindowActivation.Activate(host.Shell);
        (AccessibleDataGrid grid, TextBox field, BibliographyViewModel bibliography) = ShowTheBibliography(host);
        var findings = new Findings();
        int published = 0;
        bibliography.EntriesPublished += (_, _) => published++;
        Assert.True(field.Focus(), "premise: the search box refused the keys");
        host.Settle();

        foreach (string query in new[] { "Title 4", string.Empty, "k4", string.Empty })
        {
            Clean(host);
            int before = published;
            field.Text = query;
            findings.Expect(published > before, $"premise: '{query}' published nothing in its keystroke");
            findings.NothingPendingButTheField($"typed '{query}': the keystroke's publication", grid, field);
            host.Settle();
        }

        Clean(host);
        int composedBefore = published;
        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, field, "T"));
        findings.Expect(published > composedBefore && bibliography.SearchText == "T", "premise: the composed 'T' published nothing");
        findings.NothingPendingButTheField("'T' composed into the field: the keystroke's publication", grid, field);
        field.Text = string.Empty;
        SettleUntil(host, () => grid.Grid.Items.Count == 60, "premise: the cleared search never showed every entry");

        Assert.True(field.Focus(), "premise: the search box refused the keys");
        host.Settle();
        Clean(host);
        int reloadBefore = published;
        host.Workspace.ReloadBibliography();
        WatchAfterTheAct(
            findings,
            new Stage("Reload's clear", () => published > reloadBefore, () => findings.NothingPending("Reload's posted clear", grid)),
            new Stage("Reload's load", () => published > reloadBefore + 1, () => findings.NothingPending("Reload's load", grid)));
        SettleUntil(host, () => !bibliography.IsLoadingEntries && grid.Grid.Items.Count == 60, "premise: the reload never showed every entry again");

        findings.AssertNone("The bibliography left layout pending as a publication ended");
    });

    /// <summary>The Bases quick filter's every publication, each its document's posted
    /// <c>ResultPublished</c>, read at the end of the operation that raised it: the debounced
    /// filter (typed, cleared), Escape's, a Refresh, a sort, a funnel refresh after a write, a
    /// real cell write through the funnel, and a failure; in the table and in the list.</summary>
    [Theory]
    [InlineData("Table")]
    [InlineData("List")]
    public void BaseFilterLeavesNothingPendingWhenItPublishes(string renderer) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(withStatus: true));
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        if (renderer == "List")
        {
            surface.RendererOverride = BaseRendererOverride.List;
            SettleUntil(host, () => surface.ListForTests.IsVisible && surface.ListForTests.Items.Count == 60, "premise: the list renderer never showed its rows");
            DrainTheBase(host, model);
        }

        DependencyObject rows = renderer == "Table" ? surface.GridForTests : surface.ListForTests;
        int RowsShown() => renderer == "Table" ? surface.GridForTests.Grid.Items.Count : surface.ListForTests.Items.Count;
        TextBox field = surface.QuickFilterForTests;
        BasesRow keptRow = model.Result!.Rows.Single(row => row.FilePath.EndsWith(KeptNote, StringComparison.Ordinal));
        BasesColumn status = model.Result!.Columns.Single(column => column.Id == "note.status");
        var findings = new Findings();
        int published = 0;
        int membership = 0;
        model.ResultPublished += (_, _) => published++;
        model.MembershipChanged += (_, _) => membership++;

        void Publication(string label, Action act)
        {
            Assert.True(field.Focus(), "premise: the quick filter refused the keys");
            host.Settle();
            Clean(host);
            int before = published;
            act();
            WatchAfterTheAct(findings, new Stage(label, () => published > before, () => findings.NothingPending($"{renderer}: {label}'s publication", rows)));
            DrainTheBase(host, model);
        }

        Publication("typed 'topic-4'", () => field.Text = "topic-4");
        Publication("cleared", () => field.Text = string.Empty);
        field.Text = "topic-4";
        SettleUntil(host, () => model.QuickFilterActive, "premise: the filter never published");
        DrainTheBase(host, model);
        Publication("Escape", () => Press(field, Key.Escape));
        Publication("a Refresh", model.Refresh);
        Publication("a sort", () => findings.Expect(model.ApplySortFromGrid(0, ascending: false), "premise: the sort was refused"));
        Publication("a funnel refresh", () => model.RefreshForFunnel(1));

        // The red team's M6: a real cell write through the funnel, with the keys in the quick
        // filter. Its publication settles at the end of the surface's handler, and then the
        // document runs the funnel's follow-on in the same operation
        // (BaseDocumentViewModel.SettleFunnelOutcomes): MembershipChanged, then the write's
        // queued continuation, the cell's outcome. The filter 'todo' shows the nine other notes
        // that carry the status; the write gives topic-45 the status too, so the membership
        // changes and both parts of the follow-on run. The stage's condition is the membership
        // change, so the reading comes at the end of the operation that ran all three.
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        field.Text = "todo";
        SettleUntil(host, () => model.QuickFilterActive && RowsShown() == 9, "premise: the filter 'todo' never showed its nine rows");
        DrainTheBase(host, model);
        host.Settle();
        Clean(host);
        int membershipBefore = membership;
        int savedBefore = host.Announced.Count(line => line is A11yEvent.BasesCellSaved);
        model.ApplyPropertyEdit!(keptRow, status, new PropertyValue.Text("todo"));
        WatchAfterTheAct(findings, new Stage("a cell write", () => membership > membershipBefore, () => findings.NothingPending($"{renderer}: a cell write's publication and the funnel's follow-on", rows)));
        SettleUntil(host, () => host.Workspace.SavesIdle && RowsShown() == 10, "premise: the cell write never showed topic-45 among the filter's rows");
        DrainTheBase(host, model);
        findings.Expect(field.IsKeyboardFocusWithin, $"premise: the cell write moved the keys out of the quick filter, to {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}");
        findings.Expect(host.Announced.Count(line => line is A11yEvent.BasesCellSaved) > savedBefore, "premise: the cell write's outcome was never said, so its continuation never ran");

        model.DefinitionReadFaultForTests = () => throw new VaultException.Io("cb35b: the definition read fails");
        try
        {
            Publication("a failure", model.Refresh);
            findings.Expect(model.State == BaseLoadState.Failed, $"premise: the failing Refresh left the base {model.State}");
        }
        finally
        {
            model.DefinitionReadFaultForTests = null;
        }

        findings.AssertNone($"The Bases quick filter ({renderer}) left layout pending as a publication ended");
    });

    /// <summary>The canvas filter's every publication, each reaching
    /// <c>CanvasSurfaceView.OnOutlinePublished</c>: the keystroke (typed, cleared), read as a
    /// text change is; the posted answer; a mutation's refresh; a reload; and a failure's state;
    /// with the outline, the table or the Visual board showing.</summary>
    [Theory]
    [InlineData("Outline")]
    [InlineData("Table")]
    [InlineData("Visual")]
    public void CanvasFilterLeavesNothingPendingWhenItPublishes(string shown) => Sta(() =>
    {
        using var host = new ShownShell(("board.canvas", Board(60)));
        WindowActivation.Activate(host.Shell);
        CanvasDocumentViewModel canvas = OpenCanvas(host, "board.canvas");
        CanvasSurfaceView surface = Descendants<CanvasSurfaceView>(host.Shell).Single(view => view.IsVisible);
        (RadioButton choice, DependencyObject root) = shown switch
        {
            "Outline" => (surface.OutlineChoiceForTests, (DependencyObject)surface.OutlineForTests),
            "Table" => (surface.TableChoiceForTests, surface.TableForTests),
            _ => (surface.VisualChoiceForTests, surface.VisualForTests),
        };
        choice.IsChecked = true;
        host.Settle();
        canvas.SeatSelectionSilently("c45");
        host.Settle();
        host.Settle();
        TextBox field = surface.FilterFieldForTests;
        var findings = new Findings();
        int published = 0;
        canvas.OutlinePublished += (_, _) => published++;

        void Settled(string what)
        {
            SettleUntil(host, () => canvas.State == CanvasLoadState.Ready, $"premise: {what} left the canvas {canvas.State}");
        }

        foreach (string query in new[] { "item 4", string.Empty })
        {
            Assert.True(field.Focus(), "premise: the filter field refused the keys");
            host.Settle();
            Clean(host);
            int before = published;
            field.Text = query;
            findings.Expect(published > before, $"premise: '{query}' published nothing in its keystroke");
            findings.NothingPendingButTheField($"{shown}: typed '{query}': the keystroke's publication", root, field);
            if (query.Length > 0)
            {
                int keystroke = published;
                WatchAfterTheAct(findings, new Stage($"'{query}': the answer", () => published > keystroke, () => findings.NothingPending($"{shown}: '{query}': the answer's publication", root)));
            }

            Settled($"'{query}'");
        }

        canvas.SeatSelectionSilently("c00");
        host.Settle();
        canvas.OpenCardPicker(CanvasCardPickerPurpose.PlaceBelow);
        SettleUntil(host, () => host.Workspace.CanvasCardPickerSheet is not null, "premise: the card picker never opened");
        ICanvasPickerSheet sheet = host.Workspace.CanvasCardPickerSheet!;
        sheet.Filter = "Item 59";
        host.Settle();
        host.Settle();
        Clean(host);
        int mutationBefore = published;
        Assert.True(sheet.Confirm(), "premise: placing c00 below c59 was refused");
        WatchAfterTheAct(findings, new Stage("the mutation's refresh", () => published > mutationBefore, () => findings.NothingPending($"{shown}: the mutation's refresh", root)));
        Settled("the mutation");

        Assert.True(field.Focus(), "premise: the filter field refused the keys");
        host.Settle();
        host.Rewrite("board.canvas", Board(61));
        Clean(host);
        int reloadBefore = published;
        Task reload = canvas.ReloadAsync();
        WatchAfterTheAct(findings, new Stage("the reload", () => published > reloadBefore, () => findings.NothingPending($"{shown}: the reload's publication", root)));
        SettleUntil(host, () => reload.IsCompleted, "premise: the reload never completed");
        Settled("the reload");

        host.Rewrite("board.canvas", "{ \"nodes\": [ this is not a canvas");
        Clean(host);
        int failureBefore = published;
        Task failing = canvas.ReloadAsync();
        WatchAfterTheAct(findings, new Stage("the failure's state", () => published > failureBefore && canvas.State != CanvasLoadState.Ready, () => findings.NothingPending($"{shown}: the failure's state", root)));
        SettleUntil(host, () => failing.IsCompleted, "premise: the failing reload never completed");

        findings.AssertNone($"The canvas filter ({shown}) left layout pending as a publication ended");
    });

    /// <summary>The graph filter's every publication: each install (typed, cleared, a silent
    /// pair load, a sort), read at the end of its operation, which ends in the graph's one
    /// publication settle, <c>GraphSurfaceView.OnLineageEnded</c> (the document raises an
    /// install's lineage end straight after <c>PublicationInstalled</c>, in the same call); and
    /// each other lineage end (a rows-only failure, a pair failure, a rejection), read at the
    /// end of the operation that ended it.</summary>
    [Fact]
    public void GraphFilterLeavesNothingPendingWhenItPublishes() => Sta(() =>
    {
        using var host = new ShownShell(Topics(60));
        WindowActivation.Activate(host.Shell);
        (GraphDocumentViewModel document, GraphSurfaceView surface) = OpenTheGraph(host);
        TextBox field = surface.FilterFieldForTests;
        var findings = new Findings();
        int installed = 0;
        GraphLineageEnd? ended = null;
        document.PublicationInstalled += _ => installed++;
        document.LineageEnded += end => ended = end;

        void Install(string label, Action act)
        {
            Assert.True(field.Focus(), "premise: the filter field refused the keys");
            host.Settle();
            Clean(host);
            int before = installed;
            act();
            WatchAfterTheAct(findings, new Stage(label, () => installed > before, () => findings.NothingPending($"{label}'s install", surface)));
            DrainTheGraph(host, document);
        }

        void Ended(string label, Action act)
        {
            Assert.True(field.Focus(), "premise: the filter field refused the keys");
            host.Settle();
            Clean(host);
            ended = null;
            act();
            WatchAfterTheAct(findings, new Stage(label, () => ended is not null, () => findings.NothingPending($"{label}'s lineage end ({ended})", surface)));
            document.FetchGateForTests = null;
            DrainTheGraph(host, document);
        }

        Install("typed 'topic-4'", () => field.Text = "topic-4");
        Install("cleared", () => field.Text = string.Empty);
        Install("a silent pair load", () => _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent));
        Install("a sort", () => findings.Expect(
            document.Request(new GraphRequest.Sort(new GraphTableSort(document.ColumnSpecs[0].Column, false))),
            "premise: the sort was not asked"));
        Ended("a rows-only failure", () =>
        {
            document.FetchGateForTests = () => throw new InvalidOperationException("cb35b: a rows-only failure");
            field.Text = "topic-1";
        });
        Ended("a pair failure", () =>
        {
            document.FetchGateForTests = () => throw new InvalidOperationException("cb35b: a pair failure");
            _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent);
        });
        _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent);
        SettleUntil(host, () => !document.IsRequestInFlight && document.Publication.State == GraphLoadState.Ready, "premise: the graph never recovered");

        using (var gate = new ManualResetEventSlim(false))
        using (var reached = new ManualResetEventSlim(false))
        {
            // The park waits 6 min, past the fact's 240 s budget plus its 10 s grace, so a stuck
            // run ends on the fact's own timeout and never on a park that let the fetch go: the
            // class of #2150. A wait that runs out is recorded, and the finally reads it.
            bool ranOut = false;
            document.FetchGateForTests = () =>
            {
                reached.Set();
                if (!gate.Wait(TimeSpan.FromMinutes(6)))
                {
                    Volatile.Write(ref ranOut, true);
                }
            };
            try
            {
                Assert.True(field.Focus(), "premise: the filter field refused the keys");
                field.Text = "topic-2";
                Assert.True(PumpedDispatcher.PumpUntil(() => reached.IsSet, TimeSpan.FromSeconds(10)), "premise: the fetch never parked");
                host.Settle();
                Clean(host);
                ended = null;
                GraphLoadToken token = document.CurrentForTests!;
                GraphVisibilityQuery foreign = token.Request.Query with { NameQuery = "not-the-request" };
                GraphTableRows foreignRows = host.Session.GraphTableRows(foreign, token.Request.Sort);
                document.ReceiveForTests(new GraphLoadEnvelope(token, foreign.Filter, foreign, token.Request.Sort, null, foreignRows, null));
                findings.Expect(ended is not null, "premise: the rejection ended no lineage");
                findings.NothingPending($"a rejection's lineage end ({ended})", surface);
            }
            finally
            {
                // The release stands first, so nothing before it in the finally can throw past it
                // (#2150's rule 5c); the record is read after it.
                gate.Set();
                document.FetchGateForTests = null;
                findings.Expect(!Volatile.Read(ref ranOut), "the fetch's park in FetchGateForTests ran out its 6 min before the fact released it");
            }
        }

        DrainTheGraph(host, document);
        findings.AssertNone("The graph filter left layout pending as a publication ended");
    });

    /// <summary>The inspector's name query requests the same installs as the graph filter;
    /// each is read at the end of its install's operation, typed and cleared.</summary>
    [Fact]
    public void InspectorNameQueryLeavesNothingPendingWhenItPublishes() => Sta(() =>
    {
        using var host = new ShownShell(Topics(60));
        WindowActivation.Activate(host.Shell);
        (GraphDocumentViewModel document, GraphSurfaceView surface) = OpenTheGraph(host);
        TextBox field = ShowTheInspector(host).NameQueryForTests;
        var findings = new Findings();
        int installed = 0;
        document.PublicationInstalled += _ => installed++;

        foreach (string query in new[] { "topic-4", string.Empty })
        {
            Assert.True(field.Focus(), "premise: the name query refused the keys");
            host.Settle();
            Clean(host);
            int before = installed;
            field.Text = query;
            WatchAfterTheAct(findings, new Stage($"typed '{query}'", () => installed > before, () => findings.NothingPending($"typed '{query}': the install", surface)));
            DrainTheGraph(host, document);
        }

        findings.AssertNone("The inspector's name query left layout pending as a publication ended");
    });

    /// <summary>The Bulk Rename sheet's Tab cycle, with a preview shown, starts on Old property
    /// key and ends on Close. The preview grid's summary has TabIndex 1 (AccessibleDataGrid), and
    /// with no tab group between the grid and the sheet's own (BulkRenameOverlay, a Cycle scope)
    /// it sorted first in the sheet's cycle: Tab from Close wrapped to the summary, and Shift+Tab
    /// from Old property key went back to it. With the grid a tab group of its own, the summary
    /// sorts first beside its own cells, after the sheet's fields, as #2165 has the dock's and
    /// the bibliography's.</summary>
    [Theory]
    [InlineData("Tab from Close")]
    [InlineData("Shift+Tab from Old property key")]
    public void TabLanding_TheBulkRenameSheetsCycleStartsOnOldPropertyKeyWithAPreview(string route) => Sta(() =>
    {
        using var host = new ShownShell(BulkRenameFixture());
        using var sidebar = new ShownShellSidebar(host);
        WindowActivation.Activate(host.Shell);
        BulkRenameViewModel sheet = OpenBulkRename(host);
        AccessibleDataGrid grid = host.Shell.BulkRenamePreviewGrid;
        TextBox oldKey = host.Shell.BulkRenameOldKeyTextBox;
        Button close = Descendants<Button>(host.Shell.BulkRenameOverlay)
            .Single(button => AutomationProperties.GetAutomationId(button) == "BulkRenameClose");
        sheet.OldKey = "status";
        sheet.NewKey = "state";
        int published = 0;
        sheet.RunPublished += () => published++;
        sheet.Preview();
        SettleUntil(host, () => published == 1 && !sheet.WorkInFlight, "premise: the preview never published");
        Assert.True(grid.IsVisible && grid.Grid.Items.Count > 0, "premise: the preview shows no rows");
        bool backward = route.StartsWith("Shift", StringComparison.Ordinal);
        Control start = backward ? oldKey : close;
        Control expected = backward ? close : oldKey;
        Assert.True(
            start.Focus() && ReferenceEquals(start, Keyboard.FocusedElement),
            $"premise: {StopName(start)} refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        host.Settle();

        PressThroughTheWindow(host, Key.Tab, backward ? ModifierKeys.Shift : ModifierKeys.None);
        host.Settle();

        IInputElement? landed = Keyboard.FocusedElement;
        TellTheRun($"{route}: the keys landed on {StopName(landed)}");
        Assert.True(
            ReferenceEquals(landed, expected),
            $"{route} left the keys on {StopName(landed)}, not on {StopName(expected)}"
            + (ReferenceEquals(landed, grid.SummaryRegion) ? "; the preview's summary sorts first in the sheet's cycle" : string.Empty));
    });

    /// <summary>Bulk Rename's every publication into its preview grid, each raising
    /// <c>RunPublished</c>: Enter's preview, a failed preview, an apply whose worker never ran,
    /// and an apply that ran (the keys moved to Old property key first). The reader fills the
    /// pair with the keys in each field, Old property key and then New property key; a New
    /// property key keystroke only disarms the sheet, so it publishes nothing of its own.</summary>
    [Fact]
    public void BulkRenameLeavesNothingPendingWhenItPublishes() => Sta(() =>
    {
        using var host = new ShownShell(BulkRenameFixture());
        using var sidebar = new ShownShellSidebar(host);
        WindowActivation.Activate(host.Shell);
        BulkRenameViewModel sheet = OpenBulkRename(host);
        AccessibleDataGrid grid = host.Shell.BulkRenamePreviewGrid;
        TextBox oldKey = host.Shell.BulkRenameOldKeyTextBox;
        var findings = new Findings();
        int published = 0;
        sheet.RunPublished += () => published++;
        Assert.True(oldKey.Focus(), "premise: Old property key refused the keys");
        oldKey.Text = "status";
        TextBox newKey = Descendants<TextBox>(host.Shell.BulkRenameOverlay).Single(box => AutomationProperties.GetAutomationId(box) == "BulkRenameNewKey");
        Assert.True(newKey.Focus(), "premise: New property key refused the keys");
        newKey.Text = "state";
        Assert.Equal("state", sheet.NewKey);
        Assert.True(oldKey.Focus(), "premise: Old property key refused the keys back");
        host.Settle();
        host.Settle();

        void Run(string label, Action act)
        {
            Clean(host);
            int before = published;
            act();
            WatchAfterTheAct(findings, new Stage(label, () => published > before, () => findings.NothingPending($"{label}'s publication", grid)));
            SettleUntil(host, () => !sheet.WorkInFlight && host.Workspace.SavesIdle, $"premise: {label} never ended");
        }

        Run("Enter's preview", () => Press(oldKey, Key.Enter));
        findings.Expect(sheet.CanApply && grid.Grid.Items.Count > 0, "premise: Enter's preview armed nothing");
        sheet.PreviewHookForTests = () => throw new InvalidOperationException("cb35b: the preview fails");
        try
        {
            Run("a failed preview", sheet.Preview);
        }
        finally
        {
            sheet.PreviewHookForTests = null;
        }

        Run("a preview", sheet.Preview);
        sheet.ApplyHookForTests = () => throw new OutOfMemoryException("cb35b: the apply's worker faults (test seam)");
        try
        {
            Run("an apply that never ran", () => Assert.True(sheet.Apply(), "premise: the apply was refused"));
        }
        finally
        {
            sheet.ApplyHookForTests = null;
        }

        Run("a preview again", sheet.Preview);
        Run("the apply", () =>
        {
            Assert.True(sheet.Apply(), "premise: the apply was refused");
            findings.Expect(oldKey.IsKeyboardFocused, $"premise: the apply left the keys on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, not Old property key");
        });

        findings.AssertNone("Bulk Rename left layout pending as a publication ended");
    });

    /// <summary>The republish rule (AGENTS.md): a background publication of a member's list
    /// leaves the reader's field where it was, the same element, still holding the keys, with
    /// its text. A guard: it holds on <c>main</c>, and the settles must not move the keys.</summary>
    [Theory]
    [InlineData("Bibliography")]
    [InlineData("Base filter")]
    [InlineData("Canvas filter")]
    [InlineData("Graph filter")]
    [InlineData("Inspector name query")]
    public void AFieldKeepsTheKeysThroughABackgroundPublication(string member) => Sta(() =>
    {
        using var host = new ShownShell(member switch
        {
            "Bibliography" => BibliographyFixture(),
            "Base filter" => BaseFixture(),
            "Canvas filter" => [("board.canvas", Board(60))],
            _ => Topics(60),
        });
        WindowActivation.Activate(host.Shell);
        TextBox field;
        Action background;
        Func<bool> done;
        string query;
        switch (member)
        {
            case "Bibliography":
                (_, TextBox search, BibliographyViewModel bibliography) = ShowTheBibliography(host);
                field = search;
                query = "Title";
                int entries = 0;
                bibliography.EntriesPublished += (_, _) => entries++;
                int entriesBefore = 0;
                background = () =>
                {
                    entriesBefore = entries;
                    host.Workspace.ReloadBibliography();
                };
                done = () => entries > entriesBefore + 1 && !bibliography.IsLoadingEntries;
                break;
            case "Base filter":
                (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
                field = surface.QuickFilterForTests;
                query = "topic";
                int results = 0;
                model.ResultPublished += (_, _) => results++;
                int resultsBefore = 0;
                background = () =>
                {
                    resultsBefore = results;
                    model.RefreshForFunnel(1);
                };
                done = () => results > resultsBefore && model.QuickFilterActive;
                break;
            case "Canvas filter":
                CanvasDocumentViewModel canvas = OpenCanvas(host, "board.canvas");
                field = Descendants<CanvasSurfaceView>(host.Shell).Single(view => view.IsVisible).FilterFieldForTests;
                query = "item";
                Task? reload = null;
                background = () =>
                {
                    host.Rewrite("board.canvas", Board(61));
                    reload = canvas.ReloadAsync();
                };
                done = () => reload is { IsCompleted: true } && canvas.State == CanvasLoadState.Ready;
                break;
            default:
                (GraphDocumentViewModel document, GraphSurfaceView graph) = OpenTheGraph(host);
                field = member == "Graph filter" ? graph.FilterFieldForTests : ShowTheInspector(host).NameQueryForTests;
                query = "topic";
                int installs = 0;
                document.PublicationInstalled += _ => installs++;
                int installsBefore = 0;
                background = () =>
                {
                    installsBefore = installs;
                    _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent);
                };
                done = () => installs > installsBefore && !document.IsRequestInFlight;
                break;
        }

        Assert.True(field.Focus(), $"premise: the {member} field refused the keys");
        field.Text = query;
        field.CaretIndex = query.Length;
        PumpedDispatcher.Drain();
        host.Settle();
        host.Settle();
        Assert.True(ReferenceEquals(Keyboard.FocusedElement, field), $"premise: the {member} field lost the keys to its own filter");

        background();
        SettleUntil(host, done, $"premise: the {member} list's background publication never landed");
        Assert.True(
            ReferenceEquals(Keyboard.FocusedElement, field) && field.IsKeyboardFocused && field.Text == query,
            $"{member}: the background publication moved the keys to {Keyboard.FocusedElement?.GetType().Name ?? "nothing"} "
            + $"(the field holds the keys: {field.IsKeyboardFocused}; its text '{field.Text}', was '{query}')");
    });

    // ------------------------------------------------------------------ the Bases quick filter keeps the reader's row

    /// <summary>The lead's ruling 4 (CB-35b, S4): Escape from the Bases quick filter lands the
    /// keys on the row the base keeps selected, the reader's, whatever the grid's current cell
    /// says. WPF's grid drops its current cell as the keys leave it for the field (#2158), so a
    /// landing on the current or first row went to the first. Three routes: a filter, its clear
    /// and the filter again, then Escape (step 0's case; publications ran with the keys in the
    /// field); typed then Escape inside the 150 ms debounce (no publication ran since the keys
    /// left); and Escape with a filter already active when the reader took the row. The keys
    /// land in Escape's own operation, before its posted publication; both are read. The
    /// landing says nothing.</summary>
    [Theory]
    [InlineData("after a filter and its clear")]
    [InlineData("inside the debounce")]
    [InlineData("with a filter active")]
    public void EscapeFromTheBaseFilterLandsOnTheKeptRow(string route) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        TextBox field = surface.QuickFilterForTests;
        var findings = new Findings();
        int published = 0;
        model.ResultPublished += (_, _) => published++;

        if (route == "with a filter active")
        {
            Assert.True(field.Focus(), "premise: the quick filter refused the keys");
            field.Text = "topic-4";
            SettleUntil(host, () => model.QuickFilterActive && grid.Grid.Items.Count == 10, "premise: the filter 'topic-4' never published its ten rows");
            DrainTheBase(host, model);
        }

        SeatTheReader(host, grid, model);
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        Assert.False(CurrentIsKeptRow(grid), CurrencyDropPremise);
        if (route == "after a filter and its clear")
        {
            field.Text = "topic-4";
            SettleUntil(host, () => model.QuickFilterActive && grid.Grid.Items.Count == 10, "premise: the filter 'topic-4' never published");
            field.Text = string.Empty;
            SettleUntil(host, () => !model.QuickFilterActive && grid.Grid.Items.Count == 60, "premise: the cleared filter never published");
            DrainTheBase(host, model);

            // Escape clears only a field with text or an active filter (contract 25 C5), so
            // step 0's case filters again after the clear: both publications ran with the keys
            // in the field.
            field.Text = "topic-4";
            SettleUntil(host, () => model.QuickFilterActive && grid.Grid.Items.Count == 10, "premise: the filter 'topic-4' never published again");
            DrainTheBase(host, model);
        }
        else if (route == "inside the debounce")
        {
            field.Text = "topic-4";
            findings.Expect(!model.QuickFilterActive && grid.Grid.Items.Count == 60, "premise: the filter published inside its debounce");
        }

        findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"premise: the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected before Escape, not {KeptNote}");
        List<A11yEvent> said = Tap(grid);
        int beforeEscape = published;
        Press(field, Key.Escape);
        findings.Expect(KeysOnKeptRow(grid), $"at Escape's return the keys are on {KeysAt(grid)}, not on {KeptNote}'s row");
        SettleUntil(
            host,
            () => published > beforeEscape && !model.QuickFilterActive && grid.Grid.Items.Count == 60,
            "Escape's own publication (counted from before Escape) never landed with every row");
        DrainTheBase(host, model);
        findings.Expect(KeysOnKeptRow(grid), $"after Escape's publication the keys are on {KeysAt(grid)}, not on {KeptNote}'s row");
        findings.Expect(CurrentIsKeptRow(grid), $"after Escape's publication the grid's current row is {CurrentAt(grid)}, not {KeptNote}");
        findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"after Escape the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        findings.Expect(!said.Any(line => line is A11yEvent.GridRowMoved or A11yEvent.GridCellMoved), $"Escape's landing said a move: {string.Join(" | ", said)}");

        findings.AssertNone($"Escape from the Bases quick filter ({route}) left the reader's row");
    });

    /// <summary>The lead's ruling 4 (CB-35b, candidate 2): each Bases publication re-seats the
    /// grid's current cell on the row the base keeps selected, silently and without the keys.
    /// The keys leave the grid for the quick filter (WPF drops the current cell there, #2158),
    /// the reader types a filter that keeps the row, then clears it: after each publication the
    /// grid's current row is the reader's, the keys stay in the field, and nothing is said.</summary>
    [Fact]
    public void BaseFilterKeepsTheReadersRowAsTheCurrentCell() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        TextBox field = surface.QuickFilterForTests;
        var findings = new Findings();
        SeatTheReader(host, grid, model);
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        Assert.False(CurrentIsKeptRow(grid), CurrencyDropPremise);
        List<A11yEvent> said = Tap(grid);

        foreach ((string query, int rows) in new[] { ("topic-4", 10), (string.Empty, 60) })
        {
            string label = query.Length == 0 ? "the cleared filter" : $"the filter '{query}'";
            field.Text = query;
            SettleUntil(host, () => model.QuickFilterActive == (query.Length > 0) && grid.Grid.Items.Count == rows, $"premise: {label} never published");
            DrainTheBase(host, model);
            findings.Expect(CurrentIsKeptRow(grid), $"after {label}'s publication the grid's current row is {CurrentAt(grid)}, not {KeptNote}");
            findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"after {label} the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
            findings.Expect(field.IsKeyboardFocusWithin, $"after {label}'s publication the keys left the quick filter for {KeysAt(grid)}");
        }

        findings.Expect(!said.Any(line => line is A11yEvent.GridRowMoved or A11yEvent.GridCellMoved), $"the re-seat said a move: {string.Join(" | ", said)}");
        findings.AssertNone("A Bases publication with the keys in the quick filter did not keep the reader's row as the grid's current cell");
    });

    /// <summary>Plan 47 CB-46 (#1955), the lead's ruling 3: a sort saved to the view keeps the
    /// reader's place, and so does one whose bytes landed while the index commit failed (core's
    /// <c>SavedButUnindexed</c>, through the <c>SLATE_TEST_FAULT_AFTER_WRITE</c> seam), which
    /// reopens the definition from disk. The reader filters to topic-4, sorts by name descending
    /// and takes topic-45 in the grid. After the save the keys are on topic-45 in the same
    /// column, the grid's current row is topic-45 and the base keeps it selected, the quick
    /// filter and its ten rows stay, the base never passed through Loading, the grid said
    /// nothing, and the shell said the save's line (and, for the landed save, core's caveat
    /// after it) and nothing else. The first case is the normal save's baseline.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASortSavedToTheViewKeepsTheReadersPlace(bool landedUnindexed) => Sta(() =>
    {
        const string basePath = "Landed Place.base";
        using var host = new ShownShell([.. BaseFixture().Select(file => file.Path == "Notes.base" ? (basePath, file.Text) : file)]);
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host, basePath: basePath);
        AccessibleDataGrid grid = surface.GridForTests;
        TextBox field = surface.QuickFilterForTests;
        field.Text = "topic-4";
        SettleUntil(host, () => model.QuickFilterActive && grid.Grid.Items.Count == 10, "premise: the filter 'topic-4' never published");
        DrainTheBase(host, model);
        Assert.True(model.ApplySortFromGrid(0, ascending: false), "premise: the base refused the sort");
        SettleUntil(host, () => model.SortState is { } sort && !sort.Ascending, "premise: the sort never published");
        DrainTheBase(host, model);
        Assert.True(model.QuickFilterActive && grid.Grid.Items.Count == 10, "premise: the sort dropped the quick filter");
        SeatTheReader(host, grid, model);
        int? column = grid.Grid.CurrentCell.Column?.DisplayIndex;
        Assert.NotNull(column);
        var states = new List<BaseLoadState>();
        model.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(BaseDocumentViewModel.State))
            {
                states.Add(model.State);
            }
        };
        List<A11yEvent> said = Tap(grid);
        int before = host.Announced.Count;

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", landedUnindexed ? "Landed Place" : null);
            try
            {
                model.SaveSortToView();
                DrainTheBase(host, model);
            }
            finally
            {
                Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", null);
            }
        }

        DrainTheBase(host, model);
        string label = landedUnindexed ? "the save that landed unindexed" : "the save";
        Assert.True(
            File.ReadAllText(Path.Combine(host.Root, basePath)).Contains("direction: DESC", StringComparison.Ordinal),
            $"premise: {label} never wrote the sort");
        var findings = new Findings();
        A11yEvent[] spoken = [.. host.Announced.Skip(before)];
        Type[] expected = landedUnindexed
            ? [typeof(A11yEvent.BaseSortSavedToView), typeof(A11yEvent.CreatePublishedUnindexed)]
            : [typeof(A11yEvent.BaseSortSavedToView)];
        findings.Expect(
            spoken.Select(line => line.GetType()).SequenceEqual(expected),
            $"{label} said [{string.Join(" | ", spoken)}], not [{string.Join(" | ", expected.Select(type => type.Name))}]");
        findings.Expect(model.SortState is null, $"after {label} the transient sort is still {model.SortState}");
        findings.Expect(!states.Contains(BaseLoadState.Loading), $"{label} took the base through {string.Join(", ", states)}");
        findings.Expect(model.State == BaseLoadState.Ready, $"after {label} the base is {model.State}, not Ready");
        findings.Expect(KeysOnKeptRow(grid), $"after {label} the keys are on {KeysAt(grid)}, not {KeptNote}");
        findings.Expect(
            grid.Grid.CurrentCell.Column?.DisplayIndex == column,
            $"after {label} the current column is {grid.Grid.CurrentCell.Column?.DisplayIndex.ToString() ?? "none"}, not {column}");
        findings.Expect(CurrentIsKeptRow(grid), $"after {label} the grid's current row is {CurrentAt(grid)}, not {KeptNote}");
        findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"after {label} the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        findings.Expect(
            field.Text == "topic-4" && model.QuickFilterActive && grid.Grid.Items.Count == 10,
            $"after {label} the quick filter reads '{field.Text}' (active {model.QuickFilterActive}) over {grid.Grid.Items.Count} rows, not 'topic-4' over 10");
        findings.Expect(!said.Any(line => line is A11yEvent.GridRowMoved or A11yEvent.GridCellMoved), $"{label} moved the grid aloud: {string.Join(" | ", said)}");
        findings.AssertNone($"A sort saved to the view ({label}) cost the reader their place");
    });

    /// <summary>Plan 47 CB-46 (#1955), the lead's ruling (b): a sort save that landed
    /// unindexed and whose reopen from the file failed reloads the document after its own
    /// publication. The reload passes through Loading, which takes the keys out of the quick
    /// filter and the view picker it turns off (<c>RegionFocusGuard.LandBeforeLeaving</c>), so
    /// the reader's keys start in the quick filter. After the reload settles the keys are on a
    /// live element inside the surface, the base is Ready on the landed bytes, and the shell
    /// said the save's line and core's caveat and nothing else.</summary>
    [Fact]
    public void ALandedSortSaveWhoseReopenFailedReloadsWithTheKeysOnALiveElement() => Sta(() =>
    {
        const string basePath = "Landed Reload.base";
        using var host = new ShownShell([.. BaseFixture().Select(file => file.Path == "Notes.base" ? (basePath, file.Text) : file)]);
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host, basePath: basePath);
        AccessibleDataGrid grid = surface.GridForTests;
        TextBox field = surface.QuickFilterForTests;
        Assert.True(model.ApplySortFromGrid(0, ascending: false), "premise: the base refused the sort");
        SettleUntil(host, () => model.SortState is { } sort && !sort.Ascending, "premise: the sort never published");
        DrainTheBase(host, model);
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        var states = new List<BaseLoadState>();
        model.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(BaseDocumentViewModel.State))
            {
                states.Add(model.State);
            }
        };
        int before = host.Announced.Count;
        model.ReopenFaultForTests = () => new VaultException.Io("reopen refused");

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", "Landed Reload");
            try
            {
                model.SaveSortToView();
                DrainTheBase(host, model);
            }
            finally
            {
                Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", null);
                model.ReopenFaultForTests = null;
            }
        }

        DrainTheBase(host, model);
        string landed = File.ReadAllText(Path.Combine(host.Root, basePath));
        Assert.True(landed.Contains("direction: DESC", StringComparison.Ordinal), "premise: the landed save never wrote the sort");
        var findings = new Findings();
        A11yEvent[] spoken = [.. host.Announced.Skip(before)];
        findings.Expect(
            spoken.Select(line => line.GetType()).SequenceEqual([typeof(A11yEvent.BaseSortSavedToView), typeof(A11yEvent.CreatePublishedUnindexed)]),
            $"the landed save whose reopen failed said [{string.Join(" | ", spoken)}], not the save's line and core's caveat alone");
        findings.Expect(states.Contains(BaseLoadState.Loading), $"the landed save whose reopen failed never reloaded the base: its states were [{string.Join(", ", states)}]");
        findings.Expect(model.State == BaseLoadState.Ready, $"after the reload the base is {model.State}, not Ready");
        findings.Expect(
            model.LoadedDefinitionHash == SlateUniffiMethods.EditorTextContentHash(landed),
            "after the reload the base does not hold the landed bytes' hash");
        findings.Expect(
            Keyboard.FocusedElement is UIElement { IsVisible: true, IsEnabled: true } && surface.IsKeyboardFocusWithin,
            $"after the reload the keys are on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"} ({KeysAt(grid)}), not a live element inside the surface");
        findings.AssertNone("A landed sort save whose reopen failed did not reload with the keys on a live element");
    });

    /// <summary>The red team's M1 (CB-35b; the lead keeps the broad landing): the surface's one
    /// landing, <c>BaseSurfaceView.LandInSurface</c>, serves Escape from the quick filter, the
    /// tab landing (<c>MainWindow</c>'s editor region, F6's ring) and the region guard's
    /// landing, so each lands on the row the base keeps selected. This is the tab landing. The
    /// reader takes topic-45, goes to the quick filter (WPF's grid drops its current cell as the
    /// keys leave it, #2158), leaves the Base tab's surface for the tab bar, and comes back by
    /// the tab landing: before anything published, and after a filter and its clear, which ran
    /// with the keys in the field. The keys land on topic-45's row, the grid's current row is
    /// the reader's, and the landing says nothing.</summary>
    [Theory]
    [InlineData("before anything publishes")]
    [InlineData("after a filter and its clear")]
    public void TheTabLandingAfterTheBaseFilterLandsOnTheKeptRow(string route) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        TextBox field = surface.QuickFilterForTests;
        var findings = new Findings();
        SeatTheReader(host, grid, model);
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        Assert.False(CurrentIsKeptRow(grid), CurrencyDropPremise);
        if (route == "after a filter and its clear")
        {
            field.Text = "topic-4";
            SettleUntil(host, () => model.QuickFilterActive && grid.Grid.Items.Count == 10, "premise: the filter 'topic-4' never published");
            field.Text = string.Empty;
            SettleUntil(host, () => !model.QuickFilterActive && grid.Grid.Items.Count == 60, "premise: the cleared filter never published");
            DrainTheBase(host, model);
        }

        Assert.True(host.Land(ShellRegionKind.TabBar), "premise: the tab bar refused the keys");
        host.Settle();
        Assert.False(surface.IsKeyboardFocusWithin, $"premise: the keys stayed in the Base's surface, on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, after the tab bar took them");
        findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"premise: the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected before the tab landing, not {KeptNote}");
        List<A11yEvent> said = Tap(grid);
        Assert.True(host.Land(ShellRegionKind.Editor), "premise: the editor region refused the Base tab");
        findings.Expect(KeysOnKeptRow(grid), $"at the tab landing's return the keys are on {KeysAt(grid)}, not on {KeptNote}'s row");
        host.Settle();
        host.Settle();
        findings.Expect(KeysOnKeptRow(grid), $"after the tab landing the keys are on {KeysAt(grid)}, not on {KeptNote}'s row");
        findings.Expect(CurrentIsKeptRow(grid), $"after the tab landing the grid's current row is {CurrentAt(grid)}, not {KeptNote}");
        findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"after the tab landing the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        findings.Expect(!said.Any(line => line is A11yEvent.GridRowMoved or A11yEvent.GridCellMoved), $"the tab landing said a move: {string.Join(" | ", said)}");

        findings.AssertNone($"The tab landing in a Base ({route}) left the reader's row");
    });

    /// <summary>The CB-35b field pass's tab-switch-next-prev row (NVDA, one run): a switch to
    /// another tab and back lands on the row the base keeps selected. The reader opens topic-01,
    /// duplicates its tab, and opens the base in the copy. The reader then arrows down from the
    /// first row to topic-45, so the grid scrolls the first row out of view. Show Next Tab goes to
    /// topic-01, and Show Previous Tab comes back to the base, by the workspace's commands and by
    /// the window's chords. The keys land on topic-45's row, the grid's current row and the base's
    /// selected row stay topic-45, and the round trip says no move. In the field the keys came
    /// back on topic-27's row, and the grid said that row's move. Round 6 (facts 1 and 2): the
    /// return is also read by <see cref="KeptRowLanding"/>, so the keys reach topic-45's cell
    /// first and only, and the workspace says <c>TabFocused</c> once. The old reads stay as
    /// guards.</summary>
    [Theory]
    [InlineData("by the commands")]
    [InlineData("by the chords")]
    public void TabLanding_TheSwitchBackToTheBaseLandsOnTheKeptRow(string route) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        host.Workspace.OpenPath("topic-01.md");
        host.Settle();
        host.Settle();
        host.Workspace.DuplicateTabCommand.Execute(null);
        host.Settle();
        host.Settle();
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
        string TabPaths() => string.Join(", ", group.Tabs.Select(tab => tab.Path));
        Assert.True(
            group.Tabs.Count == 2
                && group.Tabs[0].Path.EndsWith("topic-01.md", StringComparison.Ordinal)
                && ReferenceEquals(group.Tabs[1].Base, model)
                && ReferenceEquals(group.ActiveTab, group.Tabs[1]),
            $"premise: the tabs are {TabPaths()} with tab {group.Tabs.IndexOf(group.ActiveTab!) + 1} active, not topic-01 and the base, the base active");
        WorkspaceTabViewModel noteTab = group.Tabs[0];
        WorkspaceTabViewModel baseTab = group.Tabs[1];
        AccessibleDataGrid grid = surface.GridForTests;

        Assert.True(grid.FocusFirstCell(), "premise: the grid's first row refused the keys");
        host.Settle();
        host.Settle();
        Assert.True(
            Keyboard.FocusedElement is DataGridCell { DataContext: BaseGridRowViewModel { Row.FilePath: "topic-00.md" } },
            $"premise: the keys are on {KeysAt(grid)}, not on the first row, topic-00.md");
        for (int press = 0; press < 45; press++)
        {
            PressThroughTheWindow(host, Key.Down, ModifierKeys.None);
            host.Settle();
        }

        host.Settle();
        Assert.True(KeysOnKeptRow(grid), $"premise: 45 Downs from the first row left the keys on {KeysAt(grid)}, not on {KeptNote}'s row");
        Assert.True(CurrentIsKeptRow(grid), $"premise: 45 Downs from the first row left the grid's current row on {CurrentAt(grid)}, not on {KeptNote}");
        Assert.True(model.SelectedRow?.FilePath == KeptNote, $"premise: 45 Downs from the first row left the base keeping {model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        int[] shown = RowsInView(grid);
        int keptIndex = grid.Grid.Items.IndexOf(grid.Grid.CurrentCell.Item);
        string scrolled = $"the viewport showed rows {(shown.Length == 0 ? "none" : $"{shown[0]} to {shown[^1]}")}, "
            + $"row 0's container was {(grid.Grid.ItemContainerGenerator.ContainerFromIndex(0) is null ? "not realized" : "realized")}, "
            + $"and {Descendants<DataGridRow>(grid.Grid).Count()} rows were realized";
        Assert.True(
            shown.Length > 0 && shown[0] > 0 && shown.Contains(keptIndex),
            $"premise: the grid never scrolled the first row out of view and kept row {keptIndex} in it: {scrolled}");

        var findings = new Findings();
        List<A11yEvent> said = Tap(grid);
        void Switch(bool next)
        {
            if (route == "by the commands")
            {
                (next ? host.Workspace.NextTabCommand : host.Workspace.PreviousTabCommand).Execute(null);
            }
            else
            {
                PressThroughTheWindow(host, next ? Key.OemCloseBrackets : Key.OemOpenBrackets, ModifierKeys.Control | ModifierKeys.Shift);
            }

            host.Settle();
            host.Settle();
        }

        Switch(next: true);
        Assert.True(
            ReferenceEquals(group.ActiveTab, noteTab),
            $"premise: Show Next Tab ({route}) left {group.ActiveTab?.Path ?? "no tab"} active, not topic-01.md");
        Assert.False(
            surface.IsKeyboardFocusWithin,
            $"premise: the keys stayed in the Base's surface, on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, after Show Next Tab ({route})");
        findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"in topic-01's tab the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");

        // The return's record goes to the test output on every run, red or green.
        using var landing = new KeptRowLanding(host, surface, model);
        try
        {
            Switch(next: false);
            Assert.True(
                ReferenceEquals(group.ActiveTab, baseTab),
                $"premise: Show Previous Tab ({route}) left {group.ActiveTab?.Path ?? "no tab"} active, not the base");
            Assert.True(
                ReferenceEquals(Descendants<BaseSurfaceView>(host.Shell).SingleOrDefault(view => view.IsVisible), surface),
                "premise: the base came back in another surface than the one whose grid the tap hears");
            findings.Expect(KeysOnKeptRow(grid), $"after the switch back the keys are on {KeysAt(grid)}, not on {KeptNote}'s row");
            findings.Expect(CurrentIsKeptRow(grid), $"after the switch back the grid's current row is {CurrentAt(grid)}, not {KeptNote}");
            findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"after the switch back the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
            findings.Expect(!said.Any(line => line is A11yEvent.GridRowMoved or A11yEvent.GridCellMoved), $"the switch away and back said a move: {string.Join(" | ", said)}");
            landing.ExpectFirstAndOnly(findings, $"the switch back ({route})", tabFocused: 1);

            findings.AssertNone($"The switch back to the Base tab ({route}) left the reader's row; before the switch {scrolled}; on the return {landing.Line()}");
        }
        finally
        {
            TellTheRun($"{route}, the return: {landing.Line()}");
        }
    });

    // ------------------------------------------------------------------ the tab landing on the kept row (round 6)

    /// <summary>CB-35b round 6, fact 3: a click on the base's tab header, from topic-01's
    /// editor, lands on the row the base keeps selected, first and only, and the workspace says
    /// <c>TabFocused</c> once. WPF's tab item selects the tab and moves the keys into the first
    /// stop of its content, and a click posts no editor landing after it.</summary>
    [Fact]
    public void TabLanding_AClickOnTheBaseTabFromTheNoteLandsOnTheKeptRow() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        GoToTheNote(host, tabs);
        TabItem header = HeaderOf(host, tabs.BaseTab);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model);

        Click(header);
        host.Settle();
        host.Settle();

        ExpectTheBaseBack(host, tabs, "the click on the base's tab");
        landing.ExpectFirstAndOnly(findings, "the click on the base's tab", tabFocused: 1);
        TellTheRun($"the click on the base's tab: {landing.Line()}");
        findings.AssertNone("A click on the base's tab from topic-01 did not land on the reader's row first and only");
    });

    /// <summary>CB-35b round 6, fact 4: a click on the base's tab header while it is already the
    /// selected tab, with the keys on the kept row's cell, leaves them there. No focus change
    /// lands anywhere but that cell, the grid says no move, the workspace announces no tab, and
    /// the base keeps the row. The lead's ruling: the summary is a stray stop. Principal V reads
    /// head as moving the keys to the summary. WPF's tab item may instead keep them on the
    /// header for this click; the record in the
    /// test output says which.</summary>
    [Fact]
    public void TabLanding_AClickOnTheSelectedBaseTabKeepsTheKeysOnTheKeptRow() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        TabItem header = HeaderOf(host, tabs.BaseTab);
        Assert.True(header.IsSelected, "premise: the base's tab is not the selected one");
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model);

        Click(header);
        host.Settle();
        host.Settle();

        findings.Expect(landing.Changes.All(change => change.OnKeptRow), $"the click on the selected base tab moved the keys: {landing.PathLine()}");
        landing.ExpectTheEnd(findings, "the click on the selected base tab", tabFocused: 0);
        TellTheRun($"the click on the selected base tab: {landing.Line()}");
        findings.AssertNone("A click on the selected base tab took the keys off the reader's row");
    });

    /// <summary>CB-35b round 6, fact 5: Control+Tab and Control+Shift+Tab from topic-01's editor
    /// switch to the base (two tabs, so both go there) and land on the kept row, first and only,
    /// with <c>TabFocused</c> once. AvalonEdit binds only plain Tab and Shift+Tab, so the key
    /// reaches the tab control; if the editor or the window kept it, the fact says so. WPF's tab
    /// control moves the keys into the content under Control+Tab navigation, a posted landing
    /// does not follow, and on head the grid's Control+Tab active element is a stale cell.</summary>
    [Theory]
    [InlineData("Control+Tab")]
    [InlineData("Control+Shift+Tab")]
    public void TabLanding_ControlTabFromTheNoteLandsOnTheKeptRow(string chord) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        GoToTheNote(host, tabs);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model);

        PressThroughTheWindow(host, Key.Tab, ChordModifiers(chord));
        host.Settle();
        host.Settle();

        bool switched = ReferenceEquals(tabs.Group.ActiveTab, tabs.BaseTab);
        findings.Expect(switched, $"{chord} from topic-01's editor left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not the base: the editor or the window kept the key");
        if (switched)
        {
            ExpectTheBaseBack(host, tabs, chord);
            landing.ExpectFirstAndOnly(findings, $"{chord} from topic-01's editor", tabFocused: 1);
        }

        TellTheRun($"{chord} from topic-01's editor: {landing.Line()}");
        findings.AssertNone($"{chord} from topic-01 did not land on the reader's row first and only");
    });

    /// <summary>CB-35b round 6, fact 6: Tab from the base's quick filter lands on the kept row,
    /// first and only, and says nothing. The quick filter is the last stop of the surface's
    /// header, so on head WPF's Tab goes to the first realized cell of the grid in tree order.
    /// Rule B reads its own record of the Tab press, never the keyboard's state, so the press
    /// holds no VK_TAB in the thread's key state: <see cref="PressThroughTheWindow"/> holds only
    /// the modifiers.</summary>
    [Fact]
    public void TabLanding_TabFromTheBaseFilterLandsOnTheKeptRow() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReader(host, grid, model);
        Assert.True(surface.QuickFilterForTests.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        Assert.False(CurrentIsKeptRow(grid), CurrencyDropPremise);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model);

        PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
        host.Settle();
        host.Settle();

        landing.ExpectFirstAndOnly(findings, "Tab from the quick filter", tabFocused: 0);
        TellTheRun($"Tab from the quick filter: {landing.Line()}");
        findings.AssertNone("Tab from the Bases quick filter did not land on the reader's row first and only");
    });

    /// <summary>CB-35b, the order guard (the lead's ruling [45]). It replaces fact 7's first half,
    /// and its backward window cycle takes in fact 7's second half, Shift+Tab into the Bases dock
    /// from the stop after it: the keys keep head's Tab order, pinned here from a run on head (the
    /// capture hold's part 1). Four walks, each one press at a time through WPF's input pipeline
    /// and settled after each press, as a reader's keys come. A base tab's stops forward: Tab from
    /// its tab header until the keys leave the tab control. The same stops backward: after the
    /// forward walk, Shift+Tab from where it ended until the keys are back on the header, which
    /// must be the forward walk reversed. The window's whole cycle with the Bases dock shown: Tab
    /// from the window's first stop until the keys are back on it, which must be head's cycle as
    /// <see cref="AssertTheWindowsCycle"/> holds it (#2165 moved the dock grid's summary into the
    /// dock's own stops). The same cycle backward (the lead's ruling (i)): Shift+Tab from the
    /// window's first stop until the keys are back on it, which must be head's backward cycle in
    /// the same way; it reads, by name, the stop on which Shift+Tab enters the dock. A stop is named by
    /// <see cref="StopName"/>, and a run of stops with one
    /// name is one entry, so a grid's cells are one entry: which cells a grid realizes, and so how
    /// many of them the keys visit, depends on the window's size. Which cell the keys enter a grid
    /// on is the landing facts' to read, not this guard's. The reader sits on topic-45. Each walk
    /// goes to the test output. The pins hold head's order, captured on 2026-12-14 by hold C on
    /// head-c (head-f with M3-A's Grids.cs) in two runs that agreed.</summary>
    [Theory]
    [InlineData("a base tab, forward from its header")]
    [InlineData("a base tab, backward to its header")]
    [InlineData("the window's cycle with the dock shown")]
    [InlineData("the window's cycle backward with the dock shown")]
    public void TabLanding_TheTabOrderIsHeads(string route) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        if (route.StartsWith("the window's cycle", StringComparison.Ordinal))
        {
            bool walkBackward = route.Contains("backward", StringComparison.Ordinal);
            string[] heads = walkBackward ? HeadsWindowCycleBackwardWithTheDock : HeadsWindowCycleWithTheDock;
            (BaseSurfaceView dock, BaseDocumentViewModel docked) = OpenTheDockedBase(host);
            SeatTheReader(host, dock.GridForTests, docked);
            Assert.True(host.Shell.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)), "premise: the window's traversal to its first stop moved nothing");
            host.Settle();
            IInputElement start = Keyboard.FocusedElement ?? throw new InvalidOperationException("premise: the window's first stop left the keys nowhere");
            List<string> cycle = WalkTheStops(host, start, walkBackward ? ModifierKeys.Shift : ModifierKeys.None, () => ReferenceEquals(Keyboard.FocusedElement, start));
            TellTheRun($"{route}: {string.Join(" -> ", cycle)}");
            AssertTheWindowsCycle(route, cycle, heads, walkBackward);
            return;
        }

        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        SeatTheReader(host, surface.GridForTests, model);
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");
        TabItem header = HeaderOf(host, tab);
        TabControl tabs = Above<TabControl>(header) ?? throw new InvalidOperationException("premise: the base's tab header is in no tab control");
        Assert.True(header.Focus(), "premise: the base's tab header refused the keys");
        host.Settle();
        List<string> forward = WalkTheStops(host, header, ModifierKeys.None, () => !tabs.IsKeyboardFocusWithin);
        TellTheRun($"a base tab, forward from its header: {string.Join(" -> ", forward)}");
        if (route.StartsWith("a base tab, forward", StringComparison.Ordinal))
        {
            Assert.True(
                forward.SequenceEqual(HeadsBaseTabOrder),
                $"{route}: the keys went {string.Join(" -> ", forward)}, not head's {string.Join(" -> ", HeadsBaseTabOrder)}");
            return;
        }

        List<string> backward = WalkTheStops(host, Keyboard.FocusedElement, ModifierKeys.Shift, () => ReferenceEquals(Keyboard.FocusedElement, header));
        List<string> reversed = [.. Enumerable.Reverse(forward)];
        TellTheRun($"{route}: {string.Join(" -> ", backward)}");
        Assert.True(
            backward.SequenceEqual(reversed),
            $"{route}: the keys went {string.Join(" -> ", backward)}, not the forward walk reversed, {string.Join(" -> ", reversed)}");
        Assert.True(
            forward.SequenceEqual(HeadsBaseTabOrder),
            $"{route}: the forward walk went {string.Join(" -> ", forward)}, not head's {string.Join(" -> ", HeadsBaseTabOrder)}");
    });

    /// <summary>#2165: with a grid shown in the right pane, the window's Tab cycle starts on the
    /// window's first control. A grid's summary has TabIndex 1 (AccessibleDataGrid), and with no
    /// tab group between it and the window it sorted first in the window's own cycle: Tab past
    /// the right pane's last stop, RightPaneMorePanels, wrapped to the summary, and the window's
    /// traversal to its first stop left the keys on it. That was measured with the Bases dock
    /// (#2165); the Bibliography leaf, the right pane's other host of a grid, has the same chain
    /// by reading. The window's first control is <see cref="WindowsFirstControl"/>.</summary>
    [Theory]
    [InlineData("the dock", "Tab past the right pane's last stop")]
    [InlineData("the dock", "the window's traversal to its first stop")]
    [InlineData("the bibliography", "Tab past the right pane's last stop")]
    [InlineData("the bibliography", "the window's traversal to its first stop")]
    public void TabLanding_WithARightPaneGridTheCycleStartsOnTheFirstControl(string shown, string route) => Sta(() =>
    {
        bool dock = shown == "the dock";
        using var host = new ShownShell(dock ? BaseFixture() : BibliographyFixture());
        WindowActivation.Activate(host.Shell);
        string summary;
        if (dock)
        {
            _ = OpenTheDockedBase(host);
            summary = "TextBlock(BasesDockGridSummary)";
        }
        else
        {
            _ = ShowTheBibliography(host);
            summary = "TextBlock(BibliographyEntriesSummary)";
        }

        if (route.StartsWith("Tab", StringComparison.Ordinal))
        {
            Button last = host.Shell.RightPaneMorePanelsButton;
            Assert.True(
                last.Focus() && ReferenceEquals(last, Keyboard.FocusedElement),
                $"premise: the right pane's last stop refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
            host.Settle();
            PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
            host.Settle();
        }
        else
        {
            Assert.True(
                host.Shell.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)),
                "premise: the window's traversal to its first stop moved nothing");
            host.Settle();
        }

        string landed = StopName(Keyboard.FocusedElement);
        TellTheRun($"{shown}, {route}: the keys landed on {landed}");
        Assert.True(
            landed == WindowsFirstControl,
            $"with {shown} shown, {route} left the keys on {landed}, not on the window's first control, {WindowsFirstControl}"
            + (landed == summary ? "; the grid's summary sorts first in the window's cycle" : string.Empty));
    });

    /// <summary>#2165, inside the Bibliography leaf: Tab from the leaf's search box reaches the
    /// entries' summary before their cells, so the summary is read beside the grid it counts.
    /// By reading, with no tab group around the grid the summary sorts first in the window's
    /// cycle, so Tab from the search box passes it by and goes to the cells; the dock's case is
    /// the one #2165 measured. The walk goes on until the keys leave the leaf, and goes to the
    /// test output.</summary>
    [Fact]
    public void TabLanding_TabFromTheBibliographysSearchReachesTheEntriesSummaryBeforeTheirCells() => Sta(() =>
    {
        using var host = new ShownShell(BibliographyFixture());
        WindowActivation.Activate(host.Shell);
        (_, TextBox field, _) = ShowTheBibliography(host);
        FrameworkElement leaf = host.Shell.BibliographyLeafBody;
        Assert.True(
            field.Focus() && ReferenceEquals(field, Keyboard.FocusedElement),
            $"premise: the bibliography's search box refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        host.Settle();

        List<string> stops = WalkTheStops(host, field, ModifierKeys.None, () => !leaf.IsKeyboardFocusWithin);
        TellTheRun($"Tab from the bibliography's search box: {string.Join(" -> ", stops)}");
        int summary = stops.IndexOf("TextBlock(BibliographyEntriesSummary)");
        int cells = stops.FindIndex(stop => stop.StartsWith("cells of ", StringComparison.Ordinal));
        Assert.True(
            summary > 0 && cells > summary,
            $"Tab from the bibliography's search box went {string.Join(" -> ", stops)}, not to the entries' summary before their cells");
    });

    /// <summary>#2165: the window's first control, the stop after the dock grid's summary in
    /// head's capture of the window's cycle (<see cref="HeadsWindowCycleWithTheDock"/>).</summary>
    private const string WindowsFirstControl = "Button(SidebarNewNote)";

    /// <summary>#2165: the order guard's check of the window's cycle with the Bases dock shown,
    /// <paramref name="cycle"/>, against head's capture of it, <paramref name="heads"/>. With the
    /// dock's leaf body a tab group of its own the dock grid's summary leaves the cycle's ends for
    /// the dock's own stops, and no capture of that order has been made, so the check holds the
    /// cycle to head's by its structure: it starts and ends on
    /// <see cref="WindowsFirstControl"/>; it has the summary once, between EmptyPaneSearchVault
    /// and BaseRefresh in the walk's direction; and without the summary it is head's cycle without
    /// it, both opened at the window's first control.</summary>
    private static void AssertTheWindowsCycle(string route, List<string> cycle, string[] heads, bool backward)
    {
        const string summary = "TextBlock(BasesDockGridSummary)";
        string walked = string.Join(" -> ", cycle);
        Assert.True(
            cycle.Count > 2 && cycle[0] == WindowsFirstControl && cycle[^1] == WindowsFirstControl,
            $"{route}: the keys went {walked}, not from the window's first control, {WindowsFirstControl}, back to it");
        string before = backward ? "Button(BaseRefresh)" : "Button(EmptyPaneSearchVault)";
        string after = backward ? "Button(EmptyPaneSearchVault)" : "Button(BaseRefresh)";
        int at = cycle.IndexOf(summary);
        Assert.True(
            cycle.Count(stop => stop == summary) == 1 && at > 0 && cycle[at - 1] == before && cycle[at + 1] == after,
            $"{route}: the keys went {walked}, with the dock grid's summary not once, between {before} and {after}");
        List<string> rest = OpenAtTheFirstControl(cycle, summary);
        List<string> headsRest = OpenAtTheFirstControl(heads, summary);
        Assert.True(
            rest.SequenceEqual(headsRest),
            $"{route}: without the dock grid's summary the keys went {string.Join(" -> ", rest)}, "
            + $"not head's {string.Join(" -> ", headsRest)}");
    }

    /// <summary>A walked cycle's stops once round: the last entry, the return to the first, left
    /// out, <paramref name="left"/> left out, and the rest turned to start on
    /// <see cref="WindowsFirstControl"/>.</summary>
    private static List<string> OpenAtTheFirstControl(IReadOnlyList<string> cycle, string left)
    {
        List<string> stops = [.. cycle.Take(cycle.Count - 1).Where(stop => stop != left)];
        int first = stops.IndexOf(WindowsFirstControl);
        return first < 0 ? stops : [.. stops.Skip(first), .. stops.Take(first)];
    }

    /// <summary>CB-35b round 6, fact 7 (the second half): Shift+Tab into the base from the
    /// region after it lands on the kept row, first and only. The presses start on the status bar
    /// and go back through the stops between it and the base (P1's record of this route passes
    /// the right pane's RightPaneMorePanels, a ListBoxItem and PanelOutlineNotice). Shift+Tab is
    /// pressed until the keys enter the surface, at most 60 times. On
    /// head the entry from the end lands on the last realized cell; under (c'') record P hands
    /// that landing to the kept row's cell. The
    /// order the keys took goes to the test output.</summary>
    [Fact]
    public void TabLanding_ShiftTabIntoTheBaseFromTheRegionAfterItLandsOnTheKeptRow() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReader(host, grid, model);
        Assert.True(host.Land(ShellRegionKind.StatusBar), "premise: the status bar refused the keys");
        host.Settle();
        Assert.False(surface.IsKeyboardFocusWithin, $"premise: the keys stayed in the base, on {Describe(Keyboard.FocusedElement)}, after the status bar took them");
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model);

        int presses = 0;
        while (!surface.IsKeyboardFocusWithin && presses < 60)
        {
            PressThroughTheWindow(host, Key.Tab, ModifierKeys.Shift);
            host.Settle();
            presses++;
        }

        host.Settle();
        TellTheRun($"Shift+Tab into the base, {presses} presses from the status bar: {landing.Line()}");
        Assert.True(surface.IsKeyboardFocusWithin, $"premise: {presses} presses of Shift+Tab from the status bar never entered the base: {landing.PathLine()}");
        landing.ExpectFirstAndOnly(findings, $"Shift+Tab into the base ({presses} presses from the status bar)", tabFocused: 0);
        findings.AssertNone("Shift+Tab into the base from the region after it did not land on the reader's row first and only");
    });

    /// <summary>CB-35b round 6, fact 8 (ruling C): an empty result never puts the keys in the
    /// grid. The reader takes topic-45, then filters the base with 'zzz', which matches nothing:
    /// the empty state shows and the grid collapses. A result with no rows binds nothing, so the
    /// collapsed grid keeps the rows it had, and the premise reads the result, not the grid's
    /// rows. The filter lasts only while its tab is the active one (contract C5: activating
    /// another tab clears it), so both routes stay on the base's tab. By Tab from the quick
    /// filter, and by the editor region's landing (F6's, from the status bar), no focus change is
    /// a grid or anything inside one, and no tab is announced. The region's landing, with nothing
    /// to land on in the grid, lands in the quick filter. The order the keys took goes to the
    /// test output.</summary>
    [Theory]
    [InlineData("by Tab from the quick filter")]
    [InlineData("by the editor region's landing")]
    public void TabLanding_AnEmptyResultNeverPutsTheKeysInTheGrid(string route) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReader(host, grid, model);
        TextBox field = surface.QuickFilterForTests;
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        field.Text = "zzz";
        bool Empty() => model.QuickFilterActive && model.Result is { Rows.Length: 0 } && surface.EmptyStateForTests.IsVisible && !grid.IsVisible;
        SettleUntil(host, Empty, "premise: the filter 'zzz' never published its empty result, with the grid collapsed");
        DrainTheBase(host, model);
        if (route != "by Tab from the quick filter")
        {
            Assert.True(host.Land(ShellRegionKind.StatusBar), "premise: the status bar refused the keys");
            host.Settle();
            Assert.True(Empty(), "premise: the empty result did not last while the keys were in the status bar");
        }

        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model);

        if (route == "by Tab from the quick filter")
        {
            PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
        }
        else
        {
            findings.Expect(host.Land(ShellRegionKind.Editor), "the editor region's landing was refused");
        }

        host.Settle();
        host.Settle();

        Assert.True(Empty(), $"premise: the empty result did not last through the act ({route})");
        findings.Expect(!landing.Changes.Any(change => change.InAGrid), $"{route}, a grid or a cell held the keys: {landing.PathLine()}");
        findings.Expect(
            route == "by Tab from the quick filter" || field.IsKeyboardFocused,
            $"after the editor region's landing the keys are on {Describe(Keyboard.FocusedElement)}, not in the quick filter");
        findings.Expect(landing.TabFocused == 0, $"{route}, the workspace said TabFocused {landing.TabFocused} times");
        TellTheRun($"the empty base, {route}: {landing.Line()}");
        findings.AssertNone($"An empty grid held the keys ({route})");
    });

    /// <summary>CB-35b round 6, fact 9 (recast, ruling 2): a click on the second group's base
    /// tab lands on the kept row. Topic-01 and the base share a group, the reader on topic-45.
    /// Split Right shows topic-01 in a second group, where the base opens in a new tab on the
    /// same document, and Show Previous Tab goes back to topic-01. That group shows the base in
    /// its own surface. A click on that base tab's header, from topic-01's editor, lands on
    /// topic-45's cell first and only, with no stop inside the base before it, and the workspace
    /// says <c>TabFocused</c> once. A seat deferred because the kept row's cell was not yet
    /// realized (the NotYet arm) leaves the keys on the stop WPF chose first, so this fact reads
    /// it as a stop before the row; the test output gives the surface's NotYet count where the
    /// tree keeps one. The grid-level fact
    /// <c>GridLandingTests.ARowCellNotYetRealizedIsSeatedOnceItIs</c> reads the deferred seat, and
    /// <see cref="TabLanding_AClickOnTheBaseTabSeatsTheKeptRowOnceItsCellCanBeRealized"/> reads it
    /// through the shell.
    /// Where the keys were as the click returned goes to the test output.</summary>
    [Fact]
    public void TabLanding_AClickOnTheSecondGroupsBaseTabLandsOnTheKeptRow() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        GoToTheNote(host, tabs);
        host.Workspace.SplitRightCommand.Execute(null);
        host.Settle();
        host.Settle();
        WorkspaceGroupViewModel second = host.Workspace.ActiveGroup;
        Assert.False(ReferenceEquals(second, tabs.Group), "premise: Split Right made no second group");
        host.Workspace.OpenPath("Notes.base", WorkspaceOpenTarget.NewTab);
        host.Workspace.PreviousTabCommand.Execute(null);
        host.Settle();
        host.Settle();
        WorkspaceTabViewModel secondBase = Assert.Single(second.Tabs, tab => tab.Path.EndsWith("Notes.base", StringComparison.Ordinal));
        Assert.True(ReferenceEquals(secondBase.Base, tabs.Model), "premise: the second group's base tab does not share the first group's base document");
        Assert.False(ReferenceEquals(second.ActiveTab, secondBase), "premise: the second group's base tab stayed active");
        BaseSurfaceView surface = Assert.Single(
            Descendants<BaseSurfaceView>(host.Shell),
            view => Above<TabControl>(view) is { } control && control.Items.Contains(secondBase));
        Assert.True(KeysInAnEditor(), $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not in the second group's topic-01 editor");
        TabItem header = HeaderOf(host, secondBase);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, tabs.Model);

        Click(header);
        string atTheReturn = Describe(Keyboard.FocusedElement);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnRow(surface.GridForTests, KeptNote), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        Assert.True(ReferenceEquals(second.ActiveTab, secondBase), $"premise: the click left {second.ActiveTab?.Path ?? "no tab"} active, not the second group's base");
        landing.ExpectFirstAndOnly(findings, "the click on the second group's base tab", tabFocused: 1);
        TellTheRun($"the click on the second group's base tab: as the click returned the keys were on {atTheReturn}; {landing.Line()}");
        findings.AssertNone("A click on the second group's base tab did not land on the reader's row first and only");
    });

    /// <summary>CB-35b round 6, fact 10: from one base to another in the same group, the keys
    /// land on the second base's kept row, not the first's. Notes.base keeps topic-45 and
    /// Other.base keeps topic-12; one surface shows both tabs, so the switch swaps its model.
    /// Five routes: the chord, from Notes.base's kept cell; Control+Tab, from Notes.base's quick
    /// filter, because a grid cell keeps Control+Tab (fact 17); a click on Other.base's tab
    /// header, from Notes.base's kept cell; Control+Tab from the quick filter after a filter and
    /// its clear; and a click on Other.base's tab from the quick filter after a filter and its
    /// clear, where only the bind's restore of Other.base's own row keeps it. In the plain
    /// quick-filter route the grid has dropped its current cell (#2158). After a filter and its
    /// clear, ruling 4's re-seat has put the grid's current cell back on topic-45, so the switch
    /// starts with a current row, as from the kept cell. The keys reach topic-12's cell first and
    /// only, the workspace says <c>TabFocused</c> once, and both bases keep their rows.</summary>
    [Theory]
    [InlineData("by the chord")]
    [InlineData("by Control+Tab from the quick filter")]
    [InlineData("by a click on Other.base's tab from Notes.base's kept cell")]
    [InlineData("by Control+Tab from the quick filter after a filter and its clear")]
    [InlineData("by a click on Other.base's tab from the quick filter after a filter and its clear")]
    public void TabLanding_FromOneBaseToAnotherLandsOnTheOthersKeptRow(string route) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(withOther: true));
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel first) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
        WorkspaceTabViewModel firstTab = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");
        SeatTheReader(host, grid, first);

        host.Workspace.OpenPath("Other.base", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel secondTab = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active after Other.base opened");
        BaseDocumentViewModel second = Assert.IsType<BaseDocumentViewModel>(secondTab.Base);
        Assert.False(ReferenceEquals(second, first), "premise: Other.base opened on Notes.base's document");
        SettleUntil(
            host,
            () => ReferenceEquals(surface.Model, second) && second.State == BaseLoadState.Ready && grid.Grid.Items.Count == 60,
            "premise: Other.base never showed its 60 rows in the same surface");
        DrainTheBase(host, second);
        SeatTheReaderOn(host, grid, second, OtherKept);

        host.Workspace.PreviousTabCommand.Execute(null);
        host.Settle();
        host.Settle();
        Assert.True(
            ReferenceEquals(group.ActiveTab, firstTab) && ReferenceEquals(surface.Model, first),
            "premise: Show Previous Tab did not bring Notes.base back in the same surface");
        DrainTheBase(host, first);
        SeatTheReader(host, grid, first);
        bool fromTheFilter = route.Contains("from the quick filter", StringComparison.Ordinal);
        if (fromTheFilter)
        {
            TextBox field = surface.QuickFilterForTests;
            Assert.True(field.Focus(), "premise: Notes.base's quick filter refused the keys");
            host.Settle();
            if (route.EndsWith("after a filter and its clear", StringComparison.Ordinal))
            {
                field.Text = "topic-4";
                SettleUntil(host, () => first.QuickFilterActive && grid.Grid.Items.Count == 10, "premise: the filter 'topic-4' never published its ten rows");
                DrainTheBase(host, first);
                field.Text = string.Empty;
                SettleUntil(host, () => !first.QuickFilterActive && grid.Grid.Items.Count == 60, "premise: the cleared filter never showed the 60 rows again");
                DrainTheBase(host, first);
                Assert.True(
                    ReferenceEquals(Keyboard.FocusedElement, field),
                    $"premise: after the filter and its clear the keys are on {Describe(Keyboard.FocusedElement)}, not in Notes.base's quick filter");
                Assert.True(
                    CurrentIsKeptRow(grid),
                    $"premise: after the filter and its clear the grid's current row is {CurrentAt(grid)}, not {KeptNote}: ruling 4's re-seat did not run");
                Assert.True(first.SelectedRow?.FilePath == KeptNote, $"premise: after the filter and its clear Notes.base keeps {first.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
            }
        }

        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, second, OtherKept);
        if (route == "by the chord")
        {
            PressThroughTheWindow(host, Key.OemCloseBrackets, ModifierKeys.Control | ModifierKeys.Shift);
        }
        else if (route.StartsWith("by Control+Tab", StringComparison.Ordinal))
        {
            PressThroughTheWindow(host, Key.Tab, ModifierKeys.Control);
        }
        else
        {
            Click(HeaderOf(host, secondTab));
        }

        host.Settle();
        host.Settle();

        Assert.True(
            ReferenceEquals(group.ActiveTab, secondTab) && ReferenceEquals(surface.Model, second),
            $"premise: the switch ({route}) left {group.ActiveTab?.Path ?? "no tab"} active, not Other.base in the same surface");
        landing.ExpectFirstAndOnly(findings, $"the switch to Other.base ({route})", tabFocused: 1);
        findings.Expect(first.SelectedRow?.FilePath == KeptNote, $"after the switch Notes.base keeps {first.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        TellTheRun($"the switch to Other.base ({route}): {landing.Line()}");
        findings.AssertNone($"The switch from one base to another ({route}) did not land on the other base's row first and only");
    });

    /// <summary>CB-35b round 6, the residual of fact 10 (the lead's ruling 4, D1, and amendment
    /// B): a base that keeps no row takes none from the base before it. The reader sits on
    /// topic-45 in Notes.base, and Other.base, never opened before, opens in a new tab of the
    /// same group, so the same surface shows it. The grid's first bind of Other.base restores no
    /// row: the row the grid held was Notes.base's. The keys take head's path, which amendment B
    /// keeps: the tab's own hand-off lands on the grid's summary while Other.base has not
    /// published and keeps no row, and the open's landing then takes them to Other.base's first
    /// row, topic-00. So for this route only the fact does not read first and only: inside the
    /// base the keys go to the summary, then to topic-00's cell, and nowhere else. The landing
    /// makes topic-00 Other.base's selected row, as any landing on a row does, so row commands
    /// act on the row the reader is on. The lead's four checks under D1: Other.base's selected
    /// row is never topic-45, from before its first publication to the end; it is topic-00 after
    /// the landing; the grid says nothing (no row or cell move, nor anything else); and
    /// Other.base's file is byte for byte as it was. A base's selection is kept only in memory,
    /// on its document's <c>SelectedRow</c>, and the workspace's saved layout holds no row.
    /// Notes.base keeps topic-45. How many times the workspace said <c>TabFocused</c>, and each
    /// selected row Other.base took, go to the test output.</summary>
    [Fact]
    public void TabLanding_ABaseOpenedFromAnothersKeptRowLandsOnItsFirstRow() => Sta(() =>
    {
        const string firstRow = "topic-00.md";
        using var host = new ShownShell(BaseFixture(withOther: true));
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel first) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
        SeatTheReader(host, grid, first);
        string otherFile = Path.Combine(host.Root, "Other.base");
        byte[] otherBytes = File.ReadAllBytes(otherFile);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, first, firstRow);

        host.Workspace.OpenPath("Other.base", WorkspaceOpenTarget.NewTab);
        WorkspaceTabViewModel secondTab = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active after Other.base opened");
        BaseDocumentViewModel second = Assert.IsType<BaseDocumentViewModel>(secondTab.Base);
        Assert.False(ReferenceEquals(second, first), "premise: Other.base opened on Notes.base's document");
        // Other.base loads off the window's thread and publishes on it, so nothing has written
        // its selection yet; the record below hears every write from here on.
        Assert.True(
            second.Result is null && second.SelectedRow is null,
            $"premise: Other.base published, or kept {second.SelectedRow?.FilePath ?? "no row"}, before its selected row could be heard");
        List<string> selections = [];
        second.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BaseDocumentViewModel.SelectedRow))
            {
                selections.Add(second.SelectedRow?.FilePath ?? "no row");
            }
        };
        host.Settle();
        SettleUntil(
            host,
            () => ReferenceEquals(surface.Model, second) && second.State == BaseLoadState.Ready && grid.Grid.Items.Count == 60,
            "premise: Other.base never showed its 60 rows in the same surface");
        DrainTheBase(host, second);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnRow(grid, firstRow), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        string took = selections.Count == 0 ? "none" : string.Join(" -> ", selections);
        TellTheRun($"Other.base opened from Notes.base's kept cell: Other.base's selected rows {took}; it keeps {second.SelectedRow?.FilePath ?? "no row"} selected, its current row is {CurrentAt(grid)}; {landing.Line()}");
        Assert.True(
            Keyboard.FocusedElement is DataGridCell cell && grid.Grid.IsAncestorOf(cell),
            $"premise: after the open the keys never reached a cell of the surface's grid; they are on {Describe(Keyboard.FocusedElement)}: {landing.PathLine()}");
        // Amendment B: head's path, the grid's summary first, then topic-00's cell.
        List<FocusChange> inside = [.. landing.Changes.Where(change => change.Inside)];
        findings.Expect(
            inside.Count == 2 && inside[0].Name == "TextBlock(BaseTabGridSummary)" && inside[1].OnKeptRow,
            $"the open of Other.base: inside the base the keys went {landing.PathLine()}, not to the grid's summary and then to {firstRow}'s row");
        findings.Expect(KeysOnRow(grid, firstRow), $"after the open the keys are on {KeysAt(grid)}, not on Other.base's first row, {firstRow}");
        findings.Expect(CurrentIs(grid, firstRow), $"after the open the grid's current row is {CurrentAt(grid)}, not Other.base's first row, {firstRow}");
        findings.Expect(!selections.Contains(KeptNote), $"Other.base took Notes.base's row {KeptNote} as its selected row: its selected rows went {took}");
        findings.Expect(second.SelectedRow?.FilePath == firstRow, $"after the landing Other.base keeps {second.SelectedRow?.FilePath ?? "no row"} selected, not its first row, {firstRow}");
        findings.Expect(landing.Said.Count == 0, $"the open's landing said something, a row or cell move or another line: {string.Join(" | ", landing.Said)}");
        findings.Expect(File.ReadAllBytes(otherFile).SequenceEqual(otherBytes), "the open changed Other.base's file");
        findings.Expect(first.SelectedRow?.FilePath == KeptNote, $"after the open Notes.base keeps {first.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        findings.AssertNone("A base opened from another base's kept row did not land on its own first row, silently, with that row as its selection and its file untouched");
    });

    /// <summary>CB-35b, the lead's R2 guard: a base renamed under the reader keeps the reader's
    /// row. The rename retires the base's document and makes one at the new path, for the tab
    /// that shows it (<c>RetargetBaseDocuments</c>) and for the Bases dock
    /// (<c>RedockBaseFileSilently</c>), and each surface binds the new document for the first
    /// time. The new document starts from the retired one's selected row, which the surface
    /// finds again among the new rows by its key, so the keys stay on the reader's row. The
    /// reader sits on topic-45; the session renames Notes.base to Renamed.base, as the Files
    /// sidebar does, and the workspace retargets its paths. Then the keys, the grid's current row
    /// and the new document's selected row are on topic-45. The lead's ruling (i): the base shows
    /// three columns and the reader is on topic-45's cell in the second, reached by Right, and the
    /// new document starts from the retired one's column as from its row, so the keys and the
    /// grid's current cell are in the second column after the rename too. Where the keys went and
    /// what the grid said go to the test output.</summary>
    [Theory]
    [InlineData("open in a tab")]
    [InlineData("docked")]
    public void TabLanding_ARenamedBaseKeepsTheReadersRow(string where) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(threeColumns: true));
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel retired) = where == "docked" ? OpenTheDockedBase(host) : OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: {where}, the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReader(host, grid, retired);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, retired, KeptNote));
        using var landing = new KeptRowLanding(host, surface, retired);

        _ = host.Session.RenameFile("Notes.base", "Renamed.base");
        host.Workspace.RetargetPath("Notes.base", "Renamed.base");
        host.Settle();
        SettleUntil(
            host,
            () => surface.Model is { Path: "Renamed.base", State: BaseLoadState.Ready }
                && grid.Grid.Items.Count == 60
                && surface.IsLoaded
                && surface.IsVisible,
            $"premise: {where}, the renamed base never showed its 60 rows in the same surface, loaded and shown");
        BaseDocumentViewModel renamed = surface.Model!;
        Assert.False(ReferenceEquals(renamed, retired), $"premise: {where}, the rename kept the retired document");
        DrainTheBase(host, renamed);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnKeptRow(grid), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        TellTheRun($"{where}: after the rename Renamed.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, its current row is {CurrentAt(grid)}; {landing.Line()}");
        var findings = new Findings();
        findings.Expect(KeysOnKeptRow(grid), $"{where}: after the rename the keys are on {KeysAt(grid)}, not on {KeptNote}'s row");
        findings.Expect(CurrentIsKeptRow(grid), $"{where}: after the rename the grid's current row is {CurrentAt(grid)}, not {KeptNote}");
        findings.Expect(renamed.SelectedRow?.FilePath == KeptNote, $"{where}: after the rename Renamed.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == readersIndex,
            $"{where}: after the rename the keys are on {Describe(Keyboard.FocusedElement)}, not in the reader's column, the second");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == readersIndex,
            $"{where}: after the rename the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.AssertNone($"A base renamed under the reader ({where}) did not keep the reader's row and column");
    });

    /// <summary>CB-35b, Codex round 1's finding: a folder renamed under the reader keeps the
    /// reader's row and column. The folder holds the base and its notes, so the rename moves
    /// every note row's path as well as the base's: Projects/topic-45.md becomes
    /// Archive/topic-45.md. The new document at the base's new path starts from the retired one's
    /// row with that row's path moved the same way, so the surface finds it among the new rows.
    /// Before, the seed kept the old path, matched no new row, and the keys and the selection fell
    /// to the first row. The reader sits on topic-45's cell in the second of three columns. In a
    /// tab and in the Bases dock, the keys stay in the grid through the rename. From the quick
    /// filter, the keys are in the base's quick filter when the folder is renamed, where WPF's
    /// grid has dropped its current cell (#2158); a landing the surface makes on the rows it
    /// still shows, while the new document loads, must find the kept row under its old path, and
    /// the first publication under its new one. Then the keys, the grid's current cell and the
    /// new document's selected row are on Archive/topic-45.md, in the second column. Where the
    /// keys went and what the grid said go to the test output.</summary>
    [Theory]
    [InlineData("open in a tab")]
    [InlineData("docked")]
    [InlineData("open in a tab, from the quick filter")]
    public void TabLanding_AFolderRenamedUnderTheReaderKeepsTheReadersRow(string where) => Sta(() =>
    {
        const string before = "Projects/topic-45.md";
        const string after = "Archive/topic-45.md";
        using var host = new ShownShell(FolderBaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel retired) = where == "docked"
            ? OpenTheDockedBase(host, "Projects/Notes.base")
            : OpenTheBase(host, basePath: "Projects/Notes.base");
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: {where}, the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReaderOn(host, grid, retired, before);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, retired, before));
        if (where.EndsWith("from the quick filter", StringComparison.Ordinal))
        {
            Assert.True(surface.QuickFilterForTests.Focus(), $"premise: {where}, the base's quick filter refused the keys");
            host.Settle();
            Assert.True(
                grid.Grid.CurrentCell.Column is null,
                $"premise: {where}, with the keys in the quick filter the grid's current cell is still in a column; this case reads the rename after WPF's drop (#2158)");
        }

        using var landing = new KeptRowLanding(host, surface, retired);

        _ = host.Session.RenameFolder("Projects", "Archive");
        host.Workspace.RetargetPath("Projects", "Archive");
        host.Settle();
        SettleUntil(
            host,
            () => surface.Model is { Path: "Archive/Notes.base", State: BaseLoadState.Ready }
                && grid.Grid.Items.Count == 60
                && surface.IsLoaded
                && surface.IsVisible,
            $"premise: {where}, the base never showed its 60 rows at Archive/Notes.base in the same surface, loaded and shown");
        BaseDocumentViewModel renamed = surface.Model!;
        Assert.False(ReferenceEquals(renamed, retired), $"premise: {where}, the rename kept the retired document");
        Assert.True(
            grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: after }),
            $"premise: {where}, the renamed base shows no row of {after}");
        DrainTheBase(host, renamed);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnRow(grid, after), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        TellTheRun($"{where}: after the folder rename Archive/Notes.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, its current row is {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}; the keys are on {KeysAt(grid)}; {landing.Line()}");
        var findings = new Findings();
        findings.Expect(renamed.SelectedRow?.FilePath == after, $"{where}: after the folder rename Archive/Notes.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, not {after}");
        findings.Expect(KeysOnRow(grid, after), $"{where}: after the folder rename the keys are on {KeysAt(grid)}, not on {after}'s row");
        findings.Expect(CurrentIs(grid, after), $"{where}: after the folder rename the grid's current row is {CurrentAt(grid)}, not {after}");
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == readersIndex,
            $"{where}: after the folder rename the keys are on {Describe(Keyboard.FocusedElement)}, not in the reader's column, the second");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == readersIndex,
            $"{where}: after the folder rename the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.AssertNone($"A folder renamed under the reader ({where}) did not keep the reader's row and column");
    });

    /// <summary>CB-35b, Codex round 2's second finding: two folder renames before the first
    /// base's first bind keep the reader's row and column. The reader sits on topic-45's cell in
    /// the second of three columns and goes to the quick filter, where WPF's grid drops its
    /// current cell (#2158). Projects becomes Archive; while the new document loads, the surface
    /// still shows the old rows, and a landing in it (<c>LandInSurface</c>, the landing Escape
    /// and every tab landing make) finds the kept row under its old path and writes that row,
    /// Projects/topic-45.md, back as the selection. Archive then becomes Final before the first
    /// rename's document publishes. Both renames and the landing run on the dispatcher with
    /// nothing pumped between them, so no publication binds the surface until the last
    /// document's. The second document started from the old path, which the second rename does
    /// not cover, so it dropped the first move, and its rows matched none; the keys and the
    /// selection fell to the first row. Now the second document's row is the first move's and
    /// then the second's, Final/topic-45.md, and the keys, the grid's current cell and the
    /// selection are on it, in the second column. Where the keys went goes to the test
    /// output.</summary>
    [Fact]
    public void TabLanding_TwoFolderRenamesBeforeTheFirstBindKeepTheReadersRow() => Sta(() =>
    {
        const string before = "Projects/topic-45.md";
        const string after = "Final/topic-45.md";
        using var host = new ShownShell(FolderBaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel retired) = OpenTheBase(host, basePath: "Projects/Notes.base");
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReaderOn(host, grid, retired, before);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, retired, before));
        Assert.True(surface.QuickFilterForTests.Focus(), "premise: the base's quick filter refused the keys");
        host.Settle();
        Assert.True(grid.Grid.CurrentCell.Column is null, "premise: with the keys in the quick filter the grid's current cell is still in a column; this fact reads the renames after WPF's drop (#2158)");

        _ = host.Session.RenameFolder("Projects", "Archive");
        host.Workspace.RetargetPath("Projects", "Archive");
        BaseDocumentViewModel between = surface.Model ?? throw new InvalidOperationException("premise: the surface shows no base after the first rename");
        Assert.True(between.Path == "Archive/Notes.base" && !ReferenceEquals(between, retired), $"premise: after the first rename the surface shows {between.Path}, not a new document at Archive/Notes.base");
        Assert.True(surface.LandInSurface(), "premise: the landing between the renames found nothing to land on");
        Assert.True(KeysOnRow(grid, before), $"premise: the landing between the renames left the keys on {KeysAt(grid)}, not on the old row of {before}");
        Assert.True(between.SelectedRow?.FilePath == before, $"premise: the landing between the renames left {between.SelectedRow?.FilePath ?? "no row"} selected, not the old path {before}; this fact reads the old path written back");
        _ = host.Session.RenameFolder("Archive", "Final");
        host.Workspace.RetargetPath("Archive", "Final");
        host.Settle();
        SettleUntil(
            host,
            () => surface.Model is { Path: "Final/Notes.base", State: BaseLoadState.Ready }
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: after }),
            "premise: the base never showed its 60 rows at Final/Notes.base in the same surface");
        BaseDocumentViewModel renamed = surface.Model!;
        DrainTheBase(host, renamed);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnRow(grid, after), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        TellTheRun($"two renames: Final/Notes.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, its current row is {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}; the keys are on {KeysAt(grid)}");
        var findings = new Findings();
        findings.Expect(renamed.SelectedRow?.FilePath == after, $"after two renames Final/Notes.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, not {after}");
        findings.Expect(KeysOnRow(grid, after), $"after two renames the keys are on {KeysAt(grid)}, not on {after}'s row");
        findings.Expect(CurrentIs(grid, after), $"after two renames the grid's current row is {CurrentAt(grid)}, not {after}");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == readersIndex,
            $"after two renames the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.AssertNone("Two folder renames before the first bind did not keep the reader's row and column");
    });

    /// <summary>CB-35b, Codex round 2's second finding, the joined move: a landing after two folder
    /// renames, before the first bind, finds the kept row. The reader sits on topic-45's cell in
    /// the second of three columns and goes to the quick filter. Projects becomes Archive, then
    /// Archive becomes Final, both before either new document publishes, and the reader comes
    /// back to the base (<c>LandInSurface</c>, the landing Escape and every tab landing make)
    /// while the surface still shows the Projects rows. The last document keeps
    /// Final/topic-45.md, and only a move joined from both renames, Projects to Final, matches it
    /// to the Projects row the surface shows; the second rename's move alone, Archive to Final,
    /// matches no row there, so the landing found no kept row, went to the grid's current or
    /// first row and wrote that row as the selection, and the first bind could not find
    /// topic-45. The renames and the landing run on the dispatcher with nothing pumped between
    /// them, so no publication binds the surface before the landing. Then the landing is on
    /// Projects/topic-45.md's row, and after the bind the keys, the grid's current cell and the
    /// selection are on Final/topic-45.md, in the second column. Where the keys went goes to
    /// the test output.</summary>
    [Fact]
    public void TabLanding_ALandingAfterTwoFolderRenamesBeforeTheFirstBindFindsTheKeptRow() => Sta(() =>
    {
        const string before = "Projects/topic-45.md";
        const string after = "Final/topic-45.md";
        using var host = new ShownShell(FolderBaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel retired) = OpenTheBase(host, basePath: "Projects/Notes.base");
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReaderOn(host, grid, retired, before);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, retired, before));
        Assert.True(surface.QuickFilterForTests.Focus(), "premise: the base's quick filter refused the keys");
        host.Settle();
        Assert.True(grid.Grid.CurrentCell.Column is null, "premise: with the keys in the quick filter the grid's current cell is still in a column; this fact reads the landing after WPF's drop (#2158)");

        _ = host.Session.RenameFolder("Projects", "Archive");
        host.Workspace.RetargetPath("Projects", "Archive");
        _ = host.Session.RenameFolder("Archive", "Final");
        host.Workspace.RetargetPath("Archive", "Final");
        BaseDocumentViewModel last = surface.Model ?? throw new InvalidOperationException("premise: the surface shows no base after the renames");
        Assert.True(last.Path == "Final/Notes.base" && !ReferenceEquals(last, retired), $"premise: after the renames the surface shows {last.Path}, not a new document at Final/Notes.base");
        Assert.True(last.SelectedRow?.FilePath == after, $"premise: after the renames Final/Notes.base keeps {last.SelectedRow?.FilePath ?? "no row"}, not {after}");
        Assert.True(
            grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: before }),
            $"premise: before the first bind the surface no longer shows the old row of {before}; this fact reads a landing on the old rows");

        var findings = new Findings();
        bool landed = surface.LandInSurface();
        string atTheLanding = KeysAt(grid);
        findings.Expect(landed && KeysOnRow(grid, before), $"the landing after the renames left the keys on {atTheLanding}, not on the old row of {before}");
        host.Settle();
        SettleUntil(
            host,
            () => surface.Model is { Path: "Final/Notes.base", State: BaseLoadState.Ready }
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: after }),
            "premise: the base never showed its 60 rows at Final/Notes.base in the same surface");
        BaseDocumentViewModel renamed = surface.Model!;
        DrainTheBase(host, renamed);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnRow(grid, after), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        TellTheRun($"a landing after two renames: at the landing the keys were on {atTheLanding}; Final/Notes.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, its current row is {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}; the keys are on {KeysAt(grid)}");
        findings.Expect(renamed.SelectedRow?.FilePath == after, $"after the landing and the bind Final/Notes.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, not {after}");
        findings.Expect(KeysOnRow(grid, after), $"after the landing and the bind the keys are on {KeysAt(grid)}, not on {after}'s row");
        findings.Expect(CurrentIs(grid, after), $"after the landing and the bind the grid's current row is {CurrentAt(grid)}, not {after}");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == readersIndex,
            $"after the landing and the bind the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.AssertNone("A landing after two folder renames, before the first bind, did not find the reader's row and column");
    });

    /// <summary>CB-35b, NVDA route 7D: a folder renamed from the Files tree keeps the reader's row
    /// and column. The Files tree's rename hands the workspace core's report, one moved pair per
    /// file in path order, never the folder's own pair (<c>ConsumeStructuralReport</c>). The base's
    /// pair, Projects/Notes.base to Archive/Notes.base, comes first and makes the document at the
    /// new path; that pair does not cover the reader's row, so the new document started from
    /// Projects/topic-45.md, matched no new row, and its first bind dropped the selection. The
    /// row's own pair, Projects/topic-45.md to Archive/topic-45.md, then moved nothing. Where the
    /// base stays (at the vault's root, over the folder's notes), the row's pair moved nothing
    /// either, and the next publication dropped the selection. The reader sits on topic-45's cell
    /// in the second of three columns, in the Bases dock or in a tab, and the keys go to the Files
    /// tree, else to the base's quick filter, out of the grid. The folder is renamed through the
    /// Files tree's own rename, wired to the workspace as the vault lifecycle wires it, and the
    /// vault listener's effects follow for each pair: the retarget again, then the Bases
    /// refresh. Where the base stays, a landing in the surface before that refresh must find the
    /// kept row among the old rows. Then the base keeps Archive/topic-45.md and the reader's
    /// column, and Tab from the quick filter lands on that row's cell in the second column. Where
    /// the keys went goes to the test output.</summary>
    [Theory]
    [InlineData("docked")]
    [InlineData("open in a tab")]
    [InlineData("the base stays, the row moves")]
    public void TabLanding_AFolderRenamedFromTheFilesTreeKeepsTheReadersRow(string where) => Sta(() =>
    {
        const string before = "Projects/topic-45.md";
        const string after = "Archive/topic-45.md";
        bool baseStays = where == "the base stays, the row moves";
        string basePath = baseStays ? "Notes.base" : "Projects/Notes.base";
        string renamedBasePath = baseStays ? "Notes.base" : "Archive/Notes.base";
        using var host = new ShownShell(baseStays ? FolderRowsFixture() : FolderBaseFixture());
        WindowActivation.Activate(host.Shell);
        using var files = new ShownShellSidebar(host);
        var pairs = new List<(string Old, string New)>();
        // As the vault lifecycle wires the Files tree (VaultLifecycleViewModel.InitializeWorkspace).
        files.Sidebar.RetargetRequested = (oldPath, newPath) =>
        {
            pairs.Add((oldPath, newPath));
            host.Workspace.RetargetPath(oldPath, newPath);
        };
        (BaseSurfaceView surface, BaseDocumentViewModel retired) = where == "docked"
            ? OpenTheDockedBase(host, basePath)
            : OpenTheBase(host, basePath: basePath);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: {where}, the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReaderOn(host, grid, retired, before);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, retired, before));
        string keysWent = TakeTheKeysOutOfTheGrid(host, surface, where);

        FileTreeNodeViewModel folder = Assert.Single(files.Sidebar.RootNodes, node => node.Path == "Projects");
        files.Sidebar.SelectedNode = folder;
        files.Sidebar.MutationName = "Archive";
        Assert.True(files.Sidebar.TryRenameSelected(), $"premise: {where}, the Files tree's rename failed: {files.Sidebar.Status}");
        Assert.True(pairs.Count > 1, $"premise: {where}, the Files tree reported {pairs.Count} moved pair(s), not one per file");
        Assert.True(pairs.Contains((before, after)), $"premise: {where}, the Files tree reported no pair for {before}");
        if (baseStays)
        {
            Assert.True(!pairs.Any(pair => pair.Old == basePath), $"premise: {where}, the Files tree moved the base");
        }
        else
        {
            Assert.True(
                pairs[0] == ("Projects/Notes.base", "Archive/Notes.base"),
                $"premise: {where}, the Files tree's first pair is {pairs[0].Old} to {pairs[0].New}, not the base's own");
        }

        var findings = new Findings();
        string atTheLanding = "no landing";
        if (baseStays)
        {
            Assert.True(ReferenceEquals(surface.Model, retired), $"premise: {where}, the rename replaced the base's document");
            Assert.True(
                grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: before }),
                $"premise: {where}, before the refresh the base no longer shows the old row of {before}; this case reads a landing on the old rows");
            bool landed = surface.LandInSurface();
            atTheLanding = KeysAt(grid);
            findings.Expect(landed && KeysOnRow(grid, before), $"{where}: the landing after the rename, before the refresh, left the keys on {atTheLanding}, not on the old row of {before}");
            host.Settle();
            _ = TakeTheKeysOutOfTheGrid(host, surface, where);
        }

        // The vault listener's effects for each pair (VaultLifecycleViewModel.FileChanges.cs): the
        // retarget, then the Bases refresh for both paths.
        foreach ((string oldPath, string newPath) in pairs.ToList())
        {
            host.Workspace.RetargetPath(oldPath, newPath);
        }

        foreach ((string oldPath, string newPath) in pairs.ToList())
        {
            host.Workspace.NotifyBasesOfVaultChange(newPath);
            host.Workspace.NotifyBasesOfVaultChange(oldPath);
        }

        host.Settle();
        SettleUntil(
            host,
            () => surface.Model is { State: BaseLoadState.Ready } shown
                && shown.Path == renamedBasePath
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: after })
                && surface.IsLoaded
                && surface.IsVisible,
            $"premise: {where}, the base never showed its 60 rows with {after} at {renamedBasePath} in the same surface, loaded and shown");
        BaseDocumentViewModel renamed = surface.Model!;
        Assert.True(
            baseStays == ReferenceEquals(renamed, retired),
            $"premise: {where}, the rename {(baseStays ? "replaced" : "kept")} the base's document");
        DrainTheBase(host, renamed);
        findings.Expect(renamed.SelectedRow?.FilePath == after, $"{where}: after the rename and the refresh {renamedBasePath} keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, not {after}");
        findings.Expect(renamed.ReadersColumn?.Index == readersIndex, $"{where}: after the rename and the refresh the reader's column is {renamed.ReadersColumn?.Header ?? "none"}, not the second");

        Assert.True(surface.QuickFilterForTests.Focus(), $"premise: {where}, the base's quick filter refused the keys");
        host.Settle();
        PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
        host.Settle();
        host.Settle();

        TellTheRun($"{where}: the keys went to {keysWent} for the rename; {pairs.Count} moved pairs, the first {pairs[0].Old} to {pairs[0].New}; at a landing before the refresh the keys were on {atTheLanding}; {renamedBasePath} keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected; after Tab from the quick filter the keys are on {KeysAt(grid)}, the current row is {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}");
        findings.Expect(KeysOnRow(grid, after), $"{where}: after Tab from the quick filter the keys are on {KeysAt(grid)}, not on {after}'s row");
        findings.Expect(CurrentIs(grid, after), $"{where}: after Tab from the quick filter the grid's current row is {CurrentAt(grid)}, not {after}");
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == readersIndex,
            $"{where}: after Tab from the quick filter the keys are on {Describe(Keyboard.FocusedElement)}, not in the reader's column, the second");
        findings.Expect(renamed.SelectedRow?.FilePath == after, $"{where}: after Tab from the quick filter {renamedBasePath} keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, not {after}");
        findings.AssertNone($"A folder renamed from the Files tree ({where}) did not keep the reader's row and column");
    });

    /// <summary>NVDA route 7D: the keys leave the base's grid for the Files tree, as a reader's
    /// F2 there begins, else for the base's quick filter. Returns where they went.</summary>
    private static string TakeTheKeysOutOfTheGrid(ShownShell host, BaseSurfaceView surface, string where)
    {
        if (host.Shell.LandOnFilesTree())
        {
            host.Settle();
            if (!surface.IsKeyboardFocusWithin)
            {
                return "the Files tree";
            }
        }

        Assert.True(surface.QuickFilterForTests.Focus(), $"premise: {where}, neither the Files tree nor the base's quick filter took the keys");
        host.Settle();
        return "the quick filter";
    }

    /// <summary>CB-35b, NVDA route 7D, the red team's T1 (AGENTS' republish rule): a folder renamed
    /// from the Files tree under the keys keeps the reader's row and column through the
    /// republication. The base stays at the vault's root, over the folder's notes, and the keys
    /// stay on Projects/topic-45.md's cell in the second of three columns through the rename. The
    /// vault listener's effects follow, and the Bases refresh republishes the rows at their new
    /// paths under the keys. Then the keys, the grid's current cell and the base's selected row
    /// are on Archive/topic-45.md, in the second column. Where the keys went goes to the test
    /// output.</summary>
    [Fact]
    public void TabLanding_AFolderRenamedFromTheFilesTreeUnderTheKeysKeepsTheReadersRow() => Sta(() =>
    {
        const string before = "Projects/topic-45.md";
        const string after = "Archive/topic-45.md";
        using var host = new ShownShell(FolderRowsFixture());
        WindowActivation.Activate(host.Shell);
        using var files = new ShownShellSidebar(host);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReaderOn(host, grid, model, before);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, model, before));

        List<(string Old, string New)> pairs = RenameProjectsFromTheFilesTree(host, files, "under the keys");
        host.Settle();
        Assert.True(ReferenceEquals(surface.Model, model), "premise: the rename replaced the base's document");
        Assert.True(KeysOnRow(grid, before), $"premise: after the Files tree's rename the keys are on {Describe(Keyboard.FocusedElement)}, not still on the old row of {before}");

        ReplayTheListener(host, pairs);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: after }),
            $"premise: the base never republished its 60 rows with {after}");
        DrainTheBase(host, model);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnRow(grid, after), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        TellTheRun($"under the keys: {pairs.Count} moved pairs; after the republication Notes.base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}; the keys are on {KeysAt(grid)} ({Describe(Keyboard.FocusedElement)})");
        var findings = new Findings();
        findings.Expect(model.SelectedRow?.FilePath == after, $"after the republication Notes.base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {after}");
        findings.Expect(KeysOnRow(grid, after), $"after the republication the keys are on {KeysAt(grid)}, not on {after}'s row");
        findings.Expect(CurrentIs(grid, after), $"after the republication the grid's current row is {CurrentAt(grid)}, not {after}");
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == readersIndex,
            $"after the republication the keys are on {Describe(Keyboard.FocusedElement)}, not in the reader's column, the second");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == readersIndex,
            $"after the republication the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.AssertNone("A folder renamed from the Files tree under the keys did not keep the reader's row and column through the republication");
    });

    /// <summary>CB-35b, NVDA route 7D, the red team's F1: a folder renamed from the Files tree
    /// keeps the reader's row of a base in an inactive tab, shown again before the refresh. The
    /// base stays at the vault's root, over the folder's notes; the reader sits on
    /// Projects/topic-45.md's cell in the second of three columns, and topic-01 opens in a second
    /// tab. The rename moves the base's kept row to Archive/topic-45.md, with its move, and the
    /// vault listener's retargets follow. Ctrl+Tab shows the base again after them and before the
    /// listener's Bases refresh, so the surface binds the document's old rows: the first bind of a
    /// document since the surface's model changed. It found the kept row under its old path, took
    /// that row as the selection and ended the move, and the refresh then found no row of
    /// Projects/topic-45.md and dropped the selection. The first bind on old rows now leaves the
    /// move for the bind of the new rows. Then the base still carries the move after the switch,
    /// and after the refresh its selected row and the grid's current cell are on
    /// Archive/topic-45.md, in the second column, and keys in the grid are on that row. Where the
    /// keys went goes to the test output.</summary>
    /// <remarks>The switch comes after the listener's retargets, not between the Files tree's
    /// rename and them: a retarget after the switch would move the written-back old row again and
    /// heal the defect before the refresh. The real watcher on Windows may report the folder's
    /// rename as one folder Renamed event rather than one per file; either way its
    /// <c>RetargetPath</c> runs before the debounced refresh, so a switch inside the debounce
    /// comes in this order.</remarks>
    [Fact]
    public void TabLanding_AFolderRenamedFromTheFilesTreeKeepsTheRowOfABaseShownAgainBeforeTheRefresh() => Sta(() =>
    {
        const string before = "Projects/topic-45.md";
        const string after = "Archive/topic-45.md";
        using var host = new ShownShell(FolderRowsFixture());
        WindowActivation.Activate(host.Shell);
        using var files = new ShownShellSidebar(host);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReaderOn(host, grid, model, before);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, model, before));
        WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
        WorkspaceTabViewModel baseTab = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active on the base");
        host.Workspace.OpenPath("Projects/topic-01.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        host.Settle();
        Assert.True(group.ActiveTab is { IsBase: false } && !ReferenceEquals(group.ActiveTab, baseTab), $"premise: {group.ActiveTab?.Path ?? "no tab"} is active, not topic-01's tab");

        List<(string Old, string New)> pairs = RenameProjectsFromTheFilesTree(host, files, "a base in an inactive tab");
        host.Settle();
        Assert.True(!pairs.Any(pair => pair.Old == "Notes.base"), "premise: the Files tree moved the base");
        Assert.True(ReferenceEquals(baseTab.Base, model), "premise: the rename replaced the base's document");
        ReplayTheListenersRetargets(host, pairs);
        host.Settle();
        Assert.True(model.SelectedRow?.FilePath == after, $"premise: after the listener's retargets the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {after}");
        Assert.True(model.RowsMovedBy.Count > 0, "premise: after the listener's retargets the base's kept row carries no move");

        PressThroughTheWindow(host, Key.Tab, ModifierKeys.Control);
        host.Settle();
        host.Settle();
        Assert.True(ReferenceEquals(group.ActiveTab, baseTab), $"premise: Ctrl+Tab left {group.ActiveTab?.Path ?? "no tab"} active, not the base");
        BaseSurfaceView shown = Assert.Single(Descendants<BaseSurfaceView>(host.Shell), view => view.IsVisible && ReferenceEquals(view.Model, model));
        AccessibleDataGrid shownGrid = shown.GridForTests;
        Assert.True(
            shownGrid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: before }),
            $"premise: shown again before the refresh, the base no longer shows the old row of {before}; this fact reads the bind of the old rows");
        string atTheSwitch = $"{KeysAt(shownGrid)} ({Describe(Keyboard.FocusedElement)})";
        string keptAtTheSwitch = model.SelectedRow?.FilePath ?? "no row";
        IReadOnlyList<(string Source, string Destination)> movesAtTheSwitch = model.RowsMovedBy;
        var findings = new Findings();
        findings.Expect(movesAtTheSwitch.Count > 0, $"shown again before the refresh, the base keeps {keptAtTheSwitch} with no move: the bind of its old rows ended the move");

        ReplayTheListenersNotifies(host, pairs);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && shownGrid.Grid.Items.Count == 60
                && shownGrid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: after }),
            $"premise: the base never republished its 60 rows with {after}");
        DrainTheBase(host, model);
        _ = PumpedDispatcher.PumpUntil(() => CurrentIs(shownGrid, after), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        bool keysInTheGrid = shownGrid.Grid.IsKeyboardFocusWithin;
        TellTheRun($"a base shown again before the refresh: at the switch the keys were on {atTheSwitch} and the base kept {keptAtTheSwitch} with {(movesAtTheSwitch.Count > 0 ? $"{movesAtTheSwitch.Count} moves, the first {movesAtTheSwitch[0].Source} to {movesAtTheSwitch[0].Destination}" : "no move")}; after the refresh it keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(shownGrid)} in {shownGrid.Grid.CurrentCell.Column?.Header ?? "no column"}; the keys are on {KeysAt(shownGrid)} ({Describe(Keyboard.FocusedElement)})");
        findings.Expect(model.SelectedRow?.FilePath == after, $"after the refresh Notes.base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {after}");
        findings.Expect(CurrentIs(shownGrid, after), $"after the refresh the grid's current row is {CurrentAt(shownGrid)}, not {after}");
        findings.Expect(
            shownGrid.Grid.CurrentCell.Column is { } current && shownGrid.Grid.Columns.IndexOf(current) == readersIndex,
            $"after the refresh the grid's current column is {shownGrid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.Expect(!keysInTheGrid || KeysOnRow(shownGrid, after), $"after the refresh the keys are in the grid on {KeysAt(shownGrid)}, not on {after}'s row");
        findings.AssertNone("A folder renamed from the Files tree did not keep the reader's row of a base shown again before the refresh");
    });

    /// <summary>CB-35b, NVDA route 7D, Codex round 1 on route 7D: a row the reader moves to on
    /// the old rows, after a folder renamed from the Files tree and before the refresh, is kept
    /// through the refresh at its new path. The rename keeps only the pairs that cover the kept
    /// row; a Down or an Up on the rows the surface still shows wrote a sibling's old path, which
    /// no carried move covered, and the refresh found no row for it and sent the reader to the
    /// first row. Every pair that covers a row the document shows is now kept until the rows at
    /// the new paths arrive. The cases: the base stays and the reader goes Down to a sibling
    /// reported after the kept row's pair; the base stays and the reader goes Up to one reported
    /// before it; the base moves with the folder and the reader goes Down; and the base stays,
    /// opened fresh with the keys never in its grid, so it keeps only its first row, and the
    /// reader's row is seated on the old rows after the rename, not reached by a key. A moved
    /// base's own load may publish its rows while the choice settles; the choice is then kept at
    /// either path. Then the base's selected row, the grid's current cell and the keys are on the
    /// sibling's new path, in the reader's column. Where the keys went goes to the test
    /// output.</summary>
    [Theory]
    [InlineData("the base stays, Down to a sibling reported after")]
    [InlineData("the base stays, Up to a sibling reported before")]
    [InlineData("the base moves, Down to a sibling")]
    [InlineData("the base stays, a row seated after the rename")]
    public void TabLanding_ARowChosenOnTheOldRowsAfterAFolderRenameIsKeptThroughTheRefresh(string where) => Sta(() =>
    {
        const string before = "Projects/topic-45.md";
        bool baseMoves = where.StartsWith("the base moves", StringComparison.Ordinal);
        bool firstAfter = where.EndsWith("a row seated after the rename", StringComparison.Ordinal);
        bool up = where.Contains("Up to", StringComparison.Ordinal);
        string basePath = baseMoves ? "Projects/Notes.base" : "Notes.base";
        string renamedBasePath = baseMoves ? "Archive/Notes.base" : "Notes.base";
        using var host = new ShownShell(baseMoves ? FolderBaseFixture() : FolderRowsFixture());
        WindowActivation.Activate(host.Shell);
        using var files = new ShownShellSidebar(host);
        (BaseSurfaceView surface, BaseDocumentViewModel opened) = OpenTheBase(host, basePath: basePath);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: {where}, the view shows {grid.Grid.Columns.Count} columns, not 3");
        int readersIndex;
        if (firstAfter)
        {
            // A base opened fresh keeps its first row; the reader has chosen none.
            Assert.True(opened.SelectedRow?.FilePath == "Projects/topic-00.md", $"premise: {where}, the base opened fresh keeps {opened.SelectedRow?.FilePath ?? "no row"}, not its first row, Projects/topic-00.md");
            Assert.True(surface.QuickFilterForTests.Focus(), $"premise: {where}, the base's quick filter refused the keys");
            host.Settle();
            readersIndex = -1;
        }
        else
        {
            SeatTheReaderOn(host, grid, opened, before);
            readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, opened, before));
        }

        // In the order the app runs them: the Files tree's rename, the vault listener's retargets,
        // which run at once, then the reader's choice on the rows still shown, inside the
        // listener's debounce, then its refresh. A retarget after the choice would move the chosen
        // row itself, now the kept row, and hide the loss.
        List<(string Old, string New)> pairs = RenameProjectsFromTheFilesTree(host, files, where);
        ReplayTheListenersRetargets(host, pairs);
        Assert.True(
            baseMoves == pairs.Any(pair => pair.Old == "Projects/Notes.base"),
            $"premise: {where}, the Files tree {(baseMoves ? "did not move" : "moved")} the base");
        BaseDocumentViewModel shownNow = surface.Model ?? throw new InvalidOperationException($"premise: {where}, the surface shows no base after the rename");
        Assert.True(
            baseMoves != ReferenceEquals(shownNow, opened),
            $"premise: {where}, the rename {(baseMoves ? "kept" : "replaced")} the base's document");
        Assert.True(
            grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: before }),
            $"premise: {where}, after the rename the surface no longer shows the old row of {before}; this case reads a row chosen on the old rows");
        string keptAfterTheRetargets = firstAfter ? "Archive/topic-00.md" : "Archive/topic-45.md";
        Assert.True(
            shownNow.SelectedRow?.FilePath == keptAfterTheRetargets,
            $"premise: {where}, after the listener's retargets the base keeps {shownNow.SelectedRow?.FilePath ?? "no row"}, not {keptAfterTheRetargets}");

        // The reader chooses a row on the rows still shown, at their old paths, before the
        // listener's refresh: nothing is pumped between the rename and the choice, so a moved
        // base's own load cannot publish its new rows first.
        string chosen;
        if (firstAfter)
        {
            chosen = "Projects/topic-46.md";
            SeatTheReaderOn(host, grid, shownNow, chosen);
            readersIndex = grid.Grid.CurrentCell.Column is { } seated ? grid.Grid.Columns.IndexOf(seated) : -1;
            Assert.True(readersIndex >= 0, $"premise: {where}, the reader's first row was chosen with the grid's current cell in no column");
        }
        else
        {
            if (!KeysOnRow(grid, before))
            {
                Assert.True(surface.LandInSurface(), $"premise: {where}, the landing after the rename found nothing to land on");
            }

            Assert.True(KeysOnRow(grid, before), $"premise: {where}, after the rename the keys are on {KeysAt(grid)}, not on the old row of {before}");
            PressThroughTheWindow(host, up ? Key.Up : Key.Down, ModifierKeys.None);
            chosen = (Keyboard.FocusedElement as DataGridCell)?.DataContext is BaseGridRowViewModel { Row.FilePath: var file } ? file : "no row";
            host.Settle();
            host.Settle();
        }

        Assert.True(
            chosen.StartsWith("Projects/", StringComparison.Ordinal) && chosen != before,
            $"premise: {where}, the reader's choice landed on {chosen}, not on a sibling's old row");
        string expected = "Archive/" + chosen["Projects/".Length..];
        // A moved base's own load may publish its new rows while the choice settles, and then it
        // keeps the chosen row at its new path already; any other row is the loss itself.
        var findings = new Findings();
        string keptAfterTheChoice = shownNow.SelectedRow?.FilePath ?? "no row";
        if (baseMoves)
        {
            findings.Expect(
                keptAfterTheChoice == chosen || keptAfterTheChoice == expected,
                $"{where}: after the choice the base keeps {keptAfterTheChoice}, not the chosen row at {chosen} or {expected}");
        }
        else
        {
            Assert.True(keptAfterTheChoice == chosen, $"premise: {where}, the base keeps {keptAfterTheChoice} after the choice, not the old path {chosen}");
        }

        int chosenPair = pairs.IndexOf((chosen, expected));
        int keptPair = pairs.IndexOf((before, "Archive/topic-45.md"));
        Assert.True(chosenPair >= 0, $"premise: {where}, the Files tree reported no pair for {chosen}");
        Assert.True(
            firstAfter || (up ? chosenPair < keptPair : chosenPair > keptPair),
            $"premise: {where}, {chosen}'s pair is number {chosenPair}, the kept row's {keptPair}: not reported {(up ? "before" : "after")} it");

        ReplayTheListenersNotifies(host, pairs);
        host.Settle();
        SettleUntil(
            host,
            () => surface.Model is { State: BaseLoadState.Ready } shown
                && shown.Path == renamedBasePath
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: var file } && file == expected),
            $"premise: {where}, the base never showed its 60 rows with {expected} at {renamedBasePath}");
        BaseDocumentViewModel model = surface.Model!;
        DrainTheBase(host, model);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnRow(grid, expected), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        TellTheRun($"{where}: {pairs.Count} moved pairs, the choice {chosen} (pair {chosenPair}, the kept row's {keptPair}); after the choice the base kept {keptAfterTheChoice}; after the refresh {renamedBasePath} keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}; the keys are on {KeysAt(grid)} ({Describe(Keyboard.FocusedElement)})");
        findings.Expect(model.SelectedRow?.FilePath == expected, $"{where}: after the refresh {renamedBasePath} keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {expected}");
        findings.Expect(CurrentIs(grid, expected), $"{where}: after the refresh the grid's current row is {CurrentAt(grid)}, not {expected}");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == readersIndex,
            $"{where}: after the refresh the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, number {readersIndex + 1}");
        findings.Expect(KeysOnRow(grid, expected), $"{where}: after the refresh the keys are on {KeysAt(grid)}, not on {expected}'s row");
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == readersIndex,
            $"{where}: after the refresh the keys are on {Describe(Keyboard.FocusedElement)}, not in the reader's column, number {readersIndex + 1}");
        findings.AssertNone("A row chosen on the old rows after a folder renamed from the Files tree was not kept through the refresh");
    });

    /// <summary>CB-35b, NVDA route 7D, Codex round 2 on route 7D: a folder renamed from the Files
    /// tree over a base that shows its notes keeps its moves without work that grows as the cube
    /// of the folder's size. The Files tree hands the rename over one pair per file, and the vault
    /// listener retargets each pair again (VaultLifecycleViewModel.FileChanges.cs), both on the
    /// window's thread; the workspace runs <c>WorkspaceViewModel.MovedReaderRow</c> for each pair
    /// and each live base. It rebuilt the whole list of moves on every call and checked each move
    /// against the list it was building, one by one: about N³/6 comparisons over a report of N
    /// pairs, and N³/2 more over the listener's second pass, so a large folder's rename froze the
    /// window. A pair that changes no move now returns the list as it is, and a rebuild checks
    /// each move once, through a hash set.</summary>
    /// <remarks>The lead's ruling on the wall-clock census: the fact counts path comparisons
    /// (<c>WorkspaceViewModel.PathComparisonsForTests</c>, the calls of <c>TryRetargetPath</c> on
    /// this thread), not time. N is 3,000 pairs over the 3,000 row paths the base shows, then the
    /// second pass; P is the moves held when a call starts, at most N. With no kept row, one call
    /// compares each shown path with the pair until the first it covers that no move carries (at
    /// most N), the covered path with each held move (at most P), each held move's destination
    /// with the pair for a join (P), and, when it rebuilds, each held move again (P): at most
    /// N + 3P, so at most 4N, and 2N calls make at most 8N², 7.2e7. That per-call bound holds for
    /// per-file pairs, each covering one shown path, as here; a folder's own pair covers many and
    /// tests each against the held moves. The code as it is makes about 4.5N², near 4e7. The bound
    /// is checked after every call, so work that grows as the cube fails within a few calls of
    /// passing it instead of running for minutes. To see it fail, V's mutant: drop the early
    /// return (rebuild on every pair) and keep each rebuilt move only if no move already in the
    /// list has the same source and destination, checked through <c>TryRetargetPath</c>, one by
    /// one; the dedup then costs about P²/2 comparisons a call, about N³/6 over the first pass and
    /// N³/2 over the second, 2N³/3 in all, and the fact fails at the bound in the first pass.
    /// The count sees path comparisons only: the same mutant with the dedup written in plain
    /// tuple equality, as the code before Codex's round 2 fix had it (M10J's shape), makes about
    /// 5.5N² counted comparisons, under the bound. The merge judge's review of 84a9d7f4: so the
    /// second pass also checks that each call hands back the very list it was given, which only
    /// the early return does, since a pair whose row a move already carries changes nothing; a
    /// rebuild on every pair, whatever its dedup, fails there at the first pair of pass 2. The
    /// moves are checked too: one per file, each from its old path to its new one, in the
    /// report's order, and the second pass changes none. The elapsed time goes to the test output
    /// as information, not as a check.</remarks>
    [Fact]
    public void AFolderRenamedOverThousandsOfShownRowsKeepsItsMovesWithoutCubicWork()
    {
        const int count = 3000;
        const long bound = 8L * count * count;
        string[] shown = [.. Enumerable.Range(0, count).Select(index => $"Projects/topic-{index:D4}.md")];
        (string Old, string New)[] pairs = [.. shown.Select(path => (path, "Archive/" + path["Projects/".Length..]))];
        IReadOnlyList<BaseDocumentViewModel.RowMove> moves = [];
        long lastSeq = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long before = WorkspaceViewModel.PathComparisonsForTests;
        for (int pass = 1; pass <= 2; pass++)
        {
            foreach ((string oldPath, string newPath) in pairs)
            {
                WorkspaceViewModel.MovedRow moved = WorkspaceViewModel.MovedReaderRow(null, 0, moves, lastSeq, 1, shown, oldPath, newPath);
                Assert.True(
                    pass == 1 || ReferenceEquals(moved.Moves, moves),
                    $"pass 2, the pair for {oldPath}: the call rebuilt the moves, though a move already carries the row, instead of handing back the list it was given; a rebuild on every pair is the cubic work's shape");
                (moves, lastSeq) = (moved.Moves, moved.LastSeq);
                long spent = WorkspaceViewModel.PathComparisonsForTests - before;
                Assert.True(
                    spent <= bound,
                    $"pass {pass}, the pair for {oldPath}: {spent:N0} path comparisons spent keeping the moves of {count} pairs over {count} shown rows, past the bound of 8N², {bound:N0}; the work grows faster than pairs times rows");
            }

            Assert.True(moves.Count == count, $"after pass {pass} the base keeps {moves.Count} moves, not one per file, {count}");
            Assert.True(
                moves.Select((move, index) => (move.Source, move.Destination) == (pairs[index].Old, pairs[index].New)).All(same => same),
                $"after pass {pass} the moves are not each file's own, from its old path to its new one, in the report's order");
        }

        TellTheRun($"{count} pairs over {count} shown rows, twice: {WorkspaceViewModel.PathComparisonsForTests - before:N0} path comparisons (bound {bound:N0}), {clock.Elapsed.TotalMilliseconds:F0} ms");
    }

    /// <summary>CB-35b, the merge judge's review of #2174, minor 4: the surface's match for the
    /// kept row (<c>KeptGridRow</c>, through <c>BaseSurfaceView.MatchOf</c>) brings each row it
    /// shows through the held moves, so it costs rows times moves. Here the worst case a folder
    /// rename leaves: 3,000 rows still shown at their old paths, Projects/topic-NNNN.md, 3,000
    /// per-file moves held, Projects to Archive, one per row in the rows' order, and a kept row
    /// already at the last row's new path, current through every move. Ahead of them the base
    /// shows 3,000 rows no move covers, Other/note-NNNN.md, each brought through the whole list
    /// of moves (the judge's second review). Each moved row is brought through the moves up to
    /// its own, and only the last row matches. The match is checked.</summary>
    /// <remarks>The lead's ruling on the wall-clock census: the fact counts path comparisons
    /// (<c>WorkspaceViewModel.PathComparisonsForTests</c>), not time. With R rows and M moves the
    /// kept row is brought through the moves after its sequence, M at most (here none, since it
    /// is current through all of them), and each row through the moves until the first that
    /// covers it, M at most: at most R × M + M, the class's ceiling. The merge judge's review of
    /// 84a9d7f4: that ceiling lets a walk of every move pass, so the fact asserts the exact count
    /// derived for this fixture, with a 5% margin. Here R is 6,000 and M 3,000. The kept row is
    /// current through every move (its sequence is M), so <c>TryMovePath</c> compares it with
    /// none: 0. The 3,000 rows no move covers each walk the whole list: 3,000 × 3,000, 9,000,000.
    /// Moved row i, counted from 0, is covered by move i, the (i + 1)th: i + 1 each, 3,000 ×
    /// 3,001 / 2, 4,501,500. Every row is brought through, since only the last matches: in all
    /// 13,501,500, and the bound is 14,176,575. To see it fail, V's mutants: a <c>TryMovePath</c>
    /// that walks every move instead of stopping at the first that covers (R × M, 18,000,000),
    /// or the kept row brought through every move for each candidate (<c>TryMovePath</c> with
    /// <c>long.MinValue</c> inside the loop), R × M more, 31,501,500. The elapsed time goes to
    /// the test output as information, not as a check.</remarks>
    [Fact]
    public void TheKeptRowsMatchOverThousandsOfShownRowsAndHeldMovesStaysCheap()
    {
        const int count = 3000;
        // The exact count derived in the remarks, 13,501,500, with a 5% margin.
        const long exact = (long)count * count + (long)count * (count + 1) / 2;
        const long bound = exact + exact / 20;
        BasesRow[] moving = [.. Enumerable.Range(0, count).Select(index => new BasesRow($"Projects/topic-{index:D4}.md", null, [], string.Empty))];
        BasesRow[] staying = [.. Enumerable.Range(0, count).Select(index => new BasesRow($"Other/note-{index:D4}.md", null, [], string.Empty))];
        BasesRow[] shown = [.. staying, .. moving];
        BaseDocumentViewModel.RowMove[] moves = [.. moving.Select((row, index) => new BaseDocumentViewModel.RowMove(
            row.FilePath, "Archive/" + row.FilePath["Projects/".Length..], index + 1, 1))];
        var kept = new BasesRow(moves[^1].Destination, null, [], string.Empty);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        long before = WorkspaceViewModel.PathComparisonsForTests;
        BasesRow? match = BaseSurfaceView.MatchOf(shown, row => row, kept, count, moves);
        long spent = WorkspaceViewModel.PathComparisonsForTests - before;
        clock.Stop();

        TellTheRun($"the kept row's match over {shown.Length} shown rows ({count} under a move) with {count} held per-file moves: {spent:N0} path comparisons (bound {bound:N0}), {clock.Elapsed.TotalMilliseconds:F0} ms");
        Assert.True(ReferenceEquals(match, shown[^1]), $"the match took {match?.FilePath ?? "no row"}, not {shown[^1].FilePath}, the row the kept one was before its move");
        Assert.True(
            spent <= bound,
            $"{spent:N0} path comparisons spent matching the kept row over {shown.Length} shown rows with {count} held moves, past the bound of the exact count, {exact:N0}, plus 5%, {bound:N0}");
    }

    /// <summary>Plan 47 CB-46 (#1955), the lead's ruling 5: the kept row's match brings each
    /// shown row through an index of the held moves built once per match, not through the whole
    /// list of moves row by row. <see cref="TheKeptRowsMatchOverThousandsOfShownRowsAndHeldMovesStaysCheap"/>'s
    /// fixture: 6,000 rows, 3,000 of them under per-file moves, 3,000 held moves, and a kept row
    /// current through every move. The match still takes the last row, and the walk of the held
    /// moves through <c>WorkspaceViewModel.TryMovePath</c> is the kept row's alone: at most M
    /// path comparisons (here none, since no move comes after its sequence), where the row by
    /// row walk made 13,501,500. The index's own walks (<c>BaseSurfaceView.MatchPathWalksForTests</c>)
    /// are one per held move indexed and one per row looked up: N + M, 9,000, exactly.</summary>
    [Fact]
    public void TheKeptRowsMatchWalksTheHeldMovesOnceNotOncePerRow()
    {
        const int count = 3000;
        BasesRow[] moving = [.. Enumerable.Range(0, count).Select(index => new BasesRow($"Projects/topic-{index:D4}.md", null, [], string.Empty))];
        BasesRow[] staying = [.. Enumerable.Range(0, count).Select(index => new BasesRow($"Other/note-{index:D4}.md", null, [], string.Empty))];
        BasesRow[] shown = [.. staying, .. moving];
        BaseDocumentViewModel.RowMove[] moves = [.. moving.Select((row, index) => new BaseDocumentViewModel.RowMove(
            row.FilePath, "Archive/" + row.FilePath["Projects/".Length..], index + 1, 1))];
        var kept = new BasesRow(moves[^1].Destination, null, [], string.Empty);

        long before = WorkspaceViewModel.PathComparisonsForTests;
        long walksBefore = BaseSurfaceView.MatchPathWalksForTests;
        BasesRow? match = BaseSurfaceView.MatchOf(shown, row => row, kept, count, moves);
        long spent = WorkspaceViewModel.PathComparisonsForTests - before;
        long walks = BaseSurfaceView.MatchPathWalksForTests - walksBefore;

        Assert.True(ReferenceEquals(match, shown[^1]), $"the match took {match?.FilePath ?? "no row"}, not {shown[^1].FilePath}");
        Assert.True(
            walks == shown.Length + moves.Length,
            $"the match made {walks:N0} path walks through its index of held moves over {shown.Length} shown rows and {moves.Length} held moves, not one per row and one per move, {shown.Length + moves.Length:N0}");
        Assert.True(
            spent <= count,
            $"{spent:N0} path comparisons through the held moves' walk to match the kept row over {shown.Length} shown rows with {count} held moves; the kept row's own walk is at most {count}, and the rows go through the index");
    }

    /// <summary>Plan 47 CB-46 (#1955), the lead's ruling 5: the kept row's match through the
    /// index of held moves gives the answer the row by row walk gave, pinned against a copy of
    /// that walk (<see cref="MatchOfAsItWalked"/>) and against today's answers: chains (a to b,
    /// then b to c), a swap, a folder move over a file, a file move listed before or after the
    /// folder move that covers it (the first in the list wins), case-only moves of a file and a
    /// folder, the kept row brought only through the moves after its sequence, a row no move
    /// covers taken before one a move covers, task rows told apart by their ordinal, and no
    /// match. The red team's nit: a row path with a trailing slash or a backslash, which the
    /// walk compares as it is when no move covers it and normalized when one does.</summary>
    [Fact]
    public void TheKeptRowsMatchThroughTheIndexGivesTheWalksAnswer()
    {
        (string, string)[] chain = [("a.md", "b.md"), ("b.md", "c.md")];
        (string, string)[] swap = [("x.md", "y.md"), ("y.md", "x.md")];
        (string, string)[] folder = [("Projects", "Archive")];
        (string, string)[] fileFirst = [("Projects/a.md", "Elsewhere/a.md"), ("Projects", "Archive")];
        (string, string)[] folderFirst = [("Projects", "Archive"), ("Projects/a.md", "Elsewhere/a.md")];
        (string Name, string[] Rows, (string Source, string Destination)[] Moves, string Kept, long KeptSeq, string? Expected)[] cases =
        [
            ("no moves", ["a.md", "b.md"], [], "b.md", 0, "b.md"),
            ("no moves and no match", ["a.md", "b.md"], [], "c.md", 0, null),
            ("a chain, the kept row through both", ["a.md", "b.md", "c.md"], chain, "c.md", 2, "c.md"),
            ("a chain, only the moved rows shown", ["a.md", "b.md"], chain, "c.md", 2, "b.md"),
            ("a chain, the kept row through neither", ["a.md", "b.md", "c.md"], chain, "a.md", 0, "a.md"),
            ("a chain, the kept row through the first only", ["c.md", "a.md"], chain, "b.md", 1, "c.md"),
            ("a chain, the kept row through both at the middle path", ["a.md", "b.md"], chain, "b.md", 2, "a.md"),
            ("the kept row through the moves after its sequence", ["b.md", "c.md"], chain, "b.md", 1, "c.md"),
            ("the kept row through no move after its sequence", ["b.md", "c.md"], chain, "b.md", 2, null),
            ("a swap, the kept row current", ["x.md", "y.md"], swap, "y.md", 2, "x.md"),
            ("a swap, the kept row through neither", ["y.md", "x.md"], swap, "x.md", 0, "x.md"),
            ("a folder move, the new row listed after the old", ["Projects/a.md", "Archive/a.md", "Other/a.md"], folder, "Archive/a.md", 1, "Archive/a.md"),
            ("a folder move, only the old rows shown", ["Projects/b.md", "Projects/a.md"], folder, "Archive/a.md", 1, "Projects/a.md"),
            ("a note made again at the old path", ["Projects/a.md", "Archive/a.md"], folder, "Projects/a.md", 1, null),
            ("a file move listed before the folder move", ["Projects/a.md", "Archive/a.md"], fileFirst, "Elsewhere/a.md", 2, "Projects/a.md"),
            ("a file move listed before the folder move, kept at the folder's path", ["Projects/a.md"], fileFirst, "Archive/a.md", 2, null),
            ("a folder move listed before the file move", ["Projects/a.md"], folderFirst, "Archive/a.md", 2, "Projects/a.md"),
            ("a folder move listed before the file move, kept at the file's path", ["Projects/a.md"], folderFirst, "Elsewhere/a.md", 2, null),
            ("a case-only file move", ["Notes/a.md"], [("Notes/a.md", "Notes/A.md")], "Notes/A.md", 1, "Notes/a.md"),
            ("a case-only file move, both spellings shown", ["Notes/a.md", "Notes/A.md"], [("Notes/a.md", "Notes/A.md")], "Notes/A.md", 1, "Notes/A.md"),
            ("a case-only folder move", ["notes/a.md", "Notes/a.md"], [("notes", "Notes")], "Notes/a.md", 1, "Notes/a.md"),
            ("a case-only folder move, the kept row through it", ["notes/a.md"], [("notes", "Notes")], "notes/a.md", 0, "notes/a.md"),
            ("task rows told apart by ordinal", ["a.md#0", "a.md#1"], [], "a.md#1", 0, "a.md#1"),
            ("task rows under a folder move", ["Projects/a.md#0", "Projects/a.md#1"], folder, "Archive/a.md#1", 1, "Projects/a.md#1"),
            ("a trailing slash on a row, with no moves", ["a.md/"], [], "a.md", 0, null),
            ("a backslash on a row no move covers", ["Notes\\a.md"], [("Other", "Moved")], "Notes/a.md", 1, null),
            ("a backslash on a row a folder move covers", ["Projects\\a.md"], folder, "Archive/a.md", 1, "Projects\\a.md"),
            ("a trailing slash on the kept row", ["a.md"], [], "a.md/", 0, null),
        ];
        var findings = new Findings();
        foreach ((string name, string[] rows, (string Source, string Destination)[] pairs, string keptAt, long keptSeq, string? expected) in cases)
        {
            BasesRow[] shown = [.. rows.Select(TaskRow)];
            BaseDocumentViewModel.RowMove[] moves = [.. pairs.Select((pair, index) => new BaseDocumentViewModel.RowMove(pair.Source, pair.Destination, index + 1, 1))];
            BasesRow kept = TaskRow(keptAt);
            BasesRow? walked = MatchOfAsItWalked(shown, kept, keptSeq, moves);
            BasesRow? indexed = BaseSurfaceView.MatchOf(shown, row => row, kept, keptSeq, moves);
            findings.Expect(ReferenceEquals(indexed, walked), $"{name}: the index took {RowName(indexed)}, the walk {RowName(walked)}");
            findings.Expect(RowName(walked) == (expected ?? "no row"), $"{name}: the walk took {RowName(walked)}, not {expected ?? "no row"}");
        }

        findings.AssertNone("The kept row's match through the index of held moves did not give the walk's answer");
    }

    /// <summary>Plan 47 CB-46 (#1955), the lead's ruling 5: the same pin over 2,000 cases drawn
    /// from a fixed seed, over two folders and their case-only twins, nested once, three file
    /// names with a case-only pair, task ordinals, up to six moves of a file or a folder (a
    /// source may repeat, and a path may move onto another's), up to eight rows, and a kept row
    /// at any sequence. Each case's answer through the index is the very row the walk took. A
    /// guard: it holds before the index too.</summary>
    [Fact]
    public void TheKeptRowsMatchThroughTheIndexGivesTheWalksAnswerOverDrawnCases()
    {
        var random = new Random(4613);
        string[] folders = ["P", "p", "Q", "P/R", "p/R", "Q/R"];
        string[] files = ["a.md", "A.md", "b.md"];
        string AnyFile() => (random.Next(3) == 0 ? string.Empty : folders[random.Next(folders.Length)] + "/") + files[random.Next(files.Length)];
        string AnySource() => random.Next(2) == 0 ? folders[random.Next(folders.Length)] : AnyFile();
        ulong? AnyOrdinal() => random.Next(3) switch { 0 => null, 1 => 0UL, _ => 1UL };
        var findings = new Findings();
        for (int draw = 0; draw < 2000; draw++)
        {
            var moves = new List<BaseDocumentViewModel.RowMove>();
            for (int index = random.Next(7); index > 0; index--)
            {
                string source = AnySource();
                string destination = folders.Contains(source) ? folders[random.Next(folders.Length)] : AnyFile();
                moves.Add(new BaseDocumentViewModel.RowMove(source, destination, moves.Count + 1, 1));
            }

            BasesRow[] shown = [.. Enumerable.Range(0, random.Next(9)).Select(_ => new BasesRow(AnyFile(), AnyOrdinal(), [], string.Empty))];
            var kept = new BasesRow(AnyFile(), AnyOrdinal(), [], string.Empty);
            long keptSeq = random.Next(moves.Count + 1);
            BasesRow? walked = MatchOfAsItWalked(shown, kept, keptSeq, moves);
            BasesRow? indexed = BaseSurfaceView.MatchOf(shown, row => row, kept, keptSeq, moves);
            findings.Expect(
                ReferenceEquals(indexed, walked),
                $"draw {draw}: rows [{string.Join(", ", shown.Select(RowName))}], moves [{string.Join(", ", moves.Select(move => $"{move.Source}->{move.Destination}"))}], kept {RowName(kept)} at {keptSeq}: the index took {RowName(indexed)}, the walk {RowName(walked)}");
        }

        findings.AssertNone("Over drawn cases the kept row's match through the index of held moves did not give the walk's answer");
    }

    /// <summary>The kept row's match as <c>BaseSurfaceView.MatchOf</c> made it before plan 47
    /// CB-46: the kept row brought through the moves after its sequence, then each candidate
    /// row through every held move with <c>WorkspaceViewModel.TryMovePath</c>, row by row.</summary>
    private static BasesRow? MatchOfAsItWalked(
        IEnumerable<BasesRow> candidates, BasesRow selected, long selectedSeq, IReadOnlyList<BaseDocumentViewModel.RowMove> moved)
    {
        _ = WorkspaceViewModel.TryMovePath(selected.FilePath, moved, selectedSeq, out string keptNow);
        BasesRow? underAMove = null;
        foreach (BasesRow row in candidates)
        {
            if (row.TaskOrdinal != selected.TaskOrdinal)
            {
                continue;
            }

            bool movesTheRow = WorkspaceViewModel.TryMovePath(row.FilePath, moved, long.MinValue, out string rowNow);
            if (!string.Equals(rowNow, keptNow, StringComparison.Ordinal))
            {
                continue;
            }

            if (!movesTheRow)
            {
                return row;
            }

            underAMove ??= row;
        }

        return underAMove;
    }

    /// <summary>A row at <paramref name="spec"/>'s path, with the task ordinal after its '#'
    /// when it has one.</summary>
    private static BasesRow TaskRow(string spec) =>
        spec.Split('#') is [string path, string ordinal]
            ? new BasesRow(path, ulong.Parse(ordinal, System.Globalization.CultureInfo.InvariantCulture), [], string.Empty)
            : new BasesRow(spec, null, [], string.Empty);

    private static string RowName(BasesRow? row) =>
        row is null ? "no row" : row.TaskOrdinal is { } ordinal ? $"{row.FilePath}#{ordinal}" : row.FilePath;

    /// <summary>CB-35b, the merge judge's review of #2174, its blocker: another Slate session's
    /// rename, heard through the change feed (<c>WorkspaceViewModel.RetargetPathsForFeedRenames</c>),
    /// records no move and leaves the kept row of a base that stays where it is, as on
    /// <c>main</c>. A publication read from the shared index after the other session's commit and
    /// before the feed's retarget would otherwise have the rename replayed onto it twice; core's
    /// index revision (#2175) is the remedy that makes such a move safe. Notes.base, at the
    /// vault's root, shows the 60 notes in Projects, and the reader sits on
    /// Projects/topic-45.md, in a tab or docked. Another session renames it to
    /// Projects/topic-98.md, and the feed retargets the workspace. Then the base holds no move,
    /// keeps Projects/topic-45.md, and its row's sequence is as it was.</summary>
    [Theory]
    [InlineData("open in a tab")]
    [InlineData("docked")]
    public void AnotherSessionsRenameOfAKeptRowRecordsNoMoveForABaseThatStays(string where) => Sta(() =>
    {
        const string chosen = "Projects/topic-45.md";
        const string renamed = "Projects/topic-98.md";
        using var host = new ShownShell(FolderRowsFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = where == "docked" ? OpenTheDockedBase(host) : OpenTheBase(host);
        SeatTheReaderOn(host, surface.GridForTests, model, chosen);
        long seqBefore = model.SelectedRowSeq;
        Assert.True(model.Moves.Count == 0, $"premise: {where}, before the rename the base holds {DescribeTheMoves(model)}");

        _ = host.Session.RenameFile(chosen, "topic-98.md");
        _ = host.Workspace.RetargetPathsForFeedRenames([new WorkspaceViewModel.FeedRename(chosen, renamed, null, OldIsGone: true)]);

        Assert.True(ReferenceEquals(where == "docked" ? host.Workspace.BasesDockDocument : surface.Model, model), $"premise: {where}, the feed's rename of a row replaced the base's document");
        TellTheRun($"{where}: after another session's rename the base keeps {DescribeTheMoves(model)}, its row's sequence {model.SelectedRowSeq} (before, {seqBefore})");
        var findings = new Findings();
        findings.Expect(model.Moves.Count == 0, $"{where}: after another session's rename the base holds {DescribeTheMoves(model)}, not no move");
        findings.Expect(model.SelectedRow?.FilePath == chosen, $"{where}: after another session's rename the base keeps {model.SelectedRow?.FilePath ?? "no row"}, not {chosen}, as on main");
        findings.Expect(model.SelectedRowSeq == seqBefore, $"{where}: after another session's rename the kept row's sequence is {model.SelectedRowSeq}, not {seqBefore}");
        findings.AssertNone($"Another session's rename moved the kept row of a base that stays ({where})");
    });

    /// <summary>CB-35b, the merge judge's reviews of #2174: a base moved by another Slate
    /// session's rename, heard through the change feed, starts its document at the new path from
    /// the retired one's kept row and the reader's column only: the kept row's path as it was,
    /// once, with no move held and the row's sequence 0. The seed a rename of this session's own
    /// gives carries the retired document's moves and catches the row up through them, which the
    /// feed's path cannot do safely without core's index revision (#2175); a fresh document with
    /// no row (c62ffa50) dropped the reader to the first row (the judge's second blocker). A row
    /// the rename covered stays at its old path and matches nothing, as on <c>main</c>.
    /// Notes.base and its 60 notes are in Projects; the reader sits on Projects/topic-45.md in the
    /// second of three columns, in a tab or docked. Another session renames Projects to Archive,
    /// and the feed retargets the base's file and the kept row's note, in path order. Then the
    /// document at Archive/Notes.base keeps Projects/topic-45.md, through no move, holds no move,
    /// and records the reader's column.</summary>
    [Theory]
    [InlineData("open in a tab")]
    [InlineData("docked")]
    public void AnotherSessionsRenameOfABasesFolderSeedsItsDocumentWithTheKeptPathOnce(string where) => Sta(() =>
    {
        const string chosen = "Projects/topic-45.md";
        using var host = new ShownShell(FolderBaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel retired) = where == "docked"
            ? OpenTheDockedBase(host, "Projects/Notes.base")
            : OpenTheBase(host, basePath: "Projects/Notes.base");
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, retired, chosen);
        _ = MoveTheReaderRight(host, grid, retired, chosen);
        (string Header, int Index)? readersColumn = retired.ReadersColumn;
        Assert.True(readersColumn is not null, $"premise: {where}, the base records no column for the reader");

        _ = host.Session.RenameFolder("Projects", "Archive");
        _ = host.Workspace.RetargetPathsForFeedRenames(
        [
            new WorkspaceViewModel.FeedRename("Projects/Notes.base", "Archive/Notes.base", null, OldIsGone: true),
            new WorkspaceViewModel.FeedRename(chosen, "Archive/topic-45.md", null, OldIsGone: true),
        ]);

        BaseDocumentViewModel? moved = where == "docked"
            ? host.Workspace.BasesDockDocument
            : host.Workspace.Groups.SelectMany(group => group.Tabs).Single(tab => tab.IsBase).Base;
        Assert.True(moved is { Path: "Archive/Notes.base" } && !ReferenceEquals(moved, retired), $"premise: {where}, the feed's rename left the base at {moved?.Path ?? "no document"}");
        TellTheRun($"{where}: after another session's rename the document at Archive/Notes.base keeps {DescribeTheMoves(moved!)}, through seq {moved!.SelectedRowSeq}, column {moved.ReadersColumn?.Header ?? "none"}");
        var findings = new Findings();
        findings.Expect(moved.SelectedRow?.FilePath == chosen, $"{where}: the document at Archive/Notes.base starts from {moved.SelectedRow?.FilePath ?? "no row"}, not from {chosen}, the kept row's path as it was");
        findings.Expect(moved.Moves.Count == 0, $"{where}: the document at Archive/Notes.base holds {DescribeTheMoves(moved)}, not no move");
        findings.Expect(moved.SelectedRowSeq == 0, $"{where}: the document at Archive/Notes.base keeps its row through seq {moved.SelectedRowSeq}, not 0");
        findings.Expect(moved.ReadersColumn == readersColumn, $"{where}: the document at Archive/Notes.base records {moved.ReadersColumn?.Header ?? "no column"} as the reader's column, not {readersColumn?.Header}");
        findings.AssertNone($"A base moved by another session's rename did not start from the kept path once ({where})");
    });

    /// <summary>CB-35b, the merge judge's second review of #2174, its blocker: another Slate
    /// session renames only the base's file while the keys are in its grid, and the reader keeps
    /// their row and column, as on <c>main</c>, where the grid's bind restored its current row by
    /// the row's key. The reader sits on topic-45's cell in the second of three columns, in a tab
    /// or docked; another session renames Notes.base to Renamed.base, and the feed retargets the
    /// workspace. A fresh document with no kept row (c62ffa50) gave the new document's first bind
    /// nothing to match, so the keeper seated the first row. Then, once the new document has
    /// published, the keys, the grid's current cell and the new document's selected row are on
    /// topic-45, in the second column. Where the keys went goes to the test output.</summary>
    [Theory]
    [InlineData("open in a tab")]
    [InlineData("docked")]
    public void AnotherSessionsRenameOfTheBaseAloneKeepsTheReadersRowAndColumn(string where) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture(threeColumns: true));
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel retired) = where == "docked" ? OpenTheDockedBase(host) : OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: {where}, the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReader(host, grid, retired);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, retired, KeptNote));
        using var landing = new KeptRowLanding(host, surface, retired);

        _ = host.Session.RenameFile("Notes.base", "Renamed.base");
        _ = host.Workspace.RetargetPathsForFeedRenames([new WorkspaceViewModel.FeedRename("Notes.base", "Renamed.base", null, OldIsGone: true)]);
        host.Settle();
        SettleUntil(
            host,
            () => surface.Model is { Path: "Renamed.base", State: BaseLoadState.Ready }
                && grid.Grid.Items.Count == 60
                && surface.IsLoaded
                && surface.IsVisible,
            $"premise: {where}, the renamed base never showed its 60 rows in the same surface, loaded and shown");
        BaseDocumentViewModel renamed = surface.Model!;
        Assert.False(ReferenceEquals(renamed, retired), $"premise: {where}, the feed's rename kept the retired document");
        DrainTheBase(host, renamed);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnKeptRow(grid), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        TellTheRun($"{where}: after another session's rename Renamed.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, its current row is {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}; the keys are on {KeysAt(grid)}; {landing.Line()}");
        var findings = new Findings();
        findings.Expect(KeysOnKeptRow(grid), $"{where}: after the feed's rename the keys are on {KeysAt(grid)}, not on {KeptNote}'s row");
        findings.Expect(CurrentIsKeptRow(grid), $"{where}: after the feed's rename the grid's current row is {CurrentAt(grid)}, not {KeptNote}");
        findings.Expect(renamed.SelectedRow?.FilePath == KeptNote, $"{where}: after the feed's rename Renamed.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == readersIndex,
            $"{where}: after the feed's rename the keys are on {Describe(Keyboard.FocusedElement)}, not in the reader's column, the second");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == readersIndex,
            $"{where}: after the feed's rename the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.AssertNone($"Another session's rename of the base alone ({where}) did not keep the reader's row and column");
    });

    /// <summary>CB-35b, the merge judge's review of 84a9d7f4 (mutant M15B), fixed on the lead's
    /// ruling: another Slate session renames a base's own file while this session's folder rename
    /// still waits for its refresh, after the reader chose a row on the old rows. Notes.base, at
    /// the vault's root, shows the 60 notes in Projects, in a tab or docked, with the reader on
    /// Projects/topic-45.md in the second of three columns. (1) This session renames Projects to
    /// Archive from the Files tree, and the vault listener's retargets run: the base stays and
    /// holds a move per file. (2) Before the listener's refresh, the reader goes Down on the old
    /// rows to Projects/topic-46.md, a choice current through no held move. (3) Still before it,
    /// the change feed brings another session's rename of Notes.base to Renamed.base. The new
    /// document was seeded with the chosen row at its old path and no move (84a9d7f4), so when
    /// its rows arrived at Archive nothing matched and the keeper seated the first row. A landing
    /// before they arrived found the chosen row there directly, at its old path; only without the
    /// choice, the kept row already at its new path and no move carried, did that landing miss. It now
    /// starts from the retired document's own moves, which are this session's renames, with the
    /// kept row caught up through them; the feed's own pair is never a move. Then, once
    /// Renamed.base has published, the keys, the grid's current cell and the selected row are on
    /// Archive/topic-46.md, in the second column. When the surface still shows the old rows after
    /// the feed's rename, a landing there finds the chosen note, at its old path or, when the
    /// landing's own settle lets the new rows publish first, at its new one; a synchronous load may
    /// publish the new rows before any landing. The test output says which ran and where it landed.</summary>
    [Theory]
    [InlineData("open in a tab")]
    [InlineData("docked")]
    public void AnotherSessionsRenameOfTheBaseKeepsARowChosenOnTheOldRowsAfterThisSessionsFolderRename(string where) => Sta(() =>
    {
        const string before = "Projects/topic-45.md";
        const string chosen = "Projects/topic-46.md";
        const string expected = "Archive/topic-46.md";
        using var host = new ShownShell(FolderRowsFixture());
        WindowActivation.Activate(host.Shell);
        using var files = new ShownShellSidebar(host);
        (BaseSurfaceView surface, BaseDocumentViewModel opened) = where == "docked" ? OpenTheDockedBase(host) : OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: {where}, the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReaderOn(host, grid, opened, before);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, opened, before));

        // (1) This session's folder rename, and the listener's retargets, which run at once.
        List<(string Old, string New)> pairs = RenameProjectsFromTheFilesTree(host, files, where);
        ReplayTheListenersRetargets(host, pairs);
        Assert.True(ReferenceEquals(surface.Model, opened), $"premise: {where}, the folder rename replaced the base's document; this case reads a base that stays");
        Assert.True(
            grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: before }),
            $"premise: {where}, after the rename the surface no longer shows the old row of {before}");

        // (2) The reader's choice on the old rows, before the listener's refresh.
        if (!KeysOnRow(grid, before))
        {
            Assert.True(surface.LandInSurface(), $"premise: {where}, the landing after the rename found nothing to land on");
        }

        Assert.True(KeysOnRow(grid, before), $"premise: {where}, after the rename the keys are on {KeysAt(grid)}, not on the old row of {before}");
        PressThroughTheWindow(host, Key.Down, ModifierKeys.None);
        host.Settle();
        Assert.True(opened.SelectedRow?.FilePath == chosen, $"premise: {where}, after Down the base keeps {opened.SelectedRow?.FilePath ?? "no row"}, not the old row of {chosen}");
        Assert.True(
            opened.Moves.Any(move => move.Seq > opened.SelectedRowSeq && WorkspaceViewModel.TryRetargetPath(chosen, move.Source, move.Destination, out string now) && now == expected),
            $"premise: {where}, the base holds {DescribeTheMoves(opened)} through seq {opened.SelectedRowSeq}, no move after it that brings {chosen} to {expected}");

        // (3) Another session's rename of the base's own file, through the change feed.
        _ = host.Session.RenameFile("Notes.base", "Renamed.base");
        _ = host.Workspace.RetargetPathsForFeedRenames([new WorkspaceViewModel.FeedRename("Notes.base", "Renamed.base", null, OldIsGone: true)]);
        var findings = new Findings();
        string beforeArrival;
        if (grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: chosen }))
        {
            // The landing's own settle may let Renamed.base publish and bind, and then the keys
            // land on the chosen note at its new path: the lane's run on 9231025c did. The chosen
            // note at either path is the reader's row; any other row is the loss.
            bool landed = surface.LandInSurface();
            host.Settle();
            string landedAt = KeysOnRow(grid, chosen) ? $"its old path, {chosen}" : KeysOnRow(grid, expected) ? $"its new path, {expected}" : "neither";
            beforeArrival = $"a landing with the old rows shown went to {KeysAt(grid)}, the chosen note at {landedAt}";
            findings.Expect(
                landed && (KeysOnRow(grid, chosen) || KeysOnRow(grid, expected)),
                $"{where}: a landing with the old rows still shown went to {KeysAt(grid)}, not to the chosen note at {chosen} or {expected}");
        }
        else
        {
            beforeArrival = "the new rows arrived before any landing";
        }

        ReplayTheListenersNotifies(host, pairs);
        host.Settle();
        SettleUntil(
            host,
            () => surface.Model is { Path: "Renamed.base", State: BaseLoadState.Ready }
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: expected }),
            $"premise: {where}, Renamed.base never showed its 60 rows with {expected}");
        BaseDocumentViewModel renamed = surface.Model!;
        DrainTheBase(host, renamed);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnRow(grid, expected), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        TellTheRun($"{where}: {beforeArrival}; after the publication Renamed.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, its current row is {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}; the keys are on {KeysAt(grid)}");
        findings.Expect(renamed.SelectedRow?.FilePath == expected, $"{where}: after the publication Renamed.base keeps {renamed.SelectedRow?.FilePath ?? "no row"} selected, not {expected}");
        findings.Expect(CurrentIs(grid, expected), $"{where}: after the publication the grid's current row is {CurrentAt(grid)}, not {expected}");
        findings.Expect(KeysOnRow(grid, expected), $"{where}: after the publication the keys are on {KeysAt(grid)}, not on {expected}'s row");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == readersIndex,
            $"{where}: after the publication the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.AssertNone($"Another session's rename of the base ({where}) lost a row chosen on the old rows after this session's folder rename");
    });

    /// <summary>CB-35b, NVDA route 7D, Codex round 2 on route 7D: a base that keeps no row ends a
    /// rename's moves once its rows arrive at the new paths, so a note made again at the old path
    /// and chosen there keeps the reader. The reader sits on topic-45, filters the base with
    /// 'topic-0', which drops topic-45, so the base keeps no row, and clears the filter without
    /// entering the grid. topic-45.md is renamed to topic-45b.md and the refresh shows it; a new
    /// topic-45.md is made, and the reader seats on it. The reconcile of the refresh returned at
    /// the empty selection before ending the moves, so the move from topic-45.md to topic-45b.md
    /// outlived the rows it served, and a landing after the keys left the grid took the reader to
    /// topic-45b. Then the landing is on the new topic-45.md, and the base keeps it. Where the keys
    /// went goes to the test output.</summary>
    [Fact]
    public void TabLanding_ANoteMadeAgainAtARenamedPathKeepsTheReaderWhenTheBaseKeptNoRow() => Sta(() =>
    {
        const string old = "topic-45.md";
        const string renamed = "topic-45b.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, old);
        TextBox field = surface.QuickFilterForTests;
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        field.Text = "topic-0";
        SettleUntil(host, () => model.QuickFilterActive && grid.Grid.Items.Count == 10, "premise: the filter 'topic-0' never published its ten rows");
        DrainTheBase(host, model);
        Assert.True(model.SelectedRow is null, $"premise: with {old} filtered away the base keeps {model.SelectedRow?.FilePath ?? "no row"}");
        field.Text = string.Empty;
        SettleUntil(host, () => !model.QuickFilterActive && grid.Grid.Items.Count == 60, "premise: clearing the filter never published the 60 rows");
        DrainTheBase(host, model);
        Assert.True(model.SelectedRow is null, $"premise: with the filter cleared from the field the base keeps {model.SelectedRow?.FilePath ?? "no row"}; this fact needs no kept row");
        Assert.True(field.IsKeyboardFocusWithin, $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not in the quick filter");

        host.Session.RenameFile(old, renamed);
        host.Workspace.RetargetPath(old, renamed);
        host.Workspace.NotifyBasesOfVaultChange(renamed);
        host.Workspace.NotifyBasesOfVaultChange(old);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: renamed })
                && !grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: old }),
            $"premise: the refresh after the rename never showed {renamed} in place of {old}");
        DrainTheBase(host, model);
        Assert.True(model.SelectedRow is null, $"premise: after the rename's refresh the base keeps {model.SelectedRow?.FilePath ?? "no row"}");

        _ = host.Session.CreateExclusive(old, "# Topic 45 again\n\nalpha beta gamma 45\n");
        host.Workspace.NotifyBasesOfVaultChange(old);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && grid.Grid.Items.Count == 61
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: old }),
            $"premise: the refresh after {old} was made again never showed it beside {renamed}");
        DrainTheBase(host, model);
        SeatTheReaderOn(host, grid, model, old);

        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        bool landed = surface.LandInSurface();
        host.Settle();
        host.Settle();

        TellTheRun($"a note made again at {old} after its rename to {renamed}, with no kept row before: the landing {(landed ? "landed" : "found nothing")}; the keys are on {KeysAt(grid)} ({Describe(Keyboard.FocusedElement)}); the base keeps {model.SelectedRow?.FilePath ?? "no row"}");
        var findings = new Findings();
        findings.Expect(landed && KeysOnRow(grid, old), $"the landing after the keys left the grid put them on {KeysAt(grid)}, not on the new {old}");
        findings.Expect(model.SelectedRow?.FilePath == old, $"after the landing the base keeps {model.SelectedRow?.FilePath ?? "no row"}, not the new {old}");
        findings.AssertNone("A note made again at a renamed path did not keep the reader after a landing, with no row kept before the rename");
    });

    /// <summary>CB-35b, NVDA route 7D, Codex round 3 on route 7D (a): a base in an inactive tab
    /// keeps the reader's note through two renames with a refresh between, the second to the path
    /// the first freed. The base keeps topic-45; the reader goes to topic-01's tab. topic-44.md is
    /// renamed to topic-99.md and the hidden base refreshes; then topic-45.md is renamed to
    /// topic-44.md and it refreshes again, so the base keeps topic-44.md, the note that was
    /// topic-45. Only a surface's bind ended a rename's moves, and a hidden base has none, so the
    /// first rename's move outlived its refresh; back on the base, the landing read the kept
    /// topic-44 through it as topic-99 and took the reader to that note, the one that was
    /// topic-44. Each publication now retires the moves whose rows it shows. Then the keys, the
    /// grid's current row and the base's selection are on topic-44.md. Where the keys went goes to
    /// the test output.</summary>
    [Fact]
    public void TabLanding_ABaseInAnInactiveTabKeepsTheReadersNoteThroughTwoRenamesWithARefreshBetween() => Sta(() =>
    {
        const string first = "topic-44.md";
        const string firstRenamed = "topic-99.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        SeatTheReaderOn(host, surface.GridForTests, model, KeptNote);
        (WorkspaceGroupViewModel group, WorkspaceTabViewModel baseTab) = GoToANewNoteTab(host, "topic-01.md");

        RenameARowAndRefreshTheBase(host, model, first, firstRenamed);
        Assert.True(model.SelectedRow?.FilePath == KeptNote, $"premise: after {first} became {firstRenamed} the hidden base keeps {model.SelectedRow?.FilePath ?? "no row"}, not {KeptNote}");
        RenameARowAndRefreshTheBase(host, model, KeptNote, first);
        Assert.True(model.SelectedRow?.FilePath == first, $"premise: after {KeptNote} became {first} the hidden base keeps {model.SelectedRow?.FilePath ?? "no row"}, not the same note at {first}");
        string movesBefore = DescribeTheMoves(model);

        AccessibleDataGrid shownGrid = BackToTheBase(host, group, baseTab, model);

        TellTheRun($"two renames with a refresh between under a base in an inactive tab, the second to the path the first freed: before the switch back the base kept {movesBefore}; after it the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(shownGrid)}, the keys are on {KeysAt(shownGrid)} ({Describe(Keyboard.FocusedElement)})");
        var findings = new Findings();
        findings.Expect(model.SelectedRow?.FilePath == first, $"back on the base it keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {first}, the note that was {KeptNote}");
        findings.Expect(CurrentIs(shownGrid, first), $"back on the base the grid's current row is {CurrentAt(shownGrid)}, not {first}");
        findings.Expect(!shownGrid.Grid.IsKeyboardFocusWithin || KeysOnRow(shownGrid, first), $"back on the base the keys are in the grid on {KeysAt(shownGrid)}, not on {first}'s row");
        findings.AssertNone("A base in an inactive tab did not keep the reader's note through two renames with a refresh between");
    });

    /// <summary>CB-35b, NVDA route 7D, Codex round 3 on route 7D (b): a row chosen on the old rows
    /// of a base shown again before a rename's refresh is kept through it, when an earlier rename
    /// refreshed while the base was hidden. The base keeps topic-10; the reader goes to
    /// topic-01's tab. topic-44.md is renamed to topic-99.md and the hidden base refreshes;
    /// topic-45.md is renamed to topic-98.md and, before that refresh, the reader comes back and
    /// chooses topic-45's old row. The first rename's move outlived its refresh, and the bind of
    /// the old rows read topic-99's row as the new rows and ended every move, the second's too, so
    /// the refresh found no row for the chosen topic-45 and the base lost the reader's row. Each
    /// publication now retires only the moves whose rows it shows, and the bind keeps the others.
    /// Then the base keeps topic-98.md, and the grid's current row is on it.</summary>
    [Fact]
    public void TabLanding_ARowChosenOnTheOldRowsOfABaseShownAgainAfterAHiddenRenamesRefreshIsKeptThroughTheNextRefresh() => Sta(() =>
    {
        const string kept = "topic-10.md";
        const string chosen = KeptNote;
        const string chosenRenamed = "topic-98.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        SeatTheReaderOn(host, surface.GridForTests, model, kept);
        (WorkspaceGroupViewModel group, WorkspaceTabViewModel baseTab) = GoToANewNoteTab(host, "topic-01.md");

        RenameARowAndRefreshTheBase(host, model, "topic-44.md", "topic-99.md");
        host.Session.RenameFile(chosen, chosenRenamed);
        host.Workspace.RetargetPath(chosen, chosenRenamed);
        host.Settle();
        Assert.True(model.SelectedRow?.FilePath == kept, $"premise: after the renames the hidden base keeps {model.SelectedRow?.FilePath ?? "no row"}, not {kept}");

        AccessibleDataGrid shownGrid = BackToTheBase(host, group, baseTab, model);
        Assert.True(
            shownGrid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: chosen }),
            $"premise: shown again before the refresh, the base no longer shows the old row of {chosen}; this fact reads a choice on the old rows");
        string movesAtTheSwitch = DescribeTheMoves(model);
        var findings = new Findings();
        findings.Expect(
            model.RowsMovedBy.Contains((chosen, chosenRenamed)),
            $"shown again before the refresh, the base keeps {movesAtTheSwitch}: the bind of its old rows ended the move of {chosen} to {chosenRenamed}");
        SeatTheReaderOn(host, shownGrid, model, chosen);

        host.Workspace.NotifyBasesOfVaultChange(chosenRenamed);
        host.Workspace.NotifyBasesOfVaultChange(chosen);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && shownGrid.Grid.Items.Count == 60
                && shownGrid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: chosenRenamed })
                && !shownGrid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: chosen }),
            $"premise: the refresh after {chosen} became {chosenRenamed} never showed it");
        DrainTheBase(host, model);
        _ = PumpedDispatcher.PumpUntil(() => CurrentIs(shownGrid, chosenRenamed), TimeSpan.FromSeconds(5));
        host.Settle();

        TellTheRun($"a row chosen on the old rows after a hidden rename's refresh: at the switch the base kept {movesAtTheSwitch}; after the refresh it keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(shownGrid)}, the keys are on {KeysAt(shownGrid)} ({Describe(Keyboard.FocusedElement)})");
        findings.Expect(model.SelectedRow?.FilePath == chosenRenamed, $"after the refresh the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {chosenRenamed}, the row chosen at {chosen}");
        findings.Expect(CurrentIs(shownGrid, chosenRenamed), $"after the refresh the grid's current row is {CurrentAt(shownGrid)}, not {chosenRenamed}");
        findings.Expect(!shownGrid.Grid.IsKeyboardFocusWithin || KeysOnRow(shownGrid, chosenRenamed), $"after the refresh the keys are in the grid on {KeysAt(shownGrid)}, not on {chosenRenamed}'s row");
        findings.AssertNone("A row chosen on the old rows of a base shown again after a hidden rename's refresh was not kept through the next refresh");
    });

    /// <summary>CB-35b, NVDA route 7D, Codex round 3 on route 7D (c): a base in an inactive tab
    /// keeps no move past the refresh of a folder's rename, so separate renames do not pile them
    /// up. Notes.base, at the root, shows the 60 notes in Projects; the reader goes to topic-01's
    /// tab. Projects is renamed to Archive, reported one pair per file as the Files tree reports
    /// it, and the hidden base refreshes; then Archive is renamed to Shelf the same way. Only a
    /// surface's bind ended the moves, so a hidden base kept a move per note after the first
    /// refresh and two per note after the second. Then it keeps none after each.</summary>
    [Fact]
    public void ABaseInAnInactiveTabKeepsNoMovePastEachFolderRenamesRefresh()
    {
        Sta(() =>
        {
            using var host = new ShownShell(FolderRowsFixture());
            WindowActivation.Activate(host.Shell);
            (_, BaseDocumentViewModel model) = OpenTheBase(host);
            _ = GoToANewNoteTab(host, "Projects/topic-01.md");
            var findings = new Findings();
            foreach ((string from, string to) in new[] { ("Projects", "Archive"), ("Archive", "Shelf") })
            {
                List<(string Old, string New)> pairs = [.. model.Result!.Rows
                    .Select(row => row.FilePath)
                    .Where(path => path.StartsWith(from + "/", StringComparison.Ordinal))
                    .Distinct(StringComparer.Ordinal)
                    .Select(path => (path, to + path[from.Length..]))];
                Assert.True(pairs.Count == 60, $"premise: before {from} became {to} the hidden base shows {pairs.Count} rows in {from}, not 60");
                host.Session.RenameFolder(from, to);
                ReplayTheListenersRetargets(host, pairs);
                ReplayTheListenersNotifies(host, pairs);
                host.Settle();
                SettleUntil(
                    host,
                    () => model.State == BaseLoadState.Ready
                        && model.Result is { } result
                        && result.Rows.Length == 60
                        && result.Rows.All(row => row.FilePath.StartsWith(to + "/", StringComparison.Ordinal)),
                    $"premise: the hidden base never refreshed its rows into {to}");
                DrainTheBase(host, model);
                TellTheRun($"after {from} became {to} and the hidden base refreshed, it keeps {DescribeTheMoves(model)}");
                findings.Expect(model.RowsMovedBy.Count == 0, $"after {from} became {to} and the hidden base refreshed, it keeps {DescribeTheMoves(model)}, not none");
            }

            findings.AssertNone("A base in an inactive tab kept a folder rename's moves past its refresh");
        });
    }

    /// <summary>CB-35b, NVDA route 7D, Codex round 3 on route 7D, inverted after the red team's
    /// round 1 F1 and F2 (the lead's R5 ruling): a filter's query requested after two renames
    /// retires both moves, and keeps the reader's row. The base keeps topic-10; topic-44.md is
    /// renamed to topic-97.md and topic-45.md to topic-98.md, and before the listener's refresh
    /// the reader filters the base with 'topic-1', which shows neither new path. A move retired
    /// only when its new path's row arrived, so both moves outlived the filter's publication, and
    /// a move whose new path never shows waited for a note made again there. This fact asserted
    /// that a publication bringing one rename's rows kept the other's move; it is inverted: a
    /// move now retires at the first publication of a query requested after it as well. Then the
    /// base keeps topic-10.md and no move.</summary>
    [Fact]
    public void TabLanding_AFilterRequestedAfterTwoRenamesKeepsTheReadersRowAndNoMove() => Sta(() =>
    {
        const string kept = "topic-10.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, kept);
        (string Old, string New)[] renames = [("topic-44.md", "topic-97.md"), ("topic-45.md", "topic-98.md")];
        foreach ((string oldPath, string newPath) in renames)
        {
            host.Session.RenameFile(oldPath, newPath);
            host.Workspace.RetargetPath(oldPath, newPath);
        }

        host.Settle();
        Assert.True(
            renames.All(rename => model.RowsMovedBy.Contains(rename)),
            $"premise: after the renames, before the refresh, the base keeps {DescribeTheMoves(model)}, not both renames' moves");

        TextBox field = surface.QuickFilterForTests;
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        field.Text = "topic-1";
        SettleUntil(
            host,
            () => model.QuickFilterActive
                && grid.Grid.Items.Count > 0
                && grid.Grid.Items.Cast<object>().All(row => row is BaseGridRowViewModel { Row.FilePath: var path } && path.StartsWith("topic-1", StringComparison.Ordinal))
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: kept }),
            $"premise: the filter 'topic-1' never published its rows with {kept}");
        DrainTheBase(host, model);

        TellTheRun($"two renames, then a filter whose query came after them and shows neither new path: the base keeps {DescribeTheMoves(model)}");
        var findings = new Findings();
        findings.Expect(model.SelectedRow?.FilePath == kept, $"after the filter's publication the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {kept}");
        findings.Expect(model.RowsMovedBy.Count == 0, $"after the filter's publication the base keeps {DescribeTheMoves(model)}: a move outlived the first query requested after it");
        findings.AssertNone("A filter requested after two renames did not keep the reader's row and no move");
    });

    /// <summary>CB-35b, NVDA route 7D, the red team's round 1 schedule A: two renames under a
    /// filtered base, the second to the path the first freed, keep the reader's note once the
    /// filter is cleared. The reader sits on topic-45 and filters the base with 'topic-4';
    /// topic-44.md is renamed to topic-97.md and topic-45.md to topic-44.md, so the base keeps
    /// topic-44.md, the note that was topic-45; the listener's refresh shows the filter's rows,
    /// which hold the new topic-44 and not topic-97. A publication retired only the moves whose
    /// rows it brought, so the first rename's move waited; clearing the filter brought topic-97,
    /// and its retirement caught the kept topic-44 up through that move, already behind it, to
    /// topic-97, the note that was topic-44. Each move now carries its sequence and the kept row
    /// the sequence it is current through, so a move it went through is never applied to it
    /// again. Then the base keeps topic-44.md and the grid's current row is on it.</summary>
    [Fact]
    public void TabLanding_TwoRenamesUnderAFilteredBaseKeepTheReadersNoteOnceTheFilterIsCleared() => Sta(() =>
    {
        const string first = "topic-44.md";
        const string firstRenamed = "topic-97.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, KeptNote);
        TextBox field = surface.QuickFilterForTests;
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        field.Text = "topic-4";
        SettleUntil(
            host,
            () => model.QuickFilterActive
                && grid.Grid.Items.Count > 0
                && grid.Grid.Items.Cast<object>().All(row => row is BaseGridRowViewModel { Row.FilePath: var path } && path.StartsWith("topic-4", StringComparison.Ordinal)),
            "premise: the filter 'topic-4' never published its rows");
        DrainTheBase(host, model);
        Assert.True(model.SelectedRow?.FilePath == KeptNote, $"premise: filtered with 'topic-4' the base keeps {model.SelectedRow?.FilePath ?? "no row"}, not {KeptNote}");

        host.Session.RenameFile(first, firstRenamed);
        host.Workspace.RetargetPath(first, firstRenamed);
        host.Session.RenameFile(KeptNote, first);
        host.Workspace.RetargetPath(KeptNote, first);
        host.Settle();
        Assert.True(model.SelectedRow?.FilePath == first, $"premise: after the renames the base keeps {model.SelectedRow?.FilePath ?? "no row"}, not {first}, the note that was {KeptNote}");
        host.Workspace.NotifyBasesOfVaultChange(firstRenamed);
        host.Workspace.NotifyBasesOfVaultChange(first);
        host.Workspace.NotifyBasesOfVaultChange(KeptNote);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && model.QuickFilterActive
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: first })
                && !grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: KeptNote or firstRenamed }),
            $"premise: the refresh under the filter never showed the new {first} without {KeptNote} or {firstRenamed}");
        DrainTheBase(host, model);
        string afterTheRefresh = DescribeTheMoves(model);

        field.Text = string.Empty;
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && !model.QuickFilterActive
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: firstRenamed }),
            $"premise: clearing the filter never published the 60 rows with {firstRenamed}");
        DrainTheBase(host, model);

        TellTheRun($"two renames under a filtered base, the second to the path the first freed: after the filter's refresh the base kept {afterTheRefresh}; with the filter cleared it keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(grid)}, the keys are on {KeysAt(grid)} ({Describe(Keyboard.FocusedElement)})");
        var findings = new Findings();
        findings.Expect(model.SelectedRow?.FilePath == first, $"with the filter cleared the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {first}, the note that was {KeptNote}");
        findings.Expect(CurrentIs(grid, first), $"with the filter cleared the grid's current row is {CurrentAt(grid)}, not {first}");
        findings.AssertNone("Two renames under a filtered base did not keep the reader's note once the filter was cleared");
    });

    /// <summary>CB-35b, NVDA route 7D, the red team's read of 9069d5a7, M1 (a): the kept row is
    /// brought forward only through the moves it has not gone through. As in the fact before
    /// this one, the reader sits on topic-45 under the filter 'topic-4'; topic-44.md becomes
    /// topic-97.md, then topic-45.md takes the freed name topic-44.md, so the base keeps
    /// topic-44.md, current through both moves. Before the refresh the reader comes back to the
    /// base (<c>LandInSurface</c>) while the grid still shows the old rows. The kept topic-44.md
    /// went through the move from topic-44.md to topic-97.md already; brought through it again
    /// it reads topic-97.md, matches the old topic-44 row, the note that is now topic-97, and the
    /// landing takes the reader there and writes that row back, which the refresh then moves to
    /// topic-97.md. Then the landing is on the old topic-45 row, and with the filter cleared the
    /// base keeps topic-44.md and the grid's current row is on it.</summary>
    [Fact]
    public void TabLanding_ALandingBetweenTwoRenamesUnderAFilteredBaseFindsTheReadersNote() => Sta(() =>
    {
        const string first = "topic-44.md";
        const string firstRenamed = "topic-97.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, KeptNote);
        TextBox field = surface.QuickFilterForTests;
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        field.Text = "topic-4";
        SettleUntil(
            host,
            () => model.QuickFilterActive
                && grid.Grid.Items.Count > 0
                && grid.Grid.Items.Cast<object>().All(row => row is BaseGridRowViewModel { Row.FilePath: var path } && path.StartsWith("topic-4", StringComparison.Ordinal)),
            "premise: the filter 'topic-4' never published its rows");
        DrainTheBase(host, model);

        host.Session.RenameFile(first, firstRenamed);
        host.Workspace.RetargetPath(first, firstRenamed);
        host.Session.RenameFile(KeptNote, first);
        host.Workspace.RetargetPath(KeptNote, first);
        host.Settle();
        Assert.True(model.SelectedRow?.FilePath == first, $"premise: after the renames the base keeps {model.SelectedRow?.FilePath ?? "no row"}, not {first}, the note that was {KeptNote}");
        Assert.True(
            grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: KeptNote }),
            $"premise: before the refresh the grid no longer shows the old row of {KeptNote}; this fact reads a landing on the old rows");
        bool landed = surface.LandInSurface();
        string atTheLanding = KeysAt(grid);
        bool landedOnTheReadersNote = landed && KeysOnRow(grid, KeptNote);
        host.Settle();
        string keptAfterTheLanding = DescribeTheMoves(model);

        host.Workspace.NotifyBasesOfVaultChange(firstRenamed);
        host.Workspace.NotifyBasesOfVaultChange(first);
        host.Workspace.NotifyBasesOfVaultChange(KeptNote);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && model.QuickFilterActive
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: first })
                && !grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: KeptNote or firstRenamed }),
            $"premise: the refresh under the filter never showed the new {first} without {KeptNote} or {firstRenamed}");
        DrainTheBase(host, model);

        field.Text = string.Empty;
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && !model.QuickFilterActive
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: firstRenamed }),
            $"premise: clearing the filter never published the 60 rows with {firstRenamed}");
        DrainTheBase(host, model);

        TellTheRun($"a landing between two renames under a filtered base: the landing put the keys on {atTheLanding} and left {keptAfterTheLanding}; with the filter cleared the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(grid)}");
        var findings = new Findings();
        findings.Expect(landedOnTheReadersNote, $"the landing before the refresh put the keys on {atTheLanding}, not on the old row of {KeptNote}, the reader's note");
        findings.Expect(model.SelectedRow?.FilePath == first, $"with the filter cleared the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {first}, the note that was {KeptNote}");
        findings.Expect(CurrentIs(grid, first), $"with the filter cleared the grid's current row is {CurrentAt(grid)}, not {first}");
        findings.AssertNone("A landing between two renames under a filtered base did not find the reader's note");
    });
    /// <summary>CB-35b, NVDA route 7D, the red team's round 1 F2: a rename whose new path never
    /// shows ends its move with the first refresh after it, so a note made again at the old path
    /// keeps the reader. The reader sits on topic-45; topic-45.md is renamed to topic-45b.md, and
    /// the reader filters the base with 'topic-1'. topic-45b.md is deleted before the refresh;
    /// the filter is cleared; a new topic-45.md is made and the reader seats on it; then a new
    /// topic-45b.md is made and the base refreshes. A move retired only when its new path's row
    /// arrived, so the first rename's move outlived every refresh until the new topic-45b came,
    /// and its retirement took the reader's new topic-45 to it. A move now retires at the first
    /// publication of a query requested after it, here the filter's. Then a landing from the
    /// quick filter puts the keys on topic-45.md, and the base keeps it. Where the keys went goes
    /// to the test output.</summary>
    [Fact]
    public void TabLanding_ARenameWhoseNewPathNeverShowsKeepsNoMoveForANoteMadeAgainAtTheOldPath() => Sta(() =>
    {
        const string renamed = "topic-45b.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, KeptNote);

        host.Session.RenameFile(KeptNote, renamed);
        host.Workspace.RetargetPath(KeptNote, renamed);
        host.Settle();
        Assert.True(model.SelectedRow?.FilePath == renamed, $"premise: after the rename the base keeps {model.SelectedRow?.FilePath ?? "no row"}, not {renamed}");
        TextBox field = surface.QuickFilterForTests;
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        field.Text = "topic-1";
        SettleUntil(
            host,
            () => model.QuickFilterActive
                && grid.Grid.Items.Count > 0
                && grid.Grid.Items.Cast<object>().All(row => row is BaseGridRowViewModel { Row.FilePath: var path } && path.StartsWith("topic-1", StringComparison.Ordinal)),
            "premise: the filter 'topic-1' never published its rows");
        DrainTheBase(host, model);

        host.Session.DeleteFile(renamed);
        host.Workspace.NotifyBasesOfVaultChange(renamed);
        host.Workspace.NotifyBasesOfVaultChange(KeptNote);
        host.Settle();
        DrainTheBase(host, model);
        field.Text = string.Empty;
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready && !model.QuickFilterActive && grid.Grid.Items.Count == 59,
            $"premise: clearing the filter never published the 59 rows left after {renamed} was deleted");
        DrainTheBase(host, model);

        _ = host.Session.CreateExclusive(KeptNote, "# Topic 45 again\n\nalpha beta gamma 45\n");
        host.Workspace.NotifyBasesOfVaultChange(KeptNote);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: KeptNote }),
            $"premise: the refresh after {KeptNote} was made again never showed it");
        DrainTheBase(host, model);
        SeatTheReaderOn(host, grid, model, KeptNote);
        string movesAtTheSeat = DescribeTheMoves(model);

        _ = host.Session.CreateExclusive(renamed, "# Topic 45b, new\n\nalpha beta gamma 45b\n");
        host.Workspace.NotifyBasesOfVaultChange(renamed);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && grid.Grid.Items.Count == 61
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: renamed }),
            $"premise: the refresh after a new {renamed} was made never showed it beside {KeptNote}");
        DrainTheBase(host, model);

        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        bool landed = surface.LandInSurface();
        host.Settle();
        host.Settle();

        TellTheRun($"a rename whose new path never showed, then a note made again at the old path: at the seat the base kept {movesAtTheSeat}; the landing {(landed ? "landed" : "found nothing")}; the keys are on {KeysAt(grid)} ({Describe(Keyboard.FocusedElement)}); the base keeps {model.SelectedRow?.FilePath ?? "no row"}");
        var findings = new Findings();
        findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"after the new {renamed}'s refresh the base keeps {model.SelectedRow?.FilePath ?? "no row"}, not the new {KeptNote}");
        findings.Expect(landed && KeysOnRow(grid, KeptNote), $"the landing from the quick filter put the keys on {KeysAt(grid)}, not on the new {KeptNote}");
        findings.AssertNone("A rename whose new path never showed kept its move for a note made again at the old path");
    });

    /// <summary>CB-35b, NVDA route 7D, a guard for the stamp redesign's writer 2: a folder renamed
    /// after a row's own rename, chosen on its old row, carries the reader's row through both.
    /// Notes.base, at the root, shows the 60 notes in Projects. Projects/topic-45.md is renamed
    /// to Projects/topic-98.md and, before the refresh, the reader chooses topic-45's old row;
    /// then Projects is renamed to Archive and the listener's refresh shows the rows there. The
    /// rename of the kept row catches the row up through the moves it has not gone through before
    /// it applies the folder's pair, which today's code does too: this fact is green on 74ae76f3,
    /// and it guards that behaviour through the redesign. Then the base keeps
    /// Archive/topic-98.md and the grid's current row is on it.</summary>
    [Fact]
    public void TabLanding_AFolderRenamedAfterARowsOwnRenameCarriesARowChosenOnItsOldRowThroughBoth() => Sta(() =>
    {
        const string chosen = "Projects/topic-45.md";
        const string chosenRenamed = "Projects/topic-98.md";
        const string after = "Archive/topic-98.md";
        using var host = new ShownShell(FolderRowsFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, "Projects/topic-10.md");

        host.Session.RenameFile(chosen, "topic-98.md");
        host.Workspace.RetargetPath(chosen, chosenRenamed);
        host.Settle();
        SeatTheReaderOn(host, grid, model, chosen);

        List<(string Old, string New)> pairs = [.. Enumerable.Range(0, 60)
            .Select(index => index == 45 ? "topic-98.md" : $"topic-{index:D2}.md")
            .Order(StringComparer.Ordinal)
            .Select(name => ($"Projects/{name}", $"Archive/{name}"))];
        host.Session.RenameFolder("Projects", "Archive");
        ReplayTheListenersRetargets(host, pairs);
        host.Settle();
        string keptAfterTheRetargets = DescribeTheMoves(model);
        ReplayTheListenersNotifies(host, pairs);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: after }),
            $"premise: the base never republished its 60 rows with {after}");
        DrainTheBase(host, model);
        _ = PumpedDispatcher.PumpUntil(() => CurrentIs(grid, after), TimeSpan.FromSeconds(5));
        host.Settle();

        TellTheRun($"a folder renamed after a row's own rename, chosen on its old row: after the listener's retargets the base kept {keptAfterTheRetargets}; after the refresh it keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(grid)}, the keys are on {KeysAt(grid)} ({Describe(Keyboard.FocusedElement)})");
        var findings = new Findings();
        findings.Expect(model.SelectedRow?.FilePath == after, $"after the refresh the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {after}, the row chosen at {chosen}");
        findings.Expect(CurrentIs(grid, after), $"after the refresh the grid's current row is {CurrentAt(grid)}, not {after}");
        findings.AssertNone("A folder renamed after a row's own rename did not carry a row chosen on its old row through both");
    });

    /// <summary>CB-35b, NVDA route 7D, the red team's read of 9069d5a7, m1: as the fact before
    /// this one, but the workspace hears the folder's rename as the one pair Projects to Archive,
    /// so the rename covers the kept row itself. The base stays at the vault's root; the reader
    /// sits on Projects/topic-10, Projects/topic-45.md becomes Projects/topic-98.md, and the
    /// reader chooses the old row of Projects/topic-45.md, which has not gone through that move.
    /// The folder's rename catches the kept row up through it first, to Projects/topic-98.md, and
    /// then moves it to Archive/topic-98.md. Moved without the catch-up, the row read
    /// Archive/topic-45.md, current through every move, a path no row has after the refresh.
    /// Then the base keeps Archive/topic-98.md and the grid's current row is on it.</summary>
    [Fact]
    public void TabLanding_AFolderPairAfterARowsOwnRenameCarriesARowChosenOnItsOldRowThroughBoth() => Sta(() =>
    {
        const string chosen = "Projects/topic-45.md";
        const string chosenRenamed = "Projects/topic-98.md";
        const string after = "Archive/topic-98.md";
        using var host = new ShownShell(FolderRowsFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, "Projects/topic-10.md");

        host.Session.RenameFile(chosen, "topic-98.md");
        host.Workspace.RetargetPath(chosen, chosenRenamed);
        host.Settle();
        SeatTheReaderOn(host, grid, model, chosen);

        host.Session.RenameFolder("Projects", "Archive");
        host.Workspace.RetargetPath("Projects", "Archive");
        host.Settle();
        Assert.True(model.Path == "Notes.base", $"premise: the folder's rename moved the base to {model.Path}");
        string keptAfterTheRetarget = DescribeTheMoves(model);
        List<(string Old, string New)> pairs = [.. Enumerable.Range(0, 60)
            .Select(index => index == 45 ? "topic-98.md" : $"topic-{index:D2}.md")
            .Order(StringComparer.Ordinal)
            .Select(name => ($"Projects/{name}", $"Archive/{name}"))];
        ReplayTheListenersNotifies(host, pairs);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && grid.Grid.Items.Count == 60
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: after }),
            $"premise: the base never republished its 60 rows with {after}");
        DrainTheBase(host, model);
        _ = PumpedDispatcher.PumpUntil(() => CurrentIs(grid, after), TimeSpan.FromSeconds(5));
        host.Settle();

        TellTheRun($"a folder pair after a row's own rename, chosen on its old row: after the retarget the base kept {keptAfterTheRetarget}; after the refresh it keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(grid)}, the keys are on {KeysAt(grid)} ({Describe(Keyboard.FocusedElement)})");
        var findings = new Findings();
        findings.Expect(model.SelectedRow?.FilePath == after, $"after the refresh the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {after}, the row chosen at {chosen}");
        findings.Expect(CurrentIs(grid, after), $"after the refresh the grid's current row is {CurrentAt(grid)}, not {after}");
        findings.AssertNone("A folder pair after a row's own rename did not carry a row chosen on its old row through both");
    });
    /// <summary>CB-35b, NVDA route 7D, the red team's round 6 m-2, a guard: a rename of another
    /// shown row, after a row is chosen on its old path, leaves the chosen row to be caught up
    /// at the refresh. The base keeps topic-10; topic-45.md is renamed to topic-98.md and, before
    /// the refresh, the reader chooses topic-45's old row; then topic-44.md is renamed to
    /// topic-97.md, which covers a shown row and not the kept one, and the listener's refresh
    /// shows both new paths. A rename that does not cover the kept row writes neither the row nor
    /// the sequence it is current through, so the refresh still carries the choice to its new
    /// path. Green on 74ae76f3, which writes the kept row only for a rename that covers it. Then
    /// the base keeps topic-98.md and the grid's current row is on it.</summary>
    [Fact]
    public void TabLanding_ARenameOfAnotherRowAfterAChoiceOnAnOldRowLeavesTheChoiceToTheRefresh() => Sta(() =>
    {
        const string chosen = KeptNote;
        const string chosenRenamed = "topic-98.md";
        const string other = "topic-44.md";
        const string otherRenamed = "topic-97.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, "topic-10.md");

        host.Session.RenameFile(chosen, chosenRenamed);
        host.Workspace.RetargetPath(chosen, chosenRenamed);
        host.Settle();
        SeatTheReaderOn(host, grid, model, chosen);
        host.Session.RenameFile(other, otherRenamed);
        host.Workspace.RetargetPath(other, otherRenamed);
        host.Settle();
        string keptAfterTheSecondRename = DescribeTheMoves(model);

        foreach (string path in new[] { chosenRenamed, chosen, otherRenamed, other })
        {
            host.Workspace.NotifyBasesOfVaultChange(path);
        }

        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: chosenRenamed })
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: otherRenamed })
                && !grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: chosen or other }),
            $"premise: the refresh never showed {chosenRenamed} and {otherRenamed} in place of {chosen} and {other}");
        DrainTheBase(host, model);
        _ = PumpedDispatcher.PumpUntil(() => CurrentIs(grid, chosenRenamed), TimeSpan.FromSeconds(5));
        host.Settle();

        TellTheRun($"a rename of another row after a choice on an old row: after the second rename the base kept {keptAfterTheSecondRename}; after the refresh it keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(grid)}, the keys are on {KeysAt(grid)} ({Describe(Keyboard.FocusedElement)})");
        var findings = new Findings();
        findings.Expect(model.SelectedRow?.FilePath == chosenRenamed, $"after the refresh the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {chosenRenamed}, the row chosen at {chosen}");
        findings.Expect(CurrentIs(grid, chosenRenamed), $"after the refresh the grid's current row is {CurrentAt(grid)}, not {chosenRenamed}");
        findings.AssertNone("A rename of another row after a choice on an old row did not leave the choice to the refresh");
    });

    /// <summary>CB-35b, NVDA route 7D, the red team's read of 9069d5a7, M1 (b): a rename catches
    /// the kept row up only through the moves it has not gone through. The reader sits on
    /// topic-45; before the refresh topic-44.md becomes topic-97.md, topic-45.md takes the freed
    /// name topic-44.md, so the base keeps topic-44.md, current through both moves, and
    /// topic-44.md becomes topic-96.md. Caught up again through the move from topic-44.md to
    /// topic-97.md, the kept row reads topic-97.md, which the last rename does not cover, so the
    /// base kept topic-44.md, a path no row has after the refresh, and lost the reader's note.
    /// Then the base keeps topic-96.md and the grid's current row is on it.</summary>
    [Fact]
    public void TabLanding_ThreeRenamesThroughAFreedNameMoveTheReadersNoteToItsLastPath() => Sta(() =>
    {
        const string first = "topic-44.md";
        const string firstRenamed = "topic-97.md";
        const string last = "topic-96.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, KeptNote);

        host.Session.RenameFile(first, firstRenamed);
        host.Workspace.RetargetPath(first, firstRenamed);
        host.Session.RenameFile(KeptNote, first);
        host.Workspace.RetargetPath(KeptNote, first);
        Assert.True(model.SelectedRow?.FilePath == first, $"premise: after two renames the base keeps {model.SelectedRow?.FilePath ?? "no row"}, not {first}, the note that was {KeptNote}");
        host.Session.RenameFile(first, last);
        host.Workspace.RetargetPath(first, last);
        host.Settle();
        string keptAfterTheRenames = DescribeTheMoves(model);

        foreach (string path in new[] { firstRenamed, first, KeptNote, last })
        {
            host.Workspace.NotifyBasesOfVaultChange(path);
        }

        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: last })
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: firstRenamed })
                && !grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: KeptNote or first }),
            $"premise: the refresh never showed {last} and {firstRenamed} in place of {KeptNote} and {first}");
        DrainTheBase(host, model);
        _ = PumpedDispatcher.PumpUntil(() => CurrentIs(grid, last), TimeSpan.FromSeconds(5));
        host.Settle();

        TellTheRun($"three renames through a freed name: after the renames the base kept {keptAfterTheRenames}; after the refresh it keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(grid)}, the keys are on {KeysAt(grid)} ({Describe(Keyboard.FocusedElement)})");
        var findings = new Findings();
        findings.Expect(model.SelectedRow?.FilePath == last, $"after the refresh the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {last}, the note that was {KeptNote}");
        findings.Expect(CurrentIs(grid, last), $"after the refresh the grid's current row is {CurrentAt(grid)}, not {last}");
        findings.AssertNone("Three renames through a freed name did not move the reader's note to its last path");
    });
    /// <summary>CB-35b, NVDA route 7D, V's guard for the redesign's rule (a): a refresh already
    /// running across a rename, whose rows hold the new path, ends the rename's move, so a note
    /// made again at the old path and chosen there keeps the reader. The reader sits on topic-45
    /// with the keys in the quick filter; topic-45.md is renamed to topic-98.md and a new
    /// topic-45.md is made, both through core; the base's refresh runs to its end before the
    /// workspace hears of the rename, and its rows publish after the retarget. They hold
    /// topic-98, the rename's new path, though the query was requested before the rename was
    /// recorded; the reader then chooses the new topic-45, and the listener's refresh runs. A
    /// move retired only by the first publication of a query requested after it would outlive
    /// that publication and take the new topic-45 to topic-98 at the next one; a move retires
    /// too when its new path's row arrives. Green on 74ae76f3, which retires by arrival. With the
    /// keys in the quick filter, Bind's restore by key does not land on the new topic-45 by
    /// itself. Then the base keeps topic-45.md and the grid's current row is on it.</summary>
    [Fact]
    public void TabLanding_ARefreshRunningAcrossARenameEndsItsMoveForANoteMadeAgainAtTheOldPath() => Sta(() =>
    {
        const string renamed = "topic-98.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, KeptNote);
        TextBox field = surface.QuickFilterForTests;
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();

        host.Session.RenameFile(KeptNote, renamed);
        _ = host.Session.CreateExclusive(KeptNote, "# Topic 45 again\n\nalpha beta gamma 45\n");
        model.Refresh();
        Assert.True(model.WhenAllWorkDrained().Wait(TimeSpan.FromSeconds(10)), "premise: the refresh's work never ended");
        Assert.True(
            !grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: renamed }),
            $"premise: the refresh published {renamed} before the retarget; this fact reads its publication after it");
        host.Workspace.RetargetPath(KeptNote, renamed);
        Assert.True(model.SelectedRow?.FilePath == renamed, $"premise: after the retarget the base keeps {model.SelectedRow?.FilePath ?? "no row"}, not {renamed}");
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && grid.Grid.Items.Count == 61
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: renamed })
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: KeptNote }),
            $"premise: the running refresh never published {renamed} beside the new {KeptNote}");
        DrainTheBase(host, model);
        Assert.True(field.IsKeyboardFocusWithin, $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not in the quick filter");
        string movesAtThePublication = DescribeTheMoves(model);
        SeatTheReaderOn(host, grid, model, KeptNote);

        int published = 0;
        void Count(object? sender, EventArgs e) => published++;
        model.ResultPublished += Count;
        try
        {
            host.Workspace.NotifyBasesOfVaultChange(renamed);
            host.Workspace.NotifyBasesOfVaultChange(KeptNote);
            host.Settle();
            SettleUntil(host, () => published > 0 && model.State == BaseLoadState.Ready, "premise: the listener's refresh never published");
            DrainTheBase(host, model);
        }
        finally
        {
            model.ResultPublished -= Count;
        }

        TellTheRun($"a refresh running across a rename, then a note made again at the old path: at the running refresh's publication the base kept {movesAtThePublication}; after the listener's refresh it keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the current row is {CurrentAt(grid)}, the keys are on {KeysAt(grid)} ({Describe(Keyboard.FocusedElement)})");
        var findings = new Findings();
        findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"after the listener's refresh the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not the new {KeptNote}");
        findings.Expect(CurrentIs(grid, KeptNote), $"after the listener's refresh the grid's current row is {CurrentAt(grid)}, not the new {KeptNote}");
        findings.AssertNone("A refresh running across a rename did not end its move for a note made again at the old path");
    });

    /// <summary>CB-35b, NVDA route 7D, the red team's round 6 m-1, and m3 on 9069d5a7: a document
    /// made for a rename numbers the moves it starts from again, in their order, from 1, with
    /// generation 0, and its kept row is current through the last, so its first query retires
    /// them all, even a move whose new path never shows. The base sits in Projects and the reader
    /// on topic-45; Projects/topic-44.md becomes Projects/topic-44.txt, which the base does not
    /// list (a move the base keeps, numbered 1 with the base's generation), then Projects becomes
    /// Archive, which moves the base. Its new document starts from the joined move, to
    /// Archive/topic-44.txt, and the folder's, numbered 1 and 2 with generation 0, keeps
    /// Archive/topic-45.md through move 2, and after its first query holds no move. A document
    /// that kept the retired one's generations would carry the joined move past its first query,
    /// as no row ever arrives under Archive/topic-44.txt and the query is of its own first
    /// generation, not one after the move's.</summary>
    [Fact]
    public void TabLanding_ABaseMovedByARenameNumbersTheMovesItStartsFromAgain() => Sta(() =>
    {
        const string hidden = "Projects/topic-44.txt";
        const string hiddenAfter = "Archive/topic-44.txt";
        using var host = new ShownShell(FolderBaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel retired) = OpenTheBase(host, basePath: "Projects/Notes.base");
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, retired, "Projects/topic-45.md");

        _ = host.Session.RenameFile("Projects/topic-44.md", "topic-44.txt");
        host.Workspace.RetargetPath("Projects/topic-44.md", hidden);
        Assert.True(
            retired.Moves is [{ Source: "Projects/topic-44.md", Destination: hidden, Seq: 1 }],
            $"premise: after the file's rename the base keeps {DescribeTheMoves(retired)}, not one move numbered 1");
        _ = host.Session.RenameFolder("Projects", "Archive");
        host.Workspace.RetargetPath("Projects", "Archive");
        BaseDocumentViewModel renamed = surface.Model ?? throw new InvalidOperationException("premise: the surface shows no base after the folder's rename");
        Assert.True(renamed.Path == "Archive/Notes.base" && !ReferenceEquals(renamed, retired), $"premise: after the folder's rename the surface shows {renamed.Path}, not a new document at Archive/Notes.base");
        BaseDocumentViewModel.RowMove[] seeded = [.. renamed.Moves];
        long seededRowSeq = renamed.SelectedRowSeq;
        string seededRow = renamed.SelectedRow?.FilePath ?? "no row";

        host.Settle();
        SettleUntil(
            host,
            () => renamed.State == BaseLoadState.Ready
                && grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: "Archive/topic-45.md" }),
            "premise: the base never showed its rows at Archive/Notes.base");
        DrainTheBase(host, renamed);
        Assert.True(
            !grid.Grid.Items.Cast<object>().Any(row => row is BaseGridRowViewModel { Row.FilePath: hiddenAfter }),
            $"premise: the base lists {hiddenAfter}; this fact reads a move whose new path never shows");

        TellTheRun($"a base moved by a rename: its new document started from {string.Join(", ", seeded.Select(move => $"{move.Source} to {move.Destination} (seq {move.Seq}, generation {move.Gen})"))}, keeping {seededRow} through seq {seededRowSeq}; after its first query it keeps {DescribeTheMoves(renamed)}");
        var findings = new Findings();
        findings.Expect(
            seeded is [{ Source: "Projects/topic-44.md", Destination: hiddenAfter, Seq: 1, Gen: 0 }, { Source: "Projects", Destination: "Archive", Seq: 2, Gen: 0 }],
            "the new document did not start from the joined move and the folder's, numbered 1 and 2 with generation 0");
        findings.Expect(seededRow == "Archive/topic-45.md" && seededRowSeq == 2, $"the new document started from {seededRow} through seq {seededRowSeq}, not Archive/topic-45.md through seq 2");
        findings.Expect(renamed.Moves.Count == 0, $"after its first query the new document keeps {DescribeTheMoves(renamed)}, not none");
        findings.AssertNone("A base moved by a rename did not number the moves it starts from again");
    });

    /// <summary>CB-35b, NVDA route 7D, the red team's n2 on 9069d5a7: a base tells of its kept
    /// row's change only once the row's sequence is set, so a listener that reads both on the
    /// change, as a surface's match does, reads the row with the sequence it is current through.
    /// The reader sits on topic-45, and topic-45.md becomes topic-98.md: the base keeps
    /// topic-98.md, current through the rename's move, number 1. The change was raised before the
    /// sequence was set, so a listener read topic-98.md as current through no move. Then the
    /// listener reads topic-98.md with sequence 1, and also after a surface's write: the reader
    /// then chooses topic-10 while the move is held, and the listener reads topic-10.md with
    /// sequence 0, current through no move.</summary>
    [Fact]
    public void TabLanding_ABaseTellsOfItsKeptRowOnlyOnceTheRowsSequenceIsSet() => Sta(() =>
    {
        const string renamed = "topic-98.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, KeptNote);

        var heard = new List<(string Row, long Seq)>();
        void Hear(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(BaseDocumentViewModel.SelectedRow))
            {
                heard.Add((model.SelectedRow?.FilePath ?? "no row", model.SelectedRowSeq));
            }
        }

        model.PropertyChanged += Hear;
        try
        {
            host.Session.RenameFile(KeptNote, renamed);
            host.Workspace.RetargetPath(KeptNote, renamed);
            Assert.True(model.Moves.Count == 1, $"premise: after the rename the base keeps {DescribeTheMoves(model)}, not one move");
            SeatTheReaderOn(host, grid, model, "topic-10.md");
        }
        finally
        {
            model.PropertyChanged -= Hear;
        }

        TellTheRun($"a listener on the kept row heard {string.Join(", ", heard.Select(change => $"{change.Row} through seq {change.Seq}"))}");
        var findings = new Findings();
        findings.Expect(heard.Contains((renamed, 1)), $"the listener never heard {renamed} through seq 1, the rename's move; it heard {string.Join(", ", heard.Select(change => $"{change.Row} through seq {change.Seq}"))}");
        findings.Expect(
            heard.Where(change => change.Row == "topic-10.md").All(change => change.Seq == 0) && heard.Any(change => change.Row == "topic-10.md"),
            $"the listener did not hear topic-10.md through seq 0 alone; it heard {string.Join(", ", heard.Select(change => $"{change.Row} through seq {change.Seq}"))}");
        findings.AssertNone("A base told of its kept row before the row's sequence was set");
    });
    /// <summary>CB-35b, NVDA route 7D, the red team's round 2 Finding 5: a folder renamed from
    /// the Files tree keeps the reader's row of a base in the list layout shown again before the
    /// refresh, as <see cref="TabLanding_AFolderRenamedFromTheFilesTreeKeepsTheRowOfABaseShownAgainBeforeTheRefresh"/>
    /// keeps it in the table. Notes.base, at the root, lists the 60 notes in Projects; the reader
    /// chooses topic-45 and goes to topic-01's tab; Projects is renamed to Archive from the Files
    /// tree and the listener retargets each pair; the reader comes back before the refresh. The
    /// list matched the kept row by its path alone, so the old rows, which hold no row at
    /// Archive/topic-45.md, dropped the base's selection, and the refresh found nothing to keep.
    /// The list now matches as the grid does, under either path while a move covers the row.
    /// Then the base keeps Archive/topic-45.md, and the list's selected item is its row.</summary>
    [Fact]
    public void TabLanding_AFolderRenamedFromTheFilesTreeKeepsTheRowOfAListShownAgainBeforeTheRefresh() => Sta(() =>
    {
        const string before = "Projects/topic-45.md";
        const string after = "Archive/topic-45.md";
        using var host = new ShownShell(FolderRowsListFixture());
        WindowActivation.Activate(host.Shell);
        using var files = new ShownShellSidebar(host);
        host.Workspace.OpenPath("Notes.base");
        host.Settle();
        BaseSurfaceView surface = Descendants<BaseSurfaceView>(host.Shell).Single(view => view.IsVisible);
        BaseDocumentViewModel model = Assert.IsType<BaseDocumentViewModel>(surface.Model);
        SettleUntil(host, () => model.State == BaseLoadState.Ready && ListRows(surface.ListForTests).Count == 60, "premise: the base never listed its 60 rows");
        DrainTheBase(host, model);
        Assert.True(surface.ListForTests.IsVisible, "premise: the base shows no list; this fact reads the list layout");
        surface.ListForTests.SelectedItem = Assert.Single(ListRows(surface.ListForTests), item => item.Row?.FilePath == before);
        host.Settle();
        Assert.True(model.SelectedRow?.FilePath == before, $"premise: choosing {before} in the list left the base keeping {model.SelectedRow?.FilePath ?? "no row"}");
        (WorkspaceGroupViewModel group, WorkspaceTabViewModel baseTab) = GoToANewNoteTab(host, "Projects/topic-01.md");

        List<(string Old, string New)> pairs = RenameProjectsFromTheFilesTree(host, files, "a list in an inactive tab");
        host.Settle();
        Assert.True(ReferenceEquals(baseTab.Base, model), "premise: the rename replaced the base's document");
        ReplayTheListenersRetargets(host, pairs);
        host.Settle();
        Assert.True(model.SelectedRow?.FilePath == after, $"premise: after the listener's retargets the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {after}");

        PressThroughTheWindow(host, Key.Tab, ModifierKeys.Control);
        host.Settle();
        host.Settle();
        Assert.True(ReferenceEquals(group.ActiveTab, baseTab), $"premise: Ctrl+Tab left {group.ActiveTab?.Path ?? "no tab"} active, not the base");
        BaseSurfaceView shown = Assert.Single(Descendants<BaseSurfaceView>(host.Shell), view => view.IsVisible && ReferenceEquals(view.Model, model));
        ListBox list = shown.ListForTests;
        Assert.True(
            ListRows(list).Any(item => item.Row?.FilePath == before),
            $"premise: shown again before the refresh, the list no longer holds the old row of {before}; this fact reads the old rows");
        string keptAtTheSwitch = model.SelectedRow?.FilePath ?? "no row";
        var findings = new Findings();
        findings.Expect(keptAtTheSwitch == after, $"shown again before the refresh, the base keeps {keptAtTheSwitch}, not {after}: the list's old rows dropped it");

        ReplayTheListenersNotifies(host, pairs);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && ListRows(list).Count == 60
                && ListRows(list).Any(item => item.Row?.FilePath == after),
            $"premise: the base never relisted its 60 rows with {after}");
        DrainTheBase(host, model);

        string selectedItem = list.SelectedItem is BaseListItemViewModel { Row: { } row } ? row.FilePath : "no row";
        TellTheRun($"a list shown again before a folder rename's refresh: at the switch the base kept {keptAtTheSwitch}; after the refresh it keeps {model.SelectedRow?.FilePath ?? "no row"} selected, the list's selected item is {selectedItem}");
        findings.Expect(model.SelectedRow?.FilePath == after, $"after the refresh the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {after}");
        findings.Expect(selectedItem == after, $"after the refresh the list's selected item is {selectedItem}, not {after}");
        findings.AssertNone("A folder renamed from the Files tree did not keep the reader's row of a list shown again before the refresh");
    });

    /// <summary>CB-35b, the red team's round 2 Finding 5: the rows a base's list holds, without
    /// its group headers.</summary>
    private static List<BaseListItemViewModel> ListRows(ListBox list) =>
        [.. (list.ItemsSource ?? Array.Empty<object>()).Cast<object>().OfType<BaseListItemViewModel>().Where(item => item.Row is not null)];

    /// <summary>CB-35b, Codex round 3 on route 7D: <paramref name="note"/> opened in a new tab
    /// beside the active base's, which it hides. Returns the group and the base's tab.</summary>
    private static (WorkspaceGroupViewModel Group, WorkspaceTabViewModel BaseTab) GoToANewNoteTab(ShownShell host, string note)
    {
        WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
        WorkspaceTabViewModel baseTab = group.ActiveTab is { IsBase: true } active ? active : throw new InvalidOperationException("premise: no base tab is active");
        host.Workspace.OpenPath(note, WorkspaceOpenTarget.NewTab);
        host.Settle();
        host.Settle();
        Assert.True(group.ActiveTab is { IsBase: false } && !ReferenceEquals(group.ActiveTab, baseTab), $"premise: {group.ActiveTab?.Path ?? "no tab"} is active, not {note}'s tab");
        return (group, baseTab);
    }

    /// <summary>CB-35b, Codex round 3 on route 7D: Ctrl+Tab back to the base's tab, through the
    /// window. Returns the grid of the surface that shows the base.</summary>
    private static AccessibleDataGrid BackToTheBase(ShownShell host, WorkspaceGroupViewModel group, WorkspaceTabViewModel baseTab, BaseDocumentViewModel model)
    {
        PressThroughTheWindow(host, Key.Tab, ModifierKeys.Control);
        host.Settle();
        host.Settle();
        Assert.True(ReferenceEquals(group.ActiveTab, baseTab), $"premise: Ctrl+Tab left {group.ActiveTab?.Path ?? "no tab"} active, not the base");
        BaseSurfaceView shown = Assert.Single(Descendants<BaseSurfaceView>(host.Shell), view => view.IsVisible && ReferenceEquals(view.Model, model));
        return shown.GridForTests;
    }

    /// <summary>CB-35b, Codex round 3 on route 7D: <paramref name="from"/>, a note at the vault's
    /// root, renamed to <paramref name="to"/>, as the Files tree and the vault listener run it,
    /// and the base's refresh awaited: it shows <paramref name="to"/>'s row and none at
    /// <paramref name="from"/>.</summary>
    private static void RenameARowAndRefreshTheBase(ShownShell host, BaseDocumentViewModel model, string from, string to)
    {
        host.Session.RenameFile(from, to);
        host.Workspace.RetargetPath(from, to);
        host.Workspace.NotifyBasesOfVaultChange(to);
        host.Workspace.NotifyBasesOfVaultChange(from);
        host.Settle();
        SettleUntil(
            host,
            () => model.State == BaseLoadState.Ready
                && model.Result is { } result
                && result.Rows.Any(row => row.FilePath == to)
                && !result.Rows.Any(row => row.FilePath == from),
            $"premise: the base never refreshed {from}'s row to {to}");
        DrainTheBase(host, model);
    }

    private static string DescribeTheMoves(BaseDocumentViewModel model) =>
        model.RowsMovedBy.Count == 0
            ? $"{model.SelectedRow?.FilePath ?? "no row"} with no move"
            : $"{model.SelectedRow?.FilePath ?? "no row"} with {model.RowsMovedBy.Count} moves: {string.Join(", ", model.RowsMovedBy.Take(4).Select(move => $"{move.Source} to {move.Destination}"))}{(model.RowsMovedBy.Count > 4 ? ", ..." : string.Empty)}";

    /// <summary>NVDA route 7D: the folder Projects renamed to Archive through the Files tree's own
    /// rename, wired to the workspace as the vault lifecycle wires it
    /// (VaultLifecycleViewModel.InitializeWorkspace). Returns core's moved pairs in the order the
    /// tree handed them over: one per file.</summary>
    private static List<(string Old, string New)> RenameProjectsFromTheFilesTree(ShownShell host, ShownShellSidebar files, string where)
    {
        var pairs = new List<(string Old, string New)>();
        files.Sidebar.RetargetRequested = (oldPath, newPath) =>
        {
            pairs.Add((oldPath, newPath));
            host.Workspace.RetargetPath(oldPath, newPath);
        };
        FileTreeNodeViewModel folder = Assert.Single(files.Sidebar.RootNodes, node => node.Path == "Projects");
        files.Sidebar.SelectedNode = folder;
        files.Sidebar.MutationName = "Archive";
        Assert.True(files.Sidebar.TryRenameSelected(), $"premise: {where}, the Files tree's rename failed: {files.Sidebar.Status}");
        Assert.True(pairs.Count > 1, $"premise: {where}, the Files tree reported {pairs.Count} moved pair(s), not one per file");
        Assert.True(pairs.Contains(("Projects/topic-45.md", "Archive/topic-45.md")), $"premise: {where}, the Files tree reported no pair for Projects/topic-45.md");
        return pairs;
    }

    /// <summary>NVDA route 7D: the vault listener's effects for each moved pair, in the order
    /// VaultLifecycleViewModel.FileChanges.cs runs them: the retarget, then the Bases refresh for
    /// both paths.</summary>
    private static void ReplayTheListener(ShownShell host, IReadOnlyList<(string Old, string New)> pairs)
    {
        ReplayTheListenersRetargets(host, pairs);
        ReplayTheListenersNotifies(host, pairs);
    }

    /// <summary>NVDA route 7D: the vault listener's retargets for each moved pair, which run at
    /// once, ahead of its debounced Bases refresh.</summary>
    private static void ReplayTheListenersRetargets(ShownShell host, IReadOnlyList<(string Old, string New)> pairs)
    {
        foreach ((string oldPath, string newPath) in pairs)
        {
            host.Workspace.RetargetPath(oldPath, newPath);
        }
    }

    /// <summary>NVDA route 7D: the vault listener's Bases refresh for both paths of each moved
    /// pair.</summary>
    private static void ReplayTheListenersNotifies(ShownShell host, IReadOnlyList<(string Old, string New)> pairs)
    {
        foreach ((string oldPath, string newPath) in pairs)
        {
            host.Workspace.NotifyBasesOfVaultChange(newPath);
            host.Workspace.NotifyBasesOfVaultChange(oldPath);
        }
    }

    /// <summary>CB-35b, Codex round 2's finding: only the pane that holds the keys moves the
    /// reader's row and column. Both panes on one base share its document, and with it the
    /// reader's row and column. In two groups, Split Right shows the base again in a second
    /// group. The keys go back to the first group's base, and a filter and its clear from its
    /// quick filter give the second group's grid a current cell on topic-45 (ruling 4's
    /// re-seat), while the keys stay in the first group. In the first group the reader then moves
    /// Right, to the second column, or Down, to topic-46, goes to the quick filter, and types a
    /// filter that keeps that row. Each publication binds both panes. The idle pane's restore
    /// put its own older cell back, and as its current cell moved it wrote that row and column
    /// into the document, whichever pane bound first; Escape then landed the reader there. Now
    /// the base keeps the reader's row and column through the filter, and Escape lands the keys
    /// on them. In one group, the reader moves Right and types the filter in the quick filter:
    /// the re-seat, with the keys in the quick filter, still puts the grid's current cell on the
    /// reader's row in the reader's column, and Escape lands there. That case guards the gate's
    /// exception; it cannot tell a gate that drops the re-seat's own write, since the re-seat
    /// writes back the column it read. The record, the selected row and each pane's current cell
    /// after the filter go to the test output.</summary>
    [Theory]
    [InlineData("two groups, after a Right")]
    [InlineData("two groups, after a Down")]
    [InlineData("one group, after a Right: the re-seat with the keys in the quick filter")]
    public void TabLanding_OnlyThePaneThatHoldsTheKeysMovesTheReadersRowAndColumn(string route) => Sta(() =>
    {
        const string below = "topic-46.md";
        bool twoGroups = route.StartsWith("two groups", StringComparison.Ordinal);
        bool down = route.EndsWith("after a Down", StringComparison.Ordinal);
        using var host = new ShownShell(BaseFixture(threeColumns: true));
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        TextBox field = surface.QuickFilterForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: {route}, the view shows {grid.Grid.Columns.Count} columns, not 3");
        WorkspaceGroupViewModel firstGroup = host.Workspace.ActiveGroup;
        WorkspaceTabViewModel firstBase = firstGroup.ActiveTab ?? throw new InvalidOperationException($"premise: {route}, no tab is active");
        SeatTheReader(host, grid, model);
        AccessibleDataGrid? idle = null;
        if (twoGroups)
        {
            host.Workspace.SplitRightCommand.Execute(null);
            host.Settle();
            host.Settle();
            WorkspaceGroupViewModel secondGroup = host.Workspace.ActiveGroup;
            Assert.False(ReferenceEquals(secondGroup, firstGroup), $"premise: {route}, Split Right made no second group");
            WorkspaceTabViewModel secondBase = Assert.Single(secondGroup.Tabs, tab => tab.Path.EndsWith("Notes.base", StringComparison.Ordinal));
            Assert.True(ReferenceEquals(secondBase.Base, model), $"premise: {route}, the second group's base tab does not share the first group's base document");
            // Each group shows its tab's base in a surface of its own, found by the group's tab:
            // Split Right lays the first group out again, so the surface it showed before the
            // split may be another now, and the Bases dock's surface is in the window too.
            surface = Assert.Single(
                Descendants<BaseSurfaceView>(host.Shell),
                view => Above<TabControl>(view) is { } control && control.Items.Contains(firstBase));
            BaseSurfaceView other = Assert.Single(
                Descendants<BaseSurfaceView>(host.Shell),
                view => Above<TabControl>(view) is { } control && control.Items.Contains(secondBase));
            Assert.False(ReferenceEquals(surface, other), $"premise: {route}, both groups' base tabs are in one surface");
            grid = surface.GridForTests;
            field = surface.QuickFilterForTests;
            AccessibleDataGrid second = other.GridForTests;
            SettleUntil(
                host,
                () => surface.IsVisible && other.IsVisible && ReferenceEquals(surface.Model, model) && ReferenceEquals(other.Model, model) && grid.Grid.Items.Count == 60,
                $"premise: {route}, the two groups' surfaces never both showed the base");
            idle = second;
            SettleUntil(host, () => second.Grid.Items.Count == 60, $"premise: {route}, the second group's base never showed its 60 rows");
            DrainTheBase(host, model);

            SeatTheReader(host, grid, model);
            Assert.True(field.Focus(), $"premise: {route}, the first group's quick filter refused the keys");
            host.Settle();
            field.Text = "topic-4";
            SettleUntil(host, () => model.QuickFilterActive && grid.Grid.Items.Count == 10 && second.Grid.Items.Count == 10, $"premise: {route}, the filter 'topic-4' never published its ten rows in both groups");
            DrainTheBase(host, model);
            field.Text = string.Empty;
            SettleUntil(host, () => !model.QuickFilterActive && grid.Grid.Items.Count == 60 && second.Grid.Items.Count == 60, $"premise: {route}, the cleared filter never showed the 60 rows again in both groups");
            DrainTheBase(host, model);
            SeatTheReader(host, grid, model);
            Assert.False(second.Grid.IsKeyboardFocusWithin, $"premise: {route}, the keys are in the second group's grid");
            Assert.True(
                CurrentIsKeptRow(second),
                $"premise: {route}, the second group's grid has its current row on {CurrentAt(second)}, not {KeptNote}: the re-seat gave it no current cell");
        }

        string readersRow;
        int readersIndex;
        if (down)
        {
            PressThroughTheWindow(host, Key.Down, ModifierKeys.None);
            host.Settle();
            host.Settle();
            Assert.True(KeysOnRow(grid, below), $"premise: {route}, Down from {KeptNote} left the keys on {KeysAt(grid)}, not on {below}'s row");
            Assert.Equal(below, model.SelectedRow?.FilePath);
            readersRow = below;
            readersIndex = grid.Grid.CurrentCell.Column is { } column ? grid.Grid.Columns.IndexOf(column) : -1;
            Assert.True(readersIndex >= 0, $"premise: {route}, after Down the grid has no current column");
        }
        else
        {
            readersRow = KeptNote;
            readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, model, KeptNote));
            Assert.True(
                idle is null || (idle.Grid.CurrentCell.Column is { } idleColumn && idle.Grid.Columns.IndexOf(idleColumn) != readersIndex),
                $"premise: {route}, the second group's current cell is in {idle?.Grid.CurrentCell.Column?.Header ?? "no column"}, already the reader's column, so this case cannot tell");
        }

        Assert.True(field.Focus(), $"premise: {route}, the first group's quick filter refused the keys");
        host.Settle();
        field.Text = "topic-4";
        SettleUntil(
            host,
            () => model.QuickFilterActive && grid.Grid.Items.Count == 10 && (idle is null || idle.Grid.Items.Count == 10),
            $"premise: {route}, the filter 'topic-4' never published its ten rows");
        DrainTheBase(host, model);
        TellTheRun(
            $"{route}: after the filter the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected and records {model.ReadersColumn?.Header ?? "no column"} ({model.ReadersColumn?.Index ?? -1}); "
            + $"the first group's current cell is {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}"
            + (idle is null ? string.Empty : $", the second group's {CurrentAt(idle)} in {idle.Grid.CurrentCell.Column?.Header ?? "no column"}"));
        var findings = new Findings();
        findings.Expect(ReferenceEquals(Keyboard.FocusedElement, field), $"{route}: after the filter the keys are on {Describe(Keyboard.FocusedElement)}, not in the first group's quick filter");
        findings.Expect(model.SelectedRow?.FilePath == readersRow, $"{route}: after the filter the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {readersRow}");
        findings.Expect(model.ReadersColumn?.Index == readersIndex, $"{route}: after the filter the base records column {model.ReadersColumn?.Index ?? -1} as the reader's, not {readersIndex}");
        findings.Expect(
            CurrentIs(grid, readersRow) && grid.Grid.CurrentCell.Column is { } reseated && grid.Grid.Columns.IndexOf(reseated) == readersIndex,
            $"{route}: after the filter the first group's current cell is {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}, not {readersRow} in column {readersIndex}");

        int published = 0;
        model.ResultPublished += (_, _) => published++;
        Press(field, Key.Escape);
        SettleUntil(
            host,
            () => published > 0 && !model.QuickFilterActive && grid.Grid.Items.Count == 60,
            $"premise: {route}, Escape's publication never landed with every row");
        DrainTheBase(host, model);
        _ = PumpedDispatcher.PumpUntil(() => KeysOnRow(grid, readersRow), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        TellTheRun($"{route}: after Escape the keys are on {KeysAt(grid)} in {(Keyboard.FocusedElement as DataGridCell)?.Column?.Header ?? "no column"}; the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected");
        findings.Expect(KeysOnRow(grid, readersRow), $"{route}: Escape left the keys on {KeysAt(grid)}, not on {readersRow}'s row");
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var landed } && grid.Grid.Columns.IndexOf(landed) == readersIndex,
            $"{route}: Escape left the keys on {Describe(Keyboard.FocusedElement)}, not in the reader's column, {readersIndex}");
        findings.Expect(model.SelectedRow?.FilePath == readersRow, $"{route}: after Escape the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {readersRow}");
        findings.AssertNone($"The reader's row and column did not stay the reader's ({route})");
    });

    /// <summary>CB-35b, a defect found on the way: a base tab marked missing keeps its base and
    /// the reader's row when its file is found again. A Slate-owned Created or Renamed event
    /// re-seats each missing tab whose file is back (<c>ReseatMissingTabs</c>). Before this chunk
    /// the re-seat replaced the tab's item in place, which drops the tab's base, and nothing gave
    /// it one again, so the tab showed no rows until it was reopened. Now a base tab gets the
    /// document at the stored spelling, seeded with the reader's row when it is a new one. With
    /// the same spelling the file never left: the workspace marks the tab missing, and the
    /// re-seat finds the file where it was. With another spelling the session renames Notes.base
    /// to notes.base, one file only on a volume that aliases spellings, so that case returns on a
    /// volume that keeps case. Then the tab's base is ready in the same surface, the grid's
    /// current row and the base's selected row are topic-45, nothing is said, and the file is
    /// unchanged; with another spelling the document at Notes.base is retired. Fix (C): the base
    /// shows three columns and the reader is on topic-45's cell in the second, reached by Right;
    /// the grid's current cell is in the second column after the re-seat too, since a new
    /// document starts from the retired one's column as from its row. The base, the rows and
    /// where the keys went go to the test output.</summary>
    [Theory]
    [InlineData("the same spelling")]
    [InlineData("another spelling")]
    public void TabLanding_AMissingBaseFoundAgainKeepsTheReadersRow(string spelling) => Sta(() =>
    {
        bool respelled = spelling == "another spelling";
        using var host = new ShownShell(BaseFixture(threeColumns: true));
        if (respelled && !VolumeAliasesSpellings(host))
        {
            TellTheRun("another spelling: the volume keeps case, so the case does not apply");
            return;
        }

        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel retired) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: {spelling}, the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReader(host, grid, retired);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, retired, KeptNote));
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");
        Assert.True(tab.IsBase && ReferenceEquals(tab.Base, retired), $"premise: the active tab ({tab.Path}) does not hold the base the surface shows");
        string stored = respelled ? "notes.base" : "Notes.base";

        host.Workspace.InvalidatePath("Notes.base");
        host.Settle();
        Assert.True(tab.IsMissingFromDisk, "premise: the workspace did not mark the base's tab missing");
        if (respelled)
        {
            _ = host.Session.RenameFile("Notes.base", stored);
        }

        string file = Path.Combine(host.Root, stored);
        byte[] bytes = File.ReadAllBytes(file);
        int announced = host.Announced.Count;
        int rendered = host.RenderedAnnounced.Count;
        List<A11yEvent> said = Tap(grid);

        host.Workspace.ReseatMissingTabs();
        Assert.True(
            !tab.IsMissingFromDisk && tab.Path == stored,
            $"premise: the re-seat did not run: the tab is at {tab.Path}, missing {tab.IsMissingFromDisk}, not at {stored} and back on disk");
        _ = PumpedDispatcher.PumpUntil(
            () => tab.Base is { State: BaseLoadState.Ready } ready && ReferenceEquals(surface.Model, ready) && grid.Grid.Items.Count == 60,
            TimeSpan.FromSeconds(10));
        if (tab.Base is { } shown)
        {
            DrainTheBase(host, shown);
        }

        if (respelled)
        {
            PumpedDispatcher.PumpUntilDrained(retired.WhenHandleClosed());
        }

        host.Settle();
        host.Settle();

        BaseDocumentViewModel? found = tab.Base;
        string which = found is null
            ? "no base"
            : $"{found.Path}, {found.State}, {(ReferenceEquals(found, retired) ? "the same document" : "a new document")}";
        TellTheRun($"{spelling}: after the re-seat the tab's base is {which}; it keeps {found?.SelectedRow?.FilePath ?? "no row"} selected; the grid's current row is {CurrentAt(grid)}; the keys are on {KeysAt(grid)}; the grid said {(said.Count == 0 ? "nothing" : string.Join(" | ", said))}");
        var findings = new Findings();
        findings.Expect(found is not null, $"{spelling}: the re-seated tab has no base (Base is null)");
        findings.Expect(
            found is { State: BaseLoadState.Ready } && ReferenceEquals(surface.Model, found),
            $"{spelling}: the surface shows {surface.Model?.Path ?? "no base"} ({surface.Model?.State.ToString() ?? "no state"}), not the tab's base, ready");
        findings.Expect(found is null || found.Path == stored, $"{spelling}: the tab's base is at {found?.Path}, not {stored}");
        findings.Expect(CurrentIsKeptRow(grid), $"{spelling}: the grid's current row is {CurrentAt(grid)}, not {KeptNote}");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == readersIndex,
            $"{spelling}: the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.Expect(found?.SelectedRow?.FilePath == KeptNote, $"{spelling}: the tab's base keeps {found?.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        findings.Expect(host.Announced.Count == announced, $"{spelling}: the workspace said {string.Join(" | ", host.Announced.Skip(announced))}");
        findings.Expect(host.RenderedAnnounced.Count == rendered, $"{spelling}: a surface said {string.Join(" | ", host.RenderedAnnounced.Skip(rendered))}");
        findings.Expect(said.Count == 0, $"{spelling}: the grid said {string.Join(" | ", said)}");
        findings.Expect(File.ReadAllBytes(file).SequenceEqual(bytes), $"{spelling}: the re-seat changed the base's file");
        if (respelled)
        {
            findings.Expect(!ReferenceEquals(found, retired), "another spelling: the tab kept the document at Notes.base");
            findings.Expect(!retired.HasHandleForTests, "another spelling: the document at Notes.base was not retired: its handle is still open");
        }

        findings.AssertNone($"A base tab marked missing whose file was found again ({spelling}) did not show its base on the reader's row, silently, with its file untouched");
    });

    /// <summary>CB-35b round 6, fact 11 (finding 6): UIA's SetFocus on the base's tab header,
    /// through the tab control's item peer, with the keys in topic-01's editor, lands on the
    /// kept row, first and only, with <c>TabFocused</c> once. WPF's peer calls the tab item's
    /// <c>Focus()</c>, which selects the tab and, from the tab control's selection change, moves
    /// the keys to the header; record W hears that move and hands what WPF lands in the content
    /// to the kept row's cell. WPF's peer throws when <c>Focus()</c> answers false: the
    /// tab item's <c>Focus()</c> answers false when its selection moved the keys on into the
    /// content, so they never stayed on the header. The lead's ruling E: that refusal is not a
    /// finding, and it goes to the test output with the landing.</summary>
    [Fact]
    public void TabLanding_UiaFocusOnTheBaseTabFromTheNoteLandsOnTheKeptRow() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        GoToTheNote(host, tabs);
        TabItem header = HeaderOf(host, tabs.BaseTab);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model);

        string? refused = UiaFocus(header, tabs.BaseTab);
        host.Settle();
        host.Settle();

        ExpectTheBaseBack(host, tabs, "UIA's SetFocus on the base's tab");
        landing.ExpectFirstAndOnly(findings, "UIA's SetFocus on the base's tab", tabFocused: 1);
        TellTheRun($"UIA's SetFocus on the base's tab: {(refused is null ? "accepted" : $"refused ({refused})")}; {landing.Line()}");
        findings.AssertNone("UIA's SetFocus on the base's tab from topic-01 did not land on the reader's row first and only");
    });

    /// <summary>CB-35b round 6, fact 11's guard: UIA's SetFocus on the base's tab header while it
    /// is already the selected tab puts the keys on the header and leaves them there. Nothing
    /// inside the base takes them, no tab is announced, and the base keeps the row.</summary>
    [Fact]
    public void TabLanding_UiaFocusOnTheSelectedBaseTabStaysOnTheTab() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        TabItem header = HeaderOf(host, tabs.BaseTab);
        Assert.True(header.IsSelected, "premise: the base's tab is not the selected one");
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model);

        string? refused = UiaFocus(header, tabs.BaseTab);
        host.Settle();
        host.Settle();

        findings.Expect(refused is null, $"UIA's SetFocus on the selected base tab was refused: {refused}");
        findings.Expect(ReferenceEquals(Keyboard.FocusedElement, header), $"after UIA's SetFocus on the selected base tab the keys are on {Describe(Keyboard.FocusedElement)}, not on the tab");
        findings.Expect(!landing.Changes.Any(change => change.Inside), $"UIA's SetFocus on the selected base tab moved the keys inside the base: {landing.PathLine()}");
        findings.Expect(landing.TabFocused == 0, $"UIA's SetFocus on the selected base tab said TabFocused {landing.TabFocused} times");
        findings.Expect(tabs.Model.SelectedRow?.FilePath == KeptNote, $"after UIA's SetFocus the base keeps {tabs.Model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        TellTheRun($"UIA's SetFocus on the selected base tab: {landing.Line()}");
        findings.AssertNone("UIA's SetFocus on the selected base tab did not stay on the tab");
    });

    /// <summary>CB-35b round 6, fact 12 (Rule B's click guard): a click on another row's cell,
    /// with the keys in the quick filter, lands on that row: the clicked cell is the first and
    /// only focus inside the base, and the keys, the grid's current row and the base's selected
    /// row all follow it. Rule B redirects only a recorded Tab press, never a click. The reader
    /// scrolls topic-47 into view before the click (<see cref="CellInView"/>).</summary>
    [Fact]
    public void TabLanding_AClickOnARowFromTheFilterLandsOnThatRow() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReader(host, grid, model);
        const string clicked = "topic-47.md";
        DataGridCell cell = CellInView(host, grid, clicked);
        Assert.True(surface.QuickFilterForTests.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model, clicked);

        Click(cell);
        host.Settle();
        host.Settle();

        landing.ExpectInsideFirstAndOnly(findings, $"the click on {clicked}'s row");
        findings.Expect(KeysOnRow(grid, clicked), $"after the click the keys are on {KeysAt(grid)}, not on {clicked}'s row");
        findings.Expect(CurrentIs(grid, clicked), $"after the click the grid's current row is {CurrentAt(grid)}, not {clicked}");
        findings.Expect(model.SelectedRow?.FilePath == clicked, $"after the click the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {clicked}");
        TellTheRun($"the click on {clicked}'s row: {landing.Line()}");
        findings.AssertNone("A click on a row from the Bases quick filter did not land on that row");
    });

    /// <summary>CB-35b round 6, fact 13: with no kept row, head's landing stays. The reader takes
    /// topic-45, then filters the base with 'topic-0', which drops topic-45 (ten rows, topic-00
    /// to topic-09), so the base keeps no row. Going to topic-01 clears the filter (contract
    /// C5) and the base shows its 60 rows again, still keeping none. Coming back, the surface's
    /// landing has no kept row and lands on the grid's current or first cell: the keys end on
    /// topic-00's cell, no focus change on the way is the bare grid, and the workspace says
    /// <c>TabFocused</c> once. The order the keys took goes to the test output.</summary>
    [Fact]
    public void TabLanding_WithNoKeptRowTheSwitchBackLandsOnTheFirstRow() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        TextBox field = tabs.Surface.QuickFilterForTests;
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        field.Text = "topic-0";
        SettleUntil(host, () => tabs.Model.QuickFilterActive && tabs.Grid.Grid.Items.Count == 10, "premise: the filter 'topic-0' never published its ten rows");
        DrainTheBase(host, tabs.Model);
        Assert.False(tabs.Grid.Grid.Items.Cast<object>().Any(IsKept), $"premise: the filter 'topic-0' kept {KeptNote}'s row");
        GoToTheNote(host, tabs, keepsTheRow: false);
        DrainTheBase(host, tabs.Model);
        Assert.True(
            !tabs.Model.QuickFilterActive && tabs.Model.SelectedRow is null,
            $"premise: in topic-01's tab the base's filter is {(tabs.Model.QuickFilterActive ? "still active" : "cleared")} and it keeps {tabs.Model.SelectedRow?.FilePath ?? "no row"} selected; the fact needs the filter cleared and no row kept");
        const string first = "topic-00.md";
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model, first);

        host.Workspace.PreviousTabCommand.Execute(null);
        host.Settle();
        host.Settle();

        ExpectTheBaseBack(host, tabs, "Show Previous Tab");
        findings.Expect(KeysOnRow(tabs.Grid, first), $"after the switch back the keys are on {KeysAt(tabs.Grid)}, not on {first}'s row");
        findings.Expect(!landing.Changes.Any(change => change.OnABareGrid), $"on the way back the bare grid held the keys: {landing.PathLine()}");
        findings.Expect(landing.TabFocused == 1, $"the switch back said TabFocused {landing.TabFocused} times, not once");
        TellTheRun($"the switch back with no kept row: {landing.Line()}; the base keeps {tabs.Model.SelectedRow?.FilePath ?? "no row"} selected");
        findings.AssertNone("The switch back to a base with no kept row did not land on its first row");
    });

    /// <summary>CB-35b round 6, fact 14: Tab from the kept row's cell (the view's one column, so
    /// its last cell) moves on. The keys leave topic-45's cell and do not come back to it, no
    /// focus change is the bare grid, and no tab is announced. Where they went goes to the test
    /// output (on head, WPF's grid moves them to the next row's cell).</summary>
    [Fact]
    public void TabLanding_TabFromTheKeptRowMovesOn() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReader(host, grid, model);
        Assert.Single(grid.Grid.Columns);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model);

        PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
        host.Settle();
        host.Settle();

        findings.Expect(landing.Changes.Count > 0 && !KeysOnKeptRow(grid), $"Tab from the kept row's cell left the keys on {KeysAt(grid)}");
        findings.Expect(!landing.Changes.Any(change => change.OnKeptRow || change.OnABareGrid), $"Tab from the kept row's cell came back to it or to the bare grid: {landing.PathLine()}");
        findings.Expect(landing.TabFocused == 0, $"Tab from the kept row's cell said TabFocused {landing.TabFocused} times");
        TellTheRun($"Tab from the kept row's cell: {landing.Line()}");
        findings.AssertNone("Tab from the kept row's cell did not move on");
    });

    /// <summary>CB-35b round 6, fact 14's twin (a guard): Shift+Tab from the kept row's cell (the
    /// view's one column, so its first cell) moves back. Rule B never records a press made while
    /// the keys are in the grid, Shift+Tab included, so WPF's grid moves them itself. The keys
    /// leave topic-45's cell and do not come back to it, no focus change is the bare grid, and
    /// no tab is announced. Where they went goes to the test output (on head, WPF's grid moves
    /// them to the row before's cell, topic-44).</summary>
    [Fact]
    public void TabLanding_ShiftTabFromTheKeptRowMovesBack() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReader(host, grid, model);
        Assert.Single(grid.Grid.Columns);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model);

        PressThroughTheWindow(host, Key.Tab, ModifierKeys.Shift);
        host.Settle();
        host.Settle();

        findings.Expect(landing.Changes.Count > 0 && !KeysOnKeptRow(grid), $"Shift+Tab from the kept row's cell left the keys on {KeysAt(grid)}");
        findings.Expect(!landing.Changes.Any(change => change.OnKeptRow || change.OnABareGrid), $"Shift+Tab from the kept row's cell came back to it or to the bare grid: {landing.PathLine()}");
        findings.Expect(landing.TabFocused == 0, $"Shift+Tab from the kept row's cell said TabFocused {landing.TabFocused} times");
        TellTheRun($"Shift+Tab from the kept row's cell: {landing.Line()}");
        findings.AssertNone("Shift+Tab from the kept row's cell did not move back");
    });

    /// <summary>CB-35b round 6, fact 15: the Bases dock (<c>BasesDockSurface</c>, the read-only
    /// surface in the right pane) keeps the same rule. Notes.base docked, the reader on
    /// topic-45 in the dock's grid, the keys in the dock's quick filter: Tab lands on topic-45's
    /// cell, first and only, and says nothing.</summary>
    [Fact]
    public void TabLanding_TabFromTheDockFilterLandsOnTheKeptRow() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        host.Workspace.DockBaseFileToSidebar("Notes.base", "Notes");
        host.Settle();
        BaseSurfaceView dock = host.Shell.BasesDockSurface;
        BaseDocumentViewModel model = Assert.IsType<BaseDocumentViewModel>(host.Workspace.BasesDockDocument);
        AccessibleDataGrid grid = dock.GridForTests;
        SettleUntil(
            host,
            () => dock.IsVisible && ReferenceEquals(dock.Model, model) && model.State == BaseLoadState.Ready && grid.Grid.Items.Count == 60,
            "premise: the Bases dock never showed its 60 rows");
        DrainTheBase(host, model);
        SeatTheReader(host, grid, model);
        Assert.True(dock.QuickFilterForTests.Focus(), "premise: the dock's quick filter refused the keys");
        host.Settle();
        Assert.False(CurrentIsKeptRow(grid), CurrencyDropPremise);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, dock, model);

        PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
        host.Settle();
        host.Settle();

        landing.ExpectFirstAndOnly(findings, "Tab from the dock's quick filter", tabFocused: 0);
        TellTheRun($"Tab from the dock's quick filter: {landing.Line()}");
        findings.AssertNone("Tab from the Bases dock's quick filter did not land on the reader's row first and only");
    });

    /// <summary>CB-35b round 6, fact 16 (a guard): the chord from the base's kept cell to
    /// topic-01 lands in topic-01's editor, and with topic-01 in reading mode in its reading
    /// surface; the workspace says <c>TabFocused</c> once, and the base keeps the row.</summary>
    [Theory]
    [InlineData("its editor")]
    [InlineData("its reading surface")]
    public void TabLanding_TheChordToANoteLandsInItsEditorOrReadingSurface(string where) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        if (where == "its reading surface")
        {
            GoToTheNote(host, tabs);
            host.Workspace.ToggleReadingModeCommand.Execute(null);
            host.Settle();
            host.Settle();
            Assert.True(tabs.NoteTab.IsReadingMode, "premise: topic-01 is not in reading mode");
            host.Workspace.PreviousTabCommand.Execute(null);
            host.Settle();
            host.Settle();
            ExpectTheBaseBack(host, tabs, "Show Previous Tab");
            SeatTheReader(host, tabs.Grid, tabs.Model);
        }

        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model);

        PressThroughTheWindow(host, Key.OemCloseBrackets, ModifierKeys.Control | ModifierKeys.Shift);
        host.Settle();
        host.Settle();
        Func<bool> landed = where == "its editor" ? KeysInAnEditor : KeysInReading;
        _ = PumpedDispatcher.PumpUntil(landed, TimeSpan.FromSeconds(5));
        host.Settle();

        Assert.True(ReferenceEquals(tabs.Group.ActiveTab, tabs.NoteTab), $"premise: the chord left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not topic-01");
        findings.Expect(landed(), $"after the chord the keys are on {Describe(Keyboard.FocusedElement)}, not in topic-01's {where[4..]}");
        findings.Expect(landing.TabFocused == 1, $"the chord said TabFocused {landing.TabFocused} times, not once");
        findings.Expect(tabs.Model.SelectedRow?.FilePath == KeptNote, $"in topic-01's tab the base keeps {tabs.Model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        TellTheRun($"the chord to topic-01 ({where}): {landing.Line()}");
        findings.AssertNone($"The chord to topic-01 did not land in {where}");
    });

    /// <summary>CB-35b round 6, fact 17 (found item 3, today's behaviour): Control+Tab and
    /// Control+Shift+Tab from the base's kept cell do not switch tabs. WPF's grid handles Tab
    /// with any modifier while it has a current cell (<c>DataGrid.OnKeyDown</c>, its Tab
    /// handling) and moves the keys itself, so the tab control never sees the key: the base
    /// stays the active tab and no tab is announced. Where the keys went goes to the test
    /// output; the fact does not pin it.</summary>
    [Theory]
    [InlineData("Control+Tab")]
    [InlineData("Control+Shift+Tab")]
    public void TabLanding_ControlTabFromABaseCellStaysInTheBaseTab(string chord) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model);

        PressThroughTheWindow(host, Key.Tab, ChordModifiers(chord));
        host.Settle();
        host.Settle();

        findings.Expect(ReferenceEquals(tabs.Group.ActiveTab, tabs.BaseTab), $"{chord} from the kept row's cell switched to {tabs.Group.ActiveTab?.Path ?? "no tab"}: the grid no longer keeps it");
        findings.Expect(landing.TabFocused == 0, $"{chord} from the kept row's cell said TabFocused {landing.TabFocused} times");
        TellTheRun($"{chord} from the kept row's cell: the active tab is {tabs.Group.ActiveTab?.Path ?? "none"}; {landing.Line()}");
        findings.AssertNone($"{chord} from a base cell no longer stays in the base's tab");
    });

    /// <summary>CB-35b round 6: Control+Tab from the base's quick filter, with the reader on
    /// topic-45, switches to topic-01 as it does on head. Record P takes this press (a Tab with
    /// any modifiers), and the landing is outside the base, so nothing consumes it. The press
    /// holds Control in the thread's key state, as the chord facts do, and the surface's own
    /// PreviewKeyDown reads it as Tab with Control held. The tab control takes the key and
    /// selects topic-01, the workspace says <c>TabFocused</c> once, no focus change on the way
    /// is a grid or a cell in one, and the keys end in topic-01's content: not on the tab
    /// control or a tab header, and in no base surface. The base keeps topic-45. Where in
    /// topic-01's content the keys end goes to the test output, to be pinned once a run has
    /// shown it.</summary>
    [Fact]
    public void TabLanding_ControlTabFromTheBaseFilterSwitchesToTheNote() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        Assert.True(tabs.Surface.QuickFilterForTests.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        Assert.True(
            ReferenceEquals(Keyboard.FocusedElement, tabs.Surface.QuickFilterForTests),
            $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not in the base's quick filter");
        TabControl strip = Assert.Single(Descendants<TabControl>(host.Shell), control => control.Items.Contains(tabs.BaseTab));
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model);
        PressTab(host, tabs.Surface, ModifierKeys.Control);

        string where = Describe(Keyboard.FocusedElement);
        findings.Expect(
            ReferenceEquals(tabs.Group.ActiveTab, tabs.NoteTab) && ReferenceEquals(strip.SelectedItem, tabs.NoteTab),
            $"Control+Tab from the quick filter left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not topic-01");
        findings.Expect(!landing.Changes.Any(change => change.InAGrid), $"on the way to topic-01 a grid or a cell in one took the keys: {landing.PathLine()}");
        findings.Expect(
            Keyboard.FocusedElement is DependencyObject focused
                && !ReferenceEquals(focused, strip)
                && ReferenceEquals(Above<TabControl>(focused), strip)
                && Above<TabItem>(focused) is null
                && Above<BaseSurfaceView>(focused) is null,
            $"after Control+Tab from the quick filter the keys are on {where}, not in topic-01's content");
        findings.Expect(landing.TabFocused == 1, $"Control+Tab from the quick filter said TabFocused {landing.TabFocused} times, not once");
        findings.Expect(tabs.Model.SelectedRow?.FilePath == KeptNote, $"after Control+Tab the base keeps {tabs.Model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        TellTheRun($"Control+Tab from the quick filter: the keys end on {where}{(KeysInAnEditor() ? ", in topic-01's editor" : string.Empty)}; {landing.Line()}");
        findings.AssertNone("Control+Tab from the Bases quick filter did not switch to topic-01 as on head");
    });

    /// <summary>CB-35b round 6, fact 20: Control+Tab from the quick filter of a base that is the
    /// only tab in its group lands on the kept row, first and only, and says nothing. The
    /// workspace's tab control takes the press even with one tab: it calls SetFocus on its only
    /// header, which moves the keys to the first stop in the tab's content
    /// (<c>TabControl.OnKeyDown</c>, <c>TabItem.OnPreviewGotKeyboardFocus</c>). Hold 1's record:
    /// on head the keys reach topic-45 and the grid says <c>GridCellMoved</c>. The reader sits on
    /// topic-45, the keys are in the quick filter, and the surface's own PreviewKeyDown reads
    /// one Tab press with Control alone. The keys reach topic-45's cell first and only, the grid
    /// says no move, no tab is announced, and the base keeps topic-45.</summary>
    [Fact]
    public void TabLanding_ControlTabFromTheOnlyTabsFilterLandsOnTheKeptRow() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
        Assert.True(
            group.Tabs.Count == 1 && ReferenceEquals(group.ActiveTab?.Base, model),
            $"premise: the group holds {string.Join(", ", group.Tabs.Select(tab => tab.Path))}, not the base alone");
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReader(host, grid, model);
        TextBox field = surface.QuickFilterForTests;
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        Assert.True(
            ReferenceEquals(Keyboard.FocusedElement, field),
            $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not in the quick filter");
        Assert.False(CurrentIsKeptRow(grid), CurrencyDropPremise);
        Assert.True(Above<TabControl>(field) is not null, "premise: the base's quick filter is not in the workspace's tab control");
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model);
        PressTab(host, surface, ModifierKeys.Control);

        landing.ExpectFirstAndOnly(findings, "Control+Tab from the only tab's quick filter", tabFocused: 0);
        TellTheRun($"Control+Tab from the only tab's quick filter: the keys end on {Describe(Keyboard.FocusedElement)}; {landing.Line()}");
        findings.AssertNone("Control+Tab from the quick filter of the only tab did not land on the reader's row first and only");
    });

    /// <summary>CB-35b round 6, fact 21: plain Shift+Tab from the Bases dock's quick filter
    /// never puts the keys in the grid, says nothing, and leaves the kept row as it was. The
    /// reader sits on topic-45 in the dock's grid, the keys are in the dock's quick filter, no
    /// tab control stands above it, and the surface's own PreviewKeyDown reads one Tab press
    /// with Shift alone. No focus change is a grid or a cell in one, the grid says nothing and
    /// no tab is announced, the base keeps topic-45, and the grid's current row is the one it
    /// had before the press (WPF's grid drops its current cell as the keys leave it, #2158, so
    /// the fact compares the two). Where the keys end goes to the test output only: hold 1's
    /// record has them on the base's Refresh button, and a toolbar change may move it.</summary>
    [Fact]
    public void TabLanding_ShiftTabFromTheDockFilterNeverEntersTheGrid() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView dock, BaseDocumentViewModel model) = OpenTheDockedBase(host);
        AccessibleDataGrid grid = dock.GridForTests;
        SeatTheReader(host, grid, model);
        TextBox field = dock.QuickFilterForTests;
        Assert.True(field.Focus(), "premise: the dock's quick filter refused the keys");
        host.Settle();
        Assert.True(
            ReferenceEquals(Keyboard.FocusedElement, field),
            $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not in the dock's quick filter");
        Assert.True(Above<TabControl>(field) is null, "premise: a tab control stands above the dock's quick filter");
        object? currentBefore = grid.Grid.CurrentCell.Item;
        string currentBeforeText = CurrentAt(grid);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, dock, model);
        PressTab(host, dock, ModifierKeys.Shift);

        findings.Expect(!landing.Changes.Any(change => change.InAGrid), $"Shift+Tab from the dock's quick filter put the keys in a grid: {landing.PathLine()}");
        findings.Expect(landing.Said.Count == 0, $"after Shift+Tab from the dock's quick filter the grid said: {string.Join(" | ", landing.Said)}");
        findings.Expect(landing.TabFocused == 0, $"Shift+Tab from the dock's quick filter said TabFocused {landing.TabFocused} times");
        findings.Expect(model.SelectedRow?.FilePath == KeptNote, $"after Shift+Tab the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
        findings.Expect(
            ReferenceEquals(grid.Grid.CurrentCell.Item, currentBefore),
            $"Shift+Tab moved the grid's current row from {currentBeforeText} to {CurrentAt(grid)}");
        TellTheRun($"Shift+Tab from the dock's quick filter: the keys end on {Describe(Keyboard.FocusedElement)}; the grid's current row was {currentBeforeText}, is {CurrentAt(grid)}; {landing.Line()}");
        findings.AssertNone("Shift+Tab from the Bases dock's quick filter entered the grid or moved the reader's row");
    });

    /// <summary>CB-35b, the lead's R2, the press, and ruling (f): a Tab landing on the kept row's
    /// cell itself says nothing, and a key pressed after it moves as it does on head. The reader
    /// sits on topic-00, the first row, so it is the row the base keeps: Tab from the base's quick
    /// filter lands on the first realized cell, which is the kept row's cell itself. WPF's grid
    /// dropped its current cell when the keys went to the quick filter (#2158), so on head that
    /// landing puts the current cell back and the grid says a cell move; record P puts the grid's
    /// current cell there first, silently, and stays set. Down follows through WPF's input
    /// pipeline with nothing settled between the presses, so the Tab's own clear, a post at Input
    /// priority, has not run. The grid says nothing on the Tab, read before the Down, and the keys
    /// end on topic-01. The lead's route began at the tab header; under (c'') Tab from the header
    /// lands on the grid's summary, from which Down reaches no cell, so the fact takes the quick
    /// filter's Tab onto the kept row.</summary>
    [Fact]
    public void TabLanding_ADownAfterATabOntoTheKeptRowMovesOn() => Sta(() =>
    {
        const string kept = "topic-00.md";
        const string next = "topic-01.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReaderOn(host, grid, model, kept);
        Assert.True(surface.QuickFilterForTests.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        Assert.False(CurrentIs(grid, kept), CurrencyDropPremise);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model, kept);

        PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
        Assert.True(KeysOnRow(grid, kept), $"premise: Tab from the quick filter left the keys on {KeysAt(grid)}, not on the kept row, {kept}: {landing.PathLine()}");
        string saidOnTheTab = landing.Said.Count == 0 ? "nothing" : string.Join(" | ", landing.Said);
        PressThroughTheWindow(host, Key.Down, ModifierKeys.None);
        host.Settle();
        host.Settle();

        TellTheRun($"Tab from the quick filter onto {kept}, then Down: on the Tab the grid said {saidOnTheTab}; {landing.Line()}");
        findings.Expect(saidOnTheTab == "nothing", $"Tab from the quick filter onto {kept}'s cell: the grid said {saidOnTheTab}, not nothing");
        findings.Expect(KeysOnRow(grid, next), $"Down after the Tab landing left the keys on {KeysAt(grid)}, not on {next}: {landing.PathLine()}");
        findings.AssertNone("A Tab onto the kept row was not silent, or a Down after it did not move on");
    });

    /// <summary>CB-35b, the lead's R2, the click: a click after a Tab landing that record P left
    /// alone lands where it clicks. The reader sits on topic-45. Head's order from the base's
    /// tab header is the tab's close button, then the grid's summary, head's first stop of the
    /// tab's content (<see cref="HeadsBaseTabOrder"/>, pinned by hold C). One Tab from the header,
    /// settled, puts the keys on the close button (a premise). Tab from the close button lands
    /// on the summary, which P leaves alone; a click on topic-47's cell follows with nothing
    /// settled between, so the Tab's own clear has not run. The Tab leaves the keys on the
    /// summary, and the keys end on topic-47, the grid's current row with them, and the base
    /// keeps topic-47 selected, as a click does. The reader scrolls topic-47 into view before the
    /// Tabs (<see cref="CellInView"/>).</summary>
    [Fact]
    public void TabLanding_AClickAfterATabLandsWhereItClicks() => Sta(() =>
    {
        const string clicked = "topic-47.md";
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host);
        AccessibleDataGrid grid = surface.GridForTests;
        SeatTheReader(host, grid, model);
        DataGridCell cell = CellInView(host, grid, clicked);
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");
        Assert.True(HeaderOf(host, tab).Focus(), "premise: the base's tab header refused the keys");
        host.Settle();
        PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
        host.Settle();
        Assert.True(
            StopName(Keyboard.FocusedElement) == HeadsBaseTabOrder[1],
            $"premise: Tab from the base's tab header left the keys on {StopName(Keyboard.FocusedElement)}, not on {HeadsBaseTabOrder[1]}, head's next stop");
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model, clicked);

        PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
        string afterTheTab = Describe(Keyboard.FocusedElement);
        Click(cell);
        host.Settle();
        host.Settle();

        TellTheRun($"Tab from the tab's close button, then a click on {clicked}'s cell: the Tab left the keys on {afterTheTab}; {landing.Line()}");
        findings.Expect(afterTheTab == "TextBlock(BaseTabGridSummary)", $"Tab from the tab's close button left the keys on {afterTheTab}, not on the grid's summary, head's first stop of the tab's content");
        findings.Expect(KeysOnRow(grid, clicked), $"after the click the keys are on {KeysAt(grid)}, not on {clicked}'s row: {landing.PathLine()}");
        findings.Expect(CurrentIs(grid, clicked), $"after the click the grid's current row is {CurrentAt(grid)}, not {clicked}");
        findings.Expect(model.SelectedRow?.FilePath == clicked, $"after the click the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {clicked}");
        findings.AssertNone("A click after a Tab landing did not land where it clicked");
    });

    /// <summary>CB-35b, the lead's R3, with the red team's R2-4 and the lead's fix (b) for R2-1:
    /// record P hands a Tab landing to the kept row's cell in the reader's column, not to just
    /// any cell of the kept row, nor to the first column. A three-column view of three topics
    /// (<see cref="ThreeColumnFixture"/>), so every row is realized and the kept row, topic-02, is
    /// the last. The reader sits on topic-02 in the second column, reached from its first cell by
    /// Right. Shift+Tab into the base from the region after it enters the content on its last
    /// stop, topic-02's cell in the third column; the presses start on the status bar and go back
    /// through the stops between it and the base. WPF's grid dropped its current cell as the keys
    /// left it (#2158), and the base's document keeps the reader's column (fix (C)). Shift+Tab
    /// is pressed until the keys enter the surface, at most 60 times. The keys reach topic-02's
    /// cell in the second column first and only, and the grid says no move. The order the keys
    /// took goes to the test output.</summary>
    [Fact]
    public void TabLanding_ShiftTabOntoTheKeptRowLandsInTheReadersColumn() => Sta(() =>
    {
        const string kept = "topic-02.md";
        using var host = new ShownShell(ThreeColumnFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host, rows: 3);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReaderOn(host, grid, model, kept);
        DataGridColumn readers = MoveTheReaderRight(host, grid, model, kept);
        Assert.True(host.Land(ShellRegionKind.StatusBar), "premise: the status bar refused the keys");
        host.Settle();
        Assert.False(surface.IsKeyboardFocusWithin, $"premise: the keys stayed in the base, on {Describe(Keyboard.FocusedElement)}, after the status bar took them");
        Assert.False(CurrentIs(grid, kept), CurrencyDropPremiseFrom("on the status bar"));
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model, kept);

        int presses = 0;
        while (!surface.IsKeyboardFocusWithin && presses < 60)
        {
            PressThroughTheWindow(host, Key.Tab, ModifierKeys.Shift);
            host.Settle();
            presses++;
        }

        host.Settle();
        TellTheRun($"Shift+Tab into the three-column base, the reader in {readers.Header}, {presses} presses from the status bar: {landing.Line()}");
        Assert.True(surface.IsKeyboardFocusWithin, $"premise: {presses} presses of Shift+Tab from the status bar never entered the base: {landing.PathLine()}");
        landing.ExpectFirstAndOnly(findings, $"Shift+Tab into the base ({presses} presses from the status bar)", tabFocused: 0);
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && ReferenceEquals(column, readers),
            $"the keys ended on {Describe(Keyboard.FocusedElement)}, not in the reader's column, {readers.Header}");
        findings.AssertNone("Shift+Tab onto the kept row did not land in the reader's column");
    });

    /// <summary>CB-35b, the red team's R2-1 and R3-1 and the lead's fix (C): a switch back to a
    /// base by Control+Tab or Control+Shift+Tab lands in the reader's own column. A three-column
    /// view of three topics (<see cref="ThreeColumnFixture"/>), so every row is realized and
    /// nothing recycles, with topic-01's tab beside the base. The reader sits on topic-01's cell
    /// in the second column, reached from its first cell by Right. Show Next Tab's chord goes to
    /// topic-01, and the chord under test comes back (two tabs, so both go there). While topic-01
    /// is shown the base's surface shows no base (its model is null), and the return binds the
    /// base again as a new document. WPF's grid dropped its current cell as the keys left it
    /// (#2158); the base's document keeps the reader's column beside its row, so the tab's
    /// hand-off lands on topic-01's cell in that column. The keys reach that cell first and only,
    /// the grid says no row or cell move, the workspace says <c>TabFocused</c> once, and the base
    /// keeps topic-01. On head the return binds the base as a new document and rebuilds the
    /// grid's containers, WPF's landing goes to the first realized row's first cell, topic-00's,
    /// and the grid says a move. The order the keys took goes to the test output.</summary>
    [Theory]
    [InlineData("Control+Tab")]
    [InlineData("Control+Shift+Tab")]
    public void TabLanding_ControlTabBackToTheBaseLandsInTheReadersColumn(string chord) => Sta(() =>
    {
        const string kept = "topic-01.md";
        using var host = new ShownShell(ThreeColumnFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host, rows: 3, kept: kept);
        AccessibleDataGrid grid = tabs.Grid;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: the view shows {grid.Grid.Columns.Count} columns, not 3");
        DataGridColumn readers = MoveTheReaderRight(host, grid, tabs.Model, kept);
        int readersIndex = grid.Grid.Columns.IndexOf(readers);
        PressThroughTheWindow(host, Key.OemCloseBrackets, ModifierKeys.Control | ModifierKeys.Shift);
        host.Settle();
        host.Settle();
        Assert.True(ReferenceEquals(tabs.Group.ActiveTab, tabs.NoteTab), $"premise: Show Next Tab's chord left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not topic-01");
        Assert.True(KeysInAnEditor(), $"premise: in topic-01's tab the keys are on {Describe(Keyboard.FocusedElement)}, not in its editor");
        Assert.True(tabs.Model.SelectedRow?.FilePath == kept, $"premise: in topic-01's tab the base keeps {tabs.Model.SelectedRow?.FilePath ?? "no row"} selected, not {kept}");
        Assert.True(tabs.Surface.Model is null, $"premise: in topic-01's tab the base's surface still shows {tabs.Surface.Model?.Path ?? "a base"}, so the return would not bind the base as a new document");
        Assert.False(CurrentIs(grid, kept), CurrencyDropPremiseFrom("in topic-01's editor"));
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model, kept);

        PressThroughTheWindow(host, Key.Tab, ChordModifiers(chord));
        host.Settle();
        host.Settle();

        bool switched = ReferenceEquals(tabs.Group.ActiveTab, tabs.BaseTab);
        findings.Expect(switched, $"{chord} from topic-01's editor left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not the base: the editor or the window kept the key");
        if (switched)
        {
            ExpectTheBaseBack(host, tabs, chord);
            landing.ExpectFirstAndOnly(findings, $"{chord} back to the base", tabFocused: 1);
            findings.Expect(
                Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == readersIndex,
                $"{chord} back to the base: the keys ended on {Describe(Keyboard.FocusedElement)}, not in the reader's column, {readers.Header}");
        }

        TellTheRun($"{chord} back to the base, the reader in {readers.Header}: {landing.Line()}");
        findings.AssertNone($"{chord} back to the base did not land on the reader's cell in the reader's column, first and only and silently");
    });

    /// <summary>CB-35b, the red team's R3-1 and the lead's fix (C): a three-column base keeps the
    /// reader's column across a round trip to another base in the same group and back. One
    /// surface shows both tabs, so each switch binds the other base as a new document, and each
    /// base's document keeps the reader's column beside its row, so neither switch carries the
    /// column of the base it leaves. Two three-column views of the same three topics
    /// (<see cref="ThreeColumnFixture"/>), so every row is realized, and the group's only two
    /// tabs. Other.base keeps topic-02, in the first column. Notes.base keeps topic-01, and the
    /// reader is on its cell in the second column, reached by Right. Control+Tab from Notes.base's
    /// quick filter goes to Other.base (a grid cell keeps Control+Tab, fact 17), and the keys land
    /// on topic-02's cell in the first column, Other.base's own (the red team's R4-2: a record kept
    /// on the surface, never dropped, would carry Notes.base's second column there);
    /// Control+Tab from Other.base's quick filter comes back. The keys reach topic-01's cell in
    /// the second column first and only, the grid says no move, the workspace says
    /// <c>TabFocused</c> once, and Other.base keeps topic-02. Where the grid kept one record of
    /// the column for every document it showed, each base's first bind dropped it, and the
    /// return landed in the first column. The order the keys took goes to the test
    /// output.</summary>
    [Fact]
    public void TabLanding_ARoundTripToAnotherBaseKeepsTheReadersColumn() => Sta(() =>
    {
        const string kept = "topic-01.md";
        const string otherKept = "topic-02.md";
        using var host = new ShownShell(ThreeColumnFixture(withOther: true));
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel notes) = OpenTheBase(host, rows: 3);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: Notes.base shows {grid.Grid.Columns.Count} columns, not 3");
        WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
        WorkspaceTabViewModel notesTab = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");

        host.Workspace.OpenPath("Other.base", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel otherTab = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active after Other.base opened");
        BaseDocumentViewModel other = Assert.IsType<BaseDocumentViewModel>(otherTab.Base);
        Assert.False(ReferenceEquals(other, notes), "premise: Other.base opened on Notes.base's document");
        Assert.True(group.Tabs.Count == 2, $"premise: the group holds {string.Join(", ", group.Tabs.Select(tab => tab.Path))}, not Notes.base and Other.base alone");
        SettleUntil(
            host,
            () => ReferenceEquals(surface.Model, other) && other.State == BaseLoadState.Ready && grid.Grid.Items.Count == 3,
            "premise: Other.base never showed its 3 rows in the same surface");
        DrainTheBase(host, other);
        SeatTheReaderOn(host, grid, other, otherKept);
        Assert.True(
            ReferenceEquals(grid.Grid.CurrentCell.Column, grid.Grid.Columns[0]),
            $"premise: the reader's cell in Other.base is in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}, not in its first column");

        host.Workspace.PreviousTabCommand.Execute(null);
        host.Settle();
        host.Settle();
        Assert.True(
            ReferenceEquals(group.ActiveTab, notesTab) && ReferenceEquals(surface.Model, notes),
            "premise: Show Previous Tab did not bring Notes.base back in the same surface");
        DrainTheBase(host, notes);
        SeatTheReaderOn(host, grid, notes, kept);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, notes, kept));

        var findings = new Findings();
        Assert.True(surface.QuickFilterForTests.Focus(), "premise: Notes.base's quick filter refused the keys");
        host.Settle();
        PressThroughTheWindow(host, Key.Tab, ModifierKeys.Control);
        host.Settle();
        host.Settle();
        Assert.True(
            ReferenceEquals(group.ActiveTab, otherTab) && ReferenceEquals(surface.Model, other),
            $"premise: Control+Tab from Notes.base's quick filter left {group.ActiveTab?.Path ?? "no tab"} active, not Other.base in the same surface");
        Assert.True(KeysOnRow(grid, otherKept), $"premise: after Control+Tab to Other.base the keys are on {KeysAt(grid)}, not on {otherKept}'s row");
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var othersColumn } && grid.Grid.Columns.IndexOf(othersColumn) == 0,
            $"Control+Tab to Other.base: the keys are on {Describe(Keyboard.FocusedElement)}, not in Other.base's own column, the first");

        Assert.True(surface.QuickFilterForTests.Focus(), "premise: Other.base's quick filter refused the keys");
        host.Settle();
        Assert.False(CurrentIs(grid, otherKept), CurrencyDropPremise);
        Assert.True(notes.SelectedRow?.FilePath == kept, $"premise: in Other.base's tab Notes.base keeps {notes.SelectedRow?.FilePath ?? "no row"} selected, not {kept}");
        using var landing = new KeptRowLanding(host, surface, notes, kept);

        PressThroughTheWindow(host, Key.Tab, ModifierKeys.Control);
        host.Settle();
        host.Settle();

        Assert.True(
            ReferenceEquals(group.ActiveTab, notesTab) && ReferenceEquals(surface.Model, notes),
            $"premise: Control+Tab from Other.base's quick filter left {group.ActiveTab?.Path ?? "no tab"} active, not Notes.base in the same surface");
        landing.ExpectFirstAndOnly(findings, "Control+Tab back to Notes.base", tabFocused: 1);
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == readersIndex,
            $"Control+Tab back to Notes.base: the keys ended on {Describe(Keyboard.FocusedElement)}, not in the reader's column, the second");
        findings.Expect(other.SelectedRow?.FilePath == otherKept, $"after the round trip Other.base keeps {other.SelectedRow?.FilePath ?? "no row"} selected, not {otherKept}");
        TellTheRun($"the round trip to Other.base and back, the reader in the second column: {landing.Line()}");
        findings.AssertNone("A round trip to another base and back did not land on the reader's cell in the reader's column, first and only and silently");
    });

    /// <summary>CB-35b, the red team's round 4 (MDC in the shell): the chord from one base's kept
    /// cell to another base in the same group lands in the other base's own column, not in the
    /// column the reader leaves. One surface shows both tabs, so the chord binds Other.base as a
    /// new document while the grid still has a current cell, in Notes.base's second column. The
    /// grid's first bind of Other.base restores its kept row in the column its own record names
    /// (fix (C) with D1), not at the index of the column the grid had. Two three-column views of
    /// the same three topics (<see cref="ThreeColumnFixture"/>) and the group's only two tabs.
    /// Other.base keeps topic-02, in the first column. Notes.base keeps topic-01, and the reader
    /// is on its cell in the second column, reached by Right. The chord, from that cell, puts the
    /// keys on topic-02's cell in the first column first and only, with the grid's current cell
    /// there; the grid says no move, the workspace says <c>TabFocused</c> once, and Notes.base
    /// keeps topic-01. A bind that carried the column by its index restored topic-02 in the
    /// second column, recorded it as Other.base's, and the landing followed it. The order the
    /// keys took goes to the test output.</summary>
    [Fact]
    public void TabLanding_TheChordToAnotherBaseLandsInThatBasesOwnColumn() => Sta(() =>
    {
        const string kept = "topic-01.md";
        const string otherKept = "topic-02.md";
        using var host = new ShownShell(ThreeColumnFixture(withOther: true));
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel notes) = OpenTheBase(host, rows: 3);
        AccessibleDataGrid grid = surface.GridForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: Notes.base shows {grid.Grid.Columns.Count} columns, not 3");
        WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
        WorkspaceTabViewModel notesTab = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active");

        host.Workspace.OpenPath("Other.base", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel otherTab = group.ActiveTab ?? throw new InvalidOperationException("premise: no tab is active after Other.base opened");
        BaseDocumentViewModel other = Assert.IsType<BaseDocumentViewModel>(otherTab.Base);
        Assert.False(ReferenceEquals(other, notes), "premise: Other.base opened on Notes.base's document");
        Assert.True(group.Tabs.Count == 2, $"premise: the group holds {string.Join(", ", group.Tabs.Select(tab => tab.Path))}, not Notes.base and Other.base alone");
        SettleUntil(
            host,
            () => ReferenceEquals(surface.Model, other) && other.State == BaseLoadState.Ready && grid.Grid.Items.Count == 3,
            "premise: Other.base never showed its 3 rows in the same surface");
        DrainTheBase(host, other);
        SeatTheReaderOn(host, grid, other, otherKept);
        Assert.True(
            ReferenceEquals(grid.Grid.CurrentCell.Column, grid.Grid.Columns[0]),
            $"premise: the reader's cell in Other.base is in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}, not in its first column");

        host.Workspace.PreviousTabCommand.Execute(null);
        host.Settle();
        host.Settle();
        Assert.True(
            ReferenceEquals(group.ActiveTab, notesTab) && ReferenceEquals(surface.Model, notes),
            "premise: Show Previous Tab did not bring Notes.base back in the same surface");
        DrainTheBase(host, notes);
        SeatTheReaderOn(host, grid, notes, kept);
        _ = MoveTheReaderRight(host, grid, notes, kept);

        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, other, otherKept);
        PressThroughTheWindow(host, Key.OemCloseBrackets, ModifierKeys.Control | ModifierKeys.Shift);
        host.Settle();
        host.Settle();

        Assert.True(
            ReferenceEquals(group.ActiveTab, otherTab) && ReferenceEquals(surface.Model, other),
            $"premise: the chord from Notes.base's kept cell left {group.ActiveTab?.Path ?? "no tab"} active, not Other.base in the same surface");
        landing.ExpectFirstAndOnly(findings, "the chord to Other.base", tabFocused: 1);
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == 0,
            $"the chord to Other.base: the keys ended on {Describe(Keyboard.FocusedElement)}, not in Other.base's own column, the first");
        findings.Expect(
            ReferenceEquals(grid.Grid.CurrentCell.Column, grid.Grid.Columns[0]),
            $"the chord to Other.base: the grid's current cell is in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}, not in Other.base's own column, the first");
        findings.Expect(notes.SelectedRow?.FilePath == kept, $"after the chord Notes.base keeps {notes.SelectedRow?.FilePath ?? "no row"} selected, not {kept}");
        TellTheRun($"the chord to Other.base, the reader in Notes.base's second column: {landing.Line()}");
        findings.AssertNone("The chord to another base did not land on its row in its own column, first and only and silently");
    });

    /// <summary>CB-35b, F-1 (the lead's ruling) with the red team's R3-3: the surface's own
    /// landing on the kept row (<c>BaseSurfaceView.LandInSurface</c>) lands in the reader's
    /// column. That landing serves F6's ring and every editor-pane landing, Escape from the quick
    /// filter, and the region guard's landing. WPF's grid drops its current cell as the keys leave
    /// it (#2158), so the landing's cell was in the first column. A three-column view of three
    /// topics (<see cref="ThreeColumnFixture"/>); the reader sits on topic-01's cell in the second
    /// column, reached by Right. Two routes. F6 out and back: with the ring's host attached as
    /// the window attaches it, F6 takes the keys to the next region, and Shift+F6 brings them
    /// back to the editor region, whose landing is the surface's. Escape from an active filter,
    /// nothing typed: the filter 'topic-01' was active before the reader took the row, the
    /// keys go back to the quick filter, and Escape clears the filter with nothing typed on this
    /// visit (Escape does nothing in an empty field with no filter active, contract 25 C5).
    /// F6's landing is read first and only, with no <c>TabFocused</c>. Escape's is read
    /// at its end, after its own publication, which binds the grid again and puts the
    /// keys back on the restored cell, so the keys enter the base twice. On each route
    /// the keys end on topic-01's cell in the second column, the grid's current cell is
    /// there, and the grid says no move. The order the keys took goes to the test
    /// output.</summary>
    [Theory]
    [InlineData("F6 out and back")]
    [InlineData("Escape from an active filter, nothing typed")]
    public void TabLanding_TheSurfacesLandingOnTheKeptRowLandsInTheReadersColumn(string route) => Sta(() =>
    {
        const string kept = "topic-01.md";
        bool escape = route.StartsWith("Escape", StringComparison.Ordinal);
        using var host = new ShownShell(ThreeColumnFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host, rows: 3);
        AccessibleDataGrid grid = surface.GridForTests;
        TextBox field = surface.QuickFilterForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: the view shows {grid.Grid.Columns.Count} columns, not 3");
        if (escape)
        {
            Assert.True(field.Focus(), "premise: the quick filter refused the keys");
            field.Text = "topic-01";
            SettleUntil(host, () => model.QuickFilterActive && grid.Grid.Items.Count == 1, "premise: the filter 'topic-01' never published its one row");
            DrainTheBase(host, model);
        }

        SeatTheReaderOn(host, grid, model, kept);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, model, kept));
        int published = 0;
        model.ResultPublished += (_, _) => published++;
        if (escape)
        {
            Assert.True(field.Focus(), "premise: the quick filter refused the keys");
            host.Settle();
            Assert.True(model.QuickFilterActive && grid.Grid.Items.Count == 1, "premise: the filter 'topic-01' is no longer active with its one row");
            Assert.False(CurrentIs(grid, kept), CurrencyDropPremise);
        }
        else
        {
            // The ring as the window drives it: the shell sets the workspace by reflection, so
            // the window's WorkspaceReady never attaches the ring's host, and F6 would do nothing
            // (RightPaneStripTests attaches it the same way).
            host.Workspace.ShellRegionHost = host.Shell;
            PressThroughTheWindow(host, Key.F6, ModifierKeys.None);
            host.Settle();
            host.Settle();
            Assert.False(surface.IsKeyboardFocusWithin, $"premise: F6 left the keys in the base, on {Describe(Keyboard.FocusedElement)}");
            Assert.False(CurrentIs(grid, kept), CurrencyDropPremiseFrom($"on {Describe(Keyboard.FocusedElement)}, where F6 took them"));
        }

        var findings = new Findings();
        using var landing = new KeptRowLanding(host, surface, model, kept);
        if (escape)
        {
            int beforeEscape = published;
            Press(field, Key.Escape);
            SettleUntil(
                host,
                () => published > beforeEscape && !model.QuickFilterActive && grid.Grid.Items.Count == 3,
                "Escape's own publication (counted from before Escape) never landed with every row");
            DrainTheBase(host, model);
        }
        else
        {
            PressThroughTheWindow(host, Key.F6, ModifierKeys.Shift);
            host.Settle();
            host.Settle();
        }

        TellTheRun($"{route}, the reader in the second column: {landing.Line()}");
        Assert.True(surface.IsKeyboardFocusWithin, $"premise: {route} never brought the keys back into the base: {landing.PathLine()}");
        if (escape)
        {
            landing.ExpectTheEnd(findings, route, tabFocused: 0);
        }
        else
        {
            landing.ExpectFirstAndOnly(findings, route, tabFocused: 0);
        }

        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == readersIndex,
            $"{route}: the keys ended on {Describe(Keyboard.FocusedElement)}, not in the reader's column, the second");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == readersIndex,
            $"{route}: the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.AssertNone($"The surface's landing on the kept row ({route}) did not land in the reader's column");
    });

    /// <summary>CB-35b, item 1 (the lead's ruling, the red team's fact): each Bases publication
    /// re-seats the grid's current cell on the kept row in the reader's column, not the first. A
    /// three-column view of three topics (<see cref="ThreeColumnFixture"/>); the reader sits on
    /// topic-01's cell in the second column, reached by Right, and goes to the quick filter
    /// (WPF's grid drops its current cell there, #2158). The reader types a filter that keeps
    /// topic-01: after its publication the grid's current cell is topic-01's in the second
    /// column, and the keys stay in the field. Then Escape clears the filter and lands the keys
    /// on topic-01's cell in the second column, read after Escape's own publication. A re-seat in
    /// the first column would make the first column the reader's, and Escape would follow it.
    /// Nothing says a move.</summary>
    [Fact]
    public void BaseFilterKeepsTheReadersColumnAsTheCurrentCell() => Sta(() =>
    {
        const string kept = "topic-01.md";
        using var host = new ShownShell(ThreeColumnFixture());
        WindowActivation.Activate(host.Shell);
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host, rows: 3);
        AccessibleDataGrid grid = surface.GridForTests;
        TextBox field = surface.QuickFilterForTests;
        Assert.True(grid.Grid.Columns.Count == 3, $"premise: the view shows {grid.Grid.Columns.Count} columns, not 3");
        SeatTheReaderOn(host, grid, model, kept);
        int readersIndex = grid.Grid.Columns.IndexOf(MoveTheReaderRight(host, grid, model, kept));
        Assert.True(field.Focus(), "premise: the quick filter refused the keys");
        host.Settle();
        Assert.False(CurrentIs(grid, kept), CurrencyDropPremise);
        var findings = new Findings();
        int published = 0;
        model.ResultPublished += (_, _) => published++;
        List<A11yEvent> said = Tap(grid);

        field.Text = "topic-01";
        SettleUntil(host, () => model.QuickFilterActive && grid.Grid.Items.Count == 1, "premise: the filter 'topic-01' never published its one row");
        DrainTheBase(host, model);
        findings.Expect(CurrentIs(grid, kept), $"after the filter's publication the grid's current row is {CurrentAt(grid)}, not {kept}");
        findings.Expect(
            grid.Grid.CurrentCell.Column is { } filtered && grid.Grid.Columns.IndexOf(filtered) == readersIndex,
            $"after the filter's publication the grid's current column is {grid.Grid.CurrentCell.Column?.Header ?? "none"}, not the reader's, the second");
        findings.Expect(field.IsKeyboardFocusWithin, $"after the filter's publication the keys left the quick filter for {KeysAt(grid)}");

        int beforeEscape = published;
        Press(field, Key.Escape);
        SettleUntil(
            host,
            () => published > beforeEscape && !model.QuickFilterActive && grid.Grid.Items.Count == 3,
            "Escape's own publication (counted from before Escape) never landed with every row");
        DrainTheBase(host, model);
        findings.Expect(KeysOnRow(grid, kept), $"after Escape the keys are on {KeysAt(grid)}, not on {kept}'s row");
        findings.Expect(
            Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == readersIndex,
            $"after Escape the keys are on {Describe(Keyboard.FocusedElement)}, not in the reader's column, the second");
        findings.Expect(model.SelectedRow?.FilePath == kept, $"after Escape the base keeps {model.SelectedRow?.FilePath ?? "no row"} selected, not {kept}");
        findings.Expect(!said.Any(line => line is A11yEvent.GridRowMoved or A11yEvent.GridCellMoved), $"the re-seat or Escape's landing said a move: {string.Join(" | ", said)}");
        findings.AssertNone("A Bases filter with the keys in the quick filter did not keep the reader's column as the grid's current cell, and Escape's landing with it");
    });

    /// <summary>CB-35b, the red team's R2-6: the NotYet arm through the shell. A tab's hand-off
    /// that finds the kept row's cell not yet able to take the keys seats it once it can. The
    /// reader sits on topic-45 and goes to topic-01's tab. While topic-01 is shown, the base's
    /// grid takes a bare Border for its template, so it has no rows presenter and no row can be
    /// realized, as in <c>GridLandingTests.AnUnrealizableCellIsNeverLandedOnTheBareGrid</c>. A
    /// click on the base's tab header hands the keys into the tab's content, onto the grid's
    /// summary; record W hands that landing to topic-45's cell, which cannot take the keys yet
    /// (NotYet), so the summary keeps them and the reader hears the summary first (option (i)).
    /// Then the grid's template comes back, before anything is settled, because the seat the arm
    /// defers is tried once. The fact reads where the keys end, not first and
    /// only: on topic-45's cell, the grid's current row topic-45, no row or cell move said, the
    /// workspace's <c>TabFocused</c> once, and the base still keeping topic-45. Where the tree
    /// counts it, the NotYet arm ran at least once. On head the keys stay on the summary. The
    /// order the keys took goes to the test output.</summary>
    [Fact]
    public void TabLanding_AClickOnTheBaseTabSeatsTheKeptRowOnceItsCellCanBeRealized() => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        NoteAndBase tabs = OpenTheNoteAndTheBase(host);
        GoToTheNote(host, tabs);
        DataGrid grid = tabs.Grid.Grid;
        grid.Template = new ControlTemplate(typeof(DataGrid)) { VisualTree = new FrameworkElementFactory(typeof(Border)) };
        TabItem header = HeaderOf(host, tabs.BaseTab);
        var findings = new Findings();
        using var landing = new KeptRowLanding(host, tabs.Surface, tabs.Model);

        // Nothing is settled before the template comes back: the deferred seat is tried once,
        // at Background priority, after the layout the template's return brings.
        Click(header);
        string atTheClick = Describe(Keyboard.FocusedElement);
        int notYet = landing.NotYet;
        grid.ClearValue(Control.TemplateProperty);
        Assert.True(notYet != 0, $"premise: the click's landing never found {KeptNote}'s cell not yet realized; the keys were on {atTheClick}: {landing.PathLine()}");
        _ = PumpedDispatcher.PumpUntil(() => KeysOnKeptRow(tabs.Grid), TimeSpan.FromSeconds(5));
        host.Settle();
        host.Settle();

        ExpectTheBaseBack(host, tabs, "the click on the base's tab");
        TellTheRun($"the click on the base's tab with the grid's template bare: the keys were on {atTheClick} and the NotYet arm ran {notYet} times (-1: not counted); with the template back: {landing.Line()}");
        landing.ExpectTheEnd(findings, "the click on the base's tab, then the grid's template back", tabFocused: 1);
        findings.AssertNone("A click on the base's tab whose kept cell could not yet be realized did not end on the reader's row");
    });

    // ------------------------------------------------------------------ the Bases helpers

    /// <summary>The red team's N1: each Bases fact reads the landing and the re-seat after WPF
    /// dropped the grid's current cell, so it checks the drop first.</summary>
    private const string CurrencyDropPremise =
        "premise: with the keys in the quick filter the grid's current row is still the reader's. WPF's grid drops "
        + "its current cell as the keys leave it (#2158), and this fact reads the landing and the re-seat after that drop";

    /// <summary>The red team's N1 for a fact whose keys leave the grid for somewhere other than
    /// the quick filter: <paramref name="where"/> names it.</summary>
    private static string CurrencyDropPremiseFrom(string where) =>
        $"premise: with the keys {where} the grid's current row is still the reader's. WPF's grid drops its current "
        + "cell as the keys leave it (#2158), and this fact reads the landing after that drop";

    /// <summary>Sixty topics and a table base over them. With <paramref name="withStatus"/>, the
    /// view also shows <c>status</c>, and the topics 40 to 49 but the kept one carry
    /// <c>status: todo</c> (the M6 stage's cell write). With <paramref name="withOther"/>, a
    /// second base, <c>Other.base</c>, shows the same rows (round 6, fact 10). With
    /// <paramref name="threeColumns"/>, each base also shows the file's folder and extension, so
    /// the reader can sit in a column other than the first (the lead's ruling (i)).</summary>
    private static (string Path, string Text)[] BaseFixture(bool withStatus = false, bool withOther = false, bool threeColumns = false)
    {
        string table = "filters: 'file.ext == \"md\"'\nviews:\n  - type: table\n    name: Main\n    order:\n      - file.name\n"
            + (threeColumns ? "      - file.folder\n      - file.ext\n" : string.Empty);
        (string Path, string Text)[] notes =
        [
            .. Topics(60).Select(note => withStatus && note.Path.StartsWith("topic-4", StringComparison.Ordinal) && note.Path != KeptNote
                ? (note.Path, "---\nstatus: todo\n---\n" + note.Text)
                : note),
            ("Notes.base", table + (withStatus ? "      - note.status\n" : string.Empty)),
        ];
        return withOther ? [.. notes, ("Other.base", table)] : notes;
    }

    /// <summary>CB-35b, Codex round 1: <see cref="BaseFixture"/>'s sixty topics and its base with
    /// three columns, all in the folder Projects, so a rename of the folder moves the base and
    /// every note row's path.</summary>
    private static (string Path, string Text)[] FolderBaseFixture() =>
        [.. BaseFixture(threeColumns: true).Select(file => ("Projects/" + file.Path, file.Text))];

    /// <summary>CB-35b, NVDA route 7D: <see cref="FolderBaseFixture"/>'s sixty topics in the folder
    /// Projects, and its base at the vault's root, over every note, so a rename of the folder
    /// moves every note row's path and not the base's.</summary>
    private static (string Path, string Text)[] FolderRowsFixture() =>
        [.. BaseFixture(threeColumns: true).Select(file => file.Path == "Notes.base" ? file : ("Projects/" + file.Path, file.Text))];

    /// <summary>CB-35b, the red team's round 2 Finding 5: <see cref="FolderRowsFixture"/> with its
    /// base's one view in the list layout.</summary>
    private static (string Path, string Text)[] FolderRowsListFixture() =>
        [.. FolderRowsFixture().Select(file => file.Path == "Notes.base" ? (file.Path, file.Text.Replace("type: table", "type: list", StringComparison.Ordinal)) : file)];

    /// <summary>CB-35b, the lead's R3: three topics and a table base over them with three
    /// columns, the file's name, folder and extension, so every row is realized and the last row
    /// is the last realized one. With <paramref name="withOther"/>, a second base,
    /// <c>Other.base</c>, shows the same rows and columns (the red team's R3-1).</summary>
    private static (string Path, string Text)[] ThreeColumnFixture(bool withOther = false)
    {
        const string table = "filters: 'file.ext == \"md\"'\nviews:\n  - type: table\n    name: Main\n    order:\n      - file.name\n      - file.folder\n      - file.ext\n";
        (string Path, string Text)[] notes = [.. Topics(3), ("Notes.base", table)];
        return withOther ? [.. notes, ("Other.base", table)] : notes;
    }

    /// <summary>The red team's N3: <see cref="Watch"/> reads each stage at the end of the first
    /// operation after which its condition holds, and it is armed after the act. A stage whose
    /// condition holds already when the act returns published inside the act, so its reading
    /// would come at a later operation's end, not its own: that is a premise failure.</summary>
    private static void WatchAfterTheAct(Findings findings, params Stage[] stages)
    {
        foreach (Stage stage in stages.Where(stage => stage.Published()))
        {
            findings.Expect(false, $"premise: {stage.Label} published inside its own act, before the watch was armed, so it is not read at its own operation's end");
        }

        Watch(findings, stages);
    }

    private static (BaseSurfaceView Surface, BaseDocumentViewModel Model) OpenTheBase(ShownShell host, int rows = 60, string basePath = "Notes.base")
    {
        host.Workspace.OpenPath(basePath);
        host.Settle();
        BaseSurfaceView surface = Descendants<BaseSurfaceView>(host.Shell).Single(view => view.IsVisible);
        BaseDocumentViewModel model = Assert.IsType<BaseDocumentViewModel>(surface.Model);
        SettleUntil(host, () => model.State == BaseLoadState.Ready && surface.GridForTests.Grid.Items.Count == rows, $"premise: the base never showed its {rows} rows");
        DrainTheBase(host, model);
        return (surface, model);
    }

    /// <summary>Notes.base docked to the sidebar: the Bases dock (<c>BasesDockSurface</c>) shows
    /// its 60 rows and its work has drained.</summary>
    private static (BaseSurfaceView Surface, BaseDocumentViewModel Model) OpenTheDockedBase(ShownShell host, string basePath = "Notes.base")
    {
        host.Workspace.DockBaseFileToSidebar(basePath, "Notes");
        host.Settle();
        BaseSurfaceView dock = host.Shell.BasesDockSurface;
        BaseDocumentViewModel model = Assert.IsType<BaseDocumentViewModel>(host.Workspace.BasesDockDocument);
        SettleUntil(
            host,
            () => dock.IsVisible && ReferenceEquals(dock.Model, model) && model.State == BaseLoadState.Ready && dock.GridForTests.Grid.Items.Count == 60,
            "premise: the Bases dock never showed its 60 rows");
        DrainTheBase(host, model);
        return (dock, model);
    }

    private static void DrainTheBase(ShownShell host, BaseDocumentViewModel model)
    {
        PumpedDispatcher.PumpUntilDrained(model.WhenAllWorkDrained());
        host.Settle();
        host.Settle();
    }

    /// <summary>Whether the vault's volume holds one file under two spellings, probed as
    /// <c>CanonicalIdentityTests</c> probes it: Probe.md written, probe.md looked for, Probe.md
    /// deleted. The shell has no watcher, so the probe reaches nothing in Slate.</summary>
    private static bool VolumeAliasesSpellings(ShownShell host)
    {
        string probe = Path.Combine(host.Root, "Probe.md");
        File.WriteAllText(probe, "p");
        bool aliasing = File.Exists(Path.Combine(host.Root, "probe.md"));
        File.Delete(probe);
        return aliasing;
    }

    /// <summary>The reader's route to the kept row: the grid's own row landing, which a reader's
    /// arrow takes, makes it the current row and so the base's selected row.</summary>
    private static void SeatTheReader(ShownShell host, AccessibleDataGrid grid, BaseDocumentViewModel model)
    {
        Assert.True(grid.FocusRow(row => IsKept(row)), $"premise: the grid holds no row of {KeptNote}");
        host.Settle();
        host.Settle();
        Assert.True(KeysOnKeptRow(grid), $"premise: the reader's route left the keys on {KeysAt(grid)}");
        Assert.Equal(KeptNote, model.SelectedRow?.FilePath);
    }

    private static bool IsKept(object? row) => row is BaseGridRowViewModel { Row.FilePath: KeptNote };

    private static bool KeysOnKeptRow(AccessibleDataGrid grid) =>
        Keyboard.FocusedElement is DataGridCell { DataContext: var row } cell && IsKept(row) && grid.Grid.IsAncestorOf(cell);

    private static bool CurrentIsKeptRow(AccessibleDataGrid grid) => IsKept(grid.Grid.CurrentCell.Item);

    private static string KeysAt(AccessibleDataGrid grid) =>
        Keyboard.FocusedElement is DataGridCell { DataContext: { } row } && grid.Grid.Items.IndexOf(row) is int index and >= 0
            ? $"row {index} ({(row as BaseGridRowViewModel)?.Row.FilePath})"
            : Keyboard.FocusedElement?.GetType().Name ?? "nothing";

    private static string CurrentAt(AccessibleDataGrid grid) =>
        grid.Grid.CurrentCell.Item is { } item && grid.Grid.Items.IndexOf(item) is int index and >= 0
            ? $"row {index} ({(item as BaseGridRowViewModel)?.Row.FilePath})"
            : "none";

    /// <summary>The indexes of the rows the grid's viewport shows now, in order: each realized
    /// row whose container lies at least in part inside the scroll content presenter that holds
    /// the rows. A row the panel keeps realized outside the viewport does not count.</summary>
    private static int[] RowsInView(AccessibleDataGrid grid)
    {
        ScrollContentPresenter? viewport = Descendants<ScrollContentPresenter>(grid.Grid)
            .FirstOrDefault(presenter => Descendants<DataGridRow>(presenter).Any());
        if (viewport is null)
        {
            return [];
        }

        return
        [
            .. Descendants<DataGridRow>(viewport)
                .Where(row => row.IsVisible && grid.Grid.ItemContainerGenerator.IndexFromContainer(row) >= 0)
                .Where(row =>
                {
                    Rect bounds = row.TransformToAncestor(viewport).TransformBounds(new Rect(row.RenderSize));
                    return bounds.Bottom > 0.5 && bounds.Top < viewport.ActualHeight - 0.5;
                })
                .Select(row => grid.Grid.ItemContainerGenerator.IndexFromContainer(row))
                .Order(),
        ];
    }

    /// <summary>The reader's route to a row they mean to click: the grid scrolls
    /// <paramref name="path"/>'s row into view, as a reader scrolls to a row before clicking it,
    /// and the row's visible cell is returned. The keys, the grid's current cell and the base's
    /// selected row stay where they were. Without the scroll a row past the viewport has a
    /// container only by chance of the desktop: a 1200 by 800 window at scale 1 (the home
    /// runner's 1920 by 1080 screen) ends the viewport on topic-45's bottom edge, and topic-47,
    /// two rows on, has none, while the 1024 by 768 hosted screen's shorter window realizes
    /// it.</summary>
    private static DataGridCell CellInView(ShownShell host, AccessibleDataGrid grid, string path)
    {
        object item = grid.Grid.Items.Cast<object>().Single(row => row is BaseGridRowViewModel { Row.FilePath: var file } && file == path);
        grid.Grid.ScrollIntoView(item);
        host.Settle();
        host.Settle();
        int index = grid.Grid.Items.IndexOf(item);
        int[] shown = RowsInView(grid);
        Assert.True(
            shown.Contains(index),
            $"premise: after the scroll {path}'s row, row {index}, is not in view; the viewport shows rows {(shown.Length == 0 ? "none" : $"{shown[0]} to {shown[^1]}")}");
        return Assert.Single(
            Descendants<DataGridCell>(Assert.IsType<DataGridRow>(grid.Grid.ItemContainerGenerator.ContainerFromItem(item))),
            candidate => candidate.IsVisible);
    }

    /// <summary>A key through WPF's input pipeline, down then up, to the element holding the
    /// keys, with exactly <paramref name="modifiers"/> held in the thread's key state, so the
    /// grid and the window's key bindings read it as they read a reader's key.</summary>
    private static void PressThroughTheWindow(ShownShell host, Key key, ModifierKeys modifiers) =>
        CommandPaletteTests.ThreadModifiers.Hold(modifiers, () =>
        {
            foreach (RoutedEvent direction in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
            {
                InputManager.Current.ProcessInput(
                    new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(host.Shell)!, Environment.TickCount, key)
                    {
                        RoutedEvent = direction,
                    });
            }
        });

    /// <summary>An element as the facts' failure text and <see cref="KeptRowLanding"/> name it:
    /// a cell by its row and column, a tab header by its tab's title, else by its type and its
    /// automation id.</summary>
    private static string Describe(object? element) => element switch
    {
        null => "nothing",
        DataGridCell cell => $"DataGridCell({(cell.DataContext as BaseGridRowViewModel)?.FileName ?? "no row"}, {cell.Column?.Header ?? "no column"})",
        TabItem tab => $"TabItem({(tab.Header as WorkspaceTabViewModel)?.Title ?? tab.Header?.ToString() ?? "no header"})",
        FrameworkElement named when AutomationProperties.GetAutomationId(named) is { Length: > 0 } id => $"{named.GetType().Name}({id})",
        _ => element.GetType().Name,
    };

    // ------------------------------------------------------------------ the tab landing's helpers (round 6)

    /// <summary>The row Other.base keeps selected in round 6's fact 10.</summary>
    private const string OtherKept = "topic-12.md";

    /// <summary>The order guard's pin for a base tab (<see cref="TabLanding_TheTabOrderIsHeads"/>):
    /// head's order of stops, Tab from the tab's header until the keys leave the tab control, as
    /// <see cref="WalkTheStops"/> names them. Captured on 2026-12-14 by hold C on head-c (head-f
    /// with M3-A's Grids.cs), from the guard's test output, in two runs that agreed; in both, the
    /// backward walk from the last stop was this order reversed.</summary>
    private static readonly string[] HeadsBaseTabOrder =
    [
        "TabItem(Notes)",
        "Button('Close Notes')",
        "TextBlock(BaseTabGridSummary)",
        "Button(BaseRefresh)",
        "TextBox(BaseQuickFilter)",
        "cells of BaseTabGrid",
        "TextBlock(PanelOutlineNotice)"
    ];

    /// <summary>The order guard's pin for the window's cycle with the Bases dock shown: head's
    /// order of stops, Tab from the window's first stop until the keys are back on it, so the
    /// first and the last entry are both that stop. Captured on 2026-12-14 by hold C on head-c
    /// (head-f with M3-A's Grids.cs), from the guard's test output, in two runs that
    /// agreed. Since #2165 the guard holds the window's cycle to this capture by its structure
    /// (<see cref="AssertTheWindowsCycle"/>), not entry for entry.</summary>
    private static readonly string[] HeadsWindowCycleWithTheDock =
    [
        "TextBlock(BasesDockGridSummary)",
        "Button(SidebarNewNote)",
        "Button(SidebarSortAndGroup)",
        "Button(SidebarCollapseAll)",
        "Button(SidebarExpandLoaded)",
        "Button(SidebarRefresh)",
        "Button(SidebarSettingsRetry)",
        "TextBox(SidebarFilter)",
        "Button(SidebarFilterClear)",
        "LandingTreeView(SidebarTagTree)",
        "ToggleButton",
        "LandingTreeView(FilesTree)",
        "Button(EmptyPaneQuickOpen)",
        "Button(EmptyPaneNewFromTemplate)",
        "Button(EmptyPaneSearchVault)",
        "Button(BaseRefresh)",
        "TextBox(BaseQuickFilter)",
        "cells of BasesDockGrid",
        "ListBoxItem('Outline')",
        "Button(RightPaneMorePanels)",
        "TextBlock(BasesDockGridSummary)"
    ];

    /// <summary>The order guard's pin for the window's cycle backward with the Bases dock shown
    /// (the lead's ruling (i)): head's order of stops, Shift+Tab from the window's first stop
    /// until the keys are back on it. Shift+Tab enters the dock from ListBoxItem('Outline'), on
    /// its grid's cells. Captured on 2026-12-14 by hold C on head-c (head-f with M3-A's
    /// Grids.cs), from the guard's test output, in two runs that agreed; it is the forward cycle
    /// reversed.</summary>
    private static readonly string[] HeadsWindowCycleBackwardWithTheDock =
    [
        "TextBlock(BasesDockGridSummary)",
        "Button(RightPaneMorePanels)",
        "ListBoxItem('Outline')",
        "cells of BasesDockGrid",
        "TextBox(BaseQuickFilter)",
        "Button(BaseRefresh)",
        "Button(EmptyPaneSearchVault)",
        "Button(EmptyPaneNewFromTemplate)",
        "Button(EmptyPaneQuickOpen)",
        "LandingTreeView(FilesTree)",
        "ToggleButton",
        "LandingTreeView(SidebarTagTree)",
        "Button(SidebarFilterClear)",
        "TextBox(SidebarFilter)",
        "Button(SidebarSettingsRetry)",
        "Button(SidebarRefresh)",
        "Button(SidebarExpandLoaded)",
        "Button(SidebarCollapseAll)",
        "Button(SidebarSortAndGroup)",
        "Button(SidebarNewNote)",
        "TextBlock(BasesDockGridSummary)"
    ];

    /// <summary>A stop as the order guard names it: a cell by its grid's automation id, so the
    /// cells of one grid read alike; a tab header by its tab's title; an element with no
    /// automation id but an automation name by its type and that name; else as
    /// <see cref="Describe"/> names it, by its type and automation id, or its type
    /// alone.</summary>
    private static string StopName(object? element) => element switch
    {
        DataGridCell cell => $"cells of {(Above<DataGrid>(cell) is { } grid ? AutomationProperties.GetAutomationId(grid) : "no grid")}",
        TabItem => Describe(element),
        FrameworkElement named when AutomationProperties.GetAutomationId(named) is not { Length: > 0 }
            && AutomationProperties.GetName(named) is { Length: > 0 } name => $"{named.GetType().Name}('{name}')",
        _ => Describe(element),
    };

    /// <summary>The order guard's walk: from <paramref name="start"/>, Tab with
    /// <paramref name="modifiers"/> through the window, settled after each press, until
    /// <paramref name="done"/> holds after a press, or 400 presses have gone. Each stop is named
    /// by <see cref="StopName"/>, and a run of stops with one name is one entry.</summary>
    private static List<string> WalkTheStops(ShownShell host, IInputElement? start, ModifierKeys modifiers, Func<bool> done)
    {
        List<string> stops = [StopName(start)];
        for (int presses = 0; presses < 400; presses++)
        {
            PressThroughTheWindow(host, Key.Tab, modifiers);
            host.Settle();
            string stop = StopName(Keyboard.FocusedElement);
            if (stop != stops[^1])
            {
                stops.Add(stop);
            }

            if (done())
            {
                return stops;
            }
        }

        stops.Add("(no end after 400 presses)");
        return stops;
    }

    /// <summary>CB-35b, the lead's NotYet counter: how many times <paramref name="surface"/>'s
    /// records found the kept row's cell not yet able to take the keys, where the tree's surface
    /// counts it (<see cref="ReadTheKeptCellNotYet"/>), else -1.</summary>
    private static int NotYetSoFar(BaseSurfaceView surface)
    {
        int count = -1;
        ReadTheKeptCellNotYet(surface, ref count);
        return count;
    }

    /// <summary>Implemented only where the tree's surfaces count the NotYet arm, in
    /// SearchFieldPublicationTests.GridsKeys.cs; elsewhere the compiler drops the call.</summary>
    static partial void ReadTheKeptCellNotYet(BaseSurfaceView surface, ref int count);

    /// <summary>CB-35b round 6: the lead's measure of a landing on a kept row, first and only.
    /// From its creation to <see cref="Dispose"/> it hears every keyboard focus change in the
    /// window, handled ones too, each read as it happens: what took the keys, whether it sits
    /// inside the surface, whether it is a cell of the kept row, and whether it is a grid or
    /// inside one. From its creation it also hears the grid's lines and counts the workspace's
    /// <c>TabFocused</c>. <see cref="ExpectFirstAndOnly"/> reads the lead's four measures: the
    /// changes inside the surface are exactly one, onto the kept row's cell; the grid says no
    /// row or cell move; the workspace says <c>TabFocused</c> the expected number of times, in
    /// either order with the landing; and the base still keeps the row. UIA's focus-changed
    /// events are not counted. WPF raises one only while a UIA client listens
    /// (<c>AutomationPeer.ListenerExists</c>), and it hands it to UIAutomationCore for clients
    /// in other processes, so the unit host, which has no client, cannot read one back. WPF
    /// raises that event from the keyboard focus change this record hears, one per change onto
    /// an element with a peer, so the record stands in for it.</summary>
    private sealed class KeptRowLanding : IDisposable
    {
        private readonly ShownShell _host;
        private readonly BaseSurfaceView _surface;
        private readonly AccessibleDataGrid _grid;
        private readonly BaseDocumentViewModel _model;
        private readonly string _kept;
        private readonly int _announcedBefore;
        private readonly int _notYetBefore;
        private readonly List<A11yEvent> _said;
        private readonly KeyboardFocusChangedEventHandler _changed;
        private readonly List<FocusChange> _changes = [];

        public KeptRowLanding(ShownShell host, BaseSurfaceView surface, BaseDocumentViewModel model, string kept = KeptNote)
        {
            _host = host;
            _surface = surface;
            _grid = surface.GridForTests;
            _model = model;
            _kept = kept;
            _announcedBefore = host.Announced.Count;
            _notYetBefore = NotYetSoFar(surface);
            _said = Tap(_grid);
            _changed = (_, e) => _changes.Add(new FocusChange(
                Describe(e.NewFocus),
                e.NewFocus is System.Windows.Media.Visual visual && (ReferenceEquals(visual, surface) || surface.IsAncestorOf(visual)),
                OnRow(_grid, e.NewFocus, _kept),
                e.NewFocus is DataGrid,
                e.NewFocus is DependencyObject element && Above<DataGrid>(element) is not null));
            host.Shell.AddHandler(Keyboard.GotKeyboardFocusEvent, _changed, handledEventsToo: true);
        }

        /// <summary>Every focus change heard so far, in order.</summary>
        public IReadOnlyList<FocusChange> Changes => _changes;

        /// <summary>How many times the workspace said <c>TabFocused</c> since the record
        /// began.</summary>
        public int TabFocused => _host.Announced.Skip(_announcedBefore).OfType<A11yEvent.TabFocused>().Count();

        /// <summary>What the grid said since the record began.</summary>
        public IReadOnlyList<A11yEvent> Said => _said;

        /// <summary>The lead's four measures: the first and only change inside the surface, then
        /// <see cref="ExpectTheEnd"/>.</summary>
        public void ExpectFirstAndOnly(Findings findings, string act, int tabFocused)
        {
            ExpectInsideFirstAndOnly(findings, act);
            ExpectTheEnd(findings, act, tabFocused);
        }

        /// <summary>The changes inside the surface are exactly one, onto the kept row's
        /// cell.</summary>
        public void ExpectInsideFirstAndOnly(Findings findings, string act)
        {
            List<FocusChange> inside = [.. _changes.Where(change => change.Inside)];
            findings.Expect(
                inside.Count == 1 && inside[0].OnKeptRow,
                $"{act}: inside the base the keys went {Names(inside)}, not to {_kept}'s row first and only");
        }

        /// <summary>Where the act ends: the keys and the grid's current row on the kept row, no
        /// row or cell move said, <c>TabFocused</c> said <paramref name="tabFocused"/> times, and
        /// the base still keeping the row.</summary>
        public void ExpectTheEnd(Findings findings, string act, int tabFocused)
        {
            findings.Expect(KeysOnRow(_grid, _kept), $"{act}: the keys end on {KeysAt(_grid)}, not on {_kept}'s row");
            findings.Expect(CurrentIs(_grid, _kept), $"{act}: the grid's current row is {CurrentAt(_grid)}, not {_kept}");
            findings.Expect(!_said.Any(line => line is A11yEvent.GridRowMoved or A11yEvent.GridCellMoved), $"{act}: the grid said a move: {string.Join(" | ", _said)}");
            findings.Expect(TabFocused == tabFocused, $"{act}: the workspace said TabFocused {TabFocused} times, not {tabFocused}");
            findings.Expect(_model.SelectedRow?.FilePath == _kept, $"{act}: the base keeps {_model.SelectedRow?.FilePath ?? "no row"} selected, not {_kept}");
        }

        /// <summary>Where the keys went, in order, each change inside the base marked.</summary>
        public string PathLine() => Names(_changes);

        /// <summary>How many times the surface's records found the kept row's cell not yet
        /// realized since the record began, or -1 where the tree's surface does not count
        /// it.</summary>
        public int NotYet => _notYetBefore < 0 ? -1 : NotYetSoFar(_surface) - _notYetBefore;

        /// <summary>The record for the test output.</summary>
        public string Line() =>
            $"the keys went {PathLine()}; TabFocused {TabFocused} times; the grid said {(_said.Count == 0 ? "nothing" : string.Join(" | ", _said))}"
            + (NotYet < 0 ? string.Empty : $"; the kept row's cell was not yet realized {NotYet} times");

        public void Dispose() => _host.Shell.RemoveHandler(Keyboard.GotKeyboardFocusEvent, _changed);

        private static string Names(IReadOnlyCollection<FocusChange> changes) =>
            changes.Count == 0
                ? "nowhere"
                : string.Join(" -> ", changes.Select(change => change.Inside ? $"{change.Name} [in the base]" : change.Name));
    }

    /// <summary>One keyboard focus change as <see cref="KeptRowLanding"/> read it when it
    /// happened.</summary>
    private sealed record FocusChange(string Name, bool Inside, bool OnKeptRow, bool OnABareGrid, bool InAGrid);

    /// <summary>Topic-01's tab and the base's, in one group, and the base's surface.</summary>
    private sealed record NoteAndBase(
        WorkspaceGroupViewModel Group,
        WorkspaceTabViewModel NoteTab,
        WorkspaceTabViewModel BaseTab,
        BaseSurfaceView Surface,
        BaseDocumentViewModel Model)
    {
        public AccessibleDataGrid Grid => Surface.GridForTests;
    }

    /// <summary>The field pass's tabs: topic-01 opened, its tab duplicated, the base opened in
    /// the copy, showing <paramref name="rows"/> rows. The base is active and the reader is
    /// seated on <paramref name="kept"/>'s row, <see cref="KeptNote"/>'s unless a fact names
    /// another, in the first column.</summary>
    private static NoteAndBase OpenTheNoteAndTheBase(ShownShell host, int rows = 60, string kept = KeptNote)
    {
        host.Workspace.OpenPath("topic-01.md");
        host.Settle();
        host.Settle();
        host.Workspace.DuplicateTabCommand.Execute(null);
        host.Settle();
        host.Settle();
        (BaseSurfaceView surface, BaseDocumentViewModel model) = OpenTheBase(host, rows);
        WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
        Assert.True(
            group.Tabs.Count == 2
                && group.Tabs[0].Path.EndsWith("topic-01.md", StringComparison.Ordinal)
                && ReferenceEquals(group.Tabs[1].Base, model)
                && ReferenceEquals(group.ActiveTab, group.Tabs[1]),
            $"premise: the tabs are {string.Join(", ", group.Tabs.Select(tab => tab.Path))}, not topic-01 and the base with the base active");
        SeatTheReaderOn(host, surface.GridForTests, model, kept);
        return new NoteAndBase(group, group.Tabs[0], group.Tabs[1], surface, model);
    }

    /// <summary>Show Next Tab from the base to topic-01, by the workspace's command: topic-01 is
    /// active, the keys are in its editor, and (with <paramref name="keepsTheRow"/>) the base
    /// keeps the reader's row.</summary>
    private static void GoToTheNote(ShownShell host, NoteAndBase tabs, bool keepsTheRow = true)
    {
        host.Workspace.NextTabCommand.Execute(null);
        host.Settle();
        host.Settle();
        Assert.True(ReferenceEquals(tabs.Group.ActiveTab, tabs.NoteTab), $"premise: Show Next Tab left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not topic-01");
        Assert.True(KeysInAnEditor(), $"premise: in topic-01's tab the keys are on {Describe(Keyboard.FocusedElement)}, not in its editor");
        Assert.True(
            !keepsTheRow || tabs.Model.SelectedRow?.FilePath == KeptNote,
            $"premise: in topic-01's tab the base keeps {tabs.Model.SelectedRow?.FilePath ?? "no row"} selected, not {KeptNote}");
    }

    /// <summary>The base is the active tab again, shown in the same surface the record
    /// hears.</summary>
    private static void ExpectTheBaseBack(ShownShell host, NoteAndBase tabs, string act)
    {
        Assert.True(ReferenceEquals(tabs.Group.ActiveTab, tabs.BaseTab), $"premise: {act} left {tabs.Group.ActiveTab?.Path ?? "no tab"} active, not the base");
        Assert.True(
            ReferenceEquals(Descendants<BaseSurfaceView>(host.Shell).SingleOrDefault(view => view.IsVisible), tabs.Surface),
            $"premise: after {act} the base shows in another surface than the one the record hears");
    }

    /// <summary><see cref="SeatTheReader"/> for any row: the grid's own row landing on
    /// <paramref name="path"/>'s row makes it the current row and the base's selected
    /// row.</summary>
    private static void SeatTheReaderOn(ShownShell host, AccessibleDataGrid grid, BaseDocumentViewModel model, string path)
    {
        Assert.True(grid.FocusRow(row => row is BaseGridRowViewModel { Row.FilePath: var file } && file == path), $"premise: the grid holds no row of {path}");
        host.Settle();
        host.Settle();
        Assert.True(KeysOnRow(grid, path), $"premise: the reader's route left the keys on {KeysAt(grid)}, not on {path}'s row");
        Assert.Equal(path, model.SelectedRow?.FilePath);
    }

    /// <summary>CB-35b, the red team's R2-1 and R2-4: the reader's Right from
    /// <paramref name="path"/>'s first cell, through WPF's input pipeline, puts the keys and the
    /// grid's current cell on that row's cell in the second column, and the base keeps the row.
    /// Returns that column.</summary>
    private static DataGridColumn MoveTheReaderRight(ShownShell host, AccessibleDataGrid grid, BaseDocumentViewModel model, string path)
    {
        PressThroughTheWindow(host, Key.Right, ModifierKeys.None);
        host.Settle();
        host.Settle();
        DataGridColumn second = grid.Grid.Columns[1];
        Assert.True(
            KeysOnRow(grid, path) && Keyboard.FocusedElement is DataGridCell { Column: var column } && ReferenceEquals(column, second),
            $"premise: Right from {path}'s first cell left the keys on {Describe(Keyboard.FocusedElement)}, not on its cell in the second column, {second.Header}");
        Assert.True(
            CurrentIs(grid, path) && ReferenceEquals(grid.Grid.CurrentCell.Column, second),
            $"premise: after Right the grid's current cell is on {CurrentAt(grid)} in {grid.Grid.CurrentCell.Column?.Header ?? "no column"}, not on {path} in {second.Header}");
        Assert.Equal(path, model.SelectedRow?.FilePath);
        return second;
    }

    /// <summary>Whether <paramref name="element"/> is a cell of <paramref name="path"/>'s row in
    /// <paramref name="grid"/>.</summary>
    private static bool OnRow(AccessibleDataGrid grid, object? element, string path) =>
        element is DataGridCell { DataContext: BaseGridRowViewModel { Row.FilePath: var file } } cell
            && file == path
            && grid.Grid.IsAncestorOf(cell);

    private static bool KeysOnRow(AccessibleDataGrid grid, string path) => OnRow(grid, Keyboard.FocusedElement, path);

    private static bool CurrentIs(AccessibleDataGrid grid, string path) =>
        grid.Grid.CurrentCell.Item is BaseGridRowViewModel { Row.FilePath: var file } && file == path;

    /// <summary>Whether the keys are in a shown note editor.</summary>
    private static bool KeysInAnEditor() =>
        Keyboard.FocusedElement is DependencyObject focused && Above<SlateTextEditor>(focused) is { IsVisible: true };

    /// <summary>Whether the keys are in a shown reading surface.</summary>
    private static bool KeysInReading() =>
        Keyboard.FocusedElement is DependencyObject focused && Above<ReadingSurface>(focused) is { IsVisible: true };

    /// <summary>The first <typeparamref name="T"/> at or above <paramref name="element"/>: up
    /// the visual tree, and up the logical tree from a content element.</summary>
    private static T? Above<T>(DependencyObject element)
        where T : DependencyObject
    {
        for (DependencyObject? current = element;
            current is not null;
            current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current))
        {
            if (current is T found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>The tab control's header for <paramref name="tab"/>.</summary>
    private static TabItem HeaderOf(ShownShell host, WorkspaceTabViewModel tab)
    {
        TabControl tabs = Assert.Single(Descendants<TabControl>(host.Shell), control => control.Items.Contains(tab));
        return Assert.IsType<TabItem>(tabs.ItemContainerGenerator.ContainerFromItem(tab));
    }

    /// <summary>The modifiers of a Control+Tab chord as the facts name it.</summary>
    private static ModifierKeys ChordModifiers(string chord) =>
        chord.Contains("Shift", StringComparison.Ordinal) ? ModifierKeys.Control | ModifierKeys.Shift : ModifierKeys.Control;

    /// <summary>Tab with <paramref name="modifiers"/> through the window
    /// (<see cref="PressThroughTheWindow"/>, which holds them in the thread's key state as the
    /// chord facts do), settled twice. The premise after it: <paramref name="surface"/>'s own
    /// <c>PreviewKeyDown</c>, handled presses too, read exactly one Tab press with
    /// <paramref name="modifiers"/> alone; record P takes a Tab with any modifiers.</summary>
    private static void PressTab(ShownShell host, BaseSurfaceView surface, ModifierKeys modifiers)
    {
        var seen = new List<ModifierKeys>();
        var heard = new KeyEventHandler((_, e) =>
        {
            if (e.Key == Key.Tab)
            {
                seen.Add(e.KeyboardDevice.Modifiers);
            }
        });
        surface.AddHandler(Keyboard.PreviewKeyDownEvent, heard, handledEventsToo: true);
        try
        {
            PressThroughTheWindow(host, Key.Tab, modifiers);
            host.Settle();
            host.Settle();
        }
        finally
        {
            surface.RemoveHandler(Keyboard.PreviewKeyDownEvent, heard);
        }

        Assert.True(
            seen.Count == 1 && seen[0] == modifiers,
            $"premise: the surface's PreviewKeyDown read {(seen.Count == 0 ? "no Tab press at all" : $"the Tab press with {string.Join(", then ", seen)}")}, not one Tab press with {modifiers} alone");
    }

    /// <summary>A left-button click on <paramref name="target"/> as the input manager raises it
    /// (<c>ShippedShellHost.PressPointer</c>'s shape): the press, then the release, each preview
    /// first and its bubbling twin only when the preview stayed unhandled, with a click count of
    /// one. WPF's button state is left as it is, and a mouse capture the click took is released
    /// after it.</summary>
    private static void Click(UIElement target)
    {
        try
        {
            foreach ((RoutedEvent preview, RoutedEvent twin) in new[]
            {
                (Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent),
                (Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent),
            })
            {
                MouseButtonEventArgs first = LeftButton(preview);
                target.RaiseEvent(first);
                if (!first.Handled)
                {
                    target.RaiseEvent(LeftButton(twin));
                }
            }
        }
        finally
        {
            if (Mouse.Captured is not null)
            {
                _ = Mouse.Capture(null);
            }
        }
    }

    private static MouseButtonEventArgs LeftButton(RoutedEvent routed)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = routed,
        };

        // What the mouse device stamps on a first click; internal set.
        (typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))?.GetSetMethod(nonPublic: true)
                ?? throw new InvalidOperationException("MouseButtonEventArgs.ClickCount has no setter"))
            .Invoke(args, [1]);
        return args;
    }

    /// <summary>UIA's SetFocus on <paramref name="header"/>, through its tab control's item peer
    /// for <paramref name="tab"/>, as a screen reader asks it. Returns null, or the refusal WPF's
    /// peer threw.</summary>
    private static string? UiaFocus(TabItem header, WorkspaceTabViewModel tab)
    {
        TabControl tabs = Assert.IsAssignableFrom<TabControl>(ItemsControl.ItemsControlFromItemContainer(header));
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(tabs)
            ?? throw new InvalidOperationException("premise: the tab control has no automation peer");
        ItemAutomationPeer item = Assert.Single(
            (peer.GetChildren() ?? new List<AutomationPeer>()).OfType<ItemAutomationPeer>(),
            child => ReferenceEquals(child.Item, tab));
        try
        {
            item.SetFocus();
            return null;
        }
        catch (InvalidOperationException refused)
        {
            return refused.Message;
        }
    }

    /// <summary>A line in the test output, on every run, red or green.</summary>
    private static void TellTheRun(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    // ------------------------------------------------------------------ the other members' helpers

    private static (string Path, string Text)[] BibliographyFixture() =>
    [
        ("note.md", "# Note\n\nA citation [@k00].\n"),
        ("library.bib", string.Concat(Enumerable.Range(0, 60).Select(index =>
            $"@article{{k{index:D2},\n title={{Title {index:D2}}},\n author={{Author, Ann}},\n year={{19{index:D2}}}\n}}\n"))),
        ("slate.json", "{\"citations\":{\"bibliography\":\"library.bib\"}}"),
    ];

    /// <summary>The right pane's Bibliography leaf, its 60 entries loaded in the Entries segment.</summary>
    private static (AccessibleDataGrid Grid, TextBox Field, BibliographyViewModel Bibliography) ShowTheBibliography(ShownShell host)
    {
        BibliographyViewModel bibliography = host.Workspace.Bibliography;
        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(option => option.Id == "bibliography");
        host.Workspace.IsRightPaneVisible = true;
        PumpedDispatcher.PumpUntilDrained(host.Workspace.SeedWorkForTests);
        bibliography.EnsureLoaded();
        AccessibleDataGrid grid = host.Shell.BibliographyEntriesGrid;
        SettleUntil(
            host,
            () => bibliography.Entries.Count == 60 && grid.Grid.Items.Count == 60 && !bibliography.IsLoadingEntries,
            $"premise: the bibliography never showed its 60 entries ({bibliography.Entries.Count})");
        TextBox field = host.Shell.BibliographySearchBox;
        Assert.True(field.IsVisible, "premise: the bibliography's search box does not show");
        return (grid, field, bibliography);
    }

    private static (GraphDocumentViewModel Document, GraphSurfaceView Surface) OpenTheGraph(ShownShell host)
    {
        host.Workspace.OpenGraph();
        GraphDocumentViewModel document = host.Workspace.GraphDocument!;
        DrainTheGraph(host, document);
        GraphSurfaceView surface = Descendants<GraphSurfaceView>(host.Shell).Single(view => view.IsVisible);
        SettleUntil(host, () => surface.TableForTests.GridForTests.Grid.Items.Count >= 20, "premise: the graph table never showed its rows");
        return (document, surface);
    }

    private static void DrainTheGraph(ShownShell host, GraphDocumentViewModel document)
    {
        PumpedDispatcher.PumpUntilDrained(document.WhenAllWorkDrained());
        host.Settle();
        host.Settle();
    }

    /// <summary>The right pane's graph inspector, its name query showing.</summary>
    private static GraphInspectorView ShowTheInspector(ShownShell host)
    {
        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(option => option.Id == "inspector");
        host.Workspace.IsRightPaneVisible = true;
        host.Settle();
        host.Settle();
        var view = Assert.IsType<GraphInspectorView>(host.Shell.FindName("GraphInspectorSurface"));
        Assert.True(view.NameQueryForTests.IsVisible, "premise: the inspector's name query does not show");
        return view;
    }

    private static (string Path, string Text)[] BulkRenameFixture() =>
        [.. Enumerable.Range(0, 30).Select(index => ($"n-{index:D2}.md", $"---\nstatus: draft\n---\n# N {index:D2}\n"))];

    /// <summary>The Bulk Rename sheet, opened from a note with the keys in the editor.</summary>
    private static BulkRenameViewModel OpenBulkRename(ShownShell host)
    {
        host.Workspace.OpenPath("n-00.md");
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Editor), "premise: the editor did not take the keys");
        host.Settle();
        host.Workspace.OpenBulkRenameSheet();
        host.Settle();
        host.Settle();
        return host.Workspace.BulkRenameSheet ?? throw new InvalidOperationException("premise: the Bulk Rename sheet never opened");
    }

    /// <summary>Every line the grid announces from now on, still passed on.</summary>
    private static List<A11yEvent> Tap(AccessibleDataGrid grid)
    {
        var said = new List<A11yEvent>();
        Action<A11yEvent> original = grid.Announce;
        grid.Announce = line =>
        {
            said.Add(line);
            original(line);
        };
        return said;
    }
}
