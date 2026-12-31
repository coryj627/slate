// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Windows app-log adapter for slate-core's host_logging stderr sink
// (w0_spec §W0-3 item 4, #715). The core sink writes native fd 2 by
// design (#507 defers per-platform bridges); a WinExe has no console, so
// without redirection every non-fatal diagnostic would be discarded.
// This thin host adapter points the process stderr handle at a durable
// log file before the sink is installed — platform I/O plumbing only,
// no logging policy (ADR 13 "C# may contain" list).

using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SlateWindows;

internal enum HostDiagnosticEvent
{
    ActivationDeliveryFailed,
    AnnouncementLaunchSettled,
    AnnouncementListenerState,
    AnnouncementReplay,
    AnnouncementSource,
    CanvasCardTextReadFailed,
    CanvasModeDepartureFailed,
    CanvasModeTeardownFailed,
    CanvasRowsRepublishFailed,
    ClipboardCopyFailed,
    DpiAwarenessFailed,
    DpiCensusFailed,
    EditorArtifactCacheRefreshFailed,
    ReadingChordActionFailed,
    ReadingChordSeen,
    ReadingChordDispatched,
    ReadingRefreshTerminalFailure,
    EditorCitationCacheRefreshFailed,
    EditorEmbedPreviewDeferredForArtifacts,
    EditorEmbedPreviewDeferredForMath,
    EditorEmbedPreviewOpened,
    EditorEmbedPreviewRejectedDirty,
    EditorEmbedPreviewRejectedMath,
    EditorEmbedPreviewRejectedNoLink,
    EditorEmbedPreviewRejectedNoSpan,
    EditorEmbedPreviewRejectedSourceStale,
    EditorEmbedPreviewRejectedStale,
    EditorEmbedPreviewRejectedUnavailable,
    EditorEmbedPreviewRequested,
    EditorMathRefreshFailed,
    EditorPopoverCarryFailed,
    EditorSaveIntegrityBlocked,
    FileRecentsPersistFailed,
    GraphConfigDecodeFailed,
    GraphConfigPersistFailed,
    GraphConfigReadFailed,
    GraphLayoutRefreshFailed,
    GraphTopologyFetchFailed,
    HotExitStoreUnavailable,
    MonitorEnumerationFailed,
    PaletteQueryChangeTimed,
    PaletteWorkFailed,
    QuickOpenRankingFailed,
    RecentVaultJumpListUpdateFailed,
    RecentVaultsPayloadRejected,
    RecentVaultsPersistFailed,
    SidebarBulkExpansionFailed,
    SidebarBulkExpansionShutdownFailed,
    SidebarChildExpansionFailed,
    SidebarChildExpansionShutdownFailed,
    SidebarFilterFailed,
    SidebarFilterShutdownFailed,
    SidebarImportFailed,
    SidebarImportPickerFailed,
    SidebarImportShutdownFailed,
    SidebarMoveToFailed,
    SidebarMoveToShutdownFailed,
    SidebarTreeRefreshFailed,
    SidebarTreeRefreshShutdownFailed,
    SidebarOrganizationPersistFailed,
    SidebarPinsPersistFailed,
    SidebarRevealSeatFailed,
    SidebarShortcutsPersistFailed,
    SidebarWriteJournalFailed,
    SingleInstanceActivationFailed,
    SingleInstanceActivationTimedOut,
    SvgDecodeAbandoned,
    SvgDecodeCheckFailed,
    SvgDecodeRefusedAtCap,
    SvgDecodeRefusedForCost,
    SvgDecodeRefusedPastDeadline,
    SvgDecodeRefusedRemembered,
    SvgDecodeWaitFailed,
    VaultCommandFailed,
    VaultEventFailed,
    VaultRescanFailed,
    VaultRescanStarted,
    ChangeFeedRegisterFailed,
    VaultWatchUnavailable,
    VaultListenerUnregisterFailed,
    WindowPositionFailed,
    WindowStatePersistFailed,
    AppPreferencesPersistFailed,
    MathMlUiaPropertyUnavailable,
    TextFieldTextPatternUnavailable,
    WorkspacePersistFailed,
    NativeStderrRedirectFailed,
}

internal static class HostLog
{
    private const int StdErrorHandle = -12; // STD_ERROR_HANDLE
    private const uint FileAppendData = 0x0004; // FILE_APPEND_DATA, without FILE_WRITE_DATA
    private const uint FileReadAttributes = 0x0080; // FILE_READ_ATTRIBUTES, for the stream's length
    private const uint Synchronize = 0x0010_0000; // SYNCHRONIZE
    private const uint FileShareReadWrite = 0x1 | 0x2; // FILE_SHARE_READ | FILE_SHARE_WRITE
    private const uint OpenAlways = 4; // OPEN_ALWAYS
    private const uint FileAttributeNormal = 0x80; // FILE_ATTRIBUTE_NORMAL

    // DllImport rather than LibraryImport: the app project compiles
    // without AllowUnsafeBlocks, and neither P/Invoke needs generated
    // marshalling (CreateFileW is declared as HotExitStoreHost declares it).
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetStdHandle(int nStdHandle, IntPtr hHandle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    // Keeps the sink stream alive for the process lifetime; the OS handle
    // backs the redirected fd 2.
    private static FileStream? _sink;

    /// <summary>
    /// The app-log directory: SLATE_LOG_DIR when set (censuses point it
    /// at a temp dir), else the device-state root's <c>logs</c>
    /// (<see cref="SlateDeviceState.Root"/>, %LOCALAPPDATA%\Slate\logs
    /// unless SLATE_LOCAL_APP_DATA moves it).
    /// </summary>
    public static string LogDirectory =>
        ResolveLogDirectory(Environment.GetEnvironmentVariable("SLATE_LOG_DIR"));

    /// <summary>An empty or whitespace SLATE_LOG_DIR is unset, as
    /// <see cref="SlateDeviceState.Resolve"/> treats SLATE_LOCAL_APP_DATA:
    /// <c>Directory.CreateDirectory</c> refuses a blank path with an
    /// <c>ArgumentException</c>, which the redirect's catch arms do not take,
    /// so a blank value stopped the app at startup.</summary>
    internal static string ResolveLogDirectory(string? overrideValue) =>
        string.IsNullOrWhiteSpace(overrideValue)
            ? Path.Combine(SlateDeviceState.Root, "logs")
            : overrideValue;

    /// <summary>
    /// Redirect native stderr (fd 2) into the durable app log so
    /// slate-core diagnostics survive in a windowed process. Call before
    /// InitHostLogging. Failure to redirect must not stop the app. When
    /// Windows refuses the native redirect, managed Console.Error still
    /// joins the log and a <c>NativeStderrRedirectFailed</c> line gives the
    /// Win32 error, so the log says why native lines are missing. When the
    /// log cannot be opened, diagnostics behave as before (lost without a
    /// console), which is the pre-existing floor, not a new failure mode.
    /// </summary>
    public static void RedirectNativeStderrToAppLog() =>
        RedirectNativeStderrToAppLog(LogDirectory, SetStdHandle, Console.SetError);

    /// <summary>The redirect with its two process-wide calls handed in, so a
    /// fact runs it over a folder of its own without touching the test
    /// host's stderr or <see cref="Console.Error"/>. One process-wide effect
    /// stays: a <paramref name="setStdHandle"/> that answers true makes the
    /// opened stream the process's <c>_sink</c>, so a fact hands one that
    /// answers false.</summary>
    internal static void RedirectNativeStderrToAppLog(
        string logDirectory,
        Func<int, IntPtr, bool> setStdHandle,
        Action<TextWriter> setError)
    {
        try
        {
            Directory.CreateDirectory(logDirectory);
            FileStream? stream = OpenForAppendOnly(Path.Combine(logDirectory, "slate-windows.log"));
            if (stream is null)
            {
                // As in the catch arms below: no file is open to record it in.
                return;
            }
            bool redirected = setStdHandle(StdErrorHandle, stream.SafeFileHandle.DangerousGetHandle());
            // Read at once: the next P/Invoke on this thread replaces it.
            int refusal = redirected ? 0 : Marshal.GetLastPInvokeError();
            if (redirected)
            {
                _sink = stream;
            }
            // Managed Console.Error joins the same file, and does so even
            // when native stderr could not (7602404452.2): managed
            // diagnostics still reach the log, and the line below says why
            // native ones do not. The writer then keeps the stream alive.
            var writer = new StreamWriter(stream) { AutoFlush = true };
            setError(writer);
            if (!redirected)
            {
                WriteDetail(HostDiagnosticEvent.NativeStderrRedirectFailed, $"win32={refusal}", writer);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>7602404452.1: the app log, opened for append only
    /// (<c>FILE_APPEND_DATA</c> without <c>FILE_WRITE_DATA</c>). Windows then
    /// puts every write at the end of the file, whatever offset the writer
    /// passes. Native stderr writes at the handle's file pointer, and the
    /// managed stream at an offset it caches itself (since .NET 6 a
    /// FileStream no longer keeps the two in step), so with write access a
    /// managed line lands over the native bytes written before it. The
    /// stream's own offset starts at the end as well. Null when Windows
    /// refuses the open.</summary>
    private static FileStream? OpenForAppendOnly(string path)
    {
        SafeFileHandle handle = CreateFileW(
            WindowsNativePath.ForCreateFile(Path.GetFullPath(path)),
            FileAppendData | FileReadAttributes | Synchronize,
            FileShareReadWrite,
            IntPtr.Zero,
            OpenAlways,
            FileAttributeNormal,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }
        try
        {
            var stream = new FileStream(handle, FileAccess.Write);
            // A stream made from a handle starts at offset 0, on a log that
            // may already hold lines. Windows documents ignoring the offset
            // for an append-only handle only for local files, so the stream's
            // own offset goes to the end too. The seek reads the length and
            // needs no write access.
            stream.Seek(0, SeekOrigin.End);
            return stream;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Writes a privacy-safe host diagnostic. The durable release log must
    /// never receive exception messages, vault paths, note names, or other
    /// user-authored text. Callers choose a closed event id; exception type is
    /// useful for diagnosis without serializing the exception payload.
    /// </summary>
    public static void Write(
        HostDiagnosticEvent diagnosticEvent,
        Exception? exception = null)
    {
        string message = $"SlateWindows.{diagnosticEvent}";
        if (exception is not null)
        {
            message += $" ({exception.GetType().Name})";
        }

        WriteWithoutThrowing(message);
    }

    /// <summary>A diagnostic with a short mechanical detail (sizes, counts,
    /// budgets), never document or payload text.</summary>
    public static void WriteDetail(HostDiagnosticEvent diagnosticEvent, string detail) =>
        WriteWithoutThrowing($"SlateWindows.{diagnosticEvent} ({detail})");

    /// <summary><see cref="WriteDetail(HostDiagnosticEvent, string)"/> into
    /// a given writer: the redirect's own line goes into the file it opened.
    /// In the app the writer is the StreamWriter just handed to
    /// <see cref="Console.SetError"/>, not the synchronized wrapper
    /// <see cref="Console.Error"/> returns around it; a fact hands its own
    /// and never swaps Console.Error.</summary>
    internal static void WriteDetail(HostDiagnosticEvent diagnosticEvent, string detail, TextWriter sink) =>
        WriteWithoutThrowing($"SlateWindows.{diagnosticEvent} ({detail})", sink);

    /// <summary>Whether <c>SLATE_UIA_DIAGNOSTICS=1</c> is set. A diagnostic
    /// that must do work to exist — read a clock, queue a callback — asks
    /// first, so an unset variable changes no behaviour.</summary>
    public static bool UiAutomationDiagnosticsEnabled =>
        string.Equals(
            Environment.GetEnvironmentVariable("SLATE_UIA_DIAGNOSTICS"),
            "1",
            StringComparison.Ordinal);

    public static void WriteUiAutomationDiagnostic(
        HostDiagnosticEvent diagnosticEvent)
    {
        if (UiAutomationDiagnosticsEnabled)
        {
            Write(diagnosticEvent);
        }
    }

    /// <summary>Diagnostic with a short mechanical detail (key names,
    /// counts) — never document or payload text (W1-RT-01).</summary>
    public static void WriteUiAutomationDiagnostic(
        HostDiagnosticEvent diagnosticEvent, string detail)
    {
        if (UiAutomationDiagnosticsEnabled)
        {
            WriteWithoutThrowing($"SlateWindows.{diagnosticEvent} ({detail})");
        }
    }

    public static void WriteSizeLimit(
        HostDiagnosticEvent diagnosticEvent,
        FileSizeLimitExceededException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        WriteWithoutThrowing(
            $"SlateWindows.{diagnosticEvent} "
            + $"(observedBytes={exception.ObservedBytes}, maximumBytes={exception.MaximumBytes})");
    }

    /// <summary>#1280 test seam: sees every diagnostic written, from any
    /// thread, so a fact counts its own lines — lines naming an exception
    /// type only it throws — without swapping <see cref="Console.Error"/>,
    /// which facts in other classes, running in parallel, swap too.</summary>
    internal static volatile Action<string>? ObserverForTests;

    private static void WriteWithoutThrowing(string message, TextWriter? sink = null)
    {
        ObserverForTests?.Invoke(message);
        try
        {
            (sink ?? Console.Error).WriteLine(message);
        }
        catch (Exception)
        {
            // Diagnostics are best-effort. A failed sink must never replace
            // the application failure being reported or abort teardown.
        }
    }
}
