// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation.Text;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using SlateWindows.Reading;

namespace SlateWindows.Tests;

/// <summary>
/// #2067: Narrator said nothing on Ctrl+A in a WPF text field. WPF's own text range adaptor
/// answers <c>GetChildren</c> with null when the range holds no element that is an automation
/// child, and Narrator abandons a selection's announcement on it (measured on the Files filter:
/// with an empty array in its place Narrator says "body selected"). UI Automation's classic client
/// API turns the null into an empty array for every client, so no out-of-process journey can see
/// it. These facts read the provider a UI Automation request reaches, in process: the window's
/// automation root connected first, as a client's first WM_GETOBJECT connects it, then the
/// field's element provider from WPF and its Text pattern, which WPF resolves through
/// <c>AutomationPeer</c>'s private pattern table. No screen reader is involved.
/// </summary>
public sealed class TextFieldTextPatternTests
{
    /// <summary>The condition the owner attached to the private static (CB-46, 2026-12-24), in
    /// the MathML bridge's form (<c>ReadingMathTests.MathMlUiaPropertyBridgeInstalls</c>): if
    /// dotnet/wpf changes the pattern table's shape, this fails loudly here and in CI, and the
    /// reason names the break, instead of the fields going silent again.</summary>
    [Fact]
    public void TheTextPatternHookInstalls() => RunSta(() =>
    {
        TextFieldTextPattern.Initialize();
        Assert.True(
            TextFieldTextPattern.IsActive,
            $"the text fields' Text pattern hook is OFF: {TextFieldTextPattern.InactiveReason}");
    });

    /// <summary>The hook reaches the app only if startup installs it, and before the first
    /// window, so no peer is served before it.</summary>
    [Fact]
    public void StartupInstallsTheTextPatternHookBeforeAnyWindow()
    {
        string startup = File.ReadAllText(Path.Combine(SourceText.ShellSourceRoot(), "App.xaml.cs"));
        int install = startup.IndexOf("TextFieldTextPattern.Initialize();", StringComparison.Ordinal);

        Assert.True(install >= 0, "App.xaml.cs doesn't install the text fields' Text pattern hook.");
        Assert.True(
            install < startup.IndexOf("new MainWindow()", StringComparison.Ordinal),
            "the text fields' Text pattern hook installs after the main window exists.");
    }

    /// <summary>Ctrl+A's selection in a text box, and its document range, answer an empty
    /// children array where WPF's own adaptor answers null. Where WPF answers an array itself
    /// the fact skips, saying so, so a WPF update that ends the null leaves main green.</summary>
    [Fact]
    public void ASelectAllInATextBoxAnswersAnEmptyChildrenArray() => RunSta(() =>
    {
        TextFieldTextPattern.Initialize();
        var box = new TextBox { Text = "body" };
        using var shown = new ShownField(box);
        box.SelectAll();
        PumpedDispatcher.Drain();

        IRawElementProviderSimple[]? wpfs = Assert.Single(WpfsOwn(box).GetSelection()).GetChildren();
        if (wpfs is not null)
        {
            Assert.Skip($"WPF's own adaptor now answers an array ({wpfs.Length} children) for a text box's selection, so #2067's cause is gone and TextFieldTextPattern can go");
        }

        ITextProvider served = Served(box);
        ITextRangeProvider selection = Assert.Single(served.GetSelection());
        Assert.True(selection.GetText(-1) == "body", $"premise: the selection reads '{selection.GetText(-1)}'");
        IRawElementProviderSimple[]? children = selection.GetChildren();
        Assert.NotNull(children);
        Assert.Empty(children);
        Assert.Empty(Assert.IsAssignableFrom<IRawElementProviderSimple[]>(served.DocumentRange.GetChildren()));
    });

    public static TheoryData<string> Fields => new() { "text box", "read-only multi-line text box", "rich text box" };

    /// <summary>Every array-returning member of the Text pattern's two interfaces, called on a
    /// field's served pattern, a caret, the document range and Ctrl+A's selection, answers an
    /// array: a text box, the embed preview's read-only multi-line box, and a rich text box. A
    /// member added to either interface is called by the same loop.</summary>
    [Theory]
    [MemberData(nameof(Fields))]
    public void NoArrayMemberOfAFieldsServedTextPatternAnswersNull(string kind) => RunSta(() =>
    {
        TextFieldTextPattern.Initialize();
        TextBoxBase field = Field(kind);
        using var shown = new ShownField(field);
        ITextProvider served = Served(field);
        var wrong = new List<string>();

        foreach (MethodInfo member in ArrayMembers(typeof(ITextProvider)))
        {
            if (member.Invoke(served, null) is null)
            {
                wrong.Add($"ITextProvider.{member.Name}");
            }
        }

        PutTheCaretAtTheStart(field);
        PumpedDispatcher.Drain();
        CallEach(Assert.Single(served.GetSelection()), "the caret", wrong);
        CallEach(served.DocumentRange, "the document range", wrong);

        field.SelectAll();
        PumpedDispatcher.Drain();
        CallEach(Assert.Single(served.GetSelection()), "the select-all selection", wrong);

        Assert.True(wrong.Count == 0, $"{kind}: these answered null: " + string.Join("; ", wrong));
    });

    /// <summary>A range that holds elements keeps WPF's own children: the decorator answers an
    /// empty array only where WPF answers null.</summary>
    [Fact]
    public void ARangeHoldingElementsKeepsWpfsChildren() => RunSta(() =>
    {
        TextFieldTextPattern.Initialize();
        var paragraph = new Paragraph();
        paragraph.Inlines.Add(new Run("See "));
        paragraph.Inlines.Add(new Hyperlink(new Run("other")));
        paragraph.Inlines.Add(new Run(" and "));
        paragraph.Inlines.Add(new InlineUIContainer(new Button { Content = "Embedded" }));
        var rich = new RichTextBox(new FlowDocument(paragraph)) { IsReadOnly = true, IsDocumentEnabled = true };
        using var shown = new ShownField(rich);

        IRawElementProviderSimple[] wpfs = WpfsOwn(rich).DocumentRange.GetChildren();
        Assert.True(wpfs is { Length: > 0 }, "premise: WPF answers no child for a document holding a link and a button");

        IRawElementProviderSimple[] served = Served(rich).DocumentRange.GetChildren();
        Assert.True(
            served.Length == wpfs.Length,
            $"WPF answers {wpfs.Length} children, the served pattern {served.Length}");
    });

    /// <summary>The ranges the served pattern hands out come back to it as arguments: WPF's
    /// adaptor refuses any range but its own, so the decorator unwraps each one.</summary>
    [Fact]
    public void TheServedPatternTakesBackTheRangesItHandsOut() => RunSta(() =>
    {
        TextFieldTextPattern.Initialize();
        var box = new TextBox { Text = "body text" };
        using var shown = new ShownField(box);
        box.SelectAll();
        PumpedDispatcher.Drain();
        ITextProvider served = Served(box);
        ITextRangeProvider selection = Assert.Single(served.GetSelection());
        ITextRangeProvider document = served.DocumentRange;

        Assert.True(selection.Compare(document), "the select-all selection and the document range compare unequal");
        Assert.Equal(0, selection.CompareEndpoints(TextPatternRangeEndpoint.Start, document, TextPatternRangeEndpoint.Start));
        ITextRangeProvider caret = document.Clone();
        caret.MoveEndpointByRange(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.Start);
        Assert.Equal(string.Empty, caret.GetText(-1));
        ITextRangeProvider? found = document.FindText("text", false, false);
        Assert.NotNull(found);
        Assert.Equal(0, found.CompareEndpoints(TextPatternRangeEndpoint.End, document, TextPatternRangeEndpoint.End));
    });

    /// <summary>Only WPF's own text provider is decorated: WPF's adaptor is; the reading view's
    /// provider, which answers arrays itself, is not; AvalonEdit's, which the editor serves
    /// without a session and whose <c>RangeFromPoint</c> throws, is not; and an object that is
    /// no text provider passes as it is.</summary>
    [Fact]
    public void OnlyWpfsOwnTextProviderIsDecorated() => RunSta(() =>
    {
        var box = new TextBox { Text = "body" };
        using var shown = new ShownField(box);
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(box);
        ITextProvider wpfs = WpfsOwn(box);

        var decorated = Assert.IsType<TextFieldTextProvider>(TextFieldTextPattern.Decorate(peer, wpfs));
        Assert.Same(wpfs, decorated.Inner);
        var readingViews = new HeadingStyleTextProvider(wpfs);
        Assert.Same(readingViews, TextFieldTextPattern.Decorate(peer, readingViews));
        var editor = new SlateTextEditor { Text = "body" };
        AutomationPeer editorPeer = UIElementAutomationPeer.CreatePeerForElement(editor);
        ITextProvider avalonEdits = AvalonEditsOwn(editor);
        Assert.Same(avalonEdits, TextFieldTextPattern.Decorate(editorPeer, avalonEdits));
        object notText = new();
        Assert.Same(notText, TextFieldTextPattern.Decorate(peer, notText));
    });

    /// <summary>The editor without a session serves AvalonEdit's own Text pattern, whose
    /// <c>RangeFromPoint</c> throws. Ctrl+A's selection there answers AvalonEdit's own
    /// rectangles through the served pattern, as on <c>main</c>, and never reaches the
    /// rectangle bound.</summary>
    [Fact]
    public void AnEditorWithoutASessionAnswersAvalonEditsOwnRectangles() => RunSta(() =>
    {
        TextFieldTextPattern.Initialize();
        var editor = new SlateTextEditor { Text = "first line\nsecond line\n" };
        using var shown = new ShownField(editor, onTheDesktop: true);
        editor.SelectAll();
        PumpedDispatcher.Drain();
        double[] own = Assert.Single(AvalonEditsOwn(editor).GetSelection()).GetBoundingRectangles();
        Assert.True(own.Length >= 4, "premise: AvalonEdit answers no rectangle for the editor's selected lines");

        ITextRangeProvider served = Assert.Single(Served(editor).GetSelection());
        double[]? answered = null;
        Exception? thrown = Record.Exception(() => answered = served.GetBoundingRectangles());
        Assert.True(thrown is null, $"the served selection's rectangles threw: {thrown}");
        Assert.NotNull(answered);
        Assert.Equal(own, answered);
    });

    public static TheoryData<string> LongFieldHosts => new() { "in a scroll viewer", "scrolling itself" };

    /// <summary>
    /// The rectangle bound: Ctrl+A in a 3,000-line wrapping box scrolled to its middle, in a
    /// 200-pixel scroll viewer as the embed preview hosts its box, and as a box that scrolls
    /// itself. The served selection's rectangles are WPF's own, which are those of the visible
    /// lines, and come back in under a quarter of the time WPF's own walk over every line takes
    /// (measured at 459 ms and 165 ms for these two hosts). A line above the view answers none,
    /// as WPF's own does. Timed against WPF's own walk at the same offset, so it holds on a
    /// faster or slower machine; where WPF's own walk takes under 100 ms the timing is not
    /// compared and the fact skips, saying so, after the rectangles are.
    /// </summary>
    [Theory]
    [MemberData(nameof(LongFieldHosts))]
    public void ALongFieldsRectanglesAreWpfsOwnAndComeWithoutWalkingEveryLine(string host) => RunSta(() =>
    {
        TextFieldTextPattern.Initialize();
        var box = new TextBox
        {
            Text = string.Join("\n", Enumerable.Range(1, 3000).Select(index => $"Line {index} with enough words in it to wrap once the box is narrow enough to need it.")),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
        };
        ScrollViewer? viewer = null;
        if (host == "scrolling itself")
        {
            box.Height = 200;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        else
        {
            viewer = new ScrollViewer { Content = box, Height = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        using var shown = new ShownField(new Border { Child = (UIElement?)viewer ?? box, VerticalAlignment = VerticalAlignment.Top }, onTheDesktop: true);
        box.SelectAll();
        PumpedDispatcher.Drain();
        if (viewer is not null)
        {
            viewer.ScrollToVerticalOffset(viewer.ExtentHeight / 2);
        }
        else
        {
            box.ScrollToVerticalOffset(box.ExtentHeight / 2);
        }

        PumpedDispatcher.Drain();
        ITextRangeProvider served = Assert.Single(Served(box).GetSelection());
        ITextRangeProvider wpfs = Assert.Single(WpfsOwn(box).GetSelection());

        var clock = Stopwatch.StartNew();
        double[] answered = served.GetBoundingRectangles();
        long servedMs = clock.ElapsedMilliseconds;
        clock.Restart();
        double[] own = wpfs.GetBoundingRectangles();
        long wpfMs = clock.ElapsedMilliseconds;
        string what = $"{host}: the decorator {answered.Length / 4} rectangles in {servedMs} ms, WPF's own {own.Length / 4} in {wpfMs} ms";
        TestContext.Current.TestOutputHelper?.WriteLine(what);
        Assert.True(own.Length >= 8, $"premise: WPF answers fewer than two visible lines: {what}");
        Assert.True(
            answered.Length == own.Length && answered.Zip(own).All(pair => Math.Abs(pair.First - pair.Second) <= 0.5),
            $"the decorator's rectangles are not WPF's own: {what}; the decorator {string.Join(", ", answered)}; WPF {string.Join(", ", own)}");

        int[] firstLine = new[] { Served(box).DocumentRange, WpfsOwn(box).DocumentRange }.Select(line =>
        {
            line.MoveEndpointByRange(TextPatternRangeEndpoint.End, line, TextPatternRangeEndpoint.Start);
            line.ExpandToEnclosingUnit(TextUnit.Line);
            return line.GetBoundingRectangles().Length / 4;
        }).ToArray();
        Assert.True(
            firstLine[0] == 0 && firstLine[1] == 0,
            $"the first line, above the view, answers {firstLine[0]} rectangles from the decorator and {firstLine[1]} from WPF");

        if (wpfMs < 100)
        {
            Assert.Skip($"WPF's own walk is too quick on this machine to compare with: {what}");
        }

        Assert.True(servedMs * 4 < wpfMs, $"the decorator's rectangles cost what WPF's walk does: {what}");
    });

    /// <summary>A field scrolled wholly out of its scroll viewer answers no rectangles, as WPF's
    /// own does, without asking WPF.</summary>
    [Fact]
    public void AFieldScrolledOutOfItsViewerAnswersNoRectangles() => RunSta(() =>
    {
        TextFieldTextPattern.Initialize();
        var box = new TextBox { Text = "body below the view" };
        var panel = new StackPanel();
        panel.Children.Add(new Border { Height = 2000 });
        panel.Children.Add(box);
        var viewer = new ScrollViewer { Content = panel, Height = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        using var shown = new ShownField(new Border { Child = viewer, VerticalAlignment = VerticalAlignment.Top }, onTheDesktop: true);
        box.SelectAll();
        PumpedDispatcher.Drain();

        double[] own = Assert.Single(WpfsOwn(box).GetSelection()).GetBoundingRectangles();
        double[] answered = Assert.Single(Served(box).GetSelection()).GetBoundingRectangles();
        Assert.True(own.Length == 0, $"premise: WPF answers {own.Length / 4} rectangles for a box below its viewer");
        Assert.Empty(answered);
    });

    /// <summary>A field hidden by collapsing its parent, unchanged or given new text while
    /// hidden, answers its selection's rectangles as WPF's own provider does. WPF still places a
    /// point there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFieldUnderACollapsedParentAnswersWpfsOwnRectangles(bool changedWhileHidden) => RunSta(() =>
    {
        TextFieldTextPattern.Initialize();
        var box = new TextBox { Text = "body" };
        var parent = new Border { Child = box };
        using var shown = new ShownField(new Border { Child = parent, VerticalAlignment = VerticalAlignment.Top }, onTheDesktop: true);
        box.SelectAll();
        PumpedDispatcher.Drain();
        parent.Visibility = Visibility.Collapsed;
        PumpedDispatcher.Drain();
        if (changedWhileHidden)
        {
            box.Text = "body, changed while hidden";
            box.SelectAll();
            PumpedDispatcher.Drain();
        }

        double[] own = Assert.Single(WpfsOwn(box).GetSelection()).GetBoundingRectangles();
        double[] answered = Assert.Single(Served(box).GetSelection()).GetBoundingRectangles();
        Assert.Equal(own, answered);
    });

    /// <summary>WPF's <c>RangeFromPoint</c> throws <c>ArgumentException</c> when it has no valid
    /// text view or finds no position at the point. The field's selection then answers WPF's own
    /// rectangles, and nothing is thrown. The provider here is WPF's own with that one throw, since
    /// no shown field was found that makes WPF throw it.</summary>
    [Fact]
    public void AFieldWhosePointWpfCannotPlaceAnswersWpfsOwnRectangles() => RunSta(() =>
    {
        var box = new TextBox { Text = "body" };
        using var shown = new ShownField(new Border { Child = box, VerticalAlignment = VerticalAlignment.Top }, onTheDesktop: true);
        box.SelectAll();
        PumpedDispatcher.Drain();
        var inner = new PointlessProvider(WpfsOwn(box));
        double[] own = Assert.Single(inner.GetSelection()).GetBoundingRectangles();
        Assert.True(own.Length > 0, "premise: WPF answers no rectangle for a selection on screen");

        double[] answered = Assert.Single(new TextFieldTextProvider(inner, box).GetSelection()).GetBoundingRectangles();

        Assert.True(inner.Asked > 0, "premise: the provider was never asked for a point");
        Assert.Equal(own, answered);
    });

    /// <summary>WPF's own provider, whose <c>RangeFromPoint</c> throws as WPF does for a point it
    /// cannot place.</summary>
    private sealed class PointlessProvider(ITextProvider wpfs) : ITextProvider
    {
        public int Asked { get; private set; }

        public ITextRangeProvider DocumentRange => wpfs.DocumentRange;

        public SupportedTextSelection SupportedTextSelection => wpfs.SupportedTextSelection;

        public ITextRangeProvider[] GetSelection() => wpfs.GetSelection();

        public ITextRangeProvider[] GetVisibleRanges() => wpfs.GetVisibleRanges();

        public ITextRangeProvider RangeFromChild(IRawElementProviderSimple childElement) => wpfs.RangeFromChild(childElement);

        public ITextRangeProvider RangeFromPoint(Point screenLocation)
        {
            Asked++;
            throw new ArgumentException("the point cannot be placed", nameof(screenLocation));
        }
    }

    private static TextBoxBase Field(string kind) => kind switch
    {
        "text box" => new TextBox { Text = "body" },
        "read-only multi-line text box" => new TextBox
        {
            Text = "line one\nline two\nline three",
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
        },
        "rich text box" => new RichTextBox(new FlowDocument(new Paragraph(new Run("body")))),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static void PutTheCaretAtTheStart(TextBoxBase field)
    {
        switch (field)
        {
            case TextBox box:
                box.Select(0, 0);
                break;
            case RichTextBox rich:
                rich.Selection.Select(rich.Document.ContentStart, rich.Document.ContentStart);
                break;
        }
    }

    private static void CallEach(ITextRangeProvider range, string name, List<string> wrong)
    {
        foreach (MethodInfo member in ArrayMembers(typeof(ITextRangeProvider)))
        {
            if (member.Invoke(range, null) is null)
            {
                wrong.Add($"ITextRangeProvider.{member.Name} on {name}");
            }
        }
    }

    private static IEnumerable<MethodInfo> ArrayMembers(Type contract) =>
        contract.GetMethods().Where(member => member.ReturnType.IsArray && member.GetParameters().Length == 0);

    /// <summary>WPF's own provider, straight from the field's peer, never through the pattern
    /// table.</summary>
    private static ITextProvider WpfsOwn(UIElement field) =>
        Assert.IsAssignableFrom<ITextProvider>(
            UIElementAutomationPeer.CreatePeerForElement(field).GetPattern(PatternInterface.Text));

    /// <summary>The editor's own provider without a session, straight from its peer, never
    /// through the pattern table; the premise checks it is AvalonEdit's.</summary>
    private static ITextProvider AvalonEditsOwn(SlateTextEditor editor)
    {
        object? pattern = UIElementAutomationPeer.CreatePeerForElement(editor).GetPattern(PatternInterface.Text);
        Assert.True(
            pattern is ITextProvider && pattern.GetType().Assembly == typeof(ICSharpCode.AvalonEdit.TextEditor).Assembly,
            $"premise: the editor without a session serves {pattern?.GetType().FullName ?? "no Text pattern"}, not AvalonEdit's own provider");
        return (ITextProvider)pattern!;
    }

    /// <summary>The Text pattern a UI Automation request for the field reaches: WPF's element
    /// provider for the field's peer, asked for the pattern by its id, which WPF answers through
    /// its pattern table.</summary>
    private static ITextProvider Served(UIElement field)
    {
        IRawElementProviderSimple provider = ProviderDoor.Of(UIElementAutomationPeer.CreatePeerForElement(field))
            ?? throw new Xunit.Sdk.XunitException("premise: WPF gave the field no element provider; its window's automation root is not connected");
        return Assert.IsAssignableFrom<ITextProvider>(provider.GetPatternProvider(TextPatternIdentifiers.Pattern.Id));
    }

    /// <summary><c>ProviderFromPeer</c> is protected internal on <see cref="AutomationPeer"/>,
    /// so only a peer can open it; this one exists for nothing else.</summary>
    private sealed class ProviderDoor() : FrameworkElementAutomationPeer(new FrameworkElement())
    {
        internal static IRawElementProviderSimple? Of(AutomationPeer peer) => new ProviderDoor().ProviderFromPeer(peer);
    }

    /// <summary>The field in a shown window whose automation root a client's first
    /// WM_GETOBJECT has connected, as <c>NativeWindow.RequestUiaRoot</c> sends it. Off the
    /// desktop, or on it where a fact reads rectangles, as the probe of the bound did (at 40, 40,
    /// never taking the foreground).</summary>
    private sealed class ShownField : IDisposable
    {
        private readonly Window _window;

        public ShownField(UIElement field, bool onTheDesktop = false)
        {
            _window = new Window
            {
                Content = field,
                Width = 400,
                Height = 240,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Left = onTheDesktop ? 40 : -10000,
                Top = onTheDesktop ? 40 : 0,
            };
            IntPtr handle = new WindowInteropHelper(_window).EnsureHandle();
            _window.Show();
            PumpedDispatcher.Drain();
            NativeWindow.RequestUiaRoot(handle);
            PumpedDispatcher.Drain();
        }

        public void Dispose() => _window.Close();
    }

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "STA test body timed out.");
}
