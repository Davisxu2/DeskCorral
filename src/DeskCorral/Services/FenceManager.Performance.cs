using System.Windows;
using System.Windows.Media;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Views;
using Application = System.Windows.Application;

namespace DeskCorral.Services;

/// <summary>
/// 性能模式（M2）与全局热键冲突提示（M3）。
/// </summary>
public sealed partial class FenceManager
{
    private bool _renderTierSubscribed;

    /// <summary>当前是否处于性能模式（纯色材质 + 关闭非必要动效）。</summary>
    public bool IsPerformanceModeActive { get; private set; }

    /// <summary>性能模式由“自动”偏好根据硬件/远程会话开启。</summary>
    public bool IsPerformanceModeAutoEnabled =>
        IsPerformanceModeActive && Settings.PerformanceModePreference == PerformanceModePreference.Auto;

    /// <summary>实际生效的材质；性能模式时为纯色半透明，但不回写用户保存的 <see cref="AppSettings.BackdropMode"/>。</summary>
    public FenceBackdropMode EffectiveBackdropMode =>
        RenderPerformancePolicy.ResolveEffectiveBackdropMode(Settings.BackdropMode, IsPerformanceModeActive);

    public event Action? PerformanceModeChanged;

    /// <summary>
    /// 重新评估性能模式与动效降级。启动、设置变更、显示器变化与 WPF 渲染层级变化时调用。
    /// </summary>
    public void RefreshPerformanceMode(bool allowNotice = false)
    {
        if (!_renderTierSubscribed)
        {
            RenderCapability.TierChanged += OnRenderTierChanged;
            _renderTierSubscribed = true;
        }

        int tier = RenderCapability.Tier >> 16;
        bool remote = SystemParameters.IsRemoteSession;
        bool active = RenderPerformancePolicy.ResolvePerformanceMode(Settings.PerformanceModePreference, tier, remote);
        bool reduce = RenderPerformancePolicy.ShouldReduceMotion(active, !SystemParameters.ClientAreaAnimation);

        bool changed = active != IsPerformanceModeActive || reduce != Motion.IsReduced;
        IsPerformanceModeActive = active;
        Motion.IsReduced = reduce;

        if (allowNotice && IsPerformanceModeAutoEnabled && !Settings.PerformanceNoticeShown)
        {
            Settings.PerformanceNoticeShown = true;
            _trayService.ShowBalloon(
                "已开启性能模式",
                "已为当前设备开启性能模式，可在设置中关闭。",
                () => OpenSettingsWindow(SettingsSection.Appearance));
            _storage.ScheduleSave(Settings);
        }

        if (!changed) return;
        _petWindow?.ApplyPerformanceMode(IsPerformanceModeActive);

        foreach (var window in _windows.Values)
        {
            window.ApplyVisualStyle();
        }
        UpdateTrayMenuState();
        PerformanceModeChanged?.Invoke();
    }

    public void SetPerformanceModePreference(PerformanceModePreference preference)
    {
        if (Settings.PerformanceModePreference == preference) return;
        Settings.PerformanceModePreference = preference;
        RefreshPerformanceMode();
        UpdateTrayMenuState();
        PerformanceModeChanged?.Invoke();
        _storage.ScheduleSave(Settings);
    }

    /// <summary>托盘开关：当前生效则强制关闭，否则强制开启。</summary>
    private void TogglePerformanceModeFromTray()
    {
        SetPerformanceModePreference(IsPerformanceModeActive
            ? PerformanceModePreference.Off
            : PerformanceModePreference.On);
    }

    private void OnRenderTierChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Application.Current?.Dispatcher.BeginInvoke(() => RefreshPerformanceMode());
    }

    private void UnsubscribePerformanceEvents()
    {
        if (!_renderTierSubscribed) return;
        RenderCapability.TierChanged -= OnRenderTierChanged;
        _renderTierSubscribed = false;
    }

    /// <summary>
    /// 为占用冲突的热键推荐最多两个当前可用的替代组合（只推荐，不自动修改）。
    /// </summary>
    public IReadOnlyList<string> SuggestHotkeyAlternatives(bool forPeek)
    {
        var presets = forPeek ? GlobalHotkeyService.PresetHotkeys : GlobalHotkeyService.PresetQuickSearchHotkeys;
        string current = forPeek ? Settings.PeekHotkey : Settings.QuickSearchHotkey;
        string? reserved = forPeek
            ? (Settings.EnableQuickSearchHotkey ? Settings.QuickSearchHotkey : null)
            : (Settings.EnablePeekHotkey ? Settings.PeekHotkey : null);

        return GlobalHotkeyService.SuggestAlternatives(
            presets.Select(p => p.Spec),
            current,
            reserved,
            GlobalHotkeyService.IsCombinationAvailable);
    }

    public IReadOnlyList<string> SuggestTranslateHotkeyAlternatives()
    {
        var tr = Settings.Translation ??= new TranslationSettings();
        return GlobalHotkeyService.SuggestAlternatives(
            GlobalHotkeyService.PresetTranslateHotkeys.Select(p => p.Spec),
            tr.PopupHotkey,
            reservedByOtherFeature: Settings.EnableQuickSearchHotkey ? Settings.QuickSearchHotkey : null,
            isAvailable: spec =>
                !(Settings.EnablePeekHotkey && string.Equals(spec, Settings.PeekHotkey, StringComparison.OrdinalIgnoreCase)) &&
                GlobalHotkeyService.IsCombinationAvailable(spec));
    }

    /// <summary>
    /// 检查已启用热键是否注册失败；每个“功能:组合”只气泡提示一次，点击气泡直达设置的热键或随手译分区。
    /// 设置窗口已打开时内联警告即可见，静默记为已提示。
    /// </summary>
    /// <returns>是否弹出了气泡。</returns>
    private bool NotifyHotkeyConflictsIfNeeded()
    {
        Settings.HotkeyConflictNotifiedFor ??= [];

        var fresh = new List<string>(3);
        bool hasGeneralConflict = false;
        bool hasTranslateConflict = false;

        if (Settings.EnablePeekHotkey && !_hotkeyService.IsPeekHotkeyRegistered)
        {
            if (TryMarkConflict(GlobalHotkeyService.BuildConflictKey("Peek", Settings.PeekHotkey), Settings.PeekHotkey, fresh))
                hasGeneralConflict = true;
        }
        if (Settings.EnableQuickSearchHotkey && !_hotkeyService.IsQuickSearchHotkeyRegistered)
        {
            if (TryMarkConflict(GlobalHotkeyService.BuildConflictKey("QuickSearch", Settings.QuickSearchHotkey), Settings.QuickSearchHotkey, fresh))
                hasGeneralConflict = true;
        }
        if (Settings.Translation.Enabled && Settings.Translation.EnablePopupHotkey && !_hotkeyService.IsTranslateHotkeyRegistered)
        {
            if (TryMarkConflict(GlobalHotkeyService.BuildConflictKey("Translate", Settings.Translation.PopupHotkey), Settings.Translation.PopupHotkey, fresh))
                hasTranslateConflict = true;
        }

        if (fresh.Count == 0) return false;
        _storage.ScheduleSave(Settings);

        bool settingsVisible = _settingsWindow != null && _settingsWindow.IsLoaded;
        if (settingsVisible) return false;

        SettingsSection targetSection = !hasGeneralConflict && hasTranslateConflict
            ? SettingsSection.Translate
            : SettingsSection.Hotkeys;

        string combos = string.Join("、", fresh);
        _trayService.ShowBalloon(
            $"快捷键 {combos} 已被其他程序占用",
            "DeskCorral 不会自动修改快捷键。点击此通知前往设置，查看推荐的可用组合。",
            () => OpenSettingsWindow(targetSection));
        return true;
    }

    private bool TryMarkConflict(string key, string spec, List<string> fresh)
    {
        if (Settings.HotkeyConflictNotifiedFor.Contains(key, StringComparer.OrdinalIgnoreCase)) return false;
        Settings.HotkeyConflictNotifiedFor.Add(key);
        fresh.Add(spec);
        return true;
    }
}
