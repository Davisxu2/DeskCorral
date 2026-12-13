namespace DeskCorral.Models;

/// <summary>
/// 单个围栏的位置、尺寸与折叠状态快照（用于多屏拓扑自适应与命名布局方案）。
/// </summary>
public sealed class FenceBoundsSnapshot
{
    public string FenceId { get; set; } = string.Empty;
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool IsRolledUp { get; set; }
    public bool RollUpUpward { get; set; }
    public FenceDockEdge DockEdge { get; set; }
}

/// <summary>
/// 用户命名的桌面布局快照方案（如“双屏开发”“单屏演示”）。
/// </summary>
public sealed class LayoutSnapshot
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "未命名布局";
    public string DisplaySignature { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public List<FenceBoundsSnapshot> Fences { get; set; } = [];
}
