// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SlateWindows.Tests;

/// <summary>
/// ONE compilation over the shell's own sources for the censuses that must
/// BIND rather than read spellings (W6-2 PR B's post-implementation passes,
/// IPB-4, IPB-8, IPB-9): the shell's trees, the SDK's implicit global
/// usings, and the test project's recorded compile references — the
/// framework, WPF, the packages, the binding — everything but the shell's
/// own assembly, whose types the sources declare. The references come from
/// the build (#1600), so every census binds the same types whatever ran
/// before it. The SDK's global usings and the XAML-generated partials come
/// from the shell's build in the configuration these tests were built in
/// (obj/Release or obj/Debug), never from a <c>_wpftmp</c> copy; with no
/// generated usings file the compilation fails with the instruction to
/// build the shell first. Built once per test process.
/// </summary>
internal static class ShellCompilation
{
    private static readonly Lazy<(IReadOnlyList<(string Relative, CSharpSource Source)> Sources, CSharpCompilation Compilation)> Built = new(Build);

    internal static IReadOnlyList<(string Relative, CSharpSource Source)> Sources => Built.Value.Sources;

    internal static CSharpCompilation Compilation => Built.Value.Compilation;

    internal static SemanticModel ModelFor(CSharpSource source) =>
        ModelOf(Compilation, source.Root.SyntaxTree);

    /// <summary><paramref name="tree"/>'s one model in
    /// <paramref name="compilation"/>. <c>GetSemanticModel</c> returns a new
    /// model on each call, and a model keeps what it has bound to itself, so a
    /// census that asks for its own binds the whole shell again. The models of
    /// a compilation a row planted go when that compilation does.</summary>
    internal static SemanticModel ModelOf(Compilation compilation, SyntaxTree tree) =>
        Models.GetValue(compilation, static _ => new()).GetOrAdd(tree, static (key, from) => from.GetSemanticModel(key), compilation);

    /// <summary>Whether <paramref name="expression"/> can bind to a member
    /// named <paramref name="name"/>, read from its spelling alone: a call, a
    /// method group or an access spells its member's own name last. True also
    /// for a shape with no name to read, which only binding can answer. A
    /// census that looks for one member asks this first, and binds what is
    /// left.</summary>
    internal static bool CanName(ExpressionSyntax expression, string name) => expression switch
    {
        SimpleNameSyntax simple => simple.Identifier.ValueText == name,
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText == name,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText == name,
        InvocationExpressionSyntax call => CanName(call.Expression, name),
        _ => true,
    };

    private static readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<SyntaxTree, SemanticModel>> Models = new();

    /// <summary>The recorded references minus the shell's own assembly, whose
    /// types the sources declare. Exactly one <c>SlateWindows.dll</c> must be
    /// among them: a list without it is not the test project's.</summary>
    internal static string[] SelectReferences(IReadOnlyList<string> recorded)
    {
        string[] shell = recorded.Where(IsShellAssembly).ToArray();
        Assert.True(shell.Length == 1,
            "The shell compilation expects exactly one SlateWindows.dll among the test project's recorded "
            + $"references (evidence-compilation/SlateWindows.Tests/references.txt), and found {shell.Length}. "
            + "Build SlateWindows.Tests.csproj in the active configuration to regenerate the list.");
        return recorded.Where(path => !IsShellAssembly(path)).ToArray();
    }

    private static bool IsShellAssembly(string path) =>
        string.Equals(Path.GetFileName(path), "SlateWindows.dll", StringComparison.OrdinalIgnoreCase);

    private static (IReadOnlyList<(string Relative, CSharpSource Source)>, CSharpCompilation) Build()
    {
        string shellRoot = SourceText.ShellSourceRoot();
        var sources = new List<(string Relative, CSharpSource Source)>();
        foreach (string file in Directory.EnumerateFiles(shellRoot, "*.cs", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(shellRoot, file).Replace('\\', '/');
            if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal))
            {
                continue;
            }
            sources.Add((relative, CSharpSource.LoadPath(file)));
        }
        // Parsed with the sources' own options so the trees agree on a
        // language version.
        var parseOptions = (CSharpParseOptions)sources[0].Source.Root.SyntaxTree.Options;
        // The sources the shell's build generated, in the configuration these
        // tests were built in, as ShellPromptOwnerCensus reads them: the
        // SDK's implicit global usings (SlateWindows.GlobalUsings.g.cs), the
        // shell's own and no others, and the XAML-generated partials (the
        // x:Name fields, InitializeComponent), so a call through an x:Name
        // field BINDS instead of failing closed (codex post-implementation
        // pass 3, IPB-17). Plan 47 CB-15a (#1890): a census tree of global
        // usings once added System.IO and System.Net.Http, which the app does
        // not have, and made Path ambiguous with WPF's in three shell
        // sources. The _wpftmp copies the markup compile leaves behind are
        // never read, nor another configuration's build: a stale copy would
        // bind names the shell no longer has.
        string configuration = AppContext.BaseDirectory.Contains(
            $"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? "Debug"
            : "Release";
        string objRoot = Path.Combine(shellRoot, "obj", configuration);
        string globalUsings = (Directory.Exists(objRoot)
                ? Directory.EnumerateFiles(objRoot, "SlateWindows.GlobalUsings.g.cs", SearchOption.AllDirectories)
                : Enumerable.Empty<string>())
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"No SlateWindows.GlobalUsings.g.cs under {objRoot}: the shell's generated global usings come from "
                + $"its build. Build the shell in {configuration} (SlateWindows.csproj, or SlateWindows.Tests.csproj, "
                + "which builds it) first.");
        IEnumerable<SyntaxTree> generatedTrees = Directory
            .EnumerateFiles(Path.GetDirectoryName(globalUsings)!, "*.g.cs", SearchOption.AllDirectories)
            .Where(path => !Path.GetFileName(path).Contains("_wpftmp", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), parseOptions, path: path));
        // #1600: the test project's compile references as its build recorded
        // them, never the assemblies this process happens to have loaded.
        // Which census builds the compilation first depends on the test
        // order, and xunit v3 orders differently by runner pool: built from
        // the loaded assemblies, an early first build bound no WPF or
        // System.ObjectModel types for every census after it.
        MetadataReference[] references = SelectReferences(TestEvidenceCompilation.RecordedReferences())
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();
        var compilation = CSharpCompilation.Create(
            "shell-census",
            sources.Select(s => s.Source.Root.SyntaxTree).Concat(generatedTrees),
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                allowUnsafe: true));
        return (sources, compilation);
    }
}
