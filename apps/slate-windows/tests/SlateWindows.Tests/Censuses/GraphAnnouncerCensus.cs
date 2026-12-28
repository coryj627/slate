// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// W6-2 PR A (#746): the graph's directory censuses — the canvas funnel
// guard's twin keyed on `Graph/` by NORMALISED PATH (contract A-10; the
// round-3 ledger's IGA-32), plus the structural facts contracts A-1, A-5
// and A-6 pin: one caller of the document's load, one cell lookup, no
// typed column header, no mutable shadow of the view state.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SlateWindows.Tests.Censuses;

[Trait("census", "graph-funnel")]
public sealed class GraphAnnouncerCensus
{
    private static string GraphSourceRoot() =>
        Path.Combine(SourceText.ShellSourceRoot(), "Graph");

    /// <summary>The one file allowed to reach the dispatcher and the
    /// renderer, by its path relative to the graph root — a nested file of
    /// the same name is NOT the relay.</summary>
    private const string TheRelay = "GraphAnnouncer.cs";

    private static IEnumerable<string> GraphSources()
    {
        string root = GraphSourceRoot();
        Assert.True(Directory.Exists(root), $"the graph source root is missing: {root}");
        return Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .OrderBy(file => file, StringComparer.Ordinal);
    }

    private static string Relative(string file) =>
        Path.GetRelativePath(GraphSourceRoot(), file).Replace('\\', '/');

    /// <summary>The terminal identifier of a DELEGATE callee (IPC-3): a
    /// bare name, a this- or base-qualified name (<c>this._announce</c>),
    /// or either under parentheses; null for anything else — a method on
    /// another object (<c>_announcer.Announce(…)</c>, the relay seam the
    /// seam census governs) is not a delegate call.</summary>
    internal static string? TerminalIdentifier(ExpressionSyntax expression) =>
        TerminalIdentifierNode(expression)?.Identifier.ValueText;

    /// <summary>The identifier NODE a delegate callee resolves to (IPD-5):
    /// a bare name; a this- or base-qualified name, the qualifier itself
    /// possibly parenthesised; a delegate's <c>.Invoke</c> over either;
    /// the whole under parentheses. Null for a method on another object.</summary>
    internal static IdentifierNameSyntax? TerminalIdentifierNode(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }
        switch (expression)
        {
            case IdentifierNameSyntax identifier:
                return identifier;
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke" } invoke:
                return TerminalIdentifierNode(invoke.Expression);
            case MemberAccessExpressionSyntax access:
                ExpressionSyntax receiver = access.Expression;
                while (receiver is ParenthesizedExpressionSyntax inner)
                {
                    receiver = inner.Expression;
                }
                return receiver is ThisExpressionSyntax or BaseExpressionSyntax ? access.Name as IdentifierNameSyntax : null;
            case MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Invoke" }:
                // `x?.Invoke(…)`: the receiver is the conditional access's
                // expression, resolved by the caller.
                return null;
            default:
                return null;
        }
    }

    /// <summary>Every invocation in a tree, with `x?.Invoke(…)` folded to
    /// its receiver (IPD-5), as (callee identifier node, argument list).</summary>
    internal static IEnumerable<(IdentifierNameSyntax Callee, ArgumentListSyntax Arguments)> DelegateCalls(SyntaxNode root)
    {
        foreach (InvocationExpressionSyntax call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Invoke" }
                && call.Parent is ConditionalAccessExpressionSyntax conditional)
            {
                if (TerminalIdentifierNode(conditional.Expression) is { } receiver)
                {
                    yield return (receiver, call.ArgumentList);
                }
                continue;
            }
            if (TerminalIdentifierNode(call.Expression) is { } callee)
            {
                yield return (callee, call.ArgumentList);
            }
        }
    }

    /// <summary>Contract A-10 / R-C: no graph source announces on its own;
    /// exactly one relay exists, at the root of the directory.</summary>
    [Fact]
    public void NoGraphSourceAnnouncesOutsideTheRelay()
    {
        string[] relays = [.. GraphSources().Where(file => Relative(file) == TheRelay)];
        Assert.Single(relays);
        var offenders = new List<string>();
        int relaySeeds = 0;
        foreach (string file in GraphSources())
        {
            string label = Relative(file);
            if (label == TheRelay)
            {
                continue;
            }
            CSharpSource source = CSharpSource.LoadPath(file);
            foreach (string name in source.Root.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Select(identifier => identifier.Identifier.ValueText))
            {
                if (name is "AccessibilityNotificationDispatcher")
                {
                    offenders.Add($"{label}: {name}");
                }
            }
            foreach (MemberAccessExpressionSyntax access in source.Root
                .DescendantNodes()
                .OfType<MemberAccessExpressionSyntax>())
            {
                string member = access.Name.Identifier.ValueText;
                if (member is "RaiseNotificationEvent" or "A11yRender")
                {
                    offenders.Add($"{label}: {member}");
                }
            }
            foreach (ObjectCreationExpressionSyntax creation in source.Root
                .DescendantNodes()
                .OfType<ObjectCreationExpressionSyntax>())
            {
                if (creation.Type.ToString().EndsWith("HostComposed", StringComparison.Ordinal))
                {
                    offenders.Add($"{label}: A11yEvent.HostComposed");
                }
                // IPA-7: a graph-family event CONSTRUCTED outside the relay is
                // a posting site whatever it is handed to — the workspace's
                // own `_announce` delegate included, which no member access
                // above can see.
                if (creation.Type.ToString().EndsWith("A11yEvent.Graph", StringComparison.Ordinal))
                {
                    offenders.Add($"{label}: new A11yEvent.Graph(…)");
                }
            }
            // IPB-5: the textual rule above can be dodged by a type alias, a
            // target-typed `new`, or an event built elsewhere and handed to
            // the workspace's delegate — so under Graph/ no `using` alias
            // exists at all, and every call on an announce delegate passes
            // exactly one EXPLICIT construction of a non-graph shell event.
            foreach (UsingDirectiveSyntax directive in source.Root.DescendantNodes().OfType<UsingDirectiveSyntax>())
            {
                // IPC-3: `using static …A11yEvent;` would let a bare `new
                // Graph(…)` dodge the suffix rule — no static import either.
                if (directive.Alias is not null || directive.StaticKeyword.RawKind != 0)
                {
                    offenders.Add($"{label}: using directive {directive.NamespaceOrType}");
                }
            }
            // Every call on an announce delegate — the callee normalised
            // (IPC-3, IPD-5): `_announce(…)`, `this._announce(…)`,
            // `(this)._announce(…)`, `_announce.Invoke(…)`, `_announce?.Invoke(…)`
            // — passes exactly one EXPLICIT construction of a non-graph shell
            // event; and every OTHER reference to such a delegate (captured,
            // passed along, assigned) is an offender, so no event built
            // elsewhere can reach it.
            var validatedCallees = new HashSet<IdentifierNameSyntax>();
            foreach ((IdentifierNameSyntax callee, ArgumentListSyntax arguments) in DelegateCalls(source.Root))
            {
                string calleeName = callee.Identifier.ValueText;
                if (!calleeName.EndsWith("announce", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                bool explicitShellEvent = arguments.Arguments.Count == 1
                    && arguments.Arguments[0].Expression is ObjectCreationExpressionSyntax created
                    && created.Type.ToString().StartsWith("A11yEvent.", StringComparison.Ordinal)
                    && !created.Type.ToString().EndsWith(".Graph", StringComparison.Ordinal);
                if (!explicitShellEvent)
                {
                    offenders.Add($"{label}: {calleeName}({arguments.Arguments})");
                }
                _ = validatedCallees.Add(callee);
            }
            foreach (IdentifierNameSyntax reference in source.Root.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                // The workspace's delegate by its field name — `_announce`
                // (its constructor parameter `announce` is declared outside
                // Graph/; under Graph/ that bare name is the load policy's
                // parameter) — not the relay's `Announce` method, which the
                // seam census governs.
                if (reference.Identifier.ValueText != "_announce"
                    || validatedCallees.Contains(reference))
                {
                    continue;
                }
                if (reference.Parent is MemberAccessExpressionSyntax qualified && qualified.Name != reference)
                {
                    // `_announce.Something` — the receiver of a member access
                    // that DelegateCalls did not validate as `.Invoke(…)`.
                    offenders.Add($"{label}: {qualified}");
                    continue;
                }
                offenders.Add($"{label}: reference {reference.Identifier.ValueText} outside a validated call");
            }
            // IPE-5, IPF-6: the workspace's RENDERED-announcement delegate is
            // the relay's one input — under Graph/ it is referenced exactly
            // once, as the argument of the root `new GraphAnnouncer(…)` in
            // the workspace's own `NewGraphDocument`; any other reference (a
            // direct call, a capture, a hand-off) is an offender, or the
            // one-relay wall has a second door. The name is the WORKSPACE
            // FIELD's and nothing else's: no local, parameter or member of
            // that name is declared under Graph/, so the identifier cannot
            // be a same-named stand-in that leaves the real field unused.
            foreach (SyntaxNode declaration in source.Root.DescendantNodes())
            {
                string? declared = declaration switch
                {
                    VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
                    ParameterSyntax parameter => parameter.Identifier.ValueText,
                    PropertyDeclarationSyntax property => property.Identifier.ValueText,
                    SingleVariableDesignationSyntax designation => designation.Identifier.ValueText,
                    _ => null,
                };
                if (declared == "_announceRendered")
                {
                    offenders.Add($"{label}: a declaration named _announceRendered shadows the workspace's field");
                }
            }
            foreach (IdentifierNameSyntax reference in source.Root.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (reference.Identifier.ValueText != "_announceRendered")
                {
                    continue;
                }
                // A-10 as amended (W6-2 PR B, BD-12): the ONE seed is the
                // workspace's relay, constructed in NewGraphRelay — no
                // document constructs one any more.
                bool seedsTheRelay = reference.Parent is ArgumentSyntax argument
                    && argument.Parent is ArgumentListSyntax list
                    && list.Parent is ObjectCreationExpressionSyntax relayCreation
                    && relayCreation.Type.ToString().EndsWith("GraphAnnouncer", StringComparison.Ordinal)
                    && reference.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()
                        is { Identifier.ValueText: "NewGraphRelay" };
                if (seedsTheRelay)
                {
                    relaySeeds++;
                    continue;
                }
                offenders.Add($"{label}: _announceRendered referenced outside the relay's construction");
            }
        }
        Assert.True(
            offenders.Count == 0,
            "graph code must announce through GraphAnnouncer (contract A-10), never directly:\n"
            + string.Join("\n", offenders));
        Assert.Equal(1, relaySeeds);
    }

    /// <summary>W6-2 PR B, B-19 (i) — A-10 as amended (BD-12): exactly ONE
    /// <c>GraphAnnouncer</c> is constructed anywhere in the shell, by
    /// declared type whatever the receiver is named, inside
    /// <c>NewGraphRelay</c>, over the workspace's rendered seam; a second
    /// anywhere, under any name, fails here (IGF-11, IGG-1).</summary>
    private const string TheRelayType = "SlateWindows.Graph.GraphAnnouncer";

    /// <summary>The creation's type as BOUND (IPB-4, IPB-8): an explicit
    /// creation through an alias (<c>using Relay = ...GraphAnnouncer; new
    /// Relay(...)</c>) and a target-typed <c>new(...)</c> typed by a local,
    /// a return, an assignment or a parameter both resolve to the same
    /// symbol; a creation binding yields nothing for falls back to the
    /// written type — the explicit one's, or the nearest enclosing
    /// declaration's for an implicit one, the local's before the method's.</summary>
    private static string CreationType(SemanticModel model, BaseObjectCreationExpressionSyntax creation)
    {
        TypeInfo info = model.GetTypeInfo(creation);
        ITypeSymbol? bound = info.Type is { TypeKind: not TypeKind.Error } type ? type : info.ConvertedType;
        if (bound is { TypeKind: not TypeKind.Error })
        {
            return bound.ToDisplayString();
        }
        return creation switch
        {
            ObjectCreationExpressionSyntax explicitly => explicitly.Type.ToString(),
            _ => creation.Ancestors().OfType<VariableDeclarationSyntax>().FirstOrDefault()?.Type.ToString()
                ?? creation.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.ReturnType.ToString()
                ?? string.Empty,
        };
    }

    [Fact]
    public void ExactlyOneGraphRelayIsConstructedInTheShell()
    {
        // Every creation, explicit or target-typed, is typed by BINDING over
        // the shell's own compilation (codex post-implementation passes 1 and
        // 2, IPB-4 and IPB-8: the method's return type was read first, so a
        // `GraphAnnouncer extra = new(...)` inside a void method was
        // invisible; an explicit creation was read by its spelling, so a
        // `using` alias evaded it). An alias naming the relay anywhere in the
        // shell is forbidden outright as well.
        var creations = new List<string>();
        var factoryUses = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (UsingDirectiveSyntax directive in source.Root.DescendantNodes().OfType<UsingDirectiveSyntax>())
            {
                if (directive.Alias is not null
                    && directive.NamespaceOrType.ToString().EndsWith("GraphAnnouncer", StringComparison.Ordinal))
                {
                    creations.Add($"{relative}:using alias {directive.Alias.Name} = {directive.NamespaceOrType}");
                }
            }
            foreach (BaseObjectCreationExpressionSyntax creation in source.Root
                .DescendantNodes()
                .OfType<BaseObjectCreationExpressionSyntax>())
            {
                string declared = CreationType(model, creation);
                if (declared != TheRelayType && !declared.EndsWith("GraphAnnouncer", StringComparison.Ordinal))
                {
                    continue;
                }
                MethodDeclarationSyntax? owner = creation.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                string firstArgument = creation.ArgumentList?.Arguments.FirstOrDefault()?.Expression.ToString() ?? "<none>";
                creations.Add($"{relative}:{owner?.Identifier.ValueText ?? "<top level>"}({firstArgument})");
            }
            // One allocation SITE is not one instance (codex post-implementation
            // pass 3, IPB-16): the factory's calls and its method-group
            // references, bound — exactly the constructor's one call, and no
            // reference that could call it later.
            foreach (InvocationExpressionSyntax call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (!IsTheFactory(model.GetSymbolInfo(call)))
                {
                    continue;
                }
                // The call's SHAPE (pass 4, IPB-27): one call expression can
                // run many times inside a loop, a lambda or a query — the one
                // call must be the direct right-hand side of the field's
                // assignment, with no loop, branch, lambda or local function
                // between it and the constructor.
                bool direct = call.Parent is AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "_graphRelay" } };
                bool repeatable = call.Ancestors()
                    .TakeWhile(ancestor => ancestor is not ConstructorDeclarationSyntax)
                    .Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax
                        or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax
                        or IfStatementSyntax or ConditionalExpressionSyntax or SwitchStatementSyntax or SwitchExpressionSyntax
                        or QueryExpressionSyntax or TryStatementSyntax);
                factoryUses.Add($"{relative}:{OwnerOf(call)}{(direct ? string.Empty : " (not the field's direct assignment)")}{(repeatable ? " (inside a repeatable construct)" : string.Empty)}");
            }
            foreach (ExpressionSyntax reference in source.Root.DescendantNodes().OfType<ExpressionSyntax>())
            {
                if (IsAMethodGroupReference(reference) && IsTheFactory(model.GetSymbolInfo(reference)))
                {
                    factoryUses.Add($"{relative}:{OwnerOf(reference)} (a method-group reference)");
                }
            }
        }
        Assert.Equal(
            ["Graph/WorkspaceViewModel.Graph.cs:NewGraphRelay(_announceRendered)"],
            creations);
        Assert.Equal(["WorkspaceViewModel.cs:<ctor>"], factoryUses);
    }

    private static bool IsTheFactory(SymbolInfo info) => IsWorkspaceFactory(info, "NewGraphRelay");

    private static bool IsWorkspaceFactory(SymbolInfo info, string name)
    {
        IEnumerable<ISymbol> candidates = info.Symbol is { } bound ? [bound] : info.CandidateSymbols;
        return candidates.OfType<IMethodSymbol>().Any(method =>
            method.Name == name && method.ContainingType.ToDisplayString() == "SlateWindows.WorkspaceViewModel");
    }

    private const string TheViewStateType = "SlateWindows.Graph.GraphViewState";

    /// <summary>W6-2 PR B2, B2-1 (A-1 and spec R-B as amended by the owner on
    /// 2026-09-06): the workspace's ONE view state — every creation bound
    /// over the shell's compilation is the factory's, and the factory's one
    /// call is the direct right-hand side of the constructor's field
    /// assignment with no loop, branch, lambda or local function above it;
    /// no method-group reference to the factory exists (the relay census's
    /// shape, IPB-27).</summary>
    [Fact]
    public void ExactlyOneGraphViewStateIsConstructedInTheShell()
    {
        var creations = new List<string>();
        var factoryUses = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (UsingDirectiveSyntax directive in source.Root.DescendantNodes().OfType<UsingDirectiveSyntax>())
            {
                if (directive.Alias is not null
                    && directive.NamespaceOrType.ToString().EndsWith("GraphViewState", StringComparison.Ordinal))
                {
                    creations.Add($"{relative}:using alias {directive.Alias.Name} = {directive.NamespaceOrType}");
                }
            }
            foreach (BaseObjectCreationExpressionSyntax creation in source.Root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            {
                string declared = CreationType(model, creation);
                if (declared != TheViewStateType && !declared.EndsWith("GraphViewState", StringComparison.Ordinal))
                {
                    continue;
                }
                creations.Add($"{relative}:{OwnerOf(creation)}");
            }
            foreach (InvocationExpressionSyntax call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (!IsWorkspaceFactory(model.GetSymbolInfo(call), "NewGraphViewState"))
                {
                    continue;
                }
                bool direct = call.Parent is AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "_graphViewState" } };
                bool repeatable = call.Ancestors()
                    .TakeWhile(ancestor => ancestor is not ConstructorDeclarationSyntax)
                    .Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax
                        or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax
                        or IfStatementSyntax or ConditionalExpressionSyntax or SwitchStatementSyntax or SwitchExpressionSyntax
                        or QueryExpressionSyntax or TryStatementSyntax);
                factoryUses.Add($"{relative}:{OwnerOf(call)}{(direct ? string.Empty : " (not the field's direct assignment)")}{(repeatable ? " (inside a repeatable construct)" : string.Empty)}");
            }
            foreach (ExpressionSyntax reference in source.Root.DescendantNodes().OfType<ExpressionSyntax>())
            {
                if (IsAMethodGroupReference(reference) && IsWorkspaceFactory(model.GetSymbolInfo(reference), "NewGraphViewState"))
                {
                    factoryUses.Add($"{relative}:{OwnerOf(reference)} (a method-group reference)");
                }
            }
        }
        Assert.Equal(["Graph/WorkspaceViewModel.Graph.cs:NewGraphViewState"], creations);
        Assert.Equal(["WorkspaceViewModel.cs:<ctor>"], factoryUses);
    }

    /// <summary>W6-2 PR B2, Term 15 / B2-10 (ii): every assignment to
    /// <c>GraphViewState.SelectedKey</c> anywhere in the shell's compilation,
    /// bound, is one of the named writers by owner; and the property's
    /// backing field is written by its setter alone — a helper writing the
    /// field directly would evade a census over the property (IGK-19).</summary>
    [Fact]
    public void TheSharedKeyIsWrittenByTheNamedOwnersAlone()
    {
        string[] allowed =
        [
            "Graph/GraphDocumentViewModel.cs:SelectRow",
            "Graph/GraphDocumentViewModel.cs:RevalidateSelection",
            // W6-2 PR D (D-15 v, Term T2): the diagram's RemoveFromSelection
            // clears through the document under SelectRow's guard.
            "Graph/GraphDocumentViewModel.cs:ClearSelectionFromSurface",
            // The leaf's three, all through its one FFI-backed writer
            // (Term 15): the pin, the pop, the key-moving retarget.
            "Graph/ConnectionsLeafViewModel.cs:WriteSharedKey",
        ];
        // The leaf's writer is reached by exactly the pin, the pop, the
        // key-moving retarget, the same-root repair (Term 15) and a
        // re-seat's key-moving follow (plan 47 CB-46, #1989): bound
        // invocations and method-group references alike, asserted as a set
        // (codex post-implementation pass 3, IPC-16: an allowlist over the
        // assignment owners alone let a fifth caller of the helper in, and
        // a deleted document writer out).
        string[] leafCallers =
        [
            // A re-seat respells the pinned note in place: the follow moves
            // the key to the new spelling only while it is still the pin's,
            // as the rename hook's retarget does, through the one writer.
            "Graph/ConnectionsLeafViewModel.cs:FollowReseat",
            "Graph/ConnectionsLeafViewModel.cs:PinTo",
            "Graph/ConnectionsLeafViewModel.cs:PopTo",
            "Graph/ConnectionsLeafViewModel.cs:RepairSharedKey",
            "Graph/ConnectionsLeafViewModel.cs:Retarget",
        ];
        var writers = new List<string>();
        var callers = new List<string>();
        var fieldWriters = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (AssignmentExpressionSyntax assignment in source.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                ISymbol? target = model.GetSymbolInfo(assignment.Left).Symbol;
                if (target is IPropertySymbol { Name: "SelectedKey" } property && property.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    string owner = $"{relative}:{OwnerOf(assignment)}";
                    // The leaf's key is CORE's (Term 15, IGI-19): the
                    // right-hand side binds to the stable-key crossing, never
                    // a host-composed prefix.
                    if (relative == "Graph/ConnectionsLeafViewModel.cs")
                    {
                        bool coresKey = assignment.Right is InvocationExpressionSyntax rhs
                            && model.GetSymbolInfo(rhs).Symbol is IMethodSymbol { Name: "GraphStableKeyForPath" } stable
                            && stable.ContainingType.Name == "SlateUniffiMethods";
                        owner += coresKey ? string.Empty : " (not core's stable key)";
                    }
                    writers.Add(owner);
                }
                if (target is IFieldSymbol { Name: "_selectedKey" } field && field.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    fieldWriters.Add($"{relative}:{OwnerOf(assignment)}");
                }
            }
            // `SetField(ref _selectedKey, value)` is the setter's write: a
            // `ref` argument naming the field anywhere else is a writer too.
            foreach (ArgumentSyntax argument in source.Root.DescendantNodes().OfType<ArgumentSyntax>())
            {
                if (argument.RefKindKeyword.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.RefKeyword)
                    && model.GetSymbolInfo(argument.Expression).Symbol is IFieldSymbol { Name: "_selectedKey" } field
                    && field.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    fieldWriters.Add($"{relative}:{OwnerOf(argument)}");
                }
            }
            // The helper's callers, bound: every invocation of the leaf's
            // WriteSharedKey and every method-group reference to it.
            foreach (InvocationExpressionSyntax invocation in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (IsTheLeafsWriter(model.GetSymbolInfo(invocation).Symbol))
                {
                    callers.Add($"{relative}:{OwnerOf(invocation)}");
                }
            }
            foreach (ExpressionSyntax reference in source.Root.DescendantNodes().OfType<ExpressionSyntax>())
            {
                if (IsAMethodGroupReference(reference) && IsTheLeafsWriter(model.GetSymbolInfo(reference).Symbol))
                {
                    callers.Add($"{relative}:{OwnerOf(reference)} (a method-group reference)");
                }
            }
        }
        // The assignment owners EXACTLY — each named owner present once, no
        // other — so a deleted document writer fails as a sixth would.
        Assert.Equal(allowed.Order(StringComparer.Ordinal), writers.Order(StringComparer.Ordinal));
        Assert.Equal(leafCallers, callers.Order(StringComparer.Ordinal));
        Assert.Equal(["Graph/GraphViewState.cs:SelectedKey"], fieldWriters.Distinct());

        static bool IsTheLeafsWriter(ISymbol? symbol) =>
            symbol is IMethodSymbol { Name: "WriteSharedKey" } method
            && method.ContainingType.ToDisplayString() == "SlateWindows.Graph.ConnectionsLeafViewModel";
    }

    /// <summary>A name or a member access that is neither an invocation's
    /// callee nor the member half of a larger access — the shape in which a
    /// method group converts to a delegate (IPB-16, IPB-17).</summary>
    internal static bool IsAMethodGroupReference(ExpressionSyntax expression) =>
        expression is IdentifierNameSyntax or MemberAccessExpressionSyntax
        && !(expression.Parent is InvocationExpressionSyntax invocation && ReferenceEquals(invocation.Expression, expression))
        && !(expression is IdentifierNameSyntax && expression.Parent is MemberAccessExpressionSyntax access && ReferenceEquals(access.Name, expression));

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
            }
        }
        return "<top level>";
    }

    /// <summary>The relay is the one file that renders (contract A-10):
    /// <c>RenderLabel</c> is a member of it, and no other graph source
    /// names the renderer.</summary>
    [Fact]
    public void TheRelayIsTheOneFileThatRenders()
    {
        CSharpSource relay = CSharpSource.Load("Graph", TheRelay);
        Assert.Contains(
            relay.Root.DescendantNodes().OfType<MemberAccessExpressionSyntax>(),
            access => access.Name.Identifier.ValueText == "A11yRender");
        _ = relay.Method("RenderLabel");
    }

    /// <summary>Every shared grid under <c>Graph/</c> has its
    /// <c>Announce</c> seam swapped onto the document's relay seam.</summary>
    [Fact]
    public void EveryGridUnderGraphRidesTheRelay()
    {
        CSharpSource document = CSharpSource.Load("Graph", "GraphDocumentViewModel.cs");
        string[] relaySeams =
        [
            .. document.Root.DescendantNodes()
                .OfType<PropertyDeclarationSyntax>()
                .Where(property => property.ExpressionBody?.Expression
                    is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Relay" } access
                    && CSharpSource.Normalize(access.Expression)
                        .EndsWith("announcer", StringComparison.OrdinalIgnoreCase))
                .Select(property => property.Identifier.ValueText),
        ];
        Assert.Contains("GridRelaySeam", relaySeams);
        var gridFiles = new List<string>();
        var offenders = new List<string>();
        foreach (string file in GraphSources())
        {
            CSharpSource source = CSharpSource.LoadPath(file);
            bool constructsGrid = source.Root.DescendantNodes()
                .OfType<ObjectCreationExpressionSyntax>()
                .Any(creation => creation.Type.ToString().EndsWith("AccessibleDataGrid", StringComparison.Ordinal));
            if (!constructsGrid)
            {
                continue;
            }
            gridFiles.Add(Relative(file));
            bool swaps = source.Root.DescendantNodes()
                .OfType<AssignmentExpressionSyntax>()
                .Any(assignment => assignment.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Announce" }
                    && assignment.Right is MemberAccessExpressionSyntax right
                    && relaySeams.Contains(right.Name.Identifier.ValueText, StringComparer.Ordinal));
            if (!swaps)
            {
                offenders.Add(Relative(file));
            }
        }
        Assert.NotEmpty(gridFiles);
        Assert.True(offenders.Count == 0, "a grid under Graph/ never swaps its Announce seam onto the relay: " + string.Join(", ", offenders));
    }

    /// <summary>Rule L, Term 1 (contract A-1): the document's load entry
    /// points have ONE caller outside the document — the follow method in
    /// the workspace's graph partial — so nothing else in the shell can
    /// start a graph load.</summary>
    [Fact]
    public void TheDocumentsLoadHasOneCallerOutsideTheDocument()
    {
        string shellRoot = SourceText.ShellSourceRoot();
        var callers = new List<string>();
        foreach (string file in Directory.EnumerateFiles(shellRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || Path.GetFileName(file) == "GraphDocumentViewModel.cs")
            {
                continue;
            }
            CSharpSource source = CSharpSource.LoadPath(file);
            foreach (InvocationExpressionSyntax call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Load" } access)
                {
                    continue;
                }
                // A graph load names its kind; other documents' Load() take none.
                if (!call.ArgumentList.Arguments.Any(a => a.ToString().Contains("GraphLoadKind", StringComparison.Ordinal)))
                {
                    continue;
                }
                MethodDeclarationSyntax? owner = call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                callers.Add($"{Path.GetRelativePath(shellRoot, file).Replace('\\', '/')}:{owner?.Identifier.ValueText}");
            }
        }
        Assert.Equal(["Graph/WorkspaceViewModel.Graph.cs:GraphFollowActiveTab"], callers);
    }

    /// <summary>Contract A-6 (IGA-69): the ONE cell lookup — no source
    /// under <c>Graph/</c> reads a row's <c>Cells</c> except the document's
    /// lookup members, so no host-side position knowledge can be typed in
    /// any syntax.</summary>
    [Fact]
    public void OnlyTheDocumentsLookupReadsARowsCells()
    {
        var readers = new List<string>();
        foreach (string file in GraphSources())
        {
            CSharpSource source = CSharpSource.LoadPath(file);
            foreach (MemberAccessExpressionSyntax access in source.Root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
            {
                if (access.Name.Identifier.ValueText != "Cells")
                {
                    continue;
                }
                MethodDeclarationSyntax? owner = access.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                readers.Add($"{Relative(file)}:{owner?.Identifier.ValueText}");
            }
        }
        Assert.Equal(
            ["GraphDocumentViewModel.cs:CellAt", "GraphDocumentViewModel.cs:CellAt", "GraphDocumentViewModel.cs:CellOf", "GraphDocumentViewModel.cs:CellOf"],
            readers.OrderBy(r => r, StringComparer.Ordinal));
        // IPA-11: the permitted helpers key by the VECTOR — CellOf indexes
        // through CellIndexOf, and neither helper indexes a row by a literal.
        CSharpSource document = CSharpSource.Load("Graph", "GraphDocumentViewModel.cs");
        MethodDeclarationSyntax cellOf = document.Method("CellOf");
        Assert.Contains(
            cellOf.DescendantNodes().OfType<InvocationExpressionSyntax>(),
            call => call.Expression is IdentifierNameSyntax { Identifier.ValueText: "CellIndexOf" });
        foreach (string helper in new[] { "CellOf", "CellAt" })
        {
            MethodDeclarationSyntax method = document.Method(helper);
            Assert.DoesNotContain(
                method.DescendantNodes().OfType<ElementAccessExpressionSyntax>(),
                access => access.ArgumentList.Arguments.Any(argument => argument.Expression is LiteralExpressionSyntax));
        }
    }

    /// <summary>Contract A-5: none of core's nine headers is typed under
    /// <c>Graph/</c> — the grid is built from the fetched vector.</summary>
    [Fact]
    public void NoColumnHeaderIsTypedUnderGraph()
    {
        string[] headers = [.. uniffi.slate_uniffi.SlateUniffiMethods.GraphTableColumns().Select(s => s.Header)];
        Assert.Equal(9, headers.Length);
        var offenders = new List<string>();
        foreach (string file in GraphSources())
        {
            CSharpSource source = CSharpSource.LoadPath(file);
            foreach (LiteralExpressionSyntax literal in source.Root.DescendantNodes().OfType<LiteralExpressionSyntax>())
            {
                if (literal.Token.Value is string text && headers.Contains(text, StringComparer.Ordinal))
                {
                    offenders.Add($"{Relative(file)}: \"{text}\"");
                }
            }
        }
        Assert.True(offenders.Count == 0, "a column header is typed under Graph/: " + string.Join(", ", offenders));
    }

    /// <summary>Contract A-1 / spec R-B, as amended for W6-2 PR B2 (B2-1,
    /// IGK-19) and for W6-2 PR C (the sixth name, <c>KindOnly</c> — C-4,
    /// CD-23): no type in the WHOLE shell compilation, outside the one
    /// <c>GraphViewState</c>, declares a MUTABLE field or property of the
    /// view state's six names OR of its value TYPES — the filter, the
    /// surface mode, the groups' list — whatever the member is called; the
    /// immutable request, token, envelope and publication records carry
    /// copies by design, exempt by their declared kinds (init-only or
    /// readonly), never by a file list.</summary>
    [Fact]
    public void NoMutableShadowOfTheViewStateExistsInTheShell()
    {
        string[] names = ["SelectedKey", "Filter", "NameQuery", "Groups", "Mode", "KindOnly"];
        // W6-2 PR E (E-12 vii): the inspector's five — a query, a display
        // and a forces record join the filter and the mode; the groups' list
        // is the generic arm below.
        string[] types =
        [
            "uniffi.slate_uniffi.GraphFilter",
            "uniffi.slate_uniffi.GraphSurfaceMode",
            "uniffi.slate_uniffi.GraphVisibilityQuery",
            "uniffi.slate_uniffi.GraphDisplay",
            "uniffi.slate_uniffi.GraphForcesConfig",
        ];
        var offenders = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            if (relative == "Graph/GraphViewState.cs")
            {
                continue;
            }
            SemanticModel model = ShellCompilation.ModelFor(source);
            // A-1's NAME rule holds under Graph/ (a `Filter` or a `Mode` of
            // another surface elsewhere in the shell is its own); the TYPE
            // rule holds everywhere.
            bool underGraph = relative.StartsWith("Graph/", StringComparison.Ordinal);
            foreach (PropertyDeclarationSyntax property in source.Root.DescendantNodes().OfType<PropertyDeclarationSyntax>())
            {
                bool mutable = property.AccessorList?.Accessors.Any(a => a.Kind() == Microsoft.CodeAnalysis.CSharp.SyntaxKind.SetAccessorDeclaration) == true;
                if (!mutable)
                {
                    continue;
                }
                ITypeSymbol? type = model.GetDeclaredSymbol(property)?.Type;
                if ((underGraph && names.Contains(property.Identifier.ValueText, StringComparer.Ordinal)) || IsAViewStateValueType(type, types))
                {
                    offenders.Add($"{relative}: {property.Identifier.ValueText}");
                }
            }
            foreach (FieldDeclarationSyntax field in source.Root.DescendantNodes().OfType<FieldDeclarationSyntax>())
            {
                bool immutable = field.Modifiers.Any(m => m.ValueText is "readonly" or "const");
                if (immutable)
                {
                    continue;
                }
                ITypeSymbol? type = model.GetTypeInfo(field.Declaration.Type).Type;
                foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
                {
                    string bare = variable.Identifier.ValueText.TrimStart('_');
                    if ((underGraph && names.Any(n => string.Equals(n, bare, StringComparison.OrdinalIgnoreCase))) || IsAViewStateValueType(type, types))
                    {
                        offenders.Add($"{relative}: {variable.Identifier.ValueText}");
                    }
                }
            }
        }
        Assert.True(offenders.Count == 0, "a mutable shadow of the view state exists in the shell: " + string.Join(", ", offenders));
    }

    /// <summary>W6-2 PR C, C-4 / A-1 as amended (CD-23): the view state's
    /// three QUERY fields — the filter, the needle, the kind overlay — are
    /// written by the named owners alone, bound, across the whole shell
    /// compilation: <c>ApplyQuery</c> writes all three from one record;
    /// the navigator's <c>SetNameQuery</c> writes the needle (C-6, T4);
    /// nobody else writes the overlay. The backing fields are written by
    /// their setters alone (IGK-19's rule), and <c>ApplyQuery</c>'s own
    /// callers are the named set — the constructor's seed and the fresh
    /// open's re-apply (C-10, T5), the preset's write (C-3, T4), PR E's
    /// manual filter change by amendment — asserted as a set so a planted
    /// fourth caller fails (IGN-16).</summary>
    [Fact]
    public void TheQueryFieldsAreWrittenByTheNamedOwnersAlone()
    {
        string[] allowedWriters =
        [
            // C-6: the navigator is the ONE writer of the needle from the surface.
            "Graph/GraphNavigator.cs:SetNameQuery:NameQuery",
            "Graph/GraphViewState.cs:ApplyQuery:Filter",
            "Graph/GraphViewState.cs:ApplyQuery:KindOnly",
            "Graph/GraphViewState.cs:ApplyQuery:NameQuery",
        ];
        // ApplyQuery's callers in this PR: the preset's write and its
        // restore, both in RunPreset (C-3 (ii), (vi)); T5 adds the
        // constructor's seed and the fresh open's re-apply. W6-2 PR E (E-12
        // ii; IGW-3): four ROUTES at five invocation sites — the inspector's
        // manual change through the document's ChangeFilter (Term X1) is
        // the fourth route; the census pins the occurrences, not the owners.
        string[] allowedCallers =
        [
            // C-10: the fresh open's re-apply and the constructor's seed.
            "Graph/WorkspaceViewModel.Graph.cs:AttachGraphDocumentTo",
            "Graph/GraphDocumentViewModel.cs:ChangeFilter",
            "Graph/GraphNavigator.cs:RunPreset",
            "Graph/GraphNavigator.cs:RunPreset",
            "WorkspaceViewModel.cs:<ctor>",
        ];
        string[] queryNames = ["Filter", "NameQuery", "KindOnly"];
        string[] backingFields = ["_filter", "_nameQuery", "_kindOnly"];
        var writers = new List<string>();
        var callers = new List<string>();
        var fieldWriters = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (AssignmentExpressionSyntax assignment in source.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                ISymbol? target = model.GetSymbolInfo(assignment.Left).Symbol;
                if (target is IPropertySymbol property && queryNames.Contains(property.Name, StringComparer.Ordinal) && property.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    writers.Add($"{relative}:{OwnerOf(assignment)}:{property.Name}");
                }
                if (target is IFieldSymbol field && backingFields.Contains(field.Name, StringComparer.Ordinal) && field.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    fieldWriters.Add($"{relative}:{OwnerOf(assignment)}:{field.Name}");
                }
            }
            foreach (ArgumentSyntax argument in source.Root.DescendantNodes().OfType<ArgumentSyntax>())
            {
                if (argument.RefKindKeyword.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.RefKeyword)
                    && model.GetSymbolInfo(argument.Expression).Symbol is IFieldSymbol field
                    && backingFields.Contains(field.Name, StringComparer.Ordinal)
                    && field.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    fieldWriters.Add($"{relative}:{OwnerOf(argument)}:{field.Name}");
                }
            }
            foreach (InvocationExpressionSyntax invocation in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: "ApplyQuery" } method && method.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    callers.Add($"{relative}:{OwnerOf(invocation)}");
                }
            }
            foreach (ExpressionSyntax reference in source.Root.DescendantNodes().OfType<ExpressionSyntax>().Where(IsAMethodGroupReference))
            {
                if (model.GetSymbolInfo(reference).Symbol is IMethodSymbol { Name: "ApplyQuery" } method && method.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    callers.Add($"{relative}:{OwnerOf(reference)} (method group)");
                }
            }
        }
        Assert.Equal(allowedWriters.OrderBy(w => w, StringComparer.Ordinal), writers.OrderBy(w => w, StringComparer.Ordinal));
        Assert.Equal(allowedCallers.OrderBy(w => w, StringComparer.Ordinal), callers.OrderBy(w => w, StringComparer.Ordinal));
        // The setters alone: `SetField(ref _x, value)` inside each property.
        Assert.Equal(
            ["Graph/GraphViewState.cs:Filter:_filter", "Graph/GraphViewState.cs:KindOnly:_kindOnly", "Graph/GraphViewState.cs:NameQuery:_nameQuery"],
            fieldWriters.OrderBy(w => w, StringComparer.Ordinal));
    }

    /// <summary>W6-2 PR D (rule M, Term M1; D-15 v): <c>Mode</c> is written by
    /// exactly two sites — the workspace constructor's seed from the
    /// persisted config and the document's <c>SetMode</c> — and its backing
    /// field by the setter alone; a planted third writer fails here.</summary>
    [Fact]
    public void TheModeIsWrittenByTheSeedAndSetModeAlone()
    {
        var writers = new List<string>();
        var fieldWriters = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (AssignmentExpressionSyntax assignment in source.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                ISymbol? target = model.GetSymbolInfo(assignment.Left).Symbol;
                if (target is IPropertySymbol { Name: "Mode" } property && property.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    writers.Add($"{relative}:{OwnerOf(assignment)}:{property.Name}");
                }
                if (target is IFieldSymbol { Name: "_mode" } field && field.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    fieldWriters.Add($"{relative}:{OwnerOf(assignment)}:{field.Name}");
                }
            }
            foreach (ArgumentSyntax argument in source.Root.DescendantNodes().OfType<ArgumentSyntax>())
            {
                if (argument.RefKindKeyword.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.RefKeyword)
                    && model.GetSymbolInfo(argument.Expression).Symbol is IFieldSymbol { Name: "_mode" } field
                    && field.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    fieldWriters.Add($"{relative}:{OwnerOf(argument)}:{field.Name}");
                }
            }
        }
        Assert.Equal(
            ["Graph/GraphDocumentViewModel.cs:SetMode:Mode", "WorkspaceViewModel.cs:<ctor>:Mode"],
            writers.OrderBy(w => w, StringComparer.Ordinal));
        Assert.Equal(["Graph/GraphViewState.cs:Mode:_mode"], fieldWriters);
    }

    /// <summary>W6-2 PR E (Term Y2; E-12 ii): <c>Groups</c> is written by
    /// exactly two sites — the workspace constructor's seed from the
    /// persisted config and the inspector's <c>SetGroups</c> — and its
    /// backing field by the setter alone; a planted third writer fails here.</summary>
    [Fact]
    public void TheGroupsAreWrittenByTheSeedAndTheInspectorsSetGroupsAlone()
    {
        var writers = new List<string>();
        var fieldWriters = new List<string>();
        foreach ((string relative, CSharpSource source) in ShellCompilation.Sources)
        {
            SemanticModel model = ShellCompilation.ModelFor(source);
            foreach (AssignmentExpressionSyntax assignment in source.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                ISymbol? target = model.GetSymbolInfo(assignment.Left).Symbol;
                if (target is IPropertySymbol { Name: "Groups" } property && property.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    writers.Add($"{relative}:{OwnerOf(assignment)}:{property.Name}");
                }
                if (target is IFieldSymbol { Name: "_groups" } field && field.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    fieldWriters.Add($"{relative}:{OwnerOf(assignment)}:{field.Name}");
                }
            }
            foreach (ArgumentSyntax argument in source.Root.DescendantNodes().OfType<ArgumentSyntax>())
            {
                if (argument.RefKindKeyword.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.RefKeyword)
                    && model.GetSymbolInfo(argument.Expression).Symbol is IFieldSymbol { Name: "_groups" } field
                    && field.ContainingType.ToDisplayString() == TheViewStateType)
                {
                    fieldWriters.Add($"{relative}:{OwnerOf(argument)}:{field.Name}");
                }
            }
        }
        Assert.Equal(
            ["Graph/GraphInspectorViewModel.cs:SetGroups:Groups", "WorkspaceViewModel.cs:<ctor>:Groups"],
            writers.OrderBy(w => w, StringComparer.Ordinal));
        Assert.Equal(["Graph/GraphViewState.cs:Groups:_groups"], fieldWriters);
    }

    /// <summary>The filter, the mode, or a list of the config's groups.</summary>
    private static bool IsAViewStateValueType(ITypeSymbol? type, string[] valueTypes)
    {
        if (type is null)
        {
            return false;
        }
        string display = type.ToDisplayString().TrimEnd('?');
        if (valueTypes.Contains(display))
        {
            return true;
        }
        return type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } list
            && list.TypeArguments[0].ToDisplayString() == "uniffi.slate_uniffi.GraphGroup"
            && list.Name is "IReadOnlyList" or "List" or "IList" or "IReadOnlyCollection";
    }
}
