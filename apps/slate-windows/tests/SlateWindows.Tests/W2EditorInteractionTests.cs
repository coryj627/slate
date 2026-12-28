// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Threading;
using System.Xml.Linq;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

public sealed class W2EditorInteractionTests
{
    [Fact]
    public void DiscreteInspection_DoesNotReplacePaintedSemanticWindow()
    {
        using var session = new AvalonDocumentBufferSession(
            "# Heading\n\n[[target]] and #tag\n",
            _ => { });
        EditorHighlightWindow painted = session.HighlightInRange(0, 12);

        EditorHighlightWindow inspected = session.InspectInRange(
            0,
            session.Document.TextLength);

        Assert.NotSame(painted, inspected);
        Assert.Same(painted, session.LatestHighlightWindow);
        Assert.Contains(inspected.Spans, span => span.Kind is EditorSpanKind.Wikilink);
    }

    [Fact]
    public void CoreBackedActions_CoverLinksTagsCitationsEmbedsTasksAndProtectedRegions()
    {
        using InteractionFixture fixture = InteractionFixture.Create();
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var navigation = new List<EditorNavigationRequest>();
        var tags = new List<string>();
        var announcements = new List<A11yEvent>();
        using var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            navigate: navigation.Add,
            activateTag: tags.Add,
            announce: announcements.Add,
            startInteractionBackgroundWork: false);
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(
            tab.EditorInteractions);
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();

        Assert.True(interactions.ActivateAt(Inside(tab.Text, "[[target#Destination]]")));
        EditorNavigationRequest heading = Assert.Single(navigation);
        Assert.Equal("target.md", heading.Path);
        Assert.Equal("heading", heading.Anchor?.Kind);
        Assert.Null(heading.ResolvedAnchorText);

        Assert.True(interactions.ActivateAt(Inside(tab.Text, "#project")));
        Assert.Equal(["project"], tags);

        Assert.True(interactions.ActivateAt(Inside(tab.Text, "[@doe]")));
        Assert.True(interactions.IsPopoverOpen);
        Assert.StartsWith("Citation", interactions.PopoverAutomationName);
        Assert.Contains("doe", interactions.PopoverBody, StringComparison.OrdinalIgnoreCase);
        interactions.ClosePopoverCommand.Execute(null);

        Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[target#Destination]]")));
        WaitForUi(() => !interactions.PopoverTitle.StartsWith(
            "Loading",
            StringComparison.Ordinal));
        Assert.True(interactions.IsPopoverOpen);
        Assert.Contains("Destination", interactions.PopoverTitle);
        Assert.Contains("Section body", EmbedText(interactions.PopoverEmbedRoot!));
        Assert.Equal("target.md", interactions.PopoverSourcePath);
        interactions.ClosePopoverCommand.Execute(null);

        int tagCount = tags.Count;
        Assert.False(interactions.ActivateAt(Inside(tab.Text, "#not-a-tag")));
        Assert.False(interactions.ActivateAt(Inside(tab.Text, "#not-math")));
        Assert.Equal(tagCount, tags.Count);

        Assert.True(interactions.ActivateAt(Inside(tab.Text, "- [ ] task")));
        WaitForUi(() => tab.Text.Contains("- [x] task", StringComparison.Ordinal));
        Assert.Contains("- [x] task", tab.Text, StringComparison.Ordinal);
        Assert.Contains("- [x] task", File.ReadAllText(fixture.SourcePath), StringComparison.Ordinal);
        Assert.False(tab.IsDirty);
    }

    [Fact]
    public void FrontmatterNote_LoadsWholeFileAndKeepsArtifactSpansAligned()
    {
        const string source =
            "---\ntags:\n  - accessibility\n---\n\n![[target#Destination]]\n";
        using InteractionFixture fixture = InteractionFixture.Create(source);
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        using var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            startInteractionBackgroundWork: false);
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(
            tab.EditorInteractions);
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();

        Assert.Equal(source, tab.Text);
        Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[target#Destination]]")));
        WaitForUi(() => !interactions.PopoverTitle.StartsWith(
            "Loading",
            StringComparison.Ordinal));
        Assert.True(interactions.IsPopoverOpen);
        Assert.Contains("Section body", EmbedText(interactions.PopoverEmbedRoot!));
    }

    [Fact]
    public void ClosingPopover_DefersEditorFocusAndDropsStaleRequests()
    {
        using InteractionFixture fixture = InteractionFixture.Create();
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        using var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            startInteractionBackgroundWork: false);
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(
            tab.EditorInteractions);
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();
        int citation = Inside(tab.Text, "[@doe]");
        int focusRequests = 0;
        interactions.FocusRequested += (_, _) => focusRequests++;

        Assert.True(interactions.ActivateAt(citation));
        Assert.True(interactions.IsPopoverOpen);
        interactions.ClosePopoverCommand.Execute(null);

        Assert.False(interactions.IsPopoverOpen);
        Assert.Equal(0, focusRequests);
        int focusRequestsDuringInput = -1;
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() => focusRequestsDuringInput = focusRequests));
        DrainUi();
        Assert.Equal(0, focusRequestsDuringInput);
        Assert.Equal(1, focusRequests);

        Assert.True(interactions.ActivateAt(citation));
        Assert.True(interactions.IsPopoverOpen);
        interactions.ClosePopoverCommand.Execute(null);
        Assert.True(interactions.ActivateAt(citation));
        Assert.True(interactions.IsPopoverOpen);
        DrainUi();
        Assert.Equal(1, focusRequests);

        interactions.ClosePopoverCommand.Execute(null);
        interactions.Dispose();
        DrainUi();
        Assert.Equal(1, focusRequests);
    }

    [Fact]
    public void ActivatedCitation_DoesNotInheritHoverAutoClose()
    {
        using InteractionFixture fixture = InteractionFixture.Create();
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        using var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            startInteractionBackgroundWork: false);
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(
            tab.EditorInteractions);
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();
        int citation = Inside(tab.Text, "[@doe]");

        Assert.True(interactions.ActivateAt(citation));
        Assert.True(interactions.IsPopoverOpen);
        interactions.ClearCitationHover();
        PumpUiFor(TimeSpan.FromMilliseconds(1200));
        Assert.True(interactions.IsPopoverOpen);

        interactions.ClosePopoverCommand.Execute(null);
        DrainUi();
        interactions.HoverAt(citation);
        Assert.True(interactions.IsPopoverOpen);
        interactions.ClearCitationHover();
        WaitForUi(() => !interactions.IsPopoverOpen);
    }

    /// <summary>W7-7 (#1251, R-8): activating a citation announces it in
    /// core's sentence, built from the preview's speech exactly as it
    /// arrived, and the popover's UIA name is that same rendering. Two
    /// shapes: the unstyled placeholder, which already names itself, and a
    /// styled unresolved key's speech, which does not. A host that
    /// prefixes fails the second (its speech is no longer raw); a core
    /// that omits the prefix fails its name, and one that always prefixes
    /// fails the first ("Citation. Citation: doe").</summary>
    [Theory]
    [InlineData(false, "Citation: doe", "Citation: doe")]
    [InlineData(true, "Unresolved citation: doe", "Citation. Unresolved citation: doe")]
    public void ActivatingACitationAnnouncesCoresSentenceAndNamesThePopoverWithIt(
        bool styled, string rawSpeech, string spoken)
    {
        using InteractionFixture fixture = InteractionFixture.Create();
        if (styled)
        {
            fixture.ConfigureCitationStyle();
        }
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = OpenSourceTab(session, announcements);
        EditorInteractionCoordinator interactions = tab.EditorInteractions!;

        Assert.True(interactions.ActivateAt(Inside(tab.Text, "[@doe]")));

        Assert.True(interactions.IsPopoverOpen);
        var shown = Assert.IsType<A11yEvent.CitationPopoverShown>(Assert.Single(announcements));
        Assert.Equal(rawSpeech, shown.Speech);
        Assert.Equal(spoken, SlateUniffiMethods.A11yRender(shown).Text);
        Assert.Equal(spoken, interactions.PopoverAutomationName);
    }

    /// <summary>R-8 answers an activation. A pointer hover shows the same
    /// popover, named the same way, without an assertive announcement on
    /// every rest of the mouse — hover already keeps its unavailable
    /// states silent.</summary>
    [Fact]
    public void HoveringACitationShowsThePopoverWithoutAnnouncing()
    {
        using InteractionFixture fixture = InteractionFixture.Create();
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = OpenSourceTab(session, announcements);
        EditorInteractionCoordinator interactions = tab.EditorInteractions!;

        interactions.HoverAt(Inside(tab.Text, "[@doe]"));

        Assert.True(interactions.IsPopoverOpen);
        Assert.Equal("Citation: doe", interactions.PopoverAutomationName);
        Assert.Empty(announcements);
    }

    /// <summary>R-8, #1278: a resolved embed preview announces its outcome
    /// when the result lands, not at open (where the only outcome is
    /// "Loading"), for every kind a top-level preview can resolve to,
    /// through the real path. The event carries WHAT it resolved to — the
    /// exact kind and fields come first, so a mapping that collapsed kinds
    /// fails every other row — and core words everything from it: the
    /// announcement, the popover's UIA name (that same sentence) and the
    /// visible header's title, where only the source-line locator
    /// follows.</summary>
    [Theory]
    [InlineData("note")]
    [InlineData("section")]
    [InlineData("block")]
    [InlineData("image")]
    [InlineData("image-alt")]
    public void AResolvedEmbedAnnouncesItsPreviewWhenTheResultLands(string kind)
    {
        (string Embed, string Target, ResolvedEmbed Resolved, string Title) row = kind switch
        {
            "note" => (
                "![[target]]",
                "target",
                new ResolvedEmbed.Note("target.md"),
                "Embedded note: target.md"),
            "section" => (
                "![[target#Destination]]",
                "target",
                new ResolvedEmbed.Section("target.md", "Destination"),
                "Embedded section: Destination from target.md"),
            "block" => (
                "![[target#^block-id]]",
                "target",
                new ResolvedEmbed.Block("target.md"),
                "Embedded block from target.md"),
            "image" => (
                "![[photo.png]]",
                "photo.png",
                new ResolvedEmbed.Image("photo.png", null),
                "Embedded image: photo.png"),
            "image-alt" => (
                "![[photo.png|A bar chart]]",
                "photo.png",
                new ResolvedEmbed.Image("photo.png", "A bar chart"),
                "Embedded image: A bar chart"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        using InteractionFixture fixture = InteractionFixture.Create($"# Source\n\n{row.Embed}\n");
        File.WriteAllBytes(Path.Combine(fixture.Root, "photo.png"), new byte[16]);
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = OpenSourceTab(session, announcements);
        EditorInteractionCoordinator interactions = tab.EditorInteractions!;

        Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, row.Embed)));
        Assert.True(interactions.IsPopoverOpen);
        Assert.StartsWith("Loading", interactions.PopoverTitle, StringComparison.Ordinal);
        Assert.Empty(announcements);

        WaitForUi(() => !interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal));

        // The event and its fields first: the target as authored (an
        // anchor is the card's business) and exactly what it resolved to.
        var shown = Assert.IsType<A11yEvent.EmbedPreviewShown>(Assert.Single(announcements));
        Assert.Equal(row.Target, shown.Target);
        Assert.Equal(row.Resolved, shown.Resolved);

        // Then everything a reader meets, all core's words.
        string sentence = SlateUniffiMethods.A11yRender(shown).Text;
        Assert.Equal($"Embed preview for {row.Target}. {row.Title}.", sentence);
        Assert.Equal(row.Title, SlateUniffiMethods.ResolvedEmbedTitle(shown.Resolved));
        Assert.Equal(sentence, interactions.PopoverAutomationName);
        Assert.Equal($"{row.Title} — source line 3", interactions.PopoverTitle);
        Assert.Equal(row.Title, interactions.PopoverEmbedRoot!.Title);
    }

    /// <summary>#1266: following a wikilink to a note that cannot load speaks
    /// its failure and nothing after it: the route's own High
    /// <c>InternalNavigated</c> would replace the failure before a screen
    /// reader spoke it.</summary>
    [Fact]
    public void AWikilinkToAnUnreadableNoteSpeaksOnlyItsFailure()
    {
        using InteractionFixture fixture = InteractionFixture.Create();
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var announcements = new List<A11yEvent>();
        using var workspace = new WorkspaceViewModel(
            session,
            fixture.Root,
            () => [],
            announcements.Add,
            startInteractionBackgroundWork: false);
        workspace.OpenPath("source.md");
        WorkspaceTabViewModel source = Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        source.EditorInteractions!.RefreshMathRangesForTests();
        source.EditorInteractions.RefreshArtifactCacheForTests();
        File.WriteAllBytes(Path.Combine(fixture.Root, "target.md"), [0xff, 0xfe, 0xff]);
        announcements.Clear();

        Assert.True(source.EditorInteractions!.ActivateAt(Inside(source.Text, "[[target#Destination]]")));

        WorkspaceTabViewModel target = Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.Equal("target.md", target.Path);
        var failed = Assert.IsType<A11yEvent.FileReopenFailed>(target.LoadFailureEvent);
        Assert.Equal(failed, announcements.Last(e => SlateUniffiMethods.A11yRender(e).Priority == A11yPriority.High));
        Assert.DoesNotContain(announcements, e => e is A11yEvent.InternalNavigated);
    }

    /// <summary>#1288: Ctrl+E on a <c>.base</c> embed titles it as a base, as
    /// the reading view's card does: core classifies the resolved target
    /// (<c>EmbedTargetKind</c>), so the announcement, the popover's UIA name,
    /// its visible header and its card read "Embedded base: Notes", never
    /// "Embedded note: Notes.base".</summary>
    [Fact]
    public void CtrlEOnABaseEmbedTitlesItAsABase()
    {
        using InteractionFixture fixture = InteractionFixture.Create("# Source\n\n![[Notes.base]]\n");
        File.WriteAllText(
            Path.Combine(fixture.Root, "Notes.base"),
            "filters: 'file.ext == \"md\"'\nviews:\n  - type: table\n    name: Main\n");
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = OpenSourceTab(session, announcements);
        EditorInteractionCoordinator interactions = tab.EditorInteractions!;

        Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[Notes.base]]")));
        WaitForUi(() => !interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal));

        var shown = Assert.IsType<A11yEvent.EmbedPreviewShown>(Assert.Single(announcements));
        Assert.Equal(new ResolvedEmbed.Base("Notes.base"), shown.Resolved);
        Assert.Equal(SlateUniffiMethods.A11yRender(shown).Text, interactions.PopoverAutomationName);
        Assert.StartsWith("Embedded base: Notes", interactions.PopoverTitle, StringComparison.Ordinal);
        Assert.Equal("Embedded base: Notes", interactions.PopoverEmbedRoot!.Title);
    }

    /// <summary>#1279 (locked decision 05 §4): a preview request retired
    /// while its worker is on the way to core — the popover closed, the
    /// note's interaction state invalidated, the tab disposed — cancels its
    /// walk in core: the worker stops on <c>Cancelled</c> and publishes
    /// nothing, so no preview is announced and none is shown.</summary>
    [Theory]
    [InlineData("close")]
    [InlineData("invalidate")]
    [InlineData("dispose")]
    public void ARetiredPreviewCancelsItsWalkAndPublishesNothing(string retire)
    {
        using InteractionFixture fixture = InteractionFixture.Create("# Source\n\n![[target]]\n");
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using var parked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool ranOut = false;
        var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: announcements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: worker =>
            {
                if (worker is EditorInteractionWorkerKind.EmbedPreview)
                {
                    parked.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(20)))
                    {
                        Volatile.Write(ref ranOut, true);
                    }
                }
                return null;
            });
        try
        {
            EditorInteractionCoordinator interactions = tab.EditorInteractions!;
            interactions.RefreshMathRangesForTests();
            interactions.RefreshArtifactCacheForTests();
            Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[target]]")));
            Assert.True(parked.Wait(TimeSpan.FromSeconds(5)), "the preview worker never started");

            switch (retire)
            {
                case "close": interactions.ClosePopoverCommand.Execute(null); break;
                case "invalidate": interactions.InvalidateExternalState(); break;
                case "dispose": tab.Dispose(); break;
                default: throw new ArgumentOutOfRangeException(nameof(retire), retire, null);
            }
            Assert.False(
                Volatile.Read(ref ranOut),
                "the parked preview was to be held across the retirement, and its 20 s bound ran out before the release");
            release.Set();

            // The worker has run to its end and everything it queued has run
            // (codex round 3): a publication queued after the cancellation
            // would have been delivered before these assertions.
            SettleWorkers(interactions);
            Assert.Equal(1, interactions.EmbedResolvesCancelledForTests);
            Assert.DoesNotContain(
                announcements,
                item => item is A11yEvent.EmbedPreviewShown or A11yEvent.EmbedPreviewUnavailable);
            Assert.Null(interactions.PopoverEmbedRoot);
            if (retire is not "dispose")
            {
                // A disposed coordinator's popover state is moot; a live
                // one stays closed rather than reopening on a late result.
                Assert.False(interactions.IsPopoverOpen);
            }
        }
        finally
        {
            release.Set();
            tab.Dispose();
        }
    }

    /// <summary>#1279: a preview superseded by a newer request — Ctrl+E on
    /// another embed while the first is still resolving — never publishes:
    /// its walk is cancelled in core and only the newer result is announced
    /// and shown.</summary>
    [Fact]
    public void ASupersededPreviewNeverPublishes()
    {
        using InteractionFixture fixture = InteractionFixture.Create(
            "# Source\n\n![[target]]\n\n![[other]]\n");
        File.WriteAllText(Path.Combine(fixture.Root, "other.md"), "# Other\n\nOther body.\n");
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using var parked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int starts = 0;
        bool ranOut = false;
        using var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: announcements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: worker =>
            {
                // Only the FIRST preview's worker parks.
                if (worker is EditorInteractionWorkerKind.EmbedPreview
                    && Interlocked.Increment(ref starts) == 1)
                {
                    parked.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(60)))
                    {
                        Volatile.Write(ref ranOut, true);
                    }
                }
                return null;
            });
        try
        {
            EditorInteractionCoordinator interactions = tab.EditorInteractions!;
            interactions.RefreshMathRangesForTests();
            interactions.RefreshArtifactCacheForTests();
            Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[target]]")));
            Assert.True(parked.Wait(TimeSpan.FromSeconds(5)), "the first worker never started");

            Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[other]]")));
            WaitForUi(() => announcements.OfType<A11yEvent.EmbedPreviewShown>().Any());
            Assert.False(
                Volatile.Read(ref ranOut),
                "the first preview's park was to be held until the second preview was shown, and its 60 s bound ran out first");
            release.Set();
            SettleWorkers(interactions);
            Assert.Equal(1, interactions.EmbedResolvesCancelledForTests);

            var shown = Assert.IsType<A11yEvent.EmbedPreviewShown>(Assert.Single(announcements));
            Assert.Equal("other", shown.Target);
            Assert.True(interactions.IsPopoverOpen);
            Assert.EndsWith("other.md", interactions.PopoverSourcePath, StringComparison.Ordinal);
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>Plan 47 CB-38c (rule A): an outside change, the note's state
    /// invalidated or its document changed under the editor, keeps an open
    /// popover the keys are in, and closes one they are not in.</summary>
    [Theory]
    [InlineData("invalidate", true)]
    [InlineData("document", true)]
    [InlineData("invalidate", false)]
    [InlineData("document", false)]
    public void AnOutsideChangeKeepsOnlyAPopoverThatHoldsTheKeys(string change, bool holdsTheKeys) => RunOnSta(() =>
    {
        using InteractionFixture fixture = InteractionFixture.Create("# Source\n\n![[target#Destination]]\n");
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = OpenSourceTab(session, announcements);
        EditorInteractionCoordinator interactions = tab.EditorInteractions!;
        Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[target#Destination]]")));
        WaitForUi(() => !interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal));
        SettleWorkers(interactions);
        if (holdsTheKeys)
        {
            interactions.PopoverKeysEntered();
        }

        switch (change)
        {
            case "invalidate": interactions.InvalidateExternalState(); break;
            case "document": tab.Text += "\nA line another writer added.\n"; break;
            default: throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }

        WaitForUi(() => interactions.IsBackgroundIdle);
        SettleWorkers(interactions);
        Assert.Equal(holdsTheKeys, interactions.IsPopoverOpen);
    });

    /// <summary>Plan 47 CB-38c (E13): the host's word that the keys are in the
    /// popover's content counts only while the popover is open; a closed one
    /// has no content to hold them.</summary>
    [Fact]
    public void AClosedPopoverHoldsNoKeysInItsContent() => RunOnSta(() =>
    {
        using InteractionFixture fixture = InteractionFixture.Create("# Source\n\n![[target#Destination]]\n");
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = OpenSourceTab(session, announcements);
        EditorInteractionCoordinator interactions = tab.EditorInteractions!;
        Assert.False(interactions.IsPopoverOpen, "premise: a popover is open");

        interactions.PopoverContentKeys(true);

        Assert.False(interactions.ContentHoldsTheKeysForTests, "a closed popover took the keys into its content");
    });

    /// <summary>Plan 47 CB-38c (E14): a reload whose carry fails drops the
    /// popover, closed as a reload without a carry leaves it, and writes the
    /// host's diagnostic, naming the failure's type and nothing of the note.</summary>
    [Fact]
    public void ACarryThatFailsIsLoggedAndThePopoverClosed() => RunOnSta(() =>
    {
        using InteractionFixture fixture = InteractionFixture.Create("# Source\n\n![[target#Destination]]\n");
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = OpenSourceTab(session, announcements);
        EditorInteractionCoordinator interactions = tab.EditorInteractions!;
        Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[target#Destination]]")));
        WaitForUi(() => !interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal));
        SettleWorkers(interactions);
        interactions.PopoverKeysEntered();
        tab.PopoverCarryFaultForTests = () => throw new CarryFaultForTestsException();
        var logged = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Action<string>? previous = HostLog.ObserverForTests;
        HostLog.ObserverForTests = line =>
        {
            previous?.Invoke(line);
            logged.Enqueue(line);
        };
        try
        {
            tab.ReplaceItemWithReadText(tab.Item, File.ReadAllText(fixture.SourcePath));
        }
        finally
        {
            HostLog.ObserverForTests = previous;
            tab.PopoverCarryFaultForTests = null;
        }

        Assert.NotSame(interactions, tab.EditorInteractions);
        Assert.False(tab.EditorInteractions!.IsPopoverOpen, "the failed carry left a popover open");
        Assert.Contains($"SlateWindows.EditorPopoverCarryFailed ({nameof(CarryFaultForTestsException)})", logged);
        Assert.DoesNotContain(logged, line => line.Contains(fixture.SourcePath, StringComparison.Ordinal));
    });

    private sealed class CarryFaultForTestsException : Exception
    {
    }

    /// <summary>Plan 47 CB-38c (E11): the card's signature writes a nested
    /// reason field by field, so two reasons whose fields spell the same text
    /// once joined are told apart, and it counts what the built card shows of
    /// an image's decode, so a picture that decodes now, after a decode that
    /// failed, is a change.</summary>
    [Fact]
    public void ACardsSignatureTellsApartReasonsAndDecodeOutcomes() => RunOnSta(() =>
    {
        static EmbedResolution Nesting(EmbedUnresolvedReason reason) =>
            new EmbedResolution.Section(
                "target.md",
                "Destination",
                "Body ![[x]]",
                [new NestedEmbed("x", 5, 11, new EmbedResolution.Unresolved(reason))]);

        EmbedResolution first = Nesting(new EmbedUnresolvedReason.HeadingNotFound("x, Heading = y", "z"));
        EmbedResolution second = Nesting(new EmbedUnresolvedReason.HeadingNotFound("x", "y, Heading = z"));
        EditorEmbedPreviewNode root = EditorInteractionCoordinator.BuildEmbedPreviewForTests(first, truncated: false);
        Assert.NotEqual(
            EditorInteractionCoordinator.EmbedSignatureForTests(first, false, root),
            EditorInteractionCoordinator.EmbedSignatureForTests(second, false, root));

        var picture = new EmbedResolution.Image("pic.png", [1, 2, 3], "image/png", null);
        var decoded = new EditorEmbedPreviewNode(
            "pic", [new EditorEmbedPreviewPart("image/png", null)], new System.Windows.Media.DrawingImage(), "pic.png",
            IsDisclosure: true, InitiallyExpanded: true, IsWarning: false);
        EditorEmbedPreviewNode failed = decoded with
        {
            Parts = [new EditorEmbedPreviewPart("Could not decode image. MIME: image/png.", null)],
            Image = null,
            IsWarning = true,
        };
        Assert.NotEqual(
            EditorInteractionCoordinator.EmbedSignatureForTests(picture, false, decoded),
            EditorInteractionCoordinator.EmbedSignatureForTests(picture, false, failed));
    });

    /// <summary>Plan 47 CB-38c (R6): the resolve a kept popover's follow starts
    /// is one request like every other: tracked, so the close's drain waits for
    /// it, and its walk cancelled where every request's is, at a close and at
    /// the coordinator's disposal (#1279).</summary>
    [Theory]
    [InlineData("close")]
    [InlineData("dispose")]
    public void AFollowsResolveIsTrackedAndCancelledWhereEveryRequestIs(string retire) => RunOnSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        using InteractionFixture fixture = InteractionFixture.Create("# Source\n\n![[target#Destination]]\n");
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using var parking = new ManualResetEventSlim();
        using var parked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: announcements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: worker =>
            {
                if (worker is EditorInteractionWorkerKind.EmbedPreview && parking.IsSet)
                {
                    parked.Set();
                    _ = Parks.Hold(release, fact);
                }
                return null;
            });
        try
        {
            EditorInteractionCoordinator interactions = tab.EditorInteractions!;
            interactions.RefreshMathRangesForTests();
            interactions.RefreshArtifactCacheForTests();
            Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[target#Destination]]")));
            WaitForUi(() => !interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal));
            SettleWorkers(interactions);
            interactions.PopoverKeysEntered();
            parking.Set();

            interactions.InvalidateExternalState();
            Assert.True(interactions.IsPopoverOpen, "the outside change closed the popover the keys are in");
            WaitForUi(() => parked.IsSet);
            Assert.True(interactions.LiveWorkersForTests > 0, "the follow's resolve is not tracked");
            Assert.False(interactions.WhenBackgroundWorkDrained().IsCompleted, "the close's drain does not wait for the follow's resolve");

            switch (retire)
            {
                case "close": interactions.ClosePopoverCommand.Execute(null); break;
                case "dispose": tab.Dispose(); break;
                default: throw new ArgumentOutOfRangeException(nameof(retire), retire, null);
            }
            release.Set();

            SettleWorkers(interactions);
            Assert.Equal(1, interactions.EmbedResolvesCancelledForTests);
            Assert.Single(announcements.OfType<A11yEvent.EmbedPreviewShown>());
        }
        finally
        {
            release.Set();
            tab.Dispose();
        }
    });

    /// <summary>Plan 47 CB-38c (R20): after a kept popover's follow, and after a
    /// reload carried it into a new coordinator, Ctrl+E on the same embed is
    /// recognized as the request the popover already shows: nothing is asked
    /// for again and nothing is said.</summary>
    [Theory]
    [InlineData("follow")]
    [InlineData("carry")]
    public void AFollowedOrCarriedRequestKeepsCtrlEsSpanKey(string how) => RunOnSta(() =>
    {
        using InteractionFixture fixture = InteractionFixture.Create("# Source\n\n![[target#Destination]]\n");
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = OpenSourceTab(session, announcements);
        EditorInteractionCoordinator interactions = tab.EditorInteractions!;
        int embed = Inside(tab.Text, "![[target#Destination]]");
        Assert.True(interactions.PreviewEmbedAt(embed));
        WaitForUi(() => !interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal));
        SettleWorkers(interactions);
        interactions.PopoverKeysEntered();

        if (how == "follow")
        {
            interactions.InvalidateExternalState();
        }
        else
        {
            tab.ReplaceItemWithReadText(tab.Item, File.ReadAllText(fixture.SourcePath));
            interactions = tab.EditorInteractions!;
            interactions.RefreshMathRangesForTests();
            interactions.RefreshArtifactCacheForTests();
        }

        SettleWorkers(interactions);
        Assert.True(interactions.IsPopoverOpen, $"the popover did not survive the {how}");
        announcements.Clear();
        Assert.True(interactions.PreviewEmbedAt(embed));
        SettleWorkers(interactions);

        Assert.DoesNotContain(
            announcements,
            item => item is A11yEvent.EmbedPreviewShown or A11yEvent.EmbedPreviewUnavailable);
        Assert.True(interactions.IsPopoverOpen);
    });

    /// <summary>Plan 47 CB-38c (the second delta red team's M2): a card with the
    /// keys in the popover; another writer rewrites the embed's line together
    /// with another line, indexed and adopted in place, so the follow proves
    /// nothing and asks for nothing. A second follow in the same run (the
    /// session's generation unchanged) finds the note's text the one the first
    /// left and asks for nothing either: the write that proved nothing asks for
    /// nothing itself. A later run, the target changed, resolves the shown link
    /// again in place.</summary>
    [Fact]
    public void AnUnprovedWriteAsksForNothingAtASecondFollowInItsRun() => RunOnSta(() =>
    {
        using InteractionFixture fixture = InteractionFixture.Create("# Source\n\n![[target#Destination]]\n\nTail.\n");
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        int resolves = 0;
        var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: announcements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: worker =>
            {
                if (worker is EditorInteractionWorkerKind.EmbedPreview)
                {
                    _ = Interlocked.Increment(ref resolves);
                }

                return null;
            });
        try
        {
            EditorInteractionCoordinator interactions = tab.EditorInteractions!;
            interactions.RefreshMathRangesForTests();
            interactions.RefreshArtifactCacheForTests();
            Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[target#Destination]]")));
            WaitForUi(() => !interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal));
            SettleWorkers(interactions);
            interactions.PopoverKeysEntered();
            Assert.Equal(1, Volatile.Read(ref resolves));

            fixture.Rewrite(
                "source.md",
                File.ReadAllText(fixture.SourcePath)
                    .Replace("![[target#Destination]]", "Rewritten: ![[target#Destination]]", StringComparison.Ordinal)
                    .Replace("Tail.", "Tail, changed.", StringComparison.Ordinal));
            using (var cancel = new CancelToken())
            {
                _ = session.Rescan(cancel);
            }

            Assert.True(tab.RebaselineToRead(session.ReadTextIdentified("source.md")), "premise: the tab did not adopt the bytes");
            WaitForUi(() => interactions.FollowsSettledForTests > 0);
            SettleWorkers(interactions);
            Assert.True(interactions.IsPopoverOpen, "the unproved write closed the popover");
            Assert.Equal(1, Volatile.Read(ref resolves));

            int follows = interactions.FollowsSettledForTests;
            interactions.InvalidateExternalState();
            WaitForUi(() => interactions.FollowsSettledForTests > follows);
            SettleWorkers(interactions);
            Assert.Equal(1, Volatile.Read(ref resolves));

            follows = interactions.FollowsSettledForTests;
            fixture.Rewrite("target.md", File.ReadAllText(Path.Combine(fixture.Root, "target.md")) + "A line another program added.\n");
            using (var cancel = new CancelToken())
            {
                _ = session.Rescan(cancel);
            }

            interactions.InvalidateExternalState();
            WaitForUi(() => interactions.FollowsSettledForTests > follows);
            SettleWorkers(interactions);
            Assert.True(interactions.IsPopoverOpen, "the later run closed the popover");
            Assert.Equal(2, Volatile.Read(ref resolves));
            Assert.Single(announcements.OfType<A11yEvent.EmbedPreviewShown>());
        }
        finally
        {
            tab.Dispose();
        }
    });

    /// <summary>Plan 47 CB-38c (the second delta red team's L6): a preview still
    /// loading with the keys in the popover; another writer's bytes, a line
    /// added at the note's end, are indexed and adopted in place. The preview is
    /// asked for again with the embed it shows, and the follow, once the note's
    /// links are read, proves that very embed at the same place: the request in
    /// flight stands. Two resolves in all, Ctrl+E's and the ask-again's, and
    /// the preview is said once. Its outcome keeps the place the follow proved,
    /// so a later rewrite of the embed's line alone, which the place before the
    /// added line would not prove, is followed: a third resolve, and nothing
    /// more is said.</summary>
    [Fact]
    public void AFollowThatProvesTheEmbedAskedForAgainAsksForNothingMore() => RunOnSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        using InteractionFixture fixture = InteractionFixture.Create("# Source\n\n![[target#Destination]]\n\nTail.\n");
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        int resolves = 0;
        using var parked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: announcements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: worker =>
            {
                if (worker is EditorInteractionWorkerKind.EmbedPreview)
                {
                    _ = Interlocked.Increment(ref resolves);
                    parked.Set();
                    _ = Parks.Hold(release, fact);
                }

                return null;
            });
        try
        {
            EditorInteractionCoordinator interactions = tab.EditorInteractions!;
            interactions.RefreshMathRangesForTests();
            interactions.RefreshArtifactCacheForTests();
            Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, "![[target#Destination]]")));
            WaitForUi(() => parked.IsSet);
            interactions.PopoverKeysEntered();
            Assert.StartsWith("Loading", interactions.PopoverTitle, StringComparison.Ordinal);

            fixture.Rewrite("source.md", File.ReadAllText(fixture.SourcePath) + "\nA line another program added.\n");
            using (var cancel = new CancelToken())
            {
                _ = session.Rescan(cancel);
            }

            Assert.True(tab.RebaselineToRead(session.ReadTextIdentified("source.md")), "premise: the tab did not adopt the bytes");
            WaitForUi(() => interactions.FollowsSettledForTests > 0);
            DrainUi();
            release.Set();
            SettleWorkers(interactions);

            Assert.True(interactions.IsPopoverOpen, "the popover closed");
            Assert.False(interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal), $"the preview never resolved: '{interactions.PopoverTitle}'");
            Assert.Equal(2, Volatile.Read(ref resolves));
            Assert.Single(announcements.OfType<A11yEvent.EmbedPreviewShown>());

            int follows = interactions.FollowsSettledForTests;
            fixture.Rewrite(
                "source.md",
                File.ReadAllText(fixture.SourcePath).Replace("![[target#Destination]]", "Now: ![[target#Destination]]", StringComparison.Ordinal));
            using (var cancel = new CancelToken())
            {
                _ = session.Rescan(cancel);
            }

            Assert.True(tab.RebaselineToRead(session.ReadTextIdentified("source.md")), "premise: the tab did not adopt the rewrite");
            WaitForUi(() => interactions.FollowsSettledForTests > follows);
            SettleWorkers(interactions);
            Assert.True(interactions.IsPopoverOpen, "the rewrite closed the popover");
            Assert.Equal(3, Volatile.Read(ref resolves));
            Assert.Single(announcements.OfType<A11yEvent.EmbedPreviewShown>());
        }
        finally
        {
            release.Set();
            tab.Dispose();
        }
    });

    /// <summary>Plan 47 CB-38c (Codex round 5 on the second red team's fold):
    /// a picture's preview still loading, the keys in the popover; another
    /// program rewrites the picture's alias at the same length, indexed and
    /// adopted in place. The preview is asked for again with the embed it
    /// shows, and the follow proves the rewritten embed at the same span and
    /// line; core gives an image its display text as its alt, so that is
    /// another request, asked for the embed as it is now: the card and its one
    /// sentence name the new alt. (Ctrl+E previews only an embed span, so it
    /// never opens a Markdown image, but the follow reads every link core
    /// marks as an embed, a Markdown image included, and the same comparison
    /// holds for it: the next fact.)</summary>
    [Fact]
    public void AFollowThatProvesARewrittenAltAsksForTheEmbedAsItIsNow() => RunOnSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        const string embed = "![[photo.png|Profit 2025]]";
        using InteractionFixture fixture = InteractionFixture.Create($"# Source\n\n{embed}\n\nTail.\n");
        File.WriteAllBytes(Path.Combine(fixture.Root, "photo.png"), new byte[16]);
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using var parked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: announcements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: worker =>
            {
                if (worker is EditorInteractionWorkerKind.EmbedPreview)
                {
                    parked.Set();
                    _ = Parks.Hold(release, fact);
                }

                return null;
            });
        try
        {
            EditorInteractionCoordinator interactions = tab.EditorInteractions!;
            interactions.RefreshMathRangesForTests();
            interactions.RefreshArtifactCacheForTests();
            Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, embed)), "premise: Ctrl+E did not take the picture");
            WaitForUi(() => parked.IsSet);
            interactions.PopoverKeysEntered();
            Assert.StartsWith("Loading", interactions.PopoverTitle, StringComparison.Ordinal);

            fixture.Rewrite(
                "source.md",
                File.ReadAllText(fixture.SourcePath).Replace("Profit 2025", "Profit 2026", StringComparison.Ordinal));
            using (var cancel = new CancelToken())
            {
                _ = session.Rescan(cancel);
            }

            Assert.True(tab.RebaselineToRead(session.ReadTextIdentified("source.md")), "premise: the tab did not adopt the bytes");
            WaitForUi(() => interactions.FollowsSettledForTests > 0);
            DrainUi();
            release.Set();
            SettleWorkers(interactions);

            Assert.True(interactions.IsPopoverOpen, "the popover closed");
            Assert.False(interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal), $"the preview never resolved: '{interactions.PopoverTitle}'");
            A11yEvent.EmbedPreviewShown shown = Assert.Single(announcements.OfType<A11yEvent.EmbedPreviewShown>());
            Assert.Equal(new ResolvedEmbed.Image("photo.png", "Profit 2026"), shown.Resolved);
            Assert.Equal("Embed preview for photo.png. Embedded image: Profit 2026.", interactions.PopoverAutomationName);
            Assert.Equal("Embedded image: Profit 2026", interactions.PopoverEmbedRoot!.Title);
        }
        finally
        {
            release.Set();
            tab.Dispose();
        }
    });

    /// <summary>Plan 47 CB-38c (Codex round 6, C6-1): a picture's preview still
    /// loading, the keys in the popover. Another program puts a Markdown image
    /// in the embed's place; core marks a Markdown image as an embed, so the
    /// follow proves it and asks for it, and the preview loads it. While that
    /// loads, the program rewrites the image's alt at the same length: the
    /// follow proves the image at the same span and line with another display
    /// text, which core gives the image as its alt, and asks for the image as
    /// it is now. The card and its one sentence name the Markdown image's new
    /// alt. Two rows: the Markdown image as long as the picture's embed, so the
    /// follow tells them apart by the display text alone, and of another
    /// length, so the follow asks for the image by its span and the display
    /// text alone tells the rewritten alt apart.</summary>
    [Theory]
    [InlineData("Revenue", true)]
    [InlineData("Sales", false)]
    public void AFollowToAMarkdownImageAsksForItsRewrittenAlt(string alt, bool sameLength) => RunOnSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        const string embed = "![[photo.png|Profit 2025]]";
        string image = $"![{alt} 2025](photo.png)";
        Assert.True(
            sameLength == (System.Text.Encoding.UTF8.GetByteCount(image) == System.Text.Encoding.UTF8.GetByteCount(embed)),
            "premise: the row's lengths");
        using InteractionFixture fixture = InteractionFixture.Create($"# Source\n\n{embed}\n\nTail.\n");
        File.WriteAllBytes(Path.Combine(fixture.Root, "photo.png"), new byte[16]);
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using var parked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: announcements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: worker =>
            {
                if (worker is EditorInteractionWorkerKind.EmbedPreview)
                {
                    parked.Set();
                    _ = Parks.Hold(release, fact);
                }

                return null;
            });
        try
        {
            EditorInteractionCoordinator interactions = tab.EditorInteractions!;
            interactions.RefreshMathRangesForTests();
            interactions.RefreshArtifactCacheForTests();
            Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, embed)), "premise: Ctrl+E did not take the picture");
            WaitForUi(() => parked.IsSet);
            interactions.PopoverKeysEntered();
            Assert.StartsWith("Loading", interactions.PopoverTitle, StringComparison.Ordinal);

            fixture.Rewrite(
                "source.md",
                File.ReadAllText(fixture.SourcePath).Replace(embed, image, StringComparison.Ordinal));
            using (var cancel = new CancelToken())
            {
                _ = session.Rescan(cancel);
            }

            Assert.True(tab.RebaselineToRead(session.ReadTextIdentified("source.md")), "premise: the tab did not adopt the Markdown image");
            WaitForUi(() => interactions.FollowsSettledForTests > 0);
            DrainUi();
            Assert.True(interactions.IsPopoverOpen, "premise: the Markdown image closed the popover");
            Assert.StartsWith("Loading", interactions.PopoverTitle, StringComparison.Ordinal);

            int follows = interactions.FollowsSettledForTests;
            fixture.Rewrite(
                "source.md",
                File.ReadAllText(fixture.SourcePath).Replace($"{alt} 2025", $"{alt} 2026", StringComparison.Ordinal));
            using (var cancel = new CancelToken())
            {
                _ = session.Rescan(cancel);
            }

            Assert.True(tab.RebaselineToRead(session.ReadTextIdentified("source.md")), "premise: the tab did not adopt the rewritten alt");
            WaitForUi(() => interactions.FollowsSettledForTests > follows);
            DrainUi();
            release.Set();
            SettleWorkers(interactions);

            Assert.True(interactions.IsPopoverOpen, "the popover closed");
            Assert.False(interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal), $"the preview never resolved: '{interactions.PopoverTitle}'");
            A11yEvent.EmbedPreviewShown shown = Assert.Single(announcements.OfType<A11yEvent.EmbedPreviewShown>());
            Assert.Equal(new ResolvedEmbed.Image("photo.png", $"{alt} 2026"), shown.Resolved);
            Assert.Equal($"Embed preview for photo.png. Embedded image: {alt} 2026.", interactions.PopoverAutomationName);
            Assert.Equal($"Embedded image: {alt} 2026", interactions.PopoverEmbedRoot!.Title);
        }
        finally
        {
            release.Set();
            tab.Dispose();
        }
    });

    /// <summary>R-8: every outcome the resolver can give a top-level preview
    /// other than a card — each structured unresolved result, and a
    /// resolver that throws (a vault error, raw or structured, and any
    /// other exception) — is announced with ITS reason, through the real
    /// path: the resolve runs or throws, and the catch, the publish and
    /// the presenter run as shipped. The exact event and its fields come
    /// first, so a mapping that collapsed failures into one reason — and
    /// spoke false recovery information — fails every other row. Only
    /// then the surfaces: the popover's body, its name and the live tree's
    /// UIA name are that one core rendering, so the host's card wording
    /// (Describe) reaches none of them. (The depth limit is unreachable at
    /// the top level; the presenter fact below covers it.)</summary>
    [Theory]
    [InlineData("target-not-found")]
    [InlineData("heading-not-found")]
    [InlineData("block-not-found")]
    [InlineData("read-error")]
    [InlineData("thrown-vault-db")]
    [InlineData("thrown-vault-structured")]
    [InlineData("thrown-other")]
    [InlineData("thrown-empty-message")]
    public void AnUnresolvedEmbedIsWordedByCoreOnEverySurface(string outcome) =>
        RunOnSta(() =>
        {
            (string Embed, string Target, EmbedUnresolvedReason Reason, Exception? Thrown, string Expected) row =
                outcome switch
                {
                    "target-not-found" => (
                        "![[missing]]",
                        "missing",
                        new EmbedUnresolvedReason.TargetNotFound("missing"),
                        null,
                        "Embed preview for missing. Target not found: missing."),
                    "heading-not-found" => (
                        "![[target#Nope]]",
                        "target",
                        new EmbedUnresolvedReason.HeadingNotFound("target.md", "Nope"),
                        null,
                        "Embed preview for target. Heading not found: Nope in target.md."),
                    "block-not-found" => (
                        "![[target#^nope]]",
                        "target",
                        new EmbedUnresolvedReason.BlockNotFound("target.md", "nope"),
                        null,
                        "Embed preview for target. Block not found: nope in target.md."),
                    // Indexed while readable, then made invalid UTF-8 below:
                    // the link resolves and core's read fails.
                    "read-error" => (
                        "![[unreadable]]",
                        "unreadable",
                        new EmbedUnresolvedReason.ReadError("file at \"unreadable.md\" is not valid UTF-8"),
                        null,
                        "Embed preview for unreadable. Could not read embed: file at \"unreadable.md\" is not valid UTF-8."),
                    // A corrupt index fails core's first lookup; Db's detail is
                    // its own text.
                    "thrown-vault-db" => (
                        "![[target]]",
                        "target",
                        new EmbedUnresolvedReason.ReadError("sqlite error: database disk image is malformed"),
                        new VaultException.Db("sqlite error: database disk image is malformed"),
                        "Embed preview for target. Could not read embed: sqlite error: database disk image is malformed."),
                    // A structured error reads as core words it, never as the
                    // binding's "@path=…, @reason=…".
                    "thrown-vault-structured" => (
                        "![[target]]",
                        "target",
                        new EmbedUnresolvedReason.ReadError("Invalid path ../out.md: escapes the vault"),
                        new VaultException.InvalidPath("../out.md", "escapes the vault"),
                        "Embed preview for target. Could not read embed: Invalid path ../out.md: escapes the vault."),
                    "thrown-other" => (
                        "![[target]]",
                        "target",
                        new EmbedUnresolvedReason.ReadError("The resolver was torn down."),
                        new InvalidOperationException("The resolver was torn down."),
                        "Embed preview for target. Could not read embed: The resolver was torn down."),
                    // An exception with an empty message: the event carries
                    // what the error said (nothing), and core's sentence
                    // stands alone, never "Could not read embed:.".
                    "thrown-empty-message" => (
                        "![[target]]",
                        "target",
                        new EmbedUnresolvedReason.ReadError(string.Empty),
                        new InvalidOperationException(string.Empty),
                        "Embed preview for target. Could not read embed."),
                    _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
                };
            using InteractionFixture fixture = InteractionFixture.Create($"# Source\n\n{row.Embed}\n");
            File.WriteAllText(Path.Combine(fixture.Root, "unreadable.md"), "# Readable at scan time\n");
            using VaultSession session = ScannedSession(fixture);
            File.WriteAllBytes(Path.Combine(fixture.Root, "unreadable.md"), [0xff, 0xfe, 0xff]);
            var announcements = new List<A11yEvent>();
            using var tab = new WorkspaceTabViewModel(
                session,
                new WorkspaceTabState(
                    Guid.NewGuid(),
                    new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
                announce: announcements.Add,
                startInteractionBackgroundWork: false,
                interactionBackgroundFaultForTests: worker =>
                    worker is EditorInteractionWorkerKind.EmbedPreview ? row.Thrown : null);
            EditorInteractionCoordinator interactions = tab.EditorInteractions!;
            interactions.RefreshMathRangesForTests();
            interactions.RefreshArtifactCacheForTests();

            Assert.True(interactions.PreviewEmbedAt(Inside(tab.Text, row.Embed)));
            Assert.Empty(announcements);
            WaitForUi(() => !interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal));

            // The event and its fields first: this reason variant with this
            // payload, not merely some unavailable line.
            var unavailable = Assert.IsType<A11yEvent.EmbedPreviewUnavailable>(Assert.Single(announcements));
            Assert.Equal(row.Target, unavailable.Target);
            Assert.Equal(row.Reason, unavailable.Reason);
            if (row.Thrown is VaultException error)
            {
                Assert.Equal(
                    SlateUniffiMethods.VaultErrorDetail(error),
                    Assert.IsType<EmbedUnresolvedReason.ReadError>(unavailable.Reason).Message);
            }

            // Then every surface: one core rendering.
            Assert.Equal(row.Expected, SlateUniffiMethods.A11yRender(unavailable).Text);
            Assert.Equal(row.Expected, interactions.PopoverBody);
            Assert.Equal(row.Expected, interactions.PopoverAutomationName);
            Assert.Null(interactions.PopoverEmbedRoot);
            AssertTheLiveTreeExposes(tab, row.Expected);
        });

    /// <summary>The shipped popover template, bound to the tab, exposes
    /// <paramref name="sentence"/> as the popover's UIA name and as the
    /// text of its body.</summary>
    private static void AssertTheLiveTreeExposes(WorkspaceTabViewModel tab, string sentence)
    {
        var resources = (System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(
            new Uri("/SlateWindows;component/WorkspaceTemplates.xaml", UriKind.Relative));
        var template = (System.Windows.DataTemplate)resources["WorkspaceTabContentTemplate"];
        var root = (System.Windows.FrameworkElement)template.LoadContent();
        root.DataContext = tab;
        var window = new System.Windows.Window { Content = root };
        try
        {
            window.Show();
            root.UpdateLayout();
            root.Dispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
            root.UpdateLayout();

            var popover = (System.Windows.UIElement)Assert.Single(
                LogicalDescendants(root),
                element => System.Windows.Automation.AutomationProperties.GetAutomationId(element)
                    == "EditorInteractionPopover");
            System.Windows.Automation.Peers.AutomationPeer peer =
                System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(popover);
            Assert.Equal(sentence, peer.GetName());
            System.Windows.Controls.TextBox body = Assert.Single(
                LogicalDescendants(popover).OfType<System.Windows.Controls.TextBox>(),
                box => System.Windows.Automation.AutomationProperties.GetName(box) == "Preview content");
            Assert.Equal(sentence, body.Text);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>R-8, every reason the presenter can be handed — including the
    /// depth limit, which a top-level preview cannot reach through the
    /// resolver: announcement, body and name are one core rendering.</summary>
    [Fact]
    public void EveryUnavailableReasonIsOneCoreRenderingOnEverySurface()
    {
        using InteractionFixture fixture = InteractionFixture.Create();
        using VaultSession session = ScannedSession(fixture);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = OpenSourceTab(session, announcements);
        EditorInteractionCoordinator interactions = tab.EditorInteractions!;

        foreach ((EmbedUnresolvedReason reason, string expected) in new (EmbedUnresolvedReason, string)[]
        {
            (new EmbedUnresolvedReason.TargetNotFound("X"), "Embed preview for X. Target not found: X."),
            (new EmbedUnresolvedReason.HeadingNotFound("x.md", "H"), "Embed preview for X. Heading not found: H in x.md."),
            (new EmbedUnresolvedReason.BlockNotFound("x.md", "b1"), "Embed preview for X. Block not found: b1 in x.md."),
            (new EmbedUnresolvedReason.DepthLimitReached(), "Embed preview for X. Nested embed depth limit reached."),
            (new EmbedUnresolvedReason.ReadError("disk on fire"), "Embed preview for X. Could not read embed: disk on fire."),
        })
        {
            announcements.Clear();
            interactions.PresentUnavailableEmbedForTests("X", 3, reason);

            var unavailable = Assert.IsType<A11yEvent.EmbedPreviewUnavailable>(Assert.Single(announcements));
            Assert.Equal(reason, unavailable.Reason);
            Assert.Equal(expected, SlateUniffiMethods.A11yRender(unavailable).Text);
            Assert.Equal(expected, interactions.PopoverBody);
            Assert.Equal(expected, interactions.PopoverAutomationName);
            Assert.Null(interactions.PopoverEmbedRoot);
        }
    }

    /// <summary>W7-7 (#1251, R-8): WPF disables caret navigation in a
    /// read-only TextBox that hides its caret, so Down scrolled the
    /// focusable host instead and the reader heard line 1 again. Both
    /// preview bodies keep a caret, and the popover's scroll host is not a
    /// focus stop of its own that would take the arrows.</summary>
    [Fact]
    public void PreviewTextKeepsACaretAndTheScrollHostIsNotAFocusStop() =>
        RunOnSta(() =>
        {
            // The card renderer the popover and the embeds leaf share.
            var view = new EditorEmbedPreviewView
            {
                Root = new EditorEmbedPreviewNode(
                    "Embedded note: a.md",
                    [new EditorEmbedPreviewPart("# A\nSecond line\n", null)],
                    null,
                    "a.md",
                    IsDisclosure: true,
                    InitiallyExpanded: true,
                    IsWarning: false),
            };
            System.Windows.Controls.TextBox embedded = Assert.Single(
                LogicalDescendants(view).OfType<System.Windows.Controls.TextBox>());
            Assert.True(embedded.IsReadOnly);
            Assert.True(embedded.IsReadOnlyCaretVisible);

            // The popover itself, from the shipped template.
            var resources = (System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/SlateWindows;component/WorkspaceTemplates.xaml", UriKind.Relative));
            var template = (System.Windows.DataTemplate)resources["WorkspaceTabContentTemplate"];
            var root = (System.Windows.DependencyObject)template.LoadContent();
            System.Windows.DependencyObject popover = Assert.Single(
                LogicalDescendants(root),
                element => System.Windows.Automation.AutomationProperties.GetAutomationId(element)
                    == "EditorInteractionPopover");
            System.Windows.Controls.ScrollViewer host = Assert.Single(
                LogicalDescendants(popover).OfType<System.Windows.Controls.ScrollViewer>(),
                scroller => System.Windows.Automation.AutomationProperties.GetName(scroller)
                    == "Scrollable embed preview");
            Assert.False(host.Focusable);
            System.Windows.Controls.TextBox body = Assert.Single(
                LogicalDescendants(popover).OfType<System.Windows.Controls.TextBox>(),
                box => System.Windows.Automation.AutomationProperties.GetName(box) == "Preview content");
            Assert.True(body.IsReadOnly);
            Assert.True(body.IsReadOnlyCaretVisible);
        });

    private static IEnumerable<System.Windows.DependencyObject> LogicalDescendants(
        System.Windows.DependencyObject root)
    {
        foreach (object child in System.Windows.LogicalTreeHelper.GetChildren(root))
        {
            if (child is System.Windows.DependencyObject element)
            {
                yield return element;
                foreach (System.Windows.DependencyObject nested in LogicalDescendants(element))
                {
                    yield return nested;
                }
            }
        }
    }

    private static void RunOnSta(Action action) =>
        StaThread.Run(action, TimeSpan.FromSeconds(30), "STA preview test timed out.");

    private static VaultSession ScannedSession(InteractionFixture fixture)
    {
        VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        return session;
    }

    private static WorkspaceTabViewModel OpenSourceTab(
        VaultSession session,
        List<A11yEvent> announcements)
    {
        var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: announcements.Add,
            startInteractionBackgroundWork: false);
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(
            tab.EditorInteractions);
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();
        return tab;
    }

    [Fact]
    public void DirtyTaskAndSavedRecordActions_FailClosedWithoutLosingEditorText()
    {
        using InteractionFixture fixture = InteractionFixture.Create();
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var announcements = new List<A11yEvent>();
        using var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: announcements.Add,
            startInteractionBackgroundWork: false);
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(
            tab.EditorInteractions);
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();
        string diskBefore = File.ReadAllText(fixture.SourcePath);

        tab.Text += "\nUnsaved authority.\n";

        Assert.True(interactions.ActivateAt(Inside(tab.Text, "- [ ] task")));
        Assert.Contains(announcements, item => item is A11yEvent.TaskToggleUnsaved);
        Assert.Equal(diskBefore, File.ReadAllText(fixture.SourcePath));
        Assert.EndsWith("Unsaved authority.\n", tab.Text, StringComparison.Ordinal);

        Assert.True(interactions.ActivateAt(Inside(tab.Text, "[[target#Destination]]")));
        Assert.Contains(
            announcements,
            item => item is A11yEvent.HostComposed composed
                && composed.Text.Contains("Save source.md", StringComparison.Ordinal));
    }

    [Fact]
    public void EarlyEmbedPreview_ReplaysOnceAndDropsEditedOrDeactivatedRequests()
    {
        using InteractionFixture fixture = InteractionFixture.Create(
            "![[target#Destination]]\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);

        using var active = OpenPendingPreviewTab(session);
        EditorInteractionCoordinator activeInteractions = active.EditorInteractions!;
        int activeFocusRequests = 0;
        activeInteractions.PopoverFocusRequested += (_, _) => activeFocusRequests++;

        activeInteractions.RefreshMathRangesForTests();
        Assert.True(activeInteractions.PreviewEmbedAt(0));
        Assert.False(activeInteractions.IsPopoverOpen);
        ulong generationBefore = session.InteractionGeneration();
        _ = session.ToggleTaskStatus("unrelated.md", 0, "x", null);
        Assert.NotEqual(generationBefore, session.InteractionGeneration());
        activeInteractions.InvalidateExternalState();
        activeInteractions.RefreshArtifactCacheForTests();
        Assert.True(activeInteractions.IsPopoverOpen);
        Assert.Equal(1, activeFocusRequests);
        activeInteractions.RefreshMathRangesForTests();
        activeInteractions.RefreshArtifactCacheForTests();
        Assert.Equal(1, activeFocusRequests);
        activeInteractions.ClosePopoverCommand.Execute(null);

        using var deactivated = OpenPendingPreviewTab(session);
        EditorInteractionCoordinator deactivatedInteractions = deactivated.EditorInteractions!;
        int deactivatedFocusRequests = 0;
        deactivatedInteractions.PopoverFocusRequested += (_, _) =>
            deactivatedFocusRequests++;
        Assert.True(deactivatedInteractions.PreviewEmbedAt(0));
        deactivated.Deactivate();
        deactivatedInteractions.RefreshMathRangesForTests();
        deactivatedInteractions.RefreshArtifactCacheForTests();
        Assert.False(deactivatedInteractions.IsPopoverOpen);
        Assert.Equal(0, deactivatedFocusRequests);

        using var edited = OpenPendingPreviewTab(session);
        EditorInteractionCoordinator editedInteractions = edited.EditorInteractions!;
        int editedFocusRequests = 0;
        editedInteractions.PopoverFocusRequested += (_, _) => editedFocusRequests++;
        Assert.True(editedInteractions.PreviewEmbedAt(0));
        edited.Text += "\nStale pending request.\n";
        editedInteractions.RefreshMathRangesForTests();
        editedInteractions.RefreshArtifactCacheForTests();
        Assert.False(editedInteractions.IsPopoverOpen);
        Assert.Equal(0, editedFocusRequests);
    }

    [Fact]
    public void ProductionBackgroundCache_ReplaysImmediateOffsetZeroEmbedPreview()
    {
        using InteractionFixture fixture = InteractionFixture.Create(
            "![[target#Destination]]\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        using var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")));
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(
            tab.EditorInteractions);
        int focusRequests = 0;
        interactions.PopoverFocusRequested += (_, _) => focusRequests++;

        Assert.True(interactions.PreviewEmbedAt(0));

        WaitForUi(() => interactions.IsPopoverOpen);
        Assert.Equal(1, focusRequests);
    }

    [Fact]
    public void BackgroundWorkers_RetryTransientFaultsAndRecover()
    {
        using InteractionFixture fixture = InteractionFixture.Create(
            "![[target#Destination]]\n[@doe]\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var attempts = new int[3];
        // The preview's own resolve is single-shot, not one of the retrying
        // workers this fact counts (W7-7 R-8).
        using var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            interactionBackgroundFaultForTests: kind =>
                kind is not EditorInteractionWorkerKind.EmbedPreview
                && Interlocked.Increment(ref attempts[(int)kind]) <= 2
                    ? new IOException("Injected transient worker fault.")
                    : null);
        EditorInteractionCoordinator interactions = tab.EditorInteractions!;

        Assert.True(interactions.PreviewEmbedAt(0));
        WaitForUi(() => interactions.IsPopoverOpen);
        interactions.ClosePopoverCommand.Execute(null);
        int citation = Inside(tab.Text, "[@doe]");
        WaitForUi(() =>
        {
            _ = interactions.ActivateAt(citation);
            return interactions.IsPopoverOpen;
        });

        Assert.StartsWith("Citation", interactions.PopoverAutomationName);
        Assert.All(attempts, count => Assert.InRange(count, 3, 6));
    }

    [Fact]
    public void BackgroundWorkers_BoundTerminalFaultsAndAnnounceFailures()
    {
        using InteractionFixture fixture = InteractionFixture.Create(
            "![[target#Destination]]\n[@doe]\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);

        var mathAnnouncements = new List<A11yEvent>();
        int mathAttempts = 0;
        using (var mathTab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: mathAnnouncements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: kind =>
                kind is EditorInteractionWorkerKind.Math
                    ? InjectTerminalFault(ref mathAttempts)
                    : null))
        {
            mathTab.EditorInteractions!.RefreshArtifactCacheForTests();
            Assert.True(mathTab.EditorInteractions.PreviewEmbedAt(0));
            WaitForUi(() => ContainsAnnouncement(
                mathAnnouncements,
                "Editor interaction classification could not be refreshed; try again."));
            Assert.Equal(3, mathAttempts);
            Assert.False(mathTab.EditorInteractions.IsPopoverOpen);
        }

        var artifactAnnouncements = new List<A11yEvent>();
        int artifactAttempts = 0;
        using (var artifactTab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: artifactAnnouncements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: kind =>
                kind is EditorInteractionWorkerKind.Artifact
                    ? InjectTerminalFault(ref artifactAttempts)
                    : null))
        {
            artifactTab.EditorInteractions!.RefreshMathRangesForTests();
            Assert.True(artifactTab.EditorInteractions.PreviewEmbedAt(0));
            WaitForUi(() => ContainsAnnouncement(
                artifactAnnouncements,
                "Editor interaction data could not be refreshed; try again."));
            Assert.Equal(3, artifactAttempts);
            Assert.False(artifactTab.EditorInteractions.IsPopoverOpen);
        }

        var citationAnnouncements = new List<A11yEvent>();
        int citationAttempts = 0;
        using var citationTab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: citationAnnouncements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: kind =>
                kind is EditorInteractionWorkerKind.Citation
                    ? InjectTerminalFault(ref citationAttempts)
                    : null);
        citationTab.EditorInteractions!.RefreshMathRangesForTests();
        Assert.True(citationTab.EditorInteractions.ActivateAt(
            Inside(citationTab.Text, "[@doe]")));
        WaitForUi(() => ContainsAnnouncement(
            citationAnnouncements,
            "Citation data could not be refreshed; try again."));
        Assert.Equal(3, citationAttempts);
        Assert.False(citationTab.EditorInteractions.IsPopoverOpen);
    }
    [Fact]
    public void StaleMathFailure_DoesNotCancelNewerSameRevisionPreview()
    {
        using InteractionFixture fixture = InteractionFixture.Create(
            "![[target#Destination]]\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var announcements = new List<A11yEvent>();
        using var thirdFailure = new ManualResetEventSlim();
        int attempts = 0;
        int fail = 1;
        using var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: announcements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: kind =>
            {
                // The preview's own resolve is single-shot, not one of the
                // retrying workers this fact counts (W7-7 R-8).
                if (kind is EditorInteractionWorkerKind.EmbedPreview)
                {
                    return null;
                }
                if (kind is not EditorInteractionWorkerKind.Math
                    || Volatile.Read(ref fail) == 0)
                {
                    Interlocked.Increment(ref attempts);
                    return null;
                }

                int attempt = Interlocked.Increment(ref attempts);
                if (attempt == 3)
                {
                    thirdFailure.Set();
                }
                return new IOException("Injected stale math failure.");
            });
        tab.EditorInteractions!.RefreshArtifactCacheForTests();

        Assert.True(tab.EditorInteractions.PreviewEmbedAt(0));
        Assert.True(thirdFailure.Wait(TimeSpan.FromSeconds(5)));
        Volatile.Write(ref fail, 0);
        Assert.True(tab.EditorInteractions.PreviewEmbedAt(0));

        WaitForUi(() => tab.EditorInteractions.IsPopoverOpen);
        Assert.Equal(4, attempts);
        Assert.False(ContainsAnnouncement(
            announcements,
            "Editor interaction classification could not be refreshed; try again."));
    }

    [Fact]
    public void Deactivation_DropsDelayedCitationAndTerminalFailureState()
    {
        CancellationToken fact = StaThread.Current;
        using InteractionFixture fixture = InteractionFixture.Create(
            "![[target#Destination]]\n[@doe]\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);

        using var citationStarted = new ManualResetEventSlim();
        using var releaseCitation = new ManualResetEventSlim();
        bool citationRanOut = false;
        var hoverAnnouncements = new List<A11yEvent>();
        using (var hoverTab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: hoverAnnouncements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: kind =>
            {
                if (kind is EditorInteractionWorkerKind.Citation)
                {
                    citationStarted.Set();
                    if (!Parks.Hold(releaseCitation, fact))
                    {
                        Volatile.Write(ref citationRanOut, true);
                    }
                }
                return null;
            }))
        {
            try
            {
                hoverTab.EditorInteractions!.HoverAt(Inside(hoverTab.Text, "[@doe]"));
                Assert.True(citationStarted.Wait(TimeSpan.FromSeconds(5)));
                WaitForUi(() =>
                    hoverTab.EditorInteractions.HasPendingCitationInteractionForTests);
                hoverTab.Deactivate();
                Assert.False(
                    hoverTab.EditorInteractions.HasPendingCitationInteractionForTests);
                releaseCitation.Set();
                WaitForUi(() =>
                    hoverTab.EditorInteractions.CitationCacheLoadCountForTests == 1);
                Assert.False(hoverTab.EditorInteractions.IsPopoverOpen);
                Assert.Empty(hoverAnnouncements);
            }
            finally
            {
                releaseCitation.Set();
            }

            Assert.False(Volatile.Read(ref citationRanOut), "the citation worker's park ran out before the fact released it");
        }

        using var artifactStarted = new ManualResetEventSlim();
        using var releaseArtifact = new ManualResetEventSlim();
        bool artifactRanOut = false;
        var terminalAnnouncements = new List<A11yEvent>();
        int artifactAttempts = 0;
        using var terminalTab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            announce: terminalAnnouncements.Add,
            startInteractionBackgroundWork: false,
            interactionBackgroundFaultForTests: kind =>
            {
                if (kind is not EditorInteractionWorkerKind.Artifact)
                {
                    return null;
                }
                Interlocked.Increment(ref artifactAttempts);
                artifactStarted.Set();
                if (!Parks.Hold(releaseArtifact, fact))
                {
                    Volatile.Write(ref artifactRanOut, true);
                }
                return new IOException("Injected delayed terminal artifact failure.");
            });
        try
        {
            terminalTab.EditorInteractions!.RefreshMathRangesForTests();
            Assert.True(terminalTab.EditorInteractions.PreviewEmbedAt(0));
            Assert.True(artifactStarted.Wait(TimeSpan.FromSeconds(5)));
            terminalTab.Deactivate();
            releaseArtifact.Set();
            WaitForUi(() =>
                artifactAttempts == 3
                && !terminalTab.EditorInteractions.ArtifactCacheLoadingForTests);
            Assert.False(terminalTab.EditorInteractions.IsPopoverOpen);
            Assert.False(ContainsAnnouncement(
                terminalAnnouncements,
                "Editor interaction data could not be refreshed; try again."));
        }
        finally
        {
            releaseArtifact.Set();
        }

        Assert.False(Volatile.Read(ref artifactRanOut), "the artifact worker's park ran out before the fact released it");
    }

    [Fact]
    public void Disposal_StopsAllWorkerRetryLoopsWithoutTerminalAnnouncement()
    {
        CancellationToken fact = StaThread.Current;
        using InteractionFixture fixture = InteractionFixture.Create(
            "![[target#Destination]]\n[@doe]\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);

        foreach (EditorInteractionWorkerKind kind in
            Enum.GetValues<EditorInteractionWorkerKind>())
        {
            using var started = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            bool ranOut = false;
            int attempts = 0;
            var announcements = new List<A11yEvent>();
            using var tab = new WorkspaceTabViewModel(
                session,
                new WorkspaceTabState(
                    Guid.NewGuid(),
                    new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
                announce: announcements.Add,
                startInteractionBackgroundWork: false,
                interactionBackgroundFaultForTests: candidate =>
                {
                    if (candidate != kind)
                    {
                        return null;
                    }
                    Interlocked.Increment(ref attempts);
                    started.Set();
                    if (!Parks.Hold(release, fact))
                    {
                        Volatile.Write(ref ranOut, true);
                    }
                    return new IOException("Injected disposal worker fault.");
                });
            try
            {
                switch (kind)
                {
                    case EditorInteractionWorkerKind.Math:
                        tab.EditorInteractions!.RefreshArtifactCacheForTests();
                        Assert.True(tab.EditorInteractions.PreviewEmbedAt(0));
                        break;
                    case EditorInteractionWorkerKind.Artifact:
                        tab.EditorInteractions!.RefreshMathRangesForTests();
                        Assert.True(tab.EditorInteractions.PreviewEmbedAt(0));
                        break;
                    case EditorInteractionWorkerKind.Citation:
                        tab.EditorInteractions!.RefreshMathRangesForTests();
                        Assert.True(tab.EditorInteractions.ActivateAt(
                            Inside(tab.Text, "[@doe]")));
                        break;
                    case EditorInteractionWorkerKind.EmbedPreview:
                        tab.EditorInteractions!.RefreshMathRangesForTests();
                        tab.EditorInteractions.RefreshArtifactCacheForTests();
                        Assert.True(tab.EditorInteractions.PreviewEmbedAt(0));
                        break;
                    case EditorInteractionWorkerKind.SourceCheck:
                        // Plan 47 CB-38c: Open source's check, a single attempt,
                        // started by a press on the resolved card.
                        tab.EditorInteractions!.RefreshMathRangesForTests();
                        tab.EditorInteractions.RefreshArtifactCacheForTests();
                        Assert.True(tab.EditorInteractions.PreviewEmbedAt(0));
                        WaitForUi(() => tab.EditorInteractions.CanOpenPopoverSource);
                        tab.EditorInteractions.OpenPopoverSourceCommand.Execute(null);
                        break;
                }

                Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
                EditorInteractionCoordinator interactions = tab.EditorInteractions!;
                tab.Dispose();
                release.Set();
                // Every worker has run to its end — a retry loop disposal failed
                // to stop would have made its further attempts by now — and what
                // it queued has run (no wall-clock sleep).
                SettleWorkers(interactions);
                Assert.Equal(1, attempts);
                Assert.DoesNotContain(
                    announcements,
                    item => item is A11yEvent.HostComposed composed
                        && composed.Priority is A11yPriority.High);
                // A preview whose resolver failed after disposal is retired, not
                // announced (W7-7 R-8).
                Assert.DoesNotContain(announcements, item => item is A11yEvent.EmbedPreviewUnavailable);
            }
            finally
            {
                release.Set();
            }

            Assert.False(Volatile.Read(ref ranOut), $"the {kind} worker's park ran out before the fact released it");
        }
    }
    [Fact]
    public void WorkspaceNavigation_UsesCoreHeadingAndBlockArtifactsToParkCaret()
    {
        using InteractionFixture fixture = InteractionFixture.Create();
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var announcements = new List<A11yEvent>();
        using var workspace = new WorkspaceViewModel(
            session,
            fixture.Root,
            () => [],
            announcements.Add,
            startInteractionBackgroundWork: false);
        workspace.OpenPath("source.md");
        WorkspaceTabViewModel source = Assert.IsType<WorkspaceTabViewModel>(
            workspace.ActiveGroup.ActiveTab);
        source.EditorInteractions!.RefreshMathRangesForTests();
        source.EditorInteractions.RefreshArtifactCacheForTests();

        Assert.True(source.EditorInteractions!.ActivateAt(
            Inside(source.Text, "[[target^block-id]]")));

        WorkspaceTabViewModel target = Assert.IsType<WorkspaceTabViewModel>(
            workspace.ActiveGroup.ActiveTab);
        Assert.Equal("target.md", target.Path);
        int expected = target.Text.IndexOf("Block body", StringComparison.Ordinal);
        WaitForUi(() => target.EditorCaretOffset == expected);
        Assert.Contains(announcements, item => item is A11yEvent.InternalNavigated);
    }

    [Fact]
    public void EditorPreferences_ExposeAllFourMatrixCommandsWithBounds()
    {
        var announcements = new List<A11yEvent>();
        using var preferences = new EditorPreferencesViewModel(
            announcements.Add,
            new FakeEditorSpellingService());

        preferences.ZoomInCommand.Execute(null);
        Assert.Equal(EditorPreferencesViewModel.ActualFontSize + 1, preferences.FontSize);
        preferences.ActualSizeCommand.Execute(null);
        Assert.Equal(EditorPreferencesViewModel.ActualFontSize, preferences.FontSize);
        preferences.ZoomOutCommand.Execute(null);
        Assert.Equal(EditorPreferencesViewModel.ActualFontSize - 1, preferences.FontSize);
        Assert.False(preferences.IsSpellCheckEnabled);
        preferences.ToggleSpellCheckCommand.Execute(null);
        Assert.True(preferences.IsSpellCheckEnabled);
        Assert.Contains(
            announcements,
            item => item is A11yEvent.SpellCheckToggled toggled && toggled.Enabled);
    }

    /// <summary>WB-21b (#1526): the three code preamble modes are back, now
    /// that core renders them. Each key, selected from another mode, sets its
    /// check flag and the verbosity the reading view reads, and is announced
    /// once with its display name.</summary>
    [Fact]
    public void TheThreeCodeVerbosityModesAreBackAndEachIsAnnouncedOnce()
    {
        var announced = new List<A11yEvent>();
        using var preferences = new EditorPreferencesViewModel(announced.Add, new FakeEditorSpellingService());
        (string Key, CodePreambleVerbosity Verbosity, string Spoken, Func<bool> Flag)[] modes =
        [
            ("preambleFirstLine", CodePreambleVerbosity.FirstLine,
                "Code preamble verbosity: Preamble + first line.", () => preferences.IsCodeVerbosityFirstLine),
            ("preambleAllTokens", CodePreambleVerbosity.AllTokens,
                "Code preamble verbosity: Preamble + all tokens.", () => preferences.IsCodeVerbosityAllTokens),
            ("preambleOnly", CodePreambleVerbosity.PreambleOnly,
                "Code preamble verbosity: Preamble only.", () => preferences.IsCodeVerbosityPreambleOnly),
        ];
        foreach ((string key, CodePreambleVerbosity verbosity, string spoken, Func<bool> flag) in modes)
        {
            announced.Clear();
            preferences.SetCodePreambleVerbosityCommand.Execute(key);

            Assert.True(flag(), key);
            Assert.Equal(key, preferences.CodePreambleVerbosity);
            Assert.Equal(verbosity, preferences.CurrentCodePreambleVerbosity);
            Assert.Equal(spoken, SlateUniffiMethods.A11yRender(Assert.Single(announced)).Text);
        }
    }

    /// <summary>WB-21b red team round 1: a newly selected mode is persisted
    /// (a fresh load restores it), the setting line is spoken before the
    /// workspace is told, and a re-selection or an unknown key raises no
    /// change.</summary>
    [Fact]
    public void ASelectedVerbosityPersistsAndRaisesOneChangeAfterItsAnnouncement()
    {
        string directory = Path.Combine(
            Path.GetTempPath(), $"slate-code-verbosity-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var store = new AppPreferencesStore(Path.Combine(directory, "preferences.json"));
            var order = new List<string>();
            using var preferences = new EditorPreferencesViewModel(
                spoken => order.Add("announced"),
                new FakeEditorSpellingService(),
                preferencesStore: store);
            preferences.CodePreambleVerbosityChanged += () =>
            {
                order.Add("changed");
                Assert.Equal("preambleFirstLine", store.Load().CodePreambleVerbosity);
            };

            preferences.SetCodePreambleVerbosityCommand.Execute("preambleFirstLine");
            Assert.Equal(new[] { "announced", "changed" }, order);

            preferences.SetCodePreambleVerbosityCommand.Execute("preambleFirstLine");
            preferences.SetCodePreambleVerbosityCommand.Execute("nonsense");
            preferences.CodePreambleVerbosity = "nonsense";
            Assert.Equal(new[] { "announced", "changed" }, order);

            using var reloaded = new EditorPreferencesViewModel(
                _ => { }, new FakeEditorSpellingService(), preferencesStore: store);
            Assert.Equal(CodePreambleVerbosity.FirstLine, reloaded.CurrentCodePreambleVerbosity);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>WB-21b (#1526): a saved mode is restored at load, and a key
    /// the vocabulary lacks falls back to Preamble only — silently, and the
    /// file is rewritten to agree (WB-21's rule for an unknown key).</summary>
    [Fact]
    public void AStoredVerbosityIsRestoredAndAnUnknownOneFallsBackSilently()
    {
        (string Stored, CodePreambleVerbosity Loaded, string Kept)[] cases =
        [
            ("preambleFirstLine", CodePreambleVerbosity.FirstLine, "preambleFirstLine"),
            ("preambleAllTokens", CodePreambleVerbosity.AllTokens, "preambleAllTokens"),
            ("nonsense", CodePreambleVerbosity.PreambleOnly, "preambleOnly"),
        ];
        foreach ((string stored, CodePreambleVerbosity loaded, string kept) in cases)
        {
            string directory = Path.Combine(
                Path.GetTempPath(), $"slate-code-verbosity-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                var store = new AppPreferencesStore(Path.Combine(directory, "preferences.json"));
                store.Save(store.Load() with { CodePreambleVerbosity = stored });

                var announced = new List<A11yEvent>();
                using var preferences = new EditorPreferencesViewModel(
                    announced.Add,
                    new FakeEditorSpellingService(),
                    preferencesStore: store);

                Assert.Equal(loaded, preferences.CurrentCodePreambleVerbosity);
                Assert.Equal(kept, preferences.CodePreambleVerbosity);
                Assert.Equal(loaded == CodePreambleVerbosity.FirstLine, preferences.IsCodeVerbosityFirstLine);
                Assert.Equal(loaded == CodePreambleVerbosity.AllTokens, preferences.IsCodeVerbosityAllTokens);
                Assert.Equal(loaded == CodePreambleVerbosity.PreambleOnly, preferences.IsCodeVerbosityPreambleOnly);
                Assert.Equal(kept, store.Load().CodePreambleVerbosity);
                Assert.Empty(announced);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    /// <summary>WB-21b (#1526): the setter accepts the restored keys and
    /// still rejects an unknown one, through the command and the property
    /// alike.</summary>
    [Fact]
    public void ThePreambleVerbosityCommandAcceptsAllTokensAndRejectsUnknownKeys()
    {
        var announced = new List<A11yEvent>();
        using var preferences = new EditorPreferencesViewModel(announced.Add, new FakeEditorSpellingService());
        Assert.True(preferences.IsCodeVerbosityPreambleOnly);

        preferences.SetCodePreambleVerbosityCommand.Execute("preambleAllTokens");
        Assert.True(preferences.IsCodeVerbosityAllTokens);
        Assert.Equal(
            "Code preamble verbosity: Preamble + all tokens.",
            SlateUniffiMethods.A11yRender(Assert.Single(announced)).Text);

        preferences.SetCodePreambleVerbosityCommand.Execute("nonsense");
        preferences.CodePreambleVerbosity = "nonsense";
        Assert.True(preferences.IsCodeVerbosityAllTokens);
        Assert.Equal(CodePreambleVerbosity.AllTokens, preferences.CurrentCodePreambleVerbosity);
        Assert.Single(announced);
    }

    [Fact]
    public void EditorXaml_PinsKeyboardContextMenuPopoverAndMatrixCommandHomes()
    {
        string templates = File.ReadAllText(RepoFile(
            "apps",
            "slate-windows",
            "src",
            "SlateWindows",
            "WorkspaceTemplates.xaml"));
        string main = File.ReadAllText(RepoFile(
            "apps",
            "slate-windows",
            "src",
            "SlateWindows",
            "MainWindow.xaml"));

        foreach (string required in new[]
        {
            "InteractionSession=\"{Binding EditorInteractions}\"",
            "AutomationProperties.AutomationId=\"MarkdownEditor\"",
            "EditorActivateAtCursor",
            "EditorPreviewEmbed",
            "EditorInteractionPopover",
            "EditorPopoverOpenSource",
            "EditorPopoverClose",
        })
        {
            Assert.Contains(required, templates, StringComparison.Ordinal);
        }

        XDocument templateDocument = XDocument.Parse(templates);
        XElement interactionPopover = Assert.Single(
            templateDocument.Descendants(),
            element => element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "AutomationProperties.AutomationId"
                && attribute.Value == "EditorInteractionPopover"));
        Assert.DoesNotContain(
            interactionPopover.Ancestors(),
            ancestor => ancestor.Name.LocalName == "Popup");
        Assert.Equal("AutomationLandmarkGrid", interactionPopover.Name.LocalName);
        Assert.Contains(
            interactionPopover.Attributes(),
            attribute => attribute.Name.LocalName == "Panel.ZIndex"
                && attribute.Value == "100");
        XElement popoverOpenSource = Assert.Single(
            interactionPopover.Descendants(),
            element => element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "AutomationProperties.AutomationId"
                && attribute.Value == "EditorPopoverOpenSource"));
        XElement popoverClose = Assert.Single(
            interactionPopover.Descendants(),
            element => element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "AutomationProperties.AutomationId"
                && attribute.Value == "EditorPopoverClose"));
        XElement popoverScroller = Assert.Single(
            interactionPopover.Descendants(),
            element => element.Attributes().Any(attribute =>
                attribute.Name.LocalName == "AutomationProperties.Name"
                && attribute.Value == "Scrollable embed preview"));
        Assert.Contains(
            popoverClose.Attributes(),
            attribute => attribute.Name.LocalName == "KeyboardNavigation.TabIndex"
                && attribute.Value == "0");
        Assert.Contains(
            popoverOpenSource.Attributes(),
            attribute => attribute.Name.LocalName == "KeyboardNavigation.TabIndex"
                && attribute.Value == "1");
        Assert.Contains(
            popoverScroller.Attributes(),
            attribute => attribute.Name.LocalName == "KeyboardNavigation.TabIndex"
                && attribute.Value == "2");

        foreach (string required in new[]
        {
            "EditorActivateMenuItem",
            "EditorPreviewEmbedMenuItem",
            "EditorToggleSpellCheckMenuItem",
            "EditorZoomInMenuItem",
            "EditorZoomOutMenuItem",
            "EditorActualSizeMenuItem",
        })
        {
            Assert.Contains(required, main, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("[site](https://example.org/a#part)", "https://example.org/a#part", true)]
    [InlineData("<https://example.org/>", "https://example.org/", true)]
    [InlineData("[site][ref]\n\n[ref]: https://example.org/ref", "https://example.org/ref", true)]
    [InlineData("![image](https://example.org/a.png)", "https://example.org/a.png", true)]
    [InlineData("[local](target.md#Destination)", "target.md#Destination", false)]
    [InlineData("[[target#Destination]]", "target#Destination", false)]
    public void HyperlinkMetadataAndActionsUseCurrentCanonicalRecords(string authored, string destination, bool external)
    {
        using InteractionFixture fixture = InteractionFixture.Create(authored);
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var navigation = new List<EditorNavigationRequest>();
        var opened = new List<string>();
        var announcements = new List<A11yEvent>();
        using var tab = new WorkspaceTabViewModel(session, new WorkspaceTabState(Guid.NewGuid(),
            new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")), startInteractionBackgroundWork: false);
        using var interactions = new EditorInteractionCoordinator(session, tab, navigation.Add,
            announce: announcements.Add, startBackgroundWork: false,
            openExternalForTests: value => { opened.Add(value); return true; });
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();
        EditorSemanticSpan span = Assert.Single(tab.EditorSession!.InspectInRange(0, authored.Length).Spans
, EditorHyperlinkTree.IsLink);
        Assert.Equal(destination, interactions.DestinationFor(span));
        Assert.True(interactions.ActivateSpan(span));
        Assert.True(interactions.ActivateAt(span.StartUtf16 + 1));
        if (external) { Assert.Equal(new[] { destination, destination }, opened); }
        else { Assert.Equal(2, navigation.Count); Assert.All(navigation, request => Assert.Equal("target.md", request.Path)); }
        tab.EditorDocument!.Insert(0, "edited ");
        Assert.Null(interactions.DestinationFor(span));
        Assert.False(interactions.ActivateSpan(span));
        EditorSemanticSpan current = Assert.Single(tab.EditorSession.InspectInRange(0, tab.EditorDocument.TextLength).Spans, EditorHyperlinkTree.IsLink);
        Assert.True(interactions.ActivateSpan(current));
        Assert.Contains(announcements, announcement => announcement is A11yEvent.HostComposed message && message.Text.StartsWith("Save ", StringComparison.Ordinal));
        Assert.Equal(external ? 2 : 0, opened.Count);
    }

    /// <summary>The caret action follows the innermost link at the caret, as
    /// the UIA Hyperlink tree does (E-9: the wikilink nested in a Markdown
    /// link's label is the inner child, and its Invoke follows the wikilink).</summary>
    [Fact]
    public void ActivationAtTheCaretFollowsTheInnermostLinkAsTheHyperlinkTreeDoes()
    {
        const string authored = "[outer [[target#Destination]]](https://example.org/outer)";
        using InteractionFixture fixture = InteractionFixture.Create(authored);
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var navigation = new List<EditorNavigationRequest>();
        var opened = new List<string>();
        using var tab = new WorkspaceTabViewModel(session, new WorkspaceTabState(Guid.NewGuid(),
            new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")), startInteractionBackgroundWork: false);
        using var interactions = new EditorInteractionCoordinator(session, tab, navigation.Add,
            announce: _ => { }, startBackgroundWork: false,
            openExternalForTests: value => { opened.Add(value); return true; });
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();
        EditorSemanticSpan[] links = [.. tab.EditorSession!.InspectInRange(0, authored.Length).Spans.Where(EditorHyperlinkTree.IsLink)];
        Assert.Contains(links, span => span.Kind is EditorSpanKind.Link);
        Assert.Contains(links, span => span.Kind is EditorSpanKind.Wikilink);

        Assert.True(interactions.ActivateAt(Inside(authored, "[[target#Destination]]")));
        Assert.Equal("target.md", Assert.Single(navigation).Path);
        Assert.Empty(opened);

        Assert.True(interactions.ActivateAt(Inside(authored, "outer ")));
        Assert.Equal(["https://example.org/outer"], opened);
        Assert.Single(navigation);
    }

    private const string NothingToActivate = """
        # Source

        Plain prose with nothing to act on.

        $$
        x + y
        $$

        A lone # sign.
        """;

    /// <summary>WB-3 (#1465): Ctrl+Enter (the keyboard origin) with nothing
    /// to activate under the caret says so with core's event, once per
    /// press: on plain prose, inside display math, and on a bare <c>#</c>
    /// (core makes no tag of it, so it is plain prose to the activation).
    /// <c>ActivateAt</c> still answers false.</summary>
    [Fact]
    public void CtrlEnterWithNothingUnderTheCaretSaysSo()
    {
        using InteractionFixture fixture = InteractionFixture.Create(NothingToActivate);
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = SourceTab(session, announcements);
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(
            tab.EditorInteractions);
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();

        int bareHash = tab.Text.IndexOf("A lone #", StringComparison.Ordinal) + "A lone ".Length;
        foreach ((string what, int offset) in new[]
        {
            ("plain prose", Inside(tab.Text, "Plain prose")),
            ("display math", Inside(tab.Text, "x + y")),
            ("a bare #", bareHash),
        })
        {
            announcements.Clear();
            Assert.False(interactions.ActivateAt(offset, EditorInteractionOrigin.Keyboard), what);
            Assert.IsType<A11yEvent.NothingToActivateAtCursor>(Assert.Single(announcements));
        }
    }

    /// <summary>WB-3 (#1465): a Ctrl+click (the pointer origin) with nothing
    /// under it stays silent — on plain prose, inside display math and on a
    /// bare <c>#</c>; only the key says nothing is there.</summary>
    [Fact]
    public void ACtrlClickOnPlainProseStaysSilent()
    {
        using InteractionFixture fixture = InteractionFixture.Create(NothingToActivate);
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = SourceTab(session, announcements);
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(
            tab.EditorInteractions);
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();

        int bareHash = tab.Text.IndexOf("A lone #", StringComparison.Ordinal) + "A lone ".Length;
        foreach ((string what, int offset) in new[]
        {
            ("plain prose", Inside(tab.Text, "Plain prose")),
            ("display math", Inside(tab.Text, "x + y")),
            ("a bare #", bareHash),
        })
        {
            Assert.False(interactions.ActivateAt(offset, EditorInteractionOrigin.Pointer), what);
            Assert.Empty(announcements);
        }
    }

    /// <summary>WB-3 (#1465, red team): the task cache describes the SAVED
    /// text, so in a note with unsaved edits it cannot vouch for the line
    /// under the caret — a task typed since the save is not in it. Ctrl+Enter
    /// there asks for the save first (the dirty link's sentence) instead of
    /// saying nothing is there; a Ctrl+click stays silent.</summary>
    [Fact]
    public void CtrlEnterOnALineTheUnsavedEditsChangedAsksForTheSaveFirst()
    {
        using InteractionFixture fixture = InteractionFixture.Create("# Source\n\n- [ ] buy milk\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        var announcements = new List<A11yEvent>();
        using WorkspaceTabViewModel tab = SourceTab(session, announcements);
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(
            tab.EditorInteractions);
        interactions.RefreshMathRangesForTests();
        interactions.RefreshArtifactCacheForTests();
        tab.Text += "- [ ] call mom\n";
        Assert.True(tab.IsDirty, "premise: the typed task left the tab clean");
        // The math ranges follow the live buffer; the task cache stays on the
        // saved text, as it does until the save.
        interactions.RefreshMathRangesForTests();

        Assert.True(interactions.ActivateAt(Inside(tab.Text, "- [ ] call mom"), EditorInteractionOrigin.Keyboard));
        A11yEvent.HostComposed spoken = Assert.IsType<A11yEvent.HostComposed>(Assert.Single(announcements));
        Assert.Equal("Save source.md before using this interaction.", spoken.Text);

        announcements.Clear();
        Assert.False(interactions.ActivateAt(Inside(tab.Text, "- [ ] call mom"), EditorInteractionOrigin.Pointer));
        Assert.Empty(announcements);
        Assert.DoesNotContain("- [x]", File.ReadAllText(fixture.SourcePath), StringComparison.Ordinal);
    }

    private static WorkspaceTabViewModel SourceTab(VaultSession session, List<A11yEvent> announcements) =>
        new(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            navigate: _ => { },
            activateTag: _ => { },
            announce: announcements.Add,
            startInteractionBackgroundWork: false);

    private static int Inside(string text, string needle)
    {
        int start = text.IndexOf(needle, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Fixture token is missing: {needle}");
        return start + Math.Min(2, needle.Length - 1);
    }

    private static WorkspaceTabViewModel OpenPendingPreviewTab(VaultSession session) =>
        new(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
            startInteractionBackgroundWork: false);

    private static Exception InjectTerminalFault(ref int attempts)
    {
        Interlocked.Increment(ref attempts);
        return new IOException("Injected terminal worker fault.");
    }

    private static bool ContainsAnnouncement(
        IReadOnlyList<A11yEvent> announcements,
        string text) =>
        announcements.Any(item => item is A11yEvent.HostComposed composed
            && string.Equals(composed.Text, text, StringComparison.Ordinal));
    private static void WaitForUi(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Asynchronous editor action timed out.");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Yield();
        }
    }
    /// <summary>#1279 (codex round 3): pump until every background worker
    /// has run to its end, then drain what the workers queued; a drain that
    /// starts another worker waits for it too.</summary>
    private static void SettleWorkers(EditorInteractionCoordinator interactions)
    {
        do
        {
            WaitForUi(() => interactions.LiveWorkersForTests == 0);
            DrainUi();
        }
        while (interactions.LiveWorkersForTests > 0);
    }

    private static void DrainUi()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
    private static void PumpUiFor(TimeSpan duration)
    {
        DateTime deadline = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < deadline)
        {
            DrainUi();
            Thread.Yield();
        }
    }
    private static string EmbedText(EditorEmbedPreviewNode node) =>
        string.Concat(node.Parts.Select(part =>
            part.Text ?? (part.Nested is null ? string.Empty : EmbedText(part.Nested))));
    /// <summary>A file of this tree, by the tests' shared root walk (#2173). A
    /// worktree's <c>.git</c> is a file, so a walk to the first <c>.git</c>
    /// folder read the main checkout's copy instead.</summary>
    private static string RepoFile(params string[] parts) =>
        Path.Combine([SourceText.RepoRoot(), .. parts]);

    private sealed class InteractionFixture : IDisposable
    {
        private InteractionFixture(string root)
        {
            Root = root;
            SourcePath = Path.Combine(root, "source.md");
        }

        public string Root { get; }
        public string SourcePath { get; }

        public static InteractionFixture Create(string? sourceText = null)
        {
            string root = Path.Combine(
                Path.GetTempPath(),
                $"slate-w2-interactions-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            File.WriteAllText(
                Path.Combine(root, "target.md"),
                "# Lead\n\n## Destination\n\nSection body.\n\nBlock body ^block-id\n");
            File.WriteAllText(
                Path.Combine(root, "source.md"),
                sourceText
                    ?? """
                # Source

                [[target#Destination]]
                [[target^block-id]]
                #project
                [@doe]
                ![[target#Destination]]
                - [ ] task

                ```text
                #not-a-tag
                ```

                $$
                #not-math
                $$
                """);
            File.WriteAllText(
                Path.Combine(root, "unrelated.md"),
                "- [ ] unrelated task\n");
            return new InteractionFixture(root);
        }

        /// <summary>Another program rewrites <paramref name="file"/>, and a
        /// rescan must see it. The mtime moves past the one the last scan saw,
        /// so a rewrite of the same size is never hidden by the rescan's
        /// mtime-and-size short-circuit, which missed a quick same-size
        /// rewrite on a CI runner. RescanTests' writer does the same
        /// (AR-7).</summary>
        public void Rewrite(string file, string text)
        {
            string path = Path.Combine(Root, file);
            Assert.True(File.Exists(path), $"premise: {file} is not there to rewrite");
            DateTime before = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, text);
            File.SetLastWriteTimeUtc(path, before.AddSeconds(5));
        }

        /// <summary>W7-7: a configured citation style, so core renders the
        /// citation speech instead of the host's unstyled placeholder — and
        /// an unresolved key's rendered speech does not name itself a
        /// citation. Must run before the session opens.</summary>
        public void ConfigureCitationStyle()
        {
            File.Copy(
                RepoFile("demo-vault", "csl", "ieee.csl"),
                Path.Combine(Root, "ieee.csl"));
            File.WriteAllText(
                Path.Combine(Root, "slate.json"),
                "{\"citations\":{\"cite_style\":\"ieee\"}}");
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
