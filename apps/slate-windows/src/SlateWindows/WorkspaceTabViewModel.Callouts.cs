// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows;

/// <summary>
/// Plan 47 CB-26 (#1775, the owner's answer 7): the open tab's callout fold
/// choices. The store lives on the tab, so a rescan reload (which replaces
/// the tab's reading model), a mode switch and a tab switch keep it; an
/// in-place navigation to another note clears it (<see cref="ReplaceItem"/>),
/// and reopening the note starts a new tab with an empty store. It is the one
/// source of truth for a fold: a toggle reads and writes it at once, so two
/// quick presses fold and unfold, and a callout's element reports its state
/// from it. Slate never writes fold state into the note.
/// </summary>
internal sealed partial class WorkspaceTabViewModel
{
    private readonly Dictionary<string, bool> _calloutFolds = new(StringComparer.Ordinal);

    /// <summary>The reader's fold choice for a callout key, or null when the
    /// reader has made none and the authored marker holds.</summary>
    internal bool? CalloutFoldChoice(string key) =>
        _calloutFolds.TryGetValue(key, out bool folded) ? folded : null;

    internal void SetCalloutFold(string key, bool folded) => _calloutFolds[key] = folded;

    /// <summary>The delta red team's F2: puts a choice back as it was before a
    /// fold whose rebuild failed; null is no choice, so the authored marker
    /// holds again.</summary>
    internal void PutCalloutFoldBack(string key, bool? choice)
    {
        if (choice is { } folded)
        {
            _calloutFolds[key] = folded;
        }
        else
        {
            _ = _calloutFolds.Remove(key);
        }
    }

    internal void ClearCalloutFolds() => _calloutFolds.Clear();
}
