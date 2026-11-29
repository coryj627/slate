// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

namespace SlateWindows.AccessibilityTests;

public sealed partial class ShellAccessibilityTests
{
    /// <summary>Plan 47 CB-38b (#1665; the owner's CD27, answered rule A on 2026-11-28):
    /// while the keys are in the editor's Ctrl+E popover it is a modal surface. The menu
    /// bar's items read not enabled through UI Automation; the palette still opens over the
    /// popover, and its Escape gives the keys back to the popover's Close, where the menu is
    /// off again; Escape closes the popover, and the menu is on.</summary>
    [Fact]
    public void EditorPopover_IsModalWhileItHoldsTheKeys()
    {
        string root = Path.Combine(Path.GetTempPath(), "slate-popover-modal-" + Guid.NewGuid().ToString("N"));
        string vault = Path.Combine(root, "Vault");
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(vault);
        File.WriteAllText(Path.Combine(vault, "target.md"), "# Target\n\nThe embedded body.\n");
        File.WriteAllText(Path.Combine(vault, "source.md"), "# Source\n\n![[target]]\n\nAfter the embed.\n");

        Process? process = null;
        try
        {
            var start = new ProcessStartInfo(SlateWindowsExe()) { UseShellExecute = false };
            ShellLaunch.ApplyDeviceState(start);
            start.ArgumentList.Add(vault);
            start.Environment["SLATE_CENSUS_INSTANCE_ID"] = "popover-modal-" + Guid.NewGuid().ToString("N");
            start.Environment["SLATE_LOG_DIR"] = logs;
            process = Process.Start(start) ?? throw new Xunit.Sdk.XunitException("Slate did not start.");
            if (!HasInteractiveDesktop(process, "popover-modal")) { return; }
            using var automation = new UIA3Automation();
            string log = Path.Combine(logs, "slate-windows.log");
            Window window = WaitForMainWindow(process, automation, log, TimeSpan.FromSeconds(30));
            window.SetForeground();
            _ = WaitForElement(window, "RightPaneLeaves", TimeSpan.FromSeconds(30));
            AutomationElement appMenu = WaitForElement(window, "AppMenu", TimeSpan.FromSeconds(10));
            Assert.True(appMenu.IsEnabled, "Premise: the menu bar's items read not enabled before the popover opened.");

            AutomationElement tree = WaitForElement(window, "FilesTree", TimeSpan.FromSeconds(10));
            WaitForTreeItemStartingWith(tree, automation, "source.md").Patterns.SelectionItem.Pattern.Select();
            AutomationElement editor = WaitForEditor(window, automation, "source.md editor", TimeSpan.FromSeconds(10));
            FocusTheEditor(window, editor);
            PlaceCaretAtText(editor, "![[target]]");
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_E);
            _ = WaitForElement(window, "EditorInteractionPopover", TimeSpan.FromSeconds(10));
            AutomationElement close = WaitForElement(window, "EditorPopoverClose", TimeSpan.FromSeconds(10));
            AssertEventuallyFocused(close, "Ctrl+E on the embed did not focus the popover's Close button.");
            Assert.True(
                SpinWait.SpinUntil(() => !appMenu.IsEnabled, TimeSpan.FromSeconds(10)),
                "The menu bar's items read enabled with the keys in the popover.");
            // The representative state: the popover open with the keys inside it.
            AssertItemNamesAreSpeakable(process, "editor-popover-modal");

            // The palette opens over the popover, and its Escape gives the keys back.
            ReassertForegroundForAChord(window);
            PressChord(VirtualKeyShort.CONTROL, VirtualKeyShort.SHIFT, VirtualKeyShort.KEY_P);
            AssertEventuallyFocused(
                WaitForElement(window, "CommandPaletteSearch", TimeSpan.FromSeconds(10)),
                "Ctrl+Shift+P from inside the popover did not open the palette over it.");
            PressKey(VirtualKeyShort.ESCAPE);
            AssertEventuallyFocused(close, "Escape from the palette did not give the keys back to the popover's Close button.");
            Assert.True(
                SpinWait.SpinUntil(() => !appMenu.IsEnabled, TimeSpan.FromSeconds(10)),
                "The menu bar's items read enabled with the keys back in the popover.");

            // Escape closes the popover, and the menu is on again.
            PressKey(VirtualKeyShort.ESCAPE);
            Assert.True(
                SpinWait.SpinUntil(
                    () => window.FindFirstDescendant(automation.ConditionFactory.ByAutomationId("EditorInteractionPopover")) is null,
                    TimeSpan.FromSeconds(10)),
                $"Escape did not close the popover. {FocusDiagnosis()}");
            Assert.True(
                SpinWait.SpinUntil(() => appMenu.IsEnabled, TimeSpan.FromSeconds(10)),
                "The menu bar's items read not enabled with the popover closed.");
        }
        catch (Exception)
        {
            PreserveEvidence(nameof(EditorPopover_IsModalWhileItHoldsTheKeys), logs);
            throw;
        }
        finally
        {
            try { process?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
