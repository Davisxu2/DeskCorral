using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Views.Controls;

/// <summary>
/// 父围栏内部自由画布子围栏的视图模型，双向同步 <see cref="FenceItem"/> 的画布位置与尺寸。
/// </summary>
public sealed class CanvasSubFenceViewModel : INotifyPropertyChanged
{
    private IReadOnlyList<FenceItemTileViewModel> _tiles = [];
    private bool _canEditLayout = true;
    private bool _isDropTarget;
    private bool _isResizing;
    private int _zIndex;
    private int _entryCount;
    private double _viewportWidth = 400;

    public required FenceItem Group { get; init; }

    public string Id => Group.Id;

    public IReadOnlyList<FenceItemTileViewModel> Tiles
    {
        get => _tiles;
        set
        {
            _tiles = value ?? [];
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyHintVisibility));
        }
    }

    public int EntryCount
    {
        get => _entryCount;
        set
        {
            if (_entryCount != value)
            {
                _entryCount = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public string Title
    {
        get => string.IsNullOrWhiteSpace(Group.DisplayName) ? "未命名子围栏" : Group.DisplayName;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? "未命名子围栏" : value.Trim();
            if (!string.Equals(Group.DisplayName, normalized, StringComparison.Ordinal))
            {
                Group.DisplayName = normalized;
                OnPropertyChanged();
            }
        }
    }

    public string CountText => EntryCount > 0 ? EntryCount.ToString() : string.Empty;

    public double Left
    {
        get => Group.CanvasLeft ?? CanvasSubFenceGeometry.EdgePadding;
        set
        {
            double rounded = Math.Round(value);
            if (!Group.CanvasLeft.HasValue || Math.Abs(Group.CanvasLeft.Value - rounded) > 0.01)
            {
                Group.CanvasLeft = rounded;
                OnPropertyChanged();
            }
        }
    }

    public double Top
    {
        get => Group.CanvasTop ?? CanvasSubFenceGeometry.EdgePadding;
        set
        {
            double rounded = Math.Round(value);
            if (!Group.CanvasTop.HasValue || Math.Abs(Group.CanvasTop.Value - rounded) > 0.01)
            {
                Group.CanvasTop = rounded;
                OnPropertyChanged();
            }
        }
    }

    public double Width
    {
        get => Math.Max(CanvasSubFenceGeometry.MinWidth, Group.CanvasWidth ?? 220);
        set
        {
            double rounded = Math.Round(Math.Max(CanvasSubFenceGeometry.MinWidth, value));
            if (!Group.CanvasWidth.HasValue || Math.Abs(Group.CanvasWidth.Value - rounded) > 0.01)
            {
                Group.CanvasWidth = rounded;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ResizeSizeText));
            }
        }
    }

    public double Height
    {
        get => Math.Max(CanvasSubFenceGeometry.MinHeight, Group.CanvasHeight ?? 160);
        set
        {
            double rounded = Math.Round(Math.Max(CanvasSubFenceGeometry.MinHeight, value));
            if (!Group.CanvasHeight.HasValue || Math.Abs(Group.CanvasHeight.Value - rounded) > 0.01)
            {
                Group.CanvasHeight = rounded;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayHeight));
                OnPropertyChanged(nameof(ResizeSizeText));
            }
        }
    }

    public double DisplayHeight => IsCollapsed ? CanvasSubFenceGeometry.CollapsedHeight : Height;

    public bool IsCollapsed
    {
        get => Group.IsCollapsed;
        set
        {
            if (Group.IsCollapsed != value)
            {
                Group.IsCollapsed = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayHeight));
                OnPropertyChanged(nameof(ChevronAngle));
                OnPropertyChanged(nameof(ContentVisibility));
                OnPropertyChanged(nameof(EmptyHintVisibility));
                OnPropertyChanged(nameof(ExpandedResizeVisibility));
                OnPropertyChanged(nameof(ResizeSizeText));
            }
        }
    }

    public double ChevronAngle => IsCollapsed ? -90.0 : 0.0;
    public bool IsEmpty => Tiles.Count == 0;
    public Visibility ContentVisibility => IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EmptyHintVisibility => !IsCollapsed && Tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ExpandedResizeVisibility => !IsCollapsed && CanEditLayout ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HorizontalResizeVisibility => CanEditLayout ? Visibility.Visible : Visibility.Collapsed;

    public bool CanEditLayout
    {
        get => _canEditLayout;
        set
        {
            if (_canEditLayout != value)
            {
                _canEditLayout = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ExpandedResizeVisibility));
                OnPropertyChanged(nameof(HorizontalResizeVisibility));
                OnPropertyChanged(nameof(HeaderCursor));
            }
        }
    }

    public Cursor HeaderCursor => CanEditLayout ? Cursors.SizeAll : Cursors.Arrow;

    public bool IsDropTarget
    {
        get => _isDropTarget;
        set
        {
            if (_isDropTarget != value)
            {
                _isDropTarget = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsResizing
    {
        get => _isResizing;
        set
        {
            if (_isResizing != value)
            {
                _isResizing = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ResizeOverlayVisibility));
            }
        }
    }

    public Visibility ResizeOverlayVisibility => IsResizing ? Visibility.Visible : Visibility.Collapsed;
    public string ResizeSizeText => $"{(int)Math.Round(Width)} × {(int)Math.Round(DisplayHeight)}";

    public int ZIndex
    {
        get => _zIndex;
        set
        {
            if (_zIndex != value)
            {
                _zIndex = value;
                OnPropertyChanged();
            }
        }
    }

    public double ViewportWidth
    {
        get => _viewportWidth;
        set => _viewportWidth = Math.Max(CanvasSubFenceGeometry.MinWidth + CanvasSubFenceGeometry.EdgePadding * 2, value);
    }

    public int SnapGridSize { get; set; }

    public Rect GetBoundsRect() => new(Left, Top, Width, Height);

    public void ApplyBoundsRect(Rect rect)
    {
        Left = rect.X;
        Top = rect.Y;
        Width = rect.Width;
        Height = rect.Height;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
