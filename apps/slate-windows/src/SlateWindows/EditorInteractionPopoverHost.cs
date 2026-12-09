// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SlateWindows;

/// <summary>
/// Gives editor interaction popovers a deterministic keyboard entry point and
/// keeps Escape behavior local to the transient surface.
/// </summary>
internal sealed class EditorInteractionPopoverHost : ContentControl
{
    public static readonly DependencyProperty InteractionSessionProperty =
        DependencyProperty.Register(
            nameof(InteractionSession),
            typeof(EditorInteractionCoordinator),
            typeof(EditorInteractionPopoverHost),
            new PropertyMetadata(null, InteractionSession_Changed));

    private EditorInteractionCoordinator? _attachedInteraction;
    private UIElement? _keysAwayIn;
    private Window? _keysAwayFrom;
    internal int InitialFocusQueueCountForTests { get; private set; }

    /// <summary>
    /// Plan 47 CB-38b (Design 4): raised on the host's thread, with the host as
    /// the sender, whenever the host's <see cref="UIElement.IsVisible"/> or its
    /// <see cref="InteractionSession"/> changes, so the window can recompute
    /// whether the keys are in an open popover. A reload replaces the tab's
    /// session without an <see cref="EditorInteractionCoordinator.IsPopoverOpen"/>
    /// change on the old one, so the session's own change is raised too. Per
    /// thread (red team F11, as <c>CanvasSurfaceView.ShellOverlayChanged</c>
    /// is for #1790): a window hears only its own thread's hosts.
    /// </summary>
    internal static event EventHandler? PresenceChanged
    {
        add => t_presenceChanged += value;
        remove => t_presenceChanged -= value;
    }

    [ThreadStatic]
    private static EventHandler? t_presenceChanged;

    public EditorInteractionPopoverHost()
    {
        Loaded += PopoverHost_Loaded;
        Unloaded += PopoverHost_Unloaded;
        PreviewKeyDown += PopoverHost_PreviewKeyDown;
        MouseEnter += (_, _) => InteractionSession?.HoldCitationPopoverOpen();
        MouseLeave += (_, _) => InteractionSession?.ReleaseCitationPopover();
        IsVisibleChanged += (_, _) => RaisePresenceChanged();
        IsKeyboardFocusWithinChanged += PopoverHost_IsKeyboardFocusWithinChanged;
        // Plan 47 CB-38c (option B): every move of the keys inside the popover
        // is read for whether they are in its content.
        GotKeyboardFocus += (_, _) => ReadTheContentKeys();
        RegionFocusGuard.SetLanding(this, LandInside);
    }

    /// <summary>
    /// Plan 47 CB-38b (Design 9, Call 8; red team F4, Codex round 1, the delta
    /// red team's D1 and D3): the popover's <see cref="RegionFocusGuard"/>
    /// landing, where the keys go when the element holding them in the popover
    /// goes away. A preview that resolves to a card collapses the loading body
    /// and puts the card in its place: WPF's re-evaluation of keys left on that
    /// body, and every restore whose remembered element it is (the window's
    /// return, a surface opened over the popover closing), land here. The
    /// card's first stop, the element that replaced the one the reader was on
    /// (AGENTS.md's republish rule), else the card itself, else Close: inside
    /// the popover and never this host while the popover is open and shown. If
    /// not even Close can take the keys, this landing declines and the region
    /// guard goes on to the scopes outside the popover. Nothing asks for it
    /// while the window holds no keys, so no focus call is made behind another
    /// program.
    /// </summary>
    private bool LandInside()
    {
        if (FindDescendant<EditorEmbedPreviewView>(this, preview => preview.IsVisible) is { } card)
        {
            UIElement? first = FindDescendant<UIElement>(
                card,
                element => element.Focusable && element.IsVisible && element.IsEnabled && KeyboardNavigation.GetIsTabStop(element));
            if (first is not null && SelectorFocus.LandOnStop(first))
            {
                return true;
            }

            if (card.Focus())
            {
                return true;
            }
        }

        return FindDescendant<Button>(
                this,
                button => button.IsVisible && AutomationProperties.GetAutomationId(button) == "EditorPopoverClose") is { } close
            && close.Focus();
    }

    public EditorInteractionCoordinator? InteractionSession
    {
        get => (EditorInteractionCoordinator?)GetValue(InteractionSessionProperty);
        set => SetValue(InteractionSessionProperty, value);
    }

    private static void InteractionSession_Changed(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        var host = (EditorInteractionPopoverHost)dependencyObject;
        host.AttachInteraction();
        host.RaisePresenceChanged();
    }

    private void RaisePresenceChanged() => t_presenceChanged?.Invoke(this, EventArgs.Empty);

    private void PopoverHost_Loaded(object sender, RoutedEventArgs e)
    {
        AttachInteraction();
        if (_attachedInteraction?.ConsumePopoverFocusRequest() == true)
        {
            QueueInitialFocus();
        }
    }

    private void PopoverHost_Unloaded(object sender, RoutedEventArgs e) =>
        DetachInteraction();

    private void AttachInteraction()
    {
        DetachInteraction();
        _attachedInteraction = InteractionSession;
        if (_attachedInteraction is not null)
        {
            _attachedInteraction.PopoverFocusRequested += Interaction_PopoverFocusRequested;
            ReadTheKeys();
        }
    }

    private void DetachInteraction()
    {
        WaitForTheKeysToLeave(null);
        WaitForTheKeysToComeBack(null);
        if (_attachedInteraction is not null)
        {
            _attachedInteraction.PopoverFocusRequested -= Interaction_PopoverFocusRequested;
            _attachedInteraction.PopoverKeysLeft();
            _attachedInteraction = null;
        }
    }

    private void PopoverHost_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        ReadTheKeys();

    /// <summary>Plan 47 CB-38c (D8): the one entry point that reads where the
    /// keys are, for CB-38b's rule (does the popover hold them) and for the
    /// content signal built on it, so every wait CB-38b's rule keeps (the keys
    /// back from away, out of a surface or a context menu) reads both.</summary>
    private void ReadTheKeys()
    {
        ReadWhetherThePopoverHoldsTheKeys();
        ReadTheContentKeys();
    }

    /// <summary>Plan 47 CB-38c (option B, the owner's answer to Call 1): tells
    /// the session whether the keys are in the popover's content (the card, or
    /// the body that shows a loading, unavailable or citation text), so a
    /// refresh or a press that would collapse or rebuild what holds them waits
    /// until they leave it. It builds on CB-38b's one rule and does not fork it:
    /// the keys are in the content only when
    /// <see cref="PopoverHolding(DependencyObject?, Window)"/>'s walk finds this
    /// host and passes the content on its way. With the keys away from the
    /// window, the window's remembered element answers, as it does for that
    /// walk (D7). With the keys in a surface opened over the popover, which
    /// gives them back to it, what the session knows stays as it was, as for
    /// the hover's timer (D3).</summary>
    private void ReadTheContentKeys()
    {
        if (_attachedInteraction is not { } session || Window.GetWindow(this) is not { } window)
        {
            return;
        }

        DependencyObject? keys = Keyboard.FocusedElement as DependencyObject;
        bool held = ReferenceEquals(PopoverHolding(keys, window), this);
        if (!held && SurfaceOverThePopover(window) is not null)
        {
            return;
        }

        DependencyObject? at = TheKeysAreAway(keys, window) ? FocusManager.GetFocusedElement(window) as DependencyObject : keys;
        session.PopoverContentKeys(held && at is not null && InsideTheContent(at));
    }

    /// <summary>Whether the walk from <paramref name="keys"/> to this host,
    /// through a context menu opened on a field (D8), passes the popover's
    /// content: the card's view or a text field (the card's own, or the body
    /// that shows a loading, unavailable or citation text; the buttons row
    /// holds none).</summary>
    private bool InsideTheContent(DependencyObject keys)
    {
        for (DependencyObject? at = keys;
            at is not null && !ReferenceEquals(at, this);
            at = at is ContextMenu { PlacementTarget: { } target } ? target : ParentOf(at))
        {
            if (at is EditorEmbedPreviewView or System.Windows.Controls.Primitives.TextBoxBase)
            {
                return true;
            }
        }

        return false;
    }
    /// <summary>Plan 47 CB-38b (Design 8, Call 6): tells the session whether
    /// the keys are in the popover, by <see cref="PopoverHolding(DependencyObject?, Window)"/>'s walk from
    /// where they are now, so a hovered citation's popover a reader has moved
    /// into is not closed under them by the hover's timer. When the keys leave
    /// while the pointer rests on the popover's box, the timer waits for the
    /// pointer's own leave to start it.</summary>
    private void ReadWhetherThePopoverHoldsTheKeys()
    {
        if (_attachedInteraction is not { } session)
        {
            WaitForTheKeysToLeave(null);
            WaitForTheKeysToComeBack(null);
            return;
        }

        // Codex round 2: the keys away from this window are no leave. What the
        // host knows and waits on stays as it was, a surface opened over the
        // popover included. Codex round 4: and the keys are read again when the
        // window has them back, wherever they land; a reader can come back by
        // UI Automation straight to the editor, past the popover.
        Window? window = Window.GetWindow(this);
        if (TheKeysAreAway(Keyboard.FocusedElement as DependencyObject, window))
        {
            WaitForTheKeysToComeBack(window);
            return;
        }

        WaitForTheKeysToComeBack(null);
        ContextMenu? menu = null;
        if (window is not null
            && ReferenceEquals(PopoverHolding(Keyboard.FocusedElement as DependencyObject, window, out menu), this))
        {
            WaitForTheKeysToLeave(menu);
            session.PopoverKeysEntered();
            return;
        }

        // Codex round 1: the keys went into a surface opened over the popover
        // (the palette, a sheet), whose cancellation gives them back to it. The
        // hover's timer goes on standing down, and the keys are read again once
        // they leave that surface.
        if (SurfaceOverThePopover(window) is { } surface)
        {
            WaitForTheKeysToLeave(surface);
            return;
        }

        WaitForTheKeysToLeave(null);
        session.PopoverKeysLeft(releaseTimer: !IsMouseOver);
    }

    /// <summary>Whether the keys are away from <paramref name="window"/> rather
    /// than gone from the popover: on nothing; on the window itself while it is
    /// not active (on the active window they are stranded, and that is a leave:
    /// the second delta red team's E3); or in another window of the thread, as
    /// the reading table's is (E2), whether or not this window is active (the
    /// merge judge's minor 1: at a return from that window, this one is active
    /// at its Activated while the keys are still in the other). A context
    /// menu's popup is no other window. The hover's stand-down and
    /// <see cref="PopoverHolding(DependencyObject?, Window)"/>'s walk read this
    /// one rule.</summary>
    private static bool TheKeysAreAway(DependencyObject? keys, Window? window) =>
        keys is null
        || (window is not null && ReferenceEquals(keys, window) && !window.IsActive)
        || (WindowOf(keys) is { } other && !ReferenceEquals(other, window));

    /// <summary>The window whose presentation source holds
    /// <paramref name="keys"/>, by its nearest visual; null for a popup's
    /// root, which is no window.</summary>
    private static Window? WindowOf(DependencyObject keys)
    {
        DependencyObject? at = keys;
        while (at is not null and not Visual)
        {
            at = LogicalTreeHelper.GetParent(at);
        }

        return at is Visual visual ? PresentationSource.FromVisual(visual)?.RootVisual as Window : null;
    }

    /// <summary>The focus scope of the sheet or overlay that holds the keys,
    /// while one is open over the popover (every surface opens over it), else
    /// null.</summary>
    private static UIElement? SurfaceOverThePopover(Window? window) =>
        window is MainWindow { OpenModalSurface: { } open }
        && open != ModalSurface.EditorPopover
        && Keyboard.FocusedElement is DependencyObject keys
        && FocusManager.GetFocusScope(keys) is UIElement scope and not Window
            ? scope
            : null;

    /// <summary>Red team F3 and Codex round 1: while the keys are in a context
    /// menu opened on one of this popover's fields, or in a surface opened over
    /// it, this host's IsKeyboardFocusWithin is false, so it says nothing when
    /// they go on from there to somewhere outside the popover. The menu's or
    /// the surface's own says when they leave it, and the keys are read again
    /// once the move has settled. One at a time, let go of when the keys are
    /// read anywhere else and when the host unloads.</summary>
    private void WaitForTheKeysToLeave(UIElement? holder)
    {
        if (ReferenceEquals(holder, _keysAwayIn))
        {
            return;
        }

        if (_keysAwayIn is not null)
        {
            _keysAwayIn.IsKeyboardFocusWithinChanged -= KeysAwayIn_IsKeyboardFocusWithinChanged;
        }

        _keysAwayIn = holder;
        if (holder is not null)
        {
            holder.IsKeyboardFocusWithinChanged += KeysAwayIn_IsKeyboardFocusWithinChanged;
        }
    }

    /// <summary>Codex round 4: while the keys are away from the window, it says
    /// when it has them again: its IsKeyboardFocusWithin turns on. The keys are
    /// read again once the move has settled. Let go of when the keys are read
    /// in the window and when the host unloads.</summary>
    private void WaitForTheKeysToComeBack(Window? window)
    {
        if (ReferenceEquals(window, _keysAwayFrom))
        {
            return;
        }

        if (_keysAwayFrom is not null)
        {
            _keysAwayFrom.IsKeyboardFocusWithinChanged -= KeysAwayFrom_IsKeyboardFocusWithinChanged;
        }

        _keysAwayFrom = window;
        if (window is not null)
        {
            window.IsKeyboardFocusWithinChanged += KeysAwayFrom_IsKeyboardFocusWithinChanged;
        }
    }

    private void KeysAwayFrom_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, ReadTheKeys);
        }
    }

    private void KeysAwayIn_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, ReadTheKeys);
        }
    }

    /// <summary>
    /// Plan 47 CB-38b: whether <paramref name="keys"/> are inside an open
    /// editor popover of <paramref name="window"/>, by <see cref="PopoverHolding(DependencyObject?, Window)"/>'s
    /// walk. The window's modal flag reads it, as each host's hover stand-down
    /// reads the walk. Only a loaded, shown host whose session is live and
    /// open counts (Codex round 2): not a collapsed host, nor a session a
    /// reload disposed, which still says its popover is open, unless that
    /// reload carried the popover into the session that replaces it (plan 47
    /// CB-38c): until the host sees the new session, the popover is still the
    /// reader's. The guard is the host's, not the remembered element's: with
    /// the window away, that element can be the collapsed loading body of a
    /// host that is shown and open, and the reader is still in that popover.
    /// </summary>
    internal static bool KeysAreInAnOpenPopover(DependencyObject? keys, Window window) =>
        PopoverHolding(keys, window) is
        {
            IsLoaded: true,
            IsVisible: true,
            InteractionSession: { IsPopoverOpen: true } session,
        }
        && (!session.IsDisposed || session.PopoverHandedOn);

    /// <summary>
    /// Plan 47 CB-38b: the one walk from where the keys are to the editor
    /// popover host that holds them, or null. With the keys away from
    /// <paramref name="window"/> by <see cref="TheKeysAreAway(DependencyObject?, Window?)"/>,
    /// the hover's own rule (on nothing; on the window itself while it is not
    /// active, the window away or WPF's restore not run yet at its activation;
    /// or in another window of the thread, which at a return from it still has
    /// them at this window's Activated: the merge judge's minor 1), the
    /// window's remembered focus decides. Keys on the active window itself are
    /// stranded, not away (the second delta red team's E1): the remembered
    /// element is not consulted, so no popover counts and each surface's
    /// restore lands them. A
    /// context menu opened on a field in a popover lives in a popup of its own,
    /// whose tree ends at the popup's root, so the walk goes on from the field
    /// it was opened on, the way WPF routes the menu's keys. Only a host in
    /// <paramref name="window"/> answers.
    /// </summary>
    internal static EditorInteractionPopoverHost? PopoverHolding(DependencyObject? keys, Window window) =>
        PopoverHolding(keys, window, out _);

    /// <summary><see cref="PopoverHolding(DependencyObject?, Window)"/>, with the
    /// context menu the walk stepped out of on its way to the host, if
    /// any.</summary>
    private static EditorInteractionPopoverHost? PopoverHolding(DependencyObject? keys, Window window, out ContextMenu? menu)
    {
        menu = null;
        if (TheKeysAreAway(keys, window))
        {
            keys = FocusManager.GetFocusedElement(window) as DependencyObject;
        }

        DependencyObject? current = keys;
        while (current is not null)
        {
            if (current is EditorInteractionPopoverHost host)
            {
                if (ReferenceEquals(Window.GetWindow(host), window))
                {
                    return host;
                }

                break;
            }

            if (current is ContextMenu { PlacementTarget: { } target } opened)
            {
                menu ??= opened;
                current = target;
            }
            else
            {
                current = ParentOf(current);
            }
        }

        menu = null;
        return null;
    }

    private static DependencyObject? ParentOf(DependencyObject current) =>
        current is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
            : LogicalTreeHelper.GetParent(current);

    private void Interaction_PopoverFocusRequested(object? sender, EventArgs e)
    {
        if (IsLoaded && _attachedInteraction?.ConsumePopoverFocusRequest() == true)
        {
            QueueInitialFocus();
        }
    }

    private void QueueInitialFocus()
    {
        InitialFocusQueueCountForTests++;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusInitialControl);
    }

    private void FocusInitialControl()
    {
        Button? close = FindDescendant<Button>(
            this,
            button => AutomationProperties.GetAutomationId(button) == "EditorPopoverClose");
        if (close is not null)
        {
            close.Focus();
            Keyboard.Focus(close);
        }
    }

    private void PopoverHost_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || InteractionSession?.IsPopoverOpen != true)
        {
            return;
        }

        InteractionSession.ClosePopoverCommand.Execute(null);
        e.Handled = true;
    }

    private static T? FindDescendant<T>(
        DependencyObject parent,
        Predicate<T> predicate)
        where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T candidate && predicate(candidate))
            {
                return candidate;
            }

            T? nested = FindDescendant(child, predicate);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
