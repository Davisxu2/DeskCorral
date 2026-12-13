using System.Text.Json.Serialization;

namespace DeskCorral.Models;

/// <summary>
/// 自定义围栏条目类型：普通快捷入口 或 围栏内虚拟子组（组中组）
/// </summary>
public enum FenceItemKind
{
    Entry = 0,
    Group = 1
}

/// <summary>
/// 围栏内的单个图标条目（文件、文件夹、快捷方式、网址，或虚拟子组）
/// </summary>
public sealed class FenceItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// 条目类型（默认 Entry，完全向后兼容旧版 config.json）
    /// </summary>
    public FenceItemKind Kind { get; set; } = FenceItemKind.Entry;

    /// <summary>
    /// 显示名称（支持自定义重命名，不影响原文件名；子组模式下为子组名称）
    /// </summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// 目标本地路径或 URL（子组模式下为空字符串）
    /// </summary>
    public string TargetPath { get; set; } = string.Empty;

    /// <summary>
    /// 是否为磁盘文件夹（仅 Kind == Entry 时有效）
    /// </summary>
    public bool IsDirectory { get; set; }

    /// <summary>
    /// 当 Kind == Group 时，包含的子条目列表（支持多层虚拟子组；普通条目为 null 不写入 JSON）
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<FenceItem>? Children { get; set; }

    /// <summary>
    /// 子组以“围栏内嵌套分区”展示时是否折叠（仅 Kind == Group 有效；默认展开，false 不写入 JSON）
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsCollapsed { get; set; }

    /// <summary>
    /// 子组以自由画布卡片定位展示时的左边距（DIP，仅 Kind == Group 且自由定位时写入 JSON）
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CanvasLeft { get; set; }

    /// <summary>
    /// 子组以自由画布卡片定位展示时的上边距（DIP，仅 Kind == Group 且自由定位时写入 JSON）
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CanvasTop { get; set; }

    /// <summary>
    /// 子组以自由画布卡片定位展示时的宽度（DIP，仅 Kind == Group 且自由定位时写入 JSON）
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CanvasWidth { get; set; }

    /// <summary>
    /// 子组以自由画布卡片定位展示时的高度（DIP，仅 Kind == Group 且自由定位时写入 JSON）
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CanvasHeight { get; set; }

    [JsonIgnore]
    public bool IsGroup => Kind == FenceItemKind.Group;

    [JsonIgnore]
    public bool HasCanvasBounds =>
        IsGroup &&
        CanvasLeft.HasValue && CanvasTop.HasValue && CanvasWidth.HasValue && CanvasHeight.HasValue &&
        double.IsFinite(CanvasLeft.Value) && double.IsFinite(CanvasTop.Value) &&
        double.IsFinite(CanvasWidth.Value) && double.IsFinite(CanvasHeight.Value) &&
        CanvasWidth.Value > 0 && CanvasHeight.Value > 0;
}
