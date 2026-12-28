using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 备忘录「纯文本便签」与「待办清单」之间的无损互转工具。
/// </summary>
public static class MemoContentConverter
{
    public static void SwitchToPlainText(FenceData fence)
    {
        fence.TodoSyncLink = null;
        fence.MemoText = ChecklistToText(fence.MemoChecklist);
        fence.MemoMode = MemoMode.PlainText;
    }

    private static readonly string[] CompletedPrefixes =
    [
        "- [x] ", "- [X] ", "[x] ", "[X] ", "- [x]", "- [X]", "[x]", "[X]", "☑ ", "☑", "✓ ", "✔ "
    ];

    private static readonly string[] PendingPrefixes =
    [
        "- [ ] ", "[ ] ", "- [ ]", "[ ]", "☐ ", "☐", "- ", "• "
    ];

    public static List<MemoChecklistItem> TextToChecklist(string? plainText)
    {
        var items = new List<MemoChecklistItem>();
        if (string.IsNullOrWhiteSpace(plainText))
            return items;

        var lines = plainText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            bool completed = false;
            string body = line;

            bool matchedCompleted = false;
            foreach (string prefix in CompletedPrefixes)
            {
                if (body.StartsWith(prefix, StringComparison.Ordinal))
                {
                    completed = true;
                    body = body[prefix.Length..].Trim();
                    matchedCompleted = true;
                    break;
                }
            }

            if (!matchedCompleted)
            {
                foreach (string prefix in PendingPrefixes)
                {
                    if (body.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        body = body[prefix.Length..].Trim();
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(body))
                continue;

            items.Add(new MemoChecklistItem
            {
                Text = body,
                IsCompleted = completed
            });
        }

        return items;
    }

    public static string ChecklistToText(IEnumerable<MemoChecklistItem>? items)
    {
        if (items == null)
            return string.Empty;

        var lines = new List<string>();
        foreach (var item in items)
        {
            string trimmed = (item.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
                continue;

            lines.Add(item.IsCompleted ? $"[x] {trimmed}" : trimmed);
        }

        return string.Join(Environment.NewLine, lines);
    }
}
