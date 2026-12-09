// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
/// It reads the unit project's own sources by symbol, on the compilation its build recorded
/// (<see cref="TestEvidenceCompilation"/>). A site is any reference to a method that imports one
/// of <see cref="DesktopCalls"/>: a call, a method group or the address of one. A method imports
/// a call when the compiler reads a <c>DllImport</c> on it (an <c>extern</c> method or local
/// function, in the project or in an assembly it references) or it carries
/// <c>LibraryImport</c>, under the entry point the attribute gives, however that is written (a
/// literal, a constant, <c>nameof</c>, parentheses, an alias of the attribute), or else under
/// its own name. <c>SystemParametersInfo</c> is a site where its action, the argument of its
/// first parameter however the call orders or names its arguments, is the constant
/// SPI_SETFOREGROUNDLOCKTIMEOUT or is no constant, and where it is referenced without a call;
/// a call with any other constant action (reading the time-out) is not a site.
/// </para>
/// <para>
/// A site belongs to the test class xUnit runs it in, named in full with its namespace: the
/// innermost enclosing type that declares a test method (one whose attribute is an
/// <c>IFactAttribute</c>, in any part of the type or in its base types), or else the outermost
/// type, so a nested test class is its own class and a nested helper is its outer class's. That
/// class is in the collection when its symbol carries <c>Xunit.CollectionAttribute</c> with the
/// collection's name as its constant argument. Any other form (<c>Collection(typeof(...))</c>,
/// the generic attribute, a base class's attribute) reads as outside, so the census fails
/// rather than passes. Every class of the collection must make a site: a fact that needs only
/// the shell's real activation (the lead's ruling 2 on #2113) shares a class with one, as
/// <c>EditorPopoverAnotherAppTests</c>' facts do.
/// </para>
/// <para>
/// What it does not see: an entry point resolved at run time (<c>NativeLibrary.GetExport</c>,
/// <c>GetProcAddress</c>) or a call through COM; a managed method of another assembly that
/// injects input without being an import itself, the product's included, whose one foreground
/// call (<c>ModalPromptNative.SetForegroundWindow</c>) uses the right and grants none; and a
/// helper of a collection class that injects input, called from a class outside the collection
/// (#1955). It needs the inputs the build recorded: a source changed after the build fails it
/// with the rebuild instruction. The collection and the orderer are read by reflection, so the
/// census builds, and fails, on a tree that has neither.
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

    /// <summary>The names of the desktop imports each referenced assembly declares, by its
    /// path: read once, since every compilation here references the same files.</summary>
    private static readonly ConcurrentDictionary<string, string[]> ReferencedImports = new(StringComparer.OrdinalIgnoreCase);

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
            "These inject input or set the desktop's foreground from a class outside DesktopInputCollection. After "
            + "them the test process may set the foreground, and every later fact's window takes it as it takes the "
            + "keys (#2113). Put the class in [Collection(DesktopInputCollection.Name)], which runs last: "
            + string.Join(", ", outside));

        string[] idle = Idle(compilation, sources, sites);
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

    /// <summary>The routes the diff red team (T2 to T4) and Codex's first round on #2113 named:
    /// the census reads each planted route as exactly its sites, each of its call and on the side
    /// of the collection the row says.</summary>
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
    /// call, with the test class it runs in.</summary>
    internal static List<Site> Sites(CSharpCompilation compilation, IReadOnlyCollection<(string File, SyntaxTree Tree)> sources)
    {
        HashSet<string> names = ImportNames(compilation);
        var sites = new List<Site>();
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
                sites.Add(new Site(
                    file,
                    type?.ToDisplayString() ?? "<none>",
                    name.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                    call,
                    type is not null && InTheCollection(type)));
            }
        }

        return sites;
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

    /// <summary>The names of every method <paramref name="compilation"/> can refer to that
    /// imports a desktop call: its own <c>extern</c> and <c>partial</c> methods and <c>extern</c>
    /// local functions (an import is one or the other), and the imports of the assemblies it
    /// references.</summary>
    private static HashSet<string> ImportNames(CSharpCompilation compilation)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel? model = null;
            foreach (SyntaxNode declaration in tree.GetRoot().DescendantNodes()
                .Where(node => node is MethodDeclarationSyntax or LocalFunctionStatementSyntax))
            {
                SyntaxTokenList modifiers = declaration is MethodDeclarationSyntax method ? method.Modifiers : ((LocalFunctionStatementSyntax)declaration).Modifiers;
                if (!modifiers.Any(SyntaxKind.ExternKeyword) && !modifiers.Any(SyntaxKind.PartialKeyword))
                {
                    continue;
                }

                model ??= compilation.GetSemanticModel(tree);
                if (model.GetDeclaredSymbol(declaration) is IMethodSymbol symbol && DesktopCallOf(symbol) is not null)
                {
                    names.Add(symbol.Name);
                }
            }
        }

        foreach (MetadataReference reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly)
            {
                names.UnionWith(ReferencedImports.GetOrAdd(
                    reference.Display ?? assembly.Identity.GetDisplayName(),
                    _ => [.. ImportsIn(assembly.GlobalNamespace).Distinct(StringComparer.Ordinal)]));
            }
        }

        return names;
    }

    private static IEnumerable<string> ImportsIn(INamespaceOrTypeSymbol container)
    {
        foreach (ISymbol member in container.GetMembers())
        {
            if (member is INamespaceOrTypeSymbol nested)
            {
                foreach (string name in ImportsIn(nested))
                {
                    yield return name;
                }
            }
            else if (member is IMethodSymbol method && DesktopCallOf(method) is not null)
            {
                yield return method.Name;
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

    /// <summary>The unit project's compilation as its build recorded it, and its own sources
    /// (not <c>bin</c> or <c>obj</c>), by their paths in the project.</summary>
    private static (CSharpCompilation Compilation, (string File, SyntaxTree Tree)[] Sources) ProjectSources()
    {
        string root = Path.Combine(SourceText.RepoRoot(), "apps", "slate-windows", "tests", UnitProject);
        CSharpCompilation compilation = Assert.Single(TestEvidenceCompilation.Projects, project => project.Compilation.AssemblyName == UnitProject).Compilation;
        (string File, SyntaxTree Tree)[] sources = [.. compilation.SyntaxTrees
            .Select(tree => (File: Path.GetRelativePath(root, tree.FilePath).Replace('\\', '/'), Tree: tree))
            .Where(source => !Path.IsPathRooted(source.File)
                && !source.File.StartsWith("../", StringComparison.Ordinal)
                && !source.File.Split('/').Any(segment => segment is "bin" or "obj"))
            .OrderBy(source => source.File, StringComparer.Ordinal)];
        Assert.True(sources.Length > 0, $"premise: the recorded compilation of {UnitProject} has sources under {root}");
        return (compilation, sources);
    }

    /// <summary>A planted compilation of <paramref name="sources"/>, which must compile.</summary>
    private static (CSharpCompilation Compilation, (string File, SyntaxTree Tree)[] Sources) Planted(IReadOnlyCollection<(string File, string Text)> sources)
    {
        (string File, SyntaxTree Tree)[] trees = [.. sources.Select(source => (source.File, CSharpSyntaxTree.ParseText(source.Text, PlantedOptions, source.File)))];
        CSharpCompilation compilation = CSharpCompilation.Create(
            "DesktopInputPlanted",
            [.. trees.Select(source => source.Tree), CSharpSyntaxTree.ParseText(PlantedCollectionName, PlantedOptions, "DesktopInputCollection.cs")],
            PlantedReferences.Value,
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

    private static List<Site> PlantedSites(IReadOnlyCollection<(string File, string Text)> sources)
    {
        (CSharpCompilation compilation, (string File, SyntaxTree Tree)[] trees) = Planted(sources);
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
