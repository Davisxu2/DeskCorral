using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>嵌套分区在某一行上的一段边框（多层分区时逐层叠加，越内层越深）。</summary>
public sealed class SectionFrameSegment
{
    public Thickness Margin { get; init; }
    public Thickness BorderThickness { get; init; }
    public CornerRadius CornerRadius { get; init; }
}

/// <summary>
/// 图标网格中的一行：一行图标，或嵌套分区（子组）的标题 / 空占位 / 收尾行。
/// 行级虚拟化容器按 Kind 选择模板，边框段由 <see cref="Frames"/> 叠加绘制，零像素着色器。
/// </summary>
public sealed class FenceRowViewModel : INotifyPropertyChanged
{
    /// <summary>每一层嵌套分区左右各缩进的宽度（DIP）。</summary>
    public const double SectionIndent = 7.0;
    private const double SectionOuterGap = 3.0;

    private bool _isDropTarget;
    private double _spacerHeight;

    public required FenceLayoutRow Layout
    {
        get => _layout;
        init
        {
            _layout = value;
            _spacerHeight = value.SpacerHeight;
        }
    }
    private readonly FenceLayoutRow _layout = null!;
    public FenceLayoutRowKind Kind => Layout.Kind;
    public int Depth => Layout.Depth;
    public FenceItem? Group => Layout.Group;
    public IReadOnlyList<FenceItemTileViewModel> Tiles { get; init; } = [];
    public IReadOnlyList<SectionFrameSegment> Frames { get; init; } = [];
    public Thickness ContentMargin { get; init; }

    public string Title => string.IsNullOrWhiteSpace(Group?.DisplayName) ? "未命名子组" : Group!.DisplayName;
    public string CountText => Layout.EntryCount > 0 ? Layout.EntryCount.ToString() : string.Empty;
    public double SpacerHeight
    {
        get => _spacerHeight;
        set
        {
            if (Math.Abs(_spacerHeight - value) > 0.01)
            {
                _spacerHeight = value;
                OnPropertyChanged();
            }
        }
    }
    public bool IsCollapsed => Layout.IsCollapsed;
    public double ChevronAngle => Layout.IsCollapsed ? -90.0 : 0.0;
    public string HeaderToolTip => Layout.IsCollapsed
        ? $"{Title}（已折叠 {Layout.EntryCount} 项）\n单击展开 · 右键管理 · 拖动标题可移动整个分区"
        : $"{Title}\n单击折叠 · 右键管理 · 拖动标题可移动整个分区";

    public bool IsDropTarget
    {
        get => _isDropTarget;
        set { if (_isDropTarget != value) { _isDropTarget = value; OnPropertyChanged(); } }
    }

    public static FenceRowViewModel Create(FenceLayoutRow layout, IReadOnlyList<FenceItemTileViewModel> tiles)
    {
        var frames = new SectionFrameSegment[layout.Edges.Count];
        for (int i = 0; i < layout.Edges.Count; i++)
        {
            var edge = layout.Edges[i];
            double side = i * SectionIndent;
            double top = edge is SectionFrameEdge.Top or SectionFrameEdge.Single ? SectionOuterGap : 0;
            double bottom = edge is SectionFrameEdge.Bottom or SectionFrameEdge.Single ? SectionOuterGap : 0;
            frames[i] = new SectionFrameSegment
            {
                Margin = new Thickness(side, top, side, bottom),
                BorderThickness = edge switch
                {
                    SectionFrameEdge.Top => new Thickness(1, 1, 1, 0),
                    SectionFrameEdge.Bottom => new Thickness(1, 0, 1, 1),
                    SectionFrameEdge.Single => new Thickness(1),
                    _ => new Thickness(1, 0, 1, 0)
                },
                CornerRadius = edge switch
                {
                    SectionFrameEdge.Top => new CornerRadius(8, 8, 0, 0),
                    SectionFrameEdge.Bottom => new CornerRadius(0, 0, 8, 8),
                    SectionFrameEdge.Single => new CornerRadius(8),
                    _ => new CornerRadius(0)
                }
            };
        }

        Thickness content = layout.Kind == FenceLayoutRowKind.SectionHeader
            ? new Thickness((layout.Depth - 1) * SectionIndent + 6, SectionOuterGap, (layout.Depth - 1) * SectionIndent + 6,
                layout.IsCollapsed ? SectionOuterGap : 0)
            : new Thickness(layout.Depth * SectionIndent + (layout.Depth > 0 ? 2 : 0), 0, layout.Depth * SectionIndent, 0);

        return new FenceRowViewModel
        {
            Layout = layout,
            Tiles = tiles,
            Frames = frames,
            ContentMargin = content
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
