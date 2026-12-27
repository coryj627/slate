// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows.Tests;

/// <summary>WB-4: the hold the interleaving facts rely on observes its own
/// expiry, so a fact cannot pass a race it lost.</summary>
public sealed class HeldWorkTests
{
    [Fact]
    public void AHoldThatExpiresFailsTheFactAndAHoldThatIsReleasedDoesNot()
    {
        // A hold whose wait runs out before it is released.
        Action? seam = null;
        using (var expiring = new HeldWork(hook => seam = hook, TimeSpan.FromMilliseconds(100)))
        {
            Assert.Same(expiring.Hook, seam);
            Task worker = Task.Run(expiring.Hook);
            Assert.True(worker.Wait(TimeSpan.FromSeconds(10)), "the expiring hold never returned");
            Assert.True(expiring.Entered);
            expiring.Release();
            Exception failure = Assert.ThrowsAny<Exception>(expiring.AssertHeldUntilReleased);
            Assert.Contains("the hold timed out before the fact released it", failure.Message, StringComparison.Ordinal);
            Assert.Null(seam);
        }

        // A hold released while the work waits on it.
        Action? second = null;
        int installs = 0;
        using var released = new HeldWork(
            hook =>
            {
                installs++;
                second = hook;
            },
            TimeSpan.FromSeconds(10));
        Task held = Task.Run(released.Hook);
        released.WaitUntilEntered();
        Assert.False(held.Wait(TimeSpan.FromMilliseconds(200)), "the hold let the work go before it was released");
        released.Release();
        Assert.True(held.Wait(TimeSpan.FromSeconds(10)), "the released work never ran on");
        released.AssertHeldUntilReleased();
        Assert.Null(second);

        // Released is released: a worker that reaches the hook afterwards
        // runs straight through, and Release and Dispose take the hook off
        // its seam once.
        Assert.True(Task.Run(released.Hook).Wait(TimeSpan.FromSeconds(1)), "a hook reached after release still held");
        released.Release();
        released.Dispose();
        Assert.Equal(2, installs);
        released.AssertHeldUntilReleased();
    }

    /// <summary>A hold lasts until its fact releases it, past the ten
    /// seconds a worker gets to reach it, while a hold that no worker
    /// reaches still fails its fact at those ten seconds rather than at the
    /// hold's limit.</summary>
    [Fact]
    public void AHoldOutlastsTheArrivalLimitAndAHoldNoWorkerReachesFailsAtIt()
    {
        Action? seam = null;
        using var held = new HeldWork(hook => seam = hook);
        using var unreached = new HeldWork(_ => { });
        Task worker = Task.Run(held.Hook);
        try
        {
            held.WaitUntilEntered();
            var sinceEntered = System.Diagnostics.Stopwatch.StartNew();

            Task<Exception?> arrival = Task.Run(() => Record.Exception(unreached.WaitUntilEntered));
            Assert.True(
                arrival.Wait(TimeSpan.FromMinutes(1)),
                "a hold that no worker reaches was still waited on after a minute, so its arrival waits on the hold's limit");
            Assert.Contains("the work never reached its hold", arrival.Result?.Message, StringComparison.Ordinal);
            // The arrival limit is timed by a coarser clock than this one, so
            // the wait can end a little before ten seconds by this one.
            Assert.True(
                SpinWait.SpinUntil(() => sinceEntered.Elapsed >= TimeSpan.FromSeconds(10.5), TimeSpan.FromSeconds(30)),
                "premise: the held worker has not waited past ten seconds");

            Assert.False(
                worker.Wait(TimeSpan.FromSeconds(2)),
                "the hold let its worker go after ten seconds, before its fact released it");
        }
        finally
        {
            held.Release();
        }
        Assert.True(worker.Wait(TimeSpan.FromSeconds(10)), "the released worker never ran on");
        held.AssertHeldUntilReleased();
        Assert.Null(seam);
        unreached.Release();
        unreached.AssertHeldUntilReleased();
    }

    /// <summary>A hold given an arrival limit of its own waits that long
    /// for a worker before it fails its fact, not the ten seconds of the
    /// default.</summary>
    [Fact]
    public void AHoldWithItsOwnArrivalLimitWaitsThatLongForItsWorker()
    {
        TimeSpan arrival = TimeSpan.FromSeconds(12);
        using var unreached = new HeldWork(_ => { }, arrival: arrival);
        try
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            Exception? failure = Record.Exception(unreached.WaitUntilEntered);
            waited.Stop();
            Assert.Contains("the work never reached its hold", failure?.Message, StringComparison.Ordinal);
            Assert.True(
                waited.Elapsed >= HeldWork.ArrivalBound + TimeSpan.FromSeconds(1),
                $"a hold with a {arrival.TotalSeconds:0} s arrival limit gave up on its worker after {waited.Elapsed.TotalSeconds:0.0} s");
        }
        finally
        {
            unreached.Release();
        }
        unreached.AssertHeldUntilReleased();
    }
}
