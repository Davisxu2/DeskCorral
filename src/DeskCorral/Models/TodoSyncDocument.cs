namespace DeskCorral.Models;

/// <summary>一次修改的编号：哪台电脑的第几次修改。用它判断先后，不使用时钟。</summary>
public sealed record TodoSyncStamp(string DeviceId, long Number);

public sealed record TodoSyncWrite<T>(TodoSyncStamp Stamp, T Value);

/// <summary>
/// 待办的一个可独立合并的方面。几台电脑互不知情地修改时 <see cref="Writes"/> 会有多条，全部保留。
/// </summary>
public sealed record TodoSyncField<T>
{
    public List<TodoSyncWrite<T>> Writes { get; init; } = [];

    /// <summary>已经看过每台电脑的第几次修改；看过但不在 Writes 里的，就是已被替换的旧值。</summary>
    public Dictionary<string, long> Seen { get; init; } = [];
}

/// <summary>文字、截止日和提醒时间算同一个方面，一起冲突、一起保留。</summary>
public sealed record TodoSyncContent(string Text, string? DueDate, string? ReminderAt);

public sealed record TodoSyncItem
{
    public required string Id { get; init; }
    public TodoSyncField<TodoSyncContent> Content { get; init; } = new();

    /// <summary>已拆成独立待办的冲突写法。写法本身仍留在 Content 里，否则几台电脑各留不同的一条时会互相抵消。</summary>
    public List<TodoSyncWrite<TodoSyncContent>> ContentSplitIntoCopies { get; init; } = [];

    public TodoSyncField<bool> IsCompleted { get; init; } = new();
    public TodoSyncField<bool> IsPinned { get; init; } = new();
    public TodoSyncField<MemoPriority> Priority { get; init; } = new();

    /// <summary>
    /// 删除时已经看过的修改；空表示没删过。只要还有没看过的修改，待办就仍然保留。
    /// 删除后各字段的内容不清除，这样恢复时总能得到最新内容。
    /// </summary>
    public Dictionary<string, long> DeletedAfterSeeing { get; init; } = [];
    // 还原电脑后编号可能复用，删除只覆盖确实见过的写法。
    public List<TodoSyncWrite<TodoSyncContent>> DeletedContent { get; init; } = [];
}

public sealed record TodoSyncList
{
    public required string Id { get; init; }

    /// <summary>新建同步清单时的标题，只用于在其他电脑上辨认；之后各台改名互不影响。</summary>
    public required string Title { get; init; }

    public List<TodoSyncItem> Items { get; init; } = [];
}

/// <summary>一台电脑的全部同步记录：既是它在网盘文件夹里的文件内容，也是它本机的同步记录。</summary>
public sealed record TodoSyncDocument
{
    public required string DeviceId { get; init; }
    public required string DeviceName { get; init; }

    /// <summary>这台电脑用过的最大修改编号。</summary>
    public long LastStampNumber { get; init; }

    public List<TodoSyncList> Lists { get; init; } = [];
}

/// <summary>和某一次保存的 config.json 对应的同步记录，用 <see cref="AppSettings.TodoSyncRevision"/> 配对。</summary>
public sealed record TodoSyncStateVersion(string Revision, TodoSyncDocument Document);
