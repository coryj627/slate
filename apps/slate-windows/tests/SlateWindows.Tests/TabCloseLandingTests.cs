// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SlateWindows.Canvas;
using SlateWindows.Reading;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2249): closing a tab puts the keys in the next note, not on its header.
/// Since #1850 a tab's content opens with the note header, its folder button or its Source
/// radio, and WPF's tab control hands the keys to that first stop when the selection moves
/// under them. The reader's close commands (Ctrl+W, Ctrl+F4, the tab's close button, Close Tab
/// in the palette and the menus) ask the landing funnel for the next tab's text, or its reading
/// view, when the closed tab was its pane's open one and the keys were in that pane, and still
/// are once an unsaved tab's prompt has been answered. Delete on a focused tab keeps the keys
/// on the strip (the owner's call), one tab a press. A close that leaves the open tab open, a
/// close in a pane the keys are not in, a Bases delete and the pane's last tab ask for no
/// landing. The facts drive the shown shell through the app's own routes: the window's key
/// route, the keyboard's own messages for a held key, the close button's Invoke pattern, the
/// ring's landing.
/// </summary>
public sealed class TabCloseLandingTests
{
    private const string LongNote = "A long note's first line.\n";
    private const string OtherNote = "The other note's first line.\n";

    /// <summary>The issue's journey: the keys in a note's text, Ctrl+W, and the next note's text
    /// takes them. A note in a folder has the folder button first in its header, and the keys
    /// pass it too.</summary>
    [Theory]
    [InlineData("other.md")]
    [InlineData("folder/other.md")]
    public void CtrlWFromTheTextLandsInTheNextNotesText(string successor) => RunSta(() =>
    {
        using var host = new ShownShell((successor, OtherNote), ("long.md", LongNote));
        host.Workspace.OpenPath(successor);
        host.Workspace.OpenPath("long.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel next = TabOf(host, successor);
        LandTheEditorRegion(host, () => KeysAreInTheTextOf(TabOf(host, "long.md")), "long's text");
        host.Announced.Clear();

        PressWithControl(host, Key.W);

        AssertTheKeysSettle(() => KeysAreInTheTextOf(next), "the next note's text");
        A11yEvent.TabClosed closed = Assert.Single(host.Announced.OfType<A11yEvent.TabClosed>());
        Assert.StartsWith("long", closed.ClosedTitle);
        Assert.StartsWith("other", closed.Successor);
    });

    /// <summary>C-45's reopen item: the keys in a reading view, Ctrl+W, and the next note takes
    /// them where it shows itself: its text, or its reading view when that tab reads.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CtrlWFromAReadingViewLandsInTheNextNotesTextOrReadingView(bool nextReads) => RunSta(() =>
    {
        using var host = new ShownShell(("other.md", OtherNote), ("long.md", LongNote));
        host.Workspace.OpenPath("other.md");
        if (nextReads)
        {
            host.Workspace.ToggleReadingModeCommand.Execute(null);
        }

        host.Workspace.OpenPath("long.md", WorkspaceOpenTarget.NewTab);
        host.Workspace.ToggleReadingModeCommand.Execute(null);
        host.Settle();
        WorkspaceTabViewModel next = TabOf(host, "other.md");
        Assert.Equal(nextReads, next.IsReadingMode);
        LandTheEditorRegion(host, () => KeysAreInTheReadingViewOf(TabOf(host, "long.md")), "long's reading view");

        PressWithControl(host, Key.W);

        Func<bool> landed = nextReads ? () => KeysAreInTheReadingViewOf(next) : () => KeysAreInTheTextOf(next);
        AssertTheKeysSettle(landed, nextReads ? "the next note's reading view" : "the next note's text");
    });

    /// <summary>The close button, pressed as a screen reader presses it (its Invoke pattern),
    /// with the keys in the open note's text.</summary>
    [Fact]
    public void TheCloseButtonLandsInTheNextNotesText() => RunSta(() =>
    {
        using var host = new ShownShell(("other.md", OtherNote), ("long.md", LongNote));
        host.Workspace.OpenPath("other.md");
        host.Workspace.OpenPath("long.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel next = TabOf(host, "other.md");
        LandTheEditorRegion(host, () => KeysAreInTheTextOf(TabOf(host, "long.md")), "long's text");

        Invoke(CloseButtonOf(host, TabOf(host, "long.md")));

        AssertTheKeysSettle(() => KeysAreInTheTextOf(next), "the next note's text");
    });

    /// <summary>Ctrl+F4 is a close command wherever the keys are in the pane, its focused tab
    /// included: it lands in the next note's text, where Delete on the same tab stays on the
    /// strip.</summary>
    [Fact]
    public void CtrlF4OnAFocusedTabLandsInTheNextNotesText() => RunSta(() =>
    {
        using var host = new ShownShell(("other.md", OtherNote), ("long.md", LongNote));
        host.Workspace.OpenPath("other.md");
        host.Workspace.OpenPath("long.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel next = TabOf(host, "other.md");
        Assert.True(TabItemOf(host, TabOf(host, "long.md")).Focus(), "premise: long's tab took no keys");

        PressWithControl(host, Key.F4);

        AssertTheKeysSettle(() => KeysAreInTheTextOf(next), "the next note's text");
    });

    /// <summary>The owner's call: Delete on a focused tab keeps the keys on the strip, on the
    /// next tab, so a reader can close several in a row, and asks for no landing in the
    /// text.</summary>
    [Fact]
    public void DeleteOnAFocusedTabKeepsTheKeysOnTheNextTab() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "A line.\n"), ("b.md", "B line.\n"), ("c.md", "C line.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.OpenPath("b.md", WorkspaceOpenTarget.NewTab);
        host.Workspace.OpenPath("c.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel a = TabOf(host, "a.md");
        WorkspaceTabViewModel b = TabOf(host, "b.md");
        Assert.True(TabItemOf(host, TabOf(host, "c.md")).Focus(), "premise: c's tab took no keys");
        List<WorkspaceGroupViewModel> landings = RecordEditorLandings(host);

        Press(host, Key.Delete);
        AssertTheKeysSettle(() => KeysAreOnTheTabOf(b), "b's tab");

        Press(host, Key.Delete);
        AssertTheKeysSettle(() => KeysAreOnTheTabOf(a), "a's tab");

        Assert.Equal(["a.md"], host.Workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.Empty(landings);
    });

    /// <summary>The red team on 46-89: Delete held down on a focused tab. The keys come back to
    /// the next tab before the key's next repeat, so each repeat closed another tab. One press,
    /// one close: the repeats, as the keyboard marks them, close nothing.</summary>
    [Fact]
    public void AHeldDeleteOnTheStripClosesOneTab() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "A line.\n"), ("b.md", "B line.\n"), ("c.md", "C line.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.OpenPath("b.md", WorkspaceOpenTarget.NewTab);
        host.Workspace.OpenPath("c.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel b = TabOf(host, "b.md");
        Assert.True(TabItemOf(host, TabOf(host, "c.md")).Focus(), "premise: c's tab took no keys");

        HeldKeys.Hold(host.Shell, Key.Delete, repeats: 4);
        host.Settle();

        Assert.Equal(["a.md", "b.md"], host.Workspace.ActiveGroup.Tabs.Select(tab => tab.Path));
        Assert.True(KeysAreOnTheTabOf(b), $"the keys are on {Describe(Keyboard.FocusedElement)}, not b's tab");
    });

    /// <summary>A close button pressed on a tab that isn't open: the open tab stays open and
    /// the keys stay in its text. By place, the tab after the closed one took over, and the
    /// tab control handed it the keys.</summary>
    [Fact]
    public void ClosingATabThatIsNotOpenLeavesTheOpenTabAndTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "A line.\n"), ("b.md", "B line.\n"), ("c.md", "C line.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.OpenPath("b.md", WorkspaceOpenTarget.NewTab);
        host.Workspace.OpenPath("c.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel a = TabOf(host, "a.md");
        WorkspaceTabViewModel c = TabOf(host, "c.md");
        LandTheEditorRegion(host, () => KeysAreInTheTextOf(c), "c's text");
        List<IInputElement> changes = host.RecordFocusChanges();
        List<WorkspaceGroupViewModel> landings = RecordEditorLandings(host);
        host.Announced.Clear();

        Invoke(CloseButtonOf(host, a));
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !host.Workspace.ActiveGroup.Tabs.Contains(a), TimeSpan.FromSeconds(15)),
            "premise: a's close button closed nothing");
        host.Settle();

        Assert.Same(c, host.Workspace.ActiveGroup.ActiveTab);
        Assert.True(KeysAreInTheTextOf(c), $"the keys left c's text for {Describe(Keyboard.FocusedElement)}");
        Assert.Empty(changes);
        Assert.Empty(landings);
        Assert.StartsWith("c", Assert.Single(host.Announced.OfType<A11yEvent.TabClosed>()).Successor);
        Assert.Empty(host.Announced.OfType<A11yEvent.TabFocused>());
    });

    /// <summary>The red team on 46-89: a tab that isn't open closed in a pane that isn't the
    /// active one. The pane the reader is in stays active, the other pane's open tab stays open,
    /// and the closed line says only what closed: "y is active" would name a tab in a pane the
    /// reader isn't in.</summary>
    [Fact]
    public void ABackgroundCloseInAnotherPaneNamesNoTabAsActive() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "A line.\n"), ("b.md", "B line.\n"), ("c.md", "C line.\n"), ("d.md", "D line.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.OpenPath("b.md", WorkspaceOpenTarget.SplitRight);
        host.Workspace.OpenPath("c.md", WorkspaceOpenTarget.NewTab);
        host.Workspace.OpenPath("d.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel a = TabOf(host, "a.md");
        WorkspaceTabViewModel b = TabOf(host, "b.md");
        WorkspaceTabViewModel d = TabOf(host, "d.md");
        WorkspaceGroupViewModel right = host.Workspace.Groups.Single(group => group.Tabs.Contains(d));
        Assert.Same(d, right.ActiveTab);
        host.Workspace.FocusPaneLeftCommand.Execute(null);
        AssertTheKeysSettle(() => KeysAreInTheTextOf(a), "premise: a's text");
        WorkspaceGroupViewModel left = host.Workspace.ActiveGroup;
        Assert.NotSame(right, left);
        List<IInputElement> changes = host.RecordFocusChanges();
        List<WorkspaceGroupViewModel> landings = RecordEditorLandings(host);
        host.Announced.Clear();

        Invoke(CloseButtonOf(host, b));
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !right.Tabs.Contains(b), TimeSpan.FromSeconds(15)),
            "premise: b's close button closed nothing");
        host.Settle();

        Assert.Same(left, host.Workspace.ActiveGroup);
        Assert.Same(d, right.ActiveTab);
        Assert.True(KeysAreInTheTextOf(a), $"the keys left a's text for {Describe(Keyboard.FocusedElement)}");
        Assert.Empty(changes);
        Assert.Empty(landings);
        Assert.Null(Assert.Single(host.Announced.OfType<A11yEvent.TabClosed>()).Successor);
        Assert.Empty(host.Announced.OfType<A11yEvent.TabFocused>());
    });

    /// <summary>A close in a pane the keys are not in moves no keys: the keys stay in the
    /// other pane's text.</summary>
    [Fact]
    public void ClosingATabInAnotherPaneLeavesTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "A line.\n"), ("b.md", "B line.\n"), ("c.md", "C line.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.OpenPath("b.md", WorkspaceOpenTarget.SplitRight);
        host.Workspace.OpenPath("c.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        Assert.Equal(2, host.Workspace.ActiveGroup.Tabs.Count);
        WorkspaceTabViewModel a = TabOf(host, "a.md");
        WorkspaceTabViewModel c = TabOf(host, "c.md");
        host.Workspace.FocusPaneLeftCommand.Execute(null);
        AssertTheKeysSettle(() => KeysAreInTheTextOf(a), "premise: a's text");
        List<IInputElement> changes = host.RecordFocusChanges();
        List<WorkspaceGroupViewModel> landings = RecordEditorLandings(host);

        Invoke(CloseButtonOf(host, c));
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !host.Workspace.Groups.Any(group => group.Tabs.Contains(c)), TimeSpan.FromSeconds(15)),
            "premise: c's close button closed nothing");
        host.Settle();

        Assert.True(KeysAreInTheTextOf(a), $"the keys left a's text for {Describe(Keyboard.FocusedElement)}");
        Assert.Empty(changes);
        Assert.Empty(landings);
    });

    /// <summary>Plan 47 CB-46 (#2249; the red team's sweep on 46-89): keys the reader takes to
    /// another pane before a close's landing runs stay there. WPF runs keys and clicks typed
    /// ahead before Input work, so a claim queued after Ctrl+W, after layout and before Input,
    /// stands in for a click in the other pane's text.</summary>
    [Fact]
    public void AClickInAnotherPaneBeforeTheClosesLandingKeepsTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "A line.\n"), ("b.md", "B line.\n"), ("c.md", "C line.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.OpenPath("b.md", WorkspaceOpenTarget.SplitRight);
        host.Workspace.OpenPath("c.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel a = TabOf(host, "a.md");
        WorkspaceTabViewModel b = TabOf(host, "b.md");
        WorkspaceTabViewModel c = TabOf(host, "c.md");
        WorkspaceGroupViewModel right = host.Workspace.ActiveGroup;
        Assert.Same(c, right.ActiveTab);
        LandTheEditorRegion(host, () => KeysAreInTheTextOf(c), "c's text");
        List<WorkspaceGroupViewModel> landings = RecordEditorLandings(host);
        bool? claimed = null;

        PressWithControl(host, Key.W);
        _ = host.Shell.Dispatcher.InvokeAsync(
            () => claimed = EditorShowing(host, a)?.FocusInputOwner() == true,
            DispatcherPriority.Loaded);
        Assert.True(PumpedDispatcher.PumpUntil(() => claimed is not null, TimeSpan.FromSeconds(15)), "premise: the claim never ran");
        Assert.True(claimed, "premise: a's text refused the keys");

        AssertTheKeysSettle(() => KeysAreInTheTextOf(a), "a's text, where the reader went");
        Assert.DoesNotContain(c, right.Tabs);
        Assert.Same(b, right.ActiveTab);
        Assert.Same(right, Assert.Single(landings));
    });

    /// <summary>An unsaved tab closed with Ctrl+W and its prompt answered Save: the note is
    /// saved, then the keys land in the next note's text.</summary>
    [Fact]
    public void CtrlWAnsweredSaveSavesAndLandsInTheNextNotesText() => RunSta(() =>
    {
        int asked = 0;
        using var host = new ShownShell(
            _ =>
            {
                asked++;
                return WorkspaceDirtyNavigationDecision.Save;
            },
            ("other.md", OtherNote),
            ("long.md", LongNote));
        WorkspaceTabViewModel next = OpenNextAndAnUnsavedLong(host);

        PressWithControl(host, Key.W);

        AssertTheKeysSettle(() => KeysAreInTheTextOf(next), "the next note's text");
        Assert.Equal(1, asked);
        Assert.Equal("Edited before the close.\n", host.Read("long.md"));
    });

    /// <summary>The same with Don't Save: nothing is written, and the keys land in the next
    /// note's text.</summary>
    [Fact]
    public void CtrlWAnsweredDontSaveLandsInTheNextNotesText() => RunSta(() =>
    {
        int asked = 0;
        using var host = new ShownShell(
            _ =>
            {
                asked++;
                return WorkspaceDirtyNavigationDecision.Discard;
            },
            ("other.md", OtherNote),
            ("long.md", LongNote));
        WorkspaceTabViewModel next = OpenNextAndAnUnsavedLong(host);

        PressWithControl(host, Key.W);

        AssertTheKeysSettle(() => KeysAreInTheTextOf(next), "the next note's text");
        Assert.Equal(1, asked);
        Assert.Equal(LongNote, host.Read("long.md"));
    });

    /// <summary>The same with Cancel: the tab stays, the keys stay in its text, and no landing
    /// is asked for.</summary>
    [Fact]
    public void CtrlWAnsweredCancelAsksForNoLanding() => RunSta(() =>
    {
        int asked = 0;
        using var host = new ShownShell(
            _ =>
            {
                asked++;
                return WorkspaceDirtyNavigationDecision.Cancel;
            },
            ("other.md", OtherNote),
            ("long.md", LongNote));
        _ = OpenNextAndAnUnsavedLong(host);
        WorkspaceTabViewModel kept = TabOf(host, "long.md");
        List<WorkspaceGroupViewModel> landings = RecordEditorLandings(host);

        PressWithControl(host, Key.W);
        host.Settle();

        Assert.Equal(1, asked);
        Assert.Same(kept, host.Workspace.ActiveGroup.ActiveTab);
        Assert.True(KeysAreInTheTextOf(kept), $"the keys left long's text for {Describe(Keyboard.FocusedElement)}");
        Assert.Empty(landings);
    });

    /// <summary>The red team on 46-89: the prompt pumps (#1280), and a reader who moves the keys
    /// out of the pane while it is up, here to the status bar, keeps them where they went. The
    /// close asks for no landing.</summary>
    [Fact]
    public void AMoveOutOfThePaneDuringThePromptKeepsTheKeysThere() => RunSta(() =>
    {
        ShownShell? shown = null;
        bool moved = false;
        using var host = new ShownShell(
            _ =>
            {
                moved = shown!.Land(ShellRegionKind.StatusBar);
                return WorkspaceDirtyNavigationDecision.Discard;
            },
            ("other.md", OtherNote),
            ("long.md", LongNote));
        shown = host;
        _ = OpenNextAndAnUnsavedLong(host);
        WorkspaceTabViewModel closing = TabOf(host, "long.md");
        List<WorkspaceGroupViewModel> landings = RecordEditorLandings(host);

        PressWithControl(host, Key.W);
        host.Settle();

        Assert.True(moved, "premise: the status bar took no keys while the prompt was up");
        Assert.DoesNotContain(closing, host.Workspace.ActiveGroup.Tabs);
        Assert.Equal(ShellRegionKind.StatusBar, ((IShellRegionHost)host.Shell).FocusedRegion());
        Assert.Empty(landings);
    });

    /// <summary>Plan 47 CB-46 (#2249; Codex round 1 on 46-89): Delete on an unsaved tab's
    /// strip stop, answered Save, with the save held on its write. While the close waits on it,
    /// the reader goes on to the next tab (Next Tab), which lands in its text. The closed tab was
    /// no longer its pane's open one once the save landed, so the strip owes the keys nothing,
    /// and they stay in the text the reader went to.</summary>
    [Fact]
    public void ANextTabDuringADeletesSaveLeavesTheKeysInThatTabsText() => RunSta(() =>
    {
        using var asked = new ManualResetEventSlim(false);
        using var parked = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        ShownShell? shown = null;
        WorkspaceTabViewModel? other = null;
        bool wentOn = false;
        bool ranOut = false;
        using var host = new ShownShell(
            asking =>
            {
                asked.Set();
                // Runs in the pumped wait of the save this answer starts.
                _ = Dispatcher.CurrentDispatcher.InvokeAsync(
                    () =>
                    {
                        try
                        {
                            Assert.True(parked.Wait(TimeSpan.FromSeconds(10)), "premise: the save never parked");
                            shown!.Workspace.NextTabCommand.Execute(null);
                            wentOn = PumpedDispatcher.PumpUntil(() => KeysAreInTheTextOf(other!), TimeSpan.FromSeconds(15));
                        }
                        finally
                        {
                            release.Set();
                        }
                    },
                    DispatcherPriority.Background);
                return WorkspaceDirtyNavigationDecision.Save;
            },
            ("other.md", OtherNote),
            ("long.md", LongNote));
        shown = host;
        try
        {
            WorkspaceTabViewModel next = OpenNextAndAnUnsavedLong(host);
            other = next;
            WorkspaceTabViewModel closing = TabOf(host, "long.md");
            closing.SaveWriteHookForTests = () =>
            {
                if (asked.IsSet && !parked.IsSet)
                {
                    parked.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(20)))
                    {
                        Volatile.Write(ref ranOut, true);
                    }
                }
            };
            Assert.True(TabItemOf(host, closing).Focus(), "premise: long's tab took no keys");

            Press(host, Key.Delete);
            host.Settle();

            Assert.False(Volatile.Read(ref ranOut), "the held save was to wait for its release, and its 20 s bound ran out first");
            Assert.True(wentOn, $"premise: Next Tab during the held save left the keys on {Describe(Keyboard.FocusedElement)}");
            Assert.DoesNotContain(closing, host.Workspace.ActiveGroup.Tabs);
            Assert.Equal("Edited before the close.\n", host.Read("long.md"));
            Assert.Same(next, host.Workspace.ActiveGroup.ActiveTab);
            AssertTheKeysSettle(() => KeysAreInTheTextOf(next), "the text the reader went to");
        }
        finally
        {
            release.Set();
        }
    });

    /// <summary>Plan 47 CB-46 (#2249; the red team's sweep on 46-89): Delete on a focused tab,
    /// with no save, and the reader goes on into the next note's text before the strip's
    /// landing runs. WPF runs keys typed ahead before Input work, so a claim queued after
    /// layout and before Input stands in for a Tab into the text. The keys stay there.</summary>
    [Fact]
    public void TheTextTakenBeforeADeletesLandingKeepsTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "A line.\n"), ("b.md", "B line.\n"), ("c.md", "C line.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.OpenPath("b.md", WorkspaceOpenTarget.NewTab);
        host.Workspace.OpenPath("c.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel b = TabOf(host, "b.md");
        WorkspaceTabViewModel c = TabOf(host, "c.md");
        Assert.True(TabItemOf(host, c).Focus(), "premise: c's tab took no keys");
        bool? claimed = null;

        Press(host, Key.Delete);
        _ = host.Shell.Dispatcher.InvokeAsync(
            () => claimed = EditorShowing(host, b)?.FocusInputOwner() == true,
            DispatcherPriority.Loaded);
        Assert.True(PumpedDispatcher.PumpUntil(() => claimed is not null, TimeSpan.FromSeconds(15)), "premise: the claim never ran");
        Assert.True(claimed, "premise: b's text refused the keys");

        AssertTheKeysSettle(() => KeysAreInTheTextOf(b), "b's text, where the reader went");
        Assert.DoesNotContain(c, host.Workspace.ActiveGroup.Tabs);
        Assert.Same(b, host.Workspace.ActiveGroup.ActiveTab);
    });

    /// <summary>A Bases delete closes the open tab on what it deleted with the keys in its
    /// pane, and asks for no landing: it is no close command of the reader's.</summary>
    [Fact]
    public void ABasesDeleteThatClosesTheOpenTabAsksForNoLanding() => RunSta(() =>
    {
        using var host = new ShownShell(
            false,
            ("Notes.base", "filters: 'file.ext == \"md\"'\nviews:\n  - type: table\n    name: Main\n    order:\n      - file.name\n"),
            ("a.md", "A line.\n"));
        string id = SaveAQuery(host.Session);
        host.Workspace.RefreshBaseQueries();
        host.Workspace.OpenPath("a.md");
        host.Workspace.RunSavedQuery(id);
        host.Settle();
        WorkspaceTabViewModel query = Assert.Single(host.Workspace.ActiveGroup.Tabs, tab => tab.IsSavedQueryTab);
        Assert.Same(query, host.Workspace.ActiveGroup.ActiveTab);
        Assert.True(TabItemOf(host, query).Focus(), "premise: the query's tab took no keys");
        List<WorkspaceGroupViewModel> landings = RecordEditorLandings(host);

        host.Workspace.DeleteSavedQuery(id);
        host.Settle();

        Assert.DoesNotContain(host.Workspace.ActiveGroup.Tabs, tab => tab.IsSavedQueryTab);
        Assert.Empty(landings);
    });

    /// <summary>The pane's last tab lands where it did: on the empty pane, with no landing
    /// asked for.</summary>
    [Fact]
    public void CtrlWOnThePanesLastTabLandsOnTheEmptyPaneAsBefore() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "A line.\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        LandTheEditorRegion(host, () => KeysAreInTheTextOf(TabOf(host, "a.md")), "a's text");
        List<WorkspaceGroupViewModel> landings = RecordEditorLandings(host);

        PressWithControl(host, Key.W);
        host.Settle();

        Assert.Empty(host.Workspace.ActiveGroup.Tabs);
        Assert.IsNotType<MainWindow>(Keyboard.FocusedElement);
        Assert.Equal(ShellRegionKind.EmptyEditor, ((IShellRegionHost)host.Shell).FocusedRegion());
        Assert.Empty(landings);
    });

    /// <summary>other.md open, then long.md in a new tab with an edit not yet saved, and the
    /// keys in long's text; returns other's tab.</summary>
    private static WorkspaceTabViewModel OpenNextAndAnUnsavedLong(ShownShell host)
    {
        host.Workspace.OpenPath("other.md");
        host.Workspace.OpenPath("long.md", WorkspaceOpenTarget.NewTab);
        host.Settle();
        WorkspaceTabViewModel closing = TabOf(host, "long.md");
        closing.Text = "Edited before the close.\n";
        host.Settle();
        Assert.True(closing.IsDirty, "premise: long's edit left it clean");
        LandTheEditorRegion(host, () => KeysAreInTheTextOf(closing), "long's text");
        return TabOf(host, "other.md");
    }

    /// <summary>The keys in <paramref name="tab"/>'s text: inside the editor that shows it.</summary>
    internal static bool KeysAreInTheTextOf(WorkspaceTabViewModel tab) =>
        Holding<SlateTextEditor>(Keyboard.FocusedElement) is { IsVisible: true } editor
        && ReferenceEquals(editor.DataContext, tab);

    internal static bool KeysAreInTheReadingViewOf(WorkspaceTabViewModel tab) =>
        Holding<ReadingSurface>(Keyboard.FocusedElement) is { IsVisible: true } surface
        && ReferenceEquals(surface.DataContext, tab);

    private static bool KeysAreOnTheTabOf(WorkspaceTabViewModel tab) =>
        Keyboard.FocusedElement is TabItem item && ReferenceEquals(item.DataContext, tab);

    private static T? Holding<T>(IInputElement? focused)
        where T : DependencyObject
    {
        for (DependencyObject? node = focused as DependencyObject; node is not null; node = ParentOf(node))
        {
            if (node is T match)
            {
                return match;
            }
        }

        return null;
    }

    private static DependencyObject? ParentOf(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node)
            : LogicalTreeHelper.GetParent(node);

    private static string Describe(IInputElement? element) => element switch
    {
        null => "nothing",
        FrameworkElement framework =>
            $"{framework.GetType().Name} '{AutomationProperties.GetName(framework)}' ({AutomationProperties.GetAutomationId(framework)})",
        _ => element.GetType().Name,
    };

    /// <summary>The keys reach where <paramref name="landed"/> says, and stay there once
    /// everything queued has run.</summary>
    private static void AssertTheKeysSettle(Func<bool> landed, string where)
    {
        Assert.True(
            PumpedDispatcher.PumpUntil(landed, TimeSpan.FromSeconds(15)),
            $"the keys never reached {where}; they are on {Describe(Keyboard.FocusedElement)}");
        PumpedDispatcher.Drain();
        Assert.True(landed(), $"the keys left {where} for {Describe(Keyboard.FocusedElement)}");
    }

    /// <summary>The ring's landing of the editor region, silently, then the keys where
    /// <paramref name="landed"/> says: a reading view holds its landing until its content
    /// arrives.</summary>
    private static void LandTheEditorRegion(ShownShell host, Func<bool> landed, string where)
    {
        _ = ((IShellRegionHost)host.Shell).TryLand(ShellRegionKind.Editor, static () => { }, static () => { });
        AssertTheKeysSettle(landed, "premise: " + where);
    }

    /// <summary>Every landing the workspace asks the window for, from here.</summary>
    private static List<WorkspaceGroupViewModel> RecordEditorLandings(ShownShell host)
    {
        var landings = new List<WorkspaceGroupViewModel>();
        host.Workspace.EditorPaneFocusRequested += (_, group) => landings.Add(group);
        return landings;
    }

    private static string SaveAQuery(VaultSession session)
    {
        ulong scratch = session.OpenBase("Notes.base");
        string queryJson;
        try
        {
            queryJson = session.BaseViewQueryJson(scratch, 0);
        }
        finally
        {
            session.CloseBase(scratch);
        }

        return session.SaveQuery("All notes", description: null, queryJson, SavedQuerySourceSyntax.Builder);
    }

    private static WorkspaceTabViewModel TabOf(ShownShell host, string path) =>
        host.Workspace.Groups.SelectMany(group => group.Tabs).Single(tab => tab.Path == path);

    private static TabItem TabItemOf(ShownShell host, WorkspaceTabViewModel tab) =>
        ShownShell.Descendants(host.Shell.ContentPaneBorder).OfType<TabItem>().Single(item => ReferenceEquals(item.DataContext, tab));

    /// <summary>The editor showing <paramref name="tab"/>, once layout has shown it.</summary>
    private static SlateTextEditor? EditorShowing(ShownShell host, WorkspaceTabViewModel tab) =>
        ShownShell.Descendants(host.Shell.ContentPaneBorder).OfType<SlateTextEditor>()
            .FirstOrDefault(editor => editor.IsVisible && ReferenceEquals(editor.DataContext, tab));

    private static Button CloseButtonOf(ShownShell host, WorkspaceTabViewModel tab) =>
        ShownShell.Descendants(TabItemOf(host, tab)).OfType<Button>().Single();

    /// <summary>A press as a screen reader makes it: the button's Invoke pattern.</summary>
    private static void Invoke(Button button) =>
        ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Invoke)).Invoke();

    private static void PressWithControl(ShownShell host, Key key) =>
        CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () => RaiseKey(host, key));

    private static void Press(ShownShell host, Key key) => RaiseKey(host, key);

    /// <summary>Through the keys' own route: the tunnelling handler first, then, if nothing
    /// took it, the window's bindings (<c>TabStripTests</c>' route).</summary>
    private static void RaiseKey(ShownShell host, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(host.Shell)!;
        UIElement target = Keyboard.FocusedElement as UIElement ?? host.Shell;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(preview);
        if (!preview.Handled)
        {
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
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
