// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Axe.Windows.Automation;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace SlateWindows.AccessibilityTests;

[Trait("gate", "W-C")]
public sealed partial class ShellAccessibilityTests
{
    private const int AutomationTimeoutHResult = unchecked((int)0x80131505);
    private const int UnavailableAutomationElementHResult = unchecked((int)0x80040201);

    [Fact]
    public void MainWindowDiscovery_RetriesTransientComTimeouts()
    {
        int attempts = 0;
        COMException? lastAutomationError = null;
        string? result = null;

        bool found = SpinWait.SpinUntil(
            () =>
            {
                result = TryAutomationQuery(
                    () =>
                    {
                        if (Interlocked.Increment(ref attempts) == 1)
                        {
                            throw new COMException(
                                "Operation timed out.",
                                AutomationTimeoutHResult);
                        }

                        return "main-window";
                    },
                    ref lastAutomationError);
                return result is not null;
            },
            TimeSpan.FromSeconds(1));

        Assert.True(found);
        Assert.Equal("main-window", result);
        Assert.Equal(2, attempts);
        Assert.NotNull(lastAutomationError);
        Assert.Equal(AutomationTimeoutHResult, lastAutomationError.HResult);

        COMException nonTimeout = Assert.Throws<COMException>(
            () => TryAutomationQuery<string>(
                () => throw new COMException(
                    "Unexpected UIA failure.",
                    unchecked((int)0x80004005)),
                ref lastAutomationError));
        Assert.Equal(unchecked((int)0x80004005), nonTimeout.HResult);
    }

    [Fact]
    public void FluentShell_UiaPatternsKeyboardFocusAndAxe_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(),
            $"slate-shell-accessibility-{Guid.NewGuid():N}");
        string logDirectory = Path.Combine(testRoot, "logs");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                RunShellAccessibilityGate(testRoot, logDirectory);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!thread.Join(TimeSpan.FromSeconds(120)))
        {
            // The journey is still running, so its teardown has not deleted
            // the log yet: keep it before the timeout is reported. It has a
            // folder of its own, because the journey may fail meanwhile and
            // keep its log under the fact's name.
            PreserveEvidence(
                Path.Combine(nameof(FluentShell_UiaPatternsKeyboardFocusAndAxe_AreClean), "timeout"), logDirectory);
            Assert.Fail("Shell accessibility gate timed out.");
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>The shell gate's fixture vault: a tagged note that embeds
    /// <c>Folder/child</c> and cites <c>@doe</c>, and that child — two
    /// files, so a first scan indexes 2 of 2.</summary>
    private static void WriteShellFixtureVault(string vaultRoot)
    {
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "note.md"),
            "---\ntags:\n  - accessibility\n---\n\n![[Folder/child]]\n\n[@doe]\n\n# Accessible note\n");
        Directory.CreateDirectory(Path.Combine(vaultRoot, "Folder"));
        // Two lines, so the embed preview's two-line read (W7-7 R-8) has a
        // second line for Down to reach.
        File.WriteAllText(
            Path.Combine(vaultRoot, "Folder", "child.md"),
            "# Child note\nSecond line of the child note.\n");
    }

    /// <summary>Starts the production executable on <paramref
    /// name="vaultRoot"/> the way the shell gate always has: its own
    /// single-instance identity, the app log in <paramref
    /// name="logDirectory"/>, and the UIA diagnostics on. A positive
    /// <paramref name="announcementQueueMilliseconds"/> turns on the census
    /// instance's test-only launch switch that holds the status provider
    /// absent that long after the first frame (PR 1's journey).</summary>
    private static Process StartShellProcess(string vaultRoot, string logDirectory, int announcementQueueMilliseconds = 0)
    {
        var startInfo = new ProcessStartInfo(SlateWindowsExe())
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        ShellLaunch.ApplyDeviceState(startInfo);
        startInfo.ArgumentList.Add(vaultRoot);
        startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
            $"slate-accessibility-{Guid.NewGuid():N}";
        startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
        startInfo.Environment["SLATE_UIA_DIAGNOSTICS"] = "1";
        if (announcementQueueMilliseconds > 0)
        {
            startInfo.Environment["SLATE_TEST_ANNOUNCEMENT_QUEUE_MS"] =
                announcementQueueMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return Process.Start(startInfo)
            ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");
    }

    private static void RunShellAccessibilityGate(string testRoot, string logDirectory)
    {
        string vaultRoot = Path.Combine(testRoot, "Accessible Vault");
        WriteShellFixtureVault(vaultRoot);

        Process? process = null;
        GateJourney.Run(nameof(FluentShell_UiaPatternsKeyboardFocusAndAxe_AreClean), logDirectory, () =>
        {
            process = StartShellProcess(vaultRoot, logDirectory);

            if (!Environment.UserInteractive)
            {
                if (string.Equals(
                    Environment.GetEnvironmentVariable("SLATE_REQUIRE_UI_AUTOMATION"),
                    "1",
                    StringComparison.Ordinal))
                {
                    throw new Xunit.Sdk.XunitException(
                        "The W1-1 accessibility gate requires an interactive Windows desktop, " +
                        "but this runner is executing in a non-interactive session.");
                }

                // Session-0 developer sandboxes cannot expose a desktop UIA
                // tree. Still keep the production startup half of this test:
                // the process must survive XAML load and initial vault scan.
                Assert.False(
                    process.WaitForExit(3_000),
                    $"Slate exited during the non-interactive startup smoke. " +
                    $"app log: {ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log"))}");
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));

            // #1107: this journey drives real keystrokes and then asserts
            // keyboard focus, and HasKeyboardFocus is false for every
            // element in a process that does not own the foreground. The
            // palette journey added this when it was written; this one —
            // older, and the place the symptom was actually reported —
            // never had it, so its focus assertions read like product
            // defects whenever anything else took the foreground.
            window.SetForeground();

            AutomationElement workspace = WaitForElement(
                window,
                "WorkspaceView",
                TimeSpan.FromSeconds(30));
            // DS-12 (DSD9): the title is core's, and no note is open yet.
            Assert.Equal("Accessible Vault — Slate", window.Title);
            AssertTrashProgressAbsent(window, automation);
            Assert.NotNull(workspace.FindFirstDescendant(
                automation.ConditionFactory.ByAutomationId("FilesPane")));
            Assert.NotNull(workspace.FindFirstDescendant(
                automation.ConditionFactory.ByAutomationId("ContentPane")));
            Assert.NotNull(workspace.FindFirstDescendant(
                automation.ConditionFactory.ByAutomationId("InspectorPane")));

            AutomationElement scanProgress = WaitForElement(
                window,
                "VaultScanProgress",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.ProgressBar, scanProgress.ControlType);
            Assert.True(scanProgress.Patterns.RangeValue.IsSupported);
            var scanRange = scanProgress.Patterns.RangeValue.Pattern;
            Assert.True(scanRange.IsReadOnly.Value);
            Assert.Equal(0, scanRange.Minimum.Value);
            Assert.True(
                SpinWait.SpinUntil(
                    () => scanRange.Maximum.Value == 2
                        && scanRange.Value.Value == 2,
                    TimeSpan.FromSeconds(10)),
                $"The live scan RangeValue did not settle at 2/2: " +
                $"{scanRange.Value.Value}/{scanRange.Maximum.Value}.");
            Assert.Equal(2, scanRange.Maximum.Value);
            Assert.Equal(2, scanRange.Value.Value);

            AutomationElement sidebarRefresh = WaitForElement(
                window,
                "SidebarRefresh",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Button, sidebarRefresh.ControlType);
            Assert.True(sidebarRefresh.Patterns.Invoke.IsSupported);

            // DS-17 (DSD12): the sort is Sort and group's menu now, and the button's
            // name says the order the combo box said on focus, from core.
            AutomationElement sortAndGroup = WaitForElement(
                window,
                "SidebarSortAndGroup",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Button, sortAndGroup.ControlType);
            Assert.Equal(
                uniffi.slate_uniffi.SlateUniffiMethods.SidebarSortButtonName(uniffi.slate_uniffi.SidebarSortOrder.NameAscending, false),
                sortAndGroup.Name);


            // W7-5 (#1239): a vault that restores no tabs lands its launch
            // focus on the Files tree, never on the empty TabControl (which
            // is not focusable until it has items) — on a row of it, never
            // the bare tree: with no file selected, the first row, unselected
            // (W7-7 PR 4, R-5 as the owner amended it).
            AutomationElement tabs = WaitForElement(
                window,
                "WorkspaceTabs",
                TimeSpan.FromSeconds(10));
            Assert.False(
                tabs.Properties.IsKeyboardFocusable.Value,
                "An empty TabControl must not be keyboard focusable.");
            AssertFilesTreeRegionFocused(
                window,
                automation,
                WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(10)),
                "Opening a vault with no restored tabs did not focus the Files tree.");

            // DS-17: after launch focus is checked, Sort and group's menu: its current
            // order checked, every setting a checkable row, and Escape back to the button.
            AutomationElement nameOrder = OpenSortAndGroupRow(window, automation, "SidebarSort.NameAscending");
            Assert.Equal(ControlType.MenuItem, nameOrder.ControlType);
            Assert.Equal("Name (A to Z)", nameOrder.Name);
            Assert.Equal(ToggleState.On, nameOrder.Patterns.Toggle.Pattern.ToggleState.Value);
            foreach (string automationId in new[]
            {
                "SidebarGroupDates",
                "SidebarShowTags",
                "SidebarDualPaneToggle",
            })
            {
                AutomationElement toggle = WaitForSortRowInOpenMenu(automation, window, automationId);
                Assert.Equal(ControlType.MenuItem, toggle.ControlType);
                Assert.True(
                    toggle.Patterns.Toggle.IsSupported,
                    $"{automationId} does not expose Toggle.");
            }

            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(() => !SortAndGroupIsOpen(window, automation), TimeSpan.FromSeconds(5)),
                "Escape didn't close Sort and group.");
            AssertEventuallyFocused(sortAndGroup, "Escape from Sort and group did not return to its button.");

            AssertActionButtonCensus(
                WaitForElement(window, "SidebarBatchActions", TimeSpan.FromSeconds(10)),
                automation,
                "Add",
                "Move checked to Recycle Bin",
                "Move to…",
                "Remove");
            AssertActionButtonCensus(
                WaitForElement(window, "SidebarFileActions", TimeSpan.FromSeconds(10)),
                automation,
                "Add shortcut",
                "Cancel import",
                "Copy link",
                "Copy path",
                "Delete",
                "Delete folder note",
                "Duplicate",
                "Folder note",
                "Import…",
                "Move to…",
                "New folder",
                "New note",
                "New tab",
                "Open",
                "Pin",
                "Rename",
                "Reveal in File Explorer",
                "Split",
                "Unpin");
            AssertActionButtonCensus(
                WaitForElement(window, "SidebarShortcutsActions", TimeSpan.FromSeconds(10)),
                automation,
                "Remove shortcut");

            AutomationElement filesTree = WaitForElement(
                window,
                "FilesTree",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Tree, filesTree.ControlType);
            AutomationElement noteItem = WaitForTreeItemStartingWith(filesTree, automation, "note.md");
            Assert.True(noteItem.Patterns.SelectionItem.IsSupported);
            noteItem.Patterns.SelectionItem.Pattern.Select();
            AutomationElement editor = WaitForEditor(
                window,
                automation,
                "note.md editor",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Document, editor.ControlType);
            Assert.True(editor.Patterns.Value.IsSupported);
            Assert.True(editor.Properties.IsKeyboardFocusable.Value);
            editor.Focus();
            AssertEventuallyFocused(editor, "The opened note editor could not receive focus.");
            PlaceCaretAtText(editor, "![[Folder/child]]");
            AutomationElement previewMenu = WaitForMenuItem(
                window,
                "EditorMenu",
                "EditorPreviewEmbedMenuItem",
                TimeSpan.FromSeconds(10));
            Assert.True(previewMenu.IsEnabled, "The Preview Embed menu item is disabled.");
            Assert.True(
                previewMenu.Patterns.Invoke.IsSupported,
                "The Preview Embed menu item does not expose Invoke.");
            previewMenu.Patterns.Invoke.Pattern.Invoke();
            AutomationElement? menuInteractionPopover = TryWaitForElement(
                window,
                "EditorInteractionPopover",
                TimeSpan.FromSeconds(10));
            if (menuInteractionPopover is null)
            {
                throw new Xunit.Sdk.XunitException(
                    "The bound Preview Embed menu command did not open the editor " +
                    "interaction popover. " +
                    $"app log: {ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log"))}");
            }
            AutomationElement menuPopoverClose = WaitForElement(
                window,
                "EditorPopoverClose",
                TimeSpan.FromSeconds(10));
            menuPopoverClose.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "EditorInteractionPopover")) is null,
                    TimeSpan.FromSeconds(10)),
                "The menu-opened editor interaction popover did not close.");

            editor.Focus();
            AssertEventuallyFocused(editor, "The editor did not regain focus after menu preview.");
            PlaceCaretAtText(editor, "![[Folder/child]]");
            string editorTextBeforePreview = editor.Patterns.Value.Pattern.Value;
            // W7-7 PR 6 (#1251, R-8; #1278): what a screen reader hears when
            // the preview lands — PR 1's desktop listener (#1244), NVDA's
            // registration shape, registered just before the chord.
            var embedHeard = new ConcurrentQueue<ReceivedNotification>();
            using DesktopNotificationListener embedListener = ListenOnTheDesktop(automation, embedHeard);
            // The journey's first witnessed step: once the launch has settled
            // (contract 40's wave-close evidence), then a quiet second.
            int embedMark = LaunchSettledMark(window, embedHeard, process.Id, Path.Combine(logDirectory, "slate-windows.log"));
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_E);
            AutomationElement? interactionPopover = TryWaitForElement(
                window,
                "EditorInteractionPopover",
                TimeSpan.FromSeconds(10));
            string editorTextAfterPreview = editor.Patterns.Value.Pattern.Value;
            if (!string.Equals(
                    editorTextBeforePreview,
                    editorTextAfterPreview,
                    StringComparison.Ordinal))
            {
                throw new Xunit.Sdk.XunitException(
                    "Ctrl+E changed the editor text instead of invoking Preview Embed. " +
                    $"app log: {ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log"))}");
            }
            if (interactionPopover is null)
            {
                throw new Xunit.Sdk.XunitException(
                    "Ctrl+E did not open the editor interaction popover after the clean " +
                    "menu command path succeeded. " +
                    $"app log: {ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log"))}");
            }
            Assert.True(
                SpinWait.SpinUntil(
                    () => interactionPopover.Name.StartsWith(
                        "Embed preview for",
                        StringComparison.Ordinal),
                    TimeSpan.FromSeconds(10)),
                $"Embed preview did not finish loading: {interactionPopover.Name}");
            // #1278: the landed preview's UIA name is core's sentence for
            // what the embed resolved to (the EmbedPreviewShown rendering),
            // not a host composition.
            Assert.Equal(
                "Embed preview for Folder/child. Embedded note: Folder/child.md.",
                interactionPopover.Name);
            // The landed result is announced, and a screen reader hears
            // core's rendering of it once — the sentence the popover is
            // named with.
            string heardEmbedPreview;
            ListenerOutcome embedOutcome = ListenerOutcome.Failed;
            try
            {
                heardEmbedPreview = AssertHeardEmbedPreviewShown(
                    embedHeard,
                    process.Id,
                    embedMark,
                    Path.Combine(logDirectory, "slate-windows.log"));
                embedOutcome = ListenerOutcome.Completed;
            }
            finally
            {
                WriteAnnouncementEvidence(
                    "embed-preview",
                    RegisteredAfterTheWindow,
                    embedOutcome,
                    HeardFrom(embedHeard, process.Id),
                    embedHeard.Count(notification => notification.ProcessId != process.Id),
                    AnnouncementDiagnostics(Path.Combine(logDirectory, "slate-windows.log")));
            }
            Assert.Equal(heardEmbedPreview, interactionPopover.Name);
            embedListener.Dispose();
            Assert.True(interactionPopover.Properties.IsDialog.Value);
            AutomationElement popoverClose = WaitForElement(
                window,
                "EditorPopoverClose",
                TimeSpan.FromSeconds(10));
            AutomationElement popoverOpenSource = WaitForElement(
                window,
                "EditorPopoverOpenSource",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Button, popoverClose.ControlType);
            Assert.True(popoverClose.Patterns.Invoke.IsSupported);
            AssertEventuallyFocused(
                popoverClose,
                "The embed popover did not focus its Close button.");
            PressKey(VirtualKeyShort.TAB);
            AssertEventuallyFocused(
                popoverOpenSource,
                "Tab from Close did not wrap to Open source.");
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
            AssertEventuallyFocused(
                popoverClose,
                "Shift+Tab from Open source did not wrap to Close.");
            AssertAxeClean(process, "editor-embed-popover");

            // W7-7 (#1251, R-8): the preview text is readable line by line.
            // WPF disables caret navigation in a read-only TextBox that hides
            // its caret, so Down scrolled the host and a reader heard line 1
            // again. Reached by keyboard (Shift+Tab from Close), then the
            // caret line must follow Down through the TextPattern.
            AutomationElement embeddedContent = interactionPopover.FindFirstDescendant(
                automation.ConditionFactory.ByName("Embedded content"))
                ?? throw new Xunit.Sdk.XunitException(
                    "The embed preview has no Embedded content text.");
            Assert.Equal(ControlType.Edit, embeddedContent.ControlType);
            Assert.True(
                embeddedContent.Patterns.Text.IsSupported,
                "The embedded content does not expose TextPattern.");
            bool contentReached = false;
            for (int press = 0; press < 5 && !contentReached; press++)
            {
                PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
                contentReached = SpinWait.SpinUntil(
                    () => embeddedContent.Properties.HasKeyboardFocus.ValueOrDefault,
                    TimeSpan.FromMilliseconds(500));
            }
            Assert.True(
                contentReached,
                "Shift+Tab from Close never reached the embedded content.");
            Assert.Equal("# Child note", CaretLine(embeddedContent));
            PressKey(VirtualKeyShort.DOWN);
            string secondLine = string.Empty;
            Assert.True(
                SpinWait.SpinUntil(
                    () => (secondLine = CaretLine(embeddedContent))
                        == "Second line of the child note.",
                    TimeSpan.FromSeconds(5)),
                $"Down did not move the preview caret to the second line: '{secondLine}'.");
            popoverClose.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "EditorInteractionPopover")) is null,
                    TimeSpan.FromSeconds(10)),
                "The editor interaction popover did not close.");
            AssertEventuallyFocused(
                editor,
                "Closing the embed popover did not return focus to the editor.");
            editor.Focus();
            PlaceCaretAtText(editor, "[@doe]");
            string editorTextBeforeCitation = editor.Patterns.Value.Pattern.Value;
            // W7-7 R-8 (#1251): what a screen reader hears when the popover
            // opens — PR 1's desktop listener (#1244), registered just before
            // the chord, as around Ctrl+E above.
            var citationHeard = new ConcurrentQueue<ReceivedNotification>();
            using DesktopNotificationListener citationListener = ListenOnTheDesktop(automation, citationHeard);
            int citationMark = LaunchSettledMark(window, citationHeard, process.Id, Path.Combine(logDirectory, "slate-windows.log"));
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ENTER);
            AutomationElement citationPopover = WaitForElement(
                window,
                "EditorInteractionPopover",
                TimeSpan.FromSeconds(10));
            Assert.Equal(
                editorTextBeforeCitation,
                editor.Patterns.Value.Pattern.Value);
            Assert.StartsWith(
                "Citation",
                citationPopover.Name,
                StringComparison.Ordinal);
            AutomationElement citationClose = WaitForElement(
                window,
                "EditorPopoverClose",
                TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(
                citationClose,
                "The citation popover did not focus its Close button.");
            AssertAxeClean(process, "editor-citation-popover");
            // W7-7 (#1251, R-8): the popover's name is core's rendering of
            // the same CitationPopoverShown event the activation posts, and
            // Ctrl+Enter delivered that rendering to the listener exactly
            // once, High (ImportantMostRecent under the shared ID).
            uniffi.slate_uniffi.RenderedAnnouncement citationShown = uniffi.slate_uniffi.SlateUniffiMethods.A11yRender(
                new uniffi.slate_uniffi.A11yEvent.CitationPopoverShown("Citation: doe"));
            Assert.Equal(citationShown.Text, citationPopover.Name);
            ListenerOutcome citationOutcome = ListenerOutcome.Failed;
            try
            {
                AwaitHeardSince(
                    citationHeard,
                    process.Id,
                    citationMark,
                    [citationShown],
                    TimeSpan.FromSeconds(10),
                    Path.Combine(logDirectory, "slate-windows.log"));
                citationOutcome = ListenerOutcome.Completed;
            }
            finally
            {
                WriteAnnouncementEvidence(
                    "citation-popover",
                    RegisteredAfterTheWindow,
                    citationOutcome,
                    HeardFrom(citationHeard, process.Id),
                    citationHeard.Count(notification => notification.ProcessId != process.Id),
                    AnnouncementDiagnostics(Path.Combine(logDirectory, "slate-windows.log")));
            }
            citationListener.Dispose();
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "EditorInteractionPopover")) is null,
                    TimeSpan.FromSeconds(10)),
                "Escape did not close the editor interaction popover.");
            AssertEventuallyFocused(
                editor,
                "Escape did not return focus from the popover to the editor.");
            PressKey(VirtualKeyShort.F2);
            AssertEventuallyFocused(
                editor,
                "F2 escaped the editor even though the Files tree did not own focus.");
            noteItem.Focus();
            AssertEventuallyFocused(noteItem, "The note TreeItem could not receive focus.");
            PressKey(VirtualKeyShort.F2);
            AutomationElement renameInput = WaitForElement(
                window,
                "SidebarMutationName",
                TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(
                renameInput,
                "F2 from the Files tree did not focus the rename field.");
            Assert.Equal("note.md", renameInput.Patterns.Value.Pattern.Value);
            PressKey(VirtualKeyShort.ESCAPE);
            AutomationElement folderItem = WaitForTreeItemStartingWith(filesTree, automation, "Folder");
            Assert.True(folderItem.Patterns.ExpandCollapse.IsSupported);
            var folderExpansion = folderItem.Patterns.ExpandCollapse.Pattern;
            folderItem.Focus();
            folderExpansion.Expand();
            _ = WaitForNamedElement(
                window,
                automation,
                "child.md, file",
                TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => folderExpansion.ExpandCollapseState.Value == ExpandCollapseState.Expanded,
                    TimeSpan.FromSeconds(5)),
                "The folder did not expose the expanded UIA state.");
            AssertEventuallyFocused(
                folderItem,
                "Expanding the folder through UIA moved focus away from its TreeItem.");
            folderExpansion.Collapse();
            Assert.True(
                SpinWait.SpinUntil(
                    () => folderExpansion.ExpandCollapseState.Value == ExpandCollapseState.Collapsed,
                    TimeSpan.FromSeconds(5)),
                "The folder did not expose the collapsed UIA state.");

            folderItem.Focus();
            PressKey(VirtualKeyShort.RIGHT);
            _ = WaitForNamedElement(
                window,
                automation,
                "child.md, file",
                TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => folderExpansion.ExpandCollapseState.Value == ExpandCollapseState.Expanded,
                    TimeSpan.FromSeconds(5)),
                "Right Arrow did not expose the expanded UIA state.");
            AssertEventuallyFocused(
                folderItem,
                "Right Arrow expansion moved focus away from its TreeItem.");
            PressKey(VirtualKeyShort.LEFT);
            Assert.True(
                SpinWait.SpinUntil(
                    () => folderExpansion.ExpandCollapseState.Value == ExpandCollapseState.Collapsed,
                    TimeSpan.FromSeconds(5)),
                "Left Arrow did not expose the collapsed UIA state.");

            AutomationElement sidebarFilter = WaitForElement(
                window,
                "SidebarFilter",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Edit, sidebarFilter.ControlType);
            Assert.True(sidebarFilter.Patterns.Value.IsSupported);
            sidebarFilter.Patterns.Value.Pattern.SetValue("note");
            AutomationElement filterResults = WaitForElement(
                window,
                "SidebarFilterResults",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.List, filterResults.ControlType);
            Assert.True(filterResults.Patterns.Selection.IsSupported);
            Assert.True(
                SpinWait.SpinUntil(
                    () => filterResults.FindAllDescendants(
                        automation.ConditionFactory.ByControlType(ControlType.ListItem)).Length > 0,
                    TimeSpan.FromSeconds(10)),
                "The asynchronous sidebar filter did not publish a result.");
            // W7-7 PR 3 (#1246, R-4): a result row is named as the Files
            // tree names it; unnamed, NVDA read
            // "SlateWindows.FileTreeNodeViewModel, not selected, 1 of 2".
            // No axe scan runs while the filter is up, so the census runs
            // here directly.
            Assert.Contains(
                filterResults.FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.ListItem)),
                result => result.Name.StartsWith("note", StringComparison.OrdinalIgnoreCase)
                    && result.Name.EndsWith(", file", StringComparison.Ordinal));
            AssertItemNamesAreSpeakable(process, "sidebar-filter-results");
            sidebarFilter.Patterns.Value.Pattern.SetValue(string.Empty);

            // DS-17: Show tag tree is a checkable row of Sort and group now.
            AutomationElement tagToggle = OpenSortAndGroupRow(window, automation, "SidebarShowTags");
            Assert.Equal("Show tag tree", tagToggle.Name);
            Assert.True(tagToggle.Patterns.Toggle.IsSupported);
            tagToggle.Patterns.Toggle.Pattern.Toggle();
            Assert.True(
                SpinWait.SpinUntil(() => !SortAndGroupIsOpen(window, automation), TimeSpan.FromSeconds(5)),
                "Toggling Show tag tree didn't close Sort and group.");
            AutomationElement tagTree = WaitForElement(
                window,
                "SidebarTagTree",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Tree, tagTree.ControlType);
            AutomationElement tagItem = WaitForNamedElement(
                tagTree,
                automation,
                "accessibility, 1 file",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.TreeItem, tagItem.ControlType);
            Assert.True(tagItem.Patterns.SelectionItem.IsSupported);

            tabs = WaitForElement(
                window,
                "WorkspaceTabs",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Tab, tabs.ControlType);
            Assert.True(tabs.Patterns.Selection.IsSupported);
            AutomationElement tab = tabs.FindFirstDescendant(
                automation.ConditionFactory.ByControlType(ControlType.TabItem))
                ?? throw new Xunit.Sdk.XunitException("Workspace TabItem is absent.");
            Assert.True(tab.Patterns.SelectionItem.IsSupported);
            Assert.Contains("note", tab.Name, StringComparison.OrdinalIgnoreCase);
            editor.Patterns.Value.Pattern.SetValue("# Changed through UIA\n");
            Assert.True(
                SpinWait.SpinUntil(
                    () => tab.Name.EndsWith(", unsaved changes", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(10)),
                "The dirty tab did not expose its unsaved state in its accessible name.");
            editor.Focus();
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_S);
            Assert.True(
                SpinWait.SpinUntil(
                    () => !tab.Name.Contains("unsaved changes", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(10)),
                "The saved tab retained a stale unsaved accessible name.");

            AutomationElement rightPaneLeaves = WaitForElement(
                window,
                "RightPaneLeaves",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.List, rightPaneLeaves.ControlType);
            Assert.True(rightPaneLeaves.Patterns.Selection.IsSupported);
            // DS-16 (DSD8): the strip holds five, the graph inspector's last (W6-2 PR E,
            // Term I1), and More panels the other twelve.
            Assert.Equal(
                5,
                rightPaneLeaves.FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.ListItem)).Length);
            Assert.Equal(
                "More panels",
                WaitForElement(window, "RightPaneMorePanels", TimeSpan.FromSeconds(10)).Name);

            AutomationElement splitRight = WaitForMenuItem(
                window,
                "WorkspaceMenu",
                "SplitRightMenuItem",
                TimeSpan.FromSeconds(10));
            Assert.True(splitRight.IsEnabled);
            foreach (string editorCommand in new[]
            {
                "EditorActivateMenuItem",
                "EditorPreviewEmbedMenuItem",
                "EditorToggleSpellCheckMenuItem",
                "EditorZoomInMenuItem",
                "EditorZoomOutMenuItem",
                "EditorActualSizeMenuItem",
            })
            {
                AutomationElement item = WaitForMenuItem(
                    window,
                    "EditorMenu",
                    editorCommand,
                    TimeSpan.FromSeconds(10));
                Assert.Equal(ControlType.MenuItem, item.ControlType);
                Assert.True(item.Patterns.Invoke.IsSupported);
            }
            Assert.True(splitRight.Patterns.Invoke.IsSupported);
            splitRight.Patterns.Invoke.Pattern.Invoke();
            Assert.True(SpinWait.SpinUntil(
                () => window.FindAllDescendants(
                    automation.ConditionFactory.ByAutomationId("WorkspaceTabs")).Length == 2,
                TimeSpan.FromSeconds(10)),
                "Split Right did not expose two navigable TabControls.");
            AutomationElement[] splitTabs = window.FindAllDescendants(
                automation.ConditionFactory.ByAutomationId("WorkspaceTabs"));
            AutomationElement splitHandle = WaitForElement(
                window,
                "WorkspaceSplitHandle",
                TimeSpan.FromSeconds(10));
            Assert.Single(window.FindAllDescendants(
                automation.ConditionFactory.ByAutomationId("WorkspaceSplitHandle")));
            Assert.Contains("Resize editor panes", splitHandle.Name, StringComparison.Ordinal);
            Assert.True(splitHandle.Properties.IsKeyboardFocusable.Value);
            splitHandle.Focus();
            AssertEventuallyFocused(
                splitHandle,
                "The recursive split resize handle could not receive keyboard focus.");
            PressKey(VirtualKeyShort.RIGHT);
            AssertEventuallyFocused(
                splitHandle,
                "Arrow-key resizing unexpectedly moved focus off the split handle.");
            AutomationElement leftEditor = splitTabs[0].FindFirstDescendant(
                automation.ConditionFactory.ByControlType(ControlType.Document))
                ?? throw new Xunit.Sdk.XunitException("The left split editor is absent.");
            AutomationElement rightEditor = splitTabs[1].FindFirstDescendant(
                automation.ConditionFactory.ByControlType(ControlType.Document))
                ?? throw new Xunit.Sdk.XunitException("The right split editor is absent.");
            rightEditor.Focus();
            AssertEventuallyFocused(rightEditor, "The right split editor could not receive focus.");
            if (ChordIsDeliverable(
                NativeHotkey.ModControl | NativeHotkey.ModAlt, 0x25 /* VK_LEFT */))
            {
                Keyboard.TypeSimultaneously(
                    VirtualKeyShort.CONTROL,
                    VirtualKeyShort.ALT,
                    VirtualKeyShort.LEFT);
                AssertEventuallyFocused(
                    leftEditor,
                    "Ctrl+Alt+Left changed the model but did not move keyboard "
                    + "focus to the left editor.");
            }
            else
            {
                SkipStolenChordLeg("Ctrl+Alt+Left");
            }

            AssertAxeClean(process, "workspace");

            AutomationElement quickOpen = WaitForMenuItem(
                window,
                "FileMenu",
                "QuickOpenMenuItem",
                TimeSpan.FromSeconds(10));
            Assert.True(quickOpen.Patterns.Invoke.IsSupported);
            sidebarFilter.Focus();
            AssertEventuallyFocused(sidebarFilter, "The sidebar filter could not receive focus.");
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_O);
            AutomationElement quickSearch = WaitForElement(
                window,
                "QuickSwitcherSearch",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Edit, quickSearch.ControlType);
            Assert.True(quickSearch.Patterns.Value.IsSupported);
            AutomationElement quickResultsList = WaitForElement(
                window,
                "QuickSwitcherResults",
                TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.List, quickResultsList.ControlType);
            AutomationElement? quickResult = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        quickResult = quickResultsList.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(ControlType.ListItem))
                            .FirstOrDefault();
                        return quickResult is not null;
                    },
                    TimeSpan.FromSeconds(10)),
                "Quick Open did not publish its asynchronously ranked results.");
            Assert.False(string.IsNullOrWhiteSpace(quickResult!.Name));
            Assert.False(string.IsNullOrWhiteSpace(quickResult.HelpText));
            Assert.False(string.IsNullOrWhiteSpace(quickResultsList.ItemStatus));
            AssertEventuallyFocused(
                quickSearch,
                "Quick Open did not move focus to its search field.");
            Assert.False(sidebarFilter.IsEnabled);
            Assert.False(tabs.IsEnabled);
            AssertAxeClean(process, "quick-open");

            AutomationElement closeQuick = WaitForElement(
                window,
                "QuickSwitcherClose",
                TimeSpan.FromSeconds(10));
            Assert.True(closeQuick.Patterns.Invoke.IsSupported);
            PressKey(VirtualKeyShort.TAB);
            AssertEventuallyFocused(
                closeQuick,
                "Tab did not remain inside Quick Open or reach its Close button.");
            PressKey(VirtualKeyShort.ESCAPE);
            AssertQuickSwitcherDisappears(window, automation);
            AssertEventuallyFocused(
                sidebarFilter,
                "Escape did not restore the element focused before Quick Open.");
            Assert.True(sidebarFilter.IsEnabled);

            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_O);
            quickSearch = WaitForElement(
                window,
                "QuickSwitcherSearch",
                TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(
                quickSearch,
                "Quick Open did not refocus search on its second invocation.");
            PressKey(VirtualKeyShort.ENTER);
            AssertQuickSwitcherDisappears(window, automation);
            editor = WaitForEditor(
                window,
                automation,
                "note.md editor",
                TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(
                editor,
                "Committing Quick Open did not focus the destination editor.");

            AutomationElement splitDown = WaitForMenuItem(
                window,
                "WorkspaceMenu",
                "SplitDownMenuItem",
                TimeSpan.FromSeconds(10));
            Assert.True(splitDown.IsEnabled);
            Assert.True(splitDown.Patterns.Invoke.IsSupported);
            splitDown.Patterns.Invoke.Pattern.Invoke();
            Assert.True(SpinWait.SpinUntil(
                () => window.FindAllDescendants(
                    automation.ConditionFactory.ByAutomationId("WorkspaceTabs")).Length == 3,
                TimeSpan.FromSeconds(10)),
                "Split Down did not expose a third navigable TabControl.");
            AutomationElement verticalSplitHandle = WaitForElement(
                window,
                "WorkspaceSplitHandleVertical",
                TimeSpan.FromSeconds(10));
            Assert.Single(window.FindAllDescendants(
                automation.ConditionFactory.ByAutomationId("WorkspaceSplitHandleVertical")));
            Assert.Contains("vertically", verticalSplitHandle.Name, StringComparison.Ordinal);
            Assert.True(verticalSplitHandle.Properties.IsKeyboardFocusable.Value);
            // The workspace and Quick Open states are Axe-scanned above. The
            // split-specific contract is asserted directly here; a third full-tree
            // scan adds runtime and flake exposure without covering another state.

            AutomationElement closeVault = WaitForMenuItem(
                window,
                "FileMenu",
                "CloseVaultMenuItem",
                TimeSpan.FromSeconds(10));
            Assert.True(closeVault.IsEnabled);
            Assert.True(closeVault.Patterns.Invoke.IsSupported);
            closeVault.Patterns.Invoke.Pattern.Invoke();

            AutomationElement welcome = WaitForElement(
                window,
                "WelcomeView",
                TimeSpan.FromSeconds(10));
            AutomationElement openVault = welcome.FindFirstDescendant(
                automation.ConditionFactory.ByAutomationId("OpenVaultButton"))
                ?? throw new Xunit.Sdk.XunitException("Open Vault button is absent from welcome.");
            Assert.True(openVault.IsEnabled);
            Assert.True(openVault.Patterns.Invoke.IsSupported);
            Assert.Contains("Open Vault", openVault.Name, StringComparison.Ordinal);
            // W7-7 PR 3 (#1246): the recents list is shared by every launch
            // of the run (under ShellLaunch.Root, #1331), and a
            // display name another recent vault shares carries the folder
            // that tells it apart (RecentVault.SpokenName, #1311), so the name
            // starts with it.
            Assert.Contains(
                welcome.FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.Button)),
                element => element.Name.StartsWith(
                    "Accessible Vault",
                    StringComparison.Ordinal));

            AssertTrashProgressAbsent(window, automation);
            AssertAxeClean(process, "welcome");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5_000);
                }
            }

            process?.Dispose();
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
        });
    }

    /// <summary>The focused element's identity for a failure message —
    /// which element took focus is the diagnosis, not merely that the
    /// expected one did not.</summary>
    private static string DescribeFocusedElement(UIA3Automation automation)
    {
        try
        {
            AutomationElement? focused = automation.FocusedElement();
            if (focused is null)
            {
                return "(nothing)";
            }

            return $"{focused.Properties.ControlType.ValueOrDefault} "
                + $"name='{focused.Properties.Name.ValueOrDefault}' "
                + $"id='{focused.Properties.AutomationId.ValueOrDefault}' "
                + $"class='{focused.Properties.ClassName.ValueOrDefault}'";
        }
        catch (Exception exception) when (IsTransientUiaFault(exception))
        {
            return $"(unreadable: {exception.GetType().Name})";
        }
    }

    internal static void AssertAxeClean(Process process, string surface)
    {
        // The scan is a snapshot, and a realized-but-unarranged tree item or
        // grid row reads on-screen with a null rectangle for the layout
        // pass's duration: CI failed the Bases journey's first scan that way
        // on W6-2 PR B2's second push (three files-tree items and two grid
        // rows, none of them changed by the push), the class the journey's
        // own later wait already names. Every scan now waits, bounded, for
        // the realized items' rectangles; a scan that still fails after the
        // wait is a defect, not a race.
        WaitForRealizedItemBounds(process);
        // W7-7 PR 3 (#1246, R-4): every scan first proves no item is
        // named by a .NET type name or a record dump — axe has no rule
        // for it, which is how ten surfaces shipped reading one.
        AssertItemNamesAreSpeakable(process, surface);
        var config = Config.Builder.ForProcessId(process.Id).Build();
        var output = ScannerFactory.CreateScanner(config).Scan(null);
        Assert.NotEmpty(output.WindowScanOutputs);
        var allErrors = output.WindowScanOutputs
            .SelectMany(result => result.Errors)
            .ToArray();
        var waived = allErrors.Where(IsFluentCollapsedScrollBarPart).ToArray();
        var errors = allErrors.Except(waived).ToArray();
        WriteAxeEvidence(
            surface,
            output.WindowScanOutputs.Count,
            errors.Select(DescribeAxeError).ToArray(),
            waived.Select(DescribeAxeError).ToArray());
        Assert.True(
            errors.Length == 0,
            string.Join(
                Environment.NewLine,
                errors.Select(error =>
                    $"{error.Rule.ID}: {error.Rule.Description}; " +
                    string.Join(", ", error.Element.Properties))));
    }

    /// <summary>CB-19 (#1783, #1836): a scan of a list that closed under it is
    /// clean, so after a scan with a list open the list must still be open and
    /// its own popup window still there: the one that holds its rows (a
    /// tooltip or a context menu is a popup window too).</summary>
    internal static void AssertTheListIsStillOpen(Window window, AutomationElement combo, string surface)
    {
        Assert.True(
            combo.Patterns.ExpandCollapse.PatternOrDefault?.ExpandCollapseState.ValueOrDefault == ExpandCollapseState.Expanded,
            $"{surface}: the list closed during the scan, so the scan did not see it open.");
        (string[] names, AutomationElement[]? rows, List<string> found) = TheListsPopupRows(window, combo);
        Assert.True(
            rows is not null && names.Length > 0,
            $"{surface}: the list says it is open and no popup window holds its rows "
            + $"[{string.Join(", ", names.Select(name => "'" + name + "'"))}]; the popups found hold "
            + $"{(found.Count == 0 ? "nothing" : string.Join(" and ", found))}.");
    }

    /// <summary>The rows of the combo box's own popup window: the popup whose
    /// rows have the combo box's own rows' names, in order. Also the combo
    /// box's own row names and what every popup found holds, for a
    /// message.</summary>
    private static (string[] Names, AutomationElement[]? Rows, List<string> Found) TheListsPopupRows(Window window, AutomationElement combo)
    {
        var conditions = window.Automation.ConditionFactory;
        string[] names = [.. combo.FindAllChildren(conditions.ByControlType(ControlType.ListItem))
            .Select(row => row.Properties.Name.ValueOrDefault ?? string.Empty)];
        AutomationElement[] popups = window.FindAllDescendants(
            conditions.ByClassName("Popup").And(conditions.ByControlType(ControlType.Window)));
        var found = new List<string>();
        AutomationElement[]? rows = null;
        foreach (AutomationElement popup in popups)
        {
            AutomationElement[] items = popup.FindAllDescendants(conditions.ByControlType(ControlType.ListItem));
            string[] itemNames = [.. items.Select(row => row.Properties.Name.ValueOrDefault ?? string.Empty)];
            found.Add("[" + string.Join(", ", itemNames.Select(name => "'" + name + "'")) + "]");
            if (rows is null && itemNames.SequenceEqual(names, StringComparer.Ordinal))
            {
                rows = items;
            }
        }

        return (names, rows, found);
    }

    /// <summary>CB-19 (#1783, #1836): WPF publishes an open combo box's rows
    /// twice, under the combo box and under the open list's own window, and a
    /// client that walks or hit-tests the popup reads the second copy. The
    /// popup is the one whose rows have the combo box's own rows' names, in
    /// order (a tooltip or a context menu is a popup window too). It has at
    /// least one row and as many as the combo box; row i says it is i + 1 of
    /// n, and so does the combo box's own row i.</summary>
    internal static void AssertOpenListRowsSayTheirPlace(Window window, AutomationElement combo)
    {
        var conditions = window.Automation.ConditionFactory;
        AutomationElement[] own = combo.FindAllChildren(conditions.ByControlType(ControlType.ListItem));
        (string[] names, AutomationElement[]? rows, List<string> found) = TheListsPopupRows(window, combo);
        string comboName = combo.Properties.Name.ValueOrDefault ?? string.Empty;
        Assert.True(
            rows is not null,
            $"'{comboName}': no popup window holds the list's rows [{string.Join(", ", names.Select(name => "'" + name + "'"))}]; "
            + $"the popups found hold {(found.Count == 0 ? "nothing" : string.Join(" and ", found))}.");
        Assert.True(own.Length > 0, $"'{comboName}': the open list has no rows.");
        Assert.Equal(own.Length, rows!.Length);
        var wrong = new List<string>();
        for (int index = 0; index < rows.Length; index++)
        {
            foreach ((string copy, AutomationElement row) in new[] { ("the popup's", rows[index]), ("the combo box's", own[index]) })
            {
                int position = row.Properties.PositionInSet.ValueOrDefault;
                int size = row.Properties.SizeOfSet.ValueOrDefault;
                if (position != index + 1 || size != rows.Length)
                {
                    wrong.Add($"{copy} '{names[index]}' says {position} of {size}, not {index + 1} of {rows.Length}");
                }
            }
        }

        Assert.True(
            wrong.Count == 0,
            $"'{comboName}': rows that do not say their place:\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>Wait, bounded, until every on-screen TreeItem and DataItem
    /// of the process's main window has a non-empty bounding rectangle —
    /// the layout has arranged what it realized — before an axe scan.</summary>
    private static void WaitForRealizedItemBounds(Process process)
    {
        using var automation = new UIA3Automation();
        Window? window = automation
            .GetDesktop()
            .FindFirstChild(automation.ConditionFactory.ByProcessId(process.Id))
            ?.AsWindow();
        if (window is null)
        {
            return;
        }
        _ = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    return window
                        .FindAllDescendants(automation.ConditionFactory
                            .ByControlType(ControlType.TreeItem)
                            .Or(automation.ConditionFactory.ByControlType(ControlType.DataItem)))
                        .All(item =>
                            item.Properties.IsOffscreen.ValueOrDefault
                            || !item.Properties.BoundingRectangle.ValueOrDefault.IsEmpty);
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return false;
                }
            },
            TimeSpan.FromSeconds(10));
    }

    /// <summary>The control types NVDA announces by Name on a focus move or
    /// a list walk — where WPF's <c>ToString()</c> fallback surfaced in the
    /// 2026-09-22 pass (record F3).</summary>
    private static readonly ControlType[] NamedItemControlTypes =
    [
        ControlType.ListItem,
        ControlType.DataItem,
        ControlType.TreeItem,
        ControlType.ComboBox,
        ControlType.Custom,
        ControlType.Group,
        ControlType.MenuItem,
    ];

    /// <summary>A .NET type name as <c>ToString()</c> prints one: ROOTED in a
    /// namespace this app's types come from, then dotted or <c>+</c>-nested
    /// identifiers, ANY of them with a generic arity
    /// ("System.Collections.Generic.Dictionary`2+Enumerator[…]",
    /// "SlateWindows.Outer`1+Inner`1[…]" — codex PR 3 round 2), ending in a
    /// type: a PascalCase segment, or one a generic arity or bracketed element
    /// or argument types follow — "SlateWindows.Panels.PropertyRowViewModel",
    /// "System.String[]" (a markdown table row's). The root is the
    /// discriminator, not the spelling (codex PR 3 round 1): spec §4.2's
    /// <c>^[A-Za-z_]\w*(\.[A-Za-z_]\w*)+$</c> matched "note.md", and a
    /// lexical narrowing (a capitalised last segment) alone still flagged
    /// dotted user content — "README.MD", "Part.One", "Smith.Jones". The
    /// PascalCase tail then keeps a root-led file name speakable ("System.md",
    /// "SlateWindows.note.md" — round 2). The roots are those the shell's
    /// sources import, plus the conformance host's.</summary>
    private static readonly Regex TypeNamePattern = new(
        @"^(?:SlateWindows|GridConformanceHost|System|Microsoft|ICSharpCode|uniffi|Svg|SkiaSharp|WpfMath)(?:`\d+)?"
        + @"(?:[.+][A-Za-z_]\w*(?:`\d+)?)*"
        + @"[.+](?:[A-Z]\w*(?:`\d+)?(?:\[.*\])?|[A-Za-z_]\w*(?:`\d+(?:\[.*\])?|\[.*\]))$",
        RegexOptions.CultureInvariant);

    /// <summary>A C# record's synthesized <c>ToString()</c>, the WHOLE name:
    /// "RecentVault { Path = …, LastOpenedMs = … }" (spec §4.2), its type
    /// name namespace- or nesting-qualified or not
    /// ("SlateWindows.Foo.BarRow { Name = value }"), and ending at the
    /// dump's closing brace — a user's file named "Plan { owner = Alice }.md"
    /// is no dump (codex PR 3 round 2) — across lines too: a rendering that
    /// breaks its members over lines is still a dump (the spec review,
    /// round 21).</summary>
    private static readonly Regex RecordDumpPattern = new(
        @"^[\w.+]+\s\{\s.*\s=\s.*\s\}$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>The census's verdict on one name — a pure function, pinned
    /// both ways by <see cref="ItemNameCensusTests"/>.</summary>
    internal static bool IsUnspeakableItemName(string? name) =>
        !string.IsNullOrEmpty(name)
        && (TypeNamePattern.IsMatch(name) || RecordDumpPattern.IsMatch(name));

    /// <summary>The census's verdict on one element: its name, unless the
    /// element itself proves the name is a file's label (codex PR 3 round 4,
    /// AR-20). Quick Open names a note by its extension-stripped file name
    /// and publishes the note's vault path as the row's HelpText, so a legal
    /// note titled "System.String" or "Plan { owner = Alice }" reads as the
    /// shapes the census hunts. A name that equals the extension-stripped
    /// file name its own HelpText carries is that file's label and is
    /// spared; a real ToString leak never equals its row's file name, so it
    /// is still caught. Pinned both ways by <see cref="ItemNameCensusTests"/>.</summary>
    internal static bool IsUnspeakableItemName(string? name, string? helpText) =>
        IsUnspeakableItemName(name) && !IsLabelOfItsOwnFile(name!, helpText);

    /// <summary>Whether <paramref name="name"/> is the label of the file
    /// <paramref name="helpText"/> names: the help text is a path whose last
    /// segment has an extension, and the name is that segment with its
    /// extension stripped, exactly.</summary>
    internal static bool IsLabelOfItsOwnFile(string name, string? helpText)
    {
        if (string.IsNullOrWhiteSpace(helpText))
        {
            return false;
        }
        string file = helpText[(helpText.LastIndexOfAny(['/', '\\']) + 1)..];
        int dot = file.LastIndexOf('.');
        return dot > 0
            && dot < file.Length - 1
            && string.Equals(file[..dot], name, StringComparison.Ordinal);
    }

    /// <summary>
    /// W7-7 PR 3 (#1246, contract R-4): no element of the process that
    /// NVDA names an item by carries a .NET type name or a record dump.
    /// <see cref="AssertAxeClean"/> runs it before every scan, so every
    /// journey runs it; journeys also call it at states no scan sees (a
    /// filter's results, an open sheet). A ComboBox is also judged by
    /// what NVDA reads as its VALUE — the selected item's name, which
    /// exists while the drop-down's containers do not, and must not be
    /// EMPTY either (codex PR 3 round 1) — and its Value when editable. A
    /// name that is a bare identifier ("NameAscending", an enum's
    /// ToString) is neither shape: the journeys pin each combo's exact
    /// selected name. A failure names each element by its path.
    /// </summary>
    internal static void AssertItemNamesAreSpeakable(Process process, string surface)
    {
        using var automation = new UIA3Automation();
        string[] offenders = [];
        Exception? lastFault = null;
        bool read = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    offenders = UnspeakableItemNames(automation, process);
                    return true;
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    // An element that left the tree mid-walk: re-read the
                    // whole state rather than judge half of it.
                    lastFault = exception;
                    return false;
                }
            },
            TimeSpan.FromSeconds(15));
        Assert.True(
            read,
            $"{surface}: the item-name census could not read the tree: {lastFault?.Message}");
        Assert.True(
            offenders.Length == 0,
            $"{surface}: items named by a .NET type name or a record dump, or a selected "
            + "combo item with no name (R-4, #1246):"
            + Environment.NewLine + "  "
            + string.Join(Environment.NewLine + "  ", offenders));
    }

    /// <summary>What the census judges: the named items of every window of the process,
    /// an open menu's popup among them.</summary>
    private static IEnumerable<AutomationElement> NamedItems(UIA3Automation automation, Process process)
    {
        var factory = automation.ConditionFactory;
        var condition = new FlaUI.Core.Conditions.OrCondition(
            NamedItemControlTypes.Select(type => (FlaUI.Core.Conditions.ConditionBase)factory.ByControlType(type)).ToArray());
        return automation.GetDesktop()
            .FindAllChildren(factory.ByProcessId(process.Id))
            .SelectMany(window => window.FindAllDescendants(condition));
    }

    private static string[] UnspeakableItemNames(UIA3Automation automation, Process process)
    {
        var offenders = new List<string>();
        foreach (AutomationElement element in NamedItems(automation, process))
        {
            string? name = element.Properties.Name.ValueOrDefault;
            // The HelpText is read only for a name the patterns flag.
            if (IsUnspeakableItemName(name)
                && IsUnspeakableItemName(name, element.Properties.HelpText.ValueOrDefault))
            {
                offenders.Add(ElementPath(automation, element));
            }
            if (element.Properties.ControlType.ValueOrDefault != ControlType.ComboBox)
            {
                continue;
            }
            if (element.Patterns.Selection.PatternOrDefault is { } selection)
            {
                foreach (AutomationElement selected in selection.Selection.ValueOrDefault ?? [])
                {
                    // A transient fault here propagates: the whole
                    // state is re-read, never judged as "no name".
                    string? value = selected.Properties.Name.ValueOrDefault;
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        offenders.Add($"{ElementPath(automation, element)} → a selected item with no name");
                    }
                    else if (IsUnspeakableItemName(value)
                        && IsUnspeakableItemName(value, selected.Properties.HelpText.ValueOrDefault))
                    {
                        offenders.Add($"{ElementPath(automation, element)} → selected item '{value}'");
                    }
                }
            }
            if (element.Patterns.Value.PatternOrDefault is { } valuePattern
                && valuePattern.Value.ValueOrDefault is { } text
                && IsUnspeakableItemName(text))
            {
                offenders.Add($"{ElementPath(automation, element)} → value '{text}'");
            }
        }
        return [.. offenders];
    }

    /// <summary>"Window 'Slate' › Pane 'Workspace' [WorkspaceView] › …"
    /// through the control view, root first.</summary>
    private static string ElementPath(UIA3Automation automation, AutomationElement element)
    {
        var walker = automation.TreeWalkerFactory.GetControlViewWalker();
        var segments = new List<string>();
        for (AutomationElement? node = element; node is not null && segments.Count < 24; node = walker.GetParent(node))
        {
            string? id = node.Properties.AutomationId.ValueOrDefault;
            segments.Add(
                $"{node.Properties.ControlType.ValueOrDefault} '{node.Properties.Name.ValueOrDefault}'"
                + (string.IsNullOrEmpty(id) ? string.Empty : $" [{id}]"));
            if (node.Properties.ControlType.ValueOrDefault == ControlType.Window)
            {
                break;
            }
        }
        segments.Reverse();
        return string.Join(" › ", segments);
    }

    private static object DescribeAxeError(Axe.Windows.Automation.ScanResult error) => new
    {
        ruleId = error.Rule.ID,
        description = error.Rule.Description,
        elementProperties = error.Element.Properties
            .Select(property => property.ToString())
            .ToArray(),
    };

    /// <summary>
    /// The ONE recorded axe waiver (#1115): the Fluent theme's scrollbar
    /// collapses to a ~4 px overlay until hovered, and its track/arrow
    /// RepeatButtons (PageUp/PageDown/LineUp/LineDown) then measure
    /// below the 25 px² floor of <c>BoundingRectangleSizeReasonable</c>
    /// whenever the scan catches the collapsed state — a geometric
    /// verdict on a mouse-only, non-focusable part that is not an AT
    /// stop, and one that depends on scan timing and display geometry
    /// (measured: the FluentShell journey failed 2/3 then 3/3 locally
    /// on the committed tree, green on CI by luck). Scoped to exactly
    /// that element shape: the rule, the RepeatButton class, the
    /// scrollbar part ids. Everything else the rule reports still
    /// fails. Waived findings are RECORDED in the evidence artifact, so
    /// the standing NVDA/JAWS field pass can revisit the call with what
    /// users actually experience; if that pass finds the collapsed bar
    /// matters, the fix is app-wide (keep Fluent's bars expanded), not
    /// a wider waiver.
    /// </summary>
    private static bool IsFluentCollapsedScrollBarPart(Axe.Windows.Automation.ScanResult error) =>
        IsFluentCollapsedScrollBarPart(
            error.Rule.ID.ToString(),
            ElementProperty(error, "ClassName"),
            ElementProperty(error, "AutomationId"));

    /// <summary>The waiver decision over the three properties that carry
    /// it — a pure function so both directions are testable without
    /// synthesizing a scan (<see cref="AxeWaiverTests"/>). Comparisons
    /// are ordinal-ignore-case: UIA property casing is the provider's,
    /// not ours, and the waiver must neither widen nor narrow on it.</summary>
    internal static bool IsFluentCollapsedScrollBarPart(
        string? ruleId, string? className, string? automationId)
    {
        if (!string.Equals(
                ruleId, "BoundingRectangleSizeReasonable", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(className, "RepeatButton", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return automationId is not null
            && (string.Equals(automationId, "PageUp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(automationId, "PageDown", StringComparison.OrdinalIgnoreCase)
                || string.Equals(automationId, "LineUp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(automationId, "LineDown", StringComparison.OrdinalIgnoreCase));
    }

    private static string? ElementProperty(Axe.Windows.Automation.ScanResult error, string name) =>
        error.Element.Properties.TryGetValue(name, out string? value) ? value : null;

    private static void WriteAxeEvidence(
        string surface,
        int windowCount,
        object[] errors,
        object[] waived)
    {
        string? directory = Environment.GetEnvironmentVariable(
            "SLATE_ACCESSIBILITY_EVIDENCE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        var evidence = new
        {
            // Schema 2 (#1115): `waived` records the findings the one
            // scoped waiver set aside — the collapsed-state Fluent
            // scrollbar parts — so the field pass can review them.
            schemaVersion = 2,
            surface,
            recordedAtUtc = DateTimeOffset.UtcNow,
            sourceRevision = Environment.GetEnvironmentVariable("GITHUB_SHA"),
            operatingSystem = Environment.OSVersion.VersionString,
            dotnetRuntime = Environment.Version.ToString(),
            userInteractive = Environment.UserInteractive,
            scannedWindowCount = windowCount,
            outcome = errors.Length == 0 ? "pass" : "fail",
            errors,
            waived,
        };
        string path = Path.Combine(directory, $"axe-{surface}.json");
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(
                evidence,
                new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// W3-1 identity contract (`w3_spec.md` §W3-1): the W-E7 AT-idiom
    /// layers — an NVDA add-on appModule keyed on the executable name,
    /// JAWS scripts keyed on the window — depend on the exe name, the
    /// main-window AutomationId, and the reading-surface AutomationId.
    /// All three are externally-dependable API (recorded in
    /// `w_c_matrix.md`); renaming any of them breaks shipped AT
    /// configuration. (The WPF HWND class name is per-process
    /// randomized and is deliberately NOT part of the contract.)
    /// </summary>
    [Fact]
    public void ReadingIdentityContract_ExeWindowAndSurfaceIds_AreStable()
    {
        // The exe-name half of the contract holds in every session type.
        Assert.Equal("SlateWindows.exe", Path.GetFileName(SlateWindowsExe()));

        string testRoot = Path.Combine(
            Path.GetTempPath(),
            $"slate-identity-contract-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Identity Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "note.md"),
            "# Identity note\n\nBody text.\n\n$$x^2 + 1$$\n\n"
                + "```mermaid\nflowchart LR\nA --> B\n```\n");

        Process? process = null;
        GateJourney.Run(nameof(ReadingIdentityContract_ExeWindowAndSurfaceIds_AreStable), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-identity-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "identity-contract"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            Assert.Equal("Slate.MainWindow", window.AutomationId);
            Assert.Equal(
                "SlateWindows",
                Process.GetProcessById(process.Id).ProcessName);
            // R-4 (#1246; codex PR 3 round 8): the runtime item-name census at
            // this journey's representative state.
            AssertItemNamesAreSpeakable(process, "reading-identity");

            // Open the note, toggle reading mode through the bound menu
            // command, and require the ReadingSurface AutomationId.
            AutomationElement filesTree = WaitForElement(
                window, "FilesTree", TimeSpan.FromSeconds(30));
            AutomationElement noteItem = WaitForTreeItemStartingWith(filesTree, automation, "note.md");
            noteItem.Patterns.SelectionItem.Pattern.Select();
            WaitForEditor(
                window, automation, "note.md editor", TimeSpan.FromSeconds(10));

            AutomationElement toggleReading = WaitForMenuItem(
                window,
                "EditorMenu",
                "EditorToggleReadingModeMenuItem",
                TimeSpan.FromSeconds(10));
            toggleReading.Patterns.Invoke.Pattern.Invoke();

            AutomationElement surface = WaitForElement(
                window, "ReadingSurface", TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Document, surface.ControlType);
            Assert.True(
                surface.Patterns.Text.IsSupported,
                "ReadingSurface does not expose the Text pattern.");

            // W3-2 external verification (round-1 [high]): the MathML
            // convention property must be readable CROSS-PROCESS from
            // the production app with ZERO app cooperation — this test
            // registers the same GUID client-side exactly as NVDA does
            // (ids are process-local; the GUID is the wire key) and
            // reads the value off the math element's peer. The test
            // project deliberately never links the app assembly.
            int mathMlPropertyId = RegisterMathMlPropertyAsClient();
            AutomationElement? math = null;
            // The math arrives with the note's FIRST projection, which no
            // longer waits for the note's diagram (WB-20, #1317: the diagram
            // completes its placeholder later), so the ordinary budget holds.
            // A failure carries the reading pipeline's census trace: where
            // the projection stopped.
            if (!SpinWait.SpinUntil(
                    () =>
                    {
                        math = window.FindFirstDescendant(
                            cf => cf.ByLocalizedControlType("math"));
                        return math is not null;
                    },
                    TimeSpan.FromSeconds(30)))
            {
                string diag = ReadSharedLog(Path.Combine(logDirectory, "slate-census-diag.log"));
                Assert.Fail(
                    "no element with localized control type 'math' appeared\n"
                    + $"census diag: {(diag.Length <= 2500 ? diag : diag[^2500..])}");
            }
            var native = (FlaUI.UIA3.UIA3FrameworkAutomationElement)
                math!.FrameworkAutomationElement;
            object? mathMl = native.NativeElement.GetCurrentPropertyValue(
                mathMlPropertyId);
            Assert.True(
                mathMl is string { Length: > 0 } markup
                    && markup.TrimStart().StartsWith("<math", StringComparison.Ordinal),
                $"MathML property value: {mathMl ?? "<null>"}");

            // W3-3 external verification: the diagram element's Name
            // — the canonical structured description, the ENTIRE
            // primary AT surface for diagrams — is readable
            // cross-process from the production app. Standard UIA
            // Name, no custom registration: what NVDA and JAWS speak
            // on focus is exactly what this asserts.
            // WB-20 (#1317): the diagram arrives after the text, completing
            // its "Diagram, rendering" placeholder in place — a cold
            // runner's first mermaid render keeps the 300 s bound.
            AutomationElement? diagram = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        diagram = window.FindFirstDescendant(
                            cf => cf.ByLocalizedControlType("diagram"));
                        return diagram?.Name == "Flowchart with 1 step.";
                    },
                    TimeSpan.FromSeconds(300)),
                $"no diagram named by its description appeared (last: {diagram?.Name ?? "<none>"})");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5_000);
                }
            }

            process?.Dispose();
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>W7-1: usable semantic ranges and ordered events through real UIA.</summary>
    [Fact]
    public void EditorTextPattern_SemanticAttributesUnitsAndEvents_AreClean()
    {
        string testRoot = Path.Combine(Path.GetTempPath(), $"slate-editor-semantics-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        string fixture = GateFile.ReadFixture("fixtures", "editor_semantics.md");
        File.WriteAllText(Path.Combine(vaultRoot, "note.md"), fixture);
        Process? process = null;
        GateJourney.Run(nameof(EditorTextPattern_SemanticAttributesUnitsAndEvents_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] = $"slate-editor-semantics-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo) ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");
            if (!HasInteractiveDesktop(process, "Editor semantics")) { return; }
            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(process, automation, Path.Combine(logDirectory, "slate-windows.log"), TimeSpan.FromSeconds(30));
            AutomationElement files = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(30));
            AutomationElement note = WaitForTreeItemStartingWith(files, automation, "Semantic editor fixture");
            note.Patterns.SelectionItem.Pattern.Select();
            AutomationElement editor = WaitForEditor(window, automation, "note.md editor", TimeSpan.FromSeconds(15));
            var text = editor.Patterns.Text.Pattern;
            var document = text.DocumentRange;
            Assert.Equal(fixture, document.GetText(-1));
            var attributes = automation.TextAttributeLibrary;
            var heading = document.FindText("Heading two", false, false);
            Assert.NotNull(heading);
            Assert.Equal(70002, heading.GetAttributeValue(attributes.StyleId));
            Assert.Equal("Heading 2", heading.GetAttributeValue(attributes.StyleName));
            var link = document.FindText("Website", false, false);
            Assert.NotNull(link);
            Assert.Equal(automation.NotSupportedValue, link.GetAttributeValue(attributes.Link));
            AutomationElement nativeLink = link.GetEnclosingElement();
            Assert.Equal(ControlType.Hyperlink, nativeLink.ControlType);
            Assert.Equal("[Website](https://example.org)", nativeLink.Name);
            Assert.True(PollGently(() => nativeLink.Patterns.Value.IsSupported, TimeSpan.FromSeconds(10)));
            Assert.Equal("https://example.org", nativeLink.Patterns.Value.Pattern.Value.Value);
            var linkRange = text.RangeFromChild(nativeLink);
            var canonicalLink = document.FindText("[Website](https://example.org)", false, false);
            Assert.True(linkRange.Compare(canonicalLink));
            Assert.True(canonicalLink.Compare(linkRange));
            Assert.True(linkRange.Clone().Compare(canonicalLink));
            Assert.Equal(nativeLink, linkRange.GetEnclosingElement());
            Assert.Contains("Heading two", document.FindAttribute(attributes.StyleId, 70002, false).GetText(-1));
            Assert.Contains("Quoted heading", document.FindAttribute(attributes.StyleId, 70002, true).GetText(-1));
            Assert.NotEmpty(text.GetVisibleRanges());
            var bounds = editor.BoundingRectangle;
            var point = text.RangeFromPoint(new System.Drawing.Point(bounds.Left + 12, bounds.Top + 12));
            Assert.Equal(0, point.CompareEndpoints(TextPatternRangeEndpoint.Start, point, TextPatternRangeEndpoint.End));
            Assert.Equal(editor, point.GetEnclosingElement());
            foreach (TextUnit unit in new[] { TextUnit.Line, TextUnit.Word, TextUnit.Character })
            {
                var moved = heading.Clone();
                moved.Move(unit, 1);
                Assert.True(moved.CompareEndpoints(TextPatternRangeEndpoint.Start, heading, TextPatternRangeEndpoint.Start) > 0);
                moved.Move(unit, -1);
                Assert.NotNull(moved.GetText(-1));
            }
            // NVDA Say All advances the end by Line, reads, then collapses.
            // A positive result at EOF causes endless empty speech callbacks.
            var reading = document.Clone();
            reading.MoveEndpointByRange(TextPatternRangeEndpoint.End, reading, TextPatternRangeEndpoint.Start);
            var chunks = new List<string>();
            while (reading.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Line, 1) > 0)
            {
                string chunk = reading.GetText(-1);
                Assert.NotEmpty(chunk);
                chunks.Add(chunk);
                Assert.True(chunks.Count <= fixture.Length, "Say All reading did not terminate.");
                reading.MoveEndpointByRange(TextPatternRangeEndpoint.Start, reading, TextPatternRangeEndpoint.End);
            }
            Assert.Equal(fixture, string.Concat(chunks));
            var walker = automation.TreeWalkerFactory.GetControlViewWalker();
            var forward = new List<AutomationElement>();
            var backward = new List<AutomationElement>();
            Walk(editor, false, forward);
            Walk(editor, true, backward);
            backward.Reverse();
            Assert.Equal(forward, backward);
            Assert.Equal(7, forward.Count);
            Assert.All(forward, child => Assert.Equal(ControlType.Hyperlink, child.ControlType));
            Assert.Equal(forward, document.GetChildren());
            foreach (AutomationElement child in forward)
            {
                Assert.Equal(child.Name, text.RangeFromChild(child).GetText(-1));
                Assert.True(child.Patterns.Invoke.IsSupported);
            }

            var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var changed = editor.RegisterAutomationEvent(automation.EventLibrary.Text.TextChangedEvent,
                TreeScope.Element, (_, _) => events.Enqueue("text"));
            using var selected = editor.RegisterAutomationEvent(automation.EventLibrary.Text.TextSelectionChangedEvent,
                TreeScope.Element, (_, _) => events.Enqueue("selection"));
            window.SetForeground();
            editor.Focus();
            // One native Value edit is one burst, independent of SendInput's
            // per-key transport speed on a loaded CI desktop.
            editor.Patterns.Value.Pattern.SetValue(fixture + "0123456789\n\n[[New link]]");
            Assert.True(PollGently(() => events.Contains("text") && events.LastOrDefault() == "selection", TimeSpan.FromSeconds(10)),
                "The committed burst did not publish TextChanged followed by selection.");
            string[] observed = events.ToArray();
            Assert.Single(observed, item => item == "text");
            int textIndex = Array.IndexOf(observed, "text");
            Assert.Contains("selection", observed.Skip(textIndex + 1));
            Assert.EndsWith("0123456789\n\n[[New link]]", text.DocumentRange.GetText(-1));
            Assert.True(PollGently(() => text.DocumentRange.GetChildren().Length == 8, TimeSpan.FromSeconds(10)));
            var appended = text.DocumentRange.GetChildren().Last();
            Assert.Equal("[[New link]]", appended.Name);
            Assert.Equal(appended.Name, text.RangeFromChild(appended).GetText(-1));
            AssertAxeClean(process, "editor-semantic-text");

            void Walk(AutomationElement parent, bool reverse, List<AutomationElement> output)
            {
                AutomationElement? child = reverse ? walker.GetLastChild(parent) : walker.GetFirstChild(parent);
                while (child is not null)
                {
                    Assert.True(output.Count < 1000, "Editor UIA walk did not terminate.");
                    Assert.DoesNotContain(child, output);
                    output.Add(child);
                    Walk(child, reverse, output);
                    child = reverse ? walker.GetPreviousSibling(child) : walker.GetNextSibling(child);
                }
            }
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000)) { process.Kill(entireProcessTree: true); }
            }
            process?.Dispose();
            string temporaryRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(testRoot).StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase))
            {
                try { Directory.Delete(testRoot, recursive: true); } catch (IOException) { }
            }
        });
    }

    /// <summary>
    /// W-E7 gate spike (task: RangeFromChild over custom peers),
    /// HARDENED per the #1072 adversarial round: the add-on positions
    /// browse mode via ITextProvider::RangeFromChild, NVDA treats a
    /// failing element as OUTSIDE the document
    /// (UIABrowseModeDocument.__contains__), and its renderer walks
    /// child ranges RECURSIVELY. WPF resolves in three tiers
    /// (TextAdaptor.RangeFromChild) and the custom elements ride the
    /// one-logical-hop UIContainer tier, so every interactive
    /// UIElement in the reading document must stay its container's
    /// DIRECT child.
    ///
    /// Proof shape (round-1 findings addressed):
    ///  - a POSITIVE CENSUS: every custom peer kind must be found and
    ///    must resolve - including the object-tree structural peers
    ///    (heading, code block, list, list item) that GetChildrenCore
    ///    serves outside the text-range child list;
    ///  - IDENTITY, not just sanity: embedded elements assert NVDA's
    ///    own round-trip (the child range's GetChildren yields the
    ///    probed element); TextElement peers assert their range TEXT
    ///    carries the element's own content;
    ///  - DOCUMENT ORDER: probe ranges are strictly ordered as
    ///    authored, so no two probes can share one bogus range;
    ///  - a RECURSIVE range walk (visited-guarded) over everything
    ///    the text pattern exposes, every level resolving.
    /// </summary>
    [Fact]
    public void ReadingTextPattern_RangeFromChildResolvesEveryCustomPeer()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(),
            $"slate-rangefromchild-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Range Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "target.md"),
            "# Target\n\nEmbedded body.\n");
        File.WriteAllText(
            Path.Combine(vaultRoot, "note.md"),
            "# Range note\n\nBody with a [[target]] link.\n\n"
                + "- alpha bullet\n- beta bullet\n\n"
                + "- [ ] open task\n\n"
                + "$$x^2 + 1$$\n\n"
                + "```rust\nfn f() {}\n```\n\n"
                + "```mermaid\nflowchart LR\nA --> B\n```\n\n"
                // Plan 47 CB-26 (L3): a callout that folds, for its element.
                + "> [!faq]+ Range callout\n> Callout body.\n\n"
                + "![[target]]\n");

        Process? process = null;
        GateJourney.Run(nameof(ReadingTextPattern_RangeFromChildResolvesEveryCustomPeer), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-rangefromchild-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "RangeFromChild"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));

            AutomationElement filesTree = WaitForElement(
                window, "FilesTree", TimeSpan.FromSeconds(30));
            AutomationElement noteItem = WaitForTreeItemStartingWith(filesTree, automation, "note.md");
            noteItem.Patterns.SelectionItem.Pattern.Select();
            WaitForEditor(
                window, automation, "note.md editor", TimeSpan.FromSeconds(10));
            // R-4 (#1246; codex PR 3 round 8): the runtime item-name census at
            // this journey's representative state.
            AssertItemNamesAreSpeakable(process, "reading-range");

            AutomationElement toggleReading = WaitForMenuItem(
                window,
                "EditorMenu",
                "EditorToggleReadingModeMenuItem",
                TimeSpan.FromSeconds(10));
            toggleReading.Patterns.Invoke.Pattern.Invoke();

            AutomationElement surface = WaitForElement(
                window, "ReadingSurface", TimeSpan.FromSeconds(10));

            // Async artifacts (math, then the slower mermaid render)
            // re-project the document as they complete, KILLING every
            // previously-snapshotted UIA element - the census must not
            // race them (observed live: a CI runner finished the
            // diagram between the math wait and the snapshot, and
            // eight of nine kinds read "absent" off dead elements).
            // The math itself arrives with the FIRST projection, which the
            // reading fetch publishes only once the note's diagram has
            // rendered, so its wait is bounded like the diagram's below (a
            // cold runner's first render; 2026-09-29 a run left the surface
            // on its loading placeholder past the old 30 s, and the rerun
            // passed). A failure carries the app log and the census trace.
            _ = WaitForSurfaceDescendant(
                window,
                element => string.Equals(
                    element.Properties.LocalizedControlType.ValueOrDefault,
                    "math",
                    StringComparison.Ordinal),
                "math element",
                // WB-20 (#1317): math no longer waits behind the diagram.
                TimeSpan.FromSeconds(30),
                Path.Combine(logDirectory, "slate-windows.log"));
            _ = WaitForSurfaceDescendant(
                window,
                element => string.Equals(
                    element.Properties.LocalizedControlType.ValueOrDefault,
                    "diagram",
                    StringComparison.Ordinal)
                    // WB-20: the completed diagram, not its placeholder.
                    && !string.Equals(
                        element.Properties.Name.ValueOrDefault,
                        "Diagram, rendering",
                        StringComparison.Ordinal),
                "diagram element",
                // Generous by design: the FIRST mermaid render pays
                // fontdb's full system-font scan on a cold runner, and
                // the census-diag run (2026-08-01) proved 90 s is not
                // enough on the 2-vCPU gate runner — the peer tree held
                // 9 fresh children with NO diagram merge for the whole
                // window, while the render starved the UI thread hard
                // enough that concurrent UIA walks came back truncated
                // (2 of 9 children). SpinUntil returns the moment the
                // element exists, so the timeout only bounds the
                // failure case.
                TimeSpan.FromSeconds(300),
                Path.Combine(logDirectory, "slate-windows.log"));

            // POSITIVE CENSUS - every custom peer kind, object-tree
            // structural peers included. Each entry: kind, matcher,
            // embedded? (identity via NVDA round-trip) and, for
            // TextElement peers, the text their range must carry.
            var census = new (string Kind, Func<AutomationElement, bool> Match, bool Embedded, string? RangeText)[]
            {
                ("heading",
                    e => e.Properties.ControlType.ValueOrDefault == ControlType.Text
                        && string.Equals(e.Properties.Name.ValueOrDefault, "Range note", StringComparison.Ordinal),
                    false, "Range note"),
                ("list",
                    e => e.Properties.ControlType.ValueOrDefault == ControlType.List,
                    false, "alpha bullet"),
                ("list-item",
                    e => e.Properties.ControlType.ValueOrDefault == ControlType.ListItem
                        && (e.Properties.Name.ValueOrDefault ?? "").Contains("alpha", StringComparison.OrdinalIgnoreCase),
                    false, "alpha bullet"),
                ("code-block",
                    e => (e.Properties.Name.ValueOrDefault ?? "").StartsWith("Code block,", StringComparison.Ordinal),
                    false, "fn f()"),
                ("task-checkbox",
                    e => e.Properties.ControlType.ValueOrDefault == ControlType.CheckBox,
                    true, null),
                ("math",
                    e => string.Equals(e.Properties.LocalizedControlType.ValueOrDefault, "math", StringComparison.Ordinal),
                    true, null),
                ("copy-code",
                    e => string.Equals(e.Properties.Name.ValueOrDefault, "Copy code", StringComparison.Ordinal),
                    false, "Copy code"),
                ("diagram",
                    e => string.Equals(e.Properties.LocalizedControlType.ValueOrDefault, "diagram", StringComparison.Ordinal),
                    true, null),
                ("embed-jump",
                    e => string.Equals(e.Properties.AutomationId.ValueOrDefault, "ReadingBlockEmbed", StringComparison.Ordinal),
                    false, "Jump to source"),
                // Plan 47 CB-26 (L3): a foldable callout's title element.
                ("callout",
                    e => string.Equals(e.Properties.LocalizedControlType.ValueOrDefault, "callout", StringComparison.Ordinal),
                    false, "Range callout"),
            };

            // One CONSISTENT snapshot holding every census kind -
            // retried because artifact completions between snapshots
            // invalidate elements (the CI race above).
            AutomationElement[] descendants = Array.Empty<AutomationElement>();
            Assert.True(
                PollGently(
                    () =>
                    {
                        // Re-resolve EVERY spin: an artifact completion
                        // replaces the surface control, and the dead
                        // handle keeps answering with the old fragment
                        // (measured on CI, 2026-08-01: two descendants
                        // for the full 90s diagram wait).
                        surface = window.FindFirstDescendant(
                            cf => cf.ByAutomationId("ReadingSurface")) ?? surface;
                        ForceFullTextLayout(surface);
                        descendants = surface.FindAllDescendants();
                        return census.All(entry =>
                            descendants.Any(element => entry.Match(element)));
                    },
                    TimeSpan.FromSeconds(15)),
                "the census kinds never appeared together in one stable snapshot; "
                    + "present: " + string.Join(
                        ", ",
                        census.Where(entry =>
                            descendants.Any(element => entry.Match(element)))
                            .Select(entry => entry.Kind)));
            // Bind the Text pattern off the surface the census just
            // proved LIVE - the pre-wait handle may be a corpse.
            var text = surface.Patterns.Text.Pattern;
            var document = text.DocumentRange;
            var failures = new List<string>();
            var resolved = new List<(string Kind, FlaUI.Core.ITextRange Range)>();
            foreach ((string kind, Func<AutomationElement, bool> match, bool embedded, string? rangeText) in census)
            {
                AutomationElement? element = descendants.FirstOrDefault(match);
                if (element is null)
                {
                    failures.Add($"{kind}: element absent from the census");
                    continue;
                }
                string? failure = ProbeRangeFromChild(
                    text, document, kind, element, embedded, rangeText, out var range);
                if (failure is not null)
                {
                    failures.Add(failure);
                }
                else if (range is not null)
                {
                    resolved.Add((kind, range));
                }
                // #1708 (CB-20): NVDA reads the Line that encloses an
                // embedded element, so a formula's and a diagram's read its name.
                if (kind is "math" or "diagram" && LineReadsTheName(text, kind, element) is { } lineFailure)
                {
                    failures.Add(lineFailure);
                }
            }

            // DOCUMENT ORDER: the census is authored top-to-bottom, so
            // successive resolved ranges must start strictly later -
            // two probes answered by one bogus range cannot pass.
            // (Embedded elements and their own containers - list vs
            // its first item, code block vs its Copy link - may share
            // a start, so strict ordering is asserted between
            // DISTINCT block-level kinds only.)
            var orderKinds = new[] { "heading", "list", "task-checkbox", "math", "diagram", "embed-jump" };
            var ordered = resolved.Where(r => orderKinds.Contains(r.Kind)).ToList();
            for (int i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].Range.CompareEndpoints(
                        TextPatternRangeEndpoint.Start,
                        ordered[i - 1].Range,
                        TextPatternRangeEndpoint.Start) <= 0)
                {
                    failures.Add(
                        $"order: {ordered[i].Kind} does not start after {ordered[i - 1].Kind}");
                }
            }

            // RECURSIVE range walk - the renderer path. Every child at
            // every level must resolve; the visited set and the
            // embedded round-trip guard terminate the walk.
            var visited = new HashSet<string>();
            WalkRanges(text, document, document, depth: 0, visited, failures);

            Assert.True(
                failures.Count == 0,
                "RangeFromChild hardened probe failed:\n" + string.Join("\n", failures));
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// One RangeFromChild probe with IDENTITY, not just sanity:
    /// embedded elements must round-trip through the child range's
    /// GetChildren (NVDA's own embedded-object detection); TextElement
    /// peers must carry their own content in the range text. All
    /// ranges must be ordered and inside the document.
    /// </summary>
    private static string? ProbeRangeFromChild(
        FlaUI.Core.Patterns.ITextPattern text,
        FlaUI.Core.ITextRange document,
        string kind,
        AutomationElement element,
        bool embedded,
        string? expectedRangeText,
        out FlaUI.Core.ITextRange? range)
    {
        range = null;
        try
        {
            range = text.RangeFromChild(element);
            if (range is null)
            {
                return $"{kind}: returned null";
            }
            if (range.CompareEndpoints(
                    TextPatternRangeEndpoint.Start,
                    range,
                    TextPatternRangeEndpoint.End) > 0)
            {
                return $"{kind}: endpoints out of order";
            }
            if (range.CompareEndpoints(
                    TextPatternRangeEndpoint.Start,
                    document,
                    TextPatternRangeEndpoint.Start) < 0
                || range.CompareEndpoints(
                    TextPatternRangeEndpoint.End,
                    document,
                    TextPatternRangeEndpoint.End) > 0)
            {
                return $"{kind}: range escapes the document";
            }
            if (embedded)
            {
                AutomationElement[] children = range.GetChildren();
                bool roundTrips = children.Any(child =>
                    child.Equals(element));
                if (!roundTrips)
                {
                    return $"{kind}: child range does not round-trip to the element "
                        + $"(GetChildren yielded {children.Length})";
                }
            }
            else if (expectedRangeText is not null)
            {
                string rangeText = range.GetText(-1) ?? string.Empty;
                if (!rangeText.Contains(expectedRangeText, StringComparison.Ordinal))
                {
                    return $"{kind}: range text {Truncate(rangeText)} lacks "
                        + $"\"{expectedRangeText}\"";
                }
            }
            return null;
        }
        catch (Exception exception)
        {
            return $"{kind}: {exception.GetType().Name}: {exception.Message}"
                + $" (hr=0x{exception.HResult:X8})";
        }
    }

    /// <summary>
    /// The NVDA renderer path: recursively resolve every child the
    /// text pattern exposes at every level. The embedded round-trip
    /// (single child equal to the element recursed from) terminates
    /// embedded-object branches exactly as NVDA's own detection does;
    /// the visited set guards against any other cycle.
    /// </summary>
    private static void WalkRanges(
        FlaUI.Core.Patterns.ITextPattern text,
        FlaUI.Core.ITextRange document,
        FlaUI.Core.ITextRange range,
        int depth,
        HashSet<string> visited,
        List<string> failures)
    {
        if (depth > 8)
        {
            failures.Add("walk: depth exceeded 8 - unexpected nesting or a cycle");
            return;
        }
        foreach (AutomationElement child in range.GetChildren())
        {
            string id = string.Join(
                ".",
                (child.Properties.RuntimeId.ValueOrDefault ?? Array.Empty<int>()));
            if (id.Length > 0 && !visited.Add($"{depth}:{id}"))
            {
                continue;
            }
            string kind =
                $"walk[{depth}]:{child.Properties.LocalizedControlType.ValueOrDefault ?? "?"}"
                + $":{Truncate(child.Properties.Name.ValueOrDefault ?? "")}";
            string? failure = ProbeRangeFromChild(
                text, document, kind, child, embedded: false, expectedRangeText: null,
                out FlaUI.Core.ITextRange? childRange);
            if (failure is not null)
            {
                failures.Add(failure);
                continue;
            }
            if (childRange is null)
            {
                continue;
            }
            AutomationElement[] grandChildren = childRange.GetChildren();
            bool embeddedLeaf = grandChildren.Length == 1
                && grandChildren[0].Equals(child);
            if (!embeddedLeaf)
            {
                WalkRanges(text, document, childRange, depth + 1, visited, failures);
            }
        }
    }

    private static string Truncate(string value) =>
        value.Length <= 40 ? value : value[..40] + "...";

    /// <summary>
    /// RichTextBox text layout is VIEWPORT-virtualized: content below
    /// the fold is never laid out — and its embedded elements never
    /// get navigable peers — until something scrolls it into view
    /// (measured 2026-08-01: the sibling walk ends cleanly at the
    /// last viewport child regardless of wait budget or poll cadence).
    /// Read the document the way a user does: scroll to the end, then
    /// back, through the Text pattern.
    /// </summary>
    private static void ForceFullTextLayout(AutomationElement surface)
    {
        try
        {
            if (surface.Patterns.Text.PatternOrDefault is { } text)
            {
                var endRange = text.DocumentRange.Clone();
                endRange.MoveEndpointByRange(
                    TextPatternRangeEndpoint.Start,
                    text.DocumentRange,
                    TextPatternRangeEndpoint.End);
                endRange.ScrollIntoView(alignToTop: false);
                var startRange = text.DocumentRange.Clone();
                startRange.MoveEndpointByRange(
                    TextPatternRangeEndpoint.End,
                    text.DocumentRange,
                    TextPatternRangeEndpoint.Start);
                startRange.ScrollIntoView(alignToTop: true);
            }
        }
        catch (Exception)
        {
            // A re-projection can kill the range mid-scroll — the next
            // poll retries against the fresh surface.
        }
    }

    /// <summary>One probe a second - the polls themselves must not
    /// starve the app's idle-priority background work (text layout)
    /// that produces the condition being awaited.</summary>
    private static bool PollGently(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (condition())
            {
                return true;
            }
            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }
            Thread.Sleep(1000);
        }
    }

    private static AutomationElement WaitForSurfaceDescendant(
        Window window,
        Func<AutomationElement, bool> match,
        string description,
        TimeSpan timeout,
        string? diagnosticLogPath = null)
    {
        AutomationElement? found = null;
        AutomationElement[] last = Array.Empty<AutomationElement>();
        // GENTLE polling, deliberately: RichTextBox lays out text in
        // BACKGROUND idle time, and a tight UIA poll marshals into the
        // UI thread continuously - starving the exact idle work that
        // realizes embedded elements past the viewport (measured
        // 2026-08-01: five minutes of tight polling, tree frozen at
        // the first viewport's children). One probe a second leaves
        // the app idle ~95% of the wait.
        bool appeared = PollGently(
            () =>
            {
                // Artifact completions REPLACE the surface control
                // (same AutomationId, new UIA element); a handle
                // captured before the wait goes dead and answers with
                // a stale two-element fragment until the timeout
                // (measured on CI, 2026-08-01). Resolve fresh, always.
                AutomationElement? surface = window.FindFirstDescendant(
                    cf => cf.ByAutomationId("ReadingSurface"));
                if (surface is null)
                {
                    return false;
                }
                ForceFullTextLayout(surface);
                last = surface.FindAllDescendants();
                found = last.FirstOrDefault(match);
                return found is not null;
            },
            timeout);
        if (!appeared)
        {
            // Diagnostic failure (CI-only repro): what DID the surface
            // hold, and what does the app log say about the artifact
            // pipeline? Guessing at timeouts stops here.
            string census = string.Join(
                " | ",
                last.Take(40).Select(element =>
                {
                    string kind =
                        element.Properties.LocalizedControlType.ValueOrDefault ?? "?";
                    string name = element.Properties.Name.ValueOrDefault ?? "";
                    if (name.Length > 30)
                    {
                        name = name[..30] + "...";
                    }
                    return $"{kind}:{name}";
                }));
            // How many surfaces exist, and what does the probed one's
            // TEXT PATTERN carry? The range text separates "projection
            // never completed" (placeholder text) from "content merged
            // but peers stale" (full note text, missing elements).
            AutomationElement[] surfaces = window.FindAllDescendants(
                cf => cf.ByAutomationId("ReadingSurface"));
            // Manual sibling walk with the raw view walker: the diag
            // channel proved the peer holds 9 fresh children while
            // FindAll returns 2 — so navigation DIES on a specific
            // sibling. Name it, step by step, exception included.
            string walkTrace = "<no surface>";
            if (surfaces.Length > 0)
            {
                var steps = new List<string>();
                try
                {
                    var walker = surfaces[0].Automation.TreeWalkerFactory
                        .GetRawViewWalker();
                    AutomationElement? step = walker.GetFirstChild(surfaces[0]);
                    int guard = 0;
                    while (step is not null && guard++ < 20)
                    {
                        steps.Add(
                            (step.Properties.LocalizedControlType.ValueOrDefault ?? "?")
                            + ":"
                            + (step.Properties.Name.ValueOrDefault ?? ""));
                        step = walker.GetNextSibling(step);
                    }
                    steps.Add("<walk ended>");
                }
                catch (Exception exception)
                {
                    steps.Add($"<walk threw: {exception.GetType().Name}: "
                        + $"{exception.Message}>");
                }
                walkTrace = string.Join(" | ", steps);
            }
            string rangeText = "<no surface>";
            if (surfaces.Length > 0)
            {
                try
                {
                    rangeText = surfaces[0].Patterns.Text.PatternOrDefault
                        ?.DocumentRange.GetText(1200)
                        ?? "<no text pattern>";
                }
                catch (Exception exception)
                {
                    rangeText = $"<text pattern threw: {exception.GetType().Name}>";
                }
            }
            string logDiagnostics = "<no log requested>";
            if (diagnosticLogPath is not null)
            {
                string? directory = Path.GetDirectoryName(diagnosticLogPath);
                string listing = directory is not null && Directory.Exists(directory)
                    ? string.Join(
                        ", ",
                        Directory.EnumerateFiles(directory).Select(file =>
                            $"{Path.GetFileName(file)}({new FileInfo(file).Length}b)"))
                    : "<log dir absent>";
                string log = ReadSharedLog(diagnosticLogPath);
                string logTail = log.Length <= 2000 ? log : log[^2000..];
                // The peer-churn diagnostics ride their OWN file — the
                // app holds the main log open for the stderr redirect,
                // so a second writer dies on a sharing violation.
                string diag = directory is null
                    ? ""
                    : ReadSharedLog(Path.Combine(directory, "slate-census-diag.log"));
                string diagTail = diag.Length <= 2500 ? diag : diag[^2500..];
                logDiagnostics =
                    $"dir: {listing}\napp log tail: {logTail}\ncensus diag: {diagTail}";
            }
            Assert.Fail(
                $"no {description} appeared under ReadingSurface.\n"
                + $"surfaces: {surfaces.Length}\n"
                + $"descendants ({last.Length}): {census}\n"
                + $"sibling walk: {walkTrace}\n"
                + $"range text: {rangeText.Replace("\r", "\\r").Replace("\n", "\\n")}\n"
                + logDiagnostics);
        }
        return found!;
    }

    /// <summary>
    /// Waits for <paramref name="element"/> to hold keyboard focus, and on
    /// failure says what actually had it.
    /// </summary>
    /// <remarks>
    /// <c>HasKeyboardFocus</c> is foreground-dependent: if any other
    /// process owns the foreground window, every element in ours reports
    /// false and the bare assertion reads exactly like a product defect.
    /// #1107 was filed against this shape — a deterministic "Committing
    /// Quick Open did not focus the destination editor" that had been
    /// hidden for waves behind an earlier stolen-chord failure, with no way
    /// to tell an environmental cause from a real one. The failure now
    /// names the foreground owner, so the two are distinguishable on sight
    /// rather than by re-deriving it each time.
    /// </remarks>
    private static void AssertEventuallyFocused(AutomationElement element, string message)
    {
        if (SpinWait.SpinUntil(
            () => element.Properties.HasKeyboardFocus.Value,
            TimeSpan.FromSeconds(10)))
        {
            return;
        }

        throw new Xunit.Sdk.XunitException($"{message} {FocusDiagnosis()}");
    }

    private static AutomationElement AssertEventuallyFocused(
        Func<AutomationElement?> resolveCurrentElement,
        string message)
    {
        AutomationElement? focused = null;
        int unavailableReads = 0;
        bool restored = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    AutomationElement? current = resolveCurrentElement();
                    if (current?.Properties.HasKeyboardFocus.Value == true)
                    {
                        focused = current;
                        return true;
                    }
                }
                catch (Exception exception) when (IsUnavailableAutomationElement(exception))
                {
                    // A publish can retire a container between discovery and
                    // the property read. Re-find the same logical target; do
                    // not focus it or accept a different row as the landing.
                    unavailableReads++;
                }

                return false;
            },
            TimeSpan.FromSeconds(10));

        if (!restored)
        {
            throw new Xunit.Sdk.XunitException(
                $"{message} {FocusDiagnosis()} Unavailable provider reads: {unavailableReads}.");
        }

        return focused!;
    }

    private static bool IsUnavailableAutomationElement(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.HResult == UnavailableAutomationElementHResult
                || current is FlaUI.Core.Exceptions.ElementNotAvailableException)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Who owns the foreground, and whether it is this test's app — the
    /// difference between an environmental failure and a real one.
    /// </summary>
    private static string FocusDiagnosis()
    {
        IntPtr foreground = NativeForeground.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return "No window owns the foreground at all — the desktop is "
                + "locked, disconnected, or another session has it. This is "
                + "environmental, not a product defect.";
        }

        return $"The foreground window is {DescribeWindow(foreground)}. If that is not this test's "
            + "Slate instance, keyboard focus cannot be observed in ours and the failure is "
            + "environmental.";
    }

    /// <summary>
    /// #2021: a window for a failure message: its title in quotes, or its
    /// class when it has no title, then the process that owns it and that
    /// process's id.
    /// </summary>
    private static string DescribeWindow(IntPtr window)
    {
        var title = new System.Text.StringBuilder(512);
        _ = NativeForeground.GetWindowText(window, title, title.Capacity);
        string name = $"'{title}'";
        if (title.Length == 0)
        {
            var windowClass = new System.Text.StringBuilder(256);
            _ = NativeWindowFacts.GetClassName(window, windowClass, windowClass.Capacity);
            name = $"of class '{windowClass}'";
        }

        _ = NativeForeground.GetWindowThreadProcessId(window, out uint processId);
        string owner;
        try
        {
            owner = Process.GetProcessById((int)processId).ProcessName;
        }
        catch (ArgumentException)
        {
            owner = "<exited>";
        }

        return $"{name} owned by {owner} (pid {processId})";
    }

    /// <summary>
    /// Where a keyboard-driven step's keys could have gone: the foreground
    /// owner, the UIA focused element, and the keys the system reports down
    /// right now. Computed on a failure only.
    /// </summary>
    /// <remarks>
    /// Some sites in this suite call <c>Keyboard.Press</c> without a
    /// <c>Release</c> (Escape, F2, Enter, Tab), which leaves the key logically
    /// down for the rest of the process; a key still down is named here
    /// rather than inferred. <c>GetAsyncKeyState</c> reads zero for every
    /// key when this process's desktop is not the active one.
    /// </remarks>
    private static string KeyInputDiagnosis(UIA3Automation automation)
    {
        // FocusDiagnosis reads the foreground owner's process, which can
        // exit in between (InvalidOperationException); a throw here would
        // replace the failure this diagnosis is meant to explain.
        string foreground;
        try
        {
            foreground = FocusDiagnosis();
        }
        catch (Exception exception)
        {
            foreground = $"<foreground unreadable: {exception.GetType().Name}>";
        }

        string focused;
        try
        {
            AutomationElement? element = automation.FocusedElement();
            focused = element is null
                ? "none"
                : $"automation id '{element.Properties.AutomationId.ValueOrDefault}', "
                    + $"name '{element.Properties.Name.ValueOrDefault}', "
                    + $"control type {element.Properties.ControlType.ValueOrDefault}";
        }
        catch (Exception exception)
        {
            focused = $"unreadable ({exception.GetType().Name}: {exception.Message})";
        }

        (int VirtualKey, string Name)[] watched =
        [
            (0x11, "Control"),
            (0x12, "Alt"),
            (0x10, "Shift"),
            (0x5B, "left Windows"),
            (0x5C, "right Windows"),
            (0x1B, "Escape"),
            (0x71, "F2"),
            (0x0D, "Return"),
            (0x09, "Tab"),
            (0x20, "Space"),
        ];
        string[] down = watched
            .Where(key => (NativeForeground.GetAsyncKeyState(key.VirtualKey) & 0x8000) != 0)
            .Select(key => key.Name)
            .ToArray();

        return $"{foreground} The UIA focused element: {focused}. "
            + "Keys down now (GetAsyncKeyState): "
            + (down.Length == 0 ? "none" : string.Join(", ", down))
            + ".";
    }

    /// <summary>
    /// The first 120 characters of <paramref name="path"/> for a failure
    /// message, line breaks shown as escapes, or why there are none.
    /// </summary>
    private static string DiagnosticFileHead(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return "<absent>";
            }

            if (GateFile.TryReadText(path) is not { } content)
            {
                return "<unreadable>";
            }

            string head = content.Length > 120 ? content[..120] + "…" : content;
            return "\"" + head.Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return $"<unreadable: {exception.GetType().Name}>";
        }
    }

    /// <summary>
    /// Waits until the file at <paramref name="path"/> reads as
    /// <paramref name="ready"/> asks, and returns that text. The wait is
    /// <see cref="GateFile.PollText"/>: one short read, then a pause, so a
    /// save the app makes meanwhile finds the file free. On a miss the app's
    /// log is kept (<see cref="PreserveEvidence"/>) and the failure says
    /// <paramref name="what"/>, what the file holds and the log's last lines.
    /// </summary>
    private static string ExpectFileText(
        string path, Func<string, bool> ready, string what, string testName, string logDirectory, TimeSpan timeout)
    {
        if (GateFile.PollText(path, ready, timeout) is { } text)
        {
            return text;
        }

        PreserveEvidence(testName, logDirectory);
        throw new Xunit.Sdk.XunitException(
            $"{what} After {timeout.TotalSeconds:0.#} s {Path.GetFileName(path)} reads: {DiagnosticFileHead(path)}. "
            + $"The app log's last lines: {LogTail(Path.Combine(logDirectory, "slate-windows.log"))}");
    }

    /// <summary>The last eight lines of the app's log, for a failure
    /// message.</summary>
    private static string LogTail(string logFile) =>
        GateFile.TryReadText(logFile) is { } log
            ? string.Join(" | ", log.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(8).Select(line => line.TrimEnd('\r')))
            : "<no app log>";

    /// <summary>
    /// Whether Slate has exited, for a failure message; never throws, so
    /// it cannot replace the failure it describes.
    /// </summary>
    private static string ExitedForDiagnosis(Process process)
    {
        try
        {
            return process.HasExited ? "true" : "false";
        }
        catch (Exception exception)
        {
            return $"<unreadable: {exception.GetType().Name}>";
        }
    }

    /// <summary>
    /// Copies the app's log directory into
    /// <c>SLATE_ACCESSIBILITY_EVIDENCE_DIR\&lt;testName&gt;</c> (the
    /// directory the CI job uploads) at once, for a journey that keeps a log
    /// before its own end: an attempt it relaunches past, or a wait whose
    /// miss it reports. A journey's failure keeps its log through
    /// <see cref="GateJourney"/>, which runs every journey (#1955); this copy
    /// is <see cref="GateJourney.Keep"/>, under the same root, so with the
    /// variable unset it keeps under <c>%TEMP%\slate-accessibility-evidence</c>.
    /// Best effort, so a copy error never replaces the failure being
    /// reported. On the lane the
    /// folder is uploaded, failed run or not, in the artifact
    /// <c>slate-windows-accessibility-&lt;sha&gt;-&lt;attempt&gt;</c>, which is
    /// kept 30 days: the log is <c>&lt;testName&gt;\slate-windows.log</c> there.
    /// <paramref name="testName"/> is whatever the caller passes. Most facts
    /// pass their own name. A fact that runs through
    /// <c>RunFindInNoteJourney</c> does not: the folder is named for the
    /// journey (<c>theme-readability</c>, <c>dropdown-row</c>), the first
    /// argument of that call, not for the fact.
    /// </summary>
    /// <remarks>
    /// The app holds <c>slate-windows.log</c> open for writing, so each
    /// file is read through <see cref="GateFile"/>, which shares the file
    /// with its writer, and its bytes are written out: a plain copy would
    /// hit a sharing violation. A file the reader cannot read is skipped.
    /// </remarks>
    private static void PreserveEvidence(string testName, string logDirectory)
    {
        try
        {
            _ = GateJourney.Keep(GateJourney.EvidenceRoot(), testName, logDirectory);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // Best effort: the assertion that follows is the failure.
        }
    }

    private static class NativeForeground
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet =
            System.Runtime.InteropServices.CharSet.Unicode)]
        internal static extern int GetWindowText(
            IntPtr hWnd, System.Text.StringBuilder text, int count);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(
            IntPtr hWnd, out uint processId);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int virtualKey);
    }



    private static void AssertActionButtonCensus(
        AutomationElement expander,
        UIA3Automation automation,
        params string[] expectedNames)
    {
        Assert.True(expander.Patterns.ExpandCollapse.IsSupported);
        var expansion = expander.Patterns.ExpandCollapse.Pattern;
        if (expansion.ExpandCollapseState.Value != ExpandCollapseState.Expanded)
        {
            expansion.Expand();
        }
        Assert.True(
            SpinWait.SpinUntil(
                () => expansion.ExpandCollapseState.Value == ExpandCollapseState.Expanded,
                TimeSpan.FromSeconds(10)),
            $"{expander.AutomationId} did not expose its expanded state.");

        AutomationElement[] buttons = [];
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    buttons = expander.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(ControlType.Button))
                        .Where(button => button.Patterns.Invoke.IsSupported)
                        .ToArray();
                    return buttons.Length == expectedNames.Length;
                },
                TimeSpan.FromSeconds(10)),
            $"{expander.AutomationId} exposed {buttons.Length} Invoke buttons; " +
            $"expected {expectedNames.Length}.");

        foreach (AutomationElement button in buttons)
        {
            Assert.True(
                button.Patterns.Invoke.IsSupported,
                $"{expander.AutomationId}/{button.Name} does not expose Invoke.");
        }
        Assert.Equal(
            expectedNames.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            buttons.Select(button => button.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray());
    }

    private static void AssertElementDisappears(
        Window window,
        UIA3Automation automation,
        string automationId)
    {
        if (window.FindFirstDescendant(
            automation.ConditionFactory.ByAutomationId(automationId)) is null)
        {
            return;
        }

        Assert.True(
            SpinWait.SpinUntil(
                () => window.FindFirstDescendant(
                    automation.ConditionFactory.ByAutomationId(automationId)) is null,
                TimeSpan.FromSeconds(10)),
            $"UIA element {automationId} remained visible.");
    }

    private static void AssertQuickSwitcherDisappears(
        Window window,
        UIA3Automation automation)
    {
        foreach (string automationId in new[]
        {
            "QuickSwitcher",
            "QuickSwitcherSearch",
            "QuickSwitcherResults",
            "QuickSwitcherClose",
        })
        {
            AssertElementDisappears(window, automation, automationId);
        }
    }

    /// <summary>
    /// W4-2 (#734): the four link/structure leaves over the live app.
    /// Each leaf body appears with its mac-labeled rows when its rail
    /// entry is selected, and a backlink activation navigates the
    /// workspace to the source note.
    /// </summary>
    [Fact]
    public void RightPanePanels_LeafBodiesCarryRowsAndBacklinkNavigates()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(),
            $"slate-panels-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Panels Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "host.md"),
            "# Alpha\n\n## Beta\n\nSee [[target]] and [[missing]] and "
                + "[link](https://example.com) here.\n\n![[target]]\n");
        File.WriteAllText(
            Path.Combine(vaultRoot, "target.md"),
            "# Target\n\nBody. Links back to [[host]].\n");

        Process? process = null;
        GateJourney.Run(nameof(RightPanePanels_LeafBodiesCarryRowsAndBacklinkNavigates), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-panels-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "panels"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));

            AutomationElement filesTree = WaitForElement(
                window, "FilesTree", TimeSpan.FromSeconds(30));
            AutomationElement hostItem = WaitForTreeItemStartingWith(filesTree, automation, "host.md");
            hostItem.Patterns.SelectionItem.Pattern.Select();
            WaitForEditor(
                window, automation, "host.md editor", TimeSpan.FromSeconds(10));

            AutomationElement leaves = WaitForElement(
                window, "RightPaneLeaves", TimeSpan.FromSeconds(10));
            void SelectLeaf(string title) => OpenRailPanel(window, automation, title);
            AutomationElement WaitForRow(
                AutomationElement list, Func<string, bool> match, string description)
            {
                AutomationElement? found = null;
                Assert.True(
                    SpinWait.SpinUntil(
                        () =>
                        {
                            found = list
                                .FindAllDescendants(
                                    automation.ConditionFactory.ByControlType(
                                        ControlType.ListItem))
                                .FirstOrDefault(item =>
                                    match(item.Properties.Name.ValueOrDefault ?? ""));
                            return found is not null;
                        },
                        TimeSpan.FromSeconds(15)),
                    $"no row matching {description} appeared");
                return found!;
            }

            // Outline: flat rows with the level-labeled names.
            SelectLeaf("Outline");
            AutomationElement outline = WaitForElement(
                window, "PanelOutlineList", TimeSpan.FromSeconds(10));
            _ = WaitForRow(
                outline,
                name => name == "Level 1 heading: Alpha",
                "the level-1 heading");
            _ = WaitForRow(
                outline,
                name => name == "Level 2 heading: Beta",
                "the level-2 heading");

            // Outgoing links: the three-state contract in one list.
            SelectLeaf("Outgoing links");
            AutomationElement outgoing = WaitForElement(
                window, "PanelOutgoingLinksList", TimeSpan.FromSeconds(10));
            _ = WaitForRow(
                outgoing, name => name == "Link to target.md", "the resolved link");
            AutomationElement unresolvedRow = WaitForRow(
                outgoing,
                name => name == "Unresolved link: missing",
                "the unresolved link");
            Assert.Equal(
                "Cannot open. Target file is not in the vault.",
                unresolvedRow.Properties.HelpText.ValueOrDefault);
            _ = WaitForRow(
                outgoing,
                name => name == "External link: https://example.com",
                "the external link");

            // Embeds: the resolved card with the verbatim name shape
            // and its Jump affordance.
            SelectLeaf("Embeds");
            _ = WaitForElement(
                window, "PanelEmbedsList", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByName(
                            "Embedded note: target.md")) is not null,
                    TimeSpan.FromSeconds(20)),
                "the embed card never resolved");
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByName(
                            "Jump to source: target.md")) is not null,
                    TimeSpan.FromSeconds(10)),
                "the embed Jump affordance is absent");

            // Backlinks: the composed row label, then a real
            // activation — Enter on the focused row navigates the
            // workspace to the source note.
            SelectLeaf("Backlinks");
            AutomationElement backlinks = WaitForElement(
                window, "PanelBacklinksList", TimeSpan.FromSeconds(10));
            AutomationElement backlinkRow = WaitForRow(
                backlinks,
                name => name.StartsWith(
                    "Backlink from target.md, context: ",
                    StringComparison.Ordinal),
                "the backlink row");
            Assert.Equal(
                "Opens the source note.",
                backlinkRow.Properties.HelpText.ValueOrDefault);
            backlinkRow.Patterns.SelectionItem.Pattern.Select();
            backlinkRow.Focus();
            NavigationKeys.Type(VirtualKeyShort.RETURN);
            WaitForEditor(
                window, automation, "target.md editor", TimeSpan.FromSeconds(10));

            AssertAxeClean(process, "right-pane-panels");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>W4-3 (#735): the two task leaves — note-scoped rows
    /// with the composed mac labels and a Space toggle that reaches
    /// disk, then the vault-wide review with its filter chips and
    /// filename-led rows.</summary>
    [Fact]
    public void TaskPanels_RowsToggleAndReviewCarriesTheMacShapes()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(),
            $"slate-tasks-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Tasks Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        string todoPath = Path.Combine(vaultRoot, "todo.md");
        File.WriteAllText(
            todoPath,
            "# Todo\n\n- [ ] first open 📅 2026-03-01\n- [x] finished\n");
        File.WriteAllText(
            Path.Combine(vaultRoot, "other.md"), "- [ ] from other\n");

        Process? process = null;
        GateJourney.Run(nameof(TaskPanels_RowsToggleAndReviewCarriesTheMacShapes), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-tasks-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "tasks"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));

            AutomationElement filesTree = WaitForElement(
                window, "FilesTree", TimeSpan.FromSeconds(30));
            AutomationElement todoItem = WaitForTreeItemStartingWith(filesTree, automation, "todo.md");
            todoItem.Patterns.SelectionItem.Pattern.Select();
            WaitForEditor(
                window, automation, "todo.md editor", TimeSpan.FromSeconds(10));

            AutomationElement leaves = WaitForElement(
                window, "RightPaneLeaves", TimeSpan.FromSeconds(10));
            void SelectLeaf(string title) => OpenRailPanel(window, automation, title);
            AutomationElement WaitForRow(
                string listId, Func<string, bool> match, string description)
            {
                AutomationElement list = WaitForElement(
                    window, listId, TimeSpan.FromSeconds(10));
                AutomationElement? found = null;
                Assert.True(
                    SpinWait.SpinUntil(
                        () =>
                        {
                            found = list
                                .FindAllDescendants(
                                    automation.ConditionFactory.ByControlType(
                                        ControlType.ListItem))
                                .FirstOrDefault(item =>
                                    match(item.Properties.Name.ValueOrDefault ?? ""));
                            return found is not null;
                        },
                        TimeSpan.FromSeconds(15)),
                    $"no row matching {description} appeared");
                return found!;
            }

            // The note-scoped Tasks leaf: composed mac labels on both
            // groups.
            SelectLeaf("Tasks");
            AutomationElement openRow = WaitForRow(
                "PanelTasksOpenList",
                name => name == "Open. first open. Due 2026-03-01. Open task.",
                "the open task row");
            Assert.Equal(
                "Scrolls the editor to this task's line.",
                openRow.Properties.HelpText.ValueOrDefault);
            _ = WaitForRow(
                "PanelTasksDoneList",
                name => name == "Done. finished. Done task.",
                "the done task row");

            // Space on the focused open row toggles through the
            // guarded tab path — the DISK flip is the observable.
            openRow.Patterns.SelectionItem.Pattern.Select();
            openRow.Focus();
            AssertEventuallyFocused(
                openRow, "the open task row never took keyboard focus before Space");
            Keyboard.Type(VirtualKeyShort.SPACE);
            if (GateFile.PollText(
                    todoPath,
                    text => text.Contains("- [x] first open", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(20)) is null)
            {
                // A miss says where the Space went: what todo.md holds,
                // who had the foreground and focus, and which keys the
                // system still reports down. The app log is kept even if
                // building this message throws.
                try
                {
                    throw new Xunit.Sdk.XunitException(
                        "the Space toggle never reached disk. "
                        + $"todo.md reads: {DiagnosticFileHead(todoPath)}. "
                        + $"Slate exited: {ExitedForDiagnosis(process)}. "
                        + KeyInputDiagnosis(automation));
                }
                finally
                {
                    PreserveEvidence(
                        nameof(TaskPanels_RowsToggleAndReviewCarriesTheMacShapes),
                        logDirectory);
                }
            }

            // The vault-wide review: header, filter chips, and the
            // filename-led row shape (the other note's task proves
            // vault scope).
            SelectLeaf("Tasks Review");
            _ = WaitForElement(window, "PanelReviewList", TimeSpan.FromSeconds(10));
            _ = WaitForRow(
                "PanelReviewList",
                name => name == "other.md. from other. Open task.",
                "the cross-note review row");
            // The chips are RADIO buttons (adversarial round 3): the
            // active filter is a real UIA selection state — activate
            // one and assert the mutually exclusive selection moved.
            AutomationElement? overdueChip = null;
            AutomationElement? allChip = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        AutomationElement[] chips = window.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(
                                ControlType.RadioButton));
                        overdueChip = chips.FirstOrDefault(chip =>
                            (chip.Properties.HelpText.ValueOrDefault ?? "")
                                == "Filter the review to overdue tasks.");
                        allChip = chips.FirstOrDefault(chip =>
                            (chip.Properties.HelpText.ValueOrDefault ?? "")
                                == "Filter the review to all tasks.");
                        return overdueChip is not null && allChip is not null;
                    },
                    TimeSpan.FromSeconds(10)),
                "the review filter radio chips are absent");
            Assert.True(
                allChip!.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault,
                "the All chip must start selected");
            Assert.False(
                overdueChip!.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault);

            overdueChip.Patterns.SelectionItem.Pattern.Select();
            Assert.True(
                SpinWait.SpinUntil(
                    () => overdueChip.Patterns.SelectionItem.Pattern
                            .IsSelected.ValueOrDefault
                        && !allChip.Patterns.SelectionItem.Pattern
                            .IsSelected.ValueOrDefault,
                    TimeSpan.FromSeconds(10)),
                "selecting the Overdue chip never took the UIA selection");

            AssertAxeClean(process, "task-panels");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    [Fact]
    public void PropertiesHeader_RowsEditSheetsAndRenameCarryTheMacShapes()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(),
            $"slate-props-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Props Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        string notePath = Path.Combine(vaultRoot, "props.md");
        File.WriteAllText(
            notePath, "---\ntitle: Hello\ncount: 42\n1: integer\n\"1\": string\n---\nBody.\n");

        Process? process = null;
        GateJourney.Run(nameof(PropertiesHeader_RowsEditSheetsAndRenameCarryTheMacShapes), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-props-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "properties"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));

            AutomationElement filesTree = WaitForElement(
                window, "FilesTree", TimeSpan.FromSeconds(30));
            AutomationElement? noteItem = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        // The sidebar leads with the frontmatter
                        // title ("Hello"), not the filename.
                        noteItem = filesTree
                            .FindAllDescendants(
                                automation.ConditionFactory.ByControlType(
                                    ControlType.TreeItem))
                            .FirstOrDefault(item =>
                                item.Name.StartsWith(
                                    "Hello", StringComparison.OrdinalIgnoreCase));
                        return noteItem is not null;
                    },
                    TimeSpan.FromSeconds(30)),
                "The props TreeItem never appeared.");
            noteItem!.Patterns.SelectionItem.Pattern.Select();
            WaitForEditor(
                window, automation, "props.md editor", TimeSpan.FromSeconds(10));

            // The header group name counts the properties (§2.1) and
            // sits ABOVE the editor as its own expander.
            AutomationElement header = WaitForElement(
                window, "PropertiesHeader", TimeSpan.FromSeconds(15));
            Assert.True(
                SpinWait.SpinUntil(
                    () => (header.Properties.Name.ValueOrDefault ?? "")
                        == "Properties, 4 properties",
                    TimeSpan.FromSeconds(15)),
                "the header never took the counted group name; "
                    + $"last='{header.Properties.Name.ValueOrDefault}'");

            // The type-cued row editor (§2.8): edit through UIA and
            // commit with Enter — the DISK write is the observable.
            AutomationElement rows = WaitForElement(
                window, "PropertiesRows", TimeSpan.FromSeconds(10));
            foreach (string label in new[] { "1 (integer key)", "1" })
            {
                AutomationElement? typedEditor = null;
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    typedEditor = rows.FindAllDescendants(
                        automation.ConditionFactory.ByControlType(ControlType.Edit))
                        .FirstOrDefault(item => item.Properties.Name.ValueOrDefault
                            == $"Property {label}, text, editable");
                    return typedEditor is not null;
                }, TimeSpan.FromSeconds(15)), $"distinct editor for {label} is absent");
                Assert.True(typedEditor!.Properties.IsKeyboardFocusable.Value);
            }

            AutomationElement? titleEditor = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        titleEditor = rows
                            .FindAllDescendants(
                                automation.ConditionFactory.ByControlType(
                                    ControlType.Edit))
                            .FirstOrDefault(item =>
                                (item.Properties.Name.ValueOrDefault ?? "")
                                    == "Property title, text, editable");
                        return titleEditor is not null;
                    },
                    TimeSpan.FromSeconds(15)),
                "the type-cued title editor is absent");
            titleEditor!.Patterns.Value.Pattern.SetValue("Renamed");
            titleEditor.Focus();
            NavigationKeys.Type(VirtualKeyShort.ENTER);
            _ = ExpectFileText(
                notePath,
                text => text.Contains("title: Renamed", StringComparison.Ordinal),
                "the Enter commit never reached disk.",
                nameof(PropertiesHeader_RowsEditSheetsAndRenameCarryTheMacShapes),
                logDirectory,
                TimeSpan.FromSeconds(20));

            // The add sheet opens as a named UIA dialog and Cancel
            // dismisses it.
            AutomationElement addButton = WaitForElement(
                window, "PropertiesAddButton", TimeSpan.FromSeconds(10));
            addButton.Patterns.Invoke.Pattern.Invoke();
            AutomationElement addSheet = WaitForElement(
                window, "AddPropertySheet", TimeSpan.FromSeconds(10));
            Assert.Equal(
                "Add property", addSheet.Properties.Name.ValueOrDefault);
            // W7-7 PR 3 (#1246, R-4): the type combo's value is its
            // selected item's name — the kind, exactly.
            Assert.Equal(
                "text",
                Assert.Single(WaitForElement(window, "AddPropertyType", TimeSpan.FromSeconds(10))
                    .Patterns.Selection.Pattern.Selection.Value).Name);
            WaitForElement(window, "AddPropertyCancel", TimeSpan.FromSeconds(10))
                .Patterns.Invoke.Pattern.Invoke();

            // The bulk-rename sheet: old key prefills from the note,
            // preview populates the AccessibleDataGrid and the
            // core-rendered footer.
            AutomationElement renameButton = WaitForElement(
                window, "PropertiesBulkRenameButton", TimeSpan.FromSeconds(10));
            renameButton.Patterns.Invoke.Pattern.Invoke();
            _ = WaitForElement(window, "BulkRenameSheet", TimeSpan.FromSeconds(10));
            AutomationElement keyType = WaitForElement(
                window, "BulkRenameOldKeyType", TimeSpan.FromSeconds(10));
            Assert.Equal("Old key type", keyType.Properties.Name.ValueOrDefault);
            Assert.True(keyType.Properties.IsKeyboardFocusable.Value);
            AutomationElement oldKey = WaitForElement(
                window, "BulkRenameOldKey", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => (oldKey.Patterns.Value.Pattern.Value.ValueOrDefault ?? "")
                        == "title",
                    TimeSpan.FromSeconds(10)),
                "the old key never prefilled from the active note");
            WaitForElement(window, "BulkRenameNewKey", TimeSpan.FromSeconds(10))
                .Patterns.Value.Pattern.SetValue("heading");
            WaitForElement(window, "BulkRenamePreviewButton", TimeSpan.FromSeconds(10))
                .Patterns.Invoke.Pattern.Invoke();
            AutomationElement footer = WaitForElement(
                window, "BulkRenameFooter", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => (footer.Properties.Name.ValueOrDefault ?? "").Length > 0,
                    TimeSpan.FromSeconds(15)),
                "the preview footer never rendered");
            AutomationElement grid = WaitForElement(
                window, "AccessibleDataGrid", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => grid
                        .FindAllDescendants(
                            automation.ConditionFactory.ByControlType(
                                ControlType.HeaderItem))
                        .Select(item => item.Properties.Name.ValueOrDefault ?? "")
                        .Where(name => name.Length > 0)
                        .ToHashSet()
                        .IsSupersetOf(["Path", "Status", "Before", "After"]),
                    TimeSpan.FromSeconds(15)),
                "the preview grid never exposed the four column headers");
            // W7-7 PR 3 (#1246, R-4): NVDA reads the closed combo's value
            // from its selected item's NAME, which was the record dump
            // "KeyTypeChoice { Label = Any key type, Kind = }"; the preview
            // rows are named by the note they rename. The sheet closes
            // before the header's axe scan, so the census runs here too.
            Assert.Equal(
                "Any key type",
                Assert.Single(keyType.Patterns.Selection.Pattern.Selection.Value).Name);
            Assert.True(
                SpinWait.SpinUntil(
                    () => grid
                        .FindAllDescendants(
                            automation.ConditionFactory.ByControlType(ControlType.DataItem))
                        .Any(row => row.Name == "props.md"),
                    TimeSpan.FromSeconds(15)),
                "the preview row is not named by the note it renames");
            AssertItemNamesAreSpeakable(process, "bulk-rename-sheet");
            WaitForElement(window, "BulkRenameClose", TimeSpan.FromSeconds(10))
                .Patterns.Invoke.Pattern.Invoke();

            AssertAxeClean(process, "properties-header");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W4-5 (#737): the citation surfaces over the live app. The
    /// citations leaf carries its rows, activation opens the details
    /// sheet as an IN-WINDOW dialog (D-1 — a Popup would put the UIA
    /// subtree in a sibling window), Escape returns focus to the row
    /// that opened it (contract 11), Ctrl+J lands on the bibliography
    /// entry, and BOTH bibliography segments expose grid column
    /// headers because both ride the substrate (contract 8 / D-6).
    /// </summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void CitationSurfaces_GridsSheetsAndChords_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(),
            $"slate-citations-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Citations Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "library.bib"),
            "@article{knuth1984,\n  title = {Literate Programming},\n"
                + "  author = {Knuth, Donald E.},\n  year = {1984},\n"
                + "  journal = {The Computer Journal},\n"
                // The abstract and DOI exist so the disclosure and the
                // link path are EXERCISED. Without them the fixture
                // never built those elements, so the gate could not see
                // that neither reached assistive technology.
                + "  doi = {10.1093/comjnl/27.2.97},\n"
                + "  abstract = {Programs should be written for people to read.}\n}\n");
        File.WriteAllText(
            Path.Combine(vaultRoot, "cited.md"),
            "# Cited\n\nA citation [@knuth1984] and a ghost [@ghostkey].\n");
        CopyCitationStyleFixture(Path.Combine(vaultRoot, "ieee.csl"));
        // A style is REQUIRED for rows to render; without one every row
        // is a placeholder and nothing is expandable (contract 2).
        File.WriteAllText(
            Path.Combine(vaultRoot, "slate.json"),
            "{\"citations\":{\"bibliography\":\"library.bib\",\"cite_style\":\"ieee\"}}");

        // What the sheets announce, heard through PR 1's desktop listener
        // (#1244).
        string logFile = Path.Combine(logDirectory, "slate-windows.log");
        var sheetsHeard = new ConcurrentQueue<ReceivedNotification>();
        Process? process = null;
        // #1326: the evidence records what happened, never a capture that did not.
        string sheetsRegistered = NotRegistered;
        ListenerOutcome sheetsOutcome = ListenerOutcome.Aborted;
        GateJourney.Run(nameof(CitationSurfaces_GridsSheetsAndChords_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-citations-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            // The announcement dispatcher's R-1 diagnostics, for the listener's
            // failure message and the evidence artifact.
            startInfo.Environment["SLATE_UIA_DIAGNOSTICS"] = "1";
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "citations"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                logFile,
                TimeSpan.FromSeconds(30));
            // Registered once the window exists: a desktop listener registered
            // while Slate's process is still starting can miss its
            // registration (measured locally, with NVDA running), where one
            // registered after UIA has reached the window is advised to it.
            using DesktopNotificationListener sheetsListener = ListenOnTheDesktop(automation, sheetsHeard);
            (sheetsRegistered, sheetsOutcome) = (RegisteredAfterTheWindow, ListenerOutcome.Failed);

            AutomationElement filesTree = WaitForElement(
                window, "FilesTree", TimeSpan.FromSeconds(30));
            AutomationElement citedItem = WaitForTreeItemStartingWith(filesTree, automation, "cited.md");
            citedItem.Patterns.SelectionItem.Pattern.Select();
            WaitForEditor(
                window, automation, "cited.md editor", TimeSpan.FromSeconds(10));

            AutomationElement leaves = WaitForElement(
                window, "RightPaneLeaves", TimeSpan.FromSeconds(10));
            void SelectLeaf(string title) => OpenRailPanel(window, automation, title);

            // ---- The citations leaf ------------------------------
            SelectLeaf("Citations");
            AutomationElement citations = WaitForElement(
                window, "PanelCitationsList", TimeSpan.FromSeconds(15));
            AutomationElement? resolvedRow = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        resolvedRow = citations
                            .FindAllDescendants(
                                automation.ConditionFactory.ByControlType(
                                    ControlType.ListItem))
                            .FirstOrDefault(item =>
                                (item.Properties.Name.ValueOrDefault ?? "")
                                    .Contains("Knuth", StringComparison.OrdinalIgnoreCase));
                        return resolvedRow is not null;
                    },
                    TimeSpan.FromSeconds(20)),
                "the citations leaf never rendered the resolved Knuth row");

            // The unresolved key is a real state, not an error
            // (contract 7): it is a row, and it says so.
            Assert.Contains(
                citations
                    .FindAllDescendants(
                        automation.ConditionFactory.ByControlType(ControlType.ListItem))
                    .Select(item => item.Properties.Name.ValueOrDefault ?? ""),
                name => name.Contains("Unresolved", StringComparison.OrdinalIgnoreCase));

            // ---- #1098: a save's republish keeps focus on the list --
            // Dirty the note, sit on a citation row, save. The save's
            // republish destroys every row container (WPF ejects focus
            // to the window root when a focused item unloads — the
            // W5-4 tree finding), so restoring only the SELECTION left
            // AT users Tabbing back to resume; the restored row must
            // own keyboard focus again.
            AutomationElement citedEditor = WaitForEditor(
                window, automation, "cited.md editor", TimeSpan.FromSeconds(10));
            citedEditor.Focus();
            AssertEventuallyFocused(citedEditor, "the cited.md editor could not take focus.");
            Keyboard.Type(" ");
            resolvedRow!.Patterns.SelectionItem.Pattern.Select();
            resolvedRow.Focus();
            AssertEventuallyFocused(
                resolvedRow, "the Knuth row could not take keyboard focus before the save.");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_S);
            AutomationElement? republishedRow = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            republishedRow = citations
                                .FindAllDescendants(
                                    automation.ConditionFactory.ByControlType(
                                        ControlType.ListItem))
                                .FirstOrDefault(item =>
                                    (item.Properties.Name.ValueOrDefault ?? "")
                                        .Contains("Knuth", StringComparison.OrdinalIgnoreCase));
                            return republishedRow is not null
                                && republishedRow.Properties.HasKeyboardFocus.ValueOrDefault;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            // The republish replaces every row container,
                            // so the poll must tolerate an element going
                            // away mid-read — through the shared filter,
                            // since FlaUI wraps the COM fault (#1142).
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "after the save's republish, keyboard focus did not return to the "
                + "restored citation row (#1098); focus is on "
                + DescribeFocusedElement(automation)
                + "; list selection = ["
                + string.Join(
                    ", ",
                    (citations.Patterns.Selection.PatternOrDefault?.Selection.ValueOrDefault
                        ?? [])
                        .Select(item => item.Properties.Name.ValueOrDefault ?? "?"))
                + "]; rows = "
                + citations.FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.ListItem)).Length);
            resolvedRow = republishedRow;

            // ---- Details sheet: in-window, and focus returns -------
            string resolvedCitationName = resolvedRow!.Properties.Name.Value;
            resolvedRow!.Patterns.SelectionItem.Pattern.Select();
            resolvedRow.Focus();
            // The first witnessed step: once the launch has settled (contract
            // 40's wave-close evidence), then a quiet second.
            int detailsMark = LaunchSettledMark(window, sheetsHeard, process.Id, logFile);
            PressKey(VirtualKeyShort.RETURN);
            AutomationElement details = WaitForElement(
                window, "CitationDetailsSheet", TimeSpan.FromSeconds(10));
            // W7-7 R-8 (#1251): the sheet opens on Close, where its name is
            // not read, so it announces what it expanded — core's rendering
            // of CitationDetailsShown for the fixture's entry, heard exactly
            // once through the desktop listener.
            AwaitHeardSince(
                sheetsHeard,
                process.Id,
                detailsMark,
                [uniffi.slate_uniffi.SlateUniffiMethods.A11yRender(
                    new uniffi.slate_uniffi.A11yEvent.CitationDetailsShown("Literate Programming"))],
                TimeSpan.FromSeconds(10),
                logFile);
            // D-1: the sheet is inside THIS window's subtree. A Popup
            // would make it a sibling HWND and this lookup would miss.
            Assert.NotNull(window.FindFirstDescendant(
                automation.ConditionFactory.ByAutomationId("CitationDetailsSheet")));
            Assert.True(
                details.Patterns.Window.IsSupported
                    || details.Properties.ControlType.ValueOrDefault == ControlType.Pane,
                "the details sheet did not surface as a dialog-shaped element");
            // The fields must REACH assistive technology. Asserting the
            // sheet exists is what the first version of this test did,
            // and it passed while every field was absent from the UIA
            // tree: the item roots were bare Panels (no peer at all)
            // wrapping presentation-suppressed TextBlocks, so a screen
            // reader heard the dialog name and then only "Close".
            AutomationElement fields = WaitForElement(
                window, "CitationDetailsFields", TimeSpan.FromSeconds(10));
            string[] fieldNames = [];
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        fieldNames = [.. fields
                            .FindAllDescendants(
                                automation.ConditionFactory.ByControlType(
                                    ControlType.ListItem))
                            .Select(item => item.Properties.Name.ValueOrDefault ?? "")
                            .Where(name => name.Length > 0)];
                        return fieldNames.Length > 0;
                    },
                    TimeSpan.FromSeconds(15)),
                "the details sheet exposed no named field elements at all");
            // Verbatim "Label: Value" per field, the mac shape.
            Assert.Contains(
                fieldNames,
                name => name.StartsWith("Title:", StringComparison.Ordinal));
            Assert.Contains(
                fieldNames,
                name => name.Contains("Knuth", StringComparison.OrdinalIgnoreCase));

            AutomationElement detailsClose = WaitForElement(
                window, "CitationDetailsClose", TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(
                detailsClose, "The details sheet did not focus its Close button.");

            // The abstract's TEXT must reach the CONTROL VIEW, which is
            // the tree assistive technology walks. mac keeps the body an
            // accessible child (`children: .contain`); a
            // presentation-suppressed TextBlock is still in the RAW
            // tree, so asserting mere presence proves nothing — that is
            // the same existence-assertion trap that let the field
            // blocker ship. IsControlElement is the discriminating
            // property.
            AutomationElement abstractGroup = WaitForElement(
                window, "CitationDetailsAbstract", TimeSpan.FromSeconds(10));
            abstractGroup.Patterns.ExpandCollapse.Pattern.Expand();
            Assert.True(
                SpinWait.SpinUntil(
                    () => abstractGroup
                        .FindAllDescendants()
                        .Any(node =>
                            (node.Properties.Name.ValueOrDefault ?? "")
                                .Contains("people to read", StringComparison.OrdinalIgnoreCase)
                            && node.Properties.IsControlElement.ValueOrDefault),
                    TimeSpan.FromSeconds(10)),
                "the expanded abstract exposed its text nowhere in the control view");
            // A long abstract is clipped and scrolls. If the scroller
            // is not focusable there is no keyboard route to the rest
            // of it — mouse wheel and drag only.
            // Constrained to the BODY, not the disclosure header: the
            // header's name is "Abstract: <text>", so a Contains match
            // hits the Button and proves nothing about the scroller.
            // Three earlier assertions in this suite matched the wrong
            // node the same way.
            AutomationElement abstractBody = abstractGroup
                .FindAllDescendants()
                .Single(node => string.Equals(
                    node.Properties.Name.ValueOrDefault ?? "",
                    "Programs should be written for people to read.",
                    StringComparison.Ordinal));
            Assert.True(
                abstractBody.Properties.IsKeyboardFocusable.ValueOrDefault,
                "the abstract body has no keyboard route to its clipped remainder");

            // The DOI must be FOLLOWABLE from the keyboard, not just
            // rendered as a link. Round 4 argued it could not be:
            // ListBox sets KeyboardNavigation.TabNavigation=Once, so
            // the reasoning went that Tab leaves the whole list without
            // ever descending into item content. Measured here instead
            // — Tab from the DOI row lands on the Hyperlink — because a
            // Hyperlink is a FrameworkContentElement and does not obey
            // that rule the way a child control would.
            AutomationElement doiRow = fields
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.ListItem))
                .First(item => (item.Properties.Name.ValueOrDefault ?? "")
                    .StartsWith("DOI", StringComparison.Ordinal));
            doiRow.Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(300));
            PressKey(VirtualKeyShort.TAB);
            AutomationElement focusedAfterTab = automation.FocusedElement();
            Assert.Equal(
                ControlType.Hyperlink,
                focusedAfterTab.Properties.ControlType.ValueOrDefault);
            Assert.Contains(
                "10.1093",
                focusedAfterTab.Properties.Name.ValueOrDefault ?? "",
                StringComparison.Ordinal);

            AssertAxeClean(process, "citation-details-sheet");

            // S11 (W5-2 round 1) reversed the W3 round-4 measurement
            // here: the menu now DISABLES under every modal surface —
            // mac parity, AppKit disables the menu bar while a sheet is
            // up — so the probe that once expanded Edit OVER this sheet
            // asserts the opposite. Jump's enable condition IS the
            // sheet (CitationDetails non-null), and S11 disables the
            // menu exactly then, so the MENU route is gone in every
            // reachable state — the recorded SR-4 consequence, measured
            // below as correctly-greyed; Ctrl+J (which fires with the
            // sheet open) is the working route.
            AutomationElement mainMenu = WaitForElement(
                window, "MainMenu", TimeSpan.FromSeconds(10));
            Assert.False(
                mainMenu.Properties.IsEnabled.ValueOrDefault,
                "the menu is enabled over the citation details sheet — "
                + "S11 disables it under every modal surface.");
            detailsClose.Focus();

            PressKey(VirtualKeyShort.ESCAPE);
            AssertElementDisappears(window, automation, "CitationDetailsSheet");
            // Citations republish into new containers, including while a
            // details sheet is open. Assert the same logical row's landing
            // through its live provider rather than requiring the old proxy
            // to survive that legitimate lifecycle.
            resolvedRow = AssertEventuallyFocused(
                () => window
                    .FindFirstDescendant(automation.ConditionFactory.ByAutomationId("PanelCitationsList"))?
                    .FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.ListItem))
                    .SingleOrDefault(item => string.Equals(
                        item.Properties.Name.ValueOrDefault,
                        resolvedCitationName,
                        StringComparison.Ordinal)),
                "Escape did not return focus to the same citation row.");

            // The Jump menu item after S11: its enable condition IS the
            // details sheet (CitationDetails non-null — the Windows
            // twin of mac's expandedCitation), and S11 disables the
            // whole menu exactly while that sheet is up. The item is
            // therefore chord advertisement: present and correctly
            // greyed whenever the menu is reachable, with Ctrl+J
            // (measured below, sheet open) as the working route.
            // Recorded in 29_search_overlay_contracts.md S11.
            Assert.True(
                SpinWait.SpinUntil(
                    () => mainMenu.Properties.IsEnabled.ValueOrDefault,
                    TimeSpan.FromSeconds(10)),
                "the menu did not re-enable after the sheet closed");
            AutomationElement editMenu = WaitForAppMenu(window, "EditorMenu", TimeSpan.FromSeconds(10));
            editMenu.Patterns.ExpandCollapse.Pattern.Expand();
            AutomationElement jumpItem = WaitForElement(
                window, "JumpToBibliographyMenuItem", TimeSpan.FromSeconds(10));
            Assert.False(
                jumpItem.Properties.IsEnabled.ValueOrDefault,
                "Jump to Bibliography is enabled with no citation "
                + "expanded — the command has no key to jump to, and "
                + "invoking it here would be the W4-5 disabled-state "
                + "defect reborn.");
            WaitForElement(window, "AppMenu", TimeSpan.FromSeconds(10)).Patterns.ExpandCollapse.Pattern.Collapse();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(300));

            // ---- Ctrl+J: the landing, not just the announcement -----
            // The docstring claimed this for a version of the test that
            // never pressed Ctrl+J, so the interaction with three known
            // false-positive paths had no end-to-end cover at all.
            resolvedRow.Focus();
            PressKey(VirtualKeyShort.RETURN);
            WaitForElement(window, "CitationDetailsSheet", TimeSpan.FromSeconds(10));
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_J);
            // The focus-trapped sheet must get out of the way (mac
            // clears expandedCitation) ...
            AssertElementDisappears(window, automation, "CitationDetailsSheet");
            // ... and the entries grid must actually hold the key the
            // announcement names, on the entries segment, in a visible
            // pane. If any of those is false the user is told they
            // arrived somewhere they never went.
            AutomationElement jumped = WaitForElement(
                window, "BibliographyEntries", TimeSpan.FromSeconds(15));
            Assert.True(
                SpinWait.SpinUntil(
                    () => jumped
                        .FindAllDescendants(
                            automation.ConditionFactory.ByControlType(ControlType.Custom))
                        .Concat(jumped.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(ControlType.DataItem)))
                        .Any(row => (row.Properties.Name.ValueOrDefault ?? "")
                            .Contains("Knuth", StringComparison.OrdinalIgnoreCase)),
                    TimeSpan.FromSeconds(15)),
                "Ctrl+J announced a jump but the entry never appeared in the bound grid");

            // ---- Ctrl+J on a MISS must still land somewhere --------
            // The jump closes the focus-trapped sheet before resolving,
            // so returning early on a miss left focus on the window
            // root: the user pressed a key, heard "Searching
            // bibliography for: X." and was nowhere, with Tab
            // restarting at the menu bar. Measured before the fix as
            // FocusedElement = Slate.MainWindow.
            SelectLeaf("Citations");
            AutomationElement citationsAgain = WaitForElement(
                window, "PanelCitationsList", TimeSpan.FromSeconds(15));
            AutomationElement ghostRow = citationsAgain
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.ListItem))
                .First(item => (item.Properties.Name.ValueOrDefault ?? "")
                    .Contains("Unresolved", StringComparison.OrdinalIgnoreCase));
            ghostRow.Patterns.SelectionItem.Pattern.Select();
            ghostRow.Focus();
            int unresolvedMark = QuietMark(sheetsHeard, process.Id);
            PressKey(VirtualKeyShort.RETURN);
            AutomationElement unresolvedDetails = WaitForElement(
                window, "CitationDetailsSheet", TimeSpan.FromSeconds(10));
            // W7-7 R-8 (#1251): a key no bibliography holds expanded nothing,
            // so the sheet says so — core's CitationDetailsUnresolved
            // sentence, which is also the sheet's name, heard exactly once.
            uniffi.slate_uniffi.RenderedAnnouncement unresolvedShown =
                uniffi.slate_uniffi.SlateUniffiMethods.A11yRender(
                    new uniffi.slate_uniffi.A11yEvent.CitationDetailsUnresolved("ghostkey"));
            AwaitHeardSince(
                sheetsHeard,
                process.Id,
                unresolvedMark,
                [unresolvedShown],
                TimeSpan.FromSeconds(10),
                logFile);
            Assert.Equal(unresolvedShown.Text, unresolvedDetails.Name);
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_J);
            AssertElementDisappears(window, automation, "CitationDetailsSheet");
            AutomationElement afterMiss = WaitForElement(
                window, "BibliographySearch", TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(
                afterMiss,
                "A Ctrl+J miss stranded focus instead of landing in the bibliography.");
            // The jump filtered the leaf to a key with no entry, which
            // is correct but leaves the grid empty for what follows.
            // Clear it the way a user would.
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
            PressKey(VirtualKeyShort.DELETE);
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(300));

            // ---- Ctrl+Shift+J: the summary sheet ------------------
            int summaryMark = QuietMark(sheetsHeard, process.Id);
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_J);
            WaitForElement(window, "CitationSummarySheet", TimeSpan.FromSeconds(10));
            // W7-7 R-8 (#1251): the sheet opens on its Walk/Done button,
            // where its name is not read, so it announces its counts — core's
            // CitationSummaryShown for the note's two citations of two keys,
            // heard exactly once (spec §7.5).
            AwaitHeardSince(
                sheetsHeard,
                process.Id,
                summaryMark,
                [uniffi.slate_uniffi.SlateUniffiMethods.A11yRender(
                    new uniffi.slate_uniffi.A11yEvent.CitationSummaryShown(2, 2))],
                TimeSpan.FromSeconds(10),
                logFile);
            AssertAxeClean(process, "citation-summary-sheet");
            WaitForElement(window, "CitationSummaryDismiss", TimeSpan.FromSeconds(10))
                .Patterns.Invoke.Pattern.Invoke();
            AssertElementDisappears(window, automation, "CitationSummarySheet");

            // ---- The bibliography leaf: BOTH segments are grids ----
            SelectLeaf("Bibliography");
            AutomationElement entriesGrid = WaitForElement(
                window, "BibliographyEntries", TimeSpan.FromSeconds(15));
            Assert.True(entriesGrid.Patterns.Grid.IsSupported, "Grid pattern missing on entries");
            Assert.True(
                SpinWait.SpinUntil(
                    () => entriesGrid
                        .FindAllDescendants(
                            automation.ConditionFactory.ByControlType(ControlType.HeaderItem))
                        .Select(item => item.Properties.Name.ValueOrDefault ?? "")
                        .Where(name => name.Length > 0)
                        .ToHashSet()
                        .IsSupersetOf(["Title", "Authors", "Year", "Journal", "Key"]),
                    TimeSpan.FromSeconds(15)),
                "the entries grid never exposed its five column headers");

            WaitForElement(window, "BibliographySegmentUnresolved", TimeSpan.FromSeconds(10))
                .Patterns.SelectionItem.Pattern.Select();
            AutomationElement unresolvedGrid = WaitForElement(
                window, "BibliographyUnresolved", TimeSpan.FromSeconds(15));
            Assert.True(
                unresolvedGrid.Patterns.Grid.IsSupported,
                "the unresolved segment did not render as a grid (D-6)");
            Assert.True(
                SpinWait.SpinUntil(
                    () => unresolvedGrid
                        .FindAllDescendants(
                            automation.ConditionFactory.ByControlType(ControlType.HeaderItem))
                        .Select(item => item.Properties.Name.ValueOrDefault ?? "")
                        .Where(name => name.Length > 0)
                        .ToHashSet()
                        .IsSupersetOf(["Key", "File"]),
                    TimeSpan.FromSeconds(15)),
                "the unresolved grid never exposed its Key/File headers");
            AssertAxeClean(process, "bibliography-leaf");

            // ---- The files-citing sheet ---------------------------
            // Never opened by any earlier version of this gate, so its
            // "0 files" naming defect was found by reading rather than
            // by running. Reached the way a user reaches it: the row
            // action on a bibliography entry.
            WaitForElement(window, "BibliographySegmentEntries", TimeSpan.FromSeconds(10))
                .Patterns.SelectionItem.Pattern.Select();
            AutomationElement entriesAgain = WaitForElement(
                window, "BibliographyEntries", TimeSpan.FromSeconds(15));
            entriesAgain.Focus();
            AutomationElement entryCell = entriesAgain
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.Custom))
                .FirstOrDefault(cell => (cell.Properties.Name.ValueOrDefault ?? "")
                    .Contains("Knuth", StringComparison.OrdinalIgnoreCase))
                ?? throw new Xunit.Sdk.XunitException(
                    "no bibliography cell to open the row menu from");
            entryCell.Focus();
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F10);

            AutomationElement? action = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        action = window
                            .FindAllDescendants(
                                automation.ConditionFactory.ByControlType(
                                    ControlType.MenuItem))
                            .FirstOrDefault(item =>
                                (item.Properties.Name.ValueOrDefault ?? "")
                                    .StartsWith(
                                        "Show files citing", StringComparison.Ordinal));
                        return action is not null;
                    },
                    TimeSpan.FromSeconds(10)),
                "the entries grid did not offer the files-citing row action");
            action!.Patterns.Invoke.Pattern.Invoke();

            AutomationElement filesCiting = WaitForElement(
                window, "FilesCitingSheet", TimeSpan.FromSeconds(10));
            // The sheet settles on the real count. NOTE: this does NOT
            // pin the "0 files at appear" defect — by the time UIA can
            // poll, the load has landed, and this assertion passes
            // against the broken version too (verified). The at-appear
            // naming is pinned in FilesCitingNamingTests, where the
            // publish can be held. What this covers is that the sheet
            // opens from the row action at all, reaches a truthful
            // name, is axe-clean, and closes — none of which had any
            // end-to-end cover before.
            Assert.True(
                SpinWait.SpinUntil(
                    () => (filesCiting.Properties.Name.ValueOrDefault ?? "")
                        .Contains("1 file", StringComparison.OrdinalIgnoreCase),
                    TimeSpan.FromSeconds(15)),
                "the files-citing sheet never named the real count; last name was "
                    + $"\"{filesCiting.Properties.Name.ValueOrDefault}\"");
            AssertAxeClean(process, "files-citing-sheet");

            // ESCAPE, not Invoke — and assert where focus goes.
            // Contract 11 says Escape returns focus exactly to the row
            // that opened the sheet. Round 4 argued this path could not
            // satisfy it, on the grounds that the row action captures
            // Keyboard.FocusedElement while the context menu is open,
            // so the token would be a MenuItem that is gone by the time
            // the sheet closes, falling through to a collapsed control.
            // Measured instead: focus returns to the originating
            // bibliography CELL. Closing by Invoke, as this journey did
            // before, asserted nothing about any of it.
            PressKey(VirtualKeyShort.ESCAPE);
            AssertElementDisappears(window, automation, "FilesCitingSheet");
            Assert.True(
                SpinWait.SpinUntil(
                    () => (automation.FocusedElement().Properties.Name.ValueOrDefault ?? "")
                        .Contains("Knuth", StringComparison.OrdinalIgnoreCase),
                    TimeSpan.FromSeconds(10)),
                "Escape from the files-citing sheet did not return focus to the "
                    + "bibliography row that opened it; focus was on "
                    + $"\"{automation.FocusedElement().Properties.Name.ValueOrDefault}\"");
            sheetsOutcome = ListenerOutcome.Completed;
        }, () =>
        {
            int slateId = process?.Id ?? -1;
            WriteAnnouncementEvidence(
                "citation-sheets",
                sheetsRegistered,
                sheetsOutcome,
                HeardFrom(sheetsHeard, slateId),
                sheetsHeard.Count(notification => notification.ProcessId != slateId),
                AnnouncementDiagnostics(logFile));
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// The committed demo-vault CSL style, copied into this project's
    /// output by a linked Content item.
    ///
    /// It is read from the OUTPUT DIRECTORY, never by walking up to a
    /// repo root: this gate downloads built binaries and runs with no
    /// checkout, so the repo does not exist at run time. Walking up
    /// passes locally and fails only on CI, which is how the first
    /// version of this shipped.
    /// </summary>
    private static string CitationStyleFixture()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "ieee.csl");
        Assert.True(
            File.Exists(path),
            $"The CSL fixture is missing at {path}. It is a linked Content " +
            "item in SlateWindows.AccessibilityTests.csproj and must be " +
            "copied to the output directory.");
        return path;
    }

    /// <summary>
    /// W4-5 (#737): the DEGRADED vault. Contract 5 says the leaf's
    /// notice region is the surface for a failed load — but every
    /// fixture in this suite loads cleanly, so the gate had never once
    /// seen that region populated, never axe-scanned it, and never
    /// checked that a user could reach it.
    ///
    /// §2.6 forbids SPEAKING bibliography copy at vault open, so the
    /// reason is deliberately not announced. That makes reachability
    /// the whole contract: if the notice is not in the tab order, a
    /// screen-reader user is told "0 entries" and has no route to why.
    /// </summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void CitationSurfaces_ADegradedVaultSurfacesTheReasonReachably()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(),
            $"slate-citations-degraded-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Degraded Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "cited.md"),
            "# Cited\n\nA citation [@knuth1984].\n");
        // Configured, and pointing at a file that is not there. Core's
        // set_bibliography_sources is all-or-nothing, so the seed fails
        // and the D-13 refusal takes over.
        File.WriteAllText(
            Path.Combine(vaultRoot, "slate.json"),
            "{\"citations\":{\"bibliography\":\"nowhere.bib\",\"cite_style\":\"ieee\"}}");

        Process? process = null;
        GateJourney.Run(nameof(CitationSurfaces_ADegradedVaultSurfacesTheReasonReachably), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-degraded-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "accessibility"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));

            AutomationElement leaves = WaitForElement(
                window, "RightPaneLeaves", TimeSpan.FromSeconds(30));
            OpenRailPanel(window, automation, "Bibliography");

            // The reason is on screen, verbatim, naming the source.
            AutomationElement? notice = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        notice = window
                            .FindAllDescendants()
                            .FirstOrDefault(node =>
                                (node.Properties.Name.ValueOrDefault ?? "")
                                    .Contains("nowhere.bib", StringComparison.OrdinalIgnoreCase)
                                && node.Properties.IsControlElement.ValueOrDefault);
                        return notice is not null;
                    },
                    TimeSpan.FromSeconds(20)),
                "the failed load surfaced no notice naming the source in the control view");

            // And a keyboard user can actually GET to it. Degradation
            // copy nobody can reach satisfies contract 5 on screen only.
            //
            // ANY element carrying the reason will do — the text sits
            // inside an ItemsControl, so it appears twice: once as the
            // non-focusable item container and once as the TextBlock
            // itself. Asking the first match is a coin flip on tree
            // order, which is how the first version of this assertion
            // failed against working code.
            Assert.True(
                window.FindAllDescendants().Any(node =>
                    (node.Properties.Name.ValueOrDefault ?? "")
                        .Contains("nowhere.bib", StringComparison.OrdinalIgnoreCase)
                    && node.Properties.IsControlElement.ValueOrDefault
                    && node.Properties.IsKeyboardFocusable.ValueOrDefault),
                "no element carrying the load-failure reason is reachable from "
                    + "the keyboard");

            // The refusal must not ALSO claim something false: sources
            // are configured here, so the no-sources sentence must not
            // appear beside the failure.
            Assert.DoesNotContain(
                window.FindAllDescendants()
                    .Select(node => node.Properties.Name.ValueOrDefault ?? ""),
                name => name.Contains(
                    "No bibliography sources configured", StringComparison.OrdinalIgnoreCase));

            AssertAxeClean(process, "bibliography-degraded");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W4-6 (#738) §W-C journey, per-surface: the .base tab (grid
    /// identity, §8.7 headers, quick filter via the grid-scoped
    /// Ctrl+F with Escape clearing, and a REAL F2 cell edit committed
    /// through the coordinator into the file), the Queries leaf, the
    /// DOCK leaf (dock a base file from the leaf, distinct
    /// BasesDockGrid id), the builder overlay (dialog focus-on-open,
    /// save-as-saved-query, Escape close), the saved-query TAB, the
    /// dashboard EDITOR overlay (focus-on-open, section authoring),
    /// and the dashboard TAB — each surface axe-scanned. Every
    /// element asserted here is one the contracts name; the
    /// degraded-vault twin lives with the unit facts (banner
    /// wording), because a broken .base still opens a healthy shell.
    /// </summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void BasesSurfaces_GridBuilderAndLeaves_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-bases-surfaces-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Bases Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "alpha.md"),
            "---\nstatus: todo\n---\n\n# Alpha\n\nBody.\n");
        File.WriteAllText(
            Path.Combine(vaultRoot, "beta.md"),
            "---\nstatus: done\n---\n\n# Beta\n\nBody.\n");
        File.WriteAllText(
            Path.Combine(vaultRoot, "Notes.base"),
            "filters: 'file.ext == \"md\"'\n" +
            "views:\n" +
            "  - type: table\n" +
            "    name: Main\n" +
            "    order:\n" +
            "      - file.name\n" +
            "      - note.status\n" +
            // W7-7 PR 3 (#1246): a second view shows the view picker
            // (collapsed for a single view) so its value can be asserted.
            "  - type: list\n" +
            "    name: Rows\n" +
            "    order:\n" +
            "      - file.name\n");

        Process? process = null;
        GateJourney.Run(nameof(BasesSurfaces_GridBuilderAndLeaves_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-bases-surfaces-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Bases"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            // Keyboard-driven journey: the launch-time foreground grab
            // is best-effort under the Windows foreground lock (another
            // app's recent input denies it), and every chord below
            // requires the window to actually be foreground.
            window.SetForeground();
            window.Focus();

            // Open the base from the files tree.
            AutomationElement filesTree = WaitForElement(
                window, "FilesTree", TimeSpan.FromSeconds(30));
            AutomationElement baseItem = WaitForTreeItemStartingWith(filesTree, automation, "Notes.base");
            baseItem.Patterns.SelectionItem.Pattern.Select();

            // The tab surface: grid identity + §8.7 headers.
            AutomationElement grid = WaitForElement(
                window, "BaseTabGrid", TimeSpan.FromSeconds(15));
            Assert.True(grid.Patterns.Grid.IsSupported, "Grid pattern missing");
            Assert.True(
                SpinWait.SpinUntil(
                    () => grid
                        .FindAllDescendants(automation.ConditionFactory.ByControlType(
                            ControlType.HeaderItem))
                        .Select(header => header.Name)
                        .ToHashSet(StringComparer.Ordinal)
                        .IsSupersetOf(["file.name", "note.status"]),
                    TimeSpan.FromSeconds(15)),
                "the base grid's core-labelled headers never materialized");
            // W7-7 PR 3 (#1246, R-4): the view picker's value is the active
            // view's name, never the BaseViewSummary record's dump.
            Assert.Equal(
                "Main",
                Assert.Single(WaitForElement(window, "BaseViewPicker", TimeSpan.FromSeconds(10))
                    .Patterns.Selection.Pattern.Selection.Value).Name);
            AssertAxeClean(process, "bases-tab");

            // Quick filter: grid-scoped Ctrl+F focuses the transient
            // field; typing narrows the count readout.
            AutomationElement firstCell = grid
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.Custom))
                .FirstOrDefault(cell =>
                    cell.Name.Contains("alpha", StringComparison.OrdinalIgnoreCase))
                ?? throw new Xunit.Sdk.XunitException("No alpha cell in the base grid.");
            // Foreground re-asserted at the keyboard boundary: another
            // app can re-take foreground between launch and this point
            // (measured locally: an unrelated always-on-top window
            // held focus and every chord went to it). The synthetic
            // Alt tap satisfies the Windows foreground lock — plain
            // SetForegroundWindow is DENIED to a background process.
            Keyboard.Press(VirtualKeyShort.ALT);
            window.SetForeground();
            Keyboard.Release(VirtualKeyShort.ALT);
            window.Focus();
            firstCell.Focus();
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_F);
            AutomationElement quickFilter = WaitForElement(
                window, "BaseQuickFilter", TimeSpan.FromSeconds(10));
            bool filterFocused = SpinWait.SpinUntil(
                () => quickFilter.Properties.HasKeyboardFocus.ValueOrDefault,
                TimeSpan.FromSeconds(10));
            if (!filterFocused)
            {
                AutomationElement? focused = automation.FocusedElement();
                throw new Xunit.Sdk.XunitException(
                    "Ctrl+F did not focus the quick filter; focus is on "
                    + $"'{focused?.Properties.AutomationId.ValueOrDefault}'"
                    + $"/'{focused?.Properties.Name.ValueOrDefault}'"
                    + $" ({focused?.Properties.ControlType.ValueOrDefault})"
                    + $" in '{focused?.Properties.ProcessId.ValueOrDefault}'"
                    + $" vs app {process.Id}");
            }
            Keyboard.Type("alpha");
            AutomationElement countReadout = WaitForElement(
                window, "BaseCountReadout", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => countReadout.Name.Contains(
                        "1 of", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(10)),
                $"the filtered count never arrived; readout: {countReadout.Name}");
            // Escape clears and returns focus to the content.
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => !countReadout.Name.Contains(
                        "1 of", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(10)),
                "Escape did not clear the transient filter");

            // The EDIT seam under real UIA (contract C7/C8): F2 on the
            // editable status cell opens the seeded editor; Enter
            // commits through the coordinator and the write lands in
            // the FILE.
            // CONTAINS, not equality (the alpha-cell finder's rule):
            // cell names are decorated beyond the raw value. "todo"
            // appears only in alpha's status cell in this fixture.
            AutomationElement statusCell = grid
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.Custom))
                .FirstOrDefault(cell =>
                    cell.Name.Contains("todo", StringComparison.OrdinalIgnoreCase))
                ?? throw new Xunit.Sdk.XunitException(
                    "No editable status cell in the base grid.");
            statusCell.Focus();
            PressKey(VirtualKeyShort.F2);
            AutomationElement? cellEditor = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        cellEditor = window.FindFirstDescendant(
                            automation.ConditionFactory.ByName("note.status edit"));
                        return cellEditor is not null;
                    },
                    TimeSpan.FromSeconds(10)),
                "F2 did not open the cell editor");
            Assert.True(
                SpinWait.SpinUntil(
                    () => cellEditor!.Properties.HasKeyboardFocus.ValueOrDefault,
                    TimeSpan.FromSeconds(10)),
                "the cell editor did not take focus");
            Keyboard.Type("todo-edited");
            PressKey(VirtualKeyShort.RETURN);
            // A paced read: this journey's spinning read met the app's
            // save on PR #1124, and a read open at the instant of the app's
            // rename refuses it (GateFile).
            _ = ExpectFileText(
                Path.Combine(vaultRoot, "alpha.md"),
                text => text.Contains("status: todo-edited", StringComparison.Ordinal),
                "the committed cell edit never reached the file.",
                nameof(BasesSurfaces_GridBuilderAndLeaves_AreClean),
                logDirectory,
                TimeSpan.FromSeconds(15));
            // The committed edit's vault event re-executes every Bases
            // surface (C9): the tab grid re-binds BEHIND the right
            // pane while the journey moves on, and an axe snapshot
            // mid-bind catches ON-SCREEN DataGridRows whose peers
            // still report null bounding rectangles (the axe rule the
            // CI runner tripped; 2-core timing — the rebind settles
            // long before this point locally). Wait the transient out
            // before the next scan; steady state converges instantly.
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window
                                .FindAllDescendants(automation.ConditionFactory
                                    .ByControlType(ControlType.DataItem))
                                .All(item =>
                                    item.Properties.IsOffscreen.ValueOrDefault
                                    || !item.Properties.BoundingRectangle
                                        .ValueOrDefault.IsEmpty);
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(15)),
                "the base grids never settled after the committed cell edit");

            // The Queries leaf renders and scans clean.
            AutomationElement leaves = WaitForElement(
                window, "RightPaneLeaves", TimeSpan.FromSeconds(10));
            OpenRailPanel(window, automation, "Queries");
            // The leaf BODY is a WPF Panel — no automation peer, no id
            // in the tree (the W4-5 lesson); presence is asserted via
            // its peered children.
            _ = WaitForElement(window, "QueriesRefresh", TimeSpan.FromSeconds(10));
            AssertAxeClean(process, "bases-queries-leaf");

            // Dock a base file from the leaf: the dock leaf reveals
            // with its OWN read-only surface (BasesDockGrid — the
            // D-12 distinct-id rule) and scans clean. This is the
            // basesDock LEAF_DELIVERED evidence.
            AutomationElement baseFilesList = WaitForElement(
                window, "QueriesBaseFilesList", TimeSpan.FromSeconds(10));
            AutomationElement baseFileItem = baseFilesList
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.ListItem))
                .FirstOrDefault()
                ?? throw new Xunit.Sdk.XunitException(
                    "No base files in the queries leaf.");
            baseFileItem.Patterns.SelectionItem.Pattern.Select();
            AutomationElement dockButton = WaitForElement(
                window, "QueriesDockBaseFile", TimeSpan.FromSeconds(10));
            dockButton.Patterns.Invoke.Pattern.Invoke();
            _ = WaitForElement(window, "BasesDockGrid", TimeSpan.FromSeconds(15));
            AssertAxeClean(process, "bases-dock-leaf");

            // The builder overlay opens as a DIALOG with focus moved
            // inside, scans clean, and Escape closes it (the W4-5
            // overlay lifecycle).
            AutomationElement newQuery = WaitForMenuItem(
                window, "BaseMenu", "BasesNewQueryMenuItem",
                TimeSpan.FromSeconds(10));
            newQuery.Patterns.Invoke.Pattern.Invoke();
            AutomationElement builderSheet = WaitForElement(
                window, "BaseQueryBuilderSheet", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => builderSheet
                        .FindAllDescendants()
                        .Any(descendant =>
                            descendant.Properties.HasKeyboardFocus.ValueOrDefault),
                    TimeSpan.FromSeconds(10)),
                "the builder overlay opened without moving focus into the dialog");
            AssertAxeClean(process, "bases-builder-overlay");

            // CB-19 (#1783, #1836): the combinator's list open, by the real chord. The scan
            // reaches the open list's own window, every row there says its place, and Escape
            // closes only the list: the builder stays, with the keys on the combinator.
            AutomationElement combinator = WaitForElement(window, "BuilderCombinator", TimeSpan.FromSeconds(10));
            ReassertForegroundForAChord(window);
            combinator.Focus();
            AssertEventuallyFocused(combinator, "the combinator took no keys.");
            PressChord(VirtualKeyShort.ALT, VirtualKeyShort.DOWN);
            Retry.WhileFalse(
                () => combinator.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Expanded,
                TimeSpan.FromSeconds(5));
            Assert.Equal(ExpandCollapseState.Expanded, combinator.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value);
            AssertAxeClean(process, "bases-builder-combinator-list-open");
            AssertTheListIsStillOpen(window, combinator, "bases-builder-combinator-list-open");
            AssertOpenListRowsSayTheirPlace(window, combinator);
            PressKey(VirtualKeyShort.ESCAPE);
            Retry.WhileFalse(
                () => combinator.Patterns.ExpandCollapse.PatternOrDefault?.ExpandCollapseState.ValueOrDefault != ExpandCollapseState.Expanded,
                TimeSpan.FromSeconds(5));
            Assert.True(
                window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("BaseQueryBuilderSheet")) is not null,
                "Escape with the combinator's list open closed the builder, not the list.");
            Assert.Equal(ExpandCollapseState.Collapsed, combinator.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value);
            AssertEventuallyFocused(combinator, "closing the combinator's list took the keys from it.");

            // Save the query from the overlay — the saved-query TAB
            // surface and the dashboard surfaces ride on it below.
            // The name is SET via the Value pattern and verified: an
            // unasserted focus + keyboard race left the box empty on
            // CI, the save refused (name needed), and the collapsed
            // empty list downstream read as a missing element. The
            // keyboard PATH itself is already proven by the F2 and
            // quick-filter legs.
            AutomationElement saveNameBox = WaitForElement(
                window, "BuilderSaveNameBox", TimeSpan.FromSeconds(10));
            saveNameBox.Patterns.Value.Pattern.SetValue("Journey query");
            Assert.True(
                SpinWait.SpinUntil(
                    () => string.Equals(
                        saveNameBox.Patterns.Value.Pattern.Value.ValueOrDefault,
                        "Journey query",
                        StringComparison.Ordinal),
                    TimeSpan.FromSeconds(5)),
                "the saved-query name never landed in the box");
            AutomationElement saveAsQuery = WaitForElement(
                window, "BuilderSaveAsSavedQuery", TimeSpan.FromSeconds(10));
            saveAsQuery.Patterns.Invoke.Pattern.Invoke();
            // A visible SaveError means the builder REFUSED — surface
            // the reason now, before Escape destroys the element.
            AutomationElement? builderError = null;
            _ = SpinWait.SpinUntil(
                () => (builderError = window.FindFirstDescendant(
                    automation.ConditionFactory.ByAutomationId("BuilderSaveError")))
                    is not null,
                TimeSpan.FromSeconds(2));
            if (builderError is not null)
            {
                throw new Xunit.Sdk.XunitException(
                    $"the builder refused the save: '{builderError.Name}'");
            }

            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "BuilderCombinator")) is null,
                    TimeSpan.FromSeconds(10)),
                "Escape did not close the builder overlay");

            // Run the saved query from the leaf: the saved-query TAB
            // carries the full Bases surface (contract C12) and scans
            // clean. The list collapses when EMPTY, so its absence is
            // ambiguous — the failure message distinguishes "leaf
            // never revealed" from "save never landed".
            OpenRailPanel(window, automation, "Queries");
            AutomationElement? savedList = null;
            if (!SpinWait.SpinUntil(
                () =>
                {
                    savedList = window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "QueriesSavedList"));
                    return savedList is not null;
                },
                TimeSpan.FromSeconds(10)))
            {
                bool leafRevealed = window.FindFirstDescendant(
                    automation.ConditionFactory.ByAutomationId("QueriesRefresh"))
                    is not null;
                bool emptyState = window.FindFirstDescendant(
                    automation.ConditionFactory.ByName("No saved queries"))
                    is not null;
                bool overlayStillOpen = window.FindFirstDescendant(
                    automation.ConditionFactory.ByAutomationId(
                        "BuilderSaveAsSavedQuery")) is not null;
                string appLog = ReadSharedLog(
                    Path.Combine(logDirectory, "slate-windows.log"));
                string logTail = appLog.Length > 800 ? appLog[^800..] : appLog;
                throw new Xunit.Sdk.XunitException(
                    "QueriesSavedList did not become available; "
                    + $"leafRevealed={leafRevealed}, emptyState={emptyState}, "
                    + $"builderStillOpen={overlayStillOpen}; app log tail: {logTail}");
            }
            AutomationElement? savedItem = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        savedItem = savedList!
                            .FindAllDescendants(automation.ConditionFactory
                                .ByControlType(ControlType.ListItem))
                            .FirstOrDefault(item => item.Name.Contains(
                                "Journey query", StringComparison.Ordinal));
                        return savedItem is not null;
                    },
                    TimeSpan.FromSeconds(10)),
                "the saved query never appeared in the queries leaf");
            savedItem!.Patterns.SelectionItem.Pattern.Select();
            AutomationElement runButton = WaitForElement(
                window, "QueriesRun", TimeSpan.FromSeconds(10));
            runButton.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByName("Base Journey query"))
                        is not null,
                    TimeSpan.FromSeconds(15)),
                "the saved-query tab surface never appeared");
            AssertAxeClean(process, "bases-saved-query-tab");

            // The dashboard editor overlay and the dashboard TAB
            // (contract C12): create one section over the saved query,
            // save, open, and scan both surfaces.
            OpenRailPanel(window, automation, "Queries");
            AutomationElement newDashboard = WaitForElement(
                window, "QueriesNewDashboard", TimeSpan.FromSeconds(10));
            newDashboard.Patterns.Invoke.Pattern.Invoke();
            AutomationElement editorName = WaitForElement(
                window, "DashboardEditorName", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => editorName.Properties.HasKeyboardFocus.ValueOrDefault,
                    TimeSpan.FromSeconds(10)),
                "the dashboard editor opened without focusing the name field");
            // Value pattern for the same determinism as the builder's
            // save-name entry (the focus assert above still proves the
            // dialog's focus-on-open contract).
            editorName.Patterns.Value.Pattern.SetValue("Journey board");
            Assert.True(
                SpinWait.SpinUntil(
                    () => string.Equals(
                        editorName.Patterns.Value.Pattern.Value.ValueOrDefault,
                        "Journey board",
                        StringComparison.Ordinal),
                    TimeSpan.FromSeconds(5)),
                "the dashboard name never landed in the box");
            AutomationElement queryPicker = WaitForElement(
                window, "DashboardEditorQueryPicker", TimeSpan.FromSeconds(10));
            queryPicker.Patterns.ExpandCollapse.Pattern.Expand();
            AutomationElement? pickerItem = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        pickerItem = queryPicker
                            .FindAllDescendants(automation.ConditionFactory
                                .ByControlType(ControlType.ListItem))
                            .FirstOrDefault(item => item.Name.Contains(
                                "Journey query", StringComparison.Ordinal));
                        return pickerItem is not null;
                    },
                    TimeSpan.FromSeconds(10)),
                "the saved query never appeared in the section picker");
            pickerItem!.Patterns.SelectionItem.Pattern.Select();
            // W7-7 PR 3 (#1246, R-4): the picker's value is the query's
            // name, exactly — never the SavedQuerySummary record's dump.
            Assert.True(
                SpinWait.SpinUntil(
                    () => queryPicker.Patterns.Selection.Pattern.Selection.Value is [{ } chosen]
                        && chosen.Name == "Journey query",
                    TimeSpan.FromSeconds(10)),
                "the section picker's selected item does not read the query's name");
            WaitForElement(window, "DashboardEditorAddSection", TimeSpan.FromSeconds(10))
                .Patterns.Invoke.Pattern.Invoke();
            AssertAxeClean(process, "bases-dashboard-editor");
            WaitForElement(window, "DashboardEditorSave", TimeSpan.FromSeconds(10))
                .Patterns.Invoke.Pattern.Invoke();
            AutomationElement? dashboardItem = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        dashboardItem = window
                            .FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("QueriesDashboardsList"))
                            ?.FindAllDescendants(automation.ConditionFactory
                                .ByControlType(ControlType.ListItem))
                            .FirstOrDefault(item => item.Name.Contains(
                                "Journey board", StringComparison.Ordinal));
                        return dashboardItem is not null;
                    },
                    TimeSpan.FromSeconds(10)),
                "the dashboard never appeared in the queries leaf");
            dashboardItem!.Patterns.SelectionItem.Pattern.Select();
            WaitForElement(window, "QueriesOpenDashboard", TimeSpan.FromSeconds(10))
                .Patterns.Invoke.Pattern.Invoke();
            _ = WaitForElement(window, "DashboardSurface", TimeSpan.FromSeconds(15));
            _ = WaitForElement(window, "DashboardSection0Grid", TimeSpan.FromSeconds(15));
            AssertAxeClean(process, "bases-dashboard-tab");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W4-7 (#739) §W-C journey, per-surface: the history leaf via the
    /// slate.history.showPanel menu route, real in-app saves creating
    /// version rows, the day-group + markers toggle, a core
    /// StructuredDiff walkthrough via the per-row Compare, the Deleted
    /// segment with its standing footer, and a REAL restore through
    /// the production confirmation dialog landing on disk — each
    /// surface axe-scanned. Honors the recorded journey traps
    /// (foreground re-assert, async Invoke settle, panel-no-peer).
    /// </summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void HistorySurfaces_LeafDiffAndRestore_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-history-surfaces-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "History Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "alpha.md"),
            "# Alpha\n\nOriginal body.\n");

        Process? process = null;
        GateJourney.Run(nameof(HistorySurfaces_LeafDiffAndRestore_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-history-surfaces-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "history"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            // Open the note and create two REAL versions via in-app
            // saves (files bind to an op-log on their first Slate
            // save).
            AutomationElement filesTree = WaitForElement(
                window, "FilesTree", TimeSpan.FromSeconds(30));
            AutomationElement noteItem = WaitForTreeItemStartingWith(filesTree, automation, "alpha.md");
            noteItem.Patterns.SelectionItem.Pattern.Select();
            AutomationElement editor = WaitForEditor(
                window, automation, "alpha.md editor", TimeSpan.FromSeconds(10));
            Keyboard.Press(VirtualKeyShort.ALT);
            window.SetForeground();
            Keyboard.Release(VirtualKeyShort.ALT);
            editor.Focus();
            Keyboard.Type("first revision ");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_S);
            _ = ExpectFileText(
                Path.Combine(vaultRoot, "alpha.md"),
                text => text.Contains("first revision", StringComparison.Ordinal),
                "the first in-app save never reached disk.",
                nameof(HistorySurfaces_LeafDiffAndRestore_AreClean),
                logDirectory,
                TimeSpan.FromSeconds(10));
            Keyboard.Type("second revision ");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_S);
            _ = ExpectFileText(
                Path.Combine(vaultRoot, "alpha.md"),
                text => text.Contains("second revision", StringComparison.Ordinal),
                "the second in-app save never reached disk.",
                nameof(HistorySurfaces_LeafDiffAndRestore_AreClean),
                logDirectory,
                TimeSpan.FromSeconds(10));

            // slate.history.showPanel: the chordless menu route
            // (contract H11) reveals the leaf.
            AutomationElement showHistory = WaitForMenuItem(
                window, "WorkspaceMenu", "ShowHistoryPanelMenuItem",
                TimeSpan.FromSeconds(10));
            showHistory.Patterns.Invoke.Pattern.Invoke();
            // The leaf BODY is a WPF Panel — presence via peered
            // children (the W4-5 lesson).
            _ = WaitForElement(
                window, "HistorySegmentThisNote", TimeSpan.FromSeconds(10));
            // The scope group name rides a peered landmark (H2) — a
            // name on the bare panel would be DROPPED from UIA (red
            // team round 1).
            Assert.NotNull(window.FindFirstDescendant(
                automation.ConditionFactory.ByName("History scope")));
            AutomationElement versionHeader = WaitForElement(
                window, "HistoryVersionHeader", TimeSpan.FromSeconds(15));
            Assert.Contains(
                "version", versionHeader.Name, StringComparison.OrdinalIgnoreCase);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindAllDescendants(
                        automation.ConditionFactory.ByControlType(ControlType.Group))
                        .Any(candidate =>
                            (candidate.Properties.AutomationId.ValueOrDefault ?? "")
                                .StartsWith("HistoryDay", StringComparison.Ordinal)),
                    TimeSpan.FromSeconds(15)),
                "no day group appeared after two in-app saves");
            // The composed row name reaches UIA: one Group per version
            // row carrying "{date}, {core fragment}" (H3 — red team
            // round 1: a plain Border host published NOTHING).
            AutomationElement versionRow = window
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.Group))
                .FirstOrDefault(candidate =>
                    (candidate.Properties.AutomationId.ValueOrDefault ?? "")
                        .StartsWith("HistoryRow", StringComparison.Ordinal))
                ?? throw new Xunit.Sdk.XunitException(
                    "no peered version-row Group reached UIA");
            Assert.Contains(",", versionRow.Name, StringComparison.Ordinal);

            // The markers toggle re-filters without a re-query, and the
            // header count (core's marker-INCLUSIVE TotalFiltered, H3)
            // never moves. Every toggle rebuilds the panel, so the
            // probe RE-ACQUIRES the checkbox each poll and treats a
            // disconnected element as "not yet" (stale-element trap —
            // red team round 1).
            string headerBeforeMarkers = versionHeader.Name;
            bool MarkersToggleReads(ToggleState desired)
            {
                try
                {
                    AutomationElement? current = window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "HistoryShowMarkers"));
                    return current is not null
                        && current.Patterns.Toggle.Pattern.ToggleState.Value
                            == desired;
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return false;
                }
            }
            AutomationElement markers = WaitForElement(
                window, "HistoryShowMarkers", TimeSpan.FromSeconds(10));
            markers.Patterns.Toggle.Pattern.Toggle();
            Assert.True(
                SpinWait.SpinUntil(
                    () => MarkersToggleReads(ToggleState.On),
                    TimeSpan.FromSeconds(10)),
                "the markers toggle never reached the On state");
            Assert.Equal(
                headerBeforeMarkers,
                WaitForElement(
                    window, "HistoryVersionHeader", TimeSpan.FromSeconds(5)).Name);
            markers = WaitForElement(
                window, "HistoryShowMarkers", TimeSpan.FromSeconds(5));
            markers.Patterns.Toggle.Pattern.Toggle();
            Assert.True(
                SpinWait.SpinUntil(
                    () => MarkersToggleReads(ToggleState.Off),
                    TimeSpan.FromSeconds(10)),
                "the markers toggle never returned to the Off state");

            // A per-row Compare on the OLDEST row (a real delta —
            // the newest row would diff against itself and publish
            // zero operations) publishes core's StructuredDiff
            // walkthrough: the AudioSummary header AND at least one
            // single-stop operation element (H5 — red team round 1:
            // the summary alone gated nothing).
            AutomationElement? compareButton = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        compareButton = window
                            .FindAllDescendants(automation.ConditionFactory
                                .ByControlType(ControlType.Button))
                            .LastOrDefault(button =>
                                (button.Name ?? "").StartsWith(
                                    "Compare,", StringComparison.Ordinal));
                        return compareButton is not null;
                    },
                    TimeSpan.FromSeconds(10)),
                "no per-row Compare button appeared");
            compareButton!.Patterns.Invoke.Pattern.Invoke();
            AutomationElement diffSummary = WaitForElement(
                window, "HistoryDiffSummary", TimeSpan.FromSeconds(15));
            Assert.False(
                string.IsNullOrWhiteSpace(diffSummary.Name),
                "the diff summary is empty");
            AutomationElement diffOperation = WaitForElement(
                window, "HistoryDiffOp0", TimeSpan.FromSeconds(10));
            Assert.False(
                string.IsNullOrWhiteSpace(diffOperation.Name),
                "the first diff operation carries no accessible sentence");
            AssertAxeClean(process, "history-this-note");

            // The Deleted segment: the recorded empty state + the
            // standing footer, both verbatim (H2/H10).
            AutomationElement deletedSegment = WaitForElement(
                window, "HistorySegmentDeleted", TimeSpan.FromSeconds(10));
            deletedSegment.Patterns.SelectionItem.Pattern.Select();
            AutomationElement deletedEmpty = WaitForElement(
                window, "HistoryDeletedEmpty", TimeSpan.FromSeconds(15));
            Assert.Equal("No recently deleted files.", deletedEmpty.Name);
            AutomationElement deletedFooter = WaitForElement(
                window, "HistoryDeletedFooter", TimeSpan.FromSeconds(10));
            Assert.Equal(
                "Files deleted before Slate saved them go to the system Trash.",
                deletedFooter.Name);
            AssertAxeClean(process, "history-deleted");
            AutomationElement thisNoteSegment = WaitForElement(
                window, "HistorySegmentThisNote", TimeSpan.FromSeconds(10));
            thisNoteSegment.Patterns.SelectionItem.Pattern.Select();

            // A REAL restore through the production confirmation
            // dialog: the oldest version's body lands back on disk and
            // the restore appends a new head row (history never
            // rewrites).
            AutomationElement? restoreButton = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        restoreButton = window
                            .FindAllDescendants(automation.ConditionFactory
                                .ByControlType(ControlType.Button))
                            .LastOrDefault(button =>
                                (button.Name ?? "").StartsWith(
                                    "Restore,", StringComparison.Ordinal));
                        return restoreButton is not null;
                    },
                    TimeSpan.FromSeconds(10)),
                "no per-row Restore button appeared");
            restoreButton!.Patterns.Invoke.Pattern.Invoke();
            // The modal is its own top-level window titled
            // "Restore version?" with the PINNED Cancel/Restore
            // buttons (H7) — confirm via Restore.
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        Window[] modals = window.ModalWindows;
                        Window? confirm = modals.FirstOrDefault(candidate =>
                            candidate.Title.Contains(
                                "Restore version?", StringComparison.Ordinal));
                        if (confirm is null)
                        {
                            return false;
                        }
                        // No Asserts inside the poll: a modal that
                        // enumerates before its buttons materialize is
                        // "not yet", never a failure.
                        AutomationElement[] buttons = confirm
                            .FindAllDescendants(automation.ConditionFactory
                                .ByControlType(ControlType.Button));
                        AutomationElement? cancel = buttons
                            .FirstOrDefault(button =>
                                string.Equals(
                                    button.Name,
                                    "Cancel",
                                    StringComparison.Ordinal));
                        AutomationElement? restore = buttons
                            .FirstOrDefault(button =>
                                string.Equals(
                                    button.Name,
                                    "Restore",
                                    StringComparison.Ordinal));
                        if (cancel is null || restore is null)
                        {
                            return false;
                        }
                        restore.Patterns.Invoke.Pattern.Invoke();
                        return true;
                    },
                    TimeSpan.FromSeconds(15)),
                "the restore confirmation dialog with its pinned "
                + "Cancel/Restore buttons never appeared");
            _ = ExpectFileText(
                Path.Combine(vaultRoot, "alpha.md"),
                text => !text.Contains("second revision", StringComparison.Ordinal),
                "the restore never landed on disk.",
                nameof(HistorySurfaces_LeafDiffAndRestore_AreClean),
                logDirectory,
                TimeSpan.FromSeconds(15));
            // Success returns focus to the NEW HEAD row — exactly
            // HistoryRow0, not the anchor row or its buttons, whose
            // ids also start with "HistoryRow" (H7 / WCAG 2.4.3;
            // round 2 tightened the gate). The reload is
            // asynchronous, so the focus request is consumed only
            // after the publish renders the fresh rows (round 1:
            // four agents found the pre-publish focus race).
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        AutomationElement? focused = automation.FocusedElement();
                        return string.Equals(
                            focused?.Properties.AutomationId.ValueOrDefault,
                            "HistoryRow0",
                            StringComparison.Ordinal);
                    },
                    TimeSpan.FromSeconds(15)),
                "focus never landed on the new head row after the restore");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W4-8 (#740) §W-C journey: the Sync leaf behind the rail over a
    /// fixture vault carrying three REAL provider markers — a
    /// <c>.git</c> directory, a <c>.stfolder</c>, and the vault's own
    /// path nested under a directory named <c>OneDrive</c>. All three
    /// arms read only in-vault entries or the vault's own path, so the
    /// fixture stays deterministic on every machine with zero
    /// environment dependence, and Syncthing + OneDrive (both Medium)
    /// also render the multi-sync warning row through the axe scan.
    /// The OneDrive nesting is load-bearing, not decoration: that arm
    /// alone yields CANONICALIZED evidence, so it is the only one whose
    /// path carries a <c>\\?\</c> prefix before SD9 normalization —
    /// asserting on Git's relative <c>.git</c> literal could never
    /// fail (red team round 1). Covers the populated report, the
    /// composed provider-row name reaching UIA, the Evidence
    /// disclosure with its SD9-normalized paths, the chordless
    /// slate.diagnostics.refreshSync menu route, and the SD8 marker
    /// watcher end-to-end via a FOURTH marker planted mid-session —
    /// the one link no unit fact covers. Honors the recorded journey
    /// traps (no Asserts inside SpinUntil, re-acquire after every
    /// publish, async Invoke settle).
    /// </summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void SyncDiagnostics_LeafReportAndRefresh_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-sync-diagnostics-{Guid.NewGuid():N}");
        // The vault sits under a directory named exactly "OneDrive" so
        // core's OneDrive path-COMPONENT arm fires. That arm is the one
        // whose evidence is the CANONICALIZED vault path — on Windows a
        // `\\?\C:\...` verbatim path — which is what makes the SD9
        // normalization assertion below a real gate. Git's and
        // Syncthing's evidence are relative literals (".git",
        // ".stfolder") that never pass through the boundary at all, so
        // asserting on them could never fail (red team round 1).
        string vaultRoot = Path.Combine(testRoot, "OneDrive", "Sync Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "alpha.md"),
            "# Alpha\n\nOriginal body.\n");
        // Provider-REAL markers (SD11): core's Git arm fires on
        // `{root}/.git` existing and its Syncthing arm on a
        // `{root}/.stfolder` DIRECTORY. Neither arm reads the
        // environment, the home directory, or an installed client, and
        // the OneDrive arm above reads only the vault's own path — so
        // the count below is a fact about the fixture, not the machine.
        // Syncthing and OneDrive are both Medium risk, so this fixture
        // also renders the multi-sync warning row through the axe scan.
        Directory.CreateDirectory(Path.Combine(vaultRoot, ".git"));
        Directory.CreateDirectory(Path.Combine(vaultRoot, ".stfolder"));

        Process? process = null;
        GateJourney.Run(nameof(SyncDiagnostics_LeafReportAndRefresh_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-sync-diagnostics-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "sync-diagnostics"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            // The rail is the reveal route, through More panels (DS-16): SD7 registers no showPanel
            // command for this leaf on either platform, so there is no
            // menu path to the surface — only the refresh below.
            AutomationElement leaves = WaitForElement(
                window, "RightPaneLeaves", TimeSpan.FromSeconds(30));
            OpenRailPanel(window, automation, "Sync");

            // Every publish CLEARS and rebuilds the surface, so every
            // element handle held across one is dead. Each probe below
            // re-acquires from the window and reads a COM fault as
            // "not yet" (the recorded stale-element trap).
            string? HeaderName()
            {
                try
                {
                    return window.FindFirstDescendant(automation.ConditionFactory
                        .ByAutomationId("SyncDiagnosticsHeader"))?.Name;
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return null;
                }
            }

            // The leaf BODY is a WPF Panel — no peer, no id in the tree
            // (the W4-5 lesson); presence rides its peered children. The
            // vault-open probe is ASYNC (SD4 arm-then-probe), so the
            // count header is POLLED rather than asserted once.
            Assert.True(
                SpinWait.SpinUntil(
                    () => HeaderName() is { } name
                        && name.Contains(
                            "3 systems detected", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(30)),
                "the sync header never reported the three planted markers; "
                + $"last header name: '{HeaderName()}'");

            // The COMPOSED row name reaches UIA: one Group per provider
            // named "{DisplayName}: {risk word}. {Recommendation}" (SD3)
            // — a name on a bare Border publishes NOTHING, which is why
            // the row rides AutomationNamedRowBorder.
            AutomationElement gitRow = WaitForElement(
                window, "SyncDiagnosticsProviderGit", TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Group, gitRow.ControlType);
            Assert.Contains("Git", gitRow.Name, StringComparison.Ordinal);
            // Core's normative recommendation, relayed verbatim (SD1).
            // A SUBSTRING, not equality: the host does not own this
            // sentence and a copy edit in core must not break the
            // journey on wording it only relays.
            Assert.Contains(
                "This vault is a Git working tree",
                gitRow.Name,
                StringComparison.Ordinal);

            // The Evidence disclosure is a SEPARATE operable sibling of
            // the row (SD3(3)); each path inside is its own focusable
            // line, verbatim from core and normalized at the SD9
            // boundary — a `\\?\` prefix reaching a reader is the defect
            // that boundary exists to prevent. ONEDRIVE, not Git: this
            // arm's evidence IS the canonicalized vault path, so on
            // Windows it carries the verbatim prefix before
            // normalization and the assertion below can actually fail.
            AutomationElement evidence = WaitForElement(
                window, "SyncDiagnosticsEvidenceOneDrive", TimeSpan.FromSeconds(10));
            Assert.True(
                evidence.Patterns.ExpandCollapse.IsSupported,
                "the OneDrive Evidence disclosure does not expose ExpandCollapse");
            evidence.Patterns.ExpandCollapse.Pattern.Expand();
            AutomationElement? evidenceLine = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            evidenceLine = window
                                .FindAllDescendants(automation.ConditionFactory
                                    .ByControlType(ControlType.Text))
                                .FirstOrDefault(candidate =>
                                    (candidate.Properties.AutomationId
                                        .ValueOrDefault ?? "").StartsWith(
                                            "SyncDiagnosticsEvidenceOneDrivePath",
                                            StringComparison.Ordinal)
                                    && candidate.Properties.IsKeyboardFocusable
                                        .ValueOrDefault
                                    && !string.IsNullOrWhiteSpace(candidate.Name));
                            return evidenceLine is not null;
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "no focusable OneDrive evidence line reached UIA after expanding "
                + "the disclosure");
            // The canon-derived path reached the reader with its prefix
            // stripped — and still names the vault, so normalization
            // cannot pass by emptying the line.
            Assert.False(
                evidenceLine!.Name.StartsWith(@"\\?\", StringComparison.Ordinal),
                $"an evidence path kept its verbatim prefix: '{evidenceLine.Name}'");
            Assert.Contains(
                "Sync Vault", evidenceLine.Name, StringComparison.Ordinal);
            AssertAxeClean(process, "sync-diagnostics");

            // The chordless slate.diagnostics.refreshSync route (SD7):
            // the menu item re-runs detection idempotently and never
            // reveals the leaf. Invoke is ASYNC, and the publish rebuilds
            // the whole surface, so the settle poll re-acquires the
            // header and the row every pass and expects the SAME count —
            // refresh republishes without wrecking the surface.
            AutomationElement refreshItem = WaitForMenuItem(
                window, "WorkspaceMenu", "RefreshSyncDiagnosticsMenuItem",
                TimeSpan.FromSeconds(10));
            refreshItem.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        if (HeaderName() is not { } name
                            || !name.Contains(
                                "3 systems detected", StringComparison.Ordinal))
                        {
                            return false;
                        }
                        try
                        {
                            return window.FindFirstDescendant(
                                automation.ConditionFactory.ByAutomationId(
                                    "SyncDiagnosticsProviderGit")) is not null;
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(15)),
                "the sync leaf never re-resolved after the refresh command; "
                + $"last header name: '{HeaderName()}'");

            // THE WATCHER, end to end (SD8) — the link no unit fact
            // covers. Core's LiveSync arm fires on
            // `.obsidian/plugins/obsidian-livesync/` holding a
            // manifest.json; creating that chain churns the WATCHED
            // vault root, and the manifest is on disk long before the
            // 2.5 s trailing debounce (10 s ceiling) elapses, so the
            // re-detection that fires sees all four markers. The
            // timeout is deliberately generous: debounce + ceiling +
            // two FFI calls, never a tight race.
            string livesyncDirectory = Path.Combine(
                vaultRoot, ".obsidian", "plugins", "obsidian-livesync");
            Directory.CreateDirectory(livesyncDirectory);
            File.WriteAllText(
                Path.Combine(livesyncDirectory, "manifest.json"),
                "{\"id\":\"obsidian-livesync\"}");
            Assert.True(
                SpinWait.SpinUntil(
                    () => HeaderName() is { } name
                        && name.Contains(
                            "4 systems detected", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(30)),
                "the marker watcher never republished after a fourth marker "
                + $"landed mid-session; last header name: '{HeaderName()}'");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }


    /// <summary>
    /// W5-1 (#741): the command palette end to end — open by chord, filter,
    /// the composed row name, invoke, and focus restore, with an axe scan
    /// over the open overlay.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The unit facts rank against the real core engine but never render,
    /// so everything UIA-visible is unproven until here: whether the
    /// overlay's window-relative Visibility binding actually resolves (the
    /// FallbackValue=Collapsed trap that shipped twice), whether the
    /// composed row name reaches a client, and whether the grouped list
    /// publishes headers rather than swallowing them.
    /// </para>
    /// <para>
    /// Text goes in through the ValuePattern rather than synthetic
    /// keystrokes, and the foreground is re-asserted before input — both
    /// recorded journey traps.
    /// </para>
    /// </remarks>
    [Fact]
    public void CommandPalette_OpensFiltersInvokesAndRestoresFocus_IsClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-command-palette-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Palette Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "alpha.md"),
            "# Alpha\n\nOriginal body.\n");

        Process? process = null;
        GateJourney.Run(nameof(CommandPalette_OpensFiltersInvokesAndRestoresFocus_IsClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-command-palette-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "command-palette"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            // The right pane is the observable the invocation leg asserts
            // on, so read its starting state before anything opens.
            bool RightPaneVisible()
            {
                try
                {
                    return window.FindFirstDescendant(automation.ConditionFactory
                        .ByAutomationId("RightPaneLeaves")) is not null;
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return false;
                }
            }

            // WAIT FOR THE VAULT, not merely for the window. The palette
            // refuses to open with no vault and deliberately leaves its
            // flag false (contract P14), so a chord sent between window
            // and vault is correctly swallowed — the app is right and the
            // journey would be racing it. The rail only exists once a
            // vault is open, so it is the readiness signal.
            _ = WaitForElement(window, "RightPaneLeaves", TimeSpan.FromSeconds(30));

            bool rightPaneAtStart = RightPaneVisible();

            // --- open by chord (PD-2) ---------------------------------
            // Put keyboard focus on a real element first. A freshly shown
            // window can have NO WPF keyboard focus at all, and the chord
            // rides Window.PreviewKeyDown, which needs focus inside the
            // window to see the key — measured, after a run where the
            // focused element reported neither id nor name and the chord
            // vanished.
            WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(10)).Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);

            AutomationElement overlay = WaitForElement(
                window, "CommandPalette", TimeSpan.FromSeconds(10));
            Assert.Equal("Command Palette", overlay.Name);

            // Focus lands in the search field, not on the overlay root:
            // a palette that opens without a caret is a palette you have
            // to click into.
            AutomationElement search = WaitForElement(
                window, "CommandPaletteSearch", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return search.Properties.HasKeyboardFocus.ValueOrDefault;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the palette opened without focusing its search field");

            // Axe over the OPEN palette: the overlay, the grouped result
            // list, every row name, and the headers — the whole surface
            // W5-1 owns.
            AssertAxeClean(process, "command-palette");

            // --- filter ------------------------------------------------
            search.Patterns.Value.Pattern.SetValue("right pane");

            // The COMPOSED row name is the P6 contract: one accessible
            // name per row carrying the label AND the spoken chord. The
            // bolded runs, the visible chord, and any unavailability
            // caption are presentation-only and must contribute no stops
            // — so this exact string is what a screen reader hears.
            AutomationElement results = WaitForElement(
                window, "CommandPaletteResults", TimeSpan.FromSeconds(10));
            AutomationElement? togglePaneRow = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            togglePaneRow = results
                                .FindAllDescendants(automation.ConditionFactory
                                    .ByControlType(ControlType.ListItem))
                                .FirstOrDefault(item => string.Equals(
                                    item.Name,
                                    "Toggle Right Pane, Control Alt I",
                                    StringComparison.Ordinal));
                            return togglePaneRow is not null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "no palette row published the composed name "
                + "'Toggle Right Pane, Control Alt I'; names seen: "
                + string.Join(" | ", ListItemNames(automation, results)));

            // Section headers reach the tree as their own elements — the
            // palette groups by the section core PLACED each row in, and
            // a header swallowed into a bare Panel would publish nothing.
            // The list may still be republishing its rows, so the read is
            // retried until one pass over the list completes, and the
            // header is looked for in that pass.
            string[] resultNames = [];
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            resultNames = [.. results.FindAllDescendants().Select(element => element.Name)];
                            return true;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "every read of the palette's results met an element that left the list, for 10 s");
            Assert.Contains("View", resultNames);

            // A SECOND scan, now that the box has text in it (#1106). The
            // Fluent TextBox template reveals a clear button once the box
            // is non-empty and keyboard focus is inside it, and that
            // button published a Segoe MDL2 private-use glyph as its
            // accessible name. Every axe scan in this suite until W5-1
            // walked past an EMPTY box, which is exactly why a defect
            // shared by every TextBox in the app stayed hidden since W1.
            // The gap was never the rule — it was that nothing typed
            // first. This is the leg that closes it.
            AssertAxeClean(process, "command-palette-filtered");

            // --- text editing survives the modal swallow ---------------
            // The overlay swallows shell chords so they cannot fire
            // underneath it, and the first version swallowed EVERY
            // modified key — which killed Ctrl+A, Ctrl+C, Ctrl+V and
            // Shift-selection inside the palette's own search box, because
            // TextBox reaches those through InputBindings and WPF runs
            // InputBindings only for UNHANDLED key events. Ctrl+A then
            // Delete discriminates: with Ctrl+A swallowed the caret sits
            // at the end and Delete removes nothing.
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
            PressKey(VirtualKeyShort.DELETE);
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return string.IsNullOrEmpty(
                                search.Patterns.Value.Pattern.Value.ValueOrDefault);
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(5)),
                "Ctrl+A did not reach the palette's search box — the modal "
                + "swallow is eating text-editing chords. Query is still: "
                + $"'{search.Patterns.Value.Pattern.Value.ValueOrDefault}'");

            // Put the filter back for the invocation leg.
            search.Patterns.Value.Pattern.SetValue("right pane");
            togglePaneRow = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            togglePaneRow = results
                                .FindAllDescendants(automation.ConditionFactory
                                    .ByControlType(ControlType.ListItem))
                                .FirstOrDefault(item => string.Equals(
                                    item.Name,
                                    "Toggle Right Pane, Control Alt I",
                                    StringComparison.Ordinal));
                            return togglePaneRow is not null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the filtered row did not come back after retyping");

            // --- invoke, and assert the command actually ran -----------
            // Selection is view-model-authoritative, so drive it the way a
            // user does rather than by setting SelectedItem. The row the
            // poll found can be one the next rank's publication is about to
            // replace (#1913), so the select re-finds it on a vanished-element
            // fault and checks it stuck; P7 then keeps the selection by id.
            SelectPaletteRow(results, automation, "Toggle Right Pane, Control Alt I", togglePaneRow!);
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            PressKey(VirtualKeyShort.ENTER);

            // The palette closes on success only, and the right pane flips.
            Assert.True(
                SpinWait.SpinUntil(
                    () => RightPaneVisible() != rightPaneAtStart,
                    TimeSpan.FromSeconds(10)),
                "invoking Toggle Right Pane from the palette did not change "
                + "the right pane's visibility — the registry round-trip "
                + "reached no live command.");

            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("CommandPalette")) is null;
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the palette stayed open after a successful invocation");

            // --- PD-2: the chord re-opens rather than toggling ---------
            // Round 2 gate: reverting the re-open branch failed NOTHING,
            // because every other chord press in this journey starts from a
            // CLOSED palette. Pressing it while open must clear the query,
            // not close the overlay and not sit inert.
            // The palette is CLOSED here (the invocation above dismissed
            // it), so the chord must first re-open it — otherwise this leg
            // exercises the ordinary open path and passes whether or not
            // the re-open branch exists, which is exactly how it shipped.
            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
            _ = WaitForElement(window, "CommandPalette", TimeSpan.FromSeconds(10));
            AutomationElement reopened = WaitForElement(
                window, "CommandPaletteSearch", TimeSpan.FromSeconds(10));
            reopened.Patterns.Value.Pattern.SetValue("zzznothing");
            Assert.Equal(
                "zzznothing",
                reopened.Patterns.Value.Pattern.Value.ValueOrDefault);

            // NOW press it while OPEN — the branch under test.
            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("CommandPalette")) is not null
                                && string.IsNullOrEmpty(
                                    window.FindFirstDescendant(automation.ConditionFactory
                                        .ByAutomationId("CommandPaletteSearch"))
                                    ?.Patterns.Value.Pattern.Value.ValueOrDefault);
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "Ctrl+Shift+P while open did not re-open the palette with a "
                + "cleared query — PD-2 says it re-opens rather than toggling.");

            // --- Escape closes and restores focus ----------------------
            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
            _ = WaitForElement(window, "CommandPalette", TimeSpan.FromSeconds(10));
            PressKey(VirtualKeyShort.ESCAPE);

            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("CommandPalette")) is null;
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "Escape did not close the palette");

            // A closed palette must publish no part of itself to the
            // CONTROL view, which is the view an AT walks.
            //
            // Measured, not assumed: all three elements remain in the UIA
            // RAW tree when closed, and FindFirstDescendant misses them
            // because WPF drops invisible elements from the control view.
            // That means the children's own Visibility bindings are
            // redundant on this runtime — kept for consistency with Quick
            // Open, not because they are load-bearing — and this assertion
            // pins the observable rather than the mechanism.
            foreach (string id in new[] { "CommandPaletteSearch", "CommandPaletteResults" })
            {
                Assert.True(
                    SpinWait.SpinUntil(
                        () =>
                        {
                            try
                            {
                                return window.FindFirstDescendant(automation.ConditionFactory
                                    .ByAutomationId(id)) is null;
                            }
                            catch (System.Runtime.InteropServices.COMException)
                            {
                                return true;
                            }
                        },
                        TimeSpan.FromSeconds(5)),
                    $"{id} stayed in the UIA tree after the palette closed");
            }

            // Focus must land somewhere real. A dismissed overlay that
            // leaves focus on the window root strands a keyboard user.
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            AutomationElement focused = automation.FocusedElement();
                            return focused is not null
                                && !string.Equals(
                                    focused.Properties.AutomationId.ValueOrDefault,
                                    "Slate.MainWindow",
                                    StringComparison.Ordinal);
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "closing the palette left focus on the window root");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W5-2 (#742): the vault-search overlay end to end — open by chord,
    /// the composed one-stop row names over a fixture vault, activation
    /// asserted by EFFECT on the editor document, Esc focus restore to
    /// the pre-open element, and the control-view teardown of every
    /// SearchOverlay* id, with axe scans over both the empty and the
    /// typed overlay.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The unit facts run the pipeline against a fake source and never
    /// render, so everything UIA-visible is unproven until here: whether
    /// the window-relative Visibility binding resolves (the
    /// FallbackValue=Collapsed trap that shipped twice), whether the
    /// composed S4 row name reaches a client as ONE stop, and whether
    /// activation actually opens the hit.
    /// </para>
    /// <para>
    /// Every recorded journey trap is honoured: the journey waits for
    /// the VAULT (the rail), not merely the window; the foreground is
    /// re-asserted before every chord; text goes in through the
    /// ValuePattern rather than synthetic keystrokes; and assertions
    /// key on AutomationId + Name.
    /// </para>
    /// <para>
    /// The typed axe scan exists because of #1106: the Fluent TextBox
    /// clear button appears only once the box has text and focus, and
    /// its unnamed glyph hid from every empty-box scan since W1. #1106
    /// is fixed; this leg keeps it fixed for the search box.
    /// </para>
    /// </remarks>
    [Fact]
    public void SearchOverlay_OpensSearchesActivatesAndRestoresFocus_IsClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-search-overlay-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Search Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        // Two fixture files carry the pinned token, one does not — so the
        // query has a known hit set and the composed row names are
        // predictable up to core's snippet windowing.
        File.WriteAllText(
            Path.Combine(vaultRoot, "meridian-alpha.md"),
            "# Alpha\n\nThe meridian crosses the alpha field.\n");
        File.WriteAllText(
            Path.Combine(vaultRoot, "meridian-beta.md"),
            "# Beta\n\nA second meridian sits in the beta note.\n");
        File.WriteAllText(
            Path.Combine(vaultRoot, "quiet.md"),
            "# Quiet\n\nNothing to find here.\n");

        Process? process = null;
        GateJourney.Run(nameof(SearchOverlay_OpensSearchesActivatesAndRestoresFocus_IsClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-search-overlay-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "search-overlay"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            // WAIT FOR THE VAULT, not merely for the window (the palette
            // journey's recorded trap): the overlay refuses to open with
            // no vault (it announces SearchNeedsVault and stays closed),
            // so a chord sent between window and vault is correctly
            // swallowed and the journey would be racing the app. The
            // right-pane rail only exists once a vault is open.
            _ = WaitForElement(window, "RightPaneLeaves", TimeSpan.FromSeconds(30));

            // --- open by chord ----------------------------------------
            // Put keyboard focus on a real element first: a freshly
            // shown window can have NO WPF keyboard focus at all, and
            // the chord rides Window.PreviewKeyDown.
            WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(10)).Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_F);

            AutomationElement overlay = WaitForElement(
                window, "SearchOverlay", TimeSpan.FromSeconds(10));
            Assert.Equal("Search Vault", overlay.Name);

            // Focus lands IN the search box, not on the overlay root: an
            // overlay that opens without a caret is one you have to
            // click into.
            AutomationElement search = WaitForElement(
                window, "SearchOverlaySearch", TimeSpan.FromSeconds(10));
            Assert.Equal("Search vault", search.Name);
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return search.Properties.HasKeyboardFocus.ValueOrDefault;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the search overlay opened without focusing its search box");

            // Axe over the OPEN, EMPTY overlay: the idle hint, the
            // field, and the dialog chrome.
            AssertAxeClean(process, "search-overlay");

            // --- type a query, walk the composed rows -----------------
            // ValuePattern, not synthetic keystrokes (the recorded
            // journey trap): the debounced pipeline sees one change.
            search.Patterns.Value.Pattern.SetValue("meridian");

            AutomationElement results = WaitForElement(
                window, "SearchOverlayResults", TimeSpan.FromSeconds(10));
            AutomationElement[] rows = [];
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            rows = results.FindAllDescendants(
                                automation.ConditionFactory
                                    .ByControlType(ControlType.ListItem));
                            return rows.Length == 2;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the query 'meridian' did not produce exactly its two fixture "
                + "hits; names seen: "
                + string.Join(" | ", rows.Select(item => item.Name)));

            // Contract S4: one accessible stop per row, named
            // "{basename}: {marker-stripped snippet}". The emphasis
            // runs are presentation-only, so the control view must show
            // NO children under a row — and the name must carry no STX
            // or ETX marker byte, which is what "stripped" means.
            var seenBasenames = new List<string>();
            FlaUI.Core.ITreeWalker controlWalker =
                automation.TreeWalkerFactory.GetControlViewWalker();
            foreach (AutomationElement row in rows)
            {
                string name = row.Name;
                int separator = name.IndexOf(": ", StringComparison.Ordinal);
                Assert.True(
                    separator > 0,
                    $"row name '{name}' is not the composed "
                    + "'{{basename}}: {{snippet}}' shape.");
                seenBasenames.Add(name[..separator]);
                Assert.Contains("meridian", name, StringComparison.Ordinal);
                Assert.DoesNotContain('', name);
                Assert.DoesNotContain('', name);
                AutomationElement? strayChild = controlWalker.GetFirstChild(row);
                Assert.True(
                    strayChild is null,
                    $"row '{name}' publishes a control-view child — the "
                    + "emphasis runs must be presentation-only (S4). Child: "
                    + $"type={strayChild?.Properties.ControlType.ValueOrDefault}, "
                    + $"class='{strayChild?.Properties.ClassName.ValueOrDefault}', "
                    + $"name='{strayChild?.Properties.Name.ValueOrDefault}', "
                    + $"id='{strayChild?.Properties.AutomationId.ValueOrDefault}'");
            }

            Assert.Equal(
                new[] { "meridian-alpha.md", "meridian-beta.md" },
                seenBasenames.OrderBy(item => item, StringComparer.Ordinal).ToArray());

            // A SECOND scan with text in the box (#1106): the Fluent
            // clear button exists only now, and the workspace behind the
            // overlay is unchanged — a new failure here is the overlay's.
            AssertAxeClean(process, "search-overlay-typed");

            // --- Enter opens the target, asserted by EFFECT -----------
            // The top row is auto-selected on publish; read its basename
            // rather than assuming which file ranks first.
            string topRowName = rows[0].Name;
            string topBasename = topRowName[..topRowName.IndexOf(
                ": ", StringComparison.Ordinal)];
            window.SetForeground();
            PressKey(VirtualKeyShort.ENTER);

            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("SearchOverlay")) is null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the overlay stayed open after activating a result");

            // The EFFECT: the target note is open in the editor. The
            // document name is the "{filename} editor" contract, so this
            // cannot pass on a closed overlay alone.
            _ = WaitForEditor(
                window,
                automation,
                $"{topBasename} editor",
                TimeSpan.FromSeconds(10));

            // --- Esc on a REOPENED overlay restores the pre-open focus -
            // Park focus somewhere deliberate first, and remember the
            // exact element by runtime id — "restores prior focus" means
            // THAT element, not merely "not the window root" (SD-2). The
            // Files tree hands the keys to its landing row (W7-7 PR 4, R-5),
            // so THAT row is the element remembered below.
            AutomationElement filesTree = WaitForElement(
                window, "FilesTree", TimeSpan.FromSeconds(10));
            filesTree.Focus();
            AutomationElement? focusedBefore = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            focusedBefore = automation.FocusedElement();
                            return focusedBefore is not null && IsDescendantOf(focusedBefore, filesTree);
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the Files tree did not take the keys before the reopen");
            int[] runtimeIdBefore = focusedBefore!.Properties.RuntimeId.Value;

            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_F);
            _ = WaitForElement(window, "SearchOverlay", TimeSpan.FromSeconds(10));
            AutomationElement reopenedSearch = WaitForElement(
                window, "SearchOverlaySearch", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return reopenedSearch.Properties
                                .HasKeyboardFocus.ValueOrDefault;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the reopened overlay did not focus its search box");

            PressKey(VirtualKeyShort.ESCAPE);

            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("SearchOverlay")) is null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "Escape did not close the search overlay");

            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            AutomationElement? focusedAfter = automation.FocusedElement();
                            int[]? runtimeIdAfter =
                                focusedAfter?.Properties.RuntimeId.ValueOrDefault;
                            return runtimeIdAfter is not null
                                && runtimeIdAfter.SequenceEqual(runtimeIdBefore);
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "Escape did not restore focus to the pre-open element "
                + $"(id '{focusedBefore.Properties.AutomationId.ValueOrDefault}')");

            // --- the close button dismisses by pointer (contract S15,
            // red-team round 1): before it, Esc was the only way out of
            // a surface the menu can open by pointer ------------------
            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_F);
            _ = WaitForElement(window, "SearchOverlay", TimeSpan.FromSeconds(10));
            AutomationElement closeButton = WaitForElement(
                window, "SearchOverlayClose", TimeSpan.FromSeconds(10));
            Assert.Equal("Close search", closeButton.Name);
            closeButton.Patterns.Invoke.Pattern.Invoke();

            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("SearchOverlay")) is null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the Close search button did not close the overlay");

            // --- SD-5: the palette SUPERSEDES an open search overlay --
            // Opening the palette CLOSES search: a closed overlay is
            // collapsed, and a collapsed overlay is absent from the
            // control view, which retires the round-9/round-10
            // hidden-but-exposed UIA class by construction. The
            // preserved query then makes Ctrl+Shift+F the way back.
            // Focus is parked on a deliberate element FIRST so the
            // supersession's focus lineage — palette adopts search's
            // pre-open token — is asserted by identity, not vibes
            // (codex round 11: the adoption was previously unprovable
            // from this journey). The Files tree hands the keys to its
            // landing row (W7-7 PR 4, R-5), so the element parked on is
            // THAT row.
            AutomationElement parkedBeforeSearch = WaitForElement(
                window, "FilesTree", TimeSpan.FromSeconds(10));
            parkedBeforeSearch.Focus();
            AutomationElement? parkedOn = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            parkedOn = automation.FocusedElement();
                            return parkedOn is not null && IsDescendantOf(parkedOn, parkedBeforeSearch);
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the Files tree did not take the keys before search opened");
            int[] parkedRuntimeId = parkedOn!.Properties.RuntimeId.Value;

            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_F);
            AutomationElement supersededSearch = WaitForElement(
                window, "SearchOverlaySearch", TimeSpan.FromSeconds(10));
            supersededSearch.Patterns.Value.Pattern.SetValue("meridian");
            _ = WaitForElement(
                window, "SearchOverlayResults", TimeSpan.FromSeconds(10));

            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
            AutomationElement paletteBox = WaitForElement(
                window, "CommandPaletteSearch", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return paletteBox.Properties.HasKeyboardFocus.ValueOrDefault;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the palette superseded search without taking focus");
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("SearchOverlay")) is null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the search overlay is still in the control view beneath "
                + "the palette — SD-5 exclusivity did not close it, so a "
                + "UIA client can walk (and drive) a surface the palette "
                + "hides.");

            window.SetForeground();
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("CommandPalette")) is null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "Escape did not dismiss the palette after the supersession");

            // The lineage must LAND: dismissing the palette restores
            // the element focused before SEARCH opened — the whole
            // point of the consume-first handoff — asserted by runtime
            // id, not by "something has focus".
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            int[]? focusedId = automation.FocusedElement()?
                                .Properties.RuntimeId.ValueOrDefault;
                            return focusedId is not null
                                && focusedId.SequenceEqual(parkedRuntimeId);
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "dismissing the palette did not restore focus to the "
                + "element from before search opened — the supersession "
                + "dropped the focus lineage (codex round 11).");

            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_F);
            AutomationElement restoredSearch = WaitForElement(
                window, "SearchOverlaySearch", TimeSpan.FromSeconds(10));
            Assert.Equal(
                "meridian", restoredSearch.Patterns.Value.Pattern.Value.Value);
            _ = WaitForElement(
                window, "SearchOverlayResults", TimeSpan.FromSeconds(10));

            window.SetForeground();
            PressKey(VirtualKeyShort.ESCAPE);
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));

            // --- teardown: nothing of the overlay survives in the
            // control view, which is the view an AT walks --------------
            foreach (string id in new[]
            {
                "SearchOverlay",
                "SearchOverlaySearch",
                "SearchOverlayClose",
                "SearchOverlayResults",
                "SearchOverlayIdleHint",
                "SearchOverlayTagChip",
                "SearchOverlayClearTagScope",
                "SearchOverlayClearRecents",
                "SearchOverlaySearching",
                "SearchOverlayNoResults",
            })
            {
                Assert.True(
                    SpinWait.SpinUntil(
                        () =>
                        {
                            try
                            {
                                return window.FindFirstDescendant(
                                    automation.ConditionFactory
                                        .ByAutomationId(id)) is null;
                            }
                            catch (Exception exception) when (IsTransientUiaFault(exception))
                            {
                                return true;
                            }
                        },
                        TimeSpan.FromSeconds(5)),
                    $"{id} stayed in the UIA control view after the overlay closed");
            }
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W5-3 (#743): create-from-template end to end. Chord opens the
    /// picker with focus on the first row; Esc cancels writing nothing;
    /// the full flow renders through core, creates exclusively, opens
    /// the note, and parks the caret at the template's `{{cursor}}` —
    /// proven by TYPING at the landed caret and reading the note's
    /// bytes back off disk after Ctrl+S (contracts T7/T8). Axe scans
    /// the picker, the prompt step, and the name step.
    /// </summary>
    [Fact]
    public void Templates_PickerPromptsCreateAndCancel_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-templates-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Template Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        string templatesDir = Path.Combine(vaultRoot, "Templates");
        // The vault starts with NO templates folder: the journey's
        // first leg exercises the EMPTY picker state, then creates the
        // template on disk and lands Try Again — the availability
        // transition whose focus re-seat mac wires deliberately
        // (red team, a11y finding 1).
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "existing.md"),
            "# Existing\n\nAlready here.\n");

        Process? process = null;
        GateJourney.Run(nameof(Templates_PickerPromptsCreateAndCancel_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-templates-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "templates"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            // Wait for the VAULT, not merely the window (the palette
            // journey's recorded trap): the chord needs a workspace.
            _ = WaitForElement(window, "RightPaneLeaves", TimeSpan.FromSeconds(30));
            string[] filesBefore = VaultUserFiles(vaultRoot);

            // --- open by chord on a template-less vault: the EMPTY
            // state, with focus on Try Again ---------------------------
            WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(10)).Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_N);

            AutomationElement picker = WaitForElement(
                window, "TemplatePickerSheet", TimeSpan.FromSeconds(10));
            Assert.Equal("Choose a template", picker.Name);
            // The destination subtitle is REAL UIA content — an AT user
            // must be able to learn where the note will be created
            // (red team, a11y finding 2).
            AutomationElement subtitle = WaitForElement(
                window, "TemplatePickerSubtitle", TimeSpan.FromSeconds(10));
            Assert.Equal(
                "Create in the vault root. Ctrl+Shift+N. Escape to cancel.",
                subtitle.Name);
            AutomationElement tryAgain = WaitForElement(
                window, "TemplatePickerTryAgain", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return tryAgain.Properties.HasKeyboardFocus.ValueOrDefault;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the empty picker did not focus Try Again (T3).");

            // --- the template appears on disk; Try Again lands
            // Available and RE-SEATS focus on the first row — the
            // availability transition that evicted keyboard focus from
            // the modal before the picker-state observer existed ------
            // One prompt to complete via the Value pattern, one left
            // untouched (an empty answer substitutes EMPTY, T4), a
            // multibyte char before {{cursor}} so the caret leg pins
            // the UTF-8→UTF-16 conversion end to end, and a description
            // for the composed row name.
            Directory.CreateDirectory(templatesDir);
            File.WriteAllText(
                Path.Combine(templatesDir, "Meeting.md"),
                "---\ndescription: Journey fixture\n---\n# {{title}}\n\n"
                + "Topic: {{prompt:Topic}}\nNotes: {{prompt:Extra}}\n\nCafé {{cursor}}end\n");
            window.SetForeground();
            PressKey(VirtualKeyShort.ENTER);

            AutomationElement pickerList = WaitForElement(
                window, "TemplatePickerList", TimeSpan.FromSeconds(10));
            AutomationElement? firstRow = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            firstRow = pickerList.FindFirstDescendant(
                                automation.ConditionFactory
                                    .ByControlType(ControlType.ListItem));
                            return firstRow?.Properties
                                .HasKeyboardFocus.ValueOrDefault == true;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the Try Again landing did not re-seat focus on the first row "
                + "(red team a11y finding 1 — focus was evicted from the modal).");
            // The composed row name: "{name}. {description}." (mac's
            // rowAccessibilityLabel, T3).
            Assert.Equal("Meeting. Journey fixture.", firstRow!.Name);

            AssertAxeClean(process, "template-picker");

            // --- Esc cancels the picker; nothing is written (T7) ------
            string[] filesBeforeCancel = VaultUserFiles(vaultRoot);
            window.SetForeground();
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("TemplatePickerSheet")) is null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "Escape did not close the template picker");
            Assert.Equal(filesBeforeCancel, VaultUserFiles(vaultRoot));
            // The pre-template snapshot differs only by the template
            // file this journey itself wrote — the app wrote nothing.
            Assert.Equal(filesBefore.Length + 1, filesBeforeCancel.Length);

            // --- Esc at the PROMPT STEP cancels the whole flow too
            // (T7 promises Esc at every step; red team, tests
            // finding 9) -----------------------------------------------
            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_N);
            _ = WaitForElement(window, "TemplatePickerSheet", TimeSpan.FromSeconds(10));
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            window.SetForeground();
            PressKey(VirtualKeyShort.ENTER);
            _ = WaitForElement(window, "TemplateFlowSheet", TimeSpan.FromSeconds(10));
            window.SetForeground();
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("TemplateFlowSheet")) is null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "Escape did not cancel the flow from the prompt step");
            Assert.Equal(filesBeforeCancel, VaultUserFiles(vaultRoot));

            // --- reopen, activate the row, complete a prompt ----------
            window.SetForeground();
            PressChord(
                VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_N);
            _ = WaitForElement(window, "TemplatePickerSheet", TimeSpan.FromSeconds(10));
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            window.SetForeground();
            PressKey(VirtualKeyShort.ENTER);

            AutomationElement flow = WaitForElement(
                window, "TemplateFlowSheet", TimeSpan.FromSeconds(10));
            Assert.Equal("Create from template", flow.Name);

            // The prompt step: fields in declaration order, first
            // focused, labelled with the author's text (T4). Value
            // pattern, not synthetic keystrokes (the recorded journey
            // trap).
            AutomationElement? topicBox = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            topicBox = flow.FindAllDescendants(
                                    automation.ConditionFactory
                                        .ByControlType(ControlType.Edit))
                                .FirstOrDefault(box => box.Name == "Topic");
                            return topicBox?.Properties
                                .HasKeyboardFocus.ValueOrDefault == true;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the prompt step did not focus its first field (T4).");
            topicBox!.Patterns.Value.Pattern.SetValue("Quarterly sync");

            AssertAxeClean(process, "template-prompts");

            window.SetForeground();
            PressKey(VirtualKeyShort.ENTER);

            // The name step: seeded with "{template}.md", focused (T6).
            AutomationElement nameBox = WaitForElement(
                window, "TemplateFlowName", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return nameBox.Properties
                                .HasKeyboardFocus.ValueOrDefault;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the name step did not focus the name field (T6).");
            Assert.Equal("Meeting.md", nameBox.Patterns.Value.Pattern.Value.Value);

            AssertAxeClean(process, "template-name");

            nameBox.Patterns.Value.Pattern.SetValue("Journey Note");
            window.SetForeground();
            PressKey(VirtualKeyShort.ENTER);

            // --- the create: sheet closes, the note opens -------------
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(automation.ConditionFactory
                                .ByAutomationId("TemplateFlowSheet")) is null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the flow sheet stayed open after Create");

            AutomationElement editor = WaitForEditor(
                window,
                automation,
                "Journey Note.md editor",
                TimeSpan.FromSeconds(10));

            // Focus follows content (T8): the editor holds the keyboard.
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return editor.Properties.HasKeyboardFocus.ValueOrDefault;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the created note's editor did not take keyboard focus (T8).");

            // --- the caret leg: TYPE at the landed caret, save, and
            // read the bytes back — the {{cursor}} offset is proven by
            // where the typed marker lands on DISK, after the multibyte
            // 'é' that makes byte-vs-UTF-16 confusion visible ----------
            window.SetForeground();
            Keyboard.Type("MARK");
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_S);

            string createdPath = Path.Combine(vaultRoot, "Journey Note.md");
            string saved;
            try
            {
                saved = ExpectFileText(
                    createdPath,
                    text => text.Contains("MARK", StringComparison.Ordinal),
                    "the typed caret marker never reached the note on disk.",
                    nameof(Templates_PickerPromptsCreateAndCancel_AreClean),
                    logDirectory,
                    TimeSpan.FromSeconds(10));
            }
            catch (Xunit.Sdk.XunitException miss)
            {
                // Which leg it was: the typing (the editor holds no MARK) or
                // the save (the editor holds it and the file does not), and
                // who had the keys.
                string inTheEditor;
                try
                {
                    inTheEditor = "\"" + EditorText(editor).Replace("\n", "\\n", StringComparison.Ordinal) + "\"";
                }
                catch (Exception exception)
                {
                    inTheEditor = $"<unreadable: {exception.GetType().Name}>";
                }

                throw new Xunit.Sdk.XunitException(
                    $"{miss.Message} The editor reads: {inTheEditor}. {KeyInputDiagnosis(automation)}");
            }

            // The template's own frontmatter renders through into the
            // note (that is how template frontmatter seeds properties;
            // mac-identical), and MARK sits exactly where {{cursor}}
            // stood — after the multibyte 'é'.
            Assert.Equal(
                "---\ndescription: Journey fixture\n---\n# Journey Note\n\n"
                + "Topic: Quarterly sync\nNotes: \n\nCafé MARKend\n",
                saved);
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W5-4 (#744): file management end to end —
    /// create → rename → duplicate → move → delete, with disk
    /// verification at every step. The create hands off to inline
    /// rename with the stem selected (F1); Duplicate walks the Finder
    /// namer (F5); Move To… stages the picker sheet whose typed filter
    /// IS the New Folder path — create-then-move in one gesture (F4);
    /// the tree-scoped Delete key trashes a file with no confirmation
    /// (F6, Finder parity). Axe scans the sidebar's file-actions
    /// surface and the Move-To picker.
    /// </summary>
    [Fact]
    public void FileManagement_CreateRenameDuplicateMoveDelete_IsClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-filemgmt-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "File Management Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "existing.md"),
            "# Existing\n\nAlready here.\n");

        Process? process = null;
        GateJourney.Run(nameof(FileManagement_CreateRenameDuplicateMoveDelete_IsClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-filemgmt-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "file management"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();
            _ = WaitForElement(window, "RightPaneLeaves", TimeSpan.FromSeconds(30));

            // --- create: chordless verb via the File actions button;
            // the untitled note lands and the flow hands off to inline
            // rename with the stem selected (F1) ----------------------
            AutomationElement fileActions = WaitForElement(
                window, "SidebarFileActions", TimeSpan.FromSeconds(10));
            fileActions.Patterns.ExpandCollapse.Pattern.Expand();
            AutomationElement newNote = WaitForButton(
                fileActions, automation, "New note");
            newNote.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                SpinWait.SpinUntil(
                    () => File.Exists(Path.Combine(vaultRoot, "Untitled.md")),
                    TimeSpan.FromSeconds(10)),
                "the untitled create never reached the disk (F1).");

            AutomationElement nameBox = WaitForElement(
                window, "SidebarMutationName", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return nameBox.Properties.HasKeyboardFocus.ValueOrDefault;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the create did not hand off to inline rename (F1).");

            // The stem is selected; typing replaces it, keeping ".md".
            Keyboard.Type("journey");
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            PressKey(VirtualKeyShort.ENTER);
            if (!SpinWait.SpinUntil(
                () => File.Exists(Path.Combine(vaultRoot, "journey.md"))
                    && !File.Exists(Path.Combine(vaultRoot, "Untitled.md")),
                TimeSpan.FromSeconds(10)))
            {
                // A miss says where the typed name went: the name box's
                // text, whether it landed in the new note's body instead,
                // what the vault root holds, and the key-input state. The
                // app log is kept even if building this message throws.
                try
                {
                    string nameBoxText;
                    try
                    {
                        nameBoxText = $"'{nameBox.Patterns.Value.Pattern.Value.ValueOrDefault}'";
                    }
                    catch (Exception exception)
                    {
                        nameBoxText = $"<unreadable: {exception.GetType().Name}>";
                    }

                    string vaultNotes;
                    try
                    {
                        vaultNotes = string.Join(
                            ", ",
                            Directory.EnumerateFiles(vaultRoot, "*.md")
                                .Select(path => Path.GetFileName(path)));
                    }
                    catch (Exception exception) when (
                        exception is IOException or UnauthorizedAccessException)
                    {
                        vaultNotes = $"<unlistable: {exception.GetType().Name}>";
                    }

                    string untitledPath = Path.Combine(vaultRoot, "Untitled.md");
                    throw new Xunit.Sdk.XunitException(
                        "the inline-rename commit never landed on disk (F1/F3). "
                        + $"The name box reads {nameBoxText}. "
                        + $"Untitled.md reads: {DiagnosticFileHead(untitledPath)}. "
                        + $"The vault root's notes: {(vaultNotes.Length == 0 ? "none" : vaultNotes)}. "
                        + $"Slate exited: {ExitedForDiagnosis(process)}. "
                        + KeyInputDiagnosis(automation));
                }
                finally
                {
                    PreserveEvidence(
                        nameof(FileManagement_CreateRenameDuplicateMoveDelete_IsClean),
                        logDirectory);
                }
            }

            AssertAxeClean(process, "file-management-sidebar");

            // --- duplicate: the Finder namer (F5) --------------------
            SelectTreeItem(window, automation, "journey.md");
            AutomationElement duplicate = WaitForButton(
                fileActions, automation, "Duplicate");
            duplicate.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                SpinWait.SpinUntil(
                    () => File.Exists(Path.Combine(vaultRoot, "journey copy.md")),
                    TimeSpan.FromSeconds(10)),
                "the duplicate never landed as 'journey copy.md' (F5).");

            // --- move: the picker sheet; the typed filter IS the New
            // Folder path — create then move, one gesture (F4) --------
            SelectTreeItem(window, automation, "journey copy.md");
            AutomationElement moveTo = WaitForButton(
                fileActions, automation, "Move to…");
            Assert.True(moveTo.IsEnabled, "the Move to… button is disabled.");
            moveTo.Patterns.Invoke.Pattern.Invoke();
            AutomationElement sheet;
            try
            {
                sheet = WaitForElement(
                    window, "MoveToSheet", TimeSpan.FromSeconds(10));
            }
            catch (Xunit.Sdk.XunitException)
            {
                // Tolerant read: the app holds the log open (the Bases
                // journey's recorded sharing-violation pattern).
                string log = Path.Combine(logDirectory, "slate-windows.log");
                string tail = GateFile.TryReadText(log) is { } logged
                    ? string.Join(" | ", logged.Split('\n').TakeLast(8))
                    : "(no log)";

                throw new Xunit.Sdk.XunitException(
                    $"MoveToSheet never appeared; exited={process.HasExited}; "
                    + $"log tail: {tail}");
            }
            Assert.Equal("Move to folder", sheet.Name);
            AutomationElement filter = WaitForElement(
                window, "MoveToFilter", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return filter.Properties.HasKeyboardFocus.ValueOrDefault;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the Move-To sheet did not focus its filter box (F4).");

            AssertAxeClean(process, "move-to-picker");

            Keyboard.Type("arch");
            AutomationElement destinations = WaitForElement(
                window, "MoveToList", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            AutomationElement? row = destinations.FindFirstDescendant(
                                automation.ConditionFactory.ByControlType(ControlType.ListItem));
                            return row?.Properties.HelpText.ValueOrDefault == "Activate to move here.";
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "a ready Move-To destination did not expose its activation hint through UIA.");
            PressKey(VirtualKeyShort.ENTER);
            Assert.True(
                SpinWait.SpinUntil(
                    () => File.Exists(
                        Path.Combine(vaultRoot, "arch", "journey copy.md")),
                    TimeSpan.FromSeconds(10)),
                "the create-then-move gesture never landed (F4).");
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return window.FindFirstDescendant(
                                automation.ConditionFactory
                                    .ByAutomationId("MoveToSheet")) is null;
                        }
                        catch (Exception exception) when (IsTransientUiaFault(exception))
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the Move-To sheet did not close after the move (F4).");

            // --- delete: the tree-scoped Delete key; a FILE trashes
            // immediately, no confirmation (F6, Finder parity) --------
            AutomationElement journeyItem =
                SelectTreeItem(window, automation, "journey.md");
            journeyItem.Focus();
            AssertEventuallyFocused(
                journeyItem, "the journey.md TreeItem could not receive focus.");
            PressKey(VirtualKeyShort.DELETE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => !File.Exists(Path.Combine(vaultRoot, "journey.md")),
                    TimeSpan.FromSeconds(10)),
                "the Delete key never trashed the file (F6/FD-4).");

            // Terminal disk state: the original, and the moved copy in
            // its typed folder.
            Assert.True(File.Exists(Path.Combine(vaultRoot, "existing.md")));
            Assert.True(
                File.Exists(Path.Combine(vaultRoot, "arch", "journey copy.md")));
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TrashCancellation_WhileStructuralLockIsHeld_IsReachableAndPreservesFocus(bool useEscape, bool useCanvas)
    {
        string testRoot = Path.Combine(Path.GetTempPath(), $"slate-trash-cancel-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(Path.Combine(vaultRoot, "keep.md"), "# Keep\n");
        File.WriteAllText(Path.Combine(vaultRoot, "inspect.md"), "# Inspect\n\n![[target]]\n");
        File.WriteAllText(Path.Combine(vaultRoot, "target.md"), "# Target\n");
        if (useCanvas)
        {
            CopyCanvasFixture("sample.canvas", Path.Combine(vaultRoot, "sample.canvas"));
        }
        Process? process = null;
        GateJourney.Run(nameof(TrashCancellation_WhileStructuralLockIsHeld_IsReachableAndPreservesFocus), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe()) { UseShellExecute = false };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] = $"trash-cancel-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");
            if (!HasInteractiveDesktop(process, "Trash cancellation")) { return; }
            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(process, automation,
                Path.Combine(logDirectory, "slate-windows.log"), TimeSpan.FromSeconds(30));
            window.SetForeground();
            AutomationElement item = SelectTreeItem(window, automation, "keep.md");
            item.Focus();
            AssertEventuallyFocused(item, "The file did not receive focus before Delete.");
            // The OS lock is a deterministic preparation barrier. Cancel must
            // drain the native worker while this independent holder still owns it.
            using FileStream blocker = GateFile.HoldForTheFact(
                Path.Combine(vaultRoot, ".slate", "structural.lock"), FileAccess.ReadWrite);
            blocker.Lock(0, long.MaxValue);
            PressKey(VirtualKeyShort.DELETE);
            AutomationElement cancel = WaitForElement(window, "CancelTrash", TimeSpan.FromSeconds(10));
            Assert.Equal("Cancel moving items to the Recycle Bin", cancel.Name);
            Assert.True(cancel.IsEnabled);
            _ = WaitForElement(window, "TrashProgressStatus", TimeSpan.FromSeconds(10));
            AssertAxeClean(process, "trash-cancellation-progress");
            if (useCanvas)
            {
                // Canvas tabs have no EditorInteractions coordinator. Escape
                // must still reach the global cancellation fallback safely.
                OpenCanvasFromTree(window, automation, "sample");
                AutomationElement canvas = WaitForElement(window, "CanvasOutlineTree", TimeSpan.FromSeconds(20));
                AutomationElement canvasItem = WaitForTreeItems(automation, canvas, 5)[0];
                canvasItem.Focus();
                AssertEventuallyFocused(canvasItem, "The canvas item did not receive focus before cancellation.");
                cancel.Focus();
                PressKey(VirtualKeyShort.ESCAPE);
                AssertEventuallyFocused(canvasItem, "Escape cancellation did not restore canvas focus.");
            }
            else if (useEscape)
            {
                SelectTreeItem(window, automation, "inspect.md");
                AutomationElement editor = WaitForEditor(window, automation, "inspect.md editor", TimeSpan.FromSeconds(10));
                foreach (bool leavePopoverFocus in new[] { false, true })
                {
                    editor.Focus();
                    PlaceCaretAtText(editor, "![[target]]");
                    PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_E);
                    _ = WaitForElement(window, "EditorInteractionPopover", TimeSpan.FromSeconds(10));
                    AutomationElement close = WaitForElement(window, "EditorPopoverClose", TimeSpan.FromSeconds(10));
                    (leavePopoverFocus ? cancel : close).Focus();
                    PressKey(VirtualKeyShort.ESCAPE);
                    Assert.True(SpinWait.SpinUntil(() =>
                        window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("EditorInteractionPopover")) is null,
                        TimeSpan.FromSeconds(10)), "The first Escape did not close the editor popover.");
                    Assert.True(cancel.IsEnabled, "Escape cancelled Trash before the editor popover could dismiss.");
                    AssertEventuallyFocused(editor, "The popover did not restore editor focus.");
                }
                PressKey(VirtualKeyShort.ESCAPE);
                Assert.True(SpinWait.SpinUntil(() =>
                    window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("CancelTrash")) is null,
                    TimeSpan.FromSeconds(10)), "Escape did not cancel the remaining work. Focus: " + DescribeFocusedElement(automation));
                AssertEventuallyFocused(editor, "The fallback Escape cancellation stole editor focus. Focus: "
                    + DescribeFocusedElement(automation));
            }
            else
            {
                cancel.Focus();
                AssertEventuallyFocused(cancel, "The Cancel button was not keyboard reachable.");
                PressKey(VirtualKeyShort.SPACE);
                AssertEventuallyFocused(item, "Cancellation did not restore the file's keyboard focus.");
            }
            Assert.True(SpinWait.SpinUntil(() =>
                window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("CancelTrash")) is null,
                TimeSpan.FromSeconds(10)), "Cancellation waited for the external structural lock to release.");
            AssertTrashProgressAbsent(window, automation);
            Assert.Equal("# Keep\n", GateFile.ReadText(Path.Combine(vaultRoot, "keep.md")));
            blocker.Unlock(0, long.MaxValue);
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000)) { process.Kill(entireProcessTree: true); }
            }
            string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(testRoot).StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
            {
                try { Directory.Delete(testRoot, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        });
    }

    private static void AssertTrashProgressAbsent(Window window, UIA3Automation automation)
    {
        foreach (string id in new[] { "TrashProgressStatus", "CancelTrash" })
        {
            Assert.True(window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId(id)) is null,
                $"Inactive Trash control {id} must not be exposed in the automation tree.");
        }
    }

    /// <summary>Find a named Button under a root (the sidebar's
    /// file-actions buttons carry no AutomationIds — their labels are
    /// the accessible names).</summary>
    private static AutomationElement WaitForButton(
        AutomationElement root, UIA3Automation automation, string name)
    {
        AutomationElement? button = null;
        if (!SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    button = root.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(ControlType.Button))
                        .FirstOrDefault(candidate => candidate.Name == name);
                    return button is not null;
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    return false;
                }
            },
            TimeSpan.FromSeconds(10)))
        {
            throw new Xunit.Sdk.XunitException($"button '{name}' never appeared.");
        }

        return button!;
    }

    /// <summary>
    /// Whether an exception is the transient "the element went away
    /// underneath me" fault every tolerant poll in this file means to
    /// retry on.
    /// </summary>
    /// <remarks>
    /// UIA reports a vanished provider as <see cref="COMException"/>,
    /// but FlaUI WRAPS it: <c>Com.Call</c> converts the underlying
    /// <c>0x80040201</c> into
    /// <c>FlaUI.Core.Exceptions.ElementNotAvailableException</c>, which
    /// does not derive from <see cref="COMException"/> at all. Every
    /// poll here was written as <c>catch (COMException)</c> and so
    /// missed the wrapper — the exact condition it existed for escaped
    /// the retry and failed the run. Measured as the second, distinct
    /// FileManagement journey flake on CI (the first being #1136):
    /// <c>SelectTreeItem</c>'s <c>Select()</c> landing on a container
    /// the tree refresh had just replaced.
    /// A row a list has dropped can also answer no value for a property
    /// every live element answers, such as its Name; FlaUI reports that
    /// as <c>PropertyNotSupportedException</c> (#2079).
    /// </remarks>
    private static bool IsTransientUiaFault(Exception exception) =>
        exception is COMException
            or FlaUI.Core.Exceptions.ElementNotAvailableException
            or FlaUI.Core.Exceptions.PropertyNotSupportedException
        || (exception is FlaUI.Core.Exceptions.FlaUIException
            && exception.InnerException is COMException);

    /// <summary>Select a FilesTree item by name via the SelectionItem
    /// pattern. The item is RE-FOUND each attempt and the selection is
    /// verified to stick: a mutation's tree refresh republishes node
    /// containers, and a Select() landing on a container the refresh
    /// is about to replace registers on nothing (the journey's
    /// recorded flake).</summary>
    private static AutomationElement SelectTreeItem(
        Window window, UIA3Automation automation, string name)
    {
        AutomationElement filesTree = WaitForElement(
            window, "FilesTree", TimeSpan.FromSeconds(10));
        AutomationElement? item = null;
        if (!SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    item = filesTree.FindAllDescendants(
                            automation.ConditionFactory
                                .ByControlType(ControlType.TreeItem))
                        .FirstOrDefault(candidate => candidate.Name.StartsWith(
                            name, StringComparison.Ordinal));
                    if (item is null)
                    {
                        return false;
                    }

                    item.Patterns.SelectionItem.Pattern.Select();
                    Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(100));
                    return item.Patterns.SelectionItem.Pattern.IsSelected;
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    return false;
                }
            },
            TimeSpan.FromSeconds(10)))
        {
            throw new Xunit.Sdk.XunitException(
                $"tree item '{name}' never appeared or would not stay selected.");
        }

        return item!;
    }

    /// <summary>#1913: select the command palette row named
    /// <paramref name="name"/> through the SelectionItem pattern. The first
    /// attempt acts on <paramref name="held"/>, the row the journey found;
    /// after a transient UIA fault (a rank's publication replaced the row
    /// between the find and the call, 0x80040201) each attempt RE-FINDS it in
    /// <paramref name="results"/>. The selection is verified to stick.</summary>
    private static void SelectPaletteRow(
        AutomationElement results, UIA3Automation automation, string name, AutomationElement held)
    {
        AutomationElement? row = held;
        if (!SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    row ??= results
                        .FindAllDescendants(automation.ConditionFactory
                            .ByControlType(ControlType.ListItem))
                        .FirstOrDefault(item => string.Equals(
                            item.Name, name, StringComparison.Ordinal));
                    if (row is null)
                    {
                        return false;
                    }

                    row.Patterns.SelectionItem.Pattern.Select();
                    Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(100));
                    return row.Patterns.SelectionItem.Pattern.IsSelected;
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    row = null;
                    return false;
                }
            },
            TimeSpan.FromSeconds(10)))
        {
            throw new Xunit.Sdk.XunitException(
                $"palette row '{name}' never appeared or would not stay selected.");
        }
    }

    /// <summary>Every user-visible vault file with its content — the
    /// nothing-was-written snapshot for the cancel legs. ALL files,
    /// not just Markdown; only the `.slate` index directory is carved
    /// out (reads legitimately touch it), so the claim the cancel legs
    /// make is honest (red team, tests finding 9).</summary>
    private static string[] VaultUserFiles(string vaultRoot) =>
        [.. Directory
            .EnumerateFiles(vaultRoot, "*", SearchOption.AllDirectories)
            .Where(path => !path
                .Replace('\\', '/')
                .Contains("/.slate/", StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => $"{path}|{GateFile.ReadText(path)}")];

    /// <summary>
    /// Whether a chord can actually be delivered to the app, or is held
    /// globally by another process.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ctrl+Alt+{Left,Right,Up,Down} are registered process-wide by
    /// <b>Windows Magnifier</b>, which uses them to pan the magnified
    /// view — and, on developer boxes, also by AMD Radeon Software, the
    /// NVIDIA container and Parsec. The app then never receives the
    /// chord, and the resulting assertion reads exactly like a product
    /// defect. It has been re-diagnosed more than once, and cost a
    /// disagreement between two review rounds over whether the suite was
    /// 17/18 or 18/18 — Magnifier being toggled on and off mid-session is
    /// exactly why the same probe answered FREE and then TAKEN within a
    /// day.
    /// </para>
    /// <para>
    /// RegisterHotKey returning ERROR_HOTKEY_ALREADY_REGISTERED (1409) is
    /// the definitive test, so the suite now runs it instead of leaving a
    /// human to remember. Success registers the chord for an instant and
    /// releases it immediately.
    /// </para>
    /// </remarks>
    private static bool ChordIsDeliverable(uint modifiers, uint virtualKey)
    {
        // A fresh id per probe. A fixed one collides with ITSELF if two
        // probes overlap, and a self-collision reports 1409 — the suite
        // would then blame Magnifier for a chord that is perfectly free.
        int probeId = System.Threading.Interlocked.Increment(ref _chordProbeId);
        if (NativeHotkey.RegisterHotKey(IntPtr.Zero, probeId, modifiers, virtualKey))
        {
            NativeHotkey.UnregisterHotKey(IntPtr.Zero, probeId);
            return true;
        }

        // Only 1409 means another process holds the chord. The comment
        // above always said so; the code did not, and treated EVERY
        // failure as a steal — so an unrelated Win32 error would have been
        // reported as a Magnifier collision, which is the one diagnosis
        // this probe exists to stop people guessing at. Codoki caught the
        // gap between the two.
        int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        Assert.True(
            error == ErrorHotkeyAlreadyRegistered,
            $"RegisterHotKey failed with Win32 error {error}, which is not "
            + $"ERROR_HOTKEY_ALREADY_REGISTERED ({ErrorHotkeyAlreadyRegistered}). "
            + "The probe cannot say whether the chord is deliverable, and "
            + "silently skipping the leg here would look like a hotkey steal.");
        return false;
    }

    /// <summary>
    /// W6-1 §E TE-11e (E14/E19, the journeys): the AUTHORING journey,
    /// end to end through the real chrome — File menu New Canvas into
    /// its own tab, the onboarding region carrying core's chord
    /// sentence, Ctrl+Alt+T creating the first card while the legacy
    /// Ctrl+Alt+N shortcut is reserved, activation opening
    /// the card editor sheet (axe-scanned), Escape COMMITTING the
    /// draft (t0 §2 M8), and Ctrl+Z undoing through the history domain
    /// — every leg a real keystroke or UIA invoke, no test seams.
    /// </summary>
    [Fact]
    public void CanvasAuthoring_NewCanvasCardEditorAndUndo_AreReachable()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-canvas-authoring-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Authoring Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        // Deliberately NO canvas: the journey CREATES one.
        File.WriteAllText(
            Path.Combine(vaultRoot, "note.md"), "# Note\n\nBody.\n");

        Process? process = null;
        GateJourney.Run(nameof(CanvasAuthoring_NewCanvasCardEditorAndUndo_AreReachable), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-canvas-authoring-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Canvas authoring"))
            {
                return;
            }

            // NVDA's installed shortcut owns N on an AT desktop. Hold
            // that same reservation on clean CI, without changing or
            // restarting an existing owner. Only T is physically sent.
            using var legacyReservation = new ReservedLegacyCanvasNewCardChord();

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            // ---- New Canvas from the File menu (TE-10) --------------
            OpenNewCanvasFromFileMenu(window, automation, logDirectory);

            // The new document opened in its OWN tab and the onboarding
            // region leads with the REAL chord (E14's first swap).
            AutomationElement onboarding = WaitForElement(
                window, "CanvasEmptyOnboarding", TimeSpan.FromSeconds(20));
            Assert.Contains(
                "Control Alt T",
                onboarding.Properties.Name.Value,
                StringComparison.Ordinal);

            AutomationElement newCardMenuItem = WaitForMenuItem(
                window, "CanvasMenu", "CanvasNewCardMenuItem", TimeSpan.FromSeconds(10));
            Assert.Equal("Ctrl+Alt+T", newCardMenuItem.Properties.AcceleratorKey.Value);
            WaitForElement(window, "AppMenu", TimeSpan.FromSeconds(10))
                .Patterns.ExpandCollapse.Pattern.Collapse();

            // ---- The first card, by chord (E19) ---------------------
            // Every republish rebuilds the tree's items, so a cached
            // element handle goes stale mid-walk (COM E_UNEXPECTED).
            // Probe FRESH each time and treat staleness as "not yet".
            AutomationElement[] Rows()
            {
                try
                {
                    AutomationElement? liveTree = window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "CanvasOutlineTree"));
                    return liveTree is null
                        ? []
                        : liveTree.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(
                                ControlType.TreeItem));
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return [];
                }
            }

            AutomationElement tree = WaitForElement(
                window, "CanvasOutlineTree", TimeSpan.FromSeconds(10));
            tree.Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            Keyboard.TypeSimultaneously(
                VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_T);
            AutomationElement? card = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        card = Rows().FirstOrDefault(item =>
                            item.Properties.Name.ValueOrDefault?.StartsWith(
                                "Text card ", StringComparison.Ordinal) == true);
                        return card is not null;
                    },
                    TimeSpan.FromSeconds(15)),
                "Ctrl+Alt+T never produced a text card row; exited="
                + process.HasExited
                + "; app log tail: "
                + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));

            // ---- Activation opens the editor sheet (TE-11b) ---------
            card!.Patterns.SelectionItem.Pattern.Select();
            card.Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            PressKey(VirtualKeyShort.ENTER);
            AutomationElement sheet = WaitForElement(
                window, "CanvasCardEditorSheet", TimeSpan.FromSeconds(10));
            AssertAxeClean(process, "canvas-card-editor");

            AutomationElement draft = sheet
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.Edit))
                .FirstOrDefault(edit => edit.Patterns.Value.IsSupported)
                ?? throw new Xunit.Sdk.XunitException(
                    "the card editor sheet exposes no editable draft");
            // REAL keystrokes, not the automation pattern: WPF's peer
            // SetValue writes Text without composing through the input
            // stack, and the journey's premise is the keyboard.
            draft.Focus();
            AssertEventuallyFocused(draft, "the draft box could not take focus.");
            Keyboard.Type("Hello from the journey");
            Assert.True(
                SpinWait.SpinUntil(
                    () => draft.Patterns.Value.Pattern.Value.ValueOrDefault
                        == "Hello from the journey",
                    TimeSpan.FromSeconds(5)),
                "SetValue never landed in the draft box; value now: '"
                + draft.Patterns.Value.Pattern.Value.ValueOrDefault
                + "'; box id: "
                + draft.Properties.AutomationId.ValueOrDefault);

            // The sheet is a sibling of the canvas surface. Its draft
            // owns this press: the canvas shortcut must not add another
            // card or steal focus from the edit in progress. Rows() reads
            // empty on a transient COM fault, so the baseline waits for a
            // real read and the negative check samples a window, ignoring
            // empty reads: one fault can neither pass nor fail it.
            int cardsBeforeEditorChord = 0;
            Assert.True(
                SpinWait.SpinUntil(
                    () => (cardsBeforeEditorChord = Rows().Length) > 0,
                    TimeSpan.FromSeconds(10)),
                "the outline rows never read before the editor chord.");
            Keyboard.TypeSimultaneously(
                VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_T);
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            var cardCounts = new List<int>();
            var sampling = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                int count = Rows().Length;
                if (count > 0)
                {
                    cardCounts.Add(count);
                }
                Thread.Sleep(50);
            }
            while (sampling.Elapsed < TimeSpan.FromSeconds(1));
            Assert.NotEmpty(cardCounts);
            Assert.All(cardCounts, count => Assert.Equal(cardsBeforeEditorChord, count));
            Assert.Equal("Hello from the journey", draft.Patterns.Value.Pattern.Value.Value);
            AssertEventuallyFocused(draft, "the canvas chord took focus from the open card editor.");

            // Escape COMMITS (t0 §2 M8) — the sheet closes and the row
            // carries the new title.
            draft.Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => Rows().Any(item =>
                        item.Properties.Name.ValueOrDefault?.Contains(
                            "Hello from the journey", StringComparison.Ordinal) == true),
                    TimeSpan.FromSeconds(15)),
                "the committed draft never reached the outline row; sheetOpen="
                + (window.FindFirstDescendant(
                    automation.ConditionFactory.ByAutomationId(
                        "CanvasCardEditorSheet")) is not null)
                + "; rows=["
                + string.Join(
                    " | ",
                    Rows().Select(r => r.Properties.Name.ValueOrDefault ?? "?"))
                + "]; disk: "
                + string.Join(
                    " / ",
                    Directory.EnumerateFiles(vaultRoot, "*.canvas")
                        .Select(f => Path.GetFileName(f) + "=" + (GateFile.TryReadText(f) ?? "<unreadable>")))
                + "; log: "
                + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));

            // ---- Ctrl+Z drives the history domain (ED-1) ------------
            // The republish rebuilt the tree; focus the ROW (the
            // pre-commit leg's own idiom - a bare tree SetFocus is
            // refused while the container is mid-layout).
            AutomationElement? committedRow = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        committedRow = Rows().FirstOrDefault();
                        return committedRow is not null;
                    },
                    TimeSpan.FromSeconds(10)),
                "no outline row to focus for the undo leg");
            committedRow!.Patterns.SelectionItem.Pattern.Select();
            committedRow.Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            Keyboard.TypeSimultaneously(
                VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_Z);
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        AutomationElement[] rows = Rows();
                        return rows.Length > 0 && rows.All(item =>
                            item.Properties.Name.ValueOrDefault?.Contains(
                                "Hello from the journey",
                                StringComparison.Ordinal) != true);
                    },
                    TimeSpan.FromSeconds(15)),
                "Ctrl+Z did not undo the committed edit");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }


    /// <summary>§G TG-7 (G9): the MARKS journey — a real keyboard marks
    /// two cards by chord with the rows' marked state visible to UIA,
    /// opens the marks list from the palette (sheet + axe), Jumps to a
    /// row and lands reader focus on it, deletes the marked set in one
    /// palette action, and undoes it in one chord. One launch, every
    /// leg in sequence, the journey traps honored.</summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void CanvasMarks_ToggleListJumpDeleteAndUndo_AreReachable()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-canvas-marks-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Marks Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "note.md"), "# Note\n\nBody.\n");

        Process? process = null;
        GateJourney.Run(nameof(CanvasMarks_ToggleListJumpDeleteAndUndo_AreReachable), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-canvas-marks-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Canvas marks"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            // ---- A canvas with two cards, by the authoring path ----
            AutomationElement tree = OpenNewCanvasFromFileMenu(window, automation, logDirectory);
            tree.Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));

            AutomationElement[] Rows()
            {
                try
                {
                    AutomationElement? liveTree = window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "CanvasOutlineTree"));
                    return liveTree is null
                        ? []
                        : liveTree.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(
                                ControlType.TreeItem));
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return [];
                }
            }

            int MarkedRows()
            {
                try
                {
                    return Rows().Count(item =>
                        item.Properties.ItemStatus.ValueOrDefault?.Contains(
                            "marked", StringComparison.OrdinalIgnoreCase) == true);
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return -1;
                }
            }

            void RunPaletteCommand(string query, string rowPrefix)
            {
                window.SetForeground();
                PressChord(
                    VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
                AutomationElement search = WaitForElement(
                    window, "CommandPaletteSearch", TimeSpan.FromSeconds(10));
                search.Patterns.Value.Pattern.SetValue(query);
                AutomationElement results = WaitForElement(
                    window, "CommandPaletteResults", TimeSpan.FromSeconds(10));
                AutomationElement? row = null;
                bool found = SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            row = results
                                .FindAllDescendants(automation.ConditionFactory
                                    .ByControlType(ControlType.ListItem))
                                .FirstOrDefault(item => item.Name.StartsWith(
                                    rowPrefix, StringComparison.Ordinal));
                            return row is not null;
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10));
                if (!found)
                {
                    Assert.Fail(
                        "no palette row for " + rowPrefix + "; app log tail: "
                        + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));
                }
                row!.Patterns.SelectionItem.Pattern.Select();
                PressKey(VirtualKeyShort.ENTER);
            }

            // §G2 TG2-4: New Card LANDS IN THE EDITOR (mac's shape); Escape
            // commits the landing so the next chord reaches the canvas, not
            // the sheet. The row is counted after the sheet has gone.
            void NewCardByChord(int expectedRows, string what)
            {
                window.SetForeground();
                Keyboard.TypeSimultaneously(
                    VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_T);
                if (TryWaitForElement(window, "CanvasCardEditorSheet", TimeSpan.FromSeconds(15)) is null)
                {
                    Assert.Fail(
                        what + " never landed the new card in the editor; app log tail: "
                        + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));
                }
                PressKey(VirtualKeyShort.ESCAPE);
                Assert.True(
                    SpinWait.SpinUntil(
                        () => window.FindFirstDescendant(
                            automation.ConditionFactory.ByAutomationId("CanvasCardEditorSheet")) is null,
                        TimeSpan.FromSeconds(10)),
                    what + ": Escape never closed the editor sheet");
                Assert.True(
                    SpinWait.SpinUntil(() => Rows().Length >= expectedRows, TimeSpan.FromSeconds(15)),
                    what + " never produced a card row");
            }

            NewCardByChord(1, "the first Ctrl+Alt+T");
            NewCardByChord(2, "the second Ctrl+Alt+T");

            // ---- Mark both by chord; the rows say so to UIA (G1) ----
            Keyboard.TypeSimultaneously(
                VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_M);
            if (!SpinWait.SpinUntil(() => MarkedRows() == 1, TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "Ctrl+Alt+M never marked the selected row; statuses: "
                    + string.Join(" | ", Rows().Select(r => r.Properties.ItemStatus.ValueOrDefault ?? "<null>"))
                    + "; names: "
                    + string.Join(" | ", Rows().Select(r => r.Name))
                    + "; app log tail: "
                    + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));
            }
            PressKey(VirtualKeyShort.UP);
            Keyboard.TypeSimultaneously(
                VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_M);
            Assert.True(
                SpinWait.SpinUntil(() => MarkedRows() == 2, TimeSpan.FromSeconds(10)),
                "the second Ctrl+Alt+M never marked the row above");

            // ---- The marks list from the palette (G4), scanned -----
            RunPaletteCommand("Show Marked", "Canvas: Show Marked Cards");
            AutomationElement sheet = WaitForElement(
                window, "CanvasPromptSheet", TimeSpan.FromSeconds(10));
            Assert.NotNull(sheet);
            AssertAxeClean(process, "canvas-marks-list");

            // ---- Jump: the sheet closes, reader focus lands on a row --
            PressKey(VirtualKeyShort.ENTER);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "CanvasPromptSheet")) is null,
                    TimeSpan.FromSeconds(10)),
                "Jump never closed the marks list");
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return Rows().Any(item =>
                                item.Properties.HasKeyboardFocus.ValueOrDefault);
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "Jump never landed reader focus on a card row");

            // ---- Delete Marked: one action removes both (G5) ---------
            RunPaletteCommand("Delete Marked", "Canvas: Delete Marked Cards");
            Assert.True(
                SpinWait.SpinUntil(() => Rows().Length == 0, TimeSpan.FromSeconds(10)),
                "Delete Marked never removed both cards");

            // ---- One undo restores both (G8) --------------------------
            // Ctrl+Z is two chords split by a focus gate (canvas undo
            // under the canvas, structural undo elsewhere). The deletion
            // destroyed the focused row, so seat focus on the (now empty)
            // outline tree deliberately — the modes journey seats a row
            // before its chord for the same reason — rather than trust
            // where the palette's close happened to leave it.
            WaitForElement(window, "CanvasEmptyOnboarding", TimeSpan.FromSeconds(10));
            AutomationElement emptyTree = WaitForElement(
                window, "CanvasOutlineTree", TimeSpan.FromSeconds(10));
            window.SetForeground();
            emptyTree.Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_Z);
            if (!SpinWait.SpinUntil(() => Rows().Length == 2, TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "Ctrl+Z never restored both cards; rows: " + Rows().Length
                    + "; app log tail: "
                    + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));
            }

            // ---- WB-13 (#1260): delete the FOCUSED card ----------------
            // Three cards, the keys on the MIDDLE row, the palette's Delete
            // Selection: they land on the next row — the new middle one, an
            // outline TreeItem — never on the window, and never on the first
            // row, which is where the shell's region guard puts keys whose
            // row died with nothing seated. Ctrl+Z answers from there with
            // no reseat.
            NewCardByChord(3, "the third Ctrl+Alt+T");
            int FocusedRowIndex()
            {
                try
                {
                    return Array.FindIndex(Rows(), item => item.Properties.HasKeyboardFocus.ValueOrDefault);
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return -1;
                }
            }

            window.SetForeground();
            Rows()[1].Focus();
            Assert.True(
                SpinWait.SpinUntil(() => FocusedRowIndex() == 1, TimeSpan.FromSeconds(10)),
                "premise: the middle card's row never took the keys");
            RunPaletteCommand("Delete Selection", "Canvas: Delete Selection");
            Assert.True(
                SpinWait.SpinUntil(() => Rows().Length == 2, TimeSpan.FromSeconds(10)),
                "Delete Selection never removed the focused card");
            if (!SpinWait.SpinUntil(() => FocusedRowIndex() == 1, TimeSpan.FromSeconds(10)))
            {
                AutomationElement? focused = null;
                try
                {
                    focused = automation.FocusedElement();
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                }
                Assert.Fail(
                    "after deleting the focused middle card the keys are not on the next row (row "
                    + FocusedRowIndex() + " of " + Rows().Length + "); focused: "
                    + (focused is null ? "<none>" : $"{focused.ControlType} \"{focused.Name}\"")
                    + "; app log tail: "
                    + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));
            }
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_Z);
            Assert.True(
                SpinWait.SpinUntil(() => Rows().Length == 3, TimeSpan.FromSeconds(10)),
                "Ctrl+Z from the landed row never restored the deleted card");
        }, () =>
        {
            try
            {
                if (process is { HasExited: false })
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
                process?.Dispose();
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>§G2 TG2-9 (G2-13): the VERB RESIDUE journey — one launch,
    /// every leg in sequence with its reseating: New Group… by the
    /// palette (the group prompt scanned, a name, the group in the tree);
    /// the FIRST card reseated (the group landed selected, IG2-31); Move
    /// into Group… and Remove from Group (the row's status names the
    /// container); Create Connected Card by Ctrl+Alt+Shift+N (the editor
    /// sheet opens on the landing, Escape commits); Edit Connection…
    /// through both stages — the focused element after the atomic swap
    /// is the label field (IG2-45) and the connection row's name carries
    /// the label; Duplicate; Add Link Card… (a link card named by its
    /// host); the connected card reseated and Convert Card to Note… (a
    /// file card; the note in the files tree); Delete Connection (one
    /// connection, no picker, the row gone); Add Note to Canvas… (the
    /// vault file picker listing the vault's note, scanned); then the
    /// undo chain back to two cards with the note kept (G2D-3).</summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void CanvasVerbs_GroupConnectDuplicateLinkConvertAndUndo_AreReachable()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-canvas-verbs-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Verbs Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "note.md"), "# Note\n\nBody.\n");

        Process? process = null;
        GateJourney.Run(nameof(CanvasVerbs_GroupConnectDuplicateLinkConvertAndUndo_AreReachable), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-canvas-verbs-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Canvas verbs"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            string LogTail() => ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log"));

            // ---- A canvas with two cards, by the authoring path ----
            AutomationElement tree = OpenNewCanvasFromFileMenu(window, automation, logDirectory);
            tree.Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));

            AutomationElement[] Rows()
            {
                try
                {
                    AutomationElement? liveTree = window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "CanvasOutlineTree"));
                    return liveTree is null
                        ? []
                        : liveTree.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(
                                ControlType.TreeItem));
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return [];
                }
            }

            static string StatusOf(AutomationElement item)
            {
                try
                {
                    return item.Properties.ItemStatus.ValueOrDefault ?? string.Empty;
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return string.Empty;
                }
            }

            static string NameOf(AutomationElement item)
            {
                try
                {
                    return item.Name;
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return "<unreadable>";
                }
            }

            // Connection rows sit under the seated node with the
            // "connection N of M" status; node rows carry the positional
            // one; a group row is a node row named as a group.
            AutomationElement[] ConnectionRows() =>
                Rows().Where(item => StatusOf(item).StartsWith("connection", StringComparison.Ordinal))
                    .ToArray();
            AutomationElement[] NodeRows() =>
                Rows().Where(item => !StatusOf(item).StartsWith("connection", StringComparison.Ordinal))
                    .ToArray();
            AutomationElement[] CardRows() =>
                NodeRows().Where(item => !NameOf(item).StartsWith("Group ", StringComparison.Ordinal))
                    .ToArray();
            string RowsDump() =>
                string.Join(" | ", Rows().Select(item => NameOf(item) + " [" + StatusOf(item) + "]"));

            string[] FilesTreeNames()
            {
                try
                {
                    AutomationElement? files = window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId("FilesTree"));
                    return files is null
                        ? []
                        : files.FindAllDescendants(
                                automation.ConditionFactory.ByControlType(ControlType.TreeItem))
                            .Select(NameOf)
                            .ToArray();
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return [];
                }
            }

            void SeatTree()
            {
                // UIA's SetFocus refuses while the window is not the
                // foreground one (the recorded journey trap): re-assert
                // the foreground the way the chords do and retry once.
                window.SetForeground();
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        // With items, the focusable elements are the rows (the
                        // container refuses SetFocus); seat the selected row, else
                        // the first, else the empty tree itself.
                        AutomationElement[] rows = Rows();
                        AutomationElement target = rows.FirstOrDefault(item =>
                            {
                                try
                                {
                                    return item.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault;
                                }
                                catch (System.Runtime.InteropServices.COMException)
                                {
                                    return false;
                                }
                            })
                            ?? rows.FirstOrDefault()
                            ?? WaitForElement(window, "CanvasOutlineTree", TimeSpan.FromSeconds(10));
                        target.Focus();
                        break;
                    }
                    catch (InvalidOperationException) when (attempt < 2)
                    {
                        ReassertForegroundForAChord(window);
                        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
                    }
                }
                Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            }

            void RunPaletteCommand(string query, string rowPrefix)
            {
                window.SetForeground();
                PressChord(
                    VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
                AutomationElement search = WaitForElement(
                    window, "CommandPaletteSearch", TimeSpan.FromSeconds(10));
                search.Patterns.Value.Pattern.SetValue(query);
                AutomationElement results = WaitForElement(
                    window, "CommandPaletteResults", TimeSpan.FromSeconds(10));
                AutomationElement? row = null;
                bool found = SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            row = results
                                .FindAllDescendants(automation.ConditionFactory
                                    .ByControlType(ControlType.ListItem))
                                .FirstOrDefault(item => item.Name.StartsWith(
                                    rowPrefix, StringComparison.Ordinal));
                            return row is not null;
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10));
                if (!found)
                {
                    Assert.Fail(
                        "no palette row for " + rowPrefix + "; app log tail: " + LogTail());
                }
                row!.Patterns.SelectionItem.Pattern.Select();
                PressKey(VirtualKeyShort.ENTER);
            }

            bool SheetIsGone(string automationId)
            {
                try
                {
                    return window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(automationId)) is null;
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return false;
                }
            }

            void WaitForSheetToClose(string automationId, string what)
            {
                if (!SpinWait.SpinUntil(() => SheetIsGone(automationId), TimeSpan.FromSeconds(10)))
                {
                    Assert.Fail(what + " never closed " + automationId + "; app log tail: " + LogTail());
                }
            }

            void SelectRow(string name, string what)
            {
                AutomationElement? row = null;
                if (!SpinWait.SpinUntil(
                        () =>
                        {
                            row = NodeRows().FirstOrDefault(item => NameOf(item) == name);
                            return row is not null;
                        },
                        TimeSpan.FromSeconds(10)))
                {
                    Assert.Fail(
                        what + ": no row named " + name + "; rows: " + RowsDump()
                        + "; app log tail: " + LogTail());
                }
                window.SetForeground();
                row!.Focus();
                row.Patterns.SelectionItem.Pattern.Select();
                Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            }

            string StatusOfRow(string name) =>
                NodeRows().Where(item => NameOf(item) == name).Select(StatusOf).FirstOrDefault()
                ?? "<no row>";

            // §G2 TG2-4: New Card LANDS IN THE EDITOR; Escape commits the
            // landing before the tree can be seated again.
            void NewCardByChord(int expectedCards, string what)
            {
                SeatTree();
                Keyboard.TypeSimultaneously(
                    VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_T);
                if (TryWaitForElement(window, "CanvasCardEditorSheet", TimeSpan.FromSeconds(15)) is null)
                {
                    Assert.Fail(
                        what + " never landed the new card in the editor; rows: " + RowsDump()
                        + "; app log tail: " + LogTail());
                }
                PressKey(VirtualKeyShort.ESCAPE);
                WaitForSheetToClose("CanvasCardEditorSheet", what + " Escape");
                Assert.True(
                    SpinWait.SpinUntil(() => CardRows().Length >= expectedCards, TimeSpan.FromSeconds(15)),
                    what + " never produced its card row; rows: " + RowsDump());
            }

            NewCardByChord(1, "the first Ctrl+Alt+T");
            NewCardByChord(2, "the second Ctrl+Alt+T");
            string[] twoCards = CardRows().Select(NameOf).ToArray();
            Assert.Equal(2, twoCards.Length);
            string firstCard = twoCards[0];
            string secondCard = twoCards[1];

            // ---- New Group… by the palette: the group prompt, scanned ----
            RunPaletteCommand("New Group", "Canvas: New Group…");
            _ = WaitForElement(window, "CanvasPromptSheet", TimeSpan.FromSeconds(10));
            AssertAxeClean(process, "canvas-verbs-group-prompt");
            WaitForElement(window, "CanvasPromptDraft", TimeSpan.FromSeconds(10))
                .Patterns.Value.Pattern.SetValue("Research");
            PressKey(VirtualKeyShort.ENTER);
            WaitForSheetToClose("CanvasPromptSheet", "New Group");
            const string groupRow = "Group \"Research\"";
            if (!SpinWait.SpinUntil(
                    () => NodeRows().Any(item => NameOf(item) == groupRow),
                    TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "New Group never put the group in the tree; rows: " + RowsDump()
                    + "; app log tail: " + LogTail());
            }

            // ---- Reseat the FIRST card (the group landed selected, IG2-31);
            // Move into Group…: the prompt, Enter; the status names the group
            SelectRow(firstCard, "reseat after New Group");
            RunPaletteCommand("Move into Group", "Canvas: Move into Group…");
            _ = WaitForElement(window, "CanvasPromptSheet", TimeSpan.FromSeconds(10));
            PressKey(VirtualKeyShort.ENTER);
            WaitForSheetToClose("CanvasPromptSheet", "Move into Group");
            if (!SpinWait.SpinUntil(
                    () => StatusOfRow(firstCard).Contains("in Research", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "Move into Group never put the card in the group; status: "
                    + StatusOfRow(firstCard) + "; rows: " + RowsDump()
                    + "; app log tail: " + LogTail());
            }

            // ---- Remove from Group: the status names the canvas --------
            RunPaletteCommand("Remove from Group", "Canvas: Remove from Group");
            if (!SpinWait.SpinUntil(
                    () => StatusOfRow(firstCard).Contains("in canvas", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "Remove from Group never returned the card to the canvas; status: "
                    + StatusOfRow(firstCard) + "; rows: " + RowsDump()
                    + "; app log tail: " + LogTail());
            }

            // ---- Create Connected Card by chord: a third card lands in the
            // editor; Escape commits ------------------------------------
            SelectRow(firstCard, "reseat before Create Connected Card");
            Keyboard.TypeSimultaneously(
                VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_N);
            if (TryWaitForElement(window, "CanvasCardEditorSheet", TimeSpan.FromSeconds(15)) is null)
            {
                Assert.Fail(
                    "Ctrl+Alt+Shift+N never opened the editor on the connected card; rows: "
                    + RowsDump() + "; app log tail: " + LogTail());
            }
            PressKey(VirtualKeyShort.ESCAPE);
            WaitForSheetToClose("CanvasCardEditorSheet", "Escape");
            Assert.True(
                SpinWait.SpinUntil(() => CardRows().Length == 3, TimeSpan.FromSeconds(10)),
                "Create Connected Card never produced a third card; rows: " + RowsDump());
            string connected = CardRows().Select(NameOf)
                .Single(name => name != firstCard && name != secondCard);

            // ---- Select the connected text card; Edit Connection… through
            // both stages: "Both directions", then a label ---------------
            SelectRow(connected, "select the connected card");
            Assert.True(
                SpinWait.SpinUntil(() => ConnectionRows().Length == 1, TimeSpan.FromSeconds(10)),
                "the connected card shows no connection row; rows: " + RowsDump());
            RunPaletteCommand("Edit Connection", "Canvas: Edit Connection…");
            _ = WaitForElement(window, "CanvasPromptSheet", TimeSpan.FromSeconds(10));
            AutomationElement choices = WaitForElement(
                window, "CanvasPromptChoices", TimeSpan.FromSeconds(10));
            AutomationElement? both = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            both = choices
                                .FindAllDescendants(automation.ConditionFactory
                                    .ByControlType(ControlType.ListItem))
                                .FirstOrDefault(item => item.Name.StartsWith(
                                    "Both directions", StringComparison.Ordinal));
                            return both is not null;
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the direction stage never listed \"Both directions\"; descendants: "
                + string.Join(" | ", choices.FindAllDescendants().Select(item =>
                    NameOf(item) + " <" + item.Properties.ControlType.ValueOrDefault + ">"))
                + "; focused: " + DescribeFocusedElement(automation)
                + "; app log tail: " + LogTail());
            both!.Patterns.SelectionItem.Pattern.Select();
            PressKey(VirtualKeyShort.ENTER);
            // IG2-45: the atomic swap LANDS FOCUS on the successor's first
            // field — read the focused element, not the sheet's presence.
            bool labelFocused = SpinWait.SpinUntil(
                () =>
                {
                    try
                    {
                        return automation.FocusedElement()?.Properties.AutomationId.ValueOrDefault
                            == "CanvasPromptDraft";
                    }
                    catch (Exception exception) when (IsTransientUiaFault(exception))
                    {
                        return false;
                    }
                },
                TimeSpan.FromSeconds(10));
            if (!labelFocused)
            {
                Assert.Fail(
                    "the label stage never received focus after the swap; focused: "
                    + DescribeFocusedElement(automation) + "; app log tail: " + LogTail());
            }
            WaitForElement(window, "CanvasPromptDraft", TimeSpan.FromSeconds(10))
                .Patterns.Value.Pattern.SetValue("supports");
            PressKey(VirtualKeyShort.ENTER);
            WaitForSheetToClose("CanvasPromptSheet", "Edit Connection");
            if (!SpinWait.SpinUntil(
                    () => ConnectionRows().Select(NameOf).Any(name =>
                        name.StartsWith("Linked with", StringComparison.Ordinal)
                        && name.Contains("labelled \"supports\"", StringComparison.Ordinal)),
                    TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "the connection row's name never carried the direction and the label; rows: "
                    + RowsDump() + "; app log tail: " + LogTail());
            }

            // ---- Duplicate: a fourth card ------------------------------
            RunPaletteCommand("Duplicate", "Canvas: Duplicate");
            Assert.True(
                SpinWait.SpinUntil(() => CardRows().Length == 4, TimeSpan.FromSeconds(10)),
                "Duplicate never produced a fourth card; rows: " + RowsDump());

            // ---- Add Link Card…: the URL prompt; a link card named by its host
            RunPaletteCommand("Add Link", "Canvas: Add Link Card…");
            _ = WaitForElement(window, "CanvasPromptSheet", TimeSpan.FromSeconds(10));
            WaitForElement(window, "CanvasPromptDraft", TimeSpan.FromSeconds(10))
                .Patterns.Value.Pattern.SetValue("https://example.com/paper");
            PressKey(VirtualKeyShort.ENTER);
            WaitForSheetToClose("CanvasPromptSheet", "Add Link Card");
            if (!SpinWait.SpinUntil(
                    () => CardRows().Select(NameOf).Any(name =>
                        name.StartsWith("Link card", StringComparison.Ordinal)
                        && name.Contains("example.com", StringComparison.Ordinal)),
                    TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "Add Link Card never produced a link card named by its host; rows: "
                    + RowsDump() + "; app log tail: " + LogTail());
            }

            // ---- Reseat the connected text card; Convert Card to Note…:
            // the name prompt (mac's suggested path prefilled), Enter; the
            // card is now a FILE card and the note is in the files tree --
            string[] filesBefore = FilesTreeNames();
            SelectRow(connected, "reseat the connected card");
            RunPaletteCommand("Convert Card", "Canvas: Convert Card to Note…");
            _ = WaitForElement(window, "CanvasPromptSheet", TimeSpan.FromSeconds(10));
            PressKey(VirtualKeyShort.ENTER);
            WaitForSheetToClose("CanvasPromptSheet", "Convert Card to Note");
            if (!SpinWait.SpinUntil(
                    () => CardRows().Select(NameOf).Any(name =>
                        name.StartsWith("File card", StringComparison.Ordinal)),
                    TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "Convert Card to Note never retargeted the card; rows: " + RowsDump()
                    + "; app log tail: " + LogTail());
            }
            if (!SpinWait.SpinUntil(
                    () => FilesTreeNames().Except(filesBefore).Any(),
                    TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "the note never appeared in the files tree; files: "
                    + string.Join(" | ", FilesTreeNames()) + "; app log tail: " + LogTail());
            }
            string[] filesWithNote = FilesTreeNames();

            // ---- Delete Connection: one connection, mac's cardinality —
            // no picker; the connection row goes --------------------------
            Assert.True(
                SpinWait.SpinUntil(() => ConnectionRows().Length == 1, TimeSpan.FromSeconds(10)),
                "the converted card lost its connection row before Delete Connection; rows: "
                + RowsDump());
            RunPaletteCommand("Delete Connection", "Canvas: Delete Connection…");
            // One connection deletes directly: no picker opens. The wait's
            // expiry is the passing path, so it is asserted (#2150).
            Assert.True(
                TryWaitForElement(window, "CanvasPromptSheet", TimeSpan.FromSeconds(2)) is null,
                "Delete Connection on one connection opened a picker; one connection deletes directly");
            if (!SpinWait.SpinUntil(() => ConnectionRows().Length == 0, TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "Delete Connection never removed the connection row; rows: " + RowsDump()
                    + "; app log tail: " + LogTail());
            }

            // ---- Add Note to Canvas…: the vault file picker lists the
            // vault's one note; scanned; Escape ---------------------------
            RunPaletteCommand("Add Note to Canvas", "Canvas: Add Note to Canvas…");
            _ = WaitForElement(window, "CanvasCardPickerSheet", TimeSpan.FromSeconds(10));
            AutomationElement pickerRows = WaitForElement(
                window, "CanvasCardPickerRows", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            return pickerRows
                                .FindAllDescendants(automation.ConditionFactory
                                    .ByControlType(ControlType.ListItem))
                                .Any(item => item.Name.StartsWith(
                                    "note", StringComparison.OrdinalIgnoreCase));
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the note picker never listed the vault's note");
            AssertAxeClean(process, "canvas-verbs-note-picker");
            PressKey(VirtualKeyShort.ESCAPE);
            WaitForSheetToClose("CanvasCardPickerSheet", "Escape");

            // ---- The undo chain to two cards; the note stays (G2D-3) ----
            // Nine one-op verbs landed after the two cards; each Ctrl+Z
            // takes one back. The chord is seated on the outline tree each
            // time (the canvas undo lives behind the focus gate).
            bool BackToTwoCards() =>
                CardRows().Length == 2
                && NodeRows().All(item => NameOf(item) != groupRow);
            int undos = 0;
            while (undos < 12 && !BackToTwoCards())
            {
                string rowsBefore = RowsDump();
                SeatTree();
                Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_Z);
                undos++;
                // Each chord's effect awaited, bounded, before the next is
                // judged: a fixed wait let a chord whose rows had not yet
                // re-rendered on a loaded runner look unlanded, and the extra
                // chord that followed undid a card (CI on 16b9fe0: ten chords
                // back to two cards, the count read as a two-op verb). The
                // rows' dump alone is the witness: the two-card state is a
                // change of the dump too (the codoki thread on 6a2e3f9).
                _ = SpinWait.SpinUntil(
                    () => RowsDump() != rowsBefore,
                    TimeSpan.FromSeconds(5));
                Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            }
            if (!SpinWait.SpinUntil(BackToTwoCards, TimeSpan.FromSeconds(10)))
            {
                Assert.Fail(
                    "the undo chain never returned to two cards after " + undos
                    + " chords; rows: " + RowsDump() + "; app log tail: " + LogTail());
            }
            Assert.True(
                undos == 9,
                "the undo chain took " + undos + " chords back to two cards, not nine — a verb is not one op.");
            Assert.True(
                FilesTreeNames().Except(filesBefore).Any(),
                "canvas undo took the note with it (G2D-3 says it stays); files: "
                + string.Join(" | ", FilesTreeNames()) + "; before the chain: "
                + string.Join(" | ", filesWithNote));
        }, () =>
        {
            try
            {
                if (process is { HasExited: false })
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
                process?.Dispose();
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W6-1 PR A (#745): the canvas outline journey. Opening a
    /// <c>.canvas</c> from the files tree gives a real UIA Tree whose
    /// items carry core-composed names and the t0 §3 positional status,
    /// expand and collapse, drive one shared selection, and open a card
    /// on Invoke — plus the degraded banner and its focusable warning
    /// rows on a fixture with preserved-but-unshown entries.
    /// </summary>
    /// <remarks>
    /// Honors the recorded journey traps: peered elements only (the
    /// outline's Invoke lives on the tree item's own peer, so nothing
    /// here hunts for a nested button), an async settle after Invoke,
    /// and a foreground re-assert at every keyboard boundary — a plain
    /// <c>SetForegroundWindow</c> is DENIED to a background process, and
    /// the synthetic Alt tap is what satisfies the Windows foreground
    /// lock.
    /// </remarks>
    /// <summary>§F TF-11: the MODES journey — a real keyboard drives
    /// move mode, resize mode and the connect picker end to end: the
    /// M6 visible controls appear with the mode and collapse with it,
    /// the sheets land, and axe scans the mode-active and
    /// picker-open states. Budgeted per the recorded accepted risk:
    /// one launch, every leg in sequence.</summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void CanvasModes_MoveResizeAndConnectPicker_AreReachable()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-canvas-modes-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Modes Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(
            Path.Combine(vaultRoot, "note.md"), "# Note\n\nBody.\n");

        Process? process = null;
        GateJourney.Run(nameof(CanvasModes_MoveResizeAndConnectPicker_AreReachable), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-canvas-modes-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Canvas modes"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            // ---- A canvas with two cards, by the authoring path ----
            AutomationElement tree = OpenNewCanvasFromFileMenu(window, automation, logDirectory);
            tree.Focus();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));

            AutomationElement[] Rows()
            {
                try
                {
                    AutomationElement? liveTree = window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "CanvasOutlineTree"));
                    return liveTree is null
                        ? []
                        : liveTree.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(
                                ControlType.TreeItem));
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    return [];
                }
            }

            // §G2 TG2-4: New Card LANDS IN THE EDITOR (mac's shape); Escape
            // commits the landing so the next chord reaches the canvas, not
            // the sheet. The row is counted after the sheet has gone.
            void NewCardByChord(int expectedRows, string what)
            {
                window.SetForeground();
                Keyboard.TypeSimultaneously(
                    VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_T);
                if (TryWaitForElement(window, "CanvasCardEditorSheet", TimeSpan.FromSeconds(15)) is null)
                {
                    Assert.Fail(
                        what + " never landed the new card in the editor; app log tail: "
                        + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));
                }
                PressKey(VirtualKeyShort.ESCAPE);
                Assert.True(
                    SpinWait.SpinUntil(
                        () => window.FindFirstDescendant(
                            automation.ConditionFactory.ByAutomationId("CanvasCardEditorSheet")) is null,
                        TimeSpan.FromSeconds(10)),
                    what + ": Escape never closed the editor sheet");
                Assert.True(
                    SpinWait.SpinUntil(() => Rows().Length >= expectedRows, TimeSpan.FromSeconds(15)),
                    what + " never produced a card row");
            }

            NewCardByChord(1, "the first Ctrl+Alt+T");
            NewCardByChord(2, "the second Ctrl+Alt+T");

            // ---- Move mode: the M6 controls appear with the mode ----
            AutomationElement? Commit() =>
                window.FindFirstDescendant(
                    automation.ConditionFactory.ByAutomationId("CanvasCommitMode"));

            Keyboard.TypeSimultaneously(
                VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_G);
            Assert.True(
                SpinWait.SpinUntil(
                    () => Commit() is { } button && !button.Properties.IsOffscreen,
                    TimeSpan.FromSeconds(10)),
                "move mode never showed the commit control; app log tail: "
                + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));
            AssertAxeClean(process, "canvas-move-mode-active");

            PressKey(VirtualKeyShort.RIGHT);
            PressKey(VirtualKeyShort.ENTER);
            Assert.True(
                SpinWait.SpinUntil(
                    () => Commit() is null or { Properties.IsOffscreen.Value: true },
                    TimeSpan.FromSeconds(10)),
                "Return never collapsed the mode controls");

            // ---- Resize mode enters and Escape restores -------------
            Keyboard.TypeSimultaneously(
                VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_R);
            Assert.True(
                SpinWait.SpinUntil(
                    () => Commit() is { } button && !button.Properties.IsOffscreen,
                    TimeSpan.FromSeconds(10)),
                "resize mode never showed the commit control");
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => Commit() is null or { Properties.IsOffscreen.Value: true },
                    TimeSpan.FromSeconds(10)),
                "Escape never collapsed the mode controls");

            // ---- Connect To…: the picker sheet, scanned, then Esc ---
            Keyboard.TypeSimultaneously(
                VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_C);
            AutomationElement picker = WaitForElement(
                window, "CanvasCardPickerSheet", TimeSpan.FromSeconds(10));
            Assert.NotNull(picker);
            AssertAxeClean(process, "canvas-card-picker");
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "CanvasCardPickerSheet")) is null,
                    TimeSpan.FromSeconds(10)),
                "Escape never closed the picker sheet");
        }, () =>
        {
            try
            {
                if (process is { HasExited: false })
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
                process?.Dispose();
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    [Fact]
    [Trait("gate", "W-C")]
    public void CanvasSurfaces_OutlineTreeSelectionAndActivation_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-canvas-outline-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Canvas Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        // The three fixtures the spec names, byte-exact from the demo
        // vault: the same bytes the unit facts and the §W-A goldens run
        // over, so a journey failure is never "a different canvas".
        foreach (string fixture in new[]
        {
            "sample.canvas", "groups_nested.canvas", "malformed.canvas",
        })
        {
            CopyCanvasFixture(fixture, Path.Combine(vaultRoot, fixture));
        }
        File.WriteAllText(
            Path.Combine(vaultRoot, "note.md"), "# Note\n\nBody.\n");

        Process? process = null;
        GateJourney.Run(nameof(CanvasSurfaces_OutlineTreeSelectionAndActivation_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-canvas-outline-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Canvas"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            OpenCanvasFromTree(window, automation, "sample");

            // The projection is a real UIA Tree, named from the host's
            // label inventory (contract A8).
            AutomationElement tree = WaitForElement(
                window, "CanvasOutlineTree", TimeSpan.FromSeconds(20));
            Assert.Equal(ControlType.Tree, tree.Properties.ControlType.Value);
            Assert.Equal("Canvas outline", tree.Properties.Name.Value);

            AutomationElement[] items = WaitForTreeItems(automation, tree, 5);
            // Contract A9: every row's Name is the t0 §1.1 card
            // reference over core's kind word and core's speakable_name
            // — never a bare title, never host prose.
            Assert.Contains(
                items,
                item => item.Properties.Name.Value.StartsWith(
                    "Group \"", StringComparison.Ordinal));
            Assert.Contains(
                items,
                item => item.Properties.Name.Value.StartsWith(
                    "Text card \"", StringComparison.Ordinal));
            Assert.Contains(
                items,
                item => item.Properties.Name.Value.StartsWith(
                    "Link card \"", StringComparison.Ordinal));

            // Contract A10: the t0 §3 inspectability slot is READABLE,
            // not announcement-only.
            AutomationElement textCard = items.First(item =>
                item.Properties.Name.Value.StartsWith("Text card \"", StringComparison.Ordinal));
            Assert.Matches(
                @"^\d+ of \d+ in .+", textCard.Properties.ItemStatus.Value);
            Assert.False(
                string.IsNullOrEmpty(textCard.Properties.HelpText.Value),
                "every row carries its per-kind activation hint");

            // ExpandCollapse on a group (contract A8).
            AutomationElement group = items.First(item =>
                item.Properties.Name.Value.StartsWith("Group \"", StringComparison.Ordinal));
            Assert.True(
                group.Patterns.ExpandCollapse.IsSupported,
                "a group row must expose ExpandCollapse");
            group.Patterns.ExpandCollapse.Pattern.Collapse();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            Assert.Equal(
                ExpandCollapseState.Collapsed,
                group.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value);
            group.Patterns.ExpandCollapse.Pattern.Expand();
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));

            // SelectionItem drives the ONE selection, and the selected
            // card grows its connection rows (contract A11/A12).
            Assert.True(
                textCard.Patterns.SelectionItem.IsSupported,
                "a card row must expose SelectionItem");
            textCard.Patterns.SelectionItem.Pattern.Select();
            Assert.True(
                SpinWait.SpinUntil(
                    () => textCard.Patterns.SelectionItem.Pattern.IsSelected.Value,
                    TimeSpan.FromSeconds(10)),
                "SelectionItem.Select did not take");
            Assert.True(
                SpinWait.SpinUntil(
                    () => tree
                        .FindAllDescendants(automation.ConditionFactory.ByControlType(
                            ControlType.TreeItem))
                        .Any(item => item.Properties.ItemStatus.Value.StartsWith(
                            "connection ", StringComparison.Ordinal)),
                    TimeSpan.FromSeconds(10)),
                "the selected card's connection rows never materialized");

            AssertAxeClean(process, "canvas-outline");

            // Invoke on a text card opens the CARD EDITOR SHEET
            // (§E TE-11b: the interim read-only detail retired; the
            // activation seam asks the workspace for the real editor).
            // The pattern lives on the ITEM's own peer — no nested
            // element, which is the peered-elements-only trap.
            AutomationElement textCardToOpen = tree
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.TreeItem))
                .First(item => item.Properties.Name.Value.StartsWith(
                    "Text card \"", StringComparison.Ordinal));
            Assert.True(
                textCardToOpen.Patterns.Invoke.IsSupported,
                "a card row must expose Invoke");
            textCardToOpen.Patterns.Invoke.Pattern.Invoke();
            // Invoke is asynchronous by contract: settle before reading.
            AutomationElement sheet = WaitForElement(
                window, "CanvasCardEditorSheet", TimeSpan.FromSeconds(10));
            Assert.Equal("Card editor", sheet.Properties.Name.Value);
            AutomationElement draft = WaitForElement(
                window, "CanvasCardEditorText", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => draft.Patterns.Value.IsSupported
                        && !string.IsNullOrEmpty(
                            draft.Patterns.Value.Pattern.Value.Value),
                    TimeSpan.FromSeconds(10)),
                "the editor sheet never carried the card's text");
            // Escape COMMITS (no changes here) and closes — the modal
            // must not swallow the legs below.
            draft.Focus();
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "CanvasCardEditorSheet")) is null,
                    TimeSpan.FromSeconds(10)),
                "the editor sheet never closed on Escape");

            // Keyboard-only reachability: focus the tree and press Enter
            // on a row. Foreground is re-asserted first — another app can
            // take it between launch and here.
            Keyboard.Press(VirtualKeyShort.ALT);
            window.SetForeground();
            Keyboard.Release(VirtualKeyShort.ALT);
            window.Focus();
            textCardToOpen.Focus();
            AssertEventuallyFocused(
                textCardToOpen, "the outline row never took keyboard focus");
            PressKey(VirtualKeyShort.RETURN);
            // Enter opens the editor sheet now (TE-11b): close it so
            // the legs below are not under a modal.
            _ = WaitForElement(
                window, "CanvasCardEditorSheet", TimeSpan.FromSeconds(10));
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "CanvasCardEditorSheet")) is null,
                    TimeSpan.FromSeconds(10)),
                "the keyboard leg's editor sheet never closed");

            // The surface switcher is one named group (A18). All three
            // arms have shipped — the table in PR B, the visual in PR D
            // (whose flip this branch carries) — so every arm is live,
            // and the visual arm's own journey exercises the switch.
            AutomationElement switcher = WaitForElement(
                window, "CanvasSurfaceSwitcher", TimeSpan.FromSeconds(10));
            Assert.Equal("Canvas view", switcher.Properties.Name.Value);
            AutomationElement visualChoice = WaitForElement(
                window, "CanvasShowVisual", TimeSpan.FromSeconds(10));
            Assert.True(
                visualChoice.Properties.IsEnabled.Value,
                "the Visual arm is disabled: the flip regressed.");

            // The t0 §5 banner and its focusable detail rows, on a
            // fixture whose entries core preserved but cannot show.
            OpenCanvasFromTree(window, automation, "malformed");
            AutomationElement banner = WaitForElement(
                window, "CanvasDegradedBanner", TimeSpan.FromSeconds(20));
            Assert.True(
                SpinWait.SpinUntil(
                    () => banner.Properties.Name.Value.Contains(
                        "preserved in the file but not shown", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(10)),
                $"the degraded banner never arrived; it reads '{banner.Properties.Name.Value}'");
            AutomationElement warnings = WaitForElement(
                window, "CanvasWarningRows", TimeSpan.FromSeconds(10));
            Assert.Equal("Canvas load warnings", warnings.Properties.Name.Value);
            Assert.NotEmpty(
                warnings.FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.ListItem)));

            AssertAxeClean(process, "canvas-degraded");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W6-1 PR B (#745): the canvas TABLE journey (the spec's
    /// "Canvas_TableJourney"). Switching the surface switcher to Table
    /// swaps the projection in the live UIA tree — the outline LEAVES it
    /// entirely — and what arrives is the W4-1 grid: Table and Grid
    /// patterns, the six mac column headers, the separately-focusable
    /// summary region, keyboard sort on Ctrl+Alt+S, and Enter activation
    /// that opens a card.
    /// </summary>
    /// <remarks>
    /// Honors the recorded journey traps: peered elements only, a
    /// foreground re-assert before every keyboard boundary (a plain
    /// SetForegroundWindow is DENIED to a background process; the
    /// synthetic Alt tap is what satisfies the foreground lock), and
    /// assertions that tolerate row virtualization — only realized rows
    /// are in the tree, so the sort is checked as "the realized column is
    /// non-decreasing and starts where ascending order starts", never as
    /// a fixed row count.
    /// </remarks>
    [Fact]
    [Trait("gate", "W-C")]
    public void CanvasSurfaces_TableGridSortSelectionAndActivation_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-canvas-table-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Canvas Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        CopyCanvasFixture("sample.canvas", Path.Combine(vaultRoot, "sample.canvas"));

        Process? process = null;
        GateJourney.Run(nameof(CanvasSurfaces_TableGridSortSelectionAndActivation_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-canvas-table-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Canvas table"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            OpenCanvasFromTree(window, automation, "sample");
            _ = WaitForElement(window, "CanvasOutlineTree", TimeSpan.FromSeconds(20));

            // The switcher's table arm is LIVE from this slice (contract
            // B10) — it was disabled in PR A.
            AutomationElement tableChoice = WaitForElement(
                window, "CanvasShowTable", TimeSpan.FromSeconds(10));
            Assert.True(
                tableChoice.Properties.IsEnabled.Value,
                "the Table arm of the surface switcher must be enabled once its "
                + "projection ships");
            tableChoice.Patterns.SelectionItem.Pattern.Select();

            AutomationElement grid = WaitForElement(
                window, "CanvasTableGrid", TimeSpan.FromSeconds(20));
            // Contract B11: exactly one projection is in the tree. The
            // outline is COLLAPSED, which takes it out of the tree
            // entirely rather than leaving it off screen.
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId("CanvasOutlineTree"))
                        is null,
                    TimeSpan.FromSeconds(10)),
                "the outline projection is still in the UIA tree while the table "
                + "is showing");

            // The substrate's patterns, on the element a client reads.
            Assert.True(grid.Patterns.Grid.IsSupported, "the table must expose Grid");
            Assert.True(grid.Patterns.Table.IsSupported, "the table must expose Table");
            Assert.Equal("Canvas table", grid.Properties.Name.Value);

            // Contract B2: the mac column inventory, in mac's order.
            Assert.True(
                SpinWait.SpinUntil(
                    () => grid.FindAllDescendants(
                        automation.ConditionFactory.ByControlType(ControlType.HeaderItem))
                        .Length >= 6,
                    TimeSpan.FromSeconds(10)),
                "the canvas table never materialized its six column headers");
            Assert.Equal(
                new[] { "Type", "Title", "Group", "Target", "Connections", "Color" },
                grid.FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.HeaderItem))
                    .Select(header => header.Properties.Name.Value)
                    .Take(6)
                    .ToArray());

            // Contract B9: mac's summary sentence, in the substrate's
            // separately-focusable region. `sample.canvas` is seven cards
            // and two groups.
            AutomationElement summary = WaitForElement(
                window, "CanvasTableGridSummary", TimeSpan.FromSeconds(10));
            Assert.Equal(
                "Summary: Canvas table: 7 cards, 2 groups.",
                summary.Properties.Name.Value);

            // Keyboard sort: Ctrl+Alt+S on the focused column (§8.7
            // forbids header-click-only sorting), which for the entry
            // cell is Type. Ascending kind order starts at `file`.
            AutomationElement firstTypeCell = WaitForCellStartingWith(grid, "Type: ");
            ReassertForegroundForAChord(window);
            firstTypeCell.Focus();
            AssertEventuallyFocused(
                firstTypeCell, "the canvas table's first cell never took focus");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_S);

            Assert.True(
                SpinWait.SpinUntil(
                    () => TypeColumn(grid) is ["Type: File", ..],
                    TimeSpan.FromSeconds(10)),
                "Ctrl+Alt+S did not sort the Type column ascending; the column "
                + $"reads [{string.Join(", ", TypeColumn(grid))}]");
            string[] sortedTypes = TypeColumn(grid);
            Assert.Equal(
                sortedTypes.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                sortedTypes);

            AssertAxeClean(process, "canvas-table");

            // Contract B6: the row-actions menu on the KEYBOARD route
            // (the Menu key; Shift+F10 is its twin), with the two
            // every verb LIVE since §G2 TG2-7 (a staged verb would be listed
            // DISABLED with its reason as HelpText — the channel the mac
            // RowAction contract names and the one a screen-reader user
            // gets; none remain). The menu is a
            // separate popup HWND, so it is looked up from the desktop
            // rather than under the window.
            // §E TE-8 flipped Delete LIVE on card rows; the menu is
            // asserted from a TEXT row so the expectation is
            // deterministic whatever the sort put first.
            AutomationElement menuAnchorCell =
                WaitForCellStartingWith(grid, "Type: Text");
            ReassertForegroundForAChord(window);
            menuAnchorCell.Focus();
            AssertEventuallyFocused(
                menuAnchorCell, "the text row never took focus for the menu");
            PressKey(VirtualKeyShort.APPS);
            AutomationElement[] rowActions = WaitForRowActionItems(automation, process.Id);
            Assert.Equal(
                new[] { "Open", "Toggle Mark", "Delete" },
                rowActions.Select(item => item.Properties.Name.Value).ToArray());
            Assert.True(
                rowActions[0].Properties.IsEnabled.Value,
                "Open must be live — it is the shipped verb");
            // §G2 TG2-7 (G2-12): Toggle Mark is LIVE from the same plan the
            // outline reads — the last staged reason retired with it.
            Assert.True(
                rowActions[1].Properties.IsEnabled.Value,
                "Toggle Mark went live in G2-12; a staged row here is the stale hand-list");
            Assert.True(
                rowActions[2].Properties.IsEnabled.Value,
                "Delete went live on card rows in TE-8; a disabled Delete "
                + "on a text row is the stale staging");
            // Close it before the activation leg: a live popup owns the
            // keyboard, and Enter would pick a menu item instead.
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => FindRowActionItems(automation, process.Id).Length == 0,
                    TimeSpan.FromSeconds(10)),
                "the row-actions menu never closed on Escape");

            // Contract B6: Enter opens the card through the same
            // activation seam the outline uses — a text card opens the
            // CARD EDITOR SHEET (§E TE-11b).
            AutomationElement textCell = WaitForCellStartingWith(grid, "Type: Text");
            ReassertForegroundForAChord(window);
            textCell.Focus();
            AssertEventuallyFocused(
                textCell, "the canvas table's text-card row never took focus");
            PressKey(VirtualKeyShort.RETURN);

            _ = WaitForElement(
                window, "CanvasCardEditorSheet", TimeSpan.FromSeconds(10));
            AutomationElement tableDraft = WaitForElement(
                window, "CanvasCardEditorText", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => tableDraft.Patterns.Value.IsSupported
                        && !string.IsNullOrEmpty(
                            tableDraft.Patterns.Value.Pattern.Value.Value),
                    TimeSpan.FromSeconds(10)),
                "activating a table row never opened the editor's text");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// The canvas table's row-action items, from the popup the Menu key
    /// opened. A WPF <c>ContextMenu</c> is its own HWND, so the search
    /// starts at the DESKTOP — and is filtered to THIS process, because
    /// a desktop-wide menu search on a shared runner can otherwise pick
    /// up another application's popup (the suite's recorded popup
    /// discipline). The substrate's menu is identified by its first item
    /// rather than by an automation id, because the id would be a hook
    /// this journey invented for itself.
    /// </summary>
    private static AutomationElement[] FindRowActionItems(
        UIA3Automation automation, int processId)
    {
        foreach (AutomationElement menu in automation.GetDesktop()
            .FindAllDescendants(
                automation.ConditionFactory.ByControlType(ControlType.Menu)
                    .And(automation.ConditionFactory.ByProcessId(processId))))
        {
            AutomationElement[] items = menu.FindAllDescendants(
                automation.ConditionFactory.ByControlType(ControlType.MenuItem));
            if (items.Any(item =>
                string.Equals(
                    item.Properties.Name.ValueOrDefault, "Open", StringComparison.Ordinal)))
            {
                return items;
            }
        }
        return [];
    }

    /// <summary>
    /// W6-1 PR C (#745): the canvas NAVIGATOR journey (the spec's
    /// "Canvas_NavigatorJourney"). Ctrl+F reaches the one filter field
    /// and its Value carries the needle; the result summary becomes a
    /// readable element and the projection narrows with it; Escape walks
    /// the t0 §2 M5 ladder one rung per press — the filter first, then
    /// the transient region; and Ctrl+Alt+Shift+I opens the Where-am-I
    /// panel with keyboard focus inside it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The ANNOUNCEMENTS are deliberately not asserted here, and that is
    /// the honest split rather than an omission (the B7 precedent). The
    /// shell posts them as UIA notification events, which this suite has
    /// no capture for; every one of them is pinned instead in
    /// `CanvasNavigatorTests` at the production funnel's own post seam,
    /// as the RENDERED text. What only a live UIA tree can prove — that
    /// the field is an Edit whose Value a client can read, that the
    /// summary is its own element, and that a chord really lands
    /// keyboard focus in the panel — is what this journey asserts.
    /// </para>
    /// <para>
    /// Honors the recorded journey traps: peered elements only, a
    /// foreground re-assert at every keyboard boundary, and an async
    /// settle after each chord.
    /// </para>
    /// </remarks>
    [Fact]
    [Trait("gate", "W-C")]
    public void CanvasSurfaces_NavigatorFilterAndWhereAmI_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-canvas-navigator-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Canvas Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        CopyCanvasFixture("sample.canvas", Path.Combine(vaultRoot, "sample.canvas"));

        Process? process = null;
        GateJourney.Run(nameof(CanvasSurfaces_NavigatorFilterAndWhereAmI_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-canvas-navigator-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Canvas navigator"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            OpenCanvasFromTree(window, automation, "sample");
            AutomationElement tree = WaitForElement(
                window, "CanvasOutlineTree", TimeSpan.FromSeconds(20));
            AutomationElement[] cards = WaitForTreeItems(automation, tree, 5);
            int unfiltered = cards.Length;

            // W7-7 (R-2): selecting the canvas's Files row shows it and
            // leaves focus on that row, so the canvas chords below first
            // need focus in the canvas — on a row, since the outline
            // container refuses SetFocus once it has rows.
            cards[0].Focus();
            AssertEventuallyFocused(
                cards[0], "the canvas outline's first row never took focus");

            // Ctrl+F reaches the ONE canvas filter field (contract C10).
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_F);
            AutomationElement filter = WaitForElement(
                window, "CanvasFilterField", TimeSpan.FromSeconds(10));
            Assert.Equal(ControlType.Edit, filter.Properties.ControlType.Value);
            Assert.Equal("Filter cards", filter.Properties.Name.Value);
            AssertEventuallyFocused(
                filter, "Ctrl+F never landed focus in the canvas filter field");

            // The needle goes in through the Value pattern — the same
            // surface a client reads it back from.
            filter.Patterns.Value.Pattern.SetValue("Research");
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(500));
            Assert.Equal("Research", filter.Patterns.Value.Pattern.Value.Value);

            // t0 §3: the result summary is its own readable element, and
            // the projection narrowed with it.
            AutomationElement summary = WaitForElement(
                window, "CanvasFilterSummary", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => summary.Properties.Name.Value.StartsWith(
                        "Filter results:", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(10)),
                $"the filter summary never became readable; it reads "
                + $"'{summary.Properties.Name.ValueOrDefault}'");
            Assert.True(
                SpinWait.SpinUntil(
                    () => tree.FindAllDescendants(
                        automation.ConditionFactory.ByControlType(ControlType.TreeItem))
                        .Length < unfiltered,
                    TimeSpan.FromSeconds(10)),
                "the outline never narrowed to the filtered set");

            // M5 rung 2: one Escape clears the filter and no more.
            ReassertForegroundForAChord(window);
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => filter.Patterns.Value.Pattern.Value.Value.Length == 0,
                    TimeSpan.FromSeconds(10)),
                "Escape did not consume the filter rung of the ladder");
            Assert.True(
                SpinWait.SpinUntil(
                    () => tree.FindAllDescendants(
                        automation.ConditionFactory.ByControlType(ControlType.TreeItem))
                        .Length == unfiltered,
                    TimeSpan.FromSeconds(10)),
                "clearing the filter did not restore every card");

            // Where-am-I: the chord opens the panel and puts the reader
            // in it (t0 §1.4, contract C11).
            ReassertForegroundForAChord(window);
            PressChord(
                VirtualKeyShort.CONTROL,
                VirtualKeyShort.ALT,
                VirtualKeyShort.SHIFT,
                VirtualKeyShort.KEY_I);
            AutomationElement readback = WaitForElement(
                window, "CanvasWhereAmIReadback", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => readback.Patterns.Value.IsSupported
                        && !string.IsNullOrEmpty(
                            readback.Patterns.Value.Pattern.Value.Value),
                    TimeSpan.FromSeconds(10)),
                "the Where-am-I panel never carried the readback text");
            AssertEventuallyFocused(
                readback, "Ctrl+Alt+Shift+I never landed focus in the Where-am-I panel");
            AutomationElement panel = WaitForElement(
                window, "CanvasWhereAmIPanel", TimeSpan.FromSeconds(10));
            Assert.Equal("Where am I?", panel.Properties.Name.Value);

            AssertAxeClean(process, "canvas-navigator");

            // M5 rung 3: the next Escape dismisses the panel.
            ReassertForegroundForAChord(window);
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(
                        automation.ConditionFactory.ByAutomationId(
                            "CanvasWhereAmIPanel")) is null,
                    TimeSpan.FromSeconds(10)),
                "Escape did not consume the surface rung and close the panel");
        }, () =>
        {
            if (process is not null && !process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5_000))
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>§D TD-7: the visual board's journey — the container
    /// and card peers through the real UIA bridge, the declared Value
    /// pattern, a rectangle that CHANGES after Ctrl+= (the stale-frame
    /// classic, asserted at the level it is true), and axe over peered
    /// elements only (the recorded trap). W7-7 R-12 (#1255) adds the
    /// board's ARROWS: Down, Up, Right and Left each move the seat, and
    /// each leaves the selected card's peer on screen inside the board —
    /// and, under a needle (follow-up #1270, D4), Down and Up walk onto
    /// and off a DIMMED card, the board's full scene.</summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void CanvasSurfaces_VisualBoardPeersAndZoom_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-canvas-visual-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Canvas Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        CopyCanvasFixture("sample.canvas", Path.Combine(vaultRoot, "sample.canvas"));

        Process? process = null;
        GateJourney.Run(nameof(CanvasSurfaces_VisualBoardPeersAndZoom_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-canvas-visual-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Canvas visual"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            OpenCanvasFromTree(window, automation, "sample");

            // The switcher's Visual arm is LIVE (the flip) and drives
            // the one surface switch.
            AutomationElement visualChoice = WaitForElement(
                window, "CanvasShowVisual", TimeSpan.FromSeconds(20));
            Assert.True(
                visualChoice.Properties.IsEnabled.Value,
                "the Visual radio is disabled: the flip did not reach the tree.");
            visualChoice.AsRadioButton().IsChecked = true;

            // The board is a real Group with the declared VALUE
            // pattern (DD-5) carrying the zoom.
            AutomationElement board = WaitForElement(
                window, "CanvasVisualBoard", TimeSpan.FromSeconds(20));
            Assert.Equal("Canvas visual view", board.Properties.Name.Value);
            var value = board.Patterns.Value;
            Assert.True(value.IsSupported, "the container's Value pattern is missing (DD-5).");
            Assert.StartsWith("Zoom ", value.Pattern.Value.Value, StringComparison.Ordinal);

            // Card peers: materialized Buttons with unique non-empty
            // names from core's speakable name (D3/D5's journey half).
            AutomationElement[] cards = Retry.WhileEmpty(
                () => board.FindAllChildren(
                    finder => finder.ByControlType(ControlType.Button)),
                TimeSpan.FromSeconds(20)).Result ?? [];
            Assert.True(cards.Length >= 1, "no card peers materialized.");
            string[] names = [.. cards.Select(card => card.Properties.Name.Value)];
            Assert.All(names, name => Assert.False(string.IsNullOrWhiteSpace(name)));
            Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());

            // The stale-frame classic: zoom, then re-query the SAME
            // card's rectangle — it must change (D3).
            System.Drawing.Rectangle before = cards[0].Properties.BoundingRectangle.Value;
            board.Focus();
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.OEM_PLUS);
            AutomationElement after = Retry.WhileNull(
                () => board.FindAllChildren(
                        finder => finder.ByControlType(ControlType.Button))
                    .FirstOrDefault(card => card.Properties.Name.Value == names[0]),
                TimeSpan.FromSeconds(10)).Result!;
            Assert.True(
                Retry.WhileTrue(
                    () => after.Properties.BoundingRectangle.Value == before,
                    TimeSpan.FromSeconds(10)).Success,
                "the card's rectangle did not change after Ctrl+=: the peer "
                + "answered a stale frame.");

            // A select through the pattern moves the selection.
            var item = after.Patterns.SelectionItem;
            Assert.True(item.IsSupported, "the card's SelectionItem pattern is missing.");
            item.Pattern.Select();
            Assert.True(
                Retry.WhileFalse(
                    () => item.Pattern.IsSelected.Value,
                    TimeSpan.FromSeconds(10)).Success,
                "the selected card does not report IsSelected.");

            // WB-26 (#1277, contract 34 D5): a labelled edge is a Custom
            // "connection" child of the board, named by core's traversal
            // phrase with both endpoints, and its Invoke selects the card at
            // the arrow's head — here the "supports" edge's to-node. The axe
            // scan below covers the edge peers with the cards.
            const string Supports =
                "Text card \"Core question\" connects to Text card \"Evidence so far\", labelled \"supports\"";
            AutomationElement edge = Retry.WhileNull(
                () => board.FindAllChildren(finder => finder.ByControlType(ControlType.Custom))
                    .FirstOrDefault(child => child.Properties.Name.Value == Supports),
                TimeSpan.FromSeconds(10)).Result
                ?? throw new Xunit.Sdk.XunitException(
                    $"the board has no Custom child named \"{Supports}\": the labelled edge is not a peer.");
            Assert.Equal("connection", edge.Properties.LocalizedControlType.Value);
            Assert.True(edge.Patterns.Invoke.IsSupported, "the edge peer's Invoke pattern is missing (D5).");
            edge.Patterns.Invoke.Pattern.Invoke();
            AutomationElement head = Retry.WhileNull(
                () => board.FindAllChildren(finder => finder.ByControlType(ControlType.Button))
                    .FirstOrDefault(card => card.Properties.Name.Value == "Evidence so far"),
                TimeSpan.FromSeconds(10)).Result
                ?? throw new Xunit.Sdk.XunitException("the \"Evidence so far\" card peer never materialized.");
            Assert.True(
                Retry.WhileFalse(
                    () => head.Patterns.SelectionItem.Pattern.IsSelected.Value,
                    TimeSpan.FromSeconds(10)).Success,
                "Invoke on the \"supports\" edge did not select its to-node (D5's end-style table).");

            AssertAxeClean(process, "canvas-visual");

            // W7-7 R-12 (#1255; the NVDA pass's F12): the board's ARROWS
            // move the seat — Down/Up the reading-order move (contract 34
            // D15), Right/Left the connections (owner decision OD-5) — and
            // every move brings its seat INTO VIEW (the presenter's reveal,
            // D4). The pass heard "End of canvas." for Down and "Start of
            // canvas." for Up with the seat never moving, and nothing at all
            // for Right and Left. Cards are reached through the board's
            // Selection pattern rather than its child list: a peer is
            // identity-stable (D3) and reads its rectangle live, while the
            // list can still be the one the board's first, unlaid-out
            // install produced.
            AutomationElement question = Retry.WhileNull(
                () => board.FindAllChildren(
                        finder => finder.ByControlType(ControlType.Button))
                    .FirstOrDefault(card => card.Properties.Name.Value == "Core question"),
                TimeSpan.FromSeconds(10)).Result
                ?? throw new Xunit.Sdk.XunitException(
                    "the \"Core question\" card peer never materialized.");
            question.Patterns.SelectionItem.Pattern.Select();
            Assert.True(
                Retry.WhileFalse(
                    () => question.Patterns.SelectionItem.Pattern.IsSelected.Value,
                    TimeSpan.FromSeconds(10)).Success,
                "premise: \"Core question\" never took the seat through its peer.");
            ReassertForegroundForAChord(window);
            board.Focus();
            AssertEventuallyFocused(board, "the visual board never took the keys for its arrows");

            // Down and Up, each leaving its seat on the board; the round trip
            // also hands this journey the "Evidence so far" peer.
            PressKey(VirtualKeyShort.DOWN);
            AssertTheSeatIsOnTheBoard(board, "Evidence so far", "DOWN");
            AutomationElement evidence = SeatedCard(board)
                ?? throw new Xunit.Sdk.XunitException("the board reports no seat after Down.");
            PressKey(VirtualKeyShort.UP);
            AssertTheSeatIsOnTheBoard(board, "Core question", "UP");

            // Zoom to the seat (Shift+2): "Core question" centred and large,
            // so its neighbours start OUTSIDE the board — the premise the two
            // measured blocks below need.
            System.Drawing.Rectangle beforeZoom = CardRectangle(question);
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_2);
            Assert.True(
                SpinWait.SpinUntil(
                    () => CardRectangle(question) != beforeZoom,
                    TimeSpan.FromSeconds(10)),
                "premise: Shift+2 never zoomed the board to the seat.");

            // A MOVE whose destination starts outside the board: Down, to
            // "Evidence so far".
            AssertAnArrowRevealsAnOffBoardDestination(
                board, VirtualKeyShort.DOWN, question, evidence, "the move (Down)");
            // A FOLLOW whose destination starts outside the board: Left, back
            // along the "supports" connection to "Core question".
            AssertAnArrowRevealsAnOffBoardDestination(
                board, VirtualKeyShort.LEFT, evidence, question, "the follow (Left)");
            // Right follows "supports" forward again.
            PressKey(VirtualKeyShort.RIGHT);
            AssertTheSeatIsOnTheBoard(board, "Evidence so far", "RIGHT");

            // Follow-up #1270 (contract 34 D4): the board draws the FULL
            // scene and a needle only DIMS, so its arrows walk the dimmed
            // cards too. Under a needle that keeps "Core question" alone,
            // Down from it seats the dimmed "Evidence so far" — the filtered
            // walk stayed put and said "End of canvas." — and Up comes back.
            question.Patterns.SelectionItem.Pattern.Select();
            Assert.True(
                Retry.WhileFalse(
                    () => question.Patterns.SelectionItem.Pattern.IsSelected.Value,
                    TimeSpan.FromSeconds(10)).Success,
                "premise: \"Core question\" never took the seat back through its peer.");
            AutomationElement filter = WaitForElement(
                window, "CanvasFilterField", TimeSpan.FromSeconds(10));
            filter.Patterns.Value.Pattern.SetValue("Core question");
            AutomationElement summary = WaitForElement(
                window, "CanvasFilterSummary", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => summary.Properties.Name.ValueOrDefault?.StartsWith(
                        "Filter results: 1 of ", StringComparison.Ordinal) == true,
                    TimeSpan.FromSeconds(10)),
                "premise: the needle never narrowed the canvas to \"Core question\" alone; the "
                + $"summary reads '{summary.Properties.Name.ValueOrDefault}'.");
            ReassertForegroundForAChord(window);
            board.Focus();
            AssertEventuallyFocused(board, "the visual board never took the keys back from the filter");
            PressKey(VirtualKeyShort.DOWN);
            AssertTheSeatIsOnTheBoard(board, "Evidence so far", "DOWN onto a dimmed card");
            PressKey(VirtualKeyShort.UP);
            AssertTheSeatIsOnTheBoard(board, "Core question", "UP from a dimmed card");
        }, () =>
        {
            process?.Kill(entireProcessTree: true);
            process?.Dispose();
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
        });
    }

    /// <summary>
    /// W7-7 R-12 (#1255): after a board move the SEATED card is the
    /// expected card and lies on screen inside the board — a non-empty
    /// rectangle within the renderer's own. Polled, because the peer reads
    /// the installed state and the install trails the key.
    /// </summary>
    private static void AssertTheSeatIsOnTheBoard(
        AutomationElement board, string expected, string leg)
    {
        string seen = "(nothing)";
        System.Drawing.Rectangle card = default;
        bool onTheBoard = SpinWait.SpinUntil(
            () =>
            {
                AutomationElement? seat = SeatedCard(board);
                seen = seat?.Properties.Name.ValueOrDefault ?? "(nothing)";
                card = seat is null ? default : CardRectangle(seat);
                return seen == expected && IsOnTheBoard(board, card);
            },
            TimeSpan.FromSeconds(10));
        Assert.True(
            onTheBoard,
            $"{leg}: the seat is '{seen}' at {card}, not '{expected}' on screen inside the "
            + $"board at {board.Properties.BoundingRectangle.ValueOrDefault} — the arrow did "
            + "not move the seat, or the move never revealed it (R-12, D4).");
    }

    /// <summary>
    /// W7-7 R-12 (#1255), the reveal's discriminating witness: one board
    /// arrow whose destination STARTS OUTSIDE the board. The premise is
    /// asserted — zoomed in (centre-preserving, at most three steps) until
    /// the destination's rectangle is not inside the board — and after the
    /// press, BOTH that the viewport changed (the origin card's rectangle
    /// moved while the zoom did not) and that the destination now lies
    /// inside the board. A reveal that did nothing fails both; a
    /// destination that started in view would prove nothing, so it fails
    /// the premise instead of passing.
    /// </summary>
    private static void AssertAnArrowRevealsAnOffBoardDestination(
        AutomationElement board,
        VirtualKeyShort key,
        AutomationElement origin,
        AutomationElement destination,
        string leg)
    {
        string arrival = destination.Properties.Name.Value;
        for (int step = 0; step < 3 && IsOnTheBoard(board, CardRectangle(destination)); step++)
        {
            System.Drawing.Rectangle beforeStep = CardRectangle(origin);
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.OEM_PLUS);
            Wait.UntilInputIsProcessed();
            _ = SpinWait.SpinUntil(
                () => CardRectangle(origin) != beforeStep, TimeSpan.FromSeconds(5));
        }
        System.Drawing.Rectangle destinationBefore = CardRectangle(destination);
        Assert.False(
            IsOnTheBoard(board, destinationBefore),
            $"premise ({leg}): \"{arrival}\" already lay inside the board at "
            + $"{destinationBefore}, so revealing it would prove nothing.");
        System.Drawing.Rectangle originBefore = CardRectangle(origin);

        PressKey(key);
        AssertTheSeatIsOnTheBoard(board, arrival, leg);
        Assert.True(
            SpinWait.SpinUntil(
                () => CardRectangle(origin) != originBefore, TimeSpan.FromSeconds(10)),
            $"{leg}: the viewport never moved — \"{origin.Properties.Name.ValueOrDefault}\" "
            + $"still sits at {originBefore} — so nothing panned \"{arrival}\" in (D4).");
    }

    /// <summary>The seated card's peer, through the board's Selection
    /// pattern — which answers for the seat whether or not the board's
    /// cached child list holds it, a peer being identity-stable (D3).</summary>
    private static AutomationElement? SeatedCard(AutomationElement board)
    {
        try
        {
            return board.Patterns.Selection.Pattern.Selection.Value.FirstOrDefault();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>A card peer's rectangle, read live from the installed state
    /// — empty while the card is not materialized.</summary>
    private static System.Drawing.Rectangle CardRectangle(AutomationElement card)
    {
        try
        {
            return card.Properties.BoundingRectangle.ValueOrDefault;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return System.Drawing.Rectangle.Empty;
        }
    }

    /// <summary>Whether a card's rectangle is non-empty and inside the
    /// board's. Two pixels of slack: a reveal lands an edge ON the board's,
    /// and the two rectangles round separately.</summary>
    private static bool IsOnTheBoard(AutomationElement board, System.Drawing.Rectangle card)
    {
        try
        {
            System.Drawing.Rectangle bounds = board.Properties.BoundingRectangle.Value;
            bounds.Inflate(2, 2);
            return !card.IsEmpty && bounds.Contains(card);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    /// <summary>
    /// W7-7 R-12 (#1256; owner decision OD-3; the NVDA pass's F13): the
    /// KEYBOARD opens the CARD's menu — BOTH keys, Shift+F10 and the
    /// Applications key, on BOTH surfaces: each on a FRESH outline row
    /// (never asked for a menu, and not the first), and each on the visual
    /// board's seated card (not the first) — and never the workspace tab's
    /// (Duplicate Tab … Close Pane). The row's menu used to be assigned
    /// inside the opening event, too late for the request that asked, and
    /// the board had none, so both requests climbed to the tab's. Every
    /// key is its own leg: a route broken for one key alone fails that leg.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The witness DISCRIMINATES targeting: the labels are the same on
    /// every card, so a menu built for the wrong card would pass a label
    /// check. Toggle Mark is invoked from each of the four menus, and the
    /// outline then reads exactly those four cards marked — the first
    /// card, and every other card, untouched.
    /// </para>
    /// <para>
    /// A ContextMenu is its own popup HWND, so it is read from the desktop,
    /// filtered to this process (the suite's popup discipline), and its row
    /// is INVOKED through the pattern rather than focused: the CI desktop
    /// refuses a menu the keys (contract 34 E17's environment fact), while
    /// the popup still opens and its rows still act — the table journey's
    /// Menu-key leg and the diagram's.
    /// </para>
    /// </remarks>
    [Fact]
    [Trait("gate", "W-C")]
    public void Canvas_ContextMenus_OpenTheCardMenuByKeyboard()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-canvas-menus-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Canvas Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        CopyCanvasFixture("sample.canvas", Path.Combine(vaultRoot, "sample.canvas"));

        Process? process = null;
        GateJourney.Run(nameof(Canvas_ContextMenus_OpenTheCardMenuByKeyboard), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-canvas-menus-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Canvas context menus"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            OpenCanvasFromTree(window, automation, "sample");
            AutomationElement tree = WaitForElement(
                window, "CanvasOutlineTree", TimeSpan.FromSeconds(20));
            AutomationElement[] rows = WaitForTreeItems(automation, tree, 5);
            // R-4 (#1246; codex PR 3 round 8): the runtime item-name census at
            // this journey's representative state.
            AssertItemNamesAreSpeakable(process, "canvas-outline");

            // ---- The outline: BOTH keys, each on a FRESH row that is not
            // the first — never asked for a menu before, which is the case
            // the old opening-time assignment failed.
            string firstRow = rows[0].Properties.Name.Value;
            foreach ((string name, string leg, Action press) in new (string, string, Action)[]
            {
                ("Text card \"Evidence so far\"", "Shift+F10 on a fresh outline row",
                    () => PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F10)),
                ("Text card \"Unfiled thought\"", "the Applications key on a fresh outline row",
                    () => PressKey(VirtualKeyShort.APPS)),
            })
            {
                AutomationElement row = tree
                    .FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.TreeItem))
                    .FirstOrDefault(candidate => candidate.Properties.Name.Value.StartsWith(name, StringComparison.Ordinal))
                    ?? throw new Xunit.Sdk.XunitException($"premise ({leg}): the {name} row is absent from the outline.");
                Assert.NotEqual(firstRow, row.Properties.Name.Value);
                ReassertForegroundForAChord(window);
                row.Focus();
                AssertEventuallyFocused(row, $"premise ({leg}): the row never took keyboard focus");
                press();
                AssertTheCardMenuOpened(WaitForCardOrTabMenu(automation, process.Id, leg), leg);
                InvokeCardMenuRow(automation, process.Id, "Toggle Mark");
            }
            AssertExactlyTheseRowsAreMarked(
                automation,
                tree,
                ["Text card \"Evidence so far\"", "Text card \"Unfiled thought\""],
                "Toggle Mark from the two fresh rows' menus");

            // ---- The board: BOTH keys, each on a seated card that is not
            // the first. The seat the outline left is "Unfiled thought";
            // Up reads back to "Image: architecture diagram" and then to
            // "jsoncanvas.org" (R-12's reading-order move). Their marks are
            // read back from the OUTLINE: R-12's marks are the outline's own
            // status column; the board's children are refreshed per install
            // (#1261, c247b865).
            AutomationElement visualChoice = WaitForElement(
                window, "CanvasShowVisual", TimeSpan.FromSeconds(10));
            visualChoice.AsRadioButton().IsChecked = true;
            AutomationElement board = WaitForElement(
                window, "CanvasVisualBoard", TimeSpan.FromSeconds(20));
            foreach ((string leg, Action press) in new (string, Action)[]
            {
                ("Shift+F10 on the board's seated card",
                    () => PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F10)),
                ("the Applications key on the board's seated card",
                    () => PressKey(VirtualKeyShort.APPS)),
            })
            {
                ReassertForegroundForAChord(window);
                board.Focus();
                AssertEventuallyFocused(board, $"premise ({leg}): the visual board never took the keys");
                PressKey(VirtualKeyShort.UP);
                press();
                AssertTheCardMenuOpened(WaitForCardOrTabMenu(automation, process.Id, leg), leg);
                InvokeCardMenuRow(automation, process.Id, "Toggle Mark");
            }

            // The outline reads every card's mark: exactly the two focused
            // rows and the two seated cards — never the first card, never
            // another.
            WaitForElement(window, "CanvasShowOutline", TimeSpan.FromSeconds(10))
                .AsRadioButton().IsChecked = true;
            AssertExactlyTheseRowsAreMarked(
                automation,
                WaitForElement(window, "CanvasOutlineTree", TimeSpan.FromSeconds(20)),
                [
                    "Image card \"Image: architecture diagram\"",
                    "Link card \"jsoncanvas.org\"",
                    "Text card \"Evidence so far\"",
                    "Text card \"Unfiled thought\"",
                ],
                "Toggle Mark from the rows' and the seated cards' menus");
        }, () =>
        {
            process?.Kill(entireProcessTree: true);
            process?.Dispose();
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
        });
    }

    /// <summary>R-12: exactly these outline rows carry the mark — the cards
    /// the keyboard menus were opened for, and no other.</summary>
    private static void AssertExactlyTheseRowsAreMarked(
        UIA3Automation automation, AutomationElement outline, string[] expected, string leg)
    {
        string[] marked = [];
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    marked = MarkedRows(automation, outline);
                    return marked.SequenceEqual(expected);
                },
                TimeSpan.FromSeconds(10)),
            $"{leg} marked [{string.Join(", ", marked)}], not exactly "
            + $"[{string.Join(", ", expected)}]: a keyboard menu acted on a card it was not opened for.");
    }

    /// <summary>The outline rows whose status carries the mark, by name,
    /// in ordinal order.</summary>
    private static string[] MarkedRows(UIA3Automation automation, AutomationElement outline)
    {
        try
        {
            return [.. outline
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.TreeItem))
                .Where(row => (row.Properties.ItemStatus.ValueOrDefault ?? string.Empty)
                    .Contains("marked", StringComparison.Ordinal))
                .Select(row => row.Properties.Name.ValueOrDefault ?? string.Empty)
                .Order(StringComparer.Ordinal)];
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return [];
        }
    }

    /// <summary>
    /// The item names of the context menu a keyboard request opened in
    /// THIS process — the card's, whose first row is "Open", or (the F13
    /// defect) the workspace tab's, whose first is "Duplicate Tab" — waited
    /// for. Returning the tab's too is the point: a request that climbed to
    /// the wrong menu fails on what it opened, not on a timeout. Searched
    /// from the DESKTOP, filtered to this process, because a ContextMenu is
    /// its own popup HWND (<see cref="FindRowActionItems"/>'s discipline).
    /// </summary>
    private static string[] WaitForCardOrTabMenu(UIA3Automation automation, int processId, string leg)
    {
        string[] names = [];
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    names = OpenCardOrTabMenu(automation, processId);
                    return names.Length > 0;
                },
                TimeSpan.FromSeconds(15)),
            $"{leg}: the keyboard request opened no context menu at all");
        return names;
    }

    private static string[] OpenCardOrTabMenu(UIA3Automation automation, int processId)
    {
        try
        {
            foreach (AutomationElement menu in automation.GetDesktop()
                .FindAllDescendants(
                    automation.ConditionFactory.ByControlType(ControlType.Menu)
                        .And(automation.ConditionFactory.ByProcessId(processId))))
            {
                string[] names = [.. menu
                    .FindAllDescendants(
                        automation.ConditionFactory.ByControlType(ControlType.MenuItem))
                    .Select(item => item.Properties.Name.ValueOrDefault ?? string.Empty)];
                if (names.Contains("Open") || names.Contains("Duplicate Tab"))
                {
                    return names;
                }
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
        return [];
    }

    /// <summary>R-12: the menu that opened is the CARD's — its rows include
    /// Toggle Mark and Delete — and not the workspace tab's.</summary>
    private static void AssertTheCardMenuOpened(string[] names, string leg)
    {
        string opened = string.Join(", ", names);
        Assert.False(
            names.Contains("Duplicate Tab"),
            $"{leg} opened the workspace TAB's menu [{opened}], not the card's (F13).");
        Assert.True(
            names.Contains("Toggle Mark") && names.Contains("Delete"),
            $"{leg} opened a menu without the card's rows: [{opened}].");
    }

    /// <summary>Invoke one row of the open card menu through its pattern —
    /// never by focus, which the CI desktop refuses a menu — and wait for
    /// the menu to close behind it.</summary>
    private static void InvokeCardMenuRow(UIA3Automation automation, int processId, string name)
    {
        AutomationElement? row = null;
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    row = FindRowActionItems(automation, processId).FirstOrDefault(item =>
                        string.Equals(item.Properties.Name.ValueOrDefault, name, StringComparison.Ordinal));
                    return row is not null;
                },
                TimeSpan.FromSeconds(10)),
            $"the card menu has no \"{name}\" row to invoke");
        row!.Patterns.Invoke.Pattern.Invoke();
        Assert.True(
            SpinWait.SpinUntil(
                () => FindRowActionItems(automation, processId).Length == 0,
                TimeSpan.FromSeconds(10)),
            $"the card menu did not close after \"{name}\"");
    }

    private static AutomationElement[] WaitForRowActionItems(
        UIA3Automation automation, int processId)
    {
        AutomationElement[] items = [];
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    items = FindRowActionItems(automation, processId);
                    return items.Length >= 3;
                },
                TimeSpan.FromSeconds(15)),
            "the row-actions menu never opened on the Menu key "
            + $"(saw {items.Length} items)");
        return items;
    }

    /// <summary>
    /// The Type column, top to bottom, through the UIA Grid pattern —
    /// which resolves a cell by (row, column) whether or not its
    /// container is realized, so row virtualization (the substrate's
    /// AT-safe setting) cannot turn this into an assertion about the
    /// window size. The same route `GridConformanceTests` reads cells
    /// by.
    /// </summary>
    /// <summary>
    /// W6-2 PR A (#746), contract A-16 (§W-C): the graph table journey —
    /// open the graph through the palette's `Open Graph` (the mac's label,
    /// byte-identical), wait for
    /// the grid, assert the mode switcher and core's nine headers, read a
    /// realized row's Name (P1's copy) and ItemStatus (the kind), read the
    /// summary region, sort by Ctrl+Alt+S and assert the indicator moved,
    /// activate a row and assert the note opened, and run axe over the
    /// table.
    /// </summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void GraphSurfaces_TableSortSelectionAndActivation_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-graph-table-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Graph Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(Path.Combine(vaultRoot, "Alpha.md"), "# Alpha\n\nLinks to [[Beta]] and [[Gamma]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Beta.md"), "# Beta\n\nLinks to [[Alpha]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Gamma.md"), "# Gamma\n\nLinks to [[Alpha]] and [[Missing Note]].\n");

        Process? process = null;
        GateJourney.Run(nameof(GraphSurfaces_TableSortSelectionAndActivation_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-graph-table-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Graph table"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();

            // The chordless row, through the palette (contract A-12). The
            // FIRST chord after launch needs the foreground credential a
            // synthesized key grants (CI on W6-2 PR B2's first push failed
            // here: the chord reached a window that did not yet hold the
            // foreground — the leaf journey's rule, TGB2-2) — and an OPEN
            // vault: the palette refuses while the vault is still opening
            // (`CommandPaletteNeedsVault`, contract P14), and the window shows
            // before the vault has opened; the files tree is the vault's
            // witness (CI on bf57f02, TGB2-8).
            WaitForVaultOpen(window);
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
            AutomationElement search = WaitForElement(window, "CommandPaletteSearch", TimeSpan.FromSeconds(10));
            search.Patterns.Value.Pattern.SetValue("Open Graph");
            AutomationElement results = WaitForElement(window, "CommandPaletteResults", TimeSpan.FromSeconds(10));
            AutomationElement? row = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            row = results
                                .FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.ListItem))
                                .FirstOrDefault(item => item.Name.StartsWith("Open Graph", StringComparison.Ordinal));
                            return row is not null;
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the palette never listed Open Graph");
            row!.Patterns.SelectionItem.Pattern.Select();
            PressKey(VirtualKeyShort.ENTER);

            AutomationElement grid = WaitForElement(window, "GraphTableGrid", TimeSpan.FromSeconds(20));
            Assert.True(grid.Patterns.Grid.IsSupported, "the graph table must expose Grid");
            Assert.True(grid.Patterns.Table.IsSupported, "the graph table must expose Table");
            Assert.Equal("Graph, data grid", grid.Properties.Name.Value);

            // Contract A-11 as W6-2 PR D lifts it (rule M, Term M2): the
            // switcher, both items live.
            AutomationElement tableChoice = WaitForElement(window, "GraphMode.table", TimeSpan.FromSeconds(10));
            AutomationElement diagramChoice = WaitForElement(window, "GraphMode.diagram", TimeSpan.FromSeconds(10));
            Assert.True(tableChoice.Properties.IsEnabled.Value, "the Table item must be enabled");
            Assert.True(diagramChoice.Properties.IsEnabled.Value, "the Diagram item must be enabled (W6-2 PR D)");

            // Contract A-5: core's nine headers in core's order.
            string[] expectedHeaders = ["Note", "Links in", "Links out", "Embeds in", "Embeds out", "Component", "Modified", "Folder", "Kind"];
            Assert.True(
                SpinWait.SpinUntil(
                    () => grid.FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.HeaderItem)).Length >= 9,
                    TimeSpan.FromSeconds(10)),
                "the graph table never materialized its nine column headers");
            Assert.Equal(
                expectedHeaders,
                grid.FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.HeaderItem))
                    .Select(header => header.Properties.Name.Value)
                    .Take(9)
                    .ToArray());

            // Contract A-7: the summary region carries core's summary verbatim.
            AutomationElement summary = WaitForElement(window, "GraphTableGridSummary", TimeSpan.FromSeconds(10));
            Assert.StartsWith("Summary: ", summary.Properties.Name.Value, StringComparison.Ordinal);
            Assert.Contains("notes", summary.Properties.Name.Value, StringComparison.Ordinal);

            // Contract A-6: a realized row's Name is P1's copy and its
            // ItemStatus the kind. The default sort is links-in descending,
            // so Alpha (two in-links) is the first row.
            AutomationElement firstCell = WaitForCellStartingWith(grid, "Note: ");
            AutomationElement firstRow = firstCell.Parent;
            Assert.StartsWith("Alpha", firstRow.Properties.Name.Value, StringComparison.Ordinal);
            Assert.Equal("Note", firstRow.Properties.ItemStatus.Value);

            // Contract A-5: Ctrl+Alt+S on the focused Note column sorts by
            // it, and the realized column is then ascending.
            ReassertForegroundForAChord(window);
            firstCell.Focus();
            AssertEventuallyFocused(firstCell, "the graph table's first cell never took focus");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_S);
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(500));
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        string[] notes = TypeColumn(grid);
                        return notes.Length > 1 && notes.SequenceEqual(notes.OrderBy(v => v, StringComparer.Ordinal));
                    },
                    TimeSpan.FromSeconds(10)),
                "Ctrl+Alt+S did not sort the Note column ascending; the column "
                + $"reads [{string.Join(", ", TypeColumn(grid))}]");

            AssertAxeClean(process, "graph-table");

            // Contract A-9: Enter opens the row's note in the graph's pane.
            AutomationElement alphaCell = WaitForCellStartingWith(grid, "Note: Alpha");
            ReassertForegroundForAChord(window);
            alphaCell.Focus();
            AssertEventuallyFocused(alphaCell, "the Alpha cell never took focus");
            PressKey(VirtualKeyShort.ENTER);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphTableGrid")) is null,
                    TimeSpan.FromSeconds(10)),
                "Enter on Alpha did not replace the graph tab with the note");
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.Properties.Name.Value.Contains("Alpha", StringComparison.Ordinal)
                        || window.FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.TabItem))
                            .Any(tab => tab.Name.StartsWith("Alpha", StringComparison.Ordinal)),
                    TimeSpan.FromSeconds(10)),
                "the Alpha note never opened");
        }, () =>
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            process?.Dispose();
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W6-2 PR C (#746), contract C-14 (§W-C): the navigator journey — open
    /// the graph through the palette and assert FOCUS landed on the grid's
    /// row (rule F, Term F6's arm); Shift+Tab twice to the filter field (the
    /// switcher between) and read its Name and HelpText; type a needle that
    /// matches one note, wait for the grid to narrow, read the count region's
    /// Name (core's render behind the label prefix); Escape → the field
    /// empties, the region collapses, focus lands on a grid row after the
    /// cleared rows land; the Orphaned Notes preset → the orphan subset with
    /// the region collapsed (the backend filter alone narrows); the
    /// Unresolved Links preset → the region reads the ghost count against the
    /// backend total and every row's ItemStatus is the ghost's kind cell;
    /// Where Am I? enabled in the palette while the table is quiescent
    /// (CD-24: the table's readback lands in this PR) and Ctrl+Alt+Shift+I on
    /// the grid opening the panel with the readback the announcement shares;
    /// the Graph menu's Verbosity → Terse → the focused row's Name the bare
    /// label, → Standard → the full copy; axe with the scan id
    /// `graph-navigator`.
    /// </summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void GraphSurfaces_NavigatorFilterAndWhereAmI_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-graph-navigator-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Navigator Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(Path.Combine(vaultRoot, "Alpha.md"), "# Alpha\n\nLinks to [[Beta]] and [[Gamma]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Beta.md"), "# Beta\n\nLinks to [[Alpha]] and [[Other Missing]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Gamma.md"), "# Gamma\n\nLinks to [[Alpha]] and [[Missing Note]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Solo.md"), "# Solo\n\nNo links at all.\n");

        // The expected strings are core's renders over the same vault, read
        // BEFORE the app opens it (no second session while the app runs).
        string needleCount;
        string ghostCount;
        int allRows;
        int ghostRows;
        string ghostStatus;
        string standardFirstName;
        string terseFirstName;
        string soloStandardName;
        string secondGhostReadback;
        using (uniffi.slate_uniffi.VaultSession session = uniffi.slate_uniffi.VaultSession.OpenFilesystem(vaultRoot))
        {
            using var cancel = new uniffi.slate_uniffi.CancelToken();
            session.ScanInitial(cancel);
            uniffi.slate_uniffi.GraphTableSort sort = uniffi.slate_uniffi.SlateUniffiMethods.GraphTableDefaultSort();
            // The fresh open's query is the default config's filters through
            // the preferences' one mapper (C-10) — mirrored here field for field.
            uniffi.slate_uniffi.GraphFilterConfig defaults =
                uniffi.slate_uniffi.SlateUniffiMethods.GraphConfigDefault().Filters;
            var plain = new uniffi.slate_uniffi.GraphVisibilityQuery(
                new uniffi.slate_uniffi.GraphFilter(defaults.IncludeAttachments, defaults.IncludeGhosts, defaults.OrphansOnly),
                string.Empty, null);
            uniffi.slate_uniffi.GraphTableRows all = session.GraphTableRows(plain, sort);
            // Core's default filters show ghosts: the four notes AND the one
            // unresolved target are the cleared grid's rows.
            allRows = all.Rows.Length;
            uniffi.slate_uniffi.GraphTableRows narrowed = session.GraphTableRows(plain with { NameQuery = "Alph" }, sort);
            needleCount = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphFilterCount(
                (uint)narrowed.Rows.Length, (uint)narrowed.Total));
            uniffi.slate_uniffi.GraphTableRows ghosts = session.GraphTableRows(
                uniffi.slate_uniffi.SlateUniffiMethods.GraphPresetQuery(uniffi.slate_uniffi.GraphPreset.Unresolved), sort);
            ghostRows = ghosts.Rows.Length;
            ghostCount = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphFilterCount(
                (uint)ghosts.Rows.Length, (uint)ghosts.Total));
            int kind = Array.FindIndex(
                uniffi.slate_uniffi.SlateUniffiMethods.GraphTableColumns(),
                column => column.Column == uniffi.slate_uniffi.GraphTableColumn.Kind);
            ghostStatus = ghosts.Rows[0].Cells[kind];
            // The default sort is links-in descending: Alpha (two in-links) is
            // the first row; its Name at Standard is P1's copy, at Terse the
            // bare label.
            uniffi.slate_uniffi.GraphTableRow first = all.Rows[0];
            var copy = new uniffi.slate_uniffi.GraphRowCopy(
                first.Label, first.Kind, first.LinksIn, first.LinksOut,
                first.Kind == uniffi.slate_uniffi.GraphNodeKind.Ghost ? first.LinksIn + first.EmbedsIn : 0, false);
            standardFirstName = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphRow(uniffi.slate_uniffi.GraphVerbosity.Standard, copy));
            terseFirstName = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphRow(uniffi.slate_uniffi.GraphVerbosity.Terse, copy));
            Assert.Equal(first.Label, terseFirstName);
            // The Standard oracle for the row the LEVEL WALK actually reads —
            // Solo, the orphans preset's one row (IPG-25: the walk asserted a
            // prefix and discarded the oracle it had computed for Alpha).
            uniffi.slate_uniffi.GraphTableRow solo = session.GraphTableRows(
                uniffi.slate_uniffi.SlateUniffiMethods.GraphPresetQuery(uniffi.slate_uniffi.GraphPreset.Orphans), sort).Rows[0];
            soloStandardName = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphRow(
                uniffi.slate_uniffi.GraphVerbosity.Standard,
                new uniffi.slate_uniffi.GraphRowCopy(
                    solo.Label, solo.Kind, solo.LinksIn, solo.LinksOut,
                    solo.Kind == uniffi.slate_uniffi.GraphNodeKind.Ghost ? solo.LinksIn + solo.EmbedsIn : 0, false)));
            // The readback the reader hears on the SECOND ghost (IPG-24: the
            // journey asserted only that the text carried "component", which
            // the first ghost, a wrong component or wrong degrees all pass).
            uniffi.slate_uniffi.GraphTableRow secondGhost = ghosts.Rows[1];
            secondGhostReadback = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphWhereAmI(
                new uniffi.slate_uniffi.GraphWhereAmISelection.Node(
                    new uniffi.slate_uniffi.GraphRowCopy(
                        secondGhost.Label, secondGhost.Kind, secondGhost.LinksIn, secondGhost.LinksOut,
                        secondGhost.LinksIn, false),
                    secondGhost.Component),
                null,
                new uniffi.slate_uniffi.GraphWhereAmIFilter.UnresolvedOnly(),
                string.Empty));
        }

        Process? process = null;
        GateJourney.Run(nameof(GraphSurfaces_NavigatorFilterAndWhereAmI_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-graph-navigator-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Graph navigator"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();
            WaitForVaultOpen(window);

            // Rule F, Term F6: the palette's close routes to the graph arm and
            // the landing seats the grid's row.
            RunPaletteCommand(window, automation, "Open Graph");
            AutomationElement grid = WaitForElement(window, "GraphTableGrid", TimeSpan.FromSeconds(20));
            // A realised ROW's cell, not merely "inside the grid" (IPG-41):
            // the helper answers true for the grid ROOT, which is where focus
            // lands when no cell takes it — the very failure Term F4's
            // container-realisation clause exists for.
            Assert.True(
                SpinWait.SpinUntil(
                    () => FocusIsInside(automation, "GraphTableGrid")
                        && automation.FocusedElement().Properties.ClassName.ValueOrDefault == "DataGridCell",
                    TimeSpan.FromSeconds(10)),
                $"the open did not land focus on a realised row cell; focus is {DescribeFocusedElement(automation)}");

            // C-5's order with nothing narrowing: Shift+Tab to the switcher
            // (one stop — the checked Table choice; the switcher panel itself
            // has no peer, so the choice is what UIA reports), Shift+Tab again
            // to the field.
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphMode.table"), TimeSpan.FromSeconds(10)),
                $"Shift+Tab from the grid did not reach the switcher; focus is {DescribeFocusedElement(automation)}");
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
            AutomationElement field = WaitForElement(window, "GraphFilterField", TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(field, $"Shift+Tab from the switcher did not reach the filter field; focus is {DescribeFocusedElement(automation)}.");
            Assert.Equal("Filter graph by note name", field.Properties.Name.Value);
            Assert.Equal("Filter notes", field.Properties.HelpText.Value);

            // A needle matching one note: the grid narrows, the region reads
            // core's count behind the label prefix.
            Keyboard.Type("Alph");
            Assert.True(
                SpinWait.SpinUntil(() => RowCount(grid) == 1, TimeSpan.FromSeconds(10)),
                $"the needle did not narrow the grid to one row; it reads {RowCount(grid)}");
            AutomationElement summary = WaitForElement(window, "GraphFilterSummary", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(() => summary.Properties.Name.ValueOrDefault == "Filter results: " + needleCount, TimeSpan.FromSeconds(10)),
                $"the count region reads '{summary.Properties.Name.ValueOrDefault}', not '{"Filter results: " + needleCount}'");

            // Escape (rung 1): the field empties, the region collapses, and the
            // landing waits for the cleared rows (Term F3) before seating a row.
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(() => field.Patterns.Value.Pattern.Value.ValueOrDefault == string.Empty, TimeSpan.FromSeconds(10)),
                "Escape did not clear the needle");
            Assert.True(
                SpinWait.SpinUntil(() => RowCount(grid) == allRows, TimeSpan.FromSeconds(10)),
                $"the cleared rows never landed; the grid reads {RowCount(grid)}, not {allRows}");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphTableGrid"), TimeSpan.FromSeconds(10)),
                $"Escape did not seat the reader on the cleared rows; focus is {DescribeFocusedElement(automation)}");
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphFilterSummary")) is not { } filterSummaryElement
                        || filterSummaryElement.Properties.IsOffscreen.ValueOrDefault,
                    TimeSpan.FromSeconds(10)),
                "the count region did not collapse when nothing narrows");

            // The Orphaned Notes preset (route (b)): the orphan subset, the region
            // collapsed — the backend filter alone narrows, one outcome.
            RunPaletteCommand(window, automation, "Graph: Orphaned Notes");
            Assert.True(
                SpinWait.SpinUntil(() => RowCount(grid) == 1 && TypeColumn(grid)[0].Contains("Solo", StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
                $"the orphans preset did not narrow the grid to Solo; it reads [{string.Join(", ", TypeColumn(grid))}]");
            Assert.True(
                window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphFilterSummary")) is not { } filterSummaryElement
                    || filterSummaryElement.Properties.IsOffscreen.ValueOrDefault,
                "the count region showed under a backend-only narrowing");

            // The Unresolved Links preset: the region reads the ghost count
            // against the backend total; every row's ItemStatus is the ghost's kind.
            RunPaletteCommand(window, automation, "Graph: Unresolved Links");
            Assert.True(
                SpinWait.SpinUntil(() => RowCount(grid) == ghostRows, TimeSpan.FromSeconds(10)),
                $"the unresolved preset did not show {ghostRows} ghost rows; the grid reads {RowCount(grid)}");
            summary = WaitForElement(window, "GraphFilterSummary", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(() => summary.Properties.Name.ValueOrDefault == "Filter results: " + ghostCount, TimeSpan.FromSeconds(10)),
                $"the count region reads '{summary.Properties.Name.ValueOrDefault}', not '{"Filter results: " + ghostCount}'");
            AutomationElement ghostCell = WaitForCellStartingWith(grid, "Note: ");
            Assert.Equal(ghostStatus, ghostCell.Parent.Properties.ItemStatus.Value);

            // Where Am I? (C-8, CD-24): enabled in the palette while the table is
            // quiescent; the chord on the grid opens the panel with the readback.
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
            AutomationElement search = WaitForElement(window, "CommandPaletteSearch", TimeSpan.FromSeconds(10));
            search.Patterns.Value.Pattern.SetValue("Graph: Where Am I?");
            AutomationElement results = WaitForElement(window, "CommandPaletteResults", TimeSpan.FromSeconds(10));
            AutomationElement? whereAmIRow = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        try
                        {
                            whereAmIRow = results
                                .FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.ListItem))
                                .FirstOrDefault(item => item.Name.StartsWith("Graph: Where Am I?", StringComparison.Ordinal));
                            return whereAmIRow is not null;
                        }
                        catch (System.Runtime.InteropServices.COMException)
                        {
                            return false;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                "the palette never listed Graph: Where Am I?");
            Assert.True(whereAmIRow!.Properties.IsEnabled.Value, "Where Am I? must be enabled while the table is quiescent");
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(() => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("CommandPaletteSearch")) is null, TimeSpan.FromSeconds(10)),
                "the palette did not close");
            ReassertForegroundForAChord(window);
            // The preset's landing seated the FIRST ghost silently (rule F,
            // Term F4: the seat writes no key) — the shared key was cleared
            // when the orphans snapshot dropped Alpha. The reader's own move
            // to the second ghost writes the key the readback reads.
            ghostCell = WaitForCellStartingWith(grid, "Note: ");
            ghostCell.Focus();
            AssertEventuallyFocused(ghostCell, "the ghost cell never took focus");
            PressKey(VirtualKeyShort.DOWN);
            Assert.True(
                SpinWait.SpinUntil(() => !ghostCell.Properties.HasKeyboardFocus.ValueOrDefault && FocusIsInside(automation, "GraphTableGrid"), TimeSpan.FromSeconds(10)),
                $"Down did not move the reader to the second ghost; focus is {DescribeFocusedElement(automation)}");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_I);
            AutomationElement readback = WaitForElement(window, "GraphWhereAmIReadback", TimeSpan.FromSeconds(10));
            Assert.Equal("Where am I?", readback.Properties.Name.Value);
            string readbackText = readback.Patterns.Value.Pattern.Value.Value;
            // Core's render for the row the reader is ON, exactly — the label,
            // the degrees, the component and the filter prose (IPG-24). The
            // table's readback carries no zoom clause (CD-24), which the
            // oracle's `null` says and this re-states for the reader.
            Assert.Equal(secondGhostReadback, readbackText);
            Assert.DoesNotContain("zoom", readbackText, StringComparison.Ordinal);
            AssertEventuallyFocused(readback, "the panel did not take the keys from the grid");
            // Escape's rung 0: the panel closes and the reader returns to the row.
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphWhereAmIReadback")) is not { } readbackElement
                        || readbackElement.Properties.IsOffscreen.ValueOrDefault,
                    TimeSpan.FromSeconds(10)),
                "Escape did not close the panel");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphTableGrid"), TimeSpan.FromSeconds(10)),
                $"the panel's close did not return the keys to the grid; focus is {DescribeFocusedElement(automation)}");

            // Back to the plain table for the level walk: the Orphaned Notes
            // preset again narrows to Solo; the level walk reads whatever row
            // is first, so clear the presets through the field's needle route
            // is not needed — the graph menu's items act on the current rows.
            RunPaletteCommand(window, automation, "Graph: Orphaned Notes");
            Assert.True(SpinWait.SpinUntil(() => RowCount(grid) == 1, TimeSpan.FromSeconds(10)), "the orphans preset did not narrow the grid");

            // C-9, C-12: the Graph menu's Verbosity submenu, built from core's
            // vector — Terse re-names the rows to the bare label, Standard to
            // the full copy. Through UIA's menu patterns.
            ReassertForegroundForAChord(window);
            AutomationElement soloCell = WaitForCellStartingWith(grid, "Note: Solo");
            soloCell.Focus();
            AssertEventuallyFocused(soloCell, "the Solo cell never took focus");
            SelectGraphVerbosity(window, automation, "terse");
            Assert.True(
                SpinWait.SpinUntil(
                    () => WaitForCellStartingWith(grid, "Note: Solo").Parent.Properties.Name.ValueOrDefault == "Solo",
                    TimeSpan.FromSeconds(10)),
                $"Terse did not re-name the row to the bare label; it reads '{WaitForCellStartingWith(grid, "Note: Solo").Parent.Properties.Name.ValueOrDefault}'");
            SelectGraphVerbosity(window, automation, "standard");
            Assert.True(
                SpinWait.SpinUntil(
                    () => WaitForCellStartingWith(grid, "Note: Solo").Parent.Properties.Name.ValueOrDefault == soloStandardName,
                    TimeSpan.FromSeconds(10)),
                $"Standard did not re-name the row to core's copy '{soloStandardName}'; it reads '{WaitForCellStartingWith(grid, "Note: Solo").Parent.Properties.Name.ValueOrDefault}'");
            // Alpha's pair proves the two levels differ at all, which is what
            // makes the Terse assertion above a real one.
            Assert.NotEqual(standardFirstName, terseFirstName);

            AssertAxeClean(process, "graph-navigator");
        }, () =>
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            process?.Dispose();
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W6-2 PR E (#746), contract E-13 (§W-C): the inspector journey — open
    /// the graph through the palette and land on the grid; the header's
    /// toggle (GraphInspectorToggle, by its Toggle pattern) → the pane's
    /// Group "Graph inspector" with the keys inside it; the four sections by
    /// name; Unresolved off → the grid's rows fall by the ghost count
    /// (oracle: two graph_table_rows reads BEFORE the app opens, with and
    /// without ghosts) and the count region reads core's FilterCount render;
    /// the .slate/graph.json on disk carries includeGhosts: false within the
    /// save window (oracle: core's encoder over the expected config, read
    /// after the window); Add Group → one row whose colour picker reads
    /// core's next style's title and whose ring picker the matching ring
    /// title, the keys in its query field; type "note" → the row's query
    /// and the file carries the group; Remove group 1 → the empty text
    /// returns, the keys on Add Group; the toggle → the pane hidden, the
    /// keys on the grid's row (rule F's request; IGW-4); Shift+Tab to the
    /// switcher, Right to Diagram → the renderer takes the keys; the toggle
    /// → the pane shown, the keys in the pane; the Repel slider by Right
    /// (one SmallChange) → its RangeValue moved and, after the save window,
    /// the file carries the new repel; the toggle → the pane hidden, the
    /// keys on the renderer; Ctrl+Alt+Shift+I → the readback's filter clause
    /// reflects the flags (the render of GraphWhereAmI with the expected
    /// Normal(orphansOnly: false, includeAttachments: false, includeGhosts:
    /// false) clause); Escape; the toggle → the pane shown; axe with the
    /// scan id `graph-inspector` while the pane is shown (IGW-5). The
    /// announcements are not observable through UIA; the facts pin them.
    /// </summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void GraphInspector_FiltersGroupsAndForces_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-graph-inspector-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Inspector Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(Path.Combine(vaultRoot, "Alpha.md"), "# Alpha\n\nLinks to [[Beta]] and [[Gamma]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Beta.md"), "# Beta\n\nLinks to [[Alpha]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Gamma.md"), "# Gamma\n\nLinks to [[Alpha]] and [[Missing Note]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Solo.md"), "# Solo\n\nNo links at all.\n");
        string configPath = Path.Combine(vaultRoot, ".slate", "graph.json");

        // The expected strings and configs are core's over the same vault,
        // read BEFORE the app opens it (no second session while the app runs).
        int allRows;
        int noGhostRows;
        string noGhostCount;
        uniffi.slate_uniffi.GraphConfig defaults = uniffi.slate_uniffi.SlateUniffiMethods.GraphConfigDefault();
        uniffi.slate_uniffi.GraphFilterConfig filters = defaults.Filters;
        Assert.True(filters.IncludeGhosts, "the default filter has ghosts IN (IGV-4); the journey turns Unresolved off");
        Assert.False(filters.IncludeAttachments, "the default filter has attachments OUT (IGV-4)");
        using (uniffi.slate_uniffi.VaultSession session = uniffi.slate_uniffi.VaultSession.OpenFilesystem(vaultRoot))
        {
            using var cancel = new uniffi.slate_uniffi.CancelToken();
            session.ScanInitial(cancel);
            uniffi.slate_uniffi.GraphTableSort sort = uniffi.slate_uniffi.SlateUniffiMethods.GraphTableDefaultSort();
            var plain = new uniffi.slate_uniffi.GraphVisibilityQuery(
                new uniffi.slate_uniffi.GraphFilter(filters.IncludeAttachments, filters.IncludeGhosts, filters.OrphansOnly),
                string.Empty, null);
            allRows = session.GraphTableRows(plain, sort).Rows.Length;
            uniffi.slate_uniffi.GraphTableRows noGhosts = session.GraphTableRows(
                plain with { Filter = plain.Filter with { IncludeGhosts = false } }, sort);
            noGhostRows = noGhosts.Rows.Length;
            Assert.True(noGhostRows < allRows, "the fixture's ghost must fall away when Unresolved is off");
            noGhostCount = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphFilterCount(
                (uint)noGhosts.Rows.Length, (uint)noGhosts.Total));
        }
        uniffi.slate_uniffi.GraphGroupStyle style = uniffi.slate_uniffi.SlateUniffiMethods.GraphConfigNextGroupStyle(0);
        string colourTitle = uniffi.slate_uniffi.SlateUniffiMethods.GraphColorTokens().Single(token => token.Token == style.ColorToken).Title;
        string ringTitle = uniffi.slate_uniffi.SlateUniffiMethods.GraphRingStyles().Single(ring => ring.Style == style.RingStyle).Title;
        uniffi.slate_uniffi.GraphConfig ghostsOff = defaults with { Filters = filters with { IncludeGhosts = false } };
        uniffi.slate_uniffi.GraphConfig withGroup = ghostsOff with
        {
            Groups = [new uniffi.slate_uniffi.GraphGroup("note", style.ColorToken, style.RingStyle)],
        };
        string ExpectedFile(uniffi.slate_uniffi.GraphConfig config) =>
            uniffi.slate_uniffi.SlateUniffiMethods.GraphConfigEncode(config, null);
        string ReadFile() => GateFile.TryReadText(configPath) ?? string.Empty;
        void ExpectFile(uniffi.slate_uniffi.GraphConfig config, string what)
        {
            // A paced read. This wait used to spin on File.ReadAllText, and a
            // read open at the instant of the app's rename refuses the save:
            // that is how the gate lost a graph.json write (#1865, #1788).
            string expected = ExpectedFile(config);
            if (GateFile.PollText(configPath, text => text == expected, TimeSpan.FromSeconds(10)) is null)
            {
                PreserveEvidence(nameof(GraphInspector_FiltersGroupsAndForces_AreClean), logDirectory);
                Assert.Fail($"the config file never carried {what}; it reads:\n{ReadFile()}\nexpected:\n{expected}");
            }
        }

        Process? process = null;
        GateJourney.Run(nameof(GraphInspector_FiltersGroupsAndForces_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-graph-inspector-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");
            if (!HasInteractiveDesktop(process, "Graph inspector"))
            {
                return;
            }
            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();
            WaitForVaultOpen(window);
            RunPaletteCommand(window, automation, "Open Graph");
            AutomationElement grid = WaitForElement(window, "GraphTableGrid", TimeSpan.FromSeconds(20));
            Assert.True(
                SpinWait.SpinUntil(
                    () => FocusIsInside(automation, "GraphTableGrid")
                        && automation.FocusedElement().Properties.ClassName.ValueOrDefault == "DataGridCell",
                    TimeSpan.FromSeconds(10)),
                $"the open did not land focus on a realised row cell; focus is {DescribeFocusedElement(automation)}");
            Assert.True(
                SpinWait.SpinUntil(() => RowCount(grid) == allRows, TimeSpan.FromSeconds(10)),
                $"the grid never showed the default filter's {allRows} rows; it reads {RowCount(grid)}");

            // Term I2: the header's toggle — T29/T30 — by its Toggle pattern;
            // the pane's Group (T37) takes the keys (the pane boundary).
            AutomationElement toggle = WaitForElement(window, "GraphInspectorToggle", TimeSpan.FromSeconds(10));
            Assert.Equal("Toggle graph inspector", toggle.Properties.Name.Value);
            Assert.Equal("Show the graph inspector — filters, colour groups, display, and forces.", toggle.Properties.HelpText.Value);
            AutomationElement? PaneOrNull() =>
                window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphInspector"));
            bool PaneShown() => PaneOrNull() is { } pane && !pane.Properties.IsOffscreen.ValueOrDefault;
            toggle.Patterns.Toggle.Pattern.Toggle();
            Assert.True(SpinWait.SpinUntil(PaneShown, TimeSpan.FromSeconds(10)), "the toggle did not show the inspector pane");
            AutomationElement inspector = PaneOrNull()!;
            Assert.Equal("Graph inspector", inspector.Properties.Name.Value);
            AutomationElement nameField = WaitForElement(window, "GraphInspectorNameQuery", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphInspector"), TimeSpan.FromSeconds(10)),
                $"the show did not move the keys into the pane; focus is {DescribeFocusedElement(automation)}; the name field is enabled={nameField.Properties.IsEnabled.ValueOrDefault} offscreen={nameField.Properties.IsOffscreen.ValueOrDefault} focusable={nameField.Properties.IsKeyboardFocusable.ValueOrDefault}");
            foreach ((string id, string name) in new[]
            {
                ("GraphInspectorFilters", "Filters"),
                ("GraphInspectorGroups", "Groups"),
                ("GraphInspectorDisplay", "Display"),
                ("GraphInspectorForces", "Forces"),
            })
            {
                Assert.Equal(name, WaitForElement(window, id, TimeSpan.FromSeconds(10)).Properties.Name.Value);
            }

            // Rule X: Unresolved off — the rows fall by the ghost count, the
            // count region reads core's render, the file carries the flag.
            AutomationElement ghosts = WaitForElement(window, "GraphInspectorGhosts", TimeSpan.FromSeconds(10));
            Assert.Equal("Unresolved", ghosts.Properties.Name.Value);
            Assert.Equal(ToggleState.On, ghosts.Patterns.Toggle.Pattern.ToggleState.Value);
            ghosts.Patterns.Toggle.Pattern.Toggle();
            Assert.True(
                SpinWait.SpinUntil(() => RowCount(grid) == noGhostRows, TimeSpan.FromSeconds(10)),
                $"Unresolved off did not narrow the grid to {noGhostRows} rows; it reads {RowCount(grid)}");
            // The count is SPOKEN by the flags' pair (rule Q's FilterCount; the
            // facts pin it) — the header's count region is the NEEDLE's (C-5)
            // and stays collapsed with no needle typed, so the journey pins
            // the rows and the file, not the region (TGE-7's deviation from
            // E-13's wording).
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphFilterSummary")) is not { } filterSummaryElement
                        || filterSummaryElement.Properties.IsOffscreen.ValueOrDefault,
                    TimeSpan.FromSeconds(5)),
                "the needle's count region showed for a flag change with no needle");
            _ = noGhostCount;
            ExpectFile(ghostsOff, "includeGhosts: false");

            // Rule Y: Add Group — core's next style, the keys in the query field;
            // the query typed; the file carries the group; Remove group 1.
            AutomationElement add = WaitForElement(window, "GraphInspectorAddGroup", TimeSpan.FromSeconds(10));
            Assert.Equal("Add Group", add.Properties.Name.Value);
            add.Patterns.Invoke.Pattern.Invoke();
            AutomationElement query = WaitForElement(window, "GraphInspectorGroupQuery:1", TimeSpan.FromSeconds(10));
            Assert.Equal("Group 1 query", query.Properties.Name.Value);
            AutomationElement colour = WaitForElement(window, "GraphInspectorGroupColour:1", TimeSpan.FromSeconds(10));
            AutomationElement ring = WaitForElement(window, "GraphInspectorGroupRing:1", TimeSpan.FromSeconds(10));
            Assert.Equal("Group 1 colour", colour.Properties.Name.Value);
            Assert.Equal("Group 1 ring style", ring.Properties.Name.Value);
            static string PickerReads(AutomationElement picker)
            {
                FlaUI.Core.AutomationElements.ComboBox combo = picker.AsComboBox();
                return combo.SelectedItem?.Text ?? combo.Value ?? string.Empty;
            }
            Assert.True(
                SpinWait.SpinUntil(() => PickerReads(colour) == colourTitle, TimeSpan.FromSeconds(10)),
                $"the colour picker reads '{PickerReads(colour)}', not core's '{colourTitle}'");
            Assert.True(
                SpinWait.SpinUntil(() => PickerReads(ring) == ringTitle, TimeSpan.FromSeconds(10)),
                $"the ring picker reads '{PickerReads(ring)}', not core's '{ringTitle}'");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphInspectorGroupQuery:1"), TimeSpan.FromSeconds(10)),
                $"Add Group did not put the keys in the new row's query field; focus is {DescribeFocusedElement(automation)}");
            Keyboard.Type("note");
            Assert.True(
                SpinWait.SpinUntil(() => query.Patterns.Value.Pattern.Value.ValueOrDefault == "note", TimeSpan.FromSeconds(10)),
                $"the query field reads '{query.Patterns.Value.Pattern.Value.ValueOrDefault}', not 'note'");
            ExpectFile(withGroup, "the group");
            AutomationElement remove = WaitForElement(window, "GraphInspectorRemoveGroup:1", TimeSpan.FromSeconds(10));
            Assert.Equal("Remove group 1", remove.Properties.Name.Value);
            remove.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphInspectorGroupQuery:1")) is null,
                    TimeSpan.FromSeconds(10)),
                "Remove group 1 did not remove the row");
            AutomationElement empty = WaitForElement(window, "GraphInspectorNoGroups", TimeSpan.FromSeconds(10));
            Assert.Equal("No groups. Add one to colour matching nodes.", empty.Properties.Name.Value);
            Assert.False(empty.Properties.IsOffscreen.ValueOrDefault, "the empty text did not return");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphInspectorAddGroup"), TimeSpan.FromSeconds(10)),
                $"the last remove did not put the keys on Add Group; focus is {DescribeFocusedElement(automation)}");
            ExpectFile(ghostsOff, "the group's removal");

            // Term I2's hide: the pane hidden, the keys on the grid's row
            // (rule F's request; IGW-4).
            toggle.Patterns.Toggle.Pattern.Toggle();
            Assert.True(SpinWait.SpinUntil(() => !PaneShown(), TimeSpan.FromSeconds(10)), "the toggle did not hide the pane");
            Assert.True(
                SpinWait.SpinUntil(
                    () => FocusIsInside(automation, "GraphTableGrid")
                        && automation.FocusedElement().Properties.ClassName.ValueOrDefault == "DataGridCell",
                    TimeSpan.FromSeconds(10)),
                $"the hide did not return the keys to the grid's row; focus is {DescribeFocusedElement(automation)}");

            // Rule M: Shift+Tab to the switcher, Right to Diagram. An ARROW's
            // switch leaves the keys on the switcher (W7-7 PR 4, the owner's
            // OD-11(d), contract 40 R-5 (c)); Tab takes them on to the
            // renderer once the build lands.
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphMode.table"), TimeSpan.FromSeconds(10)),
                $"Shift+Tab from the grid did not reach the switcher; focus is {DescribeFocusedElement(automation)}");
            AutomationElement diagramChoice = WaitForElement(window, "GraphMode.diagram", TimeSpan.FromSeconds(10));
            ChooseRadio(diagramChoice, VirtualKeyShort.RIGHT);
            Assert.True(
                SpinWait.SpinUntil(() => diagramChoice.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault, TimeSpan.FromSeconds(10)),
                "Right on the switcher did not choose the Diagram item");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphMode.diagram"), TimeSpan.FromSeconds(10)),
                $"the arrow's switch moved the keys off the switcher; focus is {DescribeFocusedElement(automation)}");
            AutomationElement diagram = WaitForElement(window, "GraphDiagram", TimeSpan.FromSeconds(20));
            Assert.True(
                SpinWait.SpinUntil(
                    () => diagram.FindAllChildren(automation.ConditionFactory.ByControlType(ControlType.Button)).Length > 0,
                    TimeSpan.FromSeconds(20)),
                "the diagram never exposed its node peers");
            ReassertForegroundForAChord(window);
            PressKey(VirtualKeyShort.TAB);
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphDiagram"), TimeSpan.FromSeconds(10)),
                $"Tab from the switcher did not reach the renderer; focus is {DescribeFocusedElement(automation)}");

            // Term I2's show with the leaf still the inspector; Rule K: the
            // Repel slider by Right — one SmallChange — its RangeValue moved,
            // the file carrying the new repel after the save window.
            toggle.Patterns.Toggle.Pattern.Toggle();
            Assert.True(SpinWait.SpinUntil(PaneShown, TimeSpan.FromSeconds(10)), "the toggle did not show the pane again");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphInspector"), TimeSpan.FromSeconds(10)),
                $"the show did not move the keys into the pane; focus is {DescribeFocusedElement(automation)}");
            AutomationElement repel = WaitForElement(window, "GraphInspectorRepel", TimeSpan.FromSeconds(10));
            Assert.Equal("Repel", repel.Properties.Name.Value);
            Assert.Equal("How strongly nodes push each other apart.", repel.Properties.HelpText.Value);
            repel.Focus();
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphInspectorRepel"), TimeSpan.FromSeconds(10)),
                $"the Repel slider did not take the keys; focus is {DescribeFocusedElement(automation)}");
            double repelBefore = repel.Patterns.RangeValue.Pattern.Value.Value;
            Assert.Equal(defaults.Forces.Repel, repelBefore, 9);
            double repelStep = repel.Patterns.RangeValue.Pattern.SmallChange.Value;
            Assert.Equal(0.01, repelStep, 9);
            PressKey(VirtualKeyShort.RIGHT);
            Assert.True(
                SpinWait.SpinUntil(() => Math.Abs(repel.Patterns.RangeValue.Pattern.Value.Value - (repelBefore + repelStep)) < 1e-6, TimeSpan.FromSeconds(10)),
                $"Right did not step the Repel slider by its SmallChange; it reads {repel.Patterns.RangeValue.Pattern.Value.Value}");
            double repelAfter = repel.Patterns.RangeValue.Pattern.Value.Value;
            // The switch to Diagram persisted the mode (rule M, Term M1) — the
            // file's oracle carries it beside the new repel.
            ExpectFile(
                ghostsOff with { Mode = uniffi.slate_uniffi.GraphSurfaceMode.Diagram, Forces = defaults.Forces with { Repel = repelAfter } },
                "the new repel");

            // The hide again: the keys on the renderer; Ctrl+Alt+Shift+I —
            // the readback's filter clause reflects the flags, with the zoom
            // clause the container's Value carries.
            toggle.Patterns.Toggle.Pattern.Toggle();
            Assert.True(SpinWait.SpinUntil(() => !PaneShown(), TimeSpan.FromSeconds(10)), "the toggle did not hide the pane again");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphDiagram"), TimeSpan.FromSeconds(10)),
                $"the hide did not return the keys to the renderer; focus is {DescribeFocusedElement(automation)}");
            ReassertForegroundForAChord(window);
            string zoomValue = diagram.Patterns.Value.Pattern.Value.ValueOrDefault ?? string.Empty;
            Assert.Matches("^Zoom [0-9]+ percent$", zoomValue);
            uint zoomPercent = uint.Parse(
                zoomValue["Zoom ".Length..^" percent".Length], System.Globalization.CultureInfo.InvariantCulture);
            // (orphansOnly, includeAttachments, includeGhosts) — the D journey's order.
            var filterProse = new uniffi.slate_uniffi.GraphWhereAmIFilter.Normal(false, false, false);
            string expectedReadback = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphWhereAmI(
                new uniffi.slate_uniffi.GraphWhereAmISelection.NoSelection(), zoomPercent, filterProse, string.Empty));
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_I);
            AutomationElement readback = WaitForElement(window, "GraphWhereAmIReadback", TimeSpan.FromSeconds(10));
            Assert.Equal(expectedReadback, readback.Patterns.Value.Pattern.Value.Value);
            AssertEventuallyFocused(readback, "the panel did not take the keys from the renderer");
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphWhereAmIReadback")) is not { } readbackElement
                        || readbackElement.Properties.IsOffscreen.ValueOrDefault,
                    TimeSpan.FromSeconds(10)),
                "Escape did not close the panel");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphDiagram"), TimeSpan.FromSeconds(10)),
                $"the panel's close did not return the keys to the renderer; focus is {DescribeFocusedElement(automation)}");

            // Back to Table through the switcher's SelectionItem pattern (Term
            // N3 consumes Tab inside a non-empty diagram; the diagram journey's
            // route) BEFORE the scan: the diagram's tier-A node peers are
            // read-time rectangles that a FIT zoom can make smaller than axe's
            // 25-pixel floor (a W6-2 PR D property, scanned there in Table
            // mode for the same reason) — the inspector's scan is the pane
            // over the table, the pane shown (IGW-5: the scan is the last step).
            AutomationElement tableChoice = WaitForElement(window, "GraphMode.table", TimeSpan.FromSeconds(10));
            tableChoice.Patterns.SelectionItem.Pattern.Select();
            Assert.True(
                SpinWait.SpinUntil(() => tableChoice.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault, TimeSpan.FromSeconds(10)),
                "the Table choice's Select did not check it");
            grid = WaitForElement(window, "GraphTableGrid", TimeSpan.FromSeconds(20));
            Assert.True(
                SpinWait.SpinUntil(() => RowCount(grid) == noGhostRows, TimeSpan.FromSeconds(10)),
                $"the grid did not return with the flags' {noGhostRows} rows; it reads {RowCount(grid)}");
            toggle.Patterns.Toggle.Pattern.Toggle();
            Assert.True(SpinWait.SpinUntil(PaneShown, TimeSpan.FromSeconds(10)), "the toggle did not show the pane for the scan");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphInspector"), TimeSpan.FromSeconds(10)),
                $"the show did not move the keys into the pane; focus is {DescribeFocusedElement(automation)}");
            AssertAxeClean(process, "graph-inspector");
        }, () =>
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            process?.Dispose();
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>
    /// W6-2 PR D (#746), contract D-19 (§W-C): the diagram journey — open
    /// the graph through the palette and land on the grid (Term F6's arm);
    /// Shift+Tab to the switcher and Right to the Diagram item (the
    /// RadioButton group); wait for the GraphDiagram container and for its
    /// Button children to equal the fixture's visible node count (four notes
    /// and one ghost under the default filter); read the first peer's Name
    /// and HelpText against core's renders computed BEFORE the app opened
    /// (the PR C journey's oracle discipline, IPG-24/25); Ctrl+0 → the
    /// container's Value reads the actual-size percent (the first frame
    /// FITS, D-4, so the verb states the size); Right → the first peer
    /// reports IsSelected; Ctrl+= → the Value changed and the selected
    /// peer's rectangle changed (the canvas journey's stale-frame classic);
    /// Ctrl+Alt+0 → the Value changed again; the Menu key → the row-actions
    /// menu's items equal core's note actions plus Pin; Escape; Enter → the
    /// note opened in the graph's pane (the tab's title); back to the graph
    /// through the palette (the persisted Diagram mode builds at the seat,
    /// DD-18); Right; Ctrl+Alt+Shift+I → the readback's text equals the
    /// render of the expected event WITH the zoom clause the container's
    /// Value carries; Left to the Table item → the grid returns and the
    /// ring's node is the grid's current row; axe with the scan id
    /// `graph-diagram`. Tier B is pinned in process only (a 1,501-note vault
    /// is not a journey).
    /// </summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void GraphSurfaces_DiagramPeersTiersAndZoom_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-graph-diagram-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Diagram Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(Path.Combine(vaultRoot, "Alpha.md"), "# Alpha\n\nLinks to [[Beta]] and [[Gamma]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Beta.md"), "# Beta\n\nLinks to [[Alpha]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Gamma.md"), "# Gamma\n\nLinks to [[Alpha]] and [[Missing Note]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Solo.md"), "# Solo\n\nNo links at all.\n");

        // The expected strings are core's renders over the same vault, read
        // BEFORE the app opens it (no second session while the app runs).
        int visibleCount;
        uniffi.slate_uniffi.GraphTopologyNode first;
        string firstName;
        string firstHelp;
        string[] noteActions;
        uniffi.slate_uniffi.GraphFilterConfig defaults =
            uniffi.slate_uniffi.SlateUniffiMethods.GraphConfigDefault().Filters;
        using (uniffi.slate_uniffi.VaultSession session = uniffi.slate_uniffi.VaultSession.OpenFilesystem(vaultRoot))
        {
            using var cancel = new uniffi.slate_uniffi.CancelToken();
            session.ScanInitial(cancel);
            // The epoch's query and config are the fresh open's: the default
            // filters through the preferences' one mapper (C-10), no needle,
            // no kind overlay, the default config (rule G, Term G3).
            var query = new uniffi.slate_uniffi.GraphVisibilityQuery(
                new uniffi.slate_uniffi.GraphFilter(defaults.IncludeAttachments, defaults.IncludeGhosts, defaults.OrphansOnly),
                string.Empty, null);
            uniffi.slate_uniffi.GraphTopology topology = session.GraphTopology(
                query, uniffi.slate_uniffi.SlateUniffiMethods.GraphConfigDefault());
            // Core's default filters show ghosts: the four notes AND the one
            // unresolved target are the diagram's peers.
            visibleCount = topology.Nodes.Length;
            Assert.Equal(5, visibleCount);
            // The renderer's visible order is the topology's, so the first
            // peer is the first node, and the first arrow from no selection
            // selects it (Term N3). The fixture's first node is a NOTE —
            // stated, so Enter opens it rather than creating a ghost's file.
            first = topology.Nodes[0];
            Assert.Equal(uniffi.slate_uniffi.GraphNodeKind.Note, first.Kind);
            firstName = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphRow(
                uniffi.slate_uniffi.GraphVerbosity.Standard, DiagramRowCopyOf(first)));
            string neighbours = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphNeighborsContent(
                [.. first.Neighbors.Select(n => n.Label)]));
            // The mac's prefix (`GraphPhrase.ConnectsToPrefix`) over core's
            // neighbours render — the peer's HelpText (D-8).
            firstHelp = neighbours.Length == 0 ? string.Empty : "Connects to: " + neighbours;
            noteActions = [.. uniffi.slate_uniffi.SlateUniffiMethods.GraphRowActions(uniffi.slate_uniffi.GraphNodeKind.Note).Select(a => a.Title)];
            Assert.NotEmpty(noteActions);
        }

        Process? process = null;
        GateJourney.Run(nameof(GraphSurfaces_DiagramPeersTiersAndZoom_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-graph-diagram-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Graph diagram"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();
            WaitForVaultOpen(window);

            // Rule F, Term F6: the palette's close routes to the graph arm and
            // the landing seats the grid's row.
            RunPaletteCommand(window, automation, "Open Graph");
            AutomationElement grid = WaitForElement(window, "GraphTableGrid", TimeSpan.FromSeconds(20));
            Assert.True(
                SpinWait.SpinUntil(
                    () => FocusIsInside(automation, "GraphTableGrid")
                        && automation.FocusedElement().Properties.ClassName.ValueOrDefault == "DataGridCell",
                    TimeSpan.FromSeconds(10)),
                $"the open did not land focus on a realised row cell; focus is {DescribeFocusedElement(automation)}");

            // Rule M, Term M1: Shift+Tab to the switcher (the checked Table
            // choice), Right to the Diagram choice — the USER's switch. An
            // ARROW's switch leaves the keys on the switcher (W7-7 PR 4, the
            // owner's OD-11(d), contract 40 R-5 (c): Term M4's hand-off to the
            // renderer stays a click's, Space's and a command's), so the
            // reader Tabs on to the renderer once the build lands.
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.TAB);
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphMode.table"), TimeSpan.FromSeconds(10)),
                $"Shift+Tab from the grid did not reach the switcher; focus is {DescribeFocusedElement(automation)}");
            AutomationElement diagramChoice = WaitForElement(window, "GraphMode.diagram", TimeSpan.FromSeconds(10));
            ChooseRadio(diagramChoice, VirtualKeyShort.RIGHT);
            Assert.True(
                SpinWait.SpinUntil(() => diagramChoice.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault, TimeSpan.FromSeconds(10)),
                "Right on the switcher did not choose the Diagram item");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphMode.diagram"), TimeSpan.FromSeconds(10)),
                $"the arrow's switch moved the keys off the switcher; focus is {DescribeFocusedElement(automation)}");

            // D-8: the container, its complete peers (tier A), the stop after
            // the switcher.
            AutomationElement diagram = WaitForElement(window, "GraphDiagram", TimeSpan.FromSeconds(20));
            AutomationElement[] Peers() =>
                diagram.FindAllChildren(automation.ConditionFactory.ByControlType(ControlType.Button));
            Assert.True(
                SpinWait.SpinUntil(() => Peers().Length == visibleCount, TimeSpan.FromSeconds(20)),
                $"the diagram never exposed {visibleCount} node peers; it exposes {Peers().Length}");
            ReassertForegroundForAChord(window);
            PressKey(VirtualKeyShort.TAB);
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphDiagram"), TimeSpan.FromSeconds(10)),
                $"Tab from the switcher did not reach the renderer; focus is {DescribeFocusedElement(automation)}");
            // GraphPhrase.DiagramName, the mac's (T61).
            Assert.Equal("Graph, visual diagram", diagram.Properties.Name.Value);
            AutomationElement firstPeer = Peers()[0];
            Assert.Equal("GraphNode:" + first.StableKey, firstPeer.Properties.AutomationId.Value);
            Assert.Equal(firstName, firstPeer.Properties.Name.Value);
            Assert.Equal(firstHelp, firstPeer.Properties.HelpText.Value);
            Assert.False(firstPeer.Properties.IsKeyboardFocusable.Value, "a node peer takes no keyboard focus (DD-Q2)");

            // Rule V, Term V6: the container's Value is the zoom. The first
            // frame FITS (D-4), so Actual Size first — then the actual-size
            // percent is what the Value reads.
            string ValueOf() => diagram.Patterns.Value.Pattern.Value.ValueOrDefault ?? string.Empty;
            Assert.Matches("^Zoom [0-9]+ percent$", ValueOf());
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_0);
            Assert.True(
                SpinWait.SpinUntil(() => ValueOf() == "Zoom 100 percent", TimeSpan.FromSeconds(10)),
                $"Ctrl+0 did not read the actual-size percent; the Value is '{ValueOf()}'");

            // Rule N, Term N3: Right from no selection selects the first
            // visible node; its peer reports the selection (Term N2).
            PressKey(VirtualKeyShort.RIGHT);
            Assert.True(
                SpinWait.SpinUntil(() => firstPeer.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault, TimeSpan.FromSeconds(10)),
                "Right did not select the first node's peer");

            // Rule V: Ctrl+= zooms in — the Value changed and the selected
            // peer's rectangle changed (the canvas journey's stale-frame
            // classic: a peer whose rectangle is computed at read time moves
            // with the transform).
            System.Drawing.Rectangle before = firstPeer.Properties.BoundingRectangle.Value;
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.OEM_PLUS);
            Assert.True(
                SpinWait.SpinUntil(() => ValueOf() != "Zoom 100 percent", TimeSpan.FromSeconds(10)),
                "Ctrl+= did not change the zoom");
            string zoomedIn = ValueOf();
            Assert.True(
                SpinWait.SpinUntil(() => firstPeer.Properties.BoundingRectangle.Value != before, TimeSpan.FromSeconds(10)),
                "the selected peer's rectangle did not move with the zoom");
            // Ctrl+Alt+0 fits the graph — the Value changed again.
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_0);
            Assert.True(
                SpinWait.SpinUntil(() => ValueOf() != zoomedIn, TimeSpan.FromSeconds(10)),
                $"Ctrl+Alt+0 did not change the zoom from '{zoomedIn}'");

            // Rule N, Term N5: the Menu key opens the row-actions menu on the
            // selected node — core's note actions in order, then Pin (Term N7).
            PressKey(VirtualKeyShort.APPS);
            AutomationElement[] rowActions = WaitForRowActionItems(automation, process.Id);
            string[] expectedMenu = [.. noteActions, "Pin"];
            Assert.Equal(expectedMenu, rowActions.Select(item => item.Properties.Name.Value).ToArray());
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(() => FindRowActionItems(automation, process.Id).Length == 0, TimeSpan.FromSeconds(10)),
                "Escape did not close the row-actions menu");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphDiagram"), TimeSpan.FromSeconds(10)),
                $"the menu's close did not return the keys to the renderer; focus is {DescribeFocusedElement(automation)}");

            // Term N5's POINTER request (IPH-1-1, IPH-1-3): a right-click on
            // the SECOND peer's rectangle opens the row-actions menu for the
            // HIT node, not the selection — Pin through that menu marks the
            // second peer's ItemStatus and no other's (GraphPhrase.PinnedStatus).
            AutomationElement secondPeer = Peers()[1];
            System.Drawing.Rectangle secondRect = secondPeer.Properties.BoundingRectangle.Value;
            Mouse.RightClick(new System.Drawing.Point(secondRect.X + (secondRect.Width / 2), secondRect.Y + (secondRect.Height / 2)));
            rowActions = WaitForRowActionItems(automation, process.Id);
            Assert.Equal(expectedMenu, rowActions.Select(item => item.Properties.Name.Value).ToArray());
            rowActions[^1].Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                SpinWait.SpinUntil(() => secondPeer.Properties.ItemStatus.ValueOrDefault == "pinned", TimeSpan.FromSeconds(10)),
                $"Pin through the pointer's menu did not pin the hit node; its status reads '{secondPeer.Properties.ItemStatus.ValueOrDefault}'");
            Assert.Equal(string.Empty, firstPeer.Properties.ItemStatus.ValueOrDefault ?? string.Empty);
            Assert.True(
                SpinWait.SpinUntil(() => FindRowActionItems(automation, process.Id).Length == 0, TimeSpan.FromSeconds(10)),
                "the row-actions menu did not close after Pin");
            Assert.True(
                SpinWait.SpinUntil(() => firstPeer.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault, TimeSpan.FromSeconds(10)),
                "the right-click moved the selection off the first node");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphDiagram"), TimeSpan.FromSeconds(10)),
                $"the pointer menu's close did not return the keys to the renderer; focus is {DescribeFocusedElement(automation)}");

            // Rule N, Term N6 (A-9's route): Enter opens the selected note in
            // the graph's own pane.
            ReassertForegroundForAChord(window);
            PressKey(VirtualKeyShort.ENTER);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphDiagram")) is null,
                    TimeSpan.FromSeconds(10)),
                "Enter on the selected node did not replace the graph tab with the note");
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.Properties.Name.Value.Contains(first.Label, StringComparison.Ordinal)
                        || window.FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.TabItem))
                            .Any(tab => tab.Name.StartsWith(first.Label, StringComparison.Ordinal)),
                    TimeSpan.FromSeconds(10)),
                $"the {first.Label} note never opened");

            // Back to the graph through the palette: the persisted Diagram
            // mode builds at the seat and speaks no mode line (DD-18); the
            // landing hands the keys to the renderer.
            RunPaletteCommand(window, automation, "Open Graph");
            diagram = WaitForElement(window, "GraphDiagram", TimeSpan.FromSeconds(20));
            Assert.True(
                SpinWait.SpinUntil(() => Peers().Length == visibleCount, TimeSpan.FromSeconds(20)),
                $"the reopened diagram never exposed {visibleCount} node peers; it exposes {Peers().Length}");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphDiagram"), TimeSpan.FromSeconds(10)),
                $"the reopened graph did not land the keys on the renderer; focus is {DescribeFocusedElement(automation)}");
            firstPeer = Peers()[0];
            // Term N1: the selection is DERIVED from the shared key the one
            // document keeps — the first node, selected before the note's
            // detour, reports selected again on the reopen with no key
            // pressed (a Right here would STEP away from it).
            Assert.True(
                SpinWait.SpinUntil(() => firstPeer.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault, TimeSpan.FromSeconds(10)),
                "the shared key did not survive the reopen: the first node's peer is not selected");
            ReassertForegroundForAChord(window);

            // D-11 (C-8's verb on the diagram): Ctrl+Alt+Shift+I opens the
            // panel with the readback — core's render of the selected node,
            // the default filter prose and the ZOOM clause the container's
            // Value carries at the moment of the verb (the table's readback
            // has none, CD-24).
            string zoomValue = ValueOf();
            Assert.Matches("^Zoom [0-9]+ percent$", zoomValue);
            uint zoomPercent = uint.Parse(
                zoomValue["Zoom ".Length..^" percent".Length], System.Globalization.CultureInfo.InvariantCulture);
            var filterProse = new uniffi.slate_uniffi.GraphWhereAmIFilter.Normal(
                defaults.OrphansOnly, defaults.IncludeAttachments, defaults.IncludeGhosts);
            var selection = new uniffi.slate_uniffi.GraphWhereAmISelection.Node(DiagramRowCopyOf(first), first.Component);
            string expectedReadback = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphWhereAmI(
                selection, zoomPercent, filterProse, string.Empty));
            string withoutZoom = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphWhereAmI(
                selection, null, filterProse, string.Empty));
            Assert.NotEqual(withoutZoom, expectedReadback);
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_I);
            AutomationElement readback = WaitForElement(window, "GraphWhereAmIReadback", TimeSpan.FromSeconds(10));
            Assert.Equal("Where am I?", readback.Properties.Name.Value);
            Assert.Equal(expectedReadback, readback.Patterns.Value.Pattern.Value.Value);
            AssertEventuallyFocused(readback, "the panel did not take the keys from the renderer");
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphWhereAmIReadback")) is not { } readbackElement
                        || readbackElement.Properties.IsOffscreen.ValueOrDefault,
                    TimeSpan.FromSeconds(10)),
                "Escape did not close the panel");
            Assert.True(
                SpinWait.SpinUntil(() => FocusIsInside(automation, "GraphDiagram"), TimeSpan.FromSeconds(10)),
                $"the panel's close did not return the keys to the renderer; focus is {DescribeFocusedElement(automation)}");

            // Rule M and rule F's table arm. Term N3 consumes Tab and
            // Shift+Tab inside a non-empty diagram (P2-3's normative Tab, the
            // mac's keyDown 48): the reader leaves by the shell's chords, the
            // palette, or — a screen reader's object navigation — the
            // switcher's SelectionItem pattern. Table chosen through the
            // pattern with the keys on the renderer is a USER switch: the
            // grid returns and the ring's node is the grid's current row
            // (the shared key, Term N1).
            AutomationElement tableChoice = WaitForElement(window, "GraphMode.table", TimeSpan.FromSeconds(10));
            tableChoice.Patterns.SelectionItem.Pattern.Select();
            Assert.True(
                SpinWait.SpinUntil(() => tableChoice.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault, TimeSpan.FromSeconds(10)),
                "the Table choice's Select did not check it");
            grid = WaitForElement(window, "GraphTableGrid", TimeSpan.FromSeconds(20));
            Assert.True(
                SpinWait.SpinUntil(
                    () => FocusIsInside(automation, "GraphTableGrid")
                        && automation.FocusedElement().Properties.ClassName.ValueOrDefault == "DataGridCell",
                    TimeSpan.FromSeconds(10)),
                $"the switch back did not seat the reader on a grid row; focus is {DescribeFocusedElement(automation)}");
            AutomationElement currentRow = automation.FocusedElement().Parent;
            Assert.StartsWith(first.Label, currentRow.Properties.Name.Value, StringComparison.Ordinal);

            AssertAxeClean(process, "graph-diagram");
        }, () =>
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            process?.Dispose();
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>The diagram's row copy over a topology entry —
    /// <c>GraphDocumentViewModel.RowCopyOf</c>'s mapping (rule T, T2),
    /// restated for the oracle: the label, the kind, the degrees, the
    /// in-degree as the ghost's references, never pinned.</summary>
    private static uniffi.slate_uniffi.GraphRowCopy DiagramRowCopyOf(uniffi.slate_uniffi.GraphTopologyNode entry) =>
        new(entry.Label, entry.Kind, entry.InLinks, entry.OutLinks, entry.InLinks, false);

    /// <summary>Choose a RadioButton of the switcher with an arrow from its
    /// focused sibling: WPF's directional navigation moves the keys to the
    /// choice; the choice checks on the arrow or, failing that within a
    /// beat, on Space (the group's two keyboard idioms).</summary>
    private static void ChooseRadio(AutomationElement choice, VirtualKeyShort arrow)
    {
        PressKey(arrow);
        if (!SpinWait.SpinUntil(() => choice.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault, TimeSpan.FromSeconds(2)))
        {
            PressKey(VirtualKeyShort.SPACE);
        }
        Assert.True(
            SpinWait.SpinUntil(() => choice.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault, TimeSpan.FromSeconds(10)),
            $"the arrow did not choose {choice.Properties.AutomationId.ValueOrDefault}");
    }

    /// <summary>Whether the focused element is the named element or inside it.</summary>
    private static bool FocusIsInside(UIA3Automation automation, string automationId)
    {
        try
        {
            AutomationElement? focused = automation.FocusedElement();
            for (AutomationElement? node = focused; node is not null; node = node.Parent)
            {
                if (node.Properties.AutomationId.ValueOrDefault == automationId)
                {
                    return true;
                }
                if (node.Properties.ControlType.ValueOrDefault == ControlType.Window)
                {
                    return false;
                }
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
        return false;
    }

    private static int RowCount(AutomationElement grid)
    {
        try
        {
            return grid.Patterns.Grid.Pattern.RowCount.Value;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return -1;
        }
    }

    /// <summary>The Graph menu's Verbosity item for a core tag, through UIA's
    /// ExpandCollapse on the menus and Toggle on the check item (C-9's
    /// CheckMenuItem peer).</summary>
    private static void SelectGraphVerbosity(Window window, UIA3Automation automation, string tag)
    {
        AutomationElement menu = WaitForAppMenu(window, "GraphMenu", TimeSpan.FromSeconds(10));
        menu.Patterns.ExpandCollapse.Pattern.Expand();
        AutomationElement submenu = WaitForElement(window, "GraphVerbosityMenu", TimeSpan.FromSeconds(10));
        submenu.Patterns.ExpandCollapse.Pattern.Expand();
        AutomationElement item = WaitForElement(window, "GraphVerbosity." + tag, TimeSpan.FromSeconds(10));
        if (item.Patterns.Toggle.IsSupported)
        {
            item.Patterns.Toggle.Pattern.Toggle();
        }
        else
        {
            item.Patterns.Invoke.Pattern.Invoke();
        }
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(500));
        if (window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphVerbosity." + tag)) is { } stillOpen
            && !stillOpen.Properties.IsOffscreen.ValueOrDefault)
        {
            PressKey(VirtualKeyShort.ESCAPE);
            PressKey(VirtualKeyShort.ESCAPE);
        }
    }

    /// <summary>
    /// W6-2 PR B, slice B1 (#746), contract B-18 (§W-C): the Connections leaf
    /// journey — open a note through the graph table (PR A's proven route),
    /// Show Connections through the palette, assert the heading, the tree
    /// (ControlType Tree, Selection), the four patterns on a top-level AND a
    /// nested row, the summary region's exact text for the fixture's root,
    /// both group headers with their counts, the first row's Name (core's
    /// row copy) and ItemStatus, the depth control's Name, hint and value
    /// before and after a change to 2 with the summary's changed text, a
    /// ghost row's Name and Create note landing the file, directional focus
    /// LEFT from the tree landing in the editor, and axe over the leaf. The
    /// name is kept for B2's continuation (re-root and Back).
    /// </summary>
    [Fact]
    [Trait("gate", "W-C")]
    public void GraphConnections_LeafWalkDepthAndReRoot_AreClean()
    {
        string testRoot = Path.Combine(
            Path.GetTempPath(), $"slate-graph-connections-{Guid.NewGuid():N}");
        string vaultRoot = Path.Combine(testRoot, "Connections Vault");
        string logDirectory = Path.Combine(testRoot, "logs");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(Path.Combine(vaultRoot, "Alpha.md"), "# Alpha\n\nLinks to [[Beta]] and [[Gamma]] and [[Missing Note]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Beta.md"), "# Beta\n\nLinks to [[Alpha]] and [[Delta]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Gamma.md"), "# Gamma\n\nLinks to [[Alpha]].\n");
        File.WriteAllText(Path.Combine(vaultRoot, "Delta.md"), "# Delta\n\nLinks to [[Beta]].\n");

        // The expected labels are core's renders over the same vault, read
        // BEFORE the app opens it (no second session while the app runs).
        string summaryAtOne;
        string summaryAtTwo;
        string incomingHeader;
        string outgoingHeader;
        string firstOutgoingName;
        string firstOutgoingStatus;
        string ghostName;
        string ghostPath;
        string showConnectionsTitle;
        using (uniffi.slate_uniffi.VaultSession session = uniffi.slate_uniffi.VaultSession.OpenFilesystem(vaultRoot))
        {
            using var cancel = new uniffi.slate_uniffi.CancelToken();
            session.ScanInitial(cancel);
            uniffi.slate_uniffi.GraphFilter filter = uniffi.slate_uniffi.SlateUniffiMethods.GraphConnectionsFilter();
            uniffi.slate_uniffi.GraphConnectionsTree one = session.GraphConnectionsTree("Alpha.md", 1, filter);
            uniffi.slate_uniffi.GraphConnectionsTree two = session.GraphConnectionsTree("Alpha.md", 2, filter);
            summaryAtOne = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphNeighborhoodSummary(one.SummaryCounts));
            summaryAtTwo = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphNeighborhoodSummary(two.SummaryCounts));
            // The mac's group headers and badges, byte for byte (B-16): the
            // journey carries the LITERALS, the shell's ConnectionsPhrase is
            // internal and the §W-C witness must not read the tree it tests.
            incomingHeader = ConnectionsGroupHeader("Linked from", one.Incoming.Count(r => r.Level == 1));
            outgoingHeader = ConnectionsGroupHeader("Links to", one.Outgoing.Count(r => r.Level == 1));
            uniffi.slate_uniffi.GraphConnectionRow first = one.Outgoing.First(r => r.Level == 1);
            firstOutgoingName = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphRow(
                uniffi.slate_uniffi.GraphVerbosity.Standard, ConnectionsRowCopy(first)));
            firstOutgoingStatus = ConnectionsBadge(first);
            uniffi.slate_uniffi.GraphConnectionRow ghost = one.Outgoing.First(r => r.Kind == uniffi.slate_uniffi.GraphNodeKind.Ghost);
            ghostName = RenderGraph(new uniffi.slate_uniffi.GraphA11yEvent.GraphRow(
                uniffi.slate_uniffi.GraphVerbosity.Standard, ConnectionsRowCopy(ghost)));
            ghostPath = uniffi.slate_uniffi.SlateUniffiMethods.GraphGhostNotePath(ghost.TargetRaw);
            // W6-2 PR B2 (B2-3, B2-5): the row action's title is core's, from
            // the Note vector — the journey carries the literal it reads.
            showConnectionsTitle = uniffi.slate_uniffi.SlateUniffiMethods.GraphRowActions(uniffi.slate_uniffi.GraphNodeKind.Note)
                .Single(spec => spec.Action == uniffi.slate_uniffi.GraphRowAction.ShowConnections).Title;
        }

        Process? process = null;
        GateJourney.Run(nameof(GraphConnections_LeafWalkDepthAndReRoot_AreClean), logDirectory, () =>
        {
            var startInfo = new ProcessStartInfo(SlateWindowsExe())
            {
                UseShellExecute = false,
            };
            ShellLaunch.ApplyDeviceState(startInfo);
            startInfo.ArgumentList.Add(vaultRoot);
            startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] =
                $"slate-graph-connections-{Guid.NewGuid():N}";
            startInfo.Environment["SLATE_LOG_DIR"] = logDirectory;
            process = Process.Start(startInfo)
                ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");

            if (!HasInteractiveDesktop(process, "Graph connections"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = WaitForMainWindow(
                process,
                automation,
                Path.Combine(logDirectory, "slate-windows.log"),
                TimeSpan.FromSeconds(30));
            window.SetForeground();
            window.Focus();
            // The palette refuses while the vault is still opening (P14): the
            // files tree is the open vault's witness (TGB2-8).
            WaitForVaultOpen(window);

            // Alpha in view, through the graph table (PR A's route): Open
            // Graph, Enter on Alpha.
            RunPaletteCommand(window, automation, "Open Graph");
            AutomationElement grid = WaitForElement(window, "GraphTableGrid", TimeSpan.FromSeconds(20));

            // W6-2 PR B2 (IPC-1): with the graph tab in view the leaf has no
            // note — Show Connections lands the right-pane boundary on Term
            // 9's no-row anchor, which UIA must see: the focused element
            // carries the leaf's identity and the state's own text as its
            // Name (a plain Border projected nothing, and a reader heard the
            // window).
            RunPaletteCommand(window, automation, "Show Connections");
            AutomationElement stateText = WaitForElement(window, "ConnectionsStateText", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(
                    () => automation.FocusedElement() is { } focused
                        && focused.Properties.AutomationId.ValueOrDefault == "ConnectionsLeaf",
                    TimeSpan.FromSeconds(10)),
                $"the boundary did not land on the no-row anchor as UIA sees it; focus is {DescribeFocusedElement(automation)}");
            AutomationElement anchor = automation.FocusedElement();
            Assert.Equal(stateText.Properties.Name.Value, anchor.Properties.Name.Value);
            Assert.False(string.IsNullOrWhiteSpace(anchor.Properties.Name.Value), "the anchor carries no name");
            Assert.Equal(ControlType.Group, anchor.Properties.ControlType.Value);
            // Back to the table for Alpha.
            ReassertForegroundForAChord(window);
            grid = WaitForElement(window, "GraphTableGrid", TimeSpan.FromSeconds(10));
            AutomationElement alphaCell = WaitForCellStartingWith(grid, "Note: Alpha");
            ReassertForegroundForAChord(window);
            alphaCell.Focus();
            AssertEventuallyFocused(alphaCell, "the Alpha cell never took focus");
            PressKey(VirtualKeyShort.ENTER);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("GraphTableGrid")) is null,
                    TimeSpan.FromSeconds(10)),
                "Enter on Alpha did not open the note");

            // Show Connections (B-14): the leaf, its heading and its tree.
            RunPaletteCommand(window, automation, "Show Connections");
            AutomationElement heading = WaitForElement(window, "ConnectionsHeading", TimeSpan.FromSeconds(20));
            Assert.Equal("Alpha.md", heading.Properties.Name.Value);
            AutomationElement tree = WaitForElement(window, "ConnectionsTree", TimeSpan.FromSeconds(20));
            Assert.Equal(ControlType.Tree, tree.Properties.ControlType.Value);
            Assert.True(tree.Patterns.Selection.IsSupported, "the leaf's tree must expose Selection");

            // The summary region: core's render, exact (B-18).
            AutomationElement summary = WaitForElement(window, "ConnectionsSummary", TimeSpan.FromSeconds(10));
            Assert.Equal(summaryAtOne, summary.Properties.Name.Value);

            // Both group headers with their counts.
            AutomationElement[] groups = tree.FindAllChildren(automation.ConditionFactory.ByControlType(ControlType.TreeItem));
            Assert.Equal(2, groups.Length);
            Assert.Equal(incomingHeader, groups[0].Properties.Name.Value);
            Assert.Equal(outgoingHeader, groups[1].Properties.Name.Value);

            // A top-level row: the four patterns, core's copy, the badge.
            AutomationElement[] outgoing = groups[1].FindAllChildren(automation.ConditionFactory.ByControlType(ControlType.TreeItem));
            Assert.NotEmpty(outgoing);
            AutomationElement firstRow = outgoing[0];
            Assert.Equal(firstOutgoingName, firstRow.Properties.Name.Value);
            Assert.Equal(firstOutgoingStatus, firstRow.Properties.ItemStatus.ValueOrDefault ?? string.Empty);
            AssertTheFourTreePatterns(firstRow, "the first outgoing row");

            // The depth control (T17): Name, hint, value "Links" → "2 links
            // away"; the summary changes; a NESTED row appears.
            AutomationElement depth = WaitForElement(window, "ConnectionsDepth", TimeSpan.FromSeconds(10));
            Assert.Equal("Local graph depth", depth.Properties.Name.Value);
            Assert.Equal("How many links away from this note to include.", depth.Properties.HelpText.Value);
            Assert.Equal("Links", depth.AsComboBox().SelectedItem?.Text);
            // CB-19 (#1783, #1836): the depth's list open, by the real chord. The scan
            // reaches the open list's own window, every row there says its place, and
            // Escape closes the list with the keys left on the control.
            ReassertForegroundForAChord(window);
            depth.Focus();
            AssertEventuallyFocused(depth, "the depth control took no keys.");
            PressChord(VirtualKeyShort.ALT, VirtualKeyShort.DOWN);
            Retry.WhileFalse(
                () => depth.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Expanded,
                TimeSpan.FromSeconds(5));
            Assert.Equal(ExpandCollapseState.Expanded, depth.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value);
            AssertAxeClean(process, "connections-depth-list-open");
            AssertTheListIsStillOpen(window, depth, "connections-depth-list-open");
            AssertOpenListRowsSayTheirPlace(window, depth);
            PressKey(VirtualKeyShort.ESCAPE);
            Retry.WhileFalse(
                () => depth.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Collapsed,
                TimeSpan.FromSeconds(5));
            Assert.Equal(ExpandCollapseState.Collapsed, depth.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value);
            AssertEventuallyFocused(depth, "closing the depth's list took the keys from it.");
            depth.AsComboBox().Select("2 links away");
            Assert.True(
                SpinWait.SpinUntil(() => summary.Properties.Name.Value == summaryAtTwo, TimeSpan.FromSeconds(10)),
                $"the summary did not follow the depth change; reads '{summary.Properties.Name.Value}'");
            Assert.Equal("2 links away", depth.AsComboBox().SelectedItem?.Text);
            // The depth change REBUILT the rows (B-6: a same-root refresh
            // prunes and rebuilds): the group elements are new.
            // The containers regenerate on the next layout pass, so the row
            // is the one WITH nested items — the depth-1 container it
            // replaced has none.
            AutomationElement betaRow = WaitForTreeItemStartingWith(tree, automation, "Beta", requireItems: true);
            betaRow.Patterns.ExpandCollapse.Pattern.Expand();
            groups = tree.FindAllChildren(automation.ConditionFactory.ByControlType(ControlType.TreeItem));
            Assert.Equal(2, groups.Length);
            // Beta links Delta: its nested row is realised by the panel after
            // the expand, on the next layout pass — wait for it by name.
            AutomationElement deltaRow = WaitForTreeItemStartingWith(betaRow, automation, "Delta");
            AssertTheFourTreePatterns(deltaRow, "the nested row");

            // A ghost row: core's copy; Create note lands the file and opens it.
            AutomationElement ghostRow = WaitForTreeItemStartingWith(groups[1], automation, "Missing Note");
            Assert.Equal(ghostName, ghostRow.Properties.Name.Value);
            Assert.Equal("Unresolved", ghostRow.Properties.ItemStatus.Value);
            ReassertForegroundForAChord(window);
            ghostRow.Focus();
            AssertEventuallyFocused(ghostRow, "the ghost row never took focus");
            PressKey(VirtualKeyShort.ENTER);
            string createdPath = Path.Combine(vaultRoot, ghostPath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(
                SpinWait.SpinUntil(() => File.Exists(createdPath), TimeSpan.FromSeconds(10)),
                "Create note did not land the ghost's file");
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("ConnectionsHeading"))?.Properties.Name.Value == Path.GetFileName(ghostPath),
                    TimeSpan.FromSeconds(10)),
                "the created note did not become the root");

            // The created note is the root now, and its neighbourhood is the
            // HEALED one: core re-resolves the ghost rows that named the new
            // file inside the create's own transaction (session.rs, the
            // rename path's pattern — this journey found the Windows shell
            // never runs the mac's follow-up scan), so Alpha is the one
            // incoming row and nothing is outgoing. The leaf reaches it
            // through the probe's silent load (rule C Term 6).
            AutomationElement? treeAgain = null;
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        AutomationElement? candidate = window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("ConnectionsTree"));
                        if (candidate is not null && !candidate.Properties.IsOffscreen.ValueOrDefault)
                        {
                            treeAgain = candidate;
                            return true;
                        }
                        return false;
                    },
                    TimeSpan.FromSeconds(20)),
                "the created note's tree never showed; the leaf reads: "
                + (window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("ConnectionsStateText"))?.Properties.Name.ValueOrDefault ?? "<no state text>")
                + " / heading "
                + (window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("ConnectionsHeading"))?.Properties.Name.ValueOrDefault ?? "<none>"));
            string healedIncomingHeader = ConnectionsGroupHeader("Linked from", 1);
            string healedOutgoingHeader = ConnectionsGroupHeader("Links to", 0);
            AutomationElement[] healedGroups = [];
            Assert.True(
                SpinWait.SpinUntil(
                    () =>
                    {
                        healedGroups = treeAgain!.FindAllChildren(automation.ConditionFactory.ByControlType(ControlType.TreeItem));
                        return healedGroups.Length == 2
                            && healedGroups[0].Properties.Name.ValueOrDefault == healedIncomingHeader
                            && healedGroups[1].Properties.Name.ValueOrDefault == healedOutgoingHeader;
                    },
                    TimeSpan.FromSeconds(10)),
                "the created note's groups never read the healed neighbourhood; they read: "
                + string.Join(" / ", healedGroups.Select(g => g.Properties.Name.ValueOrDefault ?? "<none>")));
            AutomationElement alphaRow = WaitForTreeItemStartingWith(healedGroups[0], automation, "Alpha");
            Assert.StartsWith("Alpha, ", alphaRow.Properties.Name.Value, StringComparison.Ordinal);

            // Directional focus LEFT from inside the tree lands in the editor
            // (Term 9's route), never through the editor-geometry fallthrough.
            ReassertForegroundForAChord(window);
            alphaRow.Focus();
            AssertEventuallyFocused(alphaRow, "the healed incoming row never took focus");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.LEFT);
            AutomationElement contentPane = WaitForElement(window, "ContentPane", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(() => automation.FocusedElement() is { } focused && IsDescendantOf(focused, contentPane), TimeSpan.FromSeconds(10)),
                $"Left from the leaf did not land in the editor; focus is {DescribeFocusedElement(automation)}");

            // Directional ENTRY (Term 9, B-13; pass 5's IPB-30): Right from
            // the editor crosses the named right-pane boundary and lands on
            // the leaf's anchor — the tree, which has rows — not on the rail.
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.RIGHT);
            Assert.True(
                SpinWait.SpinUntil(() => automation.FocusedElement() is { } focused && (focused.Equals(tree) || IsDescendantOf(focused, tree)), TimeSpan.FromSeconds(10)),
                $"Right from the editor did not land in the leaf's tree; focus is {DescribeFocusedElement(automation)}");

            // Right from INSIDE the tree is the boundary's terminal: the
            // shell posts its line and focus stays in the tree — it never
            // falls through to the editor-geometry route.
            // Focus is read in the tree once before the press (the premise),
            // and from the press on every read must see it there, for two
            // seconds: a read that sees it gone fails at once, whatever was
            // read before it, and after the press a read UI Automation
            // faulted on is no observation
            // (FocusSettleWatch.WatchAcrossAKey). The line is the witness
            // that the chord arrived:
            // with the keys in a side pane and no pane further that way, the
            // window posts its terminal line (MainWindow's
            // AnnounceNoPaneInDirection, the shell's own words), heard on the
            // desktop root as a reader hears it. A line that comes only after
            // the watch has ended starts a second watch, so focus is always
            // watched after the chord was handled.
            string edgeLine = uniffi.slate_uniffi.SlateUniffiMethods.A11yRender(
                new uniffi.slate_uniffi.A11yEvent.HostComposed(
                    "No pane in that direction.", uniffi.slate_uniffi.A11yPriority.Medium)).Text;
            var edgeHeard = new ConcurrentQueue<ReceivedNotification>();
            using (ListenOnTheDesktop(automation, edgeHeard))
            {
                int edgeMark = QuietMark(edgeHeard, process.Id);
                bool EdgeLineHeard() => HeardFrom(edgeHeard, process.Id).Skip(edgeMark).Any(line => line.DisplayString == edgeLine);
                ReassertForegroundForAChord(window);
                string? edgeMoved = FocusSettleWatch.WatchAcrossAKey(
                    () => FocusIsWithin(automation, tree),
                    () => PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.RIGHT),
                    TimeSpan.FromSeconds(2));
                string? edgeFailure = FocusSettleWatch.FailureOf(
                    edgeMoved,
                    "Right from inside the tree moved focus out of the leaf.",
                    () => $" Focus is {DescribeFocusedElement(automation)}");
                Assert.True(edgeFailure is null, edgeFailure);
                bool heardInTheWatch = EdgeLineHeard();
                Assert.True(
                    SpinWait.SpinUntil(EdgeLineHeard, TimeSpan.FromSeconds(10)),
                    $"Right from inside the tree did not post \"{edgeLine}\"; heard: "
                    + string.Join(" | ", HeardFrom(edgeHeard, process.Id).Skip(edgeMark).Select(line => line.DisplayString)));
                if (!heardInTheWatch)
                {
                    edgeMoved = FocusSettleWatch.Watch(() => FocusIsWithin(automation, tree), TimeSpan.FromSeconds(2));
                    edgeFailure = FocusSettleWatch.FailureOf(
                        edgeMoved,
                        "Right from inside the tree moved focus out of the leaf after its line was posted.",
                        () => $" Focus is {DescribeFocusedElement(automation)}");
                    Assert.True(edgeFailure is null, edgeFailure);
                }
            }

            // ---- W6-2 PR B2 (B2-9): the continuation ----------------------------
            // Show connections on the healed incoming row (the leaf's own
            // entrance, B2-3): the heading moves to that note, the tree
            // re-roots and takes focus, the summary's text changes.
            string healedSummary = summary.Properties.Name.Value;
            ReassertForegroundForAChord(window);
            alphaRow.Focus();
            AssertEventuallyFocused(alphaRow, "the healed incoming row never took focus for the menu");
            // The MENU key (not Shift+F10): B1's leaf assigned the row's menu
            // inside ContextMenuOpening — too late for the request WPF raised
            // it for, so the Menu key opened nothing (the grid's adversarial
            // round 4, repeated); T6 gives the tree a persistent menu.
            // The MENU key (not Shift+F10): B1's leaf answered it with a menu
            // of its own beside WPF's popup service, and the two answers left
            // no menu open (the grid's adversarial round 4, repeated); T6
            // gives the tree a persistent menu and leaves the key to WPF.
            PressKey(VirtualKeyShort.APPS);
            AutomationElement[] leafRowActions = WaitForRowActionItems(automation, process.Id);
            AutomationElement showConnections = Assert.Single(
                leafRowActions,
                item => string.Equals(item.Properties.Name.ValueOrDefault, showConnectionsTitle, StringComparison.Ordinal));
            Assert.True(showConnections.Properties.IsEnabled.Value, "Show connections must be live on a note row (B2-3)");
            showConnections.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("ConnectionsHeading"))?.Properties.Name.ValueOrDefault == "Alpha.md",
                    TimeSpan.FromSeconds(10)),
                "Show connections did not re-root the leaf on Alpha; the heading reads "
                + (window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("ConnectionsHeading"))?.Properties.Name.ValueOrDefault ?? "<none>"));
            AutomationElement reRootedTree = WaitForElement(window, "ConnectionsTree", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(() => automation.FocusedElement() is { } focused && (focused.Equals(reRootedTree) || IsDescendantOf(focused, reRootedTree)), TimeSpan.FromSeconds(10)),
                $"the re-rooted leaf did not take focus; focus is {DescribeFocusedElement(automation)}");
            AutomationElement reRootedSummary = WaitForElement(window, "ConnectionsSummary", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(() => !string.Equals(reRootedSummary.Properties.Name.ValueOrDefault, healedSummary, StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
                "the summary did not change with the re-root");

            // Ctrl+[ from inside the tree (B2-4): the heading and the summary
            // return to the note the leaf showed before.
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.OEM_4);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("ConnectionsHeading"))?.Properties.Name.ValueOrDefault == Path.GetFileName(ghostPath),
                    TimeSpan.FromSeconds(10)),
                "Ctrl+[ did not return the leaf to the note it showed before");
            AutomationElement returnedSummary = WaitForElement(window, "ConnectionsSummary", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(() => string.Equals(returnedSummary.Properties.Name.ValueOrDefault, healedSummary, StringComparison.Ordinal), TimeSpan.FromSeconds(10)),
                $"the summary did not return; reads '{returnedSummary.Properties.Name.ValueOrDefault}'");

            // Ctrl+[ again: nothing to pop — the chord falls through, focus
            // stays, nothing changes.
            AutomationElement returnedTree = WaitForElement(window, "ConnectionsTree", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(() => automation.FocusedElement() is { } focused && (focused.Equals(returnedTree) || IsDescendantOf(focused, returnedTree)), TimeSpan.FromSeconds(10)),
                $"the popped leaf did not keep focus; focus is {DescribeFocusedElement(automation)}");
            ReassertForegroundForAChord(window);
            // Nothing to pop leaves nothing to wait for. So the leaf is read
            // in place once before the press (the premise), and from the
            // press on it is watched for two seconds, the window this check
            // had on main: every read must see the heading still naming the
            // note and focus still in the tree. A read that sees the heading
            // changed or gone, or focus elsewhere, fails at once, whatever
            // was read before it; after the press only a read UI Automation
            // faulted on is no observation (FocusSettleWatch.WatchAcrossAKey).
            string? HeadingNow() =>
                window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("ConnectionsHeading"))?.Properties.Name.ValueOrDefault;
            bool? NothingChanged()
            {
                try
                {
                    return HeadingNow() == Path.GetFileName(ghostPath) ? FocusIsWithin(automation, returnedTree) : false;
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    return null;
                }
            }

            string? popChanged = FocusSettleWatch.WatchAcrossAKey(
                NothingChanged, () => PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.OEM_4), TimeSpan.FromSeconds(2));
            string? popFailure = FocusSettleWatch.FailureOf(
                popChanged,
                "a second Ctrl+[ with nothing to pop changed the leaf or moved focus.",
                () => $" Focus is {DescribeFocusedElement(automation)}");
            Assert.True(popFailure is null, popFailure);

            // The table's Show connections from the graph tab (B2-3, IGI-4):
            // the graph's group is focused first, then the leaf re-roots on
            // the row's note and takes focus.
            RunPaletteCommand(window, automation, "Open Graph");
            AutomationElement gridAgain = WaitForElement(window, "GraphTableGrid", TimeSpan.FromSeconds(20));
            AutomationElement betaCell = WaitForCellStartingWith(gridAgain, "Note: Beta");
            ReassertForegroundForAChord(window);
            betaCell.Focus();
            AssertEventuallyFocused(betaCell, "the Beta cell never took focus for the menu");
            PressKey(VirtualKeyShort.APPS);
            AutomationElement[] tableRowActions = WaitForRowActionItems(automation, process.Id);
            AutomationElement tableShowConnections = Assert.Single(
                tableRowActions,
                item => string.Equals(item.Properties.Name.ValueOrDefault, showConnectionsTitle, StringComparison.Ordinal));
            Assert.True(tableShowConnections.Properties.IsEnabled.Value, "the table's Show connections must be live on a note row (B2-3)");
            tableShowConnections.Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("ConnectionsHeading"))?.Properties.Name.ValueOrDefault == "Beta.md",
                    TimeSpan.FromSeconds(10)),
                "the table's Show connections did not re-root the leaf on Beta; the heading reads "
                + (window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("ConnectionsHeading"))?.Properties.Name.ValueOrDefault ?? "<none>"));
            AutomationElement betaTree = WaitForElement(window, "ConnectionsTree", TimeSpan.FromSeconds(10));
            Assert.True(
                SpinWait.SpinUntil(() => automation.FocusedElement() is { } focused && (focused.Equals(betaTree) || IsDescendantOf(focused, betaTree)), TimeSpan.FromSeconds(10)),
                $"the leaf re-rooted from the table did not take focus; focus is {DescribeFocusedElement(automation)}");

            AssertAxeClean(process, "graph-connections");
        }, () =>
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            process?.Dispose();
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    private static string RenderGraph(uniffi.slate_uniffi.GraphA11yEvent @event) =>
        uniffi.slate_uniffi.SlateUniffiMethods.A11yRender(new uniffi.slate_uniffi.A11yEvent.Graph(@event)).Text;

    /// <summary>The mac's group header (`ConnectionsPanel.swift:192`), the
    /// journey's own copy of the literal (B-16).</summary>
    private static string ConnectionsGroupHeader(string title, int count) =>
        $"{title}, {count} {(count == 1 ? "note" : "notes")}";

    /// <summary>0a's row copy from the connection record (B-8).</summary>
    private static uniffi.slate_uniffi.GraphRowCopy ConnectionsRowCopy(uniffi.slate_uniffi.GraphConnectionRow row) =>
        new(row.Label, row.Kind, row.InLinks, row.OutLinks, row.References, row.EmbedOnly);

    /// <summary>The badge in the mac's precedence (`ConnectionsPanel.swift:311–315`).</summary>
    private static string ConnectionsBadge(uniffi.slate_uniffi.GraphConnectionRow row)
    {
        if (row.Kind == uniffi.slate_uniffi.GraphNodeKind.Ghost)
        {
            return "Unresolved";
        }
        if (row.EmbedOnly)
        {
            return "Embed";
        }
        return row.Kind == uniffi.slate_uniffi.GraphNodeKind.Attachment ? "Attachment" : string.Empty;
    }

    /// <summary>The palette route PR A's journey proved: Ctrl+Shift+P, the
    /// label typed, the row selected, Enter.</summary>
    private static void RunPaletteCommand(Window window, UIA3Automation automation, string label)
    {
        ReassertForegroundForAChord(window);
        PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
        AutomationElement search = WaitForElement(window, "CommandPaletteSearch", TimeSpan.FromSeconds(10));
        search.Patterns.Value.Pattern.SetValue(label);
        AutomationElement results = WaitForElement(window, "CommandPaletteResults", TimeSpan.FromSeconds(10));
        AutomationElement? row = null;
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    try
                    {
                        row = results
                            .FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.ListItem))
                            .FirstOrDefault(item => item.Name.StartsWith(label, StringComparison.Ordinal));
                        return row is not null;
                    }
                    catch (System.Runtime.InteropServices.COMException)
                    {
                        return false;
                    }
                },
                TimeSpan.FromSeconds(10)),
            $"the palette never listed {label}");
        row!.Patterns.SelectionItem.Pattern.Select();
        PressKey(VirtualKeyShort.ENTER);
    }

    /// <summary>B-18: Invoke, SelectionItem, ExpandCollapse and ScrollItem on
    /// a row's DATA peer — unconditionally.</summary>
    private static void AssertTheFourTreePatterns(AutomationElement row, string what)
    {
        Assert.True(row.Patterns.Invoke.IsSupported, what + " must expose Invoke");
        Assert.True(row.Patterns.SelectionItem.IsSupported, what + " must expose SelectionItem");
        Assert.True(row.Patterns.ExpandCollapse.IsSupported, what + " must expose ExpandCollapse");
        Assert.True(row.Patterns.ScrollItem.IsSupported, what + " must expose ScrollItem");
    }

    /// <summary>A row by its Name's prefix under a group — with
    /// <paramref name="requireItems"/>, one that has nested rows (its
    /// ExpandCollapse state is not LeafNode), so a container the rebuild
    /// discarded is not mistaken for the new one.</summary>
    private static AutomationElement WaitForTreeItemStartingWith(
        AutomationElement group, UIA3Automation automation, string prefix, bool requireItems = false)
    {
        AutomationElement? found = null;
        if (!SpinWait.SpinUntil(
                () =>
                {
                    try
                    {
                        found = group
                            .FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.TreeItem))
                            .FirstOrDefault(item =>
                                (item.Properties.Name.ValueOrDefault ?? string.Empty).StartsWith(prefix, StringComparison.Ordinal)
                                && (!requireItems
                                    || item.Patterns.ExpandCollapse.PatternOrDefault?.ExpandCollapseState.ValueOrDefault
                                        is FlaUI.Core.Definitions.ExpandCollapseState.Expanded
                                        or FlaUI.Core.Definitions.ExpandCollapseState.Collapsed
                                        or FlaUI.Core.Definitions.ExpandCollapseState.PartiallyExpanded));
                        return found is not null;
                    }
                    catch (Exception exception) when (IsTransientUiaFault(exception))
                    {
                        return false;
                    }
                },
                TimeSpan.FromSeconds(10)))
        {
            // Read only once the wait has failed, and best-effort: a
            // transient fault in the diagnostic must not replace it (#1323).
            string seen;
            try
            {
                seen = $"under '{group.Properties.Name.ValueOrDefault}' "
                    + $"(expand state {group.Patterns.ExpandCollapse.PatternOrDefault?.ExpandCollapseState.ValueOrDefault}); "
                    + "descendants: ["
                    + string.Join(" | ", group.FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.TreeItem))
                        .Select(item => item.Properties.Name.ValueOrDefault ?? "<null>"))
                    + "]";
            }
            catch (Exception exception) when (IsTransientUiaFault(exception))
            {
                seen = $"(the group could not be read: {exception.GetType().Name})";
            }
            throw new Xunit.Sdk.XunitException($"no tree row named '{prefix}…' materialized {seen}");
        }
        return found!;
    }

    private static bool IsDescendantOf(AutomationElement element, AutomationElement ancestor)
    {
        string target = ancestor.Properties.AutomationId.ValueOrDefault ?? string.Empty;
        for (AutomationElement? node = element; node is not null; node = node.Parent)
        {
            if (target.Length > 0 && node.Properties.AutomationId.ValueOrDefault == target)
            {
                return true;
            }
        }
        return false;
    }

    private static string[] TypeColumn(AutomationElement grid)
    {
        FlaUI.Core.Patterns.IGridPattern pattern = grid.Patterns.Grid.Pattern;
        int rows = pattern.RowCount.Value;
        var names = new string[rows];
        for (int row = 0; row < rows; row++)
        {
            names[row] = pattern.GetItem(row, 0).Name;
        }
        return names;
    }

    private static AutomationElement WaitForCellStartingWith(
        AutomationElement grid, string prefix)
    {
        AutomationElement? cell = null;
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    FlaUI.Core.Patterns.IGridPattern pattern = grid.Patterns.Grid.Pattern;
                    for (int row = 0; row < pattern.RowCount.Value; row++)
                    {
                        AutomationElement candidate = pattern.GetItem(row, 0);
                        if ((candidate.Name ?? string.Empty)
                            .StartsWith(prefix, StringComparison.Ordinal))
                        {
                            cell = candidate;
                            return true;
                        }
                    }
                    return false;
                },
                TimeSpan.FromSeconds(20)),
            $"no canvas-table cell named '{prefix}…' materialized");
        return cell!;
    }

    /// <summary>The vault OPEN, as the shell shows it: the files tree exists
    /// only once the vault has opened, and the palette refuses a chord until
    /// then (<c>CommandPaletteNeedsVault</c>, contract P14) — the window
    /// shows first. A journey's first chord waits for it (CI on bf57f02:
    /// the graph table journey's opening chord reached a vault still
    /// opening; TGB2-8).</summary>
    private static void WaitForVaultOpen(Window window) =>
        _ = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(30));

    /// <summary>
    /// Put the window in the foreground for a CHORD. Synthesized input
    /// goes to the foreground queue, and Windows denies
    /// SetForegroundWindow to a background process unless it owns recent
    /// input: a synthesized key grants exactly that credential. The tap
    /// is CONTROL rather than Alt on purpose: a bare Alt tap drops the
    /// target window into system-menu mode and the next key is eaten by
    /// menu navigation (the recorded `GridConformanceTests` lesson,
    /// which matters here because the next key is Ctrl+Alt+S).
    /// </summary>
    private static void ReassertForegroundForAChord(Window window)
    {
        Keyboard.Press(VirtualKeyShort.CONTROL);
        Keyboard.Release(VirtualKeyShort.CONTROL);
        window.SetForeground();
        window.Focus();
        Wait.UntilInputIsProcessed();
    }

    /// <summary>
    /// #2021: bring the window to the front and wait, up to
    /// <paramref name="bound"/>, until a window of its thread is the
    /// system's foreground window, and fail with the desktop's account of the
    /// foreground when none is. Slate reads its launch lines only once such a
    /// window has been at the front for 1.5 s, unbroken, so a journey that
    /// waits for one first brings the window there
    /// (<see cref="TakeTheFront"/>), with no fixed pause after: the wait is on
    /// the foreground itself.
    /// </summary>
    private static void BringToTheFront(Window window, TimeSpan bound)
    {
        TakeTheFront(window);
        uint thread = NativeForeground.GetWindowThreadProcessId(window.Properties.NativeWindowHandle.Value, out _);
        Assert.True(
            SpinWait.SpinUntil(() => ForegroundIsOf(thread), bound),
            $"No window of Slate's main window's thread came to the front within {bound.TotalSeconds} s, so the "
            + "launch lines it holds for focus would not be read. " + FocusDiagnosis());
    }

    /// <summary>#2021: whether the system's foreground window is one of
    /// <paramref name="thread"/>'s; no window at the front is no
    /// one's.</summary>
    private static bool ForegroundIsOf(uint thread)
    {
        IntPtr foreground = NativeForeground.GetForegroundWindow();
        return foreground != IntPtr.Zero && NativeForeground.GetWindowThreadProcessId(foreground, out _) == thread;
    }

    /// <summary>
    /// #2021: the steps that bring Slate's window to the front, those of
    /// <see cref="ReassertForegroundForAChord"/> without its wait: a
    /// synthesized Control tap, the recent input Windows asks of a background
    /// process before it grants SetForegroundWindow, then the window set in
    /// the foreground and focused. The tap is Control, not Alt, for the
    /// reason <see cref="ReassertForegroundForAChord"/>'s summary gives. No
    /// pause follows: a caller waits on the foreground itself.
    /// </summary>
    private static void TakeTheFront(Window window)
    {
        Keyboard.Press(VirtualKeyShort.CONTROL);
        Keyboard.Release(VirtualKeyShort.CONTROL);
        window.SetForeground();
        window.Focus();
    }

    /// <summary>
    /// #2021: keeps Slate at the front while a gate helper waits on its
    /// launch lines or its launch's settled line, since Slate reads them only
    /// once a window of its main window's thread has been at the front for
    /// 1.5 s. <see cref="Keep"/> runs once per pass of the helper's own spin.
    /// With such a window at the front it takes nothing. It never takes the
    /// front from a window Slate opened: one of another Slate thread, such as
    /// the Recycle Bin worker's prompt, is recorded and left there, and the
    /// wait fails at its bound with it named. A window of another process is
    /// recorded, and the front taken back once for it. With no window at the
    /// front it takes the front for Slate's window at each pass and counts the
    /// pass. <see cref="Losses"/> lists each, for the failure message.
    /// </summary>
    private sealed class FrontKeeper(Window window, int processId)
    {
        private readonly Stopwatch _since = Stopwatch.StartNew();
        private readonly List<string> _losses = [];
        private IntPtr _lostTo = IntPtr.Zero;
        private uint? _thread;
        private int _emptyPasses;

        internal void Keep()
        {
            IntPtr foreground = NativeForeground.GetForegroundWindow();
            if (foreground == IntPtr.Zero)
            {
                _emptyPasses++;
                TakeTheFront(window);
                return;
            }

            uint thread = NativeForeground.GetWindowThreadProcessId(foreground, out uint owner);
            _thread ??= NativeForeground.GetWindowThreadProcessId(window.Properties.NativeWindowHandle.Value, out _);
            if (thread == _thread)
            {
                _lostTo = IntPtr.Zero;
                return;
            }

            if (foreground != _lostTo)
            {
                _lostTo = foreground;
                bool slates = owner == (uint)processId;
                _losses.Add($"at {(int)_since.Elapsed.TotalMilliseconds} ms, {DescribeWindow(foreground)}{(slates ? ", a window Slate opened, left there" : "")}");
                if (!slates)
                {
                    TakeTheFront(window);
                }
            }
        }

        internal string Losses() =>
            (_losses.Count == 0
                ? "No other window took the front"
                : $"Another window took the front {_losses.Count} time(s), and the front was taken back once for each but Slate's own: "
                    + string.Join("; ", _losses))
            + (_emptyPasses == 0
                ? "."
                : $"; no window held the front at {_emptyPasses} pass(es), as on a locked desktop, and the front was taken for Slate's window at each.");
    }

    /// <summary>Open a canvas by selecting its row in the files tree —
    /// the route a user takes, not a synthesized command. The tree exists
    /// before its rows are published, so the row is waited for, never
    /// looked for once, and found again on a transient fault: a
    /// publication can replace its element between the lookup and the
    /// select (#1323; <see cref="SelectTreeItem"/>).</summary>
    private static void OpenCanvasFromTree(
        Window window, UIA3Automation automation, string stem)
    {
        _ = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(30));
        _ = SelectTreeItem(window, automation, stem);
    }

    private static AutomationElement[] WaitForTreeItems(
        UIA3Automation automation, AutomationElement tree, int atLeast)
    {
        AutomationElement[] items = [];
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    items = tree.FindAllDescendants(
                        automation.ConditionFactory.ByControlType(ControlType.TreeItem));
                    return items.Length >= atLeast;
                },
                TimeSpan.FromSeconds(20)),
            $"the canvas outline never materialized {atLeast} tree items "
            + $"(saw {items.Length})");
        return items;
    }

    /// <summary>
    /// The committed demo-vault canvases.
    ///
    /// Read from the OUTPUT DIRECTORY, never by walking up to a repo root
    /// — the same rule as <see cref="CitationStyleFixture"/>, and for the
    /// same reason: this gate downloads built binaries and runs with no
    /// checkout, so the repo does not exist at run time. The first version
    /// of THIS helper walked up to <c>Cargo.toml</c>; it passed locally
    /// and failed on CI in 4 ms, which is precisely the failure
    /// <c>CitationStyleFixture</c>'s comment already warned about.
    /// </summary>
    private static string DemoVaultCanvasDirectory()
    {
        string canvases = Path.Combine(AppContext.BaseDirectory, "fixtures", "canvas");
        Assert.True(
            Directory.Exists(canvases),
            $"The canvas fixtures are missing at {canvases}. They are linked "
            + "Content items in SlateWindows.AccessibilityTests.csproj and "
            + "must be copied to the output directory.");
        return canvases;
    }

    /// <summary>Copies a canvas fixture into a vault a journey is about to
    /// open, through the gate's reader (<see cref="GateFile.CopyFixture"/>);
    /// <see cref="DemoVaultCanvasDirectory"/> says why when the fixtures
    /// are not there.</summary>
    private static void CopyCanvasFixture(string name, string destination)
    {
        _ = DemoVaultCanvasDirectory();
        GateFile.CopyFixture(destination, "fixtures", "canvas", name);
    }

    /// <summary>Copies the CSL fixture into a vault a journey is about to
    /// open, through the gate's reader; <see cref="CitationStyleFixture"/>
    /// says why when it is not there.</summary>
    private static void CopyCitationStyleFixture(string destination)
    {
        _ = CitationStyleFixture();
        GateFile.CopyFixture(destination, "fixtures", "ieee.csl");
    }

    /// <summary><c>ERROR_HOTKEY_ALREADY_REGISTERED</c>.</summary>
    private const int ErrorHotkeyAlreadyRegistered = 1409;

    private static int _chordProbeId = 0x5131;

    private sealed class ReservedLegacyCanvasNewCardChord : IDisposable
    {
        // Application-defined IDs stay below 0xC000. Accessibility facts
        // run serially on the shared desktop; this ID is distinct from
        // the short-lived availability probes above.
        private const int ReservationId = 0x6171;
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private bool _owned;

        public ReservedLegacyCanvasNewCardChord()
        {
            _owned = NativeHotkey.RegisterHotKey(
                IntPtr.Zero, ReservationId,
                NativeHotkey.ModControl | NativeHotkey.ModAlt, 0x4E);
            if (!_owned)
            {
                int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                Assert.True(error == ErrorHotkeyAlreadyRegistered,
                    $"Legacy Canvas New Card reservation failed with Win32 error {error}; "
                    + $"only an existing owner ({ErrorHotkeyAlreadyRegistered}) proves the premise.");
            }
        }

        public void Dispose()
        {
            if (!_owned)
            {
                return;
            }
            Assert.Equal(_threadId, Environment.CurrentManagedThreadId);
            bool released = NativeHotkey.UnregisterHotKey(IntPtr.Zero, ReservationId);
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            _owned = !released;
            Assert.True(released, $"Legacy Canvas New Card reservation leaked; Win32 error {error}.");
        }
    }

    private static class NativeHotkey
    {
        internal const uint ModAlt = 0x0001;
        internal const uint ModControl = 0x0002;

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        internal static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }

    /// <summary>
    /// Records that a chord leg was skipped because another process owns
    /// the chord, and fails instead when CI has declared the gate
    /// mandatory.
    /// </summary>
    private static void SkipStolenChordLeg(string chord)
    {
        if (RequiresUiAutomation())
        {
            throw new Xunit.Sdk.XunitException(
                $"{chord} is registered by another process (win32 1409), so the "
                + "app cannot receive it. On a CI runner that is a real failure: "
                + "the runner must not have global hotkey owners installed.");
        }

        Console.WriteLine(
            $"[accessibility] skipped the {chord} leg: another process holds the "
            + "chord globally (win32 1409). Environmental, not a product defect.");
    }

    /// <summary>Whether CI has declared the interactive UIA gate mandatory.</summary>
    private static bool RequiresUiAutomation() =>
        string.Equals(
            Environment.GetEnvironmentVariable("SLATE_REQUIRE_UI_AUTOMATION"),
            "1",
            StringComparison.Ordinal);

    /// <summary>
    /// The shared non-interactive gate. Returns <see langword="false"/>
    /// when the journey must degrade to a startup smoke.
    /// </summary>
    /// <remarks>
    /// Every journey used to make this decision itself, and only ONE of
    /// the thirteen honoured SLATE_REQUIRE_UI_AUTOMATION. On a
    /// non-interactive runner the other twelve returned green having
    /// asserted nothing, so the suite could report success while covering
    /// none of what it claims. Routing them through one gate means CI sets
    /// the variable once and the suite cannot silently degrade.
    /// </remarks>
    private static bool HasInteractiveDesktop(Process process, string gateName)
    {
        if (Environment.UserInteractive)
        {
            return true;
        }

        if (RequiresUiAutomation())
        {
            throw new Xunit.Sdk.XunitException(
                $"The {gateName} accessibility gate requires an interactive "
                + "Windows desktop, but this runner is executing in a "
                + "non-interactive session.");
        }

        Assert.False(
            process.WaitForExit(3_000),
            $"Slate exited during the {gateName} startup smoke.");
        return false;
    }

    private static Window WaitForMainWindow(
        Process process,
        UIA3Automation automation,
        string logFile,
        TimeSpan timeout)
    {
        Window? window = null;
        COMException? lastAutomationError = null;
        bool found = SpinWait.SpinUntil(
            () =>
            {
                if (process.HasExited)
                {
                    return true;
                }

                window = TryAutomationQuery(
                    () => automation
                        .GetDesktop()
                        .FindFirstChild(
                            automation.ConditionFactory.ByProcessId(process.Id))
                        ?.AsWindow(),
                    ref lastAutomationError);
                return window is not null;
            },
            timeout);

        if (process.HasExited)
        {
            string appLog = ReadSharedLog(logFile);
            throw new Xunit.Sdk.XunitException(
                $"Slate exited with code {process.ExitCode} before its main window appeared. " +
                $"stdout: {process.StandardOutput.ReadToEnd()} stderr: {process.StandardError.ReadToEnd()} " +
                $"app log: {appLog}");
        }

        if (!found || window is null)
        {
            throw new Xunit.Sdk.XunitException(
                "Slate main window did not become available through UIA3. " +
                $"Last UIA HRESULT: {lastAutomationError?.HResult:X8}. " +
                $"app log: {ReadSharedLog(logFile)}");
        }

        return window;
    }

    private static T? TryAutomationQuery<T>(
        Func<T?> query,
        ref COMException? lastAutomationError)
        where T : class
    {
        try
        {
            return query();
        }
        catch (COMException exception)
            when (exception.HResult == AutomationTimeoutHResult)
        {
            lastAutomationError = exception;
            return null;
        }
    }

    private static AutomationElement WaitForNamedElement(
        AutomationElement root,
        UIA3Automation automation,
        string name,
        TimeSpan timeout)
    {
        AutomationElement? element = null;
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    element = root.FindFirstDescendant(
                        automation.ConditionFactory.ByName(name));
                    return element is not null;
                },
                timeout),
            $"The UIA element named '{name}' did not appear.");
        return element!;
    }

    private static AutomationElement WaitForEditor(
        AutomationElement root,
        UIA3Automation automation,
        string name,
        TimeSpan timeout)
    {
        AutomationElement? element = null;
        string[] observedNames = [];
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    AutomationElement[] candidates = root.FindAllDescendants(
                        automation.ConditionFactory.ByAutomationId("MarkdownEditor"));
                    observedNames = candidates
                        .Select(candidate => candidate.Name)
                        .ToArray();
                    element = candidates.FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, name, StringComparison.Ordinal));
                    return element is not null;
                },
                timeout),
            $"The editor named '{name}' did not appear. " +
            $"Observed MarkdownEditor names: [{string.Join(", ", observedNames)}].");
        return element!;
    }

    /// <summary>Opens a new canvas from the File menu once the vault is
    /// OPEN — the files tree lists the vault's note, which the sidebar
    /// does only after the vault has opened — and returns its outline
    /// tree. A New Canvas invoked while the vault is still
    /// opening is refused, the refusal spoken into the sidebar's status
    /// and nothing else changing, which on a loaded runner read as
    /// "CanvasOutlineTree did not become available" at the very first
    /// canvas wait of whichever journey landed in that window (three CI
    /// runs, two journeys, each exactly the timeout long). On a miss the
    /// failure carries the files tree and the app log rather than a
    /// bare timeout.</summary>
    private static AutomationElement OpenNewCanvasFromFileMenu(
        Window window, UIA3Automation automation, string logDirectory)
    {
        string[] FilesTreeNames()
        {
            try
            {
                AutomationElement? files = window.FindFirstDescendant(
                    automation.ConditionFactory.ByAutomationId("FilesTree"));
                return files is null
                    ? []
                    : files.FindAllDescendants(
                            automation.ConditionFactory.ByControlType(ControlType.TreeItem))
                        .Select(item => item.Name)
                        .ToArray();
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return [];
            }
        }

        _ = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(30));
        if (!SpinWait.SpinUntil(
                () => FilesTreeNames().Any(name =>
                    name.StartsWith("note", StringComparison.OrdinalIgnoreCase)),
                TimeSpan.FromSeconds(60)))
        {
            Assert.Fail(
                "the vault never finished opening (no note in the files tree); files tree: "
                + string.Join(" | ", FilesTreeNames())
                + "; app log tail: "
                + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));
        }

        AutomationElement newCanvas = WaitForMenuItem(
            window, "FileMenu", "NewCanvasMenuItem", TimeSpan.FromSeconds(10));
        Assert.True(newCanvas.Patterns.Invoke.IsSupported);
        newCanvas.Patterns.Invoke.Pattern.Invoke();
        AutomationElement? tree = TryWaitForElement(
            window, "CanvasOutlineTree", TimeSpan.FromSeconds(30));
        if (tree is null)
        {
            string[] files = FilesTreeNames();
            bool created = files.Any(name =>
                name.Contains("Untitled Canvas", StringComparison.Ordinal));
            Assert.Fail(
                (created
                    ? "New Canvas created its file but the outline never appeared"
                    : "New Canvas was refused or lost after the vault opened")
                + "; files tree: " + string.Join(" | ", files)
                + "; app log tail: "
                + ReadSharedLog(Path.Combine(logDirectory, "slate-windows.log")));
        }
        return tree!;
    }

    /// <summary>DS-13 (#1814): a menu, File to Graph, under the logo. Its element exists once
    /// the logo's popup has opened, so the logo is expanded first.</summary>
    private static AutomationElement WaitForAppMenu(Window window, string menuAutomationId, TimeSpan timeout)
    {
        AutomationElement logo = WaitForElement(window, "AppMenu", timeout);
        if (logo.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value != ExpandCollapseState.Expanded)
        {
            logo.Patterns.ExpandCollapse.Pattern.Expand();
        }

        return WaitForElement(window, menuAutomationId, timeout);
    }

    private static AutomationElement WaitForMenuItem(
        Window window,
        string menuAutomationId,
        string itemAutomationId,
        TimeSpan timeout)
    {
        AutomationElement menu = WaitForAppMenu(window, menuAutomationId, timeout);
        Assert.True(
            menu.Patterns.ExpandCollapse.IsSupported,
            $"Menu {menuAutomationId} does not expose ExpandCollapse.");
        menu.Patterns.ExpandCollapse.Pattern.Expand();
        return WaitForElement(window, itemAutomationId, timeout);
    }

    private static string ReadSharedLog(string path) =>
        GateFile.TryReadText(path) ?? (File.Exists(path) ? "<the app log could not be read>" : "<no app log>");

    private static AutomationElement? TryWaitForElement(
        Window window,
        string automationId,
        TimeSpan timeout)
    {
        AutomationElement? element = null;
        _ = SpinWait.SpinUntil(
            () =>
            {
                element = window.FindFirstDescendant(
                    condition => condition.ByAutomationId(automationId));
                if (element is not null)
                {
                    return true;
                }

                Thread.Sleep(50);
                return false;
            },
            timeout);
        return element;
    }

    private static void PressChord(
        VirtualKeyShort modifier,
        VirtualKeyShort key)
    {
        using (Keyboard.Pressing(modifier))
        {
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            PressKey(key);
        }
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
    }

    /// <summary>Two-modifier form, for chords like Ctrl+Shift+J.</summary>
    private static void PressChord(
        VirtualKeyShort firstModifier,
        VirtualKeyShort secondModifier,
        VirtualKeyShort key)
    {
        using (Keyboard.Pressing(firstModifier, secondModifier))
        {
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            PressKey(key);
        }
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
    }

    /// <summary>Three-modifier form, for the G18-disambiguated chords —
    /// W6-1's Ctrl+Alt+Shift+I is the first (owner decision D-2).</summary>
    private static void PressChord(
        VirtualKeyShort firstModifier,
        VirtualKeyShort secondModifier,
        VirtualKeyShort thirdModifier,
        VirtualKeyShort key)
    {
        using (Keyboard.Pressing(firstModifier, secondModifier, thirdModifier))
        {
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            PressKey(key);
        }
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
    }

    private static void PlaceCaretAtText(AutomationElement editor, string text)
    {
        Assert.True(
            editor.Patterns.Text.IsSupported,
            "The Markdown editor does not expose TextPattern.");
        var textPattern = editor.Patterns.Text.Pattern;
        var target = textPattern.DocumentRange.FindText(
            text,
            backward: false,
            ignoreCase: false)
            ?? throw new Xunit.Sdk.XunitException(
                $"The editor text does not contain '{text}'.");
        var caretTarget = target.Clone();
        caretTarget.MoveEndpointByRange(
            TextPatternRangeEndpoint.End,
            caretTarget,
            TextPatternRangeEndpoint.Start);
        var prefix = textPattern.DocumentRange.Clone();
        prefix.MoveEndpointByRange(
            TextPatternRangeEndpoint.End,
            target,
            TextPatternRangeEndpoint.Start);
        int targetOffset = prefix.GetText(-1).Length;
        Assert.InRange(targetOffset, 0, 128);

        // AvalonEdit's TextRangeProvider.Select does not move TextArea.Caret.
        // Anchor the real caret and navigate through the bounded ASCII fixture.
        PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.HOME);
        for (int index = 0; index < targetOffset; index++)
        {
            PressKey(VirtualKeyShort.RIGHT);
        }

        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    var selections = textPattern.GetSelection();
                    bool atTarget = selections.Length == 1
                        && selections[0].CompareEndpoints(
                            TextPatternRangeEndpoint.Start,
                            caretTarget,
                            TextPatternRangeEndpoint.Start) == 0
                        && selections[0].CompareEndpoints(
                            TextPatternRangeEndpoint.End,
                            caretTarget,
                            TextPatternRangeEndpoint.End) == 0;
                    if (!atTarget)
                    {
                        Thread.Sleep(50);
                    }

                    return atTarget;
                },
                TimeSpan.FromSeconds(5)),
            $"The editor caret did not move to '{text}'.");
    }
    /// <summary>A key press; a navigation-cluster key goes out as the
    /// keyboard's own key, not the numpad's (<see cref="NavigationKeys"/>),
    /// so a running screen reader leaves it to the app.</summary>
    private static void PressKey(VirtualKeyShort key)
    {
        NavigationKeys.Type(key);
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
    }

    /// <summary>The line holding the caret, read through the element's own
    /// TextPattern — what a screen reader re-reads after an arrow key
    /// (W7-7 R-8's two-line read).</summary>
    private static string CaretLine(AutomationElement element)
    {
        var selections = element.Patterns.Text.Pattern.GetSelection();
        if (selections.Length == 0)
        {
            return string.Empty;
        }
        var line = selections[0].Clone();
        line.ExpandToEnclosingUnit(TextUnit.Line);
        return line.GetText(-1).Trim();
    }
    private static AutomationElement WaitForElement(
        Window window,
        string automationId,
        TimeSpan timeout)
    {
        AutomationElement? element = null;
        bool found = SpinWait.SpinUntil(
            () =>
            {
                element = window.FindFirstDescendant(
                    condition => condition.ByAutomationId(automationId));
                if (element is not null)
                {
                    return true;
                }

                Thread.Sleep(50);
                return false;
            },
            timeout);

        Assert.True(found, $"UIA element {automationId} did not become available.");
        return element!;
    }

    /// <summary>Client-side registration of the Word/Chromium MathML
    /// convention property — the exact dance NVDA performs. Returns
    /// the process-local property id mapped from the shared GUID.</summary>
    private static int RegisterMathMlPropertyAsClient()
    {
        var registrar = (IUIAutomationRegistrar)new CUIAutomationRegistrar();
        nint name = Marshal.StringToCoTaskMemUni("MathML");
        try
        {
            var info = new UiaPropertyInfo
            {
                Guid = new Guid("FA170AB3-3229-4E7C-827F-DD05EE0481D9"),
                ProgrammaticName = name,
                Type = 3, // UIAutomationType_String
            };
            registrar.RegisterProperty(ref info, out int id);
            return id;
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    [System.Runtime.InteropServices.ComImport]
    [System.Runtime.InteropServices.Guid("6E29FABF-9977-42D1-8D0E-CA7E61AD87E6")]
    private class CUIAutomationRegistrar
    {
    }

    [System.Runtime.InteropServices.ComImport]
    [System.Runtime.InteropServices.Guid("8609C4EC-4A1A-4D88-A357-5A66E060E1CF")]
    [System.Runtime.InteropServices.InterfaceType(
        System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationRegistrar
    {
        void RegisterProperty(ref UiaPropertyInfo property, out int propertyId);
    }

    [System.Runtime.InteropServices.StructLayout(
        System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct UiaPropertyInfo
    {
        public Guid Guid;
        public nint ProgrammaticName;
        public int Type;
    }

    private static string SlateWindowsExe()
    {
        string exe = Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "SlateWindows", "bin", BuildConfiguration(),
            "net10.0-windows", "SlateWindows.exe");
        exe = Path.GetFullPath(exe);
        Assert.True(File.Exists(exe), $"SlateWindows.exe not built at {exe}.");
        return exe;
    }

    private static string BuildConfiguration()
    {
#if DEBUG
        return "Debug";
#else
        return "Release";
#endif
    }
}
