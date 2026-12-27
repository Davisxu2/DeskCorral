using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;
using DeskCorral.Views.Controls;

namespace DeskCorral.Views;

public sealed class FenceItemTileViewModel : INotifyPropertyChanged
{
    private ImageSource? _icon;
    private ImageSource? _previewIcon0;
    private ImageSource? _previewIcon1;
    private ImageSource? _previewIcon2;
    private ImageSource? _previewIcon3;
    private bool _isSelected;
    private bool _isPressed;
    private bool _isLaunching;
    private bool _isMissing;
    private bool _isDropTarget;

    public required FenceItem Model { get; init; }
    public bool IsGroup => Model.IsGroup;
    public int ChildCount { get; init; }
    public string PreviewSignature { get; init; } = string.Empty;
    public bool HasChildCountBadge => IsGroup && ChildCount > 0;
    public string ChildCountText => ChildCount > 99 ? "99+" : ChildCount.ToString();
    public bool HasPreviewIcons => _previewIcon0 != null || _previewIcon1 != null || _previewIcon2 != null || _previewIcon3 != null;
    public string DisplayName => Model.DisplayName;
    public string ToolTipText => IsGroup
        ? (ChildCount > 0
            ? $"{Model.DisplayName}\n虚拟子组 · 包含 {ChildCount} 个项目（点击进入，右键管理）"
            : $"{Model.DisplayName}\n空虚拟子组（拖放文件或图标至此归类）")
        : (_isMissing
            ? $"{Model.TargetPath}\n（目标路径已不存在，右键可移除或清理失效条目）"
            : Model.TargetPath);

    public ImageSource? Icon
    {
        get => _icon;
        set { if (!ReferenceEquals(_icon, value)) { _icon = value; OnPropertyChanged(); } }
    }

    public ImageSource? PreviewIcon0
    {
        get => _previewIcon0;
        set { if (!ReferenceEquals(_previewIcon0, value)) { _previewIcon0 = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasPreviewIcons)); } }
    }

    public ImageSource? PreviewIcon1
    {
        get => _previewIcon1;
        set { if (!ReferenceEquals(_previewIcon1, value)) { _previewIcon1 = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasPreviewIcons)); } }
    }

    public ImageSource? PreviewIcon2
    {
        get => _previewIcon2;
        set { if (!ReferenceEquals(_previewIcon2, value)) { _previewIcon2 = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasPreviewIcons)); } }
    }

    public ImageSource? PreviewIcon3
    {
        get => _previewIcon3;
        set { if (!ReferenceEquals(_previewIcon3, value)) { _previewIcon3 = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasPreviewIcons)); } }
    }

    public void SetPreviewIcon(int slot, ImageSource? icon)
    {
        switch (slot)
        {
            case 0: PreviewIcon0 = icon; break;
            case 1: PreviewIcon1 = icon; break;
            case 2: PreviewIcon2 = icon; break;
            case 3: PreviewIcon3 = icon; break;
        }
    }

    public int IconSize { get; init; }
    public double TileWidth => Math.Max(74, IconSize + 36);

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public bool IsPressed
    {
        get => _isPressed;
        set { if (_isPressed != value) { _isPressed = value; OnPropertyChanged(); } }
    }

    public bool IsLaunching
    {
        get => _isLaunching;
        set { if (_isLaunching != value) { _isLaunching = value; OnPropertyChanged(); } }
    }

    public bool IsMissing
    {
        get => _isMissing;
        set
        {
            if (_isMissing != value)
            {
                _isMissing = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    public bool IsDropTarget
    {
        get => _isDropTarget;
        set { if (_isDropTarget != value) { _isDropTarget = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class MemoChecklistItemViewModel : INotifyPropertyChanged
{
    private static readonly SolidColorBrush HighPriorityBrush = FencePalette.FreezeBrush("#FF453A");
    private static readonly SolidColorBrush MediumPriorityBrush = FencePalette.FreezeBrush("#FF9F0A");
    private static readonly SolidColorBrush TransparentBrush = FencePalette.FreezeBrush("#00000000");

    private static readonly SolidColorBrush OverdueBgBrush = FencePalette.FreezeBrush("#38FF453A");
    private static readonly SolidColorBrush OverdueFgBrush = FencePalette.FreezeBrush("#FF6961");
    private static readonly SolidColorBrush OverdueLightFgBrush = FencePalette.FreezeBrush("#D70015");
    private static readonly SolidColorBrush TodayBgBrush = FencePalette.FreezeBrush("#34FFD60A");
    private static readonly SolidColorBrush TodayFgBrush = FencePalette.FreezeBrush("#FFD60A");
    private static readonly SolidColorBrush TodayLightBgBrush = FencePalette.FreezeBrush("#32B87200");
    private static readonly SolidColorBrush TodayLightFgBrush = FencePalette.FreezeBrush("#9A5B00");
    private static readonly SolidColorBrush UpcomingBgBrush = FencePalette.FreezeBrush("#1EFFFFFF");
    private static readonly SolidColorBrush UpcomingFgBrush = FencePalette.FreezeBrush("#B8D1D1D6");
    private static readonly SolidColorBrush UpcomingLightBgBrush = FencePalette.FreezeBrush("#18000000");
    private static readonly SolidColorBrush UpcomingLightFgBrush = FencePalette.FreezeBrush("#B03C3C43");

    private double _fontSize;
    private bool _isDropTarget;
    private bool _isHighlighted;
    private bool _isLightSurface;

    public required MemoChecklistItem Model { get; init; }

    public string Text
    {
        get => Model.Text;
        set
        {
            string normalized = value ?? string.Empty;
            if (!string.Equals(Model.Text, normalized, StringComparison.Ordinal))
            {
                Model.Text = normalized;
                OnPropertyChanged();
            }
        }
    }

    public bool IsCompleted
    {
        get => Model.IsCompleted;
        set
        {
            if (Model.IsCompleted != value)
            {
                Model.IsCompleted = value;
                OnPropertyChanged();
                RefreshDueDisplay();
            }
        }
    }

    public bool IsPinned
    {
        get => Model.IsPinned;
        set
        {
            if (Model.IsPinned != value)
            {
                Model.IsPinned = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PinToolTip));
            }
        }
    }

    public string PinToolTip => Model.IsPinned ? "取消星标置顶" : "星标置顶此条待办";

    public MemoPriority Priority
    {
        get => Model.Priority;
        set
        {
            if (Model.Priority != value)
            {
                Model.Priority = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PriorityVisibility));
                OnPropertyChanged(nameof(PriorityBrush));
                OnPropertyChanged(nameof(PriorityToolTip));
            }
        }
    }

    public Visibility PriorityVisibility => Model.Priority == MemoPriority.None ? Visibility.Collapsed : Visibility.Visible;

    public SolidColorBrush PriorityBrush => Model.Priority switch
    {
        MemoPriority.High => HighPriorityBrush,
        MemoPriority.Medium => MediumPriorityBrush,
        _ => TransparentBrush
    };

    public string PriorityToolTip => $"{MemoHelper.GetPriorityLabel(Model.Priority)}（点击切换）";

    public string? DueDate
    {
        get => Model.DueDate;
        set
        {
            if (!string.Equals(Model.DueDate, value, StringComparison.Ordinal))
            {
                Model.DueDate = value;
                OnPropertyChanged();
                RefreshDueDisplay();
            }
        }
    }

    public Visibility DueVisibility =>
        string.IsNullOrWhiteSpace(Model.DueDate) && string.IsNullOrWhiteSpace(Model.ReminderAt)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public string DueDisplayText
    {
        get
        {
            string due = MemoHelper.EvaluateDueDate(Model.DueDate).DisplayText;
            if (string.IsNullOrWhiteSpace(Model.ReminderAt))
                return due;
            string timePart = Model.ReminderAt.Length >= 16 ? Model.ReminderAt[11..16] : Model.ReminderAt;
            return string.IsNullOrEmpty(due) ? $"⏰ {timePart}" : $"{due} ⏰{timePart}";
        }
    }

    public string DueToolTip => (Model.DueDate, Model.ReminderAt) switch
    {
        (null or "", null or "") => "设置到期日期",
        (not null and not "", null or "") => $"到期日：{Model.DueDate}（点击修改或清除）",
        (null or "", not null and not "") => $"提醒时间：{Model.ReminderAt.Replace('T', ' ')}（右键可调整）",
        _ => $"到期日：{Model.DueDate} · 提醒：{Model.ReminderAt!.Replace('T', ' ')}"
    };

    public SolidColorBrush DueBackground
    {
        get
        {
            var upcoming = _isLightSurface ? UpcomingLightBgBrush : UpcomingBgBrush;
            if (Model.IsCompleted) return upcoming;
            return MemoHelper.EvaluateDueDate(Model.DueDate).State switch
            {
                MemoDueState.Overdue => OverdueBgBrush,
                MemoDueState.Today => _isLightSurface ? TodayLightBgBrush : TodayBgBrush,
                _ => upcoming
            };
        }
    }

    public SolidColorBrush DueForeground
    {
        get
        {
            var upcoming = _isLightSurface ? UpcomingLightFgBrush : UpcomingFgBrush;
            if (Model.IsCompleted) return upcoming;
            return MemoHelper.EvaluateDueDate(Model.DueDate).State switch
            {
                MemoDueState.Overdue => _isLightSurface ? OverdueLightFgBrush : OverdueFgBrush,
                MemoDueState.Today => _isLightSurface ? TodayLightFgBrush : TodayFgBrush,
                _ => upcoming
            };
        }
    }

    public bool IsLightSurface
    {
        get => _isLightSurface;
        set
        {
            if (_isLightSurface != value)
            {
                _isLightSurface = value;
                RefreshDueDisplay();
            }
        }
    }

    public double FontSize
    {
        get => _fontSize;
        set
        {
            if (Math.Abs(_fontSize - value) > 0.01)
            {
                _fontSize = value;
                OnPropertyChanged();
            }
        }
    }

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

    public bool IsHighlighted
    {
        get => _isHighlighted;
        set
        {
            if (_isHighlighted != value)
            {
                _isHighlighted = value;
                OnPropertyChanged();
            }
        }
    }

    public void RefreshDueDisplay()
    {
        OnPropertyChanged(nameof(DueVisibility));
        OnPropertyChanged(nameof(DueDisplayText));
        OnPropertyChanged(nameof(DueToolTip));
        OnPropertyChanged(nameof(DueBackground));
        OnPropertyChanged(nameof(DueForeground));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class MemoAttachmentViewModel : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;

    public required MemoAttachment Model { get; init; }
    public required string FullPath { get; init; }

    public string ToolTipText => string.IsNullOrWhiteSpace(Model.Caption)
        ? "点击用默认看图器打开"
        : $"{Model.Caption}（点击用默认看图器打开）";

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (!ReferenceEquals(_thumbnail, value))
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class FenceWindow : Window
{
    private const double CollapsedHeight = 36.0;
    private const string InternalDragFormat = "DeskCorral.ItemMove";

    // 复用冻结后的缓动函数实例，避免每次悬停/点击动画反复堆分配
    private static readonly CubicEase EaseOutCubic = FreezeEase(new CubicEase { EasingMode = EasingMode.EaseOut });
    private static readonly CubicEase EaseInCubic = FreezeEase(new CubicEase { EasingMode = EasingMode.EaseIn });
    private static readonly CubicEase EaseInOutCubic = FreezeEase(new CubicEase { EasingMode = EasingMode.EaseInOut });
    private static readonly BackEase SpringSoft = FreezeEase(new BackEase { Amplitude = 0.36, EasingMode = EasingMode.EaseOut });
    private static readonly BackEase SpringMedium = FreezeEase(new BackEase { Amplitude = 0.48, EasingMode = EasingMode.EaseOut });
    private static readonly BackEase SpringBouncy = FreezeEase(new BackEase { Amplitude = 0.62, EasingMode = EasingMode.EaseOut });
    private static readonly BounceEase LaunchBounce = FreezeEase(new BounceEase { Bounces = 1, Bounciness = 2.6, EasingMode = EasingMode.EaseOut });

    // 预冻结角标、文字与自适应浅/深表面画刷，杜绝主题切换或元数据刷新时的重复堆分配
    private static readonly SolidColorBrush BadgeAmberBrush = FencePalette.FreezeBrush(Color.FromRgb(0xE8, 0xB0, 0x4A));
    private static readonly SolidColorBrush BadgeAmberLightBrush = FencePalette.FreezeBrush(Color.FromRgb(0xA8, 0x6A, 0x08));
    private static readonly SolidColorBrush TitleDarkSurfaceBrush = FencePalette.FreezeBrush(Color.FromRgb(0xF5, 0xF5, 0xF7));
    // UI 线程专属的有界冻结画刷缓存（最多 128 条），悬停切换边框高光零堆分配
    private static readonly Dictionary<uint, SolidColorBrush> FrozenSurfaceBrushCache = new(64);
    private static readonly SolidColorBrush TitleLightSurfaceBrush = FencePalette.FreezeBrush(Color.FromRgb(0x1C, 0x1C, 0x1E));
    private static readonly SolidColorBrush HeaderMetaDarkSurfaceBrush = FencePalette.FreezeBrush(Color.FromRgb(0xA4, 0xA5, 0xAF));
    private static readonly SolidColorBrush HeaderMetaLightSurfaceBrush = FencePalette.FreezeBrush(Color.FromRgb(0x5B, 0x5F, 0x69));
    private static readonly SolidColorBrush LockDarkSurfaceBrush = FencePalette.FreezeBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LockLightSurfaceBrush = FencePalette.FreezeBrush(Color.FromArgb(0x88, 0x1C, 0x1C, 0x1E));
    private static readonly SolidColorBrush EditBgDarkBrush = FencePalette.FreezeBrush("#1A1A1D");
    private static readonly SolidColorBrush EditBgLightBrush = FencePalette.FreezeBrush("#D8FFFFFF");
    private static readonly SolidColorBrush EditBorderDarkBrush = FencePalette.FreezeBrush("#343438");
    private static readonly SolidColorBrush EditBorderLightBrush = FencePalette.FreezeBrush("#38000000");
    private static readonly SolidColorBrush PrivacyMaskDarkBg = FencePalette.FreezeBrush("#E0161A22");
    private static readonly SolidColorBrush PrivacyMaskLightBg = FencePalette.FreezeBrush("#E4F2F4F8");
    private static readonly SolidColorBrush PrivacyBadgeDarkBg = FencePalette.FreezeBrush("#1FFFFFFF");
    private static readonly SolidColorBrush PrivacyBadgeLightBg = FencePalette.FreezeBrush("#16000000");
    private static readonly SolidColorBrush PrivacyIconDarkStroke = FencePalette.FreezeBrush("#D1D1D6");
    private static readonly SolidColorBrush PrivacyIconLightStroke = FencePalette.FreezeBrush("#3A3A3C");
    private static readonly SolidColorBrush PrivacyHintDarkBrush = FencePalette.FreezeBrush("#8E8E93");
    private static readonly SolidColorBrush PrivacyHintLightBrush = FencePalette.FreezeBrush("#636366");

    private static readonly SolidColorBrush TileLabelPillDarkFrostedBrush = FencePalette.FreezeBrush("#1C000000");
    private static readonly SolidColorBrush TileLabelPillLightFrostedBrush = FencePalette.FreezeBrush("#34FFFFFF");
    private static readonly SolidColorBrush TileLabelPillTransparentBrush = FencePalette.FreezeBrush("#58000000");

    private static readonly (string Key, SolidColorBrush Dark, SolidColorBrush Light)[] SurfaceResourcePairs =
    [
        ("FenceScrollThumbBrush", FencePalette.FreezeBrush("#42FFFFFF"), FencePalette.FreezeBrush("#3D000000")),
        ("FenceScrollThumbHoverBrush", FencePalette.FreezeBrush("#78FFFFFF"), FencePalette.FreezeBrush("#66000000")),
        ("FenceScrollThumbDragBrush", FencePalette.FreezeBrush("#ACFFFFFF"), FencePalette.FreezeBrush("#8A000000")),
        ("FenceHeaderButtonForeground", FencePalette.FreezeBrush("#D4D6DC"), FencePalette.FreezeBrush("#3A3A3C")),
        ("FenceHeaderButtonHoverForeground", FencePalette.FreezeBrush("#FFFFFF"), FencePalette.FreezeBrush("#111113")),
        ("FenceHeaderButtonHoverBg", FencePalette.FreezeBrush("#24FFFFFF"), FencePalette.FreezeBrush("#16000000")),
        ("FenceHeaderButtonPressedBg", FencePalette.FreezeBrush("#38FFFFFF"), FencePalette.FreezeBrush("#26000000")),
        ("TileLabelTextBrush", FencePalette.FreezeBrush("#F5F6F8"), FencePalette.FreezeBrush("#1C1C1E")),
        ("TileLabelPillBrush", TileLabelPillDarkFrostedBrush, TileLabelPillLightFrostedBrush),
        ("TileHoverBgBrush", FencePalette.FreezeBrush("#26FFFFFF"), FencePalette.FreezeBrush("#1C000000")),
        ("TileHoverBorderBrush", FencePalette.FreezeBrush("#1FFFFFFF"), FencePalette.FreezeBrush("#14000000")),
        ("TileSelectedBgBrush", FencePalette.FreezeBrush("#482F8CFF"), FencePalette.FreezeBrush("#33007AFF")),
        ("TileSelectedBorderBrush", FencePalette.FreezeBrush("#CC68B8FF"), FencePalette.FreezeBrush("#C8007AFF")),
        ("TilePressedBgBrush", FencePalette.FreezeBrush("#700A84FF"), FencePalette.FreezeBrush("#4D007AFF")),
        ("TilePressedBorderBrush", FencePalette.FreezeBrush("#F093C5FD"), FencePalette.FreezeBrush("#E0007AFF")),
        ("TileLaunchingBgBrush", FencePalette.FreezeBrush("#9664D2FF"), FencePalette.FreezeBrush("#66007AFF")),
        ("TileLaunchingBorderBrush", FencePalette.FreezeBrush("#FFFFFFFF"), FencePalette.FreezeBrush("#FF007AFF")),
        ("TileDropTargetBgBrush", FencePalette.FreezeBrush("#400A84FF"), FencePalette.FreezeBrush("#29007AFF")),
        ("TileDropTargetBorderBrush", FencePalette.FreezeBrush("#64D2FF"), FencePalette.FreezeBrush("#C8007AFF")),
        ("FenceHeaderButtonHoverBorder", FencePalette.FreezeBrush("#22FFFFFF"), FencePalette.FreezeBrush("#1A000000")),
        ("FenceInputPlaceholderBrush", FencePalette.FreezeBrush("#9C9CA6"), FencePalette.FreezeBrush("#853C3C43")),
        ("MemoTextBrush", FencePalette.FreezeBrush("#F5F6F8"), FencePalette.FreezeBrush("#1C1C1E")),
        ("MemoCompletedTextBrush", FencePalette.FreezeBrush("#78F5F6F8"), FencePalette.FreezeBrush("#783C3C43")),
        ("MemoCaretBrush", FencePalette.FreezeBrush("#E8B04A"), FencePalette.FreezeBrush("#B07410")),
        ("MemoCheckBorderBrush", FencePalette.FreezeBrush("#6EFFFFFF"), FencePalette.FreezeBrush("#661C1C1E")),
        ("MemoCheckAccentBrush", FencePalette.FreezeBrush("#E8B04A"), FencePalette.FreezeBrush("#B07410")),
        ("MemoCheckMarkStrokeBrush", FencePalette.FreezeBrush("#161618"), FencePalette.FreezeBrush("#FFFFFF")),
        ("MemoRowHoverBrush", FencePalette.FreezeBrush("#16FFFFFF"), FencePalette.FreezeBrush("#12000000")),
        ("MemoDeleteButtonForeground", FencePalette.FreezeBrush("#98A0AE"), FencePalette.FreezeBrush("#6E6E73")),
        ("FenceSubtleButtonBg", FencePalette.FreezeBrush("#22FFFFFF"), FencePalette.FreezeBrush("#6EFFFFFF")),
        ("FenceSubtleButtonHoverBg", FencePalette.FreezeBrush("#34FFFFFF"), FencePalette.FreezeBrush("#A4FFFFFF")),
        ("FenceSubtleButtonBorder", FencePalette.FreezeBrush("#32FFFFFF"), FencePalette.FreezeBrush("#2E000000")),
        ("FenceSubtleButtonForeground", FencePalette.FreezeBrush("#F5F6F8"), FencePalette.FreezeBrush("#1C1C1E")),
        ("SubGroupCardBgBrush", FencePalette.FreezeBrush("#26FFFFFF"), FencePalette.FreezeBrush("#4CFFFFFF")),
        ("SubGroupCardBorderBrush", FencePalette.FreezeBrush("#48FFFFFF"), FencePalette.FreezeBrush("#34000000")),
        ("SubGroupEmptyIconBrush", FencePalette.FreezeBrush("#BFD8EEFF"), FencePalette.FreezeBrush("#C21C62B5")),
        ("SubGroupCountBadgeBgBrush", FencePalette.FreezeBrush("#D4141820"), FencePalette.FreezeBrush("#E0FFFFFF")),
        ("SubGroupCountBadgeBorderBrush", FencePalette.FreezeBrush("#3CFFFFFF"), FencePalette.FreezeBrush("#2A000000")),
        ("SubGroupCountBadgeFgBrush", FencePalette.FreezeBrush("#F0F4FA"), FencePalette.FreezeBrush("#1C1C1E")),
        ("SectionFrameBgBrush", FencePalette.FreezeBrush("#12FFFFFF"), FencePalette.FreezeBrush("#3CFFFFFF")),
        ("SectionFrameBorderBrush", FencePalette.FreezeBrush("#2EFFFFFF"), FencePalette.FreezeBrush("#22000000")),
        ("SectionHeaderTextBrush", FencePalette.FreezeBrush("#E8EBF0"), FencePalette.FreezeBrush("#1C1C1E")),
        ("SectionHeaderSubtleBrush", FencePalette.FreezeBrush("#8CE8EBF0"), FencePalette.FreezeBrush("#8A3C3C43")),
        ("SectionHeaderHoverBgBrush", FencePalette.FreezeBrush("#14FFFFFF"), FencePalette.FreezeBrush("#10000000"))
    ];

    private static readonly SolidColorBrush PinIdleBrush = FencePalette.FreezeBrush(Color.FromArgb(0xB8, 0xE2, 0xE6, 0xF0));
    private static readonly SolidColorBrush PinActiveBrush = FencePalette.FreezeBrush(Color.FromRgb(0x3B, 0x99, 0xFC));

    private static readonly Geometry CustomFenceBadgeGeo = Frozen.ParseGeometry("M 1,1 H 5 V 5 H 1 Z M 7,1 H 11 V 5 H 7 Z M 1,7 H 5 V 11 H 1 Z M 7,7 H 11 V 11 H 7 Z");
    private static readonly Geometry FolderPortalBadgeGeo = Frozen.ParseGeometry("M 1,2.5 H 4.6 L 6,4 H 11 V 10 H 1 Z");
    private static readonly Geometry AgendaBadgeGeo = Frozen.ParseGeometry("M 1.5,3 H 11.5 V 11.5 H 1.5 Z M 1.5,5.6 H 11.5 M 4.2,1.4 V 3.8 M 8.8,1.4 V 3.8");
    private static readonly Geometry MemoBadgeGeo = Frozen.ParseGeometry("M 2,9.8 L 8.6,3.2 L 10.6,5.2 L 4,11.8 L 1.4,12.4 Z M 7.2,4.6 L 9.2,6.6");
    private static readonly Geometry MemoChecklistIconGeo = Frozen.ParseGeometry("M 1.5,3.2 L 3.1,4.8 L 5.6,2.1 M 7.4,3.5 H 11.5 M 1.5,8.7 L 3.1,10.3 L 5.6,7.6 M 7.4,9 H 11.5");
    private static readonly Geometry MemoPlainTextIconGeo = Frozen.ParseGeometry("M 1.5,2.5 H 11.5 M 1.5,6 H 11.5 M 1.5,9.5 H 8.2");

    private static T FreezeEase<T>(T ease) where T : Freezable
    {
        ease.Freeze();
        return ease;
    }

    private readonly FenceManager _manager;
    private readonly List<FenceItemTileViewModel> _tiles = [];
    private List<FenceRowViewModel> _tileRows = [];
    // 与列数无关的布局结构（图标段 + 嵌套分区），窗口宽度变化时只需重新切行
    private List<FenceLayoutRow> _layoutStructure = [];
    private string _lastLayoutSignature = string.Empty;
    private long _currentRowColumnsKey = -1;
    private readonly Dictionary<string, FenceItemTileViewModel> _tileById = new(StringComparer.Ordinal);
    // 自动排序模式下各层（键为子组 Id，根目录为空串）的显示顺序；手动模式为 null
    private Dictionary<string, List<string>>? _customSortOrder;
    private FenceRowViewModel? _dropTargetRow;
    private FenceItem? _sectionDragCandidate;
    private Point _sectionDragStartPoint;
    private List<FenceItem> _canvasGroupsSnapshot = [];
    private List<CanvasSubFenceViewModel> _canvasSubFences = [];
    private int _canvasSubFenceZCounter = 1;
    private DesktopCreateMenuWindow? _activeSubFenceCreatePopover;
    private double _lastCanvasSpacerHeight;
    private double _cachedNonSpacerHeight = 16.0;
    private readonly ObservableCollection<MemoChecklistItemViewModel> _memoChecklistRows = [];
    private readonly ObservableCollection<MemoAttachmentViewModel> _memoAttachmentRows = [];
    private FenceItemTileViewModel? _selectedTile;
    private CancellationTokenSource? _iconLoadCts;
    private int _currentRowColumns;
    private int _lastBuiltIconSize;
    private int _lastBuiltIconRequestPx;
    private bool _lastBuiltShowThumbnails;
    private int _refreshItemsVersion;

    // 按 FenceKind 懒加载的单一内容视图（三选一，其余零实例化）
    private FenceItemsView? _itemsView;
    private FenceClockView? _clockView;
    private FenceMemoView? _memoView;
    private FenceAgendaView? _agendaView;

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private IDisposable? _portalWatcher;
    private DispatcherTimer? _clockTimer;
    private bool _clockSystemEventsSubscribed;
    private bool _clockPausedForLock;
    private long _lastClockTimeStamp = long.MinValue;
    private int _lastClockDateStamp = int.MinValue;
    private string? _cachedTintHex;
    private Color _cachedTintColor;
    private string? _cachedHeaderHex;
    private Color _cachedHeaderColor;
    private bool _suppressMemoSync;
    private bool _isMemoInputFocused;
    private string _memoSearchQuery = string.Empty;
    private List<MemoTextMatch> _memoTextMatches = [];
    private int _memoSearchMatchIndex = -1;
    private DispatcherTimer? _memoHighlightTimer;
    private MemoChecklistItemViewModel? _highlightedMemoRow;
    private UIElement? _dragCaptureElement;
    private double _lastTargetClockActionsOpacity = -1;

    private bool _allowZOrderRaise;
    private bool _isPeekTopmost;
    private volatile bool _allowClose;
    private bool _resourcesCleanedUp;
    private bool _isPeeking;
    private bool _isPinnedOpen;
    private int _outsidePollCount;
    private bool _isSuppressedByFullscreen;
    private bool _isContextMenuOpen;
    private bool _isInitialized;
    private bool _isMouseOverFence;
    private bool _isFenceActivated;
    private bool _isDragHovering;
    private List<FenceItem> _unfilteredItems = [];
    private HashSet<string> _missingPaths = new(StringComparer.OrdinalIgnoreCase);
    private int _totalMissingEntriesCount;
    private readonly List<string> _currentGroupPathIds = [];
    private readonly PortalNavigationState _portalNav = new();
    private string _activeSearchQuery = string.Empty;
    private bool _lastPortalDirExists = true;
    private FenceItemTileViewModel? _dropTargetTile;
    private bool _isDraggingOutItem;
    private bool _isApplyingProgrammaticBounds;
    private bool _isDraggingMove;
    private bool _hasPendingDragMove;
    private EventHandler? _dragMoveRenderHandler;
    private TimeSpan _lastDragRenderTime = TimeSpan.MinValue;
    private int _dragWindowWidthPx;
    private int _dragWindowHeightPx;
    private int _lastDragCommittedPxX = int.MinValue;
    private int _lastDragCommittedPxY = int.MinValue;
    private Win32Interop.POINT _lastDragSampledCursorPx;
    private Win32Interop.RECT _dragMonitorPx;
    private bool _isInResizeLoop;
    private bool _hasLastSizingRect;
    private Win32Interop.RECT _lastSizingInputPx;
    private Win32Interop.RECT _lastSizingOutputPx;
    private bool _isMotionBackdropFast;
    private bool _isSnappedToGuide;
    private Win32Interop.POINT _dragStartCursorPx;
    private Win32Interop.RECT _dragStartWindowRectPx;
    private Win32Interop.RECT _dragVirtualScreenPx;
    private List<Rect>? _dragCachedOthersRefDip;
    private double _dragRefScale = 1.0;
    private bool _lastDragSnappedToNeighbor;
    private Rect _lastKnownBounds;
    private Win32Interop.FenceVisualBackdrop? _currentDwmBackdrop;
    private bool? _currentDwmIsLight;
    private uint? _currentDwmAcrylicAbgr;
    private bool? _isLightSurfaceApplied;
    private bool? _isTransparentLabelPillApplied;
    private int _cachedDisplayRefreshHz;
    private Color? _lastTargetBodyColor;
    private Color? _lastTargetHeaderColor;
    private Color? _lastTargetRootBorder;
    private Color? _lastTargetHeaderBorder;
    private double _lastTargetGlassOpacity = -1;
    private double _lastTargetActionsOpacity = -1;
    private int _visibilityAnimVersion;
    private bool _isVisibilityAnimating;
    private EventHandler? _boundsRenderHandler;
    private EventHandler? _rollUpRenderHandler;

    private readonly DispatcherTimer _peekExpandTimer;
    private readonly DispatcherTimer _peekCollapsePollTimer;

    private Point _itemDragStartPoint;
    private FenceItem? _dragCandidateItem;
    private FenceItemTileViewModel? _mouseDownTile;
    private Point _mouseDownPoint;
    private bool _isPrivacyMasked;

    public FenceData Data { get; }
    public IntPtr NativeHandle => _hwnd;
    public bool IsEdgeDocked => Data.Kind != FenceKind.Clock && Data.DockEdge != FenceDockEdge.None;
    private bool IsCurrentlyExpanded => Data.Kind == FenceKind.Clock ||
                                        (IsEdgeDocked ? (_isPeeking || _isPinnedOpen) : (!Data.IsRolledUp || _isPeeking || _isPinnedOpen));

    public FenceWindow(FenceData data, FenceManager manager)
    {
        InitializeComponent();
        Data = data;
        _manager = manager;

        PreviewMouseDown += OnWindowPreviewMouseDown;

        AllowDrop = data.Kind is FenceKind.Custom or FenceKind.FolderPortal;

        if (data.Kind == FenceKind.Clock)
        {
            data.IsRolledUp = false;
            data.RollUpUpward = false;
            data.DockEdge = FenceDockEdge.None;
        }
        else if (!Enum.IsDefined(data.DockEdge))
        {
            data.DockEdge = FenceDockEdge.None;
        }

        EnsureKindContentView();

        _peekExpandTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };
        _peekExpandTimer.Tick += OnPeekExpandTimerTick;

        _peekCollapsePollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _peekCollapsePollTimer.Tick += OnPeekCollapsePollTick;

        Rect initBounds = ComputeDesiredWindowBounds(IsCurrentlyExpanded);
        if (IsEdgeDocked && !IsCurrentlyExpanded)
        {
            MinWidth = EdgeDockHelper.CollapsedStripThicknessDip;
            MinHeight = EdgeDockHelper.CollapsedStripThicknessDip;
        }
        else if (data.IsRolledUp && !IsCurrentlyExpanded)
        {
            MinHeight = CollapsedHeight;
        }
        Left = initBounds.Left;
        Top = initBounds.Top;
        Width = initBounds.Width;
        Height = initBounds.Height;

        SourceInitialized += OnWindowSourceInitialized;
        Loaded += OnWindowLoaded;
        SizeChanged += OnWindowSizeChanged;
        MouseEnter += OnWindowMouseEnter;
        MouseLeave += OnWindowMouseLeave;
        Activated += OnWindowActivated;
        Deactivated += OnWindowDeactivated;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    private void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        if (_hwndSource != null)
        {
            _hwndSource.AddHook(WndProc);
            if (_hwndSource.CompositionTarget != null)
            {
                _hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;
            }
        }

        Win32Interop.ApplyToolWindowStyle(_hwnd);
        Win32Interop.InitializeFenceDwmFrame(_hwnd);
        ApplyVisualStyle();
        SyncDockAndPeekZOrder();
    }

    /// <summary>
    /// 显示器拓扑或刷新率变化时失效缓存，确保高刷外接屏或远程桌面切换后自动匹配帧率。
    /// </summary>
    public void InvalidateDisplayPerformanceCache()
    {
        _cachedDisplayRefreshHz = 0;
    }

    private static int GetCurrentRenderTier() => Motion.EffectiveRenderTier;

    private int GetTargetAnimationFps(Win32Interop.FenceVisualBackdrop? activeBackdrop = null)
    {
        if (_cachedDisplayRefreshHz <= 0)
        {
            _cachedDisplayRefreshHz = Win32Interop.GetDisplayRefreshRateHz(_hwnd);
        }

        var backdrop = activeBackdrop ?? _currentDwmBackdrop ?? Win32Interop.FenceVisualBackdrop.GaussianBlur;
        return RenderPerformancePolicy.GetRecommendedAnimationFrameRate(_cachedDisplayRefreshHz, GetCurrentRenderTier(), backdrop);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        ConfigureKindLayout();
        UpdateHeaderMetadata();
        ApplyCollapseOrDockVisualState(isExpanded: IsCurrentlyExpanded, animate: false);
        RefreshInteractionState();

        if (Data.Kind == FenceKind.Clock)
        {
            StartClockTimer();
        }
        else if (Data.Kind == FenceKind.Memo)
        {
            InitializeMemoView();
        }
        else if (Data.Kind == FenceKind.Agenda)
        {
            InitializeAgendaView();
        }
        else
        {
            RefreshItems();
            SetupPortalWatcher();
        }

        _lastKnownBounds = new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
        _isInitialized = true;
        ApplyVisualStyle(animate: false);
        RefreshPrivacyOverlay(animate: false);
        UpdateFullscreenSuppression();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // 阻止 Alt+F4 误关桌面围栏
            e.Cancel = true;
            return;
        }

        CleanupResources();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _allowClose = true;
        CleanupResources();
    }

    private void CleanupResources()
    {
        if (_resourcesCleanedUp) return;
        _resourcesCleanedUp = true;

        _activeSubFenceCreatePopover?.Dismiss();
        _activeSubFenceCreatePopover = null;
        CancelActiveGeometryAnimations();
        StopDragMoveVSyncLoop();
        CancelRefresh();
        CancelPendingIconLoads();
        UnsubscribeClockSystemEvents();
        _clockTimer?.Stop();
        _memoHighlightTimer?.Stop();
        StopAgendaTimer();
        _peekExpandTimer.Stop();
        _peekCollapsePollTimer.Stop();
        _portalWatcher?.Dispose();
        _hwndSource?.RemoveHook(WndProc);
    }

    public void CloseSilently()
    {
        CancelActiveGeometryAnimations();
        _allowClose = true;
        Close();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Interop.WM_SYSCOMMAND)
        {
            int command = wParam.ToInt32() & 0xFFF0;
            if (command == Win32Interop.SC_MINIMIZE || command == Win32Interop.SC_MAXIMIZE)
            {
                handled = true;
                return IntPtr.Zero;
            }
        }
        else if (msg == Win32Interop.WM_DPICHANGED)
        {
            _cachedDisplayRefreshHz = 0;
            if (_isDraggingMove && _hwnd != IntPtr.Zero && Win32Interop.GetWindowRect(_hwnd, out var dpiWinPx))
            {
                _dragWindowWidthPx = Math.Max(1, dpiWinPx.Right - dpiWinPx.Left);
                _dragWindowHeightPx = Math.Max(1, dpiWinPx.Bottom - dpiWinPx.Top);
                _dragMonitorPx = Win32Interop.GetMonitorPhysicalRect(_hwnd);
            }
        }
        else if (msg == Win32Interop.WM_ENTERSIZEMOVE)
        {
            if (!_isDraggingMove && IsCurrentlyExpanded)
            {
                CancelActiveGeometryAnimations();
                _isInResizeLoop = true;
                _hasLastSizingRect = false;
                ApplyVisualStyle(animate: false);
                if (!IsEdgeDocked)
                {
                    _manager.BeginResizeSession(Data.Id);
                }
            }
        }
        else if (msg == Win32Interop.WM_SIZING && _isInResizeLoop && IsCurrentlyExpanded)
        {
            var edges = MapWmszToResizeEdges(wParam.ToInt32());
            if (edges != SnapGeometryHelper.ResizeEdges.None)
            {
                var pxRect = Win32Interop.ReadRect(lParam);
                if (_hasLastSizingRect &&
                    pxRect.Left == _lastSizingInputPx.Left &&
                    pxRect.Top == _lastSizingInputPx.Top &&
                    pxRect.Right == _lastSizingInputPx.Right &&
                    pxRect.Bottom == _lastSizingInputPx.Bottom)
                {
                    Win32Interop.WriteRect(lParam, in _lastSizingOutputPx);
                    handled = true;
                    return new IntPtr(1);
                }

                var dipRect = DeviceRectToDip(pxRect);
                var resolvedDip = IsEdgeDocked
                    ? dipRect
                    : _manager.ResolveLiveResize(Data.Id, edges, dipRect);
                var resolvedPx = DipRectToDevice(resolvedDip);

                _lastSizingInputPx = pxRect;
                _lastSizingOutputPx = resolvedPx;
                _hasLastSizingRect = true;

                Win32Interop.WriteRect(lParam, in resolvedPx);

                Data.Left = resolvedDip.Left;
                Data.Top = resolvedDip.Top;
                Data.Width = resolvedDip.Width;
                Data.Height = resolvedDip.Height;
                _lastKnownBounds = resolvedDip;

                handled = true;
                return new IntPtr(1);
            }
        }
        else if (msg == Win32Interop.WM_EXITSIZEMOVE)
        {
            if (_isInResizeLoop)
            {
                _isInResizeLoop = false;
                _hasLastSizingRect = false;
                _lastKnownBounds = GetCurrentEffectiveBounds();
                if (IsCurrentlyExpanded)
                {
                    Data.Left = _lastKnownBounds.Left;
                    Data.Top = _lastKnownBounds.Top;
                    Data.Width = Math.Max(FenceLayoutEngine.DefaultMinWidth, _lastKnownBounds.Width);
                    Data.Height = Math.Max(FenceLayoutEngine.DefaultMinHeight, _lastKnownBounds.Height);
                }
                if (!IsEdgeDocked)
                {
                    _manager.EndResizeSession();
                }
                else
                {
                    _manager.SaveLayout();
                }
                ApplyVisualStyle(animate: false);
            }
        }
        else if (msg == Win32Interop.WM_WINDOWPOSCHANGING && !_allowZOrderRaise && !_isPeekTopmost && !IsEdgeDocked)
        {
            uint flags = unchecked((uint)Marshal.ReadInt32(lParam, Win32Interop.WindowPosFlagsOffset));
            // 仅当系统激活/点击试图重排 Z-Order（未携带 SWP_NOZORDER）时重定向至 HWND_BOTTOM；
            // 高刷移动、缩放、卷帘与排布均携带 SWP_NOZORDER，直接按偏移读取 flags，零结构体编组拷贝。
            if ((flags & Win32Interop.SWP_NOZORDER) == 0)
            {
                Marshal.WriteIntPtr(lParam, Win32Interop.WindowPosInsertAfterOffset, Win32Interop.HWND_BOTTOM);
            }
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// 全局 Peek 模式：临时将围栏置顶浮现在所有窗口之上，退出时沉回桌面底层。
    /// </summary>
    public void SetPeekTopmost(bool active)
    {
        if (_hwnd == IntPtr.Zero) return;
        _isPeekTopmost = active;
        SyncDockAndPeekZOrder();
        if (active)
        {
            PlayMicroBounce(1.015, 220);
        }
    }

    private void SyncDockAndPeekZOrder()
    {
        if (_hwnd == IntPtr.Zero) return;
        bool wantTopmost = _isPeekTopmost || (IsEdgeDocked && !_isSuppressedByFullscreen && !_manager.Settings.AreFencesHidden);
        _allowZOrderRaise = true;
        try
        {
            Win32Interop.SetWindowPeekTopmost(_hwnd, wantTopmost);
        }
        finally
        {
            _allowZOrderRaise = false;
        }
    }

    /// <summary>
    /// 前台出现全屏独占游戏或 PPT 放映时自动隐匿边缘抽屉条，切回桌面或普通应用立即恢复。
    /// </summary>
    public void UpdateFullscreenSuppression()
    {
        if (_allowClose || !IsLoaded) return;

        if (!IsEdgeDocked)
        {
            if (_isSuppressedByFullscreen)
            {
                _isSuppressedByFullscreen = false;
                if (!_manager.Settings.AreFencesHidden && Visibility != Visibility.Visible)
                {
                    Visibility = Visibility.Visible;
                }
            }
            return;
        }

        bool busy = _isDraggingMove || _isInResizeLoop || _isContextMenuOpen || _isDraggingOutItem || _isPinnedOpen;
        bool suppressed = !busy && _hwnd != IntPtr.Zero && Win32Interop.IsFullscreenAppCoveringMonitor(_hwnd);
        if (_isSuppressedByFullscreen == suppressed)
            return;

        _isSuppressedByFullscreen = suppressed;
        if (suppressed)
        {
            _peekExpandTimer.Stop();
            _peekCollapsePollTimer.Stop();
            if (_isPeeking)
            {
                _isPeeking = false;
                ApplyCollapseOrDockVisualState(isExpanded: false, animate: false);
                RefreshInteractionState();
            }
            if (!_manager.Settings.AreFencesHidden && !_isVisibilityAnimating)
            {
                Visibility = Visibility.Hidden;
            }
        }
        else if (!_manager.Settings.AreFencesHidden)
        {
            Visibility = Visibility.Visible;
            SyncDockAndPeekZOrder();
        }
    }

    public void SetDockEdgeFromMenu(FenceDockEdge edge, bool resetPinned = false)
    {
        if (Data.Kind == FenceKind.Clock)
            edge = FenceDockEdge.None;

        _peekExpandTimer.Stop();
        _peekCollapsePollTimer.Stop();
        if (resetPinned)
        {
            _isPinnedOpen = false;
        }
        _isPeeking = false;
        _outsidePollCount = 0;

        Data.DockEdge = edge;
        if (edge != FenceDockEdge.None)
        {
            Data.IsRolledUp = false;
            _isPinnedOpen = false;
        }

        UpdateFullscreenSuppression();
        SyncDockAndPeekZOrder();
        ApplyCollapseOrDockVisualState(isExpanded: IsCurrentlyExpanded, animate: _isInitialized);
        RefreshInteractionState();
        _manager.SyncEdgeDockFullscreenTimer();
        _manager.SaveLayout();
    }

    /// <summary>
    /// 从多屏自适应或布局快照恢复围栏位置、尺寸与卷帘/贴边状态。
    /// </summary>
    public void ApplySnapshotBounds(Rect bounds, bool isRolledUp)
    {
        CancelActiveGeometryAnimations();
        _peekExpandTimer.Stop();
        _peekCollapsePollTimer.Stop();
        _isPeeking = false;
        _isPinnedOpen = false;
        _outsidePollCount = 0;

        Data.Left = bounds.Left;
        Data.Top = bounds.Top;
        Data.Width = Math.Max(FenceLayoutEngine.DefaultMinWidth, bounds.Width);
        Data.Height = Math.Max(FenceLayoutEngine.DefaultMinHeight, bounds.Height);
        if (Data.Kind == FenceKind.Clock)
        {
            Data.IsRolledUp = false;
            Data.RollUpUpward = false;
            Data.DockEdge = FenceDockEdge.None;
        }
        else
        {
            Data.IsRolledUp = Data.DockEdge == FenceDockEdge.None && isRolledUp;
        }

        SyncDockAndPeekZOrder();
        ApplyCollapseOrDockVisualState(isExpanded: IsCurrentlyExpanded, animate: false);
        RefreshInteractionState();
        RefreshPrivacyOverlay(animate: false);
    }

    /// <summary>
    /// 快速定位高亮：从跨围栏快搜或待办提醒跳转至该围栏时，自动滑出贴边抽屉或展开卷帘并微弹跳提示。
    /// </summary>
    public void FlashAttention()
    {
        if (IsEdgeDocked)
        {
            _isSuppressedByFullscreen = false;
            if (!_manager.Settings.AreFencesHidden && Visibility != Visibility.Visible)
            {
                Visibility = Visibility.Visible;
            }
            if (!IsCurrentlyExpanded)
            {
                _isPeeking = true;
                _outsidePollCount = 0;
                ApplyCollapseOrDockVisualState(isExpanded: true, animate: true);
                RefreshInteractionState();
                _peekCollapsePollTimer.Start();
            }
            SyncDockAndPeekZOrder();
        }
        else if (Data.Kind != FenceKind.Clock && Data.IsRolledUp)
        {
            Data.IsRolledUp = false;
            _isPeeking = false;
            _isPinnedOpen = false;
            ApplyCollapseOrDockVisualState(isExpanded: true, animate: true);
            RefreshInteractionState();
            _manager.SaveLayout();
        }

        if (!_isPeekTopmost && !IsEdgeDocked)
        {
            RaiseAboveDesktopShell();
        }

        Activate();
        PlayMicroBounce(1.022, 240);
        RefreshPrivacyOverlay(animate: true);
    }

    /// <summary>
    /// 隐私遮罩状态刷新（零像素着色器，纯 GPU Opacity 过渡）。
    /// 投屏/开会开启隐私模式后自动遮蔽图标、文件名与备忘录内容；悬停可临时查看。
    /// </summary>
    public void RefreshPrivacyOverlay(bool animate = true)
    {
        if (PrivacyMaskOverlay == null || ContentHost == null) return;

        bool canMask = Data.Kind != FenceKind.Clock && IsCurrentlyExpanded;
        bool privacyOn = _manager.Settings.PrivacyModeEnabled && canMask;
        bool revealTemporarily =
            (_manager.Settings.PrivacyRevealOnHover && _isMouseOverFence) ||
            _isMemoInputFocused ||
            _isContextMenuOpen ||
            _isDragHovering;

        bool shouldMask = privacyOn && !revealTemporarily;
        // 隐私遮罩未开启且当前本就处于未遮蔽状态时直接快速返回，避免鼠标悬停反复写入 6 个折叠元素的依赖属性
        if (!shouldMask && !_isPrivacyMasked && _isInitialized)
            return;

        bool isLight = _isLightSurfaceApplied == true;

        PrivacyMaskOverlay.Background = isLight ? PrivacyMaskLightBg : PrivacyMaskDarkBg;
        PrivacyIconBadge.Background = isLight ? PrivacyBadgeLightBg : PrivacyBadgeDarkBg;
        PrivacyIconPath.Stroke = isLight ? PrivacyIconLightStroke : PrivacyIconDarkStroke;
        PrivacyTitleText.Foreground = isLight ? TitleLightSurfaceBrush : TitleDarkSurfaceBrush;
        PrivacyHintText.Foreground = isLight ? PrivacyHintLightBrush : PrivacyHintDarkBrush;
        PrivacyHintText.Text = _manager.Settings.PrivacyRevealOnHover
            ? "悬停此处临时查看"
            : "点击托盘或设置关闭隐私模式";

        if (_isPrivacyMasked == shouldMask && _isInitialized)
            return;

        _isPrivacyMasked = shouldMask;
        bool useAnim = animate && _isInitialized;
        int fps = useAnim ? GetTargetAnimationFps() : RenderPerformancePolicy.DefaultFrameRate;

        if (shouldMask)
        {
            PrivacyMaskOverlay.Visibility = Visibility.Visible;
            ContentHost.IsHitTestVisible = false;
            if (useAnim)
            {
                AnimateDouble(PrivacyMaskOverlay, OpacityProperty, 1.0, TimeSpan.FromMilliseconds(160), EaseOutCubic, desiredFrameRate: fps);
                AnimateDouble(ContentHost, OpacityProperty, 0.0, TimeSpan.FromMilliseconds(140), EaseOutCubic, desiredFrameRate: fps);
            }
            else
            {
                PrivacyMaskOverlay.BeginAnimation(OpacityProperty, null);
                ContentHost.BeginAnimation(OpacityProperty, null);
                PrivacyMaskOverlay.Opacity = 1.0;
                ContentHost.Opacity = 0.0;
            }
        }
        else
        {
            ContentHost.IsHitTestVisible = true;
            if (useAnim)
            {
                AnimateDouble(ContentHost, OpacityProperty, 1.0, TimeSpan.FromMilliseconds(160), EaseOutCubic, desiredFrameRate: fps);
                AnimateDouble(
                    PrivacyMaskOverlay,
                    OpacityProperty,
                    0.0,
                    TimeSpan.FromMilliseconds(150),
                    EaseOutCubic,
                    completed: (_, _) =>
                    {
                        if (!_isPrivacyMasked)
                        {
                            PrivacyMaskOverlay.Visibility = Visibility.Collapsed;
                        }
                    },
                    desiredFrameRate: fps);
            }
            else
            {
                PrivacyMaskOverlay.BeginAnimation(OpacityProperty, null);
                ContentHost.BeginAnimation(OpacityProperty, null);
                ContentHost.Opacity = 1.0;
                PrivacyMaskOverlay.Opacity = 0.0;
                PrivacyMaskOverlay.Visibility = Visibility.Collapsed;
            }
        }
    }

    public void RaiseAboveDesktopShell()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible || _isPeekTopmost) return;
        if (IsEdgeDocked)
        {
            SyncDockAndPeekZOrder();
            return;
        }
        _allowZOrderRaise = true;
        try
        {
            Win32Interop.RaiseAboveDesktopShell(_hwnd);
        }
        finally
        {
            _allowZOrderRaise = false;
        }
    }

    public void MoveToPosition(double left, double top)
    {
        _isApplyingProgrammaticBounds = true;
        try
        {
            Left = left;
            Top = top;
            Data.Left = left;
            Data.Top = top;
            _lastKnownBounds = new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
        }
        finally
        {
            _isApplyingProgrammaticBounds = false;
        }
    }

    /// <summary>
    /// 联动缩放或整批自动排布期间临时降级为轻量 BlurBehind，确保多窗口同步位移 120Hz 零掉帧。
    /// </summary>
    public void SetFastBackdropDuringMotion(bool enabled)
    {
        if (_isMotionBackdropFast == enabled) return;
        _isMotionBackdropFast = enabled;
        ApplyVisualStyle(animate: false);
    }

    /// <summary>
    /// 取消正在进行的几何过渡动画，保证用户手动拖动或缩放零冲突。
    /// </summary>
    public void CancelActiveGeometryAnimations()
    {
        bool hadAnimation = false;
        if (_boundsRenderHandler != null)
        {
            CompositionTarget.Rendering -= _boundsRenderHandler;
            _boundsRenderHandler = null;
            hadAnimation = true;
        }

        if (_rollUpRenderHandler != null)
        {
            CompositionTarget.Rendering -= _rollUpRenderHandler;
            _rollUpRenderHandler = null;
            bool collapsedStrip = IsEdgeDocked && !IsCurrentlyExpanded;
            MinWidth = collapsedStrip ? EdgeDockHelper.CollapsedStripThicknessDip : FenceLayoutEngine.DefaultMinWidth;
            MinHeight = collapsedStrip
                ? EdgeDockHelper.CollapsedStripThicknessDip
                : (IsCurrentlyExpanded ? FenceLayoutEngine.DefaultMinHeight : CollapsedHeight);
            hadAnimation = true;
        }

        if (hadAnimation && _isInitialized)
        {
            ApplyVisualStyle(animate: false);
        }
    }

    public Win32Interop.WindowBoundsOp ComputeDeviceBoundsOp(Rect dipBounds)
    {
        var px = DipRectToDevice(dipBounds);
        return new Win32Interop.WindowBoundsOp(
            _hwnd,
            px.Left,
            px.Top,
            Math.Max(1, px.Right - px.Left),
            Math.Max(1, px.Bottom - px.Top));
    }

    public void BeginExternalBoundsUpdate()
    {
        _isApplyingProgrammaticBounds = true;
    }

    public void EndExternalBoundsUpdate(Rect dipBounds, bool persistToData)
    {
        try
        {
            bool isCollapsedRolledUp = Data.IsRolledUp && !IsCurrentlyExpanded;
            double w = Math.Max(FenceLayoutEngine.DefaultMinWidth, dipBounds.Width);
            double h = isCollapsedRolledUp ? CollapsedHeight : Math.Max(CollapsedHeight, dipBounds.Height);
            _lastKnownBounds = new Rect(dipBounds.Left, dipBounds.Top, w, h);

            if (persistToData)
            {
                Data.Left = Math.Round(dipBounds.Left);
                Data.Top = Math.Round(dipBounds.Top);
                Data.Width = Math.Round(w);
                if (!isCollapsedRolledUp)
                {
                    Data.Height = Math.Max(FenceLayoutEngine.DefaultMinHeight, Math.Round(dipBounds.Height));
                }
                else if (dipBounds.Height >= FenceLayoutEngine.DefaultMinHeight)
                {
                    Data.Height = Math.Round(dipBounds.Height);
                }
            }
        }
        finally
        {
            _isApplyingProgrammaticBounds = false;
        }
    }

    public void PlaySnapSettleBounce() => PlayMicroBounce(1.014, 210);

    private void ApplyWindowRectNativeOrWpf(Rect dipRect)
    {
        if (_hwnd != IntPtr.Zero)
        {
            var op = ComputeDeviceBoundsOp(dipRect);
            Win32Interop.ApplyWindowBoundsAtomic(op.Hwnd, op.X, op.Y, op.Width, op.Height);
        }
        else
        {
            Left = dipRect.Left;
            Top = dipRect.Top;
            Width = dipRect.Width;
            Height = dipRect.Height;
        }
    }

    /// <summary>
    /// 由自动排布或联动缩放引擎以编程方式更新围栏位置与尺寸（单次原子 SetWindowPos，零二次布局）。
    /// </summary>
    public void ApplyProgrammaticBounds(Rect bounds)
    {
        CancelActiveGeometryAnimations();
        _isApplyingProgrammaticBounds = true;
        try
        {
            bool isCollapsedRolledUp = Data.IsRolledUp && !IsCurrentlyExpanded;
            double l = Math.Round(bounds.Left);
            double t = Math.Round(bounds.Top);
            double w = Math.Max(FenceLayoutEngine.DefaultMinWidth, Math.Round(bounds.Width));
            double expandedH = Math.Max(FenceLayoutEngine.DefaultMinHeight, Math.Round(bounds.Height));
            double actualH = isCollapsedRolledUp ? CollapsedHeight : expandedH;

            ApplyWindowRectNativeOrWpf(new Rect(l, t, w, actualH));

            Data.Left = l;
            Data.Top = isCollapsedRolledUp && Data.RollUpUpward
                ? Math.Round(EdgeDockHelper.ResolveExpandedTopAfterCollapsedDrag(
                    t, expandedH, isRolledUp: true, rollUpUpward: true, CollapsedHeight))
                : t;
            Data.Width = w;
            if (!isCollapsedRolledUp || bounds.Height >= FenceLayoutEngine.DefaultMinHeight)
            {
                Data.Height = expandedH;
            }

            _lastKnownBounds = new Rect(l, t, w, actualH);
        }
        finally
        {
            _isApplyingProgrammaticBounds = false;
        }
    }

    private void EnsureKindContentView()
    {
        if (Data.Kind == FenceKind.Clock)
        {
            if (_clockView != null) return;
            _clockView = new FenceClockView();
            _clockView.SurfaceMouseLeftButtonDown += OnClockSurfaceMouseLeftButtonDown;
            _clockView.SurfaceMouseMove += OnClockSurfaceMouseMove;
            _clockView.SurfaceMouseLeftButtonUp += OnClockSurfaceMouseLeftButtonUp;
            _clockView.SurfaceLostMouseCapture += OnClockSurfaceLostMouseCapture;
            _clockView.SurfaceMouseRightButtonUp += OnFenceContextMenuTrigger;
            _clockView.MenuButtonClick += OnMenuButtonClick;
            ContentHost.Content = _clockView;
        }
        else if (Data.Kind == FenceKind.Memo)
        {
            if (_memoView != null) return;
            _memoView = new FenceMemoView();
            _memoView.MemoChecklistPanel.ItemsSource = _memoChecklistRows;
            _memoView.MemoAttachmentsList.ItemsSource = _memoAttachmentRows;
            _memoView.PlainTextChanged += OnMemoPlainTextChanged;
            _memoView.MemoPreviewMouseWheel += OnMemoPreviewMouseWheel;
            _memoView.EditorFocusChanged += OnMemoEditorFocusChanged;
            _memoView.ChecklistItemToggled += OnChecklistItemToggled;
            _memoView.ChecklistItemTextChanged += OnChecklistItemTextChanged;
            _memoView.NewTodoInputBox.TextChanged += OnNewTodoInputChanged;
            _memoView.ChecklistItemKeyDown += OnChecklistItemKeyDown;
            _memoView.DeleteChecklistItemClick += OnDeleteChecklistItemClick;
            _memoView.TogglePinChecklistItemClick += OnTogglePinChecklistItemClick;
            _memoView.CyclePriorityClick += OnCyclePriorityClick;
            _memoView.DueDatePillClick += OnDueDatePillClick;
            _memoView.NewTodoInputKeyDown += OnNewTodoInputKeyDown;
            _memoView.ClearCompletedTodosClick += OnClearCompletedTodosClick;
            _memoView.ToggleHideCompletedClick += OnToggleHideCompletedClick;
            _memoView.InsertTimestampClick += OnInsertTimestampClick;
            _memoView.CopyContentClick += OnCopyMemoContentClick;
            _memoView.MemoSearchQueryChanged += OnMemoSearchQueryChanged;
            _memoView.MemoSearchNavigateRequested += NavigateMemoSearchMatch;
            _memoView.MemoSearchClosed += OnMemoSearchClosed;
            _memoView.ChecklistItemReordered += OnChecklistItemReordered;
            _memoView.ChecklistRowContextMenuRequested += OnChecklistRowContextMenuRequested;
            _memoView.MultilineTextPasted += OnMemoMultilinePasted;
            _memoView.ClipboardImagePasteRequested += OnMemoClipboardImagePasteRequested;
            _memoView.PickAttachmentImageRequested += OnMemoPickAttachmentImageRequested;
            _memoView.AttachmentThumbnailClicked += OnMemoAttachmentThumbnailClicked;
            _memoView.DeleteAttachmentClicked += OnMemoDeleteAttachmentClicked;
            ContentHost.Content = _memoView;
        }
        else if (Data.Kind == FenceKind.Agenda)
        {
            if (_agendaView != null) return;
            _agendaView = CreateAgendaView();
            ContentHost.Content = _agendaView;
        }
        else
        {
            if (_itemsView != null) return;
            _itemsView = new FenceItemsView();
            _itemsView.VisibleTilesChanged += LoadVisibleIcons;
            _itemsView.ItemsPanel.ItemsSource = _tileRows;
            _itemsView.ViewportSizeChanged += OnItemsViewportSizeChanged;
            _itemsView.TileMouseEnter += OnItemMouseEnter;
            _itemsView.TileMouseLeftButtonDown += OnItemMouseLeftButtonDown;
            _itemsView.TileMouseLeftButtonUp += OnItemMouseLeftButtonUp;
            _itemsView.TileMouseLeave += OnItemMouseLeave;
            _itemsView.TileMouseMove += OnItemMouseMove;
            _itemsView.TileMouseRightButtonUp += OnItemMouseRightButtonUp;
            _itemsView.SearchQueryChanged += OnSearchQueryChanged;
            _itemsView.SearchInputKeyDown += OnSearchInputKeyDown;
            _itemsView.SearchClosed += OnSearchClosed;
            _itemsView.BreadcrumbBackRequested += NavigateUpOneLevel;
            _itemsView.BreadcrumbLevelSelected += NavigateToBreadcrumbLevel;
            _itemsView.NewSubGroupRequested += () => PromptCreateSubGroup();
            _itemsView.BreadcrumbDragOver += OnBreadcrumbDragOver;
            _itemsView.BreadcrumbDragLeave += OnBreadcrumbDragLeave;
            _itemsView.BreadcrumbDrop += OnBreadcrumbDrop;
            _itemsView.SectionHeaderMouseLeftButtonDown += OnSectionHeaderMouseLeftButtonDown;
            _itemsView.SectionHeaderMouseLeftButtonUp += OnSectionHeaderMouseLeftButtonUp;
            _itemsView.SectionHeaderMouseMove += OnSectionHeaderMouseMove;
            _itemsView.SectionHeaderMouseRightButtonUp += OnSectionHeaderMouseRightButtonUp;
            _itemsView.CanStartMarquee = CanStartItemsMarquee;
            _itemsView.MarqueeStarted += ClearSelection;
            _itemsView.MarqueeCompleted += OnItemsMarqueeCompleted;
            _itemsView.SubFenceActivated += OnSubFenceActivated;
            _itemsView.SubFenceLayoutCommitted += OnSubFenceLayoutCommitted;
            _itemsView.SubFenceRenamed += OnSubFenceRenamed;
            _itemsView.SubFenceCollapseToggled += OnSubFenceCollapseToggled;
            _itemsView.SubFenceContextMenuRequested += OnSubFenceContextMenuRequested;
            _itemsView.ViewportWidthChanged += UpdateCanvasViewportBounds;
            ContentHost.Content = _itemsView;
        }
    }

    private void ConfigureKindLayout()
    {
        EnsureKindContentView();
        bool isClock = Data.Kind == FenceKind.Clock;

        // 全系围栏（含时钟）统一对齐 Win11 DWM 原生 8px 圆角，消除双重描边与时钟露角伪影
        RootBorder.CornerRadius = new CornerRadius(8);
        HoverGlassSheen.CornerRadius = new CornerRadius(7);

        if (isClock)
        {
            HeaderRow.Height = new GridLength(0);
            HeaderBorder.Visibility = Visibility.Collapsed;
            MinHeight = FenceLayoutEngine.DefaultMinHeight;
        }
        else
        {
            HeaderRow.Height = new GridLength(CollapsedHeight);
            bool isExpanded = IsCurrentlyExpanded;
            bool collapsedStrip = IsEdgeDocked && !isExpanded;
            HeaderBorder.Visibility = collapsedStrip ? Visibility.Collapsed : Visibility.Visible;
            HeaderBorder.CornerRadius = isExpanded ? new CornerRadius(7, 7, 0, 0) : new CornerRadius(7);
            HeaderBorder.BorderThickness = isExpanded ? new Thickness(0, 0, 0, 1) : new Thickness(0);
            MinWidth = collapsedStrip ? EdgeDockHelper.CollapsedStripThicknessDip : FenceLayoutEngine.DefaultMinWidth;
            MinHeight = collapsedStrip
                ? EdgeDockHelper.CollapsedStripThicknessDip
                : (isExpanded ? FenceLayoutEngine.DefaultMinHeight : CollapsedHeight);
        }
    }

    private void UpdateHeaderMetadata()
    {
        TitleText.Text = Data.Title;
        TitleText.ToolTip = Data.Title;
        bool isPortal = Data.Kind == FenceKind.FolderPortal;
        bool isMemo = Data.Kind == FenceKind.Memo;

        bool isLight = _isLightSurfaceApplied == true;
        if (isPortal)
        {
            string currentDir = string.IsNullOrWhiteSpace(CurrentPortalDirectory)
                ? (Data.PortalPath ?? string.Empty)
                : CurrentPortalDirectory;
            KindBadgePath.Data = FolderPortalBadgeGeo;
            KindBadgePath.Stroke = isLight ? BadgeAmberLightBrush : BadgeAmberBrush;
            KindBadgeHost.ToolTip = $"文件夹传送门: {currentDir}";
            KindBadgeHost.Visibility = Visibility.Visible;
            HeaderMetaText.Text = currentDir;
            HeaderMetaText.ToolTip = currentDir;
            HeaderMetaText.Visibility = string.IsNullOrWhiteSpace(currentDir) ? Visibility.Collapsed : Visibility.Visible;
        }
        else if (isMemo)
        {
            KindBadgePath.Data = MemoBadgeGeo;
            KindBadgePath.Stroke = isLight ? BadgeAmberLightBrush : BadgeAmberBrush;
            KindBadgeHost.ToolTip = Data.MemoMode == MemoMode.Checklist ? "备忘录（待办清单）" : "备忘录（纯文本便签）";
            KindBadgeHost.Visibility = Visibility.Visible;
            HeaderMetaText.Visibility = Visibility.Collapsed;
        }
        else if (Data.Kind == FenceKind.Agenda)
        {
            KindBadgePath.Data = AgendaBadgeGeo;
            KindBadgePath.Stroke = isLight ? BadgeAmberLightBrush : BadgeAmberBrush;
            KindBadgeHost.ToolTip = "日程围栏（Google 日历）";
            KindBadgeHost.Visibility = Visibility.Visible;
            UpdateAgendaHeaderMeta();
        }
        else
        {
            // 自定义围栏静息只留标题与条目数，不再显示类型角标
            KindBadgePath.Data = CustomFenceBadgeGeo;
            KindBadgeHost.ToolTip = "自定义围栏";
            KindBadgeHost.Visibility = Visibility.Collapsed;
            HeaderMetaText.ToolTip = null;
            UpdateHeaderItemCount(_unfilteredItems.Count);
        }

        SearchToggleButton.Visibility = Data.Kind is FenceKind.Custom or FenceKind.FolderPortal or FenceKind.Memo
            ? Visibility.Visible
            : Visibility.Collapsed;
        SearchToggleButton.ToolTip = isMemo ? "备忘录内搜索 (Ctrl+F)" : "围栏内搜索 (Ctrl+F)";
        OpenPortalFolderButton.Visibility = isPortal ? Visibility.Visible : Visibility.Collapsed;
        MemoModeToggleButton.Visibility = isMemo ? Visibility.Visible : Visibility.Collapsed;
        if (isMemo)
        {
            bool isChecklist = Data.MemoMode == MemoMode.Checklist;
            MemoModeIconPath.Data = isChecklist ? MemoPlainTextIconGeo : MemoChecklistIconGeo;
            MemoModeToggleButton.ToolTip = isChecklist ? "切换为纯文本便签" : "切换为待办清单";
        }
    }


    private void SetupPortalWatcher()
    {
        _portalWatcher?.Dispose();
        _portalWatcher = null;

        string watchPath = CurrentPortalDirectory;
        if (Data.Kind == FenceKind.FolderPortal && !string.IsNullOrWhiteSpace(watchPath))
        {
            bool watchMetadata = FolderPortalService.ShouldWatchMetadataChanges(Data.SortMode);
            _portalWatcher = FolderPortalService.WatchDirectory(watchPath, () =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_allowClose || !IsLoaded) return;
                    RefreshItems();
                });
            }, watchMetadataChanges: watchMetadata);
        }
    }
}
