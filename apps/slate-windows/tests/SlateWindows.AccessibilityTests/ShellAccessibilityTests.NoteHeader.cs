// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace SlateWindows.AccessibilityTests;

/// <summary>DS-15 (#1816): a note has a header with its place and its mode.</summary>
public sealed partial class ShellAccessibilityTests
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static extern uint NoteHeaderDpiForWindow(IntPtr window);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "WindowFromPoint")]
    private static extern IntPtr NoteHeaderWindowFromPoint(Point point);

    // FlaUI's Mouse.Position ignores GetCursorPos's answer, which is false off the input
    // desktop (a locked or switched desktop), so the diagnosis reads it itself.
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetCursorPos")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool NoteHeaderGetCursorPos(out Point point);

    /// <summary>How long each read of <see cref="RestingPointerDiagnosis"/> but the menu read
    /// may take. It makes five such reads and the menu read, so a failing run gains at most
    /// about 15 s (five reads at 2 s and the menu read at <see cref="RestingPointerMenuRead"/>);
    /// a passing run makes none.</summary>
    internal static readonly TimeSpan RestingPointerDiagnosisRead = TimeSpan.FromSeconds(2);

    /// <summary>How long the menu read of <see cref="RestingPointerDiagnosis"/> may take. It
    /// walks every window of the app, the main window's whole tree included.</summary>
    internal static readonly TimeSpan RestingPointerMenuRead = TimeSpan.FromSeconds(5);

    /// <summary>Every stop in the bar has a name that isn't a glyph; Tab meets each folder,
    /// the switch's checked option once, and ⋯, in that order; an arrow moves the choice and
    /// keeps the keys on the switch; Ctrl+Shift+E still lands in the note.</summary>
    [Fact]
    public void NoteHeader_NamesKeysAndAxe_AreClean()
    {
        string root = Path.Combine(Path.GetTempPath(), "slate-note-header-" + Guid.NewGuid().ToString("N"));
        string vault = Path.Combine(root, "Vault");
        string device = Path.Combine(root, "device");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(Path.Combine(vault, "learning", "maths"));
        Directory.CreateDirectory(device);
        File.WriteAllText(Path.Combine(vault, "learning", "maths", "Lecture.md"), "# Lecture\n\nA line.\n");
        Process? process = null;
        try
        {
            using var automation = new UIA3Automation();
            var start = new ProcessStartInfo(SlateWindowsExe()) { UseShellExecute = false };
            ShellLaunch.ApplyDeviceState(start);
            start.Environment[ShellLaunch.Variable] = device;
            start.Environment["SLATE_CENSUS_INSTANCE_ID"] = "note-header-" + Guid.NewGuid().ToString("N");
            start.Environment["SLATE_LOG_DIR"] = logs;
            start.ArgumentList.Add(vault);
            process = Process.Start(start) ?? throw new Xunit.Sdk.XunitException("Slate did not start.");
            if (!HasInteractiveDesktop(process, "note-header")) { return; }
            Window window = WaitForMainWindow(process, automation, Path.Combine(logs, "slate-windows.log"), TimeSpan.FromSeconds(30));
            window.SetForeground();
            // At the app's default size with both panes the editor is about 520 wide, where the
            // bar goes compact; this pass is the full bar's. The pattern sizes in pixels, so
            // 1500 by 820 effective pixels is scaled by the window's DPI.
            double scale = NoteHeaderDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96.0;
            window.Patterns.Transform.Pattern.Resize(1500 * scale, 820 * scale);
            AutomationElement tree = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(30));
            // A window can't be wider than its screen, and a CI VM's is about 1044: there the
            // right pane goes aside (Ctrl+Alt+I, with the keys in Files) so the bar is full.
            if (window.BoundingRectangle.Width < 1400 * scale)
            {
                tree.Focus();
                PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.ALT, VirtualKeyShort.KEY_I);
                Retry.WhileTrue(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("RightPaneLeaves")) is { IsOffscreen: false },
                    TimeSpan.FromSeconds(5));
            }

            AutomationElement folder = WaitForTreeItemStartingWith(tree, automation, "learning");
            folder.Patterns.ExpandCollapse.Pattern.Expand();
            AutomationElement maths = WaitForTreeItemStartingWith(tree, automation, "maths");
            maths.Patterns.ExpandCollapse.Pattern.Expand();
            WaitForTreeItemStartingWith(tree, automation, "Lecture.md").Focus();
            PressKey(VirtualKeyShort.RETURN);

            AutomationElement source = WaitForElement(window, "NoteHeaderSource", TimeSpan.FromSeconds(15));
            AutomationElement reading = WaitForElement(window, "NoteHeaderReading", TimeSpan.FromSeconds(5));
            AutomationElement more = WaitForElement(window, "NoteHeaderMore", TimeSpan.FromSeconds(5));
            AutomationElement[] segments = [];
            Retry.WhileFalse(
                () => (segments = window.FindAllDescendants(automation.ConditionFactory.ByAutomationId("NoteHeaderFolder"))).Length == 2,
                TimeSpan.FromSeconds(10));
            Assert.True(
                segments.Length == 2,
                $"the bar shows {segments.Length} folders in a window at {window.BoundingRectangle}; "
                + $"compact (\"Folders\" shown): {window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("NoteHeaderFolders")) is not null}; "
                + $"the foreground window: {automation.FocusedElement()?.Properties.ProcessId.ValueOrDefault} (ours {process.Id}).");
            Assert.Equal(["learning", "maths"], segments.Select(segment => segment.Name));
            foreach (AutomationElement stop in segments.Append(source).Append(reading).Append(more))
            {
                Assert.False(string.IsNullOrWhiteSpace(stop.Name), $"{stop.AutomationId} has no name.");
                Assert.DoesNotContain(stop.Name, character => character is >= '\uE000' and <= '\uF8FF');
            }

            Assert.Equal(ControlType.RadioButton, source.ControlType);
            Assert.Equal("More note actions", more.Name);
            Assert.True(source.Patterns.SelectionItem.Pattern.IsSelected.Value);

            AssertAxeClean(process, "note-header");

            // Tab: each folder, the switch's checked option, then ⋯.
            segments[0].Focus();
            AssertEventuallyFocused(segments[0], "the first folder didn't take the keys.");
            PressKey(VirtualKeyShort.TAB);
            AssertEventuallyFocused(segments[1], "Tab didn't reach the second folder.");
            PressKey(VirtualKeyShort.TAB);
            AssertEventuallyFocused(source, "Tab didn't reach the checked option.");
            PressKey(VirtualKeyShort.TAB);
            AssertEventuallyFocused(more, "Tab went to the unchecked option, not ⋯.");

            // An arrow moves the choice and keeps the keys on the switch.
            source.Focus();
            AssertEventuallyFocused(source, "the switch didn't take the keys.");
            PressKey(VirtualKeyShort.RIGHT);
            Retry.WhileFalse(() => reading.Patterns.SelectionItem.Pattern.IsSelected.Value, TimeSpan.FromSeconds(5));
            Assert.True(reading.Patterns.SelectionItem.Pattern.IsSelected.Value, "Right didn't choose Reading.");
            AssertEventuallyFocused(reading, "the arrow took the keys off the switch.");

            // Ctrl+Shift+E lands in the note, and the switch follows.
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_E);
            Retry.WhileFalse(() => source.Patterns.SelectionItem.Pattern.IsSelected.Value, TimeSpan.FromSeconds(5));
            Assert.True(source.Patterns.SelectionItem.Pattern.IsSelected.Value, "Ctrl+Shift+E didn't go back to Source.");
            AssertEventuallyFocused(WaitForElement(window, "MarkdownEditor", TimeSpan.FromSeconds(5)), "Ctrl+Shift+E didn't land in the note.");
        }
        finally
        {
            try { process?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            process?.WaitForExit(10_000);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>How long the keys must stay on a menu's landing row with the pointer resting
    /// over another: step 0 saw the row under the pointer take them 130 to 151 ms after the
    /// landing, every time.</summary>
    private static readonly TimeSpan RestingPointerKeysStay = TimeSpan.FromSeconds(1.5);

    /// <summary>⋯'s rows.</summary>
    private static readonly string[] MoreRowIds = ["NoteHeaderSplitRight", "NoteHeaderAddProperty", "NoteHeaderBulkRename"];

    /// <summary>#1849's steps: Lecture split right from ⋯, Alpha opened in the right pane, the
    /// keys in its editor. Then the left ⋯ opens with the pointer resting on its last row, by
    /// one of four doors: its Invoke pattern (a reader's object navigation, with the keys in
    /// the right pane's editor), or Enter, Shift+F10 or the Apps key with the keys on ⋯. The
    /// keys land on Split Right and stay, while the row under the pointer is Bulk Rename
    /// Properties… in the open being measured, and Down goes on from Split Right. On main the
    /// row under the pointer took them (step 0, 5 of 5), and the two keys' opens landed no row
    /// at all.</summary>
    [Theory]
    [InlineData("invoke")]
    [InlineData("enter")]
    [InlineData("shift-f10")]
    [InlineData("apps")]
    public void NoteHeader_APointerRestingWhereItsMenuOpensLeavesTheKeysOnTheFirstRow(string door) =>
        RunRestingPointerJourney($"note-header-resting-pointer-{door}", (process, window, automation, said) =>
        {
            QuickOpen(window, automation, "Lecture", VirtualKeyShort.RETURN);
            AssertEventuallyFocused(WaitForEditor(window, automation, "Lecture.md editor", TimeSpan.FromSeconds(10)), "Quick Open didn't land in Lecture.");
            AutomationElement only = WaitForElement(window, "NoteHeaderMore", TimeSpan.FromSeconds(10));
            only.Patterns.Invoke.Pattern.Invoke();
            WaitForOpenMenuRow(window, automation, "NoteHeaderSplitRight").Patterns.Invoke.Pattern.Invoke();
            AutomationElement[] editors = [];
            Assert.True(
                Retry.WhileFalse(() => (editors = Editors(window, automation)).Length == 2, TimeSpan.FromSeconds(10)).Success,
                $"Split Right made {editors.Length} editors, not 2.");
            editors[^1].Focus();
            AssertEventuallyFocused(editors[^1], "the right pane's editor didn't take the keys.");
            QuickOpen(window, automation, "Alpha", VirtualKeyShort.RETURN);
            AutomationElement alpha = WaitForEditor(window, automation, "Alpha.md editor", TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(alpha, "Quick Open didn't land in Alpha.");
            editors = Editors(window, automation);
            Assert.True(
                editors.Length == 2 && editors[^1].Equals(alpha),
                $"Alpha didn't open in the right pane: the editors are {string.Join(", ", editors.Select(DescribeForDiagnosis))}.");

            AutomationElement more = WaitForLeftmost(window, automation, "NoteHeaderMore");
            Assert.False(more.IsOffscreen, $"the left pane's ⋯ is off the screen. {said}");
            Point resting = RestingPlaceOn(
                window,
                automation,
                () => more.Patterns.Invoke.Pattern.Invoke(),
                MoreRowIds,
                rows => rows.Single(row => row.AutomationId == "NoteHeaderBulkRename"));

            (string How, Action PutTheKeys, Action Open) chosen = door switch
            {
                "invoke" => ("its Invoke pattern, with the keys in the right pane's editor", () => FocusFor(alpha), () => more.Patterns.Invoke.Pattern.Invoke()),
                "enter" => ("Enter on ⋯", () => FocusFor(more), () => PressKey(VirtualKeyShort.RETURN)),
                "shift-f10" => ("Shift+F10 on ⋯", () => FocusFor(more), () => PressChord(VirtualKeyShort.SHIFT, VirtualKeyShort.F10)),
                "apps" => ("the Apps key on ⋯", () => FocusFor(more), () => PressKey(VirtualKeyShort.APPS)),
                _ => throw new ArgumentOutOfRangeException(nameof(door), door, "no such door"),
            };
            (string how, Action putTheKeys, Action open) = chosen;
            putTheKeys();
            RestThePointerAt(resting);
            open();
            string context = $"⋯ opened by {how}, the pointer resting on Bulk Rename Properties… at {resting}. {said}";
            AssertTheKeysStayOn(automation, WaitForOpenMenuRow(window, automation, "NoteHeaderSplitRight"), context);
            // The census sees the open menu's rows, held, under the resting pointer.
            AssertItemNamesAreSpeakable(process, $"note-header-resting-pointer-{door}");

            // The pointer rests on Bulk Rename Properties… where it settled in this open, so the
            // row under it had its chance to take the keys.
            Rectangle settled = SettledBoundsOf(WaitForOpenMenuRow(window, automation, "NoteHeaderBulkRename"));
            Assert.True(
                settled.Contains(resting),
                $"Bulk Rename Properties… settled at {settled} in this open, not under the pointer resting at {resting}: {context}");
            Assert.Equal(resting, Mouse.Position);
            PressKey(VirtualKeyShort.DOWN);
            AssertEventuallyFocused(WaitForOpenMenuRow(window, automation, "NoteHeaderAddProperty"), $"Down from Split Right didn't reach Add Property…: {context}");
            CloseOpenMenu(window, automation, "NoteHeaderSplitRight");
        });
    /// <summary>#1849's hold gives the rows back to the pointer: with ⋯ open over a resting
    /// pointer, a move within the row under it gives that row the keys, and a click with the
    /// pointer still resting works the row (Bulk Rename's sheet opens). Nothing is held on
    /// main, so this passes there too; it pins the hold's releases.</summary>
    [Fact]
    public void NoteHeader_AMovedPointerHoversAndAStillClickWorksTheRow() =>
        RunRestingPointerJourney("note-header-moved-pointer", (process, window, automation, said) =>
        {
            QuickOpen(window, automation, "Lecture", VirtualKeyShort.RETURN);
            AutomationElement editor = WaitForEditor(window, automation, "Lecture.md editor", TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(editor, "Quick Open didn't land in Lecture.");
            AutomationElement more = WaitForElement(window, "NoteHeaderMore", TimeSpan.FromSeconds(10));
            Point resting = RestingPlaceOn(
                window,
                automation,
                () => more.Patterns.Invoke.Pattern.Invoke(),
                MoreRowIds,
                rows => rows.Single(row => row.AutomationId == "NoteHeaderBulkRename"));

            // A move within the row under the pointer gives it the keys.
            FocusFor(editor);
            RestThePointerAt(resting);
            more.Patterns.Invoke.Pattern.Invoke();
            AutomationElement bulkRename = WaitForOpenMenuRow(window, automation, "NoteHeaderBulkRename");
            AssertRestingOn(window, automation, "NoteHeaderBulkRename", resting, $"⋯ opened by its Invoke pattern for the move. {said}");
            Mouse.Position = resting with { X = resting.X + 4 };
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
            Mouse.Position = resting with { X = resting.X + 8 };
            AssertEventuallyFocused(bulkRename, $"Moving the pointer within Bulk Rename Properties… didn't give it the keys. {said}");
            AssertItemNamesAreSpeakable(process, "note-header-moved-pointer");
            CloseOpenMenu(window, automation, "NoteHeaderSplitRight");

            // A click with the pointer still resting works the row under it.
            FocusFor(editor);
            RestThePointerAt(resting);
            more.Patterns.Invoke.Pattern.Invoke();
            AssertRestingOn(window, automation, "NoteHeaderBulkRename", resting, $"⋯ opened by its Invoke pattern for the still click. {said}");
            Mouse.Click();
            if (TryWaitForElement(window, "BulkRenameSheet", TimeSpan.FromSeconds(10)) is null)
            {
                // #2096: the hosted gate has met this miss and nothing in it said why, so the
                // failure reads what the click left behind.
                string found = RestingPointerDiagnosis(process, window, automation, "NoteHeaderBulkRename");
                Assert.Fail($"A click on Bulk Rename Properties… with the pointer resting didn't open its sheet. {said}{found}");
            }

            PressKey(VirtualKeyShort.ESCAPE);
            AssertElementDisappears(window, automation, "BulkRenameSheet");
        });

    /// <summary>A journey for the resting-pointer facts: a vault of three notes, the window
    /// sized as <see cref="NoteHeader_NamesKeysAndAxe_AreClean"/> sizes it (a CI screen is
    /// about 1044 wide, so there it is the screen's), the pointer away from every menu, and
    /// the pointer at (0, 0) at the end, as #1944's fact leaves it. The journey is handed a
    /// line that says whether Windows animations were on and where the window was, which
    /// each failure carries.</summary>
    private static void RunRestingPointerJourney(string name, Action<Process, Window, UIA3Automation, string> journey)
    {
        string root = Path.Combine(Path.GetTempPath(), $"slate-{name}-{Guid.NewGuid():N}");
        string vault = Path.Combine(root, "Vault");
        string device = Path.Combine(root, "device");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(Path.Combine(vault, "notes"));
        Directory.CreateDirectory(device);
        File.WriteAllText(Path.Combine(vault, "notes", "Lecture.md"), "# Lecture\n\nA line.\n");
        File.WriteAllText(Path.Combine(vault, "Alpha.md"), "# Alpha\n\nA line.\n");
        File.WriteAllText(Path.Combine(vault, "Beta.md"), "# Beta\n\nA line.\n");
        Process? process = null;
        try
        {
            using var automation = new UIA3Automation();
            var start = new ProcessStartInfo(SlateWindowsExe()) { UseShellExecute = false };
            ShellLaunch.ApplyDeviceState(start);
            start.Environment[ShellLaunch.Variable] = device;
            start.Environment["SLATE_CENSUS_INSTANCE_ID"] = $"{name}-{Guid.NewGuid():N}";
            start.Environment["SLATE_LOG_DIR"] = logs;
            start.ArgumentList.Add(vault);
            process = Process.Start(start) ?? throw new Xunit.Sdk.XunitException("Slate did not start.");
            if (!HasInteractiveDesktop(process, name))
            {
                return;
            }

            Mouse.Position = new Point(0, 0);
            Window window = WaitForMainWindow(process, automation, Path.Combine(logs, "slate-windows.log"), TimeSpan.FromSeconds(30));
            window.SetForeground();
            double scale = NoteHeaderDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96.0;
            window.Patterns.Transform.Pattern.Resize(1500 * scale, 820 * scale);
            AutomationElement tree = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(30));
            WaitForTreeItemStartingWith(tree, automation, "Alpha.md");
            string said = $"Windows animations were {(ClientAreaAnimationIsOn() ? "on" : "off")}; the window was at {window.BoundingRectangle} "
                + $"at {scale * 100:F0}% on a desktop at {automation.GetDesktop().BoundingRectangle}.";
            TestContext.Current.TestOutputHelper?.WriteLine($"{name}: {said}");
            journey(process, window, automation, said);
        }
        catch (Exception exception) when (exception is not Xunit.Sdk.SkipException)
        {
            PreserveEvidence(name, logs);
            throw;
        }
        finally
        {
            // A pointer left over the window is how the job VMs met #1939.
            Mouse.Position = new Point(0, 0);
            try { process?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            process?.WaitForExit(10_000);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Opens a menu with the pointer away from it, reads where its rows settle, and
    /// answers the centre of the row <paramref name="pick"/> chooses, once that row is whole on
    /// the screen and the place the pointer waited at is inside none of the rows. The menu is
    /// closed again.</summary>
    private static Point RestingPlaceOn(
        Window window, UIA3Automation automation, Action open, string[] rowIds, Func<AutomationElement[], AutomationElement> pick)
    {
        Mouse.Position = new Point(0, 0);
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
        open();
        AutomationElement[] rows = OpenMenuRows(window, automation, rowIds);
        Rectangle[] bounds = [.. rows.Select(SettledBoundsOf)];
        AutomationElement target = pick(rows);
        Rectangle place = bounds[Array.FindIndex(rows, row => row.Equals(target))];
        Rectangle screen = automation.GetDesktop().BoundingRectangle;
        Assert.True(
            !target.IsOffscreen && screen.Contains(place),
            $"{DescribeForDiagnosis(target)} isn't whole on the screen: it is at {place} on a desktop at {screen}.");
        Assert.DoesNotContain(bounds, row => row.Contains(Mouse.Position));
        CloseOpenMenu(window, automation, rowIds[0]);
        return place.Center();
    }

    /// <summary>The row <paramref name="rowId"/> settled under the still pointer in the open being
    /// measured, not only in the open that found where to park it, so the row under the pointer
    /// has its chance to take the keys.</summary>
    private static void AssertRestingOn(Window window, UIA3Automation automation, string rowId, Point resting, string context)
    {
        Rectangle settled = SettledBoundsOf(WaitForOpenMenuRow(window, automation, rowId));
        Assert.True(
            settled.Contains(resting),
            $"{rowId} settled at {settled} in this open, not under the pointer resting at {resting}: {context}");
        Assert.Equal(resting, Mouse.Position);
    }

    /// <summary>What a click with the pointer resting left behind when it worked nothing
    /// (#2096), read one after another and told in that order: where the pointer is and the
    /// window under it, the foreground window, both by class, rectangle and process, whether
    /// the menu row <paramref name="rowId"/> is still open and where, and which element has the
    /// keys. It records no window title, no element name and no exception message, since any
    /// of them can carry a user's content: a read that throws is told by its exception's type
    /// and HResult. Each read is bounded, and a read that doesn't answer in time is told as
    /// such, so this never throws and the journey's own failure stands.</summary>
    private static string RestingPointerDiagnosis(Process process, Window window, UIA3Automation automation, string rowId)
    {
        try
        {
            // The main window by the journey's own window's handle: Process.MainWindowHandle
            // takes the first visible window without an owner, which can be a popup. A value
            // is taken only from a read that answered in time, so a read abandoned at its
            // bound changes nothing the later reads use.
            bool mainAnswered = TryBoundedDiagnosisRead(
                () => window.Properties.NativeWindowHandle.ValueOrDefault, RestingPointerDiagnosisRead, out IntPtr handle, out string mainFailure);
            IntPtr main = mainAnswered ? handle : IntPtr.Zero;
            string unnamed = main != IntPtr.Zero
                ? string.Empty
                : mainAnswered
                    ? " The main window's handle, read first, answered no handle, so no window above is named as the main window."
                    : $" The main window's handle, read first, was not read ({mainFailure.Trim('(', ')')}), so no window above is named as the main window.";

            bool pointerAnswered = TryBoundedDiagnosisRead<Point?>(
                () => NoteHeaderGetCursorPos(out Point found) ? found : null, RestingPointerDiagnosisRead, out Point? now, out string pointerFailure);
            Point? pointer = pointerAnswered ? now : null;
            string at = pointer?.ToString() ?? (pointerAnswered ? "(unreadable: GetCursorPos answered false)" : pointerFailure);
            string under = pointer is { } place
                ? BoundedDiagnosisRead(() =>
                {
                    IntPtr hit = NoteHeaderWindowFromPoint(place);
                    return hit == IntPtr.Zero
                        ? "no window"
                        : $"a window of class '{WindowClassOf(hit)}' in {TopLevelOf(NativeWindowFacts.GetAncestor(hit, 2), process, main)}";
                }, RestingPointerDiagnosisRead)
                : "a window it didn't read, since the pointer's place is unknown";
            string foreground = BoundedDiagnosisRead(() =>
            {
                IntPtr front = NativeWindowFacts.GetForegroundWindow();
                return front == IntPtr.Zero ? "no window" : TopLevelOf(front, process, main);
            }, RestingPointerDiagnosisRead);
            string menu = BoundedDiagnosisRead(() =>
            {
                // Every window of the app is searched, the main window's whole tree included.
                // Win32 makes WPF's context menu popup a top-level window, but UI Automation
                // puts it under its owner, the main window: on #2096, a search that left the
                // main window out missed a row that was still open. The walk can be long, so
                // this read alone has RestingPointerMenuRead.
                AutomationElement? row = automation.GetDesktop()
                    .FindAllChildren(automation.ConditionFactory.ByProcessId(process.Id))
                    .Select(top => top.FindFirstDescendant(
                        automation.ConditionFactory.ByControlType(ControlType.MenuItem).And(automation.ConditionFactory.ByAutomationId(rowId))))
                    .FirstOrDefault(found => found is not null);
                return row is null
                    ? $"no open menu has the row {rowId}"
                    : $"the row {rowId} is still open at {row.BoundingRectangle} (enabled {row.IsEnabled}, offscreen {row.IsOffscreen})";
            }, RestingPointerMenuRead);
            string keys = BoundedDiagnosisRead(() =>
            {
                AutomationElement? focused = automation.FocusedElement();
                if (focused is null)
                {
                    return "nothing";
                }

                // Another program's id and class aren't even read: RecordedFocus leaves them out.
                int owner = focused.Properties.ProcessId.ValueOrDefault;
                bool own = owner == process.Id;
                return RecordedFocus(
                    process.Id,
                    owner,
                    focused.Properties.ControlType.ValueOrDefault.ToString(),
                    own ? focused.Properties.AutomationId.ValueOrDefault : null,
                    own ? focused.Properties.ClassName.ValueOrDefault : null,
                    ProcessNamed(owner, process));
            }, RestingPointerDiagnosisRead);
            return $" When it failed, read one after another in this order: the pointer was at {at}, over {under}; the foreground window was {foreground}; "
                + $"{menu}; the keys were on {keys}.{unnamed}";
        }
        catch (Exception exception)
        {
            return $" The failure's own diagnosis broke: {DiagnosisFailureOf(exception)}.";
        }

        static string WindowClassOf(IntPtr window)
        {
            var name = new System.Text.StringBuilder(256);
            return NativeWindowFacts.GetClassName(window, name, name.Capacity) > 0 ? StableClassName(name.ToString()) : "(none)";
        }

        // A top-level window by its class, its rectangle and its process, and whether it is the
        // app's main window: every WPF window's class is an HwndWrapper, so the class alone
        // doesn't tell the main window from an open menu's or a tooltip's popup.
        static string TopLevelOf(IntPtr top, Process app, IntPtr main)
        {
            // A window destroyed since its handle was read has no thread, and its owner
            // would read as process 0.
            if (top == IntPtr.Zero || NativeWindowFacts.GetWindowThreadProcessId(top, out uint owner) == 0)
            {
                return "a top-level window that has gone";
            }

            string place = NativePrint.GetWindowRect(top, out NativePrint.Rect frame)
                ? $"{{X={frame.Left},Y={frame.Top},Width={frame.Right - frame.Left},Height={frame.Bottom - frame.Top}}}"
                : "(no rectangle)";
            return main != IntPtr.Zero && top == main
                ? $"the app's main window (class '{WindowClassOf(top)}') at {place}"
                : $"a top-level window of class '{WindowClassOf(top)}' at {place} of {ProcessNamed((int)owner, app)}";
        }

        static string ProcessNamed(int id, Process app)
        {
            if (id == app.Id)
            {
                return "the app's process";
            }

            // An unread process id is 0, which would name the Idle process.
            if (id <= 0)
            {
                return "a process it couldn't read";
            }

            try
            {
                using var found = Process.GetProcessById(id);
                return $"the process {found.ProcessName}";
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                return $"process {id}, which has gone";
            }
        }
    }

    /// <summary>One read of <see cref="RestingPointerDiagnosis"/>: its answer, or what kept it
    /// from answering within <paramref name="bound"/>, as text.</summary>
    private static string BoundedDiagnosisRead(Func<string> read, TimeSpan bound) =>
        TryBoundedDiagnosisRead(read, bound, out string answer, out string failure) ? answer : failure;

    /// <summary>One read of <see cref="RestingPointerDiagnosis"/>, true with its
    /// <paramref name="value"/> when it answered within <paramref name="bound"/>, and false
    /// with what kept it from answering, as text, when it didn't. The value comes only from
    /// the task's own result, so a read abandoned at its bound changes nothing.</summary>
    internal static bool TryBoundedDiagnosisRead<T>(Func<T> read, TimeSpan bound, out T value, out string failure)
    {
        value = default!;
        failure = string.Empty;
        try
        {
            // The read answers its own failure, so a read that outlives its bound and fails
            // later leaves no faulted task behind.
            Task<(bool Read, T Value, string Failure)> answer = Task.Run(() =>
            {
                try
                {
                    return (true, read(), string.Empty);
                }
                catch (Exception exception)
                {
                    return (false, default(T)!, $"(unreadable: {DiagnosisFailureOf(exception)})");
                }
            });
            if (!answer.Wait(bound))
            {
                failure = $"(no answer within {bound.TotalSeconds:F0} s)";
                return false;
            }

            (bool answered, T found, string failed) = answer.Result;
            value = found;
            failure = failed;
            return answered;
        }
        catch (Exception exception)
        {
            failure = $"(unreadable: {DiagnosisFailureOf(exception)})";
            return false;
        }
    }

    /// <summary>A failed read by its exception's type and HResult only: a message can carry a
    /// provider's text, such as an element's name or a window's title.</summary>
    internal static string DiagnosisFailureOf(Exception exception) =>
        $"{exception.GetType().Name}, HResult 0x{exception.HResult:X8}";

    /// <summary>The element with the keys as <see cref="RestingPointerDiagnosis"/> records it:
    /// its control type and process, and its AutomationId and ClassName only when it is in the
    /// app's own process. Another program can build those two from its content (a web page's
    /// id and class attributes, for one), so they never reach a log.</summary>
    internal static string RecordedFocus(int appProcessId, int focusedProcessId, string controlType, string? automationId, string? className, string process) =>
        focusedProcessId == appProcessId
            ? $"{controlType} id '{automationId}' class '{className}' of {process}"
            : $"{controlType} of {process}";

    /// <summary>A window class name as <see cref="RestingPointerDiagnosis"/> records it. WPF
    /// names each window class HwndWrapper[app;thread;id] with an id that is new each run, so
    /// the id is cut off and two failures read alike.</summary>
    internal static string StableClassName(string name)
    {
        int last = name.LastIndexOf(';');
        return name.StartsWith("HwndWrapper[", StringComparison.Ordinal) && last >= 0
            ? string.Concat(name.AsSpan(0, last + 1), "]")
            : name;
    }

    /// <summary>Puts the pointer at <paramref name="place"/> and lets it rest there.</summary>
    private static void RestThePointerAt(Point place)
    {
        Mouse.Position = place;
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
        Assert.Equal(place, Mouse.Position);
    }

    private static void FocusFor(AutomationElement element)
    {
        element.Focus();
        AssertEventuallyFocused(element, $"{DescribeForDiagnosis(element)} didn't take the keys.");
    }

    /// <summary>The keys land on <paramref name="row"/> and are still there every time they're
    /// read for <see cref="RestingPointerKeysStay"/>.</summary>
    private static void AssertTheKeysStayOn(UIA3Automation automation, AutomationElement row, string context)
    {
        // Where the keys were at each read until they land, so a miss names the row that took them.
        var held = new List<string>();
        bool landed = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    string now = DescribeForDiagnosis(automation.FocusedElement());
                    if (held.Count < 64 && (held.Count == 0 || held[^1] != now))
                    {
                        held.Add(now);
                    }

                    return row.Properties.HasKeyboardFocus.ValueOrDefault;
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    return false;
                }
            },
            TimeSpan.FromSeconds(10));
        if (!landed)
        {
            throw new Xunit.Sdk.XunitException(
                $"The keys never landed on {DescribeForDiagnosis(row)}; they were on {string.Join(" -> ", held)}: {context} {FocusDiagnosis()}");
        }

        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < RestingPointerKeysStay)
        {
            AutomationElement? focused;
            try
            {
                focused = automation.FocusedElement();
            }
            catch (Exception exception) when (IsTransientUiaFault(exception))
            {
                Thread.Sleep(50);
                continue;
            }

            if (focused is null || !focused.Equals(row))
            {
                throw new Xunit.Sdk.XunitException(
                    $"The keys left {DescribeForDiagnosis(row)} for {DescribeForDiagnosis(focused)} {clock.ElapsedMilliseconds} ms after they "
                    + $"landed: {context}");
            }

            Thread.Sleep(50);
        }
    }

    /// <summary>The open menu's row <paramref name="rowId"/>. A context menu is its own HWND, so
    /// it is found from the desktop, in this process.</summary>
    private static AutomationElement WaitForOpenMenuRow(Window window, UIA3Automation automation, string rowId) =>
        WaitForOpenMenuRow(window, automation, automation.ConditionFactory.ByAutomationId(rowId), rowId);

    private static AutomationElement WaitForOpenMenuRow(Window window, UIA3Automation automation, ConditionBase id, string said)
    {
        AutomationElement? row = null;
        Assert.True(
            SpinWait.SpinUntil(() => (row = FindOpenMenuRow(window, automation, id)) is not null, TimeSpan.FromSeconds(10)),
            $"No open menu has a row {said}.");
        return row!;
    }

    private static AutomationElement? FindOpenMenuRow(Window window, UIA3Automation automation, string rowId) =>
        FindOpenMenuRow(window, automation, automation.ConditionFactory.ByAutomationId(rowId));

    private static AutomationElement? FindOpenMenuRow(Window window, UIA3Automation automation, ConditionBase id)
    {
        try
        {
            return automation.GetDesktop()
                .FindAllChildren(automation.ConditionFactory.ByProcessId(window.Properties.ProcessId.Value))
                .Select(top => top.FindFirstDescendant(automation.ConditionFactory.ByControlType(ControlType.MenuItem).And(id)))
                .FirstOrDefault(row => row is not null);
        }
        catch (Exception exception) when (IsTransientUiaFault(exception))
        {
            return null;
        }
    }

    /// <summary>Sort and group's and More panels' fact: a menu built at each open that lands
    /// its <paramref name="landing"/> row on every open. With the pointer away, it reads the
    /// rows, where they settle and every toggle; then, with the keys on the button and the
    /// pointer resting on the last whole row that isn't the landing one, Enter: the keys
    /// land and stay, a move within the row under the pointer gives it the keys, Escape
    /// gives the button the keys back, and every toggle is as it was.</summary>
    private static void AssertALandingRowStaysUnderARestingPointer(
        Process process,
        Window window,
        UIA3Automation automation,
        string buttonId,
        string menuName,
        string[] rowIds,
        Func<AutomationElement[], AutomationElement> landing,
        string said)
    {
        AutomationElement button = WaitForElement(window, buttonId, TimeSpan.FromSeconds(10));
        Assert.False(button.IsOffscreen, $"{menuName}'s button is off the screen. {said}");
        // Its rows, where they settle and their toggles, with the pointer away from them.
        Mouse.Position = new Point(0, 0);
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
        button.Patterns.Invoke.Pattern.Invoke();
        AutomationElement[] rows = OpenMenuRows(window, automation, rowIds);
        Rectangle[] bounds = [.. rows.Select(SettledBoundsOf)];
        string[] before = ToggleStatesOf(rows);
        string table = string.Join("; ", rows.Select((row, index) => $"{DescribeForDiagnosis(row)} {before[index]} at {bounds[index]}"));
        TestContext.Current.TestOutputHelper?.WriteLine($"{menuName}'s rows: {table}");
        AutomationElement? land = null;
        try
        {
            land = landing(rows);
        }
        catch (InvalidOperationException)
        {
        }

        Assert.True(land is not null, $"{menuName} has no row to land on among {table}. {said}");
        string landId = land.AutomationId;
        Rectangle screen = automation.GetDesktop().BoundingRectangle;
        int parked = -1;
        for (int index = rows.Length - 1; index >= 0 && parked < 0; index--)
        {
            if (!rows[index].Equals(land) && !rows[index].IsOffscreen && screen.Contains(bounds[index]))
            {
                parked = index;
            }
        }

        Assert.True(
            parked >= 0,
            $"{menuName} has no row but its landing row whole on the screen: {string.Join("; ", rows.Select((row, index) => $"{DescribeForDiagnosis(row)} at {bounds[index]}"))}. {said}");
        Assert.DoesNotContain(bounds, row => row.Contains(Mouse.Position));
        string parkedId = rows[parked].AutomationId;
        string parkedName = rows[parked].Name;
        Point resting = bounds[parked].Center();
        CloseOpenMenu(window, automation, landId);

        // The keys on the button, the pointer resting on that row, and Enter.
        FocusFor(button);
        RestThePointerAt(resting);
        PressKey(VirtualKeyShort.RETURN);
        string context = $"{menuName} opened by Enter, the pointer resting on '{parkedName}' at {resting}. {said}";
        AssertRestingOn(window, automation, parkedId, resting, context);
        AssertTheKeysStayOn(automation, WaitForOpenMenuRow(window, automation, landId), context);
        AssertItemNamesAreSpeakable(process, $"{buttonId}-resting-pointer");
        Assert.Equal(resting, Mouse.Position);

        // A move within that row gives it the keys.
        Mouse.Position = resting with { X = resting.X + 4 };
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
        Mouse.Position = resting with { X = resting.X + 8 };
        AssertEventuallyFocused(WaitForOpenMenuRow(window, automation, parkedId), $"Moving the pointer within '{parkedName}' didn't give it the keys: {context}");
        CloseOpenMenu(window, automation, landId);
        AssertEventuallyFocused(button, $"Escape from {menuName} didn't give its button the keys back. {said}");

        // Every toggle as it was.
        Mouse.Position = new Point(0, 0);
        Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(250));
        button.Patterns.Invoke.Pattern.Invoke();
        WaitForOpenMenuRow(window, automation, landId);
        string[] after = ToggleStatesOf(OpenMenuRows(window, automation, rowIds));
        CloseOpenMenu(window, automation, landId);
        Assert.Equal(before, after);
    }

    private static string[] ToggleStatesOf(AutomationElement[] rows) =>
        [.. rows.Select(row => $"{row.Name}={row.Patterns.Toggle.PatternOrDefault?.ToggleState.ValueOrDefault}")];

    private static bool IsToggledOn(AutomationElement row) =>
        row.Patterns.Toggle.PatternOrDefault?.ToggleState.ValueOrDefault == ToggleState.On;

    /// <summary>The open menu's rows from top to bottom: every row in this process's windows
    /// whose id starts with one of <paramref name="rowIds"/>. Asked of a row's parent, the
    /// list left out the menu's first row (Sort and group's Name (A to Z), More panels'
    /// Embeds).</summary>
    private static AutomationElement[] OpenMenuRows(Window window, UIA3Automation automation, string[] rowIds)
    {
        AutomationElement[] rows = [];
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    try
                    {
                        rows = [.. automation.GetDesktop()
                            .FindAllChildren(automation.ConditionFactory.ByProcessId(window.Properties.ProcessId.Value))
                            .SelectMany(top => top.FindAllDescendants(automation.ConditionFactory.ByControlType(ControlType.MenuItem)))
                            .Where(row => rowIds.Any(id => (row.Properties.AutomationId.ValueOrDefault ?? string.Empty).StartsWith(id, StringComparison.Ordinal)))
                            .GroupBy(row => row.Properties.AutomationId.ValueOrDefault)
                            .Select(same => same.First())
                            .OrderBy(row => row.BoundingRectangle.Y)];
                        return rows.Length > 0;
                    }
                    catch (Exception exception) when (IsTransientUiaFault(exception))
                    {
                        return false;
                    }
                },
                TimeSpan.FromSeconds(10)),
            $"No open menu has a row whose id starts with {string.Join(" or ", rowIds)}.");
        return rows;
    }

    /// <summary>Escape until the menu that holds <paramref name="rowId"/> is gone.</summary>
    private static void CloseOpenMenu(Window window, UIA3Automation automation, string rowId)
    {
        for (int press = 0; press < 3 && FindOpenMenuRow(window, automation, rowId) is not null; press++)
        {
            PressKey(VirtualKeyShort.ESCAPE);
        }

        Assert.True(
            SpinWait.SpinUntil(() => FindOpenMenuRow(window, automation, rowId) is null, TimeSpan.FromSeconds(5)),
            $"Escape didn't close the menu with {rowId}.");
    }

    private static AutomationElement[] Editors(Window window, UIA3Automation automation) =>
        [.. window.FindAllDescendants(automation.ConditionFactory.ByAutomationId("MarkdownEditor")).OrderBy(editor => editor.BoundingRectangle.X)];

    private static AutomationElement WaitForLeftmost(Window window, UIA3Automation automation, string automationId)
    {
        AutomationElement[] found = [];
        Assert.True(
            SpinWait.SpinUntil(
                () => (found = window.FindAllDescendants(automation.ConditionFactory.ByAutomationId(automationId))).Length > 0,
                TimeSpan.FromSeconds(10)),
            $"No {automationId}.");
        return found.OrderBy(element => element.BoundingRectangle.X).First();
    }

    /// <summary>Whether Windows animates controls (SPI_GETCLIENTAREAANIMATION), which slides a
    /// menu in under a resting pointer.</summary>
    private static bool ClientAreaAnimationIsOn() =>
        NoteHeaderSystemParameters(0x1042, 0, out int on, 0) && on != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool NoteHeaderSystemParameters(uint action, uint parameter, out int value, uint update);
}
