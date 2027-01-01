// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json.Nodes;
using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows.Bases;

/// <summary>One builder condition row (contract C11, divergence D-18):
/// a raw expression validated through core, or a one-level group of
/// expressions, or the PRESERVED opaque node existing filters enter
/// as (keep verbatim or delete — never silently rewritten).</summary>
internal sealed class BuilderConditionRow : BindableBase
{
    private readonly System.Collections.ObjectModel.ObservableCollection<BuilderConditionRow>? _groupMembers;
    private string _expression = string.Empty;
    private string? _validationMessage;
    private int _position;
    private int _groupPosition;

    /// <summary>Non-null for the preserved row: the view's existing
    /// filter node, core-encoded, kept byte-verbatim.</summary>
    public JsonNode? PreservedNode { get; init; }

    public bool IsPreserved => PreservedNode is not null;

    /// <summary>Non-null for a GROUP row (builder.addGroup): the
    /// member expressions, OR-combined (the one-level mac group).</summary>
    public System.Collections.ObjectModel.ObservableCollection<BuilderConditionRow>?
        GroupMembers
    {
        get => _groupMembers;
        init
        {
            _groupMembers = value;
            if (value is not null)
            {
                value.CollectionChanged += (_, _) => NumberMembers();
            }
        }
    }

    public bool IsGroup => GroupMembers is not null;

    /// <summary>W7-7 PR 3 (#1246, R-4's one-stop rule): the row's
    /// identity, spoken by its CONTROLS. The row's container is layout —
    /// named, it was a second stop beside them — so the position its name
    /// carried moves onto the stops ("Condition 2", "Group 3", "Group 3
    /// condition 1": the mac BaseQueryBuilderRow.accessibilityLabel
    /// prefixes). Two rows' controls never share a name.</summary>
    public string RowName =>
        IsPreserved ? "Existing filters (preserved)"
        : _groupPosition > 0 ? $"Group {_groupPosition} condition {_position}"
        : IsGroup ? $"Group {_position}"
        : $"Condition {_position}";

    /// <summary>The expression box's name (R-4).</summary>
    public string ExpressionName => $"{RowName} expression";

    /// <summary>The Remove button's name (R-4).</summary>
    public string RemoveName => $"Remove {RowName}";

    /// <summary>Numbers <paramref name="rows"/> in order, 1-based, and each
    /// group's members under their group; the builder renumbers on every
    /// change to its rows.</summary>
    internal static void Number(IList<BuilderConditionRow> rows)
    {
        for (int index = 0; index < rows.Count; index++)
        {
            rows[index].Place(index + 1, groupPosition: 0);
        }
    }

    private void Place(int position, int groupPosition)
    {
        _position = position;
        _groupPosition = groupPosition;
        OnPropertyChanged(nameof(RowName));
        OnPropertyChanged(nameof(ExpressionName));
        OnPropertyChanged(nameof(RemoveName));
        NumberMembers();
    }

    private void NumberMembers()
    {
        if (_groupMembers is null)
        {
            return;
        }
        for (int index = 0; index < _groupMembers.Count; index++)
        {
            _groupMembers[index].Place(index + 1, _position);
        }
    }

    public string Expression
    {
        get => _expression;
        set => SetField(ref _expression, value);
    }

    /// <summary>Core's message + span, or null when valid/empty.</summary>
    public string? ValidationMessage
    {
        get => _validationMessage;
        set => SetField(ref _validationMessage, value);
    }

    /// <summary>The core-encoded Expr JSON for the CURRENT text; null
    /// until validated. The row contributes no filter node while
    /// invalid (the mac rule).</summary>
    public string? ExprJson { get; set; }

    public string Label =>
        IsPreserved ? "Existing filters (preserved)"
        : IsGroup ? "Any of:"
        : "Condition";
}

internal sealed class BuilderSortRow : BindableBase
{
    private string _property = string.Empty;
    private bool _ascending = true;

    public string Property
    {
        get => _property;
        set => SetField(ref _property, value);
    }

    public bool Ascending
    {
        get => _ascending;
        set => SetField(ref _ascending, value);
    }
}

internal sealed class BuilderFormulaRow : BindableBase
{
    private string _name = string.Empty;
    private string _expression = string.Empty;
    private string? _validationMessage;

    public string Name
    {
        get => _name;
        set => SetField(ref _name, value);
    }

    public string Expression
    {
        get => _expression;
        set => SetField(ref _expression, value);
    }

    public string? ValidationMessage
    {
        get => _validationMessage;
        set => SetField(ref _validationMessage, value);
    }
}

internal enum BuilderPreviewState
{
    Idle,
    Loading,
    Ready,
    Failed,
}

/// <summary>What the builder was opened FOR — decides which save
/// affordances exist (the mac EditingBaseView/EditingSavedQuery).</summary>
internal sealed record BuilderEditContext(
    string? ViewPath,
    int ViewIndex,
    string? SavedQueryId,
    string? SavedQueryName,
    string? SavedQueryDescription = null);

/// <summary>
/// W4-6 (#738) phase E5: the query builder (contracts C11, D-18) — an
/// in-window overlay's model. The query document is ALWAYS core-
/// produced JSON (the new-query seed comes from core via OpenDql →
/// BaseViewQueryJson; edit contexts start from the view's or saved
/// query's own JSON); the builder mutates filters/sort/formulas at
/// the node level with core-encoded expressions and previews through
/// OpenQuery → BaseExecute → ALWAYS CloseBase.
/// </summary>
internal sealed class BaseQueryBuilderViewModel : PanelWorkScheduler
{
    private readonly VaultSession _session;
    private readonly Action<A11yEvent> _announce;
    private readonly JsonObject _document;
    private int _previewGeneration;
    private BuilderPreviewState _previewState = BuilderPreviewState.Idle;
    private string? _previewMessage;
    private BasesResultSet? _previewResult;
    private string _combinator = "and";
    private string _saveError = string.Empty;

    private BaseQueryBuilderViewModel(
        VaultSession session,
        JsonObject document,
        BuilderEditContext context,
        Action<A11yEvent> announce,
        bool synchronousForTests)
        : base(synchronousForTests)
    {
        _session = session;
        _document = document;
        Context = context;
        _announce = announce;
        // R-4 (#1246): the rows' controls carry their position.
        ConditionRows.CollectionChanged += (_, _) => BuilderConditionRow.Number(ConditionRows);
        if (_document["filters"] is { } existing)
        {
            ConditionRows.Add(new BuilderConditionRow
            {
                PreservedNode = existing.DeepClone(),
            });
        }
        if (_document["sort"] is JsonArray sortArray)
        {
            // Existing sort keys enter read-only-ish: expr JSON has no
            // text rendering, so they surface by node count only and
            // are REPLACED wholesale when the user edits sort rows —
            // the same preserved-or-replaced rule as filters.
            PreservedSortCount = sortArray.Count;
        }
    }

    /// <summary>New query: the seed document is CORE's serialization
    /// of a minimal DQL query (never host-synthesized schema).</summary>
    public static BaseQueryBuilderViewModel NewQuery(
        VaultSession session,
        Action<A11yEvent> announce,
        bool synchronousForTests = false)
    {
        // The seed keeps core's own serialization untouched — every
        // field is schema-required, and the file.name column default
        // is an honest starting projection.
        var document = (JsonObject)JsonNode.Parse(NewQuerySeedJson(session))!;
        return new BaseQueryBuilderViewModel(
            session,
            document,
            new BuilderEditContext(null, 0, null, null),
            announce,
            synchronousForTests);
    }

    /// <summary>The new-query seed: core's serialization of a minimal DQL
    /// query. Also the empty draft a definition with no executable view opens
    /// on (WB-14, #1397).</summary>
    internal static string NewQuerySeedJson(VaultSession session)
    {
        ulong handle = session.OpenDql("TABLE file.name", thisPath: null);
        try
        {
            return session.BaseViewQueryJson(handle, 0);
        }
        finally
        {
            session.CloseBase(handle);
        }
    }

    /// <summary>Edit a view's filters (slate.bases.editViewFilters):
    /// starts from the view's own EDIT query JSON, fetched by the
    /// caller off the dispatcher (the document's ViewEditQueryJson
    /// seam — INV-6).</summary>
    public static BaseQueryBuilderViewModel ForView(
        VaultSession session,
        string editQueryJson,
        string viewPath,
        int viewIndex,
        Action<A11yEvent> announce,
        bool synchronousForTests = false) =>
        new(
            session,
            (JsonObject)JsonNode.Parse(editQueryJson)!,
            new BuilderEditContext(viewPath, viewIndex, null, null),
            announce,
            synchronousForTests);

    public static BaseQueryBuilderViewModel ForSavedQuery(
        VaultSession session,
        SavedQuery savedQuery,
        Action<A11yEvent> announce,
        bool synchronousForTests = false) =>
        new(
            session,
            SavedQueryDocument(savedQuery.QueryJson),
            new BuilderEditContext(
                null, 0, savedQuery.Id, savedQuery.Name, savedQuery.Description),
            announce,
            synchronousForTests);

    /// <summary>Plan 47 CB-45c (#1718; a find on the way): core stores a
    /// saved query in its envelope, <c>{"v":1,"query":{...}}</c>, and
    /// <c>GetSavedQuery</c> returns it as stored. The builder's document is
    /// the query inside it, as the Mac's <c>queryRoot</c> reads it. With the
    /// envelope as the document, the builder listed none of the saved
    /// filters, its preview and Save as base sent core JSON that is not a
    /// query, and Update saved query dropped every condition added in the
    /// builder (core reads only the envelope's query) while saying it had
    /// updated the query.
    ///
    /// Only version 1 is opened, the version core reads (a numeric
    /// <c>v</c> of 1, as core's <c>parse_saved_query_envelope</c> reads
    /// it). Any other envelope, which a newer Slate wrote, stays whole as
    /// the document (Codex round 2): core keeps such a row inert, so the
    /// builder previews nothing from it and Update saved query sends the
    /// envelope back, which core refuses in its own words. Opened, its
    /// inner query went back bare and core stored it as version 1,
    /// dropping the newer envelope.</summary>
    internal static JsonObject SavedQueryDocument(string queryJson)
    {
        var root = (JsonObject)JsonNode.Parse(queryJson)!;
        return root["v"] is JsonValue version
            && version.TryGetValue(out long v)
            && v == 1
            && root["query"] is JsonObject query
            ? (JsonObject)query.DeepClone()
            : root;
    }

    public BuilderEditContext Context { get; }

    /// <summary>The workspace's saved-query spoken-name authority
    /// (<c>WorkspaceViewModel.SavedQuerySpokenName</c>), handed in when the
    /// builder opens (WB-16, #1301 AR-56): the builder does not hold the Saved
    /// queries list. A builder no workspace opened speaks the bare
    /// name.</summary>
    internal Func<string, string, string> SavedQueryNamer { private get; set; } = static (_, name) => name;

    /// <summary>Plan 47 CB-46, 46-51b (#2190): the busy sentence while a
    /// rename, a move or an undo runs, else null, handed in by the workspace
    /// when the builder opens. A builder no workspace opened never
    /// refuses.</summary>
    internal Func<string?> StructuralChangeBusyReason { private get; set; } = static () => null;

    /// <summary>Plan 47 CB-46, 46-51b (#2190): the workspace's route that says
    /// the busy sentence during a change and answers true.</summary>
    internal Func<bool> ReportStructuralChangeBusy { private get; set; } = static () => false;

    /// <summary>A saved query as the Saved queries list names it.</summary>
    private string SavedQuerySpokenName(string id, string name) => SavedQueryNamer(id, name);

    public string Title =>
        Context.SavedQueryId is not null ? $"Edit saved query: {Context.SavedQueryName}"
        : Context.ViewPath is not null ? "Edit view filters"
        : "New Bases query";

    public System.Collections.ObjectModel.ObservableCollection<BuilderConditionRow>
        ConditionRows
    { get; } = [];

    public System.Collections.ObjectModel.ObservableCollection<BuilderSortRow>
        SortRows
    { get; } = [];

    public System.Collections.ObjectModel.ObservableCollection<BuilderFormulaRow>
        FormulaRows
    { get; } = [];

    public int PreservedSortCount { get; }

    /// <summary>"and" | "or" — the top-level combinator.</summary>
    public string Combinator
    {
        get => _combinator;
        set => SetField(ref _combinator, value);
    }

    public BuilderPreviewState PreviewState
    {
        get => _previewState;
        private set => SetField(ref _previewState, value);
    }

    public string? PreviewMessage
    {
        get => _previewMessage;
        private set => SetField(ref _previewMessage, value);
    }

    public BasesResultSet? PreviewResult
    {
        get => _previewResult;
        private set => SetField(ref _previewResult, value);
    }

    public event EventHandler? PreviewPublished;

    /// <summary>Inline save-error line (the mac
    /// baseQueryBuilderSaveError), cleared on any input change.</summary>
    public string SaveError
    {
        get => _saveError;
        set => SetField(ref _saveError, value);
    }

    // --- Conditions (builder.addCondition / addGroup /
    // editCondition [in-place text edit] / removeCondition) ---

    public BuilderConditionRow AddCondition()
    {
        var row = new BuilderConditionRow();
        ConditionRows.Add(row);
        return row;
    }

    public BuilderConditionRow AddGroup()
    {
        var row = new BuilderConditionRow { GroupMembers = [] };
        row.GroupMembers!.Add(new BuilderConditionRow());
        ConditionRows.Add(row);
        return row;
    }

    public void RemoveCondition(BuilderConditionRow row) =>
        _ = ConditionRows.Remove(row);

    /// <summary>Validate through core; empty input shows no error and
    /// contributes no node (the mac rule).</summary>
    public bool ValidateRow(BuilderConditionRow row)
    {
        string trimmed = row.Expression.Trim();
        if (trimmed.Length == 0)
        {
            row.ValidationMessage = null;
            row.ExprJson = null;
            return false;
        }
        BaseExpressionValidation validation =
            _session.ValidateBaseExpression(trimmed);
        if (!validation.Valid || validation.ExprJson is null)
        {
            string message = validation.Message ?? "Expression invalid";
            row.ValidationMessage = validation.SpanEnd > validation.SpanStart
                ? $"{message} at characters {validation.SpanStart}-{validation.SpanEnd}"
                : message;
            row.ExprJson = null;
            return false;
        }
        row.ValidationMessage = null;
        row.ExprJson = validation.ExprJson;
        return true;
    }

    public bool ValidateFormula(BuilderFormulaRow row)
    {
        string trimmed = row.Expression.Trim();
        if (trimmed.Length == 0 || row.Name.Trim().Length == 0)
        {
            row.ValidationMessage =
                trimmed.Length == 0 ? null : "Formula needs a name.";
            return false;
        }
        BaseExpressionValidation validation =
            _session.ValidateBaseExpression(trimmed);
        row.ValidationMessage = validation.Valid
            ? null
            : validation.Message ?? "Expression invalid";
        return validation.Valid;
    }

    // --- The query document ---

    /// <summary>Rebuild the document's filters/sort/formulas from the
    /// rows. Returns false (with the reason in SaveError) when the
    /// preserved row coexists with new conditions, and when ANY
    /// non-blank row fails validation — an invalid row must never be
    /// silently dropped from what gets saved (C11: semantics are
    /// never silently rewritten; red team round 1 found the drop
    /// could erase a view's filters while announcing success). Blank
    /// rows contribute nothing and block nothing (the mac rule).</summary>
    public bool SyncDocument()
    {
        var stmtNodes = new List<JsonNode>();
        JsonNode? preserved = null;
        foreach (BuilderConditionRow row in ConditionRows)
        {
            if (row.IsPreserved)
            {
                preserved = row.PreservedNode!.DeepClone();
                continue;
            }
            if (row.IsGroup)
            {
                var members = new List<JsonNode>();
                foreach (BuilderConditionRow member in row.GroupMembers!)
                {
                    if (ValidateRow(member) && member.ExprJson is { } memberJson)
                    {
                        members.Add(new JsonObject
                        {
                            ["Stmt"] = JsonNode.Parse(memberJson),
                        });
                    }
                    else if (member.Expression.Trim().Length > 0)
                    {
                        SaveError = member.ValidationMessage
                            ?? "Group condition invalid.";
                        return false;
                    }
                }
                if (members.Count > 0)
                {
                    stmtNodes.Add(new JsonObject
                    {
                        ["Or"] = new JsonArray([.. members]),
                    });
                }
                continue;
            }
            if (ValidateRow(row) && row.ExprJson is { } exprJson)
            {
                stmtNodes.Add(new JsonObject
                {
                    ["Stmt"] = JsonNode.Parse(exprJson),
                });
            }
            else if (row.Expression.Trim().Length > 0)
            {
                SaveError = row.ValidationMessage ?? "Condition invalid.";
                return false;
            }
        }
        if (preserved is not null && stmtNodes.Count > 0)
        {
            SaveError =
                "Existing filters cannot be combined with new conditions. "
                + "Remove the preserved row first.";
            return false;
        }
        if (preserved is not null)
        {
            _document["filters"] = preserved;
        }
        else if (stmtNodes.Count == 0)
        {
            _document.Remove("filters");
        }
        else if (stmtNodes.Count == 1)
        {
            _document["filters"] = stmtNodes[0];
        }
        else
        {
            _document["filters"] = new JsonObject
            {
                [Combinator == "or" ? "Or" : "And"] = new JsonArray([.. stmtNodes]),
            };
        }

        if (SortRows.Count > 0)
        {
            var sortArray = new JsonArray();
            foreach (BuilderSortRow sort in SortRows)
            {
                string property = sort.Property.Trim();
                if (property.Length == 0)
                {
                    continue;
                }
                BaseExpressionValidation validation =
                    _session.ValidateBaseExpression(property);
                if (!validation.Valid || validation.ExprJson is null)
                {
                    SaveError = $"Sort property invalid: {property}";
                    return false;
                }
                sortArray.Add(new JsonObject
                {
                    ["expr"] = JsonNode.Parse(validation.ExprJson),
                    ["ascending"] = sort.Ascending,
                });
            }
            _document["sort"] = sortArray;
        }

        if (FormulaRows.Count > 0)
        {
            var formulas = new JsonArray();
            foreach (BuilderFormulaRow formula in FormulaRows)
            {
                if (!ValidateFormula(formula))
                {
                    // Fully blank rows contribute nothing; a TYPED
                    // formula that fails must refuse the save, never
                    // vanish from it (red team round 1).
                    if (formula.Expression.Trim().Length == 0
                        && formula.Name.Trim().Length == 0)
                    {
                        continue;
                    }
                    SaveError = formula.ValidationMessage ?? "Formula invalid.";
                    return false;
                }
                BaseExpressionValidation validation =
                    _session.ValidateBaseExpression(formula.Expression.Trim());
                if (validation.ExprJson is { } exprJson)
                {
                    formulas.Add(new JsonArray(
                        JsonNode.Parse($"\"{formula.Name.Trim()}\""),
                        JsonNode.Parse(exprJson)));
                }
            }
            _document["formulas"] = formulas;
        }
        SaveError = string.Empty;
        return true;
    }

    public string QueryJson()
    {
        _ = SyncDocument();
        return _document.ToJsonString();
    }

    // --- Preview (300 ms debounce is the OVERLAY's job; this is the
    // guarded pipeline) ---

    public void RunPreview()
    {
        if (IsShutDown)
        {
            return;
        }
        if (!SyncDocument())
        {
            PreviewState = BuilderPreviewState.Failed;
            PreviewMessage = SaveError;
            AnnouncePreview();
            return;
        }
        string json = _document.ToJsonString();
        int generation = Interlocked.Increment(ref _previewGeneration);
        PreviewState = BuilderPreviewState.Loading;
        AnnouncePreview();
        StartWork(() => PreviewBody(generation, json));
    }

    private void PreviewBody(int generation, string json)
    {
        BasesResultSet result;
        try
        {
            ulong handle = _session.OpenQuery(json, thisPath: Context.ViewPath);
            try
            {
                using var cancel = new CancelToken();
                result = _session.BaseExecute(
                    handle, view: 0, thisPath: Context.ViewPath,
                    quickFilter: null, cancel);
            }
            finally
            {
                // ALWAYS closed — preview handles never leak (INV-2).
                _session.CloseBase(handle);
            }
        }
        catch (VaultException failure)
        {
            Post(() =>
            {
                if (Volatile.Read(ref _previewGeneration) != generation)
                {
                    return;
                }
                PreviewState = BuilderPreviewState.Failed;
                PreviewMessage = BasePhrase.ErrorDetail(failure);
                PreviewResult = null;
                AnnouncePreview();
                PreviewPublished?.Invoke(this, EventArgs.Empty);
            });
            return;
        }
        catch (ObjectDisposedException)
        {
            // The session died under the preview (vault teardown mid
            // overlay); there is no surface left to tell.
            return;
        }
        Post(() =>
        {
            if (Volatile.Read(ref _previewGeneration) != generation)
            {
                return;
            }
            if (result.ViewError is { Length: > 0 } viewError)
            {
                // A view error publishes FAILED, not ready (the mac
                // rule).
                PreviewState = BuilderPreviewState.Failed;
                PreviewMessage = viewError;
                PreviewResult = null;
            }
            else
            {
                PreviewState = BuilderPreviewState.Ready;
                PreviewMessage = null;
                PreviewResult = result;
            }
            AnnouncePreview();
            PreviewPublished?.Invoke(this, EventArgs.Empty);
        });
    }

    private void AnnouncePreview()
    {
        A11yEvent @event = PreviewState switch
        {
            BuilderPreviewState.Idle => new A11yEvent.BaseQueryPreviewIdle(),
            BuilderPreviewState.Loading => new A11yEvent.BaseQueryPreviewLoading(),
            BuilderPreviewState.Failed => new A11yEvent.BaseQueryPreviewFailed(
                PreviewMessage ?? string.Empty),
            _ => ReadyEvent(),
        };
        _announce(@event);
    }

    private A11yEvent ReadyEvent()
    {
        string? first = PreviewResult?.Rows.FirstOrDefault()?.AudioDescription;
        return new A11yEvent.BaseQueryPreviewReady(
            PreviewResult?.AudioSummary ?? string.Empty,
            string.IsNullOrWhiteSpace(first) ? null : first);
    }

    // --- Save flows ---

    /// <summary>Save as a NEW .base file (exclusive-create in core).</summary>
    public bool SaveAsBase(string path)
    {
        string trimmed = path.Trim();
        if (trimmed.Length == 0)
        {
            SaveError = "Enter a .base path before saving.";
            return false;
        }
        if (!trimmed.EndsWith(".base", StringComparison.Ordinal))
        {
            if (trimmed.EndsWith(".", StringComparison.Ordinal)
                || trimmed.Contains('.', StringComparison.Ordinal))
            {
                SaveError = "Base paths must end in .base.";
                return false;
            }
            trimmed += ".base";
        }
        // Plan 47 CB-46, 46-51b (#2190): refused inline, as a wrong path is;
        // the window puts the keys on the refusal.
        if (StructuralChangeBusyReason() is { } busy)
        {
            SaveError = busy;
            return false;
        }
        if (!SyncDocument())
        {
            return false;
        }
        try
        {
            _session.SaveQueryAsBase(_document.ToJsonString(), trimmed);
        }
        catch (VaultException failure)
        {
            SaveError = failure is VaultException.DestinationExists
                ? $"A file already exists at {trimmed}. Choose a different Base path."
                : $"Base file could not be saved: {BasePhrase.ErrorDetail(failure)}";
            return false;
        }
        SaveError = string.Empty;
        return true;
    }

    public bool SaveAsSavedQuery(string name, string? description)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            _announce(new A11yEvent.BasesSavedQueryNameNeeded());
            return false;
        }
        // Plan 47 CB-46, 46-51b (#2190): said, as its other refusals are.
        if (ReportStructuralChangeBusy())
        {
            return false;
        }
        if (!SyncDocument())
        {
            return false;
        }
        string created;
        try
        {
            created = _session.SaveQuery(
                trimmed, description, _document.ToJsonString(),
                SavedQuerySourceSyntax.Builder);
        }
        catch (VaultException failure)
        {
            _announce(new A11yEvent.BasesSavedQueryCreateFailed(BasePhrase.ErrorDetail(failure)));
            return false;
        }
        _announce(new A11yEvent.BasesSavedQueryCreated(SavedQuerySpokenName(created, trimmed)));
        return true;
    }

    public bool UpdateSavedQuery()
    {
        // Plan 47 CB-46, 46-51b (#2190): during a change the busy sentence is
        // said and nothing is written.
        if (Context.SavedQueryId is not { } id || ReportStructuralChangeBusy() || !SyncDocument())
        {
            return false;
        }
        try
        {
            // The ORIGINAL description rides through — core persists
            // this argument verbatim, and null silently erased an
            // existing description while announcing success (codex
            // round 7).
            _session.UpdateSavedQuery(
                id, Context.SavedQueryDescription, _document.ToJsonString(),
                SavedQuerySourceSyntax.Builder);
        }
        catch (VaultException failure)
        {
            _announce(new A11yEvent.BasesSavedQueryUpdateFailed(BasePhrase.ErrorDetail(failure)));
            return false;
        }
        // Its name now, not the one it had when the builder opened (WB-16
        // red team: a rename meanwhile).
        string current = Context.SavedQueryName ?? string.Empty;
        try
        {
            current = _session.GetSavedQuery(id).Name;
        }
        catch (VaultException)
        {
        }
        _announce(new A11yEvent.BasesSavedQueryUpdated(SavedQuerySpokenName(id, current)));
        return true;
    }

    /// <summary>Save to the edited view (contract C11): minimal
    /// BaseEdits over the document's own handle — filters from the
    /// EXPRESSION rows as the .base and/or YAML lists, formulas via
    /// SetFormula. Refuses when the preserved row coexists with new
    /// conditions, and when ANY typed row fails validation — a typo
    /// must never save less than what the user wrote (red team round
    /// 1: the silent drop could REMOVE a view's filters while
    /// announcing success). Every outcome is announced; the
    /// continuation runs on the UI context.</summary>
    public void SaveToView(BaseDocumentViewModel target, Action<bool> completed)
    {
        if (Context.ViewPath is null)
        {
            completed(false);
            return;
        }
        // WB-14 (#1397; mac's baseBuilderSaveEdits): a definition with no view
        // yet (saved empty, filters-only or mid-edit) gains the draft as its
        // first view — AddView, then every edit addressed to view 0.
        bool firstView = target.Views.Count == 0;
        uint view = firstView ? 0 : (uint)Context.ViewIndex;
        var edits = new List<BaseEdit>();
        if (firstView)
        {
            edits.Add(new BaseEdit.AddView("type: table"));
        }
        var expressions = new List<(bool IsGroup, List<string> Members)>();
        JsonNode? preserved = null;
        foreach (BuilderConditionRow row in ConditionRows)
        {
            if (row.IsPreserved)
            {
                preserved = row.PreservedNode;
                continue;
            }
            if (row.IsGroup)
            {
                var members = new List<string>();
                foreach (BuilderConditionRow member in row.GroupMembers!)
                {
                    if (ValidateRow(member))
                    {
                        members.Add(member.Expression.Trim());
                    }
                    else if (member.Expression.Trim().Length > 0)
                    {
                        RefuseSaveToView(
                            member.ValidationMessage ?? "group condition invalid",
                            completed);
                        return;
                    }
                }
                if (members.Count > 0)
                {
                    expressions.Add((true, members));
                }
                continue;
            }
            if (ValidateRow(row))
            {
                expressions.Add((false, [row.Expression.Trim()]));
            }
            else if (row.Expression.Trim().Length > 0)
            {
                RefuseSaveToView(
                    row.ValidationMessage ?? "condition invalid", completed);
                return;
            }
        }
        if (preserved is not null && expressions.Count > 0)
        {
            RefuseSaveToView(
                "existing filters cannot be combined with new conditions; "
                + "remove the preserved row first",
                completed);
            return;
        }
        if (preserved is null)
        {
            if (expressions.Count == 0)
            {
                // Reached only when every row is deliberately blank or
                // deleted — an intentional clear-all (typos refuse
                // above, so a mistake can no longer strip the view). A
                // new first view has no filters to remove.
                if (!firstView)
                {
                    edits.Add(new BaseEdit.RemoveViewKey(view, "filters"));
                }
            }
            else
            {
                edits.Add(new BaseEdit.SetViewFilters(
                    view, FiltersYaml(expressions)));
            }
        }
        foreach (BuilderFormulaRow formula in FormulaRows)
        {
            if (ValidateFormula(formula))
            {
                edits.Add(new BaseEdit.SetFormula(
                    formula.Name.Trim(), formula.Expression.Trim()));
            }
            else if (formula.Expression.Trim().Length > 0
                || formula.Name.Trim().Length > 0)
            {
                RefuseSaveToView(
                    formula.ValidationMessage ?? "formula invalid", completed);
                return;
            }
        }
        if (edits.Count == 0)
        {
            _announce(new A11yEvent.BasesBuilderSaved());
            completed(true);
            return;
        }
        target.ApplyBuilderEdits(edits, applied =>
        {
            if (applied)
            {
                SaveError = string.Empty;
                _announce(new A11yEvent.BasesBuilderSaved());
            }
            completed(applied);
        });
    }

    private void RefuseSaveToView(string detail, Action<bool> completed)
    {
        SaveError = char.ToUpperInvariant(detail[0]) + detail[1..];
        _announce(new A11yEvent.BasesViewSaveFailed(detail));
        completed(false);
    }

    /// <summary>The .base filters YAML — expression strings in an
    /// and/or list (the file's own authoring format; see the demo
    /// fixtures), quoted with the shared YAML quoting. Groups nest as
    /// one-level or: lists.</summary>
    internal string FiltersYaml(
        IReadOnlyList<(bool IsGroup, List<string> Members)> expressions)
    {
        // The fragment must START WITH THE KEY: core's
        // key_value_fragment embeds it verbatim then; otherwise it
        // would inline-prefix "filters: " ahead of a multiline block
        // and produce invalid YAML (measured: "mapping values are not
        // allowed in this context").
        var lines = new List<string>
        {
            "filters:",
            Combinator == "or" ? "  or:" : "  and:",
        };
        foreach ((bool isGroup, List<string> members) in expressions)
        {
            if (isGroup)
            {
                lines.Add("    - or:");
                foreach (string member in members)
                {
                    lines.Add("        - " + QuoteYaml(member));
                }
                continue;
            }
            lines.Add("    - " + QuoteYaml(members[0]));
        }
        return string.Join("\n", lines);
    }

    /// <summary>The ONE shared YAML quoter (red team round 1: two
    /// hand-rolled copies had diverged, one with no-op escapes).</summary>
    private static string QuoteYaml(string value) =>
        BaseDocumentViewModel.QuoteYamlString(value);

    /// <summary>A closed overlay must never publish or announce a
    /// late preview (red team round 1: the generation was not bumped,
    /// so an in-flight preview spoke into whatever surface came
    /// next).</summary>
    internal override void Shutdown()
    {
        base.Shutdown();
        Interlocked.Increment(ref _previewGeneration);
    }
}
