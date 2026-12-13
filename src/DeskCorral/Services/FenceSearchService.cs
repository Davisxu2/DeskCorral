using System.Collections.Concurrent;
using System.IO;
using DeskCorral.Models;

namespace DeskCorral.Services;

public enum FenceSearchResultKind
{
    FileItem,
    MemoItem,
    Fence,
    SubGroup,
    TranslationItem
}

/// <summary>
/// 跨围栏全局快搜结果条目（纯只读数据模型，供 QuickSearchWindow 与单元测试使用）。
/// </summary>
public sealed record FenceSearchResult(
    FenceSearchResultKind Kind,
    string FenceId,
    string FenceTitle,
    FenceKind FenceKind,
    string PrimaryText,
    string SecondaryText,
    string? TargetPath,
    bool IsDirectory,
    string BadgeText,
    int Score,
    IReadOnlyList<string>? GroupPathIds = null,
    string? MemoItemId = null,
    string? MemoMatchedText = null);

/// <summary>
/// 跨围栏全局快搜与相关性评分引擎：统一索引自定义围栏条目、文件夹传送门实时文件、备忘录便签/待办与围栏本身。
/// </summary>
public static class FenceSearchService
{
    private const int DefaultMaxResults = 24;
    private const int MaxPortalItemsPerFence = 240;

    private readonly record struct FencePathKey(string FenceId, string TargetPath);

    private sealed class FencePathKeyComparer : IEqualityComparer<FencePathKey>
    {
        public static readonly FencePathKeyComparer Instance = new();

        public bool Equals(FencePathKey x, FencePathKey y) =>
            string.Equals(x.FenceId, y.FenceId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.TargetPath, y.TargetPath, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(FencePathKey obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FenceId),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.TargetPath));
    }

    /// <summary>
    /// 在 UI 线程复制一份仅含检索所需字段的围栏快照，之后可在后台线程安全检索（不与 UI 线程共享可变集合）。
    /// </summary>
    public static List<FenceData> SnapshotFences(IReadOnlyCollection<FenceData> source)
    {
        var copy = new List<FenceData>(source.Count);
        foreach (var f in source)
        {
            copy.Add(new FenceData
            {
                Id = f.Id,
                Title = f.Title,
                Kind = f.Kind,
                PortalPath = f.PortalPath,
                PortalShowHiddenFiles = f.PortalShowHiddenFiles,
                SortMode = f.SortMode,
                SortDescending = f.SortDescending,
                MemoMode = f.MemoMode,
                MemoText = f.MemoText,
                Items = FenceItemHelper.CloneItems(f.Items),
                MemoChecklist = f.MemoChecklist.Select(m => new MemoChecklistItem
                {
                    Id = m.Id,
                    Text = m.Text,
                    IsCompleted = m.IsCompleted,
                    IsPinned = m.IsPinned,
                    Priority = m.Priority,
                    DueDate = m.DueDate,
                    ReminderAt = m.ReminderAt,
                    ReminderNotified = m.ReminderNotified
                }).ToList()
            });
        }
        return copy;
    }

    /// <summary>
    /// 创建一个线程安全的会话级文件夹传送门缓存加载器：在单次快搜弹窗会话内对每个传送门目录仅扫描一次磁盘，
    /// 彻底消除连续击键导致的重复磁盘枚举与排序开销。
    /// </summary>
    public static Func<FenceData, IReadOnlyList<FenceItem>> CreateCachedPortalItemLoader(
        Func<FenceData, IReadOnlyList<FenceItem>>? underlyingLoader = null)
    {
        var cache = new ConcurrentDictionary<string, Lazy<IReadOnlyList<FenceItem>>>(StringComparer.OrdinalIgnoreCase);
        Func<FenceData, IReadOnlyList<FenceItem>> loader = underlyingLoader ?? LoadPortalItemsSafe;

        return fence =>
        {
            if (fence == null || string.IsNullOrWhiteSpace(fence.PortalPath))
                return [];

            string cacheKey = $"{fence.Id}|{fence.PortalPath}|{fence.SortMode}|{fence.SortDescending}|{fence.PortalShowHiddenFiles}";
            var lazy = cache.GetOrAdd(
                cacheKey,
                _ => new Lazy<IReadOnlyList<FenceItem>>(() => loader(fence), LazyThreadSafetyMode.ExecutionAndPublication));
            return lazy.Value;
        };
    }

    /// <summary>
    /// 按空格分词对所有围栏执行多词子串与紧凑模糊子序列检索，并按相关性稳定排序。
    /// </summary>
    public static IReadOnlyList<FenceSearchResult> Search(
        IEnumerable<FenceData> fences,
        string? query,
        int maxResults = DefaultMaxResults,
        Func<FenceData, IReadOnlyList<FenceItem>>? portalItemLoader = null)
    {
        if (maxResults <= 0)
            return [];

        string[] tokens = Tokenize(query);
        bool hasQuery = tokens.Length > 0;
        var results = new List<FenceSearchResult>();
        var seenPaths = new HashSet<FencePathKey>(FencePathKeyComparer.Instance);

        foreach (var fence in fences)
        {
            if (fence == null) continue;
            int emptyOverviewCounter = 0;
            string fenceTitle = string.IsNullOrWhiteSpace(fence.Title) ? "未命名围栏" : fence.Title;

            if (hasQuery)
            {
                int fenceScore = ScoreTokens(tokens, fenceTitle, GetFenceKindLabel(fence.Kind), fence.PortalPath ?? string.Empty);
                if (fenceScore > 0)
                {
                    results.Add(new FenceSearchResult(
                        FenceSearchResultKind.Fence,
                        fence.Id,
                        fenceTitle,
                        fence.Kind,
                        fenceTitle,
                        BuildFenceSubtitle(fence),
                        fence.Kind == FenceKind.FolderPortal ? fence.PortalPath : null,
                        fence.Kind == FenceKind.FolderPortal,
                        GetFenceKindBadge(fence.Kind),
                        fenceScore + 10));
                }
            }

            switch (fence.Kind)
            {
                case FenceKind.Custom:
                    CollectCustomItemsRecursive(
                        fence,
                        fenceTitle,
                        fence.Items,
                        groupIds: [],
                        groupTitles: [],
                        tokens,
                        hasQuery,
                        seenPaths,
                        results,
                        ref emptyOverviewCounter);
                    break;

                case FenceKind.FolderPortal:
                    IReadOnlyList<FenceItem> portalItems = portalItemLoader != null
                        ? portalItemLoader(fence)
                        : LoadPortalItemsSafe(fence);
                    CollectFileItems(fence, fenceTitle, portalItems, tokens, hasQuery, "传送门", seenPaths, results, bonus: 15);
                    break;

                case FenceKind.Memo:
                    CollectMemoMatches(fence, fenceTitle, tokens, hasQuery, results);
                    break;
            }
        }

        if (!hasQuery)
        {
            // 空查询时优先展示自定义常用项、未完成待办与围栏入口，避免面板空白
            foreach (var fence in fences)
            {
                if (fence == null) continue;
                string fenceTitle = string.IsNullOrWhiteSpace(fence.Title) ? "未命名围栏" : fence.Title;
                results.Add(new FenceSearchResult(
                    FenceSearchResultKind.Fence,
                    fence.Id,
                    fenceTitle,
                    fence.Kind,
                    fenceTitle,
                    BuildFenceSubtitle(fence),
                    fence.Kind == FenceKind.FolderPortal ? fence.PortalPath : null,
                    fence.Kind == FenceKind.FolderPortal,
                    GetFenceKindBadge(fence.Kind),
                    Score: 10));
            }
        }

        return results
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.PrimaryText.Length)
            .ThenBy(r => r.PrimaryText, StringComparer.CurrentCultureIgnoreCase)
            .Take(maxResults)
            .ToList();
    }

    private static IReadOnlyList<FenceItem> LoadPortalItemsSafe(FenceData fence)
    {
        if (string.IsNullOrWhiteSpace(fence.PortalPath))
            return [];

        try
        {
            var items = FolderPortalService.ScanDirectory(
                fence.PortalPath,
                fence.SortMode,
                fence.SortDescending,
                fence.PortalShowHiddenFiles);
            return items.Count > MaxPortalItemsPerFence ? items.GetRange(0, MaxPortalItemsPerFence) : items;
        }
        catch
        {
            return [];
        }
    }

    private static void CollectCustomItemsRecursive(
        FenceData fence,
        string fenceTitle,
        IReadOnlyList<FenceItem> items,
        List<string> groupIds,
        List<string> groupTitles,
        string[] tokens,
        bool hasQuery,
        HashSet<FencePathKey> seenPaths,
        List<FenceSearchResult> results,
        ref int emptyOverviewCounter)
    {
        string locationPrefix = groupTitles.Count == 0
            ? fenceTitle
            : $"{fenceTitle} / {string.Join(" / ", groupTitles)}";

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item == null) continue;

            if (item.IsGroup)
            {
                string groupName = string.IsNullOrWhiteSpace(item.DisplayName) ? "未命名子组" : item.DisplayName;
                var nextIds = new List<string>(groupIds.Count + 1);
                nextIds.AddRange(groupIds);
                nextIds.Add(item.Id);

                var nextTitles = new List<string>(groupTitles.Count + 1);
                nextTitles.AddRange(groupTitles);
                nextTitles.Add(groupName);

                if (hasQuery)
                {
                    int groupScore = ScoreTokensMulti(tokens, groupName, "子组 分组 group", locationPrefix, null, null, fenceTitle);
                    if (groupScore > 0)
                    {
                        int count = FenceItemHelper.CountDescendantEntries(item);
                        results.Add(new FenceSearchResult(
                            FenceSearchResultKind.SubGroup,
                            fence.Id,
                            fenceTitle,
                            fence.Kind,
                            groupName,
                            $"{locationPrefix}  ·  {count} 项",
                            TargetPath: null,
                            IsDirectory: false,
                            BadgeText: "子组",
                            Score: groupScore + 18,
                            GroupPathIds: nextIds));
                    }
                }

                if (item.Children is { Count: > 0 })
                {
                    CollectCustomItemsRecursive(
                        fence,
                        fenceTitle,
                        item.Children,
                        nextIds,
                        nextTitles,
                        tokens,
                        hasQuery,
                        seenPaths,
                        results,
                        ref emptyOverviewCounter);
                }
                continue;
            }

            if (string.IsNullOrWhiteSpace(item.TargetPath))
                continue;

            string? fileName = null;
            string primary;
            if (string.IsNullOrWhiteSpace(item.DisplayName))
            {
                fileName = Path.GetFileName(item.TargetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                primary = string.IsNullOrWhiteSpace(fileName) ? item.TargetPath : fileName;
            }
            else
            {
                primary = item.DisplayName;
            }

            int score;
            if (!hasQuery)
            {
                if (emptyOverviewCounter >= 8)
                    continue;
                score = 80 + 25 - emptyOverviewCounter;
                emptyOverviewCounter++;
            }
            else
            {
                fileName ??= Path.GetFileName(item.TargetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                string ext = item.IsDirectory ? "folder 文件夹" : Path.GetExtension(item.TargetPath);
                score = ScoreTokensMulti(tokens, primary, fileName, ext, item.TargetPath, locationPrefix, fenceTitle);
                if (score <= 0)
                    continue;
                score += 25;
            }

            if (!seenPaths.Add(new FencePathKey(fence.Id, item.TargetPath)))
                continue;

            string secondary = $"{locationPrefix}  ·  {CompactPath(item.TargetPath)}";
            results.Add(new FenceSearchResult(
                FenceSearchResultKind.FileItem,
                fence.Id,
                fenceTitle,
                fence.Kind,
                primary,
                secondary,
                item.TargetPath,
                item.IsDirectory,
                item.IsDirectory ? "文件夹" : "围栏",
                score,
                GroupPathIds: groupIds.Count > 0 ? groupIds.ToArray() : null));
        }
    }

    private static void CollectFileItems(
        FenceData fence,
        string fenceTitle,
        IReadOnlyList<FenceItem> items,
        string[] tokens,
        bool hasQuery,
        string badge,
        HashSet<FencePathKey> seenPaths,
        List<FenceSearchResult> results,
        int bonus)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item == null || string.IsNullOrWhiteSpace(item.TargetPath))
                continue;

            if (!hasQuery)
            {
                // 空查询只取每个自定义围栏前几个高频条目，避免大量传送门文件淹没推荐列表
                if (fence.Kind == FenceKind.FolderPortal && i >= 4)
                    break;
                if (i >= 8)
                    break;
            }

            string? fileName = null;
            string primary;
            if (string.IsNullOrWhiteSpace(item.DisplayName))
            {
                fileName = Path.GetFileName(item.TargetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                primary = string.IsNullOrWhiteSpace(fileName) ? item.TargetPath : fileName;
            }
            else
            {
                primary = item.DisplayName;
            }

            int score;
            if (!hasQuery)
            {
                score = 80 + bonus - i;
            }
            else
            {
                fileName ??= Path.GetFileName(item.TargetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                string ext = item.IsDirectory ? "folder 文件夹" : Path.GetExtension(item.TargetPath);
                score = ScoreTokensMulti(tokens, primary, fileName, ext, item.TargetPath, null, fenceTitle);
                if (score <= 0)
                    continue;
                score += bonus;
            }

            if (!seenPaths.Add(new FencePathKey(fence.Id, item.TargetPath)))
                continue;

            string secondary = $"{fenceTitle}  ·  {CompactPath(item.TargetPath)}";
            results.Add(new FenceSearchResult(
                FenceSearchResultKind.FileItem,
                fence.Id,
                fenceTitle,
                fence.Kind,
                primary,
                secondary,
                item.TargetPath,
                item.IsDirectory,
                item.IsDirectory ? "文件夹" : badge,
                score));
        }
    }

    private static void CollectMemoMatches(
        FenceData fence,
        string fenceTitle,
        string[] tokens,
        bool hasQuery,
        List<FenceSearchResult> results)
    {
        if (fence.MemoMode == MemoMode.Checklist)
        {
            DateOnly today = DateOnly.FromDateTime(DateTime.Now);
            int emptyAdded = 0;
            for (int i = 0; i < fence.MemoChecklist.Count; i++)
            {
                var todo = fence.MemoChecklist[i];
                if (todo == null || string.IsNullOrWhiteSpace(todo.Text))
                    continue;

                string text = todo.Text.Trim();
                var due = MemoHelper.EvaluateDueDate(todo.DueDate, today);
                string meta = MemoHelper.BuildChecklistSearchMeta(todo, due);
                int score;
                if (!hasQuery)
                {
                    if (todo.IsCompleted || emptyAdded >= 3) continue;
                    emptyAdded++;
                    score = 75 - i + (todo.IsPinned ? 12 : 0) + (todo.Priority == MemoPriority.High ? 6 : 0);
                }
                else
                {
                    score = ScoreTokens(tokens, text, meta, fenceTitle);
                    if (score <= 0)
                        continue;
                    if (!todo.IsCompleted) score += 25;
                    if (todo.IsPinned) score += 10;
                    if (due.State == MemoDueState.Overdue && !todo.IsCompleted) score += 8;
                }

                string statusText = todo.IsCompleted ? "已完成待办" : "未完成待办";
                if (todo.IsPinned) statusText = $"置顶 · {statusText}";
                if (due.State != MemoDueState.None && !todo.IsCompleted)
                    statusText = $"{statusText} · {due.DisplayText}";

                string badge = todo.IsCompleted
                    ? "已办"
                    : due.State == MemoDueState.Overdue
                        ? "逾期"
                        : todo.Priority == MemoPriority.High
                            ? "高优"
                            : "待办";

                results.Add(new FenceSearchResult(
                    FenceSearchResultKind.MemoItem,
                    fence.Id,
                    fenceTitle,
                    FenceKind.Memo,
                    text,
                    $"{fenceTitle}  ·  {statusText}",
                    TargetPath: null,
                    IsDirectory: false,
                    BadgeText: badge,
                    Score: score,
                    MemoItemId: todo.Id,
                    MemoMatchedText: text));
            }
            return;
        }

        string memoText = fence.MemoText ?? string.Empty;
        if (string.IsNullOrWhiteSpace(memoText))
            return;

        string[] lines = memoText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!hasQuery)
        {
            if (lines.Length > 0)
            {
                results.Add(new FenceSearchResult(
                    FenceSearchResultKind.MemoItem,
                    fence.Id,
                    fenceTitle,
                    FenceKind.Memo,
                    Truncate(lines[0], 68),
                    $"{fenceTitle}  ·  备忘录便签",
                    TargetPath: null,
                    IsDirectory: false,
                    BadgeText: "便签",
                    Score: 60,
                    MemoMatchedText: lines[0]));
            }
            return;
        }

        string? bestLine = null;
        int bestLineScore = 0;
        foreach (string line in lines)
        {
            int s = ScoreTokens(tokens, line, memoText, fenceTitle);
            if (s > bestLineScore)
            {
                bestLineScore = s;
                bestLine = line;
            }
        }

        if (bestLine == null)
        {
            int wholeScore = ScoreTokens(tokens, fenceTitle, memoText, fenceTitle);
            if (wholeScore > 0 && lines.Length > 0)
            {
                bestLine = lines[0];
                bestLineScore = wholeScore;
            }
        }

        if (bestLine != null && bestLineScore > 0)
        {
            string highlightToken = tokens.FirstOrDefault(t => bestLine.Contains(t, StringComparison.OrdinalIgnoreCase))
                                    ?? bestLine;
            results.Add(new FenceSearchResult(
                FenceSearchResultKind.MemoItem,
                fence.Id,
                fenceTitle,
                FenceKind.Memo,
                Truncate(bestLine, 72),
                $"{fenceTitle}  ·  备忘录便签",
                TargetPath: null,
                IsDirectory: false,
                BadgeText: "便签",
                Score: bestLineScore,
                MemoMatchedText: highlightToken));
        }
    }

    internal static string[] Tokenize(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        return query.Split([' ', '\t', '\u3000'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    internal static int ScoreTokens(string[] tokens, string primary, string secondary, string fenceTitle) =>
        ScoreTokensMulti(tokens, primary, secondary, null, null, null, fenceTitle);

    private static int ScoreTokensMulti(
        string[] tokens,
        string primary,
        string? sec1,
        string? sec2,
        string? sec3,
        string? sec4,
        string fenceTitle)
    {
        if (tokens.Length == 0)
            return 1;

        int total = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            int tokenScore = ScoreSingleToken(tokens[i], primary, sec1, sec2, sec3, sec4, fenceTitle);
            if (tokenScore <= 0)
                return 0; // 多词查询要求所有词均命中（AND 语义）
            total += tokenScore;
        }

        // 额外奖励较短且紧凑的匹配名称
        total += Math.Max(0, 40 - Math.Min(40, primary.Length));
        return total;
    }

    private static int ScoreSingleToken(
        string token,
        string primary,
        string? sec1,
        string? sec2,
        string? sec3,
        string? sec4,
        string fenceTitle)
    {
        if (string.Equals(primary, token, StringComparison.OrdinalIgnoreCase))
            return 1000;

        if (primary.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            return 620;

        int idxPrimary = primary.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (idxPrimary >= 0)
            return 380 - Math.Min(80, idxPrimary * 3);

        if ((!string.IsNullOrEmpty(sec1) && sec1.Contains(token, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(sec2) && sec2.Contains(token, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(sec3) && sec3.Contains(token, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(sec4) && sec4.Contains(token, StringComparison.OrdinalIgnoreCase)))
            return 190;

        if (!string.IsNullOrEmpty(fenceTitle) &&
            fenceTitle.Contains(token, StringComparison.OrdinalIgnoreCase))
            return 130;

        if (token.Length >= 2 && IsSubsequenceMatch(token, primary))
            return 90;

        return 0;
    }

    private static bool IsSubsequenceMatch(string token, string text)
    {
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(text) || token.Length > text.Length)
            return false;

        int ti = 0;
        for (int i = 0; i < text.Length && ti < token.Length; i++)
        {
            if (char.ToUpperInvariant(text[i]) == char.ToUpperInvariant(token[ti]))
            {
                ti++;
            }
        }
        return ti == token.Length;
    }

    private static string CompactPath(string path)
    {
        if (path.Length <= 54) return path;
        string? dir = Path.GetDirectoryName(path);
        string name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(dir)) return path;
        if (dir.Length > 34)
        {
            dir = dir[..16] + "…" + dir[^16..];
        }
        return Path.Combine(dir, name);
    }

    private static string Truncate(string text, int maxLen) =>
        text.Length <= maxLen ? text : text[..(maxLen - 1)] + "…";

    private static string GetFenceKindLabel(FenceKind kind) => kind switch
    {
        FenceKind.FolderPortal => "文件夹传送门 portal",
        FenceKind.Clock => "桌面时钟 clock",
        FenceKind.Memo => "备忘录 待办 memo todo",
        FenceKind.Agenda => "日程 日历 agenda calendar google",
        _ => "自定义围栏 fence"
    };

    private static string GetFenceKindBadge(FenceKind kind) => kind switch
    {
        FenceKind.FolderPortal => "传送门",
        FenceKind.Clock => "时钟",
        FenceKind.Memo => "备忘录",
        FenceKind.Agenda => "日程",
        _ => "围栏"
    };

    private static string BuildFenceSubtitle(FenceData fence)
    {
        switch (fence.Kind)
        {
            case FenceKind.FolderPortal:
                return string.IsNullOrWhiteSpace(fence.PortalPath) ? "文件夹传送门" : CompactPath(fence.PortalPath);
            case FenceKind.Clock:
                return "桌面时钟围栏";
            case FenceKind.Agenda:
                return "日程围栏 · Google 日历";
            case FenceKind.Memo:
                return fence.MemoMode == MemoMode.Checklist
                    ? $"备忘录 · {fence.MemoChecklist.Count(i => !i.IsCompleted)} 项待办"
                    : "备忘录 · 纯文本便签";
            default:
                var (entries, groups) = FenceItemHelper.CountEntriesAndGroups(fence.Items);
                return groups > 0
                    ? $"自定义围栏 · {entries} 个项目 / {groups} 个子组"
                    : $"自定义围栏 · {entries} 个项目";
        }
    }
}
