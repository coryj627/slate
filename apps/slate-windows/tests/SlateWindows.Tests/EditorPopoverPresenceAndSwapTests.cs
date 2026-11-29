// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-38b (#1665, the owner's CD27): what the editor popover does for
/// the modal surface. Its host says when it appears, when it goes and when its
/// session changes (Design 4), so the window can follow a popover the keys are
/// in, including one whose session a reload replaced while the old session
/// still says it is open. A hovered citation's popover a reader has moved into
/// is not closed under them by the hover's timer (Design 8, Call 6). And when a
/// preview resolves while the keys are on its loading body, they land on the
/// card that replaced it, not on the host (Design 9, Call 8).
/// </summary>
public sealed class EditorPopoverPresenceAndSwapTests
{
    private const string SourceText =
        "# Source\n\nPlain prose here.\n\n![[target#Destination]]\n\nA citation [@doe] here.\n";

    private const string TargetText = "# Lead\n\n## Destination\n\nSection body.\n";

    // ---- The presence event (Design 4) ------------------------------------------

    /// <summary>In the shipped shell: the host is heard when the popover opens,
    /// when it closes, and when a reload replaces the tab's session while it is
    /// open. Each time, what the host reads at the event is already the new
    /// state.</summary>
    [Fact]
    public void TheHostIsHeardWhenThePopoverOpensClosesAndItsSessionIsReplaced() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        host.Workspace.OpenPath("source.md");
        host.Settle();
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        EditorInteractionPopoverHost popover = PopoverHost(host);
        Assert.False(popover.IsVisible, "premise: the popover was drawn before it opened");
        var heard = new List<(bool Visible, EditorInteractionCoordinator? Session)>();
        void Heard(object? sender, EventArgs e)
        {
            if (ReferenceEquals(sender, popover))
            {
                heard.Add((popover.IsVisible, popover.InteractionSession));
            }
        }

        EditorInteractionPopoverHost.PresenceChanged += Heard;
        try
        {
            OpenWithoutTheKeys(interactions);
            host.Settle();
            Assert.True(popover.IsVisible, "premise: the open popover is not drawn");
            Assert.True(heard.Count > 0, "the host said nothing when the popover opened");
            Assert.Equal((true, interactions), heard[^1]);

            heard.Clear();
            interactions.ClosePopoverCommand.Execute(null);
            host.Settle();
            Assert.False(popover.IsVisible, "premise: the closed popover is still drawn");
            Assert.True(heard.Count > 0, "the host said nothing when the popover closed");
            Assert.Equal((false, interactions), heard[^1]);

            OpenWithoutTheKeys(interactions);
            host.Settle();
            heard.Clear();
            tab.ReplaceItem(tab.Item);
            host.Settle();
            EditorInteractionCoordinator after = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
            Assert.NotSame(interactions, after);
            Assert.True(interactions.IsPopoverOpen, "premise: the replaced session no longer says it is open");
            Assert.Same(after, popover.InteractionSession);
            Assert.False(popover.IsVisible, "the replaced session's popover is still drawn");
            Assert.True(heard.Count > 0, "the host said nothing when a reload replaced its session");
            Assert.Equal((false, after), heard[^1]);
        }
        finally
        {
            EditorInteractionPopoverHost.PresenceChanged -= Heard;
        }
    });

    /// <summary>With no window, so nothing about the host is drawn and its
    /// visibility never changes: a reload replaces the session of a tab whose
    /// popover is open, the old session still says it is open, and the host is
    /// heard with the new session. Only the session's own change says so.</summary>
    [Fact]
    public void TheHostIsHeardWhenAReloadReplacesTheSessionOfAnOpenPopover() => RunSta(() =>
    {
        using var vault = new BareVault();
        using WorkspaceTabViewModel tab = vault.Tab();
        EditorInteractionCoordinator before = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        var popover = new EditorInteractionPopoverHost { DataContext = tab };
        _ = popover.SetBinding(
            EditorInteractionPopoverHost.InteractionSessionProperty,
            new Binding(nameof(WorkspaceTabViewModel.EditorInteractions)));
        Assert.Same(before, popover.InteractionSession);
        OpenWithoutTheKeys(before);
        var heard = new List<EditorInteractionCoordinator?>();
        void Heard(object? sender, EventArgs e)
        {
            if (ReferenceEquals(sender, popover))
            {
                heard.Add(popover.InteractionSession);
            }
        }

        EditorInteractionPopoverHost.PresenceChanged += Heard;
        try
        {
            tab.ReplaceItem(tab.Item);
        }
        finally
        {
            EditorInteractionPopoverHost.PresenceChanged -= Heard;
        }

        EditorInteractionCoordinator after = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        Assert.NotSame(before, after);
        Assert.True(before.IsPopoverOpen, "premise: the replaced session no longer says it is open");
        Assert.False(popover.IsVisible, "premise: a host with no window is drawn");
        Assert.Same(after, popover.InteractionSession);
        Assert.True(heard.Count > 0, "the host said nothing when a reload replaced its session");
        Assert.Same(after, heard[^1]);
    });

    /// <summary>Red team F11: a host is heard on its own thread only, as a
    /// window and its hosts share one. A handler on this thread does not hear a
    /// host on another thread, which a handler on that thread does hear.</summary>
    [Fact]
    public void TheHostIsHeardOnItsOwnThreadOnly() => RunSta(() =>
    {
        var heardHere = new List<object?>();
        void HeardHere(object? sender, EventArgs e) => heardHere.Add(sender);
        EditorInteractionPopoverHost.PresenceChanged += HeardHere;
        object? hostThere = null;
        int heardThere = 0;
        try
        {
            StaThread.Run(
                () =>
                {
                    void HeardThere(object? sender, EventArgs e)
                    {
                        if (ReferenceEquals(sender, hostThere))
                        {
                            heardThere++;
                        }
                    }

                    EditorInteractionPopoverHost.PresenceChanged += HeardThere;
                    try
                    {
                        using var vault = new BareVault();
                        using WorkspaceTabViewModel tab = vault.Tab();
                        var popover = new EditorInteractionPopoverHost();
                        hostThere = popover;
                        popover.InteractionSession = tab.EditorInteractions;
                    }
                    finally
                    {
                        EditorInteractionPopoverHost.PresenceChanged -= HeardThere;
                    }
                },
                TimeSpan.FromSeconds(60),
                "the other thread's host timed out.");
        }
        finally
        {
            EditorInteractionPopoverHost.PresenceChanged -= HeardHere;
        }

        Assert.NotNull(hostThere);
        Assert.True(heardThere == 1, $"premise: the host's own thread heard it {heardThere} times");
        Assert.DoesNotContain(hostThere, heardHere);
    });

    // ---- A hovered popover the keys are in (Design 8, Call 6) ---------------------

    /// <summary>A hovered citation's popover that a screen reader's focus has
    /// moved into: the pointer leaves, the hover's close timer fires, and it
    /// stands down. The popover stays and the keys stay on its Close
    /// button.</summary>
    [Fact]
    public void AHoveredPopoverTheKeysAreInOutlastsTheHoverTimer() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;

        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);

        Assert.True(hovered.Interactions.IsPopoverOpen, "the hover timer closed a popover the keys are in");
        Assert.True(
            ReferenceEquals(hovered.Close, Keyboard.FocusedElement),
            $"the keys left Close for {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>The same popover with the keys left in the editor closes on the
    /// hover's timer, as it always has.</summary>
    [Fact]
    public void AHoveredPopoverTheKeysAreNotInClosesOnTheHoverTimer() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;

        hovered.LeaveWithThePointer();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
            "the hover timer left open a popover the keys are not in");

        Assert.Equal(ticks + 1, hovered.Interactions.CitationCloseTicksForTests);
        Assert.True(
            KeysFirstRecorder.TheKeysAreIn(hovered.Editor),
            $"the keys left the editor for {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>Once the keys leave a hovered popover the timer stood down for,
    /// it closes on the hover's timer, which their leaving starts again: not at
    /// once, so a reader who left by mistake has the hover's second to come
    /// back, and the close is the one a pointer's leaving gets.</summary>
    [Fact]
    public void AHoveredPopoverClosesOnTheHoverTimerOnceTheKeysLeaveIt() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;
        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);
        Assert.True(hovered.Interactions.IsPopoverOpen, "premise: the hover timer closed a popover the keys are in");

        Assert.True(hovered.Editor.FocusInputOwner(), "premise: the keys did not move to the editor");
        Assert.True(hovered.Interactions.IsPopoverOpen, "the popover closed the moment the keys left it");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
            "the popover stayed open after the keys left it");

        Assert.Equal(ticks + 2, hovered.Interactions.CitationCloseTicksForTests);
        Assert.True(
            KeysFirstRecorder.TheKeysAreIn(hovered.Editor),
            $"the keys left the editor for {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>The keys are on nothing while the window is away, and the
    /// window still remembers them on Close: the timer stands down, and they
    /// come back to Close on return.</summary>
    [Fact]
    public void AHoveredPopoverTheKeysAreInOutlastsTheHoverTimerWhileTheWindowIsAway() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        int ticks = hovered.Interactions.CitationCloseTicksForTests;

        WindowActivation.GoAway(hovered.Host.Shell);
        hovered.Host.Settle();
        Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are on {Describe(Keyboard.FocusedElement)} with the window away");
        hovered.LeaveWithThePointer();
        hovered.WaitForTheHoverTimer(ticks + 1);
        Assert.True(hovered.Interactions.IsPopoverOpen, "the hover timer closed the popover the keys were in while the window was away");

        WindowActivation.ComeBack(hovered.Host.Shell);
        hovered.Host.Settle();
        Assert.True(hovered.Interactions.IsPopoverOpen, "the popover closed when the window came back");
        Assert.True(
            ReferenceEquals(hovered.Close, Keyboard.FocusedElement),
            $"the keys came back to {Describe(Keyboard.FocusedElement)}, not to Close");
    });

    /// <summary>Red team F2: the keys in a Ctrl+E popover, the window away, and a
    /// reload replaces the session under them. The new session's popover is
    /// closed, so it does not take the keys the window remembers, and a hovered
    /// citation it opens later still closes on the hover's timer.</summary>
    [Fact]
    public void ASessionAReloadGivesWhileTheWindowIsAwayDoesNotHoldTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        host.Workspace.OpenPath("source.md");
        host.Settle();
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        EditorInteractionCoordinator before = LoadedInteractions(tab);
        host.Shell.Activate();
        host.Settle();
        Assert.True(before.PreviewEmbedAt(EmbedOffset));
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => before.IsPopoverOpen
                    && !before.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal)
                    && Keyboard.FocusedElement is Button button
                    && AutomationProperties.GetAutomationId(button) == "EditorPopoverClose",
                TimeSpan.FromSeconds(20)),
            $"premise: the Ctrl+E popover never opened with the keys on Close (they are on {Describe(Keyboard.FocusedElement)})");

        WindowActivation.GoAway(host.Shell);
        host.Settle();
        tab.ReplaceItem(tab.Item);
        host.Settle();
        WindowActivation.ComeBack(host.Shell);
        host.Settle();

        EditorInteractionCoordinator after = LoadedInteractions(tab);
        Assert.NotSame(before, after);
        after.HoverAt(CitationOffset);
        host.Settle();
        Assert.True(after.IsPopoverOpen, "premise: resting on the citation opened no popover");
        Assert.Equal("Citation", after.PopoverTitle);
        Assert.False(PopoverHost(host).IsKeyboardFocusWithin, $"premise: the keys are in the hovered popover, on {Describe(Keyboard.FocusedElement)}");
        int ticks = after.CitationCloseTicksForTests;

        after.ClearCitationHover();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !after.IsPopoverOpen, TimeSpan.FromSeconds(10)),
            "the hover timer stood down for a session whose popover never held the keys");
        Assert.Equal(ticks + 1, after.CitationCloseTicksForTests);
    });

    /// <summary>Red team F3: the keys go from the popover into a context menu
    /// opened on one of its fields, then leave the menu for the editor, outside
    /// the popover. The popover hears that they left, and closes on the hover's
    /// timer.</summary>
    [Fact]
    public void AHoveredPopoverClosesOnTheHoverTimerOnceTheKeysLeaveItFromAFieldsMenu() => RunSta(() =>
    {
        using var hovered = new HoveredCitation();
        hovered.MoveTheKeysIn();
        TextBox body = ShownShell.Descendants(PopoverHost(hovered.Host)).OfType<TextBox>()
            .Single(box => AutomationProperties.GetName(box) == "Preview content");
        var copy = new MenuItem { Header = "Copy" };
        var menu = new ContextMenu();
        _ = menu.Items.Add(copy);
        body.ContextMenu = menu;
        try
        {
            Assert.True(body.Focus(), "premise: the popover's field refused the keys");
            menu.PlacementTarget = body;
            menu.IsOpen = true;
            hovered.Host.Settle();
            _ = copy.Focus();
            hovered.Host.Settle();
            Assert.True(
                ReferenceEquals(copy, Keyboard.FocusedElement),
                $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not on the field's menu");

            Assert.True(hovered.Editor.FocusInputOwner(), "premise: the keys did not leave the menu for the editor");
            hovered.Host.Settle();
            Assert.True(
                KeysFirstRecorder.TheKeysAreIn(hovered.Editor),
                $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not in the editor");
            int ticks = hovered.Interactions.CitationCloseTicksForTests;

            hovered.LeaveWithThePointer();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !hovered.Interactions.IsPopoverOpen, TimeSpan.FromSeconds(10)),
                "the hover timer stood down after the keys left the popover from its field's menu");
            Assert.True(hovered.Interactions.CitationCloseTicksForTests > ticks, "something other than the hover timer closed it");
        }
        finally
        {
            menu.IsOpen = false;
        }
    });

    // ---- The loading swap (Design 9, Call 8) --------------------------------------

    /// <summary>Red team F4: the keys on the loading body, the window goes away,
    /// and the preview resolves while it is away. The window's memory of the
    /// keys moves to the card's first stop, so on return they land there, not
    /// on nothing.</summary>
    [Fact]
    public void TheKeysOnTheLoadingBodyLandOnTheCardWhenItResolvesWhileTheWindowIsAway() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);
        TextBox body = loading.TabToTheLoadingBody();
        WindowActivation.GoAway(host.Shell);
        host.Settle();
        Assert.True(Keyboard.FocusedElement is null, $"premise: the keys are on {Describe(Keyboard.FocusedElement)} with the window away");
        Assert.True(
            ReferenceEquals(body, FocusManager.GetFocusedElement(host.Shell)),
            "premise: the window does not remember the keys on the loading body");

        loading.Resolve();
        Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
        WindowActivation.ComeBack(host.Shell);
        host.Settle();

        UIElement first = Assert.IsAssignableFrom<UIElement>(FirstStopIn(loading.Preview));
        Assert.True(
            ReferenceEquals(first, Keyboard.FocusedElement),
            $"the keys came back to {Describe(Keyboard.FocusedElement)}, not to the card's first stop, {Describe(first)}");
    });

    /// <summary>The keys on the loading body when the preview resolves: the body
    /// collapses and the card replaces it, and the keys land on the card's first
    /// stop, the element that took the place of the one the reader was on, not
    /// on the popover's host.</summary>
    [Fact]
    public void TheKeysOnTheLoadingBodyLandOnTheResolvedPreviewsFirstStop() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);
        TextBox body = loading.TabToTheLoadingBody();

        loading.Resolve();

        Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
        Assert.False(body.IsVisible, "premise: the loading body is still drawn");
        UIElement first = Assert.IsAssignableFrom<UIElement>(FirstStopIn(loading.Preview));
        Assert.True(
            ReferenceEquals(first, Keyboard.FocusedElement),
            $"the keys are on {Describe(Keyboard.FocusedElement)}, not on the card's first stop, {Describe(first)}");
    });

    /// <summary>The keys on Close when the preview resolves stay on Close.</summary>
    [Fact]
    public void TheKeysOnCloseStayThereWhenThePreviewResolves() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);

        loading.Resolve();

        Assert.True(loading.Interactions.HasPopoverEmbed, "premise: the preview did not resolve to a card");
        Assert.True(
            ReferenceEquals(loading.Close, Keyboard.FocusedElement),
            $"the keys left Close for {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>A resolved card always has its header to stop on, so this one's
    /// content is turned off as it arrives and offers none: the keys on the
    /// loading body land on the preview itself, never on the host and never
    /// outside the popover.</summary>
    [Fact]
    public void TheKeysOnTheLoadingBodyLandOnThePreviewWhenItOffersNoStop() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace);
        var loading = new LoadingPreview(host, park);
        _ = loading.TabToTheLoadingBody();
        EditorEmbedPreviewView preview = loading.Preview;
        void TurnTheCardOff(object? sender, PropertyChangedEventArgs change)
        {
            if (change.PropertyName == nameof(EditorInteractionCoordinator.HasPopoverEmbed)
                && loading.Interactions.HasPopoverEmbed
                && preview.Content is UIElement card)
            {
                card.IsEnabled = false;
            }
        }

        loading.Interactions.PropertyChanged += TurnTheCardOff;
        try
        {
            loading.Resolve();
        }
        finally
        {
            loading.Interactions.PropertyChanged -= TurnTheCardOff;
        }

        Assert.True(preview.Content is UIElement { IsEnabled: false }, "premise: the card's content was not turned off");
        Assert.True(FirstStopIn(preview) is null, $"premise: the card still offers a stop, {Describe(FirstStopIn(preview))}");
        Assert.True(
            ReferenceEquals(preview, Keyboard.FocusedElement),
            $"the keys are on {Describe(Keyboard.FocusedElement)}, not on the preview");
    });

    /// <summary>A preview that resolves to an unavailable card keeps the loading
    /// body, with the card's sentence in it: the keys on it stay.</summary>
    [Fact]
    public void TheKeysOnTheLoadingBodyStayWhenThePreviewResolvesToAnUnavailableCard() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        using var park = new ParkedResolve(host.Workspace, resolveFails: true);
        var loading = new LoadingPreview(host, park);
        TextBox body = loading.TabToTheLoadingBody();

        loading.Resolve();

        Assert.False(loading.Interactions.HasPopoverEmbed, "premise: the failed resolve showed a card");
        Assert.StartsWith("Embed preview unavailable", loading.Interactions.PopoverTitle, StringComparison.Ordinal);
        Assert.True(body.IsVisible, "premise: the unavailable card hid the body");
        Assert.True(
            ReferenceEquals(body, Keyboard.FocusedElement),
            $"the keys left the body for {Describe(Keyboard.FocusedElement)}");
    });

    // ---- Support ----------------------------------------------------------------

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "the editor popover presence and swap fact timed out.");

    /// <summary>The popover opened as a pointer's preview opens it, with no focus
    /// request: an unavailable embed's card, through the presenter the resolve
    /// uses.</summary>
    private static void OpenWithoutTheKeys(EditorInteractionCoordinator interactions)
    {
        interactions.PresentUnavailableEmbedForTests("target", 5, new EmbedUnresolvedReason.TargetNotFound("target"));
        Assert.True(interactions.IsPopoverOpen, "premise: the popover did not open");
    }

    /// <summary>The shell's one popover host: one group, one tab shown.</summary>
    private static EditorInteractionPopoverHost PopoverHost(ShownShell host)
    {
        EditorInteractionPopoverHost[] hosts = [.. ShownShell.Descendants(host.Shell).OfType<EditorInteractionPopoverHost>()];
        return Assert.Single(hosts);
    }

    private static int CitationOffset => SourceText.IndexOf("[@doe]", StringComparison.Ordinal) + 2;

    private static int EmbedOffset => SourceText.IndexOf("![[target", StringComparison.Ordinal) + 4;

    /// <summary>The tab's coordinator once its math, link, task and citation
    /// caches have loaded.</summary>
    private static EditorInteractionCoordinator LoadedInteractions(WorkspaceTabViewModel tab)
    {
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => interactions.MathRangesCurrentForTests
                    && interactions.ArtifactCacheSourceCurrentForTests
                    && interactions.CitationCacheLoadCountForTests > 0
                    && interactions.IsBackgroundIdle,
                TimeSpan.FromSeconds(30)),
            "premise: the note's interaction caches never loaded");
        return interactions;
    }

    private static string Describe(IInputElement? element) => element switch
    {
        null => "nothing",
        FrameworkElement framework =>
            $"{framework.GetType().Name} '{AutomationProperties.GetAutomationId(framework)}' '{AutomationProperties.GetName(framework)}'",
        _ => element.GetType().Name,
    };

    private static Button PopoverButton(ShownShell host, string automationId) =>
        ShownShell.Descendants(PopoverHost(host)).OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == automationId);

    /// <summary>The shipped shell, active, over the note, its interaction
    /// caches loaded, the keys in its editor and the pointer resting on its
    /// citation: the citation's popover is open with no focus request, and the
    /// keys stay in the editor.</summary>
    private sealed class HoveredCitation : IDisposable
    {
        public HoveredCitation()
        {
            Host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
            Host.Workspace.OpenPath("source.md");
            Host.Settle();
            Interactions = LoadedInteractions(Host.Workspace.ActiveGroup.ActiveTab!);
            Host.Shell.Activate();
            Host.Settle();
            Editor = ShownShell.Descendants(Host.Shell).OfType<SlateTextEditor>().Single();
            Assert.True(Editor.FocusInputOwner(), "premise: the editor did not take the keys");
            Host.Settle();

            Interactions.HoverAt(CitationOffset);
            Host.Settle();
            Assert.True(Interactions.IsPopoverOpen, "premise: resting on the citation opened no popover");
            Assert.Equal("Citation", Interactions.PopoverTitle);
            Close = PopoverButton(Host, "EditorPopoverClose");
            Assert.True(
                KeysFirstRecorder.TheKeysAreIn(Editor),
                $"premise: the hovered popover took the keys to {Describe(Keyboard.FocusedElement)}");
        }

        public ShownShell Host { get; }

        public EditorInteractionCoordinator Interactions { get; }

        public SlateTextEditor Editor { get; }

        public Button Close { get; }

        /// <summary>A screen reader's focus on the popover's Close button, the
        /// way step 0c's row 4 measured a reader moving in.</summary>
        public void MoveTheKeysIn()
        {
            Assert.True(Close.Focus(), "premise: Close refused a programmatic focus");
            Host.Settle();
            Assert.True(
                ReferenceEquals(Close, Keyboard.FocusedElement),
                $"premise: the keys are on {Describe(Keyboard.FocusedElement)}, not on Close");
        }

        /// <summary>What the editor's MouseLeave calls: the hover's close timer
        /// starts.</summary>
        public void LeaveWithThePointer() => Interactions.ClearCitationHover();

        public void WaitForTheHoverTimer(int ticks)
        {
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Interactions.CitationCloseTicksForTests >= ticks, TimeSpan.FromSeconds(10)),
                "the hover's close timer never fired");
            Host.Settle();
        }

        public void Dispose() => Host.Dispose();
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (DependencyObject child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (DependencyObject nested in LogicalDescendants(child))
            {
                yield return nested;
            }
        }
    }

    /// <summary>The first element under <paramref name="root"/>, in the order
    /// Tab visits them, that can take the keys.</summary>
    private static UIElement? FirstStopIn(DependencyObject root) =>
        ShownShell.Descendants(root).OfType<UIElement>().FirstOrDefault(element =>
            element.Focusable && element.IsVisible && element.IsEnabled && KeyboardNavigation.GetIsTabStop(element));

    /// <summary>The embed preview's resolve, parked in the workers' fault seam
    /// for every tab the workspace builds from now on, until
    /// <see cref="Release"/>; with <c>resolveFails</c> it then fails, and the
    /// popover shows an unavailable card. The events are left to the collector
    /// (#1673): a resolve still waking on the release must not meet a disposed
    /// event.</summary>
    private sealed class ParkedResolve : IDisposable
    {
        private readonly WorkspaceViewModel _workspace;

        public ParkedResolve(WorkspaceViewModel workspace, bool resolveFails = false)
        {
            _workspace = workspace;
            workspace.InteractionBackgroundFaultForTests = kind =>
            {
                if (kind != EditorInteractionWorkerKind.EmbedPreview)
                {
                    return null;
                }

                Parked.Set();
                _ = Release.Wait(TimeSpan.FromSeconds(30));
                return resolveFails ? new IOException("Injected embed preview fault.") : null;
            };
        }

        internal ManualResetEventSlim Parked { get; } = new(false);

        internal ManualResetEventSlim Release { get; } = new(false);

        public void Dispose()
        {
            Release.Set();
            _workspace.InteractionBackgroundFaultForTests = null;
        }
    }

    /// <summary>CB-22's M6b shape in the shipped shell, active: Preview Embed
    /// asked for in a note whose links have not loaded, so the popover opens
    /// saying "Loading" when they publish, with the keys on its Close button,
    /// and its resolve stays parked until <see cref="Resolve"/>.</summary>
    private sealed class LoadingPreview
    {
        private readonly ShownShell _host;
        private readonly ParkedResolve _park;

        public LoadingPreview(ShownShell host, ParkedResolve park)
        {
            _host = host;
            _park = park;
            host.Shell.Activate();
            host.Settle();
            host.Workspace.OpenPath("source.md");
            Interactions = Assert.IsType<EditorInteractionCoordinator>(host.Workspace.ActiveGroup.ActiveTab!.EditorInteractions);
            // Asked before the dispatcher runs again, so before the note's links publish.
            Assert.True(Interactions.PreviewEmbedAt(EmbedOffset));
            Assert.False(Interactions.IsPopoverOpen, "premise: the preview did not wait for the note's links");
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => park.Parked.IsSet
                        && Interactions.IsPopoverOpen
                        && Keyboard.FocusedElement is Button button
                        && AutomationProperties.GetAutomationId(button) == "EditorPopoverClose",
                    TimeSpan.FromSeconds(30)),
                $"premise: the loading popover never opened with the keys on Close (they are on {Describe(Keyboard.FocusedElement)})");
            host.Settle();
            Assert.StartsWith("Loading", Interactions.PopoverTitle, StringComparison.Ordinal);
            Close = PopoverButton(host, "EditorPopoverClose");
            Assert.True(ReferenceEquals(Close, Keyboard.FocusedElement), $"premise: the keys are on {Describe(Keyboard.FocusedElement)}");
            // Collapsed while the card loads, so not yet in the visual tree.
            Preview = LogicalDescendants(PopoverHost(host)).OfType<EditorEmbedPreviewView>().Single();
        }

        public EditorInteractionCoordinator Interactions { get; }

        public Button Close { get; }

        /// <summary>The popover's card view, collapsed while it loads.</summary>
        public EditorEmbedPreviewView Preview { get; }

        /// <summary>Tab from Close: the keys go to the loading body, "Preview
        /// content", the stop after Close while the card loads.</summary>
        public TextBox TabToTheLoadingBody()
        {
            Assert.True(Close.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)), "premise: Tab from Close went nowhere");
            _host.Settle();
            TextBox body = Assert.IsType<TextBox>(Keyboard.FocusedElement);
            Assert.Equal("Preview content", AutomationProperties.GetName(body));
            Assert.StartsWith("Loading", Interactions.PopoverTitle, StringComparison.Ordinal);
            return body;
        }

        /// <summary>The parked resolve let go, its outcome published, and what
        /// it queued run.</summary>
        public void Resolve()
        {
            _park.Release.Set();
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Interactions.LiveWorkersForTests == 0
                        && !Interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(20)),
                "the preview never resolved");
            _host.Settle();
        }
    }

    /// <summary>A vault on disk, a bare session over it and a Markdown tab on
    /// its note that starts no background work of its own.</summary>
    private sealed class BareVault : IDisposable
    {
        private readonly FixtureVault _fixture = FixtureVault.Create(0, "editor-popover-presence");

        public BareVault()
        {
            File.WriteAllText(Path.Combine(_fixture.Root, "source.md"), SourceText);
            File.WriteAllText(Path.Combine(_fixture.Root, "target.md"), TargetText);
            Session = VaultSession.OpenFilesystem(_fixture.Root);
            using var cancel = new CancelToken();
            Session.ScanInitial(cancel);
        }

        public VaultSession Session { get; }

        public WorkspaceTabViewModel Tab() =>
            new(
                Session,
                new WorkspaceTabState(Guid.NewGuid(), new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
                navigate: _ => { },
                activateTag: _ => { },
                announce: _ => { },
                startInteractionBackgroundWork: false);

        public void Dispose()
        {
            Session.Dispose();
            _fixture.Dispose();
        }
    }
}
