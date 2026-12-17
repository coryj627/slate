// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Bases;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-35b (#2070), the lead's (c''): the facts that read what a base surface hears, the
/// window's key and mouse presses (record P) and the focus moves inside the TabControl that
/// hosts it (record W), and the NotYet arm's counter. They read <c>BaseSurfaceView</c>'s counters, so only
/// a tree whose surfaces keep them builds this file.
/// </summary>
public sealed partial class SearchFieldPublicationTests
{
    /// <summary>The NotYet arm's counter for <see cref="KeptRowLanding"/>'s record
    /// (<see cref="NotYetSoFar"/>).</summary>
    static partial void ReadTheKeptCellNotYet(BaseSurfaceView surface, ref int count) =>
        count = surface.KeptCellNotYetForTests;

    /// <summary>CB-35b, the leak guard (#2141's class): a base surface that is no longer shown
    /// hears none of the window's key presses, and a tab's surface that has left its TabControl
    /// hears none of that TabControl's focus moves. Record P listens on the window while the
    /// surface is loaded and shown; record W listens on the hosting TabControl while the surface
    /// is loaded. Three routes take a surface off the screen: its tab closed beside a note, and
    /// its group closed, where the surface is unloaded and leaves the window (a run showed it for
    /// the closed tab); and the Bases dock cleared, where the dock's surface stays loaded but
    /// collapses. On the first route the surface, hidden behind topic-01's tab and still loaded,
    /// hears its TabControl for a landing on the tab bar, as the ruling has W follow Loaded and
    /// Unloaded, not the surface's being shown. Before each, one plain Tab from the status bar
    /// reaches the surface once, one mouse press on the window reaches it once (the red team's
    /// R2-6), and for a tab's surface a landing on the tab bar reaches it through its TabControl.
    /// After it, one plain Tab from the status bar reaches the window and not the surface, the
    /// mouse press does not reach it, and for a tab's surface a landing on the tab bar does not
    /// reach it. After its tab closed, the note's header takes that landing in the same
    /// TabControl the surface listened on. The dock has no hosting
    /// TabControl and hears no focus moves at all. The limit: the fact reads only the surface's
    /// own counters, which each handler bumps first. It proves that the window and the TabControl
    /// no longer call the surface's handlers. It does not prove that they hold no reference to the
    /// surface, nor that nothing else holds it.</summary>
    [Theory]
    [InlineData("the base tab closed beside a note")]
    [InlineData("its group closed")]
    [InlineData("the dock cleared")]
    public void TabLanding_ASurfaceNoLongerShownHearsNoPresses(string route) => Sta(() =>
    {
        using var host = new ShownShell(BaseFixture());
        WindowActivation.Activate(host.Shell);
        BaseSurfaceView surface;
        Action close;
        int hiddenHeard = -1;
        switch (route)
        {
            case "the base tab closed beside a note":
                {
                    NoteAndBase tabs = OpenTheNoteAndTheBase(host);
                    surface = tabs.Surface;
                    GoToTheNote(host, tabs);
                    Assert.True(
                        surface.IsLoaded && !surface.IsVisible,
                        $"premise: with topic-01 shown the base's surface should be loaded and hidden, and it is loaded {surface.IsLoaded}, shown {surface.IsVisible}");
                    int movesWhileHidden = surface.TabControlFocusMovesHeardForTests;
                    Assert.True(host.Land(ShellRegionKind.TabBar), "premise: the tab bar refused the keys with topic-01 shown");
                    host.Settle();
                    hiddenHeard = surface.TabControlFocusMovesHeardForTests - movesWhileHidden;
                    host.Workspace.PreviousTabCommand.Execute(null);
                    host.Settle();
                    host.Settle();
                    ExpectTheBaseBack(host, tabs, "Show Previous Tab");
                    close = () => host.Workspace.CloseTabCommand.Execute(tabs.BaseTab);
                    break;
                }

            case "its group closed":
                {
                    _ = OpenTheBase(host);
                    WorkspaceGroupViewModel first = host.Workspace.ActiveGroup;
                    host.Workspace.SplitRightCommand.Execute(null);
                    host.Settle();
                    host.Settle();
                    WorkspaceGroupViewModel second = host.Workspace.ActiveGroup;
                    Assert.False(ReferenceEquals(second, first), "premise: Split Right made no second group");
                    WorkspaceTabViewModel tab = Assert.Single(second.Tabs);
                    Assert.True(tab.IsBase, $"premise: the second group shows {tab.Path}, not the base");
                    surface = Assert.Single(
                        Descendants<BaseSurfaceView>(host.Shell),
                        view => Above<TabControl>(view) is { } control && control.Items.Contains(tab));
                    close = () => host.Workspace.CloseTabCommand.Execute(tab);
                    break;
                }

            default:
                (surface, _) = OpenTheDockedBase(host);
                close = host.Workspace.ClearBasesDock;
                break;
        }

        bool inATab = route != "the dock cleared";
        int windowHeard = 0;
        var counter = new KeyEventHandler((_, e) =>
        {
            if (e.Key == Key.Tab)
            {
                windowHeard++;
            }
        });
        host.Shell.AddHandler(Keyboard.PreviewKeyDownEvent, counter, handledEventsToo: true);
        try
        {
            Assert.True(host.Land(ShellRegionKind.StatusBar), "premise: the status bar refused the keys before the close");
            host.Settle();
            int shownBefore = surface.WindowKeyPressesHeardForTests;
            PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
            host.Settle();
            Assert.True(
                surface.WindowKeyPressesHeardForTests == shownBefore + 1,
                $"premise: while shown the surface heard {surface.WindowKeyPressesHeardForTests - shownBefore} of the window's presses for one Tab, not 1");
            int mouseShownBefore = surface.WindowMousePressesHeardForTests;
            PressTheMouseOnTheWindow(host);
            Assert.True(
                surface.WindowMousePressesHeardForTests == mouseShownBefore + 1,
                $"premise: while shown the surface heard {surface.WindowMousePressesHeardForTests - mouseShownBefore} of the window's mouse presses for one press, not 1");
            if (inATab)
            {
                int movesBefore = surface.TabControlFocusMovesHeardForTests;
                Assert.True(host.Land(ShellRegionKind.TabBar), "premise: the tab bar refused the keys before the close");
                host.Settle();
                Assert.True(
                    surface.TabControlFocusMovesHeardForTests > movesBefore,
                    "premise: while loaded the surface heard no focus move of its TabControl for a landing on the tab bar");
            }

            close();
            host.Settle();
            host.Settle();
            if (inATab)
            {
                Assert.True(
                    !surface.IsLoaded && PresentationSource.FromVisual(surface) is null,
                    $"premise: after {route} the surface is still loaded ({surface.IsLoaded}) or still in a window");
            }
            else
            {
                Assert.True(
                    surface.IsLoaded && !surface.IsVisible,
                    $"premise: after {route} the surface should be loaded and hidden, and it is loaded {surface.IsLoaded}, shown {surface.IsVisible}");
            }

            Assert.True(host.Land(ShellRegionKind.StatusBar), $"premise: the status bar refused the keys after {route}");
            host.Settle();
            int heardBefore = surface.WindowKeyPressesHeardForTests;
            int windowBefore = windowHeard;
            PressThroughTheWindow(host, Key.Tab, ModifierKeys.None);
            host.Settle();
            int heard = surface.WindowKeyPressesHeardForTests - heardBefore;
            int mouseBefore = surface.WindowMousePressesHeardForTests;
            PressTheMouseOnTheWindow(host);
            int mouse = surface.WindowMousePressesHeardForTests - mouseBefore;
            int moves = 0;
            if (inATab)
            {
                int movesBefore = surface.TabControlFocusMovesHeardForTests;
                Assert.True(host.Land(ShellRegionKind.TabBar), $"premise: the tab bar refused the keys after {route}");
                host.Settle();
                moves = surface.TabControlFocusMovesHeardForTests - movesBefore;
            }

            TellTheRun($"after {route}: the window heard {windowHeard - windowBefore} Tab presses and the surface {heard}; the surface heard {mouse} of one mouse press on the window; the surface heard {moves} focus moves of a TabControl for a landing on the tab bar, and {surface.TabControlFocusMovesHeardForTests} in all; hidden behind topic-01 it heard {hiddenHeard} (-1: not read on this route)");
            Assert.True(windowHeard == windowBefore + 1, $"premise: after {route} the window heard {windowHeard - windowBefore} Tab presses, not 1");
            Assert.True(hiddenHeard != 0, $"hidden behind topic-01 and still loaded, the surface heard no focus move of its TabControl for a landing on the tab bar");
            Assert.True(heard == 0, $"after {route} the surface still heard {heard} of the window's presses");
            Assert.True(mouse == 0, $"after {route} the surface still heard {mouse} of the window's mouse presses");
            Assert.True(moves == 0, $"after {route} the surface still heard {moves} focus moves of the TabControl it had left");
            Assert.True(inATab || surface.TabControlFocusMovesHeardForTests == 0, $"the dock's surface heard {surface.TabControlFocusMovesHeardForTests} focus moves of a TabControl, and it has none");
        }
        finally
        {
            host.Shell.RemoveHandler(Keyboard.PreviewKeyDownEvent, counter);
        }
    });

    /// <summary>The red team's R2-6: one left-button press raised on the window itself, the
    /// preview alone, as the input manager raises a press before its bubbling twin. The window's
    /// own handlers hear it, record P's and W's mouse clear among them while the surface is
    /// shown; it presses on no element inside the window, so nothing there acts on it.</summary>
    private static void PressTheMouseOnTheWindow(ShownShell host)
    {
        host.Shell.RaiseEvent(LeftButton(Mouse.PreviewMouseDownEvent));
        host.Settle();
    }
}
