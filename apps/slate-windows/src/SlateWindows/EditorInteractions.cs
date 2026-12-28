// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using Svg;
using Svg.Model;
using Svg.Model.Services;
using Svg.Skia;
using uniffi.slate_uniffi;

namespace SlateWindows;

internal sealed record EditorNavigationRequest(
    string Path,
    LinkAnchor? Anchor,
    string? ResolvedAnchorText,
    bool OpenInNewTab = false);

internal enum EditorInteractionOrigin
{
    Pointer,
    Keyboard,
}

internal enum EditorInteractionWorkerKind
{
    Math,
    Artifact,
    Citation,
    /// <summary>The embed preview resolve (W7-7 R-8): a fault injected
    /// here is the resolver throwing.</summary>
    EmbedPreview,
    /// <summary>Plan 47 CB-38c: Open source's and Jump to source's check of
    /// their target; a fault injected here is the check throwing.</summary>
    SourceCheck,
}

internal sealed class EditorPreferencesViewModel : BindableBase, IDisposable
{
    internal const double ActualFontSize = 14;
    internal const double MinimumFontSize = 8;
    internal const double MaximumFontSize = 40;

    private readonly Action<A11yEvent> _announce;
    private readonly IEditorSpellingService _spellingService;
    private readonly AppPreferencesStore? _preferencesStore;
    private readonly TextScaleService? _textScale;
    private double _fontSize = ActualFontSize;
    private bool _isSpellCheckEnabled;
    private bool _openReadingLinksInNewTab;
    private string _codePreambleVerbosity = "preambleOnly";

    /// <summary>The mac CodeVerbosity vocabulary: storage keys and the
    /// display names the canonical announcement speaks. WB-21 (RD6, #1389)
    /// removed "preambleFirstLine" and "preambleAllTokens" while rendering
    /// never read them; WB-21b (#1526) brings them back, rendered by core's
    /// <c>CodeBlockPreambleWithVerbosity</c>.</summary>
    internal static readonly IReadOnlyDictionary<string, string> CodeVerbosityNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["preambleOnly"] = "Preamble only",
            ["preambleFirstLine"] = "Preamble + first line",
            ["preambleAllTokens"] = "Preamble + all tokens",
        };

    /// <summary>W3-2 MathPrefs vocabulary — storage keys and the
    /// enum-verbatim names the canonical announcements speak (mac
    /// Settings parity). #1056: SimpleSpeak replaced MathSpeak, which
    /// MathCAT never implemented; a stored "mathSpeak" migrates to
    /// ClearSpeak in AppPreferencesStore.</summary>
    internal static readonly IReadOnlyDictionary<string, string> MathSpeechStyleNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["clearSpeak"] = "ClearSpeak",
            ["simpleSpeak"] = "SimpleSpeak",
        };

    internal static readonly IReadOnlyDictionary<string, string> MathVerbosityNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["terse"] = "Terse",
            ["medium"] = "Medium",
            ["verbose"] = "Verbose",
        };

    internal static readonly IReadOnlyDictionary<string, string> MathBrailleCodeNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["nemeth"] = "Nemeth",
            ["ueb"] = "UEB",
        };

    private string _mathSpeechStyle = "clearSpeak";
    private string _mathVerbosity = "medium";
    private string _mathBrailleCode = "nemeth";

    /// <summary>WB-21b (#1526): raised after the code preamble verbosity
    /// changes; the workspace re-projects every open reading view.</summary>
    internal event Action? CodePreambleVerbosityChanged;

    /// <summary>WB-21b (#1526): the verbosity in core's shape, read by each
    /// reading build. (Qualified: the string property of the same name
    /// shadows the type inside this class.)</summary>
    internal uniffi.slate_uniffi.CodePreambleVerbosity CurrentCodePreambleVerbosity =>
        _codePreambleVerbosity switch
        {
            "preambleFirstLine" => uniffi.slate_uniffi.CodePreambleVerbosity.FirstLine,
            "preambleAllTokens" => uniffi.slate_uniffi.CodePreambleVerbosity.AllTokens,
            _ => uniffi.slate_uniffi.CodePreambleVerbosity.PreambleOnly,
        };

    /// <summary>Raised after any math preference changes, carrying the
    /// full FFI prefs — the workspace pushes them to the session and
    /// re-projects reading views.</summary>
    public event Action<MathPrefs>? MathPrefsChanged;

    /// <summary>The current prefs in FFI shape (applied to the session
    /// at workspace construction and on every change).</summary>
    public MathPrefs CurrentMathPrefs => new(
        _mathSpeechStyle == "simpleSpeak"
            ? MathSpeechStyle.SimpleSpeak
            : MathSpeechStyle.ClearSpeak,
        _mathVerbosity switch
        {
            "terse" => MathVerbosity.Terse,
            "verbose" => MathVerbosity.Verbose,
            _ => MathVerbosity.Medium,
        },
        _mathBrailleCode == "ueb" ? BrailleCode.Ueb : BrailleCode.Nemeth);

    public EditorPreferencesViewModel(
        Action<A11yEvent>? announce = null,
        IEditorSpellingService? spellingService = null,
        AppPreferencesStore? preferencesStore = null)
    {
        _announce = announce ?? (_ => { });
        _preferencesStore = preferencesStore;
        _textScale = TextScaleService.Current;
        if (_textScale is not null)
        {
            _textScale.Changed += OnTextScaleChanged;
        }

        // No store (tab-owned instances in tests) = the same default a
        // fresh install decodes to.
        AppPreferencesState? loaded = preferencesStore?.Load();
        _openReadingLinksInNewTab = loaded?.ReadingLinksOpenInNewTab ?? true;
        // Null-safe on purpose: the store normalizes, but version-skewed
        // or hand-edited files must degrade to the default, never throw
        // out of workspace initialization.
        _codePreambleVerbosity =
            loaded?.CodePreambleVerbosity is string verbosity
            && CodeVerbosityNames.ContainsKey(verbosity)
                ? verbosity
                : "preambleOnly";
        // WB-21 (RD6, #1389): a stored key the vocabulary does not hold (a
        // hand edit, or a newer build's mode) is rewritten as the fallback,
        // silently, so the file agrees with the checked item and nothing
        // revives a mode the reader never saw checked.
        if (loaded?.CodePreambleVerbosity is string stored
            && !string.Equals(stored, _codePreambleVerbosity, StringComparison.Ordinal))
        {
            Persist(state => state with { CodePreambleVerbosity = _codePreambleVerbosity });
        }
        // A legacy "mathSpeak" never arrives here as active: the store
        // migrates it to "clearSpeak" (#1056), and an unknown key falls
        // to the default like every other field.
        _mathSpeechStyle =
            loaded?.MathSpeechStyle is string speechStyle
            && MathSpeechStyleNames.ContainsKey(speechStyle)
                ? speechStyle
                : "clearSpeak";
        _mathVerbosity =
            loaded?.MathVerbosity is string mathVerbosity
            && MathVerbosityNames.ContainsKey(mathVerbosity)
                ? mathVerbosity
                : "medium";
        _mathBrailleCode =
            loaded?.MathBrailleCode is string brailleCode
            && MathBrailleCodeNames.ContainsKey(brailleCode)
                ? brailleCode
                : "nemeth";
        SetMathSpeechStyleCommand = new RelayCommand(
            parameter => SetMathPreference(
                parameter,
                MathSpeechStyleNames,
                ref _mathSpeechStyle,
                nameof(IsMathSpeechClearSpeak),
                nameof(IsMathSpeechSimpleSpeak),
                display => new A11yEvent.MathSpeechStyle(display),
                value => Persist(state => state with { MathSpeechStyle = value })),
            _ => true);
        SetMathVerbosityCommand = new RelayCommand(
            parameter => SetMathPreference(
                parameter,
                MathVerbosityNames,
                ref _mathVerbosity,
                nameof(IsMathVerbosityTerse),
                nameof(IsMathVerbosityMedium),
                display => new A11yEvent.MathVerbosity(display),
                value => Persist(state => state with { MathVerbosity = value }),
                nameof(IsMathVerbosityVerbose)),
            _ => true);
        SetMathBrailleCodeCommand = new RelayCommand(
            parameter => SetMathPreference(
                parameter,
                MathBrailleCodeNames,
                ref _mathBrailleCode,
                nameof(IsMathBrailleNemeth),
                nameof(IsMathBrailleUeb),
                display => new A11yEvent.MathBrailleCode(display),
                value => Persist(state => state with { MathBrailleCode = value })),
            _ => true);
        SetCodePreambleVerbosityCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is not string key
                    || !CodeVerbosityNames.TryGetValue(key, out string? display))
                {
                    return;
                }
                if (string.Equals(_codePreambleVerbosity, key, StringComparison.Ordinal))
                {
                    // m1: the re-selected item re-asserts its check.
                    RaiseCheckGroup(
                        nameof(IsCodeVerbosityPreambleOnly),
                        nameof(IsCodeVerbosityFirstLine),
                        nameof(IsCodeVerbosityAllTokens));
                    return;
                }
                ApplyCodePreambleVerbosity(
                    key, () => _announce(new A11yEvent.CodePreambleVerbosity(display)));
            },
            _ => true);

        _spellingService = spellingService ?? WindowsEditorSpellingService.CreateForCurrentUser();
        ActualSizeCommand = new RelayCommand(
            _ =>
            {
                if (FontSize == ActualFontSize)
                {
                    _announce(new A11yEvent.HostComposed(
                        $"Editor text size already {ActualFontSize:0} points.",
                        A11yPriority.Medium));
                }
                else
                {
                    FontSize = ActualFontSize;
                }
            },
            _ => true);
        ToggleSpellCheckCommand = new RelayCommand(
            _ =>
            {
                if (!_spellingService.IsAvailable)
                {
                    IsSpellCheckEnabled = false;
                    _announce(new A11yEvent.HostComposed(
                        "Windows spell checking is unavailable.",
                        A11yPriority.High));
                    return;
                }

                IsSpellCheckEnabled = !IsSpellCheckEnabled;
                _announce(new A11yEvent.SpellCheckToggled(IsSpellCheckEnabled));
            },
            _ => true);
        ToggleReadingLinkTargetCommand = new RelayCommand(
            _ =>
            {
                OpenReadingLinksInNewTab = !OpenReadingLinksInNewTab;
                _announce(new A11yEvent.HostComposed(
                    OpenReadingLinksInNewTab
                        ? "Reading links open in a new tab."
                        : "Reading links open in the current tab.",
                    A11yPriority.Medium));
            },
            _ => true);
        _historyShowChangesSinceOpen = loaded?.HistoryShowChangesSinceOpen ?? false;
        ToggleHistoryChangesSinceOpenCommand = new RelayCommand(
            _ =>
            {
                HistoryShowChangesSinceOpen = !HistoryShowChangesSinceOpen;
                // W0.5-3 residue: the menu-toggle announce family (the
                // reading-link precedent).
                _announce(new A11yEvent.HostComposed(
                    HistoryShowChangesSinceOpen
                        ? "Changes since last open shown in History."
                        : "Changes since last open hidden.",
                    A11yPriority.Medium));
            },
            _ => true);
        ZoomInCommand = new RelayCommand(
            _ => FontSize = Math.Min(MaximumFontSize, FontSize + 1),
            _ => FontSize < MaximumFontSize);
        ZoomOutCommand = new RelayCommand(
            _ => FontSize = Math.Max(MinimumFontSize, FontSize - 1),
            _ => FontSize > MinimumFontSize);
    }

    /// <summary>DS-5: what's drawn. <see cref="FontSize"/> stays the size the reader
    /// chose, in points, with its bounds and its sentence.</summary>
    public double EffectiveFontSize => _fontSize * TextScaleService.CurrentFactor;

    public double FontSize
    {
        get => _fontSize;
        set
        {
            double clamped = Math.Clamp(value, MinimumFontSize, MaximumFontSize);
            if (SetField(ref _fontSize, clamped))
            {
                OnPropertyChanged(nameof(EffectiveFontSize));
                ((RelayCommand)ZoomInCommand).RaiseCanExecuteChanged();
                ((RelayCommand)ZoomOutCommand).RaiseCanExecuteChanged();
                _announce(new A11yEvent.HostComposed(
                    $"Editor text size {clamped:0} points.",
                    A11yPriority.Medium));
            }
        }
    }

    public bool IsSpellCheckEnabled
    {
        get => _isSpellCheckEnabled;
        set => SetField(ref _isSpellCheckEnabled, value);
    }

    /// <summary>
    /// Reading-view link activations open in a new tab when true (the
    /// default — owner call 2026-07-25, diverging from mac's
    /// current-tab-with-⌘-click; gap G22). The editor's own navigation
    /// is untouched either way.
    /// </summary>
    private bool _historyShowChangesSinceOpen;

    /// <summary>W4-7 (#739, contract H8): the changes-since-last-open
    /// opt-in — a HOST preference (mac Settings ▸ History), default
    /// off; takes effect at the next note activation. The workspace
    /// mirrors changes into the history document.</summary>
    public System.Windows.Input.ICommand ToggleHistoryChangesSinceOpenCommand { get; }

    public bool HistoryShowChangesSinceOpen
    {
        get => _historyShowChangesSinceOpen;
        set
        {
            if (!SetField(ref _historyShowChangesSinceOpen, value))
            {
                return;
            }
            HistoryShowChangesSinceOpenChanged?.Invoke(value);
            if (_preferencesStore is not { } store)
            {
                return;
            }
            try
            {
                store.Save(store.Load() with { HistoryShowChangesSinceOpen = value });
            }
            catch (IOException exception)
            {
                HostLog.Write(HostDiagnosticEvent.AppPreferencesPersistFailed, exception);
            }
            catch (UnauthorizedAccessException exception)
            {
                HostLog.Write(HostDiagnosticEvent.AppPreferencesPersistFailed, exception);
            }
        }
    }

    /// <summary>The workspace subscribes to mirror the live value into
    /// the history document (contract H8).</summary>
    internal event Action<bool>? HistoryShowChangesSinceOpenChanged;

    public bool OpenReadingLinksInNewTab
    {
        get => _openReadingLinksInNewTab;
        set
        {
            if (!SetField(ref _openReadingLinksInNewTab, value))
            {
                return;
            }

            if (_preferencesStore is not { } store)
            {
                return;
            }

            try
            {
                store.Save(store.Load() with { ReadingLinksOpenInNewTab = value });
            }
            catch (IOException exception)
            {
                HostLog.Write(HostDiagnosticEvent.AppPreferencesPersistFailed, exception);
            }
            catch (UnauthorizedAccessException exception)
            {
                HostLog.Write(HostDiagnosticEvent.AppPreferencesPersistFailed, exception);
            }
        }
    }

    /// <summary>
    /// W3-4 CodePrefs parity — parity with mac's SHIPPED behavior: the
    /// verbosity is persisted and its change announced through the
    /// canonical vocabulary. Since WB-21b (#1526) the reading view's code
    /// names speak it (core's <c>CodeBlockPreambleWithVerbosity</c>), and a
    /// change re-projects every open reading view.
    /// </summary>
    public string CodePreambleVerbosity
    {
        get => _codePreambleVerbosity;
        set => ApplyCodePreambleVerbosity(value, announce: null);
    }

    /// <summary>The math setters' order (persist, announce, then tell the
    /// workspace): the setting line is spoken before anything the
    /// re-projection says, and a throwing handler leaves the change
    /// persisted. A key the vocabulary lacks, or the current one, changes
    /// nothing and raises nothing. The command passes its announcement in,
    /// so the event is still constructed where contract 38's ledger records
    /// it (the constructor's command).</summary>
    private void ApplyCodePreambleVerbosity(string value, Action? announce)
    {
        if (!CodeVerbosityNames.ContainsKey(value)
            || !SetField(ref _codePreambleVerbosity, value))
        {
            return;
        }
        OnPropertyChanged(nameof(IsCodeVerbosityPreambleOnly));
        OnPropertyChanged(nameof(IsCodeVerbosityFirstLine));
        OnPropertyChanged(nameof(IsCodeVerbosityAllTokens));
        Persist(state => state with { CodePreambleVerbosity = value });
        announce?.Invoke();
        CodePreambleVerbosityChanged?.Invoke();
    }

    /// <summary>The notifications of one radio group's check items, raised
    /// together — on a change and on a re-selection alike (m1).</summary>
    private void RaiseCheckGroup(params string?[] names)
    {
        foreach (string? name in names)
        {
            if (name is not null)
            {
                OnPropertyChanged(name);
            }
        }
    }

    private void SetMathPreference(
        object? parameter,
        IReadOnlyDictionary<string, string> names,
        ref string field,
        string boolA,
        string boolB,
        Func<string, A11yEvent> announcement,
        Action<string> persist,
        string? boolC = null)
    {
        if (parameter is not string key || !names.TryGetValue(key, out string? display))
        {
            return;
        }
        if (string.Equals(field, key, StringComparison.Ordinal))
        {
            // m1 (§C-unit's minors, fixed 2026-09-03): the group's items
            // are CHECK items (WPF has no radio menu item) bound OneWay.
            // A click on the already-selected item toggles its IsChecked
            // to false locally before the command runs; with the value
            // unchanged nothing re-pushed the binding and the selected
            // item read unchecked. Re-raising the group's notifications
            // re-asserts the selection — nothing is persisted or spoken,
            // because nothing changed.
            RaiseCheckGroup(boolA, boolB, boolC);
            return;
        }
        field = key;
        RaiseCheckGroup(boolA, boolB, boolC);
        persist(key);
        _announce(announcement(display));
        MathPrefsChanged?.Invoke(CurrentMathPrefs);
    }

    private void Persist(Func<AppPreferencesState, AppPreferencesState> update)
    {
        if (_preferencesStore is not { } store)
        {
            return;
        }
        try
        {
            store.Save(update(store.Load()));
        }
        catch (IOException exception)
        {
            HostLog.Write(HostDiagnosticEvent.AppPreferencesPersistFailed, exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            HostLog.Write(HostDiagnosticEvent.AppPreferencesPersistFailed, exception);
        }
    }

    public bool IsMathSpeechClearSpeak => _mathSpeechStyle == "clearSpeak";

    public bool IsMathSpeechSimpleSpeak => _mathSpeechStyle == "simpleSpeak";

    public bool IsMathVerbosityTerse => _mathVerbosity == "terse";

    public bool IsMathVerbosityMedium => _mathVerbosity == "medium";

    public bool IsMathVerbosityVerbose => _mathVerbosity == "verbose";

    public bool IsMathBrailleNemeth => _mathBrailleCode == "nemeth";

    public bool IsMathBrailleUeb => _mathBrailleCode == "ueb";

    public bool IsCodeVerbosityPreambleOnly =>
        _codePreambleVerbosity == "preambleOnly";

    public bool IsCodeVerbosityFirstLine =>
        _codePreambleVerbosity == "preambleFirstLine";

    public bool IsCodeVerbosityAllTokens =>
        _codePreambleVerbosity == "preambleAllTokens";

    public ICommand ActualSizeCommand { get; }
    public ICommand ToggleSpellCheckCommand { get; }
    public ICommand ToggleReadingLinkTargetCommand { get; }
    public ICommand SetCodePreambleVerbosityCommand { get; }
    public ICommand SetMathSpeechStyleCommand { get; }
    public ICommand SetMathVerbosityCommand { get; }
    public ICommand SetMathBrailleCodeCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }

    internal IEditorSpellingService SpellingService => _spellingService;

    private void OnTextScaleChanged() => OnPropertyChanged(nameof(EffectiveFontSize));

    public void Dispose()
    {
        if (_textScale is not null)
        {
            _textScale.Changed -= OnTextScaleChanged;
        }

        _spellingService.Dispose();
    }
}

/// <summary>
/// Discrete semantic actions for one Avalon editor. Classification, link
/// resolution, citations, embeds, tasks, and math-region boundaries all come
/// from slate-core. C# only maps those records to native input and popover UI.
/// </summary>
internal sealed class EditorInteractionCoordinator : BindableBase, IDisposable
{
    private const int MaximumBackgroundRefreshAttempts = 3;
    private static readonly TimeSpan BackgroundRefreshRetryDelay =
        TimeSpan.FromMilliseconds(100);
    private readonly VaultSession _session;
    private readonly WorkspaceTabViewModel _tab;
    private readonly Action<EditorNavigationRequest> _navigate;
    private readonly Func<string, bool> _openExternal;
    internal bool IsDisposed => _disposed;
    private readonly Action<string> _activateTag;
    private readonly Action<A11yEvent> _announce;
    private readonly Func<EditorInteractionWorkerKind, Exception?>? _backgroundFaultForTests;
    private bool _disposed;
    private bool _isPopoverOpen;
    private string _popoverTitle = string.Empty;
    private string _popoverBody = string.Empty;
    private string _popoverAutomationName = string.Empty;
    private ImageSource? _popoverImage;
    private string? _popoverSourcePath;
    private int? _hoveredCitationByteOffset;
    private uint? _pendingHoveredCitationByteOffset;
    private int? _pendingHoverUtf16;
    private int? _pendingCaretUtf16;
    private IReadOnlyList<EditorInteractionRange> _mathRanges = [];
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly object _mathRefreshGate = new();
    private CancellationTokenSource? _mathRefreshDelay;
    private bool _mathWorkerRunning;
    private bool _mathRerunPending;
    private bool _mathLoadRequestedByUser;
    private int _mathRefreshGeneration;
    private long _mathRangesRevision = -1;
    private bool _popoverFocusPending;
    private int _focusRequestGeneration;
    // W7-7 PR 7 (codex AR-18 review round 2, finding 4): the background
    // workers in flight. A rescan invalidates these caches (their reloads
    // are workers), and the close drains them before the session goes.

    private readonly object _artifactCacheGate = new();
    private bool _artifactCacheLoading;
    private bool _artifactCacheRerunPending;
    private bool _artifactLoadRequestedByUser;
    private int _artifactCacheGeneration;
    private ulong _artifactCacheSessionGeneration;
    private bool _artifactCacheSourceCurrent;
    private string? _artifactCachePath;
    private string? _artifactCacheHash;
    private string? _citationCachePath;
    private string? _citationCacheHash;
    private bool _citationCacheLoading;
    private bool _citationCacheRerunPending;
    private bool _citationLoadRequestedByUser;
    private int _citationCacheGeneration;
    private ulong _citationCacheSessionGeneration;
    private bool _citationCacheSourceCurrent;
    private Dictionary<(uint Start, uint End, bool Embed), OutgoingLink> _linksBySpan = [];
    private Dictionary<uint, CitationPreview> _citationsByOffset = [];
    private Dictionary<uint, TaskItem> _tasksByLine = [];
    private TaskItem[] _tasksByCheckbox = [];
    private long _artifactCacheLoadCountForTests;
    private long _citationCacheLoadCountForTests;
    private int _embedGeneration;
    private CoreRequestCancellation? _embedResolve;
    private int _embedResolvesCancelledForTests;
    private EditorEmbedPreviewNode? _popoverEmbedRoot;
    private string? _embedRequestKey;
    private string? _activeEmbedRequestKey;
    private int _pendingEmbedPreviewGeneration;
    private PendingEmbedPreview? _pendingEmbedPreview;
    private readonly DispatcherTimer _citationCloseTimer;
    private bool _popoverHoldsTheKeys;
    // #2129: set while OpenTheCheckedTarget opens a checked target with the
    // popover still open; AnswerTheSourceCheck drops an answer meanwhile.
    private bool _openingSource;

    public EditorInteractionCoordinator(
        VaultSession session,
        WorkspaceTabViewModel tab,
        Action<EditorNavigationRequest>? navigate = null,
        Action<string>? activateTag = null,
        Action<A11yEvent>? announce = null,
        bool startBackgroundWork = true,
        Func<EditorInteractionWorkerKind, Exception?>? backgroundFaultForTests = null,
        Func<string, bool>? openExternalForTests = null)
    {
        _session = session;
        _tab = tab;
        _navigate = navigate ?? (_ => { });
        _openExternal = openExternalForTests ?? Reading.ReadingActivation.OpenWithShell;
        _activateTag = activateTag ?? (_ => { });
        _announce = announce ?? (_ => { });
        _backgroundFaultForTests = backgroundFaultForTests;
        _citationCloseTimer = new DispatcherTimer(
            DispatcherPriority.Background,
            _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _citationCloseTimer.Tick += CitationCloseTimer_Tick;
        // CB-22 (#1661, CD14): both act at the editor's caret, so both are
        // unavailable while the editor is hidden (reading mode). The tab
        // says when that changes (EditorSurfaceChanged).
        ActivateAtCaretCommand = new RelayCommand(
            _ => ActivateAt(_tab.EditorCaretOffset, EditorInteractionOrigin.Keyboard),
            _ => _tab.IsEditorVisible);
        PreviewEmbedCommand = new RelayCommand(
            _ => PreviewEmbedAt(_tab.EditorCaretOffset),
            _ => _tab.IsEditorVisible);
        ClosePopoverCommand = new RelayCommand(
            _ => ClosePopover(requestFocus: true),
            _ => IsPopoverOpen);
        OpenPopoverSourceCommand = new RelayCommand(
            _ => OpenPopoverSource(),
            _ => IsPopoverOpen && !string.IsNullOrWhiteSpace(PopoverSourcePath));
        _tab.EditorSession!.HighlightInvalidated += EditorSession_HighlightInvalidated;
        if (startBackgroundWork)
        {
            QueueMathRefresh(TimeSpan.Zero);
            QueueArtifactCacheRefresh();
            QueueCitationCacheRefresh();
        }
    }

    public event EventHandler? FocusRequested;
    public event EventHandler? CaretNavigationRequested;
    public event EventHandler? PopoverFocusRequested;

    public bool IsPopoverOpen
    {
        get => _isPopoverOpen;
        set
        {
            if (SetField(ref _isPopoverOpen, value))
            {
                if (!value)
                {
                    _hoveredCitationByteOffset = null;
                    _popoverHoldsTheKeys = false;
                    _presentation = null;
                    _followOpening = null;
                    _whenTheKeysLeave = null;
                    _pendingTurn = null;
                    _unprovedFollow = null;
                    _contentHoldsTheKeys = false;
                    // The request's link and place (the note's whole text) are
                    // not kept past the popover they were asked for.
                    _requestLink = null;
                    _requestPlace = null;
                    RetireEmbedRequest();
                    _popoverFocusPending = false;
                    PopoverEmbedRoot = null;
                }

                ((RelayCommand)ClosePopoverCommand).RaiseCanExecuteChanged();
                ((RelayCommand)OpenPopoverSourceCommand).RaiseCanExecuteChanged();
            }
        }
    }

    public string PopoverTitle
    {
        get => _popoverTitle;
        private set => SetField(ref _popoverTitle, value);
    }

    public string PopoverBody
    {
        get => _popoverBody;
        private set => SetField(ref _popoverBody, value);
    }

    public string PopoverAutomationName
    {
        get => _popoverAutomationName;
        private set => SetField(ref _popoverAutomationName, value);
    }

    public ImageSource? PopoverImage
    {
        get => _popoverImage;
        private set
        {
            if (SetField(ref _popoverImage, value))
            {
                OnPropertyChanged(nameof(HasPopoverImage));
            }
        }
    }

    public bool HasPopoverImage => PopoverImage is not null;

    public EditorEmbedPreviewNode? PopoverEmbedRoot
    {
        get => _popoverEmbedRoot;
        private set
        {
            if (SetField(ref _popoverEmbedRoot, value))
            {
                OnPropertyChanged(nameof(HasPopoverEmbed));
            }
        }
    }

    public bool HasPopoverEmbed => PopoverEmbedRoot is not null;

    public string? PopoverSourcePath
    {
        get => _popoverSourcePath;
        private set
        {
            if (SetField(ref _popoverSourcePath, value))
            {
                OnPropertyChanged(nameof(CanOpenPopoverSource));
                ((RelayCommand)OpenPopoverSourceCommand).RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanOpenPopoverSource => !string.IsNullOrWhiteSpace(PopoverSourcePath);

    public ICommand ActivateAtCaretCommand { get; }
    public ICommand PreviewEmbedCommand { get; }
    public ICommand ClosePopoverCommand { get; }
    public ICommand OpenPopoverSourceCommand { get; }

    private long _mathRangeRefreshCountForTests;
    internal long MathRangeRefreshCountForTests =>
        Interlocked.Read(ref _mathRangeRefreshCountForTests);

    /// <summary>#1152: true when no math refresh is pending, running, or
    /// queued to re-run. A test that reasons about
    /// <see cref="MathRangeRefreshCountForTests"/> must establish this
    /// (together with <see cref="MathRangesCurrentForTests"/>) BEFORE it
    /// samples or asserts — the worker is asynchronous, and a count read
    /// while it is in flight asserts a race, not a property.</summary>
    internal bool MathRefreshIdleForTests
    {
        get
        {
            lock (_mathRefreshGate)
            {
                return _mathRefreshDelay is null && !_mathWorkerRunning && !_mathRerunPending;
            }
        }
    }

    /// <summary>#1152: true once the published math ranges match the
    /// editor session's current revision — the worker publishes through
    /// the dispatcher, so "idle" alone can precede the publication landing.
    /// Dispatcher-thread read, like every other math-range accessor.</summary>
    internal bool MathRangesCurrentForTests =>
        _tab.EditorSession is { } session && _mathRangesRevision == session.Revision;
    /// <summary>W7-7 PR 7 (round 28): whether the published link and task
    /// cache still claims to describe the saved note — false once an
    /// external-state invalidation dropped it.</summary>
    internal bool ArtifactCacheSourceCurrentForTests
    {
        get
        {
            lock (_artifactCacheGate)
            {
                return _artifactCacheSourceCurrent;
            }
        }
    }

    /// <summary>W7-7 PR 7 (round 29): the link and task cache's generation —
    /// every external-state invalidation advances it, so a fact tells a
    /// dropped cache from a surviving one even after a fresh cache has been
    /// republished for the new vault state.</summary>
    internal int ArtifactCacheGenerationForTests
    {
        get
        {
            lock (_artifactCacheGate)
            {
                return _artifactCacheGeneration;
            }
        }
    }

    internal long ArtifactCacheLoadCountForTests =>
        Interlocked.Read(ref _artifactCacheLoadCountForTests);
    internal long CitationCacheLoadCountForTests =>
        Interlocked.Read(ref _citationCacheLoadCountForTests);
    internal bool HasPendingCitationInteractionForTests =>
        _pendingHoverUtf16 is not null
        || _pendingHoveredCitationByteOffset is not null;
    internal bool ArtifactCacheLoadingForTests
    {
        get
        {
            lock (_artifactCacheGate)
            {
                return _artifactCacheLoading;
            }
        }
    }

    public bool ActivateAt(
        int utf16Offset,
        EditorInteractionOrigin origin = EditorInteractionOrigin.Keyboard)
    {
        ThrowIfDisposed();
        if (EditorHidden)
        {
            // The press is taken and nothing more is to be done: a key that
            // raced the switch is not handed on to the hidden editor.
            return true;
        }
        if (_tab.IsDirty && CachedTaskAt(utf16Offset, origin) is not null)
        {
            _announce(new A11yEvent.TaskToggleUnsaved(Path.GetFileName(_tab.Path)));
            return true;
        }
        if (_tab.IsDirty
            && TryGetActionableSpan(
                utf16Offset,
                includeRightEdge: origin is EditorInteractionOrigin.Keyboard,
                out EditorSemanticSpan? dirtySpan)
            && dirtySpan is
            {
                Kind: EditorSpanKind.Wikilink
                    or EditorSpanKind.Embed
                    or EditorSpanKind.Citation
                    or EditorSpanKind.Link
                    or EditorSpanKind.Image,
            })
        {
            AnnounceSaveBeforeInteraction();
            return true;
        }
        if (!EnsureMathRangesReady(announceWhenUnavailable:
                origin is EditorInteractionOrigin.Keyboard))
        {
            return true;
        }

        int clamped = Math.Clamp(utf16Offset, 0, _tab.EditorDocument!.TextLength);
        if (IsInsideMathRegion(clamped))
        {
            return NothingToActivate(origin);
        }

        if (!TryGetActionableSpan(
                utf16Offset,
                includeRightEdge: origin is EditorInteractionOrigin.Keyboard,
                out EditorSemanticSpan? span)
            || span is null)
        {
            return TryToggleTaskAt(utf16Offset, origin);
        }

        return ActivateCanonicalSpan(span, origin);
    }

    /// <summary>WB-3 (#1465): the key was received and there is nothing to
    /// act on — Ctrl+Enter says so in core's words (mac's verb); a pointer
    /// activation stays silent. Always false, so a caller's reading of the
    /// answer is unchanged.</summary>
    private bool NothingToActivate(EditorInteractionOrigin origin)
    {
        if (origin is EditorInteractionOrigin.Keyboard)
        {
            _announce(new A11yEvent.NothingToActivateAtCursor());
        }
        return false;
    }

    /// <summary>CB-22 (#1661): the editor is not the surface the tab shows
    /// (reading mode), so its caret is not on screen. None of the three
    /// activation entries (ActivateAt, ActivateSpan, PreviewEmbedAt) acts,
    /// speaks or queues work for it: each returns at once, in silence.</summary>
    private bool EditorHidden => !_tab.IsEditorVisible;

    /// <summary>CB-22 (#1661): the tab switched between its editor and its
    /// reading view. Both caret commands answer differently now, and a menu
    /// item asks a command again only when told. Leaving the editor also
    /// closes an open popover and a preview still pending, and drops the
    /// pending hover and the spoken outcome of a load the reader asked for
    /// (the load itself runs on), with nothing said and no focus asked for.</summary>
    internal void EditorSurfaceChanged()
    {
        ((RelayCommand)ActivateAtCaretCommand).RaiseCanExecuteChanged();
        ((RelayCommand)PreviewEmbedCommand).RaiseCanExecuteChanged();
        if (EditorHidden)
        {
            CloseTransientUi();
        }
    }

    internal bool ActivateSpan(EditorSemanticSpan requested)
    {
        ThrowIfDisposed();
        if (EditorHidden)
        {
            // As for a span that is gone: a UIA client's kept link element
            // answers as a stale one does.
            return false;
        }
        if (_tab.EditorSession is not { SemanticReadsAvailable: true } session) { return false; }
        EditorSemanticSpan? span = session.InspectInRange(requested.StartUtf16,
            requested.StartUtf16 + requested.LengthUtf16).Spans.FirstOrDefault(candidate => candidate == requested);
        if (span is null) { return false; }
        if (_tab.IsDirty && span.Kind is not EditorSpanKind.Tag)
        {
            AnnounceSaveBeforeInteraction();
            return true;
        }
        if (!EnsureMathRangesReady(announceWhenUnavailable: true)
            || IsInsideMathRegion(span.StartUtf16)) { return false; }
        // No origin of its own: it stays silent on a bare `#`, as before.
        return ActivateCanonicalSpan(span, EditorInteractionOrigin.Pointer);
    }

    private bool ActivateCanonicalSpan(EditorSemanticSpan span, EditorInteractionOrigin origin)
    {
        if (span.Kind is EditorSpanKind.Tag)
        {
            string authored = _tab.EditorDocument!.GetText(span.StartUtf16, span.LengthUtf16);
            if (authored.Length <= 1 || authored[0] != '#')
            {
                return NothingToActivate(origin);
            }

            // The core span owns recognition and boundaries. Removing its one
            // syntax marker is boundary marshalling, not a second tag parser.
            _activateTag(authored[1..]);
            return true;
        }

        if (span.Kind is EditorSpanKind.Citation)
        {
            _ = ShowCitation(
                span,
                announceWhenUnavailable: true,
                requestPopoverFocus: true);
            return true;
        }

        if (span.Kind is EditorSpanKind.Embed)
        {
            return PreviewEmbed(span);
        }

        if (span.Kind is EditorSpanKind.Wikilink or EditorSpanKind.Link or EditorSpanKind.Image)
        {
            return FollowLink(span);
        }

        return false;
    }

    public bool PreviewEmbedAt(int utf16Offset)
    {
        ThrowIfDisposed();
        if (EditorHidden)
        {
            return true;
        }
        HostLog.WriteUiAutomationDiagnostic(
            HostDiagnosticEvent.EditorEmbedPreviewRequested);
        if (_tab.IsDirty)
        {
            HostLog.WriteUiAutomationDiagnostic(
                HostDiagnosticEvent.EditorEmbedPreviewRejectedDirty);
            CancelPendingEmbedPreview();
            AnnounceSaveBeforeInteraction();
            return true;
        }

        if (_tab.EditorDocument is null
            || _tab.EditorSession is null
            || _tab.SavedContentHash is not { } savedHash)
        {
            HostLog.WriteUiAutomationDiagnostic(
                HostDiagnosticEvent.EditorEmbedPreviewRejectedUnavailable);
            CancelPendingEmbedPreview();
            AnnounceReloadBeforeInteraction();
            return true;
        }

        int clamped = Math.Clamp(utf16Offset, 0, _tab.EditorDocument.TextLength);
        int generation = ++_pendingEmbedPreviewGeneration;
        _pendingEmbedPreview = new PendingEmbedPreview(
            generation,
            clamped,
            _tab.Path,
            savedHash,
            _tab.EditorSession.Revision,
            _session.InteractionGeneration());
        return TryReplayPendingEmbedPreview() ?? true;
    }

    private bool? TryReplayPendingEmbedPreview()
    {
        PendingEmbedPreview? pending = _pendingEmbedPreview;
        if (pending is null || pending.Generation != _pendingEmbedPreviewGeneration)
        {
            return null;
        }

        if (_disposed
            || _tab.IsDirty
            || !string.Equals(_tab.Path, pending.Path, StringComparison.Ordinal)
            || !string.Equals(
                _tab.SavedContentHash,
                pending.SavedHash,
                StringComparison.Ordinal)
            || _tab.EditorSession?.Revision != pending.Revision)
        {
            HostLog.WriteUiAutomationDiagnostic(
                HostDiagnosticEvent.EditorEmbedPreviewRejectedStale);
            CancelPendingEmbedPreview();
            return false;
        }

        ulong sessionGeneration = _session.InteractionGeneration();
        if (sessionGeneration != pending.SessionGeneration)
        {
            int generation = ++_pendingEmbedPreviewGeneration;
            pending = pending with
            {
                Generation = generation,
                SessionGeneration = sessionGeneration,
            };
            _pendingEmbedPreview = pending;
        }

        if (_mathRangesRevision != pending.Revision)
        {
            HostLog.WriteUiAutomationDiagnostic(
                HostDiagnosticEvent.EditorEmbedPreviewDeferredForMath);
            QueueMathRefresh(TimeSpan.Zero);
            QueueArtifactCacheRefresh();
            return null;
        }

        bool artifactMatches =
            string.Equals(_artifactCachePath, pending.Path, StringComparison.Ordinal)
            && string.Equals(
                _artifactCacheHash,
                pending.SavedHash,
                StringComparison.Ordinal)
            && _artifactCacheSessionGeneration == pending.SessionGeneration;
        if (!artifactMatches)
        {
            HostLog.WriteUiAutomationDiagnostic(
                HostDiagnosticEvent.EditorEmbedPreviewDeferredForArtifacts);
            QueueArtifactCacheRefresh();
            return null;
        }

        if (!_artifactCacheSourceCurrent)
        {
            HostLog.WriteUiAutomationDiagnostic(
                HostDiagnosticEvent.EditorEmbedPreviewRejectedSourceStale);
            CancelPendingEmbedPreview();
            AnnounceReloadBeforeInteraction();
            return true;
        }

        _pendingEmbedPreview = null;
        if (IsInsideMathRegion(pending.Utf16Offset))
        {
            HostLog.WriteUiAutomationDiagnostic(
                HostDiagnosticEvent.EditorEmbedPreviewRejectedMath);
            _announce(new A11yEvent.NoEmbedAtCursor());
            return false;
        }

        if (TryGetActionableSpan(
                pending.Utf16Offset,
                includeRightEdge: true,
                out EditorSemanticSpan? span)
            && span is not null
            && span.Kind is EditorSpanKind.Embed)
        {
            return PreviewEmbed(span);
        }

        HostLog.WriteUiAutomationDiagnostic(
            HostDiagnosticEvent.EditorEmbedPreviewRejectedNoSpan);
        _announce(new A11yEvent.NoEmbedAtCursor());
        return false;
    }

    private void CancelPendingEmbedPreview()
    {
        _pendingEmbedPreviewGeneration++;
        _pendingEmbedPreview = null;
    }

    public void HoverAt(int utf16Offset)
    {
        ThrowIfDisposed();
        _pendingHoverUtf16 = utf16Offset;
        if (!EnsureMathRangesReady(announceWhenUnavailable: false))
        {
            return;
        }

        int clamped = Math.Clamp(utf16Offset, 0, _tab.EditorDocument!.TextLength);
        if (IsInsideMathRegion(clamped))
        {
            ClearCitationHover();
            return;
        }

        if (TryGetActionableSpan(
                utf16Offset,
                includeRightEdge: false,
                out EditorSemanticSpan? span)
            && span is not null
            && span.Kind is EditorSpanKind.Citation)
        {
            _pendingHoverUtf16 = null;
            _pendingHoveredCitationByteOffset = span.StartByte;
            _citationCloseTimer.Stop();
            if (_hoveredCitationByteOffset != checked((int)span.StartByte))
            {
                ShowCitation(
                    span,
                    announceWhenUnavailable: false,
                    requestPopoverFocus: false);
            }
            return;
        }

        ClearCitationHover();
    }

    internal void ClearCitationHover()
    {
        _pendingHoverUtf16 = null;
        _pendingHoveredCitationByteOffset = null;
        ReleaseCitationPopover();
    }

    private void CloseHoveredCitation()
    {
        if (_hoveredCitationByteOffset is null)
        {
            return;
        }

        _hoveredCitationByteOffset = null;
        if (IsPopoverOpen
            && PopoverAutomationName.StartsWith("Citation", StringComparison.Ordinal))
        {
            ClosePopover(requestFocus: false);
        }
    }

    private void CitationCloseTimer_Tick(object? sender, EventArgs e)
    {
        _citationCloseTimer.Stop();
        CitationCloseTicksForTests++;
        // Plan 47 CB-38b (Design 8, Call 6): a hovered citation's popover the
        // keys have moved into (a screen reader's focus) is not closed under
        // them. It closes when they leave it, on this timer again
        // (PopoverKeysLeft), or on Escape, as a Ctrl+E popover does.
        if (_popoverHoldsTheKeys)
        {
            return;
        }

        CloseHoveredCitation();
    }

    /// <summary>Plan 47 CB-38b test seam: how many times the hovered
    /// citation's close timer has fired, so a fact sees the timer run without
    /// a fixed wait.</summary>
    internal int CitationCloseTicksForTests { get; private set; }

    internal void HoldCitationPopoverOpen() => _citationCloseTimer.Stop();

    /// <summary>Plan 47 CB-38b (Design 8): the popover's host says the keys
    /// are inside the popover. The hover's close timer stands down while they
    /// are. A closed popover holds no keys (red team F2): a host given a new
    /// session while the window remembers the keys in the old one's popover
    /// says so for a session whose popover is closed.</summary>
    internal void PopoverKeysEntered()
    {
        if (IsPopoverOpen)
        {
            _popoverHoldsTheKeys = true;
        }
    }

    /// <summary>Plan 47 CB-38b (Design 8): the popover's host says the keys
    /// have left the popover. A hovered citation's popover then closes on the
    /// hover's timer, started again here, as when the pointer leaves it; not
    /// when <paramref name="releaseTimer"/> is false because the pointer rests
    /// on the popover, whose own leave starts the timer.</summary>
    internal void PopoverKeysLeft(bool releaseTimer = true)
    {
        if (_disposed || !_popoverHoldsTheKeys)
        {
            return;
        }

        _popoverHoldsTheKeys = false;
        if (releaseTimer)
        {
            ReleaseCitationPopover();
        }
    }

    internal void ReleaseCitationPopover()
    {
        if (_hoveredCitationByteOffset is not null
            && IsPopoverOpen
            && PopoverAutomationName.StartsWith("Citation", StringComparison.Ordinal))
        {
            _citationCloseTimer.Stop();
            _citationCloseTimer.Start();
        }
    }
    public bool TryConsumePendingCaret(out int utf16Offset)
    {
        if (_pendingCaretUtf16 is int pending)
        {
            _pendingCaretUtf16 = null;
            utf16Offset = pending;
            return true;
        }

        utf16Offset = 0;
        return false;
    }

    public void RequestCaret(int utf16Offset)
    {
        ThrowIfDisposed();
        int clamped = Math.Clamp(utf16Offset, 0, _tab.EditorDocument?.TextLength ?? 0);
        _pendingCaretUtf16 = clamped;
        _tab.EditorCaretOffset = clamped;
        CaretNavigationRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _focusRequestGeneration++;
        _citationCloseTimer.Stop();
        lock (_mathRefreshGate)
        {
            _mathRefreshDelay?.Cancel();
            _mathRefreshDelay?.Dispose();
            _mathRefreshDelay = null;
            _mathRerunPending = false;
            _mathRanges = [];
            _mathRangesRevision = -1;
        }
        lock (_artifactCacheGate)
        {
            _artifactCacheGeneration++;
            _citationCacheGeneration++;
            _artifactCacheRerunPending = false;
            _citationCacheRerunPending = false;
            _artifactCachePath = null;
            _artifactCacheHash = null;
            _citationCachePath = null;
            _citationCacheHash = null;
            _artifactCacheSessionGeneration = 0;
            _artifactCacheSourceCurrent = false;
            _citationCacheSessionGeneration = 0;
            _citationCacheSourceCurrent = false;
            _linksBySpan = [];
            _citationsByOffset = [];
            _tasksByLine = [];
            _tasksByCheckbox = [];
        }
        _pendingHoverUtf16 = null;
        _pendingHoveredCitationByteOffset = null;
        CancelPendingEmbedPreview();
        RetireEmbedRequest();
        if (_tab.EditorSession is not null)
        {
            _tab.EditorSession.HighlightInvalidated -= EditorSession_HighlightInvalidated;
        }
    }

    public void CloseTransientUi()
    {
        _pendingHoverUtf16 = null;
        _pendingHoveredCitationByteOffset = null;
        _mathLoadRequestedByUser = false;
        _artifactLoadRequestedByUser = false;
        _citationLoadRequestedByUser = false;
        CancelPendingEmbedPreview();
        ClosePopover(requestFocus: false);
    }

    /// <summary>W7-7 PR 7 (codex AR-18 review round 2, finding 4): every
    /// background worker in flight has ended — the close drains this, for
    /// the coordinators a rescan invalidated, before the session is
    /// disposed.</summary>
    /// <remarks>The merge with follow-up B (#1304): the workers are the ones
    /// <see cref="TrackWorker"/> tracks — one set, drained here and counted
    /// by its facts.</remarks>
    internal Task WhenBackgroundWorkDrained()
    {
        Task[] snapshot;
        lock (_workersGate)
        {
            snapshot = [.. _liveWorkers];
        }

        return Task.WhenAll(snapshot);
    }

    /// <summary>W7-7 PR 7 (#1252, R-9; codex's final merge-delta check, note
    /// 3): true when none of this coordinator's background work is left — no
    /// worker running; no link-and-task or citation load between its start
    /// and its dispatcher publication (that publication starts the rerun an
    /// invalidation asked for, so a load is not over until it has
    /// published); no math refresh pending, running or owed a rerun. The
    /// worker set alone reads empty between a worker's end and its
    /// publication. A disposed coordinator's loads never publish, so only its
    /// workers count.</summary>
    internal bool IsBackgroundIdle
    {
        get
        {
            lock (_workersGate)
            {
                if (_liveWorkers.Count > 0)
                {
                    return false;
                }
            }

            if (_disposed)
            {
                return true;
            }

            lock (_artifactCacheGate)
            {
                if (_artifactCacheLoading || _citationCacheLoading)
                {
                    return false;
                }
            }

            lock (_mathRefreshGate)
            {
                return _mathRefreshDelay is null && !_mathWorkerRunning && !_mathRerunPending;
            }
        }
    }

    internal void InvalidateExternalState()
    {
        lock (_artifactCacheGate)
        {
            _artifactCacheGeneration++;
            _citationCacheGeneration++;
            _artifactCacheRerunPending |= _artifactCacheLoading;
            _citationCacheRerunPending |= _citationCacheLoading;
            _artifactCachePath = null;
            _artifactCacheHash = null;
            _citationCachePath = null;
            _citationCacheHash = null;
            _artifactCacheSessionGeneration = 0;
            _artifactCacheSourceCurrent = false;
            _citationCacheSessionGeneration = 0;
            _citationCacheSourceCurrent = false;
            _linksBySpan = [];
            _citationsByOffset = [];
            _tasksByLine = [];
            _tasksByCheckbox = [];
        }
        _pendingHoverUtf16 = null;
        _pendingHoveredCitationByteOffset = null;
        // Plan 47 CB-38c (#1665, rule A): an open popover the keys are in
        // survives a change the reader did not make with the keys there; its
        // embed is followed once the note's links are read again. Any other
        // popover closes, as before.
        bool keep = KeepsPopoverOverAnOutsideChange;
        if (!keep)
        {
            RetireEmbedRequest();
            ClosePopover(requestFocus: false);
        }

        QueueArtifactCacheRefresh();
        QueueCitationCacheRefresh();
        if (keep)
        {
            FollowAfterAnOutsideChange();
        }
    }

    // ---- Plan 47 CB-38c: the popover over an outside change ---------------------

    /// <summary>What an open popover presents.</summary>
    internal enum PopoverShows
    {
        Loading,
        Card,
        Unavailable,
        Citation,
    }

    /// <summary>What the popover presents and the request it came from (CB-38c
    /// Design 2): the embed's link, source line and span, the place it was
    /// taken at (<see cref="EmbedPlace"/>), the outcome shown (an
    /// <c>EmbedPreviewOutcome</c>), or a citation's offset, preview (a
    /// <c>CitationPreview</c>) and whether it was hovered.
    /// Set where a request is taken (<see cref="PreviewEmbed"/>), where an
    /// outcome or a citation is presented (<see cref="PublishEmbedPreview"/>,
    /// <see cref="PresentCitation"/>), and where a press finds its target gone;
    /// cleared on close. An outside change carries it into a new coordinator,
    /// follows its embed and compares against it.</summary>
    internal sealed record PopoverPresentation(
        PopoverShows Kind,
        OutgoingLink? Link,
        int SourceLine,
        uint SpanStartByte,
        uint SpanEndByte,
        EmbedPlace? Place,
        object? Outcome,
        uint CitationOffset,
        object? Citation,
        bool Hovered);

    /// <summary>CB-38c (C1-1): where the popover took its embed: the editor's
    /// text then, the embed's UTF-16 span in that text, and how many embeds
    /// its line held. A follow finds the embed in the note as it is now only
    /// where the two texts prove it is the same one
    /// (<see cref="FindTheShownEmbed"/>).</summary>
    internal sealed record EmbedPlace(string Text, int Start, int End, int LineEmbeds)
    {
        // The note's text stays out of the printed form.
        public override string ToString() => $"EmbedPlace {{ Start = {Start}, End = {End}, LineEmbeds = {LineEmbeds} }}";
    }

    /// <summary>An open popover handed from a coordinator a reload disposes to
    /// the one that replaces it: what it presents, whether the keys were in its
    /// content, the source its Open source opened, the opening a press's
    /// answer belongs to (E7), and a press's turn of the card that still waits
    /// for the keys to leave its content (C3-1). The keys were in the popover,
    /// or nothing is carried.</summary>
    internal sealed record PopoverCarry(
        PopoverPresentation Presentation,
        bool ContentHoldsTheKeys,
        string? SourcePath,
        object? PressScope,
        CarriedTurn? Turn = null);

    /// <summary>CB-38c (C3-1): a press's turn of the card to core's unavailable
    /// outcome, as data: the anchored target and the path the press checked,
    /// and the reason it said.</summary>
    internal sealed record CarriedTurn(string AnchoredTarget, string Path, EmbedUnresolvedReason Reason);

    /// <summary>CB-38c (C3-1): a press's turn that waits for the keys to leave
    /// the content: the outcome the popover showed when the press was answered,
    /// the opening it was pressed in, what the press checked
    /// (<see cref="TurnTheCardOnItsPress"/>), and the request generation when
    /// it was answered, so an outcome asked for after it is known to be newer
    /// (<see cref="PublishEmbedPreview"/>).</summary>
    private sealed record PendingTurn(object Outcome, object? Opening, CarriedTurn Checked, int Answered);

    private PopoverPresentation? _presentation;
    // CB-38c (C3-2): the opening an outside change kept, while a follow waits
    // for the note's links to be read again before it follows its embed; null
    // when none. The follow acts while that opening stands, wherever the keys
    // are by then.
    private object? _followOpening;
    // CB-38c (red team 2's M2): the note's text, and the session's generation,
    // at the last follow that proved nothing; null after a follow that proved
    // its embed, and when the popover closes or opens again.
    private (string Text, ulong Generation)? _unprovedFollow;
    // Whether the keys are in the popover's content (the card, or the body that
    // shows a loading, unavailable or citation text), as the host says; and
    // what waits for them to leave it, so nothing collapses or rebuilds what
    // holds them: a refresh's outcome, and a press's turn of the card to
    // unavailable (C3-1).
    private bool _contentHoldsTheKeys;
    private Action? _whenTheKeysLeave;
    private PendingTurn? _pendingTurn;
    // E7: the popover as the reader opened it, a new one at each open, kept
    // while a preview still loading is asked for again (C3-2), and the old
    // one's after a reload carried it, so a press's answer, and work an
    // outside change queued, acts only on the popover it belongs to.
    private object? _pressScope;
    // The request in flight: its own inputs, whether its outcome is a refresh
    // (compared, and said with nothing), and whether a carried outcome is
    // being presented again (said with nothing, Open source kept).
    private OutgoingLink? _requestLink;
    private uint _requestStart;
    private uint _requestEnd;
    private EmbedPlace? _requestPlace;
    private bool _requestIsRefresh;
    // CB-38c (C3-2): the request asks again for what the popover shows, which
    // the reader did not ask for this time: its outcome is said only while the
    // keys are in the popover.
    private bool _requestAskedAgain;
    private bool _replaying;
    private string? _replaySourcePath;

    private bool KeepsPopoverOverAnOutsideChange => IsPopoverOpen && _popoverHoldsTheKeys && !_disposed;

    /// <summary>CB-38c (C3-2): whether <paramref name="opening"/>, the opening
    /// some queued work was queued for, still stands: work an outside change
    /// queued acts in that opening, wherever the keys are when it runs, and in
    /// no other.</summary>
    private bool StillTheOpening(object? opening) =>
        !_disposed && IsPopoverOpen && opening is not null && ReferenceEquals(opening, _pressScope);

    /// <summary>CB-38c test seams: each follow that ran, each refresh outcome
    /// this coordinator handled (unchanged, moved, waiting for the keys, or
    /// shown), each press whose check was answered, and, apart, whether a
    /// refresh's outcome and whether a press's turn wait for the keys to leave
    /// the popover's content.</summary>
    internal int FollowsSettledForTests { get; private set; }

    internal int RefreshesSettledForTests { get; private set; }

    internal int SourceChecksAnsweredForTests { get; private set; }

    internal bool RefreshWaitsForTheKeysForTests => _whenTheKeysLeave is not null;

    internal bool PressTurnWaitsForTheKeysForTests => _pendingTurn is not null;

    internal bool ContentHoldsTheKeysForTests => _contentHoldsTheKeys;

    /// <summary>CB-38c Design 4: an outside change while the keys are in the
    /// popover. A citation keeps what it shows (#1955 carries its refresh). An
    /// embed is followed once the note's links are read again; a preview still
    /// loading is first asked for again with the embed it shows (D6). A
    /// request's key holds the editor's revision (<see cref="RequestKey"/>), so
    /// a request the change made stale, whether it moved the note's saved bytes
    /// or only the editor's text (a mirrored peer edit, E1), is another request
    /// and is asked for again, never left loading. What this queues acts in the
    /// opening the change kept, wherever the keys are when it runs (C3-2).</summary>
    private void FollowAfterAnOutsideChange()
    {
        if (_presentation is not { Kind: not PopoverShows.Citation } shown || _tab.SavedContentHash is null)
        {
            return;
        }

        object? opening = _pressScope;
        _followOpening = opening;
        bool shutting = _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished;
        if (shown.Kind is PopoverShows.Loading && !shutting)
        {
            // A turn later, once the change that called this has finished and
            // the editor's revision is the note's.
            _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => AskAgainForTheLoadingPreview(opening)));
        }

        bool loading;
        bool current;
        lock (_artifactCacheGate)
        {
            loading = _artifactCacheLoading;
            current = !loading
                && string.Equals(_artifactCachePath, _tab.Path, StringComparison.Ordinal)
                && string.Equals(_artifactCacheHash, _tab.SavedContentHash, StringComparison.Ordinal)
                && _artifactCacheSessionGeneration == _session.InteractionGeneration();
        }

        if (current)
        {
            // The links already describe the saved note (a mirrored peer edit
            // leaves the saved hash as it was): follow a turn later, once the
            // change that called this has finished.
            if (!shutting)
            {
                _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FollowTheEmbed));
            }
        }
        else if (!loading)
        {
            // A load in flight publishes and follows; otherwise one is asked
            // for (a document change leaves the cache to the next gesture).
            QueueArtifactCacheRefresh();
        }
    }

    /// <summary>CB-38c (C3-2): a preview still loading is asked for again in
    /// the opening the change kept, while that opening stands, wherever the
    /// keys are by then; its outcome is said only if they are in the popover
    /// when it lands. A popover closed or opened again since asks for
    /// nothing.</summary>
    private void AskAgainForTheLoadingPreview(object? opening)
    {
        if (StillTheOpening(opening) && _presentation is { Kind: PopoverShows.Loading, Link: { } link } shown)
        {
            _ = PreviewEmbed(null, (link, shown.SourceLine, shown.SpanStartByte, shown.SpanEndByte, shown.Place));
        }
    }

    /// <summary>CB-38c Design 4 and 5: the embed found again in the note's
    /// links, just published, only where the note's text proves it is the one
    /// the popover shows (C1-1, <see cref="FindTheShownEmbed"/>); else none,
    /// and the popover keeps what it shows (a preview still loading has
    /// already been asked for again with the embed it shows). A preview still
    /// loading is asked for again; a card or an unavailable outcome is resolved
    /// again and compared (<see cref="PublishEmbedPreview"/>). A dirty tab keeps
    /// what it shows: its links describe the saved note, not the editor's text,
    /// so no place in that text is proved by them. The follow acts in the
    /// opening the change kept, wherever the keys are by then (C3-2). After a
    /// follow that proved nothing, the note's text then is the baseline for
    /// the next: while the text is still that text, a later run resolves the
    /// shown link again in place (red team 2's M2).</summary>
    private void FollowTheEmbed()
    {
        // Links that do not yet describe the saved note (the index behind it)
        // are not followed; the next publication is.
        if (_followOpening is not { } opening || !_artifactCacheSourceCurrent)
        {
            return;
        }

        _followOpening = null;
        FollowsSettledForTests++;
        if (!StillTheOpening(opening)
            || _presentation is not { Link: not null, Place: { } place } shown
            || shown.Kind is PopoverShows.Citation
            || _tab.EditorSession is not { } editorSession
            || _tab.EditorDocument is not { } document
            || _tab.IsDirty)
        {
            return;
        }

        string now = document.Text;
        ulong sessionGeneration = _session.InteractionGeneration();
        if (_unprovedFollow is { } unproved && string.Equals(unproved.Text, now, StringComparison.Ordinal))
        {
            // The note's text is the one the last follow proved nothing in, so
            // what a later run changed lies outside the note: the shown link is
            // resolved again in place, by its anchored target, as a preview
            // still loading is asked for again (FollowAfterAnOutsideChange has
            // asked for one already). It is the same link, so the card cannot
            // move to another embed. A follow in the same run (the session's
            // generation unchanged) asks for nothing, so the write that proved
            // nothing asks for nothing itself.
            if (unproved.Generation != sessionGeneration)
            {
                _unprovedFollow = (now, sessionGeneration);
                if (shown.Kind is not PopoverShows.Loading)
                {
                    RefreshTheShownLinkInPlace(shown, place, editorSession);
                }
            }

            return;
        }

        if (FindTheShownEmbed(place, editorSession, now) is not { } embed)
        {
            _unprovedFollow = (now, sessionGeneration);
            return;
        }

        _unprovedFollow = null;
        string requestKey = RequestKey(
            _tab.Path, _tab.SavedContentHash!, editorSession.Revision, sessionGeneration, embed.Start, embed.End);
        if (string.Equals(_embedRequestKey, requestKey, StringComparison.Ordinal))
        {
            // That very request, at this revision of the editor's text, is in
            // flight (or waits for the keys to leave the content): its outcome
            // is current when it lands, and it publishes as it is.
            return;
        }

        if (shown.Kind is PopoverShows.Loading)
        {
            // Red team 2's L6: the follow proved the very embed the preview
            // was asked for again with, at the same span and line, and that
            // request, asked for the note as it is now, is in flight: it stands,
            // and its outcome keeps the place the follow proved. The very embed
            // is every input the resolve and its publication read from the
            // link: the target as written, the anchored target, and the display
            // text, which core gives an image as its alt (Codex round 5: an
            // alias or alt rewritten at the same length is another request).
            if (shown.SpanStartByte == embed.Start
                && shown.SpanEndByte == embed.End
                && shown.SourceLine == embed.SourceLine
                && shown.Link is { } asked
                && string.Equals(asked.TargetRaw, embed.Link.TargetRaw, StringComparison.Ordinal)
                && string.Equals(ComposeAnchoredTarget(asked), ComposeAnchoredTarget(embed.Link), StringComparison.Ordinal)
                && string.Equals(asked.DisplayText, embed.Link.DisplayText, StringComparison.Ordinal)
                && string.Equals(
                    _embedRequestKey,
                    ShownEmbedKey(place, _tab.Path, _tab.SavedContentHash!, editorSession.Revision, sessionGeneration, shown.SpanStartByte, shown.SpanEndByte),
                    StringComparison.Ordinal))
            {
                _requestPlace = embed.Place;
                return;
            }

            _ = PreviewEmbed(null, (embed.Link, embed.SourceLine, embed.Start, embed.End, embed.Place));
            return;
        }

        StartRefresh(embed.Link, embed.SourceLine, embed.Start, embed.End, embed.Place);
    }

    /// <summary>CB-38c (red team 2's M2): the shown link resolved again where
    /// the popover shows it, keyed apart from Ctrl+E's while the note's text is
    /// not the one the embed was taken from (<see cref="ShownEmbedKey"/>), and
    /// compared as every refresh is.</summary>
    private void RefreshTheShownLinkInPlace(PopoverPresentation shown, EmbedPlace place, AvalonDocumentBufferSession editorSession)
    {
        if (shown.Link is not { } link || _tab.SavedContentHash is not { } savedHash)
        {
            return;
        }

        string requestKey = ShownEmbedKey(
            place, _tab.Path, savedHash, editorSession.Revision, _session.InteractionGeneration(), shown.SpanStartByte, shown.SpanEndByte);
        if (string.Equals(_embedRequestKey, requestKey, StringComparison.Ordinal))
        {
            return;
        }

        StartRefresh(link, shown.SourceLine, shown.SpanStartByte, shown.SpanEndByte, place, requestKey);
    }

    /// <summary>CB-38c (R20, E1): a request's key, Ctrl+E's span shape with the
    /// editor's revision, so a request is the one in flight only while the note's
    /// saved bytes, the editor's text, the session and the span are all as they
    /// were when it was asked for.</summary>
    private static string RequestKey(string path, string savedHash, long revision, ulong sessionGeneration, uint start, uint end) =>
        $"{path}:{savedHash}:{revision}:{sessionGeneration}:{start}:{end}";

    /// <summary>CB-38c (C1-1): the key of a request a popover asks for again
    /// with the embed it shows (a carried card presented again, a preview still
    /// loading asked for again). Its span is the embed's place in the text it
    /// was taken from; while the editor's text is still that text the key is
    /// Ctrl+E's, and once the text has changed nothing proves the embed sits
    /// there now, so the key is set apart and no gesture on what sits there
    /// now is taken for the request the popover shows.</summary>
    private string ShownEmbedKey(EmbedPlace? place, string path, string savedHash, long revision, ulong sessionGeneration, uint start, uint end)
    {
        string key = RequestKey(path, savedHash, revision, sessionGeneration, start, end);
        return place is not null && _tab.EditorDocument is { } document && string.Equals(place.Text, document.Text, StringComparison.Ordinal)
            ? key
            : "unproved:" + key;
    }

    /// <summary>CB-38c (C1-1): the embed the popover shows, in the note as it
    /// is now, only where the text it was taken from and the text now prove it
    /// is the same one; else null. The proofs, the first that finds an embed
    /// exactly where it points: (1) its line is kept by the note's line diff
    /// (the lines the two texts share at either end, then the lines each holds
    /// once, in an order both keep, again between each two of those), and an
    /// embed sits at the same columns of the line it is kept as; (2) nothing
    /// outside the embed changed, and an embed sits at exactly the span its
    /// rewrite takes; (3) nothing outside its line changed, the line held that
    /// embed alone, and what replaced the line holds exactly one embed.
    /// Anything else, a rewrite of its line together with any other change in
    /// the same write among them, proves nothing.</summary>
    private (OutgoingLink Link, uint Start, uint End, int SourceLine, EmbedPlace Place)? FindTheShownEmbed(
        EmbedPlace shown,
        AvalonDocumentBufferSession session,
        string now)
    {
        string was = shown.Text;
        (int Start, int End, uint StartByte, uint EndByte, OutgoingLink Link)[] embeds =
        [
            .. _linksBySpan
                .Where(entry => entry.Key.Embed)
                .Select(entry => (
                    Math.Clamp(session.ByteToUtf16(entry.Key.Start), 0, now.Length),
                    Math.Clamp(session.ByteToUtf16(entry.Key.End), 0, now.Length),
                    entry.Key.Start,
                    entry.Key.End,
                    entry.Value)),
        ];
        (int Start, int Length)[] wasLines = LinesOf(was);
        (int Start, int Length)[] nowLines = LinesOf(now);
        int line = LineAt(wasLines, shown.Start);
        (int lineStart, int lineLength) = wasLines[line];
        if ((EmbedAt(KeptPlace()) ?? EmbedAt(Unchanged(was, now, shown.Start, shown.End)) ?? EmbedAt(AlonePlace())) is not { } match)
        {
            return null;
        }

        int nowLine = LineAt(nowLines, match.Start);
        int lineEmbeds = embeds.Count(embed => LineAt(nowLines, embed.Start) == nowLine);
        return (match.Link, match.StartByte, match.EndByte, nowLine + 1, new EmbedPlace(now, match.Start, match.End, lineEmbeds));

        (int Start, int End)? KeptPlace()
        {
            int kept = shown.End <= lineStart + lineLength ? KeptLine(TextsOf(was, wasLines), TextsOf(now, nowLines), line) : -1;
            return kept < 0 ? null : (nowLines[kept].Start + (shown.Start - lineStart), nowLines[kept].Start + (shown.End - lineStart));
        }

        (int Start, int End)? AlonePlace() =>
            shown.LineEmbeds == 1
            && Unchanged(was, now, lineStart, lineStart + lineLength) is { } region
            && embeds.Where(embed => embed.Start >= region.Start && embed.End <= region.End).ToArray() is [var only]
                ? (only.Start, only.End)
                : null;

        (int Start, int End, uint StartByte, uint EndByte, OutgoingLink Link)? EmbedAt((int Start, int End)? place) =>
            place is { } at && embeds.Where(embed => embed.Start == at.Start && embed.End == at.End).ToArray() is [var only]
                ? only
                : null;
    }

    /// <summary>Where <paramref name="from"/> to <paramref name="to"/> lies in
    /// <paramref name="now"/> when everything before and after it in
    /// <paramref name="was"/> is unchanged there; else null.</summary>
    private static (int Start, int End)? Unchanged(string was, string now, int from, int to)
    {
        int after = was.Length - to;
        return from + after <= now.Length
            && was.AsSpan(0, from).SequenceEqual(now.AsSpan(0, from))
            && was.AsSpan(to).SequenceEqual(now.AsSpan(now.Length - after))
            ? (from, now.Length - after)
            : null;
    }

    /// <summary>Each line's start and length (its line break left out), as the
    /// editor splits lines: at "\r\n", "\n" or "\r".</summary>
    private static (int Start, int Length)[] LinesOf(string text)
    {
        var lines = new List<(int Start, int Length)>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\r' or '\n'))
            {
                continue;
            }

            lines.Add((start, i - start));
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
            }

            start = i + 1;
        }

        lines.Add((start, text.Length - start));
        return [.. lines];
    }

    private static string[] TextsOf(string text, (int Start, int Length)[] lines) =>
        [.. lines.Select(line => text.Substring(line.Start, line.Length))];

    /// <summary>The index of the line that holds <paramref name="offset"/>.</summary>
    private static int LineAt((int Start, int Length)[] lines, int offset)
    {
        int low = 0;
        int high = lines.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (lines[middle].Start <= offset)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    // A note whose line diff needs more rounds than this proves nothing: each
    // round is a pass over the lines between two anchors, on the dispatcher.
    private const int LineDiffRounds = 64;

    /// <summary>The index in <paramref name="now"/> of line <paramref name="line"/>
    /// of <paramref name="was"/> when a patience line diff keeps it, else -1:
    /// the lines both share at either end are kept; between them, the lines
    /// that each side holds exactly once are kept in the longest order both
    /// sides share; and the same again between the two of those around the
    /// line.</summary>
    private static int KeptLine(string[] was, string[] now, int line)
    {
        int wasLow = 0;
        int wasHigh = was.Length;
        int nowLow = 0;
        int nowHigh = now.Length;
        for (int round = 0; round < LineDiffRounds; round++)
        {
            while (wasLow < wasHigh && nowLow < nowHigh && string.Equals(was[wasLow], now[nowLow], StringComparison.Ordinal))
            {
                if (wasLow == line)
                {
                    return nowLow;
                }

                wasLow++;
                nowLow++;
            }

            while (wasLow < wasHigh && nowLow < nowHigh && string.Equals(was[wasHigh - 1], now[nowHigh - 1], StringComparison.Ordinal))
            {
                wasHigh--;
                nowHigh--;
                if (wasHigh == line)
                {
                    return nowHigh;
                }
            }

            if (line < wasLow || line >= wasHigh || nowLow >= nowHigh)
            {
                return -1;
            }

            List<(int Was, int Now)> anchors = UniqueLinesInOrder(was, wasLow, wasHigh, now, nowLow, nowHigh);
            if (anchors.Count == 0)
            {
                return -1;
            }

            foreach ((int anchorWas, int anchorNow) in anchors)
            {
                if (anchorWas == line)
                {
                    return anchorNow;
                }

                if (anchorWas < line)
                {
                    wasLow = anchorWas + 1;
                    nowLow = anchorNow + 1;
                }
                else
                {
                    wasHigh = anchorWas;
                    nowHigh = anchorNow;
                    break;
                }
            }
        }

        return -1;
    }

    /// <summary>The lines each range holds exactly once, with the same text on
    /// both sides, in the longest run whose places rise on both sides.</summary>
    private static List<(int Was, int Now)> UniqueLinesInOrder(string[] was, int wasLow, int wasHigh, string[] now, int nowLow, int nowHigh)
    {
        var seen = new Dictionary<string, (int InWas, int InNow, int Now)>(StringComparer.Ordinal);
        for (int i = wasLow; i < wasHigh; i++)
        {
            _ = seen.TryGetValue(was[i], out (int InWas, int InNow, int Now) counts);
            seen[was[i]] = (counts.InWas + 1, counts.InNow, counts.Now);
        }

        for (int i = nowLow; i < nowHigh; i++)
        {
            if (seen.TryGetValue(now[i], out (int InWas, int InNow, int Now) counts))
            {
                seen[now[i]] = (counts.InWas, counts.InNow + 1, i);
            }
        }

        var pairs = new List<(int Was, int Now)>();
        for (int i = wasLow; i < wasHigh; i++)
        {
            if (seen[was[i]] is (1, 1, int at))
            {
                pairs.Add((i, at));
            }
        }

        // The longest run of pairs whose places in now rise (patience sorting).
        var tails = new List<int>();
        int[] previous = new int[pairs.Count];
        for (int i = 0; i < pairs.Count; i++)
        {
            int low = 0;
            int high = tails.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (pairs[tails[middle]].Now < pairs[i].Now)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            previous[i] = low > 0 ? tails[low - 1] : -1;
            if (low == tails.Count)
            {
                tails.Add(i);
            }
            else
            {
                tails[low] = i;
            }
        }

        var run = new List<(int Was, int Now)>();
        for (int i = tails.Count > 0 ? tails[^1] : -1; i >= 0; i = previous[i])
        {
            run.Add(pairs[i]);
        }

        run.Reverse();
        return run;
    }

    /// <summary>How many of the note's embeds, as this coordinator holds its
    /// links, start on <paramref name="line"/>.</summary>
    private int EmbedsOnLine(AvalonDocumentBufferSession session, ICSharpCode.AvalonEdit.Document.TextDocument document, int line) =>
        _linksBySpan.Count(entry => entry.Key.Embed && LineOf(session, document, entry.Key.Start) == line);

    private static int LineOf(AvalonDocumentBufferSession session, ICSharpCode.AvalonEdit.Document.TextDocument document, uint startByte)
    {
        int utf16 = Math.Clamp(session.ByteToUtf16(startByte), 0, document.TextLength);
        return document.GetLineByOffset(utf16).LineNumber;
    }

    /// <summary>CB-38c Design 6: a card's refresh is one request like
    /// Ctrl+E's: keyed by the span as Ctrl+E's is, its walk cancelled where
    /// every request's is (<see cref="RetireEmbedRequest"/>, <see cref="Dispose"/>),
    /// its worker tracked for the close's drain. A link resolved again in
    /// place (red team 2's M2) brings its own key, set apart from Ctrl+E's
    /// (<see cref="ShownEmbedKey"/>).</summary>
    private void StartRefresh(OutgoingLink link, int sourceLine, uint start, uint end, EmbedPlace place, string? key = null)
    {
        if (_tab.SavedContentHash is not { } savedHash || _tab.EditorSession is not { } editorSession)
        {
            return;
        }

        string path = _tab.Path;
        long revision = editorSession.Revision;
        ulong sessionGeneration = _session.InteractionGeneration();
        string requestKey = key ?? RequestKey(path, savedHash, revision, sessionGeneration, start, end);
        _embedResolve?.Cancel();
        var resolve = new CoreRequestCancellation();
        _embedResolve = resolve;
        int generation = ++_embedGeneration;
        _embedRequestKey = requestKey;
        TakeRequest(link, start, end, refresh: true, place);
        TrackWorker(Task.Run(() => ResolveEmbedPreview(
            generation, requestKey, path, savedHash, revision, sessionGeneration, sourceLine, link, resolve)));
    }

    /// <summary>A new request supersedes a refresh's outcome that waited for
    /// the keys to leave the content: its own outcome decides. A press's turn
    /// of the card is not dropped by the request itself: the request's outcome
    /// decides when it lands, an outcome that shows the target dropping it
    /// however it is handled, and an unavailable one keeping it
    /// (<see cref="PublishEmbedPreview"/>, C3-1 and red team 2's M1).</summary>
    private void TakeRequest(OutgoingLink link, uint start, uint end, bool refresh, EmbedPlace? place)
    {
        _requestLink = link;
        _requestStart = start;
        _requestEnd = end;
        _requestPlace = place;
        _requestIsRefresh = refresh;
        _requestAskedAgain = false;
        _whenTheKeysLeave = null;
    }

    /// <summary>CB-38c Design 3: a same-item reload is about to dispose this
    /// coordinator; an open popover the keys are in is handed to the one that
    /// replaces it, with whether they were in its content (D7), and with a
    /// press's turn of the card that still waits for them to leave it, while
    /// it belongs to what the popover shows and to this opening (C3-1).</summary>
    internal PopoverCarry? CarryForReload()
    {
        if (!KeepsPopoverOverAnOutsideChange || _presentation is not { } presentation)
        {
            return null;
        }

        CarriedTurn? turn = _pendingTurn is { } pending
            && ReferenceEquals(pending.Outcome, presentation.Outcome)
            && ReferenceEquals(pending.Opening, _pressScope)
                ? pending.Checked
                : null;
        PopoverHandedOn = true;
        return new PopoverCarry(presentation, _contentHoldsTheKeys, PopoverSourcePath, _pressScope, turn);
    }

    /// <summary>CB-38c (found by E9's fix): this coordinator handed its open
    /// popover to the one a reload puts in its place. Until the popover's host
    /// sees that one, the host still holds this one, disposed and still saying
    /// its popover is open, and the window's modal read counts it as open, so
    /// nothing the reload notifies on the way turns the menu on for a
    /// moment.</summary>
    internal bool PopoverHandedOn { get; private set; }

    /// <summary>CB-38c Design 3: a same-item reload gives the old coordinator's
    /// popover to this one before the host sees this one. It opens with no
    /// focus request; it holds the keys as the old one did (the host's re-read
    /// waits while the keys are away or in a surface over the popover, and the
    /// same run's resync would otherwise close it), and knows whether they were
    /// in its content; it presents again through the popover's own writer for
    /// its kind, with nothing said and Open source kept; it keeps the opening a
    /// press's answer belongs to (E7); it keeps a press's turn of the card that
    /// waits for the keys, checked again here and when it would act (C3-1);
    /// and it follows its embed once this coordinator's links are read.</summary>
    internal void AdoptCarriedPopover(PopoverCarry carry)
    {
        ThrowIfDisposed();
        PopoverPresentation shown = carry.Presentation;
        _contentHoldsTheKeys = carry.ContentHoldsTheKeys;
        bool follow = false;
        switch (shown.Kind)
        {
            case PopoverShows.Citation when shown.Citation is CitationPreview citation:
                PresentCitation(shown.CitationOffset, citation, requestPopoverFocus: false, speak: false, hovered: shown.Hovered);
                _popoverHoldsTheKeys = true;
                break;
            case PopoverShows.Loading when shown.Link is { } loading:
                _ = PreviewEmbed(null, (loading, shown.SourceLine, shown.SpanStartByte, shown.SpanEndByte, shown.Place));
                _popoverHoldsTheKeys = IsPopoverOpen;
                follow = IsPopoverOpen;
                break;
            case PopoverShows.Card or PopoverShows.Unavailable
                when shown.Link is { } link
                    && shown.Outcome is EmbedPreviewOutcome outcome
                    && _tab.EditorSession is { } editorSession
                    && _tab.SavedContentHash is { } savedHash:
                {
                    OpenPopover(requestFocus: false);
                    _popoverHoldsTheKeys = true;
                    // Ctrl+E's span shape (R20) while the note's text is the
                    // one the embed was taken from, so a later Ctrl+E on the
                    // same embed is the request the popover shows; set apart
                    // once the text has changed (C1-1).
                    string requestKey = ShownEmbedKey(
                        shown.Place,
                        _tab.Path,
                        savedHash,
                        editorSession.Revision,
                        _session.InteractionGeneration(),
                        shown.SpanStartByte,
                        shown.SpanEndByte);
                    int generation = ++_embedGeneration;
                    _embedRequestKey = requestKey;
                    TakeRequest(link, shown.SpanStartByte, shown.SpanEndByte, refresh: false, shown.Place);
                    _replaying = true;
                    _replaySourcePath = carry.SourcePath;
                    try
                    {
                        PublishEmbedPreview(
                            generation,
                            requestKey,
                            _tab.Path,
                            savedHash,
                            editorSession.Revision,
                            _session.InteractionGeneration(),
                            shown.SourceLine,
                            link.TargetRaw,
                            outcome);
                    }
                    finally
                    {
                        _replaying = false;
                        _replaySourcePath = null;
                    }

                    follow = IsPopoverOpen;
                    break;
                }
        }

        if (!IsPopoverOpen)
        {
            return;
        }

        _pressScope = carry.PressScope;
        _followOpening = follow ? _pressScope : null;
        // C3-1: the turn is kept while the popover presented again shows the
        // outcome it was carried with and points where the press pointed; it
        // acts when the keys leave the content, checked again then, unless an
        // outcome this coordinator asks for after it shows the target first.
        if (carry.Turn is { } turn
            && _presentation is { Link: { } replayedLink, Outcome: { } replayedOutcome }
            && ReferenceEquals(replayedOutcome, shown.Outcome)
            && string.Equals(ComposeAnchoredTarget(replayedLink), turn.AnchoredTarget, StringComparison.Ordinal)
            && PointsWhereThePressPointed(turn.Path, null))
        {
            _pendingTurn = new PendingTurn(replayedOutcome, _pressScope, turn, _embedGeneration);
            if (!_contentHoldsTheKeys)
            {
                TakeThePendingTurn();
            }
        }
    }

    /// <summary>CB-38c option B (the owner's answer to Call 1): the popover's
    /// host says whether the keys are in the popover's content. A refresh or a
    /// press that would collapse or rebuild what holds them waits until they
    /// leave it: a refresh's outcome first, then a press's turn, which an
    /// outcome asked for after it that shows the target has dropped (C3-1). A
    /// closed popover has no content to hold them (E13).</summary>
    internal void PopoverContentKeys(bool inside)
    {
        if (_disposed || !IsPopoverOpen || _contentHoldsTheKeys == inside)
        {
            return;
        }

        _contentHoldsTheKeys = inside;
        if (inside)
        {
            return;
        }

        if (_whenTheKeysLeave is { } waiting)
        {
            _whenTheKeysLeave = null;
            waiting();
        }

        TakeThePendingTurn();
    }

    /// <summary>CB-38c (C3-1): a press's turn that waited for the keys, taken
    /// now (<see cref="TurnTheCardOnItsPress"/>).</summary>
    private void TakeThePendingTurn()
    {
        if (_pendingTurn is { } turn)
        {
            _pendingTurn = null;
            TurnTheCardOnItsPress(turn);
        }
    }

    /// <summary>CB-38c (C3-1, D4): the card's own Open source or Jump to source
    /// found its target gone while the keys were in the content; the sentence
    /// was said then, and the card turns to core's unavailable outcome now, with
    /// nothing said and Open source kept. It turns only in the opening it was
    /// pressed in, while the popover shows the outcome it showed then, for the
    /// same anchored target, and points where the press pointed (C2-1);
    /// otherwise nothing changes and nothing is said. An outcome asked for
    /// after the press that shows the target has dropped it already
    /// (<see cref="PublishEmbedPreview"/>). In a coordinator a reload put in
    /// place it is the carried turn, checked the same way.</summary>
    private void TurnTheCardOnItsPress(PendingTurn turn)
    {
        if (!StillTheOpening(turn.Opening)
            || _presentation is not { Link: { } link, Outcome: { } outcome } shown
            || !ReferenceEquals(outcome, turn.Outcome)
            || !string.Equals(ComposeAnchoredTarget(link), turn.Checked.AnchoredTarget, StringComparison.Ordinal)
            || !PointsWhereThePressPointed(turn.Checked.Path, null))
        {
            return;
        }

        _presentation = shown with
        {
            Kind = PopoverShows.Unavailable,
            Outcome = new EmbedPreviewOutcome.Unavailable(turn.Checked.Reason),
        };
        PresentUnavailableEmbed(link.TargetRaw, shown.SourceLine, turn.Checked.Reason, speak: false, keepSourcePath: turn.Checked.Path);
    }

    /// <summary>Whether a refresh resolved to what the popover shows, wherever
    /// the embed sits in the note: the same anchored target (D1), and the same
    /// resolved data, body and card data (core's resolution, each image's
    /// source bytes by their hash, each nested reason, computed with the card
    /// on the worker, D11), or the same unavailable reason. No A11yEvent is
    /// built here and no card's title is read (the trigger ledger and the
    /// embed-title census): the reasons and the resolved data compare as
    /// records.</summary>
    private bool SameOutcome(PopoverPresentation shown, EmbedPreviewOutcome outcome) =>
        shown.Outcome is EmbedPreviewOutcome current
        && shown.Link is { } shownLink
        && _requestLink is { } requestLink
        && string.Equals(ComposeAnchoredTarget(shownLink), ComposeAnchoredTarget(requestLink), StringComparison.Ordinal)
        && (current, outcome) switch
        {
            (EmbedPreviewOutcome.Unavailable { Reason: var a }, EmbedPreviewOutcome.Unavailable { Reason: var b }) => Equals(a, b),
            (EmbedPreviewOutcome.Shown { Content: var a }, EmbedPreviewOutcome.Shown { Content: var b }) =>
                Equals(a.Resolved, b.Resolved)
                    && string.Equals(a.Body, b.Body, StringComparison.Ordinal)
                    && string.Equals(a.Signature, b.Signature, StringComparison.Ordinal),
            _ => false,
        };

    /// <summary>CB-38c Design 7 (Call 8): Open source and a card's Jump to
    /// source check, off the dispatcher, that their target is still there
    /// before they open it. A check that throws opens the target as before
    /// (D10): the workspace's open says what failed. The answer comes back at
    /// Input priority to this coordinator, or, when a reload replaced it while
    /// the check was out, to the tab's current one (D25), with the opening it
    /// was pressed in and the embed the popover showed (E7).</summary>
    private void OpenSourceAfterACheck(string path, string? nestedTarget)
    {
        object? scope = _pressScope;
        string? pressed = _presentation?.Link is { } shownLink ? ComposeAnchoredTarget(shownLink) : null;
        TrackWorker(Task.Run(() =>
        {
            bool gone;
            try
            {
                if (_backgroundFaultForTests?.Invoke(EditorInteractionWorkerKind.SourceCheck) is Exception injected)
                {
                    throw injected;
                }

                gone = _session.CanonicalPath(path) is null;
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                gone = false;
            }

            if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            {
                return;
            }

            _ = _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!_disposed)
                {
                    AnswerTheSourceCheck(path, nestedTarget, gone, scope, pressed);
                }
                else if (_tab.EditorInteractions is { } current && !ReferenceEquals(current, this))
                {
                    current.AnswerTheSourceCheck(path, nestedTarget, gone, scope, pressed);
                }
            }));
        }));
    }

    /// <summary>The press's answer, acted on only in the popover it was pressed
    /// in, while that popover shows the embed it showed then (E7) and still
    /// points where the press pointed (C2-1); otherwise it is dropped, and the
    /// reader presses again in what the popover shows now. A target there is
    /// opened. A nested card's target that is gone has its unavailable
    /// sentence said and the card is unchanged. The card's own target that is
    /// gone has core's unavailable outcome said; the card turns to it with
    /// Open source kept, at once, or, while the keys are in the popover's
    /// content (the card's own Jump to source, D4), once they leave it
    /// (<see cref="TurnTheCardOnItsPress"/>).</summary>
    private void AnswerTheSourceCheck(string path, string? nestedTarget, bool gone, object? scope, string? pressed)
    {
        SourceChecksAnsweredForTests++;
        // #2129: an answer that comes while this popover's open is under way
        // (a Save pumps with the window enabled, and a held Enter presses Open
        // source again) is dropped: the open under way is the press's. Open
        // source stays on, so the keys stay where they are.
        if (_disposed
            || _openingSource
            || !IsPopoverOpen
            || !ReferenceEquals(scope, _pressScope)
            || (pressed is not null
                && (_presentation?.Link is not { } showing
                    || !string.Equals(ComposeAnchoredTarget(showing), pressed, StringComparison.Ordinal)))
            || !PointsWhereThePressPointed(path, nestedTarget))
        {
            return;
        }

        if (!gone)
        {
            OpenTheCheckedTarget(path);
            return;
        }

        if (nestedTarget is not null)
        {
            PresentUnavailableEmbed(
                nestedTarget,
                sourceLine: 0,
                new EmbedUnresolvedReason.TargetNotFound(nestedTarget),
                onTheCard: false);
            return;
        }

        if (_presentation is not { Link: { } link } shown)
        {
            OpenTheCheckedTarget(path);
            return;
        }

        // Core's reason for a target that is not there names the embed's
        // whole target, its anchor included, as a resolve does.
        string anchored = ComposeAnchoredTarget(link);
        var reason = new EmbedUnresolvedReason.TargetNotFound(anchored);
        if (_contentHoldsTheKeys)
        {
            // C3-1: the turn waits as data, so a reload's carry can hand it on.
            // Only a card or an unavailable outcome has Open source to press.
            PresentUnavailableEmbed(link.TargetRaw, shown.SourceLine, reason, onTheCard: false);
            if (shown.Outcome is { } outcome)
            {
                _pendingTurn = new PendingTurn(outcome, _pressScope, new CarriedTurn(anchored, path, reason), _embedGeneration);
            }

            return;
        }

        _presentation = shown with
        {
            Kind = PopoverShows.Unavailable,
            Outcome = new EmbedPreviewOutcome.Unavailable(reason),
        };
        PresentUnavailableEmbed(link.TargetRaw, shown.SourceLine, reason, speak: true, keepSourcePath: path);
    }

    /// <summary>#2129 (the owner's answer of 2026-12-28): a checked target is
    /// opened with the popover still open, so the unsaved prompt of a note
    /// with unsaved changes comes up over it while the keys are still on what
    /// was pressed. An open into this tab closes the popover once the tab
    /// carries the target's name (its item and its editor's name change before
    /// its document is raised) and before the popover's buttons are handed to
    /// the tab's next coordinator: the keys then move first into the editor
    /// under the name of the note that opened. An open the prompt refused
    /// leaves the popover open with the keys where they were. Any other open
    /// closes it after, as before; a switch to another tab has closed it
    /// already. A target that is this tab's own note replaces nothing and
    /// meets no prompt, so the popover closes first, as before: the keys land
    /// before the open says where it went, and do not cut that sentence. While
    /// the open is under way a second answer is dropped
    /// (<see cref="AnswerTheSourceCheck"/>), and an open that throws closes the
    /// popover, as the close before the open did.</summary>
    private void OpenTheCheckedTarget(string path)
    {
        if (OpensTheNoteItself(_tab.Item, path))
        {
            ClosePopover(requestFocus: false);
            _navigate(new EditorNavigationRequest(path, null, null));
            return;
        }

        // The close in the listener relies on the order the tab's ReplaceItem
        // raises in (WorkspaceViewModel.cs): NotifyItemChanged gives the editor
        // the target's name first, then EditorDocument is raised, then
        // EditorInteractions hands the popover's buttons to the tab's next
        // coordinator. Closed at the EditorDocument raise, the popover turns
        // Open source off while the button is still bound to this command, so
        // the keys move first, into the editor under the target's name. If
        // that order moves, ClosingSurfaceKeysTests' Discard fact goes red.
        // The document, not the item, says whether an open replaced the note: a
        // rename that arrives while the prompt is up changes the item alone.
        ICSharpCode.AvalonEdit.Document.TextDocument? pressedOn = _tab.EditorDocument;
        System.ComponentModel.PropertyChangedEventHandler renamed = (_, e) =>
        {
            if (string.Equals(e.PropertyName, nameof(WorkspaceTabViewModel.EditorDocument), StringComparison.Ordinal)
                && IsPopoverOpen
                && !ReferenceEquals(_tab.EditorDocument, pressedOn))
            {
                ClosePopover(requestFocus: false);
            }
        };
        bool completed = false;
        _openingSource = true;
        _tab.PropertyChanged += renamed;
        try
        {
            _navigate(new EditorNavigationRequest(path, null, null));
            completed = true;
        }
        finally
        {
            _tab.PropertyChanged -= renamed;
            _openingSource = false;
            if (!completed && IsPopoverOpen)
            {
                ClosePopover(requestFocus: false);
            }
        }

        if (_disposed || !IsPopoverOpen)
        {
            return;
        }

        bool refusedAtThePrompt = _tab.IsDirty
            && ReferenceEquals(_tab.EditorDocument, pressedOn)
            && !string.Equals(_tab.Path, path, StringComparison.OrdinalIgnoreCase);
        if (!refusedAtThePrompt)
        {
            ClosePopover(requestFocus: false);
        }
    }

    /// <summary>#2129: whether opening <paramref name="path"/> from
    /// <paramref name="shown"/> replaces nothing and meets no prompt.</summary>
    internal static bool OpensTheNoteItself(WorkspaceItemState shown, string path) =>
        string.Equals(shown.Path, path, StringComparison.OrdinalIgnoreCase);

    /// <summary>CB-38c C2-1 (Codex round 2): whether the popover still points
    /// where the press pointed. The card's own Open source or Jump to source
    /// pressed on <see cref="PopoverSourcePath"/>, which a refresh moves when
    /// the embed resolves to another note and keeps when the target is gone
    /// (Call 8); a nested card's Jump to source pressed on a nested card of its
    /// target on that path, which a card built again may no longer hold. The
    /// paths compare as the card spelled them.</summary>
    private bool PointsWhereThePressPointed(string path, string? nestedTarget) =>
        nestedTarget is null
            ? string.Equals(PopoverSourcePath, path, StringComparison.Ordinal)
            : HoldsNestedCard(PopoverEmbedRoot, nestedTarget, path);

    private static bool HoldsNestedCard(EditorEmbedPreviewNode? node, string nestedTarget, string path) =>
        node is not null
        && node.Parts.Any(part => part.Nested is { } nested
            && ((string.Equals(nested.NestedTarget, nestedTarget, StringComparison.Ordinal)
                    && string.Equals(nested.SourcePath, path, StringComparison.Ordinal))
                || HoldsNestedCard(nested, nestedTarget, path)));

    private bool FollowLink(EditorSemanticSpan span)
    {
        if (_tab.IsDirty)
        {
            AnnounceSaveBeforeInteraction();
            return true;
        }
        if (!EnsureArtifactCacheReady(announceWhenUnavailable: true)
            || !RequireCurrentSavedNote())
        {
            return true;
        }

        OutgoingLink? link = LinkRecordFor(span, expectEmbed: span.Kind is EditorSpanKind.Image);
        if (link is null)
        {
            _announce(new A11yEvent.LinkUnresolved("link at cursor"));
            return true;
        }

        if (link.IsExternal)
        {
            string destination = ComposeAnchoredTarget(link);
            _announce(!ExternalLinkPolicy.IsLaunchable(destination)
                ? new A11yEvent.ExternalLinkUnsupported(destination)
                : _openExternal(destination) ? new A11yEvent.ExternalLinkOpened()
                : new A11yEvent.ExternalLinkFailed(destination));
            return true;
        }

        if (link.IsUnresolved || string.IsNullOrWhiteSpace(link.TargetPath))
        {
            _announce(new A11yEvent.LinkUnresolved(link.TargetRaw));
            return true;
        }

        _navigate(new EditorNavigationRequest(
            link.TargetPath,
            link.TargetAnchor,
            null));
        return true;
    }

    /// <summary>Ctrl+E's preview of the embed at <paramref name="span"/>; or,
    /// for CB-38c's loading preview asked for again after an outside change
    /// (<paramref name="followed"/>), the embed it shows or the embed the
    /// follow proved it to be, without the gesture's checks and with no focus
    /// request.</summary>
    private bool PreviewEmbed(
        EditorSemanticSpan? span,
        (OutgoingLink Link, int SourceLine, uint Start, uint End, EmbedPlace? Place)? followed = null)
    {
        OutgoingLink? link;
        int sourceLine;
        uint startByte;
        uint endByte;
        EmbedPlace? place;
        if (followed is { } found)
        {
            if (_tab.SavedContentHash is null || _tab.EditorSession is null)
            {
                return true;
            }

            (link, sourceLine, startByte, endByte, place) = found;
        }
        else
        {
            if (_tab.IsDirty)
            {
                AnnounceSaveBeforeInteraction();
                return true;
            }
            if (!EnsureArtifactCacheReady(announceWhenUnavailable: true)
                || !RequireCurrentSavedNote())
            {
                return true;
            }

            link = LinkRecordFor(span!, expectEmbed: true);
            if (link is null)
            {
                HostLog.WriteUiAutomationDiagnostic(
                    HostDiagnosticEvent.EditorEmbedPreviewRejectedNoLink);
                _announce(new A11yEvent.NoResolvedEmbedAtCursor());
                return true;
            }

            sourceLine = _tab.EditorDocument!.GetLineByOffset(span!.StartUtf16).LineNumber;
            startByte = span.StartByte;
            endByte = span.EndByte;
            place = new EmbedPlace(
                _tab.EditorDocument.Text,
                span.StartUtf16,
                span.StartUtf16 + span.LengthUtf16,
                EmbedsOnLine(_tab.EditorSession!, _tab.EditorDocument, sourceLine));
        }

        string path = _tab.Path;
        string savedHash = _tab.SavedContentHash!;
        long revision = _tab.EditorSession!.Revision;
        ulong sessionGeneration = _session.InteractionGeneration();
        string requestKey = followed is null
            ? RequestKey(path, savedHash, revision, sessionGeneration, startByte, endByte)
            : ShownEmbedKey(place, path, savedHash, revision, sessionGeneration, startByte, endByte);
        if (string.Equals(_embedRequestKey, requestKey, StringComparison.Ordinal)
            || (IsPopoverOpen
                && string.Equals(
                    _activeEmbedRequestKey,
                    requestKey,
                    StringComparison.Ordinal)))
        {
            return true;
        }

        // #1279: a new request supersedes the one in flight — its walk is
        // cancelled in core, not merely left to finish unobserved.
        _embedResolve?.Cancel();
        var resolve = new CoreRequestCancellation();
        _embedResolve = resolve;
        int generation = ++_embedGeneration;
        _embedRequestKey = requestKey;
        PopoverTitle = $"Loading embed preview — source line {sourceLine}";
        PopoverBody = "Resolving embedded content…";
        PopoverAutomationName =
            $"Loading embed preview for {link.TargetRaw}, source line {sourceLine}.";
        PopoverImage = null;
        PopoverEmbedRoot = null;
        PopoverSourcePath = null;
        HostLog.WriteUiAutomationDiagnostic(
            HostDiagnosticEvent.EditorEmbedPreviewOpened);
        TakeRequest(link, startByte, endByte, refresh: false, place);
        _requestAskedAgain = followed is not null;
        _presentation = new PopoverPresentation(
            PopoverShows.Loading, link, sourceLine, startByte, endByte, place, null, 0, null, false);
        // C3-2: a preview asked for again stays in the opening it is asked
        // for in, so the follow queued with it still acts there.
        OpenPopover(requestFocus: followed is null, newOpening: followed is null || !IsPopoverOpen);
        TrackWorker(Task.Run(() => ResolveEmbedPreview(
            generation,
            requestKey,
            path,
            savedHash,
            revision,
            sessionGeneration,
            sourceLine,
            link,
            resolve)));
        return true;
    }

    /// <summary>Retire the current preview request: nothing it returns
    /// may publish, and its core walk is cancelled (#1279).</summary>
    private void RetireEmbedRequest()
    {
        _embedGeneration++;
        _embedRequestKey = null;
        _activeEmbedRequestKey = null;
        CoreRequestCancellation? retired = _embedResolve;
        _embedResolve = null;
        retired?.Cancel();
    }

    /// <summary>How many preview workers stopped on a cancelled walk and
    /// published nothing (#1279 test seam).</summary>
    internal int EmbedResolvesCancelledForTests =>
        Volatile.Read(ref _embedResolvesCancelledForTests);

    private readonly Lock _workersGate = new();
    private readonly HashSet<Task> _liveWorkers = [];

    /// <summary>Track a background worker until it finishes (#1279, codex
    /// round 3): a fact waits for every worker to have run to its end —
    /// retries and a cancelled walk included — before it drains the
    /// dispatcher and asserts what was published.</summary>
    private void TrackWorker(Task worker)
    {
        lock (_workersGate)
        {
            _liveWorkers.Add(worker);
        }
        worker.ContinueWith(
            finished =>
            {
                lock (_workersGate)
                {
                    _liveWorkers.Remove(finished);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>#1279 test seam: background workers not yet finished.</summary>
    internal int LiveWorkersForTests
    {
        get
        {
            lock (_workersGate)
            {
                return _liveWorkers.Count;
            }
        }
    }

    /// <summary>A resolved preview card. <paramref name="Resolved"/> is what
    /// it resolved to, as data (#1278): core words the card's title from it
    /// for the announcement, the visible header and the popover's name, so
    /// the host carries no title of its own.</summary>
    /// <remarks>Plan 47 CB-38c (D11, D23, E11): <paramref name="Signature"/> is
    /// what core resolved, as data: the resolution's targets, headings and
    /// text, each image's alt and source bytes by their hash, and each nested
    /// embed's reason, with each image's decode outcome on the built card,
    /// computed with the card on the worker, so a refresh compares strings on
    /// the dispatcher and never reads pixels.</remarks>
    private sealed record EmbedPreviewContent(
        ResolvedEmbed Resolved,
        string Body,
        string? SourcePath,
        ImageSource? Image,
        EditorEmbedPreviewNode Root,
        string Signature);

    /// <summary>What one preview resolve produced (W7-7 R-8): a card to
    /// show, or the reason there is none. Never neither — the reason is the
    /// resolver's own, or, when the resolver threw, a ReadError carrying
    /// the error's detail as core renders it.</summary>
    private abstract record EmbedPreviewOutcome
    {
        internal sealed record Shown(EmbedPreviewContent Content) : EmbedPreviewOutcome;

        internal sealed record Unavailable(EmbedUnresolvedReason Reason) : EmbedPreviewOutcome;
    }

    private void ResolveEmbedPreview(
        int generation,
        string requestKey,
        string path,
        string savedHash,
        long revision,
        ulong sessionGeneration,
        int sourceLine,
        OutgoingLink link,
        CoreRequestCancellation resolve)
    {
        EmbedPreviewOutcome outcome;
        try
        {
            if (_backgroundFaultForTests?.Invoke(
                    EditorInteractionWorkerKind.EmbedPreview) is Exception injected)
            {
                throw injected;
            }
            EmbedPreviewResolution preview = _session.ResolveEmbedPreview(
                path,
                ComposeAnchoredTarget(link),
                link.DisplayText,
                resolve.Token);
            outcome = preview.Resolution is EmbedResolution.Unresolved unresolved
                ? new EmbedPreviewOutcome.Unavailable(unresolved.Reason)
                : new EmbedPreviewOutcome.Shown(
                    BuildEmbedPreview(preview.Resolution, preview.Truncated));
        }
        catch (VaultException.Cancelled)
        {
            // #1279: the request was retired and core stopped its walk.
            // There is no outcome to publish — the worker simply stops.
            Interlocked.Increment(ref _embedResolvesCancelledForTests);
            return;
        }
        catch (VaultException error)
        {
            // A resolver that throws (a corrupt or unavailable index fails
            // core's first lookup) still has a reason, as on mac's preview
            // (AppState.requestEmbedPreview): ReadError with the error's
            // detail — core's rendering, never the binding's field dump.
            outcome = new EmbedPreviewOutcome.Unavailable(
                new EmbedUnresolvedReason.ReadError(SlateUniffiMethods.VaultErrorDetail(error)));
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException
                and not StackOverflowException
                and not AccessViolationException)
        {
            // Anything else is not core's error to word: its own message
            // is the detail, mac's localizedDescription arm.
            outcome = new EmbedPreviewOutcome.Unavailable(
                new EmbedUnresolvedReason.ReadError(FailureDetail.Of(exception)));
        }
        finally
        {
            resolve.Finish();
        }

        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            return;
        }

        _dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => PublishEmbedPreview(
                generation,
                requestKey,
                path,
                savedHash,
                revision,
                sessionGeneration,
                sourceLine,
                link.TargetRaw,
                outcome)));
    }

    private void PublishEmbedPreview(
        int generation,
        string requestKey,
        string path,
        string savedHash,
        long revision,
        ulong sessionGeneration,
        int sourceLine,
        string targetRaw,
        EmbedPreviewOutcome outcome)
    {
        if (_disposed
            || generation != _embedGeneration
            || !string.Equals(_embedRequestKey, requestKey, StringComparison.Ordinal)
            || !string.Equals(_tab.Path, path, StringComparison.Ordinal)
            || !string.Equals(_tab.SavedContentHash, savedHash, StringComparison.Ordinal)
            || _tab.EditorSession!.Revision != revision
            || _session.InteractionGeneration() != sessionGeneration)
        {
            return;
        }

        // Plan 47 CB-38c (option B, the owner's answer to Call 1): a refresh
        // after an outside change is said with nothing, as a carried outcome
        // presented again is. A refresh that resolved to what the card shows
        // changes nothing; one that only moved the embed keeps the card and
        // names its new line; one that would rebuild the card under the keys
        // waits until they leave it.
        bool refresh = _requestIsRefresh;
        // C3-2: a preview asked for again after an outside change is said only
        // while the keys are in the popover; the reader did not ask for it
        // again, as for a refresh.
        bool silent = refresh || _replaying || (_requestAskedAgain && !_popoverHoldsTheKeys);
        // C3-1 (red team 2's M1): the newer state wins. An outcome that shows
        // the target, for a request asked after a press's turn was answered,
        // drops the turn with nothing said, however it is handled below
        // (unchanged, moved, waiting for the keys, or presented); an
        // unavailable outcome agrees with the press and keeps it. An outcome
        // lands only while the note's bytes, the editor's text and the
        // session's generation it was asked at still stand (above), and a
        // change a press's check could see runs a scan, which moves that
        // generation, so the outcome that decides is always asked after it.
        if (_pendingTurn is { } turn && generation > turn.Answered && outcome is EmbedPreviewOutcome.Shown)
        {
            _pendingTurn = null;
        }

        if (refresh)
        {
            RefreshesSettledForTests++;
        }
        if (refresh && _presentation is { } presented && SameOutcome(presented, outcome))
        {
            if (presented.SourceLine == sourceLine)
            {
                _requestIsRefresh = false;
                _embedRequestKey = null;
                _activeEmbedRequestKey = requestKey;
                _presentation = presented with
                {
                    SpanStartByte = _requestStart,
                    SpanEndByte = _requestEnd,
                    Place = _requestPlace,
                };
                return;
            }

            // Only the embed's place moved: the same card under a header that
            // names its new line, nothing in the content touched.
            outcome = (EmbedPreviewOutcome)presented.Outcome!;
        }
        else if (refresh && _contentHoldsTheKeys)
        {
            // The keys are in the popover's content, which this outcome would
            // collapse or rebuild: it waits until they leave, and is presented
            // then if nothing newer superseded it, with the session generation
            // it was resolved at (D17).
            _whenTheKeysLeave = () =>
            {
                if (generation == _embedGeneration)
                {
                    _requestIsRefresh = true;
                    PublishEmbedPreview(generation, requestKey, path, savedHash, revision, sessionGeneration, sourceLine, targetRaw, outcome);
                }
            };
            return;
        }

        _requestIsRefresh = false;
        _whenTheKeysLeave = null;
        _embedRequestKey = null;
        _activeEmbedRequestKey = requestKey;
        if (_requestLink is { } requestLink)
        {
            _presentation = new PopoverPresentation(
                outcome is EmbedPreviewOutcome.Shown ? PopoverShows.Card : PopoverShows.Unavailable,
                requestLink,
                sourceLine,
                _requestStart,
                _requestEnd,
                _requestPlace,
                outcome,
                0,
                null,
                false);
        }

        // W7-7 R-8 (#1251): the outcome is announced here, when the result
        // lands — focus has sat on Close since the open, where the pane's
        // name is not read, and announcing at open would have said
        // "Loading". A superseded result returned above, unspoken.
        if (outcome is EmbedPreviewOutcome.Unavailable { Reason: var reason })
        {
            // A refresh keeps Open source shown, so no button goes off under
            // the keys; its press answers (Call 8).
            PresentUnavailableEmbed(
                targetRaw,
                sourceLine,
                reason,
                speak: !silent,
                keepSourcePath: refresh ? PopoverSourcePath : _replaying ? _replaySourcePath : null);
            return;
        }
        if (outcome is not EmbedPreviewOutcome.Shown { Content: var content })
        {
            return;
        }

        // #1278: the event carries WHAT the embed resolved to, and core
        // words everything a reader meets from it: the visible header's
        // title (after which only the source-line locator follows), the
        // popover's UIA name — the announcement itself, as for every other
        // popover outcome (contract 40 R-8) — and the announcement.
        var shown = new A11yEvent.EmbedPreviewShown(targetRaw, content.Resolved);
        PopoverTitle = WithSourceLineLocator(
            SlateUniffiMethods.ResolvedEmbedTitle(content.Resolved),
            sourceLine);
        PopoverBody = content.Body;
        PopoverAutomationName = SlateUniffiMethods.A11yRender(shown).Text;
        PopoverImage = content.Image;
        PopoverEmbedRoot = content.Root;
        PopoverSourcePath = content.SourcePath;
        if (!silent)
        {
            _announce(shown);
        }
    }

    /// <summary>The host's one addition to a card title (#1278): the
    /// popover header's source-line locator, appended here and nowhere else
    /// (EmbedPreviewTitleCensus pins this helper and its one caller).</summary>
    private static string WithSourceLineLocator(string coreTitle, int sourceLine) =>
        $"{coreTitle} — source line {sourceLine}";

    /// <summary>The whole unavailable outcome (W7-7 R-8): core words it
    /// from the resolver's semantic reason, and the popover's body and
    /// name ARE that rendering. The text a reader lands on, the name a
    /// reader asks for and the announcement cannot drift apart, and none
    /// of them is host copy — the card's Describe wording stays on the
    /// embeds leaf and nested cards, off this surface.</summary>
    /// <remarks>Plan 47 CB-38c: a refresh after an outside change presents
    /// with nothing said (<paramref name="speak"/>), and a refresh or a press
    /// keeps Open source shown (<paramref name="keepSourcePath"/>), so no
    /// button goes off under the keys. A nested card's Jump to source on a
    /// target that is gone says the outcome for that target and leaves the
    /// card as it is (<paramref name="onTheCard"/> false), so the event keeps
    /// this one construction.</remarks>
    private void PresentUnavailableEmbed(
        string targetRaw,
        int sourceLine,
        EmbedUnresolvedReason reason,
        bool speak = true,
        string? keepSourcePath = null,
        bool onTheCard = true)
    {
        var unavailable = new A11yEvent.EmbedPreviewUnavailable(targetRaw, reason);
        if (onTheCard)
        {
            string sentence = SlateUniffiMethods.A11yRender(unavailable).Text;
            PopoverTitle = $"Embed preview unavailable — source line {sourceLine}";
            PopoverBody = sentence;
            PopoverAutomationName = sentence;
            PopoverImage = null;
            PopoverEmbedRoot = null;
            PopoverSourcePath = keepSourcePath;
        }

        if (speak)
        {
            _announce(unavailable);
        }
    }

    /// <summary>W7-7 R-8 test seam: the unavailable surface through the
    /// same presenter the publish uses, for a reason a top-level preview
    /// cannot produce through the resolver (the depth limit).</summary>
    internal void PresentUnavailableEmbedForTests(
        string targetRaw,
        int sourceLine,
        EmbedUnresolvedReason reason)
    {
        ThrowIfDisposed();
        OpenPopover(requestFocus: false);
        PresentUnavailableEmbed(targetRaw, sourceLine, reason);
    }

    /// <summary>#1635 test seam: the popover's card, built on the calling
    /// thread, where a fact's per-thread decode seams reach it. The
    /// popover's own resolve always runs on the pool.</summary>
    internal static EditorEmbedPreviewNode BuildEmbedPreviewForTests(
        EmbedResolution resolution,
        bool truncated) =>
        BuildEmbedPreview(resolution, truncated).Root;

    private static EmbedPreviewContent BuildEmbedPreview(
        EmbedResolution resolution,
        bool truncated)
    {
        // The popover gets its own per-card decoded budget (round 5):
        // a single card of many tiny nested images must not allocate
        // unbounded bitmaps here either. Its SVG decodes share one deadline
        // (#1635), as a card's nested images decode one after another.
        long spent = 0;
        EditorEmbedPreviewNode root = BuildEmbedNode(
            resolution,
            depth: 0,
            cost => TryReserveDecodedBytes(
                ref spent, cost, MaxDecodedImageBytesPerCard),
            SvgDecodeDeadline.ForProjection());
        string body = string.Empty;
        if (truncated)
        {
            body += PreviewTruncatedMessage;
            root = root with
            {
                Parts = root.Parts
                    .Append(new EditorEmbedPreviewPart(
                        PreviewTruncatedMessage.TrimStart(),
                        null))
                    .ToArray(),
            };
        }

        return new EmbedPreviewContent(
            ResolvedEmbeds.Of(resolution)
                ?? throw new System.Diagnostics.UnreachableException(),
            body,
            root.SourcePath,
            root.Image,
            root,
            ResolutionSignature(resolution, truncated, root));
    }

    /// <summary>CB-38c test seam (E11): the signature a card built as
    /// <paramref name="root"/> from <paramref name="resolution"/> carries.</summary>
    internal static string EmbedSignatureForTests(EmbedResolution resolution, bool truncated, EditorEmbedPreviewNode root) =>
        ResolutionSignature(resolution, truncated, root);

    /// <summary>Plan 47 CB-38c (D11, D23, E11): what core resolved, as a hash
    /// of its data, and what the card built from it shows of each image's
    /// decode: whether it has a picture, whether it is a warning, and its
    /// text (the image's type, or why it is not shown). Every field is
    /// length-prefixed, a nested reason field by field, so no two cards spell
    /// the same string.</summary>
    private static string ResolutionSignature(EmbedResolution resolution, bool truncated, EditorEmbedPreviewNode root)
    {
        var text = new StringBuilder();
        AppendResolution(resolution, text);
        _ = text.Append(truncated ? "|truncated" : "|whole");
        AppendBuilt(root, text);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static void SignatureField(StringBuilder text, string? value) =>
        text.Append(value?.Length ?? -1).Append(':').Append(value).Append('|');

    /// <summary>The built card's decode outcomes, node by node; no title is
    /// read (EmbedPreviewTitleCensus).</summary>
    private static void AppendBuilt(EditorEmbedPreviewNode node, StringBuilder text)
    {
        _ = text.Append("built{").Append(node.Image is null ? '-' : '+').Append(node.IsWarning ? '!' : '.').Append('|');
        foreach (EditorEmbedPreviewPart part in node.Parts)
        {
            SignatureField(text, part.Text);
            if (part.Nested is { } nested)
            {
                AppendBuilt(nested, text);
            }
        }

        _ = text.Append('}');
    }

    /// <summary>An unresolved reason, its kind and each of its fields.</summary>
    private static void AppendReason(EmbedUnresolvedReason reason, StringBuilder text)
    {
        switch (reason)
        {
            case EmbedUnresolvedReason.TargetNotFound notFound:
                _ = text.Append("target-not-found|");
                SignatureField(text, notFound.Target);
                break;
            case EmbedUnresolvedReason.HeadingNotFound heading:
                _ = text.Append("heading-not-found|");
                SignatureField(text, heading.TargetPath);
                SignatureField(text, heading.Heading);
                break;
            case EmbedUnresolvedReason.BlockNotFound block:
                _ = text.Append("block-not-found|");
                SignatureField(text, block.TargetPath);
                SignatureField(text, block.BlockId);
                break;
            case EmbedUnresolvedReason.DepthLimitReached:
                _ = text.Append("depth-limit|");
                break;
            case EmbedUnresolvedReason.ReadError error:
                _ = text.Append("read-error|");
                SignatureField(text, error.Message);
                break;
            default:
                SignatureField(text, reason.GetType().Name);
                break;
        }
    }

    private static void AppendResolution(EmbedResolution resolution, StringBuilder text)
    {
        switch (resolution)
        {
            case EmbedResolution.FullNote full:
                _ = text.Append("note|");
                SignatureField(text, full.TargetPath);
                SignatureField(text, full.Text);
                AppendNested(full.Nested, text);
                break;
            case EmbedResolution.Section section:
                _ = text.Append("section|");
                SignatureField(text, section.TargetPath);
                SignatureField(text, section.Heading);
                SignatureField(text, section.Text);
                AppendNested(section.Nested, text);
                break;
            case EmbedResolution.Block block:
                _ = text.Append("block|");
                SignatureField(text, block.TargetPath);
                SignatureField(text, block.BlockId);
                SignatureField(text, block.Text);
                break;
            case EmbedResolution.Image image:
                _ = text.Append("image|");
                SignatureField(text, image.TargetPath);
                SignatureField(text, image.Mime);
                SignatureField(text, image.Alt);
                SignatureField(text, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image.Bytes)));
                break;
            case EmbedResolution.Unresolved unresolved:
                _ = text.Append("unresolved|");
                AppendReason(unresolved.Reason, text);
                break;
            default:
                SignatureField(text, resolution.GetType().Name);
                break;
        }
    }

    private static void AppendNested(IReadOnlyList<NestedEmbed> nested, StringBuilder text)
    {
        _ = text.Append('[');
        foreach (NestedEmbed item in nested)
        {
            _ = text.Append(item.ByteOffsetInParent).Append(',').Append(item.ByteEndInParent).Append(',');
            _ = text.Append(item.RawTarget.Length).Append(':').Append(item.RawTarget).Append('{');
            AppendResolution(item.Resolution, text);
            _ = text.Append('}');
        }

        _ = text.Append(']');
    }

    /// <summary>The decoded-pixel bound for one built card (W4-2
    /// round 5): a valid preview may hold ~128 nested images whose
    /// ENCODED bytes are tiny but decode to ~5 MB each at the 1120px
    /// bound — enforcement must happen BEFORE pixels are allocated,
    /// so the decoder reserves each image's bounded cost from its
    /// header and elides the image when the budget is spent.</summary>
    internal const long MaxDecodedImageBytesPerCard = 64L * 1024 * 1024;

    /// <summary>Saturating cost of a decode: header dimensions are
    /// attacker-controlled Int32s, so the product can overflow long
    /// (round 7) — an overflowed or non-positive cost saturates to
    /// long.MaxValue so every reservation refuses it.</summary>
    internal static long SaturatingDecodeCost(
        long width, long height, long bytesPerPixel)
    {
        if (width <= 0 || height <= 0 || bytesPerPixel <= 0)
        {
            return long.MaxValue;
        }
        try
        {
            return checked(width * height * bytesPerPixel);
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }

    /// <summary>The one reservation predicate both the panel batch
    /// and the popover card use: subtraction-compared so the
    /// accumulator can never be poisoned by overflow, and refusal
    /// leaves it untouched (round 7).</summary>
    internal static bool TryReserveDecodedBytes(
        ref long spent, long cost, long limit)
    {
        if (cost <= 0 || cost > limit - spent)
        {
            return false;
        }
        spent += cost;
        return true;
    }

    /// <summary>W4-2: the embeds LEAF renders the same card tree the
    /// Ctrl+E popover builds — one composition for the embed name
    /// shapes, nested splicing, image decode, and unresolved
    /// descriptions. <paramref name="reserveDecodedBytes"/> is asked
    /// before every image decode with the bounded decoded cost; a
    /// false return elides that image with a loud warning body. The card's
    /// SVG decodes share <paramref name="deadline"/> when there is one
    /// (#1635).</summary>
    internal static EditorEmbedPreviewNode BuildEmbedPreviewNode(
        EmbedResolution resolution,
        Func<long, bool>? reserveDecodedBytes = null,
        SvgDecodeDeadline? deadline = null) =>
        BuildEmbedNode(resolution, depth: 0, reserveDecodedBytes, deadline);

    private static EditorEmbedPreviewNode BuildEmbedNode(
        EmbedResolution resolution,
        int depth,
        Func<long, bool>? reserveDecodedBytes = null,
        SvgDecodeDeadline? deadline = null)
    {
        if (depth >= 3)
        {
            const string message =
                "Embed depth limit reached. Open source to view deeper nested content.";
            return new EditorEmbedPreviewNode(
                message,
                [],
                null,
                null,
                IsDisclosure: false,
                InitiallyExpanded: false,
                IsWarning: true);
        }

        // #1278: a resolved card's title is core's words for what it
        // resolved to — the same title the preview's announcement speaks —
        // so the embeds leaf, nested cards and the popover share one
        // composition that no host literal takes part in. Each card's title
        // IS the core call (EmbedPreviewTitleCensus reads it at this sink).
        // Core bounds the authored parts (a heading, an alt) for display.
        return resolution switch
        {
            EmbedResolution.FullNote full => new EditorEmbedPreviewNode(
                SlateUniffiMethods.ResolvedEmbedTitle(ResolvedEmbeds.Of(full)!),
                BuildEmbedParts(
                    full.Text, full.Nested, depth + 1, reserveDecodedBytes, deadline),
                null,
                full.TargetPath,
                IsDisclosure: true,
                InitiallyExpanded: depth == 0,
                IsWarning: false),
            EmbedResolution.Section section => new EditorEmbedPreviewNode(
                SlateUniffiMethods.ResolvedEmbedTitle(ResolvedEmbeds.Of(section)!),
                BuildEmbedParts(
                    section.Text, section.Nested, depth + 1, reserveDecodedBytes, deadline),
                null,
                section.TargetPath,
                IsDisclosure: true,
                InitiallyExpanded: depth == 0,
                IsWarning: false),
            EmbedResolution.Block block => new EditorEmbedPreviewNode(
                SlateUniffiMethods.ResolvedEmbedTitle(ResolvedEmbeds.Of(block)!),
                [new EditorEmbedPreviewPart(BoundPreviewText(block.Text), null)],
                null,
                block.TargetPath,
                IsDisclosure: true,
                InitiallyExpanded: depth == 0,
                IsWarning: false),
            EmbedResolution.Image image =>
                BuildImageNode(image, depth, reserveDecodedBytes, deadline),
            EmbedResolution.Unresolved unresolved => new EditorEmbedPreviewNode(
                Describe(unresolved.Reason),
                [],
                null,
                null,
                IsDisclosure: false,
                InitiallyExpanded: false,
                IsWarning: true),
            _ => new EditorEmbedPreviewNode(
                "The embed could not be resolved.",
                [],
                null,
                null,
                IsDisclosure: false,
                InitiallyExpanded: false,
                IsWarning: true),
        };
    }

    internal const string ImageBudgetSpentMessage =
        "Image not shown: the embed image budget for this note is spent. "
        + "Open source to view it.";

    private static EditorEmbedPreviewNode BuildImageNode(
        EmbedResolution.Image image,
        int depth,
        Func<long, bool>? reserveDecodedBytes,
        SvgDecodeDeadline? deadline)
    {
        ImageSource? decoded = DecodeImage(
            image.Bytes,
            image.Mime,
            reserveDecodedBytes,
            deadline,
            out bool budgetSpent,
            out string? failureReason);
        string body = budgetSpent
            ? ImageBudgetSpentMessage
            : decoded is null
                ? failureReason
                    ?? $"Could not decode image. MIME: {image.Mime}. "
                        + "The file may be corrupt or use an unsupported codec."
                : image.Mime;
        return new EditorEmbedPreviewNode(
            SlateUniffiMethods.ResolvedEmbedTitle(ResolvedEmbeds.Of(image)!),
            [new EditorEmbedPreviewPart(body, null)],
            decoded,
            image.TargetPath,
            IsDisclosure: true,
            InitiallyExpanded: depth == 0,
            IsWarning: decoded is null);
    }

    private static IReadOnlyList<EditorEmbedPreviewPart> BuildEmbedParts(
        string parentText,
        IReadOnlyList<NestedEmbed> nested,
        int childDepth,
        Func<long, bool>? reserveDecodedBytes = null,
        SvgDecodeDeadline? deadline = null)
    {
        if (nested.Count == 0)
        {
            return [new EditorEmbedPreviewPart(BoundPreviewText(parentText), null)];
        }

        var parts = new List<EditorEmbedPreviewPart>();
        byte[] source = Encoding.UTF8.GetBytes(parentText);
        int cursor = 0;
        foreach (NestedEmbed item in nested.OrderBy(item => item.ByteOffsetInParent))
        {
            int offset = checked((int)item.ByteOffsetInParent);
            if (offset < cursor || offset > source.Length)
            {
                continue;
            }
            if (offset > cursor)
            {
                parts.Add(new EditorEmbedPreviewPart(
                    Encoding.UTF8.GetString(source, cursor, offset - cursor),
                    null));
            }
            parts.Add(new EditorEmbedPreviewPart(
                null,
                BuildEmbedNode(item.Resolution, childDepth, reserveDecodedBytes, deadline) with
                {
                    NestedTarget = item.RawTarget,
                }));
            cursor = Math.Clamp(
                checked((int)item.ByteEndInParent),
                offset,
                source.Length);
        }
        if (cursor < source.Length)
        {
            parts.Add(new EditorEmbedPreviewPart(
                Encoding.UTF8.GetString(source, cursor, source.Length - cursor),
                null));
        }
        return parts;
    }
    private bool ShowCitation(
        EditorSemanticSpan span,
        bool announceWhenUnavailable,
        bool requestPopoverFocus)
    {
        if (_tab.IsDirty)
        {
            if (announceWhenUnavailable)
            {
                AnnounceSaveBeforeInteraction();
            }
            return false;
        }
        if (!EnsureCitationCacheReady(announceWhenUnavailable)
            || !RequireCurrentSavedNote(announceWhenUnavailable))
        {
            return false;
        }

        CitationPreview? preview = _citationsByOffset.GetValueOrDefault(span.StartByte);
        if (preview is null)
        {
            if (announceWhenUnavailable)
            {
                _announce(new A11yEvent.CitationNotLoaded());
            }
            return false;
        }

        _pendingHoveredCitationByteOffset = null;
        PresentCitation(span.StartByte, preview, requestPopoverFocus);
        return true;
    }

    /// <remarks>Plan 47 CB-38c: a citation carried into a new coordinator by a
    /// reload is presented again with nothing said (<paramref name="speak"/>)
    /// and keeps whether it was hovered (<paramref name="hovered"/>).</remarks>
    private void PresentCitation(
        uint byteOffset,
        CitationPreview preview,
        bool requestPopoverFocus,
        bool speak = true,
        bool? hovered = null)
    {
        _citationCloseTimer.Stop();
        bool isHovered = hovered ?? !requestPopoverFocus;
        _hoveredCitationByteOffset = isHovered
            ? checked((int)byteOffset)
            : null;
        _presentation = new PopoverPresentation(
            PopoverShows.Citation, null, 0, 0, 0, null, null, byteOffset, preview, isHovered);
        // W7-7 R-8 (#1251): core renders the whole sentence from the
        // preview's speech exactly as it arrived, prefix rule included, and
        // the popover's name IS that rendering — the host neither composes
        // nor doubles "Citation. ", and name and announcement cannot drift.
        var shown = new A11yEvent.CitationPopoverShown(preview.Speech);
        PopoverTitle = "Citation";
        PopoverBody = preview.Body;
        PopoverAutomationName = SlateUniffiMethods.A11yRender(shown).Text;
        PopoverImage = null;
        PopoverEmbedRoot = null;
        PopoverSourcePath = null;
        OpenPopover(requestPopoverFocus);
        if (requestPopoverFocus && speak)
        {
            // An activation lands focus on Close, where the popover's name
            // is not read, so the outcome is announced. A pointer hover is
            // not spoken over: hover keeps its unavailable states silent too.
            _announce(shown);
        }
    }

    private bool TryToggleTaskAt(int utf16Offset, EditorInteractionOrigin origin)
    {
        if (_tab.EditorDocument is null || _tab.EditorSession is null)
        {
            return false;
        }

        TaskItem? cachedTask = CachedTaskAt(utf16Offset, origin);
        if (_tab.IsDirty && cachedTask is not null)
        {
            _announce(new A11yEvent.TaskToggleUnsaved(Path.GetFileName(_tab.Path)));
            return true;
        }
        // CB-22 (#1661): a pointer on prose is silent while the note's links
        // and tasks load, as it is at the math check in ActivateAt, and asks
        // for no word when that load ends. A pointer on a checkbox still hears why
        // nothing happened, where the list in place can vouch for the click:
        // it names a checkbox there and was read from this note's saved text,
        // so only the session has moved on (any scan or core write does that
        // to every other open note). A list from an older save cannot vouch;
        // its positions may be prose now. A note changed on disk is another
        // state: its sentence is true for either origin and says what to do.
        bool knownCheckbox = cachedTask is not null
            && string.Equals(_artifactCachePath, _tab.Path, StringComparison.Ordinal)
            && string.Equals(_artifactCacheHash, _tab.SavedContentHash, StringComparison.Ordinal);
        if (!EnsureArtifactCacheReady(
                announceWhenUnavailable: true,
                announceWhileLoading: origin is EditorInteractionOrigin.Keyboard || knownCheckbox))
        {
            return true;
        }

        TaskItem? task = cachedTask ?? CachedTaskAt(utf16Offset, origin);
        if (task is null)
        {
            // The task cache describes the SAVED text: with unsaved edits it
            // cannot vouch for this line (a task typed since the save is not
            // in it), so the key asks for the save first rather than saying
            // nothing is there (WB-3 red team).
            if (_tab.IsDirty && origin is EditorInteractionOrigin.Keyboard)
            {
                AnnounceSaveBeforeInteraction();
                return true;
            }
            return NothingToActivate(origin);
        }
        if (!RequireCurrentSavedNote())
        {
            return true;
        }

        return _tab.ToggleTask(task, _announce) != TabTaskToggle.Refused;
    }

    private TaskItem? CachedTaskAt(int utf16Offset, EditorInteractionOrigin origin)
    {
        if (_tab.EditorDocument is null || _tab.EditorSession is null)
        {
            return null;
        }

        int clamped = Math.Clamp(utf16Offset, 0, _tab.EditorDocument.TextLength);
        if (origin is EditorInteractionOrigin.Pointer)
        {
            uint byteOffset = _tab.EditorSession.Utf16ToByte(clamped);
            return TaskAtCheckboxByte(byteOffset);
        }

        int line = _tab.EditorDocument.GetLineByOffset(clamped).LineNumber;
        return _tasksByLine.GetValueOrDefault(checked((uint)line));
    }
    private TaskItem? TaskAtCheckboxByte(uint byteOffset)
    {
        int low = 0;
        int high = _tasksByCheckbox.Length;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (_tasksByCheckbox[middle].CheckboxStartByte <= byteOffset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        int candidate = low - 1;
        return candidate >= 0
            && byteOffset < _tasksByCheckbox[candidate].CheckboxEndByte
                ? _tasksByCheckbox[candidate]
                : null;
    }
    private bool TryGetActionableSpan(
        int utf16Offset,
        bool includeRightEdge,
        out EditorSemanticSpan? actionable)
    {
        actionable = null;
        AvalonDocumentBufferSession? editorSession = _tab.EditorSession;
        if (editorSession is null || _tab.EditorDocument is null)
        {
            return false;
        }

        int clamped = Math.Clamp(utf16Offset, 0, _tab.EditorDocument.TextLength);
        EditorHighlightWindow window = WindowContaining(clamped, includeRightEdge);
        // Innermost first: the link at the caret is the one the UIA Hyperlink
        // tree projects there (E-9) — a wikilink nested in a Markdown link's
        // label is the inner child, and its Invoke follows the wikilink.
        EditorSemanticSpan[] containing = window.Spans
            .Where(span => span.StartUtf16 <= clamped
                && (clamped < span.StartUtf16 + span.LengthUtf16
                    || (includeRightEdge
                        && span.LengthUtf16 > 0
                        && clamped == span.StartUtf16 + span.LengthUtf16)))
            .OrderByDescending(span => clamped < span.StartUtf16 + span.LengthUtf16)
            .ThenBy(span => span.LengthUtf16)
            .ToArray();
        if (containing.Any(span => span.Kind is EditorSpanKind.CodeFence))
        {
            return false;
        }

        actionable = containing.FirstOrDefault(span =>
            span.Kind is EditorSpanKind.Wikilink
                or EditorSpanKind.Embed
                or EditorSpanKind.Tag
                or EditorSpanKind.Citation
                or EditorSpanKind.Link
                or EditorSpanKind.Image);
        return actionable is not null;
    }

    private EditorHighlightWindow WindowContaining(int utf16Offset, bool includeRightEdge)
    {
        AvalonDocumentBufferSession editorSession = _tab.EditorSession!;
        EditorHighlightWindow? retained = editorSession.LatestHighlightWindow;
        if (retained is not null
            && retained.Revision == editorSession.Revision
            && retained.AppliedStartUtf16 <= utf16Offset
            && (utf16Offset < retained.AppliedEndUtf16
                || (includeRightEdge
                    && retained.AppliedStartUtf16 < utf16Offset
                    && utf16Offset == retained.AppliedEndUtf16)))
        {
            return retained;
        }

        int start = includeRightEdge ? Math.Max(0, utf16Offset - 1) : utf16Offset;
        int end = Math.Min(_tab.EditorDocument!.TextLength, utf16Offset + 1);
        return editorSession.InspectInRange(start, end);
    }

    private bool IsInsideMathRegion(int utf16Offset)
    {
        AvalonDocumentBufferSession session = _tab.EditorSession!;
        uint byteOffset = session.Utf16ToByte(utf16Offset);
        int low = 0;
        int high = _mathRanges.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (_mathRanges[middle].StartByte <= byteOffset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        int candidate = low - 1;
        return candidate >= 0 && byteOffset < _mathRanges[candidate].EndByte;
    }

    private bool EnsureMathRangesReady(bool announceWhenUnavailable)
    {
        if (_mathRangesRevision == _tab.EditorSession!.Revision)
        {
            return true;
        }

        _mathLoadRequestedByUser |= announceWhenUnavailable;
        QueueMathRefresh(TimeSpan.Zero);
        QueueArtifactCacheRefresh();
        QueueCitationCacheRefresh();
        if (announceWhenUnavailable)
        {
            _announce(new A11yEvent.HostComposed(
                "Editor interactions are still updating; try again.",
                A11yPriority.Medium));
        }

        return false;
    }

    private void QueueMathRefresh(TimeSpan delay)
    {
        CancellationTokenSource pending;
        int generation;
        lock (_mathRefreshGate)
        {
            if (_disposed)
            {
                return;
            }

            _mathRefreshDelay?.Cancel();
            _mathRefreshDelay?.Dispose();
            pending = new CancellationTokenSource();
            _mathRefreshDelay = pending;
            generation = ++_mathRefreshGeneration;
        }

        _ = WaitAndStartMathRefreshAsync(delay, pending, generation);
    }
    private async Task WaitAndStartMathRefreshAsync(
        TimeSpan delay,
        CancellationTokenSource pending,
        int generation)
    {
        try
        {
            await Task.Delay(delay, pending.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_mathRefreshGate)
        {
            if (_disposed || !ReferenceEquals(_mathRefreshDelay, pending))
            {
                return;
            }

            _mathRefreshDelay = null;
            if (_mathWorkerRunning)
            {
                _mathRerunPending = true;
                pending.Dispose();
                return;
            }

            _mathWorkerRunning = true;
        }

        pending.Dispose();
        TrackWorker(Task.Run(() => RunMathRefreshWorker(generation)));
    }

    private async Task RunMathRefreshWorker(int generation)
    {
        while (true)
        {
            AvalonDocumentBufferSession? session = _tab.EditorSession;
            long revisionBefore = -1;
            long revisionAfter = -1;
            IReadOnlyList<EditorInteractionRange>? ranges = null;
            Exception? terminalFailure = null;
            bool aborted = false;
            for (int attempt = 1; attempt <= MaximumBackgroundRefreshAttempts; attempt++)
            {
                if (_disposed)
                {
                    aborted = true;
                    break;
                }
                try
                {
                    if (session is not null)
                    {
                        revisionBefore = session.Revision;
                        if (_backgroundFaultForTests?.Invoke(
                                EditorInteractionWorkerKind.Math) is Exception injected)
                        {
                            throw injected;
                        }
                        ranges = session.EditorInteractionMathRanges();
                        revisionAfter = session.Revision;
                        Interlocked.Increment(ref _mathRangeRefreshCountForTests);
                    }
                    terminalFailure = null;
                    break;
                }
                catch (Exception exception) when (
                    exception is not OutOfMemoryException
                        and not StackOverflowException
                        and not AccessViolationException)
                {
                    terminalFailure = exception;
                    if (_disposed)
                    {
                        aborted = true;
                        break;
                    }
                    if (attempt < MaximumBackgroundRefreshAttempts)
                    {
                        await Task.Delay(BackgroundRefreshRetryDelay).ConfigureAwait(false);
                    }
                }
            }

            if (aborted || _disposed)
            {
                lock (_mathRefreshGate)
                {
                    _mathRerunPending = false;
                    _mathWorkerRunning = false;
                }
                return;
            }

            if (terminalFailure is not null)
            {
                HostLog.Write(HostDiagnosticEvent.EditorMathRefreshFailed, terminalFailure);
            }

            int publicationGeneration = generation;
            long publicationRevisionBefore = revisionBefore;
            long publicationRevisionAfter = revisionAfter;
            if (ranges is not null
                && !_dispatcher.HasShutdownStarted
                && !_dispatcher.HasShutdownFinished)
            {
                IReadOnlyList<EditorInteractionRange> publicationRanges = ranges;
                _ = _dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => PublishMathRanges(
                        publicationGeneration,
                        publicationRevisionBefore,
                        publicationRevisionAfter,
                        publicationRanges)));
            }
            else if (terminalFailure is not null
                && !_dispatcher.HasShutdownStarted
                && !_dispatcher.HasShutdownFinished)
            {
                _ = _dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => PublishMathRefreshFailure(
                        publicationGeneration,
                        publicationRevisionBefore)));
            }

            lock (_mathRefreshGate)
            {
                if (_disposed)
                {
                    _mathWorkerRunning = false;
                    return;
                }

                if (terminalFailure is not null
                    && generation == _mathRefreshGeneration
                    && _tab.EditorSession?.Revision == revisionBefore)
                {
                    _mathRerunPending = false;
                    _mathWorkerRunning = false;
                    return;
                }

                if (_mathRerunPending)
                {
                    _mathRerunPending = false;
                    generation = _mathRefreshGeneration;
                    continue;
                }

                _mathWorkerRunning = false;
                return;
            }
        }
    }
    private void PublishMathRanges(
        int generation,
        long revisionBefore,
        long revisionAfter,
        IReadOnlyList<EditorInteractionRange> ranges)
    {
        if (_disposed
            || generation != _mathRefreshGeneration
            || revisionBefore != revisionAfter
            || revisionAfter != _tab.EditorSession!.Revision)
        {
            return;
        }

        _mathRanges = ranges;
        _mathRangesRevision = revisionAfter;
        _mathLoadRequestedByUser = false;
        if (_pendingHoverUtf16 is int pendingHover)
        {
            HoverAt(pendingHover);
        }
        _ = TryReplayPendingEmbedPreview();
    }

    private void PublishMathRefreshFailure(int generation, long revision)
    {
        if (_disposed
            || generation != _mathRefreshGeneration
            || _tab.EditorSession?.Revision != revision)
        {
            return;
        }

        bool announce = _mathLoadRequestedByUser || _pendingEmbedPreview is not null;
        _mathLoadRequestedByUser = false;
        if (_pendingEmbedPreview is not null)
        {
            CancelPendingEmbedPreview();
        }
        if (announce)
        {
            _announce(new A11yEvent.HostComposed(
                "Editor interaction classification could not be refreshed; try again.",
                A11yPriority.High));
        }
    }
    internal void RefreshMathRangesForTests()
    {
        ThrowIfDisposed();
        _dispatcher.VerifyAccess();
        lock (_mathRefreshGate)
        {
            _mathRefreshDelay?.Cancel();
            _mathRefreshDelay?.Dispose();
            _mathRefreshDelay = null;
            _mathRefreshGeneration++;
        }

        long revision = _tab.EditorSession!.Revision;
        IReadOnlyList<EditorInteractionRange> ranges =
            _tab.EditorSession.EditorInteractionMathRanges();
        Interlocked.Increment(ref _mathRangeRefreshCountForTests);
        PublishMathRanges(
            _mathRefreshGeneration,
            revision,
            _tab.EditorSession.Revision,
            ranges);
    }
    private sealed record CitationPreview(string Body, string Speech);

    private sealed record PendingEmbedPreview(
        int Generation,
        int Utf16Offset,
        string Path,
        string SavedHash,
        long Revision,
        ulong SessionGeneration);

    private sealed record InteractionArtifactSnapshot(
        Dictionary<(uint Start, uint End, bool Embed), OutgoingLink> Links,
        Dictionary<uint, TaskItem> TasksByLine,
        TaskItem[] TasksByCheckbox,
        ulong SessionGeneration,
        bool SourceCurrent);

    private sealed record CitationArtifactSnapshot(
        Dictionary<uint, CitationPreview> Previews,
        ulong SessionGeneration,
        bool SourceCurrent);

    private void QueueArtifactCacheRefresh()
    {
        string? savedHash = _tab.SavedContentHash;
        if (savedHash is null)
        {
            return;
        }

        string path = _tab.Path;
        ulong sessionGeneration = _session.InteractionGeneration();
        int generation;
        lock (_artifactCacheGate)
        {
            if (_disposed
                || (string.Equals(_artifactCachePath, path, StringComparison.Ordinal)
                    && string.Equals(_artifactCacheHash, savedHash, StringComparison.Ordinal)
                    && _artifactCacheSessionGeneration == sessionGeneration))
            {
                return;
            }
            if (_artifactCacheLoading)
            {
                _artifactCacheRerunPending = true;
                return;
            }

            _artifactCacheLoading = true;
            generation = _artifactCacheGeneration;
        }

        TrackWorker(Task.Run(() => LoadArtifactCacheAsync(
            generation,
            path,
            savedHash,
            sessionGeneration)));
    }

    private async Task LoadArtifactCacheAsync(
        int generation,
        string path,
        string savedHash,
        ulong requestedSessionGeneration)
    {
        InteractionArtifactSnapshot? snapshot = null;
        Exception? terminalFailure = null;
        for (int attempt = 1; attempt <= MaximumBackgroundRefreshAttempts; attempt++)
        {
            if (_disposed)
            {
                return;
            }
            try
            {
                if (_backgroundFaultForTests?.Invoke(
                        EditorInteractionWorkerKind.Artifact) is Exception injected)
                {
                    throw injected;
                }
                ulong generationBefore = _session.InteractionGeneration();
                FileMetadata? metadata = _session.GetFileMetadata(path);
                IReadOnlyList<TaskItem> tasks = _session.TasksForFile(path);
                Dictionary<(uint Start, uint End, bool Embed), OutgoingLink> links =
                    _session.OutgoingLinks(path).ToDictionary(
                        link => (link.SpanStart, link.SpanEnd, link.IsEmbed));
                ulong generationAfter = _session.InteractionGeneration();
                snapshot = new InteractionArtifactSnapshot(
                    links,
                    tasks.ToDictionary(task => task.Line),
                    tasks.OrderBy(task => task.CheckboxStartByte).ToArray(),
                    generationAfter,
                    generationBefore == generationAfter
                        && metadata is not null
                        && string.Equals(
                            metadata.ContentHash,
                            savedHash,
                            StringComparison.Ordinal));
                Interlocked.Increment(ref _artifactCacheLoadCountForTests);
                terminalFailure = null;
                break;
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                terminalFailure = exception;
                if (_disposed)
                {
                    return;
                }
                if (attempt < MaximumBackgroundRefreshAttempts)
                {
                    await Task.Delay(BackgroundRefreshRetryDelay).ConfigureAwait(false);
                }
            }
        }

        if (_disposed)
        {
            return;
        }

        if (terminalFailure is not null)
        {
            HostLog.Write(
                HostDiagnosticEvent.EditorArtifactCacheRefreshFailed,
                terminalFailure);
        }

        if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
        {
            _ = _dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() => PublishArtifactCache(
                    generation,
                    path,
                    savedHash,
                    requestedSessionGeneration,
                    snapshot,
                    terminalFailure is not null)));
        }
    }

    private void PublishArtifactCache(
        int generation,
        string path,
        string savedHash,
        ulong requestedSessionGeneration,
        InteractionArtifactSnapshot? snapshot,
        bool terminalFailure)
    {
        bool rerun;
        bool published = false;
        bool failedCurrentRequest;
        lock (_artifactCacheGate)
        {
            _artifactCacheLoading = false;
            bool targetMatches = generation == _artifactCacheGeneration
                && !_disposed
                && string.Equals(_tab.Path, path, StringComparison.Ordinal)
                && string.Equals(_tab.SavedContentHash, savedHash, StringComparison.Ordinal)
                && requestedSessionGeneration == _session.InteractionGeneration();
            bool currentRequest = targetMatches
                && !terminalFailure
                && snapshot is not null
                && snapshot.SessionGeneration == _session.InteractionGeneration();
            failedCurrentRequest = targetMatches && terminalFailure;
            if (currentRequest)
            {
                _artifactCachePath = path;
                _artifactCacheHash = savedHash;
                _artifactCacheSessionGeneration = snapshot!.SessionGeneration;
                _artifactCacheSourceCurrent = snapshot.SourceCurrent;
                _linksBySpan = snapshot.SourceCurrent ? snapshot.Links : [];
                _tasksByLine = snapshot.SourceCurrent ? snapshot.TasksByLine : [];
                _tasksByCheckbox = snapshot.SourceCurrent ? snapshot.TasksByCheckbox : [];
                published = true;
            }

            bool requestChanged = generation != _artifactCacheGeneration
                || !string.Equals(_tab.Path, path, StringComparison.Ordinal)
                || !string.Equals(_tab.SavedContentHash, savedHash, StringComparison.Ordinal)
                || requestedSessionGeneration != _session.InteractionGeneration()
                || (snapshot is not null
                    && snapshot.SessionGeneration != _session.InteractionGeneration());
            rerun = !_disposed
                && (requestChanged
                    || (_artifactCacheRerunPending && !failedCurrentRequest));
            _artifactCacheRerunPending = false;
        }

        if (failedCurrentRequest)
        {
            // CB-38c: a kept popover whose links could not be read keeps what
            // it shows.
            _followOpening = null;
            bool announce = _artifactLoadRequestedByUser
                || _pendingEmbedPreview is not null;
            _artifactLoadRequestedByUser = false;
            if (_pendingEmbedPreview is not null)
            {
                CancelPendingEmbedPreview();
            }
            if (announce)
            {
                _announce(new A11yEvent.HostComposed(
                    "Editor interaction data could not be refreshed; try again.",
                    A11yPriority.High));
            }
        }
        if (rerun)
        {
            QueueArtifactCacheRefresh();
        }
        if (published)
        {
            _artifactLoadRequestedByUser = false;
            _ = TryReplayPendingEmbedPreview();
            FollowTheEmbed();
        }
    }
    private void QueueCitationCacheRefresh()
    {
        string? savedHash = _tab.SavedContentHash;
        if (savedHash is null)
        {
            return;
        }

        string path = _tab.Path;
        ulong sessionGeneration = _session.InteractionGeneration();
        int generation;
        lock (_artifactCacheGate)
        {
            if (_disposed
                || (string.Equals(_citationCachePath, path, StringComparison.Ordinal)
                    && string.Equals(_citationCacheHash, savedHash, StringComparison.Ordinal)
                    && _citationCacheSessionGeneration == sessionGeneration))
            {
                return;
            }
            if (_citationCacheLoading)
            {
                _citationCacheRerunPending = true;
                return;
            }

            _citationCacheLoading = true;
            generation = _citationCacheGeneration;
        }

        TrackWorker(Task.Run(() => LoadCitationCacheAsync(
            generation,
            path,
            savedHash,
            sessionGeneration)));
    }

    private async Task LoadCitationCacheAsync(
        int generation,
        string path,
        string savedHash,
        ulong requestedSessionGeneration)
    {
        CitationArtifactSnapshot? snapshot = null;
        Exception? terminalFailure = null;
        for (int attempt = 1; attempt <= MaximumBackgroundRefreshAttempts; attempt++)
        {
            if (_disposed)
            {
                return;
            }
            try
            {
                if (_backgroundFaultForTests?.Invoke(
                        EditorInteractionWorkerKind.Citation) is Exception injected)
                {
                    throw injected;
                }
                ulong generationBefore = _session.InteractionGeneration();
                FileMetadata? metadata = _session.GetFileMetadata(path);
                Dictionary<uint, CitationPreview> previews =
                    BuildCitationPreviews(_session.ListCitationsInFile(path));
                ulong generationAfter = _session.InteractionGeneration();
                snapshot = new CitationArtifactSnapshot(
                    previews,
                    generationAfter,
                    generationBefore == generationAfter
                        && metadata is not null
                        && string.Equals(
                            metadata.ContentHash,
                            savedHash,
                            StringComparison.Ordinal));
                Interlocked.Increment(ref _citationCacheLoadCountForTests);
                terminalFailure = null;
                break;
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                terminalFailure = exception;
                if (_disposed)
                {
                    return;
                }
                if (attempt < MaximumBackgroundRefreshAttempts)
                {
                    await Task.Delay(BackgroundRefreshRetryDelay).ConfigureAwait(false);
                }
            }
        }

        if (_disposed)
        {
            return;
        }

        if (terminalFailure is not null)
        {
            HostLog.Write(
                HostDiagnosticEvent.EditorCitationCacheRefreshFailed,
                terminalFailure);
        }

        if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
        {
            _ = _dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() => PublishCitationCache(
                    generation,
                    path,
                    savedHash,
                    requestedSessionGeneration,
                    snapshot,
                    terminalFailure is not null)));
        }
    }

    private void PublishCitationCache(
        int generation,
        string path,
        string savedHash,
        ulong requestedSessionGeneration,
        CitationArtifactSnapshot? snapshot,
        bool terminalFailure)
    {
        bool rerun;
        bool published = false;
        bool failedCurrentRequest;
        lock (_artifactCacheGate)
        {
            _citationCacheLoading = false;
            bool targetMatches = generation == _citationCacheGeneration
                && !_disposed
                && string.Equals(_tab.Path, path, StringComparison.Ordinal)
                && string.Equals(_tab.SavedContentHash, savedHash, StringComparison.Ordinal)
                && requestedSessionGeneration == _session.InteractionGeneration();
            bool currentRequest = targetMatches
                && !terminalFailure
                && snapshot is not null
                && snapshot.SessionGeneration == _session.InteractionGeneration();
            failedCurrentRequest = targetMatches && terminalFailure;
            if (currentRequest)
            {
                _citationCachePath = path;
                _citationCacheHash = savedHash;
                _citationCacheSessionGeneration = snapshot!.SessionGeneration;
                _citationCacheSourceCurrent = snapshot.SourceCurrent;
                _citationsByOffset = snapshot.SourceCurrent ? snapshot.Previews : [];
                published = snapshot.SourceCurrent;
            }

            bool requestChanged = generation != _citationCacheGeneration
                || !string.Equals(_tab.Path, path, StringComparison.Ordinal)
                || !string.Equals(_tab.SavedContentHash, savedHash, StringComparison.Ordinal)
                || requestedSessionGeneration != _session.InteractionGeneration()
                || (snapshot is not null
                    && snapshot.SessionGeneration != _session.InteractionGeneration());
            rerun = !_disposed
                && (requestChanged
                    || (_citationCacheRerunPending && !failedCurrentRequest));
            _citationCacheRerunPending = false;
        }

        if (failedCurrentRequest)
        {
            bool announce = _citationLoadRequestedByUser
                || _pendingHoveredCitationByteOffset is not null;
            _citationLoadRequestedByUser = false;
            _pendingHoveredCitationByteOffset = null;
            if (announce)
            {
                _announce(new A11yEvent.HostComposed(
                    "Citation data could not be refreshed; try again.",
                    A11yPriority.High));
            }
        }
        if (published
            && _pendingHoveredCitationByteOffset is uint pending
            && _citationsByOffset.TryGetValue(pending, out CitationPreview? preview)
            && RequireCurrentSavedNote(announceWhenUnavailable: false))
        {
            _pendingHoveredCitationByteOffset = null;
            PresentCitation(pending, preview, requestPopoverFocus: false);
        }
        if (rerun)
        {
            QueueCitationCacheRefresh();
        }
        if (published)
        {
            _citationLoadRequestedByUser = false;
        }
    }
    /// <param name="announceWhenUnavailable">Say why the cache cannot be
    /// used.</param>
    /// <param name="announceWhileLoading">CB-22 (#1661): the same for the
    /// loading state alone, where it differs: false keeps a load the call
    /// starts unspoken, now and when it ends. Unset, it follows
    /// <paramref name="announceWhenUnavailable"/>.</param>
    private bool EnsureArtifactCacheReady(bool announceWhenUnavailable, bool? announceWhileLoading = null)
    {
        bool sayLoading = announceWhileLoading ?? announceWhenUnavailable;
        ulong sessionGeneration = _session.InteractionGeneration();
        bool matches = _tab.SavedContentHash is { } savedHash
            && string.Equals(_artifactCachePath, _tab.Path, StringComparison.Ordinal)
            && string.Equals(_artifactCacheHash, savedHash, StringComparison.Ordinal)
            && _artifactCacheSessionGeneration == sessionGeneration;
        if (matches)
        {
            if (_artifactCacheSourceCurrent)
            {
                return true;
            }
            if (announceWhenUnavailable)
            {
                AnnounceReloadBeforeInteraction();
            }
            return false;
        }

        _artifactLoadRequestedByUser |= sayLoading;
        QueueArtifactCacheRefresh();
        if (sayLoading)
        {
            _announce(new A11yEvent.HostComposed(
                "Editor interactions are still loading; try again.",
                A11yPriority.Medium));
        }
        return false;
    }

    private bool EnsureCitationCacheReady(bool announceWhenUnavailable)
    {
        ulong sessionGeneration = _session.InteractionGeneration();
        bool matches = _tab.SavedContentHash is { } savedHash
            && string.Equals(_citationCachePath, _tab.Path, StringComparison.Ordinal)
            && string.Equals(_citationCacheHash, savedHash, StringComparison.Ordinal)
            && _citationCacheSessionGeneration == sessionGeneration;
        if (matches)
        {
            if (_citationCacheSourceCurrent)
            {
                return true;
            }
            if (announceWhenUnavailable)
            {
                AnnounceReloadBeforeInteraction();
            }
            return false;
        }

        _citationLoadRequestedByUser |= announceWhenUnavailable;
        QueueCitationCacheRefresh();
        if (announceWhenUnavailable)
        {
            _announce(new A11yEvent.HostComposed(
                "Citations are still loading; try again.",
                A11yPriority.Medium));
        }
        return false;
    }
    internal void RefreshArtifactCacheForTests()
    {
        ThrowIfDisposed();
        _dispatcher.VerifyAccess();
        string savedHash = _tab.SavedContentHash
            ?? throw new InvalidOperationException("The test tab has no saved hash.");
        ulong sessionGeneration = _session.InteractionGeneration();
        FileMetadata? metadata = _session.GetFileMetadata(_tab.Path);
        bool sourceCurrent = metadata is not null
            && string.Equals(metadata.ContentHash, savedHash, StringComparison.Ordinal);
        IReadOnlyList<TaskItem> tasks = _session.TasksForFile(_tab.Path);
        var snapshot = new InteractionArtifactSnapshot(
            _session.OutgoingLinks(_tab.Path).ToDictionary(
                link => (link.SpanStart, link.SpanEnd, link.IsEmbed)),
            tasks.ToDictionary(task => task.Line),
            tasks.OrderBy(task => task.CheckboxStartByte).ToArray(),
            sessionGeneration,
            sourceCurrent);
        Interlocked.Increment(ref _artifactCacheLoadCountForTests);
        PublishArtifactCache(
            _artifactCacheGeneration,
            _tab.Path,
            savedHash,
            sessionGeneration,
            snapshot,
            terminalFailure: false);
        PublishCitationCache(
            _citationCacheGeneration,
            _tab.Path,
            savedHash,
            sessionGeneration,
            new CitationArtifactSnapshot(
                BuildCitationPreviews(_session.ListCitationsInFile(_tab.Path)),
                sessionGeneration,
                sourceCurrent),
            terminalFailure: false);
    }
    // UIA metadata reads never classify authored Markdown or consume stale saved offsets.
    internal string? DestinationFor(EditorSemanticSpan span)
    {
        _dispatcher.VerifyAccess();
        if (_disposed || _tab.IsDirty || !_artifactCacheSourceCurrent
            || !string.Equals(_artifactCachePath, _tab.Path, StringComparison.Ordinal)
            || !string.Equals(_artifactCacheHash, _tab.SavedContentHash, StringComparison.Ordinal)
            || _artifactCacheSessionGeneration != _session.InteractionGeneration()) { return null; }
        if (span.Kind is not (EditorSpanKind.Wikilink or EditorSpanKind.Link or EditorSpanKind.Embed or EditorSpanKind.Image))
        { return null; }
        OutgoingLink? link = LinkRecordFor(span, span.Kind is EditorSpanKind.Embed or EditorSpanKind.Image);
        return link is null ? null : ComposeAnchoredTarget(link);
    }

    private OutgoingLink? LinkRecordFor(EditorSemanticSpan selected, bool expectEmbed) =>
        _linksBySpan.GetValueOrDefault(
            (selected.StartByte, selected.EndByte, expectEmbed));
    private Dictionary<uint, CitationPreview> BuildCitationPreviews(
        IReadOnlyList<CitationReference> references)
    {
        string? styleId = null;
        try
        {
            string? defaultStyle = _session.CitationsPrefs().DefaultStyle;
            if (!string.IsNullOrWhiteSpace(defaultStyle))
            {
                styleId = Path.GetFileNameWithoutExtension(defaultStyle);
            }
        }
        catch (VaultException)
        {
        }

        var previews = new Dictionary<uint, CitationPreview>(references.Count);
        foreach (CitationReference reference in references)
        {
            string body = CitationFallback(reference);
            string speech = body;
            if (styleId is not null)
            {
                try
                {
                    RenderedCitation rendered = _session.RenderCitation(reference, styleId);
                    body = rendered.VisualText;
                    speech = string.IsNullOrWhiteSpace(rendered.SpeechText)
                        ? body
                        : rendered.SpeechText;
                }
                catch (VaultException)
                {
                }
            }

            previews[reference.ByteOffset] = new CitationPreview(body, speech);
        }
        return previews;
    }
    private bool RequireCurrentSavedNote(bool announceWhenUnavailable = true)
    {
        if (_tab.IsDirty)
        {
            if (announceWhenUnavailable)
            {
                AnnounceSaveBeforeInteraction();
            }
            return false;
        }

        ulong generation = _session.InteractionGeneration();
        bool artifactMatches = _tab.SavedContentHash is { } savedHash
            && string.Equals(_artifactCachePath, _tab.Path, StringComparison.Ordinal)
            && string.Equals(_artifactCacheHash, savedHash, StringComparison.Ordinal)
            && _artifactCacheSessionGeneration == generation;
        bool citationMatches = _tab.SavedContentHash is { } citationSavedHash
            && string.Equals(_citationCachePath, _tab.Path, StringComparison.Ordinal)
            && string.Equals(_citationCacheHash, citationSavedHash, StringComparison.Ordinal)
            && _citationCacheSessionGeneration == generation;
        if ((artifactMatches && _artifactCacheSourceCurrent)
            || (citationMatches && _citationCacheSourceCurrent))
        {
            return true;
        }

        if (announceWhenUnavailable)
        {
            AnnounceReloadBeforeInteraction();
        }
        return false;
    }

    private void AnnounceSaveBeforeInteraction() =>
        _announce(new A11yEvent.HostComposed(
            $"Save {Path.GetFileName(_tab.Path)} before using this interaction.",
            A11yPriority.High));

    private void AnnounceReloadBeforeInteraction() =>
        _announce(new A11yEvent.HostComposed(
            $"Reload {Path.GetFileName(_tab.Path)} before using this interaction.",
            A11yPriority.High));
    /// <summary>The resolver target INCLUDING the anchor —
    /// OutgoingLink.TargetRaw is anchor-stripped, so resolving by it
    /// alone renders `![[note#Section]]` as the whole note (W4-2
    /// round 6). Shared by the popover and the embeds panel.</summary>
    internal static string ComposeAnchoredTarget(OutgoingLink link)
    {
        if (link.TargetAnchor is null)
        {
            return link.TargetRaw;
        }

        string marker = string.Equals(
            link.TargetAnchor.Kind,
            "block",
            StringComparison.Ordinal)
            ? "^"
            : "#";
        return link.TargetRaw + marker + link.TargetAnchor.Text;
    }

    private static string CitationFallback(CitationReference reference)
    {
        string keys = string.Join(", ", reference.Citations.Select(item => item.Key));
        return keys.Length == 0 ? reference.Raw : $"Citation: {keys}";
    }

    /// <summary>Display ceiling for AUTHORED strings that reach UI
    /// text and automation names (W4-2 round 14): activation data
    /// stays exact on the records; only what is rendered is bounded,
    /// so a megabyte link target cannot become a megabyte UIA name.</summary>
    internal static string BoundDisplayText(string value)
    {
        const int maxChars = 4096;
        if (value.Length <= maxChars)
        {
            return value;
        }
        int end = maxChars;
        if (char.IsHighSurrogate(value[end - 1]))
        {
            end--;
        }
        return string.Concat(value.AsSpan(0, end), "…");
    }

    private static string Describe(EmbedUnresolvedReason reason) => reason switch
    {
        EmbedUnresolvedReason.TargetNotFound target =>
            $"Target not found: {BoundDisplayText(target.Target)}",
        EmbedUnresolvedReason.HeadingNotFound heading =>
            $"Heading not found: {BoundDisplayText(heading.Heading)} in {heading.TargetPath}",
        EmbedUnresolvedReason.BlockNotFound block =>
            $"Block not found: {BoundDisplayText(block.BlockId)} in {block.TargetPath}",
        EmbedUnresolvedReason.DepthLimitReached =>
            "Nested embed depth limit reached.",
        EmbedUnresolvedReason.ReadError read =>
            $"Could not read embed: {BoundDisplayText(read.Message)}",
        _ => "The embed could not be resolved.",
    };

    private const int MaxEmbedPreviewCharacters = 64 * 1024;
    private const int MaxNestedEmbedNodes = 128;
    private const string PreviewTruncatedMessage =
        "\n\n… Preview truncated. Open source to read the complete content.";

    private static string BoundPreviewText(string text)
    {
        if (text.Length <= MaxEmbedPreviewCharacters)
        {
            return text;
        }
        int end = MaxEmbedPreviewCharacters;
        if (char.IsHighSurrogate(text[end - 1])
            && char.IsLowSurrogate(text[end]))
        {
            end--;
        }
        return string.Concat(text.AsSpan(0, end), PreviewTruncatedMessage);
    }

    private const int MaxPreviewImageBytes = 8 * 1024 * 1024;
    private const int MaxPreviewImageDimension = 1120;

    internal static ImageSource? DecodeImage(byte[] bytes, string? mime = null) =>
        DecodeImage(bytes, mime, reserveDecodedBytes: null, out _, out _);

    /// <summary>An unbudgeted decode that says why it failed when the
    /// reason is core's: a decode past its time budget, or one refused
    /// while the abandoned ones are at their cap (#1581). Null for an
    /// ordinary failure, whose sentence stays the caller's.</summary>
    internal static ImageSource? DecodeImage(
        byte[] bytes, string? mime, out string? failureReason) =>
        DecodeImage(bytes, mime, reserveDecodedBytes: null, out _, out failureReason);

    internal static ImageSource? DecodeImage(
        byte[] bytes,
        string? mime,
        Func<long, bool>? reserveDecodedBytes,
        out bool budgetSpent) =>
        DecodeImage(bytes, mime, reserveDecodedBytes, out budgetSpent, out _);

    /// <summary>Budgeted decode (round 5): the RESERVATION happens
    /// from the image header's bounded target dimensions, before any
    /// pixel allocation — post-decode accounting would let a card
    /// full of tiny encoded images allocate hundreds of MB first.
    /// A refused reservation reports <paramref name="budgetSpent"/>
    /// so callers can say why the image is missing, and a decode past
    /// its time budget or refused at the cap reports core's sentence in
    /// <paramref name="failureReason"/>.</summary>
    internal static ImageSource? DecodeImage(
        byte[] bytes,
        string? mime,
        Func<long, bool>? reserveDecodedBytes,
        out bool budgetSpent,
        out string? failureReason) =>
        DecodeImage(bytes, mime, reserveDecodedBytes, deadline: null, out budgetSpent, out failureReason);

    /// <summary>The budgeted decode as one image of a projection (#1635):
    /// an SVG waits no longer than what is left of
    /// <paramref name="deadline"/>, and once it is spent says the
    /// projection's sentence without entering the decoder.</summary>
    internal static ImageSource? DecodeImage(
        byte[] bytes,
        string? mime,
        Func<long, bool>? reserveDecodedBytes,
        SvgDecodeDeadline? deadline,
        out bool budgetSpent,
        out string? failureReason)
    {
        budgetSpent = false;
        failureReason = null;
        if (bytes.Length == 0 || bytes.Length > MaxPreviewImageBytes)
        {
            return null;
        }

        return IsSvgImage(bytes, mime)
            ? DecodeSvgImage(bytes, reserveDecodedBytes, deadline, ref budgetSpent, out failureReason)
            : DecodeRasterImage(bytes, reserveDecodedBytes, ref budgetSpent);
    }

    /// <summary>Whether <see cref="DecodeImage(byte[], string?, Func{long, bool}?, out bool, out string?)"/>
    /// takes these bytes down its SVG path: the only decode that can wait
    /// out its whole budget (#1581), so the reading view decodes it on its
    /// refresh's worker, not the dispatcher (#1634).</summary>
    internal static bool IsSvgImage(byte[] bytes, string? mime) =>
        string.Equals(mime, "image/svg+xml", StringComparison.OrdinalIgnoreCase)
            || bytes.AsSpan(0, Math.Min(bytes.Length, 1024)).IndexOf("<svg"u8) >= 0;

    /// <summary>Stack for the SVG decode's own thread. Rendering recurses
    /// through a document's nesting and references; <see
    /// cref="SvgPreviewGuard"/> bounds that depth, and this reservation
    /// (address space, committed only as the decode touches it) holds it
    /// many times over, whatever stack the caller has left.</summary>
    private const int SvgDecodeStackBytes = 256 * 1024 * 1024;

    /// <summary>#1581 (plan 45 XB-10b, XD3): how long a preview waits for an
    /// SVG decode. Past it the preview shows core's sentence and the decode
    /// runs on to its end in the background, unread.</summary>
    internal const int SvgDecodeBudgetSeconds = 5;

    /// <summary>While this many abandoned decodes still run, a new decode is
    /// refused with core's busy sentence, so a note of slow images cannot
    /// pile up decoder threads.</summary>
    internal const int MaxAbandonedSvgDecodes = 2;

    /// <summary>The hard ceiling on decoder threads, waited on or abandoned.
    /// The abandoned count is read before a decode starts and grows only when
    /// one is abandoned at its budget's end, so callers on several threads (a
    /// reading projection, the embeds leaf, a popover per Ctrl+E) could all
    /// pass it at once (the plan 45 XB-10b review).</summary>
    internal const int MaxLiveSvgDecodes = MaxAbandonedSvgDecodes + 2;

    /// <summary>A process's decoder threads: those still running after their
    /// caller stopped waiting, and all those running.</summary>
    internal sealed class SvgDecodeSlots
    {
        public int Abandoned;
        public int Live;

        /// <summary>The decodes these slots saw run out their whole budget
        /// (#1635): the process's own memory lives as long as the
        /// process.</summary>
        public readonly SvgDecodeTimeoutMemory TimeoutMemory = new();
    }

    private static readonly SvgDecodeSlots s_svgDecodeSlots = new();

    /// <summary>#1635 test seam: the process's own decoder slots, whose
    /// counts a fact that decodes on them waits back to.</summary>
    internal static SvgDecodeSlots ProcessSvgDecodeSlotsForTests => s_svgDecodeSlots;

    private static string? s_svgDecodeTimeExceededMessage;

    private static string? s_svgDecodeBusyMessage;

    /// <summary>Core's sentence for a decode past its budget (XB-10a's
    /// "image" form). A constant for a constant budget, so it is read once.</summary>
    internal static string SvgDecodeTimeExceededMessage =>
        s_svgDecodeTimeExceededMessage ??= SlateUniffiMethods.RenderTimeExceededMessage(
            "image", SvgDecodeBudgetSeconds);

    /// <summary>Core's sentence for a decode refused while earlier ones still
    /// run past their budget (the "image-busy" form): it never started, so it
    /// is not told it took too long (the owner's XD3 amendment on #1580,
    /// applied to images).</summary>
    internal static string SvgDecodeBusyMessage =>
        s_svgDecodeBusyMessage ??= SlateUniffiMethods.RenderTimeExceededMessage(
            "image-busy", SvgDecodeBudgetSeconds);

    private static string? s_svgDecodeCostRefusedMessage;

    /// <summary>#1610 (CB-29): core's sentence for an SVG the guard refused
    /// for what it would cost to decode (the "image-cost" form). Nothing was
    /// decoded, so it names no budget; core's form takes none. Read
    /// once.</summary>
    internal static string SvgDecodeCostRefusedMessage =>
        s_svgDecodeCostRefusedMessage ??= SlateUniffiMethods.RenderTimeExceededMessage(
            "image-cost", SvgDecodeBudgetSeconds);

    /// <summary>#1635 (CD19): how long one projection's SVG decodes may wait
    /// in all. A projection is the reading view's refresh, a Ctrl+E
    /// popover's card or the embeds leaf's batch.</summary>
    internal const int SvgProjectionDecodeDeadlineSeconds = 20;

    private static string? s_svgProjectionDecodeDeadlineMessage;

    /// <summary>Core's sentence for an SVG its projection's deadline stopped
    /// (the "note-images" form). A constant for a constant deadline, so it
    /// is read once.</summary>
    internal static string SvgProjectionDecodeDeadlineMessage =>
        s_svgProjectionDecodeDeadlineMessage ??= SlateUniffiMethods.RenderTimeExceededMessage(
            "note-images", SvgProjectionDecodeDeadlineSeconds);

    /// <summary>#1635 (CD19): how many decodes that timed out a memory keeps.
    /// Remembering one more drops the oldest of them.</summary>
    internal const int MaxRememberedSvgDecodeTimeouts = 256;

    /// <summary>#1610 (the delta merge judge's minor 4, stage 11): how many
    /// SVGs the guard refused for their cost a memory keeps, apart from the
    /// timeouts, so no number of cost refusals evicts a timeout. Remembering
    /// one more drops the oldest of them.</summary>
    internal const int MaxRememberedSvgCostRefusals = 256;

    /// <summary>#1635 (CD19): the SVG decodes that ran out their whole budget,
    /// and (#1610, the merge judge's minor 2) the SVGs the guard refused for
    /// their cost, by a hash of their bytes, oldest first. A remembered
    /// decode is refused at once with the sentence it got the first time,
    /// before the guard, a slot or a thread. Nothing clears it: it lasts as
    /// long as the <see cref="SvgDecodeSlots"/> it sits on, which for the
    /// app's own is the life of the process. Only a caller writes it, once it
    /// has abandoned the decode or the guard has refused it; never the
    /// decoder thread.</summary>
    internal sealed class SvgDecodeTimeoutMemory
    {
        private readonly Lock _gate = new();

        /// <summary>Each key, and whether the guard refused it for its cost
        /// rather than its decode timing out.</summary>
        private readonly Dictionary<string, bool> _keys = new(StringComparer.Ordinal);

        /// <summary>The timeouts and the cost refusals, each oldest first,
        /// each evicted only by its own kind.</summary>
        private readonly Queue<string> _timeouts = new();
        private readonly Queue<string> _costRefusals = new();

        /// <summary>The key a decode is remembered by: the upper-case hex of
        /// its bytes' SHA-256, a string, so the set compares by value.</summary>
        internal static string KeyOf(byte[] bytes) =>
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));

        internal int Count
        {
            get
            {
                lock (_gate)
                {
                    return _keys.Count;
                }
            }
        }

        internal bool Contains(string key)
        {
            lock (_gate)
            {
                return _keys.ContainsKey(key);
            }
        }

        /// <summary>Whether <paramref name="key"/> is remembered, and if so
        /// whether for its cost (#1610) rather than a timeout.</summary>
        internal bool TryRecall(string key, out bool forCost)
        {
            lock (_gate)
            {
                return _keys.TryGetValue(key, out forCost);
            }
        }

        /// <summary>Remembers <paramref name="key"/> as a decode that timed
        /// out, or with <paramref name="forCost"/> as an SVG the guard
        /// refused for its cost (#1610). A key already held changes nothing;
        /// one past its kind's capacity drops the oldest of that kind.</summary>
        internal void Remember(string key, bool forCost = false)
        {
            lock (_gate)
            {
                if (!_keys.TryAdd(key, forCost))
                {
                    return;
                }
                Queue<string> arrivals = forCost ? _costRefusals : _timeouts;
                arrivals.Enqueue(key);
                if (arrivals.Count > (forCost ? MaxRememberedSvgCostRefusals : MaxRememberedSvgDecodeTimeouts))
                {
                    _keys.Remove(arrivals.Dequeue());
                }
            }
        }
    }

    /// <summary>#1635 (CD19): what is left of one projection's decoding time.
    /// Each SVG decode waits for its own budget or what is left, whichever is
    /// shorter, and is charged for it, and (#1610, the merge judge's minor 2)
    /// the guard's check before it is charged the time it took; once less
    /// than a millisecond is left, the rest are refused without entering the
    /// guard or the decoder. It counts the checks and decodes only, not the
    /// work between them, so its sentence is true when it is said. A
    /// projection's decodes run on one thread, so it is not locked.</summary>
    internal sealed class SvgDecodeDeadline
    {
        private TimeSpan _left;

        internal SvgDecodeDeadline(int milliseconds) =>
            _left = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));

        /// <summary>A new projection's deadline: the app's 20 seconds, or a
        /// test's, read on the thread that makes it.</summary>
        internal static SvgDecodeDeadline ForProjection() => new(
            SvgProjectionDecodeDeadlineMillisecondsForTests
            ?? SvgProjectionDecodeDeadlineDefaultMillisecondsForTests
            ?? (SvgProjectionDecodeDeadlineSeconds * 1000));

        internal TimeSpan Left => _left;

        internal bool IsSpent => _left < TimeSpan.FromMilliseconds(1);

        /// <summary>The wait a decode whose budget is
        /// <paramref name="budget"/> milliseconds gets: its budget, or what
        /// is left when that is shorter.</summary>
        internal uint WaitFor(uint budget) =>
            (uint)Math.Min(budget, Math.Floor(_left.TotalMilliseconds));

        internal void Charge(TimeSpan spent) =>
            _left = spent >= _left ? TimeSpan.Zero : _left - spent;

        internal void Spend() => _left = TimeSpan.Zero;
    }

    // A decode's lifecycle, moved only by compare-exchange: the decoder
    // marks Reserving around its budget gate and Finished at its end; the
    // caller marks Abandoned when it stops waiting.
    private const int DecodeStateRunning = 0;
    private const int DecodeStateReserving = 1;
    private const int DecodeStateFinished = 2;
    private const int DecodeStateAbandoned = 3;

    [ThreadStatic]
    private static int? svgDecodeBudgetMillisecondsForTests;

    /// <summary>Test seam: the wait's budget, per caller thread.</summary>
    internal static int? SvgDecodeBudgetMillisecondsForTests
    {
        get => svgDecodeBudgetMillisecondsForTests;
        set => svgDecodeBudgetMillisecondsForTests = value;
    }

    /// <summary>Test seam: the budget of every decode in this process whose
    /// caller hasn't set <see cref="SvgDecodeBudgetMillisecondsForTests"/>,
    /// on any thread (#1949). The unit-test host sets it as it loads, so a
    /// slow job VM's real decode runs to its end instead of returning the
    /// timeout sentence to a fact about something else; the facts about the
    /// budget set their own or stub the wait. Never set by the app.</summary>
    internal static int? SvgDecodeBudgetDefaultMillisecondsForTests { get; set; }

    [ThreadStatic]
    private static Func<byte[], Func<long, bool>, byte[]?>? svgDecodeBodyForTests;

    /// <summary>Test seam: replaces the decode's body, run on the decoder
    /// thread like the real one and given the decode's budget gate, so a test
    /// can park a decode, make it throw, or charge the budget. Read on the
    /// caller's thread, so it reaches only that test's decodes.</summary>
    internal static Func<byte[], Func<long, bool>, byte[]?>? SvgDecodeBodyForTests
    {
        get => svgDecodeBodyForTests;
        set => svgDecodeBodyForTests = value;
    }

    [ThreadStatic]
    private static SvgDecodeSlots? svgDecodeSlotsForTests;

    /// <summary>Test seam: a caller thread's own decoder slots, in place of
    /// the process's, so a test that fills them never refuses another
    /// test's decode.</summary>
    internal static SvgDecodeSlots? SvgDecodeSlotsForTests
    {
        get => svgDecodeSlotsForTests;
        set => svgDecodeSlotsForTests = value;
    }

    [ThreadStatic]
    private static Func<SafeWaitHandle, uint, uint>? svgDecodeWaitForTests;

    /// <summary>Test seam: replaces the Win32 wait on the decode thread's
    /// completion, so a test can make it fail or end its budget. It is given
    /// the handle and the milliseconds the app's wait would take, the same
    /// arguments the real wait gets (#1635), so a fact sees each wait. Per
    /// thread: the wait runs on the caller's thread, so a test's seam only
    /// reaches the decodes that test makes. It returns <c>WaitObject0</c>
    /// only once the handle is signalled: the caller then disposes the
    /// event.</summary>
    internal static Func<SafeWaitHandle, uint, uint>? SvgDecodeWaitForTests
    {
        get => svgDecodeWaitForTests;
        set => svgDecodeWaitForTests = value;
    }

    [ThreadStatic]
    private static int? svgProjectionDecodeDeadlineMillisecondsForTests;

    /// <summary>Test seam: a projection's decode deadline, per thread, read
    /// on the thread that makes the deadline (#1635).</summary>
    internal static int? SvgProjectionDecodeDeadlineMillisecondsForTests
    {
        get => svgProjectionDecodeDeadlineMillisecondsForTests;
        set => svgProjectionDecodeDeadlineMillisecondsForTests = value;
    }

    /// <summary>Test seam: the decode deadline of every projection in this
    /// process whose thread hasn't set
    /// <see cref="SvgProjectionDecodeDeadlineMillisecondsForTests"/>, on any
    /// thread (#1635). The unit-test host leaves it open as it loads, for
    /// #1949's reason: on a slow job VM two real decodes in one fact could
    /// spend the app's 20 seconds. Never set by the app.</summary>
    internal static int? SvgProjectionDecodeDeadlineDefaultMillisecondsForTests { get; set; }

    /// <summary>Test seam: the process's own decoder slots neither answer
    /// from nor add to their timeout memory (#1635); a fact's own slots
    /// always remember. The unit-test host sets it as it loads, so one slow
    /// real decode of an SVG several facts share is not refused in every
    /// later fact. Never set by the app.</summary>
    internal static bool SvgDecodeProcessMemoryOffForTests { get; set; }

    [ThreadStatic]
    private static Func<TimeSpan, TimeSpan>? svgGuardChargeForTests;

    /// <summary>Test seam: what a projection's deadline is charged for one
    /// guard check, given the time the check took, per caller thread (#1610,
    /// the merge judge's minor 2).</summary>
    internal static Func<TimeSpan, TimeSpan>? SvgGuardChargeForTests
    {
        get => svgGuardChargeForTests;
        set => svgGuardChargeForTests = value;
    }

    /// <summary>Test seam: <see cref="SvgGuardChargeForTests"/> for every
    /// caller thread that hasn't set its own. The unit-test host sets it to
    /// charge nothing as it loads, so the exact waits #1635's facts read are
    /// not moved by a check's microseconds; the facts about the charge set
    /// their own. Never set by the app.</summary>
    internal static Func<TimeSpan, TimeSpan>? SvgGuardChargeDefaultForTests { get; set; }

    /// <summary>#1635: the sentence an SVG decode would refuse these bytes
    /// with before it decodes anything, or null. The memory first, so a
    /// remembered image says what it said the first time whatever was decoded
    /// before it; then the projection's spent deadline; then the guard's
    /// cost refusal (#1610), which the memory then keeps. It takes no slot,
    /// starts no thread and reserves no pixels; of the deadline it takes the
    /// guard's own time. A caller that refuses an SVG for its own reason, as
    /// the reading view does once its pixel pool is spent, asks it first, so
    /// the image still says these sentences (Codex round 2).</summary>
    internal static string? SvgDecodeRefusalBeforeDecoding(byte[] bytes, SvgDecodeDeadline? deadline) =>
        SvgDecodeRefusalBeforeDecoding(
            bytes, deadline, SvgDecodeSlotsForTests ?? s_svgDecodeSlots, out _, out _, out _);

    /// <summary>The checks before decoding. <paramref name="source"/> is
    /// the document as text once the guard admits it, and null when it is
    /// refused, with or without a sentence: then nothing decodes it.</summary>
    private static string? SvgDecodeRefusalBeforeDecoding(
        byte[] bytes,
        SvgDecodeDeadline? deadline,
        SvgDecodeSlots slots,
        out SvgDecodeTimeoutMemory? memory,
        out string? key,
        out string? source)
    {
        source = null;
        memory = SvgDecodeProcessMemoryOffForTests && ReferenceEquals(slots, s_svgDecodeSlots)
            ? null
            : slots.TimeoutMemory;
        // #1610 (the delta merge judge's nit 5): the hash the memory is read
        // by is charged to the projection's deadline with whatever follows
        // it, on every path, so no path hashes for free.
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        key = memory is null ? null : SvgDecodeTimeoutMemory.KeyOf(bytes);
        if (key is not null && memory!.TryRecall(key, out bool rememberedForCost))
        {
            deadline?.Charge(GuardCharge(System.Diagnostics.Stopwatch.GetElapsedTime(started)));
            HostLog.WriteDetail(
                HostDiagnosticEvent.SvgDecodeRefusedRemembered,
                rememberedForCost ? $"bytes={bytes.Length}, cost" : $"bytes={bytes.Length}");
            return rememberedForCost ? SvgDecodeCostRefusedMessage : SvgDecodeTimeExceededMessage;
        }
        if (deadline is { IsSpent: true })
        {
            deadline.Charge(GuardCharge(System.Diagnostics.Stopwatch.GetElapsedTime(started)));
            HostLog.Write(HostDiagnosticEvent.SvgDecodeRefusedPastDeadline);
            return SvgProjectionDecodeDeadlineMessage;
        }
        // #1610 (the merge judge's minor 2): the guard runs on the caller,
        // before any slot, so its own time (and the hash's) is charged to the
        // projection's deadline as a decode's is, and a refusal for cost is
        // remembered, so a note's next refresh says it without checking
        // again.
        string? refusal;
        bool forCost = false;
        try
        {
            refusal = CheckSvgBeforeDecoding(bytes, out source, out forCost);
        }
        finally
        {
            deadline?.Charge(GuardCharge(System.Diagnostics.Stopwatch.GetElapsedTime(started)));
        }
        if (forCost && key is not null)
        {
            memory!.Remember(key, forCost: true);
        }
        return refusal;
    }

    /// <summary>What a projection's deadline is charged for a guard check
    /// that took <paramref name="took"/>: that, or what a test seam
    /// says.</summary>
    private static TimeSpan GuardCharge(TimeSpan took) =>
        (SvgGuardChargeForTests ?? SvgGuardChargeDefaultForTests)?.Invoke(took) ?? took;

    /// <summary>
    /// #1610 (CB-29): <see cref="SvgPreviewGuard"/>'s verdict, on the
    /// caller, before any slot or thread. A document it refuses for what it
    /// would cost to decode, for more renders than its cap (which bounds
    /// the same work) or for spending its step budget says core's cost
    /// sentence, and <paramref name="forCost"/> is true, so the caller
    /// remembers it (the merge judge's minor 2). Any other refusal, and
    /// bytes the guard cannot read, give no sentence, so the caller says its
    /// own. The text is decoded from UTF-8 once, here, and handed to the
    /// decoder. An exception keeps the decode's own filter: a fatal one is
    /// not caught, any other is logged by its type and gives nothing, never
    /// a failed projection.
    /// </summary>
    private static string? CheckSvgBeforeDecoding(byte[] bytes, out string? source, out bool forCost)
    {
        source = null;
        forCost = false;
        string text;
        SvgRefusal refusal;
        SvgDecodeEstimate estimate;
        try
        {
            text = new UTF8Encoding(
                encoderShouldEmitUTF8Identifier: false,
                throwOnInvalidBytes: true).GetString(bytes);
            refusal = SvgPreviewGuard.Check(text, MaxPreviewImageBytes, out estimate);
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException
                and not StackOverflowException
                and not AccessViolationException)
        {
            HostLog.Write(HostDiagnosticEvent.SvgDecodeCheckFailed, exception);
            return null;
        }
        forCost = refusal is SvgRefusal.DecodeCost or SvgRefusal.RenderedElements;
        switch (refusal)
        {
            case SvgRefusal.None:
                source = text;
                return null;
            case SvgRefusal.DecodeCost when estimate.StepsSpent:
                // The guard spent its step budget (the red team's B1): no
                // estimate was reached, so the guard is the term.
                HostLog.WriteDetail(HostDiagnosticEvent.SvgDecodeRefusedForCost, "term=" + estimate.LargestTerm);
                return SvgDecodeCostRefusedMessage;
            case SvgRefusal.DecodeCost:
                HostLog.WriteDetail(
                    HostDiagnosticEvent.SvgDecodeRefusedForCost,
                    "estimateMs=" + estimate.Milliseconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)
                        + ", term=" + estimate.LargestTerm);
                return SvgDecodeCostRefusedMessage;
            case SvgRefusal.RenderedElements:
                HostLog.WriteDetail(HostDiagnosticEvent.SvgDecodeRefusedForCost, "term=renders");
                return SvgDecodeCostRefusedMessage;
            default:
                return null;
        }
    }

    private static ImageSource? DecodeSvgImage(
        byte[] bytes,
        Func<long, bool>? reserveDecodedBytes,
        SvgDecodeDeadline? deadline,
        ref bool budgetSpent,
        out string? failureReason)
    {
        SvgDecodeSlots slots = SvgDecodeSlotsForTests ?? s_svgDecodeSlots;
        // #1635 (CD19): the memory, then the projection's deadline, then the
        // guard (#1610), then the cap: core's order after the memory. The
        // memory and its key come back, so the bytes are hashed once, and so
        // does the text the guard admitted, so they are decoded once.
        failureReason = SvgDecodeRefusalBeforeDecoding(
            bytes, deadline, slots, out SvgDecodeTimeoutMemory? memory, out string? key, out string? source);
        if (failureReason is not null || source is null)
        {
            return null;
        }
        if (deadline is { IsSpent: true })
        {
            // The guard's own check spent what was left (#1610, the merge
            // judge's minor 2): no decoder starts for a wait of nothing.
            HostLog.Write(HostDiagnosticEvent.SvgDecodeRefusedPastDeadline);
            failureReason = SvgProjectionDecodeDeadlineMessage;
            return null;
        }
        if (Volatile.Read(ref slots.Abandoned) >= MaxAbandonedSvgDecodes
            || !TryTakeLiveSlot(slots))
        {
            HostLog.Write(HostDiagnosticEvent.SvgDecodeRefusedAtCap);
            failureReason = SvgDecodeBusyMessage;
            return null;
        }

        byte[]? png = null;
        bool spent = false;
        ExceptionDispatchInfo? failure = null;
        int state = DecodeStateRunning;
        // 1 once the caller's pixel pool refused this decode's raster.
        int pixelsRefused = 0;
        // Owned by the caller unless it abandons the decode; then by the
        // decoder, which disposes it at its end.
        var finished = new ManualResetEvent(initialState: false);
        Func<byte[], Func<long, bool>, byte[]?>? bodyForTests = SvgDecodeBodyForTests;
        // The budget gate, asked before the raster is allocated. The caller's
        // callback runs here while the caller waits and never after it has
        // stopped; an abandoned decode stops here, before the raster and the
        // PNG nobody would read.
        Func<long, bool> reserve = cost =>
        {
            if (Interlocked.CompareExchange(ref state, DecodeStateReserving, DecodeStateRunning)
                != DecodeStateRunning)
            {
                return false;
            }
            try
            {
                bool admitted = reserveDecodedBytes?.Invoke(cost) ?? true;
                if (!admitted)
                {
                    // Written before the state leaves Reserving, so a caller
                    // that abandons the decode after it reads it.
                    Volatile.Write(ref pixelsRefused, 1);
                }
                return admitted;
            }
            finally
            {
                Volatile.Write(ref state, DecodeStateRunning);
            }
        };
        var decoder = new Thread(
            () =>
            {
                try
                {
                    png = bodyForTests is null
                        ? RenderSvgToPng(source, reserve, out spent)
                        : bodyForTests(bytes, reserve);
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(exception);
                }
                finally
                {
                    finished.Set();
                    if (Interlocked.CompareExchange(ref state, DecodeStateFinished, DecodeStateRunning)
                        == DecodeStateAbandoned)
                    {
                        // Nobody reads this decode: release its slot and the
                        // event the caller left behind.
                        Interlocked.Decrement(ref slots.Abandoned);
                        finished.Dispose();
                    }
                    Interlocked.Decrement(ref slots.Live);
                }
            },
            SvgDecodeStackBytes)
        {
            IsBackground = true,
            Name = "Slate SVG decode",
        };
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            decoder.Start();
        }
        catch
        {
            Interlocked.Decrement(ref slots.Live);
            finished.Dispose();
            throw;
        }
        // What the finally charges the projection's deadline: the wait given
        // to a wait that timed out, and whether the caller then abandoned the
        // decode.
        uint? timedOutWait = null;
        bool abandoned = false;
        try
        {
            // A plain Win32 wait: Thread.Join and WaitHandle.WaitOne pump COM
            // and SendMessage on an STA caller. No production caller waits on
            // the dispatcher since #1634, but a caller may still be an STA,
            // where a pumped UI Automation request could re-enter what it is
            // building. The decode was synchronous before; it stays
            // synchronous, for at most its budget, or what is left of its
            // projection's deadline when that is shorter (#1635). Past it the
            // caller stops waiting (#1581). Any other result is a failed
            // wait, logged, and Join still keeps the results from being read
            // before the decode ends.
            uint budget = (uint)(SvgDecodeBudgetMillisecondsForTests
                ?? SvgDecodeBudgetDefaultMillisecondsForTests
                ?? (SvgDecodeBudgetSeconds * 1000));
            uint wait = deadline?.WaitFor(budget) ?? budget;
            bool cut = wait < budget;
            // One call for the seam and the real wait, so a fact sees the
            // milliseconds the app waits.
            Func<SafeWaitHandle, uint, uint> waitOn =
                SvgDecodeWaitForTests ?? NativeMethods.WaitForSingleObject;
            uint waited = waitOn(finished.SafeWaitHandle, wait);
            if (waited == NativeMethods.WaitTimeout)
            {
                timedOutWait = wait;
                // Counted before the decode is marked abandoned, so the
                // decoder's release can only follow the count.
                Interlocked.Increment(ref slots.Abandoned);
                if (TryAbandon(ref state))
                {
                    abandoned = true;
                    HostLog.WriteDetail(
                        HostDiagnosticEvent.SvgDecodeAbandoned,
                        cut
                            ? $"bytes={bytes.Length}, budgetMs={wait}, cutByDeadline"
                            : $"bytes={bytes.Length}, budgetMs={wait}");
                    if (cut)
                    {
                        // It never had its own budget, so it is not
                        // remembered and is not told it took too long; the
                        // deadline is spent.
                        deadline!.Spend();
                        failureReason = SvgProjectionDecodeDeadlineMessage;
                        return null;
                    }
                    // Only the caller writes the memory, and only here. A
                    // decode the caller's pixel pool refused is not
                    // remembered: the refusal belongs to that pool, and
                    // another view with pixels to spare may decode it.
                    if (Volatile.Read(ref pixelsRefused) == 0)
                    {
                        memory?.Remember(key!);
                    }
                    failureReason = SvgDecodeTimeExceededMessage;
                    return null;
                }
                // It finished first, after its event was set: read it as an
                // ordinary end.
                Interlocked.Decrement(ref slots.Abandoned);
            }
            else if (waited != NativeMethods.WaitObject0)
            {
                HostLog.Write(HostDiagnosticEvent.SvgDecodeWaitFailed);
                decoder.Join();
            }
            finished.Dispose();
            failure?.Throw();
            budgetSpent = spent;
            if (png is null)
            {
                return null;
            }
            bool alreadyReserved = false;
            return DecodeRasterImage(png, reserveDecodedBytes: null, ref alreadyReserved);
        }
        finally
        {
            if (deadline is not null)
            {
                // The decode's one end point, after its PNG conversion and a
                // failed wait's Join. An abandoned decode costs exactly the
                // wait it was given. Any other costs the time since its
                // thread started, and never less than a wait that timed out.
                TimeSpan given = TimeSpan.FromMilliseconds(timedOutWait ?? 0);
                TimeSpan taken = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                deadline.Charge(abandoned || given > taken ? given : taken);
            }
        }
    }

    /// <summary>Takes one of the process's decoder slots, or refuses at the
    /// ceiling.</summary>
    private static bool TryTakeLiveSlot(SvgDecodeSlots slots)
    {
        while (true)
        {
            int live = Volatile.Read(ref slots.Live);
            if (live >= MaxLiveSvgDecodes)
            {
                return false;
            }
            if (Interlocked.CompareExchange(ref slots.Live, live + 1, live) == live)
            {
                return true;
            }
        }
    }

    /// <summary>Marks a running decode abandoned; false when it finished
    /// first. A decode inside its budget gate is waited out with a spin,
    /// never a pumping wait: the gate runs a budget check.</summary>
    private static bool TryAbandon(ref int state)
    {
        var spin = default(SpinWait);
        while (true)
        {
            switch (Interlocked.CompareExchange(ref state, DecodeStateAbandoned, DecodeStateRunning))
            {
                case DecodeStateRunning:
                    return true;
                case DecodeStateReserving:
                    spin.SpinOnce();
                    break;
                default:
                    return false;
            }
        }
    }

    /// <summary>The Skia half of the SVG decode, on the decode thread: the
    /// parse, the raster and the PNG the WPF half decodes, of a document the
    /// guard admitted on the caller (#1610).
    /// <paramref name="reserveDecodedBytes"/> runs here while the caller
    /// waits.</summary>
    private static byte[]? RenderSvgToPng(
        string source,
        Func<long, bool>? reserveDecodedBytes,
        out bool budgetSpent)
    {
        budgetSpent = false;
        try
        {
            var document = ParseSecureSvg(source);
            if (document is null)
            {
                return null;
            }

            using var svg = new SKSvg();
            svg.Settings.EnableJavaScript = false;
            if (svg.FromSvgDocument(document) is null || svg.Picture is null)
            {
                return null;
            }

            SKRect bounds = svg.Picture.CullRect;
            if (!float.IsFinite(bounds.Width)
                || !float.IsFinite(bounds.Height)
                || bounds.Width <= 0
                || bounds.Height <= 0)
            {
                return null;
            }

            float scale = Math.Min(
                1f,
                MaxPreviewImageDimension / Math.Max(bounds.Width, bounds.Height));
            int width = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale));
            int height = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));
            // Reserve the rasterization cost BEFORE allocating; the
            // inner raster decode reuses this reservation.
            if (reserveDecodedBytes is not null
                && !reserveDecodedBytes(SaturatingDecodeCost(width, height, 4)))
            {
                budgetSpent = true;
                return null;
            }
            using var bitmap = new SKBitmap(new SKImageInfo(
                width,
                height,
                SKColorType.Bgra8888,
                SKAlphaType.Premul));
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Scale(scale);
                canvas.Translate(-bounds.Left, -bounds.Top);
                canvas.DrawPicture(svg.Picture);
                canvas.Flush();
            }
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException
                and not StackOverflowException
                and not AccessViolationException)
        {
            return null;
        }
    }

    private static class NativeMethods
    {
        internal const uint Infinite = 0xFFFFFFFF;

        internal const uint WaitObject0 = 0;

        internal const uint WaitTimeout = 0x102;

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
    }

    private static global::Svg.SvgDocument? ParseSecureSvg(string source)
    {
        var parameters = new SvgParameters(
            null,
            null,
            null,
            new SvgDocumentLoadOptions
            {
                ProcessingMode = SvgProcessingMode.SecureStatic,
                ExternalResources = SvgExternalResourcePolicy.Disabled,
                PreserveUnknownElements = false,
            });
        return SvgService.FromSvg(source, parameters);
    }

    internal static bool SecureSvgParsesForTests(string source) =>
        IsSafeSvg(source) && ParseSecureSvg(source) is not null;
    internal static bool SecureSvgAllowsResourceForTests(string resource)
    {
        const string minimal =
            "<svg xmlns='http://www.w3.org/2000/svg' width='1' height='1'/>";
        var document = ParseSecureSvg(minimal);
        return document is not null
            && SvgExternalResourceResolver.AllowsExternalResource(
                document,
                new Uri(resource, UriKind.RelativeOrAbsolute));
    }
    private static bool IsSafeSvg(string source) =>
        SvgPreviewGuard.Check(source, MaxPreviewImageBytes) == SvgRefusal.None;

    private static ImageSource? DecodeRasterImage(
        byte[] bytes,
        Func<long, bool>? reserveDecodedBytes,
        ref bool budgetSpent)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            BitmapDecoder decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnDemand);
            BitmapFrame frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0)
            {
                return null;
            }

            bool widthLimits = frame.PixelWidth >= frame.PixelHeight;
            int boundedDimension = Math.Min(
                MaxPreviewImageDimension,
                widthLimits ? frame.PixelWidth : frame.PixelHeight);
            if (reserveDecodedBytes is not null)
            {
                // Reserve PEAK allocation from the HEADER, before any
                // pixels exist. Only JPEG downsamples natively at
                // DecodePixelWidth/Height (WIC's native-scaling
                // transform — PNG has none, round 9); every other
                // codec decodes the FULL source frame first and
                // scales after, so a tiny compressed file with
                // enormous declared dimensions must be charged at
                // source size (round 6). Bytes-per-pixel comes from
                // the source format — a fixed 4 undercounts 48/64-bpp
                // images.
                long bytesPerPixel = Math.Max(
                    4, ((long)frame.Format.BitsPerPixel + 7) / 8);
                long reservedWidth;
                long reservedHeight;
                if (decoder is JpegBitmapDecoder)
                {
                    long longSide =
                        widthLimits ? frame.PixelWidth : frame.PixelHeight;
                    long shortSide =
                        widthLimits ? frame.PixelHeight : frame.PixelWidth;
                    reservedWidth = boundedDimension;
                    reservedHeight = Math.Max(
                        1,
                        (long)Math.Ceiling(
                            shortSide * ((double)boundedDimension / longSide)));
                }
                else
                {
                    reservedWidth = frame.PixelWidth;
                    reservedHeight = frame.PixelHeight;
                }
                if (!reserveDecodedBytes(SaturatingDecodeCost(
                    reservedWidth, reservedHeight, bytesPerPixel)))
                {
                    budgetSpent = true;
                    return null;
                }
            }
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (widthLimits)
            {
                image.DecodePixelWidth = boundedDimension;
            }
            else
            {
                image.DecodePixelHeight = boundedDimension;
            }
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException
                and not StackOverflowException
                and not AccessViolationException)
        {
            return null;
        }
    }
    private void OpenPopoverSource()
    {
        if (PopoverSourcePath is not { Length: > 0 } path)
        {
            return;
        }

        OpenEmbedSource(path);
    }

    /// <summary>Open source, or a card's Jump to source. Plan 47 CB-38c
    /// (Call 8): the target is checked first (<see cref="OpenSourceAfterACheck"/>);
    /// <paramref name="nestedTarget"/> is a nested card's target as its embed
    /// wrote it, null for the popover's own card.</summary>
    internal void OpenEmbedSource(string path, string? nestedTarget = null) =>
        OpenSourceAfterACheck(path, nestedTarget);

    private void ClosePopover(bool requestFocus)
    {
        int focusRequestGeneration = ++_focusRequestGeneration;
        RetireEmbedRequest();
        _popoverFocusPending = false;
        IsPopoverOpen = false;
        _hoveredCitationByteOffset = null;
        if (requestFocus)
        {
            // Escape closes from inside WPF's input pipeline. Restore focus
            // only after key routing and the bound overlay collapse finish.
            _dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() =>
                {
                    if (!_disposed
                        && focusRequestGeneration == _focusRequestGeneration
                        && !IsPopoverOpen)
                    {
                        FocusRequested?.Invoke(this, EventArgs.Empty);
                    }
                }));
        }
    }

    private void EditorSession_HighlightInvalidated(object? sender, EventArgs e)
    {
        // Plan 47 CB-38c: while the keys are in the open popover, no change to
        // this document is the reader typing here, so it is an outside change:
        // the popover stays and follows its embed once the links are read.
        bool keep = KeepsPopoverOverAnOutsideChange;
        if (!keep)
        {
            _hoveredCitationByteOffset = null;
            RetireEmbedRequest();
        }

        CancelPendingEmbedPreview();
        _mathRangesRevision = -1;
        QueueMathRefresh(TimeSpan.FromMilliseconds(250));
        if (keep)
        {
            FollowAfterAnOutsideChange();
            return;
        }

        if (IsPopoverOpen)
        {
            ClosePopover(requestFocus: false);
        }
    }

    private void OpenPopover(bool requestFocus = true, bool newOpening = true)
    {
        _focusRequestGeneration++;
        if (newOpening)
        {
            _pressScope = new object();
            _pendingTurn = null;
            _unprovedFollow = null;
        }

        _popoverFocusPending = requestFocus;
        IsPopoverOpen = true;
        if (requestFocus)
        {
            PopoverFocusRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    internal bool ConsumePopoverFocusRequest()
    {
        bool pending = _popoverFocusPending;
        _popoverFocusPending = false;
        return pending;
    }
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
