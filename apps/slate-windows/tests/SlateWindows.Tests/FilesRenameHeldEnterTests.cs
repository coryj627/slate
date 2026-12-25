// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Controls;
using System.Windows.Input;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2222): Enter in the Files name box renames the note and puts the keys on its
/// row. Held, it went on to open that row, in the reader's current tab. The real window over a
/// real vault, its keys sent through <see cref="TimedKeys"/>.
/// </summary>
public sealed class FilesRenameHeldEnterTests
{
    /// <summary>The hold renames beta.md and opens nothing, by the keyboard's own repeats and by
    /// the pairs NVDA sends first in their place. A new Enter on the row then opens it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheEnterThatRenamesOpensNothing(bool underNvda) => RunSta(() =>
    {
        using var host = new ShownShell(("alpha.md", "# Alpha\n"), ("beta.md", "# Beta\n"));
        using var files = new ShownShellSidebar(host);
        files.Sidebar.SelectedNode = Flatten(files.Sidebar.RootNodes).Single(node => node.Path == "beta.md");
        host.Settle();
        host.Shell.Activate();
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Files), "premise: the Files tree took no keys");
        host.Settle();
        var opened = new List<string>();
        // An open that moves the keys into the note is Enter's. The others follow the selection.
        files.Sidebar.OpenTargetRequested += (_, request) =>
        {
            if (request.FocusEditor)
            {
                opened.Add(request.Path);
            }
        };
        using var keys = new TimedKeys(host.Shell);
        keys.Down(0, Key.F2);
        keys.Up(80, Key.F2);
        TextBox box = host.Shell.SidebarMutationNameTextBox;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => box.IsKeyboardFocused, TimeSpan.FromSeconds(10)),
            $"premise: F2 did not put the keys in the name box (they are on {Keyboard.FocusedElement})");
        box.Text = "gamma.md";

        keys.Down(1000);
        if (underNvda)
        {
            keys.Up(1000);
        }

        TheKeysAreOnGammasRow(host, files);
        if (underNvda)
        {
            keys.Pairs(1516, 2);
            keys.Down(1600);
            keys.RawRepeats(1633, 3);
        }
        else
        {
            keys.RawRepeats(1500, 5);
            keys.Up(1650);
        }

        Assert.True(opened.Count == 0, $"the Enter that renamed the note went on to open {string.Join(", ", opened)}");

        // NVDA kept the key-up, so Windows calls the next press a repeat.
        keys.Down(4000, raw: underNvda);
        keys.Up(4080);
        Assert.Equal(["gamma.md"], opened);
    });

    /// <summary>A row with nothing to open leaves Enter unhandled, held as pressed.</summary>
    [Fact]
    public void AFolderWithNoNoteLeavesEnterUnhandled() => RunSta(() =>
    {
        using var host = new ShownShell(("docs/inner.md", "# Inner\n"));
        using var files = new ShownShellSidebar(host);
        files.Sidebar.SelectedNode = Flatten(files.Sidebar.RootNodes).Single(node => node.Path == "docs");
        host.Settle();
        host.Shell.Activate();
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Files), "premise: the Files tree took no keys");
        host.Settle();
        Assert.True(
            Keyboard.FocusedElement is TreeViewItem { DataContext: FileTreeNodeViewModel { Path: "docs" } },
            $"premise: the keys are not on the docs row (they are on {Keyboard.FocusedElement})");
        var handled = new List<bool>();
        host.Shell.AddHandler(
            Keyboard.KeyDownEvent,
            new KeyEventHandler((_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    handled.Add(e.Handled);
                }
            }),
            handledEventsToo: true);
        using var keys = new TimedKeys(host.Shell);

        keys.Down(0);
        keys.RawRepeats(500, 1);
        keys.Up(520);

        Assert.Equal([false, false], handled);
    });

    /// <summary>The row of the renamed note holds the keys, and the tree has settled.</summary>
    private static void TheKeysAreOnGammasRow(ShownShell host, ShownShellSidebar files)
    {
        Assert.True(File.Exists(Path.Combine(host.Root, "gamma.md")), $"premise: Enter did not rename the note ({files.Sidebar.Status})");
        PumpedDispatcher.PumpUntilDrained(files.Sidebar.TreeRefreshCompletion, TimeSpan.FromSeconds(30));
        host.Settle();
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => Keyboard.FocusedElement is TreeViewItem { DataContext: FileTreeNodeViewModel { Path: "gamma.md" } },
                TimeSpan.FromSeconds(10)),
            $"premise: the keys are not on gamma.md's row (they are on {Keyboard.FocusedElement})");
    }

    private static IEnumerable<FileTreeNodeViewModel> Flatten(IEnumerable<FileTreeNodeViewModel> nodes) =>
        nodes.SelectMany(node => Flatten(node.Children).Prepend(node));

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(90), "The held-Enter rename fact timed out.");
}
