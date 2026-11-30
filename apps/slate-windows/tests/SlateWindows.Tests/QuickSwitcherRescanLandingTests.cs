// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Canvas;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W7-7 PR 7 (#1252, R-9 over R-5), codex's merge-delta check (finding 3):
/// the rescan's silent re-rank of an open Quick Open rebuilds its results
/// under a reader on a result row — every row container replaced. The
/// switcher keeps the reader's path selected; the results list now keeps the
/// keys on it too, through R-5's publication keeper.
/// </summary>
public sealed class QuickSwitcherRescanLandingTests
{
    /// <summary>The keys on a result that is NOT the first, a note created
    /// outside Slate ranked ahead of it by the rescan's replacement: the keys
    /// are on the same path's fresh row after the re-rank — one focus change,
    /// never the bare list or the window — and nothing is said.</summary>
    [Fact]
    public void ARescansSilentReRankKeepsTheKeysOnTheReadersResult() => StaThread.RunPumped(
        () =>
        {
            using var host = new Host();
            host.OpenQuickOpen();
            ListBox results = host.Shell.QuickSwitcherResultsList;
            QuickSwitcherRowViewModel reader = host.Switcher.Results[2];
            host.Switcher.SelectedRow = reader;
            results.UpdateLayout();
            Assert.True(Assert.IsType<ListBoxItem>(results.ItemContainerGenerator.ContainerFromItem(reader)).Focus());
            PumpedDispatcher.Drain();
            Assert.Equal(reader.Path, ResultWithKeys());
            host.FocusChanges.Clear();
            host.Announced.Clear();

            // WB-25 stage 2: the rescan's scan put the note in the index;
            // the silent re-rank reads it there.
            host.IndexNote("a-created-outside.md");
            Task replaced = host.Switcher.ReRankForRescanAsync(CancellationToken.None);
            Assert.True(PumpedDispatcher.PumpUntil(() => replaced.IsCompleted, TimeSpan.FromSeconds(10)), "the silent re-rank");
            host.Settle();

            Assert.Contains(host.Switcher.Results, row => row.Path == "a-created-outside.md");
            Assert.DoesNotContain(host.Switcher.Results, row => ReferenceEquals(row, reader));
            Assert.Equal(reader.Path, ResultWithKeys());
            Assert.Equal(reader.Path, host.Switcher.SelectedRow?.Path);
            Assert.True(
                host.FocusChanges.Count == 1 && host.FocusChanges[0] is ListBoxItem,
                "the keys moved " + string.Join(" → ", host.FocusChanges.Select(focus => focus.GetType().Name)));
            Assert.Empty(host.Announced);
        },
        TimeSpan.FromSeconds(120),
        "Quick Open landing fixture timed out.");

    /// <summary>Plan 47 CB-45b (the owner's answer to CB-45's Call 9): the
    /// rescan's silent re-rank removes the result the reader arrowed to, with
    /// the keys in the search field; exactly one sentence names the new
    /// selection, through the real list and its two-way binding, which writes
    /// null into the selection while the rows are cleared.</summary>
    [Fact]
    public void ARescansSilentReRankThatRemovesTheReadersResultNamesTheNewOne() => StaThread.RunPumped(
        () =>
        {
            using var host = new Host(["a.md", "b.md", "c.md", "d.md"]);
            host.OpenQuickOpen();
            host.Switcher.MoveSelection(1);
            host.Switcher.MoveSelection(1);
            Assert.Equal("c.md", host.Switcher.SelectedRow?.Path);
            host.Settle();
            host.Announced.Clear();

            host.Rows = ["a.md", "b.md", "d.md"];
            Task replaced = host.Switcher.ReRankForRescanAsync(CancellationToken.None);
            Assert.True(PumpedDispatcher.PumpUntil(() => replaced.IsCompleted, TimeSpan.FromSeconds(10)), "the silent re-rank");
            host.Settle();

            Assert.Equal("a.md", host.Switcher.SelectedRow?.Path);
            Assert.Equal(["Selected: a"], host.Heard());
        },
        TimeSpan.FromSeconds(120),
        "Quick Open landing fixture timed out.");

    /// <summary>Plan 47 CB-45b: a silent re-rank that keeps the result the
    /// reader arrowed to leaves it theirs, though the list's binding wrote
    /// null into the selection while the rows were cleared: a second silent
    /// re-rank that removes it names the new selection.</summary>
    [Fact]
    public void ARescansSilentReRankLeavesTheReadersKeptResultTheirs() => StaThread.RunPumped(
        () =>
        {
            using var host = new Host(["a.md", "b.md", "c.md", "d.md"]);
            host.OpenQuickOpen();
            host.Switcher.MoveSelection(1);
            host.Switcher.MoveSelection(1);
            Assert.Equal("c.md", host.Switcher.SelectedRow?.Path);
            host.Settle();

            host.Rows = ["new.md", "a.md", "b.md", "c.md", "d.md"];
            Task kept = host.Switcher.ReRankForRescanAsync(CancellationToken.None);
            Assert.True(PumpedDispatcher.PumpUntil(() => kept.IsCompleted, TimeSpan.FromSeconds(10)), "the first silent re-rank");
            host.Settle();
            Assert.Equal("c.md", host.Switcher.SelectedRow?.Path);
            host.Announced.Clear();

            host.Rows = ["new.md", "a.md", "b.md", "d.md"];
            Task removed = host.Switcher.ReRankForRescanAsync(CancellationToken.None);
            Assert.True(PumpedDispatcher.PumpUntil(() => removed.IsCompleted, TimeSpan.FromSeconds(10)), "the second silent re-rank");
            host.Settle();

            Assert.Equal("new.md", host.Switcher.SelectedRow?.Path);
            Assert.Equal(["Selected: new"], host.Heard());
        },
        TimeSpan.FromSeconds(120),
        "Quick Open landing fixture timed out.");

    /// <summary>Plan 47 CB-45b (the lead's widened ruling under Call 9, and
    /// AGENTS.md's rule for a surface a timer republishes: a background save
    /// is one): a Slate-owned write's re-rank with the reader's result still
    /// in its rows keeps it selected and keeps the keys on it, through the
    /// clear of the rows and the republish, and says only its count.</summary>
    [Fact]
    public void AFileChangeReRankKeepsTheReadersResultAndItsKeys() => StaThread.RunPumped(
        () =>
        {
            using var host = new Host(["a.md", "b.md", "c.md", "d.md"]);
            host.OpenQuickOpen();
            ListBox results = host.Shell.QuickSwitcherResultsList;
            QuickSwitcherRowViewModel reader = host.Switcher.Results[2];
            host.Switcher.SelectedRow = reader;
            results.UpdateLayout();
            Assert.True(Assert.IsType<ListBoxItem>(results.ItemContainerGenerator.ContainerFromItem(reader)).Focus());
            PumpedDispatcher.Drain();
            Assert.Equal(reader.Path, ResultWithKeys());
            host.FocusChanges.Clear();
            host.Announced.Clear();

            host.Rows = ["new.md", "a.md", "b.md", "c.md", "d.md"];
            host.Switcher.ApplyFileChanges([(new FileChangeEvent(FileChangeKind.Created, "new.md", null), true)]);
            Assert.True(PumpedDispatcher.PumpUntil(() => !host.Switcher.IsRanking, TimeSpan.FromSeconds(10)), "the write's re-rank");
            host.Settle();

            Assert.Equal(reader.Path, host.Switcher.SelectedRow?.Path);
            Assert.True(
                ResultWithKeys() == reader.Path,
                "the keys moved " + string.Join(" → ", host.FocusChanges.Select(FocusName)));
            Assert.Equal(["5 recent files"], host.Heard());
        },
        TimeSpan.FromSeconds(120),
        "Quick Open landing fixture timed out.");

    /// <summary>Plan 47 CB-45b (the lead's ruling on CB-45b's Call E: one rule
    /// for both re-ranks the reader did not start): with no arrow move, the
    /// keys on the default first row (Tab's landing, no selection change),
    /// a write's re-rank that ranks a new note ahead of it keeps that row
    /// selected and the keys on it, and says only its count.</summary>
    [Fact]
    public void AFileChangeReRankKeepsTheKeysOnASurvivingDefaultRow() => StaThread.RunPumped(
        () =>
        {
            using var host = new Host(["a.md", "b.md", "c.md", "d.md"]);
            host.OpenQuickOpen();
            ListBox results = host.Shell.QuickSwitcherResultsList;
            QuickSwitcherRowViewModel first = Assert.IsType<QuickSwitcherRowViewModel>(host.Switcher.SelectedRow);
            Assert.Equal("a.md", first.Path);
            results.UpdateLayout();
            Assert.True(Assert.IsType<ListBoxItem>(results.ItemContainerGenerator.ContainerFromItem(first)).Focus());
            PumpedDispatcher.Drain();
            Assert.Equal("a.md", ResultWithKeys());
            host.FocusChanges.Clear();
            host.Announced.Clear();

            host.Rows = ["new.md", "a.md", "b.md", "c.md", "d.md"];
            host.Switcher.ApplyFileChanges([(new FileChangeEvent(FileChangeKind.Created, "new.md", null), true)]);
            Assert.True(PumpedDispatcher.PumpUntil(() => !host.Switcher.IsRanking, TimeSpan.FromSeconds(10)), "the write's re-rank");
            host.Settle();

            Assert.Equal("a.md", host.Switcher.SelectedRow?.Path);
            Assert.True(
                ResultWithKeys() == "a.md",
                "the keys moved " + string.Join(" → ", host.FocusChanges.Select(FocusName)));
            Assert.Equal(["5 recent files"], host.Heard());
        },
        TimeSpan.FromSeconds(120),
        "Quick Open landing fixture timed out.");

    private static string FocusName(IInputElement focus) =>
        focus is ListBoxItem { DataContext: QuickSwitcherRowViewModel row } ? $"row {row.Path}" : focus.GetType().Name;

    private static string? ResultWithKeys() =>
        Keyboard.FocusedElement is ListBoxItem { DataContext: QuickSwitcherRowViewModel row } ? row.Path : null;

    /// <summary>The shipped shell's content — its Quick Open overlay among
    /// it — over a scanned four-note vault, lifted into a shown window of its
    /// own (the palette shell host's technique, not activated). The switcher
    /// is attached through the lifecycle's own setter, so the shell observes
    /// it as it does a real vault's.</summary>
    private sealed class Host : IDisposable
    {
        private readonly FixtureVault _fixture = FixtureVault.Create(4, "quick-open-landing");
        private readonly Func<bool> _priorOverlayProbe = CanvasSurfaceView.ShellOverlayIsOpen;
        private readonly VaultSession _session;
        private readonly VaultLifecycleViewModel _lifecycle;
        private readonly Window _window;

        /// <param name="rows">Plan 47 CB-45b: when given, Quick Open ranks
        /// <see cref="Rows"/> through a fake rank instead of the index, so a
        /// fact can remove a row from a re-rank.</param>
        public Host(string[]? rows = null)
        {
            Assert.Null(Application.Current);
            _session = VaultSession.OpenFilesystem(_fixture.Root);
            using (var cancel = new CancelToken())
            {
                _session.ScanInitial(cancel);
            }

            Shell = new MainWindow();
            _lifecycle = Assert.IsType<VaultLifecycleViewModel>(Shell.DataContext);
            Rows = rows ?? [];
            Switcher = new QuickSwitcherViewModel(
                _session,
                _fixture.Root,
                Announced.Add,
                localAppDataRoot: _fixture.Root,
                rankTop: rows is null
                    ? null
                    : (_, _, _) => new SwitcherRankPage(
                        [.. Rows.Select(path => new SwitcherRow(path, path, Path.GetFileNameWithoutExtension(path), 1, []))],
                        (ulong)Rows.Length));
            SetField("_session", _session);
            SetField("_vaultPath", _fixture.Root);
            SetProperty(nameof(VaultLifecycleViewModel.IsVaultOpen), true);
            SetProperty(nameof(VaultLifecycleViewModel.QuickSwitcher), Switcher);

            UIElement content = Assert.IsAssignableFrom<UIElement>(Shell.Content);
            Shell.Content = null;
            _window = new Window
            {
                Content = content,
                DataContext = _lifecycle,
                Width = 1120,
                Height = 720,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            _window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(
                    "pack://application:,,,/SlateWindows;component/Themes/Slate.Light.xaml",
                    UriKind.Absolute),
            });
            _window.AddHandler(
                Keyboard.GotKeyboardFocusEvent,
                new KeyboardFocusChangedEventHandler((_, e) => FocusChanges.Add(e.NewFocus)),
                handledEventsToo: true);
            _window.Show();
            Settle();
        }

        public MainWindow Shell { get; }

        public QuickSwitcherViewModel Switcher { get; }

        /// <summary>The scanned vault's notes.</summary>
        public int NoteCount => 4;

        /// <summary>A note the index gains, as a rescan's scan would add
        /// one created outside Slate.</summary>
        public void IndexNote(string path) => _ = _session.CreateExclusive(path, "outside\n");

        public List<A11yEvent> Announced { get; } = [];

        /// <summary>The paths the fake rank answers, when the host has one.</summary>
        public string[] Rows { get; set; }

        /// <summary>Core's rendering of each announcement, in order.</summary>
        public string[] Heard() => [.. Announced.Select(announced => SlateUniffiMethods.A11yRender(announced).Text)];

        public List<IInputElement> FocusChanges { get; } = [];

        /// <summary>Open Quick Open and pump until its first rank has
        /// published every note.</summary>
        public void OpenQuickOpen()
        {
            Switcher.Open();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Switcher.Results.Count == NoteCount, TimeSpan.FromSeconds(10)),
                "Quick Open's first rank never published");
            Settle();
        }

        /// <summary>Layout, then everything queued, twice over.</summary>
        public void Settle()
        {
            for (int round = 0; round < 2; round++)
            {
                _window.UpdateLayout();
                PumpedDispatcher.Drain();
            }
        }

        public void Dispose()
        {
            try
            {
                Switcher.Dismiss();
                SetProperty(nameof(VaultLifecycleViewModel.QuickSwitcher), null);
                SetProperty(nameof(VaultLifecycleViewModel.IsVaultOpen), false);
                SetField("_session", null);
                SetField("_vaultPath", string.Empty);
                _window.Close();
                Shell.Close();
                PumpedDispatcher.Drain();
                Switcher.Dispose();
                _session.Dispose();
                _fixture.Dispose();
            }
            finally
            {
                CanvasSurfaceView.ShellOverlayIsOpen = _priorOverlayProbe;
            }
        }

        private void SetField(string name, object? value) =>
            (typeof(VaultLifecycleViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone"))
            .SetValue(_lifecycle, value);

        private void SetProperty(string name, object? value) =>
            (typeof(VaultLifecycleViewModel).GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"VaultLifecycleViewModel.{name} is gone"))
            .SetValue(_lifecycle, value);
    }
}
