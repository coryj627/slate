// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace SlateWindows;

/// <summary>
/// Plan 47 CB-46 (#2222): one multi-line text's fence against an Enter held from elsewhere. An
/// Enter held on the row that opened a text went on into it and typed new lines the reader did
/// not ask for. <see cref="HeldKey.Read"/> says what each Enter is. One held from elsewhere types
/// nothing until it is let go. One in doubt types its line a moment later, once it proves to be
/// a press, and where it was pressed: a screen reader can move the caret or the selection with no
/// key in the meantime. An Enter pressed in the text and held types a line per repeat, as before.
/// The note's editor calls the fence from its own key overrides, and a TextBox takes one by
/// <c>local:HeldEnterFence.IsEnabled="True"</c>.
/// </summary>
internal sealed class HeldEnterFence
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(HeldEnterFence), new PropertyMetadata(false, OnIsEnabledChanged));

    private readonly UIElement _text;
    private readonly Func<(Action Act, bool WhenTheKeysLeave)?> _aim;

    /// <param name="text">The text's element.</param>
    /// <param name="aim">Called as an Enter in doubt comes. It notes the caret, the selection and
    /// the modifiers, and answers what does later, there, what the text's own Enter would have done
    /// now, and whether it is still done once the keys leave. Null when nothing here answers an
    /// Enter with those modifiers.</param>
    internal HeldEnterFence(UIElement text, Func<(Action Act, bool WhenTheKeysLeave)?> aim)
    {
        _text = text;
        _aim = aim;
    }

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>A key-down, before the text acts on it. Whether the text does nothing with it
    /// now: it is an Enter held from elsewhere, or one in doubt. One in doubt never goes on, since it
    /// may be a hold's repeat. What it would do is held back, or it does nothing.</summary>
    internal bool Stops(KeyEventArgs e)
    {
        switch (HeldKey.Read(e))
        {
            case EnterPress.FromElsewhere:
                break;
            case EnterPress.InDoubt:
                if (_aim() is { } aimed)
                {
                    HeldKey.HoldBack(_text, aimed.Act, aimed.WhenTheKeysLeave);
                }

                break;
            default:
                return false;
        }

        e.Handled = true;
        return true;
    }

    /// <summary>The keys left the text.</summary>
    internal void EndThePress() => HeldKey.EndThePressIn(_text);

    /// <summary>The text shows another document. A line held back was the last one's.</summary>
    internal void TheDocumentChanged()
    {
        HeldKey.DropTheHeldBackIn(_text);
        HeldKey.EndThePressIn(_text);
    }

    /// <summary>The fence on a TextBox, set once in XAML. The box's document is its data context:
    /// a sheet that opens over the one it shows hands the box its own.</summary>
    private static void OnIsEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBox box || e.NewValue is not true)
        {
            return;
        }

        var fence = new HeldEnterFence(box, () =>
            (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.None ? (AimTheLine(box), true) : null);
        box.PreviewKeyDown += (_, key) => fence.Stops(key);
        box.PreviewKeyUp += (_, key) => HeldKey.Saw(key);
        box.LostKeyboardFocus += (_, _) => fence.EndThePress();
        box.DataContextChanged += (_, _) => fence.TheDocumentChanged();
    }

    /// <summary>The line for a TextBox. With the caret and the selection as they were, it is the
    /// box's own Enter. If they have moved, that Enter is made where it was pressed, and the
    /// reader's later caret or selection is put back around it, all as one edit.</summary>
    private static Action AimTheLine(TextBox box)
    {
        string text = box.Text;
        int start = box.SelectionStart;
        int end = start + box.SelectionLength;
        string selected = box.SelectedText;
        return () =>
        {
            string now = box.Text;
            int from = WhereItIsNow(start, text, now);
            int to = Math.Max(from, WhereItIsNow(end, text, now));
            if (now[from..to] != selected)
            {
                // What was selected has been replaced since. The new text stays.
                to = from;
            }

            int laterStart = box.SelectionStart;
            int laterEnd = laterStart + box.SelectionLength;
            if (laterStart == from && laterEnd == to)
            {
                EditingCommands.EnterParagraphBreak.Execute(null, box);
                return;
            }

            if (box.IsReadOnly)
            {
                return;
            }

            using (box.DeclareChangeBlock())
            {
                box.Select(from, to - from);
                EditingCommands.EnterParagraphBreak.Execute(null, box);
                int line = box.SelectionStart - from;
                // A selection that ends where the line went ends before it. Anything else there
                // goes after it.
                int After(int place, bool endsASelection) =>
                    place < from || (place == from && endsASelection) ? place
                    : place >= to ? place - (to - from) + line
                    : from + line;
                int newStart = After(laterStart, endsASelection: false);
                int newEnd = Math.Max(newStart, After(laterEnd, endsASelection: laterEnd > laterStart));
                box.Select(newStart, newEnd - newStart);
            }
        };
    }

    /// <summary>Where a place in <paramref name="before"/> is in <paramref name="now"/>, when one
    /// stretch of the text was changed in between: a TextBox has no anchors. A place inside that
    /// stretch, or where text was put in, is at its start: the Enter came first.</summary>
    private static int WhereItIsNow(int place, string before, string now)
    {
        int shortest = Math.Min(before.Length, now.Length);
        int same = 0;
        while (same < shortest && before[same] == now[same])
        {
            same++;
        }

        int sameEnd = 0;
        while (sameEnd < shortest - same && before[^(sameEnd + 1)] == now[^(sameEnd + 1)])
        {
            sameEnd++;
        }

        return place <= same ? place
            : place >= before.Length - sameEnd ? place + now.Length - before.Length
            : same;
    }
}
