// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Bases;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2222): a held Enter that reaches a base in list view opens no row until the
/// key is let go, the rule <see cref="AccessibleDataGridTests"/> holds for the grid. The keys are
/// sent through <see cref="TimedKeys"/> to a real surface over a real base.
/// </summary>
public sealed class BaseListHeldEnterTests : IDisposable
{
    private readonly FixtureVault _fixture;
    private readonly VaultSession _session;

    public BaseListHeldEnterTests()
    {
        _fixture = FixtureVault.Create(3, "base-list-held-enter");
        File.WriteAllText(
            Path.Combine(_fixture.Root, "Notes.base"),
            "filters: 'file.ext == \"md\"'\nviews:\n  - type: list\n    name: Rows\n    order:\n      - file.name\n");
        _session = VaultSession.OpenFilesystem(_fixture.Root);
        using var cancel = new CancelToken();
        _session.ScanInitial(cancel);
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    /// <summary>The repeats of an Enter pressed on whatever opened the base open none of its
    /// rows. A new press opens the row that holds the keys, once, and its own repeats open it no
    /// second time.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldEnterOpensNoListRowUntilANewPress(bool underNvda) => StaThread.RunPumped(
        () =>
        {
            var document = new BaseDocumentViewModel(_session, "Notes.base", _ => { }, synchronousForTests: true);
            document.Load();
            var opened = new List<BasesRow>();
            document.OpenRowFromSurface = opened.Add;
            var surface = new BaseSurfaceView { Model = document };
            var window = new Window
            {
                Content = surface,
                Width = 600,
                Height = 400,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                Left = -10_000,
                Top = -10_000,
                WindowStartupLocation = WindowStartupLocation.Manual,
            };
            // As the shell's window does: every key passes the held-key rule on its way.
            window.PreviewKeyDown += (_, e) => HeldKey.Saw(e);
            window.PreviewKeyUp += (_, e) => HeldKey.Saw(e);
            window.Show();
            window.UpdateLayout();
            try
            {
                _ = window.Activate();
                PumpedDispatcher.Drain();
                Assert.True(surface.ListForTests.IsVisible, "premise: the base does not show its list");
                Assert.True(surface.LandInSurface(), "premise: the base took no keys");
                PumpedDispatcher.Drain();
                BasesRow row = (Keyboard.FocusedElement as ListBoxItem)?.DataContext is BaseListItemViewModel { Row: { } landed }
                    ? landed
                    : throw new Xunit.Sdk.XunitException($"premise: the keys are not on a list row (they are on {Keyboard.FocusedElement})");

                using var keys = new TimedKeys(window);
                if (underNvda)
                {
                    keys.PairsAfterARawPress(0, 3);
                }
                else
                {
                    keys.RawRepeats(0, 3);
                    keys.Up(80);
                }

                Assert.True(opened.Count == 0, $"a held Enter's three repeats opened {opened.Count} rows");

                keys.Down(2000);
                keys.RawRepeats(2500, 2);
                keys.Up(2550);

                Assert.True(opened.Count == 1, $"a new Enter held for two repeats opened {opened.Count} rows, not one");
                Assert.Same(row, opened[0]);
            }
            finally
            {
                window.Close();
                document.Shutdown();
            }
        },
        TimeSpan.FromSeconds(60),
        "The held-Enter list fact timed out.");
}
