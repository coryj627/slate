// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace SlateWindows.AccessibilityTests;

public sealed partial class ShellAccessibilityTests
{
    /// <summary>W7-7 PR 4 (#1247, contract R-5; NVDA pass F4): arrow keys
    /// on a region's stop stay in the region. The empty editor stop keeps
    /// focus under every arrow (all four walked into a top-level menu),
    /// while the menu bar, closed to them, still wraps its own; Ctrl+R
    /// lands on the review's filter, not the bare rail, and Down there
    /// checks the next filter the way a Windows radio group does; Shift+F6
    /// into a Citations list with rows lands on a row; F6 to a rail that has
    /// lost its selection lands on a row; Ctrl+Alt+Right at the edge keeps
    /// the rail's row though the leaf has stops; and an empty Citations
    /// list's stop is its notice.</summary>
    [Fact]
    public void RegionStops_ArrowsStayInRegion()
    {
        string root = Path.Combine(Path.GetTempPath(), "slate-region-stops-" + Guid.NewGuid().ToString("N"));
        string vault = Path.Combine(root, "Vault");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(vault);
        // Open tasks due on two consecutive UTC days and one undated, so All
        // and Due today differ, and the review's day holds one task even when
        // the run crosses 00:00 UTC between this write and the filter. The
        // review's windows are UTC days (TasksReviewViewModel.ToTaskFilter).
        DateTime written = DateTime.UtcNow;
        File.WriteAllText(Path.Combine(vault, "tasks.md"), RegionStopsTasks(written));
        // The W4-5 journey's citation fixture: a style is required for
        // rows to render at all.
        File.WriteAllText(
            Path.Combine(vault, "library.bib"),
            "@article{knuth1984,\n  title = {Literate Programming},\n"
                + "  author = {Knuth, Donald E.},\n  year = {1984},\n"
                + "  journal = {The Computer Journal}\n}\n");
        File.WriteAllText(
            Path.Combine(vault, "cited.md"),
            "# Cited\n\nA citation [@knuth1984] and a ghost [@ghostkey].\n");
        CopyCitationStyleFixture(Path.Combine(vault, "ieee.csl"));
        File.WriteAllText(
            Path.Combine(vault, "slate.json"),
            "{\"citations\":{\"bibliography\":\"library.bib\",\"cite_style\":\"ieee\"}}");

        Process? process = null;
        try
        {
            process = StartRegionStopsApp(vault, logs, "region-stops");
            if (!HasInteractiveDesktop(process, "region-stops")) { return; }
            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(process, automation, Path.Combine(logs, "slate-windows.log"), TimeSpan.FromSeconds(30));
            window.SetForeground();
            AutomationElement rail = WaitForElement(window, "RightPaneLeaves", TimeSpan.FromSeconds(30));

            // 1. Zero tabs: the empty editor stop. Every arrow walked into a
            //    top-level menu (Down/Up Canvas, Left Graph, Right File).
            AutomationElement tree = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(10));
            ReassertForegroundForAChord(window);
            tree.Focus();
            // The tree hands the keys to its first row, unselected (W7-7
            // OD-11b): the Files region.
            AssertFilesTreeRegionFocused(window, automation, tree, "The Files tree did not take focus.");
            PressKey(VirtualKeyShort.F6);
            AutomationElement contentPane = WaitForElement(window, "ContentPane", TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(contentPane, "F6 from Files with no tab did not land on the empty editor pane.");
            foreach (VirtualKeyShort arrow in new[] { VirtualKeyShort.DOWN, VirtualKeyShort.UP, VirtualKeyShort.LEFT, VirtualKeyShort.RIGHT })
            {
                AssertAKeyKeepsFocusById(
                    automation, contentPane, () => PressKey(arrow), $"{arrow} on the empty editor stop moved focus off it");
            }

            //    The bar closed to arrows still wraps its OWN: Left on File
            //    reaches the last menu, Right there comes back to File.
            AutomationElement statusBar = WaitForElement(window, "StatusBar", TimeSpan.FromSeconds(10));
            ReassertForegroundForAChord(window);
            statusBar.Focus();
            AssertEventuallyFocused(statusBar, "The status bar did not take focus.");
            PressKey(VirtualKeyShort.F6);
            // DS-13 (#1814): the bar holds the logo alone, so there is no row of headers
            // for Left and Right to wrap through; the menus are the logo's rows.
            AutomationElement logo = WaitForElement(window, "AppMenu", TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(logo, "F6 from the status bar did not land on the menu bar.");
            PressKey(VirtualKeyShort.ESCAPE);
            AssertEventuallyFocused(statusBar, "Escape from the menu bar did not return to the status bar.");

            //    With no file open, the Citations leaf's stop is its "Select a
            //    file" notice, which reads the reason; the bare empty list
            //    said only "Citations, list" (spec §5.2.2).
            SelectRailLeaf(window, automation, "Citations");
            AutomationElement noFile = WaitForElement(window, "PanelCitationsNoFile", TimeSpan.FromSeconds(15));
            ReassertForegroundForAChord(window);
            statusBar.Focus();
            AssertEventuallyFocused(statusBar, "The status bar did not take focus.");
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F6);
            AssertLandedOnRail(window, automation, "Citations", "Shift+F6 from the status bar did not land on the rail's row.");
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F6);
            AssertEventuallyFocused(noFile, "Shift+F6 into the Citations leaf with no file open did not land on its notice.");
            AutomationElement focusedNotice = automation.FocusedElement();
            Assert.Equal("PanelCitationsNoFile", focusedNotice.Properties.AutomationId.ValueOrDefault);
            Assert.Equal("Select a file to see its citations.", focusedNotice.Properties.Name.ValueOrDefault);

            // 2. Ctrl+R lands on the review's filter, not on the bare rail;
            //    Down checks Due today (a Windows radio group), the review
            //    re-filters; Tab leaves the group (one Tab stop) and
            //    Shift+Tab returns to the checked filter; F6 moves on to the
            //    rail's row.
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_R);
            AutomationElement all = WaitForElement(window, "PanelReviewFilterAll", TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(all, "Ctrl+R did not land on the review's All filter.");
            Assert.True(IsChosen(all), "the All filter must start checked");
            PressKey(VirtualKeyShort.DOWN);
            AutomationElement dueToday = WaitForElement(window, "PanelReviewFilterDueToday", TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(dueToday, "Down from the All filter did not move to Due today.");
            AssertChosen(dueToday, all, "Down on the review's filters moved focus without checking the radio it reached.");
            AutomationElement reviewList = WaitForElement(window, "PanelReviewList", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => dueToday.Properties.Name.ValueOrDefault == "Due today, 1 task"
                        && ListItemNames(automation, reviewList) is [var only]
                        && IsTheDueTodayRow(only, written, DateTime.UtcNow),
                    TimeSpan.FromSeconds(10)),
                $"the review did not re-filter to Due today: the chip reads '{dueToday.Properties.Name.ValueOrDefault}', "
                + $"the rows are [{string.Join(" | ", ListItemNames(automation, reviewList))}]");
            string[] filterIds = ["PanelReviewFilterAll", "PanelReviewFilterDueToday", "PanelReviewFilterOverdue", "PanelReviewFilterThisWeek"];
            AutomationElement inspector = WaitForElement(window, "InspectorPane", TimeSpan.FromSeconds(10));
            PressKey(VirtualKeyShort.TAB);
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return automation.FocusedElement() is { } focused
                                && !filterIds.Contains(focused.Properties.AutomationId.ValueOrDefault)
                                && IsDescendantOf(focused, inspector);
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                $"Tab from the checked filter did not leave the group; focus is on {DescribeFocusedElement(automation)}");
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
            AssertEventuallyFocused(dueToday, "Shift+Tab did not return to the checked filter.");
            PressKey(VirtualKeyShort.F6);
            AssertLandedOnRail(window, automation, "Tasks Review", "F6 from the review's filter did not land on the rail's row.");

            //    Codex PR 4 round 7 finding 5: a genuine CLICK on a filter
            //    from outside the group gives the keys to the clicked filter
            //    directly — never first to the checked one (the old choice
            //    focused, and spoken, before the new) — and the click's route
            //    says "Filter set" once.
            AutomationElement overdue = WaitForElement(window, "PanelReviewFilterOverdue", TimeSpan.FromSeconds(10));
            ClickFilterFromOutsideTheGroup(automation, window, process, overdue, "Overdue", ["PanelReviewFilterDueToday"]);

            // 3. Shift+F6 into a Citations list with rows lands on a row.
            AutomationElement cited = WaitForTreeItemStartingWith(tree, automation, "cited.md");
            cited.Patterns.SelectionItem.Pattern.Select();
            _ = WaitForEditor(window, automation, "cited.md editor", TimeSpan.FromSeconds(10));
            SelectRailLeaf(window, automation, "Citations");
            AutomationElement citations = WaitForElement(window, "PanelCitationsList", TimeSpan.FromSeconds(15));
            Assert.True(
                SpinWait.SpinUntil(() => ListItemNames(automation, citations).Length >= 2, TimeSpan.FromSeconds(20)),
                "the citations leaf never rendered its two rows");
            ReassertForegroundForAChord(window);
            statusBar.Focus();
            AssertEventuallyFocused(statusBar, "The status bar did not take focus.");
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F6);
            AssertLandedOnRail(window, automation, "Citations", "Shift+F6 from the status bar did not land on the rail's row.");
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F6);
            AssertFocusedListItem(automation, citations, null, "Shift+F6 from the rail did not land on a Citations row.");

            // 4. F6 to a strip with no selection never lands on the bare list.
            //    DS-16: Citations lives in More panels, so the strip has
            //    nothing selected, and F6 from its row lands on More panels.
            Assert.True(
                rail.Patterns.Selection.Pattern.Selection.ValueOrDefault is { Length: 0 },
                "the strip kept a selection with Citations open from More panels");
            PressKey(VirtualKeyShort.F6);
            AssertLandedOnRail(window, automation, "Citations", "F6 to a strip with no selection did not land on More panels.");

            //    And a strip leaf's row deselected through UIA: the keys go to
            //    the status bar before the press, since deselecting moves them
            //    onto the rail. The strip's SelectedItem keeps naming the shown
            //    leaf (its TwoWay binding re-reads StripLeaf, which never takes
            //    null), so Shift+F6 lands on that leaf's row.
            SelectRailLeaf(window, automation, "Backlinks");
            AutomationElement selectedLeaf = rail
                .FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.ListItem))
                .Single(item => IsChosen(item));
            selectedLeaf.Patterns.SelectionItem.Pattern.RemoveFromSelection();
            ReassertForegroundForAChord(window);
            statusBar.Focus();
            AssertEventuallyFocused(statusBar, "The status bar did not take focus back.");
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F6);
            AssertLandedOnRail(window, automation, "Backlinks", "Shift+F6 to a deselected strip did not land on the shown leaf's row.");

            // 5. Ctrl+Alt+Right at the editor's edge keeps its landing, the
            //    rail (W7-6 §6) — on the shown leaf's row, never the bare
            //    rail — even with a leaf that has stops of its own: a leaf
            //    REVEAL (Ctrl+R) goes into the leaf, a direction does not.
            SelectRailLeaf(window, automation, "Tasks Review");
            _ = WaitForElement(window, "PanelReviewFilterAll", TimeSpan.FromSeconds(10));
            AutomationElement editor = WaitForEditor(window, automation, "cited.md editor", TimeSpan.FromSeconds(10));
            ReassertForegroundForAChord(window);
            editor.Focus();
            AssertEventuallyFocused(editor, "The cited.md editor did not take focus.");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.RIGHT);
            AssertLandedOnRail(window, automation, "Tasks Review", "Ctrl+Alt+Right at the edge did not land on the rail's row.");

            // 6. An EMPTY Citations list's stop is its notice (spec §5.2.2):
            //    Shift+F6 into the leaf of a note with no citations lands on
            //    "This note has no citations.", which reads the reason; the
            //    bare empty list said only "Citations, list".
            AutomationElement tasksNote = WaitForTreeItemStartingWith(tree, automation, "tasks.md");
            tasksNote.Patterns.SelectionItem.Pattern.Select();
            _ = WaitForEditor(window, automation, "tasks.md editor", TimeSpan.FromSeconds(10));
            SelectRailLeaf(window, automation, "Citations");
            AutomationElement empty = WaitForElement(window, "PanelCitationsEmpty", TimeSpan.FromSeconds(15));
            Assert.Equal("This note has no citations.", empty.Properties.Name.ValueOrDefault);
            ReassertForegroundForAChord(window);
            statusBar.Focus();
            AssertEventuallyFocused(statusBar, "The status bar did not take focus.");
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F6);
            AssertLandedOnRail(window, automation, "Citations", "Shift+F6 from the status bar did not land on the rail's row.");
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F6);
            AssertEventuallyFocused(empty, "Shift+F6 into an empty Citations leaf did not land on its notice.");

            AssertAxeClean(process, "region-stops");
        }
        catch (Exception)
        {
            PreserveEvidence(nameof(RegionStops_ArrowsStayInRegion), logs);
            throw;
        }
        finally
        {
            try { process?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>R-5 in a view (codex round 1 on W7-7 PR 4): Escape from a
    /// list-mode base's quick filter clears it and returns the keys to the
    /// content — a ROW of the list, never the bare list, from which an
    /// arrow walked into the menu bar.</summary>
    [Fact]
    public void RegionStops_BasesListEscapeLandsOnARow()
    {
        string root = Path.Combine(Path.GetTempPath(), "slate-region-bases-" + Guid.NewGuid().ToString("N"));
        string vault = Path.Combine(root, "Vault");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(vault);
        File.WriteAllText(Path.Combine(vault, "alpha.md"), "---\nstatus: todo\n---\n\n# Alpha\n\nBody.\n");
        File.WriteAllText(Path.Combine(vault, "beta.md"), "---\nstatus: done\n---\n\n# Beta\n\nBody.\n");
        // A LIST view: the base opens in the list renderer.
        File.WriteAllText(
            Path.Combine(vault, "Listed.base"),
            "filters: 'file.ext == \"md\"'\n"
                + "views:\n"
                + "  - type: list\n"
                + "    name: Main\n"
                + "    order:\n"
                + "      - file.name\n"
                + "      - note.status\n");

        Process? process = null;
        try
        {
            process = StartRegionStopsApp(vault, logs, "region-bases");
            if (!HasInteractiveDesktop(process, "region-bases")) { return; }
            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(process, automation, Path.Combine(logs, "slate-windows.log"), TimeSpan.FromSeconds(30));
            window.SetForeground();
            AutomationElement tree = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(30));
            WaitForTreeItemStartingWith(tree, automation, "Listed").Patterns.SelectionItem.Pattern.Select();
            AutomationElement list = WaitForElement(window, "BaseTabList", TimeSpan.FromSeconds(15));
            Assert.True(
                SpinWait.SpinUntil(() => ListItemNames(automation, list).Length >= 2, TimeSpan.FromSeconds(15)),
                "the list-mode base never showed its two rows");
            // R-4 (#1246; codex PR 3 round 8): the runtime item-name census at
            // this journey's representative state, before its keys move.
            AssertItemNamesAreSpeakable(process, "region-bases");

            // The field is always in the header (Ctrl+F is the GRID's chord;
            // a list reader Tabs to it or uses Base > Quick Filter).
            AutomationElement quickFilter = WaitForElement(window, "BaseQuickFilter", TimeSpan.FromSeconds(10));
            ReassertForegroundForAChord(window);
            quickFilter.Focus();
            AssertEventuallyFocused(quickFilter, "The quick filter did not take focus.");
            Keyboard.Type("alpha");
            AutomationElement countReadout = WaitForElement(window, "BaseCountReadout", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(() => countReadout.Name.Contains("1 of", StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
                $"the filtered count never arrived; readout: {countReadout.Name}");

            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(() => !countReadout.Name.Contains("1 of", StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
                "Escape did not clear the quick filter");
            AssertFocusedListItem(automation, list, null, "Escape from the quick filter did not land on a row of the list.");

            // Codex PR 4 round 7 finding 4: the landing selects nothing, and
            // Enter opens the row it landed on — the first, Alpha.
            string landed = automation.FocusedElement().Properties.Name.ValueOrDefault ?? string.Empty;
            Assert.Contains("alpha", landed, StringComparison.OrdinalIgnoreCase);
            PressKey(VirtualKeyShort.ENTER);
            _ = WaitForEditor(window, automation, "alpha.md editor", TimeSpan.FromSeconds(10));
        }
        finally
        {
            try { process?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>A genuine click on <paramref name="choice"/>, a radio of a
    /// Windows radio group, with the keys outside the group: the UIA focus
    /// events Slate raises go to the clicked radio and never to
    /// <paramref name="neverFocused"/> (the choice checked before), the radio
    /// is chosen, and the click's route speaks "Filter set" once (codex PR 4
    /// round 7 finding 5).</summary>
    private static void ClickFilterFromOutsideTheGroup(
        UIA3Automation automation, Window window, Process process, AutomationElement choice, string filterName, string[] neverFocused)
    {
        var focused = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var heard = new System.Collections.Concurrent.ConcurrentQueue<string>();
        int slate = process.Id;
        string choiceId = choice.Properties.AutomationId.ValueOrDefault ?? string.Empty;
        string filterSet = uniffi.slate_uniffi.SlateUniffiMethods.A11yRender(
            new uniffi.slate_uniffi.A11yEvent.TasksFilterSet(filterName)).Text;
        var recorder = automation.RegisterFocusChangedEvent(element =>
        {
            try
            {
                if (element.Properties.ProcessId.ValueOrDefault == slate)
                {
                    focused.Enqueue(element.Properties.AutomationId.ValueOrDefault ?? string.Empty);
                }
            }
            catch (Exception exception) when (IsTransientUiaFault(exception))
            {
            }
        });
        try
        {
            using var listener = new DesktopNotificationListener(automation, (processId, _, _, _, displayString, _) =>
            {
                if (processId == slate)
                {
                    heard.Enqueue(displayString);
                }
            });
            ReassertForegroundForAChord(window);
            // Registration settles; nothing before the click is the click's.
            Thread.Sleep(TimeSpan.FromMilliseconds(500));
            focused.Clear();
            heard.Clear();

            System.Drawing.Rectangle bounds = choice.BoundingRectangle;
            Mouse.Click(new System.Drawing.Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2)));

            AssertEventuallyFocused(choice, $"a click on the {filterName} filter did not give it the keys");
            Assert.True(SpinWait.SpinUntil(() => IsChosen(choice), TimeSpan.FromSeconds(10)), $"the click did not choose {filterName}");
            // The click's own focus event and line arrive: the wait for
            // what must come. A miss fails below, where what was seen is
            // named.
            _ = SpinWait.SpinUntil(
                () => focused.LastOrDefault() == choiceId && heard.Contains(filterSet), TimeSpan.FromSeconds(10));
            // Then the window in which a further focus event or line, which
            // must not come, would arrive.
            Thread.Sleep(TimeSpan.FromMilliseconds(1500));
        }
        finally
        {
            automation.UnregisterFocusChangedEvent(recorder);
        }

        string[] order = [.. focused];
        Assert.True(
            order.Length > 0 && order[^1] == choiceId && !order.Any(neverFocused.Contains),
            $"the click's UIA focus events went [{string.Join(", ", order)}], not straight to {choiceId}");
        Assert.Equal([filterSet], heard.ToArray());
    }

    /// <summary>R-5's radio half on the canvas (codex design review of
    /// the W7-7 spec): Right on the checked Outline choice moves to Table,
    /// checks it, and the projection really switches — the reported failure
    /// was focus moving while the active projection did not. F6 then leaves
    /// the editor region for the right pane's first stop, as the ring
    /// says.</summary>
    [Fact]
    public void RegionStops_CanvasSwitcherArrowChecksAndShowsTheProjection()
    {
        string root = Path.Combine(Path.GetTempPath(), "slate-region-canvas-" + Guid.NewGuid().ToString("N"));
        string vault = Path.Combine(root, "Vault");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(vault);
        CopyCanvasFixture("sample.canvas", Path.Combine(vault, "sample.canvas"));
        // The review's filter is the right pane's first stop — the ring's
        // next region after the editor.
        File.WriteAllText(Path.Combine(vault, "tasks.md"), "# Tasks\n\n- [ ] one open task\n");

        Process? process = null;
        try
        {
            process = StartRegionStopsApp(vault, logs, "region-canvas");
            if (!HasInteractiveDesktop(process, "region-canvas")) { return; }
            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(process, automation, Path.Combine(logs, "slate-windows.log"), TimeSpan.FromSeconds(30));
            window.SetForeground();
            WaitForVaultOpen(window);
            SelectRailLeaf(window, automation, "Tasks Review");
            _ = WaitForElement(window, "PanelReviewFilterAll", TimeSpan.FromSeconds(10));

            OpenCanvasFromTree(window, automation, "sample");
            _ = WaitForElement(window, "CanvasOutlineTree", TimeSpan.FromSeconds(20));
            // R-4 (#1246; codex PR 3 round 8): the runtime item-name census at
            // this journey's representative state, before its keys move.
            AssertItemNamesAreSpeakable(process, "region-canvas");
            AutomationElement outline = WaitForElement(window, "CanvasShowOutline", TimeSpan.FromSeconds(10));
            AutomationElement table = WaitForElement(window, "CanvasShowTable", TimeSpan.FromSeconds(10));
            Assert.True(IsChosen(outline), "the Outline projection must start checked");
            ReassertForegroundForAChord(window);
            outline.Focus();
            AssertEventuallyFocused(outline, "The Outline choice did not take focus.");

            PressKey(VirtualKeyShort.RIGHT);
            // (a) The arrow's destination is the checked choice.
            AssertEventuallyFocused(table, "Right on Outline did not move to Table.");
            AssertChosen(table, outline, "Right on the canvas switcher moved focus to Table without checking it.");
            // (b) The projection itself switched: the grid is in the tree
            // and the outline has left it (contract B11).
            _ = WaitForElement(window, "CanvasTableGrid", TimeSpan.FromSeconds(20));
            AssertElementDisappears(window, automation, "CanvasOutlineTree");
            // (c) The ring from the editor region: the right pane's first
            // stop, the review's checked filter.
            PressKey(VirtualKeyShort.F6);
            AssertEventuallyFocused(
                WaitForElement(window, "PanelReviewFilterAll", TimeSpan.FromSeconds(10)),
                "F6 from the canvas switcher did not land on the right pane's first stop.");
        }
        catch (Exception)
        {
            PreserveEvidence(nameof(RegionStops_CanvasSwitcherArrowChecksAndShowsTheProjection), logs);
            throw;
        }
        finally
        {
            try { process?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>R-5's radio half on the graph: Right on the checked Table
    /// choice checks Diagram and the diagram replaces the table. The arrow
    /// leaves the keys on the switcher (W7-7 OD-11d: the next arrow moves on
    /// through the group; Term M4's hand-off to the renderer is a click's,
    /// Space's or a command's). F6 then leaves the editor region for the
    /// right pane's first stop, as the ring says.</summary>
    [Fact]
    public void RegionStops_GraphSwitcherArrowChecksAndShowsTheView()
    {
        string root = Path.Combine(Path.GetTempPath(), "slate-region-graph-" + Guid.NewGuid().ToString("N"));
        string vault = Path.Combine(root, "Vault");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(vault);
        File.WriteAllText(Path.Combine(vault, "Alpha.md"), "# Alpha\n\nLinks to [[Beta]].\n");
        File.WriteAllText(Path.Combine(vault, "Beta.md"), "# Beta\n\nLinks to [[Alpha]].\n");
        File.WriteAllText(Path.Combine(vault, "tasks.md"), "# Tasks\n\n- [ ] one open task\n");

        Process? process = null;
        try
        {
            process = StartRegionStopsApp(vault, logs, "region-graph");
            if (!HasInteractiveDesktop(process, "region-graph")) { return; }
            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(process, automation, Path.Combine(logs, "slate-windows.log"), TimeSpan.FromSeconds(30));
            window.SetForeground();
            WaitForVaultOpen(window);
            SelectRailLeaf(window, automation, "Tasks Review");
            _ = WaitForElement(window, "PanelReviewFilterAll", TimeSpan.FromSeconds(10));

            RunPaletteCommand(window, automation, "Open Graph");
            _ = WaitForElement(window, "GraphTableGrid", TimeSpan.FromSeconds(20));
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphTableGrid"), TimeSpan.FromSeconds(10)),
                $"the open did not land focus in the grid; focus is {DescribeFocusedElement(automation)}");
            // R-4 (#1246; codex PR 3 round 8): the runtime item-name census at
            // this journey's representative state, before its keys move.
            AssertItemNamesAreSpeakable(process, "region-graph");
            AutomationElement tableChoice = WaitForElement(window, "GraphMode.table", TimeSpan.FromSeconds(10));
            AutomationElement diagramChoice = WaitForElement(window, "GraphMode.diagram", TimeSpan.FromSeconds(10));
            Assert.True(IsChosen(tableChoice), "the Table view must start checked");
            ReassertForegroundForAChord(window);
            tableChoice.Focus();
            AssertEventuallyFocused(tableChoice, "The Table choice did not take focus.");

            PressKey(VirtualKeyShort.RIGHT);
            // (a) The arrow's destination is the checked choice.
            AssertChosen(diagramChoice, tableChoice, "Right on the graph switcher moved focus to Diagram without checking it.");
            // (b) The view itself switched: the diagram replaces the table,
            // and the arrow's keys stay on the switcher's Diagram choice.
            _ = WaitForElement(window, "GraphDiagram", TimeSpan.FromSeconds(20));
            AssertElementDisappears(window, automation, "GraphTableGrid");
            AssertEventuallyFocused(diagramChoice, "The arrow's switch took the keys off the switcher.");
            // (c) The ring from the editor region: the right pane's first
            // stop, the review's checked filter.
            PressKey(VirtualKeyShort.F6);
            AssertEventuallyFocused(
                WaitForElement(window, "PanelReviewFilterAll", TimeSpan.FromSeconds(10)),
                "F6 from the graph view did not land on the right pane's first stop.");
        }
        finally
        {
            try { process?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Launches the app for a region-stops journey. These journeys
    /// are bare keystrokes on a desktop other runs share, so any modifier a
    /// killed run left held is released first, before the app exists — a
    /// held Alt or Shift turns each arrow into a chord the radio groups
    /// rightly ignore — and each keyboard step re-asserts the foreground
    /// (<see cref="ReassertForegroundForAChord"/>), the suite's rule before
    /// a chord.</summary>
    private static Process StartRegionStopsApp(string vault, string logs, string instance)
    {
        foreach (VirtualKeyShort modifier in new[]
                 {
                     VirtualKeyShort.SHIFT,
                     VirtualKeyShort.CONTROL,
                     VirtualKeyShort.ALT,
                 })
        {
            Keyboard.Release(modifier);
        }

        var start = new ProcessStartInfo(SlateWindowsExe()) { UseShellExecute = false };
        ShellLaunch.ApplyDeviceState(start);
        start.ArgumentList.Add(vault);
        start.Environment["SLATE_CENSUS_INSTANCE_ID"] = instance + "-" + Guid.NewGuid().ToString("N");
        start.Environment["SLATE_LOG_DIR"] = logs;
        return Process.Start(start) ?? throw new Xunit.Sdk.XunitException("Slate did not start.");
    }

    /// <summary>A key that must not move focus. Focus is read on the
    /// element with <paramref name="element"/>'s automation id once before
    /// <paramref name="press"/> (the premise), the key is pressed, and from
    /// the press on every read for <see cref="FocusSettle"/> must see it
    /// there (<see cref="AssertAKeyMovesNothing"/>). After the key a UI
    /// Automation fault, or no focused element, is no observation either
    /// way.</summary>
    private static void AssertAKeyKeepsFocusById(UIA3Automation automation, AutomationElement element, Action press, string message)
    {
        string id = element.Properties.AutomationId.ValueOrDefault ?? string.Empty;
        AssertAKeyMovesNothing(
            automation,
            () =>
            {
                try
                {
                    return automation.FocusedElement() is { } focused
                        ? focused.Properties.AutomationId.ValueOrDefault == id
                        : null;
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    return null;
                }
            },
            press,
            message + ".",
            FocusSettle);
    }

    /// <summary>The focused element is a ROW of <paramref name="list"/>
    /// (named <paramref name="name"/> when given) — never the list
    /// itself, the container landing R-5 retires.</summary>
    private static void AssertFocusedListItem(UIA3Automation automation, AutomationElement list, string? name, string message)
    {
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    try
                    {
                        return automation.FocusedElement() is { } focused
                            && focused.Properties.ControlType.ValueOrDefault == ControlType.ListItem
                            && IsDescendantOf(focused, list)
                            && (name is null || focused.Properties.Name.ValueOrDefault == name);
                    }
                    catch (Exception exception) when (IsTransientUiaFault(exception))
                    {
                        return false;
                    }
                },
                TimeSpan.FromSeconds(10)),
            $"{message} Focus is on {DescribeFocusedElement(automation)}. {FocusDiagnosis()}");
    }

    /// <summary>The mutually exclusive choice moved: <paramref
    /// name="chosen"/> is checked and <paramref name="previous"/> is
    /// not.</summary>
    private static void AssertChosen(AutomationElement chosen, AutomationElement previous, string message) =>
        Assert.True(
            SpinWait.SpinUntil(() => IsChosen(chosen) && !IsChosen(previous), TimeSpan.FromSeconds(5)),
            $"{message} {chosen.Properties.AutomationId.ValueOrDefault} checked={IsChosen(chosen)}, "
            + $"{previous.Properties.AutomationId.ValueOrDefault} checked={IsChosen(previous)}.");

    private static bool IsChosen(AutomationElement element)
    {
        try
        {
            return element.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;
        }
        catch (Exception exception) when (IsTransientUiaFault(exception))
        {
            return false;
        }
    }

    /// <summary>The tasks note <see cref="RegionStops_ArrowsStayInRegion"/>
    /// writes at <paramref name="writtenUtc"/>: an open task due on that UTC
    /// day, one due on the next, and one undated. Whichever of the two days
    /// the review takes as today, one task is due on it.</summary>
    internal static string RegionStopsTasks(DateTime writtenUtc) =>
        $"# Tasks\n\n- [ ] due today task 📅 {UtcDay(writtenUtc)}\n"
            + $"- [ ] due tomorrow task 📅 {UtcDay(writtenUtc.AddDays(1))}\n"
            + "- [ ] someday task\n";

    /// <summary>Whether <paramref name="row"/>, the review's one Due today
    /// row read at <paramref name="nowUtc"/>, is a task
    /// <see cref="RegionStopsTasks"/> wrote at <paramref name="writtenUtc"/>
    /// for a day the review can have taken as today: the write's day, or the
    /// next once 00:00 UTC has passed since the write. The next day's task
    /// while the write's day lasts is refused.</summary>
    internal static bool IsTheDueTodayRow(string row, DateTime writtenUtc, DateTime nowUtc) =>
        row.Contains("due today task", StringComparison.Ordinal)
        || (nowUtc.Date > writtenUtc.Date && row.Contains("due tomorrow task", StringComparison.Ordinal));

    private static string UtcDay(DateTime utc) => utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string[] ListItemNames(UIA3Automation automation, AutomationElement list)
    {
        try
        {
            return list
                .FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.ListItem))
                .Select(item => item.Properties.Name.ValueOrDefault ?? string.Empty)
                .ToArray();
        }
        catch (Exception exception) when (IsTransientUiaFault(exception))
        {
            return [];
        }
    }

    /// <summary>Shows a right-pane leaf by selecting its rail row through
    /// the SelectionItem pattern — the route that moves no focus.</summary>
    private static void SelectRailLeaf(Window window, UIA3Automation automation, string title) =>
        OpenRailPanel(window, automation, title);
}
