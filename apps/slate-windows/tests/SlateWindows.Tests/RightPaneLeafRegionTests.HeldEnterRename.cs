// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>#2233's own case on the Queries leaf: a held Enter answers the box it opens.
/// Rename… opens an inline box with the query's name in it and puts the keys there, and the
/// box's Enter renamed at once, so the hold's next repeat renamed the query to the name it
/// already had and closed the box before the reader had it. The box's Enter now waits out a
/// hold (HeldKey), as Restore As's does: a repeat renames nothing, and an Enter in doubt
/// renames once no other Enter follows, and only the query and the name it was pressed on. The
/// real window; the keys come as the keyboard sends them (<see cref="HeldKeys"/>), or with the
/// message times a fact gives them (<see cref="TimedKeys"/>).</summary>
public sealed partial class RightPaneLeafRegionTests
{
    /// <summary>The press opens the box once, and the hold renames nothing and leaves the box
    /// open with the keys in it. Raw, the keyboard's own repeats. Under NVDA, the hold as NVDA
    /// was recorded sending one pressed on a row and gone on into the text it opened
    /// (<see cref="RecordedHolds.FilesRow"/>): a key-up there with no press, then
    /// pairs.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldEnterOnRenameOpensTheBoxOnceAndRenamesNothing(bool underNvda) => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        (Button rename, TextBox box, _) = TheKeysOnRename(host, "All notes");
        int opened = 0;
        rename.Click += (_, _) => opened++;

        if (underNvda)
        {
            using var keys = new TimedKeys(host.Shell);
            foreach ((bool down, int at, _) in RecordedHolds.Steps(RecordedHolds.FilesRow))
            {
                if (down)
                {
                    keys.Down(at);
                }
                else
                {
                    keys.Up(at);
                }
            }

            Assert.False(keys.HeldOneBack, "an Enter of the hold is still held back, and would rename the query once its wait ended");
        }
        else
        {
            HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        }

        host.Settle();

        Assert.True(Renames(host) == 0, $"a held Enter on Rename… renamed the query {Renames(host)} times");
        Assert.True(opened == 1, $"a held Enter pressed Rename… {opened} times");
        Assert.True(
            host.Shell.QueriesRenameRow.IsVisible && box.IsKeyboardFocused,
            $"the rename box closed under the hold; the keys are on {Describe(Keyboard.FocusedElement)}");
        Assert.Equal("All notes", box.Text);
    });

    /// <summary>An Enter in the box that may be the first repeat of the press on Rename… is held
    /// back. With no other Enter after it, it renames the query once, after the wait and not at
    /// once. It renamed at once before. The press on Rename… comes as a pair, and the Enter in the
    /// box 400 ms later, after the shortest wait for a first repeat and short of where NVDA's
    /// first repeat falls (480 to 540 ms).</summary>
    [Fact]
    public void AnEnterInDoubtInTheRenameBoxRenamesOnceAfterTheWait() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        (_, TextBox box, string id) = TheKeysOnRename(host, "All notes");
        using var keys = new TimedKeys(host.Shell);
        OpenTheBoxByAPair(keys, box);
        box.Text = "Renamed notes";

        keys.Pair(400);

        Assert.True(Renames(host) == 0, "the Enter in doubt in the rename box renamed the query at once, not after the wait");
        keys.NoOtherEnterCame();
        host.Settle();

        Assert.True(Renames(host) == 1, $"the Enter held back in the rename box renamed the query {Renames(host)} times after the wait, not once");
        Assert.Equal("Renamed notes", host.Workspace.SavedQueries.Single(query => query.Id == id).Name);
        Assert.False(host.Shell.QueriesRenameRow.IsVisible, "the rename box stayed open after the rename");
    });

    /// <summary>An Enter held back in the box renames nothing once the box's text changed during
    /// the wait, as a screen reader's set value changes it with no key: the Enter was pressed on
    /// the name as it was. It renamed at once before, with the name as it was then.</summary>
    [Fact]
    public void AnEnterInDoubtInTheRenameBoxRenamesNothingOnceTheNameChanges() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        (_, TextBox box, string id) = TheKeysOnRename(host, "All notes");
        using var keys = new TimedKeys(host.Shell);
        OpenTheBoxByAPair(keys, box);
        box.Text = "Renamed notes";
        keys.Pair(400);

        Assert.True(Renames(host) == 0, "the Enter in doubt in the rename box renamed the query at once, with the name before it changed");
        Assert.IsAssignableFrom<IValueProvider>(
            UIElementAutomationPeer.CreatePeerForElement(box).GetPattern(PatternInterface.Value)).SetValue("Other notes");
        keys.NoOtherEnterCame();
        host.Settle();

        Assert.True(Renames(host) == 0, $"the Enter held back in the rename box renamed the query {Renames(host)} times once its name changed");
        Assert.Equal("All notes", host.Workspace.SavedQueries.Single(query => query.Id == id).Name);
        Assert.True(
            host.Shell.QueriesRenameRow.IsVisible && box.IsKeyboardFocused,
            $"the rename box closed for an Enter that renamed nothing; the keys are on {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>A republish of the Queries lists during the wait rebuilds the saved queries' rows
    /// and leaves the keys in the box, so the Enter held back there still renames the query once
    /// after the wait. It renamed at once before.</summary>
    [Fact]
    public void AnEnterInDoubtInTheRenameBoxStillRenamesOnceAfterTheWaitWhenTheListsRepublish() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        (_, TextBox box, string id) = TheKeysOnRename(host, "All notes");
        using var keys = new TimedKeys(host.Shell);
        OpenTheBoxByAPair(keys, box);
        box.Text = "Renamed notes";
        keys.Pair(400);

        Assert.True(Renames(host) == 0, "the Enter in doubt in the rename box renamed the query at once, not after the wait");
        Assert.True(keys.HeldOneBack, "premise: the Enter in the rename box was not held back");
        _ = SaveQueryIn(host.Session, "Second");
        host.Workspace.RefreshBaseQueries();
        host.Settle();
        _ = PumpedDispatcher.PumpUntil(() => host.Workspace.SavedQueries.Count == 2, TimeSpan.FromSeconds(10));
        Assert.True(
            host.Workspace.SavedQueries.Count == 2 && host.Shell.QueriesRenameRow.IsVisible && box.IsKeyboardFocused,
            $"premise: the republish listed {host.Workspace.SavedQueries.Count} saved queries, or moved the keys to {Describe(Keyboard.FocusedElement)}");

        keys.NoOtherEnterCame();
        host.Settle();

        Assert.True(Renames(host) == 1, $"the Enter held back in the rename box renamed the query {Renames(host)} times after the republish, not once");
        Assert.Equal("Renamed notes", host.Workspace.SavedQueries.Single(query => query.Id == id).Name);
    });

    /// <summary>Escape in the wait of an Enter held back in the box: the box closes, and nothing is
    /// renamed, then or once the wait would have ended. The held-back Enter acted ahead of every
    /// other key, Escape too, so it renamed the query before the box's own Escape closed it. Escape
    /// says no, and a lost Enter is better than a wrong rename.</summary>
    [Fact]
    public void EscapeInTheWaitRenamesNothingAndClosesTheRenameBox() => RunSta(() =>
    {
        using var host = new ShownShell(startInteractionBackgroundWork: false, ("Notes.base", NotesBase), ("a.md", "# A\n"));
        (_, TextBox box, string id) = TheKeysOnRename(host, "All notes");
        using var keys = new TimedKeys(host.Shell);
        OpenTheBoxByAPair(keys, box);
        box.Text = "Renamed notes";
        keys.Pair(400);
        Assert.True(Renames(host) == 0 && keys.HeldOneBack, "premise: the Enter in the rename box was not held back");

        keys.Down(450, Key.Escape);
        keys.Up(530, Key.Escape);
        keys.NoOtherEnterCame();
        host.Settle();

        Assert.True(Renames(host) == 0, $"Escape in the wait of the Enter held back in the rename box renamed the query {Renames(host)} times");
        Assert.Equal("All notes", host.Workspace.SavedQueries.Single(query => query.Id == id).Name);
        Assert.False(host.Shell.QueriesRenameRow.IsVisible, "Escape in the wait left the rename box open");
    });

    /// <summary>The saved query <paramref name="name"/> listed and selected on the Queries leaf,
    /// and the keys on Rename…: Rename…, its box, closed, and the query's id.</summary>
    private static (Button Rename, TextBox Box, string Id) TheKeysOnRename(ShownShell host, string name)
    {
        string id = SaveQueryIn(host.Session, name);
        ListBox list = ShowTheQueries(host, "QueriesSavedList");
        list.SelectedIndex = 0;
        list.UpdateLayout();
        Button rename = QueriesElement<Button>(host, "QueriesRename");
        _ = host.Shell.Activate();
        host.Settle();
        Assert.True(
            rename.IsEnabled && rename.Focus() && ReferenceEquals(rename, Keyboard.FocusedElement),
            $"keyboard premise: Rename… could not take the keys (they are on {Describe(Keyboard.FocusedElement)})");
        host.Settle();
        Assert.False(host.Shell.QueriesRenameRow.IsVisible, "premise: the rename box was open before Rename…");
        return (rename, host.Shell.QueriesRenameBox, id);
    }

    /// <summary>The press on Rename… as a pair, which opens the box and puts the keys in
    /// it.</summary>
    private static void OpenTheBoxByAPair(TimedKeys keys, TextBox box)
    {
        keys.Pair(0);
        Assert.True(box.IsKeyboardFocused, $"premise: Rename… left the keys on {Describe(Keyboard.FocusedElement)}, not in its box");
    }

    /// <summary>What the workspace said of renames: one made, one that failed, or one refused
    /// for an empty name.</summary>
    private static int Renames(ShownShell host) => host.Announced.Count(said =>
        said is A11yEvent.BasesSavedQueryRenamed or A11yEvent.BasesSavedQueryRenameFailed or A11yEvent.BasesSavedQueryRenameNameNeeded);
}
