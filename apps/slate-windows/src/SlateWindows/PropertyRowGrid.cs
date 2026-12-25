// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using SlateWindows.Panels;

namespace SlateWindows;

/// <summary>#1795: a property row: its key, value, buttons and validation message, in
/// that order. In a narrow editor they stack, because side by side the key and the
/// buttons leave the value no width at all. Tab order stays the same either way. Plan 47
/// CB-46 (#2040 (a)): it also keeps one press to one step on the row's Save and Delete and in
/// its texts (<see cref="OnPreviewKeyDown"/>).</summary>
internal sealed class PropertyRowGrid : Grid
{
    /// <summary>Under this at the ramp's body size, side by side leaves the value too
    /// narrow to read. It grows with the text (DS-5).</summary>
    internal const double StackBelow = 340;

    private bool _stacked;

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Place(sizeInfo.NewSize.Width);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == TextElement.FontSizeProperty && IsLoaded)
        {
            Place(ActualWidth);
        }
    }

    /// <summary>Plan 47 CB-46 (#2040 (a), the lead's ruling): Save stays on through its write, so
    /// an Enter held on it, on the row's Delete, or in the row's field, would press again with
    /// each repeat and say the wait each time. An Enter held down (<see cref="HeldKey.IsRepeating"/>:
    /// the keyboard's own repeat, or one held from elsewhere) does nothing there: the press that
    /// began it acted once. NVDA's repeats in the field of their press read as presses. While an
    /// Enter can only say the wait, one at a hold's pace does nothing either
    /// (<see cref="HeldKey.CameAtAHoldsPace"/>). Space presses a button once, at its key-up, and
    /// passes.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Enter
            && !e.Handled
            && DataContext is PropertyRowViewModel row
            && ActsOnTheRow(e.OriginalSource, row)
            && (HeldKey.IsRepeating(e) || (CanOnlySayTheWait(e.OriginalSource, row) && HeldKey.CameAtAHoldsPace(e))))
        {
            e.Handled = true;
        }
    }

    /// <summary>Whether an Enter on <paramref name="source"/> acts on <paramref name="row"/>: a
    /// text in it (its field, or a list item's field, whose Enter commits the row), its Save, or
    /// its Delete.</summary>
    private static bool ActsOnTheRow(object source, PropertyRowViewModel row) =>
        source is TextBoxBase
        || (source is ButtonBase { Command: { } command }
            && (ReferenceEquals(command, row.CommitCommand) || ReferenceEquals(command, row.DeleteCommand)));

    /// <summary>Whether an Enter on <paramref name="source"/> now can only say the wait. Delete asks
    /// its confirmation before the note's other writes can refuse it, so there only the row's own
    /// saving counts.</summary>
    private static bool CanOnlySayTheWait(object source, PropertyRowViewModel row) =>
        source is ButtonBase { Command: { } command } && ReferenceEquals(command, row.DeleteCommand)
            ? row.Saving
            : row.CommitMustWait;

    private void Place(double width)
    {
        bool stacked = width < StackBelow * (TextElement.GetFontSize(this) / TypeRamp.Body.Size);
        if (stacked == _stacked || Children.Count != 4)
        {
            return;
        }

        _stacked = stacked;
        Place(Children[0], 0, 0, stacked ? 3 : 1, default);
        Place(Children[1], stacked ? 1 : 0, stacked ? 0 : 1, stacked ? 3 : 1, stacked ? new Thickness(0, 4, 0, 0) : new Thickness(8, 0, 0, 0));
        Place(Children[2], stacked ? 2 : 0, stacked ? 0 : 2, stacked ? 3 : 1, stacked ? new Thickness(0, 4, 0, 0) : new Thickness(8, 0, 0, 0));
        Place(Children[3], stacked ? 3 : 1, stacked ? 0 : 1, stacked ? 3 : 2, stacked ? new Thickness(0, 2, 0, 0) : new Thickness(8, 2, 0, 0));
    }

    private static void Place(UIElement child, int row, int column, int span, Thickness margin)
    {
        SetRow(child, row);
        SetColumn(child, column);
        SetColumnSpan(child, span);
        ((FrameworkElement)child).Margin = margin;
    }
}
