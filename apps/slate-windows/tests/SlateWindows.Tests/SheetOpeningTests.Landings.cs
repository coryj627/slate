// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SlateWindows.FileManagement;
using SlateWindows.Templates;
using A11yEvent = uniffi.slate_uniffi.A11yEvent;
using A11yPriority = uniffi.slate_uniffi.A11yPriority;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-17b PR 2 (#1866): the red team's finds on the sheets' same-turn landing. A
/// sheet takes the keys from wherever they are in the window, not only from the workspace,
/// the welcome view and the menu; a sheet that opens beneath another waits until it is the
/// topmost; a sheet that opens or holds the keys while the window is away has them when the
/// window comes back; a sheet holding the keys itself is never forwarded to the element its
/// scope remembers from an earlier opening; and the fallback landing never selects again what
/// the reader typed after the first.
/// </summary>
public sealed partial class SheetOpeningTests
{
    /// <summary>The keys in the palette's field, which the template route dismisses before
    /// the picker opens (Quick Open and search take the same route); on the status bar; on
    /// the menu bar. With every stop in the sheet refusing them in the turn it opens, the
    /// sheet itself holds them by the end of that turn, so nothing they were on, or that WPF
    /// would hand them up to, takes a key meanwhile; then its landing gives a stop the
    /// keys.</summary>
    [Theory]
    [InlineData("PaletteField")]
    [InlineData("StatusBar")]
    [InlineData("MenuBar")]
    [InlineData("OpenMenuItem")]
    public void ASheetTakesTheKeysFromWhereverTheyAreInTheWindow(string holder) => RunSta(() =>
    {
        Sheet sheet = SheetOf(holder is "PaletteField"
            ? nameof(WorkspaceViewModel.TemplatePickerSheet)
            : nameof(VaultLifecycleViewModel.SettingsSheet));
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.Shell.Activate();
        bench.Host.Settle();
        switch (holder)
        {
            case "PaletteField":
                bench.Host.Lifecycle.Palette.Open();
                bench.Host.Settle();
                Assert.Same(bench.Shell.CommandPaletteSearchTextBox, Keyboard.FocusedElement);
                break;
            case "StatusBar":
                Assert.True(bench.Host.Land(ShellRegionKind.StatusBar), $"keyboard premise: the status bar refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
                bench.Host.Settle();
                break;
            case "OpenMenuItem":
                // The red team on PR 2's diff, F10: an item of the open Slate menu, in its popup.
                MenuItem top = bench.Shell.MainMenu.Items.OfType<MenuItem>().First();
                top.IsSubmenuOpen = true;
                bench.Host.Settle();
                MenuItem item = top.Items.OfType<MenuItem>().FirstOrDefault(candidate => candidate.IsEnabled && candidate.IsVisible)
                    ?? KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu("no item of the open menu is on screen");
                KeysFirstRecorder.TakeTheMenuKeys(item);
                bench.Host.Settle();
                break;
            default:
                KeysFirstRecorder.TakeTheMenuKeys(bench.Shell.MainMenu.Items.OfType<MenuItem>().First());
                bench.Host.Settle();
                break;
        }

        IInputElement before = Keyboard.FocusedElement;
        FrameworkElement overlay = bench.Overlay(sheet);
        IInputElement? inTheTurn = bench.OpenAndReadTheKeysInThatTurn(sheet, endAtTheRead: RefuseTheKeysInside(overlay));

        Assert.True(
            ReferenceEquals(overlay, inTheTurn),
            $"in the turn {sheet.Token} opened from {holder}, with its stops refusing the keys, they were on {Describe(inTheTurn)}, not on the sheet itself; before it opened they were on {Describe(before)}");
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(sheet.Surface, bench.Shell.OpenModalSurface);
        Assert.True(
            Keyboard.FocusedElement is UIElement landed && !ReferenceEquals(landed, overlay) && KeysFirstRecorder.TheKeysAreIn(overlay),
            $"once its stops could take the keys, {sheet.Token}'s landing left them on {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>Files Citing presents when its lookup lands, with no admission, so it can
    /// arrive while Settings is open above it: it leaves the keys in Settings and takes them
    /// on its Close only once Settings has closed.</summary>
    [Fact]
    public void ASheetPresentedBeneathAnotherWaitsUntilItIsTopmost() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.LoadTheBibliography();
        bench.Shell.Activate();
        bench.Host.Settle();
        Assert.True(bench.Host.Land(ShellRegionKind.Editor), $"keyboard premise: the editor refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        bench.Host.Settle();

        using var held = new HeldWork(hook => bench.Workspace.FilesCitingInterleaveForTests = hook);
        bench.Workspace.OpenFilesCiting("knuth1984");
        held.WaitUntilEntered();
        bench.Host.Lifecycle.OpenSettingsCommand.Execute(null);
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.Settings, bench.Shell.OpenModalSurface);
        IInputElement inSettings = Keyboard.FocusedElement;
        Assert.True(KeysFirstRecorder.TheKeysAreIn(bench.Shell.SettingsOverlay), $"premise: Settings holds the keys (they are on {Describe(inSettings)})");

        held.Release();
        held.AssertHeldUntilReleased();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => bench.Workspace.FilesCiting is not null, TimeSpan.FromSeconds(15)),
            "Files Citing never presented");
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.Settings, bench.Shell.OpenModalSurface);
        Assert.True(
            ReferenceEquals(inSettings, Keyboard.FocusedElement),
            $"Files Citing, presented beneath Settings, moved the keys from {Describe(inSettings)} to {Describe(Keyboard.FocusedElement)}");

        bench.Host.Lifecycle.CloseSettings();
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.FilesCiting, bench.Shell.OpenModalSurface);
        Assert.True(
            ReferenceEquals(bench.Shell.FilesCitingCloseButton, Keyboard.FocusedElement),
            $"once Settings closed over Files Citing the keys were on {Describe(Keyboard.FocusedElement)}, not on its Close");
    });

    /// <summary>#2093: a pane boundary's landing is queued, and a sheet that opens before it
    /// runs owns the keys. Ctrl+Alt+Left's Files landing, with Settings opened in the same
    /// turn, leaves the keys in Settings; on main it took them to the Files region beneath
    /// the sheet, and Settings' own late landing took them back. The control, with no sheet,
    /// shows the landing does move the keys to the Files region.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheFilesBoundaryLandingLandsUnlessASheetOpenedFirst(bool sheet) => RunSta(() =>
    {
        using var bench = new Bench();
        bench.Host.RelayFocusBoundaries();
        bench.OpenTheTab(Note);
        bench.Shell.Activate();
        bench.Host.Settle();
        Assert.True(bench.Host.Land(ShellRegionKind.Editor), $"keyboard premise: the editor refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        bench.Host.Settle();
        Assert.False(bench.Shell.FilesPaneBorder.IsKeyboardFocusWithin, "premise: the keys are in the Files region before the chord");
        List<IInputElement> changes = bench.Host.RecordFocusChanges();

        bench.Workspace.FocusDirectionalPane("horizontal", -1);
        if (!sheet)
        {
            bench.Host.Settle();
            bench.Host.Settle();
            Assert.True(bench.Shell.FilesPaneBorder.IsKeyboardFocusWithin, $"with no sheet the Files boundary's landing left the keys on {Describe(Keyboard.FocusedElement)}");
            return;
        }

        bench.Host.Lifecycle.OpenSettingsCommand.Execute(null);
        int opened = changes.Count;
        Assert.Equal(ModalSurface.Settings, bench.Shell.OpenModalSurface);
        Assert.True(KeysFirstRecorder.TheKeysAreIn(bench.Shell.SettingsOverlay), $"premise: Settings took no keys in the turn it opened (they are on {Describe(Keyboard.FocusedElement)})");
        bench.Host.Settle();
        bench.Host.Settle();

        AssertTheKeysStayedIn(bench.Shell.SettingsOverlay, changes.Skip(opened), "the Files boundary's queued landing");
    });

    /// <summary>#2093: the graph inspector's boundary lands in two steps, the second queued
    /// after the layout pass. Settings opening between them owns the keys: the second step
    /// stands down too, where on main it took the keys to the inspector's first stop beneath
    /// the sheet. The control, with no sheet, shows the second step does move the keys into
    /// the inspector.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheInspectorsLaterBoundaryStepLandsUnlessASheetOpenedFirst(bool sheet) => RunSta(() =>
    {
        using var bench = new Bench();
        bench.Host.RelayFocusBoundaries();
        bench.Workspace.OpenGraph();
        var graph = bench.Workspace.GraphDocument!;
        PumpedDispatcher.PumpUntilDrained(graph.WhenAllWorkDrained());
        bench.Host.Settle();
        bench.Shell.Activate();
        bench.Host.Settle();
        List<IInputElement> changes = bench.Host.RecordFocusChanges();
        int opened = -1;

        bench.Workspace.ToggleGraphInspector();
        // Behind the boundary's first step, at its priority: Settings opens once that step
        // has queued the inspector's landing, before the landing runs.
        _ = Dispatcher.CurrentDispatcher.InvokeAsync(
            () =>
            {
                if (sheet)
                {
                    bench.Host.Lifecycle.OpenSettingsCommand.Execute(null);
                }

                opened = changes.Count;
            },
            DispatcherPriority.Normal);
        bench.Host.Settle();
        bench.Host.Settle();

        Assert.True(bench.Workspace.IsGraphInspectorShown, "premise: the inspector is not the shown leaf");
        Assert.True(opened >= 0, "the step behind the boundary's first never ran");
        if (!sheet)
        {
            Assert.True(
                bench.Shell.GraphInspectorSurface.IsKeyboardFocusWithin,
                $"with no sheet the inspector's boundary landing left the keys on {Describe(Keyboard.FocusedElement)}");
            return;
        }

        Assert.Equal(ModalSurface.Settings, bench.Shell.OpenModalSurface);
        AssertTheKeysStayedIn(bench.Shell.SettingsOverlay, changes.Skip(opened), "the inspector's queued boundary landing");
    });

    /// <summary>Every place the keys went after <paramref name="sheet"/> opened is inside it,
    /// and they are in it now.</summary>
    private static void AssertTheKeysStayedIn(FrameworkElement sheet, IEnumerable<IInputElement> since, string what)
    {
        IInputElement[] moves = since.ToArray();
        Assert.True(
            moves.All(move => move is DependencyObject element && (ReferenceEquals(element, sheet) || sheet.IsAncestorOf(element))),
            $"{what} moved the keys out of the open sheet: {string.Join(" -> ", moves.Select(Describe))}");
        Assert.True(KeysFirstRecorder.TheKeysAreIn(sheet), $"with the sheet open and settled the keys are on {Describe(Keyboard.FocusedElement)}");
    }

    /// <summary>Files Citing presents while the window is away (the reader switched to
    /// another window while the lookup ran): when the window comes back the keys are in the
    /// sheet, not on what held them under it before.</summary>
    [Fact]
    public void ASheetPresentedWhileTheWindowIsAwayHasTheKeysWhenItComesBack() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.LoadTheBibliography();
        bench.Shell.Activate();
        bench.Host.Settle();
        Assert.True(bench.Host.Land(ShellRegionKind.Editor), $"keyboard premise: the editor refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        bench.Host.Settle();

        using var held = new HeldWork(hook => bench.Workspace.FilesCitingInterleaveForTests = hook);
        bench.Workspace.OpenFilesCiting("knuth1984");
        held.WaitUntilEntered();
        WindowActivation.GoAway(bench.Shell);
        held.Release();
        held.AssertHeldUntilReleased();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => bench.Workspace.FilesCiting is not null, TimeSpan.FromSeconds(15)),
            "Files Citing never presented");
        bench.Host.Settle();
        WindowActivation.ComeBack(bench.Shell);
        bench.Host.Settle();
        bench.Host.Settle();

        Assert.Equal(ModalSurface.FilesCiting, bench.Shell.OpenModalSurface);
        Assert.True(
            KeysFirstRecorder.TheKeysAreIn(bench.Shell.FilesCitingOverlay),
            $"Files Citing presented while the window was away; on its return the keys are on {Describe(Keyboard.FocusedElement)}, outside it");
    });

    /// <summary>Settings holding the keys itself, its stops refusing them, when the window
    /// goes away: when it comes back, and its stops can take the keys again, they are in
    /// Settings.</summary>
    [Fact]
    public void ASheetHoldingTheKeysItselfHasThemWhenTheWindowComesBack() => RunSta(() =>
    {
        Sheet sheet = SheetOf(nameof(VaultLifecycleViewModel.SettingsSheet));
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.Shell.Activate();
        bench.Host.Settle();
        Assert.True(bench.Host.Land(ShellRegionKind.Editor), $"keyboard premise: the editor refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        bench.Host.Settle();
        FrameworkElement overlay = bench.Overlay(sheet);
        using (RefuseTheKeysInside(overlay))
        {
            IInputElement? inTheTurn = bench.OpenAndReadTheKeysInThatTurn(sheet);
            Assert.True(ReferenceEquals(overlay, inTheTurn), $"premise: in the turn Settings opened the keys were on {Describe(inTheTurn)}, not on Settings itself");
            WindowActivation.GoAway(bench.Shell);
            bench.Host.Settle();
        }

        WindowActivation.ComeBack(bench.Shell);
        bench.Host.Settle();
        bench.Host.Settle();

        Assert.Equal(ModalSurface.Settings, bench.Shell.OpenModalSurface);
        Assert.True(
            Keyboard.FocusedElement is UIElement landed && !ReferenceEquals(landed, overlay) && KeysFirstRecorder.TheKeysAreIn(overlay),
            $"Settings held the keys itself as the window went away; on its return they are on {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>The template picker remembers Cancel when it is left from there. Opened
    /// again by Enter on its launcher row it holds the keys while it loads, and its scope
    /// would hand a request for the sheet on to Cancel: Cancel never holds the keys on the
    /// way to the list.</summary>
    [Fact]
    public void ThePickerLeftFromItsCancelDoesNotLandThereWhenItOpensAgain() => RunSta(() =>
    {
        using var host = new ShownShell(("note.md", "# Note\n"), ("Templates/Meeting.md", "# Meeting\n"));
        host.Settle();
        Button row = LauncherRow(host, "EmptyPaneNewFromTemplate");
        host.Shell.Activate();
        host.Settle();
        TakeTheKeys(row);
        Press(host, Key.Enter);
        host.Settle();
        host.Settle();
        Button cancel = host.Shell.TemplatePickerCancelButton;
        TakeTheKeys(cancel);
        Press(host, Key.Escape);
        host.Settle();
        host.Settle();
        Assert.Null(host.Workspace.TemplatePickerSheet);
        Assert.Same(cancel, FocusManager.GetFocusedElement(host.Shell.TemplatePickerOverlay));
        TakeTheKeys(row);
        int onCancel = 0;
        void Counted(object sender, KeyboardFocusChangedEventArgs e) => onCancel++;
        cancel.GotKeyboardFocus += Counted;

        Press(host, Key.Enter);
        host.Settle();
        host.Settle();

        TemplatePickerViewModel picker = Assert.IsType<TemplatePickerViewModel>(host.Workspace.TemplatePickerSheet);
        Assert.Equal(TemplatePickerState.Available, picker.State);
        Assert.Equal(0, onCancel);
        Assert.True(
            Keyboard.FocusedElement is ListBoxItem item && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), host.Shell.TemplatePickerList),
            $"the picker opened again holds the keys on {Describe(Keyboard.FocusedElement)}, not on a row of its list");
    });

    /// <summary>The NVDA spot on PR 2's head (A1): Enter on the launcher's New Note from
    /// Template… row still said "unavailable". The picker opens loading, so the sheet held
    /// the keys for an instant before its list, filled in the same call, took them; NVDA
    /// ignores a focus event for an element that no longer has the keys when it reads it,
    /// kept the row as its focus, and spoke the row going off. The keys go from the row
    /// straight to the picker's row, with nothing in between.</summary>
    [Fact]
    public void ThePickerTakesTheKeysStraightFromItsLauncherRowToItsList() => RunSta(() =>
    {
        using var host = new ShownShell(("note.md", "# Note\n"), ("Templates/Meeting.md", "# Meeting\n"));
        host.Settle();
        Button row = LauncherRow(host, "EmptyPaneNewFromTemplate");
        host.Shell.Activate();
        host.Settle();
        TakeTheKeys(row);
        List<string> landings = [];
        void Landed(object sender, KeyboardFocusChangedEventArgs e) => landings.Add(Describe(e.NewFocus));
        var handler = new KeyboardFocusChangedEventHandler(Landed);
        host.Shell.AddHandler(Keyboard.GotKeyboardFocusEvent, handler, handledEventsToo: true);

        Press(host, Key.Enter);
        host.Settle();
        host.Settle();
        host.Shell.RemoveHandler(Keyboard.GotKeyboardFocusEvent, handler);

        TemplatePickerViewModel picker = Assert.IsType<TemplatePickerViewModel>(host.Workspace.TemplatePickerSheet);
        Assert.Equal(TemplatePickerState.Available, picker.State);
        Assert.True(
            Keyboard.FocusedElement is ListBoxItem item && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), host.Shell.TemplatePickerList),
            $"the picker holds the keys on {Describe(Keyboard.FocusedElement)}, not on a row of its list");
        Assert.True(
            landings.Count == 1,
            $"from the launcher row the keys went to {string.Join(", then ", landings)}, not straight to the picker's row");
    });

    /// <summary>The template flow's name box takes the keys with its seed selected in the
    /// turn the flow opens, so what the reader types first replaces the seed; the fallback
    /// landing then finds the keys on the box and selects nothing again, so the next letter
    /// is added, not typed over what came before (#1867's round 6, for a sheet).</summary>
    [Fact]
    public void TextTypedAfterTheFlowsLandingIsNotSelectedByASecondOne() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.Shell.Activate();
        bench.Host.Settle();
        bench.Workspace.NewFromTemplateCommand.Execute(null);
        bench.Host.Settle();
        bench.Host.Settle();
        TemplatePickerViewModel picker = Assert.IsType<TemplatePickerViewModel>(bench.Workspace.TemplatePickerSheet);
        picker.ActivateCommand.Execute(Assert.Single(picker.Rows));
        TextBox name = bench.Shell.TemplateFlowNameTextBox;

        Type(name, "x");
        bench.Host.Settle();
        bench.Host.Settle();
        Type(name, "y");

        Assert.Equal(ModalSurface.TemplateFlow, bench.Shell.OpenModalSurface);
        Assert.Equal("xy", name.Text);
    });

    /// <summary>The red team on PR 2's diff, F1: Files Citing presented beneath the dashboard
    /// editor waits; when the editor closes, Files Citing lands its Close, and the editor's
    /// own restore, whose token is the editor's text behind both, gives way to it: the keys
    /// rest in Files Citing, and Escape closes it.</summary>
    [Fact]
    public void ASheetClosedOverAWaitingSheetNeverRestoresBeneathIt() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.LoadTheBibliography();
        bench.Shell.Activate();
        bench.Host.Settle();
        Assert.True(bench.Host.Land(ShellRegionKind.Editor), $"keyboard premise: the editor refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        bench.Host.Settle();

        using var held = new HeldWork(hook => bench.Workspace.FilesCitingInterleaveForTests = hook);
        bench.Workspace.OpenFilesCiting("knuth1984");
        held.WaitUntilEntered();
        bench.Workspace.OpenDashboardEditor(null);
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.DashboardEditor, bench.Shell.OpenModalSurface);
        held.Release();
        held.AssertHeldUntilReleased();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => bench.Workspace.FilesCiting is not null, TimeSpan.FromSeconds(15)),
            "Files Citing never presented");
        bench.Host.Settle();
        Assert.Equal(ModalSurface.DashboardEditor, bench.Shell.OpenModalSurface);
        Assert.True(KeysFirstRecorder.TheKeysAreIn(bench.Shell.DashboardEditorOverlay), $"premise: the dashboard editor holds the keys (they are on {Describe(Keyboard.FocusedElement)})");

        List<string> outside = LandingsOutside(bench.Shell, bench.Shell.FilesCitingOverlay, out Action stop);
        bench.Workspace.CloseDashboardEditor();
        bench.Host.Settle();
        bench.Host.Settle();
        stop();

        Assert.Equal(ModalSurface.FilesCiting, bench.Shell.OpenModalSurface);
        Assert.True(outside.Count == 0, $"as the dashboard editor closed over Files Citing the keys went to {string.Join(", ", outside)}, behind it");
        Assert.True(
            ReferenceEquals(bench.Shell.FilesCitingCloseButton, Keyboard.FocusedElement),
            $"once the dashboard editor closed over Files Citing the keys rested on {Describe(Keyboard.FocusedElement)}, not on its Close");
        Press(bench.Host, Key.Escape);
        bench.Host.Settle();
        Assert.Null(bench.Workspace.FilesCiting);
    });

    /// <summary>The red team on PR 2's diff, F1: Files Citing presented over the citation
    /// details sheet takes the keys; closed, its restore, whose token is outside the details
    /// sheet, gives way to the details sheet, which is still open.</summary>
    [Fact]
    public void ACitationSheetClosedOverTheDetailsSheetLandsBackInIt() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.LoadTheBibliography();
        bench.Shell.Activate();
        bench.Host.Settle();
        Assert.True(bench.Host.Land(ShellRegionKind.Editor), $"keyboard premise: the editor refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        bench.Host.Settle();

        using var held = new HeldWork(hook => bench.Workspace.FilesCitingInterleaveForTests = hook);
        bench.Workspace.OpenFilesCiting("knuth1984");
        held.WaitUntilEntered();
        bench.Workspace.OpenEntryDetails(bench.Workspace.Bibliography.Entries[0].Entry);
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.CitationDetails, bench.Shell.OpenModalSurface);
        held.Release();
        held.AssertHeldUntilReleased();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => bench.Workspace.FilesCiting is not null, TimeSpan.FromSeconds(15)),
            "Files Citing never presented");
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.FilesCiting, bench.Shell.OpenModalSurface);
        Assert.True(KeysFirstRecorder.TheKeysAreIn(bench.Shell.FilesCitingOverlay), $"premise: Files Citing holds the keys (they are on {Describe(Keyboard.FocusedElement)})");

        List<string> outside = LandingsOutside(bench.Shell, bench.Shell.CitationDetailsOverlay, out Action stop);
        Press(bench.Host, Key.Escape);
        bench.Host.Settle();
        bench.Host.Settle();
        stop();

        Assert.Equal(ModalSurface.CitationDetails, bench.Shell.OpenModalSurface);
        Assert.True(outside.Count == 0, $"as Files Citing closed over the details sheet the keys went to {string.Join(", ", outside)}, behind it");
        Assert.True(
            KeysFirstRecorder.TheKeysAreIn(bench.Shell.CitationDetailsOverlay),
            $"once Files Citing closed over the details sheet the keys rested on {Describe(Keyboard.FocusedElement)}, outside it");
    });

    /// <summary>The red team on PR 2's diff, F1's mirror, and the merge judge's minor 1: the
    /// card editor has no restore of its own. Presented over Move To (a card's editor arriving
    /// while Move To is open) and closed with the keys in it, it would leave them to WPF,
    /// which hands them to the window's own element beneath Move To; Move To lands them in
    /// the close's own notification, so they never rest beneath it.</summary>
    [Fact]
    public void ASheetWithNoRestoreClosedOverAnotherLandsTheOneLeftOnTop() => RunSta(() =>
    {
        using var bench = new Bench();
        OpenTheCardEditorOverMoveTo(bench);

        List<string> outside = LandingsOutside(bench.Shell, bench.Shell.MoveToOverlay, out Action stop);
        bench.Workspace.CloseCanvasCardEditor();
        bench.Host.Settle();
        bench.Host.Settle();
        stop();

        Assert.Equal(ModalSurface.MoveTo, bench.Shell.OpenModalSurface);
        Assert.True(outside.Count == 0, $"as the card editor closed over Move To the keys went to {string.Join(", ", outside)}, beneath it");
        Assert.True(
            KeysFirstRecorder.TheKeysAreIn(bench.Shell.MoveToOverlay),
            $"once the card editor closed over Move To the keys rested on {Describe(Keyboard.FocusedElement)}, outside it");
    });

    /// <summary>The merge judge's minor 1: a key queued as the card editor closes over Move To
    /// (the reader's second Escape) reaches Move To, whose route closes it, and not what lay
    /// beneath it. WPF's re-evaluation and every key already queued run at Input, ahead of a
    /// landing queued below it.</summary>
    [Fact]
    public void AKeyQueuedAsASheetClosesOverAnotherReachesTheOneLeftOnTop() => RunSta(() =>
    {
        using var bench = new Bench();
        OpenTheCardEditorOverMoveTo(bench);

        bench.Workspace.CloseCanvasCardEditor();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Input);
        Press(bench.Host, Key.Escape);
        bench.Host.Settle();
        bench.Host.Settle();

        Assert.Null(bench.Shell.OpenModalSurface);
        Assert.Null(bench.Sidebar!.MoveToSheet);
    });

    /// <summary>The merge judge's minor 2: Bulk Rename closed beneath Files Citing (its close
    /// settles while Files Citing, presented from its own lookup, is on top) gives way to Files
    /// Citing: its restore never lands the note behind both.</summary>
    [Fact]
    public void APropertySheetClosedBeneathAnotherNeverRestoresBeneathIt() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.LoadTheBibliography();
        bench.Shell.Activate();
        bench.Host.Settle();
        Assert.True(bench.Host.Land(ShellRegionKind.Editor), $"keyboard premise: the editor refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        bench.Host.Settle();

        using var held = new HeldWork(hook => bench.Workspace.FilesCitingInterleaveForTests = hook);
        bench.Workspace.OpenFilesCiting("knuth1984");
        held.WaitUntilEntered();
        bench.Workspace.OpenBulkRenameSheetCommand.Execute(null);
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.BulkRename, bench.Shell.OpenModalSurface);
        held.Release();
        held.AssertHeldUntilReleased();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => bench.Workspace.FilesCiting is not null, TimeSpan.FromSeconds(15)),
            "Files Citing never presented");
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.FilesCiting, bench.Shell.OpenModalSurface);
        Assert.True(KeysFirstRecorder.TheKeysAreIn(bench.Shell.FilesCitingOverlay), $"premise: Files Citing holds the keys (they are on {Describe(Keyboard.FocusedElement)})");

        List<string> outside = LandingsOutside(bench.Shell, bench.Shell.FilesCitingOverlay, out Action stop);
        bench.Workspace.CloseBulkRenameSheetCommand.Execute(null);
        bench.Host.Settle();
        bench.Host.Settle();
        stop();

        Assert.Null(bench.Workspace.BulkRenameSheet);
        Assert.Equal(ModalSurface.FilesCiting, bench.Shell.OpenModalSurface);
        Assert.True(outside.Count == 0, $"as Bulk Rename closed beneath Files Citing the keys went to {string.Join(", ", outside)}, behind it");
    });

    /// <summary>The merge judge's nit: the window comes back to Settings with the control the
    /// reader left gone (collapsed while the window was away): the keys go to Settings' own
    /// stop, its categories' row, never to its first focusable element, Close.</summary>
    [Fact]
    public void TheWindowsReturnWithTheLeftStopGoneLandsTheSheetsOwnStop() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.Shell.Activate();
        bench.Host.Settle();
        bench.Host.Lifecycle.OpenSettingsCommand.Execute(null);
        bench.Host.Settle();
        bench.Host.Settle();
        ComboBox theme = bench.Shell.SettingsThemeComboBox;
        TakeTheKeys(theme);
        bench.Host.Settle();

        WindowActivation.GoAway(bench.Shell);
        theme.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        bench.Host.Settle();
        WindowActivation.ComeBack(bench.Shell);
        bench.Host.Settle();
        bench.Host.Settle();

        Assert.Equal(ModalSurface.Settings, bench.Shell.OpenModalSurface);
        Assert.True(
            Keyboard.FocusedElement is ListBoxItem item && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), bench.Shell.SettingsCategoriesList),
            $"the window came back to Settings with the reader's control gone; the keys are on {Describe(Keyboard.FocusedElement)}, not on a category");
    });

    /// <summary>Move To open from the Files tree with its destination folders published, then
    /// a card's editor presented over it, holding the keys. The folders are listed off the UI
    /// thread; waiting for them keeps a listing that lands beneath the card editor, and the
    /// line it holds, out of the facts about the landing. Such a listing is
    /// <see cref="MoveToWhoseFoldersArriveBeneathAnotherSheetStaysOpen"/>'s (#2053, found by
    /// #2049's probe run 45292145048).</summary>
    private static void OpenTheCardEditorOverMoveTo(Bench bench)
    {
        bench.OpenTheTab(Board);
        bench.SelectTheCard("alpha");
        bench.AttachASidebarAndSelect(Note);
        bench.Shell.Activate();
        bench.Host.Settle();
        bench.Sidebar!.MoveToCommand.Execute(null);
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.MoveTo, bench.Shell.OpenModalSurface);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => bench.Sidebar.MoveToSheet is not { State: MoveToLoadState.Loading }, TimeSpan.FromSeconds(15)),
            "Move To's destination folders never published");
        Assert.True(
            bench.Sidebar.MoveToSheet is { State: MoveToLoadState.Ready },
            $"premise: Move To is open with its folders listed (it is {bench.Sidebar.MoveToSheet?.State.ToString() ?? "closed"})");
        bench.Host.Settle();
        Assert.Equal(ModalSurface.MoveTo, bench.Shell.OpenModalSurface);
        Assert.True(KeysFirstRecorder.TheKeysAreIn(bench.Shell.MoveToOverlay), $"premise: Move To holds the keys (they are on {Describe(Keyboard.FocusedElement)})");

        bench.Workspace.OpenCanvasCardEditor();
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.CanvasCardEditor, bench.Shell.OpenModalSurface);
        Assert.True(KeysFirstRecorder.TheKeysAreIn(bench.Shell.CanvasCardEditorOverlay), $"premise: the card editor holds the keys (they are on {Describe(Keyboard.FocusedElement)})");
    }

    /// <summary>What Move To's status says, and the sidebar speaks, when its destination folders
    /// are all listed.</summary>
    private const string MoveToLoadedLine = "Destination folders loaded.";

    /// <summary>#2053: Move To whose destination folders arrive while a card's editor sits over
    /// it stays open beneath it with the folders listed, and takes the keys back when the card
    /// editor closes.</summary>
    [Fact]
    public void MoveToWhoseFoldersArriveBeneathAnotherSheetStaysOpen() => RunSta(() =>
    {
        using var bench = new Bench();
        List<(string Text, A11yPriority Priority, ModalSurface? OnTop)> heard = [];
        MoveToPickerViewModel picker = ListMoveToBeneathTheCardEditor(bench, heard);
        Assert.True(
            ReferenceEquals(picker, bench.Sidebar!.MoveToSheet),
            "Move To closed itself when its folders arrived beneath the card editor");
        Assert.Equal(MoveToLoadState.Ready, picker.State);
        Assert.Equal(ModalSurface.CanvasCardEditor, bench.Shell.OpenModalSurface);

        bench.Workspace.CloseCanvasCardEditor();
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.MoveTo, bench.Shell.OpenModalSurface);
        Assert.Same(picker, bench.Sidebar.MoveToSheet);
        Assert.Contains(picker.Rows, row => row.Kind == MoveToRowKind.Folder && row.Destination == "Templates");
        Assert.True(
            KeysFirstRecorder.TheKeysAreIn(bench.Shell.MoveToOverlay),
            $"once the card editor closed the keys rested on {Describe(Keyboard.FocusedElement)}, outside Move To");
    });

    /// <summary>#2053 (the lead's call (i)): the count line of a listing that lands beneath the
    /// card editor is not said while the card editor is on top. It is said once, at its own
    /// priority, when the card editor has closed and Move To is the topmost surface again.</summary>
    [Fact]
    public void AListingsLineHeldBeneathAnotherSheetIsSaidOnceMoveToIsOnTopAgain() => RunSta(() =>
    {
        using var bench = new Bench();
        List<(string Text, A11yPriority Priority, ModalSurface? OnTop)> heard = [];
        MoveToPickerViewModel picker = ListMoveToBeneathTheCardEditor(bench, heard);
        Assert.DoesNotContain(heard, line => line.Text == MoveToLoadedLine);
        Assert.Equal(ModalSurface.CanvasCardEditor, bench.Shell.OpenModalSurface);

        bench.Workspace.CloseCanvasCardEditor();
        bench.Host.Settle();
        bench.Host.Settle();
        bench.Host.Settle();

        (string Text, A11yPriority Priority, ModalSurface? OnTop) said = Assert.Single(heard, line => line.Text == MoveToLoadedLine);
        Assert.Equal(A11yPriority.Medium, said.Priority);
        Assert.Equal(ModalSurface.MoveTo, said.OnTop);
        Assert.Same(picker, bench.Sidebar!.MoveToSheet);
    });

    /// <summary>#2053 (the lead's call (i)): a line held beneath the card editor is dropped when
    /// Move To closes before it is on top again, so the card editor's close says nothing for
    /// it.</summary>
    [Fact]
    public void AListingsLineHeldBeneathAnotherSheetIsDroppedWhenMoveToClosesFirst() => RunSta(() =>
    {
        using var bench = new Bench();
        List<(string Text, A11yPriority Priority, ModalSurface? OnTop)> heard = [];
        MoveToPickerViewModel picker = ListMoveToBeneathTheCardEditor(bench, heard);
        Assert.True(
            ReferenceEquals(picker, bench.Sidebar!.MoveToSheet),
            "premise: Move To is open beneath the card editor with its folders listed; it closed itself as they arrived");
        Assert.DoesNotContain(heard, line => line.Text == MoveToLoadedLine);

        Assert.True(bench.Sidebar.HoldsAMoveToLine, "premise: the listing's line waits for Move To to be on top again");

        picker.CancelCommand.Execute(null);
        Assert.False(bench.Sidebar.HoldsAMoveToLine, "Move To's cancel left its listing's line held");
        bench.Host.Settle();
        Assert.Null(bench.Sidebar.MoveToSheet);
        Assert.Equal(ModalSurface.CanvasCardEditor, bench.Shell.OpenModalSurface);

        bench.Workspace.CloseCanvasCardEditor();
        bench.Host.Settle();
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Null(bench.Shell.OpenModalSurface);
        Assert.DoesNotContain(heard, line => line.Text == MoveToLoadedLine);
    });

    /// <summary>#2053 (the lead's call (i)), the failure's twin: a listing that fails beneath the
    /// card editor leaves Move To open and still loading, says nothing while the card editor is
    /// on top, and lands the failure and says it once, at Medium, when Move To is the topmost
    /// surface again. Its Try again is
    /// then shown and on, so Tab reaches it and a screen reader does not call it unavailable:
    /// the button reads its command only when the command says it changed.</summary>
    [Fact]
    public void AListingsFailureHeldBeneathAnotherSheetIsSaidOnceMoveToIsOnTopAgain() => RunSta(() =>
    {
        const string failure = "Could not load destination folders. Try again or cancel.";
        using var bench = new Bench();
        List<(string Text, A11yPriority Priority, ModalSurface? OnTop)> heard = [];
        MoveToPickerViewModel picker = ListMoveToBeneathTheCardEditor(bench, heard, failTheListing: true);
        Assert.True(
            ReferenceEquals(picker, bench.Sidebar!.MoveToSheet),
            "Move To closed itself when its listing failed beneath the card editor");
        Assert.Equal(MoveToLoadState.Loading, picker.State);
        Assert.True(bench.Sidebar.HoldsAMoveToLine, "premise: the failure waits for Move To to be on top again");
        Assert.DoesNotContain(heard, line => line.Text == failure);
        Assert.Equal(ModalSurface.CanvasCardEditor, bench.Shell.OpenModalSurface);

        bench.Workspace.CloseCanvasCardEditor();
        bench.Host.Settle();
        bench.Host.Settle();
        bench.Host.Settle();

        (string Text, A11yPriority Priority, ModalSurface? OnTop) said = Assert.Single(heard, line => line.Text == failure);
        Assert.Equal(A11yPriority.Medium, said.Priority);
        Assert.Equal(ModalSurface.MoveTo, said.OnTop);
        Assert.Same(picker, bench.Sidebar.MoveToSheet);
        Assert.Equal(MoveToLoadState.Failed, picker.State);
        Assert.True(picker.CanRetry, "Move To's failure offers no retry once it is on top again");
        Button retry = ShownShell.Descendants(bench.Shell.MoveToOverlay).OfType<Button>()
            .Single(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "MoveToRetry");
        Assert.True(retry.IsVisible, "premise: Move To's Try again is shown once its failure is on top");
        Assert.True(
            retry.IsEnabled,
            "Move To's Try again stayed off once Move To was on top again: its command said it changed only while the card editor was on top");
    });

    /// <summary>#2053: Move To opened from the Files tree with its destination listing held on
    /// <see cref="FilesSidebarViewModel.BeforeMoveToPageForTesting"/>, a card's editor presented
    /// over it, then the listing let go and run to its end, so its folders, or its failure when
    /// <paramref name="failTheListing"/>, arrive while the card editor is on top. Each line the
    /// sidebar composes goes to <paramref name="heard"/> with the surface on top as it is said.
    /// Returns the picker Move To opened with.</summary>
    private static MoveToPickerViewModel ListMoveToBeneathTheCardEditor(
        Bench bench, List<(string Text, A11yPriority Priority, ModalSurface? OnTop)> heard, bool failTheListing = false)
    {
        bench.OpenTheTab(Board);
        bench.SelectTheCard("alpha");
        bench.AttachASidebarAndSelect(Note, line =>
        {
            if (line is A11yEvent.HostComposed composed)
            {
                heard.Add((composed.Text, composed.Priority, bench.Shell.Dispatcher.CheckAccess() ? bench.Shell.OpenModalSurface : null));
            }
        });
        bench.Shell.Activate();
        bench.Host.Settle();
        using var held = new HeldWork(hook => bench.Sidebar!.BeforeMoveToPageForTesting = HoldTheListing(hook, failTheListing));
        bench.Sidebar!.MoveToCommand.Execute(null);
        bench.Host.Settle();
        Assert.Equal(ModalSurface.MoveTo, bench.Shell.OpenModalSurface);
        MoveToPickerViewModel picker = Assert.IsType<MoveToPickerViewModel>(bench.Sidebar.MoveToSheet);
        held.WaitUntilEntered();

        bench.Workspace.OpenCanvasCardEditor();
        bench.Host.Settle();
        bench.Host.Settle();
        Assert.Equal(ModalSurface.CanvasCardEditor, bench.Shell.OpenModalSurface);
        Assert.True(KeysFirstRecorder.TheKeysAreIn(bench.Shell.CanvasCardEditorOverlay), $"premise: the card editor holds the keys (they are on {Describe(Keyboard.FocusedElement)})");
        Assert.True(
            picker.State == MoveToLoadState.Loading && ReferenceEquals(picker, bench.Sidebar.MoveToSheet),
            "premise: Move To is open beneath the card editor with its listing held");

        held.Release();
        held.AssertHeldUntilReleased();
        PumpedDispatcher.PumpUntilDrained(bench.Sidebar.MoveToCompletion, TimeSpan.FromSeconds(15));
        bench.Host.Settle();
        return picker;
    }

    /// <summary>The Move To seam for <see cref="HeldWork"/>'s hook: each page waits on it, and
    /// when <paramref name="fail"/> the page it held fails once it is let go. None once the hook
    /// is taken off.</summary>
    private static Action<string, string?>? HoldTheListing(Action? hook, bool fail)
    {
        if (hook is null)
        {
            return null;
        }

        Action wait = hook;
        return (_, _) =>
        {
            wait();
            if (fail)
            {
                throw new IOException("The destination listing failed.");
            }
        };
    }

    /// <summary>The red team on PR 2's diff, F2 and F4: when the window comes back with the
    /// keys outside the open sheet (WPF gives them to the window's own focused element, under
    /// the sheet), they go back to the stop the reader left in the sheet, not to its first
    /// stop.</summary>
    [Fact]
    public void TheWindowsReturnPutsTheReaderBackOnTheStopTheyLeftInTheSheet() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.Shell.Activate();
        bench.Host.Settle();
        Assert.True(bench.Host.Land(ShellRegionKind.Editor), $"keyboard premise: the editor refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        bench.Host.Settle();
        var editor = ShownShell.Descendants(bench.Shell.WorkspaceRoot).OfType<ICSharpCode.AvalonEdit.Editing.TextArea>().First(area => area.IsVisible);
        bench.Host.Lifecycle.OpenSettingsCommand.Execute(null);
        bench.Host.Settle();
        bench.Host.Settle();
        Button close = bench.Shell.SettingsCloseButton;
        TakeTheKeys(close);
        TakeTheKeys(editor);
        bench.Host.Settle();

        WindowActivation.GoAway(bench.Shell);
        WindowActivation.ComeBack(bench.Shell);
        bench.Host.Settle();
        bench.Host.Settle();

        Assert.Equal(ModalSurface.Settings, bench.Shell.OpenModalSurface);
        Assert.True(
            ReferenceEquals(close, Keyboard.FocusedElement),
            $"the window came back with Settings open; the keys are on {Describe(Keyboard.FocusedElement)}, not on the Close the reader left");
    });

    /// <summary>A sheet whose stops refused the keys in its opening turn holds them; a stop
    /// the reader moves them to before the fallback runs keeps them: the fallback runs only
    /// while no stop inside the sheet has the keys.</summary>
    [Fact]
    public void AFallbackLandingLeavesTheKeysOnAStopTheReaderMovedTo() => RunSta(() =>
    {
        Sheet sheet = SheetOf(nameof(VaultLifecycleViewModel.SettingsSheet));
        using var bench = new Bench();
        bench.OpenTheTab(Note);
        bench.Shell.Activate();
        bench.Host.Settle();
        Assert.True(bench.Host.Land(ShellRegionKind.Editor), $"keyboard premise: the editor refused the keys (they are on {Describe(Keyboard.FocusedElement)})");
        bench.Host.Settle();
        FrameworkElement overlay = bench.Overlay(sheet);

        IInputElement? inTheTurn = bench.OpenAndReadTheKeysInThatTurn(sheet, endAtTheRead: RefuseTheKeysInside(overlay));
        Assert.True(ReferenceEquals(overlay, inTheTurn), $"premise: in the turn Settings opened the keys were on {Describe(inTheTurn)}, not on Settings itself");
        Button close = bench.Shell.SettingsCloseButton;
        TakeTheKeys(close);
        bench.Host.Settle();
        bench.Host.Settle();

        Assert.True(
            ReferenceEquals(close, Keyboard.FocusedElement),
            $"the fallback landing moved the keys from the Close the reader chose to {Describe(Keyboard.FocusedElement)}");
    });

    /// <summary>The menu stays on while it holds the keys, by one trigger, last in its style,
    /// whose condition reads no surface (D10). Every surface lands in the turn it opens, so
    /// in the orders these facts can arrange the landing runs before the menu's triggers hear
    /// the surface open, and the menu goes off only once the keys have left it. WPF orders a
    /// binding's listener against the window's handler by when each subscribed, which no fact
    /// chooses, and #1690 measured the menu's trigger first; this pins the trigger that holds
    /// it on in that order: there, last, setting IsEnabled True.</summary>
    [Fact]
    public void TheMenusLastTriggerKeepsItOnWhileItHoldsTheKeys()
    {
        System.Xml.Linq.XDocument document = System.Xml.Linq.XDocument.Load(
            System.IO.Path.Combine(SourceText.ShellSourceRoot(), "MainWindow.xaml"));
        System.Xml.Linq.XElement menu = Assert.Single(document.Descendants(), element => element.Name.LocalName == "Menu");
        System.Xml.Linq.XElement triggers = menu.Descendants().First(element => element.Name.LocalName == "Style.Triggers");
        System.Xml.Linq.XElement last = triggers.Elements().Last();

        Assert.Equal("DataTrigger", last.Name.LocalName);
        Assert.Equal("{Binding IsKeyboardFocusWithin, RelativeSource={RelativeSource Self}}", (string?)last.Attribute("Binding"));
        Assert.Equal("True", (string?)last.Attribute("Value"));
        System.Xml.Linq.XElement setter = Assert.Single(last.Elements(), element => element.Name.LocalName == "Setter");
        Assert.Equal("IsEnabled", (string?)setter.Attribute("Property"));
        Assert.Equal("True", (string?)setter.Attribute("Value"));
    }

    /// <summary>Records each element outside <paramref name="surface"/> that takes the
    /// keys in <paramref name="window"/> until <paramref name="stop"/> is called.</summary>
    private static List<string> LandingsOutside(Window window, FrameworkElement surface, out Action stop)
    {
        List<string> outside = [];
        void Landed(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (e.NewFocus is DependencyObject element && !ReferenceEquals(element, window) && !IsIn(surface, e.NewFocus))
            {
                outside.Add(Describe(element));
            }
        }

        var handler = new KeyboardFocusChangedEventHandler(Landed);
        window.AddHandler(Keyboard.GotKeyboardFocusEvent, handler, handledEventsToo: true);
        stop = () => window.RemoveHandler(Keyboard.GotKeyboardFocusEvent, handler);
        return outside;
    }

    /// <summary>Text typed where the keys are, as the keyboard's text arrives.</summary>
    private static void Type(UIElement expected, string text)
    {
        Assert.True(
            ReferenceEquals(expected, Keyboard.FocusedElement),
            $"the keys are on {Describe(Keyboard.FocusedElement)}, not on {Describe(expected)}, as '{text}' is typed");
        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, Keyboard.FocusedElement, text));
    }
}
