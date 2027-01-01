// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.AvalonEdit.Editing;
using SlateWindows.Canvas;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-17b (#1866, CD11): the close buttons that leave with their surface. Quick Open's
/// Close is always on now: it shows only while Quick Open does, and its press closes it, so it
/// never goes off with the keys on it. The editor popover's Close and Open source cannot be
/// always on (the window's Escape binding and the trash's Escape fallback read the close's
/// CanExecute): as the popover closes, its commands go off, and the keys move first, to the
/// editor. The real window with the sidebar attached; each press is Enter or the peer's Invoke.
/// </summary>
public sealed class ClosingSurfaceKeysTests
{
    /// <summary>Quick Open's Close by Enter, with the keys on it: it never goes off, Quick Open
    /// closes, and the keys go back to the editor. Its row is exempt as always on
    /// (QuickSwitcherViewModel.DismissCommand); this fact holds its press.</summary>
    [Fact]
    public void QuickOpensCloseStaysOnAsItsPressClosesQuickOpen() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A\n"), ("b.md", "# B\n"));
        using var sidebar = new ShownShellSidebar(host);
        QuickSwitcherViewModel switcher = AttachQuickOpen(host);
        try
        {
            host.Workspace.OpenPath("a.md");
            host.Settle();
            Assert.True(host.Land(ShellRegionKind.Editor), "premise: the editor did not take the keys");
            host.Settle();
            TextArea editor = ShownShell.Descendants(host.Shell.WorkspaceRoot).OfType<TextArea>().First(area => area.IsVisible);
            switcher.Open();
            host.Settle();
            Assert.True(host.Shell.QuickSwitcherOverlay.IsKeyboardFocusWithin, $"premise: Quick Open did not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
            Button close = ShownShell.Descendants(host.Shell.QuickSwitcherOverlay).OfType<Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == "QuickSwitcherClose");
            Assert.Same(switcher.DismissCommand, close.Command);
            Assert.True(
                close.Focus() && ReferenceEquals(close, Keyboard.FocusedElement),
                $"keyboard premise: Close could not take the keys (they are on {Describe(Keyboard.FocusedElement)})");

            KeysFirstRecorder.AssertItStaysOn("Quick Open's Close", close, () =>
            {
                Press(host, Key.Enter);
                host.Settle();
            }, () => !switcher.IsOpen);

            Assert.True(
                ReferenceEquals(editor, Keyboard.FocusedElement),
                $"after Quick Open closed the keys were on {Describe(Keyboard.FocusedElement)}, not on the editor");
        }
        finally
        {
            DetachQuickOpen(host, switcher);
        }
    });

    /// <summary>The embed preview's Close, by the peer's Invoke, with the keys on it: the keys
    /// go to the editor before ClosePopoverCommand goes off as the popover closes. The
    /// keys-first witness of EditorPopoverClose.</summary>
    [Fact]
    public void ThePopoversCloseLetsTheKeysGoToTheEditorFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "Before ![[b]] after\n"), ("b.md", "# B\n\nBody of b.\n"));
        using var sidebar = new ShownShellSidebar(host);
        EditorInteractionCoordinator interactions = OpenThePreview(host);
        Button close = PopoverButton(host, "EditorPopoverClose");
        Assert.Same(interactions.ClosePopoverCommand, close.Command);
        Assert.True(
            close.Focus() && ReferenceEquals(close, Keyboard.FocusedElement),
            $"keyboard premise: the popover's Close could not take the keys (they are on {Describe(Keyboard.FocusedElement)})");

        KeysFirstRecorder.AssertTheKeysLeaveFirst("the popover's Close", close, () =>
        {
            ((IInvokeProvider)new ButtonAutomationPeer(close).GetPattern(PatternInterface.Invoke)).Invoke();
            host.Settle();
            host.Settle();
        });

        Assert.False(interactions.IsPopoverOpen, "Close left the popover open");
        Assert.True(
            Keyboard.FocusedElement is TextArea { IsVisible: true },
            $"after the popover closed the keys were on {Describe(Keyboard.FocusedElement)}, not on the editor");
    });

    /// <summary>The embed preview's Open source, by the peer's Invoke, with the keys on it: the
    /// keys leave it before OpenPopoverSourceCommand goes off as the popover closes, and the
    /// source note opens with the keys in its editor. Open source closes the popover only when
    /// its check of the target answers (CB-38c Call 8), and the act waits for that answer. The
    /// keys-first witness of EditorPopoverOpenSource.</summary>
    [Fact]
    public void ThePopoversOpenSourceLetsTheKeysGoFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "Before ![[b]] after\n"), ("b.md", "# B\n\nBody of b.\n"));
        using var sidebar = new ShownShellSidebar(host);
        using var check = new ParkedSourceCheck(host.Workspace);
        EditorInteractionCoordinator interactions = OpenThePreview(host);
        Button openSource = PopoverButton(host, "EditorPopoverOpenSource");
        Assert.Same(interactions.OpenPopoverSourceCommand, openSource.Command);
        Assert.True(
            openSource.Focus() && ReferenceEquals(openSource, Keyboard.FocusedElement),
            $"keyboard premise: Open source could not take the keys (they are on {Describe(Keyboard.FocusedElement)})");

        int answered = interactions.SourceChecksAnsweredForTests;
        KeysFirstRecorder.AssertTheKeysLeaveFirst("the popover's Open source", openSource, () =>
        {
            ((IInvokeProvider)new ButtonAutomationPeer(openSource).GetPattern(PatternInterface.Invoke)).Invoke();
            host.Settle();
            host.Settle();

            // Open source checks its target off the dispatcher (CB-38c Call 8). ParkedSourceCheck,
            // which the fact installs before the preview opens, parks that check past the act's
            // own drains, as on a slow runner. The act waits for its answer, which closes the
            // popover and turns Open source off (#2149).
            Assert.True(PumpedDispatcher.PumpUntil(() => check.Parked.IsSet, TimeSpan.FromSeconds(10)), "premise: Open source's check never started");
            Assert.True(ReferenceEquals(openSource, Keyboard.FocusedElement), $"premise: the keys left Open source before its check answered (they are on {Describe(Keyboard.FocusedElement)})");
            check.Release.Set();
            Assert.True(PumpedDispatcher.PumpUntil(() => interactions.SourceChecksAnsweredForTests > answered, TimeSpan.FromSeconds(10)), "Open source's check never answered");
            host.Settle();
        });

        Assert.False(interactions.IsPopoverOpen, "Open source left the popover open");
        Assert.Equal("b.md", host.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => Keyboard.FocusedElement is TextArea { IsVisible: true }, TimeSpan.FromSeconds(10)),
            $"after the source opened the keys were on {Describe(Keyboard.FocusedElement)}, not in its editor");
    });

    /// <summary>#2129: Open source, by the peer's Invoke with the keys on it, opens the target
    /// in the same tab, and the keys land in the editor under the name of the note that
    /// opened. The name is read in the landing's own GotKeyboardFocus, as the focus event
    /// carries it, not once the window has settled. The preview it was pressed in is closed,
    /// read on the coordinator the press was made in, not on the one the open built.</summary>
    [Fact]
    public void ThePopoversOpenSourceLandsTheKeysUnderTheNameOfTheNoteThatOpened() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "Before ![[b]] after\n"), ("b.md", "# B\n\nBody of b.\n"));
        using var sidebar = new ShownShellSidebar(host);
        EditorInteractionCoordinator interactions = OpenThePreview(host);
        WorkspaceTabViewModel source = host.Workspace.ActiveGroup.ActiveTab!;
        Assert.False(source.IsDirty, "premise: a.md had unsaved changes before the press");
        Button openSource = TheKeysOn(PopoverButton(host, "EditorPopoverOpenSource"), "Open source");
        using var landings = new EditorNamesAtLanding(host);

        PressAndWaitForTheCheck(host, interactions, openSource);

        Assert.True(ReferenceEquals(source, host.Workspace.ActiveGroup.ActiveTab), "premise: Open source left a.md's tab");
        Assert.Equal("b.md", source.Path);
        Assert.False(interactions.IsPopoverOpen, "Open source left the preview it was pressed in open");
        AssertTheKeysLandedUnderTheNoteThatOpened(host, landings, string.Empty);
    });

    /// <summary>#2129: Open source in the preview of an embed of the note itself. Nothing is
    /// replaced and no prompt is met, so the preview closes first, as before: the keys land in
    /// the editor under the note's own name, and only then does the open say where it went
    /// ("wikilink a.md"), so their landing does not cut that sentence.</summary>
    [Fact]
    public void OpenSourceToTheNoteItselfLandsTheKeysBeforeTheOpenSaysWhereItWent() => RunSta(() =>
    {
        const string embed = "![[a#Destination]]";
        using var host = new ShownShell(("a.md", $"Before {embed} after\n\n# Destination\n\nBody of a.\n"));
        using var sidebar = new ShownShellSidebar(host);
        EditorInteractionCoordinator interactions = OpenThePreview(host, embed);
        WorkspaceTabViewModel source = host.Workspace.ActiveGroup.ActiveTab!;
        Assert.True(
            string.Equals(interactions.PopoverSourcePath, source.Path, StringComparison.OrdinalIgnoreCase),
            $"premise: the preview's source is {interactions.PopoverSourcePath}, not the note itself");
        Button openSource = TheKeysOn(PopoverButton(host, "EditorPopoverOpenSource"), "Open source");
        using var landings = new EditorNamesAtLanding(host);
        var wentTo = new uniffi.slate_uniffi.A11yEvent.InternalNavigated("wikilink", "a.md");

        KeysFirstRecorder.AssertTheKeysLeaveFirst(
            "the popover's Open source, to the note itself",
            openSource,
            () => PressAndWaitForTheCheck(host, interactions, openSource));

        Assert.True(ReferenceEquals(source, host.Workspace.ActiveGroup.ActiveTab), "premise: Open source left a.md's tab");
        Assert.Equal("a.md", source.Path);
        Assert.False(interactions.IsPopoverOpen, "Open source to the note itself left the preview open");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => Keyboard.FocusedElement is TextArea { IsVisible: true }, TimeSpan.FromSeconds(10)),
            $"after the press the keys were on {Describe(Keyboard.FocusedElement)}, not in the editor");
        host.Settle();
        int said = host.Announced.IndexOf(wentTo);
        Assert.True(said >= 0, $"the open never said \"wikilink a.md\": {string.Join(", ", host.Announced)}");
        Assert.True(landings.Names.Count > 0, "after the press the keys never landed in an editor's text area");
        Assert.True(
            string.Equals(landings.Names[0], "a.md editor", StringComparison.Ordinal),
            $"the keys landed in the editor first under the name \"{landings.Names[0]}\", not \"a.md editor\"");
        Assert.True(
            landings.SaidBefore[0] <= said,
            $"the keys first landed with {landings.SaidBefore[0]} lines said, after \"wikilink a.md\" (line {said}), so the landing cuts that sentence");
    });

    /// <summary>#2129, the owner's answer of 2026-12-28: Open source pressed in the preview of
    /// a note with unsaved changes. The unsaved prompt comes up with the preview still open
    /// behind it, Open source still shown in it.</summary>
    [Fact]
    public void TheUnsavedPromptOpensWithThePreviewStillOpenBehindIt() =>
        PressOpenSourceOverUnsavedChanges(WorkspaceDirtyNavigationDecision.Discard, press =>
        {
            AtThePrompt prompt = TheOnePrompt(press);
            Assert.True(prompt.PreviewOpen, $"the unsaved prompt opened with the preview closed behind it ({prompt})");
            Assert.True(prompt.OpenSourceShown, $"the unsaved prompt opened with Open source gone from the preview ({prompt})");
        });

    /// <summary>#2129: as the unsaved prompt opens, the window's keys are still on Open
    /// source, where the press left them, and they have landed in no editor. The prompt is a
    /// box the window owns, so it takes the keys from there: nothing in the window is
    /// focused first under the name of the note being left.</summary>
    [Fact]
    public void TheKeysGoFromOpenSourceIntoTheUnsavedPrompt() =>
        PressOpenSourceOverUnsavedChanges(WorkspaceDirtyNavigationDecision.Discard, press =>
        {
            AtThePrompt prompt = TheOnePrompt(press);
            Assert.True(prompt.KeysOnOpenSource, $"as the unsaved prompt opened the keys were not on Open source ({prompt})");
            Assert.True(prompt.Landed.Count == 0, $"before the unsaved prompt opened the keys landed in an editor ({prompt})");
        });

    /// <summary>#2129: the unsaved prompt answered No (Discard): the target opens in the same
    /// tab, the preview goes with the note it was opened in, and the first landing of the
    /// keys names the note that opened, by its name. The press runs under the keys-first
    /// recorder, so Open source never goes off with the keys on it, and the preview is read
    /// on the coordinator the press was made in.</summary>
    [Fact]
    public void AfterDiscardTheFirstLandingNamesTheNoteThatOpened() =>
        PressOpenSourceOverUnsavedChanges(WorkspaceDirtyNavigationDecision.Discard, press =>
        {
            AtThePrompt prompt = TheOnePrompt(press);
            Assert.True(ReferenceEquals(press.Source, press.Host.Workspace.ActiveGroup.ActiveTab), $"Discard left a.md's tab ({prompt})");
            Assert.Equal("b.md", press.Source.Path);
            AssertTheKeysLandedUnderTheNoteThatOpened(press.Host, press.Landings, $" (at the prompt: {prompt})");
            Assert.False(press.Interactions.IsPopoverOpen, $"after Discard the preview Open source was pressed in was still open ({prompt})");
        });

    /// <summary>#2129: the unsaved prompt answered Cancel: the note stays, unsaved, and so does
    /// the preview, with the keys back on Open source to press again; they landed in no
    /// editor.</summary>
    [Fact]
    public void AfterCancelThePreviewStaysWithTheKeysOnOpenSource() =>
        PressOpenSourceOverUnsavedChanges(WorkspaceDirtyNavigationDecision.Cancel, press =>
        {
            AtThePrompt prompt = TheOnePrompt(press);
            Assert.True(ReferenceEquals(press.Source, press.Host.Workspace.ActiveGroup.ActiveTab), $"Cancel left a.md's tab ({prompt})");
            Assert.Equal("a.md", press.Source.Path);
            Assert.True(press.Source.IsDirty, $"Cancel lost a.md's unsaved changes ({prompt})");
            Assert.True(
                press.Interactions.IsPopoverOpen && press.Interactions.CanOpenPopoverSource,
                $"after Cancel the preview closed or lost Open source ({prompt})");
            Assert.True(
                ReferenceEquals(press.OpenSource, Keyboard.FocusedElement) && press.OpenSource.IsEnabled,
                $"after Cancel the keys were on {Describe(Keyboard.FocusedElement)}, not on Open source ({prompt})");
            Assert.True(
                press.Landings.Names.Count == 0,
                $"after Cancel the keys had landed in an editor named {string.Join(", ", press.Landings.Names)} ({prompt})");
        });

    /// <summary>#2129: the note renamed outside while the unsaved prompt is up, and the prompt
    /// then answered Cancel. The rename gives the tab a new item and keeps its document, so
    /// the open was still refused: the preview stays, with the keys on Open source.</summary>
    [Fact]
    public void ARenameWhileThePromptIsUpThenCancelKeepsThePreview() =>
        PressOpenSourceOverUnsavedChanges(
            WorkspaceDirtyNavigationDecision.Cancel,
            press =>
            {
                AtThePrompt prompt = TheOnePrompt(press);
                Assert.True(press.OpenAfterTheRename, $"premise: the rename itself closed the preview ({prompt})");
                Assert.Equal("renamed.md", press.Source.Path);
                Assert.True(press.Source.IsDirty, $"Cancel lost the note's unsaved changes ({prompt})");
                Assert.True(press.Interactions.IsPopoverOpen, $"after the rename and Cancel the preview closed ({prompt})");
                Assert.True(
                    ReferenceEquals(press.OpenSource, Keyboard.FocusedElement),
                    $"after the rename and Cancel the keys were on {Describe(Keyboard.FocusedElement)}, not on Open source ({prompt})");
                Assert.True(
                    press.Landings.Names.Count == 0,
                    $"after the rename and Cancel the keys had landed in an editor named {string.Join(", ", press.Landings.Names)} ({prompt})");
            },
            AtThePromptToo.Rename);

    /// <summary>#2129: the preview closes before an open only when the open replaces nothing,
    /// by the workspace's own rule for one note. On a volume that tells case apart, a.md and
    /// A.md are two notes: opening one from the other replaces the tab's note and can ask
    /// about its unsaved changes, so the preview stays open for it.</summary>
    [Theory]
    [InlineData("a.md", true)]
    [InlineData("A.md", false)]
    [InlineData("b.md", false)]
    public void OnlyTheWorkspacesSameNoteClosesThePreviewBeforeItsOpen(string target, bool same) =>
        Assert.Equal(
            same,
            EditorInteractionCoordinator.OpensTheNoteItself(new WorkspaceItemState(WorkspaceItemKind.Markdown, "a.md"), target));

    /// <summary>#2129: Open source pressed again while its open is under way. The window is
    /// enabled while a Save pumps, so a held Enter can press it again there. The host cannot
    /// press inside Save's own pump on cue, so it presses inside the prompt's answer, which
    /// pumps the same way, and waits there for that press's check to answer. The second
    /// answer is dropped: the prompt is asked once, the open says where it went once, and the
    /// keys land under the name of the note that opened.</summary>
    [Fact]
    public void ASecondPressOfOpenSourceWhileItsOpenIsUnderWayIsDropped() =>
        PressOpenSourceOverUnsavedChanges(
            WorkspaceDirtyNavigationDecision.Discard,
            press =>
            {
                Assert.True(press.AnsweredAgainAtThePrompt, "premise: the second press's check never answered at the prompt");
                AtThePrompt prompt = TheOnePrompt(press);
                Assert.Equal("b.md", press.Source.Path);
                var wentTo = new uniffi.slate_uniffi.A11yEvent.InternalNavigated("wikilink", "b.md");
                int said = press.Host.Announced.Count(line => Equals(line, wentTo));
                Assert.True(said == 1, $"the open said \"wikilink b.md\" {said} times, not once ({prompt})");
                AssertTheKeysLandedUnderTheNoteThatOpened(press.Host, press.Landings, $" (at the prompt: {prompt})");
                Assert.False(press.Interactions.IsPopoverOpen, $"after the second press the preview was still open ({prompt})");
            },
            AtThePromptToo.PressAgain);

    /// <summary>#2129: an open that throws from inside, here at the unsaved prompt, closes the
    /// preview it was pressed in, as the close before the open did, and the keys leave Open
    /// source first, into a.md's editor.</summary>
    [Fact]
    public void AnOpenThatThrowsClosesThePreview() =>
        PressOpenSourceOverUnsavedChanges(
            WorkspaceDirtyNavigationDecision.Discard,
            press =>
            {
                AtThePrompt prompt = TheOnePrompt(press);
                Assert.True(
                    press.Thrown?.ToString().Contains(ThrownAtThePrompt, StringComparison.Ordinal) == true,
                    $"premise: the open did not throw what the prompt threw: {press.Thrown?.GetType().Name ?? "nothing"} ({prompt})");
                Assert.True(ReferenceEquals(press.Source, press.Host.Workspace.ActiveGroup.ActiveTab), $"the throw left a.md's tab ({prompt})");
                Assert.Equal("a.md", press.Source.Path);
                Assert.False(press.Interactions.IsPopoverOpen, $"after the open threw the preview was still open ({prompt})");
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => Keyboard.FocusedElement is TextArea { IsVisible: true }, TimeSpan.FromSeconds(10)),
                    $"after the open threw the keys were on {Describe(Keyboard.FocusedElement)}, not in the editor ({prompt})");
            },
            AtThePromptToo.Throw);

    /// <summary>a.md open with the keys in its editor, and Ctrl+E's preview of its embed
    /// (<paramref name="embed"/>) open, its title read.</summary>
    private static EditorInteractionCoordinator OpenThePreview(ShownShell host, string embed = "![[b]]")
    {
        host.Workspace.OpenPath("a.md");
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Editor), "premise: the editor did not take the keys");
        host.Settle();
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        EditorInteractionCoordinator interactions = tab.EditorInteractions
            ?? throw new Xunit.Sdk.XunitException("premise: the note's tab has no editor interactions");
        interactions.RefreshArtifactCacheForTests();
        Assert.True(interactions.PreviewEmbedAt(tab.Text.IndexOf(embed, StringComparison.Ordinal) + 3), "premise: the embed's preview refused");
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => interactions.IsPopoverOpen && !interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal),
                TimeSpan.FromSeconds(10)),
            "premise: the embed's preview never opened");
        host.Settle();
        return interactions;
    }

    private static Button PopoverButton(ShownShell host, string id) =>
        ShownShell.Descendants(host.Shell).OfType<Button>()
            .Single(button => button.IsVisible && AutomationProperties.GetAutomationId(button) == id);

    /// <summary>#2149's park of Open source's check (CB-38c Call 8) in the workers' fault seam
    /// for every tab the workspace builds from then on, until <see cref="Release"/>. Parked,
    /// the check answers after the act's own drains, as a slow runner's worker does. The park
    /// outlasts the fact's whole budget (RunSta's 90 s and the runner's 10 s unwind grace), so
    /// inside the fact only Release ends it; Dispose always releases it. The events are left
    /// to the collector (#1673): a check still waking on the release must not meet a disposed
    /// event.</summary>
    private sealed class ParkedSourceCheck : IDisposable
    {
        private readonly CancellationToken _fact = StaThread.Current;
        private readonly WorkspaceViewModel _workspace;

        public ParkedSourceCheck(WorkspaceViewModel workspace)
        {
            _workspace = workspace;
            workspace.InteractionBackgroundFaultForTests = kind =>
            {
                if (kind != EditorInteractionWorkerKind.SourceCheck)
                {
                    return null;
                }

                Parked.Set();
                _ = Parks.Hold(Release, _fact);
                return null;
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

    /// <summary>A Quick Open the window resolves, through the lifecycle's own setter, over the
    /// shell's session (the palette shell host's shape).</summary>
    private static QuickSwitcherViewModel AttachQuickOpen(ShownShell host)
    {
        var switcher = new QuickSwitcherViewModel(host.Session, host.Root, _ => { }, localAppDataRoot: host.Root);
        SetLifecycleField(host, "_session", host.Session);
        SetLifecycleField(host, "_vaultPath", host.Root);
        SetLifecycleProperty(host, nameof(VaultLifecycleViewModel.QuickSwitcher), switcher);
        host.Settle();
        return switcher;
    }

    private static void DetachQuickOpen(ShownShell host, QuickSwitcherViewModel switcher)
    {
        switcher.Dismiss();
        SetLifecycleProperty(host, nameof(VaultLifecycleViewModel.QuickSwitcher), null);
        SetLifecycleField(host, "_session", null);
        SetLifecycleField(host, "_vaultPath", string.Empty);
        PumpedDispatcher.Drain();
        switcher.Dispose();
    }

    private static void SetLifecycleField(ShownShell host, string name, object? value) =>
        (typeof(VaultLifecycleViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone"))
        .SetValue(host.Lifecycle, value);

    private static void SetLifecycleProperty(ShownShell host, string name, object? value) =>
        (typeof(VaultLifecycleViewModel).GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone"))
        .SetValue(host.Lifecycle, value);

    /// <summary>A key through WPF's input pipeline, down then up, to the element holding
    /// the keys.</summary>
    private static void Press(ShownShell host, Key key)
    {
        foreach (RoutedEvent direction in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
        {
            InputManager.Current.ProcessInput(
                new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(host.Shell)!, Environment.TickCount, key)
                {
                    RoutedEvent = direction,
                });
        }
    }

    private static string Describe(object? element) => element switch
    {
        null => "nothing",
        FrameworkElement shown => $"{shown.GetType().Name} {(shown.Name.Length > 0 ? shown.Name : AutomationProperties.GetAutomationId(shown))} \"{AutomationProperties.GetName(shown)}\"",
        _ => element.GetType().Name,
    };

    /// <summary>What the prompt seam of <see cref="PressOpenSourceOverUnsavedChanges"/> throws
    /// for <see cref="AtThePromptToo.Throw"/>.</summary>
    private const string ThrownAtThePrompt = "the unsaved prompt threw (#2129)";

    /// <summary><paramref name="button"/>, with the keys put on it.</summary>
    private static Button TheKeysOn(Button button, string what)
    {
        Assert.True(
            button.Focus() && ReferenceEquals(button, Keyboard.FocusedElement),
            $"keyboard premise: {what} could not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
        return button;
    }

    /// <summary><paramref name="button"/> pressed by its peer's Invoke, as a client presses
    /// it, then the wait for the check of the target (CB-38c Call 8) to answer, and the window
    /// settled. An unsaved prompt is answered inside that answer.</summary>
    private static void PressAndWaitForTheCheck(ShownShell host, EditorInteractionCoordinator interactions, Button button)
    {
        int answered = interactions.SourceChecksAnsweredForTests;
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => interactions.SourceChecksAnsweredForTests > answered, TimeSpan.FromSeconds(10)),
            "premise: the check of the target never answered");
        host.Settle();
        host.Settle();
    }

    /// <summary>The keys are in an editor's text area, and the first time they landed in one
    /// after the press, UI Automation named the editor "b.md editor", the note that opened.
    /// No landing carried "a.md editor", the note the reader left, and none named a full
    /// path.</summary>
    private static void AssertTheKeysLandedUnderTheNoteThatOpened(ShownShell host, EditorNamesAtLanding landings, string context)
    {
        Assert.True(
            PumpedDispatcher.PumpUntil(() => Keyboard.FocusedElement is TextArea { IsVisible: true }, TimeSpan.FromSeconds(10)),
            $"after the press the keys were on {Describe(Keyboard.FocusedElement)}, not in an editor{context}");
        host.Settle();
        Assert.True(landings.Names.Count > 0, $"after the press the keys never landed in an editor's text area{context}");
        Assert.True(
            string.Equals(landings.Names[0], "b.md editor", StringComparison.Ordinal),
            $"the keys landed in the editor first under the name \"{landings.Names[0]}\", not \"b.md editor\"{context}");
        Assert.True(
            landings.Names.All(name => !string.Equals(name, "a.md editor", StringComparison.Ordinal)),
            $"a landing carried \"a.md editor\", the name of the note the reader left: {string.Join(", ", landings.Names)}{context}");
        Assert.True(
            landings.Names.All(name => !name.Contains(host.Root, StringComparison.OrdinalIgnoreCase) && name.IndexOfAny(new[] { '\\', '/' }) < 0),
            $"a landing named a path, not the note's name: {string.Join(", ", landings.Names)}{context}");
    }

    /// <summary>The one unsaved prompt the press met.</summary>
    private static AtThePrompt TheOnePrompt(UnsavedPress press)
    {
        Assert.True(press.Prompts.Count == 1, $"the unsaved prompt was asked {press.Prompts.Count} times, not once");
        return press.Prompts[0];
    }

    /// <summary>a.md with unsaved changes and the preview of its embed open, the keys on Open
    /// source; Open source pressed by its peer's Invoke; the unsaved prompt answered
    /// <paramref name="answer"/>, with what it met recorded, and <paramref name="too"/> done
    /// there as well. The changes are a same-path peer's edit mirrored into a.md while the
    /// preview is open, the shape the outside-change facts use: the preview follows it and
    /// keeps the keys. A press answered Discard runs under the keys-first recorder, so Open
    /// source never goes off with the keys on it as the preview closes, and so does a press
    /// whose prompt throws. Every tab still unsaved at the end is reloaded from disk, so no
    /// unsaved box holds the window's close.</summary>
    private static void PressOpenSourceOverUnsavedChanges(
        WorkspaceDirtyNavigationDecision answer,
        Action<UnsavedPress> assert,
        AtThePromptToo too = AtThePromptToo.Nothing) => RunSta(() =>
    {
        var prompts = new List<AtThePrompt>();
        Button? openSource = null;
        EditorInteractionCoordinator? pressedIn = null;
        EditorNamesAtLanding? landings = null;
        bool answeredAgain = false;
        bool openAfterTheRename = false;
        Action? rename = null;
        using var host = ShownShell.WithNavigationDecision(
            (tab, _) =>
            {
                prompts.Add(new AtThePrompt(
                    tab.EditorInteractions?.IsPopoverOpen == true,
                    openSource is { IsVisible: true, IsEnabled: true },
                    openSource is not null && ReferenceEquals(openSource, Keyboard.FocusedElement),
                    Describe(Keyboard.FocusedElement),
                    landings?.Names.ToList() ?? new List<string>()));
                if (too == AtThePromptToo.Throw)
                {
                    throw new InvalidOperationException(ThrownAtThePrompt);
                }

                if (too == AtThePromptToo.Rename)
                {
                    rename!();
                    openAfterTheRename = tab.EditorInteractions?.IsPopoverOpen == true;
                }

                if (too == AtThePromptToo.PressAgain
                    && prompts.Count == 1
                    && pressedIn is { } coordinator
                    && openSource is { IsVisible: true, IsEnabled: true } again)
                {
                    int answered = coordinator.SourceChecksAnsweredForTests;
                    ((IInvokeProvider)new ButtonAutomationPeer(again).GetPattern(PatternInterface.Invoke)).Invoke();
                    answeredAgain = PumpedDispatcher.PumpUntil(
                        () => coordinator.SourceChecksAnsweredForTests > answered,
                        TimeSpan.FromSeconds(10));
                }

                return answer;
            },
            ("a.md", "Before ![[b]] after\n"),
            ("b.md", "# B\n\nBody of b.\n"));
        using var sidebar = new ShownShellSidebar(host);
        try
        {
            host.Workspace.OpenPath("a.md");
            host.Settle();
            WorkspaceGroupViewModel group = host.Workspace.ActiveGroup;
            WorkspaceTabViewModel source = group.ActiveTab
                ?? throw new Xunit.Sdk.XunitException("premise: a.md opened no tab");
            host.Workspace.SplitRightCommand.Execute(null);
            host.Settle();
            WorkspaceTabViewModel peer = host.Workspace.ActiveGroup.ActiveTab
                ?? throw new Xunit.Sdk.XunitException("premise: the split opened no tab");
            Assert.False(ReferenceEquals(source, peer), "premise: the split showed no second tab of a.md");
            Assert.True(peer.Path == "a.md", $"premise: the split showed {peer.Path}, not a.md");
            host.Workspace.Activate(group, source);
            host.Settle();
            EditorInteractionCoordinator interactions = OpenThePreview(host);
            Assert.True(ReferenceEquals(source, host.Workspace.ActiveGroup.ActiveTab), "premise: the preview opened outside a.md's first tab");
            openSource = TheKeysOn(PopoverButton(host, "EditorPopoverOpenSource"), "Open source");
            pressedIn = interactions;
            rename = () =>
            {
                _ = host.Session.RenameFile("a.md", "renamed.md");
                host.Workspace.RetargetPath("a.md", "renamed.md");
            };

            int follows = interactions.FollowsSettledForTests;
            peer.Text += "More.\n";
            Assert.True(source.IsDirty, "premise: the peer's edit was not mirrored into a.md");
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => interactions.FollowsSettledForTests > follows && interactions.LiveWorkersForTests == 0,
                    TimeSpan.FromSeconds(15)),
                "premise: the preview never followed the peer's edit");
            host.Settle();
            Assert.True(
                interactions.IsPopoverOpen && interactions.CanOpenPopoverSource,
                "premise: the peer's edit closed the preview or took Open source away");
            Assert.True(
                ReferenceEquals(openSource, Keyboard.FocusedElement),
                $"premise: the peer's edit moved the keys to {Describe(Keyboard.FocusedElement)}");
            using var recorder = new EditorNamesAtLanding(host);
            landings = recorder;
            Button pressed = openSource;

            Exception? thrown = null;
            if (too == AtThePromptToo.Throw)
            {
                KeysFirstRecorder.AssertTheKeysLeaveFirst(
                    "the popover's Open source, whose open threw at the unsaved prompt",
                    pressed,
                    () => thrown = Record.Exception(() => PressAndWaitForTheCheck(host, interactions, pressed)));
                host.Settle();
            }
            else if (answer == WorkspaceDirtyNavigationDecision.Discard)
            {
                KeysFirstRecorder.AssertTheKeysLeaveFirst(
                    "the popover's Open source, answered No at the unsaved prompt",
                    pressed,
                    () => PressAndWaitForTheCheck(host, interactions, pressed));
            }
            else
            {
                PressAndWaitForTheCheck(host, interactions, pressed);
            }

            assert(new UnsavedPress(host, interactions, source, pressed, recorder, prompts, answeredAgain, openAfterTheRename, thrown));
        }
        finally
        {
            foreach (WorkspaceTabViewModel dirty in host.Workspace.Groups.SelectMany(group => group.Tabs).Where(tab => tab.IsDirty && !tab.IsMissingFromDisk).ToList())
            {
                dirty.ReplaceItem(dirty.Item);
            }

            host.Settle();
        }
    });

    /// <summary>What the prompt seam does besides answering.</summary>
    private enum AtThePromptToo
    {
        /// <summary>Only answers.</summary>
        Nothing,

        /// <summary>The first time it is asked, presses Open source again by its peer's
        /// Invoke and pumps until that press's check answers, as the window can take a press
        /// while a Save pumps.</summary>
        PressAgain,

        /// <summary>Throws <see cref="ThrownAtThePrompt"/>, so the open throws from inside.</summary>
        Throw,

        /// <summary>Renames a.md to renamed.md, in the vault and in its tabs, as a rename made
        /// outside Slate reaches them.</summary>
        Rename,
    }

    /// <summary>What the unsaved prompt met as it opened: whether the preview was open behind
    /// it with Open source shown, whether the keys were still on Open source, where they were,
    /// and the editor landings before it.</summary>
    private sealed record AtThePrompt(bool PreviewOpen, bool OpenSourceShown, bool KeysOnOpenSource, string Keys, IReadOnlyList<string> Landed)
    {
        public override string ToString() =>
            $"the preview {(PreviewOpen ? "open" : "closed")}, Open source {(OpenSourceShown ? "shown" : "gone")}, the keys on {Keys}, "
            + $"editor landings before it: {(Landed.Count == 0 ? "none" : string.Join(", ", Landed))}";
    }

    /// <summary>One press of Open source over unsaved changes, and what it met: whether a
    /// second press made at the prompt had its check answered there, and what the press
    /// threw.</summary>
    private sealed record UnsavedPress(
        ShownShell Host,
        EditorInteractionCoordinator Interactions,
        WorkspaceTabViewModel Source,
        Button OpenSource,
        EditorNamesAtLanding Landings,
        IReadOnlyList<AtThePrompt> Prompts,
        bool AnsweredAgainAtThePrompt,
        bool OpenAfterTheRename,
        Exception? Thrown);

    /// <summary>The name UI Automation gives the editor each time the keys land in its text
    /// area, read in that landing's own GotKeyboardFocus: the text area's peer raises the
    /// focus event for the editor's peer (its EventsSource), so this is the name the event
    /// carries. The window's UI Automation root is asked for first, as a client asks for it;
    /// no screen reader is needed. Each landing also notes how many lines the workspace had
    /// announced as it landed.</summary>
    private sealed class EditorNamesAtLanding : IDisposable
    {
        private readonly MainWindow _shell;
        private readonly KeyboardFocusChangedEventHandler _landed;

        public EditorNamesAtLanding(ShownShell host)
        {
            _shell = host.Shell;
            NativeWindow.RequestUiaRoot(new System.Windows.Interop.WindowInteropHelper(host.Shell).Handle);
            _landed = (_, e) =>
            {
                if (e.NewFocus is TextArea area)
                {
                    Names.Add(NameTheFocusEventCarries(area));
                    SaidBefore.Add(host.Announced.Count);
                }
            };
            _shell.AddHandler(Keyboard.GotKeyboardFocusEvent, _landed, handledEventsToo: true);
        }

        internal List<string> Names { get; } = [];

        /// <summary>For each landing in <see cref="Names"/>, how many lines the workspace had
        /// announced as the keys landed.</summary>
        internal List<int> SaidBefore { get; } = [];

        public void Dispose() => _shell.RemoveHandler(Keyboard.GotKeyboardFocusEvent, _landed);

        private static string NameTheFocusEventCarries(TextArea area)
        {
            DependencyObject? at = area;
            while (at is not null and not SlateTextEditor)
            {
                at = System.Windows.Media.VisualTreeHelper.GetParent(at);
            }

            if (at is not SlateTextEditor editor)
            {
                return "(a text area in no editor)";
            }

            AutomationPeer? editorPeer = UIElementAutomationPeer.CreatePeerForElement(editor);
            AutomationPeer? areaPeer = UIElementAutomationPeer.CreatePeerForElement(area);
            return (areaPeer?.EventsSource ?? editorPeer)?.GetName() ?? "(an editor with no peer)";
        }
    }

    private static void RunSta(Action body)
    {
        Func<bool> priorOverlayProbe = CanvasSurfaceView.ShellOverlayIsOpen;
        try
        {
            StaThread.RunPumped(body, TimeSpan.FromSeconds(90), "STA test body timed out.");
        }
        finally
        {
            CanvasSurfaceView.ShellOverlayIsOpen = priorOverlayProbe;
        }
    }
}
