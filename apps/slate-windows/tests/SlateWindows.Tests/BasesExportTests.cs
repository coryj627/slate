// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Bases;
using SlateWindows.Tests.Support;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// WB-12 (#1508, WD5): a Bases export saved inside the open vault is written
/// through core, as the session's own write. The destination is observed on
/// disk before the app asks to replace it, and the publication is bound to
/// that observation: created exclusively when it was absent, never replaced
/// when it could not be observed, and, when it was present and the reader
/// said yes, read again and saved under the hash that read found (plan 47
/// CB-46; core re-reads the disk bytes in its writer lock). Every refusal
/// leaves the newer bytes on disk. Outside the vault the export writes the
/// file directly, after the same question.
/// </summary>
/// <remarks>"Rewritten" is <see cref="File.WriteAllBytes"/> with different
/// bytes, outside the session. The workspace runs headless, so each step's
/// worker runs inline, in order.</remarks>
public sealed class BasesExportTests : IDisposable
{
    private const string StatusBase =
        "views:\n  - type: table\n    name: Main\n    order:\n      - file.name\n      - note.status\n";

    private static readonly byte[] Theirs = "written by someone else\n"u8.ToArray();

    /// <summary>#2255: a view the engine cannot run. The full-text index
    /// refuses a bare AND, a pushed-down conjunct, so the view's error names
    /// no row.</summary>
    private const string SearchBase =
        "views:\n  - type: table\n    name: Search\n    filters: 'file.matches(\"AND\")'\n    order:\n      - file.name\n";

    /// <summary>#2255: the engine's words for <see cref="SearchBase"/>: the
    /// function, then core's sentence (FILE_MATCHES_REFUSED in core's
    /// tests/bases_engine.rs).</summary>
    private const string Refused = "file.matches: Check the quotes, symbols and operators in your search.";

    /// <summary>#2255: a view the engine runs that matches no note.</summary>
    private const string NowhereBase =
        "views:\n  - type: table\n    name: Nowhere\n    filters: 'file.inFolder(\"Nowhere\")'\n    order:\n      - file.name\n";

    private readonly string _root;
    private readonly VaultSession _session;
    private readonly List<A11yEvent> _announced = [];
    private readonly List<string> _confirmed = [];

    public BasesExportTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"slate-windows-bases-export-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "note0.md"), "---\nstatus: todo\n---\n\n# note0\n");
        File.WriteAllText(Path.Combine(_root, "note1.md"), "---\nstatus: done\n---\n\n# note1\n");
        File.WriteAllText(Path.Combine(_root, "Status.base"), StatusBase);
        _session = VaultSession.OpenFilesystem(_root);
        Scan();
    }

    public void Dispose()
    {
        _session.Dispose();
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

    /// <summary>#1508: with the real watcher live, an export into the vault
    /// is the session's own write, so the watch hears it as an echo: one
    /// sentence ("Exported."), no Watcher rescan, no call to another
    /// listener, and the tree lists the file. Main's direct write made the
    /// watcher's "Files refreshed. 1 new or changed, 0 removed." follow it.
    /// The sentinel written last proves the watch was live throughout.</summary>
    [Fact]
    public void AnExportInsideTheVaultIsAnEchoAndSpeaksOnce() => StaThread.Run(() =>
    {
        using IDisposable watcher = VaultWatcherSwitch.Lift();
        using var h = new RescanTests.Harness(
            "bases-export-echo",
            ("note0.md", "---\nstatus: todo\n---\n\n# note0\n"),
            ("Status.base", StatusBase));
        var outside = new EventRecorder();
        _ = h.Lifecycle.SessionForTests!.RegisterEventListener(outside);
        h.Workspace.OpenPath("Status.base");
        h.Workspace.PickBasesExportDestination = (_, _) => Path.Combine(h.Root, "export.md");
        int scans = h.ScanCalls;
        h.Events.Clear();

        h.Workspace.BasesExportMarkdownCommand.Execute(null);
        // Past core's quiet window and its spacing: a watch that heard the
        // export as someone else's would have called by now.
        h.Context.Await(Task.Delay(TimeSpan.FromSeconds(10)), "the watcher's quiet window");
        h.Settle();

        Assert.Single(h.Events, e => e is A11yEvent.BasesViewExported);
        Assert.DoesNotContain(h.Events, e => e is A11yEvent.VaultRescanFinished
            or A11yEvent.VaultRescanIncomplete
            or A11yEvent.BasesViewExportFailed);
        Assert.Equal(0, outside.ExternalChanges);
        Assert.Equal(scans, h.ScanCalls);
        Assert.Contains(h.Sidebar.RootNodes, node => node.Path == "export.md");

        h.Write("sentinel.md", "# Sentinel\n");
        h.Context.RunUntil(() => outside.ExternalChanges > 0, "the watch hearing the sentinel");
    }, TimeSpan.FromSeconds(120), "STA test body timed out.");

    [Theory]
    [InlineData("md")]
    [InlineData("csv")]
    public void AnExportOverAnExistingVaultFileReplacesIt(string extension)
    {
        string target = Seed($"export.{extension}", "old export\n"u8.ToArray());
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        string expected = ExpectedText(workspace, extension);

        Export(workspace, extension);

        Assert.Equal(expected, File.ReadAllText(target));
        Assert.Single(_announced, e => e is A11yEvent.BasesViewExported);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExportFailed);
        Assert.Equal([target], _confirmed);
    }

    /// <summary>Plan 47 CB-46 (census PublishBasesExport; owner,
    /// 2026-12-24): the reader's yes replaces the file as it is after the
    /// question. Bytes rewritten while the question was up are replaced, and
    /// the export is said once. Main published under the hash read before
    /// the question, and core refused it.</summary>
    [Fact]
    public void AnExportWhoseDestinationChangedDuringTheConfirmationReplacesIt()
    {
        string target = Seed("export.md", "old export\n"u8.ToArray());
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        string expected = ExpectedText(workspace, "md");
        workspace.ConfirmBasesExportOverwrite = path =>
        {
            _confirmed.Add(path);
            File.WriteAllBytes(target, Theirs);
            return true;
        };

        Export(workspace, "md");

        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExportFailed);
        Assert.Single(_announced, e => e is A11yEvent.BasesViewExported);
        Assert.Equal(expected, File.ReadAllText(target));
        Assert.Equal([target], _confirmed);
    }

    /// <summary>Plan 47 CB-46 guard: a destination removed while the
    /// question was up is not made again, and the export is refused with
    /// the existing words.</summary>
    [Fact]
    public void AnExportWhoseDestinationWasRemovedDuringTheConfirmationIsRefused()
    {
        string target = Seed("export.md", "old export\n"u8.ToArray());
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        workspace.ConfirmBasesExportOverwrite = path =>
        {
            _confirmed.Add(path);
            File.Delete(target);
            return true;
        };

        Export(workspace, "md");

        Assert.False(File.Exists(target), "the export made the removed destination again");
        A11yEvent.BasesViewExportFailed failed = Assert.IsType<A11yEvent.BasesViewExportFailed>(
            Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed));
        Assert.Equal("the file changed after you confirmed replacing it; nothing was replaced", failed.Detail);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
    }

    /// <summary>Plan 47 CB-46 guard: a destination rewritten while the
    /// question was up into bytes that are not UTF-8 is never replaced, and
    /// the export is refused with the existing words.</summary>
    [Fact]
    public void AnExportWhoseDestinationTurnedUnreadableDuringTheConfirmationIsRefused()
    {
        byte[] invalid = [0xFF, 0xFE, 0x00];
        string target = Seed("export.md", "old export\n"u8.ToArray());
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        workspace.ConfirmBasesExportOverwrite = path =>
        {
            _confirmed.Add(path);
            File.WriteAllBytes(target, invalid);
            return true;
        };

        Export(workspace, "md");

        Assert.Equal(invalid, File.ReadAllBytes(target));
        A11yEvent.BasesViewExportFailed failed = Assert.IsType<A11yEvent.BasesViewExportFailed>(
            Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed));
        Assert.Equal("the file changed after you confirmed replacing it; nothing was replaced", failed.Detail);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
    }

    /// <summary>Plan 47 CB-46 guard (Codex round 1): a folder swapped for a
    /// junction while the question was up leaves no file the reader agreed
    /// to replace. A/export.md is confirmed; during the question A moves
    /// aside and a junction named A points at B, whose export.md holds other
    /// bytes. The export is refused with the existing words and writes
    /// nothing: B's file and the moved file keep their bytes.</summary>
    [Fact]
    public void AnExportWhoseFolderBecameAJunctionDuringTheConfirmationIsRefused()
    {
        byte[] old = "old export\n"u8.ToArray();
        Directory.CreateDirectory(Path.Combine(_root, "A"));
        Directory.CreateDirectory(Path.Combine(_root, "B"));
        File.WriteAllBytes(Path.Combine(_root, "B", "export.md"), Theirs);
        string target = Seed(Path.Combine("A", "export.md"), old);
        string junction = Path.Combine(_root, "A");
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        workspace.ConfirmBasesExportOverwrite = path =>
        {
            _confirmed.Add(path);
            Directory.Move(junction, Path.Combine(_root, "A-aside"));
            MakeJunction(junction, Path.Combine(_root, "B"));
            return true;
        };
        try
        {
            Export(workspace, "md");

            Assert.Equal(Theirs, File.ReadAllBytes(Path.Combine(_root, "B", "export.md")));
            Assert.Equal(old, File.ReadAllBytes(Path.Combine(_root, "A-aside", "export.md")));
            A11yEvent.BasesViewExportFailed failed = Assert.IsType<A11yEvent.BasesViewExportFailed>(
                Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed));
            Assert.Equal("the file changed after you confirmed replacing it; nothing was replaced", failed.Detail);
            Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
            Assert.Equal([target], _confirmed);
        }
        finally
        {
            // Remove the junction itself, never its target's contents.
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction);
            }
        }
    }

    /// <summary>Plan 47 CB-46 guard (Codex round 3): a folder swapped for a
    /// junction inside the export's read of the destination after the yes,
    /// between its read of the content and its read of the path, leaves no
    /// file the reader agreed to replace. The export is refused with the
    /// existing words and writes nothing: B's file, with other bytes, and
    /// the moved file keep theirs.</summary>
    [Fact]
    public void AnExportWhoseFolderBecameAJunctionInsideItsReadAgainIsRefused()
    {
        byte[] old = "old export\n"u8.ToArray();
        Directory.CreateDirectory(Path.Combine(_root, "A"));
        Directory.CreateDirectory(Path.Combine(_root, "B"));
        File.WriteAllBytes(Path.Combine(_root, "B", "export.md"), Theirs);
        string target = Seed(Path.Combine("A", "export.md"), old);
        string junction = Path.Combine(_root, "A");
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        bool swapped = false;
        workspace.BasesExportObservingForTests = relative =>
        {
            if (_confirmed.Count == 0 || swapped)
            {
                return;
            }
            swapped = true;
            Directory.Move(junction, Path.Combine(_root, "A-aside"));
            MakeJunction(junction, Path.Combine(_root, "B"));
        };
        try
        {
            Export(workspace, "md");

            A11yEvent.BasesViewExportFailed failed = Assert.IsType<A11yEvent.BasesViewExportFailed>(
                Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed));
            Assert.Equal("the file changed after you confirmed replacing it; nothing was replaced", failed.Detail);
            Assert.True(swapped, "premise: the folder was swapped inside the read after the yes");
            Assert.Equal(Theirs, File.ReadAllBytes(Path.Combine(_root, "B", "export.md")));
            Assert.Equal(old, File.ReadAllBytes(Path.Combine(_root, "A-aside", "export.md")));
            Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
        }
        finally
        {
            // Remove the junction itself, never its target's contents.
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction);
            }
        }
    }

    /// <summary>Plan 47 CB-46: the seam runs after the export read the
    /// destination again, so this is a change after that read, and core's
    /// compare-and-swap refuses it.</summary>
    [Fact]
    public void AnExportWhoseDestinationChangedAfterTheConfirmationIsRefused()
    {
        string target = Seed("export.md", "old export\n"u8.ToArray());
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        workspace.BasesExportPublishingForTests = _ =>
        {
            File.WriteAllBytes(target, Theirs);
            Scan();
        };

        Export(workspace, "md");

        AssertRefusedWithTheirBytes(target, "the file changed after you confirmed replacing it; nothing was replaced");
    }

    [Fact]
    public void AnExportRefusesADestinationChangeTheIndexHasNotSeen()
    {
        string target = Seed("export.md", "old export\n"u8.ToArray());
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        string? indexed = IndexedHash("export.md");
        workspace.BasesExportPublishingForTests = _ => File.WriteAllBytes(target, Theirs);

        Export(workspace, "md");

        AssertRefusedWithTheirBytes(target, "the file changed after you confirmed replacing it; nothing was replaced");
        Assert.Equal(indexed, IndexedHash("export.md"));
    }

    [Fact]
    public void AnExportOntoAFileThatAppearedAfterItWasChosenIsRefused()
    {
        string target = Path.Combine(_root, "export.md");
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        workspace.BasesExportPublishingForTests = _ => File.WriteAllBytes(target, Theirs);

        Export(workspace, "md");

        AssertRefusedWithTheirBytes(target, "the file appeared after you chose it; nothing was replaced");
        Assert.Empty(_confirmed);
    }

    [Fact]
    public void ADeclinedOverwriteWritesNothing()
    {
        byte[] old = "old export\n"u8.ToArray();
        string target = Seed("export.md", old);
        using WorkspaceViewModel workspace = Workspace(target, confirm: false);

        Export(workspace, "md");

        Assert.Equal(old, File.ReadAllBytes(target));
        Assert.Equal([target], _confirmed);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported or A11yEvent.BasesViewExportFailed);
    }

    [Fact]
    public void AnUnobservableDestinationIsNeverReplaced()
    {
        byte[] invalid = [0xFF, 0xFE, 0x00];
        string target = Seed("export.md", invalid);
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);

        Export(workspace, "md");

        Assert.Equal(invalid, File.ReadAllBytes(target));
        Assert.Empty(_confirmed);
        A11yEvent failed = Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed);
        // #1697: core's words, never the binding's field dump.
        Assert.DoesNotContain("@message", SlateUniffiMethods.A11yRender(failed).Text, StringComparison.Ordinal);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
    }

    [Fact]
    public void AFailedPublishLeavesTheExistingExportIntact()
    {
        string name = $"export-{Guid.NewGuid():N}.md";
        byte[] old = "old export\n"u8.ToArray();
        string target = Seed(name, old);
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        string? prior = Environment.GetEnvironmentVariable("SLATE_TEST_FAULT_PRE_WRITE");
        try
        {
            Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_PRE_WRITE", name);
            Export(workspace, "md");
        }
        finally
        {
            Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_PRE_WRITE", prior);
        }

        Assert.Equal(old, File.ReadAllBytes(target));
        A11yEvent failed = Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed);
        Assert.DoesNotContain("@message", SlateUniffiMethods.A11yRender(failed).Text, StringComparison.Ordinal);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
    }

    [Fact]
    public void AnExportToANewVaultFileIsCreatedThroughCore()
    {
        string target = Path.Combine(_root, "Exports", "fresh.csv");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        string expected = ExpectedText(workspace, "csv");

        Export(workspace, "csv");

        Assert.Equal(expected, File.ReadAllText(target));
        Assert.Single(_announced, e => e is A11yEvent.BasesViewExported);
        Assert.Empty(_confirmed);
        // The session's own write indexed it: no scan has run since.
        Assert.NotNull(IndexedHash("Exports/fresh.csv"));
    }

    /// <summary>Plan 47 CB-46 (#1955, 6978967335.A6): an export whose write
    /// landed and whose index commit failed is an export. Both arms say so
    /// alike: "Exported" first, then core's caveat naming the file, and
    /// nothing High after. A destination that was absent is created through
    /// the create that reports this outcome; main created it through
    /// CreateExclusiveBytes, which throws the index's error for a landed
    /// create, so main said "could not be exported" for bytes it had written.
    /// The seam matches any path that holds its text, so each destination has
    /// a name no other test uses.</summary>
    [Theory]
    [InlineData("absent")]
    [InlineData("present")]
    public void AnExportThatLandedUnindexedSaysExportedThenTheCaveat(string destination)
    {
        string name = $"cb46-export-{destination}.md";
        string target = destination == "present"
            ? Seed(name, "old export\n"u8.ToArray())
            : Path.Combine(_root, name);
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        string expected = ExpectedText(workspace, "md");

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", $"cb46-export-{destination}");
            try
            {
                Export(workspace, "md");
            }
            finally
            {
                Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", null);
            }
        }

        Assert.Equal(expected, File.ReadAllText(target));
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExportFailed);
        A11yEvent exported = Assert.Single(_announced, e => e is A11yEvent.BasesViewExported);
        var caveat = Assert.IsType<A11yEvent.CreatePublishedUnindexed>(
            Assert.Single(_announced, e => e is A11yEvent.CreatePublishedUnindexed));
        Assert.Equal(name, caveat.Name);
        Assert.Contains(
            "test fault: injected failure after write, before index commit", caveat.Reason, StringComparison.Ordinal);
        Assert.True(_announced.IndexOf(exported) < _announced.IndexOf(caveat), "the caveat came before the export's own line");
        Assert.DoesNotContain(
            _announced.Skip(_announced.IndexOf(exported)),
            e => SlateUniffiMethods.A11yRender(e).Priority == A11yPriority.High);
        string[] asked = destination == "present" ? [target] : [];
        Assert.Equal(asked, _confirmed);
    }

    [Fact]
    public void AnExportOutsideTheVaultStillWritesDirectly()
    {
        string outside = Path.Combine(Path.GetTempPath(), $"slate-windows-bases-export-out-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outside);
        try
        {
            string fresh = Path.Combine(outside, "fresh.md");
            using (WorkspaceViewModel workspace = Workspace(fresh, confirm: true))
            {
                Export(workspace, "md");
                Assert.Equal(ExpectedText(workspace, "md"), File.ReadAllText(fresh));
                Assert.Single(_announced, e => e is A11yEvent.BasesViewExported);
            }
            Assert.Empty(_confirmed);

            string existing = Path.Combine(outside, "existing.md");
            File.WriteAllText(existing, "old\n");
            using (WorkspaceViewModel workspace = Workspace(existing, confirm: true))
            {
                Export(workspace, "md");
                Assert.Equal(ExpectedText(workspace, "md"), File.ReadAllText(existing));
                Assert.Single(_announced, e => e is A11yEvent.BasesViewExported);
            }
            Assert.Equal([existing], _confirmed);
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    /// <summary>Red team: a dot-prefixed folder is hidden from the scanner,
    /// so its write is no watcher noise, and core refuses it as a save path.
    /// The export writes it directly, as before WB-12.</summary>
    [Fact]
    public void AnExportIntoAHiddenVaultFolderWritesDirectly()
    {
        string target = Path.Combine(_root, ".exports", "x.md");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        string expected = ExpectedText(workspace, "md");

        Export(workspace, "md");

        Assert.Equal(expected, File.ReadAllText(target));
        Assert.Single(_announced, e => e is A11yEvent.BasesViewExported);
        Assert.Empty(_confirmed);
    }

    /// <summary>Red team: with the production scheduling, the export's core
    /// call is tracked into the workspace's teardown drain, so Dispose waits
    /// it out before the session can go; and its continuation, landing after
    /// Dispose, neither asks nor announces.</summary>
    [Fact]
    public void AnExportStillPublishingAtCloseIsDrainedAndSaysNothingAfter() => StaThread.RunPumped(() =>
    {
        CancellationToken fact = StaThread.Current;
        string target = Path.Combine(_root, "export.md");
        var workspace = new WorkspaceViewModel(
            _session, _root, () => [], _announced.Add, startInteractionBackgroundWork: true);
        workspace.OpenPath("Status.base");
        BaseDocumentViewModel document = Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => document.State == BaseLoadState.Ready, TimeSpan.FromSeconds(10)),
            "the base never loaded");
        workspace.PickBasesExportDestination = (_, _) => target;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        workspace.BasesExportPublishingForTests = relative =>
        {
            entered.Set();
            _ = Parks.Hold(release, fact);
        };
        try
        {
            _announced.Clear();

            workspace.BasesExportMarkdownCommand.Execute(null);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => entered.IsSet, TimeSpan.FromSeconds(10)),
                "the publication never started");
            _ = Task.Run(() =>
            {
                Thread.Sleep(TimeSpan.FromSeconds(1));
                release.Set();
            });
            workspace.Dispose();

            Assert.True(release.IsSet, "Dispose returned while the export's core call was in flight");
            PumpedDispatcher.Drain();
            Assert.True(File.Exists(target), "the publication the drain waited for did not land");
            Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported or A11yEvent.BasesViewExportFailed);
        }
        finally
        {
            release.Set();
        }
    }, TimeSpan.FromSeconds(60), "STA test body timed out.");

    // ---- Plan 47 CB-46 (#2056): a base that fails under the export's dialogs ----

    /// <summary>Plan 47 CB-46 (#2056): the live path. The workspace runs its
    /// production scheduling. The save dialog's seam takes the base away and
    /// hands the change to the workspace as the vault watcher's change event
    /// does, then runs a native message loop in a common dialog's shape
    /// (<see cref="CommonDialogLoop"/>) until the base has failed: the 500 ms
    /// debounce, the reload's worker and its publication all run while that
    /// loop owns the thread, as they do under the real Save As dialog. Then
    /// the reader's Save. The export says the base is not ready and writes
    /// nothing; before #2056 it did neither.</summary>
    [Fact]
    public void AnExportWhoseBaseFailedUnderTheDialogsLoopSaysSo() => StaThread.RunPumped(() =>
    {
        string target = Path.Combine(_root, "export.md");
        var workspace = new WorkspaceViewModel(
            _session, _root, () => [], _announced.Add, startInteractionBackgroundWork: true);
        try
        {
            workspace.OpenPath("Status.base");
            BaseDocumentViewModel document = Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => document.State == BaseLoadState.Ready, TimeSpan.FromSeconds(10)),
                "the base never loaded");
            bool failedUnderTheLoop = false;
            workspace.PickBasesExportDestination = (suggested, extension) =>
            {
                BreakTheBase(workspace);
                failedUnderTheLoop = CommonDialogLoop.RunUntil(
                    () => document.State == BaseLoadState.Failed, TimeSpan.FromSeconds(10));
                return target;
            };
            _announced.Clear();

            workspace.BasesExportMarkdownCommand.Execute(null);

            Assert.True(failedUnderTheLoop, "premise: the reload did not run under the dialog's loop");
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => _announced.Any(e => e is A11yEvent.BasesViewExportFailed or A11yEvent.BasesViewExported),
                    TimeSpan.FromSeconds(10)),
                "the export said nothing");
            AssertTheExportSaidTheBaseIsNotReady();
            Assert.False(File.Exists(target), "an export of a base that failed under its dialog was written");
        }
        finally
        {
            workspace.Dispose();
            PumpedDispatcher.Drain();
        }
    }, TimeSpan.FromSeconds(60), "STA test body timed out.");

    /// <summary>Plan 47 CB-46 (#2056): the save dialog is up when the base
    /// fails. Before #2056 the compose refused it and handed the caller null,
    /// which the caller read as a failure already said.</summary>
    [Theory]
    [InlineData("md")]
    [InlineData("csv")]
    public void AnExportWhoseBaseFailedDuringTheSaveDialogSaysSo(string extension)
    {
        string target = Path.Combine(_root, $"export.{extension}");
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        BaseDocumentViewModel document = Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument);
        workspace.PickBasesExportDestination = (suggested, chosenExtension) =>
        {
            BreakTheBase(workspace);
            return target;
        };

        Export(workspace, extension);

        Assert.Equal(BaseLoadState.Failed, document.State);
        AssertTheExportSaidTheBaseIsNotReady();
        Assert.False(File.Exists(target));
        Assert.Empty(_confirmed);
    }

    /// <summary>Plan 47 CB-46 (#2056): the overwrite question is up when the
    /// base fails; the reader answers yes. The file keeps its bytes.</summary>
    [Fact]
    public void AnExportWhoseBaseFailedDuringTheOverwriteQuestionSaysSo()
    {
        byte[] old = "old export\n"u8.ToArray();
        string target = Seed("export.md", old);
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        workspace.ConfirmBasesExportOverwrite = path =>
        {
            _confirmed.Add(path);
            BreakTheBase(workspace);
            return true;
        };

        Export(workspace, "md");

        AssertTheExportSaidTheBaseIsNotReady();
        Assert.Equal(old, File.ReadAllBytes(target));
        Assert.Equal([target], _confirmed);
    }

    /// <summary>Plan 47 CB-46 (#2056): outside the vault the export writes the
    /// file directly, and its refusal was just as silent.</summary>
    [Fact]
    public void AnExportOutsideTheVaultWhoseBaseFailedDuringTheSaveDialogSaysSo()
    {
        string outside = Path.Combine(Path.GetTempPath(), $"slate-windows-bases-export-out-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outside);
        try
        {
            string target = Path.Combine(outside, "fresh.md");
            using (WorkspaceViewModel workspace = Workspace(target, confirm: true))
            {
                workspace.PickBasesExportDestination = (suggested, extension) =>
                {
                    BreakTheBase(workspace);
                    return target;
                };

                Export(workspace, "md");
            }

            AssertTheExportSaidTheBaseIsNotReady();
            Assert.False(File.Exists(target));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    /// <summary>Plan 47 CB-46 (#2056): Copy as Markdown asks its scope while a
    /// quick filter is active, and the base fails while the question is up.
    /// The refusal is the copy's sentence, not the export's.</summary>
    [Fact]
    public void ACopyWhoseBaseFailedDuringTheScopeQuestionSaysSo()
    {
        using WorkspaceViewModel workspace = Workspace(Path.Combine(_root, "unused.md"), confirm: true);
        BaseDocumentViewModel document = Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument);
        document.QuickFilterText = "note0";
        document.ApplyQuickFilter();
        Assert.True(document.QuickFilterActive, "premise: a quick filter is active, so Copy asks its scope");
        string? asked = null;
        workspace.BasesExportScopePrompt = verb =>
        {
            asked = verb;
            BreakTheBase(workspace);
            return WorkspaceViewModel.BasesExportScope.Filtered;
        };
        _announced.Clear();

        workspace.BasesCopyMarkdownCommand.Execute(null);

        Assert.Equal("Copy", asked);
        A11yEvent.BasesViewCopyFailed failed = Assert.IsType<A11yEvent.BasesViewCopyFailed>(
            Assert.Single(_announced, e => e is A11yEvent.BasesViewCopyFailed));
        Assert.Equal("the base is not ready", failed.Detail);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExportFailed or A11yEvent.BasesViewCopiedAsMarkdown);
    }

    /// <summary>Plan 47 CB-46 (#2056): a copy whose compose throws says the
    /// copy failed, in core's words. Before #2056 it said the export's
    /// sentence, BasesViewExportFailed.</summary>
    [Fact]
    public void ACopyWhoseComposeFailsSaysTheCopyFailed()
    {
        using WorkspaceViewModel workspace = Workspace(Path.Combine(_root, "unused.md"), confirm: true);
        var fault = new VaultException.Db("export fault");
        Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument).ExportFaultForTests = () => fault;

        workspace.BasesCopyMarkdownCommand.Execute(null);

        A11yEvent.BasesViewCopyFailed failed = Assert.IsType<A11yEvent.BasesViewCopyFailed>(
            Assert.Single(_announced, e => e is A11yEvent.BasesViewCopyFailed));
        Assert.Equal(BasePhrase.ErrorDetail(fault), failed.Detail);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExportFailed or A11yEvent.BasesViewCopiedAsMarkdown);
    }

    /// <summary>Plan 47 CB-46 (#2056), a guard: an export whose compose throws
    /// still says the export failed, in core's words, once the sentence is
    /// built by its caller.</summary>
    [Fact]
    public void AnExportWhoseComposeFailsSaysTheExportFailed()
    {
        string target = Path.Combine(_root, "export.md");
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        var fault = new VaultException.Db("export fault");
        Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument).ExportFaultForTests = () => fault;

        Export(workspace, "md");

        A11yEvent.BasesViewExportFailed failed = Assert.IsType<A11yEvent.BasesViewExportFailed>(
            Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed));
        Assert.Equal(BasePhrase.ErrorDetail(fault), failed.Detail);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
        Assert.False(File.Exists(target));
    }

    /// <summary>Plan 47 CB-46 (#2056): the base was ready when the export was
    /// dispatched, and a reload closed its handle, and could not reopen it,
    /// before the compose took the lock. Before #2056 it composed nothing and
    /// said nothing.</summary>
    [Fact]
    public void AnExportWhoseHandleClosedBeforeItsComposeSaysSo()
    {
        string target = Path.Combine(_root, "export.md");
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        BaseDocumentViewModel document = Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument);
        document.BeforeExportForTests = () =>
        {
            document.BeforeExportForTests = null;
            BreakTheBase(workspace);
        };

        Export(workspace, "md");

        Assert.Equal(BaseLoadState.Failed, document.State);
        AssertTheExportSaidTheBaseIsNotReady();
        Assert.False(File.Exists(target));
    }

    /// <summary>Plan 47 CB-46 (#2056), a guard: an export whose compose is
    /// still running when the workspace closes says nothing and writes
    /// nothing, refused or not.</summary>
    [Fact]
    public void AnExportComposedAcrossTheWorkspacesCloseSaysNothing() => StaThread.RunPumped(() =>
    {
        CancellationToken fact = StaThread.Current;
        string target = Path.Combine(_root, "export.md");
        var workspace = new WorkspaceViewModel(
            _session, _root, () => [], _announced.Add, startInteractionBackgroundWork: true);
        workspace.OpenPath("Status.base");
        BaseDocumentViewModel document = Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => document.State == BaseLoadState.Ready, TimeSpan.FromSeconds(10)),
            "the base never loaded");
        workspace.PickBasesExportDestination = (suggested, extension) => target;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        document.BeforeExportForTests = () =>
        {
            entered.Set();
            _ = Parks.Hold(release, fact);
        };
        try
        {
            _announced.Clear();

            workspace.BasesExportMarkdownCommand.Execute(null);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => entered.IsSet, TimeSpan.FromSeconds(10)),
                "the compose never started");
            _ = Task.Run(() =>
            {
                Thread.Sleep(TimeSpan.FromSeconds(1));
                release.Set();
            });
            workspace.Dispose();
            PumpedDispatcher.PumpUntilDrained(document.DrainForTests(), TimeSpan.FromSeconds(30));
            PumpedDispatcher.Drain();

            Assert.True(release.IsSet, "premise: the compose was released");
            Assert.False(File.Exists(target), "an export composed across the close was written");
            Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported or A11yEvent.BasesViewExportFailed);
        }
        finally
        {
            release.Set();
        }
    }, TimeSpan.FromSeconds(60), "STA test body timed out.");

    // ---- #2255: a view the engine could not run is never exported or copied ----

    /// <summary>#2255: an export of a view the engine could not run says the
    /// export failed, once, in the engine's words, and writes nothing: no file
    /// is made, and a file already there keeps its bytes after the reader
    /// agreed to replace it, inside the vault and outside it. Before #2255
    /// core composed the view's header row alone, and the export wrote it and
    /// said "Exported base view."</summary>
    [Theory]
    [InlineData("md", "absent")]
    [InlineData("csv", "absent")]
    [InlineData("md", "present")]
    [InlineData("csv", "outside")]
    public void AnExportOfAViewTheEngineFailedSaysItCouldNotBeExported(string extension, string destination)
    {
        File.WriteAllText(Path.Combine(_root, "Search.base"), SearchBase);
        byte[] old = "old export\n"u8.ToArray();
        string outside = Path.Combine(Path.GetTempPath(), $"slate-windows-bases-export-out-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outside);
        try
        {
            string target = destination switch
            {
                "present" => Seed($"export.{extension}", old),
                "outside" => Path.Combine(outside, $"fresh.{extension}"),
                _ => Path.Combine(_root, $"export.{extension}"),
            };
            Scan();
            using WorkspaceViewModel workspace = Workspace(target, confirm: true, "Search.base", BaseLoadState.Degraded);
            BaseDocumentViewModel document = Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument);
            Assert.Equal(Refused, document.Result?.ViewError);

            Export(workspace, extension);

            A11yEvent.BasesViewExportFailed failed = Assert.IsType<A11yEvent.BasesViewExportFailed>(
                Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed));
            Assert.Equal(Refused, failed.Detail);
            Assert.Equal("Base view could not be exported: " + Refused, SlateUniffiMethods.A11yRender(failed).Text);
            Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
            if (destination == "present")
            {
                Assert.Equal(old, File.ReadAllBytes(target));
                Assert.Equal([target], _confirmed);
            }
            else
            {
                Assert.False(File.Exists(target), "an export of a view the engine could not run made a file");
                Assert.Empty(_confirmed);
            }
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    /// <summary>#2255: Copy as Markdown of a view the engine could not run says
    /// the copy failed, once, in the engine's words, and leaves the clipboard
    /// as it was: its sequence number, which every change to the clipboard
    /// moves (GetClipboardSequenceNumber), is the same after the copy. Before
    /// #2255 the copy put the header row alone on the clipboard and said
    /// "Copied base view as Markdown." The fact runs off STA, as the other
    /// copy facts do, so a copy that reaches the clipboard throws instead of
    /// writing the desktop's clipboard.</summary>
    [Fact]
    public void ACopyOfAViewTheEngineFailedSaysItCouldNotBeCopied()
    {
        File.WriteAllText(Path.Combine(_root, "Search.base"), SearchBase);
        Scan();
        using WorkspaceViewModel workspace = Workspace(
            Path.Combine(_root, "unused.md"), confirm: true, "Search.base", BaseLoadState.Degraded);
        uint clipboard = GetClipboardSequenceNumber();

        workspace.BasesCopyMarkdownCommand.Execute(null);

        A11yEvent.BasesViewCopyFailed failed = Assert.IsType<A11yEvent.BasesViewCopyFailed>(
            Assert.Single(_announced, e => e is A11yEvent.BasesViewCopyFailed));
        Assert.Equal(Refused, failed.Detail);
        Assert.Equal("Base view could not be copied: " + Refused, SlateUniffiMethods.A11yRender(failed).Text);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewCopiedAsMarkdown or A11yEvent.BasesViewExportFailed);
        Assert.Equal(clipboard, GetClipboardSequenceNumber());
    }

    /// <summary>#2255, a guard: a view the engine ran that matches no note is
    /// not a failure. Its export is its header row alone, and it says
    /// "Exported base view." as before.</summary>
    [Fact]
    public void AnExportOfAViewWithNoRowsSaysExported()
    {
        File.WriteAllText(Path.Combine(_root, "Nowhere.base"), NowhereBase);
        Scan();
        string target = Path.Combine(_root, "export.md");
        using WorkspaceViewModel workspace = Workspace(target, confirm: true, "Nowhere.base");

        Export(workspace, "md");

        Assert.Equal("| file.name |\n| --- |\n", File.ReadAllText(target));
        Assert.Single(_announced, e => e is A11yEvent.BasesViewExported);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExportFailed);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    /// <summary>Takes Status.base away and tells the workspace, as the vault
    /// watcher's change event does (VaultLifecycleViewModel.FileChanges).
    /// Headless, the reload runs inline and leaves the base failed.</summary>
    private void BreakTheBase(WorkspaceViewModel workspace)
    {
        File.Delete(Path.Combine(_root, "Status.base"));
        workspace.NotifyBasesOfVaultChange("Status.base");
    }

    private void AssertTheExportSaidTheBaseIsNotReady()
    {
        A11yEvent.BasesViewExportFailed failed = Assert.IsType<A11yEvent.BasesViewExportFailed>(
            Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed));
        Assert.Equal("the base is not ready", failed.Detail);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
    }

    /// <summary>A modal loop in a common dialog's shape, with no window: WPF's
    /// thread-modal state (ComponentDispatcher.PushModal, as
    /// CommandPaletteTests' CommonDialogShaped loop enters it), then the
    /// thread's messages read and dispatched by PeekMessage and
    /// DispatchMessage, with no WPF frame pushed, as a native dialog's own
    /// loop reads them. WPF's posted work reaches the thread as messages to
    /// its dispatcher's window, so it runs here only because a native loop
    /// dispatches them.</summary>
    private static class CommonDialogLoop
    {
        private const uint RemoveTheMessage = 0x0001;

        /// <summary>Runs the loop until <paramref name="condition"/> holds or
        /// <paramref name="bound"/> passes, and returns the read that ended it
        /// (#1924).</summary>
        internal static bool RunUntil(Func<bool> condition, TimeSpan bound)
        {
            System.Windows.Interop.ComponentDispatcher.PushModal();
            try
            {
                using var limit = new CancellationTokenSource(bound);
                bool held;
                while (!(held = condition()) && !limit.IsCancellationRequested)
                {
                    while (PeekMessage(out NativeMessage message, IntPtr.Zero, 0, 0, RemoveTheMessage))
                    {
                        _ = TranslateMessage(ref message);
                        _ = DispatchMessage(ref message);
                    }
                    Thread.Yield();
                }
                return held;
            }
            finally
            {
                System.Windows.Interop.ComponentDispatcher.PopModal();
            }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct NativeMessage
        {
            public IntPtr Window;
            public uint Message;
            public IntPtr WParam;
            public IntPtr LParam;
            public uint Time;
            public int X;
            public int Y;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PeekMessageW")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool PeekMessage(
            out NativeMessage message, IntPtr window, uint first, uint last, uint remove);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool TranslateMessage(ref NativeMessage message);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
        private static extern IntPtr DispatchMessage(ref NativeMessage message);
    }

    private string? IndexedHash(string relative)
    {
        using var cancel = new CancelToken();
        return Assert.Single(_session.IndexedContentHashes([relative], cancel));
    }

    private void Scan()
    {
        using var cancel = new CancelToken();
        _ = _session.Rescan(cancel);
    }

    /// <summary>Plan 47 CB-46 (Codex round 3): a folder swapped for a
    /// junction after the export read the destination again, in the
    /// moment before core's save, onto a file with the same bytes, is not
    /// written. The hash cannot tell the two files apart; the identity of
    /// the file the read found can. The export is refused with the
    /// existing words, B keeps its bytes, and nothing is exported.</summary>
    [Fact]
    public void AnExportWhoseFolderBecameAJunctionBeforeItsSaveOntoTheSameBytesIsRefused()
    {
        byte[] old = "old export\n"u8.ToArray();
        Directory.CreateDirectory(Path.Combine(_root, "A"));
        Directory.CreateDirectory(Path.Combine(_root, "B"));
        File.WriteAllBytes(Path.Combine(_root, "B", "export.md"), old);
        string target = Seed(Path.Combine("A", "export.md"), old);
        string junction = Path.Combine(_root, "A");
        using WorkspaceViewModel workspace = Workspace(target, confirm: true);
        bool swapped = false;
        workspace.BasesExportPublishingForTests = relative =>
        {
            if (swapped)
            {
                return;
            }
            swapped = true;
            Directory.Move(junction, Path.Combine(_root, "A-aside"));
            MakeJunction(junction, Path.Combine(_root, "B"));
        };
        try
        {
            Export(workspace, "md");

            A11yEvent.BasesViewExportFailed failed = Assert.IsType<A11yEvent.BasesViewExportFailed>(
                Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed));
            Assert.Equal("the file changed after you confirmed replacing it; nothing was replaced", failed.Detail);
            Assert.True(swapped, "premise: the folder was swapped before the save");
            Assert.Equal(old, File.ReadAllBytes(Path.Combine(_root, "B", "export.md")));
            Assert.Equal(old, File.ReadAllBytes(Path.Combine(_root, "A-aside", "export.md")));
            Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
        }
        finally
        {
            // Remove the junction itself, never its target's contents.
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction);
            }
        }
    }

    /// <summary>A directory junction at <paramref name="link"/> to
    /// <paramref name="target"/>, made as FilesSidebarPinTests makes one: it
    /// needs neither elevation nor Developer Mode.</summary>
    private static void MakeJunction(string link, string target)
    {
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using System.Diagnostics.Process mklink = System.Diagnostics.Process.Start(start)
            ?? throw new InvalidOperationException("premise: cmd.exe did not start to run mklink /J");
        Assert.True(mklink.WaitForExit(10_000) && mklink.ExitCode == 0, "premise: mklink /J made the junction");
    }

    /// <summary>A file at the vault's top level, indexed.</summary>
    private string Seed(string name, byte[] bytes)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllBytes(path, bytes);
        Scan();
        return path;
    }

    /// <summary>A headless workspace on <paramref name="basePath"/>, loaded to
    /// <paramref name="loaded"/>, whose export picks
    /// <paramref name="target"/> and whose overwrite question records the
    /// path and answers <paramref name="confirm"/>.</summary>
    private WorkspaceViewModel Workspace(
        string target, bool confirm, string basePath = "Status.base", BaseLoadState loaded = BaseLoadState.Ready)
    {
        var workspace = new WorkspaceViewModel(
            _session, _root, () => [], _announced.Add, startInteractionBackgroundWork: false);
        workspace.OpenPath(basePath);
        Assert.Equal(loaded, Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument).State);
        workspace.PickBasesExportDestination = (_, _) => target;
        workspace.ConfirmBasesExportOverwrite = path =>
        {
            _confirmed.Add(path);
            return confirm;
        };
        _announced.Clear();
        return workspace;
    }

    private static void Export(WorkspaceViewModel workspace, string extension) =>
        (extension == "csv" ? workspace.BasesExportCsvCommand : workspace.BasesExportMarkdownCommand).Execute(null);

    private static string ExpectedText(WorkspaceViewModel workspace, string extension)
    {
        string? text = null;
        Assert.IsType<BaseDocumentViewModel>(workspace.ActiveBaseDocument).ExportText(
            extension == "csv" ? ExportFormat.Csv : ExportFormat.Markdown,
            includeQuickFilter: true,
            exported => text = exported,
            refusal => Assert.Fail("the compose was refused: " + refusal));
        return Assert.IsType<string>(text);
    }

    private void AssertRefusedWithTheirBytes(string target, string reason)
    {
        Assert.Equal(Theirs, File.ReadAllBytes(target));
        A11yEvent.BasesViewExportFailed failed = Assert.IsType<A11yEvent.BasesViewExportFailed>(
            Assert.Single(_announced, e => e is A11yEvent.BasesViewExportFailed));
        Assert.Equal(reason, failed.Detail);
        Assert.DoesNotContain(_announced, e => e is A11yEvent.BasesViewExported);
    }
}
