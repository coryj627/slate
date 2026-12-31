// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.FileManagement;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>C7: one admitted, cancellable destination read per picker request.
/// Native work owns a session lease; dispatcher publication never does.</summary>
internal sealed partial class FilesSidebarViewModel
{
    private const int MoveToFolderLimit = 50_000;
    private readonly Func<Action, CancellationToken, Task> _runMoveToWorker;
    private readonly object _moveToCancellationGate = new();
    private CancellationTokenSource? _moveToCancellation;
    private Task _moveToCompletion = Task.CompletedTask;
    private int _moveToGeneration;

    internal Task MoveToCompletion => _moveToCompletion;

    /// <summary>The window's word that Move To is the topmost surface. Null (headless tests)
    /// says it is.</summary>
    internal Func<bool>? MoveToOwnsModal { get; set; }
    internal Action<string, string?>? BeforeMoveToPageForTesting { get; set; }

    /// <summary>#2053 (the lead's call (i)): the line a listing landed with while another sheet
    /// sat over Move To, and for a failure the failure itself, kept until Move To is the
    /// topmost surface again.
    /// The dispatcher reads and writes it. A headless sidebar, which has no window to say Move
    /// To is beneath another sheet, never holds one.</summary>
    private HeldMoveToLine? _heldMoveToLine;

    /// <summary>A listing's spoken line, held for the picker and the generation that composed
    /// it, with what lands on the picker before it is said, if anything.</summary>
    private sealed record HeldMoveToLine(MoveToPickerViewModel Picker, int Generation, Action? LandFirst, A11yEvent Line);

    /// <summary>Whether a listing's line waits for Move To to be the topmost surface
    /// again.</summary>
    internal bool HoldsAMoveToLine => _heldMoveToLine is not null;

    /// <summary>Move To's open picker is <paramref name="picker"/> and Move To is the topmost
    /// surface: the reader's commands and the start of a listing need both.</summary>
    private bool OwnsMoveToPresentation(MoveToPickerViewModel picker) =>
        HoldsMoveToPicker(picker) && MoveToOwnsModal?.Invoke() != false;

    /// <summary>#2053: Move To's open picker is still <paramref name="picker"/>, whether it is
    /// the topmost surface or sits beneath a sheet presented over it. A listing publishes to
    /// such a picker.</summary>
    private bool HoldsMoveToPicker(MoveToPickerViewModel picker) =>
        !SessionShutdownStarted && ReferenceEquals(MoveToSheet, picker);

    /// <summary>#2053: a listing's line, after <paramref name="landFirst"/> when there is one,
    /// lands at once while Move To is the topmost surface. Beneath another sheet both are held,
    /// in place of anything held before them, and land once Move To is on top again
    /// (<see cref="SayTheHeldMoveToLine"/>). A failure is held whole: landed beneath, it would
    /// turn Try again off, since the picker's commands need Move To on top, and nothing would
    /// turn it on again.</summary>
    private void SayOrHoldMoveToLine(MoveToPickerViewModel picker, int generation, A11yEvent line, Action? landFirst = null)
    {
        if (MoveToOwnsModal?.Invoke() != false)
        {
            _heldMoveToLine = null;
            landFirst?.Invoke();
            _announce(line);
            return;
        }

        _heldMoveToLine = new HeldMoveToLine(picker, generation, landFirst, line);
    }

    /// <summary>#2053: the window's word that a surface over Move To may have closed. A held
    /// line is said once Move To is the topmost surface again. It is dropped when its picker is
    /// no longer Move To's, or a later listing or a shutdown has begun since it landed.</summary>
    internal void SayTheHeldMoveToLine()
    {
        if (_heldMoveToLine is not { } held)
        {
            return;
        }

        if (!HoldsMoveToPicker(held.Picker) || held.Generation != Volatile.Read(ref _moveToGeneration))
        {
            _heldMoveToLine = null;
            return;
        }

        if (MoveToOwnsModal?.Invoke() == false)
        {
            return;
        }

        _heldMoveToLine = null;
        held.LandFirst?.Invoke();
        _announce(held.Line);
    }

    private void StartMoveToLoading(
        MoveToPickerViewModel picker, HashSet<string> knownFolders, Func<string, bool> isLegal)
    {
        if (!OwnsMoveToPresentation(picker)) { return; }
        CancelMoveToLoading();
        knownFolders.Clear();
        picker.BeginLoading();
        int generation = Volatile.Read(ref _moveToGeneration);
        var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        lock (_moveToCancellationGate)
        {
            if (SessionShutdownStarted)
            {
                cancellation.Dispose();
                return;
            }
            _moveToCancellation = cancellation;
        }
        Task previous = _moveToCompletion;
        _moveToCompletion = Task.WhenAll(previous,
            LoadMoveToFoldersAsync(picker, knownFolders, isLegal, generation, cancellation, token));
    }

    private void CancelMoveToLoading()
    {
        Interlocked.Increment(ref _moveToGeneration);
        // #2053: a line held for the listing this ends is never said.
        _heldMoveToLine = null;
        CancellationTokenSource? cancellation;
        lock (_moveToCancellationGate)
        {
            cancellation = _moveToCancellation;
            _moveToCancellation = null;
        }
        CancelAndDisposeWithoutThrowing(cancellation, HostDiagnosticEvent.SidebarMoveToShutdownFailed);
    }

    private async Task LoadMoveToFoldersAsync(
        MoveToPickerViewModel picker, HashSet<string> knownFolders, Func<string, bool> isLegal,
        int generation, CancellationTokenSource cancellation, CancellationToken token)
    {
        // Publish the completion boundary before the first provider admission.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            var folders = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            queue.Enqueue(string.Empty);
            bool truncated = false;
            while (queue.Count > 0 && !truncated)
            {
                string parent = queue.Dequeue();
                string? cursor = null;
                do
                {
                    token.ThrowIfCancellationRequested();
                    DirListingPage? page = null;
                    if (!TryBeginSessionWork(out SessionWorkLease? lease)) { return; }
                    using (lease)
                    {
                        await _runMoveToWorker(() =>
                        {
                            token.ThrowIfCancellationRequested();
                            BeforeMoveToPageForTesting?.Invoke(parent, cursor);
                            token.ThrowIfCancellationRequested();
                            using var nativeCancellation = new CancelToken();
                            using CancellationTokenRegistration registration = token.Register(nativeCancellation.Cancel);
                            page = _session.ListDirChildrenPage(parent, new Paging(cursor, 1_000), nativeCancellation);
                        }, token).ConfigureAwait(false);
                    }
                    token.ThrowIfCancellationRequested();
                    if (page is null) { throw new InvalidOperationException("Destination worker returned no page."); }
                    int priorCount = folders.Count;
                    foreach (DirNodeSummary directory in page.Dirs)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!seen.Add(directory.Path)) { continue; }
                        folders.Add(directory.Path);
                        queue.Enqueue(directory.Path);
                        if (folders.Count >= MoveToFolderLimit)
                        {
                            truncated = true;
                            break;
                        }
                    }
                    if (folders.Count != priorCount)
                    {
                        string[] snapshot = [.. folders];
                        if (!await PublishMoveToAsync(picker, generation, token, () =>
                        {
                            knownFolders.UnionWith(snapshot);
                            picker.PublishFolders([.. snapshot.Where(isLegal)], complete: false, truncated: false);
                        }).ConfigureAwait(false)) { return; }
                    }
                    if (page.NextCursor is not null && page.NextCursor == cursor)
                    {
                        throw new InvalidOperationException("Destination listing cursor did not advance.");
                    }
                    // Plan 47 CB-45c (#1718; Call B (c)): a combined page lists
                    // a parent's folders before its files, so a page that
                    // reaches files has listed every subfolder; the walk stops
                    // there, as the Mac's does, and only a parent of 1,000 or
                    // more subfolders walks a second page.
                    cursor = page.Files.Length == 0 ? page.NextCursor : null;
                }
                while (cursor is not null && !truncated);
            }
            await PublishMoveToAsync(picker, generation, token, () =>
            {
                knownFolders.UnionWith(folders);
                picker.PublishFolders([.. folders.Where(isLegal)], complete: true, truncated);
                SayOrHoldMoveToLine(picker, generation, new A11yEvent.HostComposed(picker.Status, A11yPriority.Medium));
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (VaultException.Cancelled) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested)
            {
                HostLog.Write(HostDiagnosticEvent.SidebarMoveToFailed, exception);
                try
                {
                    const string failure = "Could not load destination folders. Try again or cancel.";
                    await PublishMoveToAsync(picker, generation, token, () =>
                        SayOrHoldMoveToLine(
                            picker,
                            generation,
                            new A11yEvent.HostComposed(failure, A11yPriority.Medium),
                            landFirst: () => picker.FailLoading(failure))).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception publishFailure)
                {
                    HostLog.Write(HostDiagnosticEvent.SidebarMoveToFailed, publishFailure);
                }
            }
        }
        finally
        {
            lock (_moveToCancellationGate)
            {
                if (ReferenceEquals(_moveToCancellation, cancellation))
                {
                    _moveToCancellation = null;
                    cancellation.Dispose();
                }
            }
        }
    }

    private async Task<bool> PublishMoveToAsync(
        MoveToPickerViewModel picker, int generation, CancellationToken token, Action apply)
    {
        token.ThrowIfCancellationRequested();
        var published = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Publish()
        {
            try
            {
                // #2053 (the lead's call (i)): a sheet presented over Move To leaves its listing
                // Move To's. The folders publish beneath that sheet and Move To stays open; the
                // line, and a failure whole, wait for Move To to be on top again
                // (SayOrHoldMoveToLine). A cancelled
                // listing, a later generation, another picker or a shutdown drops the publish.
                bool owns = !token.IsCancellationRequested
                    && generation == Volatile.Read(ref _moveToGeneration)
                    && HoldsMoveToPicker(picker);
                if (owns) { apply(); }
                published.TrySetResult(owns);
            }
            catch (Exception exception) { published.TrySetException(exception); }
        }
        if (_treeUiContext is { } context) { context.Post(_ => Publish(), null); }
        else { Publish(); } // Explicit headless fallback; native work still runs off-thread.
        return await published.Task.WaitAsync(token).ConfigureAwait(false);
    }
}
