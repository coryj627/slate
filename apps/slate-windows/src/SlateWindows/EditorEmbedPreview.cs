// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace SlateWindows;

internal sealed record EditorEmbedPreviewPart(
    string? Text,
    EditorEmbedPreviewNode? Nested);

internal sealed record EditorEmbedPreviewNode(
    string Title,
    IReadOnlyList<EditorEmbedPreviewPart> Parts,
    ImageSource? Image,
    string? SourcePath,
    bool IsDisclosure,
    bool InitiallyExpanded,
    bool IsWarning)
{
    /// <summary>Plan 47 CB-38c (Call 8): a nested card's target as its embed
    /// wrote it (core's <c>NestedEmbed.RawTarget</c>), so its Jump to source
    /// can say what is gone; null for a card that is not nested.</summary>
    public string? NestedTarget { get; init; }
}

/// <summary>
/// Recursive native disclosure renderer for the core EmbedResolution tree.
/// </summary>
internal sealed class EditorEmbedPreviewView : ContentControl
{
    public static readonly DependencyProperty RootProperty =
        DependencyProperty.Register(
            nameof(Root),
            typeof(EditorEmbedPreviewNode),
            typeof(EditorEmbedPreviewView),
            new PropertyMetadata(null, PreviewProperty_Changed));

    public static readonly DependencyProperty InteractionSessionProperty =
        DependencyProperty.Register(
            nameof(InteractionSession),
            typeof(EditorInteractionCoordinator),
            typeof(EditorEmbedPreviewView),
            new PropertyMetadata(null));

    /// <summary>Plan 47 CB-46 (#1955 comment 7562081049, point 1): the view is
    /// not a Tab stop. It has no peer of its own, so as a stop it sat unnamed
    /// between the popover's Open source and the card's header; its controls
    /// stay stops. It stays focusable: the popover's landing gives it the keys
    /// when its card offers no stop (CB-38b), and the embeds leaf sets it
    /// unfocusable where it hosts it.</summary>
    static EditorEmbedPreviewView() =>
        IsTabStopProperty.OverrideMetadata(
            typeof(EditorEmbedPreviewView), new FrameworkPropertyMetadata(false));

    public EditorEmbedPreviewNode? Root
    {
        get => (EditorEmbedPreviewNode?)GetValue(RootProperty);
        set => SetValue(RootProperty, value);
    }

    public EditorInteractionCoordinator? InteractionSession
    {
        get => (EditorInteractionCoordinator?)GetValue(InteractionSessionProperty);
        set => SetValue(InteractionSessionProperty, value);
    }

    /// <summary>Jump seam for hosts WITHOUT an editor interaction
    /// coordinator (the W4-2 embeds leaf): used when
    /// <see cref="InteractionSession"/> is null.</summary>
    public Action<string>? JumpToSource { get; set; }

    private static void PreviewProperty_Changed(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs) =>
        ((EditorEmbedPreviewView)dependencyObject).Rebuild();

    private EditorEmbedPreviewNode? _builtFrom;

    /// <remarks>Plan 47 CB-38c (option B, D18, E12): when the card is built
    /// again from the same note (a refresh after the note changed, or a link
    /// rewritten to another section of it), each expander the reader opened or
    /// closed keeps its state, matched by the nested targets on its way from
    /// the root and its occurrence among siblings of the same target, not by
    /// position, so a nested embed added before it does not take its state. A
    /// card from another note starts as built.</remarks>
    private void Rebuild()
    {
        var expanded = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (Content is DependencyObject old
            && _builtFrom?.SourcePath is { } before
            && string.Equals(before, Root?.SourcePath, StringComparison.Ordinal))
        {
            Walk(old, string.Empty, new Dictionary<string, int>(StringComparer.Ordinal), (place, expander) => expanded[place] = expander.IsExpanded);
        }

        Content = Root is null ? null : BuildNode(Root);
        _builtFrom = Root;
        if (Content is DependencyObject now && expanded.Count > 0)
        {
            Walk(now, string.Empty, new Dictionary<string, int>(StringComparer.Ordinal), (place, expander) =>
            {
                if (expanded.TryGetValue(place, out bool state))
                {
                    expander.IsExpanded = state;
                }
            });
        }
    }

    /// <summary>Each expander of a built card with its place: the nested
    /// targets on its way from the root (each expander's Tag), each with its
    /// occurrence among the expanders of the same target at its level.</summary>
    private static void Walk(DependencyObject element, string place, Dictionary<string, int> seen, Action<string, Expander> visit)
    {
        switch (element)
        {
            case Expander expander:
                {
                    string target = expander.Tag as string ?? string.Empty;
                    int occurrence = seen.GetValueOrDefault(target);
                    seen[target] = occurrence + 1;
                    string at = $"{place}/{target.Length}:{target}#{occurrence}";
                    visit(at, expander);
                    if (expander.Content is DependencyObject inner)
                    {
                        Walk(inner, at, new Dictionary<string, int>(StringComparer.Ordinal), visit);
                    }

                    break;
                }

            case Panel panel:
                foreach (UIElement child in panel.Children)
                {
                    Walk(child, place, seen, visit);
                }

                break;
        }
    }

    private FrameworkElement BuildNode(EditorEmbedPreviewNode node)
    {
        FrameworkElement content = BuildNodeContent(node);
        if (!node.IsDisclosure)
        {
            AutomationProperties.SetName(content, node.Title);
            return content;
        }

        // Plan 47 CB-22b: the title as a TextBlock, not a string. Fluent's header button
        // reads an underscore in a string as an access-key marker: "my_notes.md" painted
        // and named "mynotes.md", and its letter taken on the window (Alt+N, Alt+B). DS-2:
        // the title wraps, so at 14 point in a narrow pane it doesn't run under the chevron.
        // Fluent's template ignores HeaderTemplate, and Fluent's TextBlock style doesn't
        // wrap, so the wrap is set here.
        var expander = new Expander
        {
            Header = new TextBlock { Text = node.Title, TextWrapping = TextWrapping.Wrap },
            IsExpanded = node.InitiallyExpanded,
            Content = content,
            Margin = new Thickness(0, 4, 0, 4),
            // CB-38c (D18): the expander's place for a rebuild of the same card.
            Tag = node.NestedTarget,
        };
        TakesItsPresentersColour((TextBlock)expander.Header);
        AutomationProperties.SetName(expander, node.Title);
        return expander;
    }

    /// <summary>Plan 47 CB-22b: a TextBlock set as a Header or Content is the logical child of
    /// its Expander or Button and would inherit their Foreground, but Fluent's templates put
    /// their state colours (pointer over, pressed, disabled; High Contrast's Highlight and
    /// GrayText) on the ContentPresenter that draws it. So the text takes the presenter's
    /// colour, as a string's generated TextBlock does.</summary>
    private static void TakesItsPresentersColour(TextBlock text) =>
        text.SetBinding(TextBlock.ForegroundProperty, new Binding
        {
            Path = new PropertyPath(System.Windows.Documents.TextElement.ForegroundProperty),
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ContentPresenter), 1),
        });

    private FrameworkElement BuildNodeContent(EditorEmbedPreviewNode node)
    {
        var panel = new StackPanel
        {
            Margin = node.IsDisclosure
                ? new Thickness(12, 4, 0, 4)
                : new Thickness(0, 4, 0, 4),
        };
        if (node.IsWarning)
        {
            var warning = new TextBlock
            {
                Text = node.Title,
                TextWrapping = TextWrapping.Wrap,
            };
            AutomationProperties.SetName(warning, node.Title);
            panel.Children.Add(warning);
        }

        if (node.Image is not null)
        {
            var image = new Image
            {
                Source = node.Image,
                MaxWidth = 560,
                MaxHeight = 240,
                Stretch = Stretch.Uniform,
            };
            AutomationProperties.SetName(image, node.Title);
            panel.Children.Add(image);
        }

        foreach (EditorEmbedPreviewPart part in node.Parts)
        {
            if (!string.IsNullOrEmpty(part.Text))
            {
                var text = new TextBox
                {
                    Text = part.Text,
                    IsReadOnly = true,
                    // W7-7 (#1251, R-8): WPF disables caret navigation in a
                    // read-only TextBox whose caret is hidden, so Down fell
                    // through to the scroll host and a reader heard line 1
                    // again. Reading/ReadingSurface is the precedent.
                    IsReadOnlyCaretVisible = true,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 2, 0, 2),
                };
                AutomationProperties.SetName(text, "Embedded content");
                panel.Children.Add(text);
            }
            if (part.Nested is not null)
            {
                panel.Children.Add(BuildNode(part.Nested));
            }
        }

        if (node.SourcePath is { Length: > 0 } sourcePath)
        {
            var open = new Button
            {
                // CB-22b: a TextBlock, so the button's peer keeps the path's underscores in
                // the name below; with a string content it strips the first from that name.
                Content = new TextBlock { Text = "Jump to source" },
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 0),
            };
            TakesItsPresentersColour((TextBlock)open.Content);
            AutomationProperties.SetName(open, $"Jump to source: {sourcePath}");
            string? nestedTarget = node.NestedTarget;
            open.Click += (_, _) =>
            {
                if (InteractionSession is { } session)
                {
                    session.OpenEmbedSource(sourcePath, nestedTarget);
                }
                else
                {
                    JumpToSource?.Invoke(sourcePath);
                }
            };
            panel.Children.Add(open);
        }
        return panel;
    }
}
