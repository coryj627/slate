// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-38b (#1665; the owner's CD27, answered rule A on 2026-11-28): while the keys
/// are inside an open editor popover (Ctrl+E's embed preview, Ctrl+Enter's citation
/// popover), the shell treats it as a modal surface. <c>OpenModalSurface</c> names it, the
/// menu is off, the chords every sheet refuses do not act behind it, and coming back to the
/// window does not rescan. Every surface still opens over it and gives the keys back to it
/// when it is cancelled. A popover the keys are not in changes nothing. On the shown shell,
/// the keys raised on the element that holds them, the window's activation through its own
/// messages (<see cref="WindowActivation"/>), and no private field read or written.
/// </summary>
public sealed class ModalPopoverTests
{
    private const string SourceText =
        "# Source\n\nPlain prose here.\n\n![[target#Destination]]\n\nA citation [@doe] here.\n\n- [ ] a task\n";

    private const string TargetText = "# Lead\n\n## Destination\n\nSection body.\n";

    private readonly ITestOutputHelper _output;

    public ModalPopoverTests(ITestOutputHelper output) => _output = output;

    /// <summary>With the keys in the popover the menu is off, F10 opens nothing, and the
    /// sheets' own presentation (the row scrims, the title bar's and status bar's buttons)
    /// stays as it was. A press on a Files row takes the keys out with the popover still
    /// open: the menu is on again and F6 moves on to the tab bar.</summary>
    [Fact]
    public void WithTheKeysInThePopoverTheMenuIsDisabled() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.FocusTheEditor();
        Assert.True(bench.Shell.MainMenu.IsEnabled, "premise: the menu is off with the keys in the editor");

        bench.OpenTheEmbedPreview();

        Assert.False(bench.Shell.MainMenu.IsEnabled, $"the menu is on with the keys in the popover ({bench.Where})");
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
        Assert.False(bench.Shell.IsModalSurfaceOpen, "the popover turned on the sheets' presentation: the row scrims and the title bar's buttons");
        Assert.False(bench.PressSystem(Key.F10, ModifierKeys.None), "F10 inside the popover was taken");
        Assert.False(bench.Shell.AppMenuItem.IsSubmenuOpen, "F10 inside the popover opened the menu");
        Assert.Same(bench.Close, Keyboard.FocusedElement);

        TreeViewItem row = ShownShell.Descendants(bench.Shell.FilesTree).OfType<TreeViewItem>().First(item => item.IsVisible);
        _ = bench.Host.PressPointer(row);
        bench.Wait(300);

        Assert.True(bench.Interactions.IsPopoverOpen, "premise: the press on a Files row closed the popover");
        Assert.True(row.IsKeyboardFocusWithin, $"premise: the press left the keys on {bench.Where}");
        Assert.Null(bench.Shell.OpenModalSurface);
        Assert.True(bench.Shell.MainMenu.IsEnabled, "the menu stayed off with the keys out of the popover");
        _ = bench.Press(Key.F6);
        Assert.Equal(ShellRegionKind.TabBar, ((IShellRegionHost)bench.Shell).FocusedRegion());
    });

    /// <summary>The control for the refusals above: with no popover, F10 is the menu's.
    /// A desktop with no foreground window refuses a menu the keys (#1680), and there the
    /// fact says it measured nothing.</summary>
    [Fact]
    public void F10OpensTheMenuWithNoPopover() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.FocusTheEditor();

        Assert.True(bench.PressSystem(Key.F10, ModifierKeys.None), "F10 with no popover was not taken, so its refusal in the popover proves nothing");
        bench.Settle();
        if (!KeysFirstRecorder.TheKeysAreIn(bench.Shell.MainMenu))
        {
            _ = KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu($"F10 left the keys on {bench.Where}");
        }

        Assert.True(bench.Shell.AppMenuItem.IsSubmenuOpen, "F10 with no popover did not open the menu");
        _ = bench.Press(Key.Escape);
        _ = bench.Press(Key.Escape);
    });

    /// <summary>Each of the eight surfaces the shell admits opens over the popover, and its
    /// Escape gives the keys back to the popover's Close, where the menu is off again.</summary>
    [Theory]
    [InlineData("QuickOpen")]
    [InlineData("CommandPalette")]
    [InlineData("SearchOverlay")]
    [InlineData("TemplatePicker")]
    [InlineData("BulkRename")]
    [InlineData("Settings")]
    [InlineData("CitationSummary")]
    [InlineData("MoveTo")]
    public void EverySurfaceOpensOverThePopoverAndGivesTheKeysBack(string surfaceName) => RunSta(() =>
    {
        ModalSurface surface = Enum.Parse<ModalSurface>(surfaceName);
        using var bench = new Bench(extras: true);
        bench.OpenTheEmbedPreview();
        Assert.False(bench.Shell.MainMenu.IsEnabled, "premise: the menu is on with the keys in the popover");

        bench.Open(surface);
        Assert.True(PumpedDispatcher.PumpUntil(() => bench.IsOpen(surface), TimeSpan.FromSeconds(10)), $"{surface} did not open over the popover");
        bench.Wait(300);
        Assert.Equal(surface, bench.Shell.OpenModalSurface);
        Assert.True(bench.Interactions.IsPopoverOpen, $"{surface} closed the popover under it");

        _ = bench.Press(Key.Escape);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !bench.IsOpen(surface) && ReferenceEquals(Keyboard.FocusedElement, bench.Close), TimeSpan.FromSeconds(10)),
            $"after {surface}'s Escape the keys are on {bench.Where}, not on the popover's Close");
        bench.Wait(300);
        Assert.Same(bench.Close, Keyboard.FocusedElement);
        Assert.True(bench.Interactions.IsPopoverOpen, $"{surface}'s Escape closed the popover");
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
        Assert.False(bench.Shell.MainMenu.IsEnabled, $"the menu stayed on with the keys back in the popover after {surface}");
    });

    /// <summary>The chords every sheet refuses do nothing from inside the popover: the keys
    /// stay on its Close, it stays open, the tab stays, no find bar and no menu opens. On
    /// main they acted behind it, and Ctrl+W left the keys on an unnamed element.</summary>
    [Theory]
    [InlineData("Alt+E")]
    [InlineData("Ctrl+Alt+F")]
    [InlineData("Ctrl+F")]
    [InlineData("Ctrl+W")]
    [InlineData("Ctrl+F4")]
    public void TheChordsEverySheetRefusesAreRefusedInThePopover(string chord) => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheEmbedPreview();
        int tabs = bench.Workspace.ActiveGroup.Tabs.Count;
        Button close = bench.Close;

        bool handled = chord switch
        {
            "Alt+E" => bench.PressSystem(Key.E, ModifierKeys.Alt),
            "Ctrl+Alt+F" => bench.Press(Key.F, ModifierKeys.Control | ModifierKeys.Alt),
            "Ctrl+F" => bench.Press(Key.F, ModifierKeys.Control),
            "Ctrl+W" => bench.Press(Key.W, ModifierKeys.Control),
            _ => bench.Press(Key.F4, ModifierKeys.Control),
        };
        bench.Wait(300);

        Assert.True(ReferenceEquals(Keyboard.FocusedElement, close), $"{chord} (handled {handled}) took the keys out of the popover to {bench.Where}");
        Assert.True(bench.Interactions.IsPopoverOpen, $"{chord} closed the popover");
        Assert.Equal(tabs, bench.Workspace.ActiveGroup.Tabs.Count);
        Assert.False(bench.Tab.FindInNote.IsOpen, $"{chord} opened the find bar behind the popover");
        Assert.False(bench.Shell.AppMenuItem.IsSubmenuOpen, $"{chord} opened the menu behind the popover");
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
    });

    /// <summary>The window coming back while the keys are in the popover does not rescan, as
    /// under every surface: at its Activated, with the keys on nothing yet, the popover still
    /// counts by the window's own memory of where they were. The control: with the popover
    /// closed, the same absence rescans.</summary>
    [Fact]
    public void ARealActivationDoesNotRescanWhileTheKeysAreInThePopover() => RunSta(() =>
    {
        using var bench = new Bench(activate: false);
        // The window's first activation, which never rescans.
        WindowActivation.ComeBack(bench.Shell);
        bench.Settle();
        bench.OpenTheEmbedPreview();
        var atActivated = new List<string>();
        void Activated(object? sender, EventArgs e) =>
            atActivated.Add($"{bench.Shell.OpenModalSurface?.ToString() ?? "nothing"} (the keys on {Bench.Describe(Keyboard.FocusedElement)}, "
                + $"the rescan's modal answer {bench.Host.Lifecycle.ModalSurfaceOpen?.Invoke()})");
        bench.Shell.Activated += Activated;
        try
        {
            Task before = bench.Host.Lifecycle.RescanCompletion;
            WindowActivation.GoAway(bench.Shell);
            bench.Settle();
            Assert.Null(Keyboard.FocusedElement);
            bench.Wait(2300);
            WindowActivation.ComeBack(bench.Shell);

            Assert.Same(before, bench.Host.Lifecycle.RescanCompletion);
            string at = Assert.Single(atActivated);
            Assert.StartsWith("EditorPopover ", at, StringComparison.Ordinal);
            Assert.EndsWith("the rescan's modal answer True)", at, StringComparison.Ordinal);
            bench.Settle();
            Assert.Same(bench.Close, Keyboard.FocusedElement);
            Assert.True(bench.Interactions.IsPopoverOpen, "the activation closed the popover");

            // The control: the popover closed, the same absence rescans.
            _ = bench.Press(Key.Escape);
            bench.Wait(300);
            Assert.False(bench.Interactions.IsPopoverOpen, "premise: Escape did not close the popover");
            WindowActivation.GoAway(bench.Shell);
            bench.Settle();
            bench.Wait(2300);
            WindowActivation.ComeBack(bench.Shell);
            Assert.NotSame(before, bench.Host.Lifecycle.RescanCompletion);
            PumpedDispatcher.PumpUntilDrained(bench.Host.Lifecycle.RescanCompletion);
            bench.Settle();
        }
        finally
        {
            bench.Shell.Activated -= Activated;
        }
    });

    /// <summary>The lead's ruling on call 3: a surface over the popover closing leaves the
    /// menu on until the keys come back to the popover, and it goes off again then; the
    /// span is pinned so a regression to more is seen. The keys come back in the palette's
    /// restore, which runs at Input priority after the render passes its close has made due:
    /// measured one render (step 0c) or two (three runs here read two, two and one). More
    /// than two is a regression this fact sees.</summary>
    [Fact]
    public void TheMenuReadsEnabledForAtMostTwoRendersWhileASurfaceOverThePopoverCloses() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheEmbedPreview();
        Assert.False(bench.Shell.MainMenu.IsEnabled, "premise: the menu is on with the keys in the popover");

        // Renders counted from before the palette opens, so the first one the
        // subscription itself asks for is not counted against the close.
        int frames = 0;
        var changes = new List<(bool Enabled, int Frame)>();
        var trail = new List<string>();
        void Rendered(object? sender, EventArgs e) => frames++;
        void Changed(object sender, DependencyPropertyChangedEventArgs e)
        {
            changes.Add(((bool)e.NewValue, frames));
            trail.Add($"menu {((bool)e.NewValue ? "on" : "off")}@{frames}");
        }

        void Moved(object sender, KeyboardFocusChangedEventArgs e) => trail.Add($"keys to {Bench.Describe(e.NewFocus)}@{frames}");
        void PaletteChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CommandPaletteViewModel.IsOpen))
            {
                trail.Add($"palette open {bench.Host.Palette.IsOpen}@{frames}");
            }
        }

        CompositionTarget.Rendering += Rendered;
        try
        {
            _ = bench.Press(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
            Assert.True(PumpedDispatcher.PumpUntil(() => bench.Host.Palette.IsOpen, TimeSpan.FromSeconds(5)), "premise: the palette did not open over the popover");
            bench.Wait(300);
            bench.Shell.MainMenu.IsEnabledChanged += Changed;
            Keyboard.AddGotKeyboardFocusHandler(bench.Shell, Moved);
            bench.Host.Palette.PropertyChanged += PaletteChanged;
            _ = bench.Press(Key.Escape);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => ReferenceEquals(Keyboard.FocusedElement, bench.Close), TimeSpan.FromSeconds(5)),
                $"after the palette's Escape the keys are on {bench.Where}, not on the popover's Close");
            bench.Wait(300);
        }
        finally
        {
            bench.Host.Palette.PropertyChanged -= PaletteChanged;
            Keyboard.RemoveGotKeyboardFocusHandler(bench.Shell, Moved);
            bench.Shell.MainMenu.IsEnabledChanged -= Changed;
            CompositionTarget.Rendering -= Rendered;
        }

        Assert.False(bench.Shell.MainMenu.IsEnabled, "the menu stayed on with the keys back in the popover");
        int enabledFor = 0;
        for (int index = 0; index < changes.Count; index++)
        {
            if (changes[index].Enabled)
            {
                int off = index + 1 < changes.Count ? changes[index + 1].Frame : frames;
                enabledFor += off - changes[index].Frame;
            }
        }

        string measured = $"the menu read enabled for {enabledFor} renders while the palette over the popover closed: " + string.Join(", ", trail);
        _output.WriteLine(measured);
        Assert.True(enabledFor <= 2, measured);
    });

    /// <summary>A same-item reload (a rescan's reload of a note changed outside Slate)
    /// replaces the tab's editor session while the keys are in its popover, with no change
    /// of the old session's open state. The presentation follows in the same turn: the
    /// popover the keys were in is gone, so the menu is on again.</summary>
    [Fact]
    public void ThePresentationFollowsAPopoverThatGoesUnderTheKeys() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheEmbedPreview();
        Assert.False(bench.Shell.MainMenu.IsEnabled, "premise: the menu is on with the keys in the popover");
        EditorInteractionCoordinator before = bench.Interactions;

        bench.Tab.ReplaceItem(bench.Tab.Item);

        Assert.NotSame(before, bench.Tab.EditorInteractions);
        Assert.True(bench.Shell.MainMenu.IsEnabled, "the menu stayed off with the popover gone from under the keys");
        bench.Wait(300);
        Assert.Null(bench.Shell.OpenModalSurface);
        Assert.True(bench.Shell.MainMenu.IsEnabled, "the menu went off again after the popover went");
    });

    /// <summary>A context menu on a popover field (the Applications key, the raise Shift+F10
    /// makes from its key-down arm) keeps the popover modal while it holds the keys, and its
    /// Escape gives them back to the field. A desktop that refuses a popup the keys
    /// (#1680) says it measured nothing.</summary>
    [Fact]
    public void AContextMenuOnAPopoverFieldKeepsItModal() => RunSta(() =>
    {
        using var bench = new Bench();
        bench.OpenTheCitationPopover();
        TextBox field = bench.InPopover<TextBox>(box => AutomationProperties.GetName(box) == "Preview content" && box.IsVisible)
            ?? throw new Xunit.Sdk.XunitException("premise: the citation popover has no Preview content field");
        Assert.True(field.Focus(), "premise: the popover's field refused the keys");
        bench.Settle();
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);

        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(field)!, 0, Key.Apps)
        {
            RoutedEvent = Keyboard.KeyUpEvent,
        });
        bench.Wait(500);
        if (Keyboard.FocusedElement is not (MenuItem or ContextMenu))
        {
            _ = KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu($"the context menu left the keys on {bench.Where}");
        }

        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
        Assert.False(bench.Shell.MainMenu.IsEnabled, "the menu came on with the keys in a popover field's context menu");
        Assert.True(((IShellRegionHost)bench.Shell).ModalSurfaceOpen, "F6 would move on from a popover field's context menu");

        _ = bench.Press(Key.Escape);
        bench.Wait(500);
        Assert.Same(field, Keyboard.FocusedElement);
        Assert.True(bench.Interactions.IsPopoverOpen, "the context menu's Escape closed the popover");
        Assert.Equal(ModalSurface.EditorPopover, bench.Shell.OpenModalSurface);
        Assert.False(bench.Shell.MainMenu.IsEnabled, "the menu came on with the keys back in the popover field");
    });

    /// <summary>CB-39's late seat under the popover (Design 7): a Reveal asked from the
    /// editor waits on a folder that has not listed; the keys then go into the note's
    /// popover. When the folder lists, the wait ends, as it does under every surface: no row
    /// is selected behind the popover (where main selected it silently, retargeting the
    /// palette and Move To, which open over the popover, to a row the reader never saw
    /// selected), nothing opens, and the keys stay on the popover's Close.</summary>
    [Fact]
    public void ALateRevealEndsWhileTheKeysAreInThePopover() => RunSta(() =>
    {
        using var shell = new RevealBench();
        shell.FocusTheEditor();
        shell.HoldTreeWork();
        Assert.True(shell.Host.Workspace.RevealConnectionsRowFromSurface("docs/n.md"));
        shell.OpenTheEmbedPreview();
        string? selected = shell.Sidebar.SelectedNode?.Path;

        shell.ReleaseTreeWork();
        shell.SettleLoads();

        Assert.NotEqual("docs/n.md", shell.Sidebar.SelectedNode?.Path);
        Assert.Equal(selected, shell.Sidebar.SelectedNode?.Path);
        Assert.Empty(shell.Opens);
        Assert.Same(shell.Close, Keyboard.FocusedElement);
        Assert.True(shell.Interactions.IsPopoverOpen, "the late seat closed the popover");
    });

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(180), "the CB-38b popover fact timed out.");

    /// <summary>The shipped shell over a vault whose note embeds a section and cites a key,
    /// with Quick Open, the Files sidebar and the workspace attached through the lifecycle's
    /// own setters, the ring wired as the window's WorkspaceReady wires it, and the note's
    /// link caches loaded so Ctrl+E resolves.</summary>
    private sealed class Bench : IDisposable
    {
        public Bench(bool activate = true, bool extras = false)
        {
            Host = new CommandPaletteTests.ShippedShellHost(shown: true, seed: root =>
            {
                File.WriteAllText(Path.Combine(root, "source.md"), SourceText);
                File.WriteAllText(Path.Combine(root, "target.md"), TargetText);
                if (extras)
                {
                    Directory.CreateDirectory(Path.Combine(root, "Templates"));
                    File.WriteAllText(Path.Combine(root, "Templates", "Meeting.md"), "# Meeting\n\nAgenda.\n");
                    Directory.CreateDirectory(Path.Combine(root, "Archive"));
                    File.WriteAllText(Path.Combine(root, "Archive", "old.md"), "# Old\n");
                }
            });
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
            ResourceDictionary[] layers = ThemeManager.DictionariesFor(SlateTheme.Light, highContrast: false);
            for (int index = 0; index < layers.Length; index++)
            {
                Host.Shell.Resources.MergedDictionaries.Insert(index, layers[index]);
            }

            Switcher = Host.AttachQuickOpen();
            Sidebar = Host.AttachFilesSidebar();
            Workspace = Host.AttachWorkspace(_ => { }, "source.md");
            Workspace.ShellRegionHost = Host.Shell;
            Settle();
            Tab = Workspace.ActiveGroup.ActiveTab!;
            Tab.EditorInteractions!.RefreshMathRangesForTests();
            Tab.EditorInteractions.RefreshArtifactCacheForTests();
            Settle();
            if (activate)
            {
                Host.Shell.Activate();
                Settle();
            }
        }

        public CommandPaletteTests.ShippedShellHost Host { get; }

        public MainWindow Shell => Host.Shell;

        public WorkspaceViewModel Workspace { get; }

        public FilesSidebarViewModel Sidebar { get; }

        public QuickSwitcherViewModel Switcher { get; }

        public WorkspaceTabViewModel Tab { get; }

        public EditorInteractionCoordinator Interactions => Tab.EditorInteractions!;

        public SlateTextEditor Editor =>
            ShownShell.Descendants(Shell).OfType<SlateTextEditor>().First(editor => ReferenceEquals(editor.DataContext, Tab));

        /// <summary>The popover's Close, its first stop.</summary>
        public Button Close => InPopover<Button>(button => AutomationProperties.GetAutomationId(button) == "EditorPopoverClose")
            ?? throw new Xunit.Sdk.XunitException("the popover has no Close");

        public string Where => Describe(Keyboard.FocusedElement);

        public void FocusTheEditor()
        {
            Assert.True(Editor.FocusInputOwner(), "premise: the editor refused the keys");
            Settle();
        }

        /// <summary>Ctrl+E on the embed, waited until the preview has resolved with the keys
        /// on the popover's Close.</summary>
        public void OpenTheEmbedPreview()
        {
            SlateTextEditor editor = Editor;
            _ = editor.FocusInputOwner();
            editor.Select(SourceText.IndexOf("![[target", StringComparison.Ordinal) + 4, 0);
            Settle();
            _ = Host.Press(editor.TextArea, Key.E, ModifierKeys.Control);
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Interactions.IsPopoverOpen
                        && !Interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal)
                        && ReferenceEquals(Keyboard.FocusedElement, Close),
                    TimeSpan.FromSeconds(20)),
                $"premise: Ctrl+E did not open the preview with the keys on its Close (they are on {Where})");
            Settle();
        }

        /// <summary>Ctrl+Enter on the citation, waited until the keys are in its popover.</summary>
        public void OpenTheCitationPopover()
        {
            SlateTextEditor editor = Editor;
            _ = editor.FocusInputOwner();
            editor.Select(SourceText.IndexOf("[@doe]", StringComparison.Ordinal) + 2, 0);
            Settle();
            _ = Host.Press(editor.TextArea, Key.Enter, ModifierKeys.Control);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Interactions.IsPopoverOpen && KeysInPopover, TimeSpan.FromSeconds(10)),
                $"premise: Ctrl+Enter did not open the citation popover with the keys in it (they are on {Where})");
            Settle();
        }

        public bool KeysInPopover =>
            Layer is { } layer && Keyboard.FocusedElement is DependencyObject keys && IsWithin(keys, layer);

        public FrameworkElement? Layer =>
            ShownShell.Descendants(Shell).OfType<FrameworkElement>().FirstOrDefault(element =>
                AutomationProperties.GetAutomationId(element) == "EditorInteractionPopover" && ReferenceEquals(element.DataContext, Tab));

        public T? InPopover<T>(Func<T, bool> predicate)
            where T : DependencyObject =>
            Layer is { } layer ? ShownShell.Descendants(layer).OfType<T>().FirstOrDefault(predicate) : null;

        /// <summary>One of the eight surfaces opened by the route its chord or button takes.</summary>
        public void Open(ModalSurface surface)
        {
            switch (surface)
            {
                case ModalSurface.QuickOpen:
                    _ = Press(Key.O, ModifierKeys.Control);
                    break;
                case ModalSurface.CommandPalette:
                    _ = Press(Key.P, ModifierKeys.Control | ModifierKeys.Shift);
                    break;
                case ModalSurface.SearchOverlay:
                    _ = Press(Key.F, ModifierKeys.Control | ModifierKeys.Shift);
                    break;
                case ModalSurface.TemplatePicker:
                    _ = Press(Key.N, ModifierKeys.Control | ModifierKeys.Shift);
                    break;
                case ModalSurface.BulkRename:
                    _ = Press(Key.R, ModifierKeys.Control | ModifierKeys.Shift);
                    break;
                case ModalSurface.Settings:
                    _ = Press(Key.OemComma, ModifierKeys.Control);
                    break;
                case ModalSurface.CitationSummary:
                    _ = Press(Key.J, ModifierKeys.Control | ModifierKeys.Shift);
                    break;
                case ModalSurface.MoveTo:
                    // The Files toolbar's Move to… (Move To has no chord on Windows), with a
                    // note checked for it.
                    FileTreeNodeViewModel note = Sidebar.RootNodes.Single(row => row.Path == "target.md");
                    Assert.True(Sidebar.ToggleBatchSelection(note), "premise: target.md could not be checked");
                    Settle();
                    Assert.Same(Close, Keyboard.FocusedElement);
                    Sidebar.MoveToCommand.Execute(null);
                    Settle();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(surface), surface, null);
            }
        }

        public bool IsOpen(ModalSurface surface) => surface switch
        {
            ModalSurface.QuickOpen => Switcher.IsOpen,
            ModalSurface.CommandPalette => Host.Palette.IsOpen,
            ModalSurface.SearchOverlay => Host.Lifecycle.Search.IsOpen,
            ModalSurface.TemplatePicker => Workspace.TemplatePickerSheet is not null,
            ModalSurface.BulkRename => Workspace.BulkRenameSheet is not null,
            ModalSurface.Settings => Host.Lifecycle.SettingsSheet is not null,
            ModalSurface.CitationSummary => Workspace.CitationSummary is not null,
            ModalSurface.MoveTo => Sidebar.MoveToSheet is not null,
            _ => throw new ArgumentOutOfRangeException(nameof(surface), surface, null),
        };

        /// <summary>A key pressed on the element that holds the keys, through the window's
        /// routes; settled after.</summary>
        public bool Press(Key key, ModifierKeys modifiers = ModifierKeys.None)
        {
            IInputElement target = Keyboard.FocusedElement ?? Shell;
            bool handled = target is UIElement element ? Host.Press(element, key, modifiers) : Host.Press(target, key, modifiers);
            Settle();
            return handled;
        }

        /// <summary>A system key (F10, Alt and a letter) on the element that holds the keys.</summary>
        public bool PressSystem(Key key, ModifierKeys modifiers)
        {
            bool handled = Host.PressSystem(Keyboard.FocusedElement as UIElement ?? Shell, key, modifiers);
            Settle();
            return handled;
        }

        public void Settle()
        {
            for (int turn = 0; turn < 3; turn++)
            {
                Shell.UpdateLayout();
                PumpedDispatcher.Drain();
            }
        }

        public void Wait(int milliseconds)
        {
            _ = PumpedDispatcher.PumpUntil(() => false, TimeSpan.FromMilliseconds(milliseconds));
            Settle();
        }

        public static bool IsWithin(DependencyObject node, DependencyObject zone)
        {
            for (DependencyObject? at = node; at is not null;
                at = at is ContextMenu { PlacementTarget: { } target } ? target : at is Visual ? VisualTreeHelper.GetParent(at) ?? LogicalTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            {
                if (ReferenceEquals(at, zone))
                {
                    return true;
                }
            }

            return false;
        }

        public static string Describe(object? element) => element switch
        {
            null => "nothing",
            FrameworkElement framework => framework.GetType().Name
                + (AutomationProperties.GetAutomationId(framework) is { Length: > 0 } id ? $" ({id})" : string.Empty)
                + (AutomationProperties.GetName(framework) is { Length: > 0 } name ? $" '{name}'" : string.Empty),
            _ => element.GetType().Name,
        };

        public void Dispose() => Host.Dispose();
    }

    /// <summary>CB-39's late-seat shape (RevealInFilesTests' RevealShell) over the popover's
    /// note: the shipped shell with the Files sidebar attached through the lifecycle's own
    /// setter, its folder loads run through a gate a fact can hold, and the workspace's
    /// Reveal handed to the sidebar as the lifecycle hands it.</summary>
    private sealed class RevealBench : IDisposable
    {
        private TaskCompletionSource? _treeGate;

        public RevealBench()
        {
            Host = new ShownShell(
                ("source.md", SourceText),
                ("target.md", TargetText),
                ("a.md", "# A\n"),
                ("docs/n.md", "# N\n"),
                ("docs/other.md", "# Other\n"));
            Host.Workspace.IsRightPaneVisible = false;
            Sidebar = new FilesSidebarViewModel(
                Host.Session,
                _ => { },
                vaultRoot: Host.Root,
                localAppDataRoot: Path.Combine(Host.Root, "device-state"),
                treeWorker: RunTreeWork);
            PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion);
            SetFileSidebar(Sidebar);
            Host.Workspace.GraphRevealInSidebar = Sidebar.SelectPathFromSurface;
            Sidebar.OpenTargetRequested += (_, request) =>
            {
                Opens.Add(request.Path);
                Host.Workspace.OpenPath(request.Path, request.Target, fromSelection: !request.FocusEditor);
            };
            Host.Workspace.OpenPath("source.md");
            Host.Settle();
            Tab = Host.Workspace.ActiveGroup.ActiveTab!;
            Tab.EditorInteractions!.RefreshMathRangesForTests();
            Tab.EditorInteractions.RefreshArtifactCacheForTests();
            Host.Shell.Activate();
            Host.Settle();
        }

        public ShownShell Host { get; }

        public FilesSidebarViewModel Sidebar { get; }

        public WorkspaceTabViewModel Tab { get; }

        public EditorInteractionCoordinator Interactions => Tab.EditorInteractions!;

        public List<string> Opens { get; } = [];

        public Button Close =>
            ShownShell.Descendants(Host.Shell).OfType<FrameworkElement>()
                .Where(element => AutomationProperties.GetAutomationId(element) == "EditorInteractionPopover" && ReferenceEquals(element.DataContext, Tab))
                .SelectMany(layer => ShownShell.Descendants(layer).OfType<Button>())
                .First(button => AutomationProperties.GetAutomationId(button) == "EditorPopoverClose");

        private SlateTextEditor Editor =>
            ShownShell.Descendants(Host.Shell).OfType<SlateTextEditor>().First(editor => ReferenceEquals(editor.DataContext, Tab));

        public void FocusTheEditor()
        {
            Assert.True(Editor.FocusInputOwner(), "premise: the editor refused the keys");
            Host.Settle();
        }

        public void OpenTheEmbedPreview()
        {
            SlateTextEditor editor = Editor;
            editor.Select(SourceText.IndexOf("![[target", StringComparison.Ordinal) + 4, 0);
            Host.Settle();
            bool handled = false;
            CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () =>
            {
                PresentationSource source = PresentationSource.FromVisual(editor.TextArea)!;
                var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.E) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                editor.TextArea.RaiseEvent(preview);
                handled = preview.Handled;
                if (!handled)
                {
                    var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.E) { RoutedEvent = Keyboard.KeyDownEvent };
                    editor.TextArea.RaiseEvent(down);
                    handled = down.Handled;
                }
            });
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Interactions.IsPopoverOpen
                        && !Interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal)
                        && ReferenceEquals(Keyboard.FocusedElement, Close),
                    TimeSpan.FromSeconds(20)),
                $"premise: Ctrl+E (handled {handled}) did not open the preview with the keys on its Close (they are on {Bench.Describe(Keyboard.FocusedElement)})");
            Host.Settle();
        }

        public void HoldTreeWork() =>
            Volatile.Write(ref _treeGate, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public void ReleaseTreeWork() => Interlocked.Exchange(ref _treeGate, null)?.TrySetResult();

        public void SettleLoads()
        {
            for (int round = 0; round < 4; round++)
            {
                PumpedDispatcher.PumpUntilDrained(Sidebar.TreeRefreshCompletion);
                PumpedDispatcher.PumpUntilDrained(Sidebar.ChildExpansionCompletion);
                Host.Shell.UpdateLayout();
                PumpedDispatcher.Drain();
            }
        }

        private Task RunTreeWork(Action work, CancellationToken token) =>
            Volatile.Read(ref _treeGate) is { } gate ? RunAfter(gate.Task, work, token) : Task.Run(work, token);

        private static async Task RunAfter(Task gate, Action work, CancellationToken token)
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            await Task.Run(work, token).ConfigureAwait(false);
        }

        private void SetFileSidebar(FilesSidebarViewModel? sidebar) =>
            (typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.FileSidebar), System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                ?? throw new InvalidOperationException("FileSidebar is gone"))
            .SetValue(Host.Lifecycle, sidebar);

        public void Dispose()
        {
            ReleaseTreeWork();
            try
            {
                SetFileSidebar(null);
                PumpedDispatcher.PumpUntilDrained(Sidebar.BeginSessionShutdownAndCaptureWork().SessionWork);
            }
            finally
            {
                Host.Dispose();
            }
        }
    }
}
