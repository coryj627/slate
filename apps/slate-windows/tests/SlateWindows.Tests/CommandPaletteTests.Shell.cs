// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Canvas;
using SlateWindows.Commands;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// #1275 codex round 2, finding 2 — contract P9's modal-surface invariant
/// in the shipped shell: a palette command that opens its own surface
/// leaves that surface the ONE open modal when Enter's dispatcher turn
/// ends, and keyboard focus goes straight into its field, visibly, while
/// the palette's recents write is still parked on the lane.
/// </summary>
public sealed partial class CommandPaletteTests
{
    /// <summary>
    /// Enter on the palette's Quick Open or Search row, with the palette's
    /// own lane busy so the recents write cannot land. At every step the
    /// fact asserts which modal is open — exactly one — and where keyboard
    /// focus is: the palette's field before Enter; the picker, alone, in
    /// the same turn as Enter; the picker's field, on screen, once the
    /// queued focus has run, with no stop on the way (not the collapsed
    /// palette, not the window); and unchanged after the write lands.
    /// </summary>
    [Theory]
    [InlineData(ChordTable.Ids.QuickOpen)]
    [InlineData(ChordTable.Ids.ToggleSearch)]
    public void APaletteOpenedPickerIsTheOneOpenModalWhileTheRecentsWriteIsParked(string commandId) =>
        RunSta(() =>
        {
            using var host = new PaletteShellHost();
            bool quickOpen = commandId == ChordTable.Ids.QuickOpen;
            TextBox pickerField = quickOpen
                ? host.Shell.QuickSwitcherSearchTextBox
                : host.Shell.SearchOverlaySearchTextBox;
            ModalSurface picker = quickOpen ? ModalSurface.QuickOpen : ModalSurface.SearchOverlay;

            // Before Enter: the palette is the one modal, its field focused.
            host.OpenThePalette();
            host.AssertTheOneOpenModalIs(ModalSurface.CommandPalette);
            host.AssertFocusIsOn(host.Shell.CommandPaletteSearchTextBox);
            host.Palette.Select(Assert.Single(host.Palette.Rows, row => row.Id == commandId));

            // Enter, with the lane parked: the write cannot land.
            ManualResetEventSlim lane = host.ParkTheLane();
            host.PressEnterInThePalette();

            // The same dispatcher turn: the palette has retired and the
            // picker is the one modal; the write has not landed.
            Assert.False(host.Palette.IsOpen);
            host.AssertTheOneOpenModalIs(picker);
            Assert.False(host.Palette.RecordCompletion.IsCompleted);
            Assert.DoesNotContain(commandId, host.PersistedRecents());

            // The queued focus runs: the picker's field, on screen, and
            // nothing in between.
            host.Settle();
            host.AssertTheOneOpenModalIs(picker);
            host.AssertFocusIsOn(pickerField);
            Assert.Equal([pickerField], host.FocusChangesSinceEnter);

            // The write lands: the recent exists, and nothing moves.
            lane.Set();
            PumpedDispatcher.PumpUntilDrained(host.Palette.RecordCompletion);
            host.Settle();
            Assert.Contains(commandId, host.PersistedRecents());
            host.AssertTheOneOpenModalIs(picker);
            host.AssertFocusIsOn(pickerField);
            Assert.Equal([pickerField], host.FocusChangesSinceEnter);
        });

    /// <summary>#1673's sibling: the host's teardown waits for the lane
    /// item it let go, and so for the work queued behind it. The item is
    /// parked, then released by the teardown, and stands on the lane until
    /// the teardown says it is waiting or says the session is gone; the
    /// witness counts an item let through only by the second.</summary>
    [Fact]
    public void DisposingTheShellHostWaitsForTheLaneItReleased() =>
        RunSta(() =>
        {
            var host = new PaletteShellHost();
            TeardownWitness teardown = host.Teardown;
            try
            {
                host.HoldTheLaneAtTeardown();
                _ = host.ParkTheLane();
            }
            finally
            {
                host.Dispose();
            }

            teardown.AssertTheTeardownWaited("the lane item the host released");
        });

    /// <summary>
    /// The shipped shell — the real <see cref="MainWindow"/>, its XAML,
    /// lifecycle, handlers, registry and commands — over a scanned fixture
    /// vault, with the palette's recents file inside the fixture and its
    /// production lane in the fact's hands. The unshown MainWindow has no
    /// HWND and cannot hold keyboard focus, so its content is lifted into
    /// an off-screen window that is shown and activated (MoveToFocusTests'
    /// technique, applied to the whole shell). Nothing reaches the user's
    /// %LOCALAPPDATA%: the vault is attached without OpenVaultAsync, so no
    /// recent-vaults write, and the unshown shell persists no placement.
    /// </summary>
    private sealed class PaletteShellHost : IDisposable
    {
        private readonly CancellationToken _fact = StaThread.Current;
        private readonly FixtureVault _fixture = FixtureVault.Create(1, "palette-shell");
        private readonly Func<bool> _priorOverlayProbe = CanvasSurfaceView.ShellOverlayIsOpen;
        private readonly List<ManualResetEventSlim> _gates = [];
        private readonly VaultSession _session;
        private readonly QuickSwitcherViewModel _switcher;
        private readonly VaultLifecycleViewModel _lifecycle;
        private readonly Window _window;
        private readonly string _recentsPath;
        private WorkspaceViewModel? _workspace;
        private bool _holdTheLaneAtTeardown;

        /// <param name="seed">Writes extra files into the fixture vault before
        /// it is opened and scanned.</param>
        public PaletteShellHost(Action<string>? seed = null)
        {
            Assert.Null(Application.Current);
            seed?.Invoke(_fixture.Root);
            _session = VaultSession.OpenFilesystem(_fixture.Root);
            using (var cancel = new CancelToken())
            {
                _session.ScanInitial(cancel);
            }

            _recentsPath = Path.Combine(_fixture.Root, "device-state", "command-palette-recents.json");
            Lane = new CommandPaletteWorkLane();
            Shell = new MainWindow(new CommandPaletteRecentsStore(_recentsPath), Lane);
            _lifecycle = Assert.IsType<VaultLifecycleViewModel>(Shell.DataContext);
            _switcher = new QuickSwitcherViewModel(
                _session,
                _fixture.Root,
                _ => { },
                localAppDataRoot: _fixture.Root);

            // A vault, as far as the palette, Quick Open and Search ask: the
            // session and root the search source reads, the flag the palette
            // and the availability gate read, and the switcher the Quick
            // Open command resolves — each through the lifecycle's own
            // setter where it has one, so the shell observes the change.
            SetField("_session", _session);
            SetField("_vaultPath", _fixture.Root);
            SetProperty(nameof(VaultLifecycleViewModel.IsVaultOpen), true);
            SetProperty(nameof(VaultLifecycleViewModel.QuickSwitcher), _switcher);

            // Everything the palette hands the shell's one announcement
            // funnel, recorded on its way there: the funnel itself raises
            // UIA notifications no in-process fact can hear.
            FieldInfo announce = typeof(CommandPaletteViewModel).GetField(
                    "_announce", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("CommandPaletteViewModel._announce is gone");
            var funnel = (Action<A11yEvent>)announce.GetValue(Palette)!;
            announce.SetValue(Palette, (Action<A11yEvent>)(announcement =>
            {
                Heard.Add(announcement);
                funnel(announcement);
            }));

            UIElement content = Assert.IsAssignableFrom<UIElement>(Shell.Content);
            Shell.Content = null;
            Sentinel = new TextBox { Text = "Focus starts here" };
            var root = new Grid();
            root.Children.Add(Sentinel);
            root.Children.Add(content);
            _window = new Window
            {
                Content = root,
                DataContext = _lifecycle,
                Width = 1120,
                Height = 720,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20_000,
                Top = -20_000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
            };
            // The app merges its theme into Application.Resources; the host's
            // own resources stand in (MenuItemForegroundTests' shape) so the
            // process-wide theme is left alone — the editor a dirty
            // workspace realizes asks for its brushes.
            _window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(
                    "pack://application:,,,/SlateWindows;component/Themes/Slate.Light.xaml",
                    UriKind.Absolute),
            });
            _window.AddHandler(
                Keyboard.GotKeyboardFocusEvent,
                new KeyboardFocusChangedEventHandler(Window_GotKeyboardFocus),
                handledEventsToo: true);
            _window.Show();
            _window.Activate();
            Settle();
            Assert.True(
                Sentinel.Focus() && ReferenceEquals(Sentinel, Keyboard.FocusedElement),
                "keyboard premise: the host window could not take focus — another "
                + "process holds the foreground");
        }

        public MainWindow Shell { get; }

        public CommandPaletteWorkLane Lane { get; }

        /// <summary>#1673: what this host's teardown did for the lane work
        /// it let go.</summary>
        public TeardownWitness Teardown { get; } = new();

        /// <summary>#1673: a parking item, once released, stands on the lane
        /// until this host's teardown waits for the lane or its session is
        /// gone, so whatever is queued behind it runs only then.</summary>
        public void HoldTheLaneAtTeardown() => Volatile.Write(ref _holdTheLaneAtTeardown, true);

        public TextBox Sentinel { get; }

        public CommandPaletteViewModel Palette => _lifecycle.Palette;

        public VaultLifecycleViewModel Lifecycle => _lifecycle;

        /// <summary>A path in the fixture, for a fact's device state.</summary>
        public string FileInFixture(string name) => Path.Combine(_fixture.Root, name);

        /// <summary>The window the shell's content lives in — the owner a
        /// real dialog over the shell takes.</summary>
        public Window Window => _window;

        /// <summary>What the palette has announced, in order.</summary>
        public List<A11yEvent> Heard { get; } = [];

        /// <summary>A workspace with <c>note0.md</c> open and edited, attached
        /// through the lifecycle's own setter so the shell observes it — what
        /// the unsaved-changes prompt on close needs.</summary>
        public WorkspaceViewModel AttachDirtyWorkspace()
        {
            _workspace = new WorkspaceViewModel(
                _session,
                _fixture.Root,
                () => [],
                _ => { },
                startInteractionBackgroundWork: false,
                preferencesStore: new AppPreferencesStore(Path.Combine(_fixture.Root, "preferences.json")));
            SetProperty(nameof(VaultLifecycleViewModel.Workspace), _workspace);
            _workspace.OpenPath("note0.md");
            _workspace.ActiveGroup.ActiveTab!.Text += "\nUnsaved.";
            Assert.True(_workspace.HasDirtyTabs);
            return _workspace;
        }

        /// <summary>A workspace with no tab open, attached through the lifecycle's own setter,
        /// so the shell shows the empty pane's launcher. <paramref name="dirtyCloseDecision"/>
        /// answers an unsaved tab's close prompt, for a fact that closes one.</summary>
        public WorkspaceViewModel AttachEmptyWorkspace(
            Func<WorkspaceTabViewModel, WorkspaceDirtyNavigationDecision>? dirtyCloseDecision = null)
        {
            _workspace = new WorkspaceViewModel(
                _session,
                _fixture.Root,
                () => [],
                _ => { },
                dirtyCloseDecision: dirtyCloseDecision,
                startInteractionBackgroundWork: false,
                preferencesStore: new AppPreferencesStore(Path.Combine(_fixture.Root, "preferences.json")));
            SetProperty(nameof(VaultLifecycleViewModel.Workspace), _workspace);
            return _workspace;
        }

        /// <summary>A workspace with the canvas at <paramref name="path"/> open
        /// as the active tab — its document synchronous, as a workspace
        /// without interaction background work makes it — attached through
        /// the lifecycle's own setter so the shell shows it; every canvas
        /// sentence goes to <paramref name="announced"/>.</summary>
        public CanvasDocumentViewModel AttachCanvasWorkspace(
            string path, Action<RenderedAnnouncement> announced)
        {
            _workspace = new WorkspaceViewModel(
                _session,
                _fixture.Root,
                () => [],
                _ => { },
                startInteractionBackgroundWork: false,
                preferencesStore: new AppPreferencesStore(Path.Combine(_fixture.Root, "preferences.json")),
                announceRendered: announced);
            SetProperty(nameof(VaultLifecycleViewModel.Workspace), _workspace);
            _workspace.OpenPath(path);
            Settle();
            return Assert.IsType<CanvasDocumentViewModel>(_workspace.ActiveGroup.ActiveTab?.Canvas);
        }

        /// <summary>The one canvas surface the shell shows.</summary>
        public CanvasSurfaceView CanvasSurface()
        {
            var found = new List<CanvasSurfaceView>();
            void Walk(DependencyObject parent)
            {
                for (int index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
                {
                    DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
                    if (child is CanvasSurfaceView surface)
                    {
                        found.Add(surface);
                    }
                    else
                    {
                        Walk(child);
                    }
                }
            }

            Walk(_window);
            return Assert.Single(found);
        }

        /// <summary>Every element that took keyboard focus since the last
        /// <see cref="PressEnterInThePalette"/>, in order.</summary>
        public List<IInputElement> FocusChangesSinceEnter { get; } = [];

        /// <summary>Open, pump until the open's rows have published, and let
        /// the palette's queued focus run.</summary>
        public void OpenThePalette()
        {
            Palette.Open();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !Palette.IsRankPending, TimeSpan.FromSeconds(10)),
                "the palette's rows never published");
            Settle();
        }

        /// <summary>Hands the palette's lane an item that holds it until the
        /// fact releases the returned gate; returns once the item runs, so
        /// anything handed over afterwards waits behind it.</summary>
        public ManualResetEventSlim ParkTheLane()
        {
            var gate = new ManualResetEventSlim(false);
            _gates.Add(gate);
            using var running = new ManualResetEventSlim(false);
            _ = Lane.Run(
                () =>
                {
                    running.Set();
                    bool released = Parks.Hold(gate, _fact);
                    if (Volatile.Read(ref _holdTheLaneAtTeardown))
                    {
                        _ = Teardown.Hold();
                    }
                    return released;
                },
                CancellationToken.None);
            Assert.True(running.Wait(TimeSpan.FromSeconds(10)), "the lane never picked up the parking item");
            return gate;
        }

        /// <summary>Enter through the palette field's own key route.</summary>
        public void PressEnterInThePalette()
        {
            FocusChangesSinceEnter.Clear();
            TextBox field = Shell.CommandPaletteSearchTextBox;
            PresentationSource source = PresentationSource.FromVisual(field)
                ?? throw new InvalidOperationException("the palette field has no presentation source");
            var press = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Enter)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            field.RaiseEvent(press);
            Assert.True(press.Handled, "the palette's key route did not take Enter");
        }

        /// <summary>Exactly one of the three surfaces this shell can open is
        /// open — in its view model and on screen — and it is the shell's
        /// topmost modal.</summary>
        public void AssertTheOneOpenModalIs(ModalSurface expected)
        {
            var open = new List<ModalSurface>();
            if (Palette.IsOpen)
            {
                open.Add(ModalSurface.CommandPalette);
            }

            if (_switcher.IsOpen)
            {
                open.Add(ModalSurface.QuickOpen);
            }

            if (_lifecycle.Search.IsOpen)
            {
                open.Add(ModalSurface.SearchOverlay);
            }

            Assert.Equal([expected], open);
            Assert.Equal(expected, Shell.OpenModalSurface);
            Assert.Equal(
                Palette.IsOpen ? Visibility.Visible : Visibility.Collapsed,
                Shell.CommandPaletteOverlay.Visibility);
            Assert.Equal(
                _switcher.IsOpen ? Visibility.Visible : Visibility.Collapsed,
                Shell.QuickSwitcherOverlay.Visibility);
            Assert.Equal(
                _lifecycle.Search.IsOpen ? Visibility.Visible : Visibility.Collapsed,
                Shell.SearchOverlay.Visibility);
        }

        public void AssertFocusIsOn(TextBox field)
        {
            Assert.Same(field, Keyboard.FocusedElement);
            Assert.True(field.IsVisible, $"{field.Name} holds focus but is not on screen");
        }

        /// <summary>The recents the file on disk holds.</summary>
        public string[] PersistedRecents() => new CommandPaletteRecentsStore(_recentsPath).Load();

        /// <summary>Layout, then everything queued — the Input-priority
        /// focus hand-offs included — twice over.</summary>
        public void Settle()
        {
            _window.UpdateLayout();
            PumpedDispatcher.Drain();
            _window.UpdateLayout();
            PumpedDispatcher.Drain();
        }

        public void Dispose()
        {
            foreach (ManualResetEventSlim gate in _gates)
            {
                gate.Set();
            }

            try
            {
                // #1673: the lane items just let go, and the recents write
                // queued behind them, end before anything closes: they read
                // the session and write into the vault folder, and the
                // shell's own wait for the lane gives up after five seconds.
                Teardown.DrainBeforeTheSessionGoes(Lane.WhenIdle);
            }
            finally
            {
                // The lane gates are left to the collector: an item still
                // waking on one must not meet a disposed event.
                CloseTheShellThenTheSession();
            }
        }

        private void CloseTheShellThenTheSession()
        {
            try
            {
                _window.RemoveHandler(
                    Keyboard.GotKeyboardFocusEvent,
                    new KeyboardFocusChangedEventHandler(Window_GotKeyboardFocus));
                // Close what the fact opened, so their background work stops
                // with them, then detach the borrowed vault state before the
                // shell's own teardown runs.
                _switcher.Dismiss();
                _lifecycle.Search.Close();
                if (_workspace is not null)
                {
                    SetProperty(nameof(VaultLifecycleViewModel.Workspace), null);
                    _workspace.Dispose();
                }

                SetProperty(nameof(VaultLifecycleViewModel.QuickSwitcher), null);
                SetProperty(nameof(VaultLifecycleViewModel.IsVaultOpen), false);
                SetField("_session", null);
                SetField("_vaultPath", string.Empty);
                _window.Close();
                Shell.Close();
                PumpedDispatcher.Drain();
                _switcher.Dispose();
                _session.Dispose();
                Teardown.SessionGone();
                _fixture.Dispose();
            }
            finally
            {
                CanvasSurfaceView.ShellOverlayIsOpen = _priorOverlayProbe;
            }
        }

        private void Window_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
            FocusChangesSinceEnter.Add(e.NewFocus);

        private void SetField(string name, object? value) =>
            (typeof(VaultLifecycleViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone"))
            .SetValue(_lifecycle, value);

        private void SetProperty(string name, object? value) =>
            (typeof(VaultLifecycleViewModel).GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone"))
            .SetValue(_lifecycle, value);
    }
}
