// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>The shipped window, shown off-screen and never activated,
/// over a real workspace attached through the lifecycle's own setters —
/// with the theme's application layers beneath its own dictionaries (the
/// editor colours a link from them) and its placement kept in the fixture,
/// the <c>EmbedTitleRealizedSurfaceTests</c> shape.</summary>
internal sealed class ShownShell : IDisposable
{
    private readonly FixtureVault _fixture = FixtureVault.Create(0, "shown-shell");
    private readonly VaultSession _session;
    private readonly VaultLifecycleViewModel _lifecycle;
    private readonly System.Reflection.PropertyInfo _slot =
        typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.Workspace))
        ?? throw new InvalidOperationException("Workspace is gone");
    private readonly System.Reflection.PropertyInfo _open =
        typeof(VaultLifecycleViewModel).GetProperty(nameof(VaultLifecycleViewModel.IsVaultOpen))
        ?? throw new InvalidOperationException("IsVaultOpen is gone");

    /// <summary>The context the fact's thread had before the shell installed the
    /// window's, restored at <see cref="Dispose"/>; null when the shell installed none.</summary>
    private readonly SynchronizationContext? _contextBefore;
    private readonly bool _installedContext;

    public ShownShell(params (string Path, string Text)[] notes)
        : this(null, notes)
    {
    }

    /// <summary>With the answer an unsaved tab's close prompt gets, for a fact that
    /// closes one.</summary>
    public ShownShell(
        Func<WorkspaceTabViewModel, WorkspaceDirtyNavigationDecision>? dirtyCloseDecision,
        params (string Path, string Text)[] notes)
        : this(dirtyCloseDecision, startInteractionBackgroundWork: true, notes)
    {
    }

    /// <summary>Plan 47 CB-17b: with the workspace's interaction work run inline, for a fact
    /// on the Queries leaf. With background work on, the registry refresh reads on the pool
    /// and posts its publication to the workspace's own dispatcher (no test host has an
    /// <c>Application.Current</c>), so the lists change in a later turn than the caller's;
    /// inline it reads and publishes in the caller's turn, as RightPaneLeafRegionTests' own
    /// host runs it.</summary>
    public ShownShell(bool startInteractionBackgroundWork, params (string Path, string Text)[] notes)
        : this(null, startInteractionBackgroundWork, notes)
    {
    }

    /// <summary>Plan 47 CB-46 PR 46-21b (#2094): with the answer an open's unsaved prompt
    /// gets, for a fact on an open that meets it. A factory: a constructor taking it would
    /// be ambiguous beside the close prompt's for a null argument.</summary>
    public static ShownShell WithNavigationDecision(
        Func<WorkspaceTabViewModel, WorkspaceItemState, WorkspaceDirtyNavigationDecision> dirtyNavigationDecision,
        params (string Path, string Text)[] notes) =>
        new(null, startInteractionBackgroundWork: true, notes, dirtyNavigationDecision);

    private ShownShell(
        Func<WorkspaceTabViewModel, WorkspaceDirtyNavigationDecision>? dirtyCloseDecision,
        bool startInteractionBackgroundWork,
        (string Path, string Text)[] notes,
        Func<WorkspaceTabViewModel, WorkspaceItemState, WorkspaceDirtyNavigationDecision>? dirtyNavigationDecision = null)
    {
        Assert.Null(Application.Current);
        // #1832: the app's window thread always has the dispatcher's context, and every
        // panel the workspace makes captures it to publish on. A fact that installs none
        // (StaThread.Run) left them publishing from their pool threads.
        _contextBefore = SynchronizationContext.Current;
        if (_contextBefore is not System.Windows.Threading.DispatcherSynchronizationContext)
        {
            SynchronizationContext.SetSynchronizationContext(
                new System.Windows.Threading.DispatcherSynchronizationContext(
                    System.Windows.Threading.Dispatcher.CurrentDispatcher));
            _installedContext = true;
        }

        foreach ((string path, string text) in notes)
        {
            string full = Path.Combine(_fixture.Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        _session = VaultSession.OpenFilesystem(_fixture.Root);
        using (var cancel = new CancelToken())
        {
            _session.ScanInitial(cancel);
        }

        Workspace = new WorkspaceViewModel(
            _session,
            _fixture.Root,
            Array.Empty<string>,
            Announced.Add,
            announceRendered: RenderedAnnounced.Add,
            dirtyNavigationDecision: dirtyNavigationDecision,
            dirtyCloseDecision: dirtyCloseDecision,
            startInteractionBackgroundWork: startInteractionBackgroundWork);
        // Registers the pack: scheme and its application authority without
        // constructing an Application (TextBoxAccessibilityTests explains).
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
        Shell = new MainWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = 1200,
            Height = 800,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
        };
        System.Reflection.FieldInfo placement = typeof(MainWindow).GetField(
                "_windowPlacement", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            ?? throw new InvalidOperationException("MainWindow no longer holds its placement in _windowPlacement");
        placement.SetValue(
            Shell, new WindowPlacementManager(Shell, new WindowStateStore(Path.Combine(_fixture.Root, "window-state.json"))));
        ResourceDictionary[] layers = ThemeManager.DictionariesFor(SlateTheme.Light, highContrast: false);
        for (int index = 0; index < layers.Length; index++)
        {
            Shell.Resources.MergedDictionaries.Insert(index, layers[index]);
        }

        _lifecycle = Assert.IsType<VaultLifecycleViewModel>(Shell.DataContext);
        _lifecycle.ThemePreference = new ThemePreference(
            new AppPreferencesStore(Path.Combine(_fixture.Root, "preferences.json")),
            preference => ThemesApplied.Add(preference));
        _lifecycle.AccentPreference = new AccentPreference(
            new AppPreferencesStore(Path.Combine(_fixture.Root, "preferences.json")),
            accent => AccentsApplied.Add(accent));
        _slot.SetValue(_lifecycle, Workspace);
        _open.SetValue(_lifecycle, true);
        Shell.Show();
        Settle();
    }

    public MainWindow Shell { get; }

    /// <summary>The fixture's session, for a fact that writes history or
    /// registries before it acts.</summary>
    public VaultSession Session => _session;

    /// <summary>The fixture vault's folder, for a fact that builds a view model
    /// over the same vault (the Files sidebar an import fact attaches).</summary>
    internal string Root => _fixture.Root;

    /// <summary>A note's file rewritten on disk, as another program would.</summary>
    public void Rewrite(string path, string text) => File.WriteAllText(Path.Combine(_fixture.Root, path), text);

    /// <summary>A note's file as it is on disk. It is opened beside a writer, since the vault's
    /// own save may hold the file while a fact polls it (plan 47 CB-46, #2177).</summary>
    public string Read(string path)
    {
        using var stream = new FileStream(
            Path.Combine(_fixture.Root, path),
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public WorkspaceViewModel Workspace { get; }

    /// <summary>What the workspace has announced, in order.</summary>
    public List<A11yEvent> Announced { get; } = [];

    /// <summary>What the workspace's surfaces announced already rendered (a
    /// canvas's lines), in order.</summary>
    public List<RenderedAnnouncement> RenderedAnnounced { get; } = [];

    /// <summary>The window's lifecycle, for a fact on what lives there rather than on the
    /// workspace.</summary>
    public VaultLifecycleViewModel Lifecycle => _lifecycle;

    /// <summary>Each theme preference applied: there's no <see cref="ThemeManager"/> here.</summary>
    public List<string> ThemesApplied { get; } = new();

    /// <summary>The same for the accent.</summary>
    public List<string> AccentsApplied { get; } = new();

    public void Settle()
    {
        Shell.UpdateLayout();
        PumpedDispatcher.Drain();
    }

    /// <summary>The vault opened or closed as the lifecycle marks it —
    /// the welcome view and the workspace swap.</summary>
    public void SetVaultOpen(bool open)
    {
        _open.SetValue(_lifecycle, open);
        Settle();
    }

    /// <summary>The lifecycle's relay of the workspace's focus boundaries to
    /// the window, as <c>VaultLifecycleViewModel.InitializeWorkspace</c>
    /// subscribes it (a workspace attached through the setter has none).</summary>
    public void RelayFocusBoundaries()
    {
        var relay = (EventHandler<WorkspaceFocusBoundary>)Delegate.CreateDelegate(
            typeof(EventHandler<WorkspaceFocusBoundary>),
            _lifecycle,
            typeof(VaultLifecycleViewModel).GetMethod(
                "Workspace_FocusBoundaryRequested", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?? throw new InvalidOperationException("The lifecycle's boundary relay is gone"));
        Workspace.FocusBoundaryRequested += relay;
    }

    /// <summary>The welcome view shown with no workspace attached, as the
    /// lifecycle leaves it before an open.</summary>
    public void ShowWelcomeWithoutAWorkspace()
    {
        _open.SetValue(_lifecycle, false);
        _slot.SetValue(_lifecycle, null);
        Settle();
    }

    /// <summary>
    /// An open that completes in ONE dispatcher turn, in the lifecycle's own
    /// order (<c>VaultLifecycleViewModel.OpenVaultAsync</c> when its load has
    /// finished before its await): the vault marked open — the welcome view
    /// collapsing under the keys — then the workspace attached and the REAL
    /// <c>WorkspaceReady</c> raised, which queues the window's launch landing.
    /// Nothing is pumped between them.
    /// </summary>
    public void OpenVaultInOneTurn()
    {
        _open.SetValue(_lifecycle, true);
        _slot.SetValue(_lifecycle, Workspace);
        var ready = (EventHandler?)typeof(VaultLifecycleViewModel)
            .GetField(nameof(VaultLifecycleViewModel.WorkspaceReady), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?
            .GetValue(_lifecycle);
        Assert.NotNull(ready);
        ready(_lifecycle, EventArgs.Empty);
    }

    /// <summary>A leaf body, by its name or its automation id.</summary>
    public FrameworkElement Body(string name) =>
        Shell.FindName(name) as FrameworkElement
            ?? Descendants(Shell).OfType<FrameworkElement>().Single(element => AutomationProperties.GetAutomationId(element) == name);

    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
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

    /// <summary>The ring's landing of <paramref name="region"/>, silently —
    /// no line, no fall-through (W7-7 PR 8's tri-state answer): whether the
    /// keys are in it now.</summary>
    public bool Land(ShellRegionKind region) => LandRegion(Shell, region);

    /// <summary><see cref="Land"/> for any shell.</summary>
    public static bool LandRegion(MainWindow shell, ShellRegionKind region) =>
        ((IShellRegionHost)shell).TryLand(region, static () => { }, static () => { }) == ShellRegionLanding.Landed;

    /// <summary>Every keyboard focus change in the shell from here.</summary>
    public List<IInputElement> RecordFocusChanges()
    {
        var changes = new List<IInputElement>();
        Keyboard.AddGotKeyboardFocusHandler(Shell, (_, e) => changes.Add(e.NewFocus));
        return changes;
    }

    public void Dispose()
    {
        try
        {
            _open.SetValue(_lifecycle, false);
            _slot.SetValue(_lifecycle, null);
            Shell.Close();
            Workspace.Dispose();
        }
        finally
        {
            _session.Dispose();
            _fixture.Dispose();
            if (_installedContext)
            {
                SynchronizationContext.SetSynchronizationContext(_contextBefore);
            }
        }
    }
}
