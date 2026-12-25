// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SlateWindows;

/// <summary>
/// Plan 47 CB-17b (#1866, CD11; Codex round 2): whether a key-down is its key held down
/// repeating, by the keyboard's own account: the WM_KEYDOWN that WPF is routing carries the
/// previous-key-state bit (lParam bit 30). WPF's <see cref="KeyEventArgs.IsRepeat"/> is its
/// own guess, the same key as the last key-down with no key-up since: another key's key-up
/// (Shift let go during a held Shift+Enter) ends it while the key is still held, and a key-up
/// a native box took (Enter on Import…, whose box the reader cancels) leaves it standing for
/// the next new press. Only a key-down message for the event's own key counts: a key event
/// raised by code, with no keyboard message behind it or while another key's message is
/// current, is no repeat. The shell raises no key events of its own today, so those two
/// checks guard later callers.
///
/// Plan 47 CB-46 (#2222): under a screen reader an Enter's repeats can come with that bit clear,
/// so for Enter the bit is one of several signs, and <see cref="HeldEnterRule"/> weighs them.
/// The rule's state is one per UI thread, because a hold goes from one surface to another. The
/// window hands every key to <see cref="Saw"/> ahead of its surfaces, and a surface that reads
/// an event the window has seen gets the same answer.
/// </summary>
internal static class HeldKey
{
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const long PreviousKeyState = 1L << 30;

    [ThreadStatic]
    private static State? t_state;

    /// <summary>Whether <paramref name="e"/> is its key held down repeating. An Enter in doubt is
    /// not: this has no way to hold one back, so its callers (buttons and a sheet's fields) act
    /// on it at once, where <see cref="Press"/> waits.</summary>
    internal static bool IsRepeating(KeyEventArgs e)
    {
        if (IsEnter(e))
        {
            return Read(e) is EnterPress.Repeat or EnterPress.FromElsewhere;
        }

        MSG message = ComponentDispatcher.CurrentKeyboardMessage;
        return message.message is WmKeyDown or WmSysKeyDown
            && KeyInterop.KeyFromVirtualKey(unchecked((int)(long)message.wParam)) == e.Key
            && IsRaw(message);
    }

    /// <summary>Whether <paramref name="e"/> is an Enter that came at a hold's pace, wherever the
    /// last one came (<see cref="HeldEnterRule.IsAtAHoldsPace"/>). NVDA's repeats in the text their
    /// press was made in are presses to <see cref="IsRepeating"/>, as a text needs, since each types
    /// a line. This is for an Enter that acts instead and, just now, could only say again what the
    /// last one said.</summary>
    internal static bool CameAtAHoldsPace(KeyEventArgs e)
    {
        _ = Read(e);
        return Current.HasRead(e, ComponentDispatcher.CurrentKeyboardMessage) && Current.AtAHoldsPace;
    }

    /// <summary>A key event on its way to whatever has the keys. It handles nothing. A key other
    /// than Enter first lets a held-back Enter act, so the two keep their order. Escape does not
    /// let a row's or a box's act go first (#2233): it says no, so that act is dropped, and the box
    /// Escape cancels commits nothing. A line held back in a text is still typed first. A modifier
    /// does nothing by itself, so the held-back Enter waits on: it may still prove to be a repeat,
    /// and it acts as it was pressed, whatever is down by then.</summary>
    internal static void Saw(KeyEventArgs e)
    {
        if (e.RoutedEvent == Keyboard.PreviewKeyUpEvent || e.RoutedEvent == Keyboard.KeyUpEvent)
        {
            SawUp(e);
        }
        else
        {
            _ = Read(e);
        }
    }

    /// <summary>What a key-down is, when it is Enter's. For any other key the answer is
    /// <see cref="EnterPress.New"/>.</summary>
    internal static EnterPress Read(KeyEventArgs e)
    {
        MSG message = ComponentDispatcher.CurrentKeyboardMessage;
        if (message.message is not (WmKeyDown or WmSysKeyDown))
        {
            return EnterPress.New;
        }

        State state = Current;
        if (state.HasRead(e, message))
        {
            return state.Press;
        }

        if (IsAModifier(TheKeyOf(e)))
        {
            state.Rule.Modifier();
            state.Remember(e, message, EnterPress.New);
            return EnterPress.New;
        }

        if (!IsEnter(e))
        {
            if (TheKeyOf(e) == Key.Escape && state.HeldBack is { ActsWhenTheKeysLeave: false })
            {
                // #2233: Escape says no. The row's or the box's act is not done, since a lost
                // Enter is better than a wrong act, and the press ends as for any other key.
                state.LetTheHeldBackGo();
            }
            else
            {
                state.LetTheHeldBackAct();
            }

            state.Rule.AnotherKey();
            state.Remember(e, message, EnterPress.New);
            return EnterPress.New;
        }

        Key sent = KeyInterop.KeyFromVirtualKey(unchecked((int)(long)message.wParam));
        if (sent is not (Key.Enter or Key.ImeProcessed))
        {
            return EnterPress.New;
        }

        KeyRepeat repeat = TheKeyboardsRepeat();
        bool raw = IsRaw(message);
        if (state.Rule.GoesOnWithTheDoubt(message.time, raw, repeat))
        {
            state.DropTheHeldBack();
        }
        else
        {
            state.LetTheHeldBackAct();
        }

        bool atAHoldsPace = state.Rule.IsAtAHoldsPace(message.time, repeat);
        EnterPress press = state.Rule.Down(message.time, e.OriginalSource, raw, repeat);
        state.Remember(e, message, press, atAHoldsPace);
        return press;
    }

    /// <summary>One press, one step, for a surface that acts on Enter: a new press acts now, one
    /// in doubt acts once it proves to be a press, and a held key's repeat does nothing. The
    /// event is handled in each case.</summary>
    internal static void Press(KeyEventArgs e, UIElement owner, Action act)
    {
        e.Handled = true;
        switch (Read(e))
        {
            case EnterPress.New:
                act();
                break;
            case EnterPress.InDoubt:
                HoldBack(owner, act, actsWhenTheKeysLeave: false);
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Holds back what the Enter in doubt does. It acts once no Enter follows within one repeat
    /// interval, or at once when a key other than a modifier, or a mouse press, comes, ahead of it.
    /// It never acts when another Enter follows in time, for then the two are a hold's repeats.
    /// Escape drops it, unless it is a line the reader typed: a lost Enter is better than a wrong
    /// act, and a line is no act on anything.
    /// When the keys leave <paramref name="owner"/> first, a line the reader typed is still
    /// typed (<paramref name="actsWhenTheKeysLeave"/>), and a row is not opened behind the
    /// reader's back.
    /// </summary>
    internal static void HoldBack(UIElement owner, Action act, bool actsWhenTheKeysLeave)
    {
        State state = Current;
        state.DropTheHeldBack();
        state.HeldBack = new HeldBackPress(state, owner, act, actsWhenTheKeysLeave);
    }

    /// <summary>The keys left <paramref name="owner"/>, so an Enter held now is no longer its
    /// own press.</summary>
    internal static void EndThePressIn(UIElement owner) =>
        Current.Rule.EndThePressIn(place => ReferenceEquals(place, owner) || (place is Visual within && owner.IsAncestorOf(within)));

    /// <summary>What <paramref name="owner"/> held back was for the text it showed before, and
    /// goes with it.</summary>
    internal static void DropTheHeldBackIn(UIElement owner)
    {
        State state = Current;
        if (ReferenceEquals(state.HeldBack?.Owner, owner))
        {
            state.DropTheHeldBack();
        }
    }

    /// <summary>#2233: which of <paramref name="controls"/> has the keys, on it or inside it; null
    /// when none has. A sheet's Enter takes it as the control the press was made in.</summary>
    internal static FrameworkElement? ControlWithTheKeys(params FrameworkElement[] controls) =>
        Keyboard.FocusedElement is FrameworkElement focused
            ? Array.Find(controls, control => ReferenceEquals(control, focused) || control.IsAncestorOf(focused))
            : null;

    /// <summary>#2233: whether the keys have left <paramref name="pressedIn"/>, the control that
    /// <see cref="ControlWithTheKeys"/> named at the press, by the rule of the overload that
    /// follows. With none named, any live control in the sheet is another.</summary>
    internal static bool KeysLeftTheControl(FrameworkElement sheet, FrameworkElement? pressedIn) =>
        KeysLeftTheControl(sheet, element => ReferenceEquals(element, pressedIn));

    /// <summary>#2233: the one rule for every act a sheet holds back on Enter: it runs only while
    /// the keys are still in the control they were pressed in. The sheet holds the press, so keys
    /// moved inside it, by UI Automation with no key, do not drop it (<see cref="HoldBack"/>), and
    /// a reader who moved them to another control in the sheet has left what the press was for.
    /// They have left when they are on a live element in <paramref name="sheet"/> that is not the
    /// sheet, and neither is nor lies inside an element <paramref name="isTheControl"/> names. Keys
    /// on the sheet itself, which holds them while no row can, or on an element a republish
    /// detached, were moved by no reader, and have not left. A sheet whose republish queues the
    /// keys' landing asks that first.</summary>
    internal static bool KeysLeftTheControl(FrameworkElement sheet, Func<DependencyObject, bool> isTheControl)
    {
        if (Keyboard.FocusedElement is not FrameworkElement focused
            || ReferenceEquals(focused, sheet)
            || !sheet.IsAncestorOf(focused))
        {
            return false;
        }

        for (DependencyObject? at = focused; at is not null && !ReferenceEquals(at, sheet); at = VisualTreeHelper.GetParent(at))
        {
            if (isTheControl(at))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether the key is Enter. One an IME takes is: the Enter that commits a
    /// composition is a press made in the text, and its repeats after the commit type new lines
    /// as they did. One with Alt down is too: it is still the same key held.</summary>
    private static bool IsEnter(KeyEventArgs e) => TheKeyOf(e) == Key.Enter;

    /// <summary>The key itself, where an IME takes it or Alt is down.</summary>
    private static Key TheKeyOf(KeyEventArgs e) => e.Key switch
    {
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.System => e.SystemKey,
        Key key => key,
    };

    /// <summary>The keys that only change what others do. Caps Lock is one: it types nothing
    /// and is no part of a chord. NVDA's own key is not seen here when NVDA takes it, and is
    /// Insert or Caps Lock when it is let through; Insert is another key.</summary>
    private static bool IsAModifier(Key key) => key
        is Key.LeftShift or Key.RightShift
        or Key.LeftCtrl or Key.RightCtrl
        or Key.LeftAlt or Key.RightAlt
        or Key.LWin or Key.RWin
        or Key.CapsLock;

    private static bool IsRaw(MSG message) => ((long)message.lParam & PreviousKeyState) != 0;

    private static State Current => t_state ??= new State();

    private static void SawUp(KeyEventArgs e)
    {
        MSG message = ComponentDispatcher.CurrentKeyboardMessage;
        if (message.message is not (WmKeyUp or WmSysKeyUp) || !IsEnter(e))
        {
            return;
        }

        State state = Current;
        if (!state.HasRead(e, message))
        {
            state.Rule.Up(message.time, e.OriginalSource);
            state.Remember(e, message, EnterPress.New);
        }
    }

    // --- How the keyboard repeats ---

    private const uint SpiGetFilterKeys = 0x0032;
    private const uint FilterKeysOn = 0x0001;

    [ThreadStatic]
    private static KeyRepeat? t_repeatForTests;

    /// <summary>A fact's own keyboard, in place of the machine's.</summary>
    internal static KeyRepeat? RepeatForTests
    {
        set => t_repeatForTests = value;
    }

    /// <summary>The reader's own settings: Filter Keys' when it is on and repeats, else the
    /// keyboard's. Speed 0 to 31 is about 2.5 to 30 repeats a second, and delay 0 to 3 is about
    /// 250 to 1000 ms.</summary>
    private static KeyRepeat TheKeyboardsRepeat()
    {
        if (t_repeatForTests is { } set)
        {
            return set;
        }

        var filter = new FilterKeys { Size = (uint)Marshal.SizeOf<FilterKeys>() };
        if (SystemParametersInfo(SpiGetFilterKeys, filter.Size, ref filter, 0)
            && (filter.Flags & FilterKeysOn) != 0
            && filter.RepeatMs > 0)
        {
            return new KeyRepeat((int)Math.Min(filter.DelayMs, 20_000), (int)Math.Min(filter.RepeatMs, 20_000));
        }

        double perSecond = 2.5 + (Math.Clamp(SystemParameters.KeyboardSpeed, 0, 31) * 27.5 / 31);
        return new KeyRepeat(250 * (Math.Clamp(SystemParameters.KeyboardDelay, 0, 3) + 1), (int)Math.Round(1000 / perSecond));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FilterKeys
    {
        public uint Size;
        public uint Flags;
        public uint WaitMs;
        public uint DelayMs;
        public uint RepeatMs;
        public uint BounceMs;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref FilterKeys value, uint update);

    // --- The Enter held back ---

    [ThreadStatic]
    private static Action<Action>? t_waitForTests;

    /// <summary>Takes what a fact ends the wait with, in place of a timer. No clock then ends
    /// it.</summary>
    internal static Action<Action>? WaitForTests
    {
        set => t_waitForTests = value;
    }

    private sealed class State
    {
        private KeyEventArgs? _event;
        private MSG _message;

        internal HeldEnterRule Rule { get; } = new();

        internal EnterPress Press { get; private set; }

        internal bool AtAHoldsPace { get; private set; }

        internal HeldBackPress? HeldBack { get; set; }

        /// <summary>Whether the event was read already: the same event further along its route,
        /// or the KeyDown WPF makes from a PreviewKeyDown of the same message.</summary>
        internal bool HasRead(KeyEventArgs e, MSG message) =>
            _event is { } read
            && (ReferenceEquals(read, e)
                || (read.RoutedEvent == Keyboard.PreviewKeyDownEvent && e.RoutedEvent == Keyboard.KeyDownEvent
                    && message.hwnd == _message.hwnd && message.message == _message.message && message.time == _message.time
                    && message.wParam == _message.wParam && message.lParam == _message.lParam));

        internal void Remember(KeyEventArgs e, MSG message, EnterPress press, bool atAHoldsPace = false)
        {
            _event = e;
            _message = message;
            Press = press;
            AtAHoldsPace = atAHoldsPace;
        }

        internal void LetTheHeldBackAct()
        {
            HeldBackPress? press = HeldBack;
            LetTheHeldBackGo();
            press?.Act();
        }

        /// <summary>What was held back is dropped, not done, and the Enter in doubt counts as a
        /// press, as when it acts.</summary>
        internal void LetTheHeldBackGo()
        {
            DropTheHeldBack();
            if (Rule.InDoubt)
            {
                Rule.TheDoubtWasAPress();
            }
        }

        internal void DropTheHeldBack()
        {
            HeldBack?.StopWaiting();
            HeldBack = null;
        }
    }

    private sealed class HeldBackPress
    {
        private readonly State _state;
        private readonly bool _actsWhenTheKeysLeave;
        private readonly DispatcherTimer? _timer;

        internal HeldBackPress(State state, UIElement owner, Action act, bool actsWhenTheKeysLeave)
        {
            _state = state;
            Owner = owner;
            Act = act;
            _actsWhenTheKeysLeave = actsWhenTheKeysLeave;
            owner.LostKeyboardFocus += Owner_LostKeyboardFocus;
            owner.PreviewMouseDown += Owner_PreviewMouseDown;
            if (t_waitForTests is { } wait)
            {
                wait(TheWaitEnded);
                return;
            }

            // Background runs after input: when the thread is late, a repeat already in its
            // queue is read before the wait ends.
            _timer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(TheKeyboardsRepeat().LongestGap),
            };
            _timer.Tick += Timer_Tick;
            _timer.Start();
        }

        internal UIElement Owner { get; }

        internal Action Act { get; }

        /// <summary>Whether it is a line the reader typed, which is still typed when the keys
        /// leave, and when Escape comes.</summary>
        internal bool ActsWhenTheKeysLeave => _actsWhenTheKeysLeave;

        internal void StopWaiting()
        {
            _timer?.Stop();
            Owner.LostKeyboardFocus -= Owner_LostKeyboardFocus;
            Owner.PreviewMouseDown -= Owner_PreviewMouseDown;
        }

        private void Timer_Tick(object? sender, EventArgs e) => TheWaitEnded();

        private void TheWaitEnded()
        {
            if (ReferenceEquals(_state.HeldBack, this))
            {
                _state.LetTheHeldBackAct();
            }
        }

        private void Owner_PreviewMouseDown(object sender, MouseButtonEventArgs e) => TheWaitEnded();

        private void Owner_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (Owner.IsKeyboardFocusWithin)
            {
                return;
            }

            if (_actsWhenTheKeysLeave)
            {
                TheWaitEnded();
                EndThePressIn(Owner);
            }
            else
            {
                _state.DropTheHeldBack();
            }
        }
    }
}
