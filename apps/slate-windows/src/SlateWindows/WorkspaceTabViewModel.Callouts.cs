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
    /// <summary>Plan 47 CB-46 46-73: how many dropped callouts the tab keeps
    /// (<see cref="_calloutsRetired"/>). The store's choices bound the list
    /// already: a callout the reader never folded or opened comes back at its
    /// marker either way, so it is not kept, and the store grows only by the
    /// reader's own folds. This caps the list for a reader who folded many
    /// callouts that later left (a long note that crosses the render limit,
    /// say), so the match's extra pass stays small; past it, the oldest goes
    /// first.</summary>
    internal const int RetiredCalloutBound = 64;

    /// <summary>Plan 47 CB-46 46-73: how many title comparisons the match
    /// makes for one type and marker, its leftovers on each side multiplied
    /// (64 by 64). Past it no title is compared, and the leftovers pair only
    /// with one whose body is the same (<see cref="PairLeftovers"/>), which
    /// keeps the folds when one change rewrites every title of a long note
    /// and leaves the text, so a match never makes more title comparisons
    /// than this per kind.</summary>
    internal const int TitleComparisonBound = 4096;

    private readonly Dictionary<string, bool> _calloutFolds = new(StringComparer.Ordinal);

    /// <summary>Plan 47 CB-46 46-73 (#1955, the owner's answer to 7269240331
    /// point 1): the callouts of the last build that completed, in the order
    /// it met them, each with the identity its fold is stored under. Empty
    /// until a build completes, and again after an in-place navigation; a
    /// rescan reload keeps it with the store.</summary>
    private CalloutMatch _calloutsShown = CalloutMatch.None;

    /// <summary>Plan 47 CB-46 46-73: the callouts that completed builds
    /// dropped and that the store holds a fold choice for, the most recent
    /// first, each with its shape and identity. One that comes back with the
    /// same type, marker and title (an undo, a cut pasted back, a type change
    /// undone, a note that crosses the render limit and comes back) takes its
    /// identity again, and so its fold, as it did when the key held the
    /// title. Cleared with the store, so one from another note never
    /// applies.</summary>
    private List<(CalloutShape Shape, long Identity)> _calloutsRetired = [];

    /// <summary>The last match no build has completed yet. A build of the
    /// same callouts (a fold's rebuild, the retry after a failure) reads the
    /// same identities from it, so a key a part-built document handed out
    /// still names its callout.</summary>
    private CalloutMatch? _calloutsMatched;

    /// <summary>The last identity handed out. It never restarts, so an
    /// identity never names a callout the store held for another note.</summary>
    private long _lastCalloutIdentity;

    /// <summary>Moves on at each in-place navigation, so a match made for the
    /// note before it is never recorded as shown.</summary>
    private int _calloutEpoch;

    /// <summary>Plan 47 CB-46 46-73: set when a missing tab is re-seated at
    /// its path, where another note may stand now, so the next match gives a
    /// callout an old identity only for the same type, marker and title,
    /// never for its place among the leftovers of its kind. Cleared when that
    /// match is recorded as shown, or with the store.</summary>
    private bool _calloutsMatchExactly;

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

    internal void ClearCalloutFolds()
    {
        _calloutFolds.Clear();
        _calloutsShown = CalloutMatch.None;
        _calloutsRetired = [];
        _calloutsMatched = null;
        _calloutsMatchExactly = false;
        _calloutEpoch++;
    }

    /// <summary>Plan 47 CB-46 46-73 (#1955): <see cref="ReplaceItem"/>'s
    /// re-seat of a missing tab keeps the store and the callouts last shown,
    /// as a same-item reload does, but the note at the path may be another
    /// one now: the next match pairs only callouts of the same type, marker
    /// and title, so no callout of that note takes a fold by its order
    /// alone.</summary>
    internal void MatchCalloutsExactlyNext()
    {
        _calloutsMatchExactly = true;
        _calloutsMatched = null;
    }

    /// <summary>Plan 47 CB-46 46-73 (#1955): gives each callout of a build
    /// (<paramref name="shapes"/>, in the order the build meets them) the
    /// identity of the callout it continues. <paramref name="bodies"/> holds a
    /// digest of each one's body in the same order, made on the fetch task
    /// (ReadingContentViewModel.CalloutBodyDigests). First a callout last
    /// shown with the same type, marker and title, in order; then one a
    /// completed build dropped with that same shape, the most recent first;
    /// then the callouts left over on each side with the same type and
    /// marker, paired by how alike their titles are, and where no title is
    /// close, only with one whose body is the same
    /// (<see cref="PairLeftovers"/>; none in the first match after a re-seat,
    /// <see cref="MatchCalloutsExactlyNext"/>); a callout still left over is
    /// new, so it starts at its authored marker. An edit elsewhere, a callout
    /// added, removed, moved or put back, a title edit and a change to every
    /// title of one type and marker each keep the folds on their callouts. A
    /// match no build has recorded is reused only for the same shapes and
    /// bodies.</summary>
    internal CalloutMatch MatchCallouts(IReadOnlyList<CalloutShape> shapes, IReadOnlyList<string> bodies)
    {
        var digests = new string?[shapes.Count];
        for (int at = 0; at < shapes.Count && at < bodies.Count; at++)
        {
            digests[at] = bodies[at];
        }
        if (_calloutsMatched is { } pending
            && pending.Shapes.SequenceEqual(shapes)
            && pending.Bodies.SequenceEqual(digests))
        {
            return pending;
        }
        CalloutShape[] shown = _calloutsShown.Shapes;
        var identities = new long[shapes.Count];
        var kept = new bool[shown.Length];
        var same = new Dictionary<CalloutShape, Queue<int>>();
        for (int at = 0; at < shown.Length; at++)
        {
            QueueFor(same, shown[at]).Enqueue(at);
        }
        for (int at = 0; at < shapes.Count; at++)
        {
            if (same.TryGetValue(shapes[at], out Queue<int>? queue) && queue.TryDequeue(out int was))
            {
                identities[at] = _calloutsShown.Identities[was];
                kept[was] = true;
            }
        }
        var dropped = new Dictionary<CalloutShape, Queue<long>>();
        foreach ((CalloutShape shape, long identity) in _calloutsRetired)
        {
            QueueFor(dropped, shape).Enqueue(identity);
        }
        for (int at = 0; at < shapes.Count; at++)
        {
            if (identities[at] == 0
                && dropped.TryGetValue(shapes[at], out Queue<long>? queue)
                && queue.TryDequeue(out long identity))
            {
                identities[at] = identity;
            }
        }
        if (!_calloutsMatchExactly)
        {
            PairLeftovers(shapes, digests, kept, identities);
        }
        for (int at = 0; at < shapes.Count; at++)
        {
            if (identities[at] == 0)
            {
                identities[at] = ++_lastCalloutIdentity;
            }
        }
        _calloutsMatched = new CalloutMatch([.. shapes], digests, identities, _calloutEpoch);
        return _calloutsMatched;
    }

    /// <summary>Plan 47 CB-46 46-73: records <paramref name="match"/> as the
    /// callouts shown, once the build that read it has built every one, and
    /// keeps the callouts it dropped that the store holds a choice for, ahead
    /// of those dropped before, up to <see cref="RetiredCalloutBound"/>. A
    /// build replaced halfway, or one that failed, never comes here, so the
    /// next match is made with the callouts still on screen; a match made
    /// before an in-place navigation is dropped.</summary>
    internal void CommitCallouts(CalloutMatch match)
    {
        if (match.Epoch != _calloutEpoch)
        {
            return;
        }
        var seen = new HashSet<long>(match.Identities);
        var retired = new List<(CalloutShape Shape, long Identity)>();
        for (int at = 0; at < _calloutsShown.Shapes.Length; at++)
        {
            Retire(retired, seen, _calloutsShown.Shapes[at], _calloutsShown.Identities[at]);
        }
        foreach ((CalloutShape shape, long identity) in _calloutsRetired)
        {
            Retire(retired, seen, shape, identity);
        }
        if (retired.Count > RetiredCalloutBound)
        {
            retired.RemoveRange(RetiredCalloutBound, retired.Count - RetiredCalloutBound);
        }
        _calloutsRetired = retired;
        _calloutsShown = match;
        _calloutsMatched = null;
        _calloutsMatchExactly = false;
    }

    /// <summary>Keeps a callout the committed match no longer shows, once,
    /// when the store holds a choice for it.</summary>
    private void Retire(
        List<(CalloutShape Shape, long Identity)> retired, HashSet<long> seen, CalloutShape shape, long identity)
    {
        if (seen.Add(identity) && _calloutFolds.ContainsKey(CalloutMatch.KeyOf(identity)))
        {
            retired.Add((shape, identity));
        }
    }

    /// <summary>Plan 47 CB-46 46-73 (#1955): pairs the callouts left over on
    /// each side with the same type and marker. First the pairs whose titles
    /// are close (<see cref="TitlesAreClose"/>), the most alike first; of
    /// pairs as alike, one whose bodies are the same first. Each tier of pairs
    /// as alike and as same is walked twice: the first walk takes only a pair
    /// that leaves at least as many untaken old callouts with the old
    /// callout's body as there are leftovers without a close title that hold
    /// it, and the second takes the rest, in order; when a tier cannot leave
    /// every such leftover its body, order decides. The body only orders
    /// pairs within a tier, this change's own rule and not the owner's:
    /// ranked above closeness it would give the fold to a title further away,
    /// as when "Meeting notes" is retitled "Meeting notes, Monday" and its
    /// body edited while a copy titled "Meeting minutes" keeps the old body.
    /// The count leaves old callouts to the leftovers that only their body
    /// can pair: "Meeting notes" is retitled "Standup" with its body kept
    /// while "Meeting minutes" is replaced by "Meeting agenda", as close to
    /// both, so "Meeting agenda" takes "Meeting minutes" and "Standup" keeps
    /// the fold. Then, the owner's call on 2026-12-28, a callout still left
    /// over takes a fold only from one whose body is the same, in order, past
    /// <see cref="TitleComparisonBound"/> too. Otherwise it is new and starts
    /// at its marker, and the callout it would have continued keeps its fold
    /// among those dropped (<see cref="CommitCallouts"/>), for when it is put
    /// back. So a callout retitled in the visit to the editor that adds
    /// another of its kind above it keeps its fold, and so does one deleted
    /// in the visit that adds another, when it comes back.</summary>
    private void PairLeftovers(IReadOnlyList<CalloutShape> shapes, string?[] bodies, bool[] kept, long[] identities)
    {
        CalloutShape[] shown = _calloutsShown.Shapes;
        string?[] shownBodies = _calloutsShown.Bodies;
        var oldOfKind = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int at = 0; at < shown.Length; at++)
        {
            if (!kept[at])
            {
                ListFor(oldOfKind, shown[at].Kind).Add(at);
            }
        }
        var newOfKind = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int at = 0; at < shapes.Count; at++)
        {
            if (identities[at] == 0 && oldOfKind.ContainsKey(shapes[at].Kind))
            {
                ListFor(newOfKind, shapes[at].Kind).Add(at);
            }
        }
        foreach ((string kind, List<int> news) in newOfKind)
        {
            List<int> olds = oldOfKind[kind];
            var taken = new bool[olds.Count];
            if ((long)news.Count * olds.Count <= TitleComparisonBound)
            {
                var close = new List<(int Alike, bool Same, int Now, int Was)>();
                var hasClose = new bool[news.Count];
                for (int now = 0; now < news.Count; now++)
                {
                    for (int was = 0; was < olds.Count; was++)
                    {
                        string title = shapes[news[now]].Title;
                        string old = shown[olds[was]].Title;
                        int alike = TitleAlike(title, old);
                        if (TitlesAreClose(alike, title, old))
                        {
                            close.Add((alike, SameBody(bodies[news[now]], shownBodies[olds[was]]), now, was));
                            hasClose[now] = true;
                        }
                    }
                }
                close.Sort((a, b) => a.Alike != b.Alike
                    ? b.Alike.CompareTo(a.Alike)
                    : a.Same != b.Same
                        ? b.Same.CompareTo(a.Same)
                        : a.Now != b.Now ? a.Now.CompareTo(b.Now) : a.Was.CompareTo(b.Was));
                // A leftover with no close title reaches a fold only by the
                // body pass below. For each body, demand counts those leftovers
                // that hold it and supply the untaken old callouts that hold it.
                // Each tier of pairs as alike and as same is walked twice: the
                // first walk takes a pair only if the old callout's body keeps
                // at least as much supply as demand once it is taken, the
                // second takes what is left, in order. Supply drops as old
                // callouts are taken, in both walks.
                var demand = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int now = 0; now < news.Count; now++)
                {
                    if (!hasClose[now] && bodies[news[now]] is { } needed)
                    {
                        demand[needed] = demand.GetValueOrDefault(needed) + 1;
                    }
                }
                var supply = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int was = 0; was < olds.Count; was++)
                {
                    if (shownBodies[olds[was]] is { } held)
                    {
                        supply[held] = supply.GetValueOrDefault(held) + 1;
                    }
                }
                int tier = 0;
                while (tier < close.Count)
                {
                    int next = tier + 1;
                    while (next < close.Count
                        && close[next].Alike == close[tier].Alike
                        && close[next].Same == close[tier].Same)
                    {
                        next++;
                    }
                    for (int walk = 0; walk < 2; walk++)
                    {
                        for (int at = tier; at < next; at++)
                        {
                            (int Alike, bool Same, int Now, int Was) pair = close[at];
                            string? wasBody = shownBodies[olds[pair.Was]];
                            if (identities[news[pair.Now]] != 0
                                || taken[pair.Was]
                                || (walk == 0 && wasBody is not null
                                    && supply[wasBody] - 1 < demand.GetValueOrDefault(wasBody)))
                            {
                                continue;
                            }
                            identities[news[pair.Now]] = _calloutsShown.Identities[olds[pair.Was]];
                            taken[pair.Was] = true;
                            if (wasBody is not null)
                            {
                                supply[wasBody]--;
                            }
                        }
                    }
                    tier = next;
                }
            }
            var sameBody = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            for (int was = 0; was < olds.Count; was++)
            {
                if (!taken[was] && shownBodies[olds[was]] is { } body)
                {
                    QueueFor(sameBody, body).Enqueue(olds[was]);
                }
            }
            foreach (int at in news)
            {
                if (identities[at] == 0
                    && bodies[at] is { } body
                    && sameBody.TryGetValue(body, out Queue<int>? queue)
                    && queue.TryDequeue(out int was))
                {
                    identities[at] = _calloutsShown.Identities[was];
                }
            }
        }
    }

    /// <summary>Plan 47 CB-46 46-73: how alike two titles are: the length of
    /// their longest common start, plus that of the longest common end of
    /// what is left, so no character counts twice.</summary>
    internal static int TitleAlike(string title, string old)
    {
        int shorter = Math.Min(title.Length, old.Length);
        int start = 0;
        while (start < shorter && title[start] == old[start])
        {
            start++;
        }
        int end = 0;
        while (end < shorter - start && title[^(end + 1)] == old[^(end + 1)])
        {
            end++;
        }
        return start + end;
    }

    /// <summary>Plan 47 CB-46 46-73: two titles are close when what they share
    /// at the start and the end (<paramref name="alike"/>) covers at least
    /// half of the shorter one. A title edit keeps most of what the reader
    /// saw: "Bravo" and "Bravo, revised" share all five letters of the
    /// shorter. A callout added with a title of its own shares little or
    /// nothing: "New" and "Bravo" share none, so it is not taken for the
    /// edited one. Half of the shorter title, not the longer, so a title that
    /// grows a long tail is still close; two titles that share nothing never
    /// are.</summary>
    internal static bool TitlesAreClose(int alike, string title, string old) =>
        alike > 0 && 2 * alike >= Math.Min(title.Length, old.Length);

    /// <summary>Plan 47 CB-46 46-73: whether a leftover's body digest is the
    /// same as an old callout's; a missing digest is never the same.</summary>
    private static bool SameBody(string? body, string? old) =>
        body is not null && string.Equals(body, old, StringComparison.Ordinal);

    private static List<int> ListFor(Dictionary<string, List<int>> lists, string key)
    {
        if (!lists.TryGetValue(key, out List<int>? list))
        {
            list = [];
            lists[key] = list;
        }
        return list;
    }

    private static Queue<TValue> QueueFor<TKey, TValue>(Dictionary<TKey, Queue<TValue>> queues, TKey key)
        where TKey : notnull
    {
        if (!queues.TryGetValue(key, out Queue<TValue>? queue))
        {
            queue = new Queue<TValue>();
            queues[key] = queue;
        }
        return queue;
    }
}

/// <summary>Plan 47 CB-46 46-73 (#1955): what a callout is matched by: its
/// type as written with its fold marker (the kind), and its title's plain
/// text, the rendered title.</summary>
internal readonly record struct CalloutShape(string Kind, string Title);

/// <summary>Plan 47 CB-46 46-73: the callouts of one build in the order it
/// meets them, a digest of each one's body (null where the build gave
/// none), and the identity each one's fold is stored under. The body is not
/// part of <see cref="CalloutShape"/>, so the match by shape and the match
/// with the callouts dropped never read it.</summary>
internal sealed record CalloutMatch(CalloutShape[] Shapes, string?[] Bodies, long[] Identities, int Epoch)
{
    internal static CalloutMatch None { get; } = new([], [], [], -1);

    /// <summary>The fold store's key for <paramref name="identity"/>, the one
    /// the builder gives the callout.</summary>
    internal static string KeyOf(long identity) =>
        identity.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
