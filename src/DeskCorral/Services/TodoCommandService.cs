using System.Globalization;
using DeskCorral.Models;

namespace DeskCorral.Services;

public sealed record DueReminderNotification(
    string FenceId,
    string FenceTitle,
    string ItemId,
    string Text,
    string ReminderAt);

public sealed record TodoExecutionResult(
    IpcCommandResponse Response,
    bool Mutated,
    IReadOnlyList<string> CreatedFenceIds,
    IReadOnlyList<string> UpdatedFenceIds);

/// <summary>
/// 备忘录待办本地自动化领域服务（零 UI/管道依赖，供运行中 GUI 管道、离线 CLI 与单元测试共用）。
/// </summary>
public static class TodoCommandService
{
    public static TodoExecutionResult Execute(
        AppSettings settings,
        IpcCommandRequest request,
        DateTime? nowLocal = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(request);

        DateTime now = nowLocal ?? DateTime.Now;
        string op = (request.Op ?? string.Empty).Trim().ToLowerInvariant();

        return op switch
        {
            "fence.list" => ListMemoFences(settings, now),
            "todo.list" => ListTodos(settings, request, now),
            "todo.add" => AddTodos(settings, request.Fence, [BuildSingleBatchItem(request)], now),
            "todo.batchadd" => AddTodos(settings, request.Fence, request.Items ?? [], now),
            "todo.update" => UpdateTodo(settings, request, now),
            "todo.complete" => SetTodoCompleted(settings, request, completed: request.Completed ?? true, now),
            "todo.delete" => DeleteTodo(settings, request),
            _ => Fail($"不支持的操作：{request.Op}")
        };
    }

    /// <summary>
    /// 扫描全部未完成且已到达提醒时间、尚未弹窗通知的待办项，并标记为已通知。
    /// </summary>
    public static List<DueReminderNotification> CollectDueReminders(AppSettings settings, DateTime nowLocal)
    {
        var due = new List<DueReminderNotification>();
        foreach (var fence in settings.Fences)
        {
            if (fence.Kind != FenceKind.Memo || fence.MemoMode != MemoMode.Checklist || fence.MemoChecklist == null)
                continue;

            foreach (var item in fence.MemoChecklist)
            {
                if (item.IsCompleted || item.ReminderNotified || string.IsNullOrWhiteSpace(item.ReminderAt))
                    continue;

                if (DateTime.TryParseExact(
                        item.ReminderAt,
                        ["yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm"],
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var scheduled) &&
                    scheduled <= nowLocal)
                {
                    item.ReminderNotified = true;
                    due.Add(new DueReminderNotification(
                        fence.Id,
                        fence.Title,
                        item.Id,
                        item.Text,
                        item.ReminderAt));
                }
            }
        }
        return due;
    }

    public static bool TryParseReminderInput(string? raw, DateTime nowLocal, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string s = raw.Trim();
        if (s.Equals("clear", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (DateTime.TryParseExact(
                s,
                ["yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm", "yyyy/MM/dd HH:mm", "M/d HH:mm"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var full))
        {
            normalized = full.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
            return true;
        }

        if (TimeOnly.TryParseExact(s, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var timeOnly))
        {
            var candidate = nowLocal.Date.Add(timeOnly.ToTimeSpan());
            if (candidate <= nowLocal)
                candidate = candidate.AddDays(1);
            normalized = candidate.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }

    private static TodoBatchInputItem BuildSingleBatchItem(IpcCommandRequest request) => new()
    {
        Text = request.Text ?? string.Empty,
        Priority = request.Priority,
        DueDate = request.DueDate,
        ReminderAt = request.ReminderAt,
        IsPinned = request.IsPinned
    };

    private static TodoExecutionResult ListMemoFences(AppSettings settings, DateTime now)
    {
        DateOnly today = DateOnly.FromDateTime(now);
        var summaries = new List<MemoFenceSummaryDto>();

        foreach (var fence in settings.Fences)
        {
            if (fence.Kind != FenceKind.Memo)
                continue;

            int total = fence.MemoChecklist.Count;
            int completed = fence.MemoChecklist.Count(i => i.IsCompleted);
            int overdue = fence.MemoChecklist.Count(i =>
                !i.IsCompleted && MemoHelper.EvaluateDueDate(i.DueDate, today).State == MemoDueState.Overdue);

            summaries.Add(new MemoFenceSummaryDto
            {
                Id = fence.Id,
                Title = fence.Title,
                Mode = fence.MemoMode.ToString(),
                TotalCount = total,
                PendingCount = total - completed,
                CompletedCount = completed,
                OverdueCount = overdue
            });
        }

        return new TodoExecutionResult(
            new IpcCommandResponse
            {
                Ok = true,
                Fences = summaries,
                AffectedCount = summaries.Count
            },
            Mutated: false,
            [],
            []);
    }

    private static TodoExecutionResult ListTodos(AppSettings settings, IpcCommandRequest request, DateTime now)
    {
        DateOnly today = DateOnly.FromDateTime(now);
        string status = (request.Status ?? "all").Trim().ToLowerInvariant();
        MemoPriority? filterPriority = TryParsePriorityFilter(request.Priority);
        bool overdueOnly = request.OverdueOnly == true;

        var list = new List<TodoItemDto>();
        foreach (var fence in FilterMemoFences(settings, request.Fence))
        {
            foreach (var item in fence.MemoChecklist)
            {
                if (status == "pending" && item.IsCompleted) continue;
                if (status == "completed" && !item.IsCompleted) continue;
                if (filterPriority.HasValue && item.Priority != filterPriority.Value) continue;

                var dueInfo = MemoHelper.EvaluateDueDate(item.DueDate, today);
                bool isOverdue = !item.IsCompleted && dueInfo.State == MemoDueState.Overdue;
                if (overdueOnly && !isOverdue) continue;

                list.Add(ToDto(fence, item, isOverdue));
            }
        }

        return new TodoExecutionResult(
            new IpcCommandResponse
            {
                Ok = true,
                Todos = list,
                AffectedCount = list.Count
            },
            Mutated: false,
            [],
            []);
    }

    private static TodoExecutionResult AddTodos(
        AppSettings settings,
        string? fenceSelector,
        IReadOnlyList<TodoBatchInputItem> inputs,
        DateTime now)
    {
        var validInputs = inputs.Where(i => i != null && !string.IsNullOrWhiteSpace(i.Text)).ToList();
        if (validInputs.Count == 0)
            return Fail("待办内容不能为空。");

        DateOnly today = DateOnly.FromDateTime(now);
        var (targetFence, createdNew) = ResolveOrCreateTargetMemoFence(settings, fenceSelector);

        // 若目标备忘录当前是纯文本模式，直接按当前正文重建清单，避免残留此前模式切换的旧待办造成重复
        if (targetFence.MemoMode != MemoMode.Checklist)
        {
            targetFence.MemoChecklist = MemoContentConverter.TextToChecklist(targetFence.MemoText);
            targetFence.MemoMode = MemoMode.Checklist;
        }

        var addedDtos = new List<TodoItemDto>(validInputs.Count);
        foreach (var entry in validInputs)
        {
            string? dueIso = null;
            if (!string.IsNullOrWhiteSpace(entry.DueDate) &&
                MemoHelper.TryParseUserDateInput(entry.DueDate, today, out string parsedDue))
            {
                dueIso = parsedDue;
            }

            string? reminderAt = null;
            if (!string.IsNullOrWhiteSpace(entry.ReminderAt))
            {
                TryParseReminderInput(entry.ReminderAt, now, out reminderAt);
            }

            var item = new MemoChecklistItem
            {
                Text = entry.Text.Trim(),
                IsCompleted = false,
                IsPinned = entry.IsPinned == true,
                Priority = TryParsePriorityFilter(entry.Priority) ?? MemoPriority.None,
                DueDate = dueIso,
                ReminderAt = reminderAt,
                ReminderNotified = false
            };

            targetFence.MemoChecklist.Add(item);
            bool isOverdue = MemoHelper.EvaluateDueDate(item.DueDate, today).State == MemoDueState.Overdue;
            addedDtos.Add(ToDto(targetFence, item, isOverdue));
        }

        targetFence.MemoUpdatedAtUtc = DateTime.UtcNow;

        return new TodoExecutionResult(
            new IpcCommandResponse
            {
                Ok = true,
                Message = $"已向「{targetFence.Title}」写入 {addedDtos.Count} 条待办",
                Todos = addedDtos,
                AffectedCount = addedDtos.Count
            },
            Mutated: true,
            CreatedFenceIds: createdNew ? [targetFence.Id] : [],
            UpdatedFenceIds: createdNew ? [] : [targetFence.Id]);
    }

    private static TodoExecutionResult UpdateTodo(AppSettings settings, IpcCommandRequest request, DateTime now)
    {
        var located = LocateSingleTodo(settings, request.Fence, request.Id, request.Text);
        if (located.Error != null)
            return Fail(located.Error);

        var (fence, item) = located.Match!.Value;
        DateOnly today = DateOnly.FromDateTime(now);
        bool changed = false;

        // 当同时传了 Id 与新 Text，或者只改字段时更新对应属性
        if (!string.IsNullOrWhiteSpace(request.Id) && !string.IsNullOrWhiteSpace(request.Text))
        {
            item.Text = request.Text.Trim();
            changed = true;
        }

        if (!string.IsNullOrWhiteSpace(request.Priority) && TryParsePriorityFilter(request.Priority) is { } p)
        {
            item.Priority = p;
            changed = true;
        }

        if (request.IsPinned.HasValue)
        {
            item.IsPinned = request.IsPinned.Value;
            changed = true;
        }

        if (request.DueDate != null)
        {
            string dueTrimmed = request.DueDate.Trim();
            if (string.IsNullOrEmpty(dueTrimmed) ||
                dueTrimmed.Equals("clear", StringComparison.OrdinalIgnoreCase) ||
                dueTrimmed.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                item.DueDate = null;
                changed = true;
            }
            else if (MemoHelper.TryParseUserDateInput(dueTrimmed, today, out string parsedDue))
            {
                item.DueDate = parsedDue;
                changed = true;
            }
            else
            {
                return Fail($"无法识别的截止日期：{request.DueDate}");
            }
        }

        if (request.ReminderAt != null)
        {
            if (TryParseReminderInput(request.ReminderAt, now, out string? parsedReminder))
            {
                item.ReminderAt = parsedReminder;
                item.ReminderNotified = false;
                changed = true;
            }
            else
            {
                return Fail($"无法识别的提醒时间：{request.ReminderAt}");
            }
        }

        if (request.Completed.HasValue)
        {
            item.IsCompleted = request.Completed.Value;
            changed = true;
        }

        if (changed)
            fence.MemoUpdatedAtUtc = DateTime.UtcNow;

        bool isOverdue = !item.IsCompleted && MemoHelper.EvaluateDueDate(item.DueDate, today).State == MemoDueState.Overdue;
        return new TodoExecutionResult(
            new IpcCommandResponse
            {
                Ok = true,
                Message = $"已更新「{fence.Title}」中的待办",
                Todos = [ToDto(fence, item, isOverdue)],
                AffectedCount = changed ? 1 : 0
            },
            Mutated: changed,
            [],
            changed ? [fence.Id] : []);
    }

    private static TodoExecutionResult SetTodoCompleted(
        AppSettings settings,
        IpcCommandRequest request,
        bool completed,
        DateTime now)
    {
        var located = LocateSingleTodo(settings, request.Fence, request.Id, request.Text);
        if (located.Error != null)
            return Fail(located.Error);

        var (fence, item) = located.Match!.Value;
        item.IsCompleted = completed;
        fence.MemoUpdatedAtUtc = DateTime.UtcNow;
        DateOnly today = DateOnly.FromDateTime(now);
        bool isOverdue = !item.IsCompleted && MemoHelper.EvaluateDueDate(item.DueDate, today).State == MemoDueState.Overdue;

        return new TodoExecutionResult(
            new IpcCommandResponse
            {
                Ok = true,
                Message = completed ? $"已完成：{item.Text}" : $"已恢复为未完成：{item.Text}",
                Todos = [ToDto(fence, item, isOverdue)],
                AffectedCount = 1
            },
            Mutated: true,
            [],
            [fence.Id]);
    }

    private static TodoExecutionResult DeleteTodo(AppSettings settings, IpcCommandRequest request)
    {
        var located = LocateSingleTodo(settings, request.Fence, request.Id, request.Text);
        if (located.Error != null)
            return Fail(located.Error);

        var (fence, item) = located.Match!.Value;
        fence.MemoChecklist.Remove(item);
        fence.MemoUpdatedAtUtc = DateTime.UtcNow;

        return new TodoExecutionResult(
            new IpcCommandResponse
            {
                Ok = true,
                Message = $"已删除待办：{item.Text}",
                AffectedCount = 1
            },
            Mutated: true,
            [],
            [fence.Id]);
    }

    private static (FenceData Fence, bool CreatedNew) ResolveOrCreateTargetMemoFence(AppSettings settings, string? selector)
    {
        if (!string.IsNullOrWhiteSpace(selector))
        {
            string s = selector.Trim();
            var exact = settings.Fences.FirstOrDefault(f =>
                f.Kind == FenceKind.Memo &&
                (string.Equals(f.Id, s, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(f.Title, s, StringComparison.OrdinalIgnoreCase)));
            if (exact != null)
                return (exact, false);
        }
        else
        {
            // 未指定围栏时只写入已是清单模式的备忘录；纯文本备忘录是用户的自由笔记，
            // 绝不在未点名的情况下把它改造成清单，而是新建一个「今日待办」
            var checklistFirst = settings.Fences.FirstOrDefault(f =>
                f.Kind == FenceKind.Memo && f.MemoMode == MemoMode.Checklist);
            if (checklistFirst != null)
                return (checklistFirst, false);
        }

        string title = string.IsNullOrWhiteSpace(selector) ? "今日待办" : selector.Trim();
        int existingMemos = settings.Fences.Count(f => f.Kind == FenceKind.Memo);
        var created = new FenceData
        {
            Title = title,
            Kind = FenceKind.Memo,
            MemoMode = MemoMode.Checklist,
            MemoFontSize = 13.5,
            Left = 140 + (existingMemos % 5) * 32,
            Top = 100 + (existingMemos % 5) * 32,
            Width = 340,
            Height = 320,
            TintColor = !string.IsNullOrWhiteSpace(settings.DefaultTintColor) ? settings.DefaultTintColor : "#1E1B14",
            HeaderColor = !string.IsNullOrWhiteSpace(settings.DefaultHeaderColor) ? settings.DefaultHeaderColor : "#2E2718",
            BackgroundOpacity = settings.DefaultBackgroundOpacity ?? FencePalette.DefaultOpacity
        };
        settings.Fences.Add(created);
        return (created, true);
    }

    private static IEnumerable<FenceData> FilterMemoFences(AppSettings settings, string? fenceSelector)
    {
        var memos = settings.Fences.Where(f => f.Kind == FenceKind.Memo);
        if (string.IsNullOrWhiteSpace(fenceSelector))
            return memos;

        string s = fenceSelector.Trim();
        return memos.Where(f =>
            string.Equals(f.Id, s, StringComparison.OrdinalIgnoreCase) ||
            f.Title.Contains(s, StringComparison.OrdinalIgnoreCase));
    }

    private static ((FenceData Fence, MemoChecklistItem Item)? Match, string? Error) LocateSingleTodo(
        AppSettings settings,
        string? fenceSelector,
        string? idOrPrefix,
        string? textQuery)
    {
        var candidates = new List<(FenceData Fence, MemoChecklistItem Item)>();
        foreach (var fence in FilterMemoFences(settings, fenceSelector))
        {
            foreach (var item in fence.MemoChecklist)
            {
                candidates.Add((fence, item));
            }
        }

        if (!string.IsNullOrWhiteSpace(idOrPrefix))
        {
            string idKey = idOrPrefix.Trim();
            var exact = candidates.Where(c => string.Equals(c.Item.Id, idKey, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 1)
                return (exact[0], null);

            var prefix = candidates.Where(c => c.Item.Id.StartsWith(idKey, StringComparison.OrdinalIgnoreCase)).ToList();
            if (prefix.Count == 1)
                return (prefix[0], null);
            if (prefix.Count > 1)
                return (null, $"ID 前缀「{idKey}」匹配到多条待办，请提供更完整的 ID");
            return (null, $"未找到 ID 为「{idKey}」的待办");
        }

        if (!string.IsNullOrWhiteSpace(textQuery))
        {
            string q = textQuery.Trim();
            var exactText = candidates.Where(c => string.Equals(c.Item.Text.Trim(), q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exactText.Count == 1)
                return (exactText[0], null);

            var sub = candidates.Where(c => c.Item.Text.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (sub.Count == 1)
                return (sub[0], null);
            if (sub.Count > 1)
                return (null, $"关键词「{q}」匹配到 {sub.Count} 条待办，请改用 --id 精确指定");
            return (null, $"未找到包含「{q}」的待办");
        }

        return (null, "请提供待办的 --id 或关键词");
    }

    private static MemoPriority? TryParsePriorityFilter(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        return raw.Trim().ToLowerInvariant() switch
        {
            "high" or "h" or "高" or "2" => MemoPriority.High,
            "medium" or "med" or "m" or "中" or "1" => MemoPriority.Medium,
            "none" or "low" or "0" or "无" => MemoPriority.None,
            _ => null
        };
    }

    private static TodoItemDto ToDto(FenceData fence, MemoChecklistItem item, bool isOverdue) => new()
    {
        Id = item.Id,
        FenceId = fence.Id,
        FenceTitle = fence.Title,
        Text = item.Text,
        IsCompleted = item.IsCompleted,
        IsPinned = item.IsPinned,
        Priority = item.Priority.ToString(),
        DueDate = item.DueDate,
        ReminderAt = item.ReminderAt,
        IsOverdue = isOverdue
    };

    private static TodoExecutionResult Fail(string error) => new(
        new IpcCommandResponse { Ok = false, Error = error },
        Mutated: false,
        [],
        []);
}
