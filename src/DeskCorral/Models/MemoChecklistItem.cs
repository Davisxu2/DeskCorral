namespace DeskCorral.Models;

/// <summary>
/// 待办事项优先级
/// </summary>
public enum MemoPriority
{
    None = 0,
    Medium = 1,
    High = 2
}

/// <summary>
/// 备忘录待办清单单条任务模型
/// </summary>
public sealed class MemoChecklistItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }

    /// <summary>
    /// 是否星标置顶（优先排在清单顶部）
    /// </summary>
    public bool IsPinned { get; set; }

    /// <summary>
    /// 待办优先级（无 / 中 / 高）
    /// </summary>
    public MemoPriority Priority { get; set; } = MemoPriority.None;

    /// <summary>
    /// 到期日期（ISO 格式 yyyy-MM-dd，空表示无截止日）
    /// </summary>
    public string? DueDate { get; set; }

    /// <summary>
    /// 本地到点提醒时间（ISO 格式 yyyy-MM-ddTHH:mm，空表示无提醒）
    /// </summary>
    public string? ReminderAt { get; set; }

    /// <summary>
    /// 当前 ReminderAt 是否已弹出过气泡提醒
    /// </summary>
    public bool ReminderNotified { get; set; }
}
