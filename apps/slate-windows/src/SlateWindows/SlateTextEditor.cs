// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

namespace SlateWindows;

/// <summary>
/// Keeps AvalonEdit's Document/Value/Text automation contract while making
/// its public peer focus the internal TextArea that owns keyboard input.
/// </summary>
internal sealed class SlateTextEditor : TextEditor
{
    public static readonly DependencyProperty HighlightSessionProperty =
        DependencyProperty.Register(
            nameof(HighlightSession),
            typeof(AvalonDocumentBufferSession),
            typeof(SlateTextEditor),
            new PropertyMetadata(null, HighlightSession_Changed));

    public static readonly DependencyProperty InteractionSessionProperty =
        DependencyProperty.Register(
            nameof(InteractionSession),
            typeof(EditorInteractionCoordinator),
            typeof(SlateTextEditor),
            new PropertyMetadata(null, InteractionSession_Changed));

    public static readonly DependencyProperty SpellingPreferencesProperty =
        DependencyProperty.Register(
            nameof(SpellingPreferences),
            typeof(EditorPreferencesViewModel),
            typeof(SlateTextEditor),
            new PropertyMetadata(null, SpellingPreferences_Changed));

    public static readonly DependencyProperty EditorCaretOffsetProperty =
        DependencyProperty.Register(
            nameof(EditorCaretOffset),
            typeof(int),
            typeof(SlateTextEditor),
            new FrameworkPropertyMetadata(
                0,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                EditorCaretOffset_Changed));

    private AvalonHighlightingCoordinator? _highlighting;
    private AvalonSpellingCoordinator? _spelling;
    private EditorInteractionCoordinator? _attachedInteraction;
    private bool _synchronizingCaretOffset;
    private bool _suppressingCaretPublication;
    private int _caretRestoreGeneration;
    private ModifierKeys _heldModifiers;
    private Window? _controlWindow;

    /// <summary>Plan 47 CB-46 (#2222): an Enter held on the row that opened this note types
    /// nothing here until it is let go.</summary>
    private readonly HeldEnterFence _heldEnter;

    public SlateTextEditor()
    {
        _heldEnter = new HeldEnterFence(this, AimTheEnter);
        Loaded += SlateTextEditor_Loaded;
        Unloaded += SlateTextEditor_Unloaded;
        // DS-1: the view draws the text in the shipped composite family, which is
        // what makes the editor 14/22. AvalonEdit also hands the text area's family
        // to the native IME as a face name, which a pack URI can't be, so the area
        // keeps a font Windows has.
        TextArea.TextView.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Slate.EditorFontFamily");
        TextArea.SetResourceReference(FontFamilyProperty, "Slate.EditorImeFontFamily");
        // #1758: AvalonEdit's default link colour is pure blue, |Lc| 15.6 on
        // the dark editor. A URL is a link, so it takes the link role.
        TextArea.TextView.SetResourceReference(
            ICSharpCode.AvalonEdit.Rendering.TextView.LinkTextForegroundBrushProperty,
            EditorSyntaxPalette.WikilinkBrushKey);
        // #1763: AvalonEdit draws its selection under the text, so it takes the
        // solid pair. The border keeps the current find match apart from the
        // others, whose fill is close to the selection's in both themes.
        TextArea.SetResourceReference(ICSharpCode.AvalonEdit.Editing.TextArea.SelectionBrushProperty, TextBoxSelection.BackgroundBrushKey);
        TextArea.SetResourceReference(ICSharpCode.AvalonEdit.Editing.TextArea.SelectionForegroundProperty, TextBoxSelection.TextBrushKey);
        TextArea.SetResourceReference(ICSharpCode.AvalonEdit.Editing.TextArea.SelectionBorderProperty, TextBoxSelection.EditorBorderPenKey);
        TextArea.Caret.PositionChanged += Caret_PositionChanged;
        AddHandler(TextCompositionManager.PreviewTextInputStartEvent,
            new TextCompositionEventHandler(Composition_Started), handledEventsToo: true);
        AddHandler(TextCompositionManager.TextInputEvent,
            new TextCompositionEventHandler(Composition_Finished), handledEventsToo: true);
        LostKeyboardFocus += Composition_FocusLost;
    }

    public AvalonDocumentBufferSession? HighlightSession
    {
        get => (AvalonDocumentBufferSession?)GetValue(HighlightSessionProperty);
        set => SetValue(HighlightSessionProperty, value);
    }

    public EditorInteractionCoordinator? InteractionSession
    {
        get => (EditorInteractionCoordinator?)GetValue(InteractionSessionProperty);
        set => SetValue(InteractionSessionProperty, value);
    }

    public EditorPreferencesViewModel? SpellingPreferences
    {
        get => (EditorPreferencesViewModel?)GetValue(SpellingPreferencesProperty);
        set => SetValue(SpellingPreferencesProperty, value);
    }

    public int EditorCaretOffset
    {
        get => (int)GetValue(EditorCaretOffsetProperty);
        set => SetValue(EditorCaretOffsetProperty, value);
    }

    internal bool FocusInputOwner() => TextArea.Focus();

    internal AvalonHighlightingCoordinator? HighlightingForCensus => _highlighting;

    internal bool IsComposing { get; private set; }
    internal Action<AutomationEvents>? AutomationEventForCensus { get; set; }

    private void Composition_Started(object sender, TextCompositionEventArgs e)
    {
        IsComposing = true;
        (UIElementAutomationPeer.FromElement(this) as SlateTextEditorAutomationPeer)?.InvalidateSemanticAvailability();
    }

    private void Composition_Finished(object sender, TextCompositionEventArgs e)
    {
        IsComposing = false;
        (UIElementAutomationPeer.FromElement(this) as SlateTextEditorAutomationPeer)?.InvalidateSemanticAvailability();
        _highlighting?.ResumeSemanticPublication();
    }

    private void Composition_FocusLost(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!TextArea.IsKeyboardFocusWithin)
        {
            IsComposing = false;
            (UIElementAutomationPeer.FromElement(this) as SlateTextEditorAutomationPeer)?.InvalidateSemanticAvailability();
            _highlighting?.ResumeSemanticPublication();
        }
    }

    internal void PublishSemanticTextChanged()
    {
        if (UIElementAutomationPeer.FromElement(this) is not SlateTextEditorAutomationPeer peer)
        {
            return;
        }
        peer.PublishSemanticStructureChanged();
        peer.RaiseAutomationEvent(AutomationEvents.TextPatternOnTextChanged);
        AutomationEventForCensus?.Invoke(AutomationEvents.TextPatternOnTextChanged);
        peer.RaiseAutomationEvent(AutomationEvents.TextPatternOnTextSelectionChanged);
        AutomationEventForCensus?.Invoke(AutomationEvents.TextPatternOnTextSelectionChanged);
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new SlateTextEditorAutomationPeer(this);

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        bool documentChanging = e.Property == DocumentProperty;
        if (documentChanging)
        {
            _suppressingCaretPublication = true;
            // #2222: a tab opened in place shows its note in this same editor and the
            // keys never leave. An Enter held in the last document is not the new one's.
            // AvalonEdit's constructor sets the first document, before there is a fence.
            _heldEnter?.TheDocumentChanged();
        }

        try
        {
            base.OnPropertyChanged(e);
        }
        catch
        {
            _suppressingCaretPublication = false;
            throw;
        }

        if (documentChanging || e.Property == HighlightSessionProperty)
        {
            (UIElementAutomationPeer.FromElement(this) as SlateTextEditorAutomationPeer)?.InvalidateSemanticOwner();
        }

        if (documentChanging)
        {
            int generation = ++_caretRestoreGeneration;
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.DataBind,
                new Action(() => RestoreCaretAfterDocumentChange(generation)));
        }

        if (e.Property == DocumentProperty && IsLoaded)
        {
            AttachHighlighting();
            AttachSpelling();
        }
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control
            && TryOffsetAt(e.GetPosition(this), out int offset))
        {
            CaretOffset = offset;
            if (InteractionSession?.ActivateAt(
                    offset,
                    EditorInteractionOrigin.Pointer) == true)
            {
                e.Handled = true;
                return;
            }
        }

        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (TryOffsetAt(e.GetPosition(this), out int offset))
        {
            InteractionSession?.HoverAt(offset);
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        InteractionSession?.ClearCitationHover();
    }
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        _heldModifiers |= ModifierForKey(e.Key);
        // #2222: ahead of every arm, since with Ctrl held a repeat from elsewhere acted on
        // the link or task at the caret.
        if (_heldEnter.Stops(e))
        {
            return;
        }

        ModifierKeys modifiers = Keyboard.Modifiers | _heldModifiers;
        bool controlGesture =
            (modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        bool hasConflictingModifier =
            (modifiers & (ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows))
                != ModifierKeys.None;
        if (controlGesture && !hasConflictingModifier && e.Key == Key.E)
        {
            InteractionSession?.PreviewEmbedAt(CaretOffset);
            e.Handled = true;
            return;
        }

        if (controlGesture
            && !hasConflictingModifier
            && e.Key == Key.Enter
            && InteractionSession?.ActivateAt(
                CaretOffset,
                EditorInteractionOrigin.Keyboard) == true)
        {
            e.Handled = true;
            return;
        }

        if (modifiers == ModifierKeys.None
            && e.Key == Key.Escape
            && InteractionSession?.IsPopoverOpen == true)
        {
            InteractionSession.ClosePopoverCommand.Execute(null);
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        _heldModifiers &= ~ModifierForKey(e.Key);
        HeldKey.Saw(e);
        base.OnPreviewKeyUp(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        ForgetTheHeldKeys();
        base.OnLostKeyboardFocus(e);
    }

    /// <summary>Plan 47 CB-46 (#2222): what an Enter in doubt does once it proves to be a press.
    /// Alone or with Shift it types its line, even if the keys have left. A Windows key changes
    /// nothing there: WPF names it no modifier, so AvalonEdit's Enter types with it down. With Ctrl
    /// it acts on the link or task at the caret it was pressed at, and on none once they have. An
    /// Enter with any other modifier does nothing here.</summary>
    private (Action Act, bool WhenTheKeysLeave)? AimTheEnter()
    {
        ModifierKeys modifiers = Keyboard.Modifiers | _heldModifiers;
        if ((modifiers & ~(ModifierKeys.Shift | ModifierKeys.Windows)) == ModifierKeys.None)
        {
            return (AimTheLine(), true);
        }

        if (modifiers != ModifierKeys.Control
            || Document is not { } document
            || InteractionSession is not { } session)
        {
            return null;
        }

        TextAnchor caret = PlaceIn(document, CaretOffset);
        return (() =>
        {
            if (ReferenceEquals(session, InteractionSession) && ReferenceEquals(document, Document))
            {
                _ = session.ActivateAt(caret.Offset, EditorInteractionOrigin.Keyboard);
            }
        }, false);
    }

    /// <summary>Notes where an Enter was pressed, for a line typed a moment
    /// later. With the caret and the selection as they were, the line is AvalonEdit's own Enter. If
    /// they have moved, it goes where the Enter was pressed, in place of what was selected there,
    /// with the indentation that Enter gives. The document moves the reader's later caret and
    /// selection along with the text they are on. Either way it is one edit, so one undo step, and
    /// the tab counts it as any other.</summary>
    private Action AimTheLine()
    {
        if (Document is not { } document)
        {
            return static () => { };
        }

        TextAnchor caret = PlaceIn(document, CaretOffset);
        (TextAnchor Start, TextAnchor End, string Text)[] pressed =
            [.. SelectedPlaces().Select(place => (
                PlaceIn(document, place.Start), PlaceIn(document, place.End), document.GetText(place.Start, place.End - place.Start)))];
        return () =>
        {
            if (!ReferenceEquals(document, Document))
            {
                return;
            }

            if (CaretOffset == caret.Offset
                && SelectedPlaces().SequenceEqual(pressed.Select(place => (place.Start.Offset, place.End.Offset))))
            {
                TextArea.PerformTextInput("\n");
                return;
            }

            TypeTheLineAt(document, pressed.Length > 0 ? pressed[0].Start : caret, pressed);
        };
    }

    private IEnumerable<(int Start, int End)> SelectedPlaces() =>
        TextArea.Selection.Segments
            .Where(segment => segment.EndOffset > segment.StartOffset)
            .Select(segment => (segment.StartOffset, segment.EndOffset));

    /// <summary>A place that stays ahead of text put in at it: the Enter came first.</summary>
    private static TextAnchor PlaceIn(TextDocument document, int offset)
    {
        TextAnchor anchor = document.CreateAnchor(offset);
        anchor.MovementType = AnchorMovementType.BeforeInsertion;
        anchor.SurviveDeletion = true;
        return anchor;
    }

    private void TypeTheLineAt(
        TextDocument document, TextAnchor place, (TextAnchor Start, TextAnchor End, string Text)[] replaced)
    {
        if (!TextArea.ReadOnlySectionProvider.CanInsert(place.Offset))
        {
            return;
        }

        // A caret at the end of a selection that ends where the line goes stays with it.
        ICSharpCode.AvalonEdit.Editing.Selection later = TextArea.Selection;
        TextAnchor caret = PlaceIn(document, CaretOffset);
        if (later.IsEmpty || later.SurroundingSegment.EndOffset != CaretOffset)
        {
            caret.MovementType = AnchorMovementType.AfterInsertion;
        }

        using (document.RunUpdate())
        {
            for (int index = replaced.Length - 1; index >= 0; index--)
            {
                (TextAnchor start, TextAnchor end, string text) = replaced[index];
                // What was selected may have been replaced since. The new text stays.
                int length = end.Offset - start.Offset;
                if (length == text.Length && document.GetText(start.Offset, length) == text)
                {
                    document.Remove(start.Offset, length);
                }
            }

            int at = place.Offset;
            string newLine = TextUtilities.GetNewLineFromDocument(document, document.GetLineByOffset(at).LineNumber);
            document.Insert(at, newLine);
            TextArea.IndentationStrategy?.IndentLine(document, document.GetLineByOffset(at + newLine.Length));
        }

        // Once the caret has moved, AvalonEdit clears a selection the caret is outside of. UI
        // Automation selects without moving the caret, and the line moved it, so the caret goes to
        // that selection's end, where selecting by key or mouse leaves it.
        ICSharpCode.AvalonEdit.Editing.Selection kept = TextArea.Selection;
        int caretNow = kept.IsEmpty || kept.Contains(caret.Offset) ? caret.Offset : kept.SurroundingSegment.EndOffset;
        if (CaretOffset != caretNow)
        {
            TextArea.Caret.Offset = caretNow;
        }
    }

    private void ForgetTheHeldKeys()
    {
        _heldModifiers = ModifierKeys.None;
        _heldEnter.EndThePress();
    }

    private static ModifierKeys ModifierForKey(Key key) => key switch
    {
        Key.LeftCtrl or Key.RightCtrl => ModifierKeys.Control,
        Key.LeftAlt or Key.RightAlt => ModifierKeys.Alt,
        Key.LeftShift or Key.RightShift => ModifierKeys.Shift,
        Key.LWin or Key.RWin => ModifierKeys.Windows,
        _ => ModifierKeys.None,
    };

    private static void HighlightSession_Changed(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        var editor = (SlateTextEditor)dependencyObject;
        if (eventArgs.OldValue is AvalonDocumentBufferSession previous)
        {
            WeakEventManager<AvalonDocumentBufferSession, EventArgs>.RemoveHandler(previous,
                nameof(AvalonDocumentBufferSession.SemanticReadsResumed), editor.SemanticReads_Resumed);
        }
        if (eventArgs.NewValue is AvalonDocumentBufferSession current)
        {
            WeakEventManager<AvalonDocumentBufferSession, EventArgs>.AddHandler(current,
                nameof(AvalonDocumentBufferSession.SemanticReadsResumed), editor.SemanticReads_Resumed);
        }
        if (editor.IsLoaded)
        {
            editor.AttachHighlighting();
        }
    }

    private void SemanticReads_Resumed(object? sender, EventArgs e) =>
        (UIElementAutomationPeer.FromElement(this) as SlateTextEditorAutomationPeer)?.ResumeSemanticAvailability();

    private static void InteractionSession_Changed(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        var editor = (SlateTextEditor)dependencyObject;
        if (editor.IsLoaded)
        {
            editor.AttachInteractions();
        }
    }

    private static void SpellingPreferences_Changed(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        var editor = (SlateTextEditor)dependencyObject;
        if (editor.IsLoaded)
        {
            editor.AttachSpelling();
        }
    }

    private static void EditorCaretOffset_Changed(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        var editor = (SlateTextEditor)dependencyObject;
        if (editor._synchronizingCaretOffset)
        {
            return;
        }

        int requested = (int)eventArgs.NewValue;
        int clamped = Math.Clamp(requested, 0, editor.Document?.TextLength ?? 0);
        editor._synchronizingCaretOffset = true;
        try
        {
            // Clamp the LIVE caret only — never write the clamp back
            // through the (TwoWay) binding. On a fresh template
            // materialization WPF can transfer this DP BEFORE the
            // Document binding (measured by the W5-3 journey: the
            // parked offset arrived with the default empty document
            // still in place), and the old write-back poisoned the
            // VIEW MODEL with the 0 it clamped to — after which the
            // document-change restore faithfully re-applied the
            // poison over the pending-caret rescue. The document's
            // arrival is the reconciliation seat:
            // RestoreCaretAfterDocumentChange re-reads this DP against
            // the REAL document and writes back then, so a stale
            // out-of-range value still converges — at a moment when
            // "out of range" is a fact rather than a race.
            editor.CaretOffset = clamped;
        }
        finally
        {
            editor._synchronizingCaretOffset = false;
        }
    }

    private void Caret_PositionChanged(object? sender, EventArgs e)
    {
        if (_synchronizingCaretOffset || _suppressingCaretPublication)
        {
            return;
        }

        _synchronizingCaretOffset = true;
        try
        {
            SetCurrentValue(EditorCaretOffsetProperty, CaretOffset);
        }
        finally
        {
            _synchronizingCaretOffset = false;
        }
    }

    private void RestoreCaretAfterDocumentChange(int generation)
    {
        if (generation != _caretRestoreGeneration)
        {
            return;
        }

        _synchronizingCaretOffset = true;
        try
        {
            int requested = EditorCaretOffset;
            int clamped = Math.Clamp(requested, 0, Document?.TextLength ?? 0);
            CaretOffset = clamped;
            if (requested != clamped)
            {
                SetCurrentValue(EditorCaretOffsetProperty, clamped);
            }
        }
        finally
        {
            _synchronizingCaretOffset = false;
            _suppressingCaretPublication = false;
        }
    }

    private void SlateTextEditor_Loaded(object sender, RoutedEventArgs e)
    {
        DetachControlWindow();
        _controlWindow = Window.GetWindow(this);
        if (_controlWindow is not null)
        {
            _controlWindow.Deactivated += ControlWindow_Deactivated;
        }
        AttachHighlighting();
        AttachSpelling();
        AttachInteractions();
    }

    private void SlateTextEditor_Unloaded(object sender, RoutedEventArgs e)
    {
        IsComposing = false;
        ForgetTheHeldKeys();
        DetachControlWindow();
        _highlighting?.Dispose();
        _highlighting = null;
        _spelling?.Dispose();
        _spelling = null;
        DetachInteractions();
    }

    private void ControlWindow_Deactivated(object? sender, EventArgs e) => ForgetTheHeldKeys();

    private void DetachControlWindow()
    {
        if (_controlWindow is not null)
        {
            _controlWindow.Deactivated -= ControlWindow_Deactivated;
            _controlWindow = null;
        }
    }

    private void AttachHighlighting()
    {
        _highlighting?.Dispose();
        _highlighting = null;
        if (HighlightSession is not null && ReferenceEquals(Document, HighlightSession.Document))
        {
            _highlighting = new AvalonHighlightingCoordinator(this, HighlightSession);
        }
    }

    private void AttachSpelling()
    {
        _spelling?.Dispose();
        _spelling = null;
        if (SpellingPreferences is not null && Document is not null)
        {
            _spelling = new AvalonSpellingCoordinator(this, SpellingPreferences);
        }
    }

    private void AttachInteractions()
    {
        DetachInteractions();
        _attachedInteraction = InteractionSession;
        if (_attachedInteraction is null)
        {
            return;
        }

        _attachedInteraction.FocusRequested += Interaction_FocusRequested;
        _attachedInteraction.CaretNavigationRequested += Interaction_CaretNavigationRequested;
        ApplyPendingCaret();
    }

    private void DetachInteractions()
    {
        if (_attachedInteraction is null)
        {
            return;
        }

        _attachedInteraction.FocusRequested -= Interaction_FocusRequested;
        _attachedInteraction.CaretNavigationRequested -= Interaction_CaretNavigationRequested;
        _attachedInteraction = null;
    }

    private void Interaction_FocusRequested(object? sender, EventArgs e) => FocusInputOwner();

    private void Interaction_CaretNavigationRequested(object? sender, EventArgs e) =>
        ApplyPendingCaret();

    private void ApplyPendingCaret()
    {
        if (_attachedInteraction?.TryConsumePendingCaret(out int offset) != true)
        {
            return;
        }

        CaretOffset = Math.Clamp(offset, 0, Document.TextLength);
        ScrollToLine(Document.GetLineByOffset(CaretOffset).LineNumber);
        FocusInputOwner();
    }

    private bool TryOffsetAt(Point point, out int offset)
    {
        TextViewPosition? position = GetPositionFromPoint(point);
        if (position is null)
        {
            offset = 0;
            return false;
        }

        offset = Document.GetOffset(position.Value.Location);
        return true;
    }
}

internal sealed class SlateTextEditorAutomationPeer : TextEditorAutomationPeer
{
    private readonly SlateTextEditor _owner;
    private readonly AutomationPeer _textAreaPeer;
    private EditorSemanticTextProvider? _semanticProvider;
    private AvalonDocumentBufferSession? _semanticSession;
    private int _ownerGeneration;
    private bool _ownerTreeChanged;

    internal SlateTextEditorAutomationPeer(SlateTextEditor owner)
        : base(owner)
    {
        _owner = owner;
        _textAreaPeer = UIElementAutomationPeer.CreatePeerForElement(owner.TextArea)
            ?? throw new InvalidOperationException("AvalonEdit did not create a TextArea automation peer.");
        _textAreaPeer.EventsSource = this;
    }

    protected override bool HasKeyboardFocusCore() =>
        _owner.TextArea.IsKeyboardFocusWithin;

    protected override bool IsKeyboardFocusableCore() =>
        _owner.TextArea.Focusable
        && _owner.TextArea.IsEnabled
        && _owner.TextArea.IsVisible;

    // WB-22 (#1112): the find bar is deliberately NOT a child here. It is a
    // sibling in the tab content (FindInNoteBar), so the Document peer keeps
    // only its link children and its atomic text (w_c_matrix's editor row),
    // and the matches it draws add no element anywhere in the tree.
    protected override List<AutomationPeer>? GetChildrenCore() =>
        (GetPattern(PatternInterface.Text) as EditorSemanticTextProvider)?.Links.RootChildren();

    internal AutomationPeer ChildPeerFromProvider(IRawElementProviderSimple child) => PeerFromProvider(child);

    internal void InvalidateSemanticAvailability()
    {
        // The tree resets the root itself, with the link peers a client has
        // enumerated; without a provider there is only the root to reset.
        if (_semanticProvider is { } provider) { provider.Links.InvalidateChildren(); }
        else { WpfEditorPeerConnection.InvalidateChildren(this); }
    }

    internal void ResumeSemanticAvailability() => _semanticProvider?.Links.InvalidateUnavailableChildren();

    internal void InvalidateSemanticOwner()
    {
        _ownerTreeChanged |= _semanticProvider?.Links.WasExposed == true;
        InvalidateSemanticAvailability();
        int generation = ++_ownerGeneration;
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            if (generation == _ownerGeneration && _ownerTreeChanged) { PublishSemanticStructureChanged(); }
        }));
    }

    internal void PublishSemanticStructureChanged()
    {
        if (!_ownerTreeChanged && _semanticProvider?.Links.WasExposed != true) { return; }
        _ownerTreeChanged = false;
        InvalidateSemanticAvailability();
        if (AutomationPeer.ListenerExists(AutomationEvents.StructureChanged)
            && ProviderFromPeer(this) is IRawElementProviderFragment fragment)
        {
            AutomationInteropProvider.RaiseStructureChangedEvent((IRawElementProviderSimple)fragment,
                new StructureChangedEventArgs(StructureChangeType.ChildrenInvalidated, fragment.GetRuntimeId()));
        }
        _owner.AutomationEventForCensus?.Invoke(AutomationEvents.StructureChanged);
    }

    public override object? GetPattern(PatternInterface patternInterface)
    {
        if (patternInterface == PatternInterface.Text)
        {
            if (_owner.HighlightSession is { } session && ReferenceEquals(_owner.Document, session.Document)
                && base.GetPattern(patternInterface) is ITextProvider provider)
            {
                if (!ReferenceEquals(session, _semanticSession))
                {
                    WpfEditorPeerConnection.InvalidateChildren(this);
                    _semanticSession = session;
                    _semanticProvider = new EditorSemanticTextProvider(provider, _owner, session, this, () => ProviderFromPeer(this));
                }
                return _semanticProvider;
            }
            return base.GetPattern(patternInterface);
        }
        else if (patternInterface == PatternInterface.Scroll
            && _owner.Template?.FindName("PART_ScrollViewer", _owner)
                is System.Windows.Controls.ScrollViewer scrollViewer)
        {
            AutomationPeer? scrollPeer = UIElementAutomationPeer.CreatePeerForElement(scrollViewer);
            if (scrollPeer is not null)
            {
                scrollPeer.EventsSource = this;
            }
        }

        return base.GetPattern(patternInterface);
    }

    protected override void SetFocusCore()
    {
        if (!_owner.FocusInputOwner())
        {
            throw new InvalidOperationException("The editor TextArea could not receive keyboard focus.");
        }
    }
}
