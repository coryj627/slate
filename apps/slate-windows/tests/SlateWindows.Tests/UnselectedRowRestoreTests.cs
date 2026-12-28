// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2111; the owner's answer of 2026-12-24, "yes, back to the
/// same unselected row"): closing the command palette or a sheet puts the keys
/// back on the Files row they were on when it opened, when that row was not the
/// selection: a tree row a landing focused, beside the row the reader selected,
/// or a dual pane row Ctrl+Down reached, with its folder selected in the tree.
/// The keys move once, onto the row, focused unselected, so nothing is
/// selected, opened or said; so too after a publication under the palette that
/// keeps the row. A row the keys left selected comes back as before. The
/// shipped window, with a real Files sidebar attached through the lifecycle's
/// own setter (<see cref="ShownShellSidebar"/>'s shape), its announcements kept.
/// </summary>
public sealed class UnselectedRowRestoreTests
{
    /// <summary>The keys on an unselected row; the palette or Settings opened
    /// and closed. Main put them on the tree's selected row, a.md, or on the
    /// dual pane's first row.</summary>
    [Theory]
    [InlineData("palette", "tree")]
    [InlineData("settings", "tree")]
    [InlineData("palette", "dual pane")]
    [InlineData("settings", "dual pane")]
    public void ClosingASurfacePutsTheKeysBackOnTheUnselectedRowTheyWereOn(string surface, string where) => StaThread.RunPumped(() =>
    {
        using var rig = new Rig();
        UIElement row = where == "tree" ? rig.KeysOnAnUnselectedTreeRow() : rig.KeysOnAnUnselectedDualPaneRow();
        FileTreeNodeViewModel? selected = rig.Sidebar.SelectedNode;

        rig.OpenAndClose(surface);

        rig.AssertTheKeysCameBackTo(row, surface);
        Assert.False(row is TreeViewItem { IsSelected: true } or ListBoxItem { IsSelected: true }, $"the {surface}'s close selected {Rig.Describe(row)}");
        Assert.Same(selected, rig.Sidebar.SelectedNode);
        rig.AssertNothingOpenedOrSaid(surface);
    });

    /// <summary>The republish gate: the keys on b.md's row, unselected, beside
    /// the selected a.md; the palette opened, and a note written outside Slate
    /// publishes the tree under it. The publication keeps b.md's row, and the
    /// close puts the keys back on it. Main put them on a.md.</summary>
    [Fact]
    public void ClosingThePaletteAfterAPublicationUnderItPutsTheKeysBackOnTheKeptRow() => StaThread.RunPumped(() =>
    {
        using var rig = new Rig();
        TreeViewItem row = rig.KeysOnAnUnselectedTreeRow();

        rig.OpenAndClose("palette", underTheSurface: () => rig.PublishANewNoteKeeping(row, "b.md"));

        rig.AssertTheKeysCameBackTo(row, "palette");
        Assert.False(row.IsSelected, "the palette's close selected b.md's row");
        Assert.Equal("a.md", rig.Sidebar.SelectedNode?.Path);
        rig.AssertNothingOpenedOrSaid("palette");
    });

    /// <summary>The guard: the keys on the tree's selected row, b.md; the
    /// palette opened and closed. The tree's own landing puts them back on it,
    /// as before, and nothing is opened or said.</summary>
    [Fact]
    public void ClosingThePalettePutsTheKeysBackOnTheSelectedRowTheyWereOn() => StaThread.RunPumped(() =>
    {
        using var rig = new Rig();
        TreeViewItem row = rig.SelectAndFocusTreeRow("b.md");

        rig.OpenAndClose("palette");

        rig.AssertTheKeysCameBackTo(row, "palette");
        Assert.True(row.IsSelected, "the palette's close left b.md's row unselected");
        Assert.Equal("b.md", rig.Sidebar.SelectedNode?.Path);
        rig.AssertNothingOpenedOrSaid("palette");
    });

    /// <summary>The shown shell over three notes and a folder of three, with a
    /// Files sidebar attached as the lifecycle attaches one, its opens and its
    /// announcements logged.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly List<IInputElement> _focus;
        private readonly List<A11yEvent> _said = [];
        private readonly List<string> _opens = [];
        private int _focusMark;
        private int _saidMark;
        private int _opensMark;
        private int _announcedMark;
        private int _renderedMark;

        public Rig()
        {
            Host = new ShownShell(
                ("a.md", "# A\n"),
                ("b.md", "# B\n"),
                ("c.md", "# C\n"),
                ("f/x.md", "# X\n"),
                ("f/y.md", "# Y\n"),
                ("f/z.md", "# Z\n"));
            Host.Workspace.IsRightPaneVisible = false;
            Sidebar = new FilesSidebarViewModel(
                Host.Session,
                _said.Add,
                vaultRoot: Host.Root,
                localAppDataRoot: Path.Combine(Host.Root, "device-state"));
            PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion);
            SetFileSidebar(Sidebar);
            Sidebar.OpenTargetRequested += (_, request) => _opens.Add(request.Path);
            Host.Settle();
            _focus = Host.RecordFocusChanges();
        }

        public ShownShell Host { get; }

        public FilesSidebarViewModel Sidebar { get; }

        private string KeysAt => Describe(Keyboard.FocusedElement);

        private IReadOnlyList<IInputElement> FocusChangesSinceMark => [.. _focus.Skip(_focusMark)];

        /// <summary>The reader selects a.md, then the keys move to b.md's row
        /// unselected, as a landing puts them there.</summary>
        public TreeViewItem KeysOnAnUnselectedTreeRow()
        {
            _ = SelectAndFocusTreeRow("a.md");
            TreeViewItem row = TreeRow("b.md");
            Assert.True(LandingTreeViewItem.FocusUnselected(row), "premise: b.md's row did not take the keys");
            Host.Settle();
            Assert.True(row.IsKeyboardFocused, $"premise: the keys are on {KeysAt}, not on b.md's row");
            Assert.False(row.IsSelected, "premise: b.md's row is selected");
            Assert.Equal("a.md", Sidebar.SelectedNode?.Path);
            return row;
        }

        /// <summary>The reader selects folder f with the dual pane on; the
        /// dual pane's landing puts the keys on its first row, and Ctrl+Down
        /// moves them to its second, unselected.</summary>
        public ListBoxItem KeysOnAnUnselectedDualPaneRow()
        {
            Sidebar.IsDualPaneEnabled = true;
            Sidebar.SelectedNode = Node("f");
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Sidebar.DualPaneFiles.Count(node => !node.IsPlaceholder) == 3),
                "premise: the dual pane never listed f's three notes");
            Host.Settle();
            ListBox list = ShownShell.Descendants(Host.Shell).OfType<ListBox>()
                .Single(candidate => AutomationProperties.GetAutomationId(candidate) == "SidebarDualPane");
            Assert.True(SelectorFocus.LandOnStop(list), "premise: the dual pane's landing took nothing");
            Host.Settle();
            Assert.True(
                ReferenceEquals(list.ItemContainerGenerator.ContainerFromIndex(0), Keyboard.FocusedElement),
                $"premise: the keys are on {KeysAt}, not on the dual pane's first row");

            CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () => Press(Key.Down));
            Host.Settle();

            var row = Assert.IsAssignableFrom<ListBoxItem>(Keyboard.FocusedElement);
            Assert.True(
                ReferenceEquals(list.ItemContainerGenerator.ContainerFromIndex(1), row),
                $"premise: Ctrl+Down put the keys on {KeysAt}, not on the dual pane's second row");
            Assert.False(row.IsSelected, "premise: Ctrl+Down selected the dual pane's second row");
            Assert.Null(list.SelectedItem);
            Assert.Equal("f", Sidebar.SelectedNode?.Path);
            return row;
        }

        /// <summary>The reader selects <paramref name="path"/> and puts the
        /// keys on its row, as an arrow onto it does.</summary>
        public TreeViewItem SelectAndFocusTreeRow(string path)
        {
            Sidebar.SelectedNode = Node(path);
            Host.Settle();
            TreeViewItem row = TreeRow(path);
            Assert.True(row.Focus(), $"premise: {path}'s row did not take the keys");
            Host.Settle();
            Assert.True(row.IsSelected, $"premise: {path}'s row is not selected");
            return row;
        }

        /// <summary>A note written outside Slate, then the rescan's tree
        /// publication, as <c>FilesRegionLandingTests.RescanAndRefresh</c> runs
        /// it. The publication keeps <paramref name="row"/>, the row of
        /// <paramref name="path"/>, in its container.</summary>
        public void PublishANewNoteKeeping(TreeViewItem row, string path)
        {
            File.WriteAllText(Path.Combine(Host.Root, "d.md"), "# D\n");
            using (var scan = new CancelToken())
            {
                _ = Host.Session.Rescan(scan);
            }

            Task<ulong> refresh = Sidebar.RefreshForRescanAsync(reportCount: false, CancellationToken.None);
            Assert.True(PumpedDispatcher.PumpUntil(() => refresh.IsCompleted), "premise: the rescan's tree refresh never finished");
            Host.Settle();
            Assert.Contains(Sidebar.RootNodes, node => node.Path == "d.md");
            Assert.True(ReferenceEquals(row, TreeRow(path)), $"premise: the publication gave {path} a new row");
            Assert.True(Host.Shell.CommandPaletteOverlay.IsKeyboardFocusWithin, $"premise: the publication took the keys from the palette to {KeysAt}");
        }

        /// <summary>The palette or Settings opened over the keys and closed
        /// again, the logs marked while it holds them;
        /// <paramref name="underTheSurface"/> runs before the close.</summary>
        public void OpenAndClose(string surface, Action? underTheSurface = null)
        {
            bool palette = surface == "palette";
            if (palette)
            {
                Host.Lifecycle.Palette.Open();
            }
            else
            {
                Host.Lifecycle.OpenSettingsCommand.Execute(null);
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => Host.Shell.OpenModalSurface == ModalSurface.Settings, TimeSpan.FromSeconds(15)),
                    "premise: Settings never opened");
            }

            Host.Settle();
            UIElement overlay = palette ? Host.Shell.CommandPaletteOverlay : Host.Shell.SettingsOverlay;
            Assert.True(overlay.IsKeyboardFocusWithin, $"premise: the {surface} did not take the keys; they are on {KeysAt}");
            Mark();
            underTheSurface?.Invoke();
            if (palette)
            {
                Host.Lifecycle.Palette.Dismiss();
            }
            else
            {
                Host.Lifecycle.CloseSettings();
            }

            Host.Settle();
            Assert.Null(Host.Shell.OpenModalSurface);
        }

        /// <summary>The keys are on <paramref name="row"/>, moved there in one
        /// focus change since the mark.</summary>
        public void AssertTheKeysCameBackTo(UIElement row, string surface)
        {
            IReadOnlyList<IInputElement> moves = FocusChangesSinceMark;
            string trail = string.Join(" -> ", moves.Select(Describe));
            Assert.True(
                ReferenceEquals(row, Keyboard.FocusedElement),
                $"the {surface}'s close put the keys on {KeysAt}, not back on {Describe(row)}; they went {trail}");
            Assert.True(
                moves.Count == 1 && ReferenceEquals(moves[0], row),
                $"the {surface}'s close moved the keys {moves.Count} times: {trail}");
        }

        /// <summary>Since the mark the sidebar opened nothing and said
        /// nothing, and the workspace said nothing.</summary>
        public void AssertNothingOpenedOrSaid(string surface)
        {
            Assert.True(_opens.Count == _opensMark, $"the {surface}'s close opened {string.Join(", ", _opens.Skip(_opensMark))}");
            Assert.Empty(_said.Skip(_saidMark));
            Assert.Empty(Host.Announced.Skip(_announcedMark));
            Assert.Empty(Host.RenderedAnnounced.Skip(_renderedMark));
        }

        public static string Describe(IInputElement? element) => element switch
        {
            null => "nothing",
            TreeViewItem { DataContext: FileTreeNodeViewModel node } => $"tree row {node.Path}",
            ListBoxItem { DataContext: FileTreeNodeViewModel node } => $"list row {node.Path}",
            FrameworkElement framework => $"{framework.GetType().Name} '{AutomationProperties.GetName(framework)}' ({AutomationProperties.GetAutomationId(framework)})",
            _ => element.GetType().Name,
        };

        public void Dispose()
        {
            try
            {
                SetFileSidebar(null);
                PumpedDispatcher.PumpUntilDrained(Sidebar.BeginSessionShutdownAndCaptureWork().SessionWork);
            }
            finally
            {
                Host.Dispose();
            }
        }

        private void Mark()
        {
            PumpedDispatcher.Drain();
            _focusMark = _focus.Count;
            _saidMark = _said.Count;
            _opensMark = _opens.Count;
            _announcedMark = Host.Announced.Count;
            _renderedMark = Host.RenderedAnnounced.Count;
        }

        private FileTreeNodeViewModel Node(string path) =>
            Sidebar.RootNodes.Single(node => node.Path == path && !node.IsPlaceholder);

        private TreeViewItem TreeRow(string path)
        {
            Host.Shell.UpdateLayout();
            return Assert.IsAssignableFrom<TreeViewItem>(Host.Shell.FilesTree.ItemContainerGenerator.ContainerFromItem(Node(path)));
        }

        private void Press(Key key)
        {
            _ = InputManager.Current.ProcessInput(new KeyEventArgs(
                Keyboard.PrimaryDevice, PresentationSource.FromVisual(Host.Shell)!, Environment.TickCount, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            });
        }

        private void SetFileSidebar(FilesSidebarViewModel? sidebar) =>
            (typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.FileSidebar), BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException("FileSidebar is gone"))
            .SetValue(Host.Lifecycle, sidebar);
    }
}
