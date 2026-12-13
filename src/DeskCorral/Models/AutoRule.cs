namespace DeskCorral.Models;

/// <summary>
/// 自动归类规则：按文件后缀或文件名关键词将文件归入指定围栏
/// </summary>
public sealed class AutoRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新规则";
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// 逗号或分号分隔的扩展名列表，例如 ".png,.jpg,.jpeg,.webp"；支持 "*" 或 "folder" 匹配文件夹
    /// </summary>
    public string Extensions { get; set; } = string.Empty;

    /// <summary>
    /// 可选：文件名包含关键词（逗号分隔，留空则不限制）
    /// </summary>
    public string NameContains { get; set; } = string.Empty;

    /// <summary>
    /// 目标围栏 ID
    /// </summary>
    public string TargetFenceId { get; set; } = string.Empty;
}
