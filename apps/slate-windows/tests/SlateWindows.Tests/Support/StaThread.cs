// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

namespace SlateWindows.Tests;

/// <summary>
/// The one way a unit fact runs WPF work on a thread of its own: a fresh
/// STA thread, and once it has ended, the window classes it registered are
/// unregistered. Every per-class <c>RunSta</c>/<c>OnSta</c> helper forwards
/// here, and <c>StaThreadCensus</c> keeps it that way.
/// </summary>
/// <remarks>
/// <para>
/// Why. When a thread ends, Windows destroys its windows but NOT the window
/// classes registered for them. Every WPF <c>HwndWrapper</c> — a
/// Dispatcher's message window, its MediaContext's notification window,
/// each HwndSource, a hidden taskbar owner — registers a uniquely named
/// class that only a WPF-side dispose unregisters, and a fact's thread ends
/// without one: two classes leak per fact that only builds visuals, six per
/// fact that shows a window, for the life of the test process. Each holds
/// roughly 270 bytes of the DESKTOP HEAP. CI's session is non-interactive,
/// so its desktop heap is 768 KB rather than the interactive desktop's
/// 20 MB, and once a few thousand leaked classes fill it every later
/// <c>CreateWindowEx</c> fails — "The operation completed successfully" or
/// "Not enough memory resources are available" out of
/// <c>MediaContext..ctor</c>, <c>Window.SetTaskbarStatus</c> or
/// <c>Dispatcher..ctor</c> — and every later hosted fact fails with it.
/// </para>
/// <para>
/// How. WPF names each class <c>HwndWrapper[app;thread;guid]</c>, so every
/// fact's thread gets a name of its own, and after the thread has ended —
/// at the OS level, which is when the system destroys its windows, and
/// which a managed Join does not always wait for (<see cref="OsThreadExit"/>)
/// — every class carrying that name is unregistered. A class that will not
/// unregister fails the fact, naming it and any window that still has it.
/// </para>
/// <para>
/// After its body. A thread that still shows a window at its end keeps
/// its dispatcher running, so no window the fact showed is taken down and
/// the foreground stays where it was. Tearing a thread's windows down
/// while it lives (a dispatcher shutdown disposes them) hands the
/// foreground to another process's window, after which the next fact's
/// <c>Window.Activate</c> is refused and every focus-dependent fact after
/// it fails (measured: ReadingFocusTests, 6–9 of 21 facts), whereas a
/// thread that simply ends leaves the foreground for the next fact to
/// take. Such a thread's windows go as they always have, when the thread
/// ends.
/// </para>
/// <para>
/// A thread that shows no window at its end has its hidden windows
/// closed, is pumped until no window it loaded is still loaded, and has
/// its dispatcher shut down (#2141, <see cref="LetClosedWindowsGo"/>): no
/// shown <see cref="Window"/> goes down with it, so no foreground moves.
/// A thread whose remaining work shows a window as the step drains it is
/// left as today too. Left running,
/// its dispatcher, its closed windows and all they reach stayed alive for
/// the rest of the process: WPF's weak-event managers on two static
/// events hold each thread's dispatcher, the dispatcher's unrun queue
/// holds its windows, and <c>ThemeManager.ResourcesChanged</c> holds the
/// controls of a closed window whose <c>Unloaded</c> never ran. A late
/// fact that forces full collections then walked all of it, and on CI the
/// canvas fact ran past its bound. A body that passed its bound, that shut
/// its own dispatcher down, or that ends with less than
/// <see cref="StepFloor"/> of its bound left is left as today too.
/// </para>
/// <para>
/// Then the thread runs <see cref="ReleaseTextServices"/>: WPF's own
/// teardown of the thread's text services and render context (#1855),
/// where no shutdown ran it, and then WPF's own <c>StopListening</c> on the
/// thread's shut-down listeners, which takes them off the process's exit
/// (#1826).
/// </para>
/// <para>
/// Bounded and fail-fast. The thread is a background thread, so a wedged
/// body can never hold the test host open past the run. On timeout its
/// token is cancelled (<see cref="TimedOut"/>), so a body that polls it
/// between phases stops there, and its dispatcher is told to shut down, so
/// a pump wedged in a frame unwinds through the body's own disposals; the
/// fact fails here instead of at the job's limit. A timeout that takes no
/// stack says how long the process's heartbeat thread went without running
/// during the body, and how long the collector paused the process then
/// (#1843, <see cref="Heartbeat"/>): the gap is measured from before the
/// body's thread starts to its deadline, and the pause from there to the
/// moment the waiting runner runs again. It also reads the body's own
/// thread by its OS id: the processor time it had used, and whether it was
/// running, ready to run or waiting, and why. A body that unwinds
/// within <see cref="UnwindGrace"/> still has its classes unregistered; one
/// that does not is running beside every later fact, so
/// <see cref="LeakedDispatcherGuardAttribute"/> fails each of them
/// (<see cref="Wedged"/>, which names the fact it came from, #1321) until
/// it ends, and then frees its classes.
/// </para>
/// </remarks>
internal static class StaThread
{
    /// <summary>The bound a caller that names none gets.</summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);

    /// <summary>How long a timed-out body gets to unwind once its dispatcher
    /// has been told to shut down.</summary>
    internal static readonly TimeSpan UnwindGrace = TimeSpan.FromSeconds(10);

    /// <summary>Every fact thread's name starts with this; the rest is a
    /// sequence number, so the thread's window classes are its alone.</summary>
    internal const string ThreadNamePrefix = "sta-fact-";

    /// <summary>How long a thread that has ended in managed code gets to
    /// finish its OS-level exit (which destroys its windows) before its
    /// classes are freed.</summary>
    internal static readonly TimeSpan OsExitBound = TimeSpan.FromSeconds(10);

    private static readonly List<(string Name, Thread Thread, Func<OsThreadExit?> Exit, string Fact, string What)> s_wedged = [];

    private static int s_sequence;

    /// <summary>The running body's timeout (#1321): cancelled once its bound
    /// has passed, so a body that polls it between phases stops there and
    /// its timeout is one failure, not every fact beside it. Outside a body
    /// it is <see cref="CancellationToken.None"/>.</summary>
    internal static CancellationToken Current => t_timeout;

    /// <summary>Whether the running body's bound has passed: see
    /// <see cref="Current"/>.</summary>
    internal static bool TimedOut => t_timeout.IsCancellationRequested;

    /// <summary>The body's own copy of its run's token. The joining caller
    /// owns the source and cancels it; the slot holds only the token, so the
    /// cancel reaches the body and never the caller's own empty slot.</summary>
    [ThreadStatic]
    private static CancellationToken t_timeout;

    /// <summary>Test seam: runs between the thread's start and the runner's
    /// Join, so a witness can make that Join late.</summary>
    internal static Action? AfterStartForTests { get; set; }

    /// <summary>Test seam: runs on the fact's thread before its first line,
    /// so a witness can make the body start after its joins have expired.</summary>
    internal static Action? BeforeBodyForTests { get; set; }

    /// <summary>Test seam (#1843): answers in place of the heartbeat's
    /// longest gap. It is handed the end of the window the reading covers,
    /// as a <see cref="System.Diagnostics.Stopwatch"/> timestamp.</summary>
    internal static Func<long, TimeSpan>? LongestGapForTests { get; set; }

    /// <summary>Test seam (#1843): runs right after the runner's Join has
    /// timed out, before anything is noted or read, so a witness can make
    /// the runner late, as a suspended process would.</summary>
    internal static Action? AfterBoundForTests { get; set; }

    /// <summary>#1843: where the window a timed-out body's reading covers
    /// ends, as a <see cref="System.Diagnostics.Stopwatch"/> timestamp: the
    /// deadline, which is the start of the runner's wait
    /// (<paramref name="joinStarted"/>) plus its <paramref name="limit"/>,
    /// and never later than <paramref name="now"/>.</summary>
    /// <remarks>The moment the waiting runner next runs is not the moment
    /// the bound passed. A process suspended from second 55 to second 120 of
    /// a 60 s bound resumes its runner a minute late, and 5 s of that stall
    /// lay inside the bound. The arithmetic is 128 bits wide, so the longest
    /// bound a wait accepts, about 24 days, cannot overflow it.</remarks>
    internal static long WindowEnd(long joinStarted, TimeSpan limit, long now)
    {
        Int128 waited = Math.Max(0, now - joinStarted);
        Int128 bound = (Int128)limit.Ticks * System.Diagnostics.Stopwatch.Frequency / TimeSpan.TicksPerSecond;
        return joinStarted + (long)Int128.Clamp(bound, 0, waited);
    }

    /// <summary>Run <paramref name="body"/> on a fresh STA thread, unregister
    /// the window classes it leaves behind, and rethrow whatever it threw.</summary>
    internal static void Run(
        Action body, TimeSpan? timeout = null, string? timeoutMessage = null, TimeSpan? unwindGrace = null) =>
        Run<object?>(
            () =>
            {
                body();
                return null;
            },
            timeout,
            timeoutMessage,
            unwindGrace);

    // #1855: WPF's text services on this thread, read as WPF keeps them.
    private const BindingFlags HiddenInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    private static readonly PropertyInfo? TextEditorStore = typeof(System.Windows.FrameworkElement).Assembly
        .GetType("System.Windows.Documents.TextEditor")
        ?.GetProperty("_ThreadLocalStore", BindingFlags.NonPublic | BindingFlags.Static);

    private static readonly PropertyInfo? StoreTextServicesHost =
        TextEditorStore?.PropertyType.GetProperty("TextServicesHost", HiddenInstance | BindingFlags.Public);

    private static readonly FieldInfo? HostWinEvent = StoreTextServicesHost?.PropertyType.GetField("_winEvent", HiddenInstance);

    private static readonly FieldInfo? HookTextStores = HostWinEvent?.FieldType.GetField("_arTextStore", HiddenInstance);

    private static readonly MethodInfo? HostUnregisterTextStore =
        StoreTextServicesHost?.PropertyType.GetMethod("UnregisterTextStore", HiddenInstance | BindingFlags.Public);

    private static readonly FieldInfo? DispatcherShutdownFinished =
        typeof(Dispatcher).GetField(nameof(Dispatcher.ShutdownFinished), HiddenInstance);

    /// <summary>The handlers of a dispatcher's shutdown that free WPF's text
    /// services and render context on its thread, by the type each lives on.</summary>
    private static readonly HashSet<string> TextServicesCleanup =
    [
        "System.Windows.Documents.TextServicesHost",
        "System.Windows.Input.TextServicesContext+TextServicesContextShutDownListener",
        "System.Windows.Documents.WinEventHandler+WinEventHandlerShutDownListener",
        "System.Windows.Media.MediaContext",
    ];

    /// <summary>#1826: the shut-down listeners WPF makes for each thread's
    /// weak-event table, binding engine and text-layout cache, by the type
    /// each lives on. Each listens to its dispatcher's shutdown and to the
    /// process's exit, and whichever comes first removes it from both.</summary>
    private static readonly HashSet<string> ExitListeners =
    [
        "MS.Internal.WeakEventTable+WeakEventTableShutDownListener",
        "MS.Internal.Data.DataBindEngine+DataBindEngineShutDownListener",
        "MS.Internal.PtsHost.PtsCache+PtsCacheShutDownListener",
    ];

    /// <summary>Whether WPF's text services are where this runner reads them.
    /// <c>StaThreadCensus</c> asserts it, so a framework change fails one census
    /// instead of silently bringing the leak back.</summary>
    internal static bool TextServicesHookReadable =>
        DispatcherShutdownFinished is not null && HookTextStores is not null && HostUnregisterTextStore is not null;

    /// <summary>The text-services host of the calling thread, when the thread
    /// has a dispatcher and WPF has made one: reading a store on a thread
    /// with no dispatcher would give it one.</summary>
    private static object? CurrentTextServicesHost() =>
        Dispatcher.FromThread(Thread.CurrentThread) is not null
            && TextEditorStore?.GetValue(null) is { } store
            ? StoreTextServicesHost?.GetValue(store)
            : null;

    /// <summary>#1855: runs WPF's own teardown of text services and the render
    /// context for the calling thread, and only that. WPF runs it from a
    /// dispatcher shutdown, which a thread left running never has: one that
    /// still shows a window, whose body passed its bound, or whose body ended
    /// with less than <see cref="StepFloor"/> of its bound left (the remarks
    /// above say why). Without it a strong handle from the text-services
    /// hook, COM references from native text services and WPF's static list
    /// of render contexts each keep the thread's resources for the rest of
    /// the run: about 7 GDI handles a fact, which reached the process's limit
    /// of 10,000. The window and layout handlers are left alone, so no window
    /// is taken down and the foreground stays where it was. On a thread
    /// <see cref="LetClosedWindowsGo"/> shut down it runs on, because WPF
    /// leaves two of its own handlers on the shutdown, and finds nothing to
    /// do: the shutdown emptied the store list and ran the teardown. #1826:
    /// it then takes the thread's <see cref="ExitListeners"/> off the
    /// process's exit (<see cref="StopExitListeners"/>). CI's run left 4,674
    /// there, and each one removes itself from the whole list as it runs, so
    /// the exit took up to 10.45 s of xUnit's 11 s limit.</summary>
    private static void ReleaseTextServices()
    {
        if (Dispatcher.FromThread(Thread.CurrentThread) is not { } dispatcher
            || DispatcherShutdownFinished?.GetValue(dispatcher) is not EventHandler handlers)
        {
            return;
        }
        // Each text store first, as WPF does when an editor detaches: the last
        // one out stops the hook and its strong handle.
        if (CurrentTextServicesHost() is { } host
            && HostWinEvent?.GetValue(host) is { } hook
            && HookTextStores?.GetValue(hook) is System.Collections.ArrayList stores)
        {
            foreach (object store in stores.ToArray())
            {
                _ = HostUnregisterTextStore?.Invoke(host, [store, false]);
            }
        }
        foreach (EventHandler handler in handlers.GetInvocationList().Cast<EventHandler>())
        {
            if ((handler.Target?.GetType() ?? handler.Method.DeclaringType)?.FullName is { } owner
                && TextServicesCleanup.Contains(owner))
            {
                handler(dispatcher, EventArgs.Empty);
            }
        }
        // Read again: a message the teardown above admitted can have made a
        // listener since.
        StopExitListeners(dispatcher);
    }

    /// <summary>#1826: takes the thread's <see cref="ExitListeners"/> off the
    /// process's exit, and off the dispatcher and domain events they also
    /// listen to, through WPF's own <c>StopListening</c>. Nothing is torn
    /// down: their teardown would pump (<c>PtsCache</c>'s waits for pending
    /// finalizers), and a window message sent from another thread would run
    /// inside services already half shut down (Codex round 1). Each such
    /// listener on the exit would tear down a dead thread's services there.</summary>
    private static void StopExitListeners(Dispatcher dispatcher)
    {
        if (DispatcherShutdownFinished?.GetValue(dispatcher) is not EventHandler handlers)
        {
            return;
        }
        foreach (Delegate handler in handlers.GetInvocationList())
        {
            if (handler.Target is { } listener
                && listener.GetType().FullName is { } kind
                && ExitListeners.Contains(kind))
            {
                _ = StopListeningOf(listener.GetType())?.Invoke(listener, null);
            }
        }
    }

    /// <summary>WPF's <c>ShutDownListener.StopListening</c>, which a listener
    /// type inherits. Each WPF assembly compiles its own copy of the base
    /// class, so it is read from the listener's own type.</summary>
    private static MethodInfo? StopListeningOf(Type listener) =>
        listener.GetMethod("StopListening", HiddenInstance, Type.EmptyTypes);

    /// <summary>Whether each of WPF's <see cref="ExitListeners"/> is where
    /// this runner reads it, with its <c>StopListening</c>.
    /// <c>StaThreadCensus</c> asserts it, so a framework change fails one
    /// census instead of silently bringing the slow exit back.</summary>
    internal static bool ExitListenersReadable =>
        DispatcherShutdownFinished is not null
        && ExitListeners.All(kind =>
            new[] { typeof(Dispatcher).Assembly, typeof(System.Windows.FrameworkElement).Assembly }
                .Select(assembly => assembly.GetType(kind))
                .FirstOrDefault(type => type is not null) is { } type
            && StopListeningOf(type) is not null);

    /// <summary>#2141: with less than this left of a fact's bound when its
    /// body ends, the step leaves the thread as today, so a body that ends
    /// near its bound is never failed by a short step.</summary>
    internal static readonly TimeSpan StepFloor = TimeSpan.FromSeconds(4);

    /// <summary>#2141: what the step leaves of the fact's bound for the
    /// dispatcher's shutdown and <see cref="ReleaseTextServices"/>, so a
    /// step that reaches its own bound fails before the runner's does.</summary>
    internal static readonly TimeSpan StepMargin = TimeSpan.FromSeconds(2);

    /// <summary>The running body's bound and the moment it was counted from
    /// (a <see cref="System.Diagnostics.Stopwatch"/> timestamp); 0 outside a
    /// body.</summary>
    [ThreadStatic]
    private static TimeSpan t_limit;

    [ThreadStatic]
    private static long t_started;

    /// <summary>#2141: how long the step, or <c>TextScaleTests.OnOwnThread</c>'s
    /// pump, may pump now: <see cref="PumpedDispatcher.DrainBound"/>, or the
    /// time left in the fact's bound less <see cref="StepMargin"/> when that
    /// is less. Null when less than <see cref="StepFloor"/> is left: the
    /// thread is then left as today. Outside a body it is the drain's
    /// bound.</summary>
    internal static TimeSpan? StepBound()
    {
        if (t_started == 0 || t_limit == Timeout.InfiniteTimeSpan)
        {
            return PumpedDispatcher.DrainBound;
        }
        TimeSpan left = t_limit - System.Diagnostics.Stopwatch.GetElapsedTime(t_started);
        if (left < StepFloor)
        {
            return null;
        }
        TimeSpan bound = left - StepMargin;
        return bound < PumpedDispatcher.DrainBound ? bound : PumpedDispatcher.DrainBound;
    }

    private static readonly object s_recordingGate = new();

    private static bool s_recording;

    /// <summary>#2141: true on the caller's thread while
    /// <see cref="RecordTheWindowsThreadsLoad"/> runs its registration through
    /// <see cref="Run{T}"/>, so that run neither registers again nor runs
    /// <see cref="BeforeBodyForTests"/>, <see cref="AfterStartForTests"/> or
    /// <see cref="AfterBoundForTests"/>: those belong to the fact whose run
    /// started the registration.</summary>
    [ThreadStatic]
    private static bool t_registering;

    /// <summary>The name the registration's run gives its thread.</summary>
    internal const string RegistrationThreadName = ThreadNamePrefix + "window-load-record";

    /// <summary>What the registration's run left: the name of the thread the
    /// class handlers were registered on, and whether that thread's
    /// dispatcher, if it had one, was shut down by the time the run
    /// ended.</summary>
    private static (string? Thread, bool DispatcherShutDown) s_registration;

    /// <summary>Test seam (#2141): <see cref="s_registration"/>, once the
    /// first run of the process has registered the class handlers.</summary>
    internal static (string? Thread, bool DispatcherShutDown) RegistrationForTests => s_registration;

    /// <summary>Test seam (#2141): how much of its bound the running body has
    /// had, counted as <see cref="StepBound"/> counts it; zero outside a
    /// body.</summary>
    internal static TimeSpan BodyTimeSoFarForTests() =>
        t_started == 0 ? TimeSpan.Zero : System.Diagnostics.Stopwatch.GetElapsedTime(t_started);

    /// <summary>Every <see cref="Window"/> the calling thread loaded, as
    /// weak references: what <see cref="LetClosedWindowsUnload"/> waits on.</summary>
    [ThreadStatic]
    private static List<WeakReference<Window>>? t_loadedWindows;

    /// <summary>The check of a pump in progress on this thread, run on each
    /// window's <c>Unloaded</c>.</summary>
    [ThreadStatic]
    private static Action? t_onUnloaded;

    /// <summary>#2141: registers, once for the process, the class handlers
    /// that record each window a thread loads and wake a pump in progress
    /// when one unloads. WPF raises <c>Loaded</c> only into a tree in which
    /// an element has a <c>Loaded</c> or <c>Unloaded</c> handler of its own,
    /// or one its style or its template sets; a window shown with none is
    /// not recorded, and the step's first drain is its only pump. The
    /// registration runs WPF's static initializers, which gave the calling
    /// thread a dispatcher, so the first body of a test host that never
    /// touched WPF ended with one. It therefore runs once, before the first
    /// fact's thread starts, as a body of this runner on a thread of its own:
    /// the step shuts that thread's dispatcher down and the runner frees its
    /// window classes, as for any fact's thread (<c>StaThreadCensus</c>: every
    /// STA thread goes through this runner). Its thread is named
    /// <see cref="RegistrationThreadName"/>, and the runner's test seams do
    /// not run for it. A registration run that fails after it has registered
    /// the handlers fails the fact that started it and is not recorded, so
    /// the next run registers them again. That is harmless:
    /// <c>OnWindowLoaded</c> records a window only once, and a second wake of
    /// a pump in progress only checks again.</summary>
    private static void RecordTheWindowsThreadsLoad()
    {
        lock (s_recordingGate)
        {
            if (s_recording || t_registering)
            {
                return;
            }
            t_registering = true;
            try
            {
                (string? thread, Dispatcher? dispatcher) = Run(() =>
                {
                    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded), handledEventsToo: true);
                    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.UnloadedEvent, new RoutedEventHandler(OnWindowUnloaded), handledEventsToo: true);
                    return (Thread.CurrentThread.Name, Dispatcher.FromThread(Thread.CurrentThread));
                });
                s_registration = (thread, dispatcher is null || dispatcher.HasShutdownFinished);
            }
            finally
            {
                t_registering = false;
            }
            s_recording = true;
        }
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window)
        {
            return;
        }
        List<WeakReference<Window>> loaded = t_loadedWindows ??= [];
        if (!loaded.Any(reference => reference.TryGetTarget(out Window? known) && ReferenceEquals(known, window)))
        {
            loaded.Add(new WeakReference<Window>(window));
        }
    }

    private static void OnWindowUnloaded(object sender, RoutedEventArgs e) => t_onUnloaded?.Invoke();

    /// <summary>Test seam: how many windows the calling thread has loaded,
    /// as the class handler recorded them.</summary>
    internal static int WindowsThisThreadLoaded() => t_loadedWindows?.Count ?? 0;

    /// <summary>The windows the calling thread loaded that are still
    /// loaded.</summary>
    private static List<Window> StillLoadedWindows() =>
        [.. (t_loadedWindows ?? []).Select(reference => reference.TryGetTarget(out Window? window) ? window : null)
            .OfType<Window>()
            .Where(window => window.IsLoaded)];

    /// <summary>The calling thread's undisposed presentation sources whose
    /// root is a <see cref="Window"/>, by that window.</summary>
    private static List<Window> WindowRootsOfThisThread()
    {
        var windows = new List<Window>();
        foreach (object item in PresentationSource.CurrentSources)
        {
            if (item is PresentationSource source && source.CheckAccess() && !source.IsDisposed && source.RootVisual is Window window)
            {
                windows.Add(window);
            }
        }
        return windows;
    }

    /// <summary>A window of the calling thread that is still shown, if one
    /// is. A popup's or a bare <see cref="System.Windows.Interop.HwndSource"/>'s
    /// root is not a <see cref="Window"/> and does not count. A shutdown
    /// takes an open popup, or a visible bare source, down with it; neither
    /// holds the foreground in this suite (a popup is not activated, and the
    /// suite's bare sources are made invisible), so none moves.</summary>
    internal static Window? ShownWindowOfThisThread() => WindowRootsOfThisThread().FirstOrDefault(window => window.IsVisible);

    /// <summary>Test seam: the calling thread's text-store list, as WPF's
    /// text-services hook keeps it; null when the thread has no hook. The
    /// list outlives the thread.</summary>
    internal static System.Collections.ICollection? TextStoresOfThisThread() =>
        CurrentTextServicesHost() is { } host && HostWinEvent?.GetValue(host) is { } hook
            ? HookTextStores?.GetValue(hook) as System.Collections.ICollection
            : null;

    /// <summary>#2141, the end of a fact's thread whose body ended inside its
    /// bound, by returning or by throwing: when no window of the thread is
    /// still shown, closes its hidden windows, pumps until no window it
    /// loaded is still loaded (<see cref="LetClosedWindowsUnload"/>), and
    /// shuts its dispatcher down. A thread with no dispatcher, a body that
    /// passed its bound (<paramref name="timedOut"/>), a dispatcher whose
    /// shutdown has started, a window still shown, before the pump or once
    /// its first drain has run, or less than <see cref="StepFloor"/> of the
    /// bound left: the thread is left as today. A pump that reaches its
    /// bound, an operation it runs that throws, or a shutdown that throws
    /// fails the fact, and a failure of the body wins. The pump's bound is
    /// told from other failures by the exception's type, so a
    /// <see cref="TimeoutException"/> that queued product work throws during
    /// the step's drain is reported with the sentence for the pump's bound;
    /// that exception's own message follows the sentence.</summary>
    private static void LetClosedWindowsGo(string thread, string fact, bool timedOut)
    {
        if (Dispatcher.FromThread(Thread.CurrentThread) is not { } dispatcher
            || timedOut
            || dispatcher.HasShutdownStarted
            || ShownWindowOfThisThread() is not null
            || StepBound() is not { } bound)
        {
            return;
        }
        try
        {
            if (!LetClosedWindowsUnload(bound))
            {
                return;
            }
        }
        catch (TimeoutException exception)
        {
            throw new Xunit.Sdk.XunitException(
                $"StaThread's end-of-thread step (#2141) did not let the closed windows of {fact} go on thread {thread}: {exception.Message} Its dispatcher was left running.",
                exception);
        }
        catch (Exception exception)
        {
            throw new Xunit.Sdk.XunitException(
                $"StaThread's end-of-thread step (#2141) ran the work still queued on thread {thread} of {fact}, and a queued operation threw {exception.GetType().FullName} during the step's drain (or a hidden window's close did). A thread left running never runs that work; this one's dispatcher was left running. The exception's message: {exception.Message}",
                exception);
        }
        try
        {
            dispatcher.InvokeShutdown();
        }
        catch (Exception exception)
        {
            throw new Xunit.Sdk.XunitException(
                $"StaThread's end-of-thread step (#2141) could not shut down the dispatcher of {fact} on thread {thread}: {exception.GetType().Name}: {exception.Message}",
                exception);
        }
    }

    /// <summary>#2141: writes the step's failure to the fact's output when the
    /// body's own failure stands, so the step's is not lost. Once the fact
    /// has ended its output takes nothing more, and nothing is
    /// written.</summary>
    private static void WriteDroppedFailure(ITestOutputHelper? output, Exception exception)
    {
        try
        {
            output?.WriteLine($"StaThread's end-of-thread step (#2141) failed after the body had failed, so the body's failure stands: {exception}");
        }
        catch (InvalidOperationException)
        {
            // The fact has ended: its output takes nothing more.
        }
    }

    /// <summary>#2141, the pump the step and <c>TextScaleTests.OnOwnThread</c>
    /// share: closes each window of the calling thread that is not shown
    /// (skipping one an earlier close already took down, as an owner's close
    /// does the windows it owns), and runs one drain with what is left of
    /// <paramref name="bound"/>; closes that took all of it end the pump with
    /// a <see cref="TimeoutException"/> before the drain. The drain
    /// (<see cref="PumpedDispatcher.Drain(TimeSpan)"/>) runs every
    /// <c>Unloaded</c> already queued, that of a window the class handler
    /// never recorded included, and the rest of the work queued on the
    /// thread at <see cref="DispatcherPriority.Background"/> or above. If
    /// that work showed a window of the thread that was not shown when the
    /// pump began, it answers false and pumps no further: the caller leaves
    /// the thread as today. Both callers begin with no window shown; a fact
    /// of this pump may begin with one whose close it has queued. Otherwise,
    /// while a window the thread loaded is still loaded, it pushes one frame
    /// that ends when none is, and answers true. The frame reads that again
    /// on each window's <c>Unloaded</c> and each time the dispatcher goes
    /// idle, because a window's <c>IsLoaded</c> can turn false with no
    /// <c>Unloaded</c> raised; it does not read the shown windows again, so
    /// work queued below <see cref="DispatcherPriority.Background"/> that
    /// shows a window while the frame runs is not seen. A watchdog ends the
    /// frame at what is left of <paramref name="bound"/>, as the drain's does, and the pump then
    /// throws a <see cref="TimeoutException"/> naming the windows still
    /// loaded, or, if none is, saying that nothing woke the frame to read
    /// that.</summary>
    internal static bool LetClosedWindowsUnload(TimeSpan bound)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        List<Window> roots = WindowRootsOfThisThread();
        HashSet<Window> shownBefore = [.. roots.Where(window => window.IsVisible)];
        foreach (Window hidden in roots.Where(window => !window.IsVisible))
        {
            if (PresentationSource.FromVisual(hidden) is not { IsDisposed: false })
            {
                continue;
            }
            hidden.Close();
        }
        TimeSpan drainBound = bound - clock.Elapsed;
        if (drainBound <= TimeSpan.Zero)
        {
            throw new TimeoutException(string.Create(
                CultureInfo.InvariantCulture,
                $"closing the thread's hidden windows took all of the pump's bound of {bound.TotalSeconds:0.#} s, so it drained nothing."));
        }
        PumpedDispatcher.Drain(drainBound);
        if (WindowRootsOfThisThread().Any(window => window.IsVisible && !shownBefore.Contains(window)))
        {
            return false;
        }
        if (StillLoadedWindows().Count == 0)
        {
            return true;
        }
        TimeSpan left = bound - clock.Elapsed;
        if (left > TimeSpan.Zero && PumpUntilNoneLoaded(left))
        {
            return true;
        }
        List<Window> still = StillLoadedWindows();
        throw new TimeoutException(still.Count == 0
            ? string.Create(CultureInfo.InvariantCulture, $"the pump's frame reached its bound of {bound.TotalSeconds:0.#} s with no window this thread loaded still loaded: nothing woke the frame to read that.")
            : string.Create(CultureInfo.InvariantCulture, $"{still.Count} window(s) this thread loaded were still loaded after {bound.TotalSeconds:0.#} s of pumping (")
                + string.Join(", ", still.Select(window => $"{window.GetType().Name} '{window.Title}'"))
                + ").");
    }

    /// <summary>One frame that ends once no window the calling thread loaded
    /// is still loaded, or at <paramref name="bound"/>; answers whether it
    /// ended on the condition.</summary>
    private static bool PumpUntilNoneLoaded(TimeSpan bound)
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        bool done = false;
        void Check()
        {
            if (!Volatile.Read(ref done) && StillLoadedWindows().Count == 0)
            {
                Volatile.Write(ref done, true);
                frame.Continue = false;
            }
        }
        EventHandler idle = (_, _) => Check();
        Action? outer = t_onUnloaded;
        t_onUnloaded = Check;
        dispatcher.Hooks.DispatcherInactive += idle;
        uint threadId = PumpedDispatcher.GetCurrentThreadId();
        try
        {
            using (new Timer(
                _ =>
                {
                    if (Volatile.Read(ref done))
                    {
                        return;
                    }
                    try
                    {
                        frame.Continue = false;
                    }
                    catch (Exception)
                    {
                        // As the drain's watchdog: the thread message below
                        // still wakes the loop, which then sees the frame ended.
                    }
                    _ = PumpedDispatcher.WakeThread(threadId);
                },
                null,
                bound,
                Timeout.InfiniteTimeSpan))
            {
                Dispatcher.PushFrame(frame);
            }
        }
        finally
        {
            dispatcher.Hooks.DispatcherInactive -= idle;
            t_onUnloaded = outer;
        }
        return Volatile.Read(ref done);
    }

    /// <summary><see cref="Run(Action, TimeSpan?, string?, TimeSpan?)"/> under
    /// <see cref="PumpedDispatcher.Run"/>: the body's documents capture the
    /// thread's dispatcher as their owner context.</summary>
    internal static void RunPumped(Action body, TimeSpan? timeout = null, string? timeoutMessage = null) =>
        Run(() => PumpedDispatcher.Run(body), timeout, timeoutMessage);

    /// <summary>Run <paramref name="body"/> on a fresh STA thread and answer
    /// its result once the window classes it leaves behind are unregistered.
    /// <paramref name="unwindGrace"/> overrides <see cref="UnwindGrace"/>.</summary>
    internal static T Run<T>(
        Func<T> body, TimeSpan? timeout = null, string? timeoutMessage = null, TimeSpan? unwindGrace = null)
    {
        // #2141: first, before this run's thread exists: the registration is a
        // run of its own on a thread of its own, so this run's thread is given
        // nothing by it.
        RecordTheWindowsThreadsLoad();
        // True only for the registration's own run: the test seams below
        // belong to the fact whose run started it.
        bool registering = t_registering;
        T result = default!;
        ExceptionDispatchInfo? failure = null;
        Thread? owner = null;
        OsThreadExit? exit = null;
        string name = registering
            ? RegistrationThreadName
            : ThreadNamePrefix + Interlocked.Increment(ref s_sequence).ToString(CultureInfo.InvariantCulture);
        // Read here, on the caller's thread, where xUnit keeps the running
        // test: the helpers that forward to this runner would all be named
        // by a caller-member name.
        string fact = TestContext.Current.Test?.TestDisplayName ?? "a caller outside a test";
        using var cancellation = new CancellationTokenSource();
        // The token is taken here, before the thread starts: a thread that
        // first runs after a wedged run has disposed the source would throw
        // reading the source's token, outside the body, and end the process.
        CancellationToken token = cancellation.Token;
        Action? beforeBody = registering ? null : BeforeBodyForTests;
        TimeSpan limit = timeout ?? DefaultTimeout;
        // Read here too: the step's failure is written there when the body's
        // own failure stands.
        ITestOutputHelper? output = TestContext.Current.TestOutputHelper;
        // #2141: set once the runner's Join has passed the bound, before
        // anything else on the timeout path, so the step leaves the thread of
        // a body that passed its bound as today. It is a second guard only:
        // bodyStart is taken before the thread starts, so a body that passed
        // its bound has less than StepFloor left, and StepBound already
        // leaves its thread alone. No fact pins this flag.
        int timedOut = 0;
        long bodyStart = 0;
        // The body's OS thread id, for a timeout that takes no stack
        // (ThreadReadingOf); 0 until the thread runs.
        uint osThread = 0;
        var thread = new Thread(() =>
        {
            Volatile.Write(ref osThread, PumpedDispatcher.GetCurrentThreadId());
            beforeBody?.Invoke();
            t_timeout = token;
            t_limit = limit;
            t_started = Volatile.Read(ref bodyStart);
            Volatile.Write(ref owner, Thread.CurrentThread);
            try
            {
                Volatile.Write(ref exit, OsThreadExit.OfCurrentThread());
                result = body();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
            finally
            {
                try
                {
                    LetClosedWindowsGo(name, fact, Volatile.Read(ref timedOut) != 0);
                }
                catch (Exception exception)
                {
                    if (failure is not null)
                    {
                        WriteDroppedFailure(output, exception);
                    }
                    failure ??= ExceptionDispatchInfo.Capture(exception);
                }
                try
                {
                    ReleaseTextServices();
                }
                catch (Exception exception)
                {
                    failure ??= ExceptionDispatchInfo.Capture(exception);
                }
            }
        })
        {
            IsBackground = true,
            Name = name,
        };
        thread.SetApartmentState(ApartmentState.STA);
        // #1843: what a timeout that takes no stack reads is measured from
        // here, before the thread starts, to the deadline below, so the
        // body's time lies inside it and nothing later does.
        Heartbeat.Window beats = Heartbeat.OpenWindow();
        TimeSpan pausedBefore = GC.GetTotalPauseDuration();
        // #2141: the step's deadline is counted from here, a little before the
        // Join's own, so the step ends inside the runner's bound.
        Volatile.Write(ref bodyStart, System.Diagnostics.Stopwatch.GetTimestamp());
        thread.Start();
        if (!registering)
        {
            AfterStartForTests?.Invoke();
        }
        long joinStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!thread.Join(limit))
        {
            Volatile.Write(ref timedOut, 1);
            if (!registering)
            {
                AfterBoundForTests?.Invoke();
            }
            // The heartbeat's window closes at the deadline, not at this
            // moment, which is later by however long this thread took to run
            // again. The wait for a stack and the dump come after both, so a
            // stall during either is not read as the body's.
            long boundPassed = WindowEnd(joinStarted, limit, System.Diagnostics.Stopwatch.GetTimestamp());
            // The collector gives one total and no times, so its pause cannot
            // be cut at the deadline: it is the total up to this moment.
            TimeSpan paused = GC.GetTotalPauseDuration() - pausedBefore;
            Dispatcher? dispatcher = Volatile.Read(ref owner) is { } started ? Dispatcher.FromThread(started) : null;
            (string stack, bool taken) = StackOf(thread, dispatcher);
            if (!taken)
            {
                // Taken before the dump is, and of the time up to the bound
                // alone: createdump suspends every thread of the process
                // while it writes, the heartbeat's included, and that must
                // never read as a stall of the body.
                stack += ReadingOf(beats, boundPassed, paused);
                stack += ThreadReadingOf(Volatile.Read(ref osThread));
                stack += DumpOnTimeout(name);
            }
            // After the stack, the reading and the dump, so a body that stops
            // on its token has not left before any of them is taken.
            string cancelled = Cancel(cancellation);
            dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
            string what = string.Create(
                CultureInfo.InvariantCulture,
                $"{timeoutMessage ?? "The STA fact timed out."} (thread {name}, bound {limit.TotalSeconds:0.#} s; its timeout token was cancelled{cancelled} and its dispatcher was told to shut down");
            if (thread.Join(unwindGrace ?? UnwindGrace))
            {
                string? left = FreeClasses(name, Volatile.Read(ref exit));
                throw new Xunit.Sdk.XunitException(what + " and the body unwound" + (left is null ? ".) " : "; " + left + ") ") + stack);
            }
            lock (s_wedged)
            {
                // Its exit is read when asked: a thread that first runs after
                // its joins have expired has recorded none yet.
                s_wedged.Add((name, thread, () => Volatile.Read(ref exit), fact, timeoutMessage ?? "an STA fact that timed out"));
            }
            throw new Xunit.Sdk.XunitException(
                what + ", but the body has not unwound. It runs on beside the facts after this one, so each of them fails until it ends.) " + stack);
        }
        string? residue = FreeClasses(name, Volatile.Read(ref exit));
        failure?.Throw();
        if (residue is not null)
        {
            throw new Xunit.Sdk.XunitException(residue);
        }
        return result;
    }

    /// <summary>Cancel a timed-out body's token, answering what a callback on
    /// it threw (empty when none did): a callback that throws never keeps the
    /// dispatcher from being told to shut down.</summary>
    private static string Cancel(CancellationTokenSource cancellation)
    {
        try
        {
            cancellation.Cancel();
            return string.Empty;
        }
        catch (AggregateException thrown)
        {
            return $", though a callback on it threw {thrown.InnerException?.GetType().Name}: {thrown.InnerException?.Message},";
        }
    }

    /// <summary>A heartbeat gap this long or longer is named as one a stall
    /// of the whole process would explain. A shorter one is printed as the
    /// longest gap of a thread that kept running.</summary>
    internal static readonly TimeSpan StalledGap = TimeSpan.FromSeconds(5);

    /// <summary>#1843: what a timeout that took no stack measured of its
    /// body's time: the heartbeat's sentence (<see cref="HeartbeatSaw"/>),
    /// then the collector's (<see cref="CollectorSaw"/>). A collection stops
    /// the heartbeat's thread too, so its pause stands beside the
    /// heartbeat's gap. The job log keeps both sentences for 90 days, so
    /// they outlive the dump.</summary>
    /// <remarks>
    /// <para>
    /// The two cover slightly different times. The heartbeat's gap is read
    /// from before the body's thread started to
    /// <paramref name="boundPassed"/>, the deadline
    /// (<see cref="WindowEnd"/>). The collector gives a total and no times,
    /// so <paramref name="paused"/> is its total from before the body's
    /// thread started to the moment the waiting runner ran again: a
    /// collection or a suspension in progress when the bound passed is
    /// counted whole.
    /// </para>
    /// <para>
    /// A failure is a sentence too, as the dump's is: a diagnostic never
    /// changes the timeout's path (the cancel, the dispatcher's shutdown,
    /// the unwind join, the class cleanup).
    /// </para>
    /// </remarks>
    private static string ReadingOf(Heartbeat.Window beats, long boundPassed, TimeSpan paused)
    {
        try
        {
            TimeSpan gap = LongestGapForTests is { } answer ? answer(boundPassed) : beats.LongestGapUntil(boundPassed);
            GCMemoryInfo last = GC.GetGCMemoryInfo();
            return HeartbeatSaw(gap) + CollectorSaw(paused, last.Index, last.MemoryLoadBytes, last.TotalAvailableMemoryBytes);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return $" The heartbeat and the collector could not be read ({exception.GetType().Name}: {exception.Message}).";
        }
    }

    /// <summary>What the body's own thread was doing once its bound had
    /// passed, read by its OS id (<paramref name="threadId"/>): the processor
    /// time it had used since it started, and whether it was running, ready
    /// to run or waiting, with the reason the system gives for a wait. The
    /// heartbeat runs at the highest priority, so it cannot tell a starved
    /// fact thread from a blocked or a busy one.</summary>
    /// <remarks>
    /// <para>
    /// The thread starts inside the heartbeat's window, so its processor
    /// time is the body's. It is read when the waiting runner runs again,
    /// later than the deadline by however long that took, and the state is
    /// the one the thread is in at that moment.
    /// </para>
    /// <para>
    /// A failure is a sentence too, as the reading's and the dump's are.
    /// </para>
    /// </remarks>
    private static string ThreadReadingOf(uint threadId)
    {
        if (threadId == 0)
        {
            return " The body's thread had not run yet, so it could not be read.";
        }
        try
        {
            using System.Diagnostics.Process self = System.Diagnostics.Process.GetCurrentProcess();
            foreach (System.Diagnostics.ProcessThread thread in self.Threads)
            {
                if (thread.Id != threadId)
                {
                    continue;
                }
                System.Diagnostics.ThreadState state = thread.ThreadState;
                string doing = state switch
                {
                    System.Diagnostics.ThreadState.Running => "running",
                    System.Diagnostics.ThreadState.Ready or System.Diagnostics.ThreadState.Standby => "ready to run, waiting for a processor",
                    System.Diagnostics.ThreadState.Wait => $"waiting ({thread.WaitReason})",
                    _ => $"in the {state} state",
                };
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $" The body's thread had used {thread.TotalProcessorTime.TotalSeconds:0.0} s of processor time since it started, and was {doing} once its bound had passed.");
            }
            return " The body's thread was not among the process's threads, so it could not be read.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return $" The body's thread could not be read ({exception.GetType().Name}: {exception.Message}).";
        }
    }

    /// <summary>The heartbeat's sentence for the longest
    /// <paramref name="gap"/> its thread left during the body
    /// (<see cref="Heartbeat"/>).</summary>
    /// <remarks>
    /// <para>
    /// The sentence says what was measured and no more. A stall of the whole
    /// process is named only as what a long gap would explain. One heartbeat
    /// cannot say how many other threads were held, and because it runs at
    /// the highest priority it cannot tell a starved fact thread from a
    /// healthy one.
    /// </para>
    /// <para>
    /// Each sentence is true as printed. The gap is printed in whole tenths
    /// of a second, counted in ticks: rounded down where the sentence says
    /// the thread missed that long, and up where it says the process was
    /// not stalled for longer. Which sentence it is goes by the gap itself
    /// against <see cref="StalledGap"/>, so a gap one tick short of it
    /// reads "kept running ... 5.0 s".
    /// </para>
    /// </remarks>
    private static string HeartbeatSaw(TimeSpan gap)
    {
        const long Tenth = TimeSpan.TicksPerSecond / 10;
        return gap >= StalledGap
            ? $" The heartbeat thread missed {Tenths(gap.Ticks / Tenth)} s in one gap during the body, which a stall of the whole process would explain."
            : $" The heartbeat thread kept running during the body: its longest gap was {Tenths((gap.Ticks + Tenth - 1) / Tenth)} s, so the process as a whole was not stalled for longer than that.";
    }

    /// <summary>A count of tenths as seconds with one decimal, in the
    /// invariant culture.</summary>
    private static string Tenths(long tenths) =>
        string.Create(CultureInfo.InvariantCulture, $"{tenths / 10}.{tenths % 10}");

    /// <summary>The collector's sentence, from what it reported:
    /// <paramref name="paused"/> is how long it paused the process over the
    /// body's time, counted as <see cref="ReadingOf"/> says. The memory load is the machine's, as the collector recorded
    /// it at the process's last collection of any kind, which can be earlier
    /// than the body: the share of <paramref name="availableBytes"/> in use
    /// (<paramref name="loadBytes"/>) then. The collector records one at
    /// each collection, so before the first (<paramref name="collections"/>
    /// is 0) there is none, and the sentence says that instead of a load of
    /// 0 %.</summary>
    internal static string CollectorSaw(TimeSpan paused, long collections, long loadBytes, long availableBytes) =>
        collections > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $" Garbage collection paused the process for {paused.TotalSeconds:0.0} s of the body; memory load at the last collection was {100.0 * loadBytes / availableBytes:0} %.")
            : string.Create(
                CultureInfo.InvariantCulture,
                $" Garbage collection paused the process for {paused.TotalSeconds:0.0} s of the body; no collection has run in this process yet, so there is no memory load to report.");

    /// <summary>The folder a timed-out body's dump goes to (#1603): CI's
    /// app job names its uploaded results folder through
    /// <c>SLATE_STA_DUMP_DIR</c>; null writes none.</summary>
    internal static string? DumpDirectory { get; set; } = Environment.GetEnvironmentVariable("SLATE_STA_DUMP_DIR");

    /// <summary>At most this many dumps per test process: one wedged body
    /// fails every fact beside it, and a full dump is several times the
    /// process's private memory.</summary>
    internal const int MaxDumps = 2;

    private static int s_dumps;

    internal static void ResetDumpsForTests() => Volatile.Write(ref s_dumps, 0);

    /// <summary>How long createdump gets to end (#1641). While it writes,
    /// every thread of this process is suspended, the one waiting here
    /// included, so the bound cannot stop a write midway: a wait that ends
    /// with a dump already on disk gets a second bound, and a write that
    /// hangs is stopped only by the job's blame-hang timeout.</summary>
    internal static readonly TimeSpan DumpBound = TimeSpan.FromMinutes(2);

    /// <summary>How long createdump's redirected output gets to be read to
    /// its end once it has exited.</summary>
    private static readonly TimeSpan DumpOutputBound = TimeSpan.FromSeconds(5);

    /// <summary>Test seam (#1641): runs in place of the dumper's process,
    /// answering its exit code (null when it ran past
    /// <see cref="DumpBound"/> and was stopped) and what it wrote.</summary>
    internal static Func<System.Diagnostics.ProcessStartInfo, (int? ExitCode, string Said)>? RunDumperForTests { get; set; }

    /// <summary>Test seam (#1641): the dump createdump writes, by its option's
    /// name (<c>normal</c>, <c>withheap</c>, <c>triage</c>, <c>full</c>);
    /// null is <c>full</c>. The real-createdump fact writes a normal one: a
    /// full dump of the test host mid-suite was 4.7 GB on CI.</summary>
    internal static string? DumpKindForTests { get; set; }

    /// <summary>Write a full dump of the test process into
    /// <see cref="DumpDirectory"/>, answering the sentence that names it
    /// (empty when no folder is named or the cap is reached). The dump keeps
    /// every thread, module and byte of memory a debugger needs to walk
    /// managed stacks (<c>dotnet-dump analyze</c>, then <c>clrstack -all</c>).
    /// A failure is a sentence too: a diagnostic never changes the timeout's
    /// path (the dispatcher's shutdown, the unwind join, the class cleanup).</summary>
    /// <remarks>#1641: the runtime's own createdump writes it, from outside
    /// this process. On Windows createdump dumps the process that started
    /// it and takes no process id (dotnet/runtime#68877, .NET 7), so it is
    /// started directly, never through a shell, which would become its
    /// parent. A process that dumped itself (MiniDumpWriteDump on its own
    /// handle) raced its own running threads: CI's dump came out partial,
    /// 2 MB with error 0x80070057. The dump is <c>--full</c>, not
    /// <c>--withheap</c>: a heap dump leans on the runtime's registration
    /// to include JIT code and on matching binaries for the modules, and
    /// CI's runtime is installed unregistered, extracted from the pinned SDK's
    /// archive by scripts/windows/install-dotnet-sdk.ps1 (#1614). A full dump
    /// carries both, and writes faster.</remarks>
    private static string DumpOnTimeout(string name)
    {
        if (DumpDirectory is not { Length: > 0 } folder || Interlocked.Increment(ref s_dumps) > MaxDumps)
        {
            return string.Empty;
        }
        try
        {
            return WriteDump(folder, name);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return $" No dump was written: {exception.GetType().Name}: {exception.Message}";
        }
    }

    private static string WriteDump(string folder, string name)
    {
        string path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{name}-{DateTime.UtcNow:yyyyMMddTHHmmss}.dmp"));
        // createdump opens the file through an ANSI path and reads % as a
        // specifier (%p, %e, %h, %t): an ASCII path, with % doubled.
        if (!path.All(char.IsAscii))
        {
            return $" No dump was written: createdump needs an ASCII path, and {path} is not one.";
        }
        var start = new System.Diagnostics.ProcessStartInfo(
            Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "createdump.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        string kind = DumpKindForTests ?? "full";
        start.ArgumentList.Add($"--{kind}");
        start.ArgumentList.Add("--name");
        start.ArgumentList.Add(path.Replace("%", "%%", StringComparison.Ordinal));
        long privateBytes;
        using (System.Diagnostics.Process self = System.Diagnostics.Process.GetCurrentProcess())
        {
            privateBytes = self.PrivateMemorySize64;
        }
        string memory = string.Create(CultureInfo.InvariantCulture, $"{privateBytes / (1024 * 1024)} MB private");
        Directory.CreateDirectory(folder);
        (int? exitCode, string said) = RunDumperForTests is { } fake ? fake(start) : RunDumper(start, path);
        long length = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (exitCode is null)
        {
            return length > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $" createdump ran past its {DumpBound.TotalSeconds:0} s bound and was stopped; what it wrote is at {path} ({length} bytes, {memory}).")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $" No dump was written: createdump ran past its {DumpBound.TotalSeconds:0} s bound and was stopped.");
        }
        // createdump's exit code is negative when it fails, and a culture's
        // minus sign need not be the ASCII one.
        string outcome = said.Length > 0
            ? string.Create(CultureInfo.InvariantCulture, $"createdump exited {exitCode}: {said}")
            : string.Create(CultureInfo.InvariantCulture, $"createdump exited {exitCode}");
        if (exitCode != 0)
        {
            // A dump createdump reports as failed is kept when it has
            // content, and named with the exit code and what it said (CI on
            // 3d4aa90d deleted one and said nothing).
            return length > 0
                ? string.Create(CultureInfo.InvariantCulture, $" A partial dump of the test process is at {path} ({length} bytes, {memory}; {outcome}).")
                : $" No dump was written: {outcome}.";
        }
        if (length == 0)
        {
            return $" No dump was written: {outcome}, but nothing is at {path}.";
        }
        return said.Length > 0
            ? $" A {kind} dump of the test process is at {path} ({memory}; {said})."
            : $" A {kind} dump of the test process is at {path} ({memory}).";
    }

    /// <summary>Run createdump to its end, answering its exit code (null
    /// when it was stopped) and its output on one line.</summary>
    private static (int? ExitCode, string Said) RunDumper(System.Diagnostics.ProcessStartInfo start, string path)
    {
        using System.Diagnostics.Process process = System.Diagnostics.Process.Start(start)
            ?? throw new InvalidOperationException("createdump did not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(DumpBound)
            && !(File.Exists(path) && new FileInfo(path).Length > 0 && process.WaitForExit(DumpBound)))
        {
            // createdump has no children; Kill returns quietly if it has
            // just ended. Its reads end with its pipes: drained briefly, and
            // a read that faults is observed, never left unobserved.
            process.Kill();
            try
            {
                _ = Task.WaitAll([output, errors], DumpOutputBound);
            }
            catch (AggregateException)
            {
            }
            return (null, string.Empty);
        }
        // The reads finish once createdump has closed its end of the pipes;
        // bounded, so a stuck read cannot hold the timeout's report.
        try
        {
            if (!Task.WaitAll([output, errors], DumpOutputBound))
            {
                return (process.ExitCode, "(its output was not read to its end)");
            }
        }
        catch (AggregateException failure)
        {
            return (process.ExitCode, $"(its output could not be read: {failure.InnerException?.Message})");
        }
        string said = string.Join(
            " ",
            (output.Result + "\n" + errors.Result)
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return (process.ExitCode, said);
    }

    /// <summary>How long a timed-out body gets to pump the operation that
    /// takes its stack.</summary>
    internal static readonly TimeSpan StackBound = TimeSpan.FromSeconds(5);

    /// <summary>#1603: where a timed-out body is. The runtime cannot read
    /// another thread's managed stack, so the stack is taken ON the body's
    /// thread, by an operation at the highest priority on its dispatcher:
    /// a body still pumping — a wait loop that drains its dispatcher — runs
    /// it at its next pump. A body that does not pump within
    /// <see cref="StackBound"/>, or has no dispatcher, is reported as such.</summary>
    private static (string Text, bool Taken) StackOf(Thread thread, Dispatcher? dispatcher)
    {
        if (dispatcher is null)
        {
            return ("Its stack could not be taken: the body has no dispatcher to pump.", false);
        }
        string? stack = null;
        _ = dispatcher.BeginInvoke(
            DispatcherPriority.Send,
            () => Volatile.Write(ref stack, BelowThePump(new System.Diagnostics.StackTrace(1, true).ToString())));
        _ = SpinWait.SpinUntil(() => Volatile.Read(ref stack) is not null || !thread.IsAlive, StackBound);
        return Volatile.Read(ref stack) is { } taken
            ? ("Its stack while pumping:" + Environment.NewLine + taken, true)
            : ($"Its stack could not be taken: the body did not pump its dispatcher within {StackBound.TotalSeconds:0} s.", false);
    }

    /// <summary>The stack without the dispatcher's own frames above the
    /// body's pump — WPF's queue, the message loop and the execution
    /// context — so the body's frames come first.</summary>
    private static string BelowThePump(string stack) =>
        string.Join(
            Environment.NewLine,
            stack.Split(Environment.NewLine)
                .SkipWhile(line => line.TrimStart() is var frame
                    && (frame.StartsWith("at System.Windows.Threading.", StringComparison.Ordinal)
                        || frame.StartsWith("at MS.Win32.", StringComparison.Ordinal)
                        || frame.StartsWith("at MS.Internal.", StringComparison.Ordinal)
                        || frame.StartsWith("at System.Threading.ExecutionContext.", StringComparison.Ordinal))));

    /// <summary>The timed-out fact threads still running (null when none
    /// are): a fact that runs beside one is not isolated, so the leak guard
    /// fails it. A wedged thread that has since ended is dropped here, and
    /// its window classes unregistered.</summary>
    internal static string? Wedged()
    {
        var running = new List<string>();
        var residue = new List<string>();
        lock (s_wedged)
        {
            for (int i = s_wedged.Count - 1; i >= 0; i--)
            {
                (string name, Thread thread, Func<OsThreadExit?> exitOf, string fact, string what) = s_wedged[i];
                OsThreadExit? exit = exitOf();
                if (exit is null && !thread.IsAlive)
                {
                    // A late-started body can record its exit and end between
                    // the read above and this one (Codex round 4).
                    exit = exitOf();
                }
                // A thread that has recorded no exit yet is running while it
                // is alive; one that has, until its OS thread has exited.
                if (exit is null ? thread.IsAlive : !exit.WaitOne(0))
                {
                    running.Add($"`{fact}` (thread {name}) is still unwinding after its timeout: {what.TrimEnd('.')}");
                    continue;
                }
                s_wedged.RemoveAt(i);
                if (FreeClasses(name, exit) is { } left)
                {
                    residue.Add(left);
                }
            }
        }
        if (running.Count == 0 && residue.Count == 0)
        {
            return null;
        }
        return string.Join(
            " ",
            (running.Count == 0 ? [] : new[] { $"This fact failed because {string.Join("; ", running)}. A timed-out body still running beside this fact means it is not isolated." })
                .Concat(residue));
    }

    /// <summary>Once the thread named <paramref name="name"/> has exited at
    /// the OS level — not merely in managed code; see
    /// <see cref="OsThreadExit"/> — unregister its window classes, answering
    /// a description of what could not be freed (null when all were).</summary>
    private static string? FreeClasses(string name, OsThreadExit? exit)
    {
        using (exit)
        {
            if (exit is null)
            {
                return $"Thread {name} never recorded its OS exit, so its window classes were not freed.";
            }
            if (!exit.WaitOne(OsExitBound))
            {
                return $"Thread {name} ended in managed code, but its OS thread had not exited {OsExitBound.TotalSeconds:0} s later, so its window classes were not freed.";
            }
        }
        return WindowClasses.Unregister(name);
    }
}