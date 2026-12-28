// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Threading;

namespace SlateWindows.Tests;

/// <summary>
/// W6-2 PR A (contract A-2, AR-6): the pumped dispatcher harness the graph
/// facts run under — the canvas presentation engine's
/// <c>WithPumpedContext</c> shape. A <see cref="DispatcherSynchronizationContext"/>
/// is installed on the calling thread, so a document constructed inside
/// the body captures it as its owner context, and the body pumps
/// <see cref="DispatcherFrame"/>s until a condition holds.
/// </summary>
internal static class PumpedDispatcher
{
    public static void Run(Action body)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            body();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>Pump until the condition holds or ten seconds pass. The
    /// return value is the read that ended the wait, never a second one
    /// (#1924): a moving condition must not pass or fail on a read made
    /// after the one that held.</summary>
    public static bool PumpUntil(Func<bool> condition, TimeSpan? budget = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan limit = budget ?? TimeSpan.FromSeconds(10);
        bool held;
        while (!(held = condition()) && clock.Elapsed < limit)
        {
            Drain();
            Thread.Yield();
        }
        return held;
    }

    /// <summary>How long one <see cref="Drain()"/> may wait for its frame.</summary>
    internal static readonly TimeSpan DrainBound = TimeSpan.FromSeconds(30);

    /// <summary>One background-priority frame: everything queued on the
    /// current dispatcher before it runs.</summary>
    /// <remarks>Bounded: a dispatcher whose message window could not be
    /// created (the desktop heap exhausted — see <see cref="StaThread"/>)
    /// never runs the frame's closing operation, and an unbounded
    /// <c>PushFrame</c> then blocked its thread for good, holding the test
    /// host until the CI job's limit. A watchdog ends the frame and wakes
    /// the thread's message loop directly — the dispatcher's own wake-up
    /// goes through the window that is missing — and the drain fails
    /// fast. Ending a frame posts a wake to the dispatcher, which the ended
    /// frame never runs; the drain takes its own back, so the next drain
    /// runs, and <see cref="DrainCounted"/> counts, only what others
    /// posted.</remarks>
    public static void Drain() => Drain(DrainBound);

    /// <summary><see cref="Drain()"/> with an explicit bound.</summary>
    internal static void Drain(TimeSpan bound)
    {
        var frame = new DispatcherFrame();
        bool ran = false;
        DispatcherOperation? wake = null;
        DispatcherHooks hooks = Dispatcher.CurrentDispatcher.Hooks;
        int owner = Environment.CurrentManagedThreadId;
        void TakeTheWake(object? sender, DispatcherHookEventArgs e)
        {
            // Another thread may post while the hook is set; its operation
            // is not this frame's.
            if (Environment.CurrentManagedThreadId == owner)
            {
                wake ??= e.Operation;
            }
        }
        _ = Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            () =>
            {
                Volatile.Write(ref ran, true);
                hooks.OperationPosted += TakeTheWake;
                try
                {
                    frame.Continue = false;
                }
                finally
                {
                    hooks.OperationPosted -= TakeTheWake;
                }
            });
        uint thread = GetCurrentThreadId();
        using (new Timer(
            _ =>
            {
                if (Volatile.Read(ref ran))
                {
                    return;
                }
                try
                {
                    frame.Continue = false;
                }
                catch (Exception)
                {
                    // A broken dispatcher; the thread message below still
                    // wakes the loop, which then sees the frame ended.
                }
                _ = WakeThread(thread);
            },
            null,
            bound,
            Timeout.InfiniteTimeSpan))
        {
            Dispatcher.PushFrame(frame);
        }
        _ = wake?.Abort();
        if (!Volatile.Read(ref ran))
        {
            throw new TimeoutException(
                $"The dispatcher did not run a background frame within {bound.TotalSeconds:0.#} s; "
                + "a dispatcher whose message window could not be created (desktop heap exhausted?) never will.");
        }
    }

    /// <summary><see cref="Drain()"/>, answering how many other operations
    /// its frame ran: every operation the dispatcher completed while the
    /// frame pumped, less the frame's own. A settle reads a zero as a pass
    /// in which nothing on the dispatcher ran.</summary>
    internal static int DrainCounted()
    {
        DispatcherHooks hooks = Dispatcher.CurrentDispatcher.Hooks;
        int completed = 0;
        void Count(object? sender, DispatcherHookEventArgs e) => completed++;
        hooks.OperationCompleted += Count;
        try
        {
            Drain();
        }
        finally
        {
            hooks.OperationCompleted -= Count;
        }
        return Math.Max(0, completed - 1);
    }

    /// <summary>The watchdog's direct wake of a thread blocked in its message
    /// loop: a WM_NULL thread message, which needs no window. A seam, so a
    /// witness can see the wake happen and succeed; answers whether it was
    /// posted.</summary>
    internal static Func<uint, bool> WakeThread { get; set; } =
        threadId => PostThreadMessageW(threadId, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    internal static extern uint GetCurrentThreadId();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint threadId, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>Pump until a scheduler's fixed-point drain completes — and
    /// OBSERVE it (IPA-8): a faulted or cancelled drain is complete too,
    /// and a fact that only waited would hide a scheduler or receiver
    /// failure behind assertions that need no publication.</summary>
    public static void PumpUntilDrained(Task drain) => PumpUntilDrained(drain, TimeSpan.FromSeconds(10));

    /// <summary><see cref="PumpUntilDrained(Task)"/> with an explicit bound,
    /// for a drain that waits on work the default ten seconds does not cover
    /// (a real SVG decode may take <see cref="UnhurriedSvgDecodes.Milliseconds"/>).</summary>
    public static void PumpUntilDrained(Task drain, TimeSpan budget)
    {
        Xunit.Assert.True(PumpUntil(() => drain.IsCompleted, budget), "the drain never completed");
        drain.GetAwaiter().GetResult();
    }
}
