// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SlateWindows.AccessibilityTests;

/// <summary>
/// #2096: the parts of the resting-pointer journey's failure-time diagnosis that need no
/// desktop. These run without a window: each is a function of what it is given.
/// </summary>
public sealed class RestingPointerDiagnosisTests
{
    [Fact]
    public void ABoundedReadThatAnswersGivesItsValue()
    {
        bool answered = ShellAccessibilityTests.TryBoundedDiagnosisRead(
            () => 42, ShellAccessibilityTests.RestingPointerDiagnosisRead, out int value, out string failure);

        Assert.True(answered);
        Assert.Equal(42, value);
        Assert.Equal(string.Empty, failure);
    }

    /// <summary>The menu read walks every window of the app, the main window's whole tree
    /// included, so it alone has 5 s; every other read has 2 s. The read is held until the
    /// fact lets it go, so a bounded read that answers while the read is still held has not
    /// waited for it: no clock ceiling is needed.</summary>
    [Theory]
    [InlineData("the menu read", 5)]
    [InlineData("every other read", 2)]
    public void ABoundedReadPastItsBoundAnswersNoAnswerAndLeavesTheReadBehind(string which, int seconds)
    {
        TimeSpan bound = which == "the menu read"
            ? ShellAccessibilityTests.RestingPointerMenuRead
            : ShellAccessibilityTests.RestingPointerDiagnosisRead;
        Assert.Equal(TimeSpan.FromSeconds(seconds), bound);
        var release = new TaskCompletionSource();
        bool finished = false;
        bool ranOut = false;
        try
        {
            var watch = Stopwatch.StartNew();
            bool answered = ShellAccessibilityTests.TryBoundedDiagnosisRead(
                () =>
                {
                    if (!release.Task.Wait(TimeSpan.FromSeconds(30)))
                    {
                        Volatile.Write(ref ranOut, true);
                    }

                    Volatile.Write(ref finished, true);
                    return 42;
                },
                bound,
                out int value,
                out string failure);
            TimeSpan took = watch.Elapsed;

            Assert.False(answered);
            Assert.False(Volatile.Read(ref finished), "The bounded read waited for the read it was given.");
            Assert.Equal(0, value);
            Assert.Equal($"(no answer within {bound.TotalSeconds:F0} s)", failure);
            Assert.True(took >= bound - TimeSpan.FromMilliseconds(200), $"It answered after {took}, before its bound of {bound}.");
        }
        finally
        {
            release.TrySetResult();
        }

        // Read after the release, so the record covers the whole hold. Rule
        // 5d checks that order for fields and properties, not locals (#2150).
        Assert.False(Volatile.Read(ref ranOut), "The held read ran out before the fact let it go.");
    }

    [Fact]
    public void ABoundedReadThatThrowsGivesItsTypeAndHResultAndNotItsMessage()
    {
        const string Marker = "a window title a provider put in its error";

        bool answered = ShellAccessibilityTests.TryBoundedDiagnosisRead<int>(
            () => throw new COMException(Marker, unchecked((int)0x80040201)),
            ShellAccessibilityTests.RestingPointerDiagnosisRead,
            out int value,
            out string failure);

        Assert.False(answered);
        Assert.Equal(0, value);
        Assert.Equal("(unreadable: COMException, HResult 0x80040201)", failure);
        Assert.DoesNotContain(Marker, failure, StringComparison.Ordinal);
    }

    [Fact]
    public void KeysInAnotherProgramAreRecordedWithoutTheirIdAndClass()
    {
        string recorded = ShellAccessibilityTests.RecordedFocus(
            appProcessId: 100,
            focusedProcessId: 200,
            controlType: "Edit",
            automationId: "search-for-a-private-note",
            className: "a-class-built-from-a-page",
            process: "the process browser");

        Assert.Equal("Edit of the process browser", recorded);
        Assert.DoesNotContain("search-for-a-private-note", recorded, StringComparison.Ordinal);
        Assert.DoesNotContain("a-class-built-from-a-page", recorded, StringComparison.Ordinal);
    }

    [Fact]
    public void KeysInTheAppAreRecordedWithTheirIdAndClass()
    {
        string recorded = ShellAccessibilityTests.RecordedFocus(
            appProcessId: 100,
            focusedProcessId: 100,
            controlType: "Button",
            automationId: "NoteHeaderMore",
            className: "Button",
            process: "the app's process");

        Assert.Equal("Button id 'NoteHeaderMore' class 'Button' of the app's process", recorded);
    }

    [Theory]
    [InlineData("HwndWrapper[SlateWindows;;09f152ca-34b0-4541-b2c9-8605e62d0315]", "HwndWrapper[SlateWindows;;]")]
    [InlineData("HwndWrapper[SlateWindows;4;ce894375-1f2c-4d90-8ca5-5a8e6b64dde7]", "HwndWrapper[SlateWindows;4;]")]
    [InlineData("Chrome_WidgetWin_1", "Chrome_WidgetWin_1")]
    [InlineData("HwndWrapper", "HwndWrapper")]
    public void AWpfWindowClassIsRecordedWithoutItsPerRunId(string name, string recorded) =>
        Assert.Equal(recorded, ShellAccessibilityTests.StableClassName(name));
}
