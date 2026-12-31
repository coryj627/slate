// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Input;

namespace SlateWindows;

/// <summary>
/// Plan 47 CB-46, 46-51b (#2190): whether a held key has said the busy sentence yet. While
/// the chords say wait, a hold says it once, at its first press, and its repeats say nothing.
/// The rule keeps one key, as the window did before the rule was a type of its own: a second
/// key pressed during a hold takes the mark, so the first key's next repeat says the sentence
/// again. The mark ends when its key goes up, by the window's own key-up route or under the
/// seal, which takes the release first; when the window deactivates, since a key let go in
/// another window sends this one no release; and when the keys go to another source. A
/// context menu's release never reaches the window, since its key events stop at its popup;
/// a menu bar submenu and a combo box's list do route theirs to the window, so there the
/// mark ends early, and a key still held as the keys come back says the sentence once more.
/// A press after the mark ends is a new hold.
/// </summary>
internal sealed class WaitSaidThisHold
{
    private Key? _marked;

    /// <summary>Whether this press of <paramref name="key"/> begins a hold that has not said
    /// the sentence yet, and marks it so; false for a repeat of that hold.</summary>
    public bool SayOnPress(Key key)
    {
        if (_marked == key)
        {
            return false;
        }

        _marked = key;
        return true;
    }

    /// <summary><paramref name="key"/> went up. A release of the marked key ends its hold;
    /// another key's leaves the mark.</summary>
    public void Released(Key key)
    {
        if (_marked == key)
        {
            _marked = null;
        }
    }

    /// <summary>The window let the keys go and no release may follow, so the next press of
    /// any key begins a new hold.</summary>
    public void Forget() => _marked = null;
}
