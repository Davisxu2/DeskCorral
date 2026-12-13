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

    /// <summary>
    /// 单个围栏的 VSync 垂直同步滑行动画（自动匹配 60/120/144/240/360/480Hz 真实显示器刷新率，单次原子 SetWindowPos）。
    /// </summary>
    public void AnimateToProgrammaticBounds(
        Rect targetBounds,
        int delayMs = 0,
        double durationMs = 350.0,
        bool useOvershoot = true,
        bool bounceOnFinish = true)
    {
        CancelActiveGeometryAnimations();

        bool isCollapsedRolledUp = Data.IsRolledUp && !IsCurrentlyExpanded;
        double targetLeft = Math.Round(targetBounds.Left);
        double targetTop = Math.Round(targetBounds.Top);
        double targetW = Math.Max(FenceLayoutEngine.DefaultMinWidth, Math.Round(targetBounds.Width));
        double targetH = isCollapsedRolledUp
            ? CollapsedHeight
            : Math.Max(FenceLayoutEngine.DefaultMinHeight, Math.Round(targetBounds.Height));

        if (!isCollapsedRolledUp)
        {
            Data.Height = targetH;
        }
        else if (targetBounds.Height >= FenceLayoutEngine.DefaultMinHeight)
        {
            Data.Height = Math.Round(targetBounds.Height);
        }

        double startLeft = Left;
        double startTop = Top;
        double startW = ActualWidth > 0 ? ActualWidth : Width;
        double startH = ActualHeight > 0 ? ActualHeight : Height;

        double clampedDuration = Math.Max(16.0, durationMs);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan lastRenderTime = TimeSpan.MinValue;
        bool hasLastOp = false;
        Win32Interop.WindowBoundsOp lastOp = default;

        EventHandler? handler = null;
        handler = (_, args) =>
        {
            if (args is RenderingEventArgs rea)
            {
                if (rea.RenderingTime == lastRenderTime) return;
                lastRenderTime = rea.RenderingTime;
            }

            double elapsed = sw.Elapsed.TotalMilliseconds - delayMs;
            if (elapsed < 0) return;

            double t = Math.Min(1.0, elapsed / clampedDuration);
            double ease = useOvershoot ? EaseOutSoftBack(t) : MotionPhysicsHelper.EaseOutCubic(t);

            double curL = t >= 1.0 ? targetLeft : startLeft + (targetLeft - startLeft) * ease;
            double curT = t >= 1.0 ? targetTop : startTop + (targetTop - startTop) * ease;
            double curW = t >= 1.0 ? targetW : Math.Max(FenceLayoutEngine.DefaultMinWidth, startW + (targetW - startW) * ease);
            double curH = t >= 1.0 ? targetH : Math.Max(CollapsedHeight, startH + (targetH - startH) * ease);

            var stepRect = new Rect(curL, curT, curW, curH);
            if (_hwnd != IntPtr.Zero)
            {
                var op = ComputeDeviceBoundsOp(stepRect);
                if (!hasLastOp ||
                    t >= 1.0 ||
                    op.X != lastOp.X ||
                    op.Y != lastOp.Y ||
                    op.Width != lastOp.Width ||
                    op.Height != lastOp.Height)
                {
                    hasLastOp = true;
                    lastOp = op;
                    _isApplyingProgrammaticBounds = true;
                    try
                    {
                        Win32Interop.ApplyWindowBoundsAtomic(_hwnd, op.X, op.Y, op.Width, op.Height);
                    }
                    finally
                    {
                        _isApplyingProgrammaticBounds = false;
                    }
                }
            }
            else
            {
                _isApplyingProgrammaticBounds = true;
                try
                {
                    ApplyWindowRectNativeOrWpf(stepRect);
                }
                finally
                {
                    _isApplyingProgrammaticBounds = false;
                }
            }

            if (t >= 1.0)
            {
                CompositionTarget.Rendering -= handler;
                if (ReferenceEquals(_boundsRenderHandler, handler))
                    _boundsRenderHandler = null;

                Data.Left = targetLeft;
                Data.Top = isCollapsedRolledUp && Data.RollUpUpward
                    ? Math.Round(EdgeDockHelper.ResolveExpandedTopAfterCollapsedDrag(
                        targetTop, Data.Height, isRolledUp: true, rollUpUpward: true, CollapsedHeight))
                    : targetTop;
                Data.Width = targetW;
                _lastKnownBounds = new Rect(targetLeft, targetTop, targetW, targetH);
                ApplyVisualStyle(animate: false);
                if (bounceOnFinish)
                {
                    PlayMicroBounce(1.014, 210);
                }
            }
        };

        _boundsRenderHandler = handler;
        ApplyVisualStyle(animate: false);
        CompositionTarget.Rendering += handler;
    }

    public static double EaseOutSoftBack(double t)
    {
        const double c1 = 0.62;
        const double c3 = c1 + 1.0;
        double u = t - 1.0;
        return 1.0 + c3 * u * u * u + c1 * u * u;
    }

    private static void AnimateDouble<T>(
        T target,
        DependencyProperty property,
        double to,
        TimeSpan duration,
        IEasingFunction? easing = null,
        EventHandler? completed = null,
        int desiredFrameRate = RenderPerformancePolicy.DefaultFrameRate)
        where T : DependencyObject, IAnimatable
    {
        double from = (double)target.GetValue(property);
        AnimateDouble(target, property, from, to, duration, easing, completed, desiredFrameRate);
    }

    private static void AnimateDouble<T>(
        T target,
        DependencyProperty property,
        double from,
        double to,
        TimeSpan duration,
        IEasingFunction? easing = null,
        EventHandler? completed = null,
        int desiredFrameRate = RenderPerformancePolicy.DefaultFrameRate)
        where T : DependencyObject, IAnimatable
    {
        // 先清理旧时钟并写入目标本地值，再使用 FillBehavior.Stop 播放过渡动画：
        // 动画结束后自动释放时钟，避免 HoldEnd 锁死属性和常驻内存开销。
        target.BeginAnimation(property, null);
        target.SetValue(property, to);

        // 性能模式 / 系统关闭动画：时长压为 0，立即到位（Completed 回调照常触发）
        duration = Motion.Scale(duration);
        var anim = new DoubleAnimation(from, to, duration)
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop
        };
        if (desiredFrameRate > 0)
        {
            Timeline.SetDesiredFrameRate(anim, desiredFrameRate);
        }
        if (completed != null)
        {
            anim.Completed += completed;
        }
        target.BeginAnimation(property, anim);
    }

    private void PlayBadgeTwinkle()
    {
        if (KindBadgeScale == null || KindBadgeRotate == null || Motion.IsReduced) return;
        int fps = GetTargetAnimationFps();

        var pop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.26, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(135)), SpringBouncy));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(310)), EaseOutCubic));
        Timeline.SetDesiredFrameRate(pop, fps);
        KindBadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        KindBadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

        if (Data.Kind is FenceKind.FolderPortal or FenceKind.Memo)
        {
            var wiggle = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(-13, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(95))));
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(195))));
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(310)), EaseOutCubic));
            Timeline.SetDesiredFrameRate(wiggle, fps);
            KindBadgeRotate.BeginAnimation(RotateTransform.AngleProperty, wiggle);
        }
        else
        {
            var spin = new DoubleAnimation(0, 90, TimeSpan.FromMilliseconds(380))
            {
                EasingFunction = SpringMedium,
                FillBehavior = FillBehavior.Stop
            };
            Timeline.SetDesiredFrameRate(spin, fps);
            KindBadgeRotate.BeginAnimation(RotateTransform.AngleProperty, spin);
        }
    }

    private void PlayMicroBounce(double peakScale = 1.014, int durationMs = 210)
    {
        if (RootScale == null || Motion.IsReduced) return;
        int fps = GetTargetAnimationFps();

        var pulse = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(peakScale, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs * 0.42)), EaseOutCubic));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs)), SpringSoft));
        Timeline.SetDesiredFrameRate(pulse, fps);
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    private double GetWindowTargetOpacity() => 1.0;

    /// <summary>
    /// 围栏启动 / 新建时的弹性浮现入场动效。
    /// </summary>
    public async void PlayEntranceAnimation(int delayMs = 0)
    {
        if (_manager.Settings.AreFencesHidden || _allowClose) return;

        int version = ++_visibilityAnimVersion;
        _isVisibilityAnimating = true;
        double targetOpacity = GetWindowTargetOpacity();

        try
        {
            BeginAnimation(OpacityProperty, null);
            RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            RootTranslate.BeginAnimation(TranslateTransform.YProperty, null);

            Opacity = 0;
            RootScale.ScaleX = 0.93;
            RootScale.ScaleY = 0.93;
            RootTranslate.Y = 14;

            if (delayMs > 0)
            {
                await Task.Delay(delayMs);
            }

            if (_allowClose || !IsLoaded || version != _visibilityAnimVersion || _manager.Settings.AreFencesHidden)
            {
                if (version == _visibilityAnimVersion)
                {
                    _isVisibilityAnimating = false;
                }
                return;
            }

            int fps = GetTargetAnimationFps();
            AnimateDouble(this, OpacityProperty, 0, targetOpacity, TimeSpan.FromMilliseconds(240), EaseOutCubic, (_, _) =>
            {
                if (version == _visibilityAnimVersion)
                {
                    _isVisibilityAnimating = false;
                }
            }, desiredFrameRate: fps);
            AnimateDouble(RootScale, ScaleTransform.ScaleXProperty, 0.93, 1.0, TimeSpan.FromMilliseconds(340), SpringSoft, desiredFrameRate: fps);
            AnimateDouble(RootScale, ScaleTransform.ScaleYProperty, 0.93, 1.0, TimeSpan.FromMilliseconds(340), SpringSoft, desiredFrameRate: fps);
            AnimateDouble(RootTranslate, TranslateTransform.YProperty, 14, 0, TimeSpan.FromMilliseconds(310), EaseOutCubic, desiredFrameRate: fps);
        }
        catch (Exception) when (_allowClose || !IsLoaded)
        {
            if (version == _visibilityAnimVersion)
            {
                _isVisibilityAnimating = false;
            }
        }
    }

    public Rect GetCurrentEffectiveBounds()
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : (Data.IsRolledUp ? CollapsedHeight : Height);
        return new Rect(Left, Top, w, h);
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        _isFenceActivated = true;
        _manager.RefreshAllEdgeDockFullscreenSuppression();
        ApplyVisualStyle(animate: true);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _isFenceActivated = false;
        if (!_isContextMenuOpen)
        {
            ClearSelection();
        }
        ApplyVisualStyle(animate: true);
    }

    private bool HasSelectedTile => _selectedTile != null;

    private Color GetCachedTintColor()
    {
        string? hex = Data.TintColor;
        if (_cachedTintHex != null && string.Equals(_cachedTintHex, hex, StringComparison.Ordinal))
            return _cachedTintColor;

        _cachedTintColor = FencePalette.ParseHexColor(hex, Color.FromRgb(22, 26, 34));
        _cachedTintHex = hex ?? string.Empty;
        return _cachedTintColor;
    }

    private Color GetCachedHeaderColor()
    {
        string? hex = Data.HeaderColor;
        if (_cachedHeaderHex != null && string.Equals(_cachedHeaderHex, hex, StringComparison.Ordinal))
            return _cachedHeaderColor;

        _cachedHeaderColor = FencePalette.ParseHexColor(hex, Color.FromRgb(30, 36, 48));
        _cachedHeaderHex = hex ?? string.Empty;
        return _cachedHeaderColor;
    }

    public void ApplyVisualStyle(bool animate = false)
    {
        var mode = _manager.EffectiveBackdropMode;
        bool isRenaming = TitleEditBox != null && TitleEditBox.Visibility == Visibility.Visible;
        bool isSelectedOrFocused = _isFenceActivated || _isMemoInputFocused || HasSelectedTile || _isDragHovering || _isContextMenuOpen || isRenaming;
        bool isHovered = _isMouseOverFence;
        bool isPureBlackClock = Data.Kind == FenceKind.Clock && Data.ClockPureBlackCard;

        var tintColor = GetCachedTintColor();
        var headerColor = GetCachedHeaderColor();
        bool isLightTint = !isPureBlackClock && FencePalette.IsLightColor(tintColor);
        int renderTier = GetCurrentRenderTier();

        // 实时拖动、联动缩放、几何动画或软件渲染（Tier 0）期间自动采用轻量 DWM 高斯模糊；
        // 透明转模糊模式亦使用轻量 GaussianBlur，消除悬停瞬间的同步 DWM Acrylic 初始化卡顿
        bool isInMotion = _isDraggingMove || _isInResizeLoop || _isMotionBackdropFast || _rollUpRenderHandler != null || _boundsRenderHandler != null;
        var targetDwmBackdrop = RenderPerformancePolicy.ResolveVisualBackdrop(
            mode,
            isPureBlackClock,
            isHovered,
            isSelectedOrFocused,
            isInMotion,
            renderTier);

        uint acrylicBaseAbgr = FencePalette.MakeDwmAcrylicBaseAbgr(tintColor, isLightTint);
        bool backdropChanged = _currentDwmBackdrop != targetDwmBackdrop;
        bool lightChanged = _currentDwmIsLight != isLightTint;
        bool acrylicTintChanged = targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Acrylic && _currentDwmAcrylicAbgr != acrylicBaseAbgr;
        if (_hwnd != IntPtr.Zero && (backdropChanged || lightChanged || acrylicTintChanged))
        {
            _currentDwmBackdrop = targetDwmBackdrop;
            _currentDwmIsLight = isLightTint;
            _currentDwmAcrylicAbgr = acrylicBaseAbgr;
            // 围栏不让 DWM 铺渐变色（新版 Win11 会近乎不透明地铺满，导致“背景不透明度”失效），颜色浓度完全由 RootBorder 画刷控制
            Win32Interop.UpdateFenceBackdropAccent(
                _hwnd, targetDwmBackdrop, updateDarkMode: lightChanged, isLightTint, acrylicBaseAbgr, useDwmGradientTint: false);
        }

        // 常驻材质（始终亚克力/轻量磨砂/纯色）在悬停时保持正文与标题栏底色恒定，仅瞬时提亮 1px 边框，
        // 避免鼠标每次划过围栏都触发 4 个整窗 ColorAnimation 与 180ms 连续 DWM 重合成风暴
        bool animateHoverSurface = RenderPerformancePolicy.ShouldAnimateHoverSurfaceColor(mode, isPureBlackClock);

        // 结合材质与实际有效 Alpha 判断深/浅前景，确保透明静默态与极低不透明度纯色浅底在深壁纸下依然清晰可读
        var (computedBodyAlpha, computedHeaderAlpha) = FencePalette.ComputeSurfaceAlphas(
            targetDwmBackdrop, Data.BackgroundOpacity, isLightTint, isHovered: animateHoverSurface && isHovered);
        if (targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Solid &&
            _manager.IsPerformanceModeActive &&
            _manager.Settings.BackdropMode != FenceBackdropMode.SolidTranslucent)
        {
            // 性能模式代替用户的磨砂材质：用近乎不透明的主题底色呈现（合成最省），
            // 避免低透明度浅色主题叠在 DWM 深色底上变成发灰的脏色
            computedBodyAlpha = Math.Max(computedBodyAlpha, (byte)0xEB);
            computedHeaderAlpha = Math.Max(computedHeaderAlpha, (byte)0xF2);
        }
        bool isLightSurface = !isPureBlackClock &&
                              targetDwmBackdrop != Win32Interop.FenceVisualBackdrop.Transparent &&
                              FencePalette.ShouldUseDarkForeground(tintColor, computedBodyAlpha);
        ApplySurfaceContrastTheme(isLightSurface);

        Color targetBodyColor;
        Color targetHeaderColor;
        Color targetRootBorder;
        Color targetHeaderBorder;
        double targetActionsOpacity;
        double targetGlassSheenOpacity;

        if (isPureBlackClock)
        {
            targetBodyColor = Color.FromArgb(246, 6, 7, 10);
            targetHeaderColor = Color.FromArgb(246, 6, 7, 10);
            targetRootBorder = _isSnappedToGuide
                ? Color.FromArgb(0xCC, 0x0A, 0x84, 0xFF)
                : (isHovered ? Color.FromArgb(0x52, 255, 255, 255) : Color.FromArgb(0x22, 255, 255, 255));
            targetHeaderBorder = Color.FromArgb(0, 255, 255, 255);
            targetActionsOpacity = 0.0;
            targetGlassSheenOpacity = isHovered ? 0.55 : 0.0;
        }
        else if (targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Transparent)
        {
            // 「仅选中高斯模糊」在鼠标悬停但未选中时保持无模糊，仅浮现极轻透明描边与按钮提示可点击
            bool isSelectOnlyHoverHint = mode == FenceBackdropMode.TransparentToBlurOnSelect && isHovered && !isSelectedOrFocused;
            if (isSelectOnlyHoverHint)
            {
                targetBodyColor = Color.FromArgb(0x26, tintColor.R, tintColor.G, tintColor.B);
                targetHeaderColor = Color.FromArgb(0x36, headerColor.R, headerColor.G, headerColor.B);
                targetRootBorder = Color.FromArgb(0x48, 255, 255, 255);
                targetHeaderBorder = Color.FromArgb(0x1E, 255, 255, 255);
                targetActionsOpacity = 0.85;
                targetGlassSheenOpacity = 0.35;
            }
            else
            {
                // Alpha=1 保持肉眼完全透明，同时确保 WPF 空白区域依然能接收鼠标悬停与点击事件
                targetBodyColor = Color.FromArgb(1, 0, 0, 0);
                targetHeaderColor = Color.FromArgb(1, 0, 0, 0);
                targetRootBorder = Color.FromArgb(0, 255, 255, 255);
                targetHeaderBorder = Color.FromArgb(0, 255, 255, 255);
                targetActionsOpacity = 0.0;
                targetGlassSheenOpacity = 0.0;
            }
        }
        else if (targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Solid)
        {
            // 纯色半透明仅通过背景画刷 Alpha 控制通透度，保持窗口整体 Opacity=1.0 使文字与图标 100% 锐利
            targetBodyColor = Color.FromArgb(computedBodyAlpha, tintColor.R, tintColor.G, tintColor.B);
            targetHeaderColor = Color.FromArgb(computedHeaderAlpha, headerColor.R, headerColor.G, headerColor.B);
            targetRootBorder = _isSnappedToGuide
                ? Color.FromArgb(0xCC, 0x0A, 0x84, 0xFF)
                : isLightSurface
                    ? (isHovered ? Color.FromArgb(0x48, 0, 0, 0) : Color.FromArgb(0x26, 0, 0, 0))
                    : (isHovered ? Color.FromArgb(0x58, 255, 255, 255) : Color.FromArgb(0x2C, 255, 255, 255));
            targetHeaderBorder = isLightSurface
                ? Color.FromArgb(0x18, 0, 0, 0)
                : Color.FromArgb(0x1E, 255, 255, 255);
            targetActionsOpacity = (isHovered || isSelectedOrFocused) ? 1.0 : 0.0;
            targetGlassSheenOpacity = 0.0;
        }
        else // Acrylic / GaussianBlur：跨焦点常驻磨砂 + 静态光学晶体高光边，悬停仅瞬时提亮 1px 外框
        {
            targetBodyColor = Color.FromArgb(computedBodyAlpha, tintColor.R, tintColor.G, tintColor.B);
            targetHeaderColor = Color.FromArgb(computedHeaderAlpha, headerColor.R, headerColor.G, headerColor.B);
            bool isDynamicBlurFocus = mode is FenceBackdropMode.TransparentToBlurOnHover or FenceBackdropMode.TransparentToBlurOnSelect && isSelectedOrFocused;
            targetRootBorder = _isSnappedToGuide
                ? Color.FromArgb(0xCC, 0x2F, 0x8C, 0xFF)
                : isDynamicBlurFocus
                    ? (isLightSurface ? Color.FromArgb(0x99, 0x00, 0x7A, 0xFF) : Color.FromArgb(0x8C, 0x2F, 0x8C, 0xFF))
                    : isLightSurface
                        ? (isHovered ? Color.FromArgb(0xD8, 255, 255, 255) : Color.FromArgb(0xA6, 255, 255, 255))
                        : (isHovered ? Color.FromArgb(0x78, 255, 255, 255) : Color.FromArgb(0x46, 255, 255, 255));
            targetHeaderBorder = isLightSurface
                ? Color.FromArgb(animateHoverSurface && isHovered ? (byte)0x24 : (byte)0x16, 0, 0, 0)
                : Color.FromArgb(animateHoverSurface && isHovered ? (byte)0x2E : (byte)0x1C, 255, 255, 255);
            targetActionsOpacity = (isHovered || isSelectedOrFocused) ? 1.0 : 0.0;
            targetGlassSheenOpacity = animateHoverSurface
                ? (isHovered ? 0.94 : (isLightSurface ? 0.72 : 0.60))
                : (isLightSurface ? 0.72 : 0.60);
        }

        // 透明态自动加深文件名标签保护底，磨砂态则回归轻盈透底，兼顾可读性与通透美感
        bool needTransparentPill = targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Transparent;
        if (_isTransparentLabelPillApplied != needTransparentPill)
        {
            _isTransparentLabelPillApplied = needTransparentPill;
            Resources["TileLabelPillBrush"] = needTransparentPill
                ? TileLabelPillTransparentBrush
                : (isLightSurface ? TileLabelPillLightFrostedBrush : TileLabelPillDarkFrostedBrush);
        }

        bool shouldAnimate = animate && _isInitialized && RenderPerformancePolicy.ShouldAnimateHoverTransition(renderTier);
        int targetFps = shouldAnimate ? GetTargetAnimationFps(targetDwmBackdrop) : RenderPerformancePolicy.DefaultFrameRate;
        bool bodyChanged = _lastTargetBodyColor != targetBodyColor;

        if (bodyChanged)
        {
            _lastTargetBodyColor = targetBodyColor;
            TransitionBorderBrush(RootBorder, Border.BackgroundProperty, targetBodyColor, shouldAnimate, targetFps);
        }
        if (_lastTargetRootBorder != targetRootBorder)
        {
            _lastTargetRootBorder = targetRootBorder;
            // 常驻材质仅因悬停改变边框时直接切换预冻结画刷（零动画、零堆分配、单帧完成）；主题/透明度/透明转模糊切换仍保留渐变
            bool animateRootBorder = shouldAnimate && (animateHoverSurface || bodyChanged);
            TransitionBorderBrush(RootBorder, Border.BorderBrushProperty, targetRootBorder, animateRootBorder, targetFps);
        }
        if (_lastTargetHeaderColor != targetHeaderColor)
        {
            _lastTargetHeaderColor = targetHeaderColor;
            TransitionBorderBrush(HeaderBorder, Border.BackgroundProperty, targetHeaderColor, shouldAnimate, targetFps);
        }
        if (_lastTargetHeaderBorder != targetHeaderBorder)
        {
            _lastTargetHeaderBorder = targetHeaderBorder;
            bool animateHeaderBorder = shouldAnimate && (animateHoverSurface || bodyChanged);
            TransitionBorderBrush(HeaderBorder, Border.BorderBrushProperty, targetHeaderBorder, animateHeaderBorder, targetFps);
        }

        if (HoverGlassSheen != null && Math.Abs(_lastTargetGlassOpacity - targetGlassSheenOpacity) > 0.001)
        {
            _lastTargetGlassOpacity = targetGlassSheenOpacity;
            if (shouldAnimate)
            {
                AnimateDouble(HoverGlassSheen, OpacityProperty, targetGlassSheenOpacity, TimeSpan.FromMilliseconds(160), EaseOutCubic, desiredFrameRate: targetFps);
            }
            else
            {
                HoverGlassSheen.BeginAnimation(OpacityProperty, null);
                HoverGlassSheen.Opacity = targetGlassSheenOpacity;
            }
        }

        if (HeaderActionsPanel != null && Math.Abs(_lastTargetActionsOpacity - targetActionsOpacity) > 0.001)
        {
            _lastTargetActionsOpacity = targetActionsOpacity;
            HeaderActionsPanel.IsHitTestVisible = targetActionsOpacity > 0.05;
            if (shouldAnimate)
            {
                AnimateDouble(HeaderActionsPanel, OpacityProperty, targetActionsOpacity, TimeSpan.FromMilliseconds(150), EaseOutCubic, desiredFrameRate: targetFps);
            }
            else
            {
                HeaderActionsPanel.BeginAnimation(OpacityProperty, null);
                HeaderActionsPanel.Opacity = targetActionsOpacity;
            }
        }

        if (_clockView != null && Data.Kind == FenceKind.Clock)
        {
            _clockView.SetTransparentReadabilityShadow(targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Transparent && !isPureBlackClock);

            double targetClockActionsOpacity = (isHovered || _isContextMenuOpen) ? 1.0 : 0.0;
            if (Math.Abs(_lastTargetClockActionsOpacity - targetClockActionsOpacity) > 0.001)
            {
                _lastTargetClockActionsOpacity = targetClockActionsOpacity;
                _clockView.ClockFloatingActions.IsHitTestVisible = targetClockActionsOpacity > 0.05;
                if (shouldAnimate)
                {
                    AnimateDouble(_clockView.ClockFloatingActions, OpacityProperty, targetClockActionsOpacity, TimeSpan.FromMilliseconds(150), EaseOutCubic, desiredFrameRate: targetFps);
                }
                else
                {
                    _clockView.ClockFloatingActions.BeginAnimation(OpacityProperty, null);
                    _clockView.ClockFloatingActions.Opacity = targetClockActionsOpacity;
                }
            }
        }

        if (_memoView != null && Data.Kind == FenceKind.Memo)
        {
            _memoView.SetTransparentReadabilityVeil(targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Transparent);
        }
        _agendaView?.SetTransparentReadabilityVeil(targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Transparent);

        // 所有材质均通过背景画刷 Alpha 控制通透度，保持窗口整体 Opacity=1.0 使文字和图标 100% 锐利
        if ((!_manager.Settings.AreFencesHidden || _isPeekTopmost) && !_isVisibilityAnimating)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = GetWindowTargetOpacity();
        }

        RefreshPrivacyOverlay(animate: shouldAnimate);
    }

    private void ApplySurfaceContrastTheme(bool isLightSurface)
    {
        if (_isLightSurfaceApplied == isLightSurface)
            return;

        _isLightSurfaceApplied = isLightSurface;

        foreach (var (key, dark, light) in SurfaceResourcePairs)
        {
            Resources[key] = isLightSurface ? light : dark;
        }
        if (_isTransparentLabelPillApplied == true)
        {
            Resources["TileLabelPillBrush"] = TileLabelPillTransparentBrush;
        }

        if (TitleText != null)
        {
            TitleText.Foreground = isLightSurface ? TitleLightSurfaceBrush : TitleDarkSurfaceBrush;
        }
        if (TitleShadowText != null)
        {
            TitleShadowText.Opacity = isLightSurface ? 0.0 : 1.0;
        }
        if (TitleEditBox != null)
        {
            TitleEditBox.Background = isLightSurface ? EditBgLightBrush : EditBgDarkBrush;
            TitleEditBox.BorderBrush = isLightSurface ? EditBorderLightBrush : EditBorderDarkBrush;
            TitleEditBox.Foreground = isLightSurface ? TitleLightSurfaceBrush : TitleDarkSurfaceBrush;
        }
        if (HeaderLockIndicator != null)
        {
            HeaderLockIndicator.Stroke = isLightSurface ? LockLightSurfaceBrush : LockDarkSurfaceBrush;
        }
        if (KindBadgePath != null)
        {
            // 角标仅保留给传送门与备忘录，统一暖琥珀色（自定义围栏不显示角标）
            KindBadgePath.Stroke = isLightSurface ? BadgeAmberLightBrush : BadgeAmberBrush;
        }
        if (HeaderMetaText != null)
        {
            HeaderMetaText.Foreground = isLightSurface ? HeaderMetaLightSurfaceBrush : HeaderMetaDarkSurfaceBrush;
        }

        _itemsView?.SetLightSurfaceTheme(isLightSurface);
        RefreshPrivacyOverlay(animate: false);
        _memoView?.SetLightSurfaceTheme(isLightSurface);
        foreach (var row in _memoChecklistRows)
        {
            row.IsLightSurface = isLightSurface;
        }
        _clockView?.SetLightSurfaceTheme(isLightSurface);
        _agendaView?.SetLightSurfaceTheme(isLightSurface);
    }

    private static SolidColorBrush GetCachedFrozenBrush(Color color)
    {
        uint key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        if (FrozenSurfaceBrushCache.TryGetValue(key, out var cached))
            return cached;

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        if (FrozenSurfaceBrushCache.Count < 128)
        {
            FrozenSurfaceBrushCache[key] = brush;
        }
        return brush;
    }

    private static void TransitionBorderBrush(
        Border border,
        DependencyProperty property,
        Color targetColor,
        bool animate,
        int desiredFrameRate = RenderPerformancePolicy.DefaultFrameRate)
    {
        if (!animate || Motion.IsReduced)
        {
            border.SetValue(property, GetCachedFrozenBrush(targetColor));
            return;
        }

        SolidColorBrush brush;
        if (border.GetValue(property) is SolidColorBrush existing && !existing.IsFrozen)
        {
            brush = existing;
        }
        else
        {
            var startColor = border.GetValue(property) is SolidColorBrush frozen
                ? frozen.Color
                : Color.FromArgb(0, targetColor.R, targetColor.G, targetColor.B);
            brush = new SolidColorBrush(startColor);
            border.SetValue(property, brush);
        }

        Color currentColor = brush.Color;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
        brush.Color = targetColor;

        var anim = new ColorAnimation(currentColor, targetColor, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = EaseOutCubic,
            FillBehavior = FillBehavior.Stop
        };
        if (desiredFrameRate > 0)
        {
            Timeline.SetDesiredFrameRate(anim, desiredFrameRate);
        }
        anim.Completed += (_, _) =>
        {
            // 过渡动画结束后自动切换回缓存的冻结画刷，消除静息围栏常驻可变 Freezable 监听开销
            if (ReferenceEquals(border.GetValue(property), brush) && brush.Color == targetColor)
            {
                border.SetValue(property, GetCachedFrozenBrush(targetColor));
            }
        };
        brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
    }

    public void RefreshInteractionState()
    {
        bool locked = Data.IsLocked || _manager.Settings.LockAllFences;
        bool expanded = IsCurrentlyExpanded;
        bool collapsedStrip = IsEdgeDocked && !expanded;
        ResizeMode = (locked || !expanded) ? ResizeMode.NoResize : ResizeMode.CanResize;
        HeaderBorder.Cursor = locked ? Cursors.Arrow : Cursors.SizeAll;

        if (Data.Kind == FenceKind.Clock)
        {
            MinWidth = FenceLayoutEngine.DefaultMinWidth;
            MinHeight = FenceLayoutEngine.DefaultMinHeight;
            HeaderLockIndicator.Visibility = Visibility.Collapsed;
            PinToggleButton.Visibility = Visibility.Collapsed;
            if (_clockView != null)
            {
                _clockView.ClockSurface.Cursor = locked ? Cursors.Arrow : Cursors.SizeAll;
                _clockView.ClockLockIndicator.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        else
        {
            if (_rollUpRenderHandler == null)
            {
                MinWidth = collapsedStrip ? EdgeDockHelper.CollapsedStripThicknessDip : FenceLayoutEngine.DefaultMinWidth;
                MinHeight = collapsedStrip
                    ? EdgeDockHelper.CollapsedStripThicknessDip
                    : (expanded ? FenceLayoutEngine.DefaultMinHeight : CollapsedHeight);
            }
            HeaderLockIndicator.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;

            bool showPin = IsEdgeDocked || (Data.IsRolledUp && expanded);
            PinToggleButton.Visibility = showPin ? Visibility.Visible : Visibility.Collapsed;
            if (showPin)
            {
                PinIconPath.Stroke = _isPinnedOpen ? PinActiveBrush : PinIdleBrush;
                PinIconRotate.Angle = _isPinnedOpen ? 0.0 : 35.0;
                PinToggleButton.ToolTip = _isPinnedOpen ? "取消钉住（移开自动收起）" : "临时钉住保持展开";
            }
        }

        if (_canvasSubFences.Count > 0)
        {
            foreach (var card in _canvasSubFences)
                card.CanEditLayout = !locked;
        }
    }

    public async void SetQuickHidden(bool hidden, bool animate, int staggerDelayMs = 0)
    {
        if (_allowClose) return;
        int version = ++_visibilityAnimVersion;
        double targetOpacity = GetWindowTargetOpacity();

        try
        {
            if (Data.Kind == FenceKind.Clock)
            {
                if (hidden)
                {
                    _clockTimer?.Stop();
                }
                else
                {
                    UpdateClockDisplay(force: true);
                    ScheduleNextClockTick();
                }
            }

            if (!animate)
            {
                _isVisibilityAnimating = false;
                BeginAnimation(OpacityProperty, null);
                Opacity = hidden ? 0 : targetOpacity;
                RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                RootTranslate.BeginAnimation(TranslateTransform.YProperty, null);
                RootScale.ScaleX = 1.0;
                RootScale.ScaleY = 1.0;
                RootTranslate.Y = 0.0;
                Visibility = hidden ? Visibility.Hidden : Visibility.Visible;
                return;
            }

            _isVisibilityAnimating = true;
            if (staggerDelayMs > 0)
            {
                await Task.Delay(staggerDelayMs);
            }

            if (_allowClose || !IsLoaded || version != _visibilityAnimVersion)
            {
                if (version == _visibilityAnimVersion)
                {
                    _isVisibilityAnimating = false;
                }
                return;
            }

            if (hidden)
            {
                if (!_manager.Settings.AreFencesHidden)
                {
                    _isVisibilityAnimating = false;
                    return;
                }

                int fps = GetTargetAnimationFps();
                var dur = TimeSpan.FromMilliseconds(200);
                AnimateDouble(RootScale, ScaleTransform.ScaleXProperty, RootScale.ScaleX, 0.92, dur, EaseInCubic, desiredFrameRate: fps);
                AnimateDouble(RootScale, ScaleTransform.ScaleYProperty, RootScale.ScaleY, 0.92, dur, EaseInCubic, desiredFrameRate: fps);
                AnimateDouble(RootTranslate, TranslateTransform.YProperty, RootTranslate.Y, 12, dur, EaseInCubic, desiredFrameRate: fps);
                AnimateDouble(this, OpacityProperty, Opacity, 0, dur, EaseInCubic, (_, _) =>
                {
                    if (version != _visibilityAnimVersion) return;
                    _isVisibilityAnimating = false;
                    if (!_allowClose && _manager.Settings.AreFencesHidden)
                    {
                        Visibility = Visibility.Hidden;
                    }
                }, desiredFrameRate: fps);
            }
            else
            {
                if (_manager.Settings.AreFencesHidden)
                {
                    _isVisibilityAnimating = false;
                    return;
                }

                if (!_isSuppressedByFullscreen)
                {
                    Visibility = Visibility.Visible;
                }
                SyncDockAndPeekZOrder();

                int fps = GetTargetAnimationFps();
                var dur = TimeSpan.FromMilliseconds(300);
                AnimateDouble(this, OpacityProperty, 0, targetOpacity, TimeSpan.FromMilliseconds(220), EaseOutCubic, (_, _) =>
                {
                    if (version == _visibilityAnimVersion)
                    {
                        _isVisibilityAnimating = false;
                    }
                }, desiredFrameRate: fps);
                AnimateDouble(RootScale, ScaleTransform.ScaleXProperty, 0.92, 1.0, dur, SpringSoft, desiredFrameRate: fps);
                AnimateDouble(RootScale, ScaleTransform.ScaleYProperty, 0.92, 1.0, dur, SpringSoft, desiredFrameRate: fps);
                AnimateDouble(RootTranslate, TranslateTransform.YProperty, 16, 0, dur, EaseOutCubic, desiredFrameRate: fps);
            }
        }
        catch (Exception) when (_allowClose || !IsLoaded)
        {
            if (version == _visibilityAnimVersion)
            {
                _isVisibilityAnimating = false;
            }
        }
    }

    /// <summary>
    /// 子组以内嵌分区展示，不再“进入”子组：沿路径展开所有分区并滚动到最内层分区标题。
    /// </summary>
    public void NavigateToGroupPath(IReadOnlyList<string>? groupPathIds)
    {
        if (Data.Kind != FenceKind.Custom) return;

        if (_itemsView?.IsSearchBarVisible == true)
        {
            _itemsView.SetSearchBarVisible(false, focus: false);
            _activeSearchQuery = string.Empty;
        }

        _currentGroupPathIds.Clear();
        var (_, chain) = FenceItemHelper.ResolveGroupPath(Data.Items, groupPathIds);
        bool expandedAny = false;
        foreach (var group in chain)
        {
            if (group.IsCollapsed)
            {
                group.IsCollapsed = false;
                expandedAny = true;
            }
        }

        RefreshItems(recheckMissingTargets: false);
        if (expandedAny) _manager.SaveLayout();
        if (chain.Count > 0) ScrollSectionIntoView(chain[^1].Id);
    }

    private void ScrollSectionIntoView(string groupId)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_itemsView == null) return;
            int idx = _tileRows.FindIndex(r => r.Kind == FenceLayoutRowKind.SectionHeader &&
                                               string.Equals(r.Group?.Id, groupId, StringComparison.Ordinal));
            if (idx >= 0) _itemsView.ScrollRowIntoView(idx);
        }, DispatcherPriority.ContextIdle);
    }

    /// <summary>折叠 / 展开一个内嵌分区（状态写入配置）。</summary>
    private void ToggleSectionCollapsed(FenceItem group)
    {
        if (Data.Kind != FenceKind.Custom || !group.IsGroup) return;
        group.IsCollapsed = !group.IsCollapsed;
        ClearSelection();
        RefreshItems(recheckMissingTargets: false);
        _manager.SaveLayout();
    }

    private (List<FenceItem> CurrentList, List<FenceItem> BreadcrumbChain) ResolveCurrentCustomLevel()
    {
        var (currentList, chain) = FenceItemHelper.ResolveGroupPath(Data.Items, _currentGroupPathIds);
        if (chain.Count != _currentGroupPathIds.Count)
        {
            _currentGroupPathIds.Clear();
            foreach (var g in chain)
            {
                _currentGroupPathIds.Add(g.Id);
            }
        }
        return (currentList, chain);
    }

    private string CurrentPortalDirectory =>
        Data.Kind == FenceKind.FolderPortal
            ? _portalNav.GetCurrentDirectory(Data.PortalPath)
            : (Data.PortalPath ?? string.Empty);

    private void SyncBreadcrumbUi(List<FenceItem> breadcrumbChain, int currentItemCount)
    {
        if (_itemsView == null || Data.Kind != FenceKind.Custom) return;
        var titles = breadcrumbChain.Select(g => g.DisplayName).ToList();
        bool canNest = breadcrumbChain.Count < FenceItemHelper.MaxGroupDepth;
        _itemsView.UpdateBreadcrumbs(Data.Title, titles, currentItemCount, canNest);
    }

    private void SyncPortalBreadcrumbUi(int currentItemCount)
    {
        if (_itemsView == null || Data.Kind != FenceKind.FolderPortal) return;
        var titles = _portalNav.GetTitles();
        _itemsView.UpdateBreadcrumbs(Data.Title, titles, currentItemCount, canCreateNestedGroup: false);
    }

    private void EnterPortalSubfolder(string displayName, string targetDirectoryPath)
    {
        if (Data.Kind != FenceKind.FolderPortal) return;
        _ = CurrentPortalDirectory;
        if (!_portalNav.TryEnter(displayName, targetDirectoryPath))
            return;

        if ((_itemsView?.IsSearchBarVisible == true || !string.IsNullOrWhiteSpace(_activeSearchQuery)) && _itemsView != null)
        {
            _itemsView.SetSearchBarVisible(false, focus: false);
            _activeSearchQuery = string.Empty;
        }

        ClearSelection();
        SetupPortalWatcher();
        UpdateHeaderMetadata();
        RefreshItems(recheckMissingTargets: false);
        PlaySubGroupTransition(entering: true);
    }

    private void EnterSubGroup(FenceItem group)
    {
        if (Data.Kind != FenceKind.Custom || !group.IsGroup) return;
        var located = FenceItemHelper.FindItemLocation(Data.Items, group.Id);
        if (located == null || !located.Value.Item.IsGroup) return;

        var path = located.Value.AncestorChain.Select(a => a.Id).Append(group.Id).ToList();
        NavigateToGroupPath(path);
    }

    private void NavigateUpOneLevel()
    {
        if (Data.Kind == FenceKind.FolderPortal)
        {
            if (!_portalNav.TryNavigateUp()) return;
            if (_itemsView?.IsSearchBarVisible == true)
            {
                _itemsView.SetSearchBarVisible(false, focus: false);
                _activeSearchQuery = string.Empty;
            }
            ClearSelection();
            SetupPortalWatcher();
            UpdateHeaderMetadata();
            RefreshItems(recheckMissingTargets: false);
            PlaySubGroupTransition(entering: false);
            return;
        }

        if (Data.Kind != FenceKind.Custom || _currentGroupPathIds.Count == 0) return;

        if (_itemsView?.IsSearchBarVisible == true)
        {
            _itemsView.SetSearchBarVisible(false, focus: false);
            _activeSearchQuery = string.Empty;
        }

        _currentGroupPathIds.RemoveAt(_currentGroupPathIds.Count - 1);
        ClearSelection();
        RefreshItems(recheckMissingTargets: false);
        PlaySubGroupTransition(entering: false);
    }

    private void NavigateToBreadcrumbLevel(int level)
    {
        if (Data.Kind == FenceKind.FolderPortal)
        {
            if (!_portalNav.TryNavigateToLevel(level)) return;
            if (_itemsView?.IsSearchBarVisible == true)
            {
                _itemsView.SetSearchBarVisible(false, focus: false);
                _activeSearchQuery = string.Empty;
            }
            ClearSelection();
            SetupPortalWatcher();
            UpdateHeaderMetadata();
            RefreshItems(recheckMissingTargets: false);
            PlaySubGroupTransition(entering: false);
            return;
        }

        if (Data.Kind != FenceKind.Custom) return;
        int clamped = Math.Clamp(level, 0, _currentGroupPathIds.Count);
        if (clamped == _currentGroupPathIds.Count) return;

        if (_itemsView?.IsSearchBarVisible == true)
        {
            _itemsView.SetSearchBarVisible(false, focus: false);
            _activeSearchQuery = string.Empty;
        }

        _currentGroupPathIds.RemoveRange(clamped, _currentGroupPathIds.Count - clamped);
        ClearSelection();
        RefreshItems(recheckMissingTargets: false);
        PlaySubGroupTransition(entering: false);
    }

    private void PlaySubGroupTransition(bool entering)
    {
        if (_itemsView?.ItemsViewportHost == null) return;
        int renderTier = GetCurrentRenderTier();
        if (!RenderPerformancePolicy.ShouldAnimateHoverTransition(renderTier)) return;

        var host = _itemsView.ItemsViewportHost;
        int fps = GetTargetAnimationFps();
        var dur = TimeSpan.FromMilliseconds(130);

        host.BeginAnimation(OpacityProperty, null);
        AnimateDouble(host, OpacityProperty, 0.42, 1.0, dur, EaseOutCubic, desiredFrameRate: fps);

        if (host.RenderTransform is not TranslateTransform tt || tt.IsFrozen)
        {
            tt = new TranslateTransform();
            host.RenderTransform = tt;
        }
        double fromX = entering ? 8.0 : -8.0;
        tt.BeginAnimation(TranslateTransform.XProperty, null);
        AnimateDouble(tt, TranslateTransform.XProperty, fromX, 0.0, dur, EaseOutCubic, desiredFrameRate: fps);
    }

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1 &&
            ((Data.Kind == FenceKind.Custom && _currentGroupPathIds.Count > 0) ||
             (Data.Kind == FenceKind.FolderPortal && _portalNav.IsInSubfolder)))
        {
            NavigateUpOneLevel();
            e.Handled = true;
            return;
        }

        // 鼠标中键点击传送门内子文件夹或快捷方式时，直接用系统资源管理器在新窗口打开
        if (e.ChangedButton == MouseButton.Middle &&
            Data.Kind == FenceKind.FolderPortal &&
            _itemsView != null)
        {
            var hit = HitTestTileAtPoint(e.GetPosition(_itemsView));
            if (hit != null && !string.IsNullOrWhiteSpace(hit.Model.TargetPath))
            {
                try
                {
                    Win32Interop.OpenWithShell(hit.Model.TargetPath);
                    e.Handled = true;
                }
                catch
                {
                    // ignore
                }
            }
        }
    }

    public void RefreshItems() => RefreshItems(recheckMissingTargets: true);

    /// <summary>“显示缩略图”开关变化后重建图标（不重新检查失效路径）。</summary>
    public void RefreshIconsIfThumbnailSettingChanged()
    {
        if (_tiles.Count > 0 && _lastBuiltShowThumbnails != _manager.Settings.ShowThumbnails)
            RefreshItems(recheckMissingTargets: false);
    }

    private void RefreshItems(bool recheckMissingTargets)
    {
        if (Data.Kind is FenceKind.Clock or FenceKind.Memo or FenceKind.Agenda || _itemsView == null)
            return;

        int version = ++_refreshItemsVersion;
        if (Data.Kind == FenceKind.FolderPortal)
        {
            string? portalPath = CurrentPortalDirectory;
            var sortMode = Data.SortMode;
            bool descending = Data.SortDescending;
            bool showHidden = Data.PortalShowHiddenFiles;
            _ = RefreshPortalItemsAsync(portalPath, sortMode, descending, showHidden, version);
            return;
        }

        // 子组以内嵌分区显示，自定义围栏始终停留在根层级
        _currentGroupPathIds.Clear();
        var (currentList, breadcrumbChain) = ResolveCurrentCustomLevel();
        SyncBreadcrumbUi(breadcrumbChain, currentList.Count);

        var customSort = Data.SortMode;
        bool customDesc = Data.SortDescending;

        // 仅在需要重检失效路径时采集轻量路径元组；折叠/展开分区时直接复用已有缺失检测缓存，零磁盘 IO 瞬切。
        if (!recheckMissingTargets && customSort == FenceSortMode.Manual)
        {
            _customSortOrder = null;
            _unfilteredItems = new List<FenceItem>(currentList);
            _lastPortalDirExists = true;
            ApplyFilteredItems(version);
            return;
        }

        var snapshot = FenceItemHelper.CloneItems(Data.Items);
        List<(string TargetPath, bool IsDirectory)>? targetProbeList = null;
        if (recheckMissingTargets)
        {
            targetProbeList = [];
            foreach (var entry in FenceItemHelper.EnumerateAllEntries(Data.Items))
            {
                if (!string.IsNullOrWhiteSpace(entry.TargetPath) && !FenceItemHelper.IsWebUrl(entry.TargetPath))
                {
                    targetProbeList.Add((entry.TargetPath, entry.IsDirectory));
                }
            }
        }

        _ = RefreshCustomItemsAsync(snapshot, targetProbeList, customSort, customDesc, version);
    }

    private async Task RefreshPortalItemsAsync(
        string? portalPath,
        FenceSortMode sortMode,
        bool descending,
        bool showHiddenFiles,
        int version)
    {
        try
        {
            var (items, exists) = await Task.Run(() =>
            {
                bool dirExists = !string.IsNullOrWhiteSpace(portalPath) && Directory.Exists(portalPath);
                var scanned = dirExists
                    ? FolderPortalService.ScanDirectory(portalPath!, sortMode, descending, showHiddenFiles)
                    : [];
                return (scanned, dirExists);
            });

            if (_allowClose || !IsLoaded || version != _refreshItemsVersion) return;

            // 若当前浏览的子目录在外部被删除/移动，自动安全回退至最近存在的父级直至根目录
            if (!exists && _portalNav.IsInSubfolder && _portalNav.ReconcileExistingDirectory())
            {
                SetupPortalWatcher();
                UpdateHeaderMetadata();
                RefreshItems(recheckMissingTargets: false);
                return;
            }

            _unfilteredItems = items;
            _missingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _totalMissingEntriesCount = 0;
            _lastPortalDirExists = exists;
            SyncPortalBreadcrumbUi(items.Count);
            ApplyFilteredItems(version);
        }
        catch (OperationCanceledException)
        {
            // 窗口或 Dispatcher 关闭时安全忽略
        }
    }

    private async Task RefreshCustomItemsAsync(
        List<FenceItem> snapshot,
        List<(string TargetPath, bool IsDirectory)>? targetProbeList,
        FenceSortMode sortMode,
        bool descending,
        int version)
    {
        try
        {
            var (order, missing, totalMissing) = await Task.Run(() =>
            {
                // 每一层（根目录与每个子组）各自排序，只记录显示顺序的 Id，回到 UI 线程再映射到实时模型
                Dictionary<string, List<string>>? sorted = null;
                if (sortMode != FenceSortMode.Manual)
                {
                    sorted = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    CollectSortOrder(snapshot, string.Empty, sortMode, descending, sorted);
                }
                if (targetProbeList == null)
                {
                    return (sorted, (HashSet<string>?)null, -1);
                }

                var missingSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int missingCount = 0;
                for (int i = 0; i < targetProbeList.Count; i++)
                {
                    var (path, isDir) = targetProbeList[i];
                    bool exists = isDir ? Directory.Exists(path) : File.Exists(path);
                    if (!exists)
                    {
                        missingCount++;
                        missingSet.Add(path);
                    }
                }
                return (sorted, (HashSet<string>?)missingSet, missingCount);
            });

            if (_allowClose || !IsLoaded || version != _refreshItemsVersion) return;
            // 排序结果只保存 Id 顺序，显示时映射回实时模型实例，避免编辑/移除/重命名作用在深拷贝副本上
            _customSortOrder = Data.SortMode == FenceSortMode.Manual ? null : order;
            _unfilteredItems = GetDisplayChildren(null).ToList();
            if (missing != null)
            {
                _missingPaths = missing;
                _totalMissingEntriesCount = totalMissing;
            }
            _lastPortalDirExists = true;
            ApplyFilteredItems(version);
        }
        catch (OperationCanceledException)
        {
            // 窗口或 Dispatcher 关闭时安全忽略
        }
    }

    private static void CollectSortOrder(
        List<FenceItem> list,
        string key,
        FenceSortMode sortMode,
        bool descending,
        Dictionary<string, List<string>> sink)
    {
        var sorted = FenceItemHelper.SortCustomItems(list, sortMode, descending);
        sink[key] = sorted.Select(i => i.Id).ToList();
        foreach (var item in list)
        {
            if (item is { IsGroup: true, Children: not null })
                CollectSortOrder(item.Children, item.Id, sortMode, descending, sink);
        }
    }

    /// <summary>某一层（null 为根目录）在当前排序方式下的显示顺序，返回实时模型实例。</summary>
    private IReadOnlyList<FenceItem> GetDisplayChildren(FenceItem? group)
    {
        List<FenceItem> live = group == null ? Data.Items : (group.Children ?? []);
        if (_customSortOrder == null || Data.SortMode == FenceSortMode.Manual ||
            !_customSortOrder.TryGetValue(group?.Id ?? string.Empty, out var ids))
        {
            return live;
        }

        var lookup = new Dictionary<string, FenceItem>(live.Count, StringComparer.Ordinal);
        foreach (var item in live)
        {
            if (item != null) lookup.TryAdd(item.Id, item);
        }

        var ordered = new List<FenceItem>(live.Count);
        foreach (string id in ids)
        {
            if (lookup.Remove(id, out var item)) ordered.Add(item);
        }
        // 排序快照之后新加入的条目暂时追加在末尾，下一次后台排序会归位
        foreach (var item in live)
        {
            if (item != null && lookup.ContainsKey(item.Id)) ordered.Add(item);
        }
        return ordered;
    }

    /// <summary>自动排序切换为手动排位前，把每一层当前的显示顺序写回模型，避免顺序“跳回”。</summary>
    private void MaterializeDisplayOrderAsManual()
    {
        if (Data.Kind != FenceKind.Custom || Data.SortMode == FenceSortMode.Manual) return;
        if (_customSortOrder == null)
        {
            _customSortOrder = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            CollectSortOrder(Data.Items, string.Empty, Data.SortMode, Data.SortDescending, _customSortOrder);
        }
        MaterializeLevel(null);
        _customSortOrder = null;

        void MaterializeLevel(FenceItem? group)
        {
            var ordered = GetDisplayChildren(group).ToList();
            var live = group == null ? Data.Items : (group.Children ??= []);
            live.Clear();
            live.AddRange(ordered);
            foreach (var child in ordered)
            {
                if (child.IsGroup) MaterializeLevel(child);
            }
        }
    }

    private void ApplyFilteredItems(int version)
    {
        if (Data.Kind == FenceKind.Custom)
        {
            bool searching = !string.IsNullOrWhiteSpace(_activeSearchQuery);
            var structure = FenceSectionLayout.BuildStructure(
                Data.Items,
                GetDisplayChildren,
                _activeSearchQuery,
                excludeCanvasGroups: !searching);
            List<FenceItem> canvasGroups = searching
                ? []
                : GetDisplayChildren(null).Where(i => i.HasCanvasBounds).ToList();
            ApplyRefreshedLayout(structure, canvasGroups, version, portalDirExists: true);
            return;
        }

        var visibleItems = FenceItemHelper.FilterItems(_unfilteredItems, _activeSearchQuery);
        ApplyRefreshedLayout(FenceSectionLayout.BuildStructure(visibleItems), [], version, _lastPortalDirExists);
    }

    private string BuildLayoutSignature(List<FenceLayoutRow> structure, List<FenceItem> canvasGroups)
    {
        var sb = new System.Text.StringBuilder((structure.Count + canvasGroups.Count) * 28);
        foreach (var row in structure)
        {
            sb.Append((int)row.Kind).Append(':').Append(row.Depth).Append(':').Append(row.Group?.Id);
            if (row.Kind == FenceLayoutRowKind.SectionHeader)
            {
                sb.Append(':').Append(row.Group?.DisplayName).Append(':').Append(row.IsCollapsed).Append(':').Append(row.EntryCount);
            }
            else if (row.Kind == FenceLayoutRowKind.Tiles)
            {
                sb.Append(':').Append(row.Items.Count);
            }
            sb.Append('|');
        }
        foreach (var g in canvasGroups)
        {
            sb.Append("C:").Append(g.Id).Append(':')
              .Append(g.DisplayName).Append(':')
              .Append(g.IsCollapsed).Append(':')
              .Append(g.CanvasLeft).Append(',').Append(g.CanvasTop).Append(',')
              .Append(g.CanvasWidth).Append(',').Append(g.CanvasHeight).Append(':')
              .Append(GetDisplayChildren(g).Count).Append('|');
        }
        return sb.ToString();
    }

    private void ApplyRefreshedLayout(
        List<FenceLayoutRow> structure,
        List<FenceItem> canvasGroups,
        int version,
        bool portalDirExists)
    {
        if (_itemsView == null || version != _refreshItemsVersion) return;

        var entries = new List<FenceItem>();
        foreach (var row in structure)
        {
            if (row.Kind == FenceLayoutRowKind.Tiles) entries.AddRange(row.Items);
        }
        foreach (var g in canvasGroups)
        {
            entries.AddRange(GetDisplayChildren(g));
        }

        string signature = BuildLayoutSignature(structure, canvasGroups);
        bool structureChanged = !string.Equals(signature, _lastLayoutSignature, StringComparison.Ordinal);
        _layoutStructure = structure;
        _canvasGroupsSnapshot = canvasGroups;
        _lastLayoutSignature = signature;
        ApplyRefreshedItems(entries, version, portalDirExists, structureChanged);
    }

    private static string BuildGroupPreviewSignature(FenceItem group, out List<FenceItem> previewEntries, out int childCount)
    {
        childCount = FenceItemHelper.CountDescendantEntries(group);
        previewEntries = FenceItemHelper.GetPreviewEntries(group, maxCount: 4);
        if (previewEntries.Count == 0) return string.Empty;
        return string.Join("|", previewEntries.Select(e => e.TargetPath));
    }

    private void UpdateHeaderItemCount(int count)
    {
        if (Data.Kind != FenceKind.Custom || HeaderMetaText == null) return;
        HeaderMetaText.Text = $"{count} 项";
        HeaderMetaText.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyRefreshedItems(List<FenceItem> sourceItems, int version, bool portalDirExists, bool structureChanged)
    {
        if (_itemsView == null || version != _refreshItemsVersion) return;
        UpdateHeaderItemCount(Data.Kind == FenceKind.Custom
            ? FenceItemHelper.CountEntriesAndGroups(Data.Items).EntryCount
            : _unfilteredItems.Count);

        int iconSize = Math.Clamp(Data.IconSize, 24, 72);
        var dpi = VisualTreeHelper.GetDpi(this);
        double dpiScale = Math.Max(1.0, Math.Max(dpi.DpiScaleX, dpi.DpiScaleY));
        int requestedIconPx = (int)Math.Ceiling(iconSize * dpiScale);
        int previewIconPx = Math.Clamp(requestedIconPx / 2, 24, 48);

        // 若条目序列、子组预览签名、失效标记、图标尺寸与 DPI 档位完全一致，跳过视觉树重建，杜绝抖动
        bool sameJumboTier = (_lastBuiltIconRequestPx > 48) == (requestedIconPx > 48);
        bool allowThumbnails = _manager.Settings.ShowThumbnails;
        if (iconSize == _lastBuiltIconSize && sameJumboTier && allowThumbnails == _lastBuiltShowThumbnails &&
            IsTileListUnchanged(sourceItems))
        {
            foreach (var t in _tiles)
            {
                t.IsMissing = !t.IsGroup && _missingPaths.Contains(t.Model.TargetPath);
            }
            if (structureChanged) SyncCanvasSubFences();
            RebuildTileRows(force: structureChanged);
            UpdateEmptyHintState(portalDirExists);
            return;
        }

        CancelPendingIconLoads();
        _selectedTile = null;
        _dropTargetTile = null;
        _dropTargetRow = null;
        _tiles.Clear();
        _tileById.Clear();
        _lastBuiltIconSize = iconSize;
        _lastBuiltIconRequestPx = requestedIconPx;
        _lastBuiltShowThumbnails = allowThumbnails;

        List<(FenceItemTileViewModel Tile, int PreviewSlot, string Path, bool IsDirectory, int IconPx)>? missingIcons = null;
        List<(FenceItemTileViewModel Tile, string Path, bool IsDirectory, int IconPx)>? typeIconRequests = null;
        foreach (var item in sourceItems)
        {
            if (item.IsGroup)
            {
                string previewSig = BuildGroupPreviewSignature(item, out var previewEntries, out int childCount);
                var tile = new FenceItemTileViewModel
                {
                    Model = item,
                    IconSize = iconSize,
                    ChildCount = childCount,
                    PreviewSignature = previewSig,
                    IsMissing = false
                };

                for (int slot = 0; slot < previewEntries.Count && slot < 4; slot++)
                {
                    var previewEntry = previewEntries[slot];
                    if (ShellIconHelper.TryGetCachedIcon(previewEntry.TargetPath, previewEntry.IsDirectory, previewIconPx, out var cachedPreview))
                    {
                        tile.SetPreviewIcon(slot, cachedPreview);
                    }
                    else
                    {
                        missingIcons ??= [];
                        missingIcons.Add((tile, slot, previewEntry.TargetPath, previewEntry.IsDirectory, previewIconPx));
                    }
                }

                _tiles.Add(tile);
            }
            else
            {
                // 两段式：已有真实图标/缩略图直接用；否则先放扩展名类型图标占位，再由真实车道替换
                bool wantsThumbnail = allowThumbnails && ShellIconHelper.IsThumbnailEligible(item.TargetPath, item.IsDirectory);
                ImageSource? display = null;
                bool hasFinal = wantsThumbnail
                    ? ShellIconHelper.TryGetCachedThumbnail(item.TargetPath, out display)
                    : ShellIconHelper.TryGetCachedIcon(item.TargetPath, item.IsDirectory, requestedIconPx, out display);

                if (!hasFinal &&
                    !ShellIconHelper.TryGetCachedIcon(item.TargetPath, item.IsDirectory, requestedIconPx, out display) &&
                    !IconLanePolicy.RequiresRealIcon(item.TargetPath, item.IsDirectory) &&
                    !ShellIconHelper.TryGetCachedTypeIcon(item.TargetPath, item.IsDirectory, requestedIconPx, out display))
                {
                    display = null;
                }

                var tile = new FenceItemTileViewModel
                {
                    Model = item,
                    Icon = display,
                    IconSize = iconSize,
                    IsMissing = _missingPaths.Contains(item.TargetPath)
                };
                _tiles.Add(tile);

                if (!hasFinal)
                {
                    missingIcons ??= [];
                    missingIcons.Add((tile, -1, item.TargetPath, item.IsDirectory, requestedIconPx));
                    if (display == null && !IconLanePolicy.RequiresRealIcon(item.TargetPath, item.IsDirectory))
                    {
                        typeIconRequests ??= [];
                        typeIconRequests.Add((tile, item.TargetPath, item.IsDirectory, requestedIconPx));
                    }
                }
            }
        }

        foreach (var t in _tiles)
        {
            _tileById.TryAdd(t.Model.Id, t);
        }

        SyncCanvasSubFences();
        RebuildTileRows(force: true);
        UpdateEmptyHintState(portalDirExists);

        if (missingIcons is { Count: > 0 })
        {
            var cts = new CancellationTokenSource();
            _iconLoadCts = cts;
            _ = LoadMissingIconsAsync(missingIcons, typeIconRequests, allowThumbnails, version, cts.Token);
        }
    }

    private void CancelPendingIconLoads()
    {
        var cts = _iconLoadCts;
        _iconLoadCts = null;
        if (cts != null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private async Task LoadMissingIconsAsync(
        List<(FenceItemTileViewModel Tile, int PreviewSlot, string Path, bool IsDirectory, int IconPx)> missingIcons,
        List<(FenceItemTileViewModel Tile, string Path, bool IsDirectory, int IconPx)>? typeIconRequests,
        bool allowThumbnails,
        int version,
        CancellationToken ct)
    {
        const int batchSize = 12;
        var batchTasks = new Task<ImageSource?>[batchSize];
        var batchItems = new (FenceItemTileViewModel Tile, int PreviewSlot)[batchSize];
        var readyToApply = new List<(FenceItemTileViewModel Tile, int PreviewSlot, ImageSource Icon)>(batchSize);

        try
        {
            // 阶段 1：类型车道（仅扩展名、零磁盘/网络访问），整体一次性应用，消除空白图标
            if (typeIconRequests is { Count: > 0 })
            {
                var typeTasks = new Task<ImageSource?>[typeIconRequests.Count];
                for (int i = 0; i < typeIconRequests.Count; i++)
                {
                    var req = typeIconRequests[i];
                    typeTasks[i] = ShellIconHelper.GetTypeIconAsync(req.Path, req.IsDirectory, req.IconPx, ct);
                }
                await Task.WhenAll(typeTasks).ConfigureAwait(false);
                if (ct.IsCancellationRequested || _allowClose || version != Volatile.Read(ref _refreshItemsVersion))
                    return;

                var typeResults = new (FenceItemTileViewModel Tile, ImageSource? Icon)[typeIconRequests.Count];
                for (int i = 0; i < typeTasks.Length; i++)
                    typeResults[i] = (typeIconRequests[i].Tile, typeTasks[i].Result);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_allowClose || version != _refreshItemsVersion) return;
                    foreach (var (tile, icon) in typeResults)
                    {
                        if (icon != null && tile.Icon == null)
                            tile.Icon = icon;
                    }
                }, DispatcherPriority.Background, ct);
            }

            // 阶段 2：真实车道（exe/lnk 等优先，网络路径最后；慢网络根路径由 ShellIconHelper 短期拉黑）
            missingIcons = missingIcons
                .Select(m => (Item: m, Priority: IconLanePolicy.GetRealLanePriority(m.Path, m.IsDirectory, ShellIconHelper.IsNetworkPath(m.Path))))
                .OrderBy(x => x.Priority)
                .Select(x => x.Item)
                .ToList();

            for (int offset = 0; offset < missingIcons.Count; offset += batchSize)
            {
                if (ct.IsCancellationRequested || _allowClose || version != Volatile.Read(ref _refreshItemsVersion))
                    return;

                int count = Math.Min(batchSize, missingIcons.Count - offset);
                // 整批一次性入队到 ShellIconHelper 后台 STA 流水线，消除逐条 await 引起的线程池往返气泡
                for (int i = 0; i < count; i++)
                {
                    var req = missingIcons[offset + i];
                    batchItems[i] = (req.Tile, req.PreviewSlot);
                    batchTasks[i] = ShellIconHelper.GetIconAsync(req.Path, req.IsDirectory, req.IconPx, ct,
                        allowThumbnail: allowThumbnails && req.PreviewSlot < 0);
                }

                Task allBatch = count == batchSize
                    ? Task.WhenAll(batchTasks)
                    : Task.WhenAll(batchTasks.AsSpan(0, count).ToArray());
                await allBatch.ConfigureAwait(false);

                if (ct.IsCancellationRequested || _allowClose || version != Volatile.Read(ref _refreshItemsVersion))
                    return;

                readyToApply.Clear();
                for (int i = 0; i < count; i++)
                {
                    var icon = batchTasks[i].Result;
                    if (icon != null)
                    {
                        readyToApply.Add((batchItems[i].Tile, batchItems[i].PreviewSlot, icon));
                    }
                    batchTasks[i] = null!;
                }

                if (readyToApply.Count > 0)
                {
                    var toApply = readyToApply.ToArray();
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (_allowClose || version != _refreshItemsVersion) return;
                        for (int i = 0; i < toApply.Length; i++)
                        {
                            if (toApply[i].PreviewSlot < 0)
                                toApply[i].Tile.Icon = toApply[i].Icon;
                            else
                                toApply[i].Tile.SetPreviewIcon(toApply[i].PreviewSlot, toApply[i].Icon);
                        }
                    }, DispatcherPriority.Background, ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 刷新被新版本覆盖或窗口关闭时安全取消
        }
        catch (ObjectDisposedException)
        {
            // 窗口关闭后忽略
        }
    }

    private void UpdateEmptyHintState(bool portalDirExists)
    {
        if (_itemsView == null) return;
        if (_layoutStructure.Count == 0 && _canvasSubFences.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(_activeSearchQuery))
            {
                _itemsView.EmptyHintText.Text = $"未找到匹配 “{_activeSearchQuery.Trim()}” 的项目";
            }
            else if (Data.Kind == FenceKind.Custom && _currentGroupPathIds.Count > 0)
            {
                _itemsView.EmptyHintText.Text = "当前子组为空，可拖放文件至此或右键新建子组";
            }
            else
            {
                _itemsView.EmptyHintText.Text = Data.Kind == FenceKind.FolderPortal
                    ? (portalDirExists ? "该文件夹目前为空" : "映射的文件夹不存在或已被移动")
                    : "将文件、快捷方式或文件夹拖放到此处";
            }
            _itemsView.EmptyHintText.Visibility = Visibility.Visible;
        }
        else
        {
            _itemsView.EmptyHintText.Visibility = Visibility.Collapsed;
        }
    }

    private bool IsTileListUnchanged(List<FenceItem> sourceItems)
    {
        if (_tiles.Count != sourceItems.Count) return false;
        for (int i = 0; i < sourceItems.Count; i++)
        {
            var existingTile = _tiles[i];
            var existing = existingTile.Model;
            var incoming = sourceItems[i];
            if (!string.Equals(existing.Id, incoming.Id, StringComparison.Ordinal) ||
                existing.Kind != incoming.Kind ||
                !string.Equals(existing.TargetPath, incoming.TargetPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(existing.DisplayName, incoming.DisplayName, StringComparison.Ordinal) ||
                existing.IsDirectory != incoming.IsDirectory)
            {
                return false;
            }

            if (incoming.IsGroup)
            {
                string nextSig = BuildGroupPreviewSignature(incoming, out _, out int nextCount);
                if (existingTile.ChildCount != nextCount ||
                    !string.Equals(existingTile.PreviewSignature, nextSig, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private void OnItemsViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 1.0) return;
        UpdateCanvasViewportBounds();
        RebuildTileRows(force: false);
    }

    private void UpdateCanvasViewportBounds()
    {
        if (_canvasSubFences.Count == 0) return;
        double usable = GetItemsCanvasUsableWidth();
        foreach (var card in _canvasSubFences)
            card.ViewportWidth = usable;
    }

    private double GetItemsCanvasUsableWidth()
    {
        if (_itemsView != null && _itemsView.CanvasViewportWidth > 20)
            return _itemsView.CanvasViewportWidth;
        double w = ActualWidth > 20 ? ActualWidth : Width;
        return Math.Max(CanvasSubFenceGeometry.MinWidth + CanvasSubFenceGeometry.EdgePadding * 2, w - 18);
    }

    private void SyncCanvasSubFences()
    {
        if (_itemsView == null || Data.Kind != FenceKind.Custom ||
            !string.IsNullOrWhiteSpace(_activeSearchQuery) ||
            _canvasGroupsSnapshot.Count == 0)
        {
            _canvasSubFences = [];
            _itemsView?.SetCanvasSubFences(null);
            return;
        }

        var prevZ = new Dictionary<string, int>(_canvasSubFences.Count, StringComparer.Ordinal);
        foreach (var existing in _canvasSubFences)
            prevZ[existing.Id] = existing.ZIndex;

        bool canEdit = !(Data.IsLocked || _manager.Settings.LockAllFences);
        double usableWidth = GetItemsCanvasUsableWidth();
        int snapGrid = _manager.Settings.EnableSnapToGrid ? Math.Max(0, _manager.Settings.GridSize) : 0;

        var list = new List<CanvasSubFenceViewModel>(_canvasGroupsSnapshot.Count);
        foreach (var group in _canvasGroupsSnapshot)
        {
            var children = GetDisplayChildren(group);
            var cardTiles = new List<FenceItemTileViewModel>(children.Count);
            foreach (var child in children)
            {
                if (_tileById.TryGetValue(child.Id, out var tile))
                    cardTiles.Add(tile);
            }

            int z = prevZ.TryGetValue(group.Id, out int existingZ) ? existingZ : ++_canvasSubFenceZCounter;
            list.Add(new CanvasSubFenceViewModel
            {
                Group = group,
                Tiles = cardTiles,
                EntryCount = FenceItemHelper.CountDescendantEntries(group),
                CanEditLayout = canEdit,
                ZIndex = z,
                ViewportWidth = usableWidth,
                SnapGridSize = snapGrid
            });
        }

        _canvasSubFences = list;
        _itemsView.SetCanvasSubFences(_canvasSubFences);
    }

    private void RebuildTileRows(bool force)
    {
        if (_itemsView == null) return;

        int iconSize = Math.Clamp(Data.IconSize, 24, 72);
        double tileSlotWidth = Math.Max(74.0, iconSize + 36.0) + 6.0;
        double viewportWidth = _itemsView.ItemsPanel.ActualWidth > 20
            ? _itemsView.ItemsPanel.ActualWidth
            : (ActualWidth > 20 ? ActualWidth : Width);
        // 扣除左右 Padding(14) 与可能出现的滚动条宽度(12)；每层嵌套分区再左右各缩进一档
        double baseUsable = viewportWidth - 28.0;
        int ColumnsForDepth(int depth)
        {
            double usable = Math.Max(tileSlotWidth, baseUsable - depth * 2 * FenceRowViewModel.SectionIndent - (depth > 0 ? 2 : 0));
            return Math.Max(1, (int)Math.Floor(usable / tileSlotWidth));
        }

        int cols = ColumnsForDepth(0);
        long colsKey = 0;
        for (int d = FenceItemHelper.MaxGroupDepth; d >= 0; d--)
        {
            colsKey = colsKey * 1000 + Math.Min(999, ColumnsForDepth(d));
        }

        if (!force && colsKey == _currentRowColumnsKey &&
            (_tileRows.Count > 0 || (_layoutStructure.Count == 0 && _canvasSubFences.Count == 0)))
            return;

        _currentRowColumns = cols;
        _currentRowColumnsKey = colsKey;
        _dropTargetRow = null;
        if (_layoutStructure.Count == 0 && _canvasSubFences.Count == 0)
        {
            _lastCanvasSpacerHeight = 0;
            _cachedNonSpacerHeight = 16.0;
            _tileRows = [];
            _itemsView.ItemsPanel.ItemsSource = _tileRows;
            return;
        }

        var layoutRows = _layoutStructure.Count > 0
            ? FenceSectionLayout.Rechunk(_layoutStructure, ColumnsForDepth)
            : [];
        var nextRows = new List<FenceRowViewModel>(layoutRows.Count + 1);
        double estimatedNonSpacerHeight = 16.0;
        double approxTileRowHeight = iconSize + 52.0;
        foreach (var layoutRow in layoutRows)
        {
            List<FenceItemTileViewModel> rowTiles = [];
            if (layoutRow.Kind == FenceLayoutRowKind.Tiles)
            {
                rowTiles = new List<FenceItemTileViewModel>(layoutRow.Items.Count);
                foreach (var item in layoutRow.Items)
                {
                    if (_tileById.TryGetValue(item.Id, out var tile)) rowTiles.Add(tile);
                }
                estimatedNonSpacerHeight += approxTileRowHeight;
            }
            else if (layoutRow.Kind == FenceLayoutRowKind.SectionHeader)
            {
                estimatedNonSpacerHeight += 30.0;
            }
            else if (layoutRow.Kind == FenceLayoutRowKind.SectionEmpty)
            {
                estimatedNonSpacerHeight += 34.0;
            }
            else if (layoutRow.Kind == FenceLayoutRowKind.SectionFooter)
            {
                estimatedNonSpacerHeight += 8.0;
            }
            nextRows.Add(FenceRowViewModel.Create(layoutRow, rowTiles));
        }

        _cachedNonSpacerHeight = estimatedNonSpacerHeight;
        _lastCanvasSpacerHeight = 0;
        if (_canvasSubFences.Count > 0)
        {
            double requiredHeight = CanvasSubFenceGeometry.ComputeRequiredHeight(
                _canvasSubFences.Select(c => new Rect(c.Left, c.Top, c.Width, c.DisplayHeight)));
            double spacer = Math.Max(0, Math.Ceiling(requiredHeight - estimatedNonSpacerHeight));
            if (spacer > 0)
            {
                _lastCanvasSpacerHeight = spacer;
                nextRows.Add(FenceRowViewModel.Create(new FenceLayoutRow
                {
                    Kind = FenceLayoutRowKind.CanvasSpacer,
                    SpacerHeight = spacer
                }, []));
            }
        }

        // 整批替换 ItemsSource，将 N+1 次行变更通知压减为单次布局刷新
        _tileRows = nextRows;
        _itemsView.ItemsPanel.ItemsSource = _tileRows;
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

    #region 桌面时钟与备忘录逻辑

    private void StartClockTimer()
    {
        SubscribeClockSystemEvents();
        UpdateClockDisplay(force: true);

        _clockTimer?.Stop();
        _clockTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _clockTimer.Tick += (_, _) =>
        {
            UpdateClockDisplay(force: false);
            ScheduleNextClockTick();
        };
        ScheduleNextClockTick();
    }

    private void SubscribeClockSystemEvents()
    {
        if (_clockSystemEventsSubscribed) return;
        SystemEvents.TimeChanged += OnSystemTimeChanged;
        SystemEvents.SessionSwitch += OnClockSessionSwitch;
        _clockSystemEventsSubscribed = true;
    }

    private void UnsubscribeClockSystemEvents()
    {
        if (!_clockSystemEventsSubscribed) return;
        SystemEvents.TimeChanged -= OnSystemTimeChanged;
        SystemEvents.SessionSwitch -= OnClockSessionSwitch;
        _clockSystemEventsSubscribed = false;
    }

    private void OnSystemTimeChanged(object? sender, EventArgs e)
    {
        if (_allowClose) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_allowClose || Data.Kind != FenceKind.Clock) return;
            UpdateClockDisplay(force: true);
            ScheduleNextClockTick();
        });
    }

    private void OnClockSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (_allowClose) return;
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                _clockPausedForLock = true;
                _clockTimer?.Stop();
            });
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            _ = Dispatcher.BeginInvoke(() =>
            {
                _clockPausedForLock = false;
                if (!_allowClose && Data.Kind == FenceKind.Clock)
                {
                    UpdateClockDisplay(force: true);
                    ScheduleNextClockTick();
                }
            });
        }
    }

    private TimeSpan ComputeAlignedClockInterval(DateTime now)
    {
        if (Data.ClockShowSeconds)
        {
            int msUntilNextSec = 1000 - now.Millisecond + 15;
            return TimeSpan.FromMilliseconds(Math.Clamp(msUntilNextSec, 50, 1050));
        }

        int msUntilNextMin = (60 - now.Second) * 1000 - now.Millisecond + 50;
        return TimeSpan.FromMilliseconds(Math.Clamp(msUntilNextMin, 100, 60_100));
    }

    private void ScheduleNextClockTick()
    {
        if (_clockTimer == null || _allowClose) return;
        if (_manager.Settings.AreFencesHidden || _clockPausedForLock)
        {
            _clockTimer.Stop();
            return;
        }

        _clockTimer.Interval = ComputeAlignedClockInterval(DateTime.Now);
        if (!_clockTimer.IsEnabled)
        {
            _clockTimer.Start();
        }
    }

    private void UpdateClockTimerInterval()
    {
        ScheduleNextClockTick();
    }

    private void UpdateClockDisplay(bool force = false)
    {
        if (Data.Kind != FenceKind.Clock || _clockView == null) return;

        DateTime now = DateTime.Now;
        int formatFlags = (Data.ClockUse24Hour ? 2 : 0) | (Data.ClockShowSeconds ? 1 : 0);
        int timeUnits = Data.ClockShowSeconds
            ? now.Hour * 3600 + now.Minute * 60 + now.Second
            : now.Hour * 60 + now.Minute;
        long timeStamp = ((long)timeUnits << 2) | (uint)formatFlags;

        if (force || _lastClockTimeStamp != timeStamp)
        {
            _lastClockTimeStamp = timeStamp;
            // 时分大字、秒数弱化为独立小号文字（与重新设计的桌面时钟一致）
            _clockView.ClockTimeText.Text = ChineseLunarCalendarHelper.FormatTime(now, Data.ClockUse24Hour, showSeconds: false);
            _clockView.ClockSecondsText.Text = now.Second.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            _clockView.ClockSecondsText.Visibility = Data.ClockShowSeconds ? Visibility.Visible : Visibility.Collapsed;

            string meridiem = ChineseLunarCalendarHelper.FormatMeridiem(now, Data.ClockUse24Hour);
            _clockView.ClockMeridiemText.Text = meridiem;
            _clockView.ClockMeridiemText.Visibility = string.IsNullOrEmpty(meridiem) ? Visibility.Collapsed : Visibility.Visible;
        }

        int dateStamp = (now.Year * 10000 + now.Month * 100 + now.Day) * 2 + (Data.ClockShowLunarDate ? 1 : 0);
        if (force || _lastClockDateStamp != dateStamp)
        {
            _lastClockDateStamp = dateStamp;
            _clockView.ClockGregorianText.Text = ChineseLunarCalendarHelper.FormatGregorianDate(now);

            if (Data.ClockShowLunarDate)
            {
                string lunar = ChineseLunarCalendarHelper.FormatLunarDate(now);
                _clockView.ClockLunarText.Text = lunar;
                _clockView.ClockLunarText.Visibility = string.IsNullOrEmpty(lunar) ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                _clockView.ClockLunarText.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void InitializeMemoView()
    {
        ApplyMemoFontSize(Data.MemoFontSize, persist: false);
        RefreshMemoModeUi();
        RefreshMemoAttachments();
    }

    /// <summary>供外部 CLI/IPC 增删改待办后同步刷新备忘录视图。</summary>
    public void RefreshMemoFromExternal()
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;
        RefreshMemoModeUi();
        RefreshMemoAttachments();
    }

    /// <summary>
    /// Spotlight 全局快搜联动：定位并聚焦到备忘录的指定待办项或匹配文本片段。
    /// </summary>
    public void FocusMemoTarget(string? memoItemId, string? highlightText)
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;

        if (Data.MemoMode == MemoMode.Checklist)
        {
            if (!string.IsNullOrWhiteSpace(memoItemId))
            {
                var model = Data.MemoChecklist.FirstOrDefault(i => string.Equals(i.Id, memoItemId, StringComparison.Ordinal));
                if (model != null)
                {
                    bool needRebuild = false;
                    if (model.IsCompleted && Data.MemoHideCompleted)
                    {
                        Data.MemoHideCompleted = false;
                        needRebuild = true;
                        _manager.SaveLayout();
                    }
                    if (!string.IsNullOrEmpty(_memoSearchQuery))
                    {
                        _memoSearchQuery = string.Empty;
                        _memoView.SetSearchBarVisible(false);
                        needRebuild = true;
                    }
                    if (needRebuild)
                    {
                        RebuildMemoChecklistViewModels();
                    }

                    var targetVm = _memoChecklistRows.FirstOrDefault(r => string.Equals(r.Model.Id, memoItemId, StringComparison.Ordinal));
                    if (targetVm != null)
                    {
                        HighlightChecklistRowTemporarily(targetVm);
                        _memoView.FocusChecklistRow(targetVm, caretAtEnd: true);
                        return;
                    }
                }
            }

            Dispatcher.BeginInvoke(() => _memoView.NewTodoInputBox.Focus(), DispatcherPriority.Input);
            return;
        }

        // 纯文本模式：聚焦编辑器并自动选中匹配片段
        Dispatcher.BeginInvoke(() =>
        {
            var editor = _memoView.MemoEditorBox;
            editor.Focus();
            Keyboard.Focus(editor);
            string text = editor.Text ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(highlightText))
            {
                int idx = text.IndexOf(highlightText, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    editor.Select(idx, highlightText.Length);
                    ScrollEditorToCharacter(editor, idx);
                    return;
                }
            }
            editor.CaretIndex = text.Length;
        }, DispatcherPriority.Input);
    }

    private void HighlightChecklistRowTemporarily(MemoChecklistItemViewModel row)
    {
        if (_highlightedMemoRow != null)
        {
            _highlightedMemoRow.IsHighlighted = false;
        }
        _highlightedMemoRow = row;
        row.IsHighlighted = true;

        _memoHighlightTimer?.Stop();
        _memoHighlightTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _memoHighlightTimer.Tick += (_, _) =>
        {
            _memoHighlightTimer?.Stop();
            if (_highlightedMemoRow != null)
            {
                _highlightedMemoRow.IsHighlighted = false;
                _highlightedMemoRow = null;
            }
        };
        _memoHighlightTimer.Start();
    }

    private static void ScrollEditorToCharacter(TextBox editor, int charIndex)
    {
        try
        {
            int line = editor.GetLineIndexFromCharacterIndex(Math.Clamp(charIndex, 0, editor.Text.Length));
            if (line >= 0)
            {
                editor.ScrollToLine(line);
            }
        }
        catch
        {
            // ignore layout timing
        }
    }

    private void RefreshMemoModeUi()
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;

        bool isChecklist = Data.MemoMode == MemoMode.Checklist;
        _memoView.MemoPlainTextGrid.Visibility = isChecklist ? Visibility.Collapsed : Visibility.Visible;
        _memoView.MemoChecklistGrid.Visibility = isChecklist ? Visibility.Visible : Visibility.Collapsed;

        _suppressMemoSync = true;
        try
        {
            if (isChecklist)
            {
                RebuildMemoChecklistViewModels();
            }
            else
            {
                _memoView.MemoEditorBox.Text = Data.MemoText ?? string.Empty;
                UpdateMemoPlaceholderVisibility();
                UpdatePlainTextFooterStats();
            }
        }
        finally
        {
            _suppressMemoSync = false;
        }

        if (_memoView.IsSearchBarVisible)
        {
            ApplyMemoSearch(_memoSearchQuery, autoSelectFirst: false);
        }

        UpdateHeaderMetadata();
    }

    private void RebuildMemoChecklistViewModels()
    {
        _memoChecklistRows.Clear();
        double fontSize = Math.Clamp(Data.MemoFontSize, 11.5, 22.0);
        var ordered = MemoHelper.BuildVisibleChecklist(
            Data.MemoChecklist,
            Data.MemoAutoSortCompletedToBottom,
            Data.MemoHideCompleted,
            _memoSearchQuery);

        bool isLight = _isLightSurfaceApplied == true;
        foreach (var item in ordered)
        {
            _memoChecklistRows.Add(new MemoChecklistItemViewModel
            {
                Model = item,
                FontSize = fontSize,
                IsLightSurface = isLight
            });
        }
        UpdateMemoChecklistEmptyAndFooter();
    }

    private void UpdateMemoChecklistEmptyAndFooter()
    {
        if (_memoView == null) return;
        int totalAll = Data.MemoChecklist.Count;
        int visibleCount = _memoChecklistRows.Count;
        int completed = Data.MemoChecklist.Count(i => i.IsCompleted);
        bool hasSearch = !string.IsNullOrWhiteSpace(_memoSearchQuery);

        if (visibleCount == 0)
        {
            _memoView.MemoChecklistEmptyHint.Text = hasSearch
                ? $"未找到包含 \"{_memoSearchQuery.Trim()}\" 的待办"
                : (totalAll > 0 && Data.MemoHideCompleted && completed == totalAll)
                    ? $"全部 {totalAll} 项待办已完成（已隐藏，点击右下角进度显示）"
                    : "暂无待办事项，在下方输入并回车添加";
            _memoView.MemoChecklistEmptyHint.Visibility = Visibility.Visible;
        }
        else
        {
            _memoView.MemoChecklistEmptyHint.Visibility = Visibility.Collapsed;
        }

        _memoView.ChecklistProgressButton.Visibility = totalAll > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (totalAll > 0)
        {
            int hiddenCompleted = Data.MemoHideCompleted && !hasSearch ? completed : 0;
            _memoView.ChecklistProgressText.Text = hiddenCompleted > 0
                ? $"{completed}/{totalAll} · 隐{hiddenCompleted}"
                : $"{completed}/{totalAll}";
            _memoView.ChecklistProgressButton.ToolTip = Data.MemoHideCompleted
                ? $"已完成 {completed}/{totalAll}（已隐藏已完成项，点击重新显示）"
                : $"已完成 {completed}/{totalAll}（点击隐藏已完成项）";
        }
        _memoView.ClearCompletedTodoButton.Visibility = completed > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateMemoPlaceholderVisibility()
    {
        if (_memoView == null) return;
        _memoView.MemoPlaceholderText.Visibility = string.IsNullOrEmpty(_memoView.MemoEditorBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdatePlainTextFooterStats()
    {
        if (_memoView == null) return;
        var stats = MemoHelper.GetPlainTextStats(Data.MemoText);
        _memoView.PlainTextStatsText.Text = stats.TotalChars == 0
            ? "Ctrl+F 搜索 · Ctrl+Shift+T 时间"
            : $"{stats.NonWhitespaceChars} 字 · {stats.LineCount} 行";

        string updated = MemoHelper.FormatUpdatedAt(Data.MemoUpdatedAtUtc);
        _memoView.PlainTextUpdatedText.Text = string.IsNullOrEmpty(updated) ? string.Empty : updated;
    }

    private void TouchMemoUpdated()
    {
        Data.MemoUpdatedAtUtc = DateTime.UtcNow;
        if (Data.MemoMode == MemoMode.PlainText)
        {
            UpdatePlainTextFooterStats();
        }
    }

    private void ApplyMemoFontSize(double size, bool persist)
    {
        double clamped = Math.Clamp(Math.Round(size * 2.0) / 2.0, 11.5, 22.0);
        Data.MemoFontSize = clamped;
        if (_memoView != null)
        {
            _memoView.MemoEditorBox.FontSize = clamped;
            _memoView.MemoPlaceholderText.FontSize = clamped;
        }
        foreach (var vm in _memoChecklistRows)
        {
            vm.FontSize = clamped;
        }
        if (persist)
        {
            _manager.SaveLayout();
        }
    }

    private void ToggleMemoMode()
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;

        if (Data.MemoMode == MemoMode.PlainText)
        {
            Data.MemoText = _memoView.MemoEditorBox.Text ?? string.Empty;
            Data.MemoChecklist = MemoContentConverter.TextToChecklist(Data.MemoText);
            Data.MemoMode = MemoMode.Checklist;
        }
        else
        {
            Data.MemoText = MemoContentConverter.ChecklistToText(Data.MemoChecklist);
            Data.MemoMode = MemoMode.PlainText;
        }

        TouchMemoUpdated();
        RefreshMemoModeUi();
        PlayBadgeTwinkle();
        _manager.SaveLayout();
    }

    private void ToggleMemoSearchBar(bool? forceVisible = null)
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;

        if (!IsCurrentlyExpanded && forceVisible != false)
        {
            ExpandForProgrammaticAction();
        }

        bool next = forceVisible ?? !_memoView.IsSearchBarVisible;
        bool isPlainText = Data.MemoMode == MemoMode.PlainText;
        _memoView.SetSearchBarVisible(next, focus: next, showNavButtons: next && isPlainText);
        if (!next)
        {
            OnMemoSearchClosed();
        }
        else
        {
            ApplyMemoSearch(_memoView.MemoSearchInputBox.Text ?? string.Empty, autoSelectFirst: false);
        }
    }

    private void OnMemoSearchQueryChanged(string query) => ApplyMemoSearch(query, autoSelectFirst: true);

    private void ApplyMemoSearch(string query, bool autoSelectFirst)
    {
        if (_memoView == null || Data.Kind != FenceKind.Memo) return;
        _memoSearchQuery = query ?? string.Empty;

        if (Data.MemoMode == MemoMode.Checklist)
        {
            RebuildMemoChecklistViewModels();
            string meta = string.IsNullOrWhiteSpace(_memoSearchQuery)
                ? string.Empty
                : $"{_memoChecklistRows.Count} 项";
            _memoView.UpdateSearchMeta(meta, showNavButtons: false);
            return;
        }

        _memoTextMatches = MemoHelper.FindAllTextMatches(Data.MemoText, _memoSearchQuery);
        if (_memoTextMatches.Count == 0)
        {
            _memoSearchMatchIndex = -1;
            string meta = string.IsNullOrWhiteSpace(_memoSearchQuery) ? string.Empty : "0/0";
            _memoView.UpdateSearchMeta(meta, showNavButtons: false);
            return;
        }

        if (autoSelectFirst || _memoSearchMatchIndex < 0 || _memoSearchMatchIndex >= _memoTextMatches.Count)
        {
            _memoSearchMatchIndex = 0;
        }

        _memoView.UpdateSearchMeta($"{_memoSearchMatchIndex + 1}/{_memoTextMatches.Count}", showNavButtons: true);
        if (autoSelectFirst)
        {
            SelectPlainTextSearchMatch(_memoSearchMatchIndex, focusEditor: false);
        }
    }

    private void NavigateMemoSearchMatch(int delta)
    {
        if (_memoView == null || Data.Kind != FenceKind.Memo) return;

        if (Data.MemoMode == MemoMode.Checklist)
        {
            if (_memoChecklistRows.Count > 0 && delta > 0)
            {
                _memoView.FocusChecklistRow(_memoChecklistRows[0], caretAtEnd: true);
            }
            return;
        }

        if (_memoTextMatches.Count == 0) return;
        _memoSearchMatchIndex = (_memoSearchMatchIndex + delta + _memoTextMatches.Count) % _memoTextMatches.Count;
        _memoView.UpdateSearchMeta($"{_memoSearchMatchIndex + 1}/{_memoTextMatches.Count}", showNavButtons: true);
        SelectPlainTextSearchMatch(_memoSearchMatchIndex, focusEditor: false);
    }

    private void SelectPlainTextSearchMatch(int matchIndex, bool focusEditor)
    {
        if (_memoView == null || matchIndex < 0 || matchIndex >= _memoTextMatches.Count) return;
        var m = _memoTextMatches[matchIndex];
        var editor = _memoView.MemoEditorBox;
        if (m.StartIndex + m.Length <= editor.Text.Length)
        {
            editor.Select(m.StartIndex, m.Length);
            ScrollEditorToCharacter(editor, m.StartIndex);
            if (focusEditor)
            {
                editor.Focus();
            }
        }
    }

    private void OnMemoSearchClosed()
    {
        _memoSearchQuery = string.Empty;
        _memoTextMatches.Clear();
        _memoSearchMatchIndex = -1;
        if (Data.Kind == FenceKind.Memo && Data.MemoMode == MemoMode.Checklist)
        {
            RebuildMemoChecklistViewModels();
        }
    }

    private void OnMemoModeToggleClick(object sender, RoutedEventArgs e) => ToggleMemoMode();

    private void OnMemoPlainTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressMemoSync || Data.Kind != FenceKind.Memo || _memoView == null) return;
        Data.MemoText = _memoView.MemoEditorBox.Text ?? string.Empty;
        UpdateMemoPlaceholderVisibility();
        TouchMemoUpdated();
        if (_memoView.IsSearchBarVisible && !string.IsNullOrEmpty(_memoSearchQuery))
        {
            ApplyMemoSearch(_memoSearchQuery, autoSelectFirst: false);
        }
        _manager.SaveLayout();
    }

    private void InsertMemoTimestamp()
    {
        if (Data.Kind != FenceKind.Memo || Data.MemoMode != MemoMode.PlainText || _memoView == null)
            return;

        var editor = _memoView.MemoEditorBox;
        string snippet = MemoHelper.FormatTimestampSnippet() + " ";
        int caret = Math.Clamp(editor.CaretIndex, 0, editor.Text.Length);
        string current = editor.Text ?? string.Empty;

        int selStart = editor.SelectionLength > 0 ? editor.SelectionStart : caret;
        int selLen = editor.SelectionLength;
        string updated = current.Remove(selStart, selLen).Insert(selStart, snippet);

        editor.Text = updated;
        editor.CaretIndex = selStart + snippet.Length;
        editor.Focus();
    }

    private void OnInsertTimestampClick(object sender, RoutedEventArgs e) => InsertMemoTimestamp();

    private void OnCopyMemoContentClick(object sender, RoutedEventArgs e) => CopyMemoContent(asMarkdown: false);

    private void CopyMemoContent(bool asMarkdown)
    {
        if (Data.Kind != FenceKind.Memo) return;
        string content = asMarkdown
            ? MemoHelper.FormatAsMarkdown(Data)
            : MemoHelper.FormatAsPlainText(Data);
        if (TrySetClipboardText(content))
        {
            _memoView?.FlashCopySuccess();
        }
    }

    private static bool TrySetClipboardText(string text)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetText(text ?? string.Empty);
                return true;
            }
            catch
            {
                System.Threading.Thread.Sleep(25);
            }
        }
        return false;
    }

    private void ExportMemoToFile(bool asMarkdown)
    {
        if (Data.Kind != FenceKind.Memo) return;
        string ext = asMarkdown ? ".md" : ".txt";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = asMarkdown ? "导出备忘录为 Markdown" : "导出备忘录为纯文本",
            Filter = asMarkdown
                ? "Markdown 文件 (*.md)|*.md|纯文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*"
                : "纯文本文件 (*.txt)|*.txt|Markdown 文件 (*.md)|*.md|所有文件 (*.*)|*.*",
            DefaultExt = ext,
            FileName = MemoHelper.SanitizeExportFileName(Data.Title) + ext,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            string content = asMarkdown
                ? MemoHelper.FormatAsMarkdown(Data)
                : MemoHelper.FormatAsPlainText(Data);
            File.WriteAllText(dialog.FileName, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _memoView?.FlashCopySuccess();
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowAlert($"导出失败：{ex.Message}", "导出备忘录", isError: true);
        }
    }

    private void ClearMemoPlainTextWithConfirm()
    {
        if (Data.Kind != FenceKind.Memo || Data.MemoMode != MemoMode.PlainText || string.IsNullOrEmpty(Data.MemoText))
            return;

        if (!ConfirmDialog.Confirm("确定清空当前便签中的所有文本吗？", "清空便签内容", confirmText: "清空", isDestructive: true))
            return;

        Data.MemoText = string.Empty;
        if (_memoView != null)
        {
            _suppressMemoSync = true;
            try
            {
                _memoView.MemoEditorBox.Clear();
                UpdateMemoPlaceholderVisibility();
            }
            finally
            {
                _suppressMemoSync = false;
            }
        }
        TouchMemoUpdated();
        _manager.SaveLayout();
    }

    private void OnMemoPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Data.Kind != FenceKind.Memo || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;

        double delta = e.Delta > 0 ? 1.0 : -1.0;
        ApplyMemoFontSize(Data.MemoFontSize + delta, persist: true);
        e.Handled = true;
    }

    private void OnMemoEditorFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;
        _isMemoInputFocused = _memoView.IsKeyboardFocusWithin;
        ApplyVisualStyle(animate: true);
    }

    private void OnChecklistItemToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressMemoSync || Data.Kind != FenceKind.Memo) return;
        TouchMemoUpdated();
        if (Data.MemoAutoSortCompletedToBottom || Data.MemoHideCompleted)
        {
            RebuildMemoChecklistViewModels();
        }
        else
        {
            UpdateMemoChecklistEmptyAndFooter();
        }
        _manager.SaveLayout();
    }

    private void OnChecklistItemTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressMemoSync || Data.Kind != FenceKind.Memo) return;
        TouchMemoUpdated();
        _manager.SaveLayout();
    }

    private void OnChecklistItemKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || tb.DataContext is not MemoChecklistItemViewModel vm || _memoView == null)
            return;

        int visibleIndex = _memoChecklistRows.IndexOf(vm);

        if (e.Key == Key.Enter)
        {
            // 空行回车直接切到底部新增框，非空行回车在紧下方插入一条新待办并自动聚焦
            if (string.IsNullOrWhiteSpace(tb.Text))
            {
                _memoView.NewTodoInputBox.Focus();
                e.Handled = true;
                return;
            }

            InsertChecklistItemAfter(vm);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Back && string.IsNullOrEmpty(tb.Text))
        {
            MemoChecklistItemViewModel? nextFocus = null;
            if (visibleIndex > 0)
                nextFocus = _memoChecklistRows[visibleIndex - 1];
            else if (visibleIndex >= 0 && visibleIndex + 1 < _memoChecklistRows.Count)
                nextFocus = _memoChecklistRows[visibleIndex + 1];

            RemoveChecklistItem(vm);
            if (nextFocus != null)
            {
                _memoView.FocusChecklistRow(nextFocus, caretAtEnd: true);
            }
            else
            {
                _memoView.NewTodoInputBox.Focus();
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up && visibleIndex > 0)
        {
            int currentLine = tb.GetLineIndexFromCharacterIndex(tb.CaretIndex);
            if (currentLine <= 0)
            {
                _memoView.FocusChecklistRow(_memoChecklistRows[visibleIndex - 1], caretAtEnd: true);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Down && visibleIndex >= 0)
        {
            int currentLine = tb.GetLineIndexFromCharacterIndex(tb.CaretIndex);
            int lastLine = Math.Max(0, tb.LineCount - 1);
            if (currentLine >= lastLine)
            {
                if (visibleIndex + 1 < _memoChecklistRows.Count)
                {
                    _memoView.FocusChecklistRow(_memoChecklistRows[visibleIndex + 1], caretAtEnd: true);
                }
                else
                {
                    _memoView.NewTodoInputBox.Focus();
                }
                e.Handled = true;
            }
        }
    }

    private void InsertChecklistItemAfter(MemoChecklistItemViewModel anchor)
    {
        if (_memoView == null) return;
        var model = new MemoChecklistItem
        {
            Text = string.Empty,
            IsCompleted = false,
            IsPinned = anchor.IsPinned
        };

        int dataIdx = Data.MemoChecklist.IndexOf(anchor.Model);
        if (dataIdx >= 0 && dataIdx < Data.MemoChecklist.Count)
            Data.MemoChecklist.Insert(dataIdx + 1, model);
        else
            Data.MemoChecklist.Add(model);

        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        _manager.SaveLayout();

        var newVm = _memoChecklistRows.FirstOrDefault(r => ReferenceEquals(r.Model, model));
        if (newVm != null)
        {
            _memoView.FocusChecklistRow(newVm, caretAtEnd: false);
        }
    }

    private void OnMemoMultilinePasted(string pastedText, MemoChecklistItemViewModel? sourceVm)
    {
        if (Data.Kind != FenceKind.Memo || Data.MemoMode != MemoMode.Checklist || _memoView == null)
            return;

        var parsed = MemoHelper.SplitLinesToChecklistItems(pastedText);
        if (parsed.Count == 0) return;

        if (sourceVm != null)
        {
            int dataIdx = Data.MemoChecklist.IndexOf(sourceVm.Model);
            bool replaceEmpty = string.IsNullOrWhiteSpace(sourceVm.Text);
            if (replaceEmpty && dataIdx >= 0)
            {
                sourceVm.Model.Text = parsed[0].Text;
                sourceVm.Model.IsCompleted = parsed[0].IsCompleted;
                for (int i = 1; i < parsed.Count; i++)
                {
                    parsed[i].IsPinned = sourceVm.IsPinned;
                    Data.MemoChecklist.Insert(dataIdx + i, parsed[i]);
                }
            }
            else if (dataIdx >= 0)
            {
                for (int i = 0; i < parsed.Count; i++)
                {
                    parsed[i].IsPinned = sourceVm.IsPinned;
                    Data.MemoChecklist.Insert(dataIdx + 1 + i, parsed[i]);
                }
            }
            else
            {
                Data.MemoChecklist.AddRange(parsed);
            }
        }
        else
        {
            Data.MemoChecklist.AddRange(parsed);
            _memoView.NewTodoInputBox.Clear();
        }

        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        if (sourceVm == null)
        {
            _memoView.ScrollChecklistToEnd();
        }
        _manager.SaveLayout();
    }

    private void OnDeleteChecklistItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MemoChecklistItemViewModel vm })
        {
            RemoveChecklistItem(vm);
        }
    }

    private void OnTogglePinChecklistItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MemoChecklistItemViewModel vm })
        {
            ToggleChecklistItemPin(vm);
        }
    }

    private void ToggleChecklistItemPin(MemoChecklistItemViewModel vm)
    {
        vm.IsPinned = !vm.IsPinned;
        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        _manager.SaveLayout();
    }

    private void OnCyclePriorityClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MemoChecklistItemViewModel vm })
        {
            vm.Priority = MemoHelper.CyclePriority(vm.Priority);
            TouchMemoUpdated();
            _manager.SaveLayout();
        }
    }

    private void OnDueDatePillClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MemoChecklistItemViewModel vm } anchor)
        {
            ShowDueDateQuickMenu(vm, anchor);
        }
    }

    private void ShowDueDateQuickMenu(MemoChecklistItemViewModel vm, FrameworkElement anchor)
    {
        var menu = new ContextMenu();
        PopulateDueDateMenuItems(menu.Items, vm);
        OpenScopedContextMenu(menu, anchor);
    }

    private void OnChecklistRowContextMenuRequested(MemoChecklistItemViewModel vm, FrameworkElement anchor)
    {
        var menu = new ContextMenu();

        var pinItem = new MenuItem { Header = vm.IsPinned ? "取消星标置顶" : "星标置顶" };
        pinItem.Click += (_, _) => ToggleChecklistItemPin(vm);
        menu.Items.Add(pinItem);

        var priorityMenu = new MenuItem { Header = "优先级" };
        foreach (var (label, level) in new[]
        {
            ("高优先级", MemoPriority.High),
            ("中优先级", MemoPriority.Medium),
            ("无优先级", MemoPriority.None)
        })
        {
            var pItem = new MenuItem { Header = label, IsChecked = vm.Priority == level };
            pItem.Click += (_, _) =>
            {
                vm.Priority = level;
                TouchMemoUpdated();
                _manager.SaveLayout();
            };
            priorityMenu.Items.Add(pItem);
        }
        menu.Items.Add(priorityMenu);

        var dueMenu = new MenuItem { Header = "到期日期" };
        PopulateDueDateMenuItems(dueMenu.Items, vm);
        menu.Items.Add(dueMenu);

        var remindMenu = new MenuItem { Header = "到点提醒" };
        PopulateReminderMenuItems(remindMenu.Items, vm);
        menu.Items.Add(remindMenu);

        menu.Items.Add(new Separator());

        int visibleIdx = _memoChecklistRows.IndexOf(vm);
        if (visibleIdx > 0)
        {
            var moveUp = new MenuItem { Header = "上移一项" };
            moveUp.Click += (_, _) => MoveChecklistItemByOffset(vm, -1);
            menu.Items.Add(moveUp);
        }
        if (visibleIdx >= 0 && visibleIdx < _memoChecklistRows.Count - 1)
        {
            var moveDown = new MenuItem { Header = "下移一项" };
            moveDown.Click += (_, _) => MoveChecklistItemByOffset(vm, +1);
            menu.Items.Add(moveDown);
        }

        var copyItem = new MenuItem { Header = "复制此条内容" };
        copyItem.Click += (_, _) => TrySetClipboardText(vm.Text);
        menu.Items.Add(copyItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem { Header = "删除此条待办" };
        deleteItem.Click += (_, _) => RemoveChecklistItem(vm);
        menu.Items.Add(deleteItem);

        OpenScopedContextMenu(menu, anchor);
    }

    private void PopulateDueDateMenuItems(ItemCollection items, MemoChecklistItemViewModel vm)
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        int daysUntilNextMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        if (daysUntilNextMonday == 0) daysUntilNextMonday = 7;

        (string Label, string Iso)[] presets =
        [
            ($"今天 ({today:M/d})", MemoHelper.FormatIsoDate(today)),
            ($"明天 ({today.AddDays(1):M/d})", MemoHelper.FormatIsoDate(today.AddDays(1))),
            ($"3 天后 ({today.AddDays(3):M/d})", MemoHelper.FormatIsoDate(today.AddDays(3))),
            ($"下周一 ({today.AddDays(daysUntilNextMonday):M/d})", MemoHelper.FormatIsoDate(today.AddDays(daysUntilNextMonday)))
        ];

        foreach (var (label, iso) in presets)
        {
            var mi = new MenuItem
            {
                Header = label,
                IsChecked = string.Equals(vm.DueDate, iso, StringComparison.Ordinal)
            };
            mi.Click += (_, _) => SetChecklistItemDueDate(vm, iso);
            items.Add(mi);
        }

        var customItem = new MenuItem { Header = "自定义日期…" };
        customItem.Click += (_, _) =>
        {
            var dlg = new InputDialog(
                "设置到期日期",
                "请输入日期（如 2026-12-05、12/05、今天、明天）：",
                vm.DueDate ?? MemoHelper.FormatIsoDate(today),
                owner: this);
            if (dlg.ShowDialog() != true) return;

            string input = dlg.InputText?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(input))
            {
                SetChecklistItemDueDate(vm, null);
                return;
            }
            if (MemoHelper.TryParseUserDateInput(input, today, out string iso))
            {
                SetChecklistItemDueDate(vm, iso);
            }
            else
            {
                ConfirmDialog.ShowAlert("无法识别的日期格式，请输入类似 2026-12-05、12/05、今天 或 明天。", "日期格式提示");
            }
        };
        items.Add(customItem);

        if (!string.IsNullOrWhiteSpace(vm.DueDate))
        {
            items.Add(new Separator());
            var clearItem = new MenuItem { Header = "清除到期日期" };
            clearItem.Click += (_, _) => SetChecklistItemDueDate(vm, null);
            items.Add(clearItem);
        }
    }

    private void SetChecklistItemDueDate(MemoChecklistItemViewModel vm, string? isoDate)
    {
        vm.DueDate = isoDate;
        TouchMemoUpdated();
        _manager.SaveLayout();
    }

    private void PopulateReminderMenuItems(ItemCollection items, MemoChecklistItemViewModel vm)
    {
        DateTime now = DateTime.Now;
        DateTime inOneHour = now.AddHours(1);
        DateTime tomorrowNine = now.Date.AddDays(1).AddHours(9);

        var oneHour = new MenuItem { Header = $"1 小时后 ({inOneHour:HH:mm})" };
        oneHour.Click += (_, _) => SetChecklistItemReminder(vm, inOneHour.ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        items.Add(oneHour);

        var tomorrow = new MenuItem { Header = $"明早 09:00 ({tomorrowNine:M/d})" };
        tomorrow.Click += (_, _) => SetChecklistItemReminder(vm, tomorrowNine.ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        items.Add(tomorrow);

        var custom = new MenuItem { Header = "自定义时间…" };
        custom.Click += (_, _) =>
        {
            string seed = vm.Model.ReminderAt ?? inOneHour.ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            var dlg = new InputDialog(
                "设置提醒时间",
                "请输入本地时间（如 2026-12-03 09:30 或 15:30）：",
                seed.Replace('T', ' '),
                owner: this);
            if (dlg.ShowDialog() != true) return;
            string input = dlg.InputText?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(input))
            {
                SetChecklistItemReminder(vm, null);
                return;
            }
            if (TodoCommandService.TryParseReminderInput(input, now, out string? normalized))
            {
                SetChecklistItemReminder(vm, normalized);
            }
            else
            {
                ConfirmDialog.ShowAlert("无法识别的时间格式，请输入如 2026-12-03 09:30 或 15:30。", "提醒时间格式提示", owner: this);
            }
        };
        items.Add(custom);

        if (!string.IsNullOrWhiteSpace(vm.Model.ReminderAt))
        {
            items.Add(new Separator());
            var clear = new MenuItem { Header = "清除提醒" };
            clear.Click += (_, _) => SetChecklistItemReminder(vm, null);
            items.Add(clear);
        }
    }

    private void SetChecklistItemReminder(MemoChecklistItemViewModel vm, string? reminderAt)
    {
        vm.Model.ReminderAt = reminderAt;
        vm.Model.ReminderNotified = false;
        vm.RefreshDueDisplay();
        TouchMemoUpdated();
        _manager.SaveLayout();
    }

    private void MoveChecklistItemByOffset(MemoChecklistItemViewModel vm, int delta)
    {
        var visibleModels = _memoChecklistRows.Select(r => r.Model).ToList();
        if (MemoHelper.MoveChecklistItemRelative(Data.MemoChecklist, visibleModels, vm.Model.Id, delta, Data.MemoAutoSortCompletedToBottom))
        {
            TouchMemoUpdated();
            RebuildMemoChecklistViewModels();
            _manager.SaveLayout();
        }
    }

    private void OnChecklistItemReordered(string draggedId, string targetId)
    {
        if (Data.Kind != FenceKind.Memo || Data.MemoMode != MemoMode.Checklist) return;
        if (MemoHelper.ReorderChecklistItem(Data.MemoChecklist, draggedId, targetId, Data.MemoAutoSortCompletedToBottom))
        {
            TouchMemoUpdated();
            RebuildMemoChecklistViewModels();
            _manager.SaveLayout();
        }
    }

    private void OpenScopedContextMenu(ContextMenu menu, FrameworkElement placementTarget)
    {
        menu.PlacementTarget = placementTarget;
        menu.Opened += (_, _) =>
        {
            _isContextMenuOpen = true;
            ApplyVisualStyle(animate: true);
        };
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ApplyVisualStyle(animate: true);
        };
        menu.IsOpen = true;
    }

    private void RemoveChecklistItem(MemoChecklistItemViewModel vm)
    {
        Data.MemoChecklist.Remove(vm.Model);
        _memoChecklistRows.Remove(vm);
        TouchMemoUpdated();
        UpdateMemoChecklistEmptyAndFooter();
        _manager.SaveLayout();
    }

    private void OnNewTodoInputKeyDown(object sender, KeyEventArgs e)
    {
        if (_memoView == null) return;

        if (e.Key == Key.Up && string.IsNullOrEmpty(_memoView.NewTodoInputBox.Text) && _memoChecklistRows.Count > 0)
        {
            _memoView.FocusChecklistRow(_memoChecklistRows[^1], caretAtEnd: true);
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter) return;
        string text = _memoView.NewTodoInputBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        var model = new MemoChecklistItem { Text = text, IsCompleted = false };
        Data.MemoChecklist.Add(model);
        _memoView.NewTodoInputBox.Clear();
        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        _memoView.ScrollChecklistToEnd();
        _manager.SaveLayout();
        e.Handled = true;
    }

    private void OnToggleHideCompletedClick(object sender, RoutedEventArgs e)
    {
        if (Data.Kind != FenceKind.Memo) return;
        Data.MemoHideCompleted = !Data.MemoHideCompleted;
        RebuildMemoChecklistViewModels();
        _manager.SaveLayout();
    }

    private void SetAllChecklistCompleted(bool completed)
    {
        if (Data.Kind != FenceKind.Memo || Data.MemoChecklist.Count == 0) return;
        bool changed = false;
        foreach (var item in Data.MemoChecklist)
        {
            if (item.IsCompleted != completed)
            {
                item.IsCompleted = completed;
                changed = true;
            }
        }
        if (!changed) return;

        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        _manager.SaveLayout();
    }

    private void ClearCompletedChecklistItems()
    {
        int removed = Data.MemoChecklist.RemoveAll(i => i.IsCompleted);
        if (removed == 0) return;

        TouchMemoUpdated();
        RebuildMemoChecklistViewModels();
        _manager.SaveLayout();
    }

    private void OnClearCompletedTodosClick(object sender, RoutedEventArgs e) => ClearCompletedChecklistItems();

    private void AppendDroppedContentToMemo(string content)
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null || string.IsNullOrWhiteSpace(content))
            return;

        if (Data.MemoMode == MemoMode.Checklist)
        {
            var items = MemoHelper.SplitLinesToChecklistItems(content);
            if (items.Count == 0) return;
            Data.MemoChecklist.AddRange(items);
            TouchMemoUpdated();
            RebuildMemoChecklistViewModels();
            _memoView.ScrollChecklistToEnd();
            _manager.SaveLayout();
            PlayMicroBounce(1.016, 220);
            PlayBadgeTwinkle();
            return;
        }

        string existing = Data.MemoText ?? string.Empty;
        string trimmedNew = content.Trim('\r', '\n');
        string combined = string.IsNullOrWhiteSpace(existing)
            ? trimmedNew
            : existing.TrimEnd('\r', '\n') + Environment.NewLine + trimmedNew;

        Data.MemoText = combined;
        _suppressMemoSync = true;
        try
        {
            _memoView.MemoEditorBox.Text = combined;
            UpdateMemoPlaceholderVisibility();
        }
        finally
        {
            _suppressMemoSync = false;
        }
        TouchMemoUpdated();
        _manager.SaveLayout();
        PlayMicroBounce(1.016, 220);
        PlayBadgeTwinkle();
    }

    private void RefreshMemoAttachments()
    {
        if (Data.Kind != FenceKind.Memo || _memoView == null) return;

        Data.MemoAttachments ??= [];
        _memoAttachmentRows.Clear();

        string configDir = _manager.Storage.ConfigDirectory;
        foreach (var att in Data.MemoAttachments)
        {
            string? fullPath = MemoAttachmentService.GetAttachmentFullPath(configDir, Data.Id, att.FileName);
            if (fullPath == null || !File.Exists(fullPath))
                continue;

            var row = new MemoAttachmentViewModel
            {
                Model = att,
                FullPath = fullPath
            };
            _memoAttachmentRows.Add(row);

            _ = MemoAttachmentService.LoadThumbnailAsync(fullPath).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully && t.Result != null && !_allowClose)
                {
                    Dispatcher.BeginInvoke(() => row.Thumbnail = t.Result);
                }
            }, TaskScheduler.Default);
        }

        _memoView.MemoAttachmentsBorder.Visibility = _memoAttachmentRows.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void AddMemoImageAttachments(IEnumerable<MemoAttachment> added)
    {
        var list = added.ToList();
        if (list.Count == 0) return;

        Data.MemoAttachments ??= [];
        Data.MemoAttachments.AddRange(list);
        TouchMemoUpdated();
        RefreshMemoAttachments();
        _manager.SaveLayout();
        PlayMicroBounce(1.014, 200);
        PlayBadgeTwinkle();
    }

    private async void OnMemoClipboardImagePasteRequested()
    {
        try
        {
            if (Data.Kind != FenceKind.Memo || _allowClose) return;

            IDataObject? dataObj = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    dataObj = Clipboard.GetDataObject();
                    break;
                }
                catch (ExternalException)
                {
                    if (attempt < 3)
                        await Task.Delay(20);
                }
            }
            if (dataObj == null || _allowClose) return;

            var (added, errorMsg) = MemoAttachmentService.TrySaveFromClipboard(
                dataObj, _manager.Storage.ConfigDirectory, Data.Id);
            if (added.Count > 0)
            {
                AddMemoImageAttachments(added);
            }
            else if (!string.IsNullOrWhiteSpace(errorMsg))
            {
                ConfirmDialog.ShowAlert(errorMsg, "贴图提示", owner: this);
            }
        }
        catch
        {
            // 防止剪贴板或异步粘贴回调异常导致未捕获异常
        }
    }

    private void OnMemoPickAttachmentImageRequested()
    {
        if (Data.Kind != FenceKind.Memo || _allowClose) return;

        var dlg = new OpenFileDialog
        {
            Title = "选择要贴入备忘录的图片（仅创建副本，不改动原图）",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0)
            return;

        var (added, skipped) = MemoAttachmentService.SaveImageFiles(
            _manager.Storage.ConfigDirectory, Data.Id, dlg.FileNames);
        if (added.Count > 0)
        {
            AddMemoImageAttachments(added);
        }
        if (skipped.Count > 0)
        {
            ConfirmDialog.ShowAlert($"以下图片超过 10 MB 限制或无法读取，已跳过：{string.Join("、", skipped)}", "贴图提示", owner: this);
        }
    }

    private void OnMemoAttachmentThumbnailClicked(object? raw)
    {
        if (raw is MemoAttachmentViewModel vm && File.Exists(vm.FullPath))
        {
            Win32Interop.OpenWithShell(vm.FullPath);
        }
    }

    private void OnMemoDeleteAttachmentClicked(object? raw)
    {
        if (raw is not MemoAttachmentViewModel vm) return;

        Data.MemoAttachments?.RemoveAll(a => string.Equals(a.Id, vm.Model.Id, StringComparison.Ordinal));
        MemoAttachmentService.DeleteAttachment(_manager.Storage.ConfigDirectory, Data.Id, vm.Model.FileName);
        TouchMemoUpdated();
        RefreshMemoAttachments();
        _manager.SaveLayout();
    }

    #endregion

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

    #region 卷帘折叠与悬停展开 (Roll-up / Shade)

    private void ToggleRollUp()
    {
        if (Data.Kind == FenceKind.Clock) return;

        if (IsEdgeDocked)
        {
            // 贴边态下点卷帘箭头：只解除贴边、以展开态回到桌面原位，不同时折叠（贴边时 IsRolledUp 恒为 false）
            SetDockEdgeFromMenu(FenceDockEdge.None, resetPinned: true);
            return;
        }

        Data.IsRolledUp = !Data.IsRolledUp;
        _isPeeking = false;
        _isPinnedOpen = false;
        _outsidePollCount = 0;
        _peekExpandTimer.Stop();
        _peekCollapsePollTimer.Stop();

        ApplyCollapseOrDockVisualState(isExpanded: !Data.IsRolledUp, animate: true);
        RefreshInteractionState();
        _manager.SaveLayout();
    }

    private void OnPinToggleClick(object sender, RoutedEventArgs e)
    {
        if (Data.Kind == FenceKind.Clock) return;
        _isPinnedOpen = !_isPinnedOpen;
        if (_isPinnedOpen)
        {
            _isPeeking = true;
            _outsidePollCount = 0;
            _peekCollapsePollTimer.Stop();
        }
        else if (!IsCursorInsideWindow())
        {
            _isPeeking = false;
            ApplyCollapseOrDockVisualState(isExpanded: false, animate: true);
        }
        else if (IsEdgeDocked || Data.IsRolledUp)
        {
            _outsidePollCount = 0;
            _peekCollapsePollTimer.Start();
        }
        RefreshInteractionState();
    }

    private void ExpandForProgrammaticAction()
    {
        if (Data.Kind == FenceKind.Clock) return;
        if (IsEdgeDocked)
        {
            _isPeeking = true;
            _outsidePollCount = 0;
            ApplyCollapseOrDockVisualState(isExpanded: true, animate: true);
            RefreshInteractionState();
            _peekCollapsePollTimer.Start();
        }
        else if (Data.IsRolledUp)
        {
            ToggleRollUp();
        }
    }

    private Rect GetCanonicalBounds() =>
        new(Data.Left,
            Data.Top,
            Math.Max(FenceLayoutEngine.DefaultMinWidth, Data.Width),
            Math.Max(FenceLayoutEngine.DefaultMinHeight, Data.Height));

    private Rect GetTargetWorkAreaForFence()
    {
        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        if (_hwnd != IntPtr.Zero)
        {
            var monPx = Win32Interop.GetMonitorWorkAreaPhysical(_hwnd);
            var monDip = DeviceRectToDip(monPx);
            if (monDip.Width >= 120 && monDip.Height >= 120)
                return monDip;
        }
        return DisplayTopologyHelper.GetWorkAreaForRect(GetCanonicalBounds(), monitors);
    }

    private Rect ComputeDesiredWindowBounds(bool expanded)
    {
        Rect canonical = GetCanonicalBounds();
        if (IsEdgeDocked)
        {
            Rect workArea = GetTargetWorkAreaForFence();
            return expanded
                ? EdgeDockHelper.ComputeDockedExpandedBounds(canonical, Data.DockEdge, workArea)
                : EdgeDockHelper.ComputeDockedCollapsedBounds(canonical, Data.DockEdge, workArea);
        }

        if (!expanded && Data.IsRolledUp && Data.Kind != FenceKind.Clock)
        {
            return EdgeDockHelper.ComputeRollUpCollapsedBounds(canonical, Data.RollUpUpward, CollapsedHeight);
        }

        return canonical;
    }

    private void ApplyEdgeStripOverlayVisuals(bool showStrip)
    {
        if (EdgeDockStripOverlay == null) return;
        if (!showStrip)
        {
            EdgeDockStripOverlay.Visibility = Visibility.Collapsed;
            HeaderBorder.Visibility = Data.Kind == FenceKind.Clock ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        HeaderBorder.Visibility = Visibility.Collapsed;
        ContentArea.Visibility = Visibility.Collapsed;
        EdgeDockStripOverlay.Visibility = Visibility.Visible;
        if (Data.DockEdge == FenceDockEdge.Top)
        {
            EdgeDockPillHandle.Width = 44;
            EdgeDockPillHandle.Height = 3;
        }
        else
        {
            EdgeDockPillHandle.Width = 3;
            EdgeDockPillHandle.Height = 36;
        }
    }

    private void ApplyCollapseOrDockVisualState(bool isExpanded, bool animate = true)
    {
        double targetAngle = isExpanded ? (Data.IsRolledUp ? 180.0 : 0.0) : -90.0;
        if (RollUpChevronRotate != null)
        {
            if (animate && _isInitialized)
            {
                AnimateDouble(RollUpChevronRotate, RotateTransform.AngleProperty, targetAngle, TimeSpan.FromMilliseconds(240), SpringMedium, desiredFrameRate: GetTargetAnimationFps());
            }
            else
            {
                RollUpChevronRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                RollUpChevronRotate.Angle = targetAngle;
            }
        }

        Rect targetRect = ComputeDesiredWindowBounds(isExpanded);
        bool collapsedStrip = IsEdgeDocked && !isExpanded;

        if (!animate || !_isInitialized)
        {
            MinWidth = collapsedStrip ? EdgeDockHelper.CollapsedStripThicknessDip : FenceLayoutEngine.DefaultMinWidth;
            MinHeight = collapsedStrip
                ? EdgeDockHelper.CollapsedStripThicknessDip
                : (isExpanded ? FenceLayoutEngine.DefaultMinHeight : CollapsedHeight);
            ApplyEdgeStripOverlayVisuals(collapsedStrip);
            if (!collapsedStrip)
            {
                HeaderBorder.CornerRadius = isExpanded ? new CornerRadius(7, 7, 0, 0) : new CornerRadius(7);
                HeaderBorder.BorderThickness = isExpanded ? new Thickness(0, 0, 0, 1) : new Thickness(0);
            }
            ContentArea.BeginAnimation(OpacityProperty, null);
            ContentArea.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;
            ContentArea.Opacity = isExpanded ? 1.0 : 0.0;

            _isApplyingProgrammaticBounds = true;
            try
            {
                ApplyWindowRectNativeOrWpf(targetRect);
                _lastKnownBounds = targetRect;
            }
            finally
            {
                _isApplyingProgrammaticBounds = false;
            }
            return;
        }

        // 过渡动画期间先放开 MinWidth/MinHeight，避免首帧被 WM_GETMINMAXINFO 瞬间钳制
        double curW = ActualWidth > 0 ? ActualWidth : Width;
        double curH = ActualHeight > 0 ? ActualHeight : Height;
        MinWidth = Math.Min(EdgeDockHelper.CollapsedStripThicknessDip, Math.Min(curW, targetRect.Width));
        MinHeight = Math.Min(EdgeDockHelper.CollapsedStripThicknessDip, Math.Min(curH, targetRect.Height));
        if (isExpanded)
        {
            ApplyEdgeStripOverlayVisuals(showStrip: false);
            HeaderBorder.CornerRadius = new CornerRadius(7, 7, 0, 0);
            HeaderBorder.BorderThickness = new Thickness(0, 0, 0, 1);
        }

        AnimateRollUpOrDockBounds(targetRect, isExpanded, collapsedStrip);
    }

    private void AnimateRollUpOrDockBounds(Rect targetRect, bool isExpanded, bool collapsedStrip)
    {
        if (_rollUpRenderHandler != null)
        {
            CompositionTarget.Rendering -= _rollUpRenderHandler;
            _rollUpRenderHandler = null;
        }

        var startRect = new Rect(
            Left,
            Top,
            ActualWidth > 0 ? ActualWidth : Width,
            ActualHeight > 0 ? ActualHeight : Height);
        bool switchedCollapsedCorners = false;
        int fps = GetTargetAnimationFps();

        if (isExpanded)
        {
            ContentArea.Visibility = Visibility.Visible;
            AnimateDouble(ContentArea, OpacityProperty, 0.0, 1.0, TimeSpan.FromMilliseconds(200), EaseOutCubic, desiredFrameRate: fps);
        }
        else
        {
            AnimateDouble(ContentArea, OpacityProperty, ContentArea.Opacity, 0.0, TimeSpan.FromMilliseconds(120), desiredFrameRate: fps);
        }

        double durationMs = Motion.IsReduced ? 1.0 : 210.0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan lastRenderTime = TimeSpan.MinValue;
        bool hasLastOp = false;
        Win32Interop.WindowBoundsOp lastOp = default;

        EventHandler? handler = null;
        handler = (_, args) =>
        {
            if (args is RenderingEventArgs rea)
            {
                if (rea.RenderingTime == lastRenderTime) return;
                lastRenderTime = rea.RenderingTime;
            }

            double t = Math.Min(1.0, sw.Elapsed.TotalMilliseconds / durationMs);
            double ease = isExpanded ? EaseOutSoftBack(t) : MotionPhysicsHelper.EaseOutCubic(t);
            double curL = t >= 1.0 ? targetRect.Left : startRect.Left + (targetRect.Left - startRect.Left) * ease;
            double curT = t >= 1.0 ? targetRect.Top : startRect.Top + (targetRect.Top - startRect.Top) * ease;
            double curW = t >= 1.0 ? targetRect.Width : Math.Max(EdgeDockHelper.CollapsedStripThicknessDip, startRect.Width + (targetRect.Width - startRect.Width) * ease);
            double curH = t >= 1.0 ? targetRect.Height : Math.Max(EdgeDockHelper.CollapsedStripThicknessDip, startRect.Height + (targetRect.Height - startRect.Height) * ease);

            if (!isExpanded && !collapsedStrip && !switchedCollapsedCorners && curH <= CollapsedHeight + 8.0)
            {
                switchedCollapsedCorners = true;
                HeaderBorder.CornerRadius = new CornerRadius(7);
                HeaderBorder.BorderThickness = new Thickness(0);
            }

            var stepRect = new Rect(curL, curT, curW, curH);
            if (_hwnd != IntPtr.Zero)
            {
                var op = ComputeDeviceBoundsOp(stepRect);
                if (!hasLastOp ||
                    t >= 1.0 ||
                    op.X != lastOp.X ||
                    op.Y != lastOp.Y ||
                    op.Width != lastOp.Width ||
                    op.Height != lastOp.Height)
                {
                    hasLastOp = true;
                    lastOp = op;
                    _isApplyingProgrammaticBounds = true;
                    try
                    {
                        Win32Interop.ApplyWindowBoundsAtomic(_hwnd, op.X, op.Y, op.Width, op.Height);
                    }
                    finally
                    {
                        _isApplyingProgrammaticBounds = false;
                    }
                }
            }
            else
            {
                _isApplyingProgrammaticBounds = true;
                try
                {
                    ApplyWindowRectNativeOrWpf(stepRect);
                }
                finally
                {
                    _isApplyingProgrammaticBounds = false;
                }
            }

            if (t >= 1.0)
            {
                CompositionTarget.Rendering -= handler;
                if (ReferenceEquals(_rollUpRenderHandler, handler))
                    _rollUpRenderHandler = null;

                MinWidth = collapsedStrip ? EdgeDockHelper.CollapsedStripThicknessDip : FenceLayoutEngine.DefaultMinWidth;
                MinHeight = collapsedStrip
                    ? EdgeDockHelper.CollapsedStripThicknessDip
                    : (isExpanded ? FenceLayoutEngine.DefaultMinHeight : CollapsedHeight);
                if (!isExpanded)
                {
                    ContentArea.Visibility = Visibility.Collapsed;
                    if (collapsedStrip)
                    {
                        ApplyEdgeStripOverlayVisuals(showStrip: true);
                    }
                    else
                    {
                        HeaderBorder.CornerRadius = new CornerRadius(7);
                        HeaderBorder.BorderThickness = new Thickness(0);
                    }
                }
                _lastKnownBounds = targetRect;
                ApplyVisualStyle(animate: false);

                if (isExpanded)
                {
                    PlayBadgeTwinkle();
                }
            }
        };

        _rollUpRenderHandler = handler;
        ApplyVisualStyle(animate: false);
        CompositionTarget.Rendering += handler;
    }

    private void OnWindowMouseEnter(object sender, MouseEventArgs e)
    {
        _isMouseOverFence = true;
        _outsidePollCount = 0;
        ApplyVisualStyle(animate: true);

        if (!_isSuppressedByFullscreen &&
            !IsCurrentlyExpanded &&
            (IsEdgeDocked || Data.IsRolledUp))
        {
            _peekExpandTimer.Interval = TimeSpan.FromMilliseconds(IsEdgeDocked ? 160 : 130);
            _peekExpandTimer.Start();
        }
    }

    private void OnWindowMouseLeave(object sender, MouseEventArgs e)
    {
        _peekExpandTimer.Stop();
        _isMouseOverFence = false;
        ApplyVisualStyle(animate: true);
    }

    private void OnPeekExpandTimerTick(object? sender, EventArgs e)
    {
        _peekExpandTimer.Stop();
        if (_isSuppressedByFullscreen || _isDraggingMove || IsCurrentlyExpanded || !IsCursorInsideWindow())
            return;
        if (!IsEdgeDocked && !Data.IsRolledUp)
            return;

        _isPeeking = true;
        _outsidePollCount = 0;
        ApplyCollapseOrDockVisualState(isExpanded: true, animate: true);
        RefreshInteractionState();
        _peekCollapsePollTimer.Start();
    }

    private void OnPeekCollapsePollTick(object? sender, EventArgs e)
    {
        if (!_isPeeking || _isPinnedOpen || (!IsEdgeDocked && !Data.IsRolledUp))
        {
            _peekCollapsePollTimer.Stop();
            return;
        }

        if (_isContextMenuOpen ||
            _isMemoInputFocused ||
            _isDraggingMove ||
            _isInResizeLoop ||
            _isDragHovering ||
            _isDraggingOutItem ||
            _itemsView?.IsSubFenceInteracting == true ||
            _activeSubFenceCreatePopover != null ||
            TitleEditBox.Visibility == Visibility.Visible ||
            IsCursorInsideWindow())
        {
            _outsidePollCount = 0;
            return;
        }

        // 双次轮询确认（约 440ms 防微颤缓冲）再平滑缩回，避免鼠标边缘轻微滑出瞬间闪退
        _outsidePollCount++;
        if (_outsidePollCount < 2)
            return;

        _peekCollapsePollTimer.Stop();
        _isPeeking = false;
        _outsidePollCount = 0;
        ApplyCollapseOrDockVisualState(isExpanded: false, animate: true);
        RefreshInteractionState();
    }

    private bool IsCursorInsideWindow()
    {
        if (_hwnd == IntPtr.Zero) return false;
        if (!Win32Interop.GetCursorPos(out var pt)) return false;
        if (!Win32Interop.GetWindowRect(_hwnd, out var rect)) return false;

        return pt.X >= rect.Left - 4 && pt.X <= rect.Right + 4 &&
               pt.Y >= rect.Top - 4 && pt.Y <= rect.Bottom + 4;
    }

    #endregion

    #region 标题栏实时磁吸拖动、DPI 换算与边界对齐

    private Point GetCursorPositionInDip()
    {
        if (!Win32Interop.GetCursorPos(out var pt))
            return new Point(Left, Top);

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            return source.CompositionTarget.TransformFromDevice.Transform(new Point(pt.X, pt.Y));
        }
        return new Point(pt.X, pt.Y);
    }

    private Rect DeviceRectToDip(Win32Interop.RECT px)
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            var m = source.CompositionTarget.TransformFromDevice;
            var tl = m.Transform(new Point(px.Left, px.Top));
            var br = m.Transform(new Point(px.Right, px.Bottom));
            return new Rect(tl.X, tl.Y, Math.Max(1, br.X - tl.X), Math.Max(1, br.Y - tl.Y));
        }
        return new Rect(px.Left, px.Top, Math.Max(1, px.Right - px.Left), Math.Max(1, px.Bottom - px.Top));
    }

    private Win32Interop.RECT DipRectToDevice(Rect dip)
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            var m = source.CompositionTarget.TransformToDevice;
            var tl = m.Transform(new Point(dip.Left, dip.Top));
            var br = m.Transform(new Point(dip.Right, dip.Bottom));
            return new Win32Interop.RECT
            {
                Left = (int)Math.Round(tl.X),
                Top = (int)Math.Round(tl.Y),
                Right = (int)Math.Round(br.X),
                Bottom = (int)Math.Round(br.Y)
            };
        }
        return new Win32Interop.RECT
        {
            Left = (int)Math.Round(dip.Left),
            Top = (int)Math.Round(dip.Top),
            Right = (int)Math.Round(dip.Right),
            Bottom = (int)Math.Round(dip.Bottom)
        };
    }

    private static SnapGeometryHelper.ResizeEdges MapWmszToResizeEdges(int wmsz) => wmsz switch
    {
        Win32Interop.WMSZ_LEFT => SnapGeometryHelper.ResizeEdges.Left,
        Win32Interop.WMSZ_RIGHT => SnapGeometryHelper.ResizeEdges.Right,
        Win32Interop.WMSZ_TOP => SnapGeometryHelper.ResizeEdges.Top,
        Win32Interop.WMSZ_TOPLEFT => SnapGeometryHelper.ResizeEdges.Top | SnapGeometryHelper.ResizeEdges.Left,
        Win32Interop.WMSZ_TOPRIGHT => SnapGeometryHelper.ResizeEdges.Top | SnapGeometryHelper.ResizeEdges.Right,
        Win32Interop.WMSZ_BOTTOM => SnapGeometryHelper.ResizeEdges.Bottom,
        Win32Interop.WMSZ_BOTTOMLEFT => SnapGeometryHelper.ResizeEdges.Bottom | SnapGeometryHelper.ResizeEdges.Left,
        Win32Interop.WMSZ_BOTTOMRIGHT => SnapGeometryHelper.ResizeEdges.Bottom | SnapGeometryHelper.ResizeEdges.Right,
        _ => SnapGeometryHelper.ResizeEdges.None
    };

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 点击标题栏按钮或正在重命名时不触发拖动
        if (TitleEditBox.Visibility == Visibility.Visible) return;

        if (e.ClickCount == 2)
        {
            ToggleRollUp();
            e.Handled = true;
            return;
        }

        if (TryBeginWindowDrag(HeaderBorder, e))
        {
            e.Handled = true;
        }
    }

    private void OnClockSurfaceMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_clockView != null && TryBeginWindowDrag(_clockView.ClockSurface, e))
        {
            e.Handled = true;
        }
    }

    private void OnClockSurfaceMouseMove(object sender, MouseEventArgs e) => OnHeaderMouseMove(sender, e);

    private void OnClockSurfaceMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => OnHeaderMouseLeftButtonUp(sender, e);

    private void OnClockSurfaceLostMouseCapture(object sender, MouseEventArgs e) => OnHeaderLostMouseCapture(sender, e);

    private bool TryBeginWindowDrag(UIElement captureElement, MouseButtonEventArgs e)
    {
        bool locked = Data.IsLocked || _manager.Settings.LockAllFences;
        if (locked || e.ButtonState != MouseButtonState.Pressed) return false;
        if (!captureElement.CaptureMouse()) return false;

        _isDraggingMove = true;
        _hasPendingDragMove = false;
        _dragCaptureElement = captureElement;
        CancelActiveGeometryAnimations();
        ApplyVisualStyle(animate: false);
        _lastDragSnappedToNeighbor = false;

        _dragRefScale = Win32Interop.GetPrimaryDpiScale();
        _dragVirtualScreenPx = Win32Interop.GetVirtualScreenPhysicalRect();
        _dragMonitorPx = Win32Interop.GetMonitorPhysicalRect(_hwnd);
        _dragCachedOthersRefDip = _manager.CaptureOtherFenceRectsInReferenceDip(Data.Id, _dragRefScale);
        Win32Interop.GetCursorPos(out _dragStartCursorPx);
        _lastDragSampledCursorPx = _dragStartCursorPx;
        if (_hwnd != IntPtr.Zero && Win32Interop.GetWindowRect(_hwnd, out var winPx))
        {
            _dragStartWindowRectPx = winPx;
        }
        else
        {
            _dragStartWindowRectPx = DipRectToDevice(new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height));
        }

        _dragWindowWidthPx = Math.Max(1, _dragStartWindowRectPx.Right - _dragStartWindowRectPx.Left);
        _dragWindowHeightPx = Math.Max(1, _dragStartWindowRectPx.Bottom - _dragStartWindowRectPx.Top);
        _lastDragCommittedPxX = _dragStartWindowRectPx.Left;
        _lastDragCommittedPxY = _dragStartWindowRectPx.Top;
        _lastDragRenderTime = TimeSpan.MinValue;

        StartDragMoveVSyncLoop();
        return true;
    }

    private void StartDragMoveVSyncLoop()
    {
        StopDragMoveVSyncLoop();
        _dragMoveRenderHandler = OnDragMoveVSyncTick;
        CompositionTarget.Rendering += _dragMoveRenderHandler;
    }

    private void StopDragMoveVSyncLoop()
    {
        _hasPendingDragMove = false;
        _lastDragRenderTime = TimeSpan.MinValue;
        if (_dragMoveRenderHandler != null)
        {
            CompositionTarget.Rendering -= _dragMoveRenderHandler;
            _dragMoveRenderHandler = null;
        }
    }

    private void OnHeaderMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingMove || e.LeftButton != MouseButtonState.Pressed) return;
        // 将 500–1000Hz 高回报率鼠标事件合并到显示器 VSync 帧周期，消除 DWM 拖动掉帧
        _hasPendingDragMove = true;
    }

    private void OnDragMoveVSyncTick(object? sender, EventArgs e)
    {
        if (!_isDraggingMove) return;

        bool isForceFlush = ReferenceEquals(sender, this);
        if (!isForceFlush && e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _lastDragRenderTime) return;
            _lastDragRenderTime = rea.RenderingTime;
        }

        if (!Win32Interop.GetCursorPos(out var curPx)) return;
        bool cursorMoved = curPx.X != _lastDragSampledCursorPx.X || curPx.Y != _lastDragSampledCursorPx.Y;
        if (!_hasPendingDragMove && !cursorMoved) return;

        _hasPendingDragMove = false;
        _lastDragSampledCursorPx = curPx;

        // 仅在光标越出当前显示器边界时刷新活动屏物理范围，同屏拖动零 Win32 查询
        if (curPx.X < _dragMonitorPx.Left || curPx.X >= _dragMonitorPx.Right ||
            curPx.Y < _dragMonitorPx.Top || curPx.Y >= _dragMonitorPx.Bottom)
        {
            _dragMonitorPx = Win32Interop.GetMonitorPhysicalRectFromPoint(curPx);
        }

        int rawLeftPx = _dragStartWindowRectPx.Left + (curPx.X - _dragStartCursorPx.X);
        int rawTopPx = _dragStartWindowRectPx.Top + (curPx.Y - _dragStartCursorPx.Y);
        int winW = _dragWindowWidthPx > 0 ? _dragWindowWidthPx : Math.Max(1, _dragStartWindowRectPx.Right - _dragStartWindowRectPx.Left);
        int winH = _dragWindowHeightPx > 0 ? _dragWindowHeightPx : Math.Max(1, _dragStartWindowRectPx.Bottom - _dragStartWindowRectPx.Top);

        double refScale = _dragRefScale > 0 ? _dragRefScale : 1.0;
        double invScale = 1.0 / refScale;
        var virtualPx = _dragVirtualScreenPx;
        var rawRectRefDip = new Rect(rawLeftPx * invScale, rawTopPx * invScale, winW * invScale, winH * invScale);

        var snap = _manager.ResolveLiveDragPhysical(
            Data.Id,
            rawRectRefDip,
            refScale,
            virtualPx,
            applyGridFallback: false,
            cachedOthersRefDip: _dragCachedOthersRefDip,
            preferredMonitorPx: _dragMonitorPx);
        int targetPxX = (int)Math.Round(snap.Position.X * refScale);
        int targetPxY = (int)Math.Round(snap.Position.Y * refScale);

        if (targetPxX != _lastDragCommittedPxX || targetPxY != _lastDragCommittedPxY)
        {
            _lastDragCommittedPxX = targetPxX;
            _lastDragCommittedPxY = targetPxY;

            _isApplyingProgrammaticBounds = true;
            try
            {
                if (_hwnd != IntPtr.Zero)
                {
                    Win32Interop.MoveWindowAtomic(_hwnd, targetPxX, targetPxY);
                }
                else
                {
                    Left = snap.Position.X;
                    Top = snap.Position.Y;
                }
            }
            finally
            {
                _isApplyingProgrammaticBounds = false;
            }
        }

        _lastDragSnappedToNeighbor = snap.SnappedToNeighborX || snap.SnappedToNeighborY;
        bool nowSnapped = snap.Guides.Count > 0;
        if (nowSnapped != _isSnappedToGuide)
        {
            _isSnappedToGuide = nowSnapped;
            ApplyVisualStyle(animate: false);
        }
    }

    private void OnHeaderMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingMove) return;
        (_dragCaptureElement ?? HeaderBorder).ReleaseMouseCapture();
        _dragCaptureElement = null;
        FinishHeaderDrag();
    }

    private void OnHeaderLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isDraggingMove) return;
        _dragCaptureElement = null;
        FinishHeaderDrag();
    }

    private void FinishHeaderDrag()
    {
        if (!_isDraggingMove) return;

        // 松手前先冲刷最后一次光标采样，确保终点精确对齐鼠标释放位置
        OnDragMoveVSyncTick(this, EventArgs.Empty);
        StopDragMoveVSyncLoop();

        bool wasSnapped = _isSnappedToGuide;
        _isSnappedToGuide = false;
        _cachedDisplayRefreshHz = 0; // 跨显示器拖动结束后重新探测所在屏幕刷新率

        var draggedDip = new Rect(
            Left,
            Top,
            ActualWidth > 0 ? ActualWidth : Width,
            ActualHeight > 0 ? ActualHeight : Height);
        var cursorDip = GetCursorPositionInDip();
        var monitorWorkAreaDip = GetTargetWorkAreaForFence();

        // 1. 已处于贴边模式时：拖离边缘足够距离即解除贴边恢复普通桌面围栏，否则继续吸附回边缘
        if (IsEdgeDocked)
        {
            _isDraggingMove = false;
            _dragCachedOthersRefDip = null;
            _manager.HideAlignmentGuides();

            Data.Left = Math.Round(draggedDip.Left);
            Data.Top = Math.Round(draggedDip.Top);

            if (EdgeDockHelper.ShouldUndockAfterDrag(draggedDip, Data.DockEdge, monitorWorkAreaDip))
            {
                Data.DockEdge = FenceDockEdge.None;
                _isPinnedOpen = false;
                _isPeeking = false;
                SyncDockAndPeekZOrder();
                ApplyCollapseOrDockVisualState(isExpanded: !Data.IsRolledUp, animate: false);
                RefreshInteractionState();
                _manager.SyncEdgeDockFullscreenTimer();
                PlayMicroBounce(1.01, 170);
            }
            else
            {
                var dockedExpanded = EdgeDockHelper.ComputeDockedExpandedBounds(GetCanonicalBounds(), Data.DockEdge, monitorWorkAreaDip);
                Data.Left = dockedExpanded.Left;
                Data.Top = dockedExpanded.Top;
                _lastKnownBounds = dockedExpanded;
                AnimateToProgrammaticBounds(dockedExpanded, delayMs: 0, durationMs: 140.0, useOvershoot: false, bounceOnFinish: false);
                if (!_isPinnedOpen)
                {
                    _isPeeking = true;
                    _outsidePollCount = 0;
                    _peekCollapsePollTimer.Start();
                }
            }

            _manager.SaveLayout();
            return;
        }

        // 2. 普通展开围栏拖至当前屏幕左/右/上边缘松手时自动进入贴边抽屉模式
        if (_manager.Settings.EnableEdgeDocking &&
            Data.Kind != FenceKind.Clock &&
            !Data.IsRolledUp)
        {
            var detectedEdge = EdgeDockHelper.DetectDockEdgeOnDrop(draggedDip, cursorDip, monitorWorkAreaDip, true);
            if (detectedEdge != FenceDockEdge.None)
            {
                _isDraggingMove = false;
                _dragCachedOthersRefDip = null;
                _manager.HideAlignmentGuides();

                Data.Left = Math.Round(draggedDip.Left);
                Data.Top = Math.Round(draggedDip.Top);
                Data.DockEdge = detectedEdge;
                Data.IsRolledUp = false;
                _isPeeking = false;
                _isPinnedOpen = false;
                _outsidePollCount = 0;

                SyncDockAndPeekZOrder();
                ApplyCollapseOrDockVisualState(isExpanded: false, animate: true);
                RefreshInteractionState();
                _manager.SyncEdgeDockFullscreenTimer();
                _manager.SaveLayout();
                return;
            }
        }

        bool startedSmoothGridSettle = false;

        // 若未磁吸到相邻围栏，则在松手时（仍在轻量运动材质下）平滑归位到网格步长，避免先恢复 Acrylic 造成收尾卡顿
        if (!_lastDragSnappedToNeighbor && _manager.Settings.EnableSnapToGrid)
        {
            double refScale = _dragRefScale > 0 ? _dragRefScale : Win32Interop.GetPrimaryDpiScale();
            double invScale = 1.0 / refScale;
            var virtualPx = _dragVirtualScreenPx;
            if (_hwnd == IntPtr.Zero || !Win32Interop.GetWindowRect(_hwnd, out var curPx))
            {
                curPx = DipRectToDevice(draggedDip);
            }

            int winW = Math.Max(1, curPx.Right - curPx.Left);
            int winH = Math.Max(1, curPx.Bottom - curPx.Top);
            Rect currentRefRect = new(curPx.Left * invScale, curPx.Top * invScale, winW * invScale, winH * invScale);

            var finalSnap = _manager.ResolveLiveDragPhysical(
                Data.Id,
                currentRefRect,
                refScale,
                virtualPx,
                applyGridFallback: true,
                cachedOthersRefDip: _dragCachedOthersRefDip,
                preferredMonitorPx: _dragMonitorPx);
            int targetPxX = (int)Math.Round(finalSnap.Position.X * refScale);
            int targetPxY = (int)Math.Round(finalSnap.Position.Y * refScale);

            int deltaPx = Math.Abs(targetPxX - curPx.Left) + Math.Abs(targetPxY - curPx.Top);
            if (deltaPx >= 3 && Motion.EffectiveRenderTier > 0)
            {
                var settledDip = DeviceRectToDip(new Win32Interop.RECT
                {
                    Left = targetPxX,
                    Top = targetPxY,
                    Right = targetPxX + winW,
                    Bottom = targetPxY + winH
                });
                _isDraggingMove = false;
                bool isCollapsedRolledUp = Data.IsRolledUp && !IsCurrentlyExpanded;
                Data.Left = Math.Round(settledDip.Left);
                Data.Top = Math.Round(EdgeDockHelper.ResolveExpandedTopAfterCollapsedDrag(
                    settledDip.Top, Data.Height, isCollapsedRolledUp, Data.RollUpUpward, CollapsedHeight));
                _lastKnownBounds = new Rect(settledDip.Left, settledDip.Top, draggedDip.Width, draggedDip.Height);
                AnimateToProgrammaticBounds(
                    new Rect(settledDip.Left, settledDip.Top, draggedDip.Width, draggedDip.Height),
                    delayMs: 0,
                    durationMs: 115.0,
                    useOvershoot: false,
                    bounceOnFinish: false);
                startedSmoothGridSettle = true;
            }
            else if (deltaPx > 0)
            {
                _isApplyingProgrammaticBounds = true;
                try
                {
                    if (_hwnd != IntPtr.Zero)
                    {
                        Win32Interop.MoveWindowAtomic(_hwnd, targetPxX, targetPxY);
                    }
                    else
                    {
                        Left = finalSnap.Position.X;
                        Top = finalSnap.Position.Y;
                    }
                }
                finally
                {
                    _isApplyingProgrammaticBounds = false;
                }
            }
        }
        else
        {
            _manager.HideAlignmentGuides();
        }

        if (!startedSmoothGridSettle)
        {
            _isDraggingMove = false;
            bool isCollapsedRolledUp = Data.IsRolledUp && !IsCurrentlyExpanded;
            Data.Left = Math.Round(Left);
            Data.Top = Math.Round(EdgeDockHelper.ResolveExpandedTopAfterCollapsedDrag(
                Top, Data.Height, isCollapsedRolledUp, Data.RollUpUpward, CollapsedHeight));
            _lastKnownBounds = GetCurrentEffectiveBounds();
            ApplyVisualStyle(animate: wasSnapped);
            if (wasSnapped)
            {
                PlayMicroBounce(1.008, 170);
            }
        }

        _dragCachedOthersRefDip = null;
        _manager.SaveLayout();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isInitialized || _isApplyingProgrammaticBounds || _isDraggingMove || _isInResizeLoop || _rollUpRenderHandler != null) return;
        // 卷帘折叠、贴边收起或临时悬停预览态不覆盖用户保存的展开尺寸
        if (!IsCurrentlyExpanded || _isPeeking) return;
        // 分辨率切换过渡期内由系统挤压造成的尺寸变化不回写，等待拓扑自适应统一下发坐标
        if (_manager.IsDisplayTransitionPending) return;

        var newBounds = new Rect(Left, Top, Math.Max(200, ActualWidth), Math.Max(120, ActualHeight));
        Data.Left = newBounds.Left;
        Data.Top = newBounds.Top;
        Data.Width = newBounds.Width;
        Data.Height = newBounds.Height;
        _lastKnownBounds = newBounds;
        _manager.SaveLayout();
    }

    private void OnSearchToggleClick(object sender, RoutedEventArgs e)
    {
        if (Data.Kind == FenceKind.Memo)
        {
            ToggleMemoSearchBar();
            return;
        }
        ToggleSearchBar();
    }

    private void ToggleSearchBar(bool? forceVisible = null)
    {
        if (Data.Kind == FenceKind.Memo)
        {
            ToggleMemoSearchBar(forceVisible);
            return;
        }

        if (_itemsView == null || Data.Kind == FenceKind.Clock)
            return;

        if (!IsCurrentlyExpanded && forceVisible != false)
        {
            ExpandForProgrammaticAction();
        }

        bool next = forceVisible ?? !_itemsView.IsSearchBarVisible;
        _itemsView.SetSearchBarVisible(next, focus: next);
        if (!next)
        {
            _activeSearchQuery = string.Empty;
            ApplyFilteredItems(_refreshItemsVersion);
        }
    }

    private void OnSearchQueryChanged(string query)
    {
        _activeSearchQuery = query ?? string.Empty;
        ApplyFilteredItems(_refreshItemsVersion);
    }

    private void OnSearchInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ToggleSearchBar(false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _tiles.Count > 0)
        {
            var first = _tiles[0];
            TriggerLaunchFeedback(first, null);
            LaunchItem(first.Model);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && _tiles.Count > 0)
        {
            SelectTile(_tiles[0]);
            Focus();
            e.Handled = true;
        }
    }

    private void OnSearchClosed()
    {
        _activeSearchQuery = string.Empty;
        ApplyFilteredItems(_refreshItemsVersion);
    }

    private void OnRollUpButtonClick(object sender, RoutedEventArgs e) => ToggleRollUp();

    private void OnOpenPortalFolderClick(object sender, RoutedEventArgs e)
    {
        string targetDir = CurrentPortalDirectory;
        if (!string.IsNullOrWhiteSpace(targetDir) && Directory.Exists(targetDir))
        {
            Win32Interop.OpenWithShell(targetDir);
        }
    }

    private void OnMenuButtonClick(object sender, RoutedEventArgs e) => ShowFenceContextMenu();

    private void OnFenceContextMenuTrigger(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowFenceContextMenu();
    }

    /// <summary>
    /// 新建（如右键画框）后直接进入标题编辑：等入场布局完成再激活窗口并聚焦标题输入框。
    /// </summary>
    public void BeginRenameAfterCreate()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_allowClose || !IsLoaded) return;
            Activate();
            BeginInlineRename();
        }, DispatcherPriority.ContextIdle);
    }

    private void BeginInlineRename()
    {
        TitleText.Visibility = Visibility.Collapsed;
        TitleEditBox.Text = Data.Title;
        TitleEditBox.Visibility = Visibility.Visible;
        ApplyVisualStyle(animate: true);
        TitleEditBox.Focus();
        TitleEditBox.SelectAll();
    }

    private void CommitInlineRename()
    {
        if (TitleEditBox.Visibility != Visibility.Visible) return;
        string trimmed = TitleEditBox.Text.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            Data.Title = trimmed;
            TitleText.Text = trimmed;
            TitleText.ToolTip = trimmed;
            if (Data.Kind == FenceKind.Custom && _currentGroupPathIds.Count > 0)
            {
                var (currentList, chain) = ResolveCurrentCustomLevel();
                SyncBreadcrumbUi(chain, currentList.Count);
            }
            else if (Data.Kind == FenceKind.FolderPortal && _portalNav.IsInSubfolder)
            {
                SyncPortalBreadcrumbUi(_unfilteredItems.Count);
            }
            _manager.SaveLayout();
        }
        TitleEditBox.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;
        ApplyVisualStyle(animate: true);
    }

    private void OnTitleEditKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitInlineRename();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            TitleEditBox.Visibility = Visibility.Collapsed;
            TitleText.Visibility = Visibility.Visible;
            ApplyVisualStyle(animate: true);
            e.Handled = true;
        }
    }

    private void OnTitleEditLostFocus(object sender, RoutedEventArgs e) => CommitInlineRename();

    #endregion

    #region 图标点击、打开、跨围栏拖拽与右键菜单

    private void SelectTile(FenceItemTileViewModel? target)
    {
        if (ReferenceEquals(_selectedTile, target)) return;

        if (_selectedTile != null)
        {
            _selectedTile.IsSelected = false;
        }

        _selectedTile = target;
        if (_selectedTile != null)
        {
            _selectedTile.IsSelected = true;
        }

        if (_isInitialized)
        {
            ApplyVisualStyle(animate: true);
        }
    }

    private void ClearSelection() => SelectTile(null);

    private void OnContentAreaMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        ClearSelection();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (TitleEditBox.Visibility == Visibility.Visible) return;

        // 备忘录专属快捷键在隧道阶段拦截，防止被内部 TextBox 吞掉
        if (Data.Kind == FenceKind.Memo)
        {
            if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                ToggleMemoSearchBar(true);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.T &&
                (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift) &&
                Data.MemoMode == MemoMode.PlainText)
            {
                InsertMemoTimestamp();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && _memoView?.IsSearchBarVisible == true)
            {
                ToggleMemoSearchBar(false);
                e.Handled = true;
            }
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (TitleEditBox.Visibility == Visibility.Visible) return;

        // Ctrl + F 快速展开围栏/备忘录内搜索
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
            Data.Kind is FenceKind.Custom or FenceKind.FolderPortal or FenceKind.Memo)
        {
            ToggleSearchBar(true);
            e.Handled = true;
            return;
        }

        // Ctrl + Shift + T 在备忘录纯文本光标处插入时间戳
        if (e.Key == Key.T &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift) &&
            Data.Kind == FenceKind.Memo &&
            Data.MemoMode == MemoMode.PlainText)
        {
            InsertMemoTimestamp();
            e.Handled = true;
            return;
        }

        // 备忘录内搜索栏打开时按 Esc 收起
        if (e.Key == Key.Escape && Data.Kind == FenceKind.Memo && _memoView?.IsSearchBarVisible == true)
        {
            ToggleMemoSearchBar(false);
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBox) return;

        // Peek 模式下按 Esc 立即沉回桌面底层
        if (e.Key == Key.Escape && _isPeekTopmost)
        {
            if (_itemsView?.IsSearchBarVisible == true)
            {
                ToggleSearchBar(false);
            }
            else
            {
                _manager.ExitPeekMode();
            }
            e.Handled = true;
            return;
        }

        // Backspace / Alt+Left 在子组或传送门子目录内返回上一级
        bool hasParentLevel = (Data.Kind == FenceKind.Custom && _currentGroupPathIds.Count > 0) ||
                              (Data.Kind == FenceKind.FolderPortal && _portalNav.IsInSubfolder);
        if (hasParentLevel &&
            (e.Key == Key.Back ||
             (e.Key == Key.Left && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)))
        {
            NavigateUpOneLevel();
            e.Handled = true;
            return;
        }

        // F2 快捷重命名：自定义围栏有选中项时重命名图标或子组名，否则重命名围栏标题
        if (e.Key == Key.F2 && Data.Kind != FenceKind.Clock)
        {
            if (_selectedTile != null && Data.Kind == FenceKind.Custom)
            {
                PromptRenameItem(_selectedTile.Model);
            }
            else
            {
                BeginInlineRename();
            }
            e.Handled = true;
            return;
        }

        if (Data.Kind is FenceKind.Clock or FenceKind.Memo or FenceKind.Agenda) return;

        if (e.Key == Key.Escape && hasParentLevel && _selectedTile == null)
        {
            NavigateUpOneLevel();
            e.Handled = true;
            return;
        }

        if (_tiles.Count == 0) return;

        int selectedIdx = _selectedTile != null ? _tiles.IndexOf(_selectedTile) : -1;

        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            FenceItemTileViewModel next;
            if (selectedIdx < 0)
            {
                next = _tiles[0];
            }
            else if (e.Key is Key.Left or Key.Right)
            {
                next = _tiles[e.Key == Key.Left
                    ? Math.Max(0, selectedIdx - 1)
                    : Math.Min(_tiles.Count - 1, selectedIdx + 1)];
            }
            else
            {
                // 上下移动跨越分区标题，落到相邻图标行的同一列（列数不足时取行末）
                next = FindVerticalNeighborTile(_tiles[selectedIdx], e.Key == Key.Down) ?? _tiles[selectedIdx];
            }
            SelectTile(next);
            int rowIdx = FindRowIndexOfTile(next);
            if (rowIdx >= 0) _itemsView?.ScrollRowIntoView(rowIdx);
            e.Handled = true;
            return;
        }

        if (selectedIdx < 0) return;
        var selected = _tiles[selectedIdx];

        if (e.Key == Key.Enter)
        {
            TriggerLaunchFeedback(selected, null);
            LaunchItem(selected.Model);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && Data.Kind == FenceKind.Custom)
        {
            RemoveCustomItemWithConfirmation(selected.Model);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ClearSelection();
            e.Handled = true;
        }
    }

    private int FindRowIndexOfTile(FenceItemTileViewModel tile)
    {
        for (int i = 0; i < _tileRows.Count; i++)
        {
            if (_tileRows[i].Kind == FenceLayoutRowKind.Tiles && _tileRows[i].Tiles.Contains(tile))
                return i;
        }
        return -1;
    }

    private FenceItemTileViewModel? FindVerticalNeighborTile(FenceItemTileViewModel current, bool down)
    {
        int rowIdx = FindRowIndexOfTile(current);
        if (rowIdx < 0) return null;
        int col = Math.Max(0, _tileRows[rowIdx].Tiles.ToList().IndexOf(current));
        for (int i = rowIdx + (down ? 1 : -1); i >= 0 && i < _tileRows.Count; i += down ? 1 : -1)
        {
            var row = _tileRows[i];
            if (row.Kind == FenceLayoutRowKind.Tiles && row.Tiles.Count > 0)
                return row.Tiles[Math.Min(col, row.Tiles.Count - 1)];
        }
        return null;
    }

    private void PromptRenameItem(FenceItem item)
    {
        string title = item.IsGroup ? "重命名子组" : "重命名快捷入口";
        string prompt = item.IsGroup
            ? "输入新的子组名称："
            : "仅修改围栏内显示名称，不影响原文件：";
        var dlg = new InputDialog(title, prompt, item.DisplayName);
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.InputText))
        {
            item.DisplayName = dlg.InputText.Trim();
            RefreshItems();
            _manager.SaveLayout();
        }
    }

    /// <summary>
    /// 新建内嵌子围栏（子组）：initialItemToMove 非空时就地收纳该条目；否则建在 parentGroup 分区内（null 为根目录）。
    /// </summary>
    private FenceItem? PromptCreateSubGroup(FenceItem? initialItemToMove = null, FenceItem? parentGroup = null)
    {
        if (Data.Kind != FenceKind.Custom) return null;

        List<FenceItem> chain;
        if (initialItemToMove != null)
        {
            var loc = FenceItemHelper.FindItemLocation(Data.Items, initialItemToMove.Id);
            if (loc == null) return null;
            chain = loc.Value.AncestorChain;
        }
        else if (parentGroup != null)
        {
            var loc = FenceItemHelper.FindItemLocation(Data.Items, parentGroup.Id);
            if (loc == null) return null;
            chain = [.. loc.Value.AncestorChain, loc.Value.Item];
        }
        else
        {
            chain = [];
        }

        if (chain.Count >= FenceItemHelper.MaxGroupDepth)
        {
            ConfirmDialog.ShowAlert($"子围栏最多支持 {FenceItemHelper.MaxGroupDepth} 层嵌套。", "无法新建子围栏");
            return null;
        }

        string title = initialItemToMove != null ? "新建子围栏并移入" : "新建子围栏";
        string prompt = chain.Count > 0
            ? $"在 “{chain[^1].DisplayName}” 中嵌套一个子围栏（仅调整分组，不改动磁盘文件）："
            : "在当前围栏中嵌套一个子围栏（仅调整分组，不改动磁盘文件）：";
        var dlg = new InputDialog(title, prompt, "新建子组");
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.InputText))
            return null;

        FenceItem? created;
        if (initialItemToMove != null)
        {
            created = FenceItemHelper.CreateGroupFromItems(Data.Items, [initialItemToMove.Id], dlg.InputText.Trim()).Group;
        }
        else
        {
            var targetList = parentGroup != null ? (parentGroup.Children ??= []) : Data.Items;
            created = FenceItemHelper.CreateGroup(targetList, dlg.InputText.Trim());
            if (parentGroup != null) parentGroup.IsCollapsed = false;
        }

        RefreshItems();
        _manager.SaveLayout();
        PlayMicroBounce(1.012, 180);
        if (created != null) ScrollSectionIntoView(created.Id);
        return created;
    }

    /// <summary>列出整棵树中所有子组及其“父 › 子”路径名，用于“移入子围栏”菜单。</summary>
    private List<(FenceItem Group, string Label)> EnumerateGroupsWithPath()
    {
        var result = new List<(FenceItem, string)>();
        void Walk(List<FenceItem> list, string prefix)
        {
            foreach (var item in list)
            {
                if (item is not { IsGroup: true }) continue;
                string label = string.IsNullOrEmpty(prefix) ? item.DisplayName : $"{prefix} › {item.DisplayName}";
                result.Add((item, label));
                if (item.Children != null) Walk(item.Children, label);
            }
        }
        Walk(Data.Items, string.Empty);
        return result;
    }

    private void AddMoveIntoGroupMenu(ContextMenu menu, FenceItem item, bool allowCreateNew)
    {
        var candidates = EnumerateGroupsWithPath()
            .Where(g => FenceItemHelper.CanMoveIntoGroup(Data.Items, item.Id, g.Group.Id))
            .ToList();
        var loc = FenceItemHelper.FindItemLocation(Data.Items, item.Id);
        bool canCreateNested = allowCreateNew && loc != null && loc.Value.AncestorChain.Count < FenceItemHelper.MaxGroupDepth;
        if (candidates.Count == 0 && !canCreateNested) return;

        var moveMenu = new MenuItem { Header = "移入子围栏" };
        foreach (var (group, label) in candidates)
        {
            var capturedTarget = group;
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) =>
            {
                if (FenceItemHelper.MoveItemIntoGroup(Data.Items, item.Id, capturedTarget.Id))
                {
                    capturedTarget.IsCollapsed = false;
                    RefreshItems();
                    _manager.SaveLayout();
                }
            };
            moveMenu.Items.Add(mi);
        }

        if (canCreateNested)
        {
            if (candidates.Count > 0)
                moveMenu.Items.Add(new Separator());
            var newAndMove = new MenuItem { Header = "新建子围栏并移入…" };
            newAndMove.Click += (_, _) => PromptCreateSubGroup(initialItemToMove: item);
            moveMenu.Items.Add(newAndMove);
        }
        menu.Items.Add(moveMenu);
    }

    // ───────────── 内嵌子围栏（分区）标题栏：单击折叠/展开、拖动整体移动、右键管理 ─────────────

    private void OnSectionHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FenceRowViewModel { Group: { } group } }) return;
        e.Handled = true; // 不触发窗口拖动
        ClearSelection();
        _sectionDragCandidate = group;
        _sectionDragStartPoint = e.GetPosition(this);
    }

    private void OnSectionHeaderMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FenceRowViewModel { Group: { } group } }) return;
        bool isClick = ReferenceEquals(_sectionDragCandidate, group);
        _sectionDragCandidate = null;
        if (!isClick) return;
        e.Handled = true;
        ToggleSectionCollapsed(group);
    }

    private void OnSectionHeaderMouseMove(object sender, MouseEventArgs e)
    {
        var group = _sectionDragCandidate;
        if (group == null || e.LeftButton != MouseButtonState.Pressed || Data.Kind != FenceKind.Custom)
            return;

        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - _sectionDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _sectionDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _sectionDragCandidate = null;
        var dataObj = new DataObject();
        dataObj.SetData(InternalDragFormat, $"{Data.Id}|{group.Id}");
        _isDraggingOutItem = true;
        try
        {
            DragDrop.DoDragDrop(this, dataObj, DragDropEffects.Move);
        }
        finally
        {
            _isDraggingOutItem = false;
        }
    }

    private void OnSectionHeaderMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FenceRowViewModel { Group: { } group } }) return;
        e.Handled = true;
        ClearSelection();
        ShowItemContextMenu(group);
    }

    /// <summary>
    /// 围栏内右键画框仅在自定义围栏、未处于搜索过滤（避免框住的是过滤结果而非真实层级）且无隐私遮罩时启用。
    /// </summary>
    private bool CanStartItemsMarquee() =>
        Data.Kind == FenceKind.Custom &&
        !_isPrivacyMasked &&
        string.IsNullOrWhiteSpace(_activeSearchQuery);

    private void OnItemsMarqueeCompleted(ItemsMarqueeResult result)
    {
        if (!CanStartItemsMarquee() || _itemsView == null)
        {
            _itemsView?.ClearMarqueeVisual();
            return;
        }

        double usableWidth = GetItemsCanvasUsableWidth();
        var bounds = CanvasSubFenceGeometry.NormalizeCreateBounds(result.CanvasRect, usableWidth);
        var rootItemIds = new HashSet<string>(
            Data.Items.Where(i => i != null && !i.IsGroup).Select(i => i.Id),
            StringComparer.Ordinal);
        var enclosedRootIds = result.EnclosedRootTiles
            .Select(t => t.Model.Id)
            .Where(id => rootItemIds.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        _activeSubFenceCreatePopover?.Dismiss();
        var anchor = new Win32Interop.POINT
        {
            X = (int)Math.Round(result.ReleaseScreenPhysical.X),
            Y = (int)Math.Round(result.ReleaseScreenPhysical.Y)
        };
        var popover = DesktopCreateMenuWindow.ForSubFence(
            anchor,
            (int)Math.Round(bounds.Width),
            (int)Math.Round(bounds.Height),
            enclosedRootIds.Count,
            owner: null);
        _activeSubFenceCreatePopover = popover;
        popover.Resolved += selection =>
        {
            if (ReferenceEquals(_activeSubFenceCreatePopover, popover))
                _activeSubFenceCreatePopover = null;

            _itemsView?.ClearMarqueeVisual();
            if (selection is not { } chosen || _allowClose || Data.Kind != FenceKind.Custom)
                return;

            CreateCanvasSubFence(bounds, chosen.Title, chosen.IncludeEnclosedIcons ? enclosedRootIds : []);
        };
        popover.Show();
    }

    private void CreateCanvasSubFence(Rect bounds, string title, IReadOnlyList<string> enclosedRootIds)
    {
        if (Data.Kind != FenceKind.Custom) return;

        var newGroup = new FenceItem
        {
            Kind = FenceItemKind.Group,
            DisplayName = string.IsNullOrWhiteSpace(title) ? "新子围栏" : title.Trim(),
            CanvasLeft = bounds.X,
            CanvasTop = bounds.Y,
            CanvasWidth = bounds.Width,
            CanvasHeight = bounds.Height,
            Children = []
        };

        if (enclosedRootIds.Count > 0)
        {
            var selectedSet = new HashSet<string>(enclosedRootIds, StringComparer.Ordinal);
            for (int i = 0; i < Data.Items.Count; i++)
            {
                var candidate = Data.Items[i];
                if (candidate != null && !candidate.IsGroup && selectedSet.Contains(candidate.Id))
                {
                    Data.Items.RemoveAt(i--);
                    newGroup.Children.Add(candidate);
                }
            }
        }

        Data.Items.Add(newGroup);
        RefreshItems();
        _manager.SaveLayout();
        PlayMicroBounce(1.012, 180);
    }

    private void OnSubFenceActivated(CanvasSubFenceViewModel vm)
    {
        vm.ZIndex = ++_canvasSubFenceZCounter;
    }

    private void OnSubFenceLayoutCommitted(CanvasSubFenceViewModel vm)
    {
        UpdateCanvasSpacerIfNeeded();
        _manager.SaveLayout();
    }

    private void OnSubFenceRenamed(CanvasSubFenceViewModel vm, string newName)
    {
        vm.Title = newName;
        _manager.SaveLayout();
    }

    private void OnSubFenceCollapseToggled(CanvasSubFenceViewModel vm)
    {
        vm.IsCollapsed = !vm.IsCollapsed;
        UpdateCanvasSpacerIfNeeded();
        _manager.SaveLayout();
    }

    private void OnSubFenceContextMenuRequested(CanvasSubFenceViewModel vm)
    {
        ClearSelection();
        ShowItemContextMenu(vm.Group);
    }

    private void UpdateCanvasSpacerIfNeeded()
    {
        if (_canvasSubFences.Count == 0 || _itemsView == null) return;
        double required = CanvasSubFenceGeometry.ComputeRequiredHeight(
            _canvasSubFences.Select(c => new Rect(c.Left, c.Top, c.Width, c.DisplayHeight)));
        double nextSpacer = Math.Max(0, Math.Ceiling(required - _cachedNonSpacerHeight));

        var existingSpacer = _tileRows.Count > 0 && _tileRows[^1].Kind == FenceLayoutRowKind.CanvasSpacer
            ? _tileRows[^1]
            : null;
        if (existingSpacer != null && nextSpacer > 0)
        {
            existingSpacer.SpacerHeight = nextSpacer;
            _lastCanvasSpacerHeight = nextSpacer;
            return;
        }

        if ((existingSpacer == null) != (nextSpacer <= 0) || Math.Abs(nextSpacer - _lastCanvasSpacerHeight) > 4.0)
        {
            RebuildTileRows(force: true);
        }
    }

    private void RemoveCustomItemWithConfirmation(FenceItem item)
    {
        if (Data.Kind != FenceKind.Custom) return;

        if (item.IsGroup)
        {
            int count = FenceItemHelper.CountDescendantEntries(item);
            if (count > 0)
            {
                bool confirmed = ConfirmDialog.Confirm(
                    $"确定移除子组 “{item.DisplayName}” 吗？\n该子组内含 {count} 个快捷入口，移除后仅从围栏配置清除，绝不会删除您的原始文件。",
                    "移除虚拟子组");
                if (!confirmed) return;
            }
        }

        var located = FenceItemHelper.FindItemLocation(Data.Items, item.Id);
        if (located != null)
        {
            located.Value.ParentList.Remove(located.Value.Item);
            RefreshItems();
            _manager.SaveLayout();
        }
    }

    private void MoveItemOutToParentLevel(FenceItem item)
    {
        if (Data.Kind != FenceKind.Custom) return;
        var loc = FenceItemHelper.FindItemLocation(Data.Items, item.Id);
        if (loc == null || loc.Value.AncestorChain.Count == 0) return;

        var chain = loc.Value.AncestorChain;
        string? parentGroupId = chain.Count >= 2 ? chain[^2].Id : null;
        if (FenceItemHelper.MoveItemToTargetLevel(Data.Items, item.Id, parentGroupId))
        {
            RefreshItems();
            _manager.SaveLayout();
            PlayMicroBounce(1.01, 170);
        }
    }

    private void OnItemMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FenceItemTileViewModel tile)
            return;

        if (!tile.IsPressed && !tile.IsLaunching)
        {
            // 悬停采用轻盈 2.5px 垂直上浮，不做图标缩放，避免逐帧重采样与 ClearType 文字模糊
            AnimateTileMotion(fe, targetScale: 1.0, targetOffsetY: -2.5, durationMs: 115, bouncy: false);
        }
    }

    private void OnItemMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FenceItemTileViewModel tile)
            return;

        e.Handled = true;
        SelectTile(tile);
        tile.IsPressed = true;
        AnimateTileMotion(fe, targetScale: 0.87, targetOffsetY: 1.5, durationMs: 70, bouncy: false);

        _mouseDownTile = tile;
        _mouseDownPoint = e.GetPosition(this);

        if (e.ClickCount == 2)
        {
            _dragCandidateItem = null;
            _mouseDownTile = null;
            tile.IsPressed = false;
            if (!_manager.Settings.SingleClickToOpen)
            {
                TriggerLaunchFeedback(tile, fe);
                LaunchItem(tile.Model);
            }
            return;
        }

        if (Data.Kind is FenceKind.Custom or FenceKind.FolderPortal)
        {
            _itemDragStartPoint = _mouseDownPoint;
            _dragCandidateItem = tile.Model;
        }
    }

    private void OnItemMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FenceItemTileViewModel tile)
            return;

        bool wasDownOnSameTile = _mouseDownTile == tile;
        Point downPt = _mouseDownPoint;
        _mouseDownTile = null;
        _dragCandidateItem = null;

        if (tile.IsPressed)
        {
            tile.IsPressed = false;
            bool over = fe.IsMouseOver;
            AnimateTileMotion(fe, targetScale: 1.0, targetOffsetY: over ? -2.5 : 0.0, durationMs: 150, bouncy: true);
        }

        if (_manager.Settings.SingleClickToOpen &&
            wasDownOnSameTile &&
            fe.IsMouseOver &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == ModifierKeys.None)
        {
            Point upPt = e.GetPosition(this);
            if (Math.Abs(upPt.X - downPt.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(upPt.Y - downPt.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                TriggerLaunchFeedback(tile, fe);
                LaunchItem(tile.Model);
            }
        }
    }

    private void OnItemMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FenceItemTileViewModel tile)
            return;

        if (tile.IsPressed)
        {
            tile.IsPressed = false;
        }
        if (!tile.IsLaunching)
        {
            AnimateTileMotion(fe, targetScale: 1.0, targetOffsetY: 0.0, durationMs: 100, bouncy: false);
        }
    }

    private static (ScaleTransform Scale, TranslateTransform Translate) EnsureMutableTileTransforms(FrameworkElement fe)
    {
        if (fe.RenderTransform is TransformGroup group &&
            !group.IsFrozen &&
            group.Children.Count == 2 &&
            group.Children[0] is ScaleTransform s && !s.IsFrozen &&
            group.Children[1] is TranslateTransform t && !t.IsFrozen)
        {
            return (s, t);
        }

        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0.0, 0.0);
        var newGroup = new TransformGroup();
        newGroup.Children.Add(scale);
        newGroup.Children.Add(translate);
        fe.RenderTransform = newGroup;
        return (scale, translate);
    }

    private void AnimateTileMotion(FrameworkElement fe, double targetScale, double targetOffsetY, int durationMs, bool bouncy)
    {
        int renderTier = GetCurrentRenderTier();
        if (!RenderPerformancePolicy.ShouldAnimateHoverTransition(renderTier))
        {
            // 纯软件渲染（Tier 0）跳过瓦片位移动效，避免 CPU 软光栅化掉帧；原生 Style.Trigger 仍提供瞬时高亮
            if (fe.RenderTransform is TransformGroup existingGroup && !existingGroup.IsFrozen)
            {
                foreach (var child in existingGroup.Children)
                {
                    if (child is ScaleTransform st && !st.IsFrozen)
                    {
                        st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                        st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                        st.ScaleX = 1.0;
                        st.ScaleY = 1.0;
                    }
                    else if (child is TranslateTransform tt && !tt.IsFrozen)
                    {
                        tt.BeginAnimation(TranslateTransform.YProperty, null);
                        tt.Y = 0.0;
                    }
                }
            }
            return;
        }

        var (scale, translate) = EnsureMutableTileTransforms(fe);
        IEasingFunction ease = bouncy ? SpringMedium : EaseOutCubic;

        var dur = TimeSpan.FromMilliseconds(durationMs);
        int fps = GetTargetAnimationFps();

        // 仅在缩放值实际变化时创建 Scale 动画：悬停态仅保留单个 TranslateY 时钟，动画负载降低 67%
        if (Math.Abs(scale.ScaleX - targetScale) > 0.001)
        {
            AnimateDouble(scale, ScaleTransform.ScaleXProperty, targetScale, dur, ease, desiredFrameRate: fps);
        }
        if (Math.Abs(scale.ScaleY - targetScale) > 0.001)
        {
            AnimateDouble(scale, ScaleTransform.ScaleYProperty, targetScale, dur, ease, desiredFrameRate: fps);
        }
        if (Math.Abs(translate.Y - targetOffsetY) > 0.01)
        {
            AnimateDouble(translate, TranslateTransform.YProperty, targetOffsetY, dur, ease, desiredFrameRate: fps);
        }
    }

    private void AnimateTileScale(FrameworkElement fe, double targetScale, int durationMs)
    {
        AnimateTileMotion(fe, targetScale, targetOffsetY: 0.0, durationMs: durationMs, bouncy: false);
    }

    private async void TriggerLaunchFeedback(FenceItemTileViewModel tile, FrameworkElement? fe)
    {
        tile.IsLaunching = true;
        PlayBadgeTwinkle();

        if (fe != null && !Motion.IsReduced)
        {
            var (scale, translate) = EnsureMutableTileTransforms(fe);

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            translate.Y = 0.0;

            int fps = GetTargetAnimationFps();
            var scaleHop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            scaleHop.KeyFrames.Add(new EasingDoubleKeyFrame(0.84, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55))));
            scaleHop.KeyFrames.Add(new EasingDoubleKeyFrame(1.22, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(165)), SpringBouncy));
            scaleHop.KeyFrames.Add(new EasingDoubleKeyFrame(0.96, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(265)), EaseInOutCubic));
            scaleHop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(350)), EaseOutCubic));
            Timeline.SetDesiredFrameRate(scaleHop, fps);

            var liftHop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            liftHop.KeyFrames.Add(new EasingDoubleKeyFrame(2.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55))));
            liftHop.KeyFrames.Add(new EasingDoubleKeyFrame(-12.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(165)), EaseOutCubic));
            liftHop.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(350)), LaunchBounce));
            Timeline.SetDesiredFrameRate(liftHop, fps);

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleHop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleHop);
            translate.BeginAnimation(TranslateTransform.YProperty, liftHop);
        }

        await Task.Delay(360);
        tile.IsLaunching = false;
    }

    private void OnItemMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidateItem == null || e.LeftButton != MouseButtonState.Pressed ||
            Data.Kind is not (FenceKind.Custom or FenceKind.FolderPortal))
            return;

        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - _itemDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _itemDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is FrameworkElement fe && fe.DataContext is FenceItemTileViewModel tile)
        {
            tile.IsPressed = false;
            AnimateTileScale(fe, 1.0, durationMs: 90);
        }

        var itemToDrag = _dragCandidateItem;
        _dragCandidateItem = null;
        _mouseDownTile = null;

        var dataObj = new DataObject();
        bool hasFileDrop = !itemToDrag.IsGroup &&
                           !string.IsNullOrWhiteSpace(itemToDrag.TargetPath) &&
                           (File.Exists(itemToDrag.TargetPath) || Directory.Exists(itemToDrag.TargetPath));
        if (hasFileDrop)
        {
            dataObj.SetFileDropList([itemToDrag.TargetPath]);
        }

        DragDropEffects allowedEffects;
        if (Data.Kind == FenceKind.Custom)
        {
            dataObj.SetData(InternalDragFormat, $"{Data.Id}|{itemToDrag.Id}");
            allowedEffects = DragDropEffects.Move | DragDropEffects.Copy;
        }
        else
        {
            if (!hasFileDrop)
                return;
            allowedEffects = DragDropEffects.Copy;
        }

        _isDraggingOutItem = true;
        try
        {
            DragDrop.DoDragDrop(this, dataObj, allowedEffects);
        }
        finally
        {
            _isDraggingOutItem = false;
        }
    }

    private void OnItemMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FenceItemTileViewModel tile)
            return;

        e.Handled = true;
        SelectTile(tile);
        ShowItemContextMenu(tile.Model);
    }

    private void LaunchItem(FenceItem item)
    {
        if (item.IsGroup)
        {
            EnterSubGroup(item);
            return;
        }

        if (Data.Kind == FenceKind.FolderPortal &&
            (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
        {
            if (item.IsDirectory)
            {
                EnterPortalSubfolder(item.DisplayName, item.TargetPath);
                return;
            }

            if (FolderPortalService.TryResolveDirectoryShortcut(item.TargetPath, out string resolvedDir))
            {
                EnterPortalSubfolder(item.DisplayName, resolvedDir);
                return;
            }
        }

        try
        {
            bool wasPeek = _isPeekTopmost;
            Win32Interop.OpenWithShell(item.TargetPath);
            if (wasPeek)
            {
                _manager.ExitPeekMode();
            }
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowAlert($"无法打开 \"{item.DisplayName}\"：\n{ex.Message}", "DeskCorral", isError: true);
        }
    }

    private void ShowItemContextMenu(FenceItem item)
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) =>
        {
            _isContextMenuOpen = true;
            ApplyVisualStyle(animate: true);
        };
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ApplyVisualStyle(animate: true);
        };

        if (item.IsGroup && Data.Kind == FenceKind.Custom)
        {
            var groupLoc = FenceItemHelper.FindItemLocation(Data.Items, item.Id);
            int groupLevel = groupLoc?.AncestorChain.Count ?? 0;

            var toggleItem = new MenuItem { Header = item.IsCollapsed ? "展开子围栏" : "折叠子围栏" };
            toggleItem.Click += (_, _) => ToggleSectionCollapsed(item);
            menu.Items.Add(toggleItem);

            var renameGroupItem = new MenuItem { Header = "重命名子围栏…" };
            renameGroupItem.Click += (_, _) =>
            {
                if (!item.HasCanvasBounds || _itemsView?.BeginSubFenceInlineRename(item.Id, deferFocus: true) != true)
                    PromptRenameItem(item);
            };
            menu.Items.Add(renameGroupItem);

            if (!item.HasCanvasBounds)
            {
                if (groupLevel + 1 < FenceItemHelper.MaxGroupDepth)
                {
                    var nestedItem = new MenuItem { Header = "在其中新建子围栏…" };
                    nestedItem.Click += (_, _) => PromptCreateSubGroup(parentGroup: item);
                    menu.Items.Add(nestedItem);
                }

                AddMoveIntoGroupMenu(menu, item, allowCreateNew: false);

                if (groupLevel > 0)
                {
                    var moveUpItem = new MenuItem { Header = "移出到上一级" };
                    moveUpItem.Click += (_, _) => MoveItemOutToParentLevel(item);
                    menu.Items.Add(moveUpItem);
                }
            }

            menu.Items.Add(new Separator());

            var ungroupItem = new MenuItem { Header = "解散子围栏（图标回到上一级）" };
            ungroupItem.Click += (_, _) =>
            {
                var loc = FenceItemHelper.FindItemLocation(Data.Items, item.Id);
                if (loc != null && FenceItemHelper.Ungroup(loc.Value.ParentList, item.Id))
                {
                    RefreshItems();
                    _manager.SaveLayout();
                    PlayMicroBounce(1.012, 180);
                }
            };
            menu.Items.Add(ungroupItem);

            var removeGroupItem = new MenuItem { Header = "移除子围栏（不删除原文件）" };
            removeGroupItem.Click += (_, _) => RemoveCustomItemWithConfirmation(item);
            menu.Items.Add(removeGroupItem);

            menu.IsOpen = true;
            return;
        }

        string? portalResolvedDir = null;
        bool isPortalDirEntry = Data.Kind == FenceKind.FolderPortal &&
                                (item.IsDirectory || FolderPortalService.TryResolveDirectoryShortcut(item.TargetPath, out portalResolvedDir));
        if (isPortalDirEntry)
        {
            string targetSubDir = item.IsDirectory ? item.TargetPath : (portalResolvedDir ?? item.TargetPath);
            var openInlineItem = new MenuItem { Header = "在围栏内打开" };
            openInlineItem.Click += (_, _) => EnterPortalSubfolder(item.DisplayName, targetSubDir);
            menu.Items.Add(openInlineItem);

            var openExplorerItem = new MenuItem { Header = "在新窗口中打开 (Explorer)" };
            openExplorerItem.Click += (_, _) =>
            {
                try
                {
                    Win32Interop.OpenWithShell(item.TargetPath);
                }
                catch (Exception ex)
                {
                    ConfirmDialog.ShowAlert($"无法打开 \"{item.DisplayName}\"：\n{ex.Message}", "DeskCorral", isError: true);
                }
            };
            menu.Items.Add(openExplorerItem);
        }
        else
        {
            var openItem = new MenuItem { Header = "打开" };
            openItem.Click += (_, _) => LaunchItem(item);
            menu.Items.Add(openItem);
        }

        bool isLocalPath = File.Exists(item.TargetPath) || Directory.Exists(item.TargetPath);
        if (isLocalPath)
        {
            var revealItem = new MenuItem { Header = "打开文件所在位置" };
            revealItem.Click += (_, _) => Win32Interop.RevealInExplorer(item.TargetPath);
            menu.Items.Add(revealItem);

            var copyPathItem = new MenuItem { Header = "复制完整路径" };
            copyPathItem.Click += (_, _) => TryCopyTextToClipboard(item.TargetPath);
            menu.Items.Add(copyPathItem);

            var propsItem = new MenuItem { Header = "属性…" };
            propsItem.Click += (_, _) => Win32Interop.ShowPropertiesDialog(item.TargetPath);
            menu.Items.Add(propsItem);
        }
        else if (FenceItemHelper.IsWebUrl(item.TargetPath))
        {
            var copyUrlItem = new MenuItem { Header = "复制链接" };
            copyUrlItem.Click += (_, _) => TryCopyTextToClipboard(item.TargetPath);
            menu.Items.Add(copyUrlItem);
        }

        if (Data.Kind == FenceKind.Custom)
        {
            menu.Items.Add(new Separator());

            // 移入子围栏 / 新建子围栏并移入
            AddMoveIntoGroupMenu(menu, item, allowCreateNew: true);

            if (FenceItemHelper.FindItemLocation(Data.Items, item.Id) is { AncestorChain.Count: > 0 })
            {
                var moveUpItem = new MenuItem { Header = "移出到上一级" };
                moveUpItem.Click += (_, _) => MoveItemOutToParentLevel(item);
                menu.Items.Add(moveUpItem);
            }

            var renameItem = new MenuItem { Header = "重命名显示名称…" };
            renameItem.Click += (_, _) => PromptRenameItem(item);
            menu.Items.Add(renameItem);

            var removeItem = new MenuItem { Header = "从围栏移除（不删除原文件）" };
            removeItem.Click += (_, _) => RemoveCustomItemWithConfirmation(item);
            menu.Items.Add(removeItem);
        }

        menu.IsOpen = true;
    }

    #endregion

    #region 外部拖放与跨围栏拖放

    private void ApplySortOption(FenceSortMode mode, bool descending)
    {
        if (Data.Kind == FenceKind.FolderPortal && mode == FenceSortMode.Manual)
            mode = FenceSortMode.Name;

        // 自定义围栏从自动排序切回手动时，以当前层视觉顺序作为新的手动排位，避免顺序“跳回”
        if (Data.Kind == FenceKind.Custom && mode == FenceSortMode.Manual && Data.SortMode != FenceSortMode.Manual)
        {
            MaterializeDisplayOrderAsManual();
        }

        bool prevWatchMetadata = Data.Kind == FenceKind.FolderPortal &&
                                 FolderPortalService.ShouldWatchMetadataChanges(Data.SortMode);
        Data.SortMode = mode;
        Data.SortDescending = mode != FenceSortMode.Manual && descending;
        if (Data.Kind == FenceKind.FolderPortal &&
            FolderPortalService.ShouldWatchMetadataChanges(Data.SortMode) != prevWatchMetadata)
        {
            SetupPortalWatcher();
        }
        RefreshItems();
        _manager.SaveLayout();
    }

    private static void TryCopyTextToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            // 剪贴板短暂被占用时静默忽略
        }
    }

    private bool IsSameFenceInternalDrag(IDataObject data, out string draggedItemId)
    {
        draggedItemId = string.Empty;
        if (Data.Kind != FenceKind.Custom ||
            !data.GetDataPresent(InternalDragFormat) ||
            data.GetData(InternalDragFormat) is not string payload)
        {
            return false;
        }

        var parts = payload.Split('|', 2);
        if (parts.Length == 2 && parts[0] == Data.Id)
        {
            draggedItemId = parts[1];
            return true;
        }
        return false;
    }

    private void ClearDropTargetHighlight()
    {
        if (_dropTargetTile != null)
        {
            _dropTargetTile.IsDropTarget = false;
            _dropTargetTile = null;
        }
        if (_dropTargetRow != null)
        {
            _dropTargetRow.IsDropTarget = false;
            _dropTargetRow = null;
        }
        foreach (var card in _canvasSubFences)
        {
            card.IsDropTarget = false;
        }
    }

    /// <summary>
    /// 拖放落点：命中的图标（可空）与所在行/画布子围栏；Section 为落点所属的内嵌子围栏（根目录为 null）。
    /// </summary>
    private (FenceItemTileViewModel? Tile, FenceItem? Section) HitTestDropTarget(DragEventArgs e)
    {
        if (_itemsView == null || Data.Kind != FenceKind.Custom) return (null, null);
        DependencyObject? hit = _itemsView.InputHitTest(e.GetPosition(_itemsView)) as DependencyObject;
        FenceItemTileViewModel? tile = null;
        while (hit != null && !ReferenceEquals(hit, _itemsView))
        {
            if (hit is FrameworkElement fe)
            {
                if (tile == null && fe.DataContext is FenceItemTileViewModel t)
                    tile = t;
                else if (fe.DataContext is FenceRowViewModel row)
                    return (tile, row.Group);
                else if (fe.DataContext is CanvasSubFenceViewModel canvasCard)
                    return (tile, canvasCard.Group);
            }
            hit = VisualTreeHelper.GetParent(hit);
        }
        return (tile, null);
    }

    private void HighlightSectionDropTarget(FenceItem? section)
    {
        foreach (var card in _canvasSubFences)
        {
            card.IsDropTarget = section != null && ReferenceEquals(card.Group, section);
        }

        if (section == null)
        {
            if (_dropTargetRow != null)
            {
                _dropTargetRow.IsDropTarget = false;
                _dropTargetRow = null;
            }
            return;
        }

        var header = _tileRows.FirstOrDefault(r => r.Kind == FenceLayoutRowKind.SectionHeader && ReferenceEquals(r.Group, section));
        if (ReferenceEquals(header, _dropTargetRow)) return;
        if (_dropTargetRow != null) _dropTargetRow.IsDropTarget = false;
        _dropTargetRow = header;
        if (_dropTargetRow != null) _dropTargetRow.IsDropTarget = true;
    }

    private void HighlightTileDropTarget(FenceItemTileViewModel? tile)
    {
        if (ReferenceEquals(_dropTargetTile, tile)) return;
        if (_dropTargetTile != null) _dropTargetTile.IsDropTarget = false;
        _dropTargetTile = tile;
        if (_dropTargetTile != null) _dropTargetTile.IsDropTarget = true;
    }

    /// <summary>同围栏拖动：落在图标上 → 排到该图标之前；落在分区空白/标题 → 移入该分区；落在根目录空白 → 移到根目录末尾。</summary>
    private bool CanDropInternal(string draggedId, FenceItemTileViewModel? tile, FenceItem? section)
    {
        bool searching = !string.IsNullOrWhiteSpace(_activeSearchQuery);
        if (tile != null)
        {
            if (searching) return false;
            var dst = FenceItemHelper.FindItemLocation(Data.Items, tile.Model.Id);
            var src = FenceItemHelper.FindItemLocation(Data.Items, draggedId);
            if (dst == null || src == null) return false;
            if (src.Value.Item.IsGroup)
            {
                return !dst.Value.AncestorChain.Any(a => a.HasCanvasBounds || string.Equals(a.Id, draggedId, StringComparison.Ordinal)) &&
                       dst.Value.AncestorChain.Count + FenceItemHelper.GetSubtreeGroupDepth(src.Value.Item) <= FenceItemHelper.MaxGroupDepth;
            }
            return true;
        }

        if (section != null)
            return FenceItemHelper.CanMoveIntoGroup(Data.Items, draggedId, section.Id);

        return !searching;
    }

    private bool ApplyInternalDrop(string draggedId, FenceItemTileViewModel? tile, FenceItem? section)
    {
        if (tile != null)
        {
            if (string.IsNullOrWhiteSpace(_activeSearchQuery) && Data.SortMode != FenceSortMode.Manual)
            {
                MaterializeDisplayOrderAsManual();
                Data.SortMode = FenceSortMode.Manual;
                Data.SortDescending = false;
            }
            return FenceItemHelper.MoveItemToPositionOf(Data.Items, draggedId, tile.Model.Id);
        }

        if (section != null)
        {
            if (!FenceItemHelper.MoveItemIntoGroup(Data.Items, draggedId, section.Id)) return false;
            section.IsCollapsed = false;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(_activeSearchQuery)) return false;
        var loc = FenceItemHelper.FindItemLocation(Data.Items, draggedId);
        if (loc == null) return false;
        if (loc.Value.AncestorChain.Count > 0)
            return FenceItemHelper.MoveItemToTargetLevel(Data.Items, draggedId, null);

        if (Data.SortMode != FenceSortMode.Manual)
        {
            MaterializeDisplayOrderAsManual();
            Data.SortMode = FenceSortMode.Manual;
            Data.SortDescending = false;
        }
        return FenceItemHelper.ReorderItem(Data.Items, draggedId, Data.Items.Count - 1);
    }

    private FenceItemTileViewModel? HitTestTileAtPoint(Point pt)
    {
        if (_itemsView == null) return null;
        DependencyObject? hit = _itemsView.InputHitTest(pt) as DependencyObject;
        while (hit != null && !ReferenceEquals(hit, _itemsView))
        {
            if (hit is FrameworkElement { DataContext: FenceItemTileViewModel tile })
                return tile;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    private int ResolveBreadcrumbDropLevel(DragEventArgs e)
    {
        if (_itemsView == null) return Math.Max(0, _currentGroupPathIds.Count - 1);
        var pt = e.GetPosition(_itemsView.BreadcrumbBarBorder);
        DependencyObject? hit = _itemsView.BreadcrumbBarBorder.InputHitTest(pt) as DependencyObject;
        while (hit != null && !ReferenceEquals(hit, _itemsView.BreadcrumbBarBorder))
        {
            if (hit is Button { Tag: int level })
                return Math.Clamp(level, 0, Math.Max(0, _currentGroupPathIds.Count - 1));
            hit = VisualTreeHelper.GetParent(hit);
        }
        return Math.Max(0, _currentGroupPathIds.Count - 1);
    }

    private void OnBreadcrumbDragOver(object sender, DragEventArgs e)
    {
        if (Data.Kind == FenceKind.Custom && _currentGroupPathIds.Count > 0 && IsSameFenceInternalDrag(e.Data, out _))
        {
            ClearDropTargetHighlight();
            _itemsView?.SetBreadcrumbDropHighlight(true);
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        _itemsView?.SetBreadcrumbDropHighlight(false);
        // FolderPortal 或外部 FileDrop 滑过面包屑区域时透传给窗口级拖放逻辑，不显示禁止图标
        if (Data.Kind != FenceKind.FolderPortal)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void OnBreadcrumbDragLeave(object sender, DragEventArgs e)
    {
        _itemsView?.SetBreadcrumbDropHighlight(false);
    }

    private void OnBreadcrumbDrop(object sender, DragEventArgs e)
    {
        _itemsView?.SetBreadcrumbDropHighlight(false);
        if (Data.Kind == FenceKind.FolderPortal || !IsSameFenceInternalDrag(e.Data, out string draggedId))
        {
            return;
        }

        _isDragHovering = false;
        ClearDropTargetHighlight();
        if (_itemsView != null)
        {
            _itemsView.DropOverlay.Visibility = Visibility.Collapsed;
        }
        ApplyVisualStyle(animate: true);
        e.Handled = true;

        if (_currentGroupPathIds.Count == 0)
            return;

        int targetLevel = ResolveBreadcrumbDropLevel(e);
        string? targetGroupId = targetLevel == 0 ? null : _currentGroupPathIds[targetLevel - 1];
        if (FenceItemHelper.MoveItemToTargetLevel(Data.Items, draggedId, targetGroupId))
        {
            RefreshItems();
            _manager.SaveLayout();
            PlayMicroBounce(1.012, 180);
        }
    }

    private string GetDefaultDropOverlayText()
    {
        if (Data.Kind == FenceKind.FolderPortal)
        {
            if (_portalNav.IsInSubfolder)
            {
                string folderName = Path.GetFileName(CurrentPortalDirectory);
                if (!string.IsNullOrWhiteSpace(folderName))
                    return $"松开以复制到 “{folderName}”";
            }
            return "松开以复制到此文件夹";
        }

        if (_currentGroupPathIds.Count > 0)
        {
            var (_, chain) = ResolveCurrentCustomLevel();
            if (chain.Count > 0)
                return $"松开以添加到子组 “{chain[^1].DisplayName}”";
        }
        return "松开以添加到此围栏";
    }

    private void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(FenceMemoView.ChecklistDragFormat))
            return;

        if (CanAcceptDrop(e.Data))
        {
            if ((IsEdgeDocked || Data.IsRolledUp) && !IsCurrentlyExpanded && !_isSuppressedByFullscreen)
            {
                _isPeeking = true;
                _outsidePollCount = 0;
                ApplyCollapseOrDockVisualState(isExpanded: true, animate: true);
                RefreshInteractionState();
                _peekCollapsePollTimer.Start();
            }

            bool isInternalReorder = IsSameFenceInternalDrag(e.Data, out _);
            _isDragHovering = true;
            ApplyVisualStyle(animate: true);
            if (_itemsView != null && !isInternalReorder)
            {
                _itemsView.DropOverlayText.Text = GetDefaultDropOverlayText();
                _itemsView.DropOverlay.Visibility = Visibility.Visible;
            }
            else if (_memoView != null && Data.Kind == FenceKind.Memo)
            {
                bool hasImages = e.Data.GetDataPresent(DataFormats.FileDrop) &&
                                 e.Data.GetData(DataFormats.FileDrop) is string[] dropFiles &&
                                 dropFiles.Any(MemoAttachmentService.IsSupportedImageFile);
                _memoView.ShowDropOverlay(true, hasImages
                    ? "松手将图片贴入备忘录（不改动原图）"
                    : (Data.MemoMode == MemoMode.Checklist ? "松手导入为待办事项" : "松手追加内容到备忘录"));
            }
            e.Effects = e.Data.GetDataPresent(InternalDragFormat) ? DragDropEffects.Move : DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(FenceMemoView.ChecklistDragFormat))
            return;

        if (IsSameFenceInternalDrag(e.Data, out string draggedId))
        {
            var (target, section) = HitTestDropTarget(e);
            if (target != null && string.Equals(target.Model.Id, draggedId, StringComparison.Ordinal))
                target = null;
            if (section != null && string.Equals(section.Id, draggedId, StringComparison.Ordinal))
                section = FenceItemHelper.FindItemLocation(Data.Items, draggedId)?.AncestorChain.LastOrDefault();

            if (CanDropInternal(draggedId, target, section))
            {
                HighlightTileDropTarget(target);
                HighlightSectionDropTarget(target == null ? section : null);
                e.Effects = DragDropEffects.Move;
            }
            else
            {
                ClearDropTargetHighlight();
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
            return;
        }

        if (!CanAcceptDrop(e.Data))
        {
            ClearDropTargetHighlight();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        // 外部文件、网址或跨围栏拖放时，悬停在内嵌子围栏上直接高亮其标题，松手放入其中
        if (Data.Kind == FenceKind.Custom)
        {
            var (_, hoverSection) = HitTestDropTarget(e);
            if (hoverSection is { HasCanvasBounds: true } &&
                e.Data.GetDataPresent(InternalDragFormat) &&
                e.Data.GetData(InternalDragFormat) is string crossPayload)
            {
                var parts = crossPayload.Split('|', 2);
                if (parts.Length == 2 && _manager.IsCustomItemGroup(parts[0], parts[1]))
                {
                    ClearDropTargetHighlight();
                    if (_itemsView != null) _itemsView.DropOverlay.Visibility = Visibility.Collapsed;
                    e.Effects = DragDropEffects.None;
                    e.Handled = true;
                    return;
                }
            }

            HighlightTileDropTarget(null);
            HighlightSectionDropTarget(hoverSection);

            if (_itemsView != null)
            {
                if (hoverSection != null)
                {
                    _itemsView.DropOverlay.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _itemsView.DropOverlayText.Text = GetDefaultDropOverlayText();
                    _itemsView.DropOverlay.Visibility = Visibility.Visible;
                }
            }
        }
        else
        {
            ClearDropTargetHighlight();
        }

        e.Effects = e.Data.GetDataPresent(InternalDragFormat) ? DragDropEffects.Move : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnWindowDragLeave(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(FenceMemoView.ChecklistDragFormat))
            return;

        _isDragHovering = false;
        ClearDropTargetHighlight();
        if (_itemsView != null)
        {
            _itemsView.DropOverlay.Visibility = Visibility.Collapsed;
            _itemsView.SetBreadcrumbDropHighlight(false);
        }
        _memoView?.ShowDropOverlay(false);
        ApplyVisualStyle(animate: true);
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(FenceMemoView.ChecklistDragFormat))
            return;

        _isDragHovering = false;
        ClearDropTargetHighlight();
        if (_itemsView != null)
        {
            _itemsView.DropOverlay.Visibility = Visibility.Collapsed;
            _itemsView.SetBreadcrumbDropHighlight(false);
        }
        _memoView?.ShowDropOverlay(false);
        ApplyVisualStyle(animate: true);
        e.Handled = true;

        if (Data.Kind == FenceKind.Memo)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] memoPaths)
            {
                var imagePaths = memoPaths.Where(MemoAttachmentService.IsSupportedImageFile).ToArray();
                if (imagePaths.Length > 0)
                {
                    var (added, skipped) = MemoAttachmentService.SaveImageFiles(
                        _manager.Storage.ConfigDirectory, Data.Id, imagePaths);
                    if (added.Count > 0)
                    {
                        AddMemoImageAttachments(added);
                    }
                    if (skipped.Count > 0)
                    {
                        ConfirmDialog.ShowAlert($"以下图片超过 10 MB 或无法读取：{string.Join("、", skipped)}", "贴图提示", owner: this);
                    }
                }

                string imported = MemoHelper.ReadDroppedTextFiles(memoPaths);
                if (!string.IsNullOrWhiteSpace(imported))
                {
                    AppendDroppedContentToMemo(imported);
                }
            }
            else if (e.Data.GetDataPresent(DataFormats.UnicodeText) &&
                     e.Data.GetData(DataFormats.UnicodeText) is string droppedText)
            {
                AppendDroppedContentToMemo(droppedText);
            }
            return;
        }

        var (hitTile, hitSection) = HitTestDropTarget(e);

        // 1. 跨围栏移动、拖入子围栏或拖拽重排（可跨分区）
        if (Data.Kind == FenceKind.Custom &&
            e.Data.GetDataPresent(InternalDragFormat) &&
            e.Data.GetData(InternalDragFormat) is string payload)
        {
            var parts = payload.Split('|', 2);
            if (parts.Length == 2 && parts[0] != Data.Id)
            {
                var targetGroupPath = new List<string>();
                if (hitSection != null &&
                    FenceItemHelper.FindItemLocation(Data.Items, hitSection.Id) is { } sectionLoc)
                {
                    targetGroupPath.AddRange(sectionLoc.AncestorChain.Select(a => a.Id));
                    targetGroupPath.Add(hitSection.Id);
                }

                if (_manager.MoveItemBetweenFences(parts[0], parts[1], Data.Id, targetGroupPath))
                {
                    PlayMicroBounce(1.018, 240);
                    PlayBadgeTwinkle();
                }
                return;
            }
            if (parts.Length == 2 && parts[0] == Data.Id)
            {
                string draggedId = parts[1];
                if (hitTile != null && string.Equals(hitTile.Model.Id, draggedId, StringComparison.Ordinal))
                    return;
                if (hitSection != null && string.Equals(hitSection.Id, draggedId, StringComparison.Ordinal))
                    return;

                if (CanDropInternal(draggedId, hitTile, hitSection) &&
                    ApplyInternalDrop(draggedId, hitTile, hitSection))
                {
                    RefreshItems();
                    _manager.SaveLayout();
                    PlayMicroBounce(1.012, 190);
                }
                return;
            }
        }

        // 2. 外部文件/文件夹拖放
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            if (Data.Kind == FenceKind.Custom)
            {
                var targetList = ResolveDropTargetCustomList(hitSection);
                AddExternalPathsToCustomList(paths, targetList);
            }
            else if (Data.Kind == FenceKind.FolderPortal)
            {
                CopyFilesToPortalFolder(paths);
            }
            PlayMicroBounce(1.018, 240);
            PlayBadgeTwinkle();
            return;
        }

        // 3. 浏览器网址拖放到自定义围栏
        if (Data.Kind == FenceKind.Custom &&
            e.Data.GetDataPresent(DataFormats.UnicodeText) &&
            e.Data.GetData(DataFormats.UnicodeText) is string text)
        {
            string trimmed = text.Trim();
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                var targetList = ResolveDropTargetCustomList(hitSection);
                if (!FenceItemHelper.ContainsPath(targetList, trimmed, recursive: false))
                {
                    targetList.Add(new FenceItem
                    {
                        DisplayName = uri.Host,
                        TargetPath = trimmed,
                        IsDirectory = false
                    });
                    RefreshItems();
                    _manager.SaveLayout();
                }
            }
        }
    }

    private List<FenceItem> ResolveDropTargetCustomList(FenceItem? section)
    {
        if (section is { IsGroup: true })
        {
            section.IsCollapsed = false;
            return section.Children ??= [];
        }
        return Data.Items;
    }

    private bool CanAcceptDrop(IDataObject data)
    {
        if (Data.Kind is FenceKind.Clock or FenceKind.Agenda)
            return false;
        if (Data.Kind == FenceKind.Memo)
        {
            if (data.GetDataPresent(FenceMemoView.ChecklistDragFormat))
                return false;
            if (data.GetDataPresent(DataFormats.FileDrop) &&
                data.GetData(DataFormats.FileDrop) is string[] files)
            {
                return files.Any(f => MemoHelper.IsSupportedTextFile(f) || MemoAttachmentService.IsSupportedImageFile(f));
            }
            if (data.GetDataPresent(DataFormats.UnicodeText))
            {
                string? text = data.GetData(DataFormats.UnicodeText) as string;
                return !string.IsNullOrWhiteSpace(text);
            }
            return false;
        }
        if (data.GetDataPresent(InternalDragFormat))
            return Data.Kind == FenceKind.Custom;
        if (data.GetDataPresent(DataFormats.FileDrop))
            return !(Data.Kind == FenceKind.FolderPortal && _isDraggingOutItem);
        if (Data.Kind == FenceKind.Custom && data.GetDataPresent(DataFormats.UnicodeText))
        {
            string? text = data.GetData(DataFormats.UnicodeText) as string;
            return !string.IsNullOrWhiteSpace(text) &&
                   (text.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    text.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }

    private void AddExternalPathsToCustomList(string[] paths, List<FenceItem> targetList)
    {
        bool changed = false;
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            bool isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) continue;

            if (FenceItemHelper.ContainsPath(targetList, path, recursive: false))
                continue;

            string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name)) name = path;

            targetList.Add(new FenceItem
            {
                DisplayName = FolderPortalService.GetFriendlyDisplayName(name, isDir),
                TargetPath = path,
                IsDirectory = isDir
            });
            changed = true;
        }

        if (changed)
        {
            RefreshItems();
            _manager.SaveLayout();
        }
    }

    private async void CopyFilesToPortalFolder(string[] paths)
    {
        string? portalPath = CurrentPortalDirectory;
        if (string.IsNullOrWhiteSpace(portalPath))
            return;

        try
        {
            var (portalExists, skippedDirs, failedFiles) = await Task.Run(() =>
            {
                if (!Directory.Exists(portalPath))
                    return (false, 0, 0);

                int dirSkipped = 0;
                int fileFailed = 0;
                foreach (string src in paths)
                {
                    try
                    {
                        if (Directory.Exists(src))
                        {
                            dirSkipped++;
                            continue;
                        }
                        if (!File.Exists(src)) continue;

                        string? srcDir = Path.GetDirectoryName(src);
                        if (srcDir != null && srcDir.Equals(portalPath, StringComparison.OrdinalIgnoreCase))
                            continue;

                        string dest = GetNonConflictingPath(portalPath, Path.GetFileName(src));
                        File.Copy(src, dest, overwrite: false);
                    }
                    catch
                    {
                        fileFailed++;
                    }
                }
                return (true, dirSkipped, fileFailed);
            });

            if (!portalExists || _allowClose || !IsLoaded) return;
            RefreshItems();

            if (skippedDirs > 0 || failedFiles > 0)
            {
                var notes = new List<string>();
                if (skippedDirs > 0) notes.Add($"已跳过 {skippedDirs} 个文件夹（传送门拖放暂仅支持复制单个或多个文件）。");
                if (failedFiles > 0) notes.Add($"{failedFiles} 个文件因权限不足或正在被占用未能复制。");
                ConfirmDialog.ShowAlert(string.Join("\n", notes), "文件复制提示", isError: failedFiles > 0);
            }
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭或应用退出时安全忽略
        }
        catch
        {
            // 防止 async void 未捕获异常崩溃主进程
        }
    }

    private static string GetNonConflictingPath(string folder, string fileName)
    {
        string candidate = Path.Combine(folder, fileName);
        if (!File.Exists(candidate)) return candidate;

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        int index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(folder, $"{stem} ({index++}){ext}");
        }
        return candidate;
    }

    #endregion

    #region 围栏右键菜单与个性化定制

    private void ShowFenceContextMenu()
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) =>
        {
            _isContextMenuOpen = true;
            ApplyVisualStyle(animate: true);
        };
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ApplyVisualStyle(animate: true);
        };

        if (Data.Kind == FenceKind.Clock)
        {
            var use24HourItem = new MenuItem { Header = "24 小时制", IsChecked = Data.ClockUse24Hour };
            use24HourItem.Click += (_, _) =>
            {
                Data.ClockUse24Hour = !Data.ClockUse24Hour;
                UpdateClockDisplay(force: true);
                _manager.SaveLayout();
            };
            menu.Items.Add(use24HourItem);

            var showSecondsItem = new MenuItem { Header = "显示秒数", IsChecked = Data.ClockShowSeconds };
            showSecondsItem.Click += (_, _) =>
            {
                Data.ClockShowSeconds = !Data.ClockShowSeconds;
                UpdateClockTimerInterval();
                UpdateClockDisplay(force: true);
                _manager.SaveLayout();
            };
            menu.Items.Add(showSecondsItem);

            var showLunarItem = new MenuItem { Header = "显示农历干支", IsChecked = Data.ClockShowLunarDate };
            showLunarItem.Click += (_, _) =>
            {
                Data.ClockShowLunarDate = !Data.ClockShowLunarDate;
                UpdateClockDisplay(force: true);
                _manager.SaveLayout();
            };
            menu.Items.Add(showLunarItem);

            var pureBlackItem = new MenuItem { Header = "纯黑高对比卡片风格", IsChecked = Data.ClockPureBlackCard };
            pureBlackItem.Click += (_, _) =>
            {
                Data.ClockPureBlackCard = !Data.ClockPureBlackCard;
                ApplyVisualStyle(animate: true);
                _manager.SaveLayout();
            };
            menu.Items.Add(pureBlackItem);

            menu.Items.Add(new Separator());
        }
        else
        {
            var renameItem = new MenuItem { Header = Data.Kind == FenceKind.Memo ? "重命名备忘录" : "重命名围栏" };
            renameItem.Click += (_, _) => BeginInlineRename();
            menu.Items.Add(renameItem);

            if (Data.Kind == FenceKind.Agenda)
            {
                AddAgendaMenuItems(menu);
            }

            if (Data.Kind == FenceKind.Memo)
            {
                var switchModeItem = new MenuItem
                {
                    Header = Data.MemoMode == MemoMode.Checklist ? "切换为纯文本便签" : "切换为待办清单"
                };
                switchModeItem.Click += (_, _) => ToggleMemoMode();
                menu.Items.Add(switchModeItem);

                var memoSearchItem = new MenuItem { Header = "备忘录内搜索 (Ctrl+F)" };
                memoSearchItem.Click += (_, _) => ToggleMemoSearchBar(true);
                menu.Items.Add(memoSearchItem);

                if (Data.MemoMode == MemoMode.PlainText)
                {
                    var insertTsItem = new MenuItem { Header = "插入当前时间 (Ctrl+Shift+T)" };
                    insertTsItem.Click += (_, _) => InsertMemoTimestamp();
                    menu.Items.Add(insertTsItem);

                    if (!string.IsNullOrEmpty(Data.MemoText))
                    {
                        var clearTextItem = new MenuItem { Header = "清空便签内容…" };
                        clearTextItem.Click += (_, _) => ClearMemoPlainTextWithConfirm();
                        menu.Items.Add(clearTextItem);
                    }
                }
                else
                {
                    var autoSortItem = new MenuItem
                    {
                        Header = "已完成自动沉底",
                        IsCheckable = true,
                        IsChecked = Data.MemoAutoSortCompletedToBottom
                    };
                    autoSortItem.Click += (_, _) =>
                    {
                        Data.MemoAutoSortCompletedToBottom = !Data.MemoAutoSortCompletedToBottom;
                        RebuildMemoChecklistViewModels();
                        _manager.SaveLayout();
                    };
                    menu.Items.Add(autoSortItem);

                    var hideDoneItem = new MenuItem
                    {
                        Header = "隐藏已完成待办",
                        IsCheckable = true,
                        IsChecked = Data.MemoHideCompleted
                    };
                    hideDoneItem.Click += (_, _) =>
                    {
                        Data.MemoHideCompleted = !Data.MemoHideCompleted;
                        RebuildMemoChecklistViewModels();
                        _manager.SaveLayout();
                    };
                    menu.Items.Add(hideDoneItem);

                    if (Data.MemoChecklist.Count > 0)
                    {
                        var batchMenu = new MenuItem { Header = "批量操作" };
                        if (Data.MemoChecklist.Any(i => !i.IsCompleted))
                        {
                            var completeAll = new MenuItem { Header = "全部标记完成" };
                            completeAll.Click += (_, _) => SetAllChecklistCompleted(true);
                            batchMenu.Items.Add(completeAll);
                        }
                        if (Data.MemoChecklist.Any(i => i.IsCompleted))
                        {
                            var uncheckAll = new MenuItem { Header = "全部重置为未完成" };
                            uncheckAll.Click += (_, _) => SetAllChecklistCompleted(false);
                            batchMenu.Items.Add(uncheckAll);

                            var clearDoneItem = new MenuItem { Header = "清理已完成待办" };
                            clearDoneItem.Click += (_, _) => ClearCompletedChecklistItems();
                            batchMenu.Items.Add(clearDoneItem);
                        }
                        if (batchMenu.Items.Count > 0)
                        {
                            menu.Items.Add(batchMenu);
                        }
                    }
                }

                var exportMenu = new MenuItem { Header = "复制与导出" };
                var copyPlain = new MenuItem { Header = "复制为纯文本" };
                copyPlain.Click += (_, _) => CopyMemoContent(asMarkdown: false);
                exportMenu.Items.Add(copyPlain);

                var copyMd = new MenuItem { Header = "复制为 Markdown" };
                copyMd.Click += (_, _) => CopyMemoContent(asMarkdown: true);
                exportMenu.Items.Add(copyMd);

                exportMenu.Items.Add(new Separator());

                var exportTxt = new MenuItem { Header = "导出为 .txt 文件…" };
                exportTxt.Click += (_, _) => ExportMemoToFile(asMarkdown: false);
                exportMenu.Items.Add(exportTxt);

                var exportMd = new MenuItem { Header = "导出为 .md 文件…" };
                exportMd.Click += (_, _) => ExportMemoToFile(asMarkdown: true);
                exportMenu.Items.Add(exportMd);

                menu.Items.Add(exportMenu);
            }

            var collapseDockMenu = new MenuItem { Header = "折叠与贴边" };
            var rollupItem = new MenuItem
            {
                Header = Data.IsRolledUp ? "取消卷帘折叠" : "卷帘折叠 (Roll-up)",
                IsChecked = Data.IsRolledUp
            };
            rollupItem.Click += (_, _) => ToggleRollUp();
            collapseDockMenu.Items.Add(rollupItem);

            var upwardItem = new MenuItem
            {
                Header = "固定底栏向上展开",
                IsChecked = Data.RollUpUpward
            };
            upwardItem.Click += (_, _) =>
            {
                Data.RollUpUpward = !Data.RollUpUpward;
                if (Data.IsRolledUp && !IsCurrentlyExpanded && !IsEdgeDocked)
                {
                    ApplyCollapseOrDockVisualState(isExpanded: false, animate: true);
                }
                _manager.SaveLayout();
            };
            collapseDockMenu.Items.Add(upwardItem);

            collapseDockMenu.Items.Add(new Separator());

            var dockLeftItem = new MenuItem
            {
                Header = "停靠到屏幕左边缘",
                IsChecked = Data.DockEdge == FenceDockEdge.Left
            };
            dockLeftItem.Click += (_, _) => SetDockEdgeFromMenu(
                Data.DockEdge == FenceDockEdge.Left ? FenceDockEdge.None : FenceDockEdge.Left,
                resetPinned: true);
            collapseDockMenu.Items.Add(dockLeftItem);

            var dockRightItem = new MenuItem
            {
                Header = "停靠到屏幕右边缘",
                IsChecked = Data.DockEdge == FenceDockEdge.Right
            };
            dockRightItem.Click += (_, _) => SetDockEdgeFromMenu(
                Data.DockEdge == FenceDockEdge.Right ? FenceDockEdge.None : FenceDockEdge.Right,
                resetPinned: true);
            collapseDockMenu.Items.Add(dockRightItem);

            var dockTopItem = new MenuItem
            {
                Header = "停靠到屏幕上边缘",
                IsChecked = Data.DockEdge == FenceDockEdge.Top
            };
            dockTopItem.Click += (_, _) => SetDockEdgeFromMenu(
                Data.DockEdge == FenceDockEdge.Top ? FenceDockEdge.None : FenceDockEdge.Top,
                resetPinned: true);
            collapseDockMenu.Items.Add(dockTopItem);

            if (Data.DockEdge != FenceDockEdge.None)
            {
                var undockItem = new MenuItem { Header = "取消边缘贴边（恢复桌面围栏）" };
                undockItem.Click += (_, _) => SetDockEdgeFromMenu(FenceDockEdge.None, resetPinned: true);
                collapseDockMenu.Items.Add(undockItem);
            }

            menu.Items.Add(collapseDockMenu);
        }

        var autoArrangeItem = new MenuItem { Header = "自动排布所有围栏" };
        autoArrangeItem.Click += (_, _) => _manager.AutoArrangeFences();
        menu.Items.Add(autoArrangeItem);

        var quickSearchItem = new MenuItem { Header = "跨围栏全局快搜…" };
        quickSearchItem.Click += (_, _) => _manager.OpenQuickSearch();
        menu.Items.Add(quickSearchItem);

        var privacyModeItem = new MenuItem
        {
            Header = "隐私遮罩模式（投屏防窥）",
            IsCheckable = true,
            IsChecked = _manager.Settings.PrivacyModeEnabled
        };
        privacyModeItem.Click += (_, _) => _manager.TogglePrivacyMode();
        menu.Items.Add(privacyModeItem);

        var lockItem = new MenuItem { Header = Data.IsLocked ? "解锁位置与大小" : "锁定位置与大小" };
        lockItem.Click += (_, _) =>
        {
            Data.IsLocked = !Data.IsLocked;
            RefreshInteractionState();
            _manager.SaveLayout();
        };
        menu.Items.Add(lockItem);

        if (Data.Kind == FenceKind.Custom)
        {
            var (_, chain) = ResolveCurrentCustomLevel();
            if (chain.Count < FenceItemHelper.MaxGroupDepth)
            {
                var newSubGroupItem = new MenuItem
                {
                    Header = chain.Count > 0 ? "在当前子组内新建子组…" : "新建子组…"
                };
                newSubGroupItem.Click += (_, _) => PromptCreateSubGroup();
                menu.Items.Add(newSubGroupItem);
            }

            if (chain.Count > 0)
            {
                var backToParentItem = new MenuItem { Header = "返回上一级" };
                backToParentItem.Click += (_, _) => NavigateUpOneLevel();
                menu.Items.Add(backToParentItem);
            }
        }

        if (Data.Kind is FenceKind.Custom or FenceKind.FolderPortal)
        {
            var searchMenuItem = new MenuItem { Header = "围栏内搜索 (Ctrl+F)" };
            searchMenuItem.Click += (_, _) => ToggleSearchBar(true);
            menu.Items.Add(searchMenuItem);

            var sortMenu = new MenuItem { Header = "排序方式" };
            var effectiveMode = Data.Kind == FenceKind.FolderPortal && Data.SortMode == FenceSortMode.Manual
                ? FenceSortMode.Name
                : Data.SortMode;

            if (Data.Kind == FenceKind.Custom)
            {
                var manualSort = new MenuItem { Header = "手动排序（支持拖拽调序）", IsChecked = effectiveMode == FenceSortMode.Manual };
                manualSort.Click += (_, _) => ApplySortOption(FenceSortMode.Manual, descending: false);
                sortMenu.Items.Add(manualSort);
            }

            (string Label, FenceSortMode Mode)[] sortModes =
            [
                ("按名称", FenceSortMode.Name),
                ("按修改时间", FenceSortMode.ModifiedDate),
                ("按文件类型", FenceSortMode.Extension),
                ("按文件大小", FenceSortMode.Size)
            ];

            foreach (var (label, mode) in sortModes)
            {
                var mi = new MenuItem { Header = label, IsChecked = effectiveMode == mode };
                mi.Click += (_, _) =>
                {
                    // 首次切到“按修改时间”默认最新优先（降序），其余维度默认升序
                    bool defaultDesc = mode == FenceSortMode.ModifiedDate;
                    bool nextDesc = effectiveMode == mode ? Data.SortDescending : defaultDesc;
                    ApplySortOption(mode, nextDesc);
                };
                sortMenu.Items.Add(mi);
            }

            if (effectiveMode != FenceSortMode.Manual)
            {
                sortMenu.Items.Add(new Separator());
                var ascItem = new MenuItem { Header = "升序 (A→Z / 旧→新)", IsChecked = !Data.SortDescending };
                ascItem.Click += (_, _) => ApplySortOption(effectiveMode, descending: false);
                sortMenu.Items.Add(ascItem);

                var descItem = new MenuItem { Header = "降序 (Z→A / 新→旧)", IsChecked = Data.SortDescending };
                descItem.Click += (_, _) => ApplySortOption(effectiveMode, descending: true);
                sortMenu.Items.Add(descItem);
            }

            menu.Items.Add(sortMenu);
        }

        if (Data.Kind == FenceKind.Custom && _totalMissingEntriesCount > 0)
        {
            var cleanMissingItem = new MenuItem { Header = $"清理失效条目 ({_totalMissingEntriesCount})" };
            cleanMissingItem.Click += (_, _) =>
            {
                int removed = FenceItemHelper.RemoveMissingItems(Data.Items);
                if (removed > 0)
                {
                    RefreshItems();
                    _manager.SaveLayout();
                }
            };
            menu.Items.Add(cleanMissingItem);
        }
        else if (Data.Kind == FenceKind.FolderPortal)
        {
            var showHiddenItem = new MenuItem { Header = "显示隐藏文件", IsChecked = Data.PortalShowHiddenFiles };
            showHiddenItem.Click += (_, _) =>
            {
                Data.PortalShowHiddenFiles = !Data.PortalShowHiddenFiles;
                RefreshItems();
                _manager.SaveLayout();
            };
            menu.Items.Add(showHiddenItem);

            if (_portalNav.IsInSubfolder)
            {
                var backItem = new MenuItem { Header = "返回上一级文件夹" };
                backItem.Click += (_, _) => NavigateUpOneLevel();
                menu.Items.Add(backItem);
            }

            var openFolderItem = new MenuItem { Header = _portalNav.IsInSubfolder ? "打开当前浏览文件夹" : "打开映射文件夹" };
            openFolderItem.Click += (_, _) =>
            {
                string dir = CurrentPortalDirectory;
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    Win32Interop.OpenWithShell(dir);
            };
            menu.Items.Add(openFolderItem);

            var refreshItem = new MenuItem { Header = "刷新文件夹内容" };
            refreshItem.Click += (_, _) => RefreshItems();
            menu.Items.Add(refreshItem);
        }

        menu.Items.Add(new Separator());

        // 配色预设子菜单（浅色磨砂 + 深色磨砂共 14 套，自带色块预览与一键同步全部围栏）
        var colorMenu = new MenuItem { Header = "底色与主题" };
        bool addedDarkSeparator = false;
        foreach (var preset in FencePalette.Presets)
        {
            if (!preset.IsLight && !addedDarkSeparator)
            {
                colorMenu.Items.Add(new Separator());
                addedDarkSeparator = true;
            }

            bool isCurrentPalette = !(Data.Kind == FenceKind.Clock && Data.ClockPureBlackCard) &&
                                    string.Equals(Data.TintColor, preset.TintHex, StringComparison.OrdinalIgnoreCase);

            var swatch = new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                Background = preset.TintBrush,
                BorderBrush = preset.IsLight ? FencePalette.LightSwatchBorderBrush : FencePalette.DarkSwatchBorderBrush,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            var headerPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            headerPanel.Children.Add(swatch);
            headerPanel.Children.Add(new TextBlock { Text = preset.Name, VerticalAlignment = VerticalAlignment.Center });

            var item = new MenuItem { Header = headerPanel, IsChecked = isCurrentPalette };
            item.Click += (_, _) =>
            {
                if (Data.Kind == FenceKind.Clock)
                    Data.ClockPureBlackCard = false;
                Data.TintColor = preset.TintHex;
                Data.HeaderColor = preset.HeaderHex;
                ApplyVisualStyle(animate: true);
                _manager.SaveLayout();
            };
            colorMenu.Items.Add(item);
        }

        if (!(Data.Kind == FenceKind.Clock && Data.ClockPureBlackCard))
        {
            colorMenu.Items.Add(new Separator());
            var applyAllColorItem = new MenuItem { Header = "将此配色与透明度应用到全部围栏" };
            applyAllColorItem.Click += (_, _) =>
                _manager.ApplyAppearanceToAllFences(Data.TintColor, Data.HeaderColor, Data.BackgroundOpacity, persistAsDefault: true);
            colorMenu.Items.Add(applyAllColorItem);
        }
        menu.Items.Add(colorMenu);

        // 背景不透明度预设子菜单（毛玻璃最低档也保留磨砂雾面，100% 为实色）
        var opacityMenu = new MenuItem { Header = "背景不透明度" };
        foreach (var op in FencePalette.OpacityPresets)
        {
            bool isCurrentOpacity = !(Data.Kind == FenceKind.Clock && Data.ClockPureBlackCard) &&
                                    Math.Abs(Data.BackgroundOpacity - op.Value) < 0.05;
            var item = new MenuItem { Header = op.Label, IsChecked = isCurrentOpacity };
            item.Click += (_, _) =>
            {
                if (Data.Kind == FenceKind.Clock)
                    Data.ClockPureBlackCard = false;
                Data.BackgroundOpacity = op.Value;
                ApplyVisualStyle(animate: true);
                _manager.SaveLayout();
            };
            opacityMenu.Items.Add(item);
        }
        menu.Items.Add(opacityMenu);

        if (Data.Kind == FenceKind.Memo)
        {
            var fontMenu = new MenuItem { Header = "文字大小" };
            (string Label, double Size)[] fontSizes =
            [
                ("紧凑 (12px)", 12.0),
                ("标准 (13.5px)", 13.5),
                ("舒适 (15.5px)", 15.5),
                ("大号 (18px)", 18.0)
            ];
            foreach (var fs in fontSizes)
            {
                var item = new MenuItem { Header = fs.Label, IsChecked = Math.Abs(Data.MemoFontSize - fs.Size) < 0.4 };
                item.Click += (_, _) => ApplyMemoFontSize(fs.Size, persist: true);
                fontMenu.Items.Add(item);
            }
            menu.Items.Add(fontMenu);
        }
        else if (Data.Kind is FenceKind.Custom or FenceKind.FolderPortal)
        {
            // 图标大小预设子菜单
            var sizeMenu = new MenuItem { Header = "图标大小" };
            (string Label, int Size)[] sizes =
            [
                ("小 (32px)", 32),
                ("中 (40px)", 40),
                ("大 (48px)", 48),
                ("超大 (64px)", 64)
            ];
            foreach (var s in sizes)
            {
                var item = new MenuItem { Header = s.Label, IsChecked = Data.IconSize == s.Size };
                item.Click += (_, _) =>
                {
                    Data.IconSize = s.Size;
                    RefreshItems();
                    _manager.SaveLayout();
                };
                sizeMenu.Items.Add(item);
            }
            menu.Items.Add(sizeMenu);
        }

        menu.Items.Add(new Separator());

        var newFenceItem = new MenuItem { Header = "新建自定义围栏…" };
        newFenceItem.Click += (_, _) => _manager.PromptCreateCustomFence();
        menu.Items.Add(newFenceItem);

        var newPortalItem = new MenuItem { Header = "新建文件夹传送门…" };
        newPortalItem.Click += (_, _) => _manager.PromptCreateFolderPortal();
        menu.Items.Add(newPortalItem);

        var newClockItem = new MenuItem { Header = "新建桌面时钟" };
        newClockItem.Click += (_, _) => _manager.CreateClockFence();
        menu.Items.Add(newClockItem);

        var newMemoItem = new MenuItem { Header = "新建备忘录" };
        newMemoItem.Click += (_, _) => _manager.CreateMemoFence();
        menu.Items.Add(newMemoItem);

        var newAgendaItem = new MenuItem { Header = "新建日程围栏（Google 日历）" };
        newAgendaItem.Click += (_, _) => _manager.CreateAgendaFence();
        menu.Items.Add(newAgendaItem);

        var settingsItem = new MenuItem { Header = "设置与自动归类规则…" };
        settingsItem.Click += (_, _) => _manager.OpenSettingsWindow();
        menu.Items.Add(settingsItem);

        menu.Items.Add(new Separator());

        string deleteLabel = Data.Kind switch
        {
            FenceKind.Clock => "删除此桌面时钟",
            FenceKind.Memo => "删除此备忘录",
            FenceKind.Agenda => "删除此日程围栏",
            _ => "删除此围栏"
        };
        var deleteItem = new MenuItem { Header = deleteLabel };
        deleteItem.Click += (_, _) =>
        {
            string tip = Data.Kind switch
            {
                FenceKind.FolderPortal => $"确定删除文件夹传送门 \"{Data.Title}\" 吗？\n（仅移除桌面围栏，绝不会删除本地文件夹中的任何文件）",
                FenceKind.Clock => $"确定删除桌面时钟 \"{Data.Title}\" 吗？",
                FenceKind.Memo => $"确定删除备忘录 \"{Data.Title}\" 吗？\n（其中的备忘与待办内容将被一并清除）",
                FenceKind.Agenda => $"确定删除日程围栏 \"{Data.Title}\" 吗？\n（只移除桌面上的围栏，Google 日历里的日程不受影响）",
                _ => $"确定删除围栏 \"{Data.Title}\" 吗？\n（仅移除围栏配置，不会删除任何原始文件）"
            };
            if (ConfirmDialog.Confirm(tip, "确认删除", confirmText: "删除", isDestructive: true))
            {
                _manager.DeleteFence(Data.Id);
            }
        };
        menu.Items.Add(deleteItem);

        menu.IsOpen = true;
    }

    #endregion
}
