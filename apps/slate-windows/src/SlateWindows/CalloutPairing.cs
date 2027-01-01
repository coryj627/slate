// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows;

/// <summary>Plan 47 CB-46 46-73 (#1955): pairs the callouts left over with
/// one type and marker (WorkspaceTabViewModel.PairLeftovers) from their ranks
/// alone. It reads no title, no body and no tab state, and uses no
/// WPF.</summary>
internal static class CalloutPairing
{
    /// <summary>Pairs each new callout, a row of <paramref name="ranks"/>,
    /// with at most one old callout, a column, and each old callout with at
    /// most one new one. A rank above 0 allows the pair and a higher rank
    /// ranks higher; 0 does not allow it. Of all the ways to pair them, it
    /// takes the one with the most pairs of the highest rank, then the most
    /// of the next, and so on down. Where two ways are equal at every rank,
    /// order decides: the first new callout takes the earliest old one that
    /// keeps the counts, then the second, and so on. Returns each new
    /// callout's old one, or -1 for none.</summary>
    /// <remarks>The counts come from the rank-maximal matching of Irving,
    /// Kavitha, Mehlhorn, Michail and Paluch (2006). The pairs are added one
    /// rank at a time, the highest first, and the matching grows along
    /// alternating paths until none is left. A callout the last search cannot
    /// reach at an even step from an unpaired callout is then paired in every
    /// matching that keeps the counts, so it takes no pair of a lower rank,
    /// and a pair between two such callouts, one of them reached at an odd
    /// step, is in no such matching and is dropped. The matchings that keep
    /// the counts are then those of the pairs still allowed that pair every
    /// callout so held. Order picks one of them: each new callout in turn
    /// takes its earliest old one that is its pair already or lies with it on
    /// an alternating cycle, one strongly connected component of a graph of
    /// the pairs, the matching and a hub that stands for going unpaired; the
    /// cycle is switched and both callouts are set aside. Each pair the
    /// matching gains takes one search and each rank that adds a pair ends
    /// with one more, and the components are found again only after a pair
    /// is set aside, so with 64 callouts on a side that is at most 128
    /// searches and 64 component passes, each about one pass over the
    /// pairs.</remarks>
    internal static int[] Pair(int[,] ranks) => new Matching(ranks).Run();

    /// <summary>One pairing's working state: the callouts are vertices, the
    /// new ones first, and an allowed pair is an edge.</summary>
    private sealed class Matching
    {
        // An edge's state: 0 until its rank's turn, then live or dropped.
        private const int Live = 1;
        private const int Dropped = 2;
        private const int Unreached = 0;
        private const int Even = 1;
        private const int Odd = 2;

        private readonly int _news;
        private readonly int _size;
        private readonly int _hub;
        private readonly int _count;
        private readonly int[] _newOf;
        private readonly int[] _oldOf;
        private readonly int[] _rankOf;
        private readonly int[] _first;
        private readonly int[] _incident;
        private readonly int[] _state;
        private readonly int[] _mate;
        private readonly bool[] _closed;
        private readonly int[] _label;
        private readonly int[] _parent;
        private readonly int[] _queue;
        private readonly bool[] _locked;
        private readonly int[] _arcFirst;
        private readonly int[] _arcs;
        private readonly int[] _index;
        private readonly int[] _low;
        private readonly bool[] _onStack;
        private readonly int[] _component;
        private readonly int[] _stack;
        private readonly int[] _calls;
        private readonly int[] _nextArc;
        private readonly int[] _back;

        internal Matching(int[,] ranks)
        {
            _news = ranks.GetLength(0);
            int olds = ranks.GetLength(1);
            _size = _news + olds;
            _hub = _size;
            foreach (int rank in ranks)
            {
                if (rank > 0)
                {
                    _count++;
                }
            }
            _newOf = new int[_count];
            _oldOf = new int[_count];
            _rankOf = new int[_count];
            _first = new int[_size + 1];
            int edge = 0;
            for (int now = 0; now < _news; now++)
            {
                for (int was = 0; was < olds; was++)
                {
                    if (ranks[now, was] > 0)
                    {
                        _newOf[edge] = now;
                        _oldOf[edge] = _news + was;
                        _rankOf[edge] = ranks[now, was];
                        _first[now + 1]++;
                        _first[_news + was + 1]++;
                        edge++;
                    }
                }
            }
            for (int vertex = 0; vertex < _size; vertex++)
            {
                _first[vertex + 1] += _first[vertex];
            }
            // Each vertex's edges, a new callout's in old order and an old
            // callout's in new order.
            _incident = new int[2 * _count];
            int[] fill = new int[_size];
            Array.Copy(_first, fill, _size);
            for (edge = 0; edge < _count; edge++)
            {
                _incident[fill[_newOf[edge]]++] = edge;
                _incident[fill[_oldOf[edge]]++] = edge;
            }
            _state = new int[_count];
            _mate = new int[_size];
            Array.Fill(_mate, -1);
            _closed = new bool[_size];
            _label = new int[_size];
            _parent = new int[_size];
            _queue = new int[_size + 1];
            _locked = new bool[_size];
            _arcFirst = new int[_size + 2];
            _arcs = new int[_count + (3 * _size) + 1];
            _index = new int[_size + 1];
            _low = new int[_size + 1];
            _onStack = new bool[_size + 1];
            _component = new int[_size + 1];
            _stack = new int[_size + 1];
            _calls = new int[_size + 1];
            _nextArc = new int[_size + 1];
            _back = new int[_size + 1];
        }

        internal int[] Run()
        {
            Count();
            Order();
            int[] pairs = new int[_news];
            for (int now = 0; now < _news; now++)
            {
                pairs[now] = _mate[now] >= 0 ? _mate[now] - _news : -1;
            }
            return pairs;
        }

        /// <summary>The rank-maximal matching: the pairs of each rank, the
        /// highest first, join the pairs still allowed, and the matching grows
        /// until no alternating path is left.</summary>
        private void Count()
        {
            int[] order = new int[_count];
            int[] keys = new int[_count];
            for (int edge = 0; edge < _count; edge++)
            {
                order[edge] = edge;
                keys[edge] = -_rankOf[edge];
            }
            Array.Sort(keys, order);
            int at = 0;
            while (at < _count)
            {
                int end = at;
                bool added = false;
                while (end < _count && keys[end] == keys[at])
                {
                    int edge = order[end];
                    if (!_closed[_newOf[edge]] && !_closed[_oldOf[edge]])
                    {
                        _state[edge] = Live;
                        added = true;
                    }
                    end++;
                }
                at = end;
                if (!added)
                {
                    continue;
                }
                bool grew = true;
                while (grew)
                {
                    grew = Grow();
                }
                // The last search's labels: a callout it did not reach at an
                // even step is paired in every matching that keeps the counts.
                for (int vertex = 0; vertex < _size; vertex++)
                {
                    if (_label[vertex] != Even)
                    {
                        _closed[vertex] = true;
                    }
                }
                for (int edge = 0; edge < _count; edge++)
                {
                    int one = _label[_newOf[edge]];
                    int other = _label[_oldOf[edge]];
                    if (_state[edge] == Live && one != Even && other != Even && (one == Odd || other == Odd))
                    {
                        _state[edge] = Dropped;
                    }
                }
            }
        }

        /// <summary>One search from every unpaired callout on both sides at
        /// once. It grows the matching along the first alternating path it
        /// meets and returns true; with none it returns false and leaves its
        /// labels.</summary>
        private bool Grow()
        {
            int head = 0;
            int tail = 0;
            for (int vertex = 0; vertex < _size; vertex++)
            {
                _parent[vertex] = -1;
                _label[vertex] = Unreached;
                if (_mate[vertex] < 0)
                {
                    _label[vertex] = Even;
                    _queue[tail++] = vertex;
                }
            }
            while (head < tail)
            {
                int vertex = _queue[head++];
                for (int at = _first[vertex]; at < _first[vertex + 1]; at++)
                {
                    int edge = _incident[at];
                    if (_state[edge] != Live)
                    {
                        continue;
                    }
                    int other = _newOf[edge] == vertex ? _oldOf[edge] : _newOf[edge];
                    if (_mate[vertex] == other)
                    {
                        continue;
                    }
                    if (_label[other] == Even)
                    {
                        Flip(vertex);
                        Flip(other);
                        _mate[vertex] = other;
                        _mate[other] = vertex;
                        return true;
                    }
                    if (_label[other] == Unreached)
                    {
                        int next = _mate[other];
                        _label[other] = Odd;
                        _parent[other] = vertex;
                        _label[next] = Even;
                        _parent[next] = other;
                        _queue[tail++] = next;
                    }
                }
            }
            return false;
        }

        /// <summary>Switches the pairs on the path from an even vertex back
        /// to the unpaired callout its search started from.</summary>
        private void Flip(int vertex)
        {
            int at = vertex;
            while (_parent[at] >= 0)
            {
                int odd = _parent[at];
                int even = _parent[odd];
                _mate[odd] = even;
                _mate[even] = odd;
                at = even;
            }
        }

        /// <summary>Each new callout in turn takes its earliest old one that
        /// keeps the counts: its pair already, or one on an alternating cycle
        /// with it, which is then switched.</summary>
        private void Order()
        {
            bool current = false;
            for (int now = 0; now < _news; now++)
            {
                bool any = false;
                for (int at = _first[now]; at < _first[now + 1] && !any; at++)
                {
                    int edge = _incident[at];
                    any = _state[edge] == Live && !_locked[_oldOf[edge]];
                }
                if (!any)
                {
                    continue;
                }
                if (!current)
                {
                    Components();
                    current = true;
                }
                int chosen = -1;
                for (int at = _first[now]; at < _first[now + 1] && chosen < 0; at++)
                {
                    int edge = _incident[at];
                    int old = _oldOf[edge];
                    if (_state[edge] == Live && !_locked[old] && (_mate[now] == old || _component[now] == _component[old]))
                    {
                        chosen = old;
                    }
                }
                if (chosen < 0)
                {
                    continue;
                }
                if (_mate[now] != chosen)
                {
                    Switch(now, chosen);
                }
                _locked[now] = true;
                _locked[chosen] = true;
                current = false;
            }
        }

        /// <summary>The order's graph over the callouts not set aside and the
        /// hub: a new callout points to each old one it may take and is not
        /// paired with, and to the hub when it may go unpaired; an old callout
        /// points to its pair, or to the hub when it has none; the hub points
        /// to each unpaired new callout and to each paired old one that may go
        /// unpaired.</summary>
        private void Arcs()
        {
            int count = 0;
            for (int vertex = 0; vertex <= _size; vertex++)
            {
                _arcFirst[vertex] = count;
                if (vertex == _hub)
                {
                    for (int now = 0; now < _news; now++)
                    {
                        if (!_locked[now] && _mate[now] < 0)
                        {
                            _arcs[count++] = now;
                        }
                    }
                    for (int old = _news; old < _size; old++)
                    {
                        if (!_locked[old] && _mate[old] >= 0 && !_closed[old])
                        {
                            _arcs[count++] = old;
                        }
                    }
                }
                else if (_locked[vertex])
                {
                    continue;
                }
                else if (vertex < _news)
                {
                    for (int at = _first[vertex]; at < _first[vertex + 1]; at++)
                    {
                        int edge = _incident[at];
                        int old = _oldOf[edge];
                        if (_state[edge] == Live && !_locked[old] && _mate[vertex] != old)
                        {
                            _arcs[count++] = old;
                        }
                    }
                    if (_mate[vertex] >= 0 && !_closed[vertex])
                    {
                        _arcs[count++] = _hub;
                    }
                }
                else
                {
                    _arcs[count++] = _mate[vertex] >= 0 ? _mate[vertex] : _hub;
                }
            }
            _arcFirst[_size + 1] = count;
        }

        /// <summary>The strongly connected components of the order's graph,
        /// by Tarjan's method with a stack of its own in place of
        /// recursion.</summary>
        private void Components()
        {
            Arcs();
            Array.Fill(_index, -1);
            int counter = 0;
            int made = 0;
            int top = 0;
            for (int root = 0; root <= _size; root++)
            {
                if ((root != _hub && _locked[root]) || _index[root] >= 0)
                {
                    continue;
                }
                int depth = 0;
                Enter(root, ref counter, ref top);
                _calls[depth++] = root;
                while (depth > 0)
                {
                    int vertex = _calls[depth - 1];
                    if (_nextArc[vertex] < _arcFirst[vertex + 1])
                    {
                        int next = _arcs[_nextArc[vertex]++];
                        if (_index[next] < 0)
                        {
                            Enter(next, ref counter, ref top);
                            _calls[depth++] = next;
                        }
                        else if (_onStack[next])
                        {
                            _low[vertex] = Math.Min(_low[vertex], _index[next]);
                        }
                        continue;
                    }
                    depth--;
                    if (_low[vertex] == _index[vertex])
                    {
                        int member;
                        do
                        {
                            member = _stack[--top];
                            _onStack[member] = false;
                            _component[member] = made;
                        }
                        while (member != vertex);
                        made++;
                    }
                    if (depth > 0)
                    {
                        int caller = _calls[depth - 1];
                        _low[caller] = Math.Min(_low[caller], _low[vertex]);
                    }
                }
            }
        }

        private void Enter(int vertex, ref int counter, ref int top)
        {
            _index[vertex] = counter;
            _low[vertex] = counter;
            counter++;
            _stack[top++] = vertex;
            _onStack[vertex] = true;
            _nextArc[vertex] = _arcFirst[vertex];
        }

        /// <summary>Gives <paramref name="now"/> <paramref name="chosen"/>:
        /// a path in their component from the chosen old callout back to the
        /// new one closes a cycle with the pair between them, and along it
        /// each old callout leaves its pair and each new one takes the old
        /// callout it points to.</summary>
        private void Switch(int now, int chosen)
        {
            Array.Fill(_back, -1);
            int head = 0;
            int tail = 0;
            _back[chosen] = chosen;
            _queue[tail++] = chosen;
            while (head < tail && _back[now] < 0)
            {
                int vertex = _queue[head++];
                for (int at = _arcFirst[vertex]; at < _arcFirst[vertex + 1]; at++)
                {
                    int next = _arcs[at];
                    if (_back[next] < 0 && _component[next] == _component[now])
                    {
                        _back[next] = vertex;
                        _queue[tail++] = next;
                    }
                }
            }
            // The cycle's arcs are the pair (now, chosen) and the path's, each
            // (from, to) read back from now.
            for (int to = now; to != chosen; to = _back[to])
            {
                int from = _back[to];
                if (from != _hub && to != _hub && from >= _news && to < _news)
                {
                    _mate[from] = -1;
                    _mate[to] = -1;
                }
            }
            for (int to = now; to != chosen; to = _back[to])
            {
                int from = _back[to];
                if (from < _news && to != _hub && to >= _news)
                {
                    _mate[from] = to;
                    _mate[to] = from;
                }
            }
            _mate[now] = chosen;
            _mate[chosen] = now;
        }
    }
}
