using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Views;

public partial class QuickSearchWindow : Window
{
    private static readonly CubicEase EntranceEase = Frozen.EaseOut();

    private sealed class SearchRowViewModel
    {
        public required FenceSearchResult Result { get; init; }
        public string Query { get; init; } = string.Empty;
        public string PrimaryText => Result.PrimaryText;
        public string SecondaryText => Result.SecondaryText;
        public string ActionHint => Result.Kind switch
        {
            FenceSearchResultKind.FileItem => "打开",
            FenceSearchResultKind.SubGroup => "进入",
            FenceSearchResultKind.TranslationItem => string.IsNullOrEmpty(Result.TargetPath) ? "等待" : "复制",
            _ => "定位"
        };

        /// <summary>结果分组标题：按来源（围栏图标 / 文件夹传送门 / 子分组 / 备忘录 / 围栏 / 随手译）归组显示。</summary>
        public string GroupTitle => GetGroupTitle(Result);
    }

    internal static string GetGroupTitle(FenceSearchResult result) => result.Kind switch
    {
        FenceSearchResultKind.MemoItem => "备忘录",
        FenceSearchResultKind.SubGroup => "子分组",
        FenceSearchResultKind.Fence => "围栏",
        FenceSearchResultKind.TranslationItem => "随手译",
        _ => result.FenceKind == FenceKind.FolderPortal ? "文件夹传送门" : "围栏图标"
    };

    private const double MaxCardHeight = 496;
    private const int PageJump = 5;

    private readonly FenceManager _manager;
    private readonly List<FenceData> _fenceSnapshot;
    private readonly Func<FenceData, IReadOnlyList<FenceItem>> _cachedPortalLoader;
    private CancellationTokenSource? _searchCts;
    private long _searchGeneration;
    private bool _isClosing;
    private bool _repositionedAfterDpiChange;

    public QuickSearchWindow(FenceManager manager)
    {
        InitializeComponent();
        _manager = manager;
        _fenceSnapshot = FenceSearchService.SnapshotFences(manager.Settings.Fences);
        _cachedPortalLoader = FenceSearchService.CreateCachedPortalItemLoader();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            {
                target.BackgroundColor = Colors.Transparent;
            }
            Win32Interop.ApplyToolWindowStyle(hwnd);
            int renderTier = Motion.EffectiveRenderTier;
            var backdrop = RenderPerformancePolicy.ResolveVisualBackdrop(
                _manager.EffectiveBackdropMode,
                isPureBlackClock: false,
                isHovered: true,
                isSelectedOrFocused: true,
                isInMotion: false,
                renderTier: renderTier);
            Win32Interop.ApplyFenceBackdrop(
                hwnd,
                backdrop,
                isLightTheme: false,
                acrylicTintAbgr: Win32Interop.MakeAbgrColor(0x0E, 0x16, 0x18, 0x1E));
            PositionOnActiveMonitor();
        };

        // 跨不同缩放比例的显示器呼出时，系统 DPI 切换会按新缩放重设窗口尺寸，此时再居中一次
        DpiChanged += (_, _) =>
        {
            if (_repositionedAfterDpiChange) return;
            _repositionedAfterDpiChange = true;
            Dispatcher.BeginInvoke(() => PositionOnActiveMonitor());
        };

        Loaded += (_, _) =>
        {
            if (_manager.Settings.Translation.Enabled &&
                _manager.Settings.Translation.EnableQuickSearchIntegration)
            {
                PlaceholderText.Text = "搜索围栏、传送门与备忘录，或输入 fy 直接翻译…";
            }
            SearchInputBox.Focus();
            Keyboard.Focus(SearchInputBox);
            PlayEntranceAnimation();
            RunSearchAsync(string.Empty, immediate: true);
        };

        Deactivated += (_, _) => CloseSafely();
        Closed += (_, _) =>
        {
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = null;
        };
    }

    private void PlayEntranceAnimation()
    {
        if (!Motion.AllowsDecorativeAnimation) return;
        int renderTier = Motion.EffectiveRenderTier;
        if (renderTier <= 0) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        int hz = Win32Interop.GetDisplayRefreshRateHz(hwnd);
        int fps = RenderPerformancePolicy.GetRecommendedAnimationFrameRate(hz, renderTier);
        var dur = TimeSpan.FromMilliseconds(135);

        void Run(IAnimatable target, DependencyProperty prop, double from, double to)
        {
            target.BeginAnimation(prop, null);
            ((DependencyObject)target).SetValue(prop, to);
            var anim = new DoubleAnimation(from, to, dur)
            {
                EasingFunction = EntranceEase,
                FillBehavior = FillBehavior.Stop
            };
            Timeline.SetDesiredFrameRate(anim, fps);
            target.BeginAnimation(prop, anim);
        }

        Run(RootCard, OpacityProperty, 0.0, 1.0);
        Run(CardScale, ScaleTransform.ScaleXProperty, 0.975, 1.0);
        Run(CardScale, ScaleTransform.ScaleYProperty, 0.975, 1.0);
        Run(CardTranslate, TranslateTransform.YProperty, -6.0, 0.0);
    }

    /// <summary>
    /// 在鼠标所在显示器的上方 16% 处居中。全程用物理像素 + 该屏自身 DPI 计算，
    /// 避免主副屏缩放不同（如 150% / 100%）时用主屏缩放换算导致选错屏或偏移。
    /// </summary>
    private void PositionOnActiveMonitor()
    {
        if (_isClosing) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Win32Interop.GetCursorPos(out var pt))
        {
            PositionInDipWorkArea(SystemParameters.WorkArea);
            return;
        }

        var work = Win32Interop.GetMonitorWorkAreaPhysicalFromPoint(pt);
        double scale = Win32Interop.GetDpiScaleFromPoint(pt);
        int workW = work.Right - work.Left;
        int workH = work.Bottom - work.Top;

        MaxHeight = Math.Min(MaxCardHeight, Math.Max(260, workH / scale - 48));

        int widthPx = (int)Math.Round(Width * scale);
        int left = work.Left + (workW - widthPx) / 2;
        int top = work.Top + (int)Math.Round(Math.Max(24 * scale, workH * 0.16));
        int maxTop = work.Bottom - (int)Math.Round(Math.Min(MaxHeight, 320) * scale);
        left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - widthPx));
        top = Math.Clamp(top, work.Top, Math.Max(work.Top, maxTop));
        Win32Interop.MoveWindowAtomic(hwnd, left, top);
    }

    private void PositionInDipWorkArea(Rect targetArea)
    {
        double maxH = Math.Min(MaxCardHeight, Math.Max(260, targetArea.Height - 48));
        MaxHeight = maxH;

        double left = Math.Round(targetArea.Left + (targetArea.Width - Width) * 0.5);
        double top = Math.Round(targetArea.Top + Math.Max(24, targetArea.Height * 0.16));
        Left = Math.Clamp(left, targetArea.Left, Math.Max(targetArea.Left, targetArea.Right - Width));
        Top = Math.Clamp(top, targetArea.Top, Math.Max(targetArea.Top, targetArea.Bottom - Math.Min(maxH, 320)));
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        string query = SearchInputBox.Text ?? string.Empty;
        PlaceholderText.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;
        RunSearchAsync(query, immediate: false);
    }

    private void RunSearchAsync(string query, bool immediate)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var token = cts.Token;
        long generation = Interlocked.Increment(ref _searchGeneration);

        _ = Task.Run(async () =>
        {
            try
            {
                if (!immediate)
                {
                    await Task.Delay(55, token).ConfigureAwait(false);
                }
                if (token.IsCancellationRequested) return;

                var matches = FenceSearchService.Search(
                    _fenceSnapshot,
                    query,
                    maxResults: 24,
                    portalItemLoader: _cachedPortalLoader);
                if (token.IsCancellationRequested) return;

                bool translationEnabled = _manager.Settings.Translation.Enabled &&
                                          _manager.Settings.Translation.EnableQuickSearchIntegration;
                bool hasExplicitPrefix = false;
                string transInput = string.Empty;
                if (translationEnabled)
                {
                    hasExplicitPrefix = TranslationService.TryParseQuickSearchQuery(query, out transInput, out _);
                }

                bool shouldTranslate = translationEnabled &&
                    ((hasExplicitPrefix && transInput.Length >= 1) ||
                     (!hasExplicitPrefix && matches.Count == 0 && transInput.Length >= 2 &&
                      DoubleCopyGestureDetector.IsTranslatableText(transInput, out _)));

                // 分组按各组最高分结果的出现顺序排列，组内保持原始相关度顺序，保证首选结果仍在最上方
                var baseRows = OrderByGroupFirstAppearance(
                    matches.Select(r => new SearchRowViewModel { Result = r, Query = query }).ToList());

                if (shouldTranslate && hasExplicitPrefix)
                {
                    var pendingRow = CreateTranslationRow(
                        primary: "正在翻译…",
                        secondary: $"{transInput}  ·  随手译",
                        copyPayload: null,
                        query: transInput);
                    baseRows.Insert(0, pendingRow);
                }

                _ = Dispatcher.BeginInvoke(() => UpdateResultsUi(baseRows, query, token, generation));

                if (!shouldTranslate)
                    return;

                await Task.Delay(220, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;

                var tr = await _manager.TranslateAsync(transInput, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;

                var trRow = BuildTranslationRowFromResult(tr, transInput);
                var updatedRows = new List<SearchRowViewModel>(baseRows.Count + 1);
                if (hasExplicitPrefix)
                {
                    updatedRows.Add(trRow);
                    foreach (var row in baseRows)
                    {
                        if (row.Result.Kind != FenceSearchResultKind.TranslationItem)
                            updatedRows.Add(row);
                    }
                }
                else
                {
                    updatedRows.AddRange(baseRows);
                    updatedRows.Add(trRow);
                }

                _ = Dispatcher.BeginInvoke(() => UpdateResultsUi(updatedRows, query, token, generation));
            }
            catch (OperationCanceledException)
            {
                // 输入连续变化时静默取消旧查询
            }
        }, token);
    }

    private void UpdateResultsUi(List<SearchRowViewModel> rows, string query, CancellationToken token, long generation)
    {
        if (_isClosing || token.IsCancellationRequested || generation != Volatile.Read(ref _searchGeneration))
            return;
        var view = new ListCollectionView(rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SearchRowViewModel.GroupTitle)));
        ResultsListBox.ItemsSource = view;
        if (rows.Count > 0)
        {
            ResultsListBox.SelectedIndex = 0;
            EmptyHintText.Visibility = Visibility.Collapsed;
            CountBadgeText.Text = string.IsNullOrWhiteSpace(query)
                ? $"{rows.Count} 项"
                : $"{rows.Count} 命中";
        }
        else
        {
            EmptyHintText.Visibility = Visibility.Visible;
            CountBadgeText.Text = "0 命中";
        }
    }

    private static SearchRowViewModel CreateTranslationRow(
        string primary,
        string secondary,
        string? copyPayload,
        string query) => new()
    {
        Query = query,
        Result = new FenceSearchResult(
            FenceSearchResultKind.TranslationItem,
            FenceId: string.Empty,
            FenceTitle: "随手译",
            FenceKind: FenceKind.Custom,
            PrimaryText: primary,
            SecondaryText: secondary,
            TargetPath: copyPayload,
            IsDirectory: false,
            BadgeText: "随手译",
            Score: 1000)
    };

    private static SearchRowViewModel BuildTranslationRowFromResult(TranslationResult tr, string sourceQuery)
    {
        if (!tr.Success)
        {
            return CreateTranslationRow(
                primary: tr.ErrorMessage ?? "翻译失败",
                secondary: $"{sourceQuery}  ·  {tr.ProviderBadge}",
                copyPayload: null,
                query: sourceQuery);
        }

        string singleLine = tr.TranslatedText.ReplaceLineEndings(" ").Trim();
        var subParts = new List<string>(4)
        {
            $"{tr.SourceLangLabel}→{tr.TargetLangLabel}"
        };
        if (!string.IsNullOrWhiteSpace(tr.UkPhonetic))
            subParts.Add($"英/{tr.UkPhonetic}/");
        else if (!string.IsNullOrWhiteSpace(tr.UsPhonetic))
            subParts.Add($"美/{tr.UsPhonetic}/");

        if (tr.DictExplains is { Count: > 0 })
            subParts.Add(tr.DictExplains[0]);
        else
            subParts.Add(sourceQuery);

        subParts.Add(tr.ProviderBadge);

        return CreateTranslationRow(
            primary: singleLine,
            secondary: string.Join(" · ", subParts),
            copyPayload: tr.TranslatedText,
            query: sourceQuery);
    }

    private static List<SearchRowViewModel> OrderByGroupFirstAppearance(List<SearchRowViewModel> rows)
    {
        var groupOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            groupOrder.TryAdd(row.GroupTitle, groupOrder.Count);
        }
        // OrderBy 为稳定排序：同组内保持搜索引擎给出的相关度顺序
        return rows.OrderBy(r => groupOrder[r.GroupTitle]).ToList();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseSafely();
            e.Handled = true;
            return;
        }

        // Tab / Shift+Tab 等同 ↓ / ↑，焦点始终留在输入框，避免切走后键入落空
        if (e.Key == Key.Down || (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Shift) == 0))
        {
            MoveSelection(+1);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up || e.Key == Key.Tab)
        {
            MoveSelection(-1);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.PageDown)
        {
            MoveSelectionClamped(+PageJump);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.PageUp)
        {
            MoveSelectionClamped(-PageJump);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            bool revealInExplorer = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            ExecuteSelectedResult(revealInExplorer);
            e.Handled = true;
        }
    }

    private void MoveSelection(int delta)
    {
        int count = ResultsListBox.Items.Count;
        if (count == 0) return;

        int next = ResultsListBox.SelectedIndex + delta;
        if (next < 0) next = count - 1;
        else if (next >= count) next = 0;

        ResultsListBox.SelectedIndex = next;
        ResultsListBox.ScrollIntoView(ResultsListBox.SelectedItem);
    }

    private void MoveSelectionClamped(int delta)
    {
        int count = ResultsListBox.Items.Count;
        if (count == 0) return;

        int next = Math.Clamp(ResultsListBox.SelectedIndex + delta, 0, count - 1);
        ResultsListBox.SelectedIndex = next;
        ResultsListBox.ScrollIntoView(ResultsListBox.SelectedItem);
    }

    private void OnResultsMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!IsInsideListBoxItem(e.OriginalSource as DependencyObject))
            return;

        if (ResultsListBox.SelectedItem != null)
        {
            ExecuteSelectedResult(revealInExplorer: (Keyboard.Modifiers & ModifierKeys.Control) != 0);
        }
    }

    private static bool IsInsideListBoxItem(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current != null)
        {
            if (current is ListBoxItem)
                return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void ExecuteSelectedResult(bool revealInExplorer)
    {
        if (ResultsListBox.SelectedItem is not SearchRowViewModel row)
            return;

        var r = row.Result;
        if (r.Kind == FenceSearchResultKind.TranslationItem)
        {
            if (string.IsNullOrWhiteSpace(r.TargetPath))
                return;
            _manager.TryCopyTranslatedTextSafely(r.TargetPath);
            CloseSafely();
            return;
        }

        CloseSafely();

        if (r.Kind == FenceSearchResultKind.FileItem && !string.IsNullOrWhiteSpace(r.TargetPath))
        {
            if (revealInExplorer)
            {
                Win32Interop.RevealInExplorer(r.TargetPath);
            }
            else
            {
                Win32Interop.OpenWithShell(r.TargetPath);
            }

            if (_manager.IsPeekModeActive)
            {
                _manager.ExitPeekMode();
            }
            return;
        }

        string? highlight = r.MemoMatchedText;
        if (string.IsNullOrWhiteSpace(highlight) && !string.IsNullOrWhiteSpace(SearchInputBox.Text))
        {
            highlight = SearchInputBox.Text.Trim();
        }
        _manager.FocusFence(r.FenceId, r.GroupPathIds, r.MemoItemId, highlight);
    }

    public void CloseSafely()
    {
        if (_isClosing) return;
        _isClosing = true;
        try
        {
            Close();
        }
        catch
        {
            // ignore already closed
        }
    }
}
