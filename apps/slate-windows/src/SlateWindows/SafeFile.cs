// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO;

namespace SlateWindows;

internal sealed class FileSizeLimitExceededException : IOException
{
    public FileSizeLimitExceededException(long observedBytes, long maximumBytes)
        : base($"File data exceeds the {maximumBytes}-byte safety limit.")
    {
        ObservedBytes = observedBytes;
        MaximumBytes = maximumBytes;
    }

    public long ObservedBytes { get; }
    public long MaximumBytes { get; }
}

internal static class SafeFile
{
    private const int ReadChunkBytes = 64 * 1024;

    /// <summary>The HRESULT of a sharing violation (Win32 32).</summary>
    private const int SharingViolation = unchecked((int)0x80070020);

    /// <summary>#1869 for the device stores, which name their files by path:
    /// the waits between a step's attempts while another process holds its
    /// file, the first three of <see cref="AnchoredVaultStore.BriefHeldFileBackoff"/>
    /// (70 ms). A device store's read and its rename each wait this ladder,
    /// so a write that meets a hold at both waits 140 ms in all, inside the
    /// 150 ms the vault stores keep for the UI thread.</summary>
    internal static IReadOnlyList<TimeSpan> HeldPathBackoff { get; } =
        [.. AnchoredVaultStore.BriefHeldFileBackoff.Take(3)];

    public static byte[] ReadAllBytesBounded(
        string path,
        long maximumBytes,
        FileShare fileShare = FileShare.Read,
        CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            fileShare,
            ReadChunkBytes,
            FileOptions.SequentialScan);
        return ReadAllBytesBounded(stream, maximumBytes, cancellationToken);
    }

    internal static byte[] ReadAllBytesBounded(
        Stream stream,
        long maximumBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new NotSupportedException("Bounded reads require a readable, seekable stream.");
        }

        if (maximumBytes < 0 || maximumBytes > Array.MaxLength)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        }

        cancellationToken.ThrowIfCancellationRequested();
        long remaining = stream.Length - stream.Position;
        if (remaining < 0)
        {
            throw new IOException("The stream position is beyond its reported length.");
        }

        if (remaining > maximumBytes)
        {
            throw new FileSizeLimitExceededException(remaining, maximumBytes);
        }

        byte[] output = GC.AllocateUninitializedArray<byte>((int)remaining);
        int offset = 0;
        int maximum = (int)maximumBytes;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (offset == output.Length)
            {
                int next = stream.ReadByte();
                if (next < 0)
                {
                    return output;
                }

                if (offset >= maximum)
                {
                    throw new FileSizeLimitExceededException((long)offset + 1, maximumBytes);
                }

                int expandedLength = Math.Min(
                    maximum,
                    Math.Max(offset + 1, (int)Math.Min((long)maximum, Math.Max(ReadChunkBytes, (long)offset * 2))));
                Array.Resize(ref output, expandedLength);
                output[offset++] = (byte)next;
                continue;
            }

            int read = stream.Read(
                output.AsSpan(offset, Math.Min(ReadChunkBytes, output.Length - offset)));
            if (read == 0)
            {
                Array.Resize(ref output, offset);
                return output;
            }

            offset += read;
        }
    }

    /// <summary><see cref="ReadAllBytesBounded(string, long, FileShare, CancellationToken)"/>,
    /// waiting out a held open (<see cref="IsHeldOpen"/>) as
    /// <see cref="HeldPathBackoff"/> says; after its last wait the hold's
    /// failure is the answer. <paramref name="heldAttempt"/> runs at each held
    /// attempt, with its index, before the wait.</summary>
    public static byte[] ReadAllBytesBoundedWhileHeld(
        string path,
        long maximumBytes,
        FileShare fileShare,
        Action<int>? heldAttempt) =>
        WhileHeld(() => ReadAllBytesBounded(path, maximumBytes, fileShare), IsHeldOpen, heldAttempt);

    /// <summary>A refusal another process's handle explains, for a step that
    /// names its file by path: access denied, which .NET raises as
    /// <see cref="UnauthorizedAccessException"/>, is a replacing rename over a
    /// file another process has open, whatever that handle shares, and a
    /// sharing violation the open of a file opened with no sharing. The
    /// anchored store reads the same two codes inside its own exception
    /// (<see cref="AnchoredVaultStore.IsHeld"/>).</summary>
    internal static bool IsHeld(Exception exception) =>
        exception is UnauthorizedAccessException or IOException { HResult: SharingViolation };

    /// <summary>A read's hold: an open refused because another process
    /// shares nothing. A device store's read waits only for this, and an
    /// update whose read gave up on one writes nothing over the file. Access
    /// denied at an open is a permission or a file being deleted, not a hold:
    /// the read answers at once, and the store replaces that file as
    /// before.</summary>
    internal static bool IsHeldOpen(Exception exception) =>
        exception is IOException { HResult: SharingViolation };

    /// <summary>Moves <paramref name="temporaryPath"/> over
    /// <paramref name="destinationPath"/>, waiting out a hold (<see cref="IsHeld"/>) as
    /// <see cref="HeldPathBackoff"/> says; after its last wait the hold's
    /// failure is the answer. <paramref name="heldAttempt"/> runs at each held
    /// attempt, with its index, before the wait.</summary>
    public static void ReplaceWhileHeld(string temporaryPath, string destinationPath, Action<int>? heldAttempt) =>
        _ = WhileHeld(
            () =>
            {
                File.Move(temporaryPath, destinationPath, overwrite: true);
                return true;
            },
            IsHeld,
            heldAttempt);

    private static T WhileHeld<T>(Func<T> step, Func<Exception, bool> isHeld, Action<int>? heldAttempt)
    {
        for (int wait = 0; ; wait++)
        {
            try
            {
                return step();
            }
            catch (Exception exception) when (wait < HeldPathBackoff.Count && isHeld(exception))
            {
                // Waited here, not in the filter, as the anchored store waits.
                heldAttempt?.Invoke(wait);
                AnchoredVaultStore.WaitOutHold(HeldPathBackoff[wait]);
            }
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
