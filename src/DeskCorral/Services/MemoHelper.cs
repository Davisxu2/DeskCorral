using System.Globalization;
using System.IO;
using System.Text;
using DeskCorral.Models;

namespace DeskCorral.Services;

public enum MemoDueState
{
    None = 0,
    Overdue = 1,
    Today = 2,
    Tomorrow = 3,
    Upcoming = 4
}

public readonly record struct MemoDueInfo(MemoDueState State, string DisplayText, DateOnly? Date);

public readonly record struct MemoTextStats(int TotalChars, int NonWhitespaceChars, int LineCount);

public readonly record struct MemoTextMatch(int StartIndex, int Length);

/// <summary>
/// 备忘录纯业务辅助引擎（与 WPF 解耦，涵盖排序、重排、到期评估、文本搜索、统计与无损导入/导出）。
/// </summary>
public static class MemoHelper
{
    public const int MaxImportedFileBytes = 128 * 1024;
    public const int MaxImportedFiles = 8;

    private static readonly HashSet<string> SupportedTextFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".json", ".xml", ".csv", ".tsv",
        ".ini", ".cfg", ".conf", ".yaml", ".yml", ".toml", ".sql",
        ".cs", ".js", ".ts", ".jsx", ".tsx", ".py", ".go", ".rs", ".java",
        ".html", ".htm", ".css", ".scss", ".ps1", ".bat", ".sh"
    };

    /// <summary>
    /// 按当前显示策略返回排序并可选过滤后的待办视图列表（保持同优先级分组内原顺序稳定）。
    /// </summary>
    public static List<MemoChecklistItem> BuildVisibleChecklist(
        IEnumerable<MemoChecklistItem>? items,
        bool autoSortCompletedToBottom,
        bool hideCompleted,
        string? searchQuery = null,
        DateOnly? today = null)
    {
        if (items == null) return [];

        DateOnly referenceDate = today ?? DateOnly.FromDateTime(DateTime.Now);
        string[] tokens = FenceSearchService.Tokenize(searchQuery);
        bool hasSearch = tokens.Length > 0;

        var indexed = new List<(MemoChecklistItem Item, int Index)>();
        int idx = 0;
        foreach (var item in items)
        {
            if (item == null) continue;
            if (hideCompleted && item.IsCompleted && !hasSearch)
            {
                idx++;
                continue;
            }

            if (hasSearch && !MatchesChecklistSearch(item, tokens, referenceDate))
            {
                idx++;
                continue;
            }

            indexed.Add((item, idx++));
        }

        indexed.Sort((a, b) =>
        {
            if (autoSortCompletedToBottom && a.Item.IsCompleted != b.Item.IsCompleted)
                return a.Item.IsCompleted ? 1 : -1;

            if (a.Item.IsPinned != b.Item.IsPinned)
                return a.Item.IsPinned ? -1 : 1;

            return a.Index.CompareTo(b.Index);
        });

        var result = new List<MemoChecklistItem>(indexed.Count);
        foreach (var entry in indexed)
            result.Add(entry.Item);
        return result;
    }

    /// <summary>
    /// 拖拽或键盘上/下移重排待办条目：同步底层的物理顺序，并在跨越完成态/置顶分区时自动适配状态，避免拖完弹回。
    /// </summary>
    public static bool ReorderChecklistItem(
        List<MemoChecklistItem> list,
        string draggedId,
        string targetId,
        bool autoSortCompletedToBottom)
    {
        if (list == null || list.Count < 2 ||
            string.IsNullOrWhiteSpace(draggedId) ||
            string.IsNullOrWhiteSpace(targetId) ||
            string.Equals(draggedId, targetId, StringComparison.Ordinal))
        {
            return false;
        }

        int fromIndex = list.FindIndex(i => string.Equals(i.Id, draggedId, StringComparison.Ordinal));
        int toIndex = list.FindIndex(i => string.Equals(i.Id, targetId, StringComparison.Ordinal));
        if (fromIndex < 0 || toIndex < 0 || fromIndex == toIndex)
            return false;

        // 按当前视觉展示顺序判断是向上拖还是向下拖，防止跨置顶/完成分区后落点反转
        var visibleBefore = BuildVisibleChecklist(list, autoSortCompletedToBottom, hideCompleted: false);
        int visibleFrom = visibleBefore.FindIndex(i => string.Equals(i.Id, draggedId, StringComparison.Ordinal));
        int visibleTo = visibleBefore.FindIndex(i => string.Equals(i.Id, targetId, StringComparison.Ordinal));
        bool movingDown = visibleFrom >= 0 && visibleTo >= 0 ? visibleFrom < visibleTo : fromIndex < toIndex;

        var dragged = list[fromIndex];
        var target = list[toIndex];

        // 若拖入不同的置顶分区，跟随目标分区避免排序后立即弹回原位
        if (dragged.IsPinned != target.IsPinned)
        {
            dragged.IsPinned = target.IsPinned;
        }

        if (autoSortCompletedToBottom && dragged.IsCompleted != target.IsCompleted)
        {
            dragged.IsCompleted = target.IsCompleted;
        }

        list.RemoveAt(fromIndex);
        int insertIndex = list.FindIndex(i => string.Equals(i.Id, targetId, StringComparison.Ordinal));
        if (insertIndex < 0)
            insertIndex = list.Count;
        else if (movingDown)
            insertIndex++;

        list.Insert(Math.Clamp(insertIndex, 0, list.Count), dragged);
        return true;
    }

    /// <summary>
    /// 在可见列表维度上将条目上移或下移一位，并写回底层持久化列表。
    /// </summary>
    public static bool MoveChecklistItemRelative(
        List<MemoChecklistItem> list,
        IReadOnlyList<MemoChecklistItem> visibleOrder,
        string itemId,
        int delta,
        bool autoSortCompletedToBottom)
    {
        if (visibleOrder.Count < 2 || delta == 0) return false;
        int currentVisible = -1;
        for (int i = 0; i < visibleOrder.Count; i++)
        {
            if (string.Equals(visibleOrder[i].Id, itemId, StringComparison.Ordinal))
            {
                currentVisible = i;
                break;
            }
        }
        if (currentVisible < 0) return false;

        int targetVisible = currentVisible + Math.Sign(delta);
        if (targetVisible < 0 || targetVisible >= visibleOrder.Count)
            return false;

        return ReorderChecklistItem(list, itemId, visibleOrder[targetVisible].Id, autoSortCompletedToBottom);
    }

    /// <summary>
    /// 判断是否包含多行文本，用于粘贴自动拆分为多条待办。
    /// </summary>
    public static bool IsMultilineText(string? text) =>
        !string.IsNullOrEmpty(text) && (text.Contains('\n') || text.Contains('\r'));

    /// <summary>
    /// 将多行文本拆分为待办条目列表（自动识别 [x] / - / • 前缀）。
    /// </summary>
    public static List<MemoChecklistItem> SplitLinesToChecklistItems(string? text) =>
        MemoContentConverter.TextToChecklist(text);

    /// <summary>
    /// 评估 ISO yyyy-MM-dd 到期日期状态与紧凑显示文本。
    /// </summary>
    public static MemoDueInfo EvaluateDueDate(string? dueDate, DateOnly? today = null)
    {
        if (string.IsNullOrWhiteSpace(dueDate) ||
            !DateOnly.TryParseExact(dueDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return new MemoDueInfo(MemoDueState.None, string.Empty, null);
        }

        DateOnly now = today ?? DateOnly.FromDateTime(DateTime.Now);
        int diffDays = date.DayNumber - now.DayNumber;

        if (diffDays < 0)
        {
            int overdue = -diffDays;
            string label = overdue == 1 ? "昨天" : $"逾期{overdue}天";
            return new MemoDueInfo(MemoDueState.Overdue, label, date);
        }

        if (diffDays == 0)
            return new MemoDueInfo(MemoDueState.Today, "今天", date);

        if (diffDays == 1)
            return new MemoDueInfo(MemoDueState.Tomorrow, "明天", date);

        string dateLabel = date.Year == now.Year
            ? $"{date.Month}/{date.Day}"
            : $"{date.Year % 100:D2}/{date.Month}/{date.Day}";
        return new MemoDueInfo(MemoDueState.Upcoming, dateLabel, date);
    }

    public static string FormatIsoDate(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static bool TryParseUserDateInput(string? raw, DateOnly today, out string isoDate)
    {
        isoDate = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s is "今天" or "today")
        {
            isoDate = FormatIsoDate(today);
            return true;
        }
        if (s is "明天" or "tomorrow")
        {
            isoDate = FormatIsoDate(today.AddDays(1));
            return true;
        }
        if (s is "后天")
        {
            isoDate = FormatIsoDate(today.AddDays(2));
            return true;
        }

        string[] fullFormats = ["yyyy-MM-dd", "yyyy/M/d", "yyyy.M.d"];
        if (DateOnly.TryParseExact(s, fullFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedFull))
        {
            isoDate = FormatIsoDate(parsedFull);
            return true;
        }

        string withYear = $"{today.Year:D4}-{s.Replace('/', '-').Replace('.', '-')}";
        if (DateOnly.TryParseExact(withYear, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedShort))
        {
            isoDate = FormatIsoDate(parsedShort);
            return true;
        }

        return false;
    }

    public static MemoPriority CyclePriority(MemoPriority current) => current switch
    {
        MemoPriority.None => MemoPriority.Medium,
        MemoPriority.Medium => MemoPriority.High,
        _ => MemoPriority.None
    };

    public static string GetPriorityLabel(MemoPriority priority) => priority switch
    {
        MemoPriority.High => "高优先级",
        MemoPriority.Medium => "中优先级",
        _ => "无优先级"
    };

    public static MemoTextStats GetPlainTextStats(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return new MemoTextStats(0, 0, 0);

        int total = 0;
        int nonWs = 0;
        int lines = 1;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                lines++;
                continue;
            }
            if (c == '\n')
            {
                lines++;
                continue;
            }
            total++;
            if (!char.IsWhiteSpace(c)) nonWs++;
        }

        return new MemoTextStats(total, nonWs, lines);
    }

    public static string FormatUpdatedAt(DateTime? updatedAtUtc, DateTime? nowLocal = null)
    {
        if (updatedAtUtc == null) return string.Empty;

        DateTime localUpdated = updatedAtUtc.Value.Kind == DateTimeKind.Utc
            ? updatedAtUtc.Value.ToLocalTime()
            : updatedAtUtc.Value;
        DateTime now = nowLocal ?? DateTime.Now;
        TimeSpan delta = now - localUpdated;

        if (delta.TotalSeconds < 45 && delta.TotalSeconds >= -60)
            return "刚刚";
        if (localUpdated.Date == now.Date)
            return localUpdated.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (localUpdated.Date == now.Date.AddDays(-1))
            return $"昨天 {localUpdated:HH:mm}";
        if (localUpdated.Year == now.Year)
            return localUpdated.ToString("M/d HH:mm", CultureInfo.InvariantCulture);
        return localUpdated.ToString("yyyy/M/d", CultureInfo.InvariantCulture);
    }

    public static string FormatTimestampSnippet(DateTime? nowLocal = null) =>
        (nowLocal ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// 在纯文本中查找所有大小写不敏感匹配位置（不重叠），供 Ctrl+F 跳转与计数使用。
    /// </summary>
    public static List<MemoTextMatch> FindAllTextMatches(string? text, string? query)
    {
        var matches = new List<MemoTextMatch>();
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query))
            return matches;

        int index = 0;
        while (index <= text.Length - query.Length)
        {
            int found = text.IndexOf(query, index, StringComparison.OrdinalIgnoreCase);
            if (found < 0) break;

            matches.Add(new MemoTextMatch(found, query.Length));
            index = found + Math.Max(1, query.Length);
        }

        return matches;
    }

    public static string FormatAsPlainText(FenceData fence)
    {
        if (fence == null) return string.Empty;
        if (fence.MemoMode == MemoMode.PlainText)
            return fence.MemoText ?? string.Empty;

        var ordered = BuildVisibleChecklist(
            fence.MemoChecklist,
            fence.MemoAutoSortCompletedToBottom,
            hideCompleted: false);

        var sb = new StringBuilder();
        foreach (var item in ordered)
        {
            string body = (item.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(body)) continue;

            if (sb.Length > 0) sb.AppendLine();
            sb.Append(item.IsCompleted ? "[x] " : "[ ] ");
            if (item.IsPinned) sb.Append("★ ");
            if (item.Priority == MemoPriority.High) sb.Append("[高] ");
            else if (item.Priority == MemoPriority.Medium) sb.Append("[中] ");
            sb.Append(body);
            if (!string.IsNullOrWhiteSpace(item.DueDate))
            {
                sb.Append(" (").Append(item.DueDate).Append(')');
            }
        }
        return sb.ToString();
    }

    public static string FormatAsMarkdown(FenceData fence)
    {
        if (fence == null) return string.Empty;
        string title = string.IsNullOrWhiteSpace(fence.Title) ? "备忘录" : fence.Title.Trim();
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(title);
        sb.AppendLine();

        if (fence.MemoMode == MemoMode.PlainText)
        {
            sb.Append(fence.MemoText ?? string.Empty);
            return sb.ToString();
        }

        var ordered = BuildVisibleChecklist(
            fence.MemoChecklist,
            fence.MemoAutoSortCompletedToBottom,
            hideCompleted: false);

        foreach (var item in ordered)
        {
            string body = (item.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(body)) continue;

            sb.Append(item.IsCompleted ? "- [x] " : "- [ ] ");
            if (item.IsPinned) sb.Append("★ ");
            if (item.Priority == MemoPriority.High) sb.Append("**[高]** ");
            else if (item.Priority == MemoPriority.Medium) sb.Append("*[中]* ");
            sb.Append(body);
            if (!string.IsNullOrWhiteSpace(item.DueDate))
            {
                sb.Append(" `").Append(item.DueDate).Append('`');
            }
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd('\r', '\n');
    }

    public static bool IsSupportedTextFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && SupportedTextFileExtensions.Contains(ext);
    }

    /// <summary>
    /// 安全只读读取拖入的文本文件（白名单后缀 + 体积上限，绝不修改原文件）。
    /// </summary>
    public static string ReadDroppedTextFiles(IEnumerable<string>? paths)
    {
        if (paths == null) return string.Empty;

        var chunks = new List<string>();
        int readCount = 0;
        foreach (string path in paths)
        {
            if (readCount >= MaxImportedFiles) break;
            if (!IsSupportedTextFile(path) || !File.Exists(path)) continue;

            try
            {
                var info = new FileInfo(path);
                if (info.Length == 0) continue;

                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                int toRead = (int)Math.Min(info.Length, MaxImportedFileBytes);
                byte[] buffer = new byte[toRead];
                int bytesRead = fs.Read(buffer, 0, toRead);
                using var ms = new MemoryStream(buffer, 0, bytesRead, writable: false);
                using var reader = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string content = reader.ReadToEnd();

                content = content.Trim('\uFEFF', '\r', '\n');
                if (!string.IsNullOrWhiteSpace(content))
                {
                    chunks.Add(content);
                    readCount++;
                }
            }
            catch
            {
                // 跳过无权限或占用文件，不影响其他文件导入
            }
        }

        return string.Join(Environment.NewLine, chunks);
    }

    public static string SanitizeExportFileName(string? title, string fallback = "备忘录")
    {
        string raw = string.IsNullOrWhiteSpace(title) ? fallback : title.Trim();
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }
        string clean = sb.ToString().Trim(' ', '.');
        return string.IsNullOrEmpty(clean) ? fallback : clean;
    }

    private static bool MatchesChecklistSearch(MemoChecklistItem item, string[] tokens, DateOnly today)
    {
        string text = item.Text ?? string.Empty;
        var due = EvaluateDueDate(item.DueDate, today);
        string meta = BuildChecklistSearchMeta(item, due);

        foreach (string token in tokens)
        {
            bool hit = text.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                       meta.Contains(token, StringComparison.OrdinalIgnoreCase);
            if (!hit) return false;
        }
        return true;
    }

    internal static string BuildChecklistSearchMeta(MemoChecklistItem item, MemoDueInfo due)
    {
        var sb = new StringBuilder(48);
        sb.Append(item.IsCompleted ? "已完成 已办" : "待办 未完成");
        if (item.IsPinned) sb.Append(" 置顶 星标 pin");
        if (item.Priority == MemoPriority.High) sb.Append(" 高优先级 重要 high");
        else if (item.Priority == MemoPriority.Medium) sb.Append(" 中优先级 medium");
        if (due.State != MemoDueState.None)
        {
            sb.Append(' ').Append(due.DisplayText);
            if (!string.IsNullOrWhiteSpace(item.DueDate))
                sb.Append(' ').Append(item.DueDate);
            if (due.State == MemoDueState.Overdue)
                sb.Append(" 过期 逾期 overdue");
        }
        return sb.ToString();
    }
}
