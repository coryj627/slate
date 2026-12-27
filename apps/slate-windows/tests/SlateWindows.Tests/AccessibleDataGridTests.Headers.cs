// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SlateWindows.Grids;

namespace SlateWindows.Tests;

/// <summary>
/// #2050: a grid header keeps the underscores in the name a screen reader is given. WPF's header
/// peers read a string header as text with an access-key marker: they drop its first single
/// underscore from the name and make a doubled one single.
/// </summary>
public sealed partial class AccessibleDataGridTests
{
    /// <summary>
    /// #2050: each row header is named by its row's value in the row-header column, as it is:
    /// "my_notes.md", not "mynotes.md", and "a__b.md", not "a_b.md". The row header draws
    /// nothing (#1769), so its name is all a screen reader has of it.
    /// </summary>
    [Fact]
    public void ARowHeaderKeepsTheUnderscoresInItsName()
    {
        string[] rows = ["my_notes.md", "a__b.md"];
        string[] names = InTheShippedTheme(dark: false, highContrast: false, window =>
        {
            var grid = new AccessibleDataGrid { Announce = _ => { } };
            window.Content = grid;
            grid.Bind(
                [new AccessibleGridColumn { Header = "Name", Cell = row => (string)row, IsRowHeader = true }],
                rows,
                "2 rows.",
                "Notes",
                rowAutomationName: row => (string)row,
                rowKey: row => (string)row);
            window.UpdateLayout();
            PumpedDispatcher.Drain();
            return rows
                .Select(row => (DataGridRow)grid.Grid.ItemContainerGenerator.ContainerFromItem(row))
                .Select(container => ShownShell.Descendants(container).OfType<DataGridRowHeader>().Single())
                .Select(header => UIElementAutomationPeer.CreatePeerForElement(header).GetName())
                .ToArray();
        });

        Assert.Equal(rows, names);
    }

    /// <summary>
    /// #2050: each column header is named by its column's header as it is: a Base column
    /// "due_date" was named "duedate", "a_b_c" "ab_c", and "a__b" "a_b". In each appearance it
    /// draws the header whole, through no access text, and the drawn text paints the colour its
    /// presenter holds. Those three are guards: by reading they hold on the base too, where
    /// Fluent's template puts no colour of its own on the presenter.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AColumnHeaderKeepsTheUnderscoresInItsNameAndItsText(bool dark, bool highContrast)
    {
        string[] headers = ["due_date", "a_b_c", "a__b"];
        (string[] names, string[] drawn, int accessTexts, string[] offColour) = InTheShippedTheme(dark, highContrast, window =>
        {
            var grid = new AccessibleDataGrid { Announce = _ => { } };
            window.Content = grid;
            grid.Bind(
                [.. headers.Select(header => new AccessibleGridColumn { Header = header, Cell = row => (string)row })],
                ["a row"],
                "1 row.",
                "Notes",
                rowAutomationName: row => (string)row,
                rowKey: row => (string)row);
            window.UpdateLayout();
            PumpedDispatcher.Drain();
            DataGridColumnHeader[] shown = ShownShell.Descendants(grid.Grid).OfType<DataGridColumnHeader>()
                .Where(header => header.Column is not null)
                .OrderBy(header => header.Column.DisplayIndex)
                .ToArray();
            ContentPresenter[] presenters = shown
                .Select(header => ShownShell.Descendants(header).OfType<ContentPresenter>()
                    .First(presenter => ReferenceEquals(presenter.TemplatedParent, header)))
                .ToArray();
            TextBlock[] texts = presenters
                .Select(presenter => ShownShell.Descendants(presenter).OfType<TextBlock>().Single())
                .ToArray();
            return (
                shown.Select(header => UIElementAutomationPeer.CreatePeerForElement(header).GetName()).ToArray(),
                texts.Select(text => text.Text).ToArray(),
                shown.Sum(header => ShownShell.Descendants(header).OfType<AccessText>().Count()),
                presenters.Zip(texts)
                    .Where(pair => !(System.Windows.Documents.TextElement.GetForeground(pair.First) is SolidColorBrush held
                        && pair.Second.Foreground is SolidColorBrush painted
                        && held.Color == painted.Color))
                    .Select(pair => pair.Second.Text)
                    .ToArray());
        });

        Assert.Equal(headers, names);
        Assert.Equal(headers, drawn);
        Assert.Equal(0, accessTexts);
        Assert.Empty(offColour);
    }

    /// <summary>A window with the app's own resources merged, in the given appearance, shown
    /// for <paramref name="body"/> (ThemeDesignSystemTests' realization): the header templates
    /// are the ones the app draws.</summary>
    private static T InTheShippedTheme<T>(bool dark, bool highContrast, Func<Window, T> body) =>
        StaThread.Run(
            () =>
            {
                // Registers the pack: scheme without constructing an Application.
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
                var window = new Window
                {
                    Width = 400,
                    Height = 300,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Left = -10_000,
                    Top = -10_000,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                };
                foreach (ResourceDictionary layer in ThemeManager.DictionariesFor(dark ? SlateTheme.Dark : SlateTheme.Light, highContrast))
                {
                    window.Resources.MergedDictionaries.Add(layer);
                }

                try
                {
                    window.Show();
                    PumpedDispatcher.Drain();
                    return body(window);
                }
                finally
                {
                    window.Close();
                    PumpedDispatcher.Drain();
                }
            },
            TimeSpan.FromSeconds(60),
            "the themed grid window timed out.");
}
