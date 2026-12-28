// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;

namespace SlateWindows.AccessibilityTests;

/// <summary>
/// The tasks note of the region-stops journey (<c>RegionStops_ArrowsStayInRegion</c>)
/// across 00:00 UTC. The review's Due today window is the UTC day its clock reads when
/// it filters (TasksReviewViewModel.ToTaskFilter), seconds after the journey writes the
/// note. These need no desktop: each fact is a function of the two times it is given.
/// </summary>
public sealed class RegionStopsTasksTests
{
    /// <summary>A run that writes the note at <paramref name="written"/> and
    /// filters at <paramref name="filtered"/>: the filter's UTC day has
    /// exactly one task due on it, and the journey accepts that task's
    /// row.</summary>
    [Theory]
    [InlineData("2026-11-20T12:00:00", "2026-11-20T12:00:40")]
    [InlineData("2026-11-20T23:59:54", "2026-11-20T23:59:59")]
    [InlineData("2026-11-20T23:59:54", "2026-11-21T00:00:20")]
    public void TheDayTheReviewFiltersOnHasOneTaskAndTheJourneyAcceptsIt(string written, string filtered)
    {
        DateTime writtenUtc = Utc(written);
        DateTime filteredUtc = Utc(filtered);
        string day = filteredUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        string due = Assert.Single(
            ShellAccessibilityTests.RegionStopsTasks(writtenUtc).Split('\n'),
            line => line.EndsWith("📅 " + day, StringComparison.Ordinal));

        Assert.True(
            ShellAccessibilityTests.IsTheDueTodayRow(due, writtenUtc, filteredUtc),
            $"the journey refuses the row of the task due on {day}: {due}");
    }

    /// <summary>The next day's task is no Due today row while the write's
    /// UTC day lasts, so the journey still fails on a review that filters a
    /// day ahead.</summary>
    [Fact]
    public void TheNextDaysTaskIsRefusedWhileTheWritesDayLasts() =>
        Assert.False(ShellAccessibilityTests.IsTheDueTodayRow(
            "due tomorrow task", Utc("2026-11-20T23:59:54"), Utc("2026-11-20T23:59:59")));

    private static DateTime Utc(string text) =>
        DateTime.SpecifyKind(DateTime.Parse(text, CultureInfo.InvariantCulture), DateTimeKind.Utc);
}
