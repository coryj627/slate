// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

// #2183 (plan 47 CB-46, step 0c): a probe, never merged. The File menu's
// popup is open by UI Automation while the screen in its row's rectangle
// still shows the main window under it, about 3 runs in 10 on the home VMs
// and 1 in 76 on hosted runners. The foreground window is logged once just
// before the popup opens (H6). Each capture of a popup's wait then writes one
// line of what the desktop held at that moment, the foreground window first,
// then the expander's state, the rectangle captured, and every top-level
// window of the app's process with its z-order (H1 to H5). Every wait ends
// with a PrintWindow of the popup's own window and a line on what it holds,
// so a popup that painted gives the baseline a failed one is set against. A
// wait that times out saves the screen in the row's part and that print, and
// the File menu is then closed and opened once more for a second wait. The
// fact still fails when the first wait timed out. Every read here is best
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

    /// <summary>The waits whose popup print has been saved once as a
    /// settled baseline, by name, in this test process.</summary>
    private static readonly HashSet<string> PopupProbeBaselinesSaved = new(StringComparer.Ordinal);

    /// <summary>Waits until a popup's <paramref name="surface"/> is on the
    /// screen: the screen in its rectangle differs from the main window's
    /// own pixels there (<see cref="SettledPixels.WaitUntilCovered"/>). UI
    /// Automation hands out a popup's row before the popup has painted and
    /// while it is still moving into place, and the screen in the row's
    /// rectangle is then the main window, at rest. A journey waits here
    /// first, then for a settled frame, then measures.
    /// <para><paramref name="main"/> is the journey's own window, the one the
    /// popup opens over. It is never looked up from <paramref name="surface"/>:
    /// on the CI runners the nearest handle above an app menu's row is the
    /// popup's own window (a Windows 11 desktop answered the main one), so the
    /// wait set the painted menu against itself, and ended only when a capture
    /// caught the screen and the popup's print apart (#2183).</para>
    /// <para>#2183's probe: <paramref name="expander"/> is the element whose
    /// ExpandCollapse state opened the popup (the logo for an app menu, the
    /// combo box for its list), read on every capture. When the first wait
    /// times out and <paramref name="reopen"/> is given, it closes the popup
    /// and opens it again, answering the row afresh, and a second wait runs
    /// with the same lines. The fact fails whenever the first wait timed out,
    /// and its message says how the second ended.</para></summary>
    private static void WaitForPopupOnScreen(
        Window main, AutomationElement surface, string what, AutomationElement? expander, Func<AutomationElement>? reopen = null)
    {
        SettledPixels.Outcome first = WaitOncePopupOnScreen(main, surface, what, " (the popup's paint)", expander);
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
                SettledPixels.Outcome after = WaitOncePopupOnScreen(main, again, what, " (the popup's paint, opened again)", expander);
                second = after.Settled ? "settled" : "not settled";
            }
        }

        Assert.Fail($"{what} never showed on the screen: {first.Why} The #2183 probe: first wait timed out; second wait: {second}.");
    }

    /// <summary>#2183 (H6): the foreground window just before a journey
    /// opens <paramref name="what"/>'s popup, as its own line. Best effort,
    /// and nothing at all without an evidence folder.</summary>
    private static void NoteForegroundBeforeOpen(string what)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SLATE_ACCESSIBILITY_EVIDENCE_DIR")))
        {
            return;
        }

        NoteProbeLine($"{ProbeRead(ForegroundColumn)} | before open: {what}, at "
            + $"{DateTimeOffset.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} UTC");
    }

    /// <summary>One wait of <see cref="WaitForPopupOnScreen"/>, with a probe
    /// line for every capture, a line on the popup's own print at its end,
    /// and, when it times out, the images of its last capture.</summary>
    private static SettledPixels.Outcome WaitOncePopupOnScreen(
        Window main, AutomationElement surface, string what, string label, AutomationElement? expander)
    {
        bool probe = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SLATE_ACCESSIBILITY_EVIDENCE_DIR"));
        IntPtr window = IntPtr.Zero;
        int captures = 0;
        var clock = Stopwatch.StartNew();
        int[]? lastScreen = null;
        Rectangle lastPart = Rectangle.Empty;
        Rectangle? lastBounds = null;
        SettledPixels.Outcome outcome = SettledPixels.WaitUntilCovered(() =>
        {
            captures++;
            if (window == IntPtr.Zero)
            {
                window = HandleOf(main);
            }

            // The part of the row that lies over the main window: only there can the
            // screen be set against that window's own pixels. A row with no such part
            // cannot be witnessed, and the wait says so at its bound.
            (int[]? OnScreen, int[]? Under) frames = (null, null);
            Rectangle? bounds = window == IntPtr.Zero ? null : PhysicalBoundsOf(surface);
            Rectangle? part = bounds is { } read ? PartOver(window, read) : null;
            if (part is { } over)
            {
                frames = (ScreenPixelsOf(over), OwnPixelsOf(window, over, whole: true));
                if (frames.OnScreen is not null)
                {
                    lastScreen = frames.OnScreen;
                    lastPart = over;
                }
            }

            if (bounds is not null)
            {
                lastBounds = bounds;
            }

            if (probe)
            {
                NoteProbeCapture(what + label, captures, clock.Elapsed, surface, expander, window, bounds, part, frames);
            }

            return frames;
        });
        NoteSettle(what + label, "the screen against own pixels", outcome);
        if (probe)
        {
            NotePopupPrint(what + label, outcome.Settled, surface, window, lastBounds, lastScreen, lastPart);
        }

        return outcome;
    }

    /// <summary>The journey window's own handle, or zero when UI Automation
    /// faulted: such a capture is no observation, and the next one asks
    /// again.</summary>
    private static IntPtr HandleOf(Window main)
    {
        try
        {
            return main.Properties.NativeWindowHandle.ValueOrDefault;
        }
        catch (Exception exception) when (IsTransientUiaFault(exception))
        {
            return IntPtr.Zero;
        }
    }

    /// <summary>One capture's line in <c>settled-pixels.log</c>: the
    /// foreground window, then the capture, the expander's state, the row's
    /// IsOffscreen and the rectangles the capture used, what the two frames
    /// said, the app's top-level windows, and how long the line took to
    /// gather. Each read is apart, so one that throws leaves the rest.</summary>
    private static void NoteProbeCapture(
        string what,
        int capture,
        TimeSpan elapsed,
        AutomationElement surface,
        AutomationElement? expander,
        IntPtr main,
        Rectangle? bounds,
        Rectangle? part,
        (int[]? OnScreen, int[]? Under) frames)
    {
        var cost = Stopwatch.StartNew();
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
            line.Append(" | row offscreen ").Append(ProbeRead(() => surface.Properties.IsOffscreen.Value.ToString()))
                .Append(", bounds read ").Append(bounds is { } at ? RectText(at) : "none")
                .Append(", captured ").Append(part is { } captured ? RectText(captured) : "none");
            line.Append(" | ").Append(FramesText(frames));
            line.Append(" | ").Append(ProbeRead(() => AppWindowsText(main, surface, part ?? bounds)));
            line.Append(" | probe line took ").Append(cost.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)).Append(" ms");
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
    /// class, rectangle, visibility, extended styles, layered attributes,
    /// cloak and place against the main window.</summary>
    private static string AppWindowsText(IntPtr main, AutomationElement surface, Rectangle? row)
    {
        uint app = AppProcessOf(main, surface);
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

    private static uint AppProcessOf(IntPtr main, AutomationElement surface)
    {
        uint app = 0;
        if (main != IntPtr.Zero)
        {
            _ = NativeWindowFacts.GetWindowThreadProcessId(main, out app);
        }

        return app != 0 ? app : (uint)surface.Properties.ProcessId.Value;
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
            // The raw answer: false says only that the call failed, with its error code.
            bool answered = PopupProbeNative.GetLayeredWindowAttributes(handle, out uint key, out byte alpha, out uint flags);
            int error = Marshal.GetLastPInvokeError();
            text.Append(answered
                ? $" GetLayeredWindowAttributes=1 alpha {alpha} key 0x{key:X} flags 0x{flags:X}"
                : $" GetLayeredWindowAttributes=0 error {error}");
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

    /// <summary>At the end of every wait, settled or not: a PrintWindow of
    /// the popup's own window (the visible top-level window of the app, not
    /// the main one, that overlaps the row the most, or, when none overlaps
    /// it, every visible one but the main one) and a line on what each
    /// holds: its size, how much of it is not its most common colour, how
    /// much differs from the main window's own pixels under it, and whether
    /// it is all black or all one colour. A wait that timed out also saves
    /// the screen in the row's part at its last capture and the print as
    /// PNGs beside the log; a settled wait saves the print once a name in a
    /// test process, as the baseline. Best effort.</summary>
    private static void NotePopupPrint(
        string what, bool settled, AutomationElement surface, IntPtr main, Rectangle? lastBounds, int[]? lastScreen, Rectangle lastPart)
    {
        string? directory = Environment.GetEnvironmentVariable("SLATE_ACCESSIBILITY_EVIDENCE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        string stem = "popup-probe-" + DateTime.UtcNow.ToString("HHmmssfff", CultureInfo.InvariantCulture) + "-" + Slug(what);
        bool saveBaseline = settled && PopupProbeBaselinesSaved.Add(what);
        string screen = settled
            ? "no screen image (settled)"
            : ProbeRead(() =>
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
        var cost = Stopwatch.StartNew();
        var prints = new List<string>();
        string choice = ProbeRead(() =>
        {
            IntPtr previous = SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
            try
            {
                // The row's rectangle now, after the wait: the menu's rows slide inside a
                // popup window that already sits where they end, so the bounds of an early
                // capture can lie partly outside it.
                Rectangle? row = PhysicalBoundsOf(surface) ?? lastBounds;
                (IntPtr holder, int visible, int hidden) = row is { } target ? PopupWindowHolding(main, target) : (IntPtr.Zero, 0, 0);
                List<IntPtr> windows;
                string chosen;
                if (holder != IntPtr.Zero)
                {
                    windows = [holder];
                    chosen = $"the window that overlaps the row at {RectText(row!.Value)} the most ({visible} visible candidates, "
                        + $"{hidden} hidden ones skipped)";
                }
                else
                {
                    // A slide stopped in its first frames leaves the row's rectangle above
                    // the popup's window, overlapping nothing: then every visible window of
                    // the app but the main one is printed.
                    windows = VisibleAppWindows(main);
                    chosen = $"no visible window of the app but the main one overlaps the row at "
                        + $"{(row is { } at ? RectText(at) : "(never read)")} ({hidden} hidden ones do), so every visible one "
                        + $"is printed: {windows.Count}";
                }

                for (var index = 0; index < windows.Count; index++)
                {
                    IntPtr window = windows[index];
                    string suffix = windows.Count == 1 ? string.Empty : $"-{index + 1}";
                    prints.Add(ProbeRead(() => PrintOne(window, main, directory, stem + suffix, settled, saveBaseline)));
                }

                return chosen;
            }
            finally
            {
                SetThreadDpiAwarenessContext(previous);
            }
        });
        NoteProbeLine($"{what}: {(settled ? "settled" : "timed out")}; popup print: {choice}; screen: {screen}; "
            + $"took {cost.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)} ms");
        foreach (string print in prints)
        {
            NoteProbeLine($"{what}: {print}");
        }
    }

    /// <summary>One window's print and its summary; its PNG on a timeout,
    /// or as the settled baseline.</summary>
    private static string PrintOne(IntPtr window, IntPtr main, string directory, string stem, bool settled, bool saveBaseline)
    {
        Rectangle frame = WindowRectangle(window) ?? Rectangle.Empty;
        (int[] pixels, Size size) = OwnPixels(window);
        string facts = PrintFacts(pixels, size, frame, main);
        string file = string.Empty;
        if (!settled || saveBaseline)
        {
            file = stem + (settled ? "-popup-print-baseline.png" : "-popup-print.png");
            Directory.CreateDirectory(directory);
            SaveProbePng(Path.Combine(directory, file), pixels, size);
            file = $", saved as {file}";
        }

        return $"PrintWindow of 0x{window.ToInt64():X} '{ProbeClassOf(window)}' at {RectText(frame)}: {facts}{file}";
    }

    /// <summary>Every visible top-level window of the main window's
    /// process but the main one, top-down.</summary>
    private static List<IntPtr> VisibleAppWindows(IntPtr main)
    {
        var windows = new List<IntPtr>();
        if (main == IntPtr.Zero || NativeWindowFacts.GetWindowThreadProcessId(main, out uint app) == 0)
        {
            return windows;
        }

        foreach (IntPtr handle in TopLevelWindows())
        {
            if (handle != main
                && NativeWindowFacts.GetWindowThreadProcessId(handle, out uint owner) != 0
                && owner == app
                && NativePrint.IsWindowVisible(handle))
            {
                windows.Add(handle);
            }
        }

        return windows;
    }

    /// <summary>What a popup's print holds: its size, the share of pixels
    /// that are not its most common colour, the share that differ from the
    /// main window's own pixels at the same place on the screen, and whether
    /// it is all black or all one colour.</summary>
    private static string PrintFacts(int[] pixels, Size size, Rectangle frame, IntPtr main)
    {
        int total = Math.Min(pixels.Length, size.Width * size.Height);
        if (total == 0)
        {
            return $"{size.Width}x{size.Height}, empty";
        }

        var counts = new Dictionary<int, int>();
        bool black = true;
        for (var index = 0; index < total; index++)
        {
            int rgb = pixels[index] & 0xFFFFFF;
            counts[rgb] = counts.GetValueOrDefault(rgb) + 1;
            black &= rgb == 0;
        }

        KeyValuePair<int, int> common = counts.MaxBy(pair => pair.Value);
        string under = ProbeRead(() =>
        {
            if (main == IntPtr.Zero || WindowRectangle(main) is not { } mainFrame)
            {
                return "no main window to set it against";
            }

            (int[] own, Size ownSize) = OwnPixels(main);
            Rectangle overlap = Rectangle.Intersect(frame, mainFrame);
            if (overlap.Width <= 0 || overlap.Height <= 0)
            {
                return "it lies outside the main window";
            }

            long differ = 0;
            long compared = 0;
            for (int y = overlap.Top; y < overlap.Bottom; y++)
            {
                for (int x = overlap.Left; x < overlap.Right; x++)
                {
                    int px = x - frame.Left;
                    int py = y - frame.Top;
                    int ox = x - mainFrame.Left;
                    int oy = y - mainFrame.Top;
                    if (px >= size.Width || py >= size.Height || ox >= ownSize.Width || oy >= ownSize.Height)
                    {
                        continue;
                    }

                    compared++;
                    if ((pixels[(py * size.Width) + px] & 0xFFFFFF) != (own[(oy * ownSize.Width) + ox] & 0xFFFFFF))
                    {
                        differ++;
                    }
                }
            }

            return compared == 0
                ? "nothing to set against the main window's own pixels"
                : $"{differ * 100.0 / compared:0.0}% of {compared} differ from the main window's own pixels under it";
        });
        return $"{size.Width}x{size.Height}, {(total - common.Value) * 100.0 / total:0.0}% not its most common colour "
            + $"#{common.Key:X6}, {counts.Count} colours, all black {(black ? "yes" : "no")}, all one colour "
            + $"{(counts.Count == 1 ? "yes" : "no")}, {under}";
    }

    /// <summary>The visible top-level window of the main window's process,
    /// not the main window, that overlaps <paramref name="row"/> the most,
    /// the topmost on a tie (zero when none overlaps it), with how many
    /// visible windows overlapped it and how many hidden ones were passed
    /// over.</summary>
    private static (IntPtr Holder, int Visible, int Hidden) PopupWindowHolding(IntPtr main, Rectangle row)
    {
        if (main == IntPtr.Zero || NativeWindowFacts.GetWindowThreadProcessId(main, out uint app) == 0)
        {
            return (IntPtr.Zero, 0, 0);
        }

        IntPtr holder = IntPtr.Zero;
        long most = 0;
        int visible = 0;
        int hidden = 0;
        foreach (IntPtr handle in TopLevelWindows())
        {
            if (handle == main
                || NativeWindowFacts.GetWindowThreadProcessId(handle, out uint owner) == 0
                || owner != app
                || WindowRectangle(handle) is not { } frame)
            {
                continue;
            }

            Rectangle overlap = Rectangle.Intersect(frame, row);
            if (overlap.Width <= 0 || overlap.Height <= 0)
            {
                continue;
            }

            if (!NativePrint.IsWindowVisible(handle))
            {
                hidden++;
                continue;
            }

            visible++;
            long area = (long)overlap.Width * overlap.Height;
            if (area > most)
            {
                most = area;
                holder = handle;
            }
        }

        return (holder, visible, hidden);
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

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);

        [DllImport("dwmapi.dll")]
        internal static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    }
}
