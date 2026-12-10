// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SlateWindows.Grids;
using SlateWindows.Reading;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-38 (#1695): the seal takes a touch's own events and a drop
/// from another app. A touch pans a list from its own events, and a drag it
/// pans promotes no press; a window a prompt disabled still receives an OLE
/// drop; so the press gate saw neither. The window takes the three touch
/// previews and the three drag previews through <c>SealTakes</c>, which
/// tells a drag's source that nothing moved. The hosted facts drive a
/// synthetic touch device, which starts a manipulation as a digitizer's
/// touch does and needs no touch hardware, and raise a drop's routed events
/// in the order WPF's OLE drop target raises them. The two interactive
/// facts, which drive real touch and a real OLE drop, are in
/// <see cref="CommandPaletteRealInputTests"/>: they inject input, so they
/// run after every other fact (#2113).
/// </summary>
public sealed partial class CommandPaletteTests
{
    /// <summary>The text every drop here carries.</summary>
    internal const string DroppedText = "cb38drop";

    /// <summary>A touch drag on the outline list, the shell window's own list
    /// that pans by touch, pans nothing while the seal holds and pans once it
    /// lifts.</summary>
    [Fact]
    public void ASealedTouchDragPansNoShellList() => RunSta(() =>
    {
        using var host = new ShippedShellHost(
            shown: true,
            seed: root => File.WriteAllText(Path.Combine(root, "long.md"), NoteWithManyHeadings()));
        _ = host.AttachWorkspace(_ => { }, "long.md");
        ListBox outline = host.Shell.PanelOutlineList;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => outline.IsVisible && outline.Items.Count >= 30, TimeSpan.FromSeconds(20)),
            $"premise: the outline list never showed the note's headings (visible {outline.IsVisible}, rows {outline.Items.Count})");
        outline.UpdateLayout();
        ScrollViewer viewer = Descendants<ScrollViewer>(outline).First();
        Assert.True(
            viewer.PanningMode != PanningMode.None,
            "premise: the outline list pans by touch in this host, so a drag has something to move");
        Assert.True(viewer.ScrollableHeight > 0, "premise: the outline list has rows below its viewport");
        Point start = RowPointIn(outline, 6);
        string Offset() => string.Create(CultureInfo.InvariantCulture, $"offset {viewer.VerticalOffset}");

        string before = SettledIn(host.Shell, Offset);
        string sealedAfter;
        ComponentDispatcher.PushModal();
        try
        {
            Assert.True(host.Palette.IsSealed, "premise: the modal section sealed the shell");
            SyntheticTouchDrag(outline, start, new Vector(0, -150));
            sealedAfter = SettledIn(host.Shell, Offset);
        }
        finally
        {
            ComponentDispatcher.PopModal();
        }

        Assert.False(host.Palette.IsSealed);
        string unsealedBefore = SettledIn(host.Shell, Offset);
        SyntheticTouchDrag(outline, start, new Vector(0, -150));
        string unsealedAfter = SettledIn(host.Shell, Offset);

        Assert.True(sealedAfter == before, $"a touch drag panned the outline list under the seal: {before} to {sealedAfter}");
        Assert.True(
            unsealedAfter != unsealedBefore,
            $"a touch drag did not pan the outline list once the seal lifted ({unsealedBefore}), so the fact proves nothing");
    });

    /// <summary>A drop from another app lands nothing under the seal, moves
    /// no keys, and tells its source None at every step, so a source that
    /// deletes on Move keeps its text. Once the seal lifts the same drop
    /// lands.</summary>
    [Theory]
    [InlineData("editor")]
    [InlineData("files-filter")]
    public void ASealedDropLandsNothingAndTellsTheSourceNone(string target) => RunSta(() =>
    {
        using var host = new ShippedShellHost(shown: true);
        _ = host.AttachFilesSidebar();
        WorkspaceViewModel workspace = host.AttachWorkspace(_ => { }, "note0.md");
        (UIElement over, Point at, Func<string> landed) = target switch
        {
            "editor" => EditorDropTarget(host, workspace),
            "files-filter" => FilterDropTarget(host),
            _ => throw new ArgumentOutOfRangeException(nameof(target), target, "no such drop target"),
        };

        if (over.IsKeyboardFocusWithin)
        {
            // The note's open lands the keys in its editor; a drop that moves
            // them there shows only from elsewhere.
            Assert.True(host.Shell.SidebarFilterTextBox.Focus(), "premise: the Files filter field took the keys");
        }

        string before = SettledIn(host.Shell, landed);
        IInputElement? keys = Keyboard.FocusedElement;
        Assert.False(over.IsKeyboardFocusWithin, $"premise: the keys start outside the {target}");
        string toldSealed;
        string sealedAfter;
        IInputElement? keysAfter;
        ComponentDispatcher.PushModal();
        try
        {
            Assert.True(host.Palette.IsSealed, "premise: the modal section sealed the shell");
            toldSealed = RoutedDrop(over, at, DroppedText);
            sealedAfter = SettledIn(host.Shell, landed);
            keysAfter = Keyboard.FocusedElement;
        }
        finally
        {
            ComponentDispatcher.PopModal();
        }

        Assert.False(host.Palette.IsSealed);
        string unsealedBefore = SettledIn(host.Shell, landed);
        string toldUnsealed = RoutedDrop(over, at, DroppedText);
        string unsealedAfter = SettledIn(host.Shell, landed);

        Assert.True(sealedAfter == before, $"a drop landed in the {target} under the seal: {before} to {sealedAfter} (the source was told {toldSealed})");
        Assert.True(
            ReferenceEquals(keysAfter, keys),
            $"a drop moved the keys under the seal, from {keys?.GetType().Name ?? "nothing"} to {keysAfter?.GetType().Name ?? "nothing"}");
        Assert.True(
            toldSealed == "None;None;None",
            $"under the seal the source was told {toldSealed} for DragEnter, DragOver and Drop; it must be told None at "
            + "each, or a source that deletes on Move loses its text");
        Assert.True(
            unsealedAfter != unsealedBefore,
            $"a drop did nothing in the {target} once the seal lifted ({unsealedBefore}, told {toldUnsealed}), so the fact proves nothing");
    });

    /// <summary>
    /// A touch drag on <paramref name="target"/> through a synthetic touch
    /// device: down at <paramref name="from"/> (in the target's coordinates),
    /// twelve moves along <paramref name="drag"/>, three still frames, then
    /// up. The device routes each frame through WPF's input manager as a
    /// digitizer's touch would, without the stylus stack, so it starts a
    /// manipulation and never promotes a press.
    /// </summary>
    internal static void SyntheticTouchDrag(UIElement target, Point from, Vector drag)
    {
        PresentationSource source = PresentationSource.FromVisual(target)
            ?? throw new InvalidOperationException("the touch target has no presentation source");
        Point start = target.TranslatePoint(from, (UIElement)source.RootVisual);
        var device = new SyntheticTouchDevice(source);
        NextTouchFrame(() => device.Down(start));
        for (int step = 1; step <= 12; step++)
        {
            NextTouchFrame(() => device.Move(start + (drag * step / 12)));
        }

        for (int still = 0; still < 3; still++)
        {
            NextTouchFrame(() => device.Move(start + drag));
        }

        NextTouchFrame(device.Up);
    }

    /// <summary>One frame of a synthetic touch, reported once the tick count
    /// has moved on, then pumped. WPF stamps a touch frame with the tick
    /// count, and a drag whose frames were reported inside one tick panned
    /// nothing, sealed or not; with each frame on a tick of its own the drag
    /// pans as a real one does.</summary>
    private static void NextTouchFrame(Action report)
    {
        long stamp = Environment.TickCount64;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => Environment.TickCount64 != stamp, TimeSpan.FromSeconds(2)),
            "the tick count never moved on");
        report();
        PumpedDispatcher.Drain();
    }

    /// <summary>
    /// A drop of <paramref name="text"/> from another app, raised on
    /// <paramref name="target"/> at <paramref name="at"/> as WPF's OLE drop
    /// target raises it: for DragEnter, DragOver and Drop, one arguments
    /// object, raised as the preview and then, only while it stays
    /// unhandled, as the bubbling event. The effect it ends with is what OLE
    /// tells the source. Returns the three effects, separated by ";".
    /// </summary>
    internal static string RoutedDrop(UIElement target, Point at, string text)
    {
        var data = new DataObject(DataFormats.UnicodeText, text);
        var told = new List<string>();
        foreach ((RoutedEvent preview, RoutedEvent bubble) in new[]
        {
            (DragDrop.PreviewDragEnterEvent, DragDrop.DragEnterEvent),
            (DragDrop.PreviewDragOverEvent, DragDrop.DragOverEvent),
            (DragDrop.PreviewDropEvent, DragDrop.DropEvent),
        })
        {
            DragEventArgs args = DragArguments(data, target, at);
            args.RoutedEvent = preview;
            target.RaiseEvent(args);
            if (!args.Handled)
            {
                args.RoutedEvent = bubble;
                target.RaiseEvent(args);
            }

            told.Add(args.Effects.ToString());
        }

        return string.Join(";", told);
    }

    /// <summary>A drag of text entering <paramref name="target"/>: only its
    /// preview, raised as WPF's OLE drop target raises it, so a caller reads
    /// whether the window took it and what the source would be told.</summary>
    internal static DragEventArgs RaisePreviewDragEnter(UIElement target)
    {
        DragEventArgs args = DragArguments(new DataObject(DataFormats.UnicodeText, DroppedText), target, new Point(10, 10));
        args.RoutedEvent = DragDrop.PreviewDragEnterEvent;
        target.RaiseEvent(args);
        return args;
    }

    /// <summary>The effects a drag of text from another app offers.</summary>
    internal const DragDropEffects OfferedEffects = DragDropEffects.Copy | DragDropEffects.Move;

    /// <summary>Whether Windows lets <paramref name="window"/> take input; a
    /// modal prompt disables the window it is modal to.</summary>
    internal static bool WindowIsEnabled(Window window) =>
        WindowNative.IsWindowEnabled(new WindowInteropHelper(window).Handle);

    /// <summary>WPF builds a drag's arguments itself; its constructor is
    /// internal.</summary>
    private static DragEventArgs DragArguments(IDataObject data, DependencyObject target, Point at)
    {
        System.Reflection.ConstructorInfo constructor = typeof(DragEventArgs).GetConstructor(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
                binder: null,
                [typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point)],
                modifiers: null)
            ?? throw new InvalidOperationException("DragEventArgs' constructor is gone");
        return (DragEventArgs)constructor.Invoke([data, DragDropKeyStates.None, OfferedEffects, target, at]);
    }

    /// <summary>The note's editor, a point in its text, and how many drops
    /// its text holds.</summary>
    internal static (UIElement Over, Point At, Func<string> Landed) EditorDropTarget(ShippedShellHost host, WorkspaceViewModel workspace)
    {
        SlateTextEditor? editor = null;
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => (editor = Descendants<SlateTextEditor>(host.Shell).FirstOrDefault(candidate =>
                    candidate.IsVisible && ReferenceEquals(candidate.DataContext, workspace.ActiveGroup.ActiveTab))) is not null,
                TimeSpan.FromSeconds(20)),
            "premise: the note's editor never showed");
        SlateTextEditor shown = editor!;
        return (shown.TextArea, new Point(120, 30), () => $"drops {Occurrences(shown.Document.Text)}, length {shown.Document.TextLength}");
    }

    /// <summary>The Files filter field, a point in it, and its text.</summary>
    private static (UIElement Over, Point At, Func<string> Landed) FilterDropTarget(ShippedShellHost host)
    {
        TextBox filter = host.Shell.SidebarFilterTextBox;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => filter.IsVisible, TimeSpan.FromSeconds(10)),
            "premise: the Files filter field never showed");
        return (filter, new Point(30, filter.ActualHeight / 2), () => $"text \"{filter.Text}\"");
    }

    private static int Occurrences(string text) =>
        (text.Length - text.Replace(DroppedText, string.Empty, StringComparison.Ordinal).Length) / DroppedText.Length;

    /// <summary>The observable once the dispatcher and layout have
    /// settled.</summary>
    internal static string SettledIn(Window window, Func<string> observe)
    {
        PumpedDispatcher.Drain();
        window.UpdateLayout();
        PumpedDispatcher.Drain();
        return observe();
    }

    /// <summary>A point inside the list row <paramref name="slot"/> rows down
    /// the list's viewport.</summary>
    private static Point RowPointIn(ListBox list, int slot)
    {
        list.UpdateLayout();
        ListBoxItem[] rows = [.. Descendants<ListBoxItem>(list)
            .Where(row => row.IsVisible && row.TranslatePoint(default, list).Y >= 0 && row.TranslatePoint(default, list).Y < list.ActualHeight - 30)
            .OrderBy(row => row.TranslatePoint(default, list).Y)];
        Assert.True(rows.Length > 0, "premise: the list shows no rows");
        ListBoxItem chosen = rows[Math.Min(slot, rows.Length - 1)];
        return chosen.TranslatePoint(new Point(40, chosen.ActualHeight / 2), list);
    }

    /// <summary>A note with eighty headings, long enough that its outline
    /// list scrolls.</summary>
    private static string NoteWithManyHeadings()
    {
        var text = new StringBuilder("# Long note\n\n");
        for (int section = 0; section < 80; section++)
        {
            text.Append(CultureInfo.InvariantCulture, $"## Section {section}\n\nParagraph {section} of the long note.\n\n");
        }

        return text.ToString();
    }

    /// <summary>A touch contact WPF routes through its input manager, as a
    /// digitizer's would, without the stylus stack. Positions are in the
    /// source's root coordinates.</summary>
    private sealed class SyntheticTouchDevice(PresentationSource source) : TouchDevice(Interlocked.Increment(ref s_nextTouchId))
    {
        private static int s_nextTouchId = 38_000;
        private Point _position;
        private TouchAction _action = TouchAction.Down;

        public void Down(Point root)
        {
            SetActiveSource(source);
            _position = root;
            _action = TouchAction.Down;
            Activate();
            _ = ReportDown();
        }

        public void Move(Point root)
        {
            _position = root;
            _action = TouchAction.Move;
            _ = ReportMove();
        }

        public void Up()
        {
            _action = TouchAction.Up;
            _ = ReportUp();
            Deactivate();
        }

        public override TouchPoint GetTouchPoint(IInputElement relativeTo)
        {
            Point point = _position;
            if (relativeTo is Visual visual && ActiveSource?.RootVisual is Visual root && !ReferenceEquals(visual, root)
                && root.TransformToDescendant(visual) is { } transform)
            {
                point = transform.Transform(point);
            }

            return new TouchPoint(this, point, new Rect(point, new Size(1, 1)), _action);
        }

        public override TouchPointCollection GetIntermediateTouchPoints(IInputElement relativeTo) => new();
    }

    /// <summary>Win32 the hosted facts' window check reads; it injects
    /// nothing.</summary>
    private static class WindowNative
    {
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowEnabled(IntPtr window);
    }
}
