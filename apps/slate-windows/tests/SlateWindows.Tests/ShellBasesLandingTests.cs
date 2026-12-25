// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using SlateWindows.Bases;
using SlateWindows.Canvas;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W7-7 PR 4b (#1247, R-5; the completeness sweep's G20): the editor
/// region's landing on a Base tab — F6's, a restore's last resort — lands
/// INSIDE the surface: its current or first cell, silently. It landed on the
/// tab's header, which F6 then read as a refusal of the editor region and
/// moved on. The shipped window, shown, over a real workspace with a Base
/// open.
/// </summary>
public sealed class ShellBasesLandingTests : IDisposable
{
    private readonly FixtureVault _fixture = FixtureVault.Create(3, "shell-bases-landing");
    private readonly VaultSession _session;

    public ShellBasesLandingTests()
    {
        File.WriteAllText(
            Path.Combine(_fixture.Root, "Notes.base"),
            "filters: 'file.ext == \"md\"'\nviews:\n  - type: table\n    name: Main\n    order:\n      - file.name\n");
        // #1955 (comment 7753102934): a second base file, for the Base files list's facts.
        File.WriteAllText(Path.Combine(_fixture.Root, "Other.base"), TableBase);
        _session = VaultSession.OpenFilesystem(_fixture.Root);
        using var cancel = new CancelToken();
        _session.ScanInitial(cancel);
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    [Fact]
    public void TheEditorRegionLandsInsideABaseTab() => RunSta(() =>
    {
        var announced = new List<A11yEvent>();
        using var workspace = new WorkspaceViewModel(
            _session, _fixture.Root, () => [], announced.Add, startInteractionBackgroundWork: false);
        var shell = new MainWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = 1200,
            Height = 800,
        };
        var lifecycle = Assert.IsType<VaultLifecycleViewModel>(shell.DataContext);
        System.Reflection.PropertyInfo slot = typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.Workspace))
            ?? throw new InvalidOperationException("Workspace is gone");
        System.Reflection.PropertyInfo open = typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.IsVaultOpen))
            ?? throw new InvalidOperationException("IsVaultOpen is gone");
        try
        {
            slot.SetValue(lifecycle, workspace);
            open.SetValue(lifecycle, true);
            workspace.OpenPath("Notes.base");
            shell.Show();
            shell.UpdateLayout();
            PumpedDispatcher.Drain();
            BaseSurfaceView surface = Descendants(shell).OfType<BaseSurfaceView>().Single(view => view.IsVisible);
            Assert.True(surface.GridForTests.IsVisible, "premise: the Base shows its table");

            Assert.True(ShownShell.LandRegion(shell, ShellRegionKind.Editor), "the editor region refused a Base tab");

            Assert.IsType<DataGridCell>(Keyboard.FocusedElement);
            Assert.True(surface.IsKeyboardFocusWithin, "the keys are not in the Base's surface");
            Assert.Equal(ShellRegionKind.Editor, ((IShellRegionHost)shell).FocusedRegion());
        }
        finally
        {
            open.SetValue(lifecycle, false);
            slot.SetValue(lifecycle, null);
            shell.Close();
        }
    });

    /// <summary>
    /// Codex PR 4b r1 F3 (R-5 (h), G20): the query builder opened from the
    /// menu or the palette over a Queries row takes that ROW as its restore
    /// token; saving refreshes the leaf, which rebuilds every row, so the
    /// token is dead when the builder closes. The restore fell back to the
    /// active tab's editor — out of the right pane. It lands the keys back
    /// on the rows they were in: the same saved query's fresh row.
    /// </summary>
    [Fact]
    public void ABuilderClosedOverARepublishedQueriesRowLandsBackOnItsRow() => RunSta(() =>
    {
        ulong scratch = _session.OpenBase("Notes.base");
        try
        {
            _ = _session.SaveQuery(
                "All notes", description: null, _session.BaseViewQueryJson(scratch, 0), SavedQuerySourceSyntax.Builder);
        }
        finally
        {
            _session.CloseBase(scratch);
        }

        using var workspace = new WorkspaceViewModel(
            _session, _fixture.Root, () => [], _ => { }, startInteractionBackgroundWork: false);
        var shell = new MainWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = 1200,
            Height = 800,
        };
        var lifecycle = Assert.IsType<VaultLifecycleViewModel>(shell.DataContext);
        System.Reflection.PropertyInfo slot = typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.Workspace))
            ?? throw new InvalidOperationException("Workspace is gone");
        System.Reflection.PropertyInfo open = typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.IsVaultOpen))
            ?? throw new InvalidOperationException("IsVaultOpen is gone");
        try
        {
            slot.SetValue(lifecycle, workspace);
            open.SetValue(lifecycle, true);
            workspace.OpenPath("Notes.base");
            workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "queries");
            shell.Show();
            shell.UpdateLayout();
            PumpedDispatcher.Drain();
            ListBox list = shell.QueriesSavedList;
            SavedQuerySummary query = Assert.Single(workspace.SavedQueries);
            list.UpdateLayout();
            var token = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(query));
            Assert.True(token.Focus(), "premise: the saved query's row refused the keys");

            workspace.BasesNewQueryCommand.Execute(null);
            PumpedDispatcher.Drain();
            Assert.NotNull(workspace.BaseQueryBuilderSheet);
            Assert.True(workspace.BaseQueryBuilderSheet!.SaveAsSavedQuery("Second", null), "premise: the builder did not save");
            workspace.RefreshBaseQueries();
            PumpedDispatcher.Drain();
            Assert.Equal(2, workspace.SavedQueries.Count);
            Assert.Null(PresentationSource.FromVisual(token));

            workspace.CloseQueryBuilder();
            PumpedDispatcher.Drain();

            var row = Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
            Assert.Same(list, ItemsControl.ItemsControlFromItemContainer(row));
            Assert.Equal(query.Id, Assert.IsType<SavedQuerySummary>(row.DataContext).Id);
            Assert.False(shell.ContentPaneBorder.IsKeyboardFocusWithin, "the keys left the right pane for the editor");
        }
        finally
        {
            open.SetValue(lifecycle, false);
            slot.SetValue(lifecycle, null);
            shell.Close();
        }
    });

    /// <summary>PR 4b codex round 2, F2: a dashboard with no sections had no
    /// stop in its surface, so the editor region's landing fell through to
    /// the tab header, which F6 read as a refusal and moved on. It lands on
    /// the dashboard's empty notice.</summary>
    [Fact]
    public void TheEditorRegionLandsOnAnEmptyDashboardsNotice() => RunSta(() =>
    {
        string id = _session.SaveDashboard("Board", []);
        using var workspace = new WorkspaceViewModel(
            _session, _fixture.Root, () => [], _ => { }, startInteractionBackgroundWork: false);
        var shell = new MainWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = 1200,
            Height = 800,
        };
        var lifecycle = Assert.IsType<VaultLifecycleViewModel>(shell.DataContext);
        System.Reflection.PropertyInfo slot = typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.Workspace))
            ?? throw new InvalidOperationException("Workspace is gone");
        System.Reflection.PropertyInfo open = typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.IsVaultOpen))
            ?? throw new InvalidOperationException("IsVaultOpen is gone");
        try
        {
            slot.SetValue(lifecycle, workspace);
            open.SetValue(lifecycle, true);
            workspace.OpenDashboard(id, "Board");
            shell.Show();
            shell.UpdateLayout();
            PumpedDispatcher.Drain();
            DashboardSurfaceView surface = Descendants(shell).OfType<DashboardSurfaceView>().Single(view => view.IsVisible);
            Assert.True(surface.EmptyStateForTests.IsVisible, "premise: the empty dashboard shows no notice");

            Assert.True(ShownShell.LandRegion(shell, ShellRegionKind.Editor), "the editor region refused an empty dashboard tab");

            Assert.Same(surface.EmptyStateForTests, Keyboard.FocusedElement);
            Assert.Equal(ShellRegionKind.Editor, ((IShellRegionHost)shell).FocusedRegion());
        }
        finally
        {
            open.SetValue(lifecycle, false);
            slot.SetValue(lifecycle, null);
            shell.Close();
        }
    });

    public static TheoryData<string, string> QueriesRows()
    {
        var rows = new TheoryData<string, string>();
        foreach (string list in new[] { "Saved queries", "Base files", "Dashboards" })
        {
            foreach (string selection in new[] { "nothing selected", "the row selected", "another row selected" })
            {
                rows.Add(list, selection);
            }
        }

        return rows;
    }

    /// <summary>#1955 (comment 7753102934): Enter on a row of the Queries leaf's three lists
    /// opens the row's item, as a double-click on the row does: a saved query runs, a base file
    /// opens, a dashboard opens. The row is the one that holds the keys, selected or not, and
    /// also while another row of its list is selected: a landing focuses a row without selecting
    /// it. The lists had only their double-click, so Enter opened nothing.</summary>
    [Theory]
    [MemberData(nameof(QueriesRows))]
    public void EnterOnAQueriesLeafRowOpensIt(string list, string selection) => RunSta(() =>
    {
        SeedTheQueriesLists(_session);
        WithTheQueriesLeaf((workspace, shell, unused) =>
        {
            (ListBox box, object target, object other, Func<WorkspaceTabViewModel, bool> opensTarget) = RowsOf(workspace, shell, list);
            _ = PutTheKeysOn(box, target, selection switch
            {
                "nothing selected" => null,
                "the row selected" => target,
                _ => other,
            });
            Assert.True(OpenTabs(workspace).Length == 0, $"premise: {Tabs(OpenTabs(workspace))} was open before Enter");

            Press(shell, Key.Enter);
            PumpedDispatcher.Drain();

            WorkspaceTabViewModel[] opened = OpenTabs(workspace);
            Assert.True(
                opened.Length == 1 && opensTarget(opened[0]),
                $"Enter on a row of {list}, {selection}, opened {Tabs(opened)}, not that row's item alone");
        });
    });

    /// <summary>A guard for <see cref="EnterOnAQueriesLeafRowOpensIt"/>, green before its fix and
    /// after it: under the palette's seal (a thread-modal section over the shell) Enter on a row
    /// of the Queries leaf opens nothing. The window's admission (MainWindow.SealTakes) takes
    /// every key first, so a list's own Enter runs only when the shell is not sealed.</summary>
    [Theory]
    [InlineData("Saved queries")]
    [InlineData("Base files")]
    [InlineData("Dashboards")]
    public void EnterOnAQueriesLeafRowOpensNothingUnderTheSeal(string list) => RunSta(() =>
    {
        SeedTheQueriesLists(_session);
        WithTheQueriesLeaf((workspace, shell, lifecycle) =>
        {
            (ListBox box, object target, _, _) = RowsOf(workspace, shell, list);
            _ = PutTheKeysOn(box, target, target);
            ComponentDispatcher.PushModal();
            try
            {
                Assert.True(lifecycle.Palette.IsSealed, "premise: the thread-modal section did not seal the palette");

                Press(shell, Key.Enter);
                PumpedDispatcher.Drain();

                WorkspaceTabViewModel[] opened = OpenTabs(workspace);
                Assert.True(opened.Length == 0, $"Enter on a row of {list} under the seal opened {Tabs(opened)}");
            }
            finally
            {
                ComponentDispatcher.PopModal();
            }
        });
    });

    /// <summary>#1955 (comment 7753102934), one physical press, one open: Enter held down on a
    /// row of the Queries leaf's lists opens nothing and says nothing while it repeats, and a new
    /// press then opens the row's item once. The keys can come to a row with Enter already down,
    /// as a landing brings them, and its repeats are no press, by the keyboard's own account
    /// (HeldKey), as on the template picker. The hold's keys come as the keyboard sends them
    /// (<see cref="HeldKeys"/>). The let-go and the new press come with the message times the
    /// fact gives them (<see cref="TimedKeys"/>), the press two seconds after the let-go, as in
    /// <see cref="BaseListHeldEnterTests"/>: a press posted just after the key-up comes within one
    /// step of the message clock, which only NVDA taking a hold over does, and the held-Enter rule
    /// reads it so (#2222). The new press's open moves the keys to the new tab, so the
    /// repeats of a held new press are that tab's: in a base they reach its grid, whose own Enter
    /// opens a row (#2222). The fact ends at the new press's key-up. The workspace runs its
    /// interaction work inline, so the registry's lists publish in the caller's turn and no
    /// background line is said during the hold.</summary>
    [Theory]
    [InlineData("Saved queries")]
    [InlineData("Base files")]
    [InlineData("Dashboards")]
    public void AHeldEnterOnAQueriesLeafRowOpensNothingUntilANewPress(string list) => RunSta(() =>
    {
        using var host = new ShownShell(
            startInteractionBackgroundWork: false,
            ("note0.md", "# Note\n"),
            ("Notes.base", TableBase),
            ("Other.base", TableBase));
        SeedTheQueriesLists(host.Session);
        host.Shell.Activate();
        host.Settle();
        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "queries");
        host.Workspace.IsRightPaneVisible = true;
        host.Workspace.RefreshBaseQueries();
        host.Settle();
        ListBox shown = list switch
        {
            "Saved queries" => host.Shell.QueriesSavedList,
            "Base files" => host.Shell.QueriesBaseFilesList,
            _ => host.Shell.QueriesDashboardsList,
        };
        Assert.True(
            PumpedDispatcher.PumpUntil(() => shown.Items.Count >= 2 && shown.IsVisible, TimeSpan.FromSeconds(10)),
            $"premise: {list} never listed its two rows (items {shown.Items.Count}, shown {shown.IsVisible})");
        host.Settle();
        (ListBox box, object target, _, Func<WorkspaceTabViewModel, bool> opensTarget) = RowsOf(host.Workspace, host.Shell, list);
        ListBoxItem row = PutTheKeysOn(box, target, target);
        host.Settle();
        string shownBefore = Tabs(OpenTabs(host.Workspace));
        Assert.True(!OpenTabs(host.Workspace).Any(opensTarget), $"premise: {shownBefore} was open before Enter");
        int heard = host.Announced.Count;

        HeldKeys.Down(host.Shell, Key.Enter, held: true);
        HeldKeys.Down(host.Shell, Key.Enter, held: true);
        HeldKeys.Down(host.Shell, Key.Enter, held: true);
        host.Settle();

        string shownHeld = Tabs(OpenTabs(host.Workspace));
        Assert.True(shownHeld == shownBefore, $"the repeats of an Enter held on a row of {list} left {shownHeld} open, not {shownBefore}");
        Assert.True(
            host.Announced.Count == heard,
            $"the repeats of an Enter held on a row of {list} said {string.Join(", ", host.Announced.Skip(heard))}");
        Assert.True(
            ReferenceEquals(row, Keyboard.FocusedElement),
            $"the repeats moved the keys off the row, to {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}");

        using var keys = new TimedKeys(host.Shell);
        keys.Up(80);
        keys.Down(2000);
        keys.Up(2080);
        host.Settle();

        WorkspaceTabViewModel[] opened = OpenTabs(host.Workspace);
        Assert.True(
            opened.Count(opensTarget) == 1,
            $"a new Enter on a row of {list} after the hold left {Tabs(opened)} open, not that row's item once");
    });

    /// <summary>#1955 (comment 7753102934): Ctrl+Enter on a base file's row opens the file in a
    /// new tab, and the tab open before stays, as Ctrl+Enter on a Backlinks row does
    /// (PanelModifierTarget). Enter alone opens it in the current tab, as Open does. Saved
    /// queries and dashboards open in a new tab on every route (RunSavedQuery, OpenDashboard), so
    /// their rows have no Ctrl+Enter of their own.</summary>
    [Fact]
    public void CtrlEnterOnABaseFileRowOpensItInANewTab() => RunSta(() =>
    {
        SeedTheQueriesLists(_session);
        WithTheQueriesLeaf((workspace, shell, unused) =>
        {
            workspace.OpenPath("note0.md");
            PumpedDispatcher.Drain();
            Assert.True(
                OpenTabs(workspace) is [{ Path: "note0.md" }],
                $"premise: {Tabs(OpenTabs(workspace))} was open, not note0.md alone");
            (ListBox box, object target, _, Func<WorkspaceTabViewModel, bool> opensTarget) = RowsOf(workspace, shell, "Base files");
            _ = PutTheKeysOn(box, target, null);

            CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () => Press(shell, Key.Enter));
            PumpedDispatcher.Drain();

            WorkspaceTabViewModel[] opened = OpenTabs(workspace);
            Assert.True(
                opened.Length == 2 && opened.Any(tab => tab.Path == "note0.md") && opened.Any(opensTarget),
                $"Ctrl+Enter on a base file's row left {Tabs(opened)} open, not note0.md and the base file in a tab of its own");
        });
    });

    /// <summary>A table base over the vault's notes, the fixture's second base file.</summary>
    private const string TableBase =
        "filters: 'file.ext == \"md\"'\nviews:\n  - type: table\n    name: Main\n    order:\n      - file.name\n";

    /// <summary>Two saved queries and two dashboards in <paramref name="session"/>'s registry.
    /// The fixtures hold two base files.</summary>
    private static void SeedTheQueriesLists(VaultSession session)
    {
        ulong scratch = session.OpenBase("Notes.base");
        try
        {
            string query = session.BaseViewQueryJson(scratch, 0);
            _ = session.SaveQuery("All notes", description: null, query, SavedQuerySourceSyntax.Builder);
            _ = session.SaveQuery("Second", description: null, query, SavedQuerySourceSyntax.Builder);
        }
        finally
        {
            session.CloseBase(scratch);
        }

        _ = session.SaveDashboard("Board", []);
        _ = session.SaveDashboard("Second board", []);
    }

    /// <summary>The shipped window, shown, over a workspace on the fixture's session, with the
    /// right pane on the Queries leaf and the registry read.</summary>
    private void WithTheQueriesLeaf(Action<WorkspaceViewModel, MainWindow, VaultLifecycleViewModel> act)
    {
        using var workspace = new WorkspaceViewModel(
            _session, _fixture.Root, () => [], _ => { }, startInteractionBackgroundWork: false);
        var shell = new MainWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = 1200,
            Height = 800,
        };
        var lifecycle = Assert.IsType<VaultLifecycleViewModel>(shell.DataContext);
        System.Reflection.PropertyInfo slot = typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.Workspace))
            ?? throw new InvalidOperationException("Workspace is gone");
        System.Reflection.PropertyInfo open = typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.IsVaultOpen))
            ?? throw new InvalidOperationException("IsVaultOpen is gone");
        try
        {
            slot.SetValue(lifecycle, workspace);
            open.SetValue(lifecycle, true);
            workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "queries");
            workspace.IsRightPaneVisible = true;
            shell.Show();
            shell.UpdateLayout();
            PumpedDispatcher.Drain();
            workspace.RefreshBaseQueries();
            PumpedDispatcher.Drain();
            act(workspace, shell, lifecycle);
        }
        finally
        {
            open.SetValue(lifecycle, false);
            slot.SetValue(lifecycle, null);
            shell.Close();
        }
    }

    /// <summary>A list of the Queries leaf; the row a fact presses Enter on; another row of the
    /// list; and whether a tab shows the row's item.</summary>
    private static (ListBox Box, object Target, object Other, Func<WorkspaceTabViewModel, bool> OpensTarget) RowsOf(
        WorkspaceViewModel workspace, MainWindow shell, string list)
    {
        if (list == "Saved queries")
        {
            SavedQuerySummary query = workspace.SavedQueries.Single(summary => summary.Name == "Second");
            SavedQuerySummary otherQuery = workspace.SavedQueries.Single(summary => summary.Name == "All notes");
            return (shell.QueriesSavedList, query, otherQuery, tab => tab.IsSavedQueryTab && tab.Item.Id == query.Id);
        }

        if (list == "Base files")
        {
            BaseFileSummary file = workspace.BaseFiles.Single(summary => summary.Path == "Other.base");
            BaseFileSummary otherFile = workspace.BaseFiles.Single(summary => summary.Path == "Notes.base");
            return (shell.QueriesBaseFilesList, file, otherFile, tab => tab.IsBase && tab.Path == file.Path);
        }

        DashboardSummary dashboard = workspace.Dashboards.Single(summary => summary.Name == "Second board");
        DashboardSummary otherDashboard = workspace.Dashboards.Single(summary => summary.Name == "Board");
        return (shell.QueriesDashboardsList, dashboard, otherDashboard, tab => tab.IsDashboardTab && tab.Item.Id == dashboard.Id);
    }

    /// <summary>The keys on <paramref name="target"/>'s row, with <paramref name="selected"/> the
    /// list's selection.</summary>
    private static ListBoxItem PutTheKeysOn(ListBox box, object target, object? selected)
    {
        box.SelectedItem = selected;
        box.UpdateLayout();
        var row = Assert.IsType<ListBoxItem>(box.ItemContainerGenerator.ContainerFromItem(target));
        Assert.True(
            row.Focus() && ReferenceEquals(row, Keyboard.FocusedElement),
            $"keyboard premise: the row refused the keys (they are on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"})");
        Assert.True(ReferenceEquals(box.SelectedItem, selected), "premise: putting the keys on the row changed the list's selection");
        return row;
    }

    /// <summary>A key through WPF's input pipeline, down and up, to the element holding the
    /// keys.</summary>
    private static void Press(MainWindow shell, Key key)
    {
        foreach (RoutedEvent direction in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
        {
            InputManager.Current.ProcessInput(
                new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(shell)!, Environment.TickCount, key)
                {
                    RoutedEvent = direction,
                });
        }
    }

    private static WorkspaceTabViewModel[] OpenTabs(WorkspaceViewModel workspace) =>
        [.. workspace.Groups.SelectMany(group => group.Tabs)];

    private static string Tabs(WorkspaceTabViewModel[] tabs) =>
        tabs.Length == 0 ? "nothing" : string.Join(", ", tabs.Select(tab => $"{tab.Item.Kind} '{tab.Title}'"));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject nested in Descendants(child))
            {
                yield return nested;
            }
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
