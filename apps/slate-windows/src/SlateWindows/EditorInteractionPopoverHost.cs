// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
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
    private ContextMenu? _menuHoldingTheKeys;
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
            _attachedInteraction.PropertyChanged += Interaction_PropertyChanged;
            ReadTheKeys();
        }
    }

    private void DetachInteraction()
    {
        WatchTheMenu(null);
        if (_attachedInteraction is not null)
        {
            _attachedInteraction.PopoverFocusRequested -= Interaction_PopoverFocusRequested;
            _attachedInteraction.PropertyChanged -= Interaction_PropertyChanged;
            _attachedInteraction.PopoverKeysLeft();
            _attachedInteraction = null;
        }
    }

    private void PopoverHost_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        ReadTheKeys();

    /// <summary>Plan 47 CB-38b (Design 8, Call 6): tells the session whether
    /// the keys are in the popover, by <see cref="PopoverHolding(DependencyObject?, Window)"/>'s walk from
    /// where they are now, so a hovered citation's popover a reader has moved
    /// into is not closed under them by the hover's timer. When the keys leave
    /// while the pointer rests on the popover's box, the timer waits for the
    /// pointer's own leave to start it.</summary>
    private void ReadTheKeys()
    {
        if (_attachedInteraction is not { } session)
        {
            WatchTheMenu(null);
            return;
        }

        ContextMenu? menu = null;
        bool holds = Window.GetWindow(this) is { } window
            && ReferenceEquals(PopoverHolding(Keyboard.FocusedElement as DependencyObject, window, out menu), this);
        WatchTheMenu(holds ? menu : null);
        if (holds)
        {
            session.PopoverKeysEntered();
            return;
        }

        session.PopoverKeysLeft(releaseTimer: !IsMouseOver);
    }

    /// <summary>Red team F3: while the keys are in a context menu opened on one
    /// of this popover's fields, this host's IsKeyboardFocusWithin is false, so
    /// it says nothing when they leave the menu for somewhere outside the
    /// popover. The menu's own says when they leave it, and the keys are read
    /// again once the move has settled. One menu at a time, let go of when the
    /// keys are read anywhere else and when the host unloads.</summary>
    private void WatchTheMenu(ContextMenu? menu)
    {
        if (ReferenceEquals(menu, _menuHoldingTheKeys))
        {
            return;
        }

        if (_menuHoldingTheKeys is not null)
        {
            _menuHoldingTheKeys.IsKeyboardFocusWithinChanged -= Menu_IsKeyboardFocusWithinChanged;
        }

        _menuHoldingTheKeys = menu;
        if (menu is not null)
        {
            menu.IsKeyboardFocusWithinChanged += Menu_IsKeyboardFocusWithinChanged;
        }
    }

    private void Menu_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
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
    /// reads the walk.
    /// </summary>
    internal static bool KeysAreInAnOpenPopover(DependencyObject? keys, Window window) =>
        PopoverHolding(keys, window) is { InteractionSession.IsPopoverOpen: true };

    /// <summary>
    /// Plan 47 CB-38b: the one walk from where the keys are to the editor
    /// popover host that holds them, or null. With the keys on nothing or on
    /// <paramref name="window"/> itself (the window away, or WPF's restore not
    /// run yet at its activation), the window's remembered focus decides. A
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
        if (keys is null || ReferenceEquals(keys, window))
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

    /// <summary>Plan 47 CB-38b (Design 9, Call 8): a preview that resolves to a
    /// card collapses the loading body and puts the card in its place. When the
    /// keys were on the loading body, they land on the card's first stop, the
    /// element that replaced the one the reader was on (AGENTS.md's republish
    /// rule), not on this host, where WPF's own re-evaluation drops them. Keys
    /// anywhere else in the popover stay where they are, and an unavailable
    /// card keeps the loading body, so nothing moves.</summary>
    private void Interaction_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EditorInteractionCoordinator.HasPopoverEmbed)
            || _attachedInteraction is not { HasPopoverEmbed: true })
        {
            return;
        }

        // Red team F4: with the window away the keys are on nothing (or on the
        // window), and the window remembers where they were.
        Window? window = Window.GetWindow(this);
        IInputElement? keys = Keyboard.FocusedElement;
        if ((keys is null || ReferenceEquals(keys, window)) && window is not null)
        {
            keys = FocusManager.GetFocusedElement(window);
        }

        if (keys is not UIElement element || !IsAncestorOf(element))
        {
            return;
        }

        // After the swap's layout (Render) and before WPF re-evaluates the
        // keys on the collapsed body (Input).
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => LandOnTheResolvedCard(element));
    }

    private void LandOnTheResolvedCard(UIElement keysAtTheSwap)
    {
        if (!IsVisible
            || _attachedInteraction is not { HasPopoverEmbed: true }
            || keysAtTheSwap.IsVisible
            || FindDescendant<EditorEmbedPreviewView>(this, preview => preview.IsVisible) is not { } card)
        {
            return;
        }

        UIElement? first = FindDescendant<UIElement>(
            card,
            element => element.Focusable && element.IsVisible && element.IsEnabled && KeyboardNavigation.GetIsTabStop(element));
        IInputElement? keys = Keyboard.FocusedElement;
        if (keys is null || ReferenceEquals(keys, Window.GetWindow(this)))
        {
            // Red team F4: the window is away. Its memory of the keys still
            // names the collapsed body, where its restore on return would fail
            // and leave them on nothing, so the memory moves to the card and
            // the restore lands there.
            DependencyObject? scope = FocusManager.GetFocusScope(keysAtTheSwap);
            if (scope is not null && ReferenceEquals(FocusManager.GetFocusedElement(scope), keysAtTheSwap))
            {
                FocusManager.SetFocusedElement(scope, first ?? card);
            }

            return;
        }

        if (!(ReferenceEquals(keys, keysAtTheSwap) || ReferenceEquals(keys, this)))
        {
            return;
        }

        if (first is not null && SelectorFocus.LandOnStop(first))
        {
            return;
        }

        // A card that offers no stop: the keys go to the card's own view,
        // still inside the popover.
        _ = card.Focus();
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
