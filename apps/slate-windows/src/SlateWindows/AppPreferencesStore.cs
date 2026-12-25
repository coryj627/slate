// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SlateWindows;

/// <summary>
/// Device-local application preferences (first entry: W3-1 #728 reading
/// link target). Every property carries its default, so a missing file,
/// a corrupt file, and a fresh install all decode to identical behavior
/// — and fields added later default cleanly against old files.
/// </summary>
internal sealed record AppPreferencesState(
    [property: JsonPropertyName("readingLinksOpenInNewTab")]
    bool ReadingLinksOpenInNewTab = true,
    [property: JsonPropertyName("codePreambleVerbosity")]
    string CodePreambleVerbosity = "preambleOnly",
    [property: JsonPropertyName("mathSpeechStyle")]
    string MathSpeechStyle = "clearSpeak",
    [property: JsonPropertyName("mathVerbosity")]
    string MathVerbosity = "medium",
    [property: JsonPropertyName("mathBrailleCode")]
    string MathBrailleCode = "nemeth",
    [property: JsonPropertyName("historyShowChangesSinceOpen")]
    bool HistoryShowChangesSinceOpen = false,
    /// <summary>
    /// W6-1 PR C (#745): the canvas announcement verbosity (t0 §1.2).
    /// </summary>
    /// <remarks>
    /// The VALUES are mac's — <c>terse</c> / <c>standard</c> /
    /// <c>verbose</c>, its own <c>CanvasVerbosity</c> case names — so a
    /// future shared prefs schema needs no value migration. The STORE is
    /// not shared and contract C13 says so: mac keeps its
    /// <c>CanvasPrefs</c> under the <c>slate.prefs.canvas</c> UserDefaults
    /// key, this file is the device-local Windows peer, and neither is
    /// the vault's <c>.slate/prefs.json</c>.
    /// </remarks>
    [property: JsonPropertyName("canvasVerbosity")]
    string CanvasVerbosity = "standard",
    /// <summary>DS-10 (#1811): <see cref="ThemeChoice"/>'s stored value. An additive key,
    /// which the Mac ignores (w8_spec.md).</summary>
    [property: JsonPropertyName("theme")]
    string Theme = ThemeChoice.UseWindowsSetting,
    /// <summary>DS-11 (#1812): <see cref="SlateAccent"/>'s stored value, additive as the
    /// theme is.</summary>
    [property: JsonPropertyName("accentColor")]
    string AccentColor = SlateAccent.Automatic);

/// <summary>Bounded device-local storage for app-level preferences.</summary>
/// <remarks>Every caller keeps one convention: a write is
/// <c>Save(Load() with { ... })</c> in one expression, and no caller saves
/// state that came from an older <c>Load</c>. The last Load decides,
/// whatever its outcome: one that gave up on another process's hold makes
/// the next Save refuse (46-19a), and any Load clears that. A save of older
/// state could be refused because of a display read in between.</remarks>
internal sealed class AppPreferencesStore
{
    public const int MaxFileBytes = 1 << 14;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _filePath;

    /// <summary>The held open the last <see cref="Load"/> gave up on, or null.
    /// Every <see cref="Load"/> clears it first, and the next
    /// <see cref="Save"/> takes it.</summary>
    private Exception? _unreadHold;

    public AppPreferencesStore(string? filePath = null)
    {
        _filePath = filePath ?? DefaultFilePath;
    }

    public static string DefaultFilePath => Path.Combine(
        SlateDeviceState.Root,
        "preferences.json");

    /// <summary>Test seam (#1869): runs at each attempt that found the file
    /// held, with the attempt's index, before the wait.</summary>
    internal Action<int>? HeldAttemptForTests { get; set; }

    /// <summary>Never null and never throws: any unreadable state is the
    /// defaults (see <see cref="AppPreferencesState"/>). A read that gave up
    /// on another process's hold also makes the next <see cref="Save"/>
    /// refuse; every Load decides that afresh.</summary>
    public AppPreferencesState Load()
    {
        _unreadHold = null;
        try
        {
            // #1869: a reader that shares nothing refuses the open for a
            // moment. Waiting it out keeps a preference write, which saves
            // what this read answers, from writing the defaults over the file.
            byte[] buffer = SafeFile.ReadAllBytesBoundedWhileHeld(
                _filePath,
                MaxFileBytes,
                FileShare.ReadWrite | FileShare.Delete,
                HeldAttemptForTests);

            AppPreferencesState state =
                JsonSerializer.Deserialize<AppPreferencesState>(buffer, JsonOptions)
                    ?? new AppPreferencesState();
            // A reference-typed field deserializes JSON null WITHOUT
            // throwing, sidestepping the defaults-on-unreadable rule —
            // normalize at the boundary so no caller ever sees null.
            if (state.CodePreambleVerbosity is null)
            {
                state = state with { CodePreambleVerbosity = "preambleOnly" };
            }
            if (state.MathSpeechStyle is null
                || state.MathSpeechStyle == "mathSpeak")
            {
                // Legacy "mathSpeak" migrates to ClearSpeak (#1056): the
                // upstream engine never implemented MathSpeak, so
                // ClearSpeak is what that user was already hearing —
                // the migration changes nothing audible. SimpleSpeak
                // replaced the variant and is never inferred from a
                // stored MathSpeak, which would change the speech
                // without the user asking.
                state = state with { MathSpeechStyle = "clearSpeak" };
            }
            if (state.MathVerbosity is null)
            {
                state = state with { MathVerbosity = "medium" };
            }
            if (state.MathBrailleCode is null)
            {
                state = state with { MathBrailleCode = "nemeth" };
            }
            if (state.CanvasVerbosity is null)
            {
                state = state with { CanvasVerbosity = "standard" };
            }
            string theme = ThemeChoice.Normalize(state.Theme);
            if (state.Theme != theme)
            {
                state = state with { Theme = theme };
            }
            string accent = SlateAccent.Normalize(state.AccentColor);
            if (state.AccentColor != accent)
            {
                state = state with { AccentColor = accent };
            }
            return state;
        }
        catch (FileNotFoundException)
        {
            return new AppPreferencesState();
        }
        catch (DirectoryNotFoundException)
        {
            return new AppPreferencesState();
        }
        catch (IOException exception)
        {
            _unreadHold = SafeFile.IsHeldOpen(exception) ? exception : null;
            return new AppPreferencesState();
        }
        catch (UnauthorizedAccessException)
        {
            return new AppPreferencesState();
        }
        catch (JsonException)
        {
            return new AppPreferencesState();
        }
    }

    public void Save(AppPreferencesState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (_unreadHold is { } held)
        {
            // The read before this save gave up on a hold, so the state is
            // the defaults and one change: writing it would reset every other
            // preference. Nothing is written; the save fails with the read's
            // own exception, as a held save fails.
            _unreadHold = null;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(held);
        }

        string? directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions);
        string temporaryPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, json);
            // #1869: another process with the file open (an indexer,
            // antivirus, a sync client), whatever it shares, refuses the
            // replacing rename for a moment, so the save waits it out briefly
            // before it fails.
            SafeFile.ReplaceWhileHeld(temporaryPath, _filePath, HeldAttemptForTests);
        }
        finally
        {
            SafeFile.TryDelete(temporaryPath);
        }
    }
}
