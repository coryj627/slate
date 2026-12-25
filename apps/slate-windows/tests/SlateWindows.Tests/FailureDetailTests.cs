// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>Plan 47 CB-15a (#1890): <c>FailureDetail.Of</c>, the shell's one
/// reader of an exception's Message (ShellFailureDetailCensus), says core's
/// detail for a vault error and never the binding's field dump
/// (<c>@message=</c>, <c>@path=</c>), and any other exception's own message.
/// Each vault oracle is the literal core's <c>vault_error_detail</c> writes.
/// CB-15c adds the binding's other error kinds, each read by its typed
/// fields, and the aggregate, read through its inner failures. CB-46
/// (PR 46-19c) has a Win32 failure say the system's text, which leaves out
/// the path .NET's message names.</summary>
public sealed class FailureDetailTests
{
    /// <summary>A binding field token: a uniffi exception's Message, never
    /// core's sentence.</summary>
    private const string FieldToken = @"@\w+=";

    [Theory]
    [InlineData("Io", "The device is not ready.")]
    [InlineData("DestinationExists", "Something named sub/a.md already exists there.")]
    [InlineData("InvalidPath", "Invalid path sub/Untitled Folder: \"sub\" is not a folder, so no folder was created")]
    [InlineData("InvalidQuery", "\"#\" is not a valid tag.")]
    [InlineData("TrashConfirmationChanged", "Files changed or Trash confirmation expired. Request deletion again")]
    [InlineData("SavedButUnindexed", "Saved, but not indexed yet: the index was busy. It will appear after the next scan.")]
    public void AVaultErrorSaysCoresDetailAndNoFieldDump(string variant, string detail)
    {
        VaultException failure = variant switch
        {
            "Io" => new VaultException.Io("The device is not ready."),
            "DestinationExists" => new VaultException.DestinationExists("sub/a.md"),
            "InvalidPath" => new VaultException.InvalidPath(
                "sub/Untitled Folder", "\"sub\" is not a folder, so no folder was created"),
            "InvalidQuery" => new VaultException.InvalidQuery("\"#\" is not a valid tag."),
            "TrashConfirmationChanged" => new VaultException.TrashConfirmationChanged(
                "Files changed or Trash confirmation expired. Request deletion again"),
            "SavedButUnindexed" => new VaultException.SavedButUnindexed("0123abcd", "the index was busy."),
            _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, "no such case"),
        };

        string said = FailureDetail.Of(failure);

        Assert.Equal(detail, said);
        Assert.DoesNotMatch(FieldToken, said);
    }

    [Fact]
    public void AnyOtherExceptionSaysItsOwnMessage() =>
        Assert.Equal(
            "The process cannot access the file because it is being used by another process.",
            FailureDetail.Of(new IOException(
                "The process cannot access the file because it is being used by another process.")));

    /// <summary>Plan 47 CB-15c (#1890, Call 9): core renders only the vault
    /// error, and every other error kind the binding declares dumps its
    /// fields in its Message. The helper reads each by its typed fields, so
    /// none of them can put a dump into text through it.</summary>
    private static void AssertSays(string detail, Exception failure)
    {
        string said = FailureDetail.Of(failure);

        Assert.Equal(detail, said);
        Assert.DoesNotMatch(FieldToken, said);
    }

    /// <summary>A command's action failure says the failure's own words, as
    /// the palette reads them.</summary>
    [Fact]
    public void ACommandActionFailureSaysItsMessageAndNoFieldDump() =>
        AssertSays("the vault exploded", new CommandException.ActionFailed("the vault exploded"));

    /// <summary>An unknown command says core's palette sentence for it, the
    /// one the palette speaks (PaletteCommandNotFound).</summary>
    [Fact]
    public void AnUnknownCommandSaysCoresSentenceAndNoFieldDump() =>
        AssertSays("Command not found: palette.missing", new CommandException.UnknownId("palette.missing"));

    /// <summary>The helper reads the command and hot exit errors variant by
    /// variant. A variant the binding adds would fall to the last arm and
    /// dump its fields, so the variant sets are pinned: a new one fails here
    /// before a reader can meet it. (GraphSearchFailureDetailTests pins the
    /// graph config's.)</summary>
    [Fact]
    public void TheCommandAndHotExitErrorsHaveTheVariantsTheHelperReads()
    {
        Assert.Equal(
            ["ActionFailed", "UnknownId"],
            typeof(CommandException).GetNestedTypes().Where(type => type.IsSubclassOf(typeof(CommandException)))
                .Select(type => type.Name).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["Damaged", "HeldElsewhere", "InvalidEntryId", "InvalidIncarnation", "Io"],
            typeof(HotExitException).GetNestedTypes().Where(type => type.IsSubclassOf(typeof(HotExitException)))
                .Select(type => type.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>A graph config refusal says the words the graph's own
    /// surface says for it (GraphConfigStore.Reason).</summary>
    [Theory]
    [InlineData("NewerVersion", "graph.json is a newer version (3); not downgrading")]
    [InlineData("Unparseable", "graph.json is unparseable: expected value at line 1 column 1")]
    public void AGraphConfigRefusalSaysItsReasonAndNoFieldDump(string variant, string detail) =>
        AssertSays(detail, variant switch
        {
            "NewerVersion" => new GraphConfigException.NewerVersion(3),
            "Unparseable" => new GraphConfigException.Unparseable("expected value at line 1 column 1"),
            _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, "no such case"),
        });

    /// <summary>A hot exit store refusal says core's reason fragment, the
    /// words the store's own surface says for it
    /// (HotExitStoreHost.ReasonOf).</summary>
    [Theory]
    [InlineData("Io")]
    [InlineData("InvalidEntryId")]
    [InlineData("InvalidIncarnation")]
    [InlineData("Damaged")]
    [InlineData("HeldElsewhere")]
    public void AHotExitRefusalSaysItsReasonAndNoFieldDump(string variant) =>
        AssertSays(Reason, variant switch
        {
            "Io" => new HotExitException.Io("os error 32", Reason),
            "InvalidEntryId" => new HotExitException.InvalidEntryId(Reason),
            "InvalidIncarnation" => new HotExitException.InvalidIncarnation(Reason),
            "Damaged" => new HotExitException.Damaged(Reason),
            "HeldElsewhere" => new HotExitException.HeldElsewhere(Reason),
            _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, "no such case"),
        });

    /// <summary>A hot exit store's reason fragment, as core writes one.</summary>
    private const string Reason = "the hot exit store could not be read";

    /// <summary>An aggregate says each inner failure's detail, joined by a
    /// semicolon so two details never run together: a vault error inside one
    /// says core's words, not its dump.</summary>
    [Fact]
    public void AnAggregateSaysEachInnerDetailAndNoFieldDump() =>
        AssertSays(
            "Invalid path ../out.md: escapes the vault; The device is not ready.",
            new AggregateException(
                new VaultException.InvalidPath("../out.md", "escapes the vault"),
                new IOException("The device is not ready.")));

    /// <summary>An aggregate with no inner failure has no detail to join,
    /// and says its own message rather than nothing.</summary>
    [Fact]
    public void AnEmptyAggregateSaysItsOwnMessage() =>
        Assert.Equal(new AggregateException().Message, FailureDetail.Of(new AggregateException()));

    /// <summary>ERROR_SHARING_VIOLATION: a file another process holds.</summary>
    private const int SharingViolation = 32;

    /// <summary>ERROR_ACCESS_DENIED: an open the system refused.</summary>
    private const int AccessDenied = 5;

    /// <summary>ERROR_FILE_NOT_FOUND.</summary>
    private const int FileNotFound = 2;

    /// <summary>ERROR_ALREADY_EXISTS: a name a move or a new folder
    /// needs is taken.</summary>
    private const int AlreadyExists = 183;

    /// <summary>ERROR_FILE_EXISTS: a file made new where one is.</summary>
    private const int FileExists = 80;

    /// <summary>GENERIC_READ, the access the store's own reads ask for.</summary>
    private const uint GenericRead = 0x80000000;

    /// <summary>Plan 47 CB-46 (PR 46-19c; the owner's call of 2026-12-24,
    /// "leave out the path"): a failure .NET raises for a Win32 error names
    /// the file's full path in its message. The helper says the system's
    /// text for the error's code instead: the same words, with no path. Each
    /// failure here is raised by a real operation in a temp folder, so it is
    /// built as .NET builds it.</summary>
    [Fact]
    public void AHeldFilesFailureLeavesOutItsPath()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "failure-detail-held");
        IOException failure = HeldRead(fixture.Root);

        AssertLeavesOutThePath(fixture.Root, SharingViolation, failure);
    }

    [Fact]
    public void ADeniedFilesFailureLeavesOutItsPath()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "failure-detail-denied");
        // A folder read as a file: the system refuses the open.
        UnauthorizedAccessException failure =
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllBytes(fixture.Root));

        AssertLeavesOutThePath(fixture.Root, AccessDenied, failure);
    }

    /// <summary>Two operations whose target is taken: a folder moved onto
    /// another folder, and a file made new where one is.</summary>
    [Theory]
    [InlineData("a folder moved onto another")]
    [InlineData("a file made new where one is")]
    public void AnAlreadyExistingTargetLeavesOutItsPath(string operation)
    {
        using FixtureVault fixture = FixtureVault.Create(0, "failure-detail-exists");
        string first = Path.Combine(fixture.Root, "first");
        string second = Path.Combine(fixture.Root, "second");
        IOException failure;
        int code;
        if (operation == "a folder moved onto another")
        {
            Directory.CreateDirectory(first);
            Directory.CreateDirectory(second);
            failure = Assert.Throws<IOException>(() => Directory.Move(first, second));
            code = AlreadyExists;
        }
        else
        {
            File.WriteAllText(second, "kept");
            failure = Assert.Throws<IOException>(() => new FileStream(second, FileMode.CreateNew).Dispose());
            code = FileExists;
        }

        AssertLeavesOutThePath(fixture.Root, code, failure);
    }

    /// <summary>A file .NET cannot find is named too. The app's own words for
    /// a missing file are kept (below); this failure is not one of them.</summary>
    [Fact]
    public void AFrameworkNotFoundFailureLeavesOutItsPath()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "failure-detail-missing");
        FileNotFoundException failure =
            Assert.Throws<FileNotFoundException>(() => File.ReadAllBytes(Path.Combine(fixture.Root, "missing.md")));

        AssertLeavesOutThePath(fixture.Root, FileNotFound, failure);
    }

    /// <summary>A Win32Exception carries its code in NativeErrorCode, not in
    /// its HResult, and a program that will not start names its path and its
    /// working folder. The helper says the system's text for the
    /// code.</summary>
    [Fact]
    public void AWin32FailureSaysItsSystemText()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "failure-detail-win32");
        var start = new ProcessStartInfo(Path.Combine(fixture.Root, "missing.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = fixture.Root,
        };

        Win32Exception failure = Assert.Throws<Win32Exception>(() => Process.Start(start));

        Assert.Equal(FileNotFound, failure.NativeErrorCode);
        AssertLeavesOutThePath(fixture.Root, FileNotFound, failure);
    }

    /// <summary>An ArgumentException's HResult wraps a Win32 code too
    /// (E_INVALIDARG, "The parameter is incorrect."), and its message says
    /// what was wrong, so it keeps its message: the rule takes only an I/O
    /// failure, a denied access and a Win32Exception.</summary>
    [Fact]
    public void AParameterFailureKeepsItsMessage()
    {
        ArgumentException failure = Assert.Throws<ArgumentException>(() => Path.GetFullPath("C:\\a\0b"));

        Assert.Equal(unchecked((int)0x80070057), failure.HResult);
        Assert.Equal(failure.Message, FailureDetail.Of(failure));
    }

    /// <summary>An aggregate's inner failures each leave out their
    /// path.</summary>
    [Fact]
    public void AnAggregateLeavesOutEachPath()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "failure-detail-aggregate");
        IOException held = HeldRead(fixture.Root);
        UnauthorizedAccessException denied =
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllBytes(fixture.Root));

        string said = FailureDetail.Of(new AggregateException(held, denied));

        Assert.Equal(
            $"{Marshal.GetPInvokeErrorMessage(SharingViolation)}; {Marshal.GetPInvokeErrorMessage(AccessDenied)}",
            said);
        Assert.DoesNotContain(fixture.Root, said, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A Win32 code the system has no text for says the runtime's
    /// "Unknown error (0x...)", which names no file either; the helper never
    /// falls back to the message. No operation raises an unknown code, so
    /// this failure is built by hand, the way .NET's default arm builds one:
    /// the system's text, then the path.</summary>
    [Fact]
    public void AnUnknownWin32CodeSaysTheSystemsUnknownText()
    {
        var failure = new IOException(@"Unknown error (0xffff) : 'C:\Vault\note.md'.", unchecked((int)0x8007FFFF));

        Assert.Equal("Unknown error (0xffff)", FailureDetail.Of(failure));
    }

    /// <summary>The app's own not-found failures keep their words. The
    /// framework's FileNotFoundException and DirectoryNotFoundException carry
    /// a Win32 code by default, which the rule would say in their place, so
    /// the app throws types of its own derived from them, and a catch of the
    /// framework type still takes one. The vault root's is raised by the
    /// root's real open, by path, of a folder that is gone.</summary>
    [Fact]
    public void TheVaultRootGoneKeepsItsWords()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "failure-detail-root-gone");
        using VaultRootAnchor anchor = VaultRootAnchor.ByPathForTests(Path.Combine(fixture.Root, "gone"));

        DirectoryNotFoundException failure = Assert.ThrowsAny<DirectoryNotFoundException>(() => anchor.OpenRoot());

        Assert.Equal("AppDirectoryNotFoundException", failure.GetType().Name);
        Assert.Equal("The vault root is gone.", FailureDetail.Of(failure));
    }

    /// <summary>The vault store's missing child. No public operation reaches
    /// that throw while the store holds its .slate folder, whose sharing keeps
    /// it from going, so the store's own open of a child is invoked through
    /// reflection, on a real store, for a file that is not there: the native
    /// open answers "not found" and the throw site runs.</summary>
    [Fact]
    public void AMissingStoreChildKeepsItsWords()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "failure-detail-child");
        using VaultRootAnchor anchor = VaultRootAnchor.ByPathForTests(fixture.Root);
        using AnchoredVaultStore store = AnchoredVaultStore.Open(anchor, createDirectory: true)
            ?? throw new InvalidOperationException("premise: the store opens .slate in the fixture.");
        MethodInfo openChild = typeof(AnchoredVaultStore).GetMethod("OpenChild", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("premise: AnchoredVaultStore opens a child through OpenChild.");
        object?[] arguments = ["missing.json", GenericRead, FileShare.Read, FileMode.Open, 0u];

        FileNotFoundException failure = Assert.ThrowsAny<FileNotFoundException>(
            () => openChild.Invoke(store, BindingFlags.DoNotWrapExceptions, binder: null, arguments, culture: null));

        Assert.Equal("AppFileNotFoundException", failure.GetType().Name);
        Assert.Equal("Vault store child does not exist.", FailureDetail.Of(failure));
    }

    /// <summary>A read of a file this thread holds shared with nothing: the
    /// sharing violation .NET raises, from the hold HeldVaultStoreFileTests
    /// takes, with no wait.</summary>
    private static IOException HeldRead(string folder)
    {
        string path = Path.Combine(folder, "held.json");
        File.WriteAllText(path, "{}");
        using var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        return Assert.Throws<IOException>(() => File.ReadAllBytes(path));
    }

    /// <summary>The helper's detail for a failure .NET raised with the
    /// folder's path in its message: the system's text for
    /// <paramref name="code"/>, and nothing of the folder.</summary>
    private static void AssertLeavesOutThePath(string folder, int code, Exception failure)
    {
        Assert.Contains(folder, failure.Message, StringComparison.OrdinalIgnoreCase);
        string said = FailureDetail.Of(failure);

        Assert.Equal(Marshal.GetPInvokeErrorMessage(code), said);
        Assert.DoesNotContain(folder, said, StringComparison.OrdinalIgnoreCase);
    }
}
