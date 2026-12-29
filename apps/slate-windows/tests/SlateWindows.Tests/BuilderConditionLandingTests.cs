// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SlateWindows.Bases;
using SlateWindows.Canvas;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W7-7 PR 4b round 2 (codex r1 F5; R-5 (h), "a removed row's keys come back
/// to the rows they were in"): a query-builder condition removed from its own
/// focused Remove button took the keys with it, and the guard landed them on
/// the sheet's first stop — its footer's first button. The conditions are a
/// scope of their own now: the keys land in a remaining condition's row; the
/// last one's removal collapses the conditions and the sheet takes them. The
/// shipped builder sheet, lifted from the window's own XAML over a real
/// workspace.
/// </summary>
public sealed class BuilderConditionLandingTests
{
    [Fact]
    public void RemovingAConditionFromItsButtonLandsOnARemainingCondition() => RunSta(() =>
    {
        using var host = new Host();
        BaseQueryBuilderViewModel builder = host.Builder;
        builder.AddCondition();
        builder.AddCondition();
        host.Settle();
        Button remove = host.RemoveButton(1);
        Assert.True(remove.Focus(), "premise: the second condition's Remove refused the keys.");

        remove.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        host.Settle();

        Assert.Single(builder.ConditionRows);
        ItemsControl conditions = host.Conditions;
        Assert.True(conditions.IsKeyboardFocusWithin, $"the keys left the conditions, to {Keyboard.FocusedElement}");
        Assert.Same(builder.ConditionRows[0], ((FrameworkElement)Keyboard.FocusedElement).DataContext);
    });

    /// <summary>The last condition's removal collapses the conditions; the
    /// keys go to the sheet's landing — never the window.</summary>
    [Fact]
    public void RemovingTheLastConditionLandsInTheSheet() => RunSta(() =>
    {
        using var host = new Host();
        host.Builder.AddCondition();
        host.Settle();
        Button remove = host.RemoveButton(0);
        Assert.True(remove.Focus(), "premise: the condition's Remove refused the keys.");

        remove.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        host.Settle();

        Assert.Empty(host.Builder.ConditionRows);
        Assert.True(host.Sheet.IsKeyboardFocusWithin, $"the keys left the sheet, to {Keyboard.FocusedElement}");
    });

    /// <summary>Plan 47 CB-46, 46-51b (#2190): a refused Save As Base puts the keys on its
    /// refusal at every press, the wait line during a change as the empty and the wrong path
    /// do. The refusal is a focusable block, not a line said, so the keys are how it is heard;
    /// a second press with the same refusal changes no text, and the keys still move. Red at
    /// the base: the busy row on its premise, for the workspace has no gate there, and the
    /// other two where the keys stayed on the button.</summary>
    [Theory]
    [InlineData("busy", "Saved.base", "Wait for the current file operation to finish.")]
    [InlineData("empty", "   ", "Enter a .base path before saving.")]
    [InlineData("extension", "Saved.txt", "Base paths must end in .base.")]
    public void ARefusedSaveAsBaseLandsTheKeysOnItsRefusalAtEveryPress(string why, string path, string refusal) => RunSta(() =>
    {
        using var host = new Host();
        PropertyInfo? busy = typeof(WorkspaceViewModel).GetProperty(
            "StructuralChangeBusyReason", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(why != "busy" || busy is not null, "premise: the workspace has no StructuralChangeBusyReason to set");
        if (why == "busy")
        {
            busy?.SetValue(host.Workspace, (Func<string?>)(() => refusal));
        }
        host.Named<TextBox>("BuilderSavePathBox").Text = path;
        Button save = host.WithAutomationId<Button>("BuilderSaveAsBase");
        var landed = new List<string>();

        for (int press = 1; press <= 2; press++)
        {
            Assert.True(save.Focus(), $"premise: Save as .base refused the keys before press {press}.");
            save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            host.Settle();
            host.Settle();
            IInputElement focused = Keyboard.FocusedElement;
            landed.Add(focused is TextBlock block && AutomationProperties.GetAutomationId(block) == "BuilderSaveError"
                ? $"press {press}: on the refusal"
                : $"press {press}: on {Describe(focused)}");
        }

        Assert.Equal(["press 1: on the refusal", "press 2: on the refusal"], landed);
        Assert.Equal(refusal, host.Builder.SaveError);
        Assert.False(File.Exists(Path.Combine(host.Root, "Saved.base")), "a refused Save As Base wrote Saved.base");
        Assert.False(File.Exists(Path.Combine(host.Root, "Saved.txt")), "a refused Save As Base wrote Saved.txt");
    });

    /// <summary>Plan 47 CB-46, 46-51b (#2190): Save to View refused during a change puts the
    /// keys on its refusal at every press, as Save As Base does. Red at the base on its premise,
    /// for the workspace has no gate there; with the gate and without the landing, the keys stay
    /// on the button.</summary>
    [Fact]
    public void ASaveToViewRefusedDuringAChangeLandsTheKeysOnItsRefusalAtEveryPress() => RunSta(() =>
    {
        const string refusal = "Wait for the current file operation to finish.";
        using var host = new Host(theView: true);
        PropertyInfo? busy = typeof(WorkspaceViewModel).GetProperty(
            "StructuralChangeBusyReason", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(busy is not null, "premise: the workspace has no StructuralChangeBusyReason to set");
        busy.SetValue(host.Workspace, (Func<string?>)(() => refusal));
        Button save = host.WithAutomationId<Button>("BuilderSaveToView");
        var landed = new List<string>();

        for (int press = 1; press <= 2; press++)
        {
            Assert.True(save.Focus(), $"premise: Save to View refused the keys before press {press}.");
            save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            host.Settle();
            host.Settle();
            IInputElement focused = Keyboard.FocusedElement;
            landed.Add(focused is TextBlock block && AutomationProperties.GetAutomationId(block) == "BuilderSaveError"
                ? $"press {press}: on the refusal"
                : $"press {press}: on {Describe(focused)}");
        }

        Assert.Equal(["press 1: on the refusal", "press 2: on the refusal"], landed);
        Assert.Equal(refusal, host.Builder.SaveError);
    });

    /// <summary>A held Enter on Save to View during a change presses it once and lands the keys
    /// on its refusal once: the repeats reach the refusal, which does nothing with them. It does
    /// not prove the button's fence, for after the first press no repeat reaches the button
    /// (RightPaneLeafRegionTests.AHeldEnterOnSaveToViewPressesItOnce proves it), and its repeats
    /// carry the keyboard's bit, so it says nothing of NVDA's pairs. Red at the base on its
    /// premise, for the workspace has no gate there; with the gate and without the landing, the
    /// keys never land on the refusal.</summary>
    [Fact]
    public void AHeldEnterOnSaveToViewDuringAChangeLandsOnceAndDoesNotRepeat() => RunSta(() =>
    {
        const string refusal = "Wait for the current file operation to finish.";
        using var host = new Host(theView: true);
        PropertyInfo? busy = typeof(WorkspaceViewModel).GetProperty(
            "StructuralChangeBusyReason", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(busy is not null, "premise: the workspace has no StructuralChangeBusyReason to set");
        busy.SetValue(host.Workspace, (Func<string?>)(() => refusal));
        Button save = host.WithAutomationId<Button>("BuilderSaveToView");
        TextBlock error = host.WithAutomationId<TextBlock>("BuilderSaveError");
        int clicks = 0;
        int landings = 0;
        save.Click += (_, _) => clicks++;
        error.GotKeyboardFocus += (_, _) => landings++;
        _ = host.Window.Activate();
        host.Settle();
        Assert.True(save.Focus() && save.IsKeyboardFocused, $"keyboard premise: Save to View could not take the keys (they are on {Describe(Keyboard.FocusedElement)})");

        HeldKeys.Hold(host.Window, Key.Enter, repeats: 6);
        host.Settle();

        Assert.True(clicks == 1, $"a held Enter pressed Save to View {clicks} times");
        Assert.True(landings == 1, $"the keys landed on the refusal {landings} times");
        Assert.True(error.IsKeyboardFocused, $"the keys are on {Describe(Keyboard.FocusedElement)}, not the refusal");
        Assert.Equal(refusal, host.Builder.SaveError);
    });

    private static string Describe(IInputElement? element) => element switch
    {
        null => "nothing",
        FrameworkElement framework =>
            $"{framework.GetType().Name} '{AutomationProperties.GetAutomationId(framework)}' {AutomationProperties.GetName(framework)}".TrimEnd(),
        _ => element.GetType().Name,
    };

    private sealed class Host : IDisposable
    {
        private readonly FixtureVault _fixture = FixtureVault.Create(1, "builder-conditions");
        private readonly Func<bool> _priorOverlayProbe = CanvasSurfaceView.ShellOverlayIsOpen;
        private readonly VaultSession _session;
        private readonly WorkspaceViewModel _workspace;
        private readonly VaultLifecycleViewModel _lifecycle;
        private readonly MainWindow _shell;
        private readonly Window _window;

        public Host(bool theView = false)
        {
            Assert.Null(Application.Current);
            File.WriteAllText(
                Path.Combine(_fixture.Root, "Notes.base"),
                "filters: 'file.ext == \"md\"'\nviews:\n  - type: table\n    name: Main\n    order:\n      - file.name\n");
            _session = VaultSession.OpenFilesystem(_fixture.Root);
            using (var cancel = new CancelToken())
            {
                _session.ScanInitial(cancel);
            }

            _workspace = new WorkspaceViewModel(
                _session, _fixture.Root, () => [], _ => { }, startInteractionBackgroundWork: false);
            _shell = new MainWindow();
            _lifecycle = Assert.IsType<VaultLifecycleViewModel>(_shell.DataContext);
            SetWorkspace(_workspace);
            if (theView)
            {
                // Plan 47 CB-46, 46-51b (#2190): the builder over Notes.base's view,
                // where Save to View shows.
                _workspace.OpenPath("Notes.base");
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => _workspace.ActiveBaseDocument is { State: BaseLoadState.Ready }),
                    "premise: Notes.base never loaded");
                _workspace.BasesEditViewFiltersCommand.Execute(null);
                Assert.True(PumpedDispatcher.PumpUntil(() => _workspace.BaseQueryBuilderSheet is not null), "premise: no builder opened");
            }
            else
            {
                _workspace.BasesNewQueryCommand.Execute(null);
            }

            Builder = _workspace.BaseQueryBuilderSheet ?? throw new InvalidOperationException("premise: no builder opened");

            Sheet = Assert.IsAssignableFrom<FrameworkElement>(_shell.FindName("BaseQueryBuilderOverlay"));
            Assert.IsAssignableFrom<Panel>(Sheet.Parent).Children.Remove(Sheet);
            _window = new Window
            {
                Content = Sheet,
                DataContext = _lifecycle,
                Width = 1400,
                Height = 900,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            _window.Show();
            Settle();
            Assert.True(Sheet.IsVisible, "premise: the lifted builder is not shown.");
        }

        public BaseQueryBuilderViewModel Builder { get; }

        public FrameworkElement Sheet { get; }

        public WorkspaceViewModel Workspace => _workspace;

        public string Root => _fixture.Root;

        /// <summary>The window the sheet is lifted into, where posted keys go.</summary>
        public Window Window => _window;

        /// <summary>The shell's element named <paramref name="name"/>.</summary>
        public T Named<T>(string name) => Assert.IsType<T>(_shell.FindName(name));

        /// <summary>The sheet's element whose automation id is
        /// <paramref name="automationId"/>.</summary>
        public T WithAutomationId<T>(string automationId)
            where T : FrameworkElement =>
            Descendants(Sheet).OfType<T>().Single(element => AutomationProperties.GetAutomationId(element) == automationId);

        public ItemsControl Conditions =>
            Descendants(Sheet).OfType<ItemsControl>().Single(element => AutomationProperties.GetAutomationId(element) == "BuilderConditions");

        public void Settle()
        {
            _window.UpdateLayout();
            PumpedDispatcher.Drain();
        }

        /// <summary>The Remove button of condition <paramref name="index"/>.</summary>
        public Button RemoveButton(int index)
        {
            var row = Assert.IsAssignableFrom<DependencyObject>(Conditions.ItemContainerGenerator.ContainerFromIndex(index));
            return Descendants(row).OfType<Button>().Single(button => (string?)button.Content == "Remove");
        }

        public void Dispose()
        {
            try
            {
                _window.Close();
                SetWorkspace(null);
                _shell.Close();
                _workspace.Dispose();
            }
            finally
            {
                CanvasSurfaceView.ShellOverlayIsOpen = _priorOverlayProbe;
                _session.Dispose();
                _fixture.Dispose();
            }
        }

        private void SetWorkspace(WorkspaceViewModel? workspace) =>
            (typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.Workspace))
                ?? throw new InvalidOperationException("Workspace is gone"))
                .SetValue(_lifecycle, workspace);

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
    }

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(60), "STA test body timed out.");
}
