// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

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
/// is not closed under them by the hover's timer (Design 8, Call 6).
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
            Interactions = Assert.IsType<EditorInteractionCoordinator>(Host.Workspace.ActiveGroup.ActiveTab!.EditorInteractions);
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Interactions.MathRangesCurrentForTests
                        && Interactions.ArtifactCacheSourceCurrentForTests
                        && Interactions.CitationCacheLoadCountForTests > 0
                        && Interactions.IsBackgroundIdle,
                    TimeSpan.FromSeconds(30)),
                "premise: the note's interaction caches never loaded");
            Host.Shell.Activate();
            Host.Settle();
            Editor = ShownShell.Descendants(Host.Shell).OfType<SlateTextEditor>().Single();
            Assert.True(Editor.FocusInputOwner(), "premise: the editor did not take the keys");
            Host.Settle();

            Interactions.HoverAt(SourceText.IndexOf("[@doe]", StringComparison.Ordinal) + 2);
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
