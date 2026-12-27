using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Views;

public partial class SettingsWindow : Window
{
    private readonly FenceManager _manager;
    private readonly List<(FenceColorPreset Preset, Border RingBorder)> _themeSwatches = [];
    private bool _loading;

    private static readonly SolidColorBrush SwatchSelectedRingBrush = FencePalette.FreezeBrush("#2F8CFF");
    private static readonly SolidColorBrush SwatchIdleRingBrush = FencePalette.FreezeBrush("#00000000");
    private static readonly SolidColorBrush SwatchLightInnerBorderBrush = FencePalette.FreezeBrush("#38000000");
    private static readonly SolidColorBrush SwatchDarkInnerBorderBrush = FencePalette.FreezeBrush("#48FFFFFF");
    private static readonly SolidColorBrush PreviewDarkTextBrush = FencePalette.FreezeBrush("#F5F6F8");
    private static readonly SolidColorBrush PreviewLightTextBrush = FencePalette.FreezeBrush("#1C1C1E");
    private static readonly SolidColorBrush PreviewDarkDotBrush = FencePalette.FreezeBrush("#D4D6DC");
    private static readonly SolidColorBrush PreviewLightDotBrush = FencePalette.FreezeBrush("#3A3A3C");
    private static readonly SolidColorBrush PreviewDarkBadgeBrush = FencePalette.FreezeBrush("#7CB3FF");
    private static readonly SolidColorBrush PreviewLightBadgeBrush = FencePalette.FreezeBrush("#007AFF");
    private static readonly CubicEase SectionTransitionEase = Frozen.EaseOut();
    private UIElement? _activeSectionPage;
    private bool _isTopBarTitleVisible;
    private const double LargeTitleScrollThreshold = 30;

    private sealed class RuleDisplayRow
    {
        public required AutoRule Model { get; init; }
        public string RuleId => Model.Id;
        public bool IsEnabled
        {
            get => Model.IsEnabled;
            set => Model.IsEnabled = value;
        }
        public string Name => Model.Name;
        public string TargetFenceTitle { get; init; } = string.Empty;
        public string Summary { get; init; } = string.Empty;
        public Visibility TopDividerVisibility { get; init; } = Visibility.Visible;
    }

    private sealed class FenceDisplayRow
    {
        public required string FenceId { get; init; }
        public required string HeaderDisplay { get; init; }
        public required string DetailDisplay { get; init; }
        public Visibility TopDividerVisibility { get; init; } = Visibility.Visible;
    }

    private sealed class SnapshotDisplayRow
    {
        public required string SnapshotId { get; init; }
        public required string Name { get; init; }
        public required string Summary { get; init; }
        public Visibility TopDividerVisibility { get; init; } = Visibility.Visible;
    }

    private static readonly SolidColorBrush HotkeyWarnBrush = FencePalette.FreezeBrush("#FF9F0A");
    private static readonly SolidColorBrush HotkeyNormalBrush = FencePalette.FreezeBrush("#C2C2CA");

    public SettingsWindow(FenceManager manager, SettingsSection? initialSection = null)
    {
        InitializeComponent();
        _manager = manager;
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnAnyScrollChanged));

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = version != null
            ? $"DeskCorral {version.Major}.{version.Minor}.{version.Build}"
            : "DeskCorral";

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            {
                target.BackgroundColor = Colors.Transparent;
            }
            bool useAcrylic = Motion.EffectiveRenderTier >= 2;
            Win32Interop.ApplyGlassWindowChrome(
                hwnd,
                useAcrylic: useAcrylic,
                acrylicTintAbgr: Win32Interop.MakeAbgrColor(0x0A, 0x14, 0x16, 0x1B),
                isLightTheme: false);
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            // 下拉框展开时 Esc 只收起下拉，不关闭整个设置窗口
            if (Keyboard.FocusedElement is ComboBoxItem || Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true })
                return;
            Close();
            e.Handled = true;
        };

        StateChanged += (_, _) =>
        {
            if (WindowRootBorder == null) return;
            bool isMax = WindowState == WindowState.Maximized;
            WindowRootBorder.Margin = isMax ? GetMaximizedOverhangInset() : new Thickness(0);
            WindowRootBorder.CornerRadius = isMax ? new CornerRadius(0) : new CornerRadius(8);
        };

        Loaded += (_, _) =>
        {
            _activeSectionPage ??= PageAppearance;
            BuildThemeSwatches();
            BuildHotkeyPresetCombos();
            LoadAllState();
            if (initialSection is { } section)
            {
                SelectSection(section);
            }
        };

        _manager.FencesCollectionChanged += OnFencesCollectionChanged;
        _manager.PetSettingsChanged += OnPetSettingsChangedExternally;
        _manager.TranslationSettingsChanged += OnTranslationSettingsChangedExternally;
        _manager.GoogleCalendarChanged += OnGoogleCalendarChangedExternally;
        _manager.FencesCollectionChanged += OnFencesChangedForCalendarPage;
        _manager.GlobalAppearanceChanged += OnGlobalAppearanceChangedExternally;
        _manager.PrivacyModeChanged += OnPrivacyModeChangedExternally;
        _manager.LayoutSnapshotsChanged += OnLayoutSnapshotsChangedExternally;
        _manager.PerformanceModeChanged += OnPerformanceModeChangedExternally;
        Closing += (_, _) =>
        {
            if (IsLoaded && !_loading)
            {
                CommitTranslationFieldsToSettings();
                _manager.ApplyTranslationSettingsChanged();
            }
        };

        Closed += (_, _) =>
        {
            _manager.PerformanceModeChanged -= OnPerformanceModeChangedExternally;
            _manager.FencesCollectionChanged -= OnFencesCollectionChanged;
            _manager.PetSettingsChanged -= OnPetSettingsChangedExternally;
            _manager.TranslationSettingsChanged -= OnTranslationSettingsChangedExternally;
            _manager.GoogleCalendarChanged -= OnGoogleCalendarChangedExternally;
            _manager.FencesCollectionChanged -= OnFencesChangedForCalendarPage;
            _manager.GlobalAppearanceChanged -= OnGlobalAppearanceChangedExternally;
            _manager.PrivacyModeChanged -= OnPrivacyModeChangedExternally;
            _manager.LayoutSnapshotsChanged -= OnLayoutSnapshotsChangedExternally;
        };
    }

    /// <summary>
    /// 最大化时窗口会越出显示器工作区一圈边框；按实际越界量（物理像素 ÷ 当前屏 DPI）内缩，适配 125%/150% 等缩放。
    /// </summary>
    private Thickness GetMaximizedOverhangInset()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Win32Interop.GetWindowRect(hwnd, out var win))
            return new Thickness(7);

        var work = Win32Interop.GetMonitorWorkAreaPhysical(hwnd);
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        return new Thickness(
            Math.Max(0, (work.Left - win.Left) / sx),
            Math.Max(0, (work.Top - win.Top) / sy),
            Math.Max(0, (win.Right - work.Right) / sx),
            Math.Max(0, (win.Bottom - work.Bottom) / sy));
    }

    public void SelectPetSection() => SelectSection(SettingsSection.Pet);

    public void SelectSection(SettingsSection section)
    {
        RadioButton target = section switch
        {
            SettingsSection.Desktop => NavDesktop,
            SettingsSection.Hotkeys => NavHotkeys,
            SettingsSection.Fences => NavFences,
            SettingsSection.Rules => NavRules,
            SettingsSection.Pet => NavPet,
            SettingsSection.Translate => NavTranslate,
            SettingsSection.Calendar => NavCalendar,
            SettingsSection.System => NavSystem,
            _ => NavAppearance
        };
        target.IsChecked = true;
    }

    private void OnPerformanceModeChangedExternally()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            bool wasLoading = _loading;
            _loading = true;
            SyncPerformanceModeUi();
            _loading = wasLoading;
        });
    }

    private void SyncPerformanceModeUi()
    {
        string tag = _manager.Settings.PerformanceModePreference.ToString();
        foreach (var obj in PerformanceModeCombo.Items)
        {
            if (obj is ComboBoxItem { Tag: string t } item && t == tag)
            {
                PerformanceModeCombo.SelectedItem = item;
                break;
            }
        }

        PerformanceModeStatusText.Text = (_manager.Settings.PerformanceModePreference, _manager.IsPerformanceModeActive) switch
        {
            (PerformanceModePreference.Auto, true) => "已为当前设备自动开启：使用纯色材质并关闭非必要动效",
            (PerformanceModePreference.Auto, false) => "当前设备性能充足，未开启；低配设备或远程桌面时会自动开启",
            (PerformanceModePreference.On, _) => "已开启：使用纯色材质并关闭非必要动效（不会改动你选择的材质）",
            _ => "已关闭：始终使用你选择的材质与完整动效"
        };
    }

    private void OnPerformanceModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PerformanceModeStatusText == null) return;
        if (PerformanceModeCombo.SelectedItem is ComboBoxItem { Tag: string tag } &&
            Enum.TryParse<PerformanceModePreference>(tag, out var pref))
        {
            _manager.SetPerformanceModePreference(pref);
            SyncPerformanceModeUi();
            SyncAppearanceUi();
        }
    }

    private void RefreshMemoryUsageText()
    {
        if (MemoryUsageText == null) return;
        using var proc = System.Diagnostics.Process.GetCurrentProcess();
        proc.Refresh();
        double privateMb = proc.PrivateMemorySize64 / 1024.0 / 1024.0;
        double workingMb = proc.WorkingSet64 / 1024.0 / 1024.0;
        MemoryUsageText.Text = $"专用内存 {privateMb:0} MB · 工作集 {workingMb:0} MB";
    }

    private void OnRefreshMemoryUsageClick(object sender, RoutedEventArgs e) => RefreshMemoryUsageText();

    /// <summary>为冲突热键渲染“改用 X”推荐按钮（点击仅切换下拉选项，由用户决定）。</summary>
    private void SyncHotkeySuggestions(WrapPanel panel, ComboBox combo, bool forPeek, bool hasConflict)
    {
        panel.Children.Clear();
        if (!hasConflict)
        {
            panel.Visibility = Visibility.Collapsed;
            return;
        }

        var suggestions = _manager.SuggestHotkeyAlternatives(forPeek);
        if (suggestions.Count == 0)
        {
            panel.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (string spec in suggestions)
        {
            var button = new Button
            {
                Content = $"改用 {spec}",
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 12
            };
            if (TryFindResource("SecondaryButtonStyle") is Style style)
                button.Style = style;
            string capturedSpec = spec;
            button.Click += (_, _) =>
            {
                foreach (var obj in combo.Items)
                {
                    if (obj is ComboBoxItem { Tag: string t } item && string.Equals(t, capturedSpec, StringComparison.OrdinalIgnoreCase))
                    {
                        combo.SelectedItem = item;
                        break;
                    }
                }
            };
            panel.Children.Add(button);
        }
        panel.Visibility = Visibility.Visible;
    }

    private void OnPetSettingsChangedExternally()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            LoadPetState();
        });
    }

    private void OnTranslationSettingsChangedExternally()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            LoadTranslationState();
        });
    }

    private void OnGlobalAppearanceChangedExternally()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            SyncAppearanceUi();
        });
    }

    private void OnPrivacyModeChangedExternally()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            _loading = true;
            PrivacyModeCheck.IsChecked = _manager.Settings.PrivacyModeEnabled;
            _loading = false;
        });
    }

    private void OnLayoutSnapshotsChangedExternally()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            RefreshSnapshotsUi();
        });
    }

    private void BuildHotkeyPresetCombos()
    {
        if (PeekHotkeyCombo.Items.Count == 0)
        {
            foreach (var (spec, label) in GlobalHotkeyService.PresetHotkeys)
            {
                PeekHotkeyCombo.Items.Add(new ComboBoxItem { Content = label, Tag = spec });
            }
        }

        if (QuickSearchHotkeyCombo.Items.Count == 0)
        {
            foreach (var (spec, label) in GlobalHotkeyService.PresetQuickSearchHotkeys)
            {
                QuickSearchHotkeyCombo.Items.Add(new ComboBoxItem { Content = label, Tag = spec });
            }
        }

        if (TranslateHotkeyCombo.Items.Count == 0)
        {
            foreach (var (spec, label) in GlobalHotkeyService.PresetTranslateHotkeys)
            {
                TranslateHotkeyCombo.Items.Add(new ComboBoxItem { Content = label, Tag = spec });
            }
        }
    }

    private void BuildThemeSwatches()
    {
        if (_themeSwatches.Count > 0) return;

        LightThemeSwatchesPanel.Children.Clear();
        DarkThemeSwatchesPanel.Children.Clear();

        foreach (var preset in FencePalette.Presets)
        {
            var ringBorder = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(2),
                BorderBrush = SwatchIdleRingBrush,
                Padding = new Thickness(2),
                Background = Brushes.Transparent
            };

            var dot = new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = preset.TintBrush,
                BorderBrush = preset.IsLight ? SwatchLightInnerBorderBrush : SwatchDarkInnerBorderBrush,
                BorderThickness = new Thickness(1)
            };
            ringBorder.Child = dot;

            var btn = new Button
            {
                Content = ringBorder,
                ToolTip = preset.Name,
                Margin = new Thickness(0, 0, 7, 0)
            };
            if (TryFindResource("SwatchButtonStyle") is Style swatchStyle)
            {
                btn.Style = swatchStyle;
            }
            AutomationProperties.SetName(btn, $"{(preset.IsLight ? "浅色" : "深色")}主题：{preset.Name}");
            btn.Click += (_, _) =>
            {
                _manager.ApplyAppearanceToAllFences(preset.TintHex, preset.HeaderHex, opacity: null, persistAsDefault: true);
            };

            _themeSwatches.Add((preset, ringBorder));
            if (preset.IsLight)
                LightThemeSwatchesPanel.Children.Add(btn);
            else
                DarkThemeSwatchesPanel.Children.Add(btn);
        }
    }

    private void SyncAppearanceUi()
    {
        var s = _manager.Settings;
        string? activeTint = s.DefaultTintColor;
        if (string.IsNullOrWhiteSpace(activeTint) && s.Fences.Count > 0)
        {
            var firstNonPureBlack = s.Fences.FirstOrDefault(f => !(f.Kind == FenceKind.Clock && f.ClockPureBlackCard));
            activeTint = firstNonPureBlack?.TintColor;
        }

        FenceColorPreset? matchedPreset = FencePalette.FindByTintHex(activeTint);
        foreach (var (preset, ring) in _themeSwatches)
        {
            bool isSelected = matchedPreset != null && string.Equals(preset.Id, matchedPreset.Id, StringComparison.Ordinal);
            ring.BorderBrush = isSelected ? SwatchSelectedRingBrush : SwatchIdleRingBrush;
        }
        SelectedThemeNameText.Text = matchedPreset != null ? matchedPreset.Name : "自定义配色";

        double effectiveOpacity = s.DefaultBackgroundOpacity
            ?? s.Fences.FirstOrDefault(f => !(f.Kind == FenceKind.Clock && f.ClockPureBlackCard))?.BackgroundOpacity
            ?? FencePalette.DefaultOpacity;

        _loading = true;
        try
        {
            SelectDoublePresetOrCustomCombo(GlobalOpacityCombo, effectiveOpacity, customPrefix: "自定义", defaultIndex: 2);
        }
        finally
        {
            _loading = false;
        }

        UpdateAppearancePreview(matchedPreset, activeTint, effectiveOpacity, s.BackdropMode);
    }

    private void UpdateAppearancePreview(
        FenceColorPreset? matchedPreset,
        string? activeTintHex,
        double opacity,
        FenceBackdropMode backdropMode)
    {
        if (PreviewFenceBorder == null) return;

        string tintHex = matchedPreset?.TintHex ?? activeTintHex ?? _manager.Settings.DefaultTintColor ?? "#2E333D";
        string headerHex = matchedPreset?.HeaderHex ?? _manager.Settings.DefaultHeaderColor ?? "#39404D";
        Color tintColor = FencePalette.ParseHexColor(tintHex, Color.FromRgb(0x2E, 0x33, 0x3D));
        Color headerColor = FencePalette.ParseHexColor(headerHex, Color.FromRgb(0x39, 0x40, 0x4D));
        bool isLightTint = matchedPreset?.IsLight ?? FencePalette.IsLightColor(tintColor);

        var visualBackdrop = backdropMode switch
        {
            FenceBackdropMode.SolidTranslucent => Win32Interop.FenceVisualBackdrop.Solid,
            FenceBackdropMode.AlwaysAcrylic => Win32Interop.FenceVisualBackdrop.Acrylic,
            _ => Win32Interop.FenceVisualBackdrop.GaussianBlur
        };

        var (bodyAlpha, headerAlpha) = FencePalette.ComputeSurfaceAlphas(visualBackdrop, opacity, isLightTint, isHovered: false);
        bool isTransparentDefault = backdropMode is FenceBackdropMode.TransparentToBlurOnHover or FenceBackdropMode.TransparentToBlurOnSelect;
        byte previewBodyAlpha = isTransparentDefault ? (byte)Math.Min((int)bodyAlpha, 68) : bodyAlpha;
        byte previewHeaderAlpha = isTransparentDefault ? (byte)Math.Min((int)headerAlpha, 96) : headerAlpha;
        bool isLightSurface = !isTransparentDefault && FencePalette.ShouldUseDarkForeground(tintColor, previewBodyAlpha);

        var bodyBrush = new SolidColorBrush(Color.FromArgb(previewBodyAlpha, tintColor.R, tintColor.G, tintColor.B));
        bodyBrush.Freeze();
        var headerBrush = new SolidColorBrush(Color.FromArgb(previewHeaderAlpha, headerColor.R, headerColor.G, headerColor.B));
        headerBrush.Freeze();
        var borderBrush = new SolidColorBrush(isLightSurface ? Color.FromArgb(0xB8, 255, 255, 255) : Color.FromArgb(0x52, 255, 255, 255));
        borderBrush.Freeze();
        var headerDividerBrush = new SolidColorBrush(isLightSurface ? Color.FromArgb(0x1C, 0, 0, 0) : Color.FromArgb(0x20, 255, 255, 255));
        headerDividerBrush.Freeze();

        PreviewFenceBorder.Background = bodyBrush;
        PreviewFenceBorder.BorderBrush = borderBrush;
        PreviewHeaderBorder.Background = headerBrush;
        PreviewHeaderBorder.BorderBrush = headerDividerBrush;

        var fg = isLightSurface ? PreviewLightTextBrush : PreviewDarkTextBrush;
        var dotFg = isLightSurface ? PreviewLightDotBrush : PreviewDarkDotBrush;
        PreviewTitleText.Foreground = fg;
        PreviewItem1Text.Foreground = fg;
        PreviewItem2Text.Foreground = fg;
        PreviewItem3Text.Foreground = fg;
        PreviewDot1.Fill = dotFg;
        PreviewDot2.Fill = dotFg;
        PreviewDot3.Fill = dotFg;
        PreviewBadgePath.Stroke = isLightSurface ? PreviewLightBadgeBrush : PreviewDarkBadgeBrush;

        string themeName = matchedPreset?.Name ?? "自定义配色";
        PreviewSummaryThemeText.Text = $"{themeName} · {Math.Round(opacity * 100):0}%";
        PreviewSummaryModeText.Text = backdropMode switch
        {
            FenceBackdropMode.AlwaysAcrylic => "当前材质：始终毛玻璃（系统亚克力）",
            FenceBackdropMode.AlwaysGaussianBlur => "当前材质：轻量磨砂（更流畅）",
            FenceBackdropMode.TransparentToBlurOnHover => "当前材质：静息透明 → 悬停/选中磨砂",
            FenceBackdropMode.TransparentToBlurOnSelect => "当前材质：静息透明 → 仅选中磨砂",
            _ => "当前材质：纯色半透明（无模糊）"
        };
        PreviewContrastBadgeText.Text = isTransparentDefault
            ? "动态通透 · 悬停浮现磨砂层"
            : (isLightSurface ? "浅色磨砂 · 深字高对比自适应" : "深色磨砂 · 浅字高对比自适应");
    }

    private void OnTitleBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnMinimizeWindowClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnFencesCollectionChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded) return;
            RefreshRulesUi();
            RefreshFencesUi();
        });
    }

    private void OnNavSectionChanged(object sender, RoutedEventArgs e)
    {
        if (PageAppearance == null) return;

        UIElement nextPage;
        string sectionTitle;
        if (NavDesktop.IsChecked == true)
        {
            nextPage = PageDesktop;
            sectionTitle = "桌面与交互";
        }
        else if (NavHotkeys.IsChecked == true)
        {
            nextPage = PageHotkeys;
            sectionTitle = "热键与隐私";
        }
        else if (NavRules.IsChecked == true)
        {
            nextPage = PageRules;
            sectionTitle = "自动归类";
        }
        else if (NavFences.IsChecked == true)
        {
            nextPage = PageFences;
            sectionTitle = "围栏与多屏";
        }
        else if (NavPet.IsChecked == true)
        {
            nextPage = PagePet;
            sectionTitle = "桌面萌宠";
        }
        else if (NavTranslate.IsChecked == true)
        {
            nextPage = PageTranslate;
            sectionTitle = "随手译";
        }
        else if (NavCalendar.IsChecked == true)
        {
            nextPage = PageCalendar;
            sectionTitle = "Google 日历";
            LoadCalendarUi();
        }
        else if (NavSystem.IsChecked == true)
        {
            nextPage = PageSystem;
            sectionTitle = "通用与备份";
            RefreshMemoryUsageText();
        }
        else
        {
            nextPage = PageAppearance;
            sectionTitle = "外观与材质";
        }

        PageAppearance.Visibility = ReferenceEquals(nextPage, PageAppearance) ? Visibility.Visible : Visibility.Collapsed;
        PageDesktop.Visibility = ReferenceEquals(nextPage, PageDesktop) ? Visibility.Visible : Visibility.Collapsed;
        PageHotkeys.Visibility = ReferenceEquals(nextPage, PageHotkeys) ? Visibility.Visible : Visibility.Collapsed;
        PageRules.Visibility = ReferenceEquals(nextPage, PageRules) ? Visibility.Visible : Visibility.Collapsed;
        PageFences.Visibility = ReferenceEquals(nextPage, PageFences) ? Visibility.Visible : Visibility.Collapsed;
        PagePet.Visibility = ReferenceEquals(nextPage, PagePet) ? Visibility.Visible : Visibility.Collapsed;
        PageTranslate.Visibility = ReferenceEquals(nextPage, PageTranslate) ? Visibility.Visible : Visibility.Collapsed;
        PageCalendar.Visibility = ReferenceEquals(nextPage, PageCalendar) ? Visibility.Visible : Visibility.Collapsed;
        PageSystem.Visibility = ReferenceEquals(nextPage, PageSystem) ? Visibility.Visible : Visibility.Collapsed;

        if (ActiveSectionTitleText != null)
        {
            ActiveSectionTitleText.Text = sectionTitle;
        }

        bool changed = !ReferenceEquals(_activeSectionPage, nextPage);
        _activeSectionPage = nextPage;
        UpdateTopBarTitleVisibility();

        if (changed && IsLoaded)
        {
            PlaySectionTransition(nextPage);
        }
    }

    private void OnAnyScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, _activeSectionPage))
        {
            UpdateTopBarTitleVisibility();
        }
    }

    /// <summary>
    /// 顶栏标题与页内大标题同名：仅当页面滚动越过大标题后才淡入（类似 macOS 工具栏），避免同屏重复。
    /// </summary>
    private void UpdateTopBarTitleVisibility()
    {
        if (ActiveSectionTitleText == null) return;

        double offset = _activeSectionPage is ScrollViewer sv ? sv.VerticalOffset : 0;
        bool visible = offset > LargeTitleScrollThreshold;
        if (visible == _isTopBarTitleVisible) return;
        _isTopBarTitleVisible = visible;

        double from = ActiveSectionTitleText.Opacity;
        double to = visible ? 1.0 : 0.0;
        ActiveSectionTitleText.BeginAnimation(OpacityProperty, null);
        ActiveSectionTitleText.Opacity = to;
        if (Motion.AllowsDecorativeAnimation && IsLoaded)
        {
            var fade = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(120))
            {
                EasingFunction = SectionTransitionEase,
                FillBehavior = FillBehavior.Stop
            };
            ActiveSectionTitleText.BeginAnimation(OpacityProperty, fade);
        }
    }

    private void PlaySectionTransition(UIElement page)
    {
        if (!Motion.AllowsDecorativeAnimation) return;
        int renderTier = Motion.EffectiveRenderTier;
        if (renderTier <= 0) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        int hz = Win32Interop.GetDisplayRefreshRateHz(hwnd);
        int fps = RenderPerformancePolicy.GetRecommendedAnimationFrameRate(hz, renderTier);
        var duration = TimeSpan.FromMilliseconds(140);

        if (page.RenderTransform is not TranslateTransform translate || translate.IsFrozen)
        {
            translate = new TranslateTransform();
            page.RenderTransform = translate;
        }

        page.BeginAnimation(OpacityProperty, null);
        page.Opacity = 1.0;
        var opacityAnim = new DoubleAnimation(0.0, 1.0, duration)
        {
            EasingFunction = SectionTransitionEase,
            FillBehavior = FillBehavior.Stop
        };
        Timeline.SetDesiredFrameRate(opacityAnim, fps);
        page.BeginAnimation(OpacityProperty, opacityAnim);

        translate.BeginAnimation(TranslateTransform.YProperty, null);
        translate.Y = 0;
        var slideAnim = new DoubleAnimation(6.0, 0.0, duration)
        {
            EasingFunction = SectionTransitionEase,
            FillBehavior = FillBehavior.Stop
        };
        Timeline.SetDesiredFrameRate(slideAnim, fps);
        translate.BeginAnimation(TranslateTransform.YProperty, slideAnim);
    }

    private void LoadAllState()
    {
        _loading = true;
        var s = _manager.Settings;

        QuickHideCheck.IsChecked = s.EnableDoubleClickQuickHide;
        QuickHideDesktopIconsCheck.IsChecked = s.QuickHideIncludesDesktopIcons;
        HideNativeDesktopIconsCheck.IsChecked = s.HideNativeDesktopIconsWhileRunning;
        PeekHotkeyCheck.IsChecked = s.EnablePeekHotkey;
        QuickSearchHotkeyCheck.IsChecked = s.EnableQuickSearchHotkey;
        SingleClickOpenCheck.IsChecked = s.SingleClickToOpen;
        RightDragCreateCheck.IsChecked = s.EnableRightDragCreateFence;
        ShowThumbnailsCheck.IsChecked = s.ShowThumbnails;
        EdgeDockingCheck.IsChecked = s.EnableEdgeDocking;
        AutoBackupCheck.IsChecked = s.EnableAutoBackup;
        SyncPerformanceModeUi();
        RefreshMemoryUsageText();
        RefreshAutoBackupsUi();
        PrivacyModeCheck.IsChecked = s.PrivacyModeEnabled;
        PrivacyRevealOnHoverCheck.IsChecked = s.PrivacyRevealOnHover;
        AutoAdaptDisplayCheck.IsChecked = s.AutoAdaptDisplayChanges;
        CooperativeResizeCheck.IsChecked = s.EnableCooperativeResize;
        SnapGridCheck.IsChecked = s.EnableSnapToGrid;
        LockAllCheck.IsChecked = s.LockAllFences;
        AutoStartCheck.IsChecked = s.StartWithWindows;
        DesktopContextMenuCheck.IsChecked = s.EnableDesktopContextMenu;
        AutoWatchDesktopCheck.IsChecked = s.AutoWatchDesktopForRules;
        AllowAiOrganizeCheck.IsChecked = s.AllowAiOrganize;
        AiOrganizeConfirmCheck.IsChecked = s.AiOrganizeRequireConfirm;
        AiPreferencesBox.Text = s.AiOrganizePreferences ?? string.Empty;
        SaveAiPreferencesButton.IsEnabled = false;

        SelectComboByTag(PeekHotkeyCombo, s.PeekHotkey, defaultIndex: 0);
        SelectComboByTag(QuickSearchHotkeyCombo, s.QuickSearchHotkey, defaultIndex: 0);

        bool portable = AppPathResolver.IsPortableMode();
        ConfigModeHeaderText.Text = portable
            ? "配置存储位置（便携模式 · 软件目录 DeskCorral_Data）"
            : "配置存储位置（标准模式 · %AppData%）";
        ConfigPathText.Text = _manager.Storage.ConfigPath;
        AutoBackupDirHintText.Text = $"备份位置：{_manager.Storage.AutoBackupDirectory}";

        string targetModeTag = s.BackdropMode.ToString();
        foreach (ComboBoxItem item in BackdropModeCombo.Items)
        {
            if (item.Tag is string tag && tag.Equals(targetModeTag, StringComparison.Ordinal))
            {
                BackdropModeCombo.SelectedItem = item;
                break;
            }
        }
        if (BackdropModeCombo.SelectedIndex < 0)
            BackdropModeCombo.SelectedIndex = 0;

        foreach (ComboBoxItem item in GridSizeCombo.Items)
        {
            if (item.Tag is string tag && int.TryParse(tag, out int size) && size == s.GridSize)
            {
                GridSizeCombo.SelectedItem = item;
                break;
            }
        }
        if (GridSizeCombo.SelectedIndex < 0)
            GridSizeCombo.SelectedIndex = 1;

        _loading = false;

        SyncAppearanceUi();
        SyncHotkeyStatusHints();
        LoadPetState();
        LoadTranslationState();
        RefreshRulesUi();
        RefreshFencesUi();
        RefreshSnapshotsUi();
    }

    private void SyncHotkeyStatusHints()
    {
        var s = _manager.Settings;
        if (s.EnablePeekHotkey && !_manager.IsPeekHotkeyRegistered)
        {
            PeekHotkeyStatusText.Text = $"⚠ 快捷键 {s.PeekHotkey} 已被其他程序占用，可改用下方推荐的可用组合";
            PeekHotkeyStatusText.Foreground = HotkeyWarnBrush;
        }
        else
        {
            PeekHotkeyStatusText.Text = "无需最小化当前窗口，按快捷键即可将全部围栏浮现至顶层";
            PeekHotkeyStatusText.Foreground = HotkeyNormalBrush;
        }

        if (s.EnableQuickSearchHotkey && !_manager.IsQuickSearchHotkeyRegistered)
        {
            QuickSearchHotkeyStatusText.Text = $"⚠ 快捷键 {s.QuickSearchHotkey} 已被其他程序占用，可改用下方推荐的可用组合";
            QuickSearchHotkeyStatusText.Foreground = HotkeyWarnBrush;
        }
        else
        {
            QuickSearchHotkeyStatusText.Text = "一键检索所有围栏图标、文件夹传送门实时文件与备忘录待办";
            QuickSearchHotkeyStatusText.Foreground = HotkeyNormalBrush;
        }

        SyncHotkeySuggestions(PeekHotkeySuggestionsPanel, PeekHotkeyCombo, forPeek: true,
            hasConflict: s.EnablePeekHotkey && !_manager.IsPeekHotkeyRegistered);
        SyncHotkeySuggestions(QuickSearchHotkeySuggestionsPanel, QuickSearchHotkeyCombo, forPeek: false,
            hasConflict: s.EnableQuickSearchHotkey && !_manager.IsQuickSearchHotkeyRegistered);
    }

    private void RefreshSnapshotsUi()
    {
        var rows = _manager.Settings.LayoutSnapshots.Select((snap, index) => new SnapshotDisplayRow
        {
            SnapshotId = snap.Id,
            Name = snap.Name,
            Summary = $"{snap.Fences.Count} 个围栏  ·  保存于 {snap.CreatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}",
            TopDividerVisibility = index == 0 ? Visibility.Collapsed : Visibility.Visible
        }).ToList();

        SnapshotsItemsControl.ItemsSource = rows;
        SnapshotsEmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadPetState()
    {
        _loading = true;
        var pet = _manager.Settings.Pet ??= new PetSettings();
        pet.Normalize();

        PetEnabledCheck.IsChecked = pet.Enabled;
        PetAlwaysOnTopCheck.IsChecked = pet.AlwaysOnTop;
        PetClickThroughCheck.IsChecked = pet.ClickThrough;
        PetMouseCompanionCheck.IsChecked = pet.ShowMouseCompanion;
        PetComboBadgeCheck.IsChecked = pet.ShowComboBadge;

        SelectComboByTag(PetCoatCombo, pet.Coat.ToString(), defaultIndex: 0);
        PopulatePetSkinPacksCombo(pet.CustomSkinId);
        SelectDoublePresetOrCustomCombo(PetScaleCombo, pet.Scale, customPrefix: "自定义", defaultIndex: 1);
        SelectDoublePresetOrCustomCombo(PetOpacityCombo, pet.Opacity, customPrefix: "自定义", defaultIndex: 0);
        SelectComboByTag(PetSleepCombo, pet.SleepAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), defaultIndex: 1);

        _loading = false;
    }

    private void PopulatePetSkinPacksCombo(string selectedSkinId)
    {
        PetSkinPackCombo.Items.Clear();
        var skins = PetSkinPackService.DiscoverSkins();
        if (skins.Count == 0)
        {
            PetSkinPackCombo.Items.Add(new ComboBoxItem { Content = "暂无皮肤包", Tag = string.Empty, IsEnabled = false });
            PetSkinPackCombo.SelectedIndex = 0;
            PetSkinPackHintText.Text = "需含 idle.png、left-arm.png、right-arm.png（可选 smirk / cool / surprise.png）";
            return;
        }

        int selectIdx = 0;
        for (int i = 0; i < skins.Count; i++)
        {
            var skin = skins[i];
            PetSkinPackCombo.Items.Add(new ComboBoxItem { Content = skin.DisplayName, Tag = skin.Id });
            if (!string.IsNullOrEmpty(selectedSkinId) &&
                string.Equals(skin.Id, selectedSkinId, StringComparison.OrdinalIgnoreCase))
            {
                selectIdx = i;
            }
        }

        PetSkinPackCombo.SelectedIndex = selectIdx;
        PetSkinPackHintText.Text = $"已识别 {skins.Count} 套本地皮肤包 · 支持 2-Bone IK 连续变形手臂与表情切换";
    }

    private static void SelectComboByTag(ComboBox combo, string targetTag, int defaultIndex)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (item.Tag is string tag && tag.Equals(targetTag, StringComparison.Ordinal))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        combo.SelectedIndex = defaultIndex;
    }

    private static void SelectDoublePresetOrCustomCombo(ComboBox combo, double value, string customPrefix, int defaultIndex)
    {
        // 移除先前可能插入的临时自定义项
        for (int i = combo.Items.Count - 1; i >= 0; i--)
        {
            if (combo.Items[i] is ComboBoxItem { Name: "CustomDynamicOption" })
            {
                combo.Items.RemoveAt(i);
            }
        }

        foreach (ComboBoxItem item in combo.Items)
        {
            if (item.Tag is string tag &&
                double.TryParse(tag, System.Globalization.CultureInfo.InvariantCulture, out double candidate) &&
                Math.Abs(candidate - value) < 0.015)
            {
                combo.SelectedItem = item;
                return;
            }
        }

        // 若当前为滚轮调出的非预设倍率，则显示自定义项，同时允许随时点选任意预设复位
        var customItem = new ComboBoxItem
        {
            Name = "CustomDynamicOption",
            Content = $"{customPrefix} ({Math.Round(value * 100):0}%)",
            Tag = value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
        };
        combo.Items.Add(customItem);
        combo.SelectedItem = customItem;
    }

    private void RefreshRulesUi()
    {
        var customFences = _manager.Settings.Fences
            .Where(f => f.Kind == FenceKind.Custom)
            .ToList();

        var fenceTitleMap = customFences.ToDictionary(f => f.Id, f => f.Title, StringComparer.Ordinal);

        var rows = _manager.Settings.Rules.Select((rule, index) =>
        {
            string targetName = fenceTitleMap.TryGetValue(rule.TargetFenceId, out var title)
                ? title
                : "(目标围栏已删除)";
            string extPart = string.IsNullOrWhiteSpace(rule.Extensions) ? "所有扩展名" : $"后缀: {rule.Extensions}";
            string kwPart = string.IsNullOrWhiteSpace(rule.NameContains) ? "" : $"  |  名称含: {rule.NameContains}";
            return new RuleDisplayRow
            {
                Model = rule,
                TargetFenceTitle = targetName,
                Summary = extPart + kwPart,
                TopDividerVisibility = index == 0 ? Visibility.Collapsed : Visibility.Visible
            };
        }).ToList();

        RulesItemsControl.ItemsSource = rows;
        RulesEmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NewRuleTargetCombo.ItemsSource = customFences;
        if (customFences.Count > 0 && NewRuleTargetCombo.SelectedIndex < 0)
        {
            NewRuleTargetCombo.SelectedIndex = 0;
        }
    }

    private void RefreshFencesUi()
    {
        RefreshTodoSync();
        var rows = _manager.Settings.Fences.Select((f, index) => new FenceDisplayRow
        {
            FenceId = f.Id,
            TopDividerVisibility = index == 0 ? Visibility.Collapsed : Visibility.Visible,
            HeaderDisplay = f.Kind switch
            {
                FenceKind.FolderPortal => $"{f.Title}  ·  文件夹传送门",
                FenceKind.Clock => $"{f.Title}  ·  桌面时钟",
                FenceKind.Memo => $"{f.Title}  ·  备忘录",
                FenceKind.Agenda => $"{f.Title}  ·  日程（Google 日历）",
                _ => $"{f.Title}  ·  自定义围栏"
            },
            DetailDisplay = f.Kind switch
            {
                FenceKind.FolderPortal => $"{f.PortalPath}",
                FenceKind.Clock =>
                    $"{(f.ClockUse24Hour ? "24小时制" : "12小时制")}" +
                    $"{(f.ClockShowSeconds ? " · 含秒" : "")}" +
                    $"{(f.ClockShowLunarDate ? " · 农历" : "")}  ·  {f.Width:0} × {f.Height:0}",
                FenceKind.Memo =>
                    (f.MemoMode == MemoMode.Checklist
                        ? $"待办清单 ({f.MemoChecklist.Count(i => i.IsCompleted)}/{f.MemoChecklist.Count} 已完成)"
                        : $"纯文本便签 ({(f.MemoText ?? string.Empty).Length} 字)") +
                    $"  ·  {f.Width:0} × {f.Height:0}  ·  {(f.IsRolledUp ? "已卷帘折叠" : "展开")}",
                FenceKind.Agenda =>
                    $"显示 {(f.AgendaDaysAhead == 1 ? "今天" : $"{f.AgendaDaysAhead} 天")}  ·  {f.Width:0} × {f.Height:0}",
                _ => FormatCustomFenceSubtitle(f)
            }
        }).ToList();

        FencesItemsControl.ItemsSource = rows;
        FencesEmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatCustomFenceSubtitle(FenceData f)
    {
        var (entries, groups) = FenceItemHelper.CountEntriesAndGroups(f.Items);
        string countPart = groups > 0
            ? $"{entries} 个项目 / {groups} 个子组"
            : $"{entries} 个项目";
        return $"{countPart}  ·  {f.Width:0} × {f.Height:0}  ·  {(f.IsRolledUp ? "已卷帘折叠" : "展开")}";
    }

    private void OnGeneralSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = _manager.Settings;
        s.EnableDoubleClickQuickHide = QuickHideCheck.IsChecked == true;
        s.QuickHideIncludesDesktopIcons = QuickHideDesktopIconsCheck.IsChecked == true;
        s.HideNativeDesktopIconsWhileRunning = HideNativeDesktopIconsCheck.IsChecked == true;
        s.EnablePeekHotkey = PeekHotkeyCheck.IsChecked == true;
        s.EnableQuickSearchHotkey = QuickSearchHotkeyCheck.IsChecked == true;
        s.SingleClickToOpen = SingleClickOpenCheck.IsChecked == true;
        s.EnableRightDragCreateFence = RightDragCreateCheck.IsChecked == true;
        s.ShowThumbnails = ShowThumbnailsCheck.IsChecked == true;
        s.EnableEdgeDocking = EdgeDockingCheck.IsChecked == true;
        s.EnableAutoBackup = AutoBackupCheck.IsChecked == true;
        s.PrivacyModeEnabled = PrivacyModeCheck.IsChecked == true;
        s.PrivacyRevealOnHover = PrivacyRevealOnHoverCheck.IsChecked == true;
        s.AutoAdaptDisplayChanges = AutoAdaptDisplayCheck.IsChecked == true;
        s.EnableCooperativeResize = CooperativeResizeCheck.IsChecked == true;
        s.EnableSnapToGrid = SnapGridCheck.IsChecked == true;
        s.LockAllFences = LockAllCheck.IsChecked == true;
        s.StartWithWindows = AutoStartCheck.IsChecked == true;
        s.EnableDesktopContextMenu = DesktopContextMenuCheck.IsChecked == true;
        s.AutoWatchDesktopForRules = AutoWatchDesktopCheck.IsChecked == true;
        s.AllowAiOrganize = AllowAiOrganizeCheck.IsChecked == true;
        s.AiOrganizeRequireConfirm = AiOrganizeConfirmCheck.IsChecked == true;

        _manager.ApplyGlobalSettingsChanged();
        SyncHotkeyStatusHints();
    }

    private void OnAiPreferencesTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        SaveAiPreferencesButton.IsEnabled =
            !string.Equals(AiPreferencesBox.Text.Trim(), _manager.Settings.AiOrganizePreferences ?? string.Empty, StringComparison.Ordinal);
    }

    private void OnSaveAiPreferencesClick(object sender, RoutedEventArgs e)
    {
        _manager.Settings.AiOrganizePreferences = AiPreferencesBox.Text.Trim();
        _manager.SaveLayout();
        SaveAiPreferencesButton.IsEnabled = false;
    }

    private void OnHotkeyComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (PeekHotkeyCombo.SelectedItem is ComboBoxItem { Tag: string peekSpec })
        {
            _manager.Settings.PeekHotkey = peekSpec;
        }
        if (QuickSearchHotkeyCombo.SelectedItem is ComboBoxItem { Tag: string searchSpec })
        {
            _manager.Settings.QuickSearchHotkey = searchSpec;
        }

        _manager.SyncGlobalHotkeys();
        _manager.SaveLayout();
        SyncHotkeyStatusHints();
    }

    private void OnTriggerPeekClick(object sender, RoutedEventArgs e)
    {
        _manager.TogglePeekMode();
    }

    private void OnOpenQuickSearchClick(object sender, RoutedEventArgs e)
    {
        _manager.OpenQuickSearch();
    }

    private void OnRescueOffScreenClick(object sender, RoutedEventArgs e)
    {
        int moved = _manager.ClampAllFencesToVisibleMonitors(showNotification: false);
        string msg = moved > 0
            ? $"已将 {moved} 个屏幕外围栏拉回可见显示器。"
            : "当前所有围栏均处于可见屏幕内。";
        ConfirmDialog.ShowAlert(msg, "屏幕边界校准", owner: this);
        RefreshFencesUi();
    }

    private void OnSaveSnapshotClick(object sender, RoutedEventArgs e)
    {
        _manager.PromptSaveLayoutSnapshot(this);
        RefreshSnapshotsUi();
    }

    private void OnApplySnapshotClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string snapshotId })
        {
            _manager.ApplyLayoutSnapshot(snapshotId);
            RefreshFencesUi();
        }
    }

    private void OnDeleteSnapshotClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string snapshotId })
        {
            string name = _manager.Settings.LayoutSnapshots
                .FirstOrDefault(s => string.Equals(s.Id, snapshotId, StringComparison.Ordinal))?.Name ?? "此布局";
            if (!ConfirmDialog.Confirm(
                    $"删除布局「{name}」？删除后无法恢复。",
                    "删除布局快照",
                    owner: this,
                    confirmText: "删除",
                    isDestructive: true))
                return;

            _manager.DeleteLayoutSnapshot(snapshotId);
            RefreshSnapshotsUi();
        }
    }

    private void OnBackdropModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (BackdropModeCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<FenceBackdropMode>(tag, out var mode))
        {
            _manager.Settings.BackdropMode = mode;
            _manager.Settings.EnableAcrylicBackdrop = mode != FenceBackdropMode.SolidTranslucent;
            _manager.ApplyGlobalSettingsChanged();
            SyncAppearanceUi();
        }
    }

    private void OnGlobalOpacityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (GlobalOpacityCombo.SelectedItem is ComboBoxItem { Tag: string opacityTag } &&
            double.TryParse(opacityTag, System.Globalization.CultureInfo.InvariantCulture, out double opacity))
        {
            _manager.ApplyOpacityToAllFences(opacity, persistAsDefault: true);
        }
    }

    private void OnAutoArrangeClick(object sender, RoutedEventArgs e)
    {
        _manager.AutoArrangeFences();
        RefreshFencesUi();
    }

    private void OnGridSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (GridSizeCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            int.TryParse(tag, out int size))
        {
            _manager.Settings.GridSize = size;
            _manager.SaveLayout();
        }
    }

    private void OnRuleEnabledToggled(object sender, RoutedEventArgs e)
    {
        _manager.SaveLayout();
    }

    private void OnNewRuleInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnAddRuleClick(sender, e);
            e.Handled = true;
        }
    }

    private void OnAddRuleClick(object sender, RoutedEventArgs e)
    {
        string name = NewRuleNameBox.Text.Trim();
        string exts = NewRuleExtBox.Text.Trim();
        string keywords = NewRuleKeywordBox.Text.Trim();
        string? targetId = NewRuleTargetCombo.SelectedValue as string;

        if (string.IsNullOrWhiteSpace(name))
        {
            ConfirmDialog.ShowAlert("请输入规则名称。", "提示", owner: this);
            NewRuleNameBox.Focus();
            return;
        }
        if (string.IsNullOrWhiteSpace(exts) && string.IsNullOrWhiteSpace(keywords))
        {
            ConfirmDialog.ShowAlert("请至少填写扩展名或名称关键词。", "提示", owner: this);
            NewRuleExtBox.Focus();
            return;
        }
        if (string.IsNullOrWhiteSpace(targetId))
        {
            ConfirmDialog.ShowAlert("请先创建一个自定义围栏作为归类目标。", "提示", owner: this);
            return;
        }

        _manager.Settings.Rules.Add(new AutoRule
        {
            Name = name,
            Extensions = exts,
            NameContains = keywords,
            TargetFenceId = targetId,
            IsEnabled = true
        });
        _manager.SaveLayout();

        NewRuleNameBox.Clear();
        NewRuleExtBox.Clear();
        NewRuleKeywordBox.Clear();
        RefreshRulesUi();
    }

    private void OnDeleteRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string ruleId })
        {
            string name = _manager.Settings.Rules.FirstOrDefault(r => r.Id == ruleId)?.Name ?? "此规则";
            if (!ConfirmDialog.Confirm(
                    $"移除归类规则「{name}」？",
                    "移除规则",
                    owner: this,
                    confirmText: "移除",
                    isDestructive: true))
                return;

            _manager.Settings.Rules.RemoveAll(r => r.Id == ruleId);
            _manager.SaveLayout();
            RefreshRulesUi();
        }
    }

    private async void OnRunRulesNowClick(object sender, RoutedEventArgs e)
    {
        RuleStatusText.Text = "正在扫描桌面…";
        int added = await _manager.RunAutoRulesOnDesktopAsync(showNotification: false);
        if (!IsLoaded) return;
        RuleStatusText.Text = added > 0
            ? $"整理完成：已新增归类 {added} 个桌面条目到对应围栏。"
            : "整理完成：没有新增匹配条目（所有匹配项已在对应围栏中）。";
        RefreshFencesUi();
    }

    private void OnOpenOnboardingWizardClick(object sender, RoutedEventArgs e)
    {
        _manager.OpenOnboardingWindow(this);
    }

    private void OnNewFenceMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;

        var menu = new ContextMenu
        {
            PlacementTarget = btn,
            Placement = PlacementMode.Bottom,
            VerticalOffset = 4
        };

        var customItem = new MenuItem { Header = "新建自定义围栏…" };
        customItem.Click += (_, _) => _manager.PromptCreateCustomFence(this);
        menu.Items.Add(customItem);

        var portalItem = new MenuItem { Header = "新建文件夹传送门…" };
        portalItem.Click += (_, _) => _manager.PromptCreateFolderPortal();
        menu.Items.Add(portalItem);

        var clockItem = new MenuItem { Header = "新建桌面时钟" };
        clockItem.Click += (_, _) => _manager.CreateClockFence();
        menu.Items.Add(clockItem);

        var memoItem = new MenuItem { Header = "新建备忘录" };
        memoItem.Click += (_, _) => _manager.CreateMemoFence();
        menu.Items.Add(memoItem);

        var agendaItem = new MenuItem { Header = "新建日程围栏（Google 日历）" };
        agendaItem.Click += (_, _) => _manager.CreateAgendaFence();
        menu.Items.Add(agendaItem);

        menu.IsOpen = true;
    }

    private void OnResetFencePosClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string fenceId })
        {
            _manager.ResetFencePosition(fenceId);
            RefreshFencesUi();
        }
    }

    private void OnDeleteFenceClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string fenceId })
        {
            var fence = _manager.Settings.Fences.FirstOrDefault(f => f.Id == fenceId);
            string msg = fence?.Kind switch
            {
                FenceKind.Memo => $"确定删除备忘录 \"{fence.Title}\" 吗？（其中的文字与待办内容将被一并清除）",
                FenceKind.Clock => $"确定删除桌面时钟 \"{fence.Title}\" 吗？",
                FenceKind.Agenda => $"确定删除日程围栏 \"{fence.Title}\" 吗？（Google 日历里的日程不受影响）",
                _ => "确定删除此围栏吗？（不会删除原始文件）"
            };
            if (ConfirmDialog.Confirm(msg, "确认删除", owner: this, confirmText: "删除", isDestructive: true))
            {
                _manager.DeleteFence(fenceId);
            }
        }
    }

    private void RefreshAutoBackupsUi()
    {
        if (AutoBackupHistoryCombo == null) return;
        AutoBackupHistoryCombo.Items.Clear();

        var backups = _manager.Storage.ListAutoBackups();
        if (backups.Count == 0)
        {
            AutoBackupHistoryCombo.Items.Add(new ComboBoxItem
            {
                Content = "暂无自动备份",
                Tag = string.Empty,
                IsEnabled = false
            });
            AutoBackupHistoryCombo.SelectedIndex = 0;
            RestoreAutoBackupButton.IsEnabled = false;
            return;
        }

        foreach (var entry in backups)
        {
            double kb = Math.Max(1.0, entry.SizeBytes / 1024.0);
            AutoBackupHistoryCombo.Items.Add(new ComboBoxItem
            {
                Content = $"{entry.LastWriteLocal:MM-dd HH:mm} ({kb:0} KB)",
                Tag = entry.FullPath,
                ToolTip = entry.FullPath
            });
        }
        AutoBackupHistoryCombo.SelectedIndex = 0;
        RestoreAutoBackupButton.IsEnabled = true;
    }

    private void OnRestoreAutoBackupClick(object sender, RoutedEventArgs e)
    {
        if (AutoBackupHistoryCombo.SelectedItem is not ComboBoxItem { Tag: string path } ||
            string.IsNullOrWhiteSpace(path) ||
            !File.Exists(path))
        {
            return;
        }

        string fileName = Path.GetFileName(path);
        if (!ConfirmDialog.Confirm(
                $"确定从自动备份「{fileName}」恢复围栏布局与备忘录内容（含贴图）吗？",
                "恢复自动备份",
                owner: this,
                confirmText: "恢复"))
        {
            return;
        }

        if (!CanRestoreSettings()) return;
        var imported = _manager.Storage.ImportFrom(path);
        if (imported == null)
        {
            ConfirmDialog.ShowAlert("备份包无法读取或格式已损坏。", "恢复失败", owner: this, isError: true);
            return;
        }

        _manager.ReloadAllFromSettings(imported);
        ResetSyncSelection();
        LoadAllState();
        ConfirmDialog.ShowAlert("已恢复布局与贴图，待办同步已关闭。", "DeskCorral", owner: this);
    }

    private void OnOpenAutoBackupDirClick(object sender, RoutedEventArgs e)
    {
        string dir = _manager.Storage.AutoBackupDirectory;
        try
        {
            Directory.CreateDirectory(dir);
            Win32Interop.OpenWithShell(dir);
        }
        catch
        {
            // ignore
        }
    }

    private void OnExportConfigClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出 DeskCorral 完整备份包或 JSON 配置",
            Filter = "DeskCorral 完整备份包 (*.ofbackup)|*.ofbackup|纯 JSON 配置文件 (*.json)|*.json",
            FileName = $"deskcorral-backup-{DateTime.Now:yyyyMMdd}.ofbackup"
        };
        if (dialog.ShowDialog() == true)
        {
            _manager.Storage.ExportTo(dialog.FileName, _manager.Settings);
            RefreshAutoBackupsUi();
            ConfirmDialog.ShowAlert("备份已成功导出。", "DeskCorral", owner: this);
        }
    }

    private void OnImportConfigClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入 DeskCorral 备份包或配置文件",
            Filter = "DeskCorral 备份文件 (*.ofbackup;*.json;*.zip)|*.ofbackup;*.json;*.zip|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog() == true)
        {
            if (!CanRestoreSettings()) return;
            var imported = _manager.Storage.ImportFrom(dialog.FileName);
            if (imported == null)
            {
                ConfirmDialog.ShowAlert("备份文件格式无效，无法导入。", "错误", owner: this, isError: true);
                return;
            }
            _manager.ReloadAllFromSettings(imported);
            ResetSyncSelection();
            LoadAllState();
            ConfirmDialog.ShowAlert("备份已导入，待办同步已关闭。", "DeskCorral", owner: this);
        }
    }

    private void OnOpenConfigDirClick(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(_manager.Storage.ConfigDirectory))
        {
            Win32Interop.OpenWithShell(_manager.Storage.ConfigDirectory);
        }
    }

    private void OnCopyMcpConfigClick(object sender, RoutedEventArgs e)
    {
        string exePath = Environment.ProcessPath ?? "DeskCorral.exe";
        string escapedPath = exePath.Replace("\\", "\\\\");
        string json = $$"""
            {
              "mcpServers": {
                "deskcorral": {
                  "command": "{{escapedPath}}",
                  "args": ["--mcp"]
                }
              }
            }
            """;
        if (_manager.TryCopyTranslatedTextSafely(json))
        {
            McpSnippetStatusText.Text = "✓ 已复制 MCP 配置 JSON，可直接粘贴至 AI 客户端配置";
            McpSnippetStatusText.Foreground = (Brush)FindResource("AppleGreenBrush");
        }
    }

    private void OnCopyPowerShellExampleClick(object sender, RoutedEventArgs e)
    {
        string exePath = Environment.ProcessPath ?? "DeskCorral.exe";
        string script = $"""
            # 新增待办并设置截止与提醒
            & "{exePath}" todo add --fence "今日待办" --text "跟进客户报价" --due tomorrow --remind "09:30" --priority high --json
            # 查询未完成待办并解析为对象
            & "{exePath}" todo list --status pending --json | ConvertFrom-Json
            """;
        if (_manager.TryCopyTranslatedTextSafely(script))
        {
            CliSnippetStatusText.Text = "✓ 已复制 PowerShell 示例命令到剪贴板";
            CliSnippetStatusText.Foreground = (Brush)FindResource("AppleGreenBrush");
        }
    }

    private void OnPetSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var pet = _manager.Settings.Pet ??= new PetSettings();
        pet.Enabled = PetEnabledCheck.IsChecked == true;
        pet.AlwaysOnTop = PetAlwaysOnTopCheck.IsChecked == true;
        pet.ClickThrough = PetClickThroughCheck.IsChecked == true;
        pet.ShowMouseCompanion = PetMouseCompanionCheck.IsChecked == true;
        pet.ShowComboBadge = PetComboBadgeCheck.IsChecked == true;
        _manager.ApplyPetSettingsChanged();
    }

    private void OnPetComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var pet = _manager.Settings.Pet ??= new PetSettings();

        if (ReferenceEquals(sender, PetCoatCombo))
        {
            if (PetCoatCombo.SelectedItem is ComboBoxItem { Tag: string coatTag } &&
                Enum.TryParse<PetCoat>(coatTag, out var coat))
            {
                pet.Coat = coat;
            }
        }
        else if (ReferenceEquals(sender, PetSkinPackCombo))
        {
            if (PetSkinPackCombo.SelectedItem is ComboBoxItem { Tag: string skinId } &&
                !string.IsNullOrEmpty(skinId))
            {
                pet.CustomSkinId = skinId;
                pet.Coat = PetCoat.CustomSkin;
                _loading = true;
                SelectComboByTag(PetCoatCombo, PetCoat.CustomSkin.ToString(), defaultIndex: 0);
                _loading = false;
            }
        }
        else if (ReferenceEquals(sender, PetScaleCombo))
        {
            if (PetScaleCombo.SelectedItem is ComboBoxItem { Tag: string scaleTag } &&
                double.TryParse(scaleTag, System.Globalization.CultureInfo.InvariantCulture, out double scale))
            {
                pet.Scale = scale;
            }
        }
        else if (ReferenceEquals(sender, PetOpacityCombo))
        {
            if (PetOpacityCombo.SelectedItem is ComboBoxItem { Tag: string opacityTag } &&
                double.TryParse(opacityTag, System.Globalization.CultureInfo.InvariantCulture, out double opacity))
            {
                pet.Opacity = opacity;
            }
        }
        else if (ReferenceEquals(sender, PetSleepCombo))
        {
            if (PetSleepCombo.SelectedItem is ComboBoxItem { Tag: string sleepTag } &&
                int.TryParse(sleepTag, System.Globalization.CultureInfo.InvariantCulture, out int sleepSec))
            {
                pet.SleepAfterSeconds = sleepSec;
            }
        }

        _manager.ApplyPetSettingsChanged();
    }

    private void OnImportPetSkinClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择包含 idle.png / left-arm.png / right-arm.png 的分层皮肤文件夹"
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;

        var (success, skinId, errorMessage) = PetSkinPackService.ImportSkinFolder(dialog.FolderName);
        if (!success || string.IsNullOrEmpty(skinId))
        {
            ConfirmDialog.ShowAlert(errorMessage, "导入皮肤失败", owner: this, isError: true);
            return;
        }

        var pet = _manager.Settings.Pet ??= new PetSettings();
        pet.CustomSkinId = skinId;
        pet.Coat = PetCoat.CustomSkin;
        pet.Enabled = true;
        _manager.ApplyPetSettingsChanged();
        LoadPetState();
    }

    private void OnOpenPetSkinDirClick(object sender, RoutedEventArgs e)
    {
        DesktopPetWindow.OpenSkinsDirectoryInExplorer();
        LoadPetState();
    }

    private void OnResetPetPosClick(object sender, RoutedEventArgs e)
    {
        _manager.ResetDesktopPetPosition();
    }

    private void LoadTranslationState()
    {
        if (TranslateEnabledCheck == null) return;
        _loading = true;
        try
        {
            var tr = _manager.Settings.Translation ??= new TranslationSettings();
            tr.Normalize();

            TranslateEnabledCheck.IsChecked = tr.Enabled;
            TranslateDoubleCopyCheck.IsChecked = tr.EnableDoubleCopyPopup;
            TranslateQuickSearchCheck.IsChecked = tr.EnableQuickSearchIntegration;
            TranslateHotkeyCheck.IsChecked = tr.EnablePopupHotkey;

            SelectComboByTag(TranslateHotkeyCombo, tr.PopupHotkey, defaultIndex: 0);
            SelectComboByTag(TranslateProviderCombo, tr.Provider.ToString(), defaultIndex: 0);

            TranslateOpenAiEndpointBox.Text = tr.OpenAiEndpoint;
            TranslateOpenAiKeyBox.Password = tr.OpenAiApiKey;
            TranslateOpenAiModelBox.Text = tr.OpenAiModel;

            TranslateYoudaoKeyBox.Text = tr.YoudaoAppKey;
            TranslateYoudaoSecretBox.Password = tr.YoudaoAppSecret;

            TranslateTencentIdBox.Text = tr.TencentSecretId;
            TranslateTencentKeyBox.Password = tr.TencentSecretKey;
            TranslateTencentRegionBox.Text = tr.TencentRegion;

            UpdateTranslationProviderPanels(tr.Provider);
            SyncTranslateHotkeyStatusHint();
        }
        finally
        {
            _loading = false;
        }
    }

    private void UpdateTranslationProviderPanels(TranslationProvider provider)
    {
        TranslateOpenAiPanel.Visibility = provider == TranslationProvider.OpenAiCompatible ? Visibility.Visible : Visibility.Collapsed;
        TranslateYoudaoPanel.Visibility = provider == TranslationProvider.YoudaoCloud ? Visibility.Visible : Visibility.Collapsed;
        TranslateTencentPanel.Visibility = provider == TranslationProvider.TencentTmt ? Visibility.Visible : Visibility.Collapsed;

        TranslateProviderDescText.Text = provider switch
        {
            TranslationProvider.OpenAiCompatible => "支持 DeepSeek / 豆包 Ark / 硅基流动 / 通义千问 / 本地 Ollama，译文更地道",
            TranslationProvider.YoudaoCloud => "使用自有有道智云 API v3，自带精准词典音标与稳定长句翻译",
            TranslationProvider.TencentTmt => "使用自有腾讯云机器翻译 TMT（官方提供每月免费额度）",
            _ => "内置免费直连通道（有道简明词典 + 多级公共翻译），无需填写 Key"
        };
    }

    private void SyncTranslateHotkeyStatusHint()
    {
        var tr = _manager.Settings.Translation;
        bool hasConflict = tr.Enabled && tr.EnablePopupHotkey && !_manager.IsTranslateHotkeyRegistered;
        if (hasConflict)
        {
            TranslateHotkeyStatusText.Text = $"⚠ 快捷键 {tr.PopupHotkey} 已被其他程序占用，可改用下方推荐的可用组合";
            TranslateHotkeyStatusText.Foreground = HotkeyWarnBrush;
        }
        else
        {
            TranslateHotkeyStatusText.Text = "呼出随手译小窗（剪贴板有文字时直译，无文字时可输入原文）";
            TranslateHotkeyStatusText.Foreground = HotkeyNormalBrush;
        }

        if (TranslateHotkeySuggestionsPanel != null)
        {
            TranslateHotkeySuggestionsPanel.Children.Clear();
            if (!hasConflict)
            {
                TranslateHotkeySuggestionsPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                var suggestions = _manager.SuggestTranslateHotkeyAlternatives();
                foreach (string spec in suggestions)
                {
                    var button = new Button
                    {
                        Content = $"改用 {spec}",
                        Padding = new Thickness(10, 4, 10, 4),
                        Margin = new Thickness(0, 0, 6, 0),
                        FontSize = 12
                    };
                    if (TryFindResource("SecondaryButtonStyle") is Style style)
                        button.Style = style;
                    string capturedSpec = spec;
                    button.Click += (_, _) =>
                    {
                        foreach (var obj in TranslateHotkeyCombo.Items)
                        {
                            if (obj is ComboBoxItem { Tag: string t } item &&
                                string.Equals(t, capturedSpec, StringComparison.OrdinalIgnoreCase))
                            {
                                TranslateHotkeyCombo.SelectedItem = item;
                                break;
                            }
                        }
                    };
                    TranslateHotkeySuggestionsPanel.Children.Add(button);
                }
                TranslateHotkeySuggestionsPanel.Visibility = suggestions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private void CommitTranslationFieldsToSettings()
    {
        var tr = _manager.Settings.Translation ??= new TranslationSettings();
        tr.Enabled = TranslateEnabledCheck.IsChecked == true;
        tr.EnableDoubleCopyPopup = TranslateDoubleCopyCheck.IsChecked == true;
        tr.EnableQuickSearchIntegration = TranslateQuickSearchCheck.IsChecked == true;
        tr.EnablePopupHotkey = TranslateHotkeyCheck.IsChecked == true;

        if (TranslateHotkeyCombo.SelectedItem is ComboBoxItem { Tag: string hotkeySpec })
            tr.PopupHotkey = hotkeySpec;
        if (TranslateProviderCombo.SelectedItem is ComboBoxItem { Tag: string providerTag } &&
            Enum.TryParse<TranslationProvider>(providerTag, out var provider))
        {
            tr.Provider = provider;
        }

        tr.OpenAiEndpoint = TranslateOpenAiEndpointBox.Text;
        tr.OpenAiApiKey = TranslateOpenAiKeyBox.Password;
        tr.OpenAiModel = TranslateOpenAiModelBox.Text;
        tr.YoudaoAppKey = TranslateYoudaoKeyBox.Text;
        tr.YoudaoAppSecret = TranslateYoudaoSecretBox.Password;
        tr.TencentSecretId = TranslateTencentIdBox.Text;
        tr.TencentSecretKey = TranslateTencentKeyBox.Password;
        tr.TencentRegion = TranslateTencentRegionBox.Text;
        tr.Normalize();
    }

    private void SaveTranslationSettingsAndSync()
    {
        CommitTranslationFieldsToSettings();
        _manager.ApplyTranslationSettingsChanged();
        SyncTranslateHotkeyStatusHint();
    }

    private void OnTranslationSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SaveTranslationSettingsAndSync();
    }

    private void OnTranslationHotkeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        SaveTranslationSettingsAndSync();
    }

    private void OnTranslationProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (TranslateProviderCombo.SelectedItem is ComboBoxItem { Tag: string providerTag } &&
            Enum.TryParse<TranslationProvider>(providerTag, out var provider))
        {
            UpdateTranslationProviderPanels(provider);
            SaveTranslationSettingsAndSync();
        }
    }

    private void OnTranslationFieldLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SaveTranslationSettingsAndSync();
    }

    private void OnOpenAiPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string preset }) return;
        switch (preset)
        {
            case "deepseek":
                TranslateOpenAiEndpointBox.Text = "https://api.deepseek.com/v1";
                TranslateOpenAiModelBox.Text = "deepseek-chat";
                break;
            case "siliconflow":
                TranslateOpenAiEndpointBox.Text = "https://api.siliconflow.cn/v1";
                TranslateOpenAiModelBox.Text = "Qwen/Qwen2.5-7B-Instruct";
                break;
            case "ark":
                TranslateOpenAiEndpointBox.Text = "https://ark.cn-beijing.volces.com/api/v3";
                TranslateOpenAiModelBox.Text = "doubao-seed-1-6-flash-250615";
                break;
            case "ollama":
                TranslateOpenAiEndpointBox.Text = "http://127.0.0.1:11434/v1";
                TranslateOpenAiModelBox.Text = "qwen2.5:7b";
                break;
        }
        SaveTranslationSettingsAndSync();
    }

    private void OnPreviewTranslationPopupClick(object sender, RoutedEventArgs e)
    {
        CommitTranslationFieldsToSettings();
        _manager.ShowTranslationPopup("architecture", anchorPhysical: null, expandEditor: true);
    }

    private async void OnTestTranslationClick(object sender, RoutedEventArgs e)
    {
        CommitTranslationFieldsToSettings();
        var snapshot = new TranslationSettings
        {
            Enabled = true,
            Provider = _manager.Settings.Translation.Provider,
            OpenAiEndpoint = _manager.Settings.Translation.OpenAiEndpoint,
            OpenAiApiKey = _manager.Settings.Translation.OpenAiApiKey,
            OpenAiModel = _manager.Settings.Translation.OpenAiModel,
            YoudaoAppKey = _manager.Settings.Translation.YoudaoAppKey,
            YoudaoAppSecret = _manager.Settings.Translation.YoudaoAppSecret,
            TencentSecretId = _manager.Settings.Translation.TencentSecretId,
            TencentSecretKey = _manager.Settings.Translation.TencentSecretKey,
            TencentRegion = _manager.Settings.Translation.TencentRegion
        };
        snapshot.Normalize();

        TranslateTestButton.IsEnabled = false;
        TranslateTestResultText.Text = "正在测试连通性…";
        TranslateTestResultText.Foreground = HotkeyNormalBrush;

        long startTick = Environment.TickCount64;
        try
        {
            var result = await _manager.TestTranslateWithSettingsAsync(snapshot, "architecture");
            long elapsed = Math.Max(1, Environment.TickCount64 - startTick);
            if (result.Success)
            {
                string phonetic = !string.IsNullOrWhiteSpace(result.UkPhonetic)
                    ? $" /{result.UkPhonetic}/"
                    : string.Empty;
                TranslateTestResultText.Text = $"✓ 成功 ({elapsed} ms · {result.ProviderBadge})：{result.TranslatedText}{phonetic}";
                TranslateTestResultText.Foreground = (Brush)FindResource("AppleGreenBrush");
            }
            else
            {
                TranslateTestResultText.Text = $"✗ {result.ErrorMessage ?? "测试失败"}";
                TranslateTestResultText.Foreground = HotkeyWarnBrush;
            }
        }
        catch (Exception ex)
        {
            TranslateTestResultText.Text = $"✗ 异常：{ex.Message}";
            TranslateTestResultText.Foreground = HotkeyWarnBrush;
        }
        finally
        {
            TranslateTestButton.IsEnabled = true;
        }
    }
}
