using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>
/// 极简玻璃随手译浮窗：双击 Ctrl+C 或热键呼出，失焦/Esc 自动销毁，支持钉住与展开编辑原文。
/// </summary>
public partial class TranslationPopupWindow : Window
{
    private static readonly CubicEase EntranceEase = Frozen.EaseOut();
    private static readonly Brush PinnedBrush = FencePalette.FreezeBrush(Color.FromRgb(0x2F, 0x8C, 0xFF));
    private static readonly Brush StatusNormalBrush = FencePalette.FreezeBrush(Color.FromRgb(0x9C, 0x9C, 0xA6));
    private static readonly Brush StatusErrorBrush = FencePalette.FreezeBrush(Color.FromRgb(0xFF, 0x9F, 0x0A));

    private readonly FenceManager _manager;
    private Win32Interop.POINT? _anchorPhysical;
    private CancellationTokenSource? _translateCts;
    private string _currentSourceText = string.Empty;
    private string _currentTranslatedText = string.Empty;
    private bool _isPinned;
    private bool _isClosing;
    private bool _hasShownContent;

    public TranslationPopupWindow(FenceManager manager)
    {
        InitializeComponent();
        _manager = manager;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            {
                target.BackgroundColor = Colors.Transparent;
            }
            Win32Interop.ApplyToolWindowStyle(hwnd);
            ApplyBackdrop(hwnd);
            PlaceNearAnchor();
        };

        Loaded += (_, _) =>
        {
            PlaceNearAnchor();
            PlayEntranceAnimation();
            if (SourceEditorPanel.Visibility == Visibility.Visible)
            {
                SourceInputBox.Focus();
                Keyboard.Focus(SourceInputBox);
            }
        };

        Deactivated += (_, _) =>
        {
            if (!_isPinned)
            {
                CloseSafely();
            }
        };

        Closed += (_, _) => CancelPendingTranslation();
    }

    private void ApplyBackdrop(IntPtr hwnd)
    {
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
    }

    private void PlayEntranceAnimation()
    {
        if (!Motion.AllowsDecorativeAnimation) return;
        int renderTier = Motion.EffectiveRenderTier;
        if (renderTier <= 0) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        int hz = Win32Interop.GetDisplayRefreshRateHz(hwnd);
        int fps = RenderPerformancePolicy.GetRecommendedAnimationFrameRate(hz, renderTier);
        var dur = TimeSpan.FromMilliseconds(125);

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
        Run(CardTranslate, TranslateTransform.YProperty, -4.0, 0.0);
    }

    /// <summary>
    /// 加载新文本并开始异步翻译；若传入空文本则展开原文输入框等待输入。
    /// </summary>
    public void ShowForText(string? text, Win32Interop.POINT? anchorPhysical, bool expandEditor)
    {
        _anchorPhysical = anchorPhysical;
        string trimmed = (text ?? string.Empty).Trim();
        _currentSourceText = trimmed;
        _currentTranslatedText = string.Empty;

        SourceInputBox.Text = trimmed;
        SourceEditorPanel.Visibility = expandEditor || string.IsNullOrEmpty(trimmed)
            ? Visibility.Visible
            : Visibility.Collapsed;

        DictSectionPanel.Visibility = Visibility.Collapsed;
        DictExplainsList.ItemsSource = null;
        CopyResultButton.IsEnabled = false;
        CopyResultButton.Content = "复制译文";

        if (string.IsNullOrEmpty(trimmed))
        {
            DirectionBadgeText.Text = "中 ⇄ 英";
            ProviderBadgeText.Text = "输入原文后回车翻译";
            TranslatedOutputBox.Text = string.Empty;
            TranslatedOutputBox.Visibility = Visibility.Collapsed;
            StatusText.Text = "支持英文单词查音标释义，以及中英长句互译。";
            StatusText.Foreground = StatusNormalBrush;
            StatusText.Visibility = Visibility.Visible;
            FooterHintText.Text = "Esc 关闭";
        }
        else
        {
            var dir = TranslationService.DetectDirection(trimmed);
            DirectionBadgeText.Text = $"{dir.SourceLabel} → {dir.TargetLabel}";
            ProviderBadgeText.Text = "正在查询…";
            TranslatedOutputBox.Text = string.Empty;
            TranslatedOutputBox.Visibility = Visibility.Collapsed;
            StatusText.Text = "正在翻译…";
            StatusText.Foreground = StatusNormalBrush;
            StatusText.Visibility = Visibility.Visible;
            FooterHintText.Text = _isPinned ? "已钉住 · Esc 关闭" : "Esc 关闭 · Enter 复制";

            StartTranslation(trimmed);
        }

        if (IsLoaded)
        {
            PlaceNearAnchor();
            if (SourceEditorPanel.Visibility == Visibility.Visible)
            {
                SourceInputBox.Focus();
                Keyboard.Focus(SourceInputBox);
            }
        }
    }

    private void StartTranslation(string text)
    {
        CancelPendingTranslation();
        var cts = new CancellationTokenSource();
        _translateCts = cts;
        var token = cts.Token;

        long startTick = Environment.TickCount64;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _manager.TranslateAsync(text, token).ConfigureAwait(false);
                long elapsedMs = Math.Max(1, Environment.TickCount64 - startTick);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosing || token.IsCancellationRequested) return;
                    ApplyResult(result, elapsedMs);
                });
            }
            catch (OperationCanceledException)
            {
                // 被新请求或关闭取消
            }
        }, token);
    }

    private void ApplyResult(TranslationResult result, long elapsedMs)
    {
        DirectionBadgeText.Text = $"{result.SourceLangLabel} → {result.TargetLangLabel}";
        ProviderBadgeText.Text = result.FromCache ? $"{result.ProviderBadge} · 缓存" : result.ProviderBadge;

        if (!result.Success)
        {
            DictSectionPanel.Visibility = Visibility.Collapsed;
            TranslatedOutputBox.Text = string.Empty;
            TranslatedOutputBox.Visibility = Visibility.Collapsed;
            StatusText.Text = result.ErrorMessage ?? "翻译失败";
            StatusText.Foreground = StatusErrorBrush;
            StatusText.Visibility = Visibility.Visible;
            CopyResultButton.IsEnabled = false;
            PlaceNearAnchor();
            return;
        }

        _currentTranslatedText = result.TranslatedText;
        StatusText.Visibility = Visibility.Collapsed;
        TranslatedOutputBox.Text = result.TranslatedText;
        TranslatedOutputBox.Visibility = Visibility.Visible;
        CopyResultButton.IsEnabled = true;
        CopyResultButton.Content = "复制译文";

        bool hasDict = !string.IsNullOrWhiteSpace(result.UkPhonetic) ||
                       !string.IsNullOrWhiteSpace(result.UsPhonetic) ||
                       (result.DictExplains is { Count: > 0 });
        if (hasDict)
        {
            DictHeadwordText.Text = result.SourceText;
            if (!string.IsNullOrWhiteSpace(result.UkPhonetic))
            {
                UkPhoneticText.Text = $"英 /{result.UkPhonetic}/";
                UkPhoneticChip.Visibility = Visibility.Visible;
            }
            else
            {
                UkPhoneticChip.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(result.UsPhonetic))
            {
                UsPhoneticText.Text = $"美 /{result.UsPhonetic}/";
                UsPhoneticChip.Visibility = Visibility.Visible;
            }
            else
            {
                UsPhoneticChip.Visibility = Visibility.Collapsed;
            }

            DictExplainsList.ItemsSource = result.DictExplains;
            DictSectionPanel.Visibility = Visibility.Visible;
        }
        else
        {
            DictSectionPanel.Visibility = Visibility.Collapsed;
        }

        FooterHintText.Text = result.FromCache
            ? "缓存秒出 · Esc 关闭 · Enter 复制"
            : $"{elapsedMs} ms · Esc 关闭 · Enter 复制";

        if (!_hasShownContent)
        {
            _hasShownContent = true;
        }
        PlaceNearAnchor();
    }

    private void PlaceNearAnchor()
    {
        if (_isClosing) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        UpdateLayout();
        Win32Interop.POINT refPt;
        bool useCursorOffset;
        if (_anchorPhysical is { } anchor)
        {
            refPt = anchor;
            useCursorOffset = true;
        }
        else if (Win32Interop.GetCursorPos(out var cursor))
        {
            refPt = cursor;
            useCursorOffset = false;
        }
        else
        {
            return;
        }

        var work = Win32Interop.GetMonitorWorkAreaPhysicalFromPoint(refPt);
        double scale = Win32Interop.GetDpiScaleFromPoint(refPt);
        double dipW = ActualWidth > 1 ? ActualWidth : Width;
        double dipH = ActualHeight > 1 ? ActualHeight : 140;
        int w = (int)Math.Ceiling(dipW * scale);
        int h = (int)Math.Ceiling(dipH * scale);

        int x;
        int y;
        if (useCursorOffset)
        {
            int offset = (int)Math.Round(14 * scale);
            x = refPt.X + offset;
            y = refPt.Y + offset;
            if (x + w > work.Right) x = refPt.X - w - offset;
            if (y + h > work.Bottom) y = refPt.Y - h - offset;
        }
        else
        {
            int workW = work.Right - work.Left;
            int workH = work.Bottom - work.Top;
            x = work.Left + (workW - w) / 2;
            y = work.Top + (int)Math.Round(workH * 0.22);
        }

        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));
        Win32Interop.MoveWindowAtomic(hwnd, x, y);
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnToggleSourceEditorClick(object sender, RoutedEventArgs e)
    {
        bool show = SourceEditorPanel.Visibility != Visibility.Visible;
        SourceEditorPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PlaceNearAnchor();
        if (show)
        {
            SourceInputBox.Focus();
            SourceInputBox.CaretIndex = SourceInputBox.Text.Length;
        }
    }

    private void OnTogglePinClick(object sender, RoutedEventArgs e)
    {
        _isPinned = !_isPinned;
        PinIconPath.Fill = _isPinned ? PinnedBrush : null;
        PinIconPath.Stroke = _isPinned ? PinnedBrush : (Brush)FindResource("FenceHeaderButtonForeground");
        FooterHintText.Text = _isPinned ? "已钉住 · Esc 关闭" : "Esc 关闭 · Enter 复制";
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseSafely();

    private void OnTranslateInputClick(object sender, RoutedEventArgs e) => SubmitEditedSource();

    private void OnSourceInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            SubmitEditedSource();
            e.Handled = true;
        }
    }

    private void SubmitEditedSource()
    {
        string next = (SourceInputBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(next)) return;
        _currentSourceText = next;
        _currentTranslatedText = string.Empty;
        StatusText.Text = "正在翻译…";
        StatusText.Foreground = StatusNormalBrush;
        StatusText.Visibility = Visibility.Visible;
        TranslatedOutputBox.Visibility = Visibility.Collapsed;
        CopyResultButton.IsEnabled = false;
        StartTranslation(next);
    }

    private void OnCopyResultClick(object sender, RoutedEventArgs e) => CopyAndOptionallyClose();

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseSafely();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && !SourceInputBox.IsKeyboardFocusWithin && !string.IsNullOrEmpty(_currentTranslatedText))
        {
            CopyAndOptionallyClose();
            e.Handled = true;
        }
    }

    private void CopyAndOptionallyClose()
    {
        if (string.IsNullOrEmpty(_currentTranslatedText))
            return;

        if (!_manager.TryCopyTranslatedTextSafely(_currentTranslatedText))
        {
            CopyResultButton.Content = "剪贴板正忙";
            return;
        }

        CopyResultButton.Content = "✓ 已复制";
        if (_isPinned) return;

        _ = Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(260);
            CloseSafely();
        });
    }

    private void CancelPendingTranslation()
    {
        _translateCts?.Cancel();
        _translateCts?.Dispose();
        _translateCts = null;
    }

    public void CloseSafely()
    {
        if (_isClosing) return;
        _isClosing = true;
        CancelPendingTranslation();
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
