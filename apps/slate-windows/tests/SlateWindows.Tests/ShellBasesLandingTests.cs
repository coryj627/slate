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

    public static TheoryData<string, bool> QueriesListsRawAndUnderNvda()
    {
        var rows = new TheoryData<string, bool>();
        foreach (string list in new[] { "Saved queries", "Base files", "Dashboards" })
        {
            rows.Add(list, false);
            rows.Add(list, true);
        }

        return rows;
    }

    /// <summary>Plan 47 CB-46 (#2222): an Enter on a row of the Queries leaf that may be the
    /// first repeat of one pressed in a field is held back, as on the shell's other rows. With no
    /// other Enter after it, it opens the row's item once, after the wait and not at once. It
    /// opened the item at once before, so a hold's first repeat opened it too. The keys come with
    /// the message times the fact gives them (<see cref="TimedKeys"/>, <see
    /// cref="AnEnterInDoubtComesToTheRow"/>).</summary>
    [Theory]
    [MemberData(nameof(QueriesListsRawAndUnderNvda))]
    public void AnEnterInDoubtOnAQueriesLeafRowOpensItOnceAfterTheWait(string list, bool underNvda) => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, Func<WorkspaceTabViewModel, bool> opensTarget) = ShowTheQueriesList(host, list);
        using var keys = new TimedKeys(host.Shell);
        ListBoxItem row = AnEnterInDoubtComesToTheRow(host, keys, box, target, underNvda);

        WorkspaceTabViewModel[] atOnce = OpenTabs(host.Workspace);
        Assert.True(
            !atOnce.Any(opensTarget),
            $"the Enter in doubt on a row of {list} opened {Tabs(atOnce)} at once, not after the wait");
        Assert.True(
            ReferenceEquals(row, Keyboard.FocusedElement),
            $"premise: the keys left the row for {Keyboard.FocusedElement?.GetType().Name ?? "nothing"} before the wait ended");

        keys.NoOtherEnterCame();
        host.Settle();

        WorkspaceTabViewModel[] opened = OpenTabs(host.Workspace);
        Assert.True(
            opened.Count(opensTarget) == 1,
            $"the Enter in doubt on a row of {list} left {Tabs(opened)} open after the wait, not that row's item once");
    });

    /// <summary>Plan 47 CB-46 (#2222): a hold's repeats open nothing on a row of the Queries leaf,
    /// also when the hold's first Enter on the row is in doubt. The hold's next repeat says that
    /// one was a repeat too, and the Enter held back is dropped; the wait then ends with nothing
    /// to do. It opened the row's item at once before. Raw, the keyboard's own repeats go on; under
    /// NVDA, pairs one repeat interval apart.</summary>
    [Theory]
    [MemberData(nameof(QueriesListsRawAndUnderNvda))]
    public void AHoldWhoseFirstEnterOnAQueriesLeafRowIsInDoubtOpensNothing(string list, bool underNvda) => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, Func<WorkspaceTabViewModel, bool> opensTarget) = ShowTheQueriesList(host, list);
        using var keys = new TimedKeys(host.Shell);
        ListBoxItem row = AnEnterInDoubtComesToTheRow(host, keys, box, target, underNvda);

        if (underNvda)
        {
            keys.Pairs(447, 4);
        }
        else
        {
            keys.RawRepeats(566, 4);
            keys.Up(700);
        }

        if (keys.HeldOneBack)
        {
            keys.NoOtherEnterCame();
        }

        host.Settle();
        WorkspaceTabViewModel[] opened = OpenTabs(host.Workspace);
        Assert.True(
            !opened.Any(opensTarget),
            $"a hold whose first Enter on a row of {list} was in doubt left {Tabs(opened)} open, not nothing");
        Assert.True(
            ReferenceEquals(row, Keyboard.FocusedElement),
            $"the hold moved the keys off the row, to {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}");
    });

    public static TheoryData<string, bool> RegistryListsRawAndUnderNvda()
    {
        var rows = new TheoryData<string, bool>();
        foreach (string list in new[] { "Saved queries", "Dashboards" })
        {
            rows.Add(list, false);
            rows.Add(list, true);
        }

        return rows;
    }

    /// <summary>Plan 47 CB-46 (#2222): a row deleted while its Enter in doubt is held back opens
    /// nothing and says nothing when the wait ends. The Enter acts on the row it was pressed on,
    /// and that row is gone, so it neither runs a missing saved query nor opens a deleted
    /// dashboard. The delete's republish lands the keys on another row of the same list, so the
    /// Enter is not dropped for the keys leaving it. Base files are left out: their list reads the
    /// vault's index, which drops a file only once the scanner sees it go.</summary>
    [Theory]
    [MemberData(nameof(RegistryListsRawAndUnderNvda))]
    public void AQueriesLeafRowDeletedDuringTheWaitOpensNothing(string list, bool underNvda) => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, Func<WorkspaceTabViewModel, bool> opensTarget) = ShowTheQueriesList(host, list);
        using var keys = new TimedKeys(host.Shell);
        _ = AnEnterInDoubtComesToTheRow(host, keys, box, target, underNvda);
        Assert.True(
            keys.HeldOneBack && !OpenTabs(host.Workspace).Any(opensTarget),
            $"premise: the Enter in doubt on a row of {list} was not held back (open: {Tabs(OpenTabs(host.Workspace))})");

        if (target is SavedQuerySummary query)
        {
            host.Workspace.DeleteSavedQuery(query.Id);
        }
        else
        {
            host.Workspace.DeleteDashboard(Assert.IsType<DashboardSummary>(target).Id);
        }

        host.Settle();
        Assert.True(
            box.IsKeyboardFocusWithin,
            $"premise: the delete took the keys out of {list}, to {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}");
        int heard = host.Announced.Count;

        keys.NoOtherEnterCame();
        host.Settle();

        WorkspaceTabViewModel[] opened = OpenTabs(host.Workspace);
        Assert.True(
            !opened.Any(opensTarget),
            $"the Enter held back on a row of {list} deleted during the wait left {Tabs(opened)} open, not nothing");
        Assert.True(
            host.Announced.Count == heard,
            $"the Enter held back on a row of {list} deleted during the wait said {string.Join(", ", host.Announced.Skip(heard))}");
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

    /// <summary>#1955 (comment 7753102934): the Applications key on a row of each Queries list
    /// opens a menu of that list's actions: the buttons under the list, in their order and with
    /// their labels. The keys are on one row and the list's selection on another, so the menu is
    /// for the row the keys are on, which it selects, and its first item opens that row's item
    /// once. No menu opened before. Shift+F10 is the same request from the popup service's
    /// key-down arm and needs a real Shift, so the fact drives the Applications key.</summary>
    [Theory]
    [InlineData("Saved queries")]
    [InlineData("Base files")]
    [InlineData("Dashboards")]
    public void TheApplicationsKeyOnAQueriesLeafRowOpensItsListsActions(string list) => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, Func<WorkspaceTabViewModel, bool> opensTarget) = ShowTheQueriesList(host, list);
        (_, _, object other, _) = RowsOf(host.Workspace, host.Shell, list);
        ListBoxItem row = PutTheKeysOn(box, target, other);
        host.Settle();

        PressApplicationsKey(row);
        host.Settle();

        ContextMenu? menu = box.ContextMenu;
        Assert.True(menu is { IsOpen: true }, $"the Applications key on a row of {list} opened no menu");
        ContextMenu shown = menu!;
        string[] headers = MenuHeaders(shown);
        bool forTheRow = ReferenceEquals(target, box.SelectedItem);
        shown.IsOpen = false;
        host.Settle();
        Assert.True(forTheRow, $"the menu on a row of {list} left the selection on {box.SelectedItem}, not on the row the keys are on");
        Assert.Equal(ActionLabels(box), headers);

        ChooseFrom(host, shown, headers[0]);

        WorkspaceTabViewModel[] opened = OpenTabs(host.Workspace);
        Assert.True(
            opened.Count(opensTarget) == 1,
            $"{headers[0]} from the menu on a row of {list} left {Tabs(opened)} open, not that row's item once");
    });

    /// <summary>#1955 (comment 7753102934): Delete… from a row's menu asks about the row the keys
    /// are on, with the list's selection on another row, and deletes nothing when the answer is
    /// No. The menu's items are the buttons' own handlers, which act on the selection, so the
    /// request's selecting the row is what makes the question name it.</summary>
    [Theory]
    [InlineData("Saved queries")]
    [InlineData("Dashboards")]
    public void DeleteFromAQueriesLeafRowsMenuAsksAboutTheRowTheKeysAreOn(string list) => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, _) = ShowTheQueriesList(host, list);
        (_, _, object other, _) = RowsOf(host.Workspace, host.Shell, list);
        ListBoxItem row = PutTheKeysOn(box, target, other);
        var asked = new List<string>();
        host.Shell.BasesDeleteConfirmation = message =>
        {
            asked.Add(message);
            return false;
        };
        host.Settle();

        PressApplicationsKey(row);
        host.Settle();
        ContextMenu? menu = box.ContextMenu;
        Assert.True(menu is { IsOpen: true }, $"the Applications key on a row of {list} opened no menu");
        ChooseFrom(host, menu!, "Delete\u2026");

        string expected = target is SavedQuerySummary query
            ? $"Delete saved query \u201C{query.Name}\u201D?"
            : $"Delete dashboard \u201C{Assert.IsType<DashboardSummary>(target).Name}\u201D?";
        Assert.Equal(expected, Assert.Single(asked));
        Assert.Equal(2, box.Items.Count);
    });

    /// <summary>#1955 (comment 7753102934): Escape in a row's menu closes it, and WPF gives the
    /// keys back to the row the menu was opened on. A desktop that gives the menu no keys
    /// (#1680) measures nothing here.</summary>
    [Theory]
    [InlineData("Saved queries")]
    [InlineData("Base files")]
    [InlineData("Dashboards")]
    public void EscapeInAQueriesLeafRowsMenuGivesTheKeysBackToTheRow(string list) => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, _) = ShowTheQueriesList(host, list);
        (_, _, object other, _) = RowsOf(host.Workspace, host.Shell, list);
        ListBoxItem row = PutTheKeysOn(box, target, other);
        host.Settle();

        ContextMenu menu = OpenTheMenuWithTheKeysInIt(host, box, row, list);
        int closed = 0;
        menu.Closed += (_, _) => closed++;
        PressWhereTheKeysAre(Key.Escape);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => closed > 0, TimeSpan.FromSeconds(5)),
            $"Escape left the menu on a row of {list} open");
        host.Settle();

        Assert.True(
            ReferenceEquals(row, Keyboard.FocusedElement),
            $"after Escape in the menu on a row of {list} the keys were on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, not the row");
    });

    /// <summary>#1955 (comment 7753102934): Delete… chosen by Enter in a row's menu and answered
    /// Yes deletes the row the keys are on, and the republish that removes the row lands the keys
    /// on the list's other row. On main Delete… was reached only from its button, so this route,
    /// with the keys on the row that goes, is new. A desktop that gives the menu no keys (#1680)
    /// measures nothing here.</summary>
    [Theory]
    [InlineData("Saved queries")]
    [InlineData("Dashboards")]
    public void DeleteAnsweredYesFromAQueriesLeafRowsMenuLandsTheKeysOnTheOtherRow(string list) => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, _) = ShowTheQueriesList(host, list);
        (_, _, object other, _) = RowsOf(host.Workspace, host.Shell, list);
        ListBoxItem row = PutTheKeysOn(box, target, other);
        host.Shell.BasesDeleteConfirmation = message => true;
        int republished = 0;
        host.Workspace.BaseQueriesRepublished += () => republished++;
        host.Settle();

        ContextMenu menu = OpenTheMenuWithTheKeysInIt(host, box, row, list);
        MenuItem delete = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Delete\u2026"));
        KeysFirstRecorder.TakeTheMenuKeys(delete);
        PressWhereTheKeysAre(Key.Enter);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => republished > 0, TimeSpan.FromSeconds(10)),
            $"Delete… from the menu on a row of {list} never republished the list");
        host.Settle();

        Assert.False(menu.IsOpen, $"the menu on a row of {list} stayed open after Delete…");
        Assert.Equal(IdOf(other), IdOf(Assert.Single(box.Items.Cast<object>())));
        Assert.True(
            Keyboard.FocusedElement is ListBoxItem { DataContext: { } shownItem } && IdOf(shownItem) == IdOf(other),
            $"after Delete… from the menu on a row of {list} the keys were on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, not the other row");
    });

    /// <summary>#1955 (comment 7753102934): a refresh that takes a row away while its menu is
    /// open closes the menu, as the row's buttons go off, so none of its items acts on nothing.
    /// The keys then land on the list's other row. The saved query is deleted behind the list's
    /// back, as another Slate session would delete it.</summary>
    [Fact]
    public void AMenuWhoseRowARefreshTakesAwayClosesAndTheKeysLandOnTheOtherRow() => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, _) = ShowTheQueriesList(host, "Saved queries");
        (_, _, object other, _) = RowsOf(host.Workspace, host.Shell, "Saved queries");
        ListBoxItem row = PutTheKeysOn(box, target, other);
        // The reader's window is active: an inactive one's Closed lands nothing.
        WindowActivation.Activate(host.Shell);
        host.Settle();

        PressApplicationsKey(row);
        host.Settle();
        ContextMenu? menu = box.ContextMenu;
        Assert.True(menu is { IsOpen: true }, "the Applications key on a saved query's row opened no menu");
        ContextMenu shown = menu!;
        int closed = 0;
        shown.Closed += (_, _) => closed++;
        host.Session.DeleteSavedQuery(Assert.IsType<SavedQuerySummary>(target).Id);
        host.Workspace.RefreshBaseQueries();
        host.Settle();

        bool stayedOpen = shown.IsOpen;
        if (stayedOpen)
        {
            shown.IsOpen = false;
            host.Settle();
        }

        Assert.False(stayedOpen, "the menu on a saved query's row stayed open after a refresh took its row away");
        Assert.True(PumpedDispatcher.PumpUntil(() => closed > 0, TimeSpan.FromSeconds(5)), "the menu never raised Closed");
        host.Settle();
        Assert.True(
            Keyboard.FocusedElement is ListBoxItem { DataContext: { } shownItem } && IdOf(shownItem) == IdOf(other),
            $"after the menu closed the keys were on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, not the other saved query's row");
    });

    /// <summary>#1955 (comment 7753102934): a refresh under an open menu rebuilds its list even
    /// when the menu's row stays, as another saved query's rename does, so the row the keys came
    /// from is no longer in the window and WPF's return on Escape has nowhere to go. The keys land
    /// on the same saved query's new row. A desktop that gives the menu no keys (#1680) measures
    /// nothing here.</summary>
    [Fact]
    public void EscapeInAMenuWhoseListARefreshRebuiltGivesTheKeysToItsRow() => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, _) = ShowTheQueriesList(host, "Saved queries");
        (_, _, object other, _) = RowsOf(host.Workspace, host.Shell, "Saved queries");
        ListBoxItem row = PutTheKeysOn(box, target, other);
        // The reader's window is active: an inactive one's Closed lands nothing.
        WindowActivation.Activate(host.Shell);
        host.Settle();

        ContextMenu menu = OpenTheMenuWithTheKeysInIt(host, box, row, "Saved queries");
        int closed = 0;
        menu.Closed += (_, _) => closed++;
        host.Session.RenameSavedQuery(IdOf(other), "Renamed");
        host.Workspace.RefreshBaseQueries();
        host.Settle();
        bool held = menu.IsOpen && menu.IsKeyboardFocusWithin;
        bool rebuilt = PresentationSource.FromVisual(row) is null;
        if (!held || !rebuilt)
        {
            menu.IsOpen = false;
            host.Settle();
        }

        Assert.True(held, "premise: the menu shut or lost the keys when a refresh renamed another saved query");
        Assert.True(rebuilt, "premise: the refresh kept the row the menu was opened on");

        PressWhereTheKeysAre(Key.Escape);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => closed > 0, TimeSpan.FromSeconds(5)),
            "Escape left the menu open after the refresh");
        host.Settle();

        Assert.True(
            Keyboard.FocusedElement is ListBoxItem { DataContext: { } shownItem } landed
                && ReferenceEquals(box, ItemsControl.ItemsControlFromItemContainer(landed))
                && IdOf(shownItem) == IdOf(target),
            $"after Escape in a menu whose list a refresh rebuilt the keys were on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, not the menu's saved query's row");
    });

    /// <summary>#1955 (comment 7753102934): a refresh that takes a row away shuts its menu, and WPF
    /// raises the menu's Closed only later. The keys can go somewhere else in between, here to
    /// the editor, and the late Closed leaves them there: the reader has gone on.</summary>
    [Fact]
    public void AMenusLateClosedLeavesTheKeysTheEditorTook() => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, _) = ShowTheQueriesList(host, "Saved queries");
        (_, _, object other, _) = RowsOf(host.Workspace, host.Shell, "Saved queries");
        host.Workspace.OpenPath("note0.md");
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Editor), "premise: the editor did not take the keys");
        UIElement editor = Assert.IsAssignableFrom<UIElement>(Keyboard.FocusedElement);
        ListBoxItem row = PutTheKeysOn(box, target, other);
        host.Settle();

        PressApplicationsKey(row);
        host.Settle();
        ContextMenu? menu = box.ContextMenu;
        Assert.True(menu is { IsOpen: true }, "the Applications key on a saved query's row opened no menu");
        ContextMenu shown = menu!;
        int closed = 0;
        shown.Closed += (_, _) => closed++;
        int closedAtTheLanding = -1;
        bool editorTook = false;
        host.Workspace.BaseQueriesRepublished += () =>
        {
            if (closedAtTheLanding < 0)
            {
                closedAtTheLanding = closed;
                editorTook = !shown.IsOpen && editor.Focus();
            }
        };
        host.Session.DeleteSavedQuery(Assert.IsType<SavedQuerySummary>(target).Id);
        host.Workspace.RefreshBaseQueries();
        host.Settle();
        Assert.True(PumpedDispatcher.PumpUntil(() => closed > 0, TimeSpan.FromSeconds(5)), "the menu never raised Closed");
        host.Settle();

        Assert.True(
            editorTook && closedAtTheLanding == 0,
            $"premise: the editor did not take the keys between the menu's shutting and its Closed (took {editorTook}, Closed {closedAtTheLanding} times before)");
        Assert.True(
            ReferenceEquals(editor, Keyboard.FocusedElement),
            $"the menu's late Closed moved the keys from the editor to {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}");
    });

    /// <summary>#1955 (comment 7753102934): going to another program shuts an open menu and
    /// leaves WPF's keys on nothing. The menu's Closed then comes to a window that is not active
    /// and lands nothing: a landing calls SetFocus, which can bring the window back to the front
    /// over the program the reader went to. When the reader comes back, the window's own return
    /// lands the keys on the row the menu was opened on. The leaving and the return are sent as
    /// Windows sends them (<see cref="WindowActivation.GoAway"/>,
    /// <see cref="WindowActivation.ComeBack"/>).</summary>
    [Fact]
    public void AMenuShutByGoingToAnotherProgramLandsNothingUntilTheWindowComesBack() => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, _) = ShowTheQueriesList(host, "Saved queries");
        (_, _, object other, _) = RowsOf(host.Workspace, host.Shell, "Saved queries");
        ListBoxItem row = PutTheKeysOn(box, target, other);
        WindowActivation.Activate(host.Shell);
        host.Settle();

        PressApplicationsKey(row);
        host.Settle();
        ContextMenu? menu = box.ContextMenu;
        Assert.True(menu is { IsOpen: true }, "the Applications key on a saved query's row opened no menu");
        ContextMenu shown = menu!;
        int closed = 0;
        shown.Closed += (_, _) => closed++;
        WindowActivation.GoAway(host.Shell);
        // The other program takes the keys from the menu's own window too, and the menu shuts.
        Keyboard.ClearFocus();
        shown.IsOpen = false;
        Assert.True(
            !host.Shell.IsActive && Keyboard.FocusedElement is null && closed == 0,
            $"premise: away, the window is active {host.Shell.IsActive}, the keys are on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, and Closed came {closed} times");
        Assert.True(PumpedDispatcher.PumpUntil(() => closed > 0, TimeSpan.FromSeconds(5)), "the menu never raised Closed");
        host.Settle();

        Assert.True(
            Keyboard.FocusedElement is null,
            $"the menu's Closed in a window that is not active landed the keys on {Keyboard.FocusedElement?.GetType().Name}");
        Assert.False(host.Shell.IsActive, "the menu's Closed brought the window back to the front");

        WindowActivation.ComeBack(host.Shell);
        host.Settle();

        Assert.True(
            ReferenceEquals(row, Keyboard.FocusedElement),
            $"after the window came back the keys were on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, not the row the menu was opened on");
    });

    /// <summary>#1955 (comment 7753102934): a right-click on a base file's row opens the list's
    /// menu for that row, with the selection on another row before it, and the menu's Open opens
    /// the clicked row's base. A right-click moves no selection in WPF, so the request selects
    /// the row (PanelRowTargeting).</summary>
    [Fact]
    public void ARightClickOnABaseFileRowOpensTheMenuForThatRow() => RunSta(() =>
    {
        using ShownShell host = QueriesLeafHost();
        (ListBox box, object target, Func<WorkspaceTabViewModel, bool> opensTarget) = ShowTheQueriesList(host, "Base files");
        (_, _, object other, _) = RowsOf(host.Workspace, host.Shell, "Base files");
        box.SelectedItem = other;
        box.UpdateLayout();
        var row = Assert.IsType<ListBoxItem>(box.ItemContainerGenerator.ContainerFromItem(target));

        _ = RightClick(row, new Point(4, 4));
        host.Settle();

        ContextMenu? menu = box.ContextMenu;
        Assert.True(menu is { IsOpen: true }, "a right-click on a base file's row opened no menu");
        bool forTheRow = ReferenceEquals(target, box.SelectedItem);
        ChooseFrom(host, menu!, "Open");
        Assert.True(forTheRow, $"the right-click's menu left the selection on {box.SelectedItem}, not on the clicked row");

        WorkspaceTabViewModel[] opened = OpenTabs(host.Workspace);
        Assert.True(
            opened.Count(opensTarget) == 1,
            $"Open from the right-click's menu left {Tabs(opened)} open, not the clicked row's base once");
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

    /// <summary>The shown shell over the fixture's notes and two base files, with the
    /// workspace's interaction work run inline.</summary>
    private static ShownShell QueriesLeafHost() => new(
        startInteractionBackgroundWork: false,
        ("note0.md", "# Note\n"),
        ("Notes.base", TableBase),
        ("Other.base", TableBase));

    /// <summary>The shell activated, on the Queries leaf with its three lists read, and
    /// <paramref name="list"/> showing its rows; the row a fact presses Enter on, and whether a
    /// tab shows its item. Nothing shows it yet.</summary>
    private static (ListBox Box, object Target, Func<WorkspaceTabViewModel, bool> OpensTarget) ShowTheQueriesList(
        ShownShell host, string list)
    {
        SeedTheQueriesLists(host.Session);
        _ = host.Shell.Activate();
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
        Assert.True(!OpenTabs(host.Workspace).Any(opensTarget), $"premise: {Tabs(OpenTabs(host.Workspace))} was open before Enter");
        return (box, target, opensTarget);
    }

    /// <summary>A press made in a field, then the keys on <paramref name="target"/>'s row, and an
    /// Enter there that may be that press's first repeat (HeldEnterRule). The field is the rename
    /// box under the saved queries, whose Enter does nothing with no rename open. Raw: the press,
    /// the keyboard's first repeat in the field, Shift going down on the row with Enter still
    /// held, and the keyboard's next repeat there. Under NVDA: the press as a pair, as NVDA sends
    /// it in a field, and a pair on the row 400 ms later, after the shortest wait for a first
    /// repeat and short of where NVDA's first repeat falls (480 to 540 ms).</summary>
    private static ListBoxItem AnEnterInDoubtComesToTheRow(
        ShownShell host, TimedKeys keys, ListBox box, object target, bool underNvda)
    {
        host.Shell.QueriesRenameRow.Visibility = Visibility.Visible;
        host.Settle();
        TextBox field = host.Shell.QueriesRenameBox;
        Assert.True(
            field.Focus() && field.IsKeyboardFocused,
            $"keyboard premise: the rename box refused the keys (they are on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"})");
        if (underNvda)
        {
            keys.Pair(0);
        }
        else
        {
            keys.Down(0);
            keys.RawRepeats(500, 1);
        }

        ListBoxItem row = PutTheKeysOn(box, target, target);
        host.Settle();
        if (underNvda)
        {
            keys.Pair(400);
        }
        else
        {
            keys.Down(520, Key.LeftShift);
            keys.Down(533, raw: true);
        }

        host.Settle();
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

    /// <summary>The Applications key through WPF's own route, as NoteHeaderTests drives it: a
    /// key-up handed to the input manager, where the popup service raises ContextMenuOpening on
    /// the focused element with the keyboard's -1, -1 and opens the menu its route found.</summary>
    private static void PressApplicationsKey(Visual within) =>
        InputManager.Current.ProcessInput(new KeyEventArgs(
            Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(within) ?? throw new InvalidOperationException("the element is not in a window."),
            0,
            Key.Apps)
        {
            RoutedEvent = Keyboard.KeyUpEvent,
        });

    /// <summary>WPF's own right-click request, as NoteHeaderTests drives it: the popup service
    /// raises ContextMenuOpening on <paramref name="element"/> at the pointer's place, then opens
    /// the menu its route found unless something handled the request.</summary>
    private static bool RightClick(IInputElement element, Point at)
    {
        System.Reflection.PropertyInfo service = typeof(FrameworkElement).GetProperty(
            "PopupControlService",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            ?? throw new InvalidOperationException("WPF's popup service is not where this fact reaches for it.");
        object popups = service.GetValue(null)
            ?? throw new InvalidOperationException("WPF's popup service is not running.");
        System.Reflection.MethodInfo raise = popups.GetType().GetMethod(
            "RaiseContextMenuOpeningEvent",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
            [typeof(IInputElement), typeof(double), typeof(double), typeof(bool)])
            ?? throw new InvalidOperationException("WPF's popup service has no pointer request door to drive.");
        return (bool)raise.Invoke(popups, [element, at.X, at.Y, true])!;
    }

    /// <summary>Chooses <paramref name="header"/> from <paramref name="menu"/>, closed first, as
    /// CanvasContextMenuTests chooses a menu's row.</summary>
    private static void ChooseFrom(ShownShell host, ContextMenu menu, string header)
    {
        MenuItem item = menu.Items.OfType<MenuItem>().Single(row => Equals(row.Header, header));
        menu.IsOpen = false;
        host.Settle();
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        host.Settle();
    }

    /// <summary>The Applications key on <paramref name="row"/>, and the list's menu open with the
    /// keys in it. A desktop that gives the menu no keys (#1680) ends the fact as measuring
    /// nothing, once the menu is closed.</summary>
    private static ContextMenu OpenTheMenuWithTheKeysInIt(ShownShell host, ListBox box, ListBoxItem row, string list)
    {
        PressApplicationsKey(row);
        host.Settle();
        ContextMenu? menu = box.ContextMenu;
        Assert.True(menu is { IsOpen: true }, $"the Applications key on a row of {list} opened no menu");
        ContextMenu shown = menu!;
        if (!shown.IsKeyboardFocusWithin)
        {
            string holder = Keyboard.FocusedElement?.GetType().Name ?? "nothing";
            shown.IsOpen = false;
            host.Settle();
            _ = KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu($"the keys stayed on {holder}");
        }

        return shown;
    }

    /// <summary>A key through WPF's input pipeline, down and up, to the element holding the
    /// keys, from that element's own window: a menu's popup is a window of its own.</summary>
    private static void PressWhereTheKeysAre(Key key)
    {
        Visual at = Keyboard.FocusedElement as Visual
            ?? throw new InvalidOperationException("no visual holds the keys.");
        PresentationSource source = PresentationSource.FromVisual(at)
            ?? throw new InvalidOperationException("the element holding the keys is not in a window.");
        foreach (RoutedEvent direction in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
        {
            InputManager.Current.ProcessInput(
                new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
                {
                    RoutedEvent = direction,
                });
        }
    }

    /// <summary>A row's identity in the Queries leaf: a saved query's or a dashboard's id, a
    /// base file's path.</summary>
    private static string IdOf(object row) => row switch
    {
        SavedQuerySummary query => query.Id,
        DashboardSummary dashboard => dashboard.Id,
        BaseFileSummary file => file.Path,
        _ => throw new InvalidOperationException($"not a Queries row: {row}"),
    };

    private static string[] MenuHeaders(ContextMenu menu) =>
        [.. menu.Items.OfType<MenuItem>().Select(item => Assert.IsType<string>(item.Header))];

    /// <summary>The labels of the buttons under <paramref name="box"/>: the row of actions
    /// that follows it in the leaf's column.</summary>
    private static string[] ActionLabels(ListBox box)
    {
        Panel column = Assert.IsAssignableFrom<Panel>(box.Parent);
        WrapPanel actions = Assert.IsType<WrapPanel>(column.Children[column.Children.IndexOf(box) + 1]);
        return [.. actions.Children.OfType<Button>().Select(button => Assert.IsType<string>(button.Content))];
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
