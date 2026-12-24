// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Templates;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46, PR 46-17b (finding 7080803604.8): the template flow's held-Enter fence asks
/// the keyboard whether Enter is held down (<see cref="HeldKey.IsRepeating"/>: the previous
/// key state of the key's own WM_KEYDOWN), not WPF's guess at a repeat
/// (<see cref="KeyEventArgs.IsRepeat"/>), which any key-up ends. The keys come as the keyboard
/// sends them (<see cref="HeldKeys"/>), on the shipped window.
/// </summary>
public sealed class TemplateFlowHeldEnterTests
{
    /// <summary>Shift+Enter held on the flow's prompt field, and Shift let go while Enter is
    /// still down. By the keyboard's own account Enter is still held, so its repeats take no
    /// step, before Shift is let go and after: the flow stays on its prompts, the keys on the
    /// field. On main WPF took the first repeat after Shift's key-up for a new press, and the
    /// fence let it through to Next. BulkRenameKeysTests'
    /// AHeldEnterStaysHeldWhenAnotherKeyIsLetGo, for the template flow.</summary>
    [Fact]
    public void AHeldEnterStaysHeldWhenAnotherKeyIsLetGo() => RunSta(() =>
    {
        using var host = new ShownShell(("note.md", "# Note\n"), ("Templates/Meeting.md", "# {{prompt:Topic}}\n"));
        TemplateFlowViewModel flow = OpenTheFlow(host);
        Assert.True(flow.IsPromptStep, $"premise: the flow opened on its {flow.Step} step, not its prompts");
        TextBox field = Assert.IsType<TextBox>(Keyboard.FocusedElement);
        Assert.True(host.Shell.TemplateFlowOverlay.IsKeyboardFocusWithin, "premise: the prompt field holding the keys is not the flow's");

        // The flow's keys take no step with Shift down, which Keyboard.Modifiers reads from
        // the thread's key state; a posted key leaves that state as it was.
        CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Shift, () =>
        {
            HeldKeys.Down(host.Shell, Key.LeftShift, held: false);
            HeldKeys.Down(host.Shell, Key.Enter, held: false);
            HeldKeys.Down(host.Shell, Key.Enter, held: true);
        });
        Assert.True(flow.IsPromptStep, $"premise: Shift+Enter took the flow to its {flow.Step} step");
        HeldKeys.Up(host.Shell, Key.LeftShift);
        HeldKeys.Down(host.Shell, Key.Enter, held: true);
        HeldKeys.Down(host.Shell, Key.Enter, held: true);
        HeldKeys.Up(host.Shell, Key.Enter);
        host.Settle();

        Assert.Same(flow, host.Workspace.TemplateFlowSheet);
        Assert.True(flow.IsPromptStep, $"a held Enter's repeats after Shift was let go took the flow to its {flow.Step} step");
        Assert.True(ReferenceEquals(field, Keyboard.FocusedElement), $"the keys moved off the prompt field to {Keyboard.FocusedElement?.ToString() ?? "nothing"}");
    });

    /// <summary>The template picker over the empty pane, then its one row activated: the flow
    /// open, the keys on its first stop.</summary>
    private static TemplateFlowViewModel OpenTheFlow(ShownShell host)
    {
        host.Shell.Activate();
        host.Settle();
        host.Workspace.NewFromTemplateCommand.Execute(null);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Workspace.TemplatePickerSheet is { Rows.Count: 1 }, TimeSpan.FromSeconds(10)),
            "premise: the template picker never listed its one template");
        host.Settle();
        TemplatePickerViewModel picker = host.Workspace.TemplatePickerSheet!;
        picker.ActivateCommand.Execute(Assert.Single(picker.Rows));
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Workspace.TemplateFlowSheet is not null && host.Shell.TemplateFlowOverlay.IsKeyboardFocusWithin, TimeSpan.FromSeconds(10)),
            $"premise: the flow never opened with the keys (they are on {Keyboard.FocusedElement?.ToString() ?? "nothing"})");
        host.Settle();
        return host.Workspace.TemplateFlowSheet!;
    }

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(90), "STA test body timed out.");
}
