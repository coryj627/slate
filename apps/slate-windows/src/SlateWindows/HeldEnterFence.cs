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
/// a press. An Enter pressed in the text and held types a line per repeat, as before. The note's
/// editor calls the fence from its own key overrides, and a TextBox takes one by
/// <c>local:HeldEnterFence.IsEnabled="True"</c>.
/// </summary>
internal sealed class HeldEnterFence
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(HeldEnterFence), new PropertyMetadata(false, OnIsEnabledChanged));

    private readonly UIElement _text;
    private readonly Action _typeTheLine;

    /// <param name="text">The text's element.</param>
    /// <param name="typeTheLine">Types the new line an Enter types there, as the text's own
    /// Enter does.</param>
    internal HeldEnterFence(UIElement text, Action typeTheLine)
    {
        _text = text;
        _typeTheLine = typeTheLine;
    }

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>A key-down, before the text acts on it. Whether the text does nothing with it
    /// now: it is an Enter held from elsewhere, or one in doubt whose line is held back. Ctrl or
    /// Alt with Enter types no line, so one of those in doubt goes on.</summary>
    internal bool Stops(KeyEventArgs e)
    {
        switch (HeldKey.Read(e))
        {
            case EnterPress.FromElsewhere:
                break;
            case EnterPress.InDoubt when (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.None:
                HeldKey.HoldBack(_text, _typeTheLine, actsWhenTheKeysLeave: true);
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

        var fence = new HeldEnterFence(box, () => EditingCommands.EnterParagraphBreak.Execute(null, box));
        box.PreviewKeyDown += (_, key) => fence.Stops(key);
        box.PreviewKeyUp += (_, key) => HeldKey.Saw(key);
        box.LostKeyboardFocus += (_, _) => fence.EndThePress();
        box.DataContextChanged += (_, _) => fence.TheDocumentChanged();
    }
}
