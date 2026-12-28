// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Drawing;

namespace SlateWindows.AccessibilityTests;

/// <summary>
/// #2080: the geometry of the press-beside-an-element journey
/// (<c>ReadingSurface_AMousePressBesideAnElementKeepsItInADrag</c>). It needs no
/// desktop: each fact is a function of the rectangles and the page it is given.
/// </summary>
public sealed class PressBesideMarginTests
{
    private static readonly Rectangle Page = new(100, 100, 800, 600);

    /// <summary>Each check that finds no margin says which it is, with the
    /// rectangle and the page: no rectangle by the end of the poll, less
    /// than 4 px of the line inside the page, or no room left of it.</summary>
    [Theory]
    [InlineData(false, 0, 0, 0, 0,
        "its range answered no rectangle within 5 s; the page is {X=100,Y=100,Width=800,Height=600}")]
    [InlineData(true, 150, 20, 300, 50,
        "its first rectangle {X=150,Y=20,Width=300,Height=50} (of 1) shows 0 px of its height inside the page "
        + "{X=100,Y=100,Width=800,Height=600}; a press needs 4")]
    [InlineData(true, 110, 300, 300, 40,
        "its first rectangle {X=110,Y=300,Width=300,Height=40} (of 1) starts 10 px from the left edge of the page "
        + "{X=100,Y=100,Width=800,Height=600}; a press needs more than 14")]
    public void ALineWithNoMarginSaysWhichCheckFoundNone(bool boxed, int x, int y, int width, int height, string why)
    {
        Rectangle[] boxes = boxed ? [new Rectangle(x, y, width, height)] : [];

        (Point Press, Point Release, Rectangle Box)? points =
            ShellAccessibilityTests.MarginBeside(boxes, Page, out string noMargin);

        Assert.Null(points);
        Assert.Equal(why, noMargin);
    }

    /// <summary>A line with room to its left gives the press 12 px left of
    /// its rectangle, near the bottom of the part inside the page, and the
    /// release in the page's right margin on the same row.</summary>
    [Fact]
    public void ALineWithAMarginGivesThePressAndTheRelease()
    {
        var box = new Rectangle(200, 300, 300, 40);

        (Point Press, Point Release, Rectangle Box)? points =
            ShellAccessibilityTests.MarginBeside([box], Page, out string noMargin);

        Assert.Equal(string.Empty, noMargin);
        Assert.True(points.HasValue, "a line with room to its left found no margin");
        Assert.Equal(new Point(188, 330), points.Value.Press);
        Assert.Equal(new Point(860, 330), points.Value.Release);
        Assert.Equal(box, points.Value.Box);
    }
}
