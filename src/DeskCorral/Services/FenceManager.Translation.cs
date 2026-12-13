using System.Runtime.InteropServices;
using System.Windows;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Views;
using Application = System.Windows.Application;

namespace DeskCorral.Services;

/// <summary>
/// 随手译总调度分部：严格懒加载 TranslationService 与原生监听，关闭时保持 0 B 内存与零钩子驻留。
/// </summary>
public sealed partial class FenceManager
{
    private readonly DoubleCopyGestureDetector _doubleCopyDetector = new();
    private TranslationService? _translationService;
    private TranslationPopupWindow? _translationPopupWindow;

    public bool IsTranslateHotkeyRegistered => _hotkeyService.IsTranslateHotkeyRegistered;
    public event Action? TranslationSettingsChanged;

    private void WireTranslationEvents()
    {
        _hotkeyService.ClipboardUpdated += OnClipboardUpdatedForTranslation;
        _hotkeyService.TranslateHotkeyPressed += OnTranslateHotkeyPressed;
        SyncTranslationState();
    }

    public void SyncTranslationState()
    {
        Settings.Translation ??= new TranslationSettings();
        Settings.Translation.Normalize();

        if (!Settings.Translation.Enabled)
        {
            _hotkeyService.UpdateClipboardListener(false);
            _hotkeyService.UpdateTranslateHotkey(false, null);
            _doubleCopyDetector.Reset();

            _translationPopupWindow?.CloseSafely();
            _translationPopupWindow = null;
            _translationService?.Dispose();
            _translationService = null;
            return;
        }

        _hotkeyService.UpdateClipboardListener(Settings.Translation.EnableDoubleCopyPopup);
        _hotkeyService.UpdateTranslateHotkey(
            Settings.Translation.EnablePopupHotkey,
            Settings.Translation.PopupHotkey);
        if (_startupCompleted && Settings.Translation.EnablePopupHotkey)
        {
            NotifyHotkeyConflictsIfNeeded();
        }
    }

    public void ApplyTranslationSettingsChanged()
    {
        SyncTranslationState();
        UpdateTrayMenuState();
        SaveLayout();
    }

    public void ToggleTranslationEnabled()
    {
        Settings.Translation ??= new TranslationSettings();
        Settings.Translation.Enabled = !Settings.Translation.Enabled;
        ApplyTranslationSettingsChanged();
        TranslationSettingsChanged?.Invoke();
    }

    public Task<TranslationResult> TranslateAsync(string? text, CancellationToken cancellationToken = default)
    {
        Settings.Translation ??= new TranslationSettings();
        _translationService ??= new TranslationService();
        return _translationService.TranslateAsync(text, Settings.Translation, cancellationToken);
    }

    /// <summary>
    /// 使用临时配置执行一次连通性测试；当随手译总开关关闭时使用一次性实例，不遗留常驻内存。
    /// </summary>
    public async Task<TranslationResult> TestTranslateWithSettingsAsync(
        TranslationSettings candidate,
        string sampleText = "architecture",
        CancellationToken cancellationToken = default)
    {
        if (Settings.Translation.Enabled)
        {
            _translationService ??= new TranslationService();
            return await _translationService.TranslateAsync(sampleText, candidate, cancellationToken).ConfigureAwait(false);
        }

        using var transient = new TranslationService();
        return await transient.TranslateAsync(sampleText, candidate, cancellationToken).ConfigureAwait(false);
    }

    public bool TryCopyTranslatedTextSafely(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        _doubleCopyDetector.SuppressSelfCopy(Environment.TickCount64);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch (ExternalException)
            {
                if (attempt == 0)
                    Thread.Sleep(15);
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    public void ShowTranslationPopup(string? text, Win32Interop.POINT? anchorPhysical, bool expandEditor)
    {
        if (_disposed) return;

        if (_translationPopupWindow == null || !_translationPopupWindow.IsLoaded)
        {
            _translationPopupWindow = new TranslationPopupWindow(this);
            _translationPopupWindow.Closed += (_, _) => _translationPopupWindow = null;
            _translationPopupWindow.ShowForText(text, anchorPhysical, expandEditor);
            _translationPopupWindow.Show();
        }
        else
        {
            _translationPopupWindow.ShowForText(text, anchorPhysical, expandEditor);
        }

        _translationPopupWindow.Activate();
    }

    private void OnTranslateHotkeyPressed()
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !Settings.Translation.Enabled) return;

            Win32Interop.POINT? anchor = Win32Interop.GetCursorPos(out var pt) ? pt : null;
            string? clip = TryReadClipboardTextOnce();
            if (DoubleCopyGestureDetector.IsTranslatableText(clip, out string trimmed))
            {
                ShowTranslationPopup(trimmed, anchor, expandEditor: false);
            }
            else
            {
                ShowTranslationPopup(string.Empty, anchor, expandEditor: true);
            }
        });
    }

    private void OnClipboardUpdatedForTranslation(uint sequenceNumber, bool isCtrlOnlyDown)
    {
        if (_disposed || !Settings.Translation.Enabled || !Settings.Translation.EnableDoubleCopyPopup)
            return;

        long now = Environment.TickCount64;
        if (!_doubleCopyDetector.OnClipboardUpdated(now, sequenceNumber, isCtrlOnlyDown))
            return;

        _ = ReadClipboardAndShowPopupAsync();
    }

    private async Task ReadClipboardAndShowPopupAsync()
    {
        try
        {
            var app = Application.Current;
            if (_disposed || app == null)
                return;

            string? text = await app.Dispatcher.InvokeAsync(TryReadClipboardTextOnce);
            if (text == null)
            {
                // 前台应用（如 Excel / 远程桌面）刚释放剪贴板可能短暂锁住 10~25ms，延迟后在 UI 线程重试一次
                await Task.Delay(30).ConfigureAwait(false);
                if (_disposed) return;

                await app.Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed || !Settings.Translation.Enabled || !Settings.Translation.EnableDoubleCopyPopup)
                        return;

                    string? retryText = TryReadClipboardTextOnce();
                    if (DoubleCopyGestureDetector.IsTranslatableText(retryText, out string trimmed))
                    {
                        Win32Interop.POINT? anchor = Win32Interop.GetCursorPos(out var pt) ? pt : null;
                        ShowTranslationPopup(trimmed, anchor, expandEditor: false);
                    }
                });
                return;
            }

            if (DoubleCopyGestureDetector.IsTranslatableText(text, out string readyTrimmed))
            {
                await app.Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed || !Settings.Translation.Enabled || !Settings.Translation.EnableDoubleCopyPopup)
                        return;

                    Win32Interop.POINT? anchor = Win32Interop.GetCursorPos(out var pt) ? pt : null;
                    ShowTranslationPopup(readyTrimmed, anchor, expandEditor: false);
                });
            }
        }
        catch
        {
            // 防止剪贴板或关闭竞态异常变成未观察 Task 异常
        }
    }

    private static string? TryReadClipboardTextOnce()
    {
        try
        {
            if (Clipboard.ContainsText())
                return Clipboard.GetText();
        }
        catch (ExternalException)
        {
            return null;
        }
        catch
        {
            return null;
        }
        return string.Empty;
    }

    private void DisposeTranslation()
    {
        _hotkeyService.ClipboardUpdated -= OnClipboardUpdatedForTranslation;
        _hotkeyService.TranslateHotkeyPressed -= OnTranslateHotkeyPressed;
        _translationPopupWindow?.CloseSafely();
        _translationPopupWindow = null;
        _translationService?.Dispose();
        _translationService = null;
    }
}
