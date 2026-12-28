// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SlateWindows.Commands;
using SlateWindows.Grids;
using uniffi.slate_uniffi;

namespace SlateWindows.Bases;

/// <summary>The per-tab renderer choice (the mac BaseRendererMode
/// twin): a TRANSIENT override wins, else the view's own type. Never
/// persisted anywhere (contract C4).</summary>
internal enum BaseRendererOverride
{
    Table,
    List,
}

/// <summary>
/// W4-6 (#738): the `.base` tab body — the mac BaseContainerView twin.
/// Header (name, view picker, count, quick filter, Refresh/Retry),
/// informational banners (contract C4), and the content pair: the
/// table on the one grid substrate (contract C2) or the row-navigation
/// list — exactly one of the two is ever in the UIA tree. The quick
/// filter is transient four ways (contract C5); Ctrl+F reaches it
/// through the substrate's grid-scoped FilterRequested hook.
/// </summary>
internal sealed class BaseSurfaceView : UserControl
{
    public static readonly DependencyProperty ModelProperty =
        DependencyProperty.Register(
            nameof(Model),
            typeof(BaseDocumentViewModel),
            typeof(BaseSurfaceView),
            new PropertyMetadata(null, OnModelChanged));

    private const double QuickFilterWidth = 160;

    /// <summary>The filter, Refresh and the gap between them.</summary>
    private const double HeaderSharesALineFrom = 245;

    private readonly TextBlock _title;
    private readonly ComboBox _viewPicker;

    /// <summary>The views the picker's occurrences were built from: a
    /// re-render with the same list keeps them (and the picker's state).</summary>
    private IReadOnlyList<BaseViewSummary>? _pickedViews;
    private readonly TextBlock _countReadout;
    private readonly TextBox _quickFilter;
    private readonly Button _refresh;
    private readonly StackPanel _banners;
    private readonly TextBlock _stateBanner;
    private readonly LayoutItemsControl _warningBanners;
    private readonly TextBlock _emptyState;

    /// <summary>WB-14 (#1397; mac's BaseLoadFailedView): the failed state's
    /// content — a heading, core's message, the repair sentence or why
    /// editing is unavailable, and Edit; the last two only where this
    /// surface offers repair.</summary>
    private readonly BaseLoadFailedGroup _failedGroup;
    private readonly TextBlock _failedMessage;
    private readonly TextBlock _failedRepair;
    private readonly Button _failedEdit;
    private readonly ReasonedCommand _editDefinitionCommand;
    private readonly AccessibleDataGrid _grid;
    private readonly ListBox _list;
    private readonly DispatcherTimer _filterDebounce;
    private BaseRendererOverride? _rendererOverride;
    private bool _synchronizingPicker;

    public BaseSurfaceView()
    {
        AutomationProperties.SetAutomationId(this, "BaseSurface");

        _title = new TextBlock
        {
            Margin = new Thickness(0, 0, 12, 4),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        _title.SetResourceReference(StyleProperty, TypeRamp.Subtitle.StyleKey);
        AutomationProperties.SetHeadingLevel(
            _title, AutomationHeadingLevel.Level2);

        _viewPicker = new ComboBox
        {
            Margin = new Thickness(0, 0, 12, 4),
            MinWidth = 120,
            VerticalAlignment = VerticalAlignment.Center,
            DisplayMemberPath = nameof(ItemOccurrence<BaseViewSummary>.Name),
            // W7-7 PR 3 (#1246, R-4): DisplayMemberPath templates the text
            // only; NVDA reads a combo's value from the selected item's
            // name, which was the BaseViewSummary record's dump.
            ItemContainerStyle = ViewPickerItemStyle(),
        };
        AutomationProperties.SetAutomationId(_viewPicker, "BaseViewPicker");
        // R-4 (#1246; the spec review, round 21): a base may name two
        // views alike (core warns DuplicateViewName).
        SiblingNames.SetNamePath(_viewPicker, nameof(ItemOccurrence<BaseViewSummary>.Name));
        SiblingNames.SetNoun(_viewPicker, "view");
        AutomationProperties.SetName(_viewPicker, "Base view");
        AutomationProperties.SetHelpText(
            _viewPicker, "Switch the active view in this base.");
        _viewPicker.SelectionChanged += OnViewPicked;

        _countReadout = new TextBlock
        {
            Margin = new Thickness(0, 0, 12, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _countReadout.SetResourceReference(
            TextBlock.ForegroundProperty, "Slate.SecondaryTextBrush");
        AutomationProperties.SetAutomationId(_countReadout, "BaseCountReadout");

        _quickFilter = new TextBox
        {
            Margin = new Thickness(0, 0, 0, 4),
            MinWidth = QuickFilterWidth,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 2, 6, 2),
        };
        AutomationProperties.SetAutomationId(_quickFilter, "BaseQuickFilter");
        FieldPrompt.SetIsEnabled(_quickFilter, true);
        SearchGlyph.SetIsEnabled(_quickFilter, true);
        // The transiency is IN the accessible name (mac verbatim,
        // contract C5).
        AutomationProperties.SetName(
            _quickFilter, "Quick filter — temporary, does not change the base");
        AutomationProperties.SetHelpText(
            _quickFilter, "Temporarily filter the visible Base results.");
        _quickFilter.TextChanged += OnQuickFilterTextChanged;
        _quickFilter.PreviewKeyDown += OnQuickFilterKeyDown;

        _filterDebounce = new DispatcherTimer
        {
            // The mac cadence: 150 ms between last keystroke and the
            // core re-execute.
            Interval = TimeSpan.FromMilliseconds(150),
        };
        _filterDebounce.Tick += (_, _) =>
        {
            _filterDebounce.Stop();
            Model?.ApplyQuickFilter();
        };

        _refresh = new Button
        {
            Content = "Refresh",
            Margin = new Thickness(12, 0, 0, 0),
            Padding = new Thickness(10, 2, 10, 2),
        };
        AutomationProperties.SetAutomationId(_refresh, "BaseRefresh");
        AutomationProperties.SetHelpText(
            _refresh, "Reload the base and re-run its current view.");
        _refresh.Click += (_, _) => RefreshFromHeader();

        var header = new DockPanel { Margin = new Thickness(12, 8, 12, 4) };
        DockPanel.SetDock(_refresh, Dock.Right);
        header.Children.Add(_refresh);
        // #1795: wraps, so a narrow pane moves the filter to a line of its own instead
        // of cutting it off at Refresh.
        var titleRow = new WrapPanel();
        titleRow.Children.Add(_title);
        titleRow.Children.Add(_viewPicker);
        titleRow.Children.Add(_countReadout);
        titleRow.Children.Add(_quickFilter);
        header.Children.Add(titleRow);
        header.SizeChanged += (_, args) => FitHeader(args.NewSize.Width);

        _stateBanner = BannerText();
        AutomationProperties.SetAutomationId(_stateBanner, "BaseStateBanner");
        // W7-7 PR 3 (#1246, R-4; codex PR 3 round 1): each warning's
        // focusable text is the stop, so its container is layout — a plain
        // ItemsControl published a DataItem wrapper per warning.
        _warningBanners = new LayoutItemsControl
        {
            Focusable = false,
            ItemTemplate = WarningTemplate(),
            ItemContainerStyle = SiblingNames.ContainerStyle(typeof(ContentPresenter)),
        };
        AutomationProperties.SetAutomationId(_warningBanners, "BaseWarningBanners");
        // Two warnings may read alike: each text takes its container's
        // composed name (R-4; the spec review, round 21).
        SiblingNames.SetNamePath(_warningBanners, nameof(SiblingText.Text));
        SiblingNames.SetNoun(_warningBanners, "warning");
        _banners = new StackPanel { Margin = new Thickness(12, 0, 12, 4) };
        _banners.Children.Add(_stateBanner);
        _banners.Children.Add(_warningBanners);

        _emptyState = new TextBlock
        {
            Margin = new Thickness(32),
            HorizontalAlignment = HorizontalAlignment.Center,
            Text = BasePhrase.EmptyResults,
            Visibility = Visibility.Collapsed,
        };
        _emptyState.SetResourceReference(
            TextBlock.ForegroundProperty, "Slate.SecondaryTextBrush");
        AutomationProperties.SetAutomationId(_emptyState, "BaseEmptyState");

        var failedHeading = new TextBlock
        {
            Text = BasePhrase.LoadFailedHeading,
            TextWrapping = TextWrapping.Wrap,
        };
        failedHeading.SetResourceReference(StyleProperty, TypeRamp.BodyStrong.StyleKey);
        AutomationProperties.SetHeadingLevel(failedHeading, AutomationHeadingLevel.Level2);
        _failedMessage = new TextBlock
        {
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        _failedRepair = new TextBlock
        {
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        _failedRepair.SetResourceReference(
            TextBlock.ForegroundProperty, "Slate.SecondaryTextBrush");
        _editDefinitionCommand = new ReasonedCommand(
            EditDefinitionFromThisSurface, EditDefinitionUnavailableReason);
        _failedEdit = new Button
        {
            Content = "Edit",
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(14, 3, 14, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Command = _editDefinitionCommand,
        };
        AutomationProperties.SetAutomationId(_failedEdit, "BaseLoadFailedEdit");
        AutomationProperties.SetHelpText(_failedEdit, BasePhrase.RepairEditHelp);
        _failedGroup = new BaseLoadFailedGroup
        {
            Margin = new Thickness(32),
            MaxWidth = 560,
            HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(_failedGroup, "BaseLoadFailedGroup");
        AutomationProperties.SetName(_failedGroup, BasePhrase.LoadFailedHeading);
        _failedGroup.Children.Add(failedHeading);
        _failedGroup.Children.Add(_failedMessage);
        _failedGroup.Children.Add(_failedRepair);
        _failedGroup.Children.Add(_failedEdit);

        _grid = new AccessibleDataGrid
        {
            GridAutomationId = "BaseTabGrid",
            ExternalSortHandler = OnExternalSort,
        };
        _grid.FilterRequested += FocusQuickFilter;
        _grid.EditSessionEnded += OnGridEditSessionEnded;
        _grid.NativeEndingCommits = TheKeysLeftForAnotherTab;
        // Plan 47 CB-35b (#2070), the lead's fix (C) for R3-1: the reader's column
        // is the shown document's, kept beside its row, so it outlives WPF's drop
        // of the grid's current cell (#2158) and this surface's switch to another
        // document. With no document shown (a note tab's) nothing is written, and
        // nothing is while this surface does not hold the reader (HoldsTheReader).
        _grid.KeepTheReadersColumn(
            () => Model?.ReadersColumn,
            column =>
            {
                if (Model is { } model && HoldsTheReader)
                {
                    model.ReadersColumn = column;
                }
            });

        _list = new ListBox
        {
            Visibility = Visibility.Collapsed,
            SelectionMode = SelectionMode.Single,
            ItemTemplate = ListRowTemplate(),
        };
        AutomationProperties.SetAutomationId(_list, "BaseTabList");
        SiblingNames.SetNamePath(_list, nameof(BaseListItemViewModel.AccessibleName));
        SiblingNames.SetDistinguisherPath(_list, nameof(BaseListItemViewModel.FilePath));
        SiblingNames.SetNoun(_list, "row");
        ScrollViewer.SetHorizontalScrollBarVisibility(
            _list, ScrollBarVisibility.Disabled);
        // The list renderer participates in selection and activation
        // like the grid (red team round 1: without these, every row
        // command in list mode answered "select a row first" — or
        // worse, acted on a stale grid-era row).
        _list.SelectionChanged += OnListSelectionChanged;
        _list.MouseDoubleClick += OnListDoubleClick;
        _list.KeyDown += OnListKeyDown;
        // W7-7 PR 7 (#1252, R-9 over R-5), codex's merge-delta check
        // (finding 2): a publication replaces every row container under the
        // keys. The grid keeps them through its own keeper; the list now
        // does too — the removed row's hand-over to the bare list is
        // declined, and the keys land on the reconciled selected row, else
        // the first.
        SelectorFocus.KeepKeysThroughPublications(_list, [_list], [], () => SelectorFocus.LandOnStop(_list));

        var layout = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_banners, Dock.Top);
        DockPanel.SetDock(_emptyState, Dock.Top);
        DockPanel.SetDock(_failedGroup, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(_banners);
        layout.Children.Add(_emptyState);
        layout.Children.Add(_failedGroup);
        var contentHost = new Grid();
        contentHost.Children.Add(_grid);
        contentHost.Children.Add(_list);
        layout.Children.Add(contentHost);
        Content = layout;
        RegionFocusGuard.SetLanding(this, LandInSurface);
        // Plan 47 CB-35b (#2070), the lead's (c''): two records hand a landing in this
        // surface's grid to the row the base keeps selected (HandALandingToTheKeptCell).
        // Record P is a Tab press, with any modifiers, that the window hears while the surface
        // is loaded and shown (HearTheWindow), begun outside its grid. Record W is a move onto
        // a tab header of the TabControl that hosts this surface, heard while the surface is
        // loaded (HearTheHostingTabControl): WPF's TabItem hands the keys on into its content
        // from inside that move.
        Loaded += (_, _) => HearTheWindowAndTheTabControl();
        Unloaded += (_, _) => HearTheWindowAndTheTabControl();
        IsVisibleChanged += (_, _) => HearTheWindow();
        PreviewGotKeyboardFocus += HandALandingToTheKeptCell;
    }

    public BaseDocumentViewModel? Model
    {
        get => (BaseDocumentViewModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    /// <summary>W6-2 PR B2 (B2-5): the tab THIS surface is the body of —
    /// one surface per tab, a document shared by the tabs that host it —
    /// carried by the Show connections seam as the invoking source
    /// (IGJ-9; codex post-implementation pass 2, IPC-9).</summary>
    public static readonly DependencyProperty TabProperty =
        DependencyProperty.Register(
            nameof(Tab),
            typeof(WorkspaceTabViewModel),
            typeof(BaseSurfaceView),
            new PropertyMetadata(null, OnTabChanged));

    /// <summary>Plan 47 CB-46 (#2177; the owner, 2026-12-24): a tab switch commits the open
    /// cell edit first, as Enter does, into the document it was opened in, whether the next tab
    /// shows another base, the same base or no base. A close (the tab no longer in its group)
    /// is no switch: it cancels the edit, as the keys leaving it did, and does so here, before
    /// WPF takes this surface out of the window's tree with the cell still editing. Nor is a
    /// surface left with no tab a switch: its view is leaving the window (a split, a split
    /// collapsing, a vault's close), and WPF can let this surface's tab go before the TabControl's
    /// tabs, so the group is not asked.</summary>
    private static void OnTabChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (BaseSurfaceView)d;
        if (e.OldValue is WorkspaceTabViewModel leaving)
        {
            if (e.NewValue is WorkspaceTabViewModel && view.IsOpenHere(leaving))
            {
                view._grid.CommitTheEditBeforeAnotherDocument();
            }
            else
            {
                view._grid.CancelTheEditBeforeItLeaves();
            }
        }

        view.RenderFailedGroup();
    }

    /// <summary>Whether <paramref name="tab"/> is still a tab of the TabControl that hosts this
    /// surface.</summary>
    private bool IsOpenHere(WorkspaceTabViewModel? tab) =>
        tab is not null && HostingTabControl() is { } host && host.Items.Contains(tab);

    /// <summary>Plan 47 CB-46 (#2177): whether the keys left this surface's open edit for another
    /// tab while this surface's tab is still open: another tab itself in any group, or another
    /// group's content, a content element there included, such as a link in a reading view. That
    /// is a tab switch, so the grid commits the edit WPF ends as the keys leave; every other
    /// ending of WPF's own cancels. A control inside a tab, such as the close button of this tab
    /// or another, is no tab switch: the press that takes the keys there is the start of a
    /// close.</summary>
    private bool TheKeysLeftForAnotherTab()
    {
        if (!IsOpenHere(Tab) || Keyboard.FocusedElement is not DependencyObject focused)
        {
            return false;
        }

        for (DependencyObject? node = focused; node is not null; node = ParentTowardTheWindow(node))
        {
            if (node is TabItem header && ItemsControl.ItemsControlFromItemContainer(header) is TabControl owner)
            {
                return ReferenceEquals(header, focused)
                    && owner.ItemContainerGenerator.ItemFromContainer(header) is WorkspaceTabViewModel other
                    && !ReferenceEquals(other, Tab);
            }

            if (node is TabControl control)
            {
                return !ReferenceEquals(control, HostingTabControl())
                    && control.Items.OfType<WorkspaceTabViewModel>().Any();
            }
        }

        return false;
    }

    /// <summary>The element above <paramref name="node"/> on the way to the window: a visual's
    /// visual parent; for a content element, such as a link in a reading view, its content
    /// parent, else its logical parent, up to the visual that hosts it, where the visual walk
    /// goes on.</summary>
    private static DependencyObject? ParentTowardTheWindow(DependencyObject node) => node switch
    {
        System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D => System.Windows.Media.VisualTreeHelper.GetParent(node),
        ContentElement content => ContentOperations.GetParent(content) ?? LogicalTreeHelper.GetParent(content),
        _ => LogicalTreeHelper.GetParent(node),
    };

    public WorkspaceTabViewModel? Tab
    {
        get => (WorkspaceTabViewModel?)GetValue(TabProperty);
        set => SetValue(TabProperty, value);
    }

    /// <summary>The dock/read-only posture (the mac
    /// BaseReadOnlyResultView): no editing seam, no row actions, no
    /// activation — navigation and the quick filter remain. The
    /// read-only surface carries its own automation ids so AT (and
    /// journeys) can tell it apart from the tab surface (the D-12
    /// substrate rule).</summary>
    public bool IsReadOnlySurface
    {
        get => _isReadOnlySurface;
        set
        {
            _isReadOnlySurface = value;
            _grid.GridAutomationId = value ? "BasesDockGrid" : "BaseTabGrid";
            AutomationProperties.SetAutomationId(
                _list, value ? "BasesDockList" : "BaseTabList");
            AutomationProperties.SetAutomationId(
                _failedGroup, value ? "BasesDockLoadFailedGroup" : "BaseLoadFailedGroup");
            RenderFailedGroup();
        }
    }

    /// <summary>WB-14 (#1397): whether the failed group offers repair — a
    /// tab surface over a file-backed base. The read-only dock's document is
    /// not the active tab's and has no editing seam, so it reads as mac's
    /// docked failed base does, heading and message; a saved query has no
    /// definition to repair.</summary>
    private bool OffersRepair => !IsReadOnlySurface && Model is { IsSavedQuery: false };

    /// <summary>The failed group's Edit, addressed to THIS surface's tab: one
    /// document can be hosted by base tabs in two split groups, and the
    /// workspace command acts on the active tab's base — bound to it, the
    /// inactive group's button would read and edit the other document.</summary>
    private string? EditDefinitionUnavailableReason() =>
        OffersRepair && Tab is not null && Model is { EditDefinitionFromSurface: not null } model
            ? model.DefinitionEditingDisabledReason
            : SlateCommandRegistrar.UnavailableReason;

    private void EditDefinitionFromThisSurface()
    {
        if (Tab is { } tab && Model?.EditDefinitionFromSurface is { } edit)
        {
            edit(tab);
        }
    }

    internal BaseLoadFailedGroup FailedGroupForTests => _failedGroup;

    internal TextBlock EmptyStateForTests => _emptyState;

    internal TextBlock StateBannerForTests => _stateBanner;

    internal TextBlock FailedRepairForTests => _failedRepair;

    internal Button FailedEditForTests => _failedEdit;

    internal Button RefreshForTests => _refresh;

    /// <summary>The group's text and Edit follow the model's message and
    /// reason; the repair line and Edit exist only where repair is
    /// offered.</summary>
    private void RenderFailedGroup()
    {
        bool shows = Model is { } model && ShowsFailedGroup(model);
        string? reason = Model?.DefinitionEditingDisabledReason;
        _failedMessage.Text = Model?.StateMessage ?? string.Empty;
        _failedRepair.Text = reason ?? BasePhrase.RepairSentence;
        Visibility repair = OffersRepair ? Visibility.Visible : Visibility.Collapsed;
        _failedRepair.Visibility = repair;
        _failedEdit.Visibility = repair;
        _failedGroup.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        // The group's description is what it says — core's message and the
        // repair line where there is one — so a screen reader landing on Edit
        // hears why with the group's name, not only "Edit" (NVDA pass: the
        // text children are not read on a focus entry).
        AutomationProperties.SetHelpText(
            _failedGroup,
            OffersRepair ? $"{_failedMessage.Text} {_failedRepair.Text}" : _failedMessage.Text);
        if (shows)
        {
            _emptyState.Visibility = Visibility.Collapsed;
        }
        _editDefinitionCommand.RaiseCanExecuteChanged();
    }

    /// <summary>WB-14 (#1397): a base with nothing to show shows why — Failed,
    /// or Degraded by an execute that failed before any rows landed (a failed
    /// refresh keeps the rows it had, contract C9, and shows them under its
    /// banner instead). Never the blank area, nor "No base results." for a
    /// base that produced none.</summary>
    private static bool ShowsFailedGroup(BaseDocumentViewModel model) =>
        model.State == BaseLoadState.Failed
        || (model.State == BaseLoadState.Degraded && model.Result is null);

    private bool _isReadOnlySurface;

    /// <summary>The transient renderer override, keyed per
    /// (surface, document): it resets whenever the surface rebinds to
    /// a different document (mac keys it by tab; same-source tabs in
    /// one group share the surface and therefore the override — the
    /// closest shape this pane model supports). Set by the
    /// viewAsTable/viewAsList commands.</summary>
    internal BaseRendererOverride? RendererOverride
    {
        get => _rendererOverride;
        set
        {
            _rendererOverride = value;
            RenderAll();
        }
    }

    internal AccessibleDataGrid GridForTests => _grid;

    internal ListBox ListForTests => _list;

    internal ComboBox ViewPickerForTests => _viewPicker;

    internal void RenderListForTests(BasesResultSet result) => RenderList(result);

    internal LayoutItemsControl WarningBannersForTests => _warningBanners;

    internal TextBox QuickFilterForTests => _quickFilter;

    private static void OnModelChanged(
        DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (BaseSurfaceView)d;
        if (e.OldValue is BaseDocumentViewModel oldModel)
        {
            oldModel.ResultPublished -= view.OnResultPublished;
            oldModel.PropertyChanged -= view.OnModelPropertyChanged;
            oldModel.QuickFilterFocusRequested -= view.FocusQuickFilter;
            oldModel.RendererOverrideRequested -= view.OnRendererOverrideRequested;
            oldModel.SortCurrentColumnRequested -= view.OnSortCurrentColumnRequested;
            oldModel.EditSelectedPropertyRequested -= view.OnEditSelectedPropertyRequested;
            // A rebind to a DIFFERENT document must not inherit the
            // previous document's transient renderer override or a
            // still-ticking filter debounce (red team round 2: the
            // stale tick executed against the new document).
            view._filterDebounce.Stop();
            view._rendererOverride = null;
            view._renderDeferredForEdit = false;
        }
        if (e.NewValue is BaseDocumentViewModel model)
        {
            model.ResultPublished += view.OnResultPublished;
            model.PropertyChanged += view.OnModelPropertyChanged;
            model.QuickFilterFocusRequested += view.FocusQuickFilter;
            model.RendererOverrideRequested += view.OnRendererOverrideRequested;
            model.SortCurrentColumnRequested += view.OnSortCurrentColumnRequested;
            model.EditSelectedPropertyRequested += view.OnEditSelectedPropertyRequested;
            // Plan 47 CB-35b (#2070), the lead's D1: the grid's first bind of this
            // document restores this document's own row (TheNewDocumentsRow).
            view._nextBindIsANewDocument = true;
            view.RenderAll();
        }
    }

    private void RefreshFromHeader()
    {
        if (Model is not { } model)
        {
            return;
        }
        // The mac shape: Refresh is a FULL reload (close, reopen,
        // views, execute) and announces "Base refreshed." once it has
        // published a result (#1692); Retry is the same reload from the
        // failed posture, where the state banners speak for themselves.
        _ = model.RefreshByUserAsync();
    }

    private bool OnExternalSort(int columnIndex, bool ascending) =>
        Model?.ApplySortFromGrid(columnIndex, ascending) ?? false;

    private void OnRendererOverrideRequested(BaseRendererOverride mode) =>
        RendererOverride = mode;

    /// <summary>slate.bases.sortByColumn: toggle from the FOCUSED
    /// column — the substrate's Ctrl+Alt+S seam, invoked from the
    /// command/menu route so both speak the same sentence. The clamp
    /// and the toggle read the SAME index (red team round 1: the raw
    /// −1 fed the toggle, so a grid with no current cell sorted
    /// column 0 ascending instead of toggling it).</summary>
    private void OnSortCurrentColumnRequested()
    {
        int column = Math.Max(0, _grid.CurrentColumnIndexForTests());
        _ = _grid.ApplySort(column, AscendingToggleFor(column));
    }

    private bool AscendingToggleFor(int columnIndex) =>
        Model?.SortState is not { } sort
        || sort.ColumnIndex != columnIndex
        || !sort.Ascending;

    /// <summary>slate.bases.editProperty (the mac shape): a list
    /// renderer switches to table first, then the selected column or
    /// the first EDITABLE column begins the edit.</summary>
    private void OnEditSelectedPropertyRequested()
    {
        if (Model is not { Result: { } result } model)
        {
            return;
        }
        if (model.SelectedRow is null)
        {
            model.AnnounceForSurface(new A11yEvent.BasesRowSelectionNeeded());
            return;
        }
        if (_list.Visibility == Visibility.Visible)
        {
            RendererOverride = BaseRendererOverride.Table;
        }
        // The CURRENT column when it is editable, else the first
        // editable column (the documented order — red team round 1:
        // the first cut always took the first).
        int editable = -1;
        int current = _grid.CurrentColumnIndexForTests();
        if (current >= 0
            && current < result.Columns.Length
            && BaseCellEditPolicy.PropertyKey(result.Columns[current]) is not null)
        {
            editable = current;
        }
        else
        {
            for (int index = 0; index < result.Columns.Length; index++)
            {
                if (BaseCellEditPolicy.PropertyKey(result.Columns[index]) is not null)
                {
                    editable = index;
                    break;
                }
            }
        }
        if (editable < 0)
        {
            model.AnnounceForSurface(new A11yEvent.BasesNoEditableProperty());
            return;
        }
        object? row = _grid.CurrentRowForTests()
            ?? (result.Rows.Length > 0 ? FirstBoundRow() : null);
        if (row is not null)
        {
            _ = _grid.BeginEditAt(row, editable);
        }
    }

    private object? FirstBoundRow() => _grid.FirstItemForTests();

    private void OnViewPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_synchronizingPicker
            || Model is not { } model
            || _viewPicker.SelectedIndex < 0
            || _viewPicker.SelectedIndex == model.ActiveViewIndex)
        {
            return;
        }
        int before = model.ActiveViewIndex;
        model.SelectView(_viewPicker.SelectedIndex);
        if (model.ActiveViewIndex != before && model.ActiveViewSpokenName is { } name)
        {
            model.AnnounceViewSelected(name);
        }
        else if (model.ActiveViewIndex != _viewPicker.SelectedIndex)
        {
            // The switch was refused (loading/failed): the picker must
            // fall back to reality instead of announcing a switch that
            // did not happen (red team round 1).
            RenderChrome();
        }
    }

    private void OnQuickFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        if (Model is not { } model)
        {
            return;
        }
        model.QuickFilterText = _quickFilter.Text;
        _filterDebounce.Stop();
        _filterDebounce.Start();
    }

    private void OnQuickFilterKeyDown(object sender, KeyEventArgs e)
    {
        // Escape clears ONLY when the field is focused or a filter is
        // active, then returns focus to the content (the mac shape,
        // contract C5).
        if (e.Key != Key.Escape || Model is not { } model)
        {
            return;
        }
        if (_quickFilter.Text.Length == 0 && !model.QuickFilterActive)
        {
            return;
        }
        e.Handled = true;
        _filterDebounce.Stop();
        // Detached around the programmatic set (the RenderChrome
        // pattern): the TextChanged handler restarts the debounce, and
        // Escape would otherwise execute AND announce twice — once
        // here, once 150 ms later (red team round 1).
        _quickFilter.TextChanged -= OnQuickFilterTextChanged;
        _quickFilter.Text = string.Empty;
        _quickFilter.TextChanged += OnQuickFilterTextChanged;
        model.QuickFilterText = string.Empty;
        model.ApplyQuickFilter();
        FocusContent();
    }

    private void FocusQuickFilter()
    {
        _ = _quickFilter.Focus();
        _quickFilter.SelectAll();
    }

    private void FocusContent() => _ = LandInSurface();

    /// <summary>
    /// W7-7 PR 4b (#1247, R-5; the sweep's G3 and the owner's S3, S5): the
    /// surface's ONE landing — Escape's from the quick filter, a tab
    /// landing's (<c>MainWindow.FocusEditorPane</c>), and the guard's when
    /// the element holding the keys goes away
    /// (<see cref="RegionFocusGuard"/>): View as List collapsed the focused
    /// grid, and WPF handed the keys up to the workspace tab control; View
    /// as Table, a publication with no rows and a failed reload did the same
    /// from the list. The shown renderer's current — else first — row or
    /// cell, silently (a row, never the bare list, from which an arrow
    /// walked into the menu bar, R-5); else the surface's stable stop, the
    /// quick filter, or Refresh while the filter is unavailable.
    /// Plan 47 CB-35b (#2070, the lead's ruling 4): on every route the grid
    /// lands first on the row the base keeps selected while it is bound.
    /// The tab landing is every editor-pane landing: the F6 ring's and each
    /// of <c>MainWindow.LandEditorForRoute</c>'s (a switch back to this tab,
    /// Quick Open's commit, the tab switcher's commit, a close's fallback).
    /// WPF's grid drops its current cell as the keys leave it (#2158), so
    /// Escape from the quick filter, and a tab landing after the keys had
    /// gone to the quick filter, fell to the first row. F-1 (the lead's
    /// ruling): the kept row's cell is in the reader's column
    /// (<c>AccessibleDataGrid.ReadersColumn</c>), which the same drop sent to
    /// the first column.
    /// </summary>
    internal bool LandInSurface()
    {
        if (_grid.Visibility == Visibility.Visible
            && SeatForTheReader(() => KeptGridRow() is { } kept ? _grid.FocusRowCell(kept, inTheReadersColumn: true) : SelectorFocus.LandOnStop(_grid.Grid)))
        {
            return true;
        }

        if (_list.Visibility == Visibility.Visible && SelectorFocus.FocusFirstOrSelectedItem(_list))
        {
            return true;
        }

        // WB-14 (#1397): a failed base that offers repair lands on its Edit,
        // the group's one action, read with the group around it.
        if (_failedGroup.Visibility == Visibility.Visible
            && _failedEdit.Visibility == Visibility.Visible
            && _failedEdit.IsEnabled
            && _failedEdit.Focus())
        {
            return true;
        }

        // Plan 47 CB-17b: never the quick filter while a render is moving the keys off it.
        return (_quickFilter.IsEnabled && !RegionFocusGuard.IsLeaving(_quickFilter) && _quickFilter.Focus()) || _refresh.Focus();
    }

    /// <summary>Plan 47 CB-35b (#2070): every Bases publication (a filter, Escape's apply, a
    /// Refresh, a funnel refresh, a sort, a reload, a failure) ends here, laid out, so TSF finds
    /// nothing of it pending under the quick filter (contract 28's CB-35 rule).</summary>
    private void OnResultPublished(object? sender, EventArgs e)
    {
        RenderAll();
        PublishedList.Settle(this);
    }

    private void OnModelPropertyChanged(
        object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BaseDocumentViewModel.State)
            or nameof(BaseDocumentViewModel.StateMessage)
            or nameof(BaseDocumentViewModel.QuickFilterActive)
            or nameof(BaseDocumentViewModel.DefinitionEditingDisabledReason))
        {
            RenderChrome();
        }
    }

    private void RenderAll()
    {
        RenderChrome();
        RenderContent();
    }

    private void RenderChrome()
    {
        if (Model is not { } model)
        {
            return;
        }
        _title.Text = model.DisplayName;
        AutomationProperties.SetName(_title, $"Base {model.DisplayName}");

        _synchronizingPicker = true;
        try
        {
            // R-4 (#1246; codex PR 3 round 6, OD-9): each view is its own
            // occurrence — a base may repeat a view definition, and two
            // value-equal records are ONE item to UIA (WPF keys item peers by
            // equality). Built once per list of views, so a re-render keeps
            // the picker as it is; selection maps by index.
            if (!ReferenceEquals(_pickedViews, model.Views))
            {
                _pickedViews = model.Views;
                _viewPicker.ItemsSource = ItemOccurrence.Of(model.Views, view => view.Name);
            }
            _viewPicker.SelectedIndex =
                model.Views.Count > 0 ? model.ActiveViewIndex : -1;
            _viewPicker.Visibility = model.Views.Count > 1
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        finally
        {
            _synchronizingPicker = false;
        }

        if (model.Result is { } result)
        {
            // The filtered denominator is the UNFILTERED shown count
            // (mac verbatim); unfiltered shows the total.
            ulong denominator = model.QuickFilterActive
                ? result.UnfilteredShownCount
                : result.TotalCount;
            _countReadout.Text = $"{result.ShownCount} of {denominator}";
        }
        else
        {
            _countReadout.Text = string.Empty;
        }
        AutomationProperties.SetName(
            _countReadout,
            _countReadout.Text.Length > 0 ? $"Results: {_countReadout.Text}" : string.Empty);

        bool interactive = model.State is BaseLoadState.Ready or BaseLoadState.Degraded;
        // C13's disabled reason, delivered as a STATIC HINT (the
        // TaskStatusPhrase label category — commands gray out through
        // CanExecute; the hint says why, with no announcement).
        string unavailableReason = model.State switch
        {
            BaseLoadState.Loading => "This Base is still opening.",
            BaseLoadState.Failed => "This Base failed to open. Retry reloads it.",
            _ => string.Empty,
        };
        AutomationProperties.SetHelpText(_quickFilter, unavailableReason);
        AutomationProperties.SetHelpText(_viewPicker, unavailableReason);
        if (!string.Equals(_quickFilter.Text, model.QuickFilterText, StringComparison.Ordinal))
        {
            // Transiency: a Load/SelectView cleared the model's filter;
            // the field follows without re-triggering the debounce
            // into a spurious execute.
            _filterDebounce.Stop();
            _quickFilter.TextChanged -= OnQuickFilterTextChanged;
            _quickFilter.Text = model.QuickFilterText;
            _quickFilter.TextChanged += OnQuickFilterTextChanged;
        }

        _refresh.Content =
            model.State == BaseLoadState.Failed ? "Retry" : "Refresh";
        AutomationProperties.SetHelpText(
            _refresh,
            model.State == BaseLoadState.Failed
                ? "Attempts to reopen the Base at its current path."
                : "Reload the base and re-run its current view.");

        // WB-14 (#1397): the message of a base showing its failed group is
        // the group's, read once there under the heading — never also as a
        // banner above it.
        _stateBanner.Text = ShowsFailedGroup(model)
            ? string.Empty
            : model.StateMessage ?? string.Empty;
        AutomationProperties.SetName(_stateBanner, _stateBanner.Text);
        RenderFailedGroup();
        _stateBanner.Visibility = _stateBanner.Text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        string[] warnings = model.Result?.Warnings ?? [];
        _warningBanners.ItemsSource = SiblingText.Wrap(warnings);
        _warningBanners.Visibility =
            warnings.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _banners.Visibility =
            _stateBanner.Visibility == Visibility.Visible
            || _warningBanners.Visibility == Visibility.Visible
                ? Visibility.Visible
                : Visibility.Collapsed;

        // Plan 47 CB-17b (#1866, CD11): every other write first, then the keys out of the
        // two controls this render turns off, through the surface's landing (the grid or the
        // list, else Refresh), then the off.
        if (!interactive)
        {
            _ = RegionFocusGuard.LandBeforeLeaving([_quickFilter, _viewPicker]);
        }

        _quickFilter.IsEnabled = interactive;
        _viewPicker.IsEnabled = interactive;
    }

    private bool _renderDeferredForEdit;

    /// <summary>A publish that lands while a cell edit is OPEN defers
    /// the content rebuild until the session ends (red team round 2
    /// blocker: Bind cleared columns/items under the live editor —
    /// the draft died and a background refresh announced the cancel).
    /// The deferred render always reads the LATEST model state, so a
    /// superseding publish simply collapses into it.</summary>
    private void OnGridEditSessionEnded()
    {
        if (_renderDeferredForEdit)
        {
            _renderDeferredForEdit = false;
            RenderContent();
        }
    }

    /// <summary>The mac content-shape rules (contract C4): no rows →
    /// empty placeholder; no columns → row-only list REGARDLESS of
    /// renderer mode; else the resolved renderer. Exactly one of
    /// grid/list/empty is in the tree.</summary>
    private void RenderContent()
    {
        if (Model is not { } model)
        {
            return;
        }
        if (_grid.IsEditSessionOpen)
        {
            _renderDeferredForEdit = true;
            return;
        }
        if (model.Result is not { } result || model.State == BaseLoadState.Failed)
        {
            // W7-7 PR 7 (#1252, R-9 over R-5), codex's merge-delta check
            // (finding 2): a surface rebound to a document that has not
            // published yet — the rescan's re-seat of a base renamed outside
            // Slate, its document at the stored spelling loading under the
            // reader — keeps the rows that hold the keys until that first
            // publication. Collapsing them stranded the keys on the window;
            // the publication now replaces them under the keys, where the
            // grid's and the list's keepers land them on the reader's row
            // (the grid's row key, the re-seated document's seeded selection)
            // in one focus change.
            if (model.Result is null
                && model.State == BaseLoadState.Loading
                && (_grid.IsKeyboardFocusWithin || _list.IsKeyboardFocusWithin))
            {
                return;
            }

            _grid.Visibility = Visibility.Collapsed;
            _list.Visibility = Visibility.Collapsed;
            // WB-14 (#1397; contract 25 C4 as amended): a base with nothing
            // to show shows its failed group (RenderFailedGroup) — never a
            // blank content area, nor the empty-results line.
            _emptyState.Visibility = model.State == BaseLoadState.Loading || ShowsFailedGroup(model)
                ? Visibility.Collapsed
                : Visibility.Visible;
            return;
        }
        if (result.Rows.Length == 0)
        {
            _grid.Visibility = Visibility.Collapsed;
            _list.Visibility = Visibility.Collapsed;
            _emptyState.Visibility = Visibility.Visible;
            return;
        }
        _emptyState.Visibility = Visibility.Collapsed;
        bool asList = result.Columns.Length == 0 || ResolvedRenderer(model) ==
            BaseRendererOverride.List;
        if (asList)
        {
            _grid.Visibility = Visibility.Collapsed;
            _list.Visibility = Visibility.Visible;
            RenderList(result);
        }
        else
        {
            _list.Visibility = Visibility.Collapsed;
            _grid.Visibility = Visibility.Visible;
            RenderGrid(model, result);
        }
    }

    private BaseRendererOverride ResolvedRenderer(BaseDocumentViewModel model)
    {
        if (_rendererOverride is { } overridden)
        {
            return overridden;
        }
        string? viewType = model.Views.Count > model.ActiveViewIndex
            ? model.Views[model.ActiveViewIndex].ViewType
            : null;
        return string.Equals(viewType, "list", StringComparison.Ordinal)
            ? BaseRendererOverride.List
            : BaseRendererOverride.Table;
    }

    private void RenderGrid(BaseDocumentViewModel model, BasesResultSet result)
    {
        var columns = new List<AccessibleGridColumn>(result.Columns.Length);
        for (int index = 0; index < result.Columns.Length; index++)
        {
            BasesColumn column = result.Columns[index];
            int columnIndex = index;
            bool editable = BaseCellEditPolicy.PropertyKey(column) is not null;
            columns.Add(new AccessibleGridColumn
            {
                Header = column.Label,
                // Plan 47 CB-46 (#2177): WPF rebuilds a cell for an item that is no row (its
                // disconnected item) as the grid leaves the window's tree with the cell still
                // editing. That cell is never shown, and shows nothing.
                Cell = row => row is BaseGridRowViewModel bound ? bound.DisplayAt(columnIndex) : string.Empty,
                IsRowHeader = column.Role == ColumnRole.Primary,
                IsExternallySortable = true,
                // The read-only reason as a STATIC hint (contract C7):
                // the same event the refusal announces, rendered once.
                AccessibilityHint = editable
                    ? null
                    : _ => BaseCellEditPolicy.ReadOnlyHint(column),
            });
        }
        var rows = new List<object>(result.Rows.Length);
        foreach (BasesRow row in result.Rows)
        {
            rows.Add(new BaseGridRowViewModel(row));
        }
        Func<object, bool>? readerRow = TheNewDocumentsRow(model, rows);
        if (IsReadOnlySurface)
        {
            _grid.Bind(
                columns,
                rows,
                summary: BaseSummaryFormatter.SummaryText(result, model.QuickFilterActive),
                accessibilityLabel: result.AudioSummary,
                rowAudioDescription: static row =>
                    ((BaseGridRowViewModel)row).AudioDescription,
                // R-4 (#1246): unnamed, a row read
                // "SlateWindows.Bases.BaseGridRowViewModel, data item".
                rowAutomationName: static row => ((BaseGridRowViewModel)row).FileName,
                rowKey: static row => ((BaseGridRowViewModel)row).RowKey,
                readerRow: readerRow);
            _grid.SetSortIndicator(model.SortState);
            _grid.CurrentRowChanged -= OnCurrentRowChanged;
            _grid.CurrentRowChanged += OnCurrentRowChanged;
            ReconcileGridSelection(model, rows);
            return;
        }
        var rowActions = new List<SlateWindows.Grids.AccessibleGridRowAction>
        {
            new()
            {
                Name = "Open",
                Execute = row => RowCommand(row, result, (m, r) => m.OpenRowFromSurface?.Invoke(r)),
            },
            new()
            {
                Name = "Copy link",
                Execute = row => RowCommand(row, result, (m, r) => m.CopyLinkFromSurface?.Invoke(r)),
            },
            new()
            {
                Name = "Show backlinks",
                Execute = row => RowCommand(row, result, (m, r) => m.ShowBacklinksFromSurface?.Invoke(r)),
            },
        };
        if (model.ShowConnectionsTitle is { } showConnections)
        {
            // W6-2 PR B2 (B2-5): the mac's reserved row action (Bases gap
            // O15), named by core's title, after Show backlinks.
            rowActions.Add(new()
            {
                Name = showConnections,
                // The invoking SOURCE is this surface's tab (B2-5): a surface
                // whose tab is gone invokes nothing.
                Execute = row => RowCommand(row, result, (m, r) =>
                {
                    if (Tab is { } source)
                    {
                        m.ShowConnectionsFromSurface?.Invoke(source, r);
                    }
                }),
            });
        }
        rowActions.Add(new()
        {
            Name = "Edit property",
            Execute = _ => OnEditSelectedPropertyRequested(),
            IsVisible = _ => result.Columns.Any(column =>
                BaseCellEditPolicy.PropertyKey(column) is not null),
        });
        _grid.Bind(
            columns,
            rows,
            summary: BaseSummaryFormatter.SummaryText(result, model.QuickFilterActive),
            accessibilityLabel: result.AudioSummary,
            rowAudioDescription: static row =>
                ((BaseGridRowViewModel)row).AudioDescription,
            rowAutomationName: static row => ((BaseGridRowViewModel)row).FileName,
            rowKey: static row => ((BaseGridRowViewModel)row).RowKey,
            rowActions: rowActions,
            // No exportProducer: export/copy route through the menu
            // commands, which own the C14 scope prompt and compose off
            // the dispatcher — a synchronous producer here could do
            // neither (red team round 1), and nothing subscribes the
            // substrate's ExportProduced in production.
            rowActivated: row => RowCommand(row, result, (m, r) => m.OpenRowFromSurface?.Invoke(r)),
            readerRow: readerRow);
        _grid.SetSortIndicator(model.SortState);
        _grid.CurrentRowChanged -= OnCurrentRowChanged;
        _grid.CurrentRowChanged += OnCurrentRowChanged;
        // The edit seam re-configures per bind so the closures always
        // hold THIS publish's columns (a stale closure over replaced
        // columns is the dangling-reference class INV-3 forbids).
        _grid.ConfigureEditing(
            editDraft: (row, columnIndex) =>
                // A LOADING/FAILED document keeps its stale rows as
                // readable content only (codex round 5): the grid
                // gestures must not bypass the C13 admission the
                // commands already respect.
                model.State is (BaseLoadState.Ready or BaseLoadState.Degraded)
                && columnIndex >= 0
                && columnIndex < result.Columns.Length
                && BaseCellEditPolicy.PropertyKey(result.Columns[columnIndex]) is not null
                    ? BaseCellEditPolicy.DraftText(
                        ((BaseGridRowViewModel)row).Row.Values[columnIndex])
                    : null,
            editCommit: (row, columnIndex, text, navigation) =>
                CommitCellEdit(model, result, row, columnIndex, text, navigation),
            editCancel: () =>
                model.AnnounceForSurface(new A11yEvent.BasesCellEditCanceled()),
            editRefused: (row, columnIndex) =>
            {
                if (columnIndex >= 0 && columnIndex < result.Columns.Length)
                {
                    model.AnnounceForSurface(
                        BaseCellEditPolicy.ReadOnlyEvent(result.Columns[columnIndex]));
                }
            });
        ReconcileGridSelection(model, rows);
    }

    /// <summary>C9 selection preservation by IDENTITY (FilePath,
    /// TaskOrdinal): after a republish the selection follows the same
    /// note-row (fresh payload), and a vanished row drops it. Focus
    /// moves only when the grid already held it — a background funnel
    /// publish must never steal keyboard focus.</summary>
    private void ReconcileGridSelection(
        BaseDocumentViewModel model, IReadOnlyList<object> rows)
    {
        // Codex round 2 on NVDA route 7D: the rows retire the moves whose rows they bring whether
        // or not the base keeps a row, since the moves cover every row it shows; retired only past
        // the return below, they outlived a refresh with no kept row, and a note made again at an
        // old path then matched its renamed row. Codex round 3 on route 7D: the document's
        // publication of these rows has retired them already, shown or not; the bind does again,
        // move by move.
        if (model.SelectedRow is not { } selected)
        {
            model.RetireTheArrivedMoves(PathsOf(rows));
            return;
        }
        // Plan 47 CB-35b (#2070), NVDA route 7D: a rename that moved the kept row under a document
        // this surface has bound left the move with it (WorkspaceViewModel.MoveTheKeptReaderRows),
        // so the row is found under either path. Rows still at the old paths keep the kept row and
        // the moves; rows at the new paths replace the kept row and retire the moves whose rows
        // they bring. Codex round 1 on route 7D: the moves are every pair that covers a row the
        // document shows, so a row the reader chose beside the kept one on the old rows is found
        // too.
        IReadOnlyList<BaseDocumentViewModel.RowMove> moved = model.Moves;
        BaseGridRowViewModel? match = MatchOf(rows, selected, model.SelectedRowSeq, moved);
        if (match is null)
        {
            model.SelectedRow = null;
            model.RetireTheArrivedMoves(PathsOf(rows));
            return;
        }
        if (!WorkspaceViewModel.TryMovePath(match.Row.FilePath, moved, long.MinValue, out _))
        {
            model.SelectedRow = match.Row;
        }

        model.RetireTheArrivedMoves(PathsOf(rows));
        // NO focus move here (red team round 2): Bind's own
        // RestoreReaderPosition already restored (row, column) under
        // WithoutAnnouncing; FocusRow would snap the reader to column
        // 0 of the row and speak an unsolicited GridCellMoved on
        // every background publish.
        // Plan 47 CB-35b (#2070, ruling 4): the grid's currency follows the
        // kept row too, silently and without the keys, as the graph and
        // canvas tables re-seat theirs. With the keys in the quick filter the
        // grid has dropped its current cell (#2158), and Bind's restore
        // finds none to restore; the grid's current cell then stayed off the
        // reader's row. SelectRow puts it there, in the reader's column (fix
        // (C)): the column this document's record names, when the new columns
        // have it, else the current column, else the first. A seat in any
        // other column would itself be recorded as the reader's.
        if (!ReferenceEquals(_grid.Grid.CurrentCell.Item, match))
        {
            _ = _grid.SelectRow(row => ReferenceEquals(row, match), inTheReadersColumn: true);
        }
    }

    /// <summary>The bound row that is <paramref name="selected"/>'s note-row
    /// (C9's identity, FilePath and TaskOrdinal), if any.</summary>
    private static BaseGridRowViewModel? MatchOf(
        IEnumerable<object> rows, BasesRow selected, long selectedSeq, IReadOnlyList<BaseDocumentViewModel.RowMove> moved) =>
        MatchOf(rows.OfType<BaseGridRowViewModel>(), row => row.Row, selected, selectedSeq, moved);

    /// <summary>Plan 47 CB-35b (#2070): the candidate whose row is <paramref name="selected"/>'s
    /// note-row (C9's identity, FilePath and TaskOrdinal), if any, in the grid or the list. Codex
    /// round 1 and the lead's R5 (the red team's round 6 M-1): while a rename's
    /// <paramref name="moved"/> are held, both sides are brought to their current paths before
    /// they are compared: a row through every held move, as the rows a surface shows are current
    /// through none, and the kept row through the moves after <paramref name="selectedSeq"/>, the
    /// ones it has not gone through, each by the first move that covers it. So a row the surface
    /// still shows at its old path finds a kept row already at its new one, and a kept row a
    /// landing wrote back at an old path finds the row at its new one, and no move is applied to
    /// the kept row twice. NVDA route 7D, the red team's F2: a row no held move covers comes
    /// before one a move covers, so a note made again at the old path, listed ahead of the moved
    /// one, does not take the reader; a row under a source is taken only when no other matches,
    /// as while the surface still shows the old rows. Plan 47 CB-46 (#1955), the lead's ruling
    /// 5: the rows go through an index of the held moves built once per match
    /// (<see cref="HeldMoves"/>), so a match costs rows plus moves, not rows times moves; the
    /// kept row alone walks the moves after its sequence.</summary>
    internal static T? MatchOf<T>(
        IEnumerable<T> candidates,
        Func<T, BasesRow?> rowOf,
        BasesRow selected,
        long selectedSeq,
        IReadOnlyList<BaseDocumentViewModel.RowMove> moved)
        where T : class
    {
        _ = WorkspaceViewModel.TryMovePath(selected.FilePath, moved, selectedSeq, out string keptNow);
        var held = new HeldMoves(moved);
        T? underAMove = null;
        foreach (T candidate in candidates)
        {
            if (rowOf(candidate) is not { } row || row.TaskOrdinal != selected.TaskOrdinal)
            {
                continue;
            }

            bool movesTheRow = held.TryMove(row.FilePath, out string rowNow);
            if (!string.Equals(rowNow, keptNow, StringComparison.Ordinal))
            {
                continue;
            }

            if (!movesTheRow)
            {
                return candidate;
            }

            underAMove ??= candidate;
        }

        return underAMove;
    }

    /// <summary>Plan 47 CB-46 (#1955), the lead's ruling 5: the paths <see cref="MatchOf"/>
    /// brings through the held moves on this thread, each move indexed and each row looked up
    /// once. Per thread, so facts on other threads cannot move it; only the facts read it.</summary>
    [ThreadStatic]
    private static long t_matchPathWalks;

    internal static long MatchPathWalksForTests => t_matchPathWalks;

    /// <summary>Plan 47 CB-46 (#1955), the lead's ruling 5: the held moves indexed by source,
    /// each source at the first move in the list that has it, so a row path is brought through
    /// them as <c>WorkspaceViewModel.TryMovePath</c> brings it through every move after
    /// <see cref="long.MinValue"/>, by the first move in the list that covers it, without
    /// walking the list. A move covers a path that is its source or lies under it, so the
    /// covering moves are those whose source is the path or one of its folders: the path and
    /// each prefix that ends before a '/' are looked up, and the lowest list position among them
    /// wins. Paths are compared as <c>TryRetargetPath</c> compares them (ordinal, the path
    /// normalized as <c>NormalizeWorkspacePath</c> does, the sources as they are), and a path
    /// no move covers comes back as it is, as <c>TryMovePath</c> returns it.</summary>
    private sealed class HeldMoves
    {
        private readonly IReadOnlyList<BaseDocumentViewModel.RowMove> _moves;
        private readonly Dictionary<string, int> _firstBySource = new(StringComparer.Ordinal);

        public HeldMoves(IReadOnlyList<BaseDocumentViewModel.RowMove> moves)
        {
            _moves = moves;
            for (int index = 0; index < moves.Count; index++)
            {
                t_matchPathWalks++;
                if (moves[index].Seq > long.MinValue)
                {
                    _ = _firstBySource.TryAdd(moves[index].Source, index);
                }
            }
        }

        /// <summary><paramref name="path"/> at its moved path, by the first held move that
        /// covers it, if any does; else the path as it is, as <c>TryMovePath</c> hands it
        /// back (the red team's nit).</summary>
        public bool TryMove(string path, out string moved)
        {
            t_matchPathWalks++;
            string normalized = string.IsNullOrWhiteSpace(path)
                ? string.Empty
                : path.Replace('\\', '/').TrimEnd('/');
            int first = int.MaxValue;
            if (_firstBySource.Count > 0)
            {
                if (_firstBySource.TryGetValue(normalized, out int exact))
                {
                    first = exact;
                }

                for (int slash = normalized.IndexOf('/'); slash >= 0; slash = normalized.IndexOf('/', slash + 1))
                {
                    if (_firstBySource.TryGetValue(normalized[..slash], out int folder) && folder < first)
                    {
                        first = folder;
                    }
                }
            }

            if (first == int.MaxValue)
            {
                moved = path;
                return false;
            }

            BaseDocumentViewModel.RowMove move = _moves[first];
            moved = move.Destination + normalized[move.Source.Length..];
            return true;
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), Codex round 3 on NVDA route 7D: the note paths of the
    /// bound <paramref name="rows"/>, whose arrival retires the moves with a row under their
    /// destination (<see cref="BaseDocumentViewModel.RetireTheArrivedMoves"/>). Rows at the old
    /// paths, which a surface shows until the refresh, have none there, since the rename made
    /// those paths.</summary>
    private static IEnumerable<string> PathsOf(IEnumerable<object> rows) =>
        rows.OfType<BaseGridRowViewModel>().Select(row => row.Row.FilePath);

    /// <summary>Plan 47 CB-35b (#2070), the lead's D1: true from a model change until the
    /// grid's first bind of the new document (<see cref="TheNewDocumentsRow"/>).</summary>
    private bool _nextBindIsANewDocument;

    /// <summary>Plan 47 CB-35b (#2070), the lead's D1: the reader's row for this bind of the
    /// grid, as Bind's <c>readerRow</c>. On the grid's first bind of a document since the model
    /// changed, it is the new document's own kept row, found by its key
    /// (<see cref="MatchOf"/>), and it matches no row when the document keeps none. Bind's
    /// restore by the key the grid held would put the reader on the last document's row, and
    /// the selection would follow it (<see cref="OnCurrentRowChanged"/>). On every later bind
    /// it is null, and the restore goes by that key, as before.</summary>
    private Func<object, bool>? TheNewDocumentsRow(BaseDocumentViewModel model, IReadOnlyList<object> rows)
    {
        if (!_nextBindIsANewDocument)
        {
            return null;
        }

        _nextBindIsANewDocument = false;
        BaseGridRowViewModel? kept = model.SelectedRow is { } selected ? MatchOf(rows, selected, model.SelectedRowSeq, model.Moves) : null;
        // NVDA route 7D, the red team's F1: a document whose base stayed can come to its first
        // bind here with its old rows, as when its tab is shown again before the refresh, while
        // its kept row has moved. Old rows leave the moves to the bind of the new rows
        // (ReconcileGridSelection); Codex round 1 on route 7D: rows are new when one lies under a
        // move's destination. Codex round 3 on route 7D: they retire only the moves whose rows
        // they bring, and the document's publication has retired those already.
        if (model.Moves.Count > 0)
        {
            // Codex round 1: a landing on the old rows may have written the old row back as the
            // selection; the new row replaces it.
            if (kept is not null && !WorkspaceViewModel.TryMovePath(kept.Row.FilePath, model.Moves, long.MinValue, out _))
            {
                model.SelectedRow = kept.Row;
            }

            // From the bind of a move's rows on, only their new paths count.
            model.RetireTheArrivedMoves(PathsOf(rows));
        }

        return row => kept is not null && ReferenceEquals(row, kept);
    }

    /// <summary>Plan 47 CB-35b (ruling 4): the grid's row the base keeps
    /// selected, while the grid holds it. Codex round 1: before the grid's first bind of a
    /// document made for a rename, the rows it holds are the last document's, at their old
    /// paths, so the kept row is found under either path (<see cref="BaseDocumentViewModel.Moves"/>).
    /// NVDA route 7D: so it is for a document the grid has bound, whose kept row a rename moved
    /// before a publication brought the new rows (<see cref="ReconcileGridSelection"/> ends that
    /// move).</summary>
    private BaseGridRowViewModel? KeptGridRow() =>
        Model?.SelectedRow is { } selected
            ? MatchOf(_grid.Grid.Items.Cast<object>(), selected, Model.SelectedRowSeq, Model.Moves)
            : null;

    /// <summary>Plan 47 CB-35b (#2070), the lead's (c''), record P (Rule B): whether the press WPF
    /// is processing now is a Tab, with any modifiers (the gate is recorded under [61]: the capture
    /// hold's part 2 read Control+Tab and Control+Shift+Tab from the Bases dock's quick filter, and
    /// neither entered the dock's grid), that began while the keys were outside this surface's
    /// grid. The window's PreviewKeyDown sets or clears it on every press,
    /// handled ones too (<see cref="RecordAPress"/>), a mouse press clears it
    /// (<see cref="ForgetTheRecordsOnAMousePress"/>), a post at Input priority clears it once the
    /// press's navigation has run, and a landing it hands to the kept row's cell consumes it. A
    /// landing on the summary, which it leaves alone, and one on the kept row's cell itself, which
    /// it re-seats silently, do not. Rule B reads this record, never the keyboard's state.</summary>
    private bool _tabPressedOutsideTheGrid;

    /// <summary>Plan 47 CB-35b (#2070), the lead's (c''), record W: a move onto a tab header of
    /// the TabControl that hosts this surface, while WPF runs it. WPF's TabItem hands the keys on
    /// into its selected content from inside that move (a MoveFocus(First) on the TabControl's
    /// selected content), so a landing in this surface heard while it is set is the tab's own
    /// hand-off. It is that move's own event args. WPF's MoveFocus answers whether the element it
    /// chose holds the keys, which the summary, or another cell, does not once the kept row's cell
    /// has them, and on that answer the TabItem takes the keys itself; so a landing handed to the
    /// kept row's cell cancels the header's move too (<see cref="HandALandingToTheKeptCell"/>).
    /// The TabControl's PreviewGotKeyboardFocus sets it (<see cref="HearATabHeaderTakingTheKeys"/>).
    /// A landing consumes it; the header taking the keys clears it
    /// (<see cref="ForgetTheHeaderOnceItHoldsTheKeys"/>), and so do the window's next press or
    /// mouse press while the surface is shown, and a post at Input priority.</summary>
    private KeyboardFocusChangedEventArgs? _tabHeaderTakingTheKeys;

    /// <summary>Plan 47 CB-35b (#2070), Rule B: the window whose presses this surface hears
    /// (<see cref="HearTheWindow"/>). It is kept so that the surface stops hearing the window it
    /// subscribed to, whatever window it is in then.</summary>
    private Window? _keysWindow;

    /// <summary>Plan 47 CB-35b (#2070), the lead's (c''): the TabControl whose header moves this
    /// surface hears (<see cref="HearTheHostingTabControl"/>). It is kept so that the surface stops
    /// hearing the TabControl it subscribed to, whatever TabControl hosts it then.</summary>
    private TabControl? _headersTabControl;

    /// <summary>Plan 47 CB-35b (#2070), Rule B: how many key presses the window has handed this
    /// surface, of any key, recorded or not.</summary>
    internal int WindowKeyPressesHeardForTests { get; private set; }

    /// <summary>Plan 47 CB-35b (#2070), the lead's (c''): how many focus moves inside the hosting
    /// TabControl it has handed this surface, onto a tab header or not.</summary>
    internal int TabControlFocusMovesHeardForTests { get; private set; }

    /// <summary>Plan 47 CB-35b (#2070), R2: how many mouse presses the window has handed this
    /// surface.</summary>
    internal int WindowMousePressesHeardForTests { get; private set; }

    /// <summary>Plan 47 CB-35b (#2070), the lead's (c''), the NotYet arm: how many landings the
    /// records handed to the kept row's cell found that cell not yet able to take the keys. The
    /// landing WPF chose then keeps them, and a seat armed once they have landed moves them
    /// (option (i)).</summary>
    internal int KeptCellNotYetForTests { get; private set; }

    private void HearTheWindowAndTheTabControl()
    {
        HearTheWindow();
        HearTheHostingTabControl();
    }

    /// <summary>Plan 47 CB-35b (#2070), Rule B: hears the presses of this surface's window, keys
    /// and mouse, while the surface is loaded and shown, and only then. It unsubscribes from the
    /// window it kept, never from the window it is in now: an unloaded surface is in none, and a
    /// surface whose group is gone must not stay on the window's events (the class of #2141).
    /// Running it again changes nothing.</summary>
    private void HearTheWindow()
    {
        Window? window = IsLoaded && IsVisible ? Window.GetWindow(this) : null;
        if (ReferenceEquals(window, _keysWindow))
        {
            return;
        }

        if (_keysWindow is { } kept)
        {
            kept.RemoveHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(RecordAPress));
            kept.RemoveHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(ForgetTheRecordsOnAMousePress));
        }

        _keysWindow = window;
        if (window is not null)
        {
            window.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(RecordAPress), handledEventsToo: true);
            window.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(ForgetTheRecordsOnAMousePress), handledEventsToo: true);
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), the lead's (c''): hears the focus moves inside the
    /// TabControl that hosts this surface while the surface is loaded, shown or not. A tab's
    /// surface is collapsed while a note tab of its group is shown, and the move that switches
    /// back to the base tab runs before the surface is shown again. It unsubscribes from the
    /// TabControl it kept, never through the one that hosts it now: an unloaded surface may have
    /// none. The Bases dock has no hosting TabControl and hears none. Running it again changes
    /// nothing.</summary>
    private void HearTheHostingTabControl()
    {
        TabControl? host = IsLoaded ? HostingTabControl() : null;
        if (ReferenceEquals(host, _headersTabControl))
        {
            return;
        }

        if (_headersTabControl is { } kept)
        {
            kept.PreviewGotKeyboardFocus -= HearATabHeaderTakingTheKeys;
            kept.RemoveHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(ForgetTheHeaderOnceItHoldsTheKeys));
        }

        _tabHeaderTakingTheKeys = null;
        _headersTabControl = host;
        if (host is not null)
        {
            host.PreviewGotKeyboardFocus += HearATabHeaderTakingTheKeys;
            host.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(ForgetTheHeaderOnceItHoldsTheKeys), handledEventsToo: true);
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), the lead's (c''): the nearest TabControl above this
    /// surface in the visual tree. A tab's surface sits in its group's TabControl's selected
    /// content.</summary>
    private TabControl? HostingTabControl()
    {
        for (DependencyObject? node = System.Windows.Media.VisualTreeHelper.GetParent(this);
            node is not null;
            node = System.Windows.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is TabControl control)
            {
                return control;
            }
        }

        return null;
    }

    /// <summary>Plan 47 CB-35b (#2070), the lead's (c''): records W, a move onto one of the
    /// hosting TabControl's own tab headers that no handler before this one cancelled. Every move
    /// inside the TabControl is counted.</summary>
    private void HearATabHeaderTakingTheKeys(object sender, KeyboardFocusChangedEventArgs e)
    {
        TabControlFocusMovesHeardForTests++;
        if (e.Handled
            || e.NewFocus is not TabItem header
            || !ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(header), sender))
        {
            return;
        }

        _tabHeaderTakingTheKeys = e;
        _ = Dispatcher.InvokeAsync(() => { _tabHeaderTakingTheKeys = null; }, DispatcherPriority.Input);
    }

    /// <summary>Plan 47 CB-35b (#2070), the lead's (c''): a tab header took the keys itself, so W
    /// handed nothing into the content (a move from one header to another, row 7's).</summary>
    private void ForgetTheHeaderOnceItHoldsTheKeys(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is TabItem)
        {
            _tabHeaderTakingTheKeys = null;
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), Rule B and R2: sets record P for a Tab press,
    /// with any modifiers, that begins while the keys are anywhere outside this
    /// surface's grid, and clears it for every other press; every press clears
    /// record W.</summary>
    private void RecordAPress(object sender, KeyEventArgs e)
    {
        WindowKeyPressesHeardForTests++;
        _tabHeaderTakingTheKeys = null;
        _tabPressedOutsideTheGrid = !e.Handled
            && e.Key == Key.Tab
            && !(Keyboard.FocusedElement is System.Windows.Media.Visual old
                && (ReferenceEquals(old, _grid.Grid) || _grid.Grid.IsAncestorOf(old)));
        if (_tabPressedOutsideTheGrid)
        {
            _ = Dispatcher.InvokeAsync(() => { _tabPressedOutsideTheGrid = false; }, DispatcherPriority.Input);
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), R2: a mouse press clears both records, so a click
    /// lands where it clicks.</summary>
    private void ForgetTheRecordsOnAMousePress(object sender, MouseButtonEventArgs e)
    {
        WindowMousePressesHeardForTests++;
        _tabPressedOutsideTheGrid = false;
        _tabHeaderTakingTheKeys = null;
    }

    /// <summary>Plan 47 CB-35b (#2070), the lead's (c''): a landing in this surface's grid that a
    /// record heard goes to the row the base keeps selected, in the reader's column, silently.
    /// Under W, the tab's own hand-off, a landing on the summary or on any other cell is handed
    /// to the kept row's cell, and both WPF's move and the header's are cancelled, so the kept
    /// row's cell is the first and only element to take the keys; a landing on the kept row's
    /// cell itself stands, with the grid's current cell there first, silently, so that the
    /// focus change moves no current cell and says no cell move. Under P alone, a Tab press, only
    /// a landing on a cell other than the kept row's cell in the reader's column (R3) is handed
    /// on, and that consumes P; the summary stands, and so does the kept row's cell itself, with
    /// the grid's current cell there first, silently, as under W, and P not consumed (the
    /// lead's ruling (f)), so head's Tab order is kept whole, the grid is no stop, and a Tab onto
    /// the kept row says no cell move. With no kept row nothing is handed on. When the kept row's
    /// cell cannot take the keys yet (NotYet), the landing WPF chose keeps them and a seat armed
    /// once they have landed moves them (option (i)); when the cell refuses them, the landing WPF
    /// chose keeps them.</summary>
    private void HandALandingToTheKeptCell(object sender, KeyboardFocusChangedEventArgs e)
    {
        KeyboardFocusChangedEventArgs? tabHeader = _tabHeaderTakingTheKeys;
        if ((tabHeader is null && !_tabPressedOutsideTheGrid) || e.Handled)
        {
            return;
        }

        bool onTheSummary = ReferenceEquals(e.NewFocus, _grid.SummaryRegion);
        DataGridCell? cell = e.NewFocus is DataGridCell candidate && _grid.Grid.IsAncestorOf(candidate) ? candidate : null;
        if ((!onTheSummary && cell is null) || KeptGridRow() is not { } kept)
        {
            return;
        }

        bool onTheKeptCell = cell is not null && _grid.IsRowLandingCell(cell, kept);
        if (tabHeader is null)
        {
            if (cell is not null && onTheKeptCell)
            {
                SeatForTheReader(() => _grid.SeatTheCurrentCellOn(cell));
                return;
            }

            if (cell is null)
            {
                return;
            }
        }

        _tabHeaderTakingTheKeys = null;
        _tabPressedOutsideTheGrid = false;
        if (cell is not null && onTheKeptCell)
        {
            SeatForTheReader(() => _grid.SeatTheCurrentCellOn(cell));
            return;
        }

        LandingSeat seat = SeatForTheReader(() => _grid.SeatRowCell(kept));
        if (seat == LandingSeat.Seated)
        {
            e.Handled = true;
            if (tabHeader is not null)
            {
                tabHeader.Handled = true;
            }

            return;
        }

        if (seat == LandingSeat.NotYet)
        {
            KeptCellNotYetForTests++;
            IInputElement landing = e.NewFocus;
            // Fix (C): the reader's column as the landing is heard, before WPF's landing on a
            // cell makes that cell's column the grid's current one and so the recorded one.
            DataGridColumn readers = _grid.ReadersColumn();
            _ = Dispatcher.InvokeAsync(
                () =>
                {
                    if (ReferenceEquals(Keyboard.FocusedElement, landing))
                    {
                        _grid.SeatRowCellLater(kept, readers);
                    }
                },
                DispatcherPriority.Input);
        }
    }

    private void OnCurrentRowChanged(object? row)
    {
        // Null currency churn during a rebind must not wipe the
        // selection before the identity reconcile can use it (red
        // team round 2) — ReconcileGridSelection owns the nulling.
        // Codex round 2: only while this surface holds the reader.
        if (Model is { } model && row is BaseGridRowViewModel bound && HoldsTheReader)
        {
            model.SelectedRow = bound.Row;
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), Codex round 2: the depth of the seats and landings this
    /// surface is making for its own reader (<see cref="SeatForTheReader{T}"/>).</summary>
    private int _seatingTheReader;

    /// <summary>Plan 47 CB-35b (#2070), Codex round 2: whether a move of this surface's grid's
    /// current cell is the reader's, so it goes to the document's selected row and reader's
    /// column, which every surface showing the document shares. It is while the keys are in this
    /// surface: in its grid, or in its quick filter, where ruling 4's re-seat and the bind's
    /// restore move the current cell for the reader in it. It is also during a seat or landing
    /// this surface makes for its own reader while the keys are still on their way in (its
    /// landing, and the W and P arms of <see cref="HandALandingToTheKeptCell"/>). A surface
    /// that does not hold the keys, such as a second group's on the same base, still restores
    /// and re-seats its own grid on each publication, and writes neither, so its older cell
    /// never replaces the reader's.</summary>
    private bool HoldsTheReader =>
        _seatingTheReader > 0
        || IsKeyboardFocusWithin
        || (Keyboard.FocusedElement is System.Windows.Media.Visual focused && IsAncestorOf(focused));

    /// <summary>Runs <paramref name="seat"/>, a seat or landing this surface makes for its own
    /// reader, as the reader's (<see cref="HoldsTheReader"/>).</summary>
    private T SeatForTheReader<T>(Func<T> seat)
    {
        _seatingTheReader++;
        try
        {
            return seat();
        }
        finally
        {
            _seatingTheReader--;
        }
    }

    private void SeatForTheReader(Action seat) =>
        _ = SeatForTheReader(() =>
        {
            seat();
            return true;
        });

    /// <summary>The mac commitEdit shape (contract C7): empty draft
    /// deletes the property; a validation refusal announces core's
    /// sentence and RE-ARMS the editor with the user's text intact;
    /// a typed value dispatches through the workspace coordinator
    /// (contract C8) and moves per the committed navigation.</summary>
    private void CommitCellEdit(
        BaseDocumentViewModel model,
        BasesResultSet result,
        object row,
        int columnIndex,
        string text,
        GridEditCommitNavigation navigation)
    {
        if (columnIndex < 0 || columnIndex >= result.Columns.Length)
        {
            return;
        }
        BasesColumn capturedColumn = result.Columns[columnIndex];
        BasesRow capturedRow = ((BaseGridRowViewModel)row).Row;
        // EVERY commit path — delete, refusal re-arm, and the write —
        // resolves identity against the CURRENT result first (codex
        // rounds 2-3: the deferred rebind can replace the result while
        // the editor is open, and a write through the captured column
        // could set or delete a property whose column vanished,
        // changed kind, or went read-only). Fail closed with the
        // canceled sentence: the draft cannot be honored safely.
        BasesResultSet? current =
            model.State is BaseLoadState.Ready or BaseLoadState.Degraded
                ? model.Result
                : null;
        int freshColumnIndex = current is null
            ? -1
            : Array.FindIndex(
                current.Columns,
                candidate => string.Equals(
                    candidate.Id, capturedColumn.Id, StringComparison.Ordinal));
        BasesRow? freshRow = current?.Rows.FirstOrDefault(candidate =>
            string.Equals(
                candidate.FilePath, capturedRow.FilePath, StringComparison.Ordinal)
            && candidate.TaskOrdinal == capturedRow.TaskOrdinal);
        if (current is null || freshColumnIndex < 0 || freshRow is null)
        {
            model.AnnounceForSurface(new A11yEvent.BasesCellEditCanceled());
            return;
        }
        BasesColumn column = current.Columns[freshColumnIndex];
        if (BaseCellEditPolicy.PropertyKey(column) is null)
        {
            model.AnnounceForSurface(BaseCellEditPolicy.ReadOnlyEvent(column));
            return;
        }
        if (text.Trim().Length == 0)
        {
            model.ApplyPropertyEdit?.Invoke(freshRow, column, null);
            _grid.MoveCurrentCell(navigation);
            return;
        }
        // Validation uses the FRESH ValueKind — the kind the write
        // will actually be parsed against.
        PropertyValue? value = BaseCellEditPolicy.PropertyValueFor(
            text, column.ValueKind, out A11yEvent? refusal);
        if (value is null)
        {
            if (refusal is not null)
            {
                model.AnnounceForSurface(refusal);
            }
            // Re-arm on the FRESH identity: the old row object may no
            // longer be bound after the deferred rebind, and the old
            // numeric index may name a different property. An edit the
            // reader left by a tab switch (#2177) is not opened again.
            if (navigation != GridEditCommitNavigation.Leave
                && !_grid.BeginEditAt(row, freshColumnIndex, draftOverride: text)
                && _grid.FindItem(candidate =>
                    candidate is BaseGridRowViewModel fresh
                    && string.Equals(
                        fresh.Row.FilePath,
                        capturedRow.FilePath,
                        StringComparison.Ordinal)
                    && fresh.Row.TaskOrdinal == capturedRow.TaskOrdinal)
                    is { } rebound)
            {
                _ = _grid.BeginEditAt(rebound, freshColumnIndex, draftOverride: text);
            }
            return;
        }
        model.ApplyPropertyEdit?.Invoke(freshRow, column, value);
        _grid.MoveCurrentCell(navigation);
    }

    /// <summary>Row navigation (the mac list renderer): one item per
    /// row named by core's audio description; groups become header
    /// items carrying the substrate's canonical group heading.</summary>
    private void RenderList(BasesResultSet result)
    {
        // Typed, never object (codex PR 3 round 7): the census reads the item
        // type a host holds, and a header is a BaseListItemViewModel too.
        var items = new List<BaseListItemViewModel>();
        if (result.Groups.Length > 0)
        {
            foreach (BasesGroup group in result.Groups)
            {
                items.Add(new BaseListHeaderViewModel(
                    AccessibleDataGrid.ComposeGroupHeading(
                        group.Label,
                        (uint)group.RowCount,
                        GroupSummaryText(result, group))));
                ulong end = group.RowStart + group.RowCount;
                for (ulong index = group.RowStart;
                    index < end && index < (ulong)result.Rows.Length;
                    index++)
                {
                    items.Add(new BaseListItemViewModel(result.Rows[index]));
                }
            }
        }
        else
        {
            foreach (BasesRow row in result.Rows)
            {
                items.Add(new BaseListItemViewModel(row));
            }
        }
        _list.ItemsSource = items;
        AutomationProperties.SetName(_list, result.AudioSummary);
        _list.ItemContainerStyle ??= BuildListItemStyle();
        ReconcileListSelection(items);
        // A republish replaces every row container, and WPF hands the keys
        // of a removed row to the bare list — measured: Escape from the
        // quick filter landed on its row, and the re-query that followed
        // left the reader on "2 notes, list", from which an arrow walked
        // into the menu bar. The row, never the bare list (W7-7 PR 4,
        // #1247, R-5; codex round 1) — else the surface's stable stop, the
        // quick filter (codex round 3).
        if (_list.IsKeyboardFocused && !SelectorFocus.FocusFirstOrSelectedItem(_list))
        {
            _ = _quickFilter.Focus();
        }
    }

    /// <summary>C9 selection preservation by IDENTITY (FilePath,
    /// TaskOrdinal): a republish keeps the selection on the same
    /// note-row when it survived and drops it when it did not — a
    /// retained stale row is the dangling-reference class INV-3
    /// forbids.</summary>
    private void ReconcileListSelection(IReadOnlyList<BaseListItemViewModel> items)
    {
        if (Model is not { SelectedRow: { } selected } model)
        {
            return;
        }
        // Plan 47 CB-35b (#2070), the red team's round 2 Finding 5: the list matches the kept row
        // as the grid does (MatchOf), under either path while a rename's move covers it, so the
        // old rows a list shows until the refresh keep it.
        BaseListItemViewModel? match = MatchOf(items, item => item.Row, selected, model.SelectedRowSeq, model.Moves);
        if (match is null)
        {
            model.SelectedRow = null;
            _list.SelectedItem = null;
        }
        else if (WorkspaceViewModel.TryMovePath(match.Row!.FilePath, model.Moves, long.MinValue, out _))
        {
            // An old row, at a path a held move covers: the list shows it selected, and the base
            // keeps its row, which may already be at the new path, as the grid's reconcile keeps it.
            _keepingTheListsSelection = true;
            try
            {
                _list.SelectedItem = match;
            }
            finally
            {
                _keepingTheListsSelection = false;
            }
        }
        else
        {
            // Selecting the fresh item republishes the fresh row
            // payload through SelectionChanged.
            _list.SelectedItem = match;
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), the red team's round 2 Finding 5: true while the
    /// reconcile selects an old row in the list, whose selection change writes nothing.</summary>
    private bool _keepingTheListsSelection;

    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_keepingTheListsSelection
            && Model is { } model
            && _list.SelectedItem is BaseListItemViewModel { Row: { } row })
        {
            model.SelectedRow = row;
        }
    }

    /// <summary>A double-click opens the row it HIT — never the keyboard's
    /// row: its first press on the list's empty area lands the keys on a row
    /// (the click rule), and opening "the focused row" opened a note never
    /// clicked (codex PR 4's final check).</summary>
    private void OnListDoubleClick(object sender, MouseButtonEventArgs e) =>
        _ = ActivateListRow(SelectorFocus.ClickedItem(_list, e.OriginalSource));

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        // Plan 47 CB-46 (#2222): the grid's rule, for the list. An Enter held down is one press,
        // so its repeats open no row, and an Enter in doubt opens its row a moment later, once
        // it proves to be a press (HeldKey), in the base its row is from or not at all.
        if (e.Key == Key.Enter
            && SelectorFocus.FocusedOrSelectedItem(_list) is var target
            && ListRowToOpen(target) is { } pressed)
        {
            HeldKey.Press(e, _list, () => _ = ReferenceEquals(pressed.Model, Model) && ActivateListRow(target));
        }
    }

    /// <summary>Opens <paramref name="target"/> — Enter's: the row that
    /// holds the keys, else the selected row; a double-click's: the row it
    /// hit — under the C13 admission. W7-7 PR 4 (#1247; codex round 7
    /// finding 4): the quick filter's Escape lands on a row without
    /// selecting it, and Enter there opened nothing.</summary>
    private bool ActivateListRow(object? target)
    {
        if (ListRowToOpen(target) is not { } open)
        {
            return false;
        }
        open.Model.SelectedRow = open.Row;
        open.Model.OpenRowFromSurface?.Invoke(open.Row);
        return true;
    }

    /// <summary>The document and row <see cref="ActivateListRow"/> would open for
    /// <paramref name="target"/>, or null when it would open nothing.</summary>
    private (BaseDocumentViewModel Model, BasesRow Row)? ListRowToOpen(object? target) =>
        // The C13 admission the grid's row actions respect (codex
        // round 6: Enter on a Loading surface's stale list row still
        // navigated).
        !IsReadOnlySurface
        && Model is { State: BaseLoadState.Ready or BaseLoadState.Degraded } model
        && target is BaseListItemViewModel { Row: { } row }
            ? (model, row)
            : null;

    private void RowCommand(
        object row, BasesResultSet result, Action<BaseDocumentViewModel, BasesRow> body)
    {
        // The C13 admission the menu commands already respect (codex
        // round 5: context-menu row actions reached the coordinator
        // from a Loading surface's stale rows) — and the RESULT the menu
        // was built over must still be the document's current one (W6-2
        // PR B2, IGJ-8): a republish while the menu is open makes its
        // captured row stale, the class TGB-9 walled in the leaf.
        if (Model is { State: BaseLoadState.Ready or BaseLoadState.Degraded } model
            && ReferenceEquals(model.Result, result)
            && row is BaseGridRowViewModel bound)
        {
            model.SelectedRow = bound.Row;
            body(model, bound.Row);
        }
    }

    private static string? GroupSummaryText(BasesResultSet result, BasesGroup group) =>
        group.Summaries.Length == 0
            ? null
            : string.Join(
                ", ",
                group.Summaries.Select(cell =>
                    $"{BaseSummaryFormatter.LabelFor(result, cell.ColumnId)} "
                    + $"{cell.Summary}: "
                    + (cell.Value.Display.Length > 0 ? cell.Value.Display : "empty")));

    /// <summary>The view picker's items are named by the view's name —
    /// the GraphInspectorView picker precedent.</summary>
    private static Style ViewPickerItemStyle()
    {
        var style = new Style(typeof(ComboBoxItem));
        style.Setters.Add(new Setter(
            AutomationProperties.NameProperty,
            SiblingNames.ContainerNameBinding()));
        return ClassicRows.Apply(style);
    }

    private static Style BuildListItemStyle()
    {
        // Group headers are separators, not selectable rows: they stay
        // readable in the tree but never take selection (mac lists skip
        // section rows in Home/End the same way).
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(
            AutomationProperties.NameProperty,
            SiblingNames.ContainerNameBinding()));
        var headerTrigger = new DataTrigger
        {
            Binding = new System.Windows.Data.Binding(nameof(BaseListItemViewModel.IsHeader)),
            Value = true,
        };
        headerTrigger.Setters.Add(new Setter(IsEnabledProperty, false));
        style.Triggers.Add(headerTrigger);
        return ClassicRows.Apply(style);
    }

    private static TextBlock BannerText()
    {
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Focusable = true,
            Margin = new Thickness(0, 2, 0, 2),
        };
        text.SetResourceReference(
            TextBlock.ForegroundProperty, "Slate.WarningBrush");
        return text;
    }

    /// <summary>#1797: in a surface too narrow for the filter and Refresh to share a
    /// line, Refresh takes its own and the filter fits what's left. The dock's surface
    /// can be about 150 wide at the right pane's floor.</summary>
    private void FitHeader(double width)
    {
        bool narrow = width < HeaderSharesALineFrom;
        DockPanel.SetDock(_refresh, narrow ? Dock.Bottom : Dock.Right);
        _refresh.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        _refresh.Margin = new Thickness(narrow ? 0 : 12, 0, 0, 0);
        _quickFilter.MinWidth = Math.Min(QuickFilterWidth, width);
    }

    /// <summary>#1797: a row wraps, so a narrow pane doesn't cut it off mid-word.</summary>
    private static DataTemplate ListRowTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(BaseListItemViewModel.AccessibleName)));
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        return new DataTemplate { VisualTree = text };
    }

    private static DataTemplate WarningTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SiblingText.Text)));
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetValue(FocusableProperty, true);
        text.SetBinding(AutomationProperties.NameProperty, SiblingNames.FromContainer());
        text.SetResourceReference(
            TextBlock.ForegroundProperty, "Slate.WarningBrush");
        return new DataTemplate { VisualTree = text };
    }
}

/// <summary>A list row: core's audio description IS the accessible
/// name and the visible text (INV-1).</summary>
internal class BaseListItemViewModel
{
    public BaseListItemViewModel(BasesRow row)
    {
        Row = row;
        AccessibleName = row.AudioDescription;
    }

    protected BaseListItemViewModel(string headerText)
    {
        Row = null;
        AccessibleName = headerText;
    }

    public BasesRow? Row { get; }

    public string AccessibleName { get; }

    /// <summary>W7-7 PR 3 (#1246, R-4): what tells two rows that read
    /// alike apart — their files (SiblingNames' distinguisher); a group
    /// header has none.</summary>
    public string? FilePath => Row?.FilePath;

    public bool IsHeader => Row is null;

    public override string ToString() => AccessibleName;
}

/// <summary>A group heading item — the substrate's canonical
/// GridGroup render (one grammar across hosts and renderers).</summary>
internal sealed class BaseListHeaderViewModel : BaseListItemViewModel
{
    public BaseListHeaderViewModel(string headingText) : base(headingText)
    {
    }
}

/// <summary>One bound grid row: core's <see cref="BasesRow"/>
/// untransformed (INV-1) — cells are <c>BasesValue.Display</c>
/// verbatim.</summary>
internal sealed class BaseGridRowViewModel
{
    public BaseGridRowViewModel(BasesRow row) => Row = row;

    public BasesRow Row { get; }

    public string DisplayAt(int columnIndex) =>
        columnIndex >= 0 && columnIndex < Row.Values.Length
            ? Row.Values[columnIndex].Display
            : string.Empty;

    public string AudioDescription => Row.AudioDescription;

    /// <summary>The row's identity for its UIA name (W7-7 PR 3, #1246,
    /// R-4): the note's file name — core's <c>file.name</c>, extension
    /// included.</summary>
    public string FileName => System.IO.Path.GetFileName(Row.FilePath);

    /// <summary>The row's stable key (W7-7 PR 3, #1246, R-4; codex PR 3
    /// round 6, OD-9): the note's vault path — with, for a task row, the
    /// task's place in its note — so two rows of one file name read their
    /// paths, whatever order core returns them in.</summary>
    public string RowKey => Row.TaskOrdinal is { } task
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Row.FilePath}, task {task + 1}")
        : Row.FilePath;
}

/// <summary>The mac BaseSummaryFormatter twin: custom summary cells,
/// else core's audio summary, else the counted fallback — with the
/// "filtered" prefix while a quick filter is active. Grouped results
/// append the canonical group headings (contract C2: table mode has
/// no interleaved section rows, so grouping surfaces in the summary
/// region — red team round 1 found it silently dropped).</summary>
internal static class BaseSummaryFormatter
{
    public static string SummaryText(BasesResultSet result, bool quickFilterActive)
    {
        string body = result.Summaries.Length > 0
            ? string.Join(
                ", ",
                result.Summaries.Select(cell =>
                    $"{LabelFor(result, cell.ColumnId)} {cell.Summary}: "
                    + (cell.Value.Display.Length > 0 ? cell.Value.Display : "empty")))
            : result.AudioSummary.Length > 0
                ? result.AudioSummary
                : $"Base table: {result.ShownCount} of {result.TotalCount} rows.";
        if (result.Groups.Length > 0)
        {
            string groups = string.Join(
                "; ",
                result.Groups.Select(group =>
                    AccessibleDataGrid.ComposeGroupHeading(
                        group.Label, (uint)group.RowCount, summary: null)));
            body = $"{body} Groups: {groups}";
        }
        return quickFilterActive ? $"Summaries: filtered — {body}" : body;
    }

    internal static string LabelFor(BasesResultSet result, string columnId)
    {
        foreach (BasesColumn column in result.Columns)
        {
            if (string.Equals(column.Id, columnId, StringComparison.Ordinal))
            {
                return column.Label;
            }
        }
        return columnId;
    }
}

/// <summary>WB-14 (#1397; mac's <c>.accessibilityElement(children:
/// .contain)</c>): the failed state's group, a UIA Group named by its
/// heading that contains the heading, the message, the repair line and
/// Edit — a plain panel has no automation peer.</summary>
internal sealed class BaseLoadFailedGroup : StackPanel
{
    protected override AutomationPeer OnCreateAutomationPeer() => new BaseLoadFailedGroupAutomationPeer(this);
}

internal sealed class BaseLoadFailedGroupAutomationPeer(BaseLoadFailedGroup owner)
    : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

    protected override string GetClassNameCore() => nameof(BaseLoadFailedGroup);
}
