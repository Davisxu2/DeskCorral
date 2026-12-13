using System.IO;

namespace DeskCorral.Models;

/// <summary>
/// 备忘录图片贴图附件元数据（仅存储纯文件名，原图副本位于 %AppData%\DeskCorral\memo-assets\&lt;FenceId&gt;\）。
/// </summary>
public sealed class MemoAttachment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FileName { get; set; } = string.Empty;
    public string? Caption { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// 校验附件文件名仅为单层安全文件名，阻止任何相对路径穿越或盘符路径。
    /// </summary>
    public static bool IsValidFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        string trimmed = fileName.Trim();
        if (trimmed.Length > 128)
            return false;

        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
        {
            return false;
        }

        return string.Equals(Path.GetFileName(trimmed), trimmed, StringComparison.Ordinal);
    }
}
