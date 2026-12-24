// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SlateWindows;

/// <summary>One entry in the device-local recent-vault list.</summary>
internal sealed record RecentVault(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("lastOpenedMs")] long LastOpenedMs)
{
    public static RecentVault FromPath(string path, DateTimeOffset? now = null)
    {
        string fullPath = System.IO.Path.GetFullPath(path);
        string trimmed = System.IO.Path.TrimEndingDirectorySeparator(fullPath);
        string displayName = System.IO.Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(displayName))
        {
            displayName = fullPath;
        }

        return new RecentVault(
            fullPath,
            displayName,
            (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// The welcome screen's name for this vault's button (W7-7 PR 3,
    /// #1246, R-4). The button is the one stop in its row — the row's
    /// container is layout — so the name must tell it apart from its
    /// siblings: the display name, and the path too when another recent
    /// vault shares the display name in any case (speech does not hear
    /// case). Two "Notes" folders that read alike are axe's
    /// SiblingUniqueAndFocusable error. Named by the one sibling rule and its
    /// one culture-independent comparison (codex PR 3 round 5): under tr-TR
    /// the current culture read "FILE" and "file" as different names and
    /// left both bare. The distinguisher is the shortest differing ancestor
    /// (WB-16, #1311): "Notes, in Documents" beside "Notes, in Dropbox", not
    /// two full paths.
    /// </summary>
    public static string SpokenName(RecentVault vault, IEnumerable<RecentVault> all)
    {
        RecentVault[] entries = [.. all];
        string?[] ancestors = SiblingNames.ShortestDistinguishingAncestors([.. entries.Select(entry => (string?)entry.Path)]);
        return SiblingNames.SpokenAmong(
            entries,
            vault,
            other => other.DisplayName,
            other => ancestors[Array.FindIndex(entries, entry => ReferenceEquals(entry, other))],
            "vault");
    }
}

/// <summary>
/// Persistent, device-local recent-vault state shared by the welcome screen
/// and (later in W1-1) the Windows Jump List.
/// </summary>
internal sealed class RecentVaultsStore
{
    public const int MaxEntries = 8;
    public const int MaxFileBytes = 1 << 16;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _filePath;

    public RecentVaultsStore(string? filePath = null)
    {
        _filePath = filePath ?? DefaultFilePath;
    }

    public static string DefaultFilePath => System.IO.Path.Combine(
        SlateDeviceState.Root,
        "recent-vaults.json");

    /// <summary>Test seam (#1869): runs at each attempt that found the file
    /// held, with the attempt's index, before the wait.</summary>
    internal Action<int>? HeldAttemptForTests { get; set; }

    /// <summary>Test seam (46-19a): runs once an update's read has answered,
    /// before the update decides what to write.</summary>
    internal Action? AfterUpdateReadForTests { get; set; }

    /// <summary>The list, or none when the file is missing or cannot be
    /// read.</summary>
    public IReadOnlyList<RecentVault> Load() => Read(out _);

    /// <summary><see cref="Load"/>, also answering the held open when another
    /// process shared nothing past the read's wait: an empty list then means
    /// "unknown", not "none".</summary>
    private IReadOnlyList<RecentVault> Read(out Exception? held)
    {
        held = null;
        try
        {
            // #1869: a reader that shares nothing refuses the open for a
            // moment. Waiting it out keeps an add from saving its vault alone
            // over the others.
            byte[] buffer = SafeFile.ReadAllBytesBoundedWhileHeld(
                _filePath,
                MaxFileBytes,
                FileShare.ReadWrite | FileShare.Delete,
                HeldAttemptForTests);

            List<RecentVault>? decoded = JsonSerializer.Deserialize<List<RecentVault>>(
                buffer,
                JsonOptions);
            return decoded?.Take(MaxEntries).ToArray() ?? [];
        }
        catch (FileSizeLimitExceededException exception)
        {
            HostLog.WriteSizeLimit(HostDiagnosticEvent.RecentVaultsPayloadRejected, exception);
            return [];
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (IOException exception)
        {
            held = SafeFile.IsHeldOpen(exception) ? exception : null;
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public void Save(IEnumerable<RecentVault> entries)
    {
        string? directory = System.IO.Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        RecentVault[] bounded = entries.Take(MaxEntries).ToArray();
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(bounded, JsonOptions);
        string temporaryPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, json);
            // #1869: another process with the file open, whatever it shares,
            // refuses the replacing rename for a moment; wait it out briefly.
            SafeFile.ReplaceWhileHeld(temporaryPath, _filePath, HeldAttemptForTests);
        }
        finally
        {
            SafeFile.TryDelete(temporaryPath);
        }
    }

    public IReadOnlyList<RecentVault> Add(RecentVault entry)
    {
        List<RecentVault> entries = ReadForUpdate();
        entries.RemoveAll(candidate =>
            StringComparer.OrdinalIgnoreCase.Equals(candidate.Path, entry.Path));
        entries.Insert(0, entry);
        IReadOnlyList<RecentVault> bounded = entries.Take(MaxEntries).ToArray();
        Save(bounded);
        return bounded;
    }

    public IReadOnlyList<RecentVault> Remove(string path)
    {
        List<RecentVault> entries = ReadForUpdate();
        int removed = entries.RemoveAll(candidate =>
            StringComparer.OrdinalIgnoreCase.Equals(candidate.Path, path));
        if (removed > 0)
        {
            Save(entries);
        }

        return entries;
    }

    /// <summary>The list an update starts from. A read that gave up on a hold
    /// fails the update with the read's own exception, as a held save fails:
    /// an add would save its vault alone over the others, and a removal
    /// would answer no vaults while the file keeps them.</summary>
    private List<RecentVault> ReadForUpdate()
    {
        IReadOnlyList<RecentVault> entries = Read(out Exception? held);
        AfterUpdateReadForTests?.Invoke();
        if (held is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(held);
        }

        return [.. entries];
    }
}
