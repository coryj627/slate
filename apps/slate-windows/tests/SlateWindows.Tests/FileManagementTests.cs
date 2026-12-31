// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.FileManagement;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W5-4 (#744) Phase A: structural-report consumption, the hardened
/// rename, and the structural undo domain. Contracts:
/// docs/plans/31_file_management_contracts.md (F3, F9, F10).
/// </summary>
public sealed class FileManagementTests
{
    [Fact]
    public async Task ARenameConsumesTheReportRetargetsAndSpeaksTheLinksSuffix()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-rename-report");
        File.WriteAllText(
            Path.Combine(fixture.Root, "a.md"), "Points at [[b]] twice: [[b]].\n");
        File.WriteAllText(Path.Combine(fixture.Root, "b.md"), "# Target\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        var retargets = new List<(string Old, string New)>();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.RetargetRequested =
            (oldPath, newPath) => retargets.Add((oldPath, newPath));

        FileTreeNodeViewModel target = Node(rig, "b.md");
        string displayName = target.DisplayName;
        rig.Sidebar.SelectedNode = target;
        rig.Sidebar.MutationName = "c.md";
        Assert.True(rig.Sidebar.TryRenameSelected());

        // F9: the report retargeted synchronously and the links suffix
        // spoke the DISTINCT rewritten count (a.md links twice → one
        // note). The sentence is mac's shape with the suffix replacing
        // the period.
        Assert.Contains(("b.md", "c.md"), retargets);
        string sentence = announced
            .OfType<A11yEvent.HostComposed>()
            .Select(item => SlateUniffiMethods.A11yRender(item).Text)
            .Single(text => text.StartsWith("Renamed", StringComparison.Ordinal));
        Assert.Equal(
            $"Renamed {displayName} to c.md, updated links in 1 note.", sentence);
        Assert.Contains("[[c]]", File.ReadAllText(Path.Combine(fixture.Root, "a.md")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "c.md")));
    }

    [Fact]
    public async Task AFailedRenameKeepsTheFieldStateWithCoresReason()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-rename-fail");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "A\n");
        File.WriteAllText(Path.Combine(fixture.Root, "taken.md"), "Occupied\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "taken.md";

        // F3: the refusal returns false — the WINDOW keeps focus in the
        // field on false — with MutationName untouched and core's
        // message relayed in Status; nothing on disk changed.
        Assert.False(rig.Sidebar.TryRenameSelected());
        Assert.Equal("taken.md", rig.Sidebar.MutationName);
        Assert.StartsWith(
            "Rename failed:", rig.Sidebar.Status, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "a.md")));
        Assert.Equal(
            "Occupied\n", File.ReadAllText(Path.Combine(fixture.Root, "taken.md")));
    }

    /// <summary>Plan 47 CB-13: a refused rename says core's detail for the
    /// error (<c>vault_error_detail</c>), once, at Medium. The binding's own
    /// rendering of the error's fields ("@path=taken.md") is never the
    /// sentence (#1890's class, at this one site).</summary>
    [Fact]
    public async Task ARefusedRenameSaysCoresDetail()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-rename-refused-detail");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "A\n");
        File.WriteAllText(Path.Combine(fixture.Root, "taken.md"), "Occupied\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "taken.md";
        announced.Clear();

        Assert.False(rig.Sidebar.TryRenameSelected());

        const string sentence = "Rename failed: Something named taken.md already exists there.";
        Assert.Equal(sentence, rig.Sidebar.Status);
        A11yEvent.HostComposed spoken =
            Assert.Single(announced.OfType<A11yEvent.HostComposed>());
        Assert.Equal(sentence, spoken.Text);
        Assert.Equal(A11yPriority.Medium, spoken.Priority);
    }

    /// <summary>Plan 47 CB-13 (#1727, CD7), the Windows twin of core's
    /// <c>a_case_only_rename_the_volume_ignored_is_refused_and_nothing_else_changes</c>:
    /// a case-only rename the volume did not apply is refused in core's
    /// sentence. The keys stay in the field with the typed name, nothing
    /// says "Renamed", no tab is retargeted, and the folder and the tree
    /// still hold the old spelling. Core's seam stands in for a volume that
    /// reports the rename as done and keeps the old name.</summary>
    [Fact]
    public async Task ACaseOnlyRenameTheVolumeIgnoredIsRefusedInCoresSentence()
    {
        const string label = "cb13-case-only-ignored";
        using FixtureVault fixture = FixtureVault.Create(0, label);
        File.WriteAllText(Path.Combine(fixture.Root, "Note.md"), "# Note\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        var retargets = new List<(string Old, string New)>();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.RetargetRequested =
            (oldPath, newPath) => retargets.Add((oldPath, newPath));

        rig.Sidebar.SelectedNode = Node(rig, "Note.md");
        rig.Sidebar.MutationName = "note.md";
        announced.Clear();

        bool renamed;
        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable("SLATE_TEST_CASE_ONLY_RENAME_IGNORED", label);
            try
            {
                renamed = rig.Sidebar.TryRenameSelected();
            }
            finally
            {
                Environment.SetEnvironmentVariable("SLATE_TEST_CASE_ONLY_RENAME_IGNORED", null);
            }
        }

        const string sentence =
            "Rename failed: This drive keeps the capitalization a file was created with, "
            + "so Note.md was not renamed to note.md.";
        Assert.False(renamed, rig.Sidebar.Status);
        Assert.Equal("note.md", rig.Sidebar.MutationName);
        Assert.Equal(sentence, rig.Sidebar.Status);
        A11yEvent.HostComposed[] composed = [.. announced.OfType<A11yEvent.HostComposed>()];
        A11yEvent.HostComposed spoken = Assert.Single(composed);
        Assert.Equal(sentence, spoken.Text);
        Assert.Equal(A11yPriority.Medium, spoken.Priority);
        Assert.DoesNotContain(
            composed, item => item.Text.StartsWith("Renamed", StringComparison.Ordinal));
        Assert.Empty(retargets);

        // The folder's own listing: an existence check is case-blind here.
        string[] names =
            [.. new DirectoryInfo(fixture.Root).EnumerateFiles().Select(file => file.Name)];
        Assert.Contains("Note.md", names, StringComparer.Ordinal);
        Assert.DoesNotContain("note.md", names, StringComparer.Ordinal);
        Assert.Equal("Note.md", Node(rig, "Note.md").Name);
        Assert.DoesNotContain(
            rig.Sidebar.RootNodes, node => string.Equals(node.Path, "note.md", StringComparison.Ordinal));
    }

    [Fact]
    public void FolderRenamesRideTheCompoundFfiUnconditionally()
    {
        // Finding 4: the host-side HasFolderNote branch was the raced
        // probe mac's review removed — presence is core's call under
        // the structural lock. Structural pin: the rename names the
        // compound FFI and no probe survives. Plan 47 CB-46 (#1955): the
        // rename's body is TryRenameRow, which renames the row it is
        // given; TryRenameSelected hands it the selection.
        string rename = CSharpSource.Normalize(
            CSharpSource.Load("FilesSidebarViewModel.FileManagement.cs")
                .Method("TryRenameRow"));
        Assert.Contains(
            "_session.RenameFolderWithNote", rename, StringComparison.Ordinal);
        Assert.DoesNotContain("HasFolderNote", rename, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "_session.RenameFolder(", rename, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UndoRestoresARenameByteExactAndRedoReplaysIt()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-undo-rename");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "The bytes.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "b.md";
        Assert.True(rig.Sidebar.TryRenameSelected());
        Assert.True(File.Exists(Path.Combine(fixture.Root, "b.md")));

        rig.Sidebar.UndoStructural();
        Assert.True(File.Exists(Path.Combine(fixture.Root, "a.md")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "b.md")));
        Assert.Equal(
            "The bytes.\n", File.ReadAllText(Path.Combine(fixture.Root, "a.md")));
        Assert.Contains(
            "Undid rename to a.md.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));

        rig.Sidebar.RedoStructural();
        Assert.True(File.Exists(Path.Combine(fixture.Root, "b.md")));
        Assert.Equal(
            "The bytes.\n", File.ReadAllText(Path.Combine(fixture.Root, "b.md")));
        Assert.Contains(
            "Redid rename to b.md.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
    }

    [Fact]
    public async Task TheEmptyStacksStillSpeak()
    {
        using FixtureVault fixture = FixtureVault.Create(1, "fm-undo-empty");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.UndoStructural();
        rig.Sidebar.RedoStructural();

        string[] spoken = [.. announced
            .OfType<A11yEvent.HostComposed>()
            .Select(item => SlateUniffiMethods.A11yRender(item).Text)];
        Assert.Contains("Nothing to undo.", spoken);
        Assert.Contains("Nothing to redo.", spoken);
    }

    [Fact]
    public async Task CreatesAndTrashAreHistoryBarriers()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-barriers");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "A\n");
        File.WriteAllText(Path.Combine(fixture.Root, "victim.md"), "V\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        // Arm the stack with a rename, then CREATE — the barrier must
        // clear it (mac's table: a stale inverse must never target a
        // path a barrier op now owns).
        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "renamed.md";
        Assert.True(rig.Sidebar.TryRenameSelected());
        rig.Sidebar.CreateNoteCommand.Execute(null);
        rig.Sidebar.UndoStructural();
        Assert.Contains(
            "Nothing to undo.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "renamed.md")));

        // Re-arm, then TRASH — same barrier.
        announced.Clear();
        await rig.Settle();
        rig.Sidebar.SelectedNode = Node(rig, "renamed.md");
        rig.Sidebar.MutationName = "again.md";
        Assert.True(rig.Sidebar.TryRenameSelected());
        await rig.Settle();
        rig.Sidebar.SelectedNode = Node(rig, "victim.md");
        // The system trash requires an STA apartment (the DeleteOnSta
        // pattern) — xunit facts run MTA.
        OnSta(() => rig.Sidebar.DeleteCommand.Execute(null));
        await rig.Sidebar.TrashCompletion;
        rig.Sidebar.UndoStructural();
        Assert.Contains(
            "Nothing to undo.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "again.md")));
    }

    [Fact]
    public async Task ChangedFilesDropTheSuspectHistory()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-undo-changed");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "A\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "b.md";
        Assert.True(rig.Sidebar.TryRenameSelected());

        // The renamed file vanishes out-of-band: the preflight drops
        // the suspect history wholesale rather than replaying an
        // inverse against a stranger (mac's rule).
        File.Delete(Path.Combine(fixture.Root, "b.md"));
        rig.Sidebar.UndoStructural();
        Assert.Contains(
            "Can't undo — the files have changed.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));

        announced.Clear();
        rig.Sidebar.UndoStructural();
        Assert.Contains(
            "Nothing to undo.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
    }

    [Fact]
    public async Task ABatchMoveUndoesThroughTheDedicatedEndpointAndRedoes()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-undo-batch");
        File.WriteAllText(Path.Combine(fixture.Root, "one.md"), "1\n");
        File.WriteAllText(Path.Combine(fixture.Root, "two.md"), "2\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        Node(rig, "one.md").IsBatchSelected = true;
        Node(rig, "two.md").IsBatchSelected = true;
        rig.Sidebar.MoveDestination = "sub";
        rig.Sidebar.BatchMoveCommand.Execute(null);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "sub", "one.md")));

        rig.Sidebar.UndoStructural();
        Assert.True(File.Exists(Path.Combine(fixture.Root, "one.md")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "two.md")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "sub", "one.md")));
        Assert.Contains(
            "Undid move of 2 items.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));

        rig.Sidebar.RedoStructural();
        Assert.True(File.Exists(Path.Combine(fixture.Root, "sub", "one.md")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "sub", "two.md")));
        Assert.Contains(
            "Redid move of 2 items.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
    }

    [Fact]
    public async Task ADuplicateWalksTheFinderNamerPastOccupiedNames()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-duplicate");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "The source bytes.\n");
        File.WriteAllText(Path.Combine(fixture.Root, "b copy.md"), "Occupied.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        // Arm the undo stack so the duplicate's BARRIER is observable.
        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "b.md";
        Assert.True(rig.Sidebar.TryRenameSelected());
        await rig.Settle();

        rig.Sidebar.SelectedNode = Node(rig, "b.md");
        rig.Sidebar.DuplicateCommand.Execute(null);

        // F5: CreateExclusive advances on typed DestinationExists —
        // never a pre-check — so the occupied "b copy.md" stays
        // untouched and the copy lands on the next candidate.
        Assert.Equal(
            "Occupied.\n",
            File.ReadAllText(Path.Combine(fixture.Root, "b copy.md")));
        Assert.Equal(
            "The source bytes.\n",
            File.ReadAllText(Path.Combine(fixture.Root, "b copy 2.md")));
        Assert.Contains(
            "Duplicated b.md as b copy 2.md.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));

        rig.Sidebar.UndoStructural();
        Assert.Contains(
            "Nothing to undo.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "b.md")));
    }

    [Theory]
    [InlineData("a.md", "a copy.md", "a copy 2.md")]
    [InlineData("a copy.md", "a copy.md", "a copy 2.md")]
    [InlineData("b copy 3.md", "b copy.md", "b copy 2.md")]
    [InlineData("sub/c.md", "sub/c copy.md", "sub/c copy 2.md")]
    [InlineData("noext", "noext copy", "noext copy 2")]
    public void TheNamerReusesAnExistingCopyStem(
        string source, string first, string second)
    {
        // mac's duplicateName semantics verbatim: strip an existing
        // " copy"/" copy N" suffix, then walk "{base} copy",
        // "{base} copy 2", … — the LOWEST free name wins (a " copy"
        // source's own slot is occupied by the source, so the walk
        // advances past it via DestinationExists; never
        // "a copy copy.md").
        string[] candidates = [.. FilesSidebarViewModel
            .DuplicateCandidates(source).Take(2)];
        Assert.Equal([first, second], candidates);
    }

    [Fact]
    public async Task AFolderSelectionSpeaksTheCanonicalDuplicateRefusal()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-duplicate-folder");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub"));
        File.WriteAllText(Path.Combine(fixture.Root, "sub", "inner.md"), "I\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "sub");
        rig.Sidebar.DuplicateCommand.Execute(null);

        // F5/F11: the canonical event — adopted on Windows here for
        // the first time — not host-composed prose.
        A11yEvent refusal = Assert.Single(
            announced.OfType<A11yEvent.DuplicateFilesOnly>());
        Assert.Equal(
            "Duplicate applies to files only.",
            SlateUniffiMethods.A11yRender(refusal).Text);
        Assert.Equal("Duplicate applies to files only.", rig.Sidebar.Status);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "sub copy")));
    }

    [Fact]
    public async Task CopyPathCopiesTheVaultRelativePathThroughTheSeam()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-copypath");
        File.WriteAllText(Path.Combine(fixture.Root, "note.md"), "N\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        var copied = new List<string>();
        SidebarRig rig = await NewSidebar(session, fixture, announced, copied.Add);

        rig.Sidebar.SelectedNode = Node(rig, "note.md");
        rig.Sidebar.CopyPathCommand.Execute(null);

        // F7: the VAULT-RELATIVE tree path (mac's semantics), plus the
        // canonical SelectionCopied — the CopyWikilink pattern.
        Assert.Equal(["note.md"], copied);
        Assert.Single(announced.OfType<A11yEvent.SelectionCopied>());
    }

    [Fact]
    public async Task RevealRoutesTheResolvedAbsolutePathThroughTheSeam()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-reveal");
        File.WriteAllText(Path.Combine(fixture.Root, "note.md"), "N\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        var revealed = new List<string>();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.RevealRequested = revealed.Add;

        rig.Sidebar.SelectedNode = Node(rig, "note.md");
        int spokenBefore = announced.Count;
        rig.Sidebar.RevealCommand.Execute(null);

        // F8: the vault-resolved ABSOLUTE path, and no announcement —
        // the OS surface change is the feedback.
        Assert.Equal(
            [Path.Combine(fixture.Root, "note.md")], revealed);
        Assert.Equal(spokenBefore, announced.Count);
    }

    /// <summary>
    /// #1136: a publication landing while the rename is armed — the
    /// lifecycle's watcher-driven refresh ~150 ms after a create, or any
    /// refresh — re-seats the selection on the fresh SAME-PATH node. It
    /// must not reset the name field the user is typing into: the shell
    /// gate's FileManagement journey flaked on exactly this (the commit
    /// renamed Untitled.md to itself and journey.md never landed). A
    /// re-seat on a DIFFERENT node — the rename's own new path — does
    /// carry that node's name into the field.
    /// </summary>
    [Fact]
    public async Task APublicationDuringInlineRenameKeepsTheTypedName()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-rename-draft");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.CreateNoteCommand.Execute(null);
        await rig.Settle();
        Assert.Equal("Untitled.md", rig.Sidebar.SelectedNode?.Path);
        Assert.Equal("Untitled.md", rig.Sidebar.MutationName);

        // The user types; then the watcher's refresh lands.
        rig.Sidebar.MutationName = "journey.md";
        rig.Sidebar.Refresh();
        await rig.Settle();

        Assert.Equal("Untitled.md", rig.Sidebar.SelectedNode?.Path);
        Assert.Equal("journey.md", rig.Sidebar.MutationName);

        // The commit renames to the draft, and the rename's own
        // publication re-seats on the NEW path — whose name the field
        // now carries.
        Assert.True(rig.Sidebar.TryRenameSelected());
        await rig.Settle();
        Assert.True(File.Exists(Path.Combine(fixture.Root, "journey.md")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "Untitled.md")));
        Assert.Equal("journey.md", rig.Sidebar.SelectedNode?.Path);
        Assert.Equal("journey.md", rig.Sidebar.MutationName);
    }

    [Fact]
    public async Task CreatesWalkTheUntitledSequenceAndHandOffToInlineRename()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-create");
        File.WriteAllText(Path.Combine(fixture.Root, "Untitled.md"), "Taken.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        int renameArms = 0;
        rig.Sidebar.InlineRenameRequested += () => renameArms++;
        var opened = new List<string>();
        rig.Sidebar.OpenTargetRequested += (_, request) => opened.Add(request.Path);

        rig.Sidebar.CreateNoteCommand.Execute(null);
        await rig.Settle();

        // F1: the occupied "Untitled.md" advances the sequence (typed
        // DestinationExists, no pre-check, nothing clobbered); the new
        // note opens, the published node is selected, and the rename
        // flow re-arms with the field carrying the new name.
        Assert.Equal("Taken.\n", File.ReadAllText(Path.Combine(fixture.Root, "Untitled.md")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "Untitled 2.md")));
        Assert.Contains(
            "Created note Untitled 2.md.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
        Assert.Contains("Untitled 2.md", opened);
        Assert.Equal(1, renameArms);
        Assert.Equal("Untitled 2.md", rig.Sidebar.SelectedNode?.Path);
        Assert.Equal("Untitled 2.md", rig.Sidebar.MutationName);

        // F2: the folder twin.
        rig.Sidebar.SelectedNode = null;
        rig.Sidebar.CreateFolderCommand.Execute(null);
        await rig.Settle();
        Assert.True(Directory.Exists(Path.Combine(fixture.Root, "Untitled Folder")));
        Assert.Contains(
            "Created folder Untitled Folder.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
        Assert.Equal(2, renameArms);
        Assert.Equal("Untitled Folder", rig.Sidebar.SelectedNode?.Path);

        // The folder sequence advances on a typed collision too —
        // CreateFolder is the structural verb, not an idempotent
        // mkdir: the occupied name is skipped, never silently reused.
        rig.Sidebar.SelectedNode = null;
        rig.Sidebar.CreateFolderCommand.Execute(null);
        await rig.Settle();
        Assert.True(
            Directory.Exists(Path.Combine(fixture.Root, "Untitled Folder 2")));
        Assert.Equal(3, renameArms);
    }

    [Fact]
    public async Task DeleteIsImmediateForFilesAndEmptyFoldersAndStagedForFullOnes()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-delete-parity");
        File.WriteAllText(Path.Combine(fixture.Root, "note.md"), "N\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "empty"));
        Directory.CreateDirectory(Path.Combine(fixture.Root, "full"));
        File.WriteAllText(Path.Combine(fixture.Root, "full", "one.md"), "1\n");
        File.WriteAllText(Path.Combine(fixture.Root, "full", "two.md"), "2\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        var staged = new List<(string Title, string Message)>();
        rig.Sidebar.ConfirmRecycle = request =>
        {
            staged.Add(request);
            return false;
        };

        // A FILE trashes immediately — the seam never fires (Finder
        // parity, F6).
        rig.Sidebar.SelectedNode = Node(rig, "note.md");
        OnSta(() => rig.Sidebar.DeleteCommand.Execute(null));
        await rig.Sidebar.TrashCompletion;
        Assert.Empty(staged);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "note.md")));
        Assert.Contains(
            "Moved note.md to the Recycle Bin.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));

        // An EMPTY folder trashes immediately too.
        await rig.Settle();
        rig.Sidebar.SelectedNode = Node(rig, "empty");
        OnSta(() => rig.Sidebar.DeleteCommand.Execute(null));
        await rig.Sidebar.TrashCompletion;
        Assert.Empty(staged);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "empty")));

        // A NON-EMPTY folder stages the mac-verbatim confirmation
        // (Recycle Bin adaptation, curly quotes, recursive count) and
        // a refusal keeps it.
        await rig.Settle();
        rig.Sidebar.SelectedNode = Node(rig, "full");
        OnSta(() => rig.Sidebar.DeleteCommand.Execute(null));
        await rig.Sidebar.TrashCompletion;
        (string title, string message) = Assert.Single(staged);
        Assert.Equal("Move “full” to the Recycle Bin?", title);
        Assert.Equal(
            "Move “full” and its 2 items to the Recycle Bin. "
            + "Slate can't undo this action.",
            message);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "full", "one.md")));
    }

    [Fact]
    public async Task ConfirmedTrashRefusesLateContentsAndPreservesFilesAndSelection()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-staged-late");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "original.md"), "original");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.SelectedNode = Node(rig, "folder");
        rig.Sidebar.ConfirmRecycle = _ =>
        {
            File.WriteAllText(Path.Combine(fixture.Root, "folder", "late.md"), "unconfirmed");
            return true;
        };
        rig.Sidebar.DeleteCommand.Execute(null);
        await rig.Sidebar.TrashCompletion;
        Assert.Equal("unconfirmed", File.ReadAllText(Path.Combine(fixture.Root, "folder", "late.md")));
        Assert.Equal("folder", rig.Sidebar.SelectedNode?.Path);
        Assert.Contains("Request deletion again", rig.Sidebar.Status);
        Assert.DoesNotContain(announced.OfType<A11yEvent.HostComposed>(), e => e.Text.StartsWith("Moved ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmptyFolderPopulationAfterStageRefusesWithoutOpeningConfirmation()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-staged-empty");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "empty"));
        using VaultSession session = OpenScanned(fixture.Root);
        SidebarRig rig = await NewSidebar(session, fixture, new SynchronizedAnnouncements());
        rig.Sidebar.SelectedNode = Node(rig, "empty");
        int prompts = 0;
        rig.Sidebar.ConfirmRecycle = _ => { prompts++; return true; };
        rig.Sidebar.TrashStagedForTesting = _ => File.WriteAllText(Path.Combine(fixture.Root, "empty", "late.md"), "keep");
        rig.Sidebar.DeleteCommand.Execute(null);
        await rig.Sidebar.TrashCompletion;
        Assert.Equal(0, prompts);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(fixture.Root, "empty", "late.md")));
        Assert.Contains("Request deletion again", rig.Sidebar.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrashWorkerPreservesNewSelectionAndRejectsConcurrentUndo(bool batch)
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-trash-selection");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "a");
        File.WriteAllText(Path.Combine(fixture.Root, "keep.md"), "keep");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        if (batch) { Node(rig, "a.md").IsBatchSelected = true; }
        rig.Sidebar.TrashStagedForTesting = _ =>
        {
            Assert.True(rig.Sidebar.IsTrashing);
            rig.Sidebar.SelectedNode = Node(rig, "keep.md");
            rig.Sidebar.UndoStructural();
            rig.Sidebar.RedoStructural();
        };
        if (batch) { rig.Sidebar.BatchTrashCommand.Execute(null); }
        else { rig.Sidebar.DeleteCommand.Execute(null); }
        await rig.Sidebar.TrashCompletion;
        await rig.Settle();
        Assert.False(File.Exists(Path.Combine(fixture.Root, "a.md")));
        Assert.Equal("keep.md", rig.Sidebar.SelectedNode?.Path);
        Assert.Contains(announced.OfType<A11yEvent.HostComposed>(), e => e.Text.Contains("Trash is in progress", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelStagedTrashPreservesSelectionChecksAndUndoAndDiscardsConfirmation(bool batch)
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-cancel-trash");
        File.WriteAllText(Path.Combine(fixture.Root, "before.md"), "keep");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.SelectedNode = Node(rig, "before.md");
        rig.Sidebar.MutationName = "after.md";
        Assert.True(rig.Sidebar.TryRenameSelected());
        await rig.Settle();
        FileTreeNodeViewModel node = Node(rig, "after.md");
        rig.Sidebar.SelectedNode = node;
        if (batch) { node.IsBatchSelected = true; }
        ulong? token = null;
        rig.Sidebar.TrashStagedForTesting = staged =>
        {
            token = staged.Token;
            Assert.True(rig.Sidebar.ShowTrashProgress);
            Assert.True(rig.Sidebar.CancelTrashCommand.CanExecute(null));
            rig.Sidebar.CancelTrashCommand.Execute(null);
            rig.Sidebar.CancelTrashCommand.Execute(null);
            Assert.True(rig.Sidebar.IsTrashing);
            Assert.False(rig.Sidebar.CanCancelTrash);
            Assert.StartsWith("Stopping.", rig.Sidebar.TrashStatus);
        };
        (batch ? rig.Sidebar.BatchTrashCommand : rig.Sidebar.DeleteCommand).Execute(null);
        await rig.Sidebar.TrashCompletion.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(rig.Sidebar.IsTrashing);
        Assert.False(rig.Sidebar.ShowTrashProgress);
        Assert.Same(node, rig.Sidebar.SelectedNode);
        Assert.Equal(batch ? 1 : 0, rig.Sidebar.BatchSelectionCount);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(fixture.Root, "after.md")));
        Assert.Equal("Cancelled. No items were moved to the Recycle Bin.", rig.Sidebar.Status);
        A11yEvent.HostComposed stopping = Assert.Single(
            announced.OfType<A11yEvent.HostComposed>(), item => item.Text.StartsWith("Stopping.", StringComparison.Ordinal));
        // #2062: the Cancel's own line answers its press at High, as the
        // import's ImportCancelling does, so it cuts the focus line of the
        // keys' landing instead of queueing behind it.
        Assert.Equal(A11yPriority.High, stopping.Priority);
        Assert.NotNull(token);
        Assert.ThrowsAny<VaultException>(() => session.DeleteFileStaged("after.md", token.Value));
        rig.Sidebar.UndoStructural();
        await rig.Settle();
        Assert.True(File.Exists(Path.Combine(fixture.Root, "before.md")));
    }

    [Fact]
    public async Task TrashShutdownCancelsNativeWorkAndDrainsBeforeIgnoringLateCompletion()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-cancel-trash-close");
        File.WriteAllText(Path.Combine(fixture.Root, "keep.md"), "keep");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.SelectedNode = Node(rig, "keep.md");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        rig.Sidebar.TrashWorkerStartingForTesting = _ =>
        {
            entered.TrySetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
        };
        rig.Sidebar.DeleteCommand.Execute(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        SidebarSessionShutdown shutdown = rig.Sidebar.BeginSessionShutdownAndCaptureWork();
        try
        {
            Assert.False(shutdown.SessionWork.IsCompleted);
            Assert.True(rig.Sidebar.IsTrashing);
            Assert.False(rig.Sidebar.CanCancelTrash);
        }
        finally { release.Set(); }
        await shutdown.SessionWork.WaitAsync(TimeSpan.FromSeconds(5));
        int count = announced.Count;
        await rig.Sidebar.TrashCompletion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(count, announced.Count);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "keep.md")));
        Assert.False(rig.Sidebar.IsTrashing);
    }

    [Fact]
    public void StoppedBatchSummaryPreservesConfirmedUnknownAndUnattemptedOutcomes()
    {
        var landed = new StructuralBatchItem("landed.md", false);
        var unknown = new StructuralBatchItem("unknown.md", false);
        var untouched = new StructuralBatchItem("untouched.md", false);
        var report = new BatchTrashReport(
            new StructuralBatchEnvelope([landed, unknown, untouched], [], []),
            BatchTrashState.Partial, null, [landed],
            [new BatchTrashRemainder(untouched, new BatchItemFailure(untouched, BatchFailureStage.Cancelled, "opaque detail"))],
            [new BatchTrashRemainder(unknown, new BatchItemFailure(unknown, BatchFailureStage.Reconciliation, "opaque detail"))],
            [], true);
        Assert.Equal("Stopped. Moved 1 of 3 items to the Recycle Bin. 1 item was not moved. "
            + "Couldn’t verify whether 1 item moved to the Recycle Bin. Rescan required.",
            FilesSidebarViewModel.BatchTrashSummary(report));
        Assert.Equal("Moved 1 item to the Recycle Bin.", FilesSidebarViewModel.BatchTrashSummary(
            report with { State = BatchTrashState.Succeeded, Untrashed = [], Unknown = [], RequiresRescan = false }));
        Assert.Equal("Stopped. Moved 1 of 2 items to the Recycle Bin. 1 item was not moved. "
            + "Some changes could not be recorded safely.", FilesSidebarViewModel.BatchTrashSummary(
                report with
                {
                    Envelope = new StructuralBatchEnvelope([landed, untouched], [], []),
                    Unknown = [],
                    RequiresRescan = false,
                    BookkeepingFailures = [new BatchItemFailure(null, BatchFailureStage.Journal, "recording failed")],
                }));
    }

    [Fact]
    public async Task ConfirmationRetiresPreparationAndUsesFreshExecutionToken()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-trash-confirm-owner");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "keep.md"), "keep");
        using VaultSession session = OpenScanned(fixture.Root);
        SidebarRig rig = await NewSidebar(session, fixture, new SynchronizedAnnouncements());
        rig.Sidebar.SelectedNode = Node(rig, "folder");
        var tokens = new List<CancelToken>();
        rig.Sidebar.TrashWorkerStartingForTesting = token =>
        {
            tokens.Add(token);
            if (tokens.Count == 2) { token.Cancel(); }
        };
        rig.Sidebar.ConfirmRecycle = _ =>
        {
            Assert.True(rig.Sidebar.IsTrashing);
            Assert.False(rig.Sidebar.ShowTrashProgress);
            Assert.False(rig.Sidebar.CancelTrashCommand.CanExecute(null));
            return true;
        };
        rig.Sidebar.DeleteCommand.Execute(null);
        await rig.Sidebar.TrashCompletion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, tokens.Count);
        Assert.NotSame(tokens[0], tokens[1]);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "folder", "keep.md")));
        Assert.Equal("Cancelled. No items were moved to the Recycle Bin.", rig.Sidebar.Status);
    }

    [Fact]
    public async Task ABatchWithANonEmptyFolderStagesTheBatchCopy()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-batch-delete");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "A\n");
        File.WriteAllText(Path.Combine(fixture.Root, "b.md"), "B\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "full"));
        File.WriteAllText(Path.Combine(fixture.Root, "full", "inner.md"), "I\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        var staged = new List<(string Title, string Message)>();
        rig.Sidebar.ConfirmRecycle = request =>
        {
            staged.Add(request);
            return false;
        };

        // Files-only batch: straight to the Recycle Bin, no staging.
        Node(rig, "a.md").IsBatchSelected = true;
        Node(rig, "b.md").IsBatchSelected = true;
        OnSta(() => rig.Sidebar.BatchTrashCommand.Execute(null));
        await rig.Sidebar.TrashCompletion;
        Assert.Empty(staged);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "a.md")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "b.md")));

        // A batch carrying a non-empty folder stages the batch copy
        // with the folder clause.
        await rig.Settle();
        Node(rig, "full").IsBatchSelected = true;
        OnSta(() => rig.Sidebar.BatchTrashCommand.Execute(null));
        await rig.Sidebar.TrashCompletion;
        (string title, string message) = Assert.Single(staged);
        Assert.Equal("Move 1 item to the Recycle Bin?", title);
        Assert.Equal(
            "Move 1 item, including 1 folder with contents, to the "
            + "Recycle Bin. Slate can't undo this action.",
            message);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "full", "inner.md")));
    }

    [Fact]
    public async Task TheMoveToPickerFiltersIllegalDestinationsAndMovesTheSelection()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-moveto");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "# A\n");
        // Basename-resolving links survive a move UNREWRITTEN (core's
        // no-churn rule, link_rewrite.rs — qualified and markdown-path
        // forms rewrite, gated core-side); the suffix composition is
        // shared with rename and suffix-gated there.
        File.WriteAllText(Path.Combine(fixture.Root, "b.md"), "Points at [[a]].\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub", "deep"));
        Directory.CreateDirectory(Path.Combine(fixture.Root, "other"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MoveToCommand.Execute(null);
        await rig.Sidebar.MoveToCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(
            rig.Sidebar.MoveToSheet);

        // F4: a.md's current parent is the ROOT, so the pinned Vault
        // root row is filtered before the pick; every real folder
        // lists.
        Assert.DoesNotContain(
            picker.Rows, row => row.Kind == MoveToRowKind.VaultRoot);
        Assert.Equal(
            ["other", "sub", "sub/deep"],
            picker.Rows.Where(row => row.Kind == MoveToRowKind.Folder)
                .Select(row => row.Destination).OrderBy(path => path, StringComparer.Ordinal));

        picker.ActivateCommand.Execute(
            picker.Rows.Single(row => row.Destination == "sub"));

        // The single-entry FFI with F9 consumption: the sheet closed,
        // the inverse landed on the undo stack, and the still-
        // resolving basename link stayed byte-identical (no suffix —
        // nothing was rewritten).
        Assert.Null(rig.Sidebar.MoveToSheet);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "sub", "a.md")));
        Assert.Equal(
            "Points at [[a]].\n",
            File.ReadAllText(Path.Combine(fixture.Root, "b.md")));
        Assert.Contains(
            "Moved a.md to sub.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));

        rig.Sidebar.UndoStructural();
        Assert.True(File.Exists(Path.Combine(fixture.Root, "a.md")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "sub", "a.md")));
        Assert.Contains(
            "Undid move of a.md.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
    }

    [Fact]
    public async Task AMovingFoldersOwnSubtreeNeverAppearsInThePick()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-moveto-subtree");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub", "deep"));
        Directory.CreateDirectory(Path.Combine(fixture.Root, "other"));
        File.WriteAllText(Path.Combine(fixture.Root, "sub", "inner.md"), "I\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "sub");
        rig.Sidebar.MoveToCommand.Execute(null);
        await rig.Sidebar.MoveToCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(
            rig.Sidebar.MoveToSheet);

        // F4: the folder itself, its whole subtree, and its current
        // parent are all filtered BEFORE the pick.
        Assert.Equal(
            ["other"],
            picker.Rows.Where(row => row.Kind == MoveToRowKind.Folder)
                .Select(row => row.Destination));
        Assert.DoesNotContain(
            picker.Rows, row => row.Kind == MoveToRowKind.VaultRoot);
        picker.CancelCommand.Execute(null);
        Assert.Null(rig.Sidebar.MoveToSheet);
    }

    [Fact]
    public async Task TheTypedNewFolderRowCreatesThenMovesInOneGesture()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-moveto-newfolder");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "A\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "decoy"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MoveToCommand.Execute(null);
        await rig.Sidebar.MoveToCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(
            rig.Sidebar.MoveToSheet);

        // The typed filter IS the new folder's path (one user
        // gesture, two core ops); the row hides while the text names
        // an existing folder verbatim.
        picker.FilterText = "decoy";
        Assert.DoesNotContain(
            picker.Rows, row => row.Kind == MoveToRowKind.NewFolder);
        picker.FilterText = "fresh";
        MoveToRowViewModel create = Assert.Single(
            picker.Rows, row => row.Kind == MoveToRowKind.NewFolder);
        picker.ActivateCommand.Execute(create);

        Assert.Null(rig.Sidebar.MoveToSheet);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "fresh", "a.md")));
        Assert.Contains(
            "Moved a.md to fresh.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
    }

    [Fact]
    public async Task ABatchPickRidesBatchMoveWithOneSummary()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-moveto-batch");
        File.WriteAllText(Path.Combine(fixture.Root, "one.md"), "1\n");
        File.WriteAllText(Path.Combine(fixture.Root, "two.md"), "2\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        Node(rig, "one.md").IsBatchSelected = true;
        Node(rig, "two.md").IsBatchSelected = true;
        rig.Sidebar.MoveToCommand.Execute(null);
        await rig.Sidebar.MoveToCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(
            rig.Sidebar.MoveToSheet);
        Assert.Equal("2 items", picker.ItemNoun);

        picker.ActivateCommand.Execute(
            picker.Rows.Single(row => row.Destination == "sub"));

        Assert.Null(rig.Sidebar.MoveToSheet);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "sub", "one.md")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "sub", "two.md")));
        Assert.Contains(
            "Moved 2 items to sub.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));

        rig.Sidebar.UndoStructural();
        Assert.True(File.Exists(Path.Combine(fixture.Root, "one.md")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "two.md")));
    }

    [Fact]
    public async Task TheAdmissionSeamGatesTheOpenAndTheFilterNarrowsRows()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-moveto-admission");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "A\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "alpha"));
        Directory.CreateDirectory(Path.Combine(fixture.Root, "beta"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        // T9's shape: the admission refused → no sheet.
        rig.Sidebar.MoveToOpenAdmission = () => false;
        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MoveToCommand.Execute(null);
        await rig.Sidebar.MoveToCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(rig.Sidebar.MoveToSheet);

        rig.Sidebar.MoveToOpenAdmission = () => true;
        rig.Sidebar.MoveToCommand.Execute(null);
        await rig.Sidebar.MoveToCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(
            rig.Sidebar.MoveToSheet);

        // Filter-as-you-type narrows to substring matches.
        picker.FilterText = "alp";
        Assert.Equal(
            ["alpha"],
            picker.Rows.Where(row => row.Kind == MoveToRowKind.Folder)
                .Select(row => row.Destination));
        picker.FilterText = string.Empty;
        Assert.Equal(
            2,
            picker.Rows.Count(row => row.Kind == MoveToRowKind.Folder));
    }

    [Fact]
    public async Task ARejectedBatchUndoNeverAnnouncesSuccessOrInvertsTheStacks()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-batch-undo-rejected");
        File.WriteAllText(Path.Combine(fixture.Root, "one.md"), "1\n");
        File.WriteAllText(Path.Combine(fixture.Root, "two.md"), "2\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        Node(rig, "one.md").IsBatchSelected = true;
        Node(rig, "two.md").IsBatchSelected = true;
        rig.Sidebar.MoveDestination = "sub";
        rig.Sidebar.BatchMoveCommand.Execute(null);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "sub", "one.md")));

        // An external collision at the undo's destination: core
        // reports Rejected as a STATE, not an exception (red team,
        // correctness 1) — the undo must drop the suspect history and
        // say so, never announce success or record a redo.
        File.WriteAllText(Path.Combine(fixture.Root, "one.md"), "intruder\n");
        rig.Sidebar.UndoStructural();
        string[] spoken = [.. announced
            .OfType<A11yEvent.HostComposed>()
            .Select(item => SlateUniffiMethods.A11yRender(item).Text)];
        Assert.Contains("Can't undo — the files have changed.", spoken);
        Assert.DoesNotContain("Undid move of 2 items.", spoken);
        Assert.Equal(
            "intruder\n", File.ReadAllText(Path.Combine(fixture.Root, "one.md")));

        announced.Clear();
        rig.Sidebar.RedoStructural();
        Assert.Contains(
            "Nothing to redo.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
    }

    [Fact]
    public async Task ANewerStepPurgesTheDeadBatchEntryInsteadOfLying()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-batch-purge");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "A\n");
        File.WriteAllText(Path.Combine(fixture.Root, "one.md"), "1\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        Node(rig, "one.md").IsBatchSelected = true;
        rig.Sidebar.MoveDestination = "sub";
        rig.Sidebar.BatchMoveCommand.Execute(null);
        await rig.Settle();

        // A rename lands ON TOP of the batch entry: UndoBatchMove
        // admits only the journal's latest row and every undo
        // journals, so the batch entry is dead the moment the rename
        // journals — reaching it later destroyed both stacks under a
        // false "files have changed" (red team, correctness 3). The
        // push purges it instead.
        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "b.md";
        Assert.True(rig.Sidebar.TryRenameSelected());

        rig.Sidebar.UndoStructural();
        Assert.True(File.Exists(Path.Combine(fixture.Root, "a.md")));
        announced.Clear();
        rig.Sidebar.UndoStructural();
        string[] spoken = [.. announced
            .OfType<A11yEvent.HostComposed>()
            .Select(item => SlateUniffiMethods.A11yRender(item).Text)];
        Assert.Contains("Nothing to undo.", spoken);
        Assert.DoesNotContain("Can't undo — the files have changed.", spoken);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "sub", "one.md")));
    }

    [Fact]
    public async Task AFolderNoteRenameCorrectsStoredPathsBeyondPrefixMath()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-fnote-stored");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "docs"));
        File.WriteAllText(Path.Combine(fixture.Root, "docs", "docs.md"), "# docs\n");
        File.WriteAllText(Path.Combine(fixture.Root, "docs", "other.md"), "O\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        FileTreeNodeViewModel docs = Node(rig, "docs");
        docs.IsExpanded = true;
        Assert.True(
            SpinWait.SpinUntil(
                () => docs.Children.Any(child => child.Path == "docs/docs.md"),
                TimeSpan.FromSeconds(5)),
            "the folder's children never materialized.");
        rig.Sidebar.SelectedNode =
            docs.Children.Single(child => child.Path == "docs/docs.md");
        rig.Sidebar.PinCommand.Execute(null);
        rig.Sidebar.SelectedNode =
            docs.Children.Single(child => child.Path == "docs/other.md");
        rig.Sidebar.PinCommand.Execute(null);

        rig.Sidebar.SelectedNode = Node(rig, "docs");
        rig.Sidebar.MutationName = "guide";
        Assert.True(rig.Sidebar.TryRenameSelected());

        // Red team (correctness 2): the compound rename moves the
        // NOTE'S LEAF beyond prefix math — docs/docs.md lands at
        // guide/guide.md, not guide/docs.md; every stored path must
        // follow the report's real pair while siblings ride the
        // prefix. The persisted pins are the observable store.
        Assert.True(File.Exists(Path.Combine(fixture.Root, "guide", "guide.md")));
        System.Collections.Generic.IReadOnlySet<string> pins =
            new SidebarSettingsStore(fixture.Root).Load().Pins;
        Assert.Contains("guide/guide.md", pins);
        Assert.Contains("guide/other.md", pins);
        Assert.DoesNotContain("guide/docs.md", pins);
    }

    /// <summary>Plan 47 CB-46 (found on the way in 46-18c): with the dual
    /// pane on, a folder's rename, its move and the undo of its rename each
    /// name the folder's new row, and the publication seats it there. The
    /// dual pane follows that selection: it lists the folder's files at their
    /// new paths, so Enter on one opens a note that exists. The reload says
    /// nothing: no selection line is said and no note opens. Before, the pane
    /// kept the old paths until the selection changed. The undo row first
    /// reloads the pane at the renamed path the way main already does (the
    /// pane turned off and on), so the paths the undo restores are not the
    /// ones the pane still showed.
    /// Plan 47 CB-46 (46-18c): a move into a collapsed folder,
    /// and an undo that puts the folder back under a collapsed parent, leave
    /// no row for the publication to seat, and the pane lists the folder at
    /// its new path all the same. Nothing is selected then, as before: the
    /// moved folder's row is gone from the tree. Each row opens a listed
    /// file, and the path it opens is a file on disk.
    /// Plan 47 CB-46 (46-18c): a folder renamed
    /// while it is not the selection (outer/docs, renamed as Rename renames
    /// the row the File actions take, without seating it first) while the
    /// pane lists another folder (box, the selection). The publication seats
    /// the renamed folder, and the pane lists its files, where it kept
    /// box's.</summary>
    [Theory]
    [InlineData("rename", "outer/papers", "outer/papers")]
    [InlineData("move", "docs", "docs")]
    [InlineData("undo", "outer/docs", "outer/docs")]
    [InlineData("move-collapsed", "box/docs", null)]
    [InlineData("undo-collapsed", "outer/docs", null)]
    [InlineData("rename-unselected", "outer/papers", "outer/papers")]
    public async Task TheDualPaneListsAFoldersFilesAtTheirNewPathsAfterItsRenameMoveOrUndo(
        string step, string folder, string? selected)
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"fm-dual-pane-{step}");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "outer", "docs"));
        File.WriteAllText(Path.Combine(fixture.Root, "outer", "docs", "a.md"), "A\n");
        File.WriteAllText(Path.Combine(fixture.Root, "outer", "docs", "b.md"), "B\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "box"));
        File.WriteAllText(Path.Combine(fixture.Root, "box", "c.md"), "C\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        FileTreeNodeViewModel outer = Node(rig, "outer");
        outer.IsExpanded = true;
        Assert.True(
            SpinWait.SpinUntil(
                () => outer.Children.Any(child => child.Path == "outer/docs"),
                TimeSpan.FromSeconds(5)),
            "the folder's children never materialized.");
        rig.Sidebar.IsDualPaneEnabled = true;
        rig.Sidebar.SelectedNode = outer.Children.Single(child => child.Path == "outer/docs");
        Assert.Equal(
            ["outer/docs/a.md", "outer/docs/b.md"],
            rig.Sidebar.DualPaneFiles.Select(file => file.Path).Order(StringComparer.Ordinal));
        async Task MoveTheSelectionTo(Func<MoveToRowViewModel, bool> destination)
        {
            rig.Sidebar.MoveToCommand.Execute(null);
            await rig.Sidebar.MoveToCompletion.WaitAsync(TimeSpan.FromSeconds(10));
            MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(rig.Sidebar.MoveToSheet);
            Assert.True(
                SpinWait.SpinUntil(() => picker.IsReady, TimeSpan.FromSeconds(10)),
                "premise: the picker did not load its folders");
            picker.ActivateCommand.Execute(picker.Rows.Single(destination));
            Assert.Null(rig.Sidebar.MoveToSheet);
        }

        if (step == "undo-collapsed")
        {
            await MoveTheSelectionTo(row => row.Kind == MoveToRowKind.VaultRoot);
            await rig.Settle();
            Assert.Equal(
                ["docs/a.md", "docs/b.md"],
                rig.Sidebar.DualPaneFiles.Select(file => file.Path).Order(StringComparer.Ordinal));
            Node(rig, "outer").IsExpanded = false;
        }

        if (step == "rename-unselected")
        {
            rig.Sidebar.SelectedNode = Node(rig, "box");
            Assert.Equal(
                ["box/c.md"],
                rig.Sidebar.DualPaneFiles.Select(file => file.Path).Order(StringComparer.Ordinal));
        }

        if (step == "undo")
        {
            rig.Sidebar.MutationName = "papers";
            Assert.True(rig.Sidebar.TryRenameSelected());
            await rig.Settle();
            rig.Sidebar.IsDualPaneEnabled = false;
            rig.Sidebar.IsDualPaneEnabled = true;
            Assert.Equal(
                ["outer/papers/a.md", "outer/papers/b.md"],
                rig.Sidebar.DualPaneFiles.Select(file => file.Path).Order(StringComparer.Ordinal));
        }

        var opened = new System.Collections.Concurrent.ConcurrentQueue<string>();
        rig.Sidebar.OpenTargetRequested += (_, request) => opened.Enqueue(request.Path);
        announced.Clear();
        switch (step)
        {
            case "rename":
                rig.Sidebar.MutationName = "papers";
                Assert.True(rig.Sidebar.TryRenameSelected());
                break;
            case "rename-unselected":
                rig.Sidebar.MutationName = "papers";
                Assert.True(rig.Sidebar.TryRenameRow(outer.Children.Single(child => child.Path == "outer/docs")));
                break;
            case "move":
                await MoveTheSelectionTo(row => row.Kind == MoveToRowKind.VaultRoot);
                break;
            case "move-collapsed":
                Assert.False(Node(rig, "box").IsExpanded, "premise: the destination is collapsed");
                await MoveTheSelectionTo(row => row.Kind == MoveToRowKind.Folder && row.Destination == "box");
                break;
            case "undo-collapsed":
                Assert.False(Node(rig, "outer").IsExpanded, "premise: the folder's old parent is collapsed");
                rig.Sidebar.UndoStructural();
                break;
            default:
                rig.Sidebar.UndoStructural();
                break;
        }

        await rig.Settle();

        Assert.Equal(
            [$"{folder}/a.md", $"{folder}/b.md"],
            rig.Sidebar.DualPaneFiles.Select(file => file.Path).Order(StringComparer.Ordinal));
        Assert.Equal(selected, rig.Sidebar.SelectedNode?.Path);
        Assert.DoesNotContain(announced, item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
        Assert.Empty(opened);
        FileTreeNodeViewModel listed = rig.Sidebar.DualPaneFiles.Single(file => file.Path == $"{folder}/a.md");
        Assert.True(rig.Sidebar.OpenNode(listed, WorkspaceOpenTarget.CurrentTab));
        Assert.Equal($"{folder}/a.md", Assert.Single(opened));
        Assert.True(File.Exists(Path.Combine(fixture.Root, folder, "a.md")));
    }

    /// <summary>Plan 47 CB-46 (46-18c): with the dual pane on
    /// and box selected, its files listed, the undo of a folder's rename puts
    /// the folder back at docs, and its publication seats docs and lists its
    /// files. That read fails (the seam refuses it), so the pane holds no
    /// listing of docs: it empties rather than keep box's files under the docs
    /// selection, and the failure is reported as the pane's other loads report
    /// it. Before, the seated folder's load left box's rows after its read
    /// failed.</summary>
    [Fact]
    public async Task AFailedReadOfTheFolderAnUndoSeatsEmptiesTheDualPane()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-dual-pane-failed-seat");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "docs"));
        File.WriteAllText(Path.Combine(fixture.Root, "docs", "a.md"), "A\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "box"));
        File.WriteAllText(Path.Combine(fixture.Root, "box", "c.md"), "C\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.IsDualPaneEnabled = true;
        rig.Sidebar.SelectedNode = Node(rig, "docs");
        rig.Sidebar.MutationName = "papers";
        Assert.True(rig.Sidebar.TryRenameSelected());
        await rig.Settle();
        rig.Sidebar.SelectedNode = Node(rig, "box");
        Assert.Equal(["box/c.md"], rig.Sidebar.DualPaneFiles.Select(file => file.Path));
        rig.Sidebar.DualPaneFilesPageForTests = (path, paging, cancel) => path == "docs"
            ? throw new VaultException.Io("listing refused")
            : session.ListDirFilesPage(path, paging, cancel);
        announced.Clear();

        rig.Sidebar.UndoStructural();
        await rig.Settle();

        Assert.True(Directory.Exists(Path.Combine(fixture.Root, "docs")), "premise: the undo did not put docs back");
        Assert.Equal("docs", rig.Sidebar.SelectedNode?.Path);
        Assert.Empty(rig.Sidebar.DualPaneFiles);
        Assert.StartsWith("Could not load folder files", rig.Sidebar.Status, StringComparison.Ordinal);
        Assert.Contains(
            announced,
            item => item is A11yEvent.HostComposed composed
                && composed.Text.StartsWith("Could not load folder files", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheTypedNewFolderRowObeysTheSameLegalityAsTheList()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-newfolder-legality");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "moving", "inner"));
        File.WriteAllText(
            Path.Combine(fixture.Root, "moving", "note.md"), "N\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "elsewhere"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "moving");
        rig.Sidebar.MoveToCommand.Execute(null);
        await rig.Sidebar.MoveToCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(
            rig.Sidebar.MoveToSheet);

        // Red team (correctness 4): the typed path must not resurface
        // an illegal or existing destination as a "create" — a fresh
        // path INSIDE the moving folder's own subtree, the current
        // parent, and any known folder all hide the row.
        picker.FilterText = "moving/new";
        Assert.DoesNotContain(
            picker.Rows, row => row.Kind == MoveToRowKind.NewFolder);
        picker.FilterText = "moving/inner";
        Assert.DoesNotContain(
            picker.Rows, row => row.Kind == MoveToRowKind.NewFolder);
        picker.FilterText = "elsewhere";
        Assert.DoesNotContain(
            picker.Rows, row => row.Kind == MoveToRowKind.NewFolder);
        picker.FilterText = "fresh";
        Assert.Single(picker.Rows, row => row.Kind == MoveToRowKind.NewFolder);
    }

    [Fact]
    public void TheVaultRootRowStaysPinnedUnderAFilter()
    {
        var announced = new SynchronizedAnnouncements();
        var picker = new MoveToPickerViewModel(
            ["alpha", "beta"],
            rootIsLegal: true,
            itemNoun: "a.md",
            confirmed: _ => { },
            createAndMove: _ => { },
            cancelled: () => { },
            newFolderPathAllowed: _ => true,
            announce: announced.Add);

        // Pinned (red team, contracts 6): a typed query must never
        // make the root unreachable — and the DEFAULT selection under
        // a query prefers the query's own first match, so Enter never
        // silently retargets the root.
        Assert.Contains(picker.Rows, row => row.Kind == MoveToRowKind.VaultRoot);
        picker.FilterText = "alp";
        Assert.Contains(picker.Rows, row => row.Kind == MoveToRowKind.VaultRoot);
        Assert.Equal(MoveToRowKind.Folder, picker.SelectedRow?.Kind);
        picker.FilterText = "zzz-no-match";
        Assert.Contains(picker.Rows, row => row.Kind == MoveToRowKind.VaultRoot);
        Assert.Equal(MoveToRowKind.NewFolder, picker.SelectedRow?.Kind);
    }

    [Fact]
    public void ThePickerSpeaksItsSelectionAndItsFilterLandings()
    {
        var announced = new SynchronizedAnnouncements();
        var picker = new MoveToPickerViewModel(
            ["alpha", "beta"],
            rootIsLegal: false,
            itemNoun: "a.md",
            confirmed: _ => { },
            createAndMove: _ => { },
            cancelled: () => { },
            newFolderPathAllowed: _ => true,
            announce: announced.Add);

        // Red team (a11y 1): arrow-driven selection speaks the row;
        // each filter landing speaks the count — the quick-open
        // pattern's two halves.
        announced.Clear();
        picker.SelectedRow = picker.Rows[1];
        Assert.Single(announced.OfType<A11yEvent.RowSelected>());

        announced.Clear();
        picker.FilterText = "alp";
        Assert.Contains(
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text),
            text => text.EndsWith("destinations.", StringComparison.Ordinal)
                || text.EndsWith("destination.", StringComparison.Ordinal));
        // The rebuild's own default selection stays silent (only the
        // user's arrows speak rows).
        Assert.Empty(announced.OfType<A11yEvent.RowSelected>());
    }

    [Fact]
    public async Task DeleteRefusesPlaceholdersAndGroupHeaders()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-delete-guard");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "A\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.GroupByDate = true;
        await rig.Settle();
        FileTreeNodeViewModel header = rig.Sidebar.RootNodes
            .First(node => node.IsGroupHeader);
        rig.Sidebar.SelectedNode = header;

        // Red team: a selected date header reached DeleteFile("") and
        // spoke a spurious failure; the guard matches the sibling
        // verbs.
        Assert.False(rig.Sidebar.DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task AFolderRenameRetargetsEveryOpenDescendantSynchronously()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-folder-retarget");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "fold"));
        File.WriteAllText(Path.Combine(fixture.Root, "fold", "fold.md"), "# note\n");
        File.WriteAllText(Path.Combine(fixture.Root, "fold", "other.md"), "O\n");
        File.WriteAllText(Path.Combine(fixture.Root, "fold", "third.md"), "T\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        var retargets = new List<(string Old, string New)>();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.RetargetRequested =
            (oldPath, newPath) => retargets.Add((oldPath, newPath));

        rig.Sidebar.SelectedNode = Node(rig, "fold");
        rig.Sidebar.MutationName = "gold";
        Assert.True(rig.Sidebar.TryRenameSelected());

        // Codex round 1 (refuted, pinned): core's StructuralReport
        // lists EVERY contained file for a folder move — "a folder
        // move lists each contained file; the folder itself is
        // implied" — so ordinary descendants retarget synchronously
        // at the mutation site, not only the folder note.
        Assert.Contains(("fold/fold.md", "gold/gold.md"), retargets);
        Assert.Contains(("fold/other.md", "gold/other.md"), retargets);
        Assert.Contains(("fold/third.md", "gold/third.md"), retargets);
    }

    /// <summary>A rewrite that never reached disk is a failure the reader
    /// can inspect: the success sentence keeps it in Status with the
    /// affected path, and speech gets the warning at Medium. Plan 47 CB-46
    /// (#1955 comment 6978967335 A13): the fault is the one before the
    /// write, so the linker's bytes are untouched and the failure is
    /// real.</summary>
    [Fact]
    public async Task RewriteFailureDetailSurvivesTheSuccessSentenceInStatus()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-failed-detail");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "# A\n");
        File.WriteAllText(
            Path.Combine(fixture.Root, "a13-pre-linker.md"), "See [[a]].\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        // Fault the linker's rewrite before its write: the rename lands,
        // the rewrite records a per-file failure (core's rule, never an
        // abort) and the linker keeps its bytes.
        using IDisposable envLock = EnvFaultLock.Acquire();
        Environment.SetEnvironmentVariable(
            "SLATE_TEST_FAULT_PRE_WRITE", "a13-pre-linker");
        try
        {
            rig.Sidebar.SelectedNode = Node(rig, "a.md");
            rig.Sidebar.MutationName = "b.md";
            Assert.True(rig.Sidebar.TryRenameSelected());
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                "SLATE_TEST_FAULT_PRE_WRITE", null);
        }

        // Codex round 1: the success sentence must not bury the
        // failure. The FINAL Status carries both halves with the
        // affected path inspectable, while speech got the Medium
        // warning plus the sentence.
        Assert.Equal(
            "See [[a]].\n", File.ReadAllText(Path.Combine(fixture.Root, "a13-pre-linker.md")));
        Assert.StartsWith("Renamed a.md to b.md.", rig.Sidebar.Status, StringComparison.Ordinal);
        Assert.Contains("could not be updated", rig.Sidebar.Status, StringComparison.Ordinal);
        Assert.Contains("a13-pre-linker.md", rig.Sidebar.Status, StringComparison.Ordinal);
        A11yEvent.HostComposed warning = Assert.Single(
            announced.OfType<A11yEvent.HostComposed>(),
            item => SlateUniffiMethods.A11yRender(item).Text == "Links in 1 note could not be updated.");
        Assert.Equal(A11yPriority.Medium, warning.Priority);
    }

    /// <summary>Plan 47 CB-46 (#1955 comment 6978967335 A13): a rewrite that
    /// reached disk and whose bookkeeping then failed is a landed rewrite.
    /// Core lists it in the report's Rewritten and also in its Failed, so
    /// the rename counts it in the success suffix and neither Status nor
    /// speech says its links could not be updated. Main said both.</summary>
    [Fact]
    public async Task ALandedRewriteWhoseBookkeepingFailedIsCountedAndNotSaidToHaveFailed()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-landed-rewrite");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "# A\n");
        File.WriteAllText(
            Path.Combine(fixture.Root, "a13-landed-linker.md"), "See [[a]].\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        using IDisposable envLock = EnvFaultLock.Acquire();
        Environment.SetEnvironmentVariable(
            "SLATE_TEST_FAULT_AFTER_WRITE", "a13-landed-linker");
        try
        {
            rig.Sidebar.SelectedNode = Node(rig, "a.md");
            rig.Sidebar.MutationName = "b.md";
            Assert.True(rig.Sidebar.TryRenameSelected());
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                "SLATE_TEST_FAULT_AFTER_WRITE", null);
        }

        Assert.Contains(
            "[[b]]", File.ReadAllText(Path.Combine(fixture.Root, "a13-landed-linker.md")), StringComparison.Ordinal);
        Assert.Equal("Renamed a.md to b.md, updated links in 1 note.", rig.Sidebar.Status);
        List<string> said = [.. announced.OfType<A11yEvent.HostComposed>()
            .Select(item => SlateUniffiMethods.A11yRender(item).Text)];
        Assert.Contains("Renamed a.md to b.md, updated links in 1 note.", said);
        Assert.DoesNotContain(said, line => line.Contains("could not be updated", StringComparison.Ordinal));
    }

    /// <summary>Plan 47 CB-46 (#1955 comment 6978967335 A13, the lead's text
    /// match): the sidebar drops a failure as a landed rewrite's only when its
    /// detail starts with core's own words for one. Core's fault after the
    /// write is the landed case, so the report it returns names the rewrite in
    /// <c>Rewritten</c> and its failure as kind <c>other</c> with those words.
    /// A change to core's wording turns this fact red, and the landed facts
    /// above with it.</summary>
    [Fact]
    public void CoreNamesALandedRewritesBookkeepingFailureInTheWordsTheSidebarMatches()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-landed-words");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "# A\n");
        File.WriteAllText(
            Path.Combine(fixture.Root, "a13-words-linker.md"), "See [[a]].\n");
        using VaultSession session = OpenScanned(fixture.Root);

        StructuralReport report;
        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(
                "SLATE_TEST_FAULT_AFTER_WRITE", "a13-words-linker");
            try
            {
                report = session.RenameFile("a.md", "b.md");
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    "SLATE_TEST_FAULT_AFTER_WRITE", null);
            }
        }

        Assert.Contains(report.Rewritten, outcome => outcome.Path == "a13-words-linker.md");
        RewriteFailure failure = Assert.Single(report.Failed);
        Assert.Equal("a13-words-linker.md", failure.Path);
        Assert.Equal("other", failure.Kind.Kind);
        Assert.StartsWith(
            "rewrite reached disk but bookkeeping failed", failure.Kind.Detail, StringComparison.Ordinal);
    }

    /// <summary>The undo twin of
    /// <see cref="ALandedRewriteWhoseBookkeepingFailedIsCountedAndNotSaidToHaveFailed"/>:
    /// an undone rename whose linker rewrite landed and whose bookkeeping
    /// then failed says only that it undid the rename. Main also said
    /// "Links in 1 note could not be updated." and kept the detail in
    /// Status.</summary>
    [Fact]
    public async Task AnUndoneRenameWhoseLandedRewriteLostItsBookkeepingIsNotSaidToHaveFailed()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-landed-undo");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "# A\n");
        File.WriteAllText(
            Path.Combine(fixture.Root, "a13-undo-linker.md"), "See [[a]].\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "b.md";
        Assert.True(rig.Sidebar.TryRenameSelected());
        Assert.Contains(
            "[[b]]", File.ReadAllText(Path.Combine(fixture.Root, "a13-undo-linker.md")), StringComparison.Ordinal);
        announced.Clear();

        using IDisposable envLock = EnvFaultLock.Acquire();
        Environment.SetEnvironmentVariable(
            "SLATE_TEST_FAULT_AFTER_WRITE", "a13-undo-linker");
        try
        {
            rig.Sidebar.UndoStructural();
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                "SLATE_TEST_FAULT_AFTER_WRITE", null);
        }

        Assert.True(File.Exists(Path.Combine(fixture.Root, "a.md")));
        Assert.Contains(
            "[[a]]", File.ReadAllText(Path.Combine(fixture.Root, "a13-undo-linker.md")), StringComparison.Ordinal);
        Assert.Equal("Undid rename to a.md.", rig.Sidebar.Status);
        List<string> said = [.. announced.OfType<A11yEvent.HostComposed>()
            .Select(item => SlateUniffiMethods.A11yRender(item).Text)];
        Assert.Contains("Undid rename to a.md.", said);
        Assert.DoesNotContain(said, line => line.Contains("could not be updated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BatchUndoRefusesAReplacementWithoutMovingTheOtherSelection()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-batch-identity");
        File.WriteAllText(Path.Combine(fixture.Root, "one.md"), "original one");
        File.WriteAllText(Path.Combine(fixture.Root, "two.md"), "original two");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        Node(rig, "one.md").IsBatchSelected = true;
        Node(rig, "two.md").IsBatchSelected = true;
        rig.Sidebar.MoveDestination = "sub";
        rig.Sidebar.BatchMoveCommand.Execute(null);
        File.Move(Path.Combine(fixture.Root, "sub/two.md"), Path.Combine(fixture.Root, "original.md"));
        File.WriteAllText(Path.Combine(fixture.Root, "sub/two.md"), "stranger");
        rig.Sidebar.UndoStructural();
        Assert.Equal("stranger", File.ReadAllText(Path.Combine(fixture.Root, "sub/two.md")));
        Assert.Equal("original one", File.ReadAllText(Path.Combine(fixture.Root, "sub/one.md")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "one.md")));
        Assert.Contains("Can't undo — the files have changed.", announced.OfType<A11yEvent.HostComposed>()
            .Select(item => SlateUniffiMethods.A11yRender(item).Text));
    }

    [Fact]
    public async Task AnOwnFolderNoteRewriteBecomesAHistoryBarrier()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-note-history-barrier");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "Folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "Folder/Folder.md"), "[[Folder/child]]");
        File.WriteAllText(Path.Combine(fixture.Root, "Folder/child.md"), "child");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.SelectedNode = Node(rig, "Folder");
        rig.Sidebar.MutationName = "Renamed";
        Assert.True(rig.Sidebar.TryRenameSelected());
        Assert.Equal("[[Renamed/child]]", File.ReadAllText(Path.Combine(fixture.Root, "Renamed/Renamed.md")));
        announced.Clear();
        rig.Sidebar.UndoStructural();
        Assert.Contains("Nothing to undo.", announced.OfType<A11yEvent.HostComposed>()
            .Select(item => SlateUniffiMethods.A11yRender(item).Text));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "Folder")));
    }

    [Fact]
    public async Task FolderNoteUndoDefersAnInPlaceEditsLinkRewriteAndDiscardsAnInvalidRedo()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-note-deferred-rewrite");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "Folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "Folder/Folder.md"), "plain note");
        File.WriteAllText(Path.Combine(fixture.Root, "Folder/child.md"), "child");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.SelectedNode = Node(rig, "Folder");
        rig.Sidebar.MutationName = "Renamed";
        Assert.True(rig.Sidebar.TryRenameSelected());
        File.WriteAllText(Path.Combine(fixture.Root, "Renamed/Renamed.md"), "[[Renamed/child]]");
        using (var token = new CancelToken()) { session.ScanInitial(token); }
        rig.Sidebar.UndoStructural();
        Assert.Equal("[[Folder/child]]", File.ReadAllText(Path.Combine(fixture.Root, "Folder/Folder.md")));
        announced.Clear();
        rig.Sidebar.RedoStructural();
        Assert.Contains("Nothing to redo.", announced.OfType<A11yEvent.HostComposed>()
            .Select(item => SlateUniffiMethods.A11yRender(item).Text));
    }

    [Fact]
    public async Task UndoRefusesAReplacementAtTheRecordedPath()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-undo-replacement");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "Original.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "b.md";
        Assert.True(rig.Sidebar.TryRenameSelected());

        // A sync client deletes b.md and creates an UNRELATED b.md:
        // existence alone would let Ctrl+Z rename the stranger (codex
        // round 2) — the filesystem identity captured at push must
        // refuse it.
        File.Delete(Path.Combine(fixture.Root, "b.md"));
        File.WriteAllText(Path.Combine(fixture.Root, "b.md"), "Stranger.\n");
        announced.Clear();
        rig.Sidebar.UndoStructural();
        Assert.Contains(
            "Can't undo — the files have changed.",
            announced.OfType<A11yEvent.HostComposed>()
                .Select(item => SlateUniffiMethods.A11yRender(item).Text));
        Assert.Equal(
            "Stranger.\n", File.ReadAllText(Path.Combine(fixture.Root, "b.md")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "a.md")));
    }

    [Fact]
    public async Task UndoStillSpansOrdinaryContentEdits()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-undo-edited");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "Original.\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "b.md";
        Assert.True(rig.Sidebar.TryRenameSelected());

        // An in-place edit keeps the file's identity: undo must still
        // apply (the identity check rejects replacements, never
        // ordinary edits — mac's model).
        File.AppendAllText(Path.Combine(fixture.Root, "b.md"), "Edited.\n");
        rig.Sidebar.UndoStructural();
        Assert.True(File.Exists(Path.Combine(fixture.Root, "a.md")));
        Assert.Equal(
            "Original.\nEdited.\n",
            File.ReadAllText(Path.Combine(fixture.Root, "a.md")));
    }

    [Fact]
    public async Task BatchChecksSurviveAPublicationAndTheCountStaysTrue()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-batch-refresh");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "A\n");
        File.WriteAllText(Path.Combine(fixture.Root, "b.md"), "B\n");
        File.WriteAllText(Path.Combine(fixture.Root, "c.md"), "C\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        Node(rig, "a.md").IsBatchSelected = true;
        Node(rig, "b.md").IsBatchSelected = true;
        Assert.Equal(2, rig.Sidebar.BatchSelectionCount);

        // Any refresh republished all-new nodes with every checkbox
        // cleared while the count kept its stale value (codex round
        // 4) — Move To then silently targeted only the focused item.
        // Publication now rebinds surviving checks and recomputes.
        rig.Sidebar.Refresh();
        await rig.Settle();
        Assert.Equal(2, rig.Sidebar.BatchSelectionCount);
        Assert.True(Node(rig, "a.md").IsBatchSelected);
        Assert.True(Node(rig, "b.md").IsBatchSelected);
        Assert.False(Node(rig, "c.md").IsBatchSelected);

        rig.Sidebar.SelectedNode = Node(rig, "c.md");
        rig.Sidebar.MoveToCommand.Execute(null);
        await rig.Sidebar.MoveToCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(
            rig.Sidebar.MoveToSheet);
        Assert.Equal("2 items", picker.ItemNoun);
        picker.CancelCommand.Execute(null);

        // Checks on vanished paths drop with their files: the count
        // follows the published tree (vacate the checked path through
        // core — a raw disk delete is invisible to the index until a
        // rescan).
        _ = session.RenameFile("b.md", "z.md");
        rig.Sidebar.Refresh();
        await rig.Settle();
        Assert.Equal(1, rig.Sidebar.BatchSelectionCount);
        Assert.False(Node(rig, "z.md").IsBatchSelected);
    }

    [Fact]
    public async Task ACollapsedCheckedDescendantSurvivesPublication()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-collapsed-check");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "a.md"), "A\n");
        File.WriteAllText(Path.Combine(fixture.Root, "c.md"), "C\n");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "sub"));
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        FileTreeNodeViewModel folder = Node(rig, "folder");
        folder.IsExpanded = true;
        Assert.True(
            SpinWait.SpinUntil(
                () => folder.Children.Any(child => child.Path == "folder/a.md"),
                TimeSpan.FromSeconds(5)));
        folder.Children.Single(child => child.Path == "folder/a.md")
            .IsBatchSelected = true;
        folder.IsExpanded = false;
        Assert.Equal(1, rig.Sidebar.BatchSelectionCount);

        // Codex round 5: the fresh tree holds only the collapsed
        // folder's PLACEHOLDER — the checked descendant is merely
        // unmaterialized, not gone; the authoritative set keeps it
        // and Move To still targets the batch.
        rig.Sidebar.Refresh();
        await rig.Settle();
        Assert.Equal(1, rig.Sidebar.BatchSelectionCount);

        rig.Sidebar.SelectedNode = Node(rig, "c.md");
        rig.Sidebar.MoveToCommand.Execute(null);
        await rig.Sidebar.MoveToCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(
            rig.Sidebar.MoveToSheet);
        Assert.Equal("a.md", picker.ItemNoun);
        picker.CancelCommand.Execute(null);
    }

    [Fact]
    public async Task AnActiveFilterDoesNotEraseTheMutationStatus()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-filtered-status");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "# A\n");
        File.WriteAllText(
            Path.Combine(fixture.Root, "linker.md"), "See [[a]].\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.FilterText = "linker";
        await rig.Sidebar.FilterCompletion;

        // A rewrite that failed before its write, under an ACTIVE
        // filter: the rename lands, the linker keeps its bytes, and the
        // automatic refilter the mutation's publication schedules must
        // preserve the final status (the failed path stays inspectable)
        // and must not speak a redundant count (codex round 5). Plan 47
        // CB-46 (#1955 comment 6978967335 A13): the fault is the one
        // before the write, since a rewrite that reached disk and whose
        // bookkeeping then failed is a landed rewrite, counted and not
        // said to have failed. The env lock releases BEFORE any await:
        // Monitor.Exit must run on the acquiring thread, and the fault
        // is already cleared by scope end.
        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(
                "SLATE_TEST_FAULT_PRE_WRITE", "linker");
            try
            {
                rig.Sidebar.SelectedNode = Node(rig, "a.md");
                rig.Sidebar.MutationName = "b.md";
                Assert.True(rig.Sidebar.TryRenameSelected());
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    "SLATE_TEST_FAULT_PRE_WRITE", null);
            }
        }

        await rig.Settle();
        await rig.Sidebar.FilterCompletion;
        int countsBefore = announced.OfType<A11yEvent.FileListCount>().Count();
        Assert.Equal(
            "See [[a]].\n", File.ReadAllText(Path.Combine(fixture.Root, "linker.md")));
        Assert.StartsWith(
            "Renamed a.md to b.md", rig.Sidebar.Status, StringComparison.Ordinal);
        Assert.Contains("linker.md", rig.Sidebar.Status, StringComparison.Ordinal);
        // Exactly the USER filter's one count — the automatic
        // refilter stayed quiet.
        Assert.Equal(1, countsBefore);
    }

    [Fact]
    public async Task ReExpansionProjectsTheAuthoritativeCheckOntoFreshNodes()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-reexpand-check");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "a.md"), "A\n");
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "b.md"), "B\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        FileTreeNodeViewModel folder = Node(rig, "folder");
        folder.IsExpanded = true;
        Assert.True(
            SpinWait.SpinUntil(
                () => folder.Children.Any(child => child.Path == "folder/a.md"),
                TimeSpan.FromSeconds(5)));
        folder.Children.Single(child => child.Path == "folder/a.md")
            .IsBatchSelected = true;
        folder.IsExpanded = false;

        rig.Sidebar.Refresh();
        await rig.Settle();
        Assert.Equal(1, rig.Sidebar.BatchSelectionCount);

        // Codex round 6: re-expanding materializes FRESH child nodes —
        // without projection the checkbox showed unchecked while the
        // batch verbs still targeted the path (a visually unchecked
        // file could be trashed without any visible selection).
        FileTreeNodeViewModel freshFolder = Node(rig, "folder");
        freshFolder.IsExpanded = true;
        Assert.True(
            SpinWait.SpinUntil(
                () => freshFolder.Children.Any(child =>
                    child.Path == "folder/a.md" && child.IsBatchSelected),
                TimeSpan.FromSeconds(5)),
            "the re-expanded child never projected its authoritative check.");
        Assert.False(freshFolder.Children
            .Single(child => child.Path == "folder/b.md").IsBatchSelected);
        Assert.Equal(1, rig.Sidebar.BatchSelectionCount);
    }

    [Fact]
    public async Task ClearingTheFilterDropsThePendingMutationReassert()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-filter-clear");
        File.WriteAllText(Path.Combine(fixture.Root, "a.md"), "# A\n");
        File.WriteAllText(Path.Combine(fixture.Root, "other.md"), "O\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.FilterText = "other";
        await rig.Sidebar.FilterCompletion;

        rig.Sidebar.SelectedNode = Node(rig, "a.md");
        rig.Sidebar.MutationName = "b.md";
        Assert.True(rig.Sidebar.TryRenameSelected());

        // The USER clears the filter while the automatic refilter is
        // pending (codex round 6): the pending reassert must clear
        // with it, or a later organic refresh resurrects the obsolete
        // mutation status.
        rig.Sidebar.FilterText = string.Empty;
        await rig.Settle();
        await rig.Sidebar.FilterCompletion;

        rig.Sidebar.Refresh();
        await rig.Settle();
        Assert.DoesNotContain("Renamed", rig.Sidebar.Status, StringComparison.Ordinal);
    }

    // ---- Helpers ------------------------------------------------------

    /// <summary>Announcement sink safe against the rig's ThreadPool
    /// pump (CI caught "Collection was modified" — a publication's
    /// selection announcement appended from a pool thread while a
    /// fact enumerated). Adds lock; enumeration walks a
    /// snapshot.</summary>
    private sealed class SynchronizedAnnouncements
        : System.Collections.Generic.IEnumerable<A11yEvent>
    {
        private readonly List<A11yEvent> _items = [];

        public void Add(A11yEvent item)
        {
            lock (_items)
            {
                _items.Add(item);
            }
        }

        public void Clear()
        {
            lock (_items)
            {
                _items.Clear();
            }
        }

        public int Count
        {
            get
            {
                lock (_items)
                {
                    return _items.Count;
                }
            }
        }

        public System.Collections.Generic.IEnumerator<A11yEvent> GetEnumerator()
        {
            A11yEvent[] snapshot;
            lock (_items)
            {
                snapshot = [.. _items];
            }

            return ((System.Collections.Generic.IEnumerable<A11yEvent>)snapshot)
                .GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }

    /// <summary>§E TE-10 (IE-21/IE-22): New Canvas is the vault-scoped
    /// create — core's canonical bytes, never a host literal; the new
    /// document gets its OWN tab (mac's rule: replacing the current tab
    /// could destroy an unsaved buffer's only owner); the sentence is
    /// <summary>§H TH-4 (H4): a failed canvas creation is core's
    /// <c>CanvasActionFailed</c> with mac's NewCanvas arm — the two host
    /// sentences the sidebar composed ("Could not create canvas …") are
    /// gone; the render carries the attempted name and the reason.</summary>
    [Fact]
    public async Task AFailedCanvasCreationIsCoresSentence()
    {
        // Review round 1 (IH-54): the failure is the typed event, and the
        // sidebar announces THAT event — not a host line carrying its text.
        A11yEvent failure = FilesSidebarViewModel.CanvasCreateFailure("Untitled Canvas.canvas: no free name");
        var typed = Assert.IsType<A11yEvent.Canvas>(failure);
        Assert.Equal(
            new CanvasA11yEvent.CanvasActionFailed(CanvasFailedAction.NewCanvas, "Untitled Canvas.canvas: no free name"),
            typed.Event);
        string sentence = SlateUniffiMethods.A11yRender(failure).Text;
        Assert.Contains("Untitled Canvas.canvas: no free name", sentence);
        Assert.DoesNotContain("Could not create canvas Untitled", sentence);

        using FixtureVault fixture = FixtureVault.Create(1, "canvas-create-failure");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        announced.Clear();
        rig.Sidebar.ReportFailure(failure);
        A11yEvent delivered = Assert.Single(announced);
        Assert.Same(failure, delivered);
        Assert.Equal(sentence, rig.Sidebar.Status);
    }

    /// <summary>§E TE-10 (IE-21/IE-22): New Canvas is the vault-scoped
    /// create - core's canonical bytes, never a host literal; the new
    /// document gets its OWN tab (mac's rule: replacing the current tab
    /// could destroy an unsaved buffer's only owner); the sentence is
    /// core's CanvasFileCreated render, spoken once.</summary>
    [Fact]
    public async Task NewCanvasCreatesTheCanonicalDocumentAndOpensItInANewTab()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-new-canvas");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        var opened = new List<(string Path, WorkspaceOpenTarget Target)>();
        rig.Sidebar.OpenTargetRequested += (_, request) => opened.Add((request.Path, request.Target));

        rig.Sidebar.CreateCanvasCommand.Execute(null);
        await rig.Settle();

        Assert.Equal(
            SlateUniffiMethods.CanvasCanonicalEmptyText(),
            File.ReadAllText(Path.Combine(fixture.Root, "Untitled Canvas.canvas")));
        (string path, WorkspaceOpenTarget target) = Assert.Single(opened);
        Assert.Equal("Untitled Canvas.canvas", path);
        Assert.Equal(WorkspaceOpenTarget.NewTab, target);
        Assert.Equal("Created canvas \"Untitled Canvas\".", rig.Sidebar.Status);
        _ = Assert.Single(announced.OfType<A11yEvent.Canvas>());
    }

    /// <summary>§E TE-10: the unique-untitled sequence advances on the
    /// typed DestinationExists - never a pre-check, never a clobber.</summary>
    [Fact]
    public async Task NewCanvasAdvancesPastAnOccupiedNameByTheTypedRefusal()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-new-canvas-adv");
        File.WriteAllText(
            Path.Combine(fixture.Root, "Untitled Canvas.canvas"), "occupied\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);

        rig.Sidebar.CreateCanvasCommand.Execute(null);
        await rig.Settle();

        Assert.Equal(
            "occupied\n",
            File.ReadAllText(Path.Combine(fixture.Root, "Untitled Canvas.canvas")));
        Assert.Equal(
            SlateUniffiMethods.CanvasCanonicalEmptyText(),
            File.ReadAllText(Path.Combine(fixture.Root, "Untitled Canvas 2.canvas")));
    }

    /// <summary>§E TE-10 (IE-23, #1123): the terminal outcome table. A
    /// landed-but-unindexed create FINALIZES - the caveat is spoken
    /// after the created sentence, the file opens by path, and the flow
    /// never retries under another name; the NEXT invoke advances past
    /// the landed file by the disk gate's typed refusal.</summary>
    [Fact]
    public async Task ALandedButUnindexedCanvasOpensAndIsNeverRecreated()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-new-canvas-landed");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        var opened = new List<string>();
        rig.Sidebar.OpenTargetRequested += (_, request) => opened.Add(request.Path);

        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable(
                "SLATE_TEST_FAULT_AFTER_WRITE", "Untitled Canvas");
            try
            {
                rig.Sidebar.CreateCanvasCommand.Execute(null);
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    "SLATE_TEST_FAULT_AFTER_WRITE", null);
            }
        }
        await rig.Settle();

        // Finalized ONCE: the landed file, opened, with no second name.
        Assert.Equal(
            SlateUniffiMethods.CanvasCanonicalEmptyText(),
            File.ReadAllText(Path.Combine(fixture.Root, "Untitled Canvas.canvas")));
        Assert.Equal("Untitled Canvas.canvas", Assert.Single(opened));
        Assert.False(
            File.Exists(Path.Combine(fixture.Root, "Untitled Canvas 2.canvas")),
            "the landed arm advanced the sequence - a duplicate create (IE-23).");
        _ = Assert.Single(announced.OfType<A11yEvent.Canvas>());
        Assert.Contains(
            announced.OfType<A11yEvent.HostComposed>(),
            e => e.Text.Contains("was written but not indexed", StringComparison.Ordinal));

        // The NEXT create is a NEW create: the landed file's name is
        // occupied on disk, so the typed refusal advances - no retry.
        rig.Sidebar.CreateCanvasCommand.Execute(null);
        await rig.Settle();
        Assert.Equal(
            SlateUniffiMethods.CanvasCanonicalEmptyText(),
            File.ReadAllText(Path.Combine(fixture.Root, "Untitled Canvas 2.canvas")));
    }

    /// <summary>The post-publish reason core gives a create that
    /// <c>SLATE_TEST_FAULT_AFTER_WRITE</c> lands unindexed (session.rs,
    /// create_exclusive_reporting), as CreateOutcomeTests pins it.</summary>
    private const string InjectedFaultReason =
        "invalid argument: test fault: injected failure after write, before index commit";

    /// <summary>Plan 47 CB-46 PR 46-46 (#2005): New Note in a folder, whose
    /// bytes land and whose index commit fails, says "Created note
    /// Untitled.md." and then core's caveat, both at Medium, so each queues
    /// and neither cancels the other. Before 46-46 the caveat was a High
    /// line, which cancels the created sentence under NVDA.</summary>
    [Fact]
    public async Task ANoteCreatedFromTheSidebarThatLandedUnindexedSaysCreatedThenItsCaveatQueued()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-46-46-note");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "cb46-46-note"));
        File.WriteAllText(Path.Combine(fixture.Root, "cb46-46-note", "keep.md"), "# Keep\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.SelectedNode = Node(rig, "cb46-46-note");
        announced.Clear();

        LandingUnindexed("cb46-46-note/Untitled", () => rig.Sidebar.CreateNoteCommand.Execute(null));
        await rig.Settle();

        Assert.True(File.Exists(Path.Combine(fixture.Root, "cb46-46-note", "Untitled.md")));
        AssertSaidThenCaveatQueued(
            announced,
            "Created note Untitled.md.",
            CreateOutcomes.PublishedUnindexedCaveat("Untitled.md", InjectedFaultReason));
    }

    /// <summary>Plan 47 CB-46 PR 46-46 (#2005): New Canvas in a folder, landed
    /// and not indexed, says core's canvas-created sentence and then the
    /// caveat, both queued.</summary>
    [Fact]
    public async Task ACanvasCreatedFromTheSidebarThatLandedUnindexedSaysCreatedThenItsCaveatQueued()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-46-46-canvas");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "cb46-46-canvas"));
        File.WriteAllText(Path.Combine(fixture.Root, "cb46-46-canvas", "keep.md"), "# Keep\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.SelectedNode = Node(rig, "cb46-46-canvas");
        announced.Clear();

        LandingUnindexed(
            "cb46-46-canvas/Untitled Canvas", () => rig.Sidebar.CreateCanvasCommand.Execute(null));
        await rig.Settle();

        Assert.True(File.Exists(Path.Combine(fixture.Root, "cb46-46-canvas", "Untitled Canvas.canvas")));
        AssertSaidThenCaveatQueued(
            announced,
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasFileCreated("Untitled Canvas"))).Text,
            CreateOutcomes.PublishedUnindexedCaveat("Untitled Canvas.canvas", InjectedFaultReason));
    }

    /// <summary>Plan 47 CB-46 PR 46-46 (#2005): Create Folder Note, landed and
    /// not indexed, says "Created folder note …" and then the caveat, which
    /// names the note's leaf, both queued.</summary>
    [Fact]
    public async Task AFolderNoteThatLandedUnindexedSaysCreatedThenItsCaveatQueued()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-46-46-folder-note");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "cb46-46-folder-note"));
        File.WriteAllText(Path.Combine(fixture.Root, "cb46-46-folder-note", "keep.md"), "# Keep\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        rig.Sidebar.SelectedNode = Node(rig, "cb46-46-folder-note");
        announced.Clear();

        LandingUnindexed(
            "cb46-46-folder-note/cb46-46-folder-note.md",
            () => rig.Sidebar.CreateFolderNoteCommand.Execute(null));
        await rig.Settle();

        Assert.True(File.Exists(Path.Combine(
            fixture.Root, "cb46-46-folder-note", "cb46-46-folder-note.md")));
        AssertSaidThenCaveatQueued(
            announced,
            "Created folder note cb46-46-folder-note/cb46-46-folder-note.md.",
            CreateOutcomes.PublishedUnindexedCaveat("cb46-46-folder-note.md", InjectedFaultReason));
    }

    /// <summary>Plan 47 CB-46 PR 46-46 (#2005): Duplicate, whose copy lands and
    /// is not indexed, says "Duplicated … as …" and then the caveat, both
    /// queued.</summary>
    [Fact]
    public async Task ADuplicateThatLandedUnindexedSaysDuplicatedThenItsCaveatQueued()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-46-46-duplicate");
        File.WriteAllText(Path.Combine(fixture.Root, "cb46-46-dup.md"), "# Dup\n");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        FileTreeNodeViewModel source = Node(rig, "cb46-46-dup.md");
        string displayName = source.DisplayName;
        rig.Sidebar.SelectedNode = source;
        announced.Clear();

        LandingUnindexed("cb46-46-dup copy", () => rig.Sidebar.DuplicateCommand.Execute(null));
        await rig.Settle();

        Assert.Equal("# Dup\n", File.ReadAllText(Path.Combine(fixture.Root, "cb46-46-dup copy.md")));
        AssertSaidThenCaveatQueued(
            announced,
            $"Duplicated {displayName} as cb46-46-dup copy.md.",
            CreateOutcomes.PublishedUnindexedCaveat("cb46-46-dup copy.md", InjectedFaultReason));
    }

    /// <summary>Plan 47 CB-46 PR 46-46 (#2005): Convert Card to Note… creates
    /// through the sidebar (its ICanvasNoteCreator). A note that lands and is
    /// not indexed: the canvas says its confirmation, then the sidebar's
    /// landing says the caveat, both queued. The fact puts the canvas's
    /// confirmation in where the canvas says it: the funnel says it before
    /// the completion posts the landing (CanvasMutationFunnel's Transact,
    /// then CanvasConvertToNote's completion).</summary>
    [Fact]
    public async Task ACardConvertedToANoteThatLandedUnindexedSaysConvertedThenItsCaveatQueued()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-46-46-convert");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        const string path = "cb46-46-convert.md";

        long intent = rig.Sidebar.TakeCreateIntent();
        SlateWindows.Canvas.CanvasNoteCreateResult result = null!;
        LandingUnindexed("cb46-46-convert", () => result = rig.Sidebar.TryCreateNote(path, "Card text\n"));
        var landed = Assert.IsType<SlateWindows.Canvas.CanvasNoteCreateResult.Landed>(result);
        Assert.NotNull(landed.Caveat);
        announced.Clear();
        var confirmed = new A11yEvent.Canvas(new CanvasA11yEvent.CanvasConvertedToNote(path));
        announced.Add(confirmed);
        rig.Sidebar.NoteLanded(path, landed.Caveat, intent);
        await rig.Settle();

        AssertSaidThenCaveatQueued(
            announced,
            SlateUniffiMethods.A11yRender(confirmed).Text,
            CreateOutcomes.PublishedUnindexedCaveat(path, InjectedFaultReason));
    }

    /// <summary>Plan 47 CB-46 PR 46-46 (#2005): a graph ghost create goes
    /// through the sidebar (its ISurfaceNoteCreator). A note that lands and is
    /// not indexed: the workspace says "Created note …", then the sidebar
    /// says the caveat, both queued. The fact puts the workspace's line in
    /// where GraphNoteCreationCompleted says it, after the landing and before
    /// SpeakCaveat.</summary>
    [Fact]
    public async Task AGhostNoteThatLandedUnindexedSaysCreatedThenItsCaveatQueued()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "fm-46-46-ghost");
        using VaultSession session = OpenScanned(fixture.Root);
        var announced = new SynchronizedAnnouncements();
        SidebarRig rig = await NewSidebar(session, fixture, announced);
        ISurfaceNoteCreator creator = rig.Sidebar;
        const string path = "cb46-46-ghost.md";

        long intent = creator.TakeCreateIntent();
        NoteCreateResult result = null!;
        LandingUnindexed("cb46-46-ghost", () => result = creator.TryCreateNote(path, string.Empty));
        var landed = Assert.IsType<NoteCreateResult.Landed>(result);
        string? caveat = landed.Caveat;
        Assert.NotNull(caveat);
        announced.Clear();
        _ = creator.NoteLanded(path, intent);
        var created = new A11yEvent.Graph(new GraphA11yEvent.GraphStatus(
            new GraphStatusNote.NoteCreated(path)));
        announced.Add(created);
        creator.SpeakCaveat(caveat);
        await rig.Settle();

        AssertSaidThenCaveatQueued(
            announced,
            SlateUniffiMethods.A11yRender(created).Text,
            CreateOutcomes.PublishedUnindexedCaveat(path, InjectedFaultReason));
    }

    /// <summary>Runs <paramref name="press"/> with core's post-publish fault
    /// armed: <c>SLATE_TEST_FAULT_AFTER_WRITE</c> holds a vault-path
    /// substring, and a create whose path holds it writes its bytes, then
    /// fails before its index commit. Each fact's substring names only its
    /// own file, so a create in another class running meanwhile never meets
    /// it.</summary>
    private static void LandingUnindexed(string pathPart, Action press)
    {
        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", pathPart);
            try
            {
                press();
            }
            finally
            {
                Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", null);
            }
        }
    }

    /// <summary>Plan 47 CB-46 PR 46-46 (#2005): what a reader is given after a
    /// create that landed unindexed, each line rendered by core, in the order
    /// it was announced. <paramref name="created"/> is said, then
    /// <paramref name="caveat"/> once, each at Medium, so each queues (D-1:
    /// Other / All). No line after the created sentence is High: NVDA takes a
    /// High line as ImportantMostRecent, which cancels the line before
    /// it.</summary>
    private static void AssertSaidThenCaveatQueued(
        SynchronizedAnnouncements announced, string created, string caveat)
    {
        RenderedAnnouncement[] spoken = [.. announced.Select(item => SlateUniffiMethods.A11yRender(item))];
        string said = string.Join(" | ", spoken.Select(line => $"{line.Priority}: {line.Text}"));
        int createdAt = Array.FindIndex(spoken, line => line.Text == created);
        int caveatAt = Array.FindIndex(spoken, line => line.Text == caveat);
        Assert.True(createdAt >= 0, $"the created sentence was not said; said: {said}");
        Assert.True(caveatAt > createdAt, $"the caveat was not said after the created sentence; said: {said}");
        _ = Assert.Single(spoken, line => line.Text == caveat);
        Assert.Equal(A11yPriority.Medium, spoken[createdAt].Priority);
        Assert.Equal(A11yPriority.Medium, spoken[caveatAt].Priority);
        Assert.DoesNotContain(spoken.Skip(createdAt + 1), line => line.Priority == A11yPriority.High);
    }

    private sealed record SidebarRig(FilesSidebarViewModel Sidebar)
    {
        /// <summary>Settle the tree after a mutation's Refresh —
        /// <c>Refresh()</c> swaps the completion task synchronously,
        /// so awaiting right after the mutation returns observes the
        /// NEW refresh, and the pump context runs posted publication
        /// on the thread pool (the W1 hardening pattern).</summary>
        public Task Settle() =>
            Sidebar.TreeRefreshCompletion.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static void OnSta(Action action) =>
        StaThread.Run(action);

    private static FileTreeNodeViewModel Node(SidebarRig rig, string path) =>
        Assert.Single(rig.Sidebar.RootNodes, node => node.Path == path);

    private static async Task<SidebarRig> NewSidebar(
        VaultSession session,
        FixtureVault fixture,
        SynchronizedAnnouncements announced,
        Action<string>? copyText = null)
    {
        var sidebar = new FilesSidebarViewModel(
            session,
            announced.Add,
            copyText: copyText,
            vaultRoot: fixture.Root,
            localAppDataRoot: Path.Combine(fixture.Root, "device-state"),
            treeUiContext: new PumpSynchronizationContext());
        var rig = new SidebarRig(sidebar);
        await rig.Settle();
        return rig;
    }

    /// <summary>
    /// Plan 44 WB-24 (#1492): importing from a folder in OneDrive (a Files
    /// On-Demand folder, a Desktop or Documents OneDrive backs up) is not
    /// refused as importing through a link. A Cloud Files placeholder's tag
    /// has the name-surrogate bit clear; a junction's, a symbolic link's, or a
    /// tag that cannot be read still refuses. The default inspection reads a
    /// real junction's tag.
    /// </summary>
    [Fact]
    public void ImportIntoAPlaceholderFolderIsNotRefusedAsAReparsePoint()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "slate-import-placeholder"));
        string ancestor = Path.Combine(root, "OneDrive");
        string source = Path.Combine(ancestor, "Documents", "note.md");
        bool RefusedWith(uint? tag) => FilesSidebarViewModel.HasReparsePointInPath(
            source,
            path => string.Equals(path, ancestor, StringComparison.OrdinalIgnoreCase)
                ? (FileAttributes.Directory | FileAttributes.ReparsePoint, tag)
                : (FileAttributes.Normal, null));

        Assert.False(RefusedWith(0x9000_601Au), "a Cloud Files placeholder is a folder");
        Assert.True(RefusedWith(0xA000_0003u), "a junction refuses");
        Assert.True(RefusedWith(0xA000_000Cu), "a symbolic link refuses");
        Assert.True(RefusedWith(null), "a tag that cannot be read refuses");

        // Every entry inside an imported folder takes the same rule (a OneDrive
        // folder's notes are placeholders too), not the bare attribute.
        const FileAttributes reparseFolder = FileAttributes.Directory | FileAttributes.ReparsePoint;
        Assert.False(FilesSidebarViewModel.IsLinkEntry(reparseFolder, 0x9000_601Au));
        Assert.False(FilesSidebarViewModel.IsLinkEntry(FileAttributes.Normal, null));
        Assert.True(FilesSidebarViewModel.IsLinkEntry(reparseFolder, 0xA000_0003u));
        Assert.True(FilesSidebarViewModel.IsLinkEntry(reparseFolder, null));
        string? repo = AppContext.BaseDirectory;
        while (repo is not null && !Directory.Exists(Path.Combine(repo, "apps", "slate-windows")))
        {
            repo = Path.GetDirectoryName(repo);
        }

        Assert.NotNull(repo);
        string import = File.ReadAllText(Path.Combine(
            repo, "apps", "slate-windows", "src", "SlateWindows", "FilesSidebarViewModel.Import.cs"));
        Assert.Contains("if (IsLinkEntry(childAttributes, childTag))", import, StringComparison.Ordinal);
        Assert.DoesNotContain("(File.GetAttributes(child) & FileAttributes.ReparsePoint)", import, StringComparison.Ordinal);

        string temp = Directory.CreateTempSubdirectory("slate-import-junction-").FullName;
        try
        {
            string target = Directory.CreateDirectory(Path.Combine(temp, "target")).FullName;
            File.WriteAllText(Path.Combine(target, "note.md"), "beyond a junction");
            string linked = Path.Combine(temp, "linked");
            using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd", $"/C mklink /J \"{linked}\" \"{target}\"")
            { CreateNoWindow = true, UseShellExecute = false })!)
            {
                Assert.True(mklink.WaitForExit(30_000), "mklink /J did not finish");
                Assert.Equal(0, mklink.ExitCode);
            }

            Assert.True(FilesSidebarViewModel.HasReparsePointInPath(Path.Combine(linked, "note.md")));
            Assert.False(FilesSidebarViewModel.HasReparsePointInPath(Path.Combine(target, "note.md")));
            Directory.Delete(linked);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private static VaultSession OpenScanned(string root)
    {
        var session = VaultSession.OpenFilesystem(root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        return session;
    }

    private sealed class PumpSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) =>
            ThreadPool.QueueUserWorkItem(_ => callback(state));
    }
}
