// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SlateWindows.Tests.Censuses;

/// <summary>
/// How the Windows tests wait, kept by rule over both test projects (the
/// unit project and the shell gate's). Each rule is a fact of its own with
/// its own allow-list, over one shared walk, and each is a pure function of
/// the sources it is handed, so a planted source proves the rule sees what
/// it forbids.
/// </summary>
/// <remarks>
/// <para>
/// The walk is the two test projects' own compilations as their builds
/// recorded them (<see cref="TestEvidenceCompilation"/>). Rule 3 binds; it
/// does not read spellings: a gate is a gate by its type, whether it is a
/// field, a <c>var</c>, an element of a list or a pattern variable, and a
/// session is a session by its type. Rules 1 and 2 read the shape of the
/// source (a statement, a loop, a lambda) and bind the names the framework
/// owns; each says in its header which names it reads as spelled.
/// </para>
/// <para>
/// Rule 3 (#1673) is the first. A later rule is appended as a block of its
/// own at the end of the file: rules 1 and 2 (plan 47 CB-6) stand after it,
/// rule 4 (plan 47 CB-7) after them, and rule 5 (#2150) last.
/// </para>
/// </remarks>
[Trait("census", "test-wait")]
public sealed class TestWaitCensus
{
    // ---- Shared: the walk -------------------------------------------------

    /// <summary>One test project: its compilation and its own source files
    /// (nothing under <c>bin</c> or <c>obj</c>).</summary>
    internal sealed record TestProject(string Name, CSharpCompilation Compilation, IReadOnlyList<SyntaxTree> Sources);

    /// <summary>One thing a rule refuses: the file (relative to the tests
    /// folder), the type, the line and what is wrong there.</summary>
    internal sealed record Violation(string File, string Type, int Line, string Text)
    {
        public override string ToString() => $"{File}:{Line} ({Type}): {Text}";
    }

    private const string UnitProject = "SlateWindows.Tests";
    private const string GateProject = "SlateWindows.AccessibilityTests";

    /// <summary>The files counted on 2026-11-16: 422 in the unit project and
    /// 33 in the gate's. Fewer means the walk missed files, not that the
    /// projects shrank.</summary>
    private static readonly (string Project, int Files)[] FilesAtLeast = [(UnitProject, 400), (GateProject, 30)];

    private static readonly Lazy<IReadOnlyList<TestProject>> Walk = new(ReadBothTestProjects);

    private static string TestsRoot() => Path.Combine(SourceText.RepoRoot(), "apps", "slate-windows", "tests");

    private static string FileOf(SyntaxTree tree) =>
        Path.GetRelativePath(TestsRoot(), tree.FilePath).Replace('\\', '/');

    private static IReadOnlyList<TestProject> ReadBothTestProjects()
    {
        string root = TestsRoot();
        return [.. TestEvidenceCompilation.Projects.Select(evidence =>
        {
            CSharpCompilation compilation = evidence.Compilation;
            string name = compilation.AssemblyName ?? string.Empty;
            return new TestProject(
                name,
                compilation,
                [.. compilation.SyntaxTrees.Where(tree => IsOwnSource(Path.Combine(root, name), tree.FilePath))]);
        })];
    }

    private static bool IsOwnSource(string projectRoot, string path)
    {
        string relative = Path.GetRelativePath(projectRoot, path);
        string[] segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return !Path.IsPathRooted(relative)
            && segments[0] != ".."
            && !segments.Any(segment => segment is "bin" or "obj");
    }

    [Fact]
    public void TheWalkReadsBothTestProjects()
    {
        IReadOnlyList<TestProject> projects = Walk.Value;
        foreach ((string project, int files) in FilesAtLeast)
        {
            TestProject? read = projects.SingleOrDefault(candidate => candidate.Name == project);
            Assert.True(read is not null, $"the walk did not read {project}");
            Assert.True(
                read.Sources.Count >= files,
                $"the walk read {read.Sources.Count} files of {project}; it held at least {files} when the census "
                + "was written, so the walk is partial.");
        }
        Assert.Equal(FilesAtLeast.Length, projects.Count);
    }

    /// <summary>Fails on a hit no entry explains, on an entry with no reason,
    /// date or end, and on an entry that matches no hit.</summary>
    private static void AssertOnlyTheListed(
        IReadOnlyList<Violation> found,
        (string File, string Type, string Reason, string Dated, string Ends)[] allowed,
        string remedy)
    {
        string[] unexplained = [.. allowed
            .Where(entry => string.IsNullOrWhiteSpace(entry.Reason) || string.IsNullOrWhiteSpace(entry.Dated)
                || string.IsNullOrWhiteSpace(entry.Ends))
            .Select(entry => $"{entry.File} ({entry.Type})")];
        Assert.True(
            unexplained.Length == 0,
            "Allow-list entries with no reason, no date or no end: " + string.Join(", ", unexplained));

        string[] offenders = [.. found
            .Where(violation => !allowed.Any(entry => entry.File == violation.File && entry.Type == violation.Type))
            .Select(violation => violation.ToString())];
        Assert.True(offenders.Length == 0, remedy + "\n" + string.Join("\n", offenders));

        string[] stale = [.. allowed
            .Where(entry => !found.Any(violation => violation.File == entry.File && violation.Type == entry.Type))
            .Select(entry => $"{entry.File} ({entry.Type})")];
        Assert.True(stale.Length == 0, "Allow-list entries that match no hit: " + string.Join(", ", stale));
    }

    // ---- Rule 3 (#1673): no fixture tears down under work it released ----
    //
    // 3a: a type's Dispose never disposes a gate the type sets, releases or
    //     waits on. A worker that has not reached the gate yet, or is still
    //     waking on it, meets a disposed event.
    // 3b: a Dispose that releases a gate and later tears a session down has
    //     a drain between its last release and the session, so all the
    //     released work ends while the session lives.
    //
    // What rule 3 does not prove. It reads a teardown in source order, not
    // in the order a run takes through its branches. It follows a test
    // method the teardown calls one level deep, and another fixture's
    // Dispose by what that Dispose does as a whole. 3b sees that a drain is
    // named between the release and the session, not that it is the drain of
    // the released work: each fixture's forced fact proves that
    // (TeardownWitness). A park and the host that owns its session are two
    // objects a fact disposes one after the other, and no rule joins them. A
    // gate or a session reached through a variable of a wider type
    // (IDisposable, object) is not followed. The using-declared gates in
    // fact bodies are outside the rule.

    /// <summary>Fixtures rule 3b names whose teardown is right as it stands.
    /// In two the product's own lifecycle waits for the released work before
    /// it lets the session go, so the fixture names no drain of its own; in
    /// one the release the rule sees after the drain lets nothing go. Rule
    /// 3a has no such list: there is no right way to dispose a gate a worker
    /// may still reach. Each row stands: the owner accepted all three on
    /// 2026-12-21 (plan 47 CB-46).</summary>
    private static readonly (string File, string Type, string Reason, string Dated, string Ends)[] RightAsTheyStand =
    [
        (
            "SlateWindows.Tests/ConnectionsLeafTests.Model.cs",
            "ModelCaseResources",
            "its park's Dispose stands after Host.Settle's drain and only sets a gate every path has set already: "
            + "DisposeModelWorkspace, or the line that sets the gate, releases the fetch before the drain",
            "2026-11-16",
            StandingByTheOwner),
        (
            "SlateWindows.Tests/RescanTests.cs",
            "Harness",
            "its gates park the open's session load and a rescan's core call; Lifecycle.Dispose drains every admitted "
            + "rescan core call and waits for the session load before it disposes the session",
            "2026-11-16",
            StandingByTheOwner),
        (
            "SlateWindows.Tests/PumpedSaveReentrancyTests.cs",
            "Host",
            "its gates park a save's write and the sidebar's tree reads; Lifecycle.Dispose joins the sidebar's work and "
            + "the workspace's save workers before it disposes the session",
            "2026-11-16",
            StandingByTheOwner),
    ];

    private const string StandingByTheOwner = "standing: accepted by the owner, 2026-12-21 (plan 47 CB-46)";

    private static readonly HashSet<string> GateTypes = new(StringComparer.Ordinal)
    {
        "ManualResetEventSlim",
        "ManualResetEvent",
        "AutoResetEvent",
        "SemaphoreSlim",
        "CountdownEvent",
        "EventWaitHandle",
        "Semaphore",
    };

    /// <summary>What a type does with a gate besides disposing it: it lets
    /// waiters go, or it waits.</summary>
    private static readonly HashSet<string> GateUses = new(StringComparer.Ordinal)
    {
        "Set",
        "Reset",
        "Release",
        "Signal",
        "AddCount",
        "TryAddCount",
        "Wait",
        "WaitOne",
        "WaitAsync",
        "WaitHandle",
        "AvailableWaitHandle",
    };

    private static readonly HashSet<string> GateReleases = new(StringComparer.Ordinal) { "Set", "Release", "Signal" };

    private static readonly HashSet<string> CompletionReleases = new(StringComparer.Ordinal)
    {
        "SetResult",
        "TrySetResult",
        "SetException",
        "TrySetException",
        "SetCanceled",
        "TrySetCanceled",
        "SetFromTask",
        "TrySetFromTask",
    };

    private static readonly HashSet<string> SessionTypes = new(StringComparer.Ordinal)
    {
        "VaultSession",
        "VaultLifecycleViewModel",
    };

    /// <summary>The calls that wait for work on the pool. Not
    /// <c>PumpedDispatcher.Drain()</c>: it runs what is queued on the
    /// dispatcher and waits for no pool work.</summary>
    private static readonly HashSet<string> Drains = new(StringComparer.Ordinal)
    {
        "PumpUntilDrained",
        "WhenRefreshWorkDrained",
        "WhenAllWorkDrained",
        "WhenIdle",
        "DrainBeforeTheSessionGoes",
    };

    [Fact]
    public void NoFixtureDisposesAGateItReleasesOrWaitsOn()
    {
        List<Violation> found = [];
        foreach (TestProject project in Walk.Value)
        {
            found.AddRange(GatesDisposedInTeardown(project.Compilation, project.Sources, FileOf));
        }
        Assert.True(
            found.Count == 0,
            "These dispose a gate their own type sets, releases or waits on. A worker that has not reached the gate "
            + "yet, or is still waking on it, meets a disposed event. Release the gate and leave it to the collector "
            + "(GraphDiagramTests.Lineage's park), or hold with HeldWork, which has nothing to dispose. This rule has "
            + "no allow-list:\n" + string.Join("\n", found));
    }

    [Fact]
    public void AFixtureThatReleasesAGateDrainsBeforeItsSessionGoes()
    {
        List<Violation> found = [];
        foreach (TestProject project in Walk.Value)
        {
            found.AddRange(ReleasesWithNoDrainBeforeTheSession(project.Compilation, project.Sources, FileOf));
        }
        AssertOnlyTheListed(
            found,
            RightAsTheyStand,
            "These release held work and then dispose a session with no drain after the last release, so the "
            + "released work can run after the session is gone. Wait for it first: "
            + "TeardownWitness.DrainBeforeTheSessionGoes over the product's own drain (WhenRefreshWorkDrained, "
            + "WhenAllWorkDrained, WhenIdle), then the session:");
    }

    /// <summary>An allow-list entry with no end fails, as one with no reason or no
    /// date does.</summary>
    [Fact]
    public void AnAllowListEntryWithNoEndFails()
    {
        Xunit.Sdk.XunitException failure = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertOnlyTheListed(
            [],
            [("SlateWindows.Tests/Planted.cs", "Planted", "a reason", "2026-12-21", " ")],
            "remedy"));
        Assert.Contains("no end", failure.Message, StringComparison.Ordinal);
        Assert.Contains("SlateWindows.Tests/Planted.cs (Planted)", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>Rule 3a on planted sources and rule 3b on planted sources:
    /// each forbidden form is seen, and each right form is left alone.</summary>
    [Theory]
    [MemberData(nameof(PlantedFixtures))]
    public void TheTeardownRulesSeeAPlantedFixture(string form, string planted, string expected)
    {
        CSharpCompilation unit = Walk.Value.Single(project => project.Name == UnitProject).Compilation;
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            "using uniffi.slate_uniffi;\nnamespace SlateWindows.Tests.Planted;\n" + planted,
            (CSharpParseOptions)unit.SyntaxTrees.First().Options,
            path: "Planted.cs");
        Assert.DoesNotContain(tree.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        CSharpCompilation compilation = unit.AddSyntaxTrees(tree);
        Diagnostic[] unbound = [.. compilation.GetSemanticModel(tree).GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        Assert.True(unbound.Length == 0, $"{form}: the planted source does not bind:\n" + string.Join("\n", unbound.Select(d => d.ToString())));

        bool disposesAGate = GatesDisposedInTeardown(compilation, [tree], _ => "Planted.cs").Count > 0;
        bool hasNoDrain = ReleasesWithNoDrainBeforeTheSession(compilation, [tree], _ => "Planted.cs").Count > 0;
        string seen = (disposesAGate, hasNoDrain) switch
        {
            (true, true) => "3a+3b",
            (true, false) => "3a",
            (false, true) => "3b",
            _ => "clean",
        };
        Assert.True(expected == seen, $"{form}: expected {expected}, the rules answered {seen}");
    }

    public static TheoryData<string, string, string> PlantedFixtures() => new()
    {
        {
            "sets and disposes one field",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); "
            + "public void Hook() => _release.Wait(); public void Dispose() { _release.Set(); _release.Dispose(); } }",
            "3a"
        },
        {
            "sets through its own Release(), then disposes",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); "
            + "public void Release() => _release.Set(); public void Dispose() { Release(); _release.Dispose(); } }",
            "3a"
        },
        {
            "disposes through its own helper",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); "
            + "private void Free() => _release.Dispose(); public void Dispose() { _release.Set(); Free(); } }",
            "3a"
        },
        {
            "sets in one loop, disposes in another",
            "sealed class P : IDisposable { private readonly List<ManualResetEventSlim> _gates = []; "
            + "public void Dispose() { foreach (ManualResetEventSlim gate in _gates) { gate.Set(); } "
            + "foreach (var gate in _gates) { gate.Dispose(); } } }",
            "3a"
        },
        {
            "disposes a gate its hook waits on",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _gate = new(false); public Action Hook; "
            + "public P() { Hook = () => _gate.Wait(TimeSpan.FromSeconds(30)); } public void Dispose() { _gate.Dispose(); } }",
            "3a"
        },
        {
            "disposes by method group",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _gate = new(false); "
            + "static void CleanUp(Action action) => action(); public void Park() => _gate.Wait(); "
            + "public void Dispose() { CleanUp(_gate.Dispose); } }",
            "3a"
        },
        {
            "disposes by a using in Dispose",
            "sealed class P : IDisposable { private readonly SemaphoreSlim _gate = new(0); public void Park() => _gate.Wait(); "
            + "public void Dispose() { using (_gate) { _gate.Release(); } } }",
            "3a"
        },
        {
            "disposes a gate a using statement declares, with a worker on it",
            "sealed class P : IDisposable { public void Dispose() { using (var gate = new ManualResetEventSlim(false)) "
            + "{ _ = Task.Run(() => gate.Wait()); gate.Set(); } } }",
            "3a"
        },
        {
            "disposes the second gate of a using statement",
            "sealed class P : IDisposable { public void Dispose() { using (ManualResetEventSlim first = new(false), second = new(false)) "
            + "{ _ = Task.Run(() => second.Wait()); second.Set(); } } }",
            "3a"
        },
        {
            "disposes a private gate a getter answers",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _gate = new(false); "
            + "public ManualResetEventSlim Gate => _gate; public void Dispose() { _gate.Dispose(); } } "
            + "sealed class User { void Use(P p) => p.Gate.Wait(); }",
            "3a"
        },
        {
            "disposes a private gate a method returns",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _gate = new(false); "
            + "public ManualResetEventSlim Park() { return _gate; } public void Dispose() { _gate.Dispose(); } }",
            "3a"
        },
        {
            "disposes a private gate an iterator yields",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _gate = new(false); "
            + "public IEnumerable<ManualResetEventSlim> Gates() { yield return _gate; } public void Dispose() { _gate.Dispose(); } }",
            "3a"
        },
        {
            "disposes a private gate it put in a new array",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _gate = new(false); "
            + "public ManualResetEventSlim[] Gates() { ManualResetEventSlim[] all = [_gate]; return all; } public void Dispose() { _gate.Dispose(); } }",
            "3a"
        },
        {
            "disposes through a null check and a pattern variable",
            "sealed class P : IDisposable { private ManualResetEventSlim? _gate = new(false); "
            + "ManualResetEventSlim? Held() => _gate; public void Park() => _gate?.Wait(); "
            + "public void Dispose() { if (Held() is { } held) { held.Dispose(); } } }",
            "3a"
        },
        {
            "disposes a gate a public member hands out",
            "sealed class P : IDisposable { public AutoResetEvent Gate { get; } = new(false); "
            + "public void Dispose() { Gate?.Dispose(); } } "
            + "sealed class User { void Use(P p) => p.Gate.WaitOne(); }",
            "3a"
        },
        {
            "disposes through a cast",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _gate = new(false); public void Park() => _gate.Wait(); "
            + "public void Dispose() { _gate.Set(); ((IDisposable)_gate).Dispose(); } }",
            "3a"
        },
        {
            "disposes a kernel event",
            "sealed class P : IDisposable { private readonly EventWaitHandle _gate = new(false, EventResetMode.ManualReset); "
            + "public void Park() => _gate.WaitOne(); public void Dispose() { _gate.Set(); _gate.Dispose(); } }",
            "3a"
        },
        {
            "disposes through a downcast",
            "sealed class P : IDisposable { private readonly object _gate = new ManualResetEventSlim(false); "
            + "public void Park() => ((ManualResetEventSlim)_gate).Wait(); "
            + "public void Dispose() { ((ManualResetEventSlim)_gate).Dispose(); } }",
            "3a"
        },
        {
            "disposes the gates of a list it only adds to",
            "sealed class P : IDisposable { private readonly List<ManualResetEventSlim> _gates = []; "
            + "public Action Park() { var gate = new ManualResetEventSlim(false); _gates.Add(gate); return () => gate.Wait(); } "
            + "public void Dispose() { foreach (ManualResetEventSlim gate in _gates) { gate.Dispose(); } } }",
            "3a"
        },
        {
            "disposes a gate kept in a field after its hook took the local",
            "sealed class P : IDisposable { private ManualResetEventSlim? _gate; "
            + "public Action Park() { var gate = new ManualResetEventSlim(false); _gate = gate; return () => gate.Wait(); } "
            + "public void Dispose() { _gate?.Dispose(); } }",
            "3a"
        },
        {
            "a second release after the drain",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _first = new(false); "
            + "private readonly ManualResetEventSlim _second = new(false); private readonly VaultSession _session; "
            + "public P(VaultSession session) { _session = session; } public Task Work = Task.CompletedTask; "
            + "public void Dispose() { _first.Set(); PumpedDispatcher.PumpUntilDrained(Work); _second.Set(); _session.Dispose(); } }",
            "3b"
        },
        {
            "a second session after a release the first drain did not cover",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _first = new(false); "
            + "private readonly ManualResetEventSlim _second = new(false); private readonly VaultSession _a; private readonly VaultSession _b; "
            + "public P(VaultSession a, VaultSession b) { _a = a; _b = b; } public Task Work = Task.CompletedTask; "
            + "public void Dispose() { _first.Set(); PumpedDispatcher.PumpUntilDrained(Work); _a.Dispose(); _second.Set(); _b.Dispose(); } }",
            "3b"
        },
        {
            "a second session inside a nested fixture, after an undrained release",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _first = new(false); "
            + "private readonly ManualResetEventSlim _second = new(false); private readonly VaultSession _a; private readonly Inner _inner; "
            + "public P(VaultSession a, VaultSession b) { _a = a; _inner = new Inner(b); } public Task Work = Task.CompletedTask; "
            + "public void Dispose() { _first.Set(); PumpedDispatcher.PumpUntilDrained(Work); _a.Dispose(); _second.Set(); _inner.Dispose(); } "
            + "private sealed class Inner(VaultSession session) : IDisposable { public void Dispose() => session.Dispose(); } }",
            "3b"
        },
        {
            "two sessions after one drained release",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); private readonly VaultSession _a; private readonly VaultSession _b; "
            + "public P(VaultSession a, VaultSession b) { _a = a; _b = b; } public Task Work = Task.CompletedTask; "
            + "public void Dispose() { _release.Set(); PumpedDispatcher.PumpUntilDrained(Work); _a.Dispose(); _b.Dispose(); } }",
            "clean"
        },
        {
            "a session disposed through a cast",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); private readonly VaultSession _session; "
            + "public P(VaultSession session) { _session = session; } public void Dispose() { _release.Set(); ((IDisposable)_session).Dispose(); } }",
            "3b"
        },
        {
            "sets a gate, then disposes a session",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); private readonly VaultSession _session; "
            + "public P(VaultSession session) { _session = session; } public void Dispose() { _release.Set(); _session.Dispose(); } }",
            "3b"
        },
        {
            "the drain after the session",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); private readonly VaultSession _session; "
            + "public P(VaultSession session) { _session = session; } public Task Work = Task.CompletedTask; "
            + "public void Dispose() { _release.Set(); _session.Dispose(); PumpedDispatcher.PumpUntilDrained(Work); } }",
            "3b"
        },
        {
            "only PumpedDispatcher.Drain() between",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); private readonly VaultSession _session; "
            + "public P(VaultSession session) { _session = session; } "
            + "public void Dispose() { _release.Set(); PumpedDispatcher.Drain(); _session?.Dispose(); } }",
            "3b"
        },
        {
            "the session inside a nested fixture",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); private readonly Inner _inner; "
            + "public P(VaultSession session) { _inner = new Inner(session); } public void Dispose() { _release.Set(); _inner.Dispose(); } "
            + "private sealed class Inner(VaultSession session) : IDisposable { public void Dispose() => session.Dispose(); } }",
            "3b"
        },
        {
            "a completion source released, then a session",
            "sealed class P : IDisposable { private readonly TaskCompletionSource _release = new(); private readonly VaultSession _session; "
            + "public P(VaultSession session) { _session = session; } public void Dispose() { _ = _release.TrySetResult(); _session.Dispose(); } }",
            "3b"
        },
        {
            "held work released, then a session",
            "sealed class P : IDisposable { private readonly HeldWork _held; private readonly VaultSession _session; "
            + "public P(VaultSession session, HeldWork held) { _session = session; _held = held; } "
            + "public void Dispose() { _held.Release(); _session.Dispose(); } }",
            "3b"
        },
        {
            "a park's own Dispose releases, then a session",
            "sealed class P : IDisposable { private readonly Park _park = new(); private readonly VaultSession _session; "
            + "public P(VaultSession session) { _session = session; } public void Dispose() { _park.Dispose(); _session.Dispose(); } "
            + "private sealed class Park : IDisposable { private readonly ManualResetEventSlim _release = new(false); public void Dispose() => _release.Set(); } }",
            "3b"
        },
        {
            "released through a helper, the session through another, a lifecycle",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); private readonly VaultLifecycleViewModel _lifecycle; "
            + "public P(VaultLifecycleViewModel lifecycle) { _lifecycle = lifecycle; } void Release() => _release.Set(); void Close() => _lifecycle.Dispose(); "
            + "public void Dispose() { Release(); Close(); } }",
            "3b"
        },
        {
            "Dispose() => _release.Set()",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); "
            + "public void Hook() => _release.Wait(); public void Dispose() => _release.Set(); }",
            "clean"
        },
        {
            "a TaskCompletionSource release",
            "sealed class P : IDisposable { private readonly TaskCompletionSource _released = new(); "
            + "public void Hook() => _released.Task.Wait(); public void Dispose() => _released.TrySetResult(); }",
            "clean"
        },
        {
            "release, PumpUntilDrained, session",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); private readonly VaultSession _session; "
            + "public P(VaultSession session) { _session = session; } public Task Work = Task.CompletedTask; "
            + "public void Dispose() { _release.Set(); PumpedDispatcher.PumpUntilDrained(Work); _session.Dispose(); } }",
            "clean"
        },
        {
            "release, the witness's drain, session",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _release = new(false); private readonly VaultSession _session; "
            + "private readonly TeardownWitness _teardown = new(); public P(VaultSession session) { _session = session; } "
            + "public void Dispose() { _release.Set(); _teardown.DrainBeforeTheSessionGoes(() => Task.CompletedTask); _session.Dispose(); _teardown.SessionGone(); } }",
            "clean"
        },
        {
            "a session with no release",
            "sealed class P : IDisposable { private readonly VaultSession _session; "
            + "public P(VaultSession session) { _session = session; } public void Dispose() { _session.Dispose(); } }",
            "clean"
        },
        {
            "a using event in a fact body",
            "sealed class P { public void AFact() { using var reached = new ManualResetEventSlim(false); reached.Set(); "
            + "Assert.True(reached.Wait(TimeSpan.FromSeconds(1))); } }",
            "clean"
        },
        {
            "a gate nobody sets or waits on",
            "sealed class P : IDisposable { private readonly ManualResetEventSlim _unused = new(false); "
            + "public void Dispose() { _unused.Dispose(); } }",
            "clean"
        },
    };

    /// <summary>Rule 3a: every <c>Dispose</c> or <c>DisposeAsync</c> that
    /// disposes a gate its type sets, releases or waits on.</summary>
    internal static IReadOnlyList<Violation> GatesDisposedInTeardown(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf)
    {
        var teardowns = new Teardowns(compilation);
        List<Violation> found = [];
        foreach ((INamedTypeSymbol type, MethodDeclarationSyntax method) in teardowns.DisposeMethods(sources))
        {
            foreach (Step step in teardowns.StepsOf(method).Where(step => step.Kind == StepKind.GateDispose))
            {
                if (teardowns.TypeUses(type, step.Gate!))
                {
                    found.Add(new Violation(
                        fileOf(method.SyntaxTree),
                        type.Name,
                        LineOf(step.Site),
                        $"{method.Identifier.ValueText} disposes {step.Text}, a gate the type sets, releases or waits on"));
                }
            }
        }
        return found;
    }

    /// <summary>Rule 3b: every <c>Dispose</c> or <c>DisposeAsync</c> that
    /// releases a gate and later tears a session down with no drain between
    /// the last release before that teardown and the teardown itself. Every
    /// teardown in the method is checked, each against the release nearest
    /// before it.</summary>
    internal static IReadOnlyList<Violation> ReleasesWithNoDrainBeforeTheSession(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf)
    {
        var teardowns = new Teardowns(compilation);
        List<Violation> found = [];
        foreach ((INamedTypeSymbol type, MethodDeclarationSyntax method) in teardowns.DisposeMethods(sources))
        {
            IReadOnlyList<Step> steps = teardowns.StepsOf(method);
            // Every release wants a drain after it and before the next
            // session that goes: walking in order, a release clears the
            // drain, a drain sets it, and a teardown asks for it.
            int released = -1;
            bool drained = false;
            for (int index = 0; index < steps.Count; index++)
            {
                switch (steps[index].Kind)
                {
                    case StepKind.Release:
                        released = index;
                        drained = false;
                        break;
                    case StepKind.Drain:
                        drained = true;
                        break;
                    case StepKind.Teardown when released >= 0 && !drained:
                        found.Add(new Violation(
                            fileOf(method.SyntaxTree),
                            type.Name,
                            LineOf(steps[index].Site),
                            $"{method.Identifier.ValueText} releases {steps[released].Text} (line {LineOf(steps[released].Site)}) "
                            + $"and then tears the session down through {steps[index].Text}, with no drain between the two"));
                        break;
                }
            }
        }
        return found;
    }

    private static int LineOf(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private enum StepKind
    {
        /// <summary>A gate is set or released, a completion source is
        /// completed, or held work is let go.</summary>
        Release,

        /// <summary>A gate is disposed.</summary>
        GateDispose,

        /// <summary>A session, or a type that owns one, is disposed.</summary>
        Teardown,

        /// <summary>A call that waits for work on the pool.</summary>
        Drain,
    }

    /// <summary>One thing a teardown does, where the teardown's own source
    /// does it (the call site, for a step made inside a helper).</summary>
    private sealed record Step(StepKind Kind, int Position, SyntaxNode Site, string Text, Identity? Gate = null);

    /// <summary>Which gate an expression is, as far as binding can say: the
    /// members, locals and parameters it can come from, or unknown.</summary>
    private sealed class Identity
    {
        public HashSet<ISymbol> Symbols { get; } = new(SymbolEqualityComparer.Default);

        public bool Unknown { get; set; }

        public void Add(Identity other)
        {
            Symbols.UnionWith(other.Symbols);
            Unknown |= other.Unknown;
        }

        public bool Meets(Identity other) =>
            Unknown || other.Unknown || Symbols.Overlaps(other.Symbols);
    }

    /// <summary>What the teardowns of one compilation do, bound.</summary>
    private sealed class Teardowns(CSharpCompilation compilation)
    {
        private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];
        private readonly Dictionary<INamedTypeSymbol, (bool Releases, bool TearsDown)> _summaries =
            new(SymbolEqualityComparer.Default);
        private readonly HashSet<INamedTypeSymbol> _summarizing = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<INamedTypeSymbol, List<Identity>> _uses = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<INamedTypeSymbol, List<Identity>> _handedOn = new(SymbolEqualityComparer.Default);

        private SemanticModel ModelOf(SyntaxNode node)
        {
            if (!_models.TryGetValue(node.SyntaxTree, out SemanticModel? model))
            {
                model = ShellCompilation.ModelOf(compilation, node.SyntaxTree);
                _models[node.SyntaxTree] = model;
            }
            return model;
        }

        /// <summary>Every method named <c>Dispose</c> or <c>DisposeAsync</c>
        /// with a body, and the type it belongs to.</summary>
        public IEnumerable<(INamedTypeSymbol Type, MethodDeclarationSyntax Method)> DisposeMethods(
            IEnumerable<SyntaxTree> sources)
        {
            foreach (SyntaxTree tree in sources)
            {
                foreach (MethodDeclarationSyntax method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
                {
                    if (IsDisposeName(method.Identifier.ValueText)
                        && BodyOf(method) is not null
                        && ModelOf(method).GetDeclaredSymbol(method) is { ContainingType: { } type })
                    {
                        yield return (type, method);
                    }
                }
            }
        }

        private static bool IsDisposeName(string name) => name is "Dispose" or "DisposeAsync";

        private static SyntaxNode? BodyOf(SyntaxNode method) => method switch
        {
            BaseMethodDeclarationSyntax declared => (SyntaxNode?)declared.Body ?? declared.ExpressionBody,
            LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody,
            _ => null,
        };

        /// <summary>The steps of one teardown, in source order, with what a
        /// test method it calls does put where the teardown calls it (one
        /// level; a local function of the teardown is part of it).</summary>
        public IReadOnlyList<Step> StepsOf(MethodDeclarationSyntax method)
        {
            List<Step> steps = [];
            if (BodyOf(method) is { } body)
            {
                Collect(body, site: null, position: null, levels: 1, [method], steps);
            }
            return [.. steps
                .Select((step, index) => (step, index))
                .OrderBy(pair => pair.step.Position)
                .ThenBy(pair => pair.index)
                .Select(pair => pair.step)];
        }

        private void Collect(
            SyntaxNode body,
            SyntaxNode? site,
            int? position,
            int levels,
            HashSet<SyntaxNode> entered,
            List<Step> steps)
        {
            SemanticModel model = ModelOf(body);
            foreach (SyntaxNode node in body.DescendantNodesAndSelf(inner => inner is not LocalFunctionStatementSyntax))
            {
                switch (node)
                {
                    case InvocationExpressionSyntax invocation:
                        Classify(invocation, invocation.Expression);
                        break;
                    // A method group handed on (CleanUp(gate.Dispose),
                    // CleanUp(Release)) does what its call would.
                    case MemberAccessExpressionSyntax { Parent: not InvocationExpressionSyntax } group
                        when !IsInsideNameof(group) && model.GetSymbolInfo(group).Symbol is IMethodSymbol:
                        Classify(group, group);
                        break;
                    case IdentifierNameSyntax { Parent: not MemberAccessExpressionSyntax and not MemberBindingExpressionSyntax and not InvocationExpressionSyntax } name
                        when !IsInsideNameof(name) && model.GetSymbolInfo(name).Symbol is IMethodSymbol:
                        Classify(name, name);
                        break;
                    case UsingStatementSyntax used:
                        if (used.Expression is { } resource)
                        {
                            Disposed(used, used.Span.End, resource, TypeReachedOn(resource, model), null, "using " + resource);
                        }
                        foreach (VariableDeclaratorSyntax variable in used.Declaration?.Variables ?? [])
                        {
                            if (variable.Initializer?.Value is { } value
                                && model.GetDeclaredSymbol(variable) is ILocalSymbol local)
                            {
                                Disposed(used, used.Span.End, value, local.Type, local, "using " + variable.Identifier.ValueText);
                            }
                        }
                        break;
                    case LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 } declared:
                        foreach (VariableDeclaratorSyntax variable in declared.Declaration.Variables)
                        {
                            if (variable.Initializer?.Value is { } value
                                && model.GetDeclaredSymbol(variable) is ILocalSymbol local)
                            {
                                int end = declared.Parent?.Span.End ?? declared.Span.End;
                                Disposed(declared, end, value, local.Type, local, "using " + variable.Identifier.ValueText);
                            }
                        }
                        break;
                }
            }

            void Add(StepKind kind, SyntaxNode at, int? natural, string text, Identity? gate = null) =>
                steps.Add(new Step(kind, position ?? natural ?? at.SpanStart, site ?? at, text, gate));

            void Disposed(SyntaxNode at, int? natural, ExpressionSyntax target, ITypeSymbol? type, ILocalSymbol? local, string text)
            {
                if (IsGate(type))
                {
                    Identity identity = IdentityOf(target, ModelOf(target), 0);
                    if (local is not null)
                    {
                        _ = identity.Symbols.Add(local);
                    }
                    Add(StepKind.GateDispose, at, natural, target.ToString(), identity);
                }
                else if (IsSession(type))
                {
                    Add(StepKind.Teardown, at, natural, text);
                }
                else if (type is INamedTypeSymbol named && SummaryOf(named) is var summary)
                {
                    if (summary.TearsDown)
                    {
                        Add(StepKind.Teardown, at, natural, text);
                    }
                    else if (summary.Releases)
                    {
                        Add(StepKind.Release, at, natural, text);
                    }
                }
            }

            void Classify(SyntaxNode at, ExpressionSyntax callee)
            {
                ISymbol? bound = model.GetSymbolInfo(at).Symbol ?? model.GetSymbolInfo(at).CandidateSymbols.FirstOrDefault();
                var symbol = bound as IMethodSymbol;
                string? name = symbol?.Name ?? callee switch
                {
                    MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                    MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
                    IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                    _ => null,
                };
                if (name is null)
                {
                    return;
                }
                ExpressionSyntax? receiver = ReceiverOf(callee);
                ITypeSymbol? type = receiver is not null
                    ? TypeReachedOn(receiver, model)
                    : symbol is { IsStatic: false } ? symbol.ContainingType : null;
                string text = string.Join(' ', at.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (text.Length > 80)
                {
                    text = text[..80] + "...";
                }

                if (Drains.Contains(name))
                {
                    Add(StepKind.Drain, at, null, text);
                }
                if (IsDisposeName(name) && receiver is not null)
                {
                    // Another object's Dispose stands for what it does as a
                    // whole; its own teardown is judged where it is declared.
                    Disposed(at, null, receiver, type, null, text);
                    return;
                }
                if (IsRelease(name, type))
                {
                    Add(StepKind.Release, at, null, text);
                }

                // What a test method does stands where it is called: one
                // level, and a local function of the teardown is part of it.
                if (symbol is null || symbol.DeclaringSyntaxReferences.IsDefaultOrEmpty)
                {
                    return;
                }
                bool isLocal = symbol.MethodKind == MethodKind.LocalFunction;
                if (!isLocal && levels == 0)
                {
                    return;
                }
                foreach (SyntaxReference reference in symbol.DeclaringSyntaxReferences)
                {
                    SyntaxNode declaration = reference.GetSyntax();
                    if (BodyOf(declaration) is { } inner && entered.Add(declaration))
                    {
                        Collect(inner, site ?? at, position ?? at.SpanStart, isLocal ? levels : levels - 1, entered, steps);
                        _ = entered.Remove(declaration);
                    }
                }
            }
        }

        /// <summary>What an expression is, for a call made on it: the type it
        /// is written as when that names a gate, a session or a test type,
        /// and otherwise the type under its casts. So
        /// <c>((IDisposable)gate)</c> is the gate, and so is
        /// <c>((ManualResetEventSlim)handle)</c>.</summary>
        private static ITypeSymbol? TypeReachedOn(ExpressionSyntax written, SemanticModel model)
        {
            ITypeSymbol? stated = model.GetTypeInfo(written).Type;
            if (SaysWhatItIs(stated))
            {
                return stated;
            }
            ITypeSymbol? under = model.GetTypeInfo(Uncast(written)).Type;
            return SaysWhatItIs(under) ? under : stated;
        }

        private static bool SaysWhatItIs(ITypeSymbol? type) =>
            IsGate(type) || IsSession(type) || type is INamedTypeSymbol { DeclaringSyntaxReferences.IsDefaultOrEmpty: false };

        /// <summary>The expression under parentheses, casts, <c>as</c> and
        /// the null-forgiving mark.</summary>
        private static ExpressionSyntax Uncast(ExpressionSyntax expression)
        {
            while (true)
            {
                switch (expression)
                {
                    case ParenthesizedExpressionSyntax parenthesized:
                        expression = parenthesized.Expression;
                        continue;
                    case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } forgiven:
                        expression = forgiven.Operand;
                        continue;
                    case CastExpressionSyntax cast:
                        expression = cast.Expression;
                        continue;
                    case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression } converted:
                        expression = converted.Left;
                        continue;
                    default:
                        return expression;
                }
            }
        }

        private static bool IsInsideNameof(SyntaxNode node) => node.Ancestors()
            .OfType<InvocationExpressionSyntax>()
            .Any(call => call.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" });

        /// <summary>The expression a member is reached on: <c>a</c> in
        /// <c>a.B</c> and in <c>a?.B</c>; nothing for a bare name.</summary>
        private static ExpressionSyntax? ReceiverOf(ExpressionSyntax callee) => callee switch
        {
            MemberAccessExpressionSyntax access => access.Expression,
            MemberBindingExpressionSyntax binding => binding.Ancestors()
                .OfType<ConditionalAccessExpressionSyntax>()
                .FirstOrDefault(conditional => conditional.WhenNotNull.Span.Contains(binding.Span))?.Expression,
            _ => null,
        };

        private static bool Inherits(ITypeSymbol? type, Func<INamedTypeSymbol, bool> test)
        {
            for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
            {
                if (current is INamedTypeSymbol named && test(named))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsGate(ITypeSymbol? type) => Inherits(
            type,
            named => GateTypes.Contains(named.Name) && named.ContainingNamespace?.ToDisplayString() == "System.Threading");

        private static bool IsSession(ITypeSymbol? type) => Inherits(type, named => SessionTypes.Contains(named.Name));

        private static bool IsRelease(string name, ITypeSymbol? type) =>
            (GateReleases.Contains(name) && IsGate(type))
            || (CompletionReleases.Contains(name) && Inherits(type, named => named.Name == "TaskCompletionSource"))
            || (name == "Release" && Inherits(type, named => named.Name == "HeldWork"));

        /// <summary>What disposing a test type does, by its own
        /// <c>Dispose</c>: lets held work go, tears a session down.</summary>
        private (bool Releases, bool TearsDown) SummaryOf(INamedTypeSymbol type)
        {
            type = type.OriginalDefinition;
            if (_summaries.TryGetValue(type, out (bool Releases, bool TearsDown) known))
            {
                return known;
            }
            if (!_summarizing.Add(type))
            {
                return (false, false);
            }
            bool releases = false;
            bool tearsDown = false;
            for (INamedTypeSymbol? declaring = type; declaring is not null; declaring = declaring.BaseType?.OriginalDefinition)
            {
                foreach (ISymbol member in declaring.GetMembers())
                {
                    if (member is not IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation } method)
                    {
                        continue;
                    }
                    foreach (SyntaxReference reference in method.DeclaringSyntaxReferences)
                    {
                        if (reference.GetSyntax() is MethodDeclarationSyntax declared && IsDisposeName(declared.Identifier.ValueText))
                        {
                            IReadOnlyList<Step> steps = StepsOf(declared);
                            releases |= steps.Any(step => step.Kind == StepKind.Release);
                            tearsDown |= steps.Any(step => step.Kind == StepKind.Teardown);
                        }
                    }
                }
            }
            _ = _summarizing.Remove(type);
            _summaries[type] = (releases, tearsDown);
            return (releases, tearsDown);
        }

        /// <summary>Whether <paramref name="type"/> (with the test class
        /// around it, whose facts use the fixture) sets, releases or waits
        /// on <paramref name="gate"/>, or hands it to code that can.</summary>
        public bool TypeUses(INamedTypeSymbol type, Identity gate)
        {
            // A gate a member hands out is set or waited on by whoever takes it.
            if (gate.Symbols.Any(symbol =>
                symbol is IFieldSymbol or IPropertySymbol && symbol.DeclaredAccessibility != Microsoft.CodeAnalysis.Accessibility.Private))
            {
                return true;
            }
            INamedTypeSymbol outermost = type;
            while (outermost.ContainingType is { } containing)
            {
                outermost = containing;
            }
            if (!_uses.TryGetValue(outermost, out List<Identity>? uses))
            {
                uses = [.. UsesIn(outermost, handedOn: false)];
                _uses[outermost] = uses;
            }
            if (!_handedOn.TryGetValue(type, out List<Identity>? handedOn))
            {
                handedOn = [.. UsesIn(type, handedOn: true)];
                _handedOn[type] = handedOn;
            }
            return uses.Any(gate.Meets) || handedOn.Any(gate.Meets);
        }

        /// <summary>The gates the declarations of <paramref name="type"/> set,
        /// release or wait on; or, with <paramref name="handedOn"/>, the
        /// gates they hand to other code (an argument, a seam's property),
        /// which can then wait on them.</summary>
        private IEnumerable<Identity> UsesIn(INamedTypeSymbol type, bool handedOn)
        {
            foreach (SyntaxReference reference in type.DeclaringSyntaxReferences)
            {
                SyntaxNode declaration = reference.GetSyntax();
                SemanticModel model = ModelOf(declaration);
                foreach (SyntaxNode node in declaration.DescendantNodes())
                {
                    switch (node)
                    {
                        // gate.Set(), gate.Wait(...), gate.Set as a method group.
                        case MemberAccessExpressionSyntax access
                            when !handedOn
                                && GateUses.Contains(access.Name.Identifier.ValueText)
                                && IsGate(TypeReachedOn(access.Expression, model)):
                            yield return IdentityOf(access.Expression, model, 0);
                            break;
                        case MemberBindingExpressionSyntax binding
                            when !handedOn
                                && GateUses.Contains(binding.Name.Identifier.ValueText)
                                && ReceiverOf(binding) is { } receiver
                                && IsGate(TypeReachedOn(receiver, model)):
                            yield return IdentityOf(receiver, model, 0);
                            break;
                        case ArgumentSyntax { Expression: { } passed } argument
                            when handedOn && IsGate(TypeReachedOn(passed, model)):
                            {
                                Identity handed = IdentityOf(passed, model, 0);
                                // A gate put into a collection (_gates.Add(gate))
                                // is one of that collection's elements from
                                // then on.
                                if (argument.Parent?.Parent is InvocationExpressionSyntax into
                                    && ReceiverOf(into.Expression) is { } holder
                                    && !IsGate(TypeReachedOn(holder, model)))
                                {
                                    handed.Add(IdentityOf(holder, model, 0));
                                }
                                yield return handed;
                                break;
                            }
                        // A gate a member answers (a getter, a method's
                        // return, a yield) or puts in a new collection goes
                        // to whoever asks.
                        case ReturnStatementSyntax { Expression: { } returned }
                            when handedOn && IsGate(TypeReachedOn(returned, model)):
                            yield return IdentityOf(returned, model, 0);
                            break;
                        case YieldStatementSyntax { Expression: { } yielded }
                            when handedOn && IsGate(TypeReachedOn(yielded, model)):
                            yield return IdentityOf(yielded, model, 0);
                            break;
                        case ArrowExpressionClauseSyntax { Expression: { } answered }
                            when handedOn && IsGate(TypeReachedOn(answered, model)):
                            yield return IdentityOf(answered, model, 0);
                            break;
                        case ExpressionSyntax { Parent: InitializerExpressionSyntax or ExpressionElementSyntax } element
                            when handedOn && IsGate(TypeReachedOn(element, model)):
                            yield return IdentityOf(element, model, 0);
                            break;
                        case AssignmentExpressionSyntax { Right: { } assigned } assignment
                            when handedOn
                                && IsGate(TypeReachedOn(assigned, model))
                                && model.GetSymbolInfo(assignment.Left).Symbol is not ILocalSymbol:
                            {
                                // A gate kept in a member is that member from
                                // then on.
                                Identity kept = IdentityOf(assigned, model, 0);
                                kept.Add(IdentityOf(assignment.Left, model, 0));
                                yield return kept;
                                break;
                            }
                    }
                }
            }
        }

        /// <summary>Which gate <paramref name="expression"/> is: a member,
        /// an element of a member collection, or a local followed back to
        /// where it came from. Anything binding cannot follow is unknown,
        /// which meets every gate.</summary>
        private Identity IdentityOf(ExpressionSyntax expression, SemanticModel model, int depth)
        {
            var identity = new Identity();
            if (depth > 6)
            {
                identity.Unknown = true;
                return identity;
            }
            expression = Uncast(expression);

            switch (expression)
            {
                case BaseObjectCreationExpressionSyntax:
                case LiteralExpressionSyntax:
                case DefaultExpressionSyntax:
                    return identity;
                case ConditionalExpressionSyntax conditional:
                    identity.Add(IdentityOf(conditional.WhenTrue, model, depth + 1));
                    identity.Add(IdentityOf(conditional.WhenFalse, model, depth + 1));
                    return identity;
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } coalesce:
                    identity.Add(IdentityOf(coalesce.Left, model, depth + 1));
                    identity.Add(IdentityOf(coalesce.Right, model, depth + 1));
                    return identity;
                case AssignmentExpressionSyntax assignment:
                    return IdentityOf(assignment.Right, model, depth + 1);
                case ElementAccessExpressionSyntax element:
                    return IdentityOf(element.Expression, model, depth + 1);
                case ConditionalAccessExpressionSyntax conditionalAccess:
                    // a?.B and a?[i] are reached on a.
                    if (conditionalAccess.WhenNotNull is MemberBindingExpressionSyntax member
                        && model.GetSymbolInfo(member).Symbol is IFieldSymbol or IPropertySymbol)
                    {
                        _ = identity.Symbols.Add(model.GetSymbolInfo(member).Symbol!);
                        return identity;
                    }
                    return IdentityOf(conditionalAccess.Expression, model, depth + 1);
                case InvocationExpressionSyntax invocation:
                    return IdentityOfCall(invocation, model, depth);
            }

            switch (model.GetSymbolInfo(expression).Symbol)
            {
                case IFieldSymbol field:
                    _ = identity.Symbols.Add(field);
                    return identity;
                case IPropertySymbol property:
                    _ = identity.Symbols.Add(property);
                    foreach (ExpressionSyntax returned in ReturnsOf(property))
                    {
                        identity.Add(IdentityOf(returned, ModelOf(returned), depth + 1));
                    }
                    return identity;
                case ILocalSymbol local:
                    _ = identity.Symbols.Add(local);
                    identity.Unknown |= !FollowsItsSource(local);
                    foreach (ExpressionSyntax source in SourcesOf(local))
                    {
                        identity.Add(IdentityOf(source, ModelOf(source), depth + 1));
                    }
                    return identity;
                case IParameterSymbol parameter:
                    // A lambda's parameter over a collection of gates is one of
                    // its elements; any other parameter is whatever the caller
                    // passed.
                    if (parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction }
                        && parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is { } declared
                        && declared.Ancestors().OfType<AnonymousFunctionExpressionSyntax>().FirstOrDefault() is { Parent: ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax over } }
                        && ReceiverOf(over.Expression) is { } collection)
                    {
                        return IdentityOf(collection, model, depth + 1);
                    }
                    identity.Unknown = true;
                    return identity;
                default:
                    identity.Unknown = true;
                    return identity;
            }
        }

        private Identity IdentityOfCall(InvocationExpressionSyntax invocation, SemanticModel model, int depth)
        {
            var identity = new Identity();
            if (model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { DeclaringSyntaxReferences.IsDefaultOrEmpty: false } method)
            {
                // A test method that answers a gate: whatever it returns.
                bool any = false;
                foreach (SyntaxReference reference in method.DeclaringSyntaxReferences)
                {
                    SyntaxNode declaration = reference.GetSyntax();
                    foreach (ExpressionSyntax returned in ReturnsIn(BodyOf(declaration)))
                    {
                        any = true;
                        identity.Add(IdentityOf(returned, ModelOf(returned), depth + 1));
                    }
                }
                identity.Unknown |= !any;
                return identity;
            }
            // An element taken from a collection of gates (First, a query).
            if (ReceiverOf(invocation.Expression) is { } receiver && !IsGate(model.GetTypeInfo(receiver).Type))
            {
                return IdentityOf(receiver, model, depth + 1);
            }
            identity.Unknown = true;
            return identity;
        }

        private static IEnumerable<ExpressionSyntax> ReturnsIn(SyntaxNode? body)
        {
            switch (body)
            {
                case ArrowExpressionClauseSyntax arrow:
                    yield return arrow.Expression;
                    break;
                case null:
                    break;
                default:
                    foreach (ReturnStatementSyntax returned in body
                        .DescendantNodes(inner => inner is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax))
                        .OfType<ReturnStatementSyntax>())
                    {
                        if (returned.Expression is { } expression)
                        {
                            yield return expression;
                        }
                    }
                    break;
            }
        }

        private static IEnumerable<ExpressionSyntax> ReturnsOf(IPropertySymbol property)
        {
            foreach (SyntaxReference reference in property.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax() is not PropertyDeclarationSyntax declared)
                {
                    continue;
                }
                if (declared.ExpressionBody is { } arrow)
                {
                    yield return arrow.Expression;
                }
                foreach (AccessorDeclarationSyntax getter in declared.AccessorList?.Accessors
                    .Where(accessor => accessor.Keyword.ValueText == "get") ?? [])
                {
                    foreach (ExpressionSyntax returned in ReturnsIn((SyntaxNode?)getter.ExpressionBody ?? getter.Body))
                    {
                        yield return returned;
                    }
                }
            }
        }

        /// <summary>Whether <see cref="SourcesOf"/> names where the local's
        /// first value comes from. A deconstruction, an <c>out</c> variable
        /// or a switch pattern is not followed.</summary>
        private static bool FollowsItsSource(ILocalSymbol local) =>
            local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
            {
                VariableDeclaratorSyntax => true,
                ForEachStatementSyntax => true,
                SingleVariableDesignationSyntax designation =>
                    designation.Ancestors().OfType<IsPatternExpressionSyntax>().Any(),
                _ => false,
            };

        /// <summary>Where a local's value comes from: its initializer, the
        /// collection its loop walks, the expression its pattern matched,
        /// and every later assignment to it.</summary>
        private IEnumerable<ExpressionSyntax> SourcesOf(ILocalSymbol local)
        {
            if (local.DeclaringSyntaxReferences.Length == 0)
            {
                yield break;
            }
            SyntaxNode declaration = local.DeclaringSyntaxReferences[0].GetSyntax();
            switch (declaration)
            {
                case VariableDeclaratorSyntax { Initializer.Value: { } value }:
                    yield return value;
                    break;
                case ForEachStatementSyntax loop:
                    yield return loop.Expression;
                    break;
                case SingleVariableDesignationSyntax designation
                    when designation.Ancestors().OfType<IsPatternExpressionSyntax>().FirstOrDefault() is { } matched:
                    yield return matched.Expression;
                    break;
            }
            SyntaxNode? scope = declaration.Ancestors().FirstOrDefault(node =>
                node is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax or AccessorDeclarationSyntax);
            if (scope is null)
            {
                yield break;
            }
            SemanticModel model = ModelOf(scope);
            foreach (AssignmentExpressionSyntax assignment in scope.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(assignment.Left).Symbol, local))
                {
                    yield return assignment.Right;
                }
            }
        }
    }

    // ---- Rules 1 and 2: shared -------------------------------------------
    //
    // Rule 1 pins every fixed delay that stands before an assertion; rule 2
    // pins every elapsed-time ceiling a fact asserts. A busy runner turns
    // either red with the code right. Each rule keeps a list per project of
    // what stands today, by file, member, count and reason, so a new one
    // fails the lane and a fixed one must leave its list.
    //
    // A site's member is the method, local function, constructor or property
    // nearest around it, as StaThreadCensus names one. Two members of one
    // file with one name share a key, and their counts add.
    //
    // What a list keyed by member does not see: a site moved, lengthened or
    // swapped for another inside one member, and which of two rows of one
    // member a site belongs to. The count is all it holds.

    /// <summary>One place a clock rule names: the file (relative to its
    /// project's folder), the member, the line and the source there.</summary>
    internal sealed record ClockSite(string File, string Member, int Line, string Text)
    {
        public override string ToString() => $"{File}:{Line} ({Member}): {Text}";
    }

    /// <summary>The words a fixed delay may be kept under in either
    /// project.</summary>
    private static readonly string[] DelayReasons =
    [
        // Asserts that nothing more happens: no signal ends a wait for an
        // event that must not come.
        "late-arrival",
        // The delay is the scenario: it holds a body, a seam or a gap open.
        "deliberate-hold",
        // The fact must outlast a timeout or a debounce it tests.
        "timeout-under-test",
        // Two writes need different clock ticks.
        "distinct-timestamp",
        // A counted drain-and-yield loop.
        "quiesce",
        // A harness timer that is the feature.
        "watchdog",
    ];

    /// <summary>The gate's own word: a listener registered on the desktop
    /// settles before its queue is cleared, and no signal says it has. Too
    /// short a settle fails red, never green. The word "unswept", which held
    /// the gate's entries until plan 47 CB-7 weighed each, is no reason any
    /// more.</summary>
    private static readonly string[] GateOnlyReasons = ["registration", InputLanding];

    /// <summary>The gate's word for FlaUI's Wait.UntilInputIsProcessed after
    /// a key, a click, a focus or a pattern call, where the next step reads
    /// or sends what that input changes and nothing the gate watches says
    /// the app has taken it. Its entry names that next step after the colon,
    /// so each can later wait on what it reads. It holds input waits only:
    /// <see cref="InputLandingFaults"/> refuses an entry whose member stands
    /// fewer input waits as sites than its input-landing entries count.</summary>
    private const string InputLanding = "input-landing";

    /// <summary>Rule 2's own word: an elapsed ceiling kept because no seam
    /// observes what the call really waited. Its entry names the seam that
    /// would.</summary>
    private const string NoWaitWitness = "no-wait-witness";

    private static readonly HashSet<string> UnitDelayReasons = new(DelayReasons, StringComparer.Ordinal);
    private static readonly HashSet<string> GateDelayReasons = new([.. DelayReasons, .. GateOnlyReasons], StringComparer.Ordinal);
    private static readonly HashSet<string> UnitCeilingReasons = new([.. DelayReasons, NoWaitWitness], StringComparer.Ordinal);
    private static readonly HashSet<string> GateCeilingReasons = new([.. DelayReasons, NoWaitWitness], StringComparer.Ordinal);

    private static Func<SyntaxTree, string> FileIn(string project) =>
        tree => Path.GetRelativePath(Path.Combine(TestsRoot(), project), tree.FilePath).Replace('\\', '/');

    /// <summary>What stands between what a rule found and its pinned list.
    /// An entry is <c>(File, Member, Count, Reason)</c>; a reason is one word
    /// of <paramref name="words"/>, or that word, a colon and what it holds.
    /// Two entries may share a member when its sites stay for different
    /// reasons; their counts add.</summary>
    internal static IReadOnlyList<string> PinnedListFaults(
        IReadOnlyList<ClockSite> found,
        IReadOnlyList<(string File, string Member, int Count, string Reason)> pinned,
        IReadOnlySet<string> words)
    {
        List<string> faults = [];
        foreach ((string file, string member, int count, string reason) in pinned)
        {
            string word = reason.Split(':')[0].Trim();
            if (word.Length == 0)
            {
                faults.Add($"reason: {file} ({member}) gives none");
            }
            else if (!words.Contains(word))
            {
                faults.Add($"reason: {file} ({member}) says \"{word}\", which is not one of this list's words "
                    + $"({string.Join(", ", words.Order(StringComparer.Ordinal))})");
            }
            else if (word == NoWaitWitness && (!reason.Contains(':') || reason[(reason.IndexOf(':') + 1)..].Trim().Length == 0))
            {
                faults.Add($"reason: {file} ({member}) says {NoWaitWitness} and names no seam after it");
            }
            else if (word == InputLanding && (!reason.Contains(':') || reason[(reason.IndexOf(':') + 1)..].Trim().Length == 0))
            {
                faults.Add($"reason: {file} ({member}) says {InputLanding} and names no next step after it");
            }
            if (count < 1)
            {
                faults.Add($"count: {file} ({member}) holds {count}; an entry holds at least one");
            }
        }

        var allowed = pinned
            .GroupBy(entry => (entry.File, entry.Member))
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Count));
        var seen = found
            .GroupBy(site => (site.File, site.Member))
            .ToDictionary(group => group.Key, group => group.OrderBy(site => site.Line).ToArray());
        foreach (((string file, string member), ClockSite[] sites) in seen.OrderBy(pair => pair.Key))
        {
            int holds = allowed.GetValueOrDefault((file, member));
            if (sites.Length > holds)
            {
                faults.Add($"new: {file} ({member}) has {sites.Length} and the list holds {holds}:"
                    + string.Concat(sites.Select(site => $"\n    {site.File}:{site.Line}: {site.Text}")));
            }
        }
        foreach (((string file, string member), int holds) in allowed.OrderBy(pair => pair.Key))
        {
            int has = seen.TryGetValue((file, member), out ClockSite[]? sites) ? sites.Length : 0;
            if (has < holds)
            {
                faults.Add($"stale: {file} ({member}) has {has} and the list holds {holds}");
            }
        }
        return faults;
    }

    /// <summary>The input-landing entries of <paramref name="pinned"/> that
    /// hold more than FlaUI's input waits: per (file, member), the count of
    /// its input-landing entries against the input waits rule 1 reads there
    /// as sites, so a Thread.Sleep never stands under the word.</summary>
    internal static IReadOnlyList<string> InputLandingFaults(
        IReadOnlyList<DelayCall> sites,
        IReadOnlyList<(string File, string Member, int Count, string Reason)> pinned)
    {
        List<string> faults = [];
        var landing = pinned
            .Where(entry => entry.Reason.Split(':')[0].Trim() == InputLanding)
            .GroupBy(entry => (entry.File, entry.Member))
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Count));
        foreach (((string file, string member), int holds) in landing.OrderBy(pair => pair.Key))
        {
            int waits = sites.Count(call => call.Kind == DelayKind.InputWait && call.At.File == file && call.At.Member == member);
            if (waits < holds)
            {
                faults.Add($"kind: {file} ({member}) holds {holds} under {InputLanding} and stands {waits} input waits; "
                    + "the word holds Wait.UntilInputIsProcessed only");
            }
        }
        return faults;
    }

    /// <summary>The loop statements, lambdas and names both clock rules
    /// read the same way.</summary>
    private static class ClockSyntax
    {
        /// <summary>The name a call is made by: <c>Sleep</c> in
        /// <c>Thread.Sleep(...)</c>, <c>PumpFor</c> in <c>host?.PumpFor(...)</c>,
        /// <c>RunDispatcherFor</c> in <c>RunDispatcherFor(...)</c>.</summary>
        public static string? NameCalled(ExpressionSyntax callee) => Bare(callee) switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            SimpleNameSyntax name => name.Identifier.ValueText,
            _ => null,
        };

        /// <summary>Whether <paramref name="node"/> (a call, a member access
        /// or a creation) is a member of the named type. Bound where the
        /// compilation binds it; where it does not, the receiver's
        /// spelling.</summary>
        public static bool IsMemberOf(SyntaxNode node, SemanticModel model, string type, string inNamespace)
        {
            SymbolInfo info = model.GetSymbolInfo(node);
            if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is { } symbol)
            {
                return symbol.ContainingType is { } owner
                    && owner.Name == type
                    && owner.ContainingNamespace?.ToDisplayString() == inNamespace;
            }
            ExpressionSyntax? callee = node switch
            {
                InvocationExpressionSyntax call => call.Expression,
                ObjectCreationExpressionSyntax creation => creation.Type,
                ExpressionSyntax expression => expression,
                _ => null,
            };
            return callee switch
            {
                MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax qualified } => qualified.Name.Identifier.ValueText == type,
                MemberAccessExpressionSyntax { Expression: SimpleNameSyntax receiver } => receiver.Identifier.ValueText == type,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText == type,
                SimpleNameSyntax name => node is ObjectCreationExpressionSyntax && name.Identifier.ValueText == type,
                _ => false,
            };
        }

        public static string MemberOf(SyntaxNode node) =>
            node.Ancestors().FirstOrDefault(ancestor =>
                ancestor is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or PropertyDeclarationSyntax) switch
            {
                MethodDeclarationSyntax method => method.Identifier.ValueText,
                LocalFunctionStatementSyntax local => local.Identifier.ValueText,
                ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
                PropertyDeclarationSyntax property => property.Identifier.ValueText,
                _ => "<member>",
            };

        /// <summary>The function a node's statements run in: the nearest
        /// lambda, anonymous method, local function, method or accessor.</summary>
        public static SyntaxNode? FunctionAround(SyntaxNode node) => node.Ancestors().FirstOrDefault(IsFunction);

        internal static bool IsFunction(SyntaxNode node) =>
            node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax or AccessorDeclarationSyntax;

        /// <summary>Whether a loop that can end early stands between
        /// <paramref name="node"/> and the function it runs in.</summary>
        public static bool StandsInAPoll(SyntaxNode node, bool foreachIsAPoll = true)
        {
            foreach (SyntaxNode ancestor in node.Ancestors())
            {
                switch (ancestor)
                {
                    case WhileStatementSyntax or DoStatementSyntax:
                        return true;
                    case CommonForEachStatementSyntax when foreachIsAPoll:
                        return true;
                    case ForStatementSyntax loop when CanEndEarly(loop):
                        return true;
                    case var function when IsFunction(function):
                        return false;
                }
            }
            return false;
        }

        /// <summary>A <c>for</c> cannot end early when its condition is one
        /// comparison of its own loop variable and nothing in its body
        /// leaves it: no <c>break</c> of its own, and no <c>return</c>,
        /// <c>throw</c> or <c>goto</c> outside a nested function.</summary>
        private static bool CanEndEarly(ForStatementSyntax loop)
        {
            if (loop.Condition is null || Bare(loop.Condition) is not BinaryExpressionSyntax comparison
                || !(comparison.Kind() is SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression
                    or SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression
                    or SyntaxKind.NotEqualsExpression or SyntaxKind.EqualsExpression))
            {
                return true;
            }
            HashSet<string> own = [.. loop.Declaration?.Variables.Select(variable => variable.Identifier.ValueText) ?? []];
            own.UnionWith(loop.Initializers
                .OfType<AssignmentExpressionSyntax>()
                .Select(assignment => Bare(assignment.Left))
                .OfType<IdentifierNameSyntax>()
                .Select(name => name.Identifier.ValueText));
            bool readsItsOwn = new[] { comparison.Left, comparison.Right }
                .Any(side => Bare(side) is IdentifierNameSyntax name && own.Contains(name.Identifier.ValueText));
            if (!readsItsOwn)
            {
                return true;
            }
            return loop.Statement
                .DescendantNodesAndSelf(inner => inner is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .Any(inner => inner switch
                {
                    ReturnStatementSyntax or ThrowStatementSyntax or ThrowExpressionSyntax or GotoStatementSyntax => true,
                    BreakStatementSyntax leave => leave.Ancestors().First(around =>
                        around is SwitchStatementSyntax or WhileStatementSyntax or DoStatementSyntax
                            or CommonForEachStatementSyntax or ForStatementSyntax) == loop,
                    _ => false,
                });
        }

        /// <summary>The expression a lambda is handed on as: itself, under
        /// its parentheses and casts.</summary>
        public static ExpressionSyntax Outermost(ExpressionSyntax expression)
        {
            while (expression.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax or CheckedExpressionSyntax
                or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression }
                or ConditionalExpressionSyntax
                or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression })
            {
                expression = (ExpressionSyntax)expression.Parent;
            }
            return expression;
        }

        /// <summary>The expression under its parentheses, casts,
        /// <c>checked</c> and null-forgiving mark: what a rule matches the
        /// shape of, wherever it matches one.</summary>
        public static ExpressionSyntax Bare(ExpressionSyntax expression)
        {
            while (true)
            {
                switch (expression)
                {
                    case ParenthesizedExpressionSyntax parenthesized:
                        expression = parenthesized.Expression;
                        continue;
                    case CastExpressionSyntax cast:
                        expression = cast.Expression;
                        continue;
                    case CheckedExpressionSyntax @checked:
                        expression = @checked.Expression;
                        continue;
                    case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } forgiven:
                        expression = forgiven.Operand;
                        continue;
                    default:
                        return expression;
                }
            }
        }

        /// <summary>The argument a call binds to the named parameter,
        /// whatever its position; where the call does not bind, the first
        /// positional one.</summary>
        public static ExpressionSyntax? ArgumentFor(InvocationExpressionSyntax call, SemanticModel model, string parameter)
        {
            SeparatedSyntaxList<ArgumentSyntax> arguments = call.ArgumentList.Arguments;
            if (arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == parameter) is { } named)
            {
                return named.Expression;
            }
            SymbolInfo info = model.GetSymbolInfo(call);
            int position = (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol method
                ? Math.Max(0, method.Parameters.Select(declared => declared.Name).ToList().IndexOf(parameter))
                : 0;
            return position < arguments.Count && arguments[position].NameColon is null ? arguments[position].Expression : null;
        }

        /// <summary>Whether a node is a lambda handed to a call named
        /// SpinUntil, PumpUntil, RunUntil, WaitFor or WaitUntil: what a wait
        /// keeps asking, not what a fact asserts.</summary>
        public static bool IsAWaitCondition(SyntaxNode node) =>
            node is AnonymousFunctionExpressionSyntax lambda && IsHandedToAWait(Outermost(lambda));

        /// <summary>Whether an expression is an argument of a call named
        /// SpinUntil, PumpUntil, RunUntil, WaitFor or WaitUntil.</summary>
        public static bool IsHandedToAWait(ExpressionSyntax handed) =>
            TakenBy(handed) is InvocationExpressionSyntax wait
            && NameCalled(wait.Expression) is "SpinUntil" or "PumpUntil" or "RunUntil" or "WaitFor" or "WaitUntil";

        /// <summary>The call or creation an expression is a direct argument
        /// of, if it is one.</summary>
        public static ExpressionSyntax? TakenBy(ExpressionSyntax argument) =>
            argument.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: ExpressionSyntax taking } } ? taking : null;
    }

    /// <summary>The pinned-list comparison on planted lists: each way a list
    /// can be wrong is named, and an exact list is left alone.</summary>
    [Fact]
    public void ThePinnedListsAreExactAndGiveAReason()
    {
        ClockSite[] found =
        [
            new("A.cs", "Waits", 10, "Thread.Sleep(100);"),
            new("A.cs", "Waits", 14, "Thread.Sleep(100);"),
            new("B.cs", "Holds", 7, "host.PumpFor(span);"),
        ];
        (string File, string Member, int Count, string Reason) holds = ("B.cs", "Holds", 1, "deliberate-hold: the gap is the scenario");

        Assert.Empty(PinnedListFaults(found, [("A.cs", "Waits", 2, "late-arrival"), holds], UnitDelayReasons));
        Assert.Empty(PinnedListFaults(
            found, [("A.cs", "Waits", 1, "late-arrival"), ("A.cs", "Waits", 1, "quiesce"), holds], UnitDelayReasons));

        string over = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 1, "late-arrival"), holds], UnitDelayReasons));
        Assert.StartsWith("new: A.cs (Waits)", over);
        Assert.Contains("A.cs:14", over);

        string unlisted = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 2, "late-arrival")], UnitDelayReasons));
        Assert.StartsWith("new: B.cs (Holds)", unlisted);

        string under = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 3, "late-arrival"), holds], UnitDelayReasons));
        Assert.StartsWith("stale: A.cs (Waits)", under);

        string gone = Assert.Single(PinnedListFaults(
            found, [("A.cs", "Waits", 2, "late-arrival"), holds, ("C.cs", "Gone", 1, "quiesce")], UnitDelayReasons));
        Assert.StartsWith("stale: C.cs (Gone)", gone);

        string silent = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 2, " "), holds], UnitDelayReasons));
        Assert.StartsWith("reason: A.cs (Waits)", silent);

        string unknown = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 2, "flaky: it settles"), holds], UnitDelayReasons));
        Assert.StartsWith("reason: A.cs (Waits)", unknown);
        Assert.Contains("flaky", unknown);

        string gateOnly = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 2, "registration"), holds], UnitDelayReasons));
        Assert.StartsWith("reason: A.cs (Waits)", gateOnly);
        Assert.Empty(PinnedListFaults(found, [("A.cs", "Waits", 2, "registration"), holds], GateDelayReasons));

        string inputOnly = Assert.Single(PinnedListFaults(
            found, [("A.cs", "Waits", 2, InputLanding + ": the next key"), holds], UnitDelayReasons));
        Assert.StartsWith("reason: A.cs (Waits)", inputOnly);
        Assert.Empty(PinnedListFaults(found, [("A.cs", "Waits", 2, InputLanding + ": the next key"), holds], GateDelayReasons));

        string stepless = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 2, InputLanding), holds], GateDelayReasons));
        Assert.StartsWith("reason: A.cs (Waits)", stepless);
        Assert.Contains("next step", stepless);

        string blankStep = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 2, InputLanding + ": "), holds], GateDelayReasons));
        Assert.StartsWith("reason: A.cs (Waits)", blankStep);
        Assert.Contains("next step", blankStep);

        string unswept = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 2, "unswept"), holds], GateDelayReasons));
        Assert.StartsWith("reason: A.cs (Waits)", unswept);

        string otherRule = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 2, NoWaitWitness + ": a seam"), holds], UnitDelayReasons));
        Assert.StartsWith("reason: A.cs (Waits)", otherRule);
        Assert.Empty(PinnedListFaults(found, [("A.cs", "Waits", 2, NoWaitWitness + ": a seam"), holds], UnitCeilingReasons));

        string seamless = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 2, NoWaitWitness + ": "), holds], UnitCeilingReasons));
        Assert.StartsWith("reason: A.cs (Waits)", seamless);
        Assert.Contains("seam", seamless);

        string empty = Assert.Single(PinnedListFaults(found, [("A.cs", "Waits", 2, "late-arrival"), holds, ("A.cs", "Waits", 0, "quiesce")], UnitDelayReasons));
        Assert.StartsWith("count: A.cs (Waits)", empty);
    }

    /// <summary>Rules 1 and 2 on planted facts: each delay is read as the
    /// site, the poll, the wait condition or the hold it is, each ceiling is
    /// seen, and each right form is left alone.</summary>
    [Theory]
    [MemberData(nameof(PlantedClockFacts))]
    public void TheClockRulesSeeAPlantedFact(string form, string planted, string expected)
    {
        CSharpCompilation unit = Walk.Value.Single(project => project.Name == UnitProject).Compilation;
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            PlantedClockOpening + planted + "\n}\n",
            (CSharpParseOptions)unit.SyntaxTrees.First().Options,
            path: "Planted.cs");
        Assert.DoesNotContain(tree.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        CSharpCompilation compilation = unit.AddSyntaxTrees(tree);
        Diagnostic[] unbound = [.. compilation.GetSemanticModel(tree).GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        Assert.True(unbound.Length == 0, $"{form}: the planted source does not bind:\n" + string.Join("\n", unbound.Select(d => d.ToString())));

        IEnumerable<string> delays = DelayCalls(compilation, [tree], _ => "Planted.cs")
            .Select(call => $"{call.At.Member}: {Said(call.Standing)}");
        IEnumerable<string> ceilings = ElapsedCeilings(compilation, [tree], _ => "Planted.cs")
            .Select(ceiling => $"{ceiling.Member}: ceiling");
        string seen = string.Join("; ", delays.Concat(ceilings));
        if (seen.Length == 0)
        {
            seen = "clean";
        }
        Assert.True(expected == seen, $"{form}: expected {expected}, the rules answered {seen}");
    }

    /// <summary>What every planted fact stands in: a class with a flag, a
    /// seam, a pump and a helper of each kind the rules name.</summary>
    private const string PlantedClockOpening =
        "using System.Diagnostics;\nusing static System.DateTime;\nusing static System.Diagnostics.Stopwatch;\n"
        + "using static System.Environment;\nusing static System.Threading.Tasks.Task;\nusing static System.Threading.Thread;\n"
        + "namespace SlateWindows.Tests.Planted;\n"
        + "sealed class PlantedSeam { public Action? BeforeForTests; public Func<Task>? PublicationForTests; "
        + "public event Action? Fired; public PlantedSeam Context => this; public void Await(Task work, string what) { } "
        + "public Task AwaitAsync(Task work) => work; "
        + "public void PumpFor(TimeSpan span) { } public void Fire() => Fired?.Invoke(); "
        + "public void Decode(Func<int, bool> progress) { } public TimeSpan Elapsed() => TimeSpan.Zero; }\n"
        + "static class PlantedExtensions { public static Task Later(this Task work) => work; }\n"
        + "static class Nap { public static void Sleep(int milliseconds) { } public static Task Delay(int milliseconds) => Task.CompletedTask; }\n"
        + "sealed class P { private bool done; private readonly PlantedSeam host = new(); private readonly PlantedSeam h = new(); "
        + "private readonly PlantedSeam x = new(); private readonly ManualResetEventSlim release = new(false); "
        + "private static readonly TimeSpan span = TimeSpan.FromMilliseconds(750); "
        + "private static readonly TimeSpan limit = TimeSpan.FromSeconds(3); "
        + "private static void RunSta(Action body) => body(); private static void Drain() { } "
        + "private static void RunDispatcherFor(TimeSpan duration) { } "
        + "private static bool WaitUntil(Func<bool> condition) => condition(); "
        + "private static TimeSpan Took() => Stopwatch.StartNew().Elapsed; private Action? kept;\n";

    public static TheoryData<string, string, string> PlantedClockFacts() => new()
    {
        // Rule 1: sites.
        { "a sleep, then an assertion", "void F() { Thread.Sleep(100); Assert.True(done); }", "F: site" },
        { "an awaited delay, then an assertion", "async Task F() { await Task.Delay(50); Assert.True(done); }", "F: site" },
        { "a sleep inside RunSta's lambda", "void F() { RunSta(() => { Thread.Sleep(100); Assert.True(done); }); }", "F: site" },
        {
            "the counted for",
            "void F() { for (int turn = 0; turn < 20; turn++) { Drain(); Thread.Sleep(5); } Assert.True(done); }",
            "F: site"
        },
        {
            "a delay handed to a call",
            "void F() { h.Context.Await(Task.Delay(TimeSpan.FromSeconds(10)), \"quiet\"); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay handed to a call that is itself awaited",
            "async Task F() { await h.AwaitAsync(Task.Delay(50)); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay handed to a call inside a larger expression",
            "async Task F() { Task settled = h.AwaitAsync(Task.Delay(50)); await settled; Assert.True(done); }",
            "F: not a statement"
        },
        {
            "a delay under WaitAsync with a token",
            "async Task F(CancellationToken token) { await Task.Delay(500).WaitAsync(token); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay under WaitAsync with a timeout, keeping no context",
            "async Task F() { await Task.Delay(500).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay under WaitAsync with a timeout and a token",
            "async Task F(CancellationToken token) { await Task.Delay(500).WaitAsync(TimeSpan.FromSeconds(5), token); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay under WaitAsync with a time provider, blocked on",
            "void F() { Task.Delay(500).WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System).Wait(); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay with a continuation, awaited",
            "async Task F() { await Task.Delay(500).ContinueWith(_ => Drain()); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay with a continuation nobody waits on",
            "void F() { _ = Task.Delay(500).ContinueWith(_ => Drain()); Assert.True(done); }",
            "F: not a delay"
        },
        {
            "a delay handed to Task.WhenAll and awaited",
            "async Task F() { await Task.WhenAll(Task.Delay(500)); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay handed to Task.WaitAll",
            "void F() { Task.WaitAll(Task.Delay(500)); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay raced against nothing",
            "async Task F() { await Task.WhenAny(Task.Delay(500)); Assert.True(done); }",
            "F: site"
        },
        { "a sleep by its bare name", "void F() { Sleep(100); Assert.True(done); }", "F: site" },
        { "a delay by its bare name", "async Task F() { await Delay(50); Assert.True(done); }", "F: site" },
        {
            "a delay under a continuation, unwrapped and awaited",
            "async Task F() { await Task.Delay(500).ContinueWith(async _ => { await Task.Yield(); }).Unwrap(); Assert.True(done); }",
            "F: site"
        },
        {
            "the same, keeping no context",
            "async Task F() { await Task.Delay(500).ContinueWith(async _ => { await Task.Yield(); }).Unwrap().ConfigureAwait(false); }",
            "F: site"
        },
        {
            "the same, blocked on with Wait",
            "void F() { Task.Delay(500).ContinueWith(async _ => { await Task.Yield(); }).Unwrap().Wait(); Assert.True(done); }",
            "F: site"
        },
        {
            "the same, blocked on through its awaiter",
            "void F() { Task.Delay(500).ContinueWith(async _ => { await Task.Yield(); }).Unwrap().GetAwaiter().GetResult(); }",
            "F: site"
        },
        {
            "a delay whose continuation's Result is read into a discard",
            "void F() { _ = Task.Delay(500).ContinueWith(_ => 1).Result; Assert.True(done); }",
            "F: site"
        },
        {
            "a delay blocked on with a bounded Wait, its answer discarded",
            "void F() { _ = Task.Delay(500).Wait(1000); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay made a ValueTask and awaited",
            "async Task F() { await new ValueTask(Task.Delay(500)); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay under an extension method, awaited",
            "async Task F() { await Task.Delay(500).Later(); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay handed to an extension method by its full name",
            "async Task F() { await PlantedExtensions.Later(Task.Delay(500)); Assert.True(done); }",
            "F: site"
        },
        {
            "a counted for whose condition stands in parentheses",
            "void F() { for (int turn = 0; (turn < 20); turn++) { Thread.Sleep(5); } Assert.True(done); }",
            "F: site"
        },
        {
            "a counted for whose loop variable stands in parentheses",
            "void F() { for (int turn = 0; ((turn) < 20); turn++) { Thread.Sleep(5); } Assert.True(done); }",
            "F: site"
        },
        {
            "a sleep in Task.Run's lambda, handed by name",
            "void F() { _ = Task.Run(action: () => { Thread.Sleep(300); release.Set(); }); }",
            "F: hold"
        },
        {
            "a sleep in Task.Run's lambda under a cast and parentheses",
            "void F() { _ = Task.Run((Action)(() => { Thread.Sleep(300); release.Set(); })); }",
            "F: hold"
        },
        {
            "a sleep in an unsafe pool work item",
            "void F() { _ = ThreadPool.UnsafeQueueUserWorkItem(_ => { Thread.Sleep(300); release.Set(); }, null); }",
            "F: hold"
        },
        {
            "a sleep in a SpinUntil lambda handed by name",
            "void F() { _ = System.Threading.SpinWait.SpinUntil(millisecondsTimeout: 1000, condition: () => { Thread.Sleep(5); return done; }); }",
            "F: wait condition"
        },
        {
            "a delay raced by Task.WhenAny, both handed by name",
            "async Task F() { Task work = Task.CompletedTask; _ = await Task.WhenAny(task2: Task.Delay(5000), task1: work); }",
            "F: not a delay"
        },
        {
            "a delay inside a call handed to another call, awaited",
            "async Task F() { Task work = Task.CompletedTask; await h.AwaitAsync(Task.WhenAll(work, Task.Delay(500))); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay inside a blocked WhenAll an assertion is handed",
            "void F() { Task work = Task.CompletedTask; Assert.True(Task.WhenAll(work, Task.Delay(500)).Wait(1000)); }",
            "F: site"
        },
        {
            "a delay inside a call handed to a creation, awaited",
            "async Task F() { Task work = Task.CompletedTask; await new ValueTask(Task.WhenAll(work, Task.Delay(500))); }",
            "F: site"
        },
        {
            "a delay in a collection expression handed to WhenAll",
            "async Task F() { Task work = Task.CompletedTask; await Task.WhenAll([work, Task.Delay(500)]); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay in a new array handed to WhenAll and blocked on",
            "void F() { Task work = Task.CompletedTask; Task.WhenAll(new[] { work, Task.Delay(500) }).Wait(); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay in a new list handed to WhenAll",
            "async Task F() { Task work = Task.CompletedTask; await Task.WhenAll(new List<Task> { work, Task.Delay(500) }); }",
            "F: site"
        },
        {
            "a delay three calls deep",
            "async Task F() { Task work = Task.CompletedTask; await h.AwaitAsync(Task.WhenAll(work, h.AwaitAsync(Task.Delay(500)))); }",
            "F: site"
        },
        {
            "two delays raced with each other and nothing else",
            "async Task F() { await Task.WhenAny(Task.Delay(100), Task.Delay(200)); Assert.True(done); }",
            "F: site; F: site"
        },
        {
            "a delay alone in a collection handed to WhenAny",
            "async Task F() { await Task.WhenAny([Task.Delay(500)]); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay as one branch of a conditional, awaited",
            "async Task F() { await (done ? Task.Delay(500) : Task.CompletedTask); Assert.True(done); }",
            "F: site"
        },
        {
            "a delay raced with other work at an outer level",
            "async Task F() { Task work = Task.CompletedTask; _ = await Task.WhenAny(work, Task.WhenAll(work, Task.Delay(500))); }",
            "F: not a delay"
        },
        {
            "a delay raced with other work at an inner level",
            "async Task F() { Task work = Task.CompletedTask; await Task.WhenAll(work, Task.WhenAny(work, Task.Delay(500))); }",
            "F: not a delay"
        },
        {
            "a delay raced with other work in a collection",
            "async Task F() { Task work = Task.CompletedTask; _ = await Task.WhenAny([work, Task.Delay(500)]); }",
            "F: not a delay"
        },
        {
            "a taken delay as an if's condition, which is no statement",
            "void F() { Task work = Task.CompletedTask; if (Task.WhenAll(work, Task.Delay(500)).Wait(1000)) { Drain(); } }",
            "F: not a statement"
        },
        {
            "a taken delay returned",
            "Task F() { return h.AwaitAsync(Task.Delay(500)); }",
            "F: not a statement"
        },
        {
            "a sleep in a new thread's lambda under a delegate made for it",
            "void F() { new Thread(new ThreadStart(() => { Thread.Sleep(300); release.Set(); })).Start(); }",
            "F: hold"
        },
        {
            "a sleep in Task.Run's lambda under a delegate made for it",
            "void F() { _ = Task.Run(new Action(() => { Thread.Sleep(300); release.Set(); })); }",
            "F: hold"
        },
        {
            "a sleep in a WaitUntil lambda under a delegate made for it",
            "void F() { _ = WaitUntil(new Func<bool>(() => { Thread.Sleep(5); return done; })); }",
            "F: wait condition"
        },
        {
            "a sleep in a lambda a seam is given on one branch",
            "void F() { x.BeforeForTests = done ? () => { Thread.Sleep(600); } : null; }",
            "F: hold"
        },
        {
            "two delays raced with each other, one under a continuation",
            "async Task F() { await Task.WhenAny(Task.Delay(100).ContinueWith(_ => { }), Task.Delay(200)); Assert.True(done); }",
            "F: site; F: site"
        },
        {
            "two delays raced with each other, one inside a WhenAll",
            "async Task F() { await Task.WhenAny(Task.WhenAll(Task.Delay(100)), Task.Delay(200)); Assert.True(done); }",
            "F: site; F: site"
        },
        {
            "a delay raced with work whose continuation makes a delay",
            "async Task F() { Task work = Task.CompletedTask; _ = await Task.WhenAny(work.ContinueWith(_ => Task.Delay(1)), Task.Delay(500)); }",
            "F: not a delay; F: not a delay"
        },
        { "a fixed pump", "void F() { host.PumpFor(span); Assert.True(done); }", "F: site" },
        { "the other fixed pump, by its bare name", "void F() { RunDispatcherFor(span); Assert.True(done); }", "F: site" },
        { "a fixed pump on a seam that may be absent", "void F(PlantedSeam? maybe) { maybe?.PumpFor(span); Assert.True(done); }", "F: site" },
        { "a delay blocked on with Wait", "void F() { Task.Delay(50).Wait(); Assert.True(done); }", "F: site" },
        {
            "a delay blocked on through its awaiter",
            "void F() { Task.Delay(50).GetAwaiter().GetResult(); Assert.True(done); }",
            "F: site"
        },
        {
            "an awaited delay that keeps no context",
            "async Task F() { await Task.Delay(50).ConfigureAwait(false); Assert.True(done); }",
            "F: site"
        },
        {
            "a sleep in a local function, named by it",
            "void F() { void Settle() { Thread.Sleep(5); } Settle(); Assert.True(done); }",
            "Settle: site"
        },
        { "a sleep in a constructor", "P() { Thread.Sleep(5); }", "P: site" },
        {
            "a sleep that is a helper's arrow body, a statement of that helper",
            "void Settle() => Thread.Sleep(200); void F() { Settle(); Assert.True(done); }",
            "Settle: site"
        },
        {
            "a pump that is a local function's arrow body",
            "void F() { void Settle() => host.PumpFor(span); Settle(); Assert.True(done); }",
            "Settle: site"
        },
        { "a sleep in a property's getter", "bool Settled { get { Thread.Sleep(5); return done; } }", "Settled: site" },
        {
            "a counted for whose only break ends a switch inside it",
            "void F(int kind) { for (int turn = 0; turn < 20; turn++) { switch (kind) { case 1: Drain(); break; } Thread.Sleep(5); } }",
            "F: site"
        },
        {
            "a counted for whose only return is a lambda's",
            "void F() { for (int turn = 0; turn < 20; turn++) { Func<bool> read = () => { return done; }; _ = read(); Thread.Sleep(5); } }",
            "F: site"
        },
        {
            "a lambda's sleep inside a while is the lambda's, not the while's poll",
            "void F() { while (!done) { RunSta(() => { Thread.Sleep(5); }); } }",
            "F: site"
        },
        {
            "a sleep in a callback the product is handed, a hold the rule reads as a site",
            "void F() { x.Decode(_ => { release.Set(); Thread.Sleep(300); return true; }); Assert.True(done); }",
            "F: site"
        },
        {
            "a sleep in a lambda kept in a local",
            "void F() { Action settle = () => { Thread.Sleep(5); }; settle(); Assert.True(done); }",
            "F: site"
        },
        {
            "a sleep in a lambda assigned to a local",
            "void F() { Action later; later = () => { Thread.Sleep(100); Assert.True(done); }; later(); }",
            "F: site"
        },
        {
            "a sleep in a lambda assigned to a parameter",
            "void F(Action later) { later = () => { Thread.Sleep(100); Assert.True(done); }; later(); }",
            "F: site"
        },

        // Rule 1: polls.
        { "a sleep in while (!done)", "void F() { while (!done) { Thread.Sleep(5); } }", "F: poll" },
        { "a sleep in a do loop", "void F() { do { Thread.Sleep(5); } while (!done); }", "F: poll" },
        { "a sleep in a foreach", "void F(int[] turns) { foreach (int turn in turns) { Thread.Sleep(5); } }", "F: poll" },
        {
            "a sleep in a for with && !done",
            "void F() { for (int turn = 0; turn < 20 && !done; turn++) { Thread.Sleep(5); } }",
            "F: poll"
        },
        {
            "a sleep in a for with a return",
            "bool F() { for (int turn = 0; turn < 20; turn++) { if (done) { return true; } Thread.Sleep(5); } return false; }",
            "F: poll"
        },
        {
            "a sleep in a for with a break",
            "void F() { for (int turn = 0; turn < 20; turn++) { if (done) { break; } Thread.Sleep(5); } }",
            "F: poll"
        },
        {
            "a sleep in a for with a throw",
            "void F() { for (int turn = 0; turn < 20; turn++) { if (done) { throw new InvalidOperationException(); } Thread.Sleep(5); } }",
            "F: poll"
        },
        {
            "a sleep in a for with no condition",
            "void F() { for (; ; ) { if (done) { break; } Thread.Sleep(5); } }",
            "F: poll"
        },
        {
            "a sleep in a for whose condition reads another variable",
            "void F(int turns) { int seen = 0; for (int turn = 0; seen < turns; turn++) { seen += done ? 1 : 0; Thread.Sleep(5); } }",
            "F: poll"
        },

        // Rule 1: wait conditions and holds.
        {
            "a sleep in a SpinUntil lambda",
            "void F() { _ = System.Threading.SpinWait.SpinUntil(() => { Thread.Sleep(5); return done; }, 1000); }",
            "F: wait condition"
        },
        {
            "a sleep in a WaitUntil lambda",
            "void F() { _ = WaitUntil(() => { Thread.Sleep(5); return done; }); }",
            "F: wait condition"
        },
        { "a sleep in a lambda assigned to a seam", "void F() { x.BeforeForTests = () => { Thread.Sleep(600); }; }", "F: hold" },
        { "a sleep in a lambda added to an event", "void F() { x.Fired += () => { Thread.Sleep(600); }; }", "F: hold" },
        { "a sleep in a lambda assigned to the fixture's own field", "void F() { kept = () => { Thread.Sleep(600); }; kept(); }", "F: hold" },
        {
            "a sleep in an anonymous method assigned to a seam",
            "void F() { x.BeforeForTests = delegate { Thread.Sleep(600); }; }",
            "F: hold"
        },
        {
            "a sleep in a lambda a seam is initialised with",
            "void F() { var seam = new PlantedSeam { BeforeForTests = () => { Thread.Sleep(600); } }; seam.Fire(); }",
            "F: hold"
        },
        {
            "an awaited delay in an async lambda assigned to a seam",
            "void F() { x.PublicationForTests = async () => { if (done) { await Task.Delay(150); } await Task.Yield(); }; }",
            "F: hold"
        },
        {
            "a sleep in Task.Run's lambda",
            "void F() { _ = Task.Run(() => { Thread.Sleep(300); release.Set(); }); }",
            "F: hold"
        },
        {
            "an awaited delay in Task.Run's async lambda",
            "Task F() => Task.Run(async () => { await Task.Delay(300); release.Set(); });",
            "F: hold"
        },
        {
            "a sleep in Task.Factory.StartNew's lambda",
            "void F() { _ = Task.Factory.StartNew(() => { Thread.Sleep(300); release.Set(); }); }",
            "F: hold"
        },
        {
            "a sleep in a new thread's lambda",
            "void F() { new Thread(() => { Thread.Sleep(300); release.Set(); }).Start(); }",
            "F: hold"
        },
        {
            "a sleep in a pool work item",
            "void F() { _ = ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(300); release.Set(); }); }",
            "F: hold"
        },

        // Rule 1: not a statement, not a delay, not a call.
        { "a sleep that is a lambda's whole body", "void F() { RunSta(() => Thread.Sleep(600)); }", "F: not a statement" },
        {
            "a delay raced by Task.WhenAny",
            "async Task F() { Task work = Task.CompletedTask; _ = await Task.WhenAny(work, Task.Delay(5000)); }",
            "F: not a delay"
        },
        {
            "a delay returned, never ending",
            "Task F(CancellationToken token) { return Task.Delay(Timeout.InfiniteTimeSpan, token); }",
            "F: not a delay"
        },
        {
            "a delay kept in a local and awaited later",
            "async Task F() { Task settle = Task.Delay(50); await settle; Assert.True(done); }",
            "F: not a delay"
        },
        {
            "the calls in a comment and in a string",
            "void F() { // Thread.Sleep(100); host.PumpFor(span);\n"
            + "string said = \"Thread.Sleep(100); await Task.Delay(50); host.PumpFor(span);\"; Assert.True(done || said.Length > 0); }",
            "clean"
        },
        {
            "another type's Sleep and Delay",
            "async Task F() { Nap.Sleep(100); await Nap.Delay(50); Assert.True(done); }",
            "clean"
        },

        // Rule 2: ceilings.
        {
            "a stopwatch reading under a ceiling",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3)); }",
            "F: ceiling"
        },
        {
            "a local divided from a reading",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); double ms = clock.Elapsed.TotalMilliseconds / 10; Assert.True(ms < 100); }",
            "F: ceiling"
        },
        {
            "a difference of two wall-clock readings",
            "void F() { DateTime began = DateTime.UtcNow; Drain(); Assert.True(DateTime.UtcNow - began < limit); }",
            "F: ceiling"
        },
        {
            "a reading in Assert.InRange",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.InRange(clock.ElapsedMilliseconds, 0, 500); }",
            "F: ceiling"
        },
        {
            "the ceiling written from its other side",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(limit >= clock.Elapsed, \"slow\"); }",
            "F: ceiling"
        },
        {
            "a ceiling beside another condition",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(done && clock.ElapsedTicks <= 500); }",
            "F: ceiling"
        },
        {
            "a local timed only at the fixed point",
            "void F() { var clock = Stopwatch.StartNew(); TimeSpan took = TimeSpan.Zero; TimeSpan kept = TimeSpan.Zero; "
            + "for (int turn = 0; turn < 2; turn++) { kept = took; took = clock.Elapsed; } Assert.True(kept < limit); }",
            "F: ceiling"
        },
        {
            "Stopwatch.GetElapsedTime under a ceiling",
            "void F() { long began = Stopwatch.GetTimestamp(); Drain(); Assert.True(Stopwatch.GetElapsedTime(began) < limit); }",
            "F: ceiling"
        },
        {
            "Environment.TickCount64 under a ceiling",
            "void F() { long began = Environment.TickCount64; Drain(); Assert.True(Environment.TickCount64 - began < 500); }",
            "F: ceiling"
        },
        {
            "DateTimeOffset.UtcNow under a ceiling",
            "void F() { DateTimeOffset began = DateTimeOffset.UtcNow; Drain(); Assert.True(DateTimeOffset.UtcNow - began < limit); }",
            "F: ceiling"
        },
        {
            "a ceiling in a counted for",
            "void F() { var clock = Stopwatch.StartNew(); for (int turn = 0; turn < 3; turn++) { Drain(); Assert.True(clock.Elapsed < limit); } }",
            "F: ceiling"
        },
        {
            "a timed local read in a local function, named by it",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); TimeSpan took = clock.Elapsed; void Check() { Assert.True(took < limit); } Check(); }",
            "Check: ceiling"
        },
        {
            "a ceiling written as a relational pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.ElapsedMilliseconds is < 500); }",
            "F: ceiling"
        },
        {
            "a floor and a ceiling joined in one pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.Elapsed.TotalMilliseconds is >= 0 and < 100); }",
            "F: ceiling"
        },
        {
            "a refused floor written as a pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.False(clock.ElapsedMilliseconds is > 500); }",
            "F: ceiling"
        },
        {
            "a ceiling on each case of a foreach",
            "void F(int[] cases) { foreach (int c in cases) { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.Elapsed < limit); } }",
            "F: ceiling"
        },
        {
            "DateTimeOffset.Now under a ceiling",
            "void F() { DateTimeOffset began = DateTimeOffset.Now; Drain(); Assert.True(DateTimeOffset.Now - began < limit); }",
            "F: ceiling"
        },
        {
            "arithmetic on raw timestamps under a ceiling",
            "void F() { long began = Stopwatch.GetTimestamp(); Drain(); long ticks = Stopwatch.GetTimestamp() - began; Assert.True(ticks < 5_000_000); }",
            "F: ceiling"
        },
        {
            "a ceiling kept in a bool and asserted by name",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool fast = clock.Elapsed < limit; Assert.True(fast, \"slow\"); }",
            "F: ceiling"
        },
        {
            "a floor kept in a bool and refused by name",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool slow = clock.Elapsed > limit; Assert.False(slow); }",
            "F: ceiling"
        },
        {
            "Stopwatch's clock by its bare names",
            "void F() { long began = GetTimestamp(); Drain(); Assert.True(GetElapsedTime(began) < limit); }",
            "F: ceiling"
        },
        {
            "raw timestamps by their bare name",
            "void F() { long began = GetTimestamp(); Drain(); long ticks = GetTimestamp() - began; Assert.True(ticks < 5_000_000); }",
            "F: ceiling"
        },
        {
            "the wall clock by its bare name",
            "void F() { DateTime began = UtcNow; Drain(); Assert.True(Now - began < limit); }",
            "F: ceiling"
        },
        {
            "the tick count by its bare name",
            "void F() { long began = TickCount64; Drain(); Assert.True(TickCount - began < 500); }",
            "F: ceiling"
        },
        {
            "the wall clock by its full name",
            "void F() { System.DateTime began = System.DateTime.UtcNow; Drain(); Assert.True(global::System.DateTime.UtcNow - began < limit); }",
            "F: ceiling"
        },
        {
            "a time provider's timestamps",
            "void F() { long began = TimeProvider.System.GetTimestamp(); Drain(); Assert.True(TimeProvider.System.GetElapsedTime(began) < limit); }",
            "F: ceiling"
        },
        {
            "a time provider's wall clock",
            "void F() { DateTimeOffset began = TimeProvider.System.GetUtcNow(); Drain(); "
            + "Assert.True(TimeProvider.System.GetUtcNow() - began < limit); }",
            "F: ceiling"
        },
        {
            "a ceiling kept in a bool beside another condition",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool fast = clock.Elapsed < limit; Assert.True(done && fast); }",
            "F: ceiling"
        },
        {
            "a ceiling kept in a bool and handed on to another",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool fast = clock.Elapsed < limit; bool ok = fast; Assert.True(ok); }",
            "F: ceiling"
        },
        {
            "a ceiling kept in a bool and compared with true",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool fast = clock.Elapsed < limit; Assert.True(fast == true); }",
            "F: ceiling"
        },
        {
            "a floor kept in a bool and negated beside another condition",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool slow = clock.Elapsed > limit; Assert.True(done && !slow); }",
            "F: ceiling"
        },
        {
            "a floor kept in a bool and compared with false",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool slow = clock.Elapsed > limit; Assert.True(slow == false); }",
            "F: ceiling"
        },
        {
            "a floor kept in a bool and not true",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool slow = clock.Elapsed > limit; Assert.True(slow != true); }",
            "F: ceiling"
        },
        {
            "a floor kept in a bool and matched against false",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool slow = clock.Elapsed > limit; Assert.True(slow is false); }",
            "F: ceiling"
        },
        {
            "a floor kept in a bool and refused beside another condition",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool slow = clock.Elapsed > limit; Assert.False(done || slow); }",
            "F: ceiling"
        },
        {
            "a ceiling handed to Assert.True by name, after its message",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(userMessage: \"slow\", condition: clock.Elapsed < limit); }",
            "F: ceiling"
        },
        {
            "a refused floor handed to Assert.False by name, after its message",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.False(userMessage: \"slow\", condition: clock.Elapsed > limit); }",
            "F: ceiling"
        },
        {
            "a reading handed to Assert.InRange by name, last",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.InRange(low: 0, high: 500, actual: clock.ElapsedMilliseconds); }",
            "F: ceiling"
        },
        {
            "a ceiling kept in a nullable bool",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? fast = clock.Elapsed < limit; Assert.True(fast); }",
            "F: ceiling"
        },
        {
            "a floor kept in a nullable bool and refused",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? slow = clock.Elapsed > limit; Assert.False(slow); }",
            "F: ceiling"
        },
        {
            "a nullable bool's Value",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? fast = clock.Elapsed < limit; Assert.True(fast.Value); }",
            "F: ceiling"
        },
        {
            "a nullable bool compared with true",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? fast = clock.Elapsed < limit; Assert.True(fast == true); }",
            "F: ceiling"
        },
        {
            "a nullable bool compared with false",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? slow = clock.Elapsed > limit; Assert.True(slow == false); }",
            "F: ceiling"
        },
        {
            "a nullable bool matched against true",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? fast = clock.Elapsed < limit; Assert.True(fast is true); }",
            "F: ceiling"
        },
        {
            "a nullable bool matched against not true",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? slow = clock.Elapsed > limit; Assert.True(slow is not true); }",
            "F: ceiling"
        },
        {
            "a nullable bool with a fallback",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? fast = clock.Elapsed < limit; Assert.True(fast ?? false); }",
            "F: ceiling"
        },
        {
            "a nullable bool's GetValueOrDefault",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? fast = clock.Elapsed < limit; Assert.True(fast.GetValueOrDefault()); }",
            "F: ceiling"
        },
        {
            "a ceiling in a counted for whose condition stands in parentheses",
            "void F() { var clock = Stopwatch.StartNew(); for (int turn = 0; (turn < 3); turn++) { Drain(); Assert.True(clock.Elapsed < limit); } }",
            "F: ceiling"
        },
        {
            "a ceiling under parentheses throughout",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True((((clock.Elapsed)) < (limit))); }",
            "F: ceiling"
        },
        {
            "a ceiling asserted inside Assert.Multiple",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.Multiple(() => Assert.True(clock.Elapsed < limit)); }",
            "F: ceiling"
        },
        {
            "a ceiling asserted in a lambda handed to a helper",
            "void F() { var clock = Stopwatch.StartNew(); RunSta(() => { Drain(); Assert.True(clock.Elapsed < limit); }); }",
            "F: ceiling"
        },
        {
            "a ceiling written with CompareTo",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.Elapsed.CompareTo(limit) < 0); }",
            "F: ceiling"
        },
        {
            "a ceiling on a reading named by a property pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock is { ElapsedMilliseconds: < 500 }); }",
            "F: ceiling"
        },
        {
            "a ceiling on a member of a reading, by a property pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.Elapsed is { TotalMilliseconds: < 500 }); }",
            "F: ceiling"
        },
        {
            "a ceiling on a reading named by an extended property pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock is { Elapsed.TotalMilliseconds: < 500 }); }",
            "F: ceiling"
        },
        {
            "a ceiling on a reading named by a nested property pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock is { Elapsed: { TotalMilliseconds: < 500 } }); }",
            "F: ceiling"
        },
        {
            "a negated floor in a property pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock is not { ElapsedMilliseconds: >= 500 }); }",
            "F: ceiling"
        },
        {
            "a refused floor in a property pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.False(clock is { ElapsedMilliseconds: > 500 }); }",
            "F: ceiling"
        },
        {
            "a ceiling on a timed local's member, by a property pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); TimeSpan took = clock.Elapsed; Assert.True(took is { TotalMilliseconds: < 500 }); }",
            "F: ceiling"
        },
        {
            "a ceiling beside an untimed property in one pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock is { IsRunning: true, ElapsedMilliseconds: < 500 }); }",
            "F: ceiling"
        },
        {
            "a ceiling as one branch of an or pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock is { ElapsedMilliseconds: < 500 or > 100_000 }); }",
            "F: ceiling"
        },
        {
            "a reading bound by a var pattern, then held under a ceiling",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.Elapsed is var took && took < limit); }",
            "F: ceiling"
        },
        {
            "a reading bound by a property pattern's variable, then held under a ceiling",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock is { Elapsed: var took } && took < limit); }",
            "F: ceiling"
        },
        {
            "a ceiling asked through a conditional",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.Elapsed < limit ? true : false); }",
            "F: ceiling"
        },
        {
            "a ceiling on a reading reached through ?.",
            "void F(Stopwatch? maybe) { Drain(); Assert.True(maybe?.Elapsed < limit); }",
            "F: ceiling"
        },
        {
            "a timed local under a cast as Assert.InRange's actual, by name",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); TimeSpan took = clock.Elapsed; "
            + "Assert.InRange(actual: (long)took.TotalMilliseconds, low: 0, high: 500); }",
            "F: ceiling"
        },
        {
            "a reading from a seam's own Elapsed()",
            "void F() { TimeSpan sinceFirstFrame = x.Elapsed(); Assert.True(sinceFirstFrame < limit); }",
            "F: ceiling"
        },
        {
            "a ceiling under another trait",
            "[Trait(\"kind\", \"slow\")] void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.Elapsed < limit); }",
            "F: ceiling"
        },
        {
            "a refused floor, which is a ceiling",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.False(clock.Elapsed > limit, \"slow\"); }",
            "F: ceiling"
        },
        {
            "a refused floor from its other side",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.False(limit <= clock.Elapsed); }",
            "F: ceiling"
        },
        {
            "a negated floor under Assert.True",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(!(clock.Elapsed >= limit)); }",
            "F: ceiling"
        },
        {
            "a negated ceiling under Assert.False",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.False(!(clock.Elapsed < limit)); }",
            "F: ceiling"
        },

        // Rule 2: not ceilings.
        {
            "a median from WallClockBudget",
            "void F() { TimeSpan median = WallClockBudget.WarmMedian(() => { var clock = Stopwatch.StartNew(); Drain(); return clock.Elapsed; }); "
            + "Assert.True(median < TimeSpan.FromMilliseconds(500)); }",
            "clean"
        },
        {
            "an awaited median from WallClockBudget",
            "async Task F() { TimeSpan median = await WallClockBudget.WarmMedianAsync(async () => { var clock = Stopwatch.StartNew(); "
            + "await Task.Yield(); return clock.Elapsed; }); Assert.True(median < TimeSpan.FromMilliseconds(500)); }",
            "clean"
        },
        {
            "a ceiling in a benchmark fact",
            "[Trait(\"kind\", \"benchmark\")] void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.Elapsed < limit); }",
            "clean"
        },
        {
            "a ceiling in a benchmark class",
            "[Trait(\"kind\", \"benchmark\")] sealed class Bench { void F() { var clock = Stopwatch.StartNew(); Drain(); "
            + "Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3)); } }",
            "clean"
        },
        {
            "a floor",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(100)); }",
            "clean"
        },
        {
            "a refused ceiling, which is a floor",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.False(clock.Elapsed < TimeSpan.FromMilliseconds(100)); }",
            "clean"
        },
        {
            "a negated ceiling under Assert.True, which is a floor",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(!(clock.Elapsed < TimeSpan.FromMilliseconds(100))); }",
            "clean"
        },
        {
            "a negated floor under Assert.False, which is a floor",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.False(!(clock.Elapsed >= TimeSpan.FromMilliseconds(100))); }",
            "clean"
        },
        {
            "a floor written as a relational pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.ElapsedMilliseconds is >= 100); }",
            "clean"
        },
        {
            "a negated ceiling pattern, which is a floor",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock.ElapsedMilliseconds is not < 500); }",
            "clean"
        },
        {
            "a floor kept in a bool and asserted by name",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool waited = clock.Elapsed >= limit; Assert.True(waited); }",
            "clean"
        },
        {
            "a wait's own condition on a reading, asserted to have held",
            "void F() { long pressed = Stopwatch.GetTimestamp(); long heard = 0; Drain(); "
            + "Assert.True(System.Threading.SpinWait.SpinUntil(() => Volatile.Read(ref heard) > pressed, 2000)); }",
            "clean"
        },
        {
            "a wait's own condition kept in a bool",
            "void F() { var clock = Stopwatch.StartNew(); bool quiet = WaitUntil(() => clock.Elapsed < limit); Assert.True(quiet); }",
            "clean"
        },
        {
            "a floor kept in a bool beside another condition",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool slowEnough = clock.Elapsed >= limit; Assert.True(done && slowEnough); }",
            "clean"
        },
        {
            "a ceiling kept in a bool and negated, which is a floor",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool fast = clock.Elapsed < limit; Assert.True(done && !fast); }",
            "clean"
        },
        {
            "a bool given two values, which is not followed",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool fast = clock.Elapsed < limit; fast = fast && done; Assert.True(fast); }",
            "clean"
        },
        {
            "a reading only in a message handed by name, first",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(userMessage: $\"under {clock.Elapsed < limit}\", condition: done); }",
            "clean"
        },
        {
            "a reading as Assert.InRange's low bound, which is no ceiling on what is asserted",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.InRange(high: long.MaxValue, low: clock.ElapsedMilliseconds, actual: 5L); }",
            "clean"
        },
        {
            "a floor kept in a nullable bool",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? waited = clock.Elapsed >= limit; Assert.True(waited ?? false); }",
            "clean"
        },
        {
            "a relational property pattern on a value that is not timed",
            "void F() { Assert.True(limit is { TotalMilliseconds: < 5000 }); }",
            "clean"
        },
        {
            "a property pattern that asks nothing of time",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock is { IsRunning: true }); }",
            "clean"
        },
        {
            "a floor in a property pattern",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock is { ElapsedMilliseconds: >= 100 }); }",
            "clean"
        },
        {
            "a negated ceiling in a property pattern, which is a floor",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(clock is not { ElapsedMilliseconds: < 500 }); }",
            "clean"
        },
        {
            "a nullable bool's HasValue, which says nothing of time",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); bool? fast = clock.Elapsed < limit; Assert.True(fast.HasValue); }",
            "clean"
        },
        {
            "two timed values compared",
            "void F() { var clock = Stopwatch.StartNew(); TimeSpan first = clock.Elapsed; Drain(); TimeSpan second = clock.Elapsed; "
            + "Assert.True(first < second); }",
            "clean"
        },
        {
            "a ratio of two timed values",
            "void F() { var clock = Stopwatch.StartNew(); double with = clock.Elapsed.TotalMilliseconds; Drain(); "
            + "double without = clock.Elapsed.TotalMilliseconds; Assert.True(with < without / 2); }",
            "clean"
        },
        {
            "the ceiling inside a while (true) poll",
            "void F() { var clock = Stopwatch.StartNew(); while (true) { if (done) { break; } "
            + "Assert.True(clock.Elapsed < limit, \"timed out\"); Thread.Sleep(5); } }",
            "F: poll"
        },
        {
            "a while condition",
            "void F() { var clock = Stopwatch.StartNew(); while (clock.Elapsed < limit) { Drain(); } Assert.True(done); }",
            "clean"
        },
        {
            "a reading only in the assertion's message",
            "void F() { var clock = Stopwatch.StartNew(); Drain(); Assert.True(done, $\"after {clock.Elapsed}, under {clock.Elapsed < limit}\"); }",
            "clean"
        },
        {
            "a reading kept in an array element, which carries nothing",
            "void F() { var clock = Stopwatch.StartNew(); var readings = new TimeSpan[1]; Drain(); readings[0] = clock.Elapsed; "
            + "Assert.True(readings[0] < limit); }",
            "clean"
        },
        {
            "a reading a helper returns, which carries nothing",
            "void F() { TimeSpan took = Took(); Assert.True(took < limit); }",
            "clean"
        },
    };

    // ---- Rule 1: no new fixed delay stands before an assertion ------------
    //
    // A delay is Thread.Sleep(...); FlaUI's Wait.UntilInputIsProcessed(...),
    // which in FlaUI 5.0.0 sleeps for the span it is handed (200 ms asked
    // took 217) and waits on nothing; a Task.Delay(...) that is awaited, blocked
    // on (.Wait(), .GetAwaiter().GetResult()) or handed as a direct argument
    // to any call but Task.WhenAny; or a call to a method named PumpFor or
    // RunDispatcherFor. A fixed pump is a fixed sleep on a dispatcher thread.
    // A Task.Delay is followed up to its statement through whatever it
    // stands in, in any order and to any depth: a chain it is the receiver
    // of (WaitAsync, ContinueWith, Unwrap, ConfigureAwait, an extension
    // method, a Result), a call or a creation it is handed to, a collection
    // or an array it is an element of, a branch of a conditional. So
    // Assert.True(Task.WhenAll(work, Task.Delay(500)).Wait(bound)); is a
    // site. A Task.WhenAny that races it against other work, at any level
    // on the way up, makes it a bound and no delay; a Task.WhenAny of
    // delays only is a delay. _ = <a delay something took>; is a statement
    // of its own. A lambda under a delegate made for it, or on one branch
    // of a conditional, is handed on as it is.
    //
    // A delay is a site when it is the whole of an expression statement and
    // is none of these:
    //   a poll: a while, a do, a foreach, or a for that can end early stands
    //     between it and the function it runs in. A for cannot end early
    //     when its condition is one comparison of its own loop variable and
    //     nothing in its body leaves it, so a counted loop of drains and
    //     sleeps is a site: a fixed sleep written long.
    //   a wait condition: the function it runs in is a lambda handed to a
    //     call named SpinUntil, PumpUntil, RunUntil, WaitFor or WaitUntil.
    //   a hold: the function it runs in is a lambda or an anonymous method
    //     that is the right side of an assignment or a += to a field, a
    //     property or an event (a seam the product calls; a local or a
    //     parameter is the fact's own to call, so it is no seam), or an
    //     argument to Task.Run, Task.Factory.StartNew, new Thread(...) or
    //     ThreadPool.QueueUserWorkItem.
    // A delay that is a lambda's whole body is no statement, so no site. The
    // arrow body of a method, a local function or an accessor is that
    // member's one statement, and is read like any other. A lambda handed
    // to anything else, a fact's RunSta(() => { ... }) included, is searched
    // like a method body.
    //
    // What binds and what is read as spelled. Thread.Sleep, FlaUI's
    // Wait.UntilInputIsProcessed (the Wait of FlaUI.Core.Input), Task.Delay,
    // Task.WhenAny, Task.Run, Task.Factory.StartNew,
    // ThreadPool.QueueUserWorkItem and new Thread(...) are read by their bound
    // symbols, so another type's Sleep is no delay; where a call does not
    // bind, its receiver's spelling stands in. PumpFor, RunDispatcherFor and
    // the five wait-condition names belong to test helpers of several types,
    // so they are read as spelled. Statements, loops and lambdas are syntax.
    //
    // What rule 1 does not see:
    //   a while on a clock with no other exit, which is a sleep written as a
    //     poll;
    //   a foreach over a fixed list, which it reads as a poll;
    //   a pump helper with another name;
    //   a Task.Delay kept in a local or a field and awaited later;
    //   a wait that cannot succeed (SpinWait.SpinUntil(() => false, 500)) and
    //     a join on the running thread (Thread.CurrentThread.Join(500));
    //   a delay a local declaration takes (var _ = Task.Delay(500).Wait(1000);)
    //     and Thread.Sleep taken as a method group;
    //   a delay something took inside a larger expression that is no
    //     statement: the condition of an if or a while, a returned value,
    //     an initialiser, a switch expression's arm;
    //   a delay that is a for's incrementor;
    //   a delay made in a lambda handed to a query
    //     (tasks.Select(_ => Task.Delay(5))), which is the lambda's value;
    //   a hold in a timer's callback or in work a dispatcher is posted,
    //     which reads as a site like any callback;
    //   a member read from a delay's chain that is no Result
    //     (Task.Delay(50).IsCompleted handed to a call), which reads as the
    //     delay handed on;
    //   a wait on a gate nobody sets (gate.Wait(500)), which sleeps under
    //     another name;
    //   how often a delay runs: one in a helper is one site, however many
    //     facts call the helper;
    //   a hold inside a callback the product is handed as an argument, or
    //     inside a lambda kept in a local or a parameter. Both read as
    //     sites: nothing in the source tells either from a fact's own body
    //     in a lambda. Such an entry says deliberate-hold or
    //     timeout-under-test;
    //   a delay in a named method handed to a seam as a method group, which
    //     reads as a site of that method. Its entry says what it holds;
    //   a hold that is none: a lambda assigned to the fixture's own field or
    //     property and called by the fact reads as a hold, and so does a
    //     body the fact awaits at once
    //     (await Task.Run(() => { Thread.Sleep(500); }));
    //   whether an input wait's next step waits on the input's outcome
    //     itself: Wait.UntilInputIsProcessed is a site like any sleep, and
    //     its entry says, after input-landing's colon, what the next step
    //     reads or sends.

    /// <summary>How rule 1 reads one call to a delay's name.</summary>
    internal enum Standing
    {
        Site,
        Poll,
        WaitCondition,
        Hold,
        NotAStatement,
        NotADelay,
    }

    internal enum DelayKind
    {
        Sleep,
        InputWait,
        TaskDelay,
        FixedPump,
    }

    /// <summary>One call to a delay's name (<c>Thread.Sleep</c>,
    /// <c>Task.Delay</c>, <c>Wait.UntilInputIsProcessed</c>, <c>PumpFor</c> or
    /// <c>RunDispatcherFor</c>), and how
    /// rule 1 reads it.</summary>
    internal sealed record DelayCall(ClockSite At, string Name, DelayKind Kind, Standing Standing);

    private static string Said(Standing standing) => standing switch
    {
        Standing.Site => "site",
        Standing.Poll => "poll",
        Standing.WaitCondition => "wait condition",
        Standing.Hold => "hold",
        Standing.NotAStatement => "not a statement",
        _ => "not a delay",
    };

    /// <summary>A floor for each name a project calls, sites or not. Counted
    /// on 2026-11-16, after the unit project's sweep (plan 47 CB-6): 64
    /// Thread.Sleep, 42 Task.Delay, 32 PumpFor and 5 RunDispatcherFor in the
    /// unit project. The gate's project calls none of the other three; it
    /// held 51 Thread.Sleep then and 36 after its own sweep (plan 47 CB-7),
    /// most of them the pause of a poll. Plan 47's 46-43a turned six of
    /// HotExitTests' pumps into waits on a seam, which left 28 PumpFor. The
    /// dispatcher facts' eight pumps after a drain became waits for the
    /// epoch watch's next check, and four more of HotExitTests' became waits
    /// on the store's asked calls, which left 16, so that floor sits two
    /// below the count, as it did at 28. Three rescan drains became waits on
    /// a scheduler's fixed point, three Thread.Sleep fewer, so that floor
    /// moves down three; two citation drains became waits on their leaf's
    /// publish, and the history and sync drains traded a counted loop for a
    /// poll, two Task.Delay fewer, so that floor moves down two. Plan 47's
    /// 46-36 has rule 1 read FlaUI's Wait.UntilInputIsProcessed: the gate
    /// called it 86 times on 2026-12-28 and 67 after 46-36. Fewer means the
    /// rule lost sight of that name, not that the project waits
    /// less.</summary>
    private static readonly (string Project, string Name, int Calls)[] DelayCallsAtLeast =
    [
        (UnitProject, "Thread.Sleep", 57),
        (UnitProject, "Task.Delay", 37),
        (UnitProject, "PumpFor", 14),
        (UnitProject, "RunDispatcherFor", 4),
        (GateProject, "Thread.Sleep", 33),
        (GateProject, "Wait.UntilInputIsProcessed", 67),
    ];

    /// <summary>The unit project's fixed delays as they stand, each with the
    /// word that says why it is not a wait on a condition and, after the
    /// colon, what it holds. The census first read 80 sites here, on
    /// 2026-11-16, and the sweep that followed (plan 47 CB-6) left 67. Read
    /// with arrow-bodied helpers counted, the list held 68 on 2026-11-16:
    /// 26 Thread.Sleep, 8 Task.Delay and 34 fixed pumps. Plan 47's 46-34
    /// gave nineteen entries a state to wait on: the epoch watch's next
    /// check, the hot-exit store's asked calls, a citation leaf's own
    /// publish, and the history, sync, graph and Connections schedulers'
    /// published fixed point. An entry that names a missing seam stays until
    /// the product has one.</summary>
    private static readonly (string File, string Member, int Count, string Reason)[] UnitFixedDelays =
    [
        ("AccessibilityNotificationDispatcherTests.cs", "AQueuedLineIsDroppedThirtySecondsAfterItsPostNeverRaisedLate", 1,
            "late-arrival: 600 ms, over two poll intervals, pass with the tick count unchanged; the count standing still "
            + "is the claim, so no state could end the wait"),
        ("AccessibilityNotificationDispatcherTests.cs", "TheLaunchWindowStartsAtTheFirstFrameNotAtConstruction", 1,
            "deliberate-hold: 250 ms of start-up pass before the first frame, and the launch clock still reads zero"),
        ("BasesExportTests.cs", "AnExportInsideTheVaultIsAnEchoAndSpeaksOnce", 1,
            "late-arrival: core's quiet window and its spacing pass with no call from the watch"),
        ("BasesRedTeamRegressionTests.cs", "DashboardEditorRefusesAStaleSaveWithTheCanonicalSentence", 1,
            "distinct-timestamp: the dashboard's second write needs a later modified_at_ms"),
        ("CanvasDocumentTests.cs", "QuiesceAsync", 1, "quiesce: 20 drains, since a drained body can queue follow-up work"),
        ("Censuses/CallbackConcurrencyCensus.cs", "RegisterUnregisterOnce", 1,
            "deliberate-hold: a millisecond for events to land between the register and the unregister"),
        ("Censuses/CanonicalHighlightCensus.cs", "LoadedCoordinatorQuiescesAndRefreshesForEditScrollAndResize", 2,
            "late-arrival: 160 ms after a refresh settles no further refresh comes"),
        ("CitationAsyncInterleavingTests.cs", "QuiesceAsync", 1,
            "quiesce: 40 drains of the seed and both leaves; the leaves publish to the test host's context, which runs a "
            + "post on the pool, so no barrier orders behind a publish, and its ten callers read different end states"),
        ("EditorPopoverOutsideChangeTests.cs", "AwayAndBack", 1,
            "timeout-under-test: away past ForegroundRescanRoute.MinimumAway (2 s), so the return runs what waited"),
        ("EditorPopoverOutsideChangeTests.cs", "EveryRunReasonKeepsThePopover", 1,
            "timeout-under-test: past the open scan's 5 s Foreground cooldown, so the Foreground run is not skipped; "
            + "the lifecycle's scan clock has no seam the shown window's bench reaches"),
        ("HotExitTests.cs", "AChangedSnapshotIsWrittenAfterTheDebounce", 1,
            "late-arrival: 200 ms into the fact's own 5 s debounce the second edit is not written"),
        ("HotExitTests.cs", "ALateDiscardNeverReKeepsTheTextItDiscarded", 1, "late-arrival: after the discard resolves nothing keeps the text again"),
        ("HotExitTests.cs", "AFenceHoldsUntilTheCoveredTabsAreClassified", 2,
            "late-arrival: with the fence held, and after its release, the discarded text is not stored"),
        ("HotExitTests.cs", "AStaleEntryEqualToTheFileRestoresUnsavedAndStaysKept", 1, "late-arrival: the restored entry is not retired"),
        ("HotExitTests.cs", "AnOlderClaimsOutcomeNeverForgetsTheNewerClaim", 1,
            "late-arrival: the newer claim stays after the older claim's outcome; the window guards that nothing follows "
            + "the outcome, and what does not happen has no state to wait on"),
        ("HotExitTests.cs", "ASessionEndFlushClaimsAsTheTabsOwnClaim", 1, "late-arrival: a refused claim stores nothing"),
        ("HotExitTests.cs", "PeersSharingAnOlderTextMakeOneRecoveredNoteUnderAFreeName", 2,
            "distinct-timestamp: the three kept entries need different times"),
        ("HotExitTests.cs", "AnOldClaimsLateOutcomeNeverCountsForANewOne", 1,
            "late-arrival: the new text stays stored after the old write's outcome; the window guards that nothing "
            + "follows the outcome, and what does not happen has no state to wait on"),
        ("HotExitTests.cs", "ARefusedDiscardKeepsTheWriterFencedUntilItResolves", 1, "late-arrival: the fenced writer stores no later edit"),
        ("HotExitTests.cs", "ADiscardedUnkeptTabEditedLaterIsKept", 1, "late-arrival: after the discard resolves no entry is stored"),
        ("HotExitTests.cs", "ASessionEndThatIgnoresCancelAbandons", 1, "late-arrival: after the session ends no retirement runs"),
        ("HotExitTests.cs", "DivergentPeersAreReconciledIntoARecoveredNote", 1, "distinct-timestamp: the two kept entries need different times"),
        ("HotExitTests.cs", "ADamagedRetirementResolvesWithItsReason", 1, "late-arrival: the damaged retirement is not retried"),
        ("ExitWatchTests.cs", "SlowCleanUp", 1,
            "timeout-under-test: an exit handler that outlasts ExitWatch.SlowHandler, so the watch names it"),
        ("PanelWorkSchedulerTests.cs", "Run", 1, "deliberate-hold: the compute body is held for the delay its caller asks"),
        ("RescanTests.cs", "Settle", 2,
            "quiesce: counted turns of both queues, in TheGraphProbesAfterARescan's own Settle, whose fact asserts a probe "
            + "count never rises twice, and in the harness's, which 76 sites across the rescan facts call; no one scheduler "
            + "holds what those sites settle, and they are not given a state one by one here"),
        ("SaveChainAdmissionTests.cs", "Settle", 1,
            "quiesce: 20 pumped turns in the harness's Settle, which 36 sites call; no one scheduler holds what those sites "
            + "settle, and they are not given a state one by one here"),
        ("StaThreadTests.cs", "Late", 1,
            "deliberate-hold: the runner starts its wait a second late, through the after-start seam"),
        ("Support/ExitWatch.cs", "WatchTheExit", 1, "watchdog: the exit watch notes a process still alive after its wait"),
        ("SyncDiagnosticsLifecycleTests.cs", "ABlockingUiHopNeverStallsTheWatcherTeardown", 1,
            "timeout-under-test: past the injected 150 ms marker debounce, so the fire is in flight"),
        ("SyncMarkerWatcherTests.cs", "ARootMarkerCreationFiresOnceAfterTheQuietPeriod", 1,
            "late-arrival: three quiet periods pass with no second fire; SyncMarkerWatcher has no idle witness"),
        ("SyncMarkerWatcherTests.cs", "ABurstOfEntryChurnCoalescesIntoOneFire", 1,
            "late-arrival: past the quiet period with no second fire; SyncMarkerWatcher has no idle witness"),
        ("SyncMarkerWatcherTests.cs", "AnObsidianTreeCreatedAfterStartIsArmedByItsParent", 1,
            "late-arrival: the last burst's fires end before the baseline is read; SyncMarkerWatcher has no idle witness"),
        ("SyncMarkerWatcherTests.cs", "DeletingAndRecreatingObsidianKeepsItsWatchLive", 1,
            "late-arrival: the last burst's fires end before the baseline is read; SyncMarkerWatcher has no idle witness"),
        ("SyncMarkerWatcherTests.cs", "RenamingObsidianAwayAndRecreatingItKeepsTheChainLive", 1,
            "late-arrival: the last burst's fires end before the baseline is read; SyncMarkerWatcher has no idle witness"),
        ("SyncMarkerWatcherTests.cs", "ADroppedEventBurstRebuildsTheWatchAndFires", 1,
            "late-arrival: the last burst's fires end before the baseline is read; SyncMarkerWatcher has no idle witness"),
        ("SyncMarkerWatcherTests.cs", "StopIsIdempotentAndSuppressesEveryLaterFire", 1, "late-arrival: a stopped watch fires nothing"),
        ("SyncMarkerWatcherTests.cs", "EventsLandingDuringStopNeverFireAfterItReturns", 1,
            "late-arrival: a stopped watch fires nothing while the churn goes on"),
        ("SyncMarkerWatcherTests.cs", "ChurnBelowTheWatchedScopeNeverFires", 1, "late-arrival: churn below the watched scope fires nothing"),
        ("W1HardeningTests.cs", "StalledConnectionTimesOutAndTheNextActivationIsAccepted", 1,
            "timeout-under-test: past the stalled connection's read timeout"),
        ("W2EditorInteractionRedTeamTests.cs", "SvgPreview_TheBudgetEndsOnlyAfterACallbackInProgressReturns", 1,
            "deliberate-hold: the progress callback is still running when the budget ends"),
    ];

    /// <summary>The gate's fixed delays as they stand, each with the word
    /// that says why it is not a wait on a condition and, after the colon,
    /// what it holds. The census first read 31 sites here, on 2026-11-16.
    /// Plan 47 CB-7 gave 19 of them a state to wait on, a settled frame or a
    /// watch that counts reads, and left these twelve. Plan 47's 46-36 had
    /// rule 1 read FlaUI's Wait.UntilInputIsProcessed: 77 of the gate's 86
    /// calls stood as sites, 19 of them before a wait on their input's own
    /// outcome, and those 19 left. The entries after the twelve hold the
    /// other 58.</summary>
    private static readonly (string File, string Member, int Count, string Reason)[] GateFixedDelays =
    [
        ("FocusSettleWatchTests.cs", "SlowReadsThatAllSeeTheRowPass", 1,
            "deliberate-hold: each read takes 300 ms, as a loaded VM's UI Automation read did (#1611)"),
        ("NavigationKeys.cs", "Type", 1,
            "deliberate-hold: how long Enter stays down is what makes it a finger's tap to HeldEnterRule"),
        ("ShellAccessibilityTests.Announcements.cs", "Announcements_ReachADesktopScopedListenerFromLaunch", 1,
            "deliberate-hold: the window stays untouched for three seconds while the launch lines queue"),
        ("ShellAccessibilityTests.Announcements.cs", "AwaitHeard", 1,
            "late-arrival: 500 ms past the last expected line, so a late duplicate shows"),
        ("ShellAccessibilityTests.AppMenu.cs", "AppMenu_APointerRestingWhereItOpensLeavesTheKeysOnTheFirstRow", 1,
            "late-arrival: the menu-show delay passes and the row under the resting pointer stays shut"),
        ("ShellAccessibilityTests.FilesTree.cs", "FilesTree_DeletingAGroupsLastNoteLandsOnceAndNeverReadsUnavailable", 1,
            "registration: the focus and deselection listeners settle before their queues are cleared (plan 47 CB-18)"),
        ("ShellAccessibilityTests.FilesTree.cs", "FilesTree_DeletingAGroupsLastNoteLandsOnceAndNeverReadsUnavailable", 1,
            "late-arrival: after the landing's own focus event, no further one comes (plan 47 CB-18)"),
        ("ShellAccessibilityTests.HotExit.cs", "HotExit_ClosingAndReopeningKeepsAnUnsavedNote", 1,
            "late-arrival: two seconds past the restored line, so a late duplicate shows"),
        ("ShellAccessibilityTests.RegionStops.cs", "ClickFilterFromOutsideTheGroup", 1,
            "registration: the focus and notification listeners settle before their queues are cleared"),
        ("ShellAccessibilityTests.RegionStops.cs", "ClickFilterFromOutsideTheGroup", 1,
            "late-arrival: after the click's own focus event and line, no further one comes"),
        ("ShellAccessibilityTests.Rescan.cs", "ExternalFiles_TheReadersRowRemovedUnderThemLandsTheKeysBeside", 2,
            "registration: the focus listener settles before its queue is cleared, at each of the journey's two deletions (plan 47 CB-40)"),
        ("ShellAccessibilityTests.Rescan.cs", "ExternalFiles_TheReadersRowRemovedUnderThemLandsTheKeysBeside", 2,
            "late-arrival: after each landing's own focus event, no further one comes (plan 47 CB-40: two deletions)"),
        ("ShellAccessibilityTests.Rescan.cs", "AssertAWatcherRunKeepsTheReadersRow", 1,
            "registration: the focus listener settles before its queue is cleared"),
        ("ShellAccessibilityTests.Rescan.cs", "AssertAWatcherRunKeepsTheReadersRow", 1,
            "late-arrival: after the watcher's run reaches the tree, no focus event comes"),
        ("GridConformanceTests.cs", "MatrixConformanceHolds", 1,
            "input-landing: the second S press reaches the grid after the first sort lands"),
        ("GridConformanceTests.cs", "PressChord", 3,
            "input-landing: Ctrl and Alt register before the key, and the chord lands before its caller reads"),
        ("ShellAccessibilityTests.AppMenu.cs", "AppMenu_APointerRestingWhereItOpensLeavesTheKeysOnTheFirstRow", 1,
            "deliberate-hold: a gap between two pointer moves, so WPF reads a move within Exit"),
        ("ShellAccessibilityTests.AppMenu.cs", "AppMenu_APointerRestingWhereItOpensLeavesTheKeysOnTheFirstRow", 1,
            "deliberate-hold: the pointer rests where the menu opens before it opens"),
        ("ShellAccessibilityTests.CanvasBoard.cs", "StepDown", 1,
            "deliberate-hold: the pointer rests on its last step"),
        ("ShellAccessibilityTests.Menus.cs", "Menus_ALongMenuScrollsToItsLastRow", 1,
            "input-landing: the window's move lands before Alt+W opens the menu"),
        ("ShellAccessibilityTests.NoteHeader.cs", "NoteHeader_AMovedPointerHoversAndAStillClickWorksTheRow", 1,
            "deliberate-hold: a gap between two pointer moves, so WPF reads a move within the row"),
        ("ShellAccessibilityTests.NoteHeader.cs", "RestingPlaceOn", 1,
            "deliberate-hold: the pointer rests away from the menu before it opens"),
        ("ShellAccessibilityTests.NoteHeader.cs", "RestThePointerAt", 1,
            "deliberate-hold: the pointer rests where it was put before the fact reads it"),
        ("ShellAccessibilityTests.NoteHeader.cs", "AssertALandingRowStaysUnderARestingPointer", 3,
            "deliberate-hold: the pointer rests away before each open, and pauses between two moves within the row"),
        ("ShellAccessibilityTests.Palette.cs", "OpenPaletteByChord", 1,
            "input-landing: the files tree's focus lands before Ctrl+Shift+P"),
        ("ShellAccessibilityTests.Rescan.cs", "InvokeFilesSidebarRefreshFromTheMenu", 1,
            "input-landing: the invoked refresh starts before its caller reads the tree"),
        ("ShellAccessibilityTests.Rescan.cs", "InvokeRefreshButton", 1,
            "input-landing: the invoked refresh starts before its caller reads the tree"),
        ("ShellAccessibilityTests.Rescan.cs", "AssertQuickOpenFinds", 1,
            "input-landing: the sidebar filter's focus lands before Ctrl+O"),
        ("ShellAccessibilityTests.Settings.cs", "ChooseThemeByKeys", 1,
            "input-landing: the theme key lands before its caller reads the frame"),
        ("ShellAccessibilityTests.SheetFence.cs", "Templates_PromptTabTraversalStaysInTheSheet", 1,
            "late-arrival: Ctrl+Shift+R under the sheet opens no Bulk Rename sheet"),
        ("ShellAccessibilityTests.SheetFence.cs", "Templates_PromptUndoLeavesTheNoteAlone", 1,
            "late-arrival: Ctrl+Z in the sheet does not reach the note behind it"),
        ("ShellAccessibilityTests.SpokenChords.cs", "SpokenChords_MenusPaletteAndOverlays_MatchTheTable", 1,
            "input-landing: Quick Open's results for the set query publish before the axe scan"),
        ("ShellAccessibilityTests.cs", "CitationSurfaces_GridsSheetsAndChords_AreClean", 3,
            "input-landing: the DOI row's focus before Tab, the app menu's collapse before Ctrl+J, and the cleared field before Ctrl+Shift+J"),
        ("ShellAccessibilityTests.cs", "CommandPalette_OpensFiltersInvokesAndRestoresFocus_IsClean", 2,
            "input-landing: the files tree's focus before Ctrl+Shift+P, and the row's selection before Enter"),
        ("ShellAccessibilityTests.cs", "SearchOverlay_OpensSearchesActivatesAndRestoresFocus_IsClean", 2,
            "input-landing: the files tree's focus before Ctrl+Shift+F, and Escape's close before the teardown walk"),
        ("ShellAccessibilityTests.cs", "Templates_PickerPromptsCreateAndCancel_AreClean", 4,
            "input-landing: the files tree's focus before Ctrl+Shift+N, the picker's focus before each Enter, and the typed text before Ctrl+S"),
        ("ShellAccessibilityTests.cs", "FileManagement_CreateRenameDuplicateMoveDelete_IsClean", 1,
            "input-landing: the typed stem lands in the rename box before Enter"),
        ("ShellAccessibilityTests.cs", "CanvasAuthoring_NewCanvasCardEditorAndUndo_AreReachable", 5,
            "input-landing: a focus or a selection lands before the next chord or key, and Ctrl+Alt+T lands before the row count is sampled"),
        ("ShellAccessibilityTests.cs", "CanvasMarks_ToggleListJumpDeleteAndUndo_AreReachable", 2,
            "input-landing: the outline tree's focus lands before the next chord"),
        ("ShellAccessibilityTests.cs", "CanvasVerbs_GroupConnectDuplicateLinkConvertAndUndo_AreReachable", 1,
            "input-landing: the outline tree's focus lands before the next chord"),
        ("ShellAccessibilityTests.cs", "SeatTree", 1,
            "input-landing: the seated row's focus lands before its caller's chord"),
        ("ShellAccessibilityTests.cs", "SelectRow", 1,
            "input-landing: the row's focus and selection land before its caller's chord"),
        ("ShellAccessibilityTests.cs", "CanvasModes_MoveResizeAndConnectPicker_AreReachable", 1,
            "input-landing: the outline tree's focus lands before the next chord"),
        ("ShellAccessibilityTests.cs", "CanvasSurfaces_OutlineTreeSelectionAndActivation_AreClean", 2,
            "input-landing: the group's collapse before its state is read, and its expand before the selection leg"),
        ("ShellAccessibilityTests.cs", "CanvasSurfaces_NavigatorFilterAndWhereAmI_AreClean", 1,
            "input-landing: the filter's set value lands before it is read back"),
        ("ShellAccessibilityTests.cs", "GraphSurfaces_TableSortSelectionAndActivation_AreClean", 1,
            "input-landing: Ctrl+Alt+S's sort lands before the axe scan; the Note column reads ascending under the default sort too, and no column header shows its sort to UIA"),
        ("ShellAccessibilityTests.cs", "SelectGraphVerbosity", 1,
            "input-landing: the verbosity row's invoke lands before the menu is checked closed"),
        ("ShellAccessibilityTests.cs", "ReassertForegroundForAChord", 1,
            "input-landing: the window's focus lands before its caller's chord"),
        ("ShellAccessibilityTests.cs", "PressChord", 6,
            "input-landing: each modifier registers before the key, and the chord lands before its caller reads"),
        ("ShellAccessibilityTests.cs", "PressKey", 1,
            "input-landing: the key lands before its caller reads"),
    ];

    [Fact]
    public void NoNewFixedDelayStandsBeforeAnAssertion()
    {
        // Every project's faults are gathered first, so no project's red
        // hides another's (#2150 W3).
        List<string> failures = [];
        foreach (TestProject read in Walk.Value)
        {
            string project = read.Name;
            IReadOnlyList<DelayCall> calls = DelayCalls(read.Compilation, read.Sources, FileIn(project));
            foreach ((string _, string name, int floor) in DelayCallsAtLeast.Where(entry => entry.Project == project))
            {
                int seen = calls.Count(call => call.Name == name);
                AddUnless(
                    failures,
                    seen >= floor,
                    $"rule 1 saw {seen} calls to {name} in {project}; it saw at least {floor} when the census was written, so "
                    + "it has lost sight of the name.");
            }

            DelayCall[] sites = [.. calls.Where(call => call.Standing == Standing.Site)];
            (string File, string Member, int Count, string Reason)[] pinned = project == UnitProject ? UnitFixedDelays : GateFixedDelays;
            List<string> faults =
            [
                .. PinnedListFaults(
                    [.. sites.Select(call => call.At)],
                    pinned,
                    project == UnitProject ? UnitDelayReasons : GateDelayReasons),
                .. InputLandingFaults(sites, pinned),
            ];
            AddUnless(
                failures,
                faults.Count == 0,
                $"{project}: a fixed delay stands before an assertion, and the pinned list does not hold it as it is.\n"
                + "new: wait on the condition, or add an entry and say in the PR why none could be waited on.\n"
                + "stale: lower or remove it.\n"
                + $"kind: an {InputLanding} entry holds FlaUI's Wait.UntilInputIsProcessed only.\n"
                + string.Join("\n", faults));
        }
        AssertNoneFailed(failures);
    }

    /// <summary>Each fault of a rule fact, gathered across projects.</summary>
    private static void AddUnless(List<string> failures, bool holds, string message)
    {
        if (!holds)
        {
            failures.Add(message);
        }
    }

    /// <summary>One assert for every project's faults.</summary>
    private static void AssertNoneFailed(List<string> failures) =>
        Assert.True(failures.Count == 0, string.Join("\n\n", failures));

    /// <summary>Rule 1 on planted gate facts: FlaUI's
    /// Wait.UntilInputIsProcessed is read as the site, the poll or the wait
    /// condition it stands in, and another type's method of that name is no
    /// delay. The gate's compilation binds FlaUI, so the planted call binds
    /// to FlaUI.Core.Input's Wait.</summary>
    [Theory]
    [MemberData(nameof(PlantedGateInputWaits))]
    public void RuleOneReadsFlaUIsInputWaitInAPlantedGateFact(string form, string planted, string expected)
    {
        CSharpCompilation gate = Walk.Value.Single(project => project.Name == GateProject).Compilation;
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            PlantedGateOpening + planted + "\n}\n",
            (CSharpParseOptions)gate.SyntaxTrees.First().Options,
            path: "Planted.cs");
        Assert.DoesNotContain(tree.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        CSharpCompilation compilation = gate.AddSyntaxTrees(tree);
        Diagnostic[] unbound = [.. compilation.GetSemanticModel(tree).GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        Assert.True(
            unbound.Length == 0,
            $"premise: {form}: the planted source does not bind in the gate:\n" + string.Join("\n", unbound.Select(d => d.ToString())));

        string seen = string.Join("; ", DelayCalls(compilation, [tree], _ => "Planted.cs")
            .Select(call => $"{call.At.Member}: {Said(call.Standing)}"));
        if (seen.Length == 0)
        {
            seen = "clean";
        }
        Assert.True(expected == seen, $"{form}: expected {expected}, rule 1 answered {seen}");
    }

    /// <summary>What every planted gate fact stands in: FlaUI's input
    /// namespace, a flag, a key and a wait helper.</summary>
    private const string PlantedGateOpening =
        "using FlaUI.Core.Input;\nnamespace SlateWindows.AccessibilityTests.Planted;\n"
        + "sealed class P { public bool done; private static void Press() { } "
        + "private static bool WaitUntil(Func<bool> condition) => condition();\n";

    public static TheoryData<string, string, string> PlantedGateInputWaits() => new()
    {
        {
            "an input wait after a key, then a check",
            "void F() { Press(); Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250)); "
                + "if (!done) { throw new InvalidOperationException(); } }",
            "F: site"
        },
        { "an input wait with no span", "void F() { Press(); Wait.UntilInputIsProcessed(); }", "F: site" },
        { "an input wait as a helper's arrow body", "void Settle() => Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));", "Settle: site" },
        {
            "an input wait in a poll",
            "void F() { while (!done) { Press(); Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(100)); } }",
            "F: poll"
        },
        {
            "an input wait in a wait's condition",
            "void F() { WaitUntil(() => { Press(); Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(100)); return done; }); }",
            "F: wait condition"
        },
        {
            "another type's UntilInputIsProcessed",
            "static class Wait { public static void UntilInputIsProcessed(TimeSpan? span = null) { } } "
                + "void F() { Wait.UntilInputIsProcessed(); }",
            "clean"
        },
    };

    /// <summary>The input-landing check on a planted gate source: the word
    /// holds FlaUI's input waits only, so a Thread.Sleep pinned under it, or
    /// more input-landing entries than a member's input waits, is refused,
    /// and an input wait under it, or a sleep under another word, is left to
    /// the pinned list.</summary>
    [Fact]
    public void AnInputLandingEntryHoldsOnlyInputWaits()
    {
        CSharpCompilation gate = Walk.Value.Single(project => project.Name == GateProject).Compilation;
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            PlantedGateOpening
                + "void Slept() { Press(); System.Threading.Thread.Sleep(250); }\n"
                + "void Waited() { Press(); Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250)); }\n"
                + "}\n",
            (CSharpParseOptions)gate.SyntaxTrees.First().Options,
            path: "Planted.cs");
        CSharpCompilation compilation = gate.AddSyntaxTrees(tree);
        Diagnostic[] unbound = [.. compilation.GetSemanticModel(tree).GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        Assert.True(
            unbound.Length == 0,
            "premise: the planted source does not bind in the gate:\n" + string.Join("\n", unbound.Select(d => d.ToString())));
        DelayCall[] sites = [.. DelayCalls(compilation, [tree], _ => "Planted.cs").Where(call => call.Standing == Standing.Site)];
        string read = string.Join("; ", sites.Select(call => $"{call.At.Member}: {call.Kind}"));
        Assert.True(
            read == "Slept: Sleep; Waited: InputWait",
            $"premise: rule 1 reads one sleep and one input wait, each a site; it read {read}");

        Assert.Empty(InputLandingFaults(sites, [("Planted.cs", "Waited", 1, InputLanding + ": the next key")]));
        Assert.Empty(InputLandingFaults(sites, [("Planted.cs", "Slept", 1, "deliberate-hold: the gap is the scenario")]));

        string slept = Assert.Single(InputLandingFaults(sites, [("Planted.cs", "Slept", 1, InputLanding + ": the next key")]));
        Assert.StartsWith("kind: Planted.cs (Slept)", slept);

        string over = Assert.Single(InputLandingFaults(
            sites,
            [("Planted.cs", "Waited", 1, InputLanding + ": the next key"), ("Planted.cs", "Waited", 1, InputLanding + ": the key after")]));
        Assert.StartsWith("kind: Planted.cs (Waited)", over);
    }

    /// <summary>Rule 1's reading of every call to a delay's name in
    /// <paramref name="sources"/>.</summary>
    internal static IReadOnlyList<DelayCall> DelayCalls(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf)
    {
        List<DelayCall> calls = [];
        foreach (SyntaxTree tree in sources)
        {
            SemanticModel? model = null;
            foreach (InvocationExpressionSyntax call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                string? name = ClockSyntax.NameCalled(call.Expression);
                if (name is not ("Sleep" or "Delay" or "UntilInputIsProcessed" or "PumpFor" or "RunDispatcherFor"))
                {
                    continue;
                }
                model ??= ShellCompilation.ModelOf(compilation, tree);
                DelayKind? kind = name switch
                {
                    "Sleep" => ClockSyntax.IsMemberOf(call, model, "Thread", "System.Threading") ? DelayKind.Sleep : null,
                    "Delay" => ClockSyntax.IsMemberOf(call, model, "Task", "System.Threading.Tasks") ? DelayKind.TaskDelay : null,
                    "UntilInputIsProcessed" => ClockSyntax.IsMemberOf(call, model, "Wait", "FlaUI.Core.Input") ? DelayKind.InputWait : null,
                    _ => DelayKind.FixedPump,
                };
                if (kind is not { } known)
                {
                    continue;
                }
                var at = new ClockSite(fileOf(tree), ClockSyntax.MemberOf(call), LineOf(call), TextOf(call));
                string called = known switch
                {
                    DelayKind.Sleep => "Thread.Sleep",
                    DelayKind.TaskDelay => "Task.Delay",
                    DelayKind.InputWait => "Wait.UntilInputIsProcessed",
                    _ => name,
                };
                calls.Add(new DelayCall(at, called, known, StandingOf(call, known, model)));
            }
        }
        return calls;
    }

    private static string TextOf(SyntaxNode node)
    {
        SyntaxNode shown = node.AncestorsAndSelf().OfType<StatementSyntax>().FirstOrDefault() is ExpressionStatementSyntax statement
            ? statement
            : node;
        string text = string.Join(' ', shown.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > 100 ? text[..100] + "..." : text;
    }

    /// <summary>Whether an assignment's left side is a seam the product can
    /// call: a field, a property or an event of some object, not a local or
    /// a parameter the fact calls itself. Bound; where the left side does
    /// not bind, a member access or an object initialiser's member stands
    /// in.</summary>
    private static bool IsASeam(AssignmentExpressionSyntax assignment, SemanticModel model)
    {
        SymbolInfo info = model.GetSymbolInfo(assignment.Left);
        return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is { } symbol
            ? symbol is IFieldSymbol or IPropertySymbol or IEventSymbol
            : assignment.Left is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax
                || assignment.Parent is InitializerExpressionSyntax;
    }

    private static Standing StandingOf(InvocationExpressionSyntax call, DelayKind kind, SemanticModel model)
    {
        // What waits: the call itself for a sleep or a pump. A Task.Delay
        // waits only where something takes its time, so it is followed up
        // to its statement through whatever it stands in, in any order and
        // to any depth: a chain it is the receiver of (WaitAsync,
        // ContinueWith, Unwrap, an extension, a member read), a call or a
        // creation it is handed to, a collection or an array it is an
        // element of, a branch of a conditional. An await, a Wait, a
        // GetResult or a Result takes it, and so does being handed on. One
        // raced by Task.WhenAny against other work, at any level on the way
        // up, bounds that work. One returned, kept in a local or a field, or
        // made in a lambda is not followed past it.
        ExpressionSyntax waits = call;
        ExpressionSyntax cameFrom = call;
        bool taken = kind != DelayKind.TaskDelay;
        while (true)
        {
            switch (waits.Parent)
            {
                case ParenthesizedExpressionSyntax or CastExpressionSyntax or CheckedExpressionSyntax
                    or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression }
                    or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression }:
                    waits = (ExpressionSyntax)waits.Parent;
                    continue;
                case ConditionalExpressionSyntax choice when choice.Condition != waits:
                    waits = choice;
                    continue;
                case AwaitExpressionSyntax awaited:
                    waits = awaited;
                    taken = true;
                    continue;
                case ConditionalAccessExpressionSyntax conditional when conditional.WhenNotNull == waits:
                    waits = conditional;
                    continue;
                case MemberAccessExpressionSyntax access when access.Expression == waits:
                    taken |= access.Name.Identifier.ValueText is "Wait" or "GetResult" or "Result";
                    waits = access.Parent is InvocationExpressionSyntax made && made.Expression == access ? made : access;
                    continue;
                // A collection or an array the chain is an element of goes
                // where the element would.
                case ExpressionElementSyntax { Parent: CollectionExpressionSyntax collection }:
                    cameFrom = waits;
                    waits = collection;
                    continue;
                case InitializerExpressionSyntax { Parent: ExpressionSyntax holder } elements
                    when elements.Kind() is SyntaxKind.ArrayInitializerExpression or SyntaxKind.CollectionInitializerExpression:
                    cameFrom = waits;
                    waits = holder;
                    continue;
                case ArgumentSyntax when ClockSyntax.TakenBy(waits) is { } taking:
                    // A race with other work bounds that work. A race with
                    // nothing, or with other delays only, is a delay.
                    if (taking is InvocationExpressionSyntax race
                        && ClockSyntax.NameCalled(race.Expression) == "WhenAny"
                        && ClockSyntax.IsMemberOf(race, model, "Task", "System.Threading.Tasks")
                        && RacesOtherWork(race, waits, cameFrom, model))
                    {
                        return Standing.NotADelay;
                    }
                    cameFrom = waits;
                    waits = taking;
                    taken = true;
                    continue;
                // _ = <a delay something took>; is that delay's own statement.
                case AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "_" } } discarded
                    when discarded.Right == waits:
                    waits = discarded;
                    continue;
            }
            break;
        }
        if (!taken)
        {
            return Standing.NotADelay;
        }
        // A statement of its own, or the arrow body of a method, a local
        // function or an accessor, which is that member's one statement. A
        // lambda's whole body is neither, and neither is a condition, a
        // returned value or an initialiser the delay stands in.
        SyntaxNode? statement = waits.Parent switch
        {
            ExpressionStatementSyntax whole => whole,
            ArrowExpressionClauseSyntax
            {
                Parent: BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax,
            } arrow => arrow,
            _ => null,
        };
        if (statement is null)
        {
            return Standing.NotAStatement;
        }
        if (ClockSyntax.StandsInAPoll(statement))
        {
            return Standing.Poll;
        }
        if (ClockSyntax.FunctionAround(statement) is AnonymousFunctionExpressionSyntax lambda)
        {
            // A delegate made around the lambda (new Action(...), new
            // ThreadStart(...)) hands it on as it is.
            ExpressionSyntax handed = ClockSyntax.Outermost(lambda);
            while (ClockSyntax.TakenBy(handed) is BaseObjectCreationExpressionSyntax wrapper
                && model.GetTypeInfo(wrapper).Type?.TypeKind == TypeKind.Delegate)
            {
                handed = ClockSyntax.Outermost(wrapper);
            }
            if (ClockSyntax.IsHandedToAWait(handed))
            {
                return Standing.WaitCondition;
            }
            if (handed.Parent is AssignmentExpressionSyntax assignment && assignment.Right == handed && IsASeam(assignment, model))
            {
                return Standing.Hold;
            }
            bool startsWork = ClockSyntax.TakenBy(handed) switch
            {
                InvocationExpressionSyntax start => ClockSyntax.NameCalled(start.Expression) switch
                {
                    "Run" => ClockSyntax.IsMemberOf(start, model, "Task", "System.Threading.Tasks"),
                    "StartNew" => ClockSyntax.IsMemberOf(start, model, "TaskFactory", "System.Threading.Tasks"),
                    "QueueUserWorkItem" or "UnsafeQueueUserWorkItem" => ClockSyntax.IsMemberOf(start, model, "ThreadPool", "System.Threading"),
                    _ => false,
                },
                BaseObjectCreationExpressionSyntax creation => ClockSyntax.IsMemberOf(creation, model, "Thread", "System.Threading"),
                _ => false,
            };
            if (startsWork)
            {
                return Standing.Hold;
            }
        }
        return Standing.Site;
    }

    /// <summary>Whether a <c>Task.WhenAny</c> races the chain that reached it
    /// against work that is no fixed delay: its other arguments, or the other
    /// elements of the one collection or array it is handed. A spread element
    /// is other work.</summary>
    private static bool RacesOtherWork(
        InvocationExpressionSyntax race, ExpressionSyntax arrived, ExpressionSyntax cameFrom, SemanticModel model)
    {
        IEnumerable<ExpressionSyntax?> tasks = race.ArgumentList.Arguments.Select(argument => (ExpressionSyntax?)argument.Expression);
        if (race.ArgumentList.Arguments is [{ Expression: var only }])
        {
            tasks = ClockSyntax.Bare(only) switch
            {
                CollectionExpressionSyntax collection => collection.Elements.Select(element => (element as ExpressionElementSyntax)?.Expression),
                ArrayCreationExpressionSyntax { Initializer: { } elements } => elements.Expressions,
                ImplicitArrayCreationExpressionSyntax { Initializer: { } elements } => elements.Expressions,
                BaseObjectCreationExpressionSyntax { Initializer: { } elements } => elements.Expressions,
                _ => tasks,
            };
        }
        return tasks.Any(task => task is null || (task != arrived && task != cameFrom && !HoldsOnlyDelays(task, model)));
    }

    /// <summary>Whether a task handed to a race is fixed delays and nothing
    /// else, however wrapped: a <c>Task.Delay</c>, a chain one is the
    /// receiver of, or a call, a creation, a collection or an array handed
    /// such tasks only. Work whose continuation makes a delay is other
    /// work.</summary>
    private static bool HoldsOnlyDelays(ExpressionSyntax task, SemanticModel model)
    {
        switch (ClockSyntax.Bare(task))
        {
            case InvocationExpressionSyntax made:
                if (ClockSyntax.NameCalled(made.Expression) == "Delay" && ClockSyntax.IsMemberOf(made, model, "Task", "System.Threading.Tasks"))
                {
                    return true;
                }
                if (made.Expression is MemberAccessExpressionSyntax { Expression: var receiver } && HoldsOnlyDelays(receiver, model))
                {
                    return true;
                }
                return made.ArgumentList.Arguments.Count > 0
                    && made.ArgumentList.Arguments.All(argument => HoldsOnlyDelays(argument.Expression, model));
            case CollectionExpressionSyntax collection:
                return collection.Elements.Count > 0
                    && collection.Elements.All(element => element is ExpressionElementSyntax one && HoldsOnlyDelays(one.Expression, model));
            case ArrayCreationExpressionSyntax { Initializer: { } elements }:
                return elements.Expressions.Count > 0 && elements.Expressions.All(element => HoldsOnlyDelays(element, model));
            case ImplicitArrayCreationExpressionSyntax { Initializer: { } elements }:
                return elements.Expressions.Count > 0 && elements.Expressions.All(element => HoldsOnlyDelays(element, model));
            case BaseObjectCreationExpressionSyntax { Initializer: { } elements }:
                return elements.Expressions.Count > 0 && elements.Expressions.All(element => HoldsOnlyDelays(element, model));
            case BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: { Count: > 0 } handed }:
                return handed.All(argument => HoldsOnlyDelays(argument.Expression, model));
            default:
                return false;
        }
    }

    // ---- Rule 2: an elapsed ceiling goes through WallClockBudget or is a benchmark ----
    //
    // A reading is a member named Elapsed, ElapsedMilliseconds or
    // ElapsedTicks, a call to Stopwatch.GetElapsedTime or
    // Stopwatch.GetTimestamp, or the wall clock: DateTime.UtcNow,
    // DateTime.Now, DateTimeOffset.UtcNow, DateTimeOffset.Now,
    // Environment.TickCount, Environment.TickCount64. A local is timed when
    // its initialiser or any assignment to it holds a reading or a timed
    // local, to a fixed point, over the whole member with its lambdas and
    // local functions. What a WallClockBudget call is handed carries
    // nothing, so a local initialised from one is not timed. Array elements
    // and helper returns carry nothing.
    //
    // A ceiling is a < b, a <= b, b > a or b >= a, where a holds a reading
    // or a timed local and b holds neither, inside the first argument of
    // Assert.True; or an Assert.InRange whose first argument is timed. Under
    // Assert.False the comparison is turned round: a > b and a >= b are the
    // ceiling, and a < b is a floor. A ! over the whole first argument turns
    // it round once more, under either assertion.
    // A pattern is walked whole. What a relational pattern is matched
    // against is timed when the input is, or when the property path that
    // leads to it names a reading: clock is { ElapsedMilliseconds: < x },
    // clock is { Elapsed.TotalMilliseconds: < x } and
    // took is { TotalMilliseconds: < x } are ceilings, to any depth of
    // nesting. An untimed property in the same pattern counts for nothing,
    // an or that holds a ceiling is one, and a variable a pattern binds is
    // timed when what it was matched against is.
    // A reading matched against a relational pattern is read the same way:
    // elapsed is < x is a ceiling, elapsed is >= x a floor, not turns the
    // pattern round, and is >= 0 and < x is a ceiling. A bool local given
    // one value stands for that value wherever the condition names it:
    // beside another condition, under !, == false or is false, and through
    // another bool it was handed to. What stands
    // inside a wait condition (a lambda handed to SpinUntil and its kin) is
    // what the wait keeps asking, not a ceiling the fact asserts.
    // Not a ceiling: a floor (elapsed >= x; load only lengthens a
    // reading), a comparison of two timed values (an order or a ratio), an
    // assertion inside a while, a do or a for that can end early (the
    // wait's bound; a foreach is no wait here, so a ceiling on each case of
    // a list is a ceiling), and anything in a member or a class marked
    // [Trait("kind", "benchmark")].
    //
    // What binds and what is read as spelled. Elapsed, ElapsedMilliseconds
    // and ElapsedTicks are read as spelled on any receiver, so a test seam's
    // own Elapsed() is a reading. Stopwatch.GetElapsedTime, the wall-clock
    // properties, Assert's methods, WallClockBudget, the trait and every
    // local are bound.
    //
    // What rule 2 does not see:
    //   a reading returned from a helper (WeakEventExitTests) or handed to
    //     one as an argument;
    //   a reading kept in a field, an array element, a tuple or a
    //     deconstructed variable. A fact that medians its own samples
    //     (AvalonDocumentBufferCensus) is of this kind, and is already the
    //     warm-median shape;
    //   a ceiling that is not an assertion of these three: an if on a
    //     reading that throws, fails or collects a line for a later
    //     assertion (the gate's reading-list bound is one);
    //   a ! deeper than the whole first argument (done && !(elapsed > x)),
    //     whose comparison is read in the assertion's own sense;
    //   a ceiling inside a while on something other than a wait
    //     (while (reader.Read())), which is read as a wait's bound;
    //   a bool assigned more than once, or kept in a field, before it is
    //     asserted by name;
    //   a comparison made by CompareTo or TimeSpan.Compare, which is read
    //     by its comparison with zero: elapsed.CompareTo(limit) < 0 is seen,
    //     and limit.CompareTo(elapsed) > 0 is read as a floor;
    //   a reading as Assert.InRange's low or high: only what is asserted
    //     (actual) is judged, so a timed bound is neither ceiling nor floor
    //     here;
    //   a benchmark trait a base class carries;
    //   a list pattern, and a switch expression's arms: a comparison in an
    //     arm is read in the assertion's sense, a relational pattern in one
    //     is not read;
    //   a member of a bool local other than Value and GetValueOrDefault
    //     (HasValue), which is read as saying nothing.

    /// <summary>The unit project's elapsed-time ceilings: none. The census
    /// first read 19 here, on 2026-11-16; the sweep that followed (plan 47
    /// CB-6) gave 17 of them a witness or a warm median and left two, each
    /// kept because no seam observed what the call really waited. Plan 47's
    /// 46-19a gave the held save its witness
    /// (AnchoredVaultStore.HeldWaitForTests), and 46-43a gave HotExitTests'
    /// one its witness (the reopen's answer says whether a cancel or the
    /// wait's end stopped it).</summary>
    private static readonly (string File, string Member, int Count, string Reason)[] UnitElapsedCeilings = [];

    /// <summary>The gate's elapsed-time ceilings: none. The one the census
    /// first read, in FocusSettleWatchTests, asserted that a watch ended
    /// inside its window; it now asserts the reads the watch made (plan 47
    /// CB-7). With this list empty rule 2 finds nothing in the gate's
    /// project, so nothing there shows it still sees a ceiling: its planted
    /// cases (TheClockRulesSeeAPlantedFact) are its control. The unit
    /// project's list is empty too (46-19a and 46-43a), so the planted cases
    /// are rule 2's only control in either project.</summary>
    private static readonly (string File, string Member, int Count, string Reason)[] GateElapsedCeilings = [];

    [Fact]
    public void AnElapsedCeilingGoesThroughWallClockBudgetOrIsABenchmark()
    {
        List<string> failures = [];
        foreach (TestProject read in Walk.Value)
        {
            bool unit = read.Name == UnitProject;
            IReadOnlyList<string> faults = PinnedListFaults(
                ElapsedCeilings(read.Compilation, read.Sources, FileIn(read.Name)),
                unit ? UnitElapsedCeilings : GateElapsedCeilings,
                unit ? UnitCeilingReasons : GateCeilingReasons);
            AddUnless(
                failures,
                faults.Count == 0,
                $"{read.Name}: a fact asserts that a wall-clock reading stayed under a ceiling, and the pinned list does not "
                + "hold it as it is. A loaded runner lengthens every reading.\n"
                + "new: assert the state that shows the call did not wait, or take the reading through "
                + "WallClockBudget.WarmMedian, or mark a benchmark [Trait(\"kind\", \"benchmark\")]; failing those, add an entry "
                + "and say in the PR why.\n"
                + "stale: lower or remove it.\n"
                + string.Join("\n", faults));
        }
        AssertNoneFailed(failures);
    }

    /// <summary>Rule 2: every elapsed-time ceiling a fact asserts in
    /// <paramref name="sources"/>.</summary>
    internal static IReadOnlyList<ClockSite> ElapsedCeilings(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf)
    {
        List<ClockSite> ceilings = [];
        foreach (SyntaxTree tree in sources)
        {
            SemanticModel? model = null;
            foreach (MemberDeclarationSyntax member in tree.GetRoot().DescendantNodes().OfType<MemberDeclarationSyntax>())
            {
                // A member that spells no reading has no timed local and no
                // ceiling, so it is not bound.
                if (member is BaseTypeDeclarationSyntax or BaseNamespaceDeclarationSyntax or DelegateDeclarationSyntax
                    || !member.DescendantNodes().OfType<SimpleNameSyntax>().Any(name => ReadingNames.Contains(name.Identifier.ValueText)))
                {
                    continue;
                }
                model ??= ShellCompilation.ModelOf(compilation, tree);
                var readings = new Readings(member, model);
                if (readings.IsABenchmark())
                {
                    continue;
                }
                foreach (InvocationExpressionSyntax assertion in member.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    string? name = ClockSyntax.NameCalled(assertion.Expression);
                    if (name is not ("True" or "False" or "InRange")
                        || assertion.ArgumentList.Arguments.Count == 0
                        || !ClockSyntax.IsMemberOf(assertion, model, "Assert", "Xunit"))
                    {
                        continue;
                    }
                    // The condition is found by the parameter it binds to,
                    // so a named argument in any order is the one read.
                    if (ClockSyntax.ArgumentFor(assertion, model, name == "InRange" ? "actual" : "condition") is not { } first)
                    {
                        continue;
                    }
                    // Assert.False refuses its condition.
                    int count = name == "InRange"
                        ? (readings.Holds(first) ? 1 : 0)
                        : readings.Ceilings(first, turned: name == "False");
                    // An assertion inside a wait's loop is the wait's bound.
                    // A foreach is no wait here: a ceiling on each case of a
                    // list is a ceiling.
                    if (count == 0 || ClockSyntax.StandsInAPoll(assertion, foreachIsAPoll: false))
                    {
                        continue;
                    }
                    var at = new ClockSite(fileOf(tree), ClockSyntax.MemberOf(assertion), LineOf(assertion), TextOf(assertion));
                    ceilings.AddRange(Enumerable.Repeat(at, count));
                }
            }
        }
        return ceilings;
    }

    /// <summary>Every name a reading is spelled with. A member that holds
    /// none of them is skipped unbound.</summary>
    private static readonly HashSet<string> ReadingNames = new(StringComparer.Ordinal)
    {
        "Elapsed",
        "ElapsedMilliseconds",
        "ElapsedTicks",
        "GetElapsedTime",
        "GetTimestamp",
        "GetUtcNow",
        "GetLocalNow",
        "UtcNow",
        "Now",
        "TickCount",
        "TickCount64",
    };

    /// <summary>The readings of one member, its lambdas and local functions
    /// included: which expressions hold one, and which locals are timed.</summary>
    private sealed class Readings
    {
        private readonly MemberDeclarationSyntax _member;
        private readonly SemanticModel _model;
        private readonly HashSet<ILocalSymbol> _timed = new(SymbolEqualityComparer.Default);
        private readonly HashSet<string> _timedNames = new(StringComparer.Ordinal);
        private readonly List<(ILocalSymbol Local, ExpressionSyntax Value)> _flows = [];

        public Readings(MemberDeclarationSyntax member, SemanticModel model)
        {
            _member = member;
            _model = model;

            // A local is timed when its initialiser or any assignment to it
            // holds a reading or a timed local, to a fixed point.
            List<(ILocalSymbol Local, ExpressionSyntax Value)> flows = _flows;
            foreach (SyntaxNode node in member.DescendantNodes())
            {
                switch (node)
                {
                    case VariableDeclaratorSyntax { Initializer.Value: { } value } declarator
                        when model.GetDeclaredSymbol(declarator) is ILocalSymbol local:
                        flows.Add((local, value));
                        break;
                    case AssignmentExpressionSyntax assignment
                        when model.GetSymbolInfo(assignment.Left).Symbol is ILocalSymbol local:
                        flows.Add((local, assignment.Right));
                        break;
                    // A pattern's variable holds what it was matched against:
                    // a reading where its property path names one, and
                    // otherwise the input or a member of it.
                    case SingleVariableDesignationSyntax designation
                        when designation.Ancestors().OfType<IsPatternExpressionSyntax>().FirstOrDefault() is { } matched
                            && matched.Pattern.Span.Contains(designation.Span)
                            && model.GetDeclaredSymbol(designation) is ILocalSymbol local:
                        if (designation.Ancestors().TakeWhile(ancestor => ancestor != matched).OfType<SubpatternSyntax>().Any(NamesAReading))
                        {
                            _ = _timed.Add(local);
                            _ = _timedNames.Add(local.Name);
                        }
                        else
                        {
                            flows.Add((local, matched.Expression));
                        }
                        break;
                }
            }
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach ((ILocalSymbol local, ExpressionSyntax value) in flows)
                {
                    if (!_timed.Contains(local) && Holds(value))
                    {
                        _ = _timed.Add(local);
                        _ = _timedNames.Add(local.Name);
                        grew = true;
                    }
                }
            }
        }

        /// <summary>Whether the member, or a type around it, carries
        /// <c>[Trait("kind", "benchmark")]</c>.</summary>
        public bool IsABenchmark()
        {
            // By symbol, so a trait on another part of a partial class
            // counts. A field declares its symbols one level down, so it
            // starts at its type.
            ISymbol? declared = _member is BaseFieldDeclarationSyntax
                ? _member.Ancestors().OfType<BaseTypeDeclarationSyntax>().Select(type => _model.GetDeclaredSymbol(type)).FirstOrDefault()
                : _model.GetDeclaredSymbol(_member);
            for (ISymbol? symbol = declared; symbol is not null; symbol = symbol.ContainingType)
            {
                if (symbol.GetAttributes().Any(attribute =>
                    attribute.AttributeClass?.Name == "TraitAttribute"
                    && attribute.ConstructorArguments.Select(argument => argument.Value).ToArray() is ["kind", "benchmark"]))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>A ceiling is <c>a &lt; b</c>, <c>a &lt;= b</c>,
        /// <c>b &gt; a</c> or <c>b &gt;= a</c> where <c>a</c> holds a reading
        /// or a timed local and <c>b</c> holds neither. Where the assertion
        /// refuses its condition (<paramref name="turned"/>), the ceiling is
        /// the comparison's other sense: <c>a &gt; b</c>, <c>a &gt;= b</c>,
        /// <c>b &lt; a</c> or <c>b &lt;= a</c>.</summary>
        public bool IsACeiling(BinaryExpressionSyntax comparison, bool turned)
        {
            bool? leftIsLess = comparison.Kind() switch
            {
                SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression => true,
                SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression => false,
                _ => null,
            };
            if (leftIsLess is not { } less)
            {
                return false;
            }
            (ExpressionSyntax under, ExpressionSyntax limit) = less != turned
                ? (comparison.Left, comparison.Right)
                : (comparison.Right, comparison.Left);
            return Holds(under) && !Holds(limit);
        }

        /// <summary>The same for a reading matched against a relational
        /// pattern: <c>elapsed is &lt; x</c> is a ceiling and
        /// <c>elapsed is &gt;= x</c> a floor, <c>not</c> turns the pattern
        /// round, and a ceiling joined to a floor (<c>is &gt;= 0 and &lt; x</c>)
        /// is a ceiling.</summary>
        public int Ceilings(IsPatternExpressionSyntax matched, bool turned) =>
            Ceilings(matched.Pattern, Holds(matched.Expression), turned);

        /// <summary>The ceilings a pattern holds, walked whole. What a
        /// relational pattern is matched against is timed when the input
        /// is, or when the property path that leads to it names a reading
        /// (<c>{ ElapsedMilliseconds: &lt; x }</c>,
        /// <c>{ Elapsed.TotalMilliseconds: &lt; x }</c>), to any depth. An
        /// untimed property beside it counts for nothing, and an <c>or</c>
        /// that holds a ceiling is one.</summary>
        private static int Ceilings(PatternSyntax pattern, bool timed, bool turned) => pattern switch
        {
            ParenthesizedPatternSyntax inner => Ceilings(inner.Pattern, timed, turned),
            UnaryPatternSyntax negated => Ceilings(negated.Pattern, timed, !turned),
            BinaryPatternSyntax both => Ceilings(both.Left, timed, turned) + Ceilings(both.Right, timed, turned),
            RecursivePatternSyntax recursive =>
                (recursive.PropertyPatternClause?.Subpatterns.Sum(part => Ceilings(part.Pattern, timed || NamesAReading(part), turned)) ?? 0)
                + (recursive.PositionalPatternClause?.Subpatterns.Sum(part => Ceilings(part.Pattern, timed, turned)) ?? 0),
            RelationalPatternSyntax relational when timed => relational.OperatorToken.Kind() switch
            {
                SyntaxKind.LessThanToken or SyntaxKind.LessThanEqualsToken => turned ? 0 : 1,
                SyntaxKind.GreaterThanToken or SyntaxKind.GreaterThanEqualsToken => turned ? 1 : 0,
                _ => 0,
            },
            _ => 0,
        };

        /// <summary>Whether a property subpattern's path (<c>Name:</c> or
        /// <c>A.B:</c>) names <c>Elapsed</c>, <c>ElapsedMilliseconds</c> or
        /// <c>ElapsedTicks</c>, read as spelled like any member of those
        /// names.</summary>
        private static bool NamesAReading(SubpatternSyntax part) =>
            ((SyntaxNode?)part.NameColon ?? part.ExpressionColon)?.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Any(name => name.Identifier.ValueText is "Elapsed" or "ElapsedMilliseconds" or "ElapsedTicks") ?? false;

        /// <summary>The ceilings an asserted condition holds, each read in
        /// the sense it is asserted in: <c>!</c>, <c>== false</c>,
        /// <c>!= true</c> and <c>is false</c> turn what they cover round. A
        /// bool local given one value (<c>bool fast = elapsed &lt; x;</c>)
        /// stands for that value wherever it is named, another bool it was
        /// handed to included. A bool assigned more than once is not
        /// followed, and a wait condition is not read.</summary>
        public int Ceilings(SyntaxNode condition, bool turned) => Ceilings(condition, turned, new(SymbolEqualityComparer.Default));

        private int Ceilings(SyntaxNode node, bool turned, HashSet<ISymbol> following)
        {
            switch (node)
            {
                case AnonymousFunctionExpressionSyntax when ClockSyntax.IsAWaitCondition(node):
                    return 0;
                case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } negated:
                    return Ceilings(negated.Operand, !turned, following);
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression or (int)SyntaxKind.NotEqualsExpression } compared
                    when (BoolLiteral(compared.Left) ?? BoolLiteral(compared.Right)) is { } literal:
                    {
                        // x == false and x != true refuse x.
                        ExpressionSyntax other = BoolLiteral(compared.Left) is null ? compared.Left : compared.Right;
                        bool refuses = compared.IsKind(SyntaxKind.EqualsExpression) != literal;
                        return Ceilings(other, turned != refuses, following);
                    }
                case IsPatternExpressionSyntax matched when BoolPattern(matched.Pattern) is { } expected:
                    return Ceilings(matched.Expression, turned == expected, following);
                // A member of a bool local: Value and GetValueOrDefault are
                // the bool itself; any other (HasValue, ToString) says
                // nothing the bool's value said.
                case MemberAccessExpressionSyntax { Expression: var owner } member
                    when ClockSyntax.Bare(owner) is IdentifierNameSyntax named
                        && _model.GetSymbolInfo(named).Symbol is ILocalSymbol owned
                        && IsABool(owned.Type):
                    return member.Name.Identifier.ValueText is "Value" or "GetValueOrDefault"
                        ? Ceilings(owner, turned, following)
                        : 0;
                case IdentifierNameSyntax name
                    when _model.GetSymbolInfo(name).Symbol is ILocalSymbol local && IsABool(local.Type):
                    {
                        ExpressionSyntax[] values = [.. _flows
                            .Where(flow => SymbolEqualityComparer.Default.Equals(flow.Local, local))
                            .Select(flow => flow.Value)];
                        if (values.Length != 1 || !following.Add(local))
                        {
                            return 0;
                        }
                        int behind = Ceilings(values[0], turned, following);
                        _ = following.Remove(local);
                        return behind;
                    }
            }
            int count = node switch
            {
                BinaryExpressionSyntax comparison when IsACeiling(comparison, turned) => 1,
                IsPatternExpressionSyntax matched => Ceilings(matched, turned),
                _ => 0,
            };
            foreach (SyntaxNode child in node.ChildNodes())
            {
                count += Ceilings(child, turned, following);
            }
            return count;
        }

        /// <summary>A bool, or a nullable one: its Value, its
        /// GetValueOrDefault and its ?? fallback are read through, as the
        /// walk reads through any member or operator.</summary>
        private static bool IsABool(ITypeSymbol type) =>
            type.SpecialType == SpecialType.System_Boolean
            || type is INamedTypeSymbol
            {
                OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
                TypeArguments: [{ SpecialType: SpecialType.System_Boolean }],
            };

        private static bool? BoolLiteral(ExpressionSyntax expression)
        {
            expression = ClockSyntax.Bare(expression);
            return expression.Kind() switch
            {
                SyntaxKind.TrueLiteralExpression => true,
                SyntaxKind.FalseLiteralExpression => false,
                _ => null,
            };
        }

        /// <summary>What a pattern asks of a bool: <c>is true</c>,
        /// <c>is false</c>, and either under <c>not</c>.</summary>
        private static bool? BoolPattern(PatternSyntax pattern) => pattern switch
        {
            ParenthesizedPatternSyntax inner => BoolPattern(inner.Pattern),
            UnaryPatternSyntax negated => !BoolPattern(negated.Pattern),
            ConstantPatternSyntax constant => BoolLiteral(constant.Expression),
            _ => null,
        };

        /// <summary>Whether an expression holds a reading or a timed local.
        /// What a <c>WallClockBudget</c> call is handed carries nothing: the
        /// call answers a warm median.</summary>
        public bool Holds(ExpressionSyntax expression)
        {
            foreach (SyntaxNode node in expression.DescendantNodesAndSelf(inner => !IsABudgetCall(inner)))
            {
                if (IsAReading(node))
                {
                    return true;
                }
                if (node is IdentifierNameSyntax name
                    && _timedNames.Contains(name.Identifier.ValueText)
                    && _model.GetSymbolInfo(name).Symbol is ILocalSymbol local
                    && _timed.Contains(local))
                {
                    return true;
                }
            }
            return false;
        }

        private bool IsABudgetCall(SyntaxNode node)
        {
            if (node is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: var receiver } } call
                || !receiver.ToString().EndsWith("WallClockBudget", StringComparison.Ordinal))
            {
                return false;
            }
            SymbolInfo info = _model.GetSymbolInfo(call);
            return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is not { } symbol
                || symbol.ContainingType?.Name == "WallClockBudget";
        }

        /// <summary>A reading: a member named <c>Elapsed</c>,
        /// <c>ElapsedMilliseconds</c> or <c>ElapsedTicks</c> on anything, a
        /// call to <c>Stopwatch.GetElapsedTime</c>, or the wall clock
        /// (<c>DateTime.UtcNow</c>, <c>DateTime.Now</c>,
        /// <c>DateTimeOffset.UtcNow</c>, <c>Environment.TickCount</c>,
        /// <c>Environment.TickCount64</c>).</summary>
        private bool IsAReading(SyntaxNode node)
        {
            switch (node)
            {
                case MemberBindingExpressionSyntax binding:
                    return binding.Name.Identifier.ValueText is "Elapsed" or "ElapsedMilliseconds" or "ElapsedTicks";
                case MemberAccessExpressionSyntax access:
                    return access.Name.Identifier.ValueText is "Elapsed" or "ElapsedMilliseconds" or "ElapsedTicks"
                        || IsAClock(access, access.Name.Identifier.ValueText);
                // A clock reached without its type's name (using static):
                // GetElapsedTime(began), UtcNow. Bound, or it is no clock.
                case IdentifierNameSyntax bare
                    when bare.Parent is not MemberBindingExpressionSyntax
                        && !(bare.Parent is MemberAccessExpressionSyntax owner && owner.Name == bare):
                    return _model.GetSymbolInfo(bare).Symbol is IMethodSymbol or IPropertySymbol
                        && IsAClock(bare, bare.Identifier.ValueText);
                default:
                    return false;
            }
        }

        /// <summary>The framework's clocks, by the type that owns each.</summary>
        private static readonly (string Type, string Namespace, string[] Members)[] Clocks =
        [
            ("Stopwatch", "System.Diagnostics", ["GetElapsedTime", "GetTimestamp"]),
            ("DateTime", "System", ["UtcNow", "Now"]),
            ("DateTimeOffset", "System", ["UtcNow", "Now"]),
            ("Environment", "System", ["TickCount", "TickCount64"]),
            ("TimeProvider", "System", ["GetUtcNow", "GetLocalNow", "GetTimestamp", "GetElapsedTime"]),
        ];

        private bool IsAClock(SyntaxNode node, string member) => Clocks.Any(clock =>
            clock.Members.Contains(member) && ClockSyntax.IsMemberOf(node, _model, clock.Type, clock.Namespace));
    }

    // ---- Rule 4 (#1788): the gate reads the app's files through GateFile ----
    //
    // The app saves a file by renaming a staged one over it, with Windows'
    // classic replacing rename. Windows refuses that rename while any handle
    // is open on the target, whatever the handle shares. So a gate read that
    // is open at the instant of a save refuses the save, and nothing about
    // how the read opens the file changes that. A read from a wait that
    // spins is how the gate lost a save for the product it was measuring
    // (#1865, #1788).
    //
    // The guarantee is the reader's, not this rule's. GateFile opens, reads
    // and closes, hands no stream out, and paces itself: a read of a path
    // starts at least GateFile.PollInterval after its last read of that path
    // closed, whoever calls it and however (GateFileTests feeds its clock
    // and counts its pauses). A read that goes through GateFile cannot camp
    // on a file, in any shape. What this rule holds is that every read does
    // go through GateFile. In the gate's project, outside GateFile.cs and
    // GateFileTests.cs (the reader and its own facts, whose holders are the
    // controls), it refuses:
    //   1. every member of System.IO.File and System.IO.FileInfo, called or
    //      handed on as a method group, that is not in the two lists of
    //      admitted members below. The lists name what opens nothing for
    //      reading: a look, a write, a delete, a time, a size. A member that
    //      is not named is refused, so a read nobody has thought of fails
    //      the rule without being named. File.Copy is not admitted: a copy
    //      reads its source, and the rule cannot see what the source is. A
    //      fixture is copied with GateFile.CopyFixture;
    //   2. the ways to a file's content that no list of one type's members
    //      closes, each by name: any new FileStream(...), whatever it is
    //      made from (a path or a handle) and whatever it shares; a
    //      StreamReader made from a path; XDocument.Load, XElement.Load,
    //      XmlDocument.Load or XmlReader.Create of a path, called or handed
    //      on as a method group;
    //   3. GateFile.HoldForTheFact anywhere but in a member AdmittedHolders
    //      names. It is the one way a stream is kept, for a fact whose
    //      subject is the hold. An entry whose member no longer holds a
    //      file fails the rule too;
    //   4. a GateFile.ReadPace made or named. The pace is the reader's own:
    //      a journey that brought its own would read at whatever pace it
    //      liked.
    // Behind the reader's pace stands a second line. A read that spins is
    // paced now and loses no save, but it is still a wait that should have
    // been GateFile.PollText or ExpectFileText, so the rule also refuses:
    //   5. a call to GateFile.TryReadText, TryReadBytes, ReadText,
    //      ReadFixture or CopyFixture that a call named SpinUntil runs: in
    //      a lambda handed to it, or in anything whose name stands in one
    //      of its arguments (the local function, method or property the
    //      call is in, or the local, field or property that a lambda
    //      holding the call is assigned to);
    //   6. one of those calls in a while, a do or a for that can end early,
    //      in the call's own function, with no Thread.Sleep, Task.Delay,
    //      Wait.UntilInputIsProcessed, GateFile.PollText or ExpectFileText
    //      anywhere in it;
    //   7. a GateFile method named and not called (a method group): a
    //      reader is called where it is used. nameof is no such reference.
    // The second line is not complete and does not need to be: what it
    // cannot follow (a read two members from the wait, a lambda handed to a
    // helper that spins, a loop made with goto) the reader paces all the
    // same. The planted rows that answer clean for those are kept as they
    // are.
    //
    // There is no allow-list of places and no exemption by path. The rule
    // once let a read through when its path was AppContext.BaseDirectory
    // combined with string constants, a fixture that travels with the test
    // binaries, and that exemption was the hole three times. A fixture is
    // read with GateFile.ReadFixture and copied with GateFile.CopyFixture,
    // which build the path under the base directory themselves and refuse,
    // when they run, a part that is rooted and a path that ends outside it.
    //
    // Everything is read by what it binds to, not by how it is written: an
    // alias, a using static, a namespace or global:: in front changes
    // nothing, and another type's member of the same name is not the one
    // meant. Where a call does not bind, the spelling of its type stands
    // in. Which overload a load or a StreamReader is comes from the first
    // parameter of the one it binds to: a string is a path, a stream or a
    // reader is not. SpinUntil alone is read by its name.
    //
    // What rule 4 does not see:
    //   a read through a type that is neither File, FileInfo, FileStream,
    //     StreamReader nor one of the four XML loaders: an XPathDocument or
    //     an XmlTextReader made from a path, an image or a bitmap made from
    //     one. Any type may take a path, and no list of types is closed;
    //   a read in GateFile.cs or GateFileTests.cs.
    // A write opens the file too, and is not this rule's subject: the
    // writes are admitted as the fact's own act on its own fixture. The
    // members FileInfo inherits and does not override (FullName, the times)
    // are FileSystemInfo's, which has no member that opens a file.

    /// <summary>The reader and its own facts: the two files of the gate's
    /// project rule 4 does not read.</summary>
    private static readonly string[] TheReaderAndItsFacts = ["GateFile.cs", "GateFileTests.cs"];

    /// <summary>The members of <c>System.IO.File</c> the gate may use, each
    /// with what it does. None opens a file to read it. Every other member
    /// is refused: to use one, add it here and say why it reads nothing, or
    /// go through GateFile.</summary>
    private static readonly Dictionary<string, string> AdmittedFileMembers = new(StringComparer.Ordinal)
    {
        ["Exists"] = "looks for the file in its directory and opens nothing",
        ["WriteAllText"] = "writes: a fixture before the app is launched, or the fact's own act",
        ["WriteAllBytes"] = "writes: the evidence copy of bytes the reader read",
        ["AppendAllText"] = "writes: a line of the run's own evidence",
        ["Delete"] = "deletes",
        ["GetLastWriteTimeUtc"] = "reads the file's time from its directory entry",
        ["SetLastWriteTimeUtc"] = "sets the file's time: a write of the fact's own",
    };

    /// <summary>The members of <c>System.IO.FileInfo</c> the gate may
    /// use.</summary>
    private static readonly Dictionary<string, string> AdmittedFileInfoMembers = new(StringComparer.Ordinal)
    {
        ["Length"] = "reads the file's size from its directory entry",
        ["Exists"] = "looks for the file in its directory and opens nothing",
        ["Name"] = "the last part of the path it was made from",
    };

    /// <summary>The members that may call <c>GateFile.HoldForTheFact</c>, by
    /// file and member, each with why it holds a file.</summary>
    private static readonly (string File, string Member, string Why)[] AdmittedHolders =
    [
        ("ShellAccessibilityTests.cs", "TrashCancellation_WhileStructuralLockIsHeld_IsReachableAndPreservesFocus",
            "holds a locked range of .slate/structural.lock so the product's trash preparation must wait while Cancel is pressed"),
    ];

    /// <summary>The loads that take a path where another overload takes a
    /// stream or a reader: the type, its namespace and the method. Which
    /// overload a call is comes from what it binds to.</summary>
    private static readonly (string Type, string Namespace, string Method)[] PathLoads =
    [
        ("XDocument", "System.Xml.Linq", "Load"),
        ("XElement", "System.Xml.Linq", "Load"),
        ("XmlDocument", "System.Xml", "Load"),
        ("XmlReader", "System.Xml", "Create"),
    ];

    /// <summary>GateFile's reads that open the file once each time they are
    /// called. PollText is not one: it is the pace.</summary>
    private static readonly HashSet<string> ReaderCalls =
        new(StringComparer.Ordinal) { "TryReadText", "TryReadBytes", "ReadText", "ReadFixture", "CopyFixture" };

    /// <summary>The one way a stream is kept.</summary>
    private const string TheHold = "HoldForTheFact";

    /// <summary>Every method GateFile has for a caller.</summary>
    private static readonly HashSet<string> GateFileMethods = new(ReaderCalls, StringComparer.Ordinal) { "PollText", TheHold };

    /// <summary>A floor under the calls on GateFile outside the reader's two
    /// files: 32 on 2026-11-16 (the journeys' own, the fixture reads and
    /// copies, the one hold, and the helpers every paced wait, log read and
    /// evidence copy goes through). Fewer means the rule lost sight of the
    /// reader, not that the gate reads less.</summary>
    private const int GateFileCallsAtLeast = 25;

    [Fact]
    public void TheGateReadsAppFilesThroughGateFileOnly()
    {
        TestProject gate = Walk.Value.Single(project => project.Name == GateProject);
        IReadOnlyList<ClockSite> refused = DirectReadsOfFiles(gate.Compilation, gate.Sources, FileIn(GateProject));
        Assert.True(
            refused.Count == 0,
            $"{refused.Count} places in the gate's project reach a file in a way rule 4 refuses. GateFile paces every read of a "
            + "path itself and hands no stream out, so the rule holds that every read goes through it. Outside GateFile.cs and "
            + "GateFileTests.cs it refuses: (1) every member of System.IO.File and System.IO.FileInfo, called or handed on, that "
            + $"is not admitted by name (File: {string.Join(", ", AdmittedFileMembers.Keys)}; FileInfo: "
            + $"{string.Join(", ", AdmittedFileInfoMembers.Keys)}): to use another, add it to the list with why it reads nothing, "
            + "or go through GateFile (ReadText, TryReadText, TryReadBytes, PollText, ReadFixture, CopyFixture); (2) any new "
            + "FileStream, a StreamReader made from a path, and XDocument.Load, XElement.Load, XmlDocument.Load or "
            + "XmlReader.Create of a path; (3) GateFile.HoldForTheFact outside the members AdmittedHolders names; (4) a "
            + "GateFile.ReadPace made or named; and, behind the reader's own pace, (5) a GateFile read that a call named "
            + "SpinUntil runs, (6) one in a loop with no pause in it, (7) a GateFile method named and not called:\n"
            + string.Join("\n", refused));

        IReadOnlyList<(string File, string Member)> stale = StaleHolders(
            [.. AdmittedHolders.Select(holder => (holder.File, holder.Member))], gate.Compilation, gate.Sources, FileIn(GateProject));
        Assert.True(
            stale.Count == 0,
            "AdmittedHolders names a member that no longer calls GateFile.HoldForTheFact. Take its entry out: an entry nobody "
            + "uses would admit the next member of that name:\n" + string.Join("\n", stale));

        int calls = GateFileCalls(gate.Compilation, gate.Sources, FileIn(GateProject));
        Assert.True(
            calls >= GateFileCallsAtLeast,
            $"rule 4 saw {calls} calls on GateFile in {GateProject}; it saw at least {GateFileCallsAtLeast} when the census "
            + "was written, so it has lost sight of the reader.");
    }

    /// <summary>An admitted holder that no longer holds is stale, and one
    /// that holds is not: the list cannot keep an entry for a member that
    /// has stopped calling <c>GateFile.HoldForTheFact</c>.</summary>
    [Fact]
    public void AnAdmittedHolderThatNoLongerHoldsIsStale()
    {
        (CSharpCompilation compilation, SyntaxTree tree) = PlantAFileRead(
            "holders",
            "void Holds(string path) { using FileStream held = GateFile.HoldForTheFact(path, FileAccess.ReadWrite); } "
            + "void HeldOnce(string path) { _ = GateFile.TryReadText(path); }");

        IReadOnlyList<(string File, string Member)> stale = StaleHolders(
            [("Planted.cs", "Holds"), ("Planted.cs", "HeldOnce"), ("Planted.cs", "Gone")], compilation, [tree], _ => "Planted.cs");

        Assert.Equal("Planted.cs HeldOnce; Planted.cs Gone", string.Join("; ", stale.Select(holder => $"{holder.File} {holder.Member}")));
    }

    /// <summary>Rule 4 on planted sources. A member of File or FileInfo is
    /// let through when it is admitted by name and refused when it is not,
    /// called or handed on, whether or not the rule has ever named it. A
    /// stream, a reader made from a path and an XML load of one are refused
    /// by name. The reader's hold is let through in the admitted member and
    /// refused in any other, and a pace of a journey's own is refused. Then
    /// the second line: the reader's own read in a spinning wait, in a loop
    /// that never pauses, and handed on as a method group. Each form is
    /// planted as it is usually written and again with its arguments named
    /// and out of order, and through an alias, a using static and its
    /// namespace: the answer is the same. The rows named "a limit" answer
    /// clean for a read the second line cannot follow, which the reader
    /// paces all the same.</summary>
    [Theory]
    [MemberData(nameof(PlantedFileReads))]
    public void TheFileReadRuleSeesAPlantedRead(string form, string planted, string expected)
    {
        (CSharpCompilation compilation, SyntaxTree tree) = PlantAFileRead(form, planted);

        string seen = string.Join(
            "; ",
            DirectReadsOfFiles(compilation, [tree], _ => "Planted.cs", holders: [("Planted.cs", "AdmittedHolder")])
                .Select(site => $"{site.Member}: refused"));
        if (seen.Length == 0)
        {
            seen = "clean";
        }
        Assert.True(expected == seen, $"{form}: expected {expected}, the rule answered {seen}");
    }

    /// <summary>A planted source beside a stand-in for the gate's reader,
    /// bound against the unit project's references. The stand-in is a tree
    /// of its own, as GateFile.cs is, and is not handed to the rule: only
    /// the planted source is read.</summary>
    private static (CSharpCompilation Compilation, SyntaxTree Tree) PlantAFileRead(string form, string planted)
    {
        CSharpCompilation unit = Walk.Value.Single(project => project.Name == UnitProject).Compilation;
        var options = (CSharpParseOptions)unit.SyntaxTrees.First().Options;
        SyntaxTree reader = CSharpSyntaxTree.ParseText(
            "namespace SlateWindows.Tests.Planted;\n"
            + "static class Notes { public static string ReadAllText(string path) => path; }\n"
            + "static class GateFile { public static string? TryReadText(string path) => path; "
            + "public static byte[]? TryReadBytes(string path) => null; public static string ReadText(string path) => path; "
            + "public static string ReadFixture(params string[] relativeParts) => string.Empty; "
            + "public static void CopyFixture(string destination, params string[] relativeParts) { } "
            + "public static FileStream HoldForTheFact(string path, FileAccess access) => null!; "
            + "public sealed class ReadPace { } public static string? TryReadText(string path, ReadPace? pace) => path; "
            + "public static string? PollText(string path, Func<string, bool> ready, TimeSpan timeout) => path; }\n",
            options,
            path: "PlantedGateFile.cs");
        // A planted source may open with one line of using directives: they
        // stand above the namespace, where an alias or a using static must.
        int members = planted.StartsWith("using ", StringComparison.Ordinal) ? planted.IndexOf('\n', StringComparison.Ordinal) + 1 : 0;
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            planted[..members] + "namespace SlateWindows.Tests.Planted;\nsealed class P {\n" + planted[members..] + "\n}\n",
            options,
            path: "Planted.cs");
        Assert.DoesNotContain(tree.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        CSharpCompilation compilation = unit.AddSyntaxTrees(reader, tree);
        Diagnostic[] unbound = [.. compilation.GetSemanticModel(reader).GetDiagnostics()
            .Concat(compilation.GetSemanticModel(tree).GetDiagnostics())
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        Assert.True(unbound.Length == 0, $"{form}: the planted source does not bind:\n" + string.Join("\n", unbound.Select(d => d.ToString())));
        return (compilation, tree);
    }

    public static TheoryData<string, string, string> PlantedFileReads() => new()
    {
        {
            "a read in a wait's lambda",
            "void F(string path) { Assert.True(SpinWait.SpinUntil(() => File.ReadAllText(path).Length > 0, 1000)); }",
            "F: refused"
        },
        {
            "a read in a loop",
            "void F(string path) { while (File.ReadAllBytes(path).Length == 0) { Thread.Yield(); } }",
            "F: refused"
        },
        {
            "a read in a local function a wait calls",
            "void F(string path) { string Read() => File.ReadAllText(path); Assert.True(SpinWait.SpinUntil(() => Read().Length > 0, 1000)); }",
            "Read: refused"
        },
        { "a single read", "void F(string path) { Assert.Equal(\"old\", File.ReadAllText(path)); }", "F: refused" },
        { "lines, read lazily", "void F(string path) { Assert.Empty(File.ReadLines(path)); }", "F: refused" },
        { "every line", "void F(string path) { Assert.Empty(File.ReadAllLines(path)); }", "F: refused" },
        { "an awaited read", "async Task F(string path) { Assert.Empty(await File.ReadAllTextAsync(path)); }", "F: refused" },
        { "File.OpenRead", "void F(string path) { using FileStream held = File.OpenRead(path); }", "F: refused" },
        { "File.OpenText", "void F(string path) { using StreamReader held = File.OpenText(path); }", "F: refused" },
        {
            "File.Open, sharing deletion or not",
            "void F(string path) { using FileStream held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }",
            "F: refused"
        },
        {
            "a stream that does not share deletion",
            "void F(string path) { using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); }",
            "F: refused"
        },
        {
            "a stream made by its target's type",
            "void F(string path) { using FileStream held = new(path, FileMode.Open); }",
            "F: refused"
        },
        {
            "a fixture's path kept in a local that is given it once",
            "void F() { string fixture = Path.Combine(AppContext.BaseDirectory, \"fixtures\", \"chords.json\"); _ = File.ReadAllText(fixture); }",
            "F: refused"
        },
        {
            "two reads in one member",
            "void F(string path) { _ = File.ReadAllText(path); _ = File.ReadAllBytes(path); }",
            "F: refused; F: refused"
        },
        {
            "a read handed on as a method group",
            "void F(string[] paths) { _ = paths.Select(File.ReadAllText).ToArray(); }",
            "F: refused"
        },
        { "a reader made from a path", "void F(string path) { using var reader = new StreamReader(path); }", "F: refused" },
        { "a file's own OpenRead", "void F(string path) { using FileStream held = new FileInfo(path).OpenRead(); }", "F: refused" },
        { "a file's own OpenText", "void F(string path) { using StreamReader held = new FileInfo(path).OpenText(); }", "F: refused" },
        {
            "a file's own Open",
            "void F(string path) { using FileStream held = new FileInfo(path).Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }",
            "F: refused"
        },
        { "a bare handle", "void F(string path) { using var held = File.OpenHandle(path); }", "F: refused" },
        { "a document loaded from a path", "void F(string path) { _ = System.Xml.Linq.XDocument.Load(path); }", "F: refused" },
        { "an element loaded from a path", "void F(string path) { _ = System.Xml.Linq.XElement.Load(path); }", "F: refused" },
        {
            "the base directory combined with a path that may be rooted",
            "void F(string notePath) { _ = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, notePath)); }",
            "F: refused"
        },
        {
            "a stream, whatever it shares",
            "void F(string path) { using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete); }",
            "F: refused"
        },
        {
            "the gate's reader in a spinning wait",
            "void F(string path) { Assert.True(SpinWait.SpinUntil(() => GateFile.TryReadText(path) == \"new\", 1000)); }",
            "F: refused"
        },
        {
            "the gate's reader in a local function a spinning wait calls",
            "void F(string path) { bool Ready() => GateFile.ReadText(path).Length > 0; Assert.True(SpinWait.SpinUntil(() => Ready(), 1000)); }",
            "Ready: refused"
        },
        {
            "the gate's reader in a local function handed to a spinning wait",
            "void F(string path) { bool Ready() => GateFile.TryReadBytes(path) is { Length: > 0 }; Assert.True(SpinWait.SpinUntil(Ready, 1000)); }",
            "Ready: refused"
        },
        {
            "a file held open in a spinning wait",
            "void F(string path) { Assert.True(SpinWait.SpinUntil(() => { using FileStream held = GateFile.HoldForTheFact(path, FileAccess.Read); "
            + "return held.Length > 0; }, 1000)); }",
            "F: refused"
        },
        {
            "the paced poll",
            "void F(string path) { Assert.NotNull(GateFile.PollText(path, text => text == \"new\", TimeSpan.FromSeconds(1))); }",
            "clean"
        },
        { "one read outside a wait", "void F(string path) { Assert.Equal(\"new\", GateFile.ReadText(path)); }", "clean" },
        {
            "a read in a lambda no wait runs",
            "void F(string[] paths) { _ = paths.Select(path => GateFile.ReadText(path)).ToArray(); }",
            "clean"
        },
        {
            "a reader over a stream someone else opened",
            "void F(Stream stream) { using var reader = new StreamReader(stream); }",
            "clean"
        },
        {
            "a fixture's document",
            "void F() { _ = System.Xml.Linq.XDocument.Load(Path.Combine(AppContext.BaseDirectory, \"fixtures\", \"MainWindow.xaml\")); }",
            "F: refused"
        },
        {
            "a fixture's path through a constant",
            "const string Chords = \"chords.json\"; void F() { _ = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, \"fixtures\", Chords)); }",
            "F: refused"
        },
        {
            "a fixture's path in a local that is assigned again",
            "void F(string other) { string fixture = Path.Combine(AppContext.BaseDirectory, \"chords.json\"); fixture = other; _ = File.ReadAllText(fixture); }",
            "F: refused"
        },
        {
            "a fixture's read",
            "void F() { _ = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, \"fixtures\", \"chords.json\")); }",
            "F: refused"
        },
        {
            "a reader made from a path given by name after the encoding",
            "void F(string path) { using var reader = new StreamReader(encoding: System.Text.Encoding.UTF8, path: path); }",
            "F: refused"
        },
        {
            "a reader made from a path with stream options",
            "void F(string path) { using var reader = new StreamReader(path, new FileStreamOptions()); }",
            "F: refused"
        },
        {
            "a fixture's reader with its path given by name after the encoding",
            "void F() { using var reader = new StreamReader(encoding: System.Text.Encoding.UTF8, path: Path.Combine(AppContext.BaseDirectory, \"fixtures\", \"chords.json\")); }",
            "F: refused"
        },
        {
            "a document loaded from a uri given by name after its options",
            "void F(string path) { _ = System.Xml.Linq.XDocument.Load(options: System.Xml.Linq.LoadOptions.None, uri: path); }",
            "F: refused"
        },
        {
            "an element loaded from a uri given by name after its options",
            "void F(string path) { _ = System.Xml.Linq.XElement.Load(options: System.Xml.Linq.LoadOptions.None, uri: path); }",
            "F: refused"
        },
        {
            "a fixture's document with its uri given by name after its options",
            "void F() { _ = System.Xml.Linq.XDocument.Load(options: System.Xml.Linq.LoadOptions.None, uri: Path.Combine(AppContext.BaseDirectory, \"fixtures\", \"MainWindow.xaml\")); }",
            "F: refused"
        },
        {
            "a document loaded from a stream someone else opened",
            "void F(Stream stream) { _ = System.Xml.Linq.XDocument.Load(stream); }",
            "clean"
        },
        {
            "a fixture's read with its path given by name after the encoding",
            "void F() { _ = File.ReadAllText(encoding: System.Text.Encoding.UTF8, path: Path.Combine(AppContext.BaseDirectory, \"fixtures\", \"chords.json\")); }",
            "F: refused"
        },
        {
            "a vault read with its path given by name after the encoding",
            "void F(string path) { _ = File.ReadAllText(encoding: System.Text.Encoding.UTF8, path: path); }",
            "F: refused"
        },
        {
            "a fixture's path combined by name, the base bound first and written second",
            "void F() { _ = File.ReadAllText(Path.Combine(path2: \"chords.json\", path1: AppContext.BaseDirectory)); }",
            "F: refused"
        },
        {
            "the base directory written first and bound second",
            "void F() { _ = File.ReadAllText(Path.Combine(path2: AppContext.BaseDirectory, path1: \"fixtures\")); }",
            "F: refused"
        },
        {
            "a part that may be rooted, given by name",
            "void F(string notePath) { _ = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, path2: notePath)); }",
            "F: refused"
        },
        {
            "a part that may be rooted, given by name before the base",
            "void F(string notePath) { _ = File.ReadAllText(Path.Combine(path2: notePath, path1: AppContext.BaseDirectory)); }",
            "F: refused"
        },
        {
            "a fixture's path of five parts",
            "void F() { _ = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, \"a\", \"b\", \"c\", \"d.json\")); }",
            "F: refused"
        },
        {
            "the parts handed over as an array",
            "void F() { _ = File.ReadAllText(Path.Combine(new[] { AppContext.BaseDirectory, \"a.json\" })); }",
            "F: refused"
        },
        {
            "the wait's condition given by name after its timeout",
            "void F(string path) { Assert.True(SpinWait.SpinUntil(timeout: TimeSpan.FromSeconds(1), condition: () => GateFile.TryReadText(path) != null)); }",
            "F: refused"
        },
        {
            "an XML reader made over a path",
            "void F(string path) { using var reader = System.Xml.XmlReader.Create(path); }",
            "F: refused"
        },
        {
            "an XML reader made over a path given by name after its settings",
            "void F(string path) { using var reader = System.Xml.XmlReader.Create(settings: null, inputUri: path); }",
            "F: refused"
        },
        {
            "an XML reader over a stream someone else opened",
            "void F(Stream stream) { using var reader = System.Xml.XmlReader.Create(stream); }",
            "clean"
        },
        {
            "an XML document loaded from a path",
            "void F(string path) { new System.Xml.XmlDocument().Load(path); }",
            "F: refused"
        },
        {
            "a document load handed on as a method group",
            "void F() { Func<string, System.Xml.Linq.XDocument> load = System.Xml.Linq.XDocument.Load; _ = load; }",
            "F: refused"
        },
        {
            "a file's own OpenRead handed on as a method group",
            "void F(FileInfo info) { Func<FileStream> open = info.OpenRead; _ = open; }",
            "F: refused"
        },
        {
            "a read through an alias of File",
            "using F = System.IO.File;\nvoid G(string path) { _ = F.ReadAllText(path); }",
            "G: refused"
        },
        {
            "a read through a using static of File",
            "using static System.IO.File;\nvoid F(string path) { _ = ReadAllText(path); }",
            "F: refused"
        },
        {
            "a read written with its namespace",
            "void F(string path) { _ = System.IO.File.ReadAllText(path); }",
            "F: refused"
        },
        {
            "a read written from the global namespace",
            "void F(string path) { _ = global::System.IO.File.ReadAllText(path); }",
            "F: refused"
        },
        {
            "a helper that forwards a path to a read",
            "static string Slurp(string path) => File.ReadAllText(path); void F(string path) { _ = Slurp(path); }",
            "Slurp: refused"
        },
        {
            "the gate's reader written with its namespace in a spinning wait",
            "void F(string path) { Assert.True(SpinWait.SpinUntil(() => SlateWindows.Tests.Planted.GateFile.TryReadText(path) != null, 1000)); }",
            "F: refused"
        },
        {
            "the gate's reader through a using static in a spinning wait",
            "using static SlateWindows.Tests.Planted.GateFile;\nvoid F(string path) { Assert.True(SpinWait.SpinUntil(() => TryReadText(path) != null, 1000)); }",
            "F: refused"
        },
        {
            "the gate's reader through an alias in a spinning wait",
            "using G = SlateWindows.Tests.Planted.GateFile;\nvoid F(string path) { Assert.True(SpinWait.SpinUntil(() => G.TryReadText(path) != null, 1000)); }",
            "F: refused"
        },
        {
            "the gate's reader in a wait written through a using static of SpinWait",
            "using static System.Threading.SpinWait;\nvoid F(string path) { Assert.True(SpinUntil(() => GateFile.TryReadText(path) != null, 1000)); }",
            "F: refused"
        },
        {
            "the gate's reader in a lambda kept in a local and handed to a spinning wait",
            "void F(string path) { Func<bool> ready = () => GateFile.TryReadText(path) != null; Assert.True(SpinWait.SpinUntil(ready, 1000)); }",
            "F: refused"
        },
        {
            "the gate's reader in a lambda kept in a local that no wait runs",
            "void F(string path) { Func<bool> ready = () => GateFile.TryReadText(path) != null; _ = ready(); }",
            "clean"
        },
        {
            "a base directory that is another type's",
            "static class AppContext { public static string BaseDirectory => \"vault\"; } void F() { _ = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, \"note.md\")); }",
            "F: refused"
        },
        {
            "a fixture's path in a local that a call writes to",
            "static void Other(out string path) { path = \"vault\"; } void F() { string fixture = Path.Combine(AppContext.BaseDirectory, \"chords.json\"); Other(out fixture); _ = File.ReadAllText(fixture); }",
            "F: refused"
        },
        {
            "a fixture's path in a local that a deconstruction writes to",
            "void F(string other) { string fixture = Path.Combine(AppContext.BaseDirectory, \"chords.json\"); (fixture, _) = (other, 0); _ = File.ReadAllText(fixture); }",
            "F: refused"
        },
        {
            "a file's own OpenRead on a file that may not be there",
            "void F(FileInfo? info) { using FileStream? held = info?.OpenRead(); }",
            "F: refused"
        },
        {
            "a stream made over a handle",
            "void F(Microsoft.Win32.SafeHandles.SafeFileHandle handle) { using var held = new FileStream(handle, FileAccess.Read); }",
            "F: refused"
        },
        {
            "a rooted constant combined after the base directory",
            "void F() { _ = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, @\"C:\\vault\\note.md\")); }",
            "F: refused"
        },
        {
            "constant parts that climb out of the base directory",
            "void F() { _ = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, \"..\", \"..\", \"vault\", \"note.md\")); }",
            "F: refused"
        },
        {
            "a fixture read through the gate's reader",
            "void F() { _ = GateFile.ReadFixture(\"fixtures\", \"chords.json\"); }",
            "clean"
        },
        {
            "a fixture's XML parsed from what the gate's reader read",
            "void F() { _ = System.Xml.Linq.XDocument.Parse(GateFile.ReadFixture(\"fixtures\", \"MainWindow.xaml\")); }",
            "clean"
        },
        {
            "the gate's fixture reader in a spinning wait",
            "void F() { Assert.True(SpinWait.SpinUntil(() => GateFile.ReadFixture(\"fixtures\", \"chords.json\").Length > 0, 1000)); }",
            "F: refused"
        },
        {
            "the gate's reader kept as a method group and called in a spinning wait",
            "void F(string path) { Func<string, string?> read = GateFile.TryReadText; Assert.True(SpinWait.SpinUntil(() => read(path) != null, 1000)); }",
            "F: refused"
        },
        {
            "the gate's reader handed to a call as a method group",
            "void F(string[] paths) { _ = paths.Select(GateFile.ReadText).ToArray(); }",
            "F: refused"
        },
        {
            "the gate's reader in a collection of delegates",
            "void F() { Func<string, string?>[] readers = [GateFile.TryReadText]; _ = readers; }",
            "F: refused"
        },
        {
            "the gate's reader returned as a method group",
            "Func<string, string?> F() => GateFile.TryReadText;",
            "F: refused"
        },
        {
            "the gate's reader cast to a delegate",
            "void F() { var read = (Func<string, string?>)GateFile.TryReadText; _ = read; }",
            "F: refused"
        },
        {
            "the gate's poll handed on as a method group",
            "void F() { Func<string, Func<string, bool>, TimeSpan, string?> poll = GateFile.PollText; _ = poll; }",
            "F: refused"
        },
        {
            "the gate's reader named and not called",
            "void F() { _ = nameof(GateFile.ReadText); }",
            "clean"
        },
        {
            "the gate's reader in a forwarding lambda kept in a local and called in a spinning wait",
            "void F(string path) { Func<string, string?> read = p => GateFile.TryReadText(p); Assert.True(SpinWait.SpinUntil(() => read(path) != null, 1000)); }",
            "F: refused"
        },
        {
            "the gate's reader in a lambda a local is given after its declaration",
            "void F(string path) { Func<string, string?> read; read = p => GateFile.TryReadText(p); Assert.True(SpinWait.SpinUntil(() => read(path) != null, 1000)); }",
            "F: refused"
        },
        {
            "the gate's reader in a lambda kept in a field and called in a spinning wait",
            "static readonly Func<string, string?> Read = p => GateFile.TryReadText(p); void F(string path) { Assert.True(SpinWait.SpinUntil(() => Read(path) != null, 1000)); }",
            "<member>: refused"
        },
        {
            "the gate's reader in a helper method a spinning wait calls",
            "static string? Slurp(string path) => GateFile.TryReadText(path); void F(string path) { Assert.True(SpinWait.SpinUntil(() => Slurp(path) != null, 1000)); }",
            "Slurp: refused"
        },
        {
            "the gate's reader in a method handed to a spinning wait",
            "bool Ready() => GateFile.TryReadText(\"note.md\") != null; void F() { Assert.True(SpinWait.SpinUntil(Ready, 1000)); }",
            "Ready: refused"
        },
        {
            "the gate's reader in a property a spinning wait reads",
            "string? Now => GateFile.TryReadText(\"note.md\"); void F() { Assert.True(SpinWait.SpinUntil(() => Now != null, 1000)); }",
            "Now: refused"
        },
        {
            "the gate's reader two helpers away from a spinning wait",
            "static string? Inner(string path) => GateFile.TryReadText(path); static string? Outer(string path) => Inner(path); void F(string path) { Assert.True(SpinWait.SpinUntil(() => Outer(path) != null, 1000)); }",
            "clean"
        },
        {
            "a helper that reads, called outside any wait",
            "static string? Slurp(string path) => GateFile.TryReadText(path); void F(string path) { _ = Slurp(path); }",
            "clean"
        },
        {
            "the gate's reader as the condition of a while with no pause",
            "void F(string path) { while (GateFile.TryReadText(path) is null) { } }",
            "F: refused"
        },
        {
            "the gate's reader in a for with no end and no pause",
            "void F(string path) { for (;;) { if (GateFile.TryReadText(path) is not null) { break; } } }",
            "F: refused"
        },
        {
            "the gate's reader as the condition of a do with no pause",
            "void F(string path) { do { } while (GateFile.TryReadText(path) is null); }",
            "F: refused"
        },
        {
            "the gate's reader in a loop that only spins",
            "void F(string path) { var spinner = new SpinWait(); while (GateFile.TryReadText(path) is null) { spinner.SpinOnce(); } }",
            "F: refused"
        },
        {
            "the gate's reader in a loop with no pause, on another thread",
            "void F(string path) { _ = Task.Run(() => { while (GateFile.TryReadText(path) is null) { } }); }",
            "F: refused"
        },
        {
            "the gate's reader in a loop that pauses",
            "void F(string path) { while (GateFile.TryReadText(path) is null) { Thread.Sleep(100); } }",
            "clean"
        },
        {
            "each of several files read once in a foreach",
            "void F(string[] paths) { foreach (string path in paths) { _ = GateFile.ReadText(path); } }",
            "clean"
        },
        {
            "each of several files read once in a counted for",
            "void F(string[] paths) { for (int i = 0; i < paths.Length; i++) { _ = GateFile.ReadText(paths[i]); } }",
            "clean"
        },
        {
            "several files read each pass of a loop that pauses",
            "void F(string[] paths) { while (true) { foreach (string path in paths) { if (GateFile.TryReadText(path) is not null) { return; } } Thread.Sleep(100); } }",
            "clean"
        },
        {
            "one read on another thread",
            "void F(string path) { _ = Task.Run(() => GateFile.ReadText(path)); }",
            "clean"
        },
        {
            "a read on a timer's tick",
            "void F(string path) { using var timer = new System.Threading.Timer(_ => GateFile.TryReadText(path), null, 0, 1); }",
            "clean"
        },
        {
            "a limit: a lambda that reads, handed to a helper that spins on it",
            "static bool Spin(Func<bool> ready) => SpinWait.SpinUntil(ready, 1000); "
            + "void F(string path) { Assert.True(Spin(() => GateFile.TryReadText(path) != null)); }",
            "clean"
        },
        {
            "a limit: a lambda that reads, copied to a second local that a spinning wait runs",
            "void F(string path) { Func<bool> first = () => GateFile.TryReadText(path) != null; Func<bool> second = first; "
            + "Assert.True(SpinWait.SpinUntil(second, 1000)); }",
            "clean"
        },
        {
            "a limit: a loop made with goto",
            "void F(string path) { again: if (GateFile.TryReadText(path) is null) { goto again; } }",
            "clean"
        },
        {
            "the file's times, read and set",
            "void F(string path) { File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path)); }",
            "clean"
        },
        {
            "bytes written and a line appended",
            "void F(string path) { File.WriteAllBytes(path, []); File.AppendAllText(path, \"line\"); }",
            "clean"
        },
        {
            "a file's size",
            "void F(string path) { _ = new FileInfo(path).Length; }",
            "clean"
        },
        {
            "what a file's entry says of it",
            "void F(FileInfo info) { _ = info.Exists; _ = info.LastWriteTimeUtc; _ = info.Name; _ = info.FullName; }",
            "clean"
        },
        {
            "an admitted member handed on as a method group",
            "void F(string[] paths) { _ = paths.Where(File.Exists).ToArray(); }",
            "clean"
        },
        {
            "a copy, which reads its source",
            "void F(string path) { File.Copy(path, path + \".bak\"); }",
            "F: refused"
        },
        {
            "a member of File the rule never named: OpenWrite",
            "void F(string path) { using FileStream held = File.OpenWrite(path); }",
            "F: refused"
        },
        {
            "a member of File the rule never named: Replace",
            "void F(string path) { File.Replace(path, path + \".new\", null); }",
            "F: refused"
        },
        {
            "a member of File the rule never named: Move",
            "void F(string path) { File.Move(path, path + \".moved\"); }",
            "F: refused"
        },
        {
            "every byte read asynchronously",
            "async Task F(string path) { _ = await File.ReadAllBytesAsync(path); }",
            "F: refused"
        },
        {
            "lines read asynchronously",
            "void F(string path) { _ = File.ReadLinesAsync(path); }",
            "F: refused"
        },
        {
            "a member that is not admitted, handed on as a method group",
            "void F(string[] paths) { _ = paths.Select(File.GetAttributes).ToArray(); }",
            "F: refused"
        },
        {
            "a file's own CopyTo",
            "void F(FileInfo info) { _ = info.CopyTo(info.FullName + \".bak\"); }",
            "F: refused"
        },
        {
            "a file's own OpenWrite handed on as a method group",
            "void F(FileInfo info) { Func<FileStream> open = info.OpenWrite; _ = open; }",
            "F: refused"
        },
        {
            "a file held by a member the rule does not admit",
            "void F(string path) { using FileStream held = GateFile.HoldForTheFact(path, FileAccess.ReadWrite); }",
            "F: refused"
        },
        {
            "a file held by the member the rule admits",
            "void AdmittedHolder(string path) { using FileStream held = GateFile.HoldForTheFact(path, FileAccess.ReadWrite); }",
            "clean"
        },
        {
            "a fixture copied through the reader",
            "void F(string path) { GateFile.CopyFixture(path, \"fixtures\", \"ieee.csl\"); }",
            "clean"
        },
        {
            "a pace of a journey's own",
            "void F(string path) { _ = GateFile.TryReadText(path, new GateFile.ReadPace()); }",
            "F: refused"
        },
        {
            "a pace of a journey's own, made by its target's type",
            "void F(string path) { _ = GateFile.TryReadText(path, new()); }",
            "F: refused"
        },
        {
            "a pace kept in a local",
            "void F(string path) { GateFile.ReadPace? pace = null; _ = GateFile.TryReadText(path, pace); }",
            "F: refused"
        },
        { "another type's ReadAllText", "void F(string path) { _ = Notes.ReadAllText(path); }", "clean" },
        { "a write, a delete and a look", "void F(string path) { File.WriteAllText(path, \"new\"); _ = File.Exists(path); File.Delete(path); }", "clean" },
    };

    /// <summary>Rule 4: every place in <paramref name="sources"/> that
    /// reaches a file in a way the rule refuses. <paramref name="holders"/>
    /// are the members that may call <c>GateFile.HoldForTheFact</c>, the
    /// rule's own list when none is given.</summary>
    internal static IReadOnlyList<ClockSite> DirectReadsOfFiles(
        CSharpCompilation compilation,
        IReadOnlyList<SyntaxTree> sources,
        Func<SyntaxTree, string> fileOf,
        IReadOnlyCollection<(string File, string Member)>? holders = null)
    {
        holders ??= [.. AdmittedHolders.Select(holder => (holder.File, holder.Member))];
        HashSet<string> fileMembers = MemberNamesOf(compilation, "System.IO.File");
        HashSet<string> fileInfoMembers = MemberNamesOf(compilation, "System.IO.FileInfo");
        List<ClockSite> refused = [];
        var spinning = new SpinningWaits(compilation, sources);
        foreach (SyntaxTree tree in sources)
        {
            string file = fileOf(tree);
            if (TheReaderAndItsFacts.Contains(file))
            {
                continue;
            }
            SemanticModel? model = null;
            void Refuse(SyntaxNode at) =>
                refused.Add(new ClockSite(file, ClockSyntax.MemberOf(at), LineOf(at), TextOf(at)));
            foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
            {
                switch (node)
                {
                    // The reader's pace, named as a type.
                    case SimpleNameSyntax { Identifier.ValueText: "ReadPace" } pace:
                        if (IsTheReadersPace(pace, model ??= spinning.ModelOf(tree)))
                        {
                            Refuse(pace);
                        }
                        break;
                    // A member named: called, or handed on as a method
                    // group.
                    case SimpleNameSyntax named when Reference(named) is { } reference:
                        string member = named.Identifier.ValueText;
                        bool ofAFile = fileMembers.Contains(member) || fileInfoMembers.Contains(member);
                        bool aLoad = PathLoads.Any(load => load.Method == member);
                        bool ofGateFile = GateFileMethods.Contains(member);
                        if (!ofAFile && !aLoad && !ofGateFile)
                        {
                            break;
                        }
                        SemanticModel bound = model ??= spinning.ModelOf(tree);
                        if ((ofAFile && IsAFileMemberNotAdmitted(reference, member, bound))
                            || (ofGateFile && IsAGateFileMethodGroup(reference, bound)))
                        {
                            Refuse(reference);
                        }
                        else if (aLoad && PathLoads.Any(load =>
                            load.Method == member && ClockSyntax.IsMemberOf(reference, bound, load.Type, load.Namespace)))
                        {
                            // A load is a read when the overload it binds to
                            // takes a path; over a stream or a reader that
                            // someone else opened it is not.
                            bool ofAPath = reference.Parent is InvocationExpressionSyntax called && called.Expression == reference
                                ? ReadsAPath(called, called.ArgumentList, bound)
                                : MayTakeAPath(reference, bound);
                            if (ofAPath)
                            {
                                Refuse(reference);
                            }
                        }
                        break;
                    case InvocationExpressionSyntax call
                        when ClockSyntax.NameCalled(call.Expression) is { } name && (name == TheHold || ReaderCalls.Contains(name)):
                        model ??= spinning.ModelOf(tree);
                        if (!IsOnGateFile(call, model))
                        {
                            break;
                        }
                        if (name == TheHold
                            ? !holders.Contains((file, ClockSyntax.MemberOf(call)))
                            : spinning.Run(call) || StandsInALoopThatNeverPauses(call))
                        {
                            Refuse(call);
                        }
                        break;
                    case BaseObjectCreationExpressionSyntax creation:
                        model ??= spinning.ModelOf(tree);
                        if (Creates(creation, model, "FileStream")
                            || (Creates(creation, model, "StreamReader") && ReadsAPath(creation, creation.ArgumentList, model))
                            || (creation is ImplicitObjectCreationExpressionSyntax
                                && model.GetTypeInfo(creation).Type is { Name: "ReadPace", ContainingType.Name: "GateFile" }))
                        {
                            Refuse(creation);
                        }
                        break;
                }
            }
        }
        return refused;
    }

    /// <summary>The admitted holders that no longer call
    /// <c>GateFile.HoldForTheFact</c>, in the order given.</summary>
    internal static IReadOnlyList<(string File, string Member)> StaleHolders(
        IReadOnlyList<(string File, string Member)> admitted,
        CSharpCompilation compilation,
        IReadOnlyList<SyntaxTree> sources,
        Func<SyntaxTree, string> fileOf)
    {
        HashSet<(string File, string Member)> holding = [];
        foreach (SyntaxTree tree in sources)
        {
            SemanticModel? model = null;
            foreach (InvocationExpressionSyntax call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (ClockSyntax.NameCalled(call.Expression) == TheHold && IsOnGateFile(call, model ??= ShellCompilation.ModelOf(compilation, tree)))
                {
                    holding.Add((fileOf(tree), ClockSyntax.MemberOf(call)));
                }
            }
        }
        return [.. admitted.Where(holder => !holding.Contains(holder))];
    }

    /// <summary>The names of a type's members, by its metadata name. The
    /// rule reads every use of one of these names and asks what it binds
    /// to.</summary>
    private static HashSet<string> MemberNamesOf(CSharpCompilation compilation, string type) =>
        compilation.GetTypeByMetadataName(type) is { } found
            ? new HashSet<string>(found.MemberNames, StringComparer.Ordinal)
            : throw new InvalidOperationException($"{type} is not in the compilation, so rule 4 cannot tell its members.");

    /// <summary>Whether a reference is to a member of
    /// <c>System.IO.File</c> or <c>System.IO.FileInfo</c> that is not on
    /// that type's admitted list, by the member it binds to; where it does
    /// not bind, by the last name of its receiver. A member FileInfo
    /// inherits is FileSystemInfo's and is not one.</summary>
    private static bool IsAFileMemberNotAdmitted(ExpressionSyntax reference, string member, SemanticModel model)
    {
        SymbolInfo info = model.GetSymbolInfo(reference);
        string? owner = (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is { } symbol
            ? symbol.ContainingType is { Name: "File" or "FileInfo" } type && type.ContainingNamespace?.ToDisplayString() == "System.IO"
                ? type.Name
                : null
            : reference is MemberAccessExpressionSyntax { Expression: var receiver }
                ? receiver.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().LastOrDefault()?.Identifier.ValueText
                : null;
        return owner switch
        {
            "File" => !AdmittedFileMembers.ContainsKey(member),
            "FileInfo" => !AdmittedFileInfoMembers.ContainsKey(member),
            _ => false,
        };
    }

    /// <summary>Whether a name is the reader's pace, <c>GateFile.ReadPace</c>,
    /// by the type it binds to; where it does not bind, by the name in
    /// front of it.</summary>
    private static bool IsTheReadersPace(SimpleNameSyntax name, SemanticModel model)
    {
        SymbolInfo info = model.GetSymbolInfo(name);
        if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is { } symbol)
        {
            return (symbol as INamedTypeSymbol ?? symbol.ContainingType) is { Name: "ReadPace", ContainingType.Name: "GateFile" };
        }
        return name.Parent switch
        {
            QualifiedNameSyntax { Left: var left } => left.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().LastOrDefault()?.Identifier.ValueText == "GateFile",
            MemberAccessExpressionSyntax { Expression: var receiver } =>
                receiver.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().LastOrDefault()?.Identifier.ValueText == "GateFile",
            _ => false,
        };
    }

    /// <summary>The whole reference a member's name is the end of:
    /// <c>File.ReadAllText</c> for its <c>ReadAllText</c>,
    /// <c>.OpenRead</c> after a <c>?</c>, the bare name where no type is
    /// written (a using static). Null for a name that is something else (a
    /// declaration, the left of a longer access).</summary>
    private static ExpressionSyntax? Reference(SimpleNameSyntax name) => name.Parent switch
    {
        MemberAccessExpressionSyntax access when access.Name == name => access,
        MemberBindingExpressionSyntax binding when binding.Name == name => binding,
        MemberAccessExpressionSyntax or QualifiedNameSyntax or MemberBindingExpressionSyntax => null,
        _ => name,
    };

    /// <summary>The methods or constructors a call, a creation or a method
    /// group binds to: one where it binds, its candidates where it does
    /// not, none where nothing is known.</summary>
    private static IMethodSymbol[] BoundTo(SyntaxNode call, SemanticModel model)
    {
        SymbolInfo info = model.GetSymbolInfo(call);
        return info.Symbol is IMethodSymbol one ? [one] : [.. info.CandidateSymbols.OfType<IMethodSymbol>()];
    }

    private static bool TakesAPathFirst(IMethodSymbol method) =>
        method.Parameters is [{ Type.SpecialType: SpecialType.System_String }, ..];

    /// <summary>Whether a call or a creation reads a path: the first
    /// parameter of the method or constructor it binds to is a string. An
    /// overload whose first parameter is a stream or a reader reads no
    /// path, and the order the arguments are written in does not come into
    /// it. Where the call binds to no one overload it is read as written:
    /// by the argument named path, uri, inputUri or filename, or the first
    /// positional one, and it reads a path unless that argument is known
    /// not to be a string.</summary>
    private static bool ReadsAPath(SyntaxNode call, ArgumentListSyntax? arguments, SemanticModel model)
    {
        IMethodSymbol[] bound = BoundTo(call, model);
        if (bound is [var method])
        {
            return TakesAPathFirst(method);
        }
        if (bound.Length > 1 && !bound.Any(TakesAPathFirst))
        {
            return false;
        }
        ExpressionSyntax? path = arguments?.Arguments
                .FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText is "path" or "uri" or "inputUri" or "filename")?.Expression
            ?? arguments?.Arguments.FirstOrDefault(argument => argument.NameColon is null)?.Expression;
        return path is null || model.GetTypeInfo(path).Type is not { TypeKind: not TypeKind.Error, SpecialType: not SpecialType.System_String };
    }

    /// <summary>Whether a method group may be the overload that takes a
    /// path: it is, where it binds to that one or to nothing known.</summary>
    private static bool MayTakeAPath(ExpressionSyntax group, SemanticModel model) =>
        BoundTo(group, model) is var bound && (bound.Length == 0 || bound.Any(TakesAPathFirst));

    private static bool Creates(BaseObjectCreationExpressionSyntax creation, SemanticModel model, string type) =>
        model.GetTypeInfo(creation).Type is { } made && made.TypeKind != TypeKind.Error
            ? made.Name == type && made.ContainingNamespace?.ToDisplayString() == "System.IO"
            : creation is ObjectCreationExpressionSyntax { Type: var written }
                && written.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().LastOrDefault()?.Identifier.ValueText == type;

    /// <summary>Whether a call is made on GateFile, by the type it binds to
    /// (GateFile in any namespace, so an alias, a using static and a
    /// namespace in front are the same call); where it does not bind, by
    /// the last name of its receiver.</summary>
    private static bool IsOnGateFile(InvocationExpressionSyntax call, SemanticModel model)
    {
        SymbolInfo info = model.GetSymbolInfo(call);
        if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is { } symbol)
        {
            return symbol.ContainingType?.Name == "GateFile";
        }
        return call.Expression is MemberAccessExpressionSyntax { Expression: var receiver }
            && receiver.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().LastOrDefault()?.Identifier.ValueText == "GateFile";
    }

    /// <summary>Whether a GateFile method is named without being called: a
    /// method group, by the operation it binds to. A call is not one, and
    /// neither is the name inside <c>nameof</c>. Where the reference binds
    /// to no operation, its symbol stands in, and where it has none, the
    /// spelling of its receiver.</summary>
    private static bool IsAGateFileMethodGroup(ExpressionSyntax reference, SemanticModel model)
    {
        if (reference.Parent is InvocationExpressionSyntax called && called.Expression == reference)
        {
            return false;
        }
        if (model.GetOperation(reference) is IMethodReferenceOperation named)
        {
            return named.Method.ContainingType?.Name == "GateFile";
        }
        if (reference.Ancestors().OfType<InvocationExpressionSyntax>()
            .Any(around => around.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }))
        {
            return false;
        }
        SymbolInfo info = model.GetSymbolInfo(reference);
        if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is { } symbol)
        {
            return symbol is IMethodSymbol && symbol.ContainingType?.Name == "GateFile";
        }
        return reference is MemberAccessExpressionSyntax { Expression: var receiver }
            && receiver.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().LastOrDefault()?.Identifier.ValueText == "GateFile";
    }

    /// <summary>What makes a pass of a loop take time: a sleep, a delay, or
    /// the gate's own paced poll.</summary>
    private static readonly HashSet<string> Pauses =
        new(StringComparer.Ordinal) { "Sleep", "Delay", "UntilInputIsProcessed", "PollText", "ExpectFileText" };

    /// <summary>Whether a call stands in a loop that never pauses: a while,
    /// a do or a for that can end early, in the call's own function, and
    /// no loop statement around the call in that function holds a pause. A
    /// foreach, and a for that only counts, go over their files once.</summary>
    private static bool StandsInALoopThatNeverPauses(SyntaxNode call)
    {
        if (!ClockSyntax.StandsInAPoll(call, foreachIsAPoll: false))
        {
            return false;
        }
        foreach (SyntaxNode ancestor in call.Ancestors())
        {
            switch (ancestor)
            {
                case WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax:
                    if (ancestor.DescendantNodes().OfType<InvocationExpressionSyntax>()
                        .Any(inner => ClockSyntax.NameCalled(inner.Expression) is { } pause && Pauses.Contains(pause)))
                    {
                        return false;
                    }
                    break;
                case AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax:
                    return true;
            }
        }
        return true;
    }

    /// <summary>What the spinning waits of a set of sources run. A spinning
    /// wait is a call named SpinUntil. It runs a call that stands in a
    /// lambda handed to it, and a call in anything whose name stands in one
    /// of its arguments: the local function, method or property the call is
    /// in, or the local, field or property that a lambda holding the call
    /// is assigned to. One member is followed, not the chain of its
    /// callers.</summary>
    private sealed class SpinningWaits(CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources)
    {
        private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];
        private Dictionary<string, List<SimpleNameSyntax>>? _named;

        public SemanticModel ModelOf(SyntaxTree tree) =>
            _models.TryGetValue(tree, out SemanticModel? model) ? model : _models[tree] = ShellCompilation.ModelOf(compilation, tree);

        /// <summary>Whether a spinning wait runs <paramref name="call"/>.</summary>
        public bool Run(SyntaxNode call)
        {
            SemanticModel model = ModelOf(call.SyntaxTree);
            foreach (SyntaxNode ancestor in call.Ancestors())
            {
                switch (ancestor)
                {
                    case AnonymousFunctionExpressionSyntax lambda:
                        if (IsHandedToSpinUntil(lambda) || (HolderOf(lambda, model) is { } holder && Names(holder)))
                        {
                            return true;
                        }
                        break;
                    case LocalFunctionStatementSyntax local:
                        if (model.GetDeclaredSymbol(local) is { } declared && Names(declared))
                        {
                            return true;
                        }
                        break;
                    case BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax:
                        return model.GetDeclaredSymbol(ancestor) is { } member && Names(member);
                    case MemberDeclarationSyntax:
                        return false;
                }
            }
            return false;
        }

        /// <summary>The local, field or property a lambda is assigned to,
        /// where it is declared or later.</summary>
        private static ISymbol? HolderOf(AnonymousFunctionExpressionSyntax lambda, SemanticModel model)
        {
            ExpressionSyntax kept = ClockSyntax.Outermost(lambda);
            ISymbol? holder = kept.Parent switch
            {
                EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator } => model.GetDeclaredSymbol(declarator),
                AssignmentExpressionSyntax assignment when assignment.Right == kept => model.GetSymbolInfo(assignment.Left).Symbol,
                _ => null,
            };
            return holder is ILocalSymbol or IFieldSymbol or IPropertySymbol ? holder : null;
        }

        /// <summary>Whether a spinning wait names <paramref name="holder"/>
        /// in one of its arguments.</summary>
        private bool Names(ISymbol holder) =>
            (_named ??= NamedInSpinningWaits()).TryGetValue(holder.Name, out List<SimpleNameSyntax>? named)
            && named.Any(name => SymbolEqualityComparer.Default.Equals(Declared(ModelOf(name.SyntaxTree).GetSymbolInfo(name).Symbol), holder));

        private static ISymbol? Declared(ISymbol? symbol) => symbol switch
        {
            IMethodSymbol method => (method.ReducedFrom ?? method).OriginalDefinition,
            null => null,
            _ => symbol.OriginalDefinition,
        };

        /// <summary>Every name in an argument of a call named SpinUntil, by
        /// its text.</summary>
        private Dictionary<string, List<SimpleNameSyntax>> NamedInSpinningWaits()
        {
            Dictionary<string, List<SimpleNameSyntax>> names = new(StringComparer.Ordinal);
            foreach (SyntaxTree tree in sources)
            {
                foreach (InvocationExpressionSyntax wait in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (ClockSyntax.NameCalled(wait.Expression) != "SpinUntil")
                    {
                        continue;
                    }
                    foreach (SimpleNameSyntax name in wait.ArgumentList.DescendantNodes().OfType<SimpleNameSyntax>())
                    {
                        if (!names.TryGetValue(name.Identifier.ValueText, out List<SimpleNameSyntax>? named))
                        {
                            names[name.Identifier.ValueText] = named = [];
                        }
                        named.Add(name);
                    }
                }
            }
            return names;
        }
    }

    private static bool IsHandedToSpinUntil(ExpressionSyntax handed) =>
        ClockSyntax.TakenBy(ClockSyntax.Outermost(handed)) is InvocationExpressionSyntax wait
        && ClockSyntax.NameCalled(wait.Expression) == "SpinUntil";

    /// <summary>The calls made on GateFile outside the reader's two
    /// files.</summary>
    private static int GateFileCalls(CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf) => sources
        .Where(tree => !TheReaderAndItsFacts.Contains(fileOf(tree)))
        .Sum(tree =>
        {
            SemanticModel? model = null;
            return tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Count(call =>
                ClockSyntax.NameCalled(call.Expression) is { } name
                && GateFileMethods.Contains(name)
                && IsOnGateFile(call, model ??= ShellCompilation.ModelOf(compilation, tree)));
        });

    // ---- Rule 5 (#2150): a park outlasts its fact, and every path releases it ----
    //
    // A park is a wait with a bound whose answer is discarded, or a wait
    // with no time limit, on a thread other than its fact's. Rule 5 reads
    // one as a wait (by the method's symbol: ManualResetEventSlim,
    // SemaphoreSlim and CountdownEvent's Wait, Task.Wait and Task.WaitAll,
    // WaitHandle.WaitOne and WaitAll, Barrier.SignalAndWait, Thread.Join,
    // SpinWait.SpinUntil, and Parks.Hold as a wait on its first argument)
    // with a bound argument whose answer is not used (a hold that names
    // none waits Parks.Bound), or
    // with no time limit (below), and whose innermost function is
    // none of: a fact's own body (an attribute deriving from xUnit's
    // FactAttribute); a lambda handed as the body to StaThread.Run or
    // RunPumped, or to a member that hands its own delegate parameter to one
    // of them (one level); a lambda handed to PumpedDispatcher.Run or to an
    // xUnit Assert method; a lambda handed as the journey or the teardown to
    // the gate's GateJourney.Run, which runs both on the calling thread, when
    // the call itself stands where no park does (#1955); a method that
    // implements IDisposable.Dispose or
    // IAsyncDisposable.DisposeAsync. Everything else is a park: a seam
    // lambda, a worker, a local function, a member of a double.
    //
    // An answer is used when it reaches an Assert argument, a throw or a
    // fault the expiry hands back (a lambda returning an Exception), a loop
    // condition whose exit path counts, an if or ?: through the expiry's
    // path, a local followed to its reads, a record (a local an Assert in
    // its declaring function reads, or a field or property of a test-assembly
    // type, which 5d holds to its holders), a return followed to every call,
    // or a test member's parameter; five steps at most. A path that
    // branches (an if, a switch, a try and its catches, a loop body that may
    // not run, the arms of a ?: or a switch expression, the right side of
    // &&, ||, ?? and ?.) counts only when every branch it reaches counts; a
    // goto fails it.
    //
    // 5a: a park's bound folds to exactly its project's park bound
    //     (Parks.Bound in the unit project, GateParkBound in the gate's).
    // 5b: every StaThread budget plus its unwind grace is below Parks.Bound,
    //     every bounded Thread.Join in the gate project is below
    //     GateParkBound, and each park bound plus 2 min is at or under the
    //     hang dump of every workflow step that runs its project.
    //
    // A wait with no time limit (#2168): an overload with no timeout
    // (Wait(), Wait(token), WaitOne(), Join(), SignalAndWait(),
    // SpinUntil(condition), Task.WaitAll(tasks)), or a bound that folds to
    // Timeout.Infinite, InfiniteTimeSpan or any negative. It never runs out,
    // so in a park's scope it is a park whatever reads its answer: 5a names
    // it until it waits with the park bound. Only UntimedParkPins could
    // hold one; it is empty and takes no new entry. An entry
    // names its member, its wait and its gate, the wait and the gate as
    // their tokens with no trivia (TokensOf): 5a counts the parks of each
    // member and wait, and 5c lets a park go only where an entry names its
    // member, its wait and its gate. 5c reads its gate as any park's; it
    // has no expiry for 5d to hold, and 5e leaves it to 5a. A bound that
    // folds to zero is a poll, which never parks.
    //
    // An await (#2168): rule 5 reads each arm of its operand, under
    // parentheses, casts and ConfigureAwait and on either side of a ?:. An
    // arm never runs out when it is a TaskCompletionSource's Task,
    // Task.WaitAsync with a token only, SemaphoreSlim.WaitAsync with no
    // timeout, a WaitAsync or Task.Delay whose bound folds to no limit,
    // Task.WhenAll with such a task among its tasks (it ends only once all
    // have), or Task.WhenAny of such tasks only, handed one by one or as
    // the elements of an array or a collection expression written in the
    // call. A spread and a list built with new are other work. An await
    // with such an arm is an untimed park, as such a wait is: 5a names it
    // by its member and its operand's tokens (AwaitKeyOf) until it waits
    // with the park bound, and 5c reads the Task or the semaphore an arm waits on. Only
    // UntimedAwaitPins could hold one; it is empty and takes no new entry.
    // A timed Task.WaitAsync throws when it runs
    // out, so its answer is used; it parks only where a catch in its own
    // function swallows the expiry (no filter; every exception, Exception
    // or TimeoutException; no throw in its block), and then 5a holds its
    // bound to the park bound. Three other shapes that swallow the expiry
    // are not read: ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing),
    // a catch with a filter, and a catch of another base type of
    // TimeoutException, such as SystemException. A timed
    // SemaphoreSlim.WaitAsync is not read, and 5d and 5e read no await.
    //
    // What rule 5 does not prove. It reads shapes, not runs: a bound past
    // every budget is a margin for a plain fact, not a proof. Its scope is by
    // symbol, so a new helper that runs a lambda on the fact's thread makes
    // that lambda's waits and awaits parks until it is named here, and an
    // untimed wait or await on the fact's own thread is outside it. So is a
    // task a seam returns for the product to await, an await of product work
    // or of a helper's task, an await of a local (only a form written in the
    // await itself is read), and a wait reached through a method group, a
    // delegate, Task.Result or GetAwaiter().GetResult(). Whether a park's
    // expiry is its fact's design is a reading; the rule sees only whether
    // its answer is used.

    /// <summary>The gate project's park bound: its job's hang dump is 5 min
    /// (windows.yml, the flaui job), so <see cref="Parks.Bound"/> would
    /// outlast it. Three minutes is past the gate's own fact budget (a 120 s
    /// <c>Thread.Join</c>) with 60 s of room, and leaves 2 min of the dump's
    /// limit for a blocked fact's other steps.</summary>
    internal static readonly TimeSpan GateParkBound = TimeSpan.FromMinutes(3);

    /// <summary>The room a fact blocked on a park has for its other steps
    /// under its job's hang dump: a margin, not a proof.</summary>
    private static readonly TimeSpan HangRoom = TimeSpan.FromMinutes(2);

    /// <summary>Rule 5's words, and the parts of it each exempts. No word
    /// exempts 5e.</summary>
    private static readonly Dictionary<string, string[]> ParkReasons = new(StringComparer.Ordinal)
    {
        // The wait runs on the fact's own thread through a helper the scope
        // cannot see; its expiry lets the fact go on past an unmet wait.
        ["fact-thread"] = ["5a", "5c"],
        // StaThread's own bounded waits and the facts about them: each
        // reports its expiry in the harness's own report, where an Assert
        // would throw inside the timeout's report.
        ["harness"] = ["5a", "5c"],
        // A budget the fold cannot reach, with its worst case.
        ["computed-budget"] = ["5b"],
        // A model call site whose park the fact reads through the cell's
        // resources.
        ["model-arrangement"] = ["5d"],
        // A static record no creation holds, so no holder can be followed;
        // the reason names the readers that fail a fact on it.
        ["static-record"] = ["5d"],
        // A read made only to describe a failure: wherever the gate's journeys
        // use it, its answer only shapes the message of an assert that fails
        // either way (#2150 W3, the lead's ruling: no message carried through
        // string interpolation counts as a use). For this one pin only.
        ["diagnosis read"] = ["5a"],
    };

    /// <summary>The unit project's pinned waits and budgets. A count is the
    /// number of its member's sites the rule its reason exempts names.</summary>
    private static readonly (string File, string Member, int Count, string Reason)[] UnitParkPins =
    [
        ("CanvasPublicationSlotTests.cs", "AssertVictimCompletesUnderContention", 2,
            "fact-thread: the helper's spin and its contender's Join run on the fact's thread"),
        ("CommandPaletteRealInputTests.cs", "WaitOn", 1,
            "fact-thread: WaitOn's spin runs on the fact's thread, in its cleanup"),
        ("Support/StaThread.cs", "Run", 1,
            "harness: the run's own join; its expiry waits again for the unwind, then throws the timeout's report"),
        ("Support/StaThread.cs", "RunDumper", 2,
            "harness: the dump's output waits return the sentence the timeout's report carries"),
        ("Support/StaThread.cs", "StackOf", 1,
            "harness: the stack wait returns the sentence the timeout's report carries"),
        ("Support/StaThread.cs", "FreeClasses", 1,
            "harness: the OS exit wait returns the sentence the timeout's report carries"),
        ("StaThreadTests.cs", "AWedgedBodyWhoseThreadStartedLateIsStillTracked", 1,
            "harness: a fact about the harness's own wedge report, whose 0.2 s budget the park outlives by design"),
        ("ReadingDiagramTests.cs", "RunSta", 1,
            "computed-budget: LandingWait's budget, at worst 110 s"),
        ("ReadingSayAllLineTests.cs", "RunStaForDiagrams", 1,
            "computed-budget: LandingWait's budget, at worst 110 s"),
        ("Censuses/ReadingEmbeddedElementCensus.cs", "Run", 1,
            "computed-budget: LandingWait's budget, at worst 130 s"),
        ("ConnectionsLeafTests.Model.cs", "FailedArrangement", 1,
            "model-arrangement: it discards Arrange's answer; its park goes to resources.Parked, which the fact asserts"),
        ("Support/StaThread.cs", "Run", 1,
            "static-record: s_wedged; LeakedDispatcherGuard throws Wedged()'s report after every fact, and StaThreadTests assert it"),
    ];

    /// <summary>The gate project's pinned waits: helpers that run on the
    /// fact's own thread, and one read made only to describe a
    /// failure.</summary>
    private static readonly (string File, string Member, int Count, string Reason)[] GateParkPins =
    [
        ("ShellAccessibilityTests.cs", "WaitForRealizedItemBounds", 1,
            "fact-thread: the helper's spin runs on the fact's thread"),
        ("ShellAccessibilityTests.cs", "AssertAnArrowRevealsAnOffBoardDestination", 1,
            "fact-thread: the helper's spin runs on the fact's thread"),
        ("ShellAccessibilityTests.cs", "ChooseRadio", 1,
            "fact-thread: its expiry presses Space, and an asserted wait follows"),
        ("ShellAccessibilityTests.ReadingCaretMouse.cs", "PointsBeside", 1,
            "fact-thread: the spin runs on the fact's thread"),
        ("ShellAccessibilityTests.RegionStops.cs", "ClickFilterFromOutsideTheGroup", 1,
            "fact-thread: the helper's spin runs on the fact's thread"),
        ("ShellAccessibilityTests.ReadingDiagramLines.cs", "DiagramLinesStderrOf", 1,
            "fact-thread: its expiry leaves the diagnosis without stderr"),
        ("ShellAccessibilityTests.NoteHeader.cs", "TryBoundedDiagnosisRead", 1,
            "diagnosis read: in the gate's journeys the answer and `failure` only shape the message of the Assert.Fail at NoteHeader 273, which fails either way; RestingPointerDiagnosisTests asserts the answer itself"),
    ];

    /// <summary>#2168: the unit project's untimed parks, each named until
    /// the part of 46-29b that fixes it (its Ends). An entry names a member,
    /// a wait in it and that wait's gate, the wait and the gate as
    /// <see cref="TokensOf"/> reads them; its count is that wait's parks in
    /// the member. An entry holds untimed parks only, under 5a (counted by
    /// member and wait) and 5c (a filter by member, wait and gate). The list
    /// is empty, since every untimed park on main waits with the park bound,
    /// and it stays as the ceiling: it takes no entry
    /// (<see cref="UntimedParksOnMain"/>), so a new untimed park fails 5a by
    /// name. The gate project has none.</summary>
    private static readonly (string File, string Member, string Wait, string Gate, int Count, string Ends)[] UntimedParkPins = [];

    /// <summary>The untimed parks <see cref="UntimedParkPins"/> may hold:
    /// none, as main has none.</summary>
    private const int UntimedParksOnMain = 0;

    /// <summary>#2168: the unit project's untimed awaits, named as
    /// <see cref="UntimedParkPins"/> names its parks. An entry names a
    /// member, an await in it (its operand, as <see cref="AwaitKeyOf"/>
    /// reads it) and the gate 5c follows (empty where 5c reads none); its
    /// count is that await's parks in the member. An entry holds untimed
    /// awaits only, under 5a (counted by member and await) and 5c (a filter
    /// by member, await and gate). The list is empty, since every await on
    /// main that the census reads waits with the park bound, and it stays as the
    /// ceiling: it takes no entry (<see cref="UntimedAwaitsOnMain"/>), so a
    /// new untimed await fails 5a by name.</summary>
    private static readonly (string File, string Member, string Wait, string Gate, int Count, string Ends)[] UntimedAwaitPins = [];

    /// <summary>What an untimed await's Ends starts with: the part that
    /// fixes it, before the reason it waits.</summary>
    private const string UntimedAwaitFix = "fixed in 46-29c part 2: ";

    /// <summary>The untimed awaits <see cref="UntimedAwaitPins"/> may hold:
    /// none, as main has none.</summary>
    private const int UntimedAwaitsOnMain = 0;

    /// <summary>The gate's bounded <c>Thread.Join</c> calls on main, read by
    /// name: a new one is read and added here.</summary>
    private static readonly (string File, string Member)[] GateJoins =
    [
        ("ShellAccessibilityTests.cs", "FluentShell_UiaPatternsKeyboardFocusAndAxe_AreClean"),
        ("ShellAccessibilityTests.Rescan.cs", "InAnotherSession"),
    ];

    /// <summary>Every workflow step that runs a test project, with the hang
    /// dump its park bound must stay under.</summary>
    private static readonly (string Project, string Workflow, string Job, string Step)[] HangLimitSteps =
    [
        (UnitProject, "windows.yml", "windows", "Test"),
        (UnitProject, "windows.yml", "windows-model-shard", "Test (the Connections model)"),
        (UnitProject, "nightly.yml", "windows-full-stress", "Run expanded Windows stress families"),
        (UnitProject, "windows-ci-pilot.yml", "build-app", "App tests"),
        (UnitProject, "windows-ci-pilot.yml", "model-shard", "Execute all three model facts over this complete global-ordinal partition"),
        (GateProject, "windows.yml", "flaui", "Shell accessibility gate (FlaUI + axe-windows)"),
        (GateProject, "windows-ci-pilot.yml", "shell", "Complete shell accessibility gate with real UIA and axe-windows"),
    ];

    private static (string File, string Member, int Count, string Reason)[] ParkPinsOf(string project) =>
        project == UnitProject ? UnitParkPins : GateParkPins;

    /// <summary>The entries a part of rule 5 hands the pinned-list check:
    /// those whose reason exempts it.</summary>
    private static (string File, string Member, int Count, string Reason)[] PinsExempting(string project, string rule) =>
        [.. ParkPinsOf(project).Where(entry =>
            ParkReasons.TryGetValue(entry.Reason.Split(':')[0].Trim(), out string[]? exempts) && exempts.Contains(rule))];

    private static HashSet<string> WordsExempting(string rule) =>
        new(ParkReasons.Where(pair => pair.Value.Contains(rule)).Select(pair => pair.Key), StringComparer.Ordinal);

    private static (string File, string Member, string Wait, string Gate, int Count, string Ends)[] UntimedPinsOf(string project) =>
        project == UnitProject ? UntimedParkPins : [];

    /// <summary>Every untimed park and await a project's lists name: what
    /// 5a's check and 5c's filter hold (#2168).</summary>
    private static (string File, string Member, string Wait, string Gate, int Count, string Ends)[] UntimedNamedOf(string project) =>
        project == UnitProject ? [.. UntimedParkPins, .. UntimedAwaitPins] : [];

    private static readonly HashSet<string> UntimedWords = new(["untimed"], StringComparer.Ordinal);

    /// <summary>The named list's check under 5a (#2168):
    /// <see cref="PinnedListFaults"/> with each entry as a pin on its
    /// member and its wait, as 5a names an untimed park
    /// (<c>Member: wait</c>), so a wait swapped in a named member is new
    /// and the named one stale.</summary>
    internal static IReadOnlyList<string> UntimedListFaults(
        IReadOnlyList<ClockSite> found,
        IReadOnlyList<(string File, string Member, string Wait, string Gate, int Count, string Ends)> named) =>
        PinnedListFaults(found, [.. named.Select(entry => (entry.File, $"{entry.Member}: {entry.Wait}", entry.Count, "untimed"))], UntimedWords);

    /// <summary>The named list as 5c's filter (#2168): an untimed park whose
    /// gate a path leaves shut stays unless an entry names its member, its
    /// wait and its gate, as 5c names it (<c>Member: wait on gate</c>).</summary>
    internal static List<ClockSite> UntimedShutUnnamed(
        IReadOnlyList<ClockSite> shut,
        IReadOnlyList<(string File, string Member, string Wait, string Gate, int Count, string Ends)> named)
    {
        HashSet<(string File, string Member)> keys = [.. named.Select(entry => (entry.File, $"{entry.Member}: {entry.Wait} on {entry.Gate}"))];
        return [.. shut.Where(site => !keys.Contains((site.File, site.Member)))];
    }

    /// <summary>A wait as rule 5 names an untimed park: the call's tokens
    /// (<see cref="TokensOf"/>), with the receiver of a <c>?.</c> call
    /// before it (<c>held?.Wait()</c>).</summary>
    internal static string WaitKeyOf(InvocationExpressionSyntax call) =>
        call.Expression is MemberBindingExpressionSyntax && ParkReading.ReceiverOf(call.Expression) is { } receiver
            ? TokensOf(receiver) + "?" + TokensOf(call)
            : TokensOf(call);

    /// <summary>An await as rule 5 names an untimed one (#2168): its
    /// operand's tokens (<see cref="TokensOf"/>), without the
    /// <c>await</c>.</summary>
    internal static string AwaitKeyOf(AwaitExpressionSyntax awaited) => TokensOf(awaited.Expression);

    /// <summary>A node's tokens with none of their trivia: whitespace, line
    /// breaks, comments and directives drop out; every identifier, keyword,
    /// literal and punctuation token stays, in order and as written. One
    /// space stands between two tokens only where both sides are a letter,
    /// a digit, '_' or '@' (<c>new Barrier(3)</c>), so no two token
    /// sequences read alike. Parentheses, <c>this.</c> and casts stay, so
    /// <c>this.gate.Wait()</c> and <c>gate.Wait()</c> differ.</summary>
    internal static string TokensOf(SyntaxNode node)
    {
        var text = new System.Text.StringBuilder();
        foreach (SyntaxToken token in node.DescendantTokens())
        {
            if (text.Length > 0 && token.Text.Length > 0 && IsWordChar(text[^1]) && IsWordChar(token.Text[0]))
            {
                text.Append(' ');
            }
            text.Append(token.Text);
        }
        return text.ToString();
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '@';

    /// <summary>A project's park bound: <see cref="Parks.Bound"/>, read by
    /// folding its initialiser from the unit compilation, or
    /// <see cref="GateParkBound"/>.</summary>
    private static TimeSpan ParkBoundOf(TestProject project) =>
        project.Name == UnitProject ? ParkBoundIn(project.Compilation) : GateParkBound;

    private static TimeSpan ParkBoundIn(CSharpCompilation unit)
    {
        IFieldSymbol bound = unit.GetTypeByMetadataName("SlateWindows.Tests.Parks")?.GetMembers("Bound").OfType<IFieldSymbol>().SingleOrDefault()
            ?? throw new InvalidOperationException("the unit compilation has no SlateWindows.Tests.Parks.Bound");
        return new ParkReading(unit, []).FoldField(bound)
            ?? throw new InvalidOperationException("Parks.Bound's initialiser does not fold");
    }

    [Fact]
    public void ThePinnedParksGiveARuleFiveReason()
    {
        List<string> faults = [];
        foreach ((string project, (string File, string Member, int Count, string Reason)[] pins) in
            new[] { (UnitProject, UnitParkPins), (GateProject, GateParkPins) })
        {
            foreach ((string file, string member, int count, string reason) in pins)
            {
                string word = reason.Split(':')[0].Trim();
                if (!ParkReasons.ContainsKey(word))
                {
                    faults.Add($"{project}: {file} ({member}) says \"{word}\", which is not one of rule 5's words "
                        + $"({string.Join(", ", ParkReasons.Keys.Order(StringComparer.Ordinal))})");
                }
                else if (!reason.Contains(':') || reason[(reason.IndexOf(':') + 1)..].Trim().Length == 0)
                {
                    faults.Add($"{project}: {file} ({member}) says {word} and not what holds it");
                }
                if (count < 1)
                {
                    faults.Add($"{project}: {file} ({member}) holds {count}; an entry holds at least one");
                }
            }
        }
        Assert.True(faults.Count == 0, "Rule 5's pinned list:\n" + string.Join("\n", faults));
    }

    /// <summary>#2168: an entry names its wait, its gate and the part of
    /// 46-29b that fixes it, once per member, wait and gate, and the list
    /// holds no more untimed parks than main has, which is none.</summary>
    [Fact]
    public void TheUntimedParksAreNamedUntilTheirFix()
    {
        List<string> faults = [];
        foreach ((string file, string member, string wait, string gate, int count, string ends) in UntimedParkPins)
        {
            string read = TokensOf(SyntaxFactory.ParseExpression(wait));
            if (wait.Length == 0 || read != wait)
            {
                faults.Add($"{file} ({member}) names the wait \"{wait}\", which the census reads as \"{read}\"");
            }
            if (gate.Length > 0 && (TokensOf(SyntaxFactory.ParseExpression(gate)) != gate
                || !(wait.StartsWith(gate + ".", StringComparison.Ordinal) || wait.StartsWith(gate + "?.", StringComparison.Ordinal))))
            {
                faults.Add($"{file} ({member}) names the gate \"{gate}\", which is not the receiver of \"{wait}\" as the census reads it");
            }
            if (ends is not ("fixed in 46-29b part 2" or "fixed in 46-29b part 3"))
            {
                faults.Add($"{file} ({member}) ends \"{ends}\", not \"fixed in 46-29b part 2\" or \"fixed in 46-29b part 3\"");
            }
            if (count < 1)
            {
                faults.Add($"{file} ({member}) holds {count}; an entry holds at least one");
            }
        }
        foreach (var twice in UntimedParkPins.GroupBy(entry => (entry.File, entry.Member, entry.Wait, entry.Gate)).Where(group => group.Count() > 1))
        {
            faults.Add($"{twice.Key.File} ({twice.Key.Member}: {twice.Key.Wait} on {twice.Key.Gate}) is named {twice.Count()} times; "
                + "one entry holds that wait's count");
        }
        int held = UntimedParkPins.Sum(entry => entry.Count);
        if (held > UntimedParksOnMain)
        {
            faults.Add($"the list holds {held} untimed parks, past the {UntimedParksOnMain} on main: "
                + "a new untimed park waits with the park bound and takes no entry");
        }
        Assert.True(faults.Count == 0, "The untimed parks' named list:\n" + string.Join("\n", faults));
    }

    /// <summary>#2168: an untimed park the named list does not hold is a
    /// new fault of 5a's check, a count past what the list holds is a stale
    /// one, and a list that holds each passes.</summary>
    [Fact]
    public void AnUntimedParkTheListDoesNotNameFails()
    {
        (IReadOnlyList<ClockSite> untimed, _) = PlantUntimed(
            "void Named() { seam.HookForTests = () => { gate.Wait(); }; } "
            + "void Unnamed() { seam.HookForTests = () => { _ = gate.Wait(Timeout.Infinite); }; }");
        (string File, string Member, string Wait, string Gate, int Count, string Ends) named =
            ("Planted.cs", "Named", "gate.Wait()", "gate", 1, "fixed in 46-29b part 2");
        string unnamed = Assert.Single(UntimedListFaults(untimed, [named]));
        Assert.StartsWith("new: Planted.cs (Unnamed: gate.Wait(Timeout.Infinite)) has 1 and the list holds 0", unnamed, StringComparison.Ordinal);
        string stale = Assert.Single(UntimedListFaults(
            untimed, [named, ("Planted.cs", "Unnamed", "gate.Wait(Timeout.Infinite)", "gate", 2, "fixed in 46-29b part 3")]));
        Assert.StartsWith("stale: Planted.cs (Unnamed: gate.Wait(Timeout.Infinite)) has 1 and the list holds 2", stale, StringComparison.Ordinal);
        Assert.Empty(UntimedListFaults(
            untimed, [named, ("Planted.cs", "Unnamed", "gate.Wait(Timeout.Infinite)", "gate", 1, "fixed in 46-29b part 3")]));
    }

    /// <summary>#2168: an entry holds its own wait, not
    /// its member's count. One wait swapped for another in a named member,
    /// the count kept, is new under 5a with the named wait stale, and 5c
    /// keeps the new wait's shut gate; an entry with the right wait and
    /// another gate does not hold 5c's site. Whitespace and comments in the
    /// wait do not matter.</summary>
    [Fact]
    public void AnUntimedParkSwappedInANamedMemberFails()
    {
        (string File, string Member, string Wait, string Gate, int Count, string Ends) named =
            ("Planted.cs", "Named", "gate.Wait()", "gate", 1, "fixed in 46-29b part 2");
        (IReadOnlyList<ClockSite> kept, IReadOnlyList<ClockSite> keptShut) =
            PlantUntimed("void Named() { seam.HookForTests = () => { gate\n        .Wait( /* held */ ); }; }");
        Assert.Empty(UntimedListFaults(kept, [named]));
        Assert.Empty(UntimedShutUnnamed(keptShut, [named]));

        (IReadOnlyList<ClockSite> swapped, IReadOnlyList<ClockSite> swappedShut) =
            PlantUntimed("void Named() { var held = new ManualResetEventSlim(false); seam.HookForTests = () => { held.Wait(); }; }");
        IReadOnlyList<string> faults = UntimedListFaults(swapped, [named]);
        Assert.True(faults.Count == 2, "the swap's faults:\n" + string.Join("\n", faults));
        Assert.StartsWith("new: Planted.cs (Named: held.Wait()) has 1 and the list holds 0", faults[0], StringComparison.Ordinal);
        Assert.StartsWith("stale: Planted.cs (Named: gate.Wait()) has 0 and the list holds 1", faults[1], StringComparison.Ordinal);
        ClockSite shut = Assert.Single(UntimedShutUnnamed(swappedShut, [named]));
        Assert.Equal("Named: held.Wait() on held", shut.Member);

        (string File, string Member, string Wait, string Gate, int Count, string Ends) otherGate =
            ("Planted.cs", "Named", "held.Wait()", "gate", 1, "fixed in 46-29b part 2");
        Assert.Empty(UntimedListFaults(swapped, [otherGate]));
        Assert.Single(UntimedShutUnnamed(swappedShut, [otherGate]));
        Assert.Empty(UntimedShutUnnamed(
            swappedShut, [("Planted.cs", "Named", "held.Wait()", "held", 1, "fixed in 46-29b part 2")]));
    }

    /// <summary>#2168: the named list is empty and takes no entry, so an
    /// untimed park added back anywhere in the unit project is new under
    /// 5a and keeps its shut gate under 5c.</summary>
    [Fact]
    public void AnUntimedParkAddedBackFailsTheEmptyList()
    {
        Assert.Empty(UntimedParkPins);
        (IReadOnlyList<ClockSite> untimed, IReadOnlyList<ClockSite> shut) =
            PlantUntimed("void Added() { var held = new ManualResetEventSlim(false); seam.HookForTests = () => { held.Wait(); }; }");
        string added = Assert.Single(UntimedListFaults(untimed, UntimedPinsOf(UnitProject)));
        Assert.StartsWith("new: Planted.cs (Added: held.Wait()) has 1 and the list holds 0", added, StringComparison.Ordinal);
        ClockSite stillShut = Assert.Single(UntimedShutUnnamed(shut, UntimedPinsOf(UnitProject)));
        Assert.Equal("Added: held.Wait() on held", stillShut.Member);
    }

    /// <summary>#2168: an untimed await's entry names its await as the
    /// census reads it, a gate that is empty, the await itself or its
    /// receiver, and why it waits for 46-29c part 2, once per member, await
    /// and gate, and the list holds no more untimed awaits than main has,
    /// which is none.</summary>
    [Fact]
    public void TheUntimedAwaitsAreNamedUntilTheirFix()
    {
        List<string> faults = [];
        foreach ((string file, string member, string wait, string gate, int count, string ends) in UntimedAwaitPins)
        {
            string read = TokensOf(SyntaxFactory.ParseExpression(wait));
            if (wait.Length == 0 || read != wait)
            {
                faults.Add($"{file} ({member}) names the await \"{wait}\", which the census reads as \"{read}\"");
            }
            if (gate.Length > 0 && (TokensOf(SyntaxFactory.ParseExpression(gate)) != gate
                || !(gate == wait || wait.StartsWith(gate + ".", StringComparison.Ordinal) || wait.StartsWith(gate + "?.", StringComparison.Ordinal))))
            {
                faults.Add($"{file} ({member}) names the gate \"{gate}\", which is neither the await nor its receiver as the census reads it");
            }
            if (!ends.StartsWith(UntimedAwaitFix, StringComparison.Ordinal) || ends.Length == UntimedAwaitFix.Length)
            {
                faults.Add($"{file} ({member}) ends \"{ends}\", not \"{UntimedAwaitFix}\" and why it waits");
            }
            if (count < 1)
            {
                faults.Add($"{file} ({member}) holds {count}; an entry holds at least one");
            }
        }
        foreach (var twice in UntimedAwaitPins.GroupBy(entry => (entry.File, entry.Member, entry.Wait, entry.Gate)).Where(group => group.Count() > 1))
        {
            faults.Add($"{twice.Key.File} ({twice.Key.Member}: {twice.Key.Wait} on {twice.Key.Gate}) is named {twice.Count()} times; "
                + "one entry holds that await's count");
        }
        int held = UntimedAwaitPins.Sum(entry => entry.Count);
        if (held > UntimedAwaitsOnMain)
        {
            faults.Add($"the list holds {held} untimed awaits, past the {UntimedAwaitsOnMain} on main: "
                + "a new untimed await waits with the park bound and takes no entry");
        }
        Assert.True(faults.Count == 0, "The untimed awaits' named list:\n" + string.Join("\n", faults));
    }

    /// <summary>#2168: an untimed await is named by its member and its
    /// operand. Named, it holds under 5a, and 5c's filter lets its shut gate
    /// go; unnamed, it is new; held past its count, stale.</summary>
    [Fact]
    public void AnUntimedAwaitTheListDoesNotNameFails()
    {
        (IReadOnlyList<ClockSite> untimed, IReadOnlyList<ClockSite> shut) = PlantUntimed(
            "void Named() { var held = new TaskCompletionSource(); seam.HookForTests = async () => { await held.Task.ConfigureAwait(false); }; } "
            + "void Unnamed(CancellationToken token) { seam.HookForTests = async () => { await Task.Delay(Timeout.InfiniteTimeSpan, token); }; }");
        (string File, string Member, string Wait, string Gate, int Count, string Ends) named =
            ("Planted.cs", "Named", "held.Task.ConfigureAwait(false)", "held.Task", 1, UntimedAwaitFix + "planted");
        string unnamed = Assert.Single(UntimedListFaults(untimed, [named]));
        Assert.StartsWith("new: Planted.cs (Unnamed: Task.Delay(Timeout.InfiniteTimeSpan,token)) has 1 and the list holds 0", unnamed, StringComparison.Ordinal);
        ClockSite heldShut = Assert.Single(UntimedShutUnnamed(shut, []));
        Assert.Equal("Named: held.Task.ConfigureAwait(false) on held.Task", heldShut.Member);
        Assert.Empty(UntimedShutUnnamed(shut, [named]));
        Assert.Empty(UntimedListFaults(
            untimed, [named, ("Planted.cs", "Unnamed", "Task.Delay(Timeout.InfiniteTimeSpan,token)", "", 1, UntimedAwaitFix + "planted")]));
        string stale = Assert.Single(UntimedListFaults(
            untimed, [named, ("Planted.cs", "Unnamed", "Task.Delay(Timeout.InfiniteTimeSpan,token)", "", 2, UntimedAwaitFix + "planted")]));
        Assert.StartsWith("stale: Planted.cs (Unnamed: Task.Delay(Timeout.InfiniteTimeSpan,token)) has 1 and the list holds 2", stale, StringComparison.Ordinal);
    }

    /// <summary>#2168: the named lists are empty and take no entry, so an
    /// untimed await added back anywhere in the unit project is new under
    /// 5a and keeps its shut gate under 5c.</summary>
    [Fact]
    public void AnUntimedAwaitAddedBackFailsTheList()
    {
        Assert.Empty(UntimedAwaitPins);
        (IReadOnlyList<ClockSite> untimed, IReadOnlyList<ClockSite> shut) =
            PlantUntimed("void Added() { var held = new TaskCompletionSource(); seam.HookForTests = async () => { await held.Task; }; }");
        string added = Assert.Single(UntimedListFaults(untimed, UntimedNamedOf(UnitProject)));
        Assert.StartsWith("new: Planted.cs (Added: held.Task) has 1 and the list holds 0", added, StringComparison.Ordinal);
        ClockSite stillShut = Assert.Single(UntimedShutUnnamed(shut, UntimedNamedOf(UnitProject)));
        Assert.Equal("Added: held.Task on held.Task", stillShut.Member);
    }

    /// <summary>Rule 5's untimed lists on a source planted in the unit
    /// project: 5a's, and 5c's before any filter.</summary>
    private static (IReadOnlyList<ClockSite> OffTheBound, IReadOnlyList<ClockSite> Shut) PlantUntimed(string planted)
    {
        CSharpCompilation host = Walk.Value.Single(read => read.Name == UnitProject).Compilation;
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            PlantedParkOpening(UnitProject) + planted + "\n}\n",
            (CSharpParseOptions)host.SyntaxTrees.First().Options,
            path: "Planted.cs");
        CSharpCompilation compilation = host.AddSyntaxTrees(tree);
        Assert.Empty(compilation.GetSemanticModel(tree).GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Func<SyntaxTree, string> fileOf = _ => "Planted.cs";
        (IReadOnlyList<ClockSite> timed, IReadOnlyList<ClockSite> untimed) =
            ParksOffTheBoundByKind(compilation, [tree], fileOf, ParkBoundIn(compilation), "Parks.Bound");
        Assert.Empty(timed);
        return (untimed, ParksNotReleasedByKind(compilation, [tree], fileOf).Untimed);
    }

    [Fact]
    public void EveryParkHoldsTheParkBound()
    {
        List<string> failures = [];
        foreach (TestProject read in Walk.Value)
        {
            TimeSpan bound = ParkBoundOf(read);
            string boundName = BoundNameOf(read.Name);
            (IReadOnlyList<ClockSite> found, IReadOnlyList<ClockSite> untimed) =
                ParksOffTheBoundByKind(read.Compilation, read.Sources, FileIn(read.Name), bound, boundName);
            IReadOnlyList<string> faults = PinnedListFaults(found, PinsExempting(read.Name, "5a"), WordsExempting("5a"));
            AddUnless(
                failures,
                faults.Count == 0,
                $"{read.Name}: a park whose answer nothing reads waits with a bound other than "
                + boundName + $" ({bound}).\n"
                + "A shorter bound can run out before its fact releases it, and the work it held goes on early without "
                + "a word (#2150). new, on the fact's own thread: assert the answer, or pin the helper that waits there "
                + "(fact-thread); the park bound would only block a failing fact for that long. new, on any other thread: "
                + "assert the answer; or wait with the park bound; or, where the expiry is the fact's design, record "
                + "the expiry and assert the record (the recorded form). stale: lower or remove the entry.\n"
                + string.Join("\n", faults));
            IReadOnlyList<string> unnamed = UntimedListFaults(untimed, UntimedNamedOf(read.Name));
            AddUnless(
                failures,
                unnamed.Count == 0,
                $"{read.Name}: a park or an await waits with no time limit (#2168). Only its release ends it: when the release "
                + "never comes, its thread waits for the rest of the run, a join on that thread hangs until the job's "
                + "hang dump, and no fact names the wait. new: wait with "
                + $"{boundName} ({bound}), and assert the answer or record the expiry and assert the record (the "
                + "recorded form); an await: WaitAsync with it, which throws when it runs out. Neither UntimedParkPins "
                + "nor UntimedAwaitPins takes a new entry. stale: lower or remove the entry.\n"
                + string.Join("\n", unnamed));
        }
        AssertNoneFailed(failures);
    }

    /// <summary>The name a project's park bound goes by in a fault.</summary>
    internal static string BoundNameOf(string project) => project == UnitProject ? "Parks.Bound" : "GateParkBound";

    [Fact]
    public void NoFactsBudgetReachesTheParkBound()
    {
        TimeSpan unitBound = ParkBoundIn(Walk.Value.Single(project => project.Name == UnitProject).Compilation);
        List<string> failures = [];
        foreach (TestProject read in Walk.Value)
        {
            Budgets budgets = BudgetsAgainstTheParkBound(read.Compilation, read.Sources, FileIn(read.Name), unitBound, read.Name == GateProject);
            AddUnless(
                failures,
                budgets.Over.Count == 0,
                $"{read.Name}: a fact's budget plus its unwind grace reaches the park bound, so a park it reaches can run "
                + $"out while it is alive. Shorten the budget, or raise {BoundNameOf(read.Name)} and check it against the hang limits:\n"
                + string.Join("\n", budgets.Over));
            IReadOnlyList<string> faults = PinnedListFaults(budgets.Unfolded, PinsExempting(read.Name, "5b"), WordsExempting("5b"));
            AddUnless(
                failures,
                faults.Count == 0,
                $"{read.Name}: a budget the census cannot fold.\nnew: write it so it folds, or pin it computed-budget "
                + "with its worst case. stale: remove the entry.\n" + string.Join("\n", faults));
            if (read.Name == GateProject)
            {
                string[] joins = [.. budgets.Joins.Select(join => $"{join.File} ({join.Member})").Distinct().Order(StringComparer.Ordinal)];
                string[] listed = [.. GateJoins.Select(join => $"{join.File} ({join.Member})").Order(StringComparer.Ordinal)];
                AddUnless(
                    failures,
                    joins.SequenceEqual(listed, StringComparer.Ordinal),
                    "The gate's bounded Thread.Join calls are not the ones GateJoins lists. Read each new one: a thread "
                    + "that runs a fact's body bounds that fact, and GateParkBound must outlast it.\nseen: "
                    + string.Join(", ", joins) + "\nlisted: " + string.Join(", ", listed));
            }
        }
        AssertNoneFailed(failures);
    }

    [Fact]
    public void EveryParkIsReleasedOnEveryPath()
    {
        List<string> failures = [];
        foreach (TestProject read in Walk.Value)
        {
            // The pins act on 5c as a filter only: their counts are checked
            // under 5a, which flags every site 5c can (lead ruling,
            // 2026-12-14).
            HashSet<(string File, string Member)> pinned = [.. PinsExempting(read.Name, "5c").Select(pin => (pin.File, pin.Member))];
            // An untimed park's or await's entry acts on 5c as a filter too,
            // by its member, its wait and its gate, and holds only untimed
            // parks and awaits (#2168).
            (IReadOnlyList<ClockSite> timed, IReadOnlyList<ClockSite> untimed) =
                ParksNotReleasedByKind(read.Compilation, read.Sources, FileIn(read.Name));
            List<ClockSite> found = [.. timed.Where(site => !pinned.Contains((site.File, site.Member))),
                .. UntimedShutUnnamed(untimed, UntimedNamedOf(read.Name))];
            AddUnless(
                failures,
                found.Count == 0,
                $"{read.Name}: a park whose gate a path leaves shut. When its fact ends on an assertion or a throw "
                + "before the release, the park waits out its whole bound on a thread nothing joins, and the next fact "
                + "runs beside it (#2150). Release the gate in a finally or in its owner's Dispose, or record the expiry "
                + "and assert the record.\n" + string.Join("\n", found));
        }
        AssertNoneFailed(failures);
    }

    [Fact]
    public void EveryRecordIsAssertedByEachHolder()
    {
        List<string> failures = [];
        foreach (TestProject read in Walk.Value)
        {
            IReadOnlyList<ClockSite> found = RecordsNotAsserted(read.Compilation, read.Sources, FileIn(read.Name));
            IReadOnlyList<string> faults = PinnedListFaults(found, PinsExempting(read.Name, "5d"), WordsExempting("5d"));
            AddUnless(
                failures,
                faults.Count == 0,
                $"{read.Name}: a park records its expiry, and a function that holds the record's owner does not assert "
                + "it after its last release, once per creation. A record nothing reads is a way round the park bound "
                + "that no fact sees (#2150). new: assert the record after the release (the owner's asserting member, "
                + "or the record in an Assert); stale: lower or remove the entry.\n" + string.Join("\n", faults));
        }
        AssertNoneFailed(failures);
    }

    [Fact]
    public void EveryPlainFactsParkAfterAProductCallRecords()
    {
        List<string> failures = [];
        foreach (TestProject read in Walk.Value)
        {
            IReadOnlyList<ClockSite> found = PlainFactParksAfterAProductCall(read.Compilation, read.Sources, FileIn(read.Name));
            AddUnless(
                failures,
                found.Count == 0,
                $"{read.Name}: a plain fact releases a park after calling the product. No budget ends a plain fact, "
                + "so no bound is provably past it: when the product waits on the park, its expiry lets the step go on "
                + "silently (#2150). Record the expiry and assert the record; no pin clears this rule.\n"
                + string.Join("\n", found));
        }
        AssertNoneFailed(failures);
    }

    [Fact]
    public void TheParkBoundsStayUnderTheJobsHangLimits()
    {
        TimeSpan unitBound = ParkBoundIn(Walk.Value.Single(project => project.Name == UnitProject).Compilation);
        string folder = Path.Combine(SourceText.RepoRoot(), ".github", "workflows");
        IReadOnlyList<string> faults = HangLimitFaults(
            HangLimitSteps.Select(step => (step.Project, step.Workflow, File.ReadAllText(Path.Combine(folder, step.Workflow)), step.Job, step.Step)),
            unitBound,
            GateParkBound);
        Assert.True(
            faults.Count == 0,
            "A park bound plus the 2 min a blocked fact has for its other steps passes a hang dump, or a step the "
            + "bounds are read against is gone:\n" + string.Join("\n", faults));
    }

    /// <summary>One workflow step's hang dump in minutes: the smallest
    /// <c>(\d+)m</c> in its <c>--blame-hang-timeout</c> value, since the
    /// pilot's model shard writes an expression that picks one. A missing
    /// job, step or option is a fault naming the file, the job and the
    /// step.</summary>
    internal static (int Minutes, string? Fault) HangLimit(string file, string workflow, string job, string step)
    {
        string[] lines = workflow.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (!lines.Contains($"  {job}:"))
        {
            return (0, $"{file} has no job '{job}' (looked for its step '{step}')");
        }
        int named = DeviceStateCensus.Job(workflow, job).Split("\n      - ")
            .Count(candidate => candidate.StartsWith($"name: {step}\n", StringComparison.Ordinal));
        if (named != 1)
        {
            return (0, $"{file}: job '{job}' has {named} steps named '{step}', not one");
        }
        string text = DeviceStateCensus.Step(workflow, job, step);
        System.Text.RegularExpressions.Match option = System.Text.RegularExpressions.Regex.Match(
            text, @"--blame-hang-timeout\s+(\$\{\{.*?\}\}|\S+)");
        if (!option.Success)
        {
            return (0, $"{file}: job '{job}', step '{step}' has no --blame-hang-timeout");
        }
        int[] minutes = [.. System.Text.RegularExpressions.Regex.Matches(option.Groups[1].Value, @"(\d+)m\b")
            .Select(match => int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))];
        return minutes.Length == 0
            ? (0, $"{file}: job '{job}', step '{step}' gives --blame-hang-timeout {option.Groups[1].Value}, with no minutes in it")
            : (minutes.Min(), null);
    }

    /// <summary>Each step whose hang dump a park bound plus
    /// <see cref="HangRoom"/> passes, and each step that cannot be
    /// read.</summary>
    internal static IReadOnlyList<string> HangLimitFaults(
        IEnumerable<(string Project, string File, string Text, string Job, string Step)> steps,
        TimeSpan unitBound,
        TimeSpan gateBound)
    {
        List<string> faults = [];
        foreach ((string project, string file, string text, string job, string step) in steps)
        {
            (int minutes, string? fault) = HangLimit(file, text, job, step);
            if (fault is not null)
            {
                faults.Add(fault);
                continue;
            }
            (string name, TimeSpan bound) = project == UnitProject ? ("Parks.Bound", unitBound) : ("GateParkBound", gateBound);
            if (bound + HangRoom > TimeSpan.FromMinutes(minutes))
            {
                faults.Add($"{name} ({bound.TotalMinutes} min) plus {HangRoom.TotalMinutes} min passes {file}'s job '{job}', "
                    + $"step '{step}', whose hang dump is {minutes} min");
            }
        }
        return faults;
    }

    /// <summary>5a: every park whose bound is not the park bound, the
    /// untimed parks (#2168) among them.</summary>
    internal static IReadOnlyList<ClockSite> ParksOffTheBound(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf, TimeSpan bound, string boundName)
    {
        (IReadOnlyList<ClockSite> timed, IReadOnlyList<ClockSite> untimed) = ParksOffTheBoundByKind(compilation, sources, fileOf, bound, boundName);
        return [.. timed, .. untimed];
    }

    /// <summary>5a's two lists: the timed parks and awaits off the bound,
    /// which the rule's pins hold, and the untimed parks and awaits, which
    /// only <see cref="UntimedParkPins"/> and <see cref="UntimedAwaitPins"/>
    /// hold (#2168).</summary>
    internal static (IReadOnlyList<ClockSite> Timed, IReadOnlyList<ClockSite> Untimed) ParksOffTheBoundByKind(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf, TimeSpan bound, string boundName)
    {
        var reading = new ParkReading(compilation, sources);
        List<ClockSite> found = [];
        List<ClockSite> untimed = [];
        foreach (ParkReading.Park park in reading.Parks())
        {
            if (park.Untimed)
            {
                untimed.Add(new ClockSite(fileOf(park.Call.SyntaxTree), $"{ClockSyntax.MemberOf(park.Call)}: {WaitKeyOf(park.Call)}", LineOf(park.Call),
                    $"{TextOf(park.Call)} (it has no time limit: wait with {boundName} {bound})"));
                continue;
            }
            if (park.Bound == bound)
            {
                continue;
            }
            // A bound that is the member's own parameter folds at each call
            // of the member, and each call's bound must be the park bound
            // (#2150 W3, as ruling 2 sends an answer back to its call).
            if (park.Bound is null && reading.BoundsAtCalls(park) is { Count: > 0 } calls)
            {
                // Named at the park, so a pin keeps its member; the calls
                // that pass another bound are listed in its text.
                string[] off = [.. calls
                    .Where(each => each.Passed != bound)
                    .Select(each => each.Passed is { } span
                        ? $"{fileOf(each.Call.SyntaxTree)}:{LineOf(each.Call)} passes {span}"
                        : $"{fileOf(each.Call.SyntaxTree)}:{LineOf(each.Call)} passes one that does not fold")];
                if (off.Length > 0)
                {
                    found.Add(new ClockSite(fileOf(park.Call.SyntaxTree), ClockSyntax.MemberOf(park.Call), LineOf(park.Call),
                        $"{TextOf(park.Call)} (its bound is the parameter {calls[0].Parameter}, and each call must pass {boundName} {bound}: {string.Join("; ", off)})"));
                }
                continue;
            }
            string said = park.Bound is { } folded
                ? $"its bound is {folded}, not the park bound {boundName} {bound}"
                : $"the bound does not fold: use {boundName}";
            found.Add(new ClockSite(fileOf(park.Call.SyntaxTree), ClockSyntax.MemberOf(park.Call), LineOf(park.Call), $"{TextOf(park.Call)} ({said})"));
        }
        // An await (#2168): an untimed one is named by its member and its
        // operand; a timed one parks only where a catch swallows its expiry,
        // and each of its bounds must be the park bound.
        foreach (ParkReading.AwaitPark park in reading.AwaitParks())
        {
            string file = fileOf(park.Await.SyntaxTree);
            if (park.Untimed)
            {
                untimed.Add(new ClockSite(file, $"{ClockSyntax.MemberOf(park.Await)}: {AwaitKeyOf(park.Await)}", LineOf(park.Await),
                    $"{TextOf(park.Await)} (it has no time limit: WaitAsync with {boundName} {bound}, which throws when it runs out)"));
                continue;
            }
            TimeSpan?[] offBound = [.. park.Bounds.Where(each => each != bound)];
            if (offBound.Length > 0)
            {
                string reason = offBound[0] is { } span
                    ? $"its bound is {span}, not the park bound {boundName} {bound}, and a catch swallows its expiry"
                    : $"the bound does not fold, and a catch swallows its expiry: use {boundName}";
                found.Add(new ClockSite(file, ClockSyntax.MemberOf(park.Await), LineOf(park.Await), $"{TextOf(park.Await)} ({reason})"));
            }
        }
        return (found, untimed);
    }

    /// <summary>5b's reading: the budgets that reach the park bound, the
    /// ones that do not fold, and the gate's bounded joins.</summary>
    internal sealed record Budgets(IReadOnlyList<ClockSite> Over, IReadOnlyList<ClockSite> Unfolded, IReadOnlyList<ClockSite> Joins);

    internal static Budgets BudgetsAgainstTheParkBound(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf, TimeSpan unitBound, bool gate)
    {
        var reading = new ParkReading(compilation, sources);
        List<ClockSite> over = [];
        List<ClockSite> unfolded = [];
        List<ClockSite> joins = [];
        INamedTypeSymbol? sta = compilation.GetTypeByMetadataName("SlateWindows.Tests.StaThread");
        TimeSpan? defaultTimeout = sta?.GetMembers("DefaultTimeout").OfType<IFieldSymbol>().FirstOrDefault() is { } timeoutField
            ? reading.FoldField(timeoutField)
            : null;
        TimeSpan? defaultGrace = sta?.GetMembers("UnwindGrace").OfType<IFieldSymbol>().FirstOrDefault() is { } graceField
            ? reading.FoldField(graceField)
            : null;
        foreach (SyntaxTree tree in sources)
        {
            SemanticModel model = reading.ModelOf(tree.GetRoot());
            foreach (InvocationExpressionSyntax call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                string? name = ClockSyntax.NameCalled(call.Expression);
                // A call inside StaThread itself is skipped: Run(Action) and
                // RunPumped forward their own parameters, which do not fold;
                // the budgets they carry are read at their callers.
                if (name is "Run" or "RunPumped"
                    && model.GetSymbolInfo(call).Symbol is IMethodSymbol run
                    && ParkReading.IsStaRun(run)
                    && !SymbolEqualityComparer.Default.Equals(model.GetEnclosingSymbol(call.SpanStart)?.ContainingType, run.ContainingType))
                {
                    TimeSpan? timeout = reading.FoldOptional(call, model, "timeout", defaultTimeout);
                    TimeSpan? grace = run.Name == "RunPumped" ? defaultGrace : reading.FoldOptional(call, model, "unwindGrace", defaultGrace);
                    var at = new ClockSite(fileOf(tree), ClockSyntax.MemberOf(call), LineOf(call), TextOf(call));
                    if (timeout is not { } budget || grace is not { } unwind)
                    {
                        unfolded.Add(at);
                    }
                    else if (budget + unwind >= unitBound)
                    {
                        over.Add(at with { Text = $"{at.Text} (budget {budget} plus grace {unwind} reaches {unitBound})" });
                    }
                }
                else if (gate && name == "Join"
                    && model.GetSymbolInfo(call).Symbol is IMethodSymbol join
                    && ParkReading.IsMemberOf(join, "Thread", "System.Threading")
                    && reading.BoundOf(call, join, model) is { } bounded)
                {
                    var at = new ClockSite(fileOf(tree), ClockSyntax.MemberOf(call), LineOf(call), TextOf(call));
                    joins.Add(at);
                    if (reading.FoldBound(bounded, join, model) is not { } limit)
                    {
                        unfolded.Add(at);
                    }
                    else if (limit >= GateParkBound)
                    {
                        over.Add(at with { Text = $"{at.Text} (the join's {limit} reaches GateParkBound {GateParkBound})" });
                    }
                }
            }
        }
        return new Budgets(over, unfolded, joins);
    }

    /// <summary>5c: every park with a gate that some path leaves shut: a
    /// requirement of its gate (both arms of a <c>?:</c>, a parameter's
    /// argument at each call) that no release in a <c>finally</c>, in the
    /// owner's <c>Dispose</c>, or in a member of the owner one of those calls
    /// opens.</summary>
    internal static IReadOnlyList<ClockSite> ParksNotReleased(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf)
    {
        (IReadOnlyList<ClockSite> timed, IReadOnlyList<ClockSite> untimed) = ParksNotReleasedByKind(compilation, sources, fileOf);
        return [.. timed, .. untimed];
    }

    /// <summary>5c's two lists: the timed parks some path leaves shut, and
    /// the untimed ones (#2168), each filtered by its own pins.</summary>
    internal static (IReadOnlyList<ClockSite> Timed, IReadOnlyList<ClockSite> Untimed) ParksNotReleasedByKind(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf)
    {
        var reading = new ParkReading(compilation, sources);
        List<ClockSite> found = [];
        List<ClockSite> untimed = [];
        foreach (ParkReading.Park park in reading.Parks().ToList())
        {
            if (reading.GateOf(park) is not { } gate || reading.Unreleased(gate) is not { } shut)
            {
                continue;
            }
            string names = string.Join(" or ", shut
                .Select(key => key.Elements ? $"every element of {key.Symbol.Name}" : key.Symbol.Name)
                .Order(StringComparer.Ordinal));
            // An untimed park is named by its wait and its gate as well, so
            // the named list holds only the wait it names (#2168).
            string member = park.Untimed
                ? $"{ClockSyntax.MemberOf(park.Call)}: {WaitKeyOf(park.Call)} on {TokensOf(gate)}"
                : ClockSyntax.MemberOf(park.Call);
            (park.Untimed ? untimed : found).Add(new ClockSite(fileOf(park.Call.SyntaxTree), member, LineOf(park.Call),
                $"{TextOf(park.Call)} (nothing in a finally or the owner's Dispose releases {names})"));
        }
        // An await's gates (#2168): any one a path leaves shut keeps it.
        foreach (ParkReading.AwaitPark park in reading.AwaitParks().ToList())
        {
            foreach (ExpressionSyntax awaitedGate in park.Gates)
            {
                if (reading.Unreleased(awaitedGate) is not { } open)
                {
                    continue;
                }
                string keys = string.Join(" or ", open
                    .Select(key => key.Elements ? $"every element of {key.Symbol.Name}" : key.Symbol.Name)
                    .Order(StringComparer.Ordinal));
                string named = park.Untimed
                    ? $"{ClockSyntax.MemberOf(park.Await)}: {AwaitKeyOf(park.Await)} on {TokensOf(awaitedGate)}"
                    : ClockSyntax.MemberOf(park.Await);
                (park.Untimed ? untimed : found).Add(new ClockSite(fileOf(park.Await.SyntaxTree), named, LineOf(park.Await),
                    $"{TextOf(park.Await)} (nothing in a finally or the owner's Dispose releases {keys})"));
                break;
            }
        }
        return (found, untimed);
    }

    /// <summary>5d: every holder of a record that asserts none of it, reads
    /// it before its last release, keeps two creations in one local or drops
    /// it; every owner with a recorded park that nothing creates; and, for an
    /// owner a host type creates in an initialiser, every arming the flag
    /// rule cannot tie to a fact that asserts after it.</summary>
    internal static IReadOnlyList<ClockSite> RecordsNotAsserted(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf)
    {
        var reading = new ParkReading(compilation, sources);
        return [.. reading.RecordFaults().Select(fault =>
            new ClockSite(fileOf(fault.Site.SyntaxTree), ClockSyntax.MemberOf(fault.Site), LineOf(fault.Site), fault.Text))];
    }

    /// <summary>5e: every park released in a plain fact's own code, or in a
    /// member that code calls, after a product call in the release's
    /// window. Such a park takes the recorded form; the park bound does not
    /// clear it.</summary>
    internal static IReadOnlyList<ClockSite> PlainFactParksAfterAProductCall(
        CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources, Func<SyntaxTree, string> fileOf)
    {
        var reading = new ParkReading(compilation, sources);
        List<ClockSite> found = [];
        foreach (ParkReading.Park park in reading.Parks().ToList())
        {
            // An untimed park is 5a's until it waits with the park bound,
            // and then this rule reads it (#2168).
            if (park.Untimed || reading.PlainFactRelease(park) is not { } selected)
            {
                continue;
            }
            string product = selected.Product.ToString().ReplaceLineEndings(" ");
            if (product.Length > 80)
            {
                product = product[..77] + "...";
            }
            found.Add(new ClockSite(fileOf(park.Call.SyntaxTree), ClockSyntax.MemberOf(park.Call), LineOf(park.Call),
                $"{TextOf(park.Call)} (released at {fileOf(selected.Release.SyntaxTree)}:{LineOf(selected.Release)} after the product call "
                + $"{product} at line {LineOf(selected.Product)})"));
        }
        return found;
    }

    /// <summary>Rule 5's reading of a set of sources over the compilation
    /// that binds them: what is a wait, what is a park, how a bound folds and
    /// whether an answer is used.</summary>
    private sealed class ParkReading(CSharpCompilation compilation, IReadOnlyList<SyntaxTree> sources)
    {
        /// <summary>Whether at most one of these creation sites runs: each
        /// pair stands in the two arms of one <c>if</c> (Codex round 1, M12),
        /// so one local holds one creation on every path.</summary>
        private static bool OnlyOneRuns(IReadOnlyList<SyntaxNode> sites) =>
            sites.SelectMany((one, at) => sites.Skip(at + 1).Select(other => (one, other)))
                .All(pair => pair.one.Ancestors().OfType<IfStatementSyntax>().Any(branch => branch.Else is { } otherwise
                    && ((branch.Statement.Span.Contains(pair.one.Span) && otherwise.Span.Contains(pair.other.Span))
                        || (otherwise.Span.Contains(pair.one.Span) && branch.Statement.Span.Contains(pair.other.Span)))));

        /// <summary>The most steps an answer is followed through (rules 5, 6
        /// and 7 of the Words).</summary>
        private const int StepLimit = 5;

        private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];
        private Dictionary<string, List<InvocationExpressionSyntax>>? _callsByName;
        private HashSet<(ISymbol Method, int Parameter)>? _staWrappers;

        /// <summary>Parks.Bound, folded once for the holds that name no
        /// bound.</summary>
        private TimeSpan? _holdBound;

        /// <summary>One park: the wait, its method, its bound argument (none
        /// for an overload with no timeout), its bound folded (null where it
        /// does not fold), and whether it has no time limit (#2168).</summary>
        public sealed record Park(InvocationExpressionSyntax Call, IMethodSymbol Method, ExpressionSyntax? BoundArgument, TimeSpan? Bound, bool Untimed = false);

        /// <summary>The field and property records the parks' answers reach,
        /// which 5d holds to their holders.</summary>
        public HashSet<ISymbol> Records { get; } = new(SymbolEqualityComparer.Default);

        /// <summary>Each field or property record, with the waits whose
        /// answer reaches it (5d's waiting members).</summary>
        public Dictionary<ISymbol, List<InvocationExpressionSyntax>> RecordWaits { get; } = new(SymbolEqualityComparer.Default);

        /// <summary>The wait whose answer <see cref="IsUsed"/> is following,
        /// so a record it reaches is kept with it.</summary>
        private InvocationExpressionSyntax? _reading;

        public CSharpCompilation Compilation => compilation;

        public SemanticModel ModelOf(SyntaxNode node) =>
            _models.TryGetValue(node.SyntaxTree, out SemanticModel? model)
                ? model
                : _models[node.SyntaxTree] = ShellCompilation.ModelOf(compilation, node.SyntaxTree);

        // ---- What a wait is ----

        public static bool IsMemberOf(IMethodSymbol method, string type, string inNamespace)
        {
            INamedTypeSymbol? owner = (method.ReducedFrom ?? method).OriginalDefinition.ContainingType;
            return owner is not null && owner.Name == type && owner.ContainingNamespace?.ToDisplayString() == inNamespace;
        }

        public static bool IsAWait(IMethodSymbol method) => method.Name switch
        {
            "Wait" => IsMemberOf(method, "ManualResetEventSlim", "System.Threading")
                || IsMemberOf(method, "SemaphoreSlim", "System.Threading")
                || IsMemberOf(method, "CountdownEvent", "System.Threading")
                || IsMemberOf(method, "Task", "System.Threading.Tasks"),
            "WaitAll" => IsMemberOf(method, "Task", "System.Threading.Tasks") || IsMemberOf(method, "WaitHandle", "System.Threading"),
            "WaitOne" => IsMemberOf(method, "WaitHandle", "System.Threading"),
            "SignalAndWait" => IsMemberOf(method, "Barrier", "System.Threading"),
            "Join" => IsMemberOf(method, "Thread", "System.Threading"),
            "SpinUntil" => IsMemberOf(method, "SpinWait", "System.Threading"),
            "Hold" => IsAHold(method),
            _ => false,
        };

        /// <summary>A hold (<c>Parks.Hold</c>): a wait on its first
        /// argument, which its fact's timeout token also ends.</summary>
        public static bool IsAHold(IMethodSymbol method) =>
            method.Name == "Hold" && IsMemberOf(method, "Parks", "SlateWindows.Tests");

        public bool IsAWaitCall(InvocationExpressionSyntax call) =>
            ClockSyntax.NameCalled(call.Expression) is "Wait" or "WaitAll" or "WaitOne" or "SignalAndWait" or "Join" or "SpinUntil" or "Hold"
            && ModelOf(call).GetSymbolInfo(call).Symbol is IMethodSymbol method
            && IsAWait(method);

        /// <summary>A wait whose bound folds to zero: a poll, which answers
        /// at once, so an expiry's path that polls has not waited again
        /// (ruling (a)).</summary>
        private bool IsAPoll(InvocationExpressionSyntax call)
        {
            SemanticModel model = ModelOf(call);
            return model.GetSymbolInfo(call).Symbol is IMethodSymbol method
                && BoundOf(call, method, model) is { } bound
                && FoldBound(bound, method, model) == TimeSpan.Zero;
        }

        public static bool IsStaRun(IMethodSymbol method) =>
            method.Name is "Run" or "RunPumped" && IsMemberOf(method, "StaThread", "SlateWindows.Tests");

        /// <summary>#1955: the gate's launch-and-teardown seam, which runs a
        /// journey and its teardown on the thread that calls it.</summary>
        public static bool IsGateJourneyRun(IMethodSymbol method) =>
            method.Name == "Run" && IsMemberOf(method, "GateJourney", "SlateWindows.AccessibilityTests");

        private static bool IsPumpedRun(IMethodSymbol method) =>
            method.Name == "Run" && IsMemberOf(method, "PumpedDispatcher", "SlateWindows.Tests");

        public static bool IsAnAssert(IMethodSymbol method) => IsMemberOf(method, "Assert", "Xunit");

        private bool IsAnAssertCall(InvocationExpressionSyntax call) =>
            ModelOf(call).GetSymbolInfo(call).Symbol is IMethodSymbol method && IsAnAssert(method);

        /// <summary>The argument a wait's bound is: the one bound to a
        /// parameter named <c>timeout</c> or <c>millisecondsTimeout</c>, where
        /// the call passes one.</summary>
        public ExpressionSyntax? BoundOf(InvocationExpressionSyntax call, IMethodSymbol method, SemanticModel model)
        {
            if (!method.Parameters.Any(parameter => parameter.Name is "timeout" or "millisecondsTimeout"))
            {
                return null;
            }
            if (model.GetOperation(call) is IInvocationOperation operation)
            {
                return operation.Arguments
                    .Where(argument => argument.ArgumentKind != ArgumentKind.DefaultValue
                        && argument.Parameter?.Name is "timeout" or "millisecondsTimeout"
                        && argument.Syntax is ArgumentSyntax)
                    .Select(argument => ((ArgumentSyntax)argument.Syntax).Expression)
                    .FirstOrDefault();
            }
            return null;
        }

        /// <summary>A bound folded to a span: a <c>TimeSpan</c> folded as
        /// one, an <c>int</c> as milliseconds.</summary>
        public TimeSpan? FoldBound(ExpressionSyntax bound, IMethodSymbol method, SemanticModel model)
        {
            if (model.GetTypeInfo(bound).ConvertedType?.SpecialType != SpecialType.System_Int32)
            {
                return FoldSpan(bound, 0);
            }
            if (FoldNumber(bound, 0) is not { } milliseconds)
            {
                return null;
            }
            return TimeSpan.FromMilliseconds(milliseconds);
        }

        /// <summary>Where a park's bound is a parameter of the member it
        /// stands in (not a lambda's), each call of that member with the
        /// bound it passes, folded (its default where it passes none). Empty
        /// where the bound is no such parameter or nothing calls the member.</summary>
        public List<(InvocationExpressionSyntax Call, string Parameter, TimeSpan? Passed)> BoundsAtCalls(Park park)
        {
            SemanticModel model = ModelOf(park.Call);
            if (park.BoundArgument is not { } argument
                || model.GetSymbolInfo(ClockSyntax.Bare(argument)).Symbol is not IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: not MethodKind.AnonymousFunction } member } parameter)
            {
                return [];
            }
            List<(InvocationExpressionSyntax, string, TimeSpan?)> calls = [];
            foreach (InvocationExpressionSyntax call in CallsOf(member))
            {
                SemanticModel callModel = ModelOf(call);
                TimeSpan? passed = null;
                if (callModel.GetOperation(call) is IInvocationOperation operation
                    && operation.Arguments.FirstOrDefault(argument => SymbolEqualityComparer.Default.Equals(argument.Parameter?.OriginalDefinition, parameter.OriginalDefinition)) is { } given)
                {
                    passed = given.ArgumentKind == ArgumentKind.DefaultValue || given.Syntax is not ArgumentSyntax syntax
                        ? null
                        : FoldBound(syntax.Expression, member, callModel);
                }
                calls.Add((call, parameter.Name, passed));
            }
            return calls;
        }

        /// <summary>Every park of the sources, outside the fact's own thread:
        /// a wait with a bound that is not infinite whose answer is not used,
        /// and a wait with no time limit, whatever reads its answer
        /// (#2168).</summary>
        public IEnumerable<Park> Parks()
        {
            foreach (SyntaxTree tree in sources)
            {
                SemanticModel model = ModelOf(tree.GetRoot());
                foreach (InvocationExpressionSyntax call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (ClockSyntax.NameCalled(call.Expression) is not ("Wait" or "WaitAll" or "WaitOne" or "SignalAndWait" or "Join" or "SpinUntil" or "Hold")
                        || model.GetSymbolInfo(call).Symbol is not IMethodSymbol method
                        || !IsAWait(method))
                    {
                        continue;
                    }
                    if (!method.Parameters.Any(parameter => parameter.Name is "timeout" or "millisecondsTimeout"))
                    {
                        // An overload with no timeout: it never runs out.
                        if (IsParked(call))
                        {
                            yield return new Park(call, method, null, null, Untimed: true);
                        }
                        continue;
                    }
                    if (method.ReturnType.SpecialType != SpecialType.System_Boolean)
                    {
                        continue;
                    }
                    // A hold that names no bound waits Parks.Bound.
                    ExpressionSyntax? bound = BoundOf(call, method, model);
                    if (bound is null && !IsAHold(method))
                    {
                        continue;
                    }
                    TimeSpan? folded = bound is null ? (_holdBound ??= ParkBoundIn(compilation)) : FoldBound(bound, method, model);
                    if (folded == TimeSpan.Zero)
                    {
                        // A poll, which answers at once and never parks.
                        continue;
                    }
                    if (folded is { } span && span < TimeSpan.Zero)
                    {
                        // Timeout.Infinite, InfiniteTimeSpan or any negative:
                        // it never runs out either.
                        if (IsParked(call))
                        {
                            yield return new Park(call, method, bound, folded, Untimed: true);
                        }
                        continue;
                    }
                    if (!IsParked(call))
                    {
                        continue;
                    }
                    _reading = call;
                    bool used = IsUsed(call);
                    _reading = null;
                    if (used)
                    {
                        continue;
                    }
                    yield return new Park(call, method, bound, folded);
                }
            }
        }

        // ---- Awaits (#2168) ----

        /// <summary>One await rule 5 reads as a park (#2168): the await,
        /// whether an arm of it never runs out, the bound of each arm that
        /// throws when it runs out (null where it does not fold), and the
        /// gates 5c follows: a <c>TaskCompletionSource</c>'s Task or a
        /// semaphore an arm waits on itself.</summary>
        public sealed record AwaitPark(AwaitExpressionSyntax Await, bool Untimed, IReadOnlyList<TimeSpan?> Bounds, IReadOnlyList<ExpressionSyntax> Gates);

        /// <summary>How an awaited task ends, as rule 5 reads it.</summary>
        private enum Ending
        {
            /// <summary>Not a form rule 5 reads: product work, a helper's
            /// task, a local, a timed semaphore, a poll.</summary>
            Unread,

            /// <summary>It never runs out.</summary>
            Untimed,

            /// <summary>It throws when its bound runs out.</summary>
            Throws,
        }

        /// <summary>Every await of the sources that parks outside the fact's
        /// own thread (#2168). An arm of an await is its operand under
        /// parentheses, casts and <c>ConfigureAwait</c>, or either side of a
        /// <c>?:</c>. An await with an arm that never runs out is an untimed
        /// park, whatever reads it. One whose arms throw when they run out is
        /// a park with their bounds only where a catch in its own function
        /// swallows the expiry.</summary>
        public IEnumerable<AwaitPark> AwaitParks()
        {
            foreach (SyntaxTree tree in sources)
            {
                SemanticModel model = ModelOf(tree.GetRoot());
                foreach (AwaitExpressionSyntax awaited in tree.GetRoot().DescendantNodes().OfType<AwaitExpressionSyntax>())
                {
                    bool untimed = false;
                    List<TimeSpan?> bounds = [];
                    List<ExpressionSyntax> gates = [];
                    foreach (ExpressionSyntax arm in ArmsOf(awaited.Expression))
                    {
                        Ending ending = EndingOf(arm, model, gates, out TimeSpan? bound, 0);
                        untimed |= ending == Ending.Untimed;
                        if (ending == Ending.Throws)
                        {
                            bounds.Add(bound);
                        }
                    }
                    if ((untimed || (bounds.Count > 0 && SwallowsItsExpiry(awaited, model))) && IsParked(awaited))
                    {
                        yield return new AwaitPark(awaited, untimed, bounds, gates);
                    }
                }
            }
        }

        /// <summary>The tasks an await's operand may be: itself under its
        /// parentheses, casts and <c>ConfigureAwait</c>, or each side of a
        /// <c>?:</c>.</summary>
        private static List<ExpressionSyntax> ArmsOf(ExpressionSyntax operand)
        {
            ExpressionSyntax bare = ClockSyntax.Bare(operand);
            if (bare is ConditionalExpressionSyntax both)
            {
                return [.. ArmsOf(both.WhenTrue), .. ArmsOf(both.WhenFalse)];
            }
            if (bare is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" } configured })
            {
                return ArmsOf(configured.Expression);
            }
            return [bare];
        }

        /// <summary>How one arm of an await ends (#2168). The gate it waits
        /// on is added to <paramref name="gates"/>, and an arm that throws
        /// gives its bound folded (null where it does not fold). A bound that
        /// folds to zero is a poll, which never parks.</summary>
        private Ending EndingOf(ExpressionSyntax arm, SemanticModel model, List<ExpressionSyntax> gates, out TimeSpan? bound, int depth)
        {
            bound = null;
            if (arm is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Task" } && TaskGate(arm) is { } source)
            {
                gates.Add(source);
                return Ending.Untimed;
            }
            if (arm is not InvocationExpressionSyntax call || model.GetSymbolInfo(call).Symbol is not IMethodSymbol method)
            {
                return Ending.Unread;
            }
            bool task = IsMemberOf(method, "Task", "System.Threading.Tasks");
            if (method.Name == "WaitAsync" && (task || IsMemberOf(method, "SemaphoreSlim", "System.Threading")))
            {
                ExpressionSyntax? limit = BoundOf(call, method, model);
                TimeSpan? folded = limit is null ? null : FoldBound(limit, method, model);
                bool never = limit is null || folded < TimeSpan.Zero;
                if (folded == TimeSpan.Zero || (!never && !task))
                {
                    // A poll, or a timed semaphore: rule 5 does not read it.
                    return Ending.Unread;
                }
                if (ReceiverOf(call.Expression) is { } receiver && (task ? TaskGate(receiver) : receiver) is { } gate)
                {
                    gates.Add(gate);
                }
                bound = never ? null : folded;
                return never ? Ending.Untimed : Ending.Throws;
            }
            if (method.Name == "Delay" && task)
            {
                return ArgumentNamed(call, model, "delay", "millisecondsDelay") is { } delay && FoldBound(delay, method, model) < TimeSpan.Zero
                    ? Ending.Untimed
                    : Ending.Unread;
            }
            if (method.Name is "WhenAll" or "WhenAny" && task && depth < StepLimit && call.ArgumentList.Arguments.Count > 0)
            {
                // WhenAll ends only once every task has, so one untimed task
                // holds it; WhenAny ends with its first, so only all of them do.
                return NeverEnds(call.ArgumentList.Arguments.Select(argument => argument.Expression), method.Name == "WhenAll", model, depth + 1)
                    ? Ending.Untimed
                    : Ending.Unread;
            }
            return Ending.Unread;
        }

        /// <summary>Whether the tasks a <c>Task.WhenAll</c> (any of them) or a
        /// <c>Task.WhenAny</c> (all of them) is handed can leave it with no
        /// time limit. A <c>?:</c> hands over either side, so one side is
        /// enough. An array or a collection expression written in the call is
        /// read by its elements.</summary>
        private bool NeverEnds(IEnumerable<ExpressionSyntax?> tasks, bool any, SemanticModel model, int depth)
        {
            bool[] never = [.. tasks.Select(task => task is not null && ArmsOf(task).Any(arm => ElementsOf(arm) is { } elements
                ? NeverEnds(elements, any, model, depth)
                : EndingOf(arm, model, [], out _, depth) == Ending.Untimed))];
            return any ? never.Any(each => each) : never.Length > 0 && never.All(each => each);
        }

        /// <summary>The elements of an array or a collection expression
        /// written in place, a spread as null, for it is other work; null for
        /// any other expression.</summary>
        private static IEnumerable<ExpressionSyntax?>? ElementsOf(ExpressionSyntax tasks) => tasks switch
        {
            CollectionExpressionSyntax collection => collection.Elements.Select(element => (element as ExpressionElementSyntax)?.Expression),
            ArrayCreationExpressionSyntax { Initializer: { } elements } => elements.Expressions,
            ImplicitArrayCreationExpressionSyntax { Initializer: { } elements } => elements.Expressions,
            _ => null,
        };

        /// <summary>The argument a call binds to a parameter of one of these
        /// names, where it passes one.</summary>
        private static ExpressionSyntax? ArgumentNamed(InvocationExpressionSyntax call, SemanticModel model, params string[] names) =>
            model.GetOperation(call) is IInvocationOperation operation
                ? operation.Arguments
                    .Where(argument => argument.ArgumentKind != ArgumentKind.DefaultValue
                        && argument.Parameter is { } parameter && names.Contains(parameter.Name))
                    .Select(argument => argument.Syntax)
                    .OfType<ArgumentSyntax>()
                    .Select(argument => argument.Expression)
                    .FirstOrDefault()
                : null;

        /// <summary>Whether a catch in the await's own function swallows a
        /// timed await's expiry: a catch of a try whose block holds the
        /// await, with no filter, of every exception, <c>Exception</c> or
        /// <c>TimeoutException</c>, whose block throws nothing.</summary>
        private static bool SwallowsItsExpiry(AwaitExpressionSyntax awaited, SemanticModel model) =>
            awaited.Ancestors()
                .TakeWhile(around => !ClockSyntax.IsFunction(around))
                .OfType<TryStatementSyntax>()
                .Where(attempt => attempt.Block.Span.Contains(awaited.Span))
                .SelectMany(attempt => attempt.Catches)
                .Any(handler => handler.Filter is null
                    && (handler.Declaration is null
                        || model.GetTypeInfo(handler.Declaration.Type).Type?.ToDisplayString() is "System.Exception" or "System.TimeoutException")
                    && !handler.Block.DescendantNodes().Any(node => node is ThrowStatementSyntax or ThrowExpressionSyntax));

        // ---- Scope: what runs on the fact's own thread ----

        /// <summary>Whether a wait's innermost function is a park's: none of
        /// a fact's body, a lambda StaThread or a one-level wrapper of it,
        /// PumpedDispatcher.Run or an Assert runs, or a Dispose.</summary>
        public bool IsParked(SyntaxNode wait)
        {
            SyntaxNode? function = wait.Ancestors().FirstOrDefault(node =>
                node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax
                    or AccessorDeclarationSyntax or PropertyDeclarationSyntax or IndexerDeclarationSyntax or FieldDeclarationSyntax);
            switch (function)
            {
                case BaseMethodDeclarationSyntax method:
                    return ModelOf(method).GetDeclaredSymbol(method) is not IMethodSymbol declared
                        || !(IsAFact(declared) || ImplementsDispose(declared));
                case AnonymousFunctionExpressionSyntax lambda:
                    return !RunsOnTheFactsThread(lambda);
                default:
                    return true;
            }
        }

        public static bool IsAFact(IMethodSymbol method) => method.GetAttributes().Any(attribute =>
        {
            for (INamedTypeSymbol? type = attribute.AttributeClass; type is not null; type = type.BaseType)
            {
                if (type.Name == "FactAttribute" && type.ContainingNamespace?.ToDisplayString() == "Xunit")
                {
                    return true;
                }
            }
            return false;
        });

        public static bool ImplementsDispose(IMethodSymbol method)
        {
            foreach (INamedTypeSymbol contract in method.ContainingType.AllInterfaces)
            {
                if (contract.ToDisplayString() is not ("System.IDisposable" or "System.IAsyncDisposable"))
                {
                    continue;
                }
                foreach (IMethodSymbol member in contract.GetMembers().OfType<IMethodSymbol>())
                {
                    if (SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Whether a lambda is handed to a call that runs it on the
        /// fact's thread: StaThread.Run or RunPumped as their body, a member
        /// that hands its own delegate parameter to one of them, PumpedDispatcher.Run, or an
        /// Assert method.</summary>
        public bool RunsOnTheFactsThread(AnonymousFunctionExpressionSyntax lambda)
        {
            ExpressionSyntax handed = ClockSyntax.Outermost(lambda);
            if (ClockSyntax.TakenBy(handed) is not InvocationExpressionSyntax taking
                || ModelOf(taking).GetSymbolInfo(taking).Symbol is not IMethodSymbol method)
            {
                return false;
            }
            IMethodSymbol declared = (method.ReducedFrom ?? method).OriginalDefinition;
            if (IsAnAssert(declared) || IsPumpedRun(declared))
            {
                return true;
            }
            IParameterSymbol? parameter = ParameterOf(handed, taking);
            if (IsStaRun(declared))
            {
                return parameter?.Name == "body";
            }
            if (IsGateJourneyRun(declared))
            {
                // The seam runs both on the thread that calls it, so they
                // are on the fact's thread only where the call is.
                return parameter?.Name is "journey" or "teardown" && !IsParked(taking);
            }
            return parameter is not null && StaWrappers().Contains((declared, parameter.Ordinal));
        }

        /// <summary>The parameter an argument is bound to.</summary>
        public IParameterSymbol? ParameterOf(ExpressionSyntax argument, ExpressionSyntax call) =>
            ModelOf(call).GetOperation(call) switch
            {
                IInvocationOperation invocation => invocation.Arguments
                    .FirstOrDefault(bound => bound.Syntax is ArgumentSyntax syntax && syntax.Expression == argument)?.Parameter?.OriginalDefinition,
                IObjectCreationOperation creation => creation.Arguments
                    .FirstOrDefault(bound => bound.Syntax is ArgumentSyntax syntax && syntax.Expression == argument)?.Parameter?.OriginalDefinition,
                _ => null,
            };

        /// <summary>The members that hand one of their own delegate
        /// parameters to StaThread.Run or RunPumped as its body, by
        /// parameter.</summary>
        private HashSet<(ISymbol Method, int Parameter)> StaWrappers()
        {
            if (_staWrappers is not null)
            {
                return _staWrappers;
            }
            HashSet<(ISymbol, int)> wrappers = new(new WrapperComparer());
            foreach (SyntaxTree tree in sources)
            {
                SemanticModel? model = null;
                foreach (InvocationExpressionSyntax call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (ClockSyntax.NameCalled(call.Expression) is not ("Run" or "RunPumped"))
                    {
                        continue;
                    }
                    model ??= ModelOf(tree.GetRoot());
                    if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol run || !IsStaRun(run))
                    {
                        continue;
                    }
                    ExpressionSyntax? body = ClockSyntax.ArgumentFor(call, model, "body");
                    foreach (IParameterSymbol parameter in body is null ? [] : HandedParameters(ClockSyntax.Bare(body), model))
                    {
                        if (parameter.ContainingSymbol is IMethodSymbol wrapper && !IsStaRun(wrapper))
                        {
                            wrappers.Add((wrapper.OriginalDefinition, parameter.Ordinal));
                        }
                    }
                }
            }
            return _staWrappers = wrappers;
        }

        /// <summary>The wrapper's own delegate parameters a StaThread body
        /// runs: the parameter itself, or each one a lambda invokes in its own
        /// code, as <c>OnOwnThread</c>'s <c>() =&gt; { ... body(); ... }</c>
        /// does (one level; a lambda or local function nested in that lambda
        /// does not count). A body that calls <c>log(); body();</c> runs both.</summary>
        private static List<IParameterSymbol> HandedParameters(ExpressionSyntax body, SemanticModel model)
        {
            if (model.GetSymbolInfo(body).Symbol is IParameterSymbol direct)
            {
                return [direct];
            }
            if (body is not AnonymousFunctionExpressionSyntax lambda)
            {
                return [];
            }
            List<IParameterSymbol> handed = [];
            foreach (InvocationExpressionSyntax invoked in lambda.Body
                .DescendantNodesAndSelf(node => node == lambda.Body || node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .OfType<InvocationExpressionSyntax>())
            {
                ExpressionSyntax callee = invoked.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke" } access
                    ? access.Expression
                    : invoked.Expression;
                if (model.GetSymbolInfo(ClockSyntax.Bare(callee)).Symbol is IParameterSymbol parameter
                    && parameter.ContainingSymbol is IMethodSymbol { MethodKind: not MethodKind.AnonymousFunction }
                    && !handed.Contains(parameter, SymbolEqualityComparer.Default))
                {
                    handed.Add(parameter);
                }
            }
            return handed;
        }

        private sealed class WrapperComparer : IEqualityComparer<(ISymbol Method, int Parameter)>
        {
            public bool Equals((ISymbol Method, int Parameter) x, (ISymbol Method, int Parameter) y) =>
                x.Parameter == y.Parameter && SymbolEqualityComparer.Default.Equals(x.Method, y.Method);

            public int GetHashCode((ISymbol Method, int Parameter) obj) =>
                HashCode.Combine(SymbolEqualityComparer.Default.GetHashCode(obj.Method), obj.Parameter);
        }

        // ---- The fold ----

        /// <summary>A static readonly or const field's initialiser, folded.</summary>
        public TimeSpan? FoldField(IFieldSymbol field) =>
            InitializerOf(field) is { } value ? FoldSpan(value, 1) : null;

        /// <summary>An optional TimeSpan? argument, folded: its default where
        /// the call passes none or passes null.</summary>
        public TimeSpan? FoldOptional(InvocationExpressionSyntax call, SemanticModel model, string parameter, TimeSpan? absent)
        {
            if (model.GetOperation(call) is not IInvocationOperation operation)
            {
                return null;
            }
            IArgumentOperation? argument = operation.Arguments.FirstOrDefault(candidate => candidate.Parameter?.Name == parameter);
            if (argument is null || argument.ArgumentKind == ArgumentKind.DefaultValue || argument.Syntax is not ArgumentSyntax syntax)
            {
                return absent;
            }
            ExpressionSyntax value = ClockSyntax.Bare(syntax.Expression);
            return value.IsKind(SyntaxKind.NullLiteralExpression) || value.IsKind(SyntaxKind.DefaultLiteralExpression)
                ? absent
                : FoldSpan(value, 0);
        }

        private static ExpressionSyntax? InitializerOf(IFieldSymbol field) =>
            field.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } value }
                ? value
                : null;

        /// <summary>A local's one value: its initialiser, where nothing
        /// assigns it again.</summary>
        private ExpressionSyntax? OnceValueOf(ILocalSymbol local)
        {
            if (local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not VariableDeclaratorSyntax { Initializer.Value: { } value } declarator)
            {
                return null;
            }
            SyntaxNode? scope = ClockSyntax.FunctionAround(declarator);
            if (scope is null)
            {
                return null;
            }
            SemanticModel model = ModelOf(scope);
            foreach (IdentifierNameSyntax name in scope.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (name.Identifier.ValueText != local.Name
                    || !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, local))
                {
                    continue;
                }
                if (IsWritten(name))
                {
                    return null;
                }
            }
            return value;
        }

        private static bool IsWritten(ExpressionSyntax name) => name.Parent switch
        {
            AssignmentExpressionSyntax assignment => assignment.Left == name,
            PrefixUnaryExpressionSyntax prefix => prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression),
            PostfixUnaryExpressionSyntax postfix => postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression),
            ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None) && !argument.RefKindKeyword.IsKind(SyntaxKind.InKeyword),
            _ => false,
        };

        public TimeSpan? FoldSpan(ExpressionSyntax expression, int depth)
        {
            if (depth > 6)
            {
                return null;
            }
            expression = ClockSyntax.Bare(expression);
            SemanticModel model = ModelOf(expression);
            switch (expression)
            {
                case InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } call
                    when model.GetSymbolInfo(call).Symbol is IMethodSymbol { IsStatic: true } factory
                        && IsMemberOf(factory, "TimeSpan", "System"):
                    if (FoldNumber(call.ArgumentList.Arguments[0].Expression, depth + 1) is not { } amount)
                    {
                        return null;
                    }
                    return factory.Name switch
                    {
                        "FromMilliseconds" => TimeSpan.FromMilliseconds(amount),
                        "FromSeconds" => TimeSpan.FromSeconds(amount),
                        "FromMinutes" => TimeSpan.FromMinutes(amount),
                        "FromHours" => TimeSpan.FromHours(amount),
                        "FromTicks" => TimeSpan.FromTicks((long)amount),
                        _ => null,
                    };
                case BinaryExpressionSyntax sum when sum.IsKind(SyntaxKind.AddExpression) || sum.IsKind(SyntaxKind.SubtractExpression):
                    if (FoldSpan(sum.Left, depth + 1) is not { } left || FoldSpan(sum.Right, depth + 1) is not { } right)
                    {
                        return null;
                    }
                    return sum.IsKind(SyntaxKind.AddExpression) ? left + right : left - right;
                case BinaryExpressionSyntax product when product.IsKind(SyntaxKind.MultiplyExpression) || product.IsKind(SyntaxKind.DivideExpression):
                    bool spanFirst = IsATimeSpan(product.Left, model);
                    if (FoldSpan(spanFirst ? product.Left : product.Right, depth + 1) is not { } span
                        || FoldNumber(spanFirst ? product.Right : product.Left, depth + 1) is not { } factor)
                    {
                        return null;
                    }
                    if (product.IsKind(SyntaxKind.MultiplyExpression))
                    {
                        return span * factor;
                    }
                    if (!spanFirst || factor == 0)
                    {
                        return null;
                    }
                    return span / factor;
                case IdentifierNameSyntax or MemberAccessExpressionSyntax:
                    switch (model.GetSymbolInfo(expression).Symbol)
                    {
                        case IFieldSymbol { Name: "InfiniteTimeSpan" } infinite when infinite.ContainingType.Name == "Timeout":
                            return Timeout.InfiniteTimeSpan;
                        case IFieldSymbol known when known.ContainingType.Name == "TimeSpan" && known.ContainingNamespace?.ToDisplayString() == "System":
                            return known.Name switch
                            {
                                "Zero" => TimeSpan.Zero,
                                "MaxValue" => TimeSpan.MaxValue,
                                _ => null,
                            };
                        case IFieldSymbol field when (field.IsConst || (field.IsStatic && field.IsReadOnly)) && InitializerOf(field) is { } value:
                            return FoldSpan(value, depth + 1);
                        case ILocalSymbol local when OnceValueOf(local) is { } value:
                            return FoldSpan(value, depth + 1);
                    }
                    return null;
            }
            return null;
        }

        private static bool IsATimeSpan(ExpressionSyntax expression, SemanticModel model) =>
            model.GetTypeInfo(expression).Type is { Name: "TimeSpan" };

        public double? FoldNumber(ExpressionSyntax expression, int depth)
        {
            if (depth > 6)
            {
                return null;
            }
            SemanticModel model = ModelOf(expression);
            Optional<object?> constant = model.GetConstantValue(expression);
            if (constant.HasValue && constant.Value is not null and not string and not bool)
            {
                return Convert.ToDouble(constant.Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            expression = ClockSyntax.Bare(expression);
            switch (expression)
            {
                case PrefixUnaryExpressionSyntax negated when negated.IsKind(SyntaxKind.UnaryMinusExpression):
                    return -FoldNumber(negated.Operand, depth + 1);
                case BinaryExpressionSyntax binary:
                    if (FoldNumber(binary.Left, depth + 1) is not { } left || FoldNumber(binary.Right, depth + 1) is not { } right)
                    {
                        return null;
                    }
                    return binary.Kind() switch
                    {
                        SyntaxKind.AddExpression => left + right,
                        SyntaxKind.SubtractExpression => left - right,
                        SyntaxKind.MultiplyExpression => left * right,
                        SyntaxKind.DivideExpression when right != 0 => left / right,
                        _ => null,
                    };
                case IdentifierNameSyntax or MemberAccessExpressionSyntax:
                    return model.GetSymbolInfo(expression).Symbol switch
                    {
                        IFieldSymbol field when field.IsStatic && field.IsReadOnly && InitializerOf(field) is { } value => FoldNumber(value, depth + 1),
                        ILocalSymbol local when OnceValueOf(local) is { } value => FoldNumber(value, depth + 1),
                        _ => null,
                    };
            }
            return null;
        }

        // ---- Answer used ----

        /// <summary>Whether a wait's answer is used. The field and property
        /// records it reaches are added to <see cref="Records"/>.</summary>
        public bool IsUsed(InvocationExpressionSyntax wait) => Flows(wait, false, 0) || PolledLocalUsed(wait);

        /// <summary>A poll whose condition writes a local of the function
        /// around it (captured, or an out argument) and answers true once that
        /// local holds what it looked for: on the expiry the local still holds
        /// nothing (null, read as false), so a read of it after the poll
        /// carries the answer (#2150 W3, the gate's AwaitDiagnostic,
        /// TryWaitForElement and FindDescendantWithin).</summary>
        private bool PolledLocalUsed(InvocationExpressionSyntax wait)
        {
            if (wait.ArgumentList.Arguments.FirstOrDefault()?.Expression is not AnonymousFunctionExpressionSyntax condition
                || ClockSyntax.FunctionAround(wait) is not { } function)
            {
                return false;
            }
            SemanticModel model = ModelOf(function);
            HashSet<ILocalSymbol> written = new(SymbolEqualityComparer.Default);
            foreach (SyntaxNode node in condition.Body.DescendantNodesAndSelf())
            {
                ExpressionSyntax? target = node switch
                {
                    AssignmentExpressionSyntax assignment => assignment.Left,
                    ArgumentSyntax { RefKindKeyword.ValueText: "out" } outArgument => outArgument.Expression,
                    _ => null,
                };
                if (target is not null
                    && model.GetSymbolInfo(ClockSyntax.Bare(target)).Symbol is ILocalSymbol local
                    && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is { } declared
                    && function.Span.Contains(declared.Span)
                    && !condition.Span.Contains(declared.Span))
                {
                    written.Add(local);
                }
            }
            foreach (ILocalSymbol local in written)
            {
                if (!NullOnTheExpiry(condition, local, model))
                {
                    continue;
                }
                foreach (IdentifierNameSyntax read in function.DescendantNodes().OfType<IdentifierNameSyntax>())
                {
                    if (read.SpanStart > wait.Span.End
                        && read.Identifier.ValueText == local.Name
                        && !IsWritten(read)
                        && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(read).Symbol, local)
                        && Flows(read, false, 1))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Null is the expiry's value only for an answer that is not
        /// a bool: a bool? through ?. is false on the expiry (#2150 pass 5,
        /// F3).</summary>
        private bool HoldsNullOnTheExpiry(ExpressionSyntax expression) =>
            ModelOf(expression).GetTypeInfo(expression).Type is { } type
            && type.SpecialType != SpecialType.System_Boolean
            && !(type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                && nullable.TypeArguments[0].SpecialType == SpecialType.System_Boolean);

        /// <summary>The poll's premise (spec 787): it answers true only once
        /// the local holds something, so on the expiry the local is still
        /// null. Every return in the condition's own code is <c>false</c>,
        /// a test that the local is not null, or <c>true</c> inside an if
        /// whose condition is that test or a <c>||</c> with it as a term
        /// (#2150 pass 5, F4).</summary>
        private static bool NullOnTheExpiry(AnonymousFunctionExpressionSyntax condition, ILocalSymbol local, SemanticModel model)
        {
            bool IsTheLocal(ExpressionSyntax candidate) =>
                SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(ClockSyntax.Bare(candidate)).Symbol, local);
            bool TestsNotNull(ExpressionSyntax test) => ClockSyntax.Bare(test) switch
            {
                IsPatternExpressionSyntax { Pattern: UnaryPatternSyntax { Pattern: ConstantPatternSyntax { Expression: LiteralExpressionSyntax nothing } } } pattern
                    => nothing.IsKind(SyntaxKind.NullLiteralExpression) && IsTheLocal(pattern.Expression),
                BinaryExpressionSyntax compared when compared.IsKind(SyntaxKind.NotEqualsExpression)
                    => compared.Right.IsKind(SyntaxKind.NullLiteralExpression) && IsTheLocal(compared.Left),
                _ => false,
            };
            bool HasTheTest(ExpressionSyntax test) => ClockSyntax.Bare(test) is BinaryExpressionSyntax either && either.IsKind(SyntaxKind.LogicalOrExpression)
                ? HasTheTest(either.Left) || HasTheTest(either.Right)
                : TestsNotNull(test);
            List<(ExpressionSyntax Value, SyntaxNode At)> answers = condition.ExpressionBody is { } body
                ? [(body, body)]
                : [.. condition.Body
                    .DescendantNodes(node => node == condition.Body || node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                    .OfType<ReturnStatementSyntax>()
                    .Where(returned => returned.Expression is not null)
                    .Select(returned => (returned.Expression!, (SyntaxNode)returned))];
            return answers.Count > 0 && answers.All(answer => ClockSyntax.Bare(answer.Value) switch
            {
                LiteralExpressionSyntax no when no.IsKind(SyntaxKind.FalseLiteralExpression) => true,
                LiteralExpressionSyntax yes when yes.IsKind(SyntaxKind.TrueLiteralExpression) =>
                    answer.At.Ancestors().TakeWhile(around => around != condition).OfType<IfStatementSyntax>().FirstOrDefault() is { } guard
                    && guard.Statement.Span.Contains(answer.At.Span)
                    && HasTheTest(guard.Condition),
                _ => TestsNotNull(answer.Value),
            });
        }

        /// <summary>Where an expression of the answer goes. <paramref
        /// name="expiry"/> is the value it holds when the wait ran out: true,
        /// false, or null where the expiry does not decide it.</summary>
        private bool Flows(ExpressionSyntax expression, bool? expiry, int steps)
        {
            if (steps > StepLimit)
            {
                return false;
            }
            SyntaxNode? parent = expression.Parent;
            switch (parent)
            {
                case ParenthesizedExpressionSyntax or CastExpressionSyntax or CheckedExpressionSyntax:
                    return Flows((ExpressionSyntax)parent, expiry, steps);
                case PostfixUnaryExpressionSyntax forgiven when forgiven.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    return Flows(forgiven, expiry, steps);
                case PrefixUnaryExpressionSyntax negation when negation.IsKind(SyntaxKind.LogicalNotExpression):
                    return Flows(negation, expiry is { } value ? (bool?)!value : null, steps);
                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression):
                    bool both = binary.IsKind(SyntaxKind.LogicalAndExpression);
                    // The right operand runs only when the left let it, so an
                    // answer on the right decides the whole; one on the left
                    // decides it only by short-circuit.
                    bool? whole = binary.Right == expression
                        ? expiry
                        : both ? (expiry == false ? (bool?)false : null) : (expiry == true ? (bool?)true : null);
                    return Flows(binary, whole, steps);
                // gate?.Wait(...) is the answer, or null with no gate; on the
                // left of ?? it is the whole whenever it is not null.
                case ConditionalAccessExpressionSyntax access when access.WhenNotNull == expression:
                    return Flows(access, expiry, steps);
                // x ?? throw: an expiry that leaves x null throws.
                case BinaryExpressionSyntax thrown when thrown.IsKind(SyntaxKind.CoalesceExpression) && thrown.Left == expression
                    && ClockSyntax.Bare(thrown.Right) is ThrowExpressionSyntax raised && HoldsNullOnTheExpiry(expression):
                    return (expiry == false && ThrowEnd(raised, steps) == PathEnd.Counts) || Flows(thrown, null, steps);
                case BinaryExpressionSyntax coalesced when coalesced.IsKind(SyntaxKind.CoalesceExpression) && coalesced.Left == expression:
                    return Flows(coalesced, expiry, steps);
                // A value tested against null: null reads as false (a poll's
                // local that still holds nothing).
                case IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax { Expression: LiteralExpressionSyntax nothing } } tested
                    when tested.Expression == expression && nothing.IsKind(SyntaxKind.NullLiteralExpression) && HoldsNullOnTheExpiry(expression):
                    return Flows(tested, expiry is { } isNull ? !isNull : null, steps);
                case IsPatternExpressionSyntax { Pattern: UnaryPatternSyntax { Pattern: ConstantPatternSyntax { Expression: LiteralExpressionSyntax nothing } } } tested
                    when tested.Expression == expression && nothing.IsKind(SyntaxKind.NullLiteralExpression) && HoldsNullOnTheExpiry(expression):
                    return Flows(tested, expiry, steps);
                case BinaryExpressionSyntax compared when (compared.IsKind(SyntaxKind.EqualsExpression) || compared.IsKind(SyntaxKind.NotEqualsExpression))
                    && compared.Left == expression && compared.Right.IsKind(SyntaxKind.NullLiteralExpression) && HoldsNullOnTheExpiry(expression):
                    return Flows(compared, compared.IsKind(SyntaxKind.EqualsExpression) ? (expiry is { } isNull2 ? !isNull2 : null) : expiry, steps);
                case ConditionalExpressionSyntax conditional when conditional.Condition == expression:
                    return ConditionalUses(conditional, expiry, steps);
                case IfStatementSyntax branch when branch.Condition == expression:
                    return IfUses(branch, expiry, steps);
                case WhileStatementSyntax loop when loop.Condition == expression:
                    return After(loop, steps) == PathEnd.Counts;
                case DoStatementSyntax loop when loop.Condition == expression:
                    return After(loop, steps) == PathEnd.Counts;
                case ForStatementSyntax loop when loop.Condition == expression:
                    return After(loop, steps) == PathEnd.Counts;
                case ArgumentSyntax { Parent: ArgumentListSyntax { Parent: ExpressionSyntax taking } }:
                    return ArgumentUses(expression, taking, expiry, steps);
                case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }:
                    return ModelOf(declarator).GetDeclaredSymbol(declarator) is ILocalSymbol local && LocalUses(local, expiry, steps + 1);
                case AssignmentExpressionSyntax assignment when assignment.Right == expression && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression):
                    switch (ModelOf(assignment).GetSymbolInfo(assignment.Left).Symbol)
                    {
                        case ILocalSymbol stored:
                            return LocalUses(stored, expiry, steps + 1);
                        case ISymbol kept when kept is IFieldSymbol or IPropertySymbol:
                            return RecordCounts(kept);
                        default:
                            return false;
                    }
                case ReturnStatementSyntax:
                    return ReturnUses(parent, expiry, steps);
                case ArrowExpressionClauseSyntax arrow when arrow.Expression == expression:
                    return ReturnUses(arrow, expiry, steps);
                case AnonymousFunctionExpressionSyntax lambda when lambda.ExpressionBody == expression:
                    return ReturnUses(lambda, expiry, steps);
                case MemberAccessExpressionSyntax access when access.Expression == expression:
                    return CarrierUses(access, expiry, steps);
                case AwaitExpressionSyntax awaited:
                    return Flows(awaited, expiry, steps + 1);
                default:
                    return false;
            }
        }

        /// <summary><c>Task&lt;T&gt;.Result</c> and
        /// <c>GetAwaiter().GetResult()</c> carry a task's answer (rule 6).</summary>
        private bool CarrierUses(MemberAccessExpressionSyntax access, bool? expiry, int steps)
        {
            string member = access.Name.Identifier.ValueText;
            if (member == "Result")
            {
                return Flows(access, expiry, steps + 1);
            }
            if (member == "GetAwaiter"
                && access.Parent is InvocationExpressionSyntax awaiter
                && awaiter.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetResult" } next
                && next.Parent is InvocationExpressionSyntax result)
            {
                return Flows(result, expiry, steps + 1);
            }
            return false;
        }

        /// <summary>Rule 4 for a <c>?:</c>: the expiry's arm throws, or hands
        /// back an exception from a fault seam (rule 2).</summary>
        private bool ConditionalUses(ConditionalExpressionSyntax conditional, bool? expiry, int steps)
        {
            if (expiry is not { } value)
            {
                return false;
            }
            ExpressionSyntax arm = ClockSyntax.Bare(value ? conditional.WhenTrue : conditional.WhenFalse);
            if (arm is ThrowExpressionSyntax)
            {
                return ThrowEnd(arm, steps) == PathEnd.Counts;
            }
            SemanticModel model = ModelOf(conditional);
            return arm is BaseObjectCreationExpressionSyntax creation
                && IsAnException(model.GetTypeInfo(creation).Type)
                && ReturnedFromAFaultSeam(ClockSyntax.Outermost(conditional));
        }

        private static bool IsAnException(ITypeSymbol? type)
        {
            for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
            {
                if (current.Name == "Exception" && current.ContainingNamespace?.ToDisplayString() == "System")
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Whether an expression is what a lambda whose delegate
        /// returns an exception gives back.</summary>
        private bool ReturnedFromAFaultSeam(ExpressionSyntax value)
        {
            AnonymousFunctionExpressionSyntax? lambda = value.Parent switch
            {
                AnonymousFunctionExpressionSyntax body when body.ExpressionBody == value => body,
                ReturnStatementSyntax ret => ClockSyntax.FunctionAround(ret) as AnonymousFunctionExpressionSyntax,
                _ => null,
            };
            return lambda is not null
                && ModelOf(lambda).GetTypeInfo(lambda).ConvertedType is INamedTypeSymbol { DelegateInvokeMethod: { } invoke }
                && IsAnException(invoke.ReturnType);
        }

        /// <summary>Rule 4: an <c>if</c> through the expiry's path.</summary>
        private bool IfUses(IfStatementSyntax branch, bool? expiry, int steps)
        {
            if (expiry is not { } value)
            {
                return false;
            }
            if (value)
            {
                PathEnd taken = Run(branch.Statement, steps);
                return (taken == PathEnd.Falls ? After(branch, steps) : taken) == PathEnd.Counts;
            }
            if (branch.Else is { } otherwise)
            {
                PathEnd taken = Run(otherwise.Statement, steps);
                return (taken == PathEnd.Falls ? After(branch, steps) : taken) == PathEnd.Counts;
            }
            return AlwaysLeaves(branch.Statement) && After(branch, steps) == PathEnd.Counts;
        }

        /// <summary>Whether a catch writes the exception it caught, or a
        /// value built from it, to a record that counts: a local an Assert in
        /// its declaring function reads, or a test-assembly field or property
        /// kept for 5d, whose holders must assert it after the release, as
        /// for a record the expiry's own branch writes.</summary>
        private bool CatchRecords(CatchClauseSyntax handler)
        {
            if (handler.Declaration is not { Identifier.ValueText.Length: > 0 } declaration
                || ModelOf(handler).GetDeclaredSymbol(declaration) is not ILocalSymbol caught)
            {
                return false;
            }
            SemanticModel model = ModelOf(handler);
            bool recorded = false;
            foreach (SyntaxNode write in handler.Block
                .DescendantNodes(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .Where(node => node is AssignmentExpressionSyntax or InvocationExpressionSyntax))
            {
                if (!RunsWheneverTheCatchDoes(write, handler)
                    || RecordWritten(write) is not { } record
                    || !write.DescendantNodes().OfType<IdentifierNameSyntax>()
                        .Any(name => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, caught)))
                {
                    continue;
                }
                // Each such record is kept, so 5d asks its holders for all.
                recorded |= RecordCounts(record);
            }
            return recorded;
        }

        /// <summary>Whether a write in a catch runs whenever the catch does
        /// (the lead's ruling on Codex round 1, M6): no <c>if</c>,
        /// <c>switch</c>, <c>?:</c>, <c>&amp;&amp;</c>, <c>||</c>, <c>??</c>,
        /// loop or lambda stands between them, and no statement before it in
        /// the catch returns, throws or jumps.</summary>
        private static bool RunsWheneverTheCatchDoes(SyntaxNode write, CatchClauseSyntax handler)
        {
            foreach (SyntaxNode step in write.Ancestors().TakeWhile(node => node != handler))
            {
                if (step is IfStatementSyntax or SwitchStatementSyntax or SwitchExpressionSyntax or ConditionalExpressionSyntax
                    or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or WhileStatementSyntax or DoStatementSyntax
                    or ForStatementSyntax or CommonForEachStatementSyntax or TryStatementSyntax
                    || (step is BinaryExpressionSyntax binary && binary.Kind() is SyntaxKind.LogicalAndExpression
                        or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression))
                {
                    return false;
                }
                if (step is StatementSyntax statement && statement.Parent is BlockSyntax block
                    && block.Statements.TakeWhile(each => each != statement).Any(before => before.DescendantNodesAndSelf()
                        .Any(node => node is ReturnStatementSyntax or ThrowStatementSyntax or ThrowExpressionSyntax
                            or BreakStatementSyntax or ContinueStatementSyntax or GotoStatementSyntax)))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool AlwaysLeaves(StatementSyntax statement) =>
            (statement is BlockSyntax block ? block.Statements.LastOrDefault() : statement)
                is ReturnStatementSyntax or ThrowStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax;

        private enum PathEnd
        {
            Counts,
            Fails,
            Falls,
        }

        /// <summary>One statement of the expiry's path: it counts when, before
        /// it makes another wait or leaves its function without a value, it
        /// asserts, throws, writes a record that counts, or returns a value
        /// that is used; it falls through when it does none of these. An
        /// <c>if</c>, a <c>switch</c>, a <c>try</c> and its catches, and a loop
        /// body that may run no time are walked branch by branch: the path
        /// counts only when every branch counts, and fails when one fails, so
        /// the answer does not hang on source order (ruling (d); pass 2-3
        /// fixes, m3). A <c>goto</c> fails it.</summary>
        private PathEnd Run(StatementSyntax statement, int steps)
        {
            switch (statement)
            {
                case BlockSyntax block:
                    foreach (StatementSyntax inner in block.Statements)
                    {
                        PathEnd end = Run(inner, steps);
                        if (end != PathEnd.Falls)
                        {
                            return end;
                        }
                    }
                    return PathEnd.Falls;
                case IfStatementSyntax branch:
                    {
                        PathEnd head = Scan(branch.Condition, steps);
                        if (head != PathEnd.Falls)
                        {
                            return head;
                        }
                        PathEnd taken = Run(branch.Statement, steps);
                        PathEnd other = branch.Else is { } otherwise ? Run(otherwise.Statement, steps) : PathEnd.Falls;
                        return Every(taken, other);
                    }
                case SwitchStatementSyntax choice:
                    {
                        PathEnd head = Scan(choice.Expression, steps);
                        if (head != PathEnd.Falls)
                        {
                            return head;
                        }
                        PathEnd all = choice.Sections.Any(section => section.Labels.Any(label => label is DefaultSwitchLabelSyntax))
                            ? PathEnd.Counts
                            : PathEnd.Falls;
                        foreach (SwitchSectionSyntax section in choice.Sections)
                        {
                            PathEnd end = PathEnd.Falls;
                            foreach (StatementSyntax inner in section.Statements)
                            {
                                end = Run(inner, steps);
                                if (end != PathEnd.Falls)
                                {
                                    break;
                                }
                            }
                            all = Every(all, end);
                        }
                        return all;
                    }
                case TryStatementSyntax attempt:
                    {
                        // The try body and each catch are branches; a finally
                        // runs after whichever ran.
                        PathEnd body = Run(attempt.Block, steps);
                        foreach (CatchClauseSyntax handler in attempt.Catches)
                        {
                            body = Every(body, Run(handler.Block, steps));
                        }
                        if (attempt.Finally is { } last)
                        {
                            PathEnd closing = Run(last.Block, steps);
                            if (closing == PathEnd.Fails || body == PathEnd.Falls)
                            {
                                return closing;
                            }
                        }
                        return body;
                    }
                case WhileStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax or DoStatementSyntax:
                    {
                        // A loop on the path: its head runs first; a body that may
                        // run no time is a branch beside the loop's end.
                        PathEnd head = statement switch
                        {
                            WhileStatementSyntax whileLoop => Scan(whileLoop.Condition, steps),
                            ForStatementSyntax forLoop => InOrder(
                                [forLoop.Declaration, .. forLoop.Initializers, forLoop.Condition], steps),
                            CommonForEachStatementSyntax eachLoop => Scan(eachLoop.Expression, steps),
                            _ => PathEnd.Falls,
                        };
                        if (head != PathEnd.Falls)
                        {
                            return head;
                        }
                        PathEnd body = Run(BodyOf(statement)!, steps);
                        if (statement is DoStatementSyntax doLoop)
                        {
                            return body != PathEnd.Falls ? body : Scan(doLoop.Condition, steps);
                        }
                        return RunsOnlyAgain(statement) ? body : Every(body, PathEnd.Falls);
                    }
                case GotoStatementSyntax:
                    // Too complex to walk: fail closed.
                    return PathEnd.Fails;
                case UsingStatementSyntax or LockStatementSyntax or LabeledStatementSyntax or CheckedStatementSyntax or FixedStatementSyntax:
                    {
                        StatementSyntax inner = statement switch
                        {
                            UsingStatementSyntax used => used.Statement,
                            LockStatementSyntax locked => locked.Statement,
                            LabeledStatementSyntax labeled => labeled.Statement,
                            CheckedStatementSyntax checkedBlock => checkedBlock.Block,
                            _ => ((FixedStatementSyntax)statement).Statement,
                        };
                        PathEnd head = statement switch
                        {
                            UsingStatementSyntax { Expression: { } resource } => Scan(resource, steps),
                            UsingStatementSyntax { Declaration: { } declared } => Scan(declared, steps),
                            LockStatementSyntax locked => Scan(locked.Expression, steps),
                            FixedStatementSyntax fixedStatement => Scan(fixedStatement.Declaration, steps),
                            _ => PathEnd.Falls,
                        };
                        return head != PathEnd.Falls ? head : Run(inner, steps);
                    }
                default:
                    return Scan(statement, steps);
            }
        }

        /// <summary>Two branches of one path: both must count for it to count,
        /// either failing fails it, and otherwise the path goes on past them
        /// (a branch that counts has already ended well).</summary>
        private static PathEnd Every(PathEnd one, PathEnd other) =>
            one == PathEnd.Fails || other == PathEnd.Fails ? PathEnd.Fails
            : one == PathEnd.Counts && other == PathEnd.Counts ? PathEnd.Counts
            : PathEnd.Falls;

        /// <summary>The events of a statement or an expression with no
        /// branch <see cref="Run"/> splits, in the order they run. The arms of
        /// a <c>?:</c> or a <c>switch</c> expression are branches, and the
        /// right side of <c>&amp;&amp;</c>, <c>||</c>, <c>??</c>, <c>??=</c> and
        /// <c>?.</c> may not run, so it is a branch beside nothing.</summary>
        private PathEnd Scan(SyntaxNode node, int steps)
        {
            switch (node)
            {
                case AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax:
                    return PathEnd.Falls;
                case ConditionalExpressionSyntax choice:
                    {
                        PathEnd head = Scan(choice.Condition, steps);
                        return head != PathEnd.Falls ? head : Every(Scan(choice.WhenTrue, steps), Scan(choice.WhenFalse, steps));
                    }
                case BinaryExpressionSyntax shortCircuit when shortCircuit.IsKind(SyntaxKind.LogicalAndExpression)
                    || shortCircuit.IsKind(SyntaxKind.LogicalOrExpression)
                    || shortCircuit.IsKind(SyntaxKind.CoalesceExpression):
                    {
                        PathEnd head = Scan(shortCircuit.Left, steps);
                        return head != PathEnd.Falls ? head : Every(Scan(shortCircuit.Right, steps), PathEnd.Falls);
                    }
                case AssignmentExpressionSyntax coalescing when coalescing.IsKind(SyntaxKind.CoalesceAssignmentExpression):
                    {
                        PathEnd head = Scan(coalescing.Left, steps);
                        return head != PathEnd.Falls ? head : Every(Scan(coalescing.Right, steps), PathEnd.Falls);
                    }
                case ConditionalAccessExpressionSyntax access:
                    {
                        PathEnd head = Scan(access.Expression, steps);
                        return head != PathEnd.Falls ? head : Every(Scan(access.WhenNotNull, steps), PathEnd.Falls);
                    }
                case SwitchExpressionSyntax choice:
                    {
                        PathEnd head = Scan(choice.GoverningExpression, steps);
                        if (head != PathEnd.Falls || choice.Arms.Count == 0)
                        {
                            return head;
                        }
                        PathEnd all = PathEnd.Counts;
                        foreach (SwitchExpressionArmSyntax arm in choice.Arms)
                        {
                            PathEnd guard = arm.WhenClause is { } guardClause ? Scan(guardClause.Condition, steps) : PathEnd.Falls;
                            all = Every(all, guard != PathEnd.Falls ? guard : Scan(arm.Expression, steps));
                        }
                        return all;
                    }
            }
            foreach (SyntaxNode child in node.ChildNodes())
            {
                PathEnd end = Scan(child, steps);
                if (end != PathEnd.Falls)
                {
                    return end;
                }
            }
            return EventOf(node, steps);
        }

        /// <summary>Nodes that run one after another.</summary>
        private PathEnd InOrder(IEnumerable<SyntaxNode?> nodes, int steps)
        {
            foreach (SyntaxNode? node in nodes)
            {
                PathEnd end = node is null ? PathEnd.Falls : Scan(node, steps);
                if (end != PathEnd.Falls)
                {
                    return end;
                }
            }
            return PathEnd.Falls;
        }

        /// <summary>Where a throw on the expiry's path ends: a catch around
        /// it that does not throw again may swallow it, so it fails closed,
        /// whatever type it catches, unless it records the caught exception
        /// (the lead's ruling, option (a), after the 92af95c1 run). A throw
        /// leaves each try around it as a return does: each finally runs
        /// before the exception goes out. A throw statement, a <c>?:</c>
        /// throw arm and <c>?? throw</c> all end here (Codex round 1, M5).</summary>
        private PathEnd ThrowEnd(SyntaxNode node, int steps)
        {
            if (node.Ancestors().TakeWhile(around => !ClockSyntax.IsFunction(around)).OfType<TryStatementSyntax>()
                .Any(attempt => attempt.Block.Span.Contains(node.Span)
                    && attempt.Catches.Any(handler => handler.Block.Statements.LastOrDefault() is not ThrowStatementSyntax
                        && !CatchRecords(handler))))
            {
                return PathEnd.Fails;
            }
            PathEnd closing = FinallysOnTheWayOut(node, steps);
            return closing != PathEnd.Falls ? closing : PathEnd.Counts;
        }

        /// <summary>What one node does to the path, after its children ran.</summary>
        private PathEnd EventOf(SyntaxNode node, int steps)
        {
            switch (node)
            {
                case InvocationExpressionSyntax call when IsAWaitCall(call) && !IsAPoll(call):
                    return PathEnd.Fails;
                case InvocationExpressionSyntax call when IsAnAssertCall(call):
                    return PathEnd.Counts;
                case ThrowStatementSyntax or ThrowExpressionSyntax:
                    return ThrowEnd(node, steps);
                case ReturnStatementSyntax { Expression: null }:
                    return PathEnd.Fails;
                case ReturnStatementSyntax returned:
                    {
                        // A return leaves each try or catch around it through its
                        // finally, which runs before the value goes out.
                        PathEnd closing = FinallysOnTheWayOut(returned, steps);
                        if (closing != PathEnd.Falls)
                        {
                            return closing;
                        }
                        // Rule 2: an exception the expiry creates, handed back to
                        // the product through a fault seam, as a ?: arm is.
                        if (ClockSyntax.Bare(returned.Expression) is BaseObjectCreationExpressionSyntax created
                            && IsAnException(ModelOf(created).GetTypeInfo(created).Type)
                            && ReturnedFromAFaultSeam(returned.Expression))
                        {
                            return PathEnd.Counts;
                        }
                        return ReturnUses(returned, null, steps) ? PathEnd.Counts : PathEnd.Fails;
                    }
                case BreakStatementSyntax leave:
                    return LoopAround(leave, throughSwitch: false) is { } broken and not SwitchStatementSyntax
                        ? After(broken, steps)
                        : PathEnd.Falls;
                case ContinueStatementSyntax again:
                    return LoopAround(again, throughSwitch: true) is { } looped
                        ? Again(looped, steps)
                        : PathEnd.Fails;
                case GotoStatementSyntax:
                    return PathEnd.Fails;
                case AssignmentExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or InvocationExpressionSyntax:
                    // A write that does not count is not an end: the path
                    // goes on to what follows it (M1).
                    return RecordWritten(node) is { } record && RecordCounts(record) ? PathEnd.Counts : PathEnd.Falls;
                default:
                    return PathEnd.Falls;
            }
        }

        /// <summary>The loop (or, for a <c>break</c>, the switch) a
        /// <c>break</c> or <c>continue</c> leaves: a <c>continue</c> passes
        /// through a switch to its loop.</summary>
        private static StatementSyntax? LoopAround(SyntaxNode leave, bool throughSwitch) =>
            leave.Ancestors()
                .TakeWhile(around => !ClockSyntax.IsFunction(around))
                .OfType<StatementSyntax>()
                .FirstOrDefault(around => (!throughSwitch && around is SwitchStatementSyntax) || around is WhileStatementSyntax or DoStatementSyntax
                    or CommonForEachStatementSyntax or ForStatementSyntax);

        /// <summary>A loop that only runs again: not a foreach, and its
        /// condition absent or the constant true.</summary>
        private bool RunsOnlyAgain(StatementSyntax loop)
        {
            ExpressionSyntax? condition = loop switch
            {
                WhileStatementSyntax whileLoop => whileLoop.Condition,
                DoStatementSyntax doLoop => doLoop.Condition,
                ForStatementSyntax forLoop => forLoop.Condition,
                _ => null,
            };
            return loop is not CommonForEachStatementSyntax
                && (condition is null || ModelOf(condition).GetConstantValue(condition) is { HasValue: true, Value: true });
        }
        /// <summary>The end of a loop's body, or a <c>continue</c>: a loop
        /// whose condition is absent or the constant true only runs again,
        /// which counts; any other may end, so its exit path is read (M2).</summary>
        private PathEnd Again(StatementSyntax loop, int steps) =>
            RunsOnlyAgain(loop) ? PathEnd.Counts : After(loop, steps);

        /// <summary>What follows a statement on its path, out to its
        /// function's end: the end of a loop's body runs the loop again or
        /// reads its exit path (<see cref="Again"/>), and the function's end
        /// fails (it leaves without a value).</summary>
        private PathEnd After(StatementSyntax statement, int steps)
        {
            SyntaxNode current = statement;
            while (current.Parent is { } parent)
            {
                switch (parent)
                {
                    case BlockSyntax block:
                        foreach (StatementSyntax next in block.Statements.SkipWhile(candidate => candidate != current).Skip(1))
                        {
                            PathEnd end = Run(next, steps);
                            if (end != PathEnd.Falls)
                            {
                                return end;
                            }
                        }
                        current = block;
                        continue;
                    // The rest of a switch section runs after the statement
                    // (its break then leaves the switch).
                    case SwitchSectionSyntax section when current is StatementSyntax:
                        foreach (StatementSyntax next in section.Statements.SkipWhile(candidate => candidate != current).Skip(1))
                        {
                            PathEnd end = Run(next, steps);
                            if (end != PathEnd.Falls)
                            {
                                return end;
                            }
                        }
                        current = section;
                        continue;
                    // Leaving a try body or a catch runs the finally first.
                    case TryStatementSyntax attempt when attempt.Finally is { } last && current != last:
                        {
                            PathEnd closing = Run(last.Block, steps);
                            if (closing != PathEnd.Falls)
                            {
                                return closing;
                            }
                            current = attempt;
                            continue;
                        }
                    case WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax
                        when parent is StatementSyntax loop && BodyOf(loop) == current:
                        return Again(loop, steps);
                    case StatementSyntax or ElseClauseSyntax or CatchClauseSyntax or FinallyClauseSyntax or SwitchSectionSyntax:
                        current = parent;
                        continue;
                    default:
                        return PathEnd.Fails;
                }
            }
            return PathEnd.Fails;
        }

        /// <summary>The finallys a return passes on its way out of its
        /// function, innermost first: the first that does not fall through
        /// ends the path.</summary>
        private PathEnd FinallysOnTheWayOut(SyntaxNode leaving, int steps)
        {
            SyntaxNode current = leaving;
            foreach (SyntaxNode around in leaving.Ancestors().TakeWhile(node => !ClockSyntax.IsFunction(node)))
            {
                if (around is TryStatementSyntax attempt && attempt.Finally is { } last && current != last)
                {
                    PathEnd closing = Run(last.Block, steps);
                    if (closing != PathEnd.Falls)
                    {
                        return closing;
                    }
                }
                current = around;
            }
            return PathEnd.Falls;
        }

        private static StatementSyntax? BodyOf(StatementSyntax loop) => loop switch
        {
            WhileStatementSyntax whileLoop => whileLoop.Statement,
            DoStatementSyntax doLoop => doLoop.Statement,
            ForStatementSyntax forLoop => forLoop.Statement,
            CommonForEachStatementSyntax eachLoop => eachLoop.Statement,
            _ => null,
        };

        /// <summary>The local, field or property a node writes, where it is a
        /// write: an assignment, an increment, <c>Volatile.Write</c> or an
        /// <c>Interlocked</c> call on it, or an <c>Add</c> or <c>Enqueue</c>
        /// to it.</summary>
        private ISymbol? RecordWritten(SyntaxNode node)
        {
            SemanticModel model = ModelOf(node);
            ExpressionSyntax? target = node switch
            {
                AssignmentExpressionSyntax assignment => assignment.Left,
                PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression) => prefix.Operand,
                PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression) => postfix.Operand,
                InvocationExpressionSyntax call when model.GetSymbolInfo(call).Symbol is IMethodSymbol method
                    && ((method.Name == "Write" && IsMemberOf(method, "Volatile", "System.Threading"))
                        || IsMemberOf(method, "Interlocked", "System.Threading"))
                    && call.ArgumentList.Arguments.Count > 0 => call.ArgumentList.Arguments[0].Expression,
                InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add" or "Enqueue" or "TryAdd" or "Push" } access } => access.Expression,
                _ => null,
            };
            if (target is null)
            {
                return null;
            }
            ISymbol? symbol = model.GetSymbolInfo(ClockSyntax.Bare(target)).Symbol;
            return symbol is ILocalSymbol or IFieldSymbol or IPropertySymbol ? symbol : null;
        }

        /// <summary>A record counts when an Assert reads it: a local, in the
        /// function that declares it (or through one collection it adds to,
        /// read by an Assert); a field or property of a test-assembly type,
        /// by every holder 5d names, so it is kept for 5d. A product type's
        /// field or property is not a record: 5d holds only test-assembly
        /// owners, so it does not count.</summary>
        private bool RecordCounts(ISymbol record)
        {
            if (record is ILocalSymbol local)
            {
                return LocalReadByAnAssert(local, 2);
            }
            if (!SymbolEqualityComparer.Default.Equals(record.ContainingType?.OriginalDefinition.ContainingAssembly, compilation.Assembly))
            {
                return false;
            }
            Records.Add(record.OriginalDefinition);
            if (_reading is not null)
            {
                if (!RecordWaits.TryGetValue(record.OriginalDefinition, out List<InvocationExpressionSyntax>? waits))
                {
                    RecordWaits[record.OriginalDefinition] = waits = [];
                }
                if (!waits.Contains(_reading))
                {
                    waits.Add(_reading);
                }
            }
            return true;
        }

        /// <summary>Whether an Assert in a local's declaring function reads
        /// it, or a condition there reads it and adds to a collection that
        /// such an Assert reads (one hop further, at most
        /// <paramref name="hops"/>).</summary>
        private bool LocalReadByAnAssert(ILocalSymbol local, int hops)
        {
            if (local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } declaration
                || ClockSyntax.FunctionAround(declaration) is not { } function)
            {
                return false;
            }
            SemanticModel model = ModelOf(function);
            List<IdentifierNameSyntax> reads = [.. function.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(name => name.Identifier.ValueText == local.Name
                    && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, local))];
            if (reads.Any(read => read.Ancestors().OfType<InvocationExpressionSyntax>().Any(IsAnAssertCall)))
            {
                return true;
            }
            if (hops <= 0)
            {
                return false;
            }
            foreach (IdentifierNameSyntax read in reads)
            {
                if (read.Ancestors().OfType<IfStatementSyntax>().FirstOrDefault(branch => branch.Condition.Span.Contains(read.Span)) is not { } branch)
                {
                    continue;
                }
                foreach (InvocationExpressionSyntax add in branch.Statement.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                {
                    if (add.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add" } access
                        && model.GetSymbolInfo(ClockSyntax.Bare(access.Expression)).Symbol is ILocalSymbol collection
                        && !SymbolEqualityComparer.Default.Equals(collection, local)
                        && LocalReadByAnAssert(collection, hops - 1))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Rule 5: a local the answer is stored in, followed to each
        /// of its reads. Every read is walked, so each record an expiry
        /// writes is kept for 5d, not only the first that counts. A read that
        /// its own function returns is the local's step: rule 6 takes the
        /// value out with no step of its own (the Words, rule 5's "rule 6's
        /// returns apply to that value").</summary>
        private bool LocalUses(ILocalSymbol local, bool? expiry, int steps)
        {
            if (steps > StepLimit
                || local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } declaration
                || ClockSyntax.FunctionAround(declaration) is not { } function)
            {
                return false;
            }
            SemanticModel model = ModelOf(function);
            List<bool> uses = [.. function.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(name => name.Identifier.ValueText == local.Name
                    && !IsWritten(name)
                    && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, local))
                .ToList()
                .Select(read => Flows(
                    read,
                    expiry,
                    read.Parent is ReturnStatementSyntax && ClockSyntax.FunctionAround(read) == function ? steps - 1 : steps))];
            return uses.Contains(true);
        }

        /// <summary>Rules 1 and 7: an Assert argument, or a test member's
        /// argument followed into its parameter.</summary>
        private bool ArgumentUses(ExpressionSyntax argument, ExpressionSyntax taking, bool? expiry, int steps)
        {
            SemanticModel model = ModelOf(taking);
            if (model.GetSymbolInfo(taking).Symbol is not IMethodSymbol method)
            {
                return false;
            }
            if (IsAnAssert(method))
            {
                return true;
            }
            if (!SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly)
                || ParameterOf(argument, taking) is not { } parameter
                || parameter.ContainingSymbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } body)
            {
                return false;
            }
            SemanticModel inside = ModelOf(body);
            // The parameter's answer goes back only out of this call, so a
            // return of it is followed to this call, not to every call of the
            // member (rule 6 reads a member's own answer at every call).
            _through.Add((body, taking));
            try
            {
                List<bool> uses = [.. body.DescendantNodes().OfType<IdentifierNameSyntax>()
                    .Where(name => name.Identifier.ValueText == parameter.Name
                        && SymbolEqualityComparer.Default.Equals(inside.GetSymbolInfo(name).Symbol?.OriginalDefinition, parameter))
                    .ToList()
                    .Select(read => Flows(read, expiry, steps + 1))];
                return uses.Contains(true);
            }
            finally
            {
                _through.RemoveAt(_through.Count - 1);
            }
        }

        /// <summary>The member bodies an answer entered through a parameter,
        /// innermost last, with the call that handed it in.</summary>
        private readonly List<(SyntaxNode Body, ExpressionSyntax Taking)> _through = [];

        /// <summary>Rule 6: a returned answer, followed to where its
        /// function's answer goes: every call of a named member, or the call a
        /// lambda is handed to.</summary>
        private bool ReturnUses(SyntaxNode returned, bool? expiry, int steps)
        {
            SyntaxNode? function = returned is AnonymousFunctionExpressionSyntax lambda ? lambda : ClockSyntax.FunctionAround(returned);
            switch (function)
            {
                case AnonymousFunctionExpressionSyntax handed:
                    if (ModelOf(handed).GetTypeInfo(handed).ConvertedType is not INamedTypeSymbol { DelegateInvokeMethod: { ReturnsVoid: false } })
                    {
                        return false;
                    }
                    return ClockSyntax.TakenBy(ClockSyntax.Outermost(handed)) is { } taking && Flows(taking, expiry, steps + 1);
                case MethodDeclarationSyntax or LocalFunctionStatementSyntax:
                    if (ModelOf(function).GetDeclaredSymbol(function) is not IMethodSymbol method || method.ReturnsVoid)
                    {
                        return false;
                    }
                    List<InvocationExpressionSyntax> calls = CallsOf(method);
                    for (int at = _through.Count - 1; at >= 0; at--)
                    {
                        if (_through[at].Body == function && _through[at].Taking is InvocationExpressionSyntax handedIn)
                        {
                            calls = [handedIn];
                            break;
                        }
                    }
                    return calls.Count > 0 && calls.All(call => Flows(call, expiry, steps + 1));
                default:
                    return false;
            }
        }

        /// <summary>Every call of a member in the sources, by symbol.</summary>
        public List<InvocationExpressionSyntax> CallsOf(IMethodSymbol method)
        {
            _callsByName ??= sources
                .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                .Where(call => ClockSyntax.NameCalled(call.Expression) is not null)
                .GroupBy(call => ClockSyntax.NameCalled(call.Expression)!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            ISymbol declared = (method.ReducedFrom ?? method).OriginalDefinition;
            return _callsByName.TryGetValue(method.Name, out List<InvocationExpressionSyntax>? named)
                ? [.. named.Where(call => ModelOf(call).GetSymbolInfo(call).Symbol is IMethodSymbol bound
                    && SymbolEqualityComparer.Default.Equals((bound.ReducedFrom ?? bound).OriginalDefinition, declared))]
                : [];
        }

        private Dictionary<string, List<SimpleNameSyntax>>? _namesByText;

        /// <summary>Every use of a method as a method group (a name that is
        /// not called where it stands: a delegate made of it), by symbol.</summary>
        public List<SimpleNameSyntax> MethodGroupUses(IMethodSymbol method)
        {
            _namesByText ??= sources
                .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
                .GroupBy(name => name.Identifier.ValueText, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            ISymbol declared = method.OriginalDefinition;
            if (!_namesByText.TryGetValue(method.Name, out List<SimpleNameSyntax>? named))
            {
                return [];
            }
            return [.. named.Where(name =>
            {
                ExpressionSyntax used = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;
                return !(used.Parent is InvocationExpressionSyntax call && call.Expression == used)
                    && name.Parent is not (MethodDeclarationSyntax or LocalFunctionStatementSyntax)
                    && ModelOf(name).GetSymbolInfo(name) is var info
                    && (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol bound
                    && SymbolEqualityComparer.Default.Equals(bound.OriginalDefinition, declared);
            })];
        }

        // ---- 5c: a gate's identity, and where it is released ----

        /// <summary>One name a gate goes by: a local, parameter, field or
        /// property, or every element of a collection one of them holds.</summary>
        public readonly record struct GateKey(ISymbol Symbol, bool Elements);

        private sealed class GateKeyComparer : IEqualityComparer<GateKey>
        {
            public bool Equals(GateKey x, GateKey y) =>
                x.Elements == y.Elements && SymbolEqualityComparer.Default.Equals(x.Symbol, y.Symbol);

            public int GetHashCode(GateKey key) =>
                HashCode.Combine(SymbolEqualityComparer.Default.GetHashCode(key.Symbol), key.Elements);
        }

        private static readonly GateKeyComparer KeyComparer = new();

        private static HashSet<GateKey> NoKeys() => new(KeyComparer);

        /// <summary>One release: the call (or method group) that opens a gate,
        /// the names it opens it by, and whether it stands where 5c counts
        /// it.</summary>
        public sealed record Release(SyntaxNode Site, HashSet<GateKey> Keys, bool Counts);

        private List<Release>? _releases;

        private static readonly HashSet<string> ReleaseNames = new(StringComparer.Ordinal)
        {
            "Set", "Release", "Signal", "Cancel", "CancelAsync", "TrySetResult", "SetResult",
            "TrySetCanceled", "SetCanceled", "TrySetException", "SetException",
        };

        /// <summary>A call that opens a gate: a release member of a type in
        /// <c>System.Threading</c> or <c>System.Threading.Tasks</c>.</summary>
        public static bool IsARelease(IMethodSymbol method) =>
            ReleaseNames.Contains(method.Name)
            && (method.ReducedFrom ?? method).OriginalDefinition.ContainingType?.ContainingNamespace?.ToDisplayString()
                is "System.Threading" or "System.Threading.Tasks";

        /// <summary>The receiver of <c>a.M</c> or <c>a?.M</c>.</summary>
        public static ExpressionSyntax? ReceiverOf(ExpressionSyntax callee) => callee switch
        {
            MemberAccessExpressionSyntax access => access.Expression,
            MemberBindingExpressionSyntax binding => binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                .FirstOrDefault(around => around.WhenNotNull.Span.Contains(binding.Span))?.Expression,
            _ => null,
        };

        /// <summary>The gate a park waits on: the wait's receiver, a hold's
        /// first argument, or none for a spin, a join, a static wait or a
        /// task that is not a <c>TaskCompletionSource</c>'s.</summary>
        public ExpressionSyntax? GateOf(Park park)
        {
            if (IsAHold(park.Method))
            {
                IArgumentOperation? held = ModelOf(park.Call).GetOperation(park.Call) is IInvocationOperation operation
                    ? operation.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0)
                    : null;
                return held is { Syntax: ArgumentSyntax { Expression: { } gate } }
                    ? (held.Parameter?.Type.Name == "Task" ? TaskGate(gate) : gate)
                    : null;
            }
            if (park.Method.IsStatic || park.Method.Name is "Join" or "SpinUntil" || ReceiverOf(park.Call.Expression) is not { } receiver)
            {
                return null;
            }
            return IsMemberOf(park.Method, "Task", "System.Threading.Tasks") ? TaskGate(receiver) : receiver;
        }

        /// <summary>A task's gate: the <c>Task</c> of a
        /// <c>TaskCompletionSource</c>, or none.</summary>
        private ExpressionSyntax? TaskGate(ExpressionSyntax task) =>
            ClockSyntax.Bare(task) is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Task" } access
            && ModelOf(access).GetTypeInfo(access.Expression).Type?.Name == "TaskCompletionSource"
                ? task
                : null;

        /// <summary>What must be released for a gate: one set of names per
        /// requirement, any of which a counted release must open. Both arms
        /// of a <c>?:</c> are a requirement each, and a parameter's argument
        /// at each call is one.</summary>
        public List<HashSet<GateKey>> RequirementsOf(ExpressionSyntax gate)
        {
            ExpressionSyntax bare = ClockSyntax.Bare(gate);
            if (bare is ConditionalExpressionSyntax both)
            {
                return [.. RequirementsOf(both.WhenTrue), .. RequirementsOf(both.WhenFalse)];
            }
            HashSet<GateKey> keys = NoKeys();
            List<HashSet<GateKey>> perCall = [];
            Name(bare, keys, perCall, 0, release: false);
            if (perCall.Count == 0)
            {
                return [keys];
            }
            foreach (HashSet<GateKey> alternative in perCall)
            {
                alternative.UnionWith(keys);
            }
            return perCall;
        }

        /// <summary>The names a release's receiver opens.</summary>
        private HashSet<GateKey> KeysReleasedBy(ExpressionSyntax receiver)
        {
            HashSet<GateKey> keys = NoKeys();
            List<HashSet<GateKey>> perCall = [];
            ExpressionSyntax? outer = _releasing;
            _releasing = receiver;
            try
            {
                Name(receiver, keys, perCall, 0, release: true);
            }
            finally
            {
                _releasing = outer;
            }
            foreach (HashSet<GateKey> alternative in perCall)
            {
                keys.UnionWith(alternative);
            }
            return keys;
        }

        /// <summary>The receiver of the release being named, if any.</summary>
        private ExpressionSyntax? _releasing;

        /// <summary>Whether a while loop releases the gates its condition
        /// takes: the release stands in the loop itself, its condition or its
        /// body, not in a lambda or local function there. A loop that only
        /// takes, its gate released after it, releases none (#2150 ruling 3).
        /// A branch in the body may hand a round's gate to a member that
        /// takes it again (ReadingFocusTests' LetTheHeldFetchRunOut), which
        /// this reading cannot follow, so a branch around the release is
        /// allowed. The loop credits every element only when it can end only
        /// by its condition: a break, return, throw or goto out of it fails
        /// closed (the lead's ruling, pass 5, F7).</summary>
        private static bool ReleasesInTheLoop(WhileStatementSyntax drain, ExpressionSyntax receiver) =>
            drain.Span.Contains(receiver.Span)
            && !receiver.Ancestors().TakeWhile(node => node != drain)
                .Any(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            && !drain.Statement.DescendantNodesAndSelf(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .Any(node => node is ReturnStatementSyntax or ThrowStatementSyntax or GotoStatementSyntax
                    || (node is BreakStatementSyntax leave
                        && leave.Ancestors().FirstOrDefault(around => around is WhileStatementSyntax or DoStatementSyntax
                            or ForStatementSyntax or CommonForEachStatementSyntax or SwitchStatementSyntax) == drain));

        /// <summary>The identities 1 to 10: the names an expression of a
        /// gate goes by. <paramref name="release"/> reads a release's
        /// receiver, where one element of a collection names no gate of it and
        /// a loop over it names every one.</summary>
        private void Name(ExpressionSyntax expression, HashSet<GateKey> keys, List<HashSet<GateKey>>? perCall, int depth, bool release)
        {
            if (depth > 4)
            {
                return;
            }
            ExpressionSyntax bare = ClockSyntax.Bare(expression);
            SemanticModel model = ModelOf(bare);
            switch (bare)
            {
                case ConditionalExpressionSyntax both:
                    Name(both.WhenTrue, keys, null, depth + 1, release);
                    Name(both.WhenFalse, keys, null, depth + 1, release);
                    return;
                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Task" } task
                    when model.GetTypeInfo(task.Expression).Type?.Name == "TaskCompletionSource":
                    Name(task.Expression, keys, perCall, depth + 1, release);
                    return;
                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "WaitHandle" } handle
                    when model.GetTypeInfo(handle.Expression).Type?.Name == "CancellationToken":
                    NameTheTokenSource(handle.Expression, keys, depth + 1);
                    return;
                case ElementAccessExpressionSyntax element:
                    if (!release && CollectionOf(element.Expression) is { } elements)
                    {
                        keys.Add(new GateKey(elements, true));
                    }
                    return;
                case InvocationExpressionSyntax call:
                    NameTheCall(call, keys, depth, release);
                    return;
            }
            switch (model.GetSymbolInfo(bare).Symbol)
            {
                case IFieldSymbol or IPropertySymbol:
                    keys.Add(new GateKey(model.GetSymbolInfo(bare).Symbol!.OriginalDefinition, false));
                    return;
                case ILocalSymbol local:
                    keys.Add(new GateKey(local, false));
                    NameTheLocal(local, keys, depth, release);
                    return;
                case IParameterSymbol parameter:
                    keys.Add(new GateKey(parameter.OriginalDefinition, false));
                    if (perCall is not null && depth <= 1)
                    {
                        foreach (ExpressionSyntax argument in ArgumentsAt(parameter.OriginalDefinition))
                        {
                            HashSet<GateKey> atThisCall = NoKeys();
                            Name(argument, atThisCall, null, depth + 1, release);
                            perCall.Add(atThisCall);
                        }
                    }
                    return;
            }
        }

        /// <summary>Identity 3's calls: <c>Volatile.Read(ref f)</c>, an
        /// element read by LINQ, or a method of the same type whose return
        /// expression names the gate (one level).</summary>
        private void NameTheCall(InvocationExpressionSyntax call, HashSet<GateKey> keys, int depth, bool release)
        {
            SemanticModel model = ModelOf(call);
            if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol method)
            {
                return;
            }
            if (method.Name == "Read" && IsMemberOf(method, "Volatile", "System.Threading") && call.ArgumentList.Arguments.Count == 1)
            {
                Name(call.ArgumentList.Arguments[0].Expression, keys, null, depth + 1, release);
                return;
            }
            // A release in a while loop that takes a gate of a collection in
            // its condition, round after round, until none is left, opens
            // every element, as a loop over the collection does: only when
            // the release stands in the loop (#2150 ruling 3).
            if (release && call.Ancestors().OfType<WhileStatementSyntax>().FirstOrDefault() is { } drain
                && drain.Condition.Span.Contains(call.Span)
                && _releasing is { } releasing && ReleasesInTheLoop(drain, releasing))
            {
                release = false;
            }
            if (method.Name is "First" or "FirstOrDefault" or "Last" or "LastOrDefault" or "Single" or "SingleOrDefault" or "ElementAt" or "ElementAtOrDefault"
                && ReceiverOf(call.Expression) is { } source)
            {
                if (!release && CollectionOf(source) is { } elements)
                {
                    keys.Add(new GateKey(elements, true));
                }
                return;
            }
            IMethodSymbol declared = (method.ReducedFrom ?? method).OriginalDefinition;
            if (depth <= 1
                && SymbolEqualityComparer.Default.Equals(declared.ContainingType, model.GetEnclosingSymbol(call.SpanStart)?.ContainingType)
                && declared.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is MethodDeclarationSyntax body)
            {
                foreach (ExpressionSyntax returned in ReturnedBy(body))
                {
                    Name(returned, keys, null, depth + 1, release);
                }
            }
        }

        private static IEnumerable<ExpressionSyntax> ReturnedBy(BaseMethodDeclarationSyntax method)
        {
            if (method.ExpressionBody is { } arrow)
            {
                return [arrow.Expression];
            }
            if (method.Body is null)
            {
                return [];
            }
            return method.Body
                .DescendantNodes(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .OfType<ReturnStatementSyntax>()
                .Where(statement => statement.Expression is not null)
                .Select(statement => statement.Expression!);
        }

        /// <summary>The collection a read of one element comes from: a field,
        /// property or local, read directly or through <c>Volatile.Read</c>.</summary>
        private ISymbol? CollectionOf(ExpressionSyntax source)
        {
            ExpressionSyntax bare = ClockSyntax.Bare(source);
            if (bare is InvocationExpressionSyntax read
                && ModelOf(read).GetSymbolInfo(read).Symbol is IMethodSymbol { Name: "Read" } method
                && IsMemberOf(method, "Volatile", "System.Threading")
                && read.ArgumentList.Arguments.Count == 1)
            {
                bare = ClockSyntax.Bare(read.ArgumentList.Arguments[0].Expression);
            }
            ISymbol? symbol = ModelOf(bare).GetSymbolInfo(bare).Symbol;
            return symbol is IFieldSymbol or IPropertySymbol or ILocalSymbol ? symbol.OriginalDefinition : null;
        }

        /// <summary>A local's other names: its one initial value (never a
        /// value taken by <c>Interlocked.Exchange</c>, which names the gate
        /// it replaced), the tuple element it is deconstructed from, the
        /// expression a pattern variable tests, the collection a loop variable
        /// walks, and a collection field it is added to.</summary>
        private void NameTheLocal(ILocalSymbol local, HashSet<GateKey> keys, int depth, bool release)
        {
            SyntaxNode? declaration = local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
            switch (declaration)
            {
                case VariableDeclaratorSyntax:
                    if (OnceValueOf(local) is { } value)
                    {
                        Name(value, keys, null, depth + 1, release);
                    }
                    break;
                case SingleVariableDesignationSyntax designation:
                    if (designation.Parent is DeclarationPatternSyntax or VarPatternSyntax or RecursivePatternSyntax
                        && designation.Ancestors().OfType<IsPatternExpressionSyntax>().FirstOrDefault() is { } tested)
                    {
                        Name(tested.Expression, keys, null, depth + 1, release);
                    }
                    else if (TupleElementOf(designation) is { } element)
                    {
                        Name(element, keys, null, depth + 1, release);
                    }
                    break;
                case ForEachStatementSyntax loop:
                    if (CollectionOf(loop.Expression) is { } walked)
                    {
                        keys.Add(new GateKey(walked, true));
                    }
                    break;
            }
            if (declaration is not null && ClockSyntax.FunctionAround(declaration) is { } function)
            {
                SemanticModel model = ModelOf(function);
                foreach (InvocationExpressionSyntax add in function.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (add.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add" } access
                        && add.ArgumentList.Arguments.Count == 1
                        && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(ClockSyntax.Bare(add.ArgumentList.Arguments[0].Expression)).Symbol, local)
                        && model.GetSymbolInfo(ClockSyntax.Bare(access.Expression)).Symbol is IFieldSymbol or IPropertySymbol)
                    {
                        keys.Add(new GateKey(model.GetSymbolInfo(ClockSyntax.Bare(access.Expression)).Symbol!.OriginalDefinition, true));
                    }
                }
            }
        }

        /// <summary>Identity 8: the expression a deconstructed local takes
        /// from the tuple the called method returns.</summary>
        private ExpressionSyntax? TupleElementOf(SingleVariableDesignationSyntax designation)
        {
            int index;
            SyntaxNode? deconstruction;
            if (designation.Parent is ParenthesizedVariableDesignationSyntax tuple)
            {
                index = tuple.Variables.IndexOf(designation);
                deconstruction = tuple.Parent?.Parent;
            }
            else if (designation.Parent is DeclarationExpressionSyntax { Parent: ArgumentSyntax { Parent: TupleExpressionSyntax written } argument })
            {
                index = written.Arguments.IndexOf(argument);
                deconstruction = written.Parent;
            }
            else
            {
                return null;
            }
            if (deconstruction is not AssignmentExpressionSyntax { Right: InvocationExpressionSyntax call }
                || ModelOf(call).GetSymbolInfo(call).Symbol is not IMethodSymbol method
                || (method.ReducedFrom ?? method).OriginalDefinition.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not MethodDeclarationSyntax body)
            {
                return null;
            }
            return ReturnedBy(body)
                .Select(ClockSyntax.Bare)
                .OfType<TupleExpressionSyntax>()
                .Where(returned => index < returned.Arguments.Count)
                .Select(returned => returned.Arguments[index].Expression)
                .FirstOrDefault();
        }

        /// <summary>Identity 5: the <c>CancellationTokenSource</c> a token
        /// comes from, through a local or field it was read into or a
        /// parameter it was handed to (one level).</summary>
        private void NameTheTokenSource(ExpressionSyntax token, HashSet<GateKey> keys, int depth)
        {
            if (depth > 4)
            {
                return;
            }
            ExpressionSyntax bare = ClockSyntax.Bare(token);
            if (bare is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Token" } access)
            {
                Name(access.Expression, keys, null, depth + 1, release: false);
                return;
            }
            ISymbol? symbol = ModelOf(bare).GetSymbolInfo(bare).Symbol;
            ExpressionSyntax? initial = symbol switch
            {
                ILocalSymbol local => OnceValueOf(local),
                IFieldSymbol field => InitializerOf(field),
                _ => null,
            };
            if (initial is not null)
            {
                NameTheTokenSource(initial, keys, depth + 1);
                return;
            }
            if (symbol is IParameterSymbol parameter && depth <= 2)
            {
                foreach (ExpressionSyntax argument in ArgumentsAt(parameter.OriginalDefinition))
                {
                    NameTheTokenSource(argument, keys, depth + 1);
                }
            }
        }

        /// <summary>Identity 7: the argument at each call of a member's
        /// parameter, or at each invocation of the delegate parameter a
        /// lambda is handed to.</summary>
        private List<ExpressionSyntax> ArgumentsAt(IParameterSymbol parameter)
        {
            List<ExpressionSyntax> arguments = [];
            if (parameter.ContainingSymbol is not IMethodSymbol owner)
            {
                return arguments;
            }
            if (owner.MethodKind == MethodKind.AnonymousFunction)
            {
                if (owner.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not AnonymousFunctionExpressionSyntax lambda
                    || ClockSyntax.TakenBy(ClockSyntax.Outermost(lambda)) is not InvocationExpressionSyntax taking
                    || ParameterOf(ClockSyntax.Outermost(lambda), taking) is not { } handedTo
                    || handedTo.ContainingSymbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } body)
                {
                    return arguments;
                }
                SemanticModel inside = ModelOf(body);
                foreach (InvocationExpressionSyntax invoked in body.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    ExpressionSyntax callee = invoked.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke" } invoke
                        ? invoke.Expression
                        : invoked.Expression;
                    if (SymbolEqualityComparer.Default.Equals(inside.GetSymbolInfo(ClockSyntax.Bare(callee)).Symbol?.OriginalDefinition, handedTo)
                        && parameter.Ordinal < invoked.ArgumentList.Arguments.Count)
                    {
                        arguments.Add(invoked.ArgumentList.Arguments[parameter.Ordinal].Expression);
                    }
                }
                return arguments;
            }
            foreach (InvocationExpressionSyntax call in CallsOf(owner))
            {
                if (ModelOf(call).GetOperation(call) is IInvocationOperation invocation
                    && invocation.Arguments.FirstOrDefault(bound =>
                        SymbolEqualityComparer.Default.Equals(bound.Parameter?.OriginalDefinition, parameter)
                        && bound.Syntax is ArgumentSyntax)?.Syntax is ArgumentSyntax argument)
                {
                    arguments.Add(argument.Expression);
                }
            }
            return arguments;
        }

        /// <summary>Every release in the sources: a release call or method
        /// group, with the names it opens and whether it counts (it stands in
        /// a <c>finally</c>, or in the <c>Dispose</c> of a type that owns or
        /// holds the gate, or in a member of the gate's owning type that one
        /// of those calls, one level).</summary>
        public List<Release> Releases()
        {
            if (_releases is not null)
            {
                return _releases;
            }
            _releases = [];
            foreach (SyntaxTree tree in sources)
            {
                SemanticModel model = ModelOf(tree.GetRoot());
                foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
                {
                    ExpressionSyntax? receiver = null;
                    if (node is InvocationExpressionSyntax call
                        && ClockSyntax.NameCalled(call.Expression) is { } called && ReleaseNames.Contains(called)
                        && model.GetSymbolInfo(call).Symbol is IMethodSymbol method && IsARelease(method))
                    {
                        receiver = ReceiverOf(call.Expression);
                    }
                    else if (node is MemberAccessExpressionSyntax group
                        && ReleaseNames.Contains(group.Name.Identifier.ValueText)
                        && group.Parent is not InvocationExpressionSyntax
                        && model.GetSymbolInfo(group) is var info
                        && (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol grouped && IsARelease(grouped))
                    {
                        receiver = group.Expression;
                    }
                    if (receiver is null)
                    {
                        continue;
                    }
                    HashSet<GateKey> keys = KeysReleasedBy(receiver);
                    _releases.Add(new Release(node, keys, StandsWhereItCounts(node, keys, 0)));
                }
            }
            return _releases;
        }

        /// <summary>Whether a site in a <c>finally</c> runs whenever the
        /// <c>finally</c> does (the lead's ruling on Codex round 1, H2): no
        /// <c>if</c>, <c>switch</c>, <c>?:</c>, <c>&amp;&amp;</c>, <c>||</c>,
        /// <c>??</c> or lambda stands between them, and nothing before it in
        /// the <c>finally</c> can throw: no <c>throw</c>, and no call that is
        /// not itself a release. A loop around it is read by ruling 3, and a
        /// <c>?.</c> receiver by the release itself.</summary>
        private bool FirstInItsFinally(SyntaxNode site, FinallyClauseSyntax around)
        {
            foreach (SyntaxNode step in site.Ancestors().TakeWhile(node => node != around))
            {
                if (step is IfStatementSyntax or SwitchStatementSyntax or SwitchExpressionSyntax or ConditionalExpressionSyntax
                    or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or CatchClauseSyntax
                    || (step is BinaryExpressionSyntax binary && binary.Kind() is SyntaxKind.LogicalAndExpression
                        or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression))
                {
                    return false;
                }
                if (step is not StatementSyntax statement || statement.Parent is not BlockSyntax block)
                {
                    continue;
                }
                foreach (StatementSyntax before in block.Statements.TakeWhile(each => each != statement))
                {
                    if (before.DescendantNodesAndSelf().Any(node => node is ThrowStatementSyntax or ThrowExpressionSyntax))
                    {
                        return false;
                    }
                    SemanticModel model = ModelOf(before);
                    if (before.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call =>
                        !(ClockSyntax.NameCalled(call.Expression) is { } called && ReleaseNames.Contains(called)
                            && model.GetSymbolInfo(call).Symbol is IMethodSymbol method && IsARelease(method))))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private bool StandsWhereItCounts(SyntaxNode site, HashSet<GateKey> keys, int level)
        {
            if (site.Ancestors().OfType<FinallyClauseSyntax>().FirstOrDefault() is { } around)
            {
                return FirstInItsFinally(site, around);
            }
            SyntaxNode? member = site.Ancestors().FirstOrDefault(ancestor => ancestor is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax);
            if (member is not BaseMethodDeclarationSyntax method || ModelOf(method).GetDeclaredSymbol(method) is not IMethodSymbol declared)
            {
                return false;
            }
            if (ImplementsDispose(declared) && keys.Any(key => OwnsOrHolds(declared.ContainingType, key.Symbol)))
            {
                return true;
            }
            if (level > 0 || !keys.Any(key => OwnsOrHolds(declared.ContainingType, key.Symbol)))
            {
                return false;
            }
            return CallsOf(declared).Any(call => StandsWhereItCounts(call, keys, level + 1));
        }

        /// <summary>Whether a type owns a gate's name (declares it, or
        /// declares the member it is a local or parameter of) or holds its
        /// owner in a field or property (one level).</summary>
        private static bool OwnsOrHolds(INamedTypeSymbol type, ISymbol key)
        {
            INamedTypeSymbol? owner = key.ContainingType?.OriginalDefinition;
            if (owner is null)
            {
                return false;
            }
            if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, owner))
            {
                return true;
            }
            foreach (ISymbol member in type.GetMembers())
            {
                ITypeSymbol? held = member switch
                {
                    IFieldSymbol field => field.Type,
                    IPropertySymbol property => property.Type,
                    _ => null,
                };
                if (held is not null && SymbolEqualityComparer.Default.Equals(held.OriginalDefinition, owner))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>The first requirement of a park's gate that no counted
        /// release opens, or null where every one is opened.</summary>
        public HashSet<GateKey>? Unreleased(ExpressionSyntax gate)
        {
            foreach (HashSet<GateKey> requirement in RequirementsOf(gate))
            {
                if (!Releases().Any(release => release.Counts && release.Keys.Overlaps(requirement)))
                {
                    return requirement;
                }
            }
            return null;
        }

        // ---- 5e: a plain fact's park after a product call ----

        /// <summary>The product's assembly: a call into it is a product
        /// call. The bindings and the core are not.</summary>
        private const string ProductAssembly = "SlateWindows";

        private readonly Dictionary<(ISymbol Member, int Level), bool> _productBodies = new(new MemberLevelComparer());

        private sealed class MemberLevelComparer : IEqualityComparer<(ISymbol Member, int Level)>
        {
            public bool Equals((ISymbol Member, int Level) x, (ISymbol Member, int Level) y) =>
                x.Level == y.Level && SymbolEqualityComparer.Default.Equals(x.Member, y.Member);

            public int GetHashCode((ISymbol Member, int Level) key) =>
                HashCode.Combine(SymbolEqualityComparer.Default.GetHashCode(key.Member), key.Level);
        }

        /// <summary>A park 5e selects: a release of its gate in a plain
        /// fact's own code, or in a member that code calls, with a product
        /// call in its window. Null where none.</summary>
        public (SyntaxNode Release, SyntaxNode Product)? PlainFactRelease(Park park)
        {
            if (GateOf(park) is not { } gate)
            {
                return null;
            }
            List<HashSet<GateKey>> requirements = RequirementsOf(gate);
            AnonymousFunctionExpressionSyntax? install = ClockSyntax.FunctionAround(park.Call) as AnonymousFunctionExpressionSyntax;
            foreach (Release release in Releases())
            {
                if (!requirements.Any(requirement => release.Keys.Overlaps(requirement))
                    || WindowOf(release.Site) is not { } function)
                {
                    continue;
                }
                int start = install is not null && function.Span.Contains(install.SpanStart) && install.SpanStart < release.Site.SpanStart
                    ? install.SpanStart
                    : function.SpanStart;
                if (ProductCallIn(function, start, release.Site.SpanStart) is { } product)
                {
                    return (release.Site, product);
                }
            }
            return null;
        }

        /// <summary>The function whose text before a release is its window:
        /// the fact or the member (a local function included) the release
        /// stands in, read out through every lambda that runs at once on the
        /// fact's thread. A call that is handed such a lambda, or that stands
        /// before the call that is, runs before the release, so it is in the
        /// window. A member counts where a plain fact's own code calls
        /// it.</summary>
        private SyntaxNode? WindowOf(SyntaxNode release)
        {
            SyntaxNode? function = ClockSyntax.FunctionAround(release);
            while (function is AnonymousFunctionExpressionSyntax lambda && RunsAtOnce(lambda, plain: true))
            {
                function = ClockSyntax.FunctionAround(lambda);
            }
            return function is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax
                && ModelOf(function).GetDeclaredSymbol(function) is IMethodSymbol member
                && (IsAFact(member) || CallsOf(member).Any(call => IsPlainFactCode(call)))
                ? function
                : null;
        }

        /// <summary>Whether a node runs in a plain fact's own code: a fact's
        /// body, or a lambda in it that runs at once on its thread, with no
        /// StaThread body between them and no local function.</summary>
        private bool IsPlainFactCode(SyntaxNode node)
        {
            foreach (SyntaxNode around in node.Ancestors())
            {
                switch (around)
                {
                    case AnonymousFunctionExpressionSyntax lambda:
                        if (!RunsAtOnce(lambda, plain: true))
                        {
                            return false;
                        }
                        continue;
                    case LocalFunctionStatementSyntax or AccessorDeclarationSyntax or PropertyDeclarationSyntax
                        or FieldDeclarationSyntax or IndexerDeclarationSyntax:
                        return false;
                    case BaseMethodDeclarationSyntax method:
                        return ModelOf(method).GetDeclaredSymbol(method) is IMethodSymbol declared && IsAFact(declared);
                }
            }
            return false;
        }

        private static readonly HashSet<string> LaterRunners = new(StringComparer.Ordinal)
        {
            "BeginInvoke", "InvokeAsync", "Invoke", "Post", "Send", "BeginInvokeShutdown", "ContinueWith", "Register",
        };

        /// <summary>Definition 3: a lambda runs at once on the thread that
        /// reaches it unless it is assigned to a field, property or local,
        /// or handed to a dispatcher, a task, the thread pool, a continuation,
        /// a registration, or a new thread or timer, itself or by a test type's
        /// constructor. A plain fact's lambda also must not be a StaThread
        /// body.</summary>
        private bool RunsAtOnce(AnonymousFunctionExpressionSyntax lambda, bool plain)
        {
            ExpressionSyntax handed = ClockSyntax.Outermost(lambda);
            if (handed.Parent is AssignmentExpressionSyntax or EqualsValueClauseSyntax or ReturnStatementSyntax or ArrowExpressionClauseSyntax)
            {
                return false;
            }
            ExpressionSyntax? taking = ClockSyntax.TakenBy(handed);
            if (taking is BaseObjectCreationExpressionSyntax creation)
            {
                return !IsAThreadOrTimer(creation) && !IsHandedOnToAThread(handed, creation);
            }
            if (taking is not InvocationExpressionSyntax call || ModelOf(call).GetSymbolInfo(call).Symbol is not IMethodSymbol method)
            {
                return true;
            }
            IMethodSymbol declared = (method.ReducedFrom ?? method).OriginalDefinition;
            if (plain && (IsStaRun(declared)
                || (ParameterOf(handed, call) is { } parameter && StaWrappers().Contains((declared, parameter.Ordinal)))))
            {
                return false;
            }
            if (LaterRunners.Contains(method.Name))
            {
                return false;
            }
            return declared.ContainingType?.Name is not ("Task" or "TaskFactory" or "ThreadPool" or "Parallel");
        }

        private bool IsAThreadOrTimer(BaseObjectCreationExpressionSyntax creation) =>
            ModelOf(creation).GetTypeInfo(creation).Type?.Name is "Thread" or "Timer" or "DispatcherTimer";

        /// <summary>Whether a test type's constructor hands the delegate it is
        /// given here on to a new thread or timer: the parameter itself, or a
        /// lambda that calls it, as <c>CanvasWorker</c>'s does (one level). A
        /// method that does so is not read, since it may join the thread
        /// before it returns, as <c>StaThread.Run</c> does.</summary>
        private bool IsHandedOnToAThread(ExpressionSyntax handed, BaseObjectCreationExpressionSyntax creation) =>
            ParameterOf(handed, creation) is { ContainingSymbol: IMethodSymbol constructor } parameter
            && SymbolEqualityComparer.Default.Equals(constructor.ContainingAssembly, compilation.Assembly)
            && constructor.DeclaringSyntaxReferences
                .SelectMany(reference => reference.GetSyntax().DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
                .Where(IsAThreadOrTimer)
                .SelectMany(started => started.ArgumentList is { } given ? given.Arguments : default)
                .Any(argument => HandedParameters(ClockSyntax.Bare(argument.Expression), ModelOf(argument))
                    .Contains(parameter, SymbolEqualityComparer.Default));

        /// <summary>The first product call in a function's text between two
        /// positions, outside lambdas that run later and local functions.</summary>
        private SyntaxNode? ProductCallIn(SyntaxNode function, int start, int end)
        {
            // The function itself is read even when it is a local function:
            // DescendantNodes asks the predicate of its root too.
            foreach (SyntaxNode node in function.DescendantNodes(inner => inner == function || KeepsReading(inner)))
            {
                if (node.SpanStart >= start && node.SpanStart < end && IsAProductCall(node, 0))
                {
                    return node;
                }
            }
            return null;
        }

        private bool KeepsReading(SyntaxNode node) =>
            node is not LocalFunctionStatementSyntax
            && !(node is AnonymousFunctionExpressionSyntax lambda && !RunsAtOnce(lambda, plain: false));

        /// <summary>A call, creation or property set of a product member, or
        /// a call of a test member whose body makes one (two levels).</summary>
        private bool IsAProductCall(SyntaxNode node, int level)
        {
            SemanticModel model = ModelOf(node);
            IMethodSymbol? called = node switch
            {
                InvocationExpressionSyntax call => model.GetSymbolInfo(call).Symbol as IMethodSymbol,
                BaseObjectCreationExpressionSyntax creation => model.GetSymbolInfo(creation).Symbol as IMethodSymbol,
                AssignmentExpressionSyntax assignment when model.GetSymbolInfo(assignment.Left).Symbol is IPropertySymbol property => property.SetMethod,
                _ => null,
            };
            if (called is null)
            {
                return false;
            }
            IMethodSymbol declared = (called.ReducedFrom ?? called).OriginalDefinition;
            if (declared.ContainingAssembly?.Name == ProductAssembly)
            {
                return true;
            }
            if (level >= 2 || declared.IsImplicitlyDeclared || !SymbolEqualityComparer.Default.Equals(declared.ContainingAssembly, compilation.Assembly))
            {
                return false;
            }
            if (_productBodies.TryGetValue((declared, level), out bool known))
            {
                return known;
            }
            _productBodies[(declared, level)] = false;
            bool found = declared.DeclaringSyntaxReferences
                .Select(reference => reference.GetSyntax())
                .Any(body => body.DescendantNodes(inner => inner == body || KeepsReading(inner)).Any(inner => IsAProductCall(inner, level + 1)));
            _productBodies[(declared, level)] = found;
            return found;
        }

        // ---- 5d: the records, their holders and the flag rule ----

        /// <summary>One end of an owner's reference: the function that holds
        /// it, the local (or field) it is held in, where it lands, and how it
        /// ends: held, dropped by a discard or a deconstruction, or asserted
        /// null.</summary>
        public sealed record HolderEnd(SyntaxNode Function, ISymbol? Local, SyntaxNode Site, string How, bool Installed);

        private const int HandOffLimit = 5;

        /// <summary>A fault of 5d: the site it names, and what it says.</summary>
        public sealed record RecordFault(SyntaxNode Site, string Text);

        /// <summary>Every 5d fault over the sources, after the parks are read
        /// (the records are found while the answers are followed).</summary>
        public List<RecordFault> RecordFaults()
        {
            _ = Parks().ToList();
            List<RecordFault> faults = [];
            Dictionary<INamedTypeSymbol, List<ISymbol>> owners = new(SymbolEqualityComparer.Default);
            foreach (ISymbol record in RecordWaits.Keys)
            {
                if (record.ContainingType?.OriginalDefinition is not { } owner
                    || !SymbolEqualityComparer.Default.Equals(owner.ContainingAssembly, compilation.Assembly))
                {
                    continue;
                }
                if (!owners.TryGetValue(owner, out List<ISymbol>? records))
                {
                    owners[owner] = records = [];
                }
                records.Add(record);
            }
            foreach ((INamedTypeSymbol owner, List<ISymbol> records) in owners)
            {
                faults.AddRange(FaultsOf(owner, records));
            }
            return faults;
        }

        private sealed class RecordOwner(INamedTypeSymbol type, List<ISymbol> records)
        {
            public INamedTypeSymbol Type { get; } = type;

            public HashSet<ISymbol> Records { get; } = new(records, SymbolEqualityComparer.Default);

            /// <summary>The members whose body holds a recorded wait.</summary>
            public HashSet<ISymbol> Waiting { get; } = new(SymbolEqualityComparer.Default);

            /// <summary>The members that are or reach a waiting member (two
            /// levels): a use of one installs the park.</summary>
            public HashSet<ISymbol> Installing { get; } = new(SymbolEqualityComparer.Default);

            /// <summary>The records the expiry writes: each must be asserted
            /// (#2150 ruling 4).</summary>
            public HashSet<ISymbol> Expiry { get; } = new(records, SymbolEqualityComparer.Default);

            /// <summary>For each record and each property that reads records,
            /// the expiry's records an assert of it reads.</summary>
            public Dictionary<ISymbol, HashSet<ISymbol>> Covering { get; } = new(SymbolEqualityComparer.Default);

            /// <summary>For each member that asserts some of the record, the
            /// expiry's records it asserts.</summary>
            public Dictionary<ISymbol, HashSet<ISymbol>> AssertsOf { get; } = new(SymbolEqualityComparer.Default);

            /// <summary>The members that assert every record of the expiry,
            /// the owner's own and a holding type's (one level).</summary>
            public HashSet<ISymbol> Asserting { get; } = new(SymbolEqualityComparer.Default);

            /// <summary>The owner's members whose body makes a release.</summary>
            public HashSet<ISymbol> Releasing { get; } = new(SymbolEqualityComparer.Default);

            public bool ConstructorInstalls { get; set; }
        }

        private IEnumerable<RecordFault> FaultsOf(INamedTypeSymbol type, List<ISymbol> records)
        {
            RecordOwner owner = DescribeOwner(type, records);
            List<BaseObjectCreationExpressionSyntax> creations = CreationsOf(type);
            List<BaseObjectCreationExpressionSyntax> inInitialisers = [.. creations.Where(IsAnInitialiser)];
            List<BaseObjectCreationExpressionSyntax> inFunctions = [.. creations.Where(creation => !IsAnInitialiser(creation))];
            foreach (RecordFault fault in FlagRuleFaults(owner, inInitialisers))
            {
                yield return fault;
            }
            List<HolderEnd> ends = [];
            foreach (BaseObjectCreationExpressionSyntax creation in inFunctions)
            {
                foreach (HolderEnd end in Follow(owner, creation, 0, owner.ConstructorInstalls))
                {
                    // Ends that land at one site (the same call, reached by
                    // alternative paths through the members it calls) are one
                    // value: one run of that site yields one owner.
                    // By tree and span, not node identity: one site reached
                    // through two declarations' syntax is still one site.
                    int same = ends.FindIndex(known => SameNode(known.Site, end.Site) && SameNode(known.Function, end.Function)
                        && known.How == end.How && SymbolEqualityComparer.Default.Equals(known.Local, end.Local));
                    if (same < 0)
                    {
                        ends.Add(end);
                    }
                    else if (end.Installed && !ends[same].Installed)
                    {
                        ends[same] = ends[same] with { Installed = true };
                    }
                }
            }
            if (creations.Count == 0)
            {
                // Named at its first recorded wait, so a pin can name the
                // member that records it.
                SyntaxNode named = RecordWaits[records[0]][0];
                yield return new RecordFault(named, $"{owner.Type.Name} records an expiry and nothing creates it, so no holder reads its record");
                yield break;
            }
            foreach (IGrouping<(SyntaxNode Function, ISymbol? Local), HolderEnd> held in ends
                .Where(end => end.Installed && end.How != "null")
                .GroupBy(end => (end.Function, end.Local), new HolderComparer()))
            {
                HolderEnd first = held.First();
                if (first.How == "drops")
                {
                    foreach (HolderEnd dropped in held)
                    {
                        yield return new RecordFault(dropped.Site, $"{FunctionName(dropped.Function)} drops the {owner.Type.Name} it is handed (a discard or a deconstruction), so nothing asserts its record");
                    }
                    continue;
                }
                if (held.Count() > 1 && !OnlyOneRuns([.. held.Select(each => each.Site)]))
                {
                    yield return new RecordFault(first.Site, $"{FunctionName(first.Function)} keeps {held.Count()} creations of {owner.Type.Name} in one local; give each its own local and read each");
                    continue;
                }
                (int? read, int? release, List<ISymbol> missing) = ReadAndRelease(owner, first);
                if (read is null && missing.Count < owner.Expiry.Count)
                {
                    yield return new RecordFault(first.Site, $"{FunctionName(first.Function)} holds a {owner.Type.Name} and does not assert every record its expiry writes (unasserted: {string.Join(", ", missing.Select(record => record.Name))})");
                }
                else if (read is null)
                {
                    yield return new RecordFault(first.Site, $"{FunctionName(first.Function)} holds a {owner.Type.Name} and asserts none of its record ({string.Join(", ", owner.Records.Select(record => record.Name))})");
                }
                else if (release is { } last && read < last)
                {
                    yield return new RecordFault(first.Site, $"{FunctionName(first.Function)} reads its {owner.Type.Name}'s record before its last release (line {LineAt(first.Site, last)}); read it after");
                }
            }
        }

        private sealed class HolderComparer : IEqualityComparer<(SyntaxNode Function, ISymbol? Local)>
        {
            public bool Equals((SyntaxNode Function, ISymbol? Local) x, (SyntaxNode Function, ISymbol? Local) y) =>
                SameNode(x.Function, y.Function) && SymbolEqualityComparer.Default.Equals(x.Local, y.Local);

            public int GetHashCode((SyntaxNode Function, ISymbol? Local) key) =>
                HashCode.Combine(key.Function.SyntaxTree, key.Function.Span, key.Local is null ? 0 : SymbolEqualityComparer.Default.GetHashCode(key.Local));
        }

        /// <summary>One node by its tree and span, whichever object holds it.</summary>
        private static bool SameNode(SyntaxNode one, SyntaxNode other) =>
            one.SyntaxTree == other.SyntaxTree && one.Span == other.Span && one.RawKind == other.RawKind;

        private static string FunctionName(SyntaxNode function) => function switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            LocalFunctionStatementSyntax local => local.Identifier.ValueText,
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
            AnonymousFunctionExpressionSyntax lambda => "a lambda in " + ClockSyntax.MemberOf(lambda),
            _ => ClockSyntax.MemberOf(function),
        };

        private static int LineAt(SyntaxNode node, int position) =>
            node.SyntaxTree.GetLineSpan(new Microsoft.CodeAnalysis.Text.TextSpan(position, 0)).StartLinePosition.Line + 1;

        private RecordOwner DescribeOwner(INamedTypeSymbol type, List<ISymbol> records)
        {
            var owner = new RecordOwner(type, records);
            foreach (ISymbol record in records)
            {
                foreach (InvocationExpressionSyntax wait in RecordWaits[record])
                {
                    SyntaxNode? member = wait.Ancestors().FirstOrDefault(around => around is BaseMethodDeclarationSyntax or PropertyDeclarationSyntax or IndexerDeclarationSyntax);
                    if (member is not null && ModelOf(member).GetDeclaredSymbol(member) is { } declared)
                    {
                        owner.Waiting.Add(declared.OriginalDefinition);
                        if (declared is IMethodSymbol { MethodKind: MethodKind.Constructor })
                        {
                            owner.ConstructorInstalls = true;
                        }
                    }
                }
            }
            // A property of the owner that reads a record is the record too
            // (TeardownWitness.LateRuns reads _lateRuns).
            foreach (IPropertySymbol property in type.GetMembers().OfType<IPropertySymbol>())
            {
                if (!owner.Records.Contains(property.OriginalDefinition) && BodyUses(property, owner.Records))
                {
                    owner.Records.Add(property.OriginalDefinition);
                }
            }
            foreach (ISymbol record in records)
            {
                owner.Covering[record] = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { record };
            }
            // A property covers the records its body reads, through another
            // property too (two passes).
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (ISymbol property in owner.Records.Where(record => record is IPropertySymbol && !owner.Expiry.Contains(record)).ToList())
                {
                    HashSet<ISymbol> bases = new(SymbolEqualityComparer.Default);
                    if (BodyOf(property) is { } propertyBody)
                    {
                        SemanticModel propertyModel = ModelOf(propertyBody);
                        foreach (SimpleNameSyntax name in propertyBody.DescendantNodes().OfType<SimpleNameSyntax>())
                        {
                            if (propertyModel.GetSymbolInfo(name).Symbol?.OriginalDefinition is { } read
                                && !SymbolEqualityComparer.Default.Equals(read, property)
                                && owner.Covering.TryGetValue(read, out HashSet<ISymbol>? under))
                            {
                                bases.UnionWith(under);
                            }
                        }
                    }
                    owner.Covering[property] = bases;
                }
            }
            owner.Installing.UnionWith(owner.Waiting);
            for (int level = 0; level < 2; level++)
            {
                foreach (ISymbol member in type.GetMembers())
                {
                    if (!owner.Installing.Contains(member.OriginalDefinition) && BodyUses(member, owner.Installing))
                    {
                        owner.Installing.Add(member.OriginalDefinition);
                    }
                }
            }
            foreach (IMethodSymbol constructor in type.InstanceConstructors)
            {
                if (BodyUses(constructor, owner.Installing))
                {
                    owner.ConstructorInstalls = true;
                }
            }
            foreach (IMethodSymbol member in type.GetMembers().OfType<IMethodSymbol>())
            {
                if (BodyOf(member) is not { } body)
                {
                    continue;
                }
                if (body.DescendantNodesAndSelf().Any(node => IsAReleaseNode(node)))
                {
                    owner.Releasing.Add(member.OriginalDefinition);
                }
                if (AssertedRecords(owner, body, receiver: null) is { Count: > 0 } covered)
                {
                    owner.AssertsOf[member.OriginalDefinition] = covered;
                }
            }
            // A type that holds the owner in a field or property: its members
            // that assert the owner's record through it count as the owner's
            // (one level).
            foreach (INamedTypeSymbol holder in TypesHolding(type))
            {
                foreach (IMethodSymbol member in holder.GetMembers().OfType<IMethodSymbol>())
                {
                    if (BodyOf(member) is not { } body)
                    {
                        continue;
                    }
                    SemanticModel model = ModelOf(body);
                    HashSet<ISymbol> covered = AssertedRecords(owner, body, receiver: null);
                    foreach (InvocationExpressionSyntax call in body.DescendantNodes().OfType<InvocationExpressionSyntax>())
                    {
                        if (model.GetSymbolInfo(call).Symbol is IMethodSymbol called
                            && owner.AssertsOf.TryGetValue(called.OriginalDefinition, out HashSet<ISymbol>? through))
                        {
                            covered.UnionWith(through);
                        }
                    }
                    if (covered.Count > 0)
                    {
                        owner.AssertsOf[member.OriginalDefinition] = covered;
                    }
                    bool releases = body.DescendantNodesAndSelf().Any(node => IsAReleaseNode(node))
                        || body.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call =>
                            model.GetSymbolInfo(call).Symbol is IMethodSymbol called && owner.Releasing.Contains(called.OriginalDefinition));
                    if (releases)
                    {
                        owner.Releasing.Add(member.OriginalDefinition);
                    }
                }
            }
            foreach ((ISymbol member, HashSet<ISymbol> covered) in owner.AssertsOf)
            {
                if (covered.IsSupersetOf(owner.Expiry))
                {
                    owner.Asserting.Add(member);
                }
            }
            return owner;
        }

        /// <summary>The expiry's records a body reads in an Assert, each
        /// read through the record or a property that reads it.</summary>
        private HashSet<ISymbol> AssertedRecords(RecordOwner owner, SyntaxNode body, ISymbol? receiver)
        {
            SemanticModel model = ModelOf(body);
            HashSet<ISymbol> covered = new(SymbolEqualityComparer.Default);
            foreach (SyntaxNode read in RecordReads(body, owner.Records, receiver))
            {
                if (ReadIsAsserted(read)
                    && model.GetSymbolInfo(read).Symbol?.OriginalDefinition is { } symbol
                    && owner.Covering.TryGetValue(symbol, out HashSet<ISymbol>? under))
                {
                    covered.UnionWith(under);
                }
            }
            return covered;
        }

        private static SyntaxNode? BodyOf(ISymbol member) =>
            (member.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is { } declaration
                && declaration is BaseMethodDeclarationSyntax or PropertyDeclarationSyntax or AccessorDeclarationSyntax or LocalFunctionStatementSyntax)
                ? declaration
                : null;

        private bool BodyUses(ISymbol member, HashSet<ISymbol> used)
        {
            if (BodyOf(member) is not { } body)
            {
                return false;
            }
            SemanticModel model = ModelOf(body);
            return body.DescendantNodes().OfType<SimpleNameSyntax>().Any(name =>
                model.GetSymbolInfo(name).Symbol is { } symbol && used.Contains(symbol.OriginalDefinition));
        }

        private bool IsAReleaseNode(SyntaxNode node)
        {
            SemanticModel model = ModelOf(node);
            return node switch
            {
                InvocationExpressionSyntax call => model.GetSymbolInfo(call).Symbol is IMethodSymbol method && IsARelease(method),
                MemberAccessExpressionSyntax group when group.Parent is not InvocationExpressionSyntax =>
                    (model.GetSymbolInfo(group).Symbol ?? model.GetSymbolInfo(group).CandidateSymbols.FirstOrDefault()) is IMethodSymbol method && IsARelease(method),
                _ => false,
            };
        }

        private IEnumerable<INamedTypeSymbol> TypesHolding(INamedTypeSymbol owner)
        {
            HashSet<INamedTypeSymbol> holders = new(SymbolEqualityComparer.Default);
            foreach (SyntaxTree tree in sources)
            {
                SemanticModel model = ModelOf(tree.GetRoot());
                foreach (TypeDeclarationSyntax declaration in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
                {
                    if (model.GetDeclaredSymbol(declaration) is not INamedTypeSymbol type
                        || SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, owner))
                    {
                        continue;
                    }
                    bool holds = type.GetMembers().Any(member => member switch
                    {
                        IFieldSymbol field => SymbolEqualityComparer.Default.Equals(field.Type.OriginalDefinition, owner),
                        IPropertySymbol property => SymbolEqualityComparer.Default.Equals(property.Type.OriginalDefinition, owner),
                        _ => false,
                    });
                    if (holds)
                    {
                        holders.Add(type.OriginalDefinition);
                    }
                }
            }
            return holders;
        }

        /// <summary>Whether a body reads one of the records in an Assert:
        /// as an Assert's argument, or in an <c>if</c> whose branch asserts,
        /// throws or adds to a collection an Assert reads (one more
        /// <c>Add</c> at most). With a receiver, only a read through it.</summary>
        private IEnumerable<SyntaxNode> RecordReads(SyntaxNode body, HashSet<ISymbol> records, ISymbol? receiver)
        {
            SemanticModel model = ModelOf(body);
            foreach (SimpleNameSyntax name in body.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (model.GetSymbolInfo(name).Symbol is not { } symbol || !records.Contains(symbol.OriginalDefinition))
                {
                    continue;
                }
                if (receiver is null)
                {
                    yield return name;
                    continue;
                }
                ExpressionSyntax? through = name.Parent switch
                {
                    MemberAccessExpressionSyntax access when access.Name == name => access.Expression,
                    MemberBindingExpressionSyntax binding => ReceiverOf(binding),
                    _ => name.Ancestors().OfType<SubpatternSyntax>().Any()
                        ? name.Ancestors().OfType<IsPatternExpressionSyntax>().FirstOrDefault()?.Expression
                        : null,
                };
                if (through is not null && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(ClockSyntax.Bare(through)).Symbol, receiver))
                {
                    yield return name;
                }
            }
        }

        private bool ReadIsAsserted(SyntaxNode read)
        {
            foreach (SyntaxNode around in read.Ancestors())
            {
                if (around is InvocationExpressionSyntax call && IsAnAssertCall(call))
                {
                    return true;
                }
                if (around is IfStatementSyntax branch && branch.Condition.Span.Contains(read.Span))
                {
                    return Run(branch.Statement, 0) == PathEnd.Counts;
                }
                if (around is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax collect } } argument
                    && !IsAnAssertCall(collect)
                    && CollectorAsserts(collect, argument))
                {
                    return true;
                }
                if (around is StatementSyntax or AnonymousFunctionExpressionSyntax)
                {
                    if (around is not ExpressionStatementSyntax and not LocalDeclarationStatementSyntax)
                    {
                        return false;
                    }
                }
            }
            return false;
        }

        /// <summary>A record read in a collector's argument, as
        /// <c>findings.Expect(!held.RanOut, ...)</c>: the collector's member,
        /// in the test assembly, reads that parameter in an <c>if</c> whose
        /// branch adds to a field of its type, and the same function calls
        /// afterwards, on the same collector, a member of that type that reads
        /// the field in an Assert (one level each way).</summary>
        private bool CollectorAsserts(InvocationExpressionSyntax collect, ArgumentSyntax argument)
        {
            SemanticModel model = ModelOf(collect);
            if (collect.Expression is not MemberAccessExpressionSyntax access
                || model.GetSymbolInfo(collect).Symbol is not IMethodSymbol method
                || !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, compilation.Assembly)
                || model.GetSymbolInfo(ClockSyntax.Bare(access.Expression)).Symbol is not { } collector
                || collector is not (ILocalSymbol or IFieldSymbol or IPropertySymbol or IParameterSymbol)
                || model.GetOperation(argument) is not IArgumentOperation { Parameter: { } parameter }
                || BodyOf(method.OriginalDefinition) is not { } body
                || ClockSyntax.FunctionAround(collect) is not { } function)
            {
                return false;
            }
            SemanticModel inner = ModelOf(body);
            HashSet<ISymbol> fields = new(SymbolEqualityComparer.Default);
            foreach (IdentifierNameSyntax name in body.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (!SymbolEqualityComparer.Default.Equals(inner.GetSymbolInfo(name).Symbol, parameter.OriginalDefinition)
                    || name.Ancestors().OfType<IfStatementSyntax>().FirstOrDefault(branch => branch.Condition.Span.Contains(name.Span)) is not { } branch)
                {
                    continue;
                }
                foreach (InvocationExpressionSyntax add in branch.Statement.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                {
                    if (add.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add" } adds
                        && inner.GetSymbolInfo(ClockSyntax.Bare(adds.Expression)).Symbol is { } field
                        && field is IFieldSymbol or IPropertySymbol
                        && SymbolEqualityComparer.Default.Equals(field.ContainingType?.OriginalDefinition, method.ContainingType.OriginalDefinition))
                    {
                        fields.Add(field.OriginalDefinition);
                    }
                }
            }
            if (fields.Count == 0)
            {
                return false;
            }
            foreach (InvocationExpressionSyntax later in function.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (later.SpanStart < collect.Span.End
                    || later.Expression is not MemberAccessExpressionSyntax on
                    || !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(ClockSyntax.Bare(on.Expression)).Symbol, collector)
                    || model.GetSymbolInfo(later).Symbol is not IMethodSymbol check
                    || BodyOf(check.OriginalDefinition) is not { } checkBody)
                {
                    continue;
                }
                SemanticModel checkModel = ModelOf(checkBody);
                if (checkBody.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name =>
                    checkModel.GetSymbolInfo(name).Symbol is { } read
                    && fields.Contains(read.OriginalDefinition)
                    && name.Ancestors().OfType<InvocationExpressionSyntax>().Any(IsAnAssertCall)))
                {
                    return true;
                }
            }
            return false;
        }

        private List<BaseObjectCreationExpressionSyntax> CreationsOf(INamedTypeSymbol type)
        {
            List<BaseObjectCreationExpressionSyntax> found = [];
            foreach (SyntaxTree tree in sources)
            {
                SemanticModel model = ModelOf(tree.GetRoot());
                foreach (BaseObjectCreationExpressionSyntax creation in tree.GetRoot().DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
                {
                    if (SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(creation).Type?.OriginalDefinition, type))
                    {
                        found.Add(creation);
                    }
                }
            }
            return found;
        }

        private static bool IsAnInitialiser(BaseObjectCreationExpressionSyntax creation) =>
            ClockSyntax.FunctionAround(creation) is null
            && creation.Ancestors().Any(around => around is FieldDeclarationSyntax or PropertyDeclarationSyntax);

        /// <summary>Where an owner's reference ends, from one expression
        /// that carries it: a return moves it to each call of the function,
        /// an assignment to a local of an enclosing function moves it there,
        /// and anything else ends it in the function it stands in.</summary>
        private List<HolderEnd> Follow(RecordOwner owner, ExpressionSyntax value, int handOffs, bool installed)
        {
            ExpressionSyntax outer = ClockSyntax.Outermost(value);
            SyntaxNode? function = ClockSyntax.FunctionAround(outer);
            if (function is null)
            {
                return [];
            }
            SemanticModel model = ModelOf(outer);
            switch (outer.Parent)
            {
                case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }
                    when model.GetDeclaredSymbol(declarator) is ILocalSymbol local:
                    return FollowLocal(owner, local, function, outer, handOffs, installed);
                case AssignmentExpressionSyntax assignment when assignment.Right == outer:
                    switch (model.GetSymbolInfo(assignment.Left).Symbol)
                    {
                        case ILocalSymbol local:
                            return FollowLocal(owner, local, function, outer, handOffs, installed);
                        // A value parameter assigned in its member is a local
                        // of that member (DriveComposed's parked).
                        case IParameterSymbol { RefKind: RefKind.None } parameter:
                            return FollowLocal(owner, parameter, function, outer, handOffs, installed);
                        case IFieldSymbol or IPropertySymbol:
                            ISymbol stored = model.GetSymbolInfo(assignment.Left).Symbol!;
                            bool storeInstalls = installed || Installs(owner, function, stored);
                            // Stored by a constructor in a field of another
                            // test type: that type holds the owner, so its
                            // creations are followed (the host-type clause,
                            // one level).
                            if (function is ConstructorDeclarationSyntax
                                && stored.ContainingType?.OriginalDefinition is { } host
                                && !SymbolEqualityComparer.Default.Equals(host, owner.Type)
                                && handOffs < HandOffLimit)
                            {
                                List<HolderEnd> viaHost = [.. CreationsOf(host)
                                    .Where(creation => !IsAnInitialiser(creation))
                                    .SelectMany(creation => Follow(owner, creation, handOffs + 1, storeInstalls))];
                                if (viaHost.Count > 0)
                                {
                                    return viaHost;
                                }
                            }
                            return [new HolderEnd(function, stored, outer, "holds", storeInstalls)];
                        case IDiscardSymbol:
                            return [new HolderEnd(function, null, outer, "drops", installed)];
                    }
                    if (assignment.Left is IdentifierNameSyntax { Identifier.ValueText: "_" })
                    {
                        return [new HolderEnd(function, null, outer, "drops", installed)];
                    }
                    if (assignment.Left is TupleExpressionSyntax or DeclarationExpressionSyntax)
                    {
                        return [new HolderEnd(function, null, outer, "drops", installed)];
                    }
                    return [new HolderEnd(function, null, outer, "holds", installed)];
                case ExpressionStatementSyntax:
                    return [new HolderEnd(function, null, outer, "drops", installed)];
                case ReturnStatementSyntax or ArrowExpressionClauseSyntax:
                    return FollowReturn(owner, function, handOffs, installed);
                case AnonymousFunctionExpressionSyntax { ExpressionBody: { } body } when body == outer:
                    return FollowReturn(owner, function, handOffs, installed);
                case ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax taking } }
                    when model.GetSymbolInfo(taking).Symbol is IMethodSymbol { Name: "Null" } asserted && IsAnAssert(asserted):
                    return [new HolderEnd(function, null, outer, "null", installed)];
                // An Assert that hands its argument back (IsType<T>,
                // IsAssignableFrom<T>, NotNull): the owner goes on where the
                // Assert's value goes.
                case ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax passing } }
                    when model.GetSymbolInfo(passing).Symbol is IMethodSymbol { Name: "IsType" or "IsAssignableFrom" or "NotNull", ReturnsVoid: false } handing
                        && IsAnAssert(handing):
                    return Follow(owner, passing, handOffs, installed);
                case ArgumentSyntax { Parent: TupleExpressionSyntax tuple }:
                    // Returned in a tuple: each caller takes it apart, or keeps
                    // the tuple.
                    return (ClockSyntax.Outermost(tuple).Parent is ReturnStatementSyntax or ArrowExpressionClauseSyntax)
                        ? FollowReturn(owner, function, handOffs, installed)
                        : [new HolderEnd(function, null, outer, "holds", installed)];
                default:
                    // Passed as an argument, invoked with, or kept: the duty
                    // stays here.
                    return [new HolderEnd(function, null, outer, "holds", installed || Installs(owner, function, null, outer))];
            }
        }

        private List<HolderEnd> FollowReturn(RecordOwner owner, SyntaxNode function, int handOffs, bool installed)
        {
            if (handOffs >= HandOffLimit)
            {
                return [new HolderEnd(function, null, function, "holds", installed)];
            }
            switch (function)
            {
                case AnonymousFunctionExpressionSyntax lambda:
                    return ClockSyntax.TakenBy(ClockSyntax.Outermost(lambda)) is InvocationExpressionSyntax taking
                        ? Follow(owner, taking, handOffs + 1, installed)
                        : [];
                case BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax
                    when ModelOf(function).GetDeclaredSymbol(function) is IMethodSymbol method:
                    List<HolderEnd> ends = [];
                    foreach (InvocationExpressionSyntax call in CallsOf(method))
                    {
                        if (IsAssertedNull(call))
                        {
                            ends.Add(new HolderEnd(ClockSyntax.FunctionAround(call) ?? call, null, call, "null", installed));
                            continue;
                        }
                        ends.AddRange(Follow(owner, call, handOffs + 1, installed));
                    }
                    return ends;
                default:
                    return [];
            }
        }

        private bool IsAssertedNull(ExpressionSyntax call) =>
            ClockSyntax.TakenBy(ClockSyntax.Outermost(call)) is InvocationExpressionSyntax taking
            && ModelOf(taking).GetSymbolInfo(taking).Symbol is IMethodSymbol { Name: "Null" } asserted
            && IsAnAssert(asserted);

        /// <summary>A local the reference lands in: a return of it, or an
        /// assignment of it to a local of an enclosing function, moves the
        /// follow on; an <c>Assert.Null</c> of it ends it with no owner;
        /// otherwise its declaring function holds it.</summary>
        private List<HolderEnd> FollowLocal(RecordOwner owner, ISymbol local, SyntaxNode from, SyntaxNode site, int handOffs, bool installed)
        {
            SyntaxNode? declaration = local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
            SyntaxNode? declaring = declaration is null ? null : ClockSyntax.FunctionAround(declaration);
            if (declaring is null)
            {
                return [];
            }
            if (declaring != from)
            {
                handOffs++;
            }
            installed = installed || Installs(owner, declaring, local) || (declaring != from && Installs(owner, from, local));
            if (handOffs >= HandOffLimit)
            {
                return [new HolderEnd(declaring, local, site, "holds", installed)];
            }
            SemanticModel model = ModelOf(declaring);
            List<IdentifierNameSyntax> uses = [.. declaring.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(name => name.Identifier.ValueText == local.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, local))];
            if (uses.Any(use => IsAssertedNull(ClockSyntax.Outermost(use))))
            {
                return [new HolderEnd(declaring, local, site, "null", installed)];
            }
            List<HolderEnd> moved = [];
            bool returned = false;
            foreach (IdentifierNameSyntax use in uses)
            {
                ExpressionSyntax outer = ClockSyntax.Outermost(use);
                if (outer.Parent is ReturnStatementSyntax && ClockSyntax.FunctionAround(outer) == declaring)
                {
                    returned = true;
                    moved.AddRange(FollowReturn(owner, declaring, handOffs, installed));
                }
                else if (outer.Parent is ArrowExpressionClauseSyntax && ClockSyntax.FunctionAround(outer) == declaring)
                {
                    returned = true;
                    moved.AddRange(FollowReturn(owner, declaring, handOffs, installed));
                }
                else if (outer.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax tuple }
                    && ClockSyntax.Outermost(tuple).Parent is ReturnStatementSyntax or ArrowExpressionClauseSyntax
                    && ClockSyntax.FunctionAround(tuple) == declaring)
                {
                    returned = true;
                    moved.AddRange(FollowReturn(owner, declaring, handOffs, installed));
                }
                else if (outer.Parent is AssignmentExpressionSyntax assignment && assignment.Right == outer
                    && model.GetSymbolInfo(assignment.Left).Symbol is ILocalSymbol outward
                    && !SymbolEqualityComparer.Default.Equals(outward, local)
                    && outward.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is { } outwardDeclaration
                    && ClockSyntax.FunctionAround(outwardDeclaration) is { } enclosing
                    && enclosing != declaring
                    && enclosing.Span.Contains(declaring.Span))
                {
                    moved.AddRange(FollowLocal(owner, outward, declaring, assignment, handOffs, installed));
                }
            }
            if (moved.Count > 0)
            {
                return moved;
            }
            if (returned && handOffs < HandOffLimit && declaring is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax
                && ModelOf(declaring).GetDeclaredSymbol(declaring) is IMethodSymbol factory
                && MethodGroupUses(factory).Count == 0)
            {
                // Returned from a member or local function nothing calls: no
                // run makes it, so no one holds it. A lambda's return still
                // holds here, as the product may call it, and so does a
                // member used as a method group: the delegate made of it may
                // be called where this reading cannot follow, so the member
                // stays the holder.
                return [];
            }
            return [new HolderEnd(declaring, local, site, "holds", installed)];
        }

        /// <summary>Whether a function installs the owner's park through a
        /// reference: a use of an installing member on it, or a hand-off of it
        /// to a test member that makes one on its parameter (one level).</summary>
        private bool Installs(RecordOwner owner, SyntaxNode function, ISymbol? reference, SyntaxNode? passed = null)
        {
            SemanticModel model = ModelOf(function);
            foreach (SimpleNameSyntax name in function.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (model.GetSymbolInfo(name).Symbol is not { } symbol || !owner.Installing.Contains(symbol.OriginalDefinition))
                {
                    continue;
                }
                if (name.Parent is MemberAccessExpressionSyntax access && access.Name == name
                    && (reference is null
                        ? passed is not null && access.Expression.Span.Contains(passed.Span)
                        : SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(ClockSyntax.Bare(access.Expression)).Symbol, reference)))
                {
                    return true;
                }
            }
            List<ExpressionSyntax> handed = [];
            if (reference is null)
            {
                if (passed is ExpressionSyntax expression)
                {
                    handed.Add(expression);
                }
            }
            else
            {
                handed.AddRange(function.DescendantNodes().OfType<IdentifierNameSyntax>()
                    .Where(name => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, reference)));
            }
            foreach (ExpressionSyntax argument in handed)
            {
                if (ClockSyntax.TakenBy(ClockSyntax.Outermost(argument)) is ExpressionSyntax taking
                    && ParameterOf(ClockSyntax.Outermost(argument), taking) is { } parameter
                    && SymbolEqualityComparer.Default.Equals(parameter.ContainingAssembly, compilation.Assembly)
                    && parameter.ContainingSymbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is { } body)
                {
                    SemanticModel inside = ModelOf(body);
                    if (body.DescendantNodes().OfType<SimpleNameSyntax>().Any(name =>
                        inside.GetSymbolInfo(name).Symbol is { } symbol && owner.Installing.Contains(symbol.OriginalDefinition)
                        && name.Parent is MemberAccessExpressionSyntax access && access.Name == name
                        && SymbolEqualityComparer.Default.Equals(inside.GetSymbolInfo(ClockSyntax.Bare(access.Expression)).Symbol?.OriginalDefinition, parameter)))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>A holder's last asserting read of its owner and its last
        /// release of it, as text positions (null where there is none). A
        /// call of a member that both releases and asserts is a read after
        /// its own release.</summary>
        private (int? Read, int? Release, List<ISymbol> Missing) ReadAndRelease(RecordOwner owner, HolderEnd end)
        {
            (int? read, int? release, Dictionary<ISymbol, int> lastRead) = ReadsAndReleases(owner, end);
            List<ISymbol> missing = [.. owner.Expiry.Where(record => !lastRead.ContainsKey(record))];
            // Every record the expiry writes is asserted (#2150 ruling 4),
            // and each one's read follows the release (339 with 773): the
            // holder's read is the earliest of each record's last read.
            int? holderRead = missing.Count > 0 ? null
                : owner.Expiry.Count > 0 ? owner.Expiry.Min(record => lastRead[record])
                : read;
            return (holderRead, release, missing);
        }

        private (int? Read, int? Release, Dictionary<ISymbol, int> LastRead) ReadsAndReleases(RecordOwner owner, HolderEnd end)
        {
            SyntaxNode function = end.Function;
            SemanticModel model = ModelOf(function);
            int? read = null;
            int? release = null;
            Dictionary<ISymbol, int> covered = new(SymbolEqualityComparer.Default);
            void Read(int at, IEnumerable<ISymbol> covers)
            {
                read = read is { } before ? Math.Max(before, at) : at;
                foreach (ISymbol record in covers)
                {
                    covered[record] = covered.TryGetValue(record, out int last) ? Math.Max(last, at) : at;
                }
            }
            void Released(int at) => release = release is { } before ? Math.Max(before, at) : at;
            if (end.Local is null)
            {
                // Passed on with no name kept: the member it is passed to
                // reads it, or nothing does.
                if (end.Site is ExpressionSyntax passed && PassedToAMemberThat(owner, passed, asserts: true))
                {
                    Read(passed.SpanStart, owner.Expiry);
                }
                return (read, release, covered);
            }
            foreach (SyntaxNode read2 in RecordReads(function, owner.Records, end.Local))
            {
                if (ReadIsAsserted(read2)
                    && model.GetSymbolInfo(read2).Symbol?.OriginalDefinition is { } readSymbol
                    && owner.Covering.TryGetValue(readSymbol, out HashSet<ISymbol>? under))
                {
                    Read(read2.SpanStart, under);
                }
            }
            foreach (SimpleNameSyntax name in function.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (!SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, end.Local))
                {
                    continue;
                }
                ExpressionSyntax outer = ClockSyntax.Outermost(name);
                // A member called through ?.: held?.AssertHeld().
                if (outer.Parent is ConditionalAccessExpressionSyntax { WhenNotNull: InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax binding } } conditional
                    && conditional.Expression == outer
                    && model.GetSymbolInfo(binding).Symbol is IMethodSymbol bound)
                {
                    ISymbol declaredBound = bound.OriginalDefinition;
                    if (owner.Releasing.Contains(declaredBound) || IsARelease(bound))
                    {
                        Released(binding.SpanStart);
                    }
                    if (owner.AssertsOf.TryGetValue(declaredBound, out HashSet<ISymbol>? boundCovers))
                    {
                        Read(binding.SpanStart, boundCovers);
                    }
                    continue;
                }
                // A member of the owner on it: a call or a method group.
                if (outer.Parent is MemberAccessExpressionSyntax access && access.Expression == outer
                    && model.GetSymbolInfo(access) is var info
                    && (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol member)
                {
                    ISymbol declared = member.OriginalDefinition;
                    bool invoked = access.Parent is InvocationExpressionSyntax;
                    bool handedToAnAssert = !invoked && ClockSyntax.TakenBy(access) is InvocationExpressionSyntax taking && IsAnAssertCall(taking);
                    if (owner.Releasing.Contains(declared) || IsARelease(member))
                    {
                        Released(access.SpanStart);
                    }
                    if (owner.AssertsOf.TryGetValue(declared, out HashSet<ISymbol>? memberCovers) && (invoked || handedToAnAssert))
                    {
                        Read(access.SpanStart, memberCovers);
                    }
                    continue;
                }
                // A release through its gate: local.Gate.Set().
                if (outer.Parent is MemberAccessExpressionSyntax { Parent: MemberAccessExpressionSyntax gateAccess }
                    && gateAccess.Parent is InvocationExpressionSyntax gateCall
                    && model.GetSymbolInfo(gateCall).Symbol is IMethodSymbol gateRelease && IsARelease(gateRelease))
                {
                    Released(gateCall.SpanStart);
                    continue;
                }
                // The same through ?.: local?.Gate.Set().
                if (outer.Parent is ConditionalAccessExpressionSyntax { WhenNotNull: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: MemberBindingExpressionSyntax } } boundGateCall } boundGate
                    && boundGate.Expression == outer
                    && model.GetSymbolInfo(boundGateCall).Symbol is IMethodSymbol boundGateRelease && IsARelease(boundGateRelease))
                {
                    Released(boundGateCall.SpanStart);
                    continue;
                }
                // Handed to a test member that reads or releases it.
                if (PassedToAMemberThat(owner, outer, asserts: true))
                {
                    Read(outer.SpanStart, owner.Expiry);
                }
                if (PassedToAMemberThat(owner, outer, asserts: false))
                {
                    Released(outer.SpanStart);
                }
            }
            return (read, release, covered);
        }

        /// <summary>Whether a test member an expression is handed to asserts
        /// the owner's record (or calls its asserting member) on that
        /// parameter, or releases it (one level).</summary>
        private bool PassedToAMemberThat(RecordOwner owner, ExpressionSyntax argument, bool asserts)
        {
            if (ClockSyntax.TakenBy(argument) is not ExpressionSyntax taking
                || ParameterOf(argument, taking) is not { } parameter
                || !SymbolEqualityComparer.Default.Equals(parameter.ContainingAssembly, compilation.Assembly)
                || parameter.ContainingSymbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } body)
            {
                return false;
            }
            SemanticModel inside = ModelOf(body);
            // The member's own asserts and those of the owner's members it
            // calls on the parameter add up (spec 773; #2150 pass 5, F6).
            HashSet<ISymbol> covered = asserts ? AssertedRecords(owner, body, parameter) : new(SymbolEqualityComparer.Default);
            foreach (InvocationExpressionSyntax call in body.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (inside.GetSymbolInfo(call).Symbol is not IMethodSymbol called
                    || ReceiverOf(call.Expression) is not { } receiver
                    || !SymbolEqualityComparer.Default.Equals(inside.GetSymbolInfo(ClockSyntax.Bare(receiver)).Symbol?.OriginalDefinition, parameter))
                {
                    continue;
                }
                if (asserts && owner.AssertsOf.TryGetValue(called.OriginalDefinition, out HashSet<ISymbol>? through))
                {
                    covered.UnionWith(through);
                }
                else if (!asserts && owner.Releasing.Contains(called.OriginalDefinition))
                {
                    return true;
                }
            }
            return asserts && covered.IsSupersetOf(owner.Expiry);
        }

        /// <summary>The flag rule: an owner a host type creates in an
        /// initialiser has no holder, so each call of its waiting member is
        /// read for who arms it, and each arming caller must be a fact that
        /// asserts after arming.</summary>
        private IEnumerable<RecordFault> FlagRuleFaults(RecordOwner owner, List<BaseObjectCreationExpressionSyntax> inInitialisers)
        {
            if (inInitialisers.Count == 0)
            {
                yield break;
            }
            foreach (ISymbol waiting in owner.Waiting)
            {
                if (waiting is not IMethodSymbol method)
                {
                    continue;
                }
                foreach (InvocationExpressionSyntax call in CallsOf(method))
                {
                    foreach (RecordFault fault in ArmingFaults(owner, call))
                    {
                        yield return fault;
                    }
                }
            }
        }

        private IEnumerable<RecordFault> ArmingFaults(RecordOwner owner, InvocationExpressionSyntax call)
        {
            SemanticModel model = ModelOf(call);
            if (GuardOf(call) is { } guard)
            {
                List<SyntaxNode> writers = WritersOfTrue(guard);
                if (writers.Count == 0)
                {
                    yield return new RecordFault(call, $"{owner.Type.Name}'s wait is guarded by {guard.Name}, which nothing sets true");
                    yield break;
                }
                foreach (SyntaxNode writer in writers)
                {
                    SyntaxNode? member = writer.Ancestors().FirstOrDefault(around => around is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax);
                    if (member is null or ConstructorDeclarationSyntax)
                    {
                        yield return new RecordFault(call, $"{owner.Type.Name}'s wait is guarded by {guard.Name}, which an initialiser or a constructor sets: no fact arms it");
                        continue;
                    }
                    foreach (RecordFault fault in ArmedBy(owner, member, writer))
                    {
                        yield return fault;
                    }
                }
                yield break;
            }
            if (ClockSyntax.FunctionAround(call) is AnonymousFunctionExpressionSyntax seam
                && ClockSyntax.Outermost(seam).Parent is AssignmentExpressionSyntax assignment
                && model.GetSymbolInfo(assignment.Left).Symbol is IPropertySymbol or IFieldSymbol
                && ClockSyntax.FunctionAround(assignment) is { } arming)
            {
                foreach (RecordFault fault in ArmedBy(owner, arming, assignment))
                {
                    yield return fault;
                }
                yield break;
            }
            yield return new RecordFault(call, $"{owner.Type.Name}'s wait is neither guarded by a field nor in a seam a member assigns: the flag rule cannot read who arms it");
        }

        /// <summary>The field whose read guards a call: an <c>if</c>
        /// condition around it, or the left operand of an <c>&amp;&amp;</c>
        /// whose right operand holds it. The guard is read first.</summary>
        private IFieldSymbol? GuardOf(InvocationExpressionSyntax call)
        {
            SemanticModel model = ModelOf(call);
            foreach (SyntaxNode around in call.Ancestors())
            {
                if (around is AnonymousFunctionExpressionSyntax or BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax)
                {
                    break;
                }
                ExpressionSyntax? condition = around switch
                {
                    BinaryExpressionSyntax both when both.IsKind(SyntaxKind.LogicalAndExpression) && both.Right.Span.Contains(call.Span) => both.Left,
                    IfStatementSyntax branch when !branch.Condition.Span.Contains(call.Span) => branch.Condition,
                    _ => null,
                };
                if (condition?.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                    .Select(name => model.GetSymbolInfo(name).Symbol)
                    .OfType<IFieldSymbol>()
                    .FirstOrDefault(field => !field.IsConst) is { } guard)
                {
                    return (IFieldSymbol)guard.OriginalDefinition;
                }
            }
            return null;
        }

        /// <summary>Every write of <c>true</c> to a field: an assignment, a
        /// <c>Volatile.Write</c>, or an initialiser.</summary>
        private List<SyntaxNode> WritersOfTrue(IFieldSymbol field)
        {
            List<SyntaxNode> writers = [];
            if (InitializerOf(field) is LiteralExpressionSyntax initial && initial.IsKind(SyntaxKind.TrueLiteralExpression))
            {
                writers.Add(initial);
            }
            foreach (SyntaxTree tree in sources)
            {
                SemanticModel model = ModelOf(tree.GetRoot());
                foreach (IdentifierNameSyntax name in tree.GetRoot().DescendantNodes().OfType<IdentifierNameSyntax>())
                {
                    if (name.Identifier.ValueText != field.Name
                        || !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol?.OriginalDefinition, field))
                    {
                        continue;
                    }
                    ExpressionSyntax written = name is { Parent: MemberAccessExpressionSyntax access } && access.Name == name ? access : (ExpressionSyntax)name;
                    ExpressionSyntax outer = ClockSyntax.Outermost(written);
                    if (outer.Parent is AssignmentExpressionSyntax assignment && assignment.Left == outer
                        && assignment.Right.IsKind(SyntaxKind.TrueLiteralExpression))
                    {
                        writers.Add(assignment);
                    }
                    else if (outer.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax write } list }
                        && model.GetSymbolInfo(write).Symbol is IMethodSymbol { Name: "Write" } method
                        && IsMemberOf(method, "Volatile", "System.Threading")
                        && list.Arguments.Count == 2
                        && list.Arguments[1].Expression.IsKind(SyntaxKind.TrueLiteralExpression))
                    {
                        writers.Add(write);
                    }
                }
            }
            return writers;
        }

        /// <summary>An arming site in a member: a fact must call the owner's
        /// asserting member after it; another member's callers must each be
        /// such a fact.</summary>
        private IEnumerable<RecordFault> ArmedBy(RecordOwner owner, SyntaxNode member, SyntaxNode arming)
        {
            // An arming in a lambda (a RunSta body, say) is its member's:
            // what follows it in the member's text runs after it.
            if (member is AnonymousFunctionExpressionSyntax
                && member.Ancestors().FirstOrDefault(around => around is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax) is { } named)
            {
                member = named;
            }
            if (ModelOf(member).GetDeclaredSymbol(member) is not IMethodSymbol declared)
            {
                yield return new RecordFault(arming, $"{owner.Type.Name}'s hold is armed where no member can be read");
                yield break;
            }
            if (IsAFact(declared))
            {
                if (!AssertsAfter(owner, member, arming.SpanStart))
                {
                    yield return new RecordFault(arming, $"{declared.Name} arms {owner.Type.Name}'s hold and never asserts its record after");
                }
                yield break;
            }
            List<InvocationExpressionSyntax> callers = CallsOf(declared);
            if (callers.Count == 0)
            {
                yield return new RecordFault(arming, $"{declared.Name} arms {owner.Type.Name}'s hold and no fact calls it");
            }
            foreach (InvocationExpressionSyntax caller in callers)
            {
                SyntaxNode? fact = caller.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
                if (fact is null
                    || ModelOf(fact).GetDeclaredSymbol(fact) is not IMethodSymbol factSymbol
                    || !IsAFact(factSymbol)
                    || !AssertsAfter(owner, fact, caller.SpanStart))
                {
                    yield return new RecordFault(caller, $"{ClockSyntax.MemberOf(caller)} arms {owner.Type.Name}'s hold through {declared.Name} and does not assert its record after, as a fact");
                }
            }
        }

        /// <summary>Whether the calls after <paramref name="position"/>
        /// together assert every record the expiry writes (#2150 ruling 4).</summary>
        private bool AssertsAfter(RecordOwner owner, SyntaxNode function, int position)
        {
            SemanticModel model = ModelOf(function);
            HashSet<ISymbol> covered = new(SymbolEqualityComparer.Default);
            foreach (InvocationExpressionSyntax call in function.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.SpanStart > position
                    && model.GetSymbolInfo(call).Symbol is IMethodSymbol called
                    && owner.AssertsOf.TryGetValue(called.OriginalDefinition, out HashSet<ISymbol>? through))
                {
                    covered.UnionWith(through);
                }
            }
            return covered.IsSupersetOf(owner.Expiry);
        }
    }

    /// <summary>Rule 5 on planted sources: each bound, budget, scope and
    /// answer shape is read as the Words and the design read it.</summary>
    [Theory]
    [MemberData(nameof(PlantedParks))]
    public void TheParkRuleSeesAPlantedPark(string form, string project, string planted, string expected)
    {
        CSharpCompilation host = Walk.Value.Single(read => read.Name == project).Compilation;
        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            PlantedParkOpening(project) + planted + "\n}\n",
            (CSharpParseOptions)host.SyntaxTrees.First().Options,
            path: "Planted.cs");
        Assert.DoesNotContain(tree.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        CSharpCompilation compilation = host.AddSyntaxTrees(tree);
        Diagnostic[] unbound = [.. compilation.GetSemanticModel(tree).GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        Assert.True(unbound.Length == 0, $"{form}: the planted source does not bind:\n" + string.Join("\n", unbound.Select(d => d.ToString())));

        List<(string Rule, IReadOnlyList<ClockSite> Sites)> broken = [.. PlantedParkRules(compilation, tree, project)
            .Where(rule => rule.Sites.Count > 0)];
        string seen = broken.Count == 0 ? "clean" : string.Join("+", broken.Select(rule => rule.Rule));
        Assert.True(
            expected == seen,
            $"{form}: expected {expected}, rule 5 answered {seen}\n"
            + string.Join("\n", broken.SelectMany(rule => rule.Sites.Select(site => $"{rule.Rule}: {site}"))));
    }

    /// <summary>Each part of rule 5 on a planted source, in order, with the
    /// sites it names.</summary>
    private static IEnumerable<(string Rule, IReadOnlyList<ClockSite> Sites)> PlantedParkRules(CSharpCompilation compilation, SyntaxTree tree, string project)
    {
        Func<SyntaxTree, string> planted = _ => "Planted.cs";
        TimeSpan unitBound = project == UnitProject ? ParkBoundIn(compilation) : Parks.Bound;
        TimeSpan bound = project == UnitProject ? unitBound : GateParkBound;
        yield return ("5a", ParksOffTheBound(compilation, [tree], planted, bound, BoundNameOf(project)));
        Budgets budgets = BudgetsAgainstTheParkBound(compilation, [tree], planted, unitBound, project == GateProject);
        yield return ("5b", budgets.Over.Concat(budgets.Unfolded).ToList());
        yield return ("5c", ParksNotReleased(compilation, [tree], planted));
        yield return ("5d", RecordsNotAsserted(compilation, [tree], planted));
        yield return ("5e", PlainFactParksAfterAProductCall(compilation, [tree], planted));
    }

    /// <summary>What every planted park stands in: a seam with hooks of each
    /// delegate shape, a lane that runs a lambda and hands back its answer,
    /// and a class with gates, flags and the wrappers the scope reads. P's own
    /// gates are released in its Dispose, so a row about 5a or 5b is not also
    /// a row about 5c.</summary>
    private static string PlantedParkOpening(string project) =>
        "using System.Threading;\nusing System.Threading.Tasks;\nusing Xunit;\n"
        + "namespace SlateWindows.Tests.Planted;\n"
        + "sealed class Seam { public Action? HookForTests; public Func<bool>? AskForTests; "
        + "public Func<Exception?>? FaultForTests; public Func<object?>? ValueForTests; public Action<int>? CountForTests; }\n"
        + "static class Lane { public static Task<bool> Run(Func<bool> body) => Task.FromResult(body()); "
        + "public static T Track<T>(T task) => task; public static void Ignore(bool answer) { } "
        + "public static void Check(bool answer) => Assert.True(answer); public static void Now(Action body) => body(); }\n"
        + "sealed class P : IDisposable { private readonly ManualResetEventSlim gate = new(false); private readonly ManualResetEventSlim other = new(false); "
        + "private readonly Seam seam = new(); private bool g = true; private int late; "
        + "private static readonly TimeSpan SixMinutes = TimeSpan.FromMinutes(6); private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5); "
        + "public void Dispose() { gate.Set(); other.Set(); } "
        + (project == UnitProject
            ? "private static void RunSta(Action body) => SlateWindows.Tests.StaThread.Run(body, TimeSpan.FromSeconds(180)); "
                + "private static void RunStaTwice(Action body) => RunSta(body); "
                + "private global::SlateWindows.Canvas.CanvasUndoStack Stack { get; } = new(); "
            : string.Empty)
        + "private void Press() { } private static TimeSpan Computed() => TimeSpan.FromSeconds(30);\n";

    /// <summary>A planted owner whose expiry writes two records, each
    /// asserted by its own member, held by the fact that creates it.</summary>
    private const string TwoRecordWitness =
        "sealed class Witness { private readonly ManualResetEventSlim opened = new(false); private bool timedOut; private int lateRuns; public bool TimedOut => timedOut; "
        + "public bool Hold() { bool open = opened.Wait(SlateWindows.Tests.Parks.Bound); if (!open) { timedOut = true; } bool late = !open; if (late) { Interlocked.Increment(ref lateRuns); } return late; } "
        + "public void Open() => opened.Set(); public void AssertNoTimeOut() => Assert.False(TimedOut); public void AssertNoLateRun() => Assert.Equal(0, Volatile.Read(ref lateRuns)); } ";

    /// <summary>A planted owner whose expiry throws inside a try, and whose
    /// catch records the exception and releases.</summary>
    private const string CatchRecordingCell =
        "sealed class Cell : IDisposable { private readonly ManualResetEventSlim gate = new(false); public readonly List<Exception> Faults = new(); "
        + "public void Hook() { try { if (!gate.Wait(TimeSpan.FromSeconds(30))) { throw new TimeoutException(); } } catch (Exception exception) { Faults.Add(exception); gate.Set(); } } "
        + "public void Release() => gate.Set(); public void Dispose() => gate.Set(); } "
        + "static Cell Make(Seam s) { var made = new Cell(); s.HookForTests = made.Hook; return made; } ";

    /// <summary>A planted owner of a record (5d): its wait records the expiry
    /// in a field, <c>AssertHeld</c> asserts it, <c>Release</c> and
    /// <c>Dispose</c> open its gate, and <c>RanOut</c> reads the record.</summary>
    private const string HeldOwner =
        "sealed class Held : IDisposable { private readonly ManualResetEventSlim gate = new(false); private bool ranOut; "
        + "public bool RanOut => ranOut; public void Hook() { if (!gate.Wait(SlateWindows.Tests.Parks.Bound)) { ranOut = true; } } "
        + "public void Release() => gate.Set(); public void AssertHeld() => Assert.False(ranOut); "
        + "public void ReleaseAndAssert() { gate.Set(); Assert.False(ranOut); } public void Dispose() => gate.Set(); } "
        + "static Held Make(Seam s) { var made = new Held(); s.HookForTests = made.Hook; return made; } "
        + "static Held? MakeOrNull(Seam s) { if (s.HookForTests is null) { return null; } var made = new Held(); s.HookForTests = made.Hook; return made; } "
        + "static void Use(Held held) { } ";

    /// <summary>A planted owner the flag rule reads: a witness a fixture
    /// creates in a property initialiser, armed by a guard field or by a seam
    /// a member assigns.</summary>
    private const string WitnessOwner =
        "sealed class Witness { private readonly ManualResetEventSlim opened = new(false); private int lateRuns; "
        + "public bool Hold() { bool late = !opened.Wait(SlateWindows.Tests.Parks.Bound); if (late) { Interlocked.Increment(ref lateRuns); } return late; } "
        + "public void Open() => opened.Set(); public void AssertTheTeardownWaited() => Assert.Equal(0, Volatile.Read(ref lateRuns)); } ";

    private const string GuardedFixture =
        "sealed class Fixture { public Witness Teardown { get; } = new(); private bool armed; public void Arm() => armed = true; "
        + "public void Run() { if (Volatile.Read(ref armed)) { _ = Teardown.Hold(); } } } ";

    public static TheoryData<string, string, string, string> PlantedParks() => new()
    {
        // 5c: the release, each park at Parks.Bound.
        // The lead's ruling on Codex round 1, H2: a release in a finally
        // counts only when nothing before it there can throw and nothing
        // makes it conditional.
        { "a finally that releases first, then asserts", UnitProject, "sealed class C { private readonly ManualResetEventSlim held = new(false); public void Hook() { _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { try { } finally { held.Set(); Assert.True(true); } } }", "clean" },
        { "a finally that clears a switch in its own try, then releases in a nested finally", UnitProject, "sealed class C { private readonly ManualResetEventSlim held = new(false); public void Hook() { _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { try { } finally { try { Environment.SetEnvironmentVariable(\"SLATE_TEST_SWITCH\", null); } finally { held.Set(); } } } }", "clean" },
        { "a finally that asserts before it releases", UnitProject, "sealed class C { private readonly ManualResetEventSlim held = new(false); public void Hook() { _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { try { } finally { Assert.True(true); held.Set(); } } }", "5c" },
        { "a finally that releases only under an if", UnitProject, "sealed class C { private readonly ManualResetEventSlim held = new(false); private bool c = true; public void Hook() { _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { try { } finally { if (c) { held.Set(); } } } }", "5c" },
        { "released only inline after an assertion", UnitProject, "sealed class C { private readonly ManualResetEventSlim held = new(false); public void Hook() { _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { Assert.True(true); held.Set(); } }", "5c" },
        { "released in the owning type's Dispose", UnitProject, "sealed class C : IDisposable { private readonly ManualResetEventSlim held = new(false); public void Hook() { _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() => held.Set(); }", "clean" },
        { "released in a member the owner's Dispose calls", UnitProject, "sealed class C : IDisposable { private readonly ManualResetEventSlim held = new(false); public void Hook() { _ = held.Wait(SlateWindows.Tests.Parks.Bound); } private void Let() => held.Set(); public void Dispose() => Let(); }", "clean" },
        { "released in a member called only inline", UnitProject, "sealed class C { private readonly ManualResetEventSlim held = new(false); public void Hook() { _ = held.Wait(SlateWindows.Tests.Parks.Bound); } private void Let() => held.Set(); public void Then() { Let(); } }", "5c" },
        { "a gate handed in, released in the caller's finally", UnitProject, "sealed class C { private static void Hold(ManualResetEventSlim held) { _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { var x = new ManualResetEventSlim(false); try { _ = Task.Run(() => Hold(x)); } finally { x.Set(); } } }", "clean" },
        { "a gate handed in, released inline", UnitProject, "sealed class C { private static void Hold(ManualResetEventSlim held) { _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { var x = new ManualResetEventSlim(false); _ = Task.Run(() => Hold(x)); x.Set(); } }", "5c" },
        { "a local read by Volatile.Read, its field released by a member a finally calls", UnitProject, "sealed class C { private ManualResetEventSlim f = new(false); public void Hook() { var held = Volatile.Read(ref f); _ = held.Wait(SlateWindows.Tests.Parks.Bound); } private void Let() => f.Set(); public void Then() { try { } finally { Let(); } } }", "clean" },
        { "a release written Volatile.Read(ref f).Set() in a member a finally calls", UnitProject, "sealed class C { private ManualResetEventSlim f = new(false); public void Hook() { _ = f.Wait(SlateWindows.Tests.Parks.Bound); } private void Let() => Volatile.Read(ref f).Set(); public void Then() { try { } finally { Let(); } } }", "clean" },
        { "a park on f[^1] with f[0] released in a finally", UnitProject, "sealed class C { private readonly ManualResetEventSlim[] f = new[] { new ManualResetEventSlim(false), new ManualResetEventSlim(false) }; public void Hook() { _ = f[^1].Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { try { } finally { f[0].Set(); } } }", "5c" },
        { "a park on f[^1] with a loop over f in a finally", UnitProject, "sealed class C { private readonly ManualResetEventSlim[] f = new[] { new ManualResetEventSlim(false), new ManualResetEventSlim(false) }; public void Hook() { _ = f[^1].Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { try { } finally { foreach (ManualResetEventSlim each in f) { each.Set(); } } } }", "clean" },
        { "a finally that releases only what Interlocked.Exchange took", UnitProject, "sealed class C { private ManualResetEventSlim f = new(false); public void Hook() { _ = f.Wait(SlateWindows.Tests.Parks.Bound); } private void Let() { var previous = Interlocked.Exchange(ref f, new ManualResetEventSlim(false)); previous.Set(); } public void Then() { try { } finally { Let(); } } }", "5c" },
        { "tcs.Task.Wait with TrySetResult in a finally", UnitProject, "sealed class C { private readonly TaskCompletionSource tcs = new(); public void Hook() { _ = tcs.Task.Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { try { } finally { tcs.TrySetResult(); } } }", "clean" },
        { "tcs.Task.Wait completed inline", UnitProject, "sealed class C { private readonly TaskCompletionSource tcs = new(); public void Hook() { _ = tcs.Task.Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { tcs.TrySetResult(); } }", "5c" },
        { "a hold on a gate released in a finally", UnitProject, "sealed class C { private readonly ManualResetEventSlim held = new(false); public void Hook() { _ = SlateWindows.Tests.Parks.Hold(held, CancellationToken.None); } public void Then() { try { } finally { held.Set(); } } }", "clean" },
        { "a hold on a gate released only inline", UnitProject, "sealed class C { private readonly ManualResetEventSlim held = new(false); public void Hook() { _ = SlateWindows.Tests.Parks.Hold(held, CancellationToken.None); } public void Then() { Assert.True(true); held.Set(); } }", "5c" },
        { "a hold on tcs.Task with TrySetResult in a finally", UnitProject, "sealed class C { private readonly TaskCompletionSource tcs = new(); public void Hook() { _ = SlateWindows.Tests.Parks.Hold(tcs.Task, CancellationToken.None); } public void Then() { try { } finally { tcs.TrySetResult(); } } }", "clean" },
        { "a hold on tcs.Task completed inline", UnitProject, "sealed class C { private readonly TaskCompletionSource tcs = new(); public void Hook() { _ = SlateWindows.Tests.Parks.Hold(tcs.Task, CancellationToken.None); } public void Then() { tcs.TrySetResult(); } }", "5c" },
        { "SemaphoreSlim.Wait with the park bound and the fact's token, released in a finally", UnitProject, "sealed class C { private readonly SemaphoreSlim held = new(0); public void Hook() { _ = held.Wait(SlateWindows.Tests.Parks.Bound, SlateWindows.Tests.StaThread.Current); } public void Then() { try { } finally { held.Release(); } } }", "clean" },
        { "the same released only inline", UnitProject, "sealed class C { private readonly SemaphoreSlim held = new(0); public void Hook() { _ = held.Wait(SlateWindows.Tests.Parks.Bound, SlateWindows.Tests.StaThread.Current); } public void Then() { Assert.True(true); held.Release(); } }", "5c" },
        { "token.WaitHandle with the source cancelled in the owner's Dispose", UnitProject, "sealed class C : IDisposable { private readonly CancellationTokenSource source = new(); private static void Hook(CancellationToken token) { _ = token.WaitHandle.WaitOne(SlateWindows.Tests.Parks.Bound); } public void Then() { _ = Task.Run(() => Hook(source.Token)); } public void Dispose() => source.Cancel(); }", "clean" },
        { "(c ? a : b) with a in a finally and b inline", UnitProject, "sealed class C { private readonly ManualResetEventSlim a = new(false); private readonly ManualResetEventSlim b = new(false); private bool c = true; public void Hook() { _ = (c ? a : b).Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { try { } finally { a.Set(); } b.Set(); } }", "5c" },
        { "other.Gate released in its type's Dispose", UnitProject, "sealed class Owner : IDisposable { public ManualResetEventSlim Gate { get; } = new(false); public void Dispose() => Gate.Set(); } sealed class C { private readonly Owner other = new(); public void Hook() { _ = other.Gate.Wait(SlateWindows.Tests.Parks.Bound); } }", "clean" },
        { "a gate a same-type method reads from _gates[^1], released by a loop in Dispose", UnitProject, "sealed class C : IDisposable { private readonly List<ManualResetEventSlim> gates = new(); private ManualResetEventSlim Last() => gates[^1]; public void Hook() { _ = Last().Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() { foreach (ManualResetEventSlim each in gates) { each.Set(); } } }", "clean" },
        { "a gate added to a list field, released by a loop in Dispose", UnitProject, "sealed class C : IDisposable { private readonly List<ManualResetEventSlim> gates = new(); public void Hook() { var held = new ManualResetEventSlim(false); gates.Add(held); _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() { foreach (ManualResetEventSlim each in gates) { each.Set(); } } }", "clean" },
        { "a deconstructed gate released in a finally", UnitProject, "sealed class C { private readonly ManualResetEventSlim held = new(false); private (ManualResetEventSlim Gate, int N) Park() => (held, 1); public void Hook() { (var gate, var _) = Park(); _ = gate.Wait(SlateWindows.Tests.Parks.Bound); } public void Then() { try { } finally { held.Set(); } } }", "clean" },
        { "a gate an owner holds through another type whose Dispose releases it", UnitProject, "sealed class Inner { public ManualResetEventSlim Gate { get; } = new(false); public void Hook() { _ = Gate.Wait(SlateWindows.Tests.Parks.Bound); } } sealed class Outer : IDisposable { private readonly Inner inner = new(); public void Dispose() => inner.Gate.Set(); }", "clean" },
        // W3 run: ReadingFocusTests' fixture drains its fetch gates in Dispose
        // with a while loop that takes the oldest held one until none is left.
        { "a while loop in Dispose that takes each held gate until none is left", UnitProject, "sealed class C : IDisposable { private readonly List<ManualResetEventSlim> gates = [new(false)]; private ManualResetEventSlim? FirstHeld() => gates.FirstOrDefault(each => !each.IsSet); public void Hook() { ManualResetEventSlim held = gates[^1]; _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() { while (FirstHeld() is { } next) { next.Set(); } } }", "clean" },
        { "the same with an if that takes only the first", UnitProject, "sealed class C : IDisposable { private readonly List<ManualResetEventSlim> gates = [new(false)]; private ManualResetEventSlim? FirstHeld() => gates.FirstOrDefault(each => !each.IsSet); public void Hook() { ManualResetEventSlim held = gates[^1]; _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() { if (FirstHeld() is { } next) { next.Set(); } } }", "5c" },
        // Ruling 3: the release must stand in the loop; one branch of the
        // body may hand its round to a member (ReadingFocusTests' awaited
        // branch). A loop that only takes, leaving each release to a
        // callback that may never run, releases none.
        { "a while drain that releases in one branch of its body", UnitProject, "sealed class C : IDisposable { private readonly List<ManualResetEventSlim> gates = [new(false)]; private bool awaited; private ManualResetEventSlim? FirstHeld() => gates.FirstOrDefault(each => !each.IsSet); private void RunOut() => FirstHeld()?.Set(); public void Hook() { ManualResetEventSlim held = gates[^1]; _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() { while (FirstHeld() is { } next) { if (awaited) { RunOut(); } else { next.Set(); } } } }", "clean" },
        // Pass 5, F7, the lead's ruling: the drain credits every element only
        // when it can end only by its condition.
        { "a while drain that can break before every gate is taken", UnitProject, "sealed class C : IDisposable { private readonly List<ManualResetEventSlim> gates = [new(false)]; private bool stop; private ManualResetEventSlim? FirstHeld() => gates.FirstOrDefault(each => !each.IsSet); public void Hook() { ManualResetEventSlim held = gates[^1]; _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() { while (FirstHeld() is { } next) { if (stop) { break; } next.Set(); } } }", "5c" },
        { "a while drain that can return before every gate is taken", UnitProject, "sealed class C : IDisposable { private readonly List<ManualResetEventSlim> gates = [new(false)]; private bool stop; private ManualResetEventSlim? FirstHeld() => gates.FirstOrDefault(each => !each.IsSet); public void Hook() { ManualResetEventSlim held = gates[^1]; _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() { while (FirstHeld() is { } next) { if (stop) { return; } next.Set(); } } }", "5c" },
        { "a while drain with a break inside a switch in its body", UnitProject, "sealed class C : IDisposable { private readonly List<ManualResetEventSlim> gates = [new(false)]; private int k; private ManualResetEventSlim? FirstHeld() => gates.FirstOrDefault(each => !each.IsSet); public void Hook() { ManualResetEventSlim held = gates[^1]; _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() { while (FirstHeld() is { } next) { switch (k) { case 1: break; } next.Set(); } } }", "clean" },
        { "a while drain whose release stands in a lambda it runs", UnitProject, "sealed class C : IDisposable { private readonly List<ManualResetEventSlim> gates = [new(false)]; private ManualResetEventSlim? FirstHeld() => gates.FirstOrDefault(each => !each.IsSet); public void Hook() { ManualResetEventSlim held = gates[^1]; _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() { while (FirstHeld() is { } next) { Action open = () => next.Set(); open(); } } }", "5c" },
        { "a while loop that only takes, each release left to a callback", UnitProject, "sealed class C : IDisposable { private readonly List<ManualResetEventSlim> gates = [new(false)]; private readonly List<Action> later = []; private ManualResetEventSlim? FirstHeld() => gates.FirstOrDefault(each => !each.IsSet); public void Hook() { ManualResetEventSlim held = gates[^1]; _ = held.Wait(SlateWindows.Tests.Parks.Bound); } public void Dispose() { while (FirstHeld() is { } next && later.Count < 1) { later.Add(() => next.Set()); } } }", "5c" },
        // 5d: the record and its holders.
        { "an owner held by a fact that asserts it", UnitProject, HeldOwner + "[Fact] public void F() { using var held = new Held(); seam.HookForTests = held.Hook; held.Release(); held.AssertHeld(); }", "clean" },
        { "a second fact that holds it and calls nothing", UnitProject, HeldOwner + "[Fact] public void F() { using var held = new Held(); seam.HookForTests = held.Hook; held.Release(); held.AssertHeld(); } [Fact] public void G() { using var held = new Held(); seam.HookForTests = held.Hook; held.Release(); }", "5d" },
        { "a fact that deconstructs the owner from a factory", UnitProject, HeldOwner + "static (Held Held, int N) Pair(Seam s) { var made = new Held(); s.HookForTests = made.Hook; return (made, 1); } [Fact] public void F() { var (held, _) = Pair(seam); held.Release(); held.AssertHeld(); }", "5d" },
        { "a factory that installs and returns the owner to a fact that asserts", UnitProject, HeldOwner + "[Fact] public void F() { using var held = Make(seam); held.Release(); held.AssertHeld(); }", "clean" },
        { "the owner returned through an arranger into its caller's local, asserted by the caller", UnitProject, HeldOwner + "[Fact] public void F() { Held? held = null; Lane.Now(() => held = Make(seam)); held!.Release(); held.AssertHeld(); }", "clean" },
        { "a function that passes the owner to a helper and asserts nothing", UnitProject, HeldOwner + "[Fact] public void F() { var held = new Held(); seam.HookForTests = held.Hook; Use(held); held.Release(); }", "5d" },
        { "a fact that builds the owner and never installs it", UnitProject, HeldOwner + "[Fact] public void F() { using var held = new Held(); held.Release(); }", "clean" },
        { "an owner whose constructor installs the fact's delegate, asserted", UnitProject, "sealed class Hooked : IDisposable { private readonly ManualResetEventSlim gate = new(false); private bool ranOut; public Hooked(Action<Action> install) => install(Hook); public void Hook() { if (!gate.Wait(SlateWindows.Tests.Parks.Bound)) { ranOut = true; } } public void Release() => gate.Set(); public void AssertHeld() => Assert.False(ranOut); public void Dispose() => gate.Set(); } [Fact] public void F() { using var held = new Hooked(hook => seam.HookForTests = hook); held.Release(); held.AssertHeld(); }", "clean" },
        { "an owner whose constructor installs the fact's delegate, not asserted", UnitProject, "sealed class Hooked : IDisposable { private readonly ManualResetEventSlim gate = new(false); private bool ranOut; public Hooked(Action<Action> install) => install(Hook); public void Hook() { if (!gate.Wait(SlateWindows.Tests.Parks.Bound)) { ranOut = true; } } public void Release() => gate.Set(); public void AssertHeld() => Assert.False(ranOut); public void Dispose() => gate.Set(); } [Fact] public void F() { using var held = new Hooked(hook => seam.HookForTests = hook); held.Release(); }", "5d" },
        { "a record tested into mismatch, then failures, then asserted", UnitProject, HeldOwner + "[Fact] public void F() { var failures = new List<string>(); var mismatch = new List<string>(); using var held = Make(seam); held.Release(); if (held is { RanOut: true }) { mismatch.Add(\"ran out\"); } if (mismatch.Count > 0) { failures.Add(\"cell\"); } Assert.True(failures.Count == 0); }", "clean" },
        { "the same with the second Add removed", UnitProject, HeldOwner + "[Fact] public void F() { var failures = new List<string>(); var mismatch = new List<string>(); using var held = Make(seam); held.Release(); if (held is { RanOut: true }) { mismatch.Add(\"ran out\"); } Assert.True(failures.Count == 0); }", "5d" },
        { "an owner held in another type's field, asserted through it", UnitProject, HeldOwner + "sealed class Host : IDisposable { private readonly Held held; public Host(Seam s) { held = new Held(); s.HookForTests = held.Hook; } public void Check() => held.AssertHeld(); public void Dispose() => held.Release(); } [Fact] public void F() { var host = new Host(seam); host.Dispose(); host.Check(); }", "clean" },
        { "an owner held in another type's field, nothing called", UnitProject, HeldOwner + "sealed class Host : IDisposable { private readonly Held held; public Host(Seam s) { held = new Held(); s.HookForTests = held.Hook; } public void Check() => held.AssertHeld(); public void Dispose() => held.Release(); } [Fact] public void F() { var host = new Host(seam); host.Dispose(); }", "5d" },
        // W3 run: an owner through an Assert that hands it back, a member
        // called through ?., and one call that returns either of two
        // creations (ConnectionsLeafTests.Model's Arrange).
        { "an owner through Assert.IsType, asserted", UnitProject, HeldOwner + "[Fact] public void F() { Held held = Assert.IsType<Held>(Make(seam)); held.Release(); held.AssertHeld(); }", "clean" },
        { "an owner through Assert.IsType, not asserted", UnitProject, HeldOwner + "[Fact] public void F() { Held held = Assert.IsType<Held>(Make(seam)); held.Release(); }", "5d" },
        { "an owner released through ?.Gate.Set(), then asserted", UnitProject, "sealed class G { public ManualResetEventSlim Gate { get; } = new(false); private bool ranOut; public void Hook() { if (!Gate.Wait(SlateWindows.Tests.Parks.Bound)) { ranOut = true; } } public void AssertHeld() => Assert.False(ranOut); } static G Make(Seam s) { var made = new G(); s.HookForTests = made.Hook; return made; } [Fact] public void F() { G? held = Make(seam); held?.Gate.Set(); held?.AssertHeld(); }", "clean" },
        { "an owner asserted, then released through ?.Gate.Set()", UnitProject, "sealed class G { public ManualResetEventSlim Gate { get; } = new(false); private bool ranOut; public void Hook() { if (!Gate.Wait(SlateWindows.Tests.Parks.Bound)) { ranOut = true; } } public void AssertHeld() => Assert.False(ranOut); } static G Make(Seam s) { var made = new G(); s.HookForTests = made.Hook; return made; } [Fact] public void F() { G? held = Make(seam); held?.AssertHeld(); held?.Gate.Set(); }", "5d" },
        { "an owner released and asserted through ?.", UnitProject, HeldOwner + "[Fact] public void F() { Held? held = null; try { held = Make(seam); } finally { held?.Release(); } held?.AssertHeld(); }", "clean" },
        { "an owner released through ?. and never asserted", UnitProject, HeldOwner + "[Fact] public void F() { Held? held = null; try { held = Make(seam); } finally { held?.Release(); } }", "5d" },
        // M12: creations in the two arms of one if are one holder.
        { "a creation in each arm of one if, asserted", UnitProject, HeldOwner + "[Fact] public void F() { Held held; if (g) { held = Make(seam); } else { held = Make(seam); } held.Release(); held.AssertHeld(); }", "clean" },        { "one call that returns either of two creations, asserted", UnitProject, HeldOwner + "static Held Either(Seam s, bool b) { if (b) { return Make(s); } return Make(s); } [Fact] public void F() { var held = Either(seam, g); held.Release(); held.AssertHeld(); }", "clean" },
        { "the same call discarded", UnitProject, HeldOwner + "static Held Either(Seam s, bool b) { if (b) { return Make(s); } return Make(s); } [Fact] public void F() { _ = Either(seam, g); }", "5d" },
        // A factory nothing calls holds nothing; one used as a method group
        // stays the holder, as the delegate made of it may be called.
        { "a factory used only as a method group", UnitProject, HeldOwner + "[Fact] public void F() { Func<Seam, Held> make = Make; seam.AskForTests = () => make is not null; }", "5d" },
        { "an owner assigned to a parameter and returned, asserted by the caller", UnitProject, HeldOwner + "static Held Drive(Seam s, Held? held) { held = Make(s); return held; } [Fact] public void F() { var held = Drive(seam, null); held.Release(); held.AssertHeld(); }", "clean" },
        { "the same driver, its caller discarding the owner", UnitProject, HeldOwner + "static Held Drive(Seam s, Held? held) { held = Make(s); return held; } [Fact] public void F() { _ = Drive(seam, null); }", "5d" },
        // 5d, precedence: a return or an outward assignment moves the follow on.
        { "an arranger that assigns outward, then invokes a delegate with the owner", UnitProject, HeldOwner + "[Fact] public void F() { Held? held = null; Action<Held> own = _ => { }; Lane.Now(() => { held = Make(seam); own(held); }); held!.Release(); held.AssertHeld(); }", "clean" },
        { "an arranger that passes the owner to a check, then returns it", UnitProject, HeldOwner + "static void Check(Held held) { } static Held Arrange(Seam s) { var held = Make(s); Check(held); return held; } [Fact] public void F() { var held = Arrange(seam); held.Release(); held.AssertHeld(); }", "clean" },
        { "a driver that stores the owner in a gate object and returns it", UnitProject, HeldOwner + "sealed class Box { public Held? Parked { get; set; } } static Held Drive(Seam s, Box box) { var held = Make(s); box.Parked = held; return held; } [Fact] public void F() { var held = Drive(seam, new Box()); held.Release(); held.AssertHeld(); }", "clean" },
        { "the same driver whose caller discards the owner", UnitProject, HeldOwner + "sealed class Box { public Held? Parked { get; set; } } static Held Drive(Seam s, Box box) { var held = Make(s); box.Parked = held; return held; } [Fact] public void F() { _ = Drive(seam, new Box()); }", "5d" },
        { "a fact that hands the owner to a worker lambda and asserts", UnitProject, HeldOwner + "[Fact] public void F() { using var hold = Make(seam); _ = Task.Run(() => Use(hold)); hold.Release(); hold.AssertHeld(); }", "clean" },
        { "a fact that hands the owner to a worker lambda and asserts nothing", UnitProject, HeldOwner + "[Fact] public void F() { using var hold = Make(seam); _ = Task.Run(() => Use(hold)); hold.Release(); }", "5d" },
        // 5d, no owner.
        { "var p = arranger; Assert.Null(p)", UnitProject, HeldOwner + "[Fact] public void F() { var p = MakeOrNull(seam); Assert.Null(p); }", "clean" },
        { "Assert.Null round the arranger", UnitProject, HeldOwner + "[Fact] public void F() { Assert.Null(MakeOrNull(seam)); }", "clean" },
        { "the arranger's answer discarded", UnitProject, HeldOwner + "[Fact] public void F() { _ = MakeOrNull(seam); }", "5d" },
        // 5d, an owner nothing creates (n2).
        { "an owner with a recorded park that nothing creates", UnitProject, "sealed class Orphan { private readonly ManualResetEventSlim gate = new(false); private bool ranOut; public void Hook() { if (!gate.Wait(SlateWindows.Tests.Parks.Bound)) { ranOut = true; } } public void AssertHeld() => Assert.False(ranOut); }", "5d" },
        { "a static record, as StaThread.s_wedged", UnitProject, "static class Shared { private static readonly ManualResetEventSlim gate = new(false); private static bool ranOut; public static void Hook() { if (!gate.Wait(SlateWindows.Tests.Parks.Bound)) { ranOut = true; } } public static void AssertHeld() => Assert.False(ranOut); }", "5d" },
        // 5d, the order and the creations.
        { "a read before the holder's last release", UnitProject, HeldOwner + "[Fact] public void F() { using var held = Make(seam); held.AssertHeld(); held.Release(); }", "5d" },
        { "a read through a method group after the release", UnitProject, HeldOwner + "[Fact] public void F() { using var held = Make(seam); held.Release(); Assert.ThrowsAny<Exception>(held.AssertHeld); }", "clean" },
        { "an asserting member that releases before it reads", UnitProject, HeldOwner + "[Fact] public void F() { using var held = Make(seam); held.ReleaseAndAssert(); }", "clean" },
        { "a record read in findings.Expect, the collector's AssertNone called", UnitProject, HeldOwner + "sealed class Findings { private readonly List<string> missed = new(); public void Expect(bool held, string what) { if (!held) { missed.Add(what); } } public void AssertNone() => Assert.Empty(missed); } [Fact] public void F() { var findings = new Findings(); using var held = Make(seam); held.Release(); findings.Expect(!held.RanOut, \"the hold ran out\"); findings.AssertNone(); }", "clean" },
        { "a record read in findings.Expect, AssertNone not called", UnitProject, HeldOwner + "sealed class Findings { private readonly List<string> missed = new(); public void Expect(bool held, string what) { if (!held) { missed.Add(what); } } public void AssertNone() => Assert.Empty(missed); } [Fact] public void F() { var findings = new Findings(); using var held = Make(seam); held.Release(); findings.Expect(!held.RanOut, \"the hold ran out\"); }", "5d" },
        { "two creations, each read", UnitProject, HeldOwner + "[Fact] public void F() { using var first = Make(seam); using var second = Make(seam); first.Release(); second.Release(); first.AssertHeld(); second.AssertHeld(); }", "clean" },
        { "two creations, one read", UnitProject, HeldOwner + "[Fact] public void F() { using var first = Make(seam); using var second = Make(seam); first.Release(); second.Release(); first.AssertHeld(); }", "5d" },
        { "two creations in one local reassigned between them", UnitProject, HeldOwner + "[Fact] public void F() { var held = Make(seam); held.Release(); held = Make(seam); held.Release(); held.AssertHeld(); }", "5d" },
        { "a release only by the using's disposal, after the read", UnitProject, HeldOwner + "[Fact] public void F() { using var held = Make(seam); held.AssertHeld(); }", "clean" },
        // 5d, the flag rule.
        { "a guarded hold armed by a member whose one caller asserts", UnitProject, WitnessOwner + GuardedFixture + "[Fact] public void F() { var fixture = new Fixture(); fixture.Arm(); fixture.Teardown.Open(); fixture.Teardown.AssertTheTeardownWaited(); }", "clean" },
        { "the same caller not asserting", UnitProject, WitnessOwner + GuardedFixture + "[Fact] public void F() { var fixture = new Fixture(); fixture.Arm(); fixture.Teardown.Open(); }", "5d" },
        { "a second caller that does not assert", UnitProject, WitnessOwner + GuardedFixture + "[Fact] public void F() { var fixture = new Fixture(); fixture.Arm(); fixture.Teardown.Open(); fixture.Teardown.AssertTheTeardownWaited(); } [Fact] public void G() { var fixture = new Fixture(); fixture.Arm(); }", "5d" },
        { "the guard read first in a seam's &&", UnitProject, WitnessOwner + "sealed class Fixture { public Witness Teardown { get; } = new(); private bool armed; public void Arm() => armed = true; public void Install(Seam s) => s.AskForTests = () => Volatile.Read(ref armed) && Teardown.Hold(); } [Fact] public void F() { var fixture = new Fixture(); fixture.Install(seam); fixture.Arm(); fixture.Teardown.AssertTheTeardownWaited(); }", "clean" },
        { "a hold in a seam a member assigns, its caller asserting", UnitProject, WitnessOwner + "sealed class Fixture { public Witness Teardown { get; } = new(); public void HoldTheStage(Seam s) => s.HookForTests = () => Teardown.Hold(); } [Fact] public void F() { var fixture = new Fixture(); fixture.HoldTheStage(seam); fixture.Teardown.AssertTheTeardownWaited(); }", "clean" },
        { "a hold in a seam a member assigns, its caller not asserting", UnitProject, WitnessOwner + "sealed class Fixture { public Witness Teardown { get; } = new(); public void HoldTheStage(Seam s) => s.HookForTests = () => Teardown.Hold(); } [Fact] public void F() { var fixture = new Fixture(); fixture.HoldTheStage(seam); }", "5d" },
        { "a fact that assigns the seam itself and asserts", UnitProject, WitnessOwner + "sealed class Fixture { public Witness Teardown { get; } = new(); } [Fact] public void F() { var fixture = new Fixture(); seam.HookForTests = () => fixture.Teardown.Hold(); fixture.Teardown.AssertTheTeardownWaited(); }", "clean" },
        { "a fact that assigns the seam itself and does not assert", UnitProject, WitnessOwner + "sealed class Fixture { public Witness Teardown { get; } = new(); } [Fact] public void F() { var fixture = new Fixture(); seam.HookForTests = () => fixture.Teardown.Hold(); }", "5d" },
        { "a guard written only by the constructor", UnitProject, WitnessOwner + "sealed class Fixture { public Witness Teardown { get; } = new(); private bool armed; public Fixture() => armed = true; public void Run() { if (Volatile.Read(ref armed)) { _ = Teardown.Hold(); } } }", "5d" },
        { "a hold in neither form", UnitProject, WitnessOwner + "sealed class Fixture { public Witness Teardown { get; } = new(); public void Run() => _ = Teardown.Hold(); }", "5d" },
        // W3 run: a hold armed in a fact's RunSta body, and a witness whose
        // expiry writes two records (TeardownWitness: _timedOut, and
        // _lateRuns through late). Ruling 4: each record must be asserted,
        // so asserting only the second is a 5d; one member or two that
        // together assert both is clean.
        { "a fact whose RunSta body assigns the seam and asserts", UnitProject, WitnessOwner + "sealed class Fixture { public Witness Teardown { get; } = new(); } [Fact] public void F() => RunSta(() => { var fixture = new Fixture(); seam.HookForTests = () => fixture.Teardown.Hold(); fixture.Teardown.AssertTheTeardownWaited(); });", "clean" },
        { "a fact whose RunSta body assigns the seam and does not assert", UnitProject, WitnessOwner + "sealed class Fixture { public Witness Teardown { get; } = new(); } [Fact] public void F() => RunSta(() => { var fixture = new Fixture(); seam.HookForTests = () => fixture.Teardown.Hold(); });", "5d" },
        { "an expiry that writes two records, the holder asserting the second", UnitProject, "sealed class Witness { private readonly ManualResetEventSlim opened = new(false); private bool timedOut; private int lateRuns; public bool TimedOut => timedOut; "
            + "public bool Hold() { bool open = opened.Wait(SlateWindows.Tests.Parks.Bound); if (!open) { timedOut = true; } bool late = !open; if (late) { Interlocked.Increment(ref lateRuns); } return late; } "
            + "public void Open() => opened.Set(); public void AssertTheTeardownWaited() => Assert.Equal(0, Volatile.Read(ref lateRuns)); } "
            + "sealed class Fixture { public Witness Teardown { get; } = new(); } [Fact] public void F() { var fixture = new Fixture(); seam.HookForTests = () => fixture.Teardown.Hold(); fixture.Teardown.Open(); fixture.Teardown.AssertTheTeardownWaited(); }", "5d" },
        { "an expiry that writes two records, the holder asserting both", UnitProject, "sealed class Witness { private readonly ManualResetEventSlim opened = new(false); private bool timedOut; private int lateRuns; public bool TimedOut => timedOut; "
            + "public bool Hold() { bool open = opened.Wait(SlateWindows.Tests.Parks.Bound); if (!open) { timedOut = true; } bool late = !open; if (late) { Interlocked.Increment(ref lateRuns); } return late; } "
            + "public void Open() => opened.Set(); public void AssertTheTeardownWaited() { Assert.False(TimedOut); Assert.Equal(0, Volatile.Read(ref lateRuns)); } } "
            + "sealed class Fixture { public Witness Teardown { get; } = new(); } [Fact] public void F() { var fixture = new Fixture(); seam.HookForTests = () => fixture.Teardown.Hold(); fixture.Teardown.Open(); fixture.Teardown.AssertTheTeardownWaited(); }", "clean" },
        // Pass 5, F5: each record's read follows the release (339 with 773).
        { "a held witness released, then each record asserted", UnitProject, TwoRecordWitness + "[Fact] public void F() { var w = new Witness(); seam.HookForTests = () => w.Hold(); w.Open(); w.AssertNoTimeOut(); w.AssertNoLateRun(); }", "clean" },
        { "a held witness with one record asserted before the release", UnitProject, TwoRecordWitness + "[Fact] public void F() { var w = new Witness(); seam.HookForTests = () => w.Hold(); w.AssertNoTimeOut(); w.Open(); w.AssertNoLateRun(); }", "5d" },
        // Pass 5, F6: a helper's asserts through different members add up.
        { "a held witness handed to a helper that asserts each record through its own member", UnitProject, TwoRecordWitness + "static void Check(Witness w) { w.AssertNoTimeOut(); w.AssertNoLateRun(); } [Fact] public void F() { var w = new Witness(); seam.HookForTests = () => w.Hold(); w.Open(); Check(w); }", "clean" },
        { "an expiry that writes two records, the holder asserting each through its own member", UnitProject, "sealed class Witness { private readonly ManualResetEventSlim opened = new(false); private bool timedOut; private int lateRuns; public bool TimedOut => timedOut; "
            + "public bool Hold() { bool open = opened.Wait(SlateWindows.Tests.Parks.Bound); if (!open) { timedOut = true; } bool late = !open; if (late) { Interlocked.Increment(ref lateRuns); } return late; } "
            + "public void Open() => opened.Set(); public void AssertNoTimeOut() => Assert.False(TimedOut); public void AssertNoLateRun() => Assert.Equal(0, Volatile.Read(ref lateRuns)); } "
            + "sealed class Fixture { public Witness Teardown { get; } = new(); } [Fact] public void F() { var fixture = new Fixture(); seam.HookForTests = () => fixture.Teardown.Hold(); fixture.Teardown.Open(); fixture.Teardown.AssertNoTimeOut(); fixture.Teardown.AssertNoLateRun(); }", "clean" },
        // 5e: a plain fact's park after a product call, each a seam park at
        // 10 s released in a finally.
        { "released in a fact after a product call", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { Stack.Clear(); } finally { gate.Set(); } }", "5a+5e" },
        { "the same, recorded and asserted", UnitProject, "[Fact] public void F() { bool ranOut = false; seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(10))) { ranOut = true; } }; try { Stack.Clear(); } finally { gate.Set(); } Assert.False(ranOut); }", "clean" },
        { "the release in a PumpedDispatcher.Run lambda", UnitProject, "[Fact] public void F() => SlateWindows.Tests.PumpedDispatcher.Run(() => { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { Stack.Clear(); } finally { gate.Set(); } });", "5a+5e" },
        { "the release in a StaThread.RunPumped lambda", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.RunPumped(() => { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { Stack.Clear(); } finally { gate.Set(); } });", "5a" },
        { "only test-member calls before the release", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { Press(); } finally { gate.Set(); } }", "5a" },
        { "a test helper whose body calls the product", UnitProject, "private void Touch() => Stack.Clear(); [Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { Touch(); } finally { gate.Set(); } }", "5a+5e" },
        { "the product call before the park's install", UnitProject, "[Fact] public void F() { Stack.Clear(); seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { Press(); } finally { gate.Set(); } }", "5a" },
        { "a product property set before the release", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { global::SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayIsOpen = static () => false; } finally { gate.Set(); } }", "5a+5e" },
        { "installed and released in a member the fact calls, a product call between", UnitProject, "private void Arm() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { Stack.Clear(); } finally { gate.Set(); } } [Fact] public void F() => Arm();", "5a+5e" },
        { "the same member with the product call before the install", UnitProject, "private void Arm() { Stack.Clear(); seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { Press(); } finally { gate.Set(); } } [Fact] public void F() => Arm();", "5a" },
        { "released through an owner's member with no product call, after one in the fact", UnitProject, "sealed class Held : IDisposable { private readonly ManualResetEventSlim held = new(false); public void Hook() { _ = held.Wait(TimeSpan.FromSeconds(10)); } public void Let() { try { } finally { held.Set(); } } public void Dispose() => held.Set(); } [Fact] public void F() { var h = new Held(); seam.HookForTests = h.Hook; Stack.Clear(); h.Let(); }", "5a" },
        { "the product call through a harness property of a product type", UnitProject, "sealed class Harness { public global::SlateWindows.Canvas.CanvasUndoStack Overlay { get; } = new(); } [Fact] public void F() { var harness = new Harness(); seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { harness.Overlay.Clear(); } finally { gate.Set(); } }", "5a+5e" },
        { "an inline seam setter before the lambda head, no other product call", UnitProject, "[Fact] public void F() { global::SlateWindows.CanvasMediaPolicy.BetweenCheckAndLaunchForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { Press(); } finally { gate.Set(); } }", "5a" },
        { "a product creation as the only product call", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { _ = new global::SlateWindows.Canvas.CanvasUndoStack(); } finally { gate.Set(); } }", "5a+5e" },
        { "the only product call in a lambda handed to Task.Run", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { _ = Task.Run(() => Stack.Clear()); } finally { gate.Set(); } }", "5a" },
        { "the only product call in a lambda a test helper runs at once", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { Lane.Now(() => Stack.Clear()); } finally { gate.Set(); } }", "5a+5e" },
        { "the window calls A, A calls B, B calls the product", UnitProject, "private void A() => B(); private void B() => Stack.Clear(); [Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { A(); } finally { gate.Set(); } }", "5a+5e" },
        { "the product call one member too deep", UnitProject, "private void A() => B(); private void B() => C(); private void C() => Stack.Clear(); [Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; try { A(); } finally { gate.Set(); } }", "5a" },
        { "the release in a local function, the product call in the fact before its call", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; void Let() { try { } finally { gate.Set(); } } Stack.Clear(); Let(); }", "5a" },
        { "the release in a local function after a product call inside it", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; void Let() { try { Stack.Clear(); } finally { gate.Set(); } } Let(); }", "5a+5e" },
        // 5e: the window of a release in a lambda that runs at once is read
        // out through that lambda, to the fact or member around it.
        { "the release in a callback handed to the only product call", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; _ = global::SlateWindows.EditorInteractionCoordinator.DecodeImage([0], \"image/svg+xml\", _ => { gate.Set(); return true; }, out _, out _); }", "5a+5e" },
        { "the release in a lambda a test helper runs at once, after a product call", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; Stack.Clear(); Lane.Now(() => gate.Set()); }", "5a+5e" },
        { "the same in a member the fact calls", UnitProject, "private void Arm() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; Stack.Clear(); Lane.Now(() => gate.Set()); } [Fact] public void F() => Arm();", "5a+5e" },
        { "the release in a lambda a test helper runs at once, the product call before the install", UnitProject, "[Fact] public void F() { Stack.Clear(); seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; Lane.Now(() => gate.Set()); }", "5a" },
        { "the release in a lambda handed to Task.Run, after a product call", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; Stack.Clear(); _ = Task.Run(() => gate.Set()); }", "5a" },
        // 5e: a lambda a test type's constructor hands on to a new thread
        // runs later, as one handed to the thread itself does.
        { "the park and the only product call in a CanvasWorker body", UnitProject, "[Fact] public void F() { var worker = new SlateWindows.Tests.CanvasWorker(() => { _ = gate.Wait(TimeSpan.FromSeconds(10)); Stack.Clear(); }); worker.Start(); gate.Set(); }", "5a" },
        { "the only product call in a delegate a constructor hands straight to a new thread", UnitProject, "sealed class Runner { private readonly Thread thread; public Runner(ThreadStart body) => thread = new Thread(body); public void Start() => thread.Start(); } [Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; var runner = new Runner(() => Stack.Clear()); runner.Start(); gate.Set(); }", "5a" },
        { "the only product call in the delegate a constructor runs at once, beside one it hands to a thread", UnitProject, "sealed class Runner { private readonly Thread thread; public Runner(Action now, Action later) { now(); thread = new Thread(() => later()); } public void Start() => thread.Start(); } [Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; var runner = new Runner(() => Stack.Clear(), () => { }); runner.Start(); gate.Set(); }", "5a+5e" },
        { "the release in a CanvasWorker body, after a product call", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(10)); }; Stack.Clear(); new SlateWindows.Tests.CanvasWorker(() => gate.Set()).Start(); }", "5a" },
        // 5a: the bound.
        { "a seam park at 30 s", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(30)); }; }", "5a" },
        { "a seam park at Parks.Bound", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(SlateWindows.Tests.Parks.Bound); }; }", "clean" },
        { "Parks.Bound less a second", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(SlateWindows.Tests.Parks.Bound - TimeSpan.FromSeconds(1)); }; }", "5a" },
        { "a seam hold that names no bound", UnitProject, "void F() { seam.HookForTests = () => { _ = SlateWindows.Tests.Parks.Hold(gate, CancellationToken.None); }; }", "clean" },
        { "a seam hold with a 30 s bound", UnitProject, "void F() { seam.HookForTests = () => { _ = SlateWindows.Tests.Parks.Hold(gate, CancellationToken.None, TimeSpan.FromSeconds(30)); }; }", "5a" },
        { "a literal 7 min (exactness)", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromMinutes(7)); }; }", "5a" },
        { "a literal 6 min", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromMinutes(6)); }; }", "clean" },
        { "a static readonly field of 6 min", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(SixMinutes); }; }", "clean" },
        { "a static readonly field of 5 min", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(FiveMinutes); }; }", "5a" },
        { "a local set once to 6 min", UnitProject, "void F() { TimeSpan bound = TimeSpan.FromMinutes(6); seam.HookForTests = () => { _ = gate.Wait(bound); }; }", "clean" },
        { "the same local assigned again", UnitProject, "void F() { TimeSpan bound = TimeSpan.FromMinutes(6); bound = TimeSpan.FromMinutes(6); seam.HookForTests = () => { _ = gate.Wait(bound); }; }", "5a" },
        { "an int bound of 30000 in a double's member", UnitProject, "sealed class Held : IDisposable { private readonly ManualResetEventSlim held = new(false); public void Hold() { _ = held.Wait(30000); } public void Dispose() => held.Set(); }", "5a" },
        { "a bound that does not fold", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(Computed()); }; }", "5a" },
        { "FromMilliseconds of a constant, 6 min", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromMilliseconds(360000)); }; }", "clean" },
        { "a const int of 360000 ms", UnitProject, "private const int Ms = 360000; void F() { seam.HookForTests = () => { _ = gate.Wait(Ms); }; }", "clean" },
        { "a const int of 30000 ms", UnitProject, "private const int Ms = 30000; void F() { seam.HookForTests = () => { _ = gate.Wait(Ms); }; }", "5a" },
        // W3 run, the gate's five: a bound that is the member's parameter
        // folds at each call, and every call must pass the park bound.
        { "a parameter bound every call passes as the park bound", UnitProject, "void Park(TimeSpan bound) { seam.HookForTests = () => { _ = gate.Wait(bound); }; } void F() { Park(SlateWindows.Tests.Parks.Bound); Park(TimeSpan.FromMinutes(6)); }", "clean" },
        { "a parameter bound one call passes shorter", UnitProject, "void Park(TimeSpan bound) { seam.HookForTests = () => { _ = gate.Wait(bound); }; } void F() { Park(SlateWindows.Tests.Parks.Bound); Park(TimeSpan.FromSeconds(30)); }", "5a" },
        { "a parameter bound nothing passes", UnitProject, "void Park(TimeSpan bound) { seam.HookForTests = () => { _ = gate.Wait(bound); }; }", "5a" },
        // A poll whose condition writes a local the function reads after it:
        // the local carries the answer (null on the expiry).
        { "a poll's local read after it with ?? throw", UnitProject, "static string? Found() => null; void F() { seam.HookForTests = () => { string? line = null; _ = SpinWait.SpinUntil(() => { line = Found(); return line is not null; }, TimeSpan.FromSeconds(30)); _ = line ?? throw new TimeoutException(); }; }", "clean" },
        { "a poll's local tested is null and thrown on", UnitProject, "static string? Found() => null; void F() { seam.HookForTests = () => { string? line = null; _ = SpinWait.SpinUntil(() => { line = Found(); return line is not null; }, TimeSpan.FromSeconds(30)); if (line is null) { throw new TimeoutException(); } }; }", "clean" },
        // Pass 5, F3: a bool? answer through ?. is false on the expiry, not null.
        { "a bool? answer through ?. with ?? throw", UnitProject, "void F() { ManualResetEventSlim? maybe = gate; seam.HookForTests = () => { _ = maybe?.Wait(TimeSpan.FromSeconds(30)) ?? throw new InvalidOperationException(); }; }", "5a" },
        { "a bool? answer through ?. tested is null and thrown on", UnitProject, "void F() { ManualResetEventSlim? maybe = gate; seam.HookForTests = () => { if (maybe?.Wait(TimeSpan.FromSeconds(30)) is null) { throw new TimeoutException(); } }; }", "5a" },
        // Pass 5, F4: the poll must answer true only once its local holds
        // something; a local tested for a value keeps the last read.
        { "a poll's local that holds its last read on the expiry", UnitProject, "static string? Found() => null; void F() { seam.HookForTests = () => { string? line = null; _ = SpinWait.SpinUntil(() => { line = Found(); return line == \"ready\"; }, TimeSpan.FromSeconds(30)); Assert.NotNull(line); }; }", "5a" },
        { "a poll's local that returns true on a non-null term of ||", UnitProject, "static string? Found() => null; static bool Gone() => false; void F() { seam.HookForTests = () => { string? line = null; _ = SpinWait.SpinUntil(() => { line = Found(); if (line is not null || Gone()) { return true; } return false; }, TimeSpan.FromSeconds(30)); _ = line ?? throw new TimeoutException(); }; }", "clean" },
        { "a poll's local never read after it", UnitProject, "static string? Found() => null; void F() { seam.HookForTests = () => { string? line = null; _ = SpinWait.SpinUntil(() => { line = Found(); return line is not null; }, TimeSpan.FromSeconds(30)); Press(); }; }", "5a" },
        { "5 min + 1 min", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromMinutes(5) + TimeSpan.FromMinutes(1)); }; }", "clean" },
        { "3 min * 2", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromMinutes(3) * 2); }; }", "clean" },
        { "12 min / 2 (ruling (c))", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromMinutes(12) / 2); }; }", "clean" },
        { "FromHours(1) / 10 (ruling (c))", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromHours(1) / 10); }; }", "clean" },
        { "FromTicks of 6 min (ruling (c))", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromTicks(3600000000)); }; }", "clean" },
        { "a two-level field chain to 6 min (ruling (c))", UnitProject, "private static readonly TimeSpan Inner = TimeSpan.FromMinutes(6); private static readonly TimeSpan Outer = Inner; void F() { seam.HookForTests = () => { _ = gate.Wait(Outer); }; }", "clean" },
        { "a two-level field chain to 5 min (ruling (c))", UnitProject, "private static readonly TimeSpan Inner = TimeSpan.FromMinutes(5); private static readonly TimeSpan Outer = Inner; void F() { seam.HookForTests = () => { _ = gate.Wait(Outer); }; }", "5a" },
        { "TimeSpan.MaxValue (ruling (c))", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.MaxValue); }; }", "5a" },
        { "TimeSpan.Zero, a poll (ruling (a))", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.Zero); }; }", "clean" },
        { "an int bound of 0, a poll (ruling (a))", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(0); }; }", "clean" },
        { "a poll on the expiry's path is not another wait (ruling (a))", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { _ = other.Wait(0); throw new TimeoutException(); } }; }", "clean" },
        { "a negative int bound, read as infinite (ruling (c)): untimed (#2168)", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(-5); }; }", "5a" },
        // Each wait kind, a 30 s park in a double's member. Where the wait
        // has a gate 5c can name, the double's Dispose releases it, so the
        // row is 5a alone. Thread.Join and SpinWait.SpinUntil name no gate,
        // so 5c does not read them; a Barrier is a gate with no release 5c
        // counts (ReleaseNames has no Barrier member), so its row is 5a+5c.
        { "SemaphoreSlim.Wait", UnitProject, "sealed class W : IDisposable { private readonly SemaphoreSlim held = new(0); public void Hook() { _ = held.Wait(TimeSpan.FromSeconds(30)); } public void Dispose() => held.Release(); }", "5a" },
        { "SemaphoreSlim.Wait with a token", UnitProject, "sealed class W : IDisposable { private readonly SemaphoreSlim held = new(0); public void Hook() { _ = held.Wait(TimeSpan.FromSeconds(30), CancellationToken.None); } public void Dispose() => held.Release(); }", "5a" },
        { "CountdownEvent.Wait (ruling (c))", UnitProject, "sealed class W : IDisposable { private readonly CountdownEvent held = new(1); public void Hook() { _ = held.Wait(TimeSpan.FromSeconds(30)); } public void Dispose() => held.Signal(); }", "5a" },
        { "Task.Wait", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public void Hook() { _ = held.Task.Wait(TimeSpan.FromSeconds(30)); } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "Task.WaitAll", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public void Hook() { _ = Task.WaitAll([held.Task], TimeSpan.FromSeconds(30)); } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "WaitHandle.WaitOne", UnitProject, "sealed class W : IDisposable { private readonly ManualResetEvent held = new(false); public void Hook() { _ = held.WaitOne(TimeSpan.FromSeconds(30)); } public void Dispose() => held.Set(); }", "5a" },
        { "WaitHandle.WaitAll (ruling (c))", UnitProject, "sealed class W : IDisposable { private readonly ManualResetEvent[] held = [new(false)]; public void Hook() { _ = WaitHandle.WaitAll(held, TimeSpan.FromSeconds(30)); } public void Dispose() { foreach (ManualResetEvent each in held) { each.Set(); } } }", "5a" },
        { "Barrier.SignalAndWait", UnitProject, "sealed class W { private readonly Barrier held = new(2); public void Hook() { _ = held.SignalAndWait(TimeSpan.FromSeconds(30)); } }", "5a+5c" },
        { "Thread.Join", UnitProject, "sealed class W { private readonly Thread held = new(() => { }); public void Hook() { _ = held.Join(TimeSpan.FromSeconds(30)); } }", "5a" },
        { "SpinWait.SpinUntil", UnitProject, "sealed class W { private bool done; public void Hook() { _ = SpinWait.SpinUntil(() => done, TimeSpan.FromSeconds(30)); } }", "5a" },
        { "a worker park", UnitProject, "void F() { _ = Task.Run(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); g = false; }); }", "5a" },
        // The gate project.
        { "a gate seam park at 3 min", GateProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromMinutes(3)); }; }", "clean" },
        { "a gate seam park at 4 min", GateProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromMinutes(4)); }; }", "5a" },
        { "a gate join at 200 s", GateProject, "void F() { var thread = new Thread(() => { }); thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(200))); }", "5b" },
        { "a gate join that does not fold", GateProject, "void F() { var thread = new Thread(() => { }); thread.Start(); Assert.True(thread.Join(Computed())); }", "5b" },
        // Scope.
        { "a 30 s wait in a fact body", UnitProject, "[Fact] public void F() { _ = gate.Wait(TimeSpan.FromSeconds(30)); }", "clean" },
        { "in a lambda handed to StaThread.RunPumped", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.RunPumped(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); });", "clean" },
        { "in a lambda handed to a RunSta wrapper", UnitProject, "[Fact] public void F() => RunSta(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); });", "clean" },
        { "in a lambda handed to PumpedDispatcher.Run", UnitProject, "[Fact] public void F() => SlateWindows.Tests.PumpedDispatcher.Run(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); });", "clean" },
        { "in a lambda handed to Assert.Throws", UnitProject, "[Fact] public void F() => Assert.Throws<InvalidOperationException>(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); Press(); });", "clean" },
        { "in a Dispose that implements IDisposable", UnitProject, "sealed class Owner : IDisposable { private readonly ManualResetEventSlim held = new(false); public void Dispose() { _ = held.Wait(TimeSpan.FromSeconds(30)); } }", "clean" },
        { "in an explicit IDisposable.Dispose", UnitProject, "sealed class Owner : IDisposable { private readonly ManualResetEventSlim held = new(false); void IDisposable.Dispose() { _ = held.Wait(TimeSpan.FromSeconds(30)); } }", "clean" },
        { "in a DisposeAsync that implements IAsyncDisposable", UnitProject, "sealed class Owner : IAsyncDisposable { private readonly ManualResetEventSlim held = new(false); public ValueTask DisposeAsync() { _ = held.Wait(TimeSpan.FromSeconds(30)); return ValueTask.CompletedTask; } }", "clean" },
        { "a 30 s wait in a theory body", UnitProject, "[Theory] [InlineData(1)] public void F(int n) { _ = gate.Wait(TimeSpan.FromSeconds(30)); }", "clean" },
        { "in a lambda handed straight to StaThread.Run", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.Run(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); });", "clean" },
        { "in a lambda handed to StaThread.Run<T>", UnitProject, "[Fact] public void F() { int n = SlateWindows.Tests.StaThread.Run<int>(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); return 1; }); Assert.Equal(1, n); }", "clean" },
        { "in a lambda handed to GateJourney.Run as its journey", GateProject, "[Fact] public void F() => SlateWindows.AccessibilityTests.GateJourney.Run(\"f\", \"logs\", () => { _ = gate.Wait(TimeSpan.FromSeconds(30)); }, () => { });", "clean" },
        { "in a lambda handed to GateJourney.Run as its teardown", GateProject, "[Fact] public void F() => SlateWindows.AccessibilityTests.GateJourney.Run(\"f\", \"logs\", () => { }, () => { _ = gate.Wait(TimeSpan.FromSeconds(30)); });", "clean" },
        { "in a journey handed to GateJourney.Run from a helper", GateProject, "void Helper() => SlateWindows.AccessibilityTests.GateJourney.Run(\"f\", \"logs\", () => { _ = gate.Wait(TimeSpan.FromSeconds(30)); }, () => { });", "5a" },
        { "in the evidence a fact hands GateJourney.Run", GateProject, "[Fact] public void F() => SlateWindows.AccessibilityTests.GateJourney.Run(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); return (\"f\", \"logs\"); }, () => { }, () => { });", "5a" },
        { "a seam lambda inside a GateJourney.Run journey", GateProject, "[Fact] public void F() => SlateWindows.AccessibilityTests.GateJourney.Run(\"f\", \"logs\", () => { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(30)); }; }, () => { });", "5a" },
        { "a seam lambda inside a RunSta body", UnitProject, "[Fact] public void F() => RunSta(() => { seam.HookForTests = () => { _ = gate.Wait(TimeSpan.FromSeconds(30)); }; });", "5a" },
        { "in a local function inside a fact", UnitProject, "[Fact] public void F() { void Hold() { _ = gate.Wait(TimeSpan.FromSeconds(30)); } Hold(); }", "5a" },
        { "in a lambda handed to a two-level wrapper", UnitProject, "[Fact] public void F() => RunStaTwice(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); });", "5a" },
        // W3 run: TextScaleTests.OnOwnThread hands StaThread.Run a lambda
        // that invokes its body, a one-level wrapper by the spec's name.
        { "in a lambda handed to a wrapper whose StaThread body invokes it", UnitProject, "private static void OnOwn(Action body) => SlateWindows.Tests.StaThread.Run(() => { body(); }, TimeSpan.FromSeconds(180)); [Fact] public void F() => OnOwn(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); });", "clean" },
        { "in a lambda handed as the second delegate a wrapper's StaThread body invokes", UnitProject, "private static void OnOwn(Action log, Action body) => SlateWindows.Tests.StaThread.Run(() => { log(); body(); }, TimeSpan.FromSeconds(180)); [Fact] public void F() => OnOwn(() => { }, () => { _ = gate.Wait(TimeSpan.FromSeconds(30)); });", "clean" },
        { "in a lambda handed to that wrapper wrapped again", UnitProject, "private static void OnOwn(Action body) => SlateWindows.Tests.StaThread.Run(() => { body(); }, TimeSpan.FromSeconds(180)); private static void OnOwnTwice(Action body) => OnOwn(() => body()); [Fact] public void F() => OnOwnTwice(() => { _ = gate.Wait(TimeSpan.FromSeconds(30)); });", "5a" },
        { "in a Dispose that implements nothing", UnitProject, "sealed class Owner { private readonly ManualResetEventSlim held = new(false); public void Dispose() { _ = held.Wait(TimeSpan.FromSeconds(30)); } public void Let() { try { } finally { held.Set(); } } }", "5a" },
        // The answer: round 1's shapes.
        { "an asserted answer in a seam", UnitProject, "void F() { seam.HookForTests = () => Assert.True(gate.Wait(TimeSpan.FromSeconds(1))); }", "clean" },
        { "an expiry that throws", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException(); }; }", "clean" },
        { "an answer stored and never read", UnitProject, "void F() { seam.HookForTests = () => { bool ok = gate.Wait(TimeSpan.FromSeconds(30)); }; }", "5a" },
        { "an answer stored and asserted", UnitProject, "void F() { seam.HookForTests = () => { bool ok = gate.Wait(TimeSpan.FromSeconds(30)); Assert.True(ok); }; }", "clean" },
        { "a returned answer whose task is discarded", UnitProject, "void F() { _ = Lane.Run(() => { return gate.Wait(TimeSpan.FromSeconds(30)); }); }", "5a" },
        { "a returned answer whose task's Result is asserted", UnitProject, "void F() { Assert.True(Lane.Run(() => { return gate.Wait(TimeSpan.FromSeconds(30)); }).Result); }", "clean" },
        // #2168: a wait with no time limit never runs out, so wherever the
        // scope reads a park it is one under 5a, whatever reads its answer.
        // 5c reads its gate as any park's; 5e leaves it to 5a.
        { "no bound", UnitProject, "void F() { seam.HookForTests = () => { gate.Wait(); }; }", "5a" },
        { "Timeout.Infinite", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(Timeout.Infinite); }; }", "5a" },
        { "Timeout.InfiniteTimeSpan", UnitProject, "void F() { seam.HookForTests = () => { _ = gate.Wait(Timeout.InfiniteTimeSpan); }; }", "5a" },
        { "no bound, a token only", UnitProject, "void F() { seam.HookForTests = () => { gate.Wait(CancellationToken.None); }; }", "5a" },
        { "Timeout.Infinite with its answer asserted", UnitProject, "void F() { seam.HookForTests = () => Assert.True(gate.Wait(Timeout.Infinite)); }", "5a" },
        { "WaitHandle.WaitOne with no bound", UnitProject, "sealed class W : IDisposable { private readonly ManualResetEvent held = new(false); public void Hook() { _ = held.WaitOne(); } public void Dispose() => held.Set(); }", "5a" },
        { "Task.WaitAll with no bound", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public void Hook() { Task.WaitAll(held.Task); } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "Thread.Join with no bound", UnitProject, "sealed class W { private readonly Thread held = new(() => { }); public void Hook() { held.Join(); } }", "5a" },
        { "SpinWait.SpinUntil with no bound", UnitProject, "sealed class W { private bool done; public void Hook() { SpinWait.SpinUntil(() => done); } }", "5a" },
        { "Barrier.SignalAndWait with no bound", UnitProject, "sealed class W { private readonly Barrier held = new(2); public void Hook() { held.SignalAndWait(); } }", "5a+5c" },
        { "no bound, a gate handed in, released in the caller's finally", UnitProject, "sealed class C { private static void Hold(ManualResetEventSlim held) { held.Wait(); } public void Then() { var x = new ManualResetEventSlim(false); try { _ = Task.Run(() => Hold(x)); } finally { x.Set(); } } }", "5a" },
        { "no bound, a gate handed in, released inline", UnitProject, "sealed class C { private static void Hold(ManualResetEventSlim held) { held.Wait(); } public void Then() { var x = new ManualResetEventSlim(false); _ = Task.Run(() => Hold(x)); x.Set(); } }", "5a+5c" },
        { "no bound in a plain fact's seam, released in a finally after a product call", UnitProject, "[Fact] public void F() { var held = new ManualResetEventSlim(false); seam.HookForTests = () => { held.Wait(); }; try { Stack.Clear(); } finally { held.Set(); } }", "5a" },
        { "no bound in a gate seam park", GateProject, "void F() { seam.HookForTests = () => { gate.Wait(); }; }", "5a" },
        { "no bound in a fact body", UnitProject, "[Fact] public void F() { gate.Wait(); }", "clean" },
        { "no bound in a lambda handed to StaThread.RunPumped", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.RunPumped(() => { gate.Wait(); });", "clean" },
        { "no bound in a Dispose that implements IDisposable", UnitProject, "sealed class Owner : IDisposable { private readonly ManualResetEventSlim held = new(false); public void Dispose() { held.Wait(); } }", "clean" },
        // #2168: an await with no time limit is an untimed park, as such a
        // wait is: a TaskCompletionSource's Task, Task.WaitAsync with a token
        // only, SemaphoreSlim.WaitAsync with no timeout, a WaitAsync or
        // Task.Delay that never runs out, Task.WhenAll with such a task among
        // its tasks, or Task.WhenAny of such tasks only, under parentheses,
        // ConfigureAwait and the arms of a ?:. A timed WaitAsync throws when
        // it runs out, so it parks only where a catch in its function
        // swallows the expiry. 5c reads the gate.
        { "an await of a TaskCompletionSource's Task", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { await held.Task; } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "an await of a TaskCompletionSource's Task through ConfigureAwait", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { await held.Task.ConfigureAwait(false); } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "an await in a seam lambda", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); private readonly Seam hooks = new(); public void Arm() { hooks.HookForTests = async () => { await held.Task; }; } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "Task.WaitAsync with a token only", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook(CancellationToken token) { await held.Task.WaitAsync(token); } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "Task.WaitAsync with the fact's token only", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { await held.Task.WaitAsync(SlateWindows.Tests.StaThread.Current); } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "SemaphoreSlim.WaitAsync with no timeout", UnitProject, "sealed class W : IDisposable { private readonly SemaphoreSlim held = new(0); public async Task Hook() { await held.WaitAsync(); } public void Dispose() => held.Release(); }", "5a" },
        { "SemaphoreSlim.WaitAsync with a token only", UnitProject, "sealed class W : IDisposable { private readonly SemaphoreSlim held = new(0); public async Task Hook(CancellationToken token) { await held.WaitAsync(token); } public void Dispose() => held.Release(); }", "5a" },
        { "Task.WaitAsync(Timeout.InfiniteTimeSpan)", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { await held.Task.WaitAsync(Timeout.InfiniteTimeSpan); } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "a ?: with one arm untimed", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook(bool late) { await (late ? held.Task : held.Task.WaitAsync(SlateWindows.Tests.Parks.Bound)).ConfigureAwait(false); } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "Task.WhenAll of two TaskCompletionSources' Tasks", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource one = new(); private readonly TaskCompletionSource two = new(); public async Task Hook() { await Task.WhenAll(one.Task, two.Task); } public void Dispose() { one.TrySetResult(); two.TrySetResult(); } }", "5a" },
        { "Task.WhenAny of two TaskCompletionSources' Tasks", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource one = new(); private readonly TaskCompletionSource two = new(); public async Task Hook() { await Task.WhenAny(one.Task, two.Task); } public void Dispose() { one.TrySetResult(); two.TrySetResult(); } }", "5a" },
        { "Task.WhenAll of an untimed and a bounded task", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource one = new(); private readonly TaskCompletionSource two = new(); public async Task Hook() { await Task.WhenAll(one.Task, two.Task.WaitAsync(SlateWindows.Tests.Parks.Bound)); } public void Dispose() { one.TrySetResult(); two.TrySetResult(); } }", "5a" },
        { "Task.WhenAll of a new array with an untimed task", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource one = new(); private readonly TaskCompletionSource two = new(); public async Task Hook(bool late) { await Task.WhenAll(new[] { one.Task, two.Task.WaitAsync(SlateWindows.Tests.Parks.Bound) }); } public void Dispose() { one.TrySetResult(); two.TrySetResult(); } }", "5a" },
        { "Task.WhenAll of a collection with an untimed task", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource one = new(); private readonly TaskCompletionSource two = new(); public async Task Hook(bool late) { await Task.WhenAll([one.Task, two.Task.WaitAsync(SlateWindows.Tests.Parks.Bound)]); } public void Dispose() { one.TrySetResult(); two.TrySetResult(); } }", "5a" },
        { "Task.WhenAny of a collection of untimed tasks only", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource one = new(); private readonly TaskCompletionSource two = new(); public async Task Hook() { await Task.WhenAny([one.Task, two.Task]); } public void Dispose() { one.TrySetResult(); two.TrySetResult(); } }", "5a" },
        { "Task.WhenAny of an untimed task and a ?: with one arm untimed", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource one = new(); private readonly TaskCompletionSource two = new(); public async Task Hook(bool late) { await Task.WhenAny(late ? one.Task : one.Task.WaitAsync(SlateWindows.Tests.Parks.Bound), two.Task); } public void Dispose() { one.TrySetResult(); two.TrySetResult(); } }", "5a" },
        { "Task.WhenAll of a ?: between a collection with an untimed task and a bounded one", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource one = new(); private readonly TaskCompletionSource two = new(); public async Task Hook(bool late) { await Task.WhenAll(late ? new[] { one.Task } : new[] { two.Task.WaitAsync(SlateWindows.Tests.Parks.Bound) }); } public void Dispose() { one.TrySetResult(); two.TrySetResult(); } }", "5a" },
        { "Task.Delay with no time limit and a token", UnitProject, "sealed class W { public async Task Hook(CancellationToken token) { await Task.Delay(Timeout.InfiniteTimeSpan, token); } }", "5a" },
        { "a 30 s WaitAsync whose expiry a catch swallows", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { try { await held.Task.WaitAsync(TimeSpan.FromSeconds(30)); } catch (TimeoutException) { } } public void Dispose() => held.TrySetResult(); }", "5a" },
        { "an untimed await whose gate is released only inline", UnitProject, "[Fact] public void F() { var held = new TaskCompletionSource(); seam.HookForTests = async () => { await held.Task; }; Press(); held.SetResult(); }", "5a+5c" },
        { "an untimed await whose gate is released in a finally", UnitProject, "[Fact] public void F() { var held = new TaskCompletionSource(); seam.HookForTests = async () => { await held.Task; }; try { Press(); } finally { held.TrySetResult(); } }", "5a" },
        { "an untimed await in a gate seam", GateProject, "void F() { var held = new TaskCompletionSource(); seam.HookForTests = async () => { await held.Task; }; try { Press(); } finally { held.TrySetResult(); } }", "5a" },
        { "Task.WaitAsync(Parks.Bound)", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { await held.Task.WaitAsync(SlateWindows.Tests.Parks.Bound); } public void Dispose() => held.TrySetResult(); }", "clean" },
        { "Task.WaitAsync(Parks.Bound, token)", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook(CancellationToken token) { await held.Task.WaitAsync(SlateWindows.Tests.Parks.Bound, token); } public void Dispose() => held.TrySetResult(); }", "clean" },
        { "Task.WaitAsync bounded by the park bound and the fact's token", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { await held.Task.WaitAsync(SlateWindows.Tests.Parks.Bound, SlateWindows.Tests.StaThread.Current); } public void Dispose() => held.TrySetResult(); }", "clean" },
        { "a 30 s WaitAsync that throws", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { await held.Task.WaitAsync(TimeSpan.FromSeconds(30)); } public void Dispose() => held.TrySetResult(); }", "clean" },
        { "a 30 s WaitAsync whose catch throws again", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { try { await held.Task.WaitAsync(TimeSpan.FromSeconds(30)); } catch (TimeoutException) { throw; } } public void Dispose() => held.TrySetResult(); }", "clean" },
        { "a 30 s WaitAsync whose catch takes only a cancel", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { try { await held.Task.WaitAsync(TimeSpan.FromSeconds(30)); } catch (OperationCanceledException) { } } public void Dispose() => held.TrySetResult(); }", "clean" },
        { "an untimed await in an async fact's body", UnitProject, "[Fact] public async Task F() { var held = new TaskCompletionSource(); held.SetResult(); await held.Task; }", "clean" },
        { "an untimed await in a DisposeAsync", UnitProject, "sealed class Owner : IAsyncDisposable { private readonly TaskCompletionSource held = new(); public async ValueTask DisposeAsync() { await held.Task; } }", "clean" },
        { "Task.WhenAny raced with a 5 s delay, its answer asserted", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public async Task Hook() { Assert.Same(held.Task, await Task.WhenAny(held.Task, Task.Delay(5000))); } public void Dispose() => held.TrySetResult(); }", "clean" },
        { "Task.WhenAll of a collection of bounded tasks", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource one = new(); private readonly TaskCompletionSource two = new(); public async Task Hook(bool late) { await Task.WhenAll([one.Task.WaitAsync(SlateWindows.Tests.Parks.Bound), two.Task.WaitAsync(SlateWindows.Tests.Parks.Bound)]); } public void Dispose() { one.TrySetResult(); two.TrySetResult(); } }", "clean" },
        { "Task.WhenAny of a collection raced with a 5 s delay, its answer asserted", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource one = new(); private readonly TaskCompletionSource two = new(); public async Task Hook() { Assert.Same(one.Task, await Task.WhenAny([one.Task, Task.Delay(5000)])); } public void Dispose() { one.TrySetResult(); two.TrySetResult(); } }", "clean" },
        { "a task a seam returns for the product to await", UnitProject, "sealed class W : IDisposable { private readonly TaskCompletionSource held = new(); public Func<CancellationToken, Task> Hook() => token => held.Task.WaitAsync(token); public void Dispose() => held.TrySetResult(); }", "clean" },
        { "an await of other work", UnitProject, "sealed class W { public async Task Hook() { await Task.Run(() => { }); } }", "clean" },
        // The answer: round 2's narrowing.
        { "a recorded expiry asserted in the declaring fact", UnitProject, "[Fact] public void F() { bool ranOut = false; seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { ranOut = true; } }; Assert.False(ranOut); }", "clean" },
        // A recorded limit (Codex round 1, H1, which the lead took out of this
        // PR, to be filed): 5c does not read a park whose expiry is used, so a
        // recorded or asserted park released only inline answers clean.
        { "a limit: a recorded park on a local gate released inline", UnitProject, "[Fact] public void F() { var held = new ManualResetEventSlim(false); bool ranOut = false; seam.HookForTests = () => { if (!held.Wait(TimeSpan.FromSeconds(30))) { ranOut = true; } }; Stack.Clear(); held.Set(); Assert.False(ranOut); }", "clean" },
        { "a limit: an asserted park on a seam's gate released inline after an assert and a product call", UnitProject, "[Fact] public void F() { using var held = new ManualResetEventSlim(false); seam.HookForTests = () => { Assert.True(held.Wait(TimeSpan.FromSeconds(30)), \"never released\"); }; Assert.True(true); Stack.Clear(); held.Set(); }", "clean" },
        { "a recorded park on a local gate released in a finally", UnitProject, "[Fact] public void F() { var held = new ManualResetEventSlim(false); bool ranOut = false; seam.HookForTests = () => { if (!held.Wait(TimeSpan.FromSeconds(30))) { ranOut = true; } }; try { Stack.Clear(); } finally { held.Set(); } Assert.False(ranOut); }", "clean" },
        { "a recorded expiry nothing asserts", UnitProject, "[Fact] public void F() { bool ranOut = false; seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { ranOut = true; } }; }", "5a" },
        { "an expiry that falls through", UnitProject, "void F() { seam.HookForTests = () => { if (gate.Wait(TimeSpan.FromSeconds(30))) { Thread.Sleep(500); } }; }", "5a" },
        { "a bare return on expiry in a void worker", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { return; } g = false; }; }", "5a" },
        { "a return when opened, a throw after", UnitProject, "void F() { seam.HookForTests = () => { if (gate.Wait(TimeSpan.FromSeconds(30))) { return; } throw new TimeoutException(); }; }", "clean" },
        { "the same if ending a for body", UnitProject, "void F() { seam.HookForTests = () => { for (int i = 0; i < 3; i++) { if (gate.Wait(TimeSpan.FromSeconds(30))) { return; } } throw new TimeoutException(); }; }", "clean" },
        { "an expiry that presses at a for body's end, the loop then ending the lambda (M2)", UnitProject, "void F() { seam.HookForTests = () => { for (int i = 0; i < 3; i++) { if (!gate.Wait(TimeSpan.FromSeconds(30))) { Press(); } } }; }", "5a" },
        { "the same at a while (true) body's end, which only runs again", UnitProject, "void F() { seam.HookForTests = () => { while (true) { if (!gate.Wait(TimeSpan.FromSeconds(30))) { Press(); } else { return; } } }; }", "clean" },
        { "a continue in a for loop that then ends the lambda (M2)", UnitProject, "void F() { seam.HookForTests = () => { for (int i = 0; i < 3; i++) { if (!gate.Wait(TimeSpan.FromSeconds(30))) { continue; } return; } }; }", "5a" },
        { "a continue in a for (;;) loop", UnitProject, "void F() { seam.HookForTests = () => { for (;;) { if (!gate.Wait(TimeSpan.FromSeconds(30))) { continue; } return; } }; }", "clean" },
        { "a continue in a switch inside a for (;;) loop goes to the loop", UnitProject, "void F() { int k = 1; seam.HookForTests = () => { for (;;) { switch (k) { case 1: if (!gate.Wait(TimeSpan.FromSeconds(30))) { continue; } return; default: return; } } }; }", "clean" },
        { "the expiry's path: a try that presses, its catch rethrows", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { try { Press(); } catch { throw; } } }; }", "5a" },
        { "the expiry's path: a try that throws, its catch throws", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { try { throw new TimeoutException(); } catch (InvalidOperationException) { throw; } } }; }", "clean" },
        { "the expiry's path: a throw in a try whose catch swallows it", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { try { throw new TimeoutException(); } catch (TimeoutException) { Press(); } } }; }", "5a" },
        { "the expiry's path: a throw in a finally", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { try { Press(); } finally { throw new TimeoutException(); } } }; }", "clean" },
        { "the expiry's path: a throw in a while body that may not run", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { while (g) { throw new TimeoutException(); } } }; }", "5a" },
        { "the expiry's path: a throw in a do body, which runs once", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { do { throw new TimeoutException(); } while (g); } }; }", "clean" },
        { "the expiry's path: a throw in one ?: arm", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { _ = g ? 1 : throw new TimeoutException(); } }; }", "5a" },
        { "the expiry's path: a throw in one ?: arm, an Assert in the other", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { _ = g ? throw new TimeoutException() : Assert.IsType<int>(1); } }; }", "clean" },
        { "the expiry's path: an Assert on the right of &&", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { _ = g && Assert.IsType<bool>(true); } }; }", "5a" },
        { "the expiry's path: a throw on the right of ??", UnitProject, "void F() { string? name = null; seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { _ = name ?? throw new TimeoutException(); } }; }", "5a" },
        // The expiry's path leaves a try through its finally, and goes on
        // through the rest of a switch section.
        { "the expiry's path: leaving a try through a finally that waits", UnitProject, "void F() { seam.HookForTests = () => { try { if (gate.Wait(TimeSpan.FromSeconds(30))) { return; } } finally { Assert.True(other.Wait(TimeSpan.FromSeconds(30))); } throw new TimeoutException(); }; }", "5a" },
        { "the expiry's path: leaving a try through a finally that does not wait", UnitProject, "void F() { seam.HookForTests = () => { try { if (gate.Wait(TimeSpan.FromSeconds(30))) { return; } } finally { Press(); } throw new TimeoutException(); }; }", "clean" },
        { "the expiry's path: leaving a catch through a finally that waits", UnitProject, "void F() { seam.HookForTests = () => { try { Press(); } catch (InvalidOperationException) { if (gate.Wait(TimeSpan.FromSeconds(30))) { return; } } finally { Assert.True(other.Wait(TimeSpan.FromSeconds(30))); } throw new TimeoutException(); }; }", "5a" },
        { "the expiry's path: an if that returns the exception from a fault seam", UnitProject, "void F() { seam.FaultForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { return new TimeoutException(); } return null; }; }", "clean" },
        { "the expiry's path: an if that returns null from a fault seam", UnitProject, "void F() { seam.FaultForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { return null; } return new TimeoutException(); }; }", "5a" },
        { "the expiry's path: a return through a finally that waits", UnitProject, "void F() { seam.FaultForTests = () => { try { if (!gate.Wait(TimeSpan.FromSeconds(30))) { return new TimeoutException(); } return null; } finally { Assert.True(other.Wait(TimeSpan.FromSeconds(30))); } }; }", "5a" },
        { "the expiry's path: a throw through a finally that waits", UnitProject, "void F() { seam.HookForTests = () => { try { if (!gate.Wait(TimeSpan.FromSeconds(30))) { throw new TimeoutException(); } } finally { Assert.True(other.Wait(TimeSpan.FromSeconds(30))); } }; }", "5a" },
        { "the expiry's path: a throw through a finally that does not wait", UnitProject, "void F() { seam.HookForTests = () => { try { if (!gate.Wait(TimeSpan.FromSeconds(30))) { throw new TimeoutException(); } } finally { Press(); } }; }", "clean" },
        // Pass 5, F2: a catch that may swallow the throw fails closed.
        // The lead's ruling on F2, option (a): a catch that records the caught
        // exception counts, with 5d and the order rule on its record.
        { "a throw a catch records, asserted after the release", UnitProject, CatchRecordingCell + "[Fact] public void F() { using var cell = Make(seam); cell.Release(); Assert.Empty(cell.Faults); }", "clean" },
        { "a throw a catch records, never asserted", UnitProject, CatchRecordingCell + "[Fact] public void F() { using var cell = Make(seam); cell.Release(); }", "5d" },
        { "a throw a catch records, asserted before the release", UnitProject, CatchRecordingCell + "[Fact] public void F() { using var cell = Make(seam); Assert.Empty(cell.Faults); cell.Release(); }", "5d" },
        // The lead's ruling on Codex round 1, M5: a ?: throw arm goes
        // through the same catch check as a throw statement.
        { "a ?: throw arm a catch around it swallows", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { try { _ = gate.Wait(TimeSpan.FromSeconds(30)) ? true : throw new TimeoutException(); } catch (TimeoutException) { } }; }", "5a" },
        { "a ?: throw arm a catch around it records, asserted", UnitProject, "[Fact] public void F() { var faults = new List<Exception>(); seam.HookForTests = () => { try { _ = gate.Wait(TimeSpan.FromSeconds(30)) ? true : throw new TimeoutException(); } catch (TimeoutException exception) { faults.Add(exception); } }; Assert.Empty(faults); }", "clean" },
        // M6: a catch counts only when its record write is unconditional.
        { "a throw a catch records only under an if", UnitProject, CatchRecordingCell.Replace("public readonly List<Exception> Faults = new(); ", "public readonly List<Exception> Faults = new(); public bool Enabled; ").Replace("Faults.Add(exception);", "if (Enabled) { Faults.Add(exception); }") + "[Fact] public void F() { using var cell = Make(seam); cell.Release(); Assert.Empty(cell.Faults); }", "5a" },
        { "the expiry's path: a throw a catch around it swallows", UnitProject, "void F() { seam.HookForTests = () => { try { if (!gate.Wait(TimeSpan.FromSeconds(30))) { throw new TimeoutException(); } } catch (TimeoutException) { Press(); } }; }", "5a" },
        { "the expiry's path: a return through a finally that does not wait", UnitProject, "void F() { seam.FaultForTests = () => { try { if (!gate.Wait(TimeSpan.FromSeconds(30))) { return new TimeoutException(); } return null; } finally { Press(); } }; }", "clean" },
        { "the expiry's path: the rest of a switch section throws", UnitProject, "void F() { int k = 1; seam.HookForTests = () => { switch (k) { case 1: if (gate.Wait(TimeSpan.FromSeconds(30))) { return; } throw new TimeoutException(); default: return; } }; }", "clean" },
        { "the expiry's path: the rest of a switch section presses", UnitProject, "void F() { int k = 1; seam.HookForTests = () => { switch (k) { case 1: if (gate.Wait(TimeSpan.FromSeconds(30))) { return; } Press(); break; default: return; } }; }", "5a" },
        { "the expiry's path: a goto", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { goto late; } return; late: throw new TimeoutException(); }; }", "5a" },
        { "the expiry writes a product type's static property (m5)", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { global::SlateWindows.Canvas.CanvasSurfaceView.ShellOverlayIsOpen = static () => true; } }; }", "5a" },
        { "a local counted, then a throw (M1)", UnitProject, "void F() { int tries = 0; seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { tries++; throw new TimeoutException(); } }; }", "clean" },
        { "a nested if whose one branch throws (ruling (d))", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { if (g) { throw new TimeoutException(); } } }; }", "5a" },
        { "a nested if: press, else throw (ruling (d))", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { if (g) { Press(); } else { throw new TimeoutException(); } } }; }", "5a" },
        { "the same branches swapped (ruling (d))", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { if (g) { throw new TimeoutException(); } else { Press(); } } }; }", "5a" },
        { "a nested if: throw, else another wait (n3)", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { if (g) { throw new TimeoutException(); } else { Assert.True(other.Wait(TimeSpan.FromSeconds(1))); } } }; }", "5a" },
        { "the same branches swapped (n3)", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { if (g) { Assert.True(other.Wait(TimeSpan.FromSeconds(1))); } else { throw new TimeoutException(); } } }; }", "5a" },
        { "a nested if whose branches both count (ruling (d))", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { if (g) { throw new TimeoutException(); } else { Assert.Fail(\"ran out\"); } } }; }", "clean" },
        { "CommandPaletteTests.Lane.cs:1005's five-step shape", UnitProject, "private static Task<bool> ReleaseOnce(ManualResetEventSlim asked, ManualResetEventSlim held) => Task.Run(() => { bool waited = asked.Wait(TimeSpan.FromSeconds(30)); held.Set(); return waited; }); private static void AssertReleased(Task<bool> release) => Assert.True(release.Wait(TimeSpan.FromSeconds(30)) && release.Result, \"never asked\"); [Fact] public void F() { Task<bool> release = ReleaseOnce(other, gate); AssertReleased(release); }", "clean" },
        // W3 run: the five-step shape counts the local its own lambda
        // returns as one step with the return; a sixth step is past the limit.
        { "the five-step shape with a sixth step", UnitProject, "private static Task<bool> ReleaseOnce(ManualResetEventSlim asked, ManualResetEventSlim held) => Task.Run(() => { bool waited = asked.Wait(TimeSpan.FromSeconds(30)); held.Set(); return waited; }); private static void AssertReleased(Task<bool> release) => Check(release); private static void Check(Task<bool> handed) => Assert.True(handed.Result, \"never asked\"); [Fact] public void F() { Task<bool> release = ReleaseOnce(other, gate); AssertReleased(release); }", "5a" },
        // W3 run: CommandPaletteTests 1212 and 1267 assert gate?.Wait(...) ?? true.
        { "an answer through ?. and ?? in an Assert", UnitProject, "void F() { ManualResetEventSlim? maybe = gate; seam.HookForTests = () => Assert.True(maybe?.Wait(TimeSpan.FromSeconds(30)) ?? true); }", "clean" },
        { "the same answer discarded", UnitProject, "void F() { ManualResetEventSlim? maybe = gate; seam.HookForTests = () => { _ = maybe?.Wait(TimeSpan.FromSeconds(30)) ?? true; }; }", "5a" },
        // W3 run: CommandPaletteRealInputTests' Track<T> hands each task back
        // to the call that passed it; its other calls carry other tasks.
        { "a generic pass-through whose other calls carry other tasks", UnitProject, "static T Pass<T>(T task) => task; [Fact] public void F() { Task<bool> t = Pass(Task.Run(() => gate.Wait(TimeSpan.FromSeconds(30)))); _ = Pass(Task.CompletedTask); Assert.True(t.Result); }", "clean" },
        { "the same pass-through, its own call's task never read", UnitProject, "static T Pass<T>(T task) => task; [Fact] public void F() { Task<bool> t = Pass(Task.Run(() => gate.Wait(TimeSpan.FromSeconds(30)))); Assert.True(Pass(Task.FromResult(true)).Result); }", "5a" },
        { "an expiry that presses, then another wait", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30))) { Press(); } Assert.True(other.Wait(TimeSpan.FromSeconds(1))); }; }", "5a" },
        { "g && !answer with a throwing branch", UnitProject, "void F() { seam.HookForTests = () => { if (g && !gate.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException(); }; }", "clean" },
        { "!answer && g with a throwing branch", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30)) && g) throw new TimeoutException(); }; }", "5a" },
        { "!answer || g with a throwing branch", UnitProject, "void F() { seam.HookForTests = () => { if (!gate.Wait(TimeSpan.FromSeconds(30)) || g) throw new TimeoutException(); }; }", "clean" },
        { "a fault seam's TimeoutException", UnitProject, "void F() { seam.FaultForTests = () => gate.Wait(TimeSpan.FromSeconds(30)) ? null : new TimeoutException(); }", "clean" },
        { "an answer handed to a helper that asserts it", UnitProject, "void F() { seam.HookForTests = () => Lane.Check(gate.Wait(TimeSpan.FromSeconds(30))); }", "clean" },
        { "an answer handed to a helper that ignores it", UnitProject, "void F() { seam.HookForTests = () => Lane.Ignore(gate.Wait(TimeSpan.FromSeconds(30))); }", "5a" },
        // The answer: round 3's Words.
        // Its record is a field, so it is held the way 5d asks: an owner the
        // fact creates, installs, releases and then asserts.
        { "late = !opened || g, counted and asserted", UnitProject, "sealed class Witness : IDisposable { private readonly ManualResetEventSlim opened = new(false); private bool g = true; private int late; "
            + "public void Hold() { bool opened = this.opened.Wait(TimeSpan.FromSeconds(30)); bool late = !opened || g; if (late) Interlocked.Increment(ref this.late); } "
            + "public void Open() => opened.Set(); public void AssertNoneLate() => Assert.Equal(0, Volatile.Read(ref late)); public void Dispose() => opened.Set(); } "
            + "[Fact] public void F() { using var witness = new Witness(); seam.HookForTests = witness.Hold; witness.Open(); witness.AssertNoneLate(); }", "clean" },
        { "return late into if (Hold()) throw at each call", UnitProject, "sealed class Hold2 : IDisposable { private readonly ManualResetEventSlim opened = new(false); public bool Hold() { bool late = !opened.Wait(TimeSpan.FromSeconds(30)); return late; } public void Dispose() => opened.Set(); } void A(Hold2 w) { if (w.Hold()) throw new TimeoutException(); } void B(Hold2 w) { if (w.Hold()) throw new TimeoutException(); }", "clean" },
        { "the same with one call discarding it", UnitProject, "sealed class Hold2 : IDisposable { private readonly ManualResetEventSlim opened = new(false); public bool Hold() { bool late = !opened.Wait(TimeSpan.FromSeconds(30)); return late; } public void Dispose() => opened.Set(); } void A(Hold2 w) { if (w.Hold()) throw new TimeoutException(); } void B(Hold2 w) { _ = w.Hold(); }", "5a" },
        { "late = opened && g", UnitProject, "[Fact] public void F() { seam.HookForTests = () => { bool opened = gate.Wait(TimeSpan.FromSeconds(30)); bool late = opened && g; if (late) Interlocked.Increment(ref this.late); }; Assert.Equal(0, late); }", "5a" },
        { "Task.Run's answer through Result", UnitProject, "[Fact] public void F() { Task<bool> t = Task.Run(() => gate.Wait(TimeSpan.FromSeconds(30))); Assert.True(t.Result); }", "clean" },
        { "Task.Run's answer through GetResult", UnitProject, "[Fact] public void F() { Task<bool> t = Task.Run(() => gate.Wait(TimeSpan.FromSeconds(30))); Assert.True(t.GetAwaiter().GetResult()); }", "clean" },
        { "Task.Run's answer through await", UnitProject, "[Fact] public async Task F() { Task<bool> t = Task.Run(() => gate.Wait(TimeSpan.FromSeconds(30))); Assert.True(await t); }", "clean" },
        { "the same shape as a Func<object?>", UnitProject, "void F() { seam.ValueForTests = () => gate.Wait(TimeSpan.FromSeconds(30)) ? null : new TimeoutException(); }", "5a" },
        { "a nudge loop ending a lambda with no value", UnitProject, "void F() { _ = Task.Run(() => { for (int i = 0; i < 60 && !gate.Wait(TimeSpan.FromSeconds(1)); i++) { g = !g; } }); }", "5a" },
        { "the same loop followed by a throw", UnitProject, "void F() { _ = Task.Run(() => { for (int i = 0; i < 60 && !gate.Wait(TimeSpan.FromSeconds(1)); i++) { g = !g; } throw new TimeoutException(); }); }", "clean" },
        { "852's shape: five steps", UnitProject, "[Fact] public void F() { Task<bool> driver = Lane.Track(Task.Run(() => { for (int i = 0; i < 60 && !gate.Wait(TimeSpan.FromSeconds(1)); i++) { g = !g; } return gate.IsSet; })); Assert.True(driver.GetAwaiter().GetResult()); }", "clean" },
        { "852's shape, never asserted", UnitProject, "[Fact] public void F() { Task<bool> driver = Lane.Track(Task.Run(() => { for (int i = 0; i < 60 && !gate.Wait(TimeSpan.FromSeconds(1)); i++) { g = !g; } return gate.IsSet; })); driver.GetAwaiter().GetResult(); }", "5a" },
        { "852's shape with a sixth step", UnitProject, "[Fact] public void F() { Task<bool> driver = Lane.Track(Task.Run(() => { for (int i = 0; i < 60 && !gate.Wait(TimeSpan.FromSeconds(1)); i++) { g = !g; } return gate.IsSet; })); bool ended = driver.GetAwaiter().GetResult(); Assert.True(ended); }", "5a" },
        // 5b: budgets.
        { "a 6 min budget", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.Run(() => { }, TimeSpan.FromMinutes(6));", "5b" },
        { "a 300 s budget with a 60 s grace", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.Run(() => { }, TimeSpan.FromSeconds(300), \"m\", unwindGrace: TimeSpan.FromSeconds(60));", "5b" },
        { "a pumped 349 s budget", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.RunPumped(() => { }, TimeSpan.FromSeconds(349));", "clean" },
        { "a pumped 350 s budget (the boundary)", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.RunPumped(() => { }, TimeSpan.FromSeconds(350));", "5b" },
        { "a local budget set once to 20 s", UnitProject, "[Fact] public void F() { TimeSpan limit = TimeSpan.FromSeconds(20); SlateWindows.Tests.StaThread.Run(() => { }, limit); }", "clean" },
        { "the same local assigned again", UnitProject, "[Fact] public void F() { TimeSpan limit = TimeSpan.FromSeconds(20); limit = TimeSpan.FromSeconds(30); SlateWindows.Tests.StaThread.Run(() => { }, limit); }", "5b" },
        { "an explicit null budget, the default", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.Run(() => { }, null);", "clean" },
        { "an explicit default budget", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.Run(() => { }, default);", "clean" },
        { "a named timeout: of 6 min", UnitProject, "[Fact] public void F() => SlateWindows.Tests.StaThread.Run(() => { }, timeout: TimeSpan.FromMinutes(6));", "5b" },
        { "a Run<T> budget of 6 min", UnitProject, "[Fact] public void F() => Assert.Equal(1, SlateWindows.Tests.StaThread.Run<int>(() => 1, TimeSpan.FromMinutes(6)));", "5b" },
    };

    /// <summary>The hang-limit reading on planted workflows: main's limits
    /// read clean, and each way a limit can be too short or a step can go
    /// missing is named.</summary>
    [Theory]
    [MemberData(nameof(PlantedHangLimits))]
    public void TheHangLimitsComeFromTheWorkflow(string form, string change, string expected)
    {
        Dictionary<string, List<(string Job, string Step, string? Limit)>> workflows = new(StringComparer.Ordinal)
        {
            ["windows.yml"] =
            [
                ("windows", "Test", "10m"),
                ("windows-model-shard", "Test (the Connections model)", "70m"),
                ("flaui", "Shell accessibility gate (FlaUI + axe-windows)", "5m"),
            ],
            ["nightly.yml"] = [("windows-full-stress", "Run expanded Windows stress families", "10m")],
            ["windows-ci-pilot.yml"] =
            [
                ("build-app", "App tests", "10m"),
                ("model-shard", "Execute all three model facts over this complete global-ordinal partition",
                    "${{ (inputs.runner || 'hosted') == 'hosted' && '70m' || '45m' }}"),
                ("shell", "Complete shell accessibility gate with real UIA and axe-windows", "5m"),
            ],
        };
        void Set(string file, string job, string? limit, string? step = null)
        {
            List<(string Job, string Step, string? Limit)> jobs = workflows[file];
            int at = jobs.FindIndex(entry => entry.Job == job);
            jobs[at] = (job, step ?? jobs[at].Step, limit);
        }
        (string File, string Job)? doubled = null;
        switch (change)
        {
            case "none":
                break;
            case "unit 7m":
                Set("windows.yml", "windows", "7m");
                break;
            case "unit 8m":
                Set("windows.yml", "windows", "8m");
                break;
            case "nightly 7m":
                Set("nightly.yml", "windows-full-stress", "7m");
                break;
            case "gate 4m":
                Set("windows.yml", "flaui", "4m");
                break;
            case "pilot 7m":
                Set("windows-ci-pilot.yml", "model-shard", "${{ (inputs.runner || 'hosted') == 'hosted' && '70m' || '7m' }}");
                break;
            case "no job":
                workflows["windows-ci-pilot.yml"].RemoveAll(entry => entry.Job == "model-shard");
                break;
            case "no step":
                Set("windows.yml", "windows", "10m", "Test the app");
                break;
            case "no option":
                Set("nightly.yml", "windows-full-stress", null);
                break;
            case "two steps":
                doubled = ("windows.yml", "windows");
                break;
            default:
                throw new ArgumentException($"no such change: {change}", nameof(change));
        }
        string Text(string file) => "jobs:\n" + string.Concat(workflows[file].Select(entry =>
            $"  {entry.Job}:\n    runs-on: windows-latest\n    steps:\n      - name: Check out\n        run: echo\n"
            + $"      - name: {entry.Step}\n        run: >-\n          dotnet test x.dll\n"
            + (entry.Limit is null ? string.Empty : $"          --blame-hang-timeout {entry.Limit} --blame-hang-dump-type mini\n")
            + (doubled == (file, entry.Job) ? $"      - name: {entry.Step}\n        run: echo\n" : string.Empty)));
        IReadOnlyList<string> faults = HangLimitFaults(
            HangLimitSteps.Select(step => (step.Project, step.Workflow, Text(step.Workflow), step.Job, step.Step)),
            Parks.Bound,
            GateParkBound);
        string said = string.Join("\n", faults);
        if (expected == "clean")
        {
            Assert.True(faults.Count == 0, $"{form}: expected clean, the reading said:\n{said}");
            return;
        }
        Assert.True(faults.Count > 0, $"{form}: expected a fault naming {expected}, the reading said nothing");
        foreach (string named in expected.Split('|'))
        {
            Assert.True(said.Contains(named, StringComparison.Ordinal), $"{form}: the fault does not name {named}:\n{said}");
        }
    }

    public static TheoryData<string, string, string> PlantedHangLimits() => new()
    {
        { "main's seven limits", "none", "clean" },
        { "the unit step at 7m", "unit 7m", "Parks.Bound|windows.yml|'windows'|'Test'" },
        { "the unit step at 8m, at the limit", "unit 8m", "clean" },
        { "the nightly step at 7m", "nightly 7m", "Parks.Bound|nightly.yml|'windows-full-stress'|'Run expanded Windows stress families'" },
        { "the gate step at 4m", "gate 4m", "GateParkBound|windows.yml|'flaui'" },
        { "the pilot's expression with '7m'", "pilot 7m", "Parks.Bound|windows-ci-pilot.yml|'model-shard'" },
        { "a workflow without the model shard's job", "no job", "windows-ci-pilot.yml|'model-shard'" },
        { "a job without the step", "no step", "windows.yml|'windows'|'Test'" },
        { "a step without --blame-hang-timeout", "no option", "nightly.yml|'windows-full-stress'|--blame-hang-timeout" },
        { "two steps that share a name", "two steps", "windows.yml|'windows'|has 2 steps named 'Test'" },
    };
}
