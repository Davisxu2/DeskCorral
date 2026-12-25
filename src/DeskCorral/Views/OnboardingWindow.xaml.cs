using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>
/// 首启 30 秒办公/大学生自动归类向导：零复制/移动用户文件，提供干跑预演与一键初始化。
/// </summary>
public partial class OnboardingWindow : Window
{
    private sealed class CategoryRowViewModel : INotifyPropertyChanged
    {
        private static readonly Brush ActiveBadgeBg = FencePalette.FreezeBrush("#2E2F8CFF");
        private static readonly Brush ActiveBadgeBorder = FencePalette.FreezeBrush("#6668B4FF");
        private static readonly Brush ActiveBadgeFg = FencePalette.FreezeBrush("#A6D2FF");
        private static readonly Brush IdleBadgeBg = FencePalette.FreezeBrush("#14FFFFFF");
        private static readonly Brush IdleBadgeBorder = FencePalette.FreezeBrush("#20FFFFFF");
        private static readonly Brush IdleBadgeFg = FencePalette.FreezeBrush("#9C9CA6");

        private bool _isSelected;
        private int _matchCount;

        public required OnboardingCategory Category { get; init; }
        public required Visibility TopDividerVisibility { get; init; }
        public string Title => $"{Category.FenceTitle}  ·  {Category.RuleName}";
        public string Description => Category.Description;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                OnPropertyChanged(nameof(IsSelected));
                OnPropertyChanged(nameof(MatchText));
                OnPropertyChanged(nameof(BadgeBackground));
                OnPropertyChanged(nameof(BadgeBorder));
                OnPropertyChanged(nameof(BadgeForeground));
            }
        }

        public int MatchCount
        {
            get => _matchCount;
            set
            {
                if (_matchCount == value) return;
                _matchCount = value;
                OnPropertyChanged(nameof(MatchText));
                OnPropertyChanged(nameof(BadgeBackground));
                OnPropertyChanged(nameof(BadgeBorder));
                OnPropertyChanged(nameof(BadgeForeground));
            }
        }

        public string MatchText => !_isSelected
            ? "不创建"
            : (_matchCount > 0 ? $"将收纳 {_matchCount} 项" : "待收纳 0 项");

        public Brush BadgeBackground => _isSelected && _matchCount > 0 ? ActiveBadgeBg : IdleBadgeBg;
        public Brush BadgeBorder => _isSelected && _matchCount > 0 ? ActiveBadgeBorder : IdleBadgeBorder;
        public Brush BadgeForeground => _isSelected && _matchCount > 0 ? ActiveBadgeFg : IdleBadgeFg;

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private readonly FenceManager _manager;
    private readonly List<CategoryRowViewModel> _rows = [];
    private readonly string[] _desktopDirs;
    private readonly CancellationTokenSource _lifetime = new();
    private List<AutoRuleEngine.Candidate>? _preview;
    private readonly bool _initialPerformanceMode;
    private bool _isClosing;
    /// <summary>手动勾选分类时程序化切到「自定义」单选，防止 Checked 事件重入导致按模板重置或重复刷新。</summary>
    private bool _isSyncingProfile;

    public OnboardingWindow(FenceManager manager)
    {
        InitializeComponent();
        _manager = manager;

        string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        _desktopDirs = !string.IsNullOrWhiteSpace(commonDesktop) &&
                       !string.Equals(userDesktop, commonDesktop, StringComparison.OrdinalIgnoreCase)
            ? [userDesktop, commonDesktop]
            : [userDesktop];

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            {
                target.BackgroundColor = Colors.Transparent;
            }
            bool useAcrylic = Motion.EffectiveRenderTier >= 2 && !_manager.IsPerformanceModeActive;
            Win32Interop.ApplyGlassWindowChrome(
                hwnd,
                useAcrylic: useAcrylic,
                acrylicTintAbgr: Win32Interop.MakeAbgrColor(0x0E, 0x16, 0x18, 0x1E),
                isLightTheme: false);
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                SkipAndClose();
                e.Handled = true;
            }
        };

        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
        Loaded += OnWizardLoaded;
        BuildRows(OnboardingProfile.Office);
        WatchDesktopCheck.IsChecked = _manager.Settings.AutoWatchDesktopForRules;
        HideNativeIconsCheck.IsChecked = _manager.Settings.HideNativeDesktopIconsWhileRunning;
        _initialPerformanceMode = _manager.IsPerformanceModeActive;
        PerformanceModeCheck.IsChecked = _initialPerformanceMode;
    }

    private async void OnWizardLoaded(object sender, RoutedEventArgs e)
    {
        var token = _lifetime.Token;
        try
        {
            _preview = await AutoRuleEngine.ScanAsync(_desktopDirs, token);
            if (!_isClosing && !token.IsCancellationRequested) RefreshPreviewCounts();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void BuildRows(OnboardingProfile profile)
    {
        // 自定义场景没有模板：保留用户当前勾选
        if (profile == OnboardingProfile.Custom && _rows.Count > 0)
            return;

        if (_rows.Count == 0)
        {
            var cats = AutoRuleEngine.OnboardingCategories;
            for (int i = 0; i < cats.Count; i++)
            {
                var cat = cats[i];
                _rows.Add(new CategoryRowViewModel
                {
                    Category = cat,
                    IsSelected = profile == OnboardingProfile.Office ? cat.DefaultInOffice : cat.DefaultInStudent,
                    TopDividerVisibility = i == 0 ? Visibility.Collapsed : Visibility.Visible
                });
            }
            CategoriesItemsControl.ItemsSource = _rows;
            return;
        }

        foreach (var row in _rows)
        {
            row.IsSelected = profile == OnboardingProfile.Office
                ? row.Category.DefaultInOffice
                : row.Category.DefaultInStudent;
        }
    }

    private void RefreshPreviewCounts()
    {
        if (_preview == null) return;
        var selected = _rows.Where(r => r.IsSelected).Select(r => r.Category).ToList();
        var counts = AutoRuleEngine.PreviewCandidates(_preview, _manager.Settings, selected);
        int total = 0;
        foreach (var row in _rows)
        {
            if (row.IsSelected && counts.TryGetValue(row.Category.Key, out int count))
            {
                row.MatchCount = count;
                total += count;
            }
            else
            {
                row.MatchCount = 0;
            }
        }

        ApplyButton.Content = total > 0
            ? $"一键生成并整理（预计收纳 {total} 项）"
            : (selected.Count > 0 ? "一键生成所选围栏" : "完成配置");
    }

    private void OnTitleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnProfileChanged(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0 || _isSyncingProfile) return;

        if (ProfileCustomRadio.IsChecked == true)
        {
            // 自定义：保留当前勾选，仅刷新预览
            RefreshPreviewCounts();
            return;
        }

        var profile = ProfileStudentRadio.IsChecked == true
            ? OnboardingProfile.Student
            : OnboardingProfile.Office;
        BuildRows(profile);
        RefreshPreviewCounts();
    }

    private void OnCategorySelectionChanged(object sender, RoutedEventArgs e)
    {
        if (ProfileCustomRadio.IsChecked != true)
        {
            _isSyncingProfile = true;
            try
            {
                ProfileCustomRadio.IsChecked = true;
            }
            finally
            {
                _isSyncingProfile = false;
            }
        }
        RefreshPreviewCounts();
    }

    private void OnSkipClick(object sender, RoutedEventArgs e) => SkipAndClose();

    private void SkipAndClose()
    {
        if (_isClosing) return;
        _isClosing = true;
        _manager.MarkOnboardingCompleted();
        Close();
    }

    private async void OnApplyClick(object sender, RoutedEventArgs e)
    {
        if (_isClosing) return;
        _isClosing = true;

        var selected = _rows.Where(r => r.IsSelected).Select(r => r.Category).ToList();
        bool keepMemo = KeepTodayMemoCheck.IsChecked == true;
        bool watchDesktop = WatchDesktopCheck.IsChecked == true;
        bool hideNativeIcons = HideNativeIconsCheck.IsChecked == true;
        bool perfChecked = PerformanceModeCheck.IsChecked == true;

        IsEnabled = false;
        var token = _lifetime.Token;
        List<AutoRuleEngine.Candidate> candidates;
        try
        {
            candidates = await AutoRuleEngine.ScanAsync(_desktopDirs, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        if (token.IsCancellationRequested) return;

        if (perfChecked != _initialPerformanceMode)
        {
            _manager.SetPerformanceModePreference(perfChecked
                ? PerformanceModePreference.On
                : PerformanceModePreference.Off);
        }

        var result = AutoRuleEngine.ApplyOnboardingCandidates(_manager.Settings, candidates, selected, keepMemo);
        _manager.FinishOnboarding(result, watchDesktop, hideNativeIcons);
        Close();
    }
}
