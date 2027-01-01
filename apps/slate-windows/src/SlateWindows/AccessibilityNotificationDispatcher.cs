// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>One canonical A11yEvent-to-UIA notification funnel.</summary>
/// <remarks>
/// <para>
/// R-1 (#1244): the notification is raised through UI Automation itself,
/// never through <c>AutomationPeer.RaiseNotificationEvent</c>. WPF gates
/// that call on a process-static listener map that only
/// <c>ElementProxy.AdviseEventAdded</c> fills, and in the 2026-09-22 NVDA
/// run UIA never advised the main window for the already-running reader:
/// every announcement from launch died there until a menu's popup window
/// was advised (record F1). The guard here is UIA's own answer to "is
/// anyone listening", which that advise gap cannot hide; the source it is
/// raised on is <see cref="NotificationSource"/>'s.
/// </para>
/// <para>
/// OD-7 (2026-09-24), readiness: ONE predicate in every phase, to which the
/// launch alone adds Slate's focus (#2021, below): a listening
/// client, a connected status provider, and either the Notification advise
/// in WPF's map or <see cref="AdviseHold"/> of that client and provider
/// present together without it. A raise into a process UIA has not yet
/// advised is delivered only sometimes (7 of 7 in one measurement, 0 of 6 in
/// another), so once both are there the queue waits for the advise; a client
/// that never advises still hears the lines when the hold runs out. A line is raised
/// only when readiness holds; otherwise it is QUEUED, never raised, and a
/// queued line is raised only by the drain, so no line is raised twice. The
/// queue keeps the last <see cref="LaunchQueueCapacity"/> lines (the launch
/// lines, about five, keep a queue of their own: #2021, below). While it
/// holds any, a
/// <see cref="LaunchPollInterval"/> poll on the UI thread checks again — it
/// runs during the launch and after it alike (but not in the background while
/// the launch is unsettled or launch lines wait: #2021, below), watches for
/// the advise and the hold's end, and stops when the queue empties; while a
/// pair is held and nothing is queued an <see cref="EpochWatchInterval"/>
/// watch checks instead,
/// so whenever the pairing epoch is set some check samples the client and the
/// provider (<see cref="WatchWhilePaired"/>) — and the first ready check (a
/// tick or a post) drains the queue
/// once, in order, through the same raiser. Every queued line expires
/// <see cref="LaunchWindow"/> after its own post and is dropped unspoken,
/// never raised late, never a wholesale clear, so the poll always ends; a
/// launch line's thirty seconds count only the time Slate has focus
/// (#2021, below).
/// The launch phase is bookkeeping only and moves forward once: from
/// Unadvised to Done when readiness is first observed and the queue drained,
/// or to Expired when <see cref="LaunchWindow"/> passes after the first frame
/// first, counted in focused time where there is a window (#2021, below);
/// either move writes the launch's one settled line
/// (<see cref="LogLaunchSettled"/>). That expiry is only the launch lines,
/// posted by the first frame, reaching their own deadline; a line posted at
/// 29 s survives until 59 s.
/// Both are final, and neither raises without readiness: a client that
/// stops listening or a provider lost after Done queues the line again, the
/// poll restarts, and a client or provider that returns is held afresh — a
/// reader restarted while the peer stays connected, idle or not, waits for
/// its own advise when it was the only client listening and was absent for
/// longer than the running check's cadence (with another client listening
/// throughout, UIA's aggregate never goes absent: contract 40 AR-27).
/// Nothing is composed: every line is raised with core's rendered text and
/// processing, and a line that asks for every notification to be delivered
/// carries its own activity ID (see <see cref="LineActivityId"/>).
/// </para>
/// <para>
/// #2021, at launch only (the owner's calls of 2026-12-28 and 2026-12-31, recorded under
/// contract 40's R-1): Slate reads its launch lines only once it has focus, a window of its
/// process the system's foreground window (<see cref="WindowAtFront"/>), unbroken for
/// <see cref="WindowFrontWait"/>, with every other term met, since NVDA drops a line raised
/// before the focus event that follows the foreground change, and every notification from a
/// program that does not hold its focus (<see cref="WindowTermHolds"/>). A launch line is one
/// posted while the phase is Unadvised within <see cref="LaunchWindow"/> of the first frame.
/// The launch lines and the other lines wait in two queues, each keeping the last
/// <see cref="LaunchQueueCapacity"/>. A check where every other term holds and Slate has had
/// focus that long drains the launch lines and then the rest, and the launch is Done; until
/// then another line is raised as readiness allows, but waits behind the launch lines while
/// Slate has focus. The launch's thirty seconds, the phase's and each launch line's, count
/// only focused time (<see cref="FocusedTime"/>), and end only at a check where another term
/// is unmet. While the phase is Unadvised or launch lines wait, the poll runs only while Slate
/// has focus: with Slate in the background the epoch watch is the one check, once a second,
/// for launch lines and other lines alike, until a check or WM_ACTIVATEAPP finds Slate in
/// focus (<see cref="ActivateApp"/>). So R-1's body in contract 40 no longer describes this
/// code in four places: its one queue of 16, where there are two; its poll whenever lines are
/// queued, where no poll runs with Slate in the background while the phase is Unadvised or
/// launch lines wait; the launch phase's 30 s, which now counts focused time and ends only at
/// a check where another term is unmet; and each queued launch line's 30 s, which counts
/// focused time and does not run out while only focus holds it. The rule also refines the
/// 2026-12-28 addendum's "until 1.5 s after its window first comes to the front": any window
/// of Slate's process counts, the 1.5 s must be unbroken, and a break starts them again. With
/// no window to wait for, focused time is the launch clock and the poll runs whenever lines
/// are queued; once the launch has settled and no launch line waits, everything runs as R-1
/// describes. An expired launch's settled line, written at expiry, counts only the launch
/// lines lost before expiry: a launch line dropped or raised after it is not in that line.
/// </para>
/// </remarks>
internal sealed class AccessibilityNotificationDispatcher
{
    /// <summary>
    /// OD-7: the window's ONE dispatcher, inherited by everything inside it.
    /// MainWindow sets it on itself; an element that announces on its own
    /// behalf (<see cref="Grids.AccessibleDataGrid"/>'s default seam) finds
    /// it with <see cref="For"/>, so a window has one launch phase, one
    /// queue and one provider — the status element's — however many
    /// surfaces post into it.
    /// </summary>
    internal static readonly DependencyProperty AnnouncerProperty = DependencyProperty.RegisterAttached(
        "Announcer",
        typeof(AccessibilityNotificationDispatcher),
        typeof(AccessibilityNotificationDispatcher),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>OD-7: how many lines the queue keeps while not ready; the
    /// oldest drops first.</summary>
    internal const int LaunchQueueCapacity = 16;

    /// <summary>OD-7: how long a queued line waits for readiness after its
    /// own post before it is dropped — and so how long after the first frame
    /// the launch phase lasts, its lines being posted by then.</summary>
    internal static readonly TimeSpan LaunchWindow = TimeSpan.FromSeconds(30);

    /// <summary>OD-7, the hybrid: how long a listening client and a connected
    /// status provider, present together, wait for UIA's advise before the
    /// queue drains without it (a client that never advises the process).
    /// Measured on the same clock as the launch window, so a pair present
    /// before the first frame waits at least this long after it.</summary>
    internal static readonly TimeSpan AdviseHold = TimeSpan.FromSeconds(3);

    /// <summary>
    /// #2021: how long Slate holds its launch lines after it gains focus, unbroken, before they
    /// are read (<see cref="WindowTermHolds"/>); a spell broken sooner starts the wait again.
    /// 1500 ms: in #2021's three launches that took the foreground, NVDA's focus event came 646
    /// to 753 ms after it, and every launch line raised before that event went unspoken; the
    /// wait leaves about twice the longest gap. Measured on the launch clock, as
    /// <see cref="LaunchWindow"/> and <see cref="AdviseHold"/> are.
    /// </summary>
    internal static readonly TimeSpan WindowFrontWait = TimeSpan.FromMilliseconds(1500);

    /// <summary>The shared activity ID: a line whose processing supersedes
    /// (MostRecent, ImportantMostRecent) is raised with it, and every other
    /// line with it and its own sequence number (see
    /// <see cref="LineActivityId"/>).</summary>
    private const string ActivityId = "slate-accessibility-announcement";

    private static readonly TimeSpan LaunchPollInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Codex PR 1 round 5: how often the epoch watch checks while a
    /// pair is held and nothing is queued — so a sole reader that quits and
    /// restarts while the app is idle is seen absent and its successor gets
    /// a fresh hold. A reader restart (a new process registering) takes
    /// longer than this; while lines wait the poll samples four times as
    /// often.</summary>
    internal static readonly TimeSpan EpochWatchInterval = TimeSpan.FromSeconds(1);

    // The listener state last written to the diagnostics log, packed as
    // two bits (a client listens; WPF's map knows of it), -1 before the
    // first. Process-wide like both facts it reports, so the window's
    // dispatcher and a grid's write one line per change between them.
    private static int s_loggedListenerState = -1;

    private readonly Action<AutomationNotificationKind, AutomationNotificationProcessing, string, string> _raise;
    private readonly Func<bool> _clientsAreListening;
    private readonly LaunchSeams _launch;

    // OD-7: the launch phase (Unadvised, then Done or Expired, both final)
    // and the bounded queue, oldest first, that holds every line posted
    // while not ready but the launch lines, which wait in their own (#2021).
    private LaunchPhase _phase = LaunchPhase.Unadvised;
    private readonly Queue<QueuedLine> _queue = new();

    // #2021: the launch lines, posted while the phase is Unadvised within LaunchWindow of the
    // first frame, which wait for focus (see the remarks).
    private readonly Queue<QueuedLine> _launchQueue = new();
    private int _droppedOldest;

    // #2021: the launch lines lost to their own queue's bound, counted apart from the other
    // lines' (_droppedOldest), so a drain of the other lines alone neither reports nor clears
    // them.
    private int _launchDroppedOldest;
    private IDisposable? _poll;

    // #1326: launch lines lost unspoken while the phase is Unadvised — to the
    // queue's bound or to their own deadline — which the settled line reports.
    private int _launchLinesLost;

    // Codex PR 1 round 5: the epoch watch — a check every EpochWatchInterval
    // while a pair is held (_pairedSince set) and nothing is queued, so that
    // whenever the epoch is set some periodic check runs (the poll or this)
    // and a sole reader's absence resets it even when the app is idle.
    private IDisposable? _watch;

    // The status provider's state last recorded by a check: 1 or 0, -1
    // before the first.
    private int _recordedProviderState = -1;

    // When the checks first saw a listening client and a connected status
    // provider together, on the launch clock; null while either is absent. A
    // client or provider that goes and returns starts a fresh hold (codex PR
    // 1 round 3: a reader restarted while the peer stays connected waits for
    // its own advise, not the old reader's elapsed hold). Both inputs are
    // aggregates, so a reader restarted while ANOTHER client keeps listening
    // is not held afresh (contract 40 AR-27).
    private TimeSpan? _pairedSince;

    // #2021: when the open focus spell began on the launch clock, null while Slate has no
    // focus; and the focused time of the spells already closed. A check or a WM_ACTIVATEAPP
    // that finds Slate's window at the front opens a spell; a check that finds focus gone, or a
    // WM_ACTIVATEAPP that takes activation to another process, closes it.
    private TimeSpan? _focusSince;
    private TimeSpan _focusedBefore;

    // The last per-line activity ID number handed out (see LineActivityId);
    // monotonic for this dispatcher, so no two such lines share an ID.
    private long _lineSequence;

    public AccessibilityNotificationDispatcher(FrameworkElement source)
        : this(
            (kind, processing, text, activityId) =>
            {
                IRawElementProviderSimple? provider = NotificationSource.Of(source);
                if (provider is not null)
                {
                    AutomationInteropProvider.RaiseAutomationEvent(
                        AutomationElementIdentifiers.NotificationEvent,
                        provider,
                        new NotificationEventArgs(kind, processing, text, activityId));
                }
            },
            () => AutomationInteropProvider.ClientsAreListening,
            LaunchSeams.ForProduction(source))
    {
        ArgumentNullException.ThrowIfNull(source);
        if (Window.GetWindow(source) is { } window)
        {
            uint slate = (uint)Environment.ProcessId;
            WindowAtFront = () =>
            {
                IntPtr foreground = ForegroundWindow();
                return IsSlatesWindow(foreground, ProcessOwningWindow(foreground), slate);
            };
            if (new System.Windows.Interop.WindowInteropHelper(window).Handle != IntPtr.Zero)
            {
                HookActivateApp(window);
            }
            else
            {
                window.SourceInitialized += (_, _) => HookActivateApp(window);
            }
        }
    }

    // The native raise is a static UIA call, so nothing can override it.
    // Recording this required boundary tests the actual native arguments;
    // production always supplies NotificationSource's provider. The
    // listener probe and the launch seams are injected beside it, so the
    // readiness predicate and the launch phase are facts
    // (ProductionRaiseWaitsWhileNoClientListens,
    // AProviderThatConnectsFirstHoldsTheQueueUntilTheAdvise,
    // AProviderThatIsNeverAdvisedDrainsThreeSecondsAfterItConnects,
    // AfterDoneALineWaitsWhileReadinessRegressesAndOneTickDeliversIt,
    // AfterExpiryALineWaitsForTheProviderInsteadOfBeingLost) rather than
    // comments.
    internal AccessibilityNotificationDispatcher(
        Action<AutomationNotificationKind, AutomationNotificationProcessing, string, string> raise,
        Func<bool> clientsAreListening,
        LaunchSeams launch)
    {
        ArgumentNullException.ThrowIfNull(raise);
        ArgumentNullException.ThrowIfNull(clientsAreListening);
        ArgumentNullException.ThrowIfNull(launch);
        _raise = raise;
        _clientsAreListening = clientsAreListening;
        _launch = launch;
    }

    internal static void SetAnnouncer(DependencyObject element, AccessibilityNotificationDispatcher? announcer) =>
        element.SetValue(AnnouncerProperty, announcer);

    internal static AccessibilityNotificationDispatcher? GetAnnouncer(DependencyObject element) =>
        (AccessibilityNotificationDispatcher?)element.GetValue(AnnouncerProperty);

    /// <summary>
    /// OD-7: the dispatcher an element posts through — its window's, inherited,
    /// or for an element in a window of its own (the reading view's table
    /// grid) the nearest owner window's. Null outside any window that has one
    /// (a hosted test, the conformance tool): nothing is announced there.
    /// </summary>
    internal static AccessibilityNotificationDispatcher? For(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (GetAnnouncer(element) is { } announcer)
        {
            return announcer;
        }

        for (Window? window = Window.GetWindow(element); window is not null; window = window.Owner)
        {
            if (GetAnnouncer(window) is { } owned)
            {
                return owned;
            }
        }

        return null;
    }

    public void Post(A11yEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        Post(SlateUniffiMethods.A11yRender(@event));
    }

    /// <summary>WB-9 test seam: every rendered line the window posts, as it
    /// is posted — the hosted open facts read the launch lines here.</summary>
    internal Action<RenderedAnnouncement>? PostedForTests { get; set; }

    /// <summary>#2021: whether Slate has focus now, one of its process's windows the system's
    /// foreground window, or null when there is no window to wait for. Each check asks it while
    /// the phase is Unadvised or launch lines wait. The element constructor sets it when its
    /// source is in a window, and hooks that window's WM_ACTIVATEAPP; for the other constructor
    /// it is null unless a fact sets it.</summary>
    internal Func<bool>? WindowAtFront { get; init; }

    /// <summary>#2021: the system's foreground window now, for the focus check
    /// (<see cref="IsSlatesWindow"/>): GetForegroundWindow, or a fact's own answer in its
    /// place.</summary>
    internal Func<IntPtr> ForegroundWindow { get; init; } = GetForegroundWindow;

    /// <summary>#2021 test seam: when the open focus spell began on the launch clock, null while
    /// Slate has no focus.</summary>
    internal TimeSpan? FocusSince => _focusSince;

    /// <summary>#2021: the process that owns a thread, for the WM_ACTIVATEAPP that says
    /// activation has gone to that thread's window: <see cref="ProcessOwningThread"/>, or a
    /// fact's own answer in its place.</summary>
    internal Func<uint, uint?> ProcessOfThread { get; init; } = ProcessOwningThread;

    /// <summary>#2021: whether <paramref name="window"/>, owned by
    /// <paramref name="windowProcess"/>, is one of Slate's, whose process is
    /// <paramref name="slateProcess"/>: the focus check, on the system's foreground window. Any
    /// window of Slate's process counts, a dialog's or another of its windows as well as the one
    /// this dispatcher speaks for, since NVDA reads a program's notifications by the process that
    /// holds its focus. A zero handle, no window at the front, is not Slate's, whatever process
    /// the lookup reports for it. WPF's own <see cref="Window.IsActive"/> is not enough: in
    /// #2021's refused launches Slate raised focus events from inside its window while another
    /// program kept the foreground, and NVDA ignored those events. Pure, so the facts read the
    /// check itself.</summary>
    internal static bool IsSlatesWindow(IntPtr window, uint windowProcess, uint slateProcess) =>
        window != IntPtr.Zero && windowProcess == slateProcess;

    /// <summary>#2021: the process that owns <paramref name="thread"/>, or null when it cannot
    /// be told: OpenThread refuses the thread, or the thread has gone. The thread's handle is
    /// closed whatever the answer.</summary>
    internal static uint? ProcessOwningThread(uint thread)
    {
        IntPtr handle = OpenThread(ThreadQueryLimitedInformation, false, thread);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            uint process = GetProcessIdOfThread(handle);
            return process == 0 ? null : process;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    /// <summary>#2021: the process that owns <paramref name="window"/>, zero for no
    /// window.</summary>
    private static uint ProcessOwningWindow(IntPtr window)
    {
        _ = GetWindowThreadProcessId(window, out uint process);
        return process;
    }

    // #2021: the access OpenThread asks for, all GetProcessIdOfThread needs.
    private const uint ThreadQueryLimitedInformation = 0x0800;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr OpenThread(
        uint access,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool inherit,
        uint thread);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetProcessIdOfThread(IntPtr thread);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// #2021, the focus term at launch, the owner's rule: with Slate in focus since
    /// <paramref name="frontSince"/>, the start of the open spell, the term holds once
    /// <see cref="WindowFrontWait"/> has passed since then, whatever the other terms did.
    /// Without focus (<paramref name="frontSince"/> null) it never holds, however long the
    /// launch has run. Pure, so the facts read the rule itself.
    /// </summary>
    internal static bool WindowTermHolds(TimeSpan? frontSince, TimeSpan now) =>
        frontSince is { } front && now - front >= WindowFrontWait;

    /// <summary>
    /// The rendered-pair primitive (W6-1 PR A, contract A5). A
    /// coalescer cannot hand back an event: the window's winner is
    /// decided AFTER the render and the loser is dropped without ever
    /// being spoken, so its queue holds rendered lines — the same seam
    /// shape mac's <c>CanvasAnnouncer</c> takes. Text and priority both
    /// stay core's either way.
    /// </summary>
    public void Post(RenderedAnnouncement rendered)
    {
        ArgumentNullException.ThrowIfNull(rendered);
        PostedForTests?.Invoke(rendered);
        AutomationNotificationProcessing processing = rendered.Priority switch
        {
            A11yPriority.High => AutomationNotificationProcessing.ImportantMostRecent,
            A11yPriority.Medium => AutomationNotificationProcessing.All,
            // D-1's exhaustiveness lives in the tests, which fail the build
            // when a third priority appears. At runtime an unknown value is
            // still an announcement: it degrades to the polite queue rather
            // than throwing out of a command handler on the UI thread.
            _ => AutomationNotificationProcessing.All,
        };
        Check(new QueuedLine(AutomationNotificationKind.Other, processing, rendered.Text, ActivityId));
    }

    /// <summary>
    /// One check (every post, every tick of the poll and of the epoch watch):
    /// the ONE readiness
    /// predicate, the same in every phase but for the focus term, which
    /// the launch lines alone add (below): R-1's listening client (UIA's own
    /// answer), a connected status provider, and the Notification advise in
    /// WPF's map or the pair's <see cref="AdviseHold"/> run out, each
    /// asked every time and never short-circuited (codex round 2). Ready, the
    /// queue drains once, in order, and then the posted line is raised.
    /// Unready, the posted line is queued and nothing is raised. Lines past
    /// their own deadline go first, so none is raised late. The phase is
    /// bookkeeping only, never a path that raises without readiness (codex
    /// round 19); the check that moves it writes the launch's settled line,
    /// after the drain's own (#1326). #2021: while the phase is Unadvised or
    /// launch lines wait, each check asks for focus itself
    /// (<see cref="AskFocus"/>). The launch lines are raised, and the phase
    /// moves to Done, only at a check where every other term holds and Slate
    /// has had focus for <see cref="WindowFrontWait"/>, unbroken; the rest
    /// are raised when every other term holds, unless Slate has focus and
    /// launch lines wait, when they wait behind those. A launch line's
    /// deadline counts only focused time, and it is dropped, and the launch
    /// expired, only at a check where the other terms do not hold. While the
    /// phase is Unadvised or launch lines wait, no poll runs with Slate in the
    /// background (<see cref="PollWhileLinesWait"/>).
    /// </summary>
    private void Check(QueuedLine? posted)
    {
        bool clientsListening = _clientsAreListening();
        bool advised = _launch.Advised();
        LogListenerState(clientsListening, advised);
        bool connected = _launch.Connected();
        if (NotificationSource.SourceChange(ref _recordedProviderState, connected) is { } provider)
        {
            _launch.Diagnose(HostDiagnosticEvent.AnnouncementSource, provider);
        }

        TimeSpan now = _launch.Elapsed();
        _pairedSince = clientsListening && connected ? _pairedSince ?? now : null;
        bool heldLongEnough = _pairedSince is { } since && now - since >= AdviseHold;
        bool othersHold = clientsListening && connected && (advised || heldLongEnough);

        // #2021: focus, asked while the launch has not settled or launch lines wait; null with no
        // window to wait for, or when neither holds. The launch lines speak only once every other
        // term holds and Slate has had focus for the whole wait, unbroken.
        bool? focused = _phase == LaunchPhase.Unadvised || _launchQueue.Count > 0 ? AskFocus(now) : null;
        bool launchReady = othersHold && (focused is null || WindowTermHolds(_focusSince, now));

        // #2021: with a window to wait for, no launch line is dropped while only focus holds it.
        DropExpiredLines(now, keepLaunchLines: othersHold && focused is not null);
        bool launchSettles = false;
        if (_phase == LaunchPhase.Unadvised)
        {
            if (launchReady)
            {
                _phase = LaunchPhase.Done;
                launchSettles = true;
            }
            else if (!othersHold && FocusedTime(now) >= LaunchWindow)
            {
                _phase = LaunchPhase.Expired;
                _launch.Diagnose(HostDiagnosticEvent.AnnouncementReplay, "expired, never ready");
                LogLaunchSettled("expired", 0, now, advised);
            }
        }

        bool launchLine = _phase == LaunchPhase.Unadvised && now < LaunchWindow;
        if (launchReady)
        {
            int replayed = _launchQueue.Count + _queue.Count;
            Drain(advised, launchLinesToo: true);
            if (launchSettles)
            {
                LogLaunchSettled(
                    _launchLinesLost > 0 ? "dropped" : replayed > 0 ? "drained" : "ready-empty",
                    replayed,
                    now,
                    advised);
            }

            if (posted is { } line)
            {
                Raise(line);
            }
        }
        else if (othersHold && !(focused == true && _launchQueue.Count > 0))
        {
            // #2021: Slate has no focus, or no launch line waits for it: every other line goes
            // now, and the launch lines wait on.
            if (_queue.Count > 0)
            {
                Drain(advised, launchLinesToo: false);
            }

            if (posted is { } line)
            {
                if (launchLine)
                {
                    EnqueueLaunchLine(line with { PostedAt = now, FocusedAtPost = FocusedTime(now) });
                }
                else
                {
                    Raise(line);
                }
            }
        }
        else if (posted is { } unready)
        {
            if (launchLine)
            {
                EnqueueLaunchLine(unready with { PostedAt = now, FocusedAtPost = FocusedTime(now) });
            }
            else
            {
                Enqueue(unready with { PostedAt = now });
            }
        }

        // #2021: focus, as this check found it, while the launch is unsettled or launch lines
        // wait; once neither holds, the poll runs as it always has.
        PollWhileLinesWait(_phase == LaunchPhase.Unadvised || _launchQueue.Count > 0 ? focused : null);
        WatchWhilePaired();
    }

    /// <summary>
    /// #2021: asks whether Slate has focus now, opening a spell at an answer yes when none is
    /// open and closing the open one at an answer no (<see cref="CloseSpell"/>), and returns the
    /// answer, or null with no window to wait for. The raising check asks for itself, so a
    /// spell that a missed WM_ACTIVATEAPP left open never raises a line: the check finds focus
    /// gone, closes it, and waits. The launch clock is monotonic (a <see cref="Stopwatch"/> from
    /// the first frame, zero before it), so a change to the system clock neither holds the lines
    /// longer nor releases them early, and a spell that opened before the first frame counts
    /// from it.
    /// </summary>
    private bool? AskFocus(TimeSpan now)
    {
        if (WindowAtFront is not { } atFront)
        {
            return null;
        }

        if (atFront())
        {
            _focusSince ??= now;
            return true;
        }

        CloseSpell(now);
        return false;
    }

    /// <summary>#2021: closes the open focus spell, if any, adding its length to the focused
    /// time.</summary>
    private void CloseSpell(TimeSpan now)
    {
        if (_focusSince is { } since)
        {
            _focusedBefore += now - since;
            _focusSince = null;
        }
    }

    /// <summary>#2021: the time Slate has had focus since the first frame, the closed spells and
    /// the open one, on which the launch's thirty seconds and each launch line's are counted.
    /// With no window to wait for it is the launch clock itself, so the launch runs as it did
    /// before.</summary>
    private TimeSpan FocusedTime(TimeSpan now) =>
        WindowAtFront is null ? now : _focusedBefore + (_focusSince is { } since ? now - since : TimeSpan.Zero);

    /// <summary>#2021: WM_ACTIVATEAPP, which Windows sends to every top-level window of a thread
    /// when activation moves to one of that thread's windows from another thread's, or away to
    /// another thread's. wParam is nonzero when the thread's windows gain activation, and lParam
    /// names the other thread.</summary>
    private const int WmActivateApp = 0x001C;

    /// <summary>#2021: hooks <paramref name="window"/>'s WM_ACTIVATEAPP, once it has a
    /// handle.</summary>
    internal void HookActivateApp(Window window)
    {
        if (System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(window).Handle) is { } source)
        {
            source.AddHook(ActivateAppHook);
        }
    }

    /// <summary>#2021: hands WM_ACTIVATEAPP to <see cref="ActivateApp"/>, and leaves every
    /// message unhandled.</summary>
    private IntPtr ActivateAppHook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmActivateApp)
        {
            ActivateApp(wParam != IntPtr.Zero, unchecked((uint)lParam.ToInt64()));
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// #2021: a WM_ACTIVATEAPP while the phase is Unadvised or launch lines wait.
    /// <paramref name="otherThread"/> is the thread activation came from or leaves for; a thread
    /// whose process cannot be told counts as another process's. Activation coming to Slate's
    /// windows opens a spell when a window of Slate's is then at the front: in #2021's refused
    /// launches activation came while another program kept the foreground. Coming from another
    /// process, it first drops any open spell, since Slate cannot have had focus just before: a
    /// loss went unseen, as when activation left by another of Slate's threads, and the open
    /// spell is dropped uncounted, so no time away counts as focus. It then opens one at once
    /// only when a window of Slate's is at the front; otherwise the first check that finds one
    /// there opens it, which can only lengthen the wait. Coming from a thread of Slate's own, it
    /// keeps an open spell.
    /// Activation leaving for another process's thread closes the spell; leaving for a thread of
    /// Slate's own, a window of another of its threads such as the trash worker's, it keeps it.
    /// While lines wait, it then starts the poll when a spell is open and stops it when none is,
    /// the epoch watch checking instead (<see cref="WatchWhilePaired"/>). It never checks, so a
    /// message that comes while a check raises cannot start another.
    /// </summary>
    private void ActivateApp(bool active, uint otherThread)
    {
        if (_phase != LaunchPhase.Unadvised && _launchQueue.Count == 0)
        {
            return;
        }

        TimeSpan now = _launch.Elapsed();
        bool slatesThread = ProcessOfThread(otherThread) == (uint)Environment.ProcessId;
        if (active)
        {
            if (!slatesThread)
            {
                _focusSince = null;
            }

            if (WindowAtFront is { } atFront && atFront())
            {
                _focusSince ??= now;
            }
        }
        else if (!slatesThread)
        {
            CloseSpell(now);
        }

        if (_launchQueue.Count + _queue.Count > 0)
        {
            if (_focusSince is null)
            {
                StopPoll();
            }
            else
            {
                _poll ??= _launch.StartPoll(() => Check(null));
            }

            WatchWhilePaired();
        }
    }

    /// <summary>#2021: the poll's rule, at every check's end. While lines wait the poll runs, as
    /// it always has, but while the phase is Unadvised or launch lines wait
    /// (<paramref name="focused"/> not null) only while Slate has focus: with Slate in the
    /// background no poll runs, and the epoch watch checks instead, launch lines and other
    /// lines alike (<see cref="WatchWhilePaired"/>). With no window to wait for,
    /// <paramref name="focused"/> is null and the poll runs while lines wait.</summary>
    private void PollWhileLinesWait(bool? focused)
    {
        if (_queue.Count + _launchQueue.Count == 0)
        {
            return;
        }

        if (focused == false)
        {
            StopPoll();
        }
        else
        {
            _poll ??= _launch.StartPoll(() => Check(null));
        }
    }

    /// <summary>
    /// The epoch watch's one rule, applied after every check and after
    /// WM_ACTIVATEAPP moves the poll: it runs exactly while no poll runs and a
    /// pair is held or lines wait, the latter only with Slate in the background
    /// during the launch (#2021). The pairing epoch is reset
    /// only by a check that sees the client or the provider absent, and checks
    /// otherwise run only on a post or while lines wait — so without the watch
    /// a sole reader that quits and restarts while the app is idle would leave
    /// the old epoch standing, and the first line after the restart would skip
    /// the new reader's hold (codex PR 1 round 5). With it, whenever the epoch
    /// is set a periodic check runs: the poll while lines wait, the watch
    /// otherwise. Unpaired, nothing runs but while lines wait in the
    /// background during the launch: a process no client listens to pays
    /// nothing once they are gone, and the next pairing starts its hold where a
    /// check first sees it: late, never early. The tick is the same check.
    /// While the phase is Unadvised or launch lines wait, with Slate in the
    /// background and lines waiting, paired or not, it is the one check that
    /// runs, once a second, for launch lines and other lines alike, until
    /// WM_ACTIVATEAPP or a check finds Slate in focus and the poll takes over
    /// (<see cref="PollWhileLinesWait"/>).
    /// </summary>
    private void WatchWhilePaired()
    {
        if (_poll is null && (_pairedSince is not null || _queue.Count + _launchQueue.Count > 0))
        {
            _watch ??= _launch.StartWatch(() => Check(null));
        }
        else
        {
            _watch?.Dispose();
            _watch = null;
        }
    }

    /// <summary>Queues a line posted while not ready, the last
    /// <see cref="LaunchQueueCapacity"/> kept. The check's end starts the poll
    /// unless it runs (<see cref="PollWhileLinesWait"/>): the poll runs exactly
    /// while lines wait, during the launch and after it alike, because nothing
    /// else ever wakes the queue (neither an advise nor a provider connecting
    /// calls in), but for Slate in the background while the phase is Unadvised
    /// or launch lines wait, when the epoch watch checks instead (#2021). None
    /// of these lines is a launch line, so one lost here is not counted against
    /// the launch.</summary>
    private void Enqueue(QueuedLine line)
    {
        if (_queue.Count == LaunchQueueCapacity)
        {
            _ = _queue.Dequeue();
            _droppedOldest++;
        }

        _queue.Enqueue(line);
    }

    /// <summary>#2021: queues a launch line, the last <see cref="LaunchQueueCapacity"/> kept, each
    /// one lost to that bound counted against the launch. The poll, or in the background the
    /// epoch watch, runs from the check's end (<see cref="PollWhileLinesWait"/>).</summary>
    private void EnqueueLaunchLine(QueuedLine line)
    {
        if (_launchQueue.Count == LaunchQueueCapacity)
        {
            _ = _launchQueue.Dequeue();
            _launchDroppedOldest++;
            _launchLinesLost++;
        }

        _launchQueue.Enqueue(line);
    }

    /// <summary>Each queued line raised exactly once, in order, through the
    /// same raiser at the first ready check — the launch's lines and later
    /// ones alike — and the poll stopped with the queue empty. The log line
    /// records what released it: the advise, or the hold running out without
    /// one. #2021: the launch lines go first when they go too, so a line
    /// posted while they waited follows them, and a queue's lines lost to its
    /// bound are reported, and cleared, only by a drain of that queue.</summary>
    private void Drain(bool advised, bool launchLinesToo)
    {
        StopPoll();
        int dropped = _droppedOldest + (launchLinesToo ? _launchDroppedOldest : 0);
        if ((launchLinesToo ? _launchQueue.Count : 0) + _queue.Count == 0 && dropped == 0)
        {
            return;
        }

        QueuedLine[] queued = launchLinesToo ? [.. _launchQueue, .. _queue] : [.. _queue];
        if (launchLinesToo)
        {
            _launchQueue.Clear();
            _launchDroppedOldest = 0;
        }

        _queue.Clear();
        _droppedOldest = 0;
        foreach (QueuedLine line in queued)
        {
            Raise(line);
        }

        _launch.Diagnose(
            HostDiagnosticEvent.AnnouncementReplay,
            $"lines={queued.Length}, droppedOldest={dropped}, at={(int)_launch.Elapsed().TotalMilliseconds}ms, "
            + (advised ? "advise=present, drained=advise" : "advise=absent, drained=timeout"));
    }

    /// <summary>
    /// #1326: the launch's one settled line, written when the phase leaves
    /// Unadvised (under SLATE_UIA_DIAGNOSTICS=1 in production, as the drain's
    /// is) — so a run can tell a whole launch from a lost line, and a launch
    /// that queued nothing from one that has not settled yet. The outcome:
    /// <c>drained</c>, lines queued before readiness replayed with none lost;
    /// <c>ready-empty</c>, ready at its first check with nothing queued, every
    /// line raised as it is posted — a path that logs no drain; <c>dropped</c>,
    /// ready, but a launch line lost first, to the queue's bound or its own
    /// deadline; <c>expired</c>, the launch window closed before readiness
    /// (#2021: with a window to wait for, thirty seconds of focus with the
    /// other terms unmet).
    /// With the lines the drain replayed, the launch lines lost, the time of
    /// the check that settled it (so a drain's own line, timed after its
    /// raises, can read a millisecond or two later) and whether UIA had
    /// advised the process.
    /// </summary>
    private void LogLaunchSettled(string outcome, int replayed, TimeSpan now, bool advised) =>
        _launch.Diagnose(
            HostDiagnosticEvent.AnnouncementLaunchSettled,
            $"outcome={outcome}, lines={replayed}, lost={_launchLinesLost}, at={(int)now.TotalMilliseconds}ms, "
            + (advised ? "advise=present" : "advise=absent"));

    /// <summary>The one raise, for a line raised while ready and for each
    /// line the drain replays alike: core's kind, processing and text, under
    /// <see cref="LineActivityId"/>.</summary>
    private void Raise(QueuedLine line) =>
        _raise(line.Kind, line.Processing, line.Text, LineActivityId(line));

    /// <summary>
    /// The activity ID a line is raised with — by its processing, never by
    /// its path. A line that asks for every notification to be delivered
    /// (All or ImportantAll; every Medium line today) carries the shared ID,
    /// a dot and the next number of this dispatcher's monotonic sequence, so
    /// no two such lines ever share one. A line whose processing supersedes
    /// (MostRecent or ImportantMostRecent; every High line) keeps the shared
    /// ID, the coalescing that processing asks for.
    /// </summary>
    /// <remarks>
    /// W7-7 (#1244): NVDA's UIA rate limiter (nvdaHelper/local/UIAEventLimiter,
    /// <c>RateLimitedEventHandler::queueEvent</c>) coalesces notifications by
    /// the key <c>NotificationEventRecord_t::generateCoalescingKey</c> builds
    /// in <c>eventRecord.h</c> — sender, event, kind, processing and activity
    /// ID, never the text — and a same-key burst loses lines. The drain's four
    /// launch lines, raised back to back under the shared ID, reached NVDA as
    /// two in 10 of 10 quiet launches, and as four once each carried its own ID
    /// (2026-09-26). A launch ready at its first line raises the same lines
    /// back to back without any drain, so the rule cannot follow the path
    /// (codex PR 1 round 4).
    /// </remarks>
    private string LineActivityId(QueuedLine line)
    {
        if (line.Processing is not (AutomationNotificationProcessing.All or AutomationNotificationProcessing.ImportantAll))
        {
            return line.ActivityId;
        }

        _lineSequence++;
        return string.Create(CultureInfo.InvariantCulture, $"{line.ActivityId}.{_lineSequence}");
    }

    /// <summary>OD-7, codex round 20: each queued line expires
    /// <see cref="LaunchWindow"/> after its own post, in every phase, and is
    /// dropped unspoken, oldest first, never the whole queue at once, which
    /// is what ends the poll when readiness never comes. #2021: a launch
    /// line's thirty seconds count only focused time
    /// (<see cref="FocusedTime"/>), and Check keeps every launch line
    /// (<paramref name="keepLaunchLines"/>) while the other terms hold and
    /// there is a window to wait for, so no launch line is dropped while only
    /// focus holds it. Only launch lines lost while the phase is Unadvised
    /// count against the launch. Each queue's lines lost to its bound are
    /// reported with its last line's drop, once it is empty.</summary>
    private void DropExpiredLines(TimeSpan now, bool keepLaunchLines)
    {
        int dropped = 0;
        while (_queue.TryPeek(out QueuedLine oldest) && now - oldest.PostedAt >= LaunchWindow)
        {
            _ = _queue.Dequeue();
            dropped++;
        }

        int launchLinesDropped = 0;
        if (!keepLaunchLines)
        {
            TimeSpan focused = FocusedTime(now);
            while (_launchQueue.TryPeek(out QueuedLine first) && focused - first.FocusedAtPost >= LaunchWindow)
            {
                _ = _launchQueue.Dequeue();
                launchLinesDropped++;
            }
        }

        if (_phase == LaunchPhase.Unadvised)
        {
            _launchLinesLost += launchLinesDropped;
        }

        dropped += launchLinesDropped;
        if (_queue.Count == 0)
        {
            dropped += _droppedOldest;
            _droppedOldest = 0;
        }

        if (_launchQueue.Count == 0)
        {
            dropped += _launchDroppedOldest;
            _launchDroppedOldest = 0;
        }

        if (_queue.Count == 0 && _launchQueue.Count == 0)
        {
            StopPoll();
        }

        if (dropped > 0)
        {
            _launch.Diagnose(HostDiagnosticEvent.AnnouncementReplay, $"dropped={dropped}, unready too long");
        }
    }

    private void StopPoll()
    {
        _poll?.Dispose();
        _poll = null;
    }

    /// <summary>
    /// Under SLATE_UIA_DIAGNOSTICS=1, once per change: whether UIA reports
    /// a listening client, and whether WPF's listener map (the old raise's
    /// gate) has been told of one. A run can then tell "raised into a deaf
    /// process" from "not raised"; <c>True, False</c> is F1's state itself.
    /// </summary>
    private static void LogListenerState(bool clientsListening, bool notificationListenerExists)
    {
        if (ListenerStateChange(ref s_loggedListenerState, clientsListening, notificationListenerExists) is { } change)
        {
            HostLog.WriteUiAutomationDiagnostic(HostDiagnosticEvent.AnnouncementListenerState, change);
        }
    }

    /// <summary>The diagnostic line for this listener state, or null when
    /// it is the state <paramref name="last"/> already holds (packed as
    /// written above) — so a state is logged once per change, never once
    /// per announcement.</summary>
    internal static string? ListenerStateChange(ref int last, bool clientsListening, bool notificationListenerExists)
    {
        int state = (clientsListening ? 1 : 0) | (notificationListenerExists ? 2 : 0);
        return Interlocked.Exchange(ref last, state) == state
            ? null
            : $"clientsListening={clientsListening}, notificationListenerExists={notificationListenerExists}";
    }

    /// <summary>
    /// OD-7's seams: whether UIA has advised the process of a notification
    /// listener (WPF's map, which only an advise fills), whether the status
    /// element has a connected provider to raise on, the readiness poll, the
    /// epoch watch, the time since the first frame, and the diagnostics sink.
    /// Production reads the map and <see cref="NotificationSource"/>, polls
    /// and watches on the UI thread, counts from the window's first frame and
    /// logs under SLATE_UIA_DIAGNOSTICS=1; the facts hold each one.
    /// </summary>
    internal sealed record LaunchSeams(
        Func<bool> Advised,
        Func<bool> Connected,
        Func<Action, IDisposable> StartPoll,
        Func<Action, IDisposable> StartWatch,
        Func<TimeSpan> Elapsed,
        Action<HostDiagnosticEvent, string> Diagnose)
    {
        /// <summary>The environment variable of the test-only launch switch
        /// (see <see cref="WithTestLaunchQueue"/>).</summary>
        internal const string TestLaunchQueueVariable = "SLATE_TEST_ANNOUNCEMENT_QUEUE_MS";

        internal static LaunchSeams ForProduction(FrameworkElement source) => WithTestLaunchQueue(
            new(
                () => AutomationPeer.ListenerExists(AutomationEvents.Notification),
                () => NotificationSource.Of(source) is not null,
                PollOnThisThread,
                WatchOnThisThread,
                SinceFirstFrame(source),
                HostLog.WriteUiAutomationDiagnostic),
            Environment.GetEnvironmentVariable("SLATE_CENSUS_INSTANCE_ID"),
            Environment.GetEnvironmentVariable(TestLaunchQueueVariable));

        /// <summary>
        /// A test-only launch switch, inert in production. It follows the
        /// host's census precedent: <c>--census-log-probe</c> and
        /// <c>ReadingSurface.CensusDiag</c> act only under a census instance.
        /// Under a census instance (SLATE_CENSUS_INSTANCE_ID set),
        /// <see cref="TestLaunchQueueVariable"/> holds the status provider
        /// absent for that many milliseconds after the first frame. The launch
        /// lines are then queued, and the shell journey witnesses the drain on
        /// every run instead of only on launches that happen to find the
        /// process unready (codex PR 1 round 5). Without a census instance, or
        /// without a positive whole number of milliseconds, the seams are
        /// returned unchanged.
        /// </summary>
        internal static LaunchSeams WithTestLaunchQueue(LaunchSeams seams, string? censusInstance, string? queueMilliseconds)
        {
            if (string.IsNullOrEmpty(censusInstance)
                || !int.TryParse(queueMilliseconds, NumberStyles.None, CultureInfo.InvariantCulture, out int milliseconds)
                || milliseconds <= 0)
            {
                return seams;
            }

            TimeSpan queueFor = TimeSpan.FromMilliseconds(milliseconds);
            Func<bool> connected = seams.Connected;
            Func<TimeSpan> elapsed = seams.Elapsed;
            return seams with { Connected = () => elapsed() >= queueFor && connected() };
        }

        /// <summary>
        /// The time since the source's window first rendered — zero before
        /// its <c>ContentRendered</c> — so the launch window is measured from
        /// the first frame, not from construction (codex round 2): MainWindow
        /// builds its dispatcher well before <c>App</c> shows it. An element
        /// in no window, or in one already showing, counts from now.
        /// </summary>
        private static Func<TimeSpan> SinceFirstFrame(FrameworkElement source)
        {
            Stopwatch? sinceFirstFrame = null;
            Window? window = Window.GetWindow(source);
            if (window is null || window.IsVisible)
            {
                sinceFirstFrame = Stopwatch.StartNew();
            }
            else
            {
                EventHandler? firstFrame = null;
                firstFrame = (_, _) =>
                {
                    window.ContentRendered -= firstFrame;
                    sinceFirstFrame ??= Stopwatch.StartNew();
                };
                window.ContentRendered += firstFrame;
            }

            return () => sinceFirstFrame?.Elapsed ?? TimeSpan.Zero;
        }

        // Posts arrive on the UI thread, so the poll ticks there too, beside
        // the raise it drains through.
        private static IDisposable PollOnThisThread(Action tick) =>
            new StopOnDispose(new DispatcherTimer(
                LaunchPollInterval, DispatcherPriority.Background, (_, _) => tick(), Dispatcher.CurrentDispatcher));

        // The epoch watch ticks on the same thread at its own cadence; WPF
        // stops it with the dispatcher.
        private static IDisposable WatchOnThisThread(Action tick) =>
            new StopOnDispose(new DispatcherTimer(
                EpochWatchInterval, DispatcherPriority.Background, (_, _) => tick(), Dispatcher.CurrentDispatcher));

        private sealed class StopOnDispose(DispatcherTimer timer) : IDisposable
        {
            public void Dispose() => timer.Stop();
        }
    }

    /// <summary>OD-7's launch phase, bookkeeping only: Unadvised until
    /// readiness is first observed (then Done, the queue drained) or the
    /// launch window closes first (then Expired, logged once; its lines
    /// expire at their own deadlines like every other). Done and Expired are
    /// final, and the move to either writes the settled line once
    /// (<see cref="LogLaunchSettled"/>).</summary>
    private enum LaunchPhase
    {
        Unadvised,
        Done,
        Expired,
    }

    /// <summary>One posted tuple, queued as rendered, so the drain raises
    /// exactly the text and processing core rendered (under
    /// <see cref="LineActivityId"/>); <see cref="PostedAt"/>, when it
    /// was queued (the first frame for a line posted before it), sets its own
    /// deadline, and for a launch line <see cref="FocusedAtPost"/>, the
    /// focused time then, sets it instead (#2021).</summary>
    private readonly record struct QueuedLine(
        AutomationNotificationKind Kind,
        AutomationNotificationProcessing Processing,
        string Text,
        string ActivityId)
    {
        public TimeSpan PostedAt { get; init; }

        public TimeSpan FocusedAtPost { get; init; }
    }

    /// <summary>
    /// R-1: the provider a notification is raised on — the source element's
    /// own, through its peer resolved as the dispatcher always has. It exists
    /// only once the window's automation root is connected — by any
    /// WM_GETOBJECT the window receives, or by WPF itself when its
    /// process-wide event map already has a listener as the window gets its
    /// root visual. At a launch's first frame with neither,
    /// <c>ProviderFromPeer</c> answers null
    /// (<c>AtTheFirstFrameTheStatusPeerHasNoProviderUntilItsWindowIsConnected</c>
    /// records it), and the queue keeps its lines until it answers (OD-7).
    /// The window's HWND host provider was measured as the alternative and
    /// delivered nothing to a desktop-scoped client, advised or not, so it is
    /// not used.
    /// </summary>
    internal static class NotificationSource
    {
        internal static IRawElementProviderSimple? Of(FrameworkElement source)
        {
            AutomationPeer peer = UIElementAutomationPeer.FromElement(source)
                ?? UIElementAutomationPeer.CreatePeerForElement(source)
                ?? new FrameworkElementAutomationPeer(source);
            return NotificationProviderPeer.Current.ProviderOf(peer);
        }

        /// <summary>The diagnostics line (SLATE_UIA_DIAGNOSTICS=1) for the
        /// status provider's state as a check found it, or null
        /// when it matches the one <paramref name="last"/> holds — once per
        /// change, never once per check.</summary>
        internal static string? SourceChange(ref int last, bool connected) =>
            Interlocked.Exchange(ref last, connected ? 1 : 0) == (connected ? 1 : 0)
                ? null
                : connected
                    ? "statusPeerProvider=connected"
                    : "statusPeerProvider=null";
    }

    /// <summary>
    /// The door to a peer's UIA provider. <c>ProviderFromPeer</c> is
    /// protected internal on <see cref="AutomationPeer"/>, so only a peer
    /// can open it; this one exists for nothing else. Its element is
    /// private and never shown, so it is never a provider itself.
    /// </summary>
    private sealed class NotificationProviderPeer : FrameworkElementAutomationPeer
    {
        [ThreadStatic]
        private static NotificationProviderPeer? t_current;

        private NotificationProviderPeer()
            : base(new FrameworkElement())
        {
        }

        /// <summary>The raising thread's instance, created there on first
        /// use: a peer belongs to the thread of its element.</summary>
        internal static NotificationProviderPeer Current => t_current ??= new NotificationProviderPeer();

        /// <summary>The provider UIA knows <paramref name="peer"/> by, or
        /// null while no UIA-connected window reaches it.</summary>
        internal IRawElementProviderSimple? ProviderOf(AutomationPeer peer) => ProviderFromPeer(peer);
    }
}
