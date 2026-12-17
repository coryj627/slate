// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.CompilerServices;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// CB-38c (#1665): a disposed <see cref="WelcomeShell"/> leaves nothing on
/// its fact's thread that keeps its window, so the collector takes the
/// window once the thread has ended. Before, the bench's windows stayed
/// reachable for the rest of the run through two static roots: the theme
/// manager's event, which the window's elements leave only on Unloaded, and
/// WPF raises Unloaded from a callback the close queues, which the thread
/// never ran; and the announcer's timers, still enabled on the ended
/// thread's dispatcher, which a static WPF event keeps. Measured locally:
/// the canvas fact that forces four full collections took 2.8 s longer when
/// the bench's 118 windows ran before it in the same process.
/// </summary>
/// <remarks>
/// The rows keep to the welcome view. With a vault open, a UI Automation
/// client on the desktop can keep the window's providers through UI
/// Automation's own references after the close, and whether one does is
/// not a test's to choose.
/// </remarks>
public sealed class WelcomeShellTests
{
    public enum Shown
    {
        /// <summary>The welcome view, whose elements are in the theme
        /// manager's event until their Unloaded.</summary>
        TheWelcomeView,

        /// <summary>The welcome view with a line waiting in the window's
        /// announcer, so the announcer's poll is running at the dispose.</summary>
        ALineWaitingInTheAnnouncer,
    }

    [Theory]
    [InlineData(Shown.TheWelcomeView)]
    [InlineData(Shown.ALineWaitingInTheAnnouncer)]
    public void ADisposedShellLeavesItsWindowToTheCollector(Shown shown)
    {
        WeakReference window = StaThread.Run(
            () =>
            {
                WeakReference? held = null;
                PumpedDispatcher.Run(() => held = ShowAndDispose(shown));
                return held!;
            },
            TimeSpan.FromSeconds(90),
            "STA test body timed out.");
        // LeakedDispatcherGuard puts this static back after every fact
        // (#1790); this fact reads the heap before the guard runs.
        Canvas.CanvasSurfaceView.ShellOverlayIsOpen = static () => false;
        for (int attempt = 0; attempt < 5 && window.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.False(window.IsAlive, $"the window of a disposed shell ({shown}) is still alive after its thread ended.");
    }

    /// <summary>Show the shell as <paramref name="shown"/> says, then dispose
    /// it; out of line so no frame of the fact keeps the window.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ShowAndDispose(Shown shown)
    {
        using var shell = new WelcomeShell();
        Func<bool> lineWaits = static () => true;
        if (shown == Shown.ALineWaitingInTheAnnouncer)
        {
            lineWaits = PostALineThatWaits(shell.Shell);
            shell.Settle();
        }

        Assert.True(shell.Shell.IsLoaded, "premise: the window never loaded");
        Assert.True(lineWaits(), "premise: no line waits in the announcer, so its poll is not running");
        return new WeakReference(shell.Shell);
    }

    /// <summary>
    /// Gives <paramref name="window"/> an announcer whose posted line waits,
    /// and answers whether the announcer's poll is still running. The
    /// window's own announcer queues a line only while no reader is ready,
    /// which a test cannot choose, so this one is built on the window's
    /// production seams (its poll and epoch watch are dispatcher timers on
    /// this thread, and its provider check reads the status element) with a
    /// listener probe that answers no. Only the start and the stop of the
    /// poll are counted on the way through.
    /// </summary>
    private static Func<bool> PostALineThatWaits(MainWindow window)
    {
        AccessibilityNotificationDispatcher.LaunchSeams production =
            AccessibilityNotificationDispatcher.LaunchSeams.ForProduction(window.StatusTextBlock);
        bool polling = false;
        var announcer = new AccessibilityNotificationDispatcher(
            static (_, _, _, _) => { },
            static () => false,
            production with
            {
                StartPoll = tick =>
                {
                    IDisposable poll = production.StartPoll(tick);
                    polling = true;
                    return new OnDispose(() =>
                    {
                        poll.Dispose();
                        polling = false;
                    });
                },
            });
        AccessibilityNotificationDispatcher.SetAnnouncer(window, announcer);
        announcer.Post(new RenderedAnnouncement("A line no reader has heard.", A11yPriority.Medium));
        return () => polling;
    }

    private sealed class OnDispose(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
