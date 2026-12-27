// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows.Tests;

/// <summary>
/// <see cref="Parks.Hold(ManualResetEventSlim, CancellationToken, TimeSpan?)"/>:
/// a held worker waits for its gate, and its fact's timeout lets it go, so a
/// fact that times out unwinds inside its grace and the facts after it run.
/// </summary>
public sealed class ParksTests : IDisposable
{
    private readonly string? _dumpDirectory = StaThread.DumpDirectory;

    /// <summary>One fact here times out on purpose: none of them writes
    /// CI's dump.</summary>
    public ParksTests()
    {
        StaThread.DumpDirectory = null;
        StaThread.ResetDumpsForTests();
    }

    public void Dispose() => StaThread.DumpDirectory = _dumpDirectory;

    /// <summary>A body that waits for its held worker passes its bound. The
    /// hold ends with the body's timeout token, the worker returns, and the
    /// body unwinds inside its grace, so nothing is left wedged and the next
    /// run runs.</summary>
    [Fact]
    public void AnStaFactBlockedBehindAHoldUnwindsInItsGraceAndTheNextFactRuns()
    {
        using var gate = new ManualResetEventSlim(false);
        Thread? worker = null;
        try
        {
            Xunit.Sdk.XunitException timedOut = Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
                () =>
                {
                    CancellationToken fact = StaThread.Current;
                    var held = new Thread(() => _ = Parks.Hold(gate, fact)) { IsBackground = true, Name = "parks-held-worker" };
                    Volatile.Write(ref worker, held);
                    held.Start();
                    // The body waits for its held work, as a fact that reads
                    // the work's result does.
                    _ = held.Join(Parks.Bound);
                },
                TimeSpan.FromSeconds(1)));
            Assert.Contains("and the body unwound", timedOut.Message, StringComparison.Ordinal);
            Assert.Null(StaThread.Wedged());
            StaThread.Run(() => { });
        }
        finally
        {
            gate.Set();
            _ = Volatile.Read(ref worker)?.Join(Parks.Bound);
        }
    }

    /// <summary>A worker that reaches its hold after its fact's run has
    /// returned finds the run's token disposed. The hold answers that its gate
    /// stayed shut and throws nothing on the worker's thread, where a throw
    /// would end the test host.</summary>
    [Fact]
    public void AWorkerThatReachesAHoldAfterItsFactEndedReturnsWithoutThrowing()
    {
        CancellationToken ended = AnEndedFactsToken();
        using var gate = new ManualResetEventSlim(false);
        try
        {
            (bool opened, Exception? thrown) = OnALateWorker(() => Parks.Hold(gate, ended));
            Assert.Null(thrown);
            Assert.False(opened, "the hold answered that a gate nothing opened had opened");
        }
        finally
        {
            gate.Set();
        }
    }

    /// <summary>A fact's body has ended and disposed its gate before its
    /// worker reaches the hold. The hold answers that the gate stayed shut and
    /// throws nothing on the worker's thread.</summary>
    [Fact]
    public void AWorkerWhoseGateItsEndedBodyDisposedReturnsWithoutThrowing()
    {
        CancellationToken ended = AnEndedFactsToken();
        var gate = new ManualResetEventSlim(false);
        gate.Dispose();
        try
        {
            (bool opened, Exception? thrown) = OnALateWorker(() => Parks.Hold(gate, ended));
            Assert.Null(thrown);
            Assert.False(opened, "the hold answered that a disposed gate had opened");
        }
        finally
        {
            gate.Set();
        }
    }

    /// <summary>A worker that reaches a hold on an open gate after its fact
    /// ended answers that the gate opened.</summary>
    [Fact]
    public void AWorkerThatReachesAnOpenHoldAfterItsFactEndedAnswersTrue()
    {
        CancellationToken ended = AnEndedFactsToken();
        using var gate = new ManualResetEvent(true);
        try
        {
            (bool opened, Exception? thrown) = OnALateWorker(() => Parks.Hold(gate, ended));
            Assert.Null(thrown);
            Assert.True(opened, "the hold answered that an open gate stayed shut");
        }
        finally
        {
            _ = gate.Set();
        }
    }

    /// <summary>Outside an STA run the fact's token is
    /// <see cref="CancellationToken.None"/>: nothing but the gate or the limit
    /// ends the hold, and it answers that the gate opened.</summary>
    [Fact]
    public void AHoldOutsideAnStaRunWaitsForItsGate()
    {
        CancellationToken fact = StaThread.Current;
        Assert.False(fact.CanBeCanceled, "premise: a plain fact has a timeout token");
        using var gate = new ManualResetEventSlim(false);
        var opener = new Thread(() => gate.Set()) { IsBackground = true, Name = "parks-gate-opener" };
        try
        {
            opener.Start();
            Assert.True(Parks.Hold(gate, fact), "the hold answered that its gate never opened");
        }
        finally
        {
            gate.Set();
            _ = opener.Join(Parks.Bound);
        }
    }

    /// <summary>The timeout token of an STA run that has returned.</summary>
    private static CancellationToken AnEndedFactsToken()
    {
        CancellationToken ended = default;
        StaThread.Run(() => ended = StaThread.Current);
        Assert.True(ended.CanBeCanceled, "premise: the run handed its body no timeout token");
        return ended;
    }

    /// <summary>Runs <paramref name="hold"/> on a worker thread of its own,
    /// and answers what the hold returned or threw. The caller opens the gate
    /// in a finally, so a worker still held when the join gives up is let
    /// go.</summary>
    private static (bool Opened, Exception? Thrown) OnALateWorker(Func<bool> hold)
    {
        bool opened = false;
        Exception? thrown = null;
        var worker = new Thread(() =>
        {
            try
            {
                opened = hold();
            }
            catch (Exception exception)
            {
                thrown = exception;
            }
        })
        { IsBackground = true, Name = "parks-late-worker" };
        worker.Start();
        Assert.True(worker.Join(Parks.Bound), "the late worker's hold never returned");
        return (opened, thrown);
    }
}
