// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// #1275 (contract 28 I11, #1298): a message box never enters WPF's
// thread-modal state; the palette's seal sees it only because it disables
// its OWNER, the shell. CI's Windows session is non-interactive, so no fact
// there can raise a native box, and the rule that makes each box the
// shell's is pinned here — on Roslyn's semantic model of the shell's source,
// not on text:
//   * no message box in the shell is ownerless;
//   * every owned box, raised directly or through a display seam (the close
//     prompt's or the Bases delete box's), is owned by `this` typed
//     MainWindow or, inside a named owner-taking helper, by that helper's
//     own (non-nullable) owner parameter;
//   * every call of every such helper hands it the shell (`this`,
//     MainWindow);
//   * every display seam is called at least once.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SlateWindows.Tests.Censuses;

[Trait("census", "shell-prompt-owner")]
public sealed class ShellPromptOwnerCensus
{
    /// <summary>The display seams, each standing where its message box does:
    /// the close prompt's (MainWindow.ShowUnsavedClosePrompt) and the Bases
    /// delete box's (MainWindow.ShowBasesDeletePrompt, #2233).</summary>
    private static readonly string[] DisplaySeams = ["ShowUnsavedClosePrompt", "ShowBasesDeletePrompt"];

    /// <summary>The helpers that raise a box for an owner they are handed,
    /// by containing type and name. Each owner parameter is non-nullable
    /// and every call hands it the shell.</summary>
    private static readonly (string Type, string Method)[] OwnerTakingHelpers =
    [
        ("WorkspaceViewModel", "ShowHistoryAlert"),
        ("WorkspaceViewModel", "AskBasesExportScope"),
    ];

    /// <summary>#2233: the boxes that ask a choice with a default other than the one their
    /// buttons require, each with why. An exception names one box: the method that raises it,
    /// its buttons and the default it is given (null for none). A second box of that shape in
    /// that method is not excepted.</summary>
    private static readonly Dictionary<ExceptedBox, string> DefaultExceptions = new()
    {
        [new("WorkspaceViewModel", "AskBasesExportScope", System.Windows.MessageBoxButton.YesNoCancel, null)] =
            "with Cancel first, a deliberate Enter that exports today would cancel, which removes something a reader does "
            + "now, for a box that deletes nothing",
    };

    private static readonly CSharpParseOptions Options = new(LanguageVersion.Preview);

    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        string own = typeof(MainWindow).Assembly.Location;
        string tests = typeof(ShellPromptOwnerCensus).Assembly.Location;
        return
        [
            .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Concat(Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
                .Where(path => !string.Equals(path, own, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(path, tests, StringComparison.OrdinalIgnoreCase)
                    && IsManaged(path))
                .DistinctBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)),
        ];
    });

    [Fact]
    public void EveryMessageBoxTheShellRaisesIsOwnedByTheShell()
    {
        CSharpCompilation shell = TheShell();
        (List<string> offenders, int boxes, Dictionary<string, int> helperCalls) = Offenders(shell);
        Assert.True(boxes >= 10, $"the census found {boxes} message boxes — the semantic model is broken");
        Assert.True(
            offenders.Count == 0,
            "message boxes the shell raises without the shell as owner (a box disables only its owner, so the "
            + "palette's seal would not see it — contract 28 I11):\n  " + string.Join("\n  ", offenders));
        foreach ((string type, string method) in OwnerTakingHelpers)
        {
            Assert.True(
                helperCalls.GetValueOrDefault($"{type}.{method}") > 0,
                $"the shell no longer calls {type}.{method} — drop it from OwnerTakingHelpers");
        }

        // #2233: a box raised past its display seam is still owned by the shell, so the owner
        // check passes it, and a hosted fact that replaces the seam then waits on a native box.
        foreach (string seam in DisplaySeams)
        {
            Assert.True(
                helperCalls.GetValueOrDefault(seam) > 0,
                $"the shell never calls {seam}, so its box is raised past it: call it, or drop it from DisplaySeams");
        }
    }

    /// <summary>#2233: a box that asks a choice gives as its default the answer that changes
    /// nothing, so an Enter that reaches it, a held one's repeat among them, keeps what the box
    /// would change: No for YesNo, and Cancel for YesNoCancel and OKCancel. In the shell's
    /// YesNoCancel boxes No discards, so No is not enough there. Raised directly or through a
    /// display seam. A box given no default, or a default that is not one of its buttons, has
    /// its first button, Yes or OK, as its default. A box with OK alone asks nothing. Each
    /// exception names its reason and is still raised.</summary>
    [Fact]
    public void EveryChoiceTheShellAsksDefaultsToTheAnswerThatChangesNothing()
    {
        (List<string> offenders, int choices, HashSet<ExceptedBox> excepted) = ChoiceDefaults(TheShell());

        Assert.True(choices >= 10, $"the census found {choices} boxes that ask a choice, so the semantic model is broken");
        Assert.True(
            offenders.Count == 0,
            "boxes that ask a choice with a default other than the answer that changes nothing, so an Enter that "
            + "reaches them answers Yes, OK or No:\n  " + string.Join("\n  ", offenders));
        foreach (ExceptedBox exception in DefaultExceptions.Keys)
        {
            Assert.True(
                excepted.Contains(exception),
                $"{exception.Type}.{exception.Method} no longer raises its {exception.Buttons} box given "
                + $"{exception.Default?.ToString() ?? "no default"}: drop it from DefaultExceptions");
        }
    }

    /// <summary>The default rule on planted sources. Rejected: no default (Yes first), Yes or
    /// OK given, a default the box's buttons do not hold (YesNo given Cancel, OKCancel given
    /// No), No on a YesNoCancel box, None given through a display seam, and buttons the census
    /// cannot read. Passed: No on YesNo, Cancel on YesNoCancel and OKCancel, and a box that asks
    /// nothing.</summary>
    [Theory]
    [InlineData("partial class MainWindow { void M() { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.YesNo, MessageBoxImage.Warning); } }", 1)]
    [InlineData("partial class MainWindow { void M() { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes); } }", 1)]
    [InlineData("partial class MainWindow { void M() { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.OK); } }", 1)]
    [InlineData("partial class MainWindow { void M() { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Cancel); } }", 1)]
    [InlineData("partial class MainWindow { void M() { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.No); } }", 1)]
    [InlineData("partial class MainWindow { void M() { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.No); } }", 1)]
    [InlineData("partial class MainWindow { void M(MessageBoxButton buttons) { MessageBox.Show(this, \"t\", \"c\", buttons, MessageBoxImage.Warning, MessageBoxResult.No); } }", 1)]
    [InlineData("partial class MainWindow { System.Func<Window, string, string, MessageBoxButton, MessageBoxImage, MessageBoxResult, MessageBoxResult> ShowBasesDeletePrompt { get; set; } = MessageBox.Show; void M() { ShowBasesDeletePrompt(this, \"t\", \"c\", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes); } }", 1)]
    [InlineData("partial class MainWindow { System.Func<Window, string, string, MessageBoxButton, MessageBoxImage, MessageBoxResult, MessageBoxResult> ShowBasesDeletePrompt { get; set; } = MessageBox.Show; void M() { ShowBasesDeletePrompt(this, \"t\", \"c\", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.None); } }", 1)]
    [InlineData("partial class MainWindow { void M() { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No); } }", 0)]
    [InlineData("partial class MainWindow { void M() { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel); } }", 0)]
    [InlineData("partial class MainWindow { void M() { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel); } }", 0)]
    [InlineData("partial class MainWindow { void M() { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.OK, MessageBoxImage.Warning); MessageBox.Show(this, \"t\"); } }", 0)]
    [InlineData("partial class MainWindow { System.Func<Window, string, string, MessageBoxButton, MessageBoxImage, MessageBoxResult, MessageBoxResult> ShowBasesDeletePrompt { get; set; } = MessageBox.Show; void M() { ShowBasesDeletePrompt(this, \"t\", \"c\", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No); } }", 0)]
    public void TheDefaultRuleRequiresTheAnswerThatChangesNothing(string planted, int expected) =>
        Assert.Equal(expected, ChoiceDefaults(Planted(nullableOwner: false, planted)).Offenders.Count);

    /// <summary>The export scope's exception covers its one box: that box alone passes, and a
    /// second box in the same method, of the same shape or another, is rejected. So is the box
    /// given Yes, or given a default that is not a constant, which would read as none.</summary>
    [Theory]
    [InlineData("partial class WorkspaceViewModel { static void AskBasesExportScope(Window owner) { MessageBox.Show(owner, \"t\", \"c\", MessageBoxButton.YesNoCancel, MessageBoxImage.Question); } }", 0)]
    [InlineData("partial class WorkspaceViewModel { static void AskBasesExportScope(Window owner) { MessageBox.Show(owner, \"t\", \"c\", MessageBoxButton.YesNoCancel, MessageBoxImage.Question); MessageBox.Show(owner, \"t\", \"c\", MessageBoxButton.YesNoCancel, MessageBoxImage.Question); } }", 1)]
    [InlineData("partial class WorkspaceViewModel { static void AskBasesExportScope(Window owner) { MessageBox.Show(owner, \"t\", \"c\", MessageBoxButton.YesNoCancel, MessageBoxImage.Question); MessageBox.Show(owner, \"t\", \"c\", MessageBoxButton.YesNo, MessageBoxImage.Question); } }", 1)]
    [InlineData("partial class WorkspaceViewModel { static void AskBasesExportScope(Window owner) { MessageBox.Show(owner, \"t\", \"c\", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes); } }", 1)]
    [InlineData("partial class WorkspaceViewModel { static void AskBasesExportScope(Window owner, MessageBoxResult given) { MessageBox.Show(owner, \"t\", \"c\", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, given); } }", 1)]
    public void TheExportScopesExceptionCoversItsOneBox(string planted, int expected) =>
        Assert.Equal(expected, ChoiceDefaults(Planted(nullableOwner: false, planted)).Offenders.Count);

    /// <summary>#2233: a box given a default that is not a constant is rejected as such, not as a
    /// box given no default.</summary>
    [Fact]
    public void ADefaultThatIsNotAConstantIsRejectedAsOne()
    {
        string offender = Assert.Single(ChoiceDefaults(Planted(
            nullableOwner: false,
            "partial class MainWindow { void M(MessageBoxResult given) { MessageBox.Show(this, \"t\", \"c\", MessageBoxButton.YesNo, MessageBoxImage.Warning, given); } }")).Offenders);
        Assert.Contains("not a constant", offender, StringComparison.Ordinal);
    }

    /// <summary>The detector on planted sources: an ownerless box; a helper
    /// that is not named, called with null; a named helper handed null, or
    /// a window that is not the shell; a box whose owner is merely NAMED
    /// "owner"; an ownerless box taken as a method group (#1308); a property
    /// that is no display seam holding the box as a method group (#2233); and
    /// the shipped shapes, the Bases delete box's seam called with the shell
    /// among them, which pass.</summary>
    [Theory]
    [InlineData("class Other { void M() { MessageBox.Show(\"text\"); } }", 1)]
    [InlineData("class Other { static void Warn(Window? owner) { if (owner is null) { MessageBox.Show(\"t\"); return; } MessageBox.Show(owner, \"t\"); } void M() { Warn(null); } }", 2)]
    [InlineData("class Other { void M() { WorkspaceViewModel.ShowHistoryAlert(null!, \"t\", \"m\"); } }", 1)]
    [InlineData("class Other { void M(Window owner) { MessageBox.Show(owner, \"t\"); } }", 1)]
    [InlineData("partial class MainWindow { void M() { WorkspaceViewModel.ShowHistoryAlert(this, \"t\", \"m\"); MessageBox.Show(this, \"t\"); } }", 0)]
    [InlineData("partial class MainWindow { void M() { WorkspaceViewModel.ShowHistoryAlert(new MainWindow(), \"t\", \"m\"); } }", 1)]
    [InlineData("class Other { void M() { System.Func<string, MessageBoxResult> prompt = MessageBox.Show; prompt(\"x\"); } }", 1)]
    [InlineData("partial class MainWindow { System.Func<Window, string, MessageBoxResult> ShowBasesDeletePrompt { get; set; } = MessageBox.Show; void M() { ShowBasesDeletePrompt(this, \"t\"); } }", 0)]
    [InlineData("partial class MainWindow { System.Func<Window, string, MessageBoxResult> ShowOtherPrompt { get; set; } = MessageBox.Show; }", 1)]
    public void TheDetectorRejectsEveryPromptTheShellDoesNotOwn(string planted, int expected) =>
        Assert.Equal(expected, Offenders(Planted(nullableOwner: false, planted)).Offenders.Count);

    /// <summary>#2233: a display seam handed a window that is not the shell is rejected for its
    /// owner, at the call, while the seam's own method group stays admitted.</summary>
    [Fact]
    public void ADisplaySeamHandedAnotherWindowIsRejectedForItsOwner()
    {
        string offender = Assert.Single(Offenders(Planted(
            nullableOwner: false,
            "partial class MainWindow { System.Func<Window, string, MessageBoxResult> ShowBasesDeletePrompt { get; set; } = MessageBox.Show; void M() { ShowBasesDeletePrompt(new MainWindow(), \"t\"); } }")).Offenders);
        Assert.Contains("ShowBasesDeletePrompt's owner is not the shell", offender, StringComparison.Ordinal);
    }

    /// <summary>A named helper whose owner could be null is itself rejected:
    /// its box would be ownerless the day a caller passed null.</summary>
    [Fact]
    public void ANamedHelperWhoseOwnerCanBeNullIsRejected() =>
        Assert.Single(
            Offenders(Planted(nullableOwner: true, "partial class MainWindow { void M() { WorkspaceViewModel.ShowHistoryAlert(this, \"t\", \"m\"); } }")).Offenders,
            offender => offender.Contains("nullable", StringComparison.Ordinal));

    private static CSharpCompilation Planted(bool nullableOwner, string planted)
    {
        string stubs = $$"""
            using System.Windows;
            partial class MainWindow : Window { }
            partial class WorkspaceViewModel
            {
                internal static void ShowHistoryAlert(Window{{(nullableOwner ? "?" : string.Empty)}} owner, string title, string message) =>
                    _ = MessageBox.Show(owner!, message, title);
            }
            """;
        CSharpCompilation compilation = Compile(
        [
            CSharpSyntaxTree.ParseText(stubs, Options, "Stubs.cs"),
            CSharpSyntaxTree.ParseText("using System.Windows;\n" + planted, Options, "Planted.cs"),
        ]);
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        return compilation;
    }

    /// <summary>The shell's sources and those its build generates, compiled.</summary>
    private static CSharpCompilation TheShell()
    {
        CSharpCompilation shell = Compile(
            Directory.EnumerateFiles(SourceText.ShellSourceRoot(), "*.cs", SearchOption.AllDirectories)
                .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                    && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                .Concat(GeneratedShellSources())
                .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), Options, path)));

        // The model must be whole: an invocation that failed to bind would
        // be skipped silently (a delegate seam with no Func in scope is "not
        // invocable", and escaped this census once).
        Diagnostic[] errors = [.. shell.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        Assert.True(
            errors.Length == 0,
            $"the shell's semantic model has {errors.Length} error(s), so the census cannot see every call:\n  "
            + string.Join("\n  ", errors.Take(10).Select(error => error.ToString())));
        return shell;
    }

    /// <summary>#2233: one box an exception names: the method that raises it, its buttons, and
    /// the default it is given, null for none.</summary>
    private sealed record ExceptedBox(
        string Type, string Method, System.Windows.MessageBoxButton Buttons, System.Windows.MessageBoxResult? Default);

    /// <summary>#2233: the default a box's buttons require, the answer that changes nothing, or
    /// null for buttons this rule does not know.</summary>
    private static System.Windows.MessageBoxResult? RequiredDefault(int buttons) => buttons switch
    {
        (int)System.Windows.MessageBoxButton.YesNo => System.Windows.MessageBoxResult.No,
        (int)System.Windows.MessageBoxButton.YesNoCancel => System.Windows.MessageBoxResult.Cancel,
        (int)System.Windows.MessageBoxButton.OKCancel => System.Windows.MessageBoxResult.Cancel,
        _ => null,
    };

    /// <summary>#2233: every box that asks a choice, raised directly or through a display seam.
    /// Answers those whose default is not the one their buttons require and that no exception
    /// names, how many boxes ask a choice, and the exceptions met. An exception covers one box:
    /// a second box it would match is an offender. A default that is not a constant is an
    /// offender before any exception is read.</summary>
    private static (List<string> Offenders, int Choices, HashSet<ExceptedBox> Excepted) ChoiceDefaults(CSharpCompilation compilation)
    {
        var offenders = new List<string>();
        var excepted = new HashSet<ExceptedBox>();
        int choices = 0;
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (InvocationExpressionSyntax invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (model.GetOperation(invocation) is not IInvocationOperation call || !IsABox(model, invocation, call))
                {
                    continue;
                }

                // A box with no buttons named shows OK alone, which asks nothing.
                IArgumentOperation? buttons = call.Arguments.FirstOrDefault(argument => argument.Parameter?.Type.Name == "MessageBoxButton");
                if (buttons is null)
                {
                    continue;
                }

                string where = Where(tree, invocation);
                if (buttons.Value.ConstantValue is not { HasValue: true, Value: int shown })
                {
                    offenders.Add($"{where} a box whose buttons the census cannot read");
                    continue;
                }

                if (shown == (int)System.Windows.MessageBoxButton.OK)
                {
                    continue;
                }

                choices++;
                if (RequiredDefault(shown) is not { } required)
                {
                    offenders.Add($"{where} a box whose buttons, {(System.Windows.MessageBoxButton)shown}, the rule has no default for");
                    continue;
                }

                // A default given that is not a constant is an offender before any exception is
                // read: read as no default, it would match an exception for a box given none.
                IArgumentOperation? fallback = call.Arguments.FirstOrDefault(argument => argument.Parameter?.Type.Name == "MessageBoxResult");
                if (fallback is not null && fallback.Value.ConstantValue is not { HasValue: true, Value: int })
                {
                    offenders.Add($"{where} a {(System.Windows.MessageBoxButton)shown} box given a default that is not a constant, which the census cannot read");
                    continue;
                }

                System.Windows.MessageBoxResult? given = fallback?.Value.ConstantValue is { HasValue: true, Value: int value }
                    ? (System.Windows.MessageBoxResult)value
                    : null;
                if (given == required)
                {
                    continue;
                }

                if (invocation.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } declaration
                    && model.GetDeclaredSymbol(declaration) is IMethodSymbol method
                    && DefaultExceptions.Keys.FirstOrDefault(exception => exception.Type == method.ContainingType?.Name
                        && exception.Method == method.Name
                        && (int)exception.Buttons == shown
                        && exception.Default == given) is { } named)
                {
                    if (excepted.Add(named))
                    {
                        continue;
                    }

                    offenders.Add($"{where} a second box in {named.Type}.{named.Method}: its exception covers one box");
                    continue;
                }

                offenders.Add(given is { } result
                    ? $"{where} a {(System.Windows.MessageBoxButton)shown} box given {result} as its default, not {required}"
                    : $"{where} a {(System.Windows.MessageBoxButton)shown} box given no default, so its first button is the default");
            }
        }

        return (offenders, choices, excepted);
    }

    /// <summary>A call of <c>System.Windows.MessageBox.Show</c>, or of a display seam.</summary>
    private static bool IsABox(SemanticModel model, InvocationExpressionSyntax invocation, IInvocationOperation call) =>
        (call.TargetMethod is { Name: "Show", ContainingType.Name: "MessageBox" } show
            && show.ContainingNamespace.ToDisplayString() == "System.Windows")
        || (model.GetSymbolInfo(invocation.Expression).Symbol is IPropertySymbol seam && DisplaySeams.Contains(seam.Name));

    /// <summary>The sources the build generates for the shell — its implicit
    /// global usings and its XAML partials (InitializeComponent, named
    /// elements) — from the build configuration these tests were built in,
    /// so the model sees what the compiler saw.</summary>
    private static IEnumerable<string> GeneratedShellSources()
    {
        string configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? "Debug"
            : "Release";
        string root = Path.Combine(SourceText.ShellSourceRoot(), "obj", configuration);
        string globals = Directory.EnumerateFiles(root, "SlateWindows.GlobalUsings.g.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains("wpftmp", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault()
            ?? throw new InvalidOperationException($"no generated global usings under {root} — build the shell first");
        return Directory.EnumerateFiles(Path.GetDirectoryName(globals)!, "*.g.cs", SearchOption.AllDirectories);
    }

    private static CSharpCompilation Compile(IEnumerable<SyntaxTree> trees) =>
        CSharpCompilation.Create(
            "prompt-owner-census",
            trees,
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static (List<string> Offenders, int Boxes, Dictionary<string, int> HelperCalls) Offenders(CSharpCompilation compilation)
    {
        var offenders = new List<string>();
        var helperCalls = new Dictionary<string, int>(StringComparer.Ordinal);
        int boxes = 0;
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            SyntaxNode root = tree.GetRoot();
            foreach (MethodDeclarationSyntax declaration in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(declaration) is IMethodSymbol declared
                    && NamedHelper(declared) is { } named
                    && declared.Parameters.FirstOrDefault() is { } owner
                    && (owner.Type.Name != "Window" || owner.NullableAnnotation == NullableAnnotation.Annotated))
                {
                    offenders.Add($"{Where(tree, declaration)} {named}'s owner is nullable or not a window");
                }
            }

            foreach (InvocationExpressionSyntax invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                string where = Where(tree, invocation);
                SymbolInfo info = model.GetSymbolInfo(invocation);
                ISymbol? callee = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
                ISymbol? target = model.GetSymbolInfo(invocation.Expression).Symbol;
                SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;

                if (callee is IMethodSymbol { Name: "Show", ContainingType.Name: "MessageBox" } box
                    && box.ContainingNamespace.ToDisplayString() == "System.Windows")
                {
                    boxes++;
                    bool takesAnOwner = box.Parameters.Length > 0 && box.Parameters[0].Type.Name == "Window";
                    if (!takesAnOwner)
                    {
                        offenders.Add($"{where} MessageBox.Show without an owner");
                    }
                    else if (!IsTheShell(model, arguments[0].Expression)
                        && !IsTheHelpersOwner(model, invocation, arguments[0].Expression))
                    {
                        offenders.Add($"{where} MessageBox.Show's owner is not the shell");
                    }

                    continue;
                }

                if (target is IPropertySymbol seamProperty && DisplaySeams.Contains(seamProperty.Name))
                {
                    boxes++;
                    helperCalls[seamProperty.Name] = helperCalls.GetValueOrDefault(seamProperty.Name) + 1;
                    if (arguments.Count == 0 || !IsTheShell(model, arguments[0].Expression))
                    {
                        offenders.Add($"{where} {seamProperty.Name}'s owner is not the shell");
                    }

                    continue;
                }

                if (callee is IMethodSymbol method && NamedHelper(method) is { } helper)
                {
                    helperCalls[helper] = helperCalls.GetValueOrDefault(helper) + 1;
                    if (arguments.Count == 0 || !IsTheShell(model, arguments[0].Expression))
                    {
                        offenders.Add($"{where} {helper} is not handed the shell");
                    }
                }
            }

            // WB-15 (#1308): a box or helper taken as a METHOD GROUP is
            // called through its delegate's Invoke, which the pass above
            // never sees. Only a display seam may hold one, as its initial
            // value: the owner-taking overload, its owner checked where the
            // seam is called.
            foreach (ExpressionSyntax group in root.DescendantNodes()
                .OfType<ExpressionSyntax>()
                .Where(expression => expression is IdentifierNameSyntax or MemberAccessExpressionSyntax
                    && !(expression.Parent is InvocationExpressionSyntax call && call.Expression == expression)
                    && !(expression.Parent is MemberAccessExpressionSyntax outer && outer.Name == expression)))
            {
                if (model.GetOperation(group) is not IMethodReferenceOperation { Method: { } referenced })
                {
                    continue;
                }

                bool box = referenced is { Name: "Show", ContainingType.Name: "MessageBox" }
                    && referenced.ContainingNamespace.ToDisplayString() == "System.Windows";
                string? helper = NamedHelper(referenced);
                if (!box && helper is null)
                {
                    continue;
                }

                if (box)
                {
                    boxes++;
                }

                bool theSeam = box
                    && referenced.Parameters.FirstOrDefault()?.Type.Name == "Window"
                    && group.Ancestors().OfType<PropertyDeclarationSyntax>().FirstOrDefault() is { } seam
                    && DisplaySeams.Contains(seam.Identifier.ValueText)
                    && seam.Initializer?.Value == group;
                if (!theSeam)
                {
                    offenders.Add($"{Where(tree, group)} {(box ? "MessageBox.Show" : helper)} taken as a method group — its "
                        + "delegate's call hides the owner from this census");
                }
            }
        }

        return (offenders, boxes, helperCalls);
    }

    private static string Where(SyntaxTree tree, SyntaxNode node) =>
        $"{Path.GetFileName(tree.FilePath)}:{node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";

    /// <summary><c>this</c>, typed MainWindow.</summary>
    private static bool IsTheShell(SemanticModel model, ExpressionSyntax argument) =>
        argument is ThisExpressionSyntax && model.GetTypeInfo(argument).Type?.Name == "MainWindow";

    /// <summary>Inside a named owner-taking helper, that helper's own owner
    /// parameter (optionally null-forgiven).</summary>
    private static bool IsTheHelpersOwner(SemanticModel model, SyntaxNode invocation, ExpressionSyntax argument)
    {
        ExpressionSyntax owner = argument is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } forgiven
            ? forgiven.Operand
            : argument;
        return invocation.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } declaration
            && model.GetDeclaredSymbol(declaration) is IMethodSymbol helper
            && NamedHelper(helper) is not null
            && model.GetSymbolInfo(owner).Symbol is IParameterSymbol parameter
            && SymbolEqualityComparer.Default.Equals(parameter, helper.Parameters.FirstOrDefault());
    }

    private static string? NamedHelper(IMethodSymbol method) =>
        OwnerTakingHelpers.Any(helper => helper.Type == method.ContainingType?.Name && helper.Method == method.Name)
            ? $"{method.ContainingType!.Name}.{method.Name}"
            : null;

    /// <summary>The test output also holds native libraries (the Rust core),
    /// which carry no metadata to reference.</summary>
    private static bool IsManaged(string path)
    {
        try
        {
            _ = System.Reflection.AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }
}
