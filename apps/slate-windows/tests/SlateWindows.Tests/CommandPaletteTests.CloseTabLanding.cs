// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Input;
using SlateWindows.Commands;

namespace SlateWindows.Tests;

public sealed partial class CommandPaletteTests
{
    /// <summary>
    /// Plan 47 CB-46 (#2249): the palette's Close Tab, opened over the open note, lands the
    /// keys in the next note's text. The palette runs its command while it is still open, so
    /// the close reads where the keys were when it opened. A note closed from its reading view
    /// leaves that view hidden under a next note that edits, and the palette's own restore
    /// finds nothing to give the keys back to there. The shipped shell in the palette host,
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
}
