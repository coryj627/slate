// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit.Sdk;
using Xunit.v3;

namespace SlateWindows.Tests.Censuses;

/// <summary>
/// #2113: no fact runs in a process that may set the desktop's foreground unless it needs the
/// desktop. Measured on the desktop these facts run on locally, whose foreground lock time-out
/// reads 2147483647 ms and so never passes: a process that injected the last input may set the
/// foreground, and with that right every later fact's window comes to the front as soon as the
/// fact gives it the keys; another program coming forward then leaves the keys on nothing.
/// Where the time-out has passed with no input, as it may on an idle CI runner (not measured),
/// any process may set the foreground, and the order takes no right away. So every call that
/// injects input or sets the foreground is made from the collection that runs after every other
/// (<c>DesktopInputCollection</c>, <c>DesktopInputLastOrderer</c>).
/// </summary>
/// <remarks>
/// <para>
/// It reads the unit project's own sources, by syntax, as <see cref="StaThreadCensus"/> does.
/// A native call is found by the declaration that imports it: an <c>extern</c> method with
/// <c>DllImport</c>, or a <c>partial</c> one with <c>LibraryImport</c>, under its entry point
/// when the attribute names one, as a literal, a constant of the project or <c>nameof</c> (a
/// <c>keybd_event</c> imported as <c>KeyboardEvent</c> is found). Every invocation of that
/// method's name is a site. <c>SystemParametersInfo</c> is a site only where it sets the
/// foreground lock time-out (SPI_SETFOREGROUNDLOCKTIMEOUT), by value or by name; reading it is
/// not.
/// </para>
/// <para>
/// A site belongs to the test class xUnit runs it in: the innermost enclosing type that
/// declares a fact or a theory, or else the outermost type, so a nested test class is its own
/// class and a nested helper is its outer class's. That class is in the collection when any of
/// its declarations, a partial one included, carries
/// <c>[Collection(DesktopInputCollection.Name)]</c>. Every class of the collection must make a
/// site: a fact that needs only the shell's real activation (the lead's ruling 2 on #2113)
/// shares a class with one, as <c>EditorPopoverAnotherAppTests</c>' facts do.
/// </para>
/// <para>
/// What it does not see: a method group or a delegate of an import (only invocations are
/// sites); an <c>extern</c> local function; a constant it cannot read as a literal; a helper
/// of a collection class that injects input, called from a class outside the collection
/// (#1955); and the product's own sources, whose one foreground call
/// (<c>ModalPromptNative.SetForegroundWindow</c>) uses the right and grants none. The
/// collection and the orderer are read by reflection, so the census builds, and fails, on a
/// tree that has neither.
/// </para>
/// </remarks>
[Trait("census", "desktop-input")]
public sealed class DesktopInputCensus
{
    /// <summary>The collection's name, as the facts and the orderer read it.</summary>
    private const string CollectionName = "The desktop's input and foreground";

    /// <summary>The native calls that inject input or set the foreground, by entry point
    /// (an <c>A</c> or <c>W</c> suffix is the same call).</summary>
    internal static readonly string[] DesktopCalls =
    [
        "SendInput",
        "keybd_event",
        "mouse_event",
        "InjectTouchInput",
        "InjectSyntheticPointerInput",
        "SetCursorPos",
        "SetForegroundWindow",
        "AllowSetForegroundWindow",
        "LockSetForegroundWindow",
        "BringWindowToTop",
        "SwitchToThisWindow",
        "AttachThreadInput",
    ];

    internal sealed record Site(string File, string Type, int Line, string Call, bool InCollection);

    [Fact]
    public void EveryCallThatTakesTheDesktopRunsLast()
    {
        (string File, CompilationUnitSyntax Root)[] sources = [.. ProjectSources()];
        List<Site> sites = Sites(sources);
        Assert.True(sites.Count > 0, "premise: the unit project injects input somewhere (the real-input facts); a census that finds no site measured nothing.");

        string[] outside = [.. sites.Where(site => !site.InCollection)
            .Select(site => $"{site.File}:{site.Line} ({site.Type}, {site.Call})")];
        Assert.True(
            outside.Length == 0,
            "These inject input or set the desktop's foreground from a class outside DesktopInputCollection. After "
            + "them the test process may set the foreground, and every later fact's window takes it as it takes the "
            + "keys (#2113). Put the class in [Collection(DesktopInputCollection.Name)], which runs last: "
            + string.Join(", ", outside));

        string[] idle = Idle(sources, sites);
        Assert.True(
            idle.Length == 0,
            "These classes are in DesktopInputCollection but take nothing from the desktop; the collection runs "
            + "last and nothing else should wait for it: " + string.Join(", ", idle));
    }

    [Fact]
    public void TheDesktopInputCollectionRunsLast()
    {
        Assembly tests = typeof(DesktopInputCensus).Assembly;
        Type? collection = tests.GetType("SlateWindows.Tests.DesktopInputCollection");
        Assert.True(collection is not null, "SlateWindows.Tests.DesktopInputCollection is not defined, so the facts that take the desktop have no collection to run last in.");
        Assert.Equal(CollectionName, collection.GetField("Name")?.GetRawConstantValue());

        TestCollectionOrdererAttribute? registered = tests.GetCustomAttribute<TestCollectionOrdererAttribute>();
        Assert.True(registered is not null, "The test assembly names no collection orderer, so xUnit's default order runs the desktop's facts wherever it places them.");
        ITestCollectionOrderer orderer = Assert.IsAssignableFrom<ITestCollectionOrderer>(Activator.CreateInstance(registered.OrdererType));

        // Planted: the desktop's collection among three others. Its name and its id both sort
        // first, so the default order does not already put it last.
        const string desktop = "planted-0";
        PlantedCollection[] planted =
        [
            new("The editor's planted collection", "planted-1"),
            new(CollectionName, desktop),
            new("The files' planted collection", "planted-2"),
            new("The graph's planted collection", "planted-3"),
        ];
        string[] byDefault = [.. DefaultTestCollectionOrderer.Instance.OrderTestCollections(planted).Select(item => item.UniqueID)];
        Assert.True(
            byDefault[^1] != desktop,
            $"premise: xUnit's default order already runs the planted desktop collection last ({string.Join(", ", byDefault)}), so the orderer's move would not be measured.");
        string[] ordered = [.. orderer.OrderTestCollections(planted).Select(item => item.UniqueID)];
        Assert.True(ordered.Length == planted.Length, $"the orderer returned {ordered.Length} of {planted.Length} collections");
        Assert.True(
            ordered[^1] == desktop,
            $"the orderer ran the desktop's collection at {Array.IndexOf(ordered, desktop) + 1} of {ordered.Length}, not last: {string.Join(", ", ordered)}");
        Assert.Equal(byDefault.Where(id => id != desktop), ordered[..^1]);

        // A run that selects none of its facts (the census tier, a model shard) keeps the default order.
        PlantedCollection[] without = [.. planted.Where(item => item.UniqueID != desktop)];
        Assert.Equal(
            DefaultTestCollectionOrderer.Instance.OrderTestCollections(without).Select(item => item.UniqueID),
            orderer.OrderTestCollections(without).Select(item => item.UniqueID));
    }

    /// <summary>The rule is a witness: a planted class outside the collection that taps a key
    /// through an import named for something else is a site outside it, and the same class in
    /// the collection is not.</summary>
    [Fact]
    public void ThePlantedTapOutsideTheCollectionIsFound()
    {
        const string body = """
            using System.Runtime.InteropServices;
            namespace Planted;
            ATTRIBUTE
            public sealed class TapsAKey
            {
                public void Tap() => KeyboardEvent(0x11, 0, 0, System.UIntPtr.Zero);

                [DllImport("user32.dll", EntryPoint = "keybd_event")]
                private static extern void KeyboardEvent(byte key, byte scan, uint flags, System.UIntPtr extra);
            }
            """;
        Site outside = Assert.Single(Sites([("Planted.cs", Parse(body.Replace("ATTRIBUTE", string.Empty, StringComparison.Ordinal)))]));
        Assert.False(outside.InCollection, "the planted tap outside the collection was counted as inside it");
        Assert.Equal("keybd_event", outside.Call);

        Site inside = Assert.Single(Sites([("Planted.cs", Parse(body.Replace("ATTRIBUTE", "[Xunit.Collection(DesktopInputCollection.Name)]", StringComparison.Ordinal)))]));
        Assert.True(inside.InCollection, "the planted tap inside the collection was counted as outside it");
    }

    /// <summary>The routes the diff red team on #2113 named (T2 to T4): each planted route is
    /// one site, of the call and on the side of the collection the row says.</summary>
    [Theory]
    [InlineData("a LibraryImport outside the collection")]
    [InlineData("an entry point given by a constant")]
    [InlineData("AttachThreadInput")]
    [InlineData("the foreground lock time-out set")]
    [InlineData("the half of a partial class that does not carry the attribute")]
    [InlineData("a nested test class of a collection class")]
    public void EachPlantedRouteIsOneSiteOnItsSide(string route)
    {
        ((string File, CompilationUnitSyntax Root)[] sources, string call, string type, bool inCollection) = PlantedRoute(route);
        List<Site> sites = Sites(sources);
        Assert.True(sites.Count == 1, $"{route}: the census found {sites.Count} sites ({string.Join(", ", sites)}), not one");
        Site site = sites[0];
        Assert.True(
            site.Call == call && site.Type == type && site.InCollection == inCollection,
            $"{route}: the census read {site.Call} in {site.Type}, {(site.InCollection ? "in" : "outside")} the collection; "
            + $"it is {call} in {type}, {(inCollection ? "in" : "outside")} it");
    }

    /// <summary>The idle rule is a witness (the diff red team's T5): a planted collection class
    /// that makes no call into the desktop is named idle, and a planted one that makes one is
    /// not.</summary>
    [Fact]
    public void APlantedCollectionClassWithNoSiteIsNamedIdle()
    {
        (string File, CompilationUnitSyntax Root)[] sources =
        [
            ("Waits.cs", Parse("""
                namespace Planted;
                [Xunit.Collection(DesktopInputCollection.Name)]
                public sealed class Waits
                {
                    [Xunit.Fact]
                    public void Nothing()
                    {
                    }
                }
                """)),
            ("Moves.cs", Parse("""
                using System.Runtime.InteropServices;
                namespace Planted;
                [Xunit.Collection(DesktopInputCollection.Name)]
                public sealed class Moves
                {
                    [Xunit.Fact]
                    public void Move() => SetCursorPos(1, 1);

                    [DllImport("user32.dll")]
                    private static extern bool SetCursorPos(int x, int y);
                }
                """)),
        ];
        Assert.Equal(["Waits.cs (Waits)"], Idle(sources, Sites(sources)));
    }

    /// <summary>The planted sources of <see cref="EachPlantedRouteIsOneSiteOnItsSide"/>, with the
    /// call, the type and the side the census must read.</summary>
    private static ((string File, CompilationUnitSyntax Root)[] Sources, string Call, string Type, bool InCollection) PlantedRoute(string route)
    {
        const string interop = "using System.Runtime.InteropServices;\nnamespace Planted;\n";
        return route switch
        {
            "a LibraryImport outside the collection" => ([("Presses.cs", Parse(interop + """
                public sealed partial class Presses
                {
                    public void Press() => SendInput(0, System.IntPtr.Zero, 0);

                    [LibraryImport("user32.dll", SetLastError = true)]
                    private static partial uint SendInput(uint count, System.IntPtr inputs, int size);
                }
                """))], "SendInput", "Presses", false),
            "an entry point given by a constant" => ([("Taps.cs", Parse(interop + """
                public sealed class Taps
                {
                    private const string Tap = "keybd_event";

                    public void Press() => Quiet(0x11, 0, 0, System.UIntPtr.Zero);

                    [DllImport("user32.dll", EntryPoint = Tap)]
                    private static extern void Quiet(byte key, byte scan, uint flags, System.UIntPtr extra);
                }
                """))], "keybd_event", "Taps", false),
            "AttachThreadInput" => ([("Joins.cs", Parse(interop + """
                public sealed class Joins
                {
                    public void Join() => AttachThreadInput(1, 2, true);

                    [DllImport("user32.dll")]
                    private static extern bool AttachThreadInput(uint from, uint to, bool attach);
                }
                """))], "AttachThreadInput", "Joins", false),
            "the foreground lock time-out set" => ([("Opens.cs", Parse(interop + """
                public sealed class Opens
                {
                    private const uint SpiSetForegroundLockTimeout = 0x2001;

                    public bool Open() => SystemParametersInfo(SpiSetForegroundLockTimeout, 0, System.IntPtr.Zero, 0);

                    public bool Read() => SystemParametersInfo(0x2000, 0, System.IntPtr.Zero, 0);

                    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
                    private static extern bool SystemParametersInfo(uint action, uint parameter, System.IntPtr value, uint flags);
                }
                """))], "SystemParametersInfo(SPI_SETFOREGROUNDLOCKTIMEOUT)", "Opens", false),
            "the half of a partial class that does not carry the attribute" =>
            ([
                ("Halves.cs", Parse(interop + """
                    [Xunit.Collection(DesktopInputCollection.Name)]
                    public sealed partial class Halves
                    {
                    }
                    """)),
                ("Halves.Move.cs", Parse(interop + """
                    public sealed partial class Halves
                    {
                        public void Move() => SetCursorPos(1, 1);

                        [DllImport("user32.dll")]
                        private static extern bool SetCursorPos(int x, int y);
                    }
                    """)),
            ], "SetCursorPos", "Halves", true),
            "a nested test class of a collection class" => ([("Outer.cs", Parse(interop + """
                [Xunit.Collection(DesktopInputCollection.Name)]
                public sealed class Outer
                {
                    public sealed class Inner
                    {
                        [Xunit.Fact]
                        public void Move() => SetCursorPos(1, 1);
                    }

                    [DllImport("user32.dll")]
                    private static extern bool SetCursorPos(int x, int y);
                }
                """))], "SetCursorPos", "Outer.Inner", false),
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, "no such planted route"),
        };
    }

    /// <summary>The classes of the collection that make no call into the desktop, as
    /// "file (type)".</summary>
    internal static string[] Idle(IReadOnlyCollection<(string File, CompilationUnitSyntax Root)> sources, IReadOnlyCollection<Site> sites) =>
        [.. CollectionTypes(sources)
            .Where(type => !sites.Any(site => site.Type == type.Name))
            .Select(type => $"{type.File} ({type.Name})")];

    internal static List<Site> Sites(IReadOnlyCollection<(string File, CompilationUnitSyntax Root)> sources)
    {
        Dictionary<string, object?> constants = Constants(sources);
        var imports = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((_, CompilationUnitSyntax root) in sources)
        {
            // DllImport declares an extern method; LibraryImport a partial one whose extern its
            // source generator writes.
            foreach (MethodDeclarationSyntax method in root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(method => method.Modifiers.Any(SyntaxKind.ExternKeyword) || method.Modifiers.Any(SyntaxKind.PartialKeyword)))
            {
                AttributeSyntax? import = method.AttributeLists.SelectMany(list => list.Attributes)
                    .FirstOrDefault(attribute => attribute.Name.ToString().Split('.')[^1] is "DllImport" or "DllImportAttribute" or "LibraryImport" or "LibraryImportAttribute");
                if (import is null)
                {
                    continue;
                }

                string entry = import.ArgumentList?.Arguments
                    .FirstOrDefault(argument => argument.NameEquals?.Name.Identifier.ValueText == "EntryPoint")?.Expression is { } named
                    && ValueOf(named, constants) is string given
                    ? given
                    : method.Identifier.ValueText;
                if (DesktopCalls.Append(LockTimeOutCall).FirstOrDefault(call => entry == call || entry == call + "W" || entry == call + "A") is { } desktop)
                {
                    imports[method.Identifier.ValueText] = desktop;
                }
            }
        }

        HashSet<string> collection = CollectionTypeNames(sources);
        var sites = new List<Site>();
        foreach ((string file, CompilationUnitSyntax root) in sources)
        {
            foreach (InvocationExpressionSyntax call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                string? name = call.Expression switch
                {
                    MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                    IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                    _ => null,
                };
                if (name is null || !imports.TryGetValue(name, out string? desktop))
                {
                    continue;
                }

                if (desktop == LockTimeOutCall)
                {
                    // Only the set takes the desktop: once the time-out passes, any process may
                    // take the foreground. Reading it is no site.
                    if (!SetsTheLockTimeOut(call, constants))
                    {
                        continue;
                    }

                    desktop = $"{LockTimeOutCall}(SPI_SETFOREGROUNDLOCKTIMEOUT)";
                }

                string? type = TestTypeOf(call);
                sites.Add(new Site(
                    file,
                    type ?? "<none>",
                    call.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                    desktop,
                    type is not null && collection.Contains(type)));
            }
        }

        return sites;
    }

    /// <summary>The import whose one action, setting the foreground lock time-out, takes the
    /// desktop.</summary>
    private const string LockTimeOutCall = "SystemParametersInfo";

    /// <summary>SPI_SETFOREGROUNDLOCKTIMEOUT.</summary>
    private const int SetForegroundLockTimeOut = 0x2001;

    private static bool SetsTheLockTimeOut(InvocationExpressionSyntax call, IReadOnlyDictionary<string, object?> constants)
    {
        if (call.ArgumentList.Arguments.FirstOrDefault()?.Expression is not { } action)
        {
            return false;
        }

        if (ValueOf(action, constants) is { } value and not string and not bool
            && Convert.ToInt64(value, CultureInfo.InvariantCulture) == SetForegroundLockTimeOut)
        {
            return true;
        }

        string named = action switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            _ => string.Empty,
        };
        return named.Replace("_", string.Empty, StringComparison.Ordinal).Contains("SETFOREGROUNDLOCKTIMEOUT", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Every constant the sources declare with a literal value, by its simple name
    /// (the first one wins where two share a name).</summary>
    private static Dictionary<string, object?> Constants(IEnumerable<(string File, CompilationUnitSyntax Root)> sources)
    {
        var constants = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach ((_, CompilationUnitSyntax root) in sources)
        {
            foreach (FieldDeclarationSyntax field in root.DescendantNodes().OfType<FieldDeclarationSyntax>()
                .Where(field => field.Modifiers.Any(SyntaxKind.ConstKeyword)))
            {
                foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
                {
                    if (variable.Initializer?.Value is LiteralExpressionSyntax literal)
                    {
                        _ = constants.TryAdd(variable.Identifier.ValueText, literal.Token.Value);
                    }
                }
            }
        }

        return constants;
    }

    /// <summary>The value of a literal, of a constant named by its simple name, or of
    /// <c>nameof</c>; null for anything else.</summary>
    private static object? ValueOf(ExpressionSyntax expression, IReadOnlyDictionary<string, object?> constants) => expression switch
    {
        LiteralExpressionSyntax literal => literal.Token.Value,
        IdentifierNameSyntax identifier => constants.GetValueOrDefault(identifier.Identifier.ValueText),
        MemberAccessExpressionSyntax access => constants.GetValueOrDefault(access.Name.Identifier.ValueText),
        InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } nameOf
            when nameOf.ArgumentList.Arguments.Count == 1 => nameOf.ArgumentList.Arguments[0].Expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                _ => null,
            },
        _ => null,
    };

    /// <summary>
    /// The test class <paramref name="node"/> runs in, as xUnit sees it, by its nested name
    /// ("Outer" or "Outer.Inner"): the innermost enclosing type that declares a fact or a
    /// theory, or else the outermost type. A nested class with facts is a test class of its own,
    /// in a collection of its own unless it names one; a nested helper class runs in its outer
    /// class's facts. Null outside any type.
    /// </summary>
    private static string? TestTypeOf(SyntaxNode node)
    {
        TypeDeclarationSyntax[] chain = [.. node.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().Reverse()];
        if (chain.Length == 0)
        {
            return null;
        }

        int own = 0;
        for (int i = chain.Length - 1; i > 0; i--)
        {
            if (DeclaresFacts(chain[i]))
            {
                own = i;
                break;
            }
        }

        return NestedName(chain[..(own + 1)]);
    }

    private static bool DeclaresFacts(TypeDeclarationSyntax type) =>
        type.Members.OfType<MethodDeclarationSyntax>()
            .SelectMany(method => method.AttributeLists.SelectMany(list => list.Attributes))
            .Any(attribute => attribute.Name.ToString().Split('.')[^1] is "Fact" or "FactAttribute" or "Theory" or "TheoryAttribute");

    private static string NestedName(IEnumerable<TypeDeclarationSyntax> chain) =>
        string.Join(".", chain.Select(type => type.Identifier.ValueText));

    /// <summary>The nested names of the types in the collection: a type is in it when any of its
    /// declarations, a partial one included, carries the attribute.</summary>
    private static HashSet<string> CollectionTypeNames(IEnumerable<(string File, CompilationUnitSyntax Root)> sources) =>
        [.. CollectionTypes(sources).Select(type => type.Name)];

    /// <summary>Each declaration that carries the collection's attribute, with its file and its
    /// nested name.</summary>
    private static IEnumerable<(string File, string Name)> CollectionTypes(IEnumerable<(string File, CompilationUnitSyntax Root)> sources) =>
        sources.SelectMany(source => source.Root.DescendantNodes().OfType<TypeDeclarationSyntax>()
            .Where(InTheCollection)
            .Select(type => (source.File, NestedName(type.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().Reverse()))));

    /// <summary>Whether <paramref name="type"/> carries <c>[Collection(DesktopInputCollection.Name)]</c>
    /// (or the collection's name as a literal).</summary>
    private static bool InTheCollection(TypeDeclarationSyntax type) =>
        type.AttributeLists.SelectMany(list => list.Attributes)
            .Where(attribute => attribute.Name.ToString().Split('.')[^1] is "Collection" or "CollectionAttribute")
            .Any(attribute => attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression is { } argument
                && (argument.ToString() is "DesktopInputCollection.Name" or "SlateWindows.Tests.DesktopInputCollection.Name"
                    || (argument is LiteralExpressionSyntax literal && literal.Token.ValueText == CollectionName)));

    private static IEnumerable<(string File, CompilationUnitSyntax Root)> ProjectSources()
    {
        string root = Path.Combine(SourceText.RepoRoot(), "apps", "slate-windows", "tests", "SlateWindows.Tests");
        Assert.True(Directory.Exists(root), $"the unit project is missing: {root}");
        foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar)
                .Any(segment => segment is "bin" or "obj"))
            .OrderBy(file => file, StringComparer.Ordinal))
        {
            yield return (Path.GetRelativePath(root, file).Replace('\\', '/'), CSharpSource.LoadPath(file).Root);
        }
    }

    private static CompilationUnitSyntax Parse(string text) =>
        (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Preview)).GetRoot();

    /// <summary>A test collection the census plants for the orderer: a display name and a
    /// unique id, and nothing the orderer reads beyond them.</summary>
    private sealed class PlantedCollection(string displayName, string uniqueId) : ITestCollection
    {
        public string TestCollectionDisplayName { get; } = displayName;

        public string UniqueID { get; } = uniqueId;

        public string? TestCollectionClassName => null;

        public ITestAssembly TestAssembly => throw new NotSupportedException("the planted collection has no assembly");

        public IReadOnlyDictionary<string, IReadOnlyCollection<string>> Traits { get; } = new Dictionary<string, IReadOnlyCollection<string>>();
    }
}
