// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace SlateWindows.AccessibilityTests;

public sealed partial class ShellAccessibilityTests
{
    /// <summary>How long a selection-driven open is watched for a focus
    /// move. The old route queued the editor's focus at Input priority
    /// in the same dispatcher turn as the open, so it landed within
    /// milliseconds; this is generous by two orders of magnitude.</summary>
    private static readonly TimeSpan FocusSettle = TimeSpan.FromMilliseconds(1500);

    /// <summary>W7-7 PR 2 (#1245 R-2, OD-2; #1250 R-3), spec §3.4, with
    /// real keys: Down through a folder row and two file rows keeps focus
    /// on each row while the editor shows the file in the one transient
    /// tab; Space toggles the focused row's batch check box (the row's
    /// ItemStatus reports it, focus stays, and PR 1's desktop listener
    /// (#1244) hears core's "1 item selected", then "No items selected");
    /// Ctrl+Enter gives the note its
    /// own tab, so the next arrow shows its note in a new transient tab;
    /// Enter moves focus into the note; Enter and Ctrl+Enter open from the
    /// filter results, the tree and the dual pane; the Tags tree filters
    /// by core's grammar — <c>#accessibility</c> in the field, one result —
    /// and a whitespace tag by the out-of-band scope, whose summary is
    /// shown; Escape in the filter field clears it; and an arrow in the
    /// filter results and in the dual pane moves the list's selection,
    /// which shows the note it reached while focus stays on that row. The
    /// vault is this journey's own, so its extra notes touch no shared
    /// fixture.</summary>
    [Fact]
    public void FilesTree_ArrowsKeepFocusEnterOpens()
    {
        string root = Path.Combine(Path.GetTempPath(), "slate-files-tree-" + Guid.NewGuid().ToString("N"));
        string vault = Path.Combine(root, "Vault");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(Path.Combine(vault, "Folder"));
        File.WriteAllText(Path.Combine(vault, "alpha.md"), "# Alpha\n\nBody.\n");
        File.WriteAllText(
            Path.Combine(vault, "note.md"),
            "---\ntags:\n  - accessibility\n---\n\n# Accessible note\n");
        File.WriteAllText(
            Path.Combine(vault, "zeta.md"),
            "---\ntags: [\"two words\"]\n---\n\n# Zeta\n");
        File.WriteAllText(Path.Combine(vault, "Folder", "child.md"), "# Child note\n");
        File.WriteAllText(Path.Combine(vault, "Folder", "sibling.md"), "# Sibling\n");
        string[] folderFiles = ["child.md", "sibling.md"];

        Process? process = null;
        GateJourney.Run(nameof(FilesTree_ArrowsKeepFocusEnterOpens), logs, () =>
        {
            var start = new ProcessStartInfo(SlateWindowsExe()) { UseShellExecute = false };
            ShellLaunch.ApplyDeviceState(start);
            start.ArgumentList.Add(vault);
            start.Environment["SLATE_CENSUS_INSTANCE_ID"] = "files-tree-" + Guid.NewGuid().ToString("N");
            start.Environment["SLATE_LOG_DIR"] = logs;
            // The announcement dispatcher's R-1 diagnostics: the launch's
            // settled line the batch legs wait for, and the listener's failure
            // message.
            start.Environment["SLATE_UIA_DIAGNOSTICS"] = "1";
            process = Process.Start(start) ?? throw new Xunit.Sdk.XunitException("Slate did not start.");
            if (!HasInteractiveDesktop(process, "files-tree")) { return; }
            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(process, automation, Path.Combine(logs, "slate-windows.log"), TimeSpan.FromSeconds(30));
            window.SetForeground();
            AutomationElement tree = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(30));
            // Rows sort by name, folders among files: alpha.md, Folder,
            // note.md, zeta.md.
            foreach (string row in new[] { "alpha.md", "Folder", "note.md", "zeta.md" })
            {
                _ = WaitForTreeItemStartingWith(tree, automation, row);
            }
            // R-4 (#1246; codex PR 3 round 8): the runtime item-name census at
            // this journey's representative state.
            AssertItemNamesAreSpeakable(process, "files-tree");

            // The launch lands focus on the tree once the vault has opened
            // and published its rows (W7-5) — on its first row, UNSELECTED,
            // with no file selected (W7-7 PR 4, R-5 as the owner amended it):
            // the landing opens nothing. Interacting before that races the
            // landing and the first publication.
            AssertFocusStaysOnRow(automation, tree, "alpha.md", "Opening the vault did not land focus on the Files tree's first row.");
            Assert.False(
                WaitForTreeItemStartingWith(tree, automation, "alpha.md").Patterns.SelectionItem.Pattern.IsSelected.Value,
                "The launch landing selected the first row.");
            Assert.Equal(0, TabCount(window, automation));

            Assert.StartsWith(
                "Up and Down move through files and folders",
                tree.Properties.HelpText.ValueOrDefault ?? string.Empty,
                StringComparison.Ordinal);

            // A file row, a folder row, a file row: each file is shown,
            // and focus never leaves its row (R-2). From the unselected
            // launch row Down selects the Folder row, which opens nothing,
            // and Up selects alpha.md: the selection-driven open an arrow
            // makes.
            PressDownArrow();
            AssertFocusStaysOnRow(automation, tree, "Folder", "Down from the launch row did not move to the Folder row.");
            Assert.Equal(0, TabCount(window, automation));
            PressUpArrow();
            _ = WaitForEditor(window, automation, "alpha.md editor", TimeSpan.FromSeconds(10));
            AssertFocusStaysOnRow(automation, tree, "alpha.md", "Selecting alpha.md moved focus off the Files tree.");
            PressDownArrow();
            AssertFocusStaysOnRow(automation, tree, "Folder", "Down did not move to the Folder row.");
            _ = WaitForEditor(window, automation, "alpha.md editor", TimeSpan.FromSeconds(10));
            PressDownArrow();
            AutomationElement noteEditor = WaitForEditor(window, automation, "note.md editor", TimeSpan.FromSeconds(10));
            AssertFocusStaysOnRow(automation, tree, "note.md", "Down onto note.md moved focus off the Files tree.");
            Assert.Equal(1, TabCount(window, automation));

            // Space checks the focused row for batch actions — the row
            // reports it, the check box follows, focus stays, and a screen
            // reader hears the count (spec §3.4: core's "1 item selected",
            // through PR 1's desktop listener, #1244) — and again unchecks
            // it: "No items selected".
            AutomationElement noteRow = WaitForTreeItemStartingWith(tree, automation, "note.md");
            string logFile = Path.Combine(logs, "slate-windows.log");
            var batchHeard = new System.Collections.Concurrent.ConcurrentQueue<ReceivedNotification>();
            using DesktopNotificationListener batchListener = ListenOnTheDesktop(automation, batchHeard);
            ListenerOutcome batchOutcome = ListenerOutcome.Failed;
            try
            {
                // The first witnessed step: once the launch has settled
                // (contract 40's wave-close evidence), then a quiet second.
                int checkMark = LaunchSettledMark(window, batchHeard, process.Id, logFile);
                PressKey(VirtualKeyShort.SPACE);
                AssertBatchChecked(automation, noteRow, true);
                AssertFocusStaysOnRow(automation, tree, "note.md", "Space moved focus off the note.md row.");
                AwaitHeardSince(
                    batchHeard,
                    process.Id,
                    checkMark,
                    [uniffi.slate_uniffi.SlateUniffiMethods.A11yRender(new uniffi.slate_uniffi.A11yEvent.ItemsSelected(1))],
                    TimeSpan.FromSeconds(10),
                    logFile);
                int uncheckMark = QuietMark(batchHeard, process.Id);
                PressKey(VirtualKeyShort.SPACE);
                AssertBatchChecked(automation, noteRow, false);
                AwaitHeardSince(
                    batchHeard,
                    process.Id,
                    uncheckMark,
                    [uniffi.slate_uniffi.SlateUniffiMethods.A11yRender(new uniffi.slate_uniffi.A11yEvent.NoItemsSelected())],
                    TimeSpan.FromSeconds(10),
                    logFile);
                batchOutcome = ListenerOutcome.Completed;
            }
            finally
            {
                WriteAnnouncementEvidence(
                    "files-tree-batch",
                    RegisteredAfterTheWindow,
                    batchOutcome,
                    HeardFrom(batchHeard, process.Id),
                    batchHeard.Count(notification => notification.ProcessId != process.Id),
                    AnnouncementDiagnostics(logFile));
            }
            batchListener.Dispose();

            // Ctrl+Enter gives the note shown in the transient tab a tab of
            // its own (focus moves into it); back on the row, the next arrow
            // shows its note in a NEW transient tab: one tab more (codex PR 2
            // round 4 — the arrow used to hand Ctrl+Enter a tab it only
            // re-focused).
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ENTER);
            AssertEventuallyFocused(noteEditor, "Ctrl+Enter on the note.md row did not move focus into the note.");
            Assert.Equal(1, TabCount(window, automation));
            noteRow.Focus();
            AssertFocusStaysOnRow(automation, tree, "note.md", "The note.md row did not take focus back.");
            PressDownArrow();
            AutomationElement zetaEditor = WaitForEditor(window, automation, "zeta.md editor", TimeSpan.FromSeconds(10));
            AssertFocusStaysOnRow(automation, tree, "zeta.md", "Down onto zeta.md moved focus off the Files tree.");
            AssertTabCount(window, automation, 2, "The arrow after Ctrl+Enter did not keep note.md in its own tab.");

            // Enter is the explicit open: focus moves into the note.
            PressKey(VirtualKeyShort.ENTER);
            AssertEventuallyFocused(zetaEditor, "Enter on the zeta.md row did not move focus into the note.");
            Assert.Equal("MarkdownEditor", automation.FocusedElement()?.Properties.AutomationId.ValueOrDefault);
            Assert.Equal(2, TabCount(window, automation));

            // The filter results: Enter opens the result in the current tab
            // (the transient zeta tab, kept from now on) and moves focus;
            // Ctrl+Enter opens a new tab.
            // The results list exists in the UIA tree only while a
            // filter is active, so it is found after each activation.
            AutomationElement field = WaitForElement(window, "SidebarFilter", TimeSpan.FromSeconds(10));
            field.Patterns.Value.Pattern.SetValue("alpha");
            FocusOnlyListRow(automation, FilterResults(window), "alpha.md", "The alpha filter result did not take focus.");
            PressKey(VirtualKeyShort.ENTER);
            AssertEventuallyFocused(
                WaitForEditor(window, automation, "alpha.md editor", TimeSpan.FromSeconds(10)),
                "Enter on a filter result did not move focus into its note.");
            Assert.Equal(2, TabCount(window, automation));
            field.Patterns.Value.Pattern.SetValue("zeta");
            FocusOnlyListRow(automation, FilterResults(window), "zeta.md", "The zeta filter result did not take focus.");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ENTER);
            AssertEventuallyFocused(
                WaitForEditor(window, automation, "zeta.md editor", TimeSpan.FromSeconds(10)),
                "Ctrl+Enter on a filter result did not move focus into its note.");
            AssertTabCount(window, automation, 3, "Ctrl+Enter on a filter result did not open a new tab.");

            // The tree again: its selected row (zeta.md, whose note now has
            // a tab of its own) takes focus without an open, and Ctrl+Enter
            // moves focus into that tab rather than duplicating it.
            field.Patterns.Value.Pattern.SetValue(string.Empty);
            AutomationElement selectedRow = WaitForTreeItemStartingWith(tree, automation, "zeta.md");
            selectedRow.Focus();
            AssertFocusStaysOnRow(automation, tree, "zeta.md", "The selected zeta.md row did not take focus.");
            AssertTabCount(window, automation, 3, "Focusing the selected row opened something.");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ENTER);
            AssertEventuallyFocused(
                WaitForEditor(window, automation, "zeta.md editor", TimeSpan.FromSeconds(10)),
                "Ctrl+Enter on a Files tree row did not move focus into its note.");
            AssertTabCount(window, automation, 3, "Ctrl+Enter on a row whose note has its own tab opened another.");

            // The dual pane, showing the selected folder's files:
            // Ctrl+Enter opens child.md in a new tab; Enter on the same row
            // re-activates it and moves focus.
            ToggleSortAndGroupRow(window, automation, "SidebarDualPaneToggle");
            AutomationElement dualPane = WaitForElement(window, "SidebarDualPane", TimeSpan.FromSeconds(10));
            WaitForTreeItemStartingWith(tree, automation, "Folder").Focus();
            AssertFocusStaysOnRow(automation, tree, "Folder", "The Folder row did not take focus back.");
            FocusListRow(automation, dualPane, "child.md", folderFiles, "The dual pane's child.md row did not take focus.");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ENTER);
            AssertEventuallyFocused(
                WaitForEditor(window, automation, "child.md editor", TimeSpan.FromSeconds(10)),
                "Ctrl+Enter on a dual-pane row did not move focus into its note.");
            AssertTabCount(window, automation, 4, "Ctrl+Enter on a dual-pane row did not open a new tab.");
            FocusListRow(automation, dualPane, "child.md", folderFiles, "The dual pane's child.md row did not take focus back.");
            PressKey(VirtualKeyShort.ENTER);
            AssertEventuallyFocused(
                WaitForEditor(window, automation, "child.md editor", TimeSpan.FromSeconds(10)),
                "Enter on a dual-pane row did not move focus into its note.");
            AssertTabCount(window, automation, 4, "Enter on an open dual-pane row opened another tab.");

            // R-3: a tag row filters by core's grammar, and a whitespace
            // tag by the out-of-band scope, whose summary names it.
            ToggleSortAndGroupRow(window, automation, "SidebarShowTags");
            AutomationElement tags = WaitForElement(window, "SidebarTagTree", TimeSpan.FromSeconds(10));
            WaitForNamedElement(tags, automation, "accessibility, 1 file", TimeSpan.FromSeconds(10))
                .Patterns.SelectionItem.Pattern.Select();
            AssertFieldValue(field, "#accessibility");
            AssertListRowCount(automation, FilterResults(window), 1, "The accessibility tag did not filter to its one note.");
            WaitForNamedElement(tags, automation, "two words, 1 file", TimeSpan.FromSeconds(10))
                .Patterns.SelectionItem.Pattern.Select();
            AssertFieldValue(field, string.Empty);
            AssertListRowCount(automation, FilterResults(window), 1, "The whitespace tag's scope did not filter to its one note.");
            _ = WaitForNamedElement(window, automation, "1 result for #two words.", TimeSpan.FromSeconds(10));

            // R-3 (codex PR 2 round 4): Escape in the filter field clears
            // the invisible scope — the results give way to the tree, the
            // status says so, and the Clear filter button has nothing left
            // to clear.
            AutomationElement clear = WaitForElement(window, "SidebarFilterClear", TimeSpan.FromSeconds(10));
            Assert.True(clear.IsEnabled, "The Clear filter button was disabled while the tag scope filtered.");
            field.Focus();
            AssertEventuallyFocused(field, "The filter field did not take focus.");
            PressKey(VirtualKeyShort.ESCAPE);
            _ = WaitForNamedElement(window, automation, "Filter cleared.", TimeSpan.FromSeconds(10));
            AssertFieldValue(field, string.Empty);
            Assert.True(
                SpinWait.SpinUntil(() => !clear.IsEnabled, TimeSpan.FromSeconds(10)),
                "The Clear filter button stayed enabled after Escape cleared the filter.");
            _ = WaitForTreeItemStartingWith(tree, automation, "alpha.md");

            // R-2 on the lists (codex PR 2 round 5): a real arrow moves a
            // list's selection — focusing a row moves none — and the
            // selection shows the note the arrow reached while focus stays
            // on that row. The path:Folder results are child.md and
            // sibling.md; the arrow reaches sibling.md, shown in a new
            // transient tab.
            field.Patterns.Value.Pattern.SetValue("path:Folder");
            AutomationElement results = FilterResults(window);
            ArrowOntoListRow(automation, results, "sibling.md", folderFiles, "The path:Folder results");
            _ = WaitForEditor(window, automation, "sibling.md editor", TimeSpan.FromSeconds(10));
            AssertFocusStaysOnListRow(automation, results, "sibling.md", "The arrow onto the sibling.md result did not keep focus on it.");
            AssertTabCount(window, automation, 5, "The arrow in the filter results did not show sibling.md in a new transient tab.");

            // The dual pane still lists Folder's files: the arrow reaches
            // child.md, whose own tab (Ctrl+Enter's, above) is activated.
            field.Patterns.Value.Pattern.SetValue(string.Empty);
            ArrowOntoListRow(automation, dualPane, "child.md", folderFiles, "The dual pane");
            _ = WaitForEditor(window, automation, "child.md editor", TimeSpan.FromSeconds(10));
            AssertFocusStaysOnListRow(automation, dualPane, "child.md", "The arrow onto the dual pane's child.md did not keep focus on it.");
            AssertTabCount(window, automation, 5, "The arrow in the dual pane opened another tab.");
        }, () =>
        {
            try { process?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        });
    }

    /// <summary>Plan 47 CB-39 (#1670): a note header's folder segment reveals a
    /// folder whose parent the tree has not listed. Lecture is opened by Quick
    /// Open, so learning stays collapsed and unlisted; Enter on the header's
    /// maths segment opens learning, and when it lists, the maths row is
    /// selected and holds the keys. Main left the keys on the segment and
    /// selected nothing until a later refresh. The segment's folder has no
    /// folder note, so no tab switches here: the unit facts on the shown shell
    /// hold the one focus move through a tab switch.</summary>
    [Fact]
    public void FilesTree_AFolderSegmentRevealsAnUnlistedFolderOnItsRow()
    {
        string root = Path.Combine(Path.GetTempPath(), "slate-files-reveal-" + Guid.NewGuid().ToString("N"));
        string vault = Path.Combine(root, "Vault");
        string device = Path.Combine(root, "device");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(Path.Combine(vault, "learning", "maths"));
        Directory.CreateDirectory(device);
        File.WriteAllText(Path.Combine(vault, "learning", "maths", "Lecture.md"), "# Lecture\n\nA line.\n");
        File.WriteAllText(Path.Combine(vault, "a.md"), "# A\n");
        Process? process = null;
        GateJourney.Run(nameof(FilesTree_AFolderSegmentRevealsAnUnlistedFolderOnItsRow), logs, () =>
        {
            using var automation = new UIA3Automation();
            var start = new ProcessStartInfo(SlateWindowsExe()) { UseShellExecute = false };
            ShellLaunch.ApplyDeviceState(start);
            start.Environment[ShellLaunch.Variable] = device;
            start.Environment["SLATE_CENSUS_INSTANCE_ID"] = "files-reveal-" + Guid.NewGuid().ToString("N");
            start.Environment["SLATE_LOG_DIR"] = logs;
            start.ArgumentList.Add(vault);
            process = Process.Start(start) ?? throw new Xunit.Sdk.XunitException("Slate did not start.");
            if (!HasInteractiveDesktop(process, "files-reveal")) { return; }
            Window window = WaitForMainWindow(process, automation, Path.Combine(logs, "slate-windows.log"), TimeSpan.FromSeconds(30));
            window.SetForeground();
            // The header shows each folder as its own segment only when it is
            // wide enough (NoteHeader_NamesKeysAndAxe_AreClean's sizing).
            double scale = NoteHeaderDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96.0;
            window.Patterns.Transform.Pattern.Resize(1500 * scale, 820 * scale);
            AutomationElement tree = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(30));
            if (window.BoundingRectangle.Width < 1400 * scale)
            {
                tree.Focus();
                PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_I);
                Retry.WhileTrue(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("RightPaneLeaves")) is { IsOffscreen: false },
                    TimeSpan.FromSeconds(5));
            }

            AutomationElement learning = WaitForTreeItemStartingWith(tree, automation, "learning");
            Assert.Equal(ExpandCollapseState.Collapsed, learning.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value);
            QuickOpen(window, automation, "Lecture", VirtualKeyShort.RETURN);
            AssertEventuallyFocused(WaitForEditor(window, automation, "Lecture.md editor", TimeSpan.FromSeconds(10)), "Quick Open didn't land in Lecture.");
            AutomationElement[] segments = [];
            Retry.WhileFalse(
                () => (segments = window.FindAllDescendants(automation.ConditionFactory.ByAutomationId("NoteHeaderFolder"))).Length == 2,
                TimeSpan.FromSeconds(10));
            Assert.True(segments.Length == 2, $"the bar shows {segments.Length} folders in a window at {window.BoundingRectangle}.");
            AutomationElement maths = segments.Single(segment => segment.Name == "maths");
            maths.Focus();
            AssertEventuallyFocused(maths, "the maths segment didn't take the keys.");

            PressKey(VirtualKeyShort.RETURN);

            AutomationElement? row = null;
            bool landed = Retry.WhileFalse(
                () =>
                {
                    try
                    {
                        AutomationElement? focused = automation.FocusedElement();
                        if (focused?.ControlType == ControlType.TreeItem
                            && (focused.Name ?? string.Empty).StartsWith("maths", StringComparison.Ordinal))
                        {
                            row = focused;
                            return true;
                        }

                        return false;
                    }
                    catch (Exception exception) when (IsTransientUiaFault(exception))
                    {
                        return false;
                    }
                },
                TimeSpan.FromSeconds(5)).Success;
            Assert.True(landed, $"the keys did not land on the maths row; focus is {DescribeFocusedElement(automation)}.");
            Assert.True(row!.Patterns.SelectionItem.Pattern.IsSelected.Value, "the maths row is not selected.");
            Assert.Equal(
                ExpandCollapseState.Expanded,
                WaitForTreeItemStartingWith(tree, automation, "learning").Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value);
            AssertAxeClean(process, "files-reveal");
        }, () =>
        {
            try { process?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            process?.WaitForExit(10_000);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        });
    }

    /// <summary>Plan 47 CB-18 (#1671): the issue's vault, grouped by date
    /// and newest first, with a.md and b.md in "Today" and p.md alone in
    /// "Older". The reader on p.md presses Delete, and "Older" leaves with
    /// its only note. A client registered as a screen reader is, hears
    /// p.md's row deselected and reads its enabled state inside the
    /// handler, which is what NVDA does before it speaks: the read is
    /// refused as "element not available". It answered false, and NVDA said
    /// "unavailable" between the trash's report and the landing row. The
    /// row's element held from before the delete is refused the same way,
    /// and the keys move once, to the "Today" header, unselected. The
    /// journey writes each event it heard to the test's output. It moves
    /// one temp note to this machine's Recycle Bin.</summary>
    [Fact]
    public void FilesTree_DeletingAGroupsLastNoteLandsOnceAndNeverReadsUnavailable()
    {
        string root = Path.Combine(Path.GetTempPath(), "slate-files-last-of-group-" + Guid.NewGuid().ToString("N"));
        string vault = Path.Combine(root, "Vault");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(vault);
        SeedDateGroupedSidebar(vault);
        File.WriteAllText(Path.Combine(vault, "a.md"), "# A\n");
        File.WriteAllText(Path.Combine(vault, "b.md"), "# B\n");
        File.WriteAllText(Path.Combine(vault, "p.md"), "# P\n");
        File.SetLastWriteTimeUtc(Path.Combine(vault, "p.md"), DateTime.UtcNow.AddDays(-60));
        Process? process = null;
        GateJourney.Run(nameof(FilesTree_DeletingAGroupsLastNoteLandsOnceAndNeverReadsUnavailable), logs, () =>
        {
            var start = new ProcessStartInfo(SlateWindowsExe()) { UseShellExecute = false };
            ShellLaunch.ApplyDeviceState(start);
            start.Environment["SLATE_CENSUS_INSTANCE_ID"] = "files-last-of-group-" + Guid.NewGuid().ToString("N");
            start.Environment["SLATE_LOG_DIR"] = logs;
            start.ArgumentList.Add(vault);
            process = Process.Start(start) ?? throw new Xunit.Sdk.XunitException("Slate did not start.");
            if (!HasInteractiveDesktop(process, "files-last-of-group")) { return; }
            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(process, automation, Path.Combine(logs, "slate-windows.log"), TimeSpan.FromSeconds(30));
            window.SetForeground();
            WaitForVaultOpen(window);
            AutomationElement tree = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(10));
            _ = WaitForTreeItemStartingWith(tree, automation, "Older");
            AutomationElement reader = WaitForTreeItemStartingWith(tree, automation, "p.md");
            reader.Focus();
            _ = WaitForEditor(window, automation, "p.md editor", TimeSpan.FromSeconds(10));
            AssertFocusStaysOnRow(automation, tree, "p.md", "The p.md row did not keep the keys before the delete.");
            Assert.True(reader.Patterns.SelectionItem.Pattern.IsSelected.Value, "premise: p.md's row is not selected.");
            Assert.Equal("True", ReadEnabledAsAScreenReaderDoes(reader));
            int[] todayId = WaitForTreeItemStartingWith(tree, automation, "Today").Properties.RuntimeId.Value;

            var focusMoves = new ConcurrentQueue<string>();
            var deselected = new ConcurrentQueue<string>();
            int slate = process.Id;
            var recorder = automation.RegisterFocusChangedEvent(element =>
            {
                try
                {
                    if (element.Properties.ProcessId.ValueOrDefault == slate)
                    {
                        focusMoves.Enqueue($"{element.Properties.ControlType.ValueOrDefault} '{element.Properties.Name.ValueOrDefault}'");
                    }
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    focusMoves.Enqueue("<unreadable>");
                }
            });
            try
            {
                using var selection = tree.RegisterAutomationEvent(
                    automation.EventLibrary.SelectionItem.ElementRemovedFromSelectionEvent,
                    TreeScope.Subtree,
                    (element, _) => deselected.Enqueue(ReadEnabledAsAScreenReaderDoes(element)));
                // Registration settles; nothing before the delete is the journey's.
                Thread.Sleep(TimeSpan.FromMilliseconds(500));
                focusMoves.Clear();
                deselected.Clear();

                PressKey(VirtualKeyShort.DELETE);

                Assert.True(
                    SpinWait.SpinUntil(() => !File.Exists(Path.Combine(vault, "p.md")), TimeSpan.FromSeconds(30)),
                    "the Delete key never moved p.md out of the vault.");
                Assert.True(
                    SpinWait.SpinUntil(() => !TreeListedItemStartingWith(tree, automation, "Older"), TimeSpan.FromSeconds(30)),
                    "the emptied date group never left the Files tree.");
                Assert.True(
                    SpinWait.SpinUntil(
                        () => automation.FocusedElement() is { } focused
                            && (focused.Properties.Name.ValueOrDefault ?? string.Empty).StartsWith("Today", StringComparison.Ordinal),
                        TimeSpan.FromSeconds(10)),
                    $"the keys did not land on the Today header; they are on {DescribeFocus(automation)}.");
                // The events that must come: the landing's focus event and the
                // row's deselection. A miss fails below, where each is named.
                _ = SpinWait.SpinUntil(
                    () => focusMoves.Any(move => move.Contains("'Today", StringComparison.Ordinal)) && !deselected.IsEmpty,
                    TimeSpan.FromSeconds(10));
                // Then the window in which a further focus event, which must
                // not come, would arrive.
                Thread.Sleep(FocusSettle);
            }
            finally
            {
                automation.UnregisterFocusChangedEvent(recorder);
            }

            string[] moves = [.. focusMoves];
            string[] reads = [.. deselected];
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"CB-18 focus events after Delete: {string.Join(" → ", moves)}");
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"CB-18 enabled, read in each ElementRemovedFromSelection handler: {string.Join(" | ", reads)}");
            Assert.True(reads.Length > 0, "the client never heard p.md's row deselected.");
            Assert.True(
                reads.All(read => read == "not available"),
                $"a deselected row's enabled state, read as it was heard, was answered: {string.Join(" | ", reads)}");
            Assert.Equal("not available", ReadEnabledAsAScreenReaderDoes(reader));
            Assert.True(
                moves.Length == 1 && moves[0].Contains("'Today", StringComparison.Ordinal),
                $"the keys did not move once, straight to Today: {string.Join(" → ", moves)}");
            AutomationElement landed = automation.FocusedElement();
            Assert.Equal(ControlType.TreeItem, landed.ControlType);
            Assert.True(
                landed.Properties.RuntimeId.Value.SequenceEqual(todayId),
                "the keys landed on a new Today element: the publication replaced the tree.");
            Assert.False(landed.Patterns.SelectionItem.Pattern.IsSelected.Value, "the landing selected the Today header.");
            Assert.Empty(tree.Patterns.Selection.Pattern.Selection.Value);
            AssertItemNamesAreSpeakable(process, "files-last-of-group");
        }, () =>
        {
            try { process?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            process?.WaitForExit(10_000);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        });
    }

    /// <summary>An element's enabled state read live, the way NVDA reads a
    /// row's states: "True", "False", or "not available" when UI Automation
    /// refuses the read because the element is gone
    /// (<c>UIA_E_ELEMENTNOTAVAILABLE</c>). Any other refusal is named with
    /// its type and code.</summary>
    private static string ReadEnabledAsAScreenReaderDoes(AutomationElement element)
    {
        const int ElementNotAvailable = unchecked((int)0x80040201);
        try
        {
            return element.Properties.IsEnabled.Value ? "True" : "False";
        }
        catch (Exception exception) when (IsTransientUiaFault(exception))
        {
            Exception cause = exception.InnerException ?? exception;
            return exception is FlaUI.Core.Exceptions.ElementNotAvailableException
                || exception.HResult == ElementNotAvailable
                || cause.HResult == ElementNotAvailable
                ? "not available"
                : $"{cause.GetType().Name} 0x{cause.HResult:X8}";
        }
    }

    /// <summary>The Down arrow as the keyboard's own arrow key: scan code
    /// 0x50 with the extended flag. A virtual-key press goes out without
    /// that flag, which Windows and a running screen reader read as
    /// numpad 2 — NVDA consumes it as a review-cursor gesture before the
    /// app sees it (its log records <c>kb(laptop):numpad2</c>), so the
    /// journey would drive a key no user presses on the arrow
    /// cluster.</summary>
    private static void PressDownArrow() => PressKey(VirtualKeyShort.DOWN);

    /// <summary>The Up arrow as the keyboard's own arrow key (scan code
    /// 0x48, extended) — see <see cref="PressDownArrow"/>.</summary>
    private static void PressUpArrow() => PressKey(VirtualKeyShort.UP);

    /// <summary>R-2's observable: focus is on the row named
    /// <paramref name="prefix"/> inside <paramref name="container"/>, and
    /// it STAYS there for <see cref="FocusSettle"/> — the window in which
    /// the old route's queued editor focus landed.</summary>
    private static void AssertFocusStaysOnRow(
        UIA3Automation automation, AutomationElement container, string prefix, string message) =>
        AssertFocusStays(automation, () => FocusIsOnRow(automation, container, prefix), message);

    /// <summary><see cref="AssertFocusStaysOnRow"/> for a list row, which
    /// may show its note's name in a child text rather than its own
    /// name.</summary>
    private static void AssertFocusStaysOnListRow(
        UIA3Automation automation, AutomationElement list, string text, string message) =>
        AssertFocusStays(automation, () => FocusIsOnListRow(automation, list, text), message);

    private static void AssertFocusStays(UIA3Automation automation, Func<bool?> focusIsOnRow, string message)
    {
        Assert.True(
            SpinWait.SpinUntil(() => focusIsOnRow() == true, TimeSpan.FromSeconds(10)),
            $"{message} Focused: {DescribeFocus(automation)}. {FocusDiagnosis()}");
        // #1611: a transient UIA fault is no observation either way, and the
        // watch counts reads rather than wall time.
        string? why = FocusSettleWatch.Watch(focusIsOnRow, FocusSettle);
        Assert.True(why is null, $"{message} {why} Focused: {DescribeFocus(automation)}.");
    }

    private static bool? FocusIsOnRow(UIA3Automation automation, AutomationElement container, string prefix)
    {
        try
        {
            return automation.FocusedElement() is { } focused
                && focused.Properties.ControlType.ValueOrDefault is ControlType.TreeItem or ControlType.ListItem
                && (focused.Properties.Name.ValueOrDefault ?? string.Empty).StartsWith(prefix, StringComparison.Ordinal)
                && IsDescendantOf(focused, container);
        }
        catch (Exception exception) when (IsTransientUiaFault(exception))
        {
            return null;
        }
    }

    private static bool? FocusIsOnListRow(UIA3Automation automation, AutomationElement list, string text)
    {
        try
        {
            return automation.FocusedElement() is { } focused
                && focused.Properties.ControlType.ValueOrDefault == ControlType.ListItem
                && IsDescendantOf(focused, list)
                && RowShows(automation, focused, text);
        }
        catch (Exception exception) when (IsTransientUiaFault(exception))
        {
            return null;
        }
    }

    /// <summary>A list row shows <paramref name="text"/> as its own name
    /// (a display-member row) or in a child text (a templated row).</summary>
    private static bool RowShows(UIA3Automation automation, AutomationElement row, string text) =>
        row.Properties.Name.ValueOrDefault == text
        || row.FindFirstDescendant(automation.ConditionFactory.ByName(text)) is not null;

    /// <summary>The list's rows and the text each shows, in row order —
    /// once the rows show exactly <paramref name="texts"/>, one each (a
    /// list keeps its previous rows until the new ones publish, so the
    /// full set is the proof the list is current); null until then.</summary>
    private static (AutomationElement[] Rows, string[] Shown)? ListRows(
        UIA3Automation automation, AutomationElement list, IReadOnlyList<string> texts)
    {
        AutomationElement[] rows = list.FindAllDescendants(
            automation.ConditionFactory.ByControlType(ControlType.ListItem));
        if (rows.Length != texts.Count)
        {
            return null;
        }

        string[] shown = new string[rows.Length];
        for (int index = 0; index < rows.Length; index++)
        {
            string? text = texts.FirstOrDefault(candidate => RowShows(automation, rows[index], candidate));
            if (text is null || shown.Contains(text))
            {
                return null;
            }

            shown[index] = text;
        }

        return (rows, shown);
    }

    /// <summary>R-2 on a list (codex PR 2 round 5): once the list shows
    /// exactly <paramref name="texts"/>, focus the row beside
    /// <paramref name="target"/>'s — focus moves no ListBox selection, so
    /// nothing opens — and press the real arrow that reaches
    /// <paramref name="target"/> (Down from the row above, Up from the row
    /// below), which moves the list's selection onto it.</summary>
    private static void ArrowOntoListRow(
        UIA3Automation automation, AutomationElement list, string target, IReadOnlyList<string> texts, string what)
    {
        string[] shown = [];
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    try
                    {
                        shown = ListRows(automation, list, texts)?.Shown ?? [];
                        return shown.Length == texts.Count;
                    }
                    catch (Exception exception) when (IsTransientUiaFault(exception) || exception is InvalidOperationException)
                    {
                        return false;
                    }
                },
                TimeSpan.FromSeconds(10)),
            $"{what} did not list exactly {string.Join(" and ", texts)}.");
        int targetIndex = Array.IndexOf(shown, target);
        int startIndex = targetIndex == 0 ? 1 : targetIndex - 1;
        FocusListRow(automation, list, shown[startIndex], texts, $"{what}: the {shown[startIndex]} row did not take focus.");
        if (startIndex < targetIndex)
        {
            PressDownArrow();
        }
        else
        {
            PressUpArrow();
        }
    }

    private static string DescribeFocus(UIA3Automation automation)
    {
        try
        {
            return automation.FocusedElement() is { } focused
                ? $"{focused.Properties.ControlType.ValueOrDefault} '{focused.Properties.Name.ValueOrDefault}' "
                    + $"#{focused.Properties.AutomationId.ValueOrDefault}"
                : "<nothing>";
        }
        catch (Exception exception) when (IsTransientUiaFault(exception))
        {
            return "<unavailable>";
        }
    }

    /// <summary>A list whose filter or folder leaves exactly one row, the
    /// one showing <paramref name="text"/>: see
    /// <see cref="FocusListRow"/>.</summary>
    private static void FocusOnlyListRow(UIA3Automation automation, AutomationElement list, string text, string message) =>
        FocusListRow(automation, list, text, [text], message);

    /// <summary>Once the list shows exactly <paramref name="texts"/> (the
    /// proof it is current — a list keeps its previous rows until the new
    /// ones publish), focus the row showing <paramref name="text"/>
    /// through UIA (focus moves no ListBox selection, so nothing opens)
    /// and confirm it is the focused element.</summary>
    private static void FocusListRow(
        UIA3Automation automation, AutomationElement list, string text, IReadOnlyList<string> texts, string message)
    {
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    try
                    {
                        if (ListRows(automation, list, texts) is not var (rows, shown))
                        {
                            return false;
                        }

                        rows[Array.IndexOf(shown, text)].Focus();
                        return automation.FocusedElement() is { } focused
                            && focused.Properties.ControlType.ValueOrDefault == ControlType.ListItem
                            && IsDescendantOf(focused, list)
                            && RowShows(automation, focused, text);
                    }
                    catch (Exception exception) when (IsTransientUiaFault(exception) || exception is InvalidOperationException)
                    {
                        return false;
                    }
                },
                TimeSpan.FromSeconds(10)),
            $"{message} Focused: {DescribeFocus(automation)}. {FocusDiagnosis()}");
    }

    private static void AssertBatchChecked(UIA3Automation automation, AutomationElement row, bool expected)
    {
        string status = expected ? "Checked for batch actions" : string.Empty;
        ToggleState toggle = expected ? ToggleState.On : ToggleState.Off;
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    try
                    {
                        return (row.Properties.ItemStatus.ValueOrDefault ?? string.Empty) == status
                            && row.FindFirstDescendant(automation.ConditionFactory.ByControlType(ControlType.CheckBox))
                                ?.Patterns.Toggle.Pattern.ToggleState.Value == toggle;
                    }
                    catch (Exception exception) when (IsTransientUiaFault(exception))
                    {
                        return false;
                    }
                },
                TimeSpan.FromSeconds(10)),
            $"Space did not leave the row's batch state {(expected ? "checked" : "unchecked")}: "
            + $"ItemStatus '{row.Properties.ItemStatus.ValueOrDefault}'.");
    }

    private static AutomationElement FilterResults(Window window) =>
        WaitForElement(window, "SidebarFilterResults", TimeSpan.FromSeconds(10));

    private static int TabCount(Window window, UIA3Automation automation) =>
        WaitForElement(window, "WorkspaceTabs", TimeSpan.FromSeconds(10))
            .FindAllChildren(automation.ConditionFactory.ByControlType(ControlType.TabItem)).Length;

    private static void AssertTabCount(Window window, UIA3Automation automation, int expected, string message)
    {
        Assert.True(
            SpinWait.SpinUntil(() => TabCount(window, automation) == expected, TimeSpan.FromSeconds(10)),
            $"{message} Tabs: {TabCount(window, automation)}.");
    }

    private static void AssertFieldValue(AutomationElement field, string expected)
    {
        Assert.True(
            SpinWait.SpinUntil(
                () => (field.Patterns.Value.Pattern.Value.ValueOrDefault ?? string.Empty) == expected,
                TimeSpan.FromSeconds(10)),
            $"The filter field reads '{field.Patterns.Value.Pattern.Value.ValueOrDefault}', not '{expected}'.");
    }

    private static void AssertListRowCount(UIA3Automation automation, AutomationElement list, int expected, string message)
    {
        int count = -1;
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    try
                    {
                        count = list.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(ControlType.ListItem)).Length;
                        return count == expected;
                    }
                    catch (Exception exception) when (IsTransientUiaFault(exception))
                    {
                        return false;
                    }
                },
                TimeSpan.FromSeconds(10)),
            $"{message} Rows: {count}.");
    }
}
