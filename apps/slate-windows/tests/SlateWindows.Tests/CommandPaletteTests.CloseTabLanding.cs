// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Threading;
using SlateWindows.Commands;

namespace SlateWindows.Tests;

public sealed partial class CommandPaletteTests
{
    /// <summary>
    /// Plan 47 CB-46 (#2249): the palette's Close Tab, opened with the keys on the open tab's
    /// strip stop or on the Source choice in its note header, lands them in the next note's
    /// text. Both cases are guards, green on the base (measured, 2 of 2 at 0af8aacd): the
    /// palette holds the keys while it runs the command, so the tab control never moves them,
    /// and its own restore puts them back where they were. WPF rebuilds the next note's content,
    /// so neither stop is there any more, and the restore lands their region: the next note's
    /// text.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePalettesCloseTabFromTheStripOrTheHeaderLandsInTheNextNotesText(bool fromTheHeader) =>
        RunSta(() =>
        {
            using var host = new PaletteShellHost(
                root => File.WriteAllText(Path.Combine(root, "other.md"), "The other note's first line.\n"));
            WorkspaceViewModel workspace = host.AttachEmptyWorkspace();
            workspace.OpenPath("other.md");
            workspace.OpenPath("note0.md", WorkspaceOpenTarget.NewTab);
            host.Settle();
            WorkspaceTabViewModel closing = Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
            Assert.Equal("note0.md", closing.Path);
            WorkspaceTabViewModel next = Assert.Single(workspace.ActiveGroup.Tabs, tab => tab.Path == "other.md");
            Assert.False(next.IsReadingMode);
            System.Windows.UIElement stop = fromTheHeader
                ? ShownShell.Descendants(host.Shell.ContentPaneBorder).OfType<NoteHeaderView>()
                    .Where(view => view.IsVisible && ReferenceEquals(view.DataContext, closing))
                    .SelectMany(view => ShownShell.Descendants(view).OfType<System.Windows.Controls.RadioButton>())
                    .Single(radio => System.Windows.Automation.AutomationProperties.GetAutomationId(radio) == "NoteHeaderSource")
                : ShownShell.Descendants(host.Shell.ContentPaneBorder).OfType<System.Windows.Controls.TabItem>()
                    .Single(item => ReferenceEquals(item.DataContext, closing));
            Assert.True(stop.Focus(), "premise: the stop took no keys");
            host.Settle();
            Assert.True(stop.IsKeyboardFocused, $"premise: the keys left the stop for {Keyboard.FocusedElement}");

            host.OpenThePalette();
            host.Palette.Select(Assert.Single(host.Palette.Rows, row => row.Id == ChordTable.Ids.CloseTab));
            host.PressEnterInThePalette();
            PumpedDispatcher.PumpUntilDrained(host.Palette.RecordCompletion);

            Assert.DoesNotContain(closing, workspace.ActiveGroup.Tabs);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => TabCloseLandingTests.KeysAreInTheTextOf(next), TimeSpan.FromSeconds(15)),
                $"the keys never reached the next note's text; they are on {Keyboard.FocusedElement}");
            host.Settle();
            Assert.True(
                TabCloseLandingTests.KeysAreInTheTextOf(next),
                $"the keys left the next note's text for {Keyboard.FocusedElement}");
        });

    /// <summary>
    /// Plan 47 CB-46 (#2249): the palette's Close Tab, opened over the open note, lands the
    /// keys in the next note's text. Both cases are guards, green on the base (measured): the
    /// palette holds the keys while it runs the command, and its own restore puts them back where
    /// they were. The closed note's text or reading view can no longer take them, so the restore
    /// lands their region: the next note's text. The shipped shell in the palette host,
    /// whose recents file lives in the fixture, so nothing reaches the user's
    /// %LOCALAPPDATA%.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePalettesCloseTabLandsInTheNextNotesText(bool closingReads) =>
        RunSta(() =>
        {
            using var host = new PaletteShellHost(
                root => File.WriteAllText(Path.Combine(root, "other.md"), "The other note's first line.\n"));
            WorkspaceViewModel workspace = host.AttachEmptyWorkspace();
            workspace.OpenPath("other.md");
            workspace.OpenPath("note0.md", WorkspaceOpenTarget.NewTab);
            if (closingReads)
            {
                workspace.ToggleReadingModeCommand.Execute(null);
            }

            host.Settle();
            WorkspaceTabViewModel closing = Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
            Assert.Equal("note0.md", closing.Path);
            WorkspaceTabViewModel next = Assert.Single(workspace.ActiveGroup.Tabs, tab => tab.Path == "other.md");
            Assert.False(next.IsReadingMode);
            _ = ShownShell.LandRegion(host.Shell, ShellRegionKind.Editor);
            Func<bool> premise = closingReads
                ? () => TabCloseLandingTests.KeysAreInTheReadingViewOf(closing)
                : () => TabCloseLandingTests.KeysAreInTheTextOf(closing);
            Assert.True(
                PumpedDispatcher.PumpUntil(premise, TimeSpan.FromSeconds(15)),
                $"premise: the keys never reached the open note; they are on {Keyboard.FocusedElement}");

            host.OpenThePalette();
            host.Palette.Select(Assert.Single(host.Palette.Rows, row => row.Id == ChordTable.Ids.CloseTab));
            host.PressEnterInThePalette();
            PumpedDispatcher.PumpUntilDrained(host.Palette.RecordCompletion);

            Assert.DoesNotContain(closing, workspace.ActiveGroup.Tabs);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => TabCloseLandingTests.KeysAreInTheTextOf(next), TimeSpan.FromSeconds(15)),
                $"the keys never reached the next note's text; they are on {Keyboard.FocusedElement}");
            host.Settle();
            Assert.True(
                TabCloseLandingTests.KeysAreInTheTextOf(next),
                $"the keys left the next note's text for {Keyboard.FocusedElement}");
        });

    /// <summary>
    /// Plan 47 CB-46 (#2249; Codex round 1 on 46-89): the palette's Close Tab on an unsaved note,
    /// answered Save, with the save held on its write. While the close waits on it, UI Automation
    /// moves the keys to the status bar: its SetFocus carries no input, so the palette's seal lets
    /// it through. The palette holds the keys while it runs the command, so the close asks for no
    /// landing, and the keys stay on the status bar, where the palette's own restore leaves them.
    /// </summary>
    [Fact]
    public void APalettesCloseLeavesTheKeysWhereTheyMovedDuringItsSave() =>
        RunSta(() =>
        {
            using var asked = new ManualResetEventSlim(false);
            using var parked = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            bool moved = false;
            bool ranOut = false;
            using var host = new PaletteShellHost(
                root => File.WriteAllText(Path.Combine(root, "other.md"), "The other note's first line.\n"));
            try
            {
                WorkspaceViewModel workspace = host.AttachEmptyWorkspace(asking =>
                {
                    asked.Set();
                    // Runs in the pumped wait of the save this answer starts.
                    _ = Dispatcher.CurrentDispatcher.InvokeAsync(
                        () =>
                        {
                            try
                            {
                                Assert.True(parked.Wait(TimeSpan.FromSeconds(10)), "premise: the save never parked");
                                UIElementAutomationPeer.CreatePeerForElement(host.Shell.ShellStatusBar).SetFocus();
                                moved = host.Shell.ShellStatusBar.IsKeyboardFocusWithin;
                            }
                            finally
                            {
                                release.Set();
                            }
                        },
                        DispatcherPriority.Background);
                    return WorkspaceDirtyNavigationDecision.Save;
                });
                workspace.OpenPath("other.md");
                workspace.OpenPath("note0.md", WorkspaceOpenTarget.NewTab);
                host.Settle();
                WorkspaceTabViewModel closing = Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
                Assert.Equal("note0.md", closing.Path);
                closing.Text += "\nUnsaved.";
                Assert.True(closing.IsDirty, "premise: the edit left the note clean");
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
                _ = ShownShell.LandRegion(host.Shell, ShellRegionKind.Editor);
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => TabCloseLandingTests.KeysAreInTheTextOf(closing), TimeSpan.FromSeconds(15)),
                    $"premise: the keys never reached the open note; they are on {Keyboard.FocusedElement}");
                var landings = new List<WorkspaceGroupViewModel>();
                workspace.EditorPaneFocusRequested += (sender, group) => landings.Add(group);

                host.OpenThePalette();
                host.Palette.Select(Assert.Single(host.Palette.Rows, row => row.Id == ChordTable.Ids.CloseTab));
                host.PressEnterInThePalette();
                PumpedDispatcher.PumpUntilDrained(host.Palette.RecordCompletion);
                host.Settle();

                Assert.False(Volatile.Read(ref ranOut), "the held save was to wait for its release, and its 20 s bound ran out first");
                Assert.True(moved, $"premise: UI Automation's SetFocus left the keys on {Keyboard.FocusedElement} while the save was held");
                Assert.DoesNotContain(closing, workspace.ActiveGroup.Tabs);
                Assert.Contains("Unsaved.", File.ReadAllText(host.FileInFixture("note0.md")), StringComparison.Ordinal);
                Assert.Empty(landings);
                Assert.True(
                    host.Shell.ShellStatusBar.IsKeyboardFocusWithin,
                    $"the keys left the status bar for {Keyboard.FocusedElement}");
            }
            finally
            {
                release.Set();
            }
        });
}
