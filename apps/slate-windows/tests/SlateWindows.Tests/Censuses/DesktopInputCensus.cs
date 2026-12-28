// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Operations;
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
/// It reads every source of the unit project by symbol, on the compilation its build recorded
/// (<see cref="TestEvidenceCompilation"/>), those generated under <c>obj</c> and those linked
/// from outside its folder included. It loads that compilation for itself and keeps it nowhere,
/// so the symbols its walk reads from every referenced assembly go when the walk ends. A site is
/// any reference to a method that imports one of <see cref="DesktopCalls"/>: a call, a method
/// group or the address of one. A method imports a
/// call when the compiler reads a <c>DllImport</c> on it (an <c>extern</c> method or local
/// function, in the project or in an assembly it references) or it carries
/// <c>LibraryImport</c>, under the entry point the attribute gives, however that is written (a
/// literal, a constant, <c>nameof</c>, parentheses, an alias of the attribute), or else under
/// its own name. <c>SystemParametersInfo</c> is a site where its action, the argument of its
/// first parameter however the call orders or names its arguments, is the constant
/// SPI_SETFOREGROUNDLOCKTIMEOUT or is no constant, and where it is referenced without a call;
/// a call with any other constant action (reading the time-out) is not a site.
/// </para>
/// <para>
/// An import must be an ordinary method or local function, which C# reaches only by its name.
/// One that C# can call without writing its name (an accessor, an operator, a conversion, an
/// extension method, a member of an extension block: a property, a token, a cast, a query or
/// another pattern calls it) is itself a site outside the collection, in the project or in an
/// assembly it references.
/// </para>
/// <para>
/// A site belongs to the test class xUnit runs it in, named in full with its namespace: the
/// innermost enclosing type that declares a test method (one whose attribute is an
/// <c>IFactAttribute</c>, in any part of the type or in its base types), or else the outermost
/// type, so a nested test class is its own class and a nested helper is its outer class's. That
/// class is in the collection when its symbol carries <c>Xunit.CollectionAttribute</c> with the
/// collection's name as its constant argument. Any other form (<c>Collection(typeof(...))</c>,
/// the generic attribute, a base class's attribute) reads as outside, so the census fails
/// rather than passes. Every type from the site's own out to that class must be sealed or
/// static: a class that inherits one runs its code, its facts and constructors included, in its
/// own collection, so a site in a type another class can inherit is outside the collection.
/// A collection class's member that makes a site, or calls one that does, runs outside the
/// collection when a class outside it refers to the member, so each such reference is a site
/// outside the collection (#1955).
/// Every class of the collection must make a site: a fact that needs only the shell's real
/// activation (the lead's ruling 2 on #2113) shares a class with one, as
/// <c>EditorPopoverAnotherAppTests</c>' facts do.
/// </para>
/// <para>
/// What it does not see: an entry point resolved at run time (<c>NativeLibrary.GetExport</c>,
/// <c>GetProcAddress</c>) or a call through COM; an ordinary import that C# or the runtime calls
/// with no reference to it in code (a collection builder's method, named in a string; a module
/// initializer; reflection); an ordinary import that implements an interface's static abstract
/// or virtual member, which a call through a type parameter (<c>T.Move</c>) reaches by the
/// interface's member, in the project or in an assembly it references, declared or inherited; a
/// managed method of another assembly that injects input without being an import itself, the
/// product's included, whose one foreground call (<c>ModalPromptNative.SetForegroundWindow</c>)
/// uses the right and grants none; a collection class's member reached from outside it through an
/// interface, an override or a base member, which a reference binds to instead of the member;
/// and code of a collection class that runs for a class outside the collection with no call
/// written there (a field initializer or static constructor run when it first touches the type, a
/// constructor xUnit runs for its fixture, a data member, an attribute's constructor, an
/// operator, <c>Dispose</c> or a finalizer). No code in the project takes these routes. It needs
/// the inputs the build recorded: a source changed after the build fails it with the rebuild
/// instruction. The collection and the orderer are read by reflection, so the census builds, and
/// fails, on a tree that has neither.
/// </para>
/// </remarks>
[Trait("census", "desktop-input")]
public sealed class DesktopInputCensus
{
    /// <summary>The collection's name, as the facts and the orderer read it.</summary>
    private const string CollectionName = "The desktop's input and foreground";

    /// <summary>The project the census reads.</summary>
    private const string UnitProject = "SlateWindows.Tests";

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

    /// <summary>The import whose one action, setting the foreground lock time-out, takes the
    /// desktop.</summary>
    private const string LockTimeOutCall = "SystemParametersInfo";

    /// <summary>SPI_SETFOREGROUNDLOCKTIMEOUT.</summary>
    private const decimal SetForegroundLockTimeOut = 0x2001;

    private static readonly CSharpParseOptions PlantedOptions = new(LanguageVersion.Preview);

    /// <summary>The planted compilations' references: the unit project's own, as its build
    /// recorded them. The unit project itself is not one, so no import of its own reaches a
    /// planted row; each planted compilation declares the collection's name instead.</summary>
    private static readonly Lazy<MetadataReference[]> PlantedReferences = new(() =>
        [.. TestEvidenceCompilation.RecordedReferences().Select(path => MetadataReference.CreateFromFile(path))]);

    private static readonly string PlantedCollectionName = $$"""
        namespace SlateWindows.Tests;
        public static class DesktopInputCollection
        {
            public const string Name = "{{CollectionName}}";
        }
        """;

    /// <summary>The desktop imports each referenced assembly declares, by its path and its
    /// module's version id (<see cref="ImportsKey"/>): read once, since every compilation here
    /// references the same files, and read again for another assembly at the same path.</summary>
    private static readonly ConcurrentDictionary<string, ReferencedImport[]> ReferencedImports = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A desktop import of a referenced assembly: its name, its type, and what its site
    /// says when C# can call it without writing its name.</summary>
    private sealed record ReferencedImport(string Name, string Type, string? Unnamed);

    internal sealed record Site(string File, string Type, int Line, string Call, bool InCollection);

    [Fact]
    public void EveryCallThatTakesTheDesktopRunsLast()
    {
        (CSharpCompilation compilation, (string File, SyntaxTree Tree)[] sources) = ProjectSources();
        List<Site> sites = Sites(compilation, sources);
        Assert.True(sites.Count > 0, "premise: the unit project injects input somewhere (the real-input facts); a census that finds no site measured nothing.");

        string[] outside = [.. sites.Where(site => !site.InCollection)
            .Select(site => $"{site.File}:{site.Line} ({site.Type}, {site.Call})")];
        Assert.True(
            outside.Length == 0,
            "These inject input or set the desktop's foreground from a class outside DesktopInputCollection, or "
            + "where the census cannot hold them to it. After them the test process may set the foreground, and every "
            + "later fact's window takes it as it takes the keys (#2113). Put the class in "
            + "[Collection(DesktopInputCollection.Name)], which runs last; seal a class that holds a site; and import "
            + "a desktop call as an ordinary method, which C# can call only by its name: "
            + string.Join(", ", outside));

        string[] idle = Idle(compilation, sources, sites);
        Assert.True(
            idle.Length == 0,
            "These classes are in DesktopInputCollection but take nothing from the desktop; the collection runs "
            + "last and nothing else should wait for it: " + string.Join(", ", idle));
    }

    /// <summary>
    /// The census walks a compilation of the unit project of its own, and nothing keeps it. The
    /// shared one (<see cref="TestEvidenceCompilation.Projects"/>) holds both projects for the
    /// process, and the walk of every referenced assembly would leave every symbol it read in it.
    /// The reads are counted on this thread, so the fact holds whichever class built the shared
    /// one first.
    /// </summary>
    [Fact]
    public void TheCensusWalksACompilationOfItsOwnThatNothingKeeps()
    {
        int before = TestEvidenceCompilation.ProjectsReadsOnThisThread;
        WeakReference compilation = WalkAndLetGo();
        Assert.True(
            TestEvidenceCompilation.ProjectsReadsOnThisThread == before,
            "The census read TestEvidenceCompilation.Projects, which builds both projects and keeps them for the process; it reads a unit compilation of its own (TestEvidenceCompilation.LoadUnit).");

        for (int collection = 0; collection < 3 && compilation.IsAlive; collection++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(
            compilation.IsAlive,
            "Something keeps the census's compilation of the unit project after its walk, and with it every symbol the walk read from the referenced assemblies.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WalkAndLetGo()
    {
        (CSharpCompilation compilation, (string File, SyntaxTree Tree)[] sources) = ProjectSources();
        Assert.NotEmpty(Sites(compilation, sources));
        return new WeakReference(compilation);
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

        // Planted: the desktop's collection among three others, given in an order that is not
        // xUnit's default, so the orderer must sort them as the default does rather than keep
        // the order it is given. The desktop's name and id both sort first, so the default order
        // does not already put it last; the others' names sort in another order than their ids,
        // and the order given is neither.
        const string desktop = "planted-0";
        PlantedCollection[] planted =
        [
            new("The editor's planted collection", "planted-3"),
            new(CollectionName, desktop),
            new("The graph's planted collection", "planted-1"),
            new("The files' planted collection", "planted-2"),
        ];
        string[] byDefault = [.. DefaultTestCollectionOrderer.Instance.OrderTestCollections(planted).Select(item => item.UniqueID)];
        Assert.True(
            byDefault[^1] != desktop,
            $"premise: xUnit's default order already runs the planted desktop collection last ({string.Join(", ", byDefault)}), so the orderer's move would not be measured.");
        string[] given = [.. planted.Select(item => item.UniqueID).Where(id => id != desktop)];
        Assert.False(
            given.SequenceEqual(byDefault.Where(id => id != desktop)),
            $"premise: the planted collections are given in xUnit's default order ({string.Join(", ", given)}), so an orderer that keeps the order it is given would pass.");
        string[] ordered = [.. orderer.OrderTestCollections(planted).Select(item => item.UniqueID)];
        Assert.True(ordered.Length == planted.Length, $"the orderer returned {ordered.Length} of {planted.Length} collections");
        Assert.True(
            ordered[^1] == desktop,
            $"the orderer ran the desktop's collection at {Array.IndexOf(ordered, desktop) + 1} of {ordered.Length}, not last: {string.Join(", ", ordered)}");
        Assert.Equal(byDefault.Where(id => id != desktop), ordered[..^1]);

        // A run that selects none of its facts (the census tier, a model shard) keeps the default
        // order, not the order it is given.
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
            using SlateWindows.Tests;
            namespace Planted;
            ATTRIBUTE
            public sealed class TapsAKey
            {
                public void Tap() => KeyboardEvent(0x11, 0, 0, System.UIntPtr.Zero);

                [DllImport("user32.dll", EntryPoint = "keybd_event")]
                private static extern void KeyboardEvent(byte key, byte scan, uint flags, System.UIntPtr extra);
            }
            """;
        Site outside = Assert.Single(PlantedSites([("Planted.cs", body.Replace("ATTRIBUTE", string.Empty, StringComparison.Ordinal))]));
        Assert.False(outside.InCollection, "the planted tap outside the collection was counted as inside it");
        Assert.Equal("keybd_event", outside.Call);

        Site inside = Assert.Single(PlantedSites([("Planted.cs", body.Replace("ATTRIBUTE", "[Xunit.Collection(DesktopInputCollection.Name)]", StringComparison.Ordinal))]));
        Assert.True(inside.InCollection, "the planted tap inside the collection was counted as outside it");
    }

    /// <summary>The routes the diff red team (T2 to T4) and Codex's rounds on #2113 named: the
    /// census reads each planted route as exactly its sites, each of its call and on the side of
    /// the collection the row says.</summary>
    [Theory]
    [InlineData("a LibraryImport outside the collection")]
    [InlineData("an entry point given by a constant")]
    [InlineData("AttachThreadInput")]
    [InlineData("the foreground lock time-out set")]
    [InlineData("the half of a partial class that does not carry the attribute")]
    [InlineData("a nested test class of a collection class")]
    [InlineData("a class of the same name in another namespace")]
    [InlineData("a nested partial test class with its fact in another part")]
    [InlineData("two imports that share a managed name")]
    [InlineData("the time-out set with its arguments named out of order")]
    [InlineData("an entry point in parentheses")]
    [InlineData("a time-out action in parentheses and cast")]
    [InlineData("a DllImport through a using alias")]
    [InlineData("a nested test class whose fact attribute is an alias")]
    [InlineData("a method group of an import")]
    [InlineData("an extern local function")]
    [InlineData("a nested test class whose fact attribute is the project's own")]
    [InlineData("an import that is a property accessor")]
    [InlineData("imports that are an operator and a conversion")]
    [InlineData("an imported extension method that a query calls")]
    [InlineData("an import in an extension block")]
    [InlineData("a fact of a base class that another class inherits")]
    [InlineData("input in the constructor of a base class")]
    [InlineData("a nested helper class that another class can inherit")]
    [InlineData("a collection class's helper that a class outside the collection calls")]
    public void EachPlantedRouteIsReadOnItsSide(string route)
    {
        ((string File, string Text)[] sources, (string Call, string Type, bool InCollection)[] expected) = PlantedRoute(route);
        string[] read = [.. PlantedSites(sources)
            .Select(site => Described(site.Call, site.Type, site.InCollection)).Order(StringComparer.Ordinal)];
        string[] planted = [.. expected.Select(site => Described(site.Call, site.Type, site.InCollection)).Order(StringComparer.Ordinal)];
        Assert.True(
            read.SequenceEqual(planted),
            $"{route}: the census read [{string.Join("; ", read)}]; the route is [{string.Join("; ", planted)}]");
    }

    private static string Described(string call, string type, bool inCollection) =>
        $"{call} in {type}, {(inCollection ? "in" : "outside")} the collection";

    /// <summary>What a site says when its import is a method that C# can call without writing
    /// its name.</summary>
    private static string UnnamedImport(string kind) => $"(imported by {kind}, which C# can call without writing its name)";

    /// <summary>What a site says when it lies in a type that another class can inherit.</summary>
    private static string InheritableType(string type) => $"(in {type}, which another class can inherit)";

    /// <summary>An import of a referenced assembly that C# calls without writing its name (here
    /// an extension method that a query calls) is a site outside the collection.</summary>
    [Fact]
    public void AReferencedImportThatCSharpCallsWithoutItsNameIsASite()
    {
        CSharpCompilation library = CSharpCompilation.Create(
            "PlantedLibrary",
            [CSharpSyntaxTree.ParseText("""
                namespace PlantedLibrary;
                public static class Queries
                {
                    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetForegroundWindow")]
                    public static extern System.IntPtr Select(this System.IntPtr window, System.Func<System.IntPtr, System.IntPtr> selector);
                }
                """, PlantedOptions)],
            PlantedReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        EmitResult emitted = library.Emit(image);
        Assert.True(
            emitted.Success,
            "premise: the planted library compiles: " + string.Join("; ", emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));

        string[] read = [.. PlantedSites(
            [("Fronts.cs", """
                using PlantedLibrary;
                namespace Planted;
                public sealed class Fronts
                {
                    [Xunit.Fact]
                    public void Front()
                    {
                        System.IntPtr front = from window in System.IntPtr.Zero select window;
                        _ = front;
                    }
                }
                """)],
            [MetadataReference.CreateFromImage(image.ToArray(), filePath: "PlantedLibrary.dll")])
            .Select(site => Described(site.Call, site.Type, site.InCollection))];
        string[] planted = [Described($"SetForegroundWindow {UnnamedImport("an extension method")}", "PlantedLibrary.Queries", false)];
        Assert.True(
            read.SequenceEqual(planted),
            $"a referenced import that a query calls: the census read [{string.Join("; ", read)}]; the route is [{string.Join("; ", planted)}]");
    }

    /// <summary>Two referenced assemblies under one name and one path are each read for their
    /// own imports: the census does not take the second for the first.</summary>
    [Fact]
    public void TwoReferencedAssembliesUnderOneNameAreEachReadForTheirOwnImports()
    {
        (string Type, string Entry)[] twins = [("Queries", "SetForegroundWindow"), ("Pointers", "SetCursorPos")];
        string[] read = [.. twins.SelectMany(twin => PlantedSites(
            [("Fronts.cs", """
                using PlantedTwin;
                namespace Planted;
                public sealed class Fronts
                {
                    [Xunit.Fact]
                    public void Front()
                    {
                        System.IntPtr front = from window in System.IntPtr.Zero select window;
                        _ = front;
                    }
                }
                """)],
            [TwinLibrary(twin.Type, twin.Entry)])
            .Select(site => Described(site.Call, site.Type, site.InCollection)))];
        string[] planted = [.. twins.Select(twin => Described($"{twin.Entry} {UnnamedImport("an extension method")}", $"PlantedTwin.{twin.Type}", false))];
        Assert.True(
            read.SequenceEqual(planted),
            $"two referenced assemblies named PlantedTwin.dll: the census read [{string.Join("; ", read)}]; they declare [{string.Join("; ", planted)}]");
    }

    /// <summary>An assembly named PlantedTwin, at the path PlantedTwin.dll, whose one type
    /// <paramref name="type"/> declares the extension method <c>Select</c> as an import of
    /// <paramref name="entry"/>.</summary>
    private static MetadataReference TwinLibrary(string type, string entry)
    {
        CSharpCompilation library = CSharpCompilation.Create(
            "PlantedTwin",
            [CSharpSyntaxTree.ParseText($$"""
                namespace PlantedTwin;
                public static class {{type}}
                {
                    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "{{entry}}")]
                    public static extern System.IntPtr Select(this System.IntPtr window, System.Func<System.IntPtr, System.IntPtr> selector);
                }
                """, PlantedOptions)],
            PlantedReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        EmitResult emitted = library.Emit(image);
        Assert.True(
            emitted.Success,
            "premise: the planted twin compiles: " + string.Join("; ", emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        return MetadataReference.CreateFromImage(image.ToArray(), filePath: "PlantedTwin.dll");
    }

    /// <summary>The census reads every source the build compiled: a planted one linked from
    /// outside the project's folder, or generated under <c>obj</c>, is read as one inside.</summary>
    [Theory]
    [InlineData("a compile input linked from outside the project", @"..\Shared\Linked.cs")]
    [InlineData("a generated input under obj", @"obj\Release\net10.0-windows\Generated.g.cs")]
    public void EachRecordedSourceIsRead(string route, string path)
    {
        const string root = @"C:\planted\SlateWindows.Tests";
        const string move = """
            using System.Runtime.InteropServices;
            namespace Planted;
            public sealed class NAME
            {
                [Xunit.Fact]
                public void Move() => SetCursorPos(1, 1);

                [DllImport("user32.dll")]
                private static extern bool SetCursorPos(int x, int y);
            }
            """;
        (CSharpCompilation compilation, _) = Planted(
        [
            (Path.Combine(root, "Inside.cs"), move.Replace("NAME", "Inside", StringComparison.Ordinal)),
            (Path.GetFullPath(Path.Combine(root, path)), move.Replace("NAME", "Elsewhere", StringComparison.Ordinal)),
        ]);
        string[] read = [.. Sites(compilation, SourcesOf(compilation, root))
            .Select(site => Described(site.Call, site.Type, site.InCollection)).Order(StringComparer.Ordinal)];
        string[] planted = [.. new[] { "Planted.Elsewhere", "Planted.Inside" }
            .Select(type => Described("SetCursorPos", type, false)).Order(StringComparer.Ordinal)];
        Assert.True(
            read.SequenceEqual(planted),
            $"{route}: the census read [{string.Join("; ", read)}]; the route is [{string.Join("; ", planted)}]");
    }

    /// <summary>The idle rule is a witness (the diff red team's T5): a planted collection class
    /// that makes no call into the desktop is named idle, and a planted one that makes one is
    /// not.</summary>
    [Fact]
    public void APlantedCollectionClassWithNoSiteIsNamedIdle()
    {
        (CSharpCompilation compilation, (string File, SyntaxTree Tree)[] sources) = Planted(
        [
            ("Waits.cs", """
                using SlateWindows.Tests;
                namespace Planted;
                [Xunit.Collection(DesktopInputCollection.Name)]
                public sealed class Waits
                {
                    [Xunit.Fact]
                    public void Nothing()
                    {
                    }
                }
                """),
            ("Moves.cs", """
                using System.Runtime.InteropServices;
                using SlateWindows.Tests;
                namespace Planted;
                [Xunit.Collection(DesktopInputCollection.Name)]
                public sealed class Moves
                {
                    [Xunit.Fact]
                    public void Move() => SetCursorPos(1, 1);

                    [DllImport("user32.dll")]
                    private static extern bool SetCursorPos(int x, int y);
                }
                """),
        ]);
        Assert.Equal(["Waits.cs (Planted.Waits)"], Idle(compilation, sources, Sites(compilation, sources)));
    }

    /// <summary>The planted sources of <see cref="EachPlantedRouteIsReadOnItsSide"/>, with each
    /// site the census must read: its call, its test class and its side of the collection.</summary>
    private static ((string File, string Text)[] Sources, (string Call, string Type, bool InCollection)[] Sites) PlantedRoute(string route)
    {
        const string header = "using System.Runtime.InteropServices;\nusing SlateWindows.Tests;\nnamespace Planted;\n";
        const string lockTimeOut = "SystemParametersInfo(SPI_SETFOREGROUNDLOCKTIMEOUT)";
        return route switch
        {
            "a LibraryImport outside the collection" => ([("Presses.cs", header + """
                public sealed partial class Presses
                {
                    public void Press() => SendInput(0, System.IntPtr.Zero, 0);

                    [LibraryImport("user32.dll", SetLastError = true)]
                    private static partial uint SendInput(uint count, System.IntPtr inputs, int size);
                }
                """)], [("SendInput", "Planted.Presses", false)]),
            "an entry point given by a constant" => ([("Taps.cs", header + """
                public sealed class Taps
                {
                    private const string Tap = "keybd_event";

                    public void Press() => Quiet(0x11, 0, 0, System.UIntPtr.Zero);

                    [DllImport("user32.dll", EntryPoint = Tap)]
                    private static extern void Quiet(byte key, byte scan, uint flags, System.UIntPtr extra);
                }
                """)], [("keybd_event", "Planted.Taps", false)]),
            "AttachThreadInput" => ([("Joins.cs", header + """
                public sealed class Joins
                {
                    public void Join() => AttachThreadInput(1, 2, true);

                    [DllImport("user32.dll")]
                    private static extern bool AttachThreadInput(uint from, uint to, bool attach);
                }
                """)], [("AttachThreadInput", "Planted.Joins", false)]),
            "the foreground lock time-out set" => ([("Opens.cs", header + """
                public sealed class Opens
                {
                    private const uint SpiSetForegroundLockTimeout = 0x2001;

                    public bool Open() => SystemParametersInfo(SpiSetForegroundLockTimeout, 0, System.IntPtr.Zero, 0);

                    public bool Read() => SystemParametersInfo(0x2000, 0, System.IntPtr.Zero, 0);

                    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
                    private static extern bool SystemParametersInfo(uint action, uint parameter, System.IntPtr value, uint flags);
                }
                """)], [(lockTimeOut, "Planted.Opens", false)]),
            "the half of a partial class that does not carry the attribute" =>
            ([
                ("Halves.cs", header + """
                    [Xunit.Collection(DesktopInputCollection.Name)]
                    public sealed partial class Halves
                    {
                    }
                    """),
                ("Halves.Move.cs", header + """
                    public sealed partial class Halves
                    {
                        public void Move() => SetCursorPos(1, 1);

                        [DllImport("user32.dll")]
                        private static extern bool SetCursorPos(int x, int y);
                    }
                    """),
            ], [("SetCursorPos", "Planted.Halves", true)]),
            "a nested test class of a collection class" => ([("Outer.cs", header + """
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
                """)], [("SetCursorPos", "Planted.Outer.Inner", false)]),
            "a class of the same name in another namespace" =>
            ([
                ("Inside.cs", """
                    using System.Runtime.InteropServices;
                    using SlateWindows.Tests;
                    namespace Planted.Inside;
                    [Xunit.Collection(DesktopInputCollection.Name)]
                    public sealed class Twin
                    {
                        [Xunit.Fact]
                        public void Move() => SetCursorPos(1, 1);

                        [DllImport("user32.dll")]
                        private static extern bool SetCursorPos(int x, int y);
                    }
                    """),
                ("Elsewhere.cs", """
                    using System.Runtime.InteropServices;
                    namespace Planted.Elsewhere;
                    public sealed class Twin
                    {
                        [Xunit.Fact]
                        public void Move() => SetCursorPos(2, 2);

                        [DllImport("user32.dll")]
                        private static extern bool SetCursorPos(int x, int y);
                    }
                    """),
            ], [("SetCursorPos", "Planted.Inside.Twin", true), ("SetCursorPos", "Planted.Elsewhere.Twin", false)]),
            "a nested partial test class with its fact in another part" =>
            ([
                ("Outer.cs", header + """
                    [Xunit.Collection(DesktopInputCollection.Name)]
                    public sealed partial class Outer
                    {
                        [Xunit.Fact]
                        public void Tap() => SetCursorPos(0, 0);

                        [DllImport("user32.dll")]
                        private static extern bool SetCursorPos(int x, int y);

                        public sealed partial class Inner
                        {
                            public void Move() => SetCursorPos(1, 1);
                        }
                    }
                    """),
                ("Outer.Inner.cs", header + """
                    public sealed partial class Outer
                    {
                        public sealed partial class Inner
                        {
                            [Xunit.Fact]
                            public void Run() => Move();
                        }
                    }
                    """),
            ], [("SetCursorPos", "Planted.Outer", true), ("SetCursorPos", "Planted.Outer.Inner", false)]),
            "two imports that share a managed name" =>
            ([
                ("Keys.cs", header + """
                    public sealed class Keys
                    {
                        [Xunit.Fact]
                        public void Tap() => Native(0x11, 0, 0, System.UIntPtr.Zero);

                        [DllImport("user32.dll", EntryPoint = "keybd_event")]
                        private static extern void Native(byte key, byte scan, uint flags, System.UIntPtr extra);
                    }
                    """),
                ("Settings.cs", header + """
                    public static class Settings
                    {
                        public static bool Read() => Native(0x2000, 0, System.IntPtr.Zero, 0);

                        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
                        private static extern bool Native(uint action, uint parameter, System.IntPtr value, uint flags);
                    }
                    """),
            ], [("keybd_event", "Planted.Keys", false)]),
            "the time-out set with its arguments named out of order" => ([("Named.cs", header + """
                public sealed class Named
                {
                    [Xunit.Fact]
                    public void Open() => SystemParametersInfo(uiParam: 0, uiAction: 0x2001, pvParam: System.IntPtr.Zero, fWinIni: 0);

                    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
                    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, System.IntPtr pvParam, uint fWinIni);
                }
                """)], [(lockTimeOut, "Planted.Named", false)]),
            "an entry point in parentheses" => ([("Quiets.cs", header + """
                public sealed class Quiets
                {
                    [Xunit.Fact]
                    public void Press() => Quiet(0x11, 0, 0, System.UIntPtr.Zero);

                    [DllImport("user32.dll", EntryPoint = ("keybd_event"))]
                    private static extern void Quiet(byte key, byte scan, uint flags, System.UIntPtr extra);
                }
                """)], [("keybd_event", "Planted.Quiets", false)]),
            "a time-out action in parentheses and cast" => ([("Casts.cs", header + """
                public sealed class Casts
                {
                    [Xunit.Fact]
                    public void Open() => SystemParametersInfo((0x2001), 0, System.IntPtr.Zero, 0);

                    [Xunit.Fact]
                    public void OpenAgain() => SystemParametersInfo((uint)0x2001, 0, System.IntPtr.Zero, 0);

                    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
                    private static extern bool SystemParametersInfo(uint action, uint parameter, System.IntPtr value, uint flags);
                }
                """)], [(lockTimeOut, "Planted.Casts", false), (lockTimeOut, "Planted.Casts", false)]),
            "a DllImport through a using alias" => ([("Aliased.cs", """
                using NativeImport = System.Runtime.InteropServices.DllImportAttribute;
                namespace Planted;
                public sealed class Aliased
                {
                    [Xunit.Fact]
                    public void Press() => Quiet(0x11, 0, 0, System.UIntPtr.Zero);

                    [NativeImport("user32.dll", EntryPoint = "keybd_event")]
                    private static extern void Quiet(byte key, byte scan, uint flags, System.UIntPtr extra);
                }
                """)], [("keybd_event", "Planted.Aliased", false)]),
            "a nested test class whose fact attribute is an alias" => ([("Host.cs", """
                using System.Runtime.InteropServices;
                using SlateWindows.Tests;
                using Check = Xunit.FactAttribute;
                namespace Planted;
                [Xunit.Collection(DesktopInputCollection.Name)]
                public sealed class Host
                {
                    [Xunit.Fact]
                    public void Tap() => SetCursorPos(0, 0);

                    [DllImport("user32.dll")]
                    private static extern bool SetCursorPos(int x, int y);

                    public sealed class Inner
                    {
                        [Check]
                        public void Move() => SetCursorPos(1, 1);
                    }
                }
                """)], [("SetCursorPos", "Planted.Host", true), ("SetCursorPos", "Planted.Host.Inner", false)]),
            "a method group of an import" => ([("Delegates.cs", header + """
                public sealed class Delegates
                {
                    [Xunit.Fact]
                    public void Move()
                    {
                        System.Func<int, int, bool> move = SetCursorPos;
                        _ = move(1, 1);
                    }

                    [DllImport("user32.dll")]
                    private static extern bool SetCursorPos(int x, int y);
                }
                """)], [("SetCursorPos", "Planted.Delegates", false)]),
            "an extern local function" => ([("Locals.cs", header + """
                public sealed class Locals
                {
                    [Xunit.Fact]
                    public void Move()
                    {
                        _ = MoveTo(1, 1);

                        [DllImport("user32.dll", EntryPoint = "SetCursorPos")]
                        static extern bool MoveTo(int x, int y);
                    }
                }
                """)], [("SetCursorPos", "Planted.Locals", false)]),
            "a nested test class whose fact attribute is the project's own" => ([("Own.cs", header + """
                public sealed class OwnFactAttribute : Xunit.FactAttribute
                {
                }

                [Xunit.Collection(DesktopInputCollection.Name)]
                public sealed class Own
                {
                    [Xunit.Fact]
                    public void Tap() => SetCursorPos(0, 0);

                    [DllImport("user32.dll")]
                    private static extern bool SetCursorPos(int x, int y);

                    public sealed class Inner
                    {
                        [OwnFact]
                        public void Move() => SetCursorPos(1, 1);
                    }
                }
                """)], [("SetCursorPos", "Planted.Own", true), ("SetCursorPos", "Planted.Own.Inner", false)]),
            "an import that is a property accessor" => ([("Native.cs", header + """
                public static class Native
                {
                    public static extern System.IntPtr Front
                    {
                        [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")]
                        set;
                    }
                }

                public sealed class Fronts
                {
                    [Xunit.Fact]
                    public void Bring() => Native.Front = System.IntPtr.Zero;
                }
                """)], [($"SetForegroundWindow {UnnamedImport("a property or indexer accessor")}", "Planted.Native", false)]),
            "imports that are an operator and a conversion" => ([("Window.cs", header + """
                public readonly struct Window
                {
                    [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")]
                    public static extern bool operator !(Window window);

                    [DllImport("user32.dll", EntryPoint = "BringWindowToTop")]
                    public static extern explicit operator bool(Window window);
                }

                public sealed class Fronts
                {
                    [Xunit.Fact]
                    public void Bring()
                    {
                        _ = !default(Window);
                        _ = (bool)default(Window);
                    }
                }
                """)],
            [
                ($"SetForegroundWindow {UnnamedImport("an operator")}", "Planted.Window", false),
                ($"BringWindowToTop {UnnamedImport("a conversion")}", "Planted.Window", false),
            ]),
            "an imported extension method that a query calls" => ([("Queries.cs", header + """
                public static class Queries
                {
                    [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")]
                    public static extern System.IntPtr Select(this System.IntPtr window, System.Func<System.IntPtr, System.IntPtr> selector);
                }

                public sealed class Fronts
                {
                    [Xunit.Fact]
                    public void Bring()
                    {
                        System.IntPtr front = from window in System.IntPtr.Zero select window;
                        _ = front;
                    }
                }
                """)], [($"SetForegroundWindow {UnnamedImport("an extension method")}", "Planted.Queries", false)]),
            "an import in an extension block" => ([("Fronts.cs", header + """
                public static class Fronts
                {
                    extension(System.IntPtr window)
                    {
                        [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")]
                        public static extern bool Bring(System.IntPtr target);
                    }
                }

                public sealed class Brings
                {
                    [Xunit.Fact]
                    public void Bring() => System.IntPtr.Bring(System.IntPtr.Zero);
                }
                """)],
            [
                ($"SetForegroundWindow {UnnamedImport("a member of an extension block")}", "Planted.Fronts", false),
                ("SetForegroundWindow", "Planted.Brings", false),
            ]),
            "a fact of a base class that another class inherits" => ([("Base.cs", header + """
                [Xunit.Collection(DesktopInputCollection.Name)]
                public abstract class Base
                {
                    [Xunit.Fact]
                    public void Move() => SetCursorPos(1, 1);

                    [DllImport("user32.dll")]
                    private static extern bool SetCursorPos(int x, int y);
                }

                [Xunit.Collection("Another collection")]
                public sealed class Derived : Base
                {
                }
                """)], [($"SetCursorPos {InheritableType("Planted.Base")}", "Planted.Base", false)]),
            "input in the constructor of a base class" => ([("Moving.cs", header + """
                [Xunit.Collection(DesktopInputCollection.Name)]
                public abstract class Moving
                {
                    protected Moving() => SetCursorPos(1, 1);

                    [DllImport("user32.dll")]
                    private static extern bool SetCursorPos(int x, int y);
                }

                [Xunit.Collection("Another collection")]
                public sealed class Strays : Moving
                {
                    [Xunit.Fact]
                    public void Nothing()
                    {
                    }
                }
                """)], [($"SetCursorPos {InheritableType("Planted.Moving")}", "Planted.Moving", false)]),
            "a nested helper class that another class can inherit" => ([("Desk.cs", header + """
                [Xunit.Collection(DesktopInputCollection.Name)]
                public sealed class Desk
                {
                    [Xunit.Fact]
                    public void Run() => new Mover().Move();

                    public class Mover
                    {
                        public void Move() => SetCursorPos(1, 1);

                        [DllImport("user32.dll")]
                        private static extern bool SetCursorPos(int x, int y);
                    }
                }

                public sealed class Strays : Desk.Mover
                {
                    [Xunit.Fact]
                    public void Run() => Move();
                }
                """)], [($"SetCursorPos {InheritableType("Planted.Desk.Mover")}", "Planted.Desk", false)]),
            "a collection class's helper that a class outside the collection calls" => ([("Presses.cs", header + """
                [Xunit.Collection(DesktopInputCollection.Name)]
                public sealed class Presses
                {
                    [Xunit.Fact]
                    public void Run() => Press();

                    internal static void Press() => Tap();

                    private static void Tap() => SetCursorPos(1, 1);

                    [DllImport("user32.dll")]
                    private static extern bool SetCursorPos(int x, int y);
                }

                public sealed class Strays
                {
                    [Xunit.Fact]
                    public void Run() => Presses.Press();
                }
                """)],
            [
                ("SetCursorPos", "Planted.Presses", true),
                (ThroughHelper("SetCursorPos", "Planted.Presses.Press()"), "Planted.Strays", false),
            ]),
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, "no such planted route"),
        };
    }

    /// <summary>The classes of the collection that make no call into the desktop, as
    /// "file (type)".</summary>
    internal static string[] Idle(CSharpCompilation compilation, IReadOnlyCollection<(string File, SyntaxTree Tree)> sources, IReadOnlyCollection<Site> sites) =>
        [.. CollectionTypes(compilation, sources)
            .Where(type => !sites.Any(site => site.Type == type.Name))
            .Select(type => $"{type.File} ({type.Name})")];

    /// <summary>Every reference in <paramref name="sources"/> to a method that imports a desktop
    /// call, with the test class it runs in; and each import that C# can call without writing its
    /// name, as a site outside the collection.</summary>
    internal static List<Site> Sites(CSharpCompilation compilation, IReadOnlyCollection<(string File, SyntaxTree Tree)> sources)
    {
        (HashSet<string> names, List<Site> sites) = Imports(compilation, sources.ToDictionary(source => source.Tree, source => source.File));
        var helpers = new List<(ISymbol Member, string Call)>();
        foreach ((string file, SyntaxTree tree) in sources)
        {
            SemanticModel? model = null;
            // C# refers to a method only by its own name (no alias names a method), so only a
            // simple name that some import bears needs binding.
            foreach (SimpleNameSyntax name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>()
                .Where(name => names.Contains(name.Identifier.ValueText)))
            {
                model ??= compilation.GetSemanticModel(tree);
                SymbolInfo info = model.GetSymbolInfo(name);
                ImmutableArray<ISymbol> bound = info.Symbol is { } symbol ? [symbol] : info.CandidateSymbols;
                string? call = bound.OfType<IMethodSymbol>().Select(DesktopCallOf).FirstOrDefault(found => found is not null);
                if (call is null || InNameOf(name, model))
                {
                    continue;
                }

                if (call == LockTimeOutCall)
                {
                    if (LockTimeOutSite(name, model) is not { } set)
                    {
                        continue;
                    }

                    call = set;
                }

                INamedTypeSymbol? type = TestTypeOf(name, model);
                INamedTypeSymbol? open = type is null ? null : InheritableOf(name, model, type);
                bool inCollection = open is null && type is not null && InTheCollection(type);
                sites.Add(new Site(
                    file,
                    type?.ToDisplayString() ?? "<none>",
                    name.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                    open is null ? call : $"{call} {InheritableType(open.ToDisplayString())}",
                    inCollection));
                if (inCollection && MemberOf(name, model) is { } member)
                {
                    helpers.Add((member, call));
                }
            }
        }

        sites.AddRange(HelperSites(compilation, sources, helpers));
        return sites;
    }

    /// <summary>What a site says when a class outside the collection calls a collection
    /// class's member that makes it.</summary>
    private static string ThroughHelper(string call, string member) => $"{call} (through {member}, a helper of a collection class)";

    /// <summary>
    /// #1955 comment 7594325516 (1): a collection class's member that makes a site, or calls
    /// one that does, runs outside the collection when a class outside it calls the member. The
    /// members that make the collection's sites are followed through every reference to them in
    /// <paramref name="sources"/>, by symbol: a reference from a class in the collection follows
    /// the member it sits in, and a reference from any other class, or from a type another class
    /// can inherit, is a site outside the collection. A constructor is referenced by the object
    /// creations and the constructor initializers that bind to it.
    /// </summary>
    private static IEnumerable<Site> HelperSites(
        CSharpCompilation compilation, IReadOnlyCollection<(string File, SyntaxTree Tree)> sources, List<(ISymbol Member, string Call)> reached)
    {
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var queue = new Queue<(ISymbol Member, string Call)>(reached.Where(item => seen.Add(item.Member)));
        while (queue.Count > 0)
        {
            (ISymbol member, string call) = queue.Dequeue();
            bool constructor = member is IMethodSymbol { MethodKind: MethodKind.Constructor };
            foreach ((string file, SyntaxTree tree) in sources)
            {
                SemanticModel? model = null;
                foreach (SyntaxNode reference in tree.GetRoot().DescendantNodes().Where(node => constructor
                    ? node is BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax
                    : node is SimpleNameSyntax simple && simple.Identifier.ValueText == member.Name))
                {
                    model ??= compilation.GetSemanticModel(tree);
                    SymbolInfo info = model.GetSymbolInfo(reference);
                    if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is not { } bound
                        || !SymbolEqualityComparer.Default.Equals(Normal(bound), member)
                        || InNameOf(reference, model)
                        || MemberOf(reference, model) is not { } referrer
                        || SymbolEqualityComparer.Default.Equals(referrer, member))
                    {
                        continue;
                    }

                    INamedTypeSymbol? type = TestTypeOf(reference, model);
                    if (type is not null && InheritableOf(reference, model, type) is null && InTheCollection(type))
                    {
                        if (seen.Add(referrer))
                        {
                            queue.Enqueue((referrer, call));
                        }

                        continue;
                    }

                    yield return new Site(
                        file,
                        type?.ToDisplayString() ?? "<none>",
                        reference.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                        ThroughHelper(call, member.ToDisplayString()),
                        false);
                }
            }
        }
    }

    /// <summary>The member <paramref name="node"/> sits in, past any lambda or local function:
    /// a method, a constructor, a property or event for its accessors, or a field for its
    /// initializer; null outside every member.</summary>
    private static ISymbol? MemberOf(SyntaxNode node, SemanticModel model)
    {
        ISymbol? symbol = model.GetEnclosingSymbol(node.SpanStart);
        while (symbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
        {
            symbol = symbol.ContainingSymbol;
        }

        return symbol switch
        {
            IMethodSymbol { AssociatedSymbol: { } associated } => Normal(associated),
            null or INamespaceSymbol or INamedTypeSymbol => null,
            _ => Normal(symbol),
        };
    }

    /// <summary>One symbol for a member however it is bound: its original definition, an
    /// extension method's unreduced form, a partial method's defining part.</summary>
    private static ISymbol Normal(ISymbol symbol)
    {
        if (symbol is not IMethodSymbol method)
        {
            return symbol.OriginalDefinition;
        }

        method = (method.ReducedFrom ?? method).OriginalDefinition;
        return method.PartialDefinitionPart ?? method;
    }

    /// <summary>The desktop call <paramref name="method"/> imports, by its entry point, or null
    /// when it imports none.</summary>
    private static string? DesktopCallOf(IMethodSymbol method)
    {
        method = (method.ReducedFrom ?? method).OriginalDefinition;
        method = method.PartialDefinitionPart ?? method;
        string? entry = method.GetDllImportData() is { } import
            ? import.EntryPointName ?? method.Name
            : method.GetAttributes().FirstOrDefault(attribute => attribute.AttributeClass?.ToDisplayString() == "System.Runtime.InteropServices.LibraryImportAttribute") is { } library
                ? library.NamedArguments.FirstOrDefault(argument => argument.Key == "EntryPoint").Value.Value as string ?? method.Name
                : null;
        return entry is null
            ? null
            : DesktopCalls.Append(LockTimeOutCall).FirstOrDefault(call => entry == call || entry == call + "W" || entry == call + "A");
    }

    /// <summary>
    /// The imports of desktop calls that <paramref name="compilation"/> can refer to: the names of
    /// its own (any method the compiler reads an import on, an <c>extern</c> local function) and
    /// of those of the assemblies it references; and, as sites outside the collection, each of
    /// them that C# can call without writing its name (<see cref="UnnamedKind"/>), so that the
    /// only way left to reach an import is by its name, which <see cref="Sites"/> reads.
    /// </summary>
    private static (HashSet<string> Names, List<Site> Unnamed) Imports(CSharpCompilation compilation, IReadOnlyDictionary<SyntaxTree, string> files)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var unnamed = new List<Site>();
        foreach (IMethodSymbol method in MethodsIn(compilation.Assembly.GlobalNamespace).Where(method => method.IsExtern || method.IsPartialDefinition))
        {
            if (DesktopCallOf(method) is not { } call)
            {
                continue;
            }

            names.Add(method.Name);
            if (UnnamedKind(method) is { } kind)
            {
                Location location = method.Locations.First();
                unnamed.Add(new Site(
                    location.SourceTree is { } tree && files.TryGetValue(tree, out string? file) ? file : location.GetLineSpan().Path,
                    OwnerOf(method).ToDisplayString(),
                    location.GetLineSpan().StartLinePosition.Line + 1,
                    $"{call} {UnnamedImport(kind)}",
                    false));
            }
        }

        // An extern local function is no member of a type, and C# reaches it only by its name.
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel? model = null;
            foreach (LocalFunctionStatementSyntax local in tree.GetRoot().DescendantNodes().OfType<LocalFunctionStatementSyntax>()
                .Where(local => local.Modifiers.Any(SyntaxKind.ExternKeyword)))
            {
                model ??= compilation.GetSemanticModel(tree);
                if (model.GetDeclaredSymbol(local) is IMethodSymbol symbol && DesktopCallOf(symbol) is not null)
                {
                    names.Add(symbol.Name);
                }
            }
        }

        foreach (MetadataReference reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly)
            {
                ReferencedImport[] imports = ReferencedImports.GetOrAdd(
                    ImportsKey(reference, assembly),
                    _ => [.. MethodsIn(assembly.GlobalNamespace)
                        .Select(method => (Method: method, Call: DesktopCallOf(method)))
                        .Where(import => import.Call is not null)
                        .Select(import => new ReferencedImport(
                            import.Method.Name,
                            OwnerOf(import.Method).ToDisplayString(),
                            UnnamedKind(import.Method) is { } kind ? $"{import.Call} {UnnamedImport(kind)}" : null))]);
                names.UnionWith(imports.Select(import => import.Name));
                unnamed.AddRange(imports
                    .Where(import => import.Unnamed is not null)
                    .Select(import => new Site(assembly.Identity.Name, import.Type, 0, import.Unnamed!, false)));
            }
        }

        return (names, unnamed);
    }

    /// <summary>The key <paramref name="assembly"/>'s imports are kept under: the path of
    /// <paramref name="reference"/> (its display where it has none) and the version id of the
    /// assembly's module, which differs between two builds at one path.</summary>
    private static string ImportsKey(MetadataReference reference, IAssemblySymbol assembly) =>
        $"{(reference as PortableExecutableReference)?.FilePath ?? reference.Display ?? assembly.Identity.GetDisplayName()}|{assembly.Modules.First().GetMetadata()?.GetModuleVersionId()}";

    /// <summary>
    /// What kind of method <paramref name="import"/> is when C# can call it without writing its
    /// name (an accessor by a property, an operator by its token, a conversion by a cast, an
    /// extension method by a query, <c>foreach</c>, deconstruction, <c>await</c> or an
    /// initializer's pattern), or null for an ordinary method or local function, which C#
    /// reaches only by its name.
    /// </summary>
    private static string? UnnamedKind(IMethodSymbol import) => import switch
    {
        { IsExtensionMethod: true } => "an extension method",
        { ContainingType.TypeKind: TypeKind.Extension } => "a member of an extension block",
        { MethodKind: MethodKind.Ordinary or MethodKind.LocalFunction } => null,
        { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet } => "a property or indexer accessor",
        { MethodKind: MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise } => "an event accessor",
        { MethodKind: MethodKind.UserDefinedOperator or MethodKind.BuiltinOperator } => "an operator",
        { MethodKind: MethodKind.Conversion } => "a conversion",
        _ => $"a method of kind {import.MethodKind}",
    };

    /// <summary>The type that declares <paramref name="method"/>: for a member of an extension
    /// block, the static class around the block.</summary>
    private static INamedTypeSymbol OwnerOf(IMethodSymbol method)
    {
        INamedTypeSymbol owner = method.ContainingType;
        while (owner.TypeKind == TypeKind.Extension && owner.ContainingType is { } outer)
        {
            owner = outer;
        }

        return owner;
    }

    private static IEnumerable<IMethodSymbol> MethodsIn(INamespaceOrTypeSymbol container)
    {
        foreach (ISymbol member in container.GetMembers())
        {
            if (member is INamespaceOrTypeSymbol nested)
            {
                foreach (IMethodSymbol method in MethodsIn(nested))
                {
                    yield return method;
                }
            }
            else if (member is IMethodSymbol method)
            {
                yield return method;
            }
        }
    }

    /// <summary>Whether <paramref name="node"/> is inside <c>nameof</c>, which names a method
    /// without calling it.</summary>
    private static bool InNameOf(SyntaxNode node, SemanticModel model) =>
        node.Ancestors().OfType<InvocationExpressionSyntax>()
            .Any(invocation => invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }
                && model.GetOperation(invocation) is INameOfOperation);

    /// <summary>What a reference to <c>SystemParametersInfo</c> takes from the desktop: the
    /// site's call where it sets the foreground lock time-out, or may, and null where it reads
    /// or sets something else.</summary>
    private static string? LockTimeOutSite(SimpleNameSyntax name, SemanticModel model)
    {
        ExpressionSyntax callee = name.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == name => access,
            MemberBindingExpressionSyntax binding when binding.Name == name => binding,
            _ => name,
        };
        if (callee.Parent is not InvocationExpressionSyntax invocation || invocation.Expression != callee)
        {
            return $"{LockTimeOutCall} (referenced, not called)";
        }

        if (model.GetOperation(invocation) is not IInvocationOperation operation)
        {
            return $"{LockTimeOutCall} (a call the census cannot bind)";
        }

        // The action is the native call's first parameter, whatever the import names it and
        // however the call orders or names its arguments.
        IArgumentOperation? action = operation.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0);
        if (action?.Value.ConstantValue is not { HasValue: true, Value: { } value } || value is string or bool)
        {
            return $"{LockTimeOutCall} (an action that is not a constant)";
        }

        return Convert.ToDecimal(value, CultureInfo.InvariantCulture) == SetForegroundLockTimeOut
            ? $"{LockTimeOutCall}(SPI_SETFOREGROUNDLOCKTIMEOUT)"
            : null;
    }

    /// <summary>
    /// The test class <paramref name="node"/> runs in, as xUnit sees it: the innermost enclosing
    /// type that declares a test method, or else the outermost type. A nested class with test
    /// methods is a test class of its own, in a collection of its own unless it names one; a
    /// nested helper class runs in its outer class's facts. Null outside any type.
    /// </summary>
    private static INamedTypeSymbol? TestTypeOf(SyntaxNode node, SemanticModel model)
    {
        if (node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is not { } declaration
            || model.GetDeclaredSymbol(declaration) is not { } innermost)
        {
            return null;
        }

        var chain = new List<INamedTypeSymbol>();
        for (INamedTypeSymbol? type = innermost; type is not null; type = type.ContainingType)
        {
            chain.Add(type);
        }

        return chain.FirstOrDefault(DeclaresTests) ?? chain[^1];
    }

    /// <summary>
    /// The first type, from the one that encloses <paramref name="node"/> out to its test class
    /// <paramref name="credited"/>, that another class can inherit (neither sealed nor static), or
    /// null. A class that inherits it runs that code, a fact included, in its own collection,
    /// which the census cannot follow; so a site there counts as outside the collection.
    /// </summary>
    private static INamedTypeSymbol? InheritableOf(SyntaxNode node, SemanticModel model, INamedTypeSymbol credited)
    {
        if (node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is not { } declaration
            || model.GetDeclaredSymbol(declaration) is not { } innermost)
        {
            return null;
        }

        for (INamedTypeSymbol? type = innermost; type is not null; type = type.ContainingType)
        {
            if (!(type.IsSealed || type.IsStatic || type.IsValueType))
            {
                return type;
            }

            if (SymbolEqualityComparer.Default.Equals(type, credited))
            {
                break;
            }
        }

        return null;
    }

    /// <summary>Whether <paramref name="type"/>, in any of its parts or its base types, declares
    /// a method whose attribute xUnit reads as a test (an <c>IFactAttribute</c>: a fact, a
    /// theory, or an attribute of the project's own).</summary>
    private static bool DeclaresTests(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (current.GetMembers().OfType<IMethodSymbol>()
                .Any(method => method.GetAttributes().Any(attribute => attribute.AttributeClass is { } kind
                    && kind.AllInterfaces.Any(contract => contract.ToDisplayString() == "Xunit.v3.IFactAttribute"))))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="type"/> carries <c>[Collection]</c> with the collection's
    /// name, in any of its parts.</summary>
    private static bool InTheCollection(INamedTypeSymbol type) => type.GetAttributes().Any(NamesTheCollection);

    private static bool NamesTheCollection(AttributeData attribute) =>
        attribute.AttributeClass?.ToDisplayString() == "Xunit.CollectionAttribute"
        && attribute.ConstructorArguments is [{ Value: string name }]
        && name == CollectionName;

    /// <summary>Each type in the collection, by its full name, with the file whose declaration
    /// carries the attribute.</summary>
    private static IEnumerable<(string File, string Name)> CollectionTypes(CSharpCompilation compilation, IReadOnlyCollection<(string File, SyntaxTree Tree)> sources)
    {
        Dictionary<SyntaxTree, string> files = sources.ToDictionary(source => source.Tree, source => source.File);
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach ((string file, SyntaxTree tree) in sources)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (TypeDeclarationSyntax declaration in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(declaration) is { } type && InTheCollection(type) && seen.Add(type))
                {
                    SyntaxTree? carrier = type.GetAttributes().First(NamesTheCollection).ApplicationSyntaxReference?.SyntaxTree;
                    yield return (carrier is not null && files.TryGetValue(carrier, out string? named) ? named : file, type.ToDisplayString());
                }
            }
        }
    }

    /// <summary>The unit project's compilation as its build recorded it, loaded for the caller
    /// alone and kept by nothing here (<see cref="TestEvidenceCompilation.LoadUnit"/>), and
    /// every source it compiled (<see cref="SourcesOf"/>).</summary>
    private static (CSharpCompilation Compilation, (string File, SyntaxTree Tree)[] Sources) ProjectSources()
    {
        string root = Path.Combine(SourceText.RepoRoot(), "apps", "slate-windows", "tests", UnitProject);
        CSharpCompilation compilation = TestEvidenceCompilation.LoadUnit().Compilation;
        Assert.Equal(UnitProject, compilation.AssemblyName);
        (string File, SyntaxTree Tree)[] sources = SourcesOf(compilation, root);
        Assert.True(sources.Any(source => !source.File.Contains(':', StringComparison.Ordinal)), $"premise: the recorded compilation of {UnitProject} has sources under {root}");
        return (compilation, sources);
    }

    /// <summary>Every source <paramref name="compilation"/> compiled, those generated under
    /// <c>obj</c> and those linked from outside the project's folder included: each by its path
    /// in the project at <paramref name="root"/>, or in full when it lies outside it.</summary>
    internal static (string File, SyntaxTree Tree)[] SourcesOf(CSharpCompilation compilation, string root) =>
        [.. compilation.SyntaxTrees
            .Select(tree => (File: SourceName(root, tree.FilePath), Tree: tree))
            .OrderBy(source => source.File, StringComparer.Ordinal)];

    private static string SourceName(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        return Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal) ? path.Replace('\\', '/') : relative;
    }

    /// <summary>A planted compilation of <paramref name="sources"/>, which must compile, with
    /// the unit project's recorded references and any <paramref name="more"/>.</summary>
    private static (CSharpCompilation Compilation, (string File, SyntaxTree Tree)[] Sources) Planted(IReadOnlyCollection<(string File, string Text)> sources, IReadOnlyCollection<MetadataReference>? more = null)
    {
        (string File, SyntaxTree Tree)[] trees = [.. sources.Select(source => (source.File, CSharpSyntaxTree.ParseText(source.Text, PlantedOptions, source.File)))];
        CSharpCompilation compilation = CSharpCompilation.Create(
            "DesktopInputPlanted",
            [.. trees.Select(source => source.Tree), CSharpSyntaxTree.ParseText(PlantedCollectionName, PlantedOptions, "DesktopInputCollection.cs")],
            [.. PlantedReferences.Value, .. more ?? []],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

        // A LibraryImport's extern is its source generator's, which a planted compilation does
        // not run, so its partial method has no implementation (CS8795). Any other error would
        // leave a row measuring nothing.
        string[] errors = [.. compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Id != "CS8795")
            .Select(diagnostic => diagnostic.ToString())];
        Assert.True(errors.Length == 0, "premise: the planted sources compile: " + string.Join("; ", errors));
        return (compilation, trees);
    }

    private static List<Site> PlantedSites(IReadOnlyCollection<(string File, string Text)> sources, IReadOnlyCollection<MetadataReference>? more = null)
    {
        (CSharpCompilation compilation, (string File, SyntaxTree Tree)[] trees) = Planted(sources, more);
        return Sites(compilation, trees);
    }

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
