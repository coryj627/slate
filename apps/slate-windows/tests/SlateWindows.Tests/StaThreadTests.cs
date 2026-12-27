// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SlateWindows.Tests;

/// <summary>
/// <see cref="StaThread"/>'s two ends of a fact's thread. On the timeout
/// path, a body that outlives its bound still leaves no window class behind
/// when it unwinds within the grace, and one that never unwinds fails every
/// fact that runs beside it until it ends; then its classes are freed. At
/// the end of a body inside its bound (#2141), a thread that shows no
/// window has its closed windows unloaded and its dispatcher shut down,
/// and one that still shows a window, or whose body passed its bound, is
/// left running.
/// </summary>
public sealed class StaThreadTests : IDisposable
{
    private readonly string? _dumpDirectory = StaThread.DumpDirectory;
    private readonly ITestOutputHelper _output;

    /// <summary>These facts time out on purpose: none of them writes CI's
    /// dump unless it names a folder of its own.</summary>
    public StaThreadTests(ITestOutputHelper output)
    {
        _output = output;
        StaThread.DumpDirectory = null;
        StaThread.ResetDumpsForTests();
    }

    public void Dispose()
    {
        StaThread.DumpDirectory = _dumpDirectory;
        StaThread.DumpKindForTests = null;
        StaThread.LongestGapForTests = null;
        StaThread.AfterBoundForTests = null;
        StaThread.ResetDumpsForTests();
    }

    /// <summary>#1855: a fact's thread ends without its dispatcher shutting
    /// down, so WPF never freed the render context and text services it made
    /// for that thread: about 7 GDI handles a window, kept for the rest of
    /// the run, until the process met Windows' limit of 10,000 and every
    /// later window failed. The runner now runs that teardown itself.</summary>
    [Fact]
    public void AFactsThreadKeepsNoGdiHandlesOnceItEnds()
    {
        const int Windows = 20;
        uint before = GdiHandles();

        for (int window = 0; window < Windows; window++)
        {
            StaThread.Run(() =>
            {
                var box = new TextBox();
                var host = new Window { Content = box, Width = 240, Height = 120 };
                host.Show();
                _ = box.Focus();
                PumpedDispatcher.Drain();
            });
        }

        // Signed: the count is process-wide, and can fall during the fact.
        long kept = (long)GdiHandles() - before;
        Assert.True(kept < Windows * 2, $"{Windows} facts' threads kept {kept} GDI handles after they ended");
    }

    /// <summary>#1826: WPF gives each thread a weak-event table, a binding
    /// engine and a text-layout cache, and each registers a shut-down
    /// listener on the process's exit as well as on its dispatcher's
    /// shutdown. A fact's thread never shuts its dispatcher down, so its
    /// listeners stayed on the exit: 4,674 by the end of CI's run, which took
    /// up to 10.45 s to run inside xUnit's 11 s exit limit. Each listener
    /// removes itself from the whole list as it runs, so the cost grows with
    /// the square of the count. The runner now runs the listeners' own
    /// dispatcher-shutdown teardown as the thread ends.</summary>
    [Fact]
    public void AFactsThreadLeavesNoExitHandlerOnceItEnds()
    {
        Assert.True(ExitWatch.ProcessExitHandlersReadable, "this runtime keeps its exit handlers where the fact reads them");
        const int Threads = 20;
        int before = ExitHandlers();

        for (int thread = 0; thread < Threads; thread++)
        {
            StaThread.Run(() =>
            {
                var box = new TextBox();
                _ = box.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(Window.Title)) { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Window), 1) });
                var rich = new RichTextBox();
                rich.Document.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("laid out by PTS")));
                var host = new Window { Content = new StackPanel { Children = { box, rich } }, Width = 240, Height = 160, Title = "bound" };
                host.Show();
                PumpedDispatcher.Drain();
                Assert.Equal("bound", box.Text);
            });
        }

        int kept = ExitHandlers() - before;
        Assert.True(kept < Threads, $"{Threads} facts' threads left {kept} exit handlers after they ended: {Kinds()}");
    }

    /// <summary>#1826 (Codex round 1): the runner takes the listeners off
    /// the exit without tearing the thread's services down. A teardown
    /// pumped: <c>PtsCache</c>'s waits for pending finalizers, so a window
    /// message sent from another thread ran while the services were half
    /// shut down. Here a finalizer sends one, and its handler starts a weak
    /// event; no listener is left on the exit either way.</summary>
    [Fact]
    public void AMessageSentWhileTheThreadEndsLeavesNoExitHandler()
    {
        Assert.True(ExitWatch.ProcessExitHandlersReadable, "this runtime keeps its exit handlers where the fact reads them");
        const int Threads = 5;
        int before = TargetedExitHandlers();
        int handled = 0;
        Volatile.Write(ref s_sendsStarted, 0);
        Volatile.Write(ref s_sendsEnded, 0);
        Volatile.Write(ref s_sendsTimedOut, 0);

        for (int thread = 0; thread < Threads; thread++)
        {
            int ended = thread + 1;
            StaThread.Run(() =>
            {
                var rich = new RichTextBox();
                rich.Document.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("laid out by PTS")));
                var host = new Window { Content = rich, Width = 240, Height = 160 };
                host.Show();
                PumpedDispatcher.Drain();
                IntPtr window = new System.Windows.Interop.WindowInteropHelper(host).Handle;
                System.Windows.Interop.HwndSource.FromHwnd(window).AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool _) =>
                {
                    if (message == SentWhileEnding)
                    {
                        System.Windows.WeakEventManager<System.Collections.ObjectModel.ObservableCollection<int>, System.Collections.Specialized.NotifyCollectionChangedEventArgs>
                            .AddHandler([], nameof(System.Collections.ObjectModel.ObservableCollection<int>.CollectionChanged), (_, _) => { });
                        _ = Interlocked.Increment(ref handled);
                    }
                    return IntPtr.Zero;
                });
                LeaveAFinalizerThatSends(window);
                GC.Collect();
                // Codoki: the message is waiting on this thread before the
                // body ends, so the teardown runs with it pending. The queue's
                // status is read without dispatching, and the wait sleeps.
                // This finalizer's send has started first (Codex round 4): the
                // queue's status counts a message from any thread.
                Assert.True(
                    SpinWait.SpinUntil(
                        () => Volatile.Read(ref s_sendsStarted) >= ended && ((GetQueueStatus(QsSendMessage) >> 16) & QsSendMessage) != 0,
                        TimeSpan.FromSeconds(10)),
                    "the finalizer's message was waiting on the thread before it ended");
            });
            // The send outlives the teardown (Codex round 3): it ends when the
            // thread does, or when the message runs, never by its own timeout.
            Assert.True(
                SpinWait.SpinUntil(() => Volatile.Read(ref s_sendsEnded) >= ended, TimeSpan.FromSeconds(30)),
                "the finalizer's send ended once its thread had");
        }

        Assert.True(Volatile.Read(ref s_sendsTimedOut) == 0, $"{s_sendsTimedOut} sends timed out before their thread ended, so the teardown may have run without one pending");
        int kept = TargetedExitHandlers() - before;
        Assert.True(kept == 0, $"{Threads} facts' threads left {kept} WPF shut-down listeners on the exit ({handled} of {Threads} pending messages ran as they ended): {Kinds()}");
    }

    private const int SentWhileEnding = 0x8000 + 0x1826;

    /// <summary>A message sent from another thread is waiting.</summary>
    private const uint QsSendMessage = 0x0040;

    [DllImport("user32.dll")]
    private static extern uint GetQueueStatus(uint flags);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void LeaveAFinalizerThatSends(IntPtr window) => _ = new SendsWhenFinalized(window);

    private sealed class SendsWhenFinalized(IntPtr window)
    {
        /// <summary>The send's own bound is the runner's: it outlasts any
        /// teardown, and ends early only when its thread ends.</summary>
        ~SendsWhenFinalized()
        {
            _ = Interlocked.Increment(ref s_sendsStarted);
            if (SendMessageTimeout(window, SentWhileEnding, IntPtr.Zero, IntPtr.Zero, 0, (uint)StaThread.DefaultTimeout.TotalMilliseconds, out _) == IntPtr.Zero
                && Marshal.GetLastPInvokeError() == ErrorTimeout)
            {
                _ = Interlocked.Increment(ref s_sendsTimedOut);
            }
            _ = Interlocked.Increment(ref s_sendsEnded);
        }
    }

    private const int ErrorTimeout = 1460;

    private static int s_sendsStarted;

    private static int s_sendsEnded;

    private static int s_sendsTimedOut;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    private static int TargetedExitHandlers() =>
        (ExitWatch.ReadProcessExit()?.GetInvocationList() ?? [])
            .Count(handler => ExitWatch.NameOf(handler).Contains("ShutDownListener", StringComparison.Ordinal)
                && !ExitWatch.NameOf(handler).Contains("ManagedWndProcTracker", StringComparison.Ordinal));

    private static int ExitHandlers() => ExitWatch.ReadProcessExit()?.GetInvocationList().Length ?? 0;

    private static string Kinds() =>
        string.Join(
            ", ",
            (ExitWatch.ReadProcessExit()?.GetInvocationList() ?? [])
                .GroupBy(ExitWatch.NameOf)
                .OrderByDescending(kind => kind.Count())
                .Select(kind => $"{kind.Count()} x {kind.Key}"));

    private static uint GdiHandles()
    {
        using System.Diagnostics.Process self = System.Diagnostics.Process.GetCurrentProcess();
        return GetGuiResources(self.Handle, 0);
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);

    /// <summary>What a body leaves for the facts of #2141 to read after its
    /// thread has ended: its dispatcher, a weak reference to its window, and
    /// what it read before the close.</summary>
    private sealed record Ended(Dispatcher Dispatcher, WeakReference Window, int ThemeBefore, int SystemBefore, int Asked);

    /// <summary>A window holding a prompted <see cref="TextBox"/> (a
    /// <c>ThemeManager.ResourcesChanged</c> handler from its <c>Loaded</c>)
    /// and a <see cref="TextBlock"/> bound to a <see cref="SystemParameters"/>
    /// property (a handler on <c>SystemParameters.StaticPropertyChanged</c>),
    /// shown without activation and settled, then closed, or hidden when
    /// <paramref name="hide"/>. No element has keyboard focus. Out of line,
    /// so no frame of the caller keeps the window.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static Ended ShowAndClose(bool hide = false, AccessibilityNotificationDispatcherTests.RootRequests? requests = null)
    {
        var box = new TextBox { Width = 120 };
        FieldPrompt.SetIsEnabled(box, true);
        System.Windows.Automation.AutomationProperties.SetName(box, "Field");
        var bound = new TextBlock();
        _ = bound.SetBinding(
            TextBlock.TextProperty,
            new System.Windows.Data.Binding { Path = new PropertyPath("(0)", typeof(SystemParameters).GetProperty(nameof(SystemParameters.HighContrast))!) });
        var window = new Window
        {
            Content = new StackPanel { Children = { box, bound } },
            Width = 240,
            Height = 120,
            ShowActivated = false,
            Title = "#2141 fact",
        };
        window.Show();
        PumpedDispatcher.Drain();
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        int themeBefore = ThemeHandlersOf(dispatcher);
        int systemBefore = SystemParametersHandlersOf(dispatcher);
        int asked = requests?.To(new System.Windows.Interop.WindowInteropHelper(window).Handle) ?? 0;
        if (hide)
        {
            window.Hide();
        }
        else
        {
            window.Close();
        }
        return new Ended(dispatcher, new WeakReference(window), themeBefore, systemBefore, asked);
    }

    /// <summary>A window holding a prompted <see cref="TextBox"/>, shown
    /// without activation and settled. The box's <c>Loaded</c> handler makes
    /// WPF raise <c>Loaded</c> into the window, so the runner records it.</summary>
    internal static Window ShownWithAPromptedBox(string title)
    {
        var box = new TextBox { Width = 120 };
        FieldPrompt.SetIsEnabled(box, true);
        var window = new Window { Content = box, Width = 240, Height = 120, ShowActivated = false, Title = title };
        window.Show();
        PumpedDispatcher.Drain();
        return window;
    }

    /// <summary>The handlers of <c>ThemeManager.ResourcesChanged</c> whose
    /// target belongs to <paramref name="dispatcher"/>.</summary>
    internal static int ThemeHandlersOf(Dispatcher dispatcher) =>
        HandlersOf(typeof(ThemeManager), nameof(ThemeManager.ResourcesChanged), dispatcher);

    /// <summary>The handlers of <c>SystemParameters.StaticPropertyChanged</c>
    /// whose target belongs to <paramref name="dispatcher"/>: WPF's weak-event
    /// manager of that thread, among others.</summary>
    internal static int SystemParametersHandlersOf(Dispatcher dispatcher) =>
        HandlersOf(typeof(SystemParameters), nameof(SystemParameters.StaticPropertyChanged), dispatcher);

    private static int HandlersOf(Type owner, string staticEvent, Dispatcher dispatcher)
    {
        FieldInfo? field = owner.GetField(staticEvent, BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(field is not null, $"{owner.Name}.{staticEvent} is not where the fact reads it");
        return field.GetValue(null) is Delegate handlers
            ? handlers.GetInvocationList().Count(handler => ReferenceEquals(DispatcherOf(handler.Target, 0), dispatcher))
            : 0;
    }

    /// <summary>The dispatcher a handler's target belongs to: the target's
    /// own, or that of an object it holds, two fields deep.</summary>
    private static Dispatcher? DispatcherOf(object? value, int depth)
    {
        switch (value)
        {
            case null:
                return null;
            case Dispatcher dispatcher:
                return dispatcher;
            case DispatcherObject owned:
                return owned.Dispatcher;
        }
        if (depth >= 2 || value is string || value.GetType().IsPrimitive)
        {
            return null;
        }
        for (Type? type = value.GetType(); type is not null && type != typeof(object); type = type.BaseType)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (!field.FieldType.IsValueType && DispatcherOf(field.GetValue(value), depth + 1) is { } found)
                {
                    return found;
                }
            }
        }
        return null;
    }

    /// <summary>Whether <paramref name="reference"/> is collected within five
    /// forced collections, as <c>WelcomeShellTests</c> reads its window.</summary>
    private static bool Collected(WeakReference reference)
    {
        for (int attempt = 0; attempt < 5 && reference.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        return !reference.IsAlive;
    }

    /// <summary>The automation events WPF's process-wide event map has a
    /// listener for, joined; empty when none.</summary>
    private static string ListeningEvents() =>
        string.Join("+", Enum.GetValues<System.Windows.Automation.Peers.AutomationEvents>().Where(System.Windows.Automation.Peers.AutomationPeer.ListenerExists));

    /// <summary>What <see cref="AThreadThatShowsNoWindowAtItsEndHasItsDispatcherShutDownAndNoStaticEventHoldsIt"/>
    /// reads of its thread once the thread has ended: counts, flags and the
    /// event map's listeners, and a weak reference to the window, so nothing
    /// the fact holds keeps the dispatcher while it reads the
    /// collection.</summary>
    private sealed record EndedRead(int ThemeBefore, int SystemBefore, int Asked, string Listening, bool ShutDown, int Theme, int System, WeakReference Window);

    /// <summary>Runs <see cref="ShowAndClose"/> on a fact's thread and reads
    /// what it left. Out of line, so no frame of the caller keeps the
    /// dispatcher.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static EndedRead ShowCloseAndRead()
    {
        string listening = string.Empty;
        Ended ended = StaThread.Run(() =>
        {
            listening = ListeningEvents();
            using var requests = new AccessibilityNotificationDispatcherTests.RootRequests();
            return ShowAndClose(requests: requests);
        });
        return new EndedRead(
            ended.ThemeBefore,
            ended.SystemBefore,
            ended.Asked,
            listening,
            ended.Dispatcher.HasShutdownFinished,
            ThemeHandlersOf(ended.Dispatcher),
            SystemParametersHandlersOf(ended.Dispatcher),
            ended.Window);
    }

    /// <summary>#2141: a fact's thread that shows no window at its end has its
    /// dispatcher shut down, so neither static event WPF and the app keep
    /// holds a handler of its thread, and its closed window goes to the
    /// collector. Left running, the dispatcher kept the window, its controls
    /// and all they reach alive for the rest of the process, and a late fact
    /// that forces full collections walked all of it. The same tree is built
    /// once on a throwaway thread first, so a one-off static takes that
    /// thread. A UI Automation client's proxies can hold the window, so the
    /// collection is read only where no client reached it by any route
    /// <c>LayoutItemsControlTests</c> reads: a listener before the window
    /// showed, one gained while it showed, or a request for its root.</summary>
    [Fact]
    public void AThreadThatShowsNoWindowAtItsEndHasItsDispatcherShutDownAndNoStaticEventHoldsIt()
    {
        _ = StaThread.Run(() => ShowAndClose());
        EndedRead ended = ShowCloseAndRead();
        string listeningAfter = ListeningEvents();
        _output.WriteLine($"before the close: theme handlers {ended.ThemeBefore}, SystemParameters handlers {ended.SystemBefore}; after the run: shut down {ended.ShutDown}, theme handlers {ended.Theme}, SystemParameters handlers {ended.System}; listening before '{ended.Listening}', after '{listeningAfter}', WM_GETOBJECT to the window {ended.Asked}");
        Assert.True(ended.ThemeBefore > 0, "premise: the box never subscribed to the theme manager, so the read after the run proves nothing");
        Assert.True(ended.SystemBefore > 0, "premise: the binding never subscribed to SystemParameters, so the read after the run proves nothing");
        Assert.True(ended.ShutDown, "the dispatcher of a thread that shows no window at its end was not shut down");
        Assert.Equal(0, ended.Theme);
        Assert.Equal(0, ended.System);
        if (ended.Listening.Length > 0)
        {
            Assert.Skip($"a UI Automation client listens in this process ({ended.Listening}), and its proxies can hold the window, so its collection is not read here");
        }
        if (listeningAfter.Length > 0)
        {
            Assert.Skip($"WPF's event map in this process gained a listener ({listeningAfter}) while the window showed, left by a UI Automation client whose proxies can hold the window, so its collection is not read here");
        }
        if (ended.Asked > 0)
        {
            Assert.Skip($"a desktop UI Automation client asked the window for its automation root ({ended.Asked} WM_GETOBJECT), and its proxies can hold the window, so its collection is not read here");
        }
        Assert.True(Collected(ended.Window), "the closed window is still alive after its thread ended");
    }

    /// <summary>#2141: a thread whose focused box registered a text store
    /// ends with no failure and its dispatcher shut down. WPF's shutdown
    /// detaches the stores itself; one taken off the hook first fails the
    /// shutdown with a NullReferenceException. The box registers a store
    /// only where it takes keyboard focus and the session loads text
    /// services for it, so where either is missing the fact skips, saying
    /// which.</summary>
    [Fact]
    public void AThreadWhoseFocusedTextBoxIsClosedEndsWithoutAFailure()
    {
        System.Collections.ICollection? stores = null;
        int before = 0;
        bool focused = false;
        Dispatcher dispatcher = StaThread.Run(() =>
        {
            var box = new TextBox { Width = 120 };
            var window = new Window { Content = box, Width = 240, Height = 120, Title = "#2141 focused box" };
            window.Show();
            _ = window.Activate();
            _ = box.Focus();
            PumpedDispatcher.Drain();
            focused = box.IsKeyboardFocused;
            stores = StaThread.TextStoresOfThisThread();
            before = stores?.Count ?? 0;
            window.Close();
            return Dispatcher.CurrentDispatcher;
        });
        _output.WriteLine($"text stores before the close {before}, after the run {stores?.Count}; keyboard focus {focused}; shut down {dispatcher.HasShutdownFinished}");
        Assert.True(dispatcher.HasShutdownFinished, "the dispatcher of a thread that shows no window at its end was not shut down");
        if (!focused)
        {
            Assert.Skip("the box did not take keyboard focus (this session refused the window the foreground), so it registered no text store and the shutdown had none to detach");
        }
        if (before == 0)
        {
            Assert.Skip("the focused box registered no text store: this session loads no text services for it, so the shutdown had none to detach");
        }
    }

    /// <summary>#2141: a thread that still shows a window at its end keeps its
    /// dispatcher running, so the window, and the foreground with it, stays
    /// where it was until the thread ends (the runner's remarks).</summary>
    [Fact]
    public void AThreadThatStillShowsAWindowAtItsEndKeepsItsDispatcherRunning()
    {
        (Dispatcher dispatcher, Window window) = StaThread.Run(() =>
        {
            var shown = new Window { Width = 200, Height = 100, ShowActivated = false, Title = "#2141 shown" };
            shown.Show();
            PumpedDispatcher.Drain();
            return (Dispatcher.CurrentDispatcher, shown);
        });
        Assert.False(dispatcher.HasShutdownStarted, "the dispatcher of a thread that still shows a window was shut down");
        GC.KeepAlive(window);
    }

    /// <summary>#2141: a thread that hides its window instead of closing it
    /// shows none at its end, so the runner closes the window, pumps until it
    /// has unloaded, and shuts the dispatcher down: no theme handler of the
    /// thread is left.</summary>
    [Fact]
    public void AThreadThatLeavesAHiddenWindowHasItClosedAndItsDispatcherShutDown()
    {
        Ended ended = StaThread.Run(() => ShowAndClose(hide: true));
        int theme = ThemeHandlersOf(ended.Dispatcher);
        _output.WriteLine($"theme handlers before the hide {ended.ThemeBefore}, after the run {theme}; shut down {ended.Dispatcher.HasShutdownFinished}");
        Assert.True(ended.ThemeBefore > 0, "premise: the box never subscribed to the theme manager, so the read after the run proves nothing");
        Assert.True(ended.Dispatcher.HasShutdownFinished, "the dispatcher of a thread that left a hidden window was not shut down");
        Assert.Equal(0, theme);
    }

    /// <summary>#2141: a body that never touches WPF ends with no dispatcher:
    /// the runner's step reads the thread's dispatcher without making
    /// one.</summary>
    [Fact]
    public void ABodyThatNeverTouchesWpfEndsWithNoDispatcher()
    {
        Thread thread = StaThread.Run(() => Thread.CurrentThread);
        Assert.Null(Dispatcher.FromThread(thread));
    }

    /// <summary>#2141: a body that passes its bound is left as today. It
    /// records its thread, closes a window, so the step would have an
    /// <c>Unloaded</c> to pump, and waits without pumping until the runner's
    /// hook at its bound has run. The hook waits for the thread to end, so
    /// the step runs after the runner noted the timeout and before it asks
    /// for the stack or shuts the dispatcher down; the shutdown never
    /// starts.</summary>
    [Fact]
    public void ABodyThatPassesItsBoundIsLeftAsToday()
    {
        Dispatcher? dispatcher = null;
        Thread? thread = null;
        bool endedAtTheBound = false;
        using var bound = new ManualResetEventSlim(false);
        StaThread.AfterBoundForTests = () =>
        {
            bound.Set();
            endedAtTheBound = Volatile.Read(ref thread) is { } running && running.Join(TimeSpan.FromSeconds(30));
        };
        Xunit.Sdk.XunitException timedOut = Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
            () =>
            {
                // The thread first, so the hook can wait for it however long the
                // window takes.
                Volatile.Write(ref thread, Thread.CurrentThread);
                Volatile.Write(ref dispatcher, ShowAndClose().Dispatcher);
                Assert.True(bound.Wait(TimeSpan.FromSeconds(30)), "the bound never passed");
            },
            TimeSpan.FromSeconds(5),
            "the body outlived its bound"));
        Assert.True(endedAtTheBound, "premise: the body's thread did not end inside the runner's hook at the bound");
        Assert.Contains("the body unwound", timedOut.Message, StringComparison.Ordinal);
        Assert.False(dispatcher!.HasShutdownStarted, "the step shut down the dispatcher of a body that passed its bound");
    }

    /// <summary>#2141: a body that closes a window and shuts its own
    /// dispatcher down at once is left alone: the step never pumps a
    /// dispatcher whose shutdown has started.</summary>
    [Fact]
    public void ABodyThatShutsItsDispatcherDownIsLeftAlone()
    {
        Dispatcher dispatcher = StaThread.Run(() =>
        {
            Ended closed = ShowAndClose();
            closed.Dispatcher.InvokeShutdown();
            return closed.Dispatcher;
        });
        Assert.True(dispatcher.HasShutdownFinished);
    }

    /// <summary>#2141: a thread that showed an empty window and then filled
    /// it, as <c>FontPackagingTests</c> does, has the content's
    /// <c>Unloaded</c> run before its shutdown. WPF raised no <c>Loaded</c>
    /// into the window when it showed, so the runner never recorded it, and
    /// the step's first drain is what runs the content's
    /// <c>Unloaded</c>.</summary>
    [Fact]
    public void AThreadThatFilledAShownWindowHasItsContentUnloadedBeforeItsShutdown()
    {
        int recorded = -1;
        int themeBefore = -1;
        Dispatcher dispatcher = StaThread.Run(() =>
        {
            var window = new Window { Width = 240, Height = 120, ShowActivated = false, Title = "#2141 filled" };
            window.Show();
            PumpedDispatcher.Drain();
            var box = new TextBox { Width = 120 };
            FieldPrompt.SetIsEnabled(box, true);
            window.Content = box;
            window.UpdateLayout();
            PumpedDispatcher.Drain();
            recorded = StaThread.WindowsThisThreadLoaded();
            themeBefore = ThemeHandlersOf(Dispatcher.CurrentDispatcher);
            window.Close();
            return Dispatcher.CurrentDispatcher;
        });
        int theme = ThemeHandlersOf(dispatcher);
        _output.WriteLine($"windows the runner recorded {recorded}; theme handlers before the close {themeBefore}, after the run {theme}; shut down {dispatcher.HasShutdownFinished}");
        Assert.True(themeBefore > 0, "premise: the box never subscribed to the theme manager, so the read after the run proves nothing");
        Assert.True(dispatcher.HasShutdownFinished, "the dispatcher of a thread that filled a shown window was not shut down");
        Assert.Equal(0, theme);
    }

    private sealed record IdleClose(int Recorded, int ThemeBefore, bool Closed, bool LoadedAfter, int ThemeAfter);

    /// <summary>#2141: the runner's shared pump ends when no window its thread
    /// loaded is still loaded, not after a count. The window's <c>Close</c>
    /// is posted at <see cref="DispatcherPriority.ApplicationIdle"/>, below
    /// the first drain's <see cref="DispatcherPriority.Background"/>
    /// operation, so only the pump's frame after the drain runs it. Where the
    /// pump did not run it, the body closes the window itself, so no shown
    /// window outlives the fact.</summary>
    [Fact]
    public void TheSharedPumpEndsOnlyWhenAWindowClosedAtIdleHasUnloaded()
    {
        IdleClose seen = StaThread.Run(() =>
        {
            Window window = ShownWithAPromptedBox("#2141 idle close");
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            int recorded = StaThread.WindowsThisThreadLoaded();
            int themeBefore = ThemeHandlersOf(Dispatcher.CurrentDispatcher);
            _ = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(window.Close));
            _ = StaThread.LetClosedWindowsUnload(PumpedDispatcher.DrainBound);
            var after = new IdleClose(recorded, themeBefore, closed, window.IsLoaded, ThemeHandlersOf(Dispatcher.CurrentDispatcher));
            if (!closed)
            {
                window.Close();
            }
            return after;
        });
        _output.WriteLine($"windows recorded {seen.Recorded}, theme handlers before {seen.ThemeBefore}; after the pump: closed {seen.Closed}, loaded {seen.LoadedAfter}, theme handlers {seen.ThemeAfter}");
        Assert.Equal(1, seen.Recorded);
        Assert.True(seen.ThemeBefore > 0, "premise: the box never subscribed to the theme manager, so the read after the pump proves nothing");
        Assert.True(seen.Closed, "the Close posted at ApplicationIdle did not run inside the pump");
        Assert.False(seen.LoadedAfter, "the window was still loaded after the pump");
        Assert.Equal(0, seen.ThemeAfter);
    }

    /// <summary>#2141: a body that ends with less than
    /// <see cref="StaThread.StepFloor"/> of its bound left is left as today,
    /// so a short step can never fail a body that ended near its bound. The
    /// same body with the default bound is shut down, so the one left running
    /// is the floor's doing.</summary>
    [Fact]
    public void ABodyThatEndsWithLessThanTheStepsFloorLeftIsLeftAsToday()
    {
        Dispatcher shut = StaThread.Run(() => Dispatcher.CurrentDispatcher);
        Dispatcher left = StaThread.Run(() => Dispatcher.CurrentDispatcher, StaThread.StepFloor - TimeSpan.FromSeconds(0.5));
        Assert.True(shut.HasShutdownFinished, "premise: a thread with a dispatcher and no window was not shut down with the default bound");
        Assert.False(left.HasShutdownStarted, "the step shut down a thread whose body ended with less than its floor left");
    }

    /// <summary>#2141: a body that fails keeps its own failure when the step
    /// fails too. The body leaves an operation queued that throws when the
    /// step's drain runs it, and then throws itself: the fact's exception is
    /// the body's, and the step's is written to the fact's output.</summary>
    [Fact]
    public void ABodyThatFailsKeepsItsOwnFailureWhenTheStepsDrainThrows()
    {
        bool ran = false;
        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => StaThread.Run(() =>
        {
            _ = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                ran = true;
                throw new FormatException("#2141: queued work that throws when the step's drain runs it");
            }));
            throw new InvalidOperationException("the body's own failure");
        }));
        Assert.True(ran, "premise: the step's drain never ran the queued operation, so there was no failure of the step to drop");
        Assert.Equal("the body's own failure", thrown.Message);
        Assert.Contains(
            "StaThread's end-of-thread step (#2141) failed after the body had failed, so the body's failure stands",
            TestContext.Current.TestOutputHelper?.Output ?? string.Empty,
            StringComparison.Ordinal);
    }

    /// <summary>#2141: the shared pump also ends when a window raises no
    /// <c>Unloaded</c> as it closes, on the read it makes each time the
    /// dispatcher goes idle. The window is recorded while a <c>Loaded</c>
    /// handler of its own makes WPF raise <c>Loaded</c> into it. With that
    /// handler removed its tree has none (the premise, read from WPF's own
    /// flag), so the <c>Close</c> posted at
    /// <see cref="DispatcherPriority.ApplicationIdle"/> unloads it with no
    /// <c>Unloaded</c> raised: its <c>IsLoaded</c> turns false only because
    /// its presentation source goes. Taking a box with a handler out of a
    /// window does not do it: WPF leaves its flag set on the box's former
    /// ancestors, and the window's close still raises
    /// <c>Unloaded</c>.</summary>
    [Fact]
    public void TheSharedPumpEndsWhenAWindowClosedAtIdleRaisesNoUnloaded()
    {
        PropertyInfo subtree = typeof(FrameworkElement).GetProperty("SubtreeHasLoadedChangeHandler", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("FrameworkElement.SubtreeHasLoadedChangeHandler is not where the fact reads it");
        (int recorded, bool handlerLeft, bool closed, bool loadedAfter) = StaThread.Run(() =>
        {
            var window = new Window { Width = 240, Height = 120, ShowActivated = false, Title = "#2141 idle close, no Unloaded" };
            RoutedEventHandler loaded = (_, _) => { };
            window.Loaded += loaded;
            window.Show();
            PumpedDispatcher.Drain();
            window.Loaded -= loaded;
            bool handlerLeft = (bool)subtree.GetValue(window)!;
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            int recorded = StaThread.WindowsThisThreadLoaded();
            _ = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(window.Close));
            _ = StaThread.LetClosedWindowsUnload(PumpedDispatcher.DrainBound);
            var after = (recorded, handlerLeft, closed, window.IsLoaded);
            if (!closed)
            {
                window.Close();
            }
            return after;
        });
        _output.WriteLine($"windows recorded {recorded}; a Loaded or Unloaded handler left in the window's tree once its own was removed: {handlerLeft}; after the pump: closed {closed}, loaded {loadedAfter}");
        Assert.Equal(1, recorded);
        Assert.False(handlerLeft, "premise: the window's tree still has a Loaded or Unloaded handler, so its close raises Unloaded and the fact does not read the idle wake");
        Assert.True(closed, "the Close posted at ApplicationIdle did not run inside the pump");
        Assert.False(loadedAfter, "the window was still loaded after the pump");
    }

    /// <summary>#2141: a thread whose remaining work shows a window as the
    /// step drains it is left as today, like one that shows a window at its
    /// end: the step reads the shown windows again after its first drain,
    /// so it never shuts down a thread that shows one then. The body posts
    /// the window's <c>Show</c> at <see cref="DispatcherPriority.Background"/>
    /// and returns.</summary>
    [Fact]
    public void AThreadWhoseQueuedWorkShowsAWindowIsLeftAsToday()
    {
        bool shown = false;
        (Dispatcher dispatcher, Window window) = StaThread.Run(() =>
        {
            var late = new Window { Width = 200, Height = 100, ShowActivated = false, Title = "#2141 shown by queued work" };
            late.IsVisibleChanged += (_, change) => shown |= (bool)change.NewValue;
            _ = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(late.Show));
            return (Dispatcher.CurrentDispatcher, late);
        });
        Assert.True(shown, "premise: the step's drain never ran the queued Show");
        Assert.False(dispatcher.HasShutdownStarted, "the step shut down a thread whose queued work showed a window as it drained");
        GC.KeepAlive(window);
    }

    /// <summary>#2141: the step's bound is what is left of the body's bound,
    /// counted from the body's start, less <see cref="StaThread.StepMargin"/>,
    /// so a step that runs to its bound still ends inside the runner's. The
    /// body reads how much of its bound it has had on each side of its read
    /// of the step's bound, so the bound lies between the two it
    /// implies.</summary>
    [Fact]
    public void TheStepsBoundIsWhatIsLeftOfTheBodysBoundLessItsMargin()
    {
        TimeSpan limit = TimeSpan.FromSeconds(20);
        (TimeSpan before, TimeSpan? bound, TimeSpan after) = StaThread.Run(
            () => (StaThread.BodyTimeSoFarForTests(), StaThread.StepBound(), StaThread.BodyTimeSoFarForTests()),
            limit);
        _output.WriteLine($"the body had had {before.TotalMilliseconds:0.###} ms of its bound before the read and {after.TotalMilliseconds:0.###} ms after it; the step's bound {bound?.TotalMilliseconds:0.###} ms");
        Assert.True(before > TimeSpan.Zero, "premise: the body's time so far read zero on the body's first line");
        Assert.NotNull(bound);
        Assert.InRange(bound.Value, limit - StaThread.StepMargin - after, limit - StaThread.StepMargin - before);
    }

    /// <summary>#2141: the shared pump ends at its bound while a closed window
    /// stays loaded: its watchdog ends the frame, and it throws a
    /// <see cref="TimeoutException"/> naming the window. The body hides a
    /// window whose <c>Closing</c> handler refuses the close, so the pump's
    /// close leaves it loaded; it then lets the close through itself, so no
    /// window outlives the fact. The pump is handed 3 s: its close and its
    /// drain come before the frame, so a short stall in either cannot spend
    /// the bound before the watchdog is reached.</summary>
    [Fact]
    public void TheSharedPumpEndsAtItsBoundWhileAClosedWindowStaysLoaded()
    {
        (int recorded, Exception? thrown, bool loadedAtTheBound) = StaThread.Run(
            () =>
            {
                Window window = ShownWithAPromptedBox("#2141 refuses its close");
                System.ComponentModel.CancelEventHandler refuse = (_, closing) => closing.Cancel = true;
                window.Closing += refuse;
                window.Hide();
                int recorded = StaThread.WindowsThisThreadLoaded();
                Exception? thrown = Record.Exception(() => { _ = StaThread.LetClosedWindowsUnload(TimeSpan.FromSeconds(3)); });
                bool loaded = window.IsLoaded;
                window.Closing -= refuse;
                window.Close();
                PumpedDispatcher.Drain();
                return (recorded, thrown, loaded);
            },
            TimeSpan.FromSeconds(20));
        Assert.Equal(1, recorded);
        Assert.True(loadedAtTheBound, "premise: the window whose close was refused was no longer loaded at the pump's bound");
        TimeoutException timeout = Assert.IsType<TimeoutException>(thrown);
        Assert.Contains("1 window(s) this thread loaded were still loaded", timeout.Message, StringComparison.Ordinal);
    }

    /// <summary>#2141: the shared pump counts the closes of the hidden windows
    /// against its bound: closes that take all of it end the pump with a
    /// <see cref="TimeoutException"/> before its drain. The body hides a
    /// window whose close takes longer than the bound it hands the pump.
    /// What a drain after shorter closes is handed is the next fact's.</summary>
    [Fact]
    public void TheSharedPumpCountsTheClosesOfItsHiddenWindowsAgainstItsBound()
    {
        (bool closed, Exception? thrown) = StaThread.Run(() =>
        {
            Window window = ShownWithAPromptedBox("#2141 slow close");
            bool closed = false;
            window.Closing += (_, _) => Thread.Sleep(1500);
            window.Closed += (_, _) => closed = true;
            window.Hide();
            Exception? thrown = Record.Exception(() => { _ = StaThread.LetClosedWindowsUnload(TimeSpan.FromSeconds(1)); });
            PumpedDispatcher.Drain();
            return (closed, thrown);
        });
        Assert.True(closed, "premise: the pump did not close the hidden window");
        TimeoutException timeout = Assert.IsType<TimeoutException>(thrown);
        Assert.Contains("closing the thread's hidden windows took all of the pump's bound", timeout.Message, StringComparison.Ordinal);
    }

    /// <summary>#2141: the shared pump's drain is handed only what the closes
    /// of the hidden windows left of its bound. The body hides a window whose
    /// close takes 1.5 s of a 4 s bound and, from that close, queues work that
    /// holds the thread for 3.2 s: a drain handed what was left (2.5 s at
    /// most) passes its bound before that work ends, fails, and names the
    /// bound it was handed. A drain handed the whole 4 s would see its frame
    /// run after the work, and the pump would end with no failure.</summary>
    [Fact]
    public void TheSharedPumpsDrainIsHandedWhatTheClosesLeftOfItsBound()
    {
        Exception? thrown = StaThread.Run(() =>
        {
            Window window = ShownWithAPromptedBox("#2141 part of the bound");
            Dispatcher dispatcher = window.Dispatcher;
            window.Closing += (_, _) =>
            {
                Thread.Sleep(1500);
                _ = dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => Thread.Sleep(3200)));
            };
            window.Hide();
            Exception? thrown = Record.Exception(() => { _ = StaThread.LetClosedWindowsUnload(TimeSpan.FromSeconds(4)); });
            PumpedDispatcher.Drain();
            return thrown;
        });
        TimeoutException timeout = Assert.IsType<TimeoutException>(thrown);
        Match named = Regex.Match(timeout.Message, @"did not run a background frame within (\d+(?:\.\d+)?) s", RegexOptions.CultureInvariant);
        Assert.True(named.Success, $"the pump failed, but not in its drain: {timeout.Message}");
        double handed = double.Parse(named.Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(handed <= 3, $"the drain was handed {handed} s of the pump's 4 s bound after closes that took 1.5 s of it");
    }

    /// <summary>#2141: the window class handlers are registered in a run of
    /// their own, on a thread no fact's body runs on, and that run's
    /// dispatcher is shut down by its end. Registered on a fact's thread, the
    /// static initializers they run would give a body that never touches WPF
    /// a dispatcher, when that body is the first of its test host. Which run
    /// is first is not up to this fact, so it reads what the registration
    /// left.</summary>
    [Fact]
    public void TheWindowClassHandlersAreRegisteredInARunOfTheirOwn()
    {
        _ = StaThread.Run(() => true);
        (string? thread, bool shutDown) = StaThread.RegistrationForTests;
        Assert.Equal(StaThread.RegistrationThreadName, thread);
        Assert.True(shutDown, "the registration's run left its dispatcher running");
    }

    /// <summary>#1603: a body that does not pump gives no stack, so with a
    /// dump folder named (CI's app job names its results folder) the timeout
    /// writes a dump of the process there and says where. #1641: the dump is
    /// the runtime's createdump's, taken from outside the process, of THIS
    /// process: it lists the timed-out body's thread with its stack. A dump
    /// the process took of itself came out partial on CI (2 MB, error
    /// 0x80070057). The real createdump writes a normal dump here: a full
    /// one of the test host mid-suite was 4.7 GB and 12.5 s on CI, on every
    /// run. Production's <c>--full</c> is pinned by the command fact below,
    /// and #1644's probe read CI's full dumps with <c>clrstack -all</c>.</summary>
    [Fact]
    public void ATimedOutBodyThatDoesNotPumpLeavesADumpOfThisProcessWhereTheFolderSays()
    {
        // Under CI's own dump folder when it names one (the runner's work
        // folder, so a failing fact's dump is uploaded as its evidence).
        string folder = Path.Combine(
            Environment.GetEnvironmentVariable("SLATE_STA_DUMP_DIR") ?? Path.GetTempPath(), $"sta-dump-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        StaThread.DumpDirectory = folder;
        StaThread.DumpKindForTests = "normal";
        uint bodyThread = 0;
        bool passed = false;
        var over = new Flag();
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Xunit.Sdk.XunitException timedOut;
            try
            {
                timedOut = Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
                    () =>
                    {
                        Volatile.Write(ref bodyThread, GetCurrentThreadId());
                        // Alive until the dump is on disk: createdump suspends
                        // this thread for the whole write, so a length is seen
                        // only once the write has ended. #1955 6910851194 (3):
                        // the fact's flag, never a clock of the body's own,
                        // ends a body whose dump never comes, so a runner that
                        // starts late still finds it running.
                        SleepUntil(() => over.IsRaised
                            || Directory.EnumerateFiles(folder, "*.dmp").Any(file => new FileInfo(file).Length > 0));
                    },
                    TimeSpan.FromMilliseconds(200),
                    "the body waited for its dump",
                    unwindGrace: TimeSpan.FromSeconds(90)));
            }
            finally
            {
                over.Raise();
            }

            // The message first: a write that fails says why (CI on 3d4aa90d
            // failed here with an empty folder and no message to read).
            Assert.Contains("A normal dump of the test process is at ", timedOut.Message, StringComparison.Ordinal);
            string dump = Assert.Single(Directory.GetFiles(folder, "*.dmp"));
            Assert.Contains($"A normal dump of the test process is at {dump} (", timedOut.Message, StringComparison.Ordinal);
            Assert.Contains(" MB private", timedOut.Message, StringComparison.Ordinal);
            _output.WriteLine($"{new FileInfo(dump).Length} bytes in {clock.Elapsed.TotalSeconds:0.0} s:{timedOut.Message}");
            Minidump read = Minidump.Read(dump);
            Assert.True(
                read.ThreadStacks.TryGetValue(Volatile.Read(ref bodyThread), out uint stack) && stack > 0,
                $"the dump lists the body's thread {bodyThread} with its stack: it is this process's");
            passed = true;
        }
        finally
        {
            StaThread.DumpKindForTests = null;
            if (passed)
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    /// <summary>#1641: the dumper is a process of its own, the runtime's
    /// createdump, started directly (it dumps the process that started it,
    /// so a shell between them would be dumped instead) with a full dump
    /// into the folder.</summary>
    [Fact]
    public void TheDumpIsTheRuntimesCreatedumpStartedByThisProcess()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"sta-dump-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        StaThread.DumpDirectory = folder;
        System.Diagnostics.ProcessStartInfo? started = null;
        StaThread.RunDumperForTests = start =>
        {
            started = start;
            File.WriteAllBytes(start.ArgumentList[2], "MDMP"u8.ToArray());
            return (0, string.Empty);
        };
        try
        {
            Xunit.Sdk.XunitException timedOut = TimeOutASleepingBody();

            Assert.NotNull(started);
            Assert.Equal(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "createdump.exe"), started.FileName);
            Assert.True(File.Exists(started.FileName), "createdump ships with the runtime");
            Assert.False(started.UseShellExecute);
            Assert.True(started.CreateNoWindow);
            string dump = Assert.Single(Directory.GetFiles(folder, "*.dmp"));
            Assert.Equal(new[] { "--full", "--name", dump }, started.ArgumentList);
            Assert.Contains($"A full dump of the test process is at {dump} (", timedOut.Message, StringComparison.Ordinal);
        }
        finally
        {
            StaThread.RunDumperForTests = null;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>createdump reads % as a specifier (%p, %e, %h, %t): a folder
    /// with one in its name reaches it doubled.</summary>
    [Fact]
    public void APercentInTheDumpFolderReachesCreatedumpDoubled()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"sta-dump-100%-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        StaThread.DumpDirectory = folder;
        string? named = null;
        StaThread.RunDumperForTests = start =>
        {
            named = start.ArgumentList[2];
            return (1, "[createdump] not run");
        };
        try
        {
            _ = TimeOutASleepingBody();

            Assert.NotNull(named);
            Assert.StartsWith(Path.Combine(Path.GetTempPath(), "sta-dump-100%%-"), named, StringComparison.Ordinal);
        }
        finally
        {
            StaThread.RunDumperForTests = null;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>createdump opens the dump through an ANSI path: a folder that
    /// is not ASCII is refused in words, and createdump is never started.</summary>
    [Fact]
    public void ANonAsciiDumpFolderIsRefusedInWords()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"sta-dump-é-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        StaThread.DumpDirectory = folder;
        bool started = false;
        StaThread.RunDumperForTests = _ =>
        {
            started = true;
            return (0, string.Empty);
        };
        try
        {
            Xunit.Sdk.XunitException timedOut = TimeOutASleepingBody();

            Assert.False(started, "createdump was started on a path it cannot open");
            Assert.Contains("No dump was written: createdump needs an ASCII path, and ", timedOut.Message, StringComparison.Ordinal);
        }
        finally
        {
            StaThread.RunDumperForTests = null;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A createdump that fails after writing part of the dump: the
    /// file is kept and named, with its exit code and what it said.</summary>
    [Fact]
    public void ADumpCreatedumpReportsAsFailedIsKeptAndNamed()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"sta-dump-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        StaThread.DumpDirectory = folder;
        StaThread.RunDumperForTests = start =>
        {
            File.WriteAllBytes(start.ArgumentList[2], "MDMP"u8.ToArray());
            return (-1, "[createdump] MiniDumpWriteDump - Only part of a ReadProcessMemory request was completed. (0x8007012b)");
        };
        try
        {
            Xunit.Sdk.XunitException timedOut = TimeOutASleepingBody();

            string dump = Assert.Single(Directory.GetFiles(folder, "*.dmp"));
            Assert.Contains($"A partial dump of the test process is at {dump} (4 bytes, ", timedOut.Message, StringComparison.Ordinal);
            Assert.Contains(
                " MB private; createdump exited -1: [createdump] MiniDumpWriteDump - Only part of a ReadProcessMemory request was completed. (0x8007012b)).",
                timedOut.Message,
                StringComparison.Ordinal);
        }
        finally
        {
            StaThread.RunDumperForTests = null;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A createdump that fails without writing says so, with its
    /// exit code and what it said, and leaves no file.</summary>
    [Fact]
    public void ACreatedumpThatWritesNothingIsNamedWithWhatItSaid()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"sta-dump-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        StaThread.DumpDirectory = folder;
        StaThread.RunDumperForTests = _ => (-1, "[createdump] The pid argument is no longer supported");
        try
        {
            Xunit.Sdk.XunitException timedOut = TimeOutASleepingBody();

            Assert.Empty(Directory.GetFiles(folder, "*.dmp"));
            Assert.Contains(
                "No dump was written: createdump exited -1: [createdump] The pid argument is no longer supported.",
                timedOut.Message,
                StringComparison.Ordinal);
        }
        finally
        {
            StaThread.RunDumperForTests = null;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A createdump that runs past its bound is stopped, and the
    /// timeout says so rather than waiting on it.</summary>
    [Fact]
    public void ACreatedumpPastItsBoundIsStoppedAndNamed()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"sta-dump-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        StaThread.DumpDirectory = folder;
        StaThread.RunDumperForTests = _ => (null, string.Empty);
        try
        {
            Xunit.Sdk.XunitException timedOut = TimeOutASleepingBody();

            Assert.Contains(
                $"No dump was written: createdump ran past its {StaThread.DumpBound.TotalSeconds:0} s bound and was stopped.",
                timedOut.Message,
                StringComparison.Ordinal);
        }
        finally
        {
            StaThread.RunDumperForTests = null;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The dump's file name and the sentences that name it are
    /// written in the invariant culture, as the rest of the message is. Under
    /// a culture with the Thai Buddhist calendar and a minus sign that is not
    /// ASCII, the name carries the Gregorian year and createdump's exit code
    /// reads -1.</summary>
    [Fact]
    public void ADumpsNameAndCreatedumpsExitCodeAreWrittenInTheInvariantCulture()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"sta-dump-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        StaThread.DumpDirectory = folder;
        StaThread.RunDumperForTests = start =>
        {
            File.WriteAllBytes(start.ArgumentList[2], "MDMP"u8.ToArray());
            return (-1, "[createdump] the write was refused");
        };
        // th-TH's calendar is the Thai Buddhist one under NLS and ICU alike.
        // Its minus sign is set here: only ICU's sv-SE carries U+2212.
        var thai = (CultureInfo)CultureInfo.GetCultureInfo("th-TH").Clone();
        thai.NumberFormat.NegativeSign = "\u2212";
        CultureInfo culture = CultureInfo.CurrentCulture;
        int before = DateTime.UtcNow.Year;
        Xunit.Sdk.XunitException timedOut;
        try
        {
            CultureInfo.CurrentCulture = thai;
            Assert.NotEqual(
                before.ToString(CultureInfo.InvariantCulture),
                DateTime.UtcNow.ToString("yyyy", CultureInfo.CurrentCulture));
            timedOut = TimeOutASleepingBody();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            StaThread.RunDumperForTests = null;
        }
        int after = DateTime.UtcNow.Year;
        try
        {
            string dump = Assert.Single(Directory.GetFiles(folder, "*.dmp"));
            Match stamp = Regex.Match(Path.GetFileName(dump), @"^sta-fact-\d+-(\d{4})\d{4}T\d{6}\.dmp$");
            Assert.True(stamp.Success, $"the dump's name does not read as its thread and a date: {dump}");
            Assert.InRange(int.Parse(stamp.Groups[1].Value, CultureInfo.InvariantCulture), before, after);
            Assert.Contains("; createdump exited -1: [createdump] the write was refused).", timedOut.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Time out a body that has no dispatcher and only sleeps. It
    /// has no deadline of its own (<see cref="SleepUntilTimedOut"/>): a body
    /// that left after 600 ms had left before a runner 400 ms late began its
    /// 200 ms wait, and the witness then had no timeout to read.</summary>
    private static Xunit.Sdk.XunitException TimeOutASleepingBody(Action? thenTheRunnerIsLate = null)
    {
        var over = new Flag();
        // The bound starts once the body runs (and after
        // thenTheRunnerIsLate, a witness's planted delay): a thread that
        // first ran late would otherwise have nothing for the timeout to read.
        using var started = new ManualResetEventSlim(false);
        StaThread.AfterStartForTests = () =>
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(30)), "the body never started");
            thenTheRunnerIsLate?.Invoke();
        };
        try
        {
            return Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
                () =>
                {
                    started.Set();
                    SleepUntilTimedOut(over);
                },
                TimeSpan.FromMilliseconds(200),
                "the body only slept",
                unwindGrace: TimeSpan.FromSeconds(10)));
        }
        finally
        {
            StaThread.AfterStartForTests = null;
            over.Raise();
        }
    }

    /// <summary>A flag one thread raises and others read. A witness's body
    /// waits on flags, never on a clock: one its fact raises in a
    /// <c>finally</c> once <see cref="StaThread.Run(Action, TimeSpan?, string?, TimeSpan?)"/>
    /// has returned or thrown, so the body cannot outlive its fact, and
    /// where it should leave sooner, one the runner's own step raises. It
    /// holds nothing to dispose, so a body that reads it late reads a field.</summary>
    private sealed class Flag
    {
        private volatile bool _raised;

        internal bool IsRaised => _raised;

        internal void Raise() => _raised = true;
    }

    /// <summary>What a witness's body with no dispatcher does once it is set
    /// up: sleep, never pumping, until its run has timed out or its fact is
    /// <paramref name="over"/>. The runner cancels the token after the
    /// timeout's stack, reading and dump are taken, so the body is running
    /// when its bound passes however late the runner is, and it unwinds at
    /// once after.</summary>
    private static void SleepUntilTimedOut(Flag over) => SleepUntil(() => StaThread.TimedOut || over.IsRaised);

    /// <summary>Sleep in short steps, never pumping, until
    /// <paramref name="released"/>. There is no limit: what ends the wait is
    /// the runner or the fact, never the body's own clock.</summary>
    private static void SleepUntil(Func<bool> released)
    {
        while (!released())
        {
            Thread.Sleep(5);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    /// <summary>The processor time the calling thread has used, kernel and
    /// user together.</summary>
    private static TimeSpan ProcessorTimeOfThisThread() =>
        GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user)
            ? TimeSpan.FromTicks(kernel + user)
            : throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

    /// <summary>What a fact reads from a minidump (MINIDUMP_HEADER, then one
    /// MINIDUMP_DIRECTORY per stream): each listed thread's stack size, by
    /// its OS id (ThreadListStream, 3).</summary>
    private sealed record Minidump(IReadOnlyDictionary<uint, uint> ThreadStacks)
    {
        public static Minidump Read(string path)
        {
            using FileStream stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            Assert.Equal("MDMP", System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4)));
            _ = reader.ReadUInt32();
            uint streams = reader.ReadUInt32();
            uint directory = reader.ReadUInt32();
            var threads = new Dictionary<uint, uint>();
            for (uint index = 0; index < streams; index++)
            {
                stream.Position = directory + (index * 12L);
                uint type = reader.ReadUInt32();
                _ = reader.ReadUInt32();
                uint rva = reader.ReadUInt32();
                if (type != 3)
                {
                    continue;
                }
                // MINIDUMP_THREAD, 48 bytes: id, suspend count, priority
                // class, priority, TEB, then the stack's descriptor (start,
                // then its size at +32).
                stream.Position = rva;
                uint count = reader.ReadUInt32();
                for (uint thread = 0; thread < count; thread++)
                {
                    long entry = rva + 4 + (thread * 48L);
                    stream.Position = entry;
                    uint id = reader.ReadUInt32();
                    stream.Position = entry + 32;
                    threads[id] = reader.ReadUInt32();
                }
            }
            return new Minidump(threads);
        }
    }

    /// <summary>With no folder named, nothing is written and the message
    /// says nothing of a dump.</summary>
    [Fact]
    public void WithNoDumpFolderATimeoutWritesNoDump()
    {
        Xunit.Sdk.XunitException timedOut = TimeOutASleepingBody();

        Assert.DoesNotContain("dump", timedOut.Message, StringComparison.Ordinal);
    }

    /// <summary>The body neither pumps nor returns before its bound, so the
    /// shutdown the runner asks for never runs; it returns inside the grace,
    /// and its thread's classes — a dispatcher's and a visual's at least —
    /// are unregistered before the timeout is reported. The body stays until
    /// the runner has asked its dispatcher for its stack
    /// (<see cref="TimeOutABodyThatDoesNotPump"/>), where it once slept for
    /// 800 ms and could be gone before a late runner's bound had passed.</summary>
    [Fact]
    public void ABodyThatTimesOutAndThenUnwindsLeavesNoWindowClassBehind()
    {
        string? name = null;
        int registered = 0;
        Xunit.Sdk.XunitException timedOut = TimeOutABodyThatDoesNotPump(onItsThread: () =>
        {
            name = Thread.CurrentThread.Name;
            _ = new Border { Visibility = Visibility.Collapsed };
            registered = WindowClasses.RegisteredFor(name!).Count;
        });

        Assert.Contains("the body unwound", timedOut.Message, StringComparison.Ordinal);
        Assert.Contains("did not pump its dispatcher", timedOut.Message, StringComparison.Ordinal);
        Assert.NotNull(name);
        Assert.True(registered >= 2, $"premise: the body's thread registered {registered} WPF classes, expected a dispatcher's and a visual's");
        Assert.Empty(WindowClasses.RegisteredFor(name));
    }

    /// <summary>#1603: a body that is still pumping when its bound passes —
    /// a rescan's wait loop, say — has its stack taken on its own dispatcher,
    /// so the timeout names where it waits.</summary>
    [Fact]
    public void ATimedOutBodyThatStillPumpsReportsWhereItWaits()
    {
        Xunit.Sdk.XunitException timedOut = TimeOutABodyThatKeepsPumping();

        Assert.Contains("Its stack while pumping:", timedOut.Message, StringComparison.Ordinal);
        Assert.Contains($"{nameof(StaThreadTests)}.{nameof(WaitHereWhilePumping)}", timedOut.Message, StringComparison.Ordinal);
    }

    /// <summary>A body that never made a dispatcher has none to pump: the
    /// timeout says so instead of waiting for a stack.</summary>
    [Fact]
    public void ATimedOutBodyWithNoDispatcherSaysWhyItHasNoStack()
    {
        Xunit.Sdk.XunitException timedOut = TimeOutASleepingBody();

        Assert.Contains("the body has no dispatcher to pump", timedOut.Message, StringComparison.Ordinal);
    }

    /// <summary>#1843: a timeout that takes no stack cannot say where the
    /// body was, so it says what it measured instead: the longest stretch
    /// the process's heartbeat thread went without running during the body,
    /// and how long the collector paused the process. A long gap is what a
    /// stall of the whole process would leave, and a short one rules that
    /// out. The job log keeps the message for 90 days. Here the body made a
    /// dispatcher and never pumped it.</summary>
    [Fact]
    public void ATimedOutBodyThatDoesNotPumpSaysWhatItsHeartbeatSaw() =>
        SaysWhatItsHeartbeatSaw(
            () => TimeOutABodyThatDoesNotPump(),
            "the body did not pump its dispatcher within 5 s.",
            // Its body leaves once the runner has asked for its stack, so its
            // thread can be gone when the runner reads it.
            $"({TheThreadsSentence}|{AGoneThreadsSentence})");

    /// <summary>#1843: the same for a body that never made a dispatcher.</summary>
    [Fact]
    public void ATimedOutBodyWithNoDispatcherSaysWhatItsHeartbeatSaw() =>
        SaysWhatItsHeartbeatSaw(() => TimeOutASleepingBody(), "the body has no dispatcher to pump.");

    /// <summary>A timeout that takes no stack reads the body's own thread
    /// by its OS id: the processor time it had used and what it was doing,
    /// which the heartbeat cannot tell. A body blocked in a wait reads as
    /// waiting, with the reason the system gives. The runner starts its wait
    /// only once the body is in its own.</summary>
    [Fact]
    public void ATimedOutBodyBlockedInAWaitSaysItsThreadWasWaiting()
    {
        Thread? body = null;
        var over = new ManualResetEvent(false);
        StaThread.AfterStartForTests = () => Assert.True(
            SpinWait.SpinUntil(
                () => Volatile.Read(ref body) is { } started && started.ThreadState.HasFlag(System.Threading.ThreadState.WaitSleepJoin),
                TimeSpan.FromSeconds(30)),
            "the body never blocked in its wait");
        Exception? thrown;
        try
        {
            thrown = Record.Exception(() => StaThread.Run(
                () =>
                {
                    WaitHandle cancelled = StaThread.Current.WaitHandle;
                    Volatile.Write(ref body, Thread.CurrentThread);
                    // The runner cancels the token once the reading is taken,
                    // so the body is blocked when it is read and unwinds
                    // after. The fact's end wakes it too, for a runner that
                    // never got to its own wait.
                    _ = WaitHandle.WaitAny([cancelled, over], Parks.Bound);
                },
                TimeSpan.FromMilliseconds(200),
                "the body was blocked in a wait",
                unwindGrace: TimeSpan.FromSeconds(10)));
        }
        finally
        {
            StaThread.AfterStartForTests = null;
            _ = over.Set();
        }

        Xunit.Sdk.XunitException timedOut = Assert.IsType<Xunit.Sdk.XunitException>(thrown);
        Match thread = Regex.Match(timedOut.Message, TheThreadsSentence);
        Assert.True(thread.Success, $"the timeout's message does not say what the body's thread was doing: {timedOut.Message}");
        Assert.StartsWith("waiting (", thread.Groups["state"].Value, StringComparison.Ordinal);
    }

    /// <summary>The same reading for a body that spins through its bound:
    /// the sentence names a state for its thread and at least the processor
    /// time it is known to have spent. The runner starts its wait only once
    /// the body has spun for that long. Which state it names is left open:
    /// a collection that suspends the thread at the moment of the read
    /// makes a spinning thread read as waiting.</summary>
    [Fact]
    public void ATimedOutBodyThatSpinsSaysHowMuchProcessorTimeItsThreadUsed()
    {
        TimeSpan enough = TimeSpan.FromMilliseconds(300);
        var over = new Flag();
        using var spun = new ManualResetEventSlim(false);
        StaThread.AfterStartForTests = () => Assert.True(spun.Wait(TimeSpan.FromSeconds(30)), "the body never spun for 0.3 s of processor time");
        Exception? thrown;
        try
        {
            thrown = Record.Exception(() => StaThread.Run(
                () =>
                {
                    while (!StaThread.TimedOut && !over.IsRaised)
                    {
                        if (!spun.IsSet && ProcessorTimeOfThisThread() >= enough)
                        {
                            spun.Set();
                        }
                        Thread.SpinWait(1_000);
                    }
                },
                TimeSpan.FromMilliseconds(200),
                "the body spun",
                unwindGrace: TimeSpan.FromSeconds(10)));
        }
        finally
        {
            StaThread.AfterStartForTests = null;
            over.Raise();
        }

        Xunit.Sdk.XunitException timedOut = Assert.IsType<Xunit.Sdk.XunitException>(thrown);
        Match thread = Regex.Match(timedOut.Message, TheThreadsSentence);
        Assert.True(thread.Success, $"the timeout's message does not say what the body's thread was doing: {timedOut.Message}");
        Assert.False(
            string.IsNullOrWhiteSpace(thread.Groups["state"].Value),
            $"the timeout's message names no state for the body's thread: {timedOut.Message}");
        Assert.True(
            double.Parse(thread.Groups["processor"].Value, CultureInfo.InvariantCulture) >= enough.TotalSeconds,
            $"the body spun for {enough.TotalSeconds:0.0} s of processor time before its runner waited, and its message says less: {timedOut.Message}");
    }

    /// <summary>#1843: createdump suspends every thread of the process while
    /// it writes, the heartbeat's included, and that must never read as a
    /// stall of the body. The reading covers the time up to the bound alone
    /// (<c>HeartbeatTests.AGapAfterTheWindowsEndIsNotCounted</c>), and it is
    /// also taken first: its sentence stands before the one that names the
    /// file.</summary>
    [Fact]
    public void TheHeartbeatIsReadBeforeTheDumpIsTaken()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"sta-dump-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        StaThread.DumpDirectory = folder;
        var order = new List<string>();
        StaThread.LongestGapForTests = _ =>
        {
            order.Add("the heartbeat was read");
            return TimeSpan.FromMilliseconds(100);
        };
        StaThread.RunDumperForTests = start =>
        {
            order.Add("createdump ran");
            File.WriteAllBytes(start.ArgumentList[2], "MDMP"u8.ToArray());
            return (0, string.Empty);
        };
        try
        {
            Xunit.Sdk.XunitException timedOut = TimeOutASleepingBody();

            Assert.Equal(new[] { "the heartbeat was read", "createdump ran" }, order);
            int heartbeat = timedOut.Message.IndexOf(" The heartbeat thread ", StringComparison.Ordinal);
            int collector = timedOut.Message.IndexOf(" Garbage collection paused ", StringComparison.Ordinal);
            int thread = timedOut.Message.IndexOf(" The body's thread had used ", StringComparison.Ordinal);
            int file = timedOut.Message.IndexOf(" A full dump of the test process is at ", StringComparison.Ordinal);
            Assert.True(
                heartbeat >= 0 && collector > heartbeat && thread > collector && file > thread,
                $"the heartbeat's sentence, the collector's, the thread's and the file's stand in that order: {timedOut.Message}");
        }
        finally
        {
            StaThread.RunDumperForTests = null;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>#1843: a body that gave up its stack was pumping, so its
    /// timeout names where it waits. The heartbeat is not read for it, and
    /// its message says nothing of the heartbeat or the collector.</summary>
    [Fact]
    public void ATimedOutBodyThatGaveItsStackSaysNothingOfItsHeartbeat()
    {
        bool read = false;
        StaThread.LongestGapForTests = _ =>
        {
            read = true;
            return TimeSpan.FromSeconds(40);
        };

        Xunit.Sdk.XunitException timedOut = TimeOutABodyThatKeepsPumping();

        Assert.Contains("Its stack while pumping:", timedOut.Message, StringComparison.Ordinal);
        Assert.False(read, "the heartbeat was read for a body that gave up its stack");
        Assert.DoesNotContain("The heartbeat thread", timedOut.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Garbage collection", timedOut.Message, StringComparison.Ordinal);
    }

    /// <summary>#1843: with no seam, the gap is the heartbeat thread's own.
    /// The body's window runs from its thread's start to the passing of its
    /// 200 ms bound and the thread beats every 100 ms, so some stretch of
    /// the window with no beat in it is about 100 ms or longer, and the
    /// sentence never reads 0.0 s.</summary>
    [Fact]
    public void WithNoSeamATimeoutReadsTheHeartbeatThreadItself()
    {
        Xunit.Sdk.XunitException timedOut = TimeOutASleepingBody();

        Match gap = Regex.Match(
            timedOut.Message,
            @" The heartbeat thread (?:kept running during the body: its longest gap was|missed) (\d+\.\d) s");
        Assert.True(gap.Success, $"the timeout's message has no heartbeat sentence: {timedOut.Message}");
        Assert.True(
            double.Parse(gap.Groups[1].Value, CultureInfo.InvariantCulture) > 0,
            $"the heartbeat thread's gap reads as nothing, so it is not that thread's: {timedOut.Message}");
    }

    /// <summary>The message's own number, its bound, is written in the
    /// invariant culture, as the heartbeat's and the collector's are: on a
    /// machine that writes 0,2 the job log reads as CI's does.</summary>
    [Fact]
    public void ATimeoutsMessageWritesItsBoundInTheInvariantCulture()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        Xunit.Sdk.XunitException timedOut;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            timedOut = TimeOutASleepingBody();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Contains("bound 0.2 s;", timedOut.Message, StringComparison.Ordinal);
    }

    /// <summary>#1843: the window a reading covers ends at the deadline, the
    /// moment the bound passed, not at the moment the runner next ran. A
    /// process suspended across the deadline resumes its runner late, and
    /// the part of that stall that came before the bound is the body's while
    /// the part after it is not. Here the runner is made half a second late
    /// after its wait has timed out, as a suspended process would be, and
    /// the window it hands the reading still ends that much earlier.</summary>
    [Fact]
    public void TheReadingsWindowEndsAtTheDeadlineHoweverLateTheRunnerRuns()
    {
        long resumed = 0;
        long end = 0;
        StaThread.AfterBoundForTests = () =>
        {
            Thread.Sleep(TimeSpan.FromMilliseconds(500));
            resumed = System.Diagnostics.Stopwatch.GetTimestamp();
        };
        StaThread.LongestGapForTests = to =>
        {
            end = to;
            return TimeSpan.FromMilliseconds(100);
        };

        _ = TimeOutASleepingBody();

        Assert.True(resumed != 0 && end != 0, "the runner was not made late, or the gap was not read");
        TimeSpan earlier = System.Diagnostics.Stopwatch.GetElapsedTime(end, resumed);
        Assert.True(
            earlier >= TimeSpan.FromMilliseconds(400),
            $"the runner next ran 500 ms after its bound had passed, and the window it read ends {earlier.TotalMilliseconds:0} ms before that moment: it should end at the deadline, 500 ms or more before");
    }

    /// <summary>#1843: the deadline is the start of the runner's wait plus
    /// its bound, in the stopwatch's ticks, and never later than now. A
    /// bound as long as a wait can take, or longer, does not overflow.</summary>
    [Fact]
    public void TheDeadlineIsTheWaitsStartPlusTheBoundAndNeverLaterThanNow()
    {
        long second = System.Diagnostics.Stopwatch.Frequency;
        const long Started = 1_000;

        Assert.Equal(Started + (second / 5), StaThread.WindowEnd(Started, TimeSpan.FromMilliseconds(200), now: Started + second));
        Assert.Equal(Started + (second / 10), StaThread.WindowEnd(Started, TimeSpan.FromMilliseconds(200), now: Started + (second / 10)));
        Assert.Equal(Started + second, StaThread.WindowEnd(Started, TimeSpan.FromMilliseconds(int.MaxValue), now: Started + second));
        Assert.Equal(Started + second, StaThread.WindowEnd(Started, TimeSpan.MaxValue, now: Started + second));
    }

    /// <summary>A witness's body must still be running when its bound
    /// passes, however late the runner starts its wait: a body that leaves
    /// on a timer of its own has left by then on a loaded machine, and the
    /// fact fails with no timeout to read. Here the runner starts its wait a
    /// second late, and both witnesses still time out.</summary>
    [Fact]
    public void ALateRunnerStillFindsItsWitnessesBodiesRunning()
    {
        static void Late() => Thread.Sleep(TimeSpan.FromSeconds(1));
        Exception? withNoDispatcher = Record.Exception(() => _ = TimeOutASleepingBody(thenTheRunnerIsLate: Late));
        Exception? withADispatcher = Record.Exception(() => _ = TimeOutABodyThatDoesNotPump(thenTheRunnerIsLate: Late));

        Assert.True(
            withNoDispatcher is null && withADispatcher is null,
            $"a runner one second late found a witness's body gone. With no dispatcher: {withNoDispatcher?.Message ?? "timed out, as it should"}. With a dispatcher: {withADispatcher?.Message ?? "timed out, as it should"}.");
    }

    /// <summary>#1843: each heartbeat sentence is true as printed. "Not
    /// stalled for longer than that" needs a number no smaller than the gap,
    /// so that sentence rounds the gap up to a tenth of a second. "Missed"
    /// needs one no larger, so that sentence rounds it down. Which sentence
    /// it is goes by the gap itself against
    /// <see cref="StaThread.StalledGap"/>, never by the printed number.</summary>
    [Fact]
    public void TheHeartbeatsSentencesAreTrueAsPrinted()
    {
        const string KeptRunningFor5 =
            " The heartbeat thread kept running during the body: its longest gap was 5.0 s, so the process as a whole was not stalled for longer than that.";
        const string Missed5 =
            " The heartbeat thread missed 5.0 s in one gap during the body, which a stall of the whole process would explain.";
        (TimeSpan Gap, string Says)[] cases =
        [
            (TimeSpan.FromMilliseconds(110), " The heartbeat thread kept running during the body: its longest gap was 0.2 s, so the process as a whole was not stalled for longer than that."),
            (TimeSpan.FromMilliseconds(4960), KeptRunningFor5),
            (StaThread.StalledGap - TimeSpan.FromTicks(1), KeptRunningFor5),
            (StaThread.StalledGap, Missed5),
            (TimeSpan.FromMilliseconds(5090), Missed5),
        ];

        // Every case is run, so one failure names each gap that is printed
        // wrongly.
        string[] wrong = [.. cases
            .Select(expected => (expected.Gap, expected.Says, Message: TimedOutWithAGapOf(expected.Gap)))
            .Where(timedOut => !timedOut.Message.Contains(timedOut.Says, StringComparison.Ordinal))
            .Select(timedOut => $"a gap of {timedOut.Gap:c} should read \"{timedOut.Says}\", and the message is: {timedOut.Message}")];
        Assert.True(wrong.Length == 0, string.Join(Environment.NewLine, wrong));
    }

    /// <summary>The message of a sleeping body's timeout, with the
    /// heartbeat's seam answering <paramref name="gap"/>.</summary>
    private static string TimedOutWithAGapOf(TimeSpan gap)
    {
        StaThread.LongestGapForTests = _ => gap;
        return TimeOutASleepingBody().Message;
    }

    /// <summary>#1843: the collector's pause in the message is the body's
    /// own, counted from the body's start, not the process's since it began.
    /// The process is first made to pause for two seconds or more in forced
    /// collections. A body that then sleeps through its 200 ms bound must
    /// not carry them in its message.</summary>
    /// <remarks>
    /// The allowance is half of what the process had paused for before the
    /// body, so it grows with the process and is never under a second.
    /// Nothing bounds one collection's pause, so nothing smaller is safe: a
    /// collection that another thread sets off during the body is the
    /// body's own pause, and in a process of several gigabytes it can take
    /// a second. To exceed the allowance it would have to pause the process
    /// for as long as half of every collection before it together. The last
    /// forced collection runs just before the body, so the body starts on a
    /// heap with nothing to collect. Without the subtraction the message
    /// carries the whole total, which is twice the allowance.
    /// </remarks>
    [Fact]
    public void TheCollectorsPauseIsCountedFromTheBodysStart()
    {
        TimeSpan enough = TimeSpan.FromSeconds(2);
        const int Cap = 100_000;
        int collections = 0;
        do
        {
            GC.Collect();
            collections++;
        }
        while (GC.GetTotalPauseDuration() < enough && collections < Cap);
        TimeSpan before = GC.GetTotalPauseDuration();
        Assert.True(
            before >= enough,
            $"premise: after {collections} forced collections the process has paused for {before.TotalMilliseconds:0} ms in all, short of the {enough.TotalMilliseconds:0} ms this fact needs");

        Xunit.Sdk.XunitException timedOut = TimeOutASleepingBody();

        Match paused = Regex.Match(timedOut.Message, @" Garbage collection paused the process for (\d+\.\d) s of the body;");
        Assert.True(paused.Success, $"the timeout's message has no collector's sentence: {timedOut.Message}");
        double printed = double.Parse(paused.Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(
            printed <= before.TotalSeconds / 2,
            $"the body slept through its 200 ms bound, and its message counts {printed:0.0} s of pause; the process had paused for {before.TotalSeconds:0.0} s before the body started: {timedOut.Message}");
    }

    /// <summary>#1843: a diagnostic never changes the timeout's path. A
    /// reading that throws becomes a sentence, and the timeout still cancels
    /// the body's token, waits for it to unwind and fails the fact with its
    /// own message.</summary>
    [Fact]
    public void AReadingThatThrowsIsASentenceAndTheTimeoutRunsItsCourse()
    {
        StaThread.LongestGapForTests = _ => throw new InvalidOperationException("the gap could not be had");
        CancellationToken read = default;
        var over = new Flag();
        using var started = new ManualResetEventSlim(false);
        StaThread.AfterStartForTests = () => Assert.True(started.Wait(TimeSpan.FromSeconds(30)), "the body never started");
        Exception? thrown;
        try
        {
            thrown = Record.Exception(() => StaThread.Run(
                () =>
                {
                    read = StaThread.Current;
                    started.Set();
                    SleepUntilTimedOut(over);
                },
                TimeSpan.FromMilliseconds(200),
                "the body only slept",
                unwindGrace: TimeSpan.FromSeconds(10)));
        }
        finally
        {
            StaThread.AfterStartForTests = null;
            over.Raise();
        }

        Xunit.Sdk.XunitException timedOut = Assert.IsType<Xunit.Sdk.XunitException>(thrown);
        Assert.Contains("the body only slept (thread sta-fact-", timedOut.Message, StringComparison.Ordinal);
        Assert.Contains("bound 0.2 s;", timedOut.Message, StringComparison.Ordinal);
        Assert.Contains("and the body unwound.)", timedOut.Message, StringComparison.Ordinal);
        Assert.Contains(
            " The heartbeat and the collector could not be read (InvalidOperationException: the gap could not be had).",
            timedOut.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("dump", timedOut.Message, StringComparison.Ordinal);
        Assert.True(read.IsCancellationRequested, "the reading threw, and the body's token was never cancelled");
    }

    /// <summary>#1843: the collector records a memory load at each
    /// collection and has none before its first. The sentence says so then,
    /// rather than print a load of 0 %.</summary>
    [Fact]
    public void TheCollectorsSentenceSaysSoWhenNoCollectionHasRun()
    {
        Assert.Equal(
            " Garbage collection paused the process for 0.3 s of the body; memory load at the last collection was 71 %.",
            StaThread.CollectorSaw(TimeSpan.FromMilliseconds(300), collections: 12, loadBytes: 71, availableBytes: 100));
        Assert.Equal(
            " Garbage collection paused the process for 0.0 s of the body; no collection has run in this process yet, so there is no memory load to report.",
            StaThread.CollectorSaw(TimeSpan.Zero, collections: 0, loadBytes: 0, availableBytes: 100));
    }

    private const string AStalledHeartbeat =
        " The heartbeat thread missed 40.0 s in one gap during the body, which a stall of the whole process would explain.";

    private const string ARunningHeartbeat =
        " The heartbeat thread kept running during the body: its longest gap was 0.1 s, so the process as a whole was not stalled for longer than that.";

    /// <summary>The collector's sentence once a collection has run, as a
    /// pattern: its two numbers are the process's own.</summary>
    private const string TheCollectorsSentence =
        @" Garbage collection paused the process for \d+\.\d s of the body; memory load at the last collection was \d+ %\.";

    /// <summary>The sentence that reads the body's own thread, as a pattern:
    /// its processor time and what it was doing are the thread's own.</summary>
    private const string TheThreadsSentence =
        @" The body's thread had used (?<processor>\d+\.\d) s of processor time since it started, and was (?<state>[^.]+) once its bound had passed\.";

    /// <summary>The sentence for a thread that ended before it was read, as a
    /// pattern: the process no longer lists it, or reading it failed.</summary>
    private const string AGoneThreadsSentence =
        @" The body's thread (was not among the process's threads, so it could not be read|could not be read \(.+\))\.";

    /// <summary>Time a body out twice through <paramref name="timeOut"/>,
    /// with the heartbeat's seam answering a gap of 40 s and then of 0.1 s.
    /// Each message ends with the stack's sentence
    /// (<paramref name="noStack"/>), the heartbeat's, the collector's and the
    /// thread's (<paramref name="thread"/>, a pattern), in that order: no
    /// dump folder is named, so nothing follows them.</summary>
    private static void SaysWhatItsHeartbeatSaw(
        Func<Xunit.Sdk.XunitException> timeOut, string noStack, string thread = TheThreadsSentence)
    {
        // Premise of the collector's sentence: a collection has run, so
        // there is a memory load to report.
        GC.Collect();
        CultureInfo culture = CultureInfo.CurrentCulture;
        string stalled;
        string ran;
        try
        {
            // A culture that writes 40,0: the sentences' numbers do not
            // follow it.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            StaThread.LongestGapForTests = _ => TimeSpan.FromSeconds(40);
            stalled = timeOut().Message;
            StaThread.LongestGapForTests = _ => TimeSpan.FromMilliseconds(100);
            ran = timeOut().Message;
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        EndsWithItsReading(stalled, noStack + AStalledHeartbeat, thread);
        EndsWithItsReading(ran, noStack + ARunningHeartbeat, thread);
    }

    private static void EndsWithItsReading(string message, string noStackThenHeartbeat, string thread) =>
        Assert.True(
            Regex.IsMatch(message, Regex.Escape(noStackThenHeartbeat) + TheCollectorsSentence + thread + "$"),
            $"the timeout's message does not end with \"{noStackThenHeartbeat}\", the collector's sentence and the thread's: {message}");

    /// <summary>Time out a body that makes a dispatcher, runs
    /// <paramref name="onItsThread"/>, and then sleeps without pumping.</summary>
    /// <remarks>
    /// Neither end of the body races the runner. The bound starts once the
    /// dispatcher exists (and after <paramref name="thenTheRunnerIsLate"/>,
    /// a witness's planted delay), so a thread that first ran late still has
    /// a dispatcher to be asked. The body then stays until the runner has
    /// asked that dispatcher for its stack: the runner posts one operation
    /// at <see cref="DispatcherPriority.Send"/> when the bound has passed,
    /// and the dispatcher's hook sees the post from the runner's thread. So
    /// the body is running when its bound passes however late the runner
    /// is, and it leaves at once after, with the operation never run: the
    /// timeout says the body did not pump, and waits no 5 s to say it. The
    /// body has no deadline of its own. Should the runner never ask, the
    /// fact's <c>finally</c> lets it go.
    /// </remarks>
    private static Xunit.Sdk.XunitException TimeOutABodyThatDoesNotPump(
        Action? onItsThread = null, Action? thenTheRunnerIsLate = null)
    {
        var over = new Flag();
        var askedForItsStack = new Flag();
        using var made = new ManualResetEventSlim(false);
        StaThread.AfterStartForTests = () =>
        {
            Assert.True(made.Wait(TimeSpan.FromSeconds(30)), "the body never started");
            thenTheRunnerIsLate?.Invoke();
        };
        try
        {
            return Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
                () =>
                {
                    Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                    onItsThread?.Invoke();
                    dispatcher.Hooks.OperationPosted += (_, posted) =>
                    {
                        if (posted.Operation.Priority == DispatcherPriority.Send)
                        {
                            askedForItsStack.Raise();
                        }
                    };
                    made.Set();
                    SleepUntil(() => askedForItsStack.IsRaised || over.IsRaised);
                },
                TimeSpan.FromMilliseconds(200),
                "the body outlived its bound",
                unwindGrace: TimeSpan.FromSeconds(10)));
        }
        finally
        {
            StaThread.AfterStartForTests = null;
            over.Raise();
        }
    }

    /// <summary>Time out a body that keeps pumping its dispatcher
    /// (<see cref="WaitHereWhilePumping"/>). The bound starts once the body
    /// has its dispatcher: a thread that first ran late would otherwise have
    /// none to give a stack on. The body pumps until the runner shuts its
    /// dispatcher down, with no deadline of its own, and the
    /// <c>finally</c> here lets it go should the runner never do so.</summary>
    private static Xunit.Sdk.XunitException TimeOutABodyThatKeepsPumping()
    {
        var over = new Flag();
        using var pumping = new ManualResetEventSlim(false);
        StaThread.AfterStartForTests = () => Assert.True(pumping.Wait(TimeSpan.FromSeconds(30)), "the body never started");
        try
        {
            return Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
                () =>
                {
                    _ = Dispatcher.CurrentDispatcher;
                    pumping.Set();
                    WaitHereWhilePumping(over);
                },
                TimeSpan.FromMilliseconds(200),
                "the body kept pumping",
                unwindGrace: TimeSpan.FromSeconds(10)));
        }
        finally
        {
            StaThread.AfterStartForTests = null;
            over.Raise();
        }
    }

    /// <summary>A body that pumps its dispatcher until the runner shuts it
    /// down or its fact is <paramref name="over"/>. It once also left after
    /// three seconds, and had then left before a runner that late began its
    /// wait.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void WaitHereWhilePumping(Flag over)
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        while (!dispatcher.HasShutdownStarted && !over.IsRaised)
        {
            var frame = new DispatcherFrame();
            _ = dispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            try
            {
                Dispatcher.PushFrame(frame);
            }
            catch (InvalidOperationException) when (dispatcher.HasShutdownStarted)
            {
                return;
            }
            Thread.Sleep(2);
        }
    }

    /// <summary>A body that never unwinds runs on beside the facts after its
    /// own: <see cref="StaThread.Wedged"/> names it — and the leak guard's
    /// <c>Before</c> fails the next fact on it — until it ends, when its
    /// classes are unregistered and the run is clean again.</summary>
    [Fact]
    public void ABodyThatNeverUnwindsFailsTheFactsBesideItUntilItEnds()
    {
        using var release = new ManualResetEventSlim(false);
        string? name = null;
        Xunit.Sdk.XunitException timedOut = Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
            () =>
            {
                name = Thread.CurrentThread.Name;
                _ = new Border { Visibility = Visibility.Collapsed };
                // #1955 6910851194 (3): released by the fact, never by a
                // clock of the body's own.
                SleepUntil(() => release.IsSet);
            },
            TimeSpan.FromMilliseconds(200),
            "the body never returned",
            unwindGrace: TimeSpan.FromMilliseconds(200)));
        try
        {
            Assert.Contains("has not unwound", timedOut.Message, StringComparison.Ordinal);
            Assert.NotNull(name);
            string? wedged = StaThread.Wedged();
            Assert.NotNull(wedged);
            Assert.Contains(name, wedged, StringComparison.Ordinal);
            MethodInfo next = typeof(StaThreadTests).GetMethod(nameof(ABodyThatTimesOutAndThenUnwindsLeavesNoWindowClassBehind))!;
            Xunit.Sdk.XunitException refused = Assert.Throws<Xunit.Sdk.XunitException>(
                () => new LeakedDispatcherGuardAttribute().Before(next, (Xunit.v3.IXunitTest)TestContext.Current.Test!));
            Assert.Contains(name, refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            release.Set();
            Assert.True(
                SpinWait.SpinUntil(() => StaThread.Wedged() is null, TimeSpan.FromSeconds(10)),
                "the released body's thread never ended");
        }
        Assert.Empty(WindowClasses.RegisteredFor(name));
    }

    /// <summary>#1321: a timed-out body that polls
    /// <see cref="StaThread.TimedOut"/> between its phases stops there,
    /// inside the grace, so its timeout is one failure and the facts after it
    /// run clean — not one slow walk failing every fact beside it.</summary>
    [Fact]
    public void ABodyThatPollsTimedOutUnwindsWithinTheGraceAndLaterFactsPass()
    {
        bool stoppedOnItsToken = false;
        // #1955 6910851194 (3): the fact's flag, never a clock of the body's
        // own, ends a body whose token is never cancelled, so a runner that
        // starts late still finds it running.
        var over = new Flag();
        Xunit.Sdk.XunitException timedOut;
        try
        {
            timedOut = Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
                () =>
                {
                    while (!over.IsRaised)
                    {
                        if (StaThread.TimedOut)
                        {
                            Volatile.Write(ref stoppedOnItsToken, true);
                            return;
                        }
                        Thread.Sleep(5);
                    }
                },
                TimeSpan.FromMilliseconds(200),
                "the body polled its token",
                unwindGrace: TimeSpan.FromSeconds(10)));
        }
        finally
        {
            over.Raise();
        }

        Assert.Contains("the body unwound", timedOut.Message, StringComparison.Ordinal);
        Assert.True(Volatile.Read(ref stoppedOnItsToken), "the body ended on its fact's flag instead of stopping on its token");
        Assert.Null(StaThread.Wedged());
        MethodInfo next = typeof(StaThreadTests).GetMethod(nameof(ABodyThatTimesOutAndThenUnwindsLeavesNoWindowClassBehind))!;
        new LeakedDispatcherGuardAttribute().Before(next, (Xunit.v3.IXunitTest)TestContext.Current.Test!);
    }

    /// <summary>The token a body reads is the one its own run cancels: the
    /// joining caller owns the source, made before the thread starts, and only
    /// its token sits in the thread's slot. A source in the slot, cancelled
    /// from the caller, would be the caller's own empty one.</summary>
    [Fact]
    public void TheTokenABodyReadsIsTheOneItsRunCancels()
    {
        Assert.False(StaThread.Current.CanBeCanceled, "premise: outside a run there is no timeout to read");
        CancellationToken read = default;
        bool cancelledAtTheStart = true;
        using var readIt = new ManualResetEventSlim(false);
        // The bound starts once the body has read its token: a thread that
        // first ran late would otherwise read one already cancelled.
        StaThread.AfterStartForTests = () => Assert.True(readIt.Wait(TimeSpan.FromSeconds(30)), "the body never started");
        var over = new Flag();
        try
        {
            _ = Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
                () =>
                {
                    read = StaThread.Current;
                    cancelledAtTheStart = read.IsCancellationRequested;
                    readIt.Set();
                    // Alive until its token is cancelled, however late the
                    // caller starts its join. #1955 6910851194 (3): the
                    // fact's flag, never a clock of the body's own, ends a
                    // body whose token never is.
                    SleepUntil(() => read.IsCancellationRequested || over.IsRaised);
                },
                TimeSpan.FromMilliseconds(200),
                "the body only slept",
                unwindGrace: TimeSpan.FromSeconds(10)));
        }
        finally
        {
            over.Raise();
            StaThread.AfterStartForTests = null;
        }

        Assert.True(read.CanBeCanceled, "the body read no run's token");
        Assert.False(cancelledAtTheStart, "the body's token was cancelled before its bound passed");
        Assert.True(read.IsCancellationRequested, "the run timed out, but the token its body read was never cancelled");
    }

    /// <summary>The token is a request, not a stop: a body that never reads
    /// it still wedges, and still fails every fact beside it until it ends.</summary>
    [Fact]
    public void ABodyThatIgnoresTimedOutStillWedgesAndFailsLaterFacts()
    {
        using var release = new ManualResetEventSlim(false);
        try
        {
            (Xunit.Sdk.XunitException timedOut, string name, CancellationToken read) = WedgeABodyThatIgnoresItsToken(release);
            Assert.Contains("has not unwound", timedOut.Message, StringComparison.Ordinal);
            Assert.True(read.IsCancellationRequested, "premise: the body's token was cancelled");
            string? wedged = StaThread.Wedged();
            Assert.NotNull(wedged);
            Assert.Contains(name, wedged, StringComparison.Ordinal);
            MethodInfo next = typeof(StaThreadTests).GetMethod(nameof(ABodyThatTimesOutAndThenUnwindsLeavesNoWindowClassBehind))!;
            Xunit.Sdk.XunitException refused = Assert.Throws<Xunit.Sdk.XunitException>(
                () => new LeakedDispatcherGuardAttribute().Before(next, (Xunit.v3.IXunitTest)TestContext.Current.Test!));
            Assert.Contains(name, refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            Release(release);
        }
    }

    /// <summary>#1321: the facts a wedged body fails read which fact it was,
    /// so the one root failure is found among the hundreds after it.</summary>
    [Fact]
    public void TheCascadeMessageNamesTheRootFact()
    {
        string root = TestContext.Current.Test!.TestDisplayName;
        using var release = new ManualResetEventSlim(false);
        try
        {
            (_, string name, _) = WedgeABodyThatIgnoresItsToken(release);
            string? wedged = StaThread.Wedged();
            Assert.NotNull(wedged);
            Assert.Contains($"`{root}` (thread {name}) is still unwinding after its timeout: the body ignored its token", wedged, StringComparison.Ordinal);
            MethodInfo next = typeof(StaThreadTests).GetMethod(nameof(ABodyThatTimesOutAndThenUnwindsLeavesNoWindowClassBehind))!;
            Xunit.Sdk.XunitException refused = Assert.Throws<Xunit.Sdk.XunitException>(
                () => new LeakedDispatcherGuardAttribute().Before(next, (Xunit.v3.IXunitTest)TestContext.Current.Test!));
            Assert.Contains($"`{root}`", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            Release(release);
        }
    }

    /// <summary>A fact's thread that first runs after both joins have
    /// expired has recorded no exit yet: it is still a body running beside
    /// the facts after it — tracked, and named, until it ends — never
    /// residue that is reported once and then forgotten.</summary>
    [Fact]
    public void AWedgedBodyWhoseThreadStartedLateIsStillTracked()
    {
        string root = TestContext.Current.Test!.TestDisplayName;
        using var start = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        StaThread.BeforeBodyForTests = () => start.Wait(TimeSpan.FromSeconds(30));
        try
        {
            Xunit.Sdk.XunitException timedOut = Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
                // #1955 6910851194 (3): released by the fact, never by a
                // clock of the body's own.
                () => SleepUntil(() => release.IsSet),
                TimeSpan.FromMilliseconds(200),
                "the body started late",
                unwindGrace: TimeSpan.FromMilliseconds(200)));
            StaThread.BeforeBodyForTests = null;
            Assert.Contains("has not unwound", timedOut.Message, StringComparison.Ordinal);

            string? beforeItRan = StaThread.Wedged();
            Assert.NotNull(beforeItRan);
            Assert.Contains($"`{root}` (thread ", beforeItRan, StringComparison.Ordinal);
            start.Set();
            Assert.True(
                SpinWait.SpinUntil(() => StaThread.Wedged() is { } wedged && wedged.Contains($"`{root}`", StringComparison.Ordinal), TimeSpan.FromSeconds(1)),
                "a body that started after its joins expired was dropped from the wedged list");
        }
        finally
        {
            StaThread.BeforeBodyForTests = null;
            start.Set();
            Release(release);
        }
    }

    /// <summary>A body that sleeps until <paramref name="release"/> is set,
    /// never reading its token, past a 200 ms bound and a 200 ms grace. The
    /// bound starts once the body runs, so a late thread start cannot leave
    /// it untracked.</summary>
    private static (Xunit.Sdk.XunitException TimedOut, string Name, CancellationToken Read) WedgeABodyThatIgnoresItsToken(
        ManualResetEventSlim release)
    {
        string? name = null;
        CancellationToken read = default;
        using var started = new ManualResetEventSlim(false);
        StaThread.AfterStartForTests = () => Assert.True(started.Wait(TimeSpan.FromSeconds(30)), "the body never started");
        Xunit.Sdk.XunitException timedOut;
        try
        {
            timedOut = Assert.Throws<Xunit.Sdk.XunitException>(() => StaThread.Run(
                () =>
                {
                    name = Thread.CurrentThread.Name;
                    read = StaThread.Current;
                    started.Set();
                    // #1955 6910851194 (3): released by the fact, never by a
                    // clock of the body's own.
                    SleepUntil(() => release.IsSet);
                },
                TimeSpan.FromMilliseconds(200),
                "the body ignored its token",
                unwindGrace: TimeSpan.FromMilliseconds(200)));
        }
        finally
        {
            StaThread.AfterStartForTests = null;
        }
        Assert.NotNull(name);
        return (timedOut, name, read);
    }

    /// <summary>Let a wedged body end, and wait until its thread has.</summary>
    private static void Release(ManualResetEventSlim release)
    {
        release.Set();
        Assert.True(
            SpinWait.SpinUntil(() => StaThread.Wedged() is null, TimeSpan.FromSeconds(10)),
            "the released body's thread never ended");
    }

    /// <summary>The CI failure of #1310, reproduced: the runner's Join begins
    /// only after the runtime has marked the fact's thread dead, while the OS
    /// thread's exit — which is when the system destroys its windows — is
    /// held 300 ms (an FLS callback the system runs as the thread exits:
    /// kernel32!Sleep). A managed Join then answers at once, with the windows
    /// still alive; the runner must wait for the OS exit before it frees the
    /// thread's classes, and then leave none. The body leaves a window shown,
    /// so the end-of-thread step (#2141) leaves the thread as it is: a step
    /// that shut the dispatcher down would take its windows down before the
    /// OS exit, and the race would not be set. The fact also reads that the
    /// OS thread had exited by the time the runner returned.</summary>
    [Fact]
    public void AJoinThatBeginsAfterTheThreadDiedStillWaitsForItsWindowsToGo()
    {
        Thread? fact = null;
        OsThreadExit? observed = null;
        bool osExitedBeforeTheJoin = true;
        bool osExitedBeforeTheReturn = false;
        string? name = null;
        int registered = 0;
        Dispatcher? dispatcher = null;
        Window? shown = null;
        StaThread.AfterStartForTests = () =>
        {
            Assert.True(
                SpinWait.SpinUntil(() => Volatile.Read(ref fact) is { IsAlive: false }, TimeSpan.FromSeconds(10)),
                "the fact's thread never ended in managed code");
            osExitedBeforeTheJoin = Volatile.Read(ref observed)!.WaitOne(0);
        };
        try
        {
            StaThread.Run(() =>
            {
                name = Thread.CurrentThread.Name;
                Volatile.Write(ref observed, OsThreadExit.OfCurrentThread());
                dispatcher = Dispatcher.CurrentDispatcher;
                shown = new Window { Width = 200, Height = 100, ShowActivated = false, Title = "#1310 shown at its thread's end" };
                shown.Show();
                PumpedDispatcher.Drain();
                registered = WindowClasses.RegisteredFor(name!).Count;
                HoldTheOsExit(TimeSpan.FromMilliseconds(300));
                Volatile.Write(ref fact, Thread.CurrentThread);
            });
            osExitedBeforeTheReturn = Volatile.Read(ref observed)!.WaitOne(0);
        }
        finally
        {
            StaThread.AfterStartForTests = null;
            Volatile.Read(ref observed)?.Dispose();
        }

        Assert.NotNull(name);
        Assert.True(registered >= 2, $"premise: the fact's thread registered {registered} WPF classes, expected a dispatcher's and a window's");
        Assert.False(dispatcher!.HasShutdownStarted, "premise: the runner shut the thread's dispatcher down, so its windows went before its OS exit");
        Assert.False(osExitedBeforeTheJoin, "premise: the OS thread had already exited when the runner joined, so the race was not set up");
        Assert.True(osExitedBeforeTheReturn, "the runner returned before the fact's OS thread had exited");
        Assert.Empty(WindowClasses.RegisteredFor(name));
        GC.KeepAlive(shown);
    }

    private static readonly Lazy<uint> HoldExitSlot = new(() =>
    {
        uint slot = FlsAlloc(GetProcAddress(GetModuleHandleW("kernel32.dll"), "Sleep"));
        Assert.True(slot != uint.MaxValue, "no FLS slot for the exit hold");
        return slot;
    });

    /// <summary>Make the calling thread's OS exit take <paramref name="delay"/>
    /// longer: the system passes the slot's value to the slot's callback,
    /// kernel32!Sleep, as the thread exits — after its managed code has ended.</summary>
    private static void HoldTheOsExit(TimeSpan delay) =>
        Assert.True(FlsSetValue(HoldExitSlot.Value, (IntPtr)(long)delay.TotalMilliseconds), "the exit hold was not set");

    [DllImport("kernel32.dll")]
    private static extern uint FlsAlloc(IntPtr callback);

    [DllImport("kernel32.dll")]
    private static extern bool FlsSetValue(uint slot, IntPtr value);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, BestFitMapping = false)]
    private static extern IntPtr GetProcAddress(IntPtr module, string procName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string moduleName);
}