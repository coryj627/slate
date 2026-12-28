// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using uniffi.slate_uniffi;

namespace SlateWindows;

public partial class App : Application
{
    private ThemeManager? _themeManager;
    private TextScaleService? _textScale;
    private SingleInstanceCoordinator? _singleInstanceCoordinator;
    private MainWindow? _mainWindow;

    /// <summary>WB-29 §4: one bounded flush, no prompt, and the session end
    /// is never cancelled. WPF's own shutdown then raises the window's Closing,
    /// which runs the ordinary application close.</summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _mainWindow?.FlushHotExitForSessionEnd();
        base.OnSessionEnding(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Standing host obligation (w0 baseline): route native stderr, and
        // managed Console.Error with it, into the durable app log before
        // anything else. The MathML bridge and the DPI probe below can each
        // write a diagnostic, which a windowed process would otherwise lose.
        // The redirect reads only SLATE_LOG_DIR and SlateDeviceState.Root.
        // HostLoggingCensus holds it as the first statement.
        HostLog.RedirectNativeStderrToAppLog();
        // W1-1 Mica policy: every text-bearing Slate surface has a solid,
        // token-backed background. Disable Fluent's window backdrop so it
        // cannot bleed into those measurable text/background pairs.
        AppContext.SetSwitch(
            "Switch.System.Windows.Appearance.DisableFluentThemeWindowBackdrop",
            true);
        // W3-2 (gap G23): register the MathML custom UIA property and
        // install its peer bridge BEFORE any window or peer exists.
        // Guarded internally — never throws; the smoke test fails
        // loudly in CI if the bridge cannot install.
        Reading.MathMlUiaProperty.Initialize();
        // #2067: every WPF text field's Text pattern answers an array where
        // WPF's own answers null, so Narrator speaks a selection. Installed
        // before any window or peer exists and guarded the same way.
        TextFieldTextPattern.Initialize();
        // #1106: the Fluent TextBox clear button publishes a private-use
        // icon glyph as its accessible name. Registered here, before any
        // window exists, because it is a class handler for every TextBox
        // the app will ever create.
        TextBoxAccessibility.Install();
        TextBoxSelection.Install();
        if (!DpiAwarenessProbe.EnsurePerMonitorV2())
        {
            HostLog.Write(HostDiagnosticEvent.DpiAwarenessFailed);
        }

        // Install the host_logging sink, so slate-core's non-fatal
        // diagnostics surface in the log the redirect above opened. Verbose
        // only for debug builds: a release install pins the sink at warn
        // (privacy floor, host_logging.rs).
#if DEBUG
        SlateUniffiMethods.InitHostLogging(@verbose: true);
#else
        SlateUniffiMethods.InitHostLogging(@verbose: false);
#endif

        // Explicit dictionaries instead of the still-experimental ThemeMode
        // API. ThemeManager also swaps both Fluent and Slate token layers on
        // live Windows Contrast transitions.
        _textScale = new TextScaleService();
        TextScaleService.Current = _textScale;
        // DS-10: the store first, so the first paint is the chosen theme.
        AppPreferencesState preferences = new AppPreferencesStore().Load();
        _themeManager = new ThemeManager(this, preferences.Theme, preferences.AccentColor);

        if (e.Args.Contains("--census-dpi-probe"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            var probeWindow = new Window
            {
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
            };
            IntPtr probeHandle = new WindowInteropHelper(probeWindow).EnsureHandle();
            bool isPerMonitorV2 = DpiAwarenessProbe.IsWindowPerMonitorV2(probeHandle);
            probeWindow.Close();
            Shutdown(isPerMonitorV2 ? 0 : 1);
            return;
        }

        if (e.Args.Contains("--census-theme-probe"))
        {
            ThemeManager.ValidateResourceDictionaries();
            Shutdown(0);
            return;
        }

        // Census hook (HostLoggingCensus): exercise the real WinExe
        // startup path — trigger the deterministic palette-recents warn
        // and exit before any window shows, so the census can assert the
        // diagnostic reached the app log of the production binary.
        // 7602404452.1: a managed line, then the native warn again, so the
        // census also sees each writer's lines land after the other's.
        if (e.Args.Contains("--census-log-probe"))
        {
            _ = SlateUniffiMethods.PaletteRecentsDecode(new byte[(1 << 16) + 1]);
            Console.Error.WriteLine("census-log-probe: a managed line after the native warn");
            _ = SlateUniffiMethods.PaletteRecentsDecode(new byte[(1 << 16) + 1]);
            Shutdown(0);
            return;
        }

        string? censusInstanceIdentity =
            Environment.GetEnvironmentVariable("SLATE_CENSUS_INSTANCE_ID");
        _singleInstanceCoordinator = string.IsNullOrEmpty(censusInstanceIdentity)
            ? SingleInstanceCoordinator.CreateForCurrentUser()
            : new SingleInstanceCoordinator(censusInstanceIdentity);
        if (!_singleInstanceCoordinator.IsPrimary)
        {
            bool delivered = _singleInstanceCoordinator.SendActivation(
                e.Args,
                TimeSpan.FromSeconds(3));
            if (!delivered)
            {
                HostLog.Write(HostDiagnosticEvent.ActivationDeliveryFailed);
            }

            Shutdown(delivered ? 0 : 1);
            return;
        }

        string? activationCensusOutput = ActivationArguments.OptionValue(
            e.Args,
            "--census-single-instance-primary");
        if (activationCensusOutput is not null)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            _singleInstanceCoordinator.StartListening(arguments =>
            {
                try
                {
                    File.WriteAllBytes(
                        activationCensusOutput,
                        JsonSerializer.SerializeToUtf8Bytes(arguments));
                }
                finally
                {
                    _ = Dispatcher.InvokeAsync(() => Shutdown(0));
                }
            });
            File.WriteAllText(activationCensusOutput + ".ready", "ready");
            return;
        }

        // #1435: the sidebar write journal journals into the user's local app
        // data only here, before any vault opens; any other process (a test
        // host) keeps a private temporary folder.
        SidebarWriteJournal.InstallProductionLocation();
        // WB-29 §1: the hot-exit store too; a test host keeps today's prompt.
        HotExitStoreHost.InstallProductionLocation();
        base.OnStartup(e);
        _mainWindow = new MainWindow();
        _themeManager?.WatchSystemAccent(_mainWindow);
        _singleInstanceCoordinator.StartListening(QueueActivation);
        _mainWindow.Show();

        string? initialVaultPath = ActivationArguments.FindVaultPath(e.Args);
        if (initialVaultPath is not null)
        {
            _ = _mainWindow.ActivateFromExternalRequestAsync(initialVaultPath);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // #1435: let the sidebar write journal's queued lines land (bounded).
        // Every pending line was already on disk before its rename ran; one
        // lost here only replays an entry once more.
        _ = SidebarWriteJournal.Shared.WhenIdle().Wait(TimeSpan.FromSeconds(2));
        _singleInstanceCoordinator?.Dispose();
        _themeManager?.Dispose();
        _textScale?.Dispose();
        base.OnExit(e);
    }

    private void QueueActivation(string[] arguments)
    {
        string? vaultPath = ActivationArguments.FindVaultPath(arguments);
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_mainWindow is not null)
            {
                _ = _mainWindow.ActivateFromExternalRequestAsync(vaultPath);
            }
        });
    }
}
