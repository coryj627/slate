// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SlateWindows.Commands;
using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests.Censuses;

/// <summary>
/// W6-2 PR C (#746), contract C-15 — the censuses, falsifiable, bound
/// semantically over the shell's compilation: the instance census (iii),
/// the load-starting census rebuilt transitive and rooted at the crossings
/// (iv), the preset's argument rule (v), the chord map's wall (vi), the
/// menu census (vii), the depth seam's one installer (viii), the
/// announcement boundary (ix), the no-host-trim census (xiv), the writer
/// census with the write class closed (xv), and the label theory (C-13).
/// </summary>
[Trait("census", "graph-navigator")]
[Trait("tier", "census")]
public sealed class GraphNavigatorCensus
{
    private const string TheNavigatorType = "SlateWindows.Graph.GraphNavigator";
    private const string ThePreferencesType = "SlateWindows.Graph.GraphPreferencesViewModel";
    private const string TheDocumentType = "SlateWindows.Graph.GraphDocumentViewModel";
    private const string TheLeafType = "SlateWindows.Graph.ConnectionsLeafViewModel";
    private const string TheWriterType = "SlateWindows.Graph.GraphConfigWriter";
    private const string TheStoreType = "SlateWindows.Graph.GraphConfigStore";
    private const string TheModelType = "SlateWindows.Graph.GraphDiagramModel";
    private const string TheDriverType = "SlateWindows.Graph.GraphLayoutDriver";
    private const string TheInspectorType = "SlateWindows.Graph.GraphInspectorViewModel";

    /// <summary>W6-2 PR E (Term X1; E-12 ii): ChangeFilter's one outside caller — the inspector's filter route.</summary>
    private static readonly string[] ChangeFilterCallers = ["Graph/GraphInspectorViewModel.cs:SetBackendFilter"];

    private static string OwnerOf(SyntaxNode node)
    {
        foreach (SyntaxNode ancestor in node.Ancestors())
        {
            switch (ancestor)
            {
                case MethodDeclarationSyntax method:
                    return method.Identifier.ValueText;
                case ConstructorDeclarationSyntax:
                    return "<ctor>";
                case PropertyDeclarationSyntax property:
                    return property.Identifier.ValueText;
                case FieldDeclarationSyntax field:
                    return field.Declaration.Variables[0].Identifier.ValueText;
            }
        }
        return "<top level>";
    }

    private static string DeclaredTypeOf(SemanticModel model, BaseObjectCreationExpressionSyntax creation) =>
        (model.GetTypeInfo(creation).Type ?? model.GetSymbolInfo(creation).Symbol?.ContainingType)?.ToDisplayString() ?? string.Empty;

    private static bool IsMethodOf(ISymbol? symbol, string type, string name) =>
        symbol is IMethodSymbol method && method.Name == name && method.ContainingType.ToDisplayString() == type;

    private static IEnumerable<ISymbol> Candidates(SymbolInfo info) =>
        info.Symbol is not null ? [info.Symbol] : info.CandidateSymbols;

    /// <summary>Every bound invocation and method-group reference of a method
    /// across the shell, by file and owner.</summary>
    private static List<string> CallersOf(string type, string name, bool includeInsideType = true)
    {
        var callers = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (InvocationExpressionSyntax invocation in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(invocation => ShellCompilation.CanName(invocation, name)))
            {
                if (Candidates(model.GetSymbolInfo(invocation)).Any(s => IsMethodOf(s, type, name)))
                {
                    if (!includeInsideType && OwnerTypeOf(model, invocation) == type)
                    {
                        continue;
                    }
                    callers.Add($"{relative}:{OwnerOf(invocation)}");
                }
            }
            foreach (ExpressionSyntax reference in source.Root.DescendantNodes().OfType<ExpressionSyntax>()
                .Where(reference => GraphAnnouncerCensus.IsAMethodGroupReference(reference) && ShellCompilation.CanName(reference, name)))
            {
                // `x?.Name(...)`: the name inside the member binding is the
                // conditional invocation's callee, not a method group.
                if (reference.Parent is MemberBindingExpressionSyntax)
                {
                    continue;
                }
                if (Candidates(model.GetSymbolInfo(reference)).Any(s => IsMethodOf(s, type, name)))
                {
                    if (!includeInsideType && OwnerTypeOf(model, reference) == type)
                    {
                        continue;
                    }
                    callers.Add($"{relative}:{OwnerOf(reference)} (a method-group reference)");
                }
            }
        }
        return callers.Order(StringComparer.Ordinal).ToList();
    }

    private static string OwnerTypeOf(SemanticModel model, SyntaxNode node)
    {
        TypeDeclarationSyntax? type = node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        return type is null ? string.Empty : model.GetDeclaredSymbol(type)?.ToDisplayString() ?? string.Empty;
    }

    private static List<string> CreationsOf(string type)
    {
        var creations = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (UsingDirectiveSyntax directive in source.Root.DescendantNodes().OfType<UsingDirectiveSyntax>())
            {
                if (directive.Alias is not null && directive.NamespaceOrType.ToString().EndsWith(type.Split('.')[^1], StringComparison.Ordinal))
                {
                    creations.Add($"{relative}:using alias {directive.Alias.Name}");
                }
            }
            foreach (BaseObjectCreationExpressionSyntax creation in source.Root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            {
                string declared = DeclaredTypeOf(model, creation);
                if (declared == type || (declared.Length == 0 && creation.ToString().Contains(type.Split('.')[^1], StringComparison.Ordinal)))
                {
                    creations.Add($"{relative}:{OwnerOf(creation)}");
                }
            }
        }
        return creations.Order(StringComparer.Ordinal).ToList();
    }

    private static string ShellRoot => SourceText.ShellSourceRoot();

    // --- (iii) the instance census ---------------------------------------------

    /// <summary>C-1, C-9, C-15 (iii): exactly one navigator and one
    /// preferences object are constructed in the shell — each by its
    /// workspace factory, each factory called once from the workspace's
    /// constructor as the field's direct assignment, outside any repeatable
    /// construct. W6-2 PR E (Term I6; E-12 i): the inspector view model
    /// joins the theory — one construction, after the preferences and the
    /// view state and before the navigator.</summary>
    [Fact]
    public void ExactlyOneNavigatorAndOnePreferencesAreConstructedInTheWorkspaceConstructor()
    {
        Assert.Equal(["Graph/WorkspaceViewModel.Graph.cs:NewGraphNavigator"], CreationsOf(TheNavigatorType));
        Assert.Equal(["Graph/WorkspaceViewModel.Graph.cs:NewGraphPreferences"], CreationsOf(ThePreferencesType));
        Assert.Equal(["Graph/WorkspaceViewModel.Graph.cs:NewGraphInspector"], CreationsOf(TheInspectorType));
        (string Relative, CSharpSource Source) workspace = ShellCompilation.Sources.Single(s => s.Relative == "WorkspaceViewModel.cs");
        int[] order =
        [
            .. new[] { "_graphViewState", "_graphPreferences", "_graphInspector", "_graphNavigator" }
                .Select(field => workspace.Source.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>()
                    .Where(a => a.Left is IdentifierNameSyntax left && left.Identifier.ValueText == field && a.Ancestors().OfType<ConstructorDeclarationSyntax>().Any())
                    .Min(a => a.SpanStart)),
        ];
        Assert.True(order.SequenceEqual(order.Order()), "the graph objects are constructed out of order — the view state, the preferences, the inspector, the navigator");
        foreach ((string factory, string field) in new[] { ("NewGraphNavigator", "_graphNavigator"), ("NewGraphPreferences", "_graphPreferences"), ("NewGraphInspector", "_graphInspector") })
        {
            var uses = new List<string>();
            foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
            {
                SemanticModel model = ShellCompilation.ModelFor(source);
                foreach (InvocationExpressionSyntax call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (!Candidates(model.GetSymbolInfo(call)).Any(s => IsMethodOf(s, "SlateWindows.WorkspaceViewModel", factory)))
                    {
                        continue;
                    }
                    bool direct = call.Parent is AssignmentExpressionSyntax { Left: IdentifierNameSyntax left } && left.Identifier.ValueText == field;
                    bool repeatable = call.Ancestors()
                        .TakeWhile(ancestor => ancestor is not ConstructorDeclarationSyntax)
                        .Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax
                            or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax
                            or IfStatementSyntax or ConditionalExpressionSyntax or SwitchStatementSyntax or SwitchExpressionSyntax
                            or QueryExpressionSyntax or TryStatementSyntax);
                    uses.Add($"{relative}:{OwnerOf(call)}{(direct ? string.Empty : " (not the field's direct assignment)")}{(repeatable ? " (inside a repeatable construct)" : string.Empty)}");
                }
                foreach (ExpressionSyntax reference in source.Root.DescendantNodes().OfType<ExpressionSyntax>().Where(GraphAnnouncerCensus.IsAMethodGroupReference))
                {
                    if (Candidates(model.GetSymbolInfo(reference)).Any(s => IsMethodOf(s, "SlateWindows.WorkspaceViewModel", factory)))
                    {
                        uses.Add($"{relative}:{OwnerOf(reference)} (a method-group reference)");
                    }
                }
            }
            Assert.Equal(["WorkspaceViewModel.cs:<ctor>"], uses);
        }
    }

    // --- (iv) the load-starting census, transitive and rooted -----------------

    /// <summary>C-15 (iv), IGN-15: every member of the document from which the
    /// scheduler's StartWorkAlwaysAsync is reachable through the document's
    /// own call graph is in a CLOSED list, and every outside invocation of a
    /// listed entry is in that entry's named set — Load from the follow
    /// method alone; Request from the navigator's needle and preset and the
    /// table view's external sort; Probe from the vault-change notification;
    /// the private arms from nowhere.</summary>
    [Fact]
    public void TheLoadStartingMembersAreTheClosedListAndTheirOutsideCallersTheNamedSets()
    {
        (string Relative, CSharpSource Source) documentFile = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphDocumentViewModel.cs");
        SemanticModel model = ShellCompilation.ModelFor(documentFile.Source);
        ClassDeclarationSyntax document = documentFile.Source.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText == "GraphDocumentViewModel");
        // The intra-type call graph: member → the document's members it invokes.
        var edges = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var starters = new HashSet<string>(StringComparer.Ordinal);
        foreach (MemberDeclarationSyntax member in document.Members)
        {
            string name = member switch
            {
                MethodDeclarationSyntax m => m.Identifier.ValueText,
                ConstructorDeclarationSyntax => "<ctor>",
                PropertyDeclarationSyntax p => p.Identifier.ValueText,
                _ => string.Empty,
            };
            if (name.Length == 0)
            {
                continue;
            }
            var callees = edges.TryGetValue(name, out HashSet<string>? existing) ? existing : (edges[name] = new HashSet<string>(StringComparer.Ordinal));
            foreach (InvocationExpressionSyntax call in member.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                foreach (ISymbol candidate in Candidates(model.GetSymbolInfo(call)))
                {
                    if (candidate is not IMethodSymbol callee)
                    {
                        continue;
                    }
                    if (callee.Name == "StartWorkAlwaysAsync")
                    {
                        _ = starters.Add(name);
                    }
                    else if (callee.ContainingType.ToDisplayString() == TheDocumentType)
                    {
                        _ = callees.Add(callee.Name);
                    }
                }
            }
            foreach (ExpressionSyntax reference in member.DescendantNodes().OfType<ExpressionSyntax>().Where(GraphAnnouncerCensus.IsAMethodGroupReference))
            {
                // An UNSUBSCRIPTION's operand wires no path (W6-2 PR D: the
                // retirement drops the view-state handler it subscribed).
                if (reference.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SubtractAssignmentExpression } unsubscribe
                    && ReferenceEquals(unsubscribe.Right, reference))
                {
                    continue;
                }
                foreach (ISymbol candidate in Candidates(model.GetSymbolInfo(reference)))
                {
                    if (candidate is not IMethodSymbol callee)
                    {
                        continue;
                    }
                    if (callee.Name == "StartWorkAlwaysAsync")
                    {
                        // W6-2 PR D (Term G4): the scheduler handed to the
                        // driver as a method group is a start too.
                        _ = starters.Add(name);
                    }
                    else if (callee.ContainingType.ToDisplayString() == TheDocumentType)
                    {
                        _ = callees.Add(callee.Name);
                    }
                }
            }
        }
        // W6-2 PR D (D-15 iii, DD-16): C-15 iv's closed list AMENDED — the
        // build, the epoch's fetch and the refresh join the two.
        Assert.Equal(["BuildDiagram", "FetchTopology", "Issue", "Probe", "RefreshDiagram"], starters.Order(StringComparer.Ordinal));
        // Transitive closure: every member reaching a starter.
        var reaching = new HashSet<string>(starters, StringComparer.Ordinal);
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach ((string member, HashSet<string> callees) in edges)
            {
                if (!reaching.Contains(member) && callees.Any(reaching.Contains))
                {
                    _ = reaching.Add(member);
                    grew = true;
                }
            }
        }
        // W6-2 PR D: the constructor reaches through the view-state handler it
        // subscribes (a filter change under Diagram mode rebuilds — Term G6);
        // SetMode, EnsureDiagram and the rebuild reach the build; the install
        // reaches the rebuild-once and the epoch; the refresh's apply reaches
        // the epoch and RefreshAgain's one more refresh.
        Assert.Equal(
            [
                "<ctor>",
                "ApplyRefresh",
                "ApplyRefreshForTests",
                "BuildDiagram",
                "ChangeFilter",
                "EnsureDiagram",
                "EnterDiagram",
                "FetchTopology",
                "InstallBuild",
                "Issue",
                "IssueReplacing",
                "Load",
                "OnViewStateChanged",
                "OpenEpoch",
                "Probe",
                "RebuildDiagram",
                "Receive",
                "ReceiveForTests",
                "RefreshDiagram",
                "RefreshDiagramForTests",
                "ReopenEpochForTests",
                "Request",
                "SetMode",
            ],
            reaching.Order(StringComparer.Ordinal));
        // The outside callers of each entry, bound across the shell.
        Assert.Equal(["Graph/WorkspaceViewModel.Graph.cs:GraphFollowActiveTab"], CallersOf(TheDocumentType, "Load", includeInsideType: false));
        Assert.Equal(
            ["Graph/GraphNavigator.cs:RunPreset", "Graph/GraphNavigator.cs:SetNameQuery", "Graph/GraphTableView.cs:OnExternalSort"],
            CallersOf(TheDocumentType, "Request", includeInsideType: false));
        Assert.Equal(["Graph/WorkspaceViewModel.Graph.cs:NotifyGraphOfVaultChange"], CallersOf(TheDocumentType, "Probe", includeInsideType: false));
        // W6-2 PR D (D-15 iii): the switch from the surface's choice alone; the
        // seat's build from the attach funnel alone; the rest from nowhere.
        Assert.Equal(["Graph/GraphDiagramView.cs:SwitchToTable", "Graph/GraphSurfaceView.cs:OnModeChosen"], CallersOf(TheDocumentType, "SetMode", includeInsideType: false));
        Assert.Equal(["Graph/WorkspaceViewModel.Graph.cs:AttachGraphDocumentTo"], CallersOf(TheDocumentType, "EnsureDiagram", includeInsideType: false));
        // W6-2 PR E (Term X1; E-12 ii): the inspector's filter route reaches
        // Request through ChangeFilter — the inspector view model's
        // SetBackendFilter is its one outside caller once T3 lands it.
        Assert.Equal(ChangeFilterCallers, CallersOf(TheDocumentType, "ChangeFilter", includeInsideType: false));
        foreach (string arm in new[]
        {
            "Issue", "IssueReplacing", "Receive", "ReceiveForTests",
            "ApplyRefresh", "ApplyRefreshForTests", "BuildDiagram", "EnterDiagram", "FetchTopology", "InstallBuild", "OnViewStateChanged", "OpenEpoch", "RebuildDiagram", "RefreshDiagram", "RefreshDiagramForTests", "ReopenEpochForTests",
        })
        {
            Assert.Empty(CallersOf(TheDocumentType, arm, includeInsideType: false));
        }
        // The driver (Term G4): the scheduler it was handed is invoked in its
        // step and its converge members alone, and those are the driver's own
        // — the settle's start and the cadence's tick.
        (string Relative, CSharpSource Source) driverFile = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphLayoutDriver.cs");
        SemanticModel driverModel = ShellCompilation.ModelFor(driverFile.Source);
        var schedulerInvocations = new List<string>();
        foreach (InvocationExpressionSyntax call in driverFile.Source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (Candidates(driverModel.GetSymbolInfo(call)).Any(s => s is IMethodSymbol { ContainingType.Name: "Scheduler" }))
            {
                schedulerInvocations.Add(OwnerOf(call));
            }
        }
        Assert.Equal(["Converge", "Step"], schedulerInvocations.Order(StringComparer.Ordinal));
        Assert.Equal(["Graph/GraphLayoutDriver.cs:StartSettle"], CallersOf(TheDriverType, "Converge"));
        Assert.Equal(["Graph/GraphLayoutDriver.cs:OnCadence", "Graph/GraphLayoutDriver.cs:StartSettle"], CallersOf(TheDriverType, "Step"));
        // W6-2 PR E (Term K2): the forces apply restarts the run (ED-5).
        Assert.Equal(
            ["Graph/GraphDocumentViewModel.cs:ApplyForces", "Graph/GraphDocumentViewModel.cs:ApplyRefresh", "Graph/GraphDocumentViewModel.cs:InstallBuild", "Graph/GraphDocumentViewModel.cs:OnMotionChanged"],
            CallersOf(TheDriverType, "StartSettle"));
    }

    /// <summary>C-15 (iv), IGP-23: the census is rooted at the crossings too —
    /// every GraphSnapshot, GraphTableRows and GraphGeneration invocation on
    /// a session anywhere in the shell is inside the document's Fetch (its
    /// FetchUnder body, W7-7 PR 7) or Probe (the leaf's generation probe is
    /// B2's, named) — and no Task.Run,
    /// ThreadPool, Thread, Dispatcher.BeginInvoke or InvokeAsync under Graph/
    /// reaches a load: the named sites are the leaf view's focus retries.</summary>
    [Fact]
    public void TheCrossingsAreRootedInFetchAndProbeAndNoSchedulerUnderGraphReachesALoad()
    {
        var crossings = new List<string>();
        var schedulers = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (InvocationExpressionSyntax call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                foreach (ISymbol candidate in Candidates(model.GetSymbolInfo(call)))
                {
                    // W7-7 PR 7 (codex PR 7 round 4, finding 5): the cancellable
                    // forms are the same crossings, under a token.
                    if (candidate is IMethodSymbol
                        {
                            Name: "GraphSnapshot" or "GraphTableRows" or "GraphGeneration" or "StartGraphLayout" or "GraphTopology"
                                or "GraphSnapshotCancellable" or "GraphTableRowsCancellable" or "GraphTopologyCancellable",
                        } method
                        && method.ContainingType.Name == "VaultSession")
                    {
                        crossings.Add($"{relative}:{OwnerOf(call)}:{method.Name}");
                    }
                    // W6-2 PR D (D-15 iii): the layout session's own crossings.
                    if (candidate is IMethodSymbol
                        {
                            Name: "Tick" or "RunToConvergence" or "Refresh" or "RefreshCancellable" or "NodeIds" or "Edges" or "NodeMetadata" or "Generation" or "PinNode" or "UnpinNode" or "SetForces",
                        } layout
                        && layout.ContainingType.Name is "LayoutSession" or "ILayoutSession")
                    {
                        crossings.Add($"{relative}:{OwnerOf(call)}:{layout.Name}");
                    }
                    // Term G8's three free functions: the two steps inside the
                    // renderer's two move members alone (GraphConstants is the
                    // once-fetched holder's, B-5).
                    if (candidate is IMethodSymbol { Name: "GraphSpatialStep" or "GraphStructuralStep" } step
                        && step.ContainingType.Name == "SlateUniffiMethods")
                    {
                        crossings.Add($"{relative}:{OwnerOf(call)}:{step.Name}");
                    }
                }
                if (!relative.StartsWith("Graph/", StringComparison.Ordinal))
                {
                    continue;
                }
                string callee = CSharpSource.Normalize(call.Expression);
                if (callee.EndsWith("Task.Run", StringComparison.Ordinal)
                    || callee.Contains("ThreadPool.", StringComparison.Ordinal)
                    || callee.EndsWith("Dispatcher.BeginInvoke", StringComparison.Ordinal)
                    || callee.EndsWith("Dispatcher.InvokeAsync", StringComparison.Ordinal)
                    || callee.EndsWith("BeginInvoke", StringComparison.Ordinal)
                    || callee.EndsWith("InvokeAsync", StringComparison.Ordinal))
                {
                    bool reachesALoad = call.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(inner =>
                        Candidates(model.GetSymbolInfo(inner)).Any(s => s is IMethodSymbol { Name: "Load" or "Request" or "Probe" or "Issue" or "IssueReplacing" } m
                            && m.ContainingType.ToDisplayString() is TheDocumentType or TheLeafType));
                    schedulers.Add($"{relative}:{OwnerOf(call)}{(reachesALoad ? " (reaches a load)" : string.Empty)}");
                }
            }
            foreach (ObjectCreationExpressionSyntax creation in source.Root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
            {
                if (relative.StartsWith("Graph/", StringComparison.Ordinal) && creation.Type.ToString() is "Thread" or "System.Threading.Thread")
                {
                    schedulers.Add($"{relative}:{OwnerOf(creation)} (new Thread)");
                }
                // W6-2 PR D (DD-10, D-15 iii): every timer under Graph/ is named
                // — the driver's cadence is the ONE that issues a scheduler step.
                if (relative.StartsWith("Graph/", StringComparison.Ordinal) && creation.Type.ToString() is "DispatcherTimer" or "System.Windows.Threading.DispatcherTimer")
                {
                    schedulers.Add($"{relative}:{OwnerOf(creation)} (new DispatcherTimer)");
                }
            }
        }
        // W6-2 PR D (D-15 iii, Term G8): the layout names — StartGraphLayout and
        // the build's four reads inside BuildDiagram's compute; GraphTopology
        // inside FetchTopology's; Refresh and its three reads inside
        // RefreshDiagram's; Tick and RunToConvergence inside the driver's two
        // computes; PinNode/UnpinNode inside the model's TogglePin; SetForces
        // inside the model's SetForces — every receiver the gate's lambda
        // parameter (the gate fact).
        Assert.Equal(
            [
                "Graph/ConnectionsLeafViewModel.cs:Probe:GraphGeneration",
                "Graph/GraphDiagramModel.cs:SetForces:SetForces",
                "Graph/GraphDiagramModel.cs:TogglePin:PinNode",
                "Graph/GraphDiagramModel.cs:TogglePin:UnpinNode",
                "Graph/GraphDiagramView.cs:SpatialMove:GraphSpatialStep",
                "Graph/GraphDiagramView.cs:StructuralMove:GraphStructuralStep",
                "Graph/GraphDocumentViewModel.cs:BuildDiagram:Edges",
                "Graph/GraphDocumentViewModel.cs:BuildDiagram:Generation",
                "Graph/GraphDocumentViewModel.cs:BuildDiagram:NodeIds",
                "Graph/GraphDocumentViewModel.cs:BuildDiagram:NodeMetadata",
                "Graph/GraphDocumentViewModel.cs:BuildDiagram:StartGraphLayout",
                "Graph/GraphDocumentViewModel.cs:FetchTopology:GraphTopologyCancellable",
                "Graph/GraphDocumentViewModel.cs:FetchUnder:GraphSnapshotCancellable",
                "Graph/GraphDocumentViewModel.cs:FetchUnder:GraphTableRowsCancellable",
                "Graph/GraphDocumentViewModel.cs:Probe:GraphGeneration",
                "Graph/GraphDocumentViewModel.cs:RefreshDiagram:Edges",
                "Graph/GraphDocumentViewModel.cs:RefreshDiagram:NodeIds",
                "Graph/GraphDocumentViewModel.cs:RefreshDiagram:NodeMetadata",
                "Graph/GraphDocumentViewModel.cs:RefreshDiagram:RefreshCancellable",
                "Graph/GraphLayoutDriver.cs:Converge:RunToConvergence",
                "Graph/GraphLayoutDriver.cs:Step:Tick",
            ],
            crossings.Order(StringComparer.Ordinal));
        // W7-7 PR 7 (codex PR 7 round 4, finding 5): FetchUnder is Fetch's body
        // under its native token — Fetch is its one caller.
        Assert.Equal(["Graph/GraphDocumentViewModel.cs:Fetch"], CallersOf(TheDocumentType, "FetchUnder"));
        // The named sites — the leaf view's focus retries, the relay's
        // marshalling and the three timers (the relay's window, the
        // preferences' save, the driver's cadence) — none reaching a load.
        Assert.Equal(
            [
                "Graph/ConnectionsLeafView.cs:<ctor>",
                "Graph/ConnectionsLeafView.cs:RetryFocusInside",
                "Graph/GraphAnnouncer.cs:<ctor> (new DispatcherTimer)",
                "Graph/GraphAnnouncer.cs:Emit",
                "Graph/GraphLayoutDriver.cs:NewTimer (new DispatcherTimer)",
                "Graph/GraphPreferencesViewModel.cs:<ctor> (new DispatcherTimer)",
            ],
            schedulers.Order(StringComparer.Ordinal));
    }

    // --- W6-2 PR D (D-15 ii, iii): the instance census and the gate's wall ------

    /// <summary>D-15 (ii): at most one GraphDiagramModel per document —
    /// constructed in BuildDiagram's compute alone, outside any repeatable
    /// construct but the compute's own lambda — and exactly one
    /// GraphLayoutDriver per model, born in the model's constructor.</summary>
    [Fact]
    public void ExactlyOneDiagramModelIsConstructedInTheBuildAndOneDriverPerModel()
    {
        Assert.Equal(["Graph/GraphDocumentViewModel.cs:BuildDiagram"], CreationsOf(TheModelType));
        Assert.Equal(["Graph/GraphDiagramModel.cs:<ctor>"], CreationsOf(TheDriverType));
        (string Relative, CSharpSource Source) documentFile = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphDocumentViewModel.cs");
        SemanticModel model = ShellCompilation.ModelFor(documentFile.Source);
        ObjectCreationExpressionSyntax creation = documentFile.Source.Root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Single(c => DeclaredTypeOf(model, c) == TheModelType);
        // Inside the compute lambda and nothing else that repeats: no loop, no
        // local function, no conditional around the construction.
        Assert.DoesNotContain(
            creation.Ancestors().TakeWhile(ancestor => ancestor is not MethodDeclarationSyntax),
            ancestor => ancestor is ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax
                or IfStatementSyntax or ConditionalExpressionSyntax or SwitchStatementSyntax or SwitchExpressionSyntax
                or LocalFunctionStatementSyntax);
        Assert.Single(creation.Ancestors().OfType<AnonymousFunctionExpressionSyntax>());
    }

    /// <summary>D-15 (iii), the GATE arm (Term G7; IGR-1, IGS-1, IGS-2, IGT-2):
    /// the model's session field is private and referenced by the constructor's
    /// assignment, WithSession and the one disposal site FreeHandle alone,
    /// whose callers are WithSession and Retire; every layout-session
    /// invocation's receiver is the lambda parameter of a WithSession call; the
    /// ONE LayoutSession-typed expression outside the model is
    /// StartGraphLayout's result in the build's compute, used as the model
    /// constructor's argument and nowhere else; no other LayoutSession-typed
    /// field, property, parameter or local exists under Graph/; and no
    /// handler under Graph/ names ObjectDisposedException.</summary>
    [Fact]
    public void TheLayoutSessionIsReachableThroughTheGateAloneAndNothingCatchesItsDisposal()
    {
        (string Relative, CSharpSource Source) modelFile = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphDiagramModel.cs");
        SemanticModel modelModel = ShellCompilation.ModelFor(modelFile.Source);
        ClassDeclarationSyntax modelClass = modelFile.Source.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText == "GraphDiagramModel");
        FieldDeclarationSyntax sessionField = modelClass.Members.OfType<FieldDeclarationSyntax>()
            .Single(f => f.Declaration.Type.ToString() == "LayoutSession");
        Assert.Contains(sessionField.Modifiers, m => m.IsKind(SyntaxKind.PrivateKeyword));
        Assert.Contains(sessionField.Modifiers, m => m.IsKind(SyntaxKind.ReadOnlyKeyword));
        string fieldName = sessionField.Declaration.Variables.Single().Identifier.ValueText;
        IFieldSymbol fieldSymbol = (IFieldSymbol)modelModel.GetDeclaredSymbol(sessionField.Declaration.Variables.Single())!;
        var fieldReaders = new List<string>();
        foreach (IdentifierNameSyntax identifier in modelClass.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (identifier.Identifier.ValueText == fieldName
                && SymbolEqualityComparer.Default.Equals(modelModel.GetSymbolInfo(identifier).Symbol, fieldSymbol))
            {
                fieldReaders.Add(OwnerOf(identifier));
            }
        }
        Assert.Equal(["<ctor>", "FreeHandle", "WithSession"], fieldReaders.Order(StringComparer.Ordinal));
        Assert.Equal(["Graph/GraphDiagramModel.cs:Retire", "Graph/GraphDiagramModel.cs:WithSession"], CallersOf(TheModelType, "FreeHandle"));
        // Every session invocation anywhere under Graph/: its receiver is the
        // parameter of a lambda that is WithSession's first argument.
        var outsideTheGate = new List<string>();
        var sessionTyped = new List<string>();
        var disposalHandlers = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            if (!relative.StartsWith("Graph/", StringComparison.Ordinal))
            {
                continue;
            }
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (InvocationExpressionSyntax call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (!Candidates(model.GetSymbolInfo(call)).Any(s => s is IMethodSymbol m && m.ContainingType.Name is "LayoutSession" or "ILayoutSession" && m.Name != "Dispose"))
                {
                    continue;
                }
                bool throughTheGate = call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver }
                    && model.GetSymbolInfo(receiver).Symbol is IParameterSymbol parameter
                    && parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction }
                    && receiver.Ancestors().OfType<AnonymousFunctionExpressionSyntax>().Any(lambda =>
                        lambda.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax gateCall } } argument
                        && ReferenceEquals(gateCall.ArgumentList.Arguments[0], argument)
                        && Candidates(model.GetSymbolInfo(gateCall)).Any(s => IsMethodOf(s, TheModelType, "WithSession")));
                if (!throughTheGate)
                {
                    outsideTheGate.Add($"{relative}:{OwnerOf(call)}:{call.Expression}");
                }
            }
            // The LayoutSession-typed declarations and expressions outside the model.
            foreach (SyntaxNode node in source.Root.DescendantNodes())
            {
                switch (node)
                {
                    case VariableDeclarationSyntax declaration when model.GetTypeInfo(declaration.Type).Type?.Name == "LayoutSession":
                        // The model's own field is the one allowed declaration.
                        if (!(relative == "Graph/GraphDiagramModel.cs" && declaration.Parent is FieldDeclarationSyntax))
                        {
                            sessionTyped.Add($"{relative}:{OwnerOf(declaration)} (a declaration)");
                        }
                        break;
                    case PropertyDeclarationSyntax property when model.GetTypeInfo(property.Type).Type?.Name == "LayoutSession":
                        sessionTyped.Add($"{relative}:{property.Identifier.ValueText} (a property)");
                        break;
                    case ParameterSyntax parameter when parameter.Type is not null && model.GetTypeInfo(parameter.Type).Type?.Name == "LayoutSession"
                        && !(relative == "Graph/GraphDiagramModel.cs" && parameter.Parent?.Parent is ConstructorDeclarationSyntax):
                        sessionTyped.Add($"{relative}:{OwnerOf(parameter)} (a parameter {parameter.Identifier.ValueText})");
                        break;
                    case InvocationExpressionSyntax invocation when Candidates(model.GetSymbolInfo(invocation)).Any(s => s is IMethodSymbol { Name: "StartGraphLayout" }):
                        // The dataflow arm: the result is the model constructor's argument.
                        bool intoTheConstructor = invocation.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: ObjectCreationExpressionSyntax creation } }
                            && DeclaredTypeOf(model, creation) == TheModelType;
                        sessionTyped.Add($"{relative}:{OwnerOf(invocation)} (StartGraphLayout{(intoTheConstructor ? " into the model constructor" : " HELD")})");
                        break;
                    case CatchDeclarationSyntax catchDeclaration when catchDeclaration.Type.ToString().Contains("ObjectDisposedException", StringComparison.Ordinal):
                        disposalHandlers.Add($"{relative}:{OwnerOf(catchDeclaration)}");
                        break;
                    case IdentifierNameSyntax identifier when identifier.Identifier.ValueText == "ObjectDisposedException":
                        disposalHandlers.Add($"{relative}:{OwnerOf(identifier)} (named)");
                        break;
                    default:
                        break;
                }
            }
        }
        Assert.Empty(outsideTheGate);
        Assert.Equal(["Graph/GraphDocumentViewModel.cs:BuildDiagram (StartGraphLayout into the model constructor)"], sessionTyped);
        Assert.Empty(disposalHandlers);
    }

    // --- W6-2 PR D (D-15 ii, iv, x): the renderer's instance, the posting wall, the tokens ---

    private const string TheRendererType = "SlateWindows.Graph.GraphDiagramView";

    /// <summary>D-15 (ii): exactly one renderer per surface, constructed in the
    /// surface's constructor; its peers are minted by the renderer alone.</summary>
    [Fact]
    public void ExactlyOneRendererIsConstructedInTheSurfaceConstructor()
    {
        Assert.Equal(["Graph/GraphSurfaceView.cs:<ctor>"], CreationsOf(TheRendererType));
        Assert.Equal(["Graph/GraphDiagramView.cs:RebuildVisibleSet"], CreationsOf("SlateWindows.Graph.GraphNodeAutomationPeer"));
        Assert.Equal(["Graph/GraphDiagramView.cs:RebuildVisibleSet"], CreationsOf("SlateWindows.Graph.GraphTierSummaryAutomationPeer"));
    }

    /// <summary>D-15 (iv): the renderer, the peers, the driver and the model
    /// POST nothing — no instance member of the announcer is invoked in the
    /// four files; <c>RenderLabel</c>, the static render without a post, is
    /// the one announcer name they may reach.</summary>
    [Fact]
    public void TheRendererThePeersTheDriverAndTheModelPostNothing()
    {
        string[] files = ["Graph/GraphDiagramView.cs", "Graph/GraphDiagramPeers.cs", "Graph/GraphLayoutDriver.cs", "Graph/GraphDiagramModel.cs"];
        var posts = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources.Where(s => files.Contains(s.Relative)))
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (InvocationExpressionSyntax call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                foreach (ISymbol candidate in Candidates(model.GetSymbolInfo(call)))
                {
                    if (candidate is IMethodSymbol method
                        && (method.ContainingType.Name == "GraphAnnouncer" || method.ContainingType.Name == "A11yAnnouncer")
                        && !(method.IsStatic && method.Name == "RenderLabel"))
                    {
                        posts.Add($"{relative}:{OwnerOf(call)}:{method.Name}");
                    }
                }
            }
        }
        Assert.Empty(posts);
    }

    /// <summary>D-15 (x), D-10: the token-drift census — every
    /// <c>Slate.Graph.*</c> key the renderer looks up (its literal list) is
    /// declared as a brush in the three dictionaries, every declared graph
    /// brush is looked up, and no other <c>Slate.Graph.</c> literal exists
    /// under Graph/ outside the renderer's list.</summary>
    [Fact]
    public void EveryGraphTokenTheRendererLooksUpIsDeclaredInEveryDictionaryAndViceVersa()
    {
        string[] lookedUp = [.. GraphDiagramView.TokenKeys.Order(StringComparer.Ordinal)];
        Assert.Equal(lookedUp.Length, lookedUp.Distinct(StringComparer.Ordinal).Count());
        foreach (string dictionary in new[] { "Slate.Light.xaml", "Slate.Dark.xaml", "Slate.Contrast.xaml" })
        {
            XDocument xaml = XDocument.Load(Path.Combine(ShellRoot, "Themes", dictionary));
            string[] declared = [.. xaml.Descendants()
                .Where(e => e.Name.LocalName == "SolidColorBrush")
                .Select(e => e.Attributes().Single(a => a.Name.LocalName == "Key").Value)
                .Where(key => key.StartsWith("Slate.Graph.", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)];
            Assert.Equal(lookedUp, declared);
        }
        // The literals under Graph/: the renderer's list and nothing else.
        var literals = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            if (!relative.StartsWith("Graph/", StringComparison.Ordinal))
            {
                continue;
            }
            foreach (LiteralExpressionSyntax literal in source.Root.DescendantNodes().OfType<LiteralExpressionSyntax>())
            {
                if (literal.IsKind(SyntaxKind.StringLiteralExpression) && literal.Token.ValueText.StartsWith("Slate.Graph.", StringComparison.Ordinal))
                {
                    literals.Add($"{relative}:{literal.Token.ValueText}");
                }
            }
        }
        Assert.Equal([.. lookedUp.Select(key => "Graph/GraphDiagramView.cs:" + key)], literals.Order(StringComparer.Ordinal));
    }

    // --- (v) the preset's argument ------------------------------------------------

    /// <summary>C-15 (v), C-4: the preset's ApplyQuery argument is DIRECTLY the
    /// GraphPresetQuery crossing's invocation; the restore's is the recorded
    /// local; no ApplyQuery under the navigator takes a literal record.</summary>
    [Fact]
    public void ThePresetsApplyQueryArgumentIsTheCrossingsInvocation()
    {
        (string Relative, CSharpSource Source) file = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphNavigator.cs");
        SemanticModel model = ShellCompilation.ModelFor(file.Source);
        MethodDeclarationSyntax runPreset = file.Source.Method("RunPreset");
        var arguments = new List<string>();
        foreach (InvocationExpressionSyntax call in runPreset.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (!Candidates(model.GetSymbolInfo(call)).Any(s => IsMethodOf(s, "SlateWindows.Graph.GraphViewState", "ApplyQuery")))
            {
                continue;
            }
            ExpressionSyntax argument = call.ArgumentList.Arguments.Single().Expression;
            bool crossing = argument is InvocationExpressionSyntax crossingCall
                && Candidates(model.GetSymbolInfo(crossingCall)).Any(s => s is IMethodSymbol { Name: "GraphPresetQuery" } m && m.ContainingType.Name == "SlateUniffiMethods");
            arguments.Add(crossing ? "the crossing" : argument is IdentifierNameSyntax id ? "local " + id.Identifier.ValueText : "OTHER: " + argument);
        }
        Assert.Equal(["the crossing", "local recorded"], arguments);
        Assert.DoesNotContain(
            file.Source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>(),
            call => Candidates(model.GetSymbolInfo(call)).Any(s => IsMethodOf(s, "SlateWindows.Graph.GraphViewState", "ApplyQuery"))
                && call.ArgumentList.Arguments.Single().Expression is BaseObjectCreationExpressionSyntax);
    }

    // --- (vi) the chord map's wall -------------------------------------------------

    /// <summary>C-1, C-15 (vi): HandleKey is the canvas navigator's body verbatim —
    /// the null guard, ONE AttachPresenter, and the return of the map's
    /// TryGetValue joined to the handler's call; no branch, no other statement.</summary>
    [Fact]
    public void TheHandleKeyBodyIsTheFourStatements()
    {
        MethodDeclarationSyntax handleKey = CSharpSource.Load("Graph", "GraphNavigator.cs").Method("HandleKey");
        Assert.NotNull(handleKey.Body);
        StatementSyntax[] statements = [.. handleKey.Body!.Statements];
        Assert.Equal(3, statements.Length);
        Assert.True(
            statements[0] is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax guard }
                && CSharpSource.Normalize(guard.Expression) == "ArgumentNullException.ThrowIfNull",
            "the first statement is not the null guard");
        Assert.True(
            statements[1] is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax attach }
                && CSharpSource.Normalize(attach.Expression) == "AttachPresenter",
            "the second statement is not the one AttachPresenter");
        Assert.True(
            statements[2] is ReturnStatementSyntax
            {
                Expression: BinaryExpressionSyntax
                {
                    Left: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "TryGetValue" } } lookup,
                    Right: InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "action" } },
                } and { OperatorToken.ValueText: "&&" },
            } && CSharpSource.Normalize(((MemberAccessExpressionSyntax)lookup.Expression).Expression) == "_chords",
            "the third statement is not the map's TryGetValue joined to the handler's call");
        Assert.Empty(handleKey.Body.DescendantNodes().OfType<IfStatementSyntax>());
        Assert.Empty(handleKey.Body.DescendantNodes().OfType<SwitchStatementSyntax>());
        // The canvas navigator's is the same three, so the two cannot drift apart.
        MethodDeclarationSyntax canvas = CSharpSource.Load("Canvas", "CanvasNavigator.cs").Method("HandleKey");
        Assert.Equal(
            canvas.Body!.Statements.Select(s => CSharpSource.Normalize(s)),
            statements.Select(s => CSharpSource.Normalize(s)));
    }

    /// <summary>C-1, C-15 (vi) — the registration half of the wall (IPG-6):
    /// <c>AddChord</c> is invoked from <c>Bind</c> alone, its body is the
    /// map's THROWING <c>Add</c>, and nothing else writes <c>_chords</c> —
    /// no indexer assignment anywhere in the type. Without this, replacing
    /// <c>_chords.Add(...)</c> with <c>_chords[...] = ...</c> silently
    /// accepted a duplicate registration, and the fact that claimed to
    /// forbid it was asserting `Dictionary.Add` on a dictionary of its own.
    /// </summary>
    [Fact]
    public void TheChordMapHasOneWriterAndAThrowingAdd()
    {
        (string Relative, CSharpSource Source) file = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphNavigator.cs");
        SemanticModel model = ShellCompilation.ModelFor(file.Source);

        // (a) AddChord's callers, bound, are Bind's alone — across the SHELL,
        // so a second registrar anywhere is a failure, method groups included.
        var callers = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel each = ShellCompilation.ModelFor(source);
            foreach (InvocationExpressionSyntax call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (Candidates(each.GetSymbolInfo(call)).Any(s => IsMethodOf(s, TheNavigatorType, "AddChord")))
                {
                    callers.Add($"{relative}:{OwnerOf(call)}");
                }
            }
            foreach (ExpressionSyntax reference in source.Root.DescendantNodes().OfType<ExpressionSyntax>().Where(GraphAnnouncerCensus.IsAMethodGroupReference))
            {
                if (Candidates(each.GetSymbolInfo(reference)).Any(s => IsMethodOf(s, TheNavigatorType, "AddChord")))
                {
                    callers.Add($"{relative}:{OwnerOf(reference)} (a method group)");
                }
            }
        }
        Assert.Equal(
            // W6-2 PR D (Term V3): the four viewport chords join the two.
            ["Graph/GraphNavigator.cs:Bind", "Graph/GraphNavigator.cs:Bind", "Graph/GraphNavigator.cs:Bind", "Graph/GraphNavigator.cs:Bind", "Graph/GraphNavigator.cs:Bind", "Graph/GraphNavigator.cs:Bind"],
            callers.OrderBy(c => c, StringComparer.Ordinal));

        // (b) AddChord's body IS the map's Add — the throwing one, by name.
        MethodDeclarationSyntax addChord = file.Source.Method("AddChord");
        InvocationExpressionSyntax body = Assert.IsType<InvocationExpressionSyntax>(
            addChord.ExpressionBody?.Expression
            ?? ((ExpressionStatementSyntax)addChord.Body!.Statements.Single()).Expression);
        MemberAccessExpressionSyntax target = Assert.IsType<MemberAccessExpressionSyntax>(body.Expression);
        Assert.Equal("Add", target.Name.Identifier.ValueText);
        Assert.Equal("_chords", CSharpSource.Normalize(target.Expression));

        // (c) NOTHING else writes the map: no indexer assignment to _chords,
        // and every other invocation on it is a read (TryGetValue, Keys).
        foreach (AssignmentExpressionSyntax assignment in file.Source.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            Assert.False(
                assignment.Left is ElementAccessExpressionSyntax element
                    && CSharpSource.Normalize(element.Expression) == "_chords",
                $"{OwnerOf(assignment)} writes the map through its indexer, which accepts a duplicate");
        }
        string[] mutators = [.. file.Source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is MemberAccessExpressionSyntax access
                && CSharpSource.Normalize(access.Expression) == "_chords")
            .Select(call => ((MemberAccessExpressionSyntax)call.Expression).Name.Identifier.ValueText)
            .Where(name => name is not ("TryGetValue" or "ContainsKey"))];
        Assert.Equal(["Add"], mutators);
    }

    /// <summary>Rule F, Term F2 — the window's THREE hold-ending edges
    /// (IPG-7, IPG-11, IPG-17): the hold on a deactivated window ends on
    /// <c>Activated</c>, and a hold that ends with the keys landing
    /// elsewhere ends on <c>GotKeyboardFocus</c> — each only exists if it is
    /// subscribed. All three are hooked in <c>HookWindow</c> and detached in
    /// <c>UnhookWindow</c>, symmetrically. This is the deterministic proof:
    /// no in-process fact can raise an OS activation, and the behavioural
    /// menu facts depend on a desktop that will open one, so deleting an
    /// edge must fail HERE, on every machine.</summary>
    [Fact]
    public void TheWindowsThreeFocusEdgesAreHookedAndUnhookedTogether()
    {
        (string Relative, CSharpSource Source) file = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphSurfaceView.cs");
        var edges = new List<string>();
        foreach (AssignmentExpressionSyntax assignment in file.Source.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Left is not MemberAccessExpressionSyntax access
                || access.Name.Identifier.ValueText is not ("Activated" or "Deactivated" or "GotKeyboardFocus"))
            {
                continue;
            }
            string sign = assignment.OperatorToken.ValueText;
            if (sign is "+=" or "-=")
            {
                // The HANDLER too (IPG-39): the six strings held while the
                // product cross-wired `Activated += OnWindowDeactivated`,
                // which leaves a restoration held exactly where it should be
                // delivered.
                edges.Add(
                    $"{OwnerOf(assignment)}:{sign}{access.Name.Identifier.ValueText}"
                    + $"={CSharpSource.Normalize(assignment.Right)}");
            }
        }
        Assert.Equal(
            [
                "HookWindow:+=Activated=OnWindowActivated",
                "HookWindow:+=Deactivated=OnWindowDeactivated",
                "HookWindow:+=GotKeyboardFocus=OnHostFocusMoved",
                "UnhookWindow:-=Activated=OnWindowActivated",
                "UnhookWindow:-=Deactivated=OnWindowDeactivated",
                "UnhookWindow:-=GotKeyboardFocus=OnHostFocusMoved",
            ],
            edges.OrderBy(e => e, StringComparer.Ordinal));
    }

    // --- (vii) the menu census --------------------------------------------------

    /// <summary>C-9, C-12, C-15 (vii): the XAML declares the Verbosity submenu
    /// EMPTY (no CheckMenuItem, no ItemsSource); the populating loop iterates
    /// the preferences' Choices, bound; and ObserveWorkspace wires and
    /// unwires the graph for every observed workspace.</summary>
    [Fact]
    public void TheVerbositySubmenuIsBuiltFromTheVectorAndWiredPerWorkspace()
    {
        XElement submenu = XDocument.Load(Path.Combine(ShellRoot, "MainWindow.xaml")).Descendants()
            .Single(element => element.Attributes().Any(a => a.Name.LocalName.EndsWith("AutomationId", StringComparison.Ordinal) && a.Value == "GraphVerbosityMenu"));
        Assert.Empty(submenu.Elements());
        Assert.Null(submenu.Attribute("ItemsSource"));
        (string Relative, CSharpSource Source) builder = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphVerbosityMenu.cs");
        SemanticModel model = ShellCompilation.ModelFor(builder.Source);
        MethodDeclarationSyntax populate = builder.Source.Method("Populate");
        ForEachStatementSyntax loop = Assert.Single(populate.DescendantNodes().OfType<ForEachStatementSyntax>());
        Assert.True(
            model.GetSymbolInfo(loop.Expression).Symbol is IPropertySymbol { Name: "Choices" } choices
                && choices.ContainingType.ToDisplayString() == ThePreferencesType,
            "the populating loop does not iterate the preferences' Choices");
        Assert.Contains(
            populate.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>(),
            creation => DeclaredTypeOf(model, creation) == "SlateWindows.CheckMenuItem");
        // No level typed: no string literal in the builder equals a core title.
        string[] titles = [.. SlateUniffiMethods.GraphVerbosities().Select(l => l.Title)];
        Assert.DoesNotContain(
            builder.Source.Root.DescendantNodes().OfType<LiteralExpressionSyntax>(),
            literal => literal.IsKind(SyntaxKind.StringLiteralExpression) && titles.Contains(literal.Token.ValueText));
        (string Relative, CSharpSource Source) window = ShellCompilation.Sources.Single(s => s.Relative == "MainWindow.xaml.cs");
        MethodDeclarationSyntax observe = window.Source.Method("ObserveWorkspace");
        string[] calls = [.. observe.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(c => CSharpSource.Normalize(c.Expression))];
        Assert.Contains("WireWorkspaceGraph", calls);
        Assert.Contains("UnwireWorkspaceGraph", calls);
    }

    // --- W6-2 PR E: Term W7's triggers, the closed list (E-12 iii) -------------

    /// <summary>W6-2 PR E, E-12 (iii), ED-2: Term W7's triggers are the
    /// closed list — SetVerbosity, SetNameQuery, SetConnectionsDepth,
    /// SetMode, SetForces, SetFilters, SetGroups, SetDisplay — and each
    /// updates ITS field alone: every <c>with</c> over the config in the
    /// preferences type sits in one of them, a trigger's outermost
    /// <c>with</c> assigns exactly its one field and the trigger then
    /// schedules, and the two that share <c>Filters</c> part it in a nested
    /// <c>with</c> — the needle's <c>NameQuery</c>; the flags' three
    /// booleans and never the needle.</summary>
    [Fact]
    public void TermW7sTriggersAreTheClosedListEachUpdatingItsFieldAlone()
    {
        (string Relative, CSharpSource Source) file = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphPreferencesViewModel.cs");
        SemanticModel model = ShellCompilation.ModelFor(file.Source);
        var outer = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var nested = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (WithExpressionSyntax with in file.Source.Root.DescendantNodes().OfType<WithExpressionSyntax>())
        {
            string owner = OwnerOf(with);
            string fields = string.Join(",", with.Initializer.Expressions.OfType<AssignmentExpressionSyntax>().Select(a => CSharpSource.Normalize(a.Left)));
            string type = model.GetTypeInfo(with).Type?.ToDisplayString() ?? "?";
            if (with.Ancestors().OfType<WithExpressionSyntax>().Any())
            {
                Assert.Equal("uniffi.slate_uniffi.GraphFilterConfig", type);
                Assert.False(nested.ContainsKey(owner), $"{owner} parts Filters twice");
                nested[owner] = fields;
                continue;
            }
            Assert.Equal("uniffi.slate_uniffi.GraphConfig", type);
            Assert.False(outer.ContainsKey(owner), $"{owner} writes the config twice");
            outer[owner] = fields;
            MethodDeclarationSyntax trigger = with.Ancestors().OfType<MethodDeclarationSyntax>().First();
            Assert.Contains(
                trigger.DescendantNodes().OfType<InvocationExpressionSyntax>(),
                call => CSharpSource.Normalize(call.Expression) == "ScheduleSave");
        }
        Assert.Equal(
            [
                "SetConnectionsDepth=ConnectionsDepth",
                "SetDisplay=Display",
                "SetFilters=Filters",
                "SetForces=Forces",
                "SetGroups=Groups",
                "SetMode=Mode",
                "SetNameQuery=Filters",
                "SetVerbosity=Verbosity",
            ],
            outer.Select(pair => $"{pair.Key}={pair.Value}").ToArray());
        Assert.Equal(
            [
                "SetFilters=IncludeAttachments,IncludeGhosts,OrphansOnly",
                "SetNameQuery=NameQuery",
            ],
            nested.Select(pair => $"{pair.Key}={pair.Value}").ToArray());
    }

    /// <summary>W6-2 PR E (Term K4; IGX-2, IGY-1): the relay's settle drop is
    /// called by the document's forces apply (before re-arming) and by its
    /// model drop (beside the disarm) and by no other site; the navigation
    /// drop's one caller stays the workspace's verbosity wiring (C-9).</summary>
    [Fact]
    public void TheRelaysDropsHaveTheirNamedCallers()
    {
        Assert.Equal(
            ["Graph/GraphDocumentViewModel.cs:ApplyForces", "Graph/GraphDocumentViewModel.cs:DropModel"],
            CallersOf("SlateWindows.Graph.GraphAnnouncer", "DropPendingSettle"));
        Assert.Equal(["WorkspaceViewModel.cs:<ctor>"], CallersOf("SlateWindows.Graph.GraphAnnouncer", "DropPendingNavigation"));
    }

    /// <summary>W6-2 PR E, E-12 (viii), Term Z2 (IGU-1): the renderer's
    /// document handler branches on exactly three names — HasLiveDiagram
    /// binding, Verbosity renaming, DiagramDisplay redrawing — and no other.</summary>
    [Fact]
    public void TheRenderersDocumentBranchesAreTheThreeNamesAndTheDisplaysRedraws()
    {
        (string Relative, CSharpSource Source) file = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphDiagramView.cs");
        MethodDeclarationSyntax handler = file.Source.Method("OnDocumentChanged");
        var branches = new List<string>();
        foreach (IfStatementSyntax branch in handler.DescendantNodes().OfType<IfStatementSyntax>())
        {
            if (branch.Condition is BinaryExpressionSyntax { Right: InvocationExpressionSyntax nameOf }
                && CSharpSource.Normalize(nameOf.Expression) == "nameof")
            {
                string name = CSharpSource.Normalize(nameOf.ArgumentList.Arguments[0].Expression);
                string calls = string.Join(",", branch.Statement.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(c => CSharpSource.Normalize(c.Expression)));
                branches.Add($"{name}:{calls}");
            }
        }
        Assert.Equal(
            [
                "GraphDocumentViewModel.HasLiveDiagram:BindDiagram",
                "GraphDocumentViewModel.Verbosity:RenamePeers",
                "GraphDocumentViewModel.DiagramDisplay:Redraw",
            ],
            branches);
    }

    /// <summary>W6-2 PR E, E-12 (iv): the inspector's sources post no
    /// announcement — no instance member of the announcer is invoked in the
    /// inspector's files; the document's AnnounceForceValue is the one
    /// force seam and the inspector reaches the relay through it alone.</summary>
    [Fact]
    public void TheInspectorPostsNothing()
    {
        string[] files = ["Graph/GraphInspectorViewModel.cs", "Graph/GraphInspectorView.cs"];
        var posts = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources.Where(s => files.Contains(s.Relative)))
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (InvocationExpressionSyntax call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                foreach (ISymbol candidate in Candidates(model.GetSymbolInfo(call)))
                {
                    if (candidate is IMethodSymbol method
                        && (method.ContainingType.Name == "GraphAnnouncer" || method.ContainingType.Name == "A11yAnnouncer"))
                    {
                        posts.Add($"{relative}:{OwnerOf(call)}:{method.Name}");
                    }
                }
            }
        }
        Assert.Empty(posts);
        Assert.Equal(files.Length, ShellCompilation.Sources.Count(s => files.Contains(s.Relative)));
    }

    /// <summary>W6-2 PR E, E-12 (v), Term Y4 (0bD-12): the label theory's
    /// picker arm — no colour token's or ring style's title is a string
    /// literal anywhere in the shell; the eight and the four are core's
    /// <c>Title</c>, listed from the vectors.</summary>
    [Fact]
    public void NoPickerTitleIsTypedInTheShell()
    {
        string[] titles =
        [
            .. SlateUniffiMethods.GraphColorTokens().Select(token => token.Title),
            .. SlateUniffiMethods.GraphRingStyles().Select(style => style.Title),
        ];
        Assert.Equal(12, titles.Length);
        var typed = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            foreach (LiteralExpressionSyntax literal in source.Root.DescendantNodes().OfType<LiteralExpressionSyntax>())
            {
                if (literal.IsKind(SyntaxKind.StringLiteralExpression) && titles.Contains(literal.Token.ValueText, StringComparer.Ordinal))
                {
                    typed.Add($"{relative}:{OwnerOf(literal)}:{literal.Token.ValueText}");
                }
            }
        }
        Assert.Empty(typed);
    }

    /// <summary>W6-2 PR E (Term K2; IGU-2): the inspector's forces route
    /// runs its three seams in ONE order — the preferences' field, the
    /// value spoken, the apply — so the value precedes the settle under
    /// every scheduler; a synchronous scheduler would otherwise let the
    /// apply's one-shot convergence speak first.</summary>
    [Fact]
    public void TheInspectorSpeaksTheValueBeforeTheApply()
    {
        (string Relative, CSharpSource Source) file = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphInspectorViewModel.cs");
        SemanticModel model = ShellCompilation.ModelFor(file.Source);
        MethodDeclarationSyntax route = file.Source.Root.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == "SetForces" && m.ParameterList.Parameters.Count == 1 && m.Parent is ClassDeclarationSyntax { Identifier.ValueText: "GraphInspectorViewModel" });
        var seams = new List<string>();
        foreach (InvocationExpressionSyntax call in route.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            foreach (ISymbol candidate in Candidates(model.GetSymbolInfo(call)))
            {
                if (IsMethodOf(candidate, ThePreferencesType, "SetForces")
                    || IsMethodOf(candidate, TheDocumentType, "AnnounceForceValue")
                    || IsMethodOf(candidate, TheDocumentType, "ApplyForces"))
                {
                    seams.Add(candidate.Name);
                }
            }
        }
        Assert.Equal(["SetForces", "AnnounceForceValue", "ApplyForces"], seams);
    }

    // --- (viii) the depth seam's one installer ---------------------------------

    /// <summary>C-10, C-15 (viii): the leaf's DepthChanged seam is installed
    /// exactly once in the shell — by NewConnectionsLeaf — and its handler
    /// calls the preferences' depth trigger.</summary>
    [Fact]
    public void TheDepthSeamHasOneInstaller()
    {
        var installers = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (AssignmentExpressionSyntax assignment in source.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (model.GetSymbolInfo(assignment.Left).Symbol is IPropertySymbol { Name: "DepthChanged" } property
                    && property.ContainingType.ToDisplayString() == TheLeafType)
                {
                    bool trigger = assignment.Right.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
                        .Any(call => Candidates(model.GetSymbolInfo(call)).Any(s => IsMethodOf(s, ThePreferencesType, "SetConnectionsDepth")));
                    installers.Add($"{relative}:{OwnerOf(assignment)}{(trigger ? string.Empty : " (not the preferences' trigger)")}");
                }
            }
        }
        Assert.Equal(["WorkspaceViewModel.Connections.cs:NewConnectionsLeaf"], installers);
    }

    // --- (ix) the announcement boundary ------------------------------------------

    /// <summary>C-8, C-15 (ix): the document's boundary gains AnnounceWhereAmI —
    /// the bound callers of AnnounceIfEffective are the receiver's three lines
    /// and the Where-am-I seam, that seam's one outside caller is the
    /// navigator's verb, and the navigator posts nothing itself: no
    /// invocation in GraphNavigator.cs binds to a relay instance method.
    /// W6-2 PR D (D-1, D-15 iv): the diagram's six seams — the mode line,
    /// the row line, the zoom, the pin, the tier's entry, the settle — ride
    /// the same boundary and are its only other callers. W6-2 PR E (Term
    /// K3; E-12 iv): the force value's seam is the document's ONE force
    /// seam, on the same boundary.</summary>
    [Fact]
    public void TheAnnouncementBoundaryGainsWhereAmIAndTheNavigatorPostsNothing()
    {
        Assert.Equal(
            [
                "Graph/GraphDocumentViewModel.cs:AnnounceForceValue",
                "Graph/GraphDocumentViewModel.cs:AnnounceLayoutSettled",
                "Graph/GraphDocumentViewModel.cs:AnnounceMode",
                "Graph/GraphDocumentViewModel.cs:AnnouncePinned",
                "Graph/GraphDocumentViewModel.cs:AnnounceRow",
                "Graph/GraphDocumentViewModel.cs:AnnounceTierEntered",
                "Graph/GraphDocumentViewModel.cs:AnnounceWhereAmI",
                "Graph/GraphDocumentViewModel.cs:AnnounceZoom",
                "Graph/GraphDocumentViewModel.cs:Receive",
                "Graph/GraphDocumentViewModel.cs:Receive",
                "Graph/GraphDocumentViewModel.cs:Receive",
            ],
            CallersOf(TheDocumentType, "AnnounceIfEffective"));
        Assert.Equal(["Graph/GraphNavigator.cs:WhereAmI"], CallersOf(TheDocumentType, "AnnounceWhereAmI", includeInsideType: false));
        (string Relative, CSharpSource Source) navigator = ShellCompilation.Sources.Single(s => s.Relative == "Graph/GraphNavigator.cs");
        SemanticModel model = ShellCompilation.ModelFor(navigator.Source);
        var relayCalls = new List<string>();
        foreach (InvocationExpressionSyntax call in navigator.Source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            foreach (ISymbol candidate in Candidates(model.GetSymbolInfo(call)))
            {
                if (candidate is IMethodSymbol method && method.ContainingType.ToDisplayString() == "SlateWindows.Graph.GraphAnnouncer")
                {
                    relayCalls.Add($"{OwnerOf(call)}:{method.Name}{(method.IsStatic ? " (static)" : string.Empty)}");
                }
            }
        }
        Assert.Equal(["WhereAmI:RenderLabel (static)"], relayCalls);
    }

    // --- (xiv) the no-host-trim census -------------------------------------------

    /// <summary>C-5, C-15 (xiv): no host trim touches the needle — under Graph/
    /// the Trim* invocations are the leaf's path normaliser and, since W6-2 §F, the diagram container's Value stripping core's period (TGF-5); the navigator,
    /// the surface, the document and the view state trim nothing. The writer's
    /// key trimmed here too until IPG-2: a bare TrimEnd made a drive root
    /// drive-RELATIVE, and the key is now Path.TrimEndingDirectorySeparator —
    /// the lifecycle's own primitive, which is not a string trim at all.</summary>
    [Fact]
    public void NoHostTrimTouchesTheNeedle()
    {
        var trims = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            if (!relative.StartsWith("Graph/", StringComparison.Ordinal))
            {
                continue;
            }
            foreach (InvocationExpressionSyntax call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Trim" or "TrimStart" or "TrimEnd" })
                {
                    trims.Add($"{relative}:{OwnerOf(call)}");
                }
            }
        }
        // W6-2 §F TGF-5 (F6, FD-7; C-15 xiv's list amended under iv's provision):
        // the second Trim* is the diagram container's Value stripping the
        // terminal period from core's GraphZoom render — a rendered label's
        // punctuation, never the needle.
        Assert.Equal(["Graph/ConnectionsLeafViewModel.cs:Normalize", "Graph/GraphDiagramPeers.cs:ZoomValue"], trims.Order(StringComparer.Ordinal));
    }

    // --- (xv) the writer census ------------------------------------------------------

    /// <summary>Rule W, C-15 (xv): exactly one GraphConfigWriter in the process
    /// (the static Shared's initializer; the tests' own are outside the
    /// shell); Reserve called from the preferences' schedule alone, Enqueue
    /// from its one transfer (the tick's and the shutdown's) alone, Newest from
    /// the constructor's read alone; the store's Write reached from the
    /// writer's queue body alone; and the WRITE CLASS closed across the shell:
    /// the literal "graph.json" in the store's path builder alone, and every
    /// graph-path mutation across the shell originates in the store's Write.</summary>
    [Fact]
    public void TheWriterIsOneStaticAndItsOperationsHaveTheirNamedCallersAndTheWriteClassIsClosed()
    {
        Assert.Equal(["Graph/GraphConfigWriter.cs:Shared"], CreationsOf(TheWriterType));
        Assert.Equal(["Graph/GraphPreferencesViewModel.cs:ScheduleSave"], CallersOf(TheWriterType, "Reserve"));
        Assert.Equal(["Graph/GraphPreferencesViewModel.cs:TransferPending"], CallersOf(TheWriterType, "Enqueue"));
        Assert.Equal(
            ["Graph/GraphPreferencesViewModel.cs:Shutdown", "Graph/GraphPreferencesViewModel.cs:Tick"],
            CallersOf(ThePreferencesType, "TransferPending"));
        Assert.Equal(["Graph/GraphPreferencesViewModel.cs:<ctor>"], CallersOf(TheWriterType, "Newest"));
        Assert.Equal(["Graph/GraphConfigWriter.cs:Write"], CallersOf(TheStoreType, "Write"));
        GraphConfigMutationCensus.Report report = GraphConfigMutationCensus.Inspect(
            ShellCompilation.Compilation, ShellCompilation.Sources.Select(file => file.Source.Root.SyntaxTree));
        Assert.True(report.Violations.Count == 0, string.Join("\n", report.Violations));
        // WB-12 (#1475): the store's Write publishes through the anchored
        // store, so the class's only mutations are the atomic write's write
        // and flush of the staged file, reached with the graph file's name
        // from the store's Write alone (its caller is pinned above). #1869:
        // they sit in WriteAtomicallyOnce, the one attempt WriteAtomically
        // repeats while a file is held.
        Assert.All(report.Mutations, mutation => Assert.StartsWith("AnchoredVaultStore.cs:WriteAtomicallyOnce:", mutation, StringComparison.Ordinal));
        Assert.Contains(report.Mutations, mutation => mutation.EndsWith(": RandomAccess.Write", StringComparison.Ordinal));
        Assert.Contains(report.Mutations, mutation => mutation.EndsWith(": RandomAccess.FlushToDisk", StringComparison.Ordinal));
    }

    // --- C-13: the label theory ----------------------------------------------------

    /// <summary>C-13: every graph label is the inventory's — the mac's byte for
    /// byte, the canvas's reused, the Windows-authored named — read from the
    /// surface's constants, the chord rows and the menu's XAML; and the three
    /// level titles are never typed under Graph/.</summary>
    [Fact]
    public void EveryLabelIsTheInventorys()
    {
        Assert.Equal("Filter graph by note name", GraphPhrase.FilterFieldName);
        Assert.Equal("Filter notes", GraphPhrase.FilterFieldHint);
        Assert.Equal("Graph: Where Am I?", GraphPhrase.WhereAmILabel);
        Assert.Equal("Read the selected node's row copy, its component, the zoom level, and the active filters.", GraphPhrase.WhereAmIHint);
        Assert.Equal(["Where am I?", "Close", "Clear", "Clear filter"], [GraphPhrase.WhereAmIHeading, GraphPhrase.WhereAmICloseLabel, GraphPhrase.ClearLabel, GraphPhrase.ClearFilterName]);
        Assert.Equal("Filter results: ", GraphPhrase.FilterSummaryPrefix);
        Assert.Equal(["Loading graph…", "Loading graph.", "No notes match the current filters.", "Graph error: "], [GraphPhrase.LoadingText, GraphPhrase.LoadingAccessibleName, GraphPhrase.EmptyText, GraphPhrase.ErrorAccessiblePrefix]);
        // The surface's constants ARE the inventory's.
        Assert.Equal(GraphPhrase.FilterFieldName, GraphSurfaceView.FilterFieldName);
        Assert.Equal(GraphPhrase.FilterFieldHint, GraphSurfaceView.FilterFieldHint);
        Assert.Equal(GraphPhrase.InspectorLabel, GraphSurfaceView.InspectorLabel);
        Assert.Equal(GraphPhrase.InspectorToggleName, GraphSurfaceView.InspectorToggleName);
        Assert.Equal(GraphPhrase.InspectorToggleHint, GraphSurfaceView.InspectorToggleHint);
        Assert.Equal(GraphPhrase.FilterSummaryPrefix, GraphSurfaceView.FilterSummaryPrefix);
        Assert.Equal(GraphPhrase.ClearFilterName, GraphSurfaceView.ClearFilterName);
        Assert.Equal(GraphPhrase.WhereAmIHeading, GraphSurfaceView.WhereAmIHeading);
        Assert.Equal(GraphPhrase.WhereAmICloseLabel, GraphSurfaceView.WhereAmICloseLabel);
        Assert.Equal(GraphPhrase.LoadingText, GraphSurfaceView.LoadingText);
        Assert.Equal(GraphPhrase.LoadingAccessibleName, GraphSurfaceView.LoadingAccessibleName);
        Assert.Equal(GraphPhrase.EmptyText, GraphSurfaceView.EmptyText);
        Assert.Equal(GraphPhrase.ErrorAccessiblePrefix, GraphSurfaceView.ErrorAccessiblePrefix);
        // W6-2 PR D (D-12): the diagram's names — the mac's byte for byte
        // (T61–T64, T67, T68, T19, T20) and the Windows-authored prefix.
        Assert.Equal(["Laying out graph…", "Laying out graph.", "Graph diagram error: "], [GraphPhrase.LoadingDiagramText, GraphPhrase.LoadingDiagramAccessibleName, GraphPhrase.DiagramErrorPrefix]);
        Assert.Equal(["Graph, visual diagram", "Switch to Table", "pinned", "Pin", "Unpin"], [GraphPhrase.DiagramName, GraphPhrase.SwitchToTable, GraphPhrase.PinnedStatus, GraphPhrase.PinLabel, GraphPhrase.UnpinLabel]);
        Assert.Equal([" — ", " in / ", " out", "Connects to: "], [GraphPhrase.TooltipSeparator, GraphPhrase.TooltipInSuffix, GraphPhrase.TooltipOutSuffix, GraphPhrase.ConnectsToPrefix]);
        // W6-2 PR E (E-11): the inspector's rows T29–T60 — the mac's byte
        // for byte (MacCatalogParityTests reads them against the Swift
        // sources) — and the two Windows-authored notices (E-D6, E-D8).
        Assert.Equal(["Inspector", "Toggle graph inspector", "Show the graph inspector — filters, colour groups, display, and forces.", "Graph inspector"], [GraphPhrase.InspectorLabel, GraphPhrase.InspectorToggleName, GraphPhrase.InspectorToggleHint, GraphPhrase.InspectorName]);
        Assert.Equal(["Filters", "Groups", "Display", "Forces"], [GraphPhrase.InspectorFiltersSection, GraphPhrase.InspectorGroupsSection, GraphPhrase.InspectorDisplaySection, GraphPhrase.InspectorForcesSection]);
        Assert.Equal(["Filter by name", "Attachments", "Include attachment nodes.", "Unresolved", "Include unresolved link targets.", "Orphans only", "Show only notes with no links in or out."], [GraphPhrase.InspectorNameFieldLabel, GraphPhrase.InspectorAttachmentsLabel, GraphPhrase.InspectorAttachmentsHint, GraphPhrase.InspectorUnresolvedLabel, GraphPhrase.InspectorUnresolvedHint, GraphPhrase.InspectorOrphansLabel, GraphPhrase.InspectorOrphansHint]);
        Assert.Equal(["No groups. Add one to colour matching nodes.", "Add Group", "Add a colour rule that highlights nodes whose name matches a query.", "Query", "Colour", "Ring"], [GraphPhrase.InspectorNoGroupsText, GraphPhrase.InspectorAddGroupLabel, GraphPhrase.InspectorAddGroupHint, GraphPhrase.InspectorGroupQueryLabel, GraphPhrase.InspectorGroupColourLabel, GraphPhrase.InspectorGroupRingLabel]);
        Assert.Equal(["Group 3 query", "Group 3 colour", "Group 3 ring style", "Remove group 3"], [GraphPhrase.InspectorGroupQueryName(3), GraphPhrase.InspectorGroupColourName(3), GraphPhrase.InspectorGroupRingName(3), GraphPhrase.InspectorRemoveGroupName(3)]);
        Assert.Equal(["Arrows", "Draw arrowheads on directed links.", "Text fade", "Zoom level below which node labels hide.", "Node size", "Multiplier on node circle size.", "Link thickness", "Edge line width."], [GraphPhrase.InspectorArrowsLabel, GraphPhrase.InspectorArrowsHint, GraphPhrase.InspectorTextFadeLabel, GraphPhrase.InspectorTextFadeHint, GraphPhrase.InspectorNodeSizeLabel, GraphPhrase.InspectorNodeSizeHint, GraphPhrase.InspectorLinkThicknessLabel, GraphPhrase.InspectorLinkThicknessHint]);
        Assert.Equal(["Center", "Gravity pulling the graph toward the centre.", "Repel", "How strongly nodes push each other apart.", "Link force", "How strongly linked nodes pull together.", "Link distance", "The ideal length of a link."], [GraphPhrase.InspectorCenterLabel, GraphPhrase.InspectorCenterHint, GraphPhrase.InspectorRepelLabel, GraphPhrase.InspectorRepelHint, GraphPhrase.InspectorLinkForceLabel, GraphPhrase.InspectorLinkForceHint, GraphPhrase.InspectorLinkDistanceLabel, GraphPhrase.InspectorLinkDistanceHint]);
        Assert.Equal(["Graph settings are read-only: ", "Open the graph to change these settings."], [GraphPhrase.InspectorReadOnlyPrefix, GraphPhrase.InspectorInactiveText]);
        // The chord rows' labels and hints.
        foreach ((string id, string label, string hint) in new[]
        {
            (ChordTable.Ids.GraphOrphans, GraphPhrase.OrphansLabel, GraphPhrase.OrphansHint),
            (ChordTable.Ids.GraphUnresolved, GraphPhrase.UnresolvedLabel, GraphPhrase.UnresolvedHint),
            (ChordTable.Ids.GraphMostLinked, GraphPhrase.MostLinkedLabel, GraphPhrase.MostLinkedHint),
            (ChordTable.Ids.GraphWhereAmI, GraphPhrase.WhereAmILabel, GraphPhrase.WhereAmIHint),
        })
        {
            ChordTableEntry row = ChordTable.Entries.Single(r => r.Id == id);
            Assert.Equal(label, row.Label);
            Assert.Equal(hint, row.Hint);
        }
        // The menu's headers, the accelerator underscore aside.
        XDocument xaml = XDocument.Load(Path.Combine(ShellRoot, "MainWindow.xaml"));
        string HeaderOf(string automationId) => xaml.Descendants()
            .Single(e => e.Attributes().Any(a => a.Name.LocalName.EndsWith("AutomationId", StringComparison.Ordinal) && a.Value == automationId))
            .Attribute("Header")!.Value.Replace("_", string.Empty, StringComparison.Ordinal);
        Assert.Equal(GraphPhrase.GraphMenuHeader, HeaderOf("GraphMenu"));
        Assert.Equal(GraphPhrase.VerbosityMenuHeader, HeaderOf("GraphVerbosityMenu"));
        // The level titles come from core's vector, never typed under Graph/.
        string[] titles = [.. SlateUniffiMethods.GraphVerbosities().Select(l => l.Title)];
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            if (!relative.StartsWith("Graph/", StringComparison.Ordinal))
            {
                continue;
            }
            Assert.DoesNotContain(
                source.Root.DescendantNodes().OfType<LiteralExpressionSyntax>(),
                literal => literal.IsKind(SyntaxKind.StringLiteralExpression) && titles.Contains(literal.Token.ValueText));
        }
    }
    // --- C-16: the parity matrix rows ---------------------------------------------

    /// <summary>C-16: the three preset ids and Where-am-I carry the PR C
    /// status in the generated parity matrix (the generator's own string,
    /// read from its source), and the w_c_matrix carries the row.</summary>
    [Fact]
    public void TheParityMatrixCarriesTheFourRowsAtThePrCStatus()
    {
        string repo = SourceText.RepoRoot();
        string script = File.ReadAllText(Path.Combine(repo, "scripts", "generate-parity-matrix.py"));
        var status = System.Text.RegularExpressions.Regex.Match(
            script, "W6_2_PR_C_STATUS = \\(\\s*\"([^\"]+)\"\\s*\"([^\"]+)\"\\s*\\)");
        Assert.True(status.Success, "the generator's W6_2_PR_C_STATUS is not in its two-string shape");
        string expected = status.Groups[1].Value + status.Groups[2].Value;
        string matrix = File.ReadAllText(Path.Combine(repo, "docs", "plans", "18_windows_port", "parity_matrix.md"));
        foreach (string id in new[] { ChordTable.Ids.GraphOrphans, ChordTable.Ids.GraphUnresolved, ChordTable.Ids.GraphMostLinked, ChordTable.Ids.GraphWhereAmI })
        {
            string? row = matrix.Split('\n').FirstOrDefault(line => line.StartsWith("| `" + id + "`", StringComparison.Ordinal));
            Assert.True(row is not null, $"{id} has no parity row");
            Assert.EndsWith("| " + expected + " |", row.TrimEnd(), StringComparison.Ordinal);
        }
        string wc = File.ReadAllText(Path.Combine(repo, "docs", "plans", "18_windows_port", "w_c_matrix.md"));
        Assert.Contains("| Graph navigator, filter and Where-am-I (W6-2 PR C) |", wc, StringComparison.Ordinal);
    }

    /// <summary>W6-2 PR D (D-13, D-19): the four viewport verbs' ids carry
    /// the PR D status in the generated parity matrix (the generator's own
    /// string, read from its source), the w_c_matrix carries the diagram
    /// row, and PR A's staged claim — the Diagram item disabled until the
    /// diagram slice — is retired (rule M, Term M2).</summary>
    [Fact]
    public void TheParityMatrixCarriesTheFourZoomRowsAtThePrDStatus()
    {
        string repo = SourceText.RepoRoot();
        string script = File.ReadAllText(Path.Combine(repo, "scripts", "generate-parity-matrix.py"));
        var status = System.Text.RegularExpressions.Regex.Match(
            script, "W6_2_PR_D_STATUS = \\(\\s*\"([^\"]+)\"\\s*\"([^\"]+)\"\\s*\\)");
        Assert.True(status.Success, "the generator's W6_2_PR_D_STATUS is not in its two-string shape");
        string expected = status.Groups[1].Value + status.Groups[2].Value;
        string matrix = File.ReadAllText(Path.Combine(repo, "docs", "plans", "18_windows_port", "parity_matrix.md"));
        foreach (string id in new[] { ChordTable.Ids.GraphZoomIn, ChordTable.Ids.GraphZoomOut, ChordTable.Ids.GraphActualSize, ChordTable.Ids.GraphFitGraph })
        {
            string? row = matrix.Split('\n').FirstOrDefault(line => line.StartsWith("| `" + id + "`", StringComparison.Ordinal));
            Assert.True(row is not null, $"{id} has no parity row");
            Assert.EndsWith("| " + expected + " |", row.TrimEnd(), StringComparison.Ordinal);
        }
        string wc = File.ReadAllText(Path.Combine(repo, "docs", "plans", "18_windows_port", "w_c_matrix.md"));
        Assert.Contains("| Graph diagram (W6-2 PR D) |", wc, StringComparison.Ordinal);
        Assert.DoesNotContain("disabled until the graph's diagram slice", wc, StringComparison.Ordinal);
    }

}
