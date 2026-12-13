namespace DeskCorral.Services;

/// <summary>
/// 快搜命中高亮的区间计算（纯逻辑）：按空白拆分查询词，大小写不敏感地找出所有出现位置，合并重叠/相邻区间。
/// </summary>
public static class SearchHighlighter
{
    public readonly record struct Range(int Start, int Length)
    {
        public int End => Start + Length;
    }

    public static IReadOnlyList<Range> ComputeRanges(string? text, string? query)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(query))
            return [];

        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var hits = new List<Range>();
        foreach (string token in tokens.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            int from = 0;
            while (from < text.Length)
            {
                int idx = text.IndexOf(token, from, StringComparison.CurrentCultureIgnoreCase);
                if (idx < 0) break;
                hits.Add(new Range(idx, token.Length));
                from = idx + Math.Max(1, token.Length);
            }
        }

        if (hits.Count <= 1) return hits;

        hits.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.Length.CompareTo(a.Length));
        var merged = new List<Range>(hits.Count) { hits[0] };
        for (int i = 1; i < hits.Count; i++)
        {
            var last = merged[^1];
            var cur = hits[i];
            if (cur.Start <= last.End)
            {
                int end = Math.Max(last.End, cur.End);
                merged[^1] = new Range(last.Start, end - last.Start);
            }
            else
            {
                merged.Add(cur);
            }
        }
        return merged;
    }
}
