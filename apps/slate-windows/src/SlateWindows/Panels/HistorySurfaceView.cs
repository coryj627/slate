// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Panels;

/// <summary>
/// W4-7 (#739): the history leaf body — the mac HistoryPanel twin.
/// Two segments ("This note" / "Deleted", contract H2), the
/// day-grouped version list with the inline markers toggle (H3/H4),
/// the diff surface as a sequential walkthrough (H5 — never a
/// side-by-side dump), the compare model (H6), restore / Restore As…
/// via the coordinator seams (H7/H9), deleted recovery (H10), and
/// the since-open section (H8). Rebuilt wholesale on every VM
/// publish; every sentence is core's or a recorded label (HINV-1).
///
/// UIA delivery rules (red team round 1): row and diff-operation
/// hosts are AutomationNamedRowBorder — a plain Border creates NO
/// peer, so a name set on one never reaches UIA — and their visual
/// text is AutomationPresentationTextBlock so each host is ONE
/// accessible stop. Every rebuild preserves keyboard focus by
/// automation identity, because Children.Clear() under the focused
/// element otherwise drops focus out of the panel.
/// </summary>
internal sealed class HistorySurfaceView : UserControl
{
    public static readonly DependencyProperty ModelProperty =
        DependencyProperty.Register(
            nameof(Model),
            typeof(HistoryViewModel),
            typeof(HistorySurfaceView),
            new PropertyMetadata(null, OnModelChanged));

    private readonly RadioButton _segmentThisNote;
    private readonly RadioButton _segmentDeleted;
    private readonly ScrollViewer _thisNoteScroll;
    private readonly StackPanel _thisNotePanel;
    private readonly ScrollViewer _deletedScroll;
    private readonly StackPanel _deletedPanel;
    private bool _deletedSegmentActive;
    private bool _pendingFocusHead;
    /// <summary>The render generation a destination row's focus request
    /// was made after: the first newest render past it lands the keys in
    /// the row's box. Null when no request is armed.</summary>
    private int? _stagingFocusAfter;

    /// <summary>Bumped by each render; a render's focus step acts only
    /// while its render is the newest.</summary>
    private int _renderGeneration;

    /// <summary>The focus key of the newest render whose step has not run
    /// yet: a render after it finds the keys on an element that render
    /// detached, and carries this key instead.</summary>
    private (string Id, string Name)? _queuedFocusKey;
    private bool _focusStepQueued;
    private bool _suppressSegmentFallbackOnce;
    private (string Message, int Press)? _renderedRefusal;

    /// <summary>Plan 47 CB-46 (#1989): the newest render built the Show
    /// older button.</summary>
    private bool _loadOlderShown;
    private bool _loadOlderCheckQueued;

    public HistorySurfaceView()
    {
        AutomationProperties.SetAutomationId(this, "HistorySurface");

        // The bibliography two-segment pattern (contract H2): a
        // radio group named "History scope"; switching never
        // announces and never eagerly re-queries.
        _segmentThisNote = new RadioButton
        {
            Content = "This note",
            GroupName = "HistoryScope",
            IsChecked = true,
            Margin = new Thickness(0, 0, 12, 0),
        };
        AutomationProperties.SetAutomationId(
            _segmentThisNote, "HistorySegmentThisNote");
        _segmentThisNote.Checked += (_, _) => SwitchSegment(deleted: false);
        _segmentDeleted = new RadioButton
        {
            Content = "Deleted",
            GroupName = "HistoryScope",
        };
        AutomationProperties.SetAutomationId(
            _segmentDeleted, "HistorySegmentDeleted");
        _segmentDeleted.Checked += (_, _) => SwitchSegment(deleted: true);
        var segments = new WrapPanel();
        segments.Children.Add(_segmentThisNote);
        segments.Children.Add(_segmentDeleted);
        // W7-7 PR 4 (#1247, R-5; the owner's S2, the sweep's G2): a Windows
        // radio group — an arrow checks the segment it reaches (it moved
        // focus alone while the version list stayed, and walked out of the
        // leaf from either end), Cycle keeps every other arrow in the group,
        // one Tab stop, the checked segment its stop. Switching still never
        // announces (H2): an arrow is the focus speech alone.
        KeyboardNavigation.SetTabNavigation(segments, KeyboardNavigationMode.Once);
        KeyboardNavigation.SetDirectionalNavigation(segments, KeyboardNavigationMode.Cycle);
        RadioGroupArrows.SetIsEnabled(segments, true);
        // The group name rides a LANDMARK border, never the panel —
        // a StackPanel gets no peer and the name is dropped (the
        // recorded W4-5 bibliography fix, re-learned in red team
        // round 1).
        var segmentsLandmark = new AutomationLandmarkBorder
        {
            Child = segments,
            Margin = new Thickness(0, 0, 0, 8),
        };
        AutomationProperties.SetName(segmentsLandmark, "History scope");

        _thisNotePanel = new StackPanel();
        _thisNoteScroll = new ScrollViewer
        {
            Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _thisNotePanel,
        };
        _deletedPanel = new StackPanel();
        _deletedScroll = new ScrollViewer
        {
            Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _deletedPanel,
            Visibility = Visibility.Collapsed,
        };

        var layout = new DockPanel();
        DockPanel.SetDock(segmentsLandmark, Dock.Top);
        layout.Children.Add(segmentsLandmark);
        var contentHost = new Grid();
        contentHost.Children.Add(_thisNoteScroll);
        contentHost.Children.Add(_deletedScroll);
        layout.Children.Add(contentHost);
        Content = layout;
    }

    public HistoryViewModel? Model
    {
        get => (HistoryViewModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    private static void OnModelChanged(
        DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (HistorySurfaceView)d;
        if (e.OldValue is HistoryViewModel oldModel)
        {
            oldModel.Published -= view.OnPublished;
            oldModel.PropertyChanged -= view.OnModelPropertyChanged;
            oldModel.FocusHeadRequested -= view.OnFocusHeadRequested;
        }
        if (e.NewValue is HistoryViewModel model)
        {
            model.Published += view.OnPublished;
            model.PropertyChanged += view.OnModelPropertyChanged;
            model.FocusHeadRequested += view.OnFocusHeadRequested;
            view.RenderAll();
        }
    }

    private void OnPublished(object? sender, EventArgs e) => RenderAll();

    private void OnModelPropertyChanged(
        object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HistoryViewModel.Path))
        {
            _pendingFocusHead = false;
            _renderedRefusal = null;
        }
        if (e.PropertyName is nameof(HistoryViewModel.DestinationStaging)
            && Model?.DestinationStaging is null)
        {
            _stagingFocusAfter = null;
        }
        if (e.PropertyName is nameof(HistoryViewModel.InlineDiff)
            or nameof(HistoryViewModel.SinceOpen)
            or nameof(HistoryViewModel.IsLoading)
            or nameof(HistoryViewModel.LoadError)
            or nameof(HistoryViewModel.IsDeletedLoading)
            or nameof(HistoryViewModel.DeletedError)
            or nameof(HistoryViewModel.DestinationStaging)
            or nameof(HistoryViewModel.Path))
        {
            RenderAll();
        }
        if (e.PropertyName is nameof(HistoryViewModel.CanLoadOlder))
        {
            QueueLoadOlderCheck();
        }
    }

    /// <summary>Plan 47 CB-46 (#1989): Show older goes when no read can
    /// follow it. A note that leaves the disk drops the paging cursor and
    /// publishes nothing, so the button would stay with nothing behind it.
    /// The check runs after the change's own work: a load or a page that
    /// moves the cursor renders the surface itself, and the check then
    /// finds the button as the model has it and renders nothing more. A
    /// rebuild that drops the button while the keys are on it lands them
    /// on the segment, as any rebuild does for a stop that is gone.</summary>
    private void QueueLoadOlderCheck()
    {
        if (_loadOlderCheckQueued || !_loadOlderShown)
        {
            return;
        }
        _loadOlderCheckQueued = true;
        _ = Dispatcher.InvokeAsync(() =>
        {
            _loadOlderCheckQueued = false;
            if (_loadOlderShown && Model is { CanLoadOlder: false })
            {
                RenderAll();
            }
        });
    }

    private void SwitchSegment(bool deleted)
    {
        if (_deletedSegmentActive == deleted)
        {
            return;
        }
        _deletedSegmentActive = deleted;
        _thisNoteScroll.Visibility =
            deleted ? Visibility.Collapsed : Visibility.Visible;
        _deletedScroll.Visibility =
            deleted ? Visibility.Visible : Visibility.Collapsed;
        if (deleted)
        {
            // Lazy on first visit, reloaded on later visits (H2/H10).
            Model?.LoadDeletedFiles();
        }
    }

    // --- Rendering ---

    private void RenderAll()
    {
        _renderGeneration++;
        (string Id, string Name)? focusKey = CaptureFocusKey();
        if (focusKey is null && _focusStepQueued && KeysOnADetachedElement())
        {
            // An earlier render, whose step has not run, detached the
            // element that holds the keys: its key is still theirs.
            focusKey = _queuedFocusKey;
        }
        RenderThisNote();
        RenderDeleted();
        AfterRender(focusKey);
    }

    private void RenderThisNote()
    {
        _thisNotePanel.Children.Clear();
        _loadOlderShown = false;
        if (Model is not { } model)
        {
            return;
        }
        if (model.Path is null)
        {
            _thisNotePanel.Children.Add(EmptyText(
                "Select a note to see its history.", "HistoryNoNote"));
            return;
        }
        RenderSinceOpen(model);
        RenderVersionHeader(model);
        if (model.InlineDiff is { AnchorPosition: null } headerDiff)
        {
            _thisNotePanel.Children.Add(BuildInlineDiff(headerDiff));
        }
        if (model.LoadError is { } error)
        {
            _thisNotePanel.Children.Add(CaptionText(error, "HistoryLoadError"));
            return;
        }
        if (model.ShowLoading)
        {
            _thisNotePanel.Children.Add(EmptyText(
                "Loading history…", "HistoryLoading", accessibleName: "Loading history."));
            return;
        }
        if (model.ShowEmptyState)
        {
            _thisNotePanel.Children.Add(EmptyText(
                "No versions yet. Versions are recorded as you save.",
                "HistoryNoVersions"));
            return;
        }
        bool stagingAnchored = false;
        foreach (HistoryDayGroup group in model.DayGroups)
        {
            _thisNotePanel.Children.Add(
                BuildDayGroup(model, group, ref stagingAnchored));
        }
        if (!stagingAnchored
            && model.DestinationStaging is { ForDeletedFile: false } orphan)
        {
            // The staged version's row is not in the visible window
            // (positions shifted past the page, or the row is marker-
            // filtered): the row stays open, un-anchored, at the end —
            // identity is staged, so the commit is still exact.
            _thisNotePanel.Children.Add(BuildVersionDestinationRow(model, orphan));
        }
        if (model.CanLoadOlder)
        {
            var older = new Button
            {
                Content = "Show older versions",
                Margin = new Thickness(0, 8, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 2, 10, 2),
            };
            AutomationProperties.SetAutomationId(older, "HistoryLoadOlder");
            older.Click += (_, _) => Model?.LoadOlder();
            _thisNotePanel.Children.Add(older);
            _loadOlderShown = true;
        }
    }

    private void RenderSinceOpen(HistoryViewModel model)
    {
        if (model.SinceOpen.Kind == HistorySinceOpenKind.None)
        {
            return;
        }
        var header = new TextBlock
        {
            Text = "Since you last opened",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
        };
        AutomationProperties.SetHeadingLevel(header, AutomationHeadingLevel.Level3);
        AutomationProperties.SetAutomationId(header, "HistorySinceOpenHeader");
        _thisNotePanel.Children.Add(header);
        if (model.SinceOpen.Kind == HistorySinceOpenKind.BaselineCompacted)
        {
            _thisNotePanel.Children.Add(CaptionText(
                "Earlier changes have been compacted.", "HistorySinceOpenCompacted"));
        }
        else if (model.SinceOpen.Diff is { } diff)
        {
            _thisNotePanel.Children.Add(BuildDiffList(diff));
        }
        _thisNotePanel.Children.Add(new Separator
        {
            Margin = new Thickness(0, 8, 0, 8),
        });
    }

    private void RenderVersionHeader(HistoryViewModel model)
    {
        var headerRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var title = new TextBlock
        {
            Text = model.HeaderText,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level3);
        AutomationProperties.SetAutomationId(title, "HistoryVersionHeader");
        var markers = new CheckBox
        {
            Content = "Show markers",
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsChecked = model.ShowMarkers,
        };
        AutomationProperties.SetAutomationId(markers, "HistoryShowMarkers");
        markers.Checked += (_, _) => SetShowMarkers(true);
        markers.Unchecked += (_, _) => SetShowMarkers(false);
        var compare = new Button
        {
            Content = "Compare selected versions",
            Margin = new Thickness(12, 0, 0, 0),
            Padding = new Thickness(10, 2, 10, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = model.CanCompareSelected
                ? Visibility.Visible
                : Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(compare, "HistoryCompareSelected");
        compare.Click += (_, _) => Model?.CompareSelected();
        var row = new WrapPanel();
        row.Children.Add(title);
        row.Children.Add(markers);
        row.Children.Add(compare);
        headerRow.Children.Add(row);
        _thisNotePanel.Children.Add(headerRow);
    }

    private void SetShowMarkers(bool value)
    {
        if (Model is { } model && model.ShowMarkers != value)
        {
            model.ShowMarkers = value;
        }
    }

    private Expander BuildDayGroup(
        HistoryViewModel model, HistoryDayGroup group, ref bool stagingAnchored)
    {
        var rows = new StackPanel();
        foreach (HistoryVersionRow row in group.Rows)
        {
            rows.Children.Add(BuildVersionRow(model, row));
            if (model.InlineDiff is { } inline
                && inline.AnchorPosition == row.PositionFromTail)
            {
                rows.Children.Add(BuildInlineDiff(inline));
            }
            if (model.DestinationStaging is { ForDeletedFile: false } staging
                && staging.AnchorPosition == row.PositionFromTail
                && string.Equals(
                    staging.VersionHash, row.ContentHashAfter,
                    StringComparison.Ordinal))
            {
                // Anchored by POSITION (unique — HINV-2; a hash match
                // alone renders the row under EVERY duplicate after a
                // restore, round 2), with the hash as a staleness
                // check: a reload that shifted positions falls back to
                // the orphan slot rather than a wrong row.
                stagingAnchored = true;
                rows.Children.Add(BuildVersionDestinationRow(model, staging));
            }
        }
        var expander = new Expander
        {
            Header = $"{group.Title} · {group.Rows.Count}",
            IsExpanded = !group.IsCollapsed,
            Content = rows,
            Margin = new Thickness(0, 2, 0, 2),
        };
        AutomationProperties.SetAutomationId(
            expander, $"HistoryDay{group.Id}");
        AutomationProperties.SetName(expander, group.AccessibleName);
        // The name carries the expanded/collapsed state (H4); WPF
        // never re-reads it on its own, so each toggle re-sets it or
        // the name contradicts the pattern state (red team round 1).
        // The re-set rides the expander's OWN events — a subscription
        // on the persistent group would accumulate one handler (and
        // root one dead visual subtree) per re-render (round 2).
        expander.Expanded += (_, _) =>
        {
            group.IsCollapsed = false;
            AutomationProperties.SetName(expander, group.AccessibleName);
        };
        expander.Collapsed += (_, _) =>
        {
            group.IsCollapsed = true;
            AutomationProperties.SetName(expander, group.AccessibleName);
        };
        return expander;
    }

    private FrameworkElement BuildVersionRow(
        HistoryViewModel model, HistoryVersionRow row)
    {
        var panel = new StackPanel { Margin = new Thickness(8, 4, 0, 4) };
        var date = new AutomationPresentationTextBlock
        {
            Text = row.AbsoluteDate,
            FontWeight = FontWeights.SemiBold,
        };
        panel.Children.Add(date);
        panel.Children.Add(PresentationCaption(row.RelativeDate));
        panel.Children.Add(PresentationCaption(row.AudioFragment));
        if (row.Annotations.Count > 0)
        {
            var chips = new AutomationPresentationTextBlock
            {
                Text = string.Join("  ·  ", row.Annotations),
                TextWrapping = TextWrapping.Wrap,
            };
            chips.SetResourceReference(StyleProperty, TypeRamp.Caption.StyleKey);
            chips.SetResourceReference(
                TextBlock.ForegroundProperty, "Slate.SecondaryTextBrush");
            panel.Children.Add(chips);
        }
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 2, 0, 0),
        };
        var select = new CheckBox
        {
            Content = "Select for comparison",
            IsChecked = row.SelectedForCompare,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(
            select, $"Select for comparison, {row.AbsoluteDate}");
        AutomationProperties.SetAutomationId(
            select, $"HistoryRowSelect{row.PositionFromTail}");
        select.Checked += (_, _) => ToggleCompare(row);
        select.Unchecked += (_, _) => ToggleCompare(row);
        var compare = RowButton(
            "Compare", $"Compare, {row.AbsoluteDate}",
            $"HistoryRowCompare{row.PositionFromTail}");
        compare.Click += (_, _) => Model?.CompareAgainstCurrent(row);
        var restore = RowButton(
            "Restore…", $"Restore, {row.AbsoluteDate}",
            $"HistoryRowRestore{row.PositionFromTail}");
        restore.Click += (_, _) => Model?.RestoreFromSurface?.Invoke(row);
        restore.PreviewKeyDown += EnterRepeatPressesNothing;
        var restoreAs = RowButton(
            "Restore As…", $"Restore as, {row.AbsoluteDate}",
            $"HistoryRowRestoreAs{row.PositionFromTail}");
        AutomationProperties.SetHelpText(
            restoreAs, "Save this version as a new file.");
        restoreAs.Click += (_, _) =>
        {
            if (Model is { Path: { } notePath } open)
            {
                OpenWithStagingFocus(() => open.OpenRestoreAsStaging(
                    row, WorkspaceViewModel.SuggestedRestoreCopyPath(notePath)));
            }
        };
        actions.Children.Add(select);
        actions.Children.Add(compare);
        actions.Children.Add(restore);
        actions.Children.Add(restoreAs);
        panel.Children.Add(actions);
        var border = new AutomationNamedRowBorder
        {
            Child = panel,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Focusable = true,
        };
        border.SetResourceReference(
            Border.BorderBrushProperty, "Slate.BorderBrush");
        AutomationProperties.SetAutomationId(
            border, $"HistoryRow{row.PositionFromTail}");
        AutomationProperties.SetName(border, row.AccessibleName);
        return border;
    }

    private void ToggleCompare(HistoryVersionRow row)
    {
        Model?.ToggleCompareSelection(row.PositionFromTail);
        // The max-two model may have dropped ANOTHER row's selection
        // (H6) — rebuild so every checkbox reflects the VM.
        RenderAll();
    }

    /// <summary>#2233: whether two stagings are the same destination row: the same flow, note,
    /// anchor and version. The draft and the refusal may differ.</summary>
    private static bool IsTheSameRow(HistoryDestinationStaging now, HistoryDestinationStaging pressed) =>
        now.ForDeletedFile == pressed.ForDeletedFile
        && string.Equals(now.NotePath, pressed.NotePath, StringComparison.Ordinal)
        && now.AnchorPosition == pressed.AnchorPosition
        && string.Equals(now.VersionHash, pressed.VersionHash, StringComparison.Ordinal);

    /// <summary>#2233: no render's focus step is queued, and the keys have left the destination
    /// box for another element in this surface, by the rule every sheet's held-back act keeps
    /// (HeldKey.KeysLeftTheControl). A render rebuilds the box, so the box is known by its
    /// automation id, not as the element the press was made in. Keys with a render's step still
    /// queued are a republish's: its step hands them to the rebuilt box.</summary>
    private bool KeysLeftTheBoxInTheSurface() =>
        !_focusStepQueued && HeldKey.KeysLeftTheControl(this, IsTheDestinationBox);

    /// <summary>The destination box, rebuilt or not.</summary>
    private static bool IsTheDestinationBox(DependencyObject element) =>
        element is TextBox
        && AutomationProperties.GetAutomationId(element) is "HistoryRestoreAsRow" or "HistoryRecoverAsRow";

    /// <summary>#2233: one physical press, one step, for a version's Restore…, whose box takes
    /// the keys and whose default button, Cancel, gives them back to it, and for a deleted
    /// file's Restore, whose failed recover opens an alert whose OK gives them back. A held
    /// Enter's repeats answered the box and pressed the button again, opening the box once a
    /// repeat. A repeat is the keyboard's (<see cref="HeldKey"/>), as the shell's own fence
    /// reads it.</summary>
    private static void EnterRepeatPressesNothing(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && HeldKey.IsRepeating(e))
        {
            e.Handled = true;
        }
    }

    private static Button RowButton(
        string content, string accessibleName, string automationId)
    {
        var button = new Button
        {
            Content = content,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(8, 1, 8, 1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, accessibleName);
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private FrameworkElement BuildVersionDestinationRow(
        HistoryViewModel model, HistoryDestinationStaging staging) =>
        BuildDestinationRow(
            staging,
            automationId: "HistoryRestoreAsRow",
            commit: (destination, done) =>
                model.RestoreAsFromSurface?.Invoke(
                    staging.VersionHash, staging.FormattedDate, destination, done),
            closeAndRefocus: () =>
            {
                // The close's own re-render must not bounce focus off
                // the segment radio before the anchor focus lands
                // (round 2): suppress that one fallback.
                _suppressSegmentFallbackOnce = true;
                model.CloseDestinationStaging();
                FocusVersionRowByPosition(staging.AnchorPosition);
            });

    /// <summary>The inline destination row (divergence HD-2): notice,
    /// seeded suggestion, Enter commits, Escape cancels back to the
    /// anchor row. All state rides the VM's staging record — a
    /// republish re-renders draft and refusal instead of orphaning
    /// the elements a completion closed over (red team round 1).</summary>
    private FrameworkElement BuildDestinationRow(
        HistoryDestinationStaging staging,
        string automationId,
        Action<string, Action<bool, string?>> commit,
        Action closeAndRefocus)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 2, 0, 4) };
        // The row's explanation (H10 pins the deleted-collision
        // sentence; the version flow carries the mac prompt copy).
        var notice = new TextBlock
        {
            Text = staging.Notice,
            TextWrapping = TextWrapping.Wrap,
            Focusable = true,
        };
        AutomationProperties.SetAutomationId(notice, automationId + "Notice");
        panel.Children.Add(notice);
        var entry = new DockPanel();
        var label = new AutomationPresentationTextBlock
        {
            Text = "Destination path:",
            VerticalAlignment = VerticalAlignment.Center,
        };
        var box = new TextBox
        {
            Text = staging.Draft,
            Margin = new Thickness(6, 0, 0, 0),
            MinWidth = 180,
        };
        AutomationProperties.SetAutomationId(box, automationId);
        AutomationProperties.SetName(box, "Destination path");
        box.TextChanged += (_, _) => Model?.UpdateDestinationDraft(box.Text);
        var refusal = new TextBlock
        {
            Text = staging.Refusal ?? string.Empty,
            TextWrapping = TextWrapping.Wrap,
            Visibility = staging.Refusal is null
                ? Visibility.Collapsed
                : Visibility.Visible,
            Focusable = true,
        };
        refusal.SetResourceReference(
            TextBlock.ForegroundProperty, "Slate.WarningBrush");
        AutomationProperties.SetAutomationId(refusal, automationId + "Refusal");
        if (staging.Refusal is { } message)
        {
            AutomationProperties.SetName(refusal, message);
        }
        box.PreviewKeyDown += (_, keyArgs) =>
        {
            if (keyArgs.Key == Key.Escape)
            {
                keyArgs.Handled = true;
                closeAndRefocus();
                return;
            }
            if (keyArgs.Key != Key.Enter)
            {
                return;
            }
            // #2233: an Enter held down is one press. The press on Restore
            // As… or Restore opens this row with the keys in the box, and
            // its repeats commit nothing, so the suggested path is not
            // written before the reader has heard it. One in doubt commits
            // once it proves to be a press, and only the path it was
            // pressed on, while the same row is staged and the keys have
            // not left the box for another element in the surface. The
            // surface holds it, not the box, and it reads the staging, not
            // the box: a republish in the wait rebuilds the box, and the
            // press still commits.
            string pressed = box.Text;
            HeldKey.Press(keyArgs, this, () => CommitWhileUnchanged(pressed));
        };

        void CommitWhileUnchanged(string pressed)
        {
            if (Model?.DestinationStaging is not { } now
                || !IsTheSameRow(now, staging)
                || !string.Equals(now.Draft, pressed, StringComparison.Ordinal)
                || KeysLeftTheBoxInTheSurface())
            {
                return;
            }
            commit(pressed, (ok, refusalMessage) =>
            {
                if (ok)
                {
                    // Success navigates (H9: Restore As opens the new
                    // file) — close without fighting that focus.
                    Model?.CloseDestinationStaging();
                    return;
                }
                if (refusalMessage is not null)
                {
                    // Staged, re-rendered, and focused by
                    // TryFocusFreshRefusal — never written onto
                    // detached elements.
                    Model?.SetDestinationRefusal(refusalMessage);
                }
            });
        }

        entry.Children.Add(label);
        entry.Children.Add(box);
        panel.Children.Add(entry);
        panel.Children.Add(refusal);
        // The box takes the keys when its row first opens, in the render's
        // own focus step (TryLandStagingFocus), not on Loaded:
        // Loaded runs before that step's Input-priority restore, which put
        // the keys back on the rebuilt button (1955/7062231830.1).
        return panel;
    }

    /// <summary>The mac DiffOperationList twin (contract H5): the
    /// core AudioSummary header, then ONE single accessible element
    /// per operation — never a side-by-side dump.</summary>
    private static FrameworkElement BuildDiffList(StructuredDiff diff)
    {
        var panel = new StackPanel { Margin = new Thickness(8, 2, 0, 4) };
        AutomationProperties.SetAutomationId(panel, "HistoryDiffList");
        var summary = new TextBlock
        {
            Text = diff.AudioSummary,
            TextWrapping = TextWrapping.Wrap,
            Focusable = true,
            FontWeight = FontWeights.SemiBold,
        };
        AutomationProperties.SetAutomationId(summary, "HistoryDiffSummary");
        panel.Children.Add(summary);
        if (diff.Operations.Length == 0)
        {
            var none = new TextBlock { Text = "No differences.", Focusable = true };
            panel.Children.Add(none);
            return panel;
        }
        int index = 0;
        foreach (DiffOperation operation in diff.Operations)
        {
            string accessible = operation.Detail is { Length: > 0 } detail
                ? $"{operation.SemanticDescription}. {detail}"
                : operation.SemanticDescription;
            var row = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
            var description = new AutomationPresentationTextBlock
            {
                Text = operation.SemanticDescription,
                TextWrapping = TextWrapping.Wrap,
            };
            row.Children.Add(description);
            if (operation.Detail is { Length: > 0 } detailText)
            {
                AutomationPresentationTextBlock detailBlock =
                    PresentationCaption(detailText);
                detailBlock.MaxHeight = 40;
                row.Children.Add(detailBlock);
            }
            // ONE accessible element per operation (H5): the peered
            // named host is the single stop; the child text is
            // presentation-only, so nothing dumps fragments.
            var host = new AutomationNamedRowBorder
            {
                Child = row,
                Focusable = true,
            };
            AutomationProperties.SetName(host, accessible);
            AutomationProperties.SetAutomationId(host, $"HistoryDiffOp{index}");
            index++;
            panel.Children.Add(host);
        }
        return panel;
    }

    private FrameworkElement BuildInlineDiff(HistoryInlineDiff inline)
    {
        if (inline.Error is { } error)
        {
            return CaptionText(error, "HistoryDiffError");
        }
        if (inline.Diff is { } diff)
        {
            return BuildDiffList(diff);
        }
        return CaptionText("No differences.", "HistoryDiffEmpty");
    }

    private void RenderDeleted()
    {
        _deletedPanel.Children.Clear();
        if (Model is not { } model)
        {
            return;
        }
        if (model.DeletedError is { } error)
        {
            _deletedPanel.Children.Add(CaptionText(error, "HistoryDeletedError"));
        }
        else if (model.IsDeletedLoading && model.DeletedRows.Count == 0)
        {
            _deletedPanel.Children.Add(EmptyText(
                "Loading history…", "HistoryDeletedLoading",
                accessibleName: "Loading history."));
        }
        else if (model.ShowDeletedEmptyState)
        {
            _deletedPanel.Children.Add(EmptyText(
                "No recently deleted files.", "HistoryDeletedEmpty"));
        }
        else
        {
            bool stagingAnchored = false;
            foreach (HistoryDeletedRow row in model.DeletedRows)
            {
                _deletedPanel.Children.Add(BuildDeletedRow(model, row));
                if (model.DestinationStaging is { ForDeletedFile: true } staging
                    && string.Equals(
                        staging.NotePath, row.Path, StringComparison.Ordinal))
                {
                    stagingAnchored = true;
                    _deletedPanel.Children.Add(
                        BuildDeletedDestinationRow(model, staging));
                }
            }
            if (!stagingAnchored
                && model.DestinationStaging is { ForDeletedFile: true } orphan)
            {
                _deletedPanel.Children.Add(
                    BuildDeletedDestinationRow(model, orphan));
            }
        }
        // The standing footer (always, below a divider — mac shape).
        _deletedPanel.Children.Add(new Separator
        {
            Margin = new Thickness(0, 8, 0, 4),
        });
        var footer = CaptionBlock(
            "Files deleted before Slate saved them go to the system Trash.");
        AutomationProperties.SetAutomationId(footer, "HistoryDeletedFooter");
        _deletedPanel.Children.Add(footer);
    }

    private FrameworkElement BuildDeletedDestinationRow(
        HistoryViewModel model, HistoryDestinationStaging staging) =>
        BuildDestinationRow(
            staging,
            automationId: "HistoryRecoverAsRow",
            commit: (destination, done) =>
                model.RecoverAsFromSurface?.Invoke(
                    staging.NotePath, destination, done),
            closeAndRefocus: () =>
            {
                _suppressSegmentFallbackOnce = true;
                model.CloseDestinationStaging();
                FocusDeletedRowByPath(staging.NotePath);
            });

    private FrameworkElement BuildDeletedRow(
        HistoryViewModel model, HistoryDeletedRow row)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        panel.Children.Add(new AutomationPresentationTextBlock
        {
            Text = row.Path,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(PresentationCaption(row.DeletedText));
        if (row.SizeText is { } size)
        {
            panel.Children.Add(PresentationCaption(size));
        }
        if (row.Recoverable)
        {
            var restore = new Button
            {
                // The DIRECT primary flow — no follow-up prompt, so no
                // ellipsis (the mac label). #2050: a TextBlock, not a
                // string. With a string content the button's peer reads an
                // underscore in the name below as an access-key marker and
                // drops it: a deleted my_notes/old_file.md was named
                // "Restore, mynotes/old_file.md".
                Content = new TextBlock { Text = "Restore" },
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 2, 0, 0),
                Padding = new Thickness(8, 1, 8, 1),
            };
            TakesItsPresentersColour((TextBlock)restore.Content);
            AutomationProperties.SetName(restore, $"Restore, {row.Path}");
            AutomationProperties.SetHelpText(restore, "Restore this deleted file.");
            restore.Click += (_, _) =>
                model.RecoverFromSurface?.Invoke(row, (ok, collision) =>
                {
                    if (collision)
                    {
                        // DestinationExists routes into the inline
                        // Restore As… row with the pinned sentence
                        // (H10) — staged by source path.
                        OpenWithStagingFocus(() => Model?.OpenRecoverAsStaging(
                            row,
                            WorkspaceViewModel.SuggestedRestoreCopyPath(row.Path)));
                    }
                });
            // #2233: a failed recover opens an alert whose OK gives the keys
            // back here, so a held Enter's repeats ran the recover again.
            restore.PreviewKeyDown += EnterRepeatPressesNothing;
            panel.Children.Add(restore);
        }
        var border = new AutomationNamedRowBorder
        {
            Child = panel,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Focusable = true,
        };
        border.SetResourceReference(
            Border.BorderBrushProperty, "Slate.BorderBrush");
        AutomationProperties.SetName(border, row.AccessibleName);
        return border;
    }

    // --- Focus management (red team round 1) ---

    private void OnFocusHeadRequested()
    {
        // The reload a restore triggers is ASYNCHRONOUS in production:
        // consuming the request immediately would focus the STALE head
        // row and the publish's rebuild would then destroy it (WCAG
        // 2.4.3). Park the request; the render that follows the
        // publish consumes it against the fresh rows.
        _pendingFocusHead = true;
        _ = Dispatcher.InvokeAsync(
            () => _ = TryConsumePendingFocusHead(),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private bool TryConsumePendingFocusHead()
    {
        if (!_pendingFocusHead || Model is not { } model)
        {
            return false;
        }
        if (model.Path is null)
        {
            _pendingFocusHead = false;
            return false;
        }
        if (model.IsLoading)
        {
            // Keep the request parked; the publish render consumes it.
            return false;
        }
        _pendingFocusHead = false;
        Expander? first = _thisNotePanel.Children.OfType<Expander>().FirstOrDefault();
        if (first is null)
        {
            return false;
        }
        // The head group may be collapsed (collapse persists across
        // reloads by stable id) — the NEW head row lives inside it, so
        // expand before focusing (H7).
        if (!first.IsExpanded)
        {
            first.IsExpanded = true;
        }
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                if (first.Content is StackPanel rows
                    && rows.Children.OfType<AutomationNamedRowBorder>()
                        .FirstOrDefault() is { } head)
                {
                    _ = head.Focus();
                }
            },
            System.Windows.Threading.DispatcherPriority.Input);
        return true;
    }

    private void AfterRender((string Id, string Name)? focusKey)
    {
        int generation = _renderGeneration;
        _queuedFocusKey = focusKey;
        _focusStepQueued = true;
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                // Only the newest render's step acts (plan 47 CB-46 red team
                // F5): an older step holds an older focus key, and one that
                // ran first spent the box's request before the render that
                // built the box restored its own key over it.
                if (generation != _renderGeneration)
                {
                    return;
                }
                _focusStepQueued = false;
                // The newest step spends the box's request, whichever path
                // it takes below (F1).
                bool landStaging = _stagingFocusAfter is { } after && after < generation;
                _stagingFocusAfter = null;
                if (TryConsumePendingFocusHead())
                {
                    return;
                }
                if (TryFocusFreshRefusal())
                {
                    return;
                }
                if (landStaging)
                {
                    // F3: a row that opens when a recover answers, later,
                    // finds the reader may have moved on. Keys that left the
                    // surface stay where they are.
                    if (KeysLeftTheSurface())
                    {
                        return;
                    }
                    if (TryLandStagingFocus())
                    {
                        return;
                    }
                }
                RestoreFocusKey(focusKey);
            },
            System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>The keys are on a live element outside this surface. Keys
    /// on nothing, on the window or on an element a render detached are
    /// still the surface's: the render took their element away.</summary>
    private bool KeysLeftTheSurface() =>
        !IsKeyboardFocusWithin
        && Keyboard.FocusedElement is DependencyObject focused
        && focused is not Window
        && !KeysOnADetachedElement();

    private static bool KeysOnADetachedElement() =>
        Keyboard.FocusedElement is System.Windows.Media.Visual visual
        && PresentationSource.FromVisual(visual) is null;

    /// <summary>Opens a destination row whose box takes the keys in the
    /// render that builds it (1955/7062231830.1). The request is bound to
    /// that render: an open that renders nothing, such as Restore on a
    /// deleted file whose equal row is already open, drops it at once, so
    /// no later republish lands the keys in the box (plan 47 CB-46 red team
    /// F1).</summary>
    private void OpenWithStagingFocus(Action open)
    {
        int before = _renderGeneration;
        int? earlier = _stagingFocusAfter;
        _stagingFocusAfter = before;
        open();
        if (_renderGeneration == before)
        {
            // Nothing rendered, so nothing opened: a request an earlier
            // open made, whose render's step has not run, stands.
            _stagingFocusAfter = earlier;
        }
    }

    /// <summary>The destination row's "Destination path" box takes the keys,
    /// its text selected. False when the box is gone or refuses the keys,
    /// and the render's focus restore runs as before.</summary>
    private bool TryLandStagingFocus()
    {
        if (FindDescendant(
                this,
                candidate => candidate is TextBox
                    && AutomationProperties.GetAutomationId(candidate)
                        is "HistoryRestoreAsRow" or "HistoryRecoverAsRow") is not TextBox box
            || !SelectorFocus.LandOnStop(box))
        {
            return false;
        }
        box.SelectAll();
        return true;
    }

    /// <summary>A freshly staged refusal must be PERCEIVABLE, not just
    /// painted: focus the named refusal block once per press (there is no
    /// live region on this surface by design). A second press refused with
    /// the same sentence is a new press (plan 47 CB-46, 46-51b), so the keys
    /// land on it again; a republish of the same press does not move
    /// them.</summary>
    private bool TryFocusFreshRefusal()
    {
        if (Model?.DestinationStaging is not { Refusal: { } refusal } staging)
        {
            _renderedRefusal = null;
            return false;
        }
        (string Message, int Press) pressed = (refusal, staging.RefusalPress);
        if (_renderedRefusal is { } rendered && rendered == pressed)
        {
            return false;
        }
        _renderedRefusal = pressed;
        FrameworkElement? element = FindDescendant(
            this,
            candidate => AutomationProperties.GetAutomationId(candidate)
                is "HistoryRestoreAsRowRefusal" or "HistoryRecoverAsRowRefusal");
        // R-5 (#1247; codex round 4): through the one landing for
        // element-typed targets; a block that refuses the keys leaves the
        // restore to the caller's own fallback.
        return element is not null && SelectorFocus.LandOnStop(element);
    }

    /// <summary>Where was keyboard focus before the rebuild? Keyed by
    /// automation id (nearest self-or-ancestor) plus accessible name,
    /// so the equivalent fresh element can take it back.</summary>
    private (string Id, string Name)? CaptureFocusKey()
    {
        if (Keyboard.FocusedElement is not FrameworkElement focused
            || !IsAncestorOf(focused))
        {
            return null;
        }
        string name = AutomationProperties.GetName(focused) ?? string.Empty;
        DependencyObject? cursor = focused;
        while (cursor is not null && !ReferenceEquals(cursor, this))
        {
            if (cursor is FrameworkElement element
                && AutomationProperties.GetAutomationId(element)
                    is { Length: > 0 } id)
            {
                return (id, name);
            }
            cursor = System.Windows.Media.VisualTreeHelper.GetParent(cursor);
        }
        return (string.Empty, name);
    }

    private void RestoreFocusKey((string Id, string Name)? focusKey)
    {
        if (focusKey is not { } key)
        {
            return;
        }
        FrameworkElement? target = null;
        if (key.Id.Length > 0)
        {
            target = FindDescendant(
                this,
                candidate => string.Equals(
                    AutomationProperties.GetAutomationId(candidate),
                    key.Id,
                    StringComparison.Ordinal));
        }
        if (target is null && key.Name.Length > 0)
        {
            target = FindDescendant(
                this,
                candidate => candidate.Focusable
                    && string.Equals(
                        AutomationProperties.GetName(candidate),
                        key.Name,
                        StringComparison.Ordinal));
        }
        if (target is not null)
        {
            _suppressSegmentFallbackOnce = false;
            FocusElementOrFirstChild(target);
            return;
        }
        if (_suppressSegmentFallbackOnce)
        {
            // A closeAndRefocus path owns the next focus move (its
            // anchor focus is already queued behind this callback) —
            // bouncing through the segment radio first would announce
            // a spurious hop (round 2).
            _suppressSegmentFallbackOnce = false;
            return;
        }
        // The focused element's identity vanished with the rebuild
        // (e.g. a recovered deleted row): recover to the segment
        // radio rather than letting focus fall out of the panel.
        _ = (_deletedSegmentActive ? _segmentDeleted : _segmentThisNote).Focus();
    }

    private static void FocusElementOrFirstChild(FrameworkElement element)
    {
        if (element.Focusable && SelectorFocus.LandOnStop(element))
        {
            return;
        }
        _ = element.MoveFocus(
            new TraversalRequest(FocusNavigationDirection.First));
    }

    private void FocusVersionRowByPosition(uint anchorPosition)
    {
        // The anchor row by its POSITION identity (HINV-2 — a hash
        // lookup lands on the newest duplicate after a restore,
        // round 2).
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                FrameworkElement? target = FindDescendant(
                    this,
                    candidate => string.Equals(
                        AutomationProperties.GetAutomationId(candidate),
                        $"HistoryRow{anchorPosition}",
                        StringComparison.Ordinal));
                if (target is null || !SelectorFocus.LandOnStop(target))
                {
                    _ = _segmentThisNote.Focus();
                }
            },
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private void FocusDeletedRowByPath(string path)
    {
        string? accessibleName = Model?.DeletedRows
            .FirstOrDefault(row => string.Equals(
                row.Path, path, StringComparison.Ordinal))
            ?.AccessibleName;
        _ = Dispatcher.InvokeAsync(
            () =>
            {
                FrameworkElement? target = accessibleName is { } name
                    ? FindDescendant(
                        this,
                        candidate => candidate.Focusable
                            && string.Equals(
                                AutomationProperties.GetName(candidate),
                                name,
                                StringComparison.Ordinal))
                    : null;
                if (target is null || !SelectorFocus.LandOnStop(target))
                {
                    _ = _segmentDeleted.Focus();
                }
            },
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private static FrameworkElement? FindDescendant(
        DependencyObject root, Func<FrameworkElement, bool> match)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dependency)
            {
                continue;
            }
            if (dependency is FrameworkElement element && match(element))
            {
                return element;
            }
            if (FindDescendant(dependency, match) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    /// <summary>#2050, after plan 47 CB-22b: a TextBlock set as a button's
    /// Content is its logical child and would inherit the button's
    /// Foreground, but the template puts its state colours (pointer over,
    /// pressed, disabled; High Contrast's Highlight and GrayText) on the
    /// ContentPresenter that draws it. So the text takes the presenter's
    /// colour, as a string's generated TextBlock does.</summary>
    private static void TakesItsPresentersColour(TextBlock text) =>
        text.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding
        {
            Path = new PropertyPath(System.Windows.Documents.TextElement.ForegroundProperty),
            RelativeSource = new System.Windows.Data.RelativeSource(
                System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(ContentPresenter), 1),
        });

    private static AutomationPresentationTextBlock PresentationCaption(string text)
    {
        var block = new AutomationPresentationTextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
        };
        block.SetResourceReference(StyleProperty, TypeRamp.Caption.StyleKey);
        block.SetResourceReference(
            TextBlock.ForegroundProperty, "Slate.SecondaryTextBrush");
        return block;
    }

    private static TextBlock CaptionBlock(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
        };
        block.SetResourceReference(StyleProperty, TypeRamp.Caption.StyleKey);
        block.SetResourceReference(
            TextBlock.ForegroundProperty, "Slate.SecondaryTextBrush");
        return block;
    }

    private static TextBlock CaptionText(string text, string automationId)
    {
        TextBlock block = CaptionBlock(text);
        block.Focusable = true;
        AutomationProperties.SetAutomationId(block, automationId);
        return block;
    }

    private static TextBlock EmptyText(
        string text, string automationId, string? accessibleName = null)
    {
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0),
        };
        block.SetResourceReference(
            TextBlock.ForegroundProperty, "Slate.SecondaryTextBrush");
        AutomationProperties.SetAutomationId(block, automationId);
        if (accessibleName is not null)
        {
            AutomationProperties.SetName(block, accessibleName);
        }
        return block;
    }
}
