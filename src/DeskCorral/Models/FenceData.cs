using System.Text.Json.Serialization;

namespace DeskCorral.Models;

/// <summary>
/// 围栏类型：自定义快捷围栏、文件夹实时传送门、桌面时钟 或 备忘录
/// </summary>
public enum FenceKind
{
    Custom = 0,
    FolderPortal = 1,
    Clock = 2,
    Memo = 3,
    Agenda = 4
}

/// <summary>
/// 备忘录内容模式：纯文本便签 或 可勾选待办清单
/// </summary>
public enum MemoMode
{
    PlainText = 0,
    Checklist = 1
}

/// <summary>
/// 围栏条目排序模式（适用于自定义围栏与文件夹传送门）
/// </summary>
public enum FenceSortMode
{
    Manual = 0,
    Name = 1,
    ModifiedDate = 2,
    Extension = 3,
    Size = 4
}

/// <summary>
/// 围栏屏幕边缘贴边停靠方位（避开底部任务栏，仅支持左/右/上边缘）
/// </summary>
public enum FenceDockEdge
{
    None = 0,
    Left = 1,
    Right = 2,
    Top = 3
}

/// <summary>
/// 备忘录与同步清单的关联。退出后再加入时要换新对象，重新按首次合并处理
/// </summary>
public sealed class TodoSyncLink
{
    public required string ListId { get; init; }

    /// <summary>
    /// 是否已完成首次合并。没完成时，本机没有的待办不能当成已删除
    /// </summary>
    public bool IsJoined { get; set; }
}

/// <summary>
/// 单个桌面围栏的持久化数据结构
/// </summary>
public sealed class FenceData
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "新围栏";
    public FenceKind Kind { get; set; } = FenceKind.Custom;

    /// <summary>
    /// 本版本不认识的围栏类型原值（新版本写入的类型被旧版本读到时）。
    /// 此时围栏按普通围栏显示，原值原样保留；换回认识该类型的版本后自动还原。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UnrecognizedKind { get; set; }

    /// <summary>
    /// 当 Kind == FolderPortal 时，映射的本地文件夹路径
    /// </summary>
    public string? PortalPath { get; set; }

    public double Left { get; set; } = 120;
    public double Top { get; set; } = 120;
    public double Width { get; set; } = 360;
    public double Height { get; set; } = 260;

    /// <summary>
    /// 是否处于卷帘折叠（Roll-up / Shade）状态
    /// </summary>
    public bool IsRolledUp { get; set; }

    /// <summary>
    /// 卷帘折叠时是否固定底边向上收起/展开（适合贴近任务栏放置的围栏）
    /// </summary>
    public bool RollUpUpward { get; set; }

    /// <summary>
    /// 屏幕边缘贴边停靠方位（None 表示普通桌面围栏）
    /// </summary>
    public FenceDockEdge DockEdge { get; set; } = FenceDockEdge.None;

    /// <summary>
    /// 围栏是否锁定位置与尺寸（防误拖）
    /// </summary>
    public bool IsLocked { get; set; }

    /// <summary>
    /// 围栏背景不透明度 (0.10 ~ 1.00，数值即底色真实 Alpha)
    /// </summary>
    public double BackgroundOpacity { get; set; } = 0.50;

    /// <summary>
    /// 围栏色调（Hex，如 #161A22）
    /// </summary>
    public string TintColor { get; set; } = "#161A22";

    /// <summary>
    /// 标题栏强调色（Hex，如 #222836）
    /// </summary>
    public string HeaderColor { get; set; } = "#1E2430";

    /// <summary>
    /// 图标尺寸 (32 / 40 / 48 / 64)
    /// </summary>
    public int IconSize { get; set; } = 40;

    /// <summary>
    /// 围栏条目排序方式（Manual 保留自定义拖拽顺序，FolderPortal 下等同按名称）
    /// </summary>
    public FenceSortMode SortMode { get; set; } = FenceSortMode.Manual;

    /// <summary>
    /// 是否降序排列（如最新修改优先）
    /// </summary>
    public bool SortDescending { get; set; }

    /// <summary>
    /// FolderPortal 模式下是否显示隐藏文件
    /// </summary>
    public bool PortalShowHiddenFiles { get; set; }

    /// <summary>
    /// 自定义围栏中保存的条目列表（FolderPortal 模式动态扫描，不依赖此列表）
    /// </summary>
    public List<FenceItem> Items { get; set; } = [];

    #region 桌面时钟配置 (Kind == Clock)

    /// <summary>
    /// 是否使用 24 小时制显示时间
    /// </summary>
    public bool ClockUse24Hour { get; set; } = true;

    /// <summary>
    /// 是否显示秒数 (HH:mm:ss vs HH:mm)
    /// </summary>
    public bool ClockShowSeconds { get; set; } = true;

    /// <summary>
    /// 是否显示农历干支日期（如“丙午年十月十九”）
    /// </summary>
    public bool ClockShowLunarDate { get; set; } = true;

    /// <summary>
    /// 是否使用高对比度纯黑卡片风格（关闭则跟随全局毛玻璃/透明样式）
    /// </summary>
    public bool ClockPureBlackCard { get; set; } = true;

    #endregion

    #region 备忘录配置 (Kind == Memo)

    /// <summary>
    /// 备忘录模式：纯文本便签 或 待办清单
    /// </summary>
    public MemoMode MemoMode { get; set; } = MemoMode.PlainText;

    /// <summary>
    /// 纯文本便签内容
    /// </summary>
    public string MemoText { get; set; } = string.Empty;

    /// <summary>
    /// 备忘录正文字号（12 ~ 20）
    /// </summary>
    public double MemoFontSize { get; set; } = 13.5;

    /// <summary>
    /// 待办清单条目列表
    /// </summary>
    public List<MemoChecklistItem> MemoChecklist { get; set; } = [];

    /// <summary>
    /// 参加的同步清单；null 表示这份待办只留在本机
    /// </summary>
    public TodoSyncLink? TodoSyncLink { get; set; }

    /// <summary>
    /// 待办清单模式下是否自动将已完成项沉底
    /// </summary>
    public bool MemoAutoSortCompletedToBottom { get; set; } = true;

    /// <summary>
    /// 待办清单模式下是否折叠隐藏已完成项
    /// </summary>
    public bool MemoHideCompleted { get; set; }

    /// <summary>
    /// 备忘录图片贴图附件列表
    /// </summary>
    public List<MemoAttachment> MemoAttachments { get; set; } = [];

    /// <summary>
    /// 备忘录最后编辑时间（UTC）
    /// </summary>
    public DateTime? MemoUpdatedAtUtc { get; set; }

    #endregion

    #region 日程围栏配置 (Kind == Agenda)

    /// <summary>
    /// 日程围栏显示范围（天，含今天：1 / 3 / 7 / 14）
    /// </summary>
    public int AgendaDaysAhead { get; set; } = 7;

    #endregion
}
