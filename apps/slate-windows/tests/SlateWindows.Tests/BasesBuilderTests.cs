// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json.Nodes;
using SlateWindows.Bases;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W4-6 (#738) phase E5 facts: the query builder (contracts C11, D-18)
/// — core-produced documents, core-validated expressions, guarded
/// preview with balanced handles, the preserved-filters refusal, and
/// the save flows.
/// </summary>
public sealed class BasesBuilderTests : IDisposable
{
    private readonly FixtureVault _fixture;
    private readonly VaultSession _session;
    private readonly List<A11yEvent> _announced = [];

    public BasesBuilderTests()
    {
        _fixture = FixtureVault.Create(3, "bases-builder");
        File.WriteAllText(
            Path.Combine(_fixture.Root, "Filtered.base"),
            "views:\n" +
            "  - type: table\n" +
            "    name: Main\n" +
            "    filters: 'file.ext == \"md\"'\n" +
            "    order:\n" +
            "      - file.name\n");
        _session = VaultSession.OpenFilesystem(_fixture.Root);
        using var cancel = new CancelToken();
        _session.ScanInitial(cancel);
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    private BaseQueryBuilderViewModel NewBuilder() =>
        BaseQueryBuilderViewModel.NewQuery(
            _session, _announced.Add, synchronousForTests: true);

    /// <summary>The command route's shape: fetch the view's edit JSON
    /// through the document seam (inline in synchronous mode), then
    /// construct the edit-context builder.</summary>
    private BaseQueryBuilderViewModel ForViewBuilder(BaseDocumentViewModel document)
    {
        string? json = null;
        string? failure = null;
        document.ViewEditQueryJson(
            document.ActiveViewIndex,
            (fetched, error) => (json, failure) = (fetched, error));
        Assert.True(json is not null, $"ViewEditQueryJson failed: {failure}");
        return BaseQueryBuilderViewModel.ForView(
            _session, json!, document.Path, document.ActiveViewIndex,
            _announced.Add, synchronousForTests: true);
    }

    [Fact]
    public void NewQueryPreviewsFromACoreSeed()
    {
        BaseQueryBuilderViewModel builder = NewBuilder();
        builder.RunPreview();

        Assert.Equal(BuilderPreviewState.Ready, builder.PreviewState);
        Assert.NotNull(builder.PreviewResult);
        // Loading then Ready announced through the canonical preview
        // events (the mac sequence).
        Assert.Contains(_announced, e => e is A11yEvent.BaseQueryPreviewLoading);
        Assert.Contains(_announced, e => e is A11yEvent.BaseQueryPreviewReady);
        builder.Shutdown();
    }

    [Fact]
    public void ConditionsValidateThroughCoreAndFilterThePreview()
    {
        BaseQueryBuilderViewModel builder = NewBuilder();
        builder.RunPreview();
        ulong unfiltered = builder.PreviewResult!.ShownCount;

        BuilderConditionRow row = builder.AddCondition();
        row.Expression = "file.ext == \"md\"";
        Assert.True(builder.ValidateRow(row));
        Assert.Null(row.ValidationMessage);
        builder.RunPreview();
        Assert.Equal(BuilderPreviewState.Ready, builder.PreviewState);
        Assert.True(builder.PreviewResult!.ShownCount < unfiltered);

        // An invalid expression carries core's message + span and
        // contributes no node.
        row.Expression = "file.ext ==";
        Assert.False(builder.ValidateRow(row));
        Assert.NotNull(row.ValidationMessage);
        builder.Shutdown();
    }

    [Fact]
    public void PreservedFiltersRefuseToCombineWithNewConditions()
    {
        using WorkspaceViewModel workspace = new(
            _session, _fixture.Root, () => [], _announced.Add,
            startInteractionBackgroundWork: false);
        BaseDocumentViewModel document = workspace.BaseDocumentFor("Filtered.base");
        BaseQueryBuilderViewModel builder = ForViewBuilder(document);

        // The existing filters entered as ONE preserved row.
        BuilderConditionRow preserved = Assert.Single(builder.ConditionRows);
        Assert.True(preserved.IsPreserved);

        BuilderConditionRow added = builder.AddCondition();
        added.Expression = "file.hasTag(\"test\")";
        Assert.True(builder.ValidateRow(added));

        Assert.False(builder.SyncDocument());
        Assert.Contains(
            "Existing filters cannot be combined",
            builder.SaveError,
            StringComparison.Ordinal);

        // Deleting the preserved row unlocks the new conditions.
        builder.RemoveCondition(preserved);
        Assert.True(builder.SyncDocument());
        Assert.Equal(string.Empty, builder.SaveError);
        builder.Shutdown();
    }

    /// <summary>W7-7 PR 3 (#1246, R-4's one-stop rule): a row's container
    /// is layout, so its controls carry its position — the mac
    /// BaseQueryBuilderRow.accessibilityLabel prefixes, a group's members
    /// under their group — and follow it through every change to the rows
    /// (WrappedStopTests hosts the names on the controls).</summary>
    [Fact]
    public void RowControlsCarryTheRowsPositionThroughEveryChange()
    {
        using WorkspaceViewModel workspace = new(
            _session, _fixture.Root, () => [], _announced.Add,
            startInteractionBackgroundWork: false);
        BaseDocumentViewModel document = workspace.BaseDocumentFor("Filtered.base");
        BaseQueryBuilderViewModel builder = ForViewBuilder(document);
        BuilderConditionRow preserved = Assert.Single(builder.ConditionRows);
        BuilderConditionRow condition = builder.AddCondition();
        BuilderConditionRow group = builder.AddGroup();
        BuilderConditionRow member = Assert.Single(group.GroupMembers!);

        Assert.Equal("Remove Existing filters (preserved)", preserved.RemoveName);
        Assert.Equal("Existing filters (preserved) expression", preserved.ExpressionName);
        Assert.Equal("Remove Condition 2", condition.RemoveName);
        Assert.Equal("Condition 2 expression", condition.ExpressionName);
        Assert.Equal("Remove Group 3", group.RemoveName);
        Assert.Equal("Group 3 condition 1 expression", member.ExpressionName);

        var changed = new List<string?>();
        member.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        builder.RemoveCondition(preserved);
        Assert.Equal("Condition 1 expression", condition.ExpressionName);
        Assert.Equal("Remove Group 2", group.RemoveName);
        Assert.Equal("Group 2 condition 1 expression", member.ExpressionName);
        Assert.Contains(nameof(BuilderConditionRow.ExpressionName), changed);
        builder.Shutdown();
    }

    [Fact]
    public void SaveToViewWritesTheFiltersYamlAndReExecutes()
    {
        using WorkspaceViewModel workspace = new(
            _session, _fixture.Root, () => [], _announced.Add,
            startInteractionBackgroundWork: false);
        BaseDocumentViewModel document = workspace.BaseDocumentFor("Filtered.base");
        BaseQueryBuilderViewModel builder = ForViewBuilder(document);
        builder.RemoveCondition(builder.ConditionRows.Single());
        BuilderConditionRow row = builder.AddCondition();
        row.Expression = "file.hasTag(\"test\")";
        _announced.Clear();

        bool? savedToView = null;
        builder.SaveToView(document, saved => savedToView = saved);
        string failureDetail = string.Join(
            "; ",
            _announced.OfType<A11yEvent.BasesViewSaveFailed>()
                .Select(failed => failed.Detail));
        Assert.True(savedToView == true, $"SaveToView failed: {failureDetail}");

        Assert.Contains(_announced, e => e is A11yEvent.BasesBuilderSaved);
        string content = File.ReadAllText(
            Path.Combine(_fixture.Root, "Filtered.base"));
        Assert.Contains("file.hasTag", content, StringComparison.Ordinal);
        // The document re-executed against the rewritten view.
        Assert.Equal(BaseLoadState.Ready, document.State);
        builder.Shutdown();
    }

    [Fact]
    public void SaveAsBaseIsExclusiveCreateWithMacWording()
    {
        BaseQueryBuilderViewModel builder = NewBuilder();

        Assert.False(builder.SaveAsBase("   "));
        Assert.Equal("Enter a .base path before saving.", builder.SaveError);

        Assert.True(builder.SaveAsBase("NewQuery"));
        Assert.True(File.Exists(
            Path.Combine(_fixture.Root, "NewQuery.base")));

        Assert.False(builder.SaveAsBase("NewQuery.base"));
        Assert.StartsWith(
            "A file already exists at",
            builder.SaveError,
            StringComparison.Ordinal);
        builder.Shutdown();
    }

    /// <summary>Plan 47 CB-45c, Call D (e), the owner's answer of 2026-12-09
    /// ("Refuse, new detail (Recommended)"): a saved query whose linked note
    /// a scan removed is refused by Save As in core's words, with no file
    /// written; saved, <c>link("x.md")</c> would answer as the surviving
    /// <c>sub/x.md</c> when the base is opened. The Windows builder has no
    /// note choice of its own and reaches a linked source through a saved
    /// query (Edit in builder). A note still in the index saves, and the base
    /// opened again lists that note's links. The saved queries carry the
    /// mark of the Mac's note choice, which the builder keeps through Edit
    /// in builder and core checks (the lead's ruling (A)). The Mac twin has
    /// the same name.
    /// </summary>
    [Fact]
    public void SaveAsBaseRefusesALinkedNoteTheScanRemoved()
    {
        File.WriteAllText(Path.Combine(_fixture.Root, "x.md"), "# Root x\n\n[[a]]\n");
        Directory.CreateDirectory(Path.Combine(_fixture.Root, "sub"));
        File.WriteAllText(Path.Combine(_fixture.Root, "sub", "x.md"), "# Sub x\n\n[[b]]\n");
        File.WriteAllText(Path.Combine(_fixture.Root, "a.md"), "# A\n");
        File.WriteAllText(Path.Combine(_fixture.Root, "b.md"), "# B\n");
        using var cancel = new CancelToken();
        _ = _session.Rescan(cancel);
        string removedId = _session.SaveQuery(
            "Linked from x", null, LinkedQueryJson("x.md", chosenFromList: true), SavedQuerySourceSyntax.Builder);
        string keptId = _session.SaveQuery(
            "Linked from sub x", null, LinkedQueryJson("sub/x.md", chosenFromList: true), SavedQuerySourceSyntax.Builder);
        File.Delete(Path.Combine(_fixture.Root, "x.md"));
        _ = _session.Rescan(cancel);

        var removed = BaseQueryBuilderViewModel.ForSavedQuery(
            _session, _session.GetSavedQuery(removedId), _announced.Add, synchronousForTests: true);
        Assert.Contains("\"chosen_from_list\":true", removed.QueryJson(), StringComparison.Ordinal);
        Assert.False(removed.SaveAsBase("Queries/Removed"));
        Assert.Equal(
            "Base file could not be saved: x.md is no longer in the vault; choose the note again.",
            removed.SaveError);
        Assert.False(File.Exists(Path.Combine(_fixture.Root, "Queries", "Removed.base")));
        removed.Shutdown();

        var kept = BaseQueryBuilderViewModel.ForSavedQuery(
            _session, _session.GetSavedQuery(keptId), _announced.Add, synchronousForTests: true);
        Assert.True(kept.SaveAsBase("Queries/Sub"), kept.SaveError);
        ulong handle = _session.OpenBase("Queries/Sub.base");
        try
        {
            Assert.Equal(
                ["b.md"],
                _session.BaseExecute(handle, 0, null, null, cancel).Rows.Select(row => row.FilePath));
        }
        finally
        {
            _session.CloseBase(handle);
        }
        kept.Shutdown();
    }

    /// <summary>Plan 47 CB-45c, Call D, the lead's ruling (A) (the diff red
    /// team's F1): a saved query whose linked source is an authored name,
    /// with no note choice's mark (a DQL query, a query saved before the
    /// mark), is not looked up as a path. <c>Note.md</c> names
    /// <c>Projects/Note.md</c>; Edit in builder then Save As saves as it did
    /// before the check, the query the builder sends has no mark (the
    /// Windows builder never sets one), and the saved base lists that note's
    /// links. The Mac twin has the same name.</summary>
    [Fact]
    public void SaveAsBaseSavesAnAuthoredNoteNameTheIndexHoldsUnderAFolder()
    {
        Directory.CreateDirectory(Path.Combine(_fixture.Root, "Projects"));
        File.WriteAllText(Path.Combine(_fixture.Root, "Projects", "Note.md"), "# Note\n\n[[b]]\n");
        File.WriteAllText(Path.Combine(_fixture.Root, "b.md"), "# B\n");
        using var cancel = new CancelToken();
        _ = _session.Rescan(cancel);
        string id = _session.SaveQuery(
            "Linked from Note", null, LinkedQueryJson("Note.md"), SavedQuerySourceSyntax.Builder);

        var editor = BaseQueryBuilderViewModel.ForSavedQuery(
            _session, _session.GetSavedQuery(id), _announced.Add, synchronousForTests: true);
        Assert.DoesNotContain("chosen_from_list", editor.QueryJson(), StringComparison.Ordinal);
        Assert.True(editor.SaveAsBase("Queries/Authored"), editor.SaveError);

        Assert.Equal(string.Empty, editor.SaveError);
        ulong handle = _session.OpenBase("Queries/Authored.base");
        try
        {
            Assert.Equal(
                ["b.md"],
                _session.BaseExecute(handle, 0, null, null, cancel).Rows.Select(row => row.FilePath));
        }
        finally
        {
            _session.CloseBase(handle);
        }
        editor.Shutdown();
    }

    /// <summary>A builder query whose source is the notes
    /// <paramref name="fromPath"/> links to: with
    /// <paramref name="chosenFromList"/>, as the Mac's note choice writes it;
    /// without, as an authored link.</summary>
    private static string LinkedQueryJson(string fromPath, bool chosenFromList = false) =>
        "{\"source\":{\"Linked\":{\"from_path\":\"" + fromPath + "\",\"depth\":1"
        + (chosenFromList ? ",\"chosen_from_list\":true" : string.Empty) + "}},"
        + "\"row_source\":\"Files\",\"filters\":null,\"formulas\":[],\"custom_summaries\":[],"
        + "\"group_by\":null,\"sort\":[],\"columns\":[{\"id\":\"file.name\",\"display_name\":null}],"
        + "\"summaries\":[],\"limit\":null,\"view\":{\"Table\":{\"fallback_from\":null}}}";

    private const string MarkdownOnly = "file.ext == \"md\"";

    /// <summary>Plan 47 CB-45c (#1718; a find on the way): Edit in builder on
    /// a saved query lists the saved filters as the preserved row and
    /// previews the saved query. Core stores a saved query in an envelope,
    /// <c>{"v":1,"query":{...}}</c>; the builder took the envelope for the
    /// query, so it listed no row and its preview refused the JSON as no
    /// query. The Mac reads the query inside (<c>queryRoot</c>).</summary>
    [Fact]
    public void EditInBuilderShowsASavedQuerysFiltersAndPreviewsIt()
    {
        string id = SaveBuilderQuery("Markdown only", MarkdownOnly);
        JsonNode savedFilters = StoredQuery(id)["filters"]!;
        var editor = BaseQueryBuilderViewModel.ForSavedQuery(
            _session, _session.GetSavedQuery(id), _announced.Add, synchronousForTests: true);
        editor.RunPreview();

        Assert.Equal(
            (1, true, BuilderPreviewState.Ready, (string?)null),
            (editor.ConditionRows.Count,
                editor.ConditionRows.FirstOrDefault()?.IsPreserved == true,
                editor.PreviewState,
                editor.PreviewMessage));
        Assert.True(
            JsonNode.DeepEquals(savedFilters, editor.ConditionRows[0].PreservedNode),
            $"the preserved row is not the saved filter: {editor.ConditionRows[0].PreservedNode?.ToJsonString()}");
        BasesResultSet preview = editor.PreviewResult!;
        Assert.NotEmpty(preview.Rows);
        Assert.All(preview.Rows, row => Assert.EndsWith(".md", row.FilePath, StringComparison.Ordinal));
        editor.Shutdown();
    }

    /// <summary>Plan 47 CB-45c (#1718; a find on the way): Save as base from
    /// a saved query's builder writes the saved query as a base. With core's
    /// envelope as its document, it always failed: "Base file could not be
    /// saved: invalid SlateQuery JSON: ...".</summary>
    [Fact]
    public void SaveAsBaseFromASavedQuerysBuilderSavesItsQuery()
    {
        string id = SaveBuilderQuery("Markdown only", MarkdownOnly);
        var editor = BaseQueryBuilderViewModel.ForSavedQuery(
            _session, _session.GetSavedQuery(id), _announced.Add, synchronousForTests: true);

        Assert.True(editor.SaveAsBase("Queries/Markdown"), editor.SaveError);

        Assert.Equal(string.Empty, editor.SaveError);
        Assert.Contains(
            "file.ext",
            File.ReadAllText(Path.Combine(_fixture.Root, "Queries", "Markdown.base")),
            StringComparison.Ordinal);
        using var cancel = new CancelToken();
        ulong handle = _session.OpenBase("Queries/Markdown.base");
        try
        {
            BasesResultSet saved = _session.BaseExecute(handle, 0, null, null, cancel);
            Assert.NotEmpty(saved.Rows);
            Assert.All(saved.Rows, row => Assert.EndsWith(".md", row.FilePath, StringComparison.Ordinal));
        }
        finally
        {
            _session.CloseBase(handle);
        }
        editor.Shutdown();
    }

    /// <summary>Plan 47 CB-45c (#1718; a find on the way): Update saved query
    /// keeps a condition added in the builder, and the stored query has it.
    /// With core's envelope as its document, the condition went beside the
    /// envelope, core read only the envelope's query, and the update dropped
    /// the condition while it announced the update.</summary>
    [Fact]
    public void UpdateSavedQueryKeepsAConditionAddedInTheBuilder()
    {
        string id = SaveBuilderQuery("All files", condition: null);
        var editor = BaseQueryBuilderViewModel.ForSavedQuery(
            _session, _session.GetSavedQuery(id), _announced.Add, synchronousForTests: true);
        BuilderConditionRow row = editor.AddCondition();
        row.Expression = MarkdownOnly;
        Assert.True(editor.ValidateRow(row), row.ValidationMessage);
        _announced.Clear();

        Assert.True(editor.UpdateSavedQuery(), editor.SaveError);

        Assert.IsType<A11yEvent.BasesSavedQueryUpdated>(Assert.Single(_announced));
        JsonNode? stored = StoredQuery(id)["filters"];
        var expected = new JsonObject { ["Stmt"] = JsonNode.Parse(row.ExprJson!) };
        Assert.True(
            JsonNode.DeepEquals(expected, stored),
            $"the update was announced, and the stored query's filters are {stored?.ToJsonString() ?? "null"}");
        editor.Shutdown();
    }

    /// <summary>Plan 47 CB-45c (#1718; Codex round 2, on the find above): a
    /// saved query in an envelope version this build does not know, which a
    /// newer Slate wrote, stays as core keeps it (inert): Edit in builder
    /// neither previews it nor rewrites it, and Update saved query is refused
    /// with core's words in its failure announcement (an existing sentence)
    /// and the stored row untouched. The builder had opened
    /// any envelope, so it sent the inner query bare and core stored it as a
    /// version 1 query, dropping the newer envelope.</summary>
    [Fact]
    public void ASavedQueryInAnEnvelopeVersionThisBuildDoesNotKnowIsNotRewritten()
    {
        string id = SaveBuilderQuery("Markdown only", MarkdownOnly);
        SavedQuery stored = _session.GetSavedQuery(id);
        var newer = new JsonObject { ["v"] = 99, ["query"] = StoredQuery(id).DeepClone() };
        // What GetSavedQuery answers for a row a newer Slate wrote: the stored
        // envelope and core's warning (core's
        // future_saved_query_envelopes_load_as_inert_entries).
        SavedQuery fromANewerSlate = stored with
        {
            QueryJson = newer.ToJsonString(),
            Warning = "unsupported query_json envelope version 99",
        };
        var editor = BaseQueryBuilderViewModel.ForSavedQuery(
            _session, fromANewerSlate, _announced.Add, synchronousForTests: true);
        editor.RunPreview();
        _announced.Clear();

        bool updated = editor.UpdateSavedQuery();

        SavedQuery after = _session.GetSavedQuery(id);
        Assert.False(
            updated,
            $"Update saved query rewrote the newer envelope; stored now {after.QueryJson}, modified {stored.ModifiedAtMs} -> {after.ModifiedAtMs}");
        var refusal = Assert.IsType<A11yEvent.BasesSavedQueryUpdateFailed>(Assert.Single(_announced));
        Assert.Contains("unsupported query_json envelope version 99", refusal.Detail, StringComparison.Ordinal);
        Assert.Equal((stored.QueryJson, stored.ModifiedAtMs), (after.QueryJson, after.ModifiedAtMs));
        Assert.NotEqual(BuilderPreviewState.Ready, editor.PreviewState);
        editor.Shutdown();
    }

    /// <summary>A saved query made in a new builder, with
    /// <paramref name="condition"/> as its one condition or with none.</summary>
    private string SaveBuilderQuery(string name, string? condition)
    {
        BaseQueryBuilderViewModel builder = NewBuilder();
        if (condition is not null)
        {
            BuilderConditionRow row = builder.AddCondition();
            row.Expression = condition;
            Assert.True(builder.ValidateRow(row), row.ValidationMessage);
        }
        Assert.True(builder.SaveAsSavedQuery(name, null), "premise: the query did not save");
        builder.Shutdown();
        return _session.ListSavedQueries().Single(query => query.Name == name).Id;
    }

    /// <summary>The query inside the saved query's stored envelope.</summary>
    private JsonObject StoredQuery(string id)
    {
        JsonNode stored = JsonNode.Parse(_session.GetSavedQuery(id).QueryJson)!;
        Assert.True(stored["query"] is JsonObject, $"premise: the stored query is not in core's envelope: {stored.ToJsonString()}");
        return (JsonObject)stored["query"]!;
    }

    /// <summary>#1697: a vault failure is spoken in core's words, not the
    /// binding's field dump ("@message=...").</summary>
    [Fact]
    public void ADuplicateSavedQueryNameIsSpokenInCoresWords()
    {
        BaseQueryBuilderViewModel builder = NewBuilder();
        Assert.True(builder.SaveAsSavedQuery("Draft", null));
        _announced.Clear();

        Assert.False(builder.SaveAsSavedQuery("Draft", null));

        var failed = Assert.IsType<A11yEvent.BasesSavedQueryCreateFailed>(Assert.Single(_announced));
        Assert.Equal(
            "Saved query could not be created: saved query name \"Draft\" already exists",
            SlateUniffiMethods.A11yRender(failed).Text);
        builder.Shutdown();
    }

    /// <summary>#1697 (Codoki review): ErrorDetail renders a vault error in
    /// core's words and passes any other exception's own message through
    /// unchanged.</summary>
    [Fact]
    public void ErrorDetailSpeaksCoresWordsForAVaultErrorAndPassesAnyOtherMessageThrough()
    {
        var other = new System.Runtime.InteropServices.ExternalException("the handle was refused");
        Assert.Equal("the handle was refused", BasePhrase.ErrorDetail(other));

        var vault = new VaultException.InvalidArgument("preview refused");
        Assert.Contains("@message", vault.Message, StringComparison.Ordinal);
        string detail = BasePhrase.ErrorDetail(vault);
        Assert.Equal(SlateUniffiMethods.VaultErrorDetail(vault), detail);
        Assert.Contains("preview refused", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("@message", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void SavedQueryFlowsAnnounceCanonically()
    {
        BaseQueryBuilderViewModel builder = NewBuilder();
        _announced.Clear();

        Assert.False(builder.SaveAsSavedQuery("  ", null));
        Assert.Contains(
            _announced, e => e is A11yEvent.BasesSavedQueryNameNeeded);
        _announced.Clear();

        Assert.True(builder.SaveAsSavedQuery("From builder", null));
        var created = Assert.IsType<A11yEvent.BasesSavedQueryCreated>(
            Assert.Single(_announced));
        Assert.Equal("From builder", created.Name);

        // Round-trip: edit the created query in the builder and update.
        SavedQuerySummary summary = _session.ListSavedQueries().Single();
        SavedQuery savedQuery = _session.GetSavedQuery(summary.Id);
        var editor = BaseQueryBuilderViewModel.ForSavedQuery(
            _session, savedQuery, _announced.Add, synchronousForTests: true);
        _announced.Clear();
        Assert.True(editor.UpdateSavedQuery());
        Assert.Contains(_announced, e => e is A11yEvent.BasesSavedQueryUpdated);
        builder.Shutdown();
        editor.Shutdown();
    }
}
