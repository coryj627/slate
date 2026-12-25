// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows;

/// <summary>What an Enter key-down is.</summary>
internal enum EnterPress
{
    /// <summary>A new press. It acts.</summary>
    New,

    /// <summary>The key held down repeating, its press made in the same place.</summary>
    Repeat,

    /// <summary>The key held down, its press made somewhere else.</summary>
    FromElsewhere,

    /// <summary>Either a new press or the first sign of a hold that began somewhere else. The
    /// next Enter, or its absence for one repeat interval, tells which.</summary>
    InDoubt,
}

/// <summary>How the keyboard repeats a held key, in milliseconds.</summary>
internal readonly record struct KeyRepeat(int DelayMs, int IntervalMs)
{
    /// <summary>How far a repeat may stray from the interval. Measured under NVDA with a 33 ms
    /// interval, repeats came 31 to 63 ms apart by message time: the message clock steps by
    /// about 16 ms, and NVDA's own work adds to each. Windows' interval is nominal too, to
    /// about a fifth. The 60 ms covers the first two and the quarter the last.</summary>
    private int Margin => 60 + (IntervalMs / 4);

    /// <summary>The longest gap between two repeats of one hold.</summary>
    internal int LongestGap => IntervalMs + Margin;

    /// <summary>Whether a gap is one repeat interval, within the margin.</summary>
    internal bool IsARepeatsGap(int gap) => gap >= IntervalMs - Margin && gap <= LongestGap;

    /// <summary>The longest wait for a hold's first repeat: the keyboard's delay, nominal to
    /// about a fifth, and what a screen reader adds while it reads what has just opened.</summary>
    internal int LongestDelay => (DelayMs * 5 / 4) + 200;

    /// <summary>Whether a gap is the delay before a hold's first repeat.</summary>
    internal bool IsAFirstRepeatsGap(int gap) => gap >= (DelayMs * 3 / 4) - 60 && gap <= LongestDelay;

    /// <summary>Whether a gap is where the first repeat of a hold from a field falls. By NVDA's log,
    /// with a 500 ms delay, it came 499 to 519 ms after the press. The message clock steps by about
    /// 16 ms, so the edges stand between two of its steps: 480 to 540 takes in 484 to 531.</summary>
    internal bool IsWhereTheFirstRepeatFalls(int gap) => gap >= DelayMs - 20 && gap <= DelayMs + 40;

    /// <summary>Whether the key repeats as slowly as a finger presses. The pace then can't tell
    /// a hold from presses, and a reader who chose slow keys must not lose a press.</summary>
    internal bool IsAsSlowAsPresses => IntervalMs > 200;
}

/// <summary>
/// Plan 47 CB-46 (#2222): tells a new Enter from one held down since before the keys came here,
/// from the key messages alone: down or up, the message's own time, the previous-key-state bit
/// (lParam bit 30), and which element had the keys.
///
/// The bit is enough for a keyboard's own messages. A screen reader can send its own instead.
/// NVDA 2026.3.1 binds Enter in a text: it keeps each repeat from the program and sends a key-down
/// and a key-up in its place, so every repeat has the bit clear. Measured: a hold that began on
/// a row reaches the text as a key-up with no press there, then a key-down with the same
/// message time, then such pairs one repeat interval apart. A hold that began in a field, where
/// the press was a pair too, has no such key-up: its first repeat looks like a new press.
///
/// Such a hold can also cross into a grid or a list, where NVDA leaves Enter to the keyboard.
/// NVDA then keeps the finger's key-up too, and Windows still holds Enter down. The reader's next
/// press comes with the bit set or, in a text, as a key-up and a pair. Neither is a repeat.
///
/// A modifier going down says little. The reader may press Shift with Enter still held, and the
/// hold goes on. Or Ctrl begins the reader's next press, Ctrl+Enter, and after a hold that crossed
/// that press has the bit set. Within a hold's own time nothing tells the two apart but the next
/// Enter, so the first after a modifier is in doubt. NVDA leaves
/// Shift+Enter and Ctrl+Enter in a text to the keyboard, so while one is down a hold's repeats come
/// as the keyboard's own there too.
///
/// A hold from a field may also end after one repeat. Nothing follows it then, as nothing follows
/// a press, and NVDA keeps the finger's key-up, so silence says neither. The owner's call
/// (2026-12-24): an Enter dropped is better than a slightly long press adding a blank line. So one
/// that comes just where the first repeat falls, after a press that was a pair, is the repeat.
///
/// It reads no clock and no setting, so a fact can hand it a recorded hold.
/// </summary>
internal sealed class HeldEnterRule
{
    /// <summary>Two messages in one step of the message clock or in neighbouring ones (a step is
    /// 15 or 16 ms). Between a finger's key-up and its next key-down lies more.</summary>
    private const int SameStep = 20;

    /// <summary>A key-up this soon after its key-down is a pair a program sent. It says nothing
    /// about the finger. A pair's two halves were at most 16 ms apart, and a finger's tap is
    /// longer.</summary>
    private const int Pair = 45;

    /// <summary>Where the last press was made. Null once the key is let go, or the place shows
    /// something else.</summary>
    private WeakReference<object>? _origin;

    /// <summary>Where the Enter in doubt arrived.</summary>
    private WeakReference<object>? _doubted;

    /// <summary>Where a hold from elsewhere last arrived, or an Enter that may be one's repeat,
    /// while no key-up has followed.</summary>
    private WeakReference<object>? _wentOnIn;

    private bool _seen;
    private int _last;
    private bool _lastWasRaw;

    /// <summary>Enter's last message was a key-down, so Windows holds it down.</summary>
    private bool _down;

    /// <summary>Another key went down while Windows held Enter. A held key stops repeating then,
    /// so the next Enter is a press, whatever its bit says.</summary>
    private bool _pressIsNext;

    /// <summary>The last Enter was a press, with no repeat after it yet.</summary>
    private bool _noRepeatYet;

    /// <summary>The last Enter's key-up came in the same step, so a program sent both. A finger's
    /// key-up comes later and ends its hold.</summary>
    private bool _lastWasAPair;

    /// <summary>The last press came after an Enter pressed somewhere else that nothing showed
    /// let go. Pairs crowded in behind it say it was that Enter's repeat.</summary>
    private bool _unsure;

    /// <summary>The last two Enters came one repeat interval apart with the bit clear: a
    /// program's pairs of one hold.</summary>
    private bool _run;

    /// <summary>The hold that goes on began somewhere else, and its repeats come as
    /// pairs.</summary>
    private bool _outside;

    /// <summary>When a key-up came with no press where it arrived.</summary>
    private int? _strayUp;

    /// <summary>That key-up came in another place than the one the hold had gone on in, and NVDA
    /// had trapped the key.</summary>
    private bool _strayUpCrossed;

    /// <summary>A pair has come since the hold's press, so NVDA has the key and keeps the
    /// finger's key-up from Windows. Until then a key-up with no press where it arrives is
    /// NVDA's own, however late: it sends one as it takes the key.</summary>
    private bool _trapped;

    private bool _letGo;

    /// <summary>A modifier has gone down since the last Enter key-down.</summary>
    private bool _modifier;

    /// <summary>Windows held Enter down when one did.</summary>
    private bool _downAtTheModifier;

    /// <summary>When an Enter key-up came after the last of them.</summary>
    private int? _upSinceTheModifier;

    internal bool InDoubt { get; private set; }

    /// <summary>Whether an Enter key-down now goes on with the hold that the one in doubt would
    /// be part of.</summary>
    internal bool GoesOnWithTheDoubt(int time, bool raw, KeyRepeat repeat) =>
        InDoubt && ((raw && !(_modifier && unchecked(time - _last) > repeat.LongestGap))
            || CrowdsTheLast(time, raw) || repeat.IsARepeatsGap(unchecked(time - _last)));

    /// <summary>Whether an Enter key-down now comes at a hold's pace, wherever the last one came:
    /// within a repeat's longest gap of it, or, after a press that was a pair, where a hold's first
    /// repeat falls. Another key since, or a finger's key-up, ends the hold. It is asked ahead of
    /// <see cref="Down"/>, which then takes this Enter for the last, and it changes no answer
    /// of that. A press can come at this pace too, so it is only for a surface that loses
    /// nothing by it.</summary>
    internal bool IsAtAHoldsPace(int time, KeyRepeat repeat)
    {
        int gap = unchecked(time - _last);
        return _seen && !_letGo && gap >= 0
            && (gap <= repeat.LongestGap
                || (_lastWasAPair && _noRepeatYet && !_run && repeat.IsWhereTheFirstRepeatFalls(gap)));
    }

    /// <summary>An Enter key-down. <paramref name="raw"/> is the previous-key-state bit.</summary>
    internal EnterPress Down(int time, object? place, bool raw, KeyRepeat repeat)
    {
        if (InDoubt && !GoesOnWithTheDoubt(time, raw, repeat))
        {
            TheDoubtWasAPress();
        }

        int gap = unchecked(time - _last);
        if (_modifier && _seen && gap > Math.Max(repeat.LongestGap, repeat.LongestDelay))
        {
            TheModifierEndedTheHold();
        }

        bool repeats = _seen && repeat.IsARepeatsGap(gap);
        bool crowds = CrowdsTheLast(time, raw);
        bool here = IsOrigin(place);
        EnterPress press;
        if (InDoubt)
        {
            // The one in doubt was a repeat, and so is this.
            press = EnterPress.FromElsewhere;
            _outside = true;
        }
        else if (_pressIsNext)
        {
            press = EnterPress.New;
        }
        else if (raw && !(gap > repeat.LongestGap && (_outside || (_modifier && _seen && !_noRepeatYet))))
        {
            press = here && !_outside ? EnterPress.Repeat : EnterPress.FromElsewhere;
        }
        else if (raw)
        {
            // Later than a repeat. After a hold NVDA took over, or with a modifier down since, one
            // with the bit set may be the reader's next press. Where the last press was made it
            // acts either way.
            press = gap > repeat.LongestDelay || (here && !_outside) ? EnterPress.New : EnterPress.InDoubt;
        }
        else if (_strayUp is { } up && unchecked(time - up) <= SameStep && NvdaTookTheHoldOver(gap, repeat))
        {
            press = EnterPress.FromElsewhere;
            _outside = true;
        }
        else if (_strayUp is { } late && unchecked(time - late) <= SameStep && gap <= repeat.LongestDelay && !crowds)
        {
            // Later than a repeat: NVDA taking the hold over late, while it reads what has just
            // opened, or the reader's next press. The next Enter tells.
            press = EnterPress.InDoubt;
        }
        else if (_outside)
        {
            press = repeats || crowds ? EnterPress.FromElsewhere
                : gap > repeat.LongestGap && gap <= repeat.LongestDelay ? EnterPress.InDoubt
                : EnterPress.New;
        }
        else if (crowds)
        {
            // No finger presses twice in 20 ms. NVDA sends the repeats it had to queue, or
            // another program types with Enter.
            press = here && !_unsure ? EnterPress.Repeat : EnterPress.FromElsewhere;
            _outside = press == EnterPress.FromElsewhere;
        }
        else if (_run && !_letGo && !here && gap <= repeat.LongestDelay && !repeat.IsAsSlowAsPresses)
        {
            press = repeats ? EnterPress.FromElsewhere : EnterPress.InDoubt;
            _outside = repeats;
        }
        else if (_seen && _noRepeatYet && !_letGo && !here && repeat.IsAFirstRepeatsGap(gap))
        {
            // With slow keys a press can come just there, and a reader who chose them must not
            // lose it.
            _outside = _lastWasAPair && repeat.IsWhereTheFirstRepeatFalls(gap) && !repeat.IsAsSlowAsPresses;
            press = _outside ? EnterPress.FromElsewhere : EnterPress.InDoubt;
        }
        else
        {
            press = EnterPress.New;
        }

        if (press == EnterPress.InDoubt && repeat.IsAsSlowAsPresses)
        {
            press = EnterPress.New;
        }

        if (press == EnterPress.FromElsewhere && _modifier && _seen && !crowds)
        {
            // A modifier has gone down since the last Enter. The hold may go on, or this may be the
            // reader's next press after a hold whose key-up NVDA kept: Ctrl+Enter, or Enter after
            // the tap of Ctrl that stops speech. If the hold goes on, its next repeat drops this
            // one. With slow keys too, where a press here would let every later repeat in.
            press = EnterPress.InDoubt;
        }

        InDoubt = press == EnterPress.InDoubt;
        if (press == EnterPress.New)
        {
            _unsure = _seen && !_letGo && !here;
            _run = repeats && !raw && !_letGo;
            _noRepeatYet = true;
            _outside = false;
            _trapped = false;
            _origin = Hold(place);
        }
        else if (InDoubt)
        {
            _doubted = Hold(place);
        }
        else
        {
            _run = press == EnterPress.Repeat && !raw;
            _noRepeatYet = false;
        }

        _wentOnIn = press is EnterPress.FromElsewhere or EnterPress.InDoubt ? Hold(place) : null;
        _seen = true;
        _last = time;
        _lastWasRaw = raw;
        _lastWasAPair = false;
        _down = true;
        _pressIsNext = false;
        _strayUp = null;
        _letGo = false;
        ForgetTheModifier();
        return press;
    }

    /// <summary>An Enter key-up.</summary>
    internal void Up(int time, object? place)
    {
        if (_modifier)
        {
            _upSinceTheModifier = time;
        }

        _lastWasAPair |= _seen && _down && !_lastWasRaw && unchecked(time - _last) <= SameStep;
        bool pair = _seen && !_lastWasRaw && unchecked(time - _last) <= Pair;
        _trapped = _trapped || pair;
        _strayUp = IsOrigin(place) || (InDoubt && Is(_doubted, place)) ? null : time;
        _strayUpCrossed = _trapped && _wentOnIn is not null && !Is(_wentOnIn, place);
        _wentOnIn = null;
        _down = false;
        if (!_seen || pair)
        {
            return;
        }

        // The finger let go, or a screen reader took the hold over. A key-down in the same step
        // tells the second.
        _letGo = true;
        _outside = false;
        _origin = null;
    }

    /// <summary>A modifier went down. It ends nothing yet: the next Enter's time says whether the
    /// hold went on.</summary>
    internal void Modifier()
    {
        _modifier = true;
        _downAtTheModifier |= _down;
        _upSinceTheModifier = null;
    }

    /// <summary>Another key went down, so no hold of Enter goes on.</summary>
    internal void AnotherKey()
    {
        _pressIsNext = _down || _downAtTheModifier || _pressIsNext;
        InDoubt = false;
        _seen = false;
        _run = false;
        _noRepeatYet = false;
        _unsure = false;
        _outside = false;
        _trapped = false;
        _strayUp = null;
        _wentOnIn = null;
        _origin = null;
        ForgetTheModifier();
    }

    /// <summary>No hold goes this long without an Enter, so the modifier counts as another key,
    /// from when it went down. An Enter key-up since then still stands.</summary>
    private void TheModifierEndedTheHold()
    {
        int? up = _upSinceTheModifier;
        AnotherKey();
        _strayUp = up;
        _strayUpCrossed = false;
    }

    private void ForgetTheModifier()
    {
        _modifier = false;
        _downAtTheModifier = false;
        _upSinceTheModifier = null;
    }

    /// <summary>No Enter followed the one in doubt in time: it was a new press, made where it
    /// arrived.</summary>
    internal void TheDoubtWasAPress()
    {
        InDoubt = false;
        _outside = false;
        _run = false;
        _noRepeatYet = true;
        _unsure = true;
        _origin = _doubted;
    }

    /// <summary>The place no longer has the press: the keys left it, or it shows something
    /// else.</summary>
    internal void EndThePressIn(Predicate<object> place)
    {
        if (_origin is { } origin && origin.TryGetTarget(out object? pressed) && place(pressed))
        {
            _origin = null;
        }
    }

    /// <summary>Whether a key-up and a key-down in one step are NVDA taking a hold over. It sends
    /// the same two for a real press in a text when it had kept the key-up of a hold that crossed
    /// into a grid, which takes a hold it had already trapped. Of those, a takeover comes where
    /// the hold was going on, or one repeat after its last sign. With slow keys a press can come
    /// that soon, so only the place counts.</summary>
    private bool NvdaTookTheHoldOver(int gap, KeyRepeat repeat) =>
        !_strayUpCrossed || (!repeat.IsAsSlowAsPresses && gap <= repeat.LongestGap);

    /// <summary>Whether a program's pair comes in one step with the last one. The key-up between
    /// them has to have been seen: with none, the first one's went to a native box, and this is
    /// the next press.</summary>
    private bool CrowdsTheLast(int time, bool raw) =>
        _seen && !raw && !_lastWasRaw && !_down && unchecked(time - _last) is >= 0 and <= SameStep;

    private bool IsOrigin(object? place) => Is(_origin, place);

    private static bool Is(WeakReference<object>? held, object? place) =>
        place is not null && held is not null && held.TryGetTarget(out object? target) && ReferenceEquals(target, place);

    private static WeakReference<object>? Hold(object? place) => place is null ? null : new WeakReference<object>(place);
}
