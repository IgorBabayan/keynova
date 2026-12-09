using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Keynova.Presentation.Controls;

/// <summary>A text block that emphasises the characters a search query matched.</summary>
public sealed class HighlightedTextBlock : TextBlock
{
    public static readonly StyledProperty<string?> SourceTextProperty =
        AvaloniaProperty.Register<HighlightedTextBlock, string?>(nameof(SourceText));

    public static readonly StyledProperty<IReadOnlyList<int>?> HighlightsProperty =
        AvaloniaProperty.Register<HighlightedTextBlock, IReadOnlyList<int>?>(nameof(Highlights));

    public static readonly StyledProperty<IBrush?> HighlightBrushProperty =
        AvaloniaProperty.Register<HighlightedTextBlock, IBrush?>(nameof(HighlightBrush));

    public string? SourceText
    {
        get => GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    public IReadOnlyList<int>? Highlights
    {
        get => GetValue(HighlightsProperty);
        set => SetValue(HighlightsProperty, value);
    }

    public IBrush? HighlightBrush
    {
        get => GetValue(HighlightBrushProperty);
        set => SetValue(HighlightBrushProperty, value);
    }

    /// <summary>Splits <paramref name="text"/> into alternating (segment, highlighted) runs.</summary>
    public static IReadOnlyList<(string Text, bool Highlighted)> BuildSegments(string text, IReadOnlyList<int>? highlights)
    {
        if (highlights is null || highlights.Count == 0 || text.Length == 0)
        {
            return [(text, false)];
        }

        var marked = new bool[text.Length];
        foreach (var index in highlights)
        {
            if ((uint)index < (uint)text.Length)
            {
                marked[index] = true;
            }
        }

        var segments = new List<(string, bool)>();
        var start = 0;
        for (var i = 1; i <= text.Length; i++)
        {
            if (i == text.Length || marked[i] != marked[start])
            {
                segments.Add((text[start..i], marked[start]));
                start = i;
            }
        }

        return segments;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceTextProperty || change.Property == HighlightsProperty || change.Property == HighlightBrushProperty)
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        var text = SourceText ?? string.Empty;
        if (Highlights is not { Count: > 0 })
        {
            Inlines = null;
            Text = text;
            return;
        }

        var inlines = new InlineCollection();
        foreach (var (segment, highlighted) in BuildSegments(text, Highlights))
        {
            var run = new Run(segment);
            if (highlighted)
            {
                run.FontWeight = FontWeight.SemiBold;
                if (HighlightBrush is { } brush)
                {
                    run.Foreground = brush;
                }
            }

            inlines.Add(run);
        }

        Inlines = inlines;
    }
}
