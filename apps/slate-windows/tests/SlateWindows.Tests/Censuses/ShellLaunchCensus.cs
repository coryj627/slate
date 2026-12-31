// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SlateWindows.Tests.Censuses;

/// <summary>
/// #1331: every shell-gate launch carries the run's own device-state root.
/// The gate's journeys start the production executable from a
/// <c>ProcessStartInfo</c> built on <c>SlateWindowsExe()</c>; each such start
/// info must pass through <c>ShellLaunch.ApplyDeviceState</c> before anything
/// else takes it (<c>Process.Start</c> or a helper), or that launch writes the
/// developer's <c>%LOCALAPPDATA%\Slate</c>. #1955: and every launch runs
/// inside a journey handed to <c>GateJourney.Run</c>, so a journey that fails
/// keeps its app log.
/// </summary>
/// <remarks>
/// <para>
/// Every use of <c>SlateWindowsExe()</c> is accounted for: a start info built
/// on it (its constructor argument or its initializer, explicitly or
/// target-typed), or a read of the path that starts nothing
/// (<see cref="PathReads"/>). Anything else — <c>Process.Start(SlateWindowsExe())</c>,
/// a field assigned later — fails, because the census cannot follow it.
/// </para>
/// <para>
/// It lives here, not in the gate's project: the gate also runs from its
/// binaries alone on a runner with no source, and only this project carries
/// Roslyn. It reads the gate's sources from the checkout.
/// </para>
/// </remarks>
public sealed class ShellLaunchCensus
{
    /// <summary>The launches counted on 2026-10-26: 31 in
    /// <c>ShellAccessibilityTests.cs</c> (<c>StartShellProcess</c>'s among
    /// them), 3 in <c>.Rescan.cs</c> and one in each of eight other partials.
    /// Fewer means the walk missed files, not that launches went away.</summary>
    private const int LaunchesAtLeast = 42;

    /// <summary>Calls that only read the executable's path and return
    /// nothing a launch could start (not <c>GetFullPath</c>, whose result is
    /// the executable again).</summary>
    private static readonly HashSet<string> PathReads = new(StringComparer.Ordinal)
    {
        "GetFileName",
        "GetFileNameWithoutExtension",
        "Exists",
    };

    [Fact]
    public void EveryShellLaunchAppliesTheDeviceState()
    {
        string suite = Path.Combine(
            SourceText.RepoRoot(), "apps", "slate-windows", "tests", "SlateWindows.AccessibilityTests");
        var launches = 0;
        var failures = new List<string>();
        foreach (string file in Directory.EnumerateFiles(suite, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(suite, file).Replace('\\', '/');
            if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal))
            {
                continue;
            }
            CompilationUnitSyntax root = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetCompilationUnitRoot();
            foreach (InvocationExpressionSyntax exe in root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(IsSlateWindowsExe))
            {
                string where = $"{relative}:{exe.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";
                BaseObjectCreationExpressionSyntax? creation = exe.Ancestors()
                    .TakeWhile(node => node is not StatementSyntax and not MemberDeclarationSyntax)
                    .OfType<BaseObjectCreationExpressionSyntax>()
                    .FirstOrDefault(IsStartInfo);
                if (creation is null)
                {
                    if (exe.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax reader }
                        && NameOf(reader) is { } read
                        && PathReads.Contains(read))
                    {
                        continue;
                    }
                    failures.Add($"{where}: SlateWindowsExe() is used outside a ProcessStartInfo the census can follow");
                    continue;
                }
                launches++;
                if (creation.Parent is not EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator })
                {
                    failures.Add($"{where}: the start info is not held in a local, so nothing can be checked about it");
                    continue;
                }
                string local = declarator.Identifier.ValueText;
                SyntaxNode? body = declarator.Ancestors().FirstOrDefault(node =>
                    node is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax);
                if (body is null)
                {
                    failures.Add($"{where}: no enclosing method");
                    continue;
                }
                // Every call that takes the start info, in source order: the
                // first must be ShellLaunch.ApplyDeviceState.
                InvocationExpressionSyntax[] takers = [.. body.DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Where(invocation => invocation.SpanStart > declarator.SpanStart
                        && invocation.ArgumentList.Arguments.Any(argument =>
                            argument.Expression is IdentifierNameSyntax { Identifier.ValueText: var name } && name == local))
                    .OrderBy(invocation => invocation.SpanStart)];
                if (takers.Length == 0 || !IsApplyDeviceState(takers[0]))
                {
                    failures.Add(takers.Length == 0
                        ? $"{where}: '{local}' never reaches ShellLaunch.ApplyDeviceState"
                        : $"{where}: '{local}' reaches {takers[0].Expression} before ShellLaunch.ApplyDeviceState");
                }
            }
        }

        Assert.True(
            launches >= LaunchesAtLeast,
            $"the census found {launches} shell launches; the suite held {LaunchesAtLeast} when it was written, so the walk is partial.");
        Assert.True(failures.Count == 0, "shell launches without the run's device-state root (#1331):\n" + string.Join("\n", failures));
    }

    /// <summary>The launches of the app counted on 2026-12-28: 66 start
    /// infos built on <c>SlateWindowsExe()</c>. Fewer means the walk missed
    /// files.</summary>
    private const int JourneyLaunchesAtLeast = 66;

    /// <summary>
    /// #1955: every launch of the app runs inside a journey handed to
    /// <c>GateJourney.Run</c>, the seam that keeps a failing journey's app log
    /// before its teardown deletes it. A launch is the start of a start info
    /// built on <c>SlateWindowsExe()</c> (the start info itself when no
    /// <c>Process.Start</c> takes it in the same function). It runs inside a
    /// journey when a lambda handed to <c>GateJourney.Run</c> as its journey
    /// holds it, or when it stands in a helper (a method or a local function)
    /// every call of which runs inside a journey, followed by name. A launch
    /// in the teardown or in the evidence the seam is handed does not count:
    /// the teardown runs after the keep, and the evidence only when the
    /// journey has failed. A test that launches outside a journey fails, and
    /// so do a helper nothing calls, a helper handed on as a method group,
    /// and a launch in any other lambda inside a journey, which may run once
    /// the journey has ended.
    /// </summary>
    /// <remarks>
    /// Two helpers of one name are followed as one. What it does not see: a
    /// helper handed on as a method group of another object
    /// (<c>other.Open</c>), when every direct call of it runs inside a
    /// journey.
    /// </remarks>
    [Fact]
    public void EveryShellLaunchRunsInsideAGateJourney()
    {
        string suite = Path.Combine(
            SourceText.RepoRoot(), "apps", "slate-windows", "tests", "SlateWindows.AccessibilityTests");
        var roots = new List<(string Relative, CompilationUnitSyntax Root)>();
        foreach (string file in Directory.EnumerateFiles(suite, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(suite, file).Replace('\\', '/');
            if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal))
            {
                continue;
            }
            roots.Add((relative, CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetCompilationUnitRoot()));
        }

        (int launches, IReadOnlyList<string> failures) = LaunchesOutsideAJourney(roots);

        Assert.True(
            launches >= JourneyLaunchesAtLeast,
            $"the census found {launches} launches; the suite held {JourneyLaunchesAtLeast} when it was written, so the walk is partial.");
        Assert.True(
            failures.Count == 0,
            "launches of the app outside a GateJourney.Run journey, whose app log a failure would delete (#1955). "
            + "Run the journey through GateJourney.Run(name, logDirectory, journey, teardown):\n" + string.Join("\n", failures));
    }

    /// <summary>What every planted gate source stands in: the executable, a
    /// start info's launch, and the seam with the journey and teardown
    /// parameters of the real one.</summary>
    private const string PlantedOpening =
        "using System; using System.Diagnostics;\n"
        + "static class GateJourney { public static void Run(string name, string logs, Action journey, Action teardown) { } "
        + "public static void Run(Func<(string, string)> evidence, Action journey, Action teardown) { } }\n"
        + "public sealed partial class Planted {\n"
        + "private static string SlateWindowsExe() => \"SlateWindows.exe\";\n"
        + "private static Process Start() { var start = new ProcessStartInfo(SlateWindowsExe()); return Process.Start(start)!; }\n";

    /// <summary>Each branch of the walk on a planted source, inside and
    /// outside a journey: the launch is <c>Start()</c>, a helper every planted
    /// source shares.</summary>
    public static TheoryData<string, string, string> PlantedLaunches => new()
    {
        { "a test that launches in its journey", "[Fact] public void F() => GateJourney.Run(\"f\", \"logs\", () => { Start(); }, () => { });", "inside" },
        { "a test that launches outside a journey", "[Fact] public void F() { Start(); }", "outside" },
        { "a helper every call of which is in a journey", "private static void Open() => Start(); [Fact] public void F() => GateJourney.Run(\"f\", \"logs\", () => { Open(); }, () => { });", "inside" },
        { "a helper called once outside a journey", "private static void Open() => Start(); [Fact] public void F() => GateJourney.Run(\"f\", \"logs\", () => { Open(); }, () => { }); [Fact] public void G() { Open(); }", "outside" },
        { "a helper nothing calls", "private static void Open() => Start(); [Fact] public void F() => GateJourney.Run(\"f\", \"logs\", () => { }, () => { });", "outside" },
        { "a local function called in a journey", "[Fact] public void F() { void Open() => Start(); GateJourney.Run(\"f\", \"logs\", () => { Open(); }, () => { }); }", "inside" },
        { "a local function called outside a journey", "[Fact] public void F() { void Open() => Start(); Open(); GateJourney.Run(\"f\", \"logs\", () => { }, () => { }); }", "outside" },
        { "a launch in the teardown", "[Fact] public void F() => GateJourney.Run(\"f\", \"logs\", () => { }, () => { Start(); });", "outside" },
        { "a launch in the evidence", "[Fact] public void F() => GateJourney.Run(() => { Start(); return (\"f\", \"logs\"); }, () => { }, () => { });", "outside" },
        { "a launch in the journey of the evidence overload", "[Fact] public void F() => GateJourney.Run(() => (\"f\", \"logs\"), () => { Start(); }, () => { });", "inside" },
        { "a launch in a teardown named before the journey", "[Fact] public void F() => GateJourney.Run(\"f\", \"logs\", teardown: () => { Start(); }, journey: () => { });", "outside" },
        { "a launch in a journey named after the teardown", "[Fact] public void F() => GateJourney.Run(\"f\", \"logs\", teardown: () => { }, journey: () => { Start(); });", "inside" },
        { "a launch a journey hands to a task", "[Fact] public void F() => GateJourney.Run(\"f\", \"logs\", () => { System.Threading.Tasks.Task.Run(() => { Start(); }); }, () => { });", "outside" },
        { "a helper also handed on as a method group", "private static void Open() => Start(); [Fact] public void F() => GateJourney.Run(\"f\", \"logs\", () => { Open(); }, () => { }); [Fact] public void G() { Action launch = Open; launch(); }", "outside" },
        { "a helper also handed on through its type", "private static void Open() => Start(); [Fact] public void F() => GateJourney.Run(\"f\", \"logs\", () => { Open(); }, () => { }); [Fact] public void G() { Action launch = Planted.Open; launch(); }", "outside" },
        { "a helper whose name is also read as text", "private static void Open() => Start(); [Fact] public void F() => GateJourney.Run(nameof(Open), \"logs\", () => { Open(); }, () => { });", "inside" },
    };

    /// <summary>A start info started twice is read at each start: one inside
    /// the journey does not answer for one after it.</summary>
    [Fact]
    public void AStartInfoStartedAgainAfterItsJourneyIsOutside()
    {
        CompilationUnitSyntax root = CSharpSyntaxTree.ParseText(
            PlantedOpening.Replace(
                "private static Process Start() { var start = new ProcessStartInfo(SlateWindowsExe()); return Process.Start(start)!; }\n",
                string.Empty,
                StringComparison.Ordinal)
            + "[Fact] public void F() { var start = new ProcessStartInfo(SlateWindowsExe()); "
            + "GateJourney.Run(\"f\", \"logs\", () => { Process.Start(start); }, () => { }); Process.Start(start); }\n}\n").GetCompilationUnitRoot();
        Assert.DoesNotContain(root.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        (int launches, IReadOnlyList<string> failures) = LaunchesOutsideAJourney([("Planted.cs", root)]);

        Assert.Equal(1, launches);
        Assert.Contains("launches outside a journey", Assert.Single(failures), StringComparison.Ordinal);
    }

    /// <summary>The walk on a planted source sees each branch as it reads
    /// the gate's own: a launch inside a journey passes, any other fails.</summary>
    [Theory]
    [MemberData(nameof(PlantedLaunches))]
    public void TheJourneyWalkSeesAPlantedLaunch(string form, string planted, string expected)
    {
        CompilationUnitSyntax root = CSharpSyntaxTree.ParseText(PlantedOpening + planted + "\n}\n").GetCompilationUnitRoot();
        Assert.DoesNotContain(root.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        (int launches, IReadOnlyList<string> failures) = LaunchesOutsideAJourney([("Planted.cs", root)]);

        Assert.Equal(1, launches);
        string seen = failures.Count == 0 ? "inside" : "outside";
        Assert.True(expected == seen, $"{form}: expected {expected}, the walk answered {seen}: {string.Join(" | ", failures)}");
    }

    /// <summary>The launches in <paramref name="roots"/>, and each one that
    /// runs outside a journey, with where and why.</summary>
    private static (int Launches, IReadOnlyList<string> Failures) LaunchesOutsideAJourney(
        IReadOnlyList<(string Relative, CompilationUnitSyntax Root)> roots)
    {
        var journeys = new JourneyWalk(roots);
        var launches = 0;
        var failures = new List<string>();
        foreach ((string relative, CompilationUnitSyntax root) in roots)
        {
            foreach (InvocationExpressionSyntax exe in root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(IsSlateWindowsExe))
            {
                if (exe.Ancestors()
                        .TakeWhile(node => node is not StatementSyntax and not MemberDeclarationSyntax)
                        .OfType<BaseObjectCreationExpressionSyntax>()
                        .FirstOrDefault(IsStartInfo) is null)
                {
                    continue;
                }
                launches++;
                InvocationExpressionSyntax[] starts = StartsOf(exe);
                foreach (SyntaxNode launch in starts.Length == 0 ? [exe] : starts)
                {
                    string where = $"{relative}:{launch.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";
                    if (journeys.Outside(launch) is { } why)
                    {
                        failures.Add($"{where}: {why}");
                    }
                }
            }
        }
        return (launches, failures);
    }

    /// <summary>Every <c>Process.Start</c> that takes the start info built
    /// around <paramref name="exe"/>, in the function that builds it.</summary>
    private static InvocationExpressionSyntax[] StartsOf(InvocationExpressionSyntax exe)
    {
        if (exe.Ancestors().OfType<VariableDeclaratorSyntax>().FirstOrDefault() is not { } declarator)
        {
            return [];
        }
        string local = declarator.Identifier.ValueText;
        SyntaxNode? function = declarator.Ancestors().FirstOrDefault(node =>
            node is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax);
        return function is null ? [] : [.. function.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(invocation =>
            invocation.SpanStart > declarator.SpanStart
            && invocation.Expression is MemberAccessExpressionSyntax
            {
                Expression: IdentifierNameSyntax { Identifier.ValueText: "Process" },
                Name.Identifier.ValueText: "Start",
            }
            && invocation.ArgumentList.Arguments.Any(argument =>
                argument.Expression is IdentifierNameSyntax { Identifier.ValueText: var name } && name == local))];
    }

    /// <summary>#1955: follows a launch up to the journey that runs it.</summary>
    private sealed class JourneyWalk(IReadOnlyList<(string Relative, CompilationUnitSyntax Root)> roots)
    {
        private readonly Dictionary<SyntaxNode, string?> _helpers = [];

        /// <summary>Why <paramref name="node"/> runs outside a journey, or
        /// null when it runs inside one.</summary>
        public string? Outside(SyntaxNode node)
        {
            foreach (SyntaxNode ancestor in node.Ancestors())
            {
                switch (ancestor)
                {
                    case AnonymousFunctionExpressionSyntax lambda when IsHandedToGateJourney(lambda):
                        return null;
                    case AnonymousFunctionExpressionSyntax:
                        return "it launches in a lambda that may run after its journey has ended";
                    case LocalFunctionStatementSyntax local:
                        return Helper(local, local.Identifier.ValueText, local.Ancestors().OfType<MemberDeclarationSyntax>().First());
                    case MethodDeclarationSyntax method when IsTest(method):
                        return $"the test {method.Identifier.ValueText} launches outside a journey";
                    case MethodDeclarationSyntax method:
                        return Helper(method, method.Identifier.ValueText, null);
                    case BaseMethodDeclarationSyntax or AccessorDeclarationSyntax:
                        return "it launches from a member the census cannot follow";
                }
            }
            return "it stands in no member";
        }

        private string? Helper(SyntaxNode declaration, string name, SyntaxNode? scope)
        {
            if (_helpers.TryGetValue(declaration, out string? known))
            {
                return known;
            }
            // A cycle reads as outside until its walk ends.
            _helpers[declaration] = $"{name} is reached only through itself";
            IEnumerable<SyntaxNode> within = scope is null ? roots.Select(root => (SyntaxNode)root.Root) : [scope];
            InvocationExpressionSyntax[] calls = [.. within
                .SelectMany(node => node.DescendantNodes().OfType<InvocationExpressionSyntax>())
                .Where(call => NameOf(call) == name
                    && !(call.SyntaxTree == declaration.SyntaxTree && declaration.Span.Contains(call.Span)))];
            IdentifierNameSyntax? handedOn = within
                .SelectMany(node => node.DescendantNodes().OfType<IdentifierNameSyntax>())
                .FirstOrDefault(reference => reference.Identifier.ValueText == name && IsHandedOn(reference));
            string? why = handedOn is not null
                ? $"{name} launches and is handed on as a method group at line {handedOn.GetLocation().GetLineSpan().StartLinePosition.Line + 1}, so the census cannot follow it to a journey"
                : calls.Length == 0
                ? $"{name} launches and nothing calls it, so the census cannot follow it to a journey"
                : calls.Select(Outside).FirstOrDefault(reason => reason is not null) is { } reason
                    ? $"{name}, called where {reason}"
                    : null;
            _helpers[declaration] = why;
            return why;
        }

        /// <summary>Whether a reference to a helper's name hands the helper
        /// on, as a delegate's value, where a call of it would be read. A
        /// member of another object that shares the name is not the helper;
        /// nor is a name read by <c>nameof</c> or a named argument's
        /// label.</summary>
        private static bool IsHandedOn(IdentifierNameSyntax reference)
        {
            ExpressionSyntax whole = reference;
            if (reference.Parent is MemberAccessExpressionSyntax member && member.Name == reference)
            {
                bool onItsType = member.Expression is ThisExpressionSyntax
                    || (member.Expression is IdentifierNameSyntax { Identifier.ValueText: var type }
                        && reference.Ancestors().OfType<TypeDeclarationSyntax>().Any(declared => declared.Identifier.ValueText == type));
                if (!onItsType)
                {
                    return false;
                }
                whole = member;
            }
            return whole.Parent switch
            {
                InvocationExpressionSyntax call when call.Expression == whole => false,
                MemberAccessExpressionSyntax or NameColonSyntax or NameEqualsSyntax => false,
                ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } } => false,
                _ => true,
            };
        }

        /// <summary>Whether <paramref name="lambda"/> is the journey a
        /// <c>GateJourney.Run</c> call is handed: the argument named
        /// <c>journey</c>, or the unnamed one before the teardown, which is
        /// the last parameter of every overload.</summary>
        private static bool IsHandedToGateJourney(AnonymousFunctionExpressionSyntax lambda) =>
            lambda.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } arguments } argument
            && call.Expression is MemberAccessExpressionSyntax
            {
                Expression: IdentifierNameSyntax { Identifier.ValueText: "GateJourney" },
                Name.Identifier.ValueText: "Run",
            }
            && arguments.Arguments.Count >= 3
            && (argument.NameColon is { Name.Identifier.ValueText: var parameter }
                ? parameter == "journey"
                : arguments.Arguments.IndexOf(argument) == arguments.Arguments.Count - 2);

        private static bool IsTest(MethodDeclarationSyntax method) =>
            method.AttributeLists.SelectMany(list => list.Attributes)
                .Any(attribute => attribute.Name.ToString() is "Fact" or "Theory" or "Xunit.Fact" or "Xunit.Theory");
    }

    private static bool IsSlateWindowsExe(InvocationExpressionSyntax invocation) =>
        invocation.ArgumentList.Arguments.Count == 0 && NameOf(invocation) == "SlateWindowsExe";

    private static string? NameOf(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        _ => null,
    };

    private static bool IsStartInfo(BaseObjectCreationExpressionSyntax creation) => creation switch
    {
        ObjectCreationExpressionSyntax { Type: var type } => IsStartInfoType(type),
        ImplicitObjectCreationExpressionSyntax
        {
            Parent: EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Type: var declared } } },
        } => IsStartInfoType(declared),
        _ => false,
    };

    private static bool IsStartInfoType(TypeSyntax type) =>
        type is IdentifierNameSyntax { Identifier.ValueText: "ProcessStartInfo" }
            or QualifiedNameSyntax { Right.Identifier.ValueText: "ProcessStartInfo" };

    private static bool IsApplyDeviceState(InvocationExpressionSyntax invocation) =>
        invocation.Expression is MemberAccessExpressionSyntax
        {
            Expression: IdentifierNameSyntax { Identifier.ValueText: "ShellLaunch" },
            Name.Identifier.ValueText: "ApplyDeviceState",
        };
}
