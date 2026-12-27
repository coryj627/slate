// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
