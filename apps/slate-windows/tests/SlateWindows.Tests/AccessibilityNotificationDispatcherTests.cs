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

    /// <summary>#2021, the rule itself: once the window has come to the front, its term holds a
    /// wait after the first time it did, and not a millisecond sooner.</summary>
    [Fact]
    public void TheWindowsTermHoldsAWaitAfterTheWindowFirstComesToTheFront()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan front = TimeSpan.FromSeconds(2);
        Assert.False(AccessibilityNotificationDispatcher.WindowTermHolds(front, front + wait - TimeSpan.FromMilliseconds(1)));
        Assert.True(AccessibilityNotificationDispatcher.WindowTermHolds(front, front + wait));
    }

    /// <summary>#2021, the rule itself: a window that has not come to the front never holds its
    /// term, at the first frame, a wait in, or at the launch's limit. Only the limit lets its
    /// lines out, as the dispatcher facts below show.</summary>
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

    /// <summary>#2021, the owner's rule through the dispatcher: at launch a line waits until a
    /// wait after the window first comes to the front, as well as for readiness, since a screen
    /// reader drops a line raised before the focus event that follows the foreground change. A
    /// client listens, UIA has advised the process and the provider is connected, so only the
    /// window holds the lines. It comes to the front 400 ms in: the tick a wait after the first
    /// frame releases nothing, since the wait counts from the front, and the poll's tick a wait
    /// after the front drains the lines once, in order, and settles the launch. The window is
    /// never asked again.</summary>
    [Fact]
    public void ALaunchLineWaitsAWaitAfterTheWindowFirstComesToTheFront()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan frontAt = TimeSpan.FromMilliseconds(400);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only the window holds the lines");
        Assert.False(launch.WindowFront, "premise: the window is not at the front at the first frame");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Raised);
        Assert.Equal(1, launch.PollsStarted);

        launch.Now = frontAt;
        launch.WindowFront = true;
        launch.Tick!();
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

    /// <summary>#2021: a launch whose window never comes to the front (a modal dialog is in front
    /// of it through the launch, or another program keeps the foreground, as in #2021's refused
    /// launches) holds its first lines to the launch's limit, where they are raised. A client
    /// listens, UIA has advised the process and the provider is connected from the first frame,
    /// so only the window holds the lines: the ticks a wait in and a millisecond before the limit
    /// raise nothing, and the tick at the limit raises them once, in order, through the one
    /// drain, and settles the launch drained with nothing lost. The launch is then Done: the
    /// window is never asked again, and a later line is raised at once.</summary>
    [Fact]
    public void ALaunchWhoseWindowNeverComesToTheFrontRaisesItsLinesAtTheLaunchsLimit()
    {
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only the window holds the lines");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Raised);

        launch.Now = AccessibilityNotificationDispatcher.WindowFrontWait;
        launch.Tick!();
        Assert.Empty(launch.Raised);
        launch.Now = limit - TimeSpan.FromMilliseconds(1);
        launch.Tick!();
        Assert.Empty(launch.Raised);
        Assert.Empty(launch.Settled);

        launch.Now = limit;
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=30000ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=30000ms, advise=present"], launch.Settled);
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
        launch.Tick!();
        Assert.Empty(launch.Raised);
        launch.Now = frontAt;
        launch.WindowFront = true;
        launch.Tick!();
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

    /// <summary>#2021: the front is stamped at the first launch check that sees it, whether or
    /// not the other terms hold yet. The window is at the front from the first frame and the
    /// provider connects five seconds in, so the window's wait has long passed: the lines go
    /// out at the check where the provider connects, and the window was asked once.</summary>
    [Fact]
    public void AWindowAtTheFrontBeforeTheRestOfReadinessReleasesTheLinesWhenTheRestHolds()
    {
        TimeSpan connectedAt = TimeSpan.FromSeconds(5);
        var launch = new LaunchHarness(withWindow: true) { WindowFront = true };
        Assert.False(launch.Connected, "premise: the provider is absent at the first frame");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Equal(1, launch.WindowReads);
        Assert.Empty(launch.Raised);

        launch.Now = connectedAt;
        launch.Connected = true;
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal([$"outcome=drained, lines=2, lost=0, at={(int)connectedAt.TotalMilliseconds}ms, advise=present"], launch.Settled);
        Assert.Equal(1, launch.WindowReads);
    }

    /// <summary>#2021: the window never holds a line past the launch. Held by the window: it
    /// never comes to the front and the provider connects a second before the launch's limit, so
    /// from then the window alone holds the lines; when the limit arrives the launch is Done and
    /// the lines posted at the first frame are raised at that check, not dropped at their own
    /// deadline. Held by the provider: the window is at the front from the first frame and the
    /// provider connects only at the limit, so the line posted at the first frame is dropped at
    /// its deadline, as before, and the later one is raised.</summary>
    [Fact]
    public void TheLaunchsLimitRaisesTheLinesOnlyTheWindowHolds()
    {
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        TimeSpan connectedAt = limit - TimeSpan.FromSeconds(1);
        var heldByTheWindow = new LaunchHarness(withWindow: true);
        Assert.True(heldByTheWindow.Listening && heldByTheWindow.Advised, "premise: a client listens and UIA has advised the process, so the provider, then the window, holds the lines");
        Assert.False(heldByTheWindow.Connected, "premise: the provider is absent at the first frame");
        heldByTheWindow.Post("Vault opened.", "Scanning vault. 2 files to index.");
        heldByTheWindow.Now = connectedAt;
        heldByTheWindow.Connected = true;
        heldByTheWindow.Tick!();
        Assert.Empty(heldByTheWindow.Raised);

        heldByTheWindow.Now = limit - TimeSpan.FromMilliseconds(1);
        heldByTheWindow.Tick!();
        Assert.Empty(heldByTheWindow.Raised);

        heldByTheWindow.Now = limit;
        heldByTheWindow.Tick!();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], heldByTheWindow.Raised.Select(line => line.Text));
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=30000ms, advise=present"], heldByTheWindow.Settled);
        Assert.DoesNotContain(heldByTheWindow.Drains, line => line.StartsWith("dropped=", StringComparison.Ordinal));
        Assert.Null(heldByTheWindow.Tick);

        var heldByTheProvider = new LaunchHarness(withWindow: true) { WindowFront = true };
        Assert.False(heldByTheProvider.Connected, "premise: the provider is absent at the first frame");
        heldByTheProvider.Post("Vault opened.");
        heldByTheProvider.Now = TimeSpan.FromSeconds(1);
        heldByTheProvider.Post("Scanning vault. 2 files to index.");
        heldByTheProvider.Now = limit;
        heldByTheProvider.Connected = true;
        heldByTheProvider.Tick!();
        Assert.Equal(["Scanning vault. 2 files to index."], heldByTheProvider.Raised.Select(line => line.Text));
        Assert.Equal(["outcome=dropped, lines=1, lost=1, at=30000ms, advise=present"], heldByTheProvider.Settled);
    }

    /// <summary>#2021: a window first at the front less than a wait before the launch's limit
    /// has its lines raised at the limit, not dropped at their deadline: only the window held
    /// them. Every other term holds from the first frame. The window comes to the front 29 s in;
    /// that check and the one a millisecond before the limit raise nothing, and the check at the
    /// limit raises the lines once, in order, through the one drain, and settles the launch
    /// drained with nothing lost. The rule waits no longer than the limit, so this window has
    /// one second of its wait, not the whole.</summary>
    [Fact]
    public void AWindowFirstAtTheFrontLessThanAWaitBeforeTheLimitHasItsLinesRaisedAtTheLimit()
    {
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        TimeSpan frontAt = TimeSpan.FromSeconds(29);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only the window holds the lines");
        Assert.True(limit - frontAt < AccessibilityNotificationDispatcher.WindowFrontWait, "premise: the window comes to the front less than a wait before the limit");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Raised);

        launch.Now = frontAt;
        launch.WindowFront = true;
        launch.Tick!();
        Assert.Empty(launch.Raised);
        launch.Now = limit - TimeSpan.FromMilliseconds(1);
        launch.Tick!();
        Assert.Empty(launch.Raised);
        Assert.Empty(launch.Settled);

        launch.Now = limit;
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=30000ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=30000ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: lines only the window held are raised at the first check after the
    /// launch's limit, however late that check comes, never dropped at their deadline. Every
    /// other term holds from the first frame. The window comes to the front 28.3 s in, so its
    /// wait ends at 29.8 s, before the limit; the check at 29.7 s raises nothing, and the next
    /// comes only at 30.05 s, past the deadline of the lines posted at the first frame. That
    /// check raises them once, in order, through the one drain, and settles the launch drained
    /// with nothing lost.</summary>
    [Fact]
    public void LinesOnlyTheWindowHeldAreRaisedByALateCheckPastTheLimit()
    {
        TimeSpan wait = AccessibilityNotificationDispatcher.WindowFrontWait;
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        TimeSpan frontAt = TimeSpan.FromMilliseconds(28300);
        TimeSpan lastCheckBefore = TimeSpan.FromMilliseconds(29700);
        TimeSpan lateCheck = TimeSpan.FromMilliseconds(30050);
        var launch = new LaunchHarness(withWindow: true) { Connected = true };
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so only the window holds the lines");
        Assert.True(
            lastCheckBefore < frontAt + wait && frontAt + wait < limit && limit < lateCheck,
            "premise: the window's wait ends after the last check before the limit and before the limit, and the next check comes after it");
        launch.Post("Vault opened.", "Scanning vault. 2 files to index.");
        Assert.Empty(launch.Raised);

        launch.Now = frontAt;
        launch.WindowFront = true;
        launch.Tick!();
        Assert.Empty(launch.Raised);
        launch.Now = lastCheckBefore;
        launch.Tick!();
        Assert.Empty(launch.Raised);
        Assert.Empty(launch.Settled);

        launch.Now = lateCheck;
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["lines=2, droppedOldest=0, at=30050ms, advise=present, drained=advise"], launch.Drains);
        Assert.Equal(["outcome=drained, lines=2, lost=0, at=30050ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: the window holds no line that another term held to its deadline. A
    /// client listens and UIA has advised the process; the window never comes to the front, and
    /// the provider first connects at the launch limit's own check. The provider held the lines
    /// until then, so that check drops the line posted at the first frame, as before, raises the
    /// one posted a second later, and settles the launch as dropped with one line lost. The
    /// launch asked the window while the lines waited.</summary>
    [Fact]
    public void ALineTheProviderHeldToTheLimitIsDroppedThoughTheWindowNeverCameToTheFront()
    {
        TimeSpan limit = AccessibilityNotificationDispatcher.LaunchWindow;
        var launch = new LaunchHarness(withWindow: true);
        Assert.True(launch.Listening && launch.Advised, "premise: a client listens and UIA has advised the process, so the provider holds the lines until it connects");
        Assert.False(launch.Connected, "premise: the provider is absent at the first frame");
        Assert.False(launch.WindowFront, "premise: the window is not at the front, and it never comes there");
        launch.Post("Vault opened.");
        launch.Now = TimeSpan.FromSeconds(1);
        launch.Post("Scanning vault. 2 files to index.");
        launch.Now = limit - TimeSpan.FromMilliseconds(1);
        launch.Tick!();
        Assert.Empty(launch.Raised);
        Assert.True(launch.WindowReads > 0, "the launch asked the window while the lines waited");

        launch.Now = limit;
        launch.Connected = true;
        launch.Tick!();
        Assert.Equal(["Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal(["outcome=dropped, lines=1, lost=1, at=30000ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021: only the launch waits for the window, and once the launch has settled
    /// the window is never asked again. Done: a window at the front from the first frame lets
    /// the lines out when the provider connects a wait later, and a window that then leaves the
    /// front holds no later line. Expired: a launch whose provider never connected expires as
    /// before; once the provider connects, its later line is raised with the window still away
    /// from the front.</summary>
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
        Assert.Equal(1, done.WindowReads);
        done.WindowFront = false;
        done.Post("Right pane hidden.");
        Assert.Equal(["Vault opened.", "Right pane hidden."], done.Raised.Select(line => line.Text));
        Assert.Equal(1, done.WindowReads);

        var expired = new LaunchHarness(withWindow: true);
        Assert.False(expired.Connected, "premise: the provider is absent at the first frame");
        expired.Post("Vault opened.");
        expired.Now = AccessibilityNotificationDispatcher.LaunchWindow;
        expired.Tick!();
        Assert.Empty(expired.Raised);
        Assert.Equal(["outcome=expired, lines=0, lost=1, at=30000ms, advise=present"], expired.Settled);
        int readsAtExpiry = expired.WindowReads;
        Assert.True(readsAtExpiry > 0, "the launch asked the window while it waited");

        expired.Connected = true;
        expired.Post("Scan complete. 2 files indexed.");
        Assert.Equal(["Scan complete. 2 files indexed."], expired.Raised.Select(line => line.Text));
        Assert.Equal(readsAtExpiry, expired.WindowReads);
    }

    /// <summary>#2021, the production wiring: the element constructor asks whether its source's
    /// own window is the system's foreground window. Over an element in no window there is
    /// nothing to wait for. Built before its window is shown, as MainWindow builds its own, it
    /// asks about that window once it is shown; shown and never activated, the window is not the
    /// foreground window, and the answer is no. The unit host cannot be relied on to make a
    /// window the foreground (Windows' foreground lock refuses a process without the last
    /// input), so the facts below give the foreground in GetForegroundWindow's place for the
    /// yes.</summary>
    [Fact]
    public void TheElementConstructorAsksWhetherItsWindowIsTheForegroundWindow() => RunSta(() =>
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
        Func<bool>? atFront = new AccessibilityNotificationDispatcher(status).WindowAtFront;
        try
        {
            window.Show();
            Assert.False(window.IsActive, "premise: the window is not active, so it is not the foreground window");
            Assert.NotNull(atFront);
            Assert.False(atFront());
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
        launch.Tick!();
        Assert.Empty(launch.Raised);
        launch.Now = frontAt + wait - TimeSpan.FromMilliseconds(1);
        launch.Tick!();
        Assert.Empty(launch.Raised);

        launch.Now = frontAt + wait;
        launch.Tick!();
        Assert.Equal(["Vault opened.", "Scanning vault. 2 files to index."], launch.Raised.Select(line => line.Text));
        Assert.Equal([$"outcome=drained, lines=2, lost=0, at={(int)(frontAt + wait).TotalMilliseconds}ms, advise=present"], launch.Settled);
    }

    /// <summary>#2021, the foreground check itself: a window whose own handle is the foreground
    /// window is at the front.</summary>
    [Fact]
    public void TheForegroundCheckSaysYesForTheWindowsOwnHandle()
    {
        var handle = new IntPtr(0x10010);
        Assert.True(AccessibilityNotificationDispatcher.IsTheForegroundWindow(handle, handle));
    }

    /// <summary>#2021, the foreground check itself: a window is not at the front while another
    /// window is the foreground window.</summary>
    [Fact]
    public void TheForegroundCheckSaysNoWhileAnotherWindowIsAtTheFront()
    {
        Assert.False(AccessibilityNotificationDispatcher.IsTheForegroundWindow(new IntPtr(0x10010), new IntPtr(0x20020)));
    }

    /// <summary>#2021, the foreground check itself: a window with no handle yet is not at the
    /// front, even while no window is and GetForegroundWindow answers zero too.</summary>
    [Fact]
    public void TheForegroundCheckSaysNoForAWindowWithNoHandle()
    {
        Assert.False(AccessibilityNotificationDispatcher.IsTheForegroundWindow(IntPtr.Zero, IntPtr.Zero));
    }

    /// <summary>#2021, the production wiring: the window's activation stamps its front only when
    /// the window is then the foreground window. In #2021's refused launches WPF's activation
    /// came while another program kept the foreground. An activation while another window is at
    /// the front stamps nothing; one while the window's own handle is at the front stamps it.
    /// The foreground is given in GetForegroundWindow's place. Each activation is the
    /// WM_ACTIVATE Windows sends (<see cref="WindowActivation"/>), so WPF raises the window's
    /// Activated itself; it raises it only when the window becomes active, so the window is
    /// deactivated before it is activated the second time.</summary>
    [Fact]
    public void TheWindowsActivationStampsTheFrontOnlyWhenTheWindowIsTheForegroundWindow() => RunSta(() =>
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
            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
            window.Show();
            // Any other handle: another program's window holds the foreground.
            IntPtr foreground = handle + 1;
            var dispatcher = new AccessibilityNotificationDispatcher(status) { ForegroundWindow = () => foreground };
            Assert.True(dispatcher.FrontStamp is null, "premise: no front is stamped before an activation");
            Assert.False(window.IsActive, "premise: the window is shown unactivated");

            WindowActivation.Activate(window);
            Assert.True(window.IsActive, "premise: the activation reached the window");
            Assert.Null(dispatcher.FrontStamp);

            foreground = handle;
            WindowActivation.Deactivate(window);
            WindowActivation.Activate(window);
            Assert.NotNull(dispatcher.FrontStamp);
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
    /// the dispatcher finds the window. It asks about that window's own handle, read at each ask:
    /// before the handle exists the answer is no, and once the handle is made and is the
    /// foreground, yes. A dispatcher that found no window there would hold nothing.</summary>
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
    /// is not at the front until the fact says so, and the harness counts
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
