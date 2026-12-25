// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace SlateWindows.Tests;

/// <summary>
/// Keys with the message times a fact gives them (plan 47 CB-46, #2222). Each is a key message
/// handed to WPF's own thread-message route (<see cref="ComponentDispatcher.RaiseThreadMessage"/>),
/// which the message loop gives every message it takes, so the previous-key-state bit and the
/// message time are the fact's own and no fact waits on a clock. <see cref="HeldKeys"/> posts
/// its keys, and a posted message's time is Windows' own.
///
/// While it lives, the held-key rule reads this keyboard (500 ms to the first repeat, then
/// 33 ms, as in the recordings, unless the fact names another), and an Enter held back waits
/// for <see cref="NoOtherEnterCame"/> in place of its timer.
/// </summary>
internal sealed class TimedKeys : IDisposable
{
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int PreviousKeyState = 1 << 30;
    private const int TransitionState = 1 << 31;
    private const int Start = 1_000_000;

    private readonly Window _window;
    private Action? _waitEnds;

    public TimedKeys(Window window, int delay = 500, int interval = 33)
    {
        _window = window;
        HeldKey.RepeatForTests = new KeyRepeat(delay, interval);
        HeldKey.WaitForTests = waitEnds => _waitEnds = waitEnds;
    }

    /// <summary>One key-down, <paramref name="at"/> milliseconds into the fact.
    /// <paramref name="raw"/> sets the previous-key-state bit, as the keyboard's own repeats
    /// do. <paramref name="alt"/> sends the message Windows sends for a key with Alt down, and for
    /// Alt itself, which WPF hands on as <see cref="Key.System"/>.</summary>
    public void Down(int at, Key key = Key.Enter, bool raw = false, bool alt = false) =>
        Send(alt ? WmSysKeyDown : WmKeyDown, key, at, raw ? PreviousKeyState : 0);

    public void Up(int at, Key key = Key.Enter) => Send(WmKeyUp, key, at, PreviousKeyState | TransitionState);

    /// <summary>A key-down and a key-up in one step of the message clock, as NVDA sends in place
    /// of an Enter pressed in a text.</summary>
    public void Pair(int at)
    {
        Down(at);
        Up(at);
    }

    /// <summary><paramref name="count"/> pairs, 47 ms apart, the middle of what was
    /// recorded.</summary>
    public void Pairs(int from, int count)
    {
        for (int index = 0; index < count; index++)
        {
            Pair(from + (47 * index));
        }
    }

    /// <summary>NVDA takes over a hold whose press the keyboard sent itself: the key-up with no
    /// press where it arrives, then the pairs.</summary>
    public void PairsAfterARawPress(int from, int count)
    {
        Up(from);
        Pairs(from, count);
    }

    /// <summary>The keyboard's own repeats.</summary>
    public void RawRepeats(int from, int count)
    {
        for (int index = 0; index < count; index++)
        {
            Down(from + (33 * index), raw: true);
        }
    }

    /// <summary>Whether an Enter was held back.</summary>
    public bool HeldOneBack => _waitEnds is not null;

    /// <summary>The wait of an Enter held back ends with no other Enter.</summary>
    public void NoOtherEnterCame()
    {
        Assert.True(_waitEnds is not null, "no Enter was held back");
        Action ends = _waitEnds!;
        _waitEnds = null;
        ends();
        PumpedDispatcher.Drain();
    }

    public void Dispose()
    {
        HeldKey.RepeatForTests = null;
        HeldKey.WaitForTests = null;
    }

    private void Send(int message, Key key, int at, int state)
    {
        IntPtr handle = new WindowInteropHelper(_window).Handle;
        Assert.True(handle != IntPtr.Zero, "the window has no handle to send a key to");
        int code = KeyInterop.VirtualKeyFromKey(key);
        var sent = new MSG
        {
            hwnd = handle,
            message = message,
            wParam = (IntPtr)code,
            lParam = (IntPtr)(1 | (((int)MapVirtualKey((uint)code, 0) & 0xFF) << 16) | state),
            time = Start + at,
        };
        _ = ComponentDispatcher.RaiseThreadMessage(ref sent);
        PumpedDispatcher.Drain();
    }

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);
}

/// <summary>
/// While it lives, an IME takes every Enter. The press is marked as WPF marks one that an IME
/// takes, and its KeyDown is taken, so it types no line itself. An Enter stopped on its way to the
/// text never gets that far, and is not counted.
/// </summary>
internal sealed class ImeTakingEnter : IDisposable
{
    private static readonly MethodInfo Mark = typeof(KeyEventArgs).GetMethod("MarkImeProcessed", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("KeyEventArgs.MarkImeProcessed is gone; the IME facts need another way in");

    public ImeTakingEnter() => InputManager.Current.PreProcessInput += Take;

    public int Taken { get; private set; }

    public void Dispose() => InputManager.Current.PreProcessInput -= Take;

    private void Take(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is not KeyEventArgs key)
        {
            return;
        }

        if (key.RoutedEvent == Keyboard.PreviewKeyDownEvent && key.Key == Key.Enter)
        {
            _ = Mark.Invoke(key, null);
        }
        else if (key.RoutedEvent == Keyboard.KeyDownEvent && key.Key == Key.ImeProcessed)
        {
            key.Handled = true;
            Taken++;
        }
    }
}
