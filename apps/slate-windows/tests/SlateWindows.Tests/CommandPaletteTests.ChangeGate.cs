// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows.Input;
using SlateWindows.Commands;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>Plan 47 CB-46, 46-51b (#2190): the shell's keys during a change, in the shipped
/// window. The sidebar's change flag is set by name, as the sidebar's key facts set it, and the
/// workspace's gate is wired by name, as the lifecycle wires it, so these build on the code
/// before either exists and fail there on a premise.</summary>
public sealed partial class CommandPaletteTests
{
    private const BindingFlags ChangeGateMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Spec line 779: Ctrl+Shift+N inside a change says the wait line once and opens no
    /// picker, with the palette open and closed, and the palette stays as it was. Held (three
    /// presses with no release between, as the keyboard repeats), it still says it once. Red at
    /// the base on its premise, for the workspace has no gate to wire there; with the gate and
    /// without the window's hold check, a held chord says it three times.</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    public void CtrlShiftNDuringAChangeSaysWaitAndOpensNothing(bool paletteOpen, int presses) => RunSta(() =>
    {
        using var host = new ShippedShellHost();
        var workspaceHeard = new List<A11yEvent>();
        WorkspaceViewModel workspace = host.AttachWorkspace(workspaceHeard.Add, "note0.md");
        FilesSidebarViewModel sidebar = host.AttachFilesSidebar();
        PropertyInfo? gate = typeof(WorkspaceViewModel).GetProperty("ReportStructuralChangeBusy", ChangeGateMembers);
        Assert.True(gate is not null, "premise: the workspace has no change gate to wire.");
        gate.SetValue(workspace, (Func<bool>)sidebar.TryReportStructuralChangeBusy);
        if (paletteOpen)
        {
            host.Palette.Open();
            PumpedDispatcher.Drain();
        }

        Assert.True(host.Palette.IsOpen == paletteOpen, $"premise: the palette is open: {host.Palette.IsOpen}.");
        var handled = new List<bool>();
        RaiseTheChangeFlag(sidebar);
        try
        {
            for (int press = 0; press < presses; press++)
            {
                handled.Add(host.Press(host.Shell, Key.N, ModifierKeys.Control | ModifierKeys.Shift));
                PumpedDispatcher.Drain();
            }
        }
        finally
        {
            LowerTheChangeFlag(sidebar);
        }

        Assert.DoesNotContain(false, handled);
        Assert.Equal(1, WaitLinesIn(host.SidebarHeard) + WaitLinesIn(workspaceHeard) + WaitLinesIn(host.Heard));
        Assert.Null(workspace.TemplatePickerSheet);
        Assert.Equal(paletteOpen, host.Palette.IsOpen);
    });

    /// <summary>A held Enter on a palette row that refuses (New note's, inside a change) invokes
    /// it once: one refusal said, and the palette open. Each repeat invoked the row again, so a
    /// refused row said its refusal again at every repeat. Red at the base, where the hold said
    /// it seven times.</summary>
    [Fact]
    public void AHeldEnterOnARefusedPaletteRowSaysItsRefusalOnce() => RunSta(() =>
    {
        using var host = new ShippedShellHost(shown: true);
        FilesSidebarViewModel sidebar = host.AttachFilesSidebar();
        CommandPaletteViewModel palette = host.Palette;
        OpenThePaletteOnTheRow(host, ChordTable.Ids.NewNote);
        RaiseTheChangeFlag(sidebar);
        try
        {
            HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
            PumpedDispatcher.Drain();
        }
        finally
        {
            LowerTheChangeFlag(sidebar);
        }

        int refusals = host.Heard.OfType<A11yEvent.PaletteCommandUnavailable>().Count();
        Assert.True(refusals == 1, $"a held Enter on a refused row said its refusal {refusals} times");
        Assert.True(palette.IsOpen, "the palette closed on the refused row.");
    });

    /// <summary>With no change running, a held Enter on a palette row that is off (Save's, with
    /// no workspace) says why once, and the palette stays open. Each repeat invoked the row
    /// again, so its reason was said again at every repeat, which users meet today. Red at the
    /// base, where the hold said it seven times.</summary>
    [Fact]
    public void AHeldEnterOnAPaletteRowThatIsOffSaysWhyOnce() => RunSta(() =>
    {
        using var host = new ShippedShellHost(shown: true);
        CommandPaletteViewModel palette = host.Palette;
        OpenThePaletteOnTheRow(host, ChordTable.Ids.Save);
        Assert.True(
            SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.Save) is not null,
            "premise: Save's row is on with no workspace.");

        HeldKeys.Hold(host.Shell, Key.Enter, repeats: 6);
        PumpedDispatcher.Drain();

        int refusals = host.Heard.OfType<A11yEvent.PaletteCommandUnavailable>().Count();
        Assert.True(refusals == 1, $"a held Enter on a row that is off said why {refusals} times");
        Assert.True(palette.IsOpen, "the palette closed on the row that is off.");
    });

    /// <summary>Under NVDA a held Enter in the palette's search box comes as a key-down and a
    /// key-up for the press and for each repeat, the previous-key-state bit clear, so HeldKey
    /// reads each as a new press, as a text needs. On a row that is off (Save's, with no
    /// workspace) each one invoked the row again and said why again. Once an Enter has left the
    /// palette open on its row, one at a hold's pace does nothing. Red at the base, and with the
    /// repeat check alone, where the hold said why six times.</summary>
    [Fact]
    public void AnEnterHeldUnderNvdaOnAPaletteRowThatIsOffSaysWhyOnce() => RunSta(() =>
    {
        using var host = new ShippedShellHost(shown: true);
        CommandPaletteViewModel palette = host.Palette;
        OpenThePaletteOnTheRow(host, ChordTable.Ids.Save);
        Assert.True(
            SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.Save) is not null,
            "premise: Save's row is on with no workspace.");
        using var keys = new TimedKeys(host.Shell);

        keys.Pair(0);
        keys.Pairs(516, 5);

        int refusals = host.Heard.OfType<A11yEvent.PaletteCommandUnavailable>().Count();
        Assert.True(refusals == 1, $"an Enter held under NVDA on a row that is off said why {refusals} times");
        Assert.True(palette.IsOpen, "the palette closed on the row that is off.");
    });

    /// <summary>The guard: a second Enter on that row, sent as NVDA sends a press and slower
    /// than a hold's pace, is a new press and says why again. A fence that held every Enter
    /// after one that left the palette open would say it once.</summary>
    [Fact]
    public void ASecondEnterSlowerThanAHoldOnAPaletteRowThatIsOffSaysWhyAgain() => RunSta(() =>
    {
        using var host = new ShippedShellHost(shown: true);
        CommandPaletteViewModel palette = host.Palette;
        OpenThePaletteOnTheRow(host, ChordTable.Ids.Save);
        Assert.True(
            SlateCommandRegistrar.DisabledReason(host.Lifecycle, ChordTable.Ids.Save) is not null,
            "premise: Save's row is on with no workspace.");
        using var keys = new TimedKeys(host.Shell);
        keys.Pair(0);
        Assert.True(
            host.Heard.OfType<A11yEvent.PaletteCommandUnavailable>().Count() == 1,
            "premise: the first press did not say why once.");

        keys.Pair(1516);

        int refusals = host.Heard.OfType<A11yEvent.PaletteCommandUnavailable>().Count();
        Assert.True(refusals == 2, $"two presses on a row that is off, the second slower than a hold, said why {refusals} times");
        Assert.True(palette.IsOpen, "the palette closed on the row that is off.");
    });

    /// <summary>Under NVDA a held Enter on a row that opens choices (Switch Theme's) opened
    /// them at its press, and the next pair, at a hold's pace, chose the choice they open on,
    /// the current theme, and closed the palette at once. Once an Enter has left a row selected
    /// in the open palette, one at a hold's pace on that row does nothing, so the choices stay
    /// open and nothing is chosen. Red at the base, and with a fence that holds only the row the
    /// Enter was pressed on, where the second pair chose the current theme and closed the
    /// palette.</summary>
    [Fact]
    public void AnEnterHeldUnderNvdaOnARowWithChoicesOpensThemAndChoosesNothing() => RunSta(() =>
    {
        using var host = new ShippedShellHost(shown: true);
        CommandPaletteViewModel palette = host.Palette;
        host.Lifecycle.ThemePreference = new ThemePreference(new AppPreferencesStore(Path.Combine(host.VaultRoot, "preferences.json")), _ => { });
        var spoken = new List<A11yEvent>();
        (typeof(VaultLifecycleViewModel).GetField("_announce", ChangeGateMembers)
            ?? throw new InvalidOperationException("VaultLifecycleViewModel._announce is gone"))
            .SetValue(host.Lifecycle, (Action<A11yEvent>)spoken.Add);
        OpenThePaletteOnTheRow(host, ChordTable.Ids.SwitchTheme);
        using var keys = new TimedKeys(host.Shell);
        keys.Pair(0);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !palette.IsRankPending && palette.SelectedRow is { IsChoice: true }),
            "premise: the first Enter opened no choices.");
        Assert.True(
            palette.SelectedId == host.Lifecycle.ThemePreference.Current,
            $"premise: the choices opened on {palette.SelectedId}, not on the current theme.");

        keys.Pairs(516, 5);

        int chosen = spoken.OfType<A11yEvent.ThemeChosen>().Count();
        Assert.True(chosen == 0, $"an Enter held under NVDA on Switch Theme chose a theme {chosen} times");
        Assert.True(palette.IsOpen && palette.SelectedRow is { IsChoice: true }, "the held Enter closed the choices.");
    });

    /// <summary>The palette open with <paramref name="id"/>'s row selected, the window active,
    /// the keys in the palette's search box, and nothing heard yet.</summary>
    private static void OpenThePaletteOnTheRow(ShippedShellHost host, string id)
    {
        CommandPaletteViewModel palette = host.Palette;
        palette.Open();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !palette.IsRankPending && palette.Rows.Count > 0),
            "premise: the palette's rows never published.");
        palette.Select(Assert.Single(palette.Rows, row => row.Id == id));
        _ = host.Shell.Activate();
        PumpedDispatcher.Drain();
        Assert.True(
            host.Shell.CommandPaletteSearchTextBox.Focus() && host.Shell.CommandPaletteSearchTextBox.IsKeyboardFocused,
            $"keyboard premise: the palette's search box could not take the keys (they are on {Keyboard.FocusedElement}).");
        host.Heard.Clear();
    }

    /// <summary>Sets the sidebar's change flag by name. While it stands the change gate says
    /// wait.</summary>
    private static void RaiseTheChangeFlag(FilesSidebarViewModel sidebar)
    {
        MethodInfo? set = typeof(FilesSidebarViewModel).GetProperty("IsStructuralChangeRunning", ChangeGateMembers)?.GetSetMethod(nonPublic: true);
        Assert.True(set is not null, "premise: the sidebar has no change flag to set.");
        _ = set.Invoke(sidebar, [true]);
        Assert.True(sidebar.IsStructuralChangeRunning, "premise: the change flag did not stand.");
    }

    /// <summary>Clears the change flag in a fact's finally.</summary>
    private static void LowerTheChangeFlag(FilesSidebarViewModel sidebar) =>
        _ = typeof(FilesSidebarViewModel).GetProperty("IsStructuralChangeRunning", ChangeGateMembers)?.GetSetMethod(nonPublic: true)?.Invoke(sidebar, [false]);

    /// <summary>How many of <paramref name="heard"/> are the wait line.</summary>
    private static int WaitLinesIn(IEnumerable<A11yEvent> heard) =>
        heard.Count(item => SlateUniffiMethods.A11yRender(item).Text == SlateCommandRegistrar.StructuralMutationBusyReason);
}
