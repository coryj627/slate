// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using System.Text.Json.Nodes;
using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>Two configs, field by field: the generated record's Groups is an
/// array, and a record compares an array by reference.</summary>
internal static class GraphConfigs
{
    public static byte[] InvalidUtf8(bool withBom)
    {
        byte[] preamble = withBom ? [0xEF, 0xBB, 0xBF] : [];
        return [.. preamble, .. "{\"version\":1,\"future\":\"private-config-detail-"u8.ToArray(), 0xFF, .. "\"}"u8.ToArray()];
    }

    /// <summary>W6-2 PR E: a config with the inspector's four fields — the
    /// flags with a needle, two groups in core's successive styles, the
    /// display, the forces — set away from the default's.</summary>
    public static GraphConfig WithTheInspectorsFields()
    {
        GraphGroupStyle first = SlateUniffiMethods.GraphConfigNextGroupStyle(0);
        GraphGroupStyle second = SlateUniffiMethods.GraphConfigNextGroupStyle(1);
        return SlateUniffiMethods.GraphConfigDefault() with
        {
            Filters = new GraphFilterConfig(IncludeAttachments: true, IncludeGhosts: false, OrphansOnly: true, NameQuery: "hub"),
            Groups = [new GraphGroup("note", first.ColorToken, first.RingStyle), new GraphGroup("hub", second.ColorToken, second.RingStyle)],
            Display = new GraphDisplay(Arrows: false, TextFadeZoom: 1.5, NodeSizeMultiplier: 2.0, LinkThickness: 3.0),
            Forces = new GraphForcesConfig(Center: 0.25, Repel: 0.5, Link: 0.75, LinkDistance: 1.0),
        };
    }

    public static void AssertEqual(GraphConfig expected, GraphConfig actual)
    {
        Assert.Equal(expected.Filters, actual.Filters);
        Assert.Equal(expected.Groups, actual.Groups);
        Assert.Equal(expected.Display, actual.Display);
        Assert.Equal(expected.Forces, actual.Forces);
        Assert.Equal(expected.Mode, actual.Mode);
        Assert.Equal(expected.ConnectionsDepth, actual.ConnectionsDepth);
        Assert.Equal(expected.Verbosity, actual.Verbosity);
    }
}

/// <summary>
/// W6-2 PR C (#746), contract C-10: the host I/O over core's codec — the
/// mac's <c>GraphConfigTests</c>' Windows twin. Term W7's decode arms on
/// the read; the throwing existing-read, core's merge and the atomic move
/// on the write.
/// </summary>
public sealed class GraphConfigStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"slate-graph-store-{Guid.NewGuid():N}");

    public GraphConfigStoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string ConfigPath => Path.Combine(_root, ".slate", GraphConfigStore.FileName);

    /// <summary>Term W7 (IPG-8): a file that EXISTS but cannot be read is
    /// the UNREADABLE arm — the default, NOT writable, untouched — and the
    /// classification is the read's own answer, never an existence probe.
    /// `File.Exists` answers false for a path it cannot stat, and the store
    /// then handed back a WRITABLE default whose save overwrote a config it
    /// had never read. A directory at the file's path is that shape exactly:
    /// the probe says false, the read throws.</summary>
    [Fact]
    public void AnUnreadableFileIsNotTheMissingArmAndIsNeverOverwritten()
    {
        string path = Path.Combine(_root, ".slate", GraphConfigStore.FileName);
        Directory.CreateDirectory(path);
        Assert.False(File.Exists(path), "the probe must say false for this arrangement to be the one IPG-8 names");
        var store = new GraphConfigStore(_root);

        GraphConfigLoad load = store.Read();
        Assert.False(load.Writable, "an unreadable config must not be writable");
        Assert.NotNull(load.Failure);
        Assert.Equal(SlateUniffiMethods.GraphConfigDefault(), load.Config);

        // And the write REFUSES at the READ — before it encodes anything or
        // touches the disk. The refusal must be the read's own failure, not
        // a later collision: an existence-probe gate reaches the atomic
        // replace, which fails too, but only after writing a temporary file
        // it then leaves behind.
        IOException refusal = Assert.Throws<IOException>(
            () => store.Write(SlateUniffiMethods.GraphConfigDefault() with { ConnectionsDepth = 3 }));
        // The anchored store's refusal to open the existing file: the read's own.
        Assert.Equal("Could not safely open a vault store file.", refusal.Message);
        Assert.True(Directory.Exists(path), "the write destroyed the target it could not read");
        Assert.Empty(Directory.EnumerateFileSystemEntries(path));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void AMissingFileReadsTheDefaultAndWrites()
    {
        var store = new GraphConfigStore(_root);
        Assert.Equal(ConfigPath, store.FilePath);
        GraphConfigLoad load = store.Read();
        GraphConfigs.AssertEqual(SlateUniffiMethods.GraphConfigDefault(), load.Config);
        Assert.True(load.Writable);
        Assert.Null(load.Failure);
        Assert.False(File.Exists(ConfigPath), "a read never writes");

        GraphConfig terse = load.Config with { Verbosity = GraphVerbosity.Terse };
        store.Write(terse);
        Assert.True(File.Exists(ConfigPath), ".slate created, the file written");
        GraphConfigs.AssertEqual(terse, store.Read().Config);
    }

    [Fact]
    public void EachDecodeFailureReadsTheDefaultReadOnlyAndRefusesEveryLaterSave()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        var store = new GraphConfigStore(_root);
        foreach (string text in new[] { "not json", "[1, 2]", "{\"version\": 999999}" })
        {
            File.WriteAllText(ConfigPath, text);
            GraphConfigLoad load = store.Read();
            GraphConfigs.AssertEqual(SlateUniffiMethods.GraphConfigDefault(), load.Config);
            Assert.False(load.Writable, text);
            Assert.NotNull(load.Failure);
            Assert.Equal(text, File.ReadAllText(ConfigPath));
            // The preferences over such a store refuse every save (Term W7).
            PumpedDispatcher.Run(() =>
            {
                var preferences = new GraphPreferencesViewModel(_root, new GraphConfigWriter(), store);
                Assert.False(preferences.IsWritable);
                Assert.Equal(GraphVerbosity.Standard, preferences.Verbosity);
                preferences.SetNameQuery("hub");
                preferences.ScheduleSave();
                Assert.Equal(2, preferences.RefusedForTests);
                Assert.False(preferences.HasPendingForTests);
                preferences.Shutdown();
            });
            Assert.Equal(text, File.ReadAllText(ConfigPath));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidUtf8RemainsReadOnlyAndUnchanged(bool withBom)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        byte[] original = GraphConfigs.InvalidUtf8(withBom);
        File.WriteAllBytes(ConfigPath, original);
        var store = new GraphConfigStore(_root);

        GraphConfigLoad load = store.Read();
        GraphConfigs.AssertEqual(SlateUniffiMethods.GraphConfigDefault(), load.Config);
        Assert.False(load.Writable);
        Assert.NotNull(load.Failure);
        PumpedDispatcher.Run(() =>
        {
            var preferences = new GraphPreferencesViewModel(_root, new GraphConfigWriter(), store);
            preferences.SetNameQuery("changed");
            preferences.Shutdown();
            Assert.False(preferences.HasPendingForTests);
            Assert.Equal(0, preferences.OutstandingForTests);
        });

        Assert.Throws<DecoderFallbackException>(() => store.Write(load.Config));
        Assert.Equal(original, File.ReadAllBytes(ConfigPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(ConfigPath)!, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ValidUtf8WithOrWithoutABomPreservesUnicode(bool withBom)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        GraphConfig config = SlateUniffiMethods.GraphConfigDefault();
        config = config with { Filters = config.Filters with { NameQuery = "café 日本語" } };
        File.WriteAllText(ConfigPath, SlateUniffiMethods.GraphConfigEncode(config, null), new UTF8Encoding(withBom));
        var store = new GraphConfigStore(_root);

        GraphConfigLoad loaded = store.Read();
        Assert.True(loaded.Writable);
        GraphConfigs.AssertEqual(config, loaded.Config);
        GraphConfig changed = loaded.Config with { Verbosity = GraphVerbosity.Terse };
        store.Write(changed);
        GraphConfigs.AssertEqual(changed, store.Read().Config);
    }

    [Theory]
    // WB-28 PR 2: the read goes through the anchored store, whose open
    // failures are IOException (a folder at the file's name included).
    [InlineData("unreadable", "GraphConfigReadFailed", "IOException")]
    [InlineData("invalid-utf8", "GraphConfigReadFailed", "DecoderFallbackException")]
    [InlineData("unparseable", "GraphConfigDecodeFailed", "Unparseable")]
    [InlineData("newer-version", "GraphConfigDecodeFailed", "NewerVersion")]
    public void ReadFailuresReachTheHostLogWithoutPrivateDetails(string failure, string eventName, string exceptionType)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        switch (failure)
        {
            case "unreadable":
                Directory.CreateDirectory(ConfigPath);
                break;
            case "invalid-utf8":
                File.WriteAllBytes(ConfigPath, GraphConfigs.InvalidUtf8(withBom: true));
                break;
            case "unparseable":
                File.WriteAllText(ConfigPath, "private-config-detail");
                break;
            case "newer-version":
                File.WriteAllText(ConfigPath, "{\"version\":999999,\"future\":\"private-config-detail\"}");
                break;
        }

        using var output = new StringWriter();
        TextWriter original = Console.Error;
        try
        {
            Console.SetError(output);
            Assert.False(new GraphConfigStore(_root).Read().Writable);
        }
        finally
        {
            Console.SetError(original);
        }

        string logged = output.ToString();
        Assert.Equal($"SlateWindows.{eventName} ({exceptionType}){Environment.NewLine}", logged);
        Assert.DoesNotContain(_root, logged, StringComparison.Ordinal);
        Assert.DoesNotContain("private-config-detail", logged, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnreadableExistingFileRefusesTheWrite()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        var store = new GraphConfigStore(_root);
        store.Write(SlateUniffiMethods.GraphConfigDefault());
        string before = File.ReadAllText(ConfigPath);
        // Held open with no sharing: the existing read throws, and the write
        // refuses rather than clobbering.
        using (var hold = new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(() => store.Write(SlateUniffiMethods.GraphConfigDefault() with { Verbosity = GraphVerbosity.Terse }));
        }
        Assert.Equal(before, File.ReadAllText(ConfigPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(ConfigPath)!, "*.tmp"));
        // The read failing on its own — the file replaceable but not
        // readable (the mac's finding 2): refused, never treated as missing.
        store.ReadExistingForTests = _ => throw new IOException("unreadable");
        Assert.Throws<IOException>(() => store.Write(SlateUniffiMethods.GraphConfigDefault() with { Verbosity = GraphVerbosity.Verbose }));
        Assert.Equal(before, File.ReadAllText(ConfigPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(ConfigPath)!, "*.tmp"));
        store.ReadExistingForTests = null;
        store.Write(SlateUniffiMethods.GraphConfigDefault() with { Verbosity = GraphVerbosity.Verbose });
        Assert.Equal(GraphVerbosity.Verbose, store.Read().Config.Verbosity);
    }

    [Fact]
    public void TheWrittenBytesAreCoresCanonicalTextWithAnUnknownKeyPreserved()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        var store = new GraphConfigStore(_root);
        // A file a newer Slate — or a human — put a key into.
        JsonObject root = JsonNode.Parse(SlateUniffiMethods.GraphConfigEncode(SlateUniffiMethods.GraphConfigDefault(), null))!.AsObject();
        root["future"] = 42;
        string existing = root.ToJsonString();
        File.WriteAllText(ConfigPath, existing);

        GraphConfig changed = SlateUniffiMethods.GraphConfigDefault() with { Verbosity = GraphVerbosity.Verbose };
        store.Write(changed);

        string written = File.ReadAllText(ConfigPath);
        Assert.Equal(SlateUniffiMethods.GraphConfigEncode(changed, existing), written);
        Assert.Contains("\"future\"", written, StringComparison.Ordinal);
        GraphConfigs.AssertEqual(changed, store.Read().Config);
    }

    /// <summary>W6-2 PR E (E-10): the inspector's four fields — the flags,
    /// the groups, the display, the forces — round-trip through the store
    /// as core's canonical text.</summary>
    [Fact]
    public void TheInspectorsFourFieldsRoundTripThroughTheStore()
    {
        var store = new GraphConfigStore(_root);
        GraphConfig changed = GraphConfigs.WithTheInspectorsFields();
        store.Write(changed);
        Assert.Equal(SlateUniffiMethods.GraphConfigEncode(changed, null), File.ReadAllText(ConfigPath));
        GraphConfigs.AssertEqual(changed, store.Read().Config);
    }

    /// <summary>WB-12 (#1475 bullet 1): the write is anchored to the root as
    /// it is now. After the vault folder is renamed under an open store, the
    /// write throws a <see cref="DirectoryNotFoundException"/> (the app's own
    /// type, derived from it, since PR 46-19c; the writer logs it) and nothing
    /// is recreated at the old path: main's
    /// <c>Directory.CreateDirectory</c> rebuilt the old root and its
    /// <c>.slate</c> there.</summary>
    [Fact]
    public void AWriteAfterTheVaultRootIsGoneRefusesAndRecreatesNothing()
    {
        var store = new GraphConfigStore(_root);
        store.Write(SlateUniffiMethods.GraphConfigDefault());
        string moved = _root + "-moved";
        Directory.Move(_root, moved);
        try
        {
            Assert.ThrowsAny<DirectoryNotFoundException>(
                () => store.Write(SlateUniffiMethods.GraphConfigDefault() with { ConnectionsDepth = 3 }));
            Assert.False(Directory.Exists(_root), "the write recreated the renamed vault's old root");
            Assert.Equal(
                SlateUniffiMethods.GraphConfigDefault().ConnectionsDepth,
                new GraphConfigStore(moved).Read().Config.ConnectionsDepth);
        }
        finally
        {
            Directory.Move(moved, _root);
        }
    }

    [Fact]
    public void TheTargetIsNeverTorn()
    {
        var store = new GraphConfigStore(_root);
        for (int i = 0; i < 5; i++)
        {
            // The needle: a field core does not clamp (the depth clamps to 1..3).
            store.Write(SlateUniffiMethods.GraphConfigDefault() with { Filters = SlateUniffiMethods.GraphConfigDefault().Filters with { NameQuery = $"n{i}" } });
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(ConfigPath)!, "*.tmp"));
            Assert.Equal($"n{i}", store.Read().Config.Filters.NameQuery);
        }
    }
}
