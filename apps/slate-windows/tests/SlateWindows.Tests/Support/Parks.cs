// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows.Tests;

/// <summary>
/// The bound a park waits with (#2150). A park is a wait whose answer
/// nothing reads, on a thread other than its fact's: a seam the product
/// calls, a worker, a test double. When its bound runs out before the fact
/// releases it, the work it held goes on early and the fact's premise breaks
/// without a word, so its bound must outlast every fact that can reach it.
/// </summary>
/// <remarks>
/// <para>
/// Six minutes is past the longest budget plus unwind grace any fact gives
/// <see cref="StaThread"/> (310 s on 2026-12-14:
/// <c>RescanTests.ChangeFeed</c>'s 300 s budget with the default 10 s
/// grace), with 50 s of room. <c>TestWaitCensus</c>'s rule 5b holds every
/// budget plus grace below it, so the room cannot shrink unseen.
/// </para>
/// <para>
/// It stays under the hang dump of every step that runs the unit project:
/// the app job's and the pilot's app tests (10 min), the nightly stress run
/// (10 min) and the model shards (70 and 45 min), with 2 min to spare for
/// the blocked fact's other steps. The census reads those limits from the
/// workflows, so a shorter one fails it by name. A parked worker on a path
/// no release reaches is still bounded inside every job.
/// </para>
/// <para>
/// A park whose expiry is the fact's design keeps its short bound and takes
/// the recorded form instead: it records that it ran out, and its fact
/// asserts the record (rule 5's answer used). The gate project does not
/// compile this file; its parks take three minutes, under its 5 min hang
/// dump (<c>TestWaitCensus.GateParkBound</c>).
/// </para>
/// <para>
/// A held worker waits through <see cref="Parks.Hold(ManualResetEventSlim, CancellationToken, TimeSpan?)"/>
/// with its fact's timeout token, so a fact that times out lets its held
/// work go and unwinds inside its grace (#2172).
/// </para>
/// <para>
/// A short hold keeps its recorded limit (#2170). No census adds up the
/// steps a limit covers, so the rule is kept by hand: a limit is at least
/// the steps it covers plus 10 s, read again when a step is added.
/// </para>
/// </remarks>
internal static class Parks
{
    /// <summary>Six minutes: past every fact's budget, under every job's
    /// hang dump.</summary>
    internal static readonly TimeSpan Bound = TimeSpan.FromMinutes(6);

    /// <summary>Wait for <paramref name="gate"/> on a thread other than
    /// the fact's, at most <paramref name="timeout"/> (<see cref="Bound"/>
    /// when none is named), and stop as soon as <paramref name="fact"/> is
    /// cancelled. <paramref name="fact"/> is the fact's timeout token
    /// (<see cref="StaThread.Current"/>), taken on the fact's own thread;
    /// outside an STA run it is <see cref="CancellationToken.None"/> and
    /// only the gate or the limit ends the wait. Answers whether the gate
    /// opened. A gate already open answers true at once. After the fact
    /// has ended, a disposed token or gate answers false: a throw on a
    /// worker's thread would end the test host.</summary>
    internal static bool Hold(ManualResetEventSlim gate, CancellationToken fact, TimeSpan? timeout = null)
    {
        try
        {
            return gate.IsSet || HoldOn(gate.WaitHandle, fact, timeout);
        }
        catch (ObjectDisposedException) when (HasEnded(fact))
        {
            return false;
        }
    }

    /// <inheritdoc cref="Hold(ManualResetEventSlim, CancellationToken, TimeSpan?)"/>
    internal static bool Hold(Task gate, CancellationToken fact, TimeSpan? timeout = null)
    {
        try
        {
            return gate.IsCompleted || HoldOn(((IAsyncResult)gate).AsyncWaitHandle, fact, timeout);
        }
        catch (ObjectDisposedException) when (HasEnded(fact))
        {
            return false;
        }
    }

    /// <inheritdoc cref="Hold(ManualResetEventSlim, CancellationToken, TimeSpan?)"/>
    internal static bool Hold(WaitHandle gate, CancellationToken fact, TimeSpan? timeout = null)
    {
        try
        {
            return gate.WaitOne(0) || HoldOn(gate, fact, timeout);
        }
        catch (ObjectDisposedException) when (HasEnded(fact))
        {
            return false;
        }
    }

    private static bool HoldOn(WaitHandle gate, CancellationToken fact, TimeSpan? timeout)
    {
        WaitHandle[] handles = fact.CanBeCanceled ? [gate, fact.WaitHandle] : [gate];
        return WaitHandle.WaitAny(handles, timeout ?? Bound) == 0;
    }

    /// <summary>Whether <paramref name="fact"/>'s run has timed out or
    /// returned. A returned run has disposed the token's source, so reading
    /// its wait handle throws.</summary>
    private static bool HasEnded(CancellationToken fact)
    {
        if (!fact.CanBeCanceled)
        {
            return false;
        }
        if (fact.IsCancellationRequested)
        {
            return true;
        }
        try
        {
            _ = fact.WaitHandle;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }
}
