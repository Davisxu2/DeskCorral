using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class SearchHighlighterTests
{
    private static (int, int)[] Ranges(string text, string query)
        => SearchHighlighter.ComputeRanges(text, query).Select(r => (r.Start, r.Length)).ToArray();

    [Fact]
    public void EmptyQuery_NoRanges()
    {
        Assert.Empty(Ranges("Report.docx", "  "));
        Assert.Empty(SearchHighlighter.ComputeRanges(null, "a"));
    }

    [Fact]
    public void CaseInsensitive_FindsAllOccurrences()
    {
        Assert.Equal([(0, 3), (9, 3)], Ranges("Pro plan pro.pdf", "PRO"));
    }

    [Fact]
    public void MultipleTokens_AreMergedWhenOverlappingOrAdjacent()
    {
        Assert.Equal([(0, 6)], Ranges("design.fig", "des sign"));
        Assert.Equal([(0, 2), (7, 3)], Ranges("Q4 roadmap.key", "q4 map"));
    }

    [Fact]
    public void ChineseText_IsHighlighted()
    {
        Assert.Equal([(2, 2)], Ranges("本周周报草稿", "周报"));
    }
}
