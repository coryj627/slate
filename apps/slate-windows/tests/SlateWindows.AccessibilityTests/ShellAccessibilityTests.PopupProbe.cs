// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

// #2183 (plan 47 CB-46, step 0c): a probe, never merged. The File menu's
// popup is open by UI Automation while the screen in its row's rectangle
// still shows the main window under it, about 3 runs in 10 on the home VMs
// and 1 in 76 on hosted runners. Each capture of a popup's wait writes one
// line of what the desktop held at that moment, the foreground window first
// (H6), then the expander's state, the row, and every top-level window of
// the app's process with its z-order (H1 to H5). A wait that times out saves
// the screen in the row's part and a PrintWindow of the popup's own window,
// and the File menu is then closed and opened once more for a second wait.
// The fact still fails when the first wait timed out. Every read here is best
// effort: one that throws writes "unreadable" and never ends the fact.

using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;

namespace SlateWindows.AccessibilityTests;

public sealed partial class ShellAccessibilityTests
{
    /// <summary>The most app windows one capture's line lists, so a line
    /// stays bounded whatever the app has open.</summary>
    private const int PopupProbeWindowLimit = 12;

    /// <summary>Waits until a popup's <paramref name="surface"/> is on the
    /// screen: the screen in its rectangle differs from the main window's
    /// own pixels there (<see cref="SettledPixels.WaitUntilCovered"/>). UI
    /// Automation hands out a popup's row before the popup has painted and
    /// while it is still moving into place, and the screen in the row's
    /// rectangle is then the main window, at rest. A journey waits here
    /// first, then for a settled frame, then measures.
    /// <para>#2183's probe: <paramref name="expander"/> is the element whose
    /// ExpandCollapse state opened the popup (the logo for an app menu, the
    /// combo box for its list), read on every capture. When the first wait
    /// times out and <paramref name="reopen"/> is given, it closes the popup
    /// and opens it again, answering the row afresh, and a second wait runs
    /// with the same lines. The fact fails whenever the first wait timed out,
    /// and its message says how the second ended.</para></summary>
    private static void WaitForPopupOnScreen(
        AutomationElement surface, string what, AutomationElement? expander, Func<AutomationElement>? reopen = null)
    {
        SettledPixels.Outcome first = WaitOncePopupOnScreen(surface, what, " (the popup's paint)", expander);
        if (first.Settled)
        {
            return;
        }

        string second;
        if (reopen is null)
        {
            second = "not run, since this popup is not opened again";
        }
        else
        {
            AutomationElement? again = null;
            string? why = null;
            try
            {
                again = reopen();
            }
            catch (Exception exception)
            {
                why = $"{exception.GetType().Name}: {OneLine(exception.Message, 200)}";
            }

            if (again is null)
            {
                second = $"not settled, since the popup could not be opened again ({why ?? "no row"})";
                NoteProbeLine($"{what} (the popup's paint, opened again): not run: {second}");
            }
            else
            {
                SettledPixels.Outcome after = WaitOncePopupOnScreen(again, what, " (the popup's paint, opened again)", expander);
                second = after.Settled ? "settled" : "not settled";
            }
        }

        Assert.Fail($"{what} never showed on the screen: {first.Why} The #2183 probe: first wait timed out; second wait: {second}.");
    }

    /// <summary>One wait of <see cref="WaitForPopupOnScreen"/>, with a probe
    /// line for every capture and, when it times out, the two images of its
    /// last capture.</summary>
    private static SettledPixels.Outcome WaitOncePopupOnScreen(
        AutomationElement surface, string what, string label, AutomationElement? expander)
    {
        bool probe = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SLATE_ACCESSIBILITY_EVIDENCE_DIR"));
        IntPtr window = IntPtr.Zero;
        int captures = 0;
        var clock = Stopwatch.StartNew();
        int[]? lastScreen = null;
        Rectangle lastPart = Rectangle.Empty;
        SettledPixels.Outcome outcome = SettledPixels.WaitUntilCovered(() =>
        {
            captures++;
            if (window == IntPtr.Zero)
            {
                window = OwnWindowOf(surface);
            }

            // The part of the row that lies over the main window: only there can the
            // screen be set against that window's own pixels. A row with no such part
            // cannot be witnessed, and the wait says so at its bound.
            (int[]? OnScreen, int[]? Under) frames = (null, null);
            if (window != IntPtr.Zero
                && PhysicalBoundsOf(surface) is { } bounds
                && PartOver(window, bounds) is { } part)
            {
                frames = (ScreenPixelsOf(part), OwnPixelsOf(window, part, whole: true));
                if (frames.OnScreen is not null)
                {
                    lastScreen = frames.OnScreen;
                    lastPart = part;
                }
            }

            if (probe)
            {
                NoteProbeCapture(what + label, captures, clock.Elapsed, surface, expander, window, frames);
            }

            return frames;
        });
        NoteSettle(what + label, "the screen against own pixels", outcome);
        if (!outcome.Settled && probe)
        {
            SavePopupProbeImages(what + label, surface, window, lastScreen, lastPart);
        }

        return outcome;
    }

    /// <summary>One capture's line in <c>settled-pixels.log</c>: the
    /// foreground window, then the capture, the expander's state, the row,
    /// what the two frames said, and the app's top-level windows. Each read
    /// is apart, so one that throws leaves the rest.</summary>
    private static void NoteProbeCapture(
        string what,
        int capture,
        TimeSpan elapsed,
        AutomationElement surface,
        AutomationElement? expander,
        IntPtr main,
        (int[]? OnScreen, int[]? Under) frames)
    {
        IntPtr previous = SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            var line = new StringBuilder(2048);
            line.Append(ProbeRead(ForegroundColumn));
            line.Append(" | ").Append(what).Append(", capture ").Append(capture)
                .Append(", +").Append(((long)elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture)).Append(" ms, at ")
                .Append(DateTimeOffset.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(" UTC");
            line.Append(" | expander ").Append(
                expander is null ? "n/a" : ProbeRead(() => expander.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value.ToString()));
            Rectangle? row = null;
            line.Append(" | row offscreen ").Append(ProbeRead(() => surface.Properties.IsOffscreen.Value.ToString()))
                .Append(", bounds ").Append(ProbeRead(() =>
                {
                    Rectangle bounds = surface.BoundingRectangle;
                    row = bounds;
                    return RectText(bounds);
                }));
            line.Append(" | ").Append(FramesText(frames));
            line.Append(" | ").Append(ProbeRead(() => AppWindowsText(main, surface, row)));
            NoteProbeLine(line.ToString());
        }
        catch (Exception exception)
        {
            NoteProbeLine($"{what}, capture {capture}: the probe line is unreadable ({exception.GetType().Name})");
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
        }
    }

    /// <summary>The foreground window: its handle, class, title, and its
    /// owning process's id and name.</summary>
    private static string ForegroundColumn()
    {
        IntPtr front = NativeWindowFacts.GetForegroundWindow();
        if (front == IntPtr.Zero)
        {
            return "foreground none";
        }

        _ = NativeWindowFacts.GetWindowThreadProcessId(front, out uint owner);
        return $"foreground 0x{front.ToInt64():X} class '{ProbeClassOf(front)}' title '{ProbeTitleOf(front)}' "
            + $"pid {owner} ({ProbeProcessName(owner)})";
    }

    /// <summary>What one capture's two frames said: unreadable, or how many
    /// of the row's pixels differed between the screen and the main window's
    /// own.</summary>
    private static string FramesText((int[]? OnScreen, int[]? Under) frames)
    {
        if (frames.OnScreen is null || frames.Under is null || frames.OnScreen.Length != frames.Under.Length || frames.OnScreen.Length == 0)
        {
            return $"frames unreadable (screen {(frames.OnScreen is null ? "none" : "read")}, own {(frames.Under is null ? "none" : "read")})";
        }

        int differing = 0;
        for (var pixel = 0; pixel < frames.OnScreen.Length; pixel++)
        {
            if ((frames.OnScreen[pixel] & 0xFFFFFF) != (frames.Under[pixel] & 0xFFFFFF))
            {
                differing++;
            }
        }

        return $"{differing} of {frames.OnScreen.Length} pixels differ";
    }

    /// <summary>Every top-level window of the app's process, top-down in the
    /// desktop's z-order (EnumWindows walks it from the top), each with its
    /// class, rectangle, visibility, extended styles, layered alpha, cloak
    /// and place against the main window.</summary>
    private static string AppWindowsText(IntPtr main, AutomationElement surface, Rectangle? row)
    {
        uint app = 0;
        if (main != IntPtr.Zero)
        {
            _ = NativeWindowFacts.GetWindowThreadProcessId(main, out app);
        }

        if (app == 0)
        {
            app = (uint)surface.Properties.ProcessId.Value;
        }

        List<IntPtr> desktop = TopLevelWindows();
        int mainAt = main == IntPtr.Zero ? -1 : desktop.IndexOf(main);
        var windows = new List<string>();
        int more = 0;
        for (var z = 0; z < desktop.Count; z++)
        {
            IntPtr handle = desktop[z];
            if (NativeWindowFacts.GetWindowThreadProcessId(handle, out uint owner) == 0 || owner != app)
            {
                continue;
            }

            if (windows.Count == PopupProbeWindowLimit)
            {
                more++;
                continue;
            }

            int at = z;
            windows.Add(ProbeRead(() => WindowText(handle, at, main, mainAt, row)));
        }

        return $"pid {app}'s windows top-down ({desktop.Count} on the desktop, the main window at z {mainAt}): "
            + (windows.Count == 0 ? "none" : string.Join("; ", windows))
            + (more > 0 ? $"; and {more} more" : string.Empty);
    }

    private static string WindowText(IntPtr handle, int z, IntPtr main, int mainAt, Rectangle? row)
    {
        var text = new StringBuilder(256);
        text.Append("0x").Append(handle.ToInt64().ToString("X", CultureInfo.InvariantCulture))
            .Append(" '").Append(ProbeClassOf(handle)).Append('\'');
        if (handle == main)
        {
            text.Append(" main");
        }

        Rectangle? frame = WindowRectangle(handle);
        text.Append(' ').Append(frame is { } at ? RectText(at) : "(no rectangle)");
        if (row is { } rowAt && frame is { } windowAt && rowAt.Width > 0 && windowAt.Contains(rowAt))
        {
            text.Append(" holds-row");
        }

        text.Append(NativePrint.IsWindowVisible(handle) ? " visible" : " hidden");
        long ex = PopupProbeNative.GetWindowLongPtr(handle, PopupProbeNative.ExStyle).ToInt64();
        text.Append(" layered=").Append((ex & PopupProbeNative.Layered) != 0 ? 1 : 0)
            .Append(" topmost=").Append((ex & PopupProbeNative.Topmost) != 0 ? 1 : 0)
            .Append(" ex=0x").Append(ex.ToString("X", CultureInfo.InvariantCulture));
        if ((ex & PopupProbeNative.Layered) != 0)
        {
            text.Append(PopupProbeNative.GetLayeredWindowAttributes(handle, out uint key, out byte alpha, out uint flags)
                ? $" layered-attributes alpha {alpha} key 0x{key:X} flags 0x{flags:X}"
                : " layered-attributes none (UpdateLayeredWindow)");
        }

        int hr = PopupProbeNative.DwmGetWindowAttribute(handle, PopupProbeNative.Cloaked, out int cloaked, sizeof(int));
        text.Append(hr == 0 ? $" cloaked={cloaked}" : $" cloaked=unreadable(0x{hr:X8})");
        text.Append(" z ").Append(z);
        if (handle != main && mainAt >= 0)
        {
            text.Append(z < mainAt ? $" ({mainAt - z} above main)" : $" ({z - mainAt} below main)");
        }

        return text.ToString();
    }

    /// <summary>On a timed-out wait, the screen in the row's part at the
    /// last capture that read it, and a PrintWindow of the popup's own window
    /// (the app's top-level window, not the main one, that holds the row), as
    /// PNGs beside the log, and a line naming them. Best effort.</summary>
    private static void SavePopupProbeImages(string what, AutomationElement surface, IntPtr main, int[]? lastScreen, Rectangle lastPart)
    {
        string? directory = Environment.GetEnvironmentVariable("SLATE_ACCESSIBILITY_EVIDENCE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        string stem = "popup-probe-" + DateTime.UtcNow.ToString("HHmmssfff", CultureInfo.InvariantCulture) + "-" + Slug(what);
        string screen = ProbeRead(() =>
        {
            if (lastScreen is null || lastPart.Width <= 0 || lastPart.Height <= 0)
            {
                return "no screen capture of the row was read";
            }

            string file = stem + "-screen.png";
            Directory.CreateDirectory(directory);
            SaveProbePng(Path.Combine(directory, file), lastScreen, lastPart.Size);
            return $"{file} (the screen at {RectText(lastPart)}, the last capture)";
        });
        string popup = ProbeRead(() =>
        {
            Rectangle target = PhysicalBoundsOf(surface) ?? lastPart;
            IntPtr previous = SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
            try
            {
                IntPtr holder = PopupWindowHolding(main, target);
                if (holder == IntPtr.Zero)
                {
                    return $"no top-level window of the app but the main one holds the row at {RectText(target)}";
                }

                (int[] pixels, Size size) = OwnPixels(holder);
                string file = stem + "-popup-print.png";
                Directory.CreateDirectory(directory);
                SaveProbePng(Path.Combine(directory, file), pixels, size);
                return $"{file} (PrintWindow of 0x{holder.ToInt64():X}, {size.Width}x{size.Height}, after the wait)";
            }
            finally
            {
                SetThreadDpiAwarenessContext(previous);
            }
        });
        NoteProbeLine($"{what}: images: {screen}; {popup}");
    }

    /// <summary>The topmost top-level window of the main window's process,
    /// not the main window, whose rectangle holds the middle of
    /// <paramref name="row"/>; zero when none does.</summary>
    private static IntPtr PopupWindowHolding(IntPtr main, Rectangle row)
    {
        if (main == IntPtr.Zero || NativeWindowFacts.GetWindowThreadProcessId(main, out uint app) == 0)
        {
            return IntPtr.Zero;
        }

        var middle = new Point(row.X + (row.Width / 2), row.Y + (row.Height / 2));
        foreach (IntPtr handle in TopLevelWindows())
        {
            if (handle != main
                && NativeWindowFacts.GetWindowThreadProcessId(handle, out uint owner) != 0
                && owner == app
                && WindowRectangle(handle) is { } frame
                && frame.Contains(middle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }

    private static List<IntPtr> TopLevelWindows()
    {
        var windows = new List<IntPtr>();
        PopupProbeNative.EnumWindowsProc collect = (handle, _) =>
        {
            windows.Add(handle);
            return true;
        };
        _ = PopupProbeNative.EnumWindows(collect, IntPtr.Zero);
        GC.KeepAlive(collect);
        return windows;
    }

    private static Rectangle? WindowRectangle(IntPtr window) =>
        NativePrint.GetWindowRect(window, out NativePrint.Rect frame)
            ? Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom)
            : null;

    private static string RectText(Rectangle rectangle) =>
        $"{rectangle.Width}x{rectangle.Height}@{rectangle.X},{rectangle.Y}";

    private static void SaveProbePng(string path, int[] pixels, Size size)
    {
        using var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        BitmapData data = bitmap.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try
        {
            Marshal.Copy(pixels, 0, data.Scan0, Math.Min(pixels.Length, size.Width * size.Height));
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        bitmap.Save(path, ImageFormat.Png);
    }

    /// <summary>A probe read: its answer, or "unreadable" and the kind of
    /// failure when it throws. Never throws.</summary>
    private static string ProbeRead(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception)
        {
            return $"unreadable ({exception.GetType().Name})";
        }
    }

    private static string ProbeClassOf(IntPtr window)
    {
        var name = new StringBuilder(256);
        return NativeWindowFacts.GetClassName(window, name, name.Capacity) > 0 ? StableClassName(name.ToString()) : "(none)";
    }

    private static string ProbeTitleOf(IntPtr window)
    {
        var title = new StringBuilder(256);
        return NativeWindowFacts.GetWindowText(window, title, title.Capacity) > 0 ? OneLine(title.ToString(), 80) : string.Empty;
    }

    private static string ProbeProcessName(uint id)
    {
        try
        {
            using var found = Process.GetProcessById((int)id);
            return found.ProcessName;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return "gone";
        }
    }

    /// <summary>Text on one line of the log, at most
    /// <paramref name="limit"/> characters, with no column separator in
    /// it.</summary>
    private static string OneLine(string text, int limit)
    {
        string flat = text.Replace('\r', ' ').Replace('\n', ' ').Replace('|', '/').Replace('\'', '`');
        return flat.Length <= limit ? flat : flat[..limit] + "...";
    }

    private static string Slug(string text)
    {
        var slug = new StringBuilder(text.Length);
        foreach (char letter in text.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(letter))
            {
                slug.Append(letter);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        return slug.ToString().Trim('-');
    }

    /// <summary>A line in the evidence folder's <c>settled-pixels.log</c>,
    /// beside <see cref="NoteSettle"/>'s. Best effort.</summary>
    private static void NoteProbeLine(string line)
    {
        string? directory = Environment.GetEnvironmentVariable("SLATE_ACCESSIBILITY_EVIDENCE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "settled-pixels.log"), line + "\n");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static class PopupProbeNative
    {
        internal const int ExStyle = -20;
        internal const long Layered = 0x00080000;
        internal const long Topmost = 0x00000008;
        internal const int Cloaked = 14;

        [return: MarshalAs(UnmanagedType.Bool)]
        internal delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        internal static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);

        [DllImport("dwmapi.dll")]
        internal static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    }
}
