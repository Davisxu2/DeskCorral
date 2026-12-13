using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>
/// TextBlock 附加行为：按 <see cref="QueryProperty"/> 把 <see cref="TextProperty"/> 中的命中片段渲染为强调色 Run。
/// 只重建 Inlines，零着色器；无命中时退化为单个纯文本。
/// </summary>
public static class HighlightedText
{
    private static readonly Brush DefaultHighlightBrush = CreateFrozen(Color.FromRgb(0xE8, 0xB0, 0x4A));

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(HighlightedText), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty QueryProperty = DependencyProperty.RegisterAttached(
        "Query", typeof(string), typeof(HighlightedText), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty HighlightBrushProperty = DependencyProperty.RegisterAttached(
        "HighlightBrush", typeof(Brush), typeof(HighlightedText), new PropertyMetadata(DefaultHighlightBrush, OnChanged));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);
    public static string? GetQuery(DependencyObject d) => (string?)d.GetValue(QueryProperty);
    public static void SetQuery(DependencyObject d, string? value) => d.SetValue(QueryProperty, value);
    public static Brush GetHighlightBrush(DependencyObject d) => (Brush)d.GetValue(HighlightBrushProperty);
    public static void SetHighlightBrush(DependencyObject d, Brush value) => d.SetValue(HighlightBrushProperty, value);

    private static Brush CreateFrozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;

        string text = GetText(block) ?? string.Empty;
        var ranges = SearchHighlighter.ComputeRanges(text, GetQuery(block));

        block.Inlines.Clear();
        if (ranges.Count == 0)
        {
            block.Inlines.Add(new Run(text));
            return;
        }

        var brush = GetHighlightBrush(block);
        int pos = 0;
        foreach (var range in ranges)
        {
            if (range.Start > pos)
                block.Inlines.Add(new Run(text[pos..range.Start]));
            block.Inlines.Add(new Run(text.Substring(range.Start, range.Length))
            {
                Foreground = brush,
                FontWeight = FontWeights.SemiBold
            });
            pos = range.End;
        }
        if (pos < text.Length)
            block.Inlines.Add(new Run(text[pos..]));
    }
}
