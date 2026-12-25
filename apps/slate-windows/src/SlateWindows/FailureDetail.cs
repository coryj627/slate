// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>#1890: the detail a failure sentence speaks: core's rendering
/// for a vault error, never the binding's field dump ("@message=..."), the
/// system's text for a Win32 failure, never the path .NET's message names,
/// and any other exception's own message. The one exempt reader of an
/// exception's Message in the shell census
/// (ShellFailureDetailCensus).</summary>
/// <remarks>Core renders only the vault error. The binding's other error
/// kinds dump their fields in Message too, so each is read here by its
/// typed fields, in the words its own surface says: a CommandException as
/// its action's message or core's palette sentence for an unknown id, a
/// GraphConfigException through GraphConfigStore.Reason, and a
/// HotExitException through HotExitStoreHost.ReasonOf (each reader is owned
/// by its feature). An AggregateException says each inner exception's
/// detail, joined by a semicolon, so a vault error inside one is rendered
/// too; one with no inner exception says its own message. FailureDetailTests
/// pins the variants each kind has today, since a new one would reach the
/// last arm. None of
/// them can put a field dump into text through this helper. A
/// PanicException or InternalException reaches the broad catches with the
/// panic's own text, which is not a field dump, and the helper returns it
/// as it is.
/// <para>Plan 47 CB-46 (PR 46-19c; the owner's call of 2026-12-24, "leave
/// out the path"): .NET writes a file's full path into the message of a
/// failure it raises for a Win32 error. An IOException or
/// UnauthorizedAccessException whose HResult wraps a nonzero Win32 code
/// (facility 7), and a Win32Exception with a nonzero code, say the system's
/// text for that code instead: the same words without the path. An unknown
/// code says the runtime's "Unknown error (0x...)", which names no file
/// either. An ArgumentException's HResult wraps a Win32 code too, and it
/// keeps its message, as an IOException the app builds (COR_E_IO) does. The
/// app's own not-found failures, AppFileNotFoundException and
/// AppDirectoryNotFoundException, carry a Win32 code by default and keep
/// their words, by the arm ahead of the rule. The system's text follows the
/// Windows display language.</para></remarks>
internal static class FailureDetail
{
    internal static string Of(Exception failure) => failure switch
    {
        VaultException vault => SlateUniffiMethods.VaultErrorDetail(vault),
        CommandException.ActionFailed failed => failed.@message,
        CommandException.UnknownId unknown =>
            SlateUniffiMethods.A11yRender(new A11yEvent.PaletteCommandNotFound(unknown.@id)).Text,
        GraphConfigException graphConfig => GraphConfigStore.Reason(graphConfig),
        HotExitException hotExit => HotExitStoreHost.ReasonOf(hotExit),
        AggregateException { InnerExceptions.Count: > 0 } aggregate =>
            string.Join("; ", aggregate.InnerExceptions.Select(Of)),
        AppFileNotFoundException or AppDirectoryNotFoundException => failure.Message,
        Win32Exception { NativeErrorCode: not 0 } win32 => Marshal.GetPInvokeErrorMessage(win32.NativeErrorCode),
        IOException or UnauthorizedAccessException when Win32Code(failure.HResult) is int code =>
            Marshal.GetPInvokeErrorMessage(code),
        _ => failure.Message,
    };

    /// <summary>The Win32 error code <paramref name="hResult"/> wraps
    /// (FACILITY_WIN32, 0x8007xxxx), or null for any other HResult and for a
    /// zero code.</summary>
    private static int? Win32Code(int hResult)
    {
        uint value = unchecked((uint)hResult);
        return (value & 0xFFFF0000u) == 0x80070000u && (value & 0xFFFFu) != 0 ? (int)(value & 0xFFFFu) : null;
    }
}

/// <summary>Plan 47 CB-46 (PR 46-19c): a file the app itself finds missing,
/// in the app's words. A FileNotFoundException carries a Win32 code by
/// default, which <see cref="FailureDetail.Of"/> would say in the system's
/// words; this type keeps the app's, and a catch of FileNotFoundException
/// still takes it. GraphConfigStore's three not-found throws stay the
/// framework's: each is caught by type in that file and never
/// spoken.</summary>
internal sealed class AppFileNotFoundException(string message) : FileNotFoundException(message);

/// <summary>Plan 47 CB-46 (PR 46-19c): a folder the app itself finds
/// missing, in the app's words, as <see cref="AppFileNotFoundException"/> is
/// for a file.</summary>
internal sealed class AppDirectoryNotFoundException(string message) : DirectoryNotFoundException(message);
