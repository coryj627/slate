// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using SlateWindows.Tests.Censuses;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

public sealed class AccessibilityNotificationDispatcherTests
{
    [Fact]
    public void EveryPriorityAndBothOverloadsReachTheExactNativeTuple()
    {
        Assert.Equal([A11yPriority.Medium, A11yPriority.High], Enum.GetValues<A11yPriority>());
        foreach (var (priority, processing, activityIds) in new[]
        {
            // Every notification delivered: each line its own activity ID.
            (A11yPriority.Medium, AutomationNotificationProcessing.All,
                new[] { "slate-accessibility-announcement.1", "slate-accessibility-announcement.2" }),
            // The most recent supersedes: the shared ID.
            (A11yPriority.High, AutomationNotificationProcessing.ImportantMostRecent,
                new[] { "slate-accessibility-announcement", "slate-accessibility-announcement" }),
        })
        {
            var raised = new List<Notification>();
            var dispatcher = Recording(raised);
            const string text = "Exact text. café — unchanged.";
            dispatcher.Post(new RenderedAnnouncement(text, priority));
            dispatcher.Post(new A11yEvent.HostComposed(text, priority));
            Assert.Equal(activityIds.Select(activityId => new Notification(
                AutomationNotificationKind.Other, processing, text, activityId)), raised);
        }
    }

    [Fact]
    public void EveryCorpusEventReachesTheNativeBoundaryWithItsGoldenTextAndPriority()
    {
        foreach (var (sample, priority, text) in A11yCorpusCensus.DispatcherCases())
        {
            var raised = new List<Notification>();
            Recording(raised).Post(sample);
            AutomationNotificationProcessing processing = priority switch
            {
                "medium" => AutomationNotificationProcessing.All,
                "high" => AutomationNotificationProcessing.ImportantMostRecent,
                _ => throw new InvalidOperationException($"Unknown golden priority: {priority}"),
            };
            string activityId = processing == AutomationNotificationProcessing.All
                ? "slate-accessibility-announcement.1"
                : "slate-accessibility-announcement";
            Assert.Equal(new Notification(AutomationNotificationKind.Other,
                processing, text, activityId), Assert.Single(raised));
        }
    }

    /// <summary>D-1's exhaustiveness is the fact above: a third priority fails
    /// the build's tests. At runtime an unknown value is an announcement, not
    /// a crash on the UI thread — it degrades to the polite queue.</summary>
    [Fact]
    public void AnUnknownPriorityDegradesToThePoliteQueueInsteadOfThrowing()
    {
        var raised = new List<Notification>();
        Recording(raised).Post(new RenderedAnnouncement("Unknown priority.", (A11yPriority)42));
        Assert.Equal(new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All,
            "Unknown priority.", "slate-accessibility-announcement.1"), Assert.Single(raised));
    }

    /// <summary>R-1 (#1244): UIA's own "is any client listening" is the first
    /// of readiness's three conjuncts, injected here and asked at EVERY check
    /// — a screen reader started after Slate hears what waited for it, which
    /// a probe read once at construction would never let it. After the launch
    /// (here Expired) a line posted while no client listens raises nothing and
    /// waits; the post that finds a client drains it before its own line, each
    /// exactly once, in order, with core's text and processing — the polite
    /// line under its own activity ID, the High lines under the shared one.</summary>
    [Fact]
    public void ProductionRaiseWaitsWhileNoClientListens()
    {
        var launch = new LaunchHarness
        {
            Listening = false,
            Connected = true,
            Now = AccessibilityNotificationDispatcher.LaunchWindow,
        };
        launch.Dispatcher.Post(new RenderedAnnouncement("Nobody listens.", A11yPriority.High));
        launch.Dispatcher.Post(new A11yEvent.HostComposed("Nobody listens yet.", A11yPriority.Medium));
        Assert.Empty(launch.Raised);

        launch.Listening = true;
        launch.Dispatcher.Post(new RenderedAnnouncement("A client listens.", A11yPriority.High));
        Assert.Equal(
            [
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, "Nobody listens.", "slate-accessibility-announcement"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Nobody listens yet.", "slate-accessibility-announcement.1"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, "A client listens.", "slate-accessibility-announcement"),
            ],
            launch.Raised);
    }

    /// <summary>
    /// W7-7 (#1244), contract 38 D-1, codex PR 1 round 4: NVDA's UIA rate
    /// limiter coalesces notifications that share a sender, kind, processing
    /// and activity ID and loses lines of a same-key burst, and a launch READY
    /// at its first line raises its lines back to back with no drain at all.
    /// So the ID follows the processing, never the path: raised while ready,
    /// three or more polite lines (All) carry that many distinct IDs — the
    /// shared one, a dot and the dispatcher's next sequence number — in order,
    /// each with its own processing, and a High line (ImportantMostRecent)
    /// keeps the shared ID, the coalescing it asks for.
    /// </summary>
    [Fact]
    public void LinesRaisedWhileReadyCarryTheirActivityIdByProcessing()
    {
        var launch = new LaunchHarness { Connected = true };
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.", "Scan complete. 2 files indexed.");
        launch.Dispatcher.Post(new RenderedAnnouncement("Could not open vault.", A11yPriority.High));
        launch.Post("Editor pane 1 of 1, Empty pane.");
        Assert.Equal(
            [
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Vault opened.", "slate-accessibility-announcement.1"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Scanning vault. 2 files to index.", "slate-accessibility-announcement.2"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Scan complete. 2 files indexed.", "slate-accessibility-announcement.3"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, "Could not open vault.", "slate-accessibility-announcement"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Editor pane 1 of 1, Empty pane.", "slate-accessibility-announcement.4"),
            ],
            launch.Raised);
        Assert.Equal(0, launch.PollsStarted);
        Assert.Empty(launch.Drains);
    }

    /// <summary>
    /// W7-7 (#1244), contract 38 D-1: the same rule on the drain path. A drain
    /// raises its queued lines back to back, each exactly once, in order, with
    /// its own kind, processing and text: every polite line under its own
    /// activity ID and every High line under the shared one. The sequence is
    /// the dispatcher's, never a drain's: a line raised while ready after the
    /// drain continues it, and a later drain continues it again, so no two
    /// polite lines ever share an ID.
    /// </summary>
    [Fact]
    public void ADrainRaisesEachQueuedPoliteLineUnderItsOwnActivityId()
    {
        var launch = new LaunchHarness();
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Dispatcher.Post(new RenderedAnnouncement("Could not open vault.", A11yPriority.High));
        launch.Post("Scan complete. 2 files indexed.", "Editor pane 1 of 1, Empty pane.");
        Assert.Empty(launch.Raised);

        launch.Connected = true;
        launch.Tick!();
        Assert.Equal(
            [
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Vault opened.", "slate-accessibility-announcement.1"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Scanning vault. 2 files to index.", "slate-accessibility-announcement.2"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, "Could not open vault.", "slate-accessibility-announcement"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Scan complete. 2 files indexed.", "slate-accessibility-announcement.3"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Editor pane 1 of 1, Empty pane.", "slate-accessibility-announcement.4"),
            ],
            launch.Raised);

        // Ready: raised at once; the sequence continues.
        launch.Post("Right pane hidden.");
        launch.Dispatcher.Post(new RenderedAnnouncement("Could not rename note.", A11yPriority.High));
        Assert.Equal(
            [
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Right pane hidden.", "slate-accessibility-announcement.5"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, "Could not rename note.", "slate-accessibility-announcement"),
            ],
            launch.Raised.Skip(5));

        // Readiness regresses, two lines queue, and the next drain continues
        // the same sequence.
        launch.Listening = false;
        launch.Post("Left pane hidden.");
        launch.Dispatcher.Post(new RenderedAnnouncement("Could not save note.", A11yPriority.High));
        Assert.Equal(7, launch.Raised.Count);
        launch.Listening = true;
        launch.Tick!();
        Assert.Equal(
            [
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Left pane hidden.", "slate-accessibility-announcement.6"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, "Could not save note.", "slate-accessibility-announcement"),
            ],
            launch.Raised.Skip(7));
        string[] politeIds = [.. launch.Raised
            .Where(line => line.Processing == AutomationNotificationProcessing.All)
            .Select(line => line.ActivityId)];
        Assert.Equal(6, politeIds.Distinct().Count());
        Assert.Equal(6, politeIds.Length);
        Assert.Collection(
            launch.Drains,
            first => Assert.StartsWith("lines=5, ", first, StringComparison.Ordinal),
            second => Assert.StartsWith("lines=2, ", second, StringComparison.Ordinal));
    }

    /// <summary>R-1's SLATE_UIA_DIAGNOSTICS line is written once per CHANGE
    /// of the listener state — the two facts a run needs to tell "raised into
    /// a deaf process" from "not raised" — never once per announcement.</summary>
    [Fact]
    public void TheListenerStateIsReportedOncePerChange()
    {
        int last = -1;
        Assert.Equal("clientsListening=True, notificationListenerExists=False",
            AccessibilityNotificationDispatcher.ListenerStateChange(ref last, true, false));
        Assert.Null(AccessibilityNotificationDispatcher.ListenerStateChange(ref last, true, false));
        Assert.Equal("clientsListening=True, notificationListenerExists=True",
            AccessibilityNotificationDispatcher.ListenerStateChange(ref last, true, true));
        Assert.Equal("clientsListening=False, notificationListenerExists=True",
            AccessibilityNotificationDispatcher.ListenerStateChange(ref last, false, true));
        Assert.Equal("clientsListening=False, notificationListenerExists=False",
            AccessibilityNotificationDispatcher.ListenerStateChange(ref last, false, false));
        Assert.Null(AccessibilityNotificationDispatcher.ListenerStateChange(ref last, false, false));
    }

    /// <summary>
    /// R-1, codex round 5, recorded rather than assumed: the status element's
    /// peer has a UIA provider exactly when its window's automation root is
    /// connected. WPF connects it on any WM_GETOBJECT the window receives
    /// (HwndTarget.CriticalHandleWMGetobject), and by itself, with no message,
    /// when its process-wide event map already has a listener as the window
    /// gets its root visual (HwndSource.RootVisual, EventMap's part (a)). At
    /// a launch's first frame with neither, ProviderFromPeer answers null and
    /// a line posted then is not raised, exactly as WPF's gated call would
    /// not raise it; a request for the UIA root connects it.
    /// </summary>
    /// <remarks>
    /// A full-suite run here met both routes: a desktop client can ask a new
    /// window while it is still being created, before an HwndSource hook
    /// exists — so the requests are recorded by a thread hook installed first
    /// — and a client that advised any earlier window of the test process
    /// leaves the event map listening. The first-frame check applies when the
    /// map read the same before the window and after its first frame.
    /// </remarks>
    [Fact]
    public void AtTheFirstFrameTheStatusPeerHasNoProviderUntilItsWindowIsConnected() => RunSta(() =>
    {
        using var requests = new RootRequests();
        bool listenersBefore = WpfEventMapHasListeners();
        var status = new TextBlock { Text = "Vault status" };
        var window = new Window
        {
            Content = status,
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        try
        {
            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
            window.Show();

            bool connected = AccessibilityNotificationDispatcher.NotificationSource.Of(status) is not null;
            int asked = requests.To(handle);
            if (WpfEventMapHasListeners() == listenersBefore)
            {
                Assert.True(
                    connected == (asked > 0 || listenersBefore),
                    $"first frame: {asked} WM_GETOBJECT, WPF's event map {(listenersBefore ? "listening" : "empty")}, "
                    + $"status peer provider {(connected ? "present" : "null")}");
            }

            NativeWindow.RequestUiaRoot(handle);
            Assert.True(
                requests.To(handle) > asked,
                "the thread hook never saw the WM_GETOBJECT this fact sent, so it cannot tell asked from unasked.");
            Assert.NotNull(AccessibilityNotificationDispatcher.NotificationSource.Of(status));
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>R-1's source diagnostic, the same once-per-change rule:
    /// whether the status peer had a provider when asked (the launch
    /// condition the hosted fact records).</summary>
    [Fact]
    public void TheRaiseSourceIsReportedOncePerChange()
    {
        int last = -1;
        Assert.Equal("statusPeerProvider=null",
            AccessibilityNotificationDispatcher.NotificationSource.SourceChange(ref last, connected: false));
        Assert.Null(AccessibilityNotificationDispatcher.NotificationSource.SourceChange(ref last, connected: false));
        Assert.Equal("statusPeerProvider=connected",
            AccessibilityNotificationDispatcher.NotificationSource.SourceChange(ref last, connected: true));
        Assert.Null(AccessibilityNotificationDispatcher.NotificationSource.SourceChange(ref last, connected: true));
        Assert.Equal("statusPeerProvider=null",
            AccessibilityNotificationDispatcher.NotificationSource.SourceChange(ref last, connected: false));
    }

    /// <summary>Whether WPF's process-wide event map has any listener (its
    /// EventMap.HasListeners, read through the public per-event probe). While
    /// it has, WPF connects each new window's automation root itself as the
    /// root visual is set, with no WM_GETOBJECT.</summary>
    private static bool WpfEventMapHasListeners() =>
        Enum.GetValues<AutomationEvents>().Any(AutomationPeer.ListenerExists);

    /// <summary>
    /// Every WM_GETOBJECT the windows of this thread receive, from before the
    /// window exists: a thread WH_CALLWNDPROC hook sees each sent message as
    /// it is delivered, including one a desktop client sends while the window
    /// is still being created, which an HwndSource hook — added only once the
    /// source exists — would miss. WPF connects the root on any object id, so
    /// every request counts.
    /// </summary>
    internal sealed class RootRequests : IDisposable
    {
        private readonly NativeWindow.HookProc _onSent;
        private readonly IntPtr _hook;
        private readonly List<IntPtr> _asked = [];

        internal RootRequests()
        {
            _onSent = OnSent;
            _hook = NativeWindow.SetWindowsHookEx(NativeWindow.WhCallWndProc, _onSent, IntPtr.Zero, NativeWindow.GetCurrentThreadId());
            Assert.NotEqual(IntPtr.Zero, _hook);
        }

        /// <summary>How many requests <paramref name="window"/> has received.</summary>
        internal int To(IntPtr window) => _asked.Count(asked => asked == window);

        public void Dispose()
        {
            _ = NativeWindow.UnhookWindowsHookEx(_hook);
            GC.KeepAlive(_onSent);
        }

        private IntPtr OnSent(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                NativeWindow.SentMessage sent = Marshal.PtrToStructure<NativeWindow.SentMessage>(lParam);
                if (sent.Message == NativeWindow.WmGetObject)
                {
                    _asked.Add(sent.Window);
                }
            }

            return NativeWindow.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }
    }

    private static void RunSta(Action body) =>
        StaThread.Run(body, TimeSpan.FromSeconds(60), "STA body timed out.");

    /// <summary>#2021: runs <paramref name="body"/> as <see cref="RunSta"/> does, handing it a
    /// window of another thread of this process and that thread's id, as the Recycle Bin
    /// worker's prompt would be: a message-only window of the calling thread, never shown, and
    /// destroyed after.</summary>
    private static void WithAnotherSlateThread(Action<(IntPtr Window, uint Thread)> body)
    {
        uint thread = (uint)NativeWindow.GetCurrentThreadId();
        IntPtr window = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, window);
        try
        {
            RunSta(() => body((window, thread)));
        }
        finally
        {
            _ = DestroyWindow(window);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        int exStyle, string className, string? windowName, int style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    /// <summary>
    /// OD-7, the launch phase: while Unadvised — here the status provider not
    /// yet connected, as at a launch's first frame — a posted line is QUEUED,
    /// never raised — zero raises — and the first check that finds a listening
    /// client and a connected provider (here the poll) raises each queued line
    /// exactly once, in order, with its text, processing and activity ID
    /// (contract 38 D-1), with WPF's advise map still empty. Then the phase is
    /// Done, and a line posted while ready is raised at once, exactly once,
    /// with no poll.
    /// </summary>
    [Fact]
    public void LinesPostedBeforeReadinessAreQueuedThenRaisedOnceInOrder()
    {
        var launch = new LaunchHarness();
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Dispatcher.Post(new RenderedAnnouncement("Could not open vault.", A11yPriority.High));
        Assert.Empty(launch.Raised);
        Assert.Equal(1, launch.PollsStarted);

        launch.Tick!();
        Assert.Empty(launch.Raised);

        launch.Connected = true;
        launch.Tick!();
        Assert.Equal(
            [
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Vault opened.", "slate-accessibility-announcement.1"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Scanning vault. 2 files to index.", "slate-accessibility-announcement.2"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, "Could not open vault.", "slate-accessibility-announcement"),
            ],
            launch.Raised);
        Assert.Null(launch.Tick);

        launch.Post("Right pane hidden.");
        Assert.Equal(
            ["Vault opened.", "Scanning vault. 2 files to index.", "Could not open vault.", "Right pane hidden."],
            launch.Raised.Select(line => line.Text));
        Assert.Equal("slate-accessibility-announcement.3", launch.Raised[^1].ActivityId);
        Assert.Equal(1, launch.PollsStarted);
    }

    /// <summary>
    /// OD-7, codex rounds 17–18: expiry is its own state, and the poll is tied
    /// to the queue, not the launch. At the window's close the launch line
    /// reaches its own deadline and is dropped, and the launch is Expired; a
    /// later line posted while a client listens but the status provider is
    /// still null raises nothing and is not lost — the poll restarts for it —
    /// so when the provider connects on
    /// another thread, with no further post, production's own timer tick
    /// drains exactly those lines once, in order, and stops; the next line
    /// raises at once. The fact pumps the dispatcher and never calls the
    /// check.
    /// </summary>
    [Fact]
    public void AfterExpiryALineWaitsForTheProviderInsteadOfBeingLost() => RunSta(() =>
    {
        var launch = new TimerHarness { Connected = false };
        launch.Post("Vault opened.");
        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        Assert.True(TimerHarness.PumpUntil(() => launch.Drains.Count == 2), "no tick saw the launch window close");
        Assert.Equal(["dropped=1, unready too long", "expired, never ready"], launch.Drains);
        Assert.Equal((1, 1), (launch.PollsStarted, launch.PollsStopped));

        launch.Post("Pane resized, 60 percent.", "Right pane hidden.");
        Assert.Empty(launch.Raised);
        Task connect = TimerHarness.Later(() => launch.Connected = true);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count >= 2), "no tick drained the lines once the provider connected");
        connect.GetAwaiter().GetResult();
        launch.PumpUntilTheNextCheck();
        Assert.Equal(["Pane resized, 60 percent.", "Right pane hidden."], launch.Raised);
        Assert.Equal(
            ["dropped=1, unready too long", "expired, never ready", "lines=2, droppedOldest=0, at=30000ms, advise=present, drained=advise"],
            launch.Drains);
        Assert.Equal((2, 2), (launch.PollsStarted, launch.PollsStopped));

        launch.Post("Right pane shown.");
        Assert.Equal(["Pane resized, 60 percent.", "Right pane hidden.", "Right pane shown."], launch.Raised);
    });

    /// <summary>
    /// OD-7, the hybrid (a): a status provider that connects before UIA has
    /// advised the process holds the queue — a raise into an unadvised
    /// process is delivered only sometimes — so nothing is raised before the
    /// advise, and when it lands, 800 ms after the connection here,
    /// production's own timer raises every queued line exactly once, in
    /// order. The fact pumps the dispatcher and never calls the check.
    /// </summary>
    [Fact]
    public void AProviderThatConnectsFirstHoldsTheQueueUntilTheAdvise() => RunSta(() =>
    {
        var launch = new TimerHarness { Connected = false, Advised = false };
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = TimeSpan.FromSeconds(1);
        launch.Connected = true;
        launch.PumpTicks(2);
        launch.Now = TimeSpan.FromMilliseconds(1800);
        launch.PumpTicks(2);
        Assert.Empty(launch.Raised);

        Task advise = TimerHarness.Later(() => launch.Advised = true);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count >= 2), "no tick drained the queue once the advise landed");
        advise.GetAwaiter().GetResult();
        launch.PumpUntilTheNextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised);
        Assert.Equal(["lines=2, droppedOldest=0, at=1800ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal((1, 1), (launch.PollsStarted, launch.PollsStopped));
    });

    /// <summary>
    /// OD-7, the hybrid (b): a client that never advises the process still
    /// hears the lines. With the provider connected and no advise, nothing is
    /// raised until the hold has run for three seconds from the connection;
    /// then production's own timer drains the queue exactly once, in order.
    /// A later line, the provider long connected, is raised at once.
    /// </summary>
    [Fact]
    public void AProviderThatIsNeverAdvisedDrainsThreeSecondsAfterItConnects() => RunSta(() =>
    {
        TimeSpan connectedAt = TimeSpan.FromSeconds(1);
        var launch = new TimerHarness { Connected = false, Advised = false };
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = connectedAt;
        launch.Connected = true;
        launch.PumpTicks(2);
        launch.Now = connectedAt + AccessibilityNotificationDispatcher.AdviseHold - TimeSpan.FromMilliseconds(1);
        launch.PumpTicks(2);
        Assert.Empty(launch.Raised);

        launch.Now = connectedAt + AccessibilityNotificationDispatcher.AdviseHold;
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count >= 2), "the hold never ran out");
        launch.PumpUntilTheNextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised);
        Assert.Equal(["lines=2, droppedOldest=0, at=4000ms, advise=absent, drained=timeout"], launch.Drains);
        Assert.Equal((1, 1), (launch.PollsStarted, launch.PollsStopped));

        launch.Post("Right pane hidden.");
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index.", "Right pane hidden."], launch.Raised);
    });

    /// <summary>
    /// OD-7, the hybrid (c): lines posted while the provider waits for the
    /// advise are queued behind the ones already waiting — none is raised —
    /// and the advise drains them all, once, in order.
    /// </summary>
    [Fact]
    public void LinesPostedDuringTheHoldAreQueuedAndNoneIsRaised() => RunSta(() =>
    {
        var launch = new TimerHarness { Connected = false, Advised = false };
        launch.Post("Vault opened.");
        launch.Now = TimeSpan.FromSeconds(1);
        launch.Connected = true;
        launch.PumpTicks(1);
        launch.Now = TimeSpan.FromSeconds(2);
        launch.Post("Scanning vault. 2 files to index.", "Scan complete. 2 files indexed.");
        launch.Now = TimeSpan.FromSeconds(3);
        launch.Post("Editor pane 1 of 1, Empty pane.");
        Assert.Empty(launch.Raised);

        Task advise = TimerHarness.Later(() => launch.Advised = true);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count >= 4), "no tick drained the queue once the advise landed");
        advise.GetAwaiter().GetResult();
        launch.PumpUntilTheNextCheck();
        Assert.Equal(
            ["Vault opened.", "Scanning vault. 2 files to index.", "Scan complete. 2 files indexed.", "Editor pane 1 of 1, Empty pane."],
            launch.Raised);
        Assert.Equal(["lines=4, droppedOldest=0, at=3000ms, advise=present, drained=advise"], launch.Drains);
    });

    /// <summary>
    /// OD-7, the hybrid (d): a hold runs from the latest moment a listening
    /// client and a connected provider are there together — a provider lost
    /// before its three seconds and found again starts afresh — and a hold
    /// that runs out while a client listens delivers, the diagnostic recording
    /// <c>advise=absent, drained=timeout</c>.
    /// </summary>
    [Fact]
    public void AHoldThatRunsOutWhileAClientListensDeliversAndSaysSo() => RunSta(() =>
    {
        var launch = new TimerHarness { Connected = false, Advised = false };
        launch.Post("Vault opened.");
        launch.Now = TimeSpan.FromSeconds(1);
        launch.Connected = true;
        launch.PumpTicks(1);
        launch.Now = TimeSpan.FromSeconds(3);
        launch.Connected = false;
        launch.PumpTicks(1);
        launch.Now = TimeSpan.FromMilliseconds(3500);
        launch.Connected = true;
        launch.PumpTicks(1);
        launch.Now = TimeSpan.FromSeconds(4);
        launch.PumpTicks(2);
        launch.Now = TimeSpan.FromMilliseconds(6499);
        launch.PumpTicks(2);
        Assert.Empty(launch.Raised);

        launch.Now = TimeSpan.FromMilliseconds(6500);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count >= 1), "the fresh hold never ran out");
        launch.PumpUntilTheNextCheck();
        Assert.Equal(["Vault opened."], launch.Raised);
        Assert.Equal(["lines=1, droppedOldest=0, at=6500ms, advise=absent, drained=timeout"], launch.Drains);
    });

    /// <summary>
    /// OD-7, the hybrid (e), codex PR 1 round 3: a reader restarted while the
    /// peer stays connected — NVDA quit and started again — does not inherit
    /// the old reader's elapsed hold. The hold runs from the first check where
    /// a listening client and a connected provider are there together, and
    /// either one's absence resets it, so with the provider connected long
    /// before, the new client's lines wait for its own advise, or for three
    /// seconds from its own arrival without one. That holds when the reader
    /// was the only client: UIA's listening flag is an aggregate, so with
    /// another client listening throughout it never goes absent and the hold
    /// is not restarted (contract 40 AR-27). Production's own timer, pumped;
    /// the fact never calls the check.
    /// </summary>
    [Fact]
    public void ARestartedReaderWaitsForItsOwnAdviseNotTheOldHold() => RunSta(() =>
    {
        var launch = new TimerHarness { Listening = false, Advised = false };
        launch.Post("Vault opened.");
        launch.Now = TimeSpan.FromSeconds(10);
        launch.PumpTicks(2);
        launch.Listening = true;
        launch.PumpTicks(2);
        launch.Now = TimeSpan.FromSeconds(11);
        launch.PumpTicks(2);
        Assert.Empty(launch.Raised);

        Task advise = TimerHarness.Later(() => launch.Advised = true);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count >= 1), "no tick drained the line once the new reader's advise landed");
        advise.GetAwaiter().GetResult();
        Assert.Equal(["Vault opened."], launch.Raised);

        launch.Listening = false;
        launch.Advised = false;
        launch.Now = TimeSpan.FromSeconds(15);
        launch.Post("Right pane hidden.");
        launch.Now = TimeSpan.FromSeconds(20);
        launch.PumpTicks(2);
        launch.Listening = true;
        launch.PumpTicks(2);
        launch.Now = TimeSpan.FromMilliseconds(22999);
        launch.PumpTicks(2);
        Assert.Equal(["Vault opened."], launch.Raised);

        launch.Now = TimeSpan.FromSeconds(23);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count >= 2), "the restarted reader's hold never ran out");
        launch.PumpUntilTheNextCheck();
        Assert.Equal(["Vault opened.", "Right pane hidden."], launch.Raised);
        Assert.Equal(
            [
                "lines=1, droppedOldest=0, at=11000ms, advise=present, drained=advise",
                "lines=1, droppedOldest=0, at=23000ms, advise=absent, drained=timeout",
            ],
            launch.Drains);
    });

    /// <summary>
    /// Codex PR 1 round 5 (hold model, row R0 × the sole reader quits): a
    /// sole reader that quits and restarts while NOTHING is queued. Paired,
    /// drained and idle, the dispatcher runs its epoch watch, whose check sees
    /// the reader gone, clears the pairing epoch and stops. The reader returns
    /// with nothing posted, so no check runs. The first line after the restart
    /// finds no epoch: it starts a fresh hold and is queued, never raised into
    /// the new reader's pre-advise gap, until that hold runs out. While the
    /// line waits the poll samples instead of the watch; idle and paired again,
    /// the watch resumes.
    /// </summary>
    [Fact]
    public void AnIdleSoleReaderRestartStartsAFreshHold()
    {
        var launch = new LaunchHarness { Connected = true, Advised = false };
        launch.Post("Vault opened.");
        Assert.Empty(launch.Raised);
        launch.Now = AccessibilityNotificationDispatcher.AdviseHold;
        launch.Tick!();
        Assert.Equal(["Vault opened."], launch.Raised.Select(line => line.Text));
        Assert.Null(launch.Tick);
        Assert.NotNull(launch.Watch);

        // Idle and paired: the watch's check changes nothing.
        launch.Now = TimeSpan.FromSeconds(60);
        launch.Watch!();
        Assert.NotNull(launch.Watch);

        // The sole reader quits: the watch sees it, clears the epoch, stops.
        launch.Listening = false;
        launch.Watch!();
        Assert.Null(launch.Watch);

        // The new reader registers; nothing checks until the next post, which
        // starts a fresh hold and waits in the queue.
        launch.Listening = true;
        launch.Now = TimeSpan.FromSeconds(120);
        launch.Post("Right pane hidden.");
        Assert.Single(launch.Raised);
        Assert.NotNull(launch.Tick);
        Assert.Null(launch.Watch);

        launch.Now = TimeSpan.FromSeconds(122);
        launch.Tick!();
        Assert.Single(launch.Raised);
        launch.Now = TimeSpan.FromSeconds(123);
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Right pane hidden."], launch.Raised.Select(line => line.Text));
        Assert.Null(launch.Tick);
        Assert.NotNull(launch.Watch);
        Assert.Equal(2, launch.WatchesStarted);
        Assert.Equal(
            [
                "lines=1, droppedOldest=0, at=3000ms, advise=absent, drained=timeout",
                "lines=1, droppedOldest=0, at=123000ms, advise=absent, drained=timeout",
            ],
            launch.Drains);
    }

    /// <summary>
    /// Codex PR 1 round 5, the same restart on production's own timers: after
    /// the drain the epoch watch starts; the sole reader leaves on another
    /// thread with nothing queued and no post, and the watch's own tick — never
    /// a call from the fact — sees it and stops. The line posted after the
    /// reader returns waits out a fresh hold.
    /// </summary>
    [Fact]
    public void AnIdleReaderRestartIsSeenByTheWatchOnProductionsTimer() => RunSta(() =>
    {
        var launch = new TimerHarness { Advised = false };
        launch.Post("Vault opened.");
        launch.Now = AccessibilityNotificationDispatcher.AdviseHold;
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count >= 1), "the hold never ran out");
        Assert.True(TimerHarness.PumpUntil(() => launch.WatchesStarted == 1), "no watch started once paired and idle");

        Task quit = TimerHarness.Later(() => launch.Listening = false);
        Assert.True(TimerHarness.PumpUntil(() => launch.WatchesStopped == 1), "the watch never saw the sole reader leave");
        quit.GetAwaiter().GetResult();
        Assert.True(launch.WatchTicks >= 1, "the watch stopped without ticking");

        launch.Listening = true;
        launch.Now = TimeSpan.FromSeconds(60);
        launch.Post("Right pane hidden.");
        launch.PumpTicks(2);
        Assert.Equal(["Vault opened."], launch.Raised);

        launch.Now = TimeSpan.FromSeconds(63);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count >= 2), "the fresh hold never ran out");
        Assert.Equal(["Vault opened.", "Right pane hidden."], launch.Raised);
        Assert.Equal(
            [
                "lines=1, droppedOldest=0, at=3000ms, advise=absent, drained=timeout",
                "lines=1, droppedOldest=0, at=63000ms, advise=absent, drained=timeout",
            ],
            launch.Drains);
    });

    /// <summary>
    /// Codex PR 1 round 5, the watch's cost (hold model, rows U0/U1): it runs
    /// only while a pair is held. A process no client listens to watches
    /// nothing, whether lines are queued, expire or are queued again.
    /// </summary>
    [Fact]
    public void AProcessNoClientListensToRunsNoWatch()
    {
        var launch = new LaunchHarness { Listening = false, Connected = true };
        launch.Post("Vault opened.");
        launch.Tick!();
        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        launch.Tick!();
        Assert.Null(launch.Tick);
        launch.Post("Right pane hidden.");
        Assert.NotNull(launch.Tick);
        Assert.Empty(launch.Raised);
        Assert.Equal(0, launch.WatchesStarted);
        Assert.Null(launch.Watch);
    }

    /// <summary>
    /// Codex PR 1 round 5: the shell journey's test-only launch switch is
    /// inert unless the process is a census instance AND the variable holds a
    /// positive whole number of milliseconds; then it holds only the status
    /// provider absent, only until that long after the first frame, and
    /// never makes an absent provider present.
    /// </summary>
    [Fact]
    public void TheTestLaunchQueueSwitchIsInertOutsideACensusInstance()
    {
        TimeSpan elapsed = TimeSpan.Zero;
        bool connected = true;
        var seams = new AccessibilityNotificationDispatcher.LaunchSeams(
            () => true,
            () => connected,
            _ => new StopPoll(() => { }),
            _ => new StopPoll(() => { }),
            () => elapsed,
            (_, _) => { });
        foreach (var (instance, milliseconds) in new (string?, string?)[]
        {
            (null, "3000"), (string.Empty, "3000"), ("census", null), ("census", string.Empty),
            ("census", "0"), ("census", "-5"), ("census", "3s"), ("census", "1.5"),
        })
        {
            Assert.Same(seams, AccessibilityNotificationDispatcher.LaunchSeams.WithTestLaunchQueue(seams, instance, milliseconds));
        }

        AccessibilityNotificationDispatcher.LaunchSeams held =
            AccessibilityNotificationDispatcher.LaunchSeams.WithTestLaunchQueue(seams, "census", "3000");
        Assert.Same(seams.Advised, held.Advised);
        Assert.Same(seams.StartPoll, held.StartPoll);
        Assert.Same(seams.StartWatch, held.StartWatch);
        Assert.Same(seams.Elapsed, held.Elapsed);
        Assert.Same(seams.Diagnose, held.Diagnose);
        elapsed = TimeSpan.FromMilliseconds(2999);
        Assert.False(held.Connected());
        elapsed = TimeSpan.FromMilliseconds(3000);
        Assert.True(held.Connected());
        connected = false;
        Assert.False(held.Connected());
    }

    /// <summary>
    /// OD-7, codex round 19: Done is launch bookkeeping only. After a normal
    /// flip, a conjunct that regresses — the status provider lost, or no
    /// client listening any more — makes a post queue again, never raise into
    /// a deaf process, and restarts the poll; when readiness returns on
    /// another thread with no further post, production's own timer delivers
    /// that line exactly once and stops. The fact pumps the dispatcher and
    /// never calls the check.
    /// </summary>
    [Fact]
    public void AfterDoneALineWaitsWhileReadinessRegressesAndOneTickDeliversIt() => RunSta(() =>
    {
        var launch = new TimerHarness { Connected = false };
        launch.Post("Vault opened.");
        Task connect = TimerHarness.Later(() => launch.Connected = true);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count == 1), "no tick flipped the launch phase");
        connect.GetAwaiter().GetResult();

        launch.Connected = false;
        launch.Post("Right pane hidden.");
        Assert.Equal(["Vault opened."], launch.Raised);
        Task reconnect = TimerHarness.Later(() => launch.Connected = true);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count == 2), "no tick delivered the line once the provider returned");
        reconnect.GetAwaiter().GetResult();

        launch.Listening = false;
        launch.Post("Right pane shown.");
        Assert.Equal(["Vault opened.", "Right pane hidden."], launch.Raised);
        Task listen = TimerHarness.Later(() => launch.Listening = true);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count == 3), "no tick delivered the line once a client listened again");
        listen.GetAwaiter().GetResult();

        launch.PumpUntilTheNextCheck();
        Assert.Equal(["Vault opened.", "Right pane hidden.", "Right pane shown."], launch.Raised);
        Assert.Equal(Enumerable.Repeat("lines=1, droppedOldest=0, at=0ms, advise=present, drained=advise", 3), launch.Drains);
        Assert.Equal((3, 3), (launch.PollsStarted, launch.PollsStopped));
    });

    /// <summary>
    /// OD-7, codex round 18 (iii): after the launch a queued line waits at
    /// most the launch window from its own post and is then dropped unspoken
    /// — never raised late, not even when readiness arrives on the very tick
    /// it turns thirty seconds old — and when the last one goes the poll
    /// stops, so it always ends. Production's own timer, pumped.
    /// </summary>
    [Fact]
    public void AQueuedLineIsDroppedThirtySecondsAfterItsPostNeverRaisedLate() => RunSta(() =>
    {
        TimeSpan window = AccessibilityNotificationDispatcher.LaunchWindow;
        var launch = new TimerHarness { Connected = false, Now = window };
        launch.Post("Pane resized, 60 percent.");
        launch.Now = window + TimeSpan.FromSeconds(10);
        launch.Post("Right pane hidden.");

        launch.Now = window + window - TimeSpan.FromMilliseconds(1);
        launch.PumpTicks(2);
        Assert.Equal(["expired, never ready"], launch.Drains);

        launch.Now = window + window;
        Assert.True(TimerHarness.PumpUntil(() => launch.Drains.Count == 2), "no tick dropped the line posted thirty seconds earlier");
        Assert.Equal((1, 0), (launch.PollsStarted, launch.PollsStopped));

        launch.Now = window + window + TimeSpan.FromSeconds(10);
        launch.Connected = true;
        Assert.True(TimerHarness.PumpUntil(() => launch.Drains.Count == 3), "no tick dropped the second line at its thirty seconds");
        Assert.Empty(launch.Raised);
        Assert.Equal((1, 1), (launch.PollsStarted, launch.PollsStopped));

        launch.Connected = false;
        launch.Now = window + window + TimeSpan.FromSeconds(20);
        launch.Post("Right pane shown.");
        launch.Now = window + window + window + TimeSpan.FromSeconds(20);
        Assert.True(TimerHarness.PumpUntil(() => launch.Drains.Count == 4), "no tick dropped the third line at its thirty seconds");
        Assert.Equal(
            ["expired, never ready", "dropped=1, unready too long", "dropped=1, unready too long", "dropped=1, unready too long"],
            launch.Drains);
        Assert.Equal((2, 2), (launch.PollsStarted, launch.PollsStopped));
        int ticks = launch.Ticks;
        TimerHarness.PumpFor(TimeSpan.FromMilliseconds(600));
        Assert.Equal(ticks, launch.Ticks);

        launch.Connected = true;
        launch.Post("Scan complete. 2 files indexed.");
        Assert.Equal(["Scan complete. 2 files indexed."], launch.Raised);
    });

    /// <summary>
    /// OD-7, codex round 20: expiry is per entry, never a wholesale clear.
    /// Each queued line expires thirty seconds after its own post — the
    /// launch's expiry is only its lines, posted by the first frame, reaching
    /// their deadline — so under the fake clock an old entry and a young one
    /// posted at 29 s part at 30 s: the old one is dropped and the young one
    /// still waits, past 58 s; and when readiness returns before its deadline,
    /// with no further post, production's own timer delivers it exactly once.
    /// </summary>
    [Fact]
    public void EachQueuedLineExpiresAtItsOwnDeadlineNeverTheWholeQueue() => RunSta(() =>
    {
        TimeSpan window = AccessibilityNotificationDispatcher.LaunchWindow;
        var launch = new TimerHarness { Connected = false };
        launch.Post("Vault opened.");
        launch.Now = window - TimeSpan.FromSeconds(1);
        launch.Post("Pane resized, 60 percent.");

        launch.Now = window;
        Assert.True(TimerHarness.PumpUntil(() => launch.Drains.Count == 2), "no tick expired the old line");
        Assert.Equal(["dropped=1, unready too long", "expired, never ready"], launch.Drains);

        launch.Now = window + window - TimeSpan.FromSeconds(1) - TimeSpan.FromMilliseconds(1);
        launch.PumpTicks(2);
        Assert.Equal(["dropped=1, unready too long", "expired, never ready"], launch.Drains);
        Assert.Empty(launch.Raised);
        Assert.Equal((1, 0), (launch.PollsStarted, launch.PollsStopped));

        Task connect = TimerHarness.Later(() => launch.Connected = true);
        Assert.True(TimerHarness.PumpUntil(() => launch.Raised.Count >= 1), "no tick delivered the young line once readiness returned");
        connect.GetAwaiter().GetResult();
        launch.PumpUntilTheNextCheck();
        Assert.Equal(["Pane resized, 60 percent."], launch.Raised);
        Assert.Equal(
            ["dropped=1, unready too long", "expired, never ready", "lines=1, droppedOldest=0, at=58999ms, advise=present, drained=advise"],
            launch.Drains);
        Assert.Equal((1, 1), (launch.PollsStarted, launch.PollsStopped));
    });

    /// <summary>OD-7: the same rule after Done — a line posted while the
    /// status provider is null waits for it, and is raised once, in order,
    /// when it connects. Done never goes back: the launch window closing while
    /// that line waits neither expires anything nor drops it early.</summary>
    [Fact]
    public void AfterDoneALineWaitsForTheProviderAcrossTheLaunchWindow()
    {
        var launch = new LaunchHarness { Connected = true };
        launch.Post("Vault opened.");
        launch.Connected = false;
        launch.Now = TimeSpan.FromSeconds(20);
        launch.Post("Scan complete. 2 files indexed.");
        Assert.Equal(["Vault opened."], launch.Raised.Select(line => line.Text));

        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        launch.Tick!();
        Assert.Empty(launch.Drains);

        launch.Connected = true;
        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow + TimeSpan.FromSeconds(1);
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Scan complete. 2 files indexed."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=1, droppedOldest=0, at=31000ms, advise=present, drained=advise"], launch.Drains);
        Assert.Null(launch.Tick);
    }

    /// <summary>OD-7: a process ready at its first post — a listening client
    /// and a connected provider — ends the phase there: the line is raised at
    /// once, exactly once, and nothing is queued or polled for — each polite
    /// line still under its own activity ID (contract 38 D-1).</summary>
    [Fact]
    public void AProcessReadyAtItsFirstLineRaisesEveryLineAtOnce()
    {
        var launch = new LaunchHarness { Connected = true };
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(
            ["slate-accessibility-announcement.1", "slate-accessibility-announcement.2"],
            launch.Raised.Select(line => line.ActivityId));
        Assert.Equal(0, launch.PollsStarted);
        Assert.Empty(launch.Drains);
        Assert.Equal(
            [
                (HostDiagnosticEvent.AnnouncementSource, "statusPeerProvider=connected"),
                (HostDiagnosticEvent.AnnouncementLaunchSettled, "outcome=ready-empty, lines=0, lost=0, at=0ms, advise=present"),
            ],
            launch.Logged);
    }

    /// <summary>#2021, the rule itself: with Slate in focus since the start of the spell, the
    /// focus term holds a wait after that start, and not a millisecond sooner.</summary>
    [Fact]
    public void TheFocusTermHoldsAWaitAfterSlateGainsFocus()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan front = TimeSpan.FromSeconds(2);
        Assert.False(AccessibilityNotificationDispatcher.WindowTermHolds(front, front + wait - TimeSpan.FromMilliseconds(1)));
        Assert.True(AccessibilityNotificationDispatcher.WindowTermHolds(front, front + wait));
    }

    /// <summary>#2021, the rule itself: without focus the term never holds, at the first frame,
    /// a wait in, or thirty seconds in. Nothing but focus lets the launch lines out, as the
    /// dispatcher facts below show.</summary>
    [Fact]
    public void AWindowNeverAtTheFrontNeverHoldsItsTerm()
    {
        Assert.False(AccessibilityNotificationDispatcher.WindowTermHolds(null, TimeSpan.Zero));
        Assert.False(AccessibilityNotificationDispatcher.WindowTermHolds(null, AccessibilityNotificationDispatcher.WindowFrontWait));
        Assert.False(AccessibilityNotificationDispatcher.WindowTermHolds(null, AccessibilityNotificationDispatcher.LaunchWindow));
    }

    /// <summary>#2021, the rule itself: a window at the front long before the other terms
    /// hold has served its wait, so its term holds the moment they do.</summary>
    [Fact]
    public void AWindowAtTheFrontLongBeforeTheOtherTermsHoldsAsSoonAsTheyDo()
    {
        TimeSpan front = TimeSpan.Zero;
        TimeSpan others = TimeSpan.FromSeconds(5);
        Assert.True(others - front >= AccessibilityNotificationDispatcher.WindowFrontWait, "premise: the window's wait passed before the other terms held");
        Assert.True(AccessibilityNotificationDispatcher.WindowTermHolds(front, others));
    }

    /// <summary>#2021, the owner's rule through the dispatcher: at launch a line waits until
    /// Slate has had focus for a wait, unbroken, as well as for readiness, since a screen reader
    /// drops a line raised before the focus event that follows the foreground change. A client
    /// listens, UIA has advised the process and the provider is connected, so only focus holds
    /// the lines, and nothing polls while Slate is in the background. It gains focus 400 ms in,
    /// at the watch's check, which starts the poll: the tick a wait after the first frame
    /// releases nothing, since the wait counts from focus, and the poll's tick a wait after
    /// focus drains the lines once, in order, and settles the launch. Focus is never asked
    /// again.</summary>
    [Fact]
    public void ALaunchLineWaitsAWaitAfterSlateGainsFocus()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan frontAt = TimeSpan.FromMilliseconds(400);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        Assert.False(launch.WindowFront, "premise: Slate does not have focus at the first frame");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Raised);
        Assert.Equal(0, launch.PollsStarted);

        launch.Now = frontAt;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = wait;
        launch.Tick!();
        Assert.Empty(launch.Raised);
        launch.Now = frontAt + wait - TimeSpan.FromMilliseconds(1);
        launch.Tick!();
        Assert.Empty(launch.Raised);
        Assert.Empty(launch.Settled);

        launch.Now = frontAt + wait;
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal([$"outcome=drained, lines=2, lost=0, at={(int)(frontAt + wait).TotalMilliseconds}ms, advise=present"], launch.Settled);
        Assert.Null(launch.Tick);

        int reads = launch.WindowReads;
        launch.WindowFront = false;
        launch.Post("Right pane hidden.");
        Assert.Equal(3, launch.Raised.Count);
        Assert.Equal(reads, launch.WindowReads);
    }

    /// <summary>#2021, the owner's call of 2026-12-31: Slate reads its launch lines only once it
    /// has focus, however long it stays in the background, and its thirty seconds raise nothing
    /// into a window without focus. A client listens, UIA has advised the process and the
    /// provider is connected from the first frame, so only focus holds the lines. Checks a wait
    /// in, a millisecond before thirty seconds and at thirty seconds raise nothing, drain
    /// nothing and settle nothing. Slate gains focus 35 s in, and the check a wait later raises
    /// the lines once, in order, through the one drain, and settles the launch drained with
    /// nothing lost. The launch is then Done: focus is never asked again, and a later line is
    /// raised at once.</summary>
    [Fact]
    public void ALaunchLineHeldPastThirtySecondsWithoutFocusIsRaisedOnceAWaitAfterFocus()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        TimeSpan focusAt = TimeSpan.FromSeconds(35);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Raised);

        launch.Now = wait;
        launch.NextCheck();
        launch.Now = limit - TimeSpan.FromMilliseconds(1);
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        launch.Now = limit;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        Assert.Empty(launch.Drains);
        Assert.Empty(launch.Settled);

        launch.Now = focusAt;
        launch.WindowFront = true;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        launch.Now = focusAt + wait;
        launch.NextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=36500ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=36500ms, advise=present"], launch.Settled);
        Assert.Null(launch.Tick);

        int reads = launch.WindowReads;
        launch.Post("Right pane hidden.");
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index.", "Right pane hidden."], launch.Raised.Select(line => line.Text));
        Assert.Equal(reads, launch.WindowReads);
    }

    /// <summary>#2021: a window that comes to the front late lets the lines out a wait after its
    /// own front, and no sooner. Every other term holds from the first frame, so only the window
    /// holds the lines. A wait in, with no front seen, nothing is raised. The window comes to the
    /// front ten seconds in; a millisecond before a wait after that nothing is raised, and at the
    /// wait the lines are raised once, in order, through the one drain, and the launch settles
    /// drained with nothing lost.</summary>
    [Fact]
    public void AWindowThatComesToTheFrontLateReleasesTheLinesAWaitAfterItsFront()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan frontAt = TimeSpan.FromSeconds(10);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only the window holds the lines");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Raised);

        launch.Now = wait;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        launch.Now = frontAt;
        launch.WindowFront = true;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        launch.Now = frontAt + wait - TimeSpan.FromMilliseconds(1);
        launch.Tick!();
        Assert.Empty(launch.Raised);
        Assert.Empty(launch.Settled);

        launch.Now = frontAt + wait;
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=11500ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=11500ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: focus is asked at every launch check, and its spell opens at the first
    /// check that finds Slate at the front, whether or not the other terms hold yet. Slate has
    /// focus from the first frame and the provider connects five seconds in, so the wait has
    /// long passed: the lines go out at the check where the provider connects, and focus was
    /// asked once at each check.</summary>
    [Fact]
    public void AWindowAtTheFrontBeforeTheRestOfReadinessReleasesTheLinesWhenTheRestHolds()
    {
        TimeSpan connectedAt = TimeSpan.FromSeconds(5);
        var launch = new LaunchHarness(withWindow: true) { WindowFront = true };
        Assert.False(launch.Connected, "premise: the provider is absent at the first frame");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Equal(2, launch.WindowReads);
        Assert.Empty(launch.Raised);

        launch.Now = connectedAt;
        launch.Connected = true;
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal([$"outcome=drained, lines=2, lost=0, at={(int)connectedAt.TotalMilliseconds}ms, advise=present"], launch.Settled);
        Assert.Equal(3, launch.WindowReads);
    }

    /// <summary>#2021: lines that only focus holds are neither raised nor dropped at thirty
    /// seconds, nor at any later check while Slate stays in the background. A client listens,
    /// UIA has advised the process and the provider is connected from the first frame. The
    /// checks a millisecond before thirty seconds, at thirty seconds, at 30.05 s and ten minutes
    /// in raise nothing, drain nothing and settle nothing, no poll ever runs, and the epoch
    /// watch keeps checking.</summary>
    [Fact]
    public void LinesOnlyFocusHoldsAreNeitherRaisedNorDroppedAtThirtySeconds()
    {
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = limit - TimeSpan.FromMilliseconds(1);
        launch.NextCheck();
        Assert.Empty(launch.Raised);

        launch.Now = limit;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        launch.Now = TimeSpan.FromMilliseconds(30050);
        launch.NextCheck();
        launch.Now = TimeSpan.FromMinutes(10);
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        Assert.Empty(launch.Drains);
        Assert.Empty(launch.Settled);
        Assert.Equal(0, launch.PollsStarted);
        Assert.NotNull(launch.Watch);
    }

    /// <summary>#2021: focus that comes just before thirty seconds still waits the whole wait,
    /// since the thirty seconds raise nothing. Every other term holds from the first frame.
    /// Slate gains focus 29 s in; the checks at thirty seconds and a millisecond before the wait
    /// ends raise nothing, and the check at 30.5 s raises the lines once, in order, through the
    /// one drain, and settles the launch drained with nothing lost.</summary>
    [Fact]
    public void FocusThatComesJustBeforeThirtySecondsStillWaitsTheWholeWait()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        TimeSpan focusAt = TimeSpan.FromSeconds(29);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        Assert.True(limit - focusAt < wait, "premise: Slate gains focus less than a wait before thirty seconds");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Raised);

        launch.Now = focusAt;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = limit;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        launch.Now = focusAt + wait - TimeSpan.FromMilliseconds(1);
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        Assert.Empty(launch.Settled);

        launch.Now = focusAt + wait;
        launch.NextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=30500ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=30500ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: the check that would raise the lines asks for focus itself, so a spell
    /// whose end no message reported raises nothing. Every other term holds from the first
    /// frame. Slate gains focus 5 s in, and the next check comes at 7 s, after the wait would
    /// have ended, with Slate in the background: it raises nothing and closes the spell. Slate
    /// is back at 8 s, and the lines go out a wait after that, drained with nothing
    /// lost.</summary>
    [Fact]
    public void ACheckThatFindsFocusGoneRaisesNothingThoughTheWaitHadRun()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan focusAt = TimeSpan.FromSeconds(5);
        TimeSpan goneAt = TimeSpan.FromSeconds(7);
        TimeSpan backAt = TimeSpan.FromSeconds(8);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        Assert.True(goneAt - focusAt >= wait, "premise: the wait would have ended before the check that finds focus gone");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");

        launch.Now = focusAt;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = goneAt;
        launch.WindowFront = false;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        Assert.Null(launch.Dispatcher.FocusSince);

        launch.Now = backAt;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = backAt + wait - TimeSpan.FromMilliseconds(1);
        launch.NextCheck();
        Assert.Empty(launch.Raised);

        launch.Now = backAt + wait;
        launch.NextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=9500ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=9500ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: the launch's thirty seconds, and each launch line's, count only the time
    /// Slate has focus, and end only at a check where another term is unmet. Held by the
    /// provider, which never connects: Slate is in the background for 20 s and then in focus,
    /// so the checks at thirty seconds and a millisecond before fifty drop, raise and settle
    /// nothing, and the check at fifty seconds, thirty of them in focus, drops both lines and
    /// settles the launch expired with both lost. Held by the provider to the end: Slate in
    /// focus from the first frame and the provider first connecting at the check thirty seconds
    /// in, that check finds every term met, so it drops nothing, raises both lines and settles
    /// the launch drained.</summary>
    [Fact]
    public void TheLaunchsThirtySecondsCountOnlyFocusAndEndOnlyWhereAnotherTermIsUnmet()
    {
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        TimeSpan focusAt = TimeSpan.FromSeconds(20);
        var neverConnected = new LaunchHarness(withWindow: true);
        Assert.False(neverConnected.Connected, "premise: the provider is absent, and it never connects");
        neverConnected.Post("Vault opened.", "Scanning vault. 2 files to index.");
        neverConnected.Now = focusAt;
        neverConnected.WindowFront = true;
        neverConnected.NextCheck();
        neverConnected.Now = limit;
        neverConnected.NextCheck();
        Assert.Empty(neverConnected.Drains);
        neverConnected.Now = focusAt + limit - TimeSpan.FromMilliseconds(1);
        neverConnected.NextCheck();
        Assert.Empty(neverConnected.Drains);
        Assert.Empty(neverConnected.Settled);

        neverConnected.Now = focusAt + limit;
        neverConnected.NextCheck();
        Assert.Empty(neverConnected.Raised);
        Assert.Equal(["dropped=2, unready too long", "expired, never ready"], neverConnected.Drains);
        Assert.Equal(["outcome=expired, lines=0, lost=2, at=50000ms, advise=present"], neverConnected.Settled);
        Assert.Null(neverConnected.Tick);
        Assert.Null(neverConnected.Watch);

        var connectedAtTheEnd = new LaunchHarness(withWindow: true) { WindowFront = true };
        Assert.False(connectedAtTheEnd.Connected, "premise: the provider is absent at the first frame");
        connectedAtTheEnd.Post("Vault opened.", "Scanning vault. 2 files to index.");
        connectedAtTheEnd.Now = limit;
        connectedAtTheEnd.Connected = true;
        connectedAtTheEnd.NextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], connectedAtTheEnd.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=30000ms, advise=present, drained=advise"], connectedAtTheEnd.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=30000ms, advise=present"], connectedAtTheEnd.Settled);
    }

    /// <summary>#2021: launch lines held for minutes in the background are raised once a wait
    /// after Slate gains focus. Every other term holds from the first frame. The checks at
    /// thirty seconds, five minutes and ten minutes raise nothing; Slate gains focus ten minutes
    /// in, and the lines go out a wait later, drained with nothing lost.</summary>
    [Fact]
    public void ALaunchLineHeldMinutesInTheBackgroundIsRaisedOnceAWaitAfterFocus()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan focusAt = TimeSpan.FromMinutes(10);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        launch.NextCheck();
        launch.Now = TimeSpan.FromMinutes(5);
        launch.NextCheck();
        launch.Now = focusAt;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        Assert.Empty(launch.Settled);

        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = focusAt + wait - TimeSpan.FromMilliseconds(1);
        launch.NextCheck();
        Assert.Empty(launch.Raised);

        launch.Now = focusAt + wait;
        launch.NextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=601500ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=601500ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: focus lost during the wait raises nothing, and the wait starts again when
    /// Slate comes back. Every other term holds from the first frame. Slate gains focus 1 s in
    /// and loses it at 2 s, before its wait ends; it is back at 2.5 s, where a wait counted from
    /// the first focus would have ended, and that check raises nothing. A millisecond before a
    /// wait after the return nothing is raised, and at it the lines go out, drained with
    /// nothing lost.</summary>
    [Fact]
    public void FocusLostDuringTheWaitRaisesNothingAndTheWaitStartsAgainOnReturn()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan firstFocus = TimeSpan.FromSeconds(1);
        TimeSpan lostAt = TimeSpan.FromSeconds(2);
        TimeSpan backAt = TimeSpan.FromMilliseconds(2500);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        Assert.True(
            lostAt - firstFocus < wait && backAt - firstFocus >= wait,
            "premise: focus is lost before its wait ends, and comes back where a wait from the first focus would have ended");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");

        launch.Now = firstFocus;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = lostAt;
        launch.WindowFront = false;
        launch.NextCheck();
        launch.Now = backAt;
        launch.WindowFront = true;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        launch.Now = backAt + wait - TimeSpan.FromMilliseconds(1);
        launch.NextCheck();
        Assert.Empty(launch.Raised);

        launch.Now = backAt + wait;
        launch.NextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=4000ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=4000ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: a reader that starts after Slate comes back from minutes in the
    /// background hears the launch lines. The provider is connected from the first frame and no
    /// client listens. The check at thirty seconds, with Slate in the background, drops nothing
    /// and settles nothing: none of that time was in focus. Slate gains focus five minutes in,
    /// ten seconds before a client listens; at the check where the client listens, every term
    /// holds and focus has served its wait, so the lines go out, drained with nothing
    /// lost.</summary>
    [Fact]
    public void AReaderThatArrivesAfterSlateReturnsFromMinutesAwayHearsTheLaunchLines()
    {
        TimeSpan focusAt = TimeSpan.FromMinutes(5);
        TimeSpan listeningAt = focusAt + TimeSpan.FromSeconds(10);
        var launch = new LaunchHarness(withWindow: true) { Listening = false, Connected = true };
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        launch.NextCheck();
        Assert.Empty(launch.Drains);
        Assert.Empty(launch.Settled);

        launch.Now = focusAt;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = listeningAt;
        launch.Listening = true;
        launch.NextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=310000ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=310000ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: with no listening client, the launch ends thirty seconds of focus after
    /// Slate gains it, not thirty seconds after the first frame. The provider is connected from
    /// the first frame. Slate gains focus 10 s in; the checks at thirty seconds and a
    /// millisecond before forty raise, drop and settle nothing, and the check at forty seconds
    /// drops both lines and settles the launch expired with both lost. Nothing is left to check:
    /// neither the poll nor the watch runs after it.</summary>
    [Fact]
    public void WithNoListeningClientTheLaunchEndsThirtySecondsOfFocusLater()
    {
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        TimeSpan focusAt = TimeSpan.FromSeconds(10);
        var launch = new LaunchHarness(withWindow: true) { Listening = false, Connected = true };
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = focusAt;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = limit;
        launch.NextCheck();
        Assert.Empty(launch.Drains);
        Assert.Empty(launch.Settled);
        launch.Now = focusAt + limit - TimeSpan.FromMilliseconds(1);
        launch.NextCheck();
        Assert.Empty(launch.Settled);

        launch.Now = focusAt + limit;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        Assert.Equal(["dropped=2, unready too long", "expired, never ready"], launch.Drains);
        Assert.Equal(["outcome=expired, lines=0, lost=2, at=40000ms, advise=present"], launch.Settled);
        Assert.Null(launch.Tick);
        Assert.Null(launch.Watch);
    }

    /// <summary>#2021: a line posted after the launch lines while Slate is in the background is
    /// raised at once, and however many such lines come, none of them pushes a launch line out.
    /// Every other term holds from the first frame. Sixteen lines posted forty seconds in, with
    /// Slate in the background, are each raised as it is posted. Slate gains focus at fifty
    /// seconds, and a wait later the two launch lines go out, drained with nothing dropped or
    /// lost.</summary>
    [Fact]
    public void ALaterLinePostedInTheBackgroundWhileLaunchLinesWaitIsRaisedAtOnceAndPushesNoneOut()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan focusAt = TimeSpan.FromSeconds(50);
        string[] later = [.. Enumerable.Range(0, AccessibilityNotificationDispatcher.LaunchQueueCapacity).Select(index => $"Line {index}.")];
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = TimeSpan.FromSeconds(40);
        launch.Post(later);
        Assert.Equal(later, launch.Raised.Select(line => line.Text));

        launch.Now = focusAt;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = focusAt + wait;
        launch.NextCheck();
        Assert.Equal([.. later, "Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=51500ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=51500ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: while Slate has focus and its wait runs, a line posted after the launch
    /// lines waits behind them, so the launch lines are heard first. Every other term holds
    /// from the first frame. Slate gains focus forty seconds in; a line posted half a second
    /// later is not raised, and a wait after focus the drain raises the launch lines and then
    /// that line, once each, in order, and settles the launch drained with nothing
    /// lost.</summary>
    [Fact]
    public void ALinePostedDuringTheWaitIsRaisedBehindTheHeldLines()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan focusAt = TimeSpan.FromSeconds(40);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = focusAt;
        launch.WindowFront = true;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        launch.Now = focusAt + TimeSpan.FromMilliseconds(500);
        launch.Post("Right pane hidden.");
        Assert.Empty(launch.Raised);

        launch.Now = focusAt + wait;
        launch.NextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index.", "Right pane hidden."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=3, droppedOldest=0, at=41500ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=3, lost=0, at=41500ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: with no launch line waiting, a line posted after the launch lines' thirty
    /// seconds is raised at once where every other term holds, though Slate's wait has not run:
    /// only launch lines wait for it. Every other term holds from the first frame and nothing
    /// is posted in the first thirty seconds. Slate gains focus at 31 s, where a line is posted
    /// and raised at once, and the launch stays unsettled until a wait after focus, where it
    /// settles with nothing queued.</summary>
    [Fact]
    public void ALaterLineIsNotHeldForTheWaitWhenNoLaunchLineWaits()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan focusAt = TimeSpan.FromSeconds(31);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        launch.Now = focusAt;
        launch.WindowFront = true;
        launch.Post("Right pane hidden.");
        Assert.Equal(["Right pane hidden."], launch.Raised.Select(line => line.Text));
        Assert.Empty(launch.Settled);

        launch.Now = focusAt + wait;
        launch.NextCheck();
        Assert.Equal(["outcome=ready-empty, lines=0, lost=0, at=32500ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: nothing polls while launch lines wait and Slate stays in the background:
    /// the epoch watch checks once a second instead, so a Slate in the background costs one
    /// check a second, not four. Every other term holds from the first frame. The check that
    /// finds Slate in focus starts the poll and stops the watch, and the check that finds focus
    /// gone stops the poll and starts the watch again.</summary>
    [Fact]
    public void NoPollRunsWhileSlateStaysInTheBackground()
    {
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Equal(0, launch.PollsStarted);
        Assert.Null(launch.Tick);
        Assert.NotNull(launch.Watch);
        Assert.Equal(1, launch.WatchesStarted);

        launch.Now = TimeSpan.FromSeconds(1);
        launch.WindowFront = true;
        launch.Watch!();
        Assert.Equal(1, launch.PollsStarted);
        Assert.NotNull(launch.Tick);
        Assert.Null(launch.Watch);

        launch.Now = TimeSpan.FromSeconds(2);
        launch.WindowFront = false;
        launch.Tick!();
        Assert.Null(launch.Tick);
        Assert.NotNull(launch.Watch);
        Assert.Equal(2, launch.WatchesStarted);
        Assert.Empty(launch.Raised);
    }

    /// <summary>#2021: while launch lines wait and Slate is in the background, a later line
    /// that must wait starts no poll either: the epoch watch checks it once a second with the
    /// launch lines. The provider is connected from the first frame and no client listens, so
    /// every line waits, and Slate stays in the background. Two launch lines wait with the watch
    /// running, and a line posted 35 s in waits too, with still no poll and the watch
    /// running.</summary>
    [Fact]
    public void ALaterLineThatWaitsInTheBackgroundStartsNoPoll()
    {
        var launch = new LaunchHarness(withWindow: true) { Listening = false, Connected = true };
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.NotNull(launch.Watch);

        launch.Now = TimeSpan.FromSeconds(35);
        launch.Post("Right pane hidden.");
        Assert.Empty(launch.Raised);
        Assert.Equal(0, launch.PollsStarted);
        Assert.Null(launch.Tick);
        Assert.NotNull(launch.Watch);
    }

    /// <summary>#2021: a later line that waits in the background goes out at the watch's first
    /// check where every other term holds, with Slate still in the background, and the launch
    /// lines wait on for focus. The provider is connected from the first frame and no client
    /// listens, and Slate stays in the background. Two launch lines wait, and a line posted 35 s
    /// in waits too. A client listens at 36 s, and the watch's check there raises that line
    /// alone, through a drain of the other lines, with still no poll; the launch lines are
    /// neither raised nor dropped, and the launch has not settled.</summary>
    [Fact]
    public void ALaterLineThatWaitsInTheBackgroundIsRaisedAtTheWatchsCheckWhileTheLaunchLinesWaitOn()
    {
        var launch = new LaunchHarness(withWindow: true) { Listening = false, Connected = true };
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = TimeSpan.FromSeconds(35);
        launch.Post("Right pane hidden.");

        launch.Now = TimeSpan.FromSeconds(36);
        launch.Listening = true;
        launch.Watch!();
        Assert.Equal(["Right pane hidden."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=1, droppedOldest=0, at=36000ms, advise=present, drained=advise"], launch.Drains);
        Assert.Empty(launch.Settled);
        Assert.Equal(0, launch.PollsStarted);
        Assert.NotNull(launch.Watch);
    }

    /// <summary>#2021: each drain reports only the lines its own queues lost to their bound.
    /// Every other term holds from the first frame and Slate is in the background: seventeen
    /// launch lines keep the last sixteen. At 31 s the provider is gone and a later line waits;
    /// with the provider back, the watch's check raises it through a drain that reports nothing
    /// dropped, and the launch lines wait on. Slate gains focus at 40 s, and a wait later the
    /// launch lines go out through a drain that reports the one dropped, and the launch settles
    /// with one lost.</summary>
    [Fact]
    public void EachDrainReportsOnlyTheLinesItsOwnQueuesLost()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan focusAt = TimeSpan.FromSeconds(40);
        string[] lines = [.. Enumerable.Range(0, AccessibilityNotificationDispatcher.LaunchQueueCapacity + 1).Select(index => $"Line {index}.")];
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        launch.Post(lines);
        launch.Now = TimeSpan.FromSeconds(31);
        launch.Connected = false;
        launch.Post("Right pane hidden.");
        launch.Connected = true;
        launch.Watch!();
        Assert.Equal(["Right pane hidden."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=1, droppedOldest=0, at=31000ms, advise=present, drained=advise"], launch.Drains);

        launch.Now = focusAt;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = focusAt + wait;
        launch.NextCheck();
        Assert.Equal(["Right pane hidden.", .. lines.Skip(1)], launch.Raised.Select(line => line.Text));
        Assert.Equal(
            ["lines=1, droppedOldest=0, at=31000ms, advise=present, drained=advise", "lines=16, droppedOldest=1, at=41500ms, advise=present, drained=advise"],
            launch.Drains);
        Assert.Equal(["outcome=dropped, lines=16, lost=1, at=41500ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: a launch line's thirty seconds count focus from its post, not the launch
    /// clock. The provider is connected from the first frame and no client listens. A line
    /// posted 10 s in, with Slate in the background, has had no focus then; Slate gains focus at
    /// 12 s, and the line is still held a millisecond before 42 s, thirty seconds of focus later,
    /// and dropped at 42 s, where the launch's own thirty seconds of focus end too.</summary>
    [Fact]
    public void ALaunchLineExpiresThirtySecondsOfFocusAfterItsPost()
    {
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        TimeSpan focusAt = TimeSpan.FromSeconds(12);
        var launch = new LaunchHarness(withWindow: true) { Listening = false, Connected = true };
        launch.Now = TimeSpan.FromSeconds(10);
        launch.Post("Vault opened.");
        launch.Now = focusAt;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = focusAt + limit - TimeSpan.FromMilliseconds(1);
        launch.NextCheck();
        Assert.Empty(launch.Drains);
        Assert.Empty(launch.Settled);

        launch.Now = focusAt + limit;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        Assert.Equal(["dropped=1, unready too long", "expired, never ready"], launch.Drains);
        Assert.Equal(["outcome=expired, lines=0, lost=1, at=42000ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: a launch line left when the launch expires still waits for focus. No
    /// client listens; Slate has focus from the first frame. A line posted at the first frame
    /// and one twenty seconds later wait; the check at thirty seconds of focus drops the first
    /// and settles the launch expired with one lost, and keeps the second, which has had only
    /// ten. Slate leaves at 31 s, and when a client listens at 60 s every other term holds but
    /// focus does not, so the line is neither raised nor dropped. Slate is back at 90 s, and a
    /// wait later the line goes out, through the one drain.</summary>
    [Fact]
    public void ALaunchLineLeftAtExpiryStillWaitsForFocus()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan backAt = TimeSpan.FromSeconds(90);
        var launch = new LaunchHarness(withWindow: true) { Listening = false, Connected = true, WindowFront = true };
        launch.Post("Vault opened.");
        launch.Now = TimeSpan.FromSeconds(20);
        launch.Post("Scanning vault. 2 files to index.");
        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        launch.NextCheck();
        Assert.Equal(["dropped=1, unready too long", "expired, never ready"], launch.Drains);
        Assert.Equal(["outcome=expired, lines=0, lost=1, at=30000ms, advise=present"], launch.Settled);

        launch.Now = TimeSpan.FromSeconds(31);
        launch.WindowFront = false;
        launch.NextCheck();
        launch.Now = TimeSpan.FromSeconds(60);
        launch.Listening = true;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        Assert.Equal(["dropped=1, unready too long", "expired, never ready"], launch.Drains);

        launch.Now = backAt;
        launch.WindowFront = true;
        launch.NextCheck();
        launch.Now = backAt + wait;
        launch.NextCheck();
        Assert.Equal(["Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(
            ["dropped=1, unready too long", "expired, never ready", "lines=1, droppedOldest=0, at=91500ms, advise=present, drained=advise"],
            launch.Drains);
    }

    /// <summary>#2021: focus that comes and goes in spells shorter than the wait drops nothing,
    /// raises nothing and settles nothing while the other terms hold, however much focused time
    /// the spells add up to; the lines are raised once a whole wait passes in one spell. Every
    /// other term holds from the first frame. Slate has focus for the first second of every two
    /// for thirty-one spells, thirty-one seconds of focus in all, more than the launch's thirty,
    /// and nothing is dropped, raised or settled. From 62 s Slate keeps focus, and a wait later
    /// the lines go out, drained with nothing lost.</summary>
    [Fact]
    public void FocusInSpellsShorterThanTheWaitDropsNothingAndRaisesTheLinesOnceAWaitCompletes()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan spell = TimeSpan.FromSeconds(1);
        const int spells = 31;
        var launch = new LaunchHarness(withWindow: true) { Connected = true, WindowFront = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
        Assert.True(spell < wait, "premise: each spell of focus is shorter than the wait");
        Assert.True(spell * spells > AccessibilityNotificationDispatcher.LaunchWindow, "premise: the spells add up to more than thirty seconds of focus");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        for (int turn = 1; turn <= spells; turn++)
        {
            launch.Now = spell * ((2 * turn) - 1);
            launch.WindowFront = false;
            launch.NextCheck();
            launch.Now = spell * (2 * turn);
            launch.WindowFront = true;
            launch.NextCheck();
        }

        Assert.Empty(launch.Raised);
        Assert.Empty(launch.Drains);
        Assert.Empty(launch.Settled);

        TimeSpan lastFocus = spell * (2 * spells);
        launch.Now = lastFocus + wait - TimeSpan.FromMilliseconds(1);
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        launch.Now = lastFocus + wait;
        launch.NextCheck();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=63500ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=63500ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: only the launch waits for focus, and once the launch has settled and no
    /// launch line waits, focus is never asked again. Done: Slate in focus from the first frame
    /// lets the lines out when the provider connects a wait later, and Slate then leaving holds
    /// no later line. Expired: a launch whose provider never connected expires after thirty
    /// seconds of focus; once the provider connects, its later line is raised with Slate in the
    /// background.</summary>
    [Fact]
    public void OnlyTheLaunchWaitsForTheWindow()
    {
        var done = new LaunchHarness(withWindow: true) { WindowFront = true };
        Assert.False(done.Connected, "premise: the provider is absent at the first frame");
        done.Post("Vault opened.");
        done.Now = AccessibilityNotificationDispatcher.WindowFrontWait;
        done.Connected = true;
        done.Tick!();
        Assert.True(done.Settled is [_], "premise: the launch settled when the provider connected");
        Assert.Equal(2, done.WindowReads);
        done.WindowFront = false;
        done.Post("Right pane hidden.");
        Assert.Equal(["Vault opened.", "Right pane hidden."], done.Raised.Select(line => line.Text));
        Assert.Equal(2, done.WindowReads);

        var expired = new LaunchHarness(withWindow: true) { WindowFront = true };
        Assert.False(expired.Connected, "premise: the provider is absent at the first frame");
        expired.Post("Vault opened.");
        expired.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        expired.Tick!();
        Assert.Empty(expired.Raised);
        Assert.Equal(["outcome=expired, lines=0, lost=1, at=30000ms, advise=present"], expired.Settled);
        int readsAtExpiry = expired.WindowReads;
        Assert.True(readsAtExpiry > 0, "the launch asked for focus while it waited");

        expired.WindowFront = false;
        expired.Connected = true;
        expired.Post("Scan complete. 2 files indexed.");
        Assert.Equal(["Scan complete. 2 files indexed."], expired.Raised.Select(line => line.Text));
        Assert.Equal(readsAtExpiry, expired.WindowReads);
    }

    /// <summary>#2021, the production wiring: the element constructor asks whether a window of
    /// the thread that owns its window is the system's foreground window. Over an element in no
    /// window there is nothing to wait for. Built before its window is shown, as MainWindow
    /// builds its own, it asks once the window is shown: with no window at the front the answer
    /// is no; with a window of another thread of this process there, standing for the Recycle
    /// Bin worker's prompt, no; and with the window's own handle there, yes, though the window
    /// was never activated. The unit host cannot be relied on to hold the foreground, nor to
    /// keep its other windows out of it (Windows' foreground lock gives it to a process started
    /// by the one that holds it), so the foreground is given in GetForegroundWindow's
    /// place.</summary>
    [Fact]
    public void TheElementConstructorAsksWhetherAWindowOfItsWindowsThreadIsTheForegroundWindow() => WithAnotherSlateThread(prompt =>
    {
        Assert.Null(new AccessibilityNotificationDispatcher(new TextBlock()).WindowAtFront);

        var status = new TextBlock { Text = "Vault status" };
        var window = new Window
        {
            Content = status,
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        IntPtr foreground = IntPtr.Zero;
        Func<bool>? atFront = new AccessibilityNotificationDispatcher(status) { ForegroundWindow = () => foreground }.WindowAtFront;
        try
        {
            window.Show();
            Assert.False(window.IsActive, "premise: the window was never activated, so only the focus check can say yes");
            Assert.NotNull(atFront);
            Assert.False(atFront());
            foreground = prompt.Window;
            Assert.False(atFront());
            foreground = new WindowInteropHelper(window).Handle;
            Assert.True(atFront());
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>#2021: the check that first sees the window at the front starts its wait and
    /// raises nothing, even when it comes a wait into the launch, where a wait counted from the
    /// first frame or from the other terms would end. Every other term holds from the first
    /// frame, and the window is first seen at the front at the check one wait in: that check
    /// raises nothing, and the lines go out a wait after the front.</summary>
    [Fact]
    public void ALaunchCheckThatFirstSeesTheFrontAWaitInRaisesNothing()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan frontAt = wait;
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only the window holds the lines");
        Assert.False(launch.WindowFront, "premise: the window is not at the front at the first frame");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Raised);

        launch.Now = frontAt;
        launch.WindowFront = true;
        launch.NextCheck();
        Assert.Empty(launch.Raised);
        launch.Now = frontAt + wait - TimeSpan.FromMilliseconds(1);
        launch.Tick!();
        Assert.Empty(launch.Raised);

        launch.Now = frontAt + wait;
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal([$"outcome=drained, lines=2, lost=0, at={(int)(frontAt + wait).TotalMilliseconds}ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021, the focus check itself: a window of the thread that owns Slate's window,
    /// at the front, is Slate's.</summary>
    [Fact]
    public void TheForegroundCheckSaysYesForTheWindowsOwnHandle()
    {
        var handle = new IntPtr(0x10010);
        const uint thread = 7001;
        Assert.True(AccessibilityNotificationDispatcher.IsSlatesWindow(handle, thread, thread));
    }

    /// <summary>#2021, the focus check itself: a window of another process, whose thread is
    /// another, at the front is not Slate's, so Slate does not have focus.</summary>
    [Fact]
    public void AWindowOfAnotherProcessInFrontDoesNotCountAsFocus()
    {
        Assert.False(AccessibilityNotificationDispatcher.IsSlatesWindow(new IntPtr(0x20020), 7002, 7001));
    }

    /// <summary>#2021, the focus check itself: no window at the front, a zero handle, is not
    /// Slate's, whatever thread the lookup reports for it.</summary>
    [Fact]
    public void TheForegroundCheckSaysNoForAWindowWithNoHandle()
    {
        const uint thread = 7001;
        Assert.False(AccessibilityNotificationDispatcher.IsSlatesWindow(IntPtr.Zero, thread, thread));
    }

    /// <summary>#2021, the focus check itself: before the hook takes the thread that owns
    /// Slate's window, zero, no window is Slate's, even one whose thread the lookup cannot
    /// tell.</summary>
    [Fact]
    public void NoWindowIsSlatesBeforeTheHookTakesItsThread()
    {
        Assert.False(AccessibilityNotificationDispatcher.IsSlatesWindow(new IntPtr(0x30030), 0, 0));
    }

    /// <summary>#2021, the production wiring: WM_ACTIVATEAPP. Activation leaving for another
    /// thread of Slate's process closes the spell, as leaving for another program's does. The
    /// Recycle Bin worker's prompt, here a window of another thread of this process, takes
    /// activation and the front from Slate's window while its spell is open. The foreground is
    /// given in GetForegroundWindow's place, and each message is the WM_ACTIVATEAPP Windows
    /// sends (<see cref="WindowActivation"/>).</summary>
    [Fact]
    public void AnActivationLeavingForAnotherSlateThreadClosesTheSpell() => WithAnotherSlateThread(prompt =>
    {
        var status = new TextBlock { Text = "Vault status" };
        var window = new Window
        {
            Content = status,
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        IntPtr foreground = IntPtr.Zero;
        try
        {
            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
            window.Show();
            var dispatcher = new AccessibilityNotificationDispatcher(status) { ForegroundWindow = () => foreground };
            foreground = handle;
            WindowActivation.ActivateApp(window, active: true, 7002);
            Assert.True(dispatcher.FocusSince is not null, "premise: activation with Slate's window at the front opened a spell");

            foreground = prompt.Window;
            WindowActivation.ActivateApp(window, active: false, prompt.Thread);
            Assert.Null(dispatcher.FocusSince);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>#2021, the production wiring: activation that comes to Slate from any other
    /// thread, another program's or another of Slate's own, starts the focus spell afresh, even
    /// while one is open, since the thread that owns Slate's window had no activation just
    /// before it. Slate gains focus at a launch line's post 5 s in. At 6 s its window gets
    /// WM_ACTIVATEAPP from another program's thread, with no message of a loss before it, and
    /// the spell starts at 6 s; at 7 s it gets one from the Recycle Bin worker's prompt, here a
    /// window of another thread of this process, and the spell starts at 7 s. The window is
    /// never shown, and each message is the one Windows sends
    /// (<see cref="WindowActivation"/>).</summary>
    [Fact]
    public void AnActivationFromAnyOtherThreadStartsTheFocusSpellAfresh() => WithAnotherSlateThread(prompt =>
    {
        var window = new Window
        {
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        try
        {
            _ = new WindowInteropHelper(window).EnsureHandle();
            var launch = new LaunchHarness(withWindow: true) { WindowFront = true };
            launch.Dispatcher.HookActivateApp(window);
            launch.Now = TimeSpan.FromSeconds(5);
            launch.Post("Vault opened.");
            Assert.Equal(TimeSpan.FromSeconds(5), launch.Dispatcher.FocusSince);

            launch.Now = TimeSpan.FromSeconds(6);
            WindowActivation.ActivateApp(window, active: true, 7002);
            Assert.Equal(TimeSpan.FromSeconds(6), launch.Dispatcher.FocusSince);

            launch.Now = TimeSpan.FromSeconds(7);
            WindowActivation.ActivateApp(window, active: true, prompt.Thread);
            Assert.Equal(TimeSpan.FromSeconds(7), launch.Dispatcher.FocusSince);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>#2021, the production wiring: activation that comes to Slate from another
    /// program's thread drops the open spell even while no window of Slate's is at the front,
    /// and the first check that finds one there opens a spell. Slate gains focus at a launch
    /// line's post 5 s in. At 6 s its window gets WM_ACTIVATEAPP from that thread while no
    /// window of Slate's is at the front, and the spell is gone. At 7 s Slate's window is at the
    /// front, and the next check opens the spell there, not at 5 s. The window is never shown,
    /// and the message is the one Windows sends (<see cref="WindowActivation"/>).</summary>
    [Fact]
    public void AnActivationFromAnotherProcessDropsTheOpenSpellAndTheNextCheckOpensOne() => RunSta(() =>
    {
        var window = new Window
        {
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        try
        {
            _ = new WindowInteropHelper(window).EnsureHandle();
            var launch = new LaunchHarness(withWindow: true) { WindowFront = true };
            launch.Dispatcher.HookActivateApp(window);
            launch.Now = TimeSpan.FromSeconds(5);
            launch.Post("Vault opened.");
            Assert.True(launch.Dispatcher.FocusSince == TimeSpan.FromSeconds(5), "premise: the post opened the spell at 5 s");

            launch.Now = TimeSpan.FromSeconds(6);
            launch.WindowFront = false;
            WindowActivation.ActivateApp(window, active: true, 7002);
            Assert.Null(launch.Dispatcher.FocusSince);

            launch.Now = TimeSpan.FromSeconds(7);
            launch.WindowFront = true;
            launch.NextCheck();
            Assert.Equal(TimeSpan.FromSeconds(7), launch.Dispatcher.FocusSince);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>#2021, the production wiring: activation that brings Slate focus while launch
    /// lines wait starts the poll itself, before any check. Every other term holds from the
    /// first frame and Slate is in the background, so the lines wait with no poll, the watch
    /// checking. At 1 s Slate's window is at the front and gets WM_ACTIVATEAPP from another
    /// program's thread: the spell opens and the poll runs, the watch stopped, with no tick
    /// between, and the poll's tick a wait later drains the lines. The window is never shown,
    /// and the message is the one Windows sends.</summary>
    [Fact]
    public void AnActivationThatBringsFocusStartsThePollBeforeAnyCheck() => RunSta(() =>
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan focusAt = TimeSpan.FromSeconds(1);
        var window = new Window
        {
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        try
        {
            _ = new WindowInteropHelper(window).EnsureHandle();
            var launch = new LaunchHarness(withWindow: true) { Connected = true };
            launch.Dispatcher.HookActivateApp(window);
            Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
            launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
            Assert.Equal(0, launch.PollsStarted);
            Assert.NotNull(launch.Watch);

            launch.Now = focusAt;
            launch.WindowFront = true;
            WindowActivation.ActivateApp(window, active: true, 7002);
            Assert.Equal(1, launch.PollsStarted);
            Assert.NotNull(launch.Tick);
            Assert.Null(launch.Watch);
            Assert.Equal(focusAt, launch.Dispatcher.FocusSince);
            Assert.Empty(launch.Raised);

            launch.Now = focusAt + wait;
            launch.Tick!();
            Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>#2021, the production wiring: activation that leaves for another process's
    /// thread while launch lines wait closes the spell and stops the poll itself, before any
    /// check, the watch checking instead. As in
    /// <see cref="AnActivationThatBringsFocusStartsThePollBeforeAnyCheck"/>, Slate gains focus at
    /// 1 s by WM_ACTIVATEAPP and the poll runs. At 2 s another program takes the foreground, and
    /// Slate's window gets WM_ACTIVATEAPP leaving for a thread of that program's: the poll
    /// stops, the watch runs, the spell is closed, and nothing is raised. The window is never
    /// shown, and the message is the one Windows sends.</summary>
    [Fact]
    public void AnActivationToAnotherProcessStopsThePollAndTheWatchChecksInstead() => RunSta(() =>
    {
        var window = new Window
        {
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        try
        {
            _ = new WindowInteropHelper(window).EnsureHandle();
            var launch = new LaunchHarness(withWindow: true) { Connected = true };
            launch.Dispatcher.HookActivateApp(window);
            Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only focus holds the lines");
            launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
            launch.Now = TimeSpan.FromSeconds(1);
            launch.WindowFront = true;
            WindowActivation.ActivateApp(window, active: true, 7002);
            Assert.True(launch.Tick is not null && launch.Watch is null, "premise: the activation started the poll and stopped the watch");

            launch.Now = TimeSpan.FromSeconds(2);
            launch.WindowFront = false;
            WindowActivation.ActivateApp(window, active: false, 7002);
            Assert.Null(launch.Tick);
            Assert.NotNull(launch.Watch);
            Assert.Null(launch.Dispatcher.FocusSince);
            Assert.Empty(launch.Raised);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>#2021, the production wiring: a trip away by way of another Slate thread's
    /// window starts the wait again. Every other term holds from the first frame. Slate gains
    /// focus at the watch's check 1 s in, and the poll runs. At 2.4 s the Recycle Bin worker's
    /// prompt, here a window of another thread of this process, takes activation, and Slate's
    /// window gets WM_ACTIVATEAPP leaving for it. Another program's window then takes the front
    /// from the prompt and gives it back, between checks, which sends Slate's window nothing.
    /// At 2.6 s activation comes back from the prompt. The next check raises nothing, and the
    /// lines go out a wait after 2.6 s. The window is never shown, and each message is the one
    /// Windows sends (<see cref="WindowActivation"/>).</summary>
    [Fact]
    public void ATripAwayByWayOfAnotherSlateThreadsWindowStartsTheWaitAgain() => WithAnotherSlateThread(prompt =>
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan back = TimeSpan.FromMilliseconds(2600);
        var window = new Window
        {
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        try
        {
            _ = new WindowInteropHelper(window).EnsureHandle();
            var launch = new LaunchHarness(withWindow: true) { Connected = true };
            launch.Dispatcher.HookActivateApp(window);
            launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
            launch.Now = TimeSpan.FromSeconds(1);
            launch.WindowFront = true;
            launch.NextCheck();
            Assert.True(launch.Dispatcher.FocusSince == TimeSpan.FromSeconds(1) && launch.Tick is not null, "premise: the watch's check opened the spell at 1 s and started the poll");

            launch.Now = TimeSpan.FromMilliseconds(2400);
            launch.WindowFront = false;
            WindowActivation.ActivateApp(window, active: false, prompt.Thread);
            launch.Now = back;
            launch.WindowFront = true;
            WindowActivation.ActivateApp(window, active: true, prompt.Thread);
            launch.NextCheck();
            Assert.Empty(launch.Raised);
            launch.Now = back + wait - TimeSpan.FromMilliseconds(1);
            launch.NextCheck();
            Assert.Empty(launch.Raised);

            launch.Now = back + wait;
            launch.NextCheck();
            Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>#2021, the production wiring: any window of the thread that owns the
    /// dispatcher's window, at the front, is focus, another of its windows as well as that one.
    /// Two windows of this thread; the foreground is given as the other window's handle in
    /// GetForegroundWindow's place, and the dispatcher's own window is never activated.</summary>
    [Fact]
    public void AnotherSlateWindowInFrontCountsAsFocus() => RunSta(() =>
    {
        var status = new TextBlock { Text = "Vault status" };
        var window = new Window
        {
            Content = status,
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        var other = new Window
        {
            Width = 300,
            Height = 200,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        try
        {
            IntPtr otherHandle = new WindowInteropHelper(other).EnsureHandle();
            window.Show();
            Func<bool>? atFront = new AccessibilityNotificationDispatcher(status) { ForegroundWindow = () => otherHandle }.WindowAtFront;
            Assert.NotNull(atFront);
            Assert.False(window.IsActive, "premise: the dispatcher's own window was never activated");
            Assert.True(atFront());
        }
        finally
        {
            other.Close();
            window.Close();
        }
    });

    /// <summary>#2021, the production wiring before the first frame: MainWindow builds its
    /// dispatcher before its window has a handle, so the hook is added once the handle is made,
    /// and a spell that opens before the first frame counts from the first frame, the launch
    /// clock's zero. The window is never shown; the foreground is given as its handle in
    /// GetForegroundWindow's place, and the activation is the WM_ACTIVATEAPP Windows
    /// sends.</summary>
    [Fact]
    public void AFocusSpellBeforeTheFirstFrameCountsFromTheFirstFrame() => RunSta(() =>
    {
        var status = new TextBlock { Text = "Vault status" };
        var window = new Window
        {
            Content = status,
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        IntPtr foreground = IntPtr.Zero;
        try
        {
            var dispatcher = new AccessibilityNotificationDispatcher(status) { ForegroundWindow = () => foreground };
            foreground = new WindowInteropHelper(window).EnsureHandle();
            Assert.False(window.IsVisible, "premise: the window has not rendered a frame");
            WindowActivation.ActivateApp(window, active: true, 7002);
            Assert.Equal(TimeSpan.Zero, dispatcher.FocusSince);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>#2021, the production wiring over MainWindow's own nesting. MainWindow builds its
    /// dispatcher in its constructor, before App shows it, on StatusTextBlock, which sits in a
    /// StatusBarItem of the ShellStatusBar StatusBar, in the ShellStatusBarBorder Border, in a
    /// Grid docked at the bottom of the window's DockPanel. The element finds its window through
    /// the logical tree those containers keep, so built the same way before the window is shown,
    /// the dispatcher finds the window. It asks about the foreground window's thread, read at
    /// each ask: with no window at the front the answer is no, and once the window's handle is
    /// made and is the foreground, yes. A dispatcher that found no window there would hold
    /// nothing.</summary>
    [Fact]
    public void TheElementConstructorFindsTheWindowThroughMainWindowsStatusBarNesting() => RunSta(() =>
    {
        var status = new TextBlock { Text = "Vault status" };
        var item = new System.Windows.Controls.Primitives.StatusBarItem { Content = status };
        var bar = new System.Windows.Controls.Primitives.StatusBar();
        bar.Items.Add(item);
        var row = new Grid();
        row.Children.Add(new Border { Child = bar });
        var dock = new DockPanel();
        DockPanel.SetDock(row, Dock.Bottom);
        dock.Children.Add(row);
        var window = new Window
        {
            Content = dock,
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        IntPtr foreground = IntPtr.Zero;
        try
        {
            Assert.False(window.IsVisible, "premise: the dispatcher is built before the window is shown, as MainWindow builds its own");
            var dispatcher = new AccessibilityNotificationDispatcher(status) { ForegroundWindow = () => foreground };
            Func<bool>? atFront = dispatcher.WindowAtFront;
            Assert.NotNull(atFront);
            Assert.False(atFront());

            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
            Assert.False(window.IsActive, "premise: the window was never activated, so only the foreground check can say yes");
            foreground = handle;
            Assert.True(atFront());
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>OD-7, codex round 1: a screen reader started shortly AFTER
    /// Slate still hears the launch lines. Posted while no client listens at
    /// all, they are queued — not raised, not discarded — and when a client
    /// listens and the provider connects, exactly those lines drain once, in
    /// order, with their activity IDs (contract 38 D-1).</summary>
    [Fact]
    public void LinesPostedBeforeAnyClientListensAreQueuedForAReaderStartedLater()
    {
        var launch = new LaunchHarness { Listening = false };
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Dispatcher.Post(new RenderedAnnouncement("Could not open vault.", A11yPriority.High));
        launch.Tick!();
        Assert.Empty(launch.Raised);

        launch.Listening = true;
        launch.Connected = true;
        launch.Tick!();
        Assert.Equal(
            [
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Vault opened.", "slate-accessibility-announcement.1"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, "Scanning vault. 2 files to index.", "slate-accessibility-announcement.2"),
                new Notification(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, "Could not open vault.", "slate-accessibility-announcement"),
            ],
            launch.Raised);
        Assert.Null(launch.Tick);
        Assert.Equal(1, launch.PollsStarted);
    }

    /// <summary>OD-7: the phase ends only when a listening client and a
    /// connected status provider are both there (UIA's advise present, as the
    /// harness has it). Either one missing keeps the lines queued, and the
    /// post that completes the two drains them before its own line.</summary>
    [Fact]
    public void TheQueueWaitsForAListeningClientAndAConnectedProvider()
    {
        var launch = new LaunchHarness();
        launch.Post("Vault opened.");
        launch.Tick!();
        launch.Connected = true;
        launch.Listening = false;
        launch.Tick!();
        Assert.Empty(launch.Raised);

        launch.Listening = true;
        launch.Post("Scan complete. 2 files indexed.");
        Assert.Equal(["Vault opened.", "Scan complete. 2 files indexed."], launch.Raised.Select(line => line.Text));
        Assert.Null(launch.Tick);
    }

    /// <summary>OD-7: the queue keeps the last sixteen lines, the oldest
    /// dropped first, and the drain says how many it could not keep.</summary>
    [Fact]
    public void TheLaunchQueueKeepsOnlyTheLastSixteenLines()
    {
        var launch = new LaunchHarness();
        string[] lines = [.. Enumerable.Range(0, 20).Select(index => $"Line {index}.")];
        launch.Post(lines);
        Assert.Empty(launch.Raised);
        launch.Connected = true;
        launch.Tick!();
        Assert.Equal(lines.Skip(4), launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=16, droppedOldest=4, at=0ms, advise=present, drained=advise"], launch.Drains);
    }

    /// <summary>OD-7: no readiness within the launch window of the first frame
    /// expires the launch — its lines, posted by the first frame, reach their
    /// own deadline and are dropped unspoken, and the poll stops; expiry
    /// replays nothing. A later line waits for readiness like any other and is
    /// raised once when it comes; nothing dropped ever comes back.</summary>
    [Fact]
    public void AnUnadvisedLaunchExpiresAndDropsItsQueue()
    {
        var launch = new LaunchHarness();
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow - TimeSpan.FromMilliseconds(1);
        launch.Tick!();
        Assert.NotNull(launch.Tick);

        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        launch.Tick!();
        Assert.Null(launch.Tick);
        Assert.Empty(launch.Raised);
        Assert.Equal(["dropped=2, unready too long", "expired, never ready"], launch.Drains);

        launch.Post("Scan complete. 2 files indexed.");
        Assert.Empty(launch.Raised);
        launch.Connected = true;
        launch.Post("Right pane hidden.");
        Assert.Equal(["Scan complete. 2 files indexed.", "Right pane hidden."], launch.Raised.Select(line => line.Text));
        Assert.Equal(
            ["dropped=2, unready too long", "expired, never ready", "lines=1, droppedOldest=0, at=30000ms, advise=present, drained=advise"],
            launch.Drains);
        Assert.Equal(2, launch.PollsStarted);
    }

    /// <summary>OD-7: the drain writes one diagnostics line (under
    /// SLATE_UIA_DIAGNOSTICS=1 in production) with its time and what released
    /// it — the advise, or the hold running out without one — and a flip with
    /// nothing queued writes none; the expiry's and the drops' own lines are
    /// the expiry facts'.</summary>
    [Fact]
    public void TheLaunchTransitionIsLogged()
    {
        var launch = new LaunchHarness();
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Drains);
        launch.Now = TimeSpan.FromMilliseconds(1250);
        launch.Connected = true;
        launch.Post("Scan complete. 2 files indexed.");
        Assert.Equal(["lines=2, droppedOldest=0, at=1250ms, advise=present, drained=advise"], launch.Drains);
        launch.Post("Right pane hidden.");
        Assert.Equal(["lines=2, droppedOldest=0, at=1250ms, advise=present, drained=advise"], launch.Drains);

        var held = new LaunchHarness { Advised = false };
        held.Post("Vault opened.");
        held.Connected = true;
        held.Tick!();
        Assert.Empty(held.Drains);
        held.Now = AccessibilityNotificationDispatcher.AdviseHold;
        held.Tick!();
        Assert.Equal(["lines=1, droppedOldest=0, at=3000ms, advise=absent, drained=timeout"], held.Drains);

        var quiet = new LaunchHarness { Connected = true };
        quiet.Post("Vault opened.");
        Assert.Empty(quiet.Drains);
    }

    /// <summary>
    /// #1326: the launch settles once and says how. Lines queued before
    /// readiness and replayed whole settle it as <c>drained</c>, with the lines
    /// replayed — on UIA's advise, or when the hold runs out without one —
    /// written after the drain's own line, so the replayed lines are raised by
    /// then; nothing later settles it again.
    /// </summary>
    [Fact]
    public void ALaunchWhoseQueuedLinesDrainSettlesOnceAsDrained()
    {
        var launch = new LaunchHarness();
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Settled);
        launch.Now = TimeSpan.FromMilliseconds(1250);
        launch.Connected = true;
        launch.Post("Scan complete. 2 files indexed.");
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=1250ms, advise=present"], launch.Settled);
        Assert.Equal([HostDiagnosticEvent.AnnouncementReplay, HostDiagnosticEvent.AnnouncementLaunchSettled], launch.LaunchEvents);
        launch.Post("Right pane hidden.");
        Assert.Single(launch.Settled);

        var held = new LaunchHarness { Advised = false };
        held.Post("Vault opened.");
        held.Connected = true;
        held.Tick!();
        Assert.Empty(held.Settled);
        held.Now = AccessibilityNotificationDispatcher.AdviseHold;
        held.Tick!();
        Assert.Equal(["outcome=drained, lines=1, lost=0, at=3000ms, advise=absent"], held.Settled);
    }

    /// <summary>
    /// #1326: a process ready at its first line queues nothing, drains nothing
    /// and logs no drain — the CI shell gate's path, where a journey's own
    /// listener is advised before the first launch line — and its launch
    /// settles there, once, as <c>ready-empty</c>: every line went straight
    /// out, the first one just after the settled line.
    /// </summary>
    [Fact]
    public void ALaunchReadyAtItsFirstLineSettlesOnceAsReadyEmpty()
    {
        var launch = new LaunchHarness { Connected = true };
        launch.Post("Vault opened.");
        Assert.Equal(["Vault opened."], launch.Raised.Select(line => line.Text));
        Assert.Empty(launch.Drains);
        Assert.Equal(["outcome=ready-empty, lines=0, lost=0, at=0ms, advise=present"], launch.Settled);

        launch.Now = TimeSpan.FromSeconds(5);
        launch.Post("Scanning vault. 2 files to index.");
        Assert.Equal(2, launch.Raised.Count);
        Assert.Single(launch.Settled);
    }

    /// <summary>
    /// #1326: a launch that loses a line before readiness settles as
    /// <c>dropped</c>, with what it replayed and what it lost — to the queue's
    /// bound (sixteen kept of twenty), or to a line's own deadline when
    /// readiness comes only as the launch window closes. A lost launch line is
    /// a defect a journey must not step past.
    /// </summary>
    [Fact]
    public void ALaunchThatLosesALineBeforeReadinessSettlesAsDropped()
    {
        var bounded = new LaunchHarness();
        bounded.Post([.. Enumerable.Range(0, 20).Select(index => $"Line {index}.")]);
        bounded.Connected = true;
        bounded.Tick!();
        Assert.Equal(16, bounded.Raised.Count);
        Assert.Equal(["outcome=dropped, lines=16, lost=4, at=0ms, advise=present"], bounded.Settled);

        var late = new LaunchHarness();
        late.Post("Vault opened.");
        late.Now = TimeSpan.FromSeconds(1);
        late.Post("Scanning vault. 2 files to index.");
        late.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        late.Connected = true;
        late.Tick!();
        Assert.Equal(["Scanning vault. 2 files to index."], late.Raised.Select(line => line.Text));
        Assert.Equal(["outcome=dropped, lines=1, lost=1, at=30000ms, advise=present"], late.Settled);
    }

    /// <summary>
    /// #1326: a launch never ready within its window settles as
    /// <c>expired</c> when the window closes — after the drop and expiry lines,
    /// with the launch lines lost — and readiness that comes later raises later
    /// lines without settling the launch again.
    /// </summary>
    [Fact]
    public void ALaunchNeverReadyInItsWindowSettlesOnceAsExpired()
    {
        var launch = new LaunchHarness();
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow - TimeSpan.FromMilliseconds(1);
        launch.Tick!();
        Assert.Empty(launch.Settled);

        launch.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        launch.Tick!();
        Assert.Equal(["outcome=expired, lines=0, lost=2, at=30000ms, advise=present"], launch.Settled);
        Assert.Equal(
            [HostDiagnosticEvent.AnnouncementReplay, HostDiagnosticEvent.AnnouncementReplay, HostDiagnosticEvent.AnnouncementLaunchSettled],
            launch.LaunchEvents);

        launch.Connected = true;
        launch.Post("Right pane hidden.");
        Assert.Equal(["Right pane hidden."], launch.Raised.Select(line => line.Text));
        Assert.Single(launch.Settled);
    }

    /// <summary>
    /// OD-7 at the replay boundary, hosted: the queue drains only through a
    /// connected status provider — production's own probe over a real shown
    /// window. Whatever the desktop does, every raise happens with the status
    /// peer's provider connected, and each line exactly once, in order; when
    /// the window's root was not connected at the posts (no client had asked
    /// it, and WPF's event map had no listener to connect it), nothing is
    /// raised until a request for the UIA root connects it.
    /// </summary>
    [Fact]
    public void TheLaunchQueueDrainsOnlyThroughAConnectedStatusProvider() => RunSta(() =>
    {
        var status = new TextBlock { Text = "Vault status" };
        var window = new Window
        {
            Content = status,
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        var raised = new List<(string Text, bool Connected)>();
        Action? tick = null;
        try
        {
            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
            window.Show();
            var dispatcher = new AccessibilityNotificationDispatcher(
                (kind, processing, text, activityId) =>
                    raised.Add((text, AccessibilityNotificationDispatcher.NotificationSource.Of(status) is not null)),
                () => true,
                new AccessibilityNotificationDispatcher.LaunchSeams(
                    () => true,
                    () => AccessibilityNotificationDispatcher.NotificationSource.Of(status) is not null,
                    poll =>
                    {
                        tick = poll;
                        return new StopPoll(() => tick = null);
                    },
                    _ => new StopPoll(() => { }),
                    () => TimeSpan.Zero,
                    (_, _) => { }));

            // Nothing pumps this thread from here to the ask, so no client and
            // no event-map listener can connect the root in between.
            bool connectedAtThePosts = AccessibilityNotificationDispatcher.NotificationSource.Of(status) is not null;
            dispatcher.Post(new RenderedAnnouncement("Vault opened.", A11yPriority.Medium));
            dispatcher.Post(new RenderedAnnouncement("Scanning vault. 2 files to index.", A11yPriority.Medium));
            if (!connectedAtThePosts)
            {
                Assert.Empty(raised);
                tick!();
                Assert.Empty(raised);
                NativeWindow.RequestUiaRoot(handle);
                tick!();
            }

            Assert.Equal(
                [("Vault opened.", true), ("Scanning vault. 2 files to index.", true)],
                raised);
            Assert.Null(tick);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>
    /// OD-7: ONE launch phase per window. A grid in the window posts through
    /// the window's dispatcher (inherited), so its line is queued by the same
    /// state machine as the window's own and drained with them — once, in
    /// order, one poll — never raised by a dispatcher of its own; a grid in a
    /// window the main one owns (the reading view's table) finds the same one.
    /// </summary>
    [Fact]
    public void AGridAnnouncementDuringTheLaunchPhaseJoinsTheWindowsOneQueue() => RunSta(() =>
    {
        var launch = new LaunchHarness();
        var grid = new Grids.AccessibleDataGrid();
        var window = new Window
        {
            Content = new StackPanel { Children = { grid } },
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        AccessibilityNotificationDispatcher.SetAnnouncer(window, launch.Dispatcher);
        try
        {
            window.Show();
            launch.Post("Vault opened.");
            grid.Announce(new A11yEvent.HostComposed("Sorted by Name, ascending.", A11yPriority.Medium));
            Assert.Empty(launch.Raised);
            Assert.Equal(1, launch.PollsStarted);

            launch.Connected = true;
            launch.Tick!();
            Assert.Equal(["Vault opened.", "Sorted by Name, ascending."], launch.Raised.Select(line => line.Text));

            var ownedGrid = new Grids.AccessibleDataGrid();
            var owned = new Window
            {
                Owner = window,
                Content = ownedGrid,
                Width = 300,
                Height = 200,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            owned.Show();
            ownedGrid.Announce(new A11yEvent.HostComposed("Row 2 of 3.", A11yPriority.Medium));
            Assert.Equal(
                ["Vault opened.", "Sorted by Name, ascending.", "Row 2 of 3."],
                launch.Raised.Select(line => line.Text));
            owned.Close();
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>
    /// Codex round 2, production wiring: every launch-phase check asks for the
    /// status provider — never short-circuited behind the client and advise
    /// probes — so the provider state under the launch condition is recorded
    /// at the FIRST unadvised check, before any drain. Production's own
    /// provider probe over a real shown window; the record matches the
    /// provider's state at that post, however the desktop left the window.
    /// </summary>
    [Fact]
    public void TheFirstUnadvisedCheckRecordsTheProviderStateBeforeTheDrain() => RunSta(() =>
    {
        var status = new TextBlock { Text = "Vault status" };
        var window = new Window
        {
            Content = status,
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        bool listening = false;
        Action? tick = null;
        var logged = new List<(HostDiagnosticEvent Event, string Line)>();
        try
        {
            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
            window.Show();
            var dispatcher = new AccessibilityNotificationDispatcher(
                (kind, processing, text, activityId) => { },
                () => listening,
                AccessibilityNotificationDispatcher.LaunchSeams.ForProduction(status) with
                {
                    Advised = () => listening,
                    StartPoll = poll =>
                    {
                        tick = poll;
                        return new StopPoll(() => tick = null);
                    },
                    StartWatch = _ => new StopPoll(() => { }),
                    Elapsed = () => TimeSpan.Zero,
                    Diagnose = (diagnosticEvent, line) => logged.Add((diagnosticEvent, line)),
                });

            bool connectedAtFirst = AccessibilityNotificationDispatcher.NotificationSource.Of(status) is not null;
            dispatcher.Post(new RenderedAnnouncement("Vault opened.", A11yPriority.Medium));
            Assert.Equal(
                (HostDiagnosticEvent.AnnouncementSource, connectedAtFirst ? "statusPeerProvider=connected" : "statusPeerProvider=null"),
                Assert.Single(logged));

            NativeWindow.RequestUiaRoot(handle);
            listening = true;
            tick!();
            Assert.Equal(HostDiagnosticEvent.AnnouncementSource, logged[0].Event);
            Assert.Equal(
                (HostDiagnosticEvent.AnnouncementReplay, "lines=1, droppedOldest=0, at=0ms, advise=present, drained=advise"),
                logged[^2]);
            Assert.Equal(
                (HostDiagnosticEvent.AnnouncementLaunchSettled, "outcome=drained, lines=1, lost=0, at=0ms, advise=present"),
                logged[^1]);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>
    /// Codex round 2: OD-7's launch window is measured from the FIRST FRAME,
    /// not from construction. Production's clock over a real window reads
    /// zero until the window has rendered — however long construction and
    /// start-up took — and starts then. The fact's own clock starts once the
    /// launch seams are built and before the start-up hold. After the first
    /// frame the launch clock is read between two readings of the fact's
    /// own, taken again until the two stand close together. A launch clock
    /// that counts from construction then reads no less than the fact's
    /// first reading, and one started at the first frame reads the hold
    /// less than its second, however the runner stalls.
    /// </summary>
    [Fact]
    public void TheLaunchWindowStartsAtTheFirstFrameNotAtConstruction() => RunSta(() =>
    {
        var status = new TextBlock { Text = "Vault status" };
        var window = new Window
        {
            Content = status,
            Width = 400,
            Height = 300,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        try
        {
            AccessibilityNotificationDispatcher.LaunchSeams launch = AccessibilityNotificationDispatcher.LaunchSeams.ForProduction(status);
            // Started after the launch seams are built: a launch clock that
            // counts from construction is then never behind this one, so a
            // pause between the two lines cannot make it look right.
            var sinceBuilt = Stopwatch.StartNew();
            TimeSpan startUp = TimeSpan.FromMilliseconds(250);
            Thread.Sleep(startUp);
            Assert.Equal(TimeSpan.Zero, launch.Elapsed());

            bool rendered = false;
            window.ContentRendered += (_, _) => rendered = true;
            window.Show();
            Assert.True(PumpedDispatcher.PumpUntil(() => rendered), "the window never rendered its first frame");
            // The launch clock is read between two readings of the fact's
            // own, and the three are taken again while the two stand more
            // than a quarter of the hold apart. What the difference catches
            // is a launch clock that reads zero until the first frame and
            // then counts from construction: it passes the zero reading
            // above, and here it reads no less than the first of the two, so
            // its difference from the second is no wider than the bracket. A
            // clock started at the first frame reads at least the hold less.
            // A pause anywhere moves neither answer.
            TimeSpan before;
            TimeSpan sinceFirstFrame;
            TimeSpan after;
            var tries = Stopwatch.StartNew();
            do
            {
                before = sinceBuilt.Elapsed;
                sinceFirstFrame = launch.Elapsed();
                after = sinceBuilt.Elapsed;
                Assert.True(
                    after - before <= startUp / 4 || tries.Elapsed < TimeSpan.FromSeconds(10),
                    "the runner never gave the two readings a narrow bracket");
            }
            while (after - before > startUp / 4);
            Assert.True(
                after - sinceFirstFrame >= startUp / 2,
                $"the launch window counted construction: it read {sinceFirstFrame} when {after} had passed since its seams were built, "
                + $"{startUp} of it start-up");
            Assert.True(
                SpinWait.SpinUntil(() => launch.Elapsed() > sinceFirstFrame, TimeSpan.FromSeconds(10)),
                "the launch window never started counting");
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>The launch facts' dispatcher: a recording raise, and every
    /// launch input in the fact's hands — whether a client listens, whether
    /// WPF's map has been advised, whether the status provider is connected,
    /// the poll's tick, the clock and the log. A client listens and UIA has
    /// advised the process, and the provider is not yet connected, as at a
    /// launch's first frame, unless a fact says otherwise. No window holds
    /// the lines (#2021) unless a fact gives the harness one; a window given
    /// does not have focus until the fact says so, and the harness counts
    /// the dispatcher's asks.</summary>
    private sealed class LaunchHarness
    {
        internal LaunchHarness(bool withWindow = false)
        {
            Dispatcher = new AccessibilityNotificationDispatcher(
                (kind, processing, text, activityId) => Raised.Add(new Notification(kind, processing, text, activityId)),
                () => Listening,
                new AccessibilityNotificationDispatcher.LaunchSeams(
                    () => Advised,
                    () => Connected,
                    tick =>
                    {
                        PollsStarted++;
                        Tick = tick;
                        return new StopPoll(() => Tick = null);
                    },
                    tick =>
                    {
                        WatchesStarted++;
                        Watch = tick;
                        return new StopPoll(() => Watch = null);
                    },
                    () => Now,
                    (diagnosticEvent, line) => Logged.Add((diagnosticEvent, line))))
            {
                WindowAtFront = withWindow ? ReadFront : null,
            };
        }

        /// <summary>#2021: the window's answer to the dispatcher, counted.</summary>
        private bool ReadFront()
        {
            WindowReads++;
            return WindowFront;
        }

        internal AccessibilityNotificationDispatcher Dispatcher { get; }

        internal List<Notification> Raised { get; } = [];

        internal List<(HostDiagnosticEvent Event, string Line)> Logged { get; } = [];

        /// <summary>The drain and expiry lines, in order.</summary>
        internal string[] Drains => [.. Logged
            .Where(entry => entry.Event == HostDiagnosticEvent.AnnouncementReplay)
            .Select(entry => entry.Line)];

        /// <summary>The launch's settled lines (#1326), in order: one at
        /// most, once the phase has moved.</summary>
        internal string[] Settled => [.. Logged
            .Where(entry => entry.Event == HostDiagnosticEvent.AnnouncementLaunchSettled)
            .Select(entry => entry.Line)];

        /// <summary>The events logged, the provider's state lines left out:
        /// the order of the drain's, expiry's and settled lines.</summary>
        internal HostDiagnosticEvent[] LaunchEvents => [.. Logged
            .Select(entry => entry.Event)
            .Where(diagnosticEvent => diagnosticEvent != HostDiagnosticEvent.AnnouncementSource)];

        internal bool Listening { get; set; } = true;

        internal bool Advised { get; set; } = true;

        internal bool Connected { get; set; }

        /// <summary>#2021: whether the window given to the harness is the system's
        /// foreground window now. It is not, unless a fact says so.</summary>
        internal bool WindowFront { get; set; }

        /// <summary>#2021: how many times the dispatcher has asked whether the
        /// window is at the front.</summary>
        internal int WindowReads { get; private set; }

        internal TimeSpan Now { get; set; }

        internal Action? Tick { get; private set; }

        internal int PollsStarted { get; private set; }

        /// <summary>The epoch watch's tick while it runs, else null.</summary>
        internal Action? Watch { get; private set; }

        internal int WatchesStarted { get; private set; }

        /// <summary>#2021: runs the next check that comes, the poll's tick while it runs, else
        /// the epoch watch's.</summary>
        internal void NextCheck() => (Tick ?? Watch ?? throw new InvalidOperationException("no check is scheduled"))();

        internal void Post(params string[] lines)
        {
            foreach (string line in lines)
            {
                Dispatcher.Post(new RenderedAnnouncement(line, A11yPriority.Medium));
            }
        }
    }

    private sealed class StopPoll(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }

    /// <summary>
    /// The timer-driven facts' dispatcher: production's own readiness poll —
    /// the DispatcherTimer <c>LaunchSeams.ForProduction</c> starts, which
    /// ticks only while this STA thread pumps — over inputs the fact holds:
    /// whether a client listens, whether UIA has advised the process and
    /// whether the provider is connected (flags another thread may flip, as
    /// UIA does), the clock and the log. All three hold unless the fact says
    /// otherwise.
    /// </summary>
    private sealed class TimerHarness
    {
        private volatile bool _listening = true;
        private volatile bool _advised = true;
        private volatile bool _connected = true;

        internal TimerHarness()
        {
            AccessibilityNotificationDispatcher.LaunchSeams production =
                AccessibilityNotificationDispatcher.LaunchSeams.ForProduction(new TextBlock());
            Dispatcher = new AccessibilityNotificationDispatcher(
                (kind, processing, text, activityId) => Raised.Add(text),
                () => _listening,
                production with
                {
                    Advised = () => _advised,
                    Connected = () => _connected,
                    StartPoll = tick =>
                    {
                        PollsStarted++;
                        IDisposable timer = production.StartPoll(() =>
                        {
                            Ticks++;
                            tick();
                        });
                        return new StopPoll(() =>
                        {
                            PollsStopped++;
                            timer.Dispose();
                        });
                    },
                    StartWatch = tick =>
                    {
                        WatchesStarted++;
                        IDisposable timer = production.StartWatch(() =>
                        {
                            WatchTicks++;
                            tick();
                        });
                        return new StopPoll(() =>
                        {
                            WatchesStopped++;
                            timer.Dispose();
                        });
                    },
                    Elapsed = () => Now,
                    Diagnose = (diagnosticEvent, line) =>
                    {
                        if (diagnosticEvent == HostDiagnosticEvent.AnnouncementReplay)
                        {
                            Drains.Add(line);
                        }
                    },
                });
        }

        internal AccessibilityNotificationDispatcher Dispatcher { get; }

        internal List<string> Raised { get; } = [];

        /// <summary>The drain, expiry and drop lines, in order.</summary>
        internal List<string> Drains { get; } = [];

        internal bool Listening
        {
            get => _listening;
            set => _listening = value;
        }

        internal bool Advised
        {
            get => _advised;
            set => _advised = value;
        }

        internal bool Connected
        {
            get => _connected;
            set => _connected = value;
        }

        internal TimeSpan Now { get; set; }

        internal int Ticks { get; private set; }

        internal int PollsStarted { get; private set; }

        internal int PollsStopped { get; private set; }

        internal int WatchTicks { get; private set; }

        internal int WatchesStarted { get; private set; }

        internal int WatchesStopped { get; private set; }

        /// <summary>Flips an input from a thread-pool thread a little later,
        /// with no post: only the poll can notice.</summary>
        internal static Task Later(Action flip) => Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300));
            flip();
        });

        /// <summary>Runs this thread's dispatcher — the only way the poll's
        /// DispatcherTimer ticks — until the condition holds or ten seconds
        /// pass (a full suite can starve the thread pool the flips run on);
        /// the return value is the condition's final answer.</summary>
        internal static bool PumpUntil(Func<bool> condition) => Pump(condition, TimeSpan.FromSeconds(10));

        /// <summary>Runs this thread's dispatcher for the whole duration.</summary>
        internal static void PumpFor(TimeSpan duration) => _ = Pump(() => false, duration);

        /// <summary>Pumps until the epoch watch has ticked once more. A
        /// drain stops the poll, and with the pair held and the queue empty
        /// its own check starts the watch, whose tick is the next check: the
        /// one that would raise a late line. The fact's Raised and Drains
        /// asserts after this read what that check left. A watch that never
        /// ticks fails here at the bound.</summary>
        internal void PumpUntilTheNextCheck()
        {
            int watchTicks = WatchTicks;
            Assert.True(PumpUntil(() => WatchTicks > watchTicks), "no check followed the drain");
        }

        internal void Post(params string[] lines)
        {
            foreach (string line in lines)
            {
                Dispatcher.Post(new RenderedAnnouncement(line, A11yPriority.Medium));
            }
        }

        /// <summary>Pumps until the poll has ticked <paramref name="count"/>
        /// more times.</summary>
        internal void PumpTicks(int count)
        {
            int target = Ticks + count;
            Assert.True(PumpUntil(() => Ticks >= target), $"the poll ticked {count - (target - Ticks)} of {count} times");
        }

        private static bool Pump(Func<bool> condition, TimeSpan budget)
        {
            var frame = new DispatcherFrame();
            var clock = Stopwatch.StartNew();
            var check = new DispatcherTimer(DispatcherPriority.Background, System.Windows.Threading.Dispatcher.CurrentDispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(5),
            };
            check.Tick += (_, _) =>
            {
                if (condition() || clock.Elapsed >= budget)
                {
                    check.Stop();
                    frame.Continue = false;
                }
            };
            check.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            return condition();
        }
    }

    /// <summary>Seams for the facts about the raise itself: the process is
    /// advised and the provider connected, so the first post ends the launch
    /// phase with nothing queued, and no poll ever starts. Paired and idle, a
    /// ready process does start its epoch watch; nothing ticks it here.</summary>
    private static AccessibilityNotificationDispatcher.LaunchSeams AlwaysReady() => new(
        () => true,
        () => true,
        _ => throw new InvalidOperationException("A ready process starts no launch poll."),
        _ => new StopPoll(() => { }),
        () => TimeSpan.Zero,
        (diagnosticEvent, line) =>
        {
            if (diagnosticEvent == HostDiagnosticEvent.AnnouncementReplay)
            {
                throw new InvalidOperationException($"A ready process logs no drain: {line}");
            }
        });

    private static AccessibilityNotificationDispatcher Recording(List<Notification> raised) =>
        new((kind, processing, text, activityId) =>
            raised.Add(new Notification(kind, processing, text, activityId)),
            () => true,
            AlwaysReady());

    private sealed record Notification(AutomationNotificationKind Kind,
        AutomationNotificationProcessing Processing, string Text, string ActivityId);
}
