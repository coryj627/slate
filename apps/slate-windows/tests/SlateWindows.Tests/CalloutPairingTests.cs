// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 46-73 (#1955): the pairing of the callouts left over with
/// one type and marker, checked against every way to pair them. Each row is a
/// new callout and each column an old one; a rank above 0 allows a pair and a
/// higher rank ranks higher. Of all the ways to pair them, the rule takes the
/// one with the most pairs of the highest rank, then the most of the next,
/// and so on down; where two ways are equal at every rank, the first row
/// takes the earliest column that keeps the counts, then the second, and so
/// on. The check lists every way, keeps those with the best counts, then
/// keeps, for each row in turn, those that give it its earliest column. It
/// shares no code with the pairing.
/// </summary>
public sealed class CalloutPairingTests
{
    /// <summary>How many wrong cases a failure lists.</summary>
    private const int Listed = 5;

    /// <summary>The pairing, bound by name so this file builds whether or not
    /// the app has it.</summary>
    private static Func<int[,], int[]> Pair()
    {
        Type? pairing = typeof(WorkspaceTabViewModel).Assembly.GetType("SlateWindows.CalloutPairing");
        System.Reflection.MethodInfo? method = pairing?.GetMethod(
            "Pair",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic,
            [typeof(int[,])]);
        Assert.True(
            method is not null && method.ReturnType == typeof(int[]),
            "premise: the app has SlateWindows.CalloutPairing.Pair(int[,]), a static method that returns int[]");
        return method!.CreateDelegate<Func<int[,], int[]>>();
    }

    /// <summary>Every shape up to three new callouts by three old ones, with
    /// every rank from 0 to 3 in every cell: 270,763 cases.</summary>
    [Fact]
    public void EveryShapeUpToThreeByThreePairsAsTheRuleSays()
    {
        Func<int[,], int[]> pair = Pair();
        var wrong = new List<string>();
        int cases = 0;
        int failed = 0;
        for (int rows = 0; rows <= 3; rows++)
        {
            for (int columns = 0; columns <= 3; columns++)
            {
                int cells = rows * columns;
                for (int code = 0; code < (1 << (2 * cells)); code++)
                {
                    var ranks = new int[rows, columns];
                    for (int cell = 0; cell < cells; cell++)
                    {
                        ranks[cell / columns, cell % columns] = (code >> (2 * cell)) & 3;
                    }
                    cases++;
                    if (Mismatch(pair, ranks) is { } mismatch && ++failed <= Listed)
                    {
                        wrong.Add(mismatch);
                    }
                }
            }
        }
        Assert.True(cases == 270_763, $"premise: the sweep meets every shape and rank, 270,763 cases; it met {cases}");
        Assert.True(failed == 0, $"{failed} of {cases} cases pair otherwise than the rule; the first:\n{string.Join("\n", wrong)}");
    }

    /// <summary>A seeded sample of 20,000 shapes from one by one to five by
    /// five, each cell a rank from 0 to 5.</summary>
    [Fact]
    public void ASeededSampleUpToFiveByFivePairsAsTheRuleSays()
    {
        Func<int[,], int[]> pair = Pair();
        var random = new Random(4673);
        var wrong = new List<string>();
        const int cases = 20_000;
        int failed = 0;
        for (int sample = 0; sample < cases; sample++)
        {
            int rows = random.Next(1, 6);
            int columns = random.Next(1, 6);
            var ranks = new int[rows, columns];
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    ranks[row, column] = random.Next(0, 6);
                }
            }
            if (Mismatch(pair, ranks) is { } mismatch && ++failed <= Listed)
            {
                wrong.Add(mismatch);
            }
        }
        Assert.True(failed == 0, $"{failed} of {cases} cases pair otherwise than the rule; the first:\n{string.Join("\n", wrong)}");
    }

    /// <summary>Null when the pairing gives what the rule gives, else what
    /// each gives.</summary>
    private static string? Mismatch(Func<int[,], int[]> pair, int[,] ranks)
    {
        int[] wanted = ByTheRule(ranks);
        int[] paired = pair((int[,])ranks.Clone());
        return paired.SequenceEqual(wanted)
            ? null
            : $"ranks {Shown(ranks)}: paired [{string.Join(", ", paired)}], the rule pairs [{string.Join(", ", wanted)}]";
    }

    /// <summary>The rule, by listing every way to pair the rows with the
    /// columns.</summary>
    private static int[] ByTheRule(int[,] ranks)
    {
        int rows = ranks.GetLength(0);
        int columns = ranks.GetLength(1);
        int[] levels = [.. ranks.Cast<int>().Where(rank => rank > 0).Distinct().OrderDescending()];
        var kept = new List<int[]>();
        int[]? best = null;
        int[] way = new int[rows];
        bool[] used = new bool[columns];

        void Walk(int row)
        {
            if (row == rows)
            {
                int[] counts = new int[levels.Length];
                for (int at = 0; at < rows; at++)
                {
                    if (way[at] >= 0)
                    {
                        counts[Array.IndexOf(levels, ranks[at, way[at]])]++;
                    }
                }
                int order = best is null ? 1 : Compare(counts, best);
                if (order > 0)
                {
                    best = counts;
                    kept.Clear();
                }
                if (order >= 0)
                {
                    kept.Add((int[])way.Clone());
                }
                return;
            }
            way[row] = -1;
            Walk(row + 1);
            for (int column = 0; column < columns; column++)
            {
                if (!used[column] && ranks[row, column] > 0)
                {
                    used[column] = true;
                    way[row] = column;
                    Walk(row + 1);
                    used[column] = false;
                }
            }
        }

        Walk(0);
        for (int row = 0; row < rows; row++)
        {
            int[] taken = [.. kept.Where(candidate => candidate[row] >= 0).Select(candidate => candidate[row])];
            if (taken.Length > 0)
            {
                int earliest = taken.Min();
                kept = [.. kept.Where(candidate => candidate[row] == earliest)];
            }
        }
        if (kept.Count != 1)
        {
            Assert.Fail($"the rule leaves {kept.Count} ways for ranks {Shown(ranks)}");
        }
        return kept[0];
    }

    /// <summary>Which counts are better: the most pairs of the highest rank,
    /// then of the next, and so on down.</summary>
    private static int Compare(int[] counts, int[] best)
    {
        for (int at = 0; at < counts.Length; at++)
        {
            if (counts[at] != best[at])
            {
                return counts[at].CompareTo(best[at]);
            }
        }
        return 0;
    }

    private static string Shown(int[,] ranks) =>
        "[" + string.Join(", ", Enumerable.Range(0, ranks.GetLength(0)).Select(row =>
            "[" + string.Join(", ", Enumerable.Range(0, ranks.GetLength(1)).Select(column => ranks[row, column])) + "]")) + "]";
}
